using System.Diagnostics;
using System.IO.Compression;
using System.Xml.Linq;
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
            var startInfo = new ProcessStartInfo
            {
                FileName = "dotnet",
                ArgumentList = { "pack", slnPath, "-c", configuration, "--no-build", "--disable-build-servers", "-o", packOutDir },
                WorkingDirectory = repoRoot,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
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

            VerifyAnalyzerPackage(analyzerPkg);
            VerifyCliToolPackage(cliPkg);
        }
        finally
        {
            if (Directory.Exists(packOutDir))
            {
                Directory.Delete(packOutDir, recursive: true);
            }
        }
    }

    private static void VerifyAnalyzerPackage(string nupkgPath)
    {
        using var zip = ZipFile.OpenRead(nupkgPath);
        var entryNames = zip.Entries.Select(static e => e.FullName.Replace('\\', '/')).ToHashSet(StringComparer.OrdinalIgnoreCase);

        Assert.Contains("analyzers/dotnet/cs/SptIl2CppDoctor.Analyzers.dll", entryNames);
        Assert.Contains("README.md", entryNames);
        Assert.Contains("LICENSE", entryNames);
        Assert.DoesNotContain(entryNames, static e => e.StartsWith("lib/", StringComparison.OrdinalIgnoreCase));

        var nuspecEntry = Assert.Single(zip.Entries, static e => e.FullName.EndsWith(".nuspec", StringComparison.OrdinalIgnoreCase));
        using var nuspecStream = nuspecEntry.Open();
        var nuspec = XDocument.Load(nuspecStream);

        var devDep = nuspec.Descendants().FirstOrDefault(static e => e.Name.LocalName == "developmentDependency")?.Value;
        Assert.Equal("true", devDep);
        AssertZeroNonNuGetOrgDependencies(nuspec);
    }

    private static void VerifyCliToolPackage(string nupkgPath)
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

        var pkgType = nuspec.Descendants().FirstOrDefault(static e => e.Name.LocalName == "packageType")?.Attribute("name")?.Value;
        Assert.Equal("DotnetTool", pkgType);
        AssertZeroNonNuGetOrgDependencies(nuspec);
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
}
