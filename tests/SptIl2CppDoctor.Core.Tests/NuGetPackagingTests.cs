using System.Diagnostics;
using System.IO.Compression;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using SptIl2CppDoctor.Analyzers;
using SptIl2CppDoctor.Core.Analysis;
using SptIl2CppDoctor.Core.Models;
using Xunit;

namespace SptIl2CppDoctor.Core.Tests;

public sealed class NuGetPackagingTests
{
    private static readonly string[] ForbiddenSptFeedPrefixes =
    [
        "SPTushonka.",
        "EscapeFromTushonka.",
        "BepInEx.",
        "Il2CppInterop.",
        "UnityEngine.",
        "SPTarkov.",
    ];

    [Fact]
    public async Task SolutionManifests_AndDotnetPackOutputs_AreStrictlyNuGetOrgOnlyAndProperlyStructured()
    {
        var repoRoot = LocateRepositoryRoot();
        var buildPropsDoc = XDocument.Load(Path.Combine(repoRoot, "Directory.Build.props"));
        var expectedVersion = buildPropsDoc.Descendants().FirstOrDefault(static e => e.Name.LocalName == "Version")?.Value;
        Assert.False(string.IsNullOrWhiteSpace(expectedVersion));
        Assert.True(Version.TryParse(expectedVersion!.Split('-')[0], out _), $"Expected valid SemVer version in Directory.Build.props, got '{expectedVersion}'.");
        var runtimeToolVersion = DoctorReport.CurrentToolVersion;
        Assert.Equal(expectedVersion, runtimeToolVersion);

        var defaultDoctorReport = new DoctorReport(
            Command: "scan",
            ScannedAssemblies: [],
            Capabilities: new ScanCapabilities(false, false, false, false),
            PatchResolution: null,
            Diagnostics: []);
        Assert.Equal(expectedVersion, defaultDoctorReport.ToolVersion);

        var defaultSymbolReport = new SymbolMappingReport(
            TargetQuery: "EFT.LocalGame.smethod_8",
            Entries: []);
        Assert.Equal(expectedVersion, defaultSymbolReport.ToolVersion);

        var defaultInspectReport = new InspectReport(
            Query: "EFT.AbstractGame.get_InRaid",
            Found: false,
            TargetKind: InspectTargetKind.NotFound,
            Capabilities: new ScanCapabilities(false, false, false, false),
            Type: null,
            Methods: []);
        Assert.Equal(expectedVersion, defaultInspectReport.ToolVersion);

        var defaultFindReport = new FindReport(
            Mode: FindMode.TypeSearch,
            Query: "HealthController",
            Found: false,
            Capabilities: new ScanCapabilities(false, false, false, false),
            TotalMatches: 0,
            ReturnedMatches: 0,
            OmittedByLimit: 0);
        Assert.Equal(expectedVersion, defaultFindReport.ToolVersion);

        // 1. Static manifest audit: every .csproj in src/ and tests/ must reference only standard nuget.org packages
        var csprojs = Directory.EnumerateFiles(repoRoot, "*.csproj", SearchOption.AllDirectories)
            .OrderBy(static p => p, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        Assert.NotEmpty(csprojs);

        foreach (var csproj in csprojs)
        {
            var doc = XDocument.Load(csproj);
            foreach (var pkgRef in doc.Descendants().Where(static e => e.Name.LocalName == "PackageReference"))
            {
                var include = pkgRef.Attribute("Include")?.Value ?? pkgRef.Attribute("Update")?.Value ?? string.Empty;
                Assert.DoesNotContain(
                    ForbiddenSptFeedPrefixes,
                    prefix => include.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
            }
        }

        // 2. Pack verification: emit .nupkg archives to an isolated temp directory and inspect zip entries + .nuspec XML
        var configuration = typeof(NuGetPackagingTests).Assembly.Location.Contains(
            $"{Path.DirectorySeparatorChar}Release{Path.DirectorySeparatorChar}",
            StringComparison.OrdinalIgnoreCase)
            ? "Release"
            : "Debug";

        var packOutDir = Path.Combine(Path.GetTempPath(), $"spt_doctor_nupkg_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(packOutDir);
        try
        {
            var slnPath = Path.Combine(repoRoot, "spt-il2cpp-doctor.sln");
            var codeFixesDll = Path.Combine(
                repoRoot,
                "src",
                "SptIl2CppDoctor.CodeFixes",
                "bin",
                configuration,
                "netstandard2.0",
                "SptIl2CppDoctor.CodeFixes.dll");
            var startInfo = new ProcessStartInfo
            {
                FileName = "dotnet",
                WorkingDirectory = repoRoot,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            startInfo.ArgumentList.Add("pack");
            startInfo.ArgumentList.Add(slnPath);
            startInfo.ArgumentList.Add("-c");
            startInfo.ArgumentList.Add(configuration);
            if (File.Exists(codeFixesDll))
            {
                startInfo.ArgumentList.Add("--no-build");
            }
            startInfo.ArgumentList.Add("--disable-build-servers");
            startInfo.ArgumentList.Add("-o");
            startInfo.ArgumentList.Add(packOutDir);
            startInfo.Environment["MSBUILDDISABLENODEREUSE"] = "1";
            startInfo.Environment["DOTNET_CLI_DO_NOT_USE_MSBUILD_SERVER"] = "1";

            using var proc = Process.Start(startInfo);
            Assert.NotNull(proc);
            var stdoutTask = proc.StandardOutput.ReadToEndAsync();
            var stderrTask = proc.StandardError.ReadToEndAsync();
            await proc.WaitForExitAsync();
            var stdout = await stdoutTask;
            var stderr = await stderrTask;

            Assert.True(
                proc.ExitCode == 0,
                $"dotnet pack exited with {proc.ExitCode}:{Environment.NewLine}{stdout}{Environment.NewLine}{stderr}");

            var nupkgs = Directory.EnumerateFiles(packOutDir, "*.nupkg", SearchOption.TopDirectoryOnly)
                .OrderBy(static p => p, StringComparer.OrdinalIgnoreCase)
                .ToArray();

            // Exactly 2 public packages: SptIl2CppDoctor.Analyzers and SptIl2CppDoctor.Cli (never Core or Tests)
            Assert.Equal(2, nupkgs.Length);
            var analyzerPkg = Assert.Single(nupkgs, static p => Path.GetFileName(p).StartsWith("SptIl2CppDoctor.Analyzers.", StringComparison.Ordinal));
            var cliPkg = Assert.Single(nupkgs, static p => Path.GetFileName(p).StartsWith("SptIl2CppDoctor.Cli.", StringComparison.Ordinal));

            VerifyAnalyzerPackage(analyzerPkg, expectedVersion!);
            VerifyCliToolPackage(cliPkg, expectedVersion!);
        }
        finally
        {
            if (Directory.Exists(packOutDir))
            {
                Directory.Delete(packOutDir, recursive: true);
            }
        }
    }

    private static void VerifyAnalyzerPackage(string nupkgPath, string expectedVersion)
    {
        using var zip = ZipFile.OpenRead(nupkgPath);
        var entryNames = zip.Entries.Select(static e => e.FullName.Replace('\\', '/')).ToHashSet(StringComparer.OrdinalIgnoreCase);

        Assert.Contains("analyzers/dotnet/cs/SptIl2CppDoctor.Analyzers.dll", entryNames);
        Assert.Contains("analyzers/dotnet/cs/SptIl2CppDoctor.CodeFixes.dll", entryNames);
        Assert.Contains("buildTransitive/SptIl2CppDoctor.Analyzers.targets", entryNames);
        Assert.Contains("README.md", entryNames);
        Assert.Contains("LICENSE", entryNames);
        Assert.Contains("icon.png", entryNames);
        Assert.DoesNotContain(entryNames, static e => e.StartsWith("lib/", StringComparison.OrdinalIgnoreCase));

        var targetsEntry = Assert.Single(
            zip.Entries,
            static e => e.FullName.Replace('\\', '/').Equals("buildTransitive/SptIl2CppDoctor.Analyzers.targets", StringComparison.OrdinalIgnoreCase));
        using (var targetsStream = targetsEntry.Open())
        using (var targetsReader = new StreamReader(targetsStream))
        {
            var rawTargetsXml = targetsReader.ReadToEnd();
            Assert.DoesNotContain("@(Analyzer", rawTargetsXml, StringComparison.OrdinalIgnoreCase);

            var targetsDoc = XDocument.Parse(rawTargetsXml);
            Assert.Equal("Project", targetsDoc.Root?.Name.LocalName);
            Assert.DoesNotContain(targetsDoc.Descendants(), static e => e.Name.LocalName == "Target");

            var coexistenceProp = Assert.Single(
                targetsDoc.Descendants(),
                static e => e.Name.LocalName == "SptIl2CppDoctorCoexistenceMode");
            Assert.Equal("auto", coexistenceProp.Value.Trim());
            var condition = coexistenceProp.Attribute("Condition")?.Value ?? string.Empty;
            Assert.Contains("$(SptIl2CppDoctorCoexistenceMode)", condition, StringComparison.Ordinal);

            var compilerVisibleProps = targetsDoc.Descendants()
                .Where(static e => e.Name.LocalName == "CompilerVisibleProperty")
                .Select(static e => e.Attribute("Include")?.Value)
                .ToArray();
            Assert.Contains("SptIl2CppDoctorCoexistenceMode", compilerVisibleProps);
        }

        var readmeEntry = Assert.Single(
            zip.Entries,
            static e => e.FullName.Replace('\\', '/').Equals("README.md", StringComparison.OrdinalIgnoreCase));
        using (var readmeStream = readmeEntry.Open())
        using (var readmeReader = new StreamReader(readmeStream))
        {
            var packedReadme = readmeReader.ReadToEnd();
            Assert.Contains("SptIl2CppDoctorCoexistenceMode", packedReadme, StringComparison.Ordinal);
            Assert.Contains("SPTushonka.Analyzers.IL2CPP", packedReadme, StringComparison.Ordinal);
        }

        var nuspecEntry = Assert.Single(zip.Entries, static e => e.FullName.EndsWith(".nuspec", StringComparison.OrdinalIgnoreCase));
        using var nuspecStream = nuspecEntry.Open();
        var nuspec = XDocument.Load(nuspecStream);

        var pkgVersion = nuspec.Descendants().FirstOrDefault(static e => e.Name.LocalName == "version")?.Value;
        Assert.Equal(expectedVersion, pkgVersion);

        var pkgIcon = nuspec.Descendants().FirstOrDefault(static e => e.Name.LocalName == "icon")?.Value;
        Assert.Equal("icon.png", pkgIcon);

        var devDep = nuspec.Descendants().FirstOrDefault(static e => e.Name.LocalName == "developmentDependency")?.Value;
        Assert.Equal("true", devDep);
        AssertExpectedReleaseNotes(nuspec, expectedVersion);
        AssertExpectedSearchMetadata(
            nuspec,
            requiredTags: ["spt", "sptushonka", "escapefromtushonka", "il2cpp", "bepinex", "bepinxdx", "harmony", "modulepatch", "classinjector", "unity6", "roslyn", "analyzer", "codefix", "static-analysis"],
            requiredDescriptionFragments: ["SPT 5.0", "BepInXDX", "CodeFixes", "SPTushonka.Analyzers.IL2CPP", "SptIl2CppDoctorCoexistenceMode"]);
        AssertZeroNonNuGetOrgDependencies(nuspec);
        Assert.DoesNotContain(nuspec.Descendants(), static e => e.Name.LocalName == "dependency");
    }

    private static void VerifyCliToolPackage(string nupkgPath, string expectedVersion)
    {
        using var zip = ZipFile.OpenRead(nupkgPath);
        var entryNames = zip.Entries.Select(static e => e.FullName.Replace('\\', '/')).ToHashSet(StringComparer.OrdinalIgnoreCase);

        Assert.Contains("tools/net10.0/any/DotnetToolSettings.xml", entryNames);
        Assert.Contains("tools/net10.0/any/SptIl2CppDoctor.Cli.dll", entryNames);
        Assert.Contains("tools/net10.0/any/SptIl2CppDoctor.Core.dll", entryNames);
        Assert.Contains("tools/net10.0/any/SptIl2CppDoctor.Analyzers.dll", entryNames);
        Assert.Contains("tools/net10.0/any/Microsoft.CodeAnalysis.CSharp.dll", entryNames);
        Assert.Contains("README.md", entryNames);
        Assert.Contains("LICENSE", entryNames);
        Assert.Contains("icon.png", entryNames);
        Assert.DoesNotContain(entryNames, static e => e.EndsWith(".resources.dll", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(entryNames, static e => e.Contains("CodeFixes", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(entryNames, static e => e.Contains("Workspaces", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(entryNames, static e => e.Contains("System.Composition", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(entryNames, static e => e.StartsWith("buildTransitive/", StringComparison.OrdinalIgnoreCase));

        var toolSettingsEntry = zip.Entries.First(static e => e.FullName.Replace('\\', '/').Equals("tools/net10.0/any/DotnetToolSettings.xml", StringComparison.OrdinalIgnoreCase));
        using (var toolStream = toolSettingsEntry.Open())
        {
            var toolXml = XDocument.Load(toolStream);
            var cmdName = toolXml.Descendants().FirstOrDefault(static e => e.Name.LocalName == "Command")?.Attribute("Name")?.Value;
            Assert.Equal("spt-il2cpp-doctor", cmdName);
        }

        var nuspecEntry = Assert.Single(zip.Entries, static e => e.FullName.EndsWith(".nuspec", StringComparison.OrdinalIgnoreCase));
        using var nuspecStream = nuspecEntry.Open();
        var nuspec = XDocument.Load(nuspecStream);

        var pkgVersion = nuspec.Descendants().FirstOrDefault(static e => e.Name.LocalName == "version")?.Value;
        Assert.Equal(expectedVersion, pkgVersion);

        var pkgIcon = nuspec.Descendants().FirstOrDefault(static e => e.Name.LocalName == "icon")?.Value;
        Assert.Equal("icon.png", pkgIcon);

        var pkgType = nuspec.Descendants().FirstOrDefault(static e => e.Name.LocalName == "packageType")?.Attribute("name")?.Value;
        Assert.Equal("DotnetTool", pkgType);
        AssertExpectedReleaseNotes(nuspec, expectedVersion);
        AssertExpectedSearchMetadata(
            nuspec,
            requiredTags: ["spt", "sptushonka", "escapefromtushonka", "il2cpp", "bepinex", "bepinxdx", "harmony", "modulepatch", "classinjector", "unity6", "cli", "dotnet-tool", "inspect", "static-analysis", "sarif"],
            requiredDescriptionFragments: ["SPT 5.0", "BepInXDX", "inspect", "SPTushonka.Analyzers.IL2CPP"]);
        AssertZeroNonNuGetOrgDependencies(nuspec);
    }

    private static void AssertExpectedReleaseNotes(XDocument nuspec, string expectedVersion)
    {
        var releaseNotes = nuspec.Descendants().FirstOrDefault(static e => e.Name.LocalName == "releaseNotes")?.Value?.Trim();
        Assert.Equal(
            $"Full release notes: https://github.com/TerribleTurtle/spt-il2cpp-doctor/releases/tag/v{expectedVersion}",
            releaseNotes);
    }

    private static void AssertExpectedSearchMetadata(
        XDocument nuspec,
        IReadOnlyList<string> requiredTags,
        IReadOnlyList<string> requiredDescriptionFragments)
    {
        var rawTags = nuspec.Descendants().FirstOrDefault(static e => e.Name.LocalName == "tags")?.Value ?? string.Empty;
        var tagSet = rawTags
            .Split([' ', ';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var tag in requiredTags)
        {
            Assert.Contains(tag, tagSet);
        }

        var description = nuspec.Descendants().FirstOrDefault(static e => e.Name.LocalName == "description")?.Value ?? string.Empty;
        Assert.InRange(description.Length, 250, 350);
        Assert.Contains("SPTushonka", description, StringComparison.Ordinal);
        Assert.Contains("IL2CPP", description, StringComparison.Ordinal);
        foreach (var fragment in requiredDescriptionFragments)
        {
            Assert.Contains(fragment, description, StringComparison.Ordinal);
        }
    }

    private static void AssertZeroNonNuGetOrgDependencies(XDocument nuspec)
    {
        foreach (var dep in nuspec.Descendants().Where(static e => e.Name.LocalName == "dependency"))
        {
            var id = dep.Attribute("id")?.Value ?? string.Empty;
            Assert.DoesNotContain(
                ForbiddenSptFeedPrefixes,
                prefix => id.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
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

    [Fact]
    public void SingleFileRawMetadataFallback_AndInformationalVersionParsing_WorkWithoutDiskBclDlls()
    {
        // 1. Informational version normalization keeps SemVer pre-release labels and strips +gitSha build metadata
        Assert.Equal(
            "0.1.0-preview",
            DoctorReport.ResolveCurrentToolVersion("0.1.0-preview+b43e933083399031fae270d9e88b70a0bb3604a3", new Version(0, 1, 0, 0)));
        Assert.Equal("0.2.0", DoctorReport.ResolveCurrentToolVersion("0.2.0", new Version(0, 1, 0, 0)));
        Assert.Equal("0.1.0", DoctorReport.ResolveCurrentToolVersion("+b43e933", new Version(0, 1, 0, 0)));
        Assert.Equal("0.0.0", DoctorReport.ResolveCurrentToolVersion(null, null));

        // 2. Simulate PublishSingleFile=true (zero on-disk BCL .dll paths in TRUSTED_PLATFORM_ASSEMBLIES)
        var inMemoryBclRefs = UnifiedEngineScanner.LoadCoreFrameworkReferences(
            trustedPlatformAssemblies: string.Empty);
        Assert.NotEmpty(inMemoryBclRefs);

        var fileNames = inMemoryBclRefs
            .OfType<PortableExecutableReference>()
            .Select(static r => r.FilePath)
            .Where(static p => !string.IsNullOrWhiteSpace(p))
            .Select(static p => Path.GetFileName(p!))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        Assert.Contains("System.Private.CoreLib.dll", fileNames);
        Assert.Contains("System.Runtime.dll", fileNames);
        Assert.Contains("netstandard.dll", fileNames);
        Assert.Contains("mscorlib.dll", fileNames);
        Assert.Contains("System.Collections.dll", fileNames);
        Assert.Contains("System.Linq.dll", fileNames);

        // 3. Compile a net10.0 syntax tree referencing both BCL APIs and a netstandard2.0 assembly using ONLY in-memory BCL refs
        var netstandardLibPath = typeof(PluginLifecycleAnalyzer).Assembly.Location;
        Assert.True(File.Exists(netstandardLibPath));

        var refs = new List<MetadataReference>(inMemoryBclRefs)
        {
            MetadataReference.CreateFromFile(netstandardLibPath),
        };

        const string sampleCode = """
            using System;
            using System.Collections.Generic;
            using System.Linq;
            using System.Threading.Tasks;
            using SptIl2CppDoctor.Analyzers;

            namespace SampleSingleFileProbe;

            public static class Probe
            {
                public static Task<int> CountValidPointersAsync(IEnumerable<IntPtr> pointers)
                {
                    var analyzerType = typeof(PluginLifecycleAnalyzer);
                    var list = pointers.Where(static p => p != IntPtr.Zero).ToList();
                    return Task.FromResult(list.Count + analyzerType.Name.Length);
                }
            }
            """;

        var tree = CSharpSyntaxTree.ParseText(sampleCode, new CSharpParseOptions(LanguageVersion.Preview));
        var compilation = CSharpCompilation.Create(
            assemblyName: "SingleFileFallbackProbe",
            syntaxTrees: [tree],
            references: refs,
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        var errors = compilation.GetDiagnostics()
            .Where(static d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
            .ToArray();

        Assert.Empty(errors);
    }
}
