using System.Globalization;
using SptIl2CppDoctor.Analyzers.Tests.TestHelpers;
using Xunit;

namespace SptIl2CppDoctor.Analyzers.Tests;

public sealed class BepInDependencyAnalyzerTests
{
    [Fact]
    public async Task SelfGate_WithoutBepInExIl2CppReference_EmitsZeroDiagnostics()
    {
        const string source = """
            using BepInEx;

            namespace LegacyMonoMod;

            [BepInPlugin("com.author.legacy", "Legacy", "1.0.0")]
            [BepInDependency("com.spt.core", "4.0.0")]
            public sealed class LegacyPlugin
            {
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(
            source,
            includeBepInExIl2Cpp: false);

        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new BepInDependencyAnalyzer()]);

        Assert.Empty(diagnostics);
    }

    [Theory]
    [InlineData("1.2.0")]
    [InlineData("v1.2.0")]
    [InlineData("1.2.0.0")]
    [InlineData(">=1.2.0.0")]
    [InlineData("^1.2.0.0")]
    [InlineData("1.2.0.*")]
    [InlineData("1.2")]
    [InlineData("1")]
    [InlineData("1.2.0-pre.1")]
    [InlineData("1.2.0-next.1")]
    [InlineData("1.2.0+build.x")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("~>1.2.0")]
    [InlineData("==1.2.0")]
    [InlineData(">=1.2.0 banana")]
    public async Task Sptil003_BareExactVersionOrMalformedSemVerRange_ReportsWarning(string versionArg)
    {
        var source = $$"""
            using BepInEx;
            using BepInEx.Unity.IL2CPP;

            namespace SampleMod;

            [BepInPlugin("com.author.mod", "Mod", "1.0.0")]
            [BepInDependency("com.other.mod", "{{versionArg}}")]
            public sealed class SamplePlugin : BasePlugin
            {
                public override void Load() { }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(source, includeBepInExIl2Cpp: true);
        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new BepInDependencyAnalyzer()]);

        var diag = Assert.Single(diagnostics);
        Assert.Equal("SPTIL003", diag.Id);
        Assert.Equal(Microsoft.CodeAnalysis.DiagnosticSeverity.Warning, diag.Severity);
        Assert.Contains("com.other.mod", diag.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.Contains(">=", diag.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sptil003_LegacySptAndAkiGuidsAndConstBareVersion_ReportsWarnings()
    {
        const string source = """
            using BepInEx;
            using BepInEx.Unity.IL2CPP;

            namespace SampleMod;

            [BepInPlugin("com.author.mod", "Mod", "1.0.0")]
            [BepInDependency("com.spt.core")]
            [BepInDependency("com.SPT.Custom", BepInDependency.DependencyFlags.HardDependency)]
            [BepInDependency("com.aki.singleplayer", BepInDependency.DependencyFlags.SoftDependency)]
            [BepInDependency("com.spt.debugging", "4.0.0")]
            [BepInDependency("com.other.dep", MinDepVersion)]
            public sealed class SamplePlugin : BasePlugin
            {
                private const string MinDepVersion = "2.1.0";

                public override void Load() { }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(source, includeBepInExIl2Cpp: true);
        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new BepInDependencyAnalyzer()]);

        Assert.Equal(5, diagnostics.Length);
        Assert.All(diagnostics, static d => Assert.Equal("SPTIL003", d.Id));
        Assert.Contains(
            diagnostics,
            static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("com.spt.debugging", StringComparison.Ordinal) &&
                        d.GetMessage(CultureInfo.InvariantCulture).Contains("com.sptushonka.debugging", StringComparison.Ordinal) &&
                        d.GetMessage(CultureInfo.InvariantCulture).Contains(">=4.0.0", StringComparison.Ordinal));
        Assert.Contains(
            diagnostics,
            static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("com.other.dep", StringComparison.Ordinal) &&
                        d.GetMessage(CultureInfo.InvariantCulture).Contains("'2.1.0'", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(">=1.2.0")]
    [InlineData(">= 1.2.0")]
    [InlineData(">=5.0.0-pre.1")]
    [InlineData(">1.2.0")]
    [InlineData("<=2.0.0")]
    [InlineData("<2.0.0")]
    [InlineData(">=1.2.0 <2.0.0")]
    [InlineData(">= 1.2.0 <= 2.0.0")]
    [InlineData("^1.2.0")]
    [InlineData("^5.0.0-pre.1")]
    [InlineData("~1.2.0")]
    [InlineData("~1.2")]
    [InlineData("=1.2.0")]
    [InlineData("1.2.*")]
    [InlineData("1.2.x")]
    [InlineData("1.2.X")]
    [InlineData("1.*")]
    [InlineData("1.x")]
    [InlineData("*")]
    [InlineData("x")]
    [InlineData("X")]
    [InlineData("v1.2.*")]
    [InlineData("1.0.0 - 2.0.0")]
    [InlineData(">=1.0.0 || >=2.0.0")]
    [InlineData("1.2.0 || 1.3.0")]
    public async Task Sptil003_ValidSpt50GuidsAndSemVerRanges_EmitsZeroDiagnostics(string validRange)
    {
        var source = $$"""
            using BepInEx;
            using BepInEx.Unity.IL2CPP;

            namespace SampleMod;

            [BepInPlugin("com.author.mod", "Mod", "1.0.0")]
            [BepInDependency("com.sptushonka.core")]
            [BepInDependency("com.sptushonka.custom", BepInDependency.DependencyFlags.HardDependency)]
            [BepInDependency("com.sptushonka.singleplayer", BepInDependency.DependencyFlags.SoftDependency)]
            [BepInDependency("com.fika.core", "{{validRange}}")]
            public sealed class ValidPlugin : BasePlugin
            {
                public override void Load() { }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(source, includeBepInExIl2Cpp: true);
        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new BepInDependencyAnalyzer()]);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public async Task Sptil003_RestrictsLegacyGuidMatchingToOfficialSptModules_IgnoringThirdPartyComSptMods()
    {
        const string source = """
            using BepInEx;
            using BepInEx.Unity.IL2CPP;

            namespace SampleMod;

            [BepInPlugin("com.author.mod", "Mod", "1.0.0")]
            // Third-party mods whose GUIDs happen to start with com.spt. or com.aki. must NOT trigger SPTIL003!
            [BepInDependency("com.spt.batteriesrecharged", ">=1.0.0")]
            [BepInDependency("com.spt.tasklistlocations")]
            [BepInDependency("com.spt.core.mymod", ">=1.0.0")]
            [BepInDependency("com.aki.thirdpartyhelper", ">=2.0.0")]
            // Non-plugin library GUIDs (common/reflection are not BepInEx plugins) must NOT trigger SPTIL003
            [BepInDependency("com.spt.common", ">=5.0.0")]
            [BepInDependency("com.spt.reflection", ">=5.0.0")]
            // Official first-party SPT plugin GUIDs MUST trigger SPTIL003!
            [BepInDependency("com.spt.custom", ">=5.0.0")]
            [BepInDependency("com.spt.singleplayer", ">=5.0.0")]
            [BepInDependency("com.aki.prepatch", ">=5.0.0")]
            public sealed class SamplePlugin : BasePlugin
            {
                public override void Load() { }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(source, includeBepInExIl2Cpp: true);
        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new BepInDependencyAnalyzer()]);

        Assert.Equal(3, diagnostics.Length);
        var messages = diagnostics.Select(static d => d.GetMessage(CultureInfo.InvariantCulture)).ToArray();
        Assert.Contains(messages, static m => m.Contains("com.spt.custom", StringComparison.Ordinal) && m.Contains("com.sptushonka.custom", StringComparison.Ordinal));
        Assert.Contains(messages, static m => m.Contains("com.spt.singleplayer", StringComparison.Ordinal) && m.Contains("com.sptushonka.singleplayer", StringComparison.Ordinal));
        Assert.Contains(messages, static m => m.Contains("com.aki.prepatch", StringComparison.Ordinal) && m.Contains("com.sptushonka.prepatch", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Sptil003_HardBlockingOfficialAndLegacySptDependencies_ReportError_WhileThirdPartyAndSoftStayWarning()
    {
        const string source = """
            using BepInEx;
            using BepInEx.Unity.IL2CPP;

            namespace SampleMod;

            [BepInPlugin("com.author.mod", "Mod", "1.0.0")]
            [BepInDependency("com.sptushonka.core", "5.0.0")]
            [BepInDependency("com.spt.core")]
            [BepInDependency("com.spt.debugging", "4.0.0")]
            [BepInDependency("com.aki.singleplayer", BepInDependency.DependencyFlags.SoftDependency)]
            [BepInDependency("com.other.mod", "1.0.0")]
            public sealed class SamplePlugin : BasePlugin
            {
                public override void Load() { }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(source, includeBepInExIl2Cpp: true);
        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new BepInDependencyAnalyzer()]);

        Assert.Equal(5, diagnostics.Length);

        var officialBare = Assert.Single(diagnostics, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("'5.0.0'", StringComparison.Ordinal));
        Assert.Equal(Microsoft.CodeAnalysis.DiagnosticSeverity.Error, officialBare.Severity);

        var legacyHard = Assert.Single(diagnostics, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("com.spt.core", StringComparison.Ordinal));
        Assert.Equal(Microsoft.CodeAnalysis.DiagnosticSeverity.Error, legacyHard.Severity);

        var legacyBare = Assert.Single(diagnostics, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("com.spt.debugging", StringComparison.Ordinal));
        Assert.Equal(Microsoft.CodeAnalysis.DiagnosticSeverity.Error, legacyBare.Severity);

        var legacySoft = Assert.Single(diagnostics, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("com.aki.singleplayer", StringComparison.Ordinal));
        Assert.Equal(Microsoft.CodeAnalysis.DiagnosticSeverity.Warning, legacySoft.Severity);

        var thirdPartyBare = Assert.Single(diagnostics, static d => d.GetMessage(CultureInfo.InvariantCulture).Contains("'1.0.0'", StringComparison.Ordinal));
        Assert.Equal(Microsoft.CodeAnalysis.DiagnosticSeverity.Warning, thirdPartyBare.Severity);
    }

    [Fact]
    public async Task Sptil003_MalformedNamedFlagsArgument_DoesNotThrow_AndStillReportsDiagnostic()
    {
        const string source = """
            using BepInEx;
            using BepInEx.Unity.IL2CPP;

            namespace SampleMod;

            [BepInPlugin("com.author.mod", "Mod", "1.0.0")]
            [BepInDependency("com.spt.core", Flags = "not-an-enum")]
            [BepInDependency("com.sptushonka.core", "5.0.0", Flags = typeof(int))]
            public sealed class MalformedFlagsPlugin : BasePlugin
            {
                public override void Load() { }
            }
            """;

        var compilation = AnalyzerTestHarness.CreateModCompilation(source, includeBepInExIl2Cpp: true);
        var diagnostics = await AnalyzerTestHarness.RunAnalyzersAsync(
            compilation,
            [new BepInDependencyAnalyzer()]);

        Assert.Equal(2, diagnostics.Length);
        Assert.All(diagnostics, static d => Assert.Equal("SPTIL003", d.Id));
        Assert.All(diagnostics, static d => Assert.Equal(Microsoft.CodeAnalysis.DiagnosticSeverity.Error, d.Severity));
    }
}
