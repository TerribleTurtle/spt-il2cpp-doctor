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

[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(AttachToIl2CppUsingCodeFixProvider)), Shared]
public sealed class AttachToIl2CppUsingCodeFixProvider : CodeFixProvider
{
    private const string EquivalenceKey = "SPTIL019_DisposeAttachToIl2CppScope";

    public override ImmutableArray<string> FixableDiagnosticIds =>
        ImmutableArray.Create(DiagnosticDescriptors.Sptil019UndisposedIl2CppThreadScope.Id);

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
        if (semanticModel is null || !IsAttachToIl2CppCall(invocationSyntax, semanticModel, context.CancellationToken))
        {
            return;
        }

        // 1. Direct expression statement: 'MainThread.AttachToIl2Cpp();'
        if (invocationSyntax.Parent is ExpressionStatementSyntax bareStmt)
        {
            RegisterFix(context, diagnostic, ct => RewriteStatementToUsingAsync(context.Document, bareStmt, invocationSyntax, ct));
            return;
        }

        // 2. Explicit discard statement: '_ = MainThread.AttachToIl2Cpp();'
        if (invocationSyntax.Parent is AssignmentExpressionSyntax
            {
                RawKind: (int)SyntaxKind.SimpleAssignmentExpression
            } assign &&
            assign.Right == invocationSyntax &&
            assign.Parent is ExpressionStatementSyntax discardStmt &&
            semanticModel.GetOperation(assign.Left, context.CancellationToken) is IDiscardOperation)
        {
            RegisterFix(context, diagnostic, ct => RewriteStatementToUsingAsync(context.Document, discardStmt, invocationSyntax, ct));
            return;
        }

        // 3. Non-using local variable declaration: 'var scope = MainThread.AttachToIl2Cpp();' (including ternary/coalesce initializers)
        if (TryFindFixableLocalDeclaration(invocationSyntax, semanticModel, context.CancellationToken, out var localDecl))
        {
            RegisterFix(context, diagnostic, ct => AddUsingModifierToLocalDeclarationAsync(context.Document, localDecl!, ct));
            return;
        }

        // 4. Void lambda expression body: '() => MainThread.AttachToIl2Cpp()'
        if (invocationSyntax.Parent is AnonymousFunctionExpressionSyntax lambda &&
            lambda.ExpressionBody == invocationSyntax &&
            semanticModel.GetSymbolInfo(lambda, context.CancellationToken).Symbol is IMethodSymbol { ReturnsVoid: true })
        {
            RegisterFix(context, diagnostic, ct => RewriteVoidLambdaToBlockUsingAsync(context.Document, lambda, invocationSyntax, ct));
            return;
        }

        // 5. Void expression-bodied method or local function: 'void Work() => MainThread.AttachToIl2Cpp();'
        if (invocationSyntax.Parent is ArrowExpressionClauseSyntax arrow &&
            arrow.Expression == invocationSyntax &&
            IsVoidArrowBodyOwner(arrow.Parent, semanticModel, context.CancellationToken))
        {
            RegisterFix(context, diagnostic, ct => RewriteVoidArrowMemberToBlockUsingAsync(context.Document, arrow, invocationSyntax, ct));
        }
    }

    private static void RegisterFix(
        CodeFixContext context,
        Diagnostic diagnostic,
        Func<CancellationToken, Task<Document>> createChangedDocument)
    {
        context.RegisterCodeFix(
            CodeAction.Create(
                title: "Dispose 'MainThread.AttachToIl2Cpp()' scope with 'using'",
                createChangedDocument: createChangedDocument,
                equivalenceKey: EquivalenceKey),
            diagnostic);
    }

    private static bool IsAttachToIl2CppCall(
        InvocationExpressionSyntax invocationSyntax,
        SemanticModel semanticModel,
        CancellationToken cancellationToken)
    {
        if (semanticModel.GetSymbolInfo(invocationSyntax, cancellationToken).Symbol is not IMethodSymbol method)
        {
            return false;
        }

        return method.IsStatic &&
               method.Parameters.Length == 0 &&
               string.Equals(method.Name, "AttachToIl2Cpp", StringComparison.Ordinal) &&
               Il2CppSymbols.IsExactType(method.ContainingType, "SPTushonka.Reflection.Il2Cpp", "MainThread");
    }

    private static bool TryFindFixableLocalDeclaration(
        InvocationExpressionSyntax invocationSyntax,
        SemanticModel semanticModel,
        CancellationToken cancellationToken,
        out LocalDeclarationStatementSyntax? localDecl)
    {
        localDecl = null;
        var declarator = invocationSyntax.FirstAncestorOrSelf<VariableDeclaratorSyntax>();
        if (declarator?.Initializer is null ||
            !declarator.Initializer.Value.Span.Contains(invocationSyntax.Span) ||
            declarator.Parent is not VariableDeclarationSyntax varDecl ||
            varDecl.Variables.Count != 1 ||
            varDecl.Parent is not LocalDeclarationStatementSyntax candidateStmt)
        {
            return false;
        }

        // Avoid inner lambdas inside an outer local declaration ('Action a = () => ...') matching the outer declarator.
        for (SyntaxNode? cur = invocationSyntax; cur is not null && cur != declarator; cur = cur.Parent)
        {
            if (cur is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax)
            {
                return false;
            }
        }

        if (!candidateStmt.UsingKeyword.IsKind(SyntaxKind.None) ||
            candidateStmt.IsConst ||
            candidateStmt.Parent is not (BlockSyntax or GlobalStatementSyntax))
        {
            return false;
        }

        if (semanticModel.GetDeclaredSymbol(declarator, cancellationToken) is not ILocalSymbol localSymbol ||
            !IsValidUsingResourceType(localSymbol.Type))
        {
            return false;
        }

        if (IsLocalWrittenOrPassedByRefAfterDeclaration(localSymbol, candidateStmt, semanticModel, cancellationToken))
        {
            return false;
        }

        localDecl = candidateStmt;
        return true;
    }

    private static bool IsValidUsingResourceType(ITypeSymbol? type)
    {
        if (type is null || type.TypeKind == TypeKind.Error)
        {
            return false;
        }

        if (Il2CppSymbols.ImplementsInterface(type, "System", "IDisposable"))
        {
            return true;
        }

        return type is INamedTypeSymbol
               {
                   OriginalDefinition.SpecialType: SpecialType.System_Nullable_T,
                   TypeArguments.Length: 1
               } nullable &&
               Il2CppSymbols.ImplementsInterface(nullable.TypeArguments[0], "System", "IDisposable");
    }

    private static bool IsLocalWrittenOrPassedByRefAfterDeclaration(
        ILocalSymbol localSymbol,
        LocalDeclarationStatementSyntax declarationStmt,
        SemanticModel semanticModel,
        CancellationToken cancellationToken)
    {
        var scopeRoot = FindExecutableContainer(declarationStmt);
        var rootOp = semanticModel.GetOperation(scopeRoot, cancellationToken);
        if (rootOp is null)
        {
            return false;
        }

        foreach (var op in rootOp.Descendants())
        {
            if (op is not ILocalReferenceOperation localRef ||
                !SymbolEqualityComparer.Default.Equals(localRef.Local, localSymbol))
            {
                continue;
            }

            if (localRef.Parent is IAssignmentOperation assignOp && assignOp.Target == localRef)
            {
                return true;
            }

            if (localRef.Parent is IIncrementOrDecrementOperation)
            {
                return true;
            }

            if (localRef.Parent is IArgumentOperation { Parameter.RefKind: RefKind.Ref or RefKind.Out })
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsVoidArrowBodyOwner(
        SyntaxNode? owner,
        SemanticModel semanticModel,
        CancellationToken cancellationToken)
    {
        if (owner is not (MethodDeclarationSyntax or LocalFunctionStatementSyntax))
        {
            return false;
        }

        return semanticModel.GetDeclaredSymbol(owner, cancellationToken) is IMethodSymbol { ReturnsVoid: true };
    }

    private static async Task<Document> AddUsingModifierToLocalDeclarationAsync(
        Document document,
        LocalDeclarationStatementSyntax localDecl,
        CancellationToken cancellationToken)
    {
        var root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is null)
        {
            return document;
        }

        var firstToken = localDecl.GetFirstToken();
        var usingToken = SyntaxFactory.Token(
            firstToken.LeadingTrivia,
            SyntaxKind.UsingKeyword,
            SyntaxFactory.TriviaList(SyntaxFactory.Space));

        var strippedDecl = localDecl.ReplaceToken(firstToken, firstToken.WithLeadingTrivia(SyntaxTriviaList.Empty));
        var updatedDecl = strippedDecl.WithUsingKeyword(usingToken);

        return document.WithSyntaxRoot(root.ReplaceNode(localDecl, updatedDecl));
    }

    private static async Task<Document> RewriteStatementToUsingAsync(
        Document document,
        ExpressionStatementSyntax statement,
        InvocationExpressionSyntax invocationSyntax,
        CancellationToken cancellationToken)
    {
        var root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        var semanticModel = await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
        if (root is null || semanticModel is null)
        {
            return document;
        }

        var cleanInvocation = invocationSyntax.WithoutTrivia();

        if (statement.Parent is BlockSyntax or GlobalStatementSyntax)
        {
            var localName = ChooseBatchSafeScopeLocalName(invocationSyntax, semanticModel, cancellationToken);
            var usingLocalStmt = BuildUsingVarDeclarationStatement(
                localName,
                cleanInvocation,
                statement.GetLeadingTrivia(),
                statement.SemicolonToken);

            return document.WithSyntaxRoot(root.ReplaceNode(statement, usingLocalStmt));
        }

        // Embedded statement (e.g. unbraced 'if (cond) MainThread.AttachToIl2Cpp();' or unbraced switch case):
        // 'using var' is illegal without braces (CS1023 / CS8647), whereas 'using (MainThread.AttachToIl2Cpp()) { }' is valid.
        var emptyBlock = SyntaxFactory.Block()
            .WithOpenBraceToken(SyntaxFactory.Token(SyntaxTriviaList.Empty, SyntaxKind.OpenBraceToken, SyntaxFactory.TriviaList(SyntaxFactory.Space)))
            .WithCloseBraceToken(SyntaxFactory.Token(SyntaxTriviaList.Empty, SyntaxKind.CloseBraceToken, statement.GetTrailingTrivia()));

        var usingStmt = SyntaxFactory.UsingStatement(
            declaration: null,
            expression: cleanInvocation,
            statement: emptyBlock)
            .WithUsingKeyword(
                SyntaxFactory.Token(
                    statement.GetLeadingTrivia(),
                    SyntaxKind.UsingKeyword,
                    SyntaxFactory.TriviaList(SyntaxFactory.Space)))
            .WithCloseParenToken(
                SyntaxFactory.Token(
                    SyntaxTriviaList.Empty,
                    SyntaxKind.CloseParenToken,
                    SyntaxFactory.TriviaList(SyntaxFactory.Space)));

        return document.WithSyntaxRoot(root.ReplaceNode(statement, usingStmt));
    }

    private static async Task<Document> RewriteVoidLambdaToBlockUsingAsync(
        Document document,
        AnonymousFunctionExpressionSyntax lambda,
        InvocationExpressionSyntax invocationSyntax,
        CancellationToken cancellationToken)
    {
        var root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        var semanticModel = await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
        if (root is null || semanticModel is null)
        {
            return document;
        }

        var localName = ChooseBatchSafeScopeLocalName(invocationSyntax, semanticModel, cancellationToken);
        var block = BuildSingleLineUsingBlock(localName, invocationSyntax.WithoutTrivia(), invocationSyntax.GetTrailingTrivia());

        AnonymousFunctionExpressionSyntax updatedLambda = lambda switch
        {
            ParenthesizedLambdaExpressionSyntax parenLambda => parenLambda.WithExpressionBody(null).WithBlock(block),
            SimpleLambdaExpressionSyntax simpleLambda => simpleLambda.WithExpressionBody(null).WithBlock(block),
            _ => lambda,
        };

        return document.WithSyntaxRoot(root.ReplaceNode(lambda, updatedLambda));
    }

    private static async Task<Document> RewriteVoidArrowMemberToBlockUsingAsync(
        Document document,
        ArrowExpressionClauseSyntax arrow,
        InvocationExpressionSyntax invocationSyntax,
        CancellationToken cancellationToken)
    {
        var root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        var semanticModel = await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
        if (root is null || semanticModel is null || arrow.Parent is null)
        {
            return document;
        }

        var localName = ChooseBatchSafeScopeLocalName(invocationSyntax, semanticModel, cancellationToken);
        if (arrow.Parent is MethodDeclarationSyntax methodDecl)
        {
            var block = BuildSingleLineUsingBlock(localName, invocationSyntax.WithoutTrivia(), methodDecl.SemicolonToken.TrailingTrivia)
                .WithLeadingTrivia(SyntaxFactory.Space);
            var updatedMethod = methodDecl
                .WithParameterList(TrimTrailingWhitespaceOnParameterList(methodDecl.ParameterList))
                .WithExpressionBody(null)
                .WithSemicolonToken(default)
                .WithBody(block);
            return document.WithSyntaxRoot(root.ReplaceNode(methodDecl, updatedMethod));
        }

        if (arrow.Parent is LocalFunctionStatementSyntax localFunc)
        {
            var block = BuildSingleLineUsingBlock(localName, invocationSyntax.WithoutTrivia(), localFunc.SemicolonToken.TrailingTrivia)
                .WithLeadingTrivia(SyntaxFactory.Space);
            var updatedLocalFunc = localFunc
                .WithParameterList(TrimTrailingWhitespaceOnParameterList(localFunc.ParameterList))
                .WithExpressionBody(null)
                .WithSemicolonToken(default)
                .WithBody(block);
            return document.WithSyntaxRoot(root.ReplaceNode(localFunc, updatedLocalFunc));
        }

        return document;
    }

    private static ParameterListSyntax TrimTrailingWhitespaceOnParameterList(ParameterListSyntax paramList)
    {
        var close = paramList.CloseParenToken;
        if (close.TrailingTrivia.All(static t => t.IsKind(SyntaxKind.WhitespaceTrivia)))
        {
            return paramList.WithCloseParenToken(close.WithTrailingTrivia(SyntaxTriviaList.Empty));
        }

        return paramList;
    }

    private static BlockSyntax BuildSingleLineUsingBlock(
        string localName,
        InvocationExpressionSyntax cleanInvocation,
        SyntaxTriviaList closeBraceTrailingTrivia)
    {
        var semi = SyntaxFactory.Token(SyntaxTriviaList.Empty, SyntaxKind.SemicolonToken, SyntaxFactory.TriviaList(SyntaxFactory.Space));
        var usingLocalStmt = BuildUsingVarDeclarationStatement(localName, cleanInvocation, SyntaxTriviaList.Empty, semi);

        return SyntaxFactory.Block(usingLocalStmt)
            .WithOpenBraceToken(SyntaxFactory.Token(SyntaxTriviaList.Empty, SyntaxKind.OpenBraceToken, SyntaxFactory.TriviaList(SyntaxFactory.Space)))
            .WithCloseBraceToken(SyntaxFactory.Token(SyntaxTriviaList.Empty, SyntaxKind.CloseBraceToken, closeBraceTrailingTrivia));
    }

    private static LocalDeclarationStatementSyntax BuildUsingVarDeclarationStatement(
        string localName,
        InvocationExpressionSyntax cleanInvocation,
        SyntaxTriviaList leadingTrivia,
        SyntaxToken semicolonToken)
    {
        var declarator = SyntaxFactory.VariableDeclarator(SyntaxFactory.Identifier(localName).WithTrailingTrivia(SyntaxFactory.Space))
            .WithInitializer(
                SyntaxFactory.EqualsValueClause(cleanInvocation.WithLeadingTrivia(SyntaxFactory.Space)));

        var varDecl = SyntaxFactory.VariableDeclaration(
            SyntaxFactory.IdentifierName("var").WithTrailingTrivia(SyntaxFactory.Space),
            SyntaxFactory.SingletonSeparatedList(declarator));

        return SyntaxFactory.LocalDeclarationStatement(varDecl)
            .WithUsingKeyword(
                SyntaxFactory.Token(
                    leadingTrivia,
                    SyntaxKind.UsingKeyword,
                    SyntaxFactory.TriviaList(SyntaxFactory.Space)))
            .WithSemicolonToken(semicolonToken);
    }

    private static string ChooseBatchSafeScopeLocalName(
        InvocationExpressionSyntax targetInvocation,
        SemanticModel semanticModel,
        CancellationToken cancellationToken)
    {
        var container = FindExecutableContainer(targetInvocation);
        var usedNames = CollectDeclaredAndVisibleIdentifiers(container, targetInvocation.SpanStart, semanticModel);

        // Order all AttachToIl2Cpp invocations in the same executable container that synthesize a new 'using var' local
        // so FixAllProvider.BatchFixer deterministically assigns distinct names ('scope', 'scope2', ...) with zero CS0128/CS0136 collisions.
        var synthesizingCalls = new List<InvocationExpressionSyntax>();
        foreach (var inv in container.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            if (SynthesizesNewUsingLocal(inv, semanticModel, cancellationToken))
            {
                synthesizingCalls.Add(inv);
            }
        }

        synthesizingCalls.Sort(static (a, b) => a.SpanStart.CompareTo(b.SpanStart));
        var targetOrdinal = 0;
        for (var i = 0; i < synthesizingCalls.Count; i++)
        {
            if (synthesizingCalls[i] == targetInvocation)
            {
                targetOrdinal = i;
                break;
            }
        }

        var availableFound = 0;
        for (var suffix = 1; ; suffix++)
        {
            var candidate = suffix == 1 ? "scope" : $"scope{suffix}";
            if (usedNames.Contains(candidate))
            {
                continue;
            }

            if (availableFound == targetOrdinal)
            {
                return candidate;
            }

            availableFound++;
        }
    }

    private static bool SynthesizesNewUsingLocal(
        InvocationExpressionSyntax inv,
        SemanticModel semanticModel,
        CancellationToken cancellationToken)
    {
        if (!IsAttachToIl2CppCall(inv, semanticModel, cancellationToken))
        {
            return false;
        }

        if (inv.Parent is ExpressionStatementSyntax bareStmt &&
            bareStmt.Parent is BlockSyntax or GlobalStatementSyntax)
        {
            return true;
        }

        if (inv.Parent is AssignmentExpressionSyntax { RawKind: (int)SyntaxKind.SimpleAssignmentExpression } assign &&
            assign.Right == inv &&
            assign.Parent is ExpressionStatementSyntax discardStmt &&
            discardStmt.Parent is BlockSyntax or GlobalStatementSyntax &&
            semanticModel.GetOperation(assign.Left, cancellationToken) is IDiscardOperation)
        {
            return true;
        }

        if (inv.Parent is AnonymousFunctionExpressionSyntax lambda && lambda.ExpressionBody == inv)
        {
            return true;
        }

        if (inv.Parent is ArrowExpressionClauseSyntax arrow && arrow.Expression == inv)
        {
            return true;
        }

        return false;
    }

    private static HashSet<string> CollectDeclaredAndVisibleIdentifiers(
        SyntaxNode container,
        int position,
        SemanticModel semanticModel)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var sym in semanticModel.LookupSymbols(position))
        {
            if (!string.IsNullOrEmpty(sym.Name))
            {
                names.Add(sym.Name);
            }
        }

        foreach (var node in container.DescendantNodesAndSelf())
        {
            switch (node)
            {
                case ParameterSyntax p:
                    names.Add(p.Identifier.ValueText);
                    break;
                case VariableDeclaratorSyntax v:
                    names.Add(v.Identifier.ValueText);
                    break;
                case SingleVariableDesignationSyntax d:
                    names.Add(d.Identifier.ValueText);
                    break;
                case ForEachStatementSyntax fe:
                    names.Add(fe.Identifier.ValueText);
                    break;
                case LocalFunctionStatementSyntax lf:
                    names.Add(lf.Identifier.ValueText);
                    break;
                case CatchDeclarationSyntax cd when !cd.Identifier.IsKind(SyntaxKind.None):
                    names.Add(cd.Identifier.ValueText);
                    break;
            }
        }

        return names;
    }

    private static SyntaxNode FindExecutableContainer(SyntaxNode start)
    {
        for (var cur = start; cur is not null; cur = cur.Parent)
        {
            if (cur is BaseMethodDeclarationSyntax or AccessorDeclarationSyntax or CompilationUnitSyntax)
            {
                return cur;
            }
        }

        return start.SyntaxTree.GetRoot();
    }
}
