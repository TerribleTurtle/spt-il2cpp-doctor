using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace SptIl2CppDoctor.Core.Analysis;

public static partial class ProjectHealthAnalyzer
{
    private static readonly HashSet<string> LegacySptPackageOrAssemblyNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "BepInEx",
        "BepInEx.BaseLib",
        "BepInEx.Unity.Mono",
        "spt-common",
        "spt-core",
        "spt-custom",
        "spt-debugging",
        "spt-prepatch",
        "spt-reflection",
        "spt-singleplayer",
        "SPT.Common",
        "SPT.Core",
        "SPT.Custom",
        "SPT.Debugging",
        "SPT.PrePatch",
        "SPT.Reflection",
        "SPT.SinglePlayer",
    };

    [GeneratedRegex(@"Project\s*\(\s*""[^""]+""\s*\)\s*=\s*""[^""]*""\s*,\s*""([^""]+\.csproj)""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SlnProjectLineRegex();

    internal static bool TryDiscoverProjects(
        string targetPath,
        out IReadOnlyList<DiscoveredProject> projects,
        out string workspaceBoundaryDir,
        out string? error)
    {
        projects = [];
        workspaceBoundaryDir = string.Empty;
        error = null;

        if (File.Exists(targetPath))
        {
            var fullFile = Path.GetFullPath(targetPath);
            if (fullFile.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
            {
                var projDir = Path.GetDirectoryName(fullFile)!;
                workspaceBoundaryDir = FindWorkspaceBoundary(projDir);
                projects = [BuildDiscoveredProject(fullFile, workspaceBoundaryDir)];
                return true;
            }

            if (fullFile.EndsWith(".sln", StringComparison.OrdinalIgnoreCase) ||
                fullFile.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase))
            {
                var slnDir = Path.GetDirectoryName(fullFile)!;
                workspaceBoundaryDir = FindWorkspaceBoundary(slnDir);
                return TryReadSolutionProjects(fullFile, workspaceBoundaryDir, out projects, out error);
            }

            error = $"Target file '{targetPath}' is not a .csproj, .sln, or .slnx file.";
            return false;
        }

        if (Directory.Exists(targetPath))
        {
            var fullDir = Path.GetFullPath(targetPath);
            workspaceBoundaryDir = FindWorkspaceBoundary(fullDir);
            var boundary = workspaceBoundaryDir;

            var combined = new List<DiscoveredProject>();
            var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            var slnFiles = Directory.EnumerateFiles(fullDir, "*.*", SearchOption.TopDirectoryOnly)
                .Where(static f => f.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase) ||
                                   f.EndsWith(".sln", StringComparison.OrdinalIgnoreCase))
                .OrderBy(static f => f, StringComparer.OrdinalIgnoreCase)
                .ToArray();

            foreach (var sln in slnFiles)
            {
                if (TryReadSolutionProjects(sln, boundary, out var slnProjs, out _))
                {
                    foreach (var sp in slnProjs)
                    {
                        if (seenPaths.Add(sp.CsprojPath))
                        {
                            combined.Add(sp);
                        }
                    }
                }
            }

            foreach (var csproj in EnumerateNonBuildFiles(fullDir, "*.csproj")
                         .OrderBy(static f => f, StringComparer.OrdinalIgnoreCase))
            {
                var fullCsproj = Path.GetFullPath(csproj);
                if (!seenPaths.Add(fullCsproj))
                {
                    continue;
                }

                var discoveredProj = BuildDiscoveredProject(fullCsproj, boundary, discoveryRootDir: fullDir);
                if (!discoveredProj.IsTestOrBenchmarkProject && !discoveredProj.IsStandaloneExecutableUtility)
                {
                    combined.Add(discoveredProj);
                }
            }

            if (combined.Count == 0)
            {
                error = $"Directory '{targetPath}' contains zero .sln, .slnx, or .csproj manifests.";
                return false;
            }

            // Auto-prefer SPT 5.0 (net10.0 client) projects only when coexisting with sibling 4.1 manifests
            // (preserving standalone net6.0 ports and pure 4.1 repositories).
            if (combined.Any(static p => p.IsNet10ClientProject) &&
                combined.Any(static p => p.IsLegacy41Manifest))
            {
                combined = combined.Where(static p => p.IsNet10ClientProject).ToList();
            }

            projects = combined;
            return true;
        }

        error = $"Target path does not exist: '{targetPath}'.";
        return false;
    }

    private static bool TryReadSolutionProjects(
        string solutionPath,
        string workspaceBoundaryDir,
        out IReadOnlyList<DiscoveredProject> projects,
        out string? error)
    {
        var slnDir = Path.GetDirectoryName(solutionPath)!;
        var discovered = new List<DiscoveredProject>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (solutionPath.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase))
        {
            XDocument doc;
            try
            {
                doc = LoadXmlSafe(solutionPath);
            }
            catch (XmlException ex)
            {
                projects = [];
                error = $"Malformed XML in solution '{solutionPath}': {ex.Message}";
                return false;
            }

            foreach (var el in doc.Descendants())
            {
                if (!el.Name.LocalName.Equals("Project", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var relPath = GetAttributeOrdinalIgnoreCase(el, "Path");
                if (string.IsNullOrWhiteSpace(relPath) ||
                    !relPath.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var normalizedRel = relPath.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
                var absProj = Path.GetFullPath(Path.Combine(slnDir, normalizedRel));
                if (File.Exists(absProj) && seen.Add(absProj))
                {
                    var proj = BuildDiscoveredProject(absProj, workspaceBoundaryDir, discoveryRootDir: slnDir);
                    if (!proj.IsTestOrBenchmarkProject && !proj.IsStandaloneExecutableUtility)
                    {
                        discovered.Add(proj);
                    }
                }
            }
        }
        else
        {
            var text = File.ReadAllText(solutionPath);
            foreach (Match m in SlnProjectLineRegex().Matches(text))
            {
                var relPath = m.Groups[1].Value
                    .Replace('\\', Path.DirectorySeparatorChar)
                    .Replace('/', Path.DirectorySeparatorChar);
                var absProj = Path.GetFullPath(Path.Combine(slnDir, relPath));
                if (File.Exists(absProj) && seen.Add(absProj))
                {
                    var proj = BuildDiscoveredProject(absProj, workspaceBoundaryDir, discoveryRootDir: slnDir);
                    if (!proj.IsTestOrBenchmarkProject && !proj.IsStandaloneExecutableUtility)
                    {
                        discovered.Add(proj);
                    }
                }
            }
        }

        if (discovered.Count == 0)
        {
            projects = [];
            error = $"Solution '{solutionPath}' references zero existing .csproj files.";
            return false;
        }

        projects = discovered;
        error = null;
        return true;
    }

    internal static DiscoveredProject BuildDiscoveredProject(
        string csprojPath,
        string workspaceBoundaryDir,
        string? discoveryRootDir = null)
    {
        var fullPath = Path.GetFullPath(csprojPath);
        var projDir = Path.GetDirectoryName(fullPath)!;
        var projName = Path.GetFileNameWithoutExtension(fullPath);
        var asmName = projName;
        var isDedicatedServer = false;
        var allowTestSkip = discoveryRootDir is not null;
        var isTestOrBenchmark = allowTestSkip && IsTestOrBenchmarkPath(projName, projDir, discoveryRootDir!);
        var isNet10Client = false;
        var isLegacy41Manifest = false;
        var suppressesBuildOutput = false;
        var isStandaloneExecutableUtility = false;

        try
        {
            var xmlChain = LoadProjectXmlChain(fullPath, workspaceBoundaryDir);
            var msbuildProps = CollectSimpleMsBuildProperties(xmlChain);
            var customItems = CollectSimpleMsBuildItems(xmlChain, msbuildProps);
            var centralPackageVersions = LoadCentralPackageVersions(projDir, workspaceBoundaryDir, msbuildProps);

            var isWebSdk = false;
            var hasServerRef = false;
            var hasClientRef = false;
            var hasLegacy41Refs = false;
            var hasModEcosystemRef = false;
            var hasExplicitAssemblyName = false;
            string? outputType = null;
            var tfms = new List<string>();

            foreach (var (_, doc) in xmlChain)
            {
                if (doc.Root is { } root)
                {
                    var sdk = GetAttributeOrdinalIgnoreCase(root, "Sdk");
                    if (sdk is not null && sdk.Equals("Microsoft.NET.Sdk.Web", StringComparison.OrdinalIgnoreCase))
                    {
                        isWebSdk = true;
                    }
                }

                foreach (var el in doc.Descendants())
                {
                    if (IsInsideMsBuildTarget(el))
                    {
                        continue;
                    }

                    var local = el.Name.LocalName;
                    if (local.Equals("AssemblyName", StringComparison.OrdinalIgnoreCase))
                    {
                        if (hasExplicitAssemblyName && HasMsBuildCondition(el))
                        {
                            continue;
                        }

                        var withSelfExpanded = el.Value.Trim().Replace("$(AssemblyName)", asmName, StringComparison.OrdinalIgnoreCase);
                        var val = ExpandSimpleProperties(withSelfExpanded, msbuildProps);
                        if (!string.IsNullOrWhiteSpace(val) && !val.Contains("$(", StringComparison.Ordinal))
                        {
                            asmName = val;
                            hasExplicitAssemblyName = true;
                        }
                    }
                    else if (local.Equals("OutputType", StringComparison.OrdinalIgnoreCase) && !HasMsBuildCondition(el))
                    {
                        var val = ExpandSimpleProperties(el.Value.Trim(), msbuildProps);
                        if (!string.IsNullOrWhiteSpace(val) && !val.Contains("$(", StringComparison.Ordinal))
                        {
                            outputType = val;
                        }
                    }
                    else if (local.Equals("IsTestProject", StringComparison.OrdinalIgnoreCase))
                    {
                        if (allowTestSkip)
                        {
                            var val = ExpandSimpleProperties(el.Value.Trim(), msbuildProps);
                            if (string.Equals(val, "true", StringComparison.OrdinalIgnoreCase))
                            {
                                isTestOrBenchmark = true;
                            }
                        }
                    }
                    else if (local.Equals("IncludeBuildOutput", StringComparison.OrdinalIgnoreCase))
                    {
                        var val = ExpandSimpleProperties(el.Value.Trim(), msbuildProps);
                        if (string.Equals(val, "false", StringComparison.OrdinalIgnoreCase))
                        {
                            suppressesBuildOutput = true;
                        }
                    }
                    else if (local.Equals("TargetFramework", StringComparison.OrdinalIgnoreCase) ||
                             local.Equals("TargetFrameworks", StringComparison.OrdinalIgnoreCase))
                    {
                        var expandedTfm = ExpandSimpleProperties(el.Value, msbuildProps);
                        foreach (var piece in expandedTfm.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        {
                            if (!piece.Contains("$(", StringComparison.Ordinal))
                            {
                                tfms.Add(piece);
                            }
                        }
                    }
                    else if (local.Equals("PackageReference", StringComparison.OrdinalIgnoreCase))
                    {
                        var id = (GetAttributeOrdinalIgnoreCase(el, "Include") ?? GetAttributeOrdinalIgnoreCase(el, "Update"))?.Trim();
                        if (string.IsNullOrEmpty(id))
                        {
                            continue;
                        }

                        var ver = GetAttributeOrdinalIgnoreCase(el, "Version")
                                  ?? el.Elements().FirstOrDefault(static c => c.Name.LocalName.Equals("Version", StringComparison.OrdinalIgnoreCase))?.Value;
                        if (!string.IsNullOrWhiteSpace(ver))
                        {
                            ver = ExpandSimpleProperties(ver, msbuildProps);
                        }
                        if (string.IsNullOrWhiteSpace(ver))
                        {
                            centralPackageVersions.TryGetValue(id, out ver);
                        }

                        if (allowTestSkip && IsTestOrBenchmarkPackageOrReference(id))
                        {
                            isTestOrBenchmark = true;
                        }

                        if (IsServerPackageOrReference(id) || IsServerOnlySptushonkaPackage(id))
                        {
                            hasServerRef = true;
                        }

                        if (IsDefiniteClientPackageReference(id))
                        {
                            hasClientRef = true;
                        }

                        if (IsLegacyPackageReference(id, ver?.Trim(), out _))
                        {
                            hasLegacy41Refs = true;
                        }

                        if (hasServerRef || hasClientRef || hasLegacy41Refs || IsModEcosystemReferenceIdentifier(id))
                        {
                            hasModEcosystemRef = true;
                        }
                    }
                    else if (local.Equals("Reference", StringComparison.OrdinalIgnoreCase))
                    {
                        var rawInc = GetAttributeOrdinalIgnoreCase(el, "Include") ?? GetAttributeOrdinalIgnoreCase(el, "Update");
                        var hint = el.Elements()
                            .FirstOrDefault(static c => c.Name.LocalName.Equals("HintPath", StringComparison.OrdinalIgnoreCase))
                            ?.Value.Trim();

                        if (!string.IsNullOrWhiteSpace(hint) &&
                            (hint.Contains(@"EscapeFromTarkov_Data\Managed", StringComparison.OrdinalIgnoreCase) ||
                             hint.Contains("EscapeFromTarkov_Data/Managed", StringComparison.OrdinalIgnoreCase)))
                        {
                            hasLegacy41Refs = true;
                            hasModEcosystemRef = true;
                        }

                        if (ContainsModEcosystemPathHint(rawInc) || ContainsModEcosystemPathHint(hint))
                        {
                            hasModEcosystemRef = true;
                        }

                        foreach (var refName in ExpandReferenceIncludeNames(rawInc, customItems, msbuildProps))
                        {
                            if (allowTestSkip && IsTestOrBenchmarkPackageOrReference(refName))
                            {
                                isTestOrBenchmark = true;
                            }

                            if (IsServerPackageOrReference(refName))
                            {
                                hasServerRef = true;
                            }

                            if (IsDefiniteClientAssemblyReference(refName))
                            {
                                hasClientRef = true;
                            }

                            if (IsLegacyAssemblyReference(refName, out _))
                            {
                                hasLegacy41Refs = true;
                            }

                            if (hasServerRef || hasClientRef || hasLegacy41Refs || IsModEcosystemReferenceIdentifier(refName))
                            {
                                hasModEcosystemRef = true;
                            }
                        }
                    }
                    else if (local.Equals("ProjectReference", StringComparison.OrdinalIgnoreCase))
                    {
                        var inc = GetAttributeOrdinalIgnoreCase(el, "Include");
                        if (!string.IsNullOrWhiteSpace(inc))
                        {
                            var refFile = Path.GetFileNameWithoutExtension(inc.Trim().Replace('\\', '/'));
                            if (IsIl2CppStubProjectReferenceName(refFile))
                            {
                                hasClientRef = true;
                                hasModEcosystemRef = true;
                            }
                            else if (IsModEcosystemReferenceIdentifier(refFile))
                            {
                                hasModEcosystemRef = true;
                            }
                        }
                    }
                }
            }

            isDedicatedServer = (isWebSdk || hasServerRef) && !hasClientRef;
            var targetsNet10 = tfms.Any(IsNet10TargetFramework);
            var hasLegacyPreNet6Tfm = tfms.Any(IsLegacyPreNet6TargetFramework);
            var isExecutableOutput = string.Equals(outputType, "Exe", StringComparison.OrdinalIgnoreCase) ||
                                     string.Equals(outputType, "WinExe", StringComparison.OrdinalIgnoreCase);

            isStandaloneExecutableUtility = allowTestSkip &&
                                            !isDedicatedServer &&
                                            !isTestOrBenchmark &&
                                            isExecutableOutput &&
                                            !hasModEcosystemRef;

            isNet10Client = !isDedicatedServer &&
                            !isTestOrBenchmark &&
                            !isStandaloneExecutableUtility &&
                            !suppressesBuildOutput &&
                            targetsNet10 &&
                            hasClientRef &&
                            !hasLegacy41Refs;

            isLegacy41Manifest = !isDedicatedServer &&
                                 !isTestOrBenchmark &&
                                 !isStandaloneExecutableUtility &&
                                 (hasLegacyPreNet6Tfm || hasLegacy41Refs);
        }
        catch (Exception ex) when (ex is IOException or XmlException)
        {
            // Deferred to AnalyzeSingleProject where malformed XML throws cleanly via CliRunner
        }

        return new DiscoveredProject(
            fullPath,
            projName,
            asmName,
            projDir,
            isDedicatedServer,
            isTestOrBenchmark,
            isNet10Client,
            isLegacy41Manifest,
            suppressesBuildOutput,
            isStandaloneExecutableUtility);
    }

    internal static bool IsNet10TargetFramework(string tfm) =>
        tfm.Equals("net10.0", StringComparison.OrdinalIgnoreCase) ||
        tfm.StartsWith("net10.0-", StringComparison.OrdinalIgnoreCase);

    private static bool IsLegacyPreNet6TargetFramework(string tfm) =>
        tfm.StartsWith("netstandard", StringComparison.OrdinalIgnoreCase) ||
        tfm.StartsWith("net4", StringComparison.OrdinalIgnoreCase) ||
        tfm.StartsWith("net35", StringComparison.OrdinalIgnoreCase);

    private static bool IsTestOrBenchmarkPath(string projectName, string projectDir, string discoveryRootDir)
    {
        if (IsTestOrBenchmarkIdentifier(projectName))
        {
            return true;
        }

        var relDir = Path.GetRelativePath(discoveryRootDir, projectDir);
        if (!relDir.StartsWith("..", StringComparison.Ordinal) && relDir != ".")
        {
            foreach (var seg in relDir.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries))
            {
                if (seg.Equals("test", StringComparison.OrdinalIgnoreCase) ||
                    seg.Equals("tests", StringComparison.OrdinalIgnoreCase) ||
                    seg.Equals("benchmark", StringComparison.OrdinalIgnoreCase) ||
                    seg.Equals("benchmarks", StringComparison.OrdinalIgnoreCase) ||
                    IsTestOrBenchmarkIdentifier(seg))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool IsTestOrBenchmarkIdentifier(string name) =>
        name.Equals("Test", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("Tests", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("Benchmark", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("Benchmarks", StringComparison.OrdinalIgnoreCase) ||
        name.EndsWith(".Test", StringComparison.OrdinalIgnoreCase) ||
        name.EndsWith(".Tests", StringComparison.OrdinalIgnoreCase) ||
        name.EndsWith(".UnitTests", StringComparison.OrdinalIgnoreCase) ||
        name.EndsWith(".IntegrationTests", StringComparison.OrdinalIgnoreCase) ||
        name.EndsWith(".Benchmark", StringComparison.OrdinalIgnoreCase) ||
        name.EndsWith(".Benchmarks", StringComparison.OrdinalIgnoreCase);

    private static bool IsTestOrBenchmarkPackageOrReference(string id) =>
        id.Equals("Microsoft.NET.Test.Sdk", StringComparison.OrdinalIgnoreCase) ||
        id.StartsWith("xunit", StringComparison.OrdinalIgnoreCase) ||
        id.StartsWith("nunit", StringComparison.OrdinalIgnoreCase) ||
        id.StartsWith("MSTest.", StringComparison.OrdinalIgnoreCase) ||
        id.StartsWith("BenchmarkDotNet", StringComparison.OrdinalIgnoreCase);

    internal static bool IsServerPackageOrReference(string id) =>
        id.StartsWith("SPTushonka.Server", StringComparison.OrdinalIgnoreCase) ||
        id.StartsWith("SPTarkov.Server", StringComparison.OrdinalIgnoreCase) ||
        id.Equals("SPTushonka.DI", StringComparison.OrdinalIgnoreCase) ||
        id.Equals("SPTarkov.DI", StringComparison.OrdinalIgnoreCase);

    internal static bool IsServerOnlySptushonkaPackage(string packageId) =>
        packageId.Equals("SPTushonka.Reflection", StringComparison.OrdinalIgnoreCase) ||
        packageId.Equals("SPTushonka.Common", StringComparison.OrdinalIgnoreCase) ||
        packageId.Equals("SPTushonka.DI", StringComparison.OrdinalIgnoreCase) ||
        packageId.StartsWith("SPTushonka.Server.", StringComparison.OrdinalIgnoreCase);

    private static bool IsDefiniteClientPackageReference(string id) =>
        id.StartsWith("BepInEx", StringComparison.OrdinalIgnoreCase) ||
        id.StartsWith("EscapeFromTushonka", StringComparison.OrdinalIgnoreCase) ||
        id.StartsWith("UnityEngine", StringComparison.OrdinalIgnoreCase) ||
        id.StartsWith("Il2CppInterop", StringComparison.OrdinalIgnoreCase) ||
        id.StartsWith("Assembly-CSharp", StringComparison.OrdinalIgnoreCase) ||
        id.Equals("SPTushonka.Modules", StringComparison.OrdinalIgnoreCase);

    private static bool IsDefiniteClientAssemblyReference(string shortAsmName) =>
        IsDefiniteClientPackageReference(shortAsmName) ||
        (shortAsmName.StartsWith("SPTushonka.", StringComparison.OrdinalIgnoreCase) &&
         !IsServerPackageOrReference(shortAsmName));

    private static bool IsModEcosystemReferenceIdentifier(string id) =>
        IsDefiniteClientPackageReference(id) ||
        IsServerPackageOrReference(id) ||
        LegacySptPackageOrAssemblyNames.Contains(id) ||
        id.StartsWith("SPTushonka.", StringComparison.OrdinalIgnoreCase) ||
        id.StartsWith("SPTarkov.", StringComparison.OrdinalIgnoreCase) ||
        id.StartsWith("SPT.", StringComparison.OrdinalIgnoreCase) ||
        id.StartsWith("spt-", StringComparison.OrdinalIgnoreCase) ||
        id.StartsWith("Aki.", StringComparison.OrdinalIgnoreCase) ||
        id.Equals("0Harmony", StringComparison.OrdinalIgnoreCase) ||
        id.StartsWith("HarmonyX", StringComparison.OrdinalIgnoreCase) ||
        id.StartsWith("Lib.Harmony", StringComparison.OrdinalIgnoreCase) ||
        id.StartsWith("Unity.", StringComparison.OrdinalIgnoreCase) ||
        id.StartsWith("Il2Cpp", StringComparison.OrdinalIgnoreCase) ||
        id.StartsWith("Comfort", StringComparison.OrdinalIgnoreCase) ||
        id.Equals("DissonanceVoip", StringComparison.OrdinalIgnoreCase);

    private static bool ContainsModEcosystemPathHint(string? rawValue) =>
        !string.IsNullOrWhiteSpace(rawValue) &&
        (rawValue.Contains("BepInEx", StringComparison.OrdinalIgnoreCase) ||
         rawValue.Contains("EscapeFromTarkov", StringComparison.OrdinalIgnoreCase) ||
         rawValue.Contains("SPTushonka", StringComparison.OrdinalIgnoreCase) ||
         rawValue.Contains("Il2CppInterop", StringComparison.OrdinalIgnoreCase) ||
         rawValue.Contains("0Harmony", StringComparison.OrdinalIgnoreCase) ||
         rawValue.Contains("HarmonyX", StringComparison.OrdinalIgnoreCase) ||
         rawValue.Contains("UnityEngine", StringComparison.OrdinalIgnoreCase));

    private static bool IsLegacyPackageReference(string pkgId, string? version, out string fix)
    {
        if (LegacySptPackageOrAssemblyNames.Contains(pkgId) ||
            pkgId.StartsWith("SPT.", StringComparison.OrdinalIgnoreCase) ||
            pkgId.StartsWith("spt-", StringComparison.OrdinalIgnoreCase) ||
            pkgId.StartsWith("Aki.", StringComparison.OrdinalIgnoreCase))
        {
            fix = "Replace legacy SPT 4.1 / Mono package references with 'SPTushonka.Modules' and 'BepInEx.Unity.IL2CPP' from nuget.sp-tushonka.com.";
            return true;
        }

        if (pkgId.Equals("BepInEx.Core", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(version) &&
            TryParseLeadingMajorMinor(version, out var maj, out _) &&
            maj < 6)
        {
            fix = "Upgrade Mono BepInEx 5 to 'BepInEx.Unity.IL2CPP' (6.0.0-be.*) from nuget.sp-tushonka.com.";
            return true;
        }

        if (pkgId.Equals("EscapeFromTushonka.GameLibs", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(version) &&
            TryParseLeadingMajorMinor(version, out var gmaj, out _) &&
            gmaj < 1)
        {
            fix = "Upgrade 0.16.x Mono GameLibs to 'EscapeFromTushonka.GameLibs' 1.3.5.1-* (net10.0) from nuget.sp-tushonka.com.";
            return true;
        }

        fix = string.Empty;
        return false;
    }

    private static bool IsLegacyAssemblyReference(string shortAsmName, out string fix)
    {
        if (LegacySptPackageOrAssemblyNames.Contains(shortAsmName) ||
            shortAsmName.StartsWith("SPT.", StringComparison.OrdinalIgnoreCase) ||
            shortAsmName.StartsWith("spt-", StringComparison.OrdinalIgnoreCase) ||
            shortAsmName.StartsWith("Aki.", StringComparison.OrdinalIgnoreCase))
        {
            fix = $"Replace legacy '{shortAsmName}' assembly reference with 'SPTushonka.Modules' / 'BepInEx.Unity.IL2CPP' (net10.0).";
            return true;
        }

        fix = string.Empty;
        return false;
    }
}
