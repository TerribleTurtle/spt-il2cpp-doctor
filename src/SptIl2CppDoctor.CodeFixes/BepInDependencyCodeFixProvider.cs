using System.Collections.Immutable;
using System.Composition;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using SptIl2CppDoctor.Analyzers;

namespace SptIl2CppDoctor.CodeFixes;

[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(BepInDependencyCodeFixProvider)), Shared]
public sealed class BepInDependencyCodeFixProvider : CodeFixProvider
{
    private const string EquivalenceKey = "SPTIL003_MigrateBepInDependency";
    private static readonly char[] PreReleaseOrBuildSeparators = ['-', '+'];
    private static readonly string[] OrRangeSeparators = ["||"];
    private static readonly string[] HyphenRangeSeparators = [" - "];

    public override ImmutableArray<string> FixableDiagnosticIds =>
        ImmutableArray.Create(DiagnosticDescriptors.Sptil003BepInDependencyRangeOrLegacyGuid.Id);

    public override FixAllProvider GetFixAllProvider() => WellKnownFixAllProviders.BatchFixer;

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var root = await context.Document.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false);
        if (root is null)
        {
            return;
        }

        var diagnostic = context.Diagnostics[0];
        var attributeSyntax = root
            .FindNode(diagnostic.Location.SourceSpan, getInnermostNodeForTie: true)
            .FirstAncestorOrSelf<AttributeSyntax>();
        if (attributeSyntax?.ArgumentList is null || attributeSyntax.ArgumentList.Arguments.Count == 0)
        {
            return;
        }

        var semanticModel = await context.Document.GetSemanticModelAsync(context.CancellationToken).ConfigureAwait(false);
        if (semanticModel is null)
        {
            return;
        }

        if (semanticModel.GetSymbolInfo(attributeSyntax, context.CancellationToken).Symbol is not IMethodSymbol ctorSymbol ||
            !Il2CppSymbols.IsExactType(ctorSymbol.ContainingType, "BepInEx", "BepInDependency"))
        {
            return;
        }

        var arguments = attributeSyntax.ArgumentList.Arguments;
        int? guidArgIndex = null;
        string? replacementGuid = null;
        int? versionArgIndex = null;
        string? suggestedRange = null;

        for (var i = 0; i < arguments.Count; i++)
        {
            var arg = arguments[i];
            if (arg.NameEquals is not null)
            {
                continue;
            }

            var paramIndex = ResolveParameterIndex(ctorSymbol, arg, i);
            if (paramIndex == 0 &&
                ctorSymbol.Parameters.Length >= 1 &&
                ctorSymbol.Parameters[0].Type.SpecialType == SpecialType.System_String)
            {
                var constGuid = semanticModel.GetConstantValue(arg.Expression, context.CancellationToken);
                if (constGuid.HasValue && TryMapLegacySptGuid(constGuid.Value as string, out var mappedGuid))
                {
                    guidArgIndex = i;
                    replacementGuid = mappedGuid;
                }
            }
            else if (paramIndex == 1 &&
                     ctorSymbol.Parameters.Length >= 2 &&
                     ctorSymbol.Parameters[1].Type.SpecialType == SpecialType.System_String)
            {
                var constVer = semanticModel.GetConstantValue(arg.Expression, context.CancellationToken);
                if (constVer.HasValue)
                {
                    var rawVersion = constVer.Value as string;
                    if (!IsValidExplicitSemVerRange(rawVersion))
                    {
                        versionArgIndex = i;
                        suggestedRange = BuildValidSuggestedRange(rawVersion);
                    }
                }
            }
        }

        if (guidArgIndex is null && versionArgIndex is null)
        {
            return;
        }

        var title = (replacementGuid, suggestedRange) switch
        {
            (not null, not null) => $"Migrate [BepInDependency] to '{replacementGuid}' and '{suggestedRange}'",
            (not null, null) => $"Migrate legacy GUID to '{replacementGuid}'",
            _ => $"Use explicit SemVer range '{suggestedRange}'",
        };

        context.RegisterCodeFix(
            CodeAction.Create(
                title: title,
                createChangedDocument: ct => ApplyFixAsync(
                    context.Document,
                    attributeSyntax,
                    guidArgIndex,
                    replacementGuid,
                    versionArgIndex,
                    suggestedRange,
                    ct),
                equivalenceKey: EquivalenceKey),
            diagnostic);
    }

    private static async Task<Document> ApplyFixAsync(
        Document document,
        AttributeSyntax attributeSyntax,
        int? guidArgIndex,
        string? replacementGuid,
        int? versionArgIndex,
        string? suggestedRange,
        CancellationToken cancellationToken)
    {
        var root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is null || attributeSyntax.ArgumentList is null)
        {
            return document;
        }

        var updatedArgs = attributeSyntax.ArgumentList.Arguments;
        if (guidArgIndex is { } gIdx && replacementGuid is not null)
        {
            var oldArg = updatedArgs[gIdx];
            var newExpr = SyntaxFactory.LiteralExpression(
                    SyntaxKind.StringLiteralExpression,
                    SyntaxFactory.Literal(replacementGuid))
                .WithTriviaFrom(oldArg.Expression);
            updatedArgs = updatedArgs.Replace(oldArg, oldArg.WithExpression(newExpr));
        }

        if (versionArgIndex is { } vIdx && suggestedRange is not null)
        {
            var oldArg = updatedArgs[vIdx];
            var newExpr = SyntaxFactory.LiteralExpression(
                    SyntaxKind.StringLiteralExpression,
                    SyntaxFactory.Literal(suggestedRange))
                .WithTriviaFrom(oldArg.Expression);
            updatedArgs = updatedArgs.Replace(oldArg, oldArg.WithExpression(newExpr));
        }

        var updatedAttr = attributeSyntax.WithArgumentList(attributeSyntax.ArgumentList.WithArguments(updatedArgs));
        return document.WithSyntaxRoot(root.ReplaceNode(attributeSyntax, updatedAttr));
    }

    private static int ResolveParameterIndex(IMethodSymbol ctorSymbol, AttributeArgumentSyntax arg, int positionalIndex)
    {
        if (arg.NameColon is { } nameColon)
        {
            var targetName = nameColon.Name.Identifier.ValueText;
            for (var i = 0; i < ctorSymbol.Parameters.Length; i++)
            {
                if (string.Equals(ctorSymbol.Parameters[i].Name, targetName, StringComparison.Ordinal))
                {
                    return i;
                }
            }

            return -1;
        }

        return positionalIndex;
    }

    private static string BuildValidSuggestedRange(string? rawVersion)
    {
        if (!string.IsNullOrWhiteSpace(rawVersion) &&
            TryBuildSuggestedThreePartRange(rawVersion!.Trim(), out var normalizedCore, out var suffix))
        {
            var withSuffix = ">=" + normalizedCore + suffix;
            if (IsValidExplicitSemVerRange(withSuffix))
            {
                return withSuffix;
            }

            var coreOnly = ">=" + normalizedCore;
            if (IsValidExplicitSemVerRange(coreOnly))
            {
                return coreOnly;
            }
        }

        return ">=1.0.0";
    }

    private static bool TryBuildSuggestedThreePartRange(string trimmed, out string normalizedCore, out string suffix)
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

    private static bool TryMapLegacySptGuid(string? guid, out string replacementGuid)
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
            replacementGuid = "com.sptushonka." + trimmed.Substring(sptPrefix.Length).ToLowerInvariant();
            return true;
        }

        if (trimmed.StartsWith(akiPrefix, StringComparison.OrdinalIgnoreCase))
        {
            replacementGuid = "com.sptushonka." + trimmed.Substring(akiPrefix.Length).ToLowerInvariant();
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

    private static bool IsValidExplicitSemVerRange(string? rawRange)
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
            if (plusIdx == core.Length - 1)
            {
                return false;
            }

            core = core.Substring(0, plusIdx);
        }

        var dashIdx = core.IndexOf('-');
        if (dashIdx >= 0)
        {
            if (dashIdx == core.Length - 1)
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
