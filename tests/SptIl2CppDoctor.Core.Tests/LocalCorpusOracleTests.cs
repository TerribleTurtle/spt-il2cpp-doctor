using System.Diagnostics;
using System.Text.Json;
using SptIl2CppDoctor.Core.Analysis;
using SptIl2CppDoctor.Core.Formatting;
using SptIl2CppDoctor.Core.Metadata;
using SptIl2CppDoctor.Core.Models;
using SptIl2CppDoctor.Core.Tests.TestHelpers;
using Xunit;
using Xunit.Abstractions;

namespace SptIl2CppDoctor.Core.Tests;

public sealed class LocalCorpusOracleTests
{
    private readonly ITestOutputHelper _output;

    public LocalCorpusOracleTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public void CiFallback_NuGetReferenceStubsWithoutDbOrGameAssembly_ProducesZeroFalsePositives()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_refstub_ci_{Guid.NewGuid():N}");
        try
        {
            var refDir = Path.Combine(tempRoot, "gamelibs_ref");
            var modDir = Path.Combine(tempRoot, "mod");
            Directory.CreateDirectory(refDir);
            Directory.CreateDirectory(modDir);

            const string interopRefSource = """
                using System;
                namespace Il2CppInterop.Runtime.InteropTypes
                {
                    public class Il2CppObjectBase
                    {
                        public Il2CppObjectBase(IntPtr ptr) { }
                    }
                }
                namespace EFT
                {
                    public class Player : Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase
                    {
                        public Player(IntPtr ptr) : base(ptr) { }
                        public void ApplyShot(float dmg) { }
                    }
                }
                """;

            const string harmonyStubSource = """
                using System;
                namespace HarmonyLib
                {
                    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = true)]
                    public sealed class HarmonyPatch : Attribute
                    {
                        public HarmonyPatch(Type declaringType, string methodName) { }
                    }

                    [AttributeUsage(AttributeTargets.Method)]
                    public sealed class HarmonyPrefix : Attribute { }

                    [AttributeUsage(AttributeTargets.Method)]
                    public sealed class HarmonyTranspiler : Attribute { }
                }
                """;

            var refBytes = SyntheticAssemblyCompiler.CompileToBytes("Assembly-CSharp", interopRefSource, emitReferenceAssemblyOnly: true);
            File.WriteAllBytes(Path.Combine(refDir, "Assembly-CSharp.dll"), refBytes);

            var harmonyBytes = SyntheticAssemblyCompiler.CompileToBytes("0Harmony", harmonyStubSource);
            File.WriteAllBytes(Path.Combine(modDir, "0Harmony.dll"), harmonyBytes);

            const string modSource = """
                using EFT;
                using HarmonyLib;

                namespace CiSampleMod;

                [HarmonyPatch(typeof(Player), nameof(Player.ApplyShot))]
                public static class CleanHarmonyPatch
                {
                    [HarmonyPrefix]
                    public static bool Prefix(Player __instance, float dmg) => dmg > 0f;
                }

                [HarmonyPatch(typeof(Player), nameof(Player.ApplyShot))]
                public static class BadHarmonyTranspilerPatch
                {
                    [HarmonyTranspiler]
                    public static void Transpiler() { }
                }
                """;

            var modPath = SyntheticAssemblyCompiler.WriteAssembly(modDir, "CiSampleMod", modSource, [refBytes, harmonyBytes]);

            var report = PatchSafetyAnalyzer.Analyze([modPath], refDir);

            Assert.True(report.Capabilities.InteropAssembliesLoaded);
            Assert.True(report.Capabilities.ReferenceStubsOnly);
            Assert.False(report.Capabilities.MethodAddressDbLoaded);
            Assert.False(report.Capabilities.PdataLoaded);

            // Clean Harmony patch on reference-only stub produces 0 false SPTIL007 or signature hits
            Assert.DoesNotContain(report.Diagnostics, d => d.SourceType == "CiSampleMod.CleanHarmonyPatch");

            // Bad [HarmonyTranspiler] on IL2CPP target still caught accurately
            Assert.Contains(
                report.Diagnostics,
                d => d.SourceType == "CiSampleMod.BadHarmonyTranspilerPatch" &&
                     d.RuleId == RuleIds.Sptil004RemovedPatchKind &&
                     d.Certainty == DiagnosticCertainty.ConfirmedTrap);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public void LocalSpt50Corpus_MetadataBenchmarks_AndTier1ZeroFalsePositives()
    {
        var spt5Dir = ResolveOptionalSpt5Dir();
        if (spt5Dir is null)
        {
            return; // Passes cleanly in CI environments without local SPT 5.0 install
        }

        var acsPath = Path.Combine(spt5Dir, "BepInEx", "interop", "Assembly-CSharp.dll");
        var dbPath = Path.Combine(spt5Dir, "BepInEx", "interop", "MethodAddressToToken.db");
        var gameAsmPath = Path.Combine(spt5Dir, "GameAssembly.dll");
        var tier1Dir = Path.Combine(spt5Dir, "BepInEx", "plugins", "sptushonka");

        Assert.True(File.Exists(acsPath), $"Expected {acsPath}");
        Assert.True(File.Exists(dbPath), $"Expected {dbPath}");
        Assert.True(File.Exists(gameAsmPath), $"Expected {gameAsmPath}");
        Assert.True(Directory.Exists(tier1Dir), $"Expected {tier1Dir}");

        // 1. Cold Assembly-CSharp.dll indexing benchmark (< 2000 ms soft ceiling) + exact empirical counts
        var sw = Stopwatch.StartNew();
        using (var acs = InteropAssemblyIndex.Load(acsPath))
        {
            sw.Stop();
            _output.WriteLine($"Assembly-CSharp.dll cold index: {sw.Elapsed.TotalMilliseconds:F2} ms");
            Assert.True(sw.Elapsed.TotalMilliseconds < 2000.0, $"Cold index regressed to {sw.Elapsed.TotalMilliseconds:F2} ms (>= 2000 ms gate).");
            Assert.Equal(18_556, acs.TypeDefinitionCount);
            Assert.Equal(9_909, acs.TopLevelTypeCount);
            Assert.Equal(307_355, acs.MethodDefinitionCount);
            Assert.Equal(18_288, acs.InlinedIntoCount);
            Assert.InRange(acs.NegativeOverloadPriorityCount, 185, 186);
            Assert.Equal(186, acs.SyntheticOverloadPriorityCount);
            Assert.Equal(102_482, acs.CallerCountAttributeCount);
            Assert.Equal(5_015, acs.ObfuscatedNameCount);
        }

        // 2. MethodAddressToToken.db & GameAssembly.dll .pdata benchmarks
        var db = MethodAddressDb.Load(dbPath);
        Assert.Equal(185, db.AssemblyCount);
        Assert.Equal(201_956, db.MethodCount);
        Assert.Equal(148_447, db.UniqueRvaCount);
        Assert.Equal(7_019, db.SharedRvaCount);

        var pdata = PdataIndex.Load(gameAsmPath);
        Assert.True(pdata.IsAvailable);
        Assert.Equal(354_811, pdata.EntryCount);
        Assert.Equal(117_515, pdata.ChainedEntryCount);

        // 3. Tier-1 Zero-FP Gate across all 6 shipped SPTushonka.*.dll 5.0 modules
        var tier1Dlls = Directory.EnumerateFiles(tier1Dir, "*.dll", SearchOption.TopDirectoryOnly)
            .OrderBy(static p => p, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        Assert.Equal(6, tier1Dlls.Length);

        var patchReport = PatchSafetyAnalyzer.Analyze(tier1Dlls, spt5Dir);
        foreach (var d in patchReport.Diagnostics)
        {
            _output.WriteLine($"Tier1 check-patches: [{d.Severity}][{d.Certainty}] {d.RuleId} {d.SourceType} -> {d.TargetType}.{d.TargetMember}: {d.Message}");
        }

        Assert.Equal(0, patchReport.ErrorCount);
        Assert.Equal(0, patchReport.WarningCount);
        Assert.NotNull(patchReport.PatchResolution);
        _output.WriteLine($"Tier1 resolution: {patchReport.PatchResolution.ResolvedPatches}/{patchReport.PatchResolution.TotalPatches} ({patchReport.PatchResolution.ResolutionRate:P2})");
        Assert.Equal(patchReport.PatchResolution.TotalPatches, patchReport.PatchResolution.ResolvedPatches);

        var diffReport = BinaryApiDiffer.Analyze(tier1Dlls, spt5Dir);
        foreach (var d in diffReport.Diagnostics)
        {
            _output.WriteLine($"Tier1 diff-api: [{d.Severity}][{d.Certainty}] {d.RuleId} {d.AssemblyName} -> {d.TargetType}.{d.TargetMember}: {d.Message}");
        }

        Assert.Equal(0, diffReport.TotalDiagnostics);
    }

    [Fact]
    public void LocalTier3FikaAndSpt41Corpus_MatchesGroundTruthOracle()
    {
        var spt5Dir = ResolveOptionalSpt5Dir();
        if (spt5Dir is null)
        {
            return;
        }

        const string fikaDllPath = @"C:\dev\oss\fika\Fika-Plugin\Build\BepInEx\plugins\Fika.Core.dll";
        if (File.Exists(fikaDllPath))
        {
            var fikaPatchReport = PatchSafetyAnalyzer.Analyze([fikaDllPath], spt5Dir);
            foreach (var d in fikaPatchReport.Diagnostics.Where(static x => x.Severity != DiagnosticSeverity.Info))
            {
                _output.WriteLine($"Fika finding: [{d.Severity}][{d.Certainty}] {d.RuleId} {d.SourceType} -> {d.TargetType}.{d.TargetMember}");
            }

            Assert.NotNull(fikaPatchReport.PatchResolution);
            _output.WriteLine($"Fika resolution: {fikaPatchReport.PatchResolution.ResolvedPatches}/{fikaPatchReport.PatchResolution.TotalPatches} ({fikaPatchReport.PatchResolution.ResolutionRate:P2})");
            Assert.True(fikaPatchReport.PatchResolution.ResolutionRate >= 0.99);
            Assert.Equal(0, fikaPatchReport.ErrorCount);
            // 8 SPTIL008 + 3 SPTIL009 = 11 (2 covered 1-caller SPTIL008s — MineDirectional.OnTriggerEnter and
            // CutscenesServerController.PlayerViewCutsceneComplete — are suppressed because Fika.Core patches 100% of their callers).
            Assert.Equal(11, fikaPatchReport.WarningCount);
            Assert.DoesNotContain(fikaPatchReport.Diagnostics, static d => d.RuleId == RuleIds.Sptil008InlinedTarget && d.TargetMember == "OnTriggerEnter");
            Assert.DoesNotContain(fikaPatchReport.Diagnostics, static d => d.RuleId == RuleIds.Sptil008InlinedTarget && d.TargetMember == "PlayerViewCutsceneComplete");

            var removePassengerDiag = Assert.Single(
                fikaPatchReport.Diagnostics,
                static d => d.RuleId == RuleIds.Sptil008InlinedTarget &&
                            d.TargetType == "EFT.Vehicle.BTRSide" &&
                            d.TargetMember == "RemovePassenger");
            Assert.Contains("(RVA 0x", removePassengerDiag.Message, StringComparison.Ordinal);
            Assert.NotNull(removePassengerDiag.RecommendedFix);
            Assert.Contains("Do not patch global engine/BCL method 'UnityEngine.Transform.set_parent(Transform)'", removePassengerDiag.RecommendedFix, StringComparison.Ordinal);

            var grenadeDestroyDiag = Assert.Single(
                fikaPatchReport.Diagnostics,
                static d => d.RuleId == RuleIds.Sptil008InlinedTarget &&
                            d.TargetType == "EFT.GameWorld" &&
                            d.TargetMember == "GrenadeDestroyEvent");
            Assert.Contains("(RVA 0x", grenadeDestroyDiag.Message, StringComparison.Ordinal);
            Assert.Equal("Patch 'EFT.GameWorld.UnregisterGrenade(Throwable)' instead unless reached via delegate/reflection.", grenadeDestroyDiag.RecommendedFix);

            var tier1Dir = Path.Combine(spt5Dir, "BepInEx", "plugins", "sptushonka");
            if (Directory.Exists(tier1Dir))
            {
                var tier1Dlls = Directory.EnumerateFiles(tier1Dir, "*.dll", SearchOption.TopDirectoryOnly)
                    .OrderBy(static p => p, StringComparer.OrdinalIgnoreCase)
                    .ToArray();
                var tier1PatchReport = PatchSafetyAnalyzer.Analyze(tier1Dlls, spt5Dir);
                Assert.NotNull(tier1PatchReport.PatchResolution);
                var combinedResolved = tier1PatchReport.PatchResolution.ResolvedPatches + fikaPatchReport.PatchResolution.ResolvedPatches;
                var combinedTotal = tier1PatchReport.PatchResolution.TotalPatches + fikaPatchReport.PatchResolution.TotalPatches;
                var combinedRate = (double)combinedResolved / combinedTotal;
                _output.WriteLine($"Combined Tier 1 + Fika resolution: {combinedResolved}/{combinedTotal} ({combinedRate:P2})");
                Assert.True(combinedResolved >= 205, $"Expected >= 205/206 combined resolved patches, got {combinedResolved}/{combinedTotal}.");
                Assert.True(combinedRate >= 0.995, $"Expected >= 99.5% combined resolution rate, got {combinedRate:P2}.");
            }

            var fikaDiffReport = BinaryApiDiffer.Analyze([fikaDllPath], spt5Dir);
            foreach (var d in fikaDiffReport.Diagnostics)
            {
                _output.WriteLine($"Fika diff-api: [{d.Severity}][{d.Certainty}] {d.RuleId} {d.TargetType}.{d.TargetMember}: {d.Message}");
            }
            Assert.Equal(0, fikaDiffReport.TotalDiagnostics);
        }

        const string spt4ModulesDir = @"D:\SPT\BepInEx\plugins\spt";
        if (Directory.Exists(spt4ModulesDir))
        {
            var spt4Dlls = Directory.EnumerateFiles(spt4ModulesDir, "*.dll", SearchOption.TopDirectoryOnly)
                .OrderBy(static p => p, StringComparer.OrdinalIgnoreCase)
                .ToArray();

            var spt4Diff = BinaryApiDiffer.Analyze(spt4Dlls, spt5Dir);
            _output.WriteLine(
                $"SPT 4.1 -> 5.0 diff: total={spt4Diff.TotalDiagnostics}, " +
                $"moved={spt4Diff.Diagnostics.Count(static d => d.RuleId == RuleIds.MovedAssembly)}, " +
                $"missingType={spt4Diff.Diagnostics.Count(static d => d.RuleId == RuleIds.MissingType)}, " +
                $"missingMember={spt4Diff.Diagnostics.Count(static d => d.RuleId == RuleIds.MissingMember)}, " +
                $"legacy={spt4Diff.Diagnostics.Count(static d => d.RuleId == RuleIds.LegacyFramework)}");

            Assert.Contains(spt4Diff.Diagnostics, static d => d.RuleId == RuleIds.MovedAssembly);
            Assert.Contains(spt4Diff.Diagnostics, static d => d.RuleId == RuleIds.MissingType);
            Assert.Contains(spt4Diff.Diagnostics, static d => d.RuleId == RuleIds.MissingMember);
            Assert.Contains(spt4Diff.Diagnostics, static d => d.RuleId == RuleIds.LegacyFramework);
            Assert.All(spt4Diff.Diagnostics, static d => Assert.Equal(DiagnosticCertainty.ApiDiffHandoff, d.Certainty));
        }
    }

    [Fact]
    public void LocalWave3Corpus_ProjectHealthZeroFps_SymbolAnchoringGroundTruth_AndUnifiedScan()
    {
        var spt5Dir = ResolveOptionalSpt5Dir();
        if (spt5Dir is null)
        {
            return;
        }

        // 1. Real 5.0 manifest zero-FP gate on Fika-Plugin (.slnx + Build.props + nuget.config + Fika.Core.csproj)
        const string fikaSlnxPath = @"C:\dev\oss\fika\Fika-Plugin\Fika-Plugin.slnx";
        if (File.Exists(fikaSlnxPath))
        {
            var projReport = ProjectHealthAnalyzer.Analyze(fikaSlnxPath, spt5Dir);
            foreach (var d in projReport.Diagnostics)
            {
                _output.WriteLine($"Fika check-project: [{d.Severity}][{d.Certainty}] {d.RuleId}: {d.Message}");
            }
            var fikaNuGetConfig = File.ReadAllText(Path.Combine(Path.GetDirectoryName(fikaSlnxPath)!, "nuget.config"));
            var fikaExpectsAnalyzersMappingWarning = !fikaNuGetConfig.Contains("SPTushonka.*", StringComparison.OrdinalIgnoreCase);
            if (fikaExpectsAnalyzersMappingWarning)
            {
                var nugetWarn = Assert.Single(projReport.Diagnostics);
                Assert.Equal(RuleIds.NuGetSourceMapping, nugetWarn.RuleId);
                Assert.Contains("SPTushonka.Analyzers.IL2CPP", nugetWarn.Message, StringComparison.Ordinal);
            }
            else
            {
                Assert.Empty(projReport.Diagnostics);
            }

            // Unified scan on Fika-Plugin.slnx chains check-project + check-patches (11 SPTIL008/009 warnings after covered-caller subtraction, 0 errors) + diff-api (0 FPs) + Engine B Roslyn (1 SPTIL010 + 1 SPTIL012 on virtual FikaPlayer.Proceed<T>, plus real SPTIL023/SPTIL029 warnings, 0 false errors, 0 duplicate SPTIL008/009 warnings)
            var fikaScan = UnifiedEngineScanner.Scan(fikaSlnxPath, spt5Dir);
            foreach (var d in fikaScan.Diagnostics.Where(static x => x.Severity != DiagnosticSeverity.Info))
            {
                _output.WriteLine($"Fika unified scan: [{d.Severity}][{d.Certainty}] {d.RuleId} {d.SourceType}.{d.SourceMember}: {d.Message}");
            }

            Assert.Equal(2, fikaScan.ErrorCount);
            Assert.Equal(1, fikaScan.Diagnostics.Count(static d => d.RuleId == RuleIds.Sptil010MissingIntPtrConstructor));
            Assert.Equal(1, fikaScan.Diagnostics.Count(static d => d.RuleId == RuleIds.Sptil012UnsupportedIl2CppExportSignature));
            Assert.DoesNotContain(
                fikaScan.Diagnostics,
                static d => d.Severity == DiagnosticSeverity.Error &&
                            d.RuleId is not (RuleIds.Sptil010MissingIntPtrConstructor or RuleIds.Sptil012UnsupportedIl2CppExportSignature));
            var patchWarnings = fikaScan.Diagnostics.Count(static d =>
                d.RuleId is RuleIds.Sptil008InlinedTarget or RuleIds.Sptil009GenericSharedBody);
            Assert.Equal(11, patchWarnings);
            Assert.True(fikaScan.WarningCount >= (fikaExpectsAnalyzersMappingWarning ? 12 : 11));
        }

        // 2. Unified scan across all 6 shipped SPT 5.0 Tier-1 modules -> 0 errors and 0 warnings
        var tier1Dir = Path.Combine(spt5Dir, "BepInEx", "plugins", "sptushonka");
        if (Directory.Exists(tier1Dir))
        {
            var tier1Scan = UnifiedEngineScanner.Scan(tier1Dir, spt5Dir);
            Assert.Equal(0, tier1Scan.ErrorCount);
            Assert.Equal(0, tier1Scan.WarningCount);
        }

        // 3. Real 4.1 -> 5.0 map-symbols ground-truth regression + >= 70% top-1 precision across 25 methods + *_PDM_N bands
        var spt4Dir = ResolveOptionalSpt4Dir();
        if (spt4Dir is null)
        {
            return;
        }

        var smethod8Report = SymbolAnchorMapper.Map("EFT.LocalGame.smethod_8", spt4Dir, spt5Dir);
        var smethod8 = Assert.Single(smethod8Report.Entries);
        Assert.Equal(SymbolConfidenceBand.High, smethod8.Confidence);
        Assert.NotNull(smethod8.BestMatch);
        Assert.Equal("ModifyBossWaveSettings", smethod8.BestMatch.TargetMethod);

        (string Query41, string Expected50)[] groundTruth25 =
        [
            ("EFT.LocalGame.smethod_8", "ModifyBossWaveSettings"),
            ("EFT.LocalGame.vmethod_0", "CreateSpawnLogger"),
            ("EFT.LocalGame.vmethod_1", "LocalBotsControllerInitialization"),
            ("EFT.LocalGame.vmethod_5", "SessionRun"),
            ("EFT.LocalGame.vmethod_2", "InitSessionUI"),
            ("CommandLineReader.smethod_1", "GetStruct"),
            ("CommandLineReader.smethod_2", "GetClass"),
            ("CommandLineReader.smethod_3", "GetClass"),
            ("NavGraphWayCalc.method_0", "OnFinish"),
            ("NavGraphWayCalc.method_1", "Step"),
            ("NavGraphWayCalc.method_2", "CheckPoint"),
            ("EFT.Ballistics.Shot.method_1", "Init"),
            ("EFT.BotSpawner.method_10", "ActivateBotFromPool"),
            ("EFT.ClientBackend`1.vmethod_0", "CreateSession"),
            ("EFT.GamePlayerOwner.vmethod_0", "Run"),
            ("EFT.GamePlayerOwner.vmethod_1", "Stop"),
            ("EFT.HideoutPlayerOwner.vmethod_1", "Stop"),
            ("EFT.InteractionContextHelper.smethod_10", "PickupAction"),
            ("EFT.Interactive.SniperImitator.method_1", "ShotCoroutine"),
            ("EFT.MovementContext.method_10", "UpdateCachedDirections"),
            ("EFT.ProfileUpdatesHandler.method_2", "ApplyQuestStatusData"),
            ("EFT.UI.ContextInteractions`1.method_2", "AddDynamicInteraction"),
            ("EFT.UI.ItemUiContext.method_1", "ShowMessageWindow"),
            ("EFT.UI.ItemWideView.method_3", "SetDescription"),
            ("EFT.UI.UIAnimatedToggleSpawner.vmethod_0", "SetHeaderText"),
        ];

        var sw = Stopwatch.StartNew();
        var correct = 0;
        foreach (var (query, expected) in groundTruth25)
        {
            var mapped = SymbolAnchorMapper.Map(query, spt4Dir, spt5Dir);
            var entry = Assert.Single(mapped.Entries);
            var actual = entry.BestMatch?.TargetMethod;
            if (actual == expected)
            {
                correct++;
            }
            else
            {
                _output.WriteLine($"Ground-truth miss: {query} -> expected '{expected}', got '{actual}' ({entry.Confidence})");
            }
        }
        sw.Stop();

        var precision = (double)correct / groundTruth25.Length;
        _output.WriteLine($"Real 4.1 -> 5.0 top-1 precision: {correct}/{groundTruth25.Length} ({precision:P1}) in {sw.Elapsed.TotalMilliseconds:F1} ms");
        Assert.True(precision >= 0.70, $"Top-1 precision {precision:P1} dropped below 70% Re-plan gate.");

        // Real *_PDM_N bands: unique signature -> High; 3 identical () -> void PDM methods on EFT.AFKMonitor -> Ambiguous (BestMatch == null)
        var embeddedPdm = Assert.Single(SymbolAnchorMapper.Map("EmbeddedProfiler.CG_CreateNewProfilerLogFile", spt4Dir, spt5Dir).Entries);
        Assert.Equal(SymbolConfidenceBand.High, embeddedPdm.Confidence);
        Assert.Equal("Method_Private_String_PDM_0", embeddedPdm.BestMatch?.TargetMethod);

        var afkAmbiguous = Assert.Single(SymbolAnchorMapper.Map("EFT.AFKMonitor.CG_TryQuitApplication", spt4Dir, spt5Dir).Entries);
        Assert.Equal(SymbolConfidenceBand.Ambiguous, afkAmbiguous.Confidence);
        Assert.Null(afkAmbiguous.BestMatch);
        Assert.Equal(3, afkAmbiguous.Candidates.Count);
    }

    [Fact]
    public void LocalSpt50Corpus_InspectGroundTruth_MongoId_InRaid_ForwardsTo_StartCoroutine_AndObfuscatedType()
    {
        var spt5Dir = ResolveOptionalSpt5Dir();
        if (spt5Dir is null)
        {
            return;
        }

        using var universe = InteropUniverse.Open(spt5Dir);

        // 1. EFT.MongoID non-blittable Il2CppSystem.ValueType box wrapper
        var mongo = InteropInspector.Inspect("EFT.MongoID", universe);
        Assert.True(mongo.Found);
        Assert.Equal(InspectTargetKind.Type, mongo.TargetKind);
        Assert.NotNull(mongo.Type);
        Assert.Equal(AssemblyOriginTier.Interop, mongo.Type.OriginTier);
        Assert.True(mongo.Type.IsIl2CppObjectBase);
        Assert.True(mongo.Type.IsNonBlittableValueTypeBox);
        Assert.False(mongo.Type.IsBlittableClrValueType);
        Assert.True(mongo.Type.HasCloneMethod);
        Assert.Contains("Il2CppSystem.ValueType", mongo.Type.BaseChain);

        // 2. EFT.AbstractGame.get_InRaid (and property EFT.AbstractGame.InRaid) AOT-inlined with 1-hop caller resolution
        var inRaid = InteropInspector.Inspect("EFT.AbstractGame.get_InRaid", universe);
        Assert.True(inRaid.Found);
        var inRaidMethod = Assert.Single(inRaid.Methods);
        Assert.Equal(PatchabilityVerdict.InlinedByCallers, inRaidMethod.Verdict);
        Assert.NotNull(inRaidMethod.InlinedInto);
        Assert.True(inRaidMethod.InlinedInto.Count > 0);
        Assert.NotEmpty(inRaidMethod.OneHopCallers);
        Assert.Contains(inRaidMethod.OneHopCallers, static c => c.Status is CallerResolutionStatus.Resolved or CallerResolutionStatus.AmbiguousOverload);

        var inRaidProp = InteropInspector.Inspect("EFT.AbstractGame.InRaid", universe);
        Assert.True(inRaidProp.Found);
        Assert.Contains(inRaidProp.Methods, static m => m.Name == "get_InRaid");

        // 3. ForwardsTo ground truth: EFT.Vehicle.BTRSide.RemovePassenger has 2 overloads (EFT.Player -> inlined ForwardsTo
        //    UnityEngine.Transform.set_parent(Transform); ObservedPlayerView -> Patchable), and EFT.GameWorld.GrenadeDestroyEvent -> EFT.GameWorld.UnregisterGrenade(Throwable)
        var removePassengerAll = InteropInspector.Inspect("EFT.Vehicle.BTRSide.RemovePassenger", universe).Methods;
        Assert.Equal(2, removePassengerAll.Count);
        Assert.Contains(removePassengerAll, static m => m.Verdict == PatchabilityVerdict.Patchable);

        var removePassengerPlayer = Assert.Single(InteropInspector.Inspect("EFT.Vehicle.BTRSide.RemovePassenger(Player)", universe).Methods);
        Assert.Equal(PatchabilityVerdict.InlinedByCallers, removePassengerPlayer.Verdict);
        var btrForward = Assert.Single(removePassengerPlayer.OneHopCallers, static c => c.Relation == CallerRelationKind.ForwardsTo);
        Assert.True(btrForward.IsGlobalEngineOrBcl);
        Assert.Equal(CallerResolutionStatus.Resolved, btrForward.Status);

        var grenadeDestroy = Assert.Single(InteropInspector.Inspect("EFT.GameWorld.GrenadeDestroyEvent", universe).Methods);
        Assert.Equal(PatchabilityVerdict.InlinedByCallers, grenadeDestroy.Verdict);
        var grenadeForward = Assert.Single(grenadeDestroy.OneHopCallers, static c => c.Relation == CallerRelationKind.ForwardsTo);
        Assert.False(grenadeForward.IsGlobalEngineOrBcl);
        Assert.Equal(CallerResolutionStatus.Resolved, grenadeForward.Status);
        Assert.Equal("UnregisterGrenade", Assert.Single(grenadeForward.Candidates).MethodName);

        // 4. UnityEngine.MonoBehaviour.StartCoroutine surfaces both native and [OverloadResolutionPriority(-1)] overloads
        var startCoroutines = InteropInspector.Inspect("UnityEngine.MonoBehaviour.StartCoroutine", universe).Methods;
        Assert.Contains(startCoroutines, static m => m.HasNegativeOverloadPriority && m.Verdict == PatchabilityVerdict.UnpatchableSyntheticOverload);
        Assert.Contains(startCoroutines, static m => !m.HasNegativeOverloadPriority && m.BackingKind == Il2CppBackingKind.NativeMethod);

        // 4b. CompositeDisposable.AddDisposable(System.Action) (+1 on SPT 5.0.1 / -1 on SPT 5.0.0) is UnpatchableSyntheticOverload
        var addDisposables = InteropInspector.Inspect("CompositeDisposable.AddDisposable", universe);
        var syntheticActionDisposable = Assert.Single(
            addDisposables.Methods,
            static m => m.Signature.Contains("(System.Action", StringComparison.Ordinal));
        Assert.Equal(PatchabilityVerdict.UnpatchableSyntheticOverload, syntheticActionDisposable.Verdict);
        Assert.NotNull(syntheticActionDisposable.OverloadResolutionPriority);
        Assert.NotEqual(0, syntheticActionDisposable.OverloadResolutionPriority.Value);
        using (var addDispText = new StringWriter())
        {
            SptIl2CppDoctor.Core.Formatting.ReportFormatter.Format(addDisposables, ReportFormat.Text, addDispText);
            Assert.Contains(
                $"[OverloadResolutionPriority({syntheticActionDisposable.OverloadResolutionPriority.Value})]",
                addDispText.ToString(),
                StringComparison.Ordinal);
        }

        // 5. Real type-level [ObfuscatedName] in Assembly-CSharp.dll
        var acs = universe.TryGetAssembly("Assembly-CSharp");
        Assert.NotNull(acs);
        string? sampleObfTypeName = null;
        foreach (var typeName in acs.AllTypeFullNames)
        {
            var t = acs.FindType(typeName);
            if (t?.ObfuscatedName is { Length: > 0 })
            {
                sampleObfTypeName = t.FullName;
                break;
            }
        }

        Assert.False(string.IsNullOrWhiteSpace(sampleObfTypeName), "Expected at least one type carrying [ObfuscatedName] in SPT 5.0 Assembly-CSharp.dll.");
        var obfInspect = InteropInspector.Inspect(sampleObfTypeName!, universe);
        Assert.True(obfInspect.Found);
        Assert.NotNull(obfInspect.Type);
        Assert.False(string.IsNullOrWhiteSpace(obfInspect.Type.ObfuscatedName));

        // 6. Sweep 200 real [InlinedInto] methods across Assembly-CSharp.dll to verify 1-hop PassSptInlineMarks.Describe resolution
        var checkedInlinedMethods = 0;
        var resolvedHops = 0;
        var unresolvedHops = new List<string>();

        foreach (var typeName in acs.AllTypeFullNames)
        {
            if (checkedInlinedMethods >= 200)
            {
                break;
            }

            var t = acs.FindType(typeName);
            if (t is null)
            {
                continue;
            }

            foreach (var m in t.AllMethods)
            {
                if (m.InlinedInto is not { Callers.Count: > 0 })
                {
                    continue;
                }

                var inspected = InteropInspector.Inspect($"[Assembly-CSharp]{t.FullName}.{m.Name}", universe);
                Assert.True(inspected.Found);
                foreach (var hop in inspected.Methods.SelectMany(static x => x.OneHopCallers))
                {
                    if (hop.Status == CallerResolutionStatus.Unresolved)
                    {
                        unresolvedHops.Add($"{t.FullName}.{m.Name} -> {hop.RawDescription} ({hop.Notes})");
                    }
                    else
                    {
                        resolvedHops++;
                    }
                }

                checkedInlinedMethods++;
                if (checkedInlinedMethods >= 200)
                {
                    break;
                }
            }
        }

        _output.WriteLine($"Live 1-hop caller sweep: checked={checkedInlinedMethods} methods, resolvedHops={resolvedHops}, unresolvedHops={unresolvedHops.Count}");
        foreach (var miss in unresolvedHops.Take(10))
        {
            _output.WriteLine($"  Unresolved hop: {miss}");
        }

        Assert.Equal(200, checkedInlinedMethods);
        Assert.Empty(unresolvedHops);
    }

    [Fact]
    public void LocalSpt501Corpus_ChainedPdataUnwinding_FindByRva_SchemaParity_AndTier1ZeroSptil031Fps()
    {
        var spt5Dir = ResolveOptionalSpt5Dir();
        if (spt5Dir is null)
        {
            return;
        }

        var repoRoot = RuleDocumentationAndSchemaParityTests.FindRepositoryRoot();
        var schemaPath = Path.Combine(repoRoot, "schemas", "find.v1.schema.json");
        Assert.True(File.Exists(schemaPath), $"Missing {schemaPath}.");
        using var schemaDoc = JsonDocument.Parse(File.ReadAllText(schemaPath));

        using var universe = InteropUniverse.Open(spt5Dir, loadNativeMaps: true);
        Assert.True(universe.PdataIndex.IsAvailable);
        Assert.Equal(354_811, universe.PdataIndex.EntryCount);
        Assert.Equal(117_515, universe.PdataIndex.ChainedEntryCount);

        (string QueryRva, string ExpectedPrimaryRva, long ExpectedOffset, string ExpectedDeclaringType, string ExpectedMethod, string ExpectedToken)[] cases =
        [
            ("0x1141969", "0x11417E0", 0x189L, "EFT.InventoryLogic.ItemManipulator", "MovePathCheck", "0x06025F5C"),
            ("0x1551A8C", "0x1551930", 0x15CL, "EFT.UI.ItemSpecificationPanel", "GetModLockedState", "0x0602BE25"),
            ("0x10EA325", "0x10EA280", 0xA5L, "EFT.InventoryLogic.Mod", "CanBeMoved", "0x0602547B"),
        ];

        foreach (var (queryRva, expectedPrimaryRva, expectedOffset, expectedDeclaringType, expectedMethod, expectedToken) in cases)
        {
            var report = InteropFinder.FindByRva(queryRva, universe);
            Assert.True(report.Found, $"Expected FindByRva({queryRva}) to resolve.");
            Assert.NotNull(report.RvaLookup);
            Assert.Equal(RvaMatchKind.PdataFunctionStart, report.RvaLookup.MatchKind);
            Assert.Equal(expectedPrimaryRva, report.RvaLookup.ResolvedRva);
            Assert.Equal(expectedOffset, report.RvaLookup.OffsetFromStart);
            Assert.Contains("chained", report.Notes, StringComparison.OrdinalIgnoreCase);

            var match = Assert.Single(report.RvaLookup.Methods);
            Assert.Equal(expectedDeclaringType, match.DeclaringType);
            Assert.Equal(expectedMethod, match.MethodName);
            Assert.Equal(expectedToken, match.MetadataToken);

            using var jsonWriter = new StringWriter();
            FindReportRenderer.RenderJson(report, jsonWriter);
            RuleDocumentationAndSchemaParityTests.AssertValidAgainstDraft202012Schema(
                schemaDoc.RootElement,
                schemaPath,
                jsonWriter.ToString());
        }

        // Verify 0 Tier-1 SPTIL031 FPs across all 6 shipped SPTushonka.*.dll modules
        var tier1Dir = Path.Combine(spt5Dir, "BepInEx", "plugins", "sptushonka");
        Assert.True(Directory.Exists(tier1Dir), $"Expected {tier1Dir}");
        var tier1Dlls = Directory.EnumerateFiles(tier1Dir, "*.dll", SearchOption.TopDirectoryOnly)
            .OrderBy(static p => p, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        Assert.Equal(6, tier1Dlls.Length);

        var trapDiags = CompiledIlTrapAnalyzer.Analyze(tier1Dlls, universe);
        var sptil031Hits = trapDiags.Where(static d => d.RuleId == RuleIds.Sptil031NullValueTypeSetter).ToArray();
        Assert.Empty(sptil031Hits);
    }

    private static bool IsLocalCorpusOptedIn() =>
        string.Equals(Environment.GetEnvironmentVariable("SPT_DOCTOR_RUN_LOCAL_CORPUS"), "1", StringComparison.Ordinal) &&
        !string.Equals(Environment.GetEnvironmentVariable("SPT_DOCTOR_SKIP_LOCAL_CORPUS"), "1", StringComparison.Ordinal);

    private static string? ResolveOptionalSpt4Dir()
    {
        if (!IsLocalCorpusOptedIn())
        {
            return null;
        }

        var envDir = Environment.GetEnvironmentVariable("SPT4_DIR");
        if (!string.IsNullOrWhiteSpace(envDir) &&
            File.Exists(Path.Combine(envDir, "EscapeFromTarkov_Data", "Managed", "Assembly-CSharp.dll")))
        {
            return envDir;
        }

        const string defaultLocal = @"D:\SPT";
        return File.Exists(Path.Combine(defaultLocal, "EscapeFromTarkov_Data", "Managed", "Assembly-CSharp.dll"))
            ? defaultLocal
            : null;
    }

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
}
