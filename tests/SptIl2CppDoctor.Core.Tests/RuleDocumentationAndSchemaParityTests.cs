using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.CodeAnalysis.Diagnostics;
using SptIl2CppDoctor.Analyzers;
using SptIl2CppDoctor.Cli;
using SptIl2CppDoctor.Core.Analysis;
using SptIl2CppDoctor.Core.Formatting;
using SptIl2CppDoctor.Core.Metadata;
using SptIl2CppDoctor.Core.Models;
using Xunit;
using DoctorSeverity = SptIl2CppDoctor.Core.Models.DiagnosticSeverity;
using RoslynSeverity = Microsoft.CodeAnalysis.DiagnosticSeverity;

namespace SptIl2CppDoctor.Core.Tests;

public sealed class RuleDocumentationAndSchemaParityTests
{
    [Fact]
    public void RuleIds_RuleCatalog_AndRoslynDiagnosticDescriptors_Have100PercentParity()
    {
        // 1. Reflect all public const string rule IDs on RuleIds
        var ruleIdFields = typeof(RuleIds)
            .GetFields(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Where(static f => f.IsLiteral && !f.IsInitOnly && f.FieldType == typeof(string))
            .ToArray();

        Assert.Equal(53, ruleIdFields.Length);
        var reflectedRuleIds = ruleIdFields
            .Select(static f => (string)f.GetRawConstantValue()!)
            .ToArray();
        Assert.Equal(53, reflectedRuleIds.Distinct(StringComparer.Ordinal).Count());

        // 2. Verify 100% set equality and metadata completeness in RuleCatalog.All
        Assert.Equal(53, RuleCatalog.All.Count);
        var catalogIds = RuleCatalog.All.Select(static r => r.Id).ToArray();
        Assert.Equal(
            reflectedRuleIds.OrderBy(static x => x, StringComparer.Ordinal),
            catalogIds.OrderBy(static x => x, StringComparer.Ordinal));

        foreach (var rule in RuleCatalog.All)
        {
            Assert.True(RuleCatalog.TryGet(rule.Id.ToLowerInvariant(), out var lookedUp));
            Assert.Same(rule, lookedUp);
            Assert.False(string.IsNullOrWhiteSpace(rule.Category), $"Rule {rule.Id} missing Category.");
            Assert.False(string.IsNullOrWhiteSpace(rule.ShortDescription), $"Rule {rule.Id} missing ShortDescription.");
            Assert.False(string.IsNullOrWhiteSpace(rule.DefaultRecommendedFix), $"Rule {rule.Id} missing DefaultRecommendedFix.");
            Assert.Equal(SchemaConstants.BuildRuleHelpUri(rule.Id), rule.HelpUri);
            Assert.False(string.IsNullOrWhiteSpace(rule.BeforeSnippet), $"Rule {rule.Id} missing BeforeSnippet.");
            Assert.False(string.IsNullOrWhiteSpace(rule.AfterSnippet), $"Rule {rule.Id} missing AfterSnippet.");
        }

        // 3. Reflect DiagnosticDescriptors (SPTIL001-SPTIL030 + SPTSUP01-SPTSUP02) and live Roslyn analyzers/suppressors
        var analyzersAssembly = typeof(PluginLifecycleAnalyzer).Assembly;
        var descriptorsClass = analyzersAssembly.GetType("SptIl2CppDoctor.Analyzers.DiagnosticDescriptors", throwOnError: true)!;

        var descriptorFields = descriptorsClass
            .GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Where(static f => f.FieldType == typeof(Microsoft.CodeAnalysis.DiagnosticDescriptor))
            .Select(static f => (Microsoft.CodeAnalysis.DiagnosticDescriptor)f.GetValue(null)!)
            .ToArray();

        var suppressionFields = descriptorsClass
            .GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Where(static f => f.FieldType == typeof(Microsoft.CodeAnalysis.SuppressionDescriptor))
            .Select(static f => (Microsoft.CodeAnalysis.SuppressionDescriptor)f.GetValue(null)!)
            .ToArray();

        Assert.Equal(36, descriptorFields.Length);
        Assert.Equal(2, suppressionFields.Length);
        Assert.Equal(["SPTSUP01", "SPTSUP02"], suppressionFields.Select(static s => s.Id).OrderBy(static x => x, StringComparer.Ordinal).ToArray());

        var concreteAnalyzers = analyzersAssembly
            .GetExportedTypes()
            .Where(static t => !t.IsAbstract && typeof(DiagnosticAnalyzer).IsAssignableFrom(t) && !typeof(DiagnosticSuppressor).IsAssignableFrom(t))
            .Select(static t => (DiagnosticAnalyzer)Activator.CreateInstance(t)!)
            .ToArray();
        var supportedByAnalyzers = concreteAnalyzers
            .SelectMany(static a => a.SupportedDiagnostics)
            .DistinctBy(static d => d.Id)
            .ToArray();
        Assert.Equal(36, supportedByAnalyzers.Length);

        var concreteSuppressors = analyzersAssembly
            .GetExportedTypes()
            .Where(static t => !t.IsAbstract && typeof(DiagnosticSuppressor).IsAssignableFrom(t))
            .Select(static t => (DiagnosticSuppressor)Activator.CreateInstance(t)!)
            .ToArray();
        var supportedSuppressions = concreteSuppressors
            .SelectMany(static s => s.SupportedSuppressions)
            .Select(static s => s.Id)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(static x => x, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(["SPTSUP01", "SPTSUP02"], supportedSuppressions);

        foreach (var roslynDesc in descriptorFields)
        {
            Assert.True(RuleCatalog.TryGet(roslynDesc.Id, out var catalogRule), $"Roslyn rule {roslynDesc.Id} missing from RuleCatalog.");
            Assert.Equal(catalogRule.Category, roslynDesc.Category);
            Assert.Equal(catalogRule.DefaultSeverity, MapRoslynSeverity(roslynDesc.DefaultSeverity));
            Assert.Equal(SchemaConstants.BuildRuleHelpUri(roslynDesc.Id), roslynDesc.HelpLinkUri);
            Assert.Equal(catalogRule.HelpUri, roslynDesc.HelpLinkUri);
        }
    }

    [Fact]
    public void UnifiedEngineScanner_CreateEngineBAnalyzers_MatchesAllExportedNonSuppressorAnalyzers()
    {
        var analyzersAssembly = typeof(PluginLifecycleAnalyzer).Assembly;
        var expectedTypes = analyzersAssembly
            .GetExportedTypes()
            .Where(static t => !t.IsAbstract && typeof(DiagnosticAnalyzer).IsAssignableFrom(t) && !typeof(DiagnosticSuppressor).IsAssignableFrom(t))
            .OrderBy(static t => t.FullName, StringComparer.Ordinal)
            .ToArray();

        var registered = UnifiedEngineScanner.CreateEngineBAnalyzers();
        var registeredTypes = registered
            .Select(static a => a.GetType())
            .OrderBy(static t => t.FullName, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(22, expectedTypes.Length);
        Assert.Equal(expectedTypes.Length, registered.Length);
        Assert.Equal(expectedTypes.Length, registeredTypes.Distinct().Count());
        Assert.Equal(expectedTypes, registeredTypes);
    }

    [Fact]
    public void RulesMarkdown_Anchors_QuickIndexLinks_AndCodeBlocks_MatchAll46RulesAnd2Suppressors()
    {
        var repoRoot = FindRepositoryRoot();
        var rulesMdPath = Path.Combine(repoRoot, "docs", "RULES.md");
        Assert.True(File.Exists(rulesMdPath), $"Missing {rulesMdPath}.");

        var fullText = File.ReadAllText(rulesMdPath);
        var lines = fullText.Split('\n').Select(static l => l.TrimEnd('\r')).ToArray();

        var sectionLinesBySlug = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        string? currentRuleSlug = null;
        var inCodeFence = false;

        foreach (var line in lines)
        {
            if (line.StartsWith("```", StringComparison.Ordinal))
            {
                inCodeFence = !inCodeFence;
                if (currentRuleSlug is not null)
                {
                    sectionLinesBySlug[currentRuleSlug].Add(line);
                }
                continue;
            }

            if (!inCodeFence && line.StartsWith("### ", StringComparison.Ordinal))
            {
                var headingText = line[4..].Trim();
                var slug = ComputeGitHubHeadingSlug(headingText);
                if (!headingText.Contains(' ', StringComparison.Ordinal))
                {
                    Assert.False(sectionLinesBySlug.ContainsKey(slug), $"Duplicate rule heading anchor #{slug} in docs/RULES.md.");
                    sectionLinesBySlug[slug] = [];
                    currentRuleSlug = slug;
                    continue;
                }
            }

            if (!inCodeFence && line.StartsWith("## ", StringComparison.Ordinal))
            {
                currentRuleSlug = null;
                continue;
            }

            if (currentRuleSlug is not null)
            {
                sectionLinesBySlug[currentRuleSlug].Add(line);
            }
        }

        Assert.False(inCodeFence, "Unclosed fenced code block in docs/RULES.md.");

        var expectedRuleIds = RuleCatalog.All.Select(static r => r.Id).ToArray();
        var expectedSuppressorIds = new[] { "SPTSUP01", "SPTSUP02" };
        var expectedAllSlugs = expectedRuleIds
            .Concat(expectedSuppressorIds)
            .Select(static id => id.ToLowerInvariant())
            .OrderBy(static s => s, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(expectedAllSlugs, sectionLinesBySlug.Keys.OrderBy(static s => s, StringComparer.Ordinal).ToArray());

        foreach (var rule in RuleCatalog.All)
        {
            var slug = rule.Id.ToLowerInvariant();
            Assert.Contains($"[`{rule.Id}`](#{slug})", fullText, StringComparison.Ordinal);

            var sectionText = string.Join('\n', sectionLinesBySlug[slug]);
            Assert.Contains($"**Category:** `{rule.Category}`", sectionText, StringComparison.Ordinal);
            Assert.Contains($"**Severity:** `{rule.DefaultSeverity}`", sectionText, StringComparison.Ordinal);
            Assert.Contains($"**Certainty:** `{rule.DefaultCertainty}`", sectionText, StringComparison.Ordinal);
            Assert.Contains("- **Trigger:**", sectionText, StringComparison.Ordinal);
            Assert.Contains("- **Why it ", sectionText, StringComparison.Ordinal);

            var fenceOpeners = sectionLinesBySlug[slug].Count(static l => l.StartsWith("```", StringComparison.Ordinal) && l.Length > 3);
            Assert.True(fenceOpeners >= 2, $"Rule {rule.Id} in docs/RULES.md must include Before and After fenced code blocks (found {fenceOpeners}).");
        }

        foreach (var supId in expectedSuppressorIds)
        {
            var slug = supId.ToLowerInvariant();
            Assert.Contains($"[`{supId}`](#{slug})", fullText, StringComparison.Ordinal);
            var sectionText = string.Join('\n', sectionLinesBySlug[slug]);
            Assert.Contains("- **Trigger:**", sectionText, StringComparison.Ordinal);
            var fenceOpeners = sectionLinesBySlug[slug].Count(static l => l.StartsWith("```", StringComparison.Ordinal) && l.Length > 3);
            Assert.True(fenceOpeners >= 1, $"Suppressor {supId} in docs/RULES.md must include a fenced code example.");
        }
    }

    [Fact]
    public void PortableSkillMarkdown_StaysUnder80Lines_HasValidL02Frontmatter_AndBinaryDoneWhenGates()
    {
        var repoRoot = FindRepositoryRoot();
        var skillPath = Path.Combine(repoRoot, "skills", "spt-il2cpp-porting", "SKILL.md");
        Assert.True(File.Exists(skillPath), $"Missing {skillPath}.");

        var lines = File.ReadAllLines(skillPath);
        Assert.True(lines.Length <= 80, $"SKILL.md must be <= 80 lines, got {lines.Length}.");
        Assert.Equal("---", lines[0].Trim());

        var closingFrontmatterIdx = Array.FindIndex(lines, startIndex: 1, static l => l.Trim() == "---");
        Assert.True(closingFrontmatterIdx >= 3, "Missing closing YAML frontmatter fence in SKILL.md.");

        var frontmatterKeys = lines[1..closingFrontmatterIdx]
            .Where(static l => !string.IsNullOrWhiteSpace(l))
            .Select(static l => l.Split(':', 2)[0].Trim())
            .OrderBy(static k => k, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(["description", "name"], frontmatterKeys);

        var nameLine = lines[1..closingFrontmatterIdx].Single(static l => l.StartsWith("name:", StringComparison.Ordinal));
        var descLine = lines[1..closingFrontmatterIdx].Single(static l => l.StartsWith("description:", StringComparison.Ordinal));
        Assert.Equal("spt-il2cpp-porting", nameLine["name:".Length..].Trim());
        Assert.StartsWith("Use when ", descLine["description:".Length..].Trim(), StringComparison.Ordinal);

        var doneWhenCount = lines.Count(static l => l.Contains("**Done when:**", StringComparison.Ordinal));
        Assert.True(doneWhenCount >= 4, $"Expected at least 4 binary 'Done when:' gates in SKILL.md, found {doneWhenCount}.");
    }

    [Fact]
    public void Readme_VerifiedBaselineAndInstallSnippets_MatchUpstreamBaselineJsonAndDirectoryBuildProps()
    {
        var repoRoot = FindRepositoryRoot();

        var propsPath = Path.Combine(repoRoot, "Directory.Build.props");
        Assert.True(File.Exists(propsPath), $"Missing {propsPath}.");
        var propsDoc = XDocument.Load(propsPath);
        var expectedVersion = propsDoc.Descendants().FirstOrDefault(static e => e.Name.LocalName == "Version")?.Value;
        Assert.False(string.IsNullOrWhiteSpace(expectedVersion));

        var baselinePath = Path.Combine(repoRoot, "tools", "upstream-baseline.json");
        Assert.True(File.Exists(baselinePath), $"Missing {baselinePath}.");
        using var baselineDoc = JsonDocument.Parse(File.ReadAllText(baselinePath));
        var packages = baselineDoc.RootElement.GetProperty("nuget").GetProperty("packages");

        var expectedBaselineVersions = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pkg in packages.EnumerateArray())
        {
            var id = pkg.GetProperty("id").GetString();
            if (id is "SPTushonka.Modules" or "Il2CppInterop.Runtime" or "BepInEx.Unity.IL2CPP" or "EscapeFromTushonka.GameLibs" or "SPTushonka.Analyzers.IL2CPP")
            {
                var ver = pkg.GetProperty("latestVersion").GetString();
                Assert.False(string.IsNullOrWhiteSpace(ver), $"Missing latestVersion for {id}.");
                expectedBaselineVersions[id] = ver!;
            }
        }

        Assert.Equal(5, expectedBaselineVersions.Count);

        var readmePath = Path.Combine(repoRoot, "README.md");
        Assert.True(File.Exists(readmePath), $"Missing {readmePath}.");
        var readmeText = File.ReadAllText(readmePath);
        var readmeLines = readmeText.Split('\n').Select(static l => l.TrimEnd('\r')).ToArray();

        var baselineLine = readmeLines.SingleOrDefault(static l =>
            l.StartsWith("**Verified against SPT 5.0 baseline:**", StringComparison.Ordinal));
        Assert.NotNull(baselineLine);
        Assert.Contains($"`SPTushonka.Modules` `{expectedBaselineVersions["SPTushonka.Modules"]}`", baselineLine, StringComparison.Ordinal);
        Assert.Contains($"`Il2CppInterop.Runtime` `{expectedBaselineVersions["Il2CppInterop.Runtime"]}`", baselineLine, StringComparison.Ordinal);
        Assert.Contains($"`BepInEx.Unity.IL2CPP` `{expectedBaselineVersions["BepInEx.Unity.IL2CPP"]}`", baselineLine, StringComparison.Ordinal);
        Assert.Contains($"`EscapeFromTushonka.GameLibs` `{expectedBaselineVersions["EscapeFromTushonka.GameLibs"]}`", baselineLine, StringComparison.Ordinal);
        Assert.Contains($"`SPTushonka.Analyzers.IL2CPP` `{expectedBaselineVersions["SPTushonka.Analyzers.IL2CPP"]}`", baselineLine, StringComparison.Ordinal);

        var installHeading = $"## Install & Clean Uninstall (`{expectedVersion}`)";
        Assert.Contains(installHeading, readmeLines);
        var expectedInstallAnchor = $"#{ComputeGitHubHeadingSlug($"Install & Clean Uninstall ({expectedVersion})")}";
        Assert.Contains(expectedInstallAnchor, readmeText, StringComparison.Ordinal);

        Assert.Contains("## Pick Your Workflow", readmeLines);
        Assert.Contains($"dnx SptIl2CppDoctor.Cli@{expectedVersion} -- scan ./MyMod.sln --spt-dir", readmeText, StringComparison.Ordinal);
        Assert.Contains("$env:SPT_DIR", readmeText, StringComparison.Ordinal);
        Assert.Contains("--fail-on warn", readmeText, StringComparison.Ordinal);
        Assert.Contains($"dotnet tool install --global SptIl2CppDoctor.Cli --version {expectedVersion}", readmeText, StringComparison.Ordinal);
        var expectedUpdateCommand = expectedVersion!.Contains('-', StringComparison.Ordinal)
            ? "dotnet tool update --global SptIl2CppDoctor.Cli --prerelease"
            : "dotnet tool update --global SptIl2CppDoctor.Cli";
        Assert.Contains(expectedUpdateCommand, readmeText, StringComparison.Ordinal);
        if (!expectedVersion.Contains('-', StringComparison.Ordinal))
        {
            Assert.DoesNotContain("--prerelease", readmeText, StringComparison.Ordinal);
        }
        Assert.Contains("dotnet tool uninstall --global SptIl2CppDoctor.Cli", readmeText, StringComparison.Ordinal);
        Assert.Contains($"""<PackageReference Include="SptIl2CppDoctor.Analyzers" Version="{expectedVersion}" PrivateAssets="all" />""", readmeText, StringComparison.Ordinal);
        Assert.Contains($"spt-il2cpp-doctor-{expectedVersion}-win-x64.zip", readmeText, StringComparison.Ordinal);
        Assert.Contains($"releases/tag/v{expectedVersion}", readmeText, StringComparison.Ordinal);
        Assert.Contains("`BepInEx/plugins/` or `user/mods/`", readmeText, StringComparison.Ordinal);
        Assert.Contains("SptIl2CppDoctorCoexistenceMode", readmeText, StringComparison.Ordinal);
        Assert.Contains("SPTushonka.Analyzers.IL2CPP", readmeText, StringComparison.Ordinal);
        Assert.Contains("<WarningsAsErrors>", readmeText, StringComparison.Ordinal);
        Assert.Contains(".editorconfig", readmeText, StringComparison.Ordinal);
        Assert.Contains("SPTushonka.*", readmeText, StringComparison.Ordinal);
        Assert.Contains("[Environment]::SetEnvironmentVariable", readmeText, StringComparison.Ordinal);
        Assert.Contains("$SelectedText$", readmeText, StringComparison.Ordinal);
        Assert.Contains("$(CurText)", readmeText, StringComparison.Ordinal);
        Assert.Contains("--sarif \"${{ runner.temp }}/report.sarif\"", readmeText, StringComparison.Ordinal);
        Assert.Contains("if: always()", readmeText, StringComparison.Ordinal);
        Assert.Contains("security-events: write", readmeText, StringComparison.Ordinal);
        Assert.Contains("schemas/find.v1.schema.json", readmeText, StringComparison.Ordinal);

        var ideCiStart = Array.FindIndex(
            readmeLines,
            static l => l.StartsWith("### IDE External Tool & GitHub Actions SARIF", StringComparison.Ordinal));
        Assert.True(ideCiStart >= 0, "Missing '### IDE External Tool & GitHub Actions SARIF' section in README.md.");
        var ideCiEnd = Array.FindIndex(
            readmeLines,
            startIndex: ideCiStart + 1,
            static l => l.StartsWith("## ", StringComparison.Ordinal) || l.StartsWith("### ", StringComparison.Ordinal));
        var ideCiLineCount = (ideCiEnd >= 0 ? ideCiEnd : readmeLines.Length) - ideCiStart;
        // Trim trailing blank line before next heading when counting block lines
        while (ideCiLineCount > 0 && string.IsNullOrWhiteSpace(readmeLines[ideCiStart + ideCiLineCount - 1]))
        {
            ideCiLineCount--;
        }
        Assert.InRange(ideCiLineCount, 1, 20);
    }

    [Fact]
    public void IssueTemplates_Changelog_ReleaseWorkflow_AndVtTrustScript_MatchWave5Contracts()
    {
        var repoRoot = FindRepositoryRoot();

        var propsDoc = XDocument.Load(Path.Combine(repoRoot, "Directory.Build.props"));
        var expectedVersion = propsDoc.Descendants().FirstOrDefault(static e => e.Name.LocalName == "Version")?.Value;
        Assert.False(string.IsNullOrWhiteSpace(expectedVersion));
        Assert.Matches(@"^\d+\.\d+\.\d+", expectedVersion!);

        // 1. CHANGELOG.md contains a non-empty ## [1.5.0] heading matching Directory.Build.props
        var changelogText = File.ReadAllText(Path.Combine(repoRoot, "CHANGELOG.md"));
        Assert.Matches($@"(?m)^## \[{Regex.Escape(expectedVersion!)}\](?:\s|$)", changelogText);

        // 2. .github/ISSUE_TEMPLATE/config.yml and bug-report.yml
        var issueConfigPath = Path.Combine(repoRoot, ".github", "ISSUE_TEMPLATE", "config.yml");
        Assert.True(File.Exists(issueConfigPath), $"Missing {issueConfigPath}.");
        var issueConfigText = File.ReadAllText(issueConfigPath);
        Assert.Contains("blank_issues_enabled: true", issueConfigText, StringComparison.Ordinal);
        Assert.Contains("contact_links:", issueConfigText, StringComparison.Ordinal);
        Assert.Contains("https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/docs/RULES.md", issueConfigText, StringComparison.Ordinal);
        Assert.Contains("https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/README.md", issueConfigText, StringComparison.Ordinal);

        var bugReportPath = Path.Combine(repoRoot, ".github", "ISSUE_TEMPLATE", "bug-report.yml");
        var bugReportText = File.ReadAllText(bugReportPath);
        Assert.Contains($"e.g. {expectedVersion}", bugReportText, StringComparison.Ordinal);
        Assert.Contains("id: check_scope", bugReportText, StringComparison.Ordinal);
        Assert.Contains("id: coexistence_mode", bugReportText, StringComparison.Ordinal);
        Assert.Contains("--format markdown", bugReportText, StringComparison.Ordinal);

        // Ensure optional check_scope and coexistence_mode blocks carry required: false
        foreach (var optionalId in new[] { "id: check_scope", "id: coexistence_mode" })
        {
            var idx = bugReportText.IndexOf(optionalId, StringComparison.Ordinal);
            Assert.True(idx >= 0);
            var nextFieldIdx = bugReportText.IndexOf("\n  - type:", idx + optionalId.Length, StringComparison.Ordinal);
            var fieldBlock = nextFieldIdx >= 0 ? bugReportText[idx..nextFieldIdx] : bugReportText[idx..];
            Assert.Contains("required: false", fieldBlock, StringComparison.Ordinal);
        }

        // 3. .github/workflows/release.yml passes ContinuousIntegrationBuild=true on both publish and pack build, and attests extracted exe outside dist/
        var releaseYmlPath = Path.Combine(repoRoot, ".github", "workflows", "release.yml");
        var releaseYmlText = File.ReadAllText(releaseYmlPath);
        var ciBuildMatches = Regex.Matches(releaseYmlText, @"-p:ContinuousIntegrationBuild=true");
        Assert.True(ciBuildMatches.Count >= 2, $"Expected -p:ContinuousIntegrationBuild=true on both dotnet publish and dotnet build in release.yml, found {ciBuildMatches.Count}.");
        Assert.Contains("attest-stage/spt-il2cpp-doctor.exe", releaseYmlText, StringComparison.Ordinal);

        // 4. Hermetic execution of .github/scripts/update-vt-notes.ps1 (blank VT_API_KEY idempotent trust block + zip traversal rejection)
        if (PwshExecutablePath.Value is not { } pwsh)
        {
            return;
        }

        var vtScriptPath = Path.Combine(repoRoot, ".github", "scripts", "update-vt-notes.ps1");
        var sandboxRoot = Path.Combine(Path.GetTempPath(), $"spt_vt_script_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(sandboxRoot);
        try
        {
            var distDir = Path.Combine(sandboxRoot, "dist");
            var fakeBinDir = Path.Combine(sandboxRoot, "bin");
            var childTempDir = Path.Combine(sandboxRoot, "child-temp");
            var releaseBodyPath = Path.Combine(sandboxRoot, "release-body.md");
            Directory.CreateDirectory(distDir);
            Directory.CreateDirectory(fakeBinDir);
            Directory.CreateDirectory(childTempDir);

            File.WriteAllText(releaseBodyPath, "### Added\n- Initial changelog notes.\n");
            File.WriteAllBytes(Path.Combine(distDir, $"SptIl2CppDoctor.Analyzers.{expectedVersion}.nupkg"), [1, 2, 3, 4]);
            File.WriteAllBytes(Path.Combine(distDir, $"SptIl2CppDoctor.Cli.{expectedVersion}.nupkg"), [5, 6, 7, 8]);

            var zipFileName = $"spt-il2cpp-doctor-{expectedVersion}-win-x64.zip";
            var zipPath = Path.Combine(distDir, zipFileName);
            byte[] exePayload = "MZ-fake-single-file-payload"u8.ToArray();
            var expectedExeSha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(exePayload)).ToLowerInvariant();

            using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            {
                var exeEntry = archive.CreateEntry("spt-il2cpp-doctor.exe");
                using (var s = exeEntry.Open())
                {
                    s.Write(exePayload);
                }

                var readmeEntry = archive.CreateEntry("README.md");
                using (var s = new StreamWriter(readmeEntry.Open()))
                {
                    s.Write("# spt-il2cpp-doctor");
                }
            }

            var checksumsPath = Path.Combine(distDir, "checksums.txt");
            const string originalChecksums = "deadbeef  placeholder\n";
            File.WriteAllText(checksumsPath, originalChecksums);
            var distSnapshotBefore = Directory.GetFiles(distDir).OrderBy(static p => p, StringComparer.Ordinal).ToArray();

            // Write cross-platform fake 'gh' CLI shim
            var fakeGhPs1 = Path.Combine(fakeBinDir, "fake-gh.ps1");
            File.WriteAllText(
                fakeGhPs1,
                """
                if ($args.Count -ge 2 -and $args[0] -eq 'release' -and $args[1] -eq 'view') {
                    Get-Content -LiteralPath $env:FAKE_GH_RELEASE_BODY_PATH -Raw
                    exit 0
                }
                if ($args.Count -ge 2 -and $args[0] -eq 'release' -and $args[1] -eq 'edit') {
                    $idx = [Array]::IndexOf($args, '--notes-file')
                    if ($idx -lt 0 -or ($idx + 1) -ge $args.Count) { exit 2 }
                    Copy-Item -LiteralPath $args[$idx + 1] -Destination $env:FAKE_GH_RELEASE_BODY_PATH -Force
                    exit 0
                }
                exit 2
                """);

            if (OperatingSystem.IsWindows())
            {
                File.WriteAllText(
                    Path.Combine(fakeBinDir, "gh.cmd"),
                    $"@echo off{Environment.NewLine}\"{pwsh}\" -NoProfile -File \"%~dp0fake-gh.ps1\" %*{Environment.NewLine}exit /b %ERRORLEVEL%{Environment.NewLine}");
            }
            else
            {
                var shPath = Path.Combine(fakeBinDir, "gh");
                File.WriteAllText(
                    shPath,
                    $"#!/bin/sh\nexec \"{pwsh}\" -NoProfile -File \"$(dirname \"$0\")/fake-gh.ps1\" \"$@\"\n");
                File.SetUnixFileMode(
                    shPath,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                    UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                    UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            }

            (int ExitCode, string Stdout, string Stderr) RunVtScript(string targetDistDir)
            {
                var psi = new ProcessStartInfo(pwsh)
                {
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                };
                var existingPath = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
                psi.Environment["PATH"] = $"{fakeBinDir}{Path.PathSeparator}{existingPath}";
                psi.Environment["FAKE_GH_RELEASE_BODY_PATH"] = releaseBodyPath;
                psi.Environment["VT_API_KEY"] = string.Empty;
                psi.Environment["TEMP"] = childTempDir;
                psi.Environment["TMP"] = childTempDir;
                psi.Environment["TMPDIR"] = childTempDir;

                psi.ArgumentList.Add("-NoProfile");
                psi.ArgumentList.Add("-NonInteractive");
                psi.ArgumentList.Add("-File");
                psi.ArgumentList.Add(vtScriptPath);
                psi.ArgumentList.Add("-Tag");
                psi.ArgumentList.Add($"v{expectedVersion}");
                psi.ArgumentList.Add("-ArtifactsDir");
                psi.ArgumentList.Add(targetDistDir);
                psi.ArgumentList.Add("-Repository");
                psi.ArgumentList.Add("TerribleTurtle/spt-il2cpp-doctor");

                using var proc = Process.Start(psi)!;
                var stdout = proc.StandardOutput.ReadToEnd();
                var stderr = proc.StandardError.ReadToEnd();
                proc.WaitForExit();
                return (proc.ExitCode, stdout, stderr);
            }

            // Run 1 (blank VT_API_KEY): renders SHA-256 table including extracted .exe + always-on SLSA/SmartScreen block, leaves dist/ untouched, cleans temp
            var run1 = RunVtScript(distDir);
            Assert.True(run1.ExitCode == 0, $"update-vt-notes.ps1 failed (exit {run1.ExitCode}):\n{run1.Stdout}\n{run1.Stderr}");
            Assert.Equal(distSnapshotBefore, Directory.GetFiles(distDir).OrderBy(static p => p, StringComparer.Ordinal).ToArray());
            Assert.Equal(originalChecksums, File.ReadAllText(checksumsPath));
            Assert.Empty(Directory.GetFileSystemEntries(childTempDir));

            var notesAfterRun1 = File.ReadAllText(releaseBodyPath);
            Assert.Contains("<!-- virustotal-verification:start -->", notesAfterRun1, StringComparison.Ordinal);
            Assert.Contains("<!-- virustotal-verification:end -->", notesAfterRun1, StringComparison.Ordinal);
            Assert.Contains($"`spt-il2cpp-doctor.exe` (inside `{zipFileName}`)", notesAfterRun1, StringComparison.Ordinal);
            Assert.Contains(expectedExeSha, notesAfterRun1, StringComparison.Ordinal);
            Assert.Contains("gh attestation verify", notesAfterRun1, StringComparison.Ordinal);
            Assert.Contains($"`Unblock-File .\\{zipFileName}`", notesAfterRun1, StringComparison.Ordinal);
            Assert.Contains("`-p:ContinuousIntegrationBuild=true`", notesAfterRun1, StringComparison.Ordinal);
            Assert.Contains($"`dotnet tool install --global SptIl2CppDoctor.Cli --version {expectedVersion}`", notesAfterRun1, StringComparison.Ordinal);
            Assert.Contains("SmartScreen", notesAfterRun1, StringComparison.Ordinal);

            // Run 2 (idempotency): re-running produces identical release body with exactly 1 marker pair
            var run2 = RunVtScript(distDir);
            Assert.Equal(0, run2.ExitCode);
            var notesAfterRun2 = File.ReadAllText(releaseBodyPath);
            Assert.Equal(notesAfterRun1.TrimEnd(), notesAfterRun2.TrimEnd());
            Assert.Single(Regex.Matches(notesAfterRun2, @"<!-- virustotal-verification:start -->"));

            // Run 3 (traversal rejection): zip entry containing '../' must fail loudly and still clean childTempDir
            var badDistDir = Path.Combine(sandboxRoot, "bad-dist");
            Directory.CreateDirectory(badDistDir);
            using (var badZip = ZipFile.Open(Path.Combine(badDistDir, zipFileName), ZipArchiveMode.Create))
            {
                var traversalEntry = badZip.CreateEntry("../spt-il2cpp-doctor.exe");
                using var s = traversalEntry.Open();
                s.Write(exePayload);
            }

            var run3 = RunVtScript(badDistDir);
            Assert.NotEqual(0, run3.ExitCode);
            Assert.Empty(Directory.GetFileSystemEntries(childTempDir));
        }
        finally
        {
            if (Directory.Exists(sandboxRoot))
            {
                Directory.Delete(sandboxRoot, recursive: true);
            }
        }
    }

    [Fact]
    public void CoexistenceDocumentation_AndUpstreamBaselineJson_AreInParity()
    {
        var repoRoot = FindRepositoryRoot();

        // 1. Upstream baseline JSON pins SPTushonka.Analyzers.IL2CPP, analyzersSurface, and wikiSurfaces
        var baselinePath = Path.Combine(repoRoot, "tools", "upstream-baseline.json");
        Assert.True(File.Exists(baselinePath), $"Missing {baselinePath}.");
        using var baselineDoc = JsonDocument.Parse(File.ReadAllText(baselinePath));
        var root = baselineDoc.RootElement;

        var packages = root.GetProperty("nuget").GetProperty("packages").EnumerateArray().ToArray();
        var analyzersPkg = Assert.Single(
            packages,
            static p => string.Equals(p.GetProperty("id").GetString(), "SPTushonka.Analyzers.IL2CPP", StringComparison.Ordinal));
        var analyzersPkgVersion = analyzersPkg.GetProperty("latestVersion").GetString();
        Assert.False(string.IsNullOrWhiteSpace(analyzersPkgVersion));

        var analyzersSurface = root.GetProperty("analyzersSurface");
        Assert.Equal("SPTushonka.Analyzers.IL2CPP", analyzersSurface.GetProperty("packageId").GetString());
        Assert.Equal(analyzersPkgVersion, analyzersSurface.GetProperty("version").GetString());
        Assert.False(string.IsNullOrWhiteSpace(analyzersSurface.GetProperty("readmeSha256").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(analyzersSurface.GetProperty("gameClassAttributesSha256").GetString()));

        var rulesCount = analyzersSurface.GetProperty("rulesCount").GetInt32();
        var dllRuleIdsCount = analyzersSurface.GetProperty("dllRuleIdsCount").GetInt32();
        Assert.True(rulesCount >= 37, $"Expected at least 37 upstream analyzer rules, got {rulesCount}.");
        Assert.Equal(rulesCount, analyzersSurface.GetProperty("rules").EnumerateObject().Count());
        Assert.Equal(rulesCount, dllRuleIdsCount);
        Assert.Equal(dllRuleIdsCount, analyzersSurface.GetProperty("dllRuleIds").GetArrayLength());

        var wikiSurfaces = root.GetProperty("wikiSurfaces");
        Assert.Equal("SP-Tushonka/wiki", wikiSurfaces.GetProperty("repo").GetString());
        Assert.Equal("main", wikiSurfaces.GetProperty("branch").GetString());
        Assert.Equal(3, wikiSurfaces.GetProperty("filesCount").GetInt32());
        var wikiFiles = wikiSurfaces.GetProperty("files");
        foreach (var expectedWikiPath in new[]
                 {
                     "modding/NuGet_Packages.md",
                     "modding/SPT_50_Modding/Working_With_IL2CPP.md",
                     "modding/SPT_50_Modding/Porting_Client_Mods_41_to_50.md",
                 })
        {
            Assert.True(wikiFiles.TryGetProperty(expectedWikiPath, out var shaEl), $"Missing wiki path '{expectedWikiPath}' in upstream-baseline.json.");
            Assert.False(string.IsNullOrWhiteSpace(shaEl.GetString()));
        }

        var githubRepos = root.GetProperty("github").GetProperty("repos")
            .EnumerateArray()
            .Select(static r => r.GetProperty("repo").GetString())
            .ToArray();
        Assert.DoesNotContain("SP-Tushonka/wiki", githubRepos);

        // 2. docs/RULES.md coexistence matrix, severity opt-outs, and narrowed per-rule notes
        var rulesMdPath = Path.Combine(repoRoot, "docs", "RULES.md");
        var rulesText = File.ReadAllText(rulesMdPath);
        const string coexistenceHeader = "## Coexistence with `SPTushonka.Analyzers.IL2CPP`";
        var headerIndex = rulesText.IndexOf(coexistenceHeader, StringComparison.Ordinal);
        Assert.True(headerIndex >= 0, $"Missing '{coexistenceHeader}' section in docs/RULES.md.");

        var nextSectionIndex = rulesText.IndexOf("\n## ", headerIndex + coexistenceHeader.Length, StringComparison.Ordinal);
        var coexistenceSection = nextSectionIndex >= 0
            ? rulesText[headerIndex..nextSectionIndex]
            : rulesText[headerIndex..];

        Assert.Contains("SptIl2CppDoctorCoexistenceMode", coexistenceSection, StringComparison.Ordinal);
        Assert.Contains("Upstream Severity", coexistenceSection, StringComparison.Ordinal);
        Assert.Contains("<WarningsAsErrors>", coexistenceSection, StringComparison.Ordinal);
        Assert.Contains(".editorconfig", coexistenceSection, StringComparison.Ordinal);

        string[] deferredRules = ["SPTIL004", "SPTIL005", "SPTIL006", "SPTIL008", "SPTIL009", "SPTIL014", "SPTIL019"];
        foreach (var ruleId in deferredRules)
        {
            Assert.Contains($"| `{ruleId}` |", coexistenceSection, StringComparison.Ordinal);
        }

        // Guard: SPTIL005 maps to upstream SPT0008 (not SPT0007)
        Assert.Contains("| `SPTIL005` | `Error` | Deferred | `SPT0008` |", coexistenceSection, StringComparison.Ordinal);

        string[] narrowedRules = ["SPTIL001", "SPTIL007", "SPTIL010", "SPTIL011", "SPTIL013", "SPTIL016", "SPTIL017", "SPTIL018", "SPTIL020", "SPTIL021", "SPTIL025", "SPTIL030", "SPTIL031"];
        foreach (var ruleId in narrowedRules)
        {
            Assert.Contains($"| `{ruleId}` |", coexistenceSection, StringComparison.Ordinal);
            var ruleHeading = $"### {ruleId}";
            var ruleStart = rulesText.IndexOf(ruleHeading, StringComparison.Ordinal);
            Assert.True(ruleStart >= 0, $"Missing section '{ruleHeading}' in docs/RULES.md.");
            var ruleEnd = rulesText.IndexOf("\n### ", ruleStart + ruleHeading.Length, StringComparison.Ordinal);
            var ruleBody = ruleEnd >= 0 ? rulesText[ruleStart..ruleEnd] : rulesText[ruleStart..];
            Assert.Contains("**Coexistence (`auto` / `defer`):**", ruleBody, StringComparison.Ordinal);
        }

        // Guard: never recommend raw [HarmonyPatch] in After examples (contradicts SPT0014 / wiki)
        foreach (var rule in RuleCatalog.All)
        {
            if (rule.AfterSnippet is not null)
            {
                Assert.DoesNotContain("[HarmonyPatch", rule.AfterSnippet, StringComparison.Ordinal);
            }
        }

        var searchPos = 0;
        while ((searchPos = rulesText.IndexOf("**After", searchPos, StringComparison.Ordinal)) >= 0)
        {
            var codeStart = rulesText.IndexOf("```csharp", searchPos, StringComparison.Ordinal);
            if (codeStart < 0)
            {
                break;
            }

            var codeEnd = rulesText.IndexOf("```", codeStart + 9, StringComparison.Ordinal);
            Assert.True(codeEnd > codeStart);
            var afterCode = rulesText[codeStart..codeEnd];
            Assert.DoesNotContain("[HarmonyPatch", afterCode, StringComparison.Ordinal);
            searchPos = codeEnd + 3;
        }

        // Guard: SPTSUP02 docs reflect actual PatchReverse support and do not claim Harmony* suppression
        var sup02Start = rulesText.IndexOf("### SPTSUP02", StringComparison.Ordinal);
        Assert.True(sup02Start >= 0);
        var sup02Body = rulesText[sup02Start..];
        Assert.Contains("[PatchReverse]", sup02Body, StringComparison.Ordinal);
        Assert.DoesNotContain("[HarmonyPrefix]", sup02Body, StringComparison.Ordinal);

        // 3. Portable SKILL.md documents coexistence
        var skillText = File.ReadAllText(Path.Combine(repoRoot, "skills", "spt-il2cpp-porting", "SKILL.md"));
        Assert.Contains("SptIl2CppDoctorCoexistenceMode", skillText, StringComparison.Ordinal);
        Assert.Contains("SPTushonka.Analyzers.IL2CPP", skillText, StringComparison.Ordinal);
    }

    [Fact]
    public void DoctorReportSchema_Draft2020_12_ValidatesRenderedJson_AndRejectsMalformedPayloads()
    {
        var repoRoot = FindRepositoryRoot();
        var schemaPath = Path.Combine(repoRoot, "schemas", "doctor-report.v1.schema.json");
        Assert.True(File.Exists(schemaPath), $"Missing {schemaPath}.");

        using var schemaDoc = JsonDocument.Parse(File.ReadAllText(schemaPath));
        Assert.Equal("https://json-schema.org/draft/2020-12/schema", schemaDoc.RootElement.GetProperty("$schema").GetString());
        AssertAllObjectsDisallowAdditionalProperties(schemaDoc.RootElement);

        // 1. Clean report (without patchResolution)
        var cleanReport = new DoctorReport(
            Command: "check-project",
            ScannedAssemblies: ["C:/repo/CleanMod.csproj"],
            Capabilities: new ScanCapabilities(false, false, false, false),
            PatchResolution: null,
            Diagnostics: []);

        // 2. Full scan report (with patchResolution, .dll diagnostic, and .cs diagnostic with 1-based line/col/endLine)
        var fullReport = new DoctorReport(
            Command: "scan",
            ScannedAssemblies: ["C:/repo/Mod.csproj", "C:/repo/bin/Release/net10.0/Mod.dll"],
            Capabilities: new ScanCapabilities(true, false, true, true),
            PatchResolution: new PatchResolutionSummary(10, 9, 1, 0, 9),
            Diagnostics:
            [
                new DoctorDiagnostic(
                    RuleId: RuleIds.Sptil008InlinedTarget,
                    Severity: DoctorSeverity.Warning,
                    Certainty: DiagnosticCertainty.ConfirmedTrap,
                    Message: "Target EFT.AbstractGame.get_InRaid is AOT-inlined.",
                    RecommendedFix: "Patch callers in [InlinedInto.Callers].",
                    AssemblyName: "Mod",
                    AssemblyPath: null,
                    SourceType: "Mod.InRaidPatch",
                    SourceMember: "GetTargetMethod",
                    TargetAssembly: "Assembly-CSharp",
                    TargetType: "EFT.AbstractGame",
                    TargetMember: "get_InRaid",
                    FilePath: "C:/repo/Patches/InRaidPatch.cs",
                    Line: 18,
                    Column: 13,
                    EndLine: 19),
                new DoctorDiagnostic(
                    RuleId: RuleIds.MissingMember,
                    Severity: DoctorSeverity.Error,
                    Certainty: DiagnosticCertainty.ApiDiffHandoff,
                    Message: "Member RemovedMethod() is missing.",
                    RecommendedFix: "Migrate to 5.0 counterpart.",
                    AssemblyName: "Mod",
                    AssemblyPath: "C:/repo/bin/Release/net10.0/Mod.dll",
                    SourceType: "Mod.InRaidPatch",
                    SourceMember: "Postfix",
                    TargetAssembly: "Assembly-CSharp",
                    TargetType: "EFT.Player",
                    TargetMember: "RemovedMethod"),
            ]);

        // 3. Sliced --limit 0 summary-only report
        var slicedSummaryOnly = fullReport.Slice(limit: 0);

        string[] validPayloads =
        [
            RenderDoctorJson(cleanReport),
            RenderDoctorJson(fullReport),
            RenderDoctorJson(slicedSummaryOnly),
        ];

        foreach (var validJson in validPayloads)
        {
            AssertValidAgainstDraft202012Schema(schemaDoc.RootElement, schemaPath, validJson);
        }

        // Negative mutations must all be rejected
        var baseNode = JsonNode.Parse(validPayloads[1])!.AsObject();

        var wrongSchemaVersion = baseNode.DeepClone().AsObject();
        wrongSchemaVersion["schemaVersion"] = 2;

        var unknownRootProperty = baseNode.DeepClone().AsObject();
        unknownRootProperty["unexpectedField"] = "nope";

        var unknownDiagProperty = baseNode.DeepClone().AsObject();
        unknownDiagProperty["diagnostics"]![0]!.AsObject()["snippet"] = "forbidden";

        var invalidCommand = baseNode.DeepClone().AsObject();
        invalidCommand["command"] = "explain";

        var zeroLineNumber = baseNode.DeepClone().AsObject();
        zeroLineNumber["diagnostics"]![0]!.AsObject()["line"] = 0;

        var missingSummaryField = baseNode.DeepClone().AsObject();
        missingSummaryField["summary"]!.AsObject().Remove("omittedDiagnostics");

        string[] invalidPayloads =
        [
            wrongSchemaVersion.ToJsonString(),
            unknownRootProperty.ToJsonString(),
            unknownDiagProperty.ToJsonString(),
            invalidCommand.ToJsonString(),
            zeroLineNumber.ToJsonString(),
            missingSummaryField.ToJsonString(),
        ];

        foreach (var badJson in invalidPayloads)
        {
            AssertInvalidAgainstDraft202012Schema(schemaDoc.RootElement, schemaPath, badJson);
        }
    }

    [Fact]
    public void SymbolMappingSchema_Draft2020_12_ValidatesRenderedJson_AndRejectsMalformedPayloads()
    {
        var repoRoot = FindRepositoryRoot();
        var schemaPath = Path.Combine(repoRoot, "schemas", "symbol-mapping.v1.schema.json");
        Assert.True(File.Exists(schemaPath), $"Missing {schemaPath}.");

        using var schemaDoc = JsonDocument.Parse(File.ReadAllText(schemaPath));
        Assert.Equal("https://json-schema.org/draft/2020-12/schema", schemaDoc.RootElement.GetProperty("$schema").GetString());
        AssertAllObjectsDisallowAdditionalProperties(schemaDoc.RootElement);

        var candidate = new SymbolCandidateMatch(
            TargetAssembly: "Assembly-CSharp",
            TargetType: "EFT.LocalGame",
            TargetMethod: "ModifyBossWaveSettings",
            Signature: "static BossLocationSpawn[] ModifyBossWaveSettings(ELocalMode, WavesSettings, BossLocationSpawn[])",
            Score: 98.5,
            IsPdmLocalFunction: false,
            ObfuscatedNativeName: null,
            IsInlined: false,
            CallerCount: 3);

        var symReport = new SymbolMappingReport(
            TargetQuery: "EFT.LocalGame.smethod_8",
            Entries:
            [
                new SymbolMappingEntry(
                    QuerySymbol: "EFT.LocalGame.smethod_8",
                    SourceType: "EFT.LocalGame",
                    SourceMethod: "smethod_8",
                    SourceSignature: "static BossLocationSpawn[] smethod_8(Boolean, WavesSettings, BossLocationSpawn[])",
                    LeftNeighborAnchor: "ModifySettings",
                    RightNeighborAnchor: "CreateBotByProfile",
                    SharedAnchorCount: 14,
                    Confidence: SymbolConfidenceBand.High,
                    BestMatch: candidate,
                    Candidates: [candidate],
                    Notes: string.Empty),
                new SymbolMappingEntry(
                    QuerySymbol: "UnknownType.method_99",
                    SourceType: "UnknownType",
                    SourceMethod: null,
                    SourceSignature: null,
                    LeftNeighborAnchor: null,
                    RightNeighborAnchor: null,
                    SharedAnchorCount: 0,
                    Confidence: SymbolConfidenceBand.Unmatched,
                    BestMatch: null,
                    Candidates: [],
                    Notes: "Type 'UnknownType' was not found in SPT 4.1 assemblies."),
            ]);

        string validJson;
        using (var sw = new StringWriter())
        {
            ReportFormatter.Format(symReport, ReportFormat.Json, sw);
            validJson = sw.ToString();
        }

        AssertValidAgainstDraft202012Schema(schemaDoc.RootElement, schemaPath, validJson);

        var baseNode = JsonNode.Parse(validJson)!.AsObject();

        var wrongCommand = baseNode.DeepClone().AsObject();
        wrongCommand["command"] = "scan";

        var extraCandidateProp = baseNode.DeepClone().AsObject();
        extraCandidateProp["entries"]![0]!["bestMatch"]!.AsObject()["extra"] = 123;

        var badConfidence = baseNode.DeepClone().AsObject();
        badConfidence["entries"]![0]!.AsObject()["confidence"] = "Guaranteed";

        var missingEntries = baseNode.DeepClone().AsObject();
        missingEntries.Remove("entries");

        foreach (var badJson in new[]
                 {
                     wrongCommand.ToJsonString(),
                     extraCandidateProp.ToJsonString(),
                     badConfidence.ToJsonString(),
                     missingEntries.ToJsonString(),
                 })
        {
            AssertInvalidAgainstDraft202012Schema(schemaDoc.RootElement, schemaPath, badJson);
        }
    }

    [Fact]
    public void InspectSchema_Draft2020_12_ValidatesRenderedJson_AndRejectsMalformedPayloads()
    {
        var repoRoot = FindRepositoryRoot();
        var schemaPath = Path.Combine(repoRoot, "schemas", "inspect.v1.schema.json");
        Assert.True(File.Exists(schemaPath), $"Missing {schemaPath}.");

        using var schemaDoc = JsonDocument.Parse(File.ReadAllText(schemaPath));
        Assert.Equal("https://json-schema.org/draft/2020-12/schema", schemaDoc.RootElement.GetProperty("$schema").GetString());
        AssertAllObjectsDisallowAdditionalProperties(schemaDoc.RootElement);

        var inspectedType = new InspectedTypeInfo(
            AssemblyName: "Assembly-CSharp",
            AssemblyPath: "D:/SPT5.0/BepInEx/interop/Assembly-CSharp.dll",
            OriginTier: Core.Metadata.AssemblyOriginTier.Interop,
            IsReferenceAssembly: false,
            FullName: "EFT.AbstractGame",
            MetadataToken: "0x02000412",
            TypeKind: "Class",
            IsAbstract: true,
            IsSealed: false,
            GenericArity: 0,
            ObfuscatedName: "GClass1204",
            BaseChain: ["UnityEngine.MonoBehaviour", "UnityEngine.Behaviour", "UnityEngine.Component", "UnityEngine.Object", "Il2CppSystem.Object", "Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase", "System.Object"],
            Interfaces: ["System.IDisposable"],
            IsIl2CppObjectBase: true,
            IsNonBlittableValueTypeBox: false,
            IsBlittableClrValueType: false,
            HasCloneMethod: false,
            FieldCount: 18,
            PropertyCount: 24,
            MethodCount: 72);

        var callerCand1 = new InspectedCallerCandidate(
            AssemblyName: "Assembly-CSharp",
            DeclaringType: "EFT.LocalGame",
            MethodName: "Stop",
            Signature: "virtual System.Void Stop(System.String profileId, EFT.ExitStatus exitStatus, System.Single exitTime)",
            MetadataToken: "0x06008100",
            BackingKind: Core.Metadata.Il2CppBackingKind.NativeMethod,
            NativeRva: "0x1A2B30",
            SharedRvaCount: 1,
            SharedBodyGuard: SharedBodyGuardStatus.NotShared,
            CallerCount: 2,
            IsInlined: false,
            InlinedCallerCount: 0,
            DirectCalls: null,
            IsPdataInlinedLeaf: false,
            IsSharedNativeBody: false,
            IsGenericSharedBody: false,
            Verdict: PatchabilityVerdict.Patchable);

        var callerCand2A = callerCand1 with
        {
            DeclaringType = "EFT.OverloadHost",
            MethodName = "Dispatch",
            Signature = "System.Void Dispatch(Alpha.Packet p)",
            MetadataToken = "0x06008101",
            IsSharedNativeBody = true,
            SharedRvaCount = 2,
            SharedBodyGuard = SharedBodyGuardStatus.Win64SlotGuarded,
            Verdict = PatchabilityVerdict.SharedNativeBody,
        };
        var callerCand2B = callerCand2A with
        {
            Signature = "System.Void Dispatch(Beta.Packet p)",
            MetadataToken = "0x06008102",
        };

        var memberReport = new InspectReport(
            Query: "EFT.AbstractGame.get_InRaid",
            Found: true,
            TargetKind: InspectTargetKind.Member,
            Capabilities: new ScanCapabilities(true, false, true, true),
            Type: inspectedType,
            Methods:
            [
                new InspectedMethodInfo(
                    Name: "get_InRaid",
                    Signature: "System.Boolean get_InRaid()",
                    MetadataToken: "0x06007001",
                    ObfuscatedName: null,
                    IsStatic: false,
                    IsVirtual: false,
                    IsAbstract: false,
                    IsConstructor: false,
                    GenericArity: 0,
                    BackingKind: Core.Metadata.Il2CppBackingKind.NativeMethod,
                    HasNegativeOverloadPriority: false,
                    CallerCount: 0,
                    InlinedInto: new InspectedInlinedIntoInfo(
                        Count: 3,
                        DirectCalls: 0,
                        Callers:
                        [
                            "EFT.LocalGame.Stop(String, ExitStatus, Single)",
                            "EFT.OverloadHost.Dispatch(Packet)",
                            "sub_1060F40",
                        ],
                        ForwardsTo: null),
                    NativeBody: new InspectedNativeBodyInfo(
                        Rva: "0x190020",
                        SharedRvaCount: 2,
                        Sharers: ["EFT.AbstractGame.get_InRaid", "EFT.ClientPlayer.get_IsAlive"],
                        SharedBodyGuard: SharedBodyGuardStatus.Win64SlotGuarded,
                        HasPdataUnwindEntry: false,
                        IsPdataInlinedLeaf: false),
                    IsInlined: true,
                    IsSharedNativeBody: true,
                    IsGenericSharedBody: false,
                    Verdict: PatchabilityVerdict.InlinedByCallers,
                    PatchNotes: ["AOT-inlined into 3 native callers (0 direct calls); patch non-inlined EFT callers instead."],
                    OneHopCallers:
                    [
                        new InspectedCallerResolution(
                            RawDescription: "EFT.LocalGame.Stop(String, ExitStatus, Single)",
                            Relation: CallerRelationKind.InlinedCaller,
                            Status: CallerResolutionStatus.Resolved,
                            AmbiguousOverload: false,
                            IsGlobalEngineOrBcl: false,
                            NativeRva: "0x1A2B30",
                            Candidates: [callerCand1],
                            Notes: string.Empty),
                        new InspectedCallerResolution(
                            RawDescription: "EFT.OverloadHost.Dispatch(Packet)",
                            Relation: CallerRelationKind.InlinedCaller,
                            Status: CallerResolutionStatus.AmbiguousOverload,
                            AmbiguousOverload: true,
                            IsGlobalEngineOrBcl: false,
                            NativeRva: null,
                            Candidates: [callerCand2A, callerCand2B],
                            Notes: "Unqualified short parameter names matched 2 overloads on 'EFT.OverloadHost'."),
                        new InspectedCallerResolution(
                            RawDescription: "sub_1060F40",
                            Relation: CallerRelationKind.InlinedCaller,
                            Status: CallerResolutionStatus.NativeSubroutine,
                            AmbiguousOverload: false,
                            IsGlobalEngineOrBcl: false,
                            NativeRva: "0x1060F40",
                            Candidates: [],
                            Notes: "Unmapped native C++ subroutine in GameAssembly.dll."),
                    ]),
            ]);

        var fieldAccessorMethod = new InspectedMethodInfo(
            Name: "get_Health",
            Signature: "System.Single get_Health()",
            MetadataToken: "0x06007002",
            ObfuscatedName: null,
            IsStatic: false,
            IsVirtual: false,
            IsAbstract: false,
            IsConstructor: false,
            GenericArity: 0,
            BackingKind: Core.Metadata.Il2CppBackingKind.FieldAccessor,
            HasNegativeOverloadPriority: false,
            CallerCount: null,
            InlinedInto: null,
            NativeBody: new InspectedNativeBodyInfo(
                Rva: null,
                SharedRvaCount: 0,
                Sharers: [],
                SharedBodyGuard: SharedBodyGuardStatus.NotApplicable,
                HasPdataUnwindEntry: null,
                IsPdataInlinedLeaf: false),
            IsInlined: false,
            IsSharedNativeBody: false,
            IsGenericSharedBody: false,
            Verdict: PatchabilityVerdict.UnpatchableFieldAccessor,
            PatchNotes: ["Generated IL2CPP field property accessor."],
            OneHopCallers: []);

        var unfilteredTypeReport = new InspectReport(
            Query: "EFT.AbstractGame",
            Found: true,
            TargetKind: InspectTargetKind.Type,
            Capabilities: new ScanCapabilities(true, false, true, true),
            Type: inspectedType,
            Methods: [memberReport.Methods[0], fieldAccessorMethod]);

        var filteredAndLimitedTypeReport = unfilteredTypeReport.Slice(includeFieldAccessors: false, limit: 1);
        var limitZeroTypeReport = unfilteredTypeReport.Slice(includeFieldAccessors: false, limit: 0);

        var notFoundReport = new InspectReport(
            Query: "UnknownNamespace.UnknownType",
            Found: false,
            TargetKind: InspectTargetKind.NotFound,
            Capabilities: new ScanCapabilities(true, false, false, false),
            Type: null,
            Methods: [],
            Notes: "Type or member 'UnknownNamespace.UnknownType' was not found in SPT 5.0 assemblies.");

        string RenderInspectJson(InspectReport r)
        {
            using var sw = new StringWriter();
            ReportFormatter.Format(r, ReportFormat.Json, sw);
            return sw.ToString();
        }

        // Legacy v1 payload omitting the optional additive summary properties must still validate
        var legacyV1Node = JsonNode.Parse(RenderInspectJson(memberReport))!.AsObject();
        var legacySummary = legacyV1Node["summary"]!.AsObject();
        legacySummary.Remove("returnedMethods");
        legacySummary.Remove("omittedFieldAccessors");
        legacySummary.Remove("omittedByLimit");

        var membersTypeReport = new InspectReport(
            Query: "EFT.AbstractGame",
            Found: true,
            TargetKind: InspectTargetKind.Type,
            Capabilities: new ScanCapabilities(true, false, true, true),
            Type: inspectedType,
            Methods: [memberReport.Methods[0]],
            Properties:
            [
                new InspectedPropertyInfo("InRaid", "System.Boolean", true, false, false, Core.Metadata.Il2CppBackingKind.NativeMethod),
                new InspectedPropertyInfo("Health", "System.Single", true, true, false, Core.Metadata.Il2CppBackingKind.FieldAccessor),
            ],
            Fields:
            [
                new InspectedFieldInfo("MaxPlayers", "System.Int32", true, true, false, true),
            ],
            NestedTypes:
            [
                new InspectedNestedTypeInfo("EFT.AbstractGame+GameState", "GameState", "Enum", true, null, 0),
                new InspectedNestedTypeInfo("EFT.AbstractGame+<>c", "<>c", "Class", false, "Class12", 2),
            ]);

        var filteredMembersReport = unfilteredTypeReport.Slice(includeFieldAccessors: false, filter: "InRaid", patchableOnly: false);

        var recursiveCallerReport = new InspectReport(
            Query: "EFT.AbstractGame.get_InRaid",
            Found: true,
            TargetKind: InspectTargetKind.Member,
            Capabilities: new ScanCapabilities(true, false, true, true),
            Type: inspectedType,
            Methods:
            [
                memberReport.Methods[0] with
                {
                    OneHopCallers =
                    [
                        new InspectedCallerResolution(
                            RawDescription: "EFT.LocalGame.Mid()",
                            Relation: CallerRelationKind.InlinedCaller,
                            Status: CallerResolutionStatus.Resolved,
                            AmbiguousOverload: false,
                            IsGlobalEngineOrBcl: false,
                            NativeRva: "0x1A2B20",
                            Candidates:
                            [
                                callerCand1 with
                                {
                                    MethodName = "Mid",
                                    IsInlined = true,
                                    Verdict = PatchabilityVerdict.InlinedByCallers,
                                    Callers =
                                    [
                                        new InspectedCallerResolution(
                                            RawDescription: "EFT.LocalGame.Stop(String, ExitStatus, Single)",
                                            Relation: CallerRelationKind.InlinedCaller,
                                            Status: CallerResolutionStatus.Resolved,
                                            AmbiguousOverload: false,
                                            IsGlobalEngineOrBcl: false,
                                            NativeRva: "0x1A2B30",
                                            Candidates: [callerCand1],
                                            Notes: string.Empty),
                                    ],
                                },
                            ],
                            Notes: string.Empty),
                    ],
                },
            ]);

        string[] validPayloads =
        [
            RenderInspectJson(memberReport),
            RenderInspectJson(unfilteredTypeReport),
            RenderInspectJson(filteredAndLimitedTypeReport),
            RenderInspectJson(limitZeroTypeReport),
            RenderInspectJson(membersTypeReport),
            RenderInspectJson(filteredMembersReport),
            RenderInspectJson(recursiveCallerReport),
            RenderInspectJson(notFoundReport),
            legacyV1Node.ToJsonString(),
        ];

        foreach (var validJson in validPayloads)
        {
            AssertValidAgainstDraft202012Schema(schemaDoc.RootElement, schemaPath, validJson);
        }

        var baseNode = JsonNode.Parse(validPayloads[0])!.AsObject();
        var membersNode = JsonNode.Parse(RenderInspectJson(membersTypeReport))!.AsObject();

        var wrongVersion = baseNode.DeepClone().AsObject();
        wrongVersion["schemaVersion"] = 2;

        var wrongCommand = baseNode.DeepClone().AsObject();
        wrongCommand["command"] = "scan";

        var extraRoot = baseNode.DeepClone().AsObject();
        extraRoot["unexpectedRootField"] = true;

        var extraTypeProp = baseNode.DeepClone().AsObject();
        extraTypeProp["type"]!.AsObject()["extraTypeProp"] = "bad";

        var badVerdict = baseNode.DeepClone().AsObject();
        badVerdict["methods"]![0]!.AsObject()["verdict"] = "TotallySafe";

        var badGuard = baseNode.DeepClone().AsObject();
        badGuard["methods"]![0]!["nativeBody"]!.AsObject()["sharedBodyGuard"] = "UnknownGuard";

        var missingAmbiguousFlag = baseNode.DeepClone().AsObject();
        missingAmbiguousFlag["methods"]![0]!["oneHopCallers"]![1]!.AsObject().Remove("ambiguousOverload");

        var negativeOmittedFields = baseNode.DeepClone().AsObject();
        negativeOmittedFields["summary"]!.AsObject()["omittedFieldAccessors"] = -1;

        var extraSummaryProp = baseNode.DeepClone().AsObject();
        extraSummaryProp["summary"]!.AsObject()["unexpectedSummaryProp"] = 1;

        var extraMemberPropField = membersNode.DeepClone().AsObject();
        extraMemberPropField["properties"]![0]!.AsObject()["unexpectedProp"] = true;

        var missingFieldIsPublic = membersNode.DeepClone().AsObject();
        missingFieldIsPublic["fields"]![0]!.AsObject().Remove("isPublic");

        var extraNestedTypeProp = membersNode.DeepClone().AsObject();
        extraNestedTypeProp["nestedTypes"]![0]!.AsObject()["unexpectedNestedProp"] = 1;

        var negativeOmittedFilter = baseNode.DeepClone().AsObject();
        negativeOmittedFilter["summary"]!.AsObject()["omittedByFilter"] = -1;

        var badRecursiveCaller = JsonNode.Parse(RenderInspectJson(recursiveCallerReport))!.AsObject();
        badRecursiveCaller["methods"]![0]!["oneHopCallers"]![0]!["candidates"]![0]!["callers"]![0]!.AsObject()["extraProp"] = true;

        foreach (var badJson in new[]
                 {
                     wrongVersion.ToJsonString(),
                     wrongCommand.ToJsonString(),
                     extraRoot.ToJsonString(),
                     extraTypeProp.ToJsonString(),
                     badVerdict.ToJsonString(),
                     badGuard.ToJsonString(),
                     missingAmbiguousFlag.ToJsonString(),
                     negativeOmittedFields.ToJsonString(),
                     extraSummaryProp.ToJsonString(),
                     extraMemberPropField.ToJsonString(),
                     missingFieldIsPublic.ToJsonString(),
                     extraNestedTypeProp.ToJsonString(),
                     negativeOmittedFilter.ToJsonString(),
                     badRecursiveCaller.ToJsonString(),
                 })
        {
            AssertInvalidAgainstDraft202012Schema(schemaDoc.RootElement, schemaPath, badJson);
        }
    }

    [Fact]
    public void FindSchema_Draft2020_12_ValidatesRenderedJson_AndRejectsMalformedPayloads()
    {
        var repoRoot = FindRepositoryRoot();
        var schemaPath = Path.Combine(repoRoot, "schemas", "find.v1.schema.json");
        Assert.True(File.Exists(schemaPath), $"Missing {schemaPath}.");

        using var schemaDoc = JsonDocument.Parse(File.ReadAllText(schemaPath));
        Assert.Equal("https://json-schema.org/draft/2020-12/schema", schemaDoc.RootElement.GetProperty("$schema").GetString());
        AssertAllObjectsDisallowAdditionalProperties(schemaDoc.RootElement);

        var typeSearchReport = new FindReport(
            Mode: FindMode.TypeSearch,
            Query: "HealthController",
            Found: true,
            Capabilities: new ScanCapabilities(true, false, false, false),
            TotalMatches: 2,
            ReturnedMatches: 1,
            OmittedByLimit: 1,
            Types:
            [
                new FoundTypeMatch("Assembly-CSharp", "EFT.HealthSystem.ActiveHealthController", "GClass3921", "Class", "FullName"),
            ]);

        var rvaExactReport = new FindReport(
            Mode: FindMode.RvaLookup,
            Query: "0x1000",
            Found: true,
            Capabilities: new ScanCapabilities(true, false, true, true),
            TotalMatches: 1,
            ReturnedMatches: 1,
            OmittedByLimit: 0,
            RvaLookup: new FindRvaLookupResult(
                QueriedRva: "0x1000",
                MatchKind: RvaMatchKind.PdataFunctionStart,
                ResolvedRva: "0x1000",
                OffsetFromStart: 0x20,
                PdataBegin: "0x1000",
                PdataEnd: "0x1080",
                HasPdataUnwindEntry: true,
                IsPdataLeaf: false,
                NativeSubroutine: null,
                SharedRvaCount: 1,
                Methods:
                [
                    new FoundRvaMethodMatch("Assembly-CSharp", "EFT.Player", "Shoot", "System.Void Shoot()", "0x06000010", "0x1000", false),
                ]));

        var rvaNativeSubReport = new FindReport(
            Mode: FindMode.RvaLookup,
            Query: "0x2034",
            Found: true,
            Capabilities: new ScanCapabilities(true, false, true, true),
            TotalMatches: 0,
            ReturnedMatches: 0,
            OmittedByLimit: 0,
            RvaLookup: new FindRvaLookupResult(
                QueriedRva: "0x2034",
                MatchKind: RvaMatchKind.NativeSubroutine,
                ResolvedRva: "0x2000",
                OffsetFromStart: 0x34,
                PdataBegin: "0x2000",
                PdataEnd: "0x2090",
                HasPdataUnwindEntry: true,
                IsPdataLeaf: false,
                NativeSubroutine: "sub_2000",
                SharedRvaCount: 0,
                Methods: []),
            Notes: "Native C++ subroutine sub_2000+0x34.");

        string RenderFindJson(FindReport r)
        {
            using var sw = new StringWriter();
            FindReportRenderer.RenderJson(r, sw);
            return sw.ToString();
        }

        string[] validPayloads =
        [
            RenderFindJson(typeSearchReport),
            RenderFindJson(rvaExactReport),
            RenderFindJson(rvaNativeSubReport),
        ];

        foreach (var validJson in validPayloads)
        {
            AssertValidAgainstDraft202012Schema(schemaDoc.RootElement, schemaPath, validJson);
        }

        var baseTypeNode = JsonNode.Parse(validPayloads[0])!.AsObject();
        var baseRvaNode = JsonNode.Parse(validPayloads[1])!.AsObject();

        var wrongCommand = baseTypeNode.DeepClone().AsObject();
        wrongCommand["command"] = "inspect";

        var badMode = baseTypeNode.DeepClone().AsObject();
        badMode["mode"] = "UnknownMode";

        var extraTypeField = baseTypeNode.DeepClone().AsObject();
        extraTypeField["types"]![0]!.AsObject()["extra"] = 1;

        var badMatchKind = baseRvaNode.DeepClone().AsObject();
        badMatchKind["rvaLookup"]!.AsObject()["matchKind"] = "BogusKind";

        var negativeOffset = baseRvaNode.DeepClone().AsObject();
        negativeOffset["rvaLookup"]!.AsObject()["offsetFromStart"] = -1;

        foreach (var badJson in new[]
                 {
                     wrongCommand.ToJsonString(),
                     badMode.ToJsonString(),
                     extraTypeField.ToJsonString(),
                     badMatchKind.ToJsonString(),
                     negativeOffset.ToJsonString(),
                 })
        {
            AssertInvalidAgainstDraft202012Schema(schemaDoc.RootElement, schemaPath, badJson);
        }
    }

    [Fact]
    public void DocsAndSkill_CliExamples_ParseCleanly_AndMatchRuleCatalogAndSchemas()
    {
        var repoRoot = FindRepositoryRoot();
        var skillPath = Path.Combine(repoRoot, "skills", "spt-il2cpp-porting", "SKILL.md");
        var readmePath = Path.Combine(repoRoot, "README.md");
        var rulesPath = Path.Combine(repoRoot, "docs", "RULES.md");
        var doctorSchemaPath = Path.Combine(repoRoot, "schemas", "doctor-report.v1.schema.json");

        var skillText = File.ReadAllText(skillPath);
        var readmeText = File.ReadAllText(readmePath);
        var rulesText = File.ReadAllText(rulesPath);

        // 1. SKILL.md rule count and warning-level ConfirmedTrap list match RuleCatalog 100%
        Assert.Contains($"all {RuleCatalog.All.Count} rules", skillText, StringComparison.Ordinal);

        var expectedWarnTraps = RuleCatalog.All
            .Where(static r => r.DefaultCertainty == DiagnosticCertainty.ConfirmedTrap && r.DefaultSeverity == DoctorSeverity.Warning)
            .Select(static r => r.Id)
            .OrderBy(static x => x, StringComparer.Ordinal)
            .ToArray();
        var warnListMatch = Regex.Match(skillText, @"including warning-level traps \(([^)]+)\)");
        Assert.True(warnListMatch.Success, "Missing warning-level ConfirmedTrap list in SKILL.md.");
        var documentedWarnTraps = Regex.Matches(warnListMatch.Groups[1].Value, @"`([A-Z0-9_]+)`")
            .Select(static m => m.Groups[1].Value)
            .OrderBy(static x => x, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(expectedWarnTraps, documentedWarnTraps);

        // 2. SKILL.md must not pass redundant/hazardous --spt4-dir $env:SPT4_DIR (breaks in PowerShell when unset)
        Assert.DoesNotContain("--spt4-dir $env:SPT4_DIR", skillText, StringComparison.Ordinal);

        // 3. SKILL.md JSON summary fields exist in schemas/doctor-report.v1.schema.json
        using var doctorSchemaDoc = JsonDocument.Parse(File.ReadAllText(doctorSchemaPath));
        var summaryProps = doctorSchemaDoc.RootElement
            .GetProperty("$defs")
            .GetProperty("reportSummary")
            .GetProperty("properties")
            .EnumerateObject()
            .Select(static p => p.Name)
            .ToHashSet(StringComparer.Ordinal);
        Assert.Contains("confirmedTrapCount", summaryProps);
        Assert.Contains("apiDiffHandoffCount", summaryProps);
        Assert.Contains("summary.confirmedTrapCount", skillText, StringComparison.Ordinal);
        Assert.Contains("apiDiffHandoffCount", skillText, StringComparison.Ordinal);

        // 4. Every concrete 'spt-il2cpp-doctor ...' invocation in SKILL.md, README.md, docs/RULES.md, and CLI --help parses cleanly
        var syntheticEnv = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["SPT_DIR"] = @"D:\SPT5.0",
            ["SPT4_DIR"] = @"D:\SPT",
        };
        Func<string, string?> readEnv = key => syntheticEnv.GetValueOrDefault(key);

        var helpTexts = new List<(string Label, string Content)>
        {
            ("SKILL.md", skillText),
            ("README.md", readmeText),
            ("docs/RULES.md", rulesText),
        };
        foreach (var topic in CliOptionsParser.KnownCommands.Prepend(null))
        {
            using var sw = new StringWriter();
            using var err = new StringWriter();
            var args = topic is null ? new[] { "--help" } : new[] { topic, "--help" };
            Assert.Equal(0, CliRunner.Run(args, sw, err, getEnvironmentVariable: static _ => null));
            helpTexts.Add((topic is null ? "--help" : $"{topic} --help", sw.ToString()));
        }

        var checkedInvocations = 0;
        foreach (var (label, content) in helpTexts)
        {
            var inCodeFence = false;
            foreach (var rawLine in content.Split('\n'))
            {
                var line = rawLine.TrimEnd('\r').Trim();
                if (line.StartsWith("```", StringComparison.Ordinal))
                {
                    inCodeFence = !inCodeFence;
                    continue;
                }

                var cmdMatches = inCodeFence
                    ? Regex.Matches(line, @"(?:\.\\)?spt-il2cpp-doctor(?:\.exe)?\s+(.+)$")
                    : Regex.Matches(line, @"(?:\.\\)?spt-il2cpp-doctor(?:\.exe)?\s+([^`|#'""]+)");
                foreach (Match match in cmdMatches)
                {
                    var tokens = TokenizeCliExampleArguments(match.Groups[1].Value, inCodeFence);
                    if (tokens.Length == 0)
                    {
                        continue;
                    }

                    if (tokens.Any(static t =>
                            t.Contains('<', StringComparison.Ordinal) ||
                            t.Contains('[', StringComparison.Ordinal) ||
                            t.Contains("...", StringComparison.Ordinal)))
                    {
                        continue;
                    }

                    // Keep only invocations starting with a known command or help/version flag
                    if (!CliOptionsParser.IsKnownCommand(tokens[0]) &&
                        tokens[0] is not ("-h" or "--help" or "help" or "-v" or "--version" or "version"))
                    {
                        continue;
                    }

                    // Skip bare 1-word prose mentions of commands that require a positional target (e.g. "run `spt-il2cpp-doctor map-symbols`")
                    if (tokens.Length == 1 && tokens[0] is "map-symbols" or "inspect" or "find" or "check-patches" or "diff-api")
                    {
                        continue;
                    }

                    var parsed = CliOptionsParser.Parse(tokens, readEnv);
                    Assert.NotNull(parsed);
                    checkedInvocations++;
                }
            }
        }

        Assert.True(checkedInvocations >= 25, $"Expected >= 25 parsed CLI invocations across docs/skill/help, got {checkedInvocations}.");
    }

    private static string[] TokenizeCliExampleArguments(string rawTail, bool inCodeFence)
    {
        var trimmed = rawTail.Trim();
        if (!inCodeFence)
        {
            trimmed = Regex.Replace(trimmed, @"[).,;]+$", string.Empty).Trim();
            return trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        }

        var tokens = new List<string>();
        var current = new StringBuilder();
        char? activeQuote = null;

        for (var i = 0; i < trimmed.Length; i++)
        {
            var ch = trimmed[i];
            if (activeQuote.HasValue)
            {
                if (ch == activeQuote.Value)
                {
                    activeQuote = null;
                }
                else
                {
                    current.Append(ch);
                }

                continue;
            }

            if (ch is '\'' or '"')
            {
                activeQuote = ch;
                continue;
            }

            if (ch is '#' or '|')
            {
                break;
            }

            if (char.IsWhiteSpace(ch))
            {
                if (current.Length > 0)
                {
                    tokens.Add(current.ToString());
                    current.Clear();
                }

                continue;
            }

            current.Append(ch);
        }

        if (current.Length > 0)
        {
            tokens.Add(current.ToString());
        }

        return tokens.ToArray();
    }

    [Fact]
    public void RulesQuickIndex_CoexistenceUpstreamSeverities_AndReadmeCategories_MatchSources()
    {
        var repoRoot = FindRepositoryRoot();
        var rulesPath = Path.Combine(repoRoot, "docs", "RULES.md");
        var readmePath = Path.Combine(repoRoot, "README.md");
        var baselinePath = Path.Combine(repoRoot, "tools", "upstream-baseline.json");
        var codeFixesDir = Path.Combine(repoRoot, "src", "SptIl2CppDoctor.CodeFixes");

        var rulesLines = File.ReadAllLines(rulesPath);
        var readmeText = File.ReadAllText(readmePath);
        var catalogById = RuleCatalog.All.ToDictionary(static r => r.Id, StringComparer.Ordinal);

        // 1. Every Quick Index row in docs/RULES.md matches RuleCatalog Category, Severity, and Certainty
        var quickIndexIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var line in rulesLines)
        {
            var m = Regex.Match(
                line,
                @"^\|\s*\[`([^`]+)`\]\(#([^)]+)\)\s*\|\s*`([^`]+)`\s*\|\s*`([^`]+)`\s*\|\s*`([^`]+)`\s*\|");
            if (!m.Success)
            {
                continue;
            }

            var id = m.Groups[1].Value;
            var slug = m.Groups[2].Value;
            var category = m.Groups[3].Value;
            var severity = m.Groups[4].Value;
            var certainty = m.Groups[5].Value;

            Assert.True(catalogById.TryGetValue(id, out var expected), $"Unknown rule '{id}' in docs/RULES.md Quick Index.");
            Assert.True(quickIndexIds.Add(id), $"Duplicate rule '{id}' in docs/RULES.md Quick Index.");
            Assert.Equal(id.ToLowerInvariant(), slug);
            Assert.Equal(expected.Category, category);
            Assert.Equal(expected.DefaultSeverity.ToString(), severity);
            Assert.Equal(expected.DefaultCertainty.ToString(), certainty);
        }

        Assert.Equal(RuleCatalog.All.Count, quickIndexIds.Count);

        // 2. Every coexistence matrix row matches tools/upstream-baseline.json severity and (CodeFix) marker
        using var baselineDoc = JsonDocument.Parse(File.ReadAllText(baselinePath));
        var upstreamRules = baselineDoc.RootElement
            .GetProperty("analyzersSurface")
            .GetProperty("rules")
            .EnumerateObject()
            .ToDictionary(static p => p.Name, static p => p.Value.GetString()!, StringComparer.Ordinal);

        var coexRows = 0;
        foreach (var line in rulesLines)
        {
            var m = Regex.Match(
                line,
                @"^\|\s*`(SPTIL\d{3})`\s*\|\s*`([^`]+)`\s*\|\s*([^|]+)\|\s*([^|]+)\|\s*([^|]+)\|");
            if (!m.Success)
            {
                continue;
            }

            coexRows++;
            var ruleId = m.Groups[1].Value;
            var docDoctorSev = m.Groups[2].Value;
            var upstreamIdsRaw = m.Groups[4].Value.Trim();
            var upstreamSevsRaw = m.Groups[5].Value.Trim();

            Assert.Equal(catalogById[ruleId].DefaultSeverity.ToString(), docDoctorSev);

            var upstreamIds = Regex.Matches(upstreamIdsRaw, @"SPT\d{4}")
                .Select(static x => x.Value)
                .ToArray();
            var upstreamSevCells = upstreamSevsRaw.Split(',', StringSplitOptions.TrimEntries);
            Assert.Equal(upstreamIds.Length, upstreamSevCells.Length);

            for (var i = 0; i < upstreamIds.Length; i++)
            {
                var upId = upstreamIds[i];
                var cell = upstreamSevCells[i];
                Assert.True(upstreamRules.TryGetValue(upId, out var baselineSev), $"Missing upstream rule '{upId}' in upstream-baseline.json.");
                var expectedHasCodeFix = baselineSev.EndsWith('*');
                var expectedBaseSev = baselineSev.TrimEnd('*');
                var docHasCodeFix = cell.Contains("(CodeFix)", StringComparison.Ordinal);
                var docBaseMatch = Regex.Match(cell, @"`(\w+)`");
                Assert.True(docBaseMatch.Success, $"Could not parse upstream severity cell '{cell}' for {ruleId} -> {upId}.");
                Assert.Equal(expectedBaseSev, docBaseMatch.Groups[1].Value);
                Assert.True(
                    expectedHasCodeFix == docHasCodeFix,
                    $"Coexistence table CodeFix mismatch for {ruleId} -> {upId}: docs='{cell}', baseline='{baselineSev}'.");
            }
        }

        Assert.Equal(20, coexRows);

        // 3. README.md Rule Categories table lists every distinct RuleCatalog category and exact rule/CodeFix/suppressor counts
        var actualCodeFixCount = Directory.EnumerateFiles(codeFixesDir, "*CodeFixProvider.cs", SearchOption.TopDirectoryOnly).Count();
        Assert.Equal(10, actualCodeFixCount);
        Assert.Contains(
            $"## Rule Categories ({RuleCatalog.All.Count} Rules · {actualCodeFixCount} IDE CodeFixes · 2 Suppressors)",
            readmeText,
            StringComparison.Ordinal);

        var catStart = readmeText.IndexOf("## Rule Categories", StringComparison.Ordinal);
        Assert.True(catStart >= 0);
        var catEnd = readmeText.IndexOf("\n## ", catStart + 18, StringComparison.Ordinal);
        var catSection = catEnd >= 0 ? readmeText[catStart..catEnd] : readmeText[catStart..];

        foreach (var category in RuleCatalog.All.Select(static r => r.Category).Distinct(StringComparer.Ordinal))
        {
            Assert.Contains($"`{category}`", catSection, StringComparison.Ordinal);
        }

        // 4. README.md links schemas/explain.v1.schema.json and accurately describes offline baseline drift DLL scope
        Assert.Contains("schemas/explain.v1.schema.json", readmeText, StringComparison.Ordinal);
        var baselineLine = readmeText.Split('\n')
            .Select(static l => l.TrimEnd('\r'))
            .Single(static l => l.StartsWith("**Verified against SPT 5.0 baseline:**", StringComparison.Ordinal));
        Assert.Contains("Il2CppInterop.Runtime", baselineLine, StringComparison.Ordinal);
        Assert.Contains("BepInEx.Unity.IL2CPP", baselineLine, StringComparison.Ordinal);
        Assert.DoesNotContain("(scan and inspect warn offline if your local SPT 5.0 DLLs drift)", baselineLine, StringComparison.Ordinal);

        // 5. Package metadata and GitHub issue template config stay synced with RuleCatalog.All.Count
        var cliCsprojText = File.ReadAllText(Path.Combine(repoRoot, "src", "SptIl2CppDoctor.Cli", "SptIl2CppDoctor.Cli.csproj"));
        Assert.Contains($"{RuleCatalog.All.Count}-rule", cliCsprojText, StringComparison.Ordinal);
        var issueConfigText = File.ReadAllText(Path.Combine(repoRoot, ".github", "ISSUE_TEMPLATE", "config.yml"));
        Assert.Contains($"all {RuleCatalog.All.Count} rule", issueConfigText, StringComparison.Ordinal);
    }

    [Fact]
    public void AllSchemaEnums_AndExplainJsonSchema_MatchCodeModels()
    {
        var repoRoot = FindRepositoryRoot();
        var doctorSchemaPath = Path.Combine(repoRoot, "schemas", "doctor-report.v1.schema.json");
        var inspectSchemaPath = Path.Combine(repoRoot, "schemas", "inspect.v1.schema.json");
        var symbolSchemaPath = Path.Combine(repoRoot, "schemas", "symbol-mapping.v1.schema.json");
        var explainSchemaPath = Path.Combine(repoRoot, "schemas", "explain.v1.schema.json");
        var findSchemaPath = Path.Combine(repoRoot, "schemas", "find.v1.schema.json");

        using var doctorSchema = JsonDocument.Parse(File.ReadAllText(doctorSchemaPath));
        using var inspectSchema = JsonDocument.Parse(File.ReadAllText(inspectSchemaPath));
        using var symbolSchema = JsonDocument.Parse(File.ReadAllText(symbolSchemaPath));
        using var findSchema = JsonDocument.Parse(File.ReadAllText(findSchemaPath));

        // 1. Reflect all serialized enums against Draft 2020-12 schema enum arrays
        AssertSchemaEnumMatches<DoctorSeverity>(doctorSchema.RootElement.GetProperty("$defs").GetProperty("doctorDiagnostic").GetProperty("properties").GetProperty("severity"));
        AssertSchemaEnumMatches<DiagnosticCertainty>(doctorSchema.RootElement.GetProperty("$defs").GetProperty("doctorDiagnostic").GetProperty("properties").GetProperty("certainty"));
        AssertSchemaEnumMatches<InspectTargetKind>(inspectSchema.RootElement.GetProperty("properties").GetProperty("targetKind"));
        AssertSchemaEnumMatches<AssemblyOriginTier>(inspectSchema.RootElement.GetProperty("$defs").GetProperty("inspectedType").GetProperty("properties").GetProperty("originTier"));
        AssertSchemaEnumMatches<CallerRelationKind>(inspectSchema.RootElement.GetProperty("$defs").GetProperty("inspectedCallerResolution").GetProperty("properties").GetProperty("relation"));
        AssertSchemaEnumMatches<CallerResolutionStatus>(inspectSchema.RootElement.GetProperty("$defs").GetProperty("inspectedCallerResolution").GetProperty("properties").GetProperty("status"));
        AssertSchemaEnumMatches<Il2CppBackingKind>(inspectSchema.RootElement.GetProperty("$defs").GetProperty("il2CppBackingKind"));
        AssertSchemaEnumMatches<SharedBodyGuardStatus>(inspectSchema.RootElement.GetProperty("$defs").GetProperty("sharedBodyGuardStatus"));
        AssertSchemaEnumMatches<PatchabilityVerdict>(inspectSchema.RootElement.GetProperty("$defs").GetProperty("patchabilityVerdict"));
        AssertSchemaEnumMatches<SymbolConfidenceBand>(symbolSchema.RootElement.GetProperty("$defs").GetProperty("symbolMappingEntry").GetProperty("properties").GetProperty("confidence"));
        AssertSchemaEnumMatches<FindMode>(findSchema.RootElement.GetProperty("properties").GetProperty("mode"));
        AssertSchemaEnumMatches<RvaMatchKind>(findSchema.RootElement.GetProperty("$defs").GetProperty("findRvaLookupResult").GetProperty("properties").GetProperty("matchKind"));

        // 2. Validate schemas/explain.v1.schema.json against live explain --format json payloads (all rules + single rule + negative mutations)
        Assert.True(File.Exists(explainSchemaPath), $"Missing {explainSchemaPath}.");
        using var explainSchema = JsonDocument.Parse(File.ReadAllText(explainSchemaPath));
        Assert.Equal("https://json-schema.org/draft/2020-12/schema", explainSchema.RootElement.GetProperty("$schema").GetString());
        AssertAllObjectsDisallowAdditionalProperties(explainSchema.RootElement);
        AssertSchemaEnumMatches<DoctorSeverity>(explainSchema.RootElement.GetProperty("$defs").GetProperty("ruleEntry").GetProperty("properties").GetProperty("severity"));
        AssertSchemaEnumMatches<DiagnosticCertainty>(explainSchema.RootElement.GetProperty("$defs").GetProperty("ruleEntry").GetProperty("properties").GetProperty("certainty"));

        using var outAll = new StringWriter();
        using var errAll = new StringWriter();
        Assert.Equal(0, CliRunner.Run(["explain", "--format", "json"], outAll, errAll, getEnvironmentVariable: static _ => null));
        Assert.Empty(errAll.ToString());

        using var outSingle = new StringWriter();
        using var errSingle = new StringWriter();
        Assert.Equal(0, CliRunner.Run(["explain", "SPTIL018", "--format", "json"], outSingle, errSingle, getEnvironmentVariable: static _ => null));
        Assert.Empty(errSingle.ToString());

        AssertValidAgainstDraft202012Schema(explainSchema.RootElement, explainSchemaPath, outAll.ToString());
        AssertValidAgainstDraft202012Schema(explainSchema.RootElement, explainSchemaPath, outSingle.ToString());

        var baseNode = JsonNode.Parse(outSingle.ToString())!.AsObject();
        var wrongCommand = baseNode.DeepClone().AsObject();
        wrongCommand["command"] = "scan";
        var extraProp = baseNode.DeepClone().AsObject();
        extraProp["rules"]![0]!.AsObject()["unexpected"] = true;
        var badSeverity = baseNode.DeepClone().AsObject();
        badSeverity["rules"]![0]!.AsObject()["severity"] = "Critical";
        var missingRules = baseNode.DeepClone().AsObject();
        missingRules.Remove("rules");
        var emptyRules = baseNode.DeepClone().AsObject();
        emptyRules["rules"] = new JsonArray();

        foreach (var badJson in new[]
                 {
                     wrongCommand.ToJsonString(),
                     extraProp.ToJsonString(),
                     badSeverity.ToJsonString(),
                     missingRules.ToJsonString(),
                     emptyRules.ToJsonString(),
                 })
        {
            AssertInvalidAgainstDraft202012Schema(explainSchema.RootElement, explainSchemaPath, badJson);
        }
    }

    private static void AssertSchemaEnumMatches<TEnum>(JsonElement schemaProperty)
        where TEnum : struct, Enum
    {
        var expected = Enum.GetNames<TEnum>().OrderBy(static x => x, StringComparer.Ordinal).ToArray();
        var actual = schemaProperty.GetProperty("enum")
            .EnumerateArray()
            .Select(static e => e.GetString()!)
            .OrderBy(static x => x, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(expected, actual);
    }

    private static string RenderDoctorJson(DoctorReport report)
    {
        using var sw = new StringWriter();
        ReportFormatter.Format(report, ReportFormat.Json, sw);
        return sw.ToString();
    }

    private static DoctorSeverity MapRoslynSeverity(RoslynSeverity severity) =>
        severity switch
        {
            RoslynSeverity.Error => DoctorSeverity.Error,
            RoslynSeverity.Warning => DoctorSeverity.Warning,
            _ => DoctorSeverity.Info,
        };

    private static string ComputeGitHubHeadingSlug(string rawHeading)
    {
        var sb = new StringBuilder(rawHeading.Length);
        foreach (var ch in rawHeading.ToLowerInvariant())
        {
            if ((ch >= 'a' && ch <= 'z') || (ch >= '0' && ch <= '9') || ch is '-' or '_')
            {
                sb.Append(ch);
            }
            else if (ch == ' ')
            {
                sb.Append('-');
            }
        }

        return sb.ToString();
    }

    internal static string FindRepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "spt-il2cpp-doctor.sln")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate spt-il2cpp-doctor.sln above test base directory.");
    }

    private static void AssertAllObjectsDisallowAdditionalProperties(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            if (element.TryGetProperty("type", out var typeProp) &&
                typeProp.ValueKind == JsonValueKind.String &&
                typeProp.GetString() == "object")
            {
                Assert.True(
                    element.TryGetProperty("additionalProperties", out var addProps) &&
                    addProps.ValueKind == JsonValueKind.False,
                    "Every JSON Schema object definition must set 'additionalProperties: false'.");
            }

            foreach (var prop in element.EnumerateObject())
            {
                AssertAllObjectsDisallowAdditionalProperties(prop.Value);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
            {
                AssertAllObjectsDisallowAdditionalProperties(item);
            }
        }
    }

    internal static void AssertValidAgainstDraft202012Schema(JsonElement rootSchema, string schemaFilePath, string jsonPayload)
    {
        using var doc = JsonDocument.Parse(jsonPayload);
        var errors = new List<string>();
        ValidateElementAgainstSchema(doc.RootElement, rootSchema, rootSchema, "$", errors);
        Assert.True(errors.Count == 0, $"In-process Draft 2020-12 validation failed:\n{string.Join('\n', errors)}");

        if (TryRunPwshTestJson(schemaFilePath, jsonPayload, out var pwshValid, out var pwshStderr))
        {
            Assert.True(pwshValid, $"pwsh Test-Json rejected valid payload: {pwshStderr}");
        }
    }

    private static void AssertInvalidAgainstDraft202012Schema(JsonElement rootSchema, string schemaFilePath, string jsonPayload)
    {
        using var doc = JsonDocument.Parse(jsonPayload);
        var errors = new List<string>();
        ValidateElementAgainstSchema(doc.RootElement, rootSchema, rootSchema, "$", errors);
        Assert.NotEmpty(errors);

        if (TryRunPwshTestJson(schemaFilePath, jsonPayload, out var pwshValid, out _))
        {
            Assert.False(pwshValid, $"pwsh Test-Json unexpectedly accepted invalid payload: {jsonPayload}");
        }
    }

    private static void ValidateElementAgainstSchema(
        JsonElement instance,
        JsonElement schema,
        JsonElement rootSchema,
        string path,
        List<string> errors)
    {
        if (schema.TryGetProperty("$ref", out var refProp))
        {
            var refTarget = ResolveLocalSchemaRef(rootSchema, refProp.GetString()!);
            ValidateElementAgainstSchema(instance, refTarget, rootSchema, path, errors);
            return;
        }

        if (schema.TryGetProperty("anyOf", out var anyOfProp))
        {
            var matchedAny = false;
            foreach (var branch in anyOfProp.EnumerateArray())
            {
                var branchErrors = new List<string>();
                ValidateElementAgainstSchema(instance, branch, rootSchema, path, branchErrors);
                if (branchErrors.Count == 0)
                {
                    matchedAny = true;
                    break;
                }
            }

            if (!matchedAny)
            {
                errors.Add($"{path}: did not match any branch in 'anyOf'.");
            }

            return;
        }

        if (schema.TryGetProperty("type", out var typeSpec))
        {
            if (!MatchesJsonSchemaType(instance, typeSpec))
            {
                errors.Add($"{path}: value kind '{instance.ValueKind}' did not match expected type '{typeSpec}'.");
                return;
            }
        }

        if (schema.TryGetProperty("const", out var constProp))
        {
            if (!JsonElementEquals(instance, constProp))
            {
                errors.Add($"{path}: value '{instance}' did not equal const '{constProp}'.");
            }
        }

        if (schema.TryGetProperty("enum", out var enumProp))
        {
            var matchedEnum = enumProp.EnumerateArray().Any(item => JsonElementEquals(instance, item));
            if (!matchedEnum)
            {
                errors.Add($"{path}: value '{instance}' not in enum.");
            }
        }

        if (instance.ValueKind == JsonValueKind.String &&
            schema.TryGetProperty("minLength", out var minLenProp) &&
            (instance.GetString()?.Length ?? 0) < minLenProp.GetInt32())
        {
            errors.Add($"{path}: string shorter than minLength {minLenProp.GetInt32()}.");
        }

        if (instance.ValueKind == JsonValueKind.Number)
        {
            var numVal = instance.GetDouble();
            if (schema.TryGetProperty("minimum", out var minProp) && numVal < minProp.GetDouble())
            {
                errors.Add($"{path}: number {numVal} < minimum {minProp.GetDouble()}.");
            }

            if (schema.TryGetProperty("maximum", out var maxProp) && numVal > maxProp.GetDouble())
            {
                errors.Add($"{path}: number {numVal} > maximum {maxProp.GetDouble()}.");
            }
        }

        if (instance.ValueKind == JsonValueKind.Array)
        {
            if (schema.TryGetProperty("minItems", out var minItemsProp) &&
                instance.GetArrayLength() < minItemsProp.GetInt32())
            {
                errors.Add($"{path}: array length {instance.GetArrayLength()} < minItems {minItemsProp.GetInt32()}.");
            }

            if (schema.TryGetProperty("items", out var itemsSchema))
            {
                var idx = 0;
                foreach (var elem in instance.EnumerateArray())
                {
                    ValidateElementAgainstSchema(elem, itemsSchema, rootSchema, $"{path}[{idx}]", errors);
                    idx++;
                }
            }
        }

        if (instance.ValueKind == JsonValueKind.Object)
        {
            if (schema.TryGetProperty("required", out var reqArray))
            {
                foreach (var reqItem in reqArray.EnumerateArray())
                {
                    var reqName = reqItem.GetString()!;
                    if (!instance.TryGetProperty(reqName, out _))
                    {
                        errors.Add($"{path}: missing required property '{reqName}'.");
                    }
                }
            }

            var hasProps = schema.TryGetProperty("properties", out var propsObj);
            var disallowAdditional = schema.TryGetProperty("additionalProperties", out var addProp) &&
                                     addProp.ValueKind == JsonValueKind.False;

            foreach (var prop in instance.EnumerateObject())
            {
                if (hasProps && propsObj.TryGetProperty(prop.Name, out var propSchema))
                {
                    ValidateElementAgainstSchema(prop.Value, propSchema, rootSchema, $"{path}.{prop.Name}", errors);
                }
                else if (disallowAdditional)
                {
                    errors.Add($"{path}: unexpected additional property '{prop.Name}'.");
                }
            }
        }
    }

    private static JsonElement ResolveLocalSchemaRef(JsonElement rootSchema, string reference)
    {
        Assert.StartsWith("#/", reference, StringComparison.Ordinal);
        var current = rootSchema;
        foreach (var part in reference[2..].Split('/'))
        {
            current = current.GetProperty(part);
        }

        return current;
    }

    private static bool MatchesJsonSchemaType(JsonElement instance, JsonElement typeSpec)
    {
        if (typeSpec.ValueKind == JsonValueKind.String)
        {
            return MatchesSingleType(instance, typeSpec.GetString()!);
        }

        if (typeSpec.ValueKind == JsonValueKind.Array)
        {
            return typeSpec.EnumerateArray().Any(t => MatchesSingleType(instance, t.GetString()!));
        }

        return false;
    }

    private static bool MatchesSingleType(JsonElement instance, string schemaType) =>
        schemaType switch
        {
            "object" => instance.ValueKind == JsonValueKind.Object,
            "array" => instance.ValueKind == JsonValueKind.Array,
            "string" => instance.ValueKind == JsonValueKind.String,
            "boolean" => instance.ValueKind is JsonValueKind.True or JsonValueKind.False,
            "null" => instance.ValueKind == JsonValueKind.Null,
            "number" => instance.ValueKind == JsonValueKind.Number,
            "integer" => instance.ValueKind == JsonValueKind.Number && instance.TryGetInt64(out _),
            _ => false,
        };

    private static bool JsonElementEquals(JsonElement a, JsonElement b)
    {
        if (a.ValueKind != b.ValueKind)
        {
            return false;
        }

        return a.ValueKind switch
        {
            JsonValueKind.String => string.Equals(a.GetString(), b.GetString(), StringComparison.Ordinal),
            JsonValueKind.Number => a.GetDouble() == b.GetDouble(),
            JsonValueKind.True or JsonValueKind.False or JsonValueKind.Null => true,
            _ => string.Equals(a.GetRawText(), b.GetRawText(), StringComparison.Ordinal),
        };
    }

    private static readonly Lazy<string?> PwshExecutablePath = new(LocatePwshOnPath);

    private static string? LocatePwshOnPath()
    {
        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        var candidateNames = OperatingSystem.IsWindows() ? new[] { "pwsh.exe" } : new[] { "pwsh" };
        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var name in candidateNames)
            {
                var full = Path.Combine(dir, name);
                if (File.Exists(full))
                {
                    return full;
                }
            }
        }

        return null;
    }

    private static bool TryRunPwshTestJson(
        string schemaFilePath,
        string jsonPayload,
        out bool isValid,
        out string stderr)
    {
        isValid = false;
        stderr = string.Empty;

        if (PwshExecutablePath.Value is not { } pwsh)
        {
            return false;
        }

        var tempJsonPath = Path.Combine(Path.GetTempPath(), $"spt_schema_check_{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(tempJsonPath, jsonPayload, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            var psi = new ProcessStartInfo(pwsh)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            psi.Environment["SPT_TEST_JSON_PATH"] = tempJsonPath;
            psi.Environment["SPT_TEST_SCHEMA_PATH"] = schemaFilePath;
            psi.ArgumentList.Add("-NoProfile");
            psi.ArgumentList.Add("-NonInteractive");
            psi.ArgumentList.Add("-Command");
            psi.ArgumentList.Add(
                "if (Test-Json -Path $env:SPT_TEST_JSON_PATH -SchemaFile $env:SPT_TEST_SCHEMA_PATH -ErrorAction SilentlyContinue) { exit 0 } else { exit 1 }");

            using var proc = Process.Start(psi);
            if (proc is null)
            {
                return false;
            }

            _ = proc.StandardOutput.ReadToEnd();
            stderr = proc.StandardError.ReadToEnd();
            proc.WaitForExit();
            isValid = proc.ExitCode == 0;
            return true;
        }
        finally
        {
            if (File.Exists(tempJsonPath))
            {
                File.Delete(tempJsonPath);
            }
        }
    }
}
