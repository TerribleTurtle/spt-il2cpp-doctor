using System.Collections.Concurrent;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using SptIl2CppDoctor.Analyzers;
using SptIl2CppDoctor.Core.Metadata;
using SptIl2CppDoctor.Core.Models;
using DoctorSeverity = SptIl2CppDoctor.Core.Models.DiagnosticSeverity;

namespace SptIl2CppDoctor.Core.Analysis;

internal sealed class UnbuiltPatchSummaryAccumulator
{
    public int TotalPatches { get; set; }
    public int ResolvedPatches { get; set; }
    public int UnresolvedDynamicPatches { get; set; }
    public int MatchedMethodAddressDbPatches { get; set; }

    public PatchResolutionSummary? MergeWith(PatchResolutionSummary? existing)
    {
        if (TotalPatches == 0)
        {
            return existing;
        }

        if (existing is null)
        {
            return new PatchResolutionSummary(
                TotalPatches,
                ResolvedPatches,
                UnresolvedDynamicPatches,
                0,
                MatchedMethodAddressDbPatches);
        }

        return new PatchResolutionSummary(
            existing.TotalPatches + TotalPatches,
            existing.ResolvedPatches + ResolvedPatches,
            existing.UnresolvedDynamicPatches + UnresolvedDynamicPatches,
            existing.MissingTargetPatches,
            existing.MatchedMethodAddressDbPatches + MatchedMethodAddressDbPatches);
    }
}

internal static class RoslynPatchDiscovery
{
    private sealed class UnbuiltCoverageTracker
    {
        public Dictionary<(string AssemblyName, int MetadataToken), PatchSafetyAnalyzer.PatchHandlerKinds> PatchedCallerKindsByMethod { get; } = [];
        public List<(IndexedMethod Method, string TargetType, string TargetMember, string SourceType, string SourceMember, string? FilePath, int? Line, PatchSafetyAnalyzer.PatchHandlerKinds HandlerKinds)> InlinedCandidates { get; } = [];
    }

    public static void AnalyzeUnbuiltCompilation(
        CSharpCompilation compilation,
        ProjectHealthAnalyzer.DiscoveredProject project,
        InteropUniverse universe,
        List<DoctorDiagnostic> results,
        UnbuiltPatchSummaryAccumulator accumulator,
        ref int suppressedInSourceCount)
    {
        var lazyPrivateProbe = new Lazy<CSharpCompilation>(
            () => Il2CppSymbols.CreatePrivateMetadataProbe(compilation),
            LazyThreadSafetyMode.ExecutionAndPublication);
        var coverage = new UnbuiltCoverageTracker();

        var existingInlinedByTarget = new HashSet<(string SourceType, string SourceMember, string TargetType, string TargetMember)>();
        var existingInlinedByLocation = new HashSet<(string FilePath, int Line)>();
        foreach (var d in results)
        {
            if (!string.Equals(d.RuleId, RuleIds.Sptil008InlinedTarget, StringComparison.Ordinal))
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(d.FilePath) && d.Line.HasValue)
            {
                existingInlinedByLocation.Add((d.FilePath!, d.Line.Value));
            }

            if (!string.IsNullOrWhiteSpace(d.SourceType) &&
                !string.IsNullOrWhiteSpace(d.TargetType) &&
                !string.IsNullOrWhiteSpace(d.TargetMember))
            {
                existingInlinedByTarget.Add((d.SourceType!, d.SourceMember ?? string.Empty, d.TargetType!, d.TargetMember!));
            }
        }

        var visitedTypes = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        CollectAllSourceClasses(compilation.Assembly.GlobalNamespace, visitedTypes);

        foreach (var namedType in visitedTypes)
        {
            var isModulePatch = Il2CppSymbols.InheritsModulePatch(namedType);
            if (isModulePatch)
            {
                if (namedType.IsAbstract)
                {
                    continue;
                }

                AnalyzeModulePatchType(
                    compilation,
                    project,
                    namedType,
                    universe,
                    lazyPrivateProbe,
                    existingInlinedByTarget,
                    existingInlinedByLocation,
                    results,
                    accumulator,
                    coverage,
                    ref suppressedInSourceCount);
                continue;
            }

            AnalyzeHarmonyPatchType(
                compilation,
                project,
                namedType,
                universe,
                lazyPrivateProbe,
                existingInlinedByTarget,
                existingInlinedByLocation,
                results,
                accumulator,
                coverage,
                ref suppressedInSourceCount);
        }

        // Imperative Harmony.Patch(...) calls across all source trees
        AnalyzeImperativeHarmonyPatchCalls(
            compilation,
            project,
            universe,
            lazyPrivateProbe,
            existingInlinedByTarget,
            existingInlinedByLocation,
            results,
            accumulator,
            ref suppressedInSourceCount,
            coverage);

        SuppressCoveredInlinedSptil008(project, universe, results, coverage);
    }

    private static void SuppressCoveredInlinedSptil008(
        ProjectHealthAnalyzer.DiscoveredProject project,
        InteropUniverse universe,
        List<DoctorDiagnostic> results,
        UnbuiltCoverageTracker coverage)
    {
        if (coverage.InlinedCandidates.Count == 0 || coverage.PatchedCallerKindsByMethod.Count == 0)
        {
            return;
        }

        foreach (var candidate in coverage.InlinedCandidates)
        {
            if (candidate.Method.InlinedInto is not { Count: > 0 } inlined)
            {
                continue;
            }

            var (callers, uncoveredCallers, patchedNamedCount, allCallersPatched) =
                PatchSafetyAnalyzer.PartitionInliningCallers(inlined, universe, candidate.HandlerKinds, coverage.PatchedCallerKindsByMethod);
            if (!allCallersPatched && patchedNamedCount <= 0)
            {
                continue;
            }

            var updatedRecommendedFix = allCallersPatched
                ? null
                : PatchSafetyAnalyzer.BuildInlinedCallersRecommendedFix(inlined, callers, uncoveredCallers, patchedNamedCount);

            var hasCandidateLocation =
                !string.IsNullOrWhiteSpace(candidate.FilePath) &&
                candidate.Line.HasValue;
            var quotedMemberSuffix = $".{candidate.TargetMember}'";

            for (var i = results.Count - 1; i >= 0; i--)
            {
                var d = results[i];
                if (!string.Equals(d.RuleId, RuleIds.Sptil008InlinedTarget, StringComparison.Ordinal) ||
                    !string.Equals(d.AssemblyName, project.AssemblyName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (!string.IsNullOrWhiteSpace(d.TargetType))
                {
                    if (!string.Equals(d.TargetType, candidate.TargetType, StringComparison.Ordinal) ||
                        !string.Equals(d.TargetMember ?? string.Empty, candidate.TargetMember, StringComparison.Ordinal))
                    {
                        continue;
                    }
                }

                var hasDiagLocation =
                    !string.IsNullOrWhiteSpace(d.FilePath) &&
                    d.Line.HasValue;
                var matchesMessageMember =
                    !string.IsNullOrWhiteSpace(d.TargetType) ||
                    d.Message.Contains(quotedMemberSuffix, StringComparison.Ordinal);

                bool isMatch;
                if (hasCandidateLocation && hasDiagLocation)
                {
                    isMatch =
                        string.Equals(d.FilePath, candidate.FilePath, StringComparison.OrdinalIgnoreCase) &&
                        d.Line == candidate.Line &&
                        matchesMessageMember;
                }
                else
                {
                    isMatch =
                        string.Equals(d.SourceType, candidate.SourceType, StringComparison.Ordinal) &&
                        string.Equals(d.SourceMember ?? string.Empty, candidate.SourceMember, StringComparison.Ordinal) &&
                        matchesMessageMember;
                }

                if (isMatch)
                {
                    if (allCallersPatched)
                    {
                        results.RemoveAt(i);
                    }
                    else if (updatedRecommendedFix is not null)
                    {
                        results[i] = d with { RecommendedFix = updatedRecommendedFix };
                    }
                }
            }
        }
    }

    public static void AnalyzeBuiltCompilationParity(
        CSharpCompilation compilation,
        ProjectHealthAnalyzer.DiscoveredProject project,
        InteropUniverse universe,
        List<DoctorDiagnostic> existingDiagnostics,
        List<DoctorDiagnostic> results,
        UnbuiltPatchSummaryAccumulator accumulator,
        ref int suppressedInSourceCount)
    {
        var lazyPrivateProbe = new Lazy<CSharpCompilation>(
            () => Il2CppSymbols.CreatePrivateMetadataProbe(compilation),
            LazyThreadSafetyMode.ExecutionAndPublication);

        var existingInlinedByTarget = new HashSet<(string SourceType, string SourceMember, string TargetType, string TargetMember)>();
        var existingInlinedByLocation = new HashSet<(string FilePath, int Line)>();
        var existingEngineAKeys = new HashSet<(string AssemblyName, string RuleId, string SourceType, string SourceMember, string TargetType, string TargetMember)>(
            TupleKeyComparer.Instance);

        foreach (var d in existingDiagnostics)
        {
            if (string.Equals(d.RuleId, RuleIds.Sptil008InlinedTarget, StringComparison.Ordinal))
            {
                if (!string.IsNullOrWhiteSpace(d.FilePath) && d.Line.HasValue)
                {
                    existingInlinedByLocation.Add((d.FilePath!, d.Line.Value));
                }

                if (!string.IsNullOrWhiteSpace(d.SourceType) &&
                    !string.IsNullOrWhiteSpace(d.TargetType) &&
                    !string.IsNullOrWhiteSpace(d.TargetMember))
                {
                    existingInlinedByTarget.Add((d.SourceType!, d.SourceMember ?? string.Empty, d.TargetType!, d.TargetMember!));
                }
            }

            if (!string.IsNullOrWhiteSpace(d.SourceType))
            {
                existingEngineAKeys.Add((
                    d.AssemblyName,
                    d.RuleId,
                    d.SourceType!,
                    d.SourceMember ?? string.Empty,
                    d.TargetType ?? string.Empty,
                    d.TargetMember ?? string.Empty));
            }
        }

        // 1. Keep imperative harmony.Patch(...) checks active even when a built .dll exists, deduped against Engine A
        var imperativeResults = new List<DoctorDiagnostic>();
        var builtCoverage = new UnbuiltCoverageTracker();
        AnalyzeImperativeHarmonyPatchCalls(
            compilation,
            project,
            universe,
            lazyPrivateProbe,
            existingInlinedByTarget,
            existingInlinedByLocation,
            imperativeResults,
            accumulator,
            ref suppressedInSourceCount,
            builtCoverage);

        foreach (var d in imperativeResults)
        {
            var key = (
                d.AssemblyName,
                d.RuleId,
                d.SourceType ?? string.Empty,
                d.SourceMember ?? string.Empty,
                d.TargetType ?? string.Empty,
                d.TargetMember ?? string.Empty);
            if (!existingEngineAKeys.Contains(key))
            {
                results.Add(d);
            }
        }

        // 1b. If Engine B emitted SPTIL008 on a built project (e.g. because Engine A already suppressed it as 100%-covered),
        //     or if Engine A emitted SPTIL008 whose callers may be covered by imperative harmony.Patch(...) calls,
        //     collect declared ModulePatch/[HarmonyPatch] coverage without touching accumulator/diagnostics and apply subtraction.
        var hasResultsSptil008 = results.Any(static d => string.Equals(d.RuleId, RuleIds.Sptil008InlinedTarget, StringComparison.Ordinal));
        var hasExistingSptil008WithImperativeCoverage =
            builtCoverage.PatchedCallerKindsByMethod.Count > 0 &&
            existingDiagnostics.Any(d =>
                string.Equals(d.RuleId, RuleIds.Sptil008InlinedTarget, StringComparison.Ordinal) &&
                string.Equals(d.AssemblyName, project.AssemblyName, StringComparison.OrdinalIgnoreCase));
        if (hasResultsSptil008 || hasExistingSptil008WithImperativeCoverage)
        {
            var visitedTypes = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
            CollectAllSourceClasses(compilation.Assembly.GlobalNamespace, visitedTypes);
            var scratchResults = new List<DoctorDiagnostic>();
            var scratchAccumulator = new UnbuiltPatchSummaryAccumulator();
            var scratchSuppressed = 0;

            foreach (var namedType in visitedTypes)
            {
                if (Il2CppSymbols.InheritsModulePatch(namedType))
                {
                    if (!namedType.IsAbstract)
                    {
                        AnalyzeModulePatchType(
                            compilation,
                            project,
                            namedType,
                            universe,
                            lazyPrivateProbe,
                            existingInlinedByTarget,
                            existingInlinedByLocation,
                            scratchResults,
                            scratchAccumulator,
                            builtCoverage,
                            ref scratchSuppressed);
                    }
                    continue;
                }

                AnalyzeHarmonyPatchType(
                    compilation,
                    project,
                    namedType,
                    universe,
                    lazyPrivateProbe,
                    existingInlinedByTarget,
                    existingInlinedByLocation,
                    scratchResults,
                    scratchAccumulator,
                    builtCoverage,
                    ref scratchSuppressed);
            }

            if (hasResultsSptil008)
            {
                SuppressCoveredInlinedSptil008(project, universe, results, builtCoverage);
            }

            if (hasExistingSptil008WithImperativeCoverage)
            {
                SuppressCoveredInlinedSptil008(project, universe, existingDiagnostics, builtCoverage);
            }
        }

        // 2. Share (SourceType, SourceMember) symbol lookup to:
        //    (a) honor inline [SuppressMessage("SptIl2CppDoctor", "SHARED_NATIVE_BODY"|"UNRESOLVED_DYNAMIC_TARGET")] and built .pdata SPTIL008 waivers, and
        //    (b) backfill FilePath:Line:Column provenance on built-project SHARED_NATIVE_BODY, MISSING_TARGET, UNRESOLVED_DYNAMIC_TARGET, and .pdata SPTIL008 diagnostics.
        var typeLookup = BuildSourceTypeLookup(compilation);
        for (var i = existingDiagnostics.Count - 1; i >= 0; i--)
        {
            var d = existingDiagnostics[i];
            if (!string.Equals(d.AssemblyName, project.AssemblyName, StringComparison.OrdinalIgnoreCase) ||
                string.IsNullOrWhiteSpace(d.SourceType))
            {
                continue;
            }

            var isUnenrichedBuiltPdataSptil008 =
                d.FilePath is null &&
                string.Equals(d.RuleId, RuleIds.Sptil008InlinedTarget, StringComparison.Ordinal);
            var isWaivableBinaryRule =
                string.Equals(d.RuleId, RuleIds.SharedNativeBody, StringComparison.Ordinal) ||
                string.Equals(d.RuleId, RuleIds.UnresolvedDynamicTarget, StringComparison.Ordinal) ||
                isUnenrichedBuiltPdataSptil008;
            var isProvenanceBackfillRule =
                isWaivableBinaryRule ||
                string.Equals(d.RuleId, RuleIds.MissingTarget, StringComparison.Ordinal);

            if (!isProvenanceBackfillRule)
            {
                continue;
            }

            if (!TryLookupSourcePatchSymbol(
                    compilation,
                    lazyPrivateProbe,
                    typeLookup,
                    d.SourceType!,
                    d.SourceMember,
                    d.TargetType,
                    d.TargetMember,
                    out var enclosingType,
                    out var enclosingMember,
                    out var providerLocation))
            {
                continue;
            }

            if (isWaivableBinaryRule &&
                IsRuleSuppressedInSource(
                    compilation,
                    providerLocation ?? Location.None,
                    enclosingMember,
                    enclosingType,
                    d.RuleId))
            {
                existingDiagnostics.RemoveAt(i);
                suppressedInSourceCount++;
                continue;
            }

            if (d.FilePath is null && providerLocation is { IsInSource: true })
            {
                var (filePath, line, column, endLine) = ExtractLocation(providerLocation, project.CsprojPath);
                existingDiagnostics[i] = d with
                {
                    FilePath = filePath,
                    Line = line,
                    Column = column,
                    EndLine = endLine,
                };
            }
        }
    }

    private sealed class TupleKeyComparer : IEqualityComparer<(string A, string B, string C, string D, string E, string F)>
    {
        public static readonly TupleKeyComparer Instance = new();

        public bool Equals((string A, string B, string C, string D, string E, string F) x, (string A, string B, string C, string D, string E, string F) y) =>
            string.Equals(x.A, y.A, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(x.B, y.B, StringComparison.Ordinal) &&
            string.Equals(x.C, y.C, StringComparison.Ordinal) &&
            string.Equals(x.D, y.D, StringComparison.Ordinal) &&
            string.Equals(x.E, y.E, StringComparison.Ordinal) &&
            string.Equals(x.F, y.F, StringComparison.Ordinal);

        public int GetHashCode((string A, string B, string C, string D, string E, string F) obj) =>
            HashCode.Combine(
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.A),
                StringComparer.Ordinal.GetHashCode(obj.B),
                StringComparer.Ordinal.GetHashCode(obj.C),
                StringComparer.Ordinal.GetHashCode(obj.D),
                StringComparer.Ordinal.GetHashCode(obj.E),
                StringComparer.Ordinal.GetHashCode(obj.F));
    }

    private static Dictionary<string, INamedTypeSymbol> BuildSourceTypeLookup(CSharpCompilation compilation)
    {
        var types = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        CollectAllSourceClasses(compilation.Assembly.GlobalNamespace, types);
        var map = new Dictionary<string, INamedTypeSymbol>(types.Count, StringComparer.Ordinal);
        foreach (var t in types)
        {
            var clrName = Il2CppSymbols.BuildClrMetadataTypeName(t.OriginalDefinition);
            map.TryAdd(clrName, t);
        }

        return map;
    }

    private static bool TryLookupSourcePatchSymbol(
        CSharpCompilation compilation,
        Lazy<CSharpCompilation> lazyPrivateProbe,
        Dictionary<string, INamedTypeSymbol> typeLookup,
        string sourceTypeName,
        string? sourceMemberName,
        string? targetTypeName,
        string? targetMemberName,
        out INamedTypeSymbol? enclosingType,
        out ISymbol? enclosingMember,
        out Location? providerLocation)
    {
        enclosingType = null;
        enclosingMember = null;
        providerLocation = null;

        if (!typeLookup.TryGetValue(sourceTypeName, out var namedType))
        {
            return false;
        }

        enclosingType = namedType;

        // Class-level [HarmonyPatch] attribute
        if (string.IsNullOrWhiteSpace(sourceMemberName) ||
            string.Equals(sourceMemberName, "[HarmonyPatch]", StringComparison.Ordinal))
        {
            var classAttrs = CollectHarmonyPatchAttrs(namedType);
            providerLocation = classAttrs.Count > 0
                ? classAttrs[0].ApplicationSyntaxReference?.GetSyntax().GetLocation() ?? Il2CppSymbols.GetPrimaryLocation(namedType)
                : Il2CppSymbols.GetPrimaryLocation(namedType);
            return true;
        }

        // Disambiguate ModulePatch GetTargetMethod() against overloaded helper GetTargetMethod(...) methods
        if (string.Equals(sourceMemberName, "GetTargetMethod", StringComparison.Ordinal))
        {
            if (HarmonyPatchSafetyAnalyzer.FindDeclaredGetTargetMethod(namedType) is { } declaredGtm)
            {
                enclosingMember = declaredGtm;
                providerLocation = Il2CppSymbols.GetPrimaryLocation(declaredGtm);
                return true;
            }

            if (HarmonyPatchSafetyAnalyzer.FindInheritedGetTargetMethod(namedType) is { } inherited)
            {
                enclosingMember = inherited;
                providerLocation = Il2CppSymbols.GetPrimaryLocation(namedType);
                return true;
            }
        }

        var candidates = namedType.GetMembers(sourceMemberName)
            .Where(static m => !m.IsImplicitlyDeclared)
            .ToList();

        if (candidates.Count == 1)
        {
            enclosingMember = candidates[0];
            providerLocation = GetMemberPatchLocation(candidates[0]);
            return true;
        }

        if (candidates.Count > 1)
        {
            var patchMethods = candidates
                .OfType<IMethodSymbol>()
                .Where(static m => CollectHarmonyPatchAttrs(m).Count > 0 || IsClassScopedHarmonyHandlerMethod(m))
                .ToList();
            if (patchMethods.Count == 1)
            {
                enclosingMember = patchMethods[0];
                providerLocation = GetMemberPatchLocation(patchMethods[0]);
                return true;
            }

            var pool = patchMethods.Count > 1 ? patchMethods : candidates.OfType<IMethodSymbol>().ToList();
            if (pool.Count > 1 && (!string.IsNullOrWhiteSpace(targetTypeName) || !string.IsNullOrWhiteSpace(targetMemberName)))
            {
                var classHarmonyAttrs = CollectHarmonyPatchAttrs(namedType);
                var targetMatched = new List<IMethodSymbol>();
                foreach (var m in pool)
                {
                    var methodAttrs = CollectHarmonyPatchAttrs(m);
                    var combined = new List<AttributeData>(methodAttrs.Count + classHarmonyAttrs.Count);
                    combined.AddRange(methodAttrs);
                    combined.AddRange(classHarmonyAttrs);
                    if (combined.Count == 0)
                    {
                        continue;
                    }

                    var loc = GetMemberPatchLocation(m) ?? Location.None;
                    var resolved = PatchTargetResolver.ResolveFromHarmonyAttributes(
                        compilation,
                        lazyPrivateProbe,
                        combined,
                        isMethodLevel: methodAttrs.Count > 0,
                        loc,
                        CancellationToken.None);

                    if (MatchesDiagnosticTarget(resolved, combined, targetTypeName, targetMemberName))
                    {
                        targetMatched.Add(m);
                    }
                }

                if (targetMatched.Count == 1)
                {
                    enclosingMember = targetMatched[0];
                    providerLocation = GetMemberPatchLocation(targetMatched[0]);
                    return true;
                }
            }

            // Ambiguous overloads: do NOT guess the first overload (prevents cross-overload waiver transfer and wrong line numbers);
            // keep enclosingType so class-level / assembly-level [SuppressMessage] waivers still apply cleanly.
            return true;
        }

        providerLocation = Il2CppSymbols.GetPrimaryLocation(namedType);
        return true;
    }

    private static Location? GetMemberPatchLocation(ISymbol member)
    {
        if (member is IMethodSymbol m)
        {
            var attrs = CollectHarmonyPatchAttrs(m);
            if (attrs.Count > 0 && attrs[0].ApplicationSyntaxReference?.GetSyntax().GetLocation() is { } attrLoc)
            {
                return attrLoc;
            }
        }

        return Il2CppSymbols.GetPrimaryLocation(member);
    }

    private static bool MatchesDiagnosticTarget(
        ResolvedPatchTarget resolved,
        IReadOnlyList<AttributeData> harmonyAttrs,
        string? targetTypeName,
        string? targetMemberName)
    {
        if (!string.IsNullOrWhiteSpace(targetTypeName))
        {
            if (resolved.TargetType is null)
            {
                return false;
            }

            var clrType = Il2CppSymbols.BuildClrMetadataTypeName(resolved.TargetType.OriginalDefinition);
            if (!string.Equals(clrType, targetTypeName, StringComparison.Ordinal))
            {
                return false;
            }
        }

        if (!string.IsNullOrWhiteSpace(targetMemberName))
        {
            if (resolved.TargetMethod is not null)
            {
                var resolvedName = resolved.TargetMethod.MethodKind switch
                {
                    MethodKind.Constructor => ".ctor",
                    MethodKind.StaticConstructor => ".cctor",
                    _ => resolved.TargetMethod.MetadataName,
                };
                return string.Equals(resolvedName, targetMemberName, StringComparison.Ordinal);
            }

            foreach (var attr in harmonyAttrs)
            {
                foreach (var arg in attr.ConstructorArguments)
                {
                    if (arg.Value is string rawName &&
                        !string.IsNullOrWhiteSpace(rawName) &&
                        (string.Equals(rawName, targetMemberName, StringComparison.Ordinal) ||
                         string.Equals($"get_{rawName}", targetMemberName, StringComparison.Ordinal) ||
                         string.Equals($"set_{rawName}", targetMemberName, StringComparison.Ordinal)))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        return true;
    }

    private static void CollectAllSourceClasses(INamespaceSymbol ns, HashSet<INamedTypeSymbol> results)
    {
        foreach (var type in ns.GetTypeMembers())
        {
            CollectNestedClasses(type, results);
        }

        foreach (var childNs in ns.GetNamespaceMembers())
        {
            CollectAllSourceClasses(childNs, results);
        }
    }

    private static void CollectNestedClasses(INamedTypeSymbol type, HashSet<INamedTypeSymbol> results)
    {
        if (type.TypeKind == TypeKind.Class && !type.IsImplicitlyDeclared && !type.DeclaringSyntaxReferences.IsEmpty)
        {
            results.Add(type);
        }

        foreach (var nested in type.GetTypeMembers())
        {
            CollectNestedClasses(nested, results);
        }
    }

    private static void AnalyzeModulePatchType(
        CSharpCompilation compilation,
        ProjectHealthAnalyzer.DiscoveredProject project,
        INamedTypeSymbol namedType,
        InteropUniverse universe,
        Lazy<CSharpCompilation> lazyPrivateProbe,
        HashSet<(string SourceType, string SourceMember, string TargetType, string TargetMember)> existingInlinedByTarget,
        HashSet<(string FilePath, int Line)> existingInlinedByLocation,
        List<DoctorDiagnostic> results,
        UnbuiltPatchSummaryAccumulator accumulator,
        UnbuiltCoverageTracker coverage,
        ref int suppressedInSourceCount)
    {
        var getTargetMethod = HarmonyPatchSafetyAnalyzer.FindDeclaredGetTargetMethod(namedType);
        Location? providerLocOverride = null;
        if (getTargetMethod is null)
        {
            getTargetMethod = HarmonyPatchSafetyAnalyzer.FindInheritedGetTargetMethod(namedType);
            if (getTargetMethod is null)
            {
                return;
            }

            providerLocOverride = Il2CppSymbols.GetPrimaryLocation(namedType);
        }

        if (!PatchTargetResolver.TryGetOperationForMethodSymbol(compilation, getTargetMethod, out var targetBlocks))
        {
            return;
        }

        var (sameClassMethods, sameClassInitializers) = CollectClassOperations(compilation, namedType);
        if (!SymbolEqualityComparer.Default.Equals(getTargetMethod.ContainingType, namedType))
        {
            var (baseMethods, baseInits) = CollectClassOperations(compilation, getTargetMethod.ContainingType);
            foreach (var kv in baseMethods) sameClassMethods.TryAdd(kv.Key, kv.Value);
            foreach (var kv in baseInits) sameClassInitializers.TryAdd(kv.Key, kv.Value);
        }

        var target = PatchTargetResolver.ResolveFromMethodBody(
            compilation,
            lazyPrivateProbe,
            getTargetMethod,
            targetBlocks,
            sameClassMethods,
            sameClassInitializers,
            concretePatchType: namedType,
            overrideProviderLocation: providerLocOverride);

        var isReverseOnly = IsReverseOnlyPatchType(namedType);
        var handlerKinds = CollectTypeActiveHandlerKinds(namedType, isModulePatch: true);
        var sourceTypeName = Il2CppSymbols.BuildClrMetadataTypeName(namedType.OriginalDefinition);
        EvaluateResolvedOrDynamicTarget(
            compilation,
            project,
            namedType,
            getTargetMethod,
            sourceTypeName,
            getTargetMethod.Name,
            target,
            targetBlocks,
            isReverseOnly,
            handlerKinds,
            universe,
            existingInlinedByTarget,
            existingInlinedByLocation,
            results,
            accumulator,
            ref suppressedInSourceCount,
            coverage);
    }

    private static void AnalyzeHarmonyPatchType(
        CSharpCompilation compilation,
        ProjectHealthAnalyzer.DiscoveredProject project,
        INamedTypeSymbol namedType,
        InteropUniverse universe,
        Lazy<CSharpCompilation> lazyPrivateProbe,
        HashSet<(string SourceType, string SourceMember, string TargetType, string TargetMember)> existingInlinedByTarget,
        HashSet<(string FilePath, int Line)> existingInlinedByLocation,
        List<DoctorDiagnostic> results,
        UnbuiltPatchSummaryAccumulator accumulator,
        UnbuiltCoverageTracker coverage,
        ref int suppressedInSourceCount)
    {
        var classHarmonyAttrs = CollectHarmonyPatchAttrs(namedType);
        var isClassReverse = HasReversePatchAttr(namedType);
        IMethodSymbol? harmonyTargetMethod = null;
        IMethodSymbol? harmonyTargetMethods = null;
        var hasMethodLevelPatch = false;
        var hasClassScopedHandler = false;
        HashSet<IMethodSymbol>? methodScopedMethods = null;
        var sourceTypeName = Il2CppSymbols.BuildClrMetadataTypeName(namedType.OriginalDefinition);

        foreach (var member in namedType.GetMembers())
        {
            if (member is not IMethodSymbol method || method.IsImplicitlyDeclared)
            {
                continue;
            }

            var methodAttrs = CollectHarmonyPatchAttrs(method);
            if (methodAttrs.Count > 0)
            {
                hasMethodLevelPatch = true;
                (methodScopedMethods ??= new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default)).Add(method);
                var combined = new List<AttributeData>(methodAttrs.Count + classHarmonyAttrs.Count);
                combined.AddRange(methodAttrs);
                combined.AddRange(classHarmonyAttrs);
                var loc = methodAttrs[0].ApplicationSyntaxReference?.GetSyntax().GetLocation()
                          ?? Il2CppSymbols.GetPrimaryLocation(method);
                var target = PatchTargetResolver.ResolveFromHarmonyAttributes(
                    compilation,
                    lazyPrivateProbe,
                    combined,
                    isMethodLevel: true,
                    loc,
                    CancellationToken.None);

                var methodHandlerKinds = CollectMethodActiveHandlerKinds(method, isModulePatch: false);
                EvaluateResolvedOrDynamicTarget(
                    compilation,
                    project,
                    namedType,
                    method,
                    sourceTypeName,
                    method.Name,
                    target,
                    default,
                    isClassReverse || HasReversePatchAttr(method),
                    methodHandlerKinds,
                    universe,
                    existingInlinedByTarget,
                    existingInlinedByLocation,
                    results,
                    accumulator,
                    ref suppressedInSourceCount,
                    coverage);
            }
            else if (IsClassScopedHarmonyHandlerMethod(method))
            {
                hasClassScopedHandler = true;
            }

            foreach (var attr in method.GetAttributes())
            {
                if (Il2CppSymbols.IsExactType(attr.AttributeClass, "HarmonyLib", "HarmonyTargetMethod"))
                {
                    harmonyTargetMethod = method;
                }
                else if (Il2CppSymbols.IsExactType(attr.AttributeClass, "HarmonyLib", "HarmonyTargetMethods"))
                {
                    harmonyTargetMethods = method;
                }
            }

            if (classHarmonyAttrs.Count > 0)
            {
                if (harmonyTargetMethod is null && string.Equals(method.Name, "TargetMethod", StringComparison.Ordinal))
                {
                    harmonyTargetMethod = method;
                }
                else if (harmonyTargetMethods is null && string.Equals(method.Name, "TargetMethods", StringComparison.Ordinal))
                {
                    harmonyTargetMethods = method;
                }
            }
        }

        if (harmonyTargetMethods is not null)
        {
            accumulator.TotalPatches++;
            accumulator.UnresolvedDynamicPatches++;
            var tmLoc = Il2CppSymbols.GetPrimaryLocation(harmonyTargetMethods);
            if (IsRuleSuppressedInSource(compilation, tmLoc, harmonyTargetMethods, namedType, RuleIds.UnresolvedDynamicTarget))
            {
                suppressedInSourceCount++;
                return;
            }

            var (filePath, line, column, endLine) = ExtractLocation(tmLoc, project.CsprojPath);
            results.Add(new DoctorDiagnostic(
                RuleId: RuleIds.UnresolvedDynamicTarget,
                Severity: DoctorSeverity.Info,
                Certainty: DiagnosticCertainty.ManualCheck,
                Message: $"Patch '{sourceTypeName}.{harmonyTargetMethods.Name}' uses dynamic plural TargetMethods(); verify resolved targets in BepInEx/LogOutput.log at startup.",
                RecommendedFix: "Verify the dynamically resolved targets at runtime in BepInEx/LogOutput.log or inspect candidate methods with 'spt-il2cpp-doctor inspect'.",
                AssemblyName: project.AssemblyName,
                AssemblyPath: null,
                SourceType: sourceTypeName,
                SourceMember: harmonyTargetMethods.Name,
                TargetAssembly: null,
                TargetType: null,
                TargetMember: null,
                FilePath: filePath,
                Line: line,
                Column: column,
                EndLine: endLine));
            return;
        }

        if (harmonyTargetMethod is not null &&
            PatchTargetResolver.TryGetOperationForMethodSymbol(compilation, harmonyTargetMethod, out var tmBlocks))
        {
            var (sameClassMethods, sameClassInitializers) = CollectClassOperations(compilation, namedType);
            var target = PatchTargetResolver.ResolveFromMethodBody(
                compilation,
                lazyPrivateProbe,
                harmonyTargetMethod,
                tmBlocks,
                sameClassMethods,
                sameClassInitializers,
                concretePatchType: namedType);
            var classHandlerKinds = CollectTypeActiveHandlerKinds(namedType, isModulePatch: false, excludedMethods: methodScopedMethods);
            EvaluateResolvedOrDynamicTarget(
                compilation,
                project,
                namedType,
                harmonyTargetMethod,
                sourceTypeName,
                harmonyTargetMethod.Name,
                target,
                tmBlocks,
                isClassReverse || (classHandlerKinds == PatchSafetyAnalyzer.PatchHandlerKinds.None && IsReverseOnlyPatchType(namedType)),
                classHandlerKinds,
                universe,
                existingInlinedByTarget,
                existingInlinedByLocation,
                results,
                accumulator,
                ref suppressedInSourceCount,
                coverage);
            return;
        }

        if (classHarmonyAttrs.Count > 0 && (!hasMethodLevelPatch || hasClassScopedHandler))
        {
            var loc = classHarmonyAttrs[0].ApplicationSyntaxReference?.GetSyntax().GetLocation()
                      ?? Il2CppSymbols.GetPrimaryLocation(namedType);
            var target = PatchTargetResolver.ResolveFromHarmonyAttributes(
                compilation,
                lazyPrivateProbe,
                classHarmonyAttrs,
                isMethodLevel: false,
                loc,
                CancellationToken.None);
            var classHandlerKinds = CollectTypeActiveHandlerKinds(namedType, isModulePatch: false, excludedMethods: methodScopedMethods);
            EvaluateResolvedOrDynamicTarget(
                compilation,
                project,
                namedType,
                null,
                sourceTypeName,
                "[HarmonyPatch]",
                target,
                default,
                isClassReverse || (classHandlerKinds == PatchSafetyAnalyzer.PatchHandlerKinds.None && IsReverseOnlyPatchType(namedType)),
                classHandlerKinds,
                universe,
                existingInlinedByTarget,
                existingInlinedByLocation,
                results,
                accumulator,
                ref suppressedInSourceCount,
                coverage);
        }
    }

    private static bool IsClassScopedHarmonyHandlerMethod(IMethodSymbol method)
    {
        foreach (var attr in method.GetAttributes())
        {
            if (Il2CppSymbols.IsExactType(attr.AttributeClass, "HarmonyLib", "HarmonyPrefix") ||
                Il2CppSymbols.IsExactType(attr.AttributeClass, "HarmonyLib", "HarmonyPostfix") ||
                Il2CppSymbols.IsExactType(attr.AttributeClass, "HarmonyLib", "HarmonyFinalizer") ||
                Il2CppSymbols.IsExactType(attr.AttributeClass, "HarmonyLib", "HarmonyTranspiler") ||
                Il2CppSymbols.IsExactType(attr.AttributeClass, "HarmonyLib", "HarmonyILManipulator") ||
                Il2CppSymbols.IsExactType(attr.AttributeClass, "HarmonyLib", "HarmonyReversePatch"))
            {
                return true;
            }
        }

        return method.Name is "Prefix" or "Postfix" or "Finalizer" or "Transpiler" or "ILManipulator";
    }

    private static void AnalyzeImperativeHarmonyPatchCalls(
        CSharpCompilation compilation,
        ProjectHealthAnalyzer.DiscoveredProject project,
        InteropUniverse universe,
        Lazy<CSharpCompilation> lazyPrivateProbe,
        HashSet<(string SourceType, string SourceMember, string TargetType, string TargetMember)> existingInlinedByTarget,
        HashSet<(string FilePath, int Line)> existingInlinedByLocation,
        List<DoctorDiagnostic> results,
        UnbuiltPatchSummaryAccumulator accumulator,
        ref int suppressedInSourceCount,
        UnbuiltCoverageTracker? coverage = null)
    {
        foreach (var tree in compilation.SyntaxTrees)
        {
            if (tree.FilePath.StartsWith("<SptIl2CppDoctor.", StringComparison.Ordinal))
            {
                continue;
            }

            var root = tree.GetRoot();
            var hasPatchCall = false;
            foreach (var invSyntax in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                var nameText = invSyntax.Expression switch
                {
                    MemberAccessExpressionSyntax ma => ma.Name.Identifier.ValueText,
                    MemberBindingExpressionSyntax mb => mb.Name.Identifier.ValueText,
                    IdentifierNameSyntax id => id.Identifier.ValueText,
                    _ => null,
                };
                if (string.Equals(nameText, "Patch", StringComparison.Ordinal))
                {
                    hasPatchCall = true;
                    break;
                }
            }

            if (!hasPatchCall)
            {
                continue;
            }

            var semanticModel = compilation.GetSemanticModel(tree);
            foreach (var invSyntax in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                if (semanticModel.GetOperation(invSyntax) is not IInvocationOperation invOp)
                {
                    continue;
                }

                var method = invOp.TargetMethod;
                if (!string.Equals(method.Name, "Patch", StringComparison.Ordinal) ||
                    !Il2CppSymbols.IsExactType(method.ContainingType, "HarmonyLib", "Harmony"))
                {
                    continue;
                }

                IArgumentOperation? originalArg = null;
                foreach (var arg in invOp.Arguments)
                {
                    if (arg.Parameter is { Name: "original" } || (arg.Parameter is { Ordinal: 0 } && originalArg is null))
                    {
                        originalArg = arg;
                    }
                }

                if (originalArg is null)
                {
                    continue;
                }

                var enclosing = semanticModel.GetEnclosingSymbol(invSyntax.SpanStart);
                var enclosingType = enclosing?.ContainingType;

                // Skip SPT's own ModulePatch framework internals (e.g. ModulePatch.Enable calling _harmony.Patch(TargetMethod, ...))
                if (Il2CppSymbols.IsExactType(enclosingType, "SPTushonka.Reflection.Patching", "ModulePatch"))
                {
                    continue;
                }

                var target = PatchTargetResolver.ResolveExpressionInEnclosingBlock(
                    compilation,
                    lazyPrivateProbe,
                    originalArg.Value,
                    invSyntax.GetLocation(),
                    enclosingType);

                // Skip reusable helper wrappers taking MethodBase as a parameter (target is supplied by callers, not dynamically lost here)
                if (target.TargetType is null && IsParameterBackedExpression(originalArg.Value))
                {
                    continue;
                }

                var sourceTypeName = enclosingType is not null
                    ? Il2CppSymbols.BuildClrMetadataTypeName(enclosingType.OriginalDefinition)
                    : project.AssemblyName;
                var sourceMemberName = enclosing?.Name ?? "Patch";
                var imperativeHandlerKinds = ExtractImperativeHandlerKinds(invOp);
                EvaluateResolvedOrDynamicTarget(
                    compilation,
                    project,
                    enclosingType,
                    enclosing,
                    sourceTypeName,
                    sourceMemberName,
                    target,
                    ImmutableArray.Create(originalArg.Value),
                    isReverseOnly: false,
                    imperativeHandlerKinds,
                    universe,
                    existingInlinedByTarget,
                    existingInlinedByLocation,
                    results,
                    accumulator,
                    ref suppressedInSourceCount,
                    coverage);
            }
        }
    }

    private static PatchSafetyAnalyzer.PatchHandlerKinds ExtractImperativeHandlerKinds(IInvocationOperation invOp)
    {
        var kinds = PatchSafetyAnalyzer.PatchHandlerKinds.None;
        foreach (var arg in invOp.Arguments)
        {
            if (arg.Parameter is null || !IsNonNullHarmonyMethodArgument(arg))
            {
                continue;
            }

            if (string.Equals(arg.Parameter.Name, "prefix", StringComparison.OrdinalIgnoreCase))
            {
                kinds |= PatchSafetyAnalyzer.PatchHandlerKinds.Prefix;
            }
            else if (string.Equals(arg.Parameter.Name, "postfix", StringComparison.OrdinalIgnoreCase))
            {
                kinds |= PatchSafetyAnalyzer.PatchHandlerKinds.Postfix;
            }
            else if (string.Equals(arg.Parameter.Name, "finalizer", StringComparison.OrdinalIgnoreCase))
            {
                kinds |= PatchSafetyAnalyzer.PatchHandlerKinds.Finalizer;
            }
        }

        return kinds;
    }

    private static bool IsNonNullHarmonyMethodArgument(IArgumentOperation arg)
    {
        if (arg.ArgumentKind == ArgumentKind.DefaultValue || arg.IsImplicit)
        {
            return false;
        }

        var value = arg.Value;
        while (value is IConversionOperation conv)
        {
            value = conv.Operand;
        }

        if (value is IDefaultValueOperation)
        {
            return false;
        }

        if (value.ConstantValue is { HasValue: true, Value: null })
        {
            return false;
        }

        return true;
    }

    private static bool IsParameterBackedExpression(IOperation operation)
    {
        var current = operation;
        while (current is IConversionOperation conv)
        {
            current = conv.Operand;
        }

        return current is IParameterReferenceOperation;
    }

    private static void EvaluateResolvedOrDynamicTarget(
        CSharpCompilation compilation,
        ProjectHealthAnalyzer.DiscoveredProject project,
        INamedTypeSymbol? enclosingType,
        ISymbol? enclosingMember,
        string sourceTypeName,
        string sourceMemberName,
        ResolvedPatchTarget target,
        ImmutableArray<IOperation> providerOps,
        bool isReverseOnly,
        PatchSafetyAnalyzer.PatchHandlerKinds handlerKinds,
        InteropUniverse universe,
        HashSet<(string SourceType, string SourceMember, string TargetType, string TargetMember)> existingInlinedByTarget,
        HashSet<(string FilePath, int Line)> existingInlinedByLocation,
        List<DoctorDiagnostic> results,
        UnbuiltPatchSummaryAccumulator accumulator,
        ref int suppressedInSourceCount,
        UnbuiltCoverageTracker? coverage = null)
    {
        if (target.TargetType is null || target.TargetMethod is null)
        {
            if (target.IsUnresolvedDynamic && !ContainsErrorOrInvalidOperation(providerOps))
            {
                accumulator.TotalPatches++;
                accumulator.UnresolvedDynamicPatches++;
                if (IsRuleSuppressedInSource(compilation, target.ProviderLocation, enclosingMember, enclosingType, RuleIds.UnresolvedDynamicTarget))
                {
                    suppressedInSourceCount++;
                    return;
                }

                var (filePath, line, column, endLine) = ExtractLocation(target.ProviderLocation, project.CsprojPath);
                results.Add(new DoctorDiagnostic(
                    RuleId: RuleIds.UnresolvedDynamicTarget,
                    Severity: DoctorSeverity.Info,
                    Certainty: DiagnosticCertainty.ManualCheck,
                    Message: $"Patch '{sourceTypeName}.{sourceMemberName}' resolves its target dynamically and cannot be verified statically against MethodAddressToToken.db or .pdata.",
                    RecommendedFix: "Verify the dynamically resolved target in BepInEx/LogOutput.log at SPT 5.0 startup or inspect candidate methods with 'spt-il2cpp-doctor inspect'.",
                    AssemblyName: project.AssemblyName,
                    AssemblyPath: null,
                    SourceType: sourceTypeName,
                    SourceMember: sourceMemberName,
                    TargetAssembly: null,
                    TargetType: null,
                    TargetMember: null,
                    FilePath: filePath,
                    Line: line,
                    Column: column,
                    EndLine: endLine));
            }

            return;
        }

        if (!TryMapRoslynMethodToUniverse(universe, target.TargetType, target.TargetMethod, out var definingAsm, out var indexedType, out var indexedMethod))
        {
            return;
        }

        var backingKind = definingAsm.GetBackingKind(indexedMethod);
        var isIl2CppTarget =
            universe.GetAssemblyTier(definingAsm.ShortAssemblyName) == AssemblyOriginTier.Interop ||
            universe.IsIl2CppObjectType(indexedType) ||
            backingKind is Il2CppBackingKind.NativeMethod
                or Il2CppBackingKind.NativeInterfaceMethod
                or Il2CppBackingKind.FieldAccessor;

        accumulator.TotalPatches++;
        accumulator.ResolvedPatches++;

        if (!isIl2CppTarget || isReverseOnly)
        {
            return;
        }

        var (diagFile, diagLine, diagCol, diagEndLine) = ExtractLocation(target.ProviderLocation, project.CsprojPath);

        if (coverage is not null && handlerKinds != PatchSafetyAnalyzer.PatchHandlerKinds.None)
        {
            var callerKey = (definingAsm.ShortAssemblyName, indexedMethod.MetadataToken);
            coverage.PatchedCallerKindsByMethod[callerKey] =
                coverage.PatchedCallerKindsByMethod.TryGetValue(callerKey, out var existingKinds)
                    ? existingKinds | handlerKinds
                    : handlerKinds;
            if (indexedMethod.InlinedInto is { Count: > 0 })
            {
                coverage.InlinedCandidates.Add((
                    indexedMethod,
                    indexedType.FullName,
                    indexedMethod.Name,
                    sourceTypeName,
                    sourceMemberName,
                    diagFile,
                    diagLine,
                    handlerKinds));
            }
        }

        // 1. MethodAddressToToken.db -> SHARED_NATIVE_BODY (with [SharedBody] fallback)
        long targetRva = 0;
        var reportedSharedBody = false;
        if (universe.MethodAddressDb is { } db &&
            db.TryGetRva(definingAsm.ShortAssemblyName, indexedMethod.MetadataToken, out targetRva) &&
            targetRva > 0)
        {
            accumulator.MatchedMethodAddressDbPatches++;
            var sharedCount = db.GetSharedCount(targetRva);
            if (sharedCount > 1)
            {
                reportedSharedBody = true;
                if (IsRuleSuppressedInSource(compilation, target.ProviderLocation, enclosingMember, enclosingType, RuleIds.SharedNativeBody))
                {
                    suppressedInSourceCount++;
                }
                else
                {
                    var sharerNames = db.GetSharers(targetRva, maxResults: 5)
                        .Select(universe.FormatSharerDescription);
                    var guardStatus = InteropInspector.EvaluateSharedBodyGuard(
                        universe,
                        definingAsm,
                        indexedType,
                        indexedMethod,
                        targetRva,
                        sharedCount);
                    var guardSuffix = InteropInspector.FormatSharedBodyGuardSuffix(guardStatus, backingKind);
                    var isWin64Guarded = guardStatus == SharedBodyGuardStatus.Win64SlotGuarded;
                    results.Add(new DoctorDiagnostic(
                        RuleId: RuleIds.SharedNativeBody,
                        Severity: isWin64Guarded ? DoctorSeverity.Info : DoctorSeverity.Warning,
                        Certainty: isWin64Guarded ? DiagnosticCertainty.ManualCheck : DiagnosticCertainty.ConfirmedTrap,
                        Message: $"Target '{indexedType.FullName}.{indexedMethod.Name}' shares native RVA 0x{targetRva:X} with {sharedCount - 1} other method(s) ({string.Join(", ", sharerNames)}); a native detour intercepts all of them with mismatched arguments.{guardSuffix}",
                        RecommendedFix: "Patch a caller or callee that owns an unshared native body (Il2CppInterop 1.6.16+ SharedBodyGuard checks distinct class slots on Win64, not primitives, byref args, value-type 'this', Il2CppSystem.Object, generics, interfaces, or non-{1,2,4,8}B (>8B) struct return buffers).",
                        AssemblyName: project.AssemblyName,
                        AssemblyPath: null,
                        SourceType: sourceTypeName,
                        SourceMember: sourceMemberName,
                        TargetAssembly: definingAsm.ShortAssemblyName,
                        TargetType: indexedType.FullName,
                        TargetMember: indexedMethod.Name,
                        FilePath: diagFile,
                        Line: diagLine,
                        Column: diagCol,
                        EndLine: diagEndLine));
                }
            }
        }

        if (!reportedSharedBody && indexedMethod.SharedBody is { Count: > 1 } sharedBodyAttr)
        {
            if (IsRuleSuppressedInSource(compilation, target.ProviderLocation, enclosingMember, enclosingType, RuleIds.SharedNativeBody))
            {
                suppressedInSourceCount++;
            }
            else
            {
                var sharerList = sharedBodyAttr.Methods.Count > 0
                    ? string.Join(", ", sharedBodyAttr.Methods.Take(5))
                    : $"{sharedBodyAttr.Count - 1} other method(s)";
                results.Add(new DoctorDiagnostic(
                    RuleId: RuleIds.SharedNativeBody,
                    Severity: DoctorSeverity.Warning,
                    Certainty: DiagnosticCertainty.ConfirmedTrap,
                    Message: $"Target '{indexedType.FullName}.{indexedMethod.Name}' carries [SharedBody] sharing a native body with {sharedBodyAttr.Count - 1} other method(s) ({sharerList}); a native detour intercepts all of them with mismatched arguments.",
                    RecommendedFix: "Patch a caller or callee that owns an unshared native body (Il2CppInterop 1.6.16+ SharedBodyGuard checks distinct class slots on Win64, not primitives, byref args, value-type 'this', Il2CppSystem.Object, generics, interfaces, or non-{1,2,4,8}B (>8B) struct return buffers).",
                    AssemblyName: project.AssemblyName,
                    AssemblyPath: null,
                    SourceType: sourceTypeName,
                    SourceMember: sourceMemberName,
                    TargetAssembly: definingAsm.ShortAssemblyName,
                    TargetType: indexedType.FullName,
                    TargetMember: indexedMethod.Name,
                    FilePath: diagFile,
                    Line: diagLine,
                    Column: diagCol,
                    EndLine: diagEndLine));
            }
        }

        // 2. GameAssembly.dll .pdata unmarked leaf-function SPTIL008 fallback
        var targetKey = (sourceTypeName, sourceMemberName, indexedType.FullName, indexedMethod.Name);
        var alreadyCoveredByEngineB = diagLine.HasValue && existingInlinedByLocation.Contains((diagFile, diagLine.Value));
        if (indexedMethod.InlinedInto is null &&
            targetRva > 0 &&
            universe.PdataIndex.IsAvailable &&
            !indexedMethod.IsConstructor &&
            !indexedMethod.IsVirtual &&
            !indexedMethod.IsAbstract &&
            indexedMethod.CallerCount == 0 &&
            !PatchSafetyAnalyzer.IsUnityEngineMessage(indexedMethod, universe) &&
            !universe.PdataIndex.Contains(targetRva) &&
            !alreadyCoveredByEngineB &&
            !existingInlinedByTarget.Contains(targetKey))
        {
            if (IsRuleSuppressedInSource(compilation, target.ProviderLocation, enclosingMember, enclosingType, RuleIds.Sptil008InlinedTarget))
            {
                suppressedInSourceCount++;
            }
            else
            {
                existingInlinedByTarget.Add(targetKey);
                if (diagLine.HasValue)
                {
                    existingInlinedByLocation.Add((diagFile, diagLine.Value));
                }

                results.Add(new DoctorDiagnostic(
                    RuleId: RuleIds.Sptil008InlinedTarget,
                    Severity: DoctorSeverity.Warning,
                    Certainty: DiagnosticCertainty.ConfirmedTrap,
                    Message: $"Target '{indexedType.FullName}.{indexedMethod.Name}' (RVA 0x{targetRva:X}) has CallerCount(0) and no GameAssembly.dll .pdata unwind entry; native callers likely inlined this leaf function.",
                    RecommendedFix: "Inspect callers with 'spt-il2cpp-doctor inspect' and patch a higher-level non-inlined EFT/game caller instead.",
                    AssemblyName: project.AssemblyName,
                    AssemblyPath: null,
                    SourceType: sourceTypeName,
                    SourceMember: sourceMemberName,
                    TargetAssembly: definingAsm.ShortAssemblyName,
                    TargetType: indexedType.FullName,
                    TargetMember: indexedMethod.Name,
                    FilePath: diagFile,
                    Line: diagLine,
                    Column: diagCol,
                    EndLine: diagEndLine));
            }
        }
    }

    private static bool IsRuleSuppressedInSource(
        CSharpCompilation compilation,
        Location location,
        ISymbol? enclosingMember,
        INamedTypeSymbol? enclosingType,
        string ruleId)
    {
        var requireDoctorCategory = !ruleId.StartsWith("SPTIL", StringComparison.OrdinalIgnoreCase);

        for (var sym = enclosingMember;
             sym is not null && sym is not INamedTypeSymbol and not INamespaceSymbol;
             sym = sym.ContainingSymbol)
        {
            if (HasSuppressMessageAttribute(sym, ruleId, requireDoctorCategory, isAssemblyLevel: false))
            {
                return true;
            }

            if (sym is IMethodSymbol { AssociatedSymbol: { } associated } &&
                HasSuppressMessageAttribute(associated, ruleId, requireDoctorCategory, isAssemblyLevel: false))
            {
                return true;
            }
        }

        for (var cur = enclosingType; cur is not null; cur = cur.ContainingType)
        {
            if (HasSuppressMessageAttribute(cur, ruleId, requireDoctorCategory, isAssemblyLevel: false))
            {
                return true;
            }
        }

        if (HasSuppressMessageAttribute(compilation.Assembly, ruleId, requireDoctorCategory, isAssemblyLevel: true))
        {
            return true;
        }

        // Skip #pragma warning disable for non-SPTIL### binary rules (e.g. SHARED_NATIVE_BODY / UNRESOLVED_DYNAMIC_TARGET) to avoid CS1691 warnings
        if (requireDoctorCategory || !location.IsInSource || location.SourceTree is null)
        {
            return false;
        }

        var spanStart = location.SourceSpan.Start;
        var isDisabled = false;
        var root = location.SourceTree.GetRoot();
        foreach (var directive in root.DescendantTrivia().Select(static t => t.GetStructure()).OfType<PragmaWarningDirectiveTriviaSyntax>())
        {
            if (directive.SpanStart >= spanStart)
            {
                break;
            }

            var appliesToRule = directive.ErrorCodes.Count == 0;
            if (!appliesToRule)
            {
                foreach (var code in directive.ErrorCodes)
                {
                    if (string.Equals(code.ToString().Trim(), ruleId, StringComparison.OrdinalIgnoreCase))
                    {
                        appliesToRule = true;
                        break;
                    }
                }
            }

            if (appliesToRule)
            {
                isDisabled = directive.DisableOrRestoreKeyword.IsKind(SyntaxKind.DisableKeyword);
            }
        }

        return isDisabled;
    }

    private static bool HasSuppressMessageAttribute(
        ISymbol? symbol,
        string ruleId,
        bool requireDoctorCategory,
        bool isAssemblyLevel)
    {
        if (symbol is null)
        {
            return false;
        }

        foreach (var attr in symbol.GetAttributes())
        {
            if (!Il2CppSymbols.IsExactType(attr.AttributeClass, "System.Diagnostics.CodeAnalysis", "SuppressMessageAttribute") ||
                attr.ConstructorArguments.Length < 2 ||
                attr.ConstructorArguments[0].Value is not string category ||
                attr.ConstructorArguments[1].Value is not string checkId)
            {
                continue;
            }

            if (requireDoctorCategory &&
                !string.Equals(category.Trim(), "SptIl2CppDoctor", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!string.Equals(checkId, ruleId, StringComparison.OrdinalIgnoreCase) &&
                !checkId.StartsWith(ruleId + ":", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (isAssemblyLevel && HasScopedAssemblySuppressMessage(attr))
            {
                // Scoped [assembly: SuppressMessage(..., Scope="member"|"type"|"namespace", Target="...")] must NOT globally suppress the whole assembly
                continue;
            }

            return true;
        }

        return false;
    }

    private static bool HasScopedAssemblySuppressMessage(AttributeData attr)
    {
        foreach (var named in attr.NamedArguments)
        {
            if (string.Equals(named.Key, "Target", StringComparison.Ordinal) &&
                named.Value.Value is string target &&
                !string.IsNullOrWhiteSpace(target))
            {
                return true;
            }

            if (string.Equals(named.Key, "Scope", StringComparison.Ordinal) &&
                named.Value.Value is string scope &&
                !string.IsNullOrWhiteSpace(scope) &&
                !string.Equals(scope.Trim(), "module", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(scope.Trim(), "assembly", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryMapRoslynMethodToUniverse(
        InteropUniverse universe,
        INamedTypeSymbol targetType,
        IMethodSymbol targetMethod,
        out InteropAssemblyIndex definingAsm,
        out IndexedType indexedType,
        out IndexedMethod indexedMethod)
    {
        definingAsm = null!;
        indexedType = null!;
        indexedMethod = null!;

        var typeFullName = Il2CppSymbols.BuildClrMetadataTypeName(targetType.OriginalDefinition);
        var asmHint = targetType.OriginalDefinition.ContainingAssembly?.Name;
        var resolvedType = universe.ResolveType(asmHint, typeFullName, out var resolvedAsm);
        if (resolvedType is null || resolvedAsm is null)
        {
            return false;
        }

        var methodName = targetMethod.MethodKind switch
        {
            MethodKind.Constructor => ".ctor",
            MethodKind.StaticConstructor => ".cctor",
            _ => targetMethod.MetadataName,
        };

        var candidates = resolvedType.FindMethods(methodName);
        if (candidates.Count == 0)
        {
            return false;
        }

        IndexedMethod? matched = null;
        if (candidates.Count == 1)
        {
            matched = candidates[0];
        }
        else
        {
            var expectedArity = targetMethod.OriginalDefinition.Arity;
            var expectedParams = targetMethod.OriginalDefinition.Parameters;
            foreach (var c in candidates)
            {
                if (c.GenericArity != expectedArity || c.Parameters.Count != expectedParams.Length)
                {
                    continue;
                }

                var allMatch = true;
                for (var i = 0; i < expectedParams.Length; i++)
                {
                    var expectedIsByRef = expectedParams[i].RefKind != RefKind.None;
                    var actualIsByRef = c.Parameters[i].Type.Kind == TypeSigKind.ByRef;
                    if (expectedIsByRef != actualIsByRef)
                    {
                        allMatch = false;
                        break;
                    }

                    var expectedParamName = FormatRoslynTypeForUniverseMatch(expectedParams[i].Type);
                    var actualParamName = actualIsByRef && c.Parameters[i].Type.ElementType is not null
                        ? c.Parameters[i].Type.ElementType!.FullName
                        : c.Parameters[i].Type.FullName;
                    if (!string.Equals(expectedParamName, actualParamName, StringComparison.Ordinal))
                    {
                        allMatch = false;
                        break;
                    }
                }

                if (allMatch)
                {
                    matched = c;
                    break;
                }
            }
        }

        if (matched is null)
        {
            return false;
        }

        definingAsm = resolvedAsm;
        indexedType = resolvedType;
        indexedMethod = matched;
        return true;
    }

    private static string FormatRoslynTypeForUniverseMatch(ITypeSymbol type)
    {
        if (type is IArrayTypeSymbol arr)
        {
            var suffix = arr.Rank == 1 ? "[]" : "[" + new string(',', arr.Rank - 1) + "]";
            return FormatRoslynTypeForUniverseMatch(arr.ElementType) + suffix;
        }

        if (type is IPointerTypeSymbol ptr)
        {
            return FormatRoslynTypeForUniverseMatch(ptr.PointedAtType) + "*";
        }

        if (type is INamedTypeSymbol named)
        {
            return Il2CppSymbols.BuildClrMetadataTypeName(named.OriginalDefinition);
        }

        return type.MetadataName;
    }

    private static (ConcurrentDictionary<IMethodSymbol, ImmutableArray<IOperation>> Methods, ConcurrentDictionary<ISymbol, IOperation> Initializers)
        CollectClassOperations(CSharpCompilation compilation, INamedTypeSymbol type)
    {
        var methods = new ConcurrentDictionary<IMethodSymbol, ImmutableArray<IOperation>>(SymbolEqualityComparer.Default);
        var inits = new ConcurrentDictionary<ISymbol, IOperation>(SymbolEqualityComparer.Default);

        foreach (var member in type.GetMembers())
        {
            if (member is IMethodSymbol m &&
                PatchTargetResolver.TryGetOperationForMethodSymbol(compilation, m, out var blocks))
            {
                methods[m.OriginalDefinition] = blocks;
            }
            else if (member is IFieldSymbol or IPropertySymbol)
            {
                foreach (var syntaxRef in member.DeclaringSyntaxReferences)
                {
                    var syntax = syntaxRef.GetSyntax();
                    if (!compilation.SyntaxTrees.Contains(syntax.SyntaxTree))
                    {
                        continue;
                    }

                    var sm = compilation.GetSemanticModel(syntax.SyntaxTree);
                    if (sm.GetOperation(syntax) is ISymbolInitializerOperation { Value: { } valOp })
                    {
                        inits[member.OriginalDefinition] = valOp;
                        break;
                    }
                }
            }
        }

        return (methods, inits);
    }

    private static List<AttributeData> CollectHarmonyPatchAttrs(ISymbol symbol)
    {
        var list = new List<AttributeData>();
        foreach (var attr in symbol.GetAttributes())
        {
            if (Il2CppSymbols.IsExactType(attr.AttributeClass, "HarmonyLib", "HarmonyPatch"))
            {
                list.Add(attr);
            }
        }

        return list;
    }

    private static bool HasReversePatchAttr(ISymbol symbol)
    {
        foreach (var attr in symbol.GetAttributes())
        {
            if (Il2CppSymbols.IsExactType(attr.AttributeClass, "HarmonyLib", "HarmonyReversePatch") ||
                Il2CppSymbols.IsExactType(attr.AttributeClass, "SPTushonka.Reflection.Patching", "PatchReverseAttribute"))
            {
                return true;
            }
        }

        return false;
    }

    private static PatchSafetyAnalyzer.PatchHandlerKinds CollectTypeActiveHandlerKinds(
        INamedTypeSymbol namedType,
        bool isModulePatch,
        HashSet<IMethodSymbol>? excludedMethods = null)
    {
        var kinds = PatchSafetyAnalyzer.PatchHandlerKinds.None;
        foreach (var m in namedType.GetMembers().OfType<IMethodSymbol>())
        {
            if (m.IsImplicitlyDeclared || m.MethodKind != MethodKind.Ordinary)
            {
                continue;
            }

            if (excludedMethods is not null && excludedMethods.Contains(m))
            {
                continue;
            }

            kinds |= CollectMethodActiveHandlerKinds(m, isModulePatch);
        }

        return kinds;
    }

    private static PatchSafetyAnalyzer.PatchHandlerKinds CollectMethodActiveHandlerKinds(
        IMethodSymbol method,
        bool isModulePatch)
    {
        var kinds = PatchSafetyAnalyzer.PatchHandlerKinds.None;
        var hasExplicitHandlerAttr = false;

        foreach (var attr in method.GetAttributes())
        {
            var name = attr.AttributeClass?.Name;
            if (name is "PatchReverse" or "PatchReverseAttribute" or
                "HarmonyReversePatch" or "HarmonyReversePatchAttribute" or
                "PatchTranspiler" or "PatchTranspilerAttribute" or
                "PatchILManipulator" or "PatchILManipulatorAttribute" or
                "HarmonyTranspiler" or "HarmonyTranspilerAttribute" or
                "HarmonyILManipulator" or "HarmonyILManipulatorAttribute")
            {
                return PatchSafetyAnalyzer.PatchHandlerKinds.None;
            }

            if (name is "PatchPrefix" or "PatchPrefixAttribute" or "HarmonyPrefix" or "HarmonyPrefixAttribute")
            {
                hasExplicitHandlerAttr = true;
                kinds |= PatchSafetyAnalyzer.PatchHandlerKinds.Prefix;
            }
            else if (name is "PatchPostfix" or "PatchPostfixAttribute" or "HarmonyPostfix" or "HarmonyPostfixAttribute")
            {
                hasExplicitHandlerAttr = true;
                kinds |= PatchSafetyAnalyzer.PatchHandlerKinds.Postfix;
            }
            else if (name is "PatchFinalizer" or "PatchFinalizerAttribute" or "HarmonyFinalizer" or "HarmonyFinalizerAttribute")
            {
                hasExplicitHandlerAttr = true;
                kinds |= PatchSafetyAnalyzer.PatchHandlerKinds.Finalizer;
            }
        }

        if (!isModulePatch && !hasExplicitHandlerAttr)
        {
            kinds |= method.Name switch
            {
                "Prefix" => PatchSafetyAnalyzer.PatchHandlerKinds.Prefix,
                "Postfix" => PatchSafetyAnalyzer.PatchHandlerKinds.Postfix,
                "Finalizer" => PatchSafetyAnalyzer.PatchHandlerKinds.Finalizer,
                _ => PatchSafetyAnalyzer.PatchHandlerKinds.None,
            };
        }

        return kinds;
    }

    private static bool IsReverseOnlyPatchType(INamedTypeSymbol namedType)
    {
        var anyHandler = false;
        var allReverse = true;
        foreach (var m in namedType.GetMembers().OfType<IMethodSymbol>())
        {
            if (m.IsImplicitlyDeclared || m.MethodKind != MethodKind.Ordinary)
            {
                continue;
            }

            foreach (var attr in m.GetAttributes())
            {
                var name = attr.AttributeClass?.Name;
                if (name is "PatchPrefixAttribute" or "PatchPostfixAttribute" or "PatchFinalizerAttribute" or
                    "HarmonyPrefix" or "HarmonyPrefixAttribute" or "HarmonyPostfix" or "HarmonyPostfixAttribute" or
                    "HarmonyFinalizer" or "HarmonyFinalizerAttribute")
                {
                    anyHandler = true;
                    allReverse = false;
                }
                else if (name is "PatchReverseAttribute" or "HarmonyReversePatch" or "HarmonyReversePatchAttribute")
                {
                    anyHandler = true;
                }
            }
        }

        return anyHandler && allReverse;
    }

    private static bool ContainsErrorOrInvalidOperation(ImmutableArray<IOperation> ops)
    {
        if (ops.IsDefaultOrEmpty)
        {
            return false;
        }

        foreach (var root in ops)
        {
            foreach (var op in root.DescendantsAndSelf())
            {
                if (op is IInvalidOperation)
                {
                    return true;
                }

                if (op.Type is { TypeKind: TypeKind.Error })
                {
                    return true;
                }

                if (op is ITypeOfOperation { TypeOperand.TypeKind: TypeKind.Error })
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static (string FilePath, int? Line, int? Column, int? EndLine) ExtractLocation(Location loc, string fallbackPath)
    {
        if (loc is null || !loc.IsInSource)
        {
            return (fallbackPath, null, null, null);
        }

        var lineSpan = loc.GetLineSpan();
        var filePath = string.IsNullOrWhiteSpace(lineSpan.Path) ? fallbackPath : lineSpan.Path;
        var startLine = lineSpan.StartLinePosition.Line + 1;
        var startCol = lineSpan.StartLinePosition.Character + 1;
        var endLine = lineSpan.EndLinePosition.Line + 1;
        return (filePath, startLine, startCol, endLine > startLine ? endLine : null);
    }
}
