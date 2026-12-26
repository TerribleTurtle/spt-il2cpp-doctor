using System.Globalization;
using Microsoft.CodeAnalysis;
using SptIl2CppDoctor.Analyzers.Tests.TestHelpers;
using Xunit;

namespace SptIl2CppDoctor.Analyzers.Tests;

public sealed class Il2CppFieldReflectionAnalyzerTests
{
    private const string SyntheticInteropSource = """
        using System;
        using Il2CppInterop.Common.Attributes;
        using Il2CppInterop.Runtime.InteropTypes;

        namespace UnityEngine
        {
            public struct Vector3
            {
                public float x;
                public float y;
                public float z;
            }
        }

        namespace EFT
        {
            public enum EPlayerSide
            {
                Usec = 1,
                Bear = 2,
            }

            public interface IPlayer : IIl2CppObjectBase
            {
                string ProfileId { get; }
            }

            [OriginalName("Assembly-CSharp.dll", "EFT", "BaseScreen")]
            public class BaseScreen : UnityEngine.MonoBehaviour
            {
                private static readonly IntPtr NativeClassPtr = new IntPtr(1);
                public const int BaseVersion = 5;
                private const string BaseInternalTag = "base-screen";

                public BaseScreen(IntPtr ptr) : base(ptr) { _ = NativeClassPtr; _ = BaseInternalTag; }
            }
        }

        namespace EFT.UI
        {
            [OriginalName("Assembly-CSharp.dll", "EFT.UI", "EquipmentTab")]
            public class EquipmentTab : EFT.BaseScreen
            {
                private static readonly IntPtr NativeClassPtr = new IntPtr(10);
                private static readonly IntPtr NativeFieldInfoPtr__slotViews = new IntPtr(11);
                private static readonly IntPtr NativeFieldOffset__slotViews = new IntPtr(12);
                private static readonly IntPtr NativeMethodInfoPtr_Awake = new IntPtr(13);
                private static readonly IntPtr NativeDirectCallPtr_Awake = new IntPtr(14);
                private static readonly IntPtr NativeInterfaceMethodInfoPtr_Show = new IntPtr(15);

                public const int MaxSlots = 16;
                private const string InternalTag = "equip";

                public EquipmentTab(IntPtr ptr) : base(ptr)
                {
                    _ = NativeClassPtr;
                    _ = NativeDirectCallPtr_Awake;
                    _ = NativeInterfaceMethodInfoPtr_Show;
                }

                public object? _slotViews
                {
                    get { _ = NativeFieldInfoPtr__slotViews; _ = NativeFieldOffset__slotViews; return null; }
                    set { _ = NativeFieldOffset__slotViews; }
                }

                public object? _armbandSlot { get; set; }
                public static int _staticCount { get; set; }

                [CallerCount(0)]
                public void Awake()
                {
                    _ = NativeMethodInfoPtr_Awake;
                    _ = InternalTag;
                }

                [OriginalName("Assembly-CSharp.dll", "EFT.UI", "SlotView")]
                public class SlotView : Il2CppSystem.Object
                {
                    private static readonly IntPtr NativeClassPtr = new IntPtr(20);
                    public const int NestedConst = 99;
                    public SlotView(IntPtr ptr) : base(ptr) => _ = NativeClassPtr;
                    public object? _item { get; set; }
                }
            }
        }
        """;

    private const string ExternalManagedModSource = """
        using System;
        using EFT.UI;

        namespace ExternalModLib
        {
            public class ExternalManagedTab : EquipmentTab
            {
                private int _managedState;

                public ExternalManagedTab(IntPtr ptr) : base(ptr)
                {
                    _ = _managedState;
                }
            }
        }
        """;

    private static readonly Lazy<MetadataReference> FullInteropRef = new(() =>
        AnalyzerTestHarness.CompileInteropStubReference("Assembly-CSharp", SyntheticInteropSource, metadataOnly: false));

    private static readonly Lazy<MetadataReference> GameLibsStubRef = new(() =>
        AnalyzerTestHarness.CompileInteropStubReference("Assembly-CSharp", SyntheticInteropSource, metadataOnly: true));

    private static PortableExecutableReference CreateExternalManagedModRef(MetadataReference interopRef)
    {
        var comp = AnalyzerTestHarness.CreateModCompilation(
            ExternalManagedModSource,
            includeBepInExIl2Cpp: true,
            extraReferences: [interopRef]);
        using var ms = new MemoryStream();
        var emit = comp.Emit(ms);
        Assert.True(emit.Success, string.Join(Environment.NewLine, emit.Diagnostics));
        return MetadataReference.CreateFromImage(ms.ToArray());
    }

    [Fact]
    public async Task SelfGate_WithoutBepInExIl2CppReference_EmitsZeroDiagnostics()
    {
        const string source = """
            using System;
            using System.Reflection;
            using EFT.UI;
            using HarmonyLib;

            namespace Mono41Mod;

            public static class LegacyPatch
            {
                private static readonly FieldInfo? SlotViews = AccessTools.Field(typeof(EquipmentTab), "_slotViews");
                private static readonly FieldInfo? Direct = typeof(EquipmentTab).GetField("_slotViews", BindingFlags.Instance | BindingFlags.NonPublic);
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: false,
            includeLegacyMonoBepInEx: true,
            extraReferences: [FullInteropRef.Value]);

        Assert.Empty(compilation.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error));

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new Il2CppFieldReflectionAnalyzer()]);

        Assert.Empty(diagnostics);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Sptil021_FlagsAllAccessToolsFieldLookupApis_AcrossFullInteropAndGameLibsRefStubs(bool useGameLibsRefStub)
    {
        var interopRef = useGameLibsRefStub ? GameLibsStubRef.Value : FullInteropRef.Value;

        const string source = """
            using System.Reflection;
            using EFT.UI;
            using HarmonyLib;

            namespace SampleMod;

            public static class AccessToolsFieldTraps
            {
                public static void Run(EquipmentTab tab, string dynamicName)
                {
                    _ = AccessTools.Field(typeof(EquipmentTab), "_slotViews");
                    _ = AccessTools.Field("EFT.UI.EquipmentTab:_slotViews");
                    _ = AccessTools.Field(typeof(EquipmentTab), dynamicName);
                    _ = AccessTools.DeclaredField(typeof(EquipmentTab), "_armbandSlot");
                    _ = AccessTools.DeclaredField(typeof(EquipmentTab), 0);
                    _ = AccessTools.DeclaredField("EFT.UI.EquipmentTab:_armbandSlot");
                    _ = AccessTools.FieldRefAccess<EquipmentTab, object>("_slotViews");
                    _ = AccessTools.FieldRefAccess<EquipmentTab, object>(tab, "_slotViews");
                    _ = AccessTools.FieldRefAccess<object>(typeof(EquipmentTab), "_slotViews");
                    _ = AccessTools.FieldRefAccess<object>("EFT.UI.EquipmentTab:_slotViews");
                    _ = AccessTools.StaticFieldRefAccess<EquipmentTab, int>("_staticCount");
                    _ = AccessTools.StaticFieldRefAccess<int>(typeof(EquipmentTab), "_staticCount");
                    _ = AccessTools.StaticFieldRefAccess<int>("EFT.UI.EquipmentTab:_staticCount");
                    _ = AccessTools.GetDeclaredFields(typeof(EquipmentTab));
                    _ = AccessTools.GetFieldNames(typeof(EquipmentTab));
                }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [interopRef]);

        Assert.Empty(compilation.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error));

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new Il2CppFieldReflectionAnalyzer()]);

        Assert.Equal(15, diagnostics.Length);
        Assert.All(diagnostics, static d =>
        {
            Assert.Equal("SPTIL021", d.Id);
            Assert.Equal(DiagnosticSeverity.Warning, d.Severity);
            Assert.Contains("EquipmentTab", d.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Sptil021_FlagsSystemTypeTypeInfoIReflectAndRuntimeReflectionExtensions_AcrossFullInteropAndGameLibsRefStubs(bool useGameLibsRefStub)
    {
        var interopRef = useGameLibsRefStub ? GameLibsStubRef.Value : FullInteropRef.Value;

        const string source = """
            using System;
            using System.Reflection;
            using EFT.UI;
            using HarmonyLib;

            namespace SampleMod;

            public static class BclFieldReflectionTraps
            {
                public static void Run(string dynamicName)
                {
                    // Direct System.Type
                    _ = typeof(EquipmentTab).GetField("_slotViews");
                    _ = typeof(EquipmentTab).GetField("_slotViews", BindingFlags.Instance | BindingFlags.NonPublic);
                    _ = typeof(EquipmentTab).GetField(dynamicName, BindingFlags.Instance | BindingFlags.NonPublic);
                    _ = typeof(EquipmentTab).GetFields();
                    _ = typeof(EquipmentTab).GetFields(BindingFlags.Instance | BindingFlags.NonPublic);
                    _ = typeof(EquipmentTab).GetFields(BindingFlags.Static | BindingFlags.Public);

                    // Single-block local Type
                    var tabType = typeof(EquipmentTab);
                    _ = tabType.GetField("_armbandSlot", BindingFlags.Instance | BindingFlags.NonPublic);

                    // TypeInfo (direct & single-block local)
                    _ = typeof(EquipmentTab).GetTypeInfo().GetDeclaredField("_slotViews");
                    var tabInfo = typeof(EquipmentTab).GetTypeInfo();
                    _ = tabInfo.GetField("_armbandSlot");
                    _ = tabInfo.GetFields(BindingFlags.Instance | BindingFlags.Public);

                    // IReflect (cast & single-block local)
                    _ = ((IReflect)typeof(EquipmentTab)).GetField("_slotViews", BindingFlags.Instance | BindingFlags.NonPublic);
                    IReflect reflectTarget = typeof(EquipmentTab);
                    _ = reflectTarget.GetFields(BindingFlags.Instance | BindingFlags.NonPublic);

                    // RuntimeReflectionExtensions (extension & static invocation)
                    _ = typeof(EquipmentTab).GetRuntimeField("_slotViews");
                    _ = RuntimeReflectionExtensions.GetRuntimeField(typeof(EquipmentTab), "_armbandSlot");
                    _ = typeof(EquipmentTab).GetRuntimeFields();

                    // Static type lookup via Type.GetType / AccessTools.TypeByName
                    _ = Type.GetType("EFT.UI.EquipmentTab")?.GetField("_slotViews");
                    _ = AccessTools.TypeByName("EFT.UI.EquipmentTab")?.GetFields();
                }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [interopRef]);

        Assert.Empty(compilation.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error));

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new Il2CppFieldReflectionAnalyzer()]);

        Assert.Equal(17, diagnostics.Length);
        Assert.All(diagnostics, static d =>
        {
            Assert.Equal("SPTIL021", d.Id);
            Assert.Equal(DiagnosticSeverity.Warning, d.Severity);
            Assert.Contains("EquipmentTab", d.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Sptil021_EnforcesAllFalsePositiveGuards_AcrossFullInteropAndGameLibsRefStubs(bool useGameLibsRefStub)
    {
        var interopRef = useGameLibsRefStub ? GameLibsStubRef.Value : FullInteropRef.Value;
        var externalModRef = CreateExternalManagedModRef(interopRef);

        const string source = """
            using System;
            using System.Reflection;
            using EFT;
            using EFT.UI;
            using ExternalModLib;
            using HarmonyLib;
            using Il2CppInterop.Runtime;
            using Il2CppInterop.Runtime.InteropTypes;
            using UnityEngine;

            namespace SampleMod;

            public struct NatPunchServerConfigModel
            {
                public bool Enable;
                public int Port;
            }

            public sealed class PlainManagedHelper
            {
                private int _counter;
                public int Counter => _counter;
            }

            public sealed class InjectedTab : EquipmentTab
            {
                private int _customCounter;
                public InjectedTab(IntPtr ptr) : base(ptr) { _ = _customCounter; }
            }

            public static class SafeReflectionPatterns
            {
                private const BindingFlags NativePtrFlags = BindingFlags.Static | BindingFlags.NonPublic;

                public static void SafeTargets<T>(
                    Type dynamicType,
                    object instance,
                    EquipmentTab tab,
                    bool flag) where T : Component
                {
                    // 1. Blittable structs & enums (IsValueType)
                    _ = typeof(Vector3).GetField("x");
                    _ = typeof(Vector3).GetFields();
                    _ = AccessTools.Field(typeof(Vector3), "x");
                    _ = typeof(NatPunchServerConfigModel).GetFields();
                    _ = typeof(EPlayerSide).GetField("Usec");
                    _ = typeof(EPlayerSide).GetFields();

                    // 2. Interfaces (TypeKind.Interface)
                    _ = typeof(IPlayer).GetFields();
                    _ = AccessTools.Field(typeof(IPlayer), "ProfileId");

                    // 3. Generic type parameter (TypeKind.TypeParameter — PrefabWiring.cs:32)
                    _ = typeof(T).GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                    _ = AccessTools.Field(typeof(T), "_child");
                    _ = AccessTools.FieldRefAccess<T, int>("_child");

                    // 4. Dynamic / unknown / conditionally reassigned Type
                    _ = dynamicType.GetField("_slotViews", BindingFlags.Instance | BindingFlags.NonPublic);
                    _ = dynamicType.GetFields();
                    _ = AccessTools.Field(dynamicType, "_slotViews");
                    _ = instance.GetType().GetFields();
                    _ = tab.GetType().GetField("_slotViews");

                    var maybeType = typeof(EquipmentTab);
                    if (flag)
                    {
                        maybeType = typeof(PlainManagedHelper);
                    }
                    _ = maybeType.GetField("_slotViews");

                    var ternaryType = flag ? typeof(EquipmentTab) : typeof(PlainManagedHelper);
                    _ = ternaryType.GetField("_slotViews");

                    // 5. Il2CppObjectBase itself (hand-written runtime base class)
                    _ = typeof(Il2CppObjectBase).GetField("myGcHandle", BindingFlags.Instance | BindingFlags.NonPublic);
                    _ = typeof(Il2CppObjectBase).GetFields();
                    _ = AccessTools.Field(typeof(Il2CppObjectBase), "myGcHandle");

                    // 6. Native Il2CppSystem.Type reflection (queries real IL2CPP native field metadata)
                    _ = Il2CppType.Of<EquipmentTab>().GetField("_slotViews");
                    _ = Il2CppType.Of<EquipmentTab>().GetFields();

                    // 7. Managed injected subclasses (in-source and external compiled mod DLL) + plain managed types
                    _ = typeof(InjectedTab).GetField("_customCounter", BindingFlags.Instance | BindingFlags.NonPublic);
                    _ = AccessTools.Field(typeof(InjectedTab), "_customCounter");
                    _ = AccessTools.FieldRefAccess<InjectedTab, int>("_customCounter");
                    _ = typeof(ExternalManagedTab).GetField("_managedState", BindingFlags.Instance | BindingFlags.NonPublic);
                    _ = AccessTools.Field(typeof(ExternalManagedTab), "_managedState");
                    _ = typeof(PlainManagedHelper).GetField("_counter", BindingFlags.Instance | BindingFlags.NonPublic);
                    _ = AccessTools.Field(typeof(PlainManagedHelper), "_counter");

                    // 8. Native*InfoPtr_* / NativeFieldOffset_* / NativeDirectCallPtr_* / NativeClassPtr literals
                    _ = typeof(EquipmentTab).GetField("NativeFieldInfoPtr__slotViews", BindingFlags.Static | BindingFlags.NonPublic);
                    _ = typeof(EquipmentTab).GetField("NativeFieldOffset__slotViews", BindingFlags.Static | BindingFlags.NonPublic);
                    _ = typeof(EquipmentTab).GetField("NativeMethodInfoPtr_Awake", BindingFlags.Static | BindingFlags.NonPublic);
                    _ = typeof(EquipmentTab).GetField("NativeDirectCallPtr_Awake", BindingFlags.Static | BindingFlags.NonPublic);
                    _ = typeof(EquipmentTab).GetField("NativeInterfaceMethodInfoPtr_Show", BindingFlags.Static | BindingFlags.NonPublic);
                    _ = typeof(EquipmentTab).GetField("NativeClassPtr", BindingFlags.Static | BindingFlags.NonPublic);
                    _ = AccessTools.Field(typeof(EquipmentTab), "NativeFieldInfoPtr__slotViews");
                    _ = AccessTools.Field("EFT.UI.EquipmentTab:NativeFieldInfoPtr__slotViews");

                    // 9. Real existing CLR IFieldSymbols (public const on wrapper & base class)
                    _ = typeof(EquipmentTab).GetField("MaxSlots");
                    _ = typeof(EquipmentTab).GetField("MaxSlots", BindingFlags.Public | BindingFlags.Static);
                    _ = AccessTools.Field(typeof(EquipmentTab), "MaxSlots");
                    _ = AccessTools.Field(typeof(EquipmentTab), "BaseVersion");
                    _ = AccessTools.StaticFieldRefAccess<EquipmentTab, int>("MaxSlots");

                    // 10. GetFields(BindingFlags.Static | BindingFlags.NonPublic) without Instance | Public
                    _ = typeof(EquipmentTab).GetFields(BindingFlags.Static | BindingFlags.NonPublic);
                    _ = typeof(EquipmentTab).GetFields(BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                    _ = typeof(EquipmentTab).GetFields(NativePtrFlags);
                    var localFlags = BindingFlags.Static | BindingFlags.NonPublic;
                    _ = typeof(EquipmentTab).GetFields(localFlags);
                    _ = ((IReflect)typeof(EquipmentTab)).GetFields(BindingFlags.Static | BindingFlags.NonPublic);

                    // 11. AccessTools.GetFieldNames(object) takes runtime instance (could be managed subclass)
                    _ = AccessTools.GetFieldNames(tab);
                }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [interopRef, externalModRef]);

        Assert.Empty(compilation.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error));

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new Il2CppFieldReflectionAnalyzer()]);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public async Task Sptil021_SkipsPrivateConstFieldViaPrivateMetadataProbe_AndFlagsDeclaredOnlyBaseConstMiss()
    {
        const string source = """
            using System.Reflection;
            using EFT.UI;
            using HarmonyLib;

            namespace SampleMod;

            public static class PrivateConstChecks
            {
                public static void Run()
                {
                    // Private const on full interop wrapper exists via privateMetadataProbe -> 0 diagnostics
                    _ = typeof(EquipmentTab).GetField("InternalTag", BindingFlags.Static | BindingFlags.NonPublic);
                    _ = AccessTools.Field(typeof(EquipmentTab), "InternalTag");

                    // DeclaredField / DeclaredOnly for base-only const does not match EquipmentTab itself -> warns
                    _ = AccessTools.DeclaredField(typeof(EquipmentTab), "BaseVersion");

                    // Static | NonPublic GetField for a real non-Native field name on wrapper still warns
                    _ = typeof(EquipmentTab).GetField("_staticCount", BindingFlags.Static | BindingFlags.NonPublic);
                }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [FullInteropRef.Value]);

        Assert.Empty(compilation.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error));

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new Il2CppFieldReflectionAnalyzer()]);

        Assert.Equal(2, diagnostics.Length);
        Assert.Contains(diagnostics, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("BaseVersion", StringComparison.Ordinal));
        Assert.Contains(diagnostics, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("_staticCount", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Sptil021_SkipsFieldRefAccessFieldInfoOverloads_ToAvoidDoubleReporting(bool useGameLibsRefStub)
    {
        var interopRef = useGameLibsRefStub ? GameLibsStubRef.Value : FullInteropRef.Value;

        const string source = """
            using System.Reflection;
            using EFT.UI;
            using HarmonyLib;

            namespace SampleMod;

            public static class FieldInfoOverloadChecks
            {
                public static void Run(FieldInfo existingField)
                {
                    _ = AccessTools.FieldRefAccess<EquipmentTab, object>(existingField);
                }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [interopRef]);

        Assert.Empty(compilation.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error));

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new Il2CppFieldReflectionAnalyzer()]);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public async Task Sptil021_InheritedConstsFlattenHierarchyDeclaredOnlyIgnoreCaseAndNestedWrappers_BehaveDeterministically()
    {
        const string source = """
            using System.Reflection;
            using EFT.UI;
            using HarmonyLib;

            namespace SampleMod;

            public static class InheritedConstAndNestedWrapperChecks
            {
                public static void Run()
                {
                    // Clean: inherited public const with FlattenHierarchy, case-insensitive const, private inherited const via AccessTools, nested wrapper const
                    _ = typeof(EquipmentTab).GetField("BaseVersion", BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy);
                    _ = typeof(EquipmentTab).GetField("maxslots", BindingFlags.Public | BindingFlags.Static | BindingFlags.IgnoreCase);
                    _ = AccessTools.Field(typeof(EquipmentTab), "BaseInternalTag");
                    _ = AccessTools.Field(typeof(EquipmentTab.SlotView), "NestedConst");
                    _ = typeof(EquipmentTab.SlotView).GetField("NestedConst", BindingFlags.Public | BindingFlags.Static);

                    // Warns: DeclaredOnly misses inherited const; case-sensitive mismatch; Instance-only flags miss static const; nested wrapper native fields
                    _ = typeof(EquipmentTab).GetField("BaseVersion", BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly);
                    _ = typeof(EquipmentTab).GetField("maxslots", BindingFlags.Public | BindingFlags.Static);
                    _ = typeof(EquipmentTab).GetField("MaxSlots", BindingFlags.Instance | BindingFlags.Public);
                    _ = typeof(EquipmentTab.SlotView).GetField("_item", BindingFlags.Instance | BindingFlags.NonPublic);
                    _ = AccessTools.Field("EFT.UI.EquipmentTab+SlotView:_item");
                }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [FullInteropRef.Value]);

        Assert.Empty(compilation.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error));

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new Il2CppFieldReflectionAnalyzer()]);

        Assert.Equal(5, diagnostics.Length);
        Assert.All(diagnostics, static d =>
        {
            Assert.Equal("SPTIL021", d.Id);
            Assert.Equal(DiagnosticSeverity.Warning, d.Severity);
        });
        Assert.Contains(diagnostics, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("BaseVersion", StringComparison.Ordinal));
        Assert.Contains(diagnostics, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("maxslots", StringComparison.Ordinal));
        Assert.Contains(diagnostics, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("MaxSlots", StringComparison.Ordinal));
        Assert.Equal(2, diagnostics.Count(static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("_item", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("auto", false, false)]
    [InlineData("auto", true, true)]
    [InlineData("full", true, false)]
    [InlineData("defer", false, true)]
    public async Task Sptil021_CoexistenceNarrowing_SkipsUpstreamSingleFieldApisWhenDeferred_AndKeepsBulkTypeInfoIReflectAndRuntimeExtensions(
        string mode,
        bool includeUpstreamGameClassAttribute,
        bool expectDeferred)
    {
        const string source = """
            using System;
            using System.Reflection;
            using EFT.UI;
            using HarmonyLib;

            namespace SampleMod;

            public static class FieldReflectionNarrowingMatrix
            {
                public static void Run(EquipmentTab tab, string dynamicFieldName)
                {
                    // --- Skipped in deferred mode (upstream SPT0008: direct typeof + constant string): 7 calls ---
                    _ = AccessTools.Field(typeof(EquipmentTab), "_slotViews");
                    _ = AccessTools.DeclaredField(typeof(EquipmentTab), "_armbandSlot");
                    _ = AccessTools.FieldRefAccess<EquipmentTab, object>("_slotViews");
                    _ = AccessTools.FieldRefAccess<object>(typeof(EquipmentTab), "_slotViews");
                    _ = AccessTools.StaticFieldRefAccess<EquipmentTab, int>("_staticCount");
                    _ = typeof(EquipmentTab).GetField("_slotViews");
                    _ = typeof(EquipmentTab).GetField("_slotViews", BindingFlags.Instance | BindingFlags.NonPublic);

                    // --- Kept in ALL modes: 18 calls (colon syntax, dynamic field names, non-typeof, int overload, bulk, TypeInfo.*, IReflect.*, RuntimeReflectionExtensions.*) ---
                    _ = AccessTools.Field("EFT.UI.EquipmentTab:_slotViews");
                    _ = AccessTools.DeclaredField(typeof(EquipmentTab), 0);
                    _ = AccessTools.Field(typeof(EquipmentTab), dynamicFieldName);
                    _ = AccessTools.FieldRefAccess<EquipmentTab, object>(dynamicFieldName);
                    _ = typeof(EquipmentTab).GetField(dynamicFieldName);
                    _ = Type.GetType("EFT.UI.EquipmentTab")?.GetField("_armbandSlot");
                    _ = AccessTools.GetDeclaredFields(typeof(EquipmentTab));
                    _ = AccessTools.GetFieldNames(typeof(EquipmentTab));
                    _ = typeof(EquipmentTab).GetFields();
                    _ = typeof(EquipmentTab).GetFields(BindingFlags.Instance | BindingFlags.NonPublic);
                    _ = typeof(EquipmentTab).GetTypeInfo().GetDeclaredField("_slotViews");
                    var tabInfo = typeof(EquipmentTab).GetTypeInfo();
                    _ = tabInfo.GetField("_armbandSlot");
                    _ = tabInfo.GetFields(BindingFlags.Instance | BindingFlags.Public);
                    _ = ((IReflect)typeof(EquipmentTab)).GetField("_slotViews", BindingFlags.Instance | BindingFlags.NonPublic);
                    IReflect reflectTarget = typeof(EquipmentTab);
                    _ = reflectTarget.GetFields(BindingFlags.Instance | BindingFlags.NonPublic);
                    _ = typeof(EquipmentTab).GetRuntimeField("_slotViews");
                    _ = RuntimeReflectionExtensions.GetRuntimeField(typeof(EquipmentTab), "_armbandSlot");
                    _ = typeof(EquipmentTab).GetRuntimeFields();
                    _ = tab;
                }
            }
            """;

        var sources = includeUpstreamGameClassAttribute
            ? new[] { source, AnalyzerTestHarness.UpstreamGameClassAttributesStubSource }
            : new[] { source };

        var compilation = AnalyzerTestHarness.CreateMultiFileModCompilation(
            sources,
            includeBepInExIl2Cpp: true,
            extraReferences: [FullInteropRef.Value]);

        Assert.Empty(compilation.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error));

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new Il2CppFieldReflectionAnalyzer()],
            globalOptions: AnalyzerTestHarness.CreateCoexistenceGlobalOptions(mode));

        var sptil021 = diagnostics.Where(static d => d.Id == "SPTIL021").ToArray();
        var messages = sptil021.Select(static d => d.GetMessage(CultureInfo.InvariantCulture)).ToArray();

        // All 18 gap-filling APIs MUST stay active in every mode
        Assert.Contains(messages, static m => m.Contains("'AccessTools.Field'", StringComparison.Ordinal) && m.Contains("_slotViews", StringComparison.Ordinal));
        Assert.Contains(messages, static m => m.Contains("'AccessTools.Field'", StringComparison.Ordinal) && m.Contains("reflects CLR fields", StringComparison.Ordinal));
        Assert.Contains(messages, static m => m.Contains("'AccessTools.DeclaredField'", StringComparison.Ordinal) && m.Contains("reflects CLR fields", StringComparison.Ordinal));
        Assert.Contains(messages, static m => m.Contains("'AccessTools.FieldRefAccess'", StringComparison.Ordinal) && m.Contains("reflects CLR fields", StringComparison.Ordinal));
        Assert.Contains(messages, static m => m.Contains("'AccessTools.GetDeclaredFields'", StringComparison.Ordinal));
        Assert.Contains(messages, static m => m.Contains("'AccessTools.GetFieldNames'", StringComparison.Ordinal));
        // 2x typeof(EquipmentTab).GetFields(...) + 1x tabInfo.GetFields(...) (inherited from System.Type)
        Assert.Equal(3, messages.Count(static m => m.Contains("'Type.GetFields'", StringComparison.Ordinal)));
        Assert.Contains(messages, static m => m.Contains("'TypeInfo.GetDeclaredField'", StringComparison.Ordinal));
        Assert.Contains(messages, static m => m.Contains("'IReflect.GetField'", StringComparison.Ordinal));
        Assert.Contains(messages, static m => m.Contains("'IReflect.GetFields'", StringComparison.Ordinal));
        Assert.Equal(2, messages.Count(static m => m.Contains("'RuntimeReflectionExtensions.GetRuntimeField'", StringComparison.Ordinal)));
        Assert.Contains(messages, static m => m.Contains("'RuntimeReflectionExtensions.GetRuntimeFields'", StringComparison.Ordinal));
        // TypeInfo.GetField, Type.GetType(...).GetField, and dynamic Type.GetField MUST remain active even when deferred
        Assert.Contains(messages, static m => m.Contains("'Type.GetField'", StringComparison.Ordinal) && m.Contains("reflects CLR fields", StringComparison.Ordinal));
        Assert.Equal(2, messages.Count(static m => m.Contains("'Type.GetField'", StringComparison.Ordinal) && m.Contains("_armbandSlot", StringComparison.Ordinal)));

        if (expectDeferred)
        {
            Assert.Equal(18, sptil021.Length);
            Assert.Equal(2, messages.Count(static m => m.Contains("'AccessTools.Field'", StringComparison.Ordinal)));
            Assert.Single(messages, static m => m.Contains("'AccessTools.DeclaredField'", StringComparison.Ordinal));
            Assert.Single(messages, static m => m.Contains("'AccessTools.FieldRefAccess'", StringComparison.Ordinal));
            Assert.DoesNotContain(messages, static m => m.Contains("'AccessTools.StaticFieldRefAccess'", StringComparison.Ordinal));
            Assert.Equal(3, messages.Count(static m => m.Contains("'Type.GetField'", StringComparison.Ordinal)));
        }
        else
        {
            Assert.Equal(25, sptil021.Length);
            Assert.Equal(3, messages.Count(static m => m.Contains("'AccessTools.Field'", StringComparison.Ordinal)));
            Assert.Equal(2, messages.Count(static m => m.Contains("'AccessTools.DeclaredField'", StringComparison.Ordinal)));
            Assert.Equal(3, messages.Count(static m => m.Contains("'AccessTools.FieldRefAccess'", StringComparison.Ordinal)));
            Assert.Single(messages, static m => m.Contains("'AccessTools.StaticFieldRefAccess'", StringComparison.Ordinal));
            Assert.Equal(5, messages.Count(static m => m.Contains("'Type.GetField'", StringComparison.Ordinal)));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Sptil021_WalksBaseTypesOnManagedSubclassesForInheritedGeneratedProperties_WhilePreservingManagedFieldGuards(bool useGameLibsRefStub)
    {
        var interopRef = useGameLibsRefStub ? GameLibsStubRef.Value : FullInteropRef.Value;
        var externalModRef = CreateExternalManagedModRef(interopRef);

        const string source = """
            using System;
            using System.Reflection;
            using EFT.UI;
            using ExternalModLib;
            using HarmonyLib;

            namespace SampleMod;

            public sealed class ManagedDerivedTab : EquipmentTab
            {
                private int _managedOnlyField;
                public ManagedDerivedTab(IntPtr ptr) : base(ptr) { _ = _managedOnlyField; }
            }

            public static class InheritedPropertyChecks
            {
                public static void Run()
                {
                    // Must FLAG: inherited generated IL2CPP wrapper properties on managed subclasses & via typeof(T).BaseType
                    _ = AccessTools.Field(typeof(ManagedDerivedTab), "_slotViews");
                    _ = typeof(ManagedDerivedTab).GetField("_armbandSlot", BindingFlags.Instance | BindingFlags.Public);
                    _ = AccessTools.Field(typeof(ExternalManagedTab), "_slotViews");
                    _ = typeof(ManagedDerivedTab).BaseType?.GetField("_slotViews");

                    // Must NOT flag: real managed CLR fields, DeclaredOnly on managed subclass, non-existent name on managed subclass, or bulk GetFields on managed subclass
                    _ = AccessTools.Field(typeof(ManagedDerivedTab), "_managedOnlyField");
                    _ = AccessTools.Field(typeof(ExternalManagedTab), "_managedState");
                    _ = AccessTools.DeclaredField(typeof(ManagedDerivedTab), "_slotViews");
                    _ = typeof(ManagedDerivedTab).GetField("_slotViews", BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly);
                    _ = AccessTools.Field(typeof(ManagedDerivedTab), "_doesNotExistAnywhere");
                    _ = typeof(ManagedDerivedTab).GetFields(BindingFlags.Instance | BindingFlags.NonPublic);
                }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [interopRef, externalModRef]);

        Assert.Empty(compilation.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error));

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new Il2CppFieldReflectionAnalyzer()]);

        Assert.Equal(4, diagnostics.Length);
        Assert.All(diagnostics, static d => Assert.Equal("SPTIL021", d.Id));
        var messages = diagnostics.Select(static d => d.GetMessage(CultureInfo.InvariantCulture)).ToArray();
        Assert.Equal(3, messages.Count(static m => m.Contains("_slotViews", StringComparison.Ordinal)));
        Assert.Single(messages, static m => m.Contains("_armbandSlot", StringComparison.Ordinal));
    }
}
