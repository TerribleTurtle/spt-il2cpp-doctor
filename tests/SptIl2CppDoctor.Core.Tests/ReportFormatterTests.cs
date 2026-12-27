using System.Text.Json;
using SptIl2CppDoctor.Core.Formatting;
using SptIl2CppDoctor.Core.Models;
using Xunit;

namespace SptIl2CppDoctor.Core.Tests;

public sealed class ReportFormatterTests
{
    [Fact]
    public void Format_PreservesThreeTierCertainty_IntegerSchemaV1_AndEmitsValidSarifV210()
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
                AssemblyPath: @"C:\mods\SampleMod\bin\SampleMod.dll",
                SourceType: "SampleMod.InRaidPatch",
                SourceMember: "GetTargetMethod",
                TargetAssembly: "Assembly-CSharp",
                TargetType: "EFT.AbstractGame",
                TargetMember: "get_InRaid",
                FilePath: @"C:\mods\SampleMod\Patches\InRaidPatch.cs",
                Line: 24,
                Column: 16,
                EndLine: 26),
            new DoctorDiagnostic(
                RuleId: RuleIds.UnresolvedDynamicTarget,
                Severity: DiagnosticSeverity.Info,
                Certainty: DiagnosticCertainty.ManualCheck,
                Message: "GetTargetMethod uses dynamic LINQ reflection.",
                RecommendedFix: "Verify target registration in BepInEx/LogOutput.log.",
                AssemblyName: "SampleMod",
                AssemblyPath: @"C:\mods\SampleMod\bin\SampleMod.dll",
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
                AssemblyPath: @"C:\mods\SampleMod\bin\SampleMod.dll",
                SourceType: null,
                SourceMember: null,
                TargetAssembly: "PlayerEnums",
                TargetType: "EFT.EPlayerSide",
                TargetMember: null),
        };

        var report = new DoctorReport(
            Command: "scan",
            ScannedAssemblies: [@"C:\mods\SampleMod\SampleMod.csproj", @"C:\mods\SampleMod\bin\SampleMod.dll"],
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

        // 1. Text format includes all 3 certainty labels in ConfirmedTrap -> ApiDiffHandoff -> ManualCheck order, clickable path:line:col, and Status:/Next:
        var text = Render(report, ReportFormat.Text, baseDirectory: @"C:\mods");
        Assert.Contains("[Warning][ConfirmedTrap] SPTIL008", text, StringComparison.Ordinal);
        Assert.Contains("[Warning][ApiDiffHandoff] MOVED_ASSEMBLY", text, StringComparison.Ordinal);
        Assert.Contains("[Info][ManualCheck] UNRESOLVED_DYNAMIC_TARGET", text, StringComparison.Ordinal);
        Assert.DoesNotContain("\u001b[", text, StringComparison.Ordinal);

        var trapIdx = text.IndexOf("[Warning][ConfirmedTrap] SPTIL008", StringComparison.Ordinal);
        var diffIdx = text.IndexOf("[Warning][ApiDiffHandoff] MOVED_ASSEMBLY", StringComparison.Ordinal);
        var manualIdx = text.IndexOf("[Info][ManualCheck] UNRESOLVED_DYNAMIC_TARGET", StringComparison.Ordinal);
        Assert.True(trapIdx < diffIdx && diffIdx < manualIdx, "Text output must order ConfirmedTrap -> ApiDiffHandoff -> ManualCheck.");
        Assert.Contains("SampleMod/Patches/InRaidPatch.cs:24:16", text, StringComparison.Ordinal);
        Assert.Contains("Status:", text, StringComparison.Ordinal);
        Assert.Contains("Next:", text, StringComparison.Ordinal);

        // 2. Markdown format preserves certainty ordering, clickable path:line:col, zero ANSI escapes, and Status:/Next:
        var markdown = Render(report, ReportFormat.Markdown, baseDirectory: @"C:\mods");
        Assert.DoesNotContain("\u001b[", markdown, StringComparison.Ordinal);
        var mdTrapIdx = markdown.IndexOf("SPTIL008", StringComparison.Ordinal);
        var mdDiffIdx = markdown.IndexOf("MOVED_ASSEMBLY", StringComparison.Ordinal);
        var mdManualIdx = markdown.IndexOf("UNRESOLVED_DYNAMIC_TARGET", StringComparison.Ordinal);
        Assert.True(mdTrapIdx < mdDiffIdx && mdDiffIdx < mdManualIdx, "Markdown output must order ConfirmedTrap -> ApiDiffHandoff -> ManualCheck.");
        Assert.Contains("SampleMod/Patches/InRaidPatch.cs:24:16", markdown, StringComparison.Ordinal);
        Assert.Contains("Status:", markdown, StringComparison.Ordinal);
        Assert.Contains("Next:", markdown, StringComparison.Ordinal);

        // 3. JSON format emits integer schemaVersion: 1, returned/omitted summary counts, and separated assemblyPath/filePath + 1-based line/column/endLine + category
        var json = Render(report, ReportFormat.Json);
        using var jsonDoc = JsonDocument.Parse(json);
        var jsonRoot = jsonDoc.RootElement;
        var schemaProp = jsonRoot.GetProperty("schemaVersion");
        Assert.Equal(JsonValueKind.Number, schemaProp.ValueKind);
        Assert.Equal(1, schemaProp.GetInt32());

        var summary = jsonRoot.GetProperty("summary");
        Assert.Equal(3, summary.GetProperty("totalDiagnostics").GetInt32());
        Assert.Equal(3, summary.GetProperty("returnedDiagnostics").GetInt32());
        Assert.Equal(0, summary.GetProperty("omittedDiagnostics").GetInt32());
        Assert.Equal(1, summary.GetProperty("confirmedTrapCount").GetInt32());
        Assert.Equal(1, summary.GetProperty("manualCheckCount").GetInt32());
        Assert.Equal(1, summary.GetProperty("apiDiffHandoffCount").GetInt32());

        var firstDiag = jsonRoot.GetProperty("diagnostics")[0];
        Assert.Equal("ConfirmedTrap", firstDiag.GetProperty("certainty").GetString());
        Assert.Equal("Patching", firstDiag.GetProperty("category").GetString());
        Assert.Equal(@"C:\mods\SampleMod\bin\SampleMod.dll", firstDiag.GetProperty("assemblyPath").GetString());
        Assert.Equal(@"C:\mods\SampleMod\Patches\InRaidPatch.cs", firstDiag.GetProperty("filePath").GetString());
        Assert.Equal(24, firstDiag.GetProperty("line").GetInt32());
        Assert.Equal(16, firstDiag.GetProperty("column").GetInt32());
        Assert.Equal(26, firstDiag.GetProperty("endLine").GetInt32());

        var thirdDiag = jsonRoot.GetProperty("diagnostics")[2];
        Assert.Equal(JsonValueKind.Null, thirdDiag.GetProperty("filePath").ValueKind);
        Assert.Equal(JsonValueKind.Null, thirdDiag.GetProperty("line").ValueKind);

        // 4. SARIF v2.1.0 strict schema checks (%SRCROOT%, physicalLocation.region, rules[].helpUri, partialFingerprints)
        var sarif = Render(report, ReportFormat.Sarif, baseDirectory: @"C:\mods");
        using var sarifDoc = JsonDocument.Parse(sarif);
        var sarifRoot = sarifDoc.RootElement;
        Assert.Equal("2.1.0", sarifRoot.GetProperty("version").GetString());
        Assert.Equal("https://json.schemastore.org/sarif-2.1.0.json", sarifRoot.GetProperty("$schema").GetString());

        var run = sarifRoot.GetProperty("runs")[0];
        var srcRootUri = run.GetProperty("originalUriBaseIds").GetProperty("%SRCROOT%").GetProperty("uri").GetString()!;
        Assert.StartsWith("file:///", srcRootUri, StringComparison.Ordinal);
        Assert.EndsWith("/", srcRootUri, StringComparison.Ordinal);

        var driver = run.GetProperty("tool").GetProperty("driver");
        Assert.Equal("spt-il2cpp-doctor", driver.GetProperty("name").GetString());
        var rules = driver.GetProperty("rules");
        Assert.Equal(3, rules.GetArrayLength());

        foreach (var rule in rules.EnumerateArray())
        {
            var id = rule.GetProperty("id").GetString()!;
            var helpUri = rule.GetProperty("helpUri").GetString()!;
            Assert.Equal($"https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/docs/RULES.md#{id.ToLowerInvariant()}", helpUri);
            Assert.False(string.IsNullOrWhiteSpace(rule.GetProperty("help").GetProperty("markdown").GetString()));
        }

        var results = run.GetProperty("results");
        Assert.Equal(3, results.GetArrayLength());

        var validLevels = new HashSet<string>(StringComparer.Ordinal) { "none", "note", "warning", "error" };
        for (var i = 0; i < results.GetArrayLength(); i++)
        {
            var result = results[i];
            var level = result.GetProperty("level").GetString()!;
            Assert.Contains(level, validLevels);

            var ruleId = result.GetProperty("ruleId").GetString()!;
            var ruleIndex = result.GetProperty("ruleIndex").GetInt32();
            Assert.Equal(ruleId, rules[ruleIndex].GetProperty("id").GetString());

            var artifactLoc = result.GetProperty("locations")[0]
                .GetProperty("physicalLocation")
                .GetProperty("artifactLocation");
            var uri = artifactLoc.GetProperty("uri").GetString()!;
            Assert.DoesNotContain("\\", uri, StringComparison.Ordinal);
            Assert.Equal("%SRCROOT%", artifactLoc.GetProperty("uriBaseId").GetString());

            var fp = result.GetProperty("partialFingerprints").GetProperty("primaryLocationLineHash").GetString();
            Assert.False(string.IsNullOrWhiteSpace(fp));

            var certainty = result.GetProperty("properties").GetProperty("certainty").GetString();
            Assert.False(string.IsNullOrWhiteSpace(certainty));
        }

        var firstPhysical = results[0].GetProperty("locations")[0].GetProperty("physicalLocation");
        Assert.Equal("SampleMod/Patches/InRaidPatch.cs", firstPhysical.GetProperty("artifactLocation").GetProperty("uri").GetString());
        var firstRegion = firstPhysical.GetProperty("region");
        Assert.Equal(24, firstRegion.GetProperty("startLine").GetInt32());
        Assert.Equal(16, firstRegion.GetProperty("startColumn").GetInt32());
        Assert.Equal(26, firstRegion.GetProperty("endLine").GetInt32());

        // Binary-only diagnostic without Line must omit physicalLocation.region entirely
        var binaryPhysical = results[2].GetProperty("locations")[0].GetProperty("physicalLocation");
        Assert.Equal("SampleMod/bin/SampleMod.dll", binaryPhysical.GetProperty("artifactLocation").GetProperty("uri").GetString());
        Assert.False(binaryPhysical.TryGetProperty("region", out _));

        Assert.Equal("note", results[1].GetProperty("level").GetString());
        Assert.Equal("ManualCheck", results[1].GetProperty("properties").GetProperty("certainty").GetString());
    }

    [Fact]
    public void TextAndMarkdown_TruncateApiDiffHandoffAt20RowsWithPerRuleOmittedSummary_AndHonorFullOverride()
    {
        var diagnostics = new List<DoctorDiagnostic>
        {
            new(
                RuleId: RuleIds.Sptil001BaseUnityPluginOnIl2Cpp,
                Severity: DiagnosticSeverity.Error,
                Certainty: DiagnosticCertainty.ConfirmedTrap,
                Message: "Plugin inherits BaseUnityPlugin.",
                RecommendedFix: "Inherit BasePlugin.",
                AssemblyName: "Mod",
                AssemblyPath: null,
                SourceType: "Mod.Plugin",
                SourceMember: null,
                TargetAssembly: null,
                TargetType: null,
                TargetMember: null,
                FilePath: @"C:\repo\Mod\Plugin.cs",
                Line: 10,
                Column: 14),
        };

        for (var i = 1; i <= 20; i++)
        {
            diagnostics.Add(new DoctorDiagnostic(
                RuleId: RuleIds.MissingType,
                Severity: DiagnosticSeverity.Error,
                Certainty: DiagnosticCertainty.ApiDiffHandoff,
                Message: $"Removed type VisibleType{i:D2}.",
                RecommendedFix: "Migrate type.",
                AssemblyName: "Mod",
                AssemblyPath: @"C:\repo\Mod\Mod.dll",
                SourceType: null,
                SourceMember: null,
                TargetAssembly: "Assembly-CSharp",
                TargetType: $"EFT.VisibleType{i:D2}",
                TargetMember: null));
        }

        // 5 omitted ApiDiffHandoff rows: 3 MISSING_MEMBER + 2 MOVED_ASSEMBLY
        for (var i = 1; i <= 3; i++)
        {
            diagnostics.Add(new DoctorDiagnostic(
                RuleId: RuleIds.MissingMember,
                Severity: DiagnosticSeverity.Error,
                Certainty: DiagnosticCertainty.ApiDiffHandoff,
                Message: $"Removed member HiddenMember{i}.",
                RecommendedFix: "Update member.",
                AssemblyName: "Mod",
                AssemblyPath: @"C:\repo\Mod\Mod.dll",
                SourceType: null,
                SourceMember: null,
                TargetAssembly: "Assembly-CSharp",
                TargetType: "EFT.Player",
                TargetMember: $"HiddenMember{i}"));
        }

        for (var i = 1; i <= 2; i++)
        {
            diagnostics.Add(new DoctorDiagnostic(
                RuleId: RuleIds.MovedAssembly,
                Severity: DiagnosticSeverity.Warning,
                Certainty: DiagnosticCertainty.ApiDiffHandoff,
                Message: $"Moved type HiddenMoved{i}.",
                RecommendedFix: "Reference split assembly.",
                AssemblyName: "Mod",
                AssemblyPath: @"C:\repo\Mod\Mod.dll",
                SourceType: null,
                SourceMember: null,
                TargetAssembly: "PlayerEnums",
                TargetType: $"EFT.HiddenMoved{i}",
                TargetMember: null));
        }

        var report = new DoctorReport(
            Command: "scan",
            ScannedAssemblies: [@"C:\repo\Mod\Mod.dll"],
            Capabilities: new ScanCapabilities(true, false, false, false),
            PatchResolution: null,
            Diagnostics: diagnostics);

        foreach (var fmt in new[] { ReportFormat.Text, ReportFormat.Markdown })
        {
            var capped = Render(report, fmt, full: false, baseDirectory: @"C:\repo");
            Assert.Contains("VisibleType01", capped, StringComparison.Ordinal);
            Assert.Contains("VisibleType20", capped, StringComparison.Ordinal);
            Assert.DoesNotContain("HiddenMember1", capped, StringComparison.Ordinal);
            Assert.DoesNotContain("HiddenMoved1", capped, StringComparison.Ordinal);
            Assert.Contains("5 more", capped, StringComparison.Ordinal);
            Assert.Contains("MISSING_MEMBER=3, MOVED_ASSEMBLY=2", capped, StringComparison.Ordinal);

            var uncapped = Render(report, fmt, full: true, baseDirectory: @"C:\repo");
            Assert.Contains("VisibleType20", uncapped, StringComparison.Ordinal);
            Assert.Contains("HiddenMember3", uncapped, StringComparison.Ordinal);
            Assert.Contains("HiddenMoved2", uncapped, StringComparison.Ordinal);
            Assert.DoesNotContain("MISSING_MEMBER=3, MOVED_ASSEMBLY=2", uncapped, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void SarifAndSymbolRenderers_ProduceRootIndependentFingerprints_EscapeSpaces_AndEmitIntegerSymbolSchemaV1()
    {
        static DoctorReport BuildAtRoot(string rootDir) =>
            new(
                Command: "scan",
                ScannedAssemblies: [Path.Combine(rootDir, "My Mod", "Sample.csproj")],
                Capabilities: new ScanCapabilities(true, false, false, false),
                PatchResolution: null,
                Diagnostics:
                [
                    new DoctorDiagnostic(
                        RuleId: RuleIds.Sptil014AddDisposableDelegateBinding,
                        Severity: DiagnosticSeverity.Warning,
                        Certainty: DiagnosticCertainty.ConfirmedTrap,
                        Message: "Generic AddDisposable<Action> bound managed delegate.",
                        RecommendedFix: "Cast callback to Il2CppSystem.Action.",
                        AssemblyName: "Sample",
                        AssemblyPath: null,
                        SourceType: "Sample.UiView",
                        SourceMember: "Show",
                        TargetAssembly: null,
                        TargetType: null,
                        TargetMember: null,
                        FilePath: Path.Combine(rootDir, "My Mod", "Ui View.cs"),
                        Line: 18,
                        Column: 9,
                        EndLine: 18),
                    new DoctorDiagnostic(
                        RuleId: RuleIds.Sptil014AddDisposableDelegateBinding,
                        Severity: DiagnosticSeverity.Warning,
                        Certainty: DiagnosticCertainty.ConfirmedTrap,
                        Message: "Generic AddDisposable<Action> bound managed delegate.",
                        RecommendedFix: "Cast callback to Il2CppSystem.Action.",
                        AssemblyName: "Sample",
                        AssemblyPath: null,
                        SourceType: "Sample.UiView",
                        SourceMember: "Show",
                        TargetAssembly: null,
                        TargetType: null,
                        TargetMember: null,
                        FilePath: Path.Combine(rootDir, "My Mod", "Ui View.cs"),
                        Line: 19,
                        Column: 9,
                        EndLine: 19),
                ]);

        var sarifA = Render(BuildAtRoot(@"C:\workspace_alpha"), ReportFormat.Sarif, baseDirectory: @"C:\workspace_alpha");
        var sarifB = Render(BuildAtRoot(@"C:\workspace_beta"), ReportFormat.Sarif, baseDirectory: @"C:\workspace_beta");

        using var docA = JsonDocument.Parse(sarifA);
        using var docB = JsonDocument.Parse(sarifB);
        var resA = docA.RootElement.GetProperty("runs")[0].GetProperty("results");
        var resB = docB.RootElement.GetProperty("runs")[0].GetProperty("results");

        var uri0 = resA[0].GetProperty("locations")[0].GetProperty("physicalLocation").GetProperty("artifactLocation").GetProperty("uri").GetString()!;
        Assert.Equal("My%20Mod/Ui%20View.cs", uri0);

        var fpA0 = resA[0].GetProperty("partialFingerprints").GetProperty("primaryLocationLineHash").GetString()!;
        var fpA1 = resA[1].GetProperty("partialFingerprints").GetProperty("primaryLocationLineHash").GetString()!;
        var fpB0 = resB[0].GetProperty("partialFingerprints").GetProperty("primaryLocationLineHash").GetString()!;

        Assert.NotEqual(fpA0, fpA1);
        Assert.Equal(fpA0, fpB0);

        var symbolReport = new SymbolMappingReport(
            TargetQuery: "EFT.LocalGame.smethod_8",
            Entries: []);
        using var symWriter = new StringWriter();
        ReportFormatter.Format(symbolReport, ReportFormat.Json, symWriter);
        using var symDoc = JsonDocument.Parse(symWriter.ToString());
        var symSchema = symDoc.RootElement.GetProperty("schemaVersion");
        Assert.Equal(JsonValueKind.Number, symSchema.ValueKind);
        Assert.Equal(1, symSchema.GetInt32());
    }

    [Fact]
    public void TextReportRenderer_GatesAnsiStrictlyOnLiveUnredirectedConsoleOutAndNoColor()
    {
        using var sw = new StringWriter();

        // 1. Non-Console.Out writers never receive ANSI codes even when unredirected and NO_COLOR is unset
        Assert.False(TextReportRenderer.ShouldUseAnsiColor(
            sw,
            isLiveConsoleOut: false,
            isOutputRedirected: false,
            getEnvironmentVariable: static _ => null));

        // 2. Redirected Console.Out never receives ANSI codes
        Assert.False(TextReportRenderer.ShouldUseAnsiColor(
            Console.Out,
            isLiveConsoleOut: true,
            isOutputRedirected: true,
            getEnvironmentVariable: static _ => null));

        // 3. Non-empty NO_COLOR disables ANSI even on live unredirected Console.Out
        Assert.False(TextReportRenderer.ShouldUseAnsiColor(
            Console.Out,
            isLiveConsoleOut: true,
            isOutputRedirected: false,
            getEnvironmentVariable: static key => key == "NO_COLOR" ? "1" : null));

        // 4. TERM=dumb disables ANSI
        Assert.False(TextReportRenderer.ShouldUseAnsiColor(
            Console.Out,
            isLiveConsoleOut: true,
            isOutputRedirected: false,
            getEnvironmentVariable: static key => key == "TERM" ? "dumb" : null));

        // 5. Empty NO_COLOR ("") on live unredirected Console.Out permits ANSI per no-color.org spec
        Assert.True(TextReportRenderer.ShouldUseAnsiColor(
            Console.Out,
            isLiveConsoleOut: true,
            isOutputRedirected: false,
            getEnvironmentVariable: static key => key == "NO_COLOR" ? string.Empty : null));

        var report = new DoctorReport(
            Command: "check-project",
            ScannedAssemblies: [@"C:\repo\Mod.csproj"],
            Capabilities: new ScanCapabilities(false, false, false, false),
            PatchResolution: null,
            Diagnostics:
            [
                new DoctorDiagnostic(
                    RuleId: RuleIds.TargetFrameworkMismatch,
                    Severity: DiagnosticSeverity.Error,
                    Certainty: DiagnosticCertainty.ConfirmedTrap,
                    Message: "Project targets netstandard2.1.",
                    RecommendedFix: "Set <TargetFramework>net10.0</TargetFramework>.",
                    AssemblyName: "Mod",
                    AssemblyPath: null,
                    SourceType: "PropertyGroup",
                    SourceMember: "TargetFramework",
                    TargetAssembly: null,
                    TargetType: null,
                    TargetMember: null,
                    FilePath: @"C:\repo\Mod.csproj",
                    Line: 3,
                    Column: 6),
            ]);

        using var ansiWriter = new StringWriter();
        TextReportRenderer.Render(report, ansiWriter, baseDirectory: @"C:\repo", useAnsi: true);
        var ansiText = ansiWriter.ToString();
        Assert.Contains("\u001b[31m", ansiText, StringComparison.Ordinal);
        Assert.Contains("\u001b[0m", ansiText, StringComparison.Ordinal);

        using var plainWriter = new StringWriter();
        TextReportRenderer.Render(report, plainWriter, baseDirectory: @"C:\repo", useAnsi: false);
        Assert.DoesNotContain("\u001b[", plainWriter.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void TextAndMarkdown_EmitPlainEnglishCheckScopeAndPatchResolution_WhileJsonPreservesStructuredFields()
    {
        var fullReport = new DoctorReport(
            Command: "scan",
            ScannedAssemblies: [@"C:\mods\SampleMod\bin\SampleMod.dll"],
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
            Diagnostics: []);

        foreach (var format in new[] { ReportFormat.Text, ReportFormat.Markdown })
        {
            var rendered = Render(fullReport, format, baseDirectory: @"C:\mods");
            AssertNoRawHeaderTokens(rendered);
            Assert.Contains("Check scope:", rendered, StringComparison.Ordinal);
            Assert.Contains("Full SPT 5.0 checks", rendered, StringComparison.Ordinal);
            Assert.Contains("MethodAddressToToken.db", rendered, StringComparison.Ordinal);
            Assert.Contains("GameAssembly.dll .pdata", rendered, StringComparison.Ordinal);
            Assert.Contains("1/2 resolved (50.0%)", rendered, StringComparison.Ordinal);
            Assert.Contains("1 dynamic, 0 missing, 1 verified in native RVA map", rendered, StringComparison.Ordinal);
        }

        // JSON must preserve every structured capability and patchResolution field unchanged
        var json = Render(fullReport, ReportFormat.Json);
        using var doc = JsonDocument.Parse(json);
        var caps = doc.RootElement.GetProperty("capabilities");
        Assert.True(caps.GetProperty("interopAssembliesLoaded").GetBoolean());
        Assert.False(caps.GetProperty("referenceStubsOnly").GetBoolean());
        Assert.True(caps.GetProperty("methodAddressDbLoaded").GetBoolean());
        Assert.True(caps.GetProperty("pdataLoaded").GetBoolean());

        var pr = doc.RootElement.GetProperty("patchResolution");
        Assert.Equal(2, pr.GetProperty("totalPatches").GetInt32());
        Assert.Equal(1, pr.GetProperty("resolvedPatches").GetInt32());
        Assert.Equal(1, pr.GetProperty("unresolvedDynamicPatches").GetInt32());
        Assert.Equal(0, pr.GetProperty("missingTargetPatches").GetInt32());
        Assert.Equal(1, pr.GetProperty("matchedMethodAddressDbPatches").GetInt32());
        Assert.Equal(0.5, pr.GetProperty("resolutionRate").GetDouble());
    }

    [Fact]
    public void TextAndMarkdown_DescribeRefStubsPartialAndMissingSpt5DirDegradedStatesClearly()
    {
        // 1. NuGet reference stubs only
        var refStubsReport = new DoctorReport(
            Command: "scan",
            ScannedAssemblies: [@"C:\mods\SampleMod\SampleMod.dll"],
            Capabilities: new ScanCapabilities(
                InteropAssembliesLoaded: true,
                ReferenceStubsOnly: true,
                MethodAddressDbLoaded: false,
                PdataLoaded: false),
            PatchResolution: new PatchResolutionSummary(0, 0, 0, 0, 0),
            Diagnostics: []);

        foreach (var format in new[] { ReportFormat.Text, ReportFormat.Markdown })
        {
            var rendered = Render(refStubsReport, format, baseDirectory: @"C:\mods");
            AssertNoRawHeaderTokens(rendered);
            Assert.Contains("Partial SPT 5.0 checks", rendered, StringComparison.Ordinal);
            Assert.Contains("reference stubs only", rendered, StringComparison.Ordinal);
            Assert.Contains("--spt-dir", rendered, StringComparison.Ordinal);
            Assert.Contains("0 Harmony patches found.", rendered, StringComparison.Ordinal);
        }

        using (var refJson = JsonDocument.Parse(Render(refStubsReport, ReportFormat.Json)))
        {
            var caps = refJson.RootElement.GetProperty("capabilities");
            Assert.True(caps.GetProperty("interopAssembliesLoaded").GetBoolean());
            Assert.True(caps.GetProperty("referenceStubsOnly").GetBoolean());
            Assert.False(caps.GetProperty("methodAddressDbLoaded").GetBoolean());
            Assert.False(caps.GetProperty("pdataLoaded").GetBoolean());
        }

        // 2. Partial interop: MethodAddressToToken.db loaded, .pdata missing
        var missingPdataReport = new DoctorReport(
            Command: "check-patches",
            ScannedAssemblies: [@"C:\mods\SampleMod\SampleMod.dll"],
            Capabilities: new ScanCapabilities(true, false, true, false),
            PatchResolution: null,
            Diagnostics: []);

        foreach (var format in new[] { ReportFormat.Text, ReportFormat.Markdown })
        {
            var rendered = Render(missingPdataReport, format, baseDirectory: @"C:\mods");
            AssertNoRawHeaderTokens(rendered);
            Assert.Contains("Partial SPT 5.0 checks", rendered, StringComparison.Ordinal);
            Assert.Contains("GameAssembly.dll .pdata not loaded", rendered, StringComparison.Ordinal);
        }

        // 3. Partial interop: .pdata loaded, MethodAddressToToken.db missing
        var missingDbReport = new DoctorReport(
            Command: "check-patches",
            ScannedAssemblies: [@"C:\mods\SampleMod\SampleMod.dll"],
            Capabilities: new ScanCapabilities(true, false, false, true),
            PatchResolution: null,
            Diagnostics: []);

        foreach (var format in new[] { ReportFormat.Text, ReportFormat.Markdown })
        {
            var rendered = Render(missingDbReport, format, baseDirectory: @"C:\mods");
            AssertNoRawHeaderTokens(rendered);
            Assert.Contains("Partial SPT 5.0 checks", rendered, StringComparison.Ordinal);
            Assert.Contains("MethodAddressToToken.db not loaded", rendered, StringComparison.Ordinal);
        }

        // 4. Unbuilt project with interop loaded
        var unbuiltReport = new DoctorReport(
            Command: "scan",
            ScannedAssemblies: [@"C:\mods\SampleMod\SampleMod.csproj"],
            Capabilities: new ScanCapabilities(true, false, false, false),
            PatchResolution: null,
            Diagnostics:
            [
                new DoctorDiagnostic(
                    RuleId: RuleIds.UnbuiltProjectAssembly,
                    Severity: DiagnosticSeverity.Info,
                    Certainty: DiagnosticCertainty.ManualCheck,
                    Message: "No compiled output assembly found.",
                    RecommendedFix: "Run 'dotnet build'.",
                    AssemblyName: "SampleMod",
                    AssemblyPath: null,
                    SourceType: null,
                    SourceMember: null,
                    TargetAssembly: null,
                    TargetType: null,
                    TargetMember: null,
                    FilePath: @"C:\mods\SampleMod\SampleMod.csproj"),
            ]);

        foreach (var format in new[] { ReportFormat.Text, ReportFormat.Markdown })
        {
            var rendered = Render(unbuiltReport, format, baseDirectory: @"C:\mods");
            AssertNoRawHeaderTokens(rendered);
            Assert.Contains("Partial SPT 5.0 checks", rendered, StringComparison.Ordinal);
            Assert.Contains("dotnet build", rendered, StringComparison.Ordinal);
        }

        // 4a. Sliced unbuilt project (ManualCheck filtered out) must still not blame --spt-dir
        var slicedUnbuiltReport = unbuiltReport.Slice(
            certainties: new HashSet<DiagnosticCertainty> { DiagnosticCertainty.ConfirmedTrap });

        foreach (var format in new[] { ReportFormat.Text, ReportFormat.Markdown })
        {
            var rendered = Render(slicedUnbuiltReport, format, baseDirectory: @"C:\mods");
            AssertNoRawHeaderTokens(rendered);
            Assert.Contains("no compiled mod .dll scanned", rendered, StringComparison.Ordinal);
            Assert.DoesNotContain("pass full --spt-dir", rendered, StringComparison.Ordinal);
        }

        // 4b. Interop DLLs only without MethodAddressToToken.db or .pdata (built project / interop-only folder)
        var interopOnlyReport = new DoctorReport(
            Command: "scan",
            ScannedAssemblies: [@"C:\mods\SampleMod\SampleMod.dll"],
            Capabilities: new ScanCapabilities(true, false, false, false),
            PatchResolution: null,
            Diagnostics: []);

        foreach (var format in new[] { ReportFormat.Text, ReportFormat.Markdown })
        {
            var rendered = Render(interopOnlyReport, format, baseDirectory: @"C:\mods");
            AssertNoRawHeaderTokens(rendered);
            Assert.Contains("Partial SPT 5.0 checks", rendered, StringComparison.Ordinal);
            Assert.Contains("interop DLLs only", rendered, StringComparison.Ordinal);
            Assert.Contains("--spt-dir", rendered, StringComparison.Ordinal);
        }

        // 4c. Mixed solution (built ModA.dll + unbuilt ModB.csproj) against interop-only --spt-dir must not claim zero compiled DLLs
        var mixedSolutionReport = new DoctorReport(
            Command: "scan",
            ScannedAssemblies: [@"C:\mods\ModA\ModA.csproj", @"C:\mods\ModA\bin\ModA.dll", @"C:\mods\ModB\ModB.csproj"],
            Capabilities: new ScanCapabilities(true, false, false, false),
            PatchResolution: new PatchResolutionSummary(1, 1, 0, 0, 0),
            Diagnostics: unbuiltReport.Diagnostics);

        foreach (var format in new[] { ReportFormat.Text, ReportFormat.Markdown })
        {
            var rendered = Render(mixedSolutionReport, format, baseDirectory: @"C:\mods");
            AssertNoRawHeaderTokens(rendered);
            Assert.Contains("interop DLLs only", rendered, StringComparison.Ordinal);
            Assert.Contains("--spt-dir", rendered, StringComparison.Ordinal);
            Assert.DoesNotContain("no compiled mod .dll", rendered, StringComparison.Ordinal);
            Assert.Contains("(native RVA map not loaded)", rendered, StringComparison.Ordinal);
        }

        // 5. Missing --spt-dir degraded checks (all capabilities false)
        var degradedReport = new DoctorReport(
            Command: "scan",
            ScannedAssemblies: [@"C:\mods\SampleMod\SampleMod.dll"],
            Capabilities: new ScanCapabilities(false, false, false, false),
            PatchResolution: new PatchResolutionSummary(2, 1, 1, 0, 0),
            Diagnostics: []);

        foreach (var format in new[] { ReportFormat.Text, ReportFormat.Markdown })
        {
            var rendered = Render(degradedReport, format, baseDirectory: @"C:\mods");
            AssertNoRawHeaderTokens(rendered);
            Assert.Contains("Degraded", rendered, StringComparison.Ordinal);
            Assert.Contains("--spt-dir", rendered, StringComparison.Ordinal);
            Assert.Contains("(native RVA map not loaded)", rendered, StringComparison.Ordinal);
        }

        using (var degradedAnsiWriter = new StringWriter())
        {
            TextReportRenderer.Render(degradedReport, degradedAnsiWriter, baseDirectory: @"C:\mods", useAnsi: true);
            Assert.Contains("Check scope: \u001b[33mDegraded", degradedAnsiWriter.ToString(), StringComparison.Ordinal);
        }

        using (var degradedJson = JsonDocument.Parse(Render(degradedReport, ReportFormat.Json)))
        {
            var caps = degradedJson.RootElement.GetProperty("capabilities");
            Assert.False(caps.GetProperty("interopAssembliesLoaded").GetBoolean());
            Assert.False(caps.GetProperty("referenceStubsOnly").GetBoolean());
            Assert.False(caps.GetProperty("methodAddressDbLoaded").GetBoolean());
            Assert.False(caps.GetProperty("pdataLoaded").GetBoolean());
            Assert.Equal(0, degradedJson.RootElement.GetProperty("patchResolution").GetProperty("matchedMethodAddressDbPatches").GetInt32());
        }

        // 6. Unlaunched SPT 5.0 directory (GameAssembly.dll present, BepInEx/interop missing)
        var unlaunchedReport = new DoctorReport(
            Command: "scan",
            ScannedAssemblies: [@"C:\mods\SampleMod\SampleMod.dll"],
            Capabilities: new ScanCapabilities(false, false, false, true),
            PatchResolution: null,
            Diagnostics: []);

        foreach (var format in new[] { ReportFormat.Text, ReportFormat.Markdown })
        {
            var rendered = Render(unlaunchedReport, format, baseDirectory: @"C:\mods");
            AssertNoRawHeaderTokens(rendered);
            Assert.Contains("Degraded", rendered, StringComparison.Ordinal);
            Assert.Contains("BepInEx/interop", rendered, StringComparison.Ordinal);
            Assert.Contains("GameAssembly.dll .pdata", rendered, StringComparison.Ordinal);
        }

        // 7. Command-specific scope: diff-api (full & degraded) and check-project (without --spt5-dir)
        var diffApiReport = new DoctorReport(
            Command: "diff-api",
            ScannedAssemblies: [@"C:\mods\SampleMod\SampleMod.dll"],
            Capabilities: new ScanCapabilities(true, false, false, false),
            PatchResolution: null,
            Diagnostics: []);

        foreach (var format in new[] { ReportFormat.Text, ReportFormat.Markdown })
        {
            var rendered = Render(diffApiReport, format, baseDirectory: @"C:\mods");
            AssertNoRawHeaderTokens(rendered);
            Assert.Contains("Full SPT 5.0 API diff", rendered, StringComparison.Ordinal);
        }

        var degradedDiffApiReport = new DoctorReport(
            Command: "diff-api",
            ScannedAssemblies: [@"C:\mods\SampleMod\SampleMod.dll"],
            Capabilities: new ScanCapabilities(false, false, false, false),
            PatchResolution: null,
            Diagnostics: []);

        foreach (var format in new[] { ReportFormat.Text, ReportFormat.Markdown })
        {
            var rendered = Render(degradedDiffApiReport, format, baseDirectory: @"C:\mods");
            AssertNoRawHeaderTokens(rendered);
            Assert.Contains("Degraded", rendered, StringComparison.Ordinal);
            Assert.Contains("--spt-dir", rendered, StringComparison.Ordinal);
        }

        var checkProjectReport = new DoctorReport(
            Command: "check-project",
            ScannedAssemblies: [@"C:\mods\SampleMod\SampleMod.csproj"],
            Capabilities: new ScanCapabilities(false, false, false, false),
            PatchResolution: null,
            Diagnostics: []);

        foreach (var format in new[] { ReportFormat.Text, ReportFormat.Markdown })
        {
            var rendered = Render(checkProjectReport, format, baseDirectory: @"C:\mods");
            AssertNoRawHeaderTokens(rendered);
            Assert.Contains("Project & manifest checks only", rendered, StringComparison.Ordinal);
            Assert.DoesNotContain("Degraded", rendered, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void SlicedReports_InTextAndMarkdown_ShowOmissionNotice_AndPreserveFullNextGuidance()
    {
        var raw = new DoctorReport(
            Command: "scan",
            ScannedAssemblies: [@"C:\mods\SampleMod\SampleMod.csproj"],
            Capabilities: new ScanCapabilities(true, false, false, false),
            PatchResolution: null,
            Diagnostics:
            [
                new DoctorDiagnostic(
                    RuleId: RuleIds.UnresolvedDynamicTarget,
                    Severity: DiagnosticSeverity.Info,
                    Certainty: DiagnosticCertainty.ManualCheck,
                    Message: "Dynamic target could not be statically resolved.",
                    RecommendedFix: "Verify in LogOutput.log.",
                    AssemblyName: "SampleMod",
                    AssemblyPath: null,
                    SourceType: "SampleMod.DynamicPatch",
                    SourceMember: "GetTargetMethod",
                    TargetAssembly: null,
                    TargetType: null,
                    TargetMember: null,
                    FilePath: @"C:\mods\SampleMod\DynamicPatch.cs",
                    Line: 10,
                    Column: 5),
                new DoctorDiagnostic(
                    RuleId: RuleIds.UnbuiltProjectAssembly,
                    Severity: DiagnosticSeverity.Info,
                    Certainty: DiagnosticCertainty.ManualCheck,
                    Message: "No compiled output assembly found.",
                    RecommendedFix: "Run 'dotnet build'.",
                    AssemblyName: "SampleMod",
                    AssemblyPath: null,
                    SourceType: null,
                    SourceMember: null,
                    TargetAssembly: null,
                    TargetType: null,
                    TargetMember: null,
                    FilePath: @"C:\mods\SampleMod\SampleMod.csproj"),
            ]);

        // 1. Direct Core --limit 0 rendering must never print "No diagnostics reported." and must preserve 'dotnet build' Next: advice
        var limitZero = raw.Slice(limit: 0);
        foreach (var format in new[] { ReportFormat.Text, ReportFormat.Markdown })
        {
            var rendered = Render(limitZero, format, baseDirectory: @"C:\mods");
            Assert.DoesNotContain("No diagnostics reported.", rendered, StringComparison.Ordinal);
            Assert.Contains("--limit 0", rendered, StringComparison.Ordinal);
            Assert.Contains("dotnet build", rendered, StringComparison.Ordinal);
        }

        // 2. Direct Core --limit 1 rendering drops UNBUILT_PROJECT_ASSEMBLY from Diagnostics, yet must show omission count and keep 'dotnet build' Next: advice
        var limitOne = raw.Slice(limit: 1);
        foreach (var format in new[] { ReportFormat.Text, ReportFormat.Markdown })
        {
            var rendered = Render(limitOne, format, baseDirectory: @"C:\mods");
            Assert.Contains("Showing 1 of 2", rendered, StringComparison.Ordinal);
            Assert.Contains("omitted 1", rendered, StringComparison.Ordinal);
            Assert.Contains("dotnet build", rendered, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void FilteredAndDegradedZeroDiagnosticReports_DoNotPrintUnqualifiedClean_AndKeepJsonV1Clean()
    {
        var rawWithNonTraps = new DoctorReport(
            Command: "scan",
            ScannedAssemblies: [@"C:\mods\SampleMod\SampleMod.csproj"],
            Capabilities: new ScanCapabilities(
                InteropAssembliesLoaded: true,
                ReferenceStubsOnly: false,
                MethodAddressDbLoaded: true,
                PdataLoaded: true),
            PatchResolution: null,
            Diagnostics:
            [
                new DoctorDiagnostic(
                    RuleId: RuleIds.MovedAssembly,
                    Severity: DiagnosticSeverity.Warning,
                    Certainty: DiagnosticCertainty.ApiDiffHandoff,
                    Message: "Type moved.",
                    RecommendedFix: "Update reference.",
                    AssemblyName: "SampleMod",
                    AssemblyPath: @"C:\mods\SampleMod\SampleMod.dll",
                    SourceType: null,
                    SourceMember: null,
                    TargetAssembly: "PlayerEnums",
                    TargetType: "EFT.EPlayerSide",
                    TargetMember: null),
                new DoctorDiagnostic(
                    RuleId: RuleIds.UnbuiltProjectAssembly,
                    Severity: DiagnosticSeverity.Info,
                    Certainty: DiagnosticCertainty.ManualCheck,
                    Message: "Unbuilt project.",
                    RecommendedFix: "Run dotnet build.",
                    AssemblyName: "SampleMod",
                    AssemblyPath: null,
                    SourceType: null,
                    SourceMember: null,
                    TargetAssembly: null,
                    TargetType: null,
                    TargetMember: null,
                    FilePath: @"C:\mods\SampleMod\SampleMod.csproj"),
            ]);

        // 1. Filtered zero-match slice must say FILTERED CLEAN (not unqualified CLEAN), report hidden count, color Status yellow, and preserve v1 JSON
        var filteredOnlyTraps = rawWithNonTraps.Slice(
            certainties: new HashSet<DiagnosticCertainty> { DiagnosticCertainty.ConfirmedTrap });

        Assert.True(filteredOnlyTraps.IsFiltered);
        Assert.Equal(2, filteredOnlyTraps.FilteredOutDiagnostics);

        foreach (var format in new[] { ReportFormat.Text, ReportFormat.Markdown })
        {
            var rendered = Render(filteredOnlyTraps, format, baseDirectory: @"C:\mods");
            Assert.Contains("FILTERED CLEAN", rendered, StringComparison.Ordinal);
            Assert.DoesNotContain("Status: CLEAN (", rendered, StringComparison.Ordinal);
            Assert.Contains("2 other diagnostic(s) hidden", rendered, StringComparison.Ordinal);
            Assert.Contains("2 hidden diagnostic(s)", rendered, StringComparison.Ordinal);
            Assert.DoesNotContain("remaining diagnostic(s)", rendered, StringComparison.Ordinal);
            Assert.Contains("--certainty", rendered, StringComparison.Ordinal);
        }

        using (var ansiFilteredWriter = new StringWriter())
        {
            TextReportRenderer.Render(filteredOnlyTraps, ansiFilteredWriter, baseDirectory: @"C:\mods", useAnsi: true);
            Assert.Contains("\u001b[33mStatus:\u001b[0m FILTERED CLEAN", ansiFilteredWriter.ToString(), StringComparison.Ordinal);
        }

        var filteredJson = Render(filteredOnlyTraps, ReportFormat.Json);
        using (var jsonDoc = JsonDocument.Parse(filteredJson))
        {
            Assert.False(jsonDoc.RootElement.TryGetProperty("isFiltered", out _));
            Assert.False(jsonDoc.RootElement.TryGetProperty("filteredOutDiagnostics", out _));
        }

        // 2. Degraded scan (no --spt-dir) with 0 diagnostics must say PARTIAL CLEAN (not unqualified CLEAN) and suggest --spt-dir
        var degradedZero = new DoctorReport(
            Command: "scan",
            ScannedAssemblies: [@"C:\mods\SampleMod\SampleMod.csproj"],
            Capabilities: new ScanCapabilities(false, false, false, false),
            PatchResolution: null,
            Diagnostics: []);

        foreach (var format in new[] { ReportFormat.Text, ReportFormat.Markdown })
        {
            var rendered = Render(degradedZero, format, baseDirectory: @"C:\mods");
            Assert.Contains("PARTIAL CLEAN", rendered, StringComparison.Ordinal);
            Assert.DoesNotContain("Status: CLEAN (", rendered, StringComparison.Ordinal);
            Assert.Contains("--spt-dir", rendered, StringComparison.Ordinal);
        }

        using (var ansiDegradedWriter = new StringWriter())
        {
            TextReportRenderer.Render(degradedZero, ansiDegradedWriter, baseDirectory: @"C:\mods", useAnsi: true);
            Assert.Contains("\u001b[33mStatus:\u001b[0m PARTIAL CLEAN", ansiDegradedWriter.ToString(), StringComparison.Ordinal);
        }

        // 3. check-project with 0 diagnostics (no --spt5-dir needed) and full scan with 0 diagnostics remain unqualified CLEAN
        var cleanProject = new DoctorReport(
            Command: "check-project",
            ScannedAssemblies: [@"C:\mods\SampleMod\SampleMod.csproj"],
            Capabilities: new ScanCapabilities(false, false, false, false),
            PatchResolution: null,
            Diagnostics: []);
        Assert.Contains("Status: CLEAN (0 diagnostics", Render(cleanProject, ReportFormat.Text, baseDirectory: @"C:\mods"), StringComparison.Ordinal);

        var cleanFullScan = new DoctorReport(
            Command: "scan",
            ScannedAssemblies: [@"C:\mods\SampleMod\SampleMod.csproj"],
            Capabilities: new ScanCapabilities(true, false, true, true),
            PatchResolution: null,
            Diagnostics: []);
        using (var ansiCleanWriter = new StringWriter())
        {
            TextReportRenderer.Render(cleanFullScan, ansiCleanWriter, baseDirectory: @"C:\mods", useAnsi: true);
            Assert.Contains("\u001b[32mStatus:\u001b[0m CLEAN (0 diagnostics", ansiCleanWriter.ToString(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void PartialZeroDiagnosticReports_UnifyStatusWithCheckScope_AndDeduplicateZeroMatchFilterLine()
    {
        var partialCases = new (string Command, string[] Targets, ScanCapabilities Caps, string ExpectedStatusFragment, string ExpectedNextFragment)[]
        {
            ("scan", [@"C:\mods\Mod\Mod.dll"], new ScanCapabilities(true, true, false, false), "reference stubs only", "--spt-dir"),
            ("scan", [@"C:\mods\Mod\Mod.dll"], new ScanCapabilities(true, false, false, true), "MethodAddressToToken.db not loaded", "shared native RVA checks"),
            ("scan", [@"C:\mods\Mod\Mod.dll"], new ScanCapabilities(true, false, true, false), "GameAssembly.dll .pdata not loaded", "leaf-function inlining checks"),
            ("scan", [@"C:\mods\Mod\Mod.dll"], new ScanCapabilities(true, false, false, false), "MethodAddressToToken.db and GameAssembly.dll .pdata not loaded", "shared native RVA and leaf-function inlining checks"),
            ("scan", [@"C:\mods\Mod\Mod.csproj"], new ScanCapabilities(true, false, false, false), "no compiled mod .dll scanned", "dotnet build"),
            ("diff-api", [@"C:\mods\Mod\Mod.dll"], new ScanCapabilities(true, true, false, false), "reference stubs only", "runtime BepInEx/interop DLLs"),
        };

        foreach (var (command, targets, caps, expectedStatus, expectedNext) in partialCases)
        {
            var report = new DoctorReport(command, targets, caps, null, []);
            foreach (var format in new[] { ReportFormat.Text, ReportFormat.Markdown })
            {
                var rendered = Render(report, format, baseDirectory: @"C:\mods");
                Assert.Contains("PARTIAL CLEAN", rendered, StringComparison.Ordinal);
                Assert.Contains(expectedStatus, rendered, StringComparison.Ordinal);
                Assert.Contains(expectedNext, rendered, StringComparison.Ordinal);
                Assert.DoesNotContain("Status: CLEAN (", rendered, StringComparison.Ordinal);
                Assert.DoesNotContain("**Status:** CLEAN (", rendered, StringComparison.Ordinal);
            }

            using var ansiWriter = new StringWriter();
            TextReportRenderer.Render(report, ansiWriter, baseDirectory: @"C:\mods", useAnsi: true);
            Assert.Contains("\u001b[33mStatus:\u001b[0m PARTIAL CLEAN", ansiWriter.ToString(), StringComparison.Ordinal);
        }

        // Full diff-api without .db/.pdata is NOT partial and remains green CLEAN
        var fullDiffApi = new DoctorReport(
            "diff-api",
            [@"C:\mods\Mod\Mod.dll"],
            new ScanCapabilities(true, false, false, false),
            null,
            []);
        using (var ansiDiffWriter = new StringWriter())
        {
            TextReportRenderer.Render(fullDiffApi, ansiDiffWriter, baseDirectory: @"C:\mods", useAnsi: true);
            Assert.Contains("\u001b[32mStatus:\u001b[0m CLEAN (0 diagnostics", ansiDiffWriter.ToString(), StringComparison.Ordinal);
        }

        // 0-match filtered report must emit the hidden-by-filter notice once (no duplicate Filter: header line)
        var raw = new DoctorReport(
            Command: "scan",
            ScannedAssemblies: [@"C:\mods\Mod\Mod.dll"],
            Capabilities: new ScanCapabilities(true, true, false, false),
            PatchResolution: null,
            Diagnostics:
            [
                new DoctorDiagnostic(
                    RuleId: RuleIds.MovedAssembly,
                    Severity: DiagnosticSeverity.Warning,
                    Certainty: DiagnosticCertainty.ApiDiffHandoff,
                    Message: "Type moved.",
                    RecommendedFix: "Update reference.",
                    AssemblyName: "Mod",
                    AssemblyPath: @"C:\mods\Mod\Mod.dll",
                    SourceType: null,
                    SourceMember: null,
                    TargetAssembly: "PlayerEnums",
                    TargetType: "EFT.EPlayerSide",
                    TargetMember: null),
            ]);

        var zeroMatchFiltered = raw.Slice(certainties: new HashSet<DiagnosticCertainty> { DiagnosticCertainty.ConfirmedTrap });
        var textFiltered = Render(zeroMatchFiltered, ReportFormat.Text, baseDirectory: @"C:\mods");
        var mdFiltered = Render(zeroMatchFiltered, ReportFormat.Markdown, baseDirectory: @"C:\mods");

        Assert.Equal(1, CountOccurrences(textFiltered, "hidden by --certainty/--rule"));
        Assert.DoesNotContain("Filter:", textFiltered, StringComparison.Ordinal);
        Assert.Contains("--spt-dir", textFiltered, StringComparison.Ordinal);

        Assert.Equal(1, CountOccurrences(mdFiltered, "hidden by `--certainty`/`--rule`"));
        Assert.DoesNotContain("- **Filter:**", mdFiltered, StringComparison.Ordinal);
        Assert.Contains("--spt-dir", mdFiltered, StringComparison.Ordinal);
    }

    [Fact]
    public void Wave3Ux_RulesSummary_ExplainTip_NumberedSpt4HintGate_AndActionableFooters_AreDeterministic()
    {
        // 1. Rules summary (top 8 + (+N more)) renders even with --limit 0, and is omitted on 0-diagnostic clean runs
        var nineRuleDiags = new[]
        {
            RuleIds.Sptil001BaseUnityPluginOnIl2Cpp,
            RuleIds.Sptil002StrandedUnityMessageOnBasePlugin,
            RuleIds.Sptil004RemovedPatchKind,
            RuleIds.Sptil005TripleUnderscoreField,
            RuleIds.Sptil006PatchSignatureMismatch,
            RuleIds.Sptil007SyntheticOrFieldAccessorTarget,
            RuleIds.Sptil008InlinedTarget,
            RuleIds.Sptil009GenericSharedBody,
            RuleIds.MissingMember,
        }.Select(id => new DoctorDiagnostic(
            RuleId: id,
            Severity: DiagnosticSeverity.Error,
            Certainty: DiagnosticCertainty.ConfirmedTrap,
            Message: $"Msg for {id}",
            RecommendedFix: "Fix",
            AssemblyName: "Mod",
            AssemblyPath: @"C:\mods\Mod.dll",
            SourceType: null,
            SourceMember: null,
            TargetAssembly: "Assembly-CSharp",
            TargetType: "EFT.Player",
            TargetMember: id == RuleIds.MissingMember ? "method_42" : "Run")).ToArray();

        var nineReport = new DoctorReport(
            Command: "scan",
            ScannedAssemblies: [@"C:\mods\Mod.dll"],
            Capabilities: new ScanCapabilities(true, false, true, true),
            PatchResolution: null,
            Diagnostics: nineRuleDiags,
            Spt4EnrichmentActive: false);

        var limitZero = nineReport.Slice(limit: 0);
        var limitZeroText = Render(limitZero, ReportFormat.Text, baseDirectory: @"C:\mods");
        Assert.Contains("Rules: ", limitZeroText, StringComparison.Ordinal);
        Assert.Contains("(+1 more)", limitZeroText, StringComparison.Ordinal);
        Assert.DoesNotContain("explain ", limitZeroText, StringComparison.Ordinal); // 0 visible diagnostics -> no explain tip

        var fullText = Render(nineReport, ReportFormat.Text, baseDirectory: @"C:\mods");
        Assert.Contains("explain SPTIL001", fullText, StringComparison.Ordinal);
        Assert.Contains("--spt4-dir", fullText, StringComparison.Ordinal); // numbered method_42 + !Spt4EnrichmentActive

        // When Spt4EnrichmentActive is true, suppress the --spt4-dir auto-map hint
        var spt4Active = nineReport.WithSpt4EnrichmentActive(true);
        var spt4ActiveText = Render(spt4Active, ReportFormat.Text, baseDirectory: @"C:\mods");
        Assert.DoesNotContain("auto-map numbered", spt4ActiveText, StringComparison.Ordinal);

        // Clean 0-diagnostic run omits Rules: line and explain tip
        var cleanReport = new DoctorReport(
            Command: "scan",
            ScannedAssemblies: [@"C:\mods\Mod.dll"],
            Capabilities: new ScanCapabilities(true, false, true, true),
            PatchResolution: null,
            Diagnostics: []);
        var cleanText = Render(cleanReport, ReportFormat.Text, baseDirectory: @"C:\mods");
        Assert.DoesNotContain("Rules:", cleanText, StringComparison.Ordinal);
        Assert.DoesNotContain("explain ", cleanText, StringComparison.Ordinal);

        // --exclude-rule excludes specified rule and updates FilteredOutDiagnostics
        var excluded = nineReport.Slice(excludeRuleIds: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { RuleIds.MissingMember });
        Assert.Equal(8, excluded.TotalDiagnostics);
        Assert.Equal(1, excluded.FilteredOutDiagnostics);
        Assert.False(excluded.HasMatchedRule(RuleIds.MissingMember));
        Assert.False(excluded.HasNumberedMissingMember);
    }

    [Fact]
    public void Wave4_RedactPaths_AndSarifInvocationCautionProperties_KeepFingerprintsStableAndUrisRfc3986Valid()
    {
        var userHome = @"C:\Users\alice";
        var workspaceRoot = @"C:\Users\alice\dev\MyMod";
        var sptDir = @"D:\Games\SPT5.0";

        var report = new DoctorReport(
            Command: "scan",
            ScannedAssemblies:
            [
                @"C:\Users\alice\dev\MyMod\MyMod.csproj",
                @"C:\Users\alice\dev\MyMod\bin\Release\net10.0\MyMod.dll",
            ],
            Capabilities: new ScanCapabilities(true, false, true, false),
            PatchResolution: null,
            Diagnostics:
            [
                new DoctorDiagnostic(
                    RuleId: RuleIds.Sptil008InlinedTarget,
                    Severity: DiagnosticSeverity.Warning,
                    Certainty: DiagnosticCertainty.ConfirmedTrap,
                    Message: @"Patch in C:\Users\alice\dev\MyMod\Patches\Hook.cs targets D:\Games\SPT5.0\BepInEx\interop\Assembly-CSharp.dll.",
                    RecommendedFix: @"Inspect D:\Games\SPT5.0 for callers.",
                    AssemblyName: "MyMod",
                    AssemblyPath: @"C:\Users\alice\dev\MyMod\bin\Release\net10.0\MyMod.dll",
                    SourceType: "MyMod.Hook",
                    SourceMember: "GetTargetMethod",
                    TargetAssembly: "Assembly-CSharp",
                    TargetType: "EFT.Player",
                    TargetMember: "get_InRaid",
                    FilePath: @"C:\Users\alice\dev\MyMod\Patches\Hook.cs",
                    Line: 15,
                    Column: 9),
                new DoctorDiagnostic(
                    RuleId: RuleIds.InteropAssemblyShadow,
                    Severity: DiagnosticSeverity.Error,
                    Certainty: DiagnosticCertainty.ConfirmedTrap,
                    Message: @"Shadow DLL at D:\Games\SPT5.0\BepInEx\plugins\Newtonsoft.Json.dll.",
                    RecommendedFix: "Remove shadowed DLL.",
                    AssemblyName: "Newtonsoft.Json",
                    AssemblyPath: @"D:\Games\SPT5.0\BepInEx\plugins\Newtonsoft.Json.dll",
                    SourceType: null,
                    SourceMember: null,
                    TargetAssembly: "Newtonsoft.Json",
                    TargetType: null,
                    TargetMember: null),
            ],
            UpstreamBaseline: new UpstreamBaselineDrift(
            [
                new UpstreamBaselineComponentDrift(
                    "BepInEx.Unity.IL2CPP",
                    "BepInEx/core/BepInEx.Unity.IL2CPP.dll",
                    "6.0.0-be.103",
                    "6.0.0-be.102",
                    UpstreamVersionRelation.OlderThanBaseline),
            ]),
            SuppressedInSourceCount: 2,
            FreshnessNotices: [@"Compiled 'MyMod.dll' is older than 'C:\Users\alice\dev\MyMod\Patches\Hook.cs'."]);

        var redactor = PathRedactor.Create(sptDir: sptDir, workspaceRoot: workspaceRoot, userProfile: userHome);

        // 1. JSON redaction: longest-prefix-first (<WORKSPACE> beats <USER_HOME>), preserves .dll suffix, zero raw usernames/paths
        using var jsonSw = new StringWriter();
        ReportFormatter.Format(report, ReportFormat.Json, jsonSw, baseDirectory: workspaceRoot, redactor: redactor);
        var redactedJson = jsonSw.ToString();
        Assert.DoesNotContain("alice", redactedJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(@"D:\Games\SPT5.0", redactedJson, StringComparison.OrdinalIgnoreCase);
        using (var jdoc = JsonDocument.Parse(redactedJson))
        {
            var scanned0 = jdoc.RootElement.GetProperty("scannedAssemblies")[0].GetString()!;
            Assert.StartsWith("<WORKSPACE>/", scanned0, StringComparison.Ordinal);

            var diag0 = jdoc.RootElement.GetProperty("diagnostics")[0];
            var asmPath = diag0.GetProperty("assemblyPath").GetString()!;
            Assert.StartsWith("<WORKSPACE>/", asmPath, StringComparison.Ordinal);
            Assert.EndsWith(".dll", asmPath, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("<SPT_DIR>", diag0.GetProperty("message").GetString()!, StringComparison.Ordinal);
        }

        // 2. SARIF redaction + BL-156 invocation caution properties:
        //    - partialFingerprints are IDENTICAL before vs after redaction!
        //    - originalUriBaseIds and uriBaseId are OMITTED when redacting!
        //    - All SARIF URIs are RFC 3986-valid with ZERO '<' or '>' characters!
        using var plainSarifSw = new StringWriter();
        ReportFormatter.Format(report, ReportFormat.Sarif, plainSarifSw, baseDirectory: workspaceRoot);
        using var redactedSarifSw = new StringWriter();
        ReportFormatter.Format(report, ReportFormat.Sarif, redactedSarifSw, baseDirectory: workspaceRoot, redactor: redactor);

        using var plainDoc = JsonDocument.Parse(plainSarifSw.ToString());
        using var redDoc = JsonDocument.Parse(redactedSarifSw.ToString());

        var plainRun = plainDoc.RootElement.GetProperty("runs")[0];
        var redRun = redDoc.RootElement.GetProperty("runs")[0];

        Assert.True(plainRun.TryGetProperty("originalUriBaseIds", out _));
        Assert.False(redRun.TryGetProperty("originalUriBaseIds", out _));
        Assert.DoesNotContain("alice", redactedSarifSw.ToString(), StringComparison.OrdinalIgnoreCase);

        var plainResults = plainRun.GetProperty("results").EnumerateArray().ToArray();
        var redResults = redRun.GetProperty("results").EnumerateArray().ToArray();
        Assert.Equal(plainResults.Length, redResults.Length);

        for (var i = 0; i < plainResults.Length; i++)
        {
            var plainFp = plainResults[i].GetProperty("partialFingerprints").GetProperty("primaryLocationLineHash").GetString();
            var redFp = redResults[i].GetProperty("partialFingerprints").GetProperty("primaryLocationLineHash").GetString();
            Assert.Equal(plainFp, redFp);

            var artLoc = redResults[i].GetProperty("locations")[0].GetProperty("physicalLocation").GetProperty("artifactLocation");
            Assert.False(artLoc.TryGetProperty("uriBaseId", out _));
            var uri = artLoc.GetProperty("uri").GetString()!;
            Assert.DoesNotContain('<', uri);
            Assert.DoesNotContain('>', uri);
            Assert.True(Uri.IsWellFormedUriString(uri, UriKind.RelativeOrAbsolute), $"Invalid RFC 3986 URI: {uri}");
        }

        // 3. BL-156 SARIF invocations[0].properties
        var invProps = redRun.GetProperty("invocations")[0].GetProperty("properties");
        Assert.Equal("PartialMissingNativeMaps", invProps.GetProperty("checkScopeState").GetString());
        Assert.Equal(2, invProps.GetProperty("suppressedInSourceCount").GetInt32());
        Assert.Equal(0, invProps.GetProperty("filteredOutDiagnostics").GetInt32());
        var driftArr = invProps.GetProperty("upstreamBaselineDrift").EnumerateArray().ToArray();
        Assert.Single(driftArr);
        Assert.Equal("BepInEx/core/BepInEx.Unity.IL2CPP.dll", driftArr[0].GetProperty("localRelativePath").GetString());

        // 4. Freshness notice renders in text and Markdown without breaking CLEAN status
        var cleanWithFreshness = new DoctorReport(
            Command: "scan",
            ScannedAssemblies: [@"C:\Users\alice\dev\MyMod\MyMod.dll"],
            Capabilities: new ScanCapabilities(true, false, true, true),
            PatchResolution: null,
            Diagnostics: [],
            FreshnessNotices: [@"Compiled 'MyMod.dll' is older than 'Patches.cs'."]);
        var textNotice = Render(cleanWithFreshness, ReportFormat.Text, baseDirectory: workspaceRoot);
        Assert.Contains("Notice: Compiled 'MyMod.dll' is older than 'Patches.cs'.", textNotice, StringComparison.Ordinal);
        Assert.Contains("Status: CLEAN (0 diagnostics", textNotice, StringComparison.Ordinal);
    }

    [Fact]
    public void SymbolReportRenderer_StylesTitleAndConfidenceBandsWhenAnsiEnabled_AndEmitsZeroAnsiOnPlainWriter()
    {
        var report = new SymbolMappingReport(
            TargetQuery: "EFT.LocalGame",
            Entries:
            [
                new SymbolMappingEntry(
                    QuerySymbol: "EFT.LocalGame.smethod_1",
                    SourceType: "EFT.LocalGame",
                    SourceMethod: "smethod_1",
                    SourceSignature: "Void smethod_1()",
                    LeftNeighborAnchor: "Start",
                    RightNeighborAnchor: "Stop",
                    SharedAnchorCount: 2,
                    Confidence: SymbolConfidenceBand.High,
                    BestMatch: new SymbolCandidateMatch("Assembly-CSharp", "EFT.LocalGame", "RunInit", "Void RunInit()", 95.0, false, null, false, 2),
                    Candidates: [],
                    Notes: string.Empty),
                new SymbolMappingEntry(
                    QuerySymbol: "EFT.LocalGame.smethod_2",
                    SourceType: "EFT.LocalGame",
                    SourceMethod: "smethod_2",
                    SourceSignature: "Void smethod_2()",
                    LeftNeighborAnchor: "Start",
                    RightNeighborAnchor: "Stop",
                    SharedAnchorCount: 1,
                    Confidence: SymbolConfidenceBand.Medium,
                    BestMatch: new SymbolCandidateMatch("Assembly-CSharp", "EFT.LocalGame", "RunTick", "Void RunTick()", 72.0, false, null, false, 1),
                    Candidates: [],
                    Notes: string.Empty),
                new SymbolMappingEntry(
                    QuerySymbol: "EFT.LocalGame.smethod_3",
                    SourceType: "EFT.LocalGame",
                    SourceMethod: "smethod_3",
                    SourceSignature: "Void smethod_3()",
                    LeftNeighborAnchor: "Start",
                    RightNeighborAnchor: "Stop",
                    SharedAnchorCount: 1,
                    Confidence: SymbolConfidenceBand.Ambiguous,
                    BestMatch: null,
                    Candidates:
                    [
                        new SymbolCandidateMatch("Assembly-CSharp", "EFT.LocalGame", "AltA", "Void AltA()", 60.0, false, null, false, 1),
                        new SymbolCandidateMatch("Assembly-CSharp", "EFT.LocalGame", "AltB", "Void AltB()", 60.0, false, null, false, 1),
                    ],
                    Notes: string.Empty),
                new SymbolMappingEntry(
                    QuerySymbol: "EFT.LocalGame.smethod_4",
                    SourceType: "EFT.LocalGame",
                    SourceMethod: "smethod_4",
                    SourceSignature: "Void smethod_4()",
                    LeftNeighborAnchor: null,
                    RightNeighborAnchor: null,
                    SharedAnchorCount: 0,
                    Confidence: SymbolConfidenceBand.Unmatched,
                    BestMatch: null,
                    Candidates: [],
                    Notes: string.Empty),
            ]);

        using var plainWriter = new StringWriter();
        SymbolReportRenderer.RenderText(report, plainWriter);
        var plain = plainWriter.ToString();
        Assert.DoesNotContain("\u001b[", plain, StringComparison.Ordinal);
        Assert.Contains("[High] EFT.LocalGame.smethod_1", plain, StringComparison.Ordinal);
        Assert.Contains("[Unmatched] EFT.LocalGame.smethod_4", plain, StringComparison.Ordinal);

        using var ansiWriter = new StringWriter();
        SymbolReportRenderer.RenderText(report, ansiWriter, useAnsi: true);
        var ansi = ansiWriter.ToString();
        Assert.Contains("\u001b[1mspt-il2cpp-doctor", ansi, StringComparison.Ordinal);
        Assert.Contains("\u001b[32m[High]\u001b[0m", ansi, StringComparison.Ordinal);
        Assert.Contains("\u001b[33m[Medium]\u001b[0m", ansi, StringComparison.Ordinal);
        Assert.Contains("\u001b[33m[Ambiguous]\u001b[0m", ansi, StringComparison.Ordinal);
        Assert.Contains("\u001b[31m[Unmatched]\u001b[0m", ansi, StringComparison.Ordinal);
    }

    [Fact]
    public void SuppressedInSourceCount_RendersInTextAndMarkdownOnly_PreservesAcrossSlice_AndStaysOutOfJsonAndSarif()
    {
        var report = new DoctorReport(
            Command: "scan",
            ScannedAssemblies: [@"C:\mods\WaiverMod\WaiverMod.csproj"],
            Capabilities: new ScanCapabilities(true, false, true, true),
            PatchResolution: new PatchResolutionSummary(2, 2, 0, 0, 2),
            Diagnostics: [],
            SuppressedInSourceCount: 2);

        var sliced = report.Slice(limit: 0);
        Assert.Equal(2, sliced.SuppressedInSourceCount);

        var text = Render(sliced, ReportFormat.Text, baseDirectory: @"C:\mods");
        Assert.Contains("Suppressed in source: 2 diagnostic(s) waived via #pragma/[SuppressMessage].", text, StringComparison.Ordinal);

        var markdown = Render(sliced, ReportFormat.Markdown, baseDirectory: @"C:\mods");
        Assert.Contains("- **Suppressed in source:** 2 diagnostic(s) waived via `#pragma`/`[SuppressMessage]`.", markdown, StringComparison.Ordinal);

        var json = Render(sliced, ReportFormat.Json, baseDirectory: @"C:\mods");
        Assert.DoesNotContain("suppressedInSourceCount", json, StringComparison.OrdinalIgnoreCase);

        var sarif = Render(sliced, ReportFormat.Sarif, baseDirectory: @"C:\mods");
        using (var sarifDoc = JsonDocument.Parse(sarif))
        {
            var run = sarifDoc.RootElement.GetProperty("runs")[0];
            Assert.Equal(2, run.GetProperty("invocations")[0].GetProperty("properties").GetProperty("suppressedInSourceCount").GetInt32());
            Assert.Empty(run.GetProperty("results").EnumerateArray());
        }

        // Zero count emits no suppression line
        var zeroReport = new DoctorReport(
            Command: "scan",
            ScannedAssemblies: [@"C:\mods\CleanMod\CleanMod.csproj"],
            Capabilities: new ScanCapabilities(true, false, true, true),
            PatchResolution: null,
            Diagnostics: []);
        Assert.DoesNotContain("Suppressed in source", Render(zeroReport, ReportFormat.Text), StringComparison.Ordinal);
        Assert.DoesNotContain("Suppressed in source", Render(zeroReport, ReportFormat.Markdown), StringComparison.Ordinal);
    }

    [Fact]
    public void RedactPaths_FixesSameDriveSarifLeak_PrefixBoundaries_SymbolQuery_AndMultiDriveEffectiveRoot()
    {
        // 1. Same-drive SARIF redaction with baseDirectory: null (real CliRunner path!) must NEVER leak username or SPT install paths
        var workspaceRoot = @"C:\Users\alice\dev\MyMod";
        var sameDriveSptDir = @"C:\Games\SPT5.0";
        var redactor = PathRedactor.Create(
            sptDir: sameDriveSptDir,
            spt4Dir: @"C:\Games\SPT4.1",
            workspaceRoot: workspaceRoot,
            userProfile: @"C:\Users\alice");

        var sameDriveReport = new DoctorReport(
            Command: "scan",
            ScannedAssemblies: [@"C:\Users\alice\dev\MyMod\MyMod.csproj"],
            Capabilities: new ScanCapabilities(true, false, false, false),
            PatchResolution: null,
            Diagnostics:
            [
                new DoctorDiagnostic(
                    RuleId: "SPTIL008",
                    Severity: DiagnosticSeverity.Warning,
                    Certainty: DiagnosticCertainty.ConfirmedTrap,
                    Message: @"Check `C:\Users\alice\dev\MyMod\src\Patch.cs` against C:\Games\SPT5.0.",
                    RecommendedFix: @"Inspect C:\Games\SPT5.0: or C:\Users\alice.smith\OtherMod\KeepSiblingIntact.cs",
                    AssemblyName: "MyMod",
                    AssemblyPath: null,
                    SourceType: "MyMod.Patch",
                    SourceMember: "Prefix",
                    TargetAssembly: "Assembly-CSharp",
                    TargetType: "EFT.Player",
                    TargetMember: "Init",
                    FilePath: @"C:\Users\alice\dev\MyMod\src\Patch.cs",
                    Line: 10),
                new DoctorDiagnostic(
                    RuleId: RuleIds.InteropAssemblyShadow,
                    Severity: DiagnosticSeverity.Error,
                    Certainty: DiagnosticCertainty.ConfirmedTrap,
                    Message: "Shadow DLL.",
                    RecommendedFix: "Remove.",
                    AssemblyName: "Newtonsoft.Json",
                    AssemblyPath: @"C:\Games\SPT5.0\BepInEx\plugins\Newtonsoft.Json.dll",
                    SourceType: null,
                    SourceMember: null,
                    TargetAssembly: "Newtonsoft.Json",
                    TargetType: null,
                    TargetMember: null),
            ]);

        using var sarifSw = new StringWriter();
        ReportFormatter.Format(sameDriveReport, ReportFormat.Sarif, sarifSw, baseDirectory: null, redactor: redactor);
        var sarifJson = sarifSw.ToString();
        Assert.DoesNotContain("Users/alice", sarifJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(@"Users\alice", sarifJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Games/SPT5.0", sarifJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(@"Games\SPT5.0", sarifJson, StringComparison.OrdinalIgnoreCase);
        // Ensure sibling user 'alice.smith' was NOT half-corrupted into '<USER_HOME>.smith'
        Assert.DoesNotContain("<USER_HOME>.smith", sarifJson, StringComparison.Ordinal);

        using (var doc = JsonDocument.Parse(sarifJson))
        {
            var results = doc.RootElement.GetProperty("runs")[0].GetProperty("results");
            var uri0 = results[0].GetProperty("locations")[0].GetProperty("physicalLocation").GetProperty("artifactLocation").GetProperty("uri").GetString();
            var uri1 = results[1].GetProperty("locations")[0].GetProperty("physicalLocation").GetProperty("artifactLocation").GetProperty("uri").GetString();
            Assert.Equal("src/Patch.cs", uri0);
            Assert.Equal("SPT_DIR/BepInEx/plugins/Newtonsoft.Json.dll", uri1);

            var msg0 = results[0].GetProperty("message").GetProperty("text").GetString()!;
            Assert.Contains(@"`<WORKSPACE>\src\Patch.cs`", msg0, StringComparison.Ordinal);
            Assert.Contains("against <SPT_DIR>.", msg0, StringComparison.Ordinal);
            Assert.Contains("Inspect <SPT_DIR>:", msg0, StringComparison.Ordinal);
        }

        // 2. Start-boundary check on Unix '/root' userProfile must NOT corrupt '/var/data/root/MyMod/Plugin.cs'
        var rootHomeRedactor = PathRedactor.Create(
            sptDir: "/opt/spt5",
            workspaceRoot: "/var/data/root/MyMod",
            userProfile: "/root");
        var uncorrupted = rootHomeRedactor.RedactText("Path /var/data/extra_root/file.cs and /var/data/root/other.cs vs /root/secret.txt");
        Assert.Contains("/var/data/extra_root/file.cs", uncorrupted, StringComparison.Ordinal);
        Assert.Contains("/var/data/root/other.cs", uncorrupted, StringComparison.Ordinal);
        Assert.DoesNotContain("<USER_HOME>/other.cs", uncorrupted, StringComparison.Ordinal);
        Assert.Contains("<USER_HOME>/secret.txt", uncorrupted, StringComparison.Ordinal);

        // 3. SymbolReportRenderer redacts external rooted TargetQuery in both Text and JSON
        var symReport = new SymbolMappingReport(
            TargetQuery: @"E:\SecretPrivateMods\Legacy41Mod.dll",
            Entries: []);
        using (var symTextSw = new StringWriter())
        using (var symJsonSw = new StringWriter())
        {
            SymbolReportRenderer.RenderText(symReport, symTextSw, useAnsi: false, redactor: redactor);
            SymbolReportRenderer.RenderJson(symReport, symJsonSw, redactor: redactor);
            Assert.DoesNotContain("SecretPrivateMods", symTextSw.ToString(), StringComparison.OrdinalIgnoreCase);
            Assert.Contains("<REDACTED>/Legacy41Mod.dll", symTextSw.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain("SecretPrivateMods", symJsonSw.ToString(), StringComparison.OrdinalIgnoreCase);
            using var symDoc = JsonDocument.Parse(symJsonSw.ToString());
            Assert.Equal("<REDACTED>/Legacy41Mod.dll", symDoc.RootElement.GetProperty("query").GetString());
        }

        // 4. Multi-drive ResolveEffectiveRootDirectoryFromPaths continues narrowing same-drive candidates past a cross-drive entry
        var commonRoot = ReportFormatter.ResolveEffectiveRootDirectoryFromPaths(
            [@"C:\dev\MyMod\ProjA\PatchA.cs", @"D:\SPT5\BepInEx\plugins\Shadow.dll", @"C:\dev\MyMod\ProjB\PatchB.cs"],
            explicitBaseDirectory: null,
            preferCurrentWorkingDirectory: false);
        Assert.Equal("C:/dev/MyMod", commonRoot);
    }

    [Fact]
    public void MultiAssemblySummary_PreLimit_ExcludesManualCheckAndInfo_CapsTop5Broken_AndKeepsSchemaV1Unchanged()
    {
        var scannedDlls = new[]
        {
            @"C:\spt5\BepInEx\plugins\CleanA.dll",
            @"C:\spt5\BepInEx\plugins\CleanB.dll",
            @"C:\spt5\BepInEx\plugins\Broken1.dll",
            @"C:\spt5\BepInEx\plugins\Broken2.dll",
            @"C:\spt5\BepInEx\plugins\Broken3.dll",
            @"C:\spt5\BepInEx\plugins\Broken4.dll",
            @"C:\spt5\BepInEx\plugins\Broken5.dll",
            @"C:\spt5\BepInEx\plugins\Broken6.dll",
            @"C:\spt5\BepInEx\plugins\Broken7.dll",
        };

        var diagnostics = new List<DoctorDiagnostic>
        {
            // ManualCheck / Info notices on CleanA and CleanB must NOT mark them broken
            new(RuleIds.CiDegradedMode, DiagnosticSeverity.Info, DiagnosticCertainty.ManualCheck,
                "Degraded mode", "Pass --spt-dir", "CleanA", scannedDlls[0], null, null, null, null, null),
            new(RuleIds.UnresolvedDynamicTarget, DiagnosticSeverity.Info, DiagnosticCertainty.ManualCheck,
                "Dynamic patch", "Verify in log", "CleanB", scannedDlls[1], "CleanB.Patch", "GetTargetMethod", null, null, null),

            // Broken1 has 3 issues (1 attributed via AssemblyName fallback with null AssemblyPath)
            new(RuleIds.Sptil004RemovedPatchKind, DiagnosticSeverity.Error, DiagnosticCertainty.ConfirmedTrap,
                "Trap 1", "Fix", "Broken1", scannedDlls[2], "Broken1.P1", "Transpile", null, null, null),
            new(RuleIds.Sptil004RemovedPatchKind, DiagnosticSeverity.Error, DiagnosticCertainty.ConfirmedTrap,
                "Trap 2", "Fix", "Broken1", scannedDlls[2], "Broken1.P2", "Transpile", null, null, null),
            new(RuleIds.LegacySptGuid, DiagnosticSeverity.Warning, DiagnosticCertainty.ConfirmedTrap,
                "Manifest issue", "Fix", "Broken1", null, null, null, null, null, null),

            // Broken2 has 2 issues
            new(RuleIds.MissingMember, DiagnosticSeverity.Error, DiagnosticCertainty.ApiDiffHandoff,
                "Missing 1", "Fix", "Broken2", scannedDlls[3], null, null, "Assembly-CSharp", "EFT.Player", "M1"),
            new(RuleIds.MissingMember, DiagnosticSeverity.Error, DiagnosticCertainty.ApiDiffHandoff,
                "Missing 2", "Fix", "Broken2", scannedDlls[3], null, null, "Assembly-CSharp", "EFT.Player", "M2"),

            // Broken3..Broken7 have 1 issue each
            new(RuleIds.MissingType, DiagnosticSeverity.Error, DiagnosticCertainty.ApiDiffHandoff, "Missing", "Fix", "Broken3", scannedDlls[4], null, null, "Assembly-CSharp", "EFT.T3", null),
            new(RuleIds.MissingType, DiagnosticSeverity.Error, DiagnosticCertainty.ApiDiffHandoff, "Missing", "Fix", "Broken4", scannedDlls[5], null, null, "Assembly-CSharp", "EFT.T4", null),
            new(RuleIds.MissingType, DiagnosticSeverity.Error, DiagnosticCertainty.ApiDiffHandoff, "Missing", "Fix", "Broken5", scannedDlls[6], null, null, "Assembly-CSharp", "EFT.T5", null),
            new(RuleIds.MissingType, DiagnosticSeverity.Error, DiagnosticCertainty.ApiDiffHandoff, "Missing", "Fix", "Broken6", scannedDlls[7], null, null, "Assembly-CSharp", "EFT.T6", null),
            new(RuleIds.MissingType, DiagnosticSeverity.Error, DiagnosticCertainty.ApiDiffHandoff, "Missing", "Fix", "Broken7", scannedDlls[8], null, null, "Assembly-CSharp", "EFT.T7", null),
        };

        var report = new DoctorReport(
            Command: "scan",
            ScannedAssemblies: scannedDlls,
            Capabilities: new ScanCapabilities(false, false, false, false),
            PatchResolution: null,
            Diagnostics: diagnostics);

        // Slice to --limit 1: summary MUST still reflect pre-limit counts (2 clean, 7 broken, top 5 + "(+2 more)")
        var sliced = report.Slice(limit: 1);

        var text = Render(sliced, ReportFormat.Text);
        Assert.Contains("Assemblies: 2 clean, 7 broken: Broken1 (3), Broken2 (2), Broken3 (1), Broken4 (1), Broken5 (1) (+2 more)", text, StringComparison.Ordinal);
        Assert.DoesNotContain("CleanA (", text, StringComparison.Ordinal);
        Assert.DoesNotContain("CleanB (", text, StringComparison.Ordinal);

        var markdown = Render(sliced, ReportFormat.Markdown);
        Assert.Contains("- **Assemblies:** 2 clean, 7 broken: Broken1 (3), Broken2 (2), Broken3 (1), Broken4 (1), Broken5 (1) (+2 more)", markdown, StringComparison.Ordinal);

        // Single-DLL scan must NOT emit an Assemblies: summary line
        var singleReport = new DoctorReport(
            Command: "scan",
            ScannedAssemblies: [scannedDlls[0]],
            Capabilities: new ScanCapabilities(true, false, true, true),
            PatchResolution: null,
            Diagnostics: []);
        Assert.DoesNotContain("Assemblies:", Render(singleReport, ReportFormat.Text), StringComparison.Ordinal);
        Assert.DoesNotContain("**Assemblies:**", Render(singleReport, ReportFormat.Markdown), StringComparison.Ordinal);

        // JSON v1 output remains strictly unchanged (no assemblySummary property leaked)
        var json = Render(sliced, ReportFormat.Json);
        using var doc = JsonDocument.Parse(json);
        Assert.False(doc.RootElement.TryGetProperty("assemblySummary", out _));
        Assert.False(doc.RootElement.GetProperty("summary").TryGetProperty("assemblySummary", out _));

        // Canonical AssemblyPath disambiguates two DLLs with the same filename in different subfolders
        var sameNameDlls = new[]
        {
            @"C:\spt5\BepInEx\plugins\ModA\Plugin.dll",
            @"C:\spt5\BepInEx\plugins\ModB\Plugin.dll",
        };
        var sameNameReport = new DoctorReport(
            Command: "scan",
            ScannedAssemblies: sameNameDlls,
            Capabilities: new ScanCapabilities(true, false, true, true),
            PatchResolution: null,
            Diagnostics:
            [
                new DoctorDiagnostic(
                    RuleIds.Sptil004RemovedPatchKind,
                    DiagnosticSeverity.Error,
                    DiagnosticCertainty.ConfirmedTrap,
                    "Trap in ModB",
                    "Fix",
                    "Plugin",
                    sameNameDlls[1],
                    "ModB.Patch",
                    "Transpile",
                    null,
                    null,
                    null),
            ]);
        var sameNameLimitZero = sameNameReport.Slice(limit: 0);
        Assert.Contains("Assemblies: 1 clean, 1 broken: Plugin (1)", Render(sameNameLimitZero, ReportFormat.Text), StringComparison.Ordinal);

        // Filtering out the only trap via --exclude-rule updates Assemblies: summary to all-clean even under --limit 0
        var excludedAll = sameNameReport.Slice(excludeRuleIds: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { RuleIds.Sptil004RemovedPatchKind }, limit: 0);
        Assert.Contains("Assemblies: 2 clean, 0 broken (2 assemblies)", Render(excludedAll, ReportFormat.Text), StringComparison.Ordinal);

        // Stemless '.dll' file + --redact-paths must never leak raw local paths in Assemblies: text/Markdown or AssemblySummary.BrokenEntries
        var stemlessPaths = new[]
        {
            @"C:\Users\alice\SPT\BepInEx\plugins\Clean.dll",
            @"C:\Users\alice\SPT\BepInEx\plugins\.dll",
        };
        var stemlessReport = new DoctorReport(
            Command: "scan",
            ScannedAssemblies: stemlessPaths,
            Capabilities: new ScanCapabilities(true, false, true, true),
            PatchResolution: null,
            Diagnostics:
            [
                new DoctorDiagnostic(
                    RuleIds.Sptil004RemovedPatchKind,
                    DiagnosticSeverity.Error,
                    DiagnosticCertainty.ConfirmedTrap,
                    "Trap in stemless dll",
                    "Fix",
                    ".dll",
                    stemlessPaths[1],
                    "Bad.Patch",
                    "Transpile",
                    null,
                    null,
                    null),
            ]);
        var redactor = PathRedactor.Create(sptDir: @"C:\Users\alice\SPT", userProfile: @"C:\Users\alice");
        var redactedStemless = ReportFormatter.Redact(stemlessReport, redactor);
        Assert.NotNull(redactedStemless.AssemblySummary);
        var brokenEntry = Assert.Single(redactedStemless.AssemblySummary.BrokenEntries);
        Assert.Equal(".dll", brokenEntry.AssemblyName);
        Assert.Equal("<SPT_DIR>/BepInEx/plugins/.dll", brokenEntry.AssemblyPath);

        using var redactedTextSw = new StringWriter();
        ReportFormatter.Format(stemlessReport, ReportFormat.Text, redactedTextSw, redactor: redactor);
        var redactedText = redactedTextSw.ToString();
        Assert.Contains("Assemblies: 1 clean, 1 broken: .dll (1)", redactedText, StringComparison.Ordinal);
        Assert.DoesNotContain("alice", redactedText, StringComparison.OrdinalIgnoreCase);
    }

    private static int CountOccurrences(string haystack, string needle)
    {
        var count = 0;
        var index = 0;
        while ((index = haystack.IndexOf(needle, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += needle.Length;
        }

        return count;
    }

    private static void AssertNoRawHeaderTokens(string rendered)
    {
        Assert.DoesNotContain("Capabilities:", rendered, StringComparison.Ordinal);
        Assert.DoesNotContain("interop=", rendered, StringComparison.Ordinal);
        Assert.DoesNotContain("refStubsOnly=", rendered, StringComparison.Ordinal);
        Assert.DoesNotContain("methodDb=", rendered, StringComparison.Ordinal);
        Assert.DoesNotContain("pdata=", rendered, StringComparison.Ordinal);
        Assert.DoesNotContain("dbMatched=", rendered, StringComparison.Ordinal);
        Assert.DoesNotContain("dynamic=", rendered, StringComparison.Ordinal);
        Assert.DoesNotContain("missing=", rendered, StringComparison.Ordinal);
    }

    private static string Render(
        DoctorReport report,
        ReportFormat format,
        bool full = false,
        string? baseDirectory = null)
    {
        using var sw = new StringWriter();
        ReportFormatter.Format(report, format, sw, full, baseDirectory);
        return sw.ToString();
    }
}
