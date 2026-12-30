using System.Globalization;
using System.Reflection.Metadata.Ecma335;
using SptIl2CppDoctor.Core.Formatting;
using SptIl2CppDoctor.Core.Metadata;
using SptIl2CppDoctor.Core.Models;

namespace SptIl2CppDoctor.Core.Analysis;

public static class InteropInspector
{
    private const int MaxHierarchyDepth = 24;
    private const int MaxDisplaySharers = 5;
    private const int MaxEvaluatedSharers = 32;
    private const int MaxCallerNodesPerMethod = 64;
    private const int MaxCallerNodesPerReport = 256;
    private const int MaxOverloadMismatchHints = 5;

    private static readonly HashSet<string> CSharpQueryLeadingModifiers = new(StringComparer.Ordinal)
    {
        "public", "private", "protected", "internal", "file",
        "static", "virtual", "override", "abstract", "sealed", "extern", "unsafe", "async",
        "readonly", "new", "partial", "ref", "const", "volatile", "required",
    };

    private static readonly HashSet<string> CSharpTypeDeclarationKeywords = new(StringComparer.Ordinal)
    {
        "class", "struct", "interface", "enum", "record",
    };

    private static readonly HashSet<string> UnityEngineMessageNames = new(StringComparer.Ordinal)
    {
        "Awake", "Start", "Update", "LateUpdate", "FixedUpdate", "Reset",
    };

    private static readonly Dictionary<string, string> CSharpPrimitiveShortNames = new(StringComparer.Ordinal)
    {
        ["void"] = "Void",
        ["bool"] = "Boolean",
        ["byte"] = "Byte",
        ["sbyte"] = "SByte",
        ["char"] = "Char",
        ["short"] = "Int16",
        ["ushort"] = "UInt16",
        ["int"] = "Int32",
        ["uint"] = "UInt32",
        ["long"] = "Int64",
        ["ulong"] = "UInt64",
        ["float"] = "Single",
        ["double"] = "Double",
        ["decimal"] = "Decimal",
        ["string"] = "String",
        ["object"] = "Object",
        ["nint"] = "IntPtr",
        ["nuint"] = "UIntPtr",
    };

    public static InspectReport Inspect(
        string typeOrMemberQuery,
        string spt5Dir,
        IEnumerable<string>? additionalDirectories = null,
        int? limit = null,
        bool includeFieldAccessors = false,
        bool includeMembers = false,
        string? filter = null,
        bool patchableOnly = false,
        int callerDepth = 1)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(typeOrMemberQuery);
        ArgumentException.ThrowIfNullOrWhiteSpace(spt5Dir);
        if (limit is < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(limit), limit, "Limit must be >= 0.");
        }

        if (callerDepth is < 1 or > 3)
        {
            throw new ArgumentOutOfRangeException(nameof(callerDepth), callerDepth, "Caller depth must be between 1 and 3.");
        }

        using var universe = InteropUniverse.Open(spt5Dir, additionalDirectories, loadNativeMaps: true);
        return Inspect(typeOrMemberQuery, universe, limit, includeFieldAccessors, includeMembers, filter, patchableOnly, callerDepth);
    }

    public static InspectReport Inspect(
        string typeOrMemberQuery,
        InteropUniverse universe,
        int? limit = null,
        bool includeFieldAccessors = false,
        bool includeMembers = false,
        string? filter = null,
        bool patchableOnly = false,
        int callerDepth = 1)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(typeOrMemberQuery);
        ArgumentNullException.ThrowIfNull(universe);
        if (limit is < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(limit), limit, "Limit must be >= 0.");
        }

        if (callerDepth is < 1 or > 3)
        {
            throw new ArgumentOutOfRangeException(nameof(callerDepth), callerDepth, "Caller depth must be between 1 and 3.");
        }

        var rawReport = InspectCore(typeOrMemberQuery, universe, includeMembers);
        var sliced = rawReport.Slice(
            includeFieldAccessors: includeFieldAccessors,
            limit: limit,
            filter: filter,
            patchableOnly: patchableOnly);

        if (callerDepth > 1 && sliced.Found && sliced.Methods.Count > 0)
        {
            return ExpandCallerTreesPostSlice(sliced, universe, callerDepth);
        }

        return sliced;
    }

    private static InspectReport InspectCore(string typeOrMemberQuery, InteropUniverse universe, bool includeMembers)
    {

        var trimmedQuery = typeOrMemberQuery.Trim();
        NormalizeQueryPrefix(trimmedQuery, out var assemblyHint, out var symbolBody);

        if (string.IsNullOrWhiteSpace(symbolBody))
        {
            return new InspectReport(
                Query: typeOrMemberQuery,
                Found: false,
                TargetKind: InspectTargetKind.NotFound,
                Capabilities: universe.Capabilities,
                Type: null,
                Methods: [],
                Notes: $"Invalid query '{typeOrMemberQuery}'; expected a type or member name such as 'EFT.Player' or 'EFT.AbstractGame.get_InRaid'.",
                UpstreamBaseline: universe.UpstreamBaseline);
        }

        // 1. Check if query specifies a parameter list "(...)" at the end (e.g. pasted PassSptInlineMarks caller string)
        if (TrySplitTrailingParameterList(symbolBody, out var memberPrefix, out var rawParamSlice))
        {
            var paramTokens = SplitBracketAwareParameters(rawParamSlice);
            if (!TryResolveTypeAndMemberPrefix(universe, assemblyHint, memberPrefix, out var paramDeclType, out var paramDefAsm, out var paramMemberName) ||
                paramDeclType is null ||
                paramDefAsm is null)
            {
                return BuildNotFoundReport(typeOrMemberQuery, symbolBody, universe);
            }

            var typeInfo = BuildInspectedTypeInfo(paramDeclType, paramDefAsm, universe);
            var (paramProps, paramFields, paramNested) = includeMembers
                ? (BuildInspectedProperties(paramDeclType, paramDefAsm), BuildInspectedFields(paramDeclType), BuildInspectedNestedTypes(paramDeclType, paramDefAsm))
                : (null, null, null);
            var candidates = FindMatchingMemberMethods(paramDeclType, paramMemberName, includePropertyFallback: false);
            var filtered = candidates
                .Where(m => MatchesParameterList(m.Parameters, paramTokens))
                .ToList();

            if (filtered.Count == 0)
            {
                string mismatchNote;
                if (candidates.Count == 0 &&
                    TryFindInheritedMember(paramDeclType, paramMemberName, includePropertyAndFieldFallback: false, universe, out var baseDeclType, out var baseDeclAsm) &&
                    baseDeclType is not null &&
                    baseDeclAsm is not null)
                {
                    mismatchNote = BuildInheritedMemberNote(paramDeclType, paramMemberName, baseDeclType, baseDeclAsm);
                }
                else if (candidates.Count > 0)
                {
                    mismatchNote = BuildOverloadMismatchNote(paramDeclType, paramDefAsm, paramMemberName, rawParamSlice, candidates, universe);
                }
                else
                {
                    mismatchNote = $"Type '{paramDeclType.FullName}' was found in '{paramDefAsm.ShortAssemblyName}', but no overload of '{paramMemberName}({rawParamSlice})' matched.";
                }

                return new InspectReport(
                    Query: typeOrMemberQuery,
                    Found: false,
                    TargetKind: InspectTargetKind.Member,
                    Capabilities: universe.Capabilities,
                    Type: typeInfo,
                    Methods: [],
                    Notes: mismatchNote,
                    UpstreamBaseline: universe.UpstreamBaseline,
                    Properties: paramProps,
                    Fields: paramFields,
                    NestedTypes: paramNested);
            }

            var inspectedOverloads = filtered
                .Select(m => BuildInspectedMethodInfo(m, paramDeclType, paramDefAsm, universe, resolveOneHopCallers: true))
                .ToArray();

            return new InspectReport(
                Query: typeOrMemberQuery,
                Found: true,
                TargetKind: InspectTargetKind.Member,
                Capabilities: universe.Capabilities,
                Type: typeInfo,
                Methods: inspectedOverloads,
                UpstreamBaseline: universe.UpstreamBaseline,
                Properties: paramProps,
                Fields: paramFields,
                NestedTypes: paramNested);
        }

        // 2. Check if query resolves directly to an entire type
        if (TryResolveTypeWithFallback(universe, assemblyHint, symbolBody, out var wholeType, out var wholeAsm) &&
            wholeType is not null &&
            wholeAsm is not null)
        {
            var wholeTypeInfo = BuildInspectedTypeInfo(wholeType, wholeAsm, universe);
            var (wholeProps, wholeFields, wholeNested) = includeMembers
                ? (BuildInspectedProperties(wholeType, wholeAsm), BuildInspectedFields(wholeType), BuildInspectedNestedTypes(wholeType, wholeAsm))
                : (null, null, null);
            var methods = wholeType.AllMethods
                .Select(m => BuildInspectedMethodInfo(m, wholeType, wholeAsm, universe, resolveOneHopCallers: true))
                .ToArray();

            return new InspectReport(
                Query: typeOrMemberQuery,
                Found: true,
                TargetKind: InspectTargetKind.Type,
                Capabilities: universe.Capabilities,
                Type: wholeTypeInfo,
                Methods: methods,
                UpstreamBaseline: universe.UpstreamBaseline,
                Properties: wholeProps,
                Fields: wholeFields,
                NestedTypes: wholeNested);
        }

        // 3. Split TypeFullName + MemberName via longest-prefix type resolution
        if (!TryResolveTypeAndMemberPrefix(universe, assemblyHint, symbolBody, out var declType, out var defAsm, out var memberName) ||
            declType is null ||
            defAsm is null)
        {
            return BuildNotFoundReport(typeOrMemberQuery, symbolBody, universe);
        }

        var declTypeInfo = BuildInspectedTypeInfo(declType, defAsm, universe);
        var (declProps, declFields, declNested) = includeMembers
            ? (BuildInspectedProperties(declType, defAsm), BuildInspectedFields(declType), BuildInspectedNestedTypes(declType, defAsm))
            : (null, null, null);
        var matchedMethods = FindMatchingMemberMethods(declType, memberName, includePropertyFallback: true);
        if (matchedMethods.Count == 0)
        {
            string missingNote;
            if (declType.HasField(memberName))
            {
                missingNote = $"Member '{memberName}' on '{declType.FullName}' is a CLR field definition with no method or property accessor wrapper.";
            }
            else if (TryFindInheritedMember(declType, memberName, includePropertyAndFieldFallback: true, universe, out var baseDeclType, out var baseDeclAsm) &&
                     baseDeclType is not null &&
                     baseDeclAsm is not null)
            {
                missingNote = BuildInheritedMemberNote(declType, memberName, baseDeclType, baseDeclAsm);
            }
            else
            {
                missingNote = $"Type '{declType.FullName}' was found in '{defAsm.ShortAssemblyName}', but member '{memberName}' was not found.";
            }

            return new InspectReport(
                Query: typeOrMemberQuery,
                Found: false,
                TargetKind: InspectTargetKind.Member,
                Capabilities: universe.Capabilities,
                Type: declTypeInfo,
                Methods: [],
                Notes: missingNote,
                UpstreamBaseline: universe.UpstreamBaseline,
                Properties: declProps,
                Fields: declFields,
                NestedTypes: declNested);
        }

        var inspectedMethods = matchedMethods
            .Select(m => BuildInspectedMethodInfo(m, declType, defAsm, universe, resolveOneHopCallers: true))
            .ToArray();

        return new InspectReport(
            Query: typeOrMemberQuery,
            Found: true,
            TargetKind: InspectTargetKind.Member,
            Capabilities: universe.Capabilities,
            Type: declTypeInfo,
            Methods: inspectedMethods,
            UpstreamBaseline: universe.UpstreamBaseline,
            Properties: declProps,
            Fields: declFields,
            NestedTypes: declNested);
    }

    private static InspectReport BuildNotFoundReport(
        string originalQuery,
        string normalizedSymbol,
        InteropUniverse universe)
    {
        string note;
        if (!universe.Capabilities.InteropAssembliesLoaded)
        {
            note = $"No SPT 5.0 interop assemblies were loaded; could not resolve '{originalQuery}'. Point --spt-dir at a valid SPT root or BepInEx/interop directory.";
        }
        else if (normalizedSymbol.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ||
                 normalizedSymbol.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) ||
                 normalizedSymbol.EndsWith(".sln", StringComparison.OrdinalIgnoreCase) ||
                 normalizedSymbol.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase))
        {
            note = $"Type or member '{originalQuery}' was not found in SPT 5.0 assemblies ('inspect' takes a type or member name such as 'EFT.Player' or 'EFT.AbstractGame.get_InRaid'; use 'scan' or 'check-patches' to analyze mod files).";
        }
        else
        {
            var suggestions = BuildNotFoundSuggestions(normalizedSymbol, universe);
            if (suggestions.Count > 0)
            {
                var powerShellTip = LooksLikeDroppedGenericBacktick(normalizedSymbol, suggestions)
                    ? " Tip: in PowerShell, single-quote backtick generic names like 'Namespace.Type`1' or use C# syntax like Namespace.Type<T>."
                    : string.Empty;
                note = $"Type or member '{originalQuery}' was not found in SPT 5.0 assemblies. Did you mean: {string.Join(", ", suggestions)}?{powerShellTip}";
            }
            else
            {
                note = $"Type or member '{originalQuery}' was not found in SPT 5.0 assemblies.";
            }
        }

        return new InspectReport(
            Query: originalQuery,
            Found: false,
            TargetKind: InspectTargetKind.NotFound,
            Capabilities: universe.Capabilities,
            Type: null,
            Methods: [],
            Notes: note,
            UpstreamBaseline: universe.UpstreamBaseline);
    }

    private static bool LooksLikeDroppedGenericBacktick(string normalizedSymbol, IReadOnlyList<string> suggestions)
    {
        if (string.IsNullOrWhiteSpace(normalizedSymbol) ||
            normalizedSymbol.Contains('`', StringComparison.Ordinal) ||
            normalizedSymbol.Contains('<', StringComparison.Ordinal))
        {
            return false;
        }

        var queryNoParams = TrySplitTrailingParameterList(normalizedSymbol, out var stripped, out _)
            ? stripped
            : normalizedSymbol;
        var queryNormalized = queryNoParams.Trim().Replace('/', '+');
        var queryDotAlias = queryNormalized.Replace('+', '.');

        foreach (var suggestion in suggestions)
        {
            if (!suggestion.Contains('`', StringComparison.Ordinal))
            {
                continue;
            }

            var suggestionNoParams = TrySplitTrailingParameterList(suggestion, out var suggStripped, out _)
                ? suggStripped
                : suggestion;

            var arityStripped = StripAllArityBackticks(suggestionNoParams);
            if (MatchesSuggestionShape(arityStripped, queryNormalized, queryDotAlias))
            {
                continue;
            }

            var backtickRemoved = suggestionNoParams.Replace("`", string.Empty, StringComparison.Ordinal);
            if (MatchesSuggestionShape(backtickRemoved, queryNormalized, queryDotAlias))
            {
                return true;
            }
        }

        return false;
    }

    private static bool MatchesSuggestionShape(string candidate, string queryNormalized, string queryDotAlias)
    {
        var candidateDotAlias = candidate.Replace('+', '.');
        if (string.Equals(candidate, queryNormalized, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(candidateDotAlias, queryDotAlias, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var lastSep = candidate.LastIndexOfAny(['.', '+']);
        var leaf = lastSep >= 0 && lastSep + 1 < candidate.Length
            ? candidate[(lastSep + 1)..]
            : candidate;

        return string.Equals(leaf, queryNormalized, StringComparison.OrdinalIgnoreCase) ||
               candidate.EndsWith("." + queryNormalized, StringComparison.OrdinalIgnoreCase) ||
               candidate.EndsWith("+" + queryNormalized, StringComparison.OrdinalIgnoreCase) ||
               candidateDotAlias.EndsWith("." + queryDotAlias, StringComparison.OrdinalIgnoreCase);
    }

    private static IReadOnlyList<string> BuildNotFoundSuggestions(string normalizedSymbol, InteropUniverse universe)
    {
        var angleNormalizedWhole = TryConvertAngleGenericsToBacktickArity(normalizedSymbol) ?? normalizedSymbol;
        var directSuggestions = universe.SuggestSimilarTypeNames(angleNormalizedWhole, maxResults: 5);
        if (directSuggestions.Count > 0)
        {
            return directSuggestions;
        }

        var memberSplit = normalizedSymbol;
        var hasParamTail = false;
        var rawParams = string.Empty;
        IReadOnlyList<string>? paramTokens = null;
        if (TrySplitTrailingParameterList(normalizedSymbol, out var strippedPrefix, out var parsedRawParams))
        {
            memberSplit = strippedPrefix;
            hasParamTail = true;
            rawParams = parsedRawParams;
            paramTokens = SplitBracketAwareParameters(parsedRawParams);
        }

        memberSplit = TryConvertAngleGenericsToBacktickArity(memberSplit) ?? memberSplit;

        string typePart;
        string memberPart;
        string memberJoinSuffix;
        if (memberSplit.EndsWith("..ctor", StringComparison.Ordinal) && memberSplit.Length > 6)
        {
            typePart = memberSplit[..^6];
            memberPart = ".ctor";
            memberJoinSuffix = "..ctor";
        }
        else if (memberSplit.EndsWith("..cctor", StringComparison.Ordinal) && memberSplit.Length > 7)
        {
            typePart = memberSplit[..^7];
            memberPart = ".cctor";
            memberJoinSuffix = "..cctor";
        }
        else
        {
            var lastDot = memberSplit.LastIndexOf('.');
            if (lastDot <= 0 || lastDot >= memberSplit.Length - 1)
            {
                return [];
            }

            typePart = memberSplit[..lastDot];
            memberPart = memberSplit[(lastDot + 1)..];
            memberJoinSuffix = $".{memberPart}";
        }

        var typeCandidates = universe.SuggestSimilarTypeNames(typePart, maxResults: 5);
        if (typeCandidates.Count == 0)
        {
            return [];
        }

        var verified = new List<string>(typeCandidates.Count);
        foreach (var candidateType in typeCandidates)
        {
            if (universe.ResolveType(null, candidateType, out _) is not { } resolved)
            {
                continue;
            }

            if (hasParamTail)
            {
                var methods = FindMatchingMemberMethods(resolved, memberPart, includePropertyFallback: false);
                if (methods.Any(m => MatchesParameterList(m.Parameters, paramTokens!)))
                {
                    verified.Add($"{candidateType}{memberJoinSuffix}({rawParams})");
                }
                else if (TypeDeclaresAnyMember(resolved, memberPart))
                {
                    verified.Add($"{candidateType}{memberJoinSuffix}");
                }
            }
            else if (TypeDeclaresAnyMember(resolved, memberPart))
            {
                verified.Add($"{candidateType}{memberJoinSuffix}");
            }
        }

        return verified.Count > 0 ? verified : typeCandidates;
    }

    private static List<InspectedPropertyInfo> BuildInspectedProperties(
        IndexedType type,
        InteropAssemblyIndex definingAsm)
    {
        if (type.AllProperties.Count == 0)
        {
            return [];
        }

        var results = new List<InspectedPropertyInfo>(type.AllProperties.Count);
        foreach (var prop in type.AllProperties)
        {
            var primaryAccessor = prop.Getter ?? prop.Setter;
            var propType = prop.Getter is not null
                ? prop.Getter.ReturnType.ToDisplayString()
                : prop.Setter is { Parameters.Count: > 0 }
                    ? prop.Setter.Parameters[^1].Type.ToDisplayString()
                    : "System.Object";
            var isStatic = primaryAccessor?.IsStatic ?? false;
            var backingKind = primaryAccessor is not null
                ? definingAsm.GetBackingKind(primaryAccessor)
                : Il2CppBackingKind.Unknown;

            results.Add(new InspectedPropertyInfo(
                Name: prop.Name,
                Type: propType,
                HasGetter: prop.Getter is not null,
                HasSetter: prop.Setter is not null,
                IsStatic: isStatic,
                BackingKind: backingKind));
        }

        results.Sort(static (a, b) =>
        {
            var cmp = StringComparer.Ordinal.Compare(a.Name, b.Name);
            if (cmp != 0)
            {
                return cmp;
            }

            cmp = StringComparer.Ordinal.Compare(a.Type, b.Type);
            if (cmp != 0)
            {
                return cmp;
            }

            cmp = a.HasGetter.CompareTo(b.HasGetter);
            return cmp != 0 ? cmp : a.HasSetter.CompareTo(b.HasSetter);
        });
        return results;
    }

    private static List<InspectedFieldInfo> BuildInspectedFields(IndexedType type)
    {
        if (type.AllFields.Count == 0)
        {
            return [];
        }

        var results = new List<InspectedFieldInfo>();
        foreach (var field in type.AllFields)
        {
            if (IsIl2CppPlumbingFieldName(field.Name))
            {
                continue;
            }

            results.Add(new InspectedFieldInfo(
                Name: field.Name,
                Type: field.Type.ToDisplayString(),
                IsStatic: field.IsStatic,
                IsLiteral: field.IsLiteral,
                IsInitOnly: field.IsInitOnly,
                IsPublic: field.IsPublic));
        }

        results.Sort(static (a, b) =>
        {
            var cmp = StringComparer.Ordinal.Compare(a.Name, b.Name);
            return cmp != 0 ? cmp : StringComparer.Ordinal.Compare(a.Type, b.Type);
        });
        return results;
    }

    private static List<InspectedNestedTypeInfo> BuildInspectedNestedTypes(
        IndexedType type,
        InteropAssemblyIndex definingAsm)
    {
        var nested = definingAsm.GetDirectNestedTypes(
            type,
            System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
        if (nested.Count == 0)
        {
            return [];
        }

        var results = new List<InspectedNestedTypeInfo>(nested.Count);
        foreach (var nt in nested)
        {
            var isPublic = (nt.Attributes & System.Reflection.TypeAttributes.VisibilityMask) ==
                           System.Reflection.TypeAttributes.NestedPublic;
            var plusIdx = nt.FullName.LastIndexOf('+');
            var shortName = plusIdx >= 0 && plusIdx + 1 < nt.FullName.Length
                ? nt.FullName[(plusIdx + 1)..]
                : nt.FullName;

            results.Add(new InspectedNestedTypeInfo(
                FullName: nt.FullName,
                Name: shortName,
                TypeKind: ClassifyTypeKind(nt),
                IsPublic: isPublic,
                ObfuscatedName: nt.ObfuscatedName,
                MethodCount: nt.AllMethods.Count));
        }

        results.Sort(static (a, b) => StringComparer.Ordinal.Compare(a.FullName, b.FullName));
        return results;
    }

    private static string ClassifyTypeKind(IndexedType type)
    {
        if (type.IsInterface)
        {
            return "Interface";
        }

        return type.BaseType?.FullName switch
        {
            "System.Enum" => "Enum",
            "System.ValueType" => "Struct",
            "System.MulticastDelegate" or "System.Delegate" => "Delegate",
            _ => (type.IsAbstract && type.IsSealed) ? "StaticClass" : "Class",
        };
    }

    private static bool TryFindInheritedMember(
        IndexedType startType,
        string memberName,
        bool includePropertyAndFieldFallback,
        InteropUniverse universe,
        out IndexedType? declaringBaseType,
        out InteropAssemblyIndex? declaringBaseAsm)
    {
        declaringBaseType = null;
        declaringBaseAsm = null;

        var currentSig = startType.BaseType;
        var depth = 0;
        while (currentSig is not null && depth++ < MaxHierarchyDepth)
        {
            if (currentSig.FullName == "System.Object")
            {
                break;
            }

            var resolvedBase = universe.ResolveType(currentSig.AssemblyName, currentSig.FullName, out var baseAsm);
            if (resolvedBase is null || baseAsm is null)
            {
                break;
            }

            if (FindMatchingMemberMethods(resolvedBase, memberName, includePropertyAndFieldFallback).Count > 0 ||
                (includePropertyAndFieldFallback && resolvedBase.HasField(memberName)))
            {
                declaringBaseType = resolvedBase;
                declaringBaseAsm = baseAsm;
                return true;
            }

            currentSig = resolvedBase.BaseType?.Substitute(currentSig.GenericArguments, null);
        }

        return false;
    }

    private static string BuildInheritedMemberNote(
        IndexedType queriedType,
        string memberName,
        IndexedType declaringBaseType,
        InteropAssemblyIndex declaringBaseAsm) =>
        $"Member '{memberName}' is not declared on '{queriedType.FullName}'; it is inherited from base type '{declaringBaseType.FullName}' (in '{declaringBaseAsm.ShortAssemblyName}'). " +
        $"Warning (SPTIL035): Harmony patching must target the declaring base type '{declaringBaseType.FullName}.{memberName}' — patching a subclass that does not override it fails or misses. " +
        $"Run 'inspect {declaringBaseType.FullName}.{memberName}' to inspect the declaring implementation.";

    private static string BuildOverloadMismatchNote(
        IndexedType declaringType,
        InteropAssemblyIndex definingAsm,
        string memberName,
        string rawParamSlice,
        IReadOnlyList<IndexedMethod> candidates,
        InteropUniverse universe)
    {
        var ordered = candidates
            .OrderBy(m => IsSyntheticOverloadPriority(universe, declaringType, m) || IsSyntheticPointerConstructor(universe, declaringType, m) ? 1 : 0)
            .ToArray();

        var shown = ordered
            .Take(MaxOverloadMismatchHints)
            .Select(FormatMethodSignature)
            .ToArray();

        var overflow = ordered.Length - shown.Length;
        var suffix = overflow > 0
            ? string.Create(CultureInfo.InvariantCulture, $" (and {overflow} more).")
            : ".";

        return $"Type '{declaringType.FullName}' was found in '{definingAsm.ShortAssemblyName}', but no overload of '{memberName}({rawParamSlice})' matched. " +
               $"Available overload(s): {string.Join("; ", shown)}{suffix}";
    }

    private static InspectReport ExpandCallerTreesPostSlice(
        InspectReport sliced,
        InteropUniverse universe,
        int maxDepth)
    {
        var reportNodesRemaining = MaxCallerNodesPerReport;
        var reportBudgetTripped = false;
        var updatedMethods = new List<InspectedMethodInfo>(sliced.Methods.Count);

        foreach (var method in sliced.Methods)
        {
            if (method.OneHopCallers.Count == 0)
            {
                updatedMethods.Add(method);
                continue;
            }

            var visited = new HashSet<(string AssemblyName, int MetadataToken)>();
            if (sliced.Type is not null && TryParseHexMetadataToken(method.MetadataToken, out var rootToken))
            {
                visited.Add((sliced.Type.AssemblyName.ToUpperInvariant(), rootToken));
            }

            var methodNodesRemaining = MaxCallerNodesPerMethod;
            var methodBudgetTripped = false;

            var expandedHops = ExpandCallerList(
                method.OneHopCallers,
                currentDepth: 1,
                maxDepth: maxDepth,
                universe: universe,
                visited: visited,
                methodNodesRemaining: ref methodNodesRemaining,
                reportNodesRemaining: ref reportNodesRemaining,
                methodBudgetTripped: ref methodBudgetTripped,
                reportBudgetTripped: ref reportBudgetTripped);

            IReadOnlyList<string> updatedNotes = method.PatchNotes;
            if (methodBudgetTripped)
            {
                var nextNotes = new List<string>(method.PatchNotes.Count + 1);
                nextNotes.AddRange(method.PatchNotes);
                nextNotes.Add(string.Create(
                    CultureInfo.InvariantCulture,
                    $"Caller tree truncated at --caller-depth {maxDepth} ({MaxCallerNodesPerMethod}-node per-method / {MaxCallerNodesPerReport}-node per-report budget reached)."));
                updatedNotes = nextNotes;
            }

            updatedMethods.Add(method with
            {
                OneHopCallers = expandedHops,
                PatchNotes = updatedNotes,
            });
        }

        var reportNote = reportBudgetTripped
            ? string.Create(
                CultureInfo.InvariantCulture,
                $"Multi-hop caller expansion reached the {MaxCallerNodesPerReport}-node per-report budget and was truncated.")
            : null;

        return sliced.WithExpandedCallers(updatedMethods, reportNote);
    }

    private static IReadOnlyList<InspectedCallerResolution> ExpandCallerList(
        IReadOnlyList<InspectedCallerResolution> hops,
        int currentDepth,
        int maxDepth,
        InteropUniverse universe,
        HashSet<(string AssemblyName, int MetadataToken)> visited,
        ref int methodNodesRemaining,
        ref int reportNodesRemaining,
        ref bool methodBudgetTripped,
        ref bool reportBudgetTripped)
    {
        if (hops.Count == 0)
        {
            return hops;
        }

        var results = new List<InspectedCallerResolution>(hops.Count);
        foreach (var hop in hops)
        {
            if (hop.Status != CallerResolutionStatus.Resolved ||
                hop.IsGlobalEngineOrBcl ||
                hop.Candidates.Count != 1)
            {
                results.Add(hop);
                continue;
            }

            var cand = hop.Candidates[0];
            if (cand.Verdict == PatchabilityVerdict.Patchable)
            {
                results.Add(hop);
                continue;
            }

            if (!TryParseHexMetadataToken(cand.MetadataToken, out var token))
            {
                results.Add(hop);
                continue;
            }

            var visitKey = (cand.AssemblyName.ToUpperInvariant(), token);
            if (visited.Contains(visitKey))
            {
                var updatedNotes = string.IsNullOrWhiteSpace(hop.Notes)
                    ? "Already expanded above."
                    : $"{hop.Notes} Already expanded above.";
                results.Add(hop with { Notes = updatedNotes });
                continue;
            }

            if (currentDepth >= maxDepth)
            {
                results.Add(hop);
                continue;
            }

            var resolvedMethod = universe.TryGetAssembly(cand.AssemblyName)?.FindMethodByMetadataToken(token);
            if (resolvedMethod?.InlinedInto is not { } inlined)
            {
                results.Add(hop);
                continue;
            }

            visited.Add(visitKey);

            var rawTargets = new List<(string Raw, CallerRelationKind Relation)>(inlined.Callers.Count + 1);
            foreach (var rawCaller in inlined.Callers)
            {
                if (!string.IsNullOrWhiteSpace(rawCaller))
                {
                    rawTargets.Add((rawCaller.Trim(), CallerRelationKind.InlinedCaller));
                }
            }

            if (!string.IsNullOrWhiteSpace(inlined.ForwardsTo))
            {
                rawTargets.Add((inlined.ForwardsTo.Trim(), CallerRelationKind.ForwardsTo));
            }

            if (rawTargets.Count == 0)
            {
                results.Add(hop);
                continue;
            }

            var childResolutions = new List<InspectedCallerResolution>(rawTargets.Count);
            foreach (var (rawTarget, relation) in rawTargets)
            {
                if (methodNodesRemaining <= 0 || reportNodesRemaining <= 0)
                {
                    methodBudgetTripped = true;
                    if (reportNodesRemaining <= 0)
                    {
                        reportBudgetTripped = true;
                    }

                    break;
                }

                methodNodesRemaining--;
                reportNodesRemaining--;
                childResolutions.Add(ResolveOneHopTarget(rawTarget, relation, universe));
            }

            if (childResolutions.Count == 0)
            {
                results.Add(hop);
                continue;
            }

            var expandedChildren = ExpandCallerList(
                childResolutions,
                currentDepth: currentDepth + 1,
                maxDepth: maxDepth,
                universe: universe,
                visited: visited,
                methodNodesRemaining: ref methodNodesRemaining,
                reportNodesRemaining: ref reportNodesRemaining,
                methodBudgetTripped: ref methodBudgetTripped,
                reportBudgetTripped: ref reportBudgetTripped);

            var updatedCandidate = cand with { Callers = expandedChildren };
            results.Add(hop with { Candidates = [updatedCandidate] });
        }

        return results;
    }

    private static bool TryParseHexMetadataToken(string tokenHex, out int token)
    {
        token = 0;
        if (string.IsNullOrWhiteSpace(tokenHex))
        {
            return false;
        }

        var span = tokenHex.AsSpan().Trim();
        if (span.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            span = span[2..];
        }

        return int.TryParse(span, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out token);
    }

    private static bool IsIl2CppPlumbingFieldName(string fieldName) =>
        fieldName.StartsWith("NativeFieldInfoPtr_", StringComparison.Ordinal) ||
        fieldName.StartsWith("NativeFieldOffset_", StringComparison.Ordinal) ||
        fieldName.StartsWith("NativeMethodInfoPtr_", StringComparison.Ordinal) ||
        fieldName.StartsWith("NativeInterfaceMethodInfoPtr_", StringComparison.Ordinal) ||
        fieldName.StartsWith("NativeDirectCallPtr_", StringComparison.Ordinal);

    private static InspectedTypeInfo BuildInspectedTypeInfo(
        IndexedType type,
        InteropAssemblyIndex definingAsm,
        InteropUniverse universe)
    {
        var tier = universe.GetAssemblyTier(definingAsm.ShortAssemblyName) ?? AssemblyOriginTier.Interop;
        var baseChain = BuildBaseChain(type, universe, out var inheritsIl2CppValueType);
        var interfaces = type.Interfaces.Select(static i => i.ToDisplayString()).ToArray();
        var isIl2CppObj = universe.IsIl2CppObjectType(type);
        var isClrStruct = type.BaseType?.FullName == "System.ValueType";
        var typeKind = ClassifyTypeKind(type);

        var isNonBlittableValueTypeBox =
            inheritsIl2CppValueType &&
            !baseChain.Contains("Il2CppSystem.Enum") &&
            type.FullName is not ("Il2CppSystem.ValueType" or "Il2CppSystem.Enum") &&
            !type.FullName.StartsWith("Il2CppSystem.Nullable`1", StringComparison.Ordinal);

        var hasClone = type.FindMethods("Clone").Count > 0;
        var tokenHex = string.Create(CultureInfo.InvariantCulture, $"0x{MetadataTokens.GetToken(type.Handle):X8}");

        return new InspectedTypeInfo(
            AssemblyName: definingAsm.ShortAssemblyName,
            AssemblyPath: ReportFormatter.NormalizeSlashPath(definingAsm.FilePath),
            OriginTier: tier,
            IsReferenceAssembly: definingAsm.IsReferenceAssembly,
            FullName: type.FullName,
            MetadataToken: tokenHex,
            TypeKind: typeKind,
            IsAbstract: type.IsAbstract,
            IsSealed: type.IsSealed,
            GenericArity: type.GenericArity,
            ObfuscatedName: type.ObfuscatedName,
            BaseChain: baseChain,
            Interfaces: interfaces,
            IsIl2CppObjectBase: isIl2CppObj,
            IsNonBlittableValueTypeBox: isNonBlittableValueTypeBox,
            IsBlittableClrValueType: isClrStruct,
            HasCloneMethod: hasClone,
            FieldCount: type.FieldCount,
            PropertyCount: type.PropertyCount,
            MethodCount: type.AllMethods.Count);
    }

    private static List<string> BuildBaseChain(
        IndexedType startType,
        InteropUniverse universe,
        out bool inheritsIl2CppValueType)
    {
        inheritsIl2CppValueType = false;
        var chain = new List<string>();
        var currentSig = startType.BaseType;
        var depth = 0;

        while (currentSig is not null && depth++ < MaxHierarchyDepth)
        {
            chain.Add(currentSig.ToDisplayString());
            if (currentSig.FullName == "Il2CppSystem.ValueType")
            {
                inheritsIl2CppValueType = true;
            }

            if (currentSig.FullName == "System.Object")
            {
                break;
            }

            var resolvedBase = universe.ResolveType(currentSig.AssemblyName, currentSig.FullName, out _);
            if (resolvedBase is null)
            {
                // Append standard root tail when BCL/Il2CppInterop base assembly is omitted in minimal test fixtures
                if (currentSig.FullName == "Il2CppSystem.ValueType")
                {
                    chain.Add("Il2CppSystem.Object");
                    chain.Add("Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase");
                    chain.Add("System.Object");
                }
                else if (currentSig.FullName == "Il2CppSystem.Object")
                {
                    chain.Add("Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase");
                    chain.Add("System.Object");
                }
                else if (currentSig.FullName == "Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase")
                {
                    chain.Add("System.Object");
                }

                break;
            }

            currentSig = resolvedBase.BaseType?.Substitute(currentSig.GenericArguments, null);
        }

        return chain;
    }

    private static InspectedMethodInfo BuildInspectedMethodInfo(
        IndexedMethod method,
        IndexedType declaringType,
        InteropAssemblyIndex definingAsm,
        InteropUniverse universe,
        bool resolveOneHopCallers)
    {
        var core = EvaluateMethodCore(method, declaringType, definingAsm, universe);
        var notes = BuildPatchNotes(method, declaringType, definingAsm, universe, core);

        IReadOnlyList<InspectedCallerResolution> oneHopCallers = [];
        if (resolveOneHopCallers && method.InlinedInto is { } inlined)
        {
            var resolutions = new List<InspectedCallerResolution>(inlined.Callers.Count + 1);
            foreach (var rawCaller in inlined.Callers)
            {
                if (!string.IsNullOrWhiteSpace(rawCaller))
                {
                    resolutions.Add(ResolveOneHopTarget(rawCaller.Trim(), CallerRelationKind.InlinedCaller, universe));
                }
            }

            if (!string.IsNullOrWhiteSpace(inlined.ForwardsTo))
            {
                resolutions.Add(ResolveOneHopTarget(inlined.ForwardsTo.Trim(), CallerRelationKind.ForwardsTo, universe));
            }

            oneHopCallers = resolutions;
        }

        InspectedInlinedIntoInfo? inlinedModel = method.InlinedInto is { } rawInlined
            ? new InspectedInlinedIntoInfo(
                Count: rawInlined.Count,
                DirectCalls: rawInlined.DirectCalls,
                Callers: rawInlined.Callers,
                ForwardsTo: rawInlined.ForwardsTo)
            : null;

        return new InspectedMethodInfo(
            Name: method.Name,
            Signature: core.Signature,
            MetadataToken: core.TokenHex,
            ObfuscatedName: method.ObfuscatedName,
            IsStatic: method.IsStatic,
            IsVirtual: method.IsVirtual,
            IsAbstract: method.IsAbstract,
            IsConstructor: method.IsConstructor,
            GenericArity: method.GenericArity,
            BackingKind: core.BackingKind,
            HasNegativeOverloadPriority: method.HasNegativeOverloadPriority,
            CallerCount: method.CallerCount,
            InlinedInto: inlinedModel,
            NativeBody: core.NativeBody,
            IsInlined: core.IsInlined,
            IsSharedNativeBody: core.IsSharedNativeBody,
            IsGenericSharedBody: core.IsGenericSharedBody,
            Verdict: core.Verdict,
            PatchNotes: notes,
            OneHopCallers: oneHopCallers,
            OverloadResolutionPriority: method.OverloadResolutionPriority);
    }

    private sealed record MethodEvaluationCore(
        string Signature,
        string TokenHex,
        Il2CppBackingKind BackingKind,
        bool IsIl2CppTarget,
        InspectedNativeBodyInfo NativeBody,
        bool IsInlined,
        bool IsSharedNativeBody,
        bool IsGenericSharedBody,
        PatchabilityVerdict Verdict);

    private static MethodEvaluationCore EvaluateMethodCore(
        IndexedMethod method,
        IndexedType declaringType,
        InteropAssemblyIndex definingAsm,
        InteropUniverse universe)
    {
        var backingKind = definingAsm.GetBackingKind(method);
        var isIl2CppTarget =
            universe.GetAssemblyTier(definingAsm.ShortAssemblyName) == AssemblyOriginTier.Interop ||
            universe.IsIl2CppObjectType(declaringType) ||
            backingKind is Il2CppBackingKind.NativeMethod
                or Il2CppBackingKind.NativeInterfaceMethod
                or Il2CppBackingKind.FieldAccessor;

        long rva = 0;
        var hasRva = universe.MethodAddressDb is { } db &&
                     db.TryGetRva(definingAsm.ShortAssemblyName, method.MetadataToken, out rva) &&
                     rva > 0;
        var sharedCount = hasRva ? universe.MethodAddressDb!.GetSharedCount(rva) : 0;

        IReadOnlyList<string> sharers = [];
        if (hasRva && sharedCount > 1)
        {
            sharers = universe.MethodAddressDb!
                .GetSharers(rva, maxResults: MaxDisplaySharers)
                .Select(universe.FormatSharerDescription)
                .ToArray();
        }

        var guardStatus = EvaluateSharedBodyGuard(universe, definingAsm, declaringType, method, rva, sharedCount);
        bool? hasPdata = hasRva && universe.PdataIndex.IsAvailable
            ? universe.PdataIndex.Contains(rva)
            : null;

        var isPdataInlinedLeaf =
            method.InlinedInto is null &&
            !method.IsConstructor &&
            !method.IsVirtual &&
            !method.IsAbstract &&
            method.CallerCount == 0 &&
            !IsUnityEngineMessage(method, universe) &&
            hasPdata == false;

        var isInlined = IsMethodInlined(method, universe, isPdataInlinedLeaf);
        var isSharedNativeBody = isIl2CppTarget && sharedCount > 1;
        var isGenericSharedBody = isIl2CppTarget &&
                                  (method.IsGenericMethod ||
                                   (declaringType.GenericArity > 0 &&
                                    declaringType.GenericParamIsValueTypeConstrained.Any(static isStruct => !isStruct)));

        var isSyntheticOverload = IsSyntheticOverloadPriority(universe, declaringType, method);
        var isSyntheticPointerCtor = IsSyntheticPointerConstructor(universe, declaringType, method);

        PatchabilityVerdict verdict;
        if (isSyntheticOverload || isSyntheticPointerCtor)
        {
            verdict = PatchabilityVerdict.UnpatchableSyntheticOverload;
        }
        else if (backingKind == Il2CppBackingKind.FieldAccessor)
        {
            verdict = PatchabilityVerdict.UnpatchableFieldAccessor;
        }
        else if (method.IsAbstract || (!definingAsm.IsReferenceAssembly && method.RelativeVirtualAddress <= 0))
        {
            verdict = PatchabilityVerdict.UnpatchableAbstractOrNoBody;
        }
        else if (isInlined)
        {
            verdict = PatchabilityVerdict.InlinedByCallers;
        }
        else if (isGenericSharedBody)
        {
            verdict = PatchabilityVerdict.GenericSharedBody;
        }
        else if (isSharedNativeBody)
        {
            verdict = PatchabilityVerdict.SharedNativeBody;
        }
        else if (definingAsm.IsReferenceAssembly)
        {
            verdict = PatchabilityVerdict.ReferenceStubUnknown;
        }
        else if (!isIl2CppTarget || backingKind == Il2CppBackingKind.ManagedOrUnstripped)
        {
            verdict = PatchabilityVerdict.ManagedWrapperOrUnstripped;
        }
        else
        {
            verdict = PatchabilityVerdict.Patchable;
        }

        var rvaHex = hasRva ? string.Create(CultureInfo.InvariantCulture, $"0x{rva:X}") : null;
        var nativeBody = new InspectedNativeBodyInfo(
            Rva: rvaHex,
            SharedRvaCount: sharedCount,
            Sharers: sharers,
            SharedBodyGuard: guardStatus,
            HasPdataUnwindEntry: hasPdata,
            IsPdataInlinedLeaf: isPdataInlinedLeaf);

        var tokenHex = string.Create(CultureInfo.InvariantCulture, $"0x{method.MetadataToken:X8}");
        var signature = FormatMethodSignature(method);

        return new MethodEvaluationCore(
            Signature: signature,
            TokenHex: tokenHex,
            BackingKind: backingKind,
            IsIl2CppTarget: isIl2CppTarget,
            NativeBody: nativeBody,
            IsInlined: isInlined,
            IsSharedNativeBody: isSharedNativeBody,
            IsGenericSharedBody: isGenericSharedBody,
            Verdict: verdict);
    }

    internal static bool IsGeneratedWrapperType(InteropUniverse universe, IndexedType type) =>
        universe.GetAssemblyTier(type.Assembly.ShortAssemblyName) == AssemblyOriginTier.Interop ||
        type.HasField("NativeClassPtr") ||
        type.ObfuscatedName is not null;

    internal static bool IsSyntheticOverloadPriority(
        InteropUniverse universe,
        IndexedType declaringType,
        IndexedMethod method) =>
        method.HasNonZeroOverloadPriority && IsGeneratedWrapperType(universe, declaringType);

    internal static bool IsSyntheticPointerConstructor(
        InteropUniverse universe,
        IndexedType declaringType,
        IndexedMethod method)
    {
        if (!string.Equals(method.Name, ".ctor", StringComparison.Ordinal) ||
            method.IsStatic ||
            method.Parameters.Count != 1 ||
            !string.Equals(method.Parameters[0].Type.FullName, "System.IntPtr", StringComparison.Ordinal))
        {
            return false;
        }

        if (string.Equals(declaringType.FullName, "Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase", StringComparison.Ordinal))
        {
            return false;
        }

        return IsGeneratedWrapperType(universe, declaringType) && universe.IsIl2CppObjectType(declaringType);
    }

    private static List<string> BuildPatchNotes(
        IndexedMethod method,
        IndexedType declaringType,
        InteropAssemblyIndex definingAsm,
        InteropUniverse universe,
        MethodEvaluationCore core)
    {
        var notes = new List<string>();

        if (IsSyntheticOverloadPriority(universe, declaringType, method))
        {
            var prio = method.OverloadResolutionPriority!.Value;
            notes.Add(string.Create(
                CultureInfo.InvariantCulture,
                $"Synthetic [OverloadResolutionPriority({prio})] managed-argument adapter (SPTIL007); native C++ calls bypass detours on this overload. Target the native IL2CPP overload instead."));
        }

        if (IsSyntheticPointerConstructor(universe, declaringType, method))
        {
            notes.Add("Synthetic Il2CppInterop T(IntPtr) pointer wrapper constructor with no native body (SPTIL007); native construction bypasses detours on it. Target a real native constructor overload instead.");
        }

        if (core.BackingKind == Il2CppBackingKind.FieldAccessor)
        {
            notes.Add("Generated IL2CPP field property accessor (NativeFieldInfoPtr_*/NativeFieldOffset_*) with no native function body (SPTIL007); patch methods reading or writing the field instead.");
        }

        if (method.IsAbstract || (!definingAsm.IsReferenceAssembly && method.RelativeVirtualAddress <= 0))
        {
            notes.Add("Abstract or extern declaration with no method body; patch concrete implementing types instead.");
        }

        if (method.InlinedInto is { } inlined)
        {
            if (inlined.Count > 0)
            {
                string directMsg;
                if (inlined.DirectCalls > 0)
                {
                    directMsg = $"{inlined.DirectCalls} direct native call(s) remain";
                }
                else if (!method.IsConstructor && PatchSafetyAnalyzer.IsUnityEngineMessage(method, universe))
                {
                    directMsg = "0 direct native calls; Unity message dispatch may still invoke it";
                }
                else if (method.IsVirtual)
                {
                    directMsg = "0 direct native calls; virtual/interface dispatch may still invoke it";
                }
                else
                {
                    directMsg = "0 direct native calls";
                }
                notes.Add($"AOT-inlined into {inlined.Count} native caller(s) ({directMsg}; SPTIL008). Inspect 1-hop callers below for safe detour targets.");
            }
            else if (core.IsInlined)
            {
                if (!string.IsNullOrWhiteSpace(inlined.ForwardsTo))
                {
                    var trimmedFwd = inlined.ForwardsTo.Trim();
                    notes.Add(PatchSafetyAnalyzer.IsGlobalEngineOrBclMethodTarget(trimmedFwd)
                        ? $"Small forwarding stub with 0 direct calls forwarding to global engine/BCL method '{trimmedFwd}' (SPTIL008); patch EFT/game callers instead of hooking global engine primitives."
                        : $"Small forwarding stub with 0 direct calls forwarding to '{trimmedFwd}' (SPTIL008); patch '{trimmedFwd}' or EFT callers instead.");
                }
                else
                {
                    notes.Add("Small method with 0 direct native calls (SPTIL008); native callers most likely inlined it.");
                }
            }
        }
        else if (core.NativeBody.IsPdataInlinedLeaf)
        {
            notes.Add($"Zero-caller leaf function with no GameAssembly.dll .pdata unwind entry at {core.NativeBody.Rva} (SPTIL008); native callers most likely inlined it.");
        }

        if (core.IsGenericSharedBody)
        {
            notes.Add(method.IsGenericMethod
                ? "Generic method shares one compiled IL2CPP native body across reference-type instantiations (SPTIL009); detours intercept all reference-type calls."
                : $"Declared on generic type '{declaringType.FullName}' with reference-type parameter(s), sharing one IL2CPP native body across reference-type instantiations (SPTIL009).");
        }

        if (core.IsSharedNativeBody)
        {
            var guardDetail = core.NativeBody.SharedBodyGuard switch
            {
                SharedBodyGuardStatus.Win64SlotGuarded =>
                    "Il2CppInterop 1.6.16+ SharedBodyGuard checks disjoint Win64 reference-class register slots at runtime, though patching an unshared caller avoids shared-trampoline overhead.",
                SharedBodyGuardStatus.PartiallyCheckable =>
                    "SharedBodyGuard has checkable class slot(s) but cannot distinguish all sharers (assignable class/interface slots or unverified sharers); detours may still fire on sibling calls.",
                _ =>
                    "Unguarded by SharedBodyGuard (no distinct non-generic reference-class register slot survives across sharers); detours will fire on unrelated methods and risk type-confusion crashes.",
            };
            notes.Add($"Shares native RVA {core.NativeBody.Rva} with {core.NativeBody.SharedRvaCount - 1} other method(s) (SHARED_NATIVE_BODY). {guardDetail}");
        }

        if (core.BackingKind == Il2CppBackingKind.NativeInterfaceMethod)
        {
            notes.Add(core.IsSharedNativeBody && core.NativeBody.SharedBodyGuard == SharedBodyGuardStatus.Unguarded
                ? "Calls through NativeInterfaceMethodInfoPtr_* (Il2CppInterop VTableDetour); Il2CppInterop 1.6.30+ refuses to detour unguarded shared-body interface methods to prevent cross-type corruption — patch a concrete implementing method or unshared caller instead."
                : "Calls through NativeInterfaceMethodInfoPtr_*; Il2CppInterop 1.6.30+ hooks interface methods via per-class VTableDetour (and refuses unguarded shared native bodies).");
        }

        if (core.Verdict == PatchabilityVerdict.ManagedWrapperOrUnstripped &&
            IsGeneratedWrapperType(universe, declaringType) &&
            !method.IsConstructor)
        {
            notes.Add("Managed/unstripped wrapper with no native IL2CPP body; Harmony detours only run for managed plugin calls and are bypassed by native C++ game callers.");
        }

        if (definingAsm.IsReferenceAssembly)
        {
            notes.Add("Loaded from reference-only stub assembly (no IL bodies, MethodAddressToToken.db, or GameAssembly.dll .pdata); pass a full SPT 5.0 install directory for complete native verification.");
        }
        else if (core.Verdict == PatchabilityVerdict.Patchable && (!universe.Capabilities.MethodAddressDbLoaded || !universe.Capabilities.PdataLoaded))
        {
            notes.Add("Native RVA or GameAssembly.dll .pdata map was not loaded; shared-RVA and unmarked leaf-inlining checks were skipped.");
        }

        return notes;
    }

    internal static bool TryResolveExactSingleCaller(
        InteropUniverse universe,
        string rawDescription,
        out string definingAssemblyName,
        out int metadataToken)
    {
        definingAssemblyName = string.Empty;
        metadataToken = 0;

        if (string.IsNullOrWhiteSpace(rawDescription) ||
            TryParseNativeSubroutineRva(rawDescription, out _))
        {
            return false;
        }

        if (!TrySplitTrailingParameterList(rawDescription, out var memberPrefix, out var rawParams))
        {
            return false;
        }

        var paramTokens = SplitBracketAwareParameters(rawParams);
        if (!TryResolveTypeAndMemberPrefix(universe, assemblyHint: null, memberPrefix, out var declType, out var defAsm, out var methodName) ||
            declType is null ||
            defAsm is null)
        {
            return false;
        }

        var matched = FindMatchingMemberMethods(declType, methodName, includePropertyFallback: false)
            .Where(m => MatchesParameterList(m.Parameters, paramTokens))
            .ToList();

        if (matched.Count > 1 && matched.Any(m => !IsSyntheticOverloadPriority(universe, declType, m)))
        {
            matched = matched.Where(m => !IsSyntheticOverloadPriority(universe, declType, m)).ToList();
        }

        if (matched.Count != 1)
        {
            return false;
        }

        definingAssemblyName = defAsm.ShortAssemblyName;
        metadataToken = matched[0].MetadataToken;
        return true;
    }

    private static InspectedCallerResolution ResolveOneHopTarget(
        string rawDescription,
        CallerRelationKind relation,
        InteropUniverse universe)
    {
        var isGlobalEngine = PatchSafetyAnalyzer.IsGlobalEngineOrBclMethodTarget(rawDescription);

        // (a) Unmapped native function: sub_<HEX> (no parentheses)
        if (TryParseNativeSubroutineRva(rawDescription, out var subRva))
        {
            var rvaHex = string.Create(CultureInfo.InvariantCulture, $"0x{subRva:X}");
            return new InspectedCallerResolution(
                RawDescription: rawDescription,
                Relation: relation,
                Status: CallerResolutionStatus.NativeSubroutine,
                AmbiguousOverload: false,
                IsGlobalEngineOrBcl: false,
                NativeRva: rvaHex,
                Candidates: [],
                Notes: "Unmapped native C++ function in GameAssembly.dll (no generated Il2CppInterop wrapper method to detour via Harmony).");
        }

        // Expect DeclaringType.MethodName(Param1, Param2, ...)
        if (!TrySplitTrailingParameterList(rawDescription, out var memberPrefix, out var rawParams))
        {
            return new InspectedCallerResolution(
                RawDescription: rawDescription,
                Relation: relation,
                Status: CallerResolutionStatus.Unresolved,
                AmbiguousOverload: false,
                IsGlobalEngineOrBcl: isGlobalEngine,
                NativeRva: null,
                Candidates: [],
                Notes: $"Caller string '{rawDescription}' does not match PassSptInlineMarks 'Type.Method(Params)' or 'sub_<HEX>' format.");
        }

        var paramTokens = SplitBracketAwareParameters(rawParams);
        if (!TryResolveTypeAndMemberPrefix(universe, assemblyHint: null, memberPrefix, out var declType, out var defAsm, out var methodName) ||
            declType is null ||
            defAsm is null)
        {
            return new InspectedCallerResolution(
                RawDescription: rawDescription,
                Relation: relation,
                Status: CallerResolutionStatus.Unresolved,
                AmbiguousOverload: false,
                IsGlobalEngineOrBcl: isGlobalEngine,
                NativeRva: null,
                Candidates: [],
                Notes: $"Could not resolve declaring type or member for '{memberPrefix}' in loaded SPT 5.0 assemblies.");
        }

        var byName = FindMatchingMemberMethods(declType, methodName, includePropertyFallback: false);
        var matched = byName
            .Where(m => MatchesParameterList(m.Parameters, paramTokens))
            .ToList();

        // PassSptInlineMarks disassembles native GameAssembly.dll bodies only; never let a synthetic
        // [OverloadResolutionPriority(N)] managed adapter create false ambiguity against its native twin.
        if (matched.Count > 1 && matched.Any(m => !IsSyntheticOverloadPriority(universe, declType, m)))
        {
            matched = matched.Where(m => !IsSyntheticOverloadPriority(universe, declType, m)).ToList();
        }

        if (matched.Count == 0)
        {
            return new InspectedCallerResolution(
                RawDescription: rawDescription,
                Relation: relation,
                Status: CallerResolutionStatus.Unresolved,
                AmbiguousOverload: false,
                IsGlobalEngineOrBcl: isGlobalEngine,
                NativeRva: null,
                Candidates: [],
                Notes: $"Type '{declType.FullName}' was found in '{defAsm.ShortAssemblyName}', but no overload matched '{methodName}({rawParams})'.");
        }

        var candidateModels = matched
            .Select(m => BuildCallerCandidate(m, declType, defAsm, universe))
            .ToArray();

        if (candidateModels.Length > 1)
        {
            return new InspectedCallerResolution(
                RawDescription: rawDescription,
                Relation: relation,
                Status: CallerResolutionStatus.AmbiguousOverload,
                AmbiguousOverload: true,
                IsGlobalEngineOrBcl: isGlobalEngine,
                NativeRva: null,
                Candidates: candidateModels,
                Notes: $"Unqualified short parameter names in '{rawDescription}' matched {candidateModels.Length} overloads on '{declType.FullName}'.");
        }

        var single = candidateModels[0];
        var singleNotes = new List<string>();
        if (isGlobalEngine)
        {
            singleNotes.Add("Global Unity/BCL method; avoid hooking directly as it runs across unrelated game systems.");
        }

        if (single.IsInlined)
        {
            singleNotes.Add("Transitively AOT-inlined into its own callers; run 'inspect' on this caller to hop higher.");
        }

        if (single.IsSharedNativeBody)
        {
            singleNotes.Add($"Shares native RVA {single.NativeRva} with {single.SharedRvaCount - 1} other method(s) (SharedBodyGuard={single.SharedBodyGuard}).");
        }

        if (single.IsGenericSharedBody)
        {
            singleNotes.Add("Generic shared native body across reference-type instantiations.");
        }

        return new InspectedCallerResolution(
            RawDescription: rawDescription,
            Relation: relation,
            Status: CallerResolutionStatus.Resolved,
            AmbiguousOverload: false,
            IsGlobalEngineOrBcl: isGlobalEngine,
            NativeRva: single.NativeRva,
            Candidates: candidateModels,
            Notes: string.Join(' ', singleNotes));
    }

    private static InspectedCallerCandidate BuildCallerCandidate(
        IndexedMethod method,
        IndexedType declaringType,
        InteropAssemblyIndex definingAsm,
        InteropUniverse universe)
    {
        var core = EvaluateMethodCore(method, declaringType, definingAsm, universe);
        return new InspectedCallerCandidate(
            AssemblyName: definingAsm.ShortAssemblyName,
            DeclaringType: declaringType.FullName,
            MethodName: method.Name,
            Signature: core.Signature,
            MetadataToken: core.TokenHex,
            BackingKind: core.BackingKind,
            NativeRva: core.NativeBody.Rva,
            SharedRvaCount: core.NativeBody.SharedRvaCount,
            SharedBodyGuard: core.NativeBody.SharedBodyGuard,
            CallerCount: method.CallerCount,
            IsInlined: core.IsInlined,
            InlinedCallerCount: method.InlinedInto?.Count ?? 0,
            DirectCalls: method.InlinedInto?.DirectCalls,
            IsPdataInlinedLeaf: core.NativeBody.IsPdataInlinedLeaf,
            IsSharedNativeBody: core.IsSharedNativeBody,
            IsGenericSharedBody: core.IsGenericSharedBody,
            Verdict: core.Verdict);
    }

    private static bool TryParseNativeSubroutineRva(string raw, out long rva)
    {
        rva = 0;
        if (!raw.StartsWith("sub_", StringComparison.OrdinalIgnoreCase) || raw.Length <= 4)
        {
            return false;
        }

        var hexPart = raw.AsSpan(4);
        foreach (var ch in hexPart)
        {
            if (!char.IsAsciiHexDigit(ch))
            {
                return false;
            }
        }

        return long.TryParse(hexPart, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out rva) && rva >= 0;
    }

    private static void NormalizeQueryPrefix(
        string trimmedQuery,
        out string? assemblyHint,
        out string symbolBody)
    {
        assemblyHint = null;
        var rest = trimmedQuery;
        var strippedAt = false;

        // 1. Strip .NET stack-trace frame prefix ('at ') and trailing source location (' in <file>:line N')
        if (rest.StartsWith("at ", StringComparison.Ordinal))
        {
            strippedAt = true;
            rest = rest[3..].Trim();
            rest = StripTrailingStackTraceFileLocation(rest);
        }

        // 2. Bail out early on file paths to preserve actionable file-path hints in BuildNotFoundReport
        if (!strippedAt && LooksLikeFilePath(trimmedQuery))
        {
            symbolBody = trimmedQuery;
            return;
        }

        // 3. Extract optional [AssemblyName] prefix
        TryExtractAssemblyHint(ref rest, ref assemblyHint);

        // 4. Strip Rider / XML doc-ID member prefixes (M:, T:, P:, F:)
        if (rest.Length > 2 && rest[1] == ':' && rest[0] is 'M' or 'T' or 'P' or 'F')
        {
            rest = rest[2..].Trim();
            TryExtractAssemblyHint(ref rest, ref assemblyHint);
        }

        // 5. Split trailing parameter list so normalization operates strictly before '('
        var hasParams = TrySplitTrailingParameterList(rest, out var head, out var rawParams);
        if (!hasParams)
        {
            head = rest;
        }

        // 6. Strip leading C# modifiers and return types strictly outside '<...>' / '[...]'
        head = StripLeadingModifiersAndReturnType(head);
        TryExtractAssemblyHint(ref head, ref assemblyHint);

        const string globalPrefix = "global::";
        if (head.StartsWith(globalPrefix, StringComparison.Ordinal))
        {
            head = head[globalPrefix.Length..];
        }

        // 7. Normalize Rider constructor markers, C++ '::', Harmony single ':', and dnSpy '/' nested separators
        head = head
            .Replace(".#ctor", "..ctor", StringComparison.Ordinal)
            .Replace(".#cctor", "..cctor", StringComparison.Ordinal)
            .Replace("::", ".", StringComparison.Ordinal)
            .Replace(':', '.')
            .Replace('/', '+')
            .Trim();

        symbolBody = hasParams ? $"{head}({rawParams})" : head;
    }

    private static bool LooksLikeFilePath(string query)
    {
        if (query.Contains('\\', StringComparison.Ordinal))
        {
            return true;
        }

        if (query.Length >= 3 &&
            char.IsAsciiLetter(query[0]) &&
            query[1] == ':' &&
            (query[2] == '\\' || query[2] == '/'))
        {
            return true;
        }

        return query.StartsWith("./", StringComparison.Ordinal) ||
               query.StartsWith("../", StringComparison.Ordinal) ||
               query.StartsWith('/') ||
               query.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ||
               query.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) ||
               query.EndsWith(".sln", StringComparison.OrdinalIgnoreCase) ||
               query.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase);
    }

    private static string StripTrailingStackTraceFileLocation(string text)
    {
        var lastCloseParen = text.LastIndexOf(')');
        if (lastCloseParen < 0 || lastCloseParen >= text.Length - 1)
        {
            return text;
        }

        var tail = text[(lastCloseParen + 1)..];
        if (tail.StartsWith(" in ", StringComparison.Ordinal))
        {
            return text[..(lastCloseParen + 1)].Trim();
        }

        return text;
    }

    private static void TryExtractAssemblyHint(ref string rest, ref string? assemblyHint)
    {
        if (assemblyHint is not null || !rest.StartsWith('['))
        {
            return;
        }

        var closeBracket = rest.IndexOf(']');
        if (closeBracket > 1 && closeBracket < rest.Length - 1)
        {
            assemblyHint = rest[1..closeBracket].Trim();
            rest = rest[(closeBracket + 1)..].Trim();
        }
    }

    private static string StripLeadingModifiersAndReturnType(string head)
    {
        var tokens = SplitWhitespaceOutsideBrackets(head);
        if (tokens.Count <= 1)
        {
            return head.Trim();
        }

        var idx = 0;
        while (idx < tokens.Count - 1 && CSharpQueryLeadingModifiers.Contains(tokens[idx]))
        {
            idx++;
        }

        var sawTypeKeyword = false;
        while (idx < tokens.Count - 1 && CSharpTypeDeclarationKeywords.Contains(tokens[idx]))
        {
            sawTypeKeyword = true;
            idx++;
        }

        // Type declaration headers ('public sealed class EFT.Derived : EFT.Base') take the declared type token immediately after the keyword
        if (sawTypeKeyword)
        {
            return tokens[idx].TrimEnd(':', ';');
        }

        if (idx < tokens.Count - 1 && string.Equals(tokens[idx], "delegate", StringComparison.Ordinal))
        {
            idx++;
            while (idx < tokens.Count - 1 && CSharpQueryLeadingModifiers.Contains(tokens[idx]))
            {
                idx++;
            }
        }

        // Truncate before C# body/inheritance/constraint clauses (':', '=>', '=', '{', 'where')
        var end = idx + 1;
        while (end < tokens.Count)
        {
            var tok = tokens[end];
            if (tok is ":" or "=>" or "=" or "{" or "where" ||
                tok.StartsWith("=>", StringComparison.Ordinal) ||
                tok.StartsWith('{'))
            {
                break;
            }

            end++;
        }

        return tokens[end - 1].TrimEnd(':', ';');
    }

    private static List<string> SplitWhitespaceOutsideBrackets(string input)
    {
        var tokens = new List<string>();
        var angleDepth = 0;
        var squareDepth = 0;
        var tokenStart = -1;

        for (var i = 0; i < input.Length; i++)
        {
            var ch = input[i];
            if (ch == '<')
            {
                angleDepth++;
            }
            else if (ch == '>' && angleDepth > 0)
            {
                angleDepth--;
            }
            else if (ch == '[')
            {
                squareDepth++;
            }
            else if (ch == ']' && squareDepth > 0)
            {
                squareDepth--;
            }

            if (char.IsWhiteSpace(ch) && angleDepth == 0 && squareDepth == 0)
            {
                if (tokenStart >= 0)
                {
                    tokens.Add(input[tokenStart..i]);
                    tokenStart = -1;
                }
            }
            else if (tokenStart < 0)
            {
                tokenStart = i;
            }
        }

        if (tokenStart >= 0)
        {
            tokens.Add(input[tokenStart..]);
        }

        return tokens;
    }

    private static bool TrySplitTrailingParameterList(
        string input,
        out string memberPrefix,
        out string rawParams)
    {
        memberPrefix = string.Empty;
        rawParams = string.Empty;

        if (!input.EndsWith(')'))
        {
            return false;
        }

        var depth = 0;
        for (var i = input.Length - 1; i >= 0; i--)
        {
            var ch = input[i];
            if (ch == ')')
            {
                depth++;
            }
            else if (ch == '(')
            {
                depth--;
                if (depth == 0)
                {
                    if (i <= 0)
                    {
                        return false;
                    }

                    memberPrefix = input[..i].Trim();
                    rawParams = input[(i + 1)..^1].Trim();
                    return memberPrefix.Length > 0;
                }
            }
        }

        return false;
    }

    internal static IReadOnlyList<string> SplitBracketAwareParameters(string rawParams)
    {
        if (string.IsNullOrWhiteSpace(rawParams))
        {
            return [];
        }

        var results = new List<string>();
        var angleDepth = 0;
        var squareDepth = 0;
        var parenDepth = 0;
        var segmentStart = 0;

        for (var i = 0; i < rawParams.Length; i++)
        {
            switch (rawParams[i])
            {
                case '<':
                    angleDepth++;
                    break;
                case '>':
                    if (angleDepth > 0)
                    {
                        angleDepth--;
                    }
                    break;
                case '[':
                    squareDepth++;
                    break;
                case ']':
                    if (squareDepth > 0)
                    {
                        squareDepth--;
                    }
                    break;
                case '(':
                    parenDepth++;
                    break;
                case ')':
                    if (parenDepth > 0)
                    {
                        parenDepth--;
                    }
                    break;
                case ',' when angleDepth == 0 && squareDepth == 0 && parenDepth == 0:
                    results.Add(rawParams[segmentStart..i].Trim());
                    segmentStart = i + 1;
                    break;
            }
        }

        results.Add(rawParams[segmentStart..].Trim());
        return results;
    }

    private static bool TryResolveTypeWithFallback(
        InteropUniverse universe,
        string? assemblyHint,
        string candidateTypeName,
        out IndexedType? resolvedType,
        out InteropAssemblyIndex? definingAsm)
    {
        resolvedType = null;
        definingAsm = null;

        if (string.IsNullOrWhiteSpace(candidateTypeName))
        {
            return false;
        }

        var backtickNormalized = TryConvertAngleGenericsToBacktickArity(candidateTypeName);
        var sanitizeSource = backtickNormalized ?? candidateTypeName;
        string? sanitized = sanitizeSource.AsSpan().IndexOfAny('<', '>', '|') >= 0
            ? IndexedType.SanitizeNativeCompilerName(sanitizeSource)
            : null;

        // 1. Direct, angle-to-backtick, and sanitized lookup across InteropUniverse
        foreach (var form in EnumerateDistinctLookupForms(candidateTypeName, backtickNormalized, sanitized))
        {
            resolvedType = universe.ResolveType(assemblyHint, form, out definingAsm);
            if (resolvedType is not null && definingAsm is not null)
            {
                return true;
            }
        }

        // 2. Dot-separated nested types in non-hot/split interop assemblies (whose lazy directory indexes top-level types only):
        //    walk outer dot-prefixes right-to-left to load the defining assembly, then resolve the full nested dot-alias.
        var probe = backtickNormalized ?? candidateTypeName;
        var angleDepth = 0;
        for (var i = probe.Length - 2; i > 0; i--)
        {
            var ch = probe[i];
            if (ch == '>')
            {
                angleDepth++;
            }
            else if (ch == '<' && angleDepth > 0)
            {
                angleDepth--;
            }
            else if (ch == '.' && angleDepth == 0)
            {
                var outerPrefix = probe[..i];
                if (universe.ResolveType(assemblyHint, outerPrefix, out var outerAsm) is not null && outerAsm is not null)
                {
                    foreach (var form in EnumerateDistinctLookupForms(candidateTypeName, backtickNormalized, sanitized))
                    {
                        if (outerAsm.FindType(form) is { } nestedHit)
                        {
                            resolvedType = nestedHit;
                            definingAsm = outerAsm;
                            return true;
                        }
                    }

                    break;
                }
            }
        }

        return false;
    }

    private static IEnumerable<string> EnumerateDistinctLookupForms(
        string primary,
        string? secondary,
        string? tertiary)
    {
        yield return primary;
        if (secondary is not null && !string.Equals(secondary, primary, StringComparison.Ordinal))
        {
            yield return secondary;
        }

        if (tertiary is not null &&
            !string.Equals(tertiary, primary, StringComparison.Ordinal) &&
            !string.Equals(tertiary, secondary, StringComparison.Ordinal))
        {
            yield return tertiary;
        }
    }

    private static string? TryConvertAngleGenericsToBacktickArity(string typeName)
    {
        if (!typeName.Contains('<', StringComparison.Ordinal) || typeName.Contains('`', StringComparison.Ordinal))
        {
            return null;
        }

        var sb = new System.Text.StringBuilder(typeName.Length);
        var convertedAny = false;
        var i = 0;

        while (i < typeName.Length)
        {
            if (typeName[i] == '<' &&
                i > 0 &&
                typeName[i - 1] is not ('.' or '+' or '/'))
            {
                var depth = 1;
                var closeIdx = -1;
                for (var j = i + 1; j < typeName.Length; j++)
                {
                    if (typeName[j] == '<')
                    {
                        depth++;
                    }
                    else if (typeName[j] == '>')
                    {
                        depth--;
                        if (depth == 0)
                        {
                            closeIdx = j;
                            break;
                        }
                    }
                }

                if (closeIdx > i &&
                    (closeIdx == typeName.Length - 1 || typeName[closeIdx + 1] is '.' or '+' or '/'))
                {
                    var inner = typeName[(i + 1)..closeIdx];
                    var arity = string.IsNullOrWhiteSpace(inner) ? 1 : SplitBracketAwareParameters(inner).Count;
                    sb.Append('`');
                    sb.Append(arity.ToString(CultureInfo.InvariantCulture));
                    convertedAny = true;
                    i = closeIdx + 1;
                    continue;
                }
            }

            sb.Append(typeName[i]);
            i++;
        }

        return convertedAny ? sb.ToString() : null;
    }

    private static bool TryResolveTypeAndMemberPrefix(
        InteropUniverse universe,
        string? assemblyHint,
        string prefix,
        out IndexedType? declaringType,
        out InteropAssemblyIndex? definingAssembly,
        out string memberName)
    {
        declaringType = null;
        definingAssembly = null;
        memberName = string.Empty;

        // (b) Explicit constructor double-dot syntax: "Namespace.Type..ctor" or "Namespace.Type..cctor"
        if (prefix.EndsWith("..ctor", StringComparison.Ordinal) && prefix.Length > 6)
        {
            var ctorTypePart = prefix[..^6];
            if (TryResolveTypeWithFallback(universe, assemblyHint, ctorTypePart, out declaringType, out definingAssembly))
            {
                memberName = ".ctor";
                return true;
            }
        }

        if (prefix.EndsWith("..cctor", StringComparison.Ordinal) && prefix.Length > 7)
        {
            var cctorTypePart = prefix[..^7];
            if (TryResolveTypeWithFallback(universe, assemblyHint, cctorTypePart, out declaringType, out definingAssembly))
            {
                memberName = ".cctor";
                return true;
            }
        }

        // Collect all dot positions outside '<...>' angle brackets, scanning right-to-left (longest type prefix first)
        var dotIndices = new List<int>();
        var angleDepth = 0;
        for (var i = 0; i < prefix.Length; i++)
        {
            var ch = prefix[i];
            if (ch == '<')
            {
                angleDepth++;
            }
            else if (ch == '>' && angleDepth > 0)
            {
                angleDepth--;
            }
            else if (ch == '.' && angleDepth == 0 && i > 0 && i < prefix.Length - 1)
            {
                dotIndices.Add(i);
            }
        }

        IndexedType? fallbackLongestType = null;
        InteropAssemblyIndex? fallbackLongestAsm = null;
        string? fallbackMemberName = null;

        for (var idx = dotIndices.Count - 1; idx >= 0; idx--)
        {
            var dotPos = dotIndices[idx];
            var candidateTypePart = prefix[..dotPos];
            var candidateMemberPart = prefix[(dotPos + 1)..];

            if (!TryResolveTypeWithFallback(universe, assemblyHint, candidateTypePart, out var hitType, out var hitAsm) ||
                hitType is null ||
                hitAsm is null)
            {
                continue;
            }

            if (fallbackLongestType is null)
            {
                fallbackLongestType = hitType;
                fallbackLongestAsm = hitAsm;
                fallbackMemberName = candidateMemberPart;
            }

            if (TypeDeclaresAnyMember(hitType, candidateMemberPart))
            {
                declaringType = hitType;
                definingAssembly = hitAsm;
                memberName = candidateMemberPart;
                return true;
            }
        }

        if (fallbackLongestType is not null && fallbackLongestAsm is not null && fallbackMemberName is not null)
        {
            declaringType = fallbackLongestType;
            definingAssembly = fallbackLongestAsm;
            memberName = fallbackMemberName;
            return true;
        }

        return false;
    }

    private static bool TypeDeclaresAnyMember(IndexedType type, string memberName) =>
        FindMatchingMemberMethods(type, memberName, includePropertyFallback: true).Count > 0 ||
        type.HasField(memberName);

    private static IReadOnlyList<IndexedMethod> FindMatchingMemberMethods(
        IndexedType type,
        string memberName,
        bool includePropertyFallback)
    {
        var direct = type.FindMethods(memberName);
        if (direct.Count > 0)
        {
            return direct;
        }

        if (memberName == "ctor")
        {
            var ctors = type.FindMethods(".ctor");
            if (ctors.Count > 0)
            {
                return ctors;
            }
        }
        else if (memberName == "cctor")
        {
            var cctors = type.FindMethods(".cctor");
            if (cctors.Count > 0)
            {
                return cctors;
            }
        }

        if (includePropertyFallback && type.FindProperty(memberName) is { } prop)
        {
            var accessors = new List<IndexedMethod>(2);
            if (prop.Getter is not null)
            {
                accessors.Add(prop.Getter);
            }

            if (prop.Setter is not null)
            {
                accessors.Add(prop.Setter);
            }

            if (accessors.Count > 0)
            {
                return accessors;
            }
        }

        // Sanitized compiler name or [ObfuscatedName] method lookup
        var sanitized = IndexedType.SanitizeNativeCompilerName(memberName);
        if (!string.Equals(sanitized, memberName, StringComparison.Ordinal))
        {
            var sanList = type.FindMethods(sanitized);
            if (sanList.Count > 0)
            {
                return sanList;
            }
        }

        var obfMatches = type.AllMethods
            .Where(m => string.Equals(m.ObfuscatedName, memberName, StringComparison.Ordinal))
            .ToList();
        if (obfMatches.Count > 0)
        {
            return obfMatches;
        }

        // Bare method query matching explicit-interface implementation suffix (e.g. "Track" -> "Dissonance.IDissonancePlayer.Track")
        if (includePropertyFallback && !memberName.Contains('.', StringComparison.Ordinal))
        {
            var suffix = $".{memberName}";
            var explicitMatches = type.AllMethods
                .Where(m => m.Name.EndsWith(suffix, StringComparison.Ordinal))
                .ToList();
            if (explicitMatches.Count > 0)
            {
                return explicitMatches;
            }
        }

        return [];
    }

    private static bool MatchesParameterList(
        IReadOnlyList<MethodParamInfo> actualParams,
        IReadOnlyList<string> expectedTokens)
    {
        if (actualParams.Count != expectedTokens.Count)
        {
            return false;
        }

        for (var i = 0; i < actualParams.Count; i++)
        {
            if (!MatchesTypeToken(actualParams[i].Type, expectedTokens[i]))
            {
                return false;
            }
        }

        return true;
    }

    private static bool MatchesTypeToken(TypeSig sig, string rawToken)
    {
        var token = rawToken.Trim();
        if (token.Length == 0)
        {
            return false;
        }

        // Support human C# parameter prefixes (params/this/ref/out/in) and optional parameter names (e.g. 'Single impulse' from stack traces)
        var isByRefPrefix = false;
        while (true)
        {
            if (token.StartsWith("params ", StringComparison.Ordinal))
            {
                token = token[7..].Trim();
            }
            else if (token.StartsWith("this ", StringComparison.Ordinal))
            {
                token = token[5..].Trim();
            }
            else if (token.StartsWith("ref ", StringComparison.Ordinal))
            {
                token = token[4..].Trim();
                isByRefPrefix = true;
            }
            else if (token.StartsWith("out ", StringComparison.Ordinal))
            {
                token = token[4..].Trim();
                isByRefPrefix = true;
            }
            else if (token.StartsWith("in ", StringComparison.Ordinal))
            {
                token = token[3..].Trim();
                isByRefPrefix = true;
            }
            else
            {
                break;
            }
        }

        var paramParts = SplitWhitespaceOutsideBrackets(token);
        if (paramParts.Count > 1)
        {
            token = paramParts[0];
        }

        if (isByRefPrefix && !token.EndsWith('&'))
        {
            token = $"{token}&";
        }

        // 1. ByRef trailing '&'
        if (token.EndsWith('&'))
        {
            return sig.Kind == TypeSigKind.ByRef &&
                   sig.ElementType is not null &&
                   MatchesTypeToken(sig.ElementType, token[..^1]);
        }

        // 2. Unmanaged pointer trailing '*'
        if (token.EndsWith('*') && !token.StartsWith("delegate*", StringComparison.Ordinal))
        {
            return sig.Kind == TypeSigKind.UnmanagedPointer &&
                   sig.ElementType is not null &&
                   MatchesTypeToken(sig.ElementType, token[..^1]);
        }

        // 3. Array trailing '[...]' (outside angle brackets)
        if (token.EndsWith(']') && TrySplitTrailingArrayRank(token, out var elemToken, out var arrayBracketSuffix))
        {
            return sig.Kind == TypeSigKind.Array &&
                   sig.ElementType is not null &&
                   sig.FullName.EndsWith(arrayBracketSuffix, StringComparison.Ordinal) &&
                   MatchesTypeToken(sig.ElementType, elemToken);
        }

        // 4. Generic method parameter "!!N" or generic type parameter "!N"
        if (token.StartsWith("!!", StringComparison.Ordinal) &&
            int.TryParse(token.AsSpan(2), NumberStyles.Integer, CultureInfo.InvariantCulture, out var methodGenIdx))
        {
            return sig.Kind == TypeSigKind.MethodParameter && sig.GenericParameterIndex == methodGenIdx;
        }

        if (token.StartsWith('!') &&
            int.TryParse(token.AsSpan(1), NumberStyles.Integer, CultureInfo.InvariantCulture, out var typeGenIdx))
        {
            return sig.Kind == TypeSigKind.TypeParameter && sig.GenericParameterIndex == typeGenIdx;
        }

        if (sig.Kind is TypeSigKind.TypeParameter or TypeSigKind.MethodParameter)
        {
            return string.Equals(sig.FullName, token, StringComparison.Ordinal);
        }

        // 5. Generic instantiation: "Func`2<System.Single, System.Single>" or C# "Func<float, float>"
        if (token.EndsWith('>') && TrySplitOuterGenericArguments(token, out var genericBaseToken, out var genericArgTokens))
        {
            if (sig.Kind != TypeSigKind.GenericInstantiation ||
                sig.GenericArguments is null ||
                sig.GenericArguments.Count != genericArgTokens.Count)
            {
                return false;
            }

            if (!MatchesBaseTypeName(sig.FullName, genericBaseToken))
            {
                return false;
            }

            for (var i = 0; i < genericArgTokens.Count; i++)
            {
                if (!MatchesTypeToken(sig.GenericArguments[i], genericArgTokens[i]))
                {
                    return false;
                }
            }

            return true;
        }

        // 6. Named or primitive type (short name from PassSptInlineMarks.Describe, full name from generic args, or C# keyword)
        if (sig.Kind is TypeSigKind.ByRef or TypeSigKind.UnmanagedPointer or TypeSigKind.Array or TypeSigKind.FunctionPointer)
        {
            return false;
        }

        if (sig.Kind == TypeSigKind.GenericInstantiation && !token.Contains('`', StringComparison.Ordinal))
        {
            return false;
        }

        if (CSharpPrimitiveShortNames.TryGetValue(token, out var mappedShortPrimitive))
        {
            token = mappedShortPrimitive;
        }

        return MatchesBaseTypeName(sig.FullName, token);
    }

    private static bool TrySplitTrailingArrayRank(
        string token,
        out string elementToken,
        out string bracketSuffix)
    {
        elementToken = string.Empty;
        bracketSuffix = string.Empty;

        var openIdx = token.LastIndexOf('[');
        if (openIdx <= 0)
        {
            return false;
        }

        var inside = token[(openIdx + 1)..^1];
        foreach (var ch in inside)
        {
            if (ch != ',')
            {
                return false;
            }
        }

        elementToken = token[..openIdx];
        bracketSuffix = token[openIdx..];
        return true;
    }

    private static bool TrySplitOuterGenericArguments(
        string token,
        out string baseTypeToken,
        out IReadOnlyList<string> argTokens)
    {
        baseTypeToken = string.Empty;
        argTokens = [];

        var depth = 0;
        for (var i = token.Length - 1; i >= 0; i--)
        {
            var ch = token[i];
            if (ch == '>')
            {
                depth++;
            }
            else if (ch == '<')
            {
                depth--;
                if (depth == 0)
                {
                    if (i <= 0)
                    {
                        return false;
                    }

                    baseTypeToken = token[..i].Trim();
                    argTokens = SplitBracketAwareParameters(token[(i + 1)..^1]);
                    return baseTypeToken.Length > 0 && argTokens.Count > 0;
                }
            }
        }

        return false;
    }

    private static bool MatchesBaseTypeName(string sigFullName, string expectedToken)
    {
        var normalizedToken = expectedToken.Replace('/', '+');
        if (string.Equals(sigFullName, normalizedToken, StringComparison.Ordinal) ||
            string.Equals(sigFullName.Replace('+', '.'), normalizedToken, StringComparison.Ordinal))
        {
            return true;
        }

        var leafSimple = GetLeafSimpleTypeName(sigFullName);
        if (string.Equals(leafSimple, normalizedToken, StringComparison.Ordinal))
        {
            return true;
        }

        // Allow human queries omitting backtick arity (e.g., "Func<float, float>" or "Outer+Inner<int>")
        if (!normalizedToken.Contains('`', StringComparison.Ordinal))
        {
            var strippedFull = StripAllArityBackticks(sigFullName);
            var strippedLeaf = StripAllArityBackticks(leafSimple);
            if (string.Equals(strippedLeaf, normalizedToken, StringComparison.Ordinal) ||
                string.Equals(strippedFull, normalizedToken, StringComparison.Ordinal) ||
                string.Equals(strippedFull.Replace('+', '.'), normalizedToken, StringComparison.Ordinal))
            {
                return true;
            }
        }

        // Also match "Outer+Inner" or "Outer.Inner" without leading namespace
        var plusIdx = sigFullName.IndexOf('+', StringComparison.Ordinal);
        if (plusIdx > 0)
        {
            var lastNsDot = sigFullName.LastIndexOf('.', plusIdx - 1);
            if (lastNsDot >= 0)
            {
                var nestedWithOuter = sigFullName[(lastNsDot + 1)..];
                if (string.Equals(nestedWithOuter, normalizedToken, StringComparison.Ordinal) ||
                    string.Equals(nestedWithOuter.Replace('+', '.'), normalizedToken, StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static string GetLeafSimpleTypeName(string fullName)
    {
        var lastPlus = fullName.LastIndexOf('+');
        if (lastPlus >= 0 && lastPlus + 1 < fullName.Length)
        {
            return fullName[(lastPlus + 1)..];
        }

        var lastDot = fullName.LastIndexOf('.');
        return lastDot >= 0 && lastDot + 1 < fullName.Length
            ? fullName[(lastDot + 1)..]
            : fullName;
    }

    private static string StripAllArityBackticks(string name)
    {
        if (!name.Contains('`', StringComparison.Ordinal))
        {
            return name;
        }

        var sb = new System.Text.StringBuilder(name.Length);
        for (var i = 0; i < name.Length; i++)
        {
            if (name[i] == '`')
            {
                while (i + 1 < name.Length && char.IsAsciiDigit(name[i + 1]))
                {
                    i++;
                }

                continue;
            }

            sb.Append(name[i]);
        }

        return sb.ToString();
    }

    internal static bool IsMethodInlined(
        IndexedMethod method,
        InteropUniverse universe,
        bool isPdataInlinedLeaf)
    {
        if (method.InlinedInto is { } inlined)
        {
            if (inlined.Count > 0)
            {
                return true;
            }

            if (inlined.DirectCalls == 0 && !(!method.IsConstructor && IsUnityEngineMessage(method, universe)))
            {
                return true;
            }

            return false;
        }

        return isPdataInlinedLeaf;
    }

    private static bool IsUnityEngineMessage(IndexedMethod method, InteropUniverse universe)
    {
        if (!UnityEngineMessageNames.Contains(method.Name) &&
            !method.Name.StartsWith("On", StringComparison.Ordinal))
        {
            return false;
        }

        return universe.IsUnityEngineMessageHost(method.DeclaringType);
    }

    private enum ReturnBufferClassification
    {
        None = 0,
        UsesReturnBuffer = 1,
        UnknownCustomStructSize = 2,
    }

    private readonly record struct NativeSlotInfo(
        bool HasObjectPointer,
        IndexedType? CheckableClass,
        TypeSig? ObjectSig);

    internal static string FormatSharedBodyGuardSuffix(
        SharedBodyGuardStatus status,
        Il2CppBackingKind backingKind = Il2CppBackingKind.Unknown) =>
        status switch
        {
            SharedBodyGuardStatus.Win64SlotGuarded =>
                " [SharedBodyGuard: Win64SlotGuarded — disjoint Win64 reference-class slot(s) checked at runtime]",
            SharedBodyGuardStatus.PartiallyCheckable =>
                " [SharedBodyGuard: PartiallyCheckable — slot guard cannot distinguish all sharers; detour may still fire on sibling calls]",
            SharedBodyGuardStatus.Unguarded when backingKind == Il2CppBackingKind.NativeInterfaceMethod =>
                " [SharedBodyGuard: Unguarded — no distinct checkable reference-class slot survives across sharers; Il2CppInterop 1.6.30+ refuses unguarded shared-body interface (VTableDetour) patches]",
            SharedBodyGuardStatus.Unguarded =>
                " [SharedBodyGuard: Unguarded — no distinct checkable reference-class slot survives across sharers]",
            _ => string.Empty,
        };

    internal static SharedBodyGuardStatus EvaluateSharedBodyGuard(
        InteropUniverse universe,
        InteropAssemblyIndex definingAsm,
        IndexedType declaringType,
        IndexedMethod method,
        long rva,
        int sharedCount)
    {
        if (rva <= 0 || universe.MethodAddressDb is null)
        {
            return SharedBodyGuardStatus.NotApplicable;
        }

        if (sharedCount <= 1)
        {
            return SharedBodyGuardStatus.NotShared;
        }

        var targetReturnBuf = ClassifyReturnBuffer(universe, method.ReturnType);
        if (targetReturnBuf == ReturnBufferClassification.UsesReturnBuffer)
        {
            return SharedBodyGuardStatus.Unguarded;
        }

        var targetLayout = BuildNativeSlotLayout(universe, declaringType, method);
        var candidateSlots = new List<(int Index, IndexedType Class, TypeSig Sig)>();
        for (var i = 0; i < targetLayout.Length; i++)
        {
            if (targetLayout[i].CheckableClass is { } checkable && targetLayout[i].ObjectSig is { } objSig)
            {
                candidateSlots.Add((i, checkable, objSig));
            }
        }

        if (candidateSlots.Count == 0)
        {
            return SharedBodyGuardStatus.Unguarded;
        }

        var sharerEntries = universe.MethodAddressDb.GetSharers(rva, maxResults: MaxEvaluatedSharers + 1);
        var otherLayouts = new List<(ReturnBufferClassification ReturnBuf, NativeSlotInfo[]? Slots)>();
        var hadUnresolvedSharer = sharedCount > MaxEvaluatedSharers + 1;
        var sawSelf = false;

        foreach (var entry in sharerEntries)
        {
            if (entry.MetadataToken == method.MetadataToken &&
                string.Equals(entry.ShortAssemblyName, definingAsm.ShortAssemblyName, StringComparison.OrdinalIgnoreCase))
            {
                sawSelf = true;
                continue;
            }

            var otherAsm = universe.TryGetAssembly(entry.ShortAssemblyName);
            var otherMethod = otherAsm?.FindMethodByMetadataToken(entry.MetadataToken);
            if (otherMethod is null)
            {
                hadUnresolvedSharer = true;
                continue;
            }

            var otherRetBuf = ClassifyReturnBuffer(universe, otherMethod.ReturnType);
            var otherSlots = otherRetBuf == ReturnBufferClassification.UsesReturnBuffer
                ? null
                : BuildNativeSlotLayout(universe, otherMethod.DeclaringType, otherMethod);
            otherLayouts.Add((otherRetBuf, otherSlots));
        }

        if (!sawSelf && sharedCount > MaxEvaluatedSharers)
        {
            hadUnresolvedSharer = true;
        }

        // Fixed-point slot elimination mirroring Il2CppInterop SharedBodyGuard.Create
        var removed = true;
        while (removed && candidateSlots.Count > 0)
        {
            removed = false;
            foreach (var (otherRetBuf, otherSlots) in otherLayouts)
            {
                if (candidateSlots.Count == 0)
                {
                    break;
                }

                foreach (var slot in candidateSlots.ToArray())
                {
                    if (otherRetBuf == ReturnBufferClassification.UsesReturnBuffer ||
                        otherSlots is null ||
                        slot.Index >= otherSlots.Length ||
                        !otherSlots[slot.Index].HasObjectPointer)
                    {
                        candidateSlots.Remove(slot);
                        removed = true;
                    }
                    else if (!CouldSlotPassRuntimeGuard(universe, slot.Class, slot.Sig, otherSlots[slot.Index]))
                    {
                        break;
                    }
                }
            }
        }

        if (candidateSlots.Count == 0)
        {
            return SharedBodyGuardStatus.Unguarded;
        }

        if (targetReturnBuf == ReturnBufferClassification.UnknownCustomStructSize || hadUnresolvedSharer)
        {
            return SharedBodyGuardStatus.PartiallyCheckable;
        }

        // Verify every other sharer is actually rejected (!CouldPass) at >= 1 surviving guarded slot;
        // if two methods on the same/assignable class share an RVA, SharedBodyGuard prevents type-confusion crashes
        // yet still executes the detour on sibling calls (-> PartiallyCheckable).
        foreach (var (otherRetBuf, otherSlots) in otherLayouts)
        {
            if (otherRetBuf == ReturnBufferClassification.UnknownCustomStructSize || otherSlots is null)
            {
                return SharedBodyGuardStatus.PartiallyCheckable;
            }

            var rejectedBySomeSlot = false;
            foreach (var slot in candidateSlots)
            {
                if (!CouldSlotPassRuntimeGuard(universe, slot.Class, slot.Sig, otherSlots[slot.Index]))
                {
                    rejectedBySomeSlot = true;
                    break;
                }
            }

            if (!rejectedBySomeSlot)
            {
                return SharedBodyGuardStatus.PartiallyCheckable;
            }
        }

        return SharedBodyGuardStatus.Win64SlotGuarded;
    }

    private static NativeSlotInfo[] BuildNativeSlotLayout(
        InteropUniverse universe,
        IndexedType declaringType,
        IndexedMethod method)
    {
        var offset = method.IsStatic ? 0 : 1;
        var layout = new NativeSlotInfo[method.Parameters.Count + offset];

        if (!method.IsStatic)
        {
            if (IsNativeIl2CppValueType(declaringType, universe))
            {
                layout[0] = new NativeSlotInfo(false, null, null);
            }
            else
            {
                var thisSig = new TypeSig(TypeSigKind.Named, declaringType.Assembly.ShortAssemblyName, declaringType.FullName);
                var checkable = IsCheckableGuardClass(declaringType) ? declaringType : null;
                layout[0] = new NativeSlotInfo(true, checkable, thisSig);
            }
        }

        for (var i = 0; i < method.Parameters.Count; i++)
        {
            layout[i + offset] = ClassifyParameterNativeSlot(universe, method.Parameters[i].Type);
        }

        return layout;
    }

    private static NativeSlotInfo ClassifyParameterNativeSlot(InteropUniverse universe, TypeSig paramSig)
    {
        if (paramSig.Kind is TypeSigKind.ByRef or TypeSigKind.UnmanagedPointer or TypeSigKind.FunctionPointer or TypeSigKind.TypeParameter or TypeSigKind.MethodParameter)
        {
            return new NativeSlotInfo(false, null, null);
        }

        if (paramSig.FullName is "System.String" or "Il2CppSystem.String")
        {
            var strType = universe.ResolveType("Il2Cppmscorlib", "Il2CppSystem.String", out _)
                          ?? universe.ResolveType(null, "Il2CppSystem.String", out _)
                          ?? universe.ResolveType(null, "System.String", out _);
            var effectiveStrSig = strType is not null
                ? new TypeSig(TypeSigKind.Named, strType.Assembly.ShortAssemblyName, strType.FullName)
                : paramSig;
            return new NativeSlotInfo(true, strType, effectiveStrSig);
        }

        if (paramSig.Kind == TypeSigKind.Array ||
            paramSig.FullName.StartsWith("Il2CppInterop.Runtime.InteropTypes.Arrays.", StringComparison.Ordinal))
        {
            return new NativeSlotInfo(true, CheckableClass: null, paramSig);
        }

        if (universe.IsClrValueType(paramSig))
        {
            return new NativeSlotInfo(false, null, null);
        }

        var resolved = universe.ResolveType(paramSig.AssemblyName, paramSig.FullName, out _);
        if (resolved is null)
        {
            if (paramSig.FullName is "System.Object" or "Il2CppSystem.Object")
            {
                return new NativeSlotInfo(true, null, paramSig);
            }

            return new NativeSlotInfo(false, null, null);
        }

        if (IsNativeIl2CppValueType(resolved, universe))
        {
            return new NativeSlotInfo(false, null, null);
        }

        var checkable = paramSig.Kind != TypeSigKind.GenericInstantiation && IsCheckableGuardClass(resolved)
            ? resolved
            : null;
        return new NativeSlotInfo(true, checkable, paramSig);
    }

    private static ReturnBufferClassification ClassifyReturnBuffer(InteropUniverse universe, TypeSig returnSig)
    {
        if (returnSig.FullName == "System.Void" ||
            returnSig.Kind is TypeSigKind.ByRef or TypeSigKind.UnmanagedPointer or TypeSigKind.FunctionPointer or TypeSigKind.Array)
        {
            return ReturnBufferClassification.None;
        }

        if (returnSig.FullName is "System.Boolean" or "System.Byte" or "System.SByte" or "System.Char"
            or "System.Int16" or "System.UInt16" or "System.Int32" or "System.UInt32"
            or "System.Int64" or "System.UInt64" or "System.Single" or "System.Double"
            or "System.IntPtr" or "System.UIntPtr" or "System.String" or "System.Object"
            or "Il2CppSystem.Object")
        {
            return ReturnBufferClassification.None;
        }

        if (returnSig.FullName is "System.Decimal" or "System.Guid")
        {
            return ReturnBufferClassification.UsesReturnBuffer;
        }

        if (returnSig.Kind is TypeSigKind.TypeParameter or TypeSigKind.MethodParameter)
        {
            return ReturnBufferClassification.UnknownCustomStructSize;
        }

        var resolved = universe.ResolveType(returnSig.AssemblyName, returnSig.FullName, out _);
        if (resolved is null)
        {
            return universe.IsClrValueType(returnSig)
                ? ReturnBufferClassification.UnknownCustomStructSize
                : ReturnBufferClassification.None;
        }

        if (resolved.BaseType?.FullName == "System.Enum")
        {
            return ReturnBufferClassification.None;
        }

        if (IsNativeIl2CppValueType(resolved, universe))
        {
            return ReturnBufferClassification.UnknownCustomStructSize;
        }

        return ReturnBufferClassification.None;
    }

    private static bool IsNativeIl2CppValueType(IndexedType type, InteropUniverse universe)
    {
        if (type.BaseType?.FullName is "System.ValueType" or "System.Enum")
        {
            return true;
        }

        var cur = type;
        var depth = 0;
        while (cur is not null && depth++ < MaxHierarchyDepth)
        {
            if (cur.FullName == "Il2CppSystem.ValueType" ||
                cur.BaseType?.FullName == "Il2CppSystem.ValueType")
            {
                return true;
            }

            if (cur.BaseType is null)
            {
                break;
            }

            cur = universe.ResolveType(cur.BaseType.AssemblyName, cur.BaseType.FullName, out _);
        }

        return false;
    }

    private static bool IsCheckableGuardClass(IndexedType type) =>
        !type.IsInterface &&
        type.GenericArity == 0 &&
        type.FullName is not ("System.Object" or "Il2CppSystem.Object");

    private static bool CouldSlotPassRuntimeGuard(
        InteropUniverse universe,
        IndexedType expectedClass,
        TypeSig expectedSig,
        NativeSlotInfo otherSlot)
    {
        if (!otherSlot.HasObjectPointer || otherSlot.ObjectSig is null)
        {
            return false;
        }

        if (expectedClass.IsInterface)
        {
            return true;
        }

        if (otherSlot.ObjectSig.FullName is "System.Object"
            or "Il2CppSystem.Object"
            or "Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase")
        {
            return true;
        }

        if (expectedSig.FullName == "System.String" &&
            otherSlot.ObjectSig.FullName is "System.String" or "Il2CppSystem.String")
        {
            return true;
        }

        if (otherSlot.ObjectSig.FullName == "System.String" &&
            expectedSig.FullName is "System.String"
                or "Il2CppSystem.String"
                or "Il2CppSystem.Object"
                or "Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase")
        {
            return true;
        }

        var otherResolved = otherSlot.CheckableClass
                            ?? universe.ResolveType(otherSlot.ObjectSig.AssemblyName, otherSlot.ObjectSig.FullName, out _);
        if (otherResolved is null || otherResolved.IsInterface)
        {
            return true;
        }

        return universe.AreTypesAssignableOrCompatibleForPatch(expectedSig, otherSlot.ObjectSig);
    }

    private static string FormatMethodSignature(IndexedMethod method)
    {
        var prefixParts = new List<string>(3);
        if (method.IsStatic)
        {
            prefixParts.Add("static");
        }
        else if (method.IsAbstract)
        {
            prefixParts.Add("abstract");
        }
        else if (method.IsVirtual)
        {
            prefixParts.Add("virtual");
        }

        var genericSuffix = method.GenericArity > 0
            ? string.Create(CultureInfo.InvariantCulture, $"<{string.Join(", ", Enumerable.Range(0, method.GenericArity).Select(static i => $"T{i}"))}>")
            : string.Empty;

        var paramList = string.Join(
            ", ",
            method.Parameters.Select(static p => $"{p.Type.ToDisplayString()} {p.Name}"));

        var modifiers = prefixParts.Count > 0 ? $"{string.Join(' ', prefixParts)} " : string.Empty;
        return $"{modifiers}{method.ReturnType.ToDisplayString()} {method.Name}{genericSuffix}({paramList})";
    }
}
