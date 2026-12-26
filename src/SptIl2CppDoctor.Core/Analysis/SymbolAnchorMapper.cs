using System.Reflection;
using System.Reflection.Metadata;
using System.Text.RegularExpressions;
using SptIl2CppDoctor.Core.Metadata;
using SptIl2CppDoctor.Core.Models;

namespace SptIl2CppDoctor.Core.Analysis;

public static partial class SymbolAnchorMapper
{
    [GeneratedRegex(@"^(?:method|smethod|vmethod)_\d+$", RegexOptions.CultureInvariant)]
    private static partial Regex Numbered41MethodRegex();

    [GeneratedRegex(@"\((\d+) parameter\(s\)\)", RegexOptions.CultureInvariant)]
    private static partial Regex MissingMemberParamCountRegex();

    internal sealed record CachedTypeSpine(
        List<IndexedMethod> Methods4,
        List<IndexedMethod> Methods5,
        Dictionary<IndexedMethod, int> Index4ByMethod,
        int Named4Count,
        List<AnchorPair> FullSpine,
        HashSet<int> Anchored4Indices,
        HashSet<int> Anchored5Indices);

    internal sealed class AnchorMemoCache
    {
        private readonly Dictionary<IndexedType, List<IndexedMethod>> _clean41 = new();
        private readonly Dictionary<(IndexedType Type5, InteropAssemblyIndex Asm5), List<IndexedMethod>> _clean50 = new();
        private readonly Dictionary<(IndexedType Type4, IndexedType Type5), CachedTypeSpine> _spines = new();

        internal AnchorMemoCache(InteropUniverse? universe5 = null)
        {
            Universe5 = universe5;
        }

        internal InteropUniverse? Universe5 { get; }

        internal int SpineBuildCount { get; private set; }

        internal List<IndexedMethod> GetClean41Methods(IndexedType type4)
        {
            if (!_clean41.TryGetValue(type4, out var clean))
            {
                clean = SymbolAnchorMapper.GetClean41Methods(type4);
                _clean41[type4] = clean;
            }

            return clean;
        }

        internal List<IndexedMethod> GetClean50Methods(IndexedType type5, InteropAssemblyIndex asm5)
        {
            var key = (type5, asm5);
            if (!_clean50.TryGetValue(key, out var clean))
            {
                clean = SymbolAnchorMapper.GetClean50Methods(type5, asm5);
                _clean50[key] = clean;
            }

            return clean;
        }

        internal CachedTypeSpine GetOrBuildTypeSpine(IndexedType type4, IndexedType type5, InteropAssemblyIndex asm5)
        {
            var key = (type4, type5);
            if (_spines.TryGetValue(key, out var cached))
            {
                return cached;
            }

            var methods4 = GetClean41Methods(type4);
            var methods5 = GetClean50Methods(type5, asm5);

            var index4ByMethod = new Dictionary<IndexedMethod, int>(methods4.Count);
            var named4Count = 0;
            for (var i = 0; i < methods4.Count; i++)
            {
                var m4 = methods4[i];
                index4ByMethod[m4] = i;
                if (!IsMappable41MethodName(m4.Name))
                {
                    named4Count++;
                }
            }

            var fullSpine = BuildMonotonicAnchorSpine(methods4, methods5, excludedQueryIndex4: -1);
            var anchored4Indices = new HashSet<int>(fullSpine.Count);
            var anchored5Indices = new HashSet<int>(fullSpine.Count);
            foreach (var pair in fullSpine)
            {
                anchored4Indices.Add(pair.Index4);
                anchored5Indices.Add(pair.Index5);
            }

            SpineBuildCount++;
            cached = new CachedTypeSpine(
                methods4,
                methods5,
                index4ByMethod,
                named4Count,
                fullSpine,
                anchored4Indices,
                anchored5Indices);
            _spines[key] = cached;
            return cached;
        }
    }

    public static bool IsNumbered41MethodName(string? name) =>
        !string.IsNullOrEmpty(name) && Numbered41MethodRegex().IsMatch(name);

    private sealed record NormalizedType(
        bool IsByRef,
        bool IsArray,
        bool IsCompilerClosure,
        string BaseFullName,
        IReadOnlyList<NormalizedType> GenericArgs)
    {
        public string ToKeyString()
        {
            var core = GenericArgs.Count > 0
                ? $"{BaseFullName}<{string.Join(",", GenericArgs.Select(static a => a.ToKeyString()))}>"
                : BaseFullName;
            if (IsArray)
            {
                core += "[]";
            }
            if (IsByRef)
            {
                core += "&";
            }
            return core;
        }
    }

    internal sealed record AnchorPair(int Index4, int Index5, string Name);

    private sealed record ScoredCandidate(
        IndexedMethod Method5,
        SymbolCandidateMatch MatchModel,
        string NormalizedSignatureKey,
        bool ExactReturnType,
        bool ExactParamCount,
        int NonClosureParamMismatches,
        bool StaticMatched);

    public static SymbolMappingReport Map(string symbolOrDll, string spt4Dir, string spt5Dir)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(symbolOrDll);
        ArgumentException.ThrowIfNullOrWhiteSpace(spt4Dir);
        ArgumentException.ThrowIfNullOrWhiteSpace(spt5Dir);

        using var universe4 = InteropUniverse.OpenSpt4(spt4Dir);
        using var universe5 = InteropUniverse.Open(spt5Dir, loadNativeMaps: false);

        return Map(symbolOrDll, universe4, universe5);
    }

    internal static SymbolMappingReport Map(
        string symbolOrDll,
        InteropUniverse universe4,
        InteropUniverse universe5,
        AnchorMemoCache? cache = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(symbolOrDll);
        ArgumentNullException.ThrowIfNull(universe4);
        ArgumentNullException.ThrowIfNull(universe5);

        cache ??= new AnchorMemoCache(universe5);
        var entries = new List<SymbolMappingEntry>();

        if (TryResolveDllInputs(symbolOrDll, out var dllPaths))
        {
            MapFromCompiledAssemblies(dllPaths, universe4, universe5, cache, entries);
            return new SymbolMappingReport(symbolOrDll, entries);
        }

        MapFromSymbolQuery(symbolOrDll.Trim(), universe4, universe5, cache, entries);
        return new SymbolMappingReport(symbolOrDll, entries);
    }

    internal static void EnrichDiagnostics(
        List<DoctorDiagnostic> diagnostics,
        InteropUniverse universe5,
        string? spt4Dir)
    {
        ArgumentNullException.ThrowIfNull(diagnostics);
        ArgumentNullException.ThrowIfNull(universe5);

        if (diagnostics.Count == 0 ||
            string.IsNullOrWhiteSpace(spt4Dir) ||
            !universe5.Capabilities.InteropAssembliesLoaded)
        {
            return;
        }

        InteropUniverse? universe4 = null;
        AnchorMemoCache? cache = null;
        Dictionary<(string? AssemblyHint, string TypeFullName, string MemberName, int? ParamCountHint), string?>? suffixCache = null;

        try
        {
            for (var i = 0; i < diagnostics.Count; i++)
            {
                var diag = diagnostics[i];
                if (!IsEligibleForInlineSymbolMapping(diag))
                {
                    continue;
                }

                var targetType = diag.TargetType!;
                var targetMember = diag.TargetMember!;
                var paramCountHint = TryExtractParamCountHint(diag);
                var lookupKey = (diag.TargetAssembly, targetType, targetMember, paramCountHint);

                suffixCache ??= new();
                if (!suffixCache.TryGetValue(lookupKey, out var suffix))
                {
                    suffix = ResolveInlineEnrichmentSuffix(
                        diag.TargetAssembly,
                        targetType,
                        targetMember,
                        paramCountHint,
                        universe5,
                        spt4Dir,
                        ref universe4,
                        ref cache);
                    suffixCache[lookupKey] = suffix;
                }

                if (!string.IsNullOrWhiteSpace(suffix))
                {
                    var updatedFix = string.IsNullOrWhiteSpace(diag.RecommendedFix)
                        ? suffix
                        : $"{diag.RecommendedFix.TrimEnd()} {suffix}";
                    diagnostics[i] = diag with { RecommendedFix = updatedFix };
                }
            }
        }
        finally
        {
            universe4?.Dispose();
        }
    }

    private static bool IsEligibleForInlineSymbolMapping(DoctorDiagnostic diag)
    {
        if (diag.RuleId is not (RuleIds.MissingTarget or RuleIds.MissingMember))
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(diag.TargetType) || !IsNumbered41MethodName(diag.TargetMember))
        {
            return false;
        }

        if (diag.RuleId == RuleIds.MissingMember &&
            diag.Message.StartsWith("Field or property ", StringComparison.Ordinal))
        {
            return false;
        }

        if (HasInlineEnrichmentSuffix(diag.RecommendedFix))
        {
            return false;
        }

        return true;
    }

    private static bool HasInlineEnrichmentSuffix(string? recommendedFix) =>
        !string.IsNullOrWhiteSpace(recommendedFix) &&
        (recommendedFix.Contains("Likely SPT 5.0 match (", StringComparison.Ordinal) ||
         recommendedFix.Contains("Candidate SPT 5.0 match", StringComparison.Ordinal) ||
         recommendedFix.Contains("Ambiguous SPT 5.0 candidates (", StringComparison.Ordinal));

    private static int? TryExtractParamCountHint(DoctorDiagnostic diag)
    {
        if (diag.RuleId != RuleIds.MissingMember)
        {
            return null;
        }

        var match = MissingMemberParamCountRegex().Match(diag.Message);
        if (match.Success && int.TryParse(match.Groups[1].ValueSpan, out var count) && count >= 0)
        {
            return count;
        }

        return null;
    }

    private static string? ResolveInlineEnrichmentSuffix(
        string? assemblyHint,
        string typeFullName,
        string memberName,
        int? paramCountHint,
        InteropUniverse universe5,
        string spt4Dir,
        ref InteropUniverse? universe4,
        ref AnchorMemoCache? cache)
    {
        var type5Direct = universe5.ResolveType(assemblyHint, typeFullName, out var asm5Direct);
        if (type5Direct is null || asm5Direct is null)
        {
            return null;
        }

        universe4 ??= InteropUniverse.OpenSpt4(spt4Dir);
        cache ??= new AnchorMemoCache(universe5);

        var type4Start = universe4.ResolveType(assemblyHint, typeFullName, out _);
        if (type4Start is null)
        {
            return null;
        }

        var (declType4, matching4) = ResolveDeclaring41Methods(type4Start, memberName, universe4);
        if (declType4 is null || matching4.Count == 0)
        {
            return null;
        }

        IndexedType? declType5 = type5Direct;
        InteropAssemblyIndex? declAsm5 = asm5Direct;
        if (!ReferenceEquals(declType4, type4Start))
        {
            declType5 = universe5.ResolveType(assemblyHint: null, declType4.FullName, out declAsm5);
            if (declType5 is null || declAsm5 is null)
            {
                return null;
            }
        }

        IReadOnlyList<IndexedMethod> selected4 = matching4;
        if (matching4.Count > 1 && paramCountHint is { } expectedCount)
        {
            var filtered = matching4.Where(m => m.Parameters.Count == expectedCount).ToList();
            if (filtered.Count > 0)
            {
                selected4 = filtered;
            }
        }

        var entries = new List<SymbolMappingEntry>(selected4.Count);
        foreach (var m4 in selected4)
        {
            entries.Add(MapSingle41Method($"{declType4.FullName}.{memberName}", declType4, m4, declType5, declAsm5, cache));
        }

        return FormatInlineEnrichmentSuffix(entries);
    }

    private static (IndexedType? DeclaringType4, IReadOnlyList<IndexedMethod> Methods) ResolveDeclaring41Methods(
        IndexedType startType4,
        string memberName,
        InteropUniverse universe4)
    {
        var direct = startType4.FindMethods(memberName);
        if (direct.Count > 0)
        {
            return (startType4, direct);
        }

        var visited = new HashSet<string>(StringComparer.Ordinal)
        {
            $"{startType4.Assembly.ShortAssemblyName}:{startType4.FullName}",
        };
        var cur = startType4;
        for (var depth = 0; depth < 16 && cur.BaseType is not null; depth++)
        {
            var next = universe4.ResolveType(cur.BaseType.AssemblyName, cur.BaseType.FullName, out _);
            if (next is null || !visited.Add($"{next.Assembly.ShortAssemblyName}:{next.FullName}"))
            {
                break;
            }

            var methods = next.FindMethods(memberName);
            if (methods.Count > 0)
            {
                return (next, methods);
            }

            cur = next;
        }

        return (null, []);
    }

    private static string? FormatInlineEnrichmentSuffix(IReadOnlyList<SymbolMappingEntry> entries)
    {
        var actionable = entries
            .Where(static e => e.Confidence != SymbolConfidenceBand.Unmatched)
            .ToList();
        if (actionable.Count == 0)
        {
            return null;
        }

        if (actionable.Count == 1)
        {
            return FormatSingleInlineEnrichment(actionable[0]);
        }

        var allAgreeHigh = actionable.All(static e => e.Confidence == SymbolConfidenceBand.High && e.BestMatch is not null) &&
            actionable.Select(static e => (e.BestMatch!.TargetType, e.BestMatch!.TargetMethod)).Distinct().Count() == 1;
        if (allAgreeHigh)
        {
            var bestEntry = actionable.OrderByDescending(static e => e.BestMatch!.Score).First();
            return FormatSingleInlineEnrichment(bestEntry);
        }

        var mergedCandidates = actionable
            .SelectMany(static e => e.Candidates)
            .GroupBy(static c => (c.TargetType, c.TargetMethod, c.Signature))
            .Select(static g => g.OrderByDescending(static c => c.Score).First())
            .OrderByDescending(static c => c.Score)
            .Take(3)
            .ToArray();

        if (mergedCandidates.Length == 0)
        {
            return null;
        }

        var mergedList = string.Join(", ", mergedCandidates.Select(static c => $"'{c.TargetType}.{c.TargetMethod}' ({c.Score:F1})"));
        return $"Ambiguous SPT 5.0 candidates (Ambiguous): {mergedList}; inspect call sites before binding.";
    }

    private static string? FormatSingleInlineEnrichment(SymbolMappingEntry entry)
    {
        if (entry.Confidence == SymbolConfidenceBand.High && entry.BestMatch is { } highBest)
        {
            var inlineWarning = highBest.IsInlined
                ? " Warning: target carries [InlinedInto] in SPT 5.0; patch its caller instead."
                : string.Empty;
            return $"Likely SPT 5.0 match (High): '{highBest.TargetType}.{highBest.TargetMethod}' ({highBest.Signature}; score {highBest.Score:F1}).{inlineWarning}";
        }

        if (entry.Confidence == SymbolConfidenceBand.Medium && entry.BestMatch is { } medBest)
        {
            var inlineWarning = medBest.IsInlined
                ? " Warning: target carries [InlinedInto] in SPT 5.0; patch its caller instead."
                : string.Empty;
            if (entry.Candidates.Count > 1)
            {
                var others = string.Join(", ", entry.Candidates.Skip(1).Take(2).Select(static c => $"'{c.TargetMethod}' ({c.Score:F1})"));
                return $"Candidate SPT 5.0 matches (Medium): '{medBest.TargetType}.{medBest.TargetMethod}' ({medBest.Signature}; score {medBest.Score:F1}), or {others}; verify signature.{inlineWarning}";
            }

            return $"Candidate SPT 5.0 match (Medium): '{medBest.TargetType}.{medBest.TargetMethod}' ({medBest.Signature}; score {medBest.Score:F1}; verify signature).{inlineWarning}";
        }

        if (entry.Confidence == SymbolConfidenceBand.Ambiguous && entry.Candidates.Count > 0)
        {
            var cands = string.Join(", ", entry.Candidates.Take(3).Select(static c => $"'{c.TargetType}.{c.TargetMethod}' ({c.Score:F1})"));
            return $"Ambiguous SPT 5.0 candidates (Ambiguous): {cands}; inspect call sites before binding.";
        }

        return null;
    }

    private static bool TryResolveDllInputs(string symbolOrDll, out IReadOnlyList<string> dllPaths)
    {
        if (File.Exists(symbolOrDll) && symbolOrDll.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
        {
            dllPaths = [Path.GetFullPath(symbolOrDll)];
            return true;
        }

        if (Directory.Exists(symbolOrDll))
        {
            var allFound = Directory.EnumerateFiles(symbolOrDll, "*.dll", SearchOption.TopDirectoryOnly)
                .Select(Path.GetFullPath)
                .OrderBy(static p => p, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            if (allFound.Length == 0)
            {
                throw new IOException($"Directory '{symbolOrDll}' contains zero .dll files.");
            }

            var managedFound = allFound
                .Where(UnifiedEngineScanner.HasEcma335Metadata)
                .ToArray();
            if (managedFound.Length == 0)
            {
                throw new IOException(
                    $"Directory '{symbolOrDll}' contains {allFound.Length} native/non-ECMA-335 or corrupt .dll file(s) and zero managed .NET assemblies.");
            }

            dllPaths = managedFound;
            return true;
        }

        if (symbolOrDll.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
        {
            throw new FileNotFoundException($"Target assembly does not exist: '{symbolOrDll}'.", symbolOrDll);
        }

        dllPaths = [];
        return false;
    }

    private static void MapFromCompiledAssemblies(
        IReadOnlyList<string> dllPaths,
        InteropUniverse universe4,
        InteropUniverse universe5,
        AnchorMemoCache cache,
        List<SymbolMappingEntry> entries)
    {
        var requested = new List<(string? AssemblyHint, string TypeFullName, string MethodName)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var dllPath in dllPaths)
        {
            using var modAsm = InteropAssemblyIndex.Load(dllPath);
            var mr = modAsm.MetadataReader;

            // 1. Direct IL MemberReferences to 4.1 numbered or CG_* methods
            foreach (var mrHandle in mr.MemberReferences)
            {
                var memRef = mr.GetMemberReference(mrHandle);
                if (memRef.GetKind() != MemberReferenceKind.Method)
                {
                    continue;
                }

                var methodName = mr.GetString(memRef.Name);
                if (!IsMappable41MethodName(methodName))
                {
                    continue;
                }

                var (asmHint, typeFullName) = ResolveParentTypeIdentity(mr, modAsm, memRef.Parent);
                if (!string.IsNullOrWhiteSpace(typeFullName) && seen.Add($"{typeFullName}::{methodName}"))
                {
                    requested.Add((asmHint, typeFullName, methodName));
                }
            }

            // 2. Discovered ModulePatch / [HarmonyPatch] targets + reflection helper methods
            foreach (var pq in PatchSafetyAnalyzer.DiscoverStaticPatchQueries(modAsm))
            {
                if (IsMappable41MethodName(pq.MemberName))
                {
                    var typeFullName = pq.TargetType.ElementType?.FullName ?? pq.TargetType.FullName;
                    if (seen.Add($"{typeFullName}::{pq.MemberName}"))
                    {
                        requested.Add((pq.TargetType.AssemblyName, typeFullName, pq.MemberName));
                    }
                }
            }

            foreach (var tdHandle in mr.TypeDefinitions)
            {
                var td = mr.GetTypeDefinition(tdHandle);
                foreach (var mdHandle in td.GetMethods())
                {
                    var md = mr.GetMethodDefinition(mdHandle);
                    if (md.RelativeVirtualAddress <= 0)
                    {
                        continue;
                    }

                    var sig = md.DecodeSignature(modAsm.SignatureProvider, default);
                    if (sig.ReturnType.FullName is not ("System.Reflection.MethodBase" or "System.Reflection.MethodInfo"))
                    {
                        continue;
                    }

                    var extracted = IlTargetResolver.ExtractFromMethodBody(modAsm, mdHandle);
                    if (extracted.Outcome == TargetExtractionOutcome.StaticQuery &&
                        extracted.Query is { } q &&
                        IsMappable41MethodName(q.MemberName))
                    {
                        var typeFullName = q.TargetType.ElementType?.FullName ?? q.TargetType.FullName;
                        if (seen.Add($"{typeFullName}::{q.MemberName}"))
                        {
                            requested.Add((q.TargetType.AssemblyName, typeFullName, q.MemberName));
                        }
                    }
                }
            }
        }

        foreach (var (asmHint, typeFullName, methodName) in requested)
        {
            MapSpecificMember(
                $"{typeFullName}.{methodName}",
                asmHint,
                typeFullName,
                methodName,
                universe4,
                universe5,
                cache,
                entries);
        }
    }

    private static (string? AssemblyHint, string? TypeFullName) ResolveParentTypeIdentity(
        MetadataReader mr,
        InteropAssemblyIndex modAsm,
        EntityHandle parent)
    {
        if (parent.Kind == HandleKind.TypeReference)
        {
            var (asm, full) = MetadataNameHelper.GetTypeReferenceIdentity(mr, modAsm.ShortAssemblyName, (TypeReferenceHandle)parent);
            return (asm, full);
        }

        if (parent.Kind == HandleKind.TypeSpecification)
        {
            var specSig = mr.GetTypeSpecification((TypeSpecificationHandle)parent)
                .DecodeSignature(modAsm.SignatureProvider, default);
            if (specSig.Kind == TypeSigKind.GenericInstantiation && specSig.ElementType is { } elem)
            {
                return (elem.AssemblyName, elem.FullName);
            }
        }

        return (null, null);
    }

    private static void MapFromSymbolQuery(
        string rawQuery,
        InteropUniverse universe4,
        InteropUniverse universe5,
        AnchorMemoCache cache,
        List<SymbolMappingEntry> entries)
    {
        var normalized = rawQuery.Replace("::", ".", StringComparison.Ordinal);

        // 1. Check if the query itself names an entire type (e.g. "EFT.LocalGame" or "EFT.AFKMonitor")
        var wholeType4 = universe4.ResolveType(assemblyHint: null, normalized, out _);
        var wholeType5 = universe5.ResolveType(assemblyHint: null, normalized, out var wholeAsm5);
        if (wholeType4 is not null || wholeType5 is not null)
        {
            MapWholeType(rawQuery, wholeType4, wholeType5, wholeAsm5, cache, entries);
            return;
        }

        // 2. Split TypeFullName.MemberName
        var lastDot = normalized.LastIndexOf('.');
        if (lastDot <= 0 || lastDot >= normalized.Length - 1)
        {
            entries.Add(new SymbolMappingEntry(
                QuerySymbol: rawQuery,
                SourceType: rawQuery,
                SourceMethod: null,
                SourceSignature: null,
                LeftNeighborAnchor: null,
                RightNeighborAnchor: null,
                SharedAnchorCount: 0,
                Confidence: SymbolConfidenceBand.Unmatched,
                BestMatch: null,
                Candidates: [],
                Notes: $"Symbol '{rawQuery}' was not found as a type in --spt4-dir/--spt-dir and does not follow 'Namespace.Type.Method' format."));
            return;
        }

        var typeName = normalized[..lastDot];
        var memberName = normalized[(lastDot + 1)..];
        MapSpecificMember(rawQuery, assemblyHint: null, typeName, memberName, universe4, universe5, cache, entries);
    }

    private static void MapWholeType(
        string rawQuery,
        IndexedType? type4,
        IndexedType? type5,
        InteropAssemblyIndex? asm5,
        AnchorMemoCache cache,
        List<SymbolMappingEntry> entries)
    {
        if (type4 is null)
        {
            if (type5 is not null && asm5 is not null)
            {
                EmitStandalone50PdmHints(rawQuery, type5, asm5, cache, entries);
            }
            return;
        }

        var mappable4 = type4.AllMethods
            .Where(static m => !m.IsConstructor && IsMappable41MethodName(m.Name))
            .ToList();

        foreach (var m4 in mappable4)
        {
            entries.Add(MapSingle41Method($"{type4.FullName}.{m4.Name}", type4, m4, type5, asm5, cache));
        }

        if (mappable4.Count == 0 && type5 is not null && asm5 is not null && type5.HasPdmMethods)
        {
            EmitStandalone50PdmHints(rawQuery, type5, asm5, cache, entries);
        }
    }

    private static void MapSpecificMember(
        string queryLabel,
        string? assemblyHint,
        string typeFullName,
        string memberName,
        InteropUniverse universe4,
        InteropUniverse universe5,
        AnchorMemoCache cache,
        List<SymbolMappingEntry> entries)
    {
        var type4 = universe4.ResolveType(assemblyHint, typeFullName, out _);
        var type5 = universe5.ResolveType(assemblyHint: null, typeFullName, out var asm5);

        if (type4 is null)
        {
            if (type5 is not null && asm5 is not null && IsPdm50MethodName(memberName))
            {
                EmitStandalone50PdmHints(queryLabel, type5, asm5, cache, entries, filterMethodName: memberName);
                return;
            }

            entries.Add(new SymbolMappingEntry(
                QuerySymbol: queryLabel,
                SourceType: typeFullName,
                SourceMethod: memberName,
                SourceSignature: null,
                LeftNeighborAnchor: null,
                RightNeighborAnchor: null,
                SharedAnchorCount: 0,
                Confidence: SymbolConfidenceBand.Unmatched,
                BestMatch: null,
                Candidates: [],
                Notes: $"Source type '{typeFullName}' was not found in SPT 4.1 assemblies (--spt4-dir)."));
            return;
        }

        var matching4 = type4.FindMethods(memberName);
        if (matching4.Count == 0)
        {
            // Support querying a 5.0 *_PDM_N method directly against a shared 4.1/5.0 type
            if (type5 is not null && asm5 is not null && IsPdm50MethodName(memberName) && type5.FindMethods(memberName).Count > 0)
            {
                EmitStandalone50PdmHints(queryLabel, type5, asm5, cache, entries, filterMethodName: memberName);
                return;
            }

            entries.Add(new SymbolMappingEntry(
                QuerySymbol: queryLabel,
                SourceType: type4.FullName,
                SourceMethod: memberName,
                SourceSignature: null,
                LeftNeighborAnchor: null,
                RightNeighborAnchor: null,
                SharedAnchorCount: 0,
                Confidence: SymbolConfidenceBand.Unmatched,
                BestMatch: null,
                Candidates: [],
                Notes: $"Method '{memberName}' was not found on SPT 4.1 type '{type4.FullName}'."));
            return;
        }

        foreach (var m4 in matching4)
        {
            entries.Add(MapSingle41Method(queryLabel, type4, m4, type5, asm5, cache));
        }
    }

    private static SymbolMappingEntry MapSingle41Method(
        string queryLabel,
        IndexedType type4,
        IndexedMethod target4,
        IndexedType? type5,
        InteropAssemblyIndex? asm5,
        AnchorMemoCache cache)
    {
        var sourceSig = FormatMethodSignature(target4);

        if (type5 is null || asm5 is null)
        {
            return new SymbolMappingEntry(
                QuerySymbol: queryLabel,
                SourceType: type4.FullName,
                SourceMethod: target4.Name,
                SourceSignature: sourceSig,
                LeftNeighborAnchor: null,
                RightNeighborAnchor: null,
                SharedAnchorCount: 0,
                Confidence: SymbolConfidenceBand.Unmatched,
                BestMatch: null,
                Candidates: [],
                Notes: $"Type '{type4.FullName}' does not exist by exact name in target SPT assemblies (--spt-dir).");
        }

        var cachedSpine = cache.GetOrBuildTypeSpine(type4, type5, asm5);
        var methods4 = cachedSpine.Methods4;
        var methods5 = cachedSpine.Methods5;

        if (!cachedSpine.Index4ByMethod.TryGetValue(target4, out var q4Index))
        {
            return new SymbolMappingEntry(
                QuerySymbol: queryLabel,
                SourceType: type4.FullName,
                SourceMethod: target4.Name,
                SourceSignature: sourceSig,
                LeftNeighborAnchor: null,
                RightNeighborAnchor: null,
                SharedAnchorCount: 0,
                Confidence: SymbolConfidenceBand.Unmatched,
                BestMatch: null,
                Candidates: [],
                Notes: "Constructors cannot be mapped via numbered MethodDef neighbor anchoring.");
        }

        // If queried method is an unobfuscated exact name that still exists on 5.0, report it directly as High
        if (!IsMappable41MethodName(target4.Name))
        {
            var directSameName = methods5
                .Where(m5 => string.Equals(m5.Name, target4.Name, StringComparison.Ordinal) && m5.IsStatic == target4.IsStatic)
                .OrderByDescending(m5 => ComputeRawSignatureSimilarity(target4, m5))
                .FirstOrDefault();
            if (directSameName is not null)
            {
                var exactMatch = BuildCandidateMatch(asm5, directSameName, 100.0, cache.Universe5);
                return new SymbolMappingEntry(
                    QuerySymbol: queryLabel,
                    SourceType: type4.FullName,
                    SourceMethod: target4.Name,
                    SourceSignature: sourceSig,
                    LeftNeighborAnchor: target4.Name,
                    RightNeighborAnchor: target4.Name,
                    SharedAnchorCount: 1,
                    Confidence: SymbolConfidenceBand.High,
                    BestMatch: exactMatch,
                    Candidates: [exactMatch],
                    Notes: $"Method '{target4.Name}' keeps its unobfuscated name directly on SPT 5.0 '{type5.FullName}'.");
            }
        }

        List<AnchorPair> spine;
        HashSet<int> anchored4Indices;
        HashSet<int> anchored5Indices;
        if (!cachedSpine.Anchored4Indices.Contains(q4Index))
        {
            spine = cachedSpine.FullSpine;
            anchored4Indices = cachedSpine.Anchored4Indices;
            anchored5Indices = cachedSpine.Anchored5Indices;
        }
        else
        {
            spine = BuildMonotonicAnchorSpine(methods4, methods5, q4Index);
            anchored4Indices = new HashSet<int>(spine.Count);
            anchored5Indices = new HashSet<int>(spine.Count);
            foreach (var pair in spine)
            {
                anchored4Indices.Add(pair.Index4);
                anchored5Indices.Add(pair.Index5);
            }
        }

        if (cachedSpine.Named4Count >= 2 && spine.Count == 0)
        {
            return new SymbolMappingEntry(
                QuerySymbol: queryLabel,
                SourceType: type4.FullName,
                SourceMethod: target4.Name,
                SourceSignature: sourceSig,
                LeftNeighborAnchor: null,
                RightNeighborAnchor: null,
                SharedAnchorCount: 0,
                Confidence: SymbolConfidenceBand.Unmatched,
                BestMatch: null,
                Candidates: [],
                Notes: $"Type '{type4.FullName}' shares 0 method anchors with SPT 5.0 '{type5.FullName}' (type was replaced or misnamed in 4.1 deobfuscation).");
        }

        FindEnclosingAnchors(spine, q4Index, out var leftAnchor, out var rightAnchor);

        var left4 = leftAnchor?.Index4 ?? -1;
        var right4 = rightAnchor?.Index4 ?? methods4.Count;
        var left5 = leftAnchor?.Index5 ?? -1;
        var right5 = rightAnchor?.Index5 ?? methods5.Count;

        var isLocalQuery = IsLocalFunction41Name(target4.Name);
        var isVmethodQuery = target4.Name.StartsWith("vmethod_", StringComparison.Ordinal);

        if (left5 + 1 > right5 - 1)
        {
            return new SymbolMappingEntry(
                QuerySymbol: queryLabel,
                SourceType: type4.FullName,
                SourceMethod: target4.Name,
                SourceSignature: sourceSig,
                LeftNeighborAnchor: leftAnchor?.Name,
                RightNeighborAnchor: rightAnchor?.Name,
                SharedAnchorCount: spine.Count,
                Confidence: SymbolConfidenceBand.Unmatched,
                BestMatch: null,
                Candidates: [],
                Notes: $"Bounded SPT 5.0 neighbor interval [{leftAnchor?.Name ?? "^"} .. {rightAnchor?.Name ?? "$"}] is empty; '{target4.Name}' appears removed or refactored out in SPT 5.0.");
        }

        // Collect compatible unanchored 4.1 siblings and 5.0 candidates inside the bounded anchor interval
        var compatible4InWindow = new List<IndexedMethod>();
        for (var i = left4 + 1; i < right4; i++)
        {
            if (!anchored4Indices.Contains(i) && IsSameCategoryAndStatic(target4, methods4[i], isLocalQuery, isVmethodQuery))
            {
                compatible4InWindow.Add(methods4[i]);
            }
        }

        var candidate5Pool = CollectWindowCandidates(methods5, left5 + 1, right5 - 1, anchored5Indices, target4, isLocalQuery, isVmethodQuery, allowStaticFlipForLocal: false);
        if (candidate5Pool.Count == 0 && isLocalQuery)
        {
            candidate5Pool = CollectWindowCandidates(methods5, left5 + 1, right5 - 1, anchored5Indices, target4, isLocalQuery, isVmethodQuery, allowStaticFlipForLocal: true);
        }

        if (candidate5Pool.Count == 0)
        {
            return new SymbolMappingEntry(
                QuerySymbol: queryLabel,
                SourceType: type4.FullName,
                SourceMethod: target4.Name,
                SourceSignature: sourceSig,
                LeftNeighborAnchor: leftAnchor?.Name,
                RightNeighborAnchor: rightAnchor?.Name,
                SharedAnchorCount: spine.Count,
                Confidence: SymbolConfidenceBand.Unmatched,
                BestMatch: null,
                Candidates: [],
                Notes: $"Zero compatible SPT 5.0 candidates found inside neighbor window [{leftAnchor?.Name ?? "^"} .. {rightAnchor?.Name ?? "$"}].");
        }

        var rank4 = Math.Max(0, compatible4InWindow.IndexOf(target4));
        var count4 = Math.Max(1, compatible4InWindow.Count);
        var count5 = candidate5Pool.Count;
        var enclosedBothSides = leftAnchor is not null && rightAnchor is not null;
        var enclosedOneSide = leftAnchor is not null || rightAnchor is not null;

        var scored = new List<ScoredCandidate>(count5);
        for (var r5 = 0; r5 < count5; r5++)
        {
            var c5 = candidate5Pool[r5];
            scored.Add(ScoreCandidate(
                asm5,
                target4,
                c5,
                rank4,
                count4,
                r5,
                count5,
                enclosedBothSides,
                enclosedOneSide,
                cache.Universe5));
        }

        scored.Sort(static (a, b) =>
        {
            var cmp = b.MatchModel.Score.CompareTo(a.MatchModel.Score);
            return cmp != 0 ? cmp : a.Method5.MetadataToken.CompareTo(b.Method5.MetadataToken);
        });

        return ClassifyConfidenceAndBuildEntry(
            queryLabel,
            type4,
            target4,
            sourceSig,
            leftAnchor?.Name,
            rightAnchor?.Name,
            spine.Count,
            isLocalQuery,
            scored);
    }

    private static void FindEnclosingAnchors(
        List<AnchorPair> spine,
        int q4Index,
        out AnchorPair? leftAnchor,
        out AnchorPair? rightAnchor)
    {
        leftAnchor = null;
        rightAnchor = null;
        if (spine.Count == 0)
        {
            return;
        }

        var lo = 0;
        var hi = spine.Count;
        while (lo < hi)
        {
            var mid = lo + ((hi - lo) / 2);
            if (spine[mid].Index4 < q4Index)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }

        if (lo > 0)
        {
            leftAnchor = spine[lo - 1];
        }

        var rightIdx = lo;
        while (rightIdx < spine.Count && spine[rightIdx].Index4 <= q4Index)
        {
            rightIdx++;
        }

        if (rightIdx < spine.Count)
        {
            rightAnchor = spine[rightIdx];
        }
    }

    private static List<IndexedMethod> CollectWindowCandidates(
        List<IndexedMethod> methods5,
        int start5,
        int end5,
        HashSet<int> anchored5Indices,
        IndexedMethod target4,
        bool isLocalQuery,
        bool isVmethodQuery,
        bool allowStaticFlipForLocal)
    {
        var pool = new List<IndexedMethod>();
        for (var j = start5; j <= end5; j++)
        {
            if (anchored5Indices.Contains(j))
            {
                continue;
            }

            var c5 = methods5[j];
            if (!allowStaticFlipForLocal && c5.IsStatic != target4.IsStatic)
            {
                continue;
            }

            if (isVmethodQuery && !c5.IsVirtual)
            {
                continue;
            }

            var isPdmOrSynthetic50 = IsPdmOrUnmangledLocal50(c5);
            if (isLocalQuery)
            {
                if (!isPdmOrSynthetic50)
                {
                    continue;
                }
            }
            else
            {
                if (isPdmOrSynthetic50)
                {
                    continue;
                }
            }

            pool.Add(c5);
        }

        return pool;
    }

    private static ScoredCandidate ScoreCandidate(
        InteropAssemblyIndex asm5,
        IndexedMethod m4,
        IndexedMethod c5,
        int rank4,
        int count4,
        int rank5,
        int count5,
        bool enclosedBothSides,
        bool enclosedOneSide,
        InteropUniverse? universe5 = null)
    {
        var score = 0.0;

        // 1. Neighbor anchor enclosure (0..35) + intra-window symmetric relative order (0..10)
        score += enclosedBothSides ? 35.0 : enclosedOneSide ? 25.0 : 10.0;

        var pos4 = (rank4 + 0.5) / count4;
        var pos5 = (rank5 + 0.5) / count5;
        var orderDist = Math.Abs(pos4 - pos5);
        score += 10.0 * (1.0 - Math.Min(1.0, orderDist));

        // 2. Modifiers & generic arity (0..15, penalties on mismatch)
        var staticMatched = m4.IsStatic == c5.IsStatic;
        if (!staticMatched)
        {
            score -= 12.0;
        }

        if (m4.IsVirtual == c5.IsVirtual)
        {
            score += 8.0;
        }

        if (m4.GenericArity == c5.GenericArity)
        {
            score += 4.0;
        }
        else
        {
            score -= 20.0;
        }

        var isSpecial4 = (m4.Attributes & MethodAttributes.SpecialName) != 0;
        var isSpecial5 = (c5.Attributes & MethodAttributes.SpecialName) != 0;
        if (isSpecial4 == isSpecial5)
        {
            score += 3.0;
        }

        // 3. Return type similarity (0..20, penalty on void/non-void flip)
        var ret4 = NormalizeCrossVersionType(m4.ReturnType);
        var ret5 = NormalizeCrossVersionType(c5.ReturnType);
        var retSim = CompareNormalizedTypes(ret4, ret5);
        var exactReturn = retSim >= 0.99;
        var void4 = ret4.BaseFullName == "System.Void" && !ret4.IsArray && !ret4.IsByRef;
        var void5 = ret5.BaseFullName == "System.Void" && !ret5.IsArray && !ret5.IsByRef;
        if (void4 != void5)
        {
            score -= 15.0;
        }
        else
        {
            score += 20.0 * retSim;
        }

        // 4. Parameter count & parameter types (0..20)
        var p4 = m4.Parameters.Select(static p => NormalizeCrossVersionType(p.Type)).ToArray();
        var p5 = c5.Parameters.Select(static p => NormalizeCrossVersionType(p.Type)).ToArray();
        var diffCount = Math.Abs(p4.Length - p5.Length);
        var exactParamCount = diffCount == 0;

        score += diffCount switch
        {
            0 => 8.0,
            1 => 4.0,
            2 => 1.0,
            _ => -4.0 * Math.Min(4, diffCount),
        };

        var nonClosureMismatches = 0;
        if (p4.Length == 0 && p5.Length == 0)
        {
            score += 12.0;
        }
        else
        {
            var (alignedSimSum, mismatches) = AlignAndScoreParameters(p4, p5);
            nonClosureMismatches = mismatches;
            score += 12.0 * (alignedSimSum / Math.Max(p4.Length, p5.Length));
        }

        var boundedScore = Math.Clamp(score, 0.0, 100.0);
        var matchModel = BuildCandidateMatch(asm5, c5, boundedScore, universe5);
        var normSigKey = BuildNormalizedSignatureKey(c5.IsStatic, c5.IsVirtual, ret5, p5);

        return new ScoredCandidate(
            c5,
            matchModel,
            normSigKey,
            exactReturn,
            exactParamCount,
            nonClosureMismatches,
            staticMatched);
    }

    private static SymbolMappingEntry ClassifyConfidenceAndBuildEntry(
        string queryLabel,
        IndexedType type4,
        IndexedMethod target4,
        string sourceSig,
        string? leftAnchorName,
        string? rightAnchorName,
        int sharedAnchorCount,
        bool isLocalQuery,
        List<ScoredCandidate> scored)
    {
        var top = scored[0];
        var topScore = top.MatchModel.Score;
        var runnerUpScore = scored.Count > 1 ? scored[1].MatchModel.Score : -100.0;
        var margin = topScore - runnerUpScore;

        if (isLocalQuery || IsPdmOrUnmangledLocal50(top.Method5))
        {
            // Explicit *_PDM_N confidence bands: never silently guess among identical-signature PDM siblings!
            var sameSigPdmSiblings = scored.Count(s => s.NormalizedSignatureKey == top.NormalizedSignatureKey);
            if (topScore < 55.0)
            {
                return new SymbolMappingEntry(
                    queryLabel,
                    type4.FullName,
                    target4.Name,
                    sourceSig,
                    leftAnchorName,
                    rightAnchorName,
                    sharedAnchorCount,
                    SymbolConfidenceBand.Unmatched,
                    BestMatch: null,
                    Candidates: scored.Take(3).Select(static s => s.MatchModel).ToArray(),
                    Notes: $"Top *_PDM_N candidate scored {topScore:F1} (< 55.0 threshold); signature diverges too far for deterministic matching.");
            }

            if (sameSigPdmSiblings >= 2 || margin < 10.0)
            {
                var tiedCandidates = scored
                    .Where(s => s.NormalizedSignatureKey == top.NormalizedSignatureKey || (topScore - s.MatchModel.Score) < 10.0)
                    .Take(5)
                    .Select(static s => s.MatchModel)
                    .ToArray();

                return new SymbolMappingEntry(
                    queryLabel,
                    type4.FullName,
                    target4.Name,
                    sourceSig,
                    leftAnchorName,
                    rightAnchorName,
                    sharedAnchorCount,
                    SymbolConfidenceBand.Ambiguous,
                    BestMatch: null,
                    Candidates: tiedCandidates,
                    Notes: $"{tiedCandidates.Length} *_PDM_N local-function candidates share identical or near-tied signatures in [{leftAnchorName ?? "^"} .. {rightAnchorName ?? "$"}]; original native names live only in global-metadata.dat, so inspect callers or verify with Il2CppMethods.ByNativeName at runtime.");
            }

            var isHighPdm =
                topScore >= 80.0 &&
                top.StaticMatched &&
                top.ExactReturnType &&
                top.ExactParamCount &&
                top.NonClosureParamMismatches == 0;

            var band = isHighPdm ? SymbolConfidenceBand.High : SymbolConfidenceBand.Medium;
            var inlinedAdvisory = top.MatchModel.IsInlined
                ? " Warning: target carries [InlinedInto] in SPT 5.0; patch its enclosing caller instead of detouring the PDM stub directly."
                : string.Empty;
            var bandNote = isHighPdm
                ? $"Unique *_PDM_N local-function signature + neighbor anchor match in [{leftAnchorName ?? "^"} .. {rightAnchorName ?? "$"}].{inlinedAdvisory}"
                : $"Unique leading *_PDM_N local-function candidate with cross-version signature drift (score={topScore:F1}, margin=+{margin:F1}).{inlinedAdvisory}";

            return new SymbolMappingEntry(
                queryLabel,
                type4.FullName,
                target4.Name,
                sourceSig,
                leftAnchorName,
                rightAnchorName,
                sharedAnchorCount,
                band,
                BestMatch: top.MatchModel,
                Candidates: scored.Take(3).Select(static s => s.MatchModel).ToArray(),
                Notes: bandNote);
        }

        // Regular 4.1 method_N / smethod_N / vmethod_N classification
        if (topScore < 50.0)
        {
            return new SymbolMappingEntry(
                queryLabel,
                type4.FullName,
                target4.Name,
                sourceSig,
                leftAnchorName,
                rightAnchorName,
                sharedAnchorCount,
                SymbolConfidenceBand.Unmatched,
                BestMatch: null,
                Candidates: scored.Take(3).Select(static s => s.MatchModel).ToArray(),
                Notes: $"Top candidate '{top.MatchModel.TargetMethod}' scored {topScore:F1} (< 50.0 threshold); method may have been deleted or heavily refactored.");
        }

        if (margin < 4.5)
        {
            var closeCandidates = scored
                .Where(s => (topScore - s.MatchModel.Score) < 6.0)
                .Take(5)
                .Select(static s => s.MatchModel)
                .ToArray();

            return new SymbolMappingEntry(
                queryLabel,
                type4.FullName,
                target4.Name,
                sourceSig,
                leftAnchorName,
                rightAnchorName,
                sharedAnchorCount,
                SymbolConfidenceBand.Ambiguous,
                BestMatch: null,
                Candidates: closeCandidates,
                Notes: $"Multiple SPT 5.0 methods tied within {margin:F1} points inside [{leftAnchorName ?? "^"} .. {rightAnchorName ?? "$"}]; inspect call sites before binding.");
        }

        var regularBand = topScore >= 75.0 && margin >= 8.0
            ? SymbolConfidenceBand.High
            : SymbolConfidenceBand.Medium;

        var regularNote = regularBand == SymbolConfidenceBand.High
            ? $"Deterministic MethodDef neighbor anchor + signature match in [{leftAnchorName ?? "^"} .. {rightAnchorName ?? "$"}]."
            : $"Neighbor-ordered match in [{leftAnchorName ?? "^"} .. {rightAnchorName ?? "$"}] (score={topScore:F1}, margin=+{margin:F1}); verify signature changes.";

        return new SymbolMappingEntry(
            queryLabel,
            type4.FullName,
            target4.Name,
            sourceSig,
            leftAnchorName,
            rightAnchorName,
            sharedAnchorCount,
            regularBand,
            BestMatch: top.MatchModel,
            Candidates: scored.Take(3).Select(static s => s.MatchModel).ToArray(),
            Notes: regularNote);
    }

    private static void EmitStandalone50PdmHints(
        string queryLabel,
        IndexedType type5,
        InteropAssemblyIndex asm5,
        AnchorMemoCache cache,
        List<SymbolMappingEntry> entries,
        string? filterMethodName = null)
    {
        var clean5 = cache.GetClean50Methods(type5, asm5);
        var pdmIndices = new List<int>();
        for (var i = 0; i < clean5.Count; i++)
        {
            if (IsPdm50MethodName(clean5[i].Name) &&
                (filterMethodName is null || string.Equals(clean5[i].Name, filterMethodName, StringComparison.Ordinal)))
            {
                pdmIndices.Add(i);
            }
        }

        var sigCounts = clean5
            .Where(static m => IsPdm50MethodName(m.Name))
            .GroupBy(static m => BuildNormalizedSignatureKey(
                m.IsStatic,
                m.IsVirtual,
                NormalizeCrossVersionType(m.ReturnType),
                m.Parameters.Select(static p => NormalizeCrossVersionType(p.Type)).ToArray()))
            .ToDictionary(static g => g.Key, static g => g.ToList(), StringComparer.Ordinal);

        foreach (var idx in pdmIndices)
        {
            var pdm = clean5[idx];
            string? leftName = null;
            for (var l = idx - 1; l >= 0; l--)
            {
                if (!IsPdmOrUnmangledLocal50(clean5[l]))
                {
                    leftName = clean5[l].Name;
                    break;
                }
            }

            string? rightName = null;
            for (var r = idx + 1; r < clean5.Count; r++)
            {
                if (!IsPdmOrUnmangledLocal50(clean5[r]))
                {
                    rightName = clean5[r].Name;
                    break;
                }
            }

            var sigKey = BuildNormalizedSignatureKey(
                pdm.IsStatic,
                pdm.IsVirtual,
                NormalizeCrossVersionType(pdm.ReturnType),
                pdm.Parameters.Select(static p => NormalizeCrossVersionType(p.Type)).ToArray());

            var siblings = sigCounts[sigKey];
            if (siblings.Count > 1)
            {
                var cands = siblings.Select(s => BuildCandidateMatch(asm5, s, 65.0, cache.Universe5)).ToArray();
                entries.Add(new SymbolMappingEntry(
                    QuerySymbol: filterMethodName is null ? $"{type5.FullName}.{pdm.Name}" : queryLabel,
                    SourceType: type5.FullName,
                    SourceMethod: pdm.Name,
                    SourceSignature: FormatMethodSignature(pdm),
                    LeftNeighborAnchor: leftName,
                    RightNeighborAnchor: rightName,
                    SharedAnchorCount: 0,
                    Confidence: SymbolConfidenceBand.Ambiguous,
                    BestMatch: null,
                    Candidates: cands,
                    Notes: $"{siblings.Count} SPT 5.0 *_PDM_N local functions on '{type5.FullName}' share the identical normalized signature; native symbol names live in global-metadata.dat."));
            }
            else
            {
                var hasClosureHint = pdm.Parameters.Any(static p => p.Type.FullName.Contains("__c__DisplayClass", StringComparison.Ordinal));
                var band = leftName is not null && (rightName is not null || hasClosureHint)
                    ? SymbolConfidenceBand.High
                    : SymbolConfidenceBand.Medium;
                var single = BuildCandidateMatch(asm5, pdm, band == SymbolConfidenceBand.High ? 85.0 : 70.0, cache.Universe5);
                var inlinedNote = single.IsInlined
                    ? " Warning: carries [InlinedInto]; patch its caller instead."
                    : string.Empty;
                entries.Add(new SymbolMappingEntry(
                    QuerySymbol: filterMethodName is null ? $"{type5.FullName}.{pdm.Name}" : queryLabel,
                    SourceType: type5.FullName,
                    SourceMethod: pdm.Name,
                    SourceSignature: FormatMethodSignature(pdm),
                    LeftNeighborAnchor: leftName,
                    RightNeighborAnchor: rightName,
                    SharedAnchorCount: 0,
                    Confidence: band,
                    BestMatch: single,
                    Candidates: [single],
                    Notes: $"Unique *_PDM_N local-function signature on '{type5.FullName}' adjacent to '{leftName ?? "^"}'.{inlinedNote}"));
            }
        }
    }

    private static List<AnchorPair> BuildMonotonicAnchorSpine(
        List<IndexedMethod> methods4,
        List<IndexedMethod> methods5,
        int excludedQueryIndex4)
    {
        var counts4 = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var m in methods4)
        {
            if (!IsMappable41MethodName(m.Name))
            {
                counts4[m.Name] = counts4.GetValueOrDefault(m.Name) + 1;
            }
        }

        var indices5ByName = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        for (var j = 0; j < methods5.Count; j++)
        {
            var m5 = methods5[j];
            if (IsPdmOrUnmangledLocal50(m5))
            {
                continue;
            }

            if (!indices5ByName.TryGetValue(m5.Name, out var list))
            {
                list = [];
                indices5ByName[m5.Name] = list;
            }
            list.Add(j);
        }

        // Hunt-Szymanski sparse monotonic LCS in O(P log P)
        var allPairs = new List<(int I4, int I5, int PrevPairIndex)>();
        var tailPairIndices = new List<int>();

        for (var i = 0; i < methods4.Count; i++)
        {
            if (i == excludedQueryIndex4)
            {
                continue;
            }

            var m4 = methods4[i];
            if (IsMappable41MethodName(m4.Name) || !indices5ByName.TryGetValue(m4.Name, out var candJList))
            {
                continue;
            }

            var isOverloaded = counts4.GetValueOrDefault(m4.Name) > 1 || candJList.Count > 1;

            // Iterate matching j indices in strictly descending order so each i4 matches at most one j5 in any subsequence
            for (var idx = candJList.Count - 1; idx >= 0; idx--)
            {
                var j = candJList[idx];
                var m5 = methods5[j];
                if (m4.IsStatic != m5.IsStatic || m4.GenericArity != m5.GenericArity)
                {
                    continue;
                }

                if (isOverloaded && !AreOverloadedAnchorsCompatible(m4, m5))
                {
                    continue;
                }

                // Binary search smallest tail whose I5 >= j
                var lo = 0;
                var hi = tailPairIndices.Count;
                while (lo < hi)
                {
                    var mid = lo + ((hi - lo) / 2);
                    if (allPairs[tailPairIndices[mid]].I5 < j)
                    {
                        lo = mid + 1;
                    }
                    else
                    {
                        hi = mid;
                    }
                }

                var prevIdx = lo > 0 ? tailPairIndices[lo - 1] : -1;
                var newPairIdx = allPairs.Count;
                allPairs.Add((i, j, prevIdx));

                if (lo == tailPairIndices.Count)
                {
                    tailPairIndices.Add(newPairIdx);
                }
                else
                {
                    tailPairIndices[lo] = newPairIdx;
                }
            }
        }

        if (tailPairIndices.Count == 0)
        {
            return [];
        }

        var spine = new List<AnchorPair>(tailPairIndices.Count);
        var cursor = tailPairIndices[^1];
        while (cursor >= 0)
        {
            var node = allPairs[cursor];
            spine.Add(new AnchorPair(node.I4, node.I5, methods4[node.I4].Name));
            cursor = node.PrevPairIndex;
        }

        spine.Reverse();
        return spine;
    }

    private static bool AreOverloadedAnchorsCompatible(IndexedMethod m4, IndexedMethod m5)
    {
        if (Math.Abs(m4.Parameters.Count - m5.Parameters.Count) > 1)
        {
            return false;
        }

        return ComputeRawSignatureSimilarity(m4, m5) >= 0.65;
    }

    private static double ComputeRawSignatureSimilarity(IndexedMethod m4, IndexedMethod m5)
    {
        var retSim = CompareNormalizedTypes(
            NormalizeCrossVersionType(m4.ReturnType),
            NormalizeCrossVersionType(m5.ReturnType));

        if (m4.Parameters.Count == 0 && m5.Parameters.Count == 0)
        {
            return retSim;
        }

        var p4 = m4.Parameters.Select(static p => NormalizeCrossVersionType(p.Type)).ToArray();
        var p5 = m5.Parameters.Select(static p => NormalizeCrossVersionType(p.Type)).ToArray();
        var (sum, _) = AlignAndScoreParameters(p4, p5);
        var paramSim = sum / Math.Max(p4.Length, p5.Length);
        return (0.35 * retSim) + (0.65 * paramSim);
    }

    private static (double SimilaritySum, int NonClosureMismatches) AlignAndScoreParameters(
        NormalizedType[] p4,
        NormalizedType[] p5)
    {
        if (p4.Length == p5.Length)
        {
            var sum = 0.0;
            var mismatches = 0;
            for (var i = 0; i < p4.Length; i++)
            {
                var sim = CompareNormalizedTypes(p4[i], p5[i]);
                sum += sim;
                if (sim < 0.99 && !(p4[i].IsCompilerClosure && p5[i].IsCompilerClosure))
                {
                    mismatches++;
                }
            }
            return (sum, mismatches);
        }

        // Small DP alignment so a 1-parameter insertion/removal (like Shot.Init) preserves remaining exact parameter matches
        var n = p4.Length;
        var m = p5.Length;
        var dp = new double[n + 1, m + 1];
        for (var i = n - 1; i >= 0; i--)
        {
            for (var j = m - 1; j >= 0; j--)
            {
                var match = CompareNormalizedTypes(p4[i], p5[j]) + dp[i + 1, j + 1];
                var skip4 = dp[i + 1, j];
                var skip5 = dp[i, j + 1];
                dp[i, j] = Math.Max(match, Math.Max(skip4, skip5));
            }
        }

        var totalMax = Math.Max(n, m);
        var approximateMismatches = Math.Max(1, totalMax - (int)Math.Round(dp[0, 0]));
        return (dp[0, 0], approximateMismatches);
    }

    private static NormalizedType NormalizeCrossVersionType(TypeSig sig)
    {
        var isByRef = sig.Kind == TypeSigKind.ByRef;
        var cur = sig.UnwrapByRef();

        if (cur.Kind == TypeSigKind.Array && cur.ElementType is not null)
        {
            var elem = NormalizeCrossVersionType(cur.ElementType);
            return new NormalizedType(isByRef, IsArray: true, elem.IsCompilerClosure, elem.BaseFullName, elem.GenericArgs);
        }

        if (cur.FullName == "Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStringArray")
        {
            return new NormalizedType(isByRef, IsArray: true, IsCompilerClosure: false, "System.String", []);
        }

        if (cur.Kind == TypeSigKind.GenericInstantiation &&
            cur.GenericArguments is { Count: 1 } singleArg &&
            cur.FullName.StartsWith("Il2CppInterop.Runtime.InteropTypes.Arrays.Il2Cpp", StringComparison.Ordinal))
        {
            var elem = NormalizeCrossVersionType(singleArg[0]);
            return new NormalizedType(isByRef, IsArray: true, elem.IsCompilerClosure, elem.BaseFullName, elem.GenericArgs);
        }

        if (cur.Kind == TypeSigKind.TypeParameter)
        {
            return new NormalizedType(isByRef, IsArray: false, IsCompilerClosure: false, $"!{cur.GenericParameterIndex}", []);
        }

        if (cur.Kind == TypeSigKind.MethodParameter)
        {
            return new NormalizedType(isByRef, IsArray: false, IsCompilerClosure: false, $"!!{cur.GenericParameterIndex}", []);
        }

        var baseName = TypeSig.StripBacktick(cur.FullName);
        if (baseName.StartsWith("Il2CppSystem.", StringComparison.Ordinal))
        {
            baseName = "System." + baseName["Il2CppSystem.".Length..];
        }
        else if (baseName == "Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase")
        {
            baseName = "System.Object";
        }

        var isClosure =
            baseName.Contains("+CG_Struct", StringComparison.Ordinal) ||
            baseName.Contains("+CG_Class", StringComparison.Ordinal) ||
            baseName.Contains("+__c__DisplayClass", StringComparison.Ordinal) ||
            baseName.Contains("+<>c__DisplayClass", StringComparison.Ordinal);

        var normArgs = cur.GenericArguments is { Count: > 0 } gArgs
            ? gArgs.Select(NormalizeCrossVersionType).ToArray()
            : [];

        return new NormalizedType(isByRef, IsArray: false, isClosure, baseName, normArgs);
    }

    private static double CompareNormalizedTypes(NormalizedType a, NormalizedType b)
    {
        if (a.IsByRef != b.IsByRef || a.IsArray != b.IsArray)
        {
            return 0.0;
        }

        if (a.IsCompilerClosure && b.IsCompilerClosure)
        {
            var outerA = ExtractOuterType(a.BaseFullName);
            var outerB = ExtractOuterType(b.BaseFullName);
            return string.Equals(outerA, outerB, StringComparison.Ordinal) ? 1.0 : 0.75;
        }

        if (string.Equals(a.BaseFullName, b.BaseFullName, StringComparison.Ordinal))
        {
            if (a.GenericArgs.Count != b.GenericArgs.Count)
            {
                return 0.4;
            }

            if (a.GenericArgs.Count == 0)
            {
                return 1.0;
            }

            var argSum = 0.0;
            for (var i = 0; i < a.GenericArgs.Count; i++)
            {
                argSum += CompareNormalizedTypes(a.GenericArgs[i], b.GenericArgs[i]);
            }
            return 0.5 + (0.5 * (argSum / a.GenericArgs.Count));
        }

        // Same declaring outer type nested delegate / nested helper rename (e.g., CommandLineReader+Delegate0<T> -> CommandLineReader+ConvertDelegate<T>)
        if (a.BaseFullName.Contains('+', StringComparison.Ordinal) &&
            b.BaseFullName.Contains('+', StringComparison.Ordinal) &&
            string.Equals(ExtractOuterType(a.BaseFullName), ExtractOuterType(b.BaseFullName), StringComparison.Ordinal) &&
            a.GenericArgs.Count == b.GenericArgs.Count)
        {
            return 0.75;
        }

        return 0.0;
    }

    private static string ExtractOuterType(string fullName)
    {
        var idx = fullName.IndexOf('+', StringComparison.Ordinal);
        return idx >= 0 ? fullName[..idx] : fullName;
    }

    private static string BuildNormalizedSignatureKey(
        bool isStatic,
        bool isVirtual,
        NormalizedType ret,
        NormalizedType[] parameters)
    {
        var prefix = $"{(isStatic ? "S" : "I")}{(isVirtual ? "V" : "N")}";
        return $"{prefix}:{ret.ToKeyString()}({string.Join(",", parameters.Select(static p => p.ToKeyString()))})";
    }

    private static List<IndexedMethod> GetClean41Methods(IndexedType type4) =>
        type4.AllMethods.Where(static m => !m.IsConstructor).ToList();

    private static List<IndexedMethod> GetClean50Methods(IndexedType type5, InteropAssemblyIndex asm5)
    {
        var hasNativeBacked = false;
        foreach (var m in type5.AllMethods)
        {
            if (asm5.GetBackingKind(m) is Il2CppBackingKind.NativeMethod or Il2CppBackingKind.NativeInterfaceMethod)
            {
                hasNativeBacked = true;
                break;
            }
        }

        var clean = new List<IndexedMethod>(type5.AllMethods.Count);
        foreach (var m in type5.AllMethods)
        {
            if (m.IsConstructor || m.HasNegativeOverloadPriority || m.Name == "BoxIl2CppObject")
            {
                continue;
            }

            var backing = asm5.GetBackingKind(m);
            if (backing == Il2CppBackingKind.FieldAccessor)
            {
                continue;
            }

            if (hasNativeBacked)
            {
                if (!m.IsAbstract &&
                    backing is not (Il2CppBackingKind.NativeMethod or Il2CppBackingKind.NativeInterfaceMethod))
                {
                    continue;
                }
            }
            else if (m.Name.EndsWith("_Managed", StringComparison.Ordinal) &&
                     (m.Name.StartsWith("add_", StringComparison.Ordinal) || m.Name.StartsWith("remove_", StringComparison.Ordinal)))
            {
                continue;
            }

            clean.Add(m);
        }

        return clean;
    }

    private static bool IsSameCategoryAndStatic(
        IndexedMethod query4,
        IndexedMethod sibling4,
        bool isLocalQuery,
        bool isVmethodQuery)
    {
        if (query4.IsStatic != sibling4.IsStatic)
        {
            return false;
        }

        if (isLocalQuery != IsLocalFunction41Name(sibling4.Name))
        {
            return false;
        }

        if (isVmethodQuery && !sibling4.IsVirtual)
        {
            return false;
        }

        return true;
    }

    private static bool IsMappable41MethodName(string name) =>
        Numbered41MethodRegex().IsMatch(name) || IsLocalFunction41Name(name);

    private static bool IsLocalFunction41Name(string name) =>
        name.StartsWith("CG_", StringComparison.Ordinal) ||
        name.Contains("g__", StringComparison.Ordinal);

    private static bool IsPdm50MethodName(string name) =>
        name.Contains("_PDM_", StringComparison.Ordinal);

    private static readonly string[] Il2CppUnmangledMethodPrefixes =
    [
        "Method_CompilerControlled_",
        "Method_Private_",
        "Method_FamAndAssem_",
        "Method_Internal_",
        "Method_Protected_",
        "Method_FamOrAssem_",
        "Method_Public_",
    ];

    private static bool IsPdmOrUnmangledLocal50(IndexedMethod method5) =>
        IsPdm50MethodName(method5.Name) ||
        Il2CppUnmangledMethodPrefixes.Any(prefix => method5.Name.StartsWith(prefix, StringComparison.Ordinal)) ||
        method5.Name.StartsWith("__n__", StringComparison.Ordinal) ||
        (method5.ObfuscatedName?.Contains("g__", StringComparison.Ordinal) ?? false);

    private static SymbolCandidateMatch BuildCandidateMatch(
        InteropAssemblyIndex asm5,
        IndexedMethod m5,
        double score,
        InteropUniverse? universe5 = null) =>
        new(
            TargetAssembly: asm5.ShortAssemblyName,
            TargetType: m5.DeclaringType.FullName,
            TargetMethod: m5.Name,
            Signature: FormatMethodSignature(m5),
            Score: Math.Round(score, 2),
            IsPdmLocalFunction: IsPdm50MethodName(m5.Name),
            ObfuscatedNativeName: m5.ObfuscatedName,
            IsInlined: universe5 is not null
                ? InteropInspector.IsMethodInlined(m5, universe5, isPdataInlinedLeaf: false)
                : m5.InlinedInto is { } inlined && (inlined.Count > 0 || inlined.DirectCalls == 0),
            CallerCount: m5.CallerCount);

    private static string FormatMethodSignature(IndexedMethod method)
    {
        var mod = method.IsStatic ? "static " : method.IsVirtual ? "virtual " : string.Empty;
        var gen = method.GenericArity > 0 ? $"<{string.Join(", ", Enumerable.Range(0, method.GenericArity).Select(static i => $"T{i}"))}>" : string.Empty;
        var args = string.Join(", ", method.Parameters.Select(static p => $"{p.Type.ToDisplayString()} {p.Name}"));
        return $"{mod}{method.ReturnType.ToDisplayString()} {method.Name}{gen}({args})";
    }
}
