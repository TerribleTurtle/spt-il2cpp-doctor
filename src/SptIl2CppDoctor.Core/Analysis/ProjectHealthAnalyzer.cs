using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using SptIl2CppDoctor.Core.Metadata;
using SptIl2CppDoctor.Core.Models;
using DoctorSeverity = SptIl2CppDoctor.Core.Models.DiagnosticSeverity;

namespace SptIl2CppDoctor.Core.Analysis;

public static partial class ProjectHealthAnalyzer
{
    private const string SptFeedHost = "nuget.sp-tushonka.com";

    private static readonly EnumerationOptions TopDirectoryCaseInsensitive = new()
    {
        MatchCasing = MatchCasing.CaseInsensitive,
        RecurseSubdirectories = false,
        AttributesToSkip = FileAttributes.None,
        IgnoreInaccessible = false,
    };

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

    [GeneratedRegex(@"(?:^|[^A-Za-z0-9_])(com\.(?:spt|aki)\.[A-Za-z0-9_.-]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LegacyGuidRegex();

    [GeneratedRegex(@"(?:^|[\\/""'\s])(SPT_Data|Aki_Data)(?:$|[\\/""'\s])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LegacyDataPathRegex();

    internal sealed record DiscoveredProject(
        string CsprojPath,
        string ProjectName,
        string AssemblyName,
        string ProjectDirectory,
        bool IsDedicatedServerMod,
        bool IsTestOrBenchmarkProject = false,
        bool IsNet10ClientProject = false,
        bool IsLegacy41Manifest = false,
        bool SuppressesBuildOutput = false,
        bool IsStandaloneExecutableUtility = false);

    public static DoctorReport Analyze(string targetPath, string? spt5Dir = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetPath);

        if (!TryDiscoverProjects(targetPath, out var projects, out var workspaceBoundaryDir, out var error))
        {
            throw new IOException(error ?? $"Unable to resolve project manifest(s) from '{targetPath}'.");
        }

        return AnalyzeDiscoveredProjects(projects, workspaceBoundaryDir, spt5Dir);
    }

    internal static DoctorReport AnalyzeDiscoveredProjects(
        IReadOnlyList<DiscoveredProject> projects,
        string workspaceBoundaryDir,
        string? spt5Dir)
    {
        var expectedSptVersion = ResolveExpectedSptMajorMinor(spt5Dir);
        var (capabilities, upstreamBaseline) = ResolveSpt5Context(spt5Dir);
        var diagnostics = new List<DoctorDiagnostic>();

        var isSelfBuildingSptushonkaModules = projects.Any(
            static p => p.AssemblyName.StartsWith("SPTushonka.", StringComparison.OrdinalIgnoreCase) ||
                        p.ProjectName.StartsWith("SPTushonka.", StringComparison.OrdinalIgnoreCase));

        var auditedNuGetIssues = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var proj in projects)
        {
            AnalyzeSingleProject(
                proj,
                workspaceBoundaryDir,
                expectedSptVersion,
                isSelfBuildingSptushonkaModules,
                auditedNuGetIssues,
                diagnostics);
        }

        return new DoctorReport(
            Command: "check-project",
            ScannedAssemblies: projects.Select(static p => p.CsprojPath).ToArray(),
            Capabilities: capabilities,
            PatchResolution: null,
            Diagnostics: diagnostics,
            UpstreamBaseline: upstreamBaseline);
    }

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
                        var val = ExpandSimpleProperties(el.Value.Trim(), msbuildProps);
                        if (!string.IsNullOrWhiteSpace(val) && !val.Contains("$(", StringComparison.Ordinal))
                        {
                            asmName = val;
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

    private static void AnalyzeSingleProject(
        DiscoveredProject project,
        string workspaceBoundaryDir,
        (int Major, int Minor) expectedSptVersion,
        bool isSelfBuildingSptushonkaModules,
        HashSet<string> auditedNuGetIssues,
        List<DoctorDiagnostic> diagnostics)
    {
        if (project.IsDedicatedServerMod || project.IsTestOrBenchmarkProject || project.IsStandaloneExecutableUtility)
        {
            return;
        }

        List<(string Path, XDocument Doc)> xmlChain;
        try
        {
            xmlChain = LoadProjectXmlChain(project.CsprojPath, workspaceBoundaryDir);
        }
        catch (XmlException ex)
        {
            throw new InvalidDataException($"Invalid XML in '{project.CsprojPath}': {ex.Message}", ex);
        }

        var msbuildProps = CollectSimpleMsBuildProperties(xmlChain);
        var customItems = CollectSimpleMsBuildItems(xmlChain, msbuildProps);
        var centralPackageVersions = LoadCentralPackageVersions(project.ProjectDirectory, workspaceBoundaryDir, msbuildProps);

        var tfms = new List<(string Tfm, string FilePath, int? Line, int? Column)>();
        var packageRefs = new List<(string Id, string? Version, string FilePath, int? Line, int? Column)>();
        var assemblyRefs = new List<(string Name, string? HintPath, string FilePath, int? Line, int? Column, int? HintLine, int? HintColumn)>();
        var compileDirectives = new List<(string? RawInclude, string? RawExclude, string? RawRemove, string XmlDirectory)>();
        var unconditionalDefines = new List<string> { "TRACE", "RELEASE" };
        var enableDefaultCompileItems = true;
        XDocument? csprojDoc = null;

        foreach (var (xmlPath, doc) in xmlChain)
        {
            if (string.Equals(xmlPath, project.CsprojPath, StringComparison.OrdinalIgnoreCase))
            {
                csprojDoc = doc;
            }

            var xmlDir = Path.GetDirectoryName(xmlPath)!;
            foreach (var el in doc.Descendants())
            {
                if (IsInsideMsBuildTarget(el))
                {
                    continue;
                }

                var (elLine, elCol) = GetXmlLocation(el);
                var local = el.Name.LocalName;
                if (local.Equals("TargetFramework", StringComparison.OrdinalIgnoreCase) ||
                    local.Equals("TargetFrameworks", StringComparison.OrdinalIgnoreCase))
                {
                    var expandedTfm = ExpandSimpleProperties(el.Value, msbuildProps);
                    foreach (var piece in expandedTfm.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        if (!piece.Contains("$(", StringComparison.Ordinal))
                        {
                            tfms.Add((piece, xmlPath, elLine, elCol));
                        }
                    }
                }
                else if (local.Equals("EnableDefaultCompileItems", StringComparison.OrdinalIgnoreCase))
                {
                    var val = ExpandSimpleProperties(el.Value.Trim(), msbuildProps);
                    if (bool.TryParse(val, out var parsedDefault))
                    {
                        enableDefaultCompileItems = parsedDefault;
                    }
                }
                else if (local.Equals("DefineConstants", StringComparison.OrdinalIgnoreCase) && !HasMsBuildCondition(el))
                {
                    AppendUnconditionalDefineConstants(el.Value, msbuildProps, unconditionalDefines);
                }
                else if (local.Equals("PackageReference", StringComparison.OrdinalIgnoreCase))
                {
                    var id = GetAttributeOrdinalIgnoreCase(el, "Include") ?? GetAttributeOrdinalIgnoreCase(el, "Update");
                    if (!string.IsNullOrWhiteSpace(id))
                    {
                        var ver = GetAttributeOrdinalIgnoreCase(el, "Version")
                                  ?? el.Elements().FirstOrDefault(static c => c.Name.LocalName.Equals("Version", StringComparison.OrdinalIgnoreCase))?.Value;
                        if (!string.IsNullOrWhiteSpace(ver))
                        {
                            ver = ExpandSimpleProperties(ver, msbuildProps);
                        }
                        if (string.IsNullOrWhiteSpace(ver))
                        {
                            centralPackageVersions.TryGetValue(id.Trim(), out ver);
                        }
                        packageRefs.Add((id.Trim(), ver?.Trim(), xmlPath, elLine, elCol));
                    }
                }
                else if (local.Equals("Reference", StringComparison.OrdinalIgnoreCase))
                {
                    var inc = GetAttributeOrdinalIgnoreCase(el, "Include");
                    var hintEl = el.Elements()
                        .FirstOrDefault(static c => c.Name.LocalName.Equals("HintPath", StringComparison.OrdinalIgnoreCase));
                    var hint = hintEl?.Value.Trim();
                    var (hintLine, hintCol) = GetXmlLocation(hintEl);
                    foreach (var shortAsm in ExpandReferenceIncludeNames(inc, customItems, msbuildProps))
                    {
                        assemblyRefs.Add((shortAsm, hint, xmlPath, elLine, elCol, hintLine, hintCol));
                    }
                }
                else if (local.Equals("Compile", StringComparison.OrdinalIgnoreCase))
                {
                    var inc = GetAttributeOrdinalIgnoreCase(el, "Include");
                    var exc = GetAttributeOrdinalIgnoreCase(el, "Exclude");
                    var rem = GetAttributeOrdinalIgnoreCase(el, "Remove");
                    if (!string.IsNullOrWhiteSpace(inc) || !string.IsNullOrWhiteSpace(rem))
                    {
                        compileDirectives.Add((inc, exc, rem, xmlDir));
                    }
                }
            }
        }

        var firstPropGroup = csprojDoc?.Descendants()
            .FirstOrDefault(static e => e.Name.LocalName.Equals("PropertyGroup", StringComparison.OrdinalIgnoreCase) && !IsInsideMsBuildTarget(e));
        var (csprojFallbackLine, csprojFallbackCol) = GetXmlLocation(firstPropGroup ?? csprojDoc?.Root);
        var (csprojRootLine, csprojRootCol) = GetXmlLocation(csprojDoc?.Root);

        // 1. TargetFramework check (net10.0 required for SPT 5.0 CoreCLR 10)
        var hasInvalidTfm = false;
        if (tfms.Count == 0)
        {
            hasInvalidTfm = true;
            diagnostics.Add(new DoctorDiagnostic(
                RuleId: RuleIds.TargetFrameworkMismatch,
                Severity: DoctorSeverity.Error,
                Certainty: DiagnosticCertainty.ConfirmedTrap,
                Message: $"Project '{project.ProjectName}' does not declare <TargetFramework>net10.0</TargetFramework>.",
                RecommendedFix: "Set <TargetFramework>net10.0</TargetFramework> in your .csproj or imported Build.props.",
                AssemblyName: project.ProjectName,
                AssemblyPath: null,
                SourceType: "PropertyGroup",
                SourceMember: "TargetFramework",
                TargetAssembly: null,
                TargetType: null,
                TargetMember: null,
                FilePath: project.CsprojPath,
                Line: csprojFallbackLine,
                Column: csprojFallbackCol));
        }
        else
        {
            var badTfms = tfms
                .Where(static t => !IsNet10TargetFramework(t.Tfm))
                .ToList();
            if (badTfms.Count > 0)
            {
                hasInvalidTfm = true;
                var listed = string.Join(", ", badTfms.Select(static b => b.Tfm).Distinct(StringComparer.OrdinalIgnoreCase));
                diagnostics.Add(new DoctorDiagnostic(
                    RuleId: RuleIds.TargetFrameworkMismatch,
                    Severity: DoctorSeverity.Error,
                    Certainty: DiagnosticCertainty.ConfirmedTrap,
                    Message: $"Project '{project.ProjectName}' targets '{listed}'; SPT 5.0 runs on CoreCLR 10 and requires 'net10.0'.",
                    RecommendedFix: "Replace legacy netstandard2.1/net472 TargetFramework with <TargetFramework>net10.0</TargetFramework>.",
                    AssemblyName: project.ProjectName,
                    AssemblyPath: null,
                    SourceType: "PropertyGroup",
                    SourceMember: "TargetFramework",
                    TargetAssembly: null,
                    TargetType: null,
                    TargetMember: null,
                    FilePath: badTfms[0].FilePath,
                    Line: badTfms[0].Line,
                    Column: badTfms[0].Column));
            }
        }

        // 2. Server package trap, Legacy package/assembly refs, and SPTushonka.PrePatch Major.Minor dependency gate
        var reportedLegacyItems = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (pkgId, pkgVersion, pkgXmlPath, pkgLine, pkgCol) in packageRefs)
        {
            if (IsServerOnlySptushonkaPackage(pkgId))
            {
                var detailMessage = pkgId.Equals("SPTushonka.Reflection", StringComparison.OrdinalIgnoreCase)
                    ? $"Client project '{project.ProjectName}' references server-only NuGet package 'SPTushonka.Reflection', which packs server-only 'SPTarkov.Reflection.dll'."
                    : $"Client project '{project.ProjectName}' references server-only NuGet package '{pkgId}' (hosted on nuget.org and mirrored on nuget.sp-tushonka.com); client mods must use 'SPTushonka.Modules'.";

                diagnostics.Add(new DoctorDiagnostic(
                    RuleId: RuleIds.ServerPackageTrap,
                    Severity: DoctorSeverity.Error,
                    Certainty: DiagnosticCertainty.ConfirmedTrap,
                    Message: detailMessage,
                    RecommendedFix: $"Replace <PackageReference Include=\"{pkgId}\"> with <PackageReference Include=\"SPTushonka.Modules\" Version=\"5.0.0-pre.*\" /> mapped to nuget.sp-tushonka.com.",
                    AssemblyName: project.ProjectName,
                    AssemblyPath: null,
                    SourceType: "PackageReference",
                    SourceMember: pkgId,
                    TargetAssembly: "SPTushonka.Modules",
                    TargetType: null,
                    TargetMember: null,
                    FilePath: pkgXmlPath,
                    Line: pkgLine,
                    Column: pkgCol));
                continue;
            }

            if (pkgId.StartsWith("SPTarkov.", StringComparison.OrdinalIgnoreCase))
            {
                diagnostics.Add(new DoctorDiagnostic(
                    RuleId: RuleIds.ServerPackageTrap,
                    Severity: DoctorSeverity.Error,
                    Certainty: DiagnosticCertainty.ConfirmedTrap,
                    Message: $"Client project '{project.ProjectName}' references server-only package '{pkgId}'.",
                    RecommendedFix: "Remove server-only SPTarkov.* package references from client plugin projects; use 'SPTushonka.Modules' instead.",
                    AssemblyName: project.ProjectName,
                    AssemblyPath: null,
                    SourceType: "PackageReference",
                    SourceMember: pkgId,
                    TargetAssembly: "SPTushonka.Modules",
                    TargetType: null,
                    TargetMember: null,
                    FilePath: pkgXmlPath,
                    Line: pkgLine,
                    Column: pkgCol));
                continue;
            }

            if (IsLegacyPackageReference(pkgId, pkgVersion, out var legacyPkgFix) && reportedLegacyItems.Add($"pkg:{pkgId}"))
            {
                diagnostics.Add(new DoctorDiagnostic(
                    RuleId: RuleIds.LegacyFramework,
                    Severity: DoctorSeverity.Error,
                    Certainty: DiagnosticCertainty.ApiDiffHandoff,
                    Message: $"Project '{project.ProjectName}' references legacy SPT 4.1 / Mono package '{pkgId}'{(string.IsNullOrEmpty(pkgVersion) ? string.Empty : $" ({pkgVersion})")}.",
                    RecommendedFix: legacyPkgFix,
                    AssemblyName: project.ProjectName,
                    AssemblyPath: null,
                    SourceType: "PackageReference",
                    SourceMember: pkgId,
                    TargetAssembly: pkgId,
                    TargetType: null,
                    TargetMember: null,
                    FilePath: pkgXmlPath,
                    Line: pkgLine,
                    Column: pkgCol));
                continue;
            }

            if (pkgId.StartsWith("SPTushonka.", StringComparison.OrdinalIgnoreCase) &&
                !pkgId.StartsWith("SPTushonka.Analyzers.", StringComparison.OrdinalIgnoreCase))
            {
                CheckPrePatchMajorMinorGate(project, pkgId, pkgVersion, pkgXmlPath, pkgLine, pkgCol, expectedSptVersion, diagnostics);
            }
        }

        foreach (var (refName, hintPath, refXmlPath, refLine, refCol, hintLine, hintCol) in assemblyRefs)
        {
            if (refName.StartsWith("SPTarkov.", StringComparison.OrdinalIgnoreCase) && reportedLegacyItems.Add($"ref:{refName}"))
            {
                diagnostics.Add(new DoctorDiagnostic(
                    RuleId: RuleIds.ServerPackageTrap,
                    Severity: DoctorSeverity.Error,
                    Certainty: DiagnosticCertainty.ConfirmedTrap,
                    Message: $"Client project '{project.ProjectName}' references server-only assembly '{refName}'.",
                    RecommendedFix: "Reference client 'SPTushonka.Modules' instead of server 'SPTarkov.*' assemblies.",
                    AssemblyName: project.ProjectName,
                    AssemblyPath: null,
                    SourceType: "Reference",
                    SourceMember: refName,
                    TargetAssembly: refName,
                    TargetType: null,
                    TargetMember: null,
                    FilePath: refXmlPath,
                    Line: refLine,
                    Column: refCol));
                continue;
            }

            if (IsLegacyAssemblyReference(refName, out var legacyAsmFix) && reportedLegacyItems.Add($"ref:{refName}"))
            {
                diagnostics.Add(new DoctorDiagnostic(
                    RuleId: RuleIds.LegacyFramework,
                    Severity: DoctorSeverity.Error,
                    Certainty: DiagnosticCertainty.ApiDiffHandoff,
                    Message: $"Project '{project.ProjectName}' references legacy SPT 4.1 / Mono assembly '{refName}'.",
                    RecommendedFix: legacyAsmFix,
                    AssemblyName: project.ProjectName,
                    AssemblyPath: null,
                    SourceType: "Reference",
                    SourceMember: refName,
                    TargetAssembly: refName,
                    TargetType: null,
                    TargetMember: null,
                    FilePath: refXmlPath,
                    Line: refLine,
                    Column: refCol));
            }

            if (!string.IsNullOrWhiteSpace(hintPath) &&
                (hintPath.Contains(@"EscapeFromTarkov_Data\Managed", StringComparison.OrdinalIgnoreCase) ||
                 hintPath.Contains("EscapeFromTarkov_Data/Managed", StringComparison.OrdinalIgnoreCase)) &&
                reportedLegacyItems.Add($"managed_hint:{refName}"))
            {
                diagnostics.Add(new DoctorDiagnostic(
                    RuleId: RuleIds.LegacyFramework,
                    Severity: DoctorSeverity.Error,
                    Certainty: DiagnosticCertainty.ApiDiffHandoff,
                    Message: $"Reference '{refName}' points to Mono 'EscapeFromTarkov_Data/Managed' ('{hintPath}'), which does not exist in SPT 5.0 IL2CPP.",
                    RecommendedFix: "Reference 'EscapeFromTushonka.GameLibs' from nuget.sp-tushonka.com or 'BepInEx/interop' assemblies.",
                    AssemblyName: project.ProjectName,
                    AssemblyPath: null,
                    SourceType: "Reference",
                    SourceMember: refName,
                    TargetAssembly: refName,
                    TargetType: null,
                    TargetMember: null,
                    FilePath: refXmlPath,
                    Line: hintLine ?? refLine,
                    Column: hintLine.HasValue ? hintCol : refCol));
            }
        }

        // 3. nuget.config & packageSourceMapping wildcard audit
        AuditNuGetConfiguration(
            project,
            workspaceBoundaryDir,
            packageRefs,
            assemblyRefs,
            hasInvalidTfm,
            reportedLegacyItems.Count > 0,
            isSelfBuildingSptushonkaModules,
            csprojRootLine,
            csprojRootCol,
            auditedNuGetIssues,
            diagnostics);

        // 4. Scan XML values & active C# string literals (respecting DefineConstants, ignoring comments and child-.csproj folders!)
        var csFiles = CollectProjectCSharpFiles(
            project.ProjectDirectory,
            enableDefaultCompileItems,
            compileDirectives,
            workspaceBoundaryDir,
            msbuildProps);
        var preprocessorSymbols = BuildEffectivePreprocessorSymbols(
            unconditionalDefines,
            tfms.Select(static t => t.Tfm).ToArray());
        ScanProjectXmlAndSourceLiterals(project, xmlChain, csFiles, preprocessorSymbols, diagnostics);
    }

    private static void AuditNuGetConfiguration(
        DiscoveredProject project,
        string workspaceBoundaryDir,
        List<(string Id, string? Version, string FilePath, int? Line, int? Column)> packageRefs,
        List<(string Name, string? HintPath, string FilePath, int? Line, int? Column, int? HintLine, int? HintColumn)> assemblyRefs,
        bool hasInvalidTfm,
        bool hasLegacyRefs,
        bool isSelfBuildingSptushonkaModules,
        int? csprojRootLine,
        int? csprojRootCol,
        HashSet<string> auditedNuGetIssues,
        List<DoctorDiagnostic> diagnostics)
    {
        var configChain = DiscoverNuGetConfigChain(project.ProjectDirectory, workspaceBoundaryDir);

        var usesSptEcosystemPackages = packageRefs.Any(static p =>
            p.Id.StartsWith("SPTushonka.", StringComparison.OrdinalIgnoreCase) ||
            p.Id.StartsWith("EscapeFromTushonka.", StringComparison.OrdinalIgnoreCase) ||
            p.Id.StartsWith("BepInEx.", StringComparison.OrdinalIgnoreCase) ||
            p.Id.StartsWith("Il2CppInterop.", StringComparison.OrdinalIgnoreCase) ||
            p.Id.StartsWith("UnityEngine.", StringComparison.OrdinalIgnoreCase));

        var usesDirect50HintPathsOnly = !usesSptEcosystemPackages &&
            !hasInvalidTfm &&
            !hasLegacyRefs &&
            assemblyRefs.Any(static r =>
                r.Name.Equals("BepInEx.Unity.IL2CPP", StringComparison.OrdinalIgnoreCase) ||
                r.Name.StartsWith("SPTushonka.", StringComparison.OrdinalIgnoreCase) ||
                r.Name.StartsWith("Il2CppInterop.", StringComparison.OrdinalIgnoreCase));

        if (configChain.Count == 0)
        {
            if (usesDirect50HintPathsOnly)
            {
                return;
            }

            if (usesSptEcosystemPackages || hasInvalidTfm || hasLegacyRefs)
            {
                diagnostics.Add(new DoctorDiagnostic(
                    RuleId: RuleIds.NuGetSourceMapping,
                    Severity: DoctorSeverity.Warning,
                    Certainty: DiagnosticCertainty.ConfirmedTrap,
                    Message: $"No nuget.config found for '{project.ProjectName}'; SPT 5.0 packages require 'https://{SptFeedHost}/v3/index.json' with <packageSourceMapping> to prevent nuget.bepinex.dev shadowing.",
                    RecommendedFix: "Add a nuget.config mapping BepInEx.*, Il2CppInterop.*, UnityEngine.Modules.IL2CPP, EscapeFromTushonka.*, and SPTushonka.* to nuget.sp-tushonka.com.",
                    AssemblyName: project.ProjectName,
                    AssemblyPath: null,
                    SourceType: "nuget.config",
                    SourceMember: "packageSourceMapping",
                    TargetAssembly: null,
                    TargetType: null,
                    TargetMember: null,
                    FilePath: project.CsprojPath,
                    Line: csprojRootLine,
                    Column: csprojRootCol));
            }
            return;
        }

        var leafConfigPath = configChain[^1];
        var requireSptushonkaModulesMapping =
            !isSelfBuildingSptushonkaModules ||
            packageRefs.Any(static p => p.Id.StartsWith("SPTushonka.", StringComparison.OrdinalIgnoreCase) &&
                                        !IsServerOnlySptushonkaPackage(p.Id));

        var merged = ParseMergedNuGetConfig(configChain);
        if (merged.ActiveSptFeedKeys.Length == 0)
        {
            if (auditedNuGetIssues.Add($"{leafConfigPath}|missing_feed"))
            {
                diagnostics.Add(new DoctorDiagnostic(
                    RuleId: RuleIds.NuGetSourceMapping,
                    Severity: DoctorSeverity.Warning,
                    Certainty: DiagnosticCertainty.ConfirmedTrap,
                    Message: $"nuget.config '{leafConfigPath}' does not have an active <packageSources> feed pointing to '{SptFeedHost}'.",
                    RecommendedFix: $"Add <add key=\"SP-Tushonka\" value=\"https://{SptFeedHost}/v3/index.json\" /> and map SPT 5.0 package prefixes in <packageSourceMapping>.",
                    AssemblyName: project.ProjectName,
                    AssemblyPath: null,
                    SourceType: "nuget.config",
                    SourceMember: "packageSources",
                    TargetAssembly: null,
                    TargetType: null,
                    TargetMember: null,
                    FilePath: leafConfigPath,
                    Line: merged.LeafPackageSourcesLine ?? merged.LeafRootLine,
                    Column: merged.LeafPackageSourcesLine.HasValue ? merged.LeafPackageSourcesColumn : merged.LeafRootColumn));
            }
            return;
        }

        if (merged.SourceMappings.Count == 0)
        {
            if (auditedNuGetIssues.Add($"{leafConfigPath}|missing_mapping"))
            {
                diagnostics.Add(new DoctorDiagnostic(
                    RuleId: RuleIds.NuGetSourceMapping,
                    Severity: DoctorSeverity.Warning,
                    Certainty: DiagnosticCertainty.ConfirmedTrap,
                    Message: $"nuget.config '{leafConfigPath}' omits <packageSourceMapping>; higher bleeding-edge BepInEx/Il2CppInterop builds from nuget.bepinex.dev can shadow SPT 5.0 packages.",
                    RecommendedFix: "Add <packageSourceMapping> routing BepInEx.*, Il2CppInterop.*, UnityEngine.Modules.IL2CPP, EscapeFromTushonka.*, and SPTushonka.* exclusively to SP-Tushonka.",
                    AssemblyName: project.ProjectName,
                    AssemblyPath: null,
                    SourceType: "nuget.config",
                    SourceMember: "packageSourceMapping",
                    TargetAssembly: null,
                    TargetType: null,
                    TargetMember: null,
                    FilePath: leafConfigPath,
                    Line: merged.LeafRootLine,
                    Column: merged.LeafRootColumn));
            }
            return;
        }

        // Probe required SPT 5.0 package IDs + project-specific PackageReferences using NuGet's exact specificity precedence
        var probeIds = new List<string>
        {
            "BepInEx.Unity.IL2CPP",
            "Il2CppInterop.Runtime",
            "Il2CppInterop.HarmonySupport",
            "Il2CppInterop.Common",
            "UnityEngine.Modules.IL2CPP",
            "EscapeFromTushonka.GameLibs",
        };

        if (requireSptushonkaModulesMapping)
        {
            probeIds.Add("SPTushonka.Modules");
        }

        if (packageRefs.Any(static p => p.Id.Equals("EscapeFromTushonka.GameLibs", StringComparison.OrdinalIgnoreCase)))
        {
            probeIds.Add("SPTushonka.Analyzers.IL2CPP");
        }

        foreach (var (pkgId, _, _, _, _) in packageRefs)
        {
            if (!IsServerOnlySptushonkaPackage(pkgId) &&
                (pkgId.StartsWith("SPTushonka.", StringComparison.OrdinalIgnoreCase) ||
                 pkgId.StartsWith("EscapeFromTushonka.", StringComparison.OrdinalIgnoreCase) ||
                 pkgId.StartsWith("Il2CppInterop.", StringComparison.OrdinalIgnoreCase) ||
                 pkgId.Equals("BepInEx.Unity.IL2CPP", StringComparison.OrdinalIgnoreCase) ||
                 pkgId.Equals("UnityEngine.Modules.IL2CPP", StringComparison.OrdinalIgnoreCase)) &&
                !probeIds.Contains(pkgId, StringComparer.OrdinalIgnoreCase))
            {
                probeIds.Add(pkgId);
            }
        }

        var unmappedOrShadowed = new List<string>();
        foreach (var probeId in probeIds)
        {
            if (!merged.IsExclusivelyMappedToSptFeed(probeId) &&
                auditedNuGetIssues.Add($"{leafConfigPath}|pkg:{probeId}"))
            {
                unmappedOrShadowed.Add(probeId);
            }
        }

        if (unmappedOrShadowed.Count > 0)
        {
            diagnostics.Add(new DoctorDiagnostic(
                RuleId: RuleIds.NuGetSourceMapping,
                Severity: DoctorSeverity.Warning,
                Certainty: DiagnosticCertainty.ConfirmedTrap,
                Message: $"nuget.config '<packageSourceMapping>' does not route [{string.Join(", ", unmappedOrShadowed)}] exclusively to '{SptFeedHost}' (unmapped or shadowed by another source pattern).",
                RecommendedFix: "Map BepInEx.* (or BepInEx.Unity.IL2CPP), Il2CppInterop.*, UnityEngine.Modules.IL2CPP, EscapeFromTushonka.*, and SPTushonka.* exclusively to your nuget.sp-tushonka.com source.",
                AssemblyName: project.ProjectName,
                AssemblyPath: null,
                SourceType: "nuget.config",
                SourceMember: "packageSourceMapping",
                TargetAssembly: null,
                TargetType: null,
                TargetMember: null,
                FilePath: leafConfigPath,
                Line: merged.LeafPackageSourceMappingLine ?? merged.LeafRootLine,
                Column: merged.LeafPackageSourceMappingLine.HasValue ? merged.LeafPackageSourceMappingColumn : merged.LeafRootColumn));
        }
    }

    private static void CheckPrePatchMajorMinorGate(
        DiscoveredProject project,
        string packageId,
        string? versionExpr,
        string xmlPath,
        int? xmlLine,
        int? xmlCol,
        (int Major, int Minor) expectedSptVersion,
        List<DoctorDiagnostic> diagnostics)
    {
        if (string.IsNullOrWhiteSpace(versionExpr))
        {
            diagnostics.Add(new DoctorDiagnostic(
                RuleId: RuleIds.PrePatchVersionGate,
                Severity: DoctorSeverity.Error,
                Certainty: DiagnosticCertainty.ConfirmedTrap,
                Message: $"PackageReference '{packageId}' omits a Version pinned to SPT {expectedSptVersion.Major}.{expectedSptVersion.Minor}; SPTushonka.PrePatch aborts game startup on Major.Minor mismatch.",
                RecommendedFix: $"Pin Version=\"{expectedSptVersion.Major}.{expectedSptVersion.Minor}.0-pre.*\" (or \"{expectedSptVersion.Major}.{expectedSptVersion.Minor}.*\").",
                AssemblyName: project.ProjectName,
                AssemblyPath: null,
                SourceType: "PackageReference",
                SourceMember: packageId,
                TargetAssembly: packageId,
                TargetType: null,
                TargetMember: null,
                FilePath: xmlPath,
                Line: xmlLine,
                Column: xmlCol));
            return;
        }

        if (!IsValidPrePatchMajorMinorExpr(versionExpr, expectedSptVersion.Major, expectedSptVersion.Minor, out var failureReason))
        {
            diagnostics.Add(new DoctorDiagnostic(
                RuleId: RuleIds.PrePatchVersionGate,
                Severity: DoctorSeverity.Error,
                Certainty: DiagnosticCertainty.ConfirmedTrap,
                Message: $"PackageReference '{packageId}' Version '{versionExpr}' {failureReason}; SPTushonka.PrePatch calls Environment.Exit(1) when Major.Minor != {expectedSptVersion.Major}.{expectedSptVersion.Minor}.",
                RecommendedFix: $"Constrain '{packageId}' to SPT {expectedSptVersion.Major}.{expectedSptVersion.Minor} (e.g., Version=\"{expectedSptVersion.Major}.{expectedSptVersion.Minor}.0-pre.*\" or \"[{expectedSptVersion.Major}.{expectedSptVersion.Minor}.0, {expectedSptVersion.Major}.{expectedSptVersion.Minor + 1}.0)\").",
                AssemblyName: project.ProjectName,
                AssemblyPath: null,
                SourceType: "PackageReference",
                SourceMember: packageId,
                TargetAssembly: packageId,
                TargetType: null,
                TargetMember: null,
                FilePath: xmlPath,
                Line: xmlLine,
                Column: xmlCol));
        }
    }

    private static bool IsValidPrePatchMajorMinorExpr(
        string rawVersion,
        int expectedMajor,
        int expectedMinor,
        out string failureReason)
    {
        failureReason = string.Empty;
        var trimmed = rawVersion.Trim();

        // NuGet interval notation: [min, max) or (min, max]
        if (trimmed.StartsWith('[') || trimmed.StartsWith('('))
        {
            if (!trimmed.EndsWith(']') && !trimmed.EndsWith(')'))
            {
                failureReason = "is not a valid NuGet version range";
                return false;
            }

            var exclusiveUpper = trimmed.EndsWith(')');
            var inner = trimmed[1..^1];
            var parts = inner.Split(',', StringSplitOptions.TrimEntries);

            // Exact NuGet version bracket pin: [5.0.0] or [5.0.0-pre.1]
            if (trimmed.StartsWith('[') && !exclusiveUpper && parts.Length == 1 && !string.IsNullOrEmpty(parts[0]))
            {
                if (!TryParseLeadingMajorMinor(parts[0], out var exactMaj, out var exactMin))
                {
                    failureReason = $"leaves Major.Minor floating instead of {expectedMajor}.{expectedMinor}";
                    return false;
                }

                if (exactMaj != expectedMajor || exactMin != expectedMinor)
                {
                    failureReason = $"targets {exactMaj}.{exactMin} instead of {expectedMajor}.{expectedMinor}";
                    return false;
                }

                return true;
            }

            if (parts.Length != 2 || string.IsNullOrEmpty(parts[0]))
            {
                failureReason = $"does not lock Major.Minor to {expectedMajor}.{expectedMinor}";
                return false;
            }

            if (!TryParseLeadingMajorMinor(parts[0], out var minMaj, out var minMin) ||
                minMaj != expectedMajor ||
                minMin != expectedMinor)
            {
                failureReason = $"targets lower bound '{parts[0]}' instead of {expectedMajor}.{expectedMinor}";
                return false;
            }

            if (string.IsNullOrEmpty(parts[1]))
            {
                failureReason = $"leaves upper Minor version unbounded above {expectedMajor}.{expectedMinor}";
                return false;
            }

            if (!TryParseLeadingMajorMinor(parts[1], out var maxMaj, out var maxMin))
            {
                failureReason = $"has unpinned upper bound '{parts[1]}'";
                return false;
            }

            // Exclusive upper bound [5.0.0, 5.1.0) is valid when max == 5.1.0; inclusive [5.0.0, 5.0.99] requires max == 5.0
            var upperValid = exclusiveUpper
                ? (maxMaj == expectedMajor && (maxMin == expectedMinor || (maxMin == expectedMinor + 1 && IsZeroPatchFloor(parts[1]))))
                : (maxMaj == expectedMajor && maxMin == expectedMinor);

            if (!upperValid)
            {
                failureReason = $"allows versions outside {expectedMajor}.{expectedMinor} (upper bound '{parts[1]}')";
                return false;
            }

            return true;
        }

        if (!TryParseLeadingMajorMinor(trimmed, out var major, out var minor))
        {
            failureReason = $"leaves Major.Minor floating instead of {expectedMajor}.{expectedMinor}";
            return false;
        }

        if (major != expectedMajor || minor != expectedMinor)
        {
            failureReason = $"targets {major}.{minor} instead of {expectedMajor}.{expectedMinor}";
            return false;
        }

        return true;
    }

    private static bool TryParseLeadingMajorMinor(string token, out int major, out int minor)
    {
        major = 0;
        minor = 0;
        var core = token.Split('-', '+')[0];
        var segs = core.Split('.');
        if (segs.Length < 2)
        {
            return false;
        }

        if (segs[0].Contains('*', StringComparison.Ordinal) ||
            segs[1].Contains('*', StringComparison.Ordinal))
        {
            return false;
        }

        return int.TryParse(segs[0], out major) && int.TryParse(segs[1], out minor);
    }

    private static bool IsZeroPatchFloor(string token)
    {
        var core = token.Split('-', '+')[0];
        var segs = core.Split('.');
        return segs.Length < 3 || segs[2] == "0";
    }

    private static void ScanProjectXmlAndSourceLiterals(
        DiscoveredProject project,
        List<(string Path, XDocument Doc)> xmlChain,
        IReadOnlyList<string> csFiles,
        IReadOnlyCollection<string> preprocessorSymbols,
        List<DoctorDiagnostic> diagnostics)
    {
        var reportedGuids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var reportedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 1. Scan XML element text and attribute values (XDocument automatically excludes XML <!-- comments -->)
        foreach (var (xmlPath, doc) in xmlChain)
        {
            foreach (var el in doc.Descendants())
            {
                foreach (var attr in el.Attributes())
                {
                    var (attrLine, attrCol) = GetXmlLocation(attr);
                    InspectLiteralText(
                        project.ProjectName,
                        xmlPath,
                        sourceType: el.Name.LocalName,
                        contextLabel: el.Name.LocalName,
                        attr.Value,
                        baseLine: attrLine,
                        baseColumn: attrCol,
                        charPositions: null,
                        astNode: null,
                        sptRuntimeHolePositions: null,
                        reportedGuids,
                        reportedPaths,
                        diagnostics);
                }

                if (!el.HasElements)
                {
                    var firstTextNode = el.Nodes().OfType<XText>().FirstOrDefault();
                    var (textLine, textCol) = GetXmlLocation((XObject?)firstTextNode ?? el);
                    InspectLiteralText(
                        project.ProjectName,
                        xmlPath,
                        sourceType: el.Name.LocalName,
                        contextLabel: el.Name.LocalName,
                        el.Value,
                        baseLine: textLine,
                        baseColumn: textCol,
                        charPositions: null,
                        astNode: null,
                        sptRuntimeHolePositions: null,
                        reportedGuids,
                        reportedPaths,
                        diagnostics);
                }
            }
        }

        // 2. Scan active C# string literals via Roslyn syntax tree (skipping inactive #if/#elif/#else regions, comments, and child-.csproj folders)
        CSharpParseOptions? parseOptions = null;
        foreach (var csFile in csFiles)
        {
            var source = File.ReadAllText(csFile);
            if (!MayContainLegacyLiteralCandidate(source))
            {
                continue;
            }

            parseOptions ??= new CSharpParseOptions(LanguageVersion.Preview, preprocessorSymbols: preprocessorSymbols);
            var tree = CSharpSyntaxTree.ParseText(source, parseOptions, path: csFile);
            var contextLabel = Path.GetFileName(csFile);

            foreach (var node in tree.GetRoot().DescendantNodes())
            {
                if (node is LiteralExpressionSyntax literalExpr &&
                    (literalExpr.IsKind(SyntaxKind.StringLiteralExpression) ||
                     literalExpr.IsKind(SyntaxKind.Utf8StringLiteralExpression)))
                {
                    var token = literalExpr.Token;
                    var literalText = token.ValueText;
                    if (string.IsNullOrWhiteSpace(literalText))
                    {
                        continue;
                    }

                    InspectCSharpTokenLiteral(
                        project.ProjectName,
                        csFile,
                        contextLabel,
                        tree,
                        literalExpr,
                        token,
                        literalText,
                        reportedGuids,
                        reportedPaths,
                        diagnostics);
                }
                else if (node is InterpolatedStringExpressionSyntax interpExpr)
                {
                    InspectCSharpInterpolatedString(
                        project.ProjectName,
                        csFile,
                        contextLabel,
                        tree,
                        interpExpr,
                        reportedGuids,
                        reportedPaths,
                        diagnostics);
                }
            }
        }
    }

    private static bool MayContainLegacyLiteralCandidate(string source) =>
        source.Contains("com.spt.", StringComparison.OrdinalIgnoreCase) ||
        source.Contains("com.aki.", StringComparison.OrdinalIgnoreCase) ||
        source.Contains("spt_data", StringComparison.OrdinalIgnoreCase) ||
        source.Contains("aki_data", StringComparison.OrdinalIgnoreCase) ||
        source.Contains("\\u", StringComparison.OrdinalIgnoreCase) ||
        source.Contains("\\x", StringComparison.OrdinalIgnoreCase);

    private static void InspectCSharpTokenLiteral(
        string projectName,
        string filePath,
        string contextLabel,
        SyntaxTree tree,
        LiteralExpressionSyntax literalExpr,
        SyntaxToken token,
        string text,
        HashSet<string> reportedGuids,
        HashSet<string> reportedPaths,
        List<DoctorDiagnostic> diagnostics)
    {
        foreach (Match gm in LegacyGuidRegex().Matches(text))
        {
            var guid = gm.Groups[1].Value;
            var (matchLine, matchCol) = ResolveStringTokenMatchProvenance(tree, token, text, gm.Groups[1].Index);
            EmitLegacyGuidDiagnostic(projectName, filePath, sourceType: null, contextLabel, guid, matchLine, matchCol, reportedGuids, diagnostics);
        }

        foreach (Match pm in LegacyDataPathRegex().Matches(text))
        {
            var legacyFolder = pm.Groups[1].Value;
            var matchIndex = pm.Groups[1].Index;
            if (IsGuardedSptRuntimeDataPath(legacyFolder, text, matchIndex, literalExpr, sptRuntimeHolePositions: null))
            {
                continue;
            }

            var (matchLine, matchCol) = ResolveStringTokenMatchProvenance(tree, token, text, matchIndex);
            EmitLegacyDataPathDiagnostic(projectName, filePath, sourceType: null, contextLabel, legacyFolder, matchLine, matchCol, reportedPaths, diagnostics);
        }
    }

    private static void InspectCSharpInterpolatedString(
        string projectName,
        string filePath,
        string contextLabel,
        SyntaxTree tree,
        InterpolatedStringExpressionSyntax interpExpr,
        HashSet<string> reportedGuids,
        HashSet<string> reportedPaths,
        List<DoctorDiagnostic> diagnostics)
    {
        var sb = new StringBuilder();
        var positions = new List<(int Line, int Column)>();
        HashSet<int>? sptRuntimeHolePositions = null;

        foreach (var part in interpExpr.Contents)
        {
            if (part is InterpolatedStringTextSyntax textPart)
            {
                var tok = textPart.TextToken;
                var val = tok.ValueText;
                for (var k = 0; k < val.Length; k++)
                {
                    sb.Append(val[k]);
                    positions.Add(ResolveStringTokenMatchProvenance(tree, tok, val, k));
                }
            }
            else if (part is InterpolationSyntax hole)
            {
                var holeSpan = tree.GetLineSpan(hole.Span);
                var holeIdx = sb.Length;
                if (ExpressionEndsWithSptRuntimeSegment(hole.Expression))
                {
                    sptRuntimeHolePositions ??= [];
                    sptRuntimeHolePositions.Add(holeIdx);
                }

                sb.Append(' ');
                positions.Add((holeSpan.StartLinePosition.Line + 1, holeSpan.StartLinePosition.Character + 1));
            }
        }

        if (sb.Length == 0)
        {
            return;
        }

        InspectLiteralText(
            projectName,
            filePath,
            sourceType: null,
            contextLabel,
            sb.ToString(),
            baseLine: null,
            baseColumn: null,
            charPositions: positions,
            astNode: interpExpr,
            sptRuntimeHolePositions,
            reportedGuids,
            reportedPaths,
            diagnostics);
    }

    private static void InspectLiteralText(
        string projectName,
        string filePath,
        string? sourceType,
        string contextLabel,
        string text,
        int? baseLine,
        int? baseColumn,
        IReadOnlyList<(int Line, int Column)>? charPositions,
        ExpressionSyntax? astNode,
        HashSet<int>? sptRuntimeHolePositions,
        HashSet<string> reportedGuids,
        HashSet<string> reportedPaths,
        List<DoctorDiagnostic> diagnostics)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        foreach (Match gm in LegacyGuidRegex().Matches(text))
        {
            var guid = gm.Groups[1].Value;
            var (matchLine, matchCol) = ResolveMatchProvenance(text, gm.Groups[1].Index, baseLine, baseColumn, charPositions);
            EmitLegacyGuidDiagnostic(projectName, filePath, sourceType, contextLabel, guid, matchLine, matchCol, reportedGuids, diagnostics);
        }

        foreach (Match pm in LegacyDataPathRegex().Matches(text))
        {
            var legacyFolder = pm.Groups[1].Value;
            var matchIndex = pm.Groups[1].Index;
            if (IsGuardedSptRuntimeDataPath(legacyFolder, text, matchIndex, astNode, sptRuntimeHolePositions))
            {
                continue;
            }

            var (matchLine, matchCol) = ResolveMatchProvenance(text, matchIndex, baseLine, baseColumn, charPositions);
            EmitLegacyDataPathDiagnostic(projectName, filePath, sourceType, contextLabel, legacyFolder, matchLine, matchCol, reportedPaths, diagnostics);
        }
    }

    private static void EmitLegacyGuidDiagnostic(
        string projectName,
        string filePath,
        string? sourceType,
        string contextLabel,
        string guid,
        int? matchLine,
        int? matchCol,
        HashSet<string> reportedGuids,
        List<DoctorDiagnostic> diagnostics)
    {
        if (!reportedGuids.Add($"{filePath}|{guid}"))
        {
            return;
        }

        var locationNote = matchLine.HasValue ? $"line {matchLine.Value}" : contextLabel;
        var replacement = Regex.Replace(guid, @"^com\.(?:spt|aki)\.", "com.sptushonka.", RegexOptions.IgnoreCase);
        diagnostics.Add(new DoctorDiagnostic(
            RuleId: RuleIds.LegacySptGuid,
            Severity: DoctorSeverity.Warning,
            Certainty: DiagnosticCertainty.ConfirmedTrap,
            Message: $"Legacy plugin GUID literal '{guid}' found in '{Path.GetFileName(filePath)}' ({locationNote}); SPT 5.0 modules use 'com.sptushonka.*' GUIDs.",
            RecommendedFix: $"Update '{guid}' to '{replacement}' (and use SemVer range '>=' on versioned [BepInDependency] attributes).",
            AssemblyName: projectName,
            AssemblyPath: null,
            SourceType: sourceType,
            SourceMember: null,
            TargetAssembly: null,
            TargetType: null,
            TargetMember: guid,
            FilePath: filePath,
            Line: matchLine,
            Column: matchCol));
    }

    private static void EmitLegacyDataPathDiagnostic(
        string projectName,
        string filePath,
        string? sourceType,
        string contextLabel,
        string legacyFolder,
        int? matchLine,
        int? matchCol,
        HashSet<string> reportedPaths,
        List<DoctorDiagnostic> diagnostics)
    {
        var lineKey = matchLine.HasValue ? $"line:{matchLine.Value}" : contextLabel;
        if (!reportedPaths.Add($"{filePath}|{lineKey}|{legacyFolder}"))
        {
            return;
        }

        var locationNote = matchLine.HasValue ? $"line {matchLine.Value}" : contextLabel;
        diagnostics.Add(new DoctorDiagnostic(
            RuleId: RuleIds.LegacySptDataPath,
            Severity: DoctorSeverity.Warning,
            Certainty: DiagnosticCertainty.ConfirmedTrap,
            Message: $"Legacy runtime path literal '{legacyFolder}' found in '{Path.GetFileName(filePath)}' ({locationNote}); SPT 5.0 renamed 'SPT_Data' to 'SPT_Runtime'.",
            RecommendedFix: $"Replace '{legacyFolder}' with 'SPT_Runtime'.",
            AssemblyName: projectName,
            AssemblyPath: null,
            SourceType: sourceType,
            SourceMember: null,
            TargetAssembly: null,
            TargetType: null,
            TargetMember: legacyFolder,
            FilePath: filePath,
            Line: matchLine,
            Column: matchCol));
    }

    private static (int Line, int Column) ResolveStringTokenMatchProvenance(
        SyntaxTree tree,
        SyntaxToken token,
        string valueText,
        int matchIndex)
    {
        var lineSpan = tree.GetLineSpan(token.Span);
        var tokenStartLine = lineSpan.StartLinePosition.Line + 1;
        var tokenStartCol = lineSpan.StartLinePosition.Character + 1;

        var newlines = 0;
        var lastNewlineIdx = -1;
        var limit = Math.Min(Math.Max(0, matchIndex), valueText.Length);
        for (var k = 0; k < limit; k++)
        {
            if (valueText[k] == '\n')
            {
                newlines++;
                lastNewlineIdx = k;
            }
        }

        if (token.IsKind(SyntaxKind.MultiLineRawStringLiteralToken) ||
            token.IsKind(SyntaxKind.Utf8MultiLineRawStringLiteralToken))
        {
            var line = tokenStartLine + 1 + newlines;
            var closingLineText = tree.GetText().Lines[lineSpan.EndLinePosition.Line].ToString();
            var closingIndent = 0;
            while (closingIndent < closingLineText.Length && char.IsWhiteSpace(closingLineText[closingIndent]))
            {
                closingIndent++;
            }

            var offsetInLine = newlines > 0 ? limit - lastNewlineIdx - 1 : limit;
            return (line, Math.Max(1, closingIndent + 1 + offsetInLine));
        }

        if (newlines > 0)
        {
            return (tokenStartLine + newlines, Math.Max(1, limit - lastNewlineIdx));
        }

        var prefixLen = 0;
        if (!token.IsKind(SyntaxKind.InterpolatedStringTextToken))
        {
            var raw = token.Text;
            if (token.IsKind(SyntaxKind.SingleLineRawStringLiteralToken) ||
                token.IsKind(SyntaxKind.Utf8SingleLineRawStringLiteralToken))
            {
                while (prefixLen < raw.Length && raw[prefixLen] == '"')
                {
                    prefixLen++;
                }
            }
            else if (raw.StartsWith("@\"", StringComparison.Ordinal))
            {
                prefixLen = 2;
            }
            else if (raw.StartsWith('"'))
            {
                prefixLen = 1;
            }
        }

        return (tokenStartLine, Math.Max(1, tokenStartCol + prefixLen + limit));
    }

    private static (int? Line, int? Column) ResolveMatchProvenance(
        string text,
        int matchIndex,
        int? baseLine,
        int? baseColumn,
        IReadOnlyList<(int Line, int Column)>? charPositions)
    {
        if (charPositions is not null && matchIndex >= 0 && matchIndex < charPositions.Count)
        {
            var pos = charPositions[matchIndex];
            return (pos.Line, pos.Column);
        }

        if (!baseLine.HasValue)
        {
            return (null, null);
        }

        var newlines = 0;
        var lastNewlineIdx = -1;
        var limit = Math.Min(matchIndex, text.Length);
        for (var k = 0; k < limit; k++)
        {
            if (text[k] == '\n')
            {
                newlines++;
                lastNewlineIdx = k;
            }
        }

        var line = baseLine.Value + newlines;
        int? col = newlines > 0
            ? matchIndex - lastNewlineIdx
            : baseColumn;
        return (line, col);
    }

    private static bool IsGuardedSptRuntimeDataPath(
        string legacyFolder,
        string text,
        int matchIndex,
        ExpressionSyntax? astNode,
        HashSet<int>? sptRuntimeHolePositions)
    {
        if (!legacyFolder.Equals("SPT_Data", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (IsImmediatelyPrecededBySptRuntimeInText(text, matchIndex))
        {
            return true;
        }

        if (sptRuntimeHolePositions is not null && matchIndex > 0)
        {
            var sepStart = matchIndex;
            while (sepStart > 0 && text[sepStart - 1] is '/' or '\\')
            {
                sepStart--;
            }

            if (sepStart < matchIndex && sepStart > 0 && sptRuntimeHolePositions.Contains(sepStart - 1))
            {
                return true;
            }
        }

        if (astNode is not null && IsLeadingPathSegmentAt(text, matchIndex))
        {
            return IsPrecededBySptRuntimeInPathExpression(astNode, hasLeadingSeparator: matchIndex > 0);
        }

        return false;
    }

    private static bool IsImmediatelyPrecededBySptRuntimeInText(string text, int matchIndex)
    {
        if (matchIndex <= 0)
        {
            return false;
        }

        var end = matchIndex;
        while (end > 0 && text[end - 1] is '/' or '\\')
        {
            end--;
        }

        if (end == matchIndex)
        {
            return false;
        }

        const string runtimeSeg = "SPT_Runtime";
        if (end < runtimeSeg.Length)
        {
            return false;
        }

        var start = end - runtimeSeg.Length;
        if (!text.AsSpan(start, runtimeSeg.Length).Equals(runtimeSeg, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return start == 0 || text[start - 1] is '/' or '\\' or '"' or '\'' or ' ' or '\t' or '\r' or '\n';
    }

    private static bool IsLeadingPathSegmentAt(string text, int matchIndex)
    {
        for (var i = 0; i < matchIndex; i++)
        {
            if (text[i] is not ('/' or '\\'))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsPrecededBySptRuntimeInPathExpression(ExpressionSyntax node, bool hasLeadingSeparator)
    {
        var unwrapped = UnwrapParentheses(node);

        if (FindOutermostEnclosingPathCombine(unwrapped) is { } outerCombine)
        {
            var segments = new List<ExpressionSyntax>();
            FlattenPathCombineSegments(outerCombine, segments);
            var idx = segments.IndexOf(unwrapped);
            if (idx > 0 && ExpressionEndsWithSptRuntimeSegment(segments[idx - 1]))
            {
                return true;
            }
        }

        if (FindOutermostEnclosingAddExpression(unwrapped) is { } outerAdd)
        {
            var terms = new List<ExpressionSyntax>();
            FlattenAddTerms(outerAdd, terms);
            var idx = terms.IndexOf(unwrapped);
            if (idx > 0)
            {
                if (ExpressionEndsWithSptRuntimeAndTrailingSeparator(terms[idx - 1]) ||
                    (hasLeadingSeparator && ExpressionEndsWithSptRuntimeSegment(terms[idx - 1])))
                {
                    return true;
                }

                if (idx > 1 &&
                    IsDirectorySeparatorExpression(terms[idx - 1]) &&
                    ExpressionEndsWithSptRuntimeSegment(terms[idx - 2]))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static InvocationExpressionSyntax? FindOutermostEnclosingPathCombine(ExpressionSyntax node)
    {
        InvocationExpressionSyntax? found = null;
        SyntaxNode? current = node;

        while (current?.Parent is { } parent)
        {
            if (parent is ParenthesizedExpressionSyntax)
            {
                current = parent;
                continue;
            }

            if (parent is InitializerExpressionSyntax init &&
                init.Parent is ArrayCreationExpressionSyntax or ImplicitArrayCreationExpressionSyntax &&
                init.Parent.Parent is ArgumentSyntax arrArg &&
                arrArg.Parent is ArgumentListSyntax { Arguments.Count: 1 } arrArgList &&
                arrArgList.Parent is InvocationExpressionSyntax arrInv &&
                IsPathCombineOrJoinInvocation(arrInv))
            {
                found = arrInv;
                current = arrInv;
                continue;
            }

            if (parent is ExpressionElementSyntax exprElem &&
                exprElem.Parent is CollectionExpressionSyntax coll &&
                coll.Parent is ArgumentSyntax collArg &&
                collArg.Parent is ArgumentListSyntax { Arguments.Count: 1 } collArgList &&
                collArgList.Parent is InvocationExpressionSyntax collInv &&
                IsPathCombineOrJoinInvocation(collInv))
            {
                found = collInv;
                current = collInv;
                continue;
            }

            if (parent is ArgumentSyntax arg &&
                arg.Parent is ArgumentListSyntax argList &&
                argList.Parent is InvocationExpressionSyntax inv &&
                IsPathCombineOrJoinInvocation(inv))
            {
                found = inv;
                current = inv;
                continue;
            }

            break;
        }

        return found;
    }

    private static void FlattenPathCombineSegments(ExpressionSyntax expression, List<ExpressionSyntax> segments)
    {
        var unwrapped = UnwrapParentheses(expression);
        if (unwrapped is InvocationExpressionSyntax inv && IsPathCombineOrJoinInvocation(inv))
        {
            var args = inv.ArgumentList.Arguments;
            if (args.Count == 1)
            {
                var singleArg = UnwrapParentheses(args[0].Expression);
                if (singleArg is ArrayCreationExpressionSyntax { Initializer: { } arrInit })
                {
                    foreach (var item in arrInit.Expressions)
                    {
                        FlattenPathCombineSegments(item, segments);
                    }
                    return;
                }

                if (singleArg is ImplicitArrayCreationExpressionSyntax { Initializer: { } impInit })
                {
                    foreach (var item in impInit.Expressions)
                    {
                        FlattenPathCombineSegments(item, segments);
                    }
                    return;
                }

                if (singleArg is CollectionExpressionSyntax coll)
                {
                    foreach (var elem in coll.Elements)
                    {
                        if (elem is ExpressionElementSyntax exprElem)
                        {
                            FlattenPathCombineSegments(exprElem.Expression, segments);
                        }
                    }
                    return;
                }
            }

            foreach (var arg in args)
            {
                FlattenPathCombineSegments(arg.Expression, segments);
            }
            return;
        }

        segments.Add(unwrapped);
    }

    private static bool IsPathCombineOrJoinInvocation(InvocationExpressionSyntax invocation)
    {
        if (invocation.Expression is not MemberAccessExpressionSyntax memberAccess)
        {
            return false;
        }

        var methodName = memberAccess.Name.Identifier.ValueText;
        if (methodName is not ("Combine" or "Join" or "TryJoin"))
        {
            return false;
        }

        var receiverText = memberAccess.Expression.ToString();
        return receiverText is "Path" or "System.IO.Path" or "global::System.IO.Path";
    }

    private static BinaryExpressionSyntax? FindOutermostEnclosingAddExpression(ExpressionSyntax node)
    {
        BinaryExpressionSyntax? found = null;
        SyntaxNode? current = node;
        while (current?.Parent is { } parent)
        {
            if (parent is ParenthesizedExpressionSyntax)
            {
                current = parent;
                continue;
            }

            if (parent is BinaryExpressionSyntax bin && bin.IsKind(SyntaxKind.AddExpression))
            {
                found = bin;
                current = bin;
                continue;
            }

            break;
        }

        return found;
    }

    private static void FlattenAddTerms(ExpressionSyntax expression, List<ExpressionSyntax> terms)
    {
        var unwrapped = UnwrapParentheses(expression);
        if (unwrapped is BinaryExpressionSyntax bin && bin.IsKind(SyntaxKind.AddExpression))
        {
            FlattenAddTerms(bin.Left, terms);
            FlattenAddTerms(bin.Right, terms);
            return;
        }

        terms.Add(unwrapped);
    }

    private static bool ExpressionEndsWithSptRuntimeSegment(ExpressionSyntax expression, int depth = 0)
    {
        var unwrapped = UnwrapParentheses(expression);
        if (TryExtractTrailingLiteralSegment(unwrapped, out var rawText))
        {
            var trimmed = rawText.TrimEnd('/', '\\');
            return EndsWithPathSegment(trimmed, "SPT_Runtime");
        }

        if (unwrapped is InvocationExpressionSyntax inv && IsPathCombineOrJoinInvocation(inv))
        {
            var inner = new List<ExpressionSyntax>();
            FlattenPathCombineSegments(inv, inner);
            return inner.Count > 0 && ExpressionEndsWithSptRuntimeSegment(inner[^1], depth + 1);
        }

        if (depth == 0 && unwrapped is IdentifierNameSyntax ident &&
            TryResolveSingleAssignedInitializer(ident, out var initializerExpr))
        {
            return ExpressionEndsWithSptRuntimeSegment(initializerExpr, depth: 1);
        }

        return false;
    }

    private static bool ExpressionEndsWithSptRuntimeAndTrailingSeparator(ExpressionSyntax expression)
    {
        var unwrapped = UnwrapParentheses(expression);
        if (!TryExtractTrailingLiteralSegment(unwrapped, out var rawText) ||
            rawText.Length == 0 ||
            rawText[^1] is not ('/' or '\\'))
        {
            return false;
        }

        return EndsWithPathSegment(rawText.TrimEnd('/', '\\'), "SPT_Runtime");
    }

    private static bool IsDirectorySeparatorExpression(ExpressionSyntax expression)
    {
        var unwrapped = UnwrapParentheses(expression);
        if (unwrapped is LiteralExpressionSyntax lit)
        {
            if (lit.IsKind(SyntaxKind.StringLiteralExpression) || lit.IsKind(SyntaxKind.Utf8StringLiteralExpression))
            {
                return lit.Token.ValueText is "/" or "\\";
            }

            if (lit.IsKind(SyntaxKind.CharacterLiteralExpression) && lit.Token.Value is char ch)
            {
                return ch is '/' or '\\';
            }
        }

        if (unwrapped is MemberAccessExpressionSyntax ma &&
            ma.Name.Identifier.ValueText is "DirectorySeparatorChar" or "AltDirectorySeparatorChar")
        {
            var recv = ma.Expression.ToString();
            return recv is "Path" or "System.IO.Path" or "global::System.IO.Path";
        }

        return false;
    }

    private static bool TryExtractTrailingLiteralSegment(ExpressionSyntax expression, out string text)
    {
        if (expression is LiteralExpressionSyntax lit &&
            (lit.IsKind(SyntaxKind.StringLiteralExpression) || lit.IsKind(SyntaxKind.Utf8StringLiteralExpression)))
        {
            text = lit.Token.ValueText;
            return true;
        }

        if (expression is InterpolatedStringExpressionSyntax interp &&
            interp.Contents.Count > 0 &&
            interp.Contents[^1] is InterpolatedStringTextSyntax lastText)
        {
            text = interp.Contents.Count == 1
                ? lastText.TextToken.ValueText
                : " " + lastText.TextToken.ValueText;
            return true;
        }

        text = string.Empty;
        return false;
    }

    private static bool EndsWithPathSegment(string trimmedPath, string expectedSegment)
    {
        if (trimmedPath.Length < expectedSegment.Length ||
            !trimmedPath.EndsWith(expectedSegment, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var boundaryIdx = trimmedPath.Length - expectedSegment.Length;
        return boundaryIdx == 0 || trimmedPath[boundaryIdx - 1] is '/' or '\\';
    }

    private static bool TryResolveSingleAssignedInitializer(
        IdentifierNameSyntax identifier,
        out ExpressionSyntax initializer)
    {
        initializer = null!;
        var targetName = identifier.Identifier.ValueText;
        if (string.IsNullOrWhiteSpace(targetName))
        {
            return false;
        }

        var enclosingCallable = identifier.Ancestors().FirstOrDefault(static n =>
            n is BaseMethodDeclarationSyntax or LocalFunctionStatementSyntax or AccessorDeclarationSyntax);
        if (enclosingCallable is not null)
        {
            var matchingLocals = enclosingCallable.DescendantNodes()
                .OfType<LocalDeclarationStatementSyntax>()
                .SelectMany(static l => l.Declaration.Variables)
                .Where(v => string.Equals(v.Identifier.ValueText, targetName, StringComparison.Ordinal))
                .ToArray();

            if (matchingLocals.Length == 1 &&
                matchingLocals[0].Initializer?.Value is { } localInit &&
                localInit.Span.End < identifier.SpanStart)
            {
                var reassigned = enclosingCallable.DescendantNodes().Any(n =>
                    (n is AssignmentExpressionSyntax assign &&
                     assign.Left is IdentifierNameSyntax lhs &&
                     string.Equals(lhs.Identifier.ValueText, targetName, StringComparison.Ordinal)) ||
                    (n is ArgumentSyntax { RefKindKeyword.RawKind: not 0 } refArg &&
                     refArg.Expression is IdentifierNameSyntax refId &&
                     string.Equals(refId.Identifier.ValueText, targetName, StringComparison.Ordinal)));

                if (!reassigned)
                {
                    initializer = localInit;
                    return true;
                }
            }
        }

        var enclosingType = identifier.Ancestors().OfType<TypeDeclarationSyntax>().FirstOrDefault();
        if (enclosingType is not null)
        {
            var matchingConstOrReadonlyFields = enclosingType.Members
                .OfType<FieldDeclarationSyntax>()
                .Where(static f =>
                    f.Modifiers.Any(static m => m.IsKind(SyntaxKind.ConstKeyword)) ||
                    (f.Modifiers.Any(static m => m.IsKind(SyntaxKind.StaticKeyword)) &&
                     f.Modifiers.Any(static m => m.IsKind(SyntaxKind.ReadOnlyKeyword))))
                .SelectMany(static f => f.Declaration.Variables)
                .Where(v => string.Equals(v.Identifier.ValueText, targetName, StringComparison.Ordinal))
                .ToArray();

            if (matchingConstOrReadonlyFields.Length == 1 &&
                matchingConstOrReadonlyFields[0].Initializer?.Value is { } fieldInit)
            {
                initializer = fieldInit;
                return true;
            }
        }

        return false;
    }

    private static ExpressionSyntax UnwrapParentheses(ExpressionSyntax expression)
    {
        var cur = expression;
        while (cur is ParenthesizedExpressionSyntax paren)
        {
            cur = paren.Expression;
        }
        return cur;
    }

    internal static void AppendUnconditionalDefineConstants(
        string rawDefineValue,
        Dictionary<string, string> msbuildProps,
        List<string> unconditionalDefines)
    {
        var currentJoined = string.Join(";", unconditionalDefines);
        var withSelfExpanded = rawDefineValue.Replace("$(DefineConstants)", currentJoined, StringComparison.OrdinalIgnoreCase);
        var expanded = ExpandSimpleProperties(withSelfExpanded, msbuildProps);
        foreach (var sym in expanded.Split([';', ',', ' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (SyntaxFacts.IsValidIdentifier(sym) &&
                !unconditionalDefines.Contains(sym, StringComparer.Ordinal))
            {
                unconditionalDefines.Add(sym);
            }
        }
    }

    internal static HashSet<string> BuildEffectivePreprocessorSymbols(
        IEnumerable<string> unconditionalDefines,
        IReadOnlyList<string> tfms)
    {
        var symbols = new HashSet<string>(unconditionalDefines, StringComparer.Ordinal);
        if (tfms.Count > 0 && tfms.All(IsNet10TargetFramework))
        {
            symbols.Add("NET");
            symbols.Add("NETCOREAPP");
            symbols.Add("NET5_0_OR_GREATER");
            symbols.Add("NET6_0_OR_GREATER");
            symbols.Add("NET7_0_OR_GREATER");
            symbols.Add("NET8_0_OR_GREATER");
            symbols.Add("NET9_0_OR_GREATER");
            symbols.Add("NET10_0_OR_GREATER");
            symbols.Add("NET10_0");
        }
        else if (tfms.Count > 0 && tfms.All(static t => t.Equals("netstandard2.1", StringComparison.OrdinalIgnoreCase)))
        {
            symbols.Add("NETSTANDARD");
            symbols.Add("NETSTANDARD2_0_OR_GREATER");
            symbols.Add("NETSTANDARD2_1_OR_GREATER");
            symbols.Add("NETSTANDARD2_1");
        }

        return symbols;
    }

    internal static bool HasMsBuildCondition(XElement element)
    {
        for (var cur = element; cur is not null; cur = cur.Parent)
        {
            if (GetAttributeOrdinalIgnoreCase(cur, "Condition") is not null)
            {
                return true;
            }
        }

        return false;
    }

    private sealed class MergedNuGetConfig
    {
        public Dictionary<string, string> Sources { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> DisabledSources { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, List<string>> SourceMappings { get; } = new(StringComparer.OrdinalIgnoreCase);
        public int? LeafRootLine { get; set; }
        public int? LeafRootColumn { get; set; }
        public int? LeafPackageSourcesLine { get; set; }
        public int? LeafPackageSourcesColumn { get; set; }
        public int? LeafPackageSourceMappingLine { get; set; }
        public int? LeafPackageSourceMappingColumn { get; set; }

        public string[] ActiveSptFeedKeys =>
            Sources
                .Where(kv => !DisabledSources.Contains(kv.Key) && IsSptFeedUrl(kv.Value))
                .Select(static kv => kv.Key)
                .ToArray();

        public bool IsExclusivelyMappedToSptFeed(string packageId)
        {
            if (SourceMappings.Count == 0)
            {
                return false;
            }

            var bestRank = (KindRank: 0, PrefixLength: -1);
            var winningSourceKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var (sourceKey, patterns) in SourceMappings)
            {
                foreach (var rawPattern in patterns)
                {
                    if (!TryMatchNuGetPattern(rawPattern, packageId, out var rank))
                    {
                        continue;
                    }

                    var cmp = rank.CompareTo(bestRank);
                    if (cmp > 0)
                    {
                        bestRank = rank;
                        winningSourceKeys.Clear();
                        winningSourceKeys.Add(sourceKey);
                    }
                    else if (cmp == 0)
                    {
                        winningSourceKeys.Add(sourceKey);
                    }
                }
            }

            if (winningSourceKeys.Count == 0)
            {
                return false;
            }

            foreach (var winner in winningSourceKeys)
            {
                if (DisabledSources.Contains(winner) ||
                    !Sources.TryGetValue(winner, out var url) ||
                    !IsSptFeedUrl(url))
                {
                    return false;
                }
            }

            return true;
        }

        private static bool TryMatchNuGetPattern(
            string rawPattern,
            string packageId,
            out (int KindRank, int PrefixLength) rank)
        {
            rank = default;
            var pattern = rawPattern.Trim();
            if (pattern.Length == 0)
            {
                return false;
            }

            var starIdx = pattern.IndexOf('*', StringComparison.Ordinal);
            if (starIdx < 0)
            {
                if (packageId.Equals(pattern, StringComparison.OrdinalIgnoreCase))
                {
                    rank = (KindRank: 2, PrefixLength: pattern.Length);
                    return true;
                }
                return false;
            }

            // NuGet packageSourceMapping only permits '*' as the final trailing character
            if (starIdx != pattern.Length - 1)
            {
                return false;
            }

            var prefix = pattern[..^1];
            if (packageId.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                rank = (KindRank: 1, PrefixLength: prefix.Length);
                return true;
            }

            return false;
        }

        private static bool IsSptFeedUrl(string rawUrl) =>
            Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out var uri) &&
            uri.Host.Equals(SptFeedHost, StringComparison.OrdinalIgnoreCase);
    }

    private static MergedNuGetConfig ParseMergedNuGetConfig(IReadOnlyList<string> outerToInnerPaths)
    {
        var merged = new MergedNuGetConfig();

        var leafPath = outerToInnerPaths[^1];
        foreach (var path in outerToInnerPaths)
        {
            var isLeaf = string.Equals(path, leafPath, StringComparison.OrdinalIgnoreCase);
            XDocument doc;
            try
            {
                doc = LoadXmlSafe(path);
            }
            catch (XmlException ex)
            {
                throw new InvalidDataException($"Invalid XML in '{path}': {ex.Message}", ex);
            }

            if (doc.Root is null)
            {
                continue;
            }

            if (isLeaf)
            {
                (merged.LeafRootLine, merged.LeafRootColumn) = GetXmlLocation(doc.Root);
            }

            foreach (var section in doc.Root.Elements())
            {
                var sectionName = section.Name.LocalName;
                if (sectionName.Equals("packageSources", StringComparison.OrdinalIgnoreCase))
                {
                    if (isLeaf)
                    {
                        (merged.LeafPackageSourcesLine, merged.LeafPackageSourcesColumn) = GetXmlLocation(section);
                    }
                    foreach (var child in section.Elements())
                    {
                        var cname = child.Name.LocalName;
                        if (cname.Equals("clear", StringComparison.OrdinalIgnoreCase))
                        {
                            merged.Sources.Clear();
                            merged.DisabledSources.Clear();
                        }
                        else if (cname.Equals("remove", StringComparison.OrdinalIgnoreCase))
                        {
                            var key = GetAttributeOrdinalIgnoreCase(child, "key");
                            if (!string.IsNullOrWhiteSpace(key))
                            {
                                merged.Sources.Remove(key.Trim());
                            }
                        }
                        else if (cname.Equals("add", StringComparison.OrdinalIgnoreCase))
                        {
                            var key = GetAttributeOrdinalIgnoreCase(child, "key");
                            var val = GetAttributeOrdinalIgnoreCase(child, "value");
                            if (!string.IsNullOrWhiteSpace(key) && !string.IsNullOrWhiteSpace(val))
                            {
                                merged.Sources[key.Trim()] = val.Trim();
                            }
                        }
                    }
                }
                else if (sectionName.Equals("disabledPackageSources", StringComparison.OrdinalIgnoreCase))
                {
                    foreach (var child in section.Elements())
                    {
                        var cname = child.Name.LocalName;
                        if (cname.Equals("clear", StringComparison.OrdinalIgnoreCase))
                        {
                            merged.DisabledSources.Clear();
                        }
                        else if (cname.Equals("remove", StringComparison.OrdinalIgnoreCase))
                        {
                            var key = GetAttributeOrdinalIgnoreCase(child, "key");
                            if (!string.IsNullOrWhiteSpace(key))
                            {
                                merged.DisabledSources.Remove(key.Trim());
                            }
                        }
                        else if (cname.Equals("add", StringComparison.OrdinalIgnoreCase))
                        {
                            var key = GetAttributeOrdinalIgnoreCase(child, "key");
                            var val = GetAttributeOrdinalIgnoreCase(child, "value");
                            if (!string.IsNullOrWhiteSpace(key))
                            {
                                if (string.Equals(val, "false", StringComparison.OrdinalIgnoreCase))
                                {
                                    merged.DisabledSources.Remove(key.Trim());
                                }
                                else
                                {
                                    merged.DisabledSources.Add(key.Trim());
                                }
                            }
                        }
                    }
                }
                else if (sectionName.Equals("packageSourceMapping", StringComparison.OrdinalIgnoreCase))
                {
                    if (isLeaf)
                    {
                        (merged.LeafPackageSourceMappingLine, merged.LeafPackageSourceMappingColumn) = GetXmlLocation(section);
                    }
                    foreach (var child in section.Elements())
                    {
                        var cname = child.Name.LocalName;
                        if (cname.Equals("clear", StringComparison.OrdinalIgnoreCase))
                        {
                            merged.SourceMappings.Clear();
                        }
                        else if (cname.Equals("packageSource", StringComparison.OrdinalIgnoreCase))
                        {
                            var key = GetAttributeOrdinalIgnoreCase(child, "key");
                            if (string.IsNullOrWhiteSpace(key))
                            {
                                continue;
                            }

                            var trimmedKey = key.Trim();
                            if (!merged.SourceMappings.TryGetValue(trimmedKey, out var list))
                            {
                                list = [];
                                merged.SourceMappings[trimmedKey] = list;
                            }

                            foreach (var pkgEl in child.Elements())
                            {
                                if (pkgEl.Name.LocalName.Equals("clear", StringComparison.OrdinalIgnoreCase))
                                {
                                    list.Clear();
                                }
                                else if (pkgEl.Name.LocalName.Equals("package", StringComparison.OrdinalIgnoreCase))
                                {
                                    var pattern = GetAttributeOrdinalIgnoreCase(pkgEl, "pattern");
                                    if (!string.IsNullOrWhiteSpace(pattern))
                                    {
                                        list.Add(pattern.Trim());
                                    }
                                }
                            }
                        }
                    }
                }
            }
        }

        return merged;
    }

    private static List<string> DiscoverNuGetConfigChain(string projectDirectory, string workspaceBoundaryDir)
    {
        var foundInnerToOuter = new List<string>();
        foreach (var dir in EnumerateAncestorsUpToBoundary(projectDirectory, workspaceBoundaryDir))
        {
            var match = Directory.EnumerateFiles(dir, "*.config", TopDirectoryCaseInsensitive)
                .FirstOrDefault(static f => Path.GetFileName(f).Equals("nuget.config", StringComparison.OrdinalIgnoreCase));
            if (match is not null)
            {
                foundInnerToOuter.Add(Path.GetFullPath(match));
            }
        }

        foundInnerToOuter.Reverse();
        return foundInnerToOuter;
    }

    internal static Dictionary<string, string> CollectSimpleMsBuildProperties(List<(string Path, XDocument Doc)> xmlChain)
    {
        var props = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (_, doc) in xmlChain)
        {
            foreach (var pg in doc.Descendants().Where(static e =>
                         e.Name.LocalName.Equals("PropertyGroup", StringComparison.OrdinalIgnoreCase) &&
                         !IsInsideMsBuildTarget(e)))
            {
                foreach (var prop in pg.Elements())
                {
                    if (!prop.HasElements)
                    {
                        var val = ExpandSimpleProperties(prop.Value.Trim(), props);
                        if (!string.IsNullOrEmpty(val))
                        {
                            props[prop.Name.LocalName] = val;
                        }
                    }
                }
            }
        }
        return props;
    }

    internal static Dictionary<string, List<string>> CollectSimpleMsBuildItems(
        List<(string Path, XDocument Doc)> xmlChain,
        Dictionary<string, string> msbuildProps)
    {
        var items = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (_, doc) in xmlChain)
        {
            foreach (var ig in doc.Descendants().Where(static e =>
                         e.Name.LocalName.Equals("ItemGroup", StringComparison.OrdinalIgnoreCase) &&
                         !IsInsideMsBuildTarget(e)))
            {
                foreach (var el in ig.Elements())
                {
                    var itemType = el.Name.LocalName;
                    if (itemType.Equals("Compile", StringComparison.OrdinalIgnoreCase) ||
                        itemType.Equals("None", StringComparison.OrdinalIgnoreCase) ||
                        itemType.Equals("Content", StringComparison.OrdinalIgnoreCase) ||
                        itemType.Equals("EmbeddedResource", StringComparison.OrdinalIgnoreCase) ||
                        itemType.Equals("PackageReference", StringComparison.OrdinalIgnoreCase) ||
                        itemType.Equals("Reference", StringComparison.OrdinalIgnoreCase) ||
                        itemType.Equals("ProjectReference", StringComparison.OrdinalIgnoreCase) ||
                        itemType.Equals("AssemblyAttribute", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var rawInc = GetAttributeOrdinalIgnoreCase(el, "Include");
                    if (string.IsNullOrWhiteSpace(rawInc))
                    {
                        continue;
                    }

                    var expanded = ExpandSimpleProperties(rawInc, msbuildProps);
                    if (!items.TryGetValue(itemType, out var list))
                    {
                        list = [];
                        items[itemType] = list;
                    }

                    foreach (var piece in expanded.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        if (!piece.Contains("$(", StringComparison.Ordinal) &&
                            !piece.Contains("@(", StringComparison.Ordinal))
                        {
                            list.Add(piece);
                        }
                    }
                }
            }
        }

        return items;
    }

    internal static IEnumerable<string> ExpandReferenceIncludeNames(
        string? rawInclude,
        Dictionary<string, List<string>> customItems,
        Dictionary<string, string> msbuildProps)
    {
        if (string.IsNullOrWhiteSpace(rawInclude))
        {
            yield break;
        }

        var expanded = ExpandSimpleProperties(rawInclude, msbuildProps);
        foreach (var token in expanded.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (token.StartsWith("@(", StringComparison.Ordinal) &&
                token.EndsWith(')') &&
                token.Length > 3)
            {
                var itemName = token[2..^1].Trim();
                if (customItems.TryGetValue(itemName, out var itemValues))
                {
                    foreach (var itemVal in itemValues)
                    {
                        var norm = MethodAddressDb.NormalizeShortAssemblyName(itemVal);
                        if (!string.IsNullOrWhiteSpace(norm))
                        {
                            yield return norm;
                        }
                    }
                }
                continue;
            }

            if (!token.Contains("$(", StringComparison.Ordinal) &&
                !token.Contains("@(", StringComparison.Ordinal))
            {
                var norm = MethodAddressDb.NormalizeShortAssemblyName(token);
                if (!string.IsNullOrWhiteSpace(norm))
                {
                    yield return norm;
                }
            }
        }
    }

    internal static bool IsInsideMsBuildTarget(XElement element)
    {
        for (var p = element.Parent; p is not null; p = p.Parent)
        {
            if (p.Name.LocalName.Equals("Target", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    internal static bool IsIl2CppStubProjectReferenceName(string refProjectName) =>
        refProjectName.Equals("BepInEx.Unity.IL2CPP", StringComparison.OrdinalIgnoreCase) ||
        refProjectName.StartsWith("BepInExUnityIl2Cpp", StringComparison.OrdinalIgnoreCase);

    internal static string ExpandSimpleProperties(string rawValue, Dictionary<string, string> properties)
    {
        if (string.IsNullOrEmpty(rawValue) || !rawValue.Contains("$(", StringComparison.Ordinal))
        {
            return rawValue;
        }

        var result = rawValue;
        for (var pass = 0; pass < 3 && result.Contains("$(", StringComparison.Ordinal); pass++)
        {
            var changed = false;
            foreach (var (k, v) in properties)
            {
                var token = $"$({k})";
                if (result.Contains(token, StringComparison.OrdinalIgnoreCase))
                {
                    result = result.Replace(token, v, StringComparison.OrdinalIgnoreCase);
                    changed = true;
                }
            }
            if (!changed)
            {
                break;
            }
        }

        return result;
    }

    private static Dictionary<string, string> LoadCentralPackageVersions(
        string projectDirectory,
        string workspaceBoundaryDir,
        Dictionary<string, string> msbuildProps)
    {
        var versions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var dir in EnumerateAncestorsUpToBoundary(projectDirectory, workspaceBoundaryDir))
        {
            var propsFile = Directory.EnumerateFiles(dir, "*.props", TopDirectoryCaseInsensitive)
                .FirstOrDefault(static f => Path.GetFileName(f).Equals("Directory.Packages.props", StringComparison.OrdinalIgnoreCase));
            if (propsFile is null)
            {
                continue;
            }

            try
            {
                var doc = LoadXmlSafe(propsFile);
                foreach (var el in doc.Descendants())
                {
                    if (!el.Name.LocalName.Equals("PackageVersion", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var id = GetAttributeOrdinalIgnoreCase(el, "Include") ?? GetAttributeOrdinalIgnoreCase(el, "Update");
                    var ver = GetAttributeOrdinalIgnoreCase(el, "Version");
                    if (!string.IsNullOrWhiteSpace(id) && !string.IsNullOrWhiteSpace(ver))
                    {
                        versions.TryAdd(id.Trim(), ExpandSimpleProperties(ver.Trim(), msbuildProps));
                    }
                }
            }
            catch (XmlException)
            {
                // Ignore unreadable optional props here
            }
            break;
        }

        return versions;
    }

    internal static List<(string Path, XDocument Doc)> LoadProjectXmlChain(string csprojPath, string workspaceBoundaryDir)
    {
        var projDir = Path.GetDirectoryName(csprojPath)!;
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ordered = new List<(string Path, XDocument Doc)>();

        // 1. Auto-imported nearest Directory.Build.props
        var autoDirProps = FindNearestAncestorFile(projDir, workspaceBoundaryDir, "Directory.Build.props");
        if (autoDirProps is not null)
        {
            CollectXmlRecursive(autoDirProps, projDir, workspaceBoundaryDir, visited, ordered);
        }

        // 2. Project file + explicit <Import Project="..." />
        CollectXmlRecursive(csprojPath, projDir, workspaceBoundaryDir, visited, ordered);

        // 3. Auto-imported nearest Directory.Build.targets
        var autoDirTargets = FindNearestAncestorFile(projDir, workspaceBoundaryDir, "Directory.Build.targets");
        if (autoDirTargets is not null)
        {
            CollectXmlRecursive(autoDirTargets, projDir, workspaceBoundaryDir, visited, ordered);
        }

        return ordered;
    }

    private static void CollectXmlRecursive(
        string xmlFilePath,
        string projectDir,
        string workspaceBoundaryDir,
        HashSet<string> visited,
        List<(string Path, XDocument Doc)> ordered)
    {
        var full = Path.GetFullPath(xmlFilePath);
        if (!visited.Add(full) || !File.Exists(full))
        {
            return;
        }

        var doc = LoadXmlSafe(full);
        var thisDir = Path.GetDirectoryName(full)!;

        if (doc.Root is not null)
        {
            foreach (var importEl in doc.Root.Elements().Where(static e => e.Name.LocalName.Equals("Import", StringComparison.OrdinalIgnoreCase)))
            {
                var rawProj = GetAttributeOrdinalIgnoreCase(importEl, "Project");
                var resolved = TryResolveImportPath(rawProj, thisDir, projectDir, workspaceBoundaryDir);
                if (resolved is not null && File.Exists(resolved))
                {
                    CollectXmlRecursive(resolved, projectDir, workspaceBoundaryDir, visited, ordered);
                }
            }
        }

        ordered.Add((full, doc));
    }

    private static string? TryResolveImportPath(
        string? rawProjectAttr,
        string currentXmlDir,
        string projectDir,
        string workspaceBoundaryDir)
    {
        if (string.IsNullOrWhiteSpace(rawProjectAttr))
        {
            return null;
        }

        var expanded = rawProjectAttr.Trim()
            .Replace("$(MSBuildThisFileDirectory)", currentXmlDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            .Replace("$(MSBuildProjectDirectory)", projectDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            .Replace("$(ProjectDir)", projectDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            .Replace("$(SolutionDir)", workspaceBoundaryDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

        if (expanded.Contains("GetPathOfFileAbove", StringComparison.OrdinalIgnoreCase) &&
            expanded.Contains("Directory.Build.props", StringComparison.OrdinalIgnoreCase))
        {
            var parent = Directory.GetParent(currentXmlDir)?.FullName;
            return parent is not null ? FindNearestAncestorFile(parent, workspaceBoundaryDir, "Directory.Build.props") : null;
        }

        if (expanded.Contains("$(", StringComparison.Ordinal))
        {
            return null;
        }

        var normalized = expanded
            .Replace('\\', Path.DirectorySeparatorChar)
            .Replace('/', Path.DirectorySeparatorChar);
        return Path.GetFullPath(Path.Combine(currentXmlDir, normalized));
    }

    private static string? FindNearestAncestorFile(string startDir, string boundaryDir, string fileName)
    {
        foreach (var dir in EnumerateAncestorsUpToBoundary(startDir, boundaryDir))
        {
            var match = Directory.EnumerateFiles(dir, "*.*", SearchOption.TopDirectoryOnly)
                .FirstOrDefault(f => Path.GetFileName(f).Equals(fileName, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
            {
                return Path.GetFullPath(match);
            }
        }
        return null;
    }

    internal static string FindWorkspaceBoundary(string startDir)
    {
        var fullStart = Path.TrimEndingDirectorySeparator(Path.GetFullPath(startDir));
        var tempRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));

        var current = fullStart;
        var highestAllowed = fullStart;

        while (!string.IsNullOrEmpty(current))
        {
            if (current.Equals(tempRoot, StringComparison.OrdinalIgnoreCase))
            {
                break;
            }

            highestAllowed = current;

            if (Directory.Exists(Path.Combine(current, ".git")))
            {
                return current;
            }

            var parentDir = Directory.GetParent(current)?.FullName;
            if (string.IsNullOrEmpty(parentDir))
            {
                break;
            }

            var parent = Path.TrimEndingDirectorySeparator(parentDir);
            if (string.IsNullOrEmpty(parent) || parent.Equals(current, StringComparison.OrdinalIgnoreCase))
            {
                break;
            }
            current = parent;
        }

        return highestAllowed;
    }

    internal static IEnumerable<string> EnumerateAncestorsUpToBoundary(string startDir, string boundaryDir)
    {
        var cur = Path.TrimEndingDirectorySeparator(Path.GetFullPath(startDir));
        var bound = Path.TrimEndingDirectorySeparator(Path.GetFullPath(boundaryDir));

        while (!string.IsNullOrEmpty(cur))
        {
            yield return cur;
            if (cur.Equals(bound, StringComparison.OrdinalIgnoreCase))
            {
                yield break;
            }

            var parentDir = Directory.GetParent(cur)?.FullName;
            if (string.IsNullOrEmpty(parentDir))
            {
                yield break;
            }

            var parent = Path.TrimEndingDirectorySeparator(parentDir);
            if (string.IsNullOrEmpty(parent) || parent.Equals(cur, StringComparison.OrdinalIgnoreCase))
            {
                yield break;
            }
            cur = parent;
        }
    }

    internal static IReadOnlyList<string> CollectProjectCSharpFiles(
        string projectDirectory,
        bool enableDefaultCompileItems,
        IEnumerable<(string? RawInclude, string? RawExclude, string? RawRemove, string XmlDirectory)> compileDirectives,
        string workspaceBoundaryDir,
        Dictionary<string, string> msbuildProps)
    {
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (enableDefaultCompileItems && Directory.Exists(projectDirectory))
        {
            foreach (var csFile in EnumerateNonBuildFiles(projectDirectory, "*.cs", excludeNestedProjectDirectories: true))
            {
                files.Add(Path.GetFullPath(csFile));
            }
        }

        foreach (var (rawInclude, rawExclude, rawRemove, xmlDir) in compileDirectives)
        {
            if (!string.IsNullOrWhiteSpace(rawInclude))
            {
                var added = ResolveCompilePatternFiles(rawInclude, xmlDir, projectDirectory, workspaceBoundaryDir, msbuildProps);
                if (!string.IsNullOrWhiteSpace(rawExclude))
                {
                    var excluded = new HashSet<string>(
                        ResolveCompilePatternFiles(rawExclude, xmlDir, projectDirectory, workspaceBoundaryDir, msbuildProps),
                        StringComparer.OrdinalIgnoreCase);
                    added = added.Where(f => !excluded.Contains(f));
                }

                foreach (var f in added)
                {
                    files.Add(f);
                }
            }

            if (!string.IsNullOrWhiteSpace(rawRemove))
            {
                foreach (var removed in ResolveCompilePatternFiles(rawRemove, xmlDir, projectDirectory, workspaceBoundaryDir, msbuildProps))
                {
                    files.Remove(removed);
                }
            }
        }

        return files
            .OrderBy(static f => f, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static IEnumerable<string> ResolveCompilePatternFiles(
        string rawPatterns,
        string xmlDir,
        string projectDirectory,
        string workspaceBoundaryDir,
        Dictionary<string, string> msbuildProps)
    {
        foreach (var rawPiece in rawPatterns.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var expanded = ExpandSimpleProperties(rawPiece, msbuildProps)
                .Replace("$(MSBuildThisFileDirectory)", xmlDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                .Replace("$(MSBuildProjectDirectory)", projectDirectory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                .Replace("$(ProjectDir)", projectDirectory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                .Replace("$(SolutionDir)", workspaceBoundaryDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

            if (string.IsNullOrWhiteSpace(expanded) ||
                expanded.Contains("$(", StringComparison.Ordinal) ||
                expanded.Contains("@(", StringComparison.Ordinal))
            {
                continue;
            }

            var normalized = expanded
                .Replace('\\', Path.DirectorySeparatorChar)
                .Replace('/', Path.DirectorySeparatorChar);

            var firstWildIdx = normalized.IndexOfAny(['*', '?']);
            if (firstWildIdx < 0)
            {
                var candidate = Path.GetFullPath(Path.Combine(xmlDir, normalized));
                if (candidate.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) && File.Exists(candidate))
                {
                    yield return candidate;
                }
                continue;
            }

            var lastSepBeforeWild = normalized.LastIndexOf(Path.DirectorySeparatorChar, firstWildIdx);
            string baseDir;
            if (lastSepBeforeWild < 0)
            {
                baseDir = Path.GetFullPath(xmlDir);
            }
            else
            {
                var prefixSlice = lastSepBeforeWild == 2 && normalized[1] == ':'
                    ? normalized[..3]
                    : normalized[..lastSepBeforeWild];
                baseDir = Path.GetFullPath(Path.Combine(xmlDir, prefixSlice));
            }

            if (!Directory.Exists(baseDir))
            {
                continue;
            }

            var relPattern = (lastSepBeforeWild < 0 ? normalized : normalized[(lastSepBeforeWild + 1)..])
                .Replace(Path.DirectorySeparatorChar, '/');
            var patSegs = relPattern.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (patSegs.Length == 0)
            {
                continue;
            }

            if (patSegs.Length == 1 && patSegs[0] != "**")
            {
                foreach (var f in Directory.EnumerateFiles(baseDir, patSegs[0], TopDirectoryCaseInsensitive))
                {
                    if (f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
                    {
                        yield return Path.GetFullPath(f);
                    }
                }
                continue;
            }

            foreach (var cs in EnumerateNonBuildFiles(baseDir, "*.cs", excludeNestedProjectDirectories: true))
            {
                var fullCs = Path.GetFullPath(cs);
                var relCs = Path.GetRelativePath(baseDir, fullCs)
                    .Replace(Path.DirectorySeparatorChar, '/')
                    .Replace(Path.AltDirectorySeparatorChar, '/');
                var pathSegs = relCs.Split('/', StringSplitOptions.RemoveEmptyEntries);
                if (MatchesGlobSegments(pathSegs, patSegs))
                {
                    yield return fullCs;
                }
            }
        }
    }

    private static bool MatchesGlobSegments(string[] pathSegs, string[] patSegs)
    {
        var pLen = pathSegs.Length;
        var gLen = patSegs.Length;
        var dp = new bool[pLen + 1, gLen + 1];
        dp[pLen, gLen] = true;

        for (var gi = gLen - 1; gi >= 0; gi--)
        {
            if (patSegs[gi] == "**")
            {
                dp[pLen, gi] = dp[pLen, gi + 1];
            }
        }

        for (var pi = pLen - 1; pi >= 0; pi--)
        {
            for (var gi = gLen - 1; gi >= 0; gi--)
            {
                var pat = patSegs[gi];
                if (pat == "**")
                {
                    dp[pi, gi] = dp[pi, gi + 1] || dp[pi + 1, gi];
                }
                else if (System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(pat, pathSegs[pi], ignoreCase: true))
                {
                    dp[pi, gi] = dp[pi + 1, gi + 1];
                }
            }
        }

        return dp[0, 0];
    }

    internal static IEnumerable<string> EnumerateNonBuildFiles(
        string rootDir,
        string searchPattern,
        bool excludeNestedProjectDirectories = false)
    {
        var stack = new Stack<string>();
        stack.Push(Path.GetFullPath(rootDir));

        while (stack.Count > 0)
        {
            var dir = stack.Pop();
            foreach (var file in Directory.EnumerateFiles(dir, searchPattern, TopDirectoryCaseInsensitive))
            {
                yield return file;
            }

            foreach (var sub in Directory.EnumerateDirectories(dir, "*", SearchOption.TopDirectoryOnly))
            {
                var name = Path.GetFileName(sub);
                if (name.Equals("bin", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("obj", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals(".git", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals(".vs", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (excludeNestedProjectDirectories &&
                    Directory.EnumerateFiles(sub, "*.csproj", TopDirectoryCaseInsensitive).Any())
                {
                    continue;
                }

                stack.Push(sub);
            }
        }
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

    private static (int Major, int Minor) ResolveExpectedSptMajorMinor(string? spt5Dir)
    {
        if (!string.IsNullOrWhiteSpace(spt5Dir) && Directory.Exists(spt5Dir))
        {
            string[] candidates =
            [
                Path.Combine(spt5Dir, "BepInEx", "patchers", "sptushonka-prepatch.dll"),
                Path.Combine(spt5Dir, "BepInEx", "plugins", "sptushonka", "SPTushonka.Common.dll"),
            ];

            foreach (var cand in candidates)
            {
                if (!File.Exists(cand))
                {
                    continue;
                }

                try
                {
                    using var idx = InteropAssemblyIndex.Load(cand);
                    if (idx.MetadataReader.IsAssembly)
                    {
                        var ver = idx.MetadataReader.GetAssemblyDefinition().Version;
                        if (ver.Major >= 5)
                        {
                            return (ver.Major, ver.Minor);
                        }
                    }
                }
                catch (Exception ex) when (ex is IOException or BadImageFormatException or InvalidDataException)
                {
                    // Fall back to default 5.0
                }
            }
        }

        return (5, 0);
    }

    private static (ScanCapabilities Capabilities, UpstreamBaselineDrift? UpstreamBaseline) ResolveSpt5Context(string? spt5Dir)
    {
        if (string.IsNullOrWhiteSpace(spt5Dir) || !Directory.Exists(spt5Dir))
        {
            return (new ScanCapabilities(false, false, false, false), null);
        }

        using var universe = InteropUniverse.Open(spt5Dir, loadNativeMaps: false);
        return (universe.Capabilities, universe.UpstreamBaseline);
    }

    private static XDocument LoadXmlSafe(string filePath)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
        };
        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var reader = XmlReader.Create(fs, settings);
        return XDocument.Load(reader, LoadOptions.PreserveWhitespace | LoadOptions.SetLineInfo);
    }

    private static (int? Line, int? Column) GetXmlLocation(XObject? node)
    {
        if (node is IXmlLineInfo info && info.HasLineInfo() && info.LineNumber >= 1)
        {
            var col = info.LinePosition >= 1 ? info.LinePosition : (int?)null;
            return (info.LineNumber, col);
        }

        return (null, null);
    }

    internal static string? GetAttributeOrdinalIgnoreCase(XElement element, string attributeName) =>
        element.Attributes()
            .FirstOrDefault(a => a.Name.LocalName.Equals(attributeName, StringComparison.OrdinalIgnoreCase))
            ?.Value;
}
