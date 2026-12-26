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

[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(AddDisposableActionCastCodeFixProvider)), Shared]
public sealed class AddDisposableActionCastCodeFixProvider : CodeFixProvider
{
    private const string EquivalenceKey = "SPTIL014_CastToIl2CppAction";

    public override ImmutableArray<string> FixableDiagnosticIds =>
        ImmutableArray.Create(DiagnosticDescriptors.Sptil014AddDisposableDelegateBinding.Id);

    public override FixAllProvider GetFixAllProvider() => WellKnownFixAllProviders.BatchFixer;

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var root = await context.Document.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false);
        if (root is null)
        {
            return;
        }

        var diagnostic = context.Diagnostics[0];
        var invocationSyntax = root
            .FindNode(diagnostic.Location.SourceSpan, getInnermostNodeForTie: true)
            .FirstAncestorOrSelf<InvocationExpressionSyntax>();
        if (invocationSyntax is null)
        {
            return;
        }

        var semanticModel = await context.Document.GetSemanticModelAsync(context.CancellationToken).ConfigureAwait(false);
        if (semanticModel?.GetOperation(invocationSyntax, context.CancellationToken) is not IInvocationOperation invocationOp)
        {
            return;
        }

        // AddDisposable(Il2CppSystem.Action) returns void, whereas AddDisposable<T>(T) returns T;
        // only offer the cast when the call's return value is discarded.
        if (!IsReturnValueDiscarded(invocationSyntax, invocationOp, semanticModel, context.CancellationToken))
        {
            return;
        }

        if (!TryLocateFixableDelegateArgument(
                invocationOp,
                semanticModel,
                context.CancellationToken,
                out var targetArgSyntax,
                out var needsNewSystemActionWrapper))
        {
            return;
        }

        if (!TryResolveIl2CppActionOverloadParameterName(
                invocationSyntax,
                invocationOp,
                semanticModel.Compilation,
                out var targetActionParameterName))
        {
            return;
        }

        context.RegisterCodeFix(
            CodeAction.Create(
                title: "Cast argument to 'Il2CppSystem.Action'",
                createChangedDocument: ct => ApplyCastAsync(
                    context.Document,
                    invocationSyntax,
                    targetArgSyntax!,
                    needsNewSystemActionWrapper,
                    targetActionParameterName,
                    ct),
                equivalenceKey: EquivalenceKey),
            diagnostic);
    }

    private static bool IsReturnValueDiscarded(
        InvocationExpressionSyntax invocationSyntax,
        IInvocationOperation invocationOp,
        SemanticModel semanticModel,
        CancellationToken cancellationToken)
    {
        if (invocationOp.Parent is IExpressionStatementOperation)
        {
            return true;
        }

        if (invocationOp.Parent is IAnonymousFunctionOperation { Symbol.ReturnsVoid: true })
        {
            return true;
        }

        if (invocationSyntax.Parent is ArrowExpressionClauseSyntax arrow &&
            arrow.Parent is not null &&
            semanticModel.GetDeclaredSymbol(arrow.Parent, cancellationToken) is IMethodSymbol { ReturnsVoid: true })
        {
            return true;
        }

        return false;
    }

    private static bool TryLocateFixableDelegateArgument(
        IInvocationOperation invocationOp,
        SemanticModel semanticModel,
        CancellationToken cancellationToken,
        out ArgumentSyntax? targetArgSyntax,
        out bool needsNewSystemActionWrapper)
    {
        targetArgSyntax = null;
        needsNewSystemActionWrapper = false;

        var targetMethod = invocationOp.TargetMethod;
        var originalMethod = targetMethod.OriginalDefinition;
        var paramCount = Math.Min(originalMethod.Parameters.Length, targetMethod.Parameters.Length);

        for (var i = 0; i < paramCount; i++)
        {
            if (originalMethod.Parameters[i].Type is not ITypeParameterSymbol { TypeParameterKind: TypeParameterKind.Method })
            {
                continue;
            }

            var boundType = targetMethod.Parameters[i].Type;
            if (boundType is not INamedTypeSymbol
                {
                    TypeKind: TypeKind.Delegate,
                    DelegateInvokeMethod: { ReturnsVoid: true, Parameters.Length: 0 }
                })
            {
                return false;
            }

            var expectedOriginalParam = originalMethod.Parameters[i];
            foreach (var argOp in invocationOp.Arguments)
            {
                if (argOp.Parameter is null ||
                    !SymbolEqualityComparer.Default.Equals(argOp.Parameter.OriginalDefinition, expectedOriginalParam) ||
                    argOp.Syntax is not ArgumentSyntax argSyntax)
                {
                    continue;
                }

                // Literal null / default delegates fail at runtime and cannot be wrapped in new System.Action(null).
                if (argOp.Value.ConstantValue is { HasValue: true, Value: null })
                {
                    return false;
                }

                targetArgSyntax = argSyntax;
                needsNewSystemActionWrapper = !CanCastDirectlyToIl2CppAction(
                    boundType,
                    argSyntax.Expression,
                    argOp.Value,
                    semanticModel,
                    cancellationToken);
                return true;
            }
        }

        return false;
    }

    private static bool CanCastDirectlyToIl2CppAction(
        ITypeSymbol boundType,
        ExpressionSyntax rawExpression,
        IOperation argumentValueOperation,
        SemanticModel semanticModel,
        CancellationToken cancellationToken)
    {
        if (!Il2CppSymbols.IsExactType(boundType, "System", "Action"))
        {
            return false;
        }

        // Method groups ('Cleanup') and classic anonymous methods ('delegate { ... }') cannot convert directly
        // to the Il2CppSystem.Action class without constructing System.Action first.
        if (argumentValueOperation is IDelegateCreationOperation { IsImplicit: true, Target: IMethodReferenceOperation })
        {
            return false;
        }

        var unwrapped = UnwrapParentheses(rawExpression);
        if (unwrapped is AnonymousMethodExpressionSyntax)
        {
            return false;
        }

        if (unwrapped is LambdaExpressionSyntax lambda)
        {
            return HasNaturalSystemActionTypeWhenUntargeted(lambda, semanticModel, cancellationToken);
        }

        var standaloneType = semanticModel.GetTypeInfo(unwrapped, cancellationToken).Type;
        return Il2CppSymbols.IsExactType(standaloneType, "System", "Action");
    }

    private static bool HasNaturalSystemActionTypeWhenUntargeted(
        LambdaExpressionSyntax lambda,
        SemanticModel semanticModel,
        CancellationToken cancellationToken)
    {
        // 'async () => ...' has natural delegate type Func<Task> (not System.Action) when untargeted under a class cast.
        if (!lambda.AsyncKeyword.IsKind(SyntaxKind.None) ||
            lambda is not ParenthesizedLambdaExpressionSyntax { ParameterList.Parameters.Count: 0 })
        {
            return false;
        }

        if (lambda.ExpressionBody is { } exprBody)
        {
            // '() => dict.Remove(k)' returns bool (natural type Func<bool>) when <Action> is stripped;
            // only void-returning invocation expressions keep natural type System.Action.
            var bodyType = semanticModel.GetTypeInfo(exprBody, cancellationToken).Type;
            return bodyType?.SpecialType == SpecialType.System_Void;
        }

        return lambda.Block is not null;
    }

    private static ExpressionSyntax UnwrapParentheses(ExpressionSyntax expression)
    {
        var current = expression;
        while (current is ParenthesizedExpressionSyntax paren)
        {
            current = paren.Expression;
        }

        return current;
    }

    private static bool TryResolveIl2CppActionOverloadParameterName(
        InvocationExpressionSyntax invocationSyntax,
        IInvocationOperation invocationOp,
        Compilation compilation,
        out string actionParameterName)
    {
        actionParameterName = string.Empty;
        var il2CppActionType = compilation.GetTypeByMetadataName("Il2CppSystem.Action");
        if (il2CppActionType is null)
        {
            return false;
        }

        // Extension-method call syntax (both reduced 'node.AddDisposable(cb)' with 1 syntax arg
        // and static 'Ext.AddDisposable(node, cb)' with 2 syntax args): verify static container has matching 2-arg overload.
        if (invocationOp.Instance is null && invocationOp.TargetMethod.IsExtensionMethod)
        {
            var container = invocationOp.TargetMethod.ContainingType;
            var isReducedSyntax =
                invocationOp.Arguments.Length == 2 &&
                !invocationSyntax.ArgumentList.Span.Contains(invocationOp.Arguments[0].Syntax.Span);
            var expectedSyntaxArgCount = isReducedSyntax ? 1 : 2;
            if (container is null ||
                invocationSyntax.ArgumentList.Arguments.Count != expectedSyntaxArgCount ||
                invocationOp.Arguments.Length != 2 ||
                invocationOp.TargetMethod.Parameters.Length != 2)
            {
                return false;
            }

            var expectedReceiverParamType = invocationOp.TargetMethod.Parameters[0].Type;
            foreach (var member in container.GetMembers("AddDisposable"))
            {
                if (member is IMethodSymbol { IsStatic: true, IsGenericMethod: false, Parameters.Length: 2 } candidate &&
                    SymbolEqualityComparer.Default.Equals(candidate.Parameters[0].Type, expectedReceiverParamType) &&
                    SymbolEqualityComparer.Default.Equals(candidate.Parameters[1].Type, il2CppActionType))
                {
                    actionParameterName = candidate.Parameters[1].Name;
                    return !string.IsNullOrWhiteSpace(actionParameterName);
                }
            }

            return false;
        }

        if (invocationSyntax.ArgumentList.Arguments.Count != 1)
        {
            return false;
        }

        var receiverType = invocationOp.Instance?.Type ?? invocationOp.TargetMethod.ContainingType;
        if (receiverType is not INamedTypeSymbol namedReceiver)
        {
            return false;
        }

        for (var cur = namedReceiver; cur is not null; cur = cur.BaseType)
        {
            if (TryFindInstanceIl2CppActionParameterName(cur, il2CppActionType, out actionParameterName))
            {
                return true;
            }
        }

        foreach (var iface in namedReceiver.AllInterfaces)
        {
            if (TryFindInstanceIl2CppActionParameterName(iface, il2CppActionType, out actionParameterName))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryFindInstanceIl2CppActionParameterName(
        INamedTypeSymbol type,
        INamedTypeSymbol il2CppActionType,
        out string parameterName)
    {
        parameterName = string.Empty;
        foreach (var member in type.GetMembers("AddDisposable"))
        {
            if (member is IMethodSymbol { IsStatic: false, IsGenericMethod: false, Parameters.Length: 1 } candidate &&
                SymbolEqualityComparer.Default.Equals(candidate.Parameters[0].Type, il2CppActionType))
            {
                parameterName = candidate.Parameters[0].Name;
                return !string.IsNullOrWhiteSpace(parameterName);
            }
        }

        return false;
    }

    private static async Task<Document> ApplyCastAsync(
        Document document,
        InvocationExpressionSyntax invocationSyntax,
        ArgumentSyntax targetArgSyntax,
        bool needsNewSystemActionWrapper,
        string targetActionParameterName,
        CancellationToken cancellationToken)
    {
        var root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is null)
        {
            return document;
        }

        var argIndex = invocationSyntax.ArgumentList.Arguments.IndexOf(targetArgSyntax);
        if (argIndex < 0)
        {
            return document;
        }

        var origExpr = targetArgSyntax.Expression;
        var cleanExpr = origExpr.WithoutTrivia();

        ExpressionSyntax operandExpr;
        if (!needsNewSystemActionWrapper)
        {
            operandExpr = RequiresParenthesesUnderCast(cleanExpr)
                ? SyntaxFactory.ParenthesizedExpression(cleanExpr)
                : cleanExpr;
        }
        else
        {
            operandExpr = SyntaxFactory.ObjectCreationExpression(
                SyntaxFactory.ParseTypeName("System.Action").WithLeadingTrivia(SyntaxFactory.Space),
                SyntaxFactory.ArgumentList(SyntaxFactory.SingletonSeparatedList(SyntaxFactory.Argument(cleanExpr))),
                initializer: null);
        }

        var preserveNamedArg = targetArgSyntax.NameColon is not null &&
                               invocationSyntax.ArgumentList.Arguments.Count > 1;

        var castExpr = SyntaxFactory.CastExpression(
                SyntaxFactory.ParseTypeName("Il2CppSystem.Action"),
                operandExpr)
            .WithLeadingTrivia(
                targetArgSyntax.NameColon is not null && !preserveNamedArg
                    ? targetArgSyntax.NameColon.GetLeadingTrivia().AddRange(origExpr.GetLeadingTrivia())
                    : origExpr.GetLeadingTrivia())
            .WithTrailingTrivia(origExpr.GetTrailingTrivia());

        var updatedArg = SyntaxFactory.Argument(castExpr)
            .WithRefKindKeyword(targetArgSyntax.RefKindKeyword)
            .WithLeadingTrivia(targetArgSyntax.GetLeadingTrivia())
            .WithTrailingTrivia(targetArgSyntax.GetTrailingTrivia());

        if (preserveNamedArg && targetArgSyntax.NameColon is { } oldNameColon)
        {
            var updatedNameColon = oldNameColon.WithName(
                SyntaxFactory.IdentifierName(targetActionParameterName).WithTriviaFrom(oldNameColon.Name));
            updatedArg = updatedArg.WithNameColon(updatedNameColon);
        }

        var updatedArgList = invocationSyntax.ArgumentList.WithArguments(
            invocationSyntax.ArgumentList.Arguments.Replace(targetArgSyntax, updatedArg));

        var strippedInvocationExpr = StripExplicitGenericArguments(invocationSyntax.Expression);
        var updatedInvocation = invocationSyntax
            .WithExpression(strippedInvocationExpr)
            .WithArgumentList(updatedArgList);

        return document.WithSyntaxRoot(root.ReplaceNode(invocationSyntax, updatedInvocation));
    }

    private static ExpressionSyntax StripExplicitGenericArguments(ExpressionSyntax expression)
    {
        if (expression is MemberAccessExpressionSyntax { Name: GenericNameSyntax memberGeneric } memberAccess)
        {
            var plainIdentifier = SyntaxFactory.IdentifierName(memberGeneric.Identifier)
                .WithTriviaFrom(memberGeneric);
            return memberAccess.WithName(plainIdentifier);
        }

        if (expression is GenericNameSyntax bareGeneric)
        {
            return SyntaxFactory.IdentifierName(bareGeneric.Identifier)
                .WithTriviaFrom(bareGeneric);
        }

        return expression;
    }

    private static bool RequiresParenthesesUnderCast(ExpressionSyntax expression)
    {
        return expression is not (
            IdentifierNameSyntax or
            GenericNameSyntax or
            MemberAccessExpressionSyntax or
            InvocationExpressionSyntax or
            ObjectCreationExpressionSyntax or
            ImplicitObjectCreationExpressionSyntax or
            ElementAccessExpressionSyntax or
            ParenthesizedExpressionSyntax or
            CastExpressionSyntax or
            PostfixUnaryExpressionSyntax or
            DefaultExpressionSyntax or
            LiteralExpressionSyntax);
    }
}
