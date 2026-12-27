using System.Text.Json;
using SptIl2CppDoctor.Cli;
using SptIl2CppDoctor.Core.Analysis;
using SptIl2CppDoctor.Core.Models;
using SptIl2CppDoctor.Core.Tests.TestHelpers;
using Xunit;

namespace SptIl2CppDoctor.Core.Tests;

public sealed class BinaryApiDifferAndCliTests
{
    [Fact]
    public void BinaryApiDiffer_ClassifiesMovedAssembly_MissingType_MissingMember_AndLegacyFramework()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_diff_test_{Guid.NewGuid():N}");
        try
        {
            var spt4Dir = Path.Combine(tempRoot, "spt4");
            var spt5InteropDir = Path.Combine(tempRoot, "spt5", "BepInEx", "interop");
            var modDir = Path.Combine(tempRoot, "mod41");
            Directory.CreateDirectory(spt4Dir);
            Directory.CreateDirectory(spt5InteropDir);
            Directory.CreateDirectory(modDir);

            // SPT 4.1 reference world: EPlayerSide, OldRemovedClass, and Player.OldMethod + Player.HealthField all in Assembly-CSharp
            const string spt4AcsSource = """
                namespace EFT
                {
                    public enum EPlayerSide { Usec, Bear, Savage }

                    public class OldRemovedClass
                    {
                        public void DoLegacy() { }
                    }

                    public class Player
                    {
                        public float Health;
                        public float RemovedField41;
                        public void StillExists(int x) { }
                        public void RemovedMethod41(string s) { }
                    }
                }
                """;

            const string spt4BepInExSource = """
                namespace BepInEx
                {
                    public class BaseUnityPlugin { }
                }
                """;

            const string spt4CommonSource = """
                namespace SPT.Common.Utils
                {
                    public static class Json
                    {
                        public static string Serialize(object o) => "";
                    }
                }
                """;

            var spt4AcsBytes = SyntheticAssemblyCompiler.CompileToBytes("Assembly-CSharp", spt4AcsSource);
            var spt4BepBytes = SyntheticAssemblyCompiler.CompileToBytes("BepInEx", spt4BepInExSource);
            var spt4CommonBytes = SyntheticAssemblyCompiler.CompileToBytes("spt-common", spt4CommonSource);

            // Compile a 4.1 mod against 4.1 assemblies
            const string mod41Source = """
                using BepInEx;
                using EFT;
                using SPT.Common.Utils;

                namespace Legacy41Mod;

                public class LegacyPlugin : BaseUnityPlugin
                {
                    public void Run(Player p, EPlayerSide side, OldRemovedClass oldObj)
                    {
                        _ = side.ToString();
                        oldObj.DoLegacy();
                        p.StillExists(1);
                        _ = p.Health;
                        _ = p.RemovedField41;
                        p.RemovedMethod41(Json.Serialize(p));
                    }
                }
                """;

            var mod41Path = SyntheticAssemblyCompiler.WriteAssembly(
                modDir,
                "Legacy41Mod",
                mod41Source,
                [spt4AcsBytes, spt4BepBytes, spt4CommonBytes]);

            // SPT 5.0 interop world:
            // - EPlayerSide moved to PlayerEnums.dll
            // - OldRemovedClass deleted
            // - Player.Health converted from Mono field to IL2CPP property (valid in 5.0 -> 0 false positive!)
            // - Player.RemovedField41 & Player.RemovedMethod41 deleted
            SyntheticAssemblyCompiler.WriteAssembly(
                spt5InteropDir,
                "PlayerEnums",
                "namespace EFT { public enum EPlayerSide { Usec, Bear, Savage } }");

            SyntheticAssemblyCompiler.WriteAssembly(
                spt5InteropDir,
                "Assembly-CSharp",
                """
                namespace EFT
                {
                    public class Player
                    {
                        public float Health { get => 100f; set { } }
                        public void StillExists(int x) { }
                    }
                }
                """);

            var report = BinaryApiDiffer.Analyze([mod41Path], Path.Combine(tempRoot, "spt5"));

            // All diff-api findings carry ApiDiffHandoff certainty
            Assert.NotEmpty(report.Diagnostics);
            Assert.All(report.Diagnostics, d => Assert.Equal(DiagnosticCertainty.ApiDiffHandoff, d.Certainty));

            // 1. MOVED_ASSEMBLY for EFT.EPlayerSide -> PlayerEnums
            Assert.Contains(
                report.Diagnostics,
                d => d.RuleId == RuleIds.MovedAssembly &&
                     d.TargetType == "EFT.EPlayerSide" &&
                     d.TargetAssembly == "PlayerEnums");

            // 2. MISSING_TYPE for EFT.OldRemovedClass (and NO cascading MISSING_MEMBER for DoLegacy!)
            Assert.Contains(
                report.Diagnostics,
                d => d.RuleId == RuleIds.MissingType && d.TargetType == "EFT.OldRemovedClass");
            Assert.DoesNotContain(
                report.Diagnostics,
                d => d.RuleId == RuleIds.MissingMember && d.TargetType == "EFT.OldRemovedClass");

            // 3. MISSING_MEMBER for RemovedField41 and RemovedMethod41, while Health (field -> property) and StillExists produce 0 FPs!
            Assert.Contains(
                report.Diagnostics,
                d => d.RuleId == RuleIds.MissingMember && d.TargetType == "EFT.Player" && d.TargetMember == "RemovedField41");
            Assert.Contains(
                report.Diagnostics,
                d => d.RuleId == RuleIds.MissingMember && d.TargetType == "EFT.Player" && d.TargetMember == "RemovedMethod41");
            Assert.DoesNotContain(
                report.Diagnostics,
                d => d.TargetType == "EFT.Player" && d.TargetMember is "Health" or "StillExists");

            // 4. LEGACY_FRAMEWORK for BepInEx 5 / spt-common / BaseUnityPlugin / SPT.Common.Utils.Json
            Assert.Contains(
                report.Diagnostics,
                d => d.RuleId == RuleIds.LegacyFramework && d.Message.Contains("BepInEx", StringComparison.Ordinal));
            Assert.Contains(
                report.Diagnostics,
                d => d.RuleId == RuleIds.LegacyFramework && d.Message.Contains("spt-common", StringComparison.Ordinal));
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
    public void CliRunner_StreamsReadOnlyFormatsToStdout_AndReturnsDeterministicExitCodes()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_cli_test_{Guid.NewGuid():N}");
        try
        {
            var modDir = Path.Combine(tempRoot, "mods");
            Directory.CreateDirectory(modDir);

            var cleanModPath = SyntheticAssemblyCompiler.WriteAssembly(
                modDir,
                "CleanMod",
                "namespace CleanMod { public class Helper { public int Add(int a, int b) => a + b; } }");

            var beforeBytes = File.ReadAllBytes(cleanModPath);

            // 1. check-patches without --spt-dir in SARIF mode succeeds (exit 0) and mutates 0 files
            using var stdout1 = new StringWriter();
            using var stderr1 = new StringWriter();
            var exit1 = CliRunner.Run(
                ["check-patches", cleanModPath, "--format", "sarif", "--fail-on", "warn"],
                stdout1,
                stderr1,
                getEnvironmentVariable: static _ => null);

            Assert.Equal(0, exit1);
            Assert.Equal(string.Empty, stderr1.ToString());
            using var sarifDoc = JsonDocument.Parse(stdout1.ToString());
            Assert.Equal("2.1.0", sarifDoc.RootElement.GetProperty("version").GetString());
            Assert.Equal(beforeBytes, File.ReadAllBytes(cleanModPath));

            // 2. diff-api without required --spt-dir fails loudly with exit code 2 on stderr
            using var stdout2 = new StringWriter();
            using var stderr2 = new StringWriter();
            var exit2 = CliRunner.Run(
                ["diff-api", cleanModPath],
                stdout2,
                stderr2,
                getEnvironmentVariable: static _ => null);

            Assert.Equal(2, exit2);
            Assert.Equal(string.Empty, stdout2.ToString());
            Assert.Contains("--spt-dir", stderr2.ToString(), StringComparison.Ordinal);

            // 3. Nonexistent --spt5-dir alias fails loudly with exit code 2
            using var stdout3 = new StringWriter();
            using var stderr3 = new StringWriter();
            var exit3 = CliRunner.Run(
                ["check-patches", cleanModPath, "--spt5-dir", Path.Combine(tempRoot, "missing_dir")],
                stdout3,
                stderr3,
                getEnvironmentVariable: static _ => null);

            Assert.Equal(2, exit3);
            Assert.NotEmpty(stderr3.ToString());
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
    public void InlineMapSymbols_EnrichesNumberedMissesAcrossScanCheckPatchesAndDiffApi_PreservesSchemaAndWarmLatency()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_wave13_inline_{Guid.NewGuid():N}");
        try
        {
            var spt4Managed = Path.Combine(tempRoot, "spt4", "EscapeFromTarkov_Data", "Managed");
            var spt5Interop = Path.Combine(tempRoot, "spt5", "BepInEx", "interop");
            var modDir = Path.Combine(tempRoot, "mod41");
            Directory.CreateDirectory(spt4Managed);
            Directory.CreateDirectory(spt5Interop);
            Directory.CreateDirectory(modDir);

            const string spt4AcsSource = """
                namespace EFT
                {
                    public class WavesSettings { }
                    public class BossLocationSpawn { }

                    public class LocalGame
                    {
                        public float RemovedField41;
                        public void Spawn() { }
                        public static void ModifySettings(WavesSettings w) { }
                        public static BossLocationSpawn[] smethod_8(bool isPve, WavesSettings w, BossLocationSpawn[] bossWaves) => bossWaves;
                        public void CreateBotByProfile(int id) { }
                        public void RemovedNamedPatch(int x) { }
                        public void RemovedMethod41(string s) { }
                    }

                    public class TieHost
                    {
                        public void Begin() { }
                        public void method_2(int slot) { }
                        public void End() { }
                    }
                }
                """;

            const string spt5AcsSource = """
                using System;
                namespace Il2CppInterop.Runtime.InteropTypes
                {
                    public class Il2CppObjectBase { public Il2CppObjectBase(IntPtr p) { } }
                }
                namespace Il2CppInterop.Runtime.InteropTypes.Arrays
                {
                    public class Il2CppReferenceArray<T> : Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase
                    {
                        public Il2CppReferenceArray(IntPtr p) : base(p) { }
                    }
                }
                namespace EFT
                {
                    using Il2CppInterop.Runtime.InteropTypes;
                    using Il2CppInterop.Runtime.InteropTypes.Arrays;

                    public enum ELocalMode { Local, Pve }
                    public class WavesSettings : Il2CppObjectBase { public WavesSettings(IntPtr p) : base(p) { } }
                    public class BossLocationSpawn : Il2CppObjectBase { public BossLocationSpawn(IntPtr p) : base(p) { } }

                    public class LocalGame : Il2CppObjectBase
                    {
                        private static readonly IntPtr NativeMethodInfoPtr_Stub = new IntPtr(1);
                        public LocalGame(IntPtr p) : base(p) { }
                        public void Spawn() { _ = NativeMethodInfoPtr_Stub; }
                        public static void ModifySettings(WavesSettings w) { _ = NativeMethodInfoPtr_Stub; }
                        public static Il2CppReferenceArray<BossLocationSpawn> ModifyBossWaveSettings(ELocalMode mode, WavesSettings w, Il2CppReferenceArray<BossLocationSpawn> bossWaves) { _ = NativeMethodInfoPtr_Stub; return bossWaves; }
                        public void CreateBotByProfile(int id) { _ = NativeMethodInfoPtr_Stub; }
                    }

                    public class TieHost : Il2CppObjectBase
                    {
                        private static readonly IntPtr NativeMethodInfoPtr_Stub = new IntPtr(1);
                        public TieHost(IntPtr p) : base(p) { }
                        public void Begin() { _ = NativeMethodInfoPtr_Stub; }
                        public void ResolveAlpha(int slot) { _ = NativeMethodInfoPtr_Stub; }
                        public void ResolveBeta(int slot) { _ = NativeMethodInfoPtr_Stub; }
                        public void End() { _ = NativeMethodInfoPtr_Stub; }
                    }
                }
                """;

            const string harmonySource = """
                using System;
                namespace HarmonyLib
                {
                    [AttributeUsage(AttributeTargets.Class)]
                    public sealed class HarmonyPatch : Attribute { public HarmonyPatch(Type t, string m) { } }
                    [AttributeUsage(AttributeTargets.Method)]
                    public sealed class HarmonyPrefix : Attribute { }
                }
                """;

            var spt4Bytes = SyntheticAssemblyCompiler.CompileToBytes("Assembly-CSharp", spt4AcsSource);
            File.WriteAllBytes(Path.Combine(spt4Managed, "Assembly-CSharp.dll"), spt4Bytes);
            SyntheticAssemblyCompiler.WriteAssembly(spt5Interop, "Assembly-CSharp", spt5AcsSource);
            var harmonyBytes = SyntheticAssemblyCompiler.CompileToBytes("0Harmony", harmonySource);

            const string modSource = """
                using EFT;
                using HarmonyLib;

                namespace Legacy41InlineMod;

                [HarmonyPatch(typeof(LocalGame), "smethod_8")]
                public static class NumberedTargetPatch
                {
                    [HarmonyPrefix]
                    public static void Prefix() { }
                }

                [HarmonyPatch(typeof(LocalGame), "RemovedNamedPatch")]
                public static class NamedTargetPatch
                {
                    [HarmonyPrefix]
                    public static void Prefix() { }
                }

                public static class LegacyCallers
                {
                    public static void InvokeAll(LocalGame g, TieHost t)
                    {
                        _ = LocalGame.smethod_8(true, new WavesSettings(), []);
                        t.method_2(4);
                        g.RemovedMethod41("x");
                        _ = g.RemovedField41;
                    }
                }
                """;

            var modDll = SyntheticAssemblyCompiler.WriteAssembly(modDir, "Legacy41InlineMod", modSource, [spt4Bytes, harmonyBytes]);
            var spt4Root = Path.Combine(tempRoot, "spt4");
            var spt5Root = Path.Combine(tempRoot, "spt5");

            // 1. Baseline without --spt4-dir: zero enrichment
            var baselineScan = UnifiedEngineScanner.Scan(modDll, spt5Root);
            var baseNamedTarget = Assert.Single(baselineScan.Diagnostics, d => d.RuleId == RuleIds.MissingTarget && d.TargetMember == "RemovedNamedPatch");
            var baseNamedMember = Assert.Single(baselineScan.Diagnostics, d => d.RuleId == RuleIds.MissingMember && d.TargetMember == "RemovedMethod41");
            var baseFieldMember = Assert.Single(baselineScan.Diagnostics, d => d.RuleId == RuleIds.MissingMember && d.TargetMember == "RemovedField41");
            var baseNumberedTarget = Assert.Single(baselineScan.Diagnostics, d => d.RuleId == RuleIds.MissingTarget && d.TargetMember == "smethod_8");
            Assert.DoesNotContain("ModifyBossWaveSettings", baseNumberedTarget.RecommendedFix ?? string.Empty, StringComparison.Ordinal);

            // 2. CLI scan, check-patches, diff-api with explicit --spt4-dir + --spt5-dir
            var schemaPath = FindDoctorReportSchemaPath();
            using var schemaDoc = JsonDocument.Parse(File.ReadAllText(schemaPath));
            var allowedDiagKeys = schemaDoc.RootElement
                .GetProperty("$defs")
                .GetProperty("doctorDiagnostic")
                .GetProperty("properties")
                .EnumerateObject()
                .Select(static p => p.Name)
                .ToHashSet(StringComparer.Ordinal);

            foreach (var cmd in new[] { "scan", "check-patches", "diff-api" })
            {
                using var stdout = new StringWriter();
                using var stderr = new StringWriter();
                var exit = CliRunner.Run(
                    [cmd, modDll, "--spt5-dir", spt5Root, "--spt4-dir", spt4Root, "--format", "json"],
                    stdout,
                    stderr,
                    getEnvironmentVariable: static _ => null);
                Assert.Equal(1, exit);
                Assert.Empty(stderr.ToString());

                using var doc = JsonDocument.Parse(stdout.ToString());
                Assert.Equal(1, doc.RootElement.GetProperty("schemaVersion").GetInt32());
                Assert.Equal(cmd, doc.RootElement.GetProperty("command").GetString());

                var diags = doc.RootElement.GetProperty("diagnostics").EnumerateArray().ToArray();
                Assert.NotEmpty(diags);

                foreach (var diagEl in diags)
                {
                    var keys = diagEl.EnumerateObject().Select(static p => p.Name).ToHashSet(StringComparer.Ordinal);
                    Assert.True(keys.SetEquals(allowedDiagKeys), $"JSON diagnostic keys drifted from doctor-report.v1.schema.json on '{cmd}'.");
                }

                if (cmd is "scan" or "check-patches")
                {
                    var numTarget = Assert.Single(diags, d => d.GetProperty("ruleId").GetString() == RuleIds.MissingTarget && d.GetProperty("targetMember").GetString() == "smethod_8");
                    Assert.Contains("ModifyBossWaveSettings", numTarget.GetProperty("recommendedFix").GetString()!, StringComparison.Ordinal);
                    Assert.Contains("High", numTarget.GetProperty("recommendedFix").GetString()!, StringComparison.Ordinal);

                    var namedTarget = Assert.Single(diags, d => d.GetProperty("ruleId").GetString() == RuleIds.MissingTarget && d.GetProperty("targetMember").GetString() == "RemovedNamedPatch");
                    Assert.Equal(baseNamedTarget.RecommendedFix, namedTarget.GetProperty("recommendedFix").GetString());
                }

                if (cmd is "scan" or "diff-api")
                {
                    var numMember = Assert.Single(diags, d => d.GetProperty("ruleId").GetString() == RuleIds.MissingMember && d.GetProperty("targetMember").GetString() == "smethod_8");
                    Assert.Contains("ModifyBossWaveSettings", numMember.GetProperty("recommendedFix").GetString()!, StringComparison.Ordinal);

                    var ambigMember = Assert.Single(diags, d => d.GetProperty("ruleId").GetString() == RuleIds.MissingMember && d.GetProperty("targetMember").GetString() == "method_2");
                    var ambigFix = ambigMember.GetProperty("recommendedFix").GetString()!;
                    Assert.Contains("Ambiguous", ambigFix, StringComparison.Ordinal);
                    Assert.Contains("ResolveAlpha", ambigFix, StringComparison.Ordinal);
                    Assert.Contains("ResolveBeta", ambigFix, StringComparison.Ordinal);

                    var namedMember = Assert.Single(diags, d => d.GetProperty("ruleId").GetString() == RuleIds.MissingMember && d.GetProperty("targetMember").GetString() == "RemovedMethod41");
                    Assert.Equal(baseNamedMember.RecommendedFix, namedMember.GetProperty("recommendedFix").GetString());

                    var fieldMember = Assert.Single(diags, d => d.GetProperty("ruleId").GetString() == RuleIds.MissingMember && d.GetProperty("targetMember").GetString() == "RemovedField41");
                    Assert.Equal(baseFieldMember.RecommendedFix, fieldMember.GetProperty("recommendedFix").GetString());
                }
            }

            // 3. Hermetic $env:SPT4_DIR + $env:SPT5_DIR triggers identical inline enrichment without explicit --spt4-dir
            var env = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
            {
                ["SPT4_DIR"] = spt4Root,
                ["SPT5_DIR"] = spt5Root,
            };
            using (var envOut = new StringWriter())
            using (var envErr = new StringWriter())
            {
                var exitEnv = CliRunner.Run(["scan", modDll, "--format", "json"], envOut, envErr, key => env.GetValueOrDefault(key));
                Assert.Equal(1, exitEnv);
                Assert.Empty(envErr.ToString());
                Assert.Contains("ModifyBossWaveSettings", envOut.ToString(), StringComparison.Ordinal);
            }

            // 4. Repeated warm scans remain deterministic and preserve inline enrichment (memoization SpineBuildCount == 1 is pinned in SymbolAnchorMapperTests)
            var firstWarmReport = UnifiedEngineScanner.Scan(modDll, spt5Root, spt4Root);
            var secondWarmReport = UnifiedEngineScanner.Scan(modDll, spt5Root, spt4Root);
            var firstFixes = firstWarmReport.Diagnostics
                .Where(static d => d.TargetMember == "smethod_8")
                .Select(static d => (d.RuleId, d.RecommendedFix))
                .ToArray();
            var secondFixes = secondWarmReport.Diagnostics
                .Where(static d => d.TargetMember == "smethod_8")
                .Select(static d => (d.RuleId, d.RecommendedFix))
                .ToArray();
            Assert.Equal(2, firstFixes.Length);
            Assert.All(firstFixes, static item => Assert.Contains("ModifyBossWaveSettings", item.RecommendedFix, StringComparison.Ordinal));
            Assert.Equal(firstFixes, secondFixes);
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
    public void BinaryApiDiffer_FlagsLegacyBepInExBootstrapChainloader_WithIl2CppChainloaderGuidance()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_diff_chainloader_{Guid.NewGuid():N}");
        try
        {
            var interopDir = Path.Combine(tempRoot, "spt5", "BepInEx", "interop");
            var modDir = Path.Combine(tempRoot, "mod");
            Directory.CreateDirectory(interopDir);
            Directory.CreateDirectory(modDir);

            SyntheticAssemblyCompiler.WriteAssembly(interopDir, "Assembly-CSharp", "namespace EFT { public class Player { } }");

            var legacyBepInExBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "BepInEx",
                """
                using System.Collections.Generic;

                namespace BepInEx.Bootstrap
                {
                    public static class Chainloader
                    {
                        public static Dictionary<string, object> PluginInfos { get; } = new();
                        public static List<string> DependencyErrors { get; } = new();
                    }
                }
                """);

            var modDll = SyntheticAssemblyCompiler.WriteAssembly(
                modDir,
                "LegacyChainloaderMod",
                """
                using BepInEx.Bootstrap;

                namespace LegacyChainloaderMod
                {
                    public static class Compat
                    {
                        public static bool HasOther() => Chainloader.PluginInfos.ContainsKey("com.other.mod");
                    }
                }
                """,
                [legacyBepInExBytes]);

            var report = BinaryApiDiffer.Analyze([modDll], Path.Combine(tempRoot, "spt5"));
            var chainloaderDiag = Assert.Single(
                report.Diagnostics,
                static d => d.RuleId == RuleIds.LegacyFramework &&
                            d.TargetType == "BepInEx.Bootstrap.Chainloader");
            Assert.Contains("IL2CPPChainloader.Instance.Plugins", chainloaderDiag.RecommendedFix!, StringComparison.Ordinal);
            Assert.Contains("DependencyErrors", chainloaderDiag.RecommendedFix!, StringComparison.Ordinal);
            Assert.Contains("BasePlugin", chainloaderDiag.RecommendedFix!, StringComparison.Ordinal);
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
    public void BinaryApiDiffer_Il2CppMod_DetectsStrictTypeDrift_BaseGenericSubstitution_MovedParamNonCascade_AndCallerProvenance()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_diff_v160_drift_{Guid.NewGuid():N}");
        try
        {
            var oldInteropDir = Path.Combine(tempRoot, "old_spt", "BepInEx", "interop");
            var newInteropDir = Path.Combine(tempRoot, "new_spt", "BepInEx", "interop");
            var modDir = Path.Combine(tempRoot, "mod50");
            Directory.CreateDirectory(oldInteropDir);
            Directory.CreateDirectory(newInteropDir);
            Directory.CreateDirectory(modDir);

            // Runtime stub so ModReferencesIl2CppRuntime(modAsm) == true
            var il2cppRuntimeBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Il2CppInterop.Runtime",
                "namespace Il2CppInterop.Runtime.InteropTypes { public class Il2CppObjectBase { } }");

            var oldAcsBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Assembly-CSharp",
                """
                namespace EFT
                {
                    public enum EPlayerSide { Usec, Bear }

                    public static class RemovedStaticApi
                    {
                        public static void Ping() { }
                    }

                    public struct BlittableStats
                    {
                        public float Stamina;
                        public int UnchangedField;
                    }

                    public class BaseHolder<T> { }

                    public class IntHolder : BaseHolder<int>
                    {
                        // Declared directly on IntHolder in oldAcsBytes so Roslyn emits MemberRef parented on IntHolder;
                        // newAcsBytes moves them up to BaseHolder<T> so hierarchy walk + generic base substitution MUST execute!
                        public void SetItem(int item) { }
                        public void DriftBase(int item) { }
                    }

                    public class GenericPairBase<T, U> { }

                    public class DerivedWithFixedSecond<T> : GenericPairBase<T, int>
                    {
                        public void Combine(T a, int b) { }
                    }

                    public class Player
                    {
                        public static System.IntPtr NativeFieldInfoPtr_WrappedProp;
                        public float WrappedProp;
                        public void ApplyDamage(int amount) { }
                        public int GetScore() => 1;
                        public void SetSide(EPlayerSide side) { }
                        public static void StaticFlipped(int x) { }
                    }
                }
                """);

            const string mod50Source = """
                using System.Threading.Tasks;
                using EFT;
                using Il2CppInterop.Runtime.InteropTypes;

                namespace WipeTestMod;

                public sealed class ModWorker
                {
                    public static Il2CppObjectBase? Anchor;

                    public double SyncCaller(Player p, IntHolder ih, DerivedWithFixedSecond<string> dp, BlittableStats stats, EPlayerSide side)
                    {
                        p.ApplyDamage(10);
                        var score = p.GetScore();
                        p.SetSide(side);
                        Player.StaticFlipped(1);
                        RemovedStaticApi.Ping();
                        ih.SetItem(42);
                        ih.DriftBase(42);
                        dp.Combine("ok", 7);
                        return score + stats.Stamina + stats.UnchangedField + p.WrappedProp;
                    }

                    public async Task AsyncCaller(Player p)
                    {
                        await Task.Yield();
                        p.ApplyDamage(99);
                    }
                }
                """;

            var modDll = SyntheticAssemblyCompiler.WriteAssembly(
                modDir,
                "WipeTestMod",
                mod50Source,
                [il2cppRuntimeBytes, oldAcsBytes]);

            // New wipe target:
            // - EPlayerSide moved to PlayerEnums (must emit MOVED_ASSEMBLY, NOT cascading MISSING_MEMBER on Player.SetSide!)
            // - Player.ApplyDamage(int) changed to ApplyDamage(float) (same arity param drift -> MISSING_MEMBER)
            // - Player.GetScore() changed return type int -> float (return drift -> MISSING_MEMBER)
            // - BlittableStats.Stamina changed float -> double (field type drift -> MISSING_MEMBER starting with "Field or property ")
            // - BlittableStats.UnchangedField still int (0 FP)
            // - Player.WrappedProp only has NativeFieldInfoPtr_WrappedProp (IntPtr) + property -> MUST NOT compare float vs IntPtr! (0 FP)
            // - IntHolder.SetItem(int) & DerivedWithFixedSecond<T>.Combine(T, int) match via base generic substitution (0 FP)
            // - BaseHolder<T>.DriftBase(T) changed to DriftBase(string) -> IntHolder.DriftBase(int) drifts!
            SyntheticAssemblyCompiler.WriteAssembly(
                newInteropDir,
                "PlayerEnums",
                "namespace EFT { public enum EPlayerSide { Usec, Bear } }");

            var newPlayerEnumsBytes = File.ReadAllBytes(Path.Combine(newInteropDir, "PlayerEnums.dll"));

            SyntheticAssemblyCompiler.WriteAssembly(
                newInteropDir,
                "Assembly-CSharp",
                """
                namespace EFT
                {
                    public struct BlittableStats
                    {
                        public double Stamina;
                        public int UnchangedField;
                    }

                    public class BaseHolder<T>
                    {
                        public void SetItem(T item) { }
                        public void DriftBase(string item) { }
                    }

                    public class IntHolder : BaseHolder<int> { }

                    public class GenericPairBase<T, U>
                    {
                        public void Combine(T a, U b) { }
                    }

                    public class DerivedWithFixedSecond<T> : GenericPairBase<T, int> { }

                    public class Player
                    {
                        public static System.IntPtr NativeFieldInfoPtr_WrappedProp;
                        public float WrappedProp { get => 1f; set { } }
                        public void ApplyDamage(float amount) { }
                        public float GetScore() => 1f;
                        public void SetSide(EPlayerSide side) { }
                        public void StaticFlipped(int x) { }
                    }
                }
                """,
                [newPlayerEnumsBytes]);

            var report = BinaryApiDiffer.Analyze([modDll], Path.Combine(tempRoot, "new_spt"));

            // 1. Parameter type drift detected with surviving overload signature and caller provenance
            var paramDrift = Assert.Single(
                report.Diagnostics,
                static d => d.RuleId == RuleIds.MissingMember &&
                            d.TargetType == "EFT.Player" &&
                            d.TargetMember == "ApplyDamage");
            Assert.Equal("WipeTestMod.ModWorker", paramDrift.SourceType);
            Assert.True(paramDrift.SourceMember is "SyncCaller" or "AsyncCaller");
            Assert.Contains("(1 parameter(s))", paramDrift.Message, StringComparison.Ordinal);
            Assert.Contains("ApplyDamage(System.Single)", paramDrift.RecommendedFix!, StringComparison.Ordinal);
            Assert.DoesNotContain("1.3.5.1", paramDrift.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("1.3.5.1", paramDrift.RecommendedFix!, StringComparison.Ordinal);
            Assert.DoesNotContain("in SPT 5.0", paramDrift.Message, StringComparison.Ordinal);

            // 2. Return type drift detected
            var returnDrift = Assert.Single(
                report.Diagnostics,
                static d => d.RuleId == RuleIds.MissingMember &&
                            d.TargetType == "EFT.Player" &&
                            d.TargetMember == "GetScore");
            Assert.Equal("WipeTestMod.ModWorker", returnDrift.SourceType);
            Assert.Equal("SyncCaller", returnDrift.SourceMember);
            Assert.Contains("System.Single GetScore()", returnDrift.RecommendedFix!, StringComparison.Ordinal);

            // 3. Real CLR field type drift detected (keeping "Field or property " prefix)
            var fieldDrift = Assert.Single(
                report.Diagnostics,
                static d => d.RuleId == RuleIds.MissingMember &&
                            d.TargetType == "EFT.BlittableStats" &&
                            d.TargetMember == "Stamina");
            Assert.StartsWith("Field or property ", fieldDrift.Message, StringComparison.Ordinal);
            Assert.Contains("System.Single", fieldDrift.Message, StringComparison.Ordinal);
            Assert.Contains("System.Double", fieldDrift.Message, StringComparison.Ordinal);
            Assert.Equal("WipeTestMod.ModWorker", fieldDrift.SourceType);
            Assert.Equal("SyncCaller", fieldDrift.SourceMember);

            // 4. Inherited base generic substitution drift detected on DriftBase, zero FP on SetItem & Combine
            Assert.Contains(
                report.Diagnostics,
                static d => d.RuleId == RuleIds.MissingMember && d.TargetMember == "DriftBase");
            Assert.DoesNotContain(
                report.Diagnostics,
                static d => d.TargetMember is "SetItem" or "Combine" or "UnchangedField" or "WrappedProp" or "SetSide");

            // 5. MOVED_ASSEMBLY emitted for EPlayerSide without hardcoded 1.3.5.1 / "in SPT 5.0"
            var moved = Assert.Single(
                report.Diagnostics,
                static d => d.RuleId == RuleIds.MovedAssembly && d.TargetType == "EFT.EPlayerSide");
            Assert.DoesNotContain("1.3.5.1", moved.RecommendedFix!, StringComparison.Ordinal);
            Assert.DoesNotContain("in SPT 5.0", moved.Message, StringComparison.Ordinal);
            Assert.Equal("WipeTestMod.ModWorker", moved.SourceType);

            // 6. Static <-> instance calling convention flip detected, and static-call-only MISSING_TYPE resolves caller provenance
            var staticFlip = Assert.Single(
                report.Diagnostics,
                static d => d.RuleId == RuleIds.MissingMember && d.TargetMember == "StaticFlipped");
            Assert.Equal("WipeTestMod.ModWorker", staticFlip.SourceType);
            Assert.Equal("SyncCaller", staticFlip.SourceMember);

            var missingStaticType = Assert.Single(
                report.Diagnostics,
                static d => d.RuleId == RuleIds.MissingType && d.TargetType == "EFT.RemovedStaticApi");
            Assert.Equal("WipeTestMod.ModWorker", missingStaticType.SourceType);
            Assert.Equal("SyncCaller", missingStaticType.SourceMember);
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
    public void BinaryApiDiffer_Mono41Mod_StaysArityOnly_AndAsyncCallerNormalizesStateMachine()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_diff_v160_mono_{Guid.NewGuid():N}");
        try
        {
            var spt5InteropDir = Path.Combine(tempRoot, "spt5", "BepInEx", "interop");
            var modDir = Path.Combine(tempRoot, "mod41");
            Directory.CreateDirectory(spt5InteropDir);
            Directory.CreateDirectory(modDir);

            // 4.1 Mono game assembly using System.Collections.Generic.List<string>
            var spt4AcsBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Assembly-CSharp",
                """
                using System.Collections.Generic;
                namespace EFT
                {
                    public class Inventory
                    {
                        public void SetItems(List<string> items) { }
                        public void RemovedOnlyInAsync() { }
                    }
                }
                """);

            // 4.1 Mono mod (no Il2CppInterop.Runtime reference)
            var mod41Dll = SyntheticAssemblyCompiler.WriteAssembly(
                modDir,
                "Mono41Mod",
                """
                using System.Collections.Generic;
                using System.Threading.Tasks;
                using EFT;

                namespace Mono41Mod;

                public sealed class MonoRunner
                {
                    public async Task RunAsync(Inventory inv)
                    {
                        await Task.Yield();
                        inv.SetItems(new List<string>());
                        inv.RemovedOnlyInAsync();
                    }
                }
                """,
                [spt4AcsBytes]);

            // SPT 5.0 interop replaces System.Collections.Generic.List<string> with Il2CppSystem.Collections.Generic.List<string>
            SyntheticAssemblyCompiler.WriteAssembly(
                spt5InteropDir,
                "Il2Cppmscorlib",
                "namespace Il2CppSystem.Collections.Generic { public class List<T> { } }");
            var il2cppMscorlibBytes = File.ReadAllBytes(Path.Combine(spt5InteropDir, "Il2Cppmscorlib.dll"));

            SyntheticAssemblyCompiler.WriteAssembly(
                spt5InteropDir,
                "Assembly-CSharp",
                """
                namespace EFT
                {
                    public class Inventory
                    {
                        public void SetItems(Il2CppSystem.Collections.Generic.List<string> items) { }
                    }
                }
                """,
                [il2cppMscorlibBytes]);

            var report = BinaryApiDiffer.Analyze([mod41Dll], Path.Combine(tempRoot, "spt5"));

            // Mono 4.1 mod must NOT false-positive on System.List vs Il2CppSystem.List (arity-only preserved)
            Assert.DoesNotContain(
                report.Diagnostics,
                static d => d.RuleId == RuleIds.MissingMember && d.TargetMember == "SetItems");

            // Async state machine caller is normalized to MonoRunner.RunAsync (not <RunAsync>d__0.MoveNext)
            var removed = Assert.Single(
                report.Diagnostics,
                static d => d.RuleId == RuleIds.MissingMember && d.TargetMember == "RemovedOnlyInAsync");
            Assert.Equal("Mono41Mod.MonoRunner", removed.SourceType);
            Assert.Equal("RunAsync", removed.SourceMember);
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
    public void BinaryApiDiffer_SurvivingOverloads_CapsAt3_FiltersIntPtrCtor_AndDeprioritizesNegativeOverloadPriority()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_diff_v160_overloads_{Guid.NewGuid():N}");
        try
        {
            var newInteropDir = Path.Combine(tempRoot, "new_spt", "BepInEx", "interop");
            var modDir = Path.Combine(tempRoot, "mod50");
            Directory.CreateDirectory(newInteropDir);
            Directory.CreateDirectory(modDir);

            var il2cppRuntimeBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Il2CppInterop.Runtime",
                "namespace Il2CppInterop.Runtime.InteropTypes { public class Il2CppObjectBase { } }");

            var oldAcsBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Assembly-CSharp",
                """
                namespace EFT
                {
                    public class Weapon
                    {
                        public Weapon(string legacyId) { }
                        public void Fire(bool legacyFlag) { }
                    }
                }
                """);

            var modDll = SyntheticAssemblyCompiler.WriteAssembly(
                modDir,
                "OverloadMod",
                """
                using EFT;
                using Il2CppInterop.Runtime.InteropTypes;

                namespace OverloadMod;

                public sealed class Caller
                {
                    public static Il2CppObjectBase? Anchor;
                    public void Go()
                    {
                        var w = new Weapon("ak");
                        w.Fire(true);
                    }
                }
                """,
                [il2cppRuntimeBytes, oldAcsBytes]);

            // New wipe target:
            // - Weapon has synthetic .ctor(IntPtr) + .ctor(int) (must NOT suggest .ctor(IntPtr)!)
            // - Weapon.Fire has 4 surviving overloads including a [OverloadResolutionPriority(-1)] adapter
            //   (must list 3 native overloads first and "+1 more", de-prioritizing the -1 adapter)
            SyntheticAssemblyCompiler.WriteAssembly(
                newInteropDir,
                "Assembly-CSharp",
                """
                using System;
                using System.Runtime.CompilerServices;

                namespace EFT
                {
                    public class Weapon
                    {
                        public Weapon(IntPtr ptr) { }
                        public Weapon(int templateId) { }

                        [OverloadResolutionPriority(-1)]
                        public void Fire(string adapterArg) { }

                        public void Fire(int burstCount) { }
                        public void Fire(float recoil) { }
                        public void Fire(int burstCount, float recoil) { }
                    }
                }
                """);

            var report = BinaryApiDiffer.Analyze([modDll], Path.Combine(tempRoot, "new_spt"));

            var ctorDiag = Assert.Single(
                report.Diagnostics,
                static d => d.RuleId == RuleIds.MissingMember && d.TargetType == "EFT.Weapon" && d.TargetMember == ".ctor");
            Assert.Contains(".ctor(System.Int32)", ctorDiag.RecommendedFix!, StringComparison.Ordinal);
            Assert.DoesNotContain("System.IntPtr", ctorDiag.RecommendedFix!, StringComparison.Ordinal);

            var fireDiag = Assert.Single(
                report.Diagnostics,
                static d => d.RuleId == RuleIds.MissingMember && d.TargetType == "EFT.Weapon" && d.TargetMember == "Fire");
            Assert.Contains("Fire(System.Int32)", fireDiag.RecommendedFix!, StringComparison.Ordinal);
            Assert.Contains("Fire(System.Single)", fireDiag.RecommendedFix!, StringComparison.Ordinal);
            Assert.Contains("Fire(System.Int32, System.Single)", fireDiag.RecommendedFix!, StringComparison.Ordinal);
            Assert.Contains("+1 more", fireDiag.RecommendedFix!, StringComparison.Ordinal);
            Assert.DoesNotContain("Fire(System.String)", fireDiag.RecommendedFix!, StringComparison.Ordinal);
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
    public void BinaryApiDiffer_Il2CppMod_DetectsGenericArity_ArrayRank_ByRefDrift_AndPreservesInterfaceGenericSubstitution()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_diff_v160_sig_edges_{Guid.NewGuid():N}");
        try
        {
            var newInteropDir = Path.Combine(tempRoot, "new_spt", "BepInEx", "interop");
            var modDir = Path.Combine(tempRoot, "mod50");
            Directory.CreateDirectory(newInteropDir);
            Directory.CreateDirectory(modDir);

            var il2cppRuntimeBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Il2CppInterop.Runtime",
                "namespace Il2CppInterop.Runtime.InteropTypes { public class Il2CppObjectBase { } }");

            var oldAcsBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Assembly-CSharp",
                """
                namespace EFT
                {
                    public interface IBox<T> { }

                    public interface IHandler<T> { }

                    public class StringBox : IBox<string>
                    {
                        // Declared directly on StringBox in oldAcsBytes so MemberRef is parented on StringBox;
                        // newAcsBytes moves Peek() up to IBox<T> (default interface method) so interface generic substitution MUST execute!
                        public string Peek() => "";
                    }

                    public class MultiHandler : IHandler<int>, IHandler<string>
                    {
                        // Declared on MultiHandler in oldAcsBytes; moved up to IHandler<T> in newAcsBytes so multi-instantiation visited keying MUST visit both IHandler<int> and IHandler<string>!
                        public void Handle(int x) { }
                        public void Handle(string s) { }
                    }

                    public class EdgeHost
                    {
                        public void GenericArity<T>(T value) { }
                        public void ArrayRank(int[] grid) { }
                        public void ByRefDrift(int value) { }
                    }
                }
                """);

            var modDll = SyntheticAssemblyCompiler.WriteAssembly(
                modDir,
                "SigEdgeMod",
                """
                using EFT;
                using Il2CppInterop.Runtime.InteropTypes;

                namespace SigEdgeMod;

                public sealed class Caller
                {
                    public static Il2CppObjectBase? Anchor;

                    public string Run(EdgeHost host, StringBox concreteBox, MultiHandler handler)
                    {
                        host.GenericArity<int>(1);
                        host.ArrayRank(new int[1]);
                        host.ByRefDrift(5);
                        handler.Handle(1);
                        handler.Handle("ok");
                        return concreteBox.Peek();
                    }
                }
                """,
                [il2cppRuntimeBytes, oldAcsBytes]);

            // New wipe target:
            // - EdgeHost.GenericArity changed <T> -> <T, U> (generic arity drift -> MISSING_MEMBER)
            // - EdgeHost.ArrayRank changed int[] -> int[,] (array rank drift -> MISSING_MEMBER)
            // - EdgeHost.ByRefDrift changed int -> ref int (ByRef drift -> MISSING_MEMBER)
            // - StringBox.Peek moved up to IBox<T> & MultiHandler.Handle moved up to IHandler<T> (both int and string instantiations!) -> 0 FPs!
            SyntheticAssemblyCompiler.WriteAssembly(
                newInteropDir,
                "Assembly-CSharp",
                """
                namespace EFT
                {
                    public interface IBox<T>
                    {
                        T Peek() => default!;
                    }

                    public interface IHandler<T>
                    {
                        void Handle(T value) { }
                    }

                    public class StringBox : IBox<string> { }

                    public class MultiHandler : IHandler<int>, IHandler<string> { }

                    public class EdgeHost
                    {
                        public void GenericArity<T, U>(T value) { }
                        public void ArrayRank(int[,] grid) { }
                        public void ByRefDrift(ref int value) { }
                    }
                }
                """);

            var report = BinaryApiDiffer.Analyze([modDll], Path.Combine(tempRoot, "new_spt"));

            Assert.Contains(report.Diagnostics, static d => d.RuleId == RuleIds.MissingMember && d.TargetMember == "GenericArity" && d.SourceMember == "Run");
            Assert.Contains(report.Diagnostics, static d => d.RuleId == RuleIds.MissingMember && d.TargetMember == "ArrayRank" && d.SourceMember == "Run");
            Assert.Contains(report.Diagnostics, static d => d.RuleId == RuleIds.MissingMember && d.TargetMember == "ByRefDrift" && d.SourceMember == "Run");
            Assert.DoesNotContain(report.Diagnostics, static d => d.TargetMember is "Peek" or "Handle");
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    private static string FindDoctorReportSchemaPath()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "schemas", "doctor-report.v1.schema.json");
            if (File.Exists(candidate))
            {
                return candidate;
            }
            dir = dir.Parent;
        }
        throw new FileNotFoundException("Could not locate schemas/doctor-report.v1.schema.json.");
    }
}
