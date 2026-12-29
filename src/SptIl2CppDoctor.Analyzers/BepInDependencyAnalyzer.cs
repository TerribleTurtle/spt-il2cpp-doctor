using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace SptIl2CppDoctor.Analyzers;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class BepInDependencyAnalyzer : DiagnosticAnalyzer
{
    internal const string RecommendedFixPropertyKey = "RecommendedFix";

    private static readonly char[] PreReleaseOrBuildSeparators = ['-', '+'];
    private static readonly string[] OrRangeSeparators = ["||"];
    private static readonly string[] HyphenRangeSeparators = [" - "];

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(DiagnosticDescriptors.Sptil003BepInDependencyRangeOrLegacyGuid);

    public override void Initialize(AnalysisContext context)
    {
        if (context is null)
        {
            throw new ArgumentNullException(nameof(context));
        }

        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterCompilationStartAction(static compilationContext =>
        {
            if (!Il2CppSymbols.ReferencesBepInExIl2Cpp(compilationContext.Compilation))
            {
                return;
            }

            compilationContext.RegisterSymbolAction(AnalyzeNamedType, SymbolKind.NamedType);
        });
    }

    private static void AnalyzeNamedType(SymbolAnalysisContext context)
    {
        if (context.Symbol is not INamedTypeSymbol namedType || namedType.TypeKind != TypeKind.Class)
        {
            return;
        }

        foreach (var attribute in namedType.GetAttributes())
        {
            if (!Il2CppSymbols.IsExactType(attribute.AttributeClass, "BepInEx", "BepInDependency") ||
                attribute.ConstructorArguments.Length == 0)
            {
                continue;
            }

            var rawGuid = attribute.ConstructorArguments[0].Value as string;
            var hasLegacyGuid = TryMapLegacySptGuid(rawGuid, out var replacementGuid);

            var hasVersionParameter =
                attribute.ConstructorArguments.Length >= 2 &&
                attribute.ConstructorArguments[1].Type?.SpecialType == SpecialType.System_String;

            string? rawVersion = null;
            var hasBadVersionRange = false;
            if (hasVersionParameter)
            {
                rawVersion = attribute.ConstructorArguments[1].Value as string;
                hasBadVersionRange = !IsValidExplicitSemVerRange(rawVersion);
            }

            if (!hasLegacyGuid && !hasBadVersionRange)
            {
                continue;
            }

            var location = attribute.ApplicationSyntaxReference is not null
                ? attribute.ApplicationSyntaxReference.GetSyntax(context.CancellationToken).GetLocation()
                : Il2CppSymbols.GetPrimaryLocation(namedType);

            var isSoftDependency = IsSoftDependencyAttribute(attribute);
            var isHardBlocking = IsHardBlockingSptDependency(rawGuid, hasLegacyGuid, hasBadVersionRange, isSoftDependency);
            var effectiveSeverity = isHardBlocking ? DiagnosticSeverity.Error : DiagnosticSeverity.Warning;

            var message = BuildDiagnosticMessage(rawGuid, replacementGuid, hasLegacyGuid, rawVersion, hasBadVersionRange);
            var recommendedFix = BuildRecommendedFix(rawGuid, replacementGuid, hasLegacyGuid, rawVersion, hasBadVersionRange);
            var properties = ImmutableDictionary<string, string?>.Empty.Add(RecommendedFixPropertyKey, recommendedFix);
            context.ReportDiagnostic(
                Diagnostic.Create(
                    DiagnosticDescriptors.Sptil003BepInDependencyRangeOrLegacyGuid,
                    location,
                    effectiveSeverity,
                    additionalLocations: null,
                    properties: properties,
                    messageArgs: [message]));
        }
    }

    private static bool IsSoftDependencyAttribute(AttributeData attribute)
    {
        foreach (var arg in attribute.ConstructorArguments)
        {
            if (arg.Kind == TypedConstantKind.Enum && TryHasSoftDependencyBit(arg))
            {
                return true;
            }
        }

        foreach (var named in attribute.NamedArguments)
        {
            if (string.Equals(named.Key, "Flags", StringComparison.Ordinal) &&
                named.Value.Kind == TypedConstantKind.Enum &&
                TryHasSoftDependencyBit(named.Value))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryHasSoftDependencyBit(TypedConstant constant)
    {
        if (constant.Value is null)
        {
            return false;
        }

        return constant.Value switch
        {
            int i => (i & 2) != 0,
            uint u => (u & 2u) != 0,
            long l => (l & 2L) != 0,
            ulong ul => (ul & 2UL) != 0,
            short s => (s & 2) != 0,
            ushort us => (us & 2) != 0,
            sbyte sb => (sb & 2) != 0,
            byte b => (b & 2) != 0,
            _ => false,
        };
    }

    internal static bool IsOfficialSptDependencyGuid(string? guid)
    {
        if (string.IsNullOrWhiteSpace(guid))
        {
            return false;
        }

        var trimmed = guid!.Trim();
        return trimmed.StartsWith("com.sptushonka.", StringComparison.OrdinalIgnoreCase) ||
               TryMapLegacySptGuid(trimmed, out _);
    }

    internal static bool IsHardBlockingSptDependency(
        string? rawGuid,
        bool hasLegacyGuid,
        bool hasBadVersionRange,
        bool isSoftDependency)
    {
        return !isSoftDependency &&
               (hasLegacyGuid || hasBadVersionRange) &&
               IsOfficialSptDependencyGuid(rawGuid);
    }

    internal static string BuildRecommendedFix(
        string? rawGuid,
        string replacementGuid,
        bool hasLegacyGuid,
        string? rawVersion,
        bool hasBadVersionRange)
    {
        var suggestedRange = BuildSuggestedRange(rawVersion);
        if (hasLegacyGuid && hasBadVersionRange)
        {
            return $"Migrate [BepInDependency] GUID '{rawGuid}' to '{replacementGuid}' and use an explicit 3-part SemVer range such as '{suggestedRange}'.";
        }

        if (hasLegacyGuid)
        {
            return $"Migrate legacy [BepInDependency] GUID '{rawGuid}' to '{replacementGuid}'.";
        }

        return $"Use an explicit 3-part SemVer range (e.g. '{suggestedRange}') in [BepInDependency].";
    }

    internal static string BuildDiagnosticMessage(
        string? rawGuid,
        string replacementGuid,
        bool hasLegacyGuid,
        string? rawVersion,
        bool hasBadVersionRange)
    {
        var suggestedRange = BuildSuggestedRange(rawVersion);

        if (hasLegacyGuid && hasBadVersionRange)
        {
            return $"[BepInDependency] uses legacy GUID '{rawGuid}' and bare/invalid version '{rawVersion}'; migrate to '{replacementGuid}' and an explicit SemVer range such as '{suggestedRange}'";
        }

        if (hasLegacyGuid)
        {
            return $"[BepInDependency] uses legacy SPT 4.x/AKI GUID '{rawGuid}'; migrate to '{replacementGuid}'";
        }

        var trimmed = rawVersion?.Trim() ?? string.Empty;
        var guidClause = string.IsNullOrWhiteSpace(rawGuid) ? string.Empty : $" for '{rawGuid}'";
        if (TryBuildSuggestedThreePartRange(trimmed, out var normalizedSuggestion))
        {
            return $"[BepInDependency]{guidClause} version '{rawVersion}' is an exact-version match or 4-part System.Version in BepInEx 6 (unlike BepInEx 5 minimum >= matching); use an explicit 3-part SemVer range such as '{normalizedSuggestion}', '^{normalizedSuggestion.Substring(2)}', or '~{normalizedSuggestion.Substring(2)}'";
        }

        return $"[BepInDependency]{guidClause} version '{rawVersion}' is not a valid 3-part BepInEx 6 SemVer range; use an explicit SemVer range such as '{suggestedRange}'";
    }

    private static string BuildSuggestedRange(string? rawVersion)
    {
        if (!string.IsNullOrWhiteSpace(rawVersion) &&
            TryBuildSuggestedThreePartRange(rawVersion!.Trim(), out var suggestion))
        {
            return suggestion;
        }

        return ">=1.0.0";
    }

    private static bool TryBuildSuggestedThreePartRange(string trimmed, out string suggestion)
    {
        if (TryBuildSuggestedThreePartRange(trimmed, out var normalizedCore, out var suffix))
        {
            suggestion = ">=" + normalizedCore + suffix;
            return true;
        }

        suggestion = ">=1.0.0";
        return false;
    }

    internal static bool TryBuildSuggestedThreePartRange(string trimmed, out string normalizedCore, out string suffix)
    {
        normalizedCore = "1.0.0";
        suffix = string.Empty;

        var candidate = trimmed;
        var opLen = candidate.Length > 0 ? MatchComparatorOperatorLength(candidate, 0) : 0;
        if (opLen > 0)
        {
            candidate = candidate.Substring(opLen).TrimStart();
        }

        if (candidate.Length >= 2 && candidate[0] == 'v' && char.IsDigit(candidate[1]))
        {
            candidate = candidate.Substring(1);
        }

        var suffixIdx = candidate.IndexOfAny(PreReleaseOrBuildSeparators);
        var core = suffixIdx >= 0 ? candidate.Substring(0, suffixIdx) : candidate;
        suffix = suffixIdx >= 0 ? candidate.Substring(suffixIdx) : string.Empty;
        var segments = core.Split('.');
        if (segments.Length == 0 || segments.Length > 4)
        {
            return false;
        }

        foreach (var seg in segments)
        {
            if (!IsAllAsciiDigits(seg))
            {
                return false;
            }
        }

        normalizedCore = segments.Length switch
        {
            1 => $"{segments[0]}.0.0",
            2 => $"{segments[0]}.{segments[1]}.0",
            4 => $"{segments[0]}.{segments[1]}.{segments[2]}",
            _ => core,
        };

        return true;
    }

    private static readonly HashSet<string> OfficialLegacySptModuleNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "core",
        "custom",
        "singleplayer",
        "debugging",
        "prepatch",
    };

    internal static bool TryMapLegacySptGuid(string? guid, out string replacementGuid)
    {
        replacementGuid = string.Empty;
        if (string.IsNullOrWhiteSpace(guid))
        {
            return false;
        }

        var trimmed = guid!.Trim();
        const string sptPrefix = "com.spt.";
        const string akiPrefix = "com.aki.";

        if (trimmed.StartsWith(sptPrefix, StringComparison.OrdinalIgnoreCase))
        {
            var suffix = trimmed.Substring(sptPrefix.Length);
            if (!OfficialLegacySptModuleNames.Contains(suffix))
            {
                return false;
            }

            replacementGuid = "com.sptushonka." + suffix.ToLowerInvariant();
            return true;
        }

        if (trimmed.StartsWith(akiPrefix, StringComparison.OrdinalIgnoreCase))
        {
            var suffix = trimmed.Substring(akiPrefix.Length);
            if (!OfficialLegacySptModuleNames.Contains(suffix))
            {
                return false;
            }

            replacementGuid = "com.sptushonka." + suffix.ToLowerInvariant();
            return true;
        }

        if (string.Equals(trimmed, "com.spt", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(trimmed, "com.aki", StringComparison.OrdinalIgnoreCase))
        {
            replacementGuid = "com.sptushonka.core";
            return true;
        }

        return false;
    }

    internal static bool IsValidExplicitSemVerRange(string? rawRange)
    {
        if (string.IsNullOrWhiteSpace(rawRange))
        {
            return false;
        }

        var trimmed = rawRange!.Trim();
        var orBranches = trimmed.Split(OrRangeSeparators, StringSplitOptions.None);
        if (orBranches.Length == 1)
        {
            return IsValidExplicitSingleRangeClause(orBranches[0].Trim());
        }

        foreach (var rawBranch in orBranches)
        {
            var branch = rawBranch.Trim();
            if (branch.Length == 0)
            {
                return false;
            }

            if (!IsValidExplicitSingleRangeClause(branch) && !LooksLikeVersionToken(branch))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsValidExplicitSingleRangeClause(string clause)
    {
        if (clause.Length == 0)
        {
            return false;
        }

        if (clause.IndexOf(" - ", StringComparison.Ordinal) >= 0)
        {
            var bounds = clause.Split(HyphenRangeSeparators, StringSplitOptions.None);
            if (bounds.Length != 2)
            {
                return false;
            }

            var left = bounds[0].Trim();
            var right = bounds[1].Trim();
            return (LooksLikeVersionToken(left) || IsWildcardVersionToken(left)) &&
                   (LooksLikeVersionToken(right) || IsWildcardVersionToken(right));
        }

        if (clause.IndexOf(' ') < 0 && clause.IndexOf('\t') < 0 && IsWildcardVersionToken(clause))
        {
            return true;
        }

        var index = 0;
        var comparatorCount = 0;
        while (index < clause.Length)
        {
            while (index < clause.Length && char.IsWhiteSpace(clause[index]))
            {
                index++;
            }

            if (index >= clause.Length)
            {
                break;
            }

            var opLength = MatchComparatorOperatorLength(clause, index);
            if (opLength == 0)
            {
                return false;
            }

            index += opLength;
            while (index < clause.Length && char.IsWhiteSpace(clause[index]))
            {
                index++;
            }

            var tokenStart = index;
            while (index < clause.Length && !char.IsWhiteSpace(clause[index]))
            {
                index++;
            }

            if (index == tokenStart)
            {
                return false;
            }

            var targetToken = clause.Substring(tokenStart, index - tokenStart);
            if (!LooksLikeVersionToken(targetToken) && !IsWildcardVersionToken(targetToken))
            {
                return false;
            }

            comparatorCount++;
        }

        return comparatorCount > 0;
    }

    private static int MatchComparatorOperatorLength(string text, int offset)
    {
        var ch = text[offset];
        var next = offset + 1 < text.Length ? text[offset + 1] : '\0';

        if ((ch == '>' || ch == '<') && next == '=')
        {
            return 2;
        }

        if (ch == '>' || ch == '<' || ch == '^')
        {
            return 1;
        }

        if (ch == '~' && next != '>')
        {
            return 1;
        }

        if (ch == '=' && next != '=')
        {
            return 1;
        }

        return 0;
    }

    private static bool IsWildcardVersionToken(string token)
    {
        if (token.Length == 0 || token.IndexOf('-') >= 0 || token.IndexOf('+') >= 0)
        {
            return false;
        }

        var core = token;
        if (core.Length >= 2 && core[0] == 'v' && char.IsDigit(core[1]))
        {
            core = core.Substring(1);
        }

        var parts = core.Split('.');
        if (parts.Length == 0 || parts.Length > 3)
        {
            return false;
        }

        var hasWildcard = false;
        foreach (var part in parts)
        {
            if (part.Length == 0)
            {
                return false;
            }

            if (part == "*" || part == "x" || part == "X")
            {
                hasWildcard = true;
                continue;
            }

            if (!IsAllAsciiDigits(part))
            {
                return false;
            }
        }

        return hasWildcard;
    }

    private static bool LooksLikeVersionToken(string token)
    {
        if (token.Length == 0)
        {
            return false;
        }

        var core = token;
        var plusIdx = core.IndexOf('+');
        if (plusIdx >= 0)
        {
            var buildMeta = core.Substring(plusIdx + 1);
            if (!IsValidSemVerMetadataIdentifiers(buildMeta, forbidNumericLeadingZeros: false))
            {
                return false;
            }

            core = core.Substring(0, plusIdx);
        }

        var dashIdx = core.IndexOf('-');
        if (dashIdx >= 0)
        {
            var preRelease = core.Substring(dashIdx + 1);
            if (!IsValidSemVerMetadataIdentifiers(preRelease, forbidNumericLeadingZeros: true))
            {
                return false;
            }

            core = core.Substring(0, dashIdx);
        }

        if (core.Length >= 2 && core[0] == 'v' && char.IsDigit(core[1]))
        {
            core = core.Substring(1);
        }

        var parts = core.Split('.');
        if (parts.Length == 0 || parts.Length > 3)
        {
            return false;
        }

        foreach (var part in parts)
        {
            if (!IsAllAsciiDigits(part))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsValidSemVerMetadataIdentifiers(string text, bool forbidNumericLeadingZeros)
    {
        if (text.Length == 0)
        {
            return false;
        }

        var identifiers = text.Split('.');
        foreach (var id in identifiers)
        {
            if (id.Length == 0)
            {
                return false;
            }

            var allDigits = true;
            foreach (var ch in id)
            {
                var isDigit = ch is >= '0' and <= '9';
                var isAsciiLetterOrHyphen = ch is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or '-';
                if (!isDigit && !isAsciiLetterOrHyphen)
                {
                    return false;
                }

                if (!isDigit)
                {
                    allDigits = false;
                }
            }

            if (forbidNumericLeadingZeros && allDigits && id.Length > 1 && id[0] == '0')
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsAllAsciiDigits(string text)
    {
        if (text.Length == 0)
        {
            return false;
        }

        foreach (var ch in text)
        {
            if (ch < '0' || ch > '9')
            {
                return false;
            }
        }

        return true;
    }
}
