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
                if (constGuid.HasValue && BepInDependencyAnalyzer.TryMapLegacySptGuid(constGuid.Value as string, out var mappedGuid))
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
                    if (!BepInDependencyAnalyzer.IsValidExplicitSemVerRange(rawVersion) &&
                        TryBuildValidSuggestedRange(rawVersion, out var candidateRange))
                    {
                        versionArgIndex = i;
                        suggestedRange = candidateRange;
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

    private static bool TryBuildValidSuggestedRange(string? rawVersion, out string suggestedRange)
    {
        if (string.IsNullOrWhiteSpace(rawVersion))
        {
            suggestedRange = ">=1.0.0";
            return true;
        }

        var trimmed = rawVersion!.Trim();
        if (!BepInDependencyAnalyzer.TryBuildSuggestedThreePartRange(trimmed, out var normalizedCore, out var suffix))
        {
            // Decline non-empty compound or unparseable ranges (e.g. ">=3.5.0 <4.0.0.0", "~>3.5.0")
            // instead of silently clobbering the author's version floor to ">=1.0.0".
            suggestedRange = string.Empty;
            return false;
        }

        var withSuffix = ">=" + normalizedCore + suffix;
        if (BepInDependencyAnalyzer.IsValidExplicitSemVerRange(withSuffix))
        {
            suggestedRange = withSuffix;
            return true;
        }

        var coreOnly = ">=" + normalizedCore;
        if (BepInDependencyAnalyzer.IsValidExplicitSemVerRange(coreOnly))
        {
            suggestedRange = coreOnly;
            return true;
        }

        suggestedRange = string.Empty;
        return false;
    }
}
