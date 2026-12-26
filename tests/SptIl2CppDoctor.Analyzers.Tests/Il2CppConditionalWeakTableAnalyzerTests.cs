using System.Globalization;
using Microsoft.CodeAnalysis;
using SptIl2CppDoctor.Analyzers.Tests.TestHelpers;
using Xunit;

namespace SptIl2CppDoctor.Analyzers.Tests;

public sealed class Il2CppConditionalWeakTableAnalyzerTests
{
    private const string CwtStubSource = """
        using System;
        using Il2CppInterop.Runtime.InteropTypes;

        namespace EFT
        {
            public interface IOperationResult : IIl2CppObjectBase { }

            public class Item : Il2CppSystem.Object
            {
                private static readonly IntPtr NativeMethodInfoPtr_Stub = new IntPtr(1);
                public Item(IntPtr ptr) : base(ptr) => _ = NativeMethodInfoPtr_Stub;
            }

            public class Player : UnityEngine.MonoBehaviour
            {
                private static readonly IntPtr NativeMethodInfoPtr_Stub = new IntPtr(1);
                public Player(IntPtr ptr) : base(ptr) => _ = NativeMethodInfoPtr_Stub;
            }
        }
        """;

    private static readonly Lazy<PortableExecutableReference> CwtStubRef = new(() =>
        AnalyzerTestHarness.CompileInteropStubReference("CwtStubs", CwtStubSource));

    [Fact]
    public async Task Flags_ConditionalWeakTable_KeyedOnIl2CppObjectBaseOrInterface_WithoutDoubleReporting()
    {
        const string source = """
            using System;
            using System.Collections.Generic;
            using System.Runtime.CompilerServices;
            using EFT;
            using Il2CppInterop.Runtime.InteropTypes;

            namespace SampleMod;

            public sealed class ExtraState { }

            public static class CwtTraps
            {
                // 1. Field with target-typed new() (1 diagnostic, not 2)
                private static readonly ConditionalWeakTable<Item, ExtraState> ItemStates = new();

                // 2. Field with C# 12 collection expression [] on IIl2CppObjectBase interface (UIFixes pattern)
                private static readonly ConditionalWeakTable<IOperationResult, ExtraState> OpStates = [];

                // 3. Property keyed on MonoBehaviour subclass (1 diagnostic)
                public static ConditionalWeakTable<Player, ExtraState> PlayerStates { get; } = new ConditionalWeakTable<Player, ExtraState>();

                // 4. Nested inside Dictionary<string, ...>
                private static readonly Dictionary<string, ConditionalWeakTable<Item, ExtraState>> Nested = new();

                // 5. Method parameter + 6. Method return type
                public static ConditionalWeakTable<Player, ExtraState> PassThrough(ConditionalWeakTable<Item, ExtraState> input)
                {
                    // 7. Local var with new ConditionalWeakTable<...> (1 diagnostic, not 2)
                    var localTable = new ConditionalWeakTable<Item, ExtraState>();

                    // 8. Object-typed local holding new ConditionalWeakTable<...> (reported via ObjectCreation)
                    object boxedTable = new ConditionalWeakTable<IOperationResult, ExtraState>();

                    // 9. Inline creation passed as argument
                    Consume(new ConditionalWeakTable<Il2CppObjectBase, ExtraState>());

                    _ = localTable;
                    _ = boxedTable;
                    return PlayerStates;
                }

                private static void Consume(object o) { }
            }

            // 10. Generic type parameter constrained to IIl2CppObjectBase (ctor assignment does not double-report)
            public sealed class GenericIl2CppCache<TKey> where TKey : class, IIl2CppObjectBase
            {
                private readonly ConditionalWeakTable<TKey, ExtraState> _table;

                public GenericIl2CppCache()
                {
                    _table = new ConditionalWeakTable<TKey, ExtraState>();
                }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [CwtStubRef.Value]);

        var diags = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new Il2CppConditionalWeakTableAnalyzer()]);

        var hits = diags.Where(static d => d.Id == "SPTIL027").ToArray();
        Assert.Equal(10, hits.Length);
        Assert.All(hits, static d =>
        {
            Assert.Equal(DiagnosticSeverity.Warning, d.Severity);
            Assert.Contains("ConditionalWeakTable", d.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
            Assert.Contains("Pointer", d.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task DoesNotFlag_PlainManagedKeys_Il2CppValues_OrUnconstrainedGenerics()
    {
        const string source = """
            using System;
            using System.Collections.Generic;
            using System.Runtime.CompilerServices;
            using EFT;

            namespace SampleMod;

            public sealed class ManagedKey { }

            public static class SafeTables
            {
                private static readonly ConditionalWeakTable<ManagedKey, Item> ManagedKeyWithIl2CppValue = new();
                private static readonly ConditionalWeakTable<object, string> ObjectKey = new();
                private static readonly ConditionalWeakTable<string, Player> StringKey = new();
                private static readonly Dictionary<IntPtr, Player> PointerDict = new();

                public static void Use()
                {
                    var local = new ConditionalWeakTable<ManagedKey, Player>();
                    _ = local;
                    _ = ManagedKeyWithIl2CppValue;
                    _ = ObjectKey;
                    _ = StringKey;
                    _ = PointerDict;
                }
            }

            public sealed class UnconstrainedGenericCache<TKey> where TKey : class
            {
                private readonly ConditionalWeakTable<TKey, object> _table = new();
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [CwtStubRef.Value]);

        var diags = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new Il2CppConditionalWeakTableAnalyzer()]);

        Assert.DoesNotContain(diags, static d => d.Id == "SPTIL027");
    }

    [Fact]
    public async Task SelfGates_OnNonIl2CppCompilation()
    {
        const string source = """
            using System.Runtime.CompilerServices;
            using EFT;

            namespace SampleMod;

            public static class Probe
            {
                private static readonly ConditionalWeakTable<Item, object> States = new();
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: false,
            extraReferences: [CwtStubRef.Value]);

        var diags = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new Il2CppConditionalWeakTableAnalyzer()]);

        Assert.DoesNotContain(diags, static d => d.Id == "SPTIL027");
    }

    [Theory]
    [InlineData("auto", false)]
    [InlineData("auto", true)]
    [InlineData("full", true)]
    [InlineData("defer", true)]
    public async Task StaysActive_AcrossAllCoexistenceModes(string mode, bool includeUpstreamGameClass)
    {
        const string source = """
            using System.Runtime.CompilerServices;
            using EFT;

            namespace SampleMod;

            public static class Probe
            {
                private static readonly ConditionalWeakTable<Item, object> States = new();
            }
            """;

        var sources = includeUpstreamGameClass
            ? new[] { source, AnalyzerTestHarness.UpstreamGameClassAttributesStubSource }
            : new[] { source };

        var compilation = AnalyzerTestHarness.CreateMultiFileModCompilation(
            sources,
            includeBepInExIl2Cpp: true,
            extraReferences: [CwtStubRef.Value]);

        var diags = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new Il2CppConditionalWeakTableAnalyzer()],
            globalOptions: AnalyzerTestHarness.CreateCoexistenceGlobalOptions(mode));

        Assert.Single(diags, static d => d.Id == "SPTIL027");
    }
}
