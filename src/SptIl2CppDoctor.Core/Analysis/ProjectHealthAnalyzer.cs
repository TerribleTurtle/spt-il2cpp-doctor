using System.Xml;
using System.Xml.Linq;
using SptIl2CppDoctor.Core.Metadata;
using SptIl2CppDoctor.Core.Models;

namespace SptIl2CppDoctor.Core.Analysis;

public static partial class ProjectHealthAnalyzer
{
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
        bool IsStandaloneExecutableUtility = false,
        bool HasClientReferences = false,
        bool HasInvalidXml = false,
        IReadOnlyList<string>? TargetFrameworks = null);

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
        var (capabilities, upstreamBaseline, interopAssemblyNames) = ResolveSpt5Context(spt5Dir);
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
                interopAssemblyNames,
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

    private static void AnalyzeSingleProject(
        DiscoveredProject project,
        string workspaceBoundaryDir,
        (int Major, int Minor) expectedSptVersion,
        bool isSelfBuildingSptushonkaModules,
        IReadOnlySet<string> interopAssemblyNames,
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

        var branchCtx = BuildActiveBranchContext(xmlChain);
        var msbuildProps = branchCtx.Properties;
        var conditionEvalProps = branchCtx.ConditionEvalProperties;
        var customItems = CollectSimpleMsBuildItems(xmlChain, msbuildProps, conditionEvalProps);
        var centralPackageVersions = LoadCentralPackageVersions(project.ProjectDirectory, workspaceBoundaryDir, msbuildProps, conditionEvalProps);

        var tfms = new List<(string Tfm, string ElementName, string FilePath, int? Line, int? Column)>();
        var packageRefs = new List<(string Id, string? Version, string FilePath, int? Line, int? Column)>();
        var packageRefDetails = new List<PackageReferenceInfo>();
        var outputCopyItems = new List<OutputCopyItemInfo>();
        var assemblyRefs = new List<(string Name, string? HintPath, string? RawIncludePath, string FilePath, int? Line, int? Column, int? HintLine, int? HintColumn)>();
        var interopDirectRefs = new List<DirectInteropReferenceInfo>();
        var defaultReferencePrivateFalse = false;
        var updatedPrivateFalseRefs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var compileDirectives = new List<(string? RawInclude, string? RawExclude, string? RawRemove, string XmlDirectory)>();
        var unconditionalDefines = new List<string> { "TRACE", "RELEASE" };
        var enableDefaultCompileItems = true;
        var copyLocalLockFileAssemblies = false;
        var isTestProjectProperty = false;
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
                var isTfmElement = local.Equals("TargetFramework", StringComparison.OrdinalIgnoreCase) ||
                                   local.Equals("TargetFrameworks", StringComparison.OrdinalIgnoreCase);
                if (EvaluateElementConditionChain(el, conditionEvalProps, excludeTargetFrameworkProperty: isTfmElement) == MsBuildConditionResult.False)
                {
                    continue;
                }

                if (isTfmElement)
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
                        tfms.Add((piece, local, xmlPath, elLine, elCol));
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
                else if (local.Equals("DefineConstants", StringComparison.OrdinalIgnoreCase) &&
                         EvaluateElementConditionChain(el, conditionEvalProps) == MsBuildConditionResult.True)
                {
                    AppendUnconditionalDefineConstants(el.Value, msbuildProps, unconditionalDefines);
                }
                else if (local.Equals("CopyLocalLockFileAssemblies", StringComparison.OrdinalIgnoreCase))
                {
                    var val = ExpandSimpleProperties(el.Value.Trim(), msbuildProps);
                    if (bool.TryParse(val, out var parsedCopyLocal))
                    {
                        copyLocalLockFileAssemblies = parsedCopyLocal;
                    }
                }
                else if (local.Equals("IsTestProject", StringComparison.OrdinalIgnoreCase))
                {
                    var val = ExpandSimpleProperties(el.Value.Trim(), msbuildProps);
                    if (bool.TryParse(val, out var parsedIsTest))
                    {
                        isTestProjectProperty = parsedIsTest;
                    }
                }
                else if (local.Equals("PackageReference", StringComparison.OrdinalIgnoreCase))
                {
                    var includeAttr = GetAttributeOrdinalIgnoreCase(el, "Include");
                    var updateAttr = GetAttributeOrdinalIgnoreCase(el, "Update");
                    var isUpdateOnly = string.IsNullOrWhiteSpace(includeAttr) && !string.IsNullOrWhiteSpace(updateAttr);
                    var rawIds = isUpdateOnly ? updateAttr : includeAttr;

                    if (!string.IsNullOrWhiteSpace(rawIds))
                    {
                        var explicitVer = GetAttributeOrdinalIgnoreCase(el, "VersionOverride")
                                          ?? el.Elements().FirstOrDefault(static c => c.Name.LocalName.Equals("VersionOverride", StringComparison.OrdinalIgnoreCase))?.Value
                                          ?? GetAttributeOrdinalIgnoreCase(el, "Version")
                                          ?? el.Elements().FirstOrDefault(static c => c.Name.LocalName.Equals("Version", StringComparison.OrdinalIgnoreCase))?.Value;
                        if (!string.IsNullOrWhiteSpace(explicitVer))
                        {
                            explicitVer = ExpandSimpleProperties(explicitVer, msbuildProps);
                        }

                        var excludeAssets = GetAttributeOrdinalIgnoreCase(el, "ExcludeAssets")
                                            ?? el.Elements().FirstOrDefault(static c => c.Name.LocalName.Equals("ExcludeAssets", StringComparison.OrdinalIgnoreCase))?.Value;
                        if (!string.IsNullOrWhiteSpace(excludeAssets))
                        {
                            excludeAssets = ExpandSimpleProperties(excludeAssets, msbuildProps);
                        }

                        var includeAssets = GetAttributeOrdinalIgnoreCase(el, "IncludeAssets")
                                            ?? el.Elements().FirstOrDefault(static c => c.Name.LocalName.Equals("IncludeAssets", StringComparison.OrdinalIgnoreCase))?.Value;
                        if (!string.IsNullOrWhiteSpace(includeAssets))
                        {
                            includeAssets = ExpandSimpleProperties(includeAssets, msbuildProps);
                        }

                        foreach (var rawId in rawIds.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        {
                            var trimmedId = rawId.Trim();
                            if (trimmedId.Length == 0)
                            {
                                continue;
                            }

                            var trimmedVer = explicitVer?.Trim();
                            var trimmedExclude = excludeAssets?.Trim();
                            var trimmedInclude = includeAssets?.Trim();

                            if (isUpdateOnly)
                            {
                                // Merge MSBuild <PackageReference Update="..."> metadata onto existing Include entries
                                // instead of inventing a duplicate versionless entry (fixes PREPATCH_VERSION_GATE & INTEROP_ASSEMBLY_SHADOW FPs).
                                for (var i = 0; i < packageRefs.Count; i++)
                                {
                                    if (packageRefs[i].Id.Equals(trimmedId, StringComparison.OrdinalIgnoreCase))
                                    {
                                        var existing = packageRefs[i];
                                        packageRefs[i] = (
                                            existing.Id,
                                            !string.IsNullOrWhiteSpace(trimmedVer) ? trimmedVer : existing.Version,
                                            existing.FilePath,
                                            existing.Line,
                                            existing.Column);
                                    }
                                }

                                for (var i = 0; i < packageRefDetails.Count; i++)
                                {
                                    if (packageRefDetails[i].Id.Equals(trimmedId, StringComparison.OrdinalIgnoreCase))
                                    {
                                        var existing = packageRefDetails[i];
                                        packageRefDetails[i] = existing with
                                        {
                                            ExcludeAssets = !string.IsNullOrWhiteSpace(trimmedExclude) ? trimmedExclude : existing.ExcludeAssets,
                                            IncludeAssets = !string.IsNullOrWhiteSpace(trimmedInclude) ? trimmedInclude : existing.IncludeAssets,
                                        };
                                    }
                                }

                                continue;
                            }

                            if (string.IsNullOrWhiteSpace(trimmedVer) &&
                                centralPackageVersions.TryGetValue(trimmedId, out var centralVer))
                            {
                                trimmedVer = centralVer?.Trim();
                            }

                            packageRefs.Add((trimmedId, trimmedVer, xmlPath, elLine, elCol));
                            packageRefDetails.Add(new PackageReferenceInfo(
                                trimmedId,
                                trimmedExclude,
                                trimmedInclude,
                                xmlPath,
                                elLine,
                                elCol));
                        }
                    }
                }
                else if (local.Equals("None", StringComparison.OrdinalIgnoreCase) ||
                         local.Equals("Content", StringComparison.OrdinalIgnoreCase))
                {
                    var inc = GetAttributeOrdinalIgnoreCase(el, "Include") ?? GetAttributeOrdinalIgnoreCase(el, "Update");
                    var copyToOutput = GetAttributeOrdinalIgnoreCase(el, "CopyToOutputDirectory")
                                       ?? el.Elements().FirstOrDefault(static c => c.Name.LocalName.Equals("CopyToOutputDirectory", StringComparison.OrdinalIgnoreCase))?.Value;
                    if (!string.IsNullOrWhiteSpace(copyToOutput))
                    {
                        copyToOutput = ExpandSimpleProperties(copyToOutput.Trim(), msbuildProps);
                    }

                    if (!string.IsNullOrWhiteSpace(inc) && IsCopyToOutputDirectoryActive(copyToOutput))
                    {
                        var targetPath = GetAttributeOrdinalIgnoreCase(el, "TargetPath")
                                         ?? el.Elements().FirstOrDefault(static c => c.Name.LocalName.Equals("TargetPath", StringComparison.OrdinalIgnoreCase))?.Value
                                         ?? GetAttributeOrdinalIgnoreCase(el, "Link")
                                         ?? el.Elements().FirstOrDefault(static c => c.Name.LocalName.Equals("Link", StringComparison.OrdinalIgnoreCase))?.Value;
                        outputCopyItems.Add(new OutputCopyItemInfo(
                            local,
                            inc.Trim(),
                            targetPath?.Trim(),
                            xmlDir,
                            xmlPath,
                            elLine,
                            elCol));
                    }
                }
                else if (local.Equals("Reference", StringComparison.OrdinalIgnoreCase))
                {
                    var privateAttr = GetAttributeOrdinalIgnoreCase(el, "Private")
                                      ?? el.Elements().FirstOrDefault(static c => c.Name.LocalName.Equals("Private", StringComparison.OrdinalIgnoreCase))?.Value;
                    var isPrivateFalse = !string.IsNullOrWhiteSpace(privateAttr) &&
                                         string.Equals(ExpandSimpleProperties(privateAttr.Trim(), msbuildProps), "false", StringComparison.OrdinalIgnoreCase);

                    if (el.Parent is { } parentEl &&
                        parentEl.Name.LocalName.Equals("ItemDefinitionGroup", StringComparison.OrdinalIgnoreCase))
                    {
                        if (isPrivateFalse)
                        {
                            defaultReferencePrivateFalse = true;
                        }
                        continue;
                    }

                    var updateAttr = GetAttributeOrdinalIgnoreCase(el, "Update");
                    var inc = GetAttributeOrdinalIgnoreCase(el, "Include");
                    if (string.IsNullOrWhiteSpace(inc) && !string.IsNullOrWhiteSpace(updateAttr))
                    {
                        if (isPrivateFalse)
                        {
                            if (updateAttr.Trim().Equals("@(Reference)", StringComparison.OrdinalIgnoreCase))
                            {
                                defaultReferencePrivateFalse = true;
                            }
                            else
                            {
                                foreach (var updatedAsm in ExpandReferenceIncludeNames(updateAttr, customItems, msbuildProps))
                                {
                                    updatedPrivateFalseRefs.Add(updatedAsm);
                                }
                            }
                        }
                        continue;
                    }

                    var expandedInc = inc is not null ? ExpandSimpleProperties(inc, msbuildProps) : null;
                    var hintEl = el.Elements()
                        .FirstOrDefault(static c => c.Name.LocalName.Equals("HintPath", StringComparison.OrdinalIgnoreCase));
                    var rawHint = hintEl?.Value.Trim();
                    var hint = rawHint is not null ? ExpandSimpleProperties(rawHint, msbuildProps) : null;
                    var (hintLine, hintCol) = GetXmlLocation(hintEl);

                    var shortNames = ExpandReferenceIncludeNames(inc, customItems, msbuildProps).ToList();
                    foreach (var shortAsm in shortNames)
                    {
                        assemblyRefs.Add((shortAsm, hint, expandedInc, xmlPath, elLine, elCol, hintLine, hintCol));
                    }

                    if (shortNames.Count == 0 && ContainsLegacyMonoManagedPath(expandedInc))
                    {
                        assemblyRefs.Add((expandedInc!.Trim(), hint, expandedInc, xmlPath, elLine, elCol, hintLine, hintCol));
                    }

                    if (ContainsBepInExInteropPath(hint))
                    {
                        var refLabel = shortNames.Count > 0 ? shortNames[0] : hint!.Trim();
                        interopDirectRefs.Add(new DirectInteropReferenceInfo(
                            refLabel,
                            hint!,
                            isPrivateFalse,
                            xmlPath,
                            hintLine ?? elLine,
                            hintLine.HasValue ? hintCol : elCol));
                    }
                    else if (ContainsBepInExInteropPath(expandedInc))
                    {
                        foreach (var incPiece in expandedInc!.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        {
                            if (!ContainsBepInExInteropPath(incPiece))
                            {
                                continue;
                            }

                            var refLabel = TryExtractReferenceShortAssemblyName(incPiece, out var pieceShort)
                                ? pieceShort
                                : incPiece;
                            interopDirectRefs.Add(new DirectInteropReferenceInfo(
                                refLabel,
                                incPiece,
                                isPrivateFalse,
                                xmlPath,
                                elLine,
                                elCol));
                        }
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

        // In dual-target projects that declare a net10.0 branch, prefer the active SPT 5.0 net10.0 target.
        if (branchCtx.HasNet10Branch)
        {
            tfms = tfms.Where(static t => IsNet10TargetFramework(t.Tfm)).ToList();
        }

        // 1. TargetFramework check (net10.0 required for SPT 5.0 CoreCLR 10; net6.0-net9.0 warn without aborting Roslyn)
        var hasLegacyOrMissingTfm = false;
        if (tfms.Count == 0)
        {
            hasLegacyOrMissingTfm = true;
            diagnostics.Add(new DoctorDiagnostic(
                RuleId: RuleIds.TargetFrameworkMismatch,
                Severity: DiagnosticSeverity.Error,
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
                var allBadAreModernCoreClr = badTfms.All(static b => IsModernCoreClrTargetFramework(b.Tfm));
                hasLegacyOrMissingTfm = !allBadAreModernCoreClr;
                var listed = string.Join(", ", badTfms.Select(static b => b.Tfm).Distinct(StringComparer.OrdinalIgnoreCase));
                var isPlural = badTfms.Any(static b => b.ElementName.Equals("TargetFrameworks", StringComparison.OrdinalIgnoreCase));
                var elementLabel = isPlural ? "TargetFrameworks" : "TargetFramework";
                var recommendedFix = isPlural
                    ? $"Update <TargetFrameworks> (currently '{listed}') to include 'net10.0' or replace with <TargetFramework>net10.0</TargetFramework>."
                    : $"Replace <TargetFramework>{listed}</TargetFramework> with <TargetFramework>net10.0</TargetFramework>.";
                var severity = allBadAreModernCoreClr
                    ? DiagnosticSeverity.Warning
                    : DiagnosticSeverity.Error;
                var message = allBadAreModernCoreClr
                    ? $"Project '{project.ProjectName}' targets '{listed}' via <{elementLabel}>; while CoreCLR 10 may load older net6.0-net9.0 assemblies, SPT 5.0 packages and GameLibs require 'net10.0'."
                    : $"Project '{project.ProjectName}' targets '{listed}' via <{elementLabel}>; SPT 5.0 runs on CoreCLR 10 and requires 'net10.0'.";
                diagnostics.Add(new DoctorDiagnostic(
                    RuleId: RuleIds.TargetFrameworkMismatch,
                    Severity: severity,
                    Certainty: DiagnosticCertainty.ConfirmedTrap,
                    Message: message,
                    RecommendedFix: recommendedFix,
                    AssemblyName: project.ProjectName,
                    AssemblyPath: null,
                    SourceType: "PropertyGroup",
                    SourceMember: elementLabel,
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
                    Severity: DiagnosticSeverity.Error,
                    Certainty: DiagnosticCertainty.ConfirmedTrap,
                    Message: detailMessage,
                    RecommendedFix: $"Replace <PackageReference Include=\"{pkgId}\"> with <PackageReference Include=\"SPTushonka.Modules\" Version=\"5.0.*\" /> mapped to nuget.sp-tushonka.com.",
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
                    Severity: DiagnosticSeverity.Error,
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
                    Severity: DiagnosticSeverity.Error,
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

        foreach (var (refName, hintPath, rawIncludePath, refXmlPath, refLine, refCol, hintLine, hintCol) in assemblyRefs)
        {
            if (refName.StartsWith("SPTarkov.", StringComparison.OrdinalIgnoreCase) && reportedLegacyItems.Add($"ref:{refName}"))
            {
                diagnostics.Add(new DoctorDiagnostic(
                    RuleId: RuleIds.ServerPackageTrap,
                    Severity: DiagnosticSeverity.Error,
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
                    Severity: DiagnosticSeverity.Error,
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

            var managedPathSource = ContainsLegacyMonoManagedPath(hintPath)
                ? hintPath
                : ContainsLegacyMonoManagedPath(rawIncludePath)
                    ? rawIncludePath
                    : null;
            if (managedPathSource is not null &&
                reportedLegacyItems.Add($"managed_hint:{refName}"))
            {
                var useHintLocation = ContainsLegacyMonoManagedPath(hintPath) && hintLine.HasValue;
                diagnostics.Add(new DoctorDiagnostic(
                    RuleId: RuleIds.LegacyFramework,
                    Severity: DiagnosticSeverity.Error,
                    Certainty: DiagnosticCertainty.ApiDiffHandoff,
                    Message: $"Reference '{refName}' points to Mono 'EscapeFromTarkov_Data/Managed' ('{managedPathSource}'), which does not exist in SPT 5.0 IL2CPP.",
                    RecommendedFix: "Reference 'EscapeFromTushonka.GameLibs' from nuget.sp-tushonka.com or 'BepInEx/interop' assemblies.",
                    AssemblyName: project.ProjectName,
                    AssemblyPath: null,
                    SourceType: "Reference",
                    SourceMember: refName,
                    TargetAssembly: refName,
                    TargetType: null,
                    TargetMember: null,
                    FilePath: refXmlPath,
                    Line: useHintLocation ? hintLine : refLine,
                    Column: useHintLocation ? hintCol : refCol));
            }
        }

        // 3. nuget.config & packageSourceMapping wildcard audit
        AuditNuGetConfiguration(
            project,
            workspaceBoundaryDir,
            packageRefs,
            hasLegacyOrMissingTfm,
            reportedLegacyItems.Count > 0,
            isSelfBuildingSptushonkaModules,
            csprojRootLine,
            csprojRootCol,
            auditedNuGetIssues,
            diagnostics);

        // 3b. Interop assembly shadow audit (BepInEx/interop filename collisions via NuGet packages, CopyToOutputDirectory, or direct interop <Reference> without <Private>false</Private>)
        AuditInteropAssemblyShadow(
            project,
            msbuildProps,
            tfms,
            packageRefDetails,
            outputCopyItems,
            interopDirectRefs,
            defaultReferencePrivateFalse,
            updatedPrivateFalseRefs,
            copyLocalLockFileAssemblies,
            isTestProjectProperty,
            interopAssemblyNames,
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
                Severity: DiagnosticSeverity.Error,
                Certainty: DiagnosticCertainty.ConfirmedTrap,
                Message: $"PackageReference '{packageId}' omits a Version pinned to SPT {expectedSptVersion.Major}.{expectedSptVersion.Minor}; SPTushonka.PrePatch aborts game startup on Major.Minor mismatch.",
                RecommendedFix: $"Pin Version=\"{expectedSptVersion.Major}.{expectedSptVersion.Minor}.*\" (or \"[{expectedSptVersion.Major}.{expectedSptVersion.Minor}.0, {expectedSptVersion.Major}.{expectedSptVersion.Minor + 1}.0)\").",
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

        if (versionExpr.Contains("$(", StringComparison.Ordinal))
        {
            // Skip unexpanded MSBuild property expressions (e.g. Version="$(SptVersion)" supplied via CLI/external props)
            return;
        }

        if (!IsValidPrePatchMajorMinorExpr(versionExpr, expectedSptVersion.Major, expectedSptVersion.Minor, out var failureReason))
        {
            diagnostics.Add(new DoctorDiagnostic(
                RuleId: RuleIds.PrePatchVersionGate,
                Severity: DiagnosticSeverity.Error,
                Certainty: DiagnosticCertainty.ConfirmedTrap,
                Message: $"PackageReference '{packageId}' Version '{versionExpr}' {failureReason}; SPTushonka.PrePatch calls Environment.Exit(1) when Major.Minor != {expectedSptVersion.Major}.{expectedSptVersion.Minor}.",
                RecommendedFix: $"Constrain '{packageId}' to SPT {expectedSptVersion.Major}.{expectedSptVersion.Minor} (e.g., Version=\"{expectedSptVersion.Major}.{expectedSptVersion.Minor}.*\" or \"[{expectedSptVersion.Major}.{expectedSptVersion.Minor}.0, {expectedSptVersion.Major}.{expectedSptVersion.Minor + 1}.0)\").",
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

    private static bool TryParseLeadingMajor(string token, out int major)
    {
        major = 0;
        var trimmed = token.Trim().TrimStart('[', '(');
        var commaIdx = trimmed.IndexOf(',', StringComparison.Ordinal);
        if (commaIdx >= 0)
        {
            trimmed = trimmed[..commaIdx].Trim();
        }

        var core = trimmed.Split('-', '+')[0];
        var segs = core.Split('.');
        if (segs.Length == 0 || segs[0].Contains('*', StringComparison.Ordinal))
        {
            return false;
        }

        return int.TryParse(segs[0], out major);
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

    private static (int Major, int Minor) ResolveExpectedSptMajorMinor(string? spt5Dir)
    {
        if (!string.IsNullOrWhiteSpace(spt5Dir) && Directory.Exists(spt5Dir))
        {
            var trimmed = Path.TrimEndingDirectorySeparator(Path.GetFullPath(spt5Dir));
            var parent1 = Path.GetDirectoryName(trimmed);
            var parent2 = parent1 is not null ? Path.GetDirectoryName(parent1) : null;
            var effectiveSptRoot =
                Path.GetFileName(trimmed).Equals("interop", StringComparison.OrdinalIgnoreCase) &&
                parent1 is not null &&
                Path.GetFileName(parent1).Equals("BepInEx", StringComparison.OrdinalIgnoreCase) &&
                parent2 is not null
                    ? parent2
                    : trimmed;

            string[] candidates =
            [
                Path.Combine(effectiveSptRoot, "BepInEx", "patchers", "sptushonka-prepatch.dll"),
                Path.Combine(effectiveSptRoot, "BepInEx", "plugins", "sptushonka", "SPTushonka.Common.dll"),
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

    internal static List<DoctorDiagnostic> ScanCompiledAssembliesForPrePatchVersionGate(
        IReadOnlyList<string> dllPaths,
        string? spt5Dir)
    {
        var diagnostics = new List<DoctorDiagnostic>();
        if (dllPaths.Count == 0)
        {
            return diagnostics;
        }

        var expected = ResolveExpectedSptMajorMinor(spt5Dir);

        foreach (var dllPath in dllPaths)
        {
            InteropAssemblyIndex modAsm;
            try
            {
                modAsm = InteropAssemblyIndex.Load(dllPath);
            }
            catch (Exception ex) when (ex is IOException or BadImageFormatException or InvalidDataException)
            {
                continue;
            }

            using (modAsm)
            {
                var mr = modAsm.MetadataReader;
                var reported = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                foreach (var asmRefHandle in mr.AssemblyReferences)
                {
                    var asmRef = mr.GetAssemblyReference(asmRefHandle);
                    var refName = MethodAddressDb.NormalizeShortAssemblyName(mr.GetString(asmRef.Name));
                    if (!refName.StartsWith("SPTushonka.", StringComparison.OrdinalIgnoreCase) ||
                        refName.StartsWith("SPTushonka.Analyzers.", StringComparison.OrdinalIgnoreCase) ||
                        IsServerPackageOrReference(refName))
                    {
                        continue;
                    }

                    var ver = asmRef.Version;
                    if (ver.Major <= 0)
                    {
                        continue;
                    }

                    if ((ver.Major != expected.Major || ver.Minor != expected.Minor) && reported.Add(refName))
                    {
                        diagnostics.Add(new DoctorDiagnostic(
                            RuleId: RuleIds.PrePatchVersionGate,
                            Severity: DiagnosticSeverity.Error,
                            Certainty: DiagnosticCertainty.ConfirmedTrap,
                            Message: $"Compiled assembly '{modAsm.ShortAssemblyName}' references '{refName}' v{ver.Major}.{ver.Minor}.{ver.Build}.{ver.Revision}, which mismatches SPT {expected.Major}.{expected.Minor}; SPTushonka.PrePatch calls Environment.Exit(1) when Major.Minor != {expected.Major}.{expected.Minor}.",
                            RecommendedFix: $"Rebuild '{modAsm.ShortAssemblyName}' against SPTushonka.Modules {expected.Major}.{expected.Minor}.* (matching SPT {expected.Major}.{expected.Minor}).",
                            AssemblyName: modAsm.ShortAssemblyName,
                            AssemblyPath: modAsm.FilePath,
                            SourceType: "AssemblyReference",
                            SourceMember: refName,
                            TargetAssembly: refName,
                            TargetType: null,
                            TargetMember: null));
                    }
                }
            }
        }

        return diagnostics;
    }

    private static (ScanCapabilities Capabilities, UpstreamBaselineDrift? UpstreamBaseline, IReadOnlySet<string> InteropAssemblyShortNames) ResolveSpt5Context(string? spt5Dir)
    {
        if (string.IsNullOrWhiteSpace(spt5Dir) || !Directory.Exists(spt5Dir))
        {
            return (new ScanCapabilities(false, false, false, false), null, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
        }

        using var universe = InteropUniverse.Open(spt5Dir, loadNativeMaps: false);
        var interopNames = new HashSet<string>(universe.InteropAssemblyShortNames, StringComparer.OrdinalIgnoreCase);
        return (universe.Capabilities, universe.UpstreamBaseline, interopNames);
    }
}
