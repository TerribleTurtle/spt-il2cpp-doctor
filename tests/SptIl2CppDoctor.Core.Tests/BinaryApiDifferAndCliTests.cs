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

            // 1. check-patches without --spt5-dir in SARIF mode succeeds (exit 0) and mutates 0 files
            using var stdout1 = new StringWriter();
            using var stderr1 = new StringWriter();
            var exit1 = CliRunner.Run(["check-patches", cleanModPath, "--format", "sarif", "--fail-on", "warn"], stdout1, stderr1);

            Assert.Equal(0, exit1);
            Assert.Equal(string.Empty, stderr1.ToString());
            using var sarifDoc = JsonDocument.Parse(stdout1.ToString());
            Assert.Equal("2.1.0", sarifDoc.RootElement.GetProperty("version").GetString());
            Assert.Equal(beforeBytes, File.ReadAllBytes(cleanModPath));

            // 2. diff-api without required --spt5-dir fails loudly with exit code 2 on stderr
            using var stdout2 = new StringWriter();
            using var stderr2 = new StringWriter();
            var exit2 = CliRunner.Run(["diff-api", cleanModPath], stdout2, stderr2);

            Assert.Equal(2, exit2);
            Assert.Equal(string.Empty, stdout2.ToString());
            Assert.Contains("--spt5-dir", stderr2.ToString(), StringComparison.Ordinal);

            // 3. Nonexistent --spt5-dir fails loudly with exit code 2
            using var stdout3 = new StringWriter();
            using var stderr3 = new StringWriter();
            var exit3 = CliRunner.Run(["check-patches", cleanModPath, "--spt5-dir", Path.Combine(tempRoot, "missing_dir")], stdout3, stderr3);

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
}
