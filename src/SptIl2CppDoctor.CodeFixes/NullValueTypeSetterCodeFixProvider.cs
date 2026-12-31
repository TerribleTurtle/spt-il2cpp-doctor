using System.Collections.Immutable;
using System.Composition;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using SptIl2CppDoctor.Analyzers;

namespace SptIl2CppDoctor.CodeFixes;

[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(NullValueTypeSetterCodeFixProvider)), Shared]
public sealed class NullValueTypeSetterCodeFixProvider : CodeFixProvider
{
    private const string EquivalenceKey = "SPTIL031_ReplaceWithNewValueType";

    public override ImmutableArray<string> FixableDiagnosticIds =>
        ImmutableArray.Create(DiagnosticDescriptors.Sptil031NullValueTypeSetter.Id);

    public override FixAllProvider GetFixAllProvider() => WellKnownFixAllProviders.BatchFixer;

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var root = await context.Document.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false);
        if (root is null)
        {
            return;
        }

        var diagnostic = context.Diagnostics[0];
        var valueExpr = root
            .FindNode(diagnostic.Location.SourceSpan, getInnermostNodeForTie: true)
            .FirstAncestorOrSelf<ExpressionSyntax>();
        if (valueExpr is null)
        {
            return;
        }

        var assignmentSyntax = valueExpr.FirstAncestorOrSelf<AssignmentExpressionSyntax>();
        if (assignmentSyntax is null || !assignmentSyntax.Right.Span.Contains(valueExpr.Span))
        {
            return;
        }

        var semanticModel = await context.Document.GetSemanticModelAsync(context.CancellationToken).ConfigureAwait(false);
        if (semanticModel?.GetOperation(assignmentSyntax, context.CancellationToken) is not ISimpleAssignmentOperation assignmentOp)
        {
            return;
        }

        var targetType = assignmentOp.Target switch
        {
            IPropertyReferenceOperation propRef => propRef.Property.Type,
            IParameterReferenceOperation paramRef => paramRef.Parameter.Type,
            _ => null,
        };
        if (!Il2CppNullValueTypeSetterAnalyzer.IsIl2CppBoxedValueType(targetType, out var boxedValueType))
        {
            return;
        }

        if (!HasAccessibleParameterlessConstructor(boxedValueType, semanticModel, assignmentSyntax.Right.SpanStart))
        {
            return;
        }

        var nonNullableType = boxedValueType.WithNullableAnnotation(NullableAnnotation.NotAnnotated);
        var typeDisplay = nonNullableType.ToMinimalDisplayString(semanticModel, assignmentSyntax.Right.SpanStart);
        context.RegisterCodeFix(
            CodeAction.Create(
                title: $"Replace with 'new {typeDisplay}()'",
                createChangedDocument: ct => ReplaceWithNewAsync(context.Document, assignmentSyntax.Right, typeDisplay, ct),
                equivalenceKey: EquivalenceKey),
            diagnostic);
    }

    private static bool HasAccessibleParameterlessConstructor(
        INamedTypeSymbol type,
        SemanticModel semanticModel,
        int position)
    {
        foreach (var ctor in type.InstanceConstructors)
        {
            if (ctor.Parameters.Length == 0 &&
                semanticModel.IsAccessible(position, ctor))
            {
                return true;
            }
        }

        return false;
    }

    private static async Task<Document> ReplaceWithNewAsync(
        Document document,
        ExpressionSyntax targetExpr,
        string typeDisplay,
        CancellationToken cancellationToken)
    {
        var root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is null)
        {
            return document;
        }

        var replacement = SyntaxFactory.ParseExpression($"new {typeDisplay}()")
            .WithLeadingTrivia(targetExpr.GetLeadingTrivia())
            .WithTrailingTrivia(targetExpr.GetTrailingTrivia());

        return document.WithSyntaxRoot(root.ReplaceNode(targetExpr, replacement));
    }
}
