using System.Globalization;
using Microsoft.CodeAnalysis;
using SptIl2CppDoctor.Analyzers.Tests.TestHelpers;
using Xunit;

namespace SptIl2CppDoctor.Analyzers.Tests;

public sealed class Phase3HardeningAnalyzerTests
{
    private const string InteropStubSource = """
        using System;
        using Il2CppInterop.Common.Attributes;
        using Il2CppInterop.Runtime.InteropTypes;
        using Il2CppInterop.Runtime.InteropTypes.Arrays;

        namespace SPTushonka.Reflection.Patching
        {
            [AttributeUsage(AttributeTargets.Method)]
            public sealed class PatchReverseAttribute : Attribute { }
        }

        namespace EFT
        {
            public struct BlittableCoords
            {
                public float X;
                public float Y;
                public void Reset() { }
            }

            public class Player : UnityEngine.MonoBehaviour
            {
                private static readonly IntPtr NativeMethodInfoPtr_Init = new IntPtr(1);
                private static readonly IntPtr NativeFieldInfoPtr__healthController = new IntPtr(2);

                public Player(IntPtr ptr) : base(ptr) => _ = NativeMethodInfoPtr_Init;
                public Player(int seed) : base(IntPtr.Zero) => _ = seed;

                public object? _healthController { get; set; }

                public void Init() => _ = NativeMethodInfoPtr_Init;

                [InlinedInto(new[] { "EFT.GameWorld.Tick" }, 2, 0, null)]
                public bool InlinedCheck() => true;

                public void GenericStep<T>(T item) => _ = item;
            }
        }
        """;

    private const string ExternalManagedHelperSource = """
        namespace ThirdPartyModHelper
        {
            public struct ExternalManagedStruct
            {
                public int Code;
                public float Weight;
            }
        }
        """;

    private static readonly Lazy<PortableExecutableReference> InteropStubRef = new(() =>
        AnalyzerTestHarness.CompileInteropStubReference("Assembly-CSharp", InteropStubSource));

    private static readonly Lazy<PortableExecutableReference> ExternalHelperRef = new(() =>
        AnalyzerTestHarness.CompileInteropStubReference("ThirdPartyModHelper", ExternalManagedHelperSource));

    [Fact]
    public async Task Sptil030_FlagsAbstractGenericBaseAndConcreteChild_AndDefersGameClassGenericsInAutoMode()
    {
        const string source = """
            using System;
            using SPTushonka.GameClasses;
            using UnityEngine;

            namespace SampleMod;

            [GameClass]
            public partial class GenericGameClass<T> : MonoBehaviour
            {
            }

            public abstract class AbstractGenericBehaviour<T> : MonoBehaviour
            {
                protected AbstractGenericBehaviour(IntPtr ptr) : base(ptr) { }
            }

            public sealed class ConcreteFromGenericBase : AbstractGenericBehaviour<int>
            {
                public ConcreteFromGenericBase(IntPtr ptr) : base(ptr) { }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateMultiFileModCompilation(
            [source, AnalyzerTestHarness.UpstreamGameClassAttributesStubSource],
            includeBepInExIl2Cpp: true,
            extraReferences: [InteropStubRef.Value]);

        var autoDiags = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new ClassInjectionAnalyzer()],
            globalOptions: AnalyzerTestHarness.CreateCoexistenceGlobalOptions("auto"));

        var auto030 = autoDiags.Where(static d => d.Id == "SPTIL030").ToArray();
        Assert.Equal(2, auto030.Length);
        Assert.DoesNotContain(auto030, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("GenericGameClass", StringComparison.Ordinal));
        Assert.Contains(auto030, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("AbstractGenericBehaviour<T>", StringComparison.Ordinal));
        Assert.Contains(auto030, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("ConcreteFromGenericBase", StringComparison.Ordinal));

        var fullDiags = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new ClassInjectionAnalyzer()],
            globalOptions: AnalyzerTestHarness.CreateCoexistenceGlobalOptions("full"));

        var full030 = fullDiags.Where(static d => d.Id == "SPTIL030").ToArray();
        Assert.Equal(3, full030.Length);
        Assert.Contains(full030, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("GenericGameClass<T>", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Sptil012_ExemptsBareGenericHelpers_FlagsConstructedIl2CppGenericsVirtualGenericsAndExternalModStructs()
    {
        const string source = """
            using System;
            using ThirdPartyModHelper;
            using UnityEngine;

            namespace SampleMod;

            public class ExportProbeBehaviour : MonoBehaviour
            {
                public ExportProbeBehaviour(IntPtr ptr) : base(ptr) { }

                // Safe: non-virtual bare-T generic helpers (ClassInjector emits IL2CPP_TYPE_MVAR cleanly)
                public void SendPacket<T>(T packet, int channel) { _ = (packet, channel); }
                public T? GetMarkerProvider<T>() => default;
                public void UnregisterPacket<T>() { }

                // Bad 1: virtual generic method
                public virtual void VirtualGeneric<T>(T value) => _ = value;

                // Bad 2: generic method taking constructed-T IL2CPP wrapper
                public void ConstructedGenericParam<T>(Il2CppSystem.Collections.Generic.List<T> items) => _ = items;

                // Bad 3: generic method returning constructed-T IL2CPP array
                public Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<T> ConstructedGenericReturn<T>() => null!;

                // Bad 4: Unity callback taking struct from an external managed mod helper DLL
                private void OnTriggerEnter(ExternalManagedStruct payload) => _ = payload;
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [InteropStubRef.Value, ExternalHelperRef.Value]);

        var diags = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new ClassInjectionAnalyzer()]);

        var sptil012 = diags.Where(static d => d.Id == "SPTIL012").ToArray();
        Assert.Equal(4, sptil012.Length);
        Assert.Contains(sptil012, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("VirtualGeneric", StringComparison.Ordinal));
        Assert.Contains(sptil012, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("ConstructedGenericParam", StringComparison.Ordinal));
        Assert.Contains(sptil012, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("ConstructedGenericReturn", StringComparison.Ordinal));
        Assert.Contains(sptil012, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("OnTriggerEnter", StringComparison.Ordinal));
        Assert.DoesNotContain(sptil012, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("SendPacket", StringComparison.Ordinal));
        Assert.DoesNotContain(sptil012, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("GetMarkerProvider", StringComparison.Ordinal));
        Assert.DoesNotContain(sptil012, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("UnregisterPacket", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Sptil021_DefersSingleAssignedTypeOfLocalInAutoMode_AndFiresInFullMode()
    {
        const string source = """
            using System.Reflection;
            using EFT;
            using HarmonyLib;

            namespace SampleMod;

            public static class LocalTypeOfFieldProbe
            {
                public static void Inspect()
                {
                    var t = typeof(Player);
                    _ = t.GetField("_healthController", BindingFlags.Instance | BindingFlags.NonPublic);
                    _ = AccessTools.Field(t, "_healthController");
                }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateMultiFileModCompilation(
            [source, AnalyzerTestHarness.UpstreamGameClassAttributesStubSource],
            includeBepInExIl2Cpp: true,
            extraReferences: [InteropStubRef.Value]);

        var autoDiags = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new Il2CppFieldReflectionAnalyzer()],
            globalOptions: AnalyzerTestHarness.CreateCoexistenceGlobalOptions("auto"));
        Assert.DoesNotContain(autoDiags, static d => d.Id == "SPTIL021");

        var fullDiags = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new Il2CppFieldReflectionAnalyzer()],
            globalOptions: AnalyzerTestHarness.CreateCoexistenceGlobalOptions("full"));
        Assert.Equal(2, fullDiags.Count(static d => d.Id == "SPTIL021"));
    }

    [Fact]
    public async Task Sptil010AndSptil020_CloseAutoModeBlindSpots_WithoutRegressingStandardDeferral()
    {
        const string source = """
            using System;
            using Il2CppInterop.Runtime.Injection;
            using UnityEngine;

            namespace SampleMod;

            // Blind spot 1: public (IntPtr) ctor on MonoBehaviour that fails to forward ptr to base(ptr)
            public sealed class UnchainedMonoIntPtr : MonoBehaviour
            {
                public UnchainedMonoIntPtr(IntPtr ptr)
                    : base(ClassInjector.DerivedConstructorPointer<UnchainedMonoIntPtr>())
                {
                    ClassInjector.DerivedConstructorBody(this);
                    _ = ptr;
                }
            }

            // Blind spot 2: single-ctor class with early return before ClassInjector.DerivedConstructorBody(this)
            public sealed class SingleCtorEarlyReturn : Il2CppSystem.Object
            {
                public SingleCtorEarlyReturn(IntPtr ptr) : base(ptr) { }

                public SingleCtorEarlyReturn(bool fast)
                    : base(ClassInjector.DerivedConstructorPointer<SingleCtorEarlyReturn>())
                {
                    if (fast)
                    {
                        return;
                    }

                    ClassInjector.DerivedConstructorBody(this);
                }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateMultiFileModCompilation(
            [source, AnalyzerTestHarness.UpstreamGameClassAttributesStubSource],
            includeBepInExIl2Cpp: true,
            extraReferences: [InteropStubRef.Value]);

        var autoDiags = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new ClassInjectionAnalyzer()],
            globalOptions: AnalyzerTestHarness.CreateCoexistenceGlobalOptions("auto"));

        var sptil010 = Assert.Single(autoDiags, static d => d.Id == "SPTIL010");
        Assert.Contains("UnchainedMonoIntPtr", sptil010.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);

        var sptil020 = Assert.Single(autoDiags, static d => d.Id == "SPTIL020");
        Assert.Contains("SingleCtorEarlyReturn", sptil020.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sptil013_DoesNotFalsePositiveOnCastsToManagedGenericIl2CppSubclass()
    {
        const string source = """
            using System;
            using UnityEngine;

            namespace SampleMod;

            public sealed class ManagedGenericBox<T> : MonoBehaviour
            {
                public ManagedGenericBox(IntPtr ptr) : base(ptr) { }
            }

            public static class CastProbe
            {
                public static bool Check(MonoBehaviour beh) => beh is ManagedGenericBox<int>;
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [InteropStubRef.Value]);

        var diags = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new Il2CppTypeBoundaryAnalyzer()],
            globalOptions: AnalyzerTestHarness.CreateCoexistenceGlobalOptions("full"));

        Assert.DoesNotContain(diags, static d => d.Id == "SPTIL013");
    }

    [Fact]
    public async Task PatchRules_ExemptReverseOnlyPatches_BlittableStructFieldsAndDigitTripleUnderscore_AndFlagCtorResult()
    {
        const string source = """
            using System;
            using System.Reflection;
            using EFT;
            using HarmonyLib;
            using SPTushonka.Reflection.Patching;

            namespace SampleMod;

            // Reverse-only ModulePatch targeting inlined method -> 0 SPTIL008
            public sealed class ReverseInlinedModulePatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    typeof(Player).GetMethod(nameof(Player.InlinedCheck));

                [PatchReverse]
                private static bool InvokeOriginal(Player instance) => false;
            }

            // Reverse-only [HarmonyReversePatch] targeting generic method -> 0 SPTIL009
            [HarmonyPatch(typeof(Player), nameof(Player.GenericStep))]
            [HarmonyReversePatch]
            public static class ReverseGenericHarmonyPatch
            {
                public static void InvokeOriginal(Player instance, object item) => _ = (instance, item);
            }

            // Blittable struct real CLR field (___X) and valid index (___0 -> X) -> 0 SPTIL005
            [HarmonyPatch(typeof(BlittableCoords), nameof(BlittableCoords.Reset))]
            public static class BlittableFieldAndDigitPrefixPatch
            {
                [HarmonyPostfix]
                public static void Postfix(ref float ___X, float ___0) => _ = (___X, ___0);
            }

            // Non-blittable IL2CPP class digit-index field lookup (___0 -> AccessTools.DeclaredField(Player, 0)) -> SPTIL005
            [HarmonyPatch(typeof(Player), nameof(Player.TakeDamage))]
            public static class Il2CppDigitIndexFieldPatch
            {
                [HarmonyPostfix]
                public static void Postfix(int ___0) => _ = ___0;
            }

            // Constructor __result -> SPTIL006 (void return!)
            [HarmonyPatch(typeof(Player), MethodType.Constructor, new[] { typeof(int) })]
            public static class BadConstructorResultPatch
            {
                [HarmonyPostfix]
                public static void Postfix(Player __result, int seed) => _ = (__result, seed);
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            extraReferences: [InteropStubRef.Value]);

        var diags = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new HarmonyPatchSafetyAnalyzer()]);

        Assert.DoesNotContain(diags, static d => d.Id == "SPTIL008");
        Assert.DoesNotContain(diags, static d => d.Id == "SPTIL009");
        var digitDiag = Assert.Single(diags, static d => d.Id == "SPTIL005");
        Assert.Contains("___0", digitDiag.GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.Contains("Il2CppDigitIndexFieldPatch", digitDiag.GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
        var ctorDiag = Assert.Single(diags, static d => d.Id == "SPTIL006");
        Assert.Contains("returns void", ctorDiag.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sptil003_RejectsInvalidSemVerPrereleaseAndBuildCharsets_AllowsValidSemVer2()
    {
        const string source = """
            using BepInEx;
            using BepInEx.Unity.IL2CPP;

            namespace SampleMod;

            [BepInPlugin("com.author.semver", "SemVerProbe", "1.0.0")]
            [BepInDependency("com.other.valid", ">=1.2.3-alpha.1+build.42-x")]
            [BepInDependency("com.other.badchar", ">=1.2.3-bad!char")]
            [BepInDependency("com.other.leadingzero", ">=1.2.3-01")]
            [BepInDependency("com.other.emptyid", ">=1.2.3-alpha..1")]
            [BepInDependency("com.other.badbuild", ">=1.2.3+bad_meta")]
            public sealed class SemVerProbePlugin : BasePlugin
            {
                public override void Load() { }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(source, includeBepInExIl2Cpp: true);
        var diags = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new BepInDependencyAnalyzer()]);

        Assert.Equal(4, diags.Count(static d => d.Id == "SPTIL003"));
        Assert.DoesNotContain(diags, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("1.2.3-alpha.1+build.42-x", StringComparison.Ordinal));
    }
}
