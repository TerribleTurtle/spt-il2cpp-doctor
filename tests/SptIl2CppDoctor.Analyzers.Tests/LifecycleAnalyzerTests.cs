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

    [Fact]
    public async Task Sptil022_UnresolvedAndResolvedLegacyChainloaderAccesses_ReportsError()
    {
        const string source = """
            using BepInEx.Bootstrap;
            using LegacyCL = BepInEx.Bootstrap.Chainloader;

            namespace SampleMod;

            public static class ModCompat
            {
                public static bool CheckAll()
                {
                    var a = Chainloader.PluginInfos.ContainsKey("com.other.mod");
                    Chainloader.DependencyErrors.Add("missing");
                    var b = BepInEx.Bootstrap.Chainloader.PluginInfos.ContainsKey("com.other.mod");
                    var c = global::BepInEx.Bootstrap.Chainloader.DependencyErrors.Count > 0;
                    var d = Chainloader.ManagerObject != null;
                    var e = LegacyCL.PluginInfos.ContainsKey("com.alias.mod");
                    return a && b && c && d && e;
                }
            }
            """;

        // 1. Standard SPT 5.0 project without Mono BepInEx.dll (unresolved Chainloader)
        var unresolvedCompilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            includeLegacyMonoBepInEx: false);

        var unresolvedDiags = (await AnalyzerTestHarness.RunAnalyzersAsync(
            unresolvedCompilation,
            [new PluginLifecycleAnalyzer()]))
            .Where(static d => d.Id == "SPTIL022")
            .ToArray();

        Assert.Equal(6, unresolvedDiags.Length);
        Assert.Contains(unresolvedDiags, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("IL2CPPChainloader.Instance.Plugins", StringComparison.Ordinal));
        Assert.Contains(unresolvedDiags, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("IL2CPPChainloader.Instance.DependencyErrors", StringComparison.Ordinal));
        Assert.Contains(unresolvedDiags, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("AddUnityComponent<T>()", StringComparison.Ordinal));

        // 2. Dual-referenced project with Mono BepInEx.dll (resolved BepInEx.Bootstrap.Chainloader)
        var resolvedCompilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            includeLegacyMonoBepInEx: true);

        var resolvedDiags = (await AnalyzerTestHarness.RunAnalyzersAsync(
            resolvedCompilation,
            [new PluginLifecycleAnalyzer()]))
            .Where(static d => d.Id == "SPTIL022")
            .ToArray();

        Assert.Equal(6, resolvedDiags.Length);
    }

    [Fact]
    public async Task Sptil022_ValidIl2CppChainloaderCustomChainloaderAndDisabledIfdef_EmitsZeroDiagnostics()
    {
        const string source = """
            #define SPT5_IL2CPP
            using System.Collections.Generic;
            using BepInEx.Unity.IL2CPP;

            namespace CustomNamespace
            {
                public static class Chainloader
                {
                    public static Dictionary<string, string> PluginInfos { get; } = new();
                    public static List<string> DependencyErrors { get; } = new();
                }
            }

            namespace SampleMod
            {
                public static class CleanCompat
                {
                    public static bool IsLoaded(string guid)
                    {
            #if SPT5_IL2CPP
                        var il2cppOk = IL2CPPChainloader.Instance.Plugins.ContainsKey(guid);
                        var errCount = IL2CPPChainloader.Instance.DependencyErrors.Count;
                        var customOk = CustomNamespace.Chainloader.PluginInfos.ContainsKey(guid);
                        var Chainloader = new { PluginInfos = new Dictionary<string, string>() };
                        var localOk = Chainloader.PluginInfos.ContainsKey(guid);
                        var nameOfPluginInfos = nameof(BepInEx.Bootstrap.Chainloader.PluginInfos);
                        var nameOfDepErrors = nameof(BepInEx.Bootstrap.Chainloader.DependencyErrors);
                        return il2cppOk && errCount == 0 && customOk && localOk && nameOfPluginInfos.Length > 0 && nameOfDepErrors.Length > 0;
            #else
                        return BepInEx.Bootstrap.Chainloader.PluginInfos.ContainsKey(guid);
            #endif
                    }
                }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: true,
            includeLegacyMonoBepInEx: true);

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new PluginLifecycleAnalyzer()]);

        Assert.Empty(diagnostics);

        // Also verify nameof(...) with unresolved Chainloader (no Mono BepInEx.dll) emits zero diagnostics
        const string unresolvedNameofSource = """
            using BepInEx.Bootstrap;

            namespace SampleMod;

            public static class NameofOnly
            {
                public static string Label() => nameof(Chainloader.PluginInfos);
            }
            """;

        var unresolvedNameofCompilation = AnalyzerTestHarness.CreateModCompilation(
            unresolvedNameofSource,
            includeBepInExIl2Cpp: true,
            includeLegacyMonoBepInEx: false);

        var unresolvedNameofDiagnostics = (await AnalyzerTestHarness.RunAnalyzersAsync(
            unresolvedNameofCompilation,
            [new PluginLifecycleAnalyzer()]))
            .Where(static d => d.Id == "SPTIL022")
            .ToArray();

        Assert.Empty(unresolvedNameofDiagnostics);
    }

    [Fact]
    public async Task Sptil022_GlobalUsingNamespaceAndAliasAcrossFiles_ReportsError()
    {
        const string globalUsingsSource = """
            global using BepInEx.Bootstrap;
            global using GlobalLegacyCL = BepInEx.Bootstrap.Chainloader;
            """;

        const string consumerSource = """
            namespace SampleMod;

            public static class GlobalUsingConsumer
            {
                public static bool Check()
                {
                    var hasMgr = Chainloader.ManagerObject != null;
                    var hasOther = GlobalLegacyCL.PluginInfos.ContainsKey("com.other.mod");
                    return hasMgr && hasOther;
                }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateMultiFileModCompilation(
            [globalUsingsSource, consumerSource],
            includeBepInExIl2Cpp: true,
            includeLegacyMonoBepInEx: false);

        var diagnostics = (await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new PluginLifecycleAnalyzer()]))
            .Where(static d => d.Id == "SPTIL022")
            .ToArray();

        Assert.Equal(2, diagnostics.Length);
        Assert.Contains(diagnostics, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("AddUnityComponent<T>()", StringComparison.Ordinal));
        Assert.Contains(diagnostics, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("IL2CPPChainloader.Instance.Plugins", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Sptil022_WithoutBepInExIl2CppReference_SelfGatesToZeroDiagnostics()
    {
        const string source = """
            using BepInEx.Bootstrap;

            namespace LegacyMonoMod;

            public static class Compat
            {
                public static bool HasOther() => Chainloader.PluginInfos.ContainsKey("com.other.mod");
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
    public async Task Sptil002_SuppressesWhenInvokedByLoadOrRegisteredMonoBehaviour_AndFlagsUninvokedOrUnregistered()
    {
        const string source = """
            using System;
            using BepInEx;
            using BepInEx.Unity.IL2CPP;
            using UnityEngine;

            namespace SampleMod;

            [BepInPlugin("com.author.forwarded", "Forwarded", "1.0.0")]
            public sealed class ForwardedPlugin : BasePlugin
            {
                public static ForwardedPlugin Instance { get; private set; } = null!;

                public override void Load()
                {
                    Instance = this;
                    Awake();
                    AddComponent<RegisteredDriver>();
                    IL2CPPChainloader.AddUnityComponent<ChainloaderDriver>();
                }

                // Suppressed: explicitly invoked from Load()
                private void Awake() { }

                // Suppressed: invoked by RegisteredDriver registered via AddComponent<T>()
                internal void Update() { }

                // Suppressed: invoked by ChainloaderDriver registered via AddUnityComponent<T>()
                internal void OnGUI() { }

                // Still flagged: invoked only by an unregistered MonoBehaviour
                internal void OnDestroy() { }

                // Still flagged: invoked only by a non-Load helper method
                private void FixedUpdate() { }
                public void RecoverOnError() => FixedUpdate();

                // Still flagged: never invoked
                private void LateUpdate() { }
            }

            public sealed class RegisteredDriver : MonoBehaviour
            {
                public RegisteredDriver(IntPtr ptr) : base(ptr) { }
                private void Update() => ForwardedPlugin.Instance.Update();
            }

            public sealed class ChainloaderDriver : MonoBehaviour
            {
                public ChainloaderDriver(IntPtr ptr) : base(ptr) { }
                private void OnGUI() => ForwardedPlugin.Instance.OnGUI();
            }

            public sealed class UnregisteredDriver : MonoBehaviour
            {
                public UnregisteredDriver(IntPtr ptr) : base(ptr) { }
                private void OnDestroy() => ForwardedPlugin.Instance.OnDestroy();
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(source, includeBepInExIl2Cpp: true);
        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new PluginLifecycleAnalyzer()]);

        var sptil002 = diagnostics
            .Where(static d => d.Id == "SPTIL002")
            .Select(static d => d.GetMessage(CultureInfo.InvariantCulture))
            .ToArray();

        Assert.Equal(3, sptil002.Length);
        Assert.Contains(sptil002, static m => m.Contains("'OnDestroy()'", StringComparison.Ordinal));
        Assert.Contains(sptil002, static m => m.Contains("'FixedUpdate()'", StringComparison.Ordinal));
        Assert.Contains(sptil002, static m => m.Contains("'LateUpdate()'", StringComparison.Ordinal));
        Assert.DoesNotContain(sptil002, static m => m.Contains("'Awake()'", StringComparison.Ordinal));
        Assert.DoesNotContain(sptil002, static m => m.Contains("'Update()'", StringComparison.Ordinal));
        Assert.DoesNotContain(sptil002, static m => m.Contains("'OnGUI()'", StringComparison.Ordinal));
    }
}
