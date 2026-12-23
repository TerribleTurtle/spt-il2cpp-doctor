using System.Collections.Immutable;
using System.Composition;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using SptIl2CppDoctor.Analyzers;

namespace SptIl2CppDoctor.CodeFixes;

[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(Il2CppTaskAsManagedCodeFixProvider)), Shared]
public sealed class Il2CppTaskAsManagedCodeFixProvider : CodeFixProvider
{
    private const string EquivalenceKey = "SPTIL023_WrapWithAsManaged";
    private const string Il2CppTasksNamespace = "Il2CppSystem.Threading.Tasks";
    private const string Il2CppCompilerServicesNamespace = "Il2CppSystem.Runtime.CompilerServices";
    private const string SptIl2CppReflectionNamespace = "SPTushonka.Reflection.Il2Cpp";
    private const string TaskExtensionsShortName = "Il2CppTaskExtensions";
    private const string TaskExtensionsFullName = "SPTushonka.Reflection.Il2Cpp.Il2CppTaskExtensions";

    public override ImmutableArray<string> FixableDiagnosticIds =>
        ImmutableArray.Create(DiagnosticDescriptors.Sptil023BareAwaitOnIl2CppTask.Id);

    public override FixAllProvider GetFixAllProvider() => WellKnownFixAllProviders.BatchFixer;

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var root = await context.Document.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false);
        if (root is null)
        {
            return;
        }

        var diagnostic = context.Diagnostics[0];
        var awaitExpr = FindTargetAwaitExpression(root, diagnostic.Location.SourceSpan);
        if (awaitExpr is null)
        {
            return;
        }

        var semanticModel = await context.Document.GetSemanticModelAsync(context.CancellationToken).ConfigureAwait(false);
        if (semanticModel is null || !HasIl2CppTaskExtensions(semanticModel.Compilation))
        {
            return;
        }

        var targetTaskExpr = ResolveTargetTaskExpression(awaitExpr.Expression, semanticModel, context.CancellationToken);
        if (targetTaskExpr is null)
        {
            return;
        }

        context.RegisterCodeFix(
            CodeAction.Create(
                title: "Call '.AsManaged()' before awaiting",
                createChangedDocument: ct => WrapWithAsManagedAsync(context.Document, targetTaskExpr, ct),
                equivalenceKey: EquivalenceKey),
            diagnostic);
    }

    private static AwaitExpressionSyntax? FindTargetAwaitExpression(SyntaxNode root, TextSpan diagnosticSpan)
    {
        var node = root.FindNode(diagnosticSpan, getInnermostNodeForTie: true);
        for (var current = node; current is not null; current = current.Parent)
        {
            if (current is AwaitExpressionSyntax awaitExpr && awaitExpr.Span == diagnosticSpan)
            {
                return awaitExpr;
            }
        }

        return node.FirstAncestorOrSelf<AwaitExpressionSyntax>();
    }

    private static bool HasIl2CppTaskExtensions(Compilation compilation)
    {
        var extType = compilation.GetTypeByMetadataName(TaskExtensionsFullName);
        if (extType is null)
        {
            return false;
        }

        foreach (var member in extType.GetMembers("AsManaged"))
        {
            if (member is IMethodSymbol { IsStatic: true })
            {
                return true;
            }
        }

        return false;
    }

    private static ExpressionSyntax? ResolveTargetTaskExpression(
        ExpressionSyntax awaitedExpr,
        SemanticModel semanticModel,
        CancellationToken cancellationToken)
    {
        var awaitedType = semanticModel.GetTypeInfo(awaitedExpr, cancellationToken).Type as INamedTypeSymbol;
        if (awaitedType is null || awaitedType.TypeKind == TypeKind.Error)
        {
            return null;
        }

        if (IsIl2CppTaskType(awaitedType))
        {
            return awaitedExpr;
        }

        if (!IsIl2CppConfiguredTaskAwaitableType(awaitedType))
        {
            return null;
        }

        // Only rewrite direct `task.ConfigureAwait(bool)` chains; decline pre-stored ConfiguredTaskAwaitable locals.
        var unwrapped = UnwrapParentheses(awaitedExpr);
        if (unwrapped is not InvocationExpressionSyntax invocation ||
            invocation.Expression is not MemberAccessExpressionSyntax memberAccess ||
            !string.Equals(memberAccess.Name.Identifier.ValueText, "ConfigureAwait", StringComparison.Ordinal))
        {
            return null;
        }

        if (semanticModel.GetSymbolInfo(invocation, cancellationToken).Symbol is not IMethodSymbol configureMethod ||
            !IsIl2CppTaskType(configureMethod.ContainingType))
        {
            return null;
        }

        var receiverType = semanticModel.GetTypeInfo(memberAccess.Expression, cancellationToken).Type as INamedTypeSymbol;
        return receiverType is not null && IsIl2CppTaskType(receiverType)
            ? memberAccess.Expression
            : null;
    }

    private static async Task<Document> WrapWithAsManagedAsync(
        Document document,
        ExpressionSyntax targetTaskExpr,
        CancellationToken cancellationToken)
    {
        var root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        var semanticModel = await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
        if (root is null || semanticModel is null)
        {
            return document;
        }

        var taskType = semanticModel.GetTypeInfo(targetTaskExpr, cancellationToken).Type as INamedTypeSymbol;
        var innerExpr = targetTaskExpr.WithoutTrivia();

        ExpressionSyntax replacement;
        if (taskType is not null && IsAsManagedExtensionInScope(semanticModel, targetTaskExpr.SpanStart, taskType))
        {
            var receiver = NeedsParenthesesForMemberAccess(innerExpr)
                ? SyntaxFactory.ParenthesizedExpression(innerExpr)
                : innerExpr;

            replacement = SyntaxFactory.InvocationExpression(
                SyntaxFactory.MemberAccessExpression(
                    SyntaxKind.SimpleMemberAccessExpression,
                    receiver,
                    SyntaxFactory.IdentifierName("AsManaged")),
                SyntaxFactory.ArgumentList());
        }
        else
        {
            var extensionsDisplay = ResolveTaskExtensionsDisplay(semanticModel, targetTaskExpr.SpanStart);
            var targetMethodExpr = SyntaxFactory.ParseExpression($"{extensionsDisplay}.AsManaged");
            replacement = SyntaxFactory.InvocationExpression(
                targetMethodExpr,
                SyntaxFactory.ArgumentList(
                    SyntaxFactory.SingletonSeparatedList(SyntaxFactory.Argument(innerExpr))));
        }

        replacement = replacement.WithTriviaFrom(targetTaskExpr);
        return document.WithSyntaxRoot(root.ReplaceNode(targetTaskExpr, replacement));
    }

    private static bool IsAsManagedExtensionInScope(
        SemanticModel semanticModel,
        int position,
        INamedTypeSymbol taskType)
    {
        var lookup = semanticModel.LookupSymbols(
            position,
            container: taskType,
            name: "AsManaged",
            includeReducedExtensionMethods: true);

        return lookup.Length > 0 &&
               lookup.All(static s =>
                   s is IMethodSymbol method &&
                   Il2CppSymbols.IsExactType(method.ContainingType, SptIl2CppReflectionNamespace, TaskExtensionsShortName));
    }

    private static string ResolveTaskExtensionsDisplay(SemanticModel semanticModel, int position)
    {
        // Resolve locally with zero top-of-file 'using' edits so WellKnownFixAllProviders.BatchFixer never collides.
        var shortLookup = semanticModel.LookupSymbols(position, name: TaskExtensionsShortName);
        if (shortLookup.Length == 1 &&
            shortLookup[0] is INamedTypeSymbol extType &&
            Il2CppSymbols.IsExactType(extType, SptIl2CppReflectionNamespace, TaskExtensionsShortName))
        {
            return TaskExtensionsShortName;
        }

        var rootNsLookup = semanticModel.LookupNamespacesAndTypes(position, name: "SPTushonka");
        var rootSymbolLookup = semanticModel.LookupSymbols(position, name: "SPTushonka");
        var hasNonNamespaceShadow = rootSymbolLookup.Any(static s => s.Kind != SymbolKind.Namespace);
        if (!hasNonNamespaceShadow &&
            rootNsLookup.Length == 1 &&
            rootNsLookup[0] is INamespaceSymbol { Name: "SPTushonka", ContainingNamespace.IsGlobalNamespace: true })
        {
            return TaskExtensionsFullName;
        }

        return $"global::{TaskExtensionsFullName}";
    }

    private static bool NeedsParenthesesForMemberAccess(ExpressionSyntax expr)
    {
        return expr switch
        {
            SimpleNameSyntax => false,
            MemberAccessExpressionSyntax => false,
            InvocationExpressionSyntax => false,
            ElementAccessExpressionSyntax => false,
            ParenthesizedExpressionSyntax => false,
            ThisExpressionSyntax => false,
            BaseExpressionSyntax => false,
            ObjectCreationExpressionSyntax => false,
            PostfixUnaryExpressionSyntax postfix when postfix.IsKind(SyntaxKind.SuppressNullableWarningExpression) => false,
            _ => true,
        };
    }

    private static ExpressionSyntax UnwrapParentheses(ExpressionSyntax expr)
    {
        var current = expr;
        while (current is ParenthesizedExpressionSyntax paren)
        {
            current = paren.Expression;
        }

        return current;
    }

    private static bool IsIl2CppTaskType(INamedTypeSymbol type)
    {
        var original = type.OriginalDefinition;
        return Il2CppSymbols.IsExactType(original, Il2CppTasksNamespace, "Task") ||
               Il2CppSymbols.IsExactType(original, Il2CppTasksNamespace, "Task`1") ||
               Il2CppSymbols.InheritsFrom(type, Il2CppTasksNamespace, "Task");
    }

    private static bool IsIl2CppConfiguredTaskAwaitableType(INamedTypeSymbol type)
    {
        var original = type.OriginalDefinition;
        return Il2CppSymbols.IsExactType(original, Il2CppCompilerServicesNamespace, "ConfiguredTaskAwaitable") ||
               Il2CppSymbols.IsExactType(original, Il2CppCompilerServicesNamespace, "ConfiguredTaskAwaitable`1");
    }
}
