using System.Text.Json;
using SptIl2CppDoctor.Cli;
using SptIl2CppDoctor.Core.Analysis;
using SptIl2CppDoctor.Core.Formatting;
using SptIl2CppDoctor.Core.Metadata;
using SptIl2CppDoctor.Core.Models;
using SptIl2CppDoctor.Core.Tests.TestHelpers;
using Xunit;

namespace SptIl2CppDoctor.Core.Tests;

public sealed class BaselineFilterTests
{
    [Fact]
    public void BaselineFilter_MatchesAcrossMovedRootsAndShiftedLines_UsesMultisetSemantics_AndRejectsTruncatedBaselines()
    {
        var prevReport = new DoctorReport(
            Command: "scan",
            ScannedAssemblies: [@"C:\dev\old-machine\MyMod\MyMod.csproj"],
            Capabilities: new ScanCapabilities(true, false, true, true),
            PatchResolution: null,
            Diagnostics:
            [
                new DoctorDiagnostic(
                    RuleId: RuleIds.Sptil008InlinedTarget,
                    Severity: DiagnosticSeverity.Warning,
                    Certainty: DiagnosticCertainty.ConfirmedTrap,
                    Message: "Old message wording",
                    RecommendedFix: "Old fix wording",
                    AssemblyName: "MyMod",
                    AssemblyPath: @"C:\dev\old-machine\MyMod\bin\Debug\net10.0\MyMod.dll",
                    SourceType: "MyMod.PatchA",
                    SourceMember: "GetTargetMethod",
                    TargetAssembly: "Assembly-CSharp",
                    TargetType: "EFT.Player",
                    TargetMember: "get_InRaid",
                    FilePath: @"C:\dev\old-machine\MyMod\Patches\PatchA.cs",
                    Line: 10,
                    Column: 5),
            ]);

        string baselineJson;
        using (var sw = new StringWriter())
        {
            ReportFormatter.Format(prevReport, ReportFormat.Json, sw);
            baselineJson = sw.ToString();
        }

        var snapshot = BaselineFilter.Parse(baselineJson);
        Assert.Equal(1, snapshot.TotalEntries);

        // Current report on Linux CI path with shifted line numbers, edited message, and a 2nd identical occurrence -> multiset suppresses ONLY 1!
        var currentReport = new DoctorReport(
            Command: "scan",
            ScannedAssemblies: ["/home/runner/work/MyMod/MyMod.csproj"],
            Capabilities: new ScanCapabilities(true, false, true, true),
            PatchResolution: null,
            Diagnostics:
            [
                new DoctorDiagnostic(
                    RuleId: RuleIds.Sptil008InlinedTarget,
                    Severity: DiagnosticSeverity.Warning,
                    Certainty: DiagnosticCertainty.ConfirmedTrap,
                    Message: "Updated message wording",
                    RecommendedFix: "Updated fix wording",
                    AssemblyName: "MyMod",
                    AssemblyPath: "/home/runner/work/MyMod/bin/Release/net10.0/MyMod.dll",
                    SourceType: "MyMod.PatchA",
                    SourceMember: "GetTargetMethod",
                    TargetAssembly: "Assembly-CSharp",
                    TargetType: "EFT.Player",
                    TargetMember: "get_InRaid",
                    FilePath: "/home/runner/work/MyMod/Patches/PatchA.cs",
                    Line: 42,
                    Column: 12),
                new DoctorDiagnostic(
                    RuleId: RuleIds.Sptil008InlinedTarget,
                    Severity: DiagnosticSeverity.Warning,
                    Certainty: DiagnosticCertainty.ConfirmedTrap,
                    Message: "Duplicate occurrence",
                    RecommendedFix: "Fix",
                    AssemblyName: "MyMod",
                    AssemblyPath: "/home/runner/work/MyMod/bin/Release/net10.0/MyMod.dll",
                    SourceType: "MyMod.PatchA",
                    SourceMember: "GetTargetMethod",
                    TargetAssembly: "Assembly-CSharp",
                    TargetType: "EFT.Player",
                    TargetMember: "get_InRaid",
                    FilePath: "/home/runner/work/MyMod/Patches/PatchA.cs",
                    Line: 88,
                    Column: 12),
            ]);

        var filtered = BaselineFilter.Apply(currentReport, snapshot);
        Assert.Equal(1, filtered.BaselinedDiagnosticsCount);
        Assert.Equal(1, filtered.TotalDiagnostics);
        Assert.Equal(1, filtered.WarningCount);
        Assert.Equal(88, Assert.Single(filtered.Diagnostics).Line);

        // Regression test (CWD-independence): scanning a subpath underneath Directory.GetCurrentDirectory()
        // against a foreign-machine baseline must compute identical common-ancestor relative paths and match!
        var cwdSubpathRoot = Path.Combine(Directory.GetCurrentDirectory(), "SubFolderMod");
        var cwdSubpathReport = new DoctorReport(
            Command: "scan",
            ScannedAssemblies: [Path.Combine(cwdSubpathRoot, "MyMod.csproj")],
            Capabilities: new ScanCapabilities(true, false, true, true),
            PatchResolution: null,
            Diagnostics:
            [
                new DoctorDiagnostic(
                    RuleId: RuleIds.Sptil008InlinedTarget,
                    Severity: DiagnosticSeverity.Warning,
                    Certainty: DiagnosticCertainty.ConfirmedTrap,
                    Message: "Same finding under CWD subpath",
                    RecommendedFix: "Fix",
                    AssemblyName: "MyMod",
                    AssemblyPath: Path.Combine(cwdSubpathRoot, "bin", "Release", "net10.0", "MyMod.dll"),
                    SourceType: "MyMod.PatchA",
                    SourceMember: "GetTargetMethod",
                    TargetAssembly: "Assembly-CSharp",
                    TargetType: "EFT.Player",
                    TargetMember: "get_InRaid",
                    FilePath: Path.Combine(cwdSubpathRoot, "Patches", "PatchA.cs"),
                    Line: 99,
                    Column: 5),
            ]);

        var cwdFiltered = BaselineFilter.Apply(cwdSubpathReport, snapshot);
        Assert.Equal(1, cwdFiltered.BaselinedDiagnosticsCount);
        Assert.Equal(0, cwdFiltered.TotalDiagnostics);

        // Reject truncated baseline (summary.omittedDiagnostics > 0)
        var truncatedReport = currentReport.Slice(limit: 1);
        string truncatedJson;
        using (var sw = new StringWriter())
        {
            ReportFormatter.Format(truncatedReport, ReportFormat.Json, sw);
            truncatedJson = sw.ToString();
        }

        Assert.Throws<InvalidDataException>(() => BaselineFilter.Parse(truncatedJson));
        Assert.Throws<InvalidDataException>(() => BaselineFilter.Parse("{ \"schemaVersion\": 2, \"diagnostics\": [] }"));
        Assert.Throws<InvalidDataException>(() => BaselineFilter.Parse("not json"));
    }

    [Fact]
    public void Baseline_AndInstallKindHints_AndBepInExNormalization_WorkEndToEnd()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_wave3_e2e_{Guid.NewGuid():N}");
        try
        {
            var spt5Dir = Path.Combine(tempRoot, "spt5");
            var bepInExDir = Path.Combine(spt5Dir, "BepInEx");
            var interopDir = Path.Combine(bepInExDir, "interop");
            Directory.CreateDirectory(interopDir);

            SyntheticAssemblyCompiler.WriteAssembly(
                interopDir,
                "Assembly-CSharp",
                """
                using System;
                namespace EFT
                {
                    public class Player
                    {
                        private static readonly IntPtr NativeMethodInfoPtr_Run = new IntPtr(1);
                        public void Run() { _ = NativeMethodInfoPtr_Run; }
                    }
                }
                """);
            File.WriteAllBytes(
                Path.Combine(spt5Dir, "GameAssembly.dll"),
                MetadataBinaryIndexesTests.BuildSyntheticPe64WithPdata([(0x1000u, 0x1040u, 0x3000u)]));

            // 1. Passing --spt-dir .../BepInEx normalizes cleanly up to SPT root (loads interop AND GameAssembly.dll .pdata!)
            using (var normalizedUniverse = InteropUniverse.Open(bepInExDir))
            {
                Assert.True(normalizedUniverse.Capabilities.InteropAssembliesLoaded);
                Assert.True(normalizedUniverse.Capabilities.PdataLoaded);
                Assert.Equal(SptInstallKind.Spt5Il2Cpp, normalizedUniverse.Capabilities.DetectedInstallKind);
            }

            // 2. SPT 4.1 Mono install detection vs unlaunched SPT 5.0 install detection
            var spt4MonoDir = Path.Combine(tempRoot, "spt4_mono");
            Directory.CreateDirectory(Path.Combine(spt4MonoDir, "EscapeFromTarkov_Data", "Managed"));
            using (var monoUniverse = InteropUniverse.Open(spt4MonoDir))
            {
                Assert.False(monoUniverse.Capabilities.InteropAssembliesLoaded);
                Assert.Equal(SptInstallKind.Spt4Mono, monoUniverse.Capabilities.DetectedInstallKind);
                var monoReport = new DoctorReport("scan", [], monoUniverse.Capabilities, null, []);
                using var sw = new StringWriter();
                ReportFormatter.Format(monoReport, ReportFormat.Text, sw);
                Assert.Contains("--spt4-dir", sw.ToString(), StringComparison.Ordinal);
                Assert.Contains("SPT 4.1 Mono", sw.ToString(), StringComparison.Ordinal);
            }

            var unlaunchedSpt5Dir = Path.Combine(tempRoot, "spt5_unlaunched");
            Directory.CreateDirectory(Path.Combine(unlaunchedSpt5Dir, "BepInEx"));
            File.WriteAllBytes(
                Path.Combine(unlaunchedSpt5Dir, "GameAssembly.dll"),
                MetadataBinaryIndexesTests.BuildSyntheticPe64WithPdata([(0x1000u, 0x1040u, 0x3000u)]));
            using (var unlaunchedUniverse = InteropUniverse.Open(unlaunchedSpt5Dir))
            {
                Assert.False(unlaunchedUniverse.Capabilities.InteropAssembliesLoaded);
                Assert.Equal(SptInstallKind.UnlaunchedSpt5Il2Cpp, unlaunchedUniverse.Capabilities.DetectedInstallKind);
                var unlaunchedReport = new DoctorReport("scan", [], unlaunchedUniverse.Capabilities, null, []);
                using var sw = new StringWriter();
                ReportFormatter.Format(unlaunchedReport, ReportFormat.Text, sw);
                Assert.Contains("unlaunched SPT 5.0", sw.ToString(), StringComparison.OrdinalIgnoreCase);
            }

            // 3. End-to-end --baseline inside scanned repo suppresses existing error -> exit 0 + BASELINE CLEAN, while refusing -o == --baseline
            var modDir = Path.Combine(tempRoot, "mod_repo");
            Directory.CreateDirectory(modDir);
            var csproj = Path.Combine(modDir, "LegacyMod.csproj");
            File.WriteAllText(
                csproj,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>netstandard2.1</TargetFramework>
                  </PropertyGroup>
                </Project>
                """);

            var baselinePath = Path.Combine(modDir, "doctor-baseline.json");
            using (var stdout = new StringWriter())
            using (var stderr = new StringWriter())
            {
                var exit1 = CliRunner.Run(
                    ["check-project", csproj, "--format", "json", "--fail-on", "none"],
                    stdout,
                    stderr,
                    getEnvironmentVariable: static _ => null);
                Assert.Equal(0, exit1);
                File.WriteAllText(baselinePath, stdout.ToString());
            }

            // Using baseline inside repo succeeds with exit 0 and BASELINE CLEAN
            using (var stdout = new StringWriter())
            using (var stderr = new StringWriter())
            {
                var exit2 = CliRunner.Run(
                    ["check-project", csproj, "--baseline", baselinePath, "--fail-on", "error"],
                    stdout,
                    stderr,
                    getEnvironmentVariable: static _ => null);
                Assert.Equal(0, exit2);
                Assert.Empty(stderr.ToString());
                Assert.Contains("BASELINE CLEAN", stdout.ToString(), StringComparison.Ordinal);
            }

            // Refusing -o or --sarif pointing to the same path as --baseline (even outside repo!)
            var outsideBaseline = Path.Combine(tempRoot, "outside-baseline.json");
            File.Copy(baselinePath, outsideBaseline);
            using (var stdout = new StringWriter())
            using (var stderr = new StringWriter())
            {
                var exit3 = CliRunner.Run(
                    ["check-project", csproj, "--baseline", outsideBaseline, "-o", outsideBaseline],
                    stdout,
                    stderr,
                    getEnvironmentVariable: static _ => null);
                Assert.Equal(2, exit3);
                Assert.Contains("--baseline", stderr.ToString(), StringComparison.Ordinal);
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
    public void SharedBodyGuardVerdict_AppearsInScanAndCheckPatches_AndNeverClaimsUnguardedOnAttributeFallback()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_wave3_sbg_{Guid.NewGuid():N}");
        try
        {
            var interopDir = Path.Combine(tempRoot, "BepInEx", "interop");
            var modDir = Path.Combine(tempRoot, "mod");
            Directory.CreateDirectory(interopDir);
            Directory.CreateDirectory(modDir);

            var coreBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "UnityEngine.CoreModule",
                """
                using System;
                namespace Il2CppInterop.Common.Attributes
                {
                    [AttributeUsage(AttributeTargets.Method)]
                    public sealed class SharedBodyAttribute : Attribute
                    {
                        public SharedBodyAttribute(string[] methods, int count) { }
                    }
                }
                namespace Il2CppInterop.Runtime.InteropTypes
                {
                    public class Il2CppObjectBase { public Il2CppObjectBase(IntPtr p) { } }
                }
                """);
            File.WriteAllBytes(Path.Combine(interopDir, "UnityEngine.CoreModule.dll"), coreBytes);

            var acsBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Assembly-CSharp",
                """
                using System;
                using Il2CppInterop.Common.Attributes;
                using Il2CppInterop.Runtime.InteropTypes;
                namespace EFT
                {
                    public class AlphaHost : Il2CppObjectBase
                    {
                        private static readonly IntPtr NativeMethodInfoPtr_Guarded = new IntPtr(1);
                        private static readonly IntPtr NativeMethodInfoPtr_AttrOnly = new IntPtr(2);
                        public AlphaHost(IntPtr p) : base(p) { }
                        public void Guarded() { _ = NativeMethodInfoPtr_Guarded; }

                        [SharedBody(new[] { "EFT.BetaHost.AttrOnly()" }, 2)]
                        public void AttrOnly() { _ = NativeMethodInfoPtr_AttrOnly; }
                    }

                    public class BetaHost : Il2CppObjectBase
                    {
                        private static readonly IntPtr NativeMethodInfoPtr_Guarded = new IntPtr(1);
                        public BetaHost(IntPtr p) : base(p) { }
                        public void Guarded() { _ = NativeMethodInfoPtr_Guarded; }
                    }

                    public static class PrimMath
                    {
                        private static readonly IntPtr NativeMethodInfoPtr_A = new IntPtr(1);
                        private static readonly IntPtr NativeMethodInfoPtr_B = new IntPtr(2);
                        public static int A(int x) { _ = NativeMethodInfoPtr_A; return x; }
                        public static int B(int x) { _ = NativeMethodInfoPtr_B; return x; }
                    }
                }
                """,
                [coreBytes]);
            var acsPath = Path.Combine(interopDir, "Assembly-CSharp.dll");
            File.WriteAllBytes(acsPath, acsBytes);

            int tokAlphaGuarded;
            int tokBetaGuarded;
            int tokPrimA;
            int tokPrimB;
            using (var idx = InteropAssemblyIndex.Load(acsPath))
            {
                tokAlphaGuarded = Assert.Single(idx.FindType("EFT.AlphaHost")!.FindMethods("Guarded")).MetadataToken;
                tokBetaGuarded = Assert.Single(idx.FindType("EFT.BetaHost")!.FindMethods("Guarded")).MetadataToken;
                tokPrimA = Assert.Single(idx.FindType("EFT.PrimMath")!.FindMethods("A")).MetadataToken;
                tokPrimB = Assert.Single(idx.FindType("EFT.PrimMath")!.FindMethods("B")).MetadataToken;
            }

            File.WriteAllBytes(
                Path.Combine(interopDir, "MethodAddressToToken.db"),
                MetadataBinaryIndexesTests.BuildSyntheticMethodAddressDb(
                    ["Assembly-CSharp"],
                    [
                        (0x2000L, tokAlphaGuarded, 0),
                        (0x2000L, tokBetaGuarded, 0),
                        (0x3000L, tokPrimA, 0),
                        (0x3000L, tokPrimB, 0),
                    ]));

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

            var modDll = SyntheticAssemblyCompiler.WriteAssembly(
                modDir,
                "SharedBodyMod",
                """
                using EFT;
                using HarmonyLib;
                namespace SharedBodyMod;

                [HarmonyPatch(typeof(AlphaHost), nameof(AlphaHost.Guarded))]
                public static class PatchGuarded
                {
                    [HarmonyPrefix]
                    public static void Prefix() { }
                }

                [HarmonyPatch(typeof(PrimMath), nameof(PrimMath.A))]
                public static class PatchUnguarded
                {
                    [HarmonyPrefix]
                    public static void Prefix() { }
                }

                [HarmonyPatch(typeof(AlphaHost), nameof(AlphaHost.AttrOnly))]
                public static class PatchAttrFallback
                {
                    [HarmonyPrefix]
                    public static void Prefix() { }
                }
                """,
                [coreBytes, acsBytes, harmonyBytes]);

            var report = PatchSafetyAnalyzer.Analyze([modDll], tempRoot);
            var sharedDiags = report.Diagnostics.Where(static d => d.RuleId == RuleIds.SharedNativeBody).ToList();
            Assert.Equal(3, sharedDiags.Count);

            var guardedDiag = Assert.Single(sharedDiags, static d => d.TargetMember == "Guarded");
            Assert.Contains("Win64SlotGuarded", guardedDiag.Message, StringComparison.Ordinal);
            Assert.Equal(DiagnosticSeverity.Info, guardedDiag.Severity);
            Assert.Equal(DiagnosticCertainty.ManualCheck, guardedDiag.Certainty);

            var unguardedDiag = Assert.Single(sharedDiags, static d => d.TargetMember == "A");
            Assert.Contains("Unguarded", unguardedDiag.Message, StringComparison.Ordinal);
            Assert.Equal(DiagnosticSeverity.Warning, unguardedDiag.Severity);
            Assert.Equal(DiagnosticCertainty.ConfirmedTrap, unguardedDiag.Certainty);

            // [SharedBody] fallback has targetRva == 0 -> must NEVER map NotApplicable to "Unguarded"!
            var attrDiag = Assert.Single(sharedDiags, static d => d.TargetMember == "AttrOnly");
            Assert.DoesNotContain("Unguarded", attrDiag.Message, StringComparison.Ordinal);
            Assert.Equal(DiagnosticSeverity.Warning, attrDiag.Severity);
            Assert.Equal(DiagnosticCertainty.ConfirmedTrap, attrDiag.Certainty);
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
    public void BaselineFilter_RejectsNonNumericAndOverflowingFieldsWithExit2_AndSupportsRedactedWorkspacePaths()
    {
        string[] malformedBaselines =
        [
            """{"schemaVersion":"1","diagnostics":[]}""",
            """{"schemaVersion":null,"diagnostics":[]}""",
            """{"schemaVersion":true,"diagnostics":[]}""",
            """{"schemaVersion":1.5,"diagnostics":[]}""",
            """{"schemaVersion":1,"summary":"bad","diagnostics":[]}""",
            """{"schemaVersion":1,"summary":{"omittedDiagnostics":null},"diagnostics":[]}""",
            """{"schemaVersion":1,"summary":{"omittedDiagnostics":"0"},"diagnostics":[]}""",
            """{"schemaVersion":1,"summary":{"omittedDiagnostics":1.5},"diagnostics":[]}""",
            """{"schemaVersion":1,"summary":{"omittedDiagnostics":-1},"diagnostics":[]}""",
            """{"schemaVersion":1,"summary":{"omittedDiagnostics":9999999999999},"diagnostics":[]}""",
        ];

        foreach (var badJson in malformedBaselines)
        {
            Assert.Throws<InvalidDataException>(() => BaselineFilter.Parse(badJson));
        }

        // End-to-end CLI must return clean exit 2 without falling into the unhandled exception crash banner
        var tempRoot = Path.Combine(Path.GetTempPath(), $"spt_baseline_untrusted_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            var modDir = Path.Combine(tempRoot, "mod");
            Directory.CreateDirectory(modDir);
            var csproj = Path.Combine(modDir, "Mod.csproj");
            File.WriteAllText(
                csproj,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>netstandard2.1</TargetFramework>
                  </PropertyGroup>
                </Project>
                """);

            foreach (var badJson in new[]
                     {
                         """{"schemaVersion":"1","diagnostics":[]}""",
                         """{"schemaVersion":1,"summary":{"omittedDiagnostics":null},"diagnostics":[]}""",
                         """{"schemaVersion":1,"summary":{"omittedDiagnostics":9999999999999},"diagnostics":[]}""",
                     })
            {
                var badBaselinePath = Path.Combine(tempRoot, $"bad_{Guid.NewGuid():N}.json");
                File.WriteAllText(badBaselinePath, badJson);

                using var stdout = new StringWriter();
                using var stderr = new StringWriter();
                var exit = CliRunner.Run(
                    ["check-project", csproj, "--baseline", badBaselinePath],
                    stdout,
                    stderr,
                    getEnvironmentVariable: static _ => null);
                Assert.Equal(2, exit);
                Assert.DoesNotContain("Unexpected error", stderr.ToString(), StringComparison.Ordinal);
                Assert.DoesNotContain("bug-report.yml", stderr.ToString(), StringComparison.Ordinal);
            }

            // Redacted baseline JSON (<WORKSPACE>/Patches/PatchA.cs) matches live workspace-relative diagnostics
            const string redactedBaselineJson = """
                {
                  "schemaVersion": 1,
                  "diagnostics": [
                    {
                      "ruleId": "SPTIL008",
                      "filePath": "<WORKSPACE>/Patches/PatchA.cs",
                      "assemblyName": "MyMod",
                      "sourceType": "MyMod.PatchA",
                      "sourceMember": "GetTargetMethod",
                      "targetAssembly": "Assembly-CSharp",
                      "targetType": "EFT.AbstractGame",
                      "targetMember": "get_InRaid"
                    }
                  ]
                }
                """;
            var snapshot = BaselineFilter.Parse(redactedBaselineJson);
            var liveReport = new DoctorReport(
                Command: "scan",
                ScannedAssemblies: [@"C:\repo\MyMod.csproj"],
                Capabilities: new ScanCapabilities(true, false, true, true),
                PatchResolution: null,
                Diagnostics:
                [
                    new DoctorDiagnostic(
                        RuleId: "SPTIL008",
                        Severity: DiagnosticSeverity.Warning,
                        Certainty: DiagnosticCertainty.ConfirmedTrap,
                        Message: "Inlined.",
                        RecommendedFix: "Fix.",
                        AssemblyName: "MyMod",
                        AssemblyPath: null,
                        SourceType: "MyMod.PatchA",
                        SourceMember: "GetTargetMethod",
                        TargetAssembly: "Assembly-CSharp",
                        TargetType: "EFT.AbstractGame",
                        TargetMember: "get_InRaid",
                        FilePath: @"C:\repo\Patches\PatchA.cs",
                        Line: 25),
                ]);

            var applied = BaselineFilter.Apply(liveReport, snapshot, baseDirectory: @"C:\repo");
            Assert.Empty(applied.Diagnostics);
            Assert.Equal(1, applied.BaselinedDiagnosticsCount);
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
