using System.Text.Json;
using System.Xml.Linq;
using SptIl2CppDoctor.Core.Metadata;
using SptIl2CppDoctor.Core.Models;

namespace SptIl2CppDoctor.Core.Analysis;

public static partial class ProjectHealthAnalyzer
{
    private static readonly HashSet<string> DegradedInteropThirdPartyAssemblyNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Newtonsoft.Json",
        "ZLogger",
        "Utf8StringInterpolation",
        "websocket-sharp",
    };

    internal sealed record PackageReferenceInfo(
        string Id,
        string? ExcludeAssets,
        string? IncludeAssets,
        string FilePath,
        int? Line,
        int? Column);

    internal sealed record OutputCopyItemInfo(
        string ItemType,
        string RawInclude,
        string? LinkOrTargetPath,
        string XmlDirectory,
        string FilePath,
        int? Line,
        int? Column);

    internal sealed record DirectInteropReferenceInfo(
        string ReferenceName,
        string InteropPath,
        bool HasExplicitPrivateFalse,
        string FilePath,
        int? Line,
        int? Column);

    internal static bool ContainsBepInExInteropPath(string? expandedPath) =>
        !string.IsNullOrWhiteSpace(expandedPath) &&
        (expandedPath.Contains(@"BepInEx\interop\", StringComparison.OrdinalIgnoreCase) ||
         expandedPath.Contains("BepInEx/interop/", StringComparison.OrdinalIgnoreCase));

    internal static bool IsKnownDegradedInteropCollisionName(string assemblyShortName) =>
        !string.IsNullOrWhiteSpace(assemblyShortName) &&
        DegradedInteropThirdPartyAssemblyNames.Contains(MethodAddressDb.NormalizeShortAssemblyName(assemblyShortName));

    private static bool TryGetDegradedCollidingAssemblyName(string packageId, out string assemblyShortName)
    {
        if (packageId.Equals("Newtonsoft.Json", StringComparison.OrdinalIgnoreCase))
        {
            assemblyShortName = "Newtonsoft.Json";
            return true;
        }

        if (packageId.Equals("ZLogger", StringComparison.OrdinalIgnoreCase))
        {
            assemblyShortName = "ZLogger";
            return true;
        }

        if (packageId.Equals("Utf8StringInterpolation", StringComparison.OrdinalIgnoreCase))
        {
            assemblyShortName = "Utf8StringInterpolation";
            return true;
        }

        if (packageId.Equals("WebSocketSharp", StringComparison.OrdinalIgnoreCase) ||
            packageId.Equals("websocket-sharp", StringComparison.OrdinalIgnoreCase) ||
            packageId.StartsWith("WebSocketSharp-", StringComparison.OrdinalIgnoreCase) ||
            packageId.StartsWith("WebSocketSharp.", StringComparison.OrdinalIgnoreCase))
        {
            assemblyShortName = "websocket-sharp";
            return true;
        }

        assemblyShortName = string.Empty;
        return false;
    }

    private static bool IsSptPlatformPackageId(string packageId) =>
        packageId.StartsWith("EscapeFromTushonka.", StringComparison.OrdinalIgnoreCase) ||
        packageId.Equals("UnityEngine.Modules.IL2CPP", StringComparison.OrdinalIgnoreCase) ||
        packageId.Equals("UnityEngine.Modules", StringComparison.OrdinalIgnoreCase) ||
        packageId.StartsWith("Il2CppInterop.", StringComparison.OrdinalIgnoreCase) ||
        packageId.StartsWith("BepInEx.", StringComparison.OrdinalIgnoreCase) ||
        packageId.StartsWith("SPTushonka.", StringComparison.OrdinalIgnoreCase) ||
        packageId.Equals("HarmonyX", StringComparison.OrdinalIgnoreCase);

    private static bool IsIlRepackOrIlMergePackage(string packageId) =>
        packageId.Equals("ILRepack", StringComparison.OrdinalIgnoreCase) ||
        packageId.StartsWith("ILRepack.", StringComparison.OrdinalIgnoreCase) ||
        packageId.Equals("ILMerge", StringComparison.OrdinalIgnoreCase) ||
        packageId.StartsWith("ILMerge.", StringComparison.OrdinalIgnoreCase) ||
        packageId.Equals("MSBuild.ILMerge.Task", StringComparison.OrdinalIgnoreCase);

    private static bool IsCopyToOutputDirectoryActive(string? rawValue) =>
        !string.IsNullOrWhiteSpace(rawValue) &&
        (rawValue.Equals("Always", StringComparison.OrdinalIgnoreCase) ||
         rawValue.Equals("PreserveNewest", StringComparison.OrdinalIgnoreCase));

    private static HashSet<string> ParseAssetTokenSet(string? rawAssets)
    {
        var tokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(rawAssets))
        {
            return tokens;
        }

        foreach (var token in rawAssets.Split([';', ',', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            tokens.Add(token);
        }

        return tokens;
    }

    private static void AuditInteropAssemblyShadow(
        DiscoveredProject project,
        Dictionary<string, string> msbuildProps,
        IReadOnlyList<(string Tfm, string ElementName, string FilePath, int? Line, int? Column)> tfms,
        IReadOnlyList<PackageReferenceInfo> packageRefs,
        IReadOnlyList<OutputCopyItemInfo> outputCopyItems,
        List<DirectInteropReferenceInfo> interopDirectRefs,
        bool defaultReferencePrivateFalse,
        HashSet<string> updatedPrivateFalseRefs,
        bool copyLocalLockFileAssemblies,
        bool isTestProjectProperty,
        IReadOnlySet<string> interopAssemblyNames,
        List<DoctorDiagnostic> diagnostics)
    {
        // Gate strictly to SPT 5.0 net10.0 client projects (skip server, test, utility, and 4.1 projects).
        if (!project.IsNet10ClientProject ||
            isTestProjectProperty ||
            !tfms.Any(static t => IsNet10TargetFramework(t.Tfm)) ||
            packageRefs.Any(static p => IsTestOrBenchmarkPackageOrReference(p.Id)))
        {
            return;
        }

        var effectiveInteropNames = new HashSet<string>(DegradedInteropThirdPartyAssemblyNames, StringComparer.OrdinalIgnoreCase);
        foreach (var interopName in interopAssemblyNames)
        {
            effectiveInteropNames.Add(interopName);
        }

        var assetsGraph = LoadProjectAssetsGraph(
            Path.Combine(project.ProjectDirectory, "obj", "project.assets.json"),
            effectiveInteropNames);

        var usesIlRepackOrIlMerge = packageRefs.Any(static p => IsIlRepackOrIlMergePackage(p.Id));
        var reportedExplicitCopyStems = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 0. Direct <Reference> entries pointing at BepInEx/interop without <Private>false</Private>
        if (!defaultReferencePrivateFalse && interopDirectRefs.Count > 0)
        {
            var reportedDirectInteropRefs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var directRef in interopDirectRefs)
            {
                if (directRef.HasExplicitPrivateFalse ||
                    updatedPrivateFalseRefs.Contains(directRef.ReferenceName) ||
                    !reportedDirectInteropRefs.Add($"{directRef.FilePath}|{directRef.ReferenceName}"))
                {
                    continue;
                }

                diagnostics.Add(new DoctorDiagnostic(
                    RuleId: RuleIds.InteropAssemblyShadow,
                    Severity: DiagnosticSeverity.Warning,
                    Certainty: DiagnosticCertainty.ConfirmedTrap,
                    Message: $"Direct 'BepInEx/interop' reference '{directRef.ReferenceName}' ('{directRef.InteropPath}') in '{project.ProjectName}' omits <Private>false</Private>; MSBuild copies the interop DLL into build output, risking redistribution into BepInEx/plugins/ and version drift.",
                    RecommendedFix: $"Add <Private>false</Private> to the '{directRef.ReferenceName}' <Reference> (or set <ItemDefinitionGroup><Reference><Private>false</Private></Reference></ItemDefinitionGroup>, or reference 'EscapeFromTushonka.GameLibs' instead).",
                    AssemblyName: project.ProjectName,
                    AssemblyPath: null,
                    SourceType: "Reference",
                    SourceMember: directRef.ReferenceName,
                    TargetAssembly: directRef.ReferenceName,
                    TargetType: null,
                    TargetMember: null,
                    FilePath: directRef.FilePath,
                    Line: directRef.Line,
                    Column: directRef.Column));
            }
        }

        // 1. Explicit <None> / <Content CopyToOutputDirectory="Always|PreserveNewest"> copying a colliding .dll
        // Always Error (never exempted by ILRepack).
        foreach (var item in outputCopyItems)
        {
            foreach (var (dllFileName, stem) in ResolveOutputCopyDllStems(item, msbuildProps))
            {
                if (!effectiveInteropNames.Contains(stem))
                {
                    continue;
                }

                reportedExplicitCopyStems.Add(stem);
                diagnostics.Add(new DoctorDiagnostic(
                    RuleId: RuleIds.InteropAssemblyShadow,
                    Severity: DiagnosticSeverity.Error,
                    Certainty: DiagnosticCertainty.ConfirmedTrap,
                    Message: $"Project '{project.ProjectName}' copies '{dllFileName}' to build output via <{item.ItemType} CopyToOutputDirectory>, colliding with 'BepInEx/interop/{stem}.dll'. BepInXDX resolves plugins by filename and either shadows interop (<= be.102, breaking other mods) or ignores the plugin DLL (>= be.103, breaking this mod).",
                    RecommendedFix: $"Remove <{item.ItemType} CopyToOutputDirectory> for '{dllFileName}'. Use System.Text.Json or EFT's native Il2Cpp wrapper instead, or load a renamed payload via a custom AssemblyLoadContext.",
                    AssemblyName: project.ProjectName,
                    AssemblyPath: null,
                    SourceType: item.ItemType,
                    SourceMember: dllFileName,
                    TargetAssembly: stem,
                    TargetType: null,
                    TargetMember: null,
                    FilePath: item.FilePath,
                    Line: item.Line,
                    Column: item.Column));
            }
        }

        // 2. Colliding <PackageReference> entries (Error when CopyLocalLockFileAssemblies=true copies runtime DLL, Warning on bare ref).
        // Respects ExcludeAssets="all" or excluding both compile & runtime; PrivateAssets="all" and Costura.Fody do NOT exempt.
        if (usesIlRepackOrIlMerge)
        {
            return;
        }

        var reportedPkgIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var reportedCollidingAssemblies = new HashSet<string>(reportedExplicitCopyStems, StringComparer.OrdinalIgnoreCase);
        var activeDirectPkgIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var runtimeIncludedDirectPkgIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var excludedDirectPkgIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var pkg in packageRefs)
        {
            if (IsSptPlatformPackageId(pkg.Id))
            {
                excludedDirectPkgIds.Add(pkg.Id);
                continue;
            }

            var excludeTokens = ParseAssetTokenSet(pkg.ExcludeAssets);
            var includeTokens = ParseAssetTokenSet(pkg.IncludeAssets);
            var hasIncludeAllowlist = includeTokens.Count > 0;
            var includesAll = !hasIncludeAllowlist || includeTokens.Contains("all");
            var compileAllowed =
                (includesAll || includeTokens.Contains("compile")) &&
                !excludeTokens.Contains("all") &&
                !excludeTokens.Contains("compile");
            var runtimeAllowed =
                (includesAll || includeTokens.Contains("runtime")) &&
                !excludeTokens.Contains("all") &&
                !excludeTokens.Contains("runtime");
            var isExcluded = !compileAllowed && !runtimeAllowed;
            if (isExcluded)
            {
                excludedDirectPkgIds.Add(pkg.Id);
                continue;
            }

            activeDirectPkgIds.Add(pkg.Id);
            if (runtimeAllowed)
            {
                runtimeIncludedDirectPkgIds.Add(pkg.Id);
            }

            string? collidingAssembly = null;
            string? transitiveProviderPkg = null;
            if (TryGetDegradedCollidingAssemblyName(pkg.Id, out var degradedStem))
            {
                collidingAssembly = degradedStem;
            }
            else if (interopAssemblyNames.Contains(pkg.Id))
            {
                collidingAssembly = pkg.Id;
            }
            else if (assetsGraph.Nodes.TryGetValue(pkg.Id, out var pkgNode) &&
                     pkgNode.Stems.OrderBy(static s => s, StringComparer.OrdinalIgnoreCase).FirstOrDefault(effectiveInteropNames.Contains) is { } directAssetStem)
            {
                collidingAssembly = directAssetStem;
            }
            else if (TryFindTransitiveCollidingStem(pkg.Id, assetsGraph, effectiveInteropNames, out var transPkg, out var transStem))
            {
                collidingAssembly = transStem;
                transitiveProviderPkg = transPkg;
            }

            if (collidingAssembly is null ||
                reportedExplicitCopyStems.Contains(collidingAssembly) ||
                !reportedPkgIds.Add(pkg.Id))
            {
                continue;
            }

            reportedCollidingAssemblies.Add(collidingAssembly);

            var isCopiedToOutput = copyLocalLockFileAssemblies && runtimeAllowed;
            var severity = isCopiedToOutput ? DiagnosticSeverity.Error : DiagnosticSeverity.Warning;
            var viaSuffix = transitiveProviderPkg is not null ? $" (transitively via '{transitiveProviderPkg}')" : string.Empty;
            var detail = isCopiedToOutput
                ? $"copies managed '{collidingAssembly}.dll' to build output{viaSuffix} (CopyLocalLockFileAssemblies=true)"
                : $"binds against managed NuGet '{collidingAssembly}'{viaSuffix}";

            var alternativeHint = collidingAssembly.Equals("Newtonsoft.Json", StringComparison.OrdinalIgnoreCase)
                ? "use System.Text.Json or EFT's native 'Newtonsoft.Json' interop wrapper from EscapeFromTushonka.GameLibs"
                : $"use EFT's native '{collidingAssembly}' interop wrapper from EscapeFromTushonka.GameLibs";

            diagnostics.Add(new DoctorDiagnostic(
                RuleId: RuleIds.InteropAssemblyShadow,
                Severity: severity,
                Certainty: DiagnosticCertainty.ConfirmedTrap,
                Message: $"Client project '{project.ProjectName}' PackageReference '{pkg.Id}' {detail}, which collides with 'BepInEx/interop/{collidingAssembly}.dll'. In BepInXDX >= be.103, BepInEx/interop takes precedence and ignores matching plugin DLLs; in <= be.102, shipping it shadows interop and crashes other mods.",
                RecommendedFix: $"Remove <PackageReference Include=\"{pkg.Id}\"> ({alternativeHint}), or internalize it with ILRepack / load a renamed payload via AssemblyLoadContext.",
                AssemblyName: project.ProjectName,
                AssemblyPath: null,
                SourceType: "PackageReference",
                SourceMember: pkg.Id,
                TargetAssembly: collidingAssembly,
                TargetType: null,
                TargetMember: null,
                FilePath: pkg.FilePath,
                Line: pkg.Line,
                Column: pkg.Column));
        }

        // 3. Audit remaining transitive packages in project.assets.json (e.g. pulled via <ProjectReference> chains),
        // skipping packages exclusively reachable through excluded direct PackageReferences or SPT platform packages.
        if (assetsGraph.Nodes.Count > 0)
        {
            var excludedRoots = new HashSet<string>(excludedDirectPkgIds, StringComparer.OrdinalIgnoreCase);
            foreach (var nodeId in assetsGraph.Nodes.Keys)
            {
                if (IsSptPlatformPackageId(nodeId))
                {
                    excludedRoots.Add(nodeId);
                }
            }

            var reachableFromExcluded = CollectReachableAssetPackages(excludedRoots, assetsGraph, stopAtSptPlatform: false);
            var reachableFromNonExcludedRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var reachableFromRuntimeRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var directId in activeDirectPkgIds)
            {
                CollectReachableInto(directId, assetsGraph, reachableFromNonExcludedRoots, stopAtSptPlatform: true);
            }

            foreach (var directId in runtimeIncludedDirectPkgIds)
            {
                CollectReachableInto(directId, assetsGraph, reachableFromRuntimeRoots, stopAtSptPlatform: true);
            }

            foreach (var (nodeId, node) in assetsGraph.Nodes)
            {
                if (node.IsProject)
                {
                    CollectReachableInto(nodeId, assetsGraph, reachableFromNonExcludedRoots, stopAtSptPlatform: true);
                    CollectReachableInto(nodeId, assetsGraph, reachableFromRuntimeRoots, stopAtSptPlatform: true);
                }
            }

            foreach (var (pkgId, node) in assetsGraph.Nodes.OrderBy(static kv => kv.Key, StringComparer.OrdinalIgnoreCase))
            {
                if (node.IsProject || IsSptPlatformPackageId(pkgId) || reportedPkgIds.Contains(pkgId))
                {
                    continue;
                }

                if (reachableFromExcluded.Contains(pkgId) && !reachableFromNonExcludedRoots.Contains(pkgId))
                {
                    continue;
                }

                var collidingAssembly = TryGetDegradedCollidingAssemblyName(pkgId, out var degradedStem)
                    ? degradedStem
                    : node.Stems
                        .OrderBy(static s => s, StringComparer.OrdinalIgnoreCase)
                        .FirstOrDefault(effectiveInteropNames.Contains);
                if (collidingAssembly is null || !reportedCollidingAssemblies.Add(collidingAssembly))
                {
                    continue;
                }

                var isCopiedToOutput = copyLocalLockFileAssemblies &&
                    (!reachableFromNonExcludedRoots.Contains(pkgId) || reachableFromRuntimeRoots.Contains(pkgId));
                var severity = isCopiedToOutput ? DiagnosticSeverity.Error : DiagnosticSeverity.Warning;
                var detail = isCopiedToOutput
                    ? $"copies transitive managed '{collidingAssembly}.dll' to build output (CopyLocalLockFileAssemblies=true)"
                    : $"pulls transitive managed NuGet '{collidingAssembly}'";
                var alternativeHint = collidingAssembly.Equals("Newtonsoft.Json", StringComparison.OrdinalIgnoreCase)
                    ? "use System.Text.Json or EFT's native 'Newtonsoft.Json' interop wrapper from EscapeFromTushonka.GameLibs"
                    : $"use EFT's native '{collidingAssembly}' interop wrapper from EscapeFromTushonka.GameLibs";

                diagnostics.Add(new DoctorDiagnostic(
                    RuleId: RuleIds.InteropAssemblyShadow,
                    Severity: severity,
                    Certainty: DiagnosticCertainty.ConfirmedTrap,
                    Message: $"Client project '{project.ProjectName}' restore graph (project.assets.json) {detail} via transitive package '{pkgId}', which collides with 'BepInEx/interop/{collidingAssembly}.dll'. In BepInXDX >= be.103, BepInEx/interop takes precedence and ignores matching plugin DLLs; in <= be.102, shipping it shadows interop and crashes other mods.",
                    RecommendedFix: $"Remove the dependency bringing in '{pkgId}' ({alternativeHint}), or internalize it with ILRepack / load a renamed payload via AssemblyLoadContext.",
                    AssemblyName: project.ProjectName,
                    AssemblyPath: null,
                    SourceType: "PackageAssets",
                    SourceMember: pkgId,
                    TargetAssembly: collidingAssembly,
                    TargetType: null,
                    TargetMember: null,
                    FilePath: project.CsprojPath,
                    Line: null,
                    Column: null));
            }
        }
    }

    private static IEnumerable<(string DllFileName, string Stem)> ResolveOutputCopyDllStems(
        OutputCopyItemInfo item,
        Dictionary<string, string> msbuildProps)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (!string.IsNullOrWhiteSpace(item.LinkOrTargetPath))
        {
            var expandedLink = ExpandSimpleProperties(item.LinkOrTargetPath.Trim(), msbuildProps);
            if (!expandedLink.Contains("$(", StringComparison.Ordinal) &&
                !expandedLink.Contains("%(", StringComparison.Ordinal))
            {
                if (expandedLink.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                {
                    var fileName = Path.GetFileName(expandedLink.Replace('\\', '/'));
                    var stem = Path.GetFileNameWithoutExtension(fileName);
                    if (!string.IsNullOrWhiteSpace(stem) && seen.Add(stem))
                    {
                        yield return (fileName, stem);
                    }
                }

                yield break;
            }
        }

        var expandedInclude = ExpandSimpleProperties(item.RawInclude, msbuildProps);
        foreach (var piece in expandedInclude.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (piece.Contains("$(", StringComparison.Ordinal) ||
                piece.Contains("@(", StringComparison.Ordinal) ||
                IsUnsafeUncOrDevicePath(piece))
            {
                continue;
            }

            if (piece.IndexOfAny(['*', '?']) >= 0)
            {
                var normalized = piece.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
                var firstWild = normalized.IndexOfAny(['*', '?']);
                var lastSep = normalized.LastIndexOf(Path.DirectorySeparatorChar, firstWild);
                string baseDir;
                try
                {
                    if (lastSep < 0)
                    {
                        baseDir = item.XmlDirectory;
                    }
                    else
                    {
                        var prefix = lastSep == 0
                            ? normalized[..1]
                            : lastSep == 2 && normalized[1] == ':'
                                ? normalized[..3]
                                : normalized[..lastSep];
                        baseDir = Path.GetFullPath(Path.Combine(item.XmlDirectory, prefix));
                    }
                }
                catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
                {
                    continue;
                }

                var pattern = lastSep < 0 ? normalized : normalized[(lastSep + 1)..];

                if (Directory.Exists(baseDir) &&
                    !pattern.Contains(Path.DirectorySeparatorChar) &&
                    pattern.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                {
                    IEnumerable<string> matchedFiles;
                    try
                    {
                        matchedFiles = Directory.EnumerateFiles(baseDir, pattern, TopDirectoryCaseInsensitive);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
                    {
                        continue;
                    }

                    foreach (var file in matchedFiles)
                    {
                        var fileName = Path.GetFileName(file);
                        var stem = Path.GetFileNameWithoutExtension(fileName);
                        if (!string.IsNullOrWhiteSpace(stem) && seen.Add(stem))
                        {
                            yield return (fileName, stem);
                        }
                    }
                }

                continue;
            }

            if (!piece.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var concreteName = Path.GetFileName(piece.Replace('\\', '/'));
            var concreteStem = Path.GetFileNameWithoutExtension(concreteName);
            if (!string.IsNullOrWhiteSpace(concreteStem) && seen.Add(concreteStem))
            {
                yield return (concreteName, concreteStem);
            }
        }
    }

    private sealed record AssetPackageNode(
        bool IsProject,
        HashSet<string> Stems,
        List<string> Dependencies);

    private sealed record ProjectAssetsGraph(
        Dictionary<string, AssetPackageNode> Nodes);

    private static bool TryFindTransitiveCollidingStem(
        string rootPackageId,
        ProjectAssetsGraph graph,
        HashSet<string> effectiveInteropNames,
        out string transitivePackageId,
        out string collidingStem)
    {
        transitivePackageId = string.Empty;
        collidingStem = string.Empty;
        if (!graph.Nodes.TryGetValue(rootPackageId, out var rootNode) || rootNode.Dependencies.Count == 0)
        {
            return false;
        }

        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { rootPackageId };
        var queue = new Queue<string>();
        foreach (var dep in rootNode.Dependencies)
        {
            if (visited.Add(dep))
            {
                queue.Enqueue(dep);
            }
        }

        while (queue.Count > 0)
        {
            var curId = queue.Dequeue();
            if (IsSptPlatformPackageId(curId))
            {
                continue;
            }

            if (TryGetDegradedCollidingAssemblyName(curId, out var degradedStem))
            {
                transitivePackageId = curId;
                collidingStem = degradedStem;
                return true;
            }

            if (graph.Nodes.TryGetValue(curId, out var curNode))
            {
                if (!curNode.IsProject)
                {
                    var hit = curNode.Stems
                        .OrderBy(static s => s, StringComparer.OrdinalIgnoreCase)
                        .FirstOrDefault(effectiveInteropNames.Contains);
                    if (hit is not null)
                    {
                        transitivePackageId = curId;
                        collidingStem = hit;
                        return true;
                    }
                }

                foreach (var nextDep in curNode.Dependencies)
                {
                    if (visited.Add(nextDep))
                    {
                        queue.Enqueue(nextDep);
                    }
                }
            }
        }

        return false;
    }

    private static HashSet<string> CollectReachableAssetPackages(
        IEnumerable<string> rootPackageIds,
        ProjectAssetsGraph graph,
        bool stopAtSptPlatform)
    {
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rootId in rootPackageIds)
        {
            CollectReachableInto(rootId, graph, visited, stopAtSptPlatform);
        }

        return visited;
    }

    private static void CollectReachableInto(
        string rootPackageId,
        ProjectAssetsGraph graph,
        HashSet<string> visited,
        bool stopAtSptPlatform)
    {
        var queue = new Queue<string>();
        if (stopAtSptPlatform && IsSptPlatformPackageId(rootPackageId))
        {
            return;
        }

        if (visited.Add(rootPackageId))
        {
            queue.Enqueue(rootPackageId);
        }

        while (queue.Count > 0)
        {
            var cur = queue.Dequeue();
            if (!graph.Nodes.TryGetValue(cur, out var node))
            {
                continue;
            }

            foreach (var dep in node.Dependencies)
            {
                if (stopAtSptPlatform && IsSptPlatformPackageId(dep))
                {
                    continue;
                }

                if (visited.Add(dep))
                {
                    queue.Enqueue(dep);
                }
            }
        }
    }

    private static ProjectAssetsGraph LoadProjectAssetsGraph(
        string assetsJsonPath,
        HashSet<string> effectiveInteropNames)
    {
        var nodes = new Dictionary<string, AssetPackageNode>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(assetsJsonPath))
        {
            return new ProjectAssetsGraph(nodes);
        }

        try
        {
            using var stream = File.OpenRead(assetsJsonPath);
            using var doc = JsonDocument.Parse(stream);
            var root = doc.RootElement;
            if (!root.TryGetProperty("targets", out var targetsObj) || targetsObj.ValueKind != JsonValueKind.Object)
            {
                return new ProjectAssetsGraph(nodes);
            }

            JsonElement? net10Target = null;
            foreach (var targetProp in targetsObj.EnumerateObject())
            {
                if (targetProp.Name.StartsWith("net10.0", StringComparison.OrdinalIgnoreCase) &&
                    targetProp.Value.ValueKind == JsonValueKind.Object)
                {
                    net10Target = targetProp.Value;
                    break;
                }
            }

            if (net10Target is not { } selectedTarget)
            {
                return new ProjectAssetsGraph(nodes);
            }

            foreach (var pkgProp in selectedTarget.EnumerateObject())
            {
                var slashIdx = pkgProp.Name.IndexOf('/', StringComparison.Ordinal);
                if (slashIdx <= 0 || pkgProp.Value.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var pkgId = pkgProp.Name[..slashIdx];

                var isSptPlatform = IsSptPlatformPackageId(pkgId);

                // EscapeFromTushonka.GameLibs ref/net10.0/*.dll stems also inform interop names when --spt-dir is omitted.
                if (pkgId.Equals("EscapeFromTushonka.GameLibs", StringComparison.OrdinalIgnoreCase))
                {
                    CollectAssetDllStems(pkgProp.Value, "compile", effectiveInteropNames);
                }

                var isProject = pkgProp.Value.TryGetProperty("type", out var typeProp) &&
                                typeProp.ValueKind == JsonValueKind.String &&
                                string.Equals(typeProp.GetString(), "project", StringComparison.OrdinalIgnoreCase);

                var stems = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (!isProject && !isSptPlatform)
                {
                    CollectAssetDllStems(pkgProp.Value, "runtime", stems);
                    CollectAssetDllStems(pkgProp.Value, "compile", stems);
                }

                var deps = new List<string>();
                if (pkgProp.Value.TryGetProperty("dependencies", out var depsObj) &&
                    depsObj.ValueKind == JsonValueKind.Object)
                {
                    foreach (var depProp in depsObj.EnumerateObject())
                    {
                        if (!string.IsNullOrWhiteSpace(depProp.Name))
                        {
                            deps.Add(depProp.Name);
                        }
                    }
                }

                if (stems.Count > 0 || deps.Count > 0)
                {
                    nodes[pkgId] = new AssetPackageNode(isProject, stems, deps);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // Optional restore cache enrichment only
        }

        return new ProjectAssetsGraph(nodes);
    }

    private static void CollectAssetDllStems(JsonElement pkgObj, string groupName, HashSet<string> destination)
    {
        if (!pkgObj.TryGetProperty(groupName, out var group) || group.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        foreach (var asset in group.EnumerateObject())
        {
            if (!asset.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var fileName = Path.GetFileName(asset.Name.Replace('\\', '/'));
            if (fileName.Equals("_._", StringComparison.Ordinal))
            {
                continue;
            }

            var stem = Path.GetFileNameWithoutExtension(fileName);
            if (!string.IsNullOrWhiteSpace(stem))
            {
                destination.Add(stem);
            }
        }
    }
}
