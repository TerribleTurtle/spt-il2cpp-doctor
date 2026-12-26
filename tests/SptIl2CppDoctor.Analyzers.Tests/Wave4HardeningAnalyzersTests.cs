using System.Globalization;
using Microsoft.CodeAnalysis;
using SptIl2CppDoctor.Analyzers.Tests.TestHelpers;
using SptIl2CppDoctor.CodeFixes;
using Xunit;

namespace SptIl2CppDoctor.Analyzers.Tests;

public sealed class Wave4HardeningAnalyzersTests
{
    private const string Wave4StubSource = """
        using System;
        using Il2CppInterop.Common.Attributes;
        using Il2CppInterop.Runtime.InteropTypes;
        using Il2CppInterop.Runtime.InteropTypes.Arrays;

        namespace EFT
        {
            public interface IItemOwner : IIl2CppObjectBase
            {
                IntPtr Pointer { get; }
            }

            public class GameNode : Il2CppSystem.Object
            {
                private static readonly IntPtr NativeMethodInfoPtr_Stub = new IntPtr(1);
                public GameNode(IntPtr ptr) : base(ptr) => _ = NativeMethodInfoPtr_Stub;
            }

            public static class GameNodeExtensions
            {
                public static T AddDisposable<T>(this GameNode node, T disposable) => disposable;
                public static void AddDisposable(this GameNode node, Il2CppSystem.Action action) { }
            }

            public class TargetWithNonPublicAndIndexer : Il2CppSystem.Object
            {
                private static readonly IntPtr NativeMethodInfoPtr_Stub = new IntPtr(1);
                public TargetWithNonPublicAndIndexer(IntPtr ptr) : base(ptr) => _ = NativeMethodInfoPtr_Stub;

                internal void InternalTakeSpan(ReadOnlySpan<byte> data) { }
                private void PrivateTakeManagedObject(object value) { }
                public int this[ReadOnlySpan<byte> key] => 0;
                public void TakeList(Il2CppSystem.Collections.Generic.List<Il2CppSystem.Object> items) { }
            }
        }
        """;

    private static readonly Lazy<PortableExecutableReference> Wave4StubRef = new(() =>
        AnalyzerTestHarness.CompileInteropStubReference("Wave4Stubs", Wave4StubSource));

    [Fact]
    public async Task Sptil020_AbstractGenericBase_WithDerivedConstructorBody_DoesNotFalsePositiveOnConcreteSubclass()
    {
        const string source = """
            using System;
            using Il2CppInterop.Runtime.Injection;
            using UnityEngine;

            namespace SampleMod;

            public abstract class GenericBase<T> : MonoBehaviour
            {
                protected GenericBase(IntPtr ptr) : base(ptr) { }

                protected GenericBase(IntPtr ptr, T payload) : base(ptr)
                {
                    ClassInjector.DerivedConstructorBody(this);
                }
            }

            public sealed class ConcreteDerived : GenericBase<int>
            {
                public ConcreteDerived(IntPtr ptr) : base(ptr) { }

                public ConcreteDerived(int value)
                    : base(ClassInjector.DerivedConstructorPointer<ConcreteDerived>(), value)
                {
                }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(source, includeBepInExIl2Cpp: true);
        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new ClassInjectionAnalyzer()]);

        Assert.DoesNotContain(diagnostics, static d => d.Id == "SPTIL020");
        // Both abstract generic base and concrete subclass of closed generic base now trigger SPTIL030 (ClassInjector rejects Type.IsGenericType on bases).
        Assert.Equal(2, diagnostics.Count(static d => d.Id == "SPTIL030"));
    }

    [Fact]
    public async Task Sptil020_TryCatchFallthrough_AndBreakInsideLoopOrSwitch_FlagsMissingBodyCall()
    {
        const string source = """
            using System;
            using Il2CppInterop.Runtime.Injection;
            using UnityEngine;

            namespace SampleMod;

            public sealed class BadTryCatch : MonoBehaviour
            {
                public BadTryCatch(IntPtr ptr) : base(ptr) { }
                public BadTryCatch() : base(ClassInjector.DerivedConstructorPointer<BadTryCatch>())
                {
                    try
                    {
                        MayThrow();
                        ClassInjector.DerivedConstructorBody(this);
                    }
                    catch
                    {
                        Log();
                    }
                }
                private static void MayThrow() { }
                private static void Log() { }
            }

            public sealed class GoodTryCatch : MonoBehaviour
            {
                public GoodTryCatch(IntPtr ptr) : base(ptr) { }
                public GoodTryCatch() : base(ClassInjector.DerivedConstructorPointer<GoodTryCatch>())
                {
                    try
                    {
                        MayThrow();
                        ClassInjector.DerivedConstructorBody(this);
                    }
                    catch
                    {
                        ClassInjector.DerivedConstructorBody(this);
                    }
                }
                private static void MayThrow() { }
            }

            public sealed class BadDoWhileBreak : MonoBehaviour
            {
                public BadDoWhileBreak(IntPtr ptr) : base(ptr) { }
                public BadDoWhileBreak(bool skip) : base(ClassInjector.DerivedConstructorPointer<BadDoWhileBreak>())
                {
                    do
                    {
                        if (skip)
                        {
                            break;
                        }

                        ClassInjector.DerivedConstructorBody(this);
                    } while (false);
                }
            }

            public sealed class BadDoWhileContinue : MonoBehaviour
            {
                public BadDoWhileContinue(IntPtr ptr) : base(ptr) { }
                public BadDoWhileContinue(bool skip) : base(ClassInjector.DerivedConstructorPointer<BadDoWhileContinue>())
                {
                    do
                    {
                        if (skip)
                        {
                            continue;
                        }

                        ClassInjector.DerivedConstructorBody(this);
                    } while (false);
                }
            }

            public sealed class BadSwitchBreak : MonoBehaviour
            {
                public BadSwitchBreak(IntPtr ptr) : base(ptr) { }
                public BadSwitchBreak(int mode, bool skip) : base(ClassInjector.DerivedConstructorPointer<BadSwitchBreak>())
                {
                    switch (mode)
                    {
                        case 1:
                            if (skip)
                            {
                                break;
                            }

                            ClassInjector.DerivedConstructorBody(this);
                            break;
                        default:
                            ClassInjector.DerivedConstructorBody(this);
                            break;
                    }
                }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(source, includeBepInExIl2Cpp: true);
        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new ClassInjectionAnalyzer()]);

        var sptil020 = diagnostics.Where(static d => d.Id == "SPTIL020").ToArray();
        Assert.Equal(4, sptil020.Length);
        Assert.Contains(sptil020, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("BadTryCatch", StringComparison.Ordinal));
        Assert.Contains(sptil020, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("BadDoWhileBreak", StringComparison.Ordinal));
        Assert.Contains(sptil020, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("BadDoWhileContinue", StringComparison.Ordinal));
        Assert.Contains(sptil020, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("BadSwitchBreak", StringComparison.Ordinal));
        Assert.DoesNotContain(sptil020, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("GoodTryCatch", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Sptil028_CrossCompilationPrivateProbe_MakeGenericTypeArgs_AndIndexerMetadataName()
    {
        const string source = """
            using System;
            using System.Reflection;
            using EFT;

            namespace SampleMod;

            public static class ProbeChecks
            {
                public static void Check()
                {
                    // Real non-public CLR-typed methods in referenced interop assembly must NOT false-positive
                    _ = typeof(TargetWithNonPublicAndIndexer).GetMethod(
                        "InternalTakeSpan",
                        BindingFlags.Instance | BindingFlags.NonPublic,
                        null,
                        new[] { typeof(ReadOnlySpan<byte>) },
                        null);
                    _ = typeof(TargetWithNonPublicAndIndexer).GetMethod(
                        "PrivateTakeManagedObject",
                        BindingFlags.Instance | BindingFlags.NonPublic,
                        null,
                        new[] { typeof(object) },
                        null);

                    // Real CLR-typed indexer queried by metadata name "Item" must NOT false-positive
                    _ = typeof(TargetWithNonPublicAndIndexer).GetProperty(
                        "Item",
                        typeof(int),
                        new[] { typeof(ReadOnlySpan<byte>) });

                    // MakeGenericType with CLR System.Object type argument MUST be flagged (not discarded)
                    _ = typeof(TargetWithNonPublicAndIndexer).GetMethod(
                        "TakeList",
                        new[] { typeof(Il2CppSystem.Collections.Generic.List<>).MakeGenericType(typeof(object)) });
                }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [Wave4StubRef.Value]);

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new Il2CppReflectionTypeArrayAnalyzer()]);

        var hits = diagnostics.Where(static d => d.Id == "SPTIL028").ToArray();
        var hit = Assert.Single(hits);
        Assert.Contains("TakeList", hit.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sptil010_And_Sptil017_ParenthesizedIntPtr_HandledConsistently()
    {
        const string source = """
            using System;
            using UnityEngine;

            namespace SampleMod;

            public sealed class ValidParenthesizedPtr : MonoBehaviour
            {
                public ValidParenthesizedPtr(IntPtr ptr) : base((ptr)) { }
            }

            public sealed class BadParenthesizedZero : MonoBehaviour
            {
                public BadParenthesizedZero(IntPtr ptr) : base(ptr) { }
                public BadParenthesizedZero() : base((IntPtr.Zero)) { }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(source, includeBepInExIl2Cpp: true);
        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new ClassInjectionAnalyzer()]);

        Assert.DoesNotContain(diagnostics, static d => d.Id == "SPTIL010");
        var sptil017 = Assert.Single(diagnostics, static d => d.Id == "SPTIL017");
        Assert.Contains("BadParenthesizedZero", sptil017.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sptil010_CodeFix_DeclinesGenericAndPrimaryCtorManagedBases()
    {
        const string source = """
            using System;
            using UnityEngine;

            namespace SampleMod;

            public abstract class GenericBase<T> : MonoBehaviour
            {
            }

            public sealed class DerivedFromGeneric : GenericBase<int>
            {
            }

            public class PrimaryCtorBase(int seed) : MonoBehaviour
            {
                public int Seed => seed;
            }

            public sealed class DerivedFromPrimary : PrimaryCtorBase
            {
                public DerivedFromPrimary() : base(1) { }
            }
            """;

        var actions0 = await CodeFixTestHarness.GetRegisteredCodeActionsAsync(
            source,
            new ClassInjectionAnalyzer(),
            new IntPtrConstructorCodeFixProvider(),
            diagnosticIndex: 0);
        var actions1 = await CodeFixTestHarness.GetRegisteredCodeActionsAsync(
            source,
            new ClassInjectionAnalyzer(),
            new IntPtrConstructorCodeFixProvider(),
            diagnosticIndex: 1);

        // Neither DerivedFromGeneric nor DerivedFromPrimary has a valid base(IntPtr) constructor to chain to.
        Assert.Empty(actions0);
        Assert.Empty(actions1);
    }

    [Fact]
    public async Task Sptil014_CodeFix_FixesReducedExtensionMethodSyntax()
    {
        const string source = """
            using EFT;

            namespace SampleMod;

            public static class Usage
            {
                public static void Wire(GameNode node)
                {
                    node.AddDisposable(() => { });
                }
            }
            """;

        var fixedSource = await CodeFixTestHarness.ApplySingleFixAsync(
            source,
            new AddDisposableAnalyzer(),
            new AddDisposableActionCastCodeFixProvider(),
            extraReferences: [Wave4StubRef.Value]);

        Assert.Contains("(Il2CppSystem.Action)", fixedSource, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sptil003_CodeFix_DeclinesCompoundAndUnparseableRanges()
    {
        const string source = """
            using BepInEx;
            using BepInEx.Unity.IL2CPP;

            namespace SampleMod;

            [BepInPlugin("com.author.mod", "Mod", "1.0.0")]
            [BepInDependency("com.other.dep1", ">=3.5.0 <4.0.0.0")]
            [BepInDependency("com.other.dep2", "~>3.5.0")]
            public sealed class MyPlugin : BasePlugin
            {
                public override void Load() { }
            }
            """;

        var actions0 = await CodeFixTestHarness.GetRegisteredCodeActionsAsync(
            source,
            new BepInDependencyAnalyzer(),
            new BepInDependencyCodeFixProvider(),
            diagnosticIndex: 0);
        var actions1 = await CodeFixTestHarness.GetRegisteredCodeActionsAsync(
            source,
            new BepInDependencyAnalyzer(),
            new BepInDependencyCodeFixProvider(),
            diagnosticIndex: 1);

        Assert.Empty(actions0);
        Assert.Empty(actions1);
    }

    [Fact]
    public async Task Sptil029_ExplicitIEquatableEquals_DoesNotFalsePositive()
    {
        const string source = """
            using System;
            using EFT;

            namespace SampleMod;

            public sealed class ExplicitEq : Il2CppSystem.Object, IEquatable<IItemOwner>
            {
                public ExplicitEq(IntPtr ptr) : base(ptr) { }

                bool IEquatable<IItemOwner>.Equals(IItemOwner? other)
                {
                    if (ReferenceEquals(this, other))
                    {
                        return true;
                    }

                    return other is not null && Pointer == other.Pointer;
                }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [Wave4StubRef.Value]);

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new Il2CppInterfaceEqualityAnalyzer()]);

        Assert.DoesNotContain(diagnostics, static d => d.Id == "SPTIL029");
    }

    [Fact]
    public async Task Sptil011_BaseClassHelperInvokingBaseConstructor_DoesNotFalsePositive()
    {
        const string source = """
            using System;
            using Il2CppInterop.Runtime.Injection;
            using UnityEngine;

            namespace SampleMod;

            public class ManagedBase : MonoBehaviour
            {
                public ManagedBase(IntPtr ptr) : base(ptr) { }

                protected void InitNativeBase()
                {
                    ClassInjector.InvokeBaseConstructor(this, Array.Empty<object>());
                }
            }

            public sealed class ManagedDerived : ManagedBase
            {
                public ManagedDerived(IntPtr ptr) : base(ptr) { }

                public ManagedDerived() : base(ClassInjector.DerivedConstructorPointer<ManagedDerived>())
                {
                    InitNativeBase();
                    ClassInjector.DerivedConstructorBody(this);
                }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(source, includeBepInExIl2Cpp: true);
        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new ClassInjectionAnalyzer()]);

        Assert.DoesNotContain(diagnostics, static d => d.Id == "SPTIL011");
    }
}
