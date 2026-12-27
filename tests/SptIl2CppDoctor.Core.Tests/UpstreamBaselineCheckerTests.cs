using System.Text.Json;
using SptIl2CppDoctor.Core.Analysis;
using SptIl2CppDoctor.Core.Formatting;
using SptIl2CppDoctor.Core.Metadata;
using SptIl2CppDoctor.Core.Models;
using SptIl2CppDoctor.Core.Tests.TestHelpers;
using Xunit;

namespace SptIl2CppDoctor.Core.Tests;

public sealed class UpstreamBaselineCheckerTests
{
    private static readonly IReadOnlyList<PinnedBaselineComponent> TestBaseline =
    [
        new("Il2CppInterop.Runtime", "BepInEx/core/Il2CppInterop.Runtime.dll", "1.6.23"),
        new("BepInEx.Unity.IL2CPP", "BepInEx/core/BepInEx.Unity.IL2CPP.dll", "6.0.0-be.83"),
    ];

    [Fact]
    public void EmbeddedBaseline_LoadsPinnedBepInExCorePackages_AndMatchesRepoBaselineJson()
    {
        var embedded = UpstreamBaselineChecker.PinnedComponents;
        Assert.Equal(2, embedded.Count);
        Assert.Contains(embedded, static c => c.PackageId == "Il2CppInterop.Runtime");
        Assert.Contains(embedded, static c => c.PackageId == "BepInEx.Unity.IL2CPP");

        var repoRoot = LocateRepositoryRoot();
        var baselinePath = Path.Combine(repoRoot, "tools", "upstream-baseline.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(baselinePath));
        var packages = doc.RootElement.GetProperty("nuget").GetProperty("packages");

        var expectedById = new Dictionary<string, (string Version, string RelPath)>(StringComparer.Ordinal);
        foreach (var pkg in packages.EnumerateArray())
        {
            var id = pkg.GetProperty("id").GetString()!;
            if (id is "Il2CppInterop.Runtime" or "BepInEx.Unity.IL2CPP")
            {
                expectedById[id] = (
                    pkg.GetProperty("latestVersion").GetString()!,
                    pkg.GetProperty("localRelativePath").GetString()!);
            }
        }

        Assert.Equal(2, expectedById.Count);
        foreach (var item in embedded)
        {
            Assert.True(expectedById.TryGetValue(item.PackageId, out var expected));
            Assert.Equal(expected.Version, item.BaselineVersion);
            Assert.Equal(expected.RelPath, item.LocalRelativePath);
        }
    }

    [Theory]
    [InlineData("1.6.23", "1.6.23", 0)]
    [InlineData("1.6.23+d758b697386ab59f067581c238ba27493701e81d", "1.6.23", 0)]
    [InlineData("6.0.0-be.83+46a71ab58831d430bf3cbaeeef9b95c4320d2c87", "6.0.0-be.83", 0)]
    [InlineData("6.0.0-be.83+aaa111", "6.0.0-be.83+bbb222", 0)]
    [InlineData("1.6.19", "1.6.23", -1)]
    [InlineData("1.6.19+abcdef", "1.6.23", -1)]
    [InlineData("1.6.24", "1.6.23", 1)]
    [InlineData("6.0.0-be.77", "6.0.0-be.83", -1)]
    [InlineData("6.0.0-be.77+123456", "6.0.0-be.83", -1)]
    [InlineData("6.0.0-be.100", "6.0.0-be.83", 1)]
    [InlineData("6.0.0", "6.0.0-be.83", 1)]
    [InlineData("6.0.0-be.83", "6.0.0", -1)]
    [InlineData("6.0.0-alpha.1", "6.0.0-alpha.beta", -1)]
    [InlineData("6.0.0-alpha", "6.0.0-alpha.1", -1)]
    public void TryCompareSemVer_FollowsSemVer20PrecedenceAndStripsBuildMetadata(
        string left,
        string right,
        int expectedSign)
    {
        Assert.True(UpstreamBaselineChecker.TryCompareSemVer(left, right, out var comparison));
        Assert.Equal(expectedSign, Math.Sign(comparison));
    }

    [Theory]
    [InlineData("", "1.6.23")]
    [InlineData("not-a-version", "1.6.23")]
    [InlineData("+shaonly", "1.6.23")]
    [InlineData("1.6", "1.6.23")]
    [InlineData("1.6.23-", "1.6.23")]
    [InlineData("1.6.23-be..1", "1.6.23")]
    public void TryCompareSemVer_RejectsMalformedVersions(string left, string right)
    {
        Assert.False(UpstreamBaselineChecker.TryCompareSemVer(left, right, out _));
    }

    [Fact]
    public void CheckDirectory_ExactMatchAndBuildShaOnly_IsSilentInAllRenderers()
    {
        var tempRoot = CreateTempDir();
        try
        {
            var coreDir = Path.Combine(tempRoot, "BepInEx", "core");
            WriteVersionedDll(coreDir, "Il2CppInterop.Runtime", "1.6.23+d758b697386ab59f067581c238ba27493701e81d");
            WriteVersionedDll(coreDir, "BepInEx.Unity.IL2CPP", "6.0.0-be.83+46a71ab58831d430bf3cbaeeef9b95c4320d2c87");

            var drift = UpstreamBaselineChecker.CheckDirectory(tempRoot, TestBaseline);
            Assert.False(drift.HasDrift);
            Assert.Empty(drift.DriftedComponents);

            var doctorReport = new DoctorReport(
                Command: "scan",
                ScannedAssemblies: [],
                Capabilities: new ScanCapabilities(true, false, false, false),
                PatchResolution: null,
                Diagnostics: [],
                UpstreamBaseline: drift);

            var text = RenderDoctor(doctorReport, ReportFormat.Text);
            var markdown = RenderDoctor(doctorReport, ReportFormat.Markdown);
            Assert.DoesNotContain("Upstream baseline:", text, StringComparison.Ordinal);
            Assert.DoesNotContain("Upstream baseline:", markdown, StringComparison.Ordinal);

            var inspectReport = new InspectReport(
                Query: "EFT.Player",
                Found: false,
                TargetKind: InspectTargetKind.NotFound,
                Capabilities: new ScanCapabilities(true, false, false, false),
                Type: null,
                Methods: [],
                UpstreamBaseline: drift);

            var inspectText = RenderInspectText(inspectReport);
            Assert.DoesNotContain("Upstream baseline:", inspectText, StringComparison.Ordinal);
        }
        finally
        {
            CleanupTempDir(tempRoot);
        }
    }

    [Fact]
    public void CheckDirectory_DefaultEmbeddedBaseline_MatchesExactPinnedWithSha_AndDetectsOlderVersion()
    {
        var tempRoot = CreateTempDir();
        try
        {
            var coreDir = Path.Combine(tempRoot, "BepInEx", "core");
            foreach (var pinned in UpstreamBaselineChecker.PinnedComponents)
            {
                WriteVersionedDll(coreDir, pinned.PackageId, $"{pinned.BaselineVersion}+deadbeef1234");
            }

            var matching = UpstreamBaselineChecker.CheckDirectory(tempRoot);
            Assert.False(matching.HasDrift);

            WriteVersionedDll(coreDir, "Il2CppInterop.Runtime", "0.9.0+oldsha");
            var drifted = UpstreamBaselineChecker.CheckDirectory(tempRoot);
            Assert.True(drifted.HasDrift);
            var item = Assert.Single(drifted.DriftedComponents);
            Assert.Equal("Il2CppInterop.Runtime", item.PackageId);
            Assert.Equal("0.9.0", item.LocalVersion);
            Assert.Equal(UpstreamVersionRelation.OlderThanBaseline, item.Relation);
        }
        finally
        {
            CleanupTempDir(tempRoot);
        }
    }

    [Fact]
    public void CheckDirectory_OlderAndNewerSemVer_DetectsDriftAndRendersSingleHeaderLine()
    {
        var olderRoot = CreateTempDir();
        var newerRoot = CreateTempDir();
        try
        {
            var olderCore = Path.Combine(olderRoot, "BepInEx", "core");
            WriteVersionedDll(olderCore, "Il2CppInterop.Runtime", "1.6.19+1111aaaa");
            WriteVersionedDll(olderCore, "BepInEx.Unity.IL2CPP", "6.0.0-be.77+2222bbbb");

            var olderDrift = UpstreamBaselineChecker.CheckDirectory(olderRoot, TestBaseline);
            Assert.True(olderDrift.HasDrift);
            Assert.Equal(2, olderDrift.DriftedComponents.Count);
            Assert.Equal("Il2CppInterop.Runtime", olderDrift.DriftedComponents[0].PackageId);
            Assert.Equal("1.6.19", olderDrift.DriftedComponents[0].LocalVersion);
            Assert.Equal("1.6.23", olderDrift.DriftedComponents[0].BaselineVersion);
            Assert.Equal(UpstreamVersionRelation.OlderThanBaseline, olderDrift.DriftedComponents[0].Relation);
            Assert.Equal("BepInEx.Unity.IL2CPP", olderDrift.DriftedComponents[1].PackageId);
            Assert.Equal("6.0.0-be.77", olderDrift.DriftedComponents[1].LocalVersion);
            Assert.Equal("6.0.0-be.83", olderDrift.DriftedComponents[1].BaselineVersion);
            Assert.Equal(UpstreamVersionRelation.OlderThanBaseline, olderDrift.DriftedComponents[1].Relation);

            var doctorReport = new DoctorReport(
                Command: "scan",
                ScannedAssemblies: [],
                Capabilities: new ScanCapabilities(true, false, false, false),
                PatchResolution: null,
                Diagnostics: [],
                UpstreamBaseline: olderDrift);

            var text = RenderDoctor(doctorReport, ReportFormat.Text);
            var textBaselineLines = SplitLines(text).Where(static l => l.Contains("Upstream baseline:", StringComparison.Ordinal)).ToArray();
            var textLine = Assert.Single(textBaselineLines);
            Assert.StartsWith("Upstream baseline:", textLine, StringComparison.Ordinal);
            Assert.Contains("Il2CppInterop.Runtime 1.6.19 < 1.6.23", textLine, StringComparison.Ordinal);
            Assert.Contains("BepInEx.Unity.IL2CPP 6.0.0-be.77 < 6.0.0-be.83", textLine, StringComparison.Ordinal);
            Assert.Contains("local SPT 5.0 is older than doctor baseline; results still apply", textLine, StringComparison.Ordinal);
            Assert.Contains("update SPT 5.0 when ready", textLine, StringComparison.Ordinal);

            var markdown = RenderDoctor(doctorReport, ReportFormat.Markdown);
            var mdBaselineLines = SplitLines(markdown).Where(static l => l.Contains("Upstream baseline:", StringComparison.Ordinal)).ToArray();
            var mdLine = Assert.Single(mdBaselineLines);
            Assert.Contains("Il2CppInterop.Runtime 1.6.19 < 1.6.23", mdLine, StringComparison.Ordinal);
            Assert.Contains("BepInEx.Unity.IL2CPP 6.0.0-be.77 < 6.0.0-be.83", mdLine, StringComparison.Ordinal);
            Assert.Contains("local SPT 5.0 is older than doctor baseline; results still apply", mdLine, StringComparison.Ordinal);

            var inspectReport = new InspectReport(
                Query: "EFT.Player",
                Found: false,
                TargetKind: InspectTargetKind.NotFound,
                Capabilities: new ScanCapabilities(true, false, false, false),
                Type: null,
                Methods: [],
                UpstreamBaseline: olderDrift);

            var inspectText = RenderInspectText(inspectReport);
            var inspectBaselineLines = SplitLines(inspectText).Where(static l => l.Contains("Upstream baseline:", StringComparison.Ordinal)).ToArray();
            var inspectLine = Assert.Single(inspectBaselineLines);
            Assert.StartsWith("Upstream baseline:", inspectLine, StringComparison.Ordinal);
            Assert.Contains("Il2CppInterop.Runtime 1.6.19 < 1.6.23", inspectLine, StringComparison.Ordinal);
            Assert.Contains("BepInEx.Unity.IL2CPP 6.0.0-be.77 < 6.0.0-be.83", inspectLine, StringComparison.Ordinal);
            Assert.Contains("local SPT 5.0 is older than doctor baseline; results still apply", inspectLine, StringComparison.Ordinal);

            // Newer SemVer (6.0.0-be.100 > 6.0.0-be.83; numeric prerelease comparison)
            var newerCore = Path.Combine(newerRoot, "BepInEx", "core");
            WriteVersionedDll(newerCore, "Il2CppInterop.Runtime", "1.6.23+exactsha");
            WriteVersionedDll(newerCore, "BepInEx.Unity.IL2CPP", "6.0.0-be.100+newersha");

            var newerDrift = UpstreamBaselineChecker.CheckDirectory(newerRoot, TestBaseline);
            Assert.True(newerDrift.HasDrift);
            var newerItem = Assert.Single(newerDrift.DriftedComponents);
            Assert.Equal("BepInEx.Unity.IL2CPP", newerItem.PackageId);
            Assert.Equal("6.0.0-be.100", newerItem.LocalVersion);
            Assert.Equal("6.0.0-be.83", newerItem.BaselineVersion);
            Assert.Equal(UpstreamVersionRelation.NewerThanBaseline, newerItem.Relation);

            var newerText = RenderDoctor(
                new DoctorReport(
                    Command: "scan",
                    ScannedAssemblies: [],
                    Capabilities: new ScanCapabilities(true, false, false, false),
                    PatchResolution: null,
                    Diagnostics: [],
                    UpstreamBaseline: newerDrift),
                ReportFormat.Text);
            Assert.Contains("BepInEx.Unity.IL2CPP 6.0.0-be.100 > 6.0.0-be.83", newerText, StringComparison.Ordinal);
            Assert.Contains("local SPT 5.0 is newer than doctor baseline; results still apply", newerText, StringComparison.Ordinal);
            Assert.Contains("check for a newer spt-il2cpp-doctor release", newerText, StringComparison.Ordinal);
            Assert.DoesNotContain("Il2CppInterop.Runtime", newerText, StringComparison.Ordinal);

            // Mixed drift (one older, one newer)
            WriteVersionedDll(newerCore, "Il2CppInterop.Runtime", "1.6.19+oldersha");
            var mixedDrift = UpstreamBaselineChecker.CheckDirectory(newerRoot, TestBaseline);
            Assert.True(mixedDrift.HasDrift);
            Assert.Equal(2, mixedDrift.DriftedComponents.Count);

            var mixedText = RenderDoctor(
                new DoctorReport(
                    Command: "scan",
                    ScannedAssemblies: [],
                    Capabilities: new ScanCapabilities(true, false, false, false),
                    PatchResolution: null,
                    Diagnostics: [],
                    UpstreamBaseline: mixedDrift),
                ReportFormat.Text);
            Assert.Contains("Il2CppInterop.Runtime 1.6.19 < 1.6.23", mixedText, StringComparison.Ordinal);
            Assert.Contains("BepInEx.Unity.IL2CPP 6.0.0-be.100 > 6.0.0-be.83", mixedText, StringComparison.Ordinal);
            Assert.Contains("local SPT 5.0 differs from doctor baseline; results still apply", mixedText, StringComparison.Ordinal);
            Assert.Contains("check SPT 5.0 and spt-il2cpp-doctor updates", mixedText, StringComparison.Ordinal);
        }
        finally
        {
            CleanupTempDir(olderRoot);
            CleanupTempDir(newerRoot);
        }
    }

    [Fact]
    public void CheckDirectory_RefStubDirectoryWithoutBepInExCore_IsSilent()
    {
        var tempRoot = CreateTempDir();
        try
        {
            var stubBytes = SyntheticAssemblyCompiler.CompileToBytes(
                "Assembly-CSharp",
                "namespace EFT { public class Player { public void Tick() {} } }",
                emitReferenceAssemblyOnly: true);
            File.WriteAllBytes(Path.Combine(tempRoot, "Assembly-CSharp.dll"), stubBytes);

            using var universe = InteropUniverse.Open(tempRoot, loadNativeMaps: false);
            Assert.True(universe.Capabilities.InteropAssembliesLoaded);
            Assert.True(universe.Capabilities.ReferenceStubsOnly);
            Assert.False(universe.UpstreamBaseline?.HasDrift ?? false);

            var inspectReport = InteropInspector.Inspect("EFT.Player", universe);
            Assert.True(inspectReport.Found);
            Assert.False(inspectReport.UpstreamBaseline?.HasDrift ?? false);
            Assert.DoesNotContain("Upstream baseline:", RenderInspectText(inspectReport), StringComparison.Ordinal);
        }
        finally
        {
            CleanupTempDir(tempRoot);
        }
    }

    [Fact]
    public void CheckDirectory_CorruptZeroByteOrGarbageDll_DoesNotThrowAndSkipsGracefully()
    {
        var tempRoot = CreateTempDir();
        try
        {
            var coreDir = Path.Combine(tempRoot, "BepInEx", "core");
            Directory.CreateDirectory(coreDir);
            File.WriteAllBytes(Path.Combine(coreDir, "Il2CppInterop.Runtime.dll"), []);
            File.WriteAllBytes(Path.Combine(coreDir, "BepInEx.Unity.IL2CPP.dll"), [0xDE, 0xAD, 0xBE, 0xEF]);

            var allCorrupt = UpstreamBaselineChecker.CheckDirectory(tempRoot, TestBaseline);
            Assert.False(allCorrupt.HasDrift);
            Assert.Empty(allCorrupt.DriftedComponents);

            // Replace one with a valid older DLL while keeping the other 0-byte
            WriteVersionedDll(coreDir, "BepInEx.Unity.IL2CPP", "6.0.0-be.77+abc");
            var partial = UpstreamBaselineChecker.CheckDirectory(tempRoot, TestBaseline);
            Assert.True(partial.HasDrift);
            var drifted = Assert.Single(partial.DriftedComponents);
            Assert.Equal("BepInEx.Unity.IL2CPP", drifted.PackageId);
            Assert.Equal("6.0.0-be.77", drifted.LocalVersion);
        }
        finally
        {
            CleanupTempDir(tempRoot);
        }
    }

    [Fact]
    public void Slice_PreservesUpstreamBaseline_OnDoctorReportAndInspectReport()
    {
        var drift = new UpstreamBaselineDrift(
        [
            new UpstreamBaselineComponentDrift(
                "Il2CppInterop.Runtime",
                "BepInEx/core/Il2CppInterop.Runtime.dll",
                "1.6.23",
                "1.6.19",
                UpstreamVersionRelation.OlderThanBaseline),
        ]);

        var diagnostics = new[]
        {
            new DoctorDiagnostic(
                RuleId: RuleIds.Sptil008InlinedTarget,
                Severity: DiagnosticSeverity.Warning,
                Certainty: DiagnosticCertainty.ConfirmedTrap,
                Message: "Inlined target.",
                RecommendedFix: "Patch caller.",
                AssemblyName: "SampleMod",
                AssemblyPath: null,
                SourceType: "SampleMod.Patch",
                SourceMember: "Target",
                TargetAssembly: "Assembly-CSharp",
                TargetType: "EFT.Player",
                TargetMember: "Tick"),
            new DoctorDiagnostic(
                RuleId: RuleIds.UnresolvedDynamicTarget,
                Severity: DiagnosticSeverity.Info,
                Certainty: DiagnosticCertainty.ManualCheck,
                Message: "Dynamic target.",
                RecommendedFix: "Verify log.",
                AssemblyName: "SampleMod",
                AssemblyPath: null,
                SourceType: "SampleMod.DynPatch",
                SourceMember: "Target",
                TargetAssembly: null,
                TargetType: null,
                TargetMember: null),
        };

        var doctorReport = new DoctorReport(
            Command: "scan",
            ScannedAssemblies: ["SampleMod.dll"],
            Capabilities: new ScanCapabilities(true, false, false, false),
            PatchResolution: null,
            Diagnostics: diagnostics,
            UpstreamBaseline: drift);

        var slicedDoctor = doctorReport.Slice(
            certainties: new HashSet<DiagnosticCertainty> { DiagnosticCertainty.ConfirmedTrap },
            limit: 1);
        Assert.NotSame(doctorReport, slicedDoctor);
        Assert.Same(drift, slicedDoctor.UpstreamBaseline);
        Assert.Contains("Upstream baseline:", RenderDoctor(slicedDoctor, ReportFormat.Text), StringComparison.Ordinal);
        Assert.Contains("Upstream baseline:", RenderDoctor(slicedDoctor, ReportFormat.Markdown), StringComparison.Ordinal);

        var methods = new[]
        {
            CreateDummyInspectedMethod("get_Field", PatchabilityVerdict.UnpatchableFieldAccessor),
            CreateDummyInspectedMethod("Tick", PatchabilityVerdict.Patchable),
            CreateDummyInspectedMethod("LateTick", PatchabilityVerdict.Patchable),
        };

        var inspectReport = new InspectReport(
            Query: "EFT.Player",
            Found: true,
            TargetKind: InspectTargetKind.Type,
            Capabilities: new ScanCapabilities(true, false, false, false),
            Type: null,
            Methods: methods,
            UpstreamBaseline: drift);

        var slicedInspect = inspectReport.Slice(includeFieldAccessors: false, limit: 1);
        Assert.NotSame(inspectReport, slicedInspect);
        Assert.Same(drift, slicedInspect.UpstreamBaseline);
        Assert.Contains("Upstream baseline:", RenderInspectText(slicedInspect), StringComparison.Ordinal);
    }

    [Fact]
    public void JsonAndSarifOutputs_NeverSerializeUpstreamBaseline_AndStaySchemaCompliant()
    {
        var drift = new UpstreamBaselineDrift(
        [
            new UpstreamBaselineComponentDrift(
                "Il2CppInterop.Runtime",
                "BepInEx/core/Il2CppInterop.Runtime.dll",
                "1.6.23",
                "1.6.19",
                UpstreamVersionRelation.OlderThanBaseline),
        ]);

        var doctorReport = new DoctorReport(
            Command: "scan",
            ScannedAssemblies: ["SampleMod.dll"],
            Capabilities: new ScanCapabilities(true, false, false, false),
            PatchResolution: null,
            Diagnostics: [],
            UpstreamBaseline: drift);

        var doctorJson = RenderDoctor(doctorReport, ReportFormat.Json);
        Assert.DoesNotContain("upstreamBaseline", doctorJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("driftedComponents", doctorJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("1.6.19", doctorJson, StringComparison.Ordinal);

        var doctorSarif = RenderDoctor(doctorReport, ReportFormat.Sarif);
        using (var sarifDoc = JsonDocument.Parse(doctorSarif))
        {
            var run = sarifDoc.RootElement.GetProperty("runs")[0];
            var driftArr = run.GetProperty("invocations")[0].GetProperty("properties").GetProperty("upstreamBaselineDrift").EnumerateArray().ToArray();
            Assert.Single(driftArr);
            Assert.Equal("BepInEx/core/Il2CppInterop.Runtime.dll", driftArr[0].GetProperty("localRelativePath").GetString());
            Assert.Equal("1.6.19", driftArr[0].GetProperty("localVersion").GetString());
            Assert.Empty(run.GetProperty("results").EnumerateArray());
        }

        var directDoctorJson = JsonSerializer.Serialize(doctorReport);
        Assert.DoesNotContain("UpstreamBaseline", directDoctorJson, StringComparison.OrdinalIgnoreCase);

        var inspectReport = new InspectReport(
            Query: "EFT.Player",
            Found: false,
            TargetKind: InspectTargetKind.NotFound,
            Capabilities: new ScanCapabilities(true, false, false, false),
            Type: null,
            Methods: [],
            UpstreamBaseline: drift);

        var inspectJson = RenderInspectJson(inspectReport);
        Assert.DoesNotContain("upstreamBaseline", inspectJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("driftedComponents", inspectJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("1.6.19", inspectJson, StringComparison.Ordinal);

        var directInspectJson = JsonSerializer.Serialize(inspectReport);
        Assert.DoesNotContain("UpstreamBaseline", directInspectJson, StringComparison.OrdinalIgnoreCase);

        // Verify top-level JSON keys match v1 schemas strictly (additionalProperties: false)
        var repoRoot = LocateRepositoryRoot();
        AssertTopLevelKeysSubsetOfSchema(
            doctorJson,
            Path.Combine(repoRoot, "schemas", "doctor-report.v1.schema.json"));
        AssertTopLevelKeysSubsetOfSchema(
            inspectJson,
            Path.Combine(repoRoot, "schemas", "inspect.v1.schema.json"));
    }

    [Fact]
    public void EndToEnd_ScanProjectPatchDiffAndInspect_PropagateDriftWithoutChangingThresholds()
    {
        var tempRoot = CreateTempDir();
        try
        {
            var spt5Dir = Path.Combine(tempRoot, "spt5");
            var coreDir = Path.Combine(spt5Dir, "BepInEx", "core");
            var interopDir = Path.Combine(spt5Dir, "BepInEx", "interop");
            WriteVersionedDll(coreDir, "Il2CppInterop.Runtime", "0.9.0+oldsha");
            WriteVersionedDll(coreDir, "BepInEx.Unity.IL2CPP", "5.9.0-be.1+oldsha");
            SyntheticAssemblyCompiler.WriteAssembly(
                interopDir,
                "Assembly-CSharp",
                "namespace EFT { public class Player { public void Tick() {} } }");

            var modDir = Path.Combine(tempRoot, "mod");
            Directory.CreateDirectory(modDir);
            var modDll = SyntheticAssemblyCompiler.WriteAssembly(
                modDir,
                "CleanMod",
                "namespace CleanMod { public class Helper { public static int Add(int a, int b) => a + b; } }");

            var csprojPath = Path.Combine(modDir, "CleanMod.csproj");
            File.WriteAllText(
                csprojPath,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                </Project>
                """);

            var scanDllReport = UnifiedEngineScanner.Scan(modDll, spt5Dir);
            Assert.True(scanDllReport.UpstreamBaseline?.HasDrift);
            Assert.False(scanDllReport.BreachesThreshold(FailOnThreshold.Warn));
            Assert.Contains("Upstream baseline:", RenderDoctor(scanDllReport, ReportFormat.Text), StringComparison.Ordinal);

            var checkProjReport = ProjectHealthAnalyzer.Analyze(csprojPath, spt5Dir);
            Assert.True(checkProjReport.UpstreamBaseline?.HasDrift);
            Assert.Contains("Upstream baseline:", RenderDoctor(checkProjReport, ReportFormat.Text), StringComparison.Ordinal);

            var scanProjReport = UnifiedEngineScanner.Scan(csprojPath, spt5Dir);
            Assert.True(scanProjReport.UpstreamBaseline?.HasDrift);

            var patchReport = PatchSafetyAnalyzer.Analyze([modDll], spt5Dir);
            Assert.True(patchReport.UpstreamBaseline?.HasDrift);

            var diffReport = BinaryApiDiffer.Analyze([modDll], spt5Dir);
            Assert.True(diffReport.UpstreamBaseline?.HasDrift);

            var inspectReport = InteropInspector.Inspect("EFT.Player", spt5Dir);
            Assert.True(inspectReport.Found);
            Assert.True(inspectReport.UpstreamBaseline?.HasDrift);
            Assert.Contains("Upstream baseline:", RenderInspectText(inspectReport), StringComparison.Ordinal);
            Assert.DoesNotContain("upstreamBaseline", RenderInspectJson(inspectReport), StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            CleanupTempDir(tempRoot);
        }
    }

    private static void WriteVersionedDll(string directory, string assemblyName, string informationalVersion)
    {
        var source =
            $"[assembly: System.Reflection.AssemblyInformationalVersion(\"{informationalVersion}\")]\n" +
            $"namespace {assemblyName.Replace('.', '_')} {{ public static class Marker {{}} }}";
        SyntheticAssemblyCompiler.WriteAssembly(directory, assemblyName, source);
    }

    private static InspectedMethodInfo CreateDummyInspectedMethod(string name, PatchabilityVerdict verdict) =>
        new(
            Name: name,
            Signature: $"System.Void {name}()",
            MetadataToken: "0x06000001",
            ObfuscatedName: null,
            IsStatic: false,
            IsVirtual: false,
            IsAbstract: false,
            IsConstructor: false,
            GenericArity: 0,
            BackingKind: verdict == PatchabilityVerdict.UnpatchableFieldAccessor
                ? Il2CppBackingKind.FieldAccessor
                : Il2CppBackingKind.NativeMethod,
            HasNegativeOverloadPriority: false,
            CallerCount: 1,
            InlinedInto: null,
            NativeBody: new InspectedNativeBodyInfo(null, 0, [], SharedBodyGuardStatus.NotShared, null, false),
            IsInlined: false,
            IsSharedNativeBody: false,
            IsGenericSharedBody: false,
            Verdict: verdict,
            PatchNotes: [],
            OneHopCallers: []);

    private static string RenderDoctor(DoctorReport report, ReportFormat format)
    {
        using var sw = new StringWriter();
        ReportFormatter.Format(report, format, sw);
        return sw.ToString();
    }

    private static string RenderInspectText(InspectReport report)
    {
        using var sw = new StringWriter();
        ReportFormatter.Format(report, ReportFormat.Text, sw);
        return sw.ToString();
    }

    private static string RenderInspectJson(InspectReport report)
    {
        using var sw = new StringWriter();
        ReportFormatter.Format(report, ReportFormat.Json, sw);
        return sw.ToString();
    }

    private static string[] SplitLines(string text) =>
        text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);

    private static void AssertTopLevelKeysSubsetOfSchema(string jsonPayload, string schemaPath)
    {
        using var schemaDoc = JsonDocument.Parse(File.ReadAllText(schemaPath));
        var allowedKeys = schemaDoc.RootElement
            .GetProperty("properties")
            .EnumerateObject()
            .Select(static p => p.Name)
            .ToHashSet(StringComparer.Ordinal);

        using var payloadDoc = JsonDocument.Parse(jsonPayload);
        foreach (var prop in payloadDoc.RootElement.EnumerateObject())
        {
            Assert.Contains(prop.Name, allowedKeys);
        }
    }

    private static string CreateTempDir()
    {
        var path = Path.Combine(Path.GetTempPath(), $"spt_doctor_baseline_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void CleanupTempDir(string path)
    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }
    }

    private static string LocateRepositoryRoot()
    {
        var current = AppContext.BaseDirectory;
        while (!string.IsNullOrEmpty(current))
        {
            if (File.Exists(Path.Combine(current, "spt-il2cpp-doctor.sln")))
            {
                return current;
            }
            current = Directory.GetParent(current)?.FullName;
        }

        throw new DirectoryNotFoundException("Could not locate repository root containing spt-il2cpp-doctor.sln.");
    }
}
