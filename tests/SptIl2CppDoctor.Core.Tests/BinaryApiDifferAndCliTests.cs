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
