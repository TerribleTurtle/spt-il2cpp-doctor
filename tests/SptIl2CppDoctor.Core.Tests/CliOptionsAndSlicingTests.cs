using System.Text;
using System.Text.Json;
using SptIl2CppDoctor.Cli;
using SptIl2CppDoctor.Core.Models;
using SptIl2CppDoctor.Core.Tests.TestHelpers;
using Xunit;

namespace SptIl2CppDoctor.Core.Tests;

public sealed class CliOptionsAndSlicingTests
{
    [Fact]
    public void CliOptionsParser_TopicHelp_Version_FormatInference_AndUnsupportedFlagValidation_AreDeterministic()
    {
        // 1. Overview help and per-command topic --help
        foreach (var topic in new[] { "scan", "check-project", "check-patches", "diff-api", "map-symbols", "explain" })
        {
            using var outHelpFlag = new StringWriter();
            using var errHelpFlag = new StringWriter();
            var exitFlag = CliRunner.Run([topic, "--help"], outHelpFlag, errHelpFlag, getEnvironmentVariable: static _ => null);
            Assert.Equal(0, exitFlag);
            Assert.Empty(errHelpFlag.ToString());
            Assert.Contains(topic, outHelpFlag.ToString(), StringComparison.Ordinal);
            Assert.Contains("Exit codes:", outHelpFlag.ToString(), StringComparison.Ordinal);

            using var outHelpCmd = new StringWriter();
            using var errHelpCmd = new StringWriter();
            var exitCmd = CliRunner.Run(["help", topic], outHelpCmd, errHelpCmd, getEnvironmentVariable: static _ => null);
            Assert.Equal(0, exitCmd);
            Assert.Empty(errHelpCmd.ToString());
            Assert.Equal(outHelpFlag.ToString(), outHelpCmd.ToString());
        }

        // 2. --version outputs tool version cleanly and rejects extra tokens
        using (var outVer = new StringWriter())
        using (var errVer = new StringWriter())
        {
            Assert.Equal(0, CliRunner.Run(["--version"], outVer, errVer, getEnvironmentVariable: static _ => null));
            Assert.Equal(DoctorReport.CurrentToolVersion, outVer.ToString().Trim());
        }

        using (var outVerBad = new StringWriter())
        using (var errVerBad = new StringWriter())
        {
            Assert.Equal(2, CliRunner.Run(["--version", "extra"], outVerBad, errVerBad, getEnvironmentVariable: static _ => null));
            Assert.NotEmpty(errVerBad.ToString());
        }

        // 3. Format auto-inference from -o extension when --format is omitted
        var parsedMd = CliOptionsParser.Parse(["scan", "./MyMod.csproj", "-o", "report.md"], static _ => null);
        var analyzeMd = Assert.IsType<AnalyzeCliCommand>(parsedMd);
        Assert.Equal(ReportFormat.Markdown, analyzeMd.Format);

        var parsedJson = CliOptionsParser.Parse(["scan", "./MyMod.csproj", "--out=report.json"], static _ => null);
        var analyzeJson = Assert.IsType<AnalyzeCliCommand>(parsedJson);
        Assert.Equal(ReportFormat.Json, analyzeJson.Format);

        var parsedSarif = CliOptionsParser.Parse(["check-project", "./MyMod.csproj", "-o", "report.sarif"], static _ => null);
        var analyzeSarif = Assert.IsType<AnalyzeCliCommand>(parsedSarif);
        Assert.Equal(ReportFormat.Sarif, analyzeSarif.Format);

        // Explicit --format always overrides -o file extension
        var parsedOverride = CliOptionsParser.Parse(["scan", "./MyMod.csproj", "-o", "report.md", "--format", "json"], static _ => null);
        var analyzeOverride = Assert.IsType<AnalyzeCliCommand>(parsedOverride);
        Assert.Equal(ReportFormat.Json, analyzeOverride.Format);

        // 4. Reject unsupported flags & invalid values loudly (exit 2)
        string[][] invalidInvocations =
        [
            ["scan", "./Mod.csproj", "--limit", "-1"],
            ["scan", "./Mod.csproj", "--limit", "abc"],
            ["scan", "./Mod.csproj", "--certainty", "BogusTier"],
            ["scan", "./Mod.csproj", "--rule", "NOT_A_REAL_RULE"],
            ["scan", "./Mod.csproj", "--spt4-dir", "C:\\spt4"],
            ["check-patches", "./Mod.dll", "--spt4-dir", "C:\\spt4"],
            ["check-project", "./Mod.csproj", "--spt4-dir", "C:\\spt4"],
            ["explain", "--spt4-dir", "C:\\spt4"],
            ["map-symbols", "EFT.LocalGame.smethod_8", "--spt4-dir", "C:\\a", "--spt5-dir", "C:\\b", "--certainty", "ConfirmedTrap"],
            ["map-symbols", "EFT.LocalGame.smethod_8", "--spt4-dir", "C:\\a", "--spt5-dir", "C:\\b", "--rule", "SPTIL008"],
            ["map-symbols", "EFT.LocalGame.smethod_8", "--spt4-dir", "C:\\a", "--spt5-dir", "C:\\b", "--limit", "5"],
            ["map-symbols", "EFT.LocalGame.smethod_8", "--spt4-dir", "C:\\a", "--spt5-dir", "C:\\b", "--sarif", "out.sarif"],
            ["map-symbols", "EFT.LocalGame.smethod_8", "--spt4-dir", "C:\\a", "--spt5-dir", "C:\\b", "--full"],
            ["map-symbols", "EFT.LocalGame.smethod_8", "--spt4-dir", "C:\\a", "--spt5-dir", "C:\\b", "--format", "markdown"],
            ["explain", "--spt5-dir", "C:\\spt5"],
            ["explain", "--certainty", "ConfirmedTrap"],
            ["explain", "--limit", "1"],
            ["explain", "--sarif", "out.sarif"],
            ["explain", "--fail-on", "error"],
            ["explain", "--format", "sarif"],
            ["help", "unknown-topic"],
        ];

        foreach (var badArgs in invalidInvocations)
        {
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            var code = CliRunner.Run(badArgs, stdout, stderr, getEnvironmentVariable: static _ => null);
            Assert.True(code == 2, $"Expected exit 2 for [{string.Join(' ', badArgs)}], got {code}.");
            Assert.Empty(stdout.ToString());
            Assert.NotEmpty(stderr.ToString());
        }

        // 5. --spt4-dir accepted on scan, check-patches, and diff-api; documented on their --help and omitted on check-project --help
        foreach (var cmd in new[] { "scan", "check-patches", "diff-api" })
        {
            var parsed = CliOptionsParser.Parse([cmd, "./Mod.dll", "--spt5-dir", "C:\\spt5", "--spt4-dir", "C:\\spt4"], static _ => null);
            var analyze = Assert.IsType<AnalyzeCliCommand>(parsed);
            Assert.Equal("C:\\spt4", analyze.Spt4Dir);
            Assert.True(analyze.IsExplicitSpt4Dir);

            using var outHelp = new StringWriter();
            using var errHelp = new StringWriter();
            Assert.Equal(0, CliRunner.Run([cmd, "--help"], outHelp, errHelp, getEnvironmentVariable: static _ => null));
            Assert.Contains("--spt4-dir", outHelp.ToString(), StringComparison.Ordinal);
        }

        using (var outProjHelp = new StringWriter())
        using (var errProjHelp = new StringWriter())
        {
            Assert.Equal(0, CliRunner.Run(["check-project", "--help"], outProjHelp, errProjHelp, getEnvironmentVariable: static _ => null));
            Assert.DoesNotContain("--spt4-dir", outProjHelp.ToString(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void InlineSpt4Dir_EnvFallbackGatedOnSpt5_LazyOpenOnCleanMods_AndOverlapGuarded()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_wave13_cli_{Guid.NewGuid():N}");
        try
        {
            var spt4Dir = Path.Combine(tempRoot, "spt4");
            var spt5Dir = Path.Combine(tempRoot, "spt5");
            var spt5Interop = Path.Combine(spt5Dir, "BepInEx", "interop");
            var modDir = Path.Combine(tempRoot, "mod");
            Directory.CreateDirectory(spt4Dir);
            Directory.CreateDirectory(spt5Interop);
            Directory.CreateDirectory(modDir);

            SyntheticAssemblyCompiler.WriteAssembly(spt4Dir, "Assembly-CSharp", "namespace EFT { public class LocalGame { public void Start() { } } }");
            SyntheticAssemblyCompiler.WriteAssembly(spt5Interop, "Assembly-CSharp", "namespace EFT { public class LocalGame { public void Start() { } } }");
            var cleanModDll = SyntheticAssemblyCompiler.WriteAssembly(
                modDir,
                "Clean50Mod",
                "namespace Clean50Mod { public sealed class Ok { public int Run() => 1; } }");

            var spt4OnlyEnv = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
            {
                ["SPT4_DIR"] = spt4Dir,
            };
            var bothEnv = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
            {
                ["SPT4_DIR"] = spt4Dir,
                ["SPT5_DIR"] = spt5Dir,
            };
            var brokenSpt4Env = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
            {
                ["SPT4_DIR"] = Path.Combine(tempRoot, "missing_spt4_env"),
                ["SPT5_DIR"] = spt5Dir,
            };

            // 1. $env:SPT4_DIR is NOT picked up when --spt5-dir / $env:SPT5_DIR is inactive
            var noSpt5 = Assert.IsType<AnalyzeCliCommand>(
                CliOptionsParser.Parse(["scan", cleanModDll], key => spt4OnlyEnv.GetValueOrDefault(key)));
            Assert.Null(noSpt5.Spt5Dir);
            Assert.Null(noSpt5.Spt4Dir);

            // 1b. Explicit --spt4-dir without --spt5-dir or $env:SPT5_DIR fails loudly (exit 2), while explicit --spt4-dir with $env:SPT5_DIR succeeds
            var spt5OnlyEnv = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
            {
                ["SPT5_DIR"] = spt5Dir,
            };
            foreach (var cmd in new[] { "scan", "check-patches" })
            {
                using var stdout = new StringWriter();
                using var stderr = new StringWriter();
                var exit = CliRunner.Run(
                    [cmd, cleanModDll, "--spt4-dir", spt4Dir],
                    stdout,
                    stderr,
                    getEnvironmentVariable: static _ => null);
                Assert.Equal(2, exit);
                Assert.Empty(stdout.ToString());
                Assert.Contains("--spt-dir", stderr.ToString(), StringComparison.Ordinal);

                var parsedWithEnvSpt5 = Assert.IsType<AnalyzeCliCommand>(
                    CliOptionsParser.Parse([cmd, cleanModDll, "--spt4-dir", spt4Dir], key => spt5OnlyEnv.GetValueOrDefault(key)));
                Assert.Equal(spt5Dir, parsedWithEnvSpt5.Spt5Dir);
                Assert.Equal(spt4Dir, parsedWithEnvSpt5.Spt4Dir);
                Assert.True(parsedWithEnvSpt5.IsExplicitSpt4Dir);
            }

            // 2. $env:SPT4_DIR IS picked up on scan/check-patches/diff-api when --spt5-dir is active, and ignored on check-project
            foreach (var cmd in new[] { "scan", "check-patches", "diff-api" })
            {
                var withEnv = Assert.IsType<AnalyzeCliCommand>(
                    CliOptionsParser.Parse([cmd, cleanModDll], key => bothEnv.GetValueOrDefault(key)));
                Assert.Equal(spt5Dir, withEnv.Spt5Dir);
                Assert.Equal(spt4Dir, withEnv.Spt4Dir);
                Assert.False(withEnv.IsExplicitSpt4Dir);
            }

            var projWithEnv = Assert.IsType<AnalyzeCliCommand>(
                CliOptionsParser.Parse(["check-project", cleanModDll], key => bothEnv.GetValueOrDefault(key)));
            Assert.Equal(spt5Dir, projWithEnv.Spt5Dir);
            Assert.Null(projWithEnv.Spt4Dir);

            // 3. Explicit --spt4-dir to nonexistent directory fails loudly (exit 2)
            foreach (var cmd in new[] { "scan", "check-patches", "diff-api" })
            {
                using var stdout = new StringWriter();
                using var stderr = new StringWriter();
                var exit = CliRunner.Run(
                    [cmd, cleanModDll, "--spt5-dir", spt5Dir, "--spt4-dir", Path.Combine(tempRoot, "missing_explicit_spt4")],
                    stdout,
                    stderr,
                    getEnvironmentVariable: static _ => null);
                Assert.Equal(2, exit);
                Assert.Contains("--spt4-dir", stderr.ToString(), StringComparison.Ordinal);
            }

            // 4. Implicit broken $env:SPT4_DIR does NOT break scan/check-patches/diff-api (neither clean mods nor mods with numbered misses!)
            foreach (var cmd in new[] { "scan", "check-patches", "diff-api" })
            {
                using var stdout = new StringWriter();
                using var stderr = new StringWriter();
                var exit = CliRunner.Run(
                    [cmd, cleanModDll, "--format", "json"],
                    stdout,
                    stderr,
                    key => brokenSpt4Env.GetValueOrDefault(key));
                Assert.Equal(0, exit);
                Assert.Empty(stderr.ToString());
            }

            var oldAcsBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Assembly-CSharp",
                "namespace EFT { public class LocalGame { public void Start() { } public void method_7(int x) { } } }");
            var harmonyBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "0Harmony",
                """
                using System;
                namespace HarmonyLib
                {
                    [AttributeUsage(AttributeTargets.Class)]
                    public sealed class HarmonyPatch : Attribute { public HarmonyPatch(Type t, string m) { } }
                    [AttributeUsage(AttributeTargets.Method)]
                    public sealed class HarmonyPrefix : Attribute { }
                }
                """);
            var numberedMissModDll = SyntheticAssemblyCompiler.WriteAssembly(
                modDir,
                "NumberedMissMod",
                """
                using EFT;
                using HarmonyLib;
                namespace NumberedMissMod;

                [HarmonyPatch(typeof(LocalGame), "method_7")]
                public static class PatchMethod7
                {
                    [HarmonyPrefix]
                    public static void Prefix(LocalGame g) => g.method_7(1);
                }
                """,
                [oldAcsBytes, harmonyBytes]);

            foreach (var cmd in new[] { "scan", "check-patches", "diff-api" })
            {
                using var stdout = new StringWriter();
                using var stderr = new StringWriter();
                var exit = CliRunner.Run(
                    [cmd, numberedMissModDll, "--format", "json"],
                    stdout,
                    stderr,
                    key => brokenSpt4Env.GetValueOrDefault(key));
                Assert.Equal(1, exit);
                Assert.Empty(stderr.ToString());
                using var doc = JsonDocument.Parse(stdout.ToString());
                var diags = doc.RootElement.GetProperty("diagnostics").EnumerateArray().ToArray();
                Assert.Contains(diags, d => d.GetProperty("targetMember").GetString() == "method_7");
                Assert.All(diags, d =>
                {
                    var fix = d.GetProperty("recommendedFix").GetString() ?? string.Empty;
                    Assert.DoesNotContain("Likely SPT 5.0 match", fix, StringComparison.Ordinal);
                });
            }

            // 5. EnsureOutputDoesNotOverlapInput blocks -o and --sarif inside explicit --spt4-dir on scan/check-patches/diff-api
            foreach (var cmd in new[] { "scan", "check-patches", "diff-api" })
            {
                var badOut = Path.Combine(spt4Dir, $"{cmd}-report.md");
                using (var stdout = new StringWriter())
                using (var stderr = new StringWriter())
                {
                    var exit = CliRunner.Run(
                        [cmd, cleanModDll, "--spt5-dir", spt5Dir, "--spt4-dir", spt4Dir, "-o", badOut],
                        stdout,
                        stderr,
                        getEnvironmentVariable: static _ => null);
                    Assert.Equal(2, exit);
                    Assert.Contains("--spt4-dir", stderr.ToString(), StringComparison.Ordinal);
                    Assert.False(File.Exists(badOut));
                }

                var badSarif = Path.Combine(spt4Dir, $"{cmd}-out.sarif");
                using (var stdout = new StringWriter())
                using (var stderr = new StringWriter())
                {
                    var exit = CliRunner.Run(
                        [cmd, cleanModDll, "--spt5-dir", spt5Dir, "--spt4-dir", spt4Dir, "--sarif", badSarif],
                        stdout,
                        stderr,
                        getEnvironmentVariable: static _ => null);
                    Assert.Equal(2, exit);
                    Assert.Contains("--spt4-dir", stderr.ToString(), StringComparison.Ordinal);
                    Assert.False(File.Exists(badSarif));
                }
            }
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
    public void HermeticEnvironmentFallback_ResolvesSpt5DirAndSpt4Dir_OverridesViaFlags_AndNeverBreaksScanWhenSpt4DirIsSet()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_wave8_env_{Guid.NewGuid():N}");
        try
        {
            var spt4Dir = Path.Combine(tempRoot, "spt4");
            var spt5Dir = Path.Combine(tempRoot, "spt5");
            var spt5Interop = Path.Combine(spt5Dir, "BepInEx", "interop");
            var overrideSpt5Dir = Path.Combine(tempRoot, "spt5_override");
            var overrideSpt5Interop = Path.Combine(overrideSpt5Dir, "BepInEx", "interop");
            var modDir = Path.Combine(tempRoot, "mod");
            Directory.CreateDirectory(spt4Dir);
            Directory.CreateDirectory(spt5Interop);
            Directory.CreateDirectory(overrideSpt5Interop);
            Directory.CreateDirectory(modDir);

            SyntheticAssemblyCompiler.WriteAssembly(
                spt4Dir,
                "Assembly-CSharp",
                """
                namespace EFT
                {
                    public class LocalGame
                    {
                        public void StartRaid() { }
                        public void method_1(int x) { }
                        public void EndRaid() { }
                    }
                }
                """);

            var spt5Bytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Assembly-CSharp",
                """
                using System;
                namespace EFT
                {
                    public class LocalGame
                    {
                        private static readonly IntPtr NativeMethodInfoPtr_Stub = new IntPtr(1);
                        public void StartRaid() { _ = NativeMethodInfoPtr_Stub; }
                        public void TickRaidTimer(int x) { _ = NativeMethodInfoPtr_Stub; }
                        public void EndRaid() { _ = NativeMethodInfoPtr_Stub; }
                    }
                }
                """);
            File.WriteAllBytes(Path.Combine(spt5Interop, "Assembly-CSharp.dll"), spt5Bytes);
            File.WriteAllBytes(Path.Combine(overrideSpt5Interop, "Assembly-CSharp.dll"), spt5Bytes);

            var modDll = SyntheticAssemblyCompiler.WriteAssembly(
                modDir,
                "CleanMod",
                "namespace CleanMod { public sealed class Ok { public int Run() => 1; } }");

            var bothEnv = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
            {
                ["SPT4_DIR"] = spt4Dir,
                ["SPT5_DIR"] = spt5Dir,
            };
            Func<string, string?> getBothEnv = key => bothEnv.GetValueOrDefault(key);

            // 1. diff-api succeeds without --spt5-dir when SPT5_DIR is provided via hermetic delegate, EVEN with SPT4_DIR also set!
            using (var stdout = new StringWriter())
            using (var stderr = new StringWriter())
            {
                var exit = CliRunner.Run(["diff-api", modDll, "--format", "json"], stdout, stderr, getBothEnv);
                Assert.Equal(0, exit);
                Assert.Empty(stderr.ToString());
                using var doc = JsonDocument.Parse(stdout.ToString());
                Assert.True(doc.RootElement.GetProperty("capabilities").GetProperty("interopAssembliesLoaded").GetBoolean());
            }

            // 2. scan, check-patches, and explain do NOT fail with '--spt4-dir is not supported' when SPT4_DIR is present in env
            using (var stdout = new StringWriter())
            using (var stderr = new StringWriter())
            {
                var exit = CliRunner.Run(["scan", modDll, "--format", "json"], stdout, stderr, getBothEnv);
                Assert.Equal(0, exit);
                Assert.Empty(stderr.ToString());
            }

            // 3. map-symbols uses both SPT4_DIR and SPT5_DIR from hermetic delegate without CLI flags
            using (var stdout = new StringWriter())
            using (var stderr = new StringWriter())
            {
                var exit = CliRunner.Run(["map-symbols", "EFT.LocalGame.method_1", "--format", "json"], stdout, stderr, getBothEnv);
                Assert.Equal(0, exit);
                Assert.Empty(stderr.ToString());
                using var doc = JsonDocument.Parse(stdout.ToString());
                Assert.Equal("TickRaidTimer", doc.RootElement.GetProperty("entries")[0].GetProperty("bestMatch").GetProperty("targetMethod").GetString());
            }

            // 4. Explicit --spt5-dir overrides a broken SPT5_DIR in env
            var brokenEnv = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
            {
                ["SPT5_DIR"] = Path.Combine(tempRoot, "does_not_exist"),
            };
            using (var stdout = new StringWriter())
            using (var stderr = new StringWriter())
            {
                var exit = CliRunner.Run(
                    ["diff-api", modDll, "--spt5-dir", overrideSpt5Dir, "--format", "json"],
                    stdout,
                    stderr,
                    key => brokenEnv.GetValueOrDefault(key));
                Assert.Equal(0, exit);
                Assert.Empty(stderr.ToString());
            }

            // 5. Broken SPT5_DIR without explicit override fails loudly with exit 2
            using (var stdout = new StringWriter())
            using (var stderr = new StringWriter())
            {
                var exit = CliRunner.Run(
                    ["diff-api", modDll, "--format", "json"],
                    stdout,
                    stderr,
                    key => brokenEnv.GetValueOrDefault(key));
                Assert.Equal(2, exit);
                Assert.Contains("does_not_exist", stderr.ToString(), StringComparison.Ordinal);
            }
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
    public void EnsureOutputDoesNotOverlapInput_BlocksInputSptDirsJunctionsAndSourceArtifacts_WhileSinglePassOutAndSarifSucceed()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_wave8_overlap_{Guid.NewGuid():N}");
        try
        {
            var spt5Dir = Path.Combine(tempRoot, "spt5");
            var spt5Interop = Path.Combine(spt5Dir, "BepInEx", "interop");
            var repoDir = Path.Combine(tempRoot, "mod_repo");
            var reportsDir = Path.Combine(tempRoot, "reports");
            Directory.CreateDirectory(spt5Interop);
            Directory.CreateDirectory(repoDir);
            Directory.CreateDirectory(reportsDir);

            var spt5Bytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Assembly-CSharp",
                "namespace EFT { public class Player { } }");
            File.WriteAllBytes(Path.Combine(spt5Interop, "Assembly-CSharp.dll"), spt5Bytes);

            var csprojPath = Path.Combine(repoDir, "OverlapMod.csproj");
            var csprojContent = """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>netstandard2.1</TargetFramework>
                  </PropertyGroup>
                </Project>
                """;
            File.WriteAllText(csprojPath, csprojContent);
            var csFilePath = Path.Combine(repoDir, "Plugin.cs");
            File.WriteAllText(csFilePath, "namespace OverlapMod; public sealed class Plugin { }");

            // 1. Reject overwriting exact input file, writing inside input directory, writing inside --spt5-dir (flag or env),
            //    writing over source/manifest/binary extensions, directory output path, and colliding -o == --sarif
            string[][] blockedCases =
            [
                ["scan", csprojPath, "--spt5-dir", spt5Dir, "-o", csprojPath],
                ["scan", csprojPath, "--spt5-dir", spt5Dir, "-o", csFilePath],
                ["scan", csprojPath, "--spt5-dir", spt5Dir, "-o", Path.Combine(repoDir, "README.md")],
                ["scan", csprojPath, "--spt5-dir", spt5Dir, "-o", Path.Combine(reportsDir, "report.md:hidden")],
                ["scan", csprojPath, "--spt5-dir", spt5Dir, "-o", Path.Combine(reportsDir, "Fake.dll")],
                ["scan", csprojPath, "--spt5-dir", spt5Dir, "-o", Path.Combine(reportsDir, "nuget.config")],
                ["scan", repoDir, "--spt5-dir", spt5Dir, "-o", Path.Combine(repoDir, "report.md")],
                ["scan", repoDir, "--spt5-dir", spt5Dir, "--sarif", Path.Combine(repoDir, "nested", "out.sarif")],
                ["scan", repoDir, "--spt5-dir", spt5Dir, "-o", Path.Combine(repoDir, "..", "mod_repo", "report.md")],
                ["scan", csprojPath, "--spt5-dir", spt5Dir, "-o", Path.Combine(spt5Dir, "report.md")],
                ["scan", csprojPath, "--spt5-dir", spt5Dir, "--sarif", Path.Combine(spt5Interop, "out.sarif")],
                ["scan", csprojPath, "--spt5-dir", spt5Dir, "-o", reportsDir],
                ["scan", csprojPath, "--spt5-dir", spt5Dir, "-o", Path.Combine(reportsDir, "same.sarif"), "--sarif", Path.Combine(reportsDir, "same.sarif")],
            ];

            foreach (var args in blockedCases)
            {
                using var stdout = new StringWriter();
                using var stderr = new StringWriter();
                var code = CliRunner.Run(args, stdout, stderr, getEnvironmentVariable: static _ => null);
                Assert.True(code == 2, $"Expected exit 2 for [{string.Join(' ', args)}], got {code}.");
                Assert.Empty(stdout.ToString());
                Assert.NotEmpty(stderr.ToString());
            }

            // Also block overlap when SPT5_DIR or SPT4_DIR comes from environment variables, even on commands that do not consume that flag (e.g. scan vs SPT4_DIR, explain vs SPT5_DIR)
            var overlapSpt4Dir = Path.Combine(tempRoot, "spt4_env_protected");
            Directory.CreateDirectory(overlapSpt4Dir);
            Func<string, string?> getOverlapEnv = key =>
                string.Equals(key, "SPT5_DIR", StringComparison.OrdinalIgnoreCase) ? spt5Dir :
                string.Equals(key, "SPT4_DIR", StringComparison.OrdinalIgnoreCase) ? overlapSpt4Dir :
                null;

            foreach (var envBlockedArgs in new string[][]
                     {
                         ["scan", csprojPath, "-o", Path.Combine(spt5Dir, "from-env.md")],
                         ["scan", csprojPath, "-o", Path.Combine(overlapSpt4Dir, "into-spt4.md")],
                         ["explain", "-o", Path.Combine(spt5Dir, "rules-in-spt5.json")],
                         ["explain", "-o", Path.Combine(overlapSpt4Dir, "rules-in-spt4.txt")],
                     })
            {
                using var stdout = new StringWriter();
                using var stderr = new StringWriter();
                var code = CliRunner.Run(envBlockedArgs, stdout, stderr, getOverlapEnv);
                Assert.True(code == 2, $"Expected exit 2 for [{string.Join(' ', envBlockedArgs)}], got {code}.");
                Assert.NotEmpty(stderr.ToString());
            }

            // Optional symlink/junction test (if OS permits creating a directory symbolic link without elevation)
            var linkToSpt5 = Path.Combine(tempRoot, "spt5_link");
            var createdSymlink = false;
            try
            {
                Directory.CreateSymbolicLink(linkToSpt5, spt5Dir);
                createdSymlink = Directory.Exists(linkToSpt5);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Windows without Developer Mode may disallow unprivileged symlinks
            }

            if (createdSymlink)
            {
                using var stdout = new StringWriter();
                using var stderr = new StringWriter();
                var code = CliRunner.Run(
                    ["scan", csprojPath, "--spt5-dir", spt5Dir, "-o", Path.Combine(linkToSpt5, "uncreated_sub", "sneaky.md")],
                    stdout,
                    stderr,
                    getEnvironmentVariable: static _ => null);
                Assert.Equal(2, code);
                Assert.False(File.Exists(Path.Combine(spt5Dir, "uncreated_sub", "sneaky.md")));

                // Symmetric symlink check: --spt5-dir passed via symlink while -o targets the real underlying directory
                using var stdoutRev = new StringWriter();
                using var stderrRev = new StringWriter();
                var codeRev = CliRunner.Run(
                    ["scan", csprojPath, "--spt5-dir", linkToSpt5, "-o", Path.Combine(spt5Dir, "BepInEx", "sneaky2.md")],
                    stdoutRev,
                    stderrRev,
                    getEnvironmentVariable: static _ => null);
                Assert.Equal(2, codeRev);
                Assert.False(File.Exists(Path.Combine(spt5Dir, "BepInEx", "sneaky2.md")));

                // Dangling file symlink check: reports/dangling.md -> mod_repo/Injected.cs (non-existent target!)
                var danglingLink = Path.Combine(reportsDir, "dangling.md");
                var injectedTarget = Path.Combine(repoDir, "Injected.cs");
                File.CreateSymbolicLink(danglingLink, injectedTarget);
                using var stdoutDang = new StringWriter();
                using var stderrDang = new StringWriter();
                var codeDang = CliRunner.Run(
                    ["scan", csprojPath, "--spt5-dir", spt5Dir, "-o", danglingLink],
                    stdoutDang,
                    stderrDang,
                    getEnvironmentVariable: static _ => null);
                Assert.Equal(2, codeDang);
                Assert.False(File.Exists(injectedTarget));
                File.Delete(danglingLink);
            }

            // Verify input file was completely untouched by blocked runs
            Assert.Equal(csprojContent, File.ReadAllText(csprojPath));

            // 2. Valid single-pass -o report.md + --sarif results.sarif writes UTF-8 without BOM and prints concise receipt
            var mdOut = Path.Combine(reportsDir, "porting-report.md");
            var sarifOut = Path.Combine(reportsDir, "porting-report.sarif");
            using (var stdout = new StringWriter())
            using (var stderr = new StringWriter())
            {
                var code = CliRunner.Run(
                    ["scan", csprojPath, "--spt5-dir", spt5Dir, "-o", mdOut, "--sarif", sarifOut, "--fail-on", "error"],
                    stdout,
                    stderr,
                    getEnvironmentVariable: static _ => null);
                // netstandard2.1 triggers TARGET_FRAMEWORK_MISMATCH (Error) -> exit 1
                Assert.Equal(1, code);
                Assert.Empty(stderr.ToString());
                Assert.Contains("Wrote Markdown report", stdout.ToString(), StringComparison.Ordinal);
                Assert.Contains("Wrote SARIF 2.1.0 report", stdout.ToString(), StringComparison.Ordinal);
                Assert.Contains("Status:", stdout.ToString(), StringComparison.Ordinal);
            }

            var mdBytes = File.ReadAllBytes(mdOut);
            Assert.False(mdBytes.AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }), "Markdown file must not contain UTF-8 BOM.");
            Assert.Contains(RuleIds.TargetFrameworkMismatch, Encoding.UTF8.GetString(mdBytes), StringComparison.Ordinal);

            var sarifBytes = File.ReadAllBytes(sarifOut);
            Assert.False(sarifBytes.AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }), "SARIF file must not contain UTF-8 BOM.");
            using (var sarifDoc = JsonDocument.Parse(sarifBytes))
            {
                Assert.Equal("2.1.0", sarifDoc.RootElement.GetProperty("version").GetString());
            }

            // 3. --format json --sarif sidecar.sarif (without -o) keeps stdout pure parseable JSON!
            var sidecarSarif = Path.Combine(reportsDir, "sidecar.sarif");
            using (var stdout = new StringWriter())
            using (var stderr = new StringWriter())
            {
                var code = CliRunner.Run(
                    ["scan", csprojPath, "--spt5-dir", spt5Dir, "--format", "json", "--sarif", sidecarSarif, "--fail-on", "none"],
                    stdout,
                    stderr,
                    getEnvironmentVariable: static _ => null);
                Assert.Equal(0, code);
                Assert.Empty(stderr.ToString());
                using var jsonDoc = JsonDocument.Parse(stdout.ToString());
                Assert.Equal(1, jsonDoc.RootElement.GetProperty("schemaVersion").GetInt32());
                Assert.True(File.Exists(sidecarSarif));
            }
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
    public void Slicing_Certainty_Rule_AndLimitZero_PreserveSummaryCounts_PriorityOrder_AndFailOnTruth()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_wave8_slice_{Guid.NewGuid():N}");
        try
        {
            var spt5Dir = Path.Combine(tempRoot, "spt5");
            var spt5Interop = Path.Combine(spt5Dir, "BepInEx", "interop");
            var repoDir = Path.Combine(tempRoot, "mod_repo");
            var projDir = Path.Combine(repoDir, "SliceMod");
            var binDir = Path.Combine(projDir, "bin", "Release", "net10.0");
            Directory.CreateDirectory(spt5Interop);
            Directory.CreateDirectory(binDir);

            var spt5Bytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Assembly-CSharp",
                """
                using System;
                namespace Il2CppInterop.Common.Attributes
                {
                    [AttributeUsage(AttributeTargets.Method)]
                    public sealed class InlinedIntoAttribute : Attribute
                    {
                        public InlinedIntoAttribute(string[] callers, int count, int directCalls, string? forwardsTo) { }
                    }
                }
                namespace Il2CppInterop.Runtime.InteropTypes
                {
                    public class Il2CppObjectBase { public Il2CppObjectBase(IntPtr p) { } }
                }
                namespace EFT
                {
                    using Il2CppInterop.Common.Attributes;
                    using Il2CppInterop.Runtime.InteropTypes;
                    public class Player : Il2CppObjectBase
                    {
                        private static readonly IntPtr NativeMethodInfoPtr_Stub = new IntPtr(1);
                        public Player(IntPtr p) : base(p) { }
                        [InlinedInto(new[] { "EFT.Player.Update()" }, 1, 0, null)]
                        public void InlinedJump() { _ = NativeMethodInfoPtr_Stub; }
                    }
                }
                """);
            File.WriteAllBytes(Path.Combine(spt5Interop, "Assembly-CSharp.dll"), spt5Bytes);

            var harmonyBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "0Harmony",
                """
                using System;
                namespace HarmonyLib
                {
                    [AttributeUsage(AttributeTargets.Class)]
                    public sealed class HarmonyPatch : Attribute { public HarmonyPatch(Type t, string m) { } }
                    [AttributeUsage(AttributeTargets.Method)]
                    public sealed class HarmonyPrefix : Attribute { }
                }
                """);

            var oldAcsBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Assembly-CSharp",
                """
                namespace EFT
                {
                    public class Player
                    {
                        public void InlinedJump() { }
                        public void RemovedMethod1() { }
                        public void RemovedMethod2() { }
                    }
                }
                """);

            // Project omits nuget.config (NUGET_SOURCE_MAPPING Warning/ConfirmedTrap), has SERVER_PACKAGE_TRAP (Error/ConfirmedTrap),
            // SPTIL008 (Warning/ConfirmedTrap), and 2 MISSING_MEMBER hits (Error/ApiDiffHandoff)
            var csprojPath = Path.Combine(projDir, "SliceMod.csproj");
            File.WriteAllText(
                csprojPath,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="BepInEx.Unity.IL2CPP" Version="6.0.0-be.*" />
                    <PackageReference Include="SPTushonka.Reflection" Version="5.0.0-pre.*" />
                  </ItemGroup>
                </Project>
                """);

            SyntheticAssemblyCompiler.WriteAssembly(
                binDir,
                "SliceMod",
                """
                using EFT;
                using HarmonyLib;
                namespace SliceMod;

                [HarmonyPatch(typeof(Player), nameof(Player.InlinedJump))]
                public static class JumpPatch
                {
                    [HarmonyPrefix]
                    public static void Prefix(Player p)
                    {
                        p.RemovedMethod1();
                        p.RemovedMethod2();
                    }
                }
                """,
                [oldAcsBytes, harmonyBytes]);

            // 1. --limit 0 (summary-only): returns 0 rows, preserves full totalDiagnostics & counts, and exits 1 under --fail-on error!
            int baselineTotal;
            int baselineErrors;
            int baselineTraps;
            using (var stdout = new StringWriter())
            using (var stderr = new StringWriter())
            {
                var exit = CliRunner.Run(
                    ["scan", csprojPath, "--spt5-dir", spt5Dir, "--format", "json", "--limit", "0", "--fail-on", "error"],
                    stdout,
                    stderr,
                    getEnvironmentVariable: static _ => null);
                Assert.Equal(1, exit);
                Assert.Empty(stderr.ToString());

                using var doc = JsonDocument.Parse(stdout.ToString());
                var summary = doc.RootElement.GetProperty("summary");
                baselineTotal = summary.GetProperty("totalDiagnostics").GetInt32();
                baselineErrors = summary.GetProperty("errorCount").GetInt32();
                baselineTraps = summary.GetProperty("confirmedTrapCount").GetInt32();

                Assert.True(baselineTotal >= 5);
                Assert.True(baselineErrors >= 3);
                Assert.True(baselineTraps >= 3);
                Assert.Equal(0, summary.GetProperty("returnedDiagnostics").GetInt32());
                Assert.Equal(baselineTotal, summary.GetProperty("omittedDiagnostics").GetInt32());
                Assert.Empty(doc.RootElement.GetProperty("diagnostics").EnumerateArray());
            }

            // 2. --limit 1 without --certainty returns the highest-priority ConfirmedTrap Error first (SERVER_PACKAGE_TRAP)
            using (var stdout = new StringWriter())
            using (var stderr = new StringWriter())
            {
                var exit = CliRunner.Run(
                    ["scan", csprojPath, "--spt5-dir", spt5Dir, "--format", "json", "--limit", "1", "--fail-on", "none"],
                    stdout,
                    stderr,
                    getEnvironmentVariable: static _ => null);
                Assert.Equal(0, exit);

                using var doc = JsonDocument.Parse(stdout.ToString());
                var summary = doc.RootElement.GetProperty("summary");
                Assert.Equal(baselineTotal, summary.GetProperty("totalDiagnostics").GetInt32());
                Assert.Equal(1, summary.GetProperty("returnedDiagnostics").GetInt32());
                Assert.Equal(baselineTotal - 1, summary.GetProperty("omittedDiagnostics").GetInt32());

                var single = Assert.Single(doc.RootElement.GetProperty("diagnostics").EnumerateArray());
                Assert.Equal("ConfirmedTrap", single.GetProperty("certainty").GetString());
                Assert.Equal("Error", single.GetProperty("severity").GetString());
                Assert.Equal(RuleIds.ServerPackageTrap, single.GetProperty("ruleId").GetString());
            }

            // 3. --certainty ConfirmedTrap --limit 2 filters out ApiDiffHandoff, keeps full ConfirmedTrap summary counts, and returns 2 items
            using (var stdout = new StringWriter())
            using (var stderr = new StringWriter())
            {
                var exit = CliRunner.Run(
                    ["scan", csprojPath, "--spt5-dir", spt5Dir, "--format", "json", "--certainty", "ConfirmedTrap", "--limit", "2", "--fail-on", "error"],
                    stdout,
                    stderr,
                    getEnvironmentVariable: static _ => null);
                Assert.Equal(1, exit);

                using var doc = JsonDocument.Parse(stdout.ToString());
                var summary = doc.RootElement.GetProperty("summary");
                Assert.Equal(baselineTraps, summary.GetProperty("totalDiagnostics").GetInt32());
                Assert.Equal(baselineTraps, summary.GetProperty("confirmedTrapCount").GetInt32());
                Assert.Equal(0, summary.GetProperty("apiDiffHandoffCount").GetInt32());
                Assert.Equal(2, summary.GetProperty("returnedDiagnostics").GetInt32());
                Assert.Equal(baselineTraps - 2, summary.GetProperty("omittedDiagnostics").GetInt32());
            }

            // 4. --rule sptil008 (Warning-only rule): --fail-on error exits 0 while --fail-on warn exits 1 even under --limit 0!
            using (var stdoutErr = new StringWriter())
            using (var stderrErr = new StringWriter())
            {
                var exitErr = CliRunner.Run(
                    ["scan", csprojPath, "--spt5-dir", spt5Dir, "--format", "json", "--rule", "sptil008", "--limit", "0", "--fail-on", "error"],
                    stdoutErr,
                    stderrErr,
                    getEnvironmentVariable: static _ => null);
                Assert.Equal(0, exitErr);
            }

            using (var stdoutWarn = new StringWriter())
            using (var stderrWarn = new StringWriter())
            {
                var exitWarn = CliRunner.Run(
                    ["scan", csprojPath, "--spt5-dir", spt5Dir, "--format", "json", "--rule", "sptil008", "--limit", "0", "--fail-on", "warn"],
                    stdoutWarn,
                    stderrWarn,
                    getEnvironmentVariable: static _ => null);
                Assert.Equal(1, exitWarn);
            }

            // 5. --limit 0 in Text and Markdown modes never claims "No diagnostics reported." when diagnostics were omitted,
            //    and preserves UNBUILT_PROJECT_ASSEMBLY 'dotnet build' Next: guidance even when Diagnostics array is empty!
            using (var stdoutTextZero = new StringWriter())
            using (var stderrTextZero = new StringWriter())
            {
                var exitTextZero = CliRunner.Run(
                    ["scan", csprojPath, "--spt5-dir", spt5Dir, "--format", "text", "--limit", "0", "--fail-on", "error"],
                    stdoutTextZero,
                    stderrTextZero,
                    getEnvironmentVariable: static _ => null);
                Assert.Equal(1, exitTextZero);
                var renderedTextZero = stdoutTextZero.ToString();
                Assert.DoesNotContain("No diagnostics reported.", renderedTextZero, StringComparison.Ordinal);
                Assert.Contains("--limit 0", renderedTextZero, StringComparison.Ordinal);
                Assert.Contains("ACTION REQUIRED", renderedTextZero, StringComparison.Ordinal);
            }

            var unbuiltDir = Path.Combine(tempRoot, "unbuilt_clean_repo");
            var outDir = Path.Combine(tempRoot, "limit0_reports");
            Directory.CreateDirectory(unbuiltDir);
            Directory.CreateDirectory(outDir);
            File.WriteAllText(
                Path.Combine(unbuiltDir, "nuget.config"),
                """
                <configuration>
                  <packageSources>
                    <add key="NuGet" value="https://api.nuget.org/v3/index.json" />
                    <add key="SP-Tushonka" value="https://nuget.sp-tushonka.com/v3/index.json" />
                  </packageSources>
                  <packageSourceMapping>
                    <packageSource key="SP-Tushonka">
                      <package pattern="BepInEx.*" />
                      <package pattern="Il2CppInterop.*" />
                      <package pattern="UnityEngine.Modules.IL2CPP" />
                      <package pattern="EscapeFromTushonka.*" />
                      <package pattern="SPTushonka.*" />
                    </packageSource>
                    <packageSource key="NuGet">
                      <package pattern="*" />
                    </packageSource>
                  </packageSourceMapping>
                </configuration>
                """);
            var unbuiltCsproj = Path.Combine(unbuiltDir, "UnbuiltClean.csproj");
            File.WriteAllText(
                unbuiltCsproj,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="BepInEx.Unity.IL2CPP" Version="6.0.0-be.*" />
                    <PackageReference Include="SPTushonka.Modules" Version="5.0.0-pre.*" />
                  </ItemGroup>
                </Project>
                """);

            var unbuiltMdOut = Path.Combine(outDir, "unbuilt-limit0.md");
            using (var stdoutUnbuilt = new StringWriter())
            using (var stderrUnbuilt = new StringWriter())
            {
                var exitUnbuilt = CliRunner.Run(
                    ["scan", unbuiltCsproj, "--spt5-dir", spt5Dir, "--limit", "0", "-o", unbuiltMdOut],
                    stdoutUnbuilt,
                    stderrUnbuilt,
                    getEnvironmentVariable: static _ => null);
                Assert.Equal(0, exitUnbuilt);
                Assert.Contains("dotnet build", stdoutUnbuilt.ToString(), StringComparison.Ordinal);

                var mdContent = File.ReadAllText(unbuiltMdOut);
                Assert.DoesNotContain("No diagnostics reported.", mdContent, StringComparison.Ordinal);
                Assert.Contains("--limit 0", mdContent, StringComparison.Ordinal);
                Assert.Contains("dotnet build", mdContent, StringComparison.Ordinal);
            }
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
    public void DirectoryDllScan_SkipsNativeNonEcma335CompanionDlls_WhileSingleNativeDllAndNativeOnlyDirFailLoudly()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_slice_filtered_clean_{Guid.NewGuid():N}");
        try
        {
            var mixedDir = Path.Combine(tempRoot, "mixed_plugin");
            var nativeOnlyDir = Path.Combine(tempRoot, "native_only");
            Directory.CreateDirectory(mixedDir);
            Directory.CreateDirectory(nativeOnlyDir);

            SyntheticAssemblyCompiler.WriteAssembly(
                mixedDir,
                "ODT.EngineFixes",
                "namespace ODT { public sealed class ManagedPlugin { public int Ping() => 42; } }");

            var nativePeBytes = CreateMinimalNativePe64WithoutClrMetadata();
            var mixedNativeDll = Path.Combine(mixedDir, "EngineFixesNative.dll");
            var loneNativeDll = Path.Combine(nativeOnlyDir, "EngineFixesNative.dll");
            File.WriteAllBytes(mixedNativeDll, nativePeBytes);
            File.WriteAllBytes(loneNativeDll, nativePeBytes);

            // 1. Directory check-patches and scan succeed on mixedDir, scanning only ODT.EngineFixes.dll and skipping EngineFixesNative.dll
            foreach (var cmd in new[] { "check-patches", "scan" })
            {
                using var stdout = new StringWriter();
                using var stderr = new StringWriter();
                var exit = CliRunner.Run([cmd, mixedDir, "--format", "json"], stdout, stderr, getEnvironmentVariable: static _ => null);
                Assert.Equal(0, exit);
                Assert.Empty(stderr.ToString());
                using var doc = JsonDocument.Parse(stdout.ToString());
                var scanned = doc.RootElement.GetProperty("scannedAssemblies").EnumerateArray().Select(static e => e.GetString()!).ToArray();
                var singleScanned = Assert.Single(scanned);
                Assert.EndsWith("ODT.EngineFixes.dll", singleScanned, StringComparison.OrdinalIgnoreCase);
            }

            // 2. Explicit single-file native .dll fails loudly with exit 2
            foreach (var cmd in new[] { "check-patches", "scan" })
            {
                using var stdout = new StringWriter();
                using var stderr = new StringWriter();
                var exit = CliRunner.Run([cmd, mixedNativeDll, "--format", "json"], stdout, stderr, getEnvironmentVariable: static _ => null);
                Assert.Equal(2, exit);
                Assert.NotEmpty(stderr.ToString());
            }

            // 3. Directory containing ONLY native non-ECMA-335 .dlls fails loudly with exit 2
            foreach (var cmd in new[] { "check-patches", "scan" })
            {
                using var stdout = new StringWriter();
                using var stderr = new StringWriter();
                var exit = CliRunner.Run([cmd, nativeOnlyDir, "--format", "json"], stdout, stderr, getEnvironmentVariable: static _ => null);
                Assert.Equal(2, exit);
                Assert.NotEmpty(stderr.ToString());
            }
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
    public void ExplainCommand_ListsAll46Rules_ExplainsSingleRuleCaseInsensitively_AndRejectsUnknownRuleId()
    {
        // 1. explain (all rules) in JSON and Text
        using (var outAllJson = new StringWriter())
        using (var errAllJson = new StringWriter())
        {
            var exit = CliRunner.Run(["explain", "--format", "json"], outAllJson, errAllJson, getEnvironmentVariable: static _ => null);
            Assert.Equal(0, exit);
            Assert.Empty(errAllJson.ToString());

            using var doc = JsonDocument.Parse(outAllJson.ToString());
            Assert.Equal(SchemaConstants.CurrentSchemaVersion, doc.RootElement.GetProperty("schemaVersion").GetInt32());
            Assert.Equal("explain", doc.RootElement.GetProperty("command").GetString());
            Assert.Equal(53, doc.RootElement.GetProperty("totalRules").GetInt32());
            var rules = doc.RootElement.GetProperty("rules").EnumerateArray().ToArray();
            Assert.Equal(53, rules.Length);
            Assert.All(rules, static r =>
            {
                Assert.False(string.IsNullOrWhiteSpace(r.GetProperty("id").GetString()));
                Assert.False(string.IsNullOrWhiteSpace(r.GetProperty("helpUri").GetString()));
                Assert.False(string.IsNullOrWhiteSpace(r.GetProperty("recommendedFix").GetString()));
            });
        }

        using (var outAllText = new StringWriter())
        using (var errAllText = new StringWriter())
        {
            var exit = CliRunner.Run(["explain"], outAllText, errAllText, getEnvironmentVariable: static _ => null);
            Assert.Equal(0, exit);
            Assert.Contains("SPTIL001", outAllText.ToString(), StringComparison.Ordinal);
            Assert.Contains("SPTIL017", outAllText.ToString(), StringComparison.Ordinal);
            Assert.Contains("SPTIL018", outAllText.ToString(), StringComparison.Ordinal);
            Assert.Contains("SPTIL019", outAllText.ToString(), StringComparison.Ordinal);
            Assert.Contains("SPTIL020", outAllText.ToString(), StringComparison.Ordinal);
            Assert.Contains("SPTIL021", outAllText.ToString(), StringComparison.Ordinal);
            Assert.Contains("SPTIL026", outAllText.ToString(), StringComparison.Ordinal);
            Assert.Contains("SPTIL027", outAllText.ToString(), StringComparison.Ordinal);
            Assert.Contains("SPTIL028", outAllText.ToString(), StringComparison.Ordinal);
            Assert.Contains("SPTIL029", outAllText.ToString(), StringComparison.Ordinal);
            Assert.Contains("SPTIL030", outAllText.ToString(), StringComparison.Ordinal);
            Assert.Contains("SPTIL031", outAllText.ToString(), StringComparison.Ordinal);
            Assert.Contains("SPTIL032", outAllText.ToString(), StringComparison.Ordinal);
            Assert.Contains("SPTIL033", outAllText.ToString(), StringComparison.Ordinal);
            Assert.Contains("SPTIL034", outAllText.ToString(), StringComparison.Ordinal);
            Assert.Contains("SPTIL035", outAllText.ToString(), StringComparison.Ordinal);
            Assert.Contains("SPTIL037", outAllText.ToString(), StringComparison.Ordinal);
            Assert.Contains("INTEROP_ASSEMBLY_SHADOW", outAllText.ToString(), StringComparison.Ordinal);
            Assert.Contains("SPTIL022", outAllText.ToString(), StringComparison.Ordinal);
            Assert.Contains("SPTIL023", outAllText.ToString(), StringComparison.Ordinal);
            Assert.Contains("SPTIL024", outAllText.ToString(), StringComparison.Ordinal);
            Assert.Contains("SPTIL025", outAllText.ToString(), StringComparison.Ordinal);
            Assert.Contains("TARGET_FRAMEWORK_MISMATCH", outAllText.ToString(), StringComparison.Ordinal);
        }

        // 2. explain <ruleId> (case-insensitive) in Text and JSON
        using (var outOneText = new StringWriter())
        using (var errOneText = new StringWriter())
        {
            var exit = CliRunner.Run(["explain", "sptil015"], outOneText, errOneText, getEnvironmentVariable: static _ => null);
            Assert.Equal(0, exit);
            var text = outOneText.ToString();
            Assert.Contains("SPTIL015", text, StringComparison.Ordinal);
            Assert.Contains("docs/RULES.md#sptil015", text, StringComparison.Ordinal);
            Assert.Contains("Before:", text, StringComparison.Ordinal);
            Assert.Contains("After:", text, StringComparison.Ordinal);
        }

        using (var outOneJson = new StringWriter())
        using (var errOneJson = new StringWriter())
        {
            var exit = CliRunner.Run(["explain", "target_framework_mismatch", "--format", "json"], outOneJson, errOneJson, getEnvironmentVariable: static _ => null);
            Assert.Equal(0, exit);
            using var doc = JsonDocument.Parse(outOneJson.ToString());
            Assert.Equal(1, doc.RootElement.GetProperty("totalRules").GetInt32());
            Assert.Equal("TARGET_FRAMEWORK_MISMATCH", doc.RootElement.GetProperty("rules")[0].GetProperty("id").GetString());
        }

        using (var outSptil021 = new StringWriter())
        using (var errSptil021 = new StringWriter())
        {
            var exit = CliRunner.Run(["explain", "SPTIL021"], outSptil021, errSptil021, getEnvironmentVariable: static _ => null);
            Assert.Equal(0, exit);
            var text = outSptil021.ToString();
            Assert.Contains("SPTIL021", text, StringComparison.Ordinal);
            Assert.Contains("docs/RULES.md#sptil021", text, StringComparison.Ordinal);
            Assert.Contains("Before:", text, StringComparison.Ordinal);
            Assert.Contains("After:", text, StringComparison.Ordinal);
        }

        using (var outSptil022 = new StringWriter())
        using (var errSptil022 = new StringWriter())
        {
            var exit = CliRunner.Run(["explain", "SPTIL022"], outSptil022, errSptil022, getEnvironmentVariable: static _ => null);
            Assert.Equal(0, exit);
            var text = outSptil022.ToString();
            Assert.Contains("SPTIL022", text, StringComparison.Ordinal);
            Assert.Contains("docs/RULES.md#sptil022", text, StringComparison.Ordinal);
            Assert.Contains("IL2CPPChainloader.Instance.Plugins", text, StringComparison.Ordinal);
            Assert.Contains("Before:", text, StringComparison.Ordinal);
            Assert.Contains("After:", text, StringComparison.Ordinal);
        }

        using (var outSptil023 = new StringWriter())
        using (var errSptil023 = new StringWriter())
        {
            var exit = CliRunner.Run(["explain", "SPTIL023"], outSptil023, errSptil023, getEnvironmentVariable: static _ => null);
            Assert.Equal(0, exit);
            var text = outSptil023.ToString();
            Assert.Contains("SPTIL023", text, StringComparison.Ordinal);
            Assert.Contains("docs/RULES.md#sptil023", text, StringComparison.Ordinal);
            Assert.Contains(".AsManaged()", text, StringComparison.Ordinal);
            Assert.Contains("Before:", text, StringComparison.Ordinal);
            Assert.Contains("After:", text, StringComparison.Ordinal);
        }

        using (var outSptil024 = new StringWriter())
        using (var errSptil024 = new StringWriter())
        {
            var exit = CliRunner.Run(["explain", "SPTIL024"], outSptil024, errSptil024, getEnvironmentVariable: static _ => null);
            Assert.Equal(0, exit);
            var text = outSptil024.ToString();
            Assert.Contains("SPTIL024", text, StringComparison.Ordinal);
            Assert.Contains("docs/RULES.md#sptil024", text, StringComparison.Ordinal);
            Assert.Contains("IEventSystemHandler", text, StringComparison.Ordinal);
            Assert.Contains("Before:", text, StringComparison.Ordinal);
            Assert.Contains("After:", text, StringComparison.Ordinal);
        }

        using (var outSptil025 = new StringWriter())
        using (var errSptil025 = new StringWriter())
        {
            var exit = CliRunner.Run(["explain", "SPTIL025"], outSptil025, errSptil025, getEnvironmentVariable: static _ => null);
            Assert.Equal(0, exit);
            var text = outSptil025.ToString();
            Assert.Contains("SPTIL025", text, StringComparison.Ordinal);
            Assert.Contains("docs/RULES.md#sptil025", text, StringComparison.Ordinal);
            Assert.Contains("EnumInjector.InjectEnumValues", text, StringComparison.Ordinal);
            Assert.Contains("Before:", text, StringComparison.Ordinal);
            Assert.Contains("After:", text, StringComparison.Ordinal);
        }

        // 3. explain <unknown> exits 2
        using (var outBad = new StringWriter())
        using (var errBad = new StringWriter())
        {
            var exit = CliRunner.Run(["explain", "SPTIL999"], outBad, errBad, getEnvironmentVariable: static _ => null);
            Assert.Equal(2, exit);
            Assert.Empty(outBad.ToString());
            Assert.Contains("SPTIL999", errBad.ToString(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void OutputPathValidation_TrimsWhitespace_BlocksSymlinkedManifestDir_AndExits2OnInvalidPaths()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "spt_cli_guard_regress_" + Guid.NewGuid().ToString("N"));
        var repoDir = Path.Combine(tempRoot, "mod_repo");
        var linksDir = Path.Combine(tempRoot, "links");
        var reportsDir = Path.Combine(tempRoot, "reports");
        Directory.CreateDirectory(repoDir);
        Directory.CreateDirectory(linksDir);
        Directory.CreateDirectory(reportsDir);

        try
        {
            var csprojPath = Path.Combine(repoDir, "GuardMod.csproj");
            File.WriteAllText(
                csprojPath,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                </Project>
                """);

            // 1. Padded --out / --sarif must be trimmed consistently for format inference, distinctness, and writing
            var sameSarif = Path.Combine(reportsDir, "dup.sarif");
            using (var stdout = new StringWriter())
            using (var stderr = new StringWriter())
            {
                var exit = CliRunner.Run(
                    ["scan", csprojPath, "-o", sameSarif, "--sarif", $"{sameSarif} "],
                    stdout,
                    stderr,
                    getEnvironmentVariable: static _ => null);
                Assert.Equal(2, exit);
                Assert.Contains("distinct", stderr.ToString(), StringComparison.OrdinalIgnoreCase);
            }

            var paddedJsonOut = Path.Combine(reportsDir, "padded.json");
            var parsedPadded = CliOptionsParser.Parse(
                ["scan", csprojPath, "-o", $" {paddedJsonOut} "],
                getEnvironmentVariable: static _ => null);
            var analyzePadded = Assert.IsType<AnalyzeCliCommand>(parsedPadded);
            Assert.Equal(paddedJsonOut, analyzePadded.OutputPath);
            Assert.Equal(ReportFormat.Json, analyzePadded.Format);

            // 2. Null-byte / invalid path must exit 2 cleanly (never throw unhandled ArgumentException)
            using (var stdout = new StringWriter())
            using (var stderr = new StringWriter())
            {
                var exit = CliRunner.Run(
                    ["scan", "bad\0path.csproj"],
                    stdout,
                    stderr,
                    getEnvironmentVariable: static _ => null);
                Assert.Equal(2, exit);
                Assert.NotEmpty(stderr.ToString());
            }

            using (var stdout = new StringWriter())
            using (var stderr = new StringWriter())
            {
                var exit = CliRunner.Run(
                    ["scan", csprojPath, "-o", Path.Combine(reportsDir, "ok.md"), "--sarif", "bad\0out.sarif"],
                    stdout,
                    stderr,
                    getEnvironmentVariable: static _ => null);
                Assert.Equal(2, exit);
                Assert.NotEmpty(stderr.ToString());
            }

            // 3. Symlinked manifest file must also protect canonical manifest directory
            var symlinkManifest = Path.Combine(linksDir, "LinkedGuardMod.csproj");
            var createdFileLink = false;
            try
            {
                File.CreateSymbolicLink(symlinkManifest, csprojPath);
                createdFileLink = File.Exists(symlinkManifest);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Unprivileged symlinks disabled on this Windows host
            }

            if (createdFileLink)
            {
                var sneakyInsideRepo = Path.Combine(repoDir, "sneaky-via-link.md");
                using var stdout = new StringWriter();
                using var stderr = new StringWriter();
                var exit = CliRunner.Run(
                    ["scan", symlinkManifest, "-o", sneakyInsideRepo],
                    stdout,
                    stderr,
                    getEnvironmentVariable: static _ => null);
                Assert.Equal(2, exit);
                Assert.False(File.Exists(sneakyInsideRepo));
            }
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
    public void InspectCommand_CliParsing_EnvFallback_TextAndJsonOutput_UnsupportedFlags_AndOutputOverlapGuards()
    {
        // 1. inspect --help and help inspect
        using (var outHelpFlag = new StringWriter())
        using (var errHelpFlag = new StringWriter())
        using (var outHelpCmd = new StringWriter())
        using (var errHelpCmd = new StringWriter())
        {
            Assert.Equal(0, CliRunner.Run(["inspect", "--help"], outHelpFlag, errHelpFlag, getEnvironmentVariable: static _ => null));
            Assert.Empty(errHelpFlag.ToString());
            Assert.Contains("inspect", outHelpFlag.ToString(), StringComparison.Ordinal);
            Assert.Contains("--limit", outHelpFlag.ToString(), StringComparison.Ordinal);
            Assert.Contains("--include-field-accessors", outHelpFlag.ToString(), StringComparison.Ordinal);
            Assert.Contains("Exit codes:", outHelpFlag.ToString(), StringComparison.Ordinal);

            Assert.Equal(0, CliRunner.Run(["help", "inspect"], outHelpCmd, errHelpCmd, getEnvironmentVariable: static _ => null));
            Assert.Empty(errHelpCmd.ToString());
            Assert.Equal(outHelpFlag.ToString(), outHelpCmd.ToString());
        }

        // 2. Unsupported flags & missing required args exit 2
        string[][] invalidInvocations =
        [
            ["inspect"],
            ["inspect", "EFT.Player"],
            ["inspect", "EFT.Player", "ExtraArg", "--spt5-dir", "C:\\spt5"],
            ["inspect", "EFT.Player", "--spt5-dir", "C:\\spt5", "--spt4-dir", "C:\\spt4"],
            ["inspect", "EFT.Player", "--spt5-dir", "C:\\spt5", "--certainty", "ConfirmedTrap"],
            ["inspect", "EFT.Player", "--spt5-dir", "C:\\spt5", "--rule", "SPTIL008"],
            ["inspect", "EFT.Player", "--spt5-dir", "C:\\spt5", "--limit", "-1"],
            ["inspect", "EFT.Player", "--spt5-dir", "C:\\spt5", "--limit", "abc"],
            ["inspect", "EFT.Player", "--spt5-dir", "C:\\spt5", "--limit"],
            ["inspect", "EFT.Player", "--spt5-dir", "C:\\spt5", "--include-field-accessors=true"],
            ["scan", "C:\\mod.dll", "--include-field-accessors"],
            ["map-symbols", "EFT.LocalGame.smethod_8", "--spt4-dir", "C:\\spt4", "--spt5-dir", "C:\\spt5", "--limit", "5"],
            ["explain", "--limit", "5"],
            ["inspect", "EFT.Player", "--spt5-dir", "C:\\spt5", "--sarif", "out.sarif"],
            ["inspect", "EFT.Player", "--spt5-dir", "C:\\spt5", "--full"],
            ["inspect", "EFT.Player", "--spt5-dir", "C:\\spt5", "--fail-on", "error"],
            ["inspect", "EFT.Player", "--spt5-dir", "C:\\spt5", "--format", "markdown"],
            ["inspect", "EFT.Player", "--spt5-dir", "C:\\spt5", "--format", "sarif"],
            ["inspect", "EFT.Player", "--spt5-dir", "C:\\spt5", "-o", "out.md"],
            ["inspect", "EFT.Player", "--spt5-dir", "C:\\spt5", "-o", "out.sarif"],
        ];

        foreach (var badArgs in invalidInvocations)
        {
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            var code = CliRunner.Run(badArgs, stdout, stderr, getEnvironmentVariable: static _ => null);
            Assert.True(code == 2, $"Expected exit 2 for [{string.Join(' ', badArgs)}], got {code}.");
            Assert.Empty(stdout.ToString());
            Assert.NotEmpty(stderr.ToString());
        }

        // 3. Format inference from -o .json / .txt, $env:SPT5_DIR fallback (ignoring stale $env:SPT4_DIR), and -o overlap guards
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_wave14_cli_{Guid.NewGuid():N}");
        try
        {
            var spt5Dir = Path.Combine(tempRoot, "spt5");
            var spt5Interop = Path.Combine(spt5Dir, "BepInEx", "interop");
            var spt4ProtectedDir = Path.Combine(tempRoot, "spt4_env");
            var reportsDir = Path.Combine(tempRoot, "reports");
            Directory.CreateDirectory(spt5Interop);
            Directory.CreateDirectory(spt4ProtectedDir);
            Directory.CreateDirectory(reportsDir);

            SyntheticAssemblyCompiler.WriteAssembly(
                spt5Interop,
                "Assembly-CSharp",
                """
                using System;
                namespace Il2CppInterop.Common.Attributes
                {
                    [AttributeUsage(AttributeTargets.Method)]
                    public sealed class InlinedIntoAttribute : Attribute
                    {
                        public InlinedIntoAttribute(string[] callers, int count, int directCalls, string? forwardsTo) { }
                    }
                }
                namespace Il2CppInterop.Runtime.InteropTypes
                {
                    public class Il2CppObjectBase { public Il2CppObjectBase(IntPtr p) { } }
                }
                namespace EFT
                {
                    using Il2CppInterop.Common.Attributes;
                    using Il2CppInterop.Runtime.InteropTypes;
                    public class AbstractGame : Il2CppObjectBase
                    {
                        private static readonly IntPtr NativeFieldInfoPtr_StatusField = new IntPtr(9);
                        private static readonly IntPtr NativeMethodInfoPtr_InRaid = new IntPtr(1);
                        private static readonly IntPtr NativeMethodInfoPtr_Stop = new IntPtr(2);
                        public AbstractGame(IntPtr p) : base(p) { }
                        public int StatusField
                        {
                            get { _ = NativeFieldInfoPtr_StatusField; return 1; }
                            set { _ = NativeFieldInfoPtr_StatusField; }
                        }
                        public void Stop(Il2CppSystem.Func<float, float> fn) { _ = NativeMethodInfoPtr_Stop; }
                        [InlinedInto(new[] { "EFT.AbstractGame.Stop(Func`2<System.Single, System.Single>)" }, 1, 0, null)]
                        public bool get_InRaid() { _ = NativeMethodInfoPtr_InRaid; return true; }
                    }
                }
                namespace Il2CppSystem
                {
                    public class Func<T, TResult> : Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase
                    {
                        public Func(IntPtr p) : base(p) { }
                    }
                }
                """);

            Func<string, string?> envWithBrokenSpt4 = key =>
                string.Equals(key, "SPT5_DIR", StringComparison.OrdinalIgnoreCase) ? spt5Dir :
                string.Equals(key, "SPT4_DIR", StringComparison.OrdinalIgnoreCase) ? Path.Combine(tempRoot, "nonexistent_spt4") :
                null;

            // Succeeds via $env:SPT5_DIR even when $env:SPT4_DIR points to a nonexistent path
            using (var stdout = new StringWriter())
            using (var stderr = new StringWriter())
            {
                var exit = CliRunner.Run(["inspect", "EFT.AbstractGame.get_InRaid", "--format", "json"], stdout, stderr, envWithBrokenSpt4);
                Assert.Equal(0, exit);
                Assert.Empty(stderr.ToString());
                using var doc = JsonDocument.Parse(stdout.ToString());
                Assert.Equal("inspect", doc.RootElement.GetProperty("command").GetString());
                Assert.True(doc.RootElement.GetProperty("found").GetBoolean());
            }

            // Guarded -o works cleanly even when <TypeOrMember> contains '<', '>', '`', and '()' characters!
            var jsonOut = Path.Combine(reportsDir, "inspect-stop.json");
            using (var stdout = new StringWriter())
            using (var stderr = new StringWriter())
            {
                var exit = CliRunner.Run(
                    ["inspect", "EFT.AbstractGame.Stop(Func`2<System.Single, System.Single>)", "--spt5-dir", spt5Dir, "-o", jsonOut],
                    stdout,
                    stderr,
                    getEnvironmentVariable: static _ => null);
                Assert.Equal(0, exit);
                Assert.Empty(stderr.ToString());
                Assert.Contains("Wrote JSON inspect report (1/1 method(s))", stdout.ToString(), StringComparison.Ordinal);
                Assert.True(File.Exists(jsonOut));
                using var doc = JsonDocument.Parse(File.ReadAllText(jsonOut));
                Assert.Equal("Stop", doc.RootElement.GetProperty("methods")[0].GetProperty("name").GetString());
            }

            // Whole-type inspect hides UnpatchableFieldAccessor by default, emits Check scope:, honors --limit & --include-field-accessors, and keeps Member field accessors visible
            using (var stdout = new StringWriter())
            using (var stderr = new StringWriter())
            {
                var exit = CliRunner.Run(
                    ["inspect", "EFT.AbstractGame", "--spt5-dir", spt5Dir, "--limit", "1", "--format", "json"],
                    stdout,
                    stderr,
                    getEnvironmentVariable: static _ => null);
                Assert.Equal(0, exit);
                Assert.Empty(stderr.ToString());
                using var doc = JsonDocument.Parse(stdout.ToString());
                var summary = doc.RootElement.GetProperty("summary");
                var total = summary.GetProperty("totalMethods").GetInt32();
                Assert.True(total >= 5);
                Assert.Equal(1, summary.GetProperty("returnedMethods").GetInt32());
                Assert.Equal(2, summary.GetProperty("omittedFieldAccessors").GetInt32());
                Assert.Equal(total - 2 - 1, summary.GetProperty("omittedByLimit").GetInt32());
                Assert.Equal(1, doc.RootElement.GetProperty("methods").GetArrayLength());
            }

            using (var stdout = new StringWriter())
            using (var stderr = new StringWriter())
            {
                var exit = CliRunner.Run(
                    ["inspect", "EFT.AbstractGame", "--spt5-dir", spt5Dir, "--include-field-accessors", "--format", "json"],
                    stdout,
                    stderr,
                    getEnvironmentVariable: static _ => null);
                Assert.Equal(0, exit);
                Assert.Empty(stderr.ToString());
                using var doc = JsonDocument.Parse(stdout.ToString());
                var summary = doc.RootElement.GetProperty("summary");
                Assert.Equal(summary.GetProperty("totalMethods").GetInt32(), summary.GetProperty("returnedMethods").GetInt32());
                Assert.Equal(0, summary.GetProperty("omittedFieldAccessors").GetInt32());
                Assert.Equal(0, summary.GetProperty("omittedByLimit").GetInt32());
            }

            using (var stdout = new StringWriter())
            using (var stderr = new StringWriter())
            {
                var exit = CliRunner.Run(
                    ["inspect", "EFT.AbstractGame", "--spt5-dir", spt5Dir, "--limit", "0"],
                    stdout,
                    stderr,
                    getEnvironmentVariable: static _ => null);
                Assert.Equal(0, exit);
                Assert.Empty(stderr.ToString());
                var text = stdout.ToString();
                Assert.Contains("Check scope:", text, StringComparison.Ordinal);
                Assert.DoesNotContain("Capabilities:", text, StringComparison.Ordinal);
                Assert.Contains("2 unpatchable field accessor(s) hidden by default", text, StringComparison.Ordinal);
                Assert.Contains("--limit 0", text, StringComparison.Ordinal);
            }

            using (var stdout = new StringWriter())
            using (var stderr = new StringWriter())
            {
                var exit = CliRunner.Run(
                    ["inspect", "EFT.AbstractGame.StatusField", "--spt5-dir", spt5Dir, "--format", "json"],
                    stdout,
                    stderr,
                    getEnvironmentVariable: static _ => null);
                Assert.Equal(0, exit);
                Assert.Empty(stderr.ToString());
                using var doc = JsonDocument.Parse(stdout.ToString());
                var summary = doc.RootElement.GetProperty("summary");
                Assert.Equal(2, summary.GetProperty("totalMethods").GetInt32());
                Assert.Equal(2, summary.GetProperty("returnedMethods").GetInt32());
                Assert.Equal(0, summary.GetProperty("omittedFieldAccessors").GetInt32());
                Assert.Equal(2, doc.RootElement.GetProperty("methods").GetArrayLength());
            }

            // Guarded -o rejects writing into --spt5-dir, $env:SPT5_DIR, $env:SPT4_DIR, or protected .cs / .dll paths
            Func<string, string?> envProtected = key =>
                string.Equals(key, "SPT5_DIR", StringComparison.OrdinalIgnoreCase) ? spt5Dir :
                string.Equals(key, "SPT4_DIR", StringComparison.OrdinalIgnoreCase) ? spt4ProtectedDir :
                null;

            string[][] blockedOutputs =
            [
                ["inspect", "EFT.AbstractGame", "-o", Path.Combine(spt5Dir, "inside-spt5.json")],
                ["inspect", "EFT.AbstractGame", "-o", Path.Combine(spt4ProtectedDir, "inside-spt4.json")],
                ["inspect", "EFT.AbstractGame", "-o", Path.Combine(reportsDir, "Bad.cs")],
                ["inspect", "EFT.AbstractGame", "-o", Path.Combine(reportsDir, "Bad.dll")],
                ["inspect", "EFT.AbstractGame", "--spt5-dir", Path.Combine(tempRoot, "missing_spt5")],
            ];

            foreach (var bad in blockedOutputs)
            {
                using var stdout = new StringWriter();
                using var stderr = new StringWriter();
                var exit = CliRunner.Run(bad, stdout, stderr, envProtected);
                Assert.Equal(2, exit);
                Assert.Empty(stdout.ToString());
                Assert.NotEmpty(stderr.ToString());
            }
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
    public void HumanUxDefaults_DotDefaultForScanAndCheckProject_PathLikeCommandHint_AndOverlapGuidance()
    {
        // 1. scan and check-project default to '.' when positional target is omitted
        var scanDefault = Assert.IsType<AnalyzeCliCommand>(
            CliOptionsParser.Parse(["scan"], static _ => null));
        Assert.Equal(".", scanDefault.Target);

        var scanWithFlagDefault = Assert.IsType<AnalyzeCliCommand>(
            CliOptionsParser.Parse(["scan", "--spt5-dir", @"D:\SPT5.0"], static _ => null));
        Assert.Equal(".", scanWithFlagDefault.Target);
        Assert.Equal(@"D:\SPT5.0", scanWithFlagDefault.Spt5Dir);

        var checkProjectDefault = Assert.IsType<AnalyzeCliCommand>(
            CliOptionsParser.Parse(["check-project"], static _ => null));
        Assert.Equal(".", checkProjectDefault.Target);

        // 2. Commands requiring an explicit target still fail with exit 2 and a --help pointer
        using (var outInspect = new StringWriter())
        using (var errInspect = new StringWriter())
        {
            var exit = CliRunner.Run(["inspect"], outInspect, errInspect, getEnvironmentVariable: static _ => null);
            Assert.Equal(2, exit);
            Assert.Empty(outInspect.ToString());
            Assert.Contains("spt-il2cpp-doctor inspect --help", errInspect.ToString(), StringComparison.Ordinal);
        }

        // 3. Passing a path-like token as the first argument suggests 'scan <path>' (quoting spaced paths and skipping '-' flags)
        using (var outPathCmd = new StringWriter())
        using (var errPathCmd = new StringWriter())
        {
            var exit = CliRunner.Run(["./MyMod.sln"], outPathCmd, errPathCmd, getEnvironmentVariable: static _ => null);
            Assert.Equal(2, exit);
            Assert.Empty(outPathCmd.ToString());
            Assert.Contains("spt-il2cpp-doctor scan ./MyMod.sln", errPathCmd.ToString(), StringComparison.Ordinal);
        }

        foreach (var spacedTarget in new[] { "./My Mod/My Mod.sln", "My Mod.csproj" })
        {
            using var outSpaced = new StringWriter();
            using var errSpaced = new StringWriter();
            var exit = CliRunner.Run([spacedTarget], outSpaced, errSpaced, getEnvironmentVariable: static _ => null);
            Assert.Equal(2, exit);
            Assert.Empty(outSpaced.ToString());
            Assert.Contains($"spt-il2cpp-doctor scan \"{spacedTarget}\"", errSpaced.ToString(), StringComparison.Ordinal);
        }

        foreach (var dashPrefixed in new[] { "--spt5-dir=D:\\SPT5.0", "--unknown=./MyMod.sln", "-x/y", "--foo.dll" })
        {
            using var outDash = new StringWriter();
            using var errDash = new StringWriter();
            var exit = CliRunner.Run([dashPrefixed], outDash, errDash, getEnvironmentVariable: static _ => null);
            Assert.Equal(2, exit);
            Assert.Empty(outDash.ToString());
            Assert.DoesNotContain("spt-il2cpp-doctor scan", errDash.ToString(), StringComparison.Ordinal);
            Assert.Contains("Expected 'scan'", errDash.ToString(), StringComparison.Ordinal);
        }

        // 4. Overlap guard refusal includes actionable outside-folder guidance
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_ux_overlap_{Guid.NewGuid():N}");
        try
        {
            var modDir = Path.Combine(tempRoot, "MyMod");
            Directory.CreateDirectory(modDir);
            var csproj = Path.Combine(modDir, "MyMod.csproj");
            File.WriteAllText(csproj, "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>");

            using var outOverlap = new StringWriter();
            using var errOverlap = new StringWriter();
            var exit = CliRunner.Run(
                ["scan", csproj, "-o", Path.Combine(modDir, "report.md")],
                outOverlap,
                errOverlap,
                getEnvironmentVariable: static _ => null,
                workingDirectory: modDir);
            Assert.Equal(2, exit);
            Assert.Empty(outOverlap.ToString());
            Assert.Contains("../report.md", errOverlap.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }

        // 5. Help text documents optional target default '.' and CI --fail-on warn guidance
        using (var outScanHelp = new StringWriter())
        using (var errScanHelp = new StringWriter())
        {
            Assert.Equal(0, CliRunner.Run(["scan", "--help"], outScanHelp, errScanHelp, getEnvironmentVariable: static _ => null));
            var help = outScanHelp.ToString();
            Assert.Contains("[sln|slnx|csproj|dll|dir]", help, StringComparison.Ordinal);
            Assert.Contains("--fail-on warn", help, StringComparison.Ordinal);
            Assert.Contains("MOVED_ASSEMBLY", help, StringComparison.Ordinal);
            Assert.Contains("MISSING_TYPE", help, StringComparison.Ordinal);
        }

        // 5b. check-project --help omits redundant '.' on --spt-dir example
        using (var outCheckProjHelp = new StringWriter())
        using (var errCheckProjHelp = new StringWriter())
        {
            Assert.Equal(0, CliRunner.Run(["check-project", "--help"], outCheckProjHelp, errCheckProjHelp, getEnvironmentVariable: static _ => null));
            var help = outCheckProjHelp.ToString();
            Assert.Contains("check-project --spt-dir", help, StringComparison.Ordinal);
            Assert.DoesNotContain("check-project . --spt-dir", help, StringComparison.Ordinal);
        }

        // 6. explain --help includes Options: block with -f/--format, -o/--out, and -h/--help
        using (var outExplainHelp = new StringWriter())
        using (var errExplainHelp = new StringWriter())
        {
            Assert.Equal(0, CliRunner.Run(["explain", "--help"], outExplainHelp, errExplainHelp, getEnvironmentVariable: static _ => null));
            var help = outExplainHelp.ToString();
            Assert.Contains("Options:", help, StringComparison.Ordinal);
            Assert.Contains("-f, --format", help, StringComparison.Ordinal);
            Assert.Contains("-o, --out", help, StringComparison.Ordinal);
            Assert.Contains("protected file/SPT-dir overlap", help, StringComparison.Ordinal);
            Assert.DoesNotContain("input/SPT-dir overlap", help, StringComparison.Ordinal);
            Assert.Contains("-h, --help", help, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void BlankTargets_FormatAwareOverlapHints_AndExplainAnsiStyling_BehaveConsistently()
    {
        // 1. Explicit blank "" / "   " targets fail with exit 2 instead of defaulting to '.' or listing all rules
        foreach (var badArgs in new[]
        {
            new[] { "scan", "" },
            new[] { "scan", "   " },
            new[] { "check-project", "" },
            new[] { "check-project", "   " },
            new[] { "explain", "" },
            new[] { "explain", "   " },
            new[] { "inspect", "", "--spt5-dir", @"D:\SPT5.0" },
            new[] { "check-patches", "" },
            new[] { "diff-api", "", "--spt5-dir", @"D:\SPT5.0" },
            new[] { "map-symbols", "", "--spt4-dir", @"D:\SPT4.1", "--spt5-dir", @"D:\SPT5.0" },
        })
        {
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            var exit = CliRunner.Run(badArgs, stdout, stderr, getEnvironmentVariable: static _ => null);
            Assert.Equal(2, exit);
            Assert.Empty(stdout.ToString());
            Assert.Contains("cannot be empty", stderr.ToString(), StringComparison.Ordinal);
        }

        // 2. Overlap-guard example paths match the command and option format (and parse cleanly if followed)
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_ux_overlap_fmt_{Guid.NewGuid():N}");
        try
        {
            var spt5Dir = Path.Combine(tempRoot, "spt5");
            var spt4Dir = Path.Combine(tempRoot, "spt4");
            var modDir = Path.Combine(tempRoot, "MyMod");
            Directory.CreateDirectory(spt5Dir);
            Directory.CreateDirectory(spt4Dir);
            Directory.CreateDirectory(modDir);
            var csproj = Path.Combine(modDir, "MyMod.csproj");
            File.WriteAllText(csproj, "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>");

            // inspect -o <spt5>/out.txt -> ../report.txt (never ../report.md)
            using (var stdout = new StringWriter())
            using (var stderr = new StringWriter())
            {
                var exit = CliRunner.Run(
                    ["inspect", "EFT.Player", "--spt5-dir", spt5Dir, "-o", Path.Combine(spt5Dir, "out.txt")],
                    stdout,
                    stderr,
                    getEnvironmentVariable: static _ => null);
                Assert.Equal(2, exit);
                Assert.Contains("../report.txt", stderr.ToString(), StringComparison.Ordinal);
                Assert.DoesNotContain("../report.md", stderr.ToString(), StringComparison.Ordinal);
                var follow = Assert.IsType<InspectCliCommand>(
                    CliOptionsParser.Parse(["inspect", "EFT.Player", "--spt5-dir", spt5Dir, "-o", "../report.txt"], static _ => null));
                Assert.Equal(ReportFormat.Text, follow.Format);
            }

            // inspect -o <spt5>/out.json -> ../report.json
            using (var stdout = new StringWriter())
            using (var stderr = new StringWriter())
            {
                var exit = CliRunner.Run(
                    ["inspect", "EFT.Player", "--spt5-dir", spt5Dir, "-o", Path.Combine(spt5Dir, "out.json")],
                    stdout,
                    stderr,
                    getEnvironmentVariable: static _ => null);
                Assert.Equal(2, exit);
                Assert.Contains("../report.json", stderr.ToString(), StringComparison.Ordinal);
                Assert.DoesNotContain("../report.md", stderr.ToString(), StringComparison.Ordinal);
                var follow = Assert.IsType<InspectCliCommand>(
                    CliOptionsParser.Parse(["inspect", "EFT.Player", "--spt5-dir", spt5Dir, "-o", "../report.json"], static _ => null));
                Assert.Equal(ReportFormat.Json, follow.Format);
            }

            // map-symbols -o <spt5>/map.txt -> ../report.txt
            using (var stdout = new StringWriter())
            using (var stderr = new StringWriter())
            {
                var exit = CliRunner.Run(
                    ["map-symbols", "EFT.LocalGame.smethod_8", "--spt4-dir", spt4Dir, "--spt5-dir", spt5Dir, "-o", Path.Combine(spt5Dir, "map.txt")],
                    stdout,
                    stderr,
                    getEnvironmentVariable: static _ => null);
                Assert.Equal(2, exit);
                Assert.Contains("../report.txt", stderr.ToString(), StringComparison.Ordinal);
                Assert.DoesNotContain("../report.md", stderr.ToString(), StringComparison.Ordinal);
            }

            // explain -o <spt5>/rules.json (protected via $env:SPT5_DIR) -> ../report.json
            using (var stdout = new StringWriter())
            using (var stderr = new StringWriter())
            {
                var exit = CliRunner.Run(
                    ["explain", "-o", Path.Combine(spt5Dir, "rules.json")],
                    stdout,
                    stderr,
                    getEnvironmentVariable: name => name == "SPT5_DIR" ? spt5Dir : null);
                Assert.Equal(2, exit);
                Assert.Contains("../report.json", stderr.ToString(), StringComparison.Ordinal);
                Assert.DoesNotContain("../report.md", stderr.ToString(), StringComparison.Ordinal);
                var follow = Assert.IsType<ExplainCliCommand>(
                    CliOptionsParser.Parse(["explain", "-o", "../report.json"], static _ => null));
                Assert.Equal(ReportFormat.Json, follow.Format);
            }

            // scan --sarif <modDir>/results.sarif -> ../report.sarif
            using (var stdout = new StringWriter())
            using (var stderr = new StringWriter())
            {
                var exit = CliRunner.Run(
                    ["scan", csproj, "--sarif", Path.Combine(modDir, "results.sarif")],
                    stdout,
                    stderr,
                    getEnvironmentVariable: static _ => null);
                Assert.Equal(2, exit);
                Assert.Contains("../report.sarif", stderr.ToString(), StringComparison.Ordinal);
                Assert.DoesNotContain("../report.md", stderr.ToString(), StringComparison.Ordinal);
                var follow = Assert.IsType<AnalyzeCliCommand>(
                    CliOptionsParser.Parse(["scan", csproj, "--sarif", "../report.sarif"], static _ => null));
                Assert.Equal("../report.sarif", follow.SarifPath);
            }

            // Nested protected directories must NOT emit a broken '../report.*' hint that is still inside a protected directory
            var nestedModSubDir = Path.Combine(modDir, "src");
            Directory.CreateDirectory(nestedModSubDir);
            using (var stdout = new StringWriter())
            using (var stderr = new StringWriter())
            {
                var exit = CliRunner.Run(
                    ["scan", modDir, "-o", Path.Combine(nestedModSubDir, "report.md")],
                    stdout,
                    stderr,
                    getEnvironmentVariable: static _ => null,
                    workingDirectory: nestedModSubDir);
                Assert.Equal(2, exit);
                Assert.Contains("write outside instead", stderr.ToString(), StringComparison.Ordinal);
                Assert.DoesNotContain("../report.md", stderr.ToString(), StringComparison.Ordinal);
            }

            var nestedSpt5Interop = Path.Combine(spt5Dir, "BepInEx", "interop");
            Directory.CreateDirectory(nestedSpt5Interop);
            using (var stdout = new StringWriter())
            using (var stderr = new StringWriter())
            {
                var exit = CliRunner.Run(
                    ["inspect", "EFT.Player", "--spt5-dir", spt5Dir, "-o", Path.Combine(nestedSpt5Interop, "out.txt")],
                    stdout,
                    stderr,
                    getEnvironmentVariable: static _ => null,
                    workingDirectory: nestedSpt5Interop);
                Assert.Equal(2, exit);
                Assert.Contains("write outside instead", stderr.ToString(), StringComparison.Ordinal);
                Assert.DoesNotContain("../report.txt", stderr.ToString(), StringComparison.Ordinal);
            }

            var modInsideSpt5 = Path.Combine(spt5Dir, "MyNestedMod");
            Directory.CreateDirectory(modInsideSpt5);
            var nestedCsproj = Path.Combine(modInsideSpt5, "MyNestedMod.csproj");
            File.WriteAllText(nestedCsproj, "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>");
            using (var stdout = new StringWriter())
            using (var stderr = new StringWriter())
            {
                var exit = CliRunner.Run(
                    ["scan", nestedCsproj, "--spt5-dir", spt5Dir, "-o", Path.Combine(modInsideSpt5, "report.md")],
                    stdout,
                    stderr,
                    getEnvironmentVariable: static _ => null,
                    workingDirectory: modInsideSpt5);
                Assert.Equal(2, exit);
                Assert.Contains("write outside instead", stderr.ToString(), StringComparison.Ordinal);
                Assert.DoesNotContain("../report.md", stderr.ToString(), StringComparison.Ordinal);
            }
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }

        // 3. explain TTY ANSI styling: styled when useAnsi=true, zero ANSI on plain StringWriter
        using (var plainList = new StringWriter())
        using (var ansiList = new StringWriter())
        {
            CliRunner.RenderExplainOutput(RuleCatalog.All, isSingleRuleQuery: false, ReportFormat.Text, plainList);
            CliRunner.RenderExplainOutput(RuleCatalog.All, isSingleRuleQuery: false, ReportFormat.Text, ansiList, useAnsi: true);

            Assert.DoesNotContain("\u001b[", plainList.ToString(), StringComparison.Ordinal);
            var styled = ansiList.ToString();
            Assert.Contains("\u001b[1mspt-il2cpp-doctor", styled, StringComparison.Ordinal);
            Assert.Contains("\u001b[31mError  \u001b[0m", styled, StringComparison.Ordinal);
            Assert.Contains("\u001b[31mConfirmedTrap \u001b[0m", styled, StringComparison.Ordinal);
        }

        Assert.True(RuleCatalog.TryGet("SPTIL001", out var sptil001));
        using (var plainSingle = new StringWriter())
        using (var ansiSingle = new StringWriter())
        {
            CliRunner.RenderExplainOutput([sptil001], isSingleRuleQuery: true, ReportFormat.Text, plainSingle);
            CliRunner.RenderExplainOutput([sptil001], isSingleRuleQuery: true, ReportFormat.Text, ansiSingle, useAnsi: true);

            Assert.DoesNotContain("\u001b[", plainSingle.ToString(), StringComparison.Ordinal);
            var styled = ansiSingle.ToString();
            Assert.Contains("\u001b[1mSPTIL001\u001b[0m", styled, StringComparison.Ordinal);
            Assert.Contains("\u001b[32mFix:\u001b[0m", styled, StringComparison.Ordinal);
            Assert.Contains("\u001b[36mDocs:\u001b[0m", styled, StringComparison.Ordinal);
            Assert.Contains("\u001b[33mBefore:\u001b[0m", styled, StringComparison.Ordinal);
            Assert.Contains("\u001b[32mAfter:\u001b[0m", styled, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void SptDirFlag_CanonicalAndSpt5Alias_PrecedenceConflictAndOverlapGuard()
    {
        // 1. Canonical --spt-dir (space and inline =) works across all supported commands
        foreach (var cmd in new[] { "scan", "check-project", "check-patches", "diff-api" })
        {
            var spaced = Assert.IsType<AnalyzeCliCommand>(
                CliOptionsParser.Parse([cmd, "./Mod.dll", "--spt-dir", @"C:\spt"], static _ => null));
            Assert.Equal(@"C:\spt", spaced.Spt5Dir);

            var inline = Assert.IsType<AnalyzeCliCommand>(
                CliOptionsParser.Parse([cmd, "./Mod.dll", @"--spt-dir=C:\spt_inline"], static _ => null));
            Assert.Equal(@"C:\spt_inline", inline.Spt5Dir);

            var alias = Assert.IsType<AnalyzeCliCommand>(
                CliOptionsParser.Parse([cmd, "./Mod.dll", "--spt5-dir", @"C:\spt5"], static _ => null));
            Assert.Equal(@"C:\spt5", alias.Spt5Dir);
        }

        var inspectCanonical = Assert.IsType<InspectCliCommand>(
            CliOptionsParser.Parse(["inspect", "EFT.Player", "--spt-dir", @"C:\spt"], static _ => null));
        Assert.Equal(@"C:\spt", inspectCanonical.Spt5Dir);

        var mapCanonical = Assert.IsType<MapSymbolsCliCommand>(
            CliOptionsParser.Parse(["map-symbols", "EFT.LocalGame.smethod_8", "--spt4-dir", @"C:\spt4", "--spt-dir", @"C:\spt"], static _ => null));
        Assert.Equal(@"C:\spt", mapCanonical.Spt5Dir);

        // 2. Rejected on explain (both canonical and alias)
        Assert.Throws<CliUsageException>(() => CliOptionsParser.Parse(["explain", "--spt-dir", @"C:\spt"], static _ => null));
        Assert.Throws<CliUsageException>(() => CliOptionsParser.Parse(["explain", "--spt5-dir", @"C:\spt5"], static _ => null));

        // 3. Conflict guard: passing both --spt-dir and --spt5-dir in the same invocation fails loudly
        foreach (var conflicting in new[]
                 {
                     new[] { "scan", "./Mod.dll", "--spt-dir", @"C:\a", "--spt5-dir", @"C:\b" },
                     new[] { "inspect", "EFT.Player", "--spt5-dir", @"C:\a", "--spt-dir", @"C:\a" },
                     new[] { "map-symbols", "EFT.LocalGame.smethod_8", "--spt4-dir", @"C:\s4", "--spt-dir", @"C:\a", "--spt5-dir", @"C:\b" },
                 })
        {
            var ex = Assert.Throws<CliUsageException>(() => CliOptionsParser.Parse(conflicting, static _ => null));
            Assert.Contains("--spt-dir", ex.Message, StringComparison.Ordinal);
            Assert.Contains("--spt5-dir", ex.Message, StringComparison.Ordinal);
        }

        // 4. Precedence: explicit flag > SPT_DIR > SPT5_DIR, and SPT_DOCTOR_SKIP_LOCAL_CORPUS=1 suppresses both env vars
        var bothEnv = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["SPT_DIR"] = @"C:\from_spt_dir",
            ["SPT5_DIR"] = @"C:\from_spt5_dir",
            ["SPT4_DIR"] = @"C:\from_spt4_dir",
        };
        Func<string, string?> readBoth = key => bothEnv.GetValueOrDefault(key);

        var fromSptDirEnv = Assert.IsType<InspectCliCommand>(CliOptionsParser.Parse(["inspect", "EFT.Player"], readBoth));
        Assert.Equal(@"C:\from_spt_dir", fromSptDirEnv.Spt5Dir);

        var explicitWinsOverEnv = Assert.IsType<InspectCliCommand>(
            CliOptionsParser.Parse(["inspect", "EFT.Player", "--spt5-dir", @"C:\explicit_alias"], readBoth));
        Assert.Equal(@"C:\explicit_alias", explicitWinsOverEnv.Spt5Dir);

        var fallbackToSpt5Env = Assert.IsType<InspectCliCommand>(
            CliOptionsParser.Parse(["inspect", "EFT.Player"], key => key == "SPT5_DIR" ? @"C:\only_spt5_env" : null));
        Assert.Equal(@"C:\only_spt5_env", fallbackToSpt5Env.Spt5Dir);

        var scanWithSptDirAndSpt4Env = Assert.IsType<AnalyzeCliCommand>(
            CliOptionsParser.Parse(["scan", "./Mod.dll"], readBoth));
        Assert.Equal(@"C:\from_spt_dir", scanWithSptDirAndSpt4Env.Spt5Dir);
        Assert.Equal(@"C:\from_spt4_dir", scanWithSptDirAndSpt4Env.Spt4Dir);

        Assert.Throws<CliUsageException>(() =>
            CliOptionsParser.Parse(
                ["inspect", "EFT.Player"],
                key => key == "SPT_DOCTOR_SKIP_LOCAL_CORPUS" ? "1" : readBoth(key)));

        // 5. Overlap guard protects $env:SPT_DIR and --spt-dir from -o and --sarif writes
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_dir_guard_{Guid.NewGuid():N}");
        try
        {
            var sptDir = Path.Combine(tempRoot, "spt");
            var modDir = Path.Combine(tempRoot, "mod");
            Directory.CreateDirectory(sptDir);
            Directory.CreateDirectory(modDir);

            var modDll = SyntheticAssemblyCompiler.WriteAssembly(
                modDir,
                "CleanMod",
                "namespace CleanMod { public sealed class Ok { public int Run() => 1; } }");

            using var stdout1 = new StringWriter();
            using var stderr1 = new StringWriter();
            var exit1 = CliRunner.Run(
                ["explain", "-o", Path.Combine(sptDir, "rules.json")],
                stdout1,
                stderr1,
                getEnvironmentVariable: key => key == "SPT_DIR" ? sptDir : null);
            Assert.Equal(2, exit1);
            Assert.Contains("$env:SPT_DIR", stderr1.ToString(), StringComparison.Ordinal);

            using var stdout2 = new StringWriter();
            using var stderr2 = new StringWriter();
            var exit2 = CliRunner.Run(
                ["scan", modDll, "--spt-dir", sptDir, "--sarif", Path.Combine(sptDir, "out.sarif")],
                stdout2,
                stderr2,
                getEnvironmentVariable: static _ => null);
            Assert.Equal(2, exit2);
            Assert.Contains("--spt-dir", stderr2.ToString(), StringComparison.Ordinal);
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
    public void OverviewHelp_CanonicalSptDirEndToEnd_OptionAliases_AndMissingOptionValueGuard_AreInParity()
    {
        // 1. Overview help (no args, -h, --help, help) matches across forms and lists all commands, --include-field-accessors, repeatable filters, and scoped exit codes
        string? baselineOverview = null;
        foreach (var helpArgs in new[] { Array.Empty<string>(), new[] { "-h" }, new[] { "--help" }, new[] { "help" } })
        {
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            Assert.Equal(0, CliRunner.Run(helpArgs, stdout, stderr, getEnvironmentVariable: static _ => null));
            Assert.Empty(stderr.ToString());
            var text = stdout.ToString();
            baselineOverview ??= text;
            Assert.Equal(baselineOverview, text);
        }

        Assert.NotNull(baselineOverview);
        foreach (var cmd in CliOptionsParser.KnownCommands)
        {
            Assert.Contains($"  {cmd} ", baselineOverview, StringComparison.Ordinal);
        }

        Assert.Contains("--include-field-accessors", baselineOverview, StringComparison.Ordinal);
        Assert.Contains("repeatable/comma-separated", baselineOverview, StringComparison.Ordinal);
        Assert.Contains("inspect, map-symbols, and explain exit 0 or 2", baselineOverview, StringComparison.Ordinal);

        // 2. Option aliases & mechanics: repeatable --certainty/--rule, --format md, --fail-on warning, version subcommand, and '--' terminator
        var parsedRepeatable = Assert.IsType<AnalyzeCliCommand>(
            CliOptionsParser.Parse(
                [
                    "scan",
                    "--certainty", "ConfirmedTrap",
                    "--certainty", "ManualCheck",
                    "--rule", "SPTIL008",
                    "--rule", "SHARED_NATIVE_BODY",
                    "--format", "md",
                    "--fail-on", "warning",
                    "--",
                    "-leading-dash-mod.dll",
                ],
                static _ => null));
        Assert.Equal(ReportFormat.Markdown, parsedRepeatable.Format);
        Assert.Equal(FailOnThreshold.Warn, parsedRepeatable.FailOn);
        Assert.Equal("-leading-dash-mod.dll", parsedRepeatable.Target);
        Assert.NotNull(parsedRepeatable.Certainties);
        Assert.Contains(DiagnosticCertainty.ConfirmedTrap, parsedRepeatable.Certainties);
        Assert.Contains(DiagnosticCertainty.ManualCheck, parsedRepeatable.Certainties);
        Assert.NotNull(parsedRepeatable.RuleIds);
        Assert.Contains(RuleIds.Sptil008InlinedTarget, parsedRepeatable.RuleIds);
        Assert.Contains(RuleIds.SharedNativeBody, parsedRepeatable.RuleIds);

        using (var outVer = new StringWriter())
        using (var errVer = new StringWriter())
        {
            Assert.Equal(0, CliRunner.Run(["version"], outVer, errVer, getEnvironmentVariable: static _ => null));
            Assert.Empty(errVer.ToString());
            Assert.Equal(DoctorReport.CurrentToolVersion, outVer.ToString().Trim());
        }

        // 3. Missing required option value followed by another known option fails with missing-value message (never silently eats next flag)
        foreach (var missingValArgs in new[]
                 {
                     new[] { "scan", "./MyMod41.dll", "--spt4-dir", "--format", "json" },
                     new[] { "inspect", "EFT.Player", "--spt-dir", "--format", "json" },
                     new[] { "inspect", "EFT.Player", "--spt-dir", "--members" },
                     new[] { "scan", "./MyMod.sln", "-o", "--sarif", "../out.sarif" },
                 })
        {
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            var exit = CliRunner.Run(missingValArgs, stdout, stderr, getEnvironmentVariable: static _ => null);
            Assert.Equal(2, exit);
            Assert.Empty(stdout.ToString());
            Assert.Contains("Missing ", stderr.ToString(), StringComparison.Ordinal);
        }

        // 4. End-to-end CliRunner.Run with canonical --spt-dir and $env:SPT_DIR on inspect and map-symbols
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_canonical_e2e_{Guid.NewGuid():N}");
        try
        {
            var spt4Dir = Path.Combine(tempRoot, "spt4");
            var spt5Dir = Path.Combine(tempRoot, "spt5");
            var spt5Interop = Path.Combine(spt5Dir, "BepInEx", "interop");
            Directory.CreateDirectory(spt4Dir);
            Directory.CreateDirectory(spt5Interop);

            SyntheticAssemblyCompiler.WriteAssembly(
                spt4Dir,
                "Assembly-CSharp",
                "namespace EFT { public class LocalGame { public void StartRaid() { } public void method_1(int x) { } public void EndRaid() { } } }");
            SyntheticAssemblyCompiler.WriteAssembly(
                spt5Interop,
                "Assembly-CSharp",
                """
                using System;
                namespace EFT
                {
                    public class LocalGame
                    {
                        private static readonly IntPtr NativeMethodInfoPtr_Stub = new IntPtr(1);
                        public void StartRaid() { _ = NativeMethodInfoPtr_Stub; }
                        public void TickRaidTimer(int x) { _ = NativeMethodInfoPtr_Stub; }
                        public void EndRaid() { _ = NativeMethodInfoPtr_Stub; }
                    }
                }
                """);

            using (var stdout = new StringWriter())
            using (var stderr = new StringWriter())
            {
                var exit = CliRunner.Run(
                    ["inspect", "EFT.LocalGame.TickRaidTimer", "--spt-dir", spt5Dir, "--format", "json"],
                    stdout,
                    stderr,
                    getEnvironmentVariable: static _ => null);
                Assert.Equal(0, exit);
                Assert.Empty(stderr.ToString());
                using var doc = JsonDocument.Parse(stdout.ToString());
                Assert.True(doc.RootElement.GetProperty("found").GetBoolean());
                Assert.False(doc.RootElement.TryGetProperty("properties", out _));
                Assert.False(doc.RootElement.TryGetProperty("fields", out _));
            }

            using (var stdout = new StringWriter())
            using (var stderr = new StringWriter())
            {
                var exit = CliRunner.Run(
                    ["inspect", "EFT.LocalGame", "--spt-dir", spt5Dir, "--members", "--format", "json"],
                    stdout,
                    stderr,
                    getEnvironmentVariable: static _ => null);
                Assert.Equal(0, exit);
                Assert.Empty(stderr.ToString());
                using var doc = JsonDocument.Parse(stdout.ToString());
                Assert.True(doc.RootElement.GetProperty("found").GetBoolean());
                Assert.True(doc.RootElement.TryGetProperty("properties", out _));
                Assert.True(doc.RootElement.TryGetProperty("fields", out _));
            }

            var parsedMembers = Assert.IsType<InspectCliCommand>(
                CliOptionsParser.Parse(["inspect", "EFT.LocalGame", "--spt-dir", spt5Dir, "--members"], static _ => null));
            Assert.True(parsedMembers.IncludeMembers);

            var parsedDefault = Assert.IsType<InspectCliCommand>(
                CliOptionsParser.Parse(["inspect", "EFT.LocalGame", "--spt-dir", spt5Dir], static _ => null));
            Assert.False(parsedDefault.IncludeMembers);
            Assert.Null(parsedDefault.Filter);
            Assert.False(parsedDefault.PatchableOnly);
            Assert.Equal(1, parsedDefault.CallerDepth);

            var parsedPowerFlags = Assert.IsType<InspectCliCommand>(
                CliOptionsParser.Parse(
                    ["inspect", "EFT.LocalGame", "--spt-dir", spt5Dir, "--filter", "Tick", "--patchable-only", "--caller-depth", "3"],
                    static _ => null));
            Assert.Equal("Tick", parsedPowerFlags.Filter);
            Assert.True(parsedPowerFlags.PatchableOnly);
            Assert.Equal(3, parsedPowerFlags.CallerDepth);

            // --filter + --include-field-accessors is allowed; --patchable-only + --include-field-accessors is rejected
            var parsedFilterWithFields = Assert.IsType<InspectCliCommand>(
                CliOptionsParser.Parse(
                    ["inspect", "EFT.LocalGame", "--spt-dir", spt5Dir, "--filter", "Tick", "--include-field-accessors"],
                    static _ => null));
            Assert.Equal("Tick", parsedFilterWithFields.Filter);
            Assert.True(parsedFilterWithFields.IncludeFieldAccessors);

            foreach (var badInspectArgs in new string[][]
                     {
                         ["inspect", "EFT.LocalGame", "--spt-dir", spt5Dir, "--patchable-only", "--include-field-accessors"],
                         ["inspect", "EFT.LocalGame", "--spt-dir", spt5Dir, "--caller-depth", "0"],
                         ["inspect", "EFT.LocalGame", "--spt-dir", spt5Dir, "--caller-depth", "4"],
                         ["inspect", "EFT.LocalGame", "--spt-dir", spt5Dir, "--caller-depth", "abc"],
                         ["inspect", "EFT.LocalGame", "--spt-dir", spt5Dir, "--filter", "--patchable-only"],
                         ["inspect", "EFT.LocalGame", "--spt-dir", spt5Dir, "--patchable-only=true"],
                         ["scan", ".", "--filter", "Foo"],
                         ["scan", ".", "--patchable-only"],
                         ["scan", ".", "--caller-depth", "2"],
                         ["scan", ".", "--rva", "0x1000"],
                         ["find", "--spt-dir", spt5Dir],
                         ["find", "Player", "--rva", "0x1000", "--spt-dir", spt5Dir],
                         ["find", "--rva", "not_hex", "--spt-dir", spt5Dir],
                         ["find", "Player", "--spt-dir", spt5Dir, "--format", "markdown"],
                         ["find", "Player", "--spt-dir", spt5Dir, "--limit", "-1"],
                     })
            {
                Assert.Throws<CliUsageException>(() => CliOptionsParser.Parse(badInspectArgs, static _ => null));
            }

            var parsedFindQuery = Assert.IsType<FindCliCommand>(
                CliOptionsParser.Parse(["find", "HealthController", "--spt-dir", spt5Dir], static _ => null));
            Assert.Equal("HealthController", parsedFindQuery.Query);
            Assert.Null(parsedFindQuery.Rva);
            Assert.Equal(25, parsedFindQuery.Limit);

            var parsedFindRva = Assert.IsType<FindCliCommand>(
                CliOptionsParser.Parse(["find", "--rva", "GameAssembly.dll+0x1A2B30", "--spt-dir", spt5Dir, "--limit", "10"], static _ => null));
            Assert.Null(parsedFindRva.Query);
            Assert.Equal("GameAssembly.dll+0x1A2B30", parsedFindRva.Rva);
            Assert.Equal(10, parsedFindRva.Limit);

            // Wave 3: --exclude-rule, --baseline, Did you mean: rule suggestions, and Quick Start in overview --help
            var parsedExclude = Assert.IsType<AnalyzeCliCommand>(
                CliOptionsParser.Parse(["scan", ".", "--exclude-rule", "SPTIL008,SHARED_NATIVE_BODY", "--baseline", "prev.json"], static _ => null));
            Assert.NotNull(parsedExclude.ExcludeRuleIds);
            Assert.Contains(RuleIds.Sptil008InlinedTarget, parsedExclude.ExcludeRuleIds);
            Assert.Contains(RuleIds.SharedNativeBody, parsedExclude.ExcludeRuleIds);
            Assert.Equal("prev.json", parsedExclude.BaselinePath);

            Assert.Throws<CliUsageException>(() =>
                CliOptionsParser.Parse(["scan", ".", "--rule", "SPTIL008", "--exclude-rule", "SPTIL009"], static _ => null));
            Assert.Throws<CliUsageException>(() =>
                CliOptionsParser.Parse(["inspect", "EFT.Player", "--spt-dir", spt5Dir, "--exclude-rule", "SPTIL008"], static _ => null));
            Assert.Throws<CliUsageException>(() =>
                CliOptionsParser.Parse(["inspect", "EFT.Player", "--spt-dir", spt5Dir, "--baseline", "prev.json"], static _ => null));

            var exExplainTypo = Assert.Throws<CliUsageException>(() =>
                CliOptionsParser.Parse(["explain", "SPTIL15"], static _ => null));
            Assert.Contains("Did you mean:", exExplainTypo.Message, StringComparison.Ordinal);
            Assert.Contains("SPTIL015", exExplainTypo.Message, StringComparison.Ordinal);

            var exRuleTypo = Assert.Throws<CliUsageException>(() =>
                CliOptionsParser.Parse(["scan", ".", "--rule", "SHAREDNATIVEBODY"], static _ => null));
            Assert.Contains("Did you mean:", exRuleTypo.Message, StringComparison.Ordinal);
            Assert.Contains("SHARED_NATIVE_BODY", exRuleTypo.Message, StringComparison.Ordinal);

            var exExcludeTypo = Assert.Throws<CliUsageException>(() =>
                CliOptionsParser.Parse(["scan", ".", "--exclude-rule", "SPTIL08"], static _ => null));
            Assert.Contains("Did you mean:", exExcludeTypo.Message, StringComparison.Ordinal);
            Assert.Contains("SPTIL008", exExcludeTypo.Message, StringComparison.Ordinal);

            Assert.Contains("Quick Start:", baselineOverview, StringComparison.Ordinal);

            // Wave 4: --redact-paths accepted on all 7 path-bearing commands and rejected on explain
            Assert.True(Assert.IsType<AnalyzeCliCommand>(CliOptionsParser.Parse(["scan", ".", "--redact-paths"], static _ => null)).RedactPaths);
            Assert.True(Assert.IsType<AnalyzeCliCommand>(CliOptionsParser.Parse(["check-project", ".", "--redact-paths"], static _ => null)).RedactPaths);
            Assert.True(Assert.IsType<AnalyzeCliCommand>(CliOptionsParser.Parse(["check-patches", "./Mod.dll", "--redact-paths"], static _ => null)).RedactPaths);
            Assert.True(Assert.IsType<AnalyzeCliCommand>(CliOptionsParser.Parse(["diff-api", "./Mod.dll", "--spt-dir", spt5Dir, "--redact-paths"], static _ => null)).RedactPaths);
            Assert.True(Assert.IsType<InspectCliCommand>(CliOptionsParser.Parse(["inspect", "EFT.Player", "--spt-dir", spt5Dir, "--redact-paths"], static _ => null)).RedactPaths);
            Assert.True(Assert.IsType<FindCliCommand>(CliOptionsParser.Parse(["find", "Player", "--spt-dir", spt5Dir, "--redact-paths"], static _ => null)).RedactPaths);
            Assert.True(Assert.IsType<MapSymbolsCliCommand>(CliOptionsParser.Parse(["map-symbols", "EFT.LocalGame.method_1", "--spt4-dir", spt4Dir, "--spt-dir", spt5Dir, "--redact-paths"], static _ => null)).RedactPaths);

            Assert.Throws<CliUsageException>(() => CliOptionsParser.Parse(["explain", "--redact-paths"], static _ => null));
            Assert.Throws<CliUsageException>(() => CliOptionsParser.Parse(["scan", ".", "--redact-paths=true"], static _ => null));

            Assert.Throws<CliUsageException>(() =>
                CliOptionsParser.Parse(["scan", ".", "--members"], static _ => null));
            Assert.Throws<CliUsageException>(() =>
                CliOptionsParser.Parse(["inspect", "EFT.LocalGame", "--spt-dir", spt5Dir, "--members=true"], static _ => null));

            using (var stdout = new StringWriter())
            using (var stderr = new StringWriter())
            {
                var exit = CliRunner.Run(
                    ["map-symbols", "EFT.LocalGame.method_1", "--format", "json"],
                    stdout,
                    stderr,
                    getEnvironmentVariable: key => key switch
                    {
                        "SPT_DIR" => spt5Dir,
                        "SPT4_DIR" => spt4Dir,
                        _ => null,
                    });
                Assert.Equal(0, exit);
                Assert.Empty(stderr.ToString());
                using var doc = JsonDocument.Parse(stdout.ToString());
                Assert.Equal("TickRaidTimer", doc.RootElement.GetProperty("entries")[0].GetProperty("bestMatch").GetProperty("targetMethod").GetString());
            }

            // External .dll target passed to map-symbols --redact-paths from another CWD must redact Query / "query"
            var externalModDir = Path.Combine(tempRoot, "ExternalSecretMod");
            var unrelatedCwd = Path.Combine(tempRoot, "WorkCwd");
            Directory.CreateDirectory(externalModDir);
            Directory.CreateDirectory(unrelatedCwd);
            var externalDllPath = SyntheticAssemblyCompiler.WriteAssembly(
                externalModDir,
                "ExternalLegacyMod",
                "namespace ExternalLegacyMod { public sealed class Dummy { } }");

            using (var stdout = new StringWriter())
            using (var stderr = new StringWriter())
            {
                var exit = CliRunner.Run(
                    ["map-symbols", externalDllPath, "--spt4-dir", spt4Dir, "--spt-dir", spt5Dir, "--redact-paths", "--format", "json"],
                    stdout,
                    stderr,
                    getEnvironmentVariable: static _ => null,
                    workingDirectory: unrelatedCwd);
                Assert.Equal(0, exit);
                Assert.DoesNotContain("ExternalSecretMod", stdout.ToString(), StringComparison.OrdinalIgnoreCase);
            }

            // Empty BepInEx/interop/ folder alongside GameAssembly.dll still detects UnlaunchedSpt5Il2Cpp
            var emptyInteropRoot = Path.Combine(tempRoot, "EmptyInteropSpt5");
            Directory.CreateDirectory(Path.Combine(emptyInteropRoot, "BepInEx", "interop"));
            File.WriteAllBytes(Path.Combine(emptyInteropRoot, "GameAssembly.dll"), CreateMinimalNativePe64WithoutClrMetadata());
            using (var emptyInteropUniv = SptIl2CppDoctor.Core.Metadata.InteropUniverse.Open(emptyInteropRoot))
            {
                Assert.False(emptyInteropUniv.Capabilities.InteropAssembliesLoaded);
                Assert.Equal(SptIl2CppDoctor.Core.Models.SptInstallKind.UnlaunchedSpt5Il2Cpp, emptyInteropUniv.Capabilities.DetectedInstallKind);
            }

            // Punctuation-only rule typos return zero bogus suggestions
            Assert.Empty(RuleCatalog.SuggestSimilarRules("---"));
            Assert.Empty(RuleCatalog.SuggestSimilarRules("_"));
            Assert.Empty(RuleCatalog.SuggestSimilarRules("???"));
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    private static byte[] CreateMinimalNativePe64WithoutClrMetadata()
    {
        // Minimal valid 512-byte x64 PE DLL with 1 .text section and 16 zeroed data directories (HasMetadata == false)
        var pe = new byte[512];
        pe[0] = (byte)'M';
        pe[1] = (byte)'Z';
        BitConverter.TryWriteBytes(pe.AsSpan(0x3C, 4), 0x80); // e_lfanew = 0x80

        // PE\0\0 signature
        pe[0x80] = (byte)'P';
        pe[0x81] = (byte)'E';
        pe[0x82] = 0;
        pe[0x83] = 0;

        // COFF File Header (20 bytes at 0x84)
        BitConverter.TryWriteBytes(pe.AsSpan(0x84, 2), (ushort)0x8664); // Machine = AMD64
        BitConverter.TryWriteBytes(pe.AsSpan(0x86, 2), (ushort)1);      // NumberOfSections = 1
        BitConverter.TryWriteBytes(pe.AsSpan(0x94, 2), (ushort)240);    // SizeOfOptionalHeader = 240 (PE32+)
        BitConverter.TryWriteBytes(pe.AsSpan(0x96, 2), (ushort)0x2022); // Characteristics = EXECUTABLE_IMAGE | LARGE_ADDRESS_AWARE | DLL

        // Optional Header PE32+ (240 bytes at 0x98)
        BitConverter.TryWriteBytes(pe.AsSpan(0x98, 2), (ushort)0x020B); // Magic = PE32+
        BitConverter.TryWriteBytes(pe.AsSpan(0xB8, 4), 0x1000);         // SectionAlignment
        BitConverter.TryWriteBytes(pe.AsSpan(0xBC, 4), 0x0200);         // FileAlignment
        BitConverter.TryWriteBytes(pe.AsSpan(0xD0, 4), 0x2000);         // SizeOfImage
        BitConverter.TryWriteBytes(pe.AsSpan(0xD4, 4), 0x0200);         // SizeOfHeaders
        BitConverter.TryWriteBytes(pe.AsSpan(0xDC, 2), (ushort)3);      // Subsystem = WINDOWS_CUI
        BitConverter.TryWriteBytes(pe.AsSpan(0x10C, 4), 16);            // NumberOfRvaAndSizes = 16 (all zero -> no CLR metadata!)

        // Section Header #1 (.text, 40 bytes at 0x188)
        Encoding.ASCII.GetBytes(".text").CopyTo(pe.AsSpan(0x188));
        BitConverter.TryWriteBytes(pe.AsSpan(0x190, 4), 16);     // VirtualSize
        BitConverter.TryWriteBytes(pe.AsSpan(0x194, 4), 0x1000); // VirtualAddress
        BitConverter.TryWriteBytes(pe.AsSpan(0x198, 4), 0x0010); // SizeOfRawData
        BitConverter.TryWriteBytes(pe.AsSpan(0x19C, 4), 0x01F0); // PointerToRawData
        BitConverter.TryWriteBytes(pe.AsSpan(0x1AC, 4), 0x60000020u); // CNT_CODE | MEM_EXECUTE | MEM_READ

        return pe;
    }
}
