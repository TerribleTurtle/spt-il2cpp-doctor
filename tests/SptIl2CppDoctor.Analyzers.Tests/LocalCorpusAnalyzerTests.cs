using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using SptIl2CppDoctor.Analyzers.Tests.TestHelpers;
using Xunit;
using Xunit.Abstractions;

namespace SptIl2CppDoctor.Analyzers.Tests;

public sealed class LocalCorpusAnalyzerTests
{
    private readonly ITestOutputHelper _output;

    public LocalCorpusAnalyzerTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public async Task OfflineGameLibsReferenceStubs_FullWave4AAnd4BSuite_ProducesZeroFalsePositives()
    {
        const string gameLibsRefStubSource = """
            using System;
            using System.Runtime.CompilerServices;
            using Il2CppInterop.Common.Attributes;
            using Il2CppInterop.Runtime.InteropTypes;

            [assembly: ReferenceAssembly]

            namespace Dissonance
            {
                public interface IDissonancePlayer : IIl2CppObjectBase
                {
                    int Type { get; }
                }
            }

            namespace EFT
            {
                public class GrenadeFactory : Il2CppSystem.Object
                {
                    public GrenadeFactory(IntPtr ptr) : base(ptr) { }
                    public GrenadeFactory() : base(IntPtr.Zero) { }
                }

                public sealed class MongoID : Il2CppSystem.ValueType
                {
                    public MongoID(IntPtr ptr) : base(ptr) { }
                    public ulong _counter { get; set; }
                    public MongoID Clone() => new MongoID(IntPtr.Zero);
                }

                public class CompositeDisposable : Il2CppSystem.Object
                {
                    public CompositeDisposable(IntPtr ptr) : base(ptr) { }
                    public void AddDisposable(Il2CppSystem.Action destroy) { }
                    public T AddDisposable<T>(T disposable) => disposable;
                }

                namespace InventoryLogic.Operations
                {
                    public class CommandWithOwner : Il2CppSystem.Object
                    {
                        public CommandWithOwner(IntPtr ptr) : base(ptr) { }
                        public CommandWithOwner() : base(IntPtr.Zero) { }
                    }
                }

                public class Player : UnityEngine.MonoBehaviour, Dissonance.IDissonancePlayer
                {
                    public Player(IntPtr ptr) : base(ptr) { }
                    public void Init() { }
                    public float Health { get => 0f; set { } }
                    int Dissonance.IDissonancePlayer.Type => 0;
                }

                public class LocalPlayer : Player
                {
                    public LocalPlayer(IntPtr ptr) : base(ptr) { }
                }
            }
            """;

        var gameLibsStubRef = AnalyzerTestHarness.CompileInteropStubReference(
            "Assembly-CSharp",
            gameLibsRefStubSource,
            metadataOnly: true);

        const string modSource = """
            using System;
            using System.Reflection;
            using BepInEx;
            using BepInEx.Unity.IL2CPP;
            using Dissonance;
            using EFT;
            using EFT.InventoryLogic.Operations;
            using HarmonyLib;
            using Il2CppInterop.Runtime.Attributes;
            using Il2CppInterop.Runtime.Injection;
            using Il2CppInterop.Runtime.InteropTypes.Fields;
            using SPTushonka.Reflection.Patching;

            namespace SampleCiMod;

            [BepInPlugin("com.author.cimod", "CiMod", "1.0.0")]
            [BepInDependency("com.sptushonka.core", ">=5.0.0-pre.1")]
            public sealed class CiPlugin : BasePlugin
            {
                public override void Load() { }
            }

            public sealed class CleanPlayerInitPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() => typeof(Player).GetMethod(nameof(Player.Init));

                [PatchPrefix]
                private static bool Prefix(Player __instance) => true;
            }

            public sealed class CleanStubPropertyPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    AccessTools.PropertyGetter(typeof(Player), nameof(Player.Health));

                [PatchPostfix]
                private static void Postfix(ref float __result) { }
            }

            public sealed class CleanExplicitInterfacePatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    AccessTools.PropertyGetter(typeof(Player), "Dissonance.IDissonancePlayer.Type");

                [PatchPostfix]
                private static void Postfix(ref int __result) { }
            }

            public sealed class CleanInjectedGrenadeFactory : GrenadeFactory
            {
                public CleanInjectedGrenadeFactory(IntPtr ptr) : base(ptr) { }

                public CleanInjectedGrenadeFactory()
                    : base(ClassInjector.DerivedConstructorPointer<CleanInjectedGrenadeFactory>())
                {
                    ClassInjector.DerivedConstructorBody(this);
                    ClassInjector.InvokeBaseConstructor<GrenadeFactory>(this);
                }

                [HideFromIl2Cpp]
                public T HiddenGenericHelper<T>(Span<byte> scratch, T item) => item;

                public static bool CheckValidCasts(
                    Player player,
                    IDissonancePlayer dissonancePlayer,
                    Il2CppSystem.Collections.Generic.List<Player> players,
                    Il2CppSystem.Object boxed)
                {
                    var unboxed = boxed.Unbox<int>();
                    var list = boxed.TryCast<Il2CppSystem.Collections.Generic.List<Player>>();
                    return player is LocalPlayer &&
                           dissonancePlayer is Player &&
                           players is System.Collections.Generic.IEnumerable<Player> &&
                           unboxed >= 0 &&
                           list is null;
                }

                public static void CheckWave4DCleanPatterns(CompositeDisposable ui, Action cleanup, MongoID src, Il2CppSystem.Enum rawEnum)
                {
                    ui.AddDisposable((Il2CppSystem.Action)cleanup);
                    var copy = src.Clone();
                    copy._counter = 1;
                    var enumAlias = rawEnum;
                    _ = enumAlias;
                }
            }

            public sealed class CleanPayload : CommandWithOwner
            {
                public Il2CppStringField Action = null!;
                public CleanPayload(IntPtr ptr) : base(ptr) { }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            modSource,
            includeBepInExIl2Cpp: true,
            extraReferences: [gameLibsStubRef]);

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            CreateAllAnalyzersAndSuppressors(),
            reportSuppressedDiagnostics: false);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public async Task LocalSpt50AndFikaCorpus_RealAssembliesGameLibsAndModSources_ProduceZeroFalsePositivesAndCatchRealTraps()
    {
        var spt5Dir = ResolveOptionalSpt5Dir();
        if (spt5Dir is null)
        {
            return; // Passes cleanly in CI environments without local SPT 5.0 install
        }

        var references = LoadRealSpt50MetadataReferences(spt5Dir, interopOverrideDir: null);

        // 1. Tier-1 SPT 5.0 reference plugin + ModulePatch + explicit interface + ByNativeName + managed Harmony + dynamic LINQ
        const string tier1ReferenceSource = """
            using System;
            using System.Collections.Generic;
            using System.Linq;
            using System.Reflection;
            using BepInEx;
            using BepInEx.Unity.IL2CPP;
            using Dissonance;
            using EFT;
            using EFT.InventoryLogic.Operations;
            using EFT.UI;
            using HarmonyLib;
            using Il2CppInterop.Runtime.Attributes;
            using Il2CppInterop.Runtime.Injection;
            using Il2CppInterop.Runtime.InteropTypes.Fields;
            using SPTushonka.Reflection.Il2Cpp;
            using SPTushonka.Reflection.Patching;
            using SPTushonka.Reflection.Utils;
            using UnityEngine;
            using UnityEngine.Networking;

            namespace SPTushonka.ReferenceCheck;

            [BepInPlugin("com.sptushonka.refcheck", "SPTushonka.RefCheck", "5.0.0")]
            [BepInDependency("com.sptushonka.core", BepInDependency.DependencyFlags.HardDependency)]
            [BepInDependency("com.sptushonka.custom", ">=5.0.0-pre.1")]
            public sealed class ReferencePlugin : BasePlugin
            {
                public override void Load()
                {
                    Il2CppInjection.RegisterAll(typeof(ReferencePlugin).Assembly, Log);
                    AddComponent<ReferenceOverlay>();
                }
            }

            public sealed class ReferenceOverlay : MonoBehaviour
            {
                public ReferenceOverlay(IntPtr ptr) : base(ptr) { }

                private void Awake() { }
                private void Start() { }
                private void Update() { }
                private void OnDestroy() => StopHelper(Span<byte>.Empty);

                [HideFromIl2Cpp]
                public T HiddenHelper<T>(Span<byte> scratch, List<T> items) => items[0];

                [HideFromIl2Cpp]
                private static void StopHelper(Span<byte> scratch) { _ = scratch.Length; }
            }

            public sealed class ReferenceCertificateHandler : CertificateHandler
            {
                public ReferenceCertificateHandler(IntPtr ptr) : base(ptr) { }

                public ReferenceCertificateHandler()
                    : base(ClassInjector.DerivedConstructorPointer<ReferenceCertificateHandler>())
                {
                    ClassInjector.DerivedConstructorBody(this);
                    ClassInjector.InvokeBaseConstructor(this);
                }

                public override bool ValidateCertificate(Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<byte> certificateData) => true;
            }

            public static class ReferenceBoundaryPatterns
            {
                public static bool Check(
                    AbstractGame game,
                    IPlayer iPlayer,
                    Il2CppSystem.Collections.Generic.List<Player> players,
                    Il2CppSystem.IDisposable disposable,
                    Il2CppSystem.Object boxedValue)
                {
                    var count = boxedValue.Unbox<int>();
                    var castList = boxedValue.TryCast<Il2CppSystem.Collections.Generic.List<Player>>();
                    return game switch
                    {
                        LocalGame => iPlayer is Player &&
                                     players is IReadOnlyList<Player> &&
                                     disposable is IDisposable &&
                                     count >= 0 &&
                                     castList is not null,
                        _ => false,
                    };
                }

                public static MongoID CheckWave4DCleanPatterns(CompositeDisposable unsubscriber, Action release, MongoID sourceId)
                {
                    unsubscriber.AddDisposable((Il2CppSystem.Action)release);
                    var copy = sourceId.Clone();
                    copy._counter = 42;
                    return copy;
                }
            }

            public sealed class ReferencePayloadCommand : CommandWithOwner
            {
                public Il2CppStringField Action = null!;
                public ReferencePayloadCommand(IntPtr ptr) : base(ptr) { }
                public ReferencePayloadCommand()
                    : base(ClassInjector.DerivedConstructorPointer<ReferencePayloadCommand>())
                {
                    ClassInjector.DerivedConstructorBody(this);
                    ClassInjector.InvokeBaseConstructor<CommandWithOwner>(this);
                }
            }

            public sealed class ReferencePlayerPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() => typeof(Player).GetMethod(nameof(Player.Init));

                [PatchPrefix]
                private static bool Prefix(Player __instance) => true;

                [PatchPostfix]
                private static void Postfix() { }

                [PatchFinalizer]
                private static Exception? Finalizer(Exception __exception) => __exception;
            }

            public sealed class ReferenceExplicitInterfaceVoipPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    AccessTools.PropertyGetter(typeof(Player), "Dissonance.IDissonancePlayer.Type");

                [PatchPrefix]
                private static bool Prefix(Player __instance, ref NetworkPlayerType __result) => true;
            }

            public sealed class ReferenceRealPropertyGetterPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    AccessTools.PropertyGetter(typeof(Skill), nameof(Skill.IsInRaid));

                [PatchPostfix]
                private static void Postfix(ref bool __result) { }
            }

            public sealed class ReferenceByNativeNameLambdaPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    Il2CppMethods.ByNativeName(typeof(MenuScreen), "<Awake>b__22_2");

                [PatchPrefix]
                private static bool Prefix() => true;
            }

            public sealed class ReferenceDynamicLinqPatch : ModulePatch
            {
                protected override MethodBase? GetTargetMethod() =>
                    PatchConstants.EftTypes
                        .FirstOrDefault(static t => t.Name == "TarkovApplication")?
                        .GetMethods()
                        .FirstOrDefault(static m => m.Name == "Init");

                [PatchPrefix]
                private static bool Prefix() => true;
            }

            public sealed class PlainManagedTarget
            {
                private int _counter;
                public void Run(Exception ex) => _ = _counter;
            }

            [HarmonyPatch(typeof(PlainManagedTarget), nameof(PlainManagedTarget.Run))]
            public static class ReferenceManagedHarmonyTranspilerPatch
            {
                [HarmonyTranspiler]
                public static IEnumerable<object> Transpiler(IEnumerable<object> instructions) => instructions;

                [HarmonyPrefix]
                public static void Prefix(ref int ____counter, Exception ex) { }
            }
            """;

        var tier1Tree = CSharpSyntaxTree.ParseText(tier1ReferenceSource, new CSharpParseOptions(LanguageVersion.Preview));
        var tier1Compilation = CSharpCompilation.Create(
            assemblyName: "SPTushonka.ReferenceCheck",
            syntaxTrees: [tier1Tree],
            references: references,
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        var tier1CompileErrors = tier1Compilation.GetDiagnostics()
            .Where(static d => d.Severity == DiagnosticSeverity.Error)
            .ToArray();
        Assert.Empty(tier1CompileErrors);

        var allAnalyzersAndSuppressors = CreateAllAnalyzersAndSuppressors();

        var tier1Diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            tier1Compilation,
            allAnalyzersAndSuppressors,
            reportSuppressedDiagnostics: false);

        foreach (var d in tier1Diagnostics)
        {
            _output.WriteLine($"Tier-1 diagnostic: {d.Id} @ {d.Location}: {d.GetMessage(CultureInfo.InvariantCulture)}");
        }

        Assert.Empty(tier1Diagnostics);

        // 2. Real NuGet EscapeFromTushonka.GameLibs ref/net10.0 reference stubs (if cached locally) -> 0 FPs!
        var gameLibsRefDir = ResolveOptionalGameLibsRefDir();
        if (gameLibsRefDir is not null)
        {
            var gameLibsRefs = LoadRealSpt50MetadataReferences(spt5Dir, interopOverrideDir: gameLibsRefDir);
            var gameLibsCompilation = CSharpCompilation.Create(
                assemblyName: "SPTushonka.GameLibsReferenceCheck",
                syntaxTrees: [tier1Tree],
                references: gameLibsRefs,
                options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

            var gameLibsCompileErrors = gameLibsCompilation.GetDiagnostics()
                .Where(static d => d.Severity == DiagnosticSeverity.Error)
                .ToArray();
            Assert.Empty(gameLibsCompileErrors);

            var gameLibsDiagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
                gameLibsCompilation,
                allAnalyzersAndSuppressors,
                reportSuppressedDiagnostics: false);

            foreach (var d in gameLibsDiagnostics)
            {
                _output.WriteLine($"GameLibs stub diagnostic: {d.Id} @ {d.Location}: {d.GetMessage(CultureInfo.InvariantCulture)}");
            }

            _output.WriteLine($"Verified real EscapeFromTushonka.GameLibs ref stubs at '{gameLibsRefDir}' -> {gameLibsDiagnostics.Length} diagnostics.");
            Assert.Empty(gameLibsDiagnostics);
        }

        // 3. Tier-3 live Fika-Plugin C# source tree (ported 5.0 FikaPlugin + ~250 .cs files)
        var fikaSourceRoot = ResolveOptionalFikaSourceDir();
        if (fikaSourceRoot is null)
        {
            return;
        }

        var parseOptions = new CSharpParseOptions(LanguageVersion.Preview, preprocessorSymbols: ["RELEASE"]);
        var fikaTrees = Directory.EnumerateFiles(fikaSourceRoot, "*.cs", SearchOption.AllDirectories)
            .Where(static p =>
                !p.Contains(@"\bin\", StringComparison.OrdinalIgnoreCase) &&
                !p.Contains(@"\obj\", StringComparison.OrdinalIgnoreCase))
            .OrderBy(static p => p, StringComparer.OrdinalIgnoreCase)
            .Select(path => CSharpSyntaxTree.ParseText(File.ReadAllText(path), parseOptions, path: path))
            .ToArray();

        Assert.NotEmpty(fikaTrees);

        var fikaCompilation = CSharpCompilation.Create(
            assemblyName: "Fika.Core",
            syntaxTrees: fikaTrees,
            references: references,
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true));

        var fikaWave4aDiagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            fikaCompilation,
            [
                new PluginLifecycleAnalyzer(),
                new BepInDependencyAnalyzer(),
                new BepInExPluginBaseSuppressor(),
                new AnalyzerTestHarness.UpstreamBepInEx002StubAnalyzer(),
            ],
            reportSuppressedDiagnostics: false);

        foreach (var d in fikaWave4aDiagnostics)
        {
            _output.WriteLine($"Fika Wave 4A finding: {d.Id} @ {d.Location}: {d.GetMessage(CultureInfo.InvariantCulture)}");
        }

        _output.WriteLine($"Audited {fikaTrees.Length} Fika.Core .cs files -> {fikaWave4aDiagnostics.Length} Wave 4A lifecycle/manifest/BepInEx002 findings.");
        Assert.Empty(fikaWave4aDiagnostics);

        var fikaWave4bDiagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            fikaCompilation,
            [new HarmonyPatchSafetyAnalyzer()],
            reportSuppressedDiagnostics: false);

        foreach (var d in fikaWave4bDiagnostics.OrderBy(static x => x.Id, StringComparer.Ordinal))
        {
            _output.WriteLine($"Fika Wave 4B finding: [{d.Severity}] {d.Id} @ {d.Location}: {d.GetMessage(CultureInfo.InvariantCulture)}");
        }

        var fikaErrors = fikaWave4bDiagnostics.Where(static d => d.Severity == DiagnosticSeverity.Error).ToArray();
        var fikaSptil008 = fikaWave4bDiagnostics.Where(static d => d.Id == "SPTIL008").ToArray();
        var fikaSptil009 = fikaWave4bDiagnostics.Where(static d => d.Id == "SPTIL009").ToArray();

        _output.WriteLine(
            $"Fika.Core Wave 4B summary: errors={fikaErrors.Length}, SPTIL008={fikaSptil008.Length}, SPTIL009={fikaSptil009.Length}, total={fikaWave4bDiagnostics.Length}");

        // Zero false-positive Error diagnostics across all ~250 Fika.Core .cs files (SPTIL004..SPTIL007 == 0)
        Assert.Empty(fikaErrors);

        // Real ground-truth SPTIL008 ([InlinedInto]) & SPTIL009 (generic method / ref-type generic class) hits on Fika.Core sources
        Assert.Equal(10, fikaSptil008.Length);
        Assert.Equal(3, fikaSptil009.Length);
        Assert.Contains(fikaSptil008, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("AbstractGame.get_InRaid", StringComparison.Ordinal));
        Assert.Contains(fikaSptil008, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("MineDirectional.OnTriggerEnter", StringComparison.Ordinal));
        Assert.Contains(fikaSptil008, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("BTRSide.AddPassenger", StringComparison.Ordinal));
        Assert.Contains(
            fikaSptil008,
            static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("BTRSide.RemovePassenger", StringComparison.Ordinal) &&
                        d.GetMessage(CultureInfo.InvariantCulture).Contains("do not patch global engine/BCL method 'UnityEngine.Transform.set_parent(Transform)'", StringComparison.Ordinal));
        Assert.Contains(
            fikaSptil008,
            static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("GameWorld.GrenadeDestroyEvent", StringComparison.Ordinal) &&
                        d.GetMessage(CultureInfo.InvariantCulture).Contains("patch 'EFT.GameWorld.UnregisterGrenade(Throwable)' unless", StringComparison.Ordinal));
        Assert.Contains(fikaSptil009, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("GameWorld.Create", StringComparison.Ordinal));
        Assert.Contains(fikaSptil009, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("_SpawnLoot_b__85_4", StringComparison.Ordinal));
        Assert.Contains(fikaSptil009, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("GetTransferItems", StringComparison.Ordinal));

        var fikaWave4cDiagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            fikaCompilation,
            [
                new ClassInjectionAnalyzer(),
                new Il2CppTypeBoundaryAnalyzer(),
            ],
            reportSuppressedDiagnostics: false);

        foreach (var d in fikaWave4cDiagnostics.OrderBy(static x => x.Id, StringComparer.Ordinal))
        {
            _output.WriteLine($"Fika Wave 4C finding: [{d.Severity}] {d.Id} @ {d.Location}: {d.GetMessage(CultureInfo.InvariantCulture)}");
        }

        var fikaSptil010 = fikaWave4cDiagnostics.Where(static d => d.Id == "SPTIL010").ToArray();
        var fikaSptil011 = fikaWave4cDiagnostics.Where(static d => d.Id == "SPTIL011").ToArray();
        var fikaSptil012 = fikaWave4cDiagnostics.Where(static d => d.Id == "SPTIL012").ToArray();
        var fikaSptil013 = fikaWave4cDiagnostics.Where(static d => d.Id == "SPTIL013").ToArray();
        var fikaSptil017 = fikaWave4cDiagnostics.Where(static d => d.Id == "SPTIL017").ToArray();

        _output.WriteLine(
            $"Fika.Core Wave 4C/5B summary: SPTIL010={fikaSptil010.Length}, SPTIL011={fikaSptil011.Length}, SPTIL012={fikaSptil012.Length}, SPTIL013={fikaSptil013.Length}, SPTIL017={fikaSptil017.Length}, total={fikaWave4cDiagnostics.Length}");

        // Real SPTIL010 bug: FikaObservedGrenade : Grenade lacks public FikaObservedGrenade(IntPtr) : base(ptr) (0 false errors across all 155 other injected types)
        Assert.Single(fikaSptil010);
        Assert.Contains("FikaObservedGrenade", fikaSptil010[0].GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);

        // Zero missing InvokeBaseConstructor or non-pointer : base(...) errors on Fika.Core's 155 properly chained DerivedConstructorPointer hierarchies
        Assert.Empty(fikaSptil011);
        Assert.Empty(fikaSptil017);

        // Real SPTIL012 findings only: generic override FikaPlayer.Proceed<T> + 5 generic methods whose types pass IsTypeSupported and export null MethodPointer entries (0 false errors across Fika's 170 managed-only methods)
        Assert.Equal(6, fikaSptil012.Length);
        Assert.Contains(fikaSptil012, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("FikaPlayer.Proceed", StringComparison.Ordinal));
        Assert.Contains(fikaSptil012, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("ServerPacketSender.SendPacket", StringComparison.Ordinal));
        Assert.Contains(fikaSptil012, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("FikaClient.UnregisterPacket", StringComparison.Ordinal));
        Assert.Contains(fikaSptil012, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("FikaServer.UnregisterPacket", StringComparison.Ordinal));
        Assert.All(
            fikaSptil012,
            static d => Assert.Contains("declares generic type parameters", d.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal));

        // Zero false-positive SPTIL013 errors across all 288 valid Il2CppObjectPool / BridgeSystemInterfaces casts in Fika.Core
        Assert.Empty(fikaSptil013);

        var fikaWave4dDiagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            fikaCompilation,
            [
                new AddDisposableAnalyzer(),
                new Il2CppValueTypeMutationAnalyzer(),
                new NativeJsonModelAnalyzer(),
            ],
            reportSuppressedDiagnostics: false);

        foreach (var d in fikaWave4dDiagnostics.OrderBy(static x => x.Id, StringComparer.Ordinal))
        {
            _output.WriteLine($"Fika Wave 4D finding: [{d.Severity}] {d.Id} @ {d.Location}: {d.GetMessage(CultureInfo.InvariantCulture)}");
        }

        var fikaSptil014 = fikaWave4dDiagnostics.Where(static d => d.Id == "SPTIL014").ToArray();
        var fikaSptil015 = fikaWave4dDiagnostics.Where(static d => d.Id == "SPTIL015").ToArray();
        var fikaSptil016 = fikaWave4dDiagnostics.Where(static d => d.Id == "SPTIL016").ToArray();

        _output.WriteLine(
            $"Fika.Core Wave 4D summary: SPTIL014={fikaSptil014.Length}, SPTIL015={fikaSptil015.Length}, SPTIL016={fikaSptil016.Length}, total={fikaWave4dDiagnostics.Length}");

        // Fika HEAD already converts releaseSingleton to Il2CppSystem.Action (0 SPTIL014) and fixed SendItemsPayload in f34715a2 (0 SPTIL016, including 0 FPs on Notification WebSocket DTOs)
        Assert.Empty(fikaSptil014);
        Assert.Empty(fikaSptil015);
        Assert.Empty(fikaSptil016);

        var fikaWave11Diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            fikaCompilation,
            [
                new ManagedJsonOnIl2CppAnalyzer(),
                new Il2CppThreadScopeAnalyzer(),
            ],
            reportSuppressedDiagnostics: false);

        foreach (var d in fikaWave11Diagnostics.OrderBy(static x => x.Id, StringComparer.Ordinal))
        {
            _output.WriteLine($"Fika Wave 11 finding: [{d.Severity}] {d.Id} @ {d.Location}: {d.GetMessage(CultureInfo.InvariantCulture)}");
        }

        // FikaJson.cs uses explicit JsonSerializerOptions + GameObjectConverterFactory and all AttachToIl2Cpp() sites use 'using var' -> 0 SPTIL018/SPTIL019 FPs
        Assert.Empty(fikaWave11Diagnostics);

        // 4. Live git differential verification on Fika-Plugin commit f34715a2~1 -> f34715a2 (100% in-memory SyntaxTree replacement)
        var fikaRepoRoot = Directory.GetParent(fikaSourceRoot)?.FullName;
        var itemContextTree = fikaTrees.FirstOrDefault(
            static t => t.FilePath.EndsWith(@"UI\Patches\ItemContext_Patch.cs", StringComparison.OrdinalIgnoreCase) ||
                        t.FilePath.EndsWith("UI/Patches/ItemContext_Patch.cs", StringComparison.OrdinalIgnoreCase));

        if (fikaRepoRoot is not null &&
            itemContextTree is not null &&
            Directory.Exists(Path.Combine(fikaRepoRoot, ".git")) &&
            TryReadGitBlob(fikaRepoRoot, "f34715a2~1:Fika.Core/UI/Patches/ItemContext_Patch.cs", out var beforePatchSource) &&
            TryReadGitBlob(fikaRepoRoot, "f34715a2:Fika.Core/UI/Patches/ItemContext_Patch.cs", out var afterPatchSource))
        {
            var beforeTree = CSharpSyntaxTree.ParseText(beforePatchSource, parseOptions, path: itemContextTree.FilePath);
            var afterTree = CSharpSyntaxTree.ParseText(afterPatchSource, parseOptions, path: itemContextTree.FilePath);

            var beforeDiffCompilation = fikaCompilation.ReplaceSyntaxTree(itemContextTree, beforeTree);
            var afterDiffCompilation = fikaCompilation.ReplaceSyntaxTree(itemContextTree, afterTree);

            var beforeSptil016 = await AnalyzerTestHarness.RunAnalyzersAsync(
                beforeDiffCompilation,
                [new NativeJsonModelAnalyzer()],
                reportSuppressedDiagnostics: false);

            var afterSptil016 = await AnalyzerTestHarness.RunAnalyzersAsync(
                afterDiffCompilation,
                [new NativeJsonModelAnalyzer()],
                reportSuppressedDiagnostics: false);

            _output.WriteLine($"Differential Fika f34715a2~1 -> f34715a2 SPTIL016 count: {beforeSptil016.Length} -> {afterSptil016.Length}");
            Assert.Equal(3, beforeSptil016.Length);
            Assert.Contains(beforeSptil016, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("SendItemsPayload.Action", StringComparison.Ordinal));
            Assert.Contains(beforeSptil016, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("SendItemsPayload.ItemIds", StringComparison.Ordinal));
            Assert.Contains(beforeSptil016, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("SendItemsPayload.Target", StringComparison.Ordinal));
            Assert.Empty(afterSptil016);
        }

        // 5. Live git differential verification on Fika-Plugin commit 234fcfa6~1 -> HEAD for SPTIL017 non-pointer : base(...) chaining
        var botHealthTree = fikaTrees.FirstOrDefault(
            static t => t.FilePath.EndsWith(@"Main\BotClasses\BotHealthController.cs", StringComparison.OrdinalIgnoreCase) ||
                        t.FilePath.EndsWith("Main/BotClasses/BotHealthController.cs", StringComparison.OrdinalIgnoreCase));

        if (fikaRepoRoot is not null &&
            botHealthTree is not null &&
            Directory.Exists(Path.Combine(fikaRepoRoot, ".git")) &&
            TryReadGitBlob(fikaRepoRoot, "234fcfa6~1:Fika.Core/Main/BotClasses/BotHealthController.cs", out var beforeBotHealthSource) &&
            TryReadGitBlob(fikaRepoRoot, "HEAD:Fika.Core/Main/BotClasses/BotHealthController.cs", out var afterBotHealthSource))
        {
            var beforeBotTree = CSharpSyntaxTree.ParseText(beforeBotHealthSource, parseOptions, path: botHealthTree.FilePath);
            var afterBotTree = CSharpSyntaxTree.ParseText(afterBotHealthSource, parseOptions, path: botHealthTree.FilePath);

            var beforeBotCompilation = fikaCompilation.ReplaceSyntaxTree(botHealthTree, beforeBotTree);
            var afterBotCompilation = fikaCompilation.ReplaceSyntaxTree(botHealthTree, afterBotTree);

            var beforeSptil017 = (await AnalyzerTestHarness.RunAnalyzersAsync(
                    beforeBotCompilation,
                    [new ClassInjectionAnalyzer()],
                    reportSuppressedDiagnostics: false))
                .Where(static d => d.Id == "SPTIL017")
                .ToArray();

            var afterSptil017 = (await AnalyzerTestHarness.RunAnalyzersAsync(
                    afterBotCompilation,
                    [new ClassInjectionAnalyzer()],
                    reportSuppressedDiagnostics: false))
                .Where(static d => d.Id == "SPTIL017")
                .ToArray();

            _output.WriteLine($"Differential Fika 234fcfa6~1 -> HEAD SPTIL017 count: {beforeSptil017.Length} -> {afterSptil017.Length}");
            var botFinding = Assert.Single(beforeSptil017);
            Assert.Contains("BotHealthController", botFinding.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
            Assert.Empty(afterSptil017);
        }

        // 6. Wave 11 real-SPT-5.0 verification for SPTIL018 (managed JSON vs native IL2CPP Newtonsoft) & SPTIL019 (AttachToIl2Cpp)
        const string wave11RealInteropSource = """
            using System.Text.Json;
            using EFT;
            using Newtonsoft.Json;
            using SPTushonka.Reflection.Il2Cpp;

            namespace Wave11RealCheck;

            public static class RealSpt50Checks
            {
                public static void Check(RaidSettings raidSettings)
                {
                    // Native IL2CPP Newtonsoft.Json (from BepInEx/interop/Newtonsoft.Json.dll) matches FikaHeadlessPlugin.cs:480 -> valid, 0 SPTIL018
                    _ = JsonConvert.SerializeObject(raidSettings);

                    // Managed System.Text.Json.JsonSerializer on real EFT.RaidSettings -> SPTIL018 Error
                    _ = System.Text.Json.JsonSerializer.Serialize(raidSettings);

                    // Properly scoped AttachToIl2Cpp -> valid, 0 SPTIL019
                    using (var ok = MainThread.AttachToIl2Cpp())
                    {
                        _ = ok;
                    }

                    // Discarded AttachToIl2Cpp -> SPTIL019 Warning
                    MainThread.AttachToIl2Cpp();
                }
            }
            """;

        var wave11Tree = CSharpSyntaxTree.ParseText(wave11RealInteropSource, parseOptions, path: "Wave11RealCheck.cs");
        var wave11Compilation = CSharpCompilation.Create(
            assemblyName: "Wave11RealCheck",
            syntaxTrees: [wave11Tree],
            references: references,
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        Assert.Empty(wave11Compilation.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error));

        var wave11RealDiagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            wave11Compilation,
            [
                new ManagedJsonOnIl2CppAnalyzer(),
                new Il2CppThreadScopeAnalyzer(),
            ],
            reportSuppressedDiagnostics: false);

        var realSptil018 = Assert.Single(wave11RealDiagnostics, static d => d.Id == "SPTIL018");
        Assert.Contains("RaidSettings", realSptil018.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        var realSptil019 = Assert.Single(wave11RealDiagnostics, static d => d.Id == "SPTIL019");
        Assert.Contains("AttachToIl2Cpp", realSptil019.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.Equal(2, wave11RealDiagnostics.Length);

        // 7. Live Tier-1 SP-Tushonka/modules (.cs) & FikaHeadlessPlugin.cs:480 check when local SPT_CORPUS_DIR is present
        var corpusDir = ResolveOptionalCorpusDir();
        if (corpusDir is not null)
        {
            var sptModulesDir = Path.Combine(corpusDir, "spt50", "spt-modules-50", "repo");
            if (Directory.Exists(sptModulesDir))
            {
                var moduleTrees = Directory.EnumerateFiles(sptModulesDir, "*.cs", SearchOption.AllDirectories)
                    .Where(static p =>
                        !p.Contains(@"\bin\", StringComparison.OrdinalIgnoreCase) &&
                        !p.Contains(@"\obj\", StringComparison.OrdinalIgnoreCase))
                    .OrderBy(static p => p, StringComparer.OrdinalIgnoreCase)
                    .Select(path => CSharpSyntaxTree.ParseText(File.ReadAllText(path), parseOptions, path: path))
                    .ToArray();

                var modulesCompilation = CSharpCompilation.Create(
                    assemblyName: "SPTushonka.Modules.Wave11Check",
                    syntaxTrees: moduleTrees,
                    references: references,
                    options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true));

                var moduleWave11Diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
                    modulesCompilation,
                    [
                        new ManagedJsonOnIl2CppAnalyzer(),
                        new Il2CppThreadScopeAnalyzer(),
                    ],
                    reportSuppressedDiagnostics: false);

                foreach (var d in moduleWave11Diagnostics)
                {
                    _output.WriteLine($"Tier-1 spt-modules-50 Wave 11 diagnostic: {d.Id} @ {d.Location}: {d.GetMessage(CultureInfo.InvariantCulture)}");
                }

                Assert.Empty(moduleWave11Diagnostics);
            }

            var fikaHeadlessPluginPath = Path.Combine(corpusDir, "spt50", "fika-headless-50", "repo", "Fika.Headless", "FikaHeadlessPlugin.cs");
            if (File.Exists(fikaHeadlessPluginPath))
            {
                var headlessSource = File.ReadAllText(fikaHeadlessPluginPath);
                Assert.Contains("JsonConvert.SerializeObject(raidSettings)", headlessSource, StringComparison.Ordinal);

                var headlessTree = CSharpSyntaxTree.ParseText(headlessSource, parseOptions, path: fikaHeadlessPluginPath);
                var headlessCompilation = CSharpCompilation.Create(
                    assemblyName: "Fika.Headless.Wave11Check",
                    syntaxTrees: [headlessTree],
                    references: references,
                    options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true));

                var headlessWave11Diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
                    headlessCompilation,
                    [
                        new ManagedJsonOnIl2CppAnalyzer(),
                        new Il2CppThreadScopeAnalyzer(),
                    ],
                    reportSuppressedDiagnostics: false);

                // FikaHeadlessPlugin.cs:480 binds to native IL2CPP Newtonsoft.Json.JsonConvert (from BepInEx/interop/Newtonsoft.Json.dll) -> 0 FPs!
                Assert.Empty(headlessWave11Diagnostics);
            }
        }
    }

    private static bool TryReadGitBlob(string repoRoot, string revSpec, out string content)
    {
        content = string.Empty;
        try
        {
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = "git",
                ArgumentList = { "-C", repoRoot, "show", revSpec },
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            });
            if (proc is null)
            {
                return false;
            }

            content = proc.StandardOutput.ReadToEnd();
            proc.WaitForExit();
            return proc.ExitCode == 0 && !string.IsNullOrWhiteSpace(content);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
        {
            return false;
        }
    }

    private static ImmutableArray<DiagnosticAnalyzer> CreateAllAnalyzersAndSuppressors() =>
    [
        new PluginLifecycleAnalyzer(),
        new BepInDependencyAnalyzer(),
        new HarmonyPatchSafetyAnalyzer(),
        new ClassInjectionAnalyzer(),
        new Il2CppTypeBoundaryAnalyzer(),
        new AddDisposableAnalyzer(),
        new Il2CppValueTypeMutationAnalyzer(),
        new NativeJsonModelAnalyzer(),
        new ManagedJsonOnIl2CppAnalyzer(),
        new Il2CppThreadScopeAnalyzer(),
        new Il2CppFieldReflectionAnalyzer(),
        new Il2CppTaskAwaitAnalyzer(),
        new Il2CppInterfaceRegistrationAnalyzer(),
        new Il2CppGenericCustomEnumAnalyzer(),
        new Il2CppOutBufferArrayAnalyzer(),
        new Il2CppConditionalWeakTableAnalyzer(),
        new Il2CppReflectionTypeArrayAnalyzer(),
        new Il2CppInterfaceEqualityAnalyzer(),
        new BepInExPluginBaseSuppressor(),
        new Il2CppUnusedMemberSuppressor(),
        new AnalyzerTestHarness.UpstreamBepInEx002StubAnalyzer(),
        new AnalyzerTestHarness.UpstreamIde0051StubAnalyzer(),
    ];

    private static List<MetadataReference> LoadRealSpt50MetadataReferences(string spt5Dir, string? interopOverrideDir)
    {
        var trusted = (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") as string) ?? string.Empty;
        var trustedEntries = trusted.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        var coreLibPath = trustedEntries.FirstOrDefault(static p =>
            Path.GetFileName(p).Equals("System.Private.CoreLib.dll", StringComparison.OrdinalIgnoreCase) &&
            File.Exists(p));
        var coreLibDir = coreLibPath is not null ? Path.GetDirectoryName(coreLibPath) : null;

        var refs = new List<MetadataReference>();
        var seenFileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var path in trustedEntries)
        {
            if (!File.Exists(path))
            {
                continue;
            }

            if (coreLibDir is not null &&
                !string.Equals(Path.GetDirectoryName(path), coreLibDir, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var fileName = Path.GetFileName(path);
            if (seenFileNames.Add(fileName))
            {
                refs.Add(MetadataReference.CreateFromFile(path));
            }
        }

        var searchDirs = new List<string>
        {
            Path.Combine(spt5Dir, "BepInEx", "core"),
            Path.Combine(spt5Dir, "BepInEx", "plugins", "sptushonka"),
        };

        if (!string.IsNullOrWhiteSpace(interopOverrideDir))
        {
            searchDirs.Add(interopOverrideDir!);
        }

        // Fall back to BepInEx/interop for Unity/Il2Cpp modules not included in EscapeFromTushonka.GameLibs
        searchDirs.Add(Path.Combine(spt5Dir, "BepInEx", "interop"));

        foreach (var subDir in searchDirs)
        {
            if (!Directory.Exists(subDir))
            {
                continue;
            }

            foreach (var dll in Directory.EnumerateFiles(subDir, "*.dll", SearchOption.TopDirectoryOnly))
            {
                var fileName = Path.GetFileName(dll);
                if (fileName.Equals("dobby.dll", StringComparison.OrdinalIgnoreCase) ||
                    !seenFileNames.Add(fileName))
                {
                    continue;
                }

                refs.Add(MetadataReference.CreateFromFile(dll));
            }
        }

        return refs;
    }

    private static bool IsLocalCorpusOptedIn() =>
        string.Equals(Environment.GetEnvironmentVariable("SPT_DOCTOR_RUN_LOCAL_CORPUS"), "1", StringComparison.Ordinal) &&
        !string.Equals(Environment.GetEnvironmentVariable("SPT_DOCTOR_SKIP_LOCAL_CORPUS"), "1", StringComparison.Ordinal);

    private static string? ResolveOptionalSpt5Dir()
    {
        if (!IsLocalCorpusOptedIn())
        {
            return null;
        }

        foreach (var envKey in new[] { "SPT_DIR", "SPT5_DIR" })
        {
            var envDir = Environment.GetEnvironmentVariable(envKey);
            if (!string.IsNullOrWhiteSpace(envDir) &&
                File.Exists(Path.Combine(envDir, "BepInEx", "interop", "Assembly-CSharp.dll")))
            {
                return envDir;
            }
        }

        const string defaultLocal = @"D:\SPT5.0";
        return File.Exists(Path.Combine(defaultLocal, "BepInEx", "interop", "Assembly-CSharp.dll"))
            ? defaultLocal
            : null;
    }

    private static string? ResolveOptionalGameLibsRefDir()
    {
        if (!IsLocalCorpusOptedIn())
        {
            return null;
        }

        var envDir = Environment.GetEnvironmentVariable("GAMELIBS_REF_DIR");
        if (!string.IsNullOrWhiteSpace(envDir) &&
            File.Exists(Path.Combine(envDir, "Assembly-CSharp.dll")))
        {
            return envDir;
        }

        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var packageRoot = Path.Combine(userProfile, ".nuget", "packages", "escapefromtushonka.gamelibs");
        if (!Directory.Exists(packageRoot))
        {
            return null;
        }

        return Directory.EnumerateDirectories(packageRoot)
            .OrderByDescending(static d => ParseNuGetVersionSortKey(Path.GetFileName(d)))
            .ThenByDescending(static d => d, StringComparer.OrdinalIgnoreCase)
            .Select(static d => Path.Combine(d, "ref", "net10.0"))
            .FirstOrDefault(static refDir => File.Exists(Path.Combine(refDir, "Assembly-CSharp.dll")));
    }

    private static (int Major, int Minor, int Patch, int Rev, int IsStable, int PreBuild, int PreRev) ParseNuGetVersionSortKey(string folderName)
    {
        var dashIdx = folderName.IndexOf('-');
        var corePart = dashIdx >= 0 ? folderName[..dashIdx] : folderName;
        var prePart = dashIdx >= 0 ? folderName[(dashIdx + 1)..] : string.Empty;
        var coreSegs = corePart.Split('.');
        var preSegs = prePart.Split('.');

        static int ParseSeg(string[] segs, int idx) =>
            idx < segs.Length && int.TryParse(segs[idx], NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : 0;

        return (
            ParseSeg(coreSegs, 0),
            ParseSeg(coreSegs, 1),
            ParseSeg(coreSegs, 2),
            ParseSeg(coreSegs, 3),
            dashIdx < 0 ? 1 : 0,
            ParseSeg(preSegs, 0),
            ParseSeg(preSegs, 1));
    }

    private static string? ResolveOptionalFikaSourceDir()
    {
        if (!IsLocalCorpusOptedIn())
        {
            return null;
        }

        var envDir = Environment.GetEnvironmentVariable("FIKA_SOURCE_DIR");
        if (!string.IsNullOrWhiteSpace(envDir) && Directory.Exists(envDir))
        {
            return envDir;
        }

        const string defaultLocal = @"C:\dev\oss\fika\Fika-Plugin\Fika.Core";
        return Directory.Exists(defaultLocal) ? defaultLocal : null;
    }

    private static string? ResolveOptionalCorpusDir()
    {
        if (!IsLocalCorpusOptedIn())
        {
            return null;
        }

        var envDir = Environment.GetEnvironmentVariable("SPT_CORPUS_DIR");
        if (!string.IsNullOrWhiteSpace(envDir) && Directory.Exists(envDir))
        {
            return envDir;
        }

        const string defaultLocal = @"C:\dev\spt-corpus";
        return Directory.Exists(defaultLocal) ? defaultLocal : null;
    }
}
