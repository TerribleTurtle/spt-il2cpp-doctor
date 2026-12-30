using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace SptIl2CppDoctor.Core.Analysis;

public static partial class ProjectHealthAnalyzer
{
    internal sealed record ProjectOutputPathSpec(string RawValue, string DefiningDirectory);

    internal sealed record ProjectOutputLayout(
        IReadOnlyList<ProjectOutputPathSpec> OutputPaths,
        IReadOnlyList<ProjectOutputPathSpec> BaseOutputPaths,
        bool UseArtifactsOutput,
        string? UseArtifactsOutputDirectory,
        IReadOnlyList<ProjectOutputPathSpec> ArtifactsPaths,
        IReadOnlyList<string> XmlChainPaths)
    {
        public static ProjectOutputLayout Empty { get; } = new([], [], false, null, [], []);
    }

    private static readonly ConditionalWeakTable<DiscoveredProject, ProjectOutputLayout> ProjectOutputLayouts = new();

    internal static ProjectOutputLayout GetOutputLayout(DiscoveredProject project) =>
        ProjectOutputLayouts.TryGetValue(project, out var layout) ? layout : ProjectOutputLayout.Empty;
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
            var skippedMalformedCount = 0;

            var slnFiles = Directory.EnumerateFiles(fullDir, "*.*", SearchOption.TopDirectoryOnly)
                .Where(static f => f.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase) ||
                                   f.EndsWith(".sln", StringComparison.OrdinalIgnoreCase))
                .OrderBy(static f => f, StringComparer.OrdinalIgnoreCase)
                .ToArray();

            foreach (var sln in slnFiles)
            {
                if (TryReadSolutionProjects(sln, boundary, out var slnProjs, out _, skipMalformedProjects: true))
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
                if (discoveredProj.HasInvalidXml)
                {
                    skippedMalformedCount++;
                    continue;
                }

                if (!discoveredProj.IsTestOrBenchmarkProject && !discoveredProj.IsStandaloneExecutableUtility)
                {
                    combined.Add(discoveredProj);
                }
            }

            if (combined.Count == 0)
            {
                error = skippedMalformedCount > 0
                    ? $"Directory '{targetPath}' contains {skippedMalformedCount} empty or malformed .csproj file(s) and zero valid project manifests."
                    : $"Directory '{targetPath}' contains zero .sln, .slnx, or .csproj manifests.";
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
        out string? error,
        bool skipMalformedProjects = false)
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
                    !relPath.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) ||
                    IsUnsafeUncOrDevicePath(relPath))
                {
                    continue;
                }

                var normalizedRel = relPath.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
                string absProj;
                try
                {
                    absProj = Path.GetFullPath(Path.Combine(slnDir, normalizedRel));
                }
                catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
                {
                    continue;
                }
                if (File.Exists(absProj) && seen.Add(absProj))
                {
                    var proj = BuildDiscoveredProject(absProj, workspaceBoundaryDir, discoveryRootDir: slnDir);
                    if (skipMalformedProjects && proj.HasInvalidXml)
                    {
                        continue;
                    }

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
                var rawRelPath = m.Groups[1].Value;
                if (IsUnsafeUncOrDevicePath(rawRelPath))
                {
                    continue;
                }

                var relPath = rawRelPath
                    .Replace('\\', Path.DirectorySeparatorChar)
                    .Replace('/', Path.DirectorySeparatorChar);
                string absProj;
                try
                {
                    absProj = Path.GetFullPath(Path.Combine(slnDir, relPath));
                }
                catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
                {
                    continue;
                }
                if (File.Exists(absProj) && seen.Add(absProj))
                {
                    var proj = BuildDiscoveredProject(absProj, workspaceBoundaryDir, discoveryRootDir: slnDir);
                    if (skipMalformedProjects && proj.HasInvalidXml)
                    {
                        continue;
                    }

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
        string? discoveryRootDir = null) =>
        BuildDiscoveredProjectCore(
            csprojPath,
            workspaceBoundaryDir,
            discoveryRootDir,
            visitedProjects: null,
            depth: 0);

    private static DiscoveredProject BuildDiscoveredProjectCore(
        string csprojPath,
        string workspaceBoundaryDir,
        string? discoveryRootDir,
        HashSet<string>? visitedProjects,
        int depth)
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
        var hasClientRef = false;
        var hasInvalidXml = false;
        var tfms = new List<string>();
        var outputPathSpecs = new List<ProjectOutputPathSpec>();
        var baseOutputPathSpecs = new List<ProjectOutputPathSpec>();
        var useArtifactsOutput = false;
        string? useArtifactsOutputDir = null;
        var artifactsPathSpecs = new List<ProjectOutputPathSpec>();
        IReadOnlyList<string> xmlChainPaths = [fullPath];

        try
        {
            var xmlChain = LoadProjectXmlChain(fullPath, workspaceBoundaryDir);
            xmlChainPaths = xmlChain.Select(static x => x.Path).ToArray();
            var branchCtx = BuildActiveBranchContext(xmlChain);
            var msbuildProps = branchCtx.Properties;
            var conditionEvalProps = branchCtx.ConditionEvalProperties;
            var customItems = CollectSimpleMsBuildItems(xmlChain, msbuildProps, conditionEvalProps);
            var centralPackageVersions = LoadCentralPackageVersions(projDir, workspaceBoundaryDir, msbuildProps, conditionEvalProps);

            var isWebSdk = false;
            var isDesktopOrToolSdk = false;
            var usesDesktopUiFramework = false;
            var hasDesktopOrToolPackageRef = false;
            var hasUnityEditorRef = false;
            var hasUnityEditorDefine = false;
            var hasSptOrBepInExOrHarmonyRef = false;
            var hasServerRef = false;
            var hasDedicatedServerFrameworkRef = false;
            var hasLegacy41Refs = false;
            var hasModEcosystemRef = false;
            var hasExplicitAssemblyName = false;
            string? outputType = null;
            var referencedCsprojPaths = new List<string>();

            foreach (var (xmlPath, doc) in xmlChain)
            {
                var xmlDir = Path.GetDirectoryName(xmlPath)!;
                if (doc.Root is { } root)
                {
                    var sdk = GetAttributeOrdinalIgnoreCase(root, "Sdk");
                    if (sdk is not null)
                    {
                        if (sdk.Equals("Microsoft.NET.Sdk.Web", StringComparison.OrdinalIgnoreCase))
                        {
                            isWebSdk = true;
                        }
                        else if (IsNonModDesktopOrToolSdk(sdk))
                        {
                            isDesktopOrToolSdk = true;
                        }
                    }
                }

                foreach (var el in doc.Descendants())
                {
                    if (IsInsideMsBuildTarget(el))
                    {
                        continue;
                    }

                    var local = el.Name.LocalName;
                    var isTfmElement = local.Equals("TargetFramework", StringComparison.OrdinalIgnoreCase) ||
                                       local.Equals("TargetFrameworks", StringComparison.OrdinalIgnoreCase);
                    if (EvaluateElementConditionChain(el, conditionEvalProps, excludeTargetFrameworkProperty: isTfmElement) == MsBuildConditionResult.False)
                    {
                        continue;
                    }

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
                    else if (local.Equals("UseWPF", StringComparison.OrdinalIgnoreCase) ||
                             local.Equals("UseWindowsForms", StringComparison.OrdinalIgnoreCase) ||
                             local.Equals("UseMaui", StringComparison.OrdinalIgnoreCase))
                    {
                        var val = ExpandSimpleProperties(el.Value.Trim(), msbuildProps);
                        if (string.Equals(val, "true", StringComparison.OrdinalIgnoreCase))
                        {
                            usesDesktopUiFramework = true;
                        }
                    }
                    else if (local.Equals("FrameworkReference", StringComparison.OrdinalIgnoreCase))
                    {
                        var inc = GetAttributeOrdinalIgnoreCase(el, "Include")?.Trim();
                        if (!string.IsNullOrWhiteSpace(inc) &&
                            inc.StartsWith("Microsoft.WindowsDesktop.App", StringComparison.OrdinalIgnoreCase))
                        {
                            usesDesktopUiFramework = true;
                        }
                    }
                    else if (local.Equals("DefineConstants", StringComparison.OrdinalIgnoreCase) &&
                             EvaluateElementConditionChain(el, conditionEvalProps) == MsBuildConditionResult.True)
                    {
                        var expandedDefs = ExpandSimpleProperties(el.Value, msbuildProps);
                        foreach (var def in expandedDefs.Split([';', ',', ' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        {
                            if (def.Equals("UNITY_EDITOR", StringComparison.Ordinal))
                            {
                                hasUnityEditorDefine = true;
                            }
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
                    else if (local.Equals("OutputPath", StringComparison.OrdinalIgnoreCase))
                    {
                        var val = ExpandSimpleProperties(el.Value.Trim(), msbuildProps);
                        if (!string.IsNullOrWhiteSpace(val))
                        {
                            if (!HasMsBuildCondition(el))
                            {
                                outputPathSpecs.Clear();
                            }

                            AddUniqueOutputSpec(outputPathSpecs, new ProjectOutputPathSpec(val, xmlDir));
                        }
                    }
                    else if (local.Equals("BaseOutputPath", StringComparison.OrdinalIgnoreCase))
                    {
                        var val = ExpandSimpleProperties(el.Value.Trim(), msbuildProps);
                        if (!string.IsNullOrWhiteSpace(val))
                        {
                            if (!HasMsBuildCondition(el))
                            {
                                baseOutputPathSpecs.Clear();
                            }

                            AddUniqueOutputSpec(baseOutputPathSpecs, new ProjectOutputPathSpec(val, xmlDir));
                        }
                    }
                    else if (local.Equals("UseArtifactsOutput", StringComparison.OrdinalIgnoreCase))
                    {
                        var val = ExpandSimpleProperties(el.Value.Trim(), msbuildProps);
                        if (bool.TryParse(val, out var parsedArtifacts))
                        {
                            if (!HasMsBuildCondition(el))
                            {
                                useArtifactsOutput = parsedArtifacts;
                                useArtifactsOutputDir = parsedArtifacts ? xmlDir : null;
                            }
                            else if (parsedArtifacts)
                            {
                                useArtifactsOutput = true;
                                useArtifactsOutputDir ??= xmlDir;
                            }
                        }
                    }
                    else if (local.Equals("ArtifactsPath", StringComparison.OrdinalIgnoreCase))
                    {
                        var val = ExpandSimpleProperties(el.Value.Trim(), msbuildProps);
                        if (!string.IsNullOrWhiteSpace(val))
                        {
                            if (!HasMsBuildCondition(el))
                            {
                                artifactsPathSpecs.Clear();
                            }

                            AddUniqueOutputSpec(artifactsPathSpecs, new ProjectOutputPathSpec(val, xmlDir));
                        }
                    }
                    else if (isTfmElement)
                    {
                        var expandedTfm = ExpandSimpleProperties(el.Value, msbuildProps);
                        var resolvedPieces = expandedTfm
                            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                            .Where(static piece => !piece.Contains("$(", StringComparison.Ordinal))
                            .ToArray();
                        if (resolvedPieces.Length > 0 && !HasMsBuildCondition(el))
                        {
                            tfms.Clear();
                        }

                        foreach (var piece in resolvedPieces)
                        {
                            tfms.Add(piece);
                        }
                    }
                    else if (local.Equals("PackageReference", StringComparison.OrdinalIgnoreCase))
                    {
                        var id = (GetAttributeOrdinalIgnoreCase(el, "Include") ?? GetAttributeOrdinalIgnoreCase(el, "Update"))?.Trim();
                        if (string.IsNullOrEmpty(id))
                        {
                            continue;
                        }

                        var ver = GetAttributeOrdinalIgnoreCase(el, "VersionOverride")
                                  ?? el.Elements().FirstOrDefault(static c => c.Name.LocalName.Equals("VersionOverride", StringComparison.OrdinalIgnoreCase))?.Value
                                  ?? GetAttributeOrdinalIgnoreCase(el, "Version")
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

                        if (IsNonModDesktopOrToolPackage(id))
                        {
                            hasDesktopOrToolPackageRef = true;
                        }

                        if (IsUnityEditorReference(id))
                        {
                            hasUnityEditorRef = true;
                        }

                        if (IsServerPackageOrReference(id))
                        {
                            hasServerRef = true;
                            hasDedicatedServerFrameworkRef = true;
                        }
                        else if (IsServerOnlySptushonkaPackage(id))
                        {
                            hasServerRef = true;
                        }

                        if (IsDefiniteClientPackageReference(id))
                        {
                            hasClientRef = true;
                        }

                        if (IsNonUnityEngineSptModIdentifier(id))
                        {
                            hasSptOrBepInExOrHarmonyRef = true;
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
                        var expandedInc = rawInc is not null ? ExpandSimpleProperties(rawInc, msbuildProps) : null;
                        var rawHint = el.Elements()
                            .FirstOrDefault(static c => c.Name.LocalName.Equals("HintPath", StringComparison.OrdinalIgnoreCase))
                            ?.Value.Trim();
                        var expandedHint = rawHint is not null ? ExpandSimpleProperties(rawHint, msbuildProps) : null;

                        if (ContainsLegacyMonoManagedPath(expandedHint) || ContainsLegacyMonoManagedPath(expandedInc))
                        {
                            hasLegacy41Refs = true;
                            hasModEcosystemRef = true;
                            hasSptOrBepInExOrHarmonyRef = true;
                        }

                        if (ContainsIl2CppClientPathHint(expandedInc) || ContainsIl2CppClientPathHint(expandedHint))
                        {
                            hasClientRef = true;
                            hasModEcosystemRef = true;
                            hasSptOrBepInExOrHarmonyRef = true;
                        }

                        if (ContainsModEcosystemPathHint(expandedInc) || ContainsModEcosystemPathHint(expandedHint))
                        {
                            hasModEcosystemRef = true;
                        }

                        foreach (var refName in ExpandReferenceIncludeNames(rawInc, customItems, msbuildProps))
                        {
                            if (allowTestSkip && IsTestOrBenchmarkPackageOrReference(refName))
                            {
                                isTestOrBenchmark = true;
                            }

                            if (IsUnityEditorReference(refName))
                            {
                                hasUnityEditorRef = true;
                            }

                            if (IsServerPackageOrReference(refName))
                            {
                                hasServerRef = true;
                                hasDedicatedServerFrameworkRef = true;
                            }

                            if (IsDefiniteClientAssemblyReference(refName))
                            {
                                hasClientRef = true;
                            }

                            if (IsNonUnityEngineSptModIdentifier(refName))
                            {
                                hasSptOrBepInExOrHarmonyRef = true;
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
                        var refOutputAsm = GetAttributeOrdinalIgnoreCase(el, "ReferenceOutputAssembly")
                                           ?? el.Elements().FirstOrDefault(static c => c.Name.LocalName.Equals("ReferenceOutputAssembly", StringComparison.OrdinalIgnoreCase))?.Value;
                        if (!string.IsNullOrWhiteSpace(refOutputAsm))
                        {
                            refOutputAsm = ExpandSimpleProperties(refOutputAsm.Trim(), msbuildProps);
                        }

                        // Build-order-only ProjectReferences (e.g. Microsoft.NET.Sdk.Web server projects building a sibling client mod)
                        // do not reference the client assembly and must not flip isDedicatedServer to false.
                        if (string.Equals(refOutputAsm, "false", StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        var inc = GetAttributeOrdinalIgnoreCase(el, "Include");
                        if (!string.IsNullOrWhiteSpace(inc))
                        {
                            var refFile = Path.GetFileNameWithoutExtension(inc.Trim().Replace('\\', '/'));
                            if (IsIl2CppStubProjectReferenceName(refFile))
                            {
                                hasClientRef = true;
                                hasModEcosystemRef = true;
                                hasSptOrBepInExOrHarmonyRef = true;
                            }
                            else if (IsModEcosystemReferenceIdentifier(refFile))
                            {
                                hasModEcosystemRef = true;
                                if (IsNonUnityEngineSptModIdentifier(refFile))
                                {
                                    hasSptOrBepInExOrHarmonyRef = true;
                                }
                            }

                            var resolvedRefProj = TryResolveProjectReferencePath(inc, xmlDir, projDir, workspaceBoundaryDir, msbuildProps);
                            if (resolvedRefProj is not null && File.Exists(resolvedRefProj))
                            {
                                referencedCsprojPaths.Add(resolvedRefProj);
                            }
                        }
                    }
                }
            }

            if (branchCtx.HasNet10Branch)
            {
                tfms = tfms.Where(IsNet10TargetFramework).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            }

            // Check obj/project.assets.json for restored IL2CPP client packages (covers transitive NuGet/ProjectReference restore graphs),
            // skipping dedicated server projects whose build-order ProjectReferences can still appear in restore graphs.
            if (!hasClientRef && !isWebSdk && !hasDedicatedServerFrameworkRef && HasIl2CppClientPackagesInProjectAssets(projDir))
            {
                hasClientRef = true;
                hasModEcosystemRef = true;
                hasSptOrBepInExOrHarmonyRef = true;
            }

            // Propagate IL2CPP client classification transitively across <ProjectReference> chains (cycle-safe, bounded depth).
            if ((!hasClientRef || !hasModEcosystemRef) && referencedCsprojPaths.Count > 0 && depth < 16)
            {
                visitedProjects ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                visitedProjects.Add(fullPath);

                foreach (var refProjPath in referencedCsprojPaths)
                {
                    if (!visitedProjects.Add(refProjPath))
                    {
                        continue;
                    }

                    var refProj = BuildDiscoveredProjectCore(
                        refProjPath,
                        workspaceBoundaryDir,
                        discoveryRootDir: null,
                        visitedProjects,
                        depth + 1);
                    if (refProj.HasClientReferences || refProj.IsNet10ClientProject)
                    {
                        hasClientRef = true;
                        hasModEcosystemRef = true;
                        hasSptOrBepInExOrHarmonyRef = true;
                        break;
                    }

                    if (!refProj.IsStandaloneExecutableUtility && (refProj.IsLegacy41Manifest || refProj.IsDedicatedServerMod))
                    {
                        hasModEcosystemRef = true;
                        hasSptOrBepInExOrHarmonyRef = true;
                    }
                }
            }

            isDedicatedServer = (isWebSdk || hasServerRef) && !hasClientRef;

            var isUnityEditorOnlyHelper = allowTestSkip &&
                                          (hasUnityEditorRef || hasUnityEditorDefine) &&
                                          !hasSptOrBepInExOrHarmonyRef &&
                                          !hasServerRef;

            var isDesktopOrToolLibrary = allowTestSkip &&
                                         !isDedicatedServer &&
                                         !isTestOrBenchmark &&
                                         !hasModEcosystemRef &&
                                         (isDesktopOrToolSdk || usesDesktopUiFramework || hasDesktopOrToolPackageRef);

            var targetsNet10 = tfms.Any(IsNet10TargetFramework);
            var hasLegacyPreNet6Tfm = tfms.Any(IsLegacyPreNet6TargetFramework);
            var isExecutableOutput = string.Equals(outputType, "Exe", StringComparison.OrdinalIgnoreCase) ||
                                     string.Equals(outputType, "WinExe", StringComparison.OrdinalIgnoreCase);

            isStandaloneExecutableUtility = (allowTestSkip &&
                                             !isDedicatedServer &&
                                             !isTestOrBenchmark &&
                                             isExecutableOutput &&
                                             !hasModEcosystemRef) ||
                                            isDesktopOrToolLibrary ||
                                            isUnityEditorOnlyHelper;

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
            hasInvalidXml = true;
        }

        var discoveredProject = new DiscoveredProject(
            fullPath,
            projName,
            asmName,
            projDir,
            isDedicatedServer,
            isTestOrBenchmark,
            isNet10Client,
            isLegacy41Manifest,
            suppressesBuildOutput,
            isStandaloneExecutableUtility,
            hasClientRef,
            hasInvalidXml,
            tfms);

        ProjectOutputLayouts.AddOrUpdate(
            discoveredProject,
            new ProjectOutputLayout(
                outputPathSpecs,
                baseOutputPathSpecs,
                useArtifactsOutput,
                useArtifactsOutputDir,
                artifactsPathSpecs,
                xmlChainPaths));

        return discoveredProject;
    }

    private static void AddUniqueOutputSpec(List<ProjectOutputPathSpec> list, ProjectOutputPathSpec candidate)
    {
        foreach (var existing in list)
        {
            if (string.Equals(existing.RawValue, candidate.RawValue, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(existing.DefiningDirectory, candidate.DefiningDirectory, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
        }

        list.Add(candidate);
    }

    private static string? TryResolveProjectReferencePath(
        string? rawInclude,
        string currentXmlDir,
        string projectDir,
        string workspaceBoundaryDir,
        Dictionary<string, string> msbuildProps)
    {
        if (string.IsNullOrWhiteSpace(rawInclude))
        {
            return null;
        }

        var expanded = ExpandSimpleProperties(rawInclude.Trim(), msbuildProps)
            .Replace("$(MSBuildThisFileDirectory)", currentXmlDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            .Replace("$(MSBuildProjectDirectory)", projectDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            .Replace("$(ProjectDir)", projectDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            .Replace("$(SolutionDir)", workspaceBoundaryDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

        if (expanded.Contains("$(", StringComparison.Ordinal) ||
            expanded.Contains("@(", StringComparison.Ordinal) ||
            IsUnsafeUncOrDevicePath(expanded))
        {
            return null;
        }

        var normalized = expanded
            .Replace('\\', Path.DirectorySeparatorChar)
            .Replace('/', Path.DirectorySeparatorChar);
        try
        {
            return Path.GetFullPath(Path.Combine(currentXmlDir, normalized));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private static bool HasIl2CppClientPackagesInProjectAssets(string projectDir)
    {
        var assetsPath = Path.Combine(projectDir, "obj", "project.assets.json");
        if (!File.Exists(assetsPath))
        {
            return false;
        }

        try
        {
            using var stream = File.OpenRead(assetsPath);
            using var doc = JsonDocument.Parse(stream);
            var root = doc.RootElement;

            if (root.TryGetProperty("targets", out var targetsObj) && targetsObj.ValueKind == JsonValueKind.Object)
            {
                foreach (var targetProp in targetsObj.EnumerateObject())
                {
                    if (!targetProp.Name.StartsWith("net10.0", StringComparison.OrdinalIgnoreCase) ||
                        targetProp.Value.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    foreach (var pkgProp in targetProp.Value.EnumerateObject())
                    {
                        var slashIdx = pkgProp.Name.IndexOf('/', StringComparison.Ordinal);
                        var pkgId = slashIdx > 0 ? pkgProp.Name[..slashIdx] : pkgProp.Name;
                        if (IsIl2CppClientAssetsPackageId(pkgId))
                        {
                            return true;
                        }
                    }
                }
            }

            if (root.TryGetProperty("libraries", out var librariesObj) && librariesObj.ValueKind == JsonValueKind.Object)
            {
                foreach (var libProp in librariesObj.EnumerateObject())
                {
                    var slashIdx = libProp.Name.IndexOf('/', StringComparison.Ordinal);
                    var libId = slashIdx > 0 ? libProp.Name[..slashIdx] : libProp.Name;
                    if (IsIl2CppClientAssetsPackageId(libId))
                    {
                        return true;
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // Optional restore cache fallback only
        }

        return false;
    }

    private static bool IsIl2CppClientAssetsPackageId(string packageId) =>
        packageId.Equals("BepInEx.Unity.IL2CPP", StringComparison.OrdinalIgnoreCase) ||
        packageId.Equals("SPTushonka.Modules", StringComparison.OrdinalIgnoreCase) ||
        packageId.Equals("EscapeFromTushonka.GameLibs", StringComparison.OrdinalIgnoreCase) ||
        packageId.Equals("SPTushonka.Analyzers.IL2CPP", StringComparison.OrdinalIgnoreCase) ||
        packageId.StartsWith("Il2CppInterop.", StringComparison.OrdinalIgnoreCase) ||
        packageId.Equals("UnityEngine.Modules.IL2CPP", StringComparison.OrdinalIgnoreCase);

    internal static bool IsNet10TargetFramework(string tfm) =>
        tfm.Equals("net10.0", StringComparison.OrdinalIgnoreCase) ||
        tfm.StartsWith("net10.0-", StringComparison.OrdinalIgnoreCase);

    internal static bool TryParseModernCoreClrMajorVersion(string tfm, out int majorVersion)
    {
        majorVersion = 0;
        if (string.IsNullOrWhiteSpace(tfm))
        {
            return false;
        }

        var trimmed = tfm.Trim();
        var dashIdx = trimmed.IndexOf('-', StringComparison.Ordinal);
        var baseTfm = dashIdx > 0 ? trimmed[..dashIdx] : trimmed;

        if (!baseTfm.StartsWith("net", StringComparison.OrdinalIgnoreCase) ||
            !baseTfm.EndsWith(".0", StringComparison.OrdinalIgnoreCase) ||
            baseTfm.Length < 6)
        {
            return false;
        }

        var majorSlice = baseTfm.AsSpan(3, baseTfm.Length - 5);
        if (!int.TryParse(majorSlice, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var parsed) ||
            parsed < 6 ||
            parsed > 10)
        {
            return false;
        }

        majorVersion = parsed;
        return true;
    }

    internal static bool IsModernCoreClrTargetFramework(string tfm) =>
        TryParseModernCoreClrMajorVersion(tfm, out _);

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
        id.StartsWith("SPTarkov.", StringComparison.OrdinalIgnoreCase) ||
        id.Equals("SPTushonka.DI", StringComparison.OrdinalIgnoreCase);

    private static bool IsNonModDesktopOrToolSdk(string sdk) =>
        sdk.Equals("Microsoft.NET.Sdk.WindowsDesktop", StringComparison.OrdinalIgnoreCase) ||
        sdk.Equals("Microsoft.NET.Sdk.Razor", StringComparison.OrdinalIgnoreCase) ||
        sdk.Equals("Microsoft.NET.Sdk.BlazorWebAssembly", StringComparison.OrdinalIgnoreCase) ||
        sdk.Equals("Microsoft.NET.Sdk.Worker", StringComparison.OrdinalIgnoreCase);

    private static bool IsNonModDesktopOrToolPackage(string id) =>
        id.Equals("Avalonia", StringComparison.OrdinalIgnoreCase) ||
        id.StartsWith("Avalonia.", StringComparison.OrdinalIgnoreCase) ||
        id.Equals("Wpf.Ui", StringComparison.OrdinalIgnoreCase) ||
        id.Equals("MahApps.Metro", StringComparison.OrdinalIgnoreCase) ||
        id.StartsWith("MaterialDesign", StringComparison.OrdinalIgnoreCase) ||
        id.Equals("HandyControl", StringComparison.OrdinalIgnoreCase) ||
        id.Equals("Eto.Forms", StringComparison.OrdinalIgnoreCase) ||
        id.StartsWith("Photino.", StringComparison.OrdinalIgnoreCase) ||
        id.Equals("Spectre.Console", StringComparison.OrdinalIgnoreCase) ||
        id.Equals("System.CommandLine", StringComparison.OrdinalIgnoreCase) ||
        id.Equals("CliWrap", StringComparison.OrdinalIgnoreCase) ||
        id.Equals("AssetsTools.NET", StringComparison.OrdinalIgnoreCase) ||
        id.StartsWith("AssetsTools.NET.", StringComparison.OrdinalIgnoreCase) ||
        id.Equals("CommunityToolkit.Mvvm", StringComparison.OrdinalIgnoreCase);

    private static bool IsUnityEditorReference(string id) =>
        id.Equals("UnityEditor", StringComparison.OrdinalIgnoreCase) ||
        id.StartsWith("UnityEditor.", StringComparison.OrdinalIgnoreCase);

    private static bool IsNonUnityEngineSptModIdentifier(string id) =>
        id.StartsWith("BepInEx", StringComparison.OrdinalIgnoreCase) ||
        id.StartsWith("EscapeFromTushonka", StringComparison.OrdinalIgnoreCase) ||
        id.StartsWith("Il2CppInterop", StringComparison.OrdinalIgnoreCase) ||
        id.StartsWith("Assembly-CSharp", StringComparison.OrdinalIgnoreCase) ||
        id.StartsWith("SPTushonka.", StringComparison.OrdinalIgnoreCase) ||
        id.StartsWith("SPTarkov.", StringComparison.OrdinalIgnoreCase) ||
        id.StartsWith("SPT.", StringComparison.OrdinalIgnoreCase) ||
        id.StartsWith("spt-", StringComparison.OrdinalIgnoreCase) ||
        id.StartsWith("Aki.", StringComparison.OrdinalIgnoreCase) ||
        id.Equals("0Harmony", StringComparison.OrdinalIgnoreCase) ||
        id.StartsWith("HarmonyX", StringComparison.OrdinalIgnoreCase) ||
        id.StartsWith("Lib.Harmony", StringComparison.OrdinalIgnoreCase);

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

    private static bool ContainsIl2CppClientPathHint(string? rawValue)
    {
        if (string.IsNullOrWhiteSpace(rawValue))
        {
            return false;
        }

        var normalized = rawValue.Replace('\\', '/');
        return normalized.Contains("BepInEx/interop", StringComparison.OrdinalIgnoreCase) ||
               normalized.Contains("BepInEx/plugins/sptushonka", StringComparison.OrdinalIgnoreCase);
    }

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
            TryParseLeadingMajor(version, out var maj) &&
            maj < 6)
        {
            fix = "Upgrade Mono BepInEx 5 to 'BepInEx.Unity.IL2CPP' (6.0.0-be.*) from nuget.sp-tushonka.com.";
            return true;
        }

        if (pkgId.Equals("UnityEngine.Modules", StringComparison.OrdinalIgnoreCase))
        {
            fix = "Replace Mono 'UnityEngine.Modules' with 'UnityEngine.Modules.IL2CPP' (or 'EscapeFromTushonka.GameLibs') from nuget.sp-tushonka.com.";
            return true;
        }

        if (pkgId.Equals("EscapeFromTushonka.GameLibs", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(version) &&
            TryParseLeadingMajor(version, out var gmaj) &&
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
