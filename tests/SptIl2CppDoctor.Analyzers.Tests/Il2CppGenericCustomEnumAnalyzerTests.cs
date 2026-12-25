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

    [Fact]
    public async Task Runtime1630_Exempts_RegisteredCustomEnums_IncludingNestedAndCrossFile_AndFlagsUnregistered()
    {
        const string registrationFile = """
            using Il2CppInterop.Runtime.Injection;

            namespace SampleMod;

            public static class PluginInit
            {
                public static void Load()
                {
                    EnumInjector.RegisterEnumInIl2Cpp<ERegisteredTopLevel>();
                    EnumInjector.RegisterEnumInIl2Cpp(logSuccess: false, type: typeof(RegisteredNestedInteractions.ENestedRegistered));
                    EnumInjector.RegisterEnumInIl2Cpp<ERegisteredForOps>(logSuccess: false);
                    EnumInjector.RegisterEnumInIl2Cpp<GenericOwner<int>.EState>();
                }
            }
            """;

        const string usageFile = """
            using System;
            using EFT.UI;

            namespace SampleMod;

            public enum ERegisteredTopLevel { Alpha = 1 }
            public enum ERegisteredForOps { Beta = 1 }
            public enum EUnregistered { Gamma = 1 }

            public sealed class RegisteredTopLevelInteractions : ContextInteractions<ERegisteredTopLevel>
            {
                public RegisteredTopLevelInteractions(IntPtr ptr) : base(ptr) { }
            }

            public sealed class RegisteredNestedInteractions : ContextInteractions<RegisteredNestedInteractions.ENestedRegistered>
            {
                public RegisteredNestedInteractions(IntPtr ptr) : base(ptr) { }
                public enum ENestedRegistered { Apply = 1 }
            }

            public sealed class RegisteredInterfaceImpl : Il2CppSystem.Object, IGeneratedGenericInterface<ERegisteredTopLevel>
            {
                public RegisteredInterfaceImpl(IntPtr ptr) : base(ptr) { }
                public void Handle(ERegisteredTopLevel action) => _ = action;
            }

            public sealed class UnregisteredInteractions : ContextInteractions<EUnregistered>
            {
                public UnregisteredInteractions(IntPtr ptr) : base(ptr) { }
            }

            public sealed class UnregisteredNestedInteractions : ContextInteractions<UnregisteredNestedInteractions.ENestedUnregistered>
            {
                public UnregisteredNestedInteractions(IntPtr ptr) : base(ptr) { }
                public enum ENestedUnregistered { Open = 1 }
            }

            public static class GenericOwner<T>
            {
                public enum EState { Ready = 1 }
            }

            public sealed class RegisteredClosedNestedInteractions : ContextInteractions<GenericOwner<int>.EState>
            {
                public RegisteredClosedNestedInteractions(IntPtr ptr) : base(ptr) { }
            }

            public sealed class UnregisteredClosedNestedInteractions : ContextInteractions<GenericOwner<string>.EState>
            {
                public UnregisteredClosedNestedInteractions(IntPtr ptr) : base(ptr) { }
            }

            public static class CallSites
            {
                public static void Run()
                {
                    _ = new Il2CppGenericBox<ERegisteredForOps>();
                    _ = Il2CppGenericBox<ERegisteredForOps>.DefaultValue;
                    Il2CppGenericBox<ERegisteredForOps>.Touch();
                    GeneratedHelper.Process<ERegisteredForOps>();

                    _ = new Il2CppGenericBox<EUnregistered>();
                }
            }
            """;

        var runtime1630 = AnalyzerTestHarness.CreateVersionedIl2CppInteropRuntimeReference("1.6.30.0");
        var compilation = AnalyzerTestHarness.CreateMultiFileModCompilation(
            [registrationFile, usageFile],
            includeBepInExIl2Cpp: true,
            extraReferences: [Il2CppGenericEnumStubRef.Value],
            il2CppInteropRuntimeReference: runtime1630);

        Assert.Empty(compilation.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error));

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new Il2CppGenericCustomEnumAnalyzer()],
            globalOptions: AnalyzerTestHarness.CreateCoexistenceGlobalOptions("full"));

        var sptil025 = diagnostics.Where(static d => d.Id == "SPTIL025").ToArray();
        Assert.Equal(4, sptil025.Length);
        Assert.All(sptil025, static d =>
        {
            var msg = d.GetMessage(CultureInfo.InvariantCulture);
            Assert.Contains("RegisterEnumInIl2Cpp", msg, StringComparison.Ordinal);
            Assert.DoesNotContain("incomplete native Il2CppClass", msg, StringComparison.Ordinal);
        });
        var nestedUnregistered = Assert.Single(sptil025, static d =>
            d.GetMessage(CultureInfo.InvariantCulture).Contains("ENestedUnregistered", StringComparison.Ordinal));
        Assert.Contains("circular", nestedUnregistered.GetMessage(CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("UnregisteredNestedInteractions", nestedUnregistered.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.Single(sptil025, static d =>
            d.GetMessage(CultureInfo.InvariantCulture).Contains("GenericOwner<string>.EState", StringComparison.Ordinal));
        Assert.DoesNotContain(sptil025, static d =>
            d.GetMessage(CultureInfo.InvariantCulture).Contains("ERegisteredTopLevel", StringComparison.Ordinal) ||
            d.GetMessage(CultureInfo.InvariantCulture).Contains("ENestedRegistered", StringComparison.Ordinal) ||
            d.GetMessage(CultureInfo.InvariantCulture).Contains("ERegisteredForOps", StringComparison.Ordinal) ||
            d.GetMessage(CultureInfo.InvariantCulture).Contains("GenericOwner<int>.EState", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Runtime1630_Exempts_WhenDynamicOrGenericEnumRegistrationHelperExists()
    {
        const string dynamicSource = """
            using System;
            using EFT.UI;
            using Il2CppInterop.Runtime.Injection;

            namespace SampleMod;

            public enum EAutoRegistered { One = 1 }

            public sealed class AutoRegisteredInteractions : ContextInteractions<EAutoRegistered>
            {
                public AutoRegisteredInteractions(IntPtr ptr) : base(ptr) { }
            }

            public static class EnumBootstrap
            {
                public static void RegisterAll(Type enumType) => EnumInjector.RegisterEnumInIl2Cpp(enumType);
            }
            """;

        const string genericHelperSource = """
            using System;
            using EFT.UI;
            using Il2CppInterop.Runtime.Injection;

            namespace SampleMod;

            public enum EGenericHelperRegistered { One = 1 }

            public sealed class HelperRegisteredInteractions : ContextInteractions<EGenericHelperRegistered>
            {
                public HelperRegisteredInteractions(IntPtr ptr) : base(ptr) { }
            }

            public static class EnumBootstrap
            {
                public static void Register<T>() where T : Enum => EnumInjector.RegisterEnumInIl2Cpp<T>();
            }
            """;

        const string genericTypeOfHelperSource = """
            using System;
            using EFT.UI;
            using Il2CppInterop.Runtime.Injection;

            namespace SampleMod;

            public enum ETypeOfHelperRegistered { One = 1 }

            public sealed class TypeOfHelperInteractions : ContextInteractions<ETypeOfHelperRegistered>
            {
                public TypeOfHelperInteractions(IntPtr ptr) : base(ptr) { }
            }

            public static class EnumBootstrap
            {
                public static void Register<T>() where T : Enum => EnumInjector.RegisterEnumInIl2Cpp(typeof(T));
            }
            """;

        var runtime1630 = AnalyzerTestHarness.CreateVersionedIl2CppInteropRuntimeReference("1.6.30.0");

        foreach (var src in new[] { dynamicSource, genericHelperSource, genericTypeOfHelperSource })
        {
            var compilation = AnalyzerTestHarness.CreateModCompilation(
                src,
                includeBepInExIl2Cpp: true,
                extraReferences: [Il2CppGenericEnumStubRef.Value],
                il2CppInteropRuntimeReference: runtime1630);

            Assert.Empty(compilation.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error));

            var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
                compilation,
                [new Il2CppGenericCustomEnumAnalyzer()],
                globalOptions: AnalyzerTestHarness.CreateCoexistenceGlobalOptions("full"));

            Assert.DoesNotContain(diagnostics, static d => d.Id == "SPTIL025");
        }
    }

    [Fact]
    public async Task Runtime1629_StillFlags_CustomEnums_EvenWhenRegisteredViaEnumInjector()
    {
        const string source = """
            using System;
            using EFT.UI;
            using Il2CppInterop.Runtime.Injection;

            namespace SampleMod;

            public enum ERegisteredOn1629 { Open = 1 }

            public sealed class LegacyRuntimeInteractions : ContextInteractions<ERegisteredOn1629>
            {
                public LegacyRuntimeInteractions(IntPtr ptr) : base(ptr) { }
            }

            public static class PluginInit
            {
                public static void Load()
                {
                    EnumInjector.RegisterEnumInIl2Cpp<ERegisteredOn1629>();
                }
            }
            """;

        var runtime1629 = AnalyzerTestHarness.CreateVersionedIl2CppInteropRuntimeReference("1.6.29.0");
        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [Il2CppGenericEnumStubRef.Value],
            il2CppInteropRuntimeReference: runtime1629);

        Assert.Empty(compilation.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error));

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new Il2CppGenericCustomEnumAnalyzer()],
            globalOptions: AnalyzerTestHarness.CreateCoexistenceGlobalOptions("full"));

        var diag = Assert.Single(diagnostics, static d => d.Id == "SPTIL025");
        var msg = diag.GetMessage(CultureInfo.InvariantCulture);
        Assert.Contains("1.6.30", msg, StringComparison.Ordinal);
        Assert.Contains("ERegisteredOn1629", msg, StringComparison.Ordinal);
    }
}
