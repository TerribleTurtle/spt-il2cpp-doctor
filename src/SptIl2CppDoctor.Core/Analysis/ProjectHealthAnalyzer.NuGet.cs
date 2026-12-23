using System.Xml;
using System.Xml.Linq;
using SptIl2CppDoctor.Core.Models;

namespace SptIl2CppDoctor.Core.Analysis;

public static partial class ProjectHealthAnalyzer
{
    private const string SptFeedHost = "nuget.sp-tushonka.com";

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
                    Severity: DiagnosticSeverity.Warning,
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
                    Severity: DiagnosticSeverity.Warning,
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
                    Severity: DiagnosticSeverity.Warning,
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

        // Probe only SPT-feed packages actually referenced by this project (and their SPT-feed dependencies)
        var probeIds = BuildRequiredSptFeedProbeIds(
            packageRefs,
            hasInvalidTfm,
            hasLegacyRefs,
            requireSptushonkaModulesMapping);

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
                Severity: DiagnosticSeverity.Warning,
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

    private static List<string> BuildRequiredSptFeedProbeIds(
        List<(string Id, string? Version, string FilePath, int? Line, int? Column)> packageRefs,
        bool hasInvalidTfm,
        bool hasLegacyRefs,
        bool requireSptushonkaModulesMapping)
    {
        var probeIds = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddProbe(string id)
        {
            if (seen.Add(id))
            {
                probeIds.Add(id);
            }
        }

        foreach (var (pkgId, _, _, _, _) in packageRefs)
        {
            if (IsServerOnlySptushonkaPackage(pkgId))
            {
                continue;
            }

            if (pkgId.Equals("BepInEx.Unity.IL2CPP", StringComparison.OrdinalIgnoreCase))
            {
                AddProbe("BepInEx.Unity.IL2CPP");
                AddProbe("Il2CppInterop.Runtime");
                AddProbe("Il2CppInterop.HarmonySupport");
                AddProbe("Il2CppInterop.Common");
            }
            else if (pkgId.Equals("EscapeFromTushonka.GameLibs", StringComparison.OrdinalIgnoreCase))
            {
                AddProbe("EscapeFromTushonka.GameLibs");
                AddProbe("UnityEngine.Modules.IL2CPP");
                AddProbe("Il2CppInterop.Runtime");
                AddProbe("Il2CppInterop.Common");
                AddProbe("SPTushonka.Analyzers.IL2CPP");
            }
            else if (pkgId.Equals("SPTushonka.Modules", StringComparison.OrdinalIgnoreCase))
            {
                AddProbe("SPTushonka.Modules");
                AddProbe("BepInEx.Unity.IL2CPP");
                AddProbe("Il2CppInterop.Runtime");
                AddProbe("Il2CppInterop.HarmonySupport");
                AddProbe("Il2CppInterop.Common");
                AddProbe("UnityEngine.Modules.IL2CPP");
                AddProbe("EscapeFromTushonka.GameLibs");
            }
            else if (pkgId.Equals("UnityEngine.Modules.IL2CPP", StringComparison.OrdinalIgnoreCase))
            {
                AddProbe("UnityEngine.Modules.IL2CPP");
                AddProbe("Il2CppInterop.Runtime");
                AddProbe("Il2CppInterop.Common");
            }
            else if (pkgId.Equals("Il2CppInterop.HarmonySupport", StringComparison.OrdinalIgnoreCase))
            {
                AddProbe("Il2CppInterop.HarmonySupport");
                AddProbe("Il2CppInterop.Runtime");
                AddProbe("Il2CppInterop.Common");
            }
            else if (pkgId.Equals("Il2CppInterop.Runtime", StringComparison.OrdinalIgnoreCase))
            {
                AddProbe("Il2CppInterop.Runtime");
                AddProbe("Il2CppInterop.Common");
            }
            else if (pkgId.StartsWith("SPTushonka.", StringComparison.OrdinalIgnoreCase) ||
                     pkgId.StartsWith("EscapeFromTushonka.", StringComparison.OrdinalIgnoreCase) ||
                     pkgId.StartsWith("Il2CppInterop.", StringComparison.OrdinalIgnoreCase) ||
                     pkgId.Equals("BepInEx.Core", StringComparison.OrdinalIgnoreCase) ||
                     pkgId.Equals("BepInEx.Unity.Common", StringComparison.OrdinalIgnoreCase))
            {
                AddProbe(pkgId);
            }
        }

        if (probeIds.Count == 0 && (hasInvalidTfm || hasLegacyRefs))
        {
            AddProbe("BepInEx.Unity.IL2CPP");
            AddProbe("Il2CppInterop.Runtime");
            AddProbe("Il2CppInterop.HarmonySupport");
            AddProbe("Il2CppInterop.Common");
            AddProbe("UnityEngine.Modules.IL2CPP");
            AddProbe("EscapeFromTushonka.GameLibs");
            if (requireSptushonkaModulesMapping)
            {
                AddProbe("SPTushonka.Modules");
            }
        }

        return probeIds;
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
}
