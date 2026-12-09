using System.Globalization;
using SptIl2CppDoctor.Analyzers.Tests.TestHelpers;
using Xunit;

namespace SptIl2CppDoctor.Analyzers.Tests;

public sealed class LifecycleAnalyzerTests
{
    [Fact]
    public async Task SelfGate_WithoutBepInExIl2CppReference_EmitsZeroDiagnostics()
    {
        const string source = """
            using BepInEx;

            namespace LegacyMonoMod;

            [BepInPlugin("com.author.legacy", "Legacy", "1.0.0")]
            public sealed class LegacyPlugin : BaseUnityPlugin
            {
                private void Awake() { }
                private void Update() { }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: false,
            includeLegacyMonoBepInEx: true);

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new PluginLifecycleAnalyzer()]);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public async Task Sptil001_DirectAndIndirectResolvedBaseUnityPlugin_ReportsError()
    {
        const string source = """
            using BepInEx;

            namespace SampleMod;

            [BepInPlugin("com.author.direct", "Direct", "1.0.0")]
            public sealed class DirectLegacyPlugin : BaseUnityPlugin
            {
            }

            public abstract class SharedMonoBase : BaseUnityPlugin
            {
            }

            [BepInPlugin("com.author.indirect", "Indirect", "1.0.0")]
            public sealed class IndirectLegacyPlugin : SharedMonoBase
            {
            }

            [BepInPlugin("com.author.mono6", "Mono6", "1.0.0")]
            public sealed class BepInEx6MonoPlugin : BepInEx.Unity.Mono.BaseUnityPlugin
            {
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            includeLegacyMonoBepInEx: true,
            includeBepInEx6Mono: true);

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new PluginLifecycleAnalyzer()]);

        var sptil001 = diagnostics.Where(static d => d.Id == "SPTIL001").ToArray();
        Assert.Equal(3, sptil001.Length);
        Assert.Contains(sptil001, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("DirectLegacyPlugin", StringComparison.Ordinal));
        Assert.Contains(sptil001, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("IndirectLegacyPlugin", StringComparison.Ordinal));
        Assert.Contains(sptil001, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("BepInEx6MonoPlugin", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Sptil001_UnresolvedBaseUnityPluginAfterRemovingMonoPackage_StillReportsError()
    {
        const string source = """
            using BepInEx;

            namespace HalfPortedMod;

            [BepInPlugin("com.author.halfported", "HalfPorted", "1.0.0")]
            public sealed class HalfPortedPlugin : BaseUnityPlugin
            {
            }

            [BepInPlugin("com.author.qualified", "Qualified", "1.0.0")]
            public sealed class QualifiedHalfPortedPlugin : BepInEx.BaseUnityPlugin
            {
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            includeLegacyMonoBepInEx: false);

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new PluginLifecycleAnalyzer()]);

        var sptil001 = diagnostics.Where(static d => d.Id == "SPTIL001").ToArray();
        Assert.Equal(2, sptil001.Length);
        Assert.Contains(sptil001, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("HalfPortedPlugin", StringComparison.Ordinal));
        Assert.Contains(sptil001, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("QualifiedHalfPortedPlugin", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Sptil001_ValidBasePluginAndUnrelatedCustomType_EmitsZeroDiagnostics()
    {
        const string source = """
            using BepInEx;
            using BepInEx.Unity.IL2CPP;

            namespace CustomFramework
            {
                public abstract class BaseUnityPlugin { }
            }

            namespace SampleMod
            {
                [BepInPlugin("com.author.valid", "Valid", "1.0.0")]
                public sealed class ValidPlugin : BasePlugin
                {
                    public override void Load()
                    {
                        Log.LogInfo("Loaded!");
                    }
                }

                public sealed class NonPluginCustomSubclass : CustomFramework.BaseUnityPlugin
                {
                }

                [BepInPlugin("com.author.other", "Other", "1.0.0")]
                public sealed class UnrelatedMissingVendorPlugin : MissingVendorNamespace.BaseUnityPlugin
                {
                }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(source, includeBepInExIl2Cpp: true);
        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new PluginLifecycleAnalyzer()]);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public async Task Sptil002_StrandedUnityLifecycleMessagesOnBasePlugin_ReportsAllNineCallbacksAndCoroutineStart()
    {
        const string source = """
            using System.Collections;
            using BepInEx;
            using BepInEx.Unity.IL2CPP;

            namespace SampleMod;

            [BepInPlugin("com.author.stranded", "Stranded", "1.0.0")]
            public class StrandedPlugin : BasePlugin
            {
                public override void Load() { }

                private void Awake() { }
                private void Update() { }
                private void FixedUpdate() { }
                private void LateUpdate() { }
                private void OnGUI() { }
                private void OnDestroy() { }
                private void OnEnable() { }
                private void OnDisable() { }
                private void Start() { }
            }

            public abstract class IntermediatePluginBase : BasePlugin
            {
            }

            public sealed class CoroutineStartPlugin : IntermediatePluginBase
            {
                public override void Load() { }

                private IEnumerator Start()
                {
                    yield break;
                }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(source, includeBepInExIl2Cpp: true);
        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new PluginLifecycleAnalyzer()]);

        var sptil002 = diagnostics.Where(static d => d.Id == "SPTIL002").ToArray();
        Assert.Equal(10, sptil002.Length);
        foreach (var expected in new[] { "Awake", "Start", "Update", "FixedUpdate", "LateUpdate", "OnGUI", "OnDestroy", "OnEnable", "OnDisable" })
        {
            Assert.Contains(sptil002, d => d.GetMessage(CultureInfo.InvariantCulture).Contains($"'{expected}()'", StringComparison.Ordinal));
        }

        Assert.Contains(
            sptil002,
            static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("CoroutineStartPlugin", StringComparison.Ordinal) &&
                        d.GetMessage(CultureInfo.InvariantCulture).Contains("'Start()'", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Sptil002_ValidBasePluginHelpersAndInjectedMonoBehaviourLifecycle_EmitsZeroDiagnostics()
    {
        const string source = """
            using System;
            using BepInEx;
            using BepInEx.Unity.IL2CPP;
            using UnityEngine;

            namespace SampleMod;

            [BepInPlugin("com.author.clean", "Clean", "1.0.0")]
            public sealed class CleanPlugin : BasePlugin
            {
                private ModUpdater? _updater;

                public override void Load()
                {
                    _updater = AddComponent<ModUpdater>();
                    Start("http://127.0.0.1:6969");
                    Update(42);
                }

                public override bool Unload() => true;

                // Parameterized, static, generic, or event-handler methods are NOT Unity MonoBehaviour messages
                private void Start(string serverUrl) { }
                private static void Update(int tick) { }
                private static void Awake() { }
                private void LateUpdate<T>() { }
                private void OnApplicationQuit() { }
            }

            public sealed class ModUpdater : MonoBehaviour
            {
                public ModUpdater(IntPtr ptr) : base(ptr) { }

                private void Awake() { }
                private void Start() { }
                private void Update() { }
                private void OnGUI() { }
                private void OnDestroy() { }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(source, includeBepInExIl2Cpp: true);
        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new PluginLifecycleAnalyzer()]);

        Assert.Empty(diagnostics);
    }
}
