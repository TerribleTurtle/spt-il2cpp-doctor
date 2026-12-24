using System.Globalization;
using Microsoft.CodeAnalysis;
using SptIl2CppDoctor.Analyzers.Tests.TestHelpers;
using Xunit;

namespace SptIl2CppDoctor.Analyzers.Tests;

public sealed class Il2CppGenericCustomEnumAnalyzerTests
{
    internal const string Il2CppGenericEnumStubSource = """
        using System;
        using Il2CppInterop.Common.Attributes;
        using Il2CppInterop.Runtime.InteropTypes;

        namespace Il2CppInterop.Runtime.Injection
        {
            public static class EnumInjector
            {
                public static void RegisterEnumInIl2Cpp<T>() where T : Enum { }
                public static void InjectEnumValues<T>(System.Collections.Generic.Dictionary<string, object> values) where T : Enum => _ = values;
            }
        }

        namespace EFT.InventoryLogic
        {
            [OriginalName("Assembly-CSharp.dll", "EFT.InventoryLogic", "EItemInfoButton")]
            public enum EItemInfoButton
            {
                Inspect = 0,
                Examine = 1,
            }
        }

        namespace EFT.UI
        {
            public class ContextInteractions<T> : Il2CppSystem.Object where T : struct, Enum
            {
                private static readonly IntPtr NativeClassPtr = new IntPtr(1);
                public ContextInteractions(IntPtr ptr) : base(ptr) => _ = NativeClassPtr;
            }

            public interface IGeneratedGenericInterface<T> : IIl2CppObjectBase where T : struct, Enum
            {
                [CallerCount(0)]
                void Handle(T action);
            }

            public class Il2CppGenericBox<T> : Il2CppSystem.Object
            {
                private static readonly IntPtr NativeClassPtr = new IntPtr(1);
                public Il2CppGenericBox(IntPtr ptr) : base(ptr) => _ = NativeClassPtr;
                public Il2CppGenericBox() : base(IntPtr.Zero) => _ = NativeClassPtr;
                public static int DefaultValue => 42;
                public static void Touch() { }
            }

            public static class GeneratedHelper
            {
                private static readonly IntPtr NativeClassPtr = new IntPtr(1);
                public static void Process<T>() => _ = NativeClassPtr;
            }
        }
        """;

    internal static readonly Lazy<PortableExecutableReference> Il2CppGenericEnumStubRef = new(() =>
        AnalyzerTestHarness.CompileInteropStubReference("Il2CppGenericEnumStubs", Il2CppGenericEnumStubSource));

    [Fact]
    public async Task Flags_NestedCircularEnum_TopLevelEnum_AndGenericInterface_InBaseLists()
    {
        const string source = """
            using System;
            using EFT.UI;

            namespace SampleMod;

            public enum ETopLevelAction
            {
                Repair = 0,
                Insure = 1,
            }

            public sealed class InsuranceInteractions : ContextInteractions<InsuranceInteractions.EInsuranceAction>
            {
                public InsuranceInteractions(IntPtr ptr) : base(ptr) { }

                public enum EInsuranceAction
                {
                    Insure = 0,
                }
            }

            public sealed class TopLevelInteractions : ContextInteractions<ETopLevelAction>
            {
                public TopLevelInteractions(IntPtr ptr) : base(ptr) { }
            }

            public sealed class CustomInterfaceImpl : Il2CppSystem.Object, IGeneratedGenericInterface<ETopLevelAction>
            {
                public CustomInterfaceImpl(IntPtr ptr) : base(ptr) { }
                public void Handle(ETopLevelAction action) => _ = action;
            }

            public abstract class OpenManagedWrapper<TEnum> : ContextInteractions<TEnum>
                where TEnum : struct, Enum
            {
                protected OpenManagedWrapper(IntPtr ptr) : base(ptr) { }
            }

            public sealed class ClosedViaManagedWrapper : OpenManagedWrapper<ClosedViaManagedWrapper.EWrappedAction>
            {
                public ClosedViaManagedWrapper(IntPtr ptr) : base(ptr) { }

                public enum EWrappedAction
                {
                    Apply = 0,
                }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [Il2CppGenericEnumStubRef.Value]);

        Assert.Empty(compilation.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error));

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new Il2CppGenericCustomEnumAnalyzer()]);

        var sptil025 = diagnostics.Where(static d => d.Id == "SPTIL025").ToArray();
        Assert.Equal(4, sptil025.Length);
        Assert.All(sptil025, static d => Assert.Equal(DiagnosticSeverity.Warning, d.Severity));

        var wrappedDiag = Assert.Single(sptil025, static d =>
            d.GetMessage(CultureInfo.InvariantCulture).Contains("EWrappedAction", StringComparison.Ordinal));
        Assert.Contains("circular", wrappedDiag.GetMessage(CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase);

        var nestedDiag = Assert.Single(sptil025, static d =>
            d.GetMessage(CultureInfo.InvariantCulture).Contains("EInsuranceAction", StringComparison.Ordinal));
        var nestedMsg = nestedDiag.GetMessage(CultureInfo.InvariantCulture);
        Assert.Contains("circular", nestedMsg, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Il2CppClassPointerStore", nestedMsg, StringComparison.Ordinal);

        var topLevelBaseDiag = Assert.Single(sptil025, static d =>
            d.GetMessage(CultureInfo.InvariantCulture).Contains("ContextInteractions", StringComparison.Ordinal) &&
            d.GetMessage(CultureInfo.InvariantCulture).Contains("ETopLevelAction", StringComparison.Ordinal));
        Assert.DoesNotContain("circular", topLevelBaseDiag.GetMessage(CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase);

        Assert.Single(sptil025, static d =>
            d.GetMessage(CultureInfo.InvariantCulture).Contains("IGeneratedGenericInterface", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Flags_ObjectCreation_StaticProperty_AndMethodCalls_InFullMode()
    {
        const string source = """
            using EFT.UI;

            namespace SampleMod;

            public enum ECustomAction
            {
                One = 1,
            }

            public static class CallSites
            {
                public static void Run()
                {
                    _ = new Il2CppGenericBox<ECustomAction>();
                    _ = Il2CppGenericBox<ECustomAction>.DefaultValue;
                    Il2CppGenericBox<ECustomAction>.Touch();
                    GeneratedHelper.Process<ECustomAction>();
                }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [Il2CppGenericEnumStubRef.Value]);

        Assert.Empty(compilation.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error));

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new Il2CppGenericCustomEnumAnalyzer()],
            globalOptions: AnalyzerTestHarness.CreateCoexistenceGlobalOptions("full"));

        var sptil025 = diagnostics.Where(static d => d.Id == "SPTIL025").ToArray();
        Assert.Equal(4, sptil025.Length);
        Assert.All(sptil025, static d => Assert.Equal(DiagnosticSeverity.Warning, d.Severity));
    }

    [Fact]
    public async Task Exempts_BuiltInInteropEnums_ManagedGenerics_Il2CppRuntimeHelpers_TypeParameters_AndNonIl2Cpp()
    {
        const string source = """
            using System;
            using System.Collections.Generic;
            using EFT.InventoryLogic;
            using EFT.UI;
            using Il2CppInterop.Runtime.Injection;
            using Il2CppInterop.Runtime.InteropTypes.Arrays;
            using Il2CppInterop.Runtime.InteropTypes.Fields;

            namespace SampleMod;

            public enum ECustomLocal
            {
                Alpha = 1,
            }

            public class ManagedGenericBase<T> where T : struct, Enum
            {
                public static int Count => 1;
                public static void Ping() { }
            }

            public sealed class BuiltInEnumInteractions : ContextInteractions<EItemInfoButton>
            {
                public BuiltInEnumInteractions(IntPtr ptr) : base(ptr) { }
            }

            public sealed class ManagedGenericDerived : ManagedGenericBase<ECustomLocal>
            {
            }

            public abstract class OpenGenericWrapper<TEnum> : ContextInteractions<TEnum>
                where TEnum : struct, Enum
            {
                protected OpenGenericWrapper(IntPtr ptr) : base(ptr) { }
            }

            public sealed class SafeUsages
            {
                public readonly Il2CppValueField<ECustomLocal>? Field;

                public static void Run()
                {
                    _ = new Il2CppGenericBox<EItemInfoButton>();
                    _ = Il2CppGenericBox<EItemInfoButton>.DefaultValue;
                    Il2CppGenericBox<EItemInfoButton>.Touch();
                    GeneratedHelper.Process<EItemInfoButton>();

                    EnumInjector.RegisterEnumInIl2Cpp<ECustomLocal>();
                    EnumInjector.InjectEnumValues<EItemInfoButton>(new Dictionary<string, object>());

                    _ = new Il2CppValueField<ECustomLocal>();
                    _ = new Il2CppStructArray<ECustomLocal>(4);

                    _ = new List<ECustomLocal>();
                    _ = new ManagedGenericBase<ECustomLocal>();
                    _ = ManagedGenericBase<ECustomLocal>.Count;
                    ManagedGenericBase<ECustomLocal>.Ping();
                }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [Il2CppGenericEnumStubRef.Value]);

        Assert.Empty(compilation.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error));

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new Il2CppGenericCustomEnumAnalyzer()],
            globalOptions: AnalyzerTestHarness.CreateCoexistenceGlobalOptions("full"));

        Assert.DoesNotContain(diagnostics, static d => d.Id == "SPTIL025");

        // Self-gating on non-IL2CPP projects
        const string nonIl2CppSource = """
            using System;
            using EFT.UI;

            namespace NonIl2CppMod;

            public enum EDormantEnum { A = 1 }

            public sealed class DormantInteractions : ContextInteractions<EDormantEnum>
            {
                public DormantInteractions(IntPtr ptr) : base(ptr) { }
            }
            """;

        var nonIl2CppComp = AnalyzerTestHarness.CreateModCompilation(
            nonIl2CppSource,
            includeBepInExIl2Cpp: false,
            extraReferences: [Il2CppGenericEnumStubRef.Value]);

        var nonIl2CppDiags = await AnalyzerTestHarness.RunAnalyzersAsync(
            nonIl2CppComp,
            [new Il2CppGenericCustomEnumAnalyzer()],
            globalOptions: AnalyzerTestHarness.CreateCoexistenceGlobalOptions("full"));

        Assert.DoesNotContain(nonIl2CppDiags, static d => d.Id == "SPTIL025");
    }
}
