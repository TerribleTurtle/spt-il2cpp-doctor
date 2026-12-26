using System.Globalization;
using SptIl2CppDoctor.Analyzers.Tests.TestHelpers;
using Xunit;

namespace SptIl2CppDoctor.Analyzers.Tests;

public sealed class DiagnosticSuppressorTests
{
    [Fact]
    public async Task SelfGate_WithoutBepInExIl2CppReference_DoesNotSuppressBepInEx002OrIde0051()
    {
        const string source = """
            using System;
            using BepInEx;
            using SPTushonka.Reflection.Patching;
            using UnityEngine;

            namespace NonIl2CppProject;

            [BepInPlugin("com.author.nonil2cpp", "NonIl2Cpp", "1.0.0")]
            public sealed class BrokenPlugin
            {
            }

            public sealed class SamplePatch
            {
                [PatchPrefix]
                private static bool Prefix() => true;
            }

            public sealed class SampleBehaviour : MonoBehaviour
            {
                public SampleBehaviour(IntPtr ptr) : base(ptr) { }
                private void Awake() { }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(source, includeBepInExIl2Cpp: false);
        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [
                new AnalyzerTestHarness.UpstreamBepInEx002StubAnalyzer(),
                new AnalyzerTestHarness.UpstreamIde0051StubAnalyzer(),
                new BepInExPluginBaseSuppressor(),
                new Il2CppUnusedMemberSuppressor(),
            ],
            reportSuppressedDiagnostics: false);

        Assert.Contains(diagnostics, static d => d.Id == "BepInEx002");
        Assert.Equal(2, diagnostics.Count(static d => d.Id == "IDE0051"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Sptsup01_ValidBasePluginDirectAndIndirect_SuppressesBepInEx002_PreservesNonBasePluginWarning(
        bool reportOnAttributeSyntax)
    {
        const string source = """
            using BepInEx;
            using BepInEx.Unity.IL2CPP;

            namespace SampleMod;

            [BepInPlugin("com.author.valid", "Valid", "1.0.0")]
            public sealed class ValidDirectPlugin : BasePlugin
            {
                public override void Load() { }
            }

            public abstract class SharedIl2CppPluginBase : BasePlugin
            {
            }

            [BepInPlugin("com.author.indirect", "Indirect", "1.0.0")]
            public sealed class ValidIndirectPlugin : SharedIl2CppPluginBase
            {
                public override void Load() { }
            }

            [BepInPlugin("com.author.broken", "Broken", "1.0.0")]
            public sealed class NotABasePlugin
            {
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(source, includeBepInExIl2Cpp: true);
        var analyzers = new Microsoft.CodeAnalysis.Diagnostics.DiagnosticAnalyzer[]
        {
            new AnalyzerTestHarness.UpstreamBepInEx002StubAnalyzer(reportOnAttributeSyntax),
            new BepInExPluginBaseSuppressor(),
        };

        var allWithSuppressed = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [.. analyzers],
            reportSuppressedDiagnostics: true);

        Assert.Equal(3, allWithSuppressed.Length);
        Assert.Contains(
            allWithSuppressed,
            static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("ValidDirectPlugin", StringComparison.Ordinal) && d.IsSuppressed);
        Assert.Contains(
            allWithSuppressed,
            static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("ValidIndirectPlugin", StringComparison.Ordinal) && d.IsSuppressed);
        Assert.Contains(
            allWithSuppressed,
            static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("NotABasePlugin", StringComparison.Ordinal) && !d.IsSuppressed);

        var activeOnly = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [.. analyzers],
            reportSuppressedDiagnostics: false);

        var remaining = Assert.Single(activeOnly);
        Assert.Equal("BepInEx002", remaining.Id);
        Assert.Contains("NotABasePlugin", remaining.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Sptsup02_SptPatchHandlersAndInjectedUnityMessages_SuppressesIde0051_PreservesRealDeadCode(
        bool reportOnFullDeclarationSyntax)
    {
        const string source = """
            using System;
            using System.Collections;
            using System.Reflection;
            using BepInEx;
            using BepInEx.Unity.IL2CPP;
            using Il2CppInterop.Runtime.Attributes;
            using SPTushonka.Reflection.Patching;
            using UnityEngine;

            namespace CustomUnrelated
            {
                [AttributeUsage(AttributeTargets.Method)]
                public sealed class PatchPrefixAttribute : Attribute { }
            }

            namespace SampleMod
            {
                public sealed class SampleModulePatch : ModulePatch
                {
                    private int _trulyUnusedField;

                    protected override MethodBase? GetTargetMethod() => null;

                    [PatchPrefix]
                    private static bool Prefix()
                    {
                        void TrulyUnusedLocal() { }
                        return true;
                    }

                    [PatchPostfix]
                    private static void Postfix() { }

                    [PatchFinalizer]
                    private static Exception? Finalizer(Exception __exception) => __exception;

                    private static void TrulyUnusedHelper() { }

                    [CustomUnrelated.PatchPrefix]
                    private static void FakePatchPrefixFromWrongNamespace() { }
                }

                public sealed class InjectedRaidComponent : MonoBehaviour
                {
                    public InjectedRaidComponent(IntPtr ptr) : base(ptr) { }

                    private void Awake() { }
                    private void Update() { }
                    private void FixedUpdate() { }
                    private void LateUpdate() { }
                    private void OnGUI() { }
                    private void OnDestroy() { }
                    private void OnEnable() { }
                    private void OnDisable() { }
                    private void OnTriggerEnter(Collider other) { }
                    private void OnApplicationFocus(bool hasFocus) { }
                    private IEnumerator Start() { yield break; }

                    [HideFromIl2Cpp]
                    private void Reset() { }

                    private void OnCustomRaidEvent(int playerCount) { }
                    private void UnusedComponentHelper() { }
                }

                public sealed class PlainManagedClass
                {
                    private void Awake() { }
                    private void Update() { }
                }

                [BepInPlugin("com.author.plugin", "Plugin", "1.0.0")]
                public sealed class PluginWithStrandedAwake : BasePlugin
                {
                    public override void Load() { }
                    private void Awake() { }
                }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(source, includeBepInExIl2Cpp: true);
        var analyzers = new Microsoft.CodeAnalysis.Diagnostics.DiagnosticAnalyzer[]
        {
            new AnalyzerTestHarness.UpstreamIde0051StubAnalyzer(reportOnFullDeclarationSyntax),
            new Il2CppUnusedMemberSuppressor(),
        };

        var activeDiagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [.. analyzers],
            reportSuppressedDiagnostics: false);

        var activeMessages = activeDiagnostics
            .Select(static d => d.GetMessage(CultureInfo.InvariantCulture))
            .ToArray();

        // Suppressed: 3 SPT [Patch*] methods + 11 valid Il2CppObjectBase Unity messages -> 0 active IDE0051
        Assert.DoesNotContain(activeMessages, static m => m.Contains("SampleModulePatch.Prefix", StringComparison.Ordinal));
        Assert.DoesNotContain(activeMessages, static m => m.Contains("SampleModulePatch.Postfix", StringComparison.Ordinal));
        Assert.DoesNotContain(activeMessages, static m => m.Contains("SampleModulePatch.Finalizer", StringComparison.Ordinal));
        foreach (var msgName in new[]
        {
            "Awake", "Update", "FixedUpdate", "LateUpdate", "OnGUI",
            "OnDestroy", "OnEnable", "OnDisable", "OnTriggerEnter", "OnApplicationFocus", "Start",
        })
        {
            Assert.DoesNotContain(activeMessages, m => m.Contains($"InjectedRaidComponent.{msgName}", StringComparison.Ordinal));
        }

        // Unsuppressed: genuinely unused members, local function, [HideFromIl2Cpp] method, plain C# class, BasePlugin stranded Awake
        Assert.Contains(activeMessages, static m => m.Contains("SampleModulePatch._trulyUnusedField", StringComparison.Ordinal));
        Assert.Contains(activeMessages, static m => m.Contains("TrulyUnusedLocal", StringComparison.Ordinal));
        Assert.Contains(activeMessages, static m => m.Contains("SampleModulePatch.TrulyUnusedHelper", StringComparison.Ordinal));
        Assert.Contains(activeMessages, static m => m.Contains("SampleModulePatch.FakePatchPrefixFromWrongNamespace", StringComparison.Ordinal));
        Assert.Contains(activeMessages, static m => m.Contains("InjectedRaidComponent.Reset", StringComparison.Ordinal));
        Assert.Contains(activeMessages, static m => m.Contains("InjectedRaidComponent.OnCustomRaidEvent", StringComparison.Ordinal));
        Assert.Contains(activeMessages, static m => m.Contains("InjectedRaidComponent.UnusedComponentHelper", StringComparison.Ordinal));
        Assert.Contains(activeMessages, static m => m.Contains("PlainManagedClass.Awake", StringComparison.Ordinal));
        Assert.Contains(activeMessages, static m => m.Contains("PlainManagedClass.Update", StringComparison.Ordinal));
        Assert.Contains(activeMessages, static m => m.Contains("PluginWithStrandedAwake.Awake", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AllWave4ARulesAndSuppressorsTogether_ValidSpt50Mod_ProducesZeroDiagnostics()
    {
        const string source = """
            using System;
            using System.Reflection;
            using BepInEx;
            using BepInEx.Unity.IL2CPP;
            using SPTushonka.Reflection.Patching;
            using UnityEngine;

            namespace ValidSpt50Mod;

            [BepInPlugin("com.author.cleanmod", "CleanMod", "1.0.0")]
            [BepInDependency("com.sptushonka.core", BepInDependency.DependencyFlags.HardDependency)]
            [BepInDependency("com.sptushonka.custom", ">=5.0.0-pre.1")]
            [BepInDependency("com.fika.core", "^3.0.0")]
            public sealed class CleanModPlugin : BasePlugin
            {
                public override void Load()
                {
                    AddComponent<CleanOverlayBehaviour>();
                }
            }

            public sealed class CleanOverlayBehaviour : MonoBehaviour
            {
                public CleanOverlayBehaviour(IntPtr ptr) : base(ptr) { }

                private void Awake() { }
                private void Update() { }
                private void OnGUI() { }
                private void OnDestroy() { }
            }

            public sealed class CleanDamagePatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() => null;

                [PatchPrefix]
                private static bool Prefix() => true;

                [PatchPostfix]
                private static void Postfix() { }

                [PatchFinalizer]
                private static Exception? Finalizer(Exception __exception) => __exception;
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(source, includeBepInExIl2Cpp: true);
        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [
                new PluginLifecycleAnalyzer(),
                new BepInDependencyAnalyzer(),
                new BepInExPluginBaseSuppressor(),
                new Il2CppUnusedMemberSuppressor(),
                new AnalyzerTestHarness.UpstreamBepInEx002StubAnalyzer(),
                new AnalyzerTestHarness.UpstreamIde0051StubAnalyzer(),
            ],
            reportSuppressedDiagnostics: false);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public async Task Sptsup02_PatchReverseAttribute_SuppressesIde0051()
    {
        const string patchReverseAttrSource = """
            using System;

            namespace SPTushonka.Reflection.Patching
            {
                [AttributeUsage(AttributeTargets.Method)]
                public sealed class PatchReverseAttribute : Attribute { }
            }
            """;

        const string source = """
            using System.Reflection;
            using SPTushonka.Reflection.Patching;

            namespace SampleMod;

            public sealed class ReverseStubPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() => null;

                [PatchReverse]
                private static void ReverseOriginal() { }

                private static void TrulyUnusedHelper() { }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateMultiFileModCompilation(
            [source, patchReverseAttrSource],
            includeBepInExIl2Cpp: true);

        var activeDiagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [
                new AnalyzerTestHarness.UpstreamIde0051StubAnalyzer(),
                new Il2CppUnusedMemberSuppressor(),
            ],
            reportSuppressedDiagnostics: false);

        var remaining = Assert.Single(activeDiagnostics);
        Assert.Equal("IDE0051", remaining.Id);
        Assert.Contains("TrulyUnusedHelper", remaining.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sptsup02_SuppressesOnAudioFilterReadWithIl2CppStructArrayFloat_NotFloatArray_AndSuppressesOnAnimatorMove()
    {
        const string source = """
            using System;
            using Il2CppInterop.Runtime.InteropTypes.Arrays;
            using UnityEngine;

            namespace SampleMod;

            public sealed class AudioAndAnimatorBehaviour : MonoBehaviour
            {
                public AudioAndAnimatorBehaviour(IntPtr ptr) : base(ptr) { }

                // Valid IL2CPP signatures -> MUST be suppressed by SPTSUP02
                private void OnAudioFilterRead(Il2CppStructArray<float> data, int channels) { }
                private void OnAnimatorMove() { }

                // Invalid managed float[] signature -> MUST NOT be suppressed by SPTSUP02
                private void OnAudioFilterRead(float[] data, int channels) { }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(source, includeBepInExIl2Cpp: true);
        var activeDiagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [
                new AnalyzerTestHarness.UpstreamIde0051StubAnalyzer(),
                new Il2CppUnusedMemberSuppressor(),
            ],
            reportSuppressedDiagnostics: false);

        var remaining = Assert.Single(activeDiagnostics);
        Assert.Equal("IDE0051", remaining.Id);
        Assert.Contains("OnAudioFilterRead", remaining.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.DoesNotContain(activeDiagnostics, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("OnAnimatorMove", StringComparison.Ordinal));
    }
}
