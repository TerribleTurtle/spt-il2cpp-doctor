using System.Text.Json;
using SptIl2CppDoctor.Core.Formatting;
using SptIl2CppDoctor.Core.Models;
using Xunit;

namespace SptIl2CppDoctor.Core.Tests;

public sealed class ReportFormatterTests
{
    [Fact]
    public void Format_PreservesThreeTierCertainty_AndEmitsValidSarifV210()
    {
        var diagnostics = new[]
        {
            new DoctorDiagnostic(
                RuleId: RuleIds.Sptil008InlinedTarget,
                Severity: DiagnosticSeverity.Warning,
                Certainty: DiagnosticCertainty.ConfirmedTrap,
                Message: "EFT.AbstractGame.get_InRaid() is inlined into 5 callers.",
                RecommendedFix: "Patch the callers listed in [InlinedInto.Callers].",
                AssemblyName: "SampleMod",
                AssemblyPath: @"C:\mods\SampleMod.dll",
                SourceType: "SampleMod.InRaidPatch",
                SourceMember: "GetTargetMethod",
                TargetAssembly: "Assembly-CSharp",
                TargetType: "EFT.AbstractGame",
                TargetMember: "get_InRaid"),
            new DoctorDiagnostic(
                RuleId: RuleIds.UnresolvedDynamicTarget,
                Severity: DiagnosticSeverity.Info,
                Certainty: DiagnosticCertainty.ManualCheck,
                Message: "GetTargetMethod uses dynamic LINQ reflection.",
                RecommendedFix: "Verify target registration in BepInEx/LogOutput.log.",
                AssemblyName: "SampleMod",
                AssemblyPath: @"C:\mods\SampleMod.dll",
                SourceType: "SampleMod.DynamicPatch",
                SourceMember: "GetTargetMethod",
                TargetAssembly: null,
                TargetType: null,
                TargetMember: null),
            new DoctorDiagnostic(
                RuleId: RuleIds.MovedAssembly,
                Severity: DiagnosticSeverity.Warning,
                Certainty: DiagnosticCertainty.ApiDiffHandoff,
                Message: "Type EFT.EPlayerSide moved from Assembly-CSharp to PlayerEnums.",
                RecommendedFix: "Reference PlayerEnums.dll (via EscapeFromTushonka.GameLibs 1.3.5.1+).",
                AssemblyName: "SampleMod",
                AssemblyPath: @"C:\mods\SampleMod.dll",
                SourceType: null,
                SourceMember: null,
                TargetAssembly: "PlayerEnums",
                TargetType: "EFT.EPlayerSide",
                TargetMember: null),
        };

        var report = new DoctorReport(
            Command: "check-patches",
            ScannedAssemblies: [@"C:\mods\SampleMod.dll"],
            Capabilities: new ScanCapabilities(
                InteropAssembliesLoaded: true,
                ReferenceStubsOnly: false,
                MethodAddressDbLoaded: true,
                PdataLoaded: true),
            PatchResolution: new PatchResolutionSummary(
                TotalPatches: 2,
                ResolvedPatches: 1,
                UnresolvedDynamicPatches: 1,
                MissingTargetPatches: 0,
                MatchedMethodAddressDbPatches: 1),
            Diagnostics: diagnostics);

        // 1. Text format includes all 3 certainty labels
        var text = Render(report, ReportFormat.Text);
        Assert.Contains("[Warning][ConfirmedTrap] SPTIL008", text, StringComparison.Ordinal);
        Assert.Contains("[Info][ManualCheck] UNRESOLVED_DYNAMIC_TARGET", text, StringComparison.Ordinal);
        Assert.Contains("[Warning][ApiDiffHandoff] MOVED_ASSEMBLY", text, StringComparison.Ordinal);

        // 2. JSON format includes summary counts and per-diagnostic certainty strings
        var json = Render(report, ReportFormat.Json);
        using var jsonDoc = JsonDocument.Parse(json);
        var jsonRoot = jsonDoc.RootElement;
        Assert.Equal("1.0", jsonRoot.GetProperty("schemaVersion").GetString());
        var summary = jsonRoot.GetProperty("summary");
        Assert.Equal(3, summary.GetProperty("totalDiagnostics").GetInt32());
        Assert.Equal(1, summary.GetProperty("confirmedTrapCount").GetInt32());
        Assert.Equal(1, summary.GetProperty("manualCheckCount").GetInt32());
        Assert.Equal(1, summary.GetProperty("apiDiffHandoffCount").GetInt32());
        var firstDiag = jsonRoot.GetProperty("diagnostics")[0];
        Assert.Equal("ConfirmedTrap", firstDiag.GetProperty("certainty").GetString());

        // 3. SARIF v2.1.0 strict schema checks
        var sarif = Render(report, ReportFormat.Sarif);
        using var sarifDoc = JsonDocument.Parse(sarif);
        var sarifRoot = sarifDoc.RootElement;
        Assert.Equal("2.1.0", sarifRoot.GetProperty("version").GetString());
        Assert.Equal("https://json.schemastore.org/sarif-2.1.0.json", sarifRoot.GetProperty("$schema").GetString());

        var run = sarifRoot.GetProperty("runs")[0];
        var driver = run.GetProperty("tool").GetProperty("driver");
        Assert.Equal("spt-il2cpp-doctor", driver.GetProperty("name").GetString());
        var rules = driver.GetProperty("rules");
        Assert.Equal(3, rules.GetArrayLength());

        var results = run.GetProperty("results");
        Assert.Equal(3, results.GetArrayLength());

        // Verify Info maps to SARIF "note" (never invalid "info"), ruleIndex aligns with rules[], and URI uses forward slashes
        var validLevels = new HashSet<string>(StringComparer.Ordinal) { "none", "note", "warning", "error" };
        for (var i = 0; i < results.GetArrayLength(); i++)
        {
            var result = results[i];
            var level = result.GetProperty("level").GetString()!;
            Assert.Contains(level, validLevels);

            var ruleId = result.GetProperty("ruleId").GetString()!;
            var ruleIndex = result.GetProperty("ruleIndex").GetInt32();
            Assert.Equal(ruleId, rules[ruleIndex].GetProperty("id").GetString());

            var uri = result.GetProperty("locations")[0]
                .GetProperty("physicalLocation")
                .GetProperty("artifactLocation")
                .GetProperty("uri")
                .GetString()!;
            Assert.DoesNotContain("\\", uri, StringComparison.Ordinal);

            var certainty = result.GetProperty("properties").GetProperty("certainty").GetString();
            Assert.False(string.IsNullOrWhiteSpace(certainty));
        }

        Assert.Equal("note", results[1].GetProperty("level").GetString());
        Assert.Equal("ManualCheck", results[1].GetProperty("properties").GetProperty("certainty").GetString());
    }

    private static string Render(DoctorReport report, ReportFormat format)
    {
        using var sw = new StringWriter();
        ReportFormatter.Format(report, format, sw);
        return sw.ToString();
    }
}
