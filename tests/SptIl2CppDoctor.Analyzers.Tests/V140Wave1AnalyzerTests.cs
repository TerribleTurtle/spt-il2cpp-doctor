using System.Globalization;
using Microsoft.CodeAnalysis;
using SptIl2CppDoctor.Analyzers.Tests.TestHelpers;
using SptIl2CppDoctor.CodeFixes;
using Xunit;

namespace SptIl2CppDoctor.Analyzers.Tests;

public sealed class V140Wave1AnalyzerTests
{
    private const string Wave1Stubs = """
        using System;
        using Il2CppInterop.Common.Attributes;
        using Il2CppInterop.Runtime.InteropTypes;
        using Il2CppInterop.Runtime.InteropTypes.Arrays;

        namespace Il2CppInterop.Common.Attributes
        {
            [AttributeUsage(AttributeTargets.Method | AttributeTargets.Property)]
            public sealed class FieldAccessorAttribute : Attribute { }
        }

        namespace Il2CppSystem.Threading
        {
            public static class Monitor
            {
                public static void Enter(Il2CppSystem.Object obj) { }
                public static void Exit(Il2CppSystem.Object obj) { }
            }
        }

        namespace EFT
        {
            public class BotControllerSettings : Il2CppSystem.ValueType
            {
                private static readonly IntPtr NativeClassPtr = new IntPtr(1);
                public BotControllerSettings(IntPtr ptr) : base(ptr) { }
                public BotControllerSettings() : base(IntPtr.Zero) { }
            }

            public class SampleIl2CppEnum : Il2CppSystem.Enum
            {
                private static readonly IntPtr NativeClassPtr = new IntPtr(10);
                public SampleIl2CppEnum(IntPtr ptr) : base(ptr) { }
            }

            public struct BlittablePair
            {
                public int A;
                public int B;
            }

            public class OnlyIntPtrCtorType : Il2CppSystem.Object
            {
                private static readonly IntPtr NativeClassPtr = new IntPtr(2);
                public OnlyIntPtrCtorType(IntPtr ptr) : base(ptr) { }
            }

            public interface IBasePriceSource : IIl2CppObjectBase
            {
                double GetPrice();
            }

            public class Player : Il2CppSystem.Object
            {
                private static readonly IntPtr NativeClassPtr = new IntPtr(3);
                private static readonly IntPtr NativeFieldInfoPtr_BotSettings = new IntPtr(4);
                private static readonly IntPtr NativeFieldInfoPtr_StaticSettings = new IntPtr(5);

                public Player(IntPtr ptr) : base(ptr) { }
                public Player(int id) : base(IntPtr.Zero) { _ = id; }

                [FieldAccessor]
                public BotControllerSettings BotSettings { get => new(); set { _ = NativeFieldInfoPtr_BotSettings; _ = value; } }

                [FieldAccessor]
                public static BotControllerSettings StaticSettings { get => new(); set { _ = NativeFieldInfoPtr_StaticSettings; _ = value; } }

                public BotControllerSettings RegularMethodProperty { get => new(); set { _ = value; } }

                public void SetSettings(BotControllerSettings s) { _ = s; }
            }
        }
        """;

    private static readonly Lazy<PortableExecutableReference> Wave1StubRef = new(() =>
        AnalyzerTestHarness.CompileInteropStubReference("Wave1InteropStubs", Wave1Stubs));

    [Fact]
    public async Task Sptil031_NullAndDefaultValueTypeSetters_RespectCoexistenceAndExemptions()
    {
        const string source = """
            using EFT;
            using Il2CppInterop.Runtime.InteropTypes.Arrays;

            namespace Mod;

            public static class SetterTests
            {
                public static void Run(Player p, Il2CppReferenceArray<BotControllerSettings> arr)
                {
                    p.BotSettings = null;          // SPTIL031 (auto + full)
                    p.BotSettings = default;       // SPTIL031 (full only; deferred to SPT0103 in auto)
                    arr[0] = null;                 // SPTIL031 (auto + full)
                    arr[1] = default(BotControllerSettings); // SPTIL031 (full only)

                    // Safe exemptions (0 SPTIL031)
                    Player.StaticSettings = null;
                    Player.StaticSettings = default;
                    p.RegularMethodProperty = null;
                    p.SetSettings(null);
                    p.BotSettings = new BotControllerSettings();
                    arr[0] = new BotControllerSettings();
                }
            }
            """;

        var fullComp = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [Wave1StubRef.Value]);

        var fullDiags = await AnalyzerTestHarness.RunAnalyzersAsync(
            fullComp,
            [new Il2CppNullValueTypeSetterAnalyzer()],
            globalOptions: AnalyzerTestHarness.CreateCoexistenceGlobalOptions("full"));

        Assert.Equal(4, fullDiags.Count(static d => d.Id == "SPTIL031"));

        // Auto mode with upstream GameClassAttribute present: null stays active (2), default defers to SPT0103
        var autoComp = AnalyzerTestHarness.CreateMultiFileModCompilation(
            [source, AnalyzerTestHarness.UpstreamGameClassAttributesStubSource],
            includeBepInExIl2Cpp: true,
            extraReferences: [Wave1StubRef.Value]);

        var autoDiags = await AnalyzerTestHarness.RunAnalyzersAsync(
            autoComp,
            [new Il2CppNullValueTypeSetterAnalyzer()],
            globalOptions: AnalyzerTestHarness.CreateCoexistenceGlobalOptions("auto"));

        var auto031 = autoDiags.Where(static d => d.Id == "SPTIL031").ToArray();
        Assert.Equal(2, auto031.Length);
        Assert.All(auto031, static d => Assert.Contains("'null'", d.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal));
    }

    [Fact]
    public async Task Sptil031_CodeFix_ReplacesNullAndDefaultWithNewValueTypeInBatch()
    {
        const string source = """
            using EFT;
            using Il2CppInterop.Runtime.InteropTypes.Arrays;

            namespace Mod;

            public static class FixDemo
            {
                public static void Reset(Player p, Il2CppReferenceArray<BotControllerSettings> arr)
                {
                    p.BotSettings = null;
                    arr[0] = default;
                }
            }
            """;

        var fixedText = await CodeFixTestHarness.ApplyBatchFixAllAsync(
            source,
            new Il2CppNullValueTypeSetterAnalyzer(),
            new NullValueTypeSetterCodeFixProvider(),
            extraReferences: [Wave1StubRef.Value]);

        Assert.Contains("p.BotSettings = new BotControllerSettings();", fixedText, StringComparison.Ordinal);
        Assert.Contains("arr[0] = new BotControllerSettings();", fixedText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sptil032_PlainClassImplementingIl2CppInterface_FlagsOnlyNonIl2CppClasses()
    {
        const string source = """
            using System;
            using EFT;

            namespace Mod;

            public sealed class BadPriceSource : IBasePriceSource
            {
                public IntPtr Pointer => IntPtr.Zero;
                public double GetPrice() => 1.0;
            }

            public sealed class GoodPriceSource : Il2CppSystem.Object, IBasePriceSource
            {
                public GoodPriceSource(IntPtr ptr) : base(ptr) { }
                public double GetPrice() => 1.0;
            }

            public interface ISubPriceSource : IBasePriceSource { }

            public sealed class PlainManagedClass
            {
                public double GetPrice() => 1.0;
            }
            """;

        var comp = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [Wave1StubRef.Value]);

        var diags = await AnalyzerTestHarness.RunAnalyzersAsync(
            comp,
            [new PlainClassImplementsIl2CppInterfaceAnalyzer()]);

        var d = Assert.Single(diags, static x => x.Id == "SPTIL032");
        Assert.Contains("BadPriceSource", d.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sptil033_ManagedLockAndMonitorOnIl2CppWrapper_FlagsWrappersAndExemptsManagedLocks()
    {
        const string source = """
            using System.Threading;
            using EFT;

            namespace Mod;

            public static class LockDemo
            {
                private static readonly object ManagedSync = new();

                public static void Run(Player player, IBasePriceSource iface)
                {
                    lock (player) { }
                    lock (iface) { }
                    Monitor.Enter(player);
                    Monitor.Pulse(iface);

                    // Safe (0 SPTIL033)
                    lock (ManagedSync) { }
                    Monitor.Enter(ManagedSync);
                    Il2CppSystem.Threading.Monitor.Enter(player);
                }
            }
            """;

        var comp = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [Wave1StubRef.Value]);

        var diags = await AnalyzerTestHarness.RunAnalyzersAsync(
            comp,
            [new Il2CppManagedLockAnalyzer()]);

        Assert.Equal(4, diags.Count(static d => d.Id == "SPTIL033"));
    }

    [Fact]
    public async Task Sptil007_SyntheticIntPtrCtor_AndSptil034_UnfilteredGetConstructors()
    {
        const string source = """
            using System;
            using System.Linq;
            using System.Reflection;
            using EFT;
            using HarmonyLib;

            namespace Mod;

            public sealed class ManagedHelper
            {
                public ManagedHelper(int x) => _ = x;
            }

            [HarmonyPatch(typeof(Player), MethodType.Constructor, new[] { typeof(IntPtr) })]
            public static class PatchIntPtrCtor
            {
                [HarmonyPostfix]
                public static void Postfix() { }
            }

            [HarmonyPatch(typeof(Player), MethodType.Constructor, new[] { typeof(int) })]
            public static class PatchRealCtor
            {
                [HarmonyPostfix]
                public static void Postfix() { }
            }

            public static class ReflectionLookups
            {
                public static ConstructorInfo Bad1() => AccessTools.GetDeclaredConstructors(typeof(Player)).Single();
                public static ConstructorInfo Bad2() => typeof(Player).GetConstructors().First();
                public static ConstructorInfo Bad3() => typeof(Player).GetConstructors()[0];
                public static ConstructorInfo Bad4()
                {
                    var ctors = AccessTools.GetDeclaredConstructors(typeof(Player));
                    return ctors[0];
                }

                // Safe (0 SPTIL034)
                public static ConstructorInfo Good1() =>
                    AccessTools.GetDeclaredConstructors(typeof(Player)).Single(c => c.GetParameters().Length == 1 && c.GetParameters()[0].ParameterType == typeof(int));
                public static ConstructorInfo Good2() =>
                    typeof(Player).GetConstructors().Where(c => c.GetParameters().Length > 0).First();
                public static ConstructorInfo Good3() =>
                    AccessTools.GetDeclaredConstructors(typeof(ManagedHelper)).Single();
                public static ConstructorInfo Good4() =>
                    AccessTools.GetDeclaredConstructors(typeof(Player), searchForStatic: true).Single();
                public static ConstructorInfo Good5() =>
                    typeof(Player).GetConstructors(BindingFlags.Static | BindingFlags.NonPublic).Single();
            }

            // Omitted parameter array on MethodType.Constructor targets .ctor(), NOT T(IntPtr) (0 SPTIL007)
            [HarmonyPatch(typeof(OnlyIntPtrCtorType), MethodType.Constructor)]
            public static class PatchOmittedCtorParams
            {
                [HarmonyPostfix]
                public static void Postfix() { }
            }
            """;

        var comp = AnalyzerTestHarness.CreateMultiFileModCompilation(
            [source, AnalyzerTestHarness.UpstreamGameClassAttributesStubSource],
            includeBepInExIl2Cpp: true,
            extraReferences: [Wave1StubRef.Value]);

        // Verify both SPTIL007 T(IntPtr) ctor and SPTIL034 stay active even in auto coexistence mode
        var diags = await AnalyzerTestHarness.RunAnalyzersAsync(
            comp,
            [new HarmonyPatchSafetyAnalyzer(), new Il2CppConstructorLookupAnalyzer()],
            globalOptions: AnalyzerTestHarness.CreateCoexistenceGlobalOptions("auto"));

        var d007 = Assert.Single(diags, static d => d.Id == "SPTIL007");
        Assert.Contains("IntPtr", d007.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);

        Assert.Equal(4, diags.Count(static d => d.Id == "SPTIL034"));
    }

    [Fact]
    public async Task Sptil031_NullableAnnotatedProperty_CodeFixEmitsNonNullableNewT_AndShadowedPropertyIsExempt()
    {
        const string source = """
            #nullable enable
            using System;
            using EFT;
            using Il2CppInterop.Runtime.InteropTypes.Arrays;

            namespace Mod;

            public sealed class DerivedShadowPlayer : Player
            {
                public DerivedShadowPlayer(IntPtr ptr) : base(ptr) { }
                public new BotControllerSettings? BotSettings { get; set; }
            }

            public static class NullableSetterCases
            {
                public static void Apply(Il2CppReferenceArray<BotControllerSettings?> arr, DerivedShadowPlayer shadow)
                {
                    arr[0] = null;
                    arr[1] = default;
                    shadow.BotSettings = null;
                }
            }
            """;

        var fixedSource = await CodeFixTestHarness.ApplyBatchFixAllAsync(
            source,
            new Il2CppNullValueTypeSetterAnalyzer(),
            new NullValueTypeSetterCodeFixProvider(),
            extraReferences: [Wave1StubRef.Value]);

        Assert.Contains("arr[0] = new BotControllerSettings();", fixedSource, StringComparison.Ordinal);
        Assert.Contains("arr[1] = new BotControllerSettings();", fixedSource, StringComparison.Ordinal);
        Assert.DoesNotContain("new BotControllerSettings?()", fixedSource, StringComparison.Ordinal);
        Assert.Contains("shadow.BotSettings = null;", fixedSource, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sptil031_HarmonyRefOutValueTypeParamsAndResult_FlagsActiveHandlersRespectsCoexistenceAndExemptsSafePatterns()
    {
        const string source = """
            #nullable enable
            using System;
            using System.Reflection;
            using EFT;
            using HarmonyLib;
            using SPTushonka.Reflection.Patching;

            namespace SPTushonka.Reflection.Patching
            {
                [AttributeUsage(AttributeTargets.Method)]
                public sealed class PatchReverseAttribute : Attribute { }
            }

            namespace Mod
            {
                public sealed class ActiveModulePatch : ModulePatch
                {
                    protected override MethodBase? GetTargetMethod() => null;

                    [PatchPrefix]
                    private static bool PrefixHandler(
                        ref BotControllerSettings? settings,
                        out BotControllerSettings __result,
                        out BotControllerSettings __state,
                        ref BlittablePair pair,
                        ref SampleIl2CppEnum enumVal,
                        ref Player player)
                    {
                        settings = null;                        // 1. SPTIL031 (null, ref param)
                        __result = default!;                    // 2. SPTIL031 (default, out __result -> deferred in auto/defer)
                        __state = null!;                        // Exempt: __state
                        pair = default;                         // Exempt: blittable struct
                        enumVal = null!;                        // Exempt: Il2CppSystem.Enum
                        player = null!;                         // Exempt: Il2CppSystem.Object
                        return false;
                    }

                    [PatchPostfix]
                    private static void PostfixHandler(
                        ref BotControllerSettings __result,
                        ref BotControllerSettings __state,
                        ref BotControllerSettings good)
                    {
                        __result = null!;                       // 3. SPTIL031 (null, ref __result)
                        __state = default!;                     // Exempt: __state
                        good = new BotControllerSettings();     // Exempt: new T()
                    }

                    [PatchFinalizer]
                    private static Exception? FinalizerHandler(ref BotControllerSettings? extra)
                    {
                        extra = default(BotControllerSettings); // 4. SPTIL031 (default(T), ref param -> deferred in auto/defer)
                        return null;
                    }

                    [PatchReverse]
                    private static void ReverseHandler(out BotControllerSettings? ignored)
                    {
                        ignored = null;                         // Exempt: [PatchReverse]
                    }

                    // Exempt: unattributed helper named Prefix inside ModulePatch (no [PatchPrefix], no [HarmonyPatch])
                    private static void Prefix(out BotControllerSettings? ignored)
                    {
                        ignored = null;
                    }
                }

                public static class ActiveHarmonyAttributeHandlers
                {
                    [HarmonyPrefix]
                    public static bool Pref(out BotControllerSettings outParam)
                    {
                        outParam = null!;                       // 5. SPTIL031 (null, out param)
                        return false;
                    }

                    [HarmonyPostfix]
                    public static void Post(ref BotControllerSettings __result)
                    {
                        __result = default!;                    // 6. SPTIL031 (default, ref __result -> deferred in auto/defer)
                    }

                    [HarmonyFinalizer]
                    public static Exception? Fin(ref BotControllerSettings finParam)
                    {
                        finParam = null!;                       // 7. SPTIL031 (null, ref param)
                        return null;
                    }

                    [HarmonyReversePatch]
                    public static void ReverseMethod(out BotControllerSettings? ignored)
                    {
                        ignored = null;                         // Exempt: [HarmonyReversePatch] on method
                    }
                }

                [HarmonyPatch(typeof(Player), nameof(Player.SetSettings))]
                public static class ConventionHarmonyClassPatch
                {
                    public static bool Prefix(ref BotControllerSettings p)
                    {
                        p = null!;                              // 8. SPTIL031 (null, ref param)
                        return false;
                    }

                    public static void Postfix(ref BotControllerSettings __result)
                    {
                        __result = default(BotControllerSettings)!; // 9. SPTIL031 (default(T), ref __result -> deferred in auto/defer)
                    }

                    public static void Helper(out BotControllerSettings? ignored)
                    {
                        ignored = null;                         // Exempt: helper method inside [HarmonyPatch] class
                    }
                }

                public static class ConventionHarmonyMethodPatch
                {
                    [HarmonyPatch(typeof(Player), nameof(Player.SetSettings))]
                    public static Exception? Finalizer(out BotControllerSettings? p)
                    {
                        p = null;                               // 10. SPTIL031 (null, out param)
                        return null;
                    }
                }

                [HarmonyPatch(typeof(Player), nameof(Player.SetSettings))]
                [HarmonyReversePatch]
                public static class ClassLevelReversePatch
                {
                    public static void Prefix(out BotControllerSettings? ignored)
                    {
                        ignored = null;                         // Exempt: class-level [HarmonyReversePatch]
                    }

                    [HarmonyPostfix]
                    public static void Postfix(ref BotControllerSettings __result)
                    {
                        __result = null!;                       // Exempt: class-level [HarmonyReversePatch]
                    }
                }

                public static class NonPatchSerializationExtensions
                {
                    public static bool TryGetNullableMongoId(out BotControllerSettings? value)
                    {
                        value = null;                           // Exempt: non-patch method
                        return false;
                    }

                    public static void ResetOut(out BotControllerSettings value)
                    {
                        value = default!;                       // Exempt: non-patch method
                    }
                }
            }
            """;

        var fullComp = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [Wave1StubRef.Value]);

        var fullDiags = await AnalyzerTestHarness.RunAnalyzersAsync(
            fullComp,
            [new Il2CppNullValueTypeSetterAnalyzer()],
            globalOptions: AnalyzerTestHarness.CreateCoexistenceGlobalOptions("full"));

        var full031 = fullDiags.Where(static d => d.Id == "SPTIL031").ToArray();
        Assert.Equal(10, full031.Length);

        var resultDiags = full031
            .Where(static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("__result", StringComparison.Ordinal))
            .ToArray();
        Assert.Equal(4, resultDiags.Length);
        Assert.All(resultDiags, static d =>
        {
            var msg = d.GetMessage(CultureInfo.InvariantCulture);
            Assert.Contains("postfix", msg, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Il2CppObjectBaseToPtrNotNull", msg, StringComparison.Ordinal);
        });

        var paramDiags = full031
            .Where(static d => !d.GetMessage(CultureInfo.InvariantCulture).Contains("__result", StringComparison.Ordinal))
            .ToArray();
        Assert.Equal(6, paramDiags.Length);
        Assert.All(paramDiags, static d =>
        {
            var msg = d.GetMessage(CultureInfo.InvariantCulture);
            Assert.Contains("Il2CppObjectBaseToPtrNotNull", msg, StringComparison.Ordinal);
            Assert.Contains("CopyBoxedStructTo", msg, StringComparison.Ordinal);
        });

        // Auto & defer modes with upstream GameClassAttribute: 6 literal null stay active, 4 default/default(T) defer to SPT0103
        var coexistComp = AnalyzerTestHarness.CreateMultiFileModCompilation(
            [source, AnalyzerTestHarness.UpstreamGameClassAttributesStubSource],
            includeBepInExIl2Cpp: true,
            extraReferences: [Wave1StubRef.Value]);

        foreach (var mode in new[] { "auto", "defer" })
        {
            var modeDiags = await AnalyzerTestHarness.RunAnalyzersAsync(
                coexistComp,
                [new Il2CppNullValueTypeSetterAnalyzer()],
                globalOptions: AnalyzerTestHarness.CreateCoexistenceGlobalOptions(mode));

            var mode031 = modeDiags.Where(static d => d.Id == "SPTIL031").ToArray();
            Assert.Equal(6, mode031.Length);
            Assert.All(mode031, static d => Assert.Contains("'null'", d.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task Sptil031_CodeFix_ReplacesHarmonyRefOutParamAndResultNullAndDefaultWithNewValueTypeInBatch()
    {
        const string source = """
            #nullable enable
            using System.Reflection;
            using EFT;
            using HarmonyLib;
            using SPTushonka.Reflection.Patching;

            namespace Mod;

            public sealed class FixHarmonyParamsPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() => null;

                [PatchPrefix]
                private static bool Prefix(
                    ref BotControllerSettings? settings,
                    out BotControllerSettings __result,
                    out BotControllerSettings? __state)
                {
                    settings = null;
                    __result = default!;
                    __state = null;
                    return false;
                }

                [HarmonyPostfix]
                private static void Postfix(ref BotControllerSettings? __result)
                {
                    __result = default(BotControllerSettings);
                }

                public static bool TryGet(out BotControllerSettings? untouched)
                {
                    untouched = null;
                    return false;
                }
            }
            """;

        var fixedSource = await CodeFixTestHarness.ApplyBatchFixAllAsync(
            source,
            new Il2CppNullValueTypeSetterAnalyzer(),
            new NullValueTypeSetterCodeFixProvider(),
            extraReferences: [Wave1StubRef.Value]);

        Assert.Contains("settings = new BotControllerSettings();", fixedSource, StringComparison.Ordinal);
        Assert.Contains("__result = new BotControllerSettings();", fixedSource, StringComparison.Ordinal);
        Assert.DoesNotContain("new BotControllerSettings?()", fixedSource, StringComparison.Ordinal);
        Assert.DoesNotContain("__result = default!", fixedSource, StringComparison.Ordinal);
        Assert.DoesNotContain("__result = default(BotControllerSettings)", fixedSource, StringComparison.Ordinal);
        Assert.Contains("__state = null;", fixedSource, StringComparison.Ordinal);
        Assert.Contains("untouched = null;", fixedSource, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sptil032_MultiHopUnrestoredBaseChain_DoesNotFalsePositive()
    {
        const string source = """
            using EFT;

            namespace Mod;

            public class MidBase : MissingUnrestoredEftBase { }
            public sealed class DerivedFromUnrestored : MidBase, IBasePriceSource
            {
                public double GetPrice() => 0;
            }
            """;

        var comp = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [Wave1StubRef.Value]);

        var diags = await AnalyzerTestHarness.RunAnalyzersAsync(
            comp,
            [new PlainClassImplementsIl2CppInterfaceAnalyzer()]);

        Assert.DoesNotContain(diags, static d => d.Id == "SPTIL032");
    }
}
