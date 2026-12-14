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

[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(DerivedConstructorBodyCodeFixProvider)), Shared]
public sealed class DerivedConstructorBodyCodeFixProvider : CodeFixProvider
{
    private const string EquivalenceKey = "SPTIL020_InsertDerivedConstructorBody";
    private const string ClassInjectorNamespace = "Il2CppInterop.Runtime.Injection";
    private const string ClassInjectorShortName = "ClassInjector";
    private const string ClassInjectorFullName = "Il2CppInterop.Runtime.Injection.ClassInjector";

    public override ImmutableArray<string> FixableDiagnosticIds =>
        ImmutableArray.Create(DiagnosticDescriptors.Sptil020MissingDerivedConstructorBody.Id);

    public override FixAllProvider GetFixAllProvider() => WellKnownFixAllProviders.BatchFixer;

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var root = await context.Document.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false);
        if (root is null)
        {
            return;
        }

        var diagnostic = context.Diagnostics[0];
        var ctorDecl = root
            .FindNode(diagnostic.Location.SourceSpan, getInnermostNodeForTie: true)
            .FirstAncestorOrSelf<ConstructorDeclarationSyntax>();
        if (ctorDecl is null || ctorDecl.Body is null)
        {
            return;
        }

        var semanticModel = await context.Document.GetSemanticModelAsync(context.CancellationToken).ConfigureAwait(false);
        if (semanticModel?.GetDeclaredSymbol(ctorDecl, context.CancellationToken) is not IMethodSymbol ctorSymbol)
        {
            return;
        }

        // Single-(IntPtr) wrapping constructors are owned by SPTIL010.
        if (ctorSymbol.Parameters.Length == 1 &&
            ctorSymbol.Parameters[0].RefKind == RefKind.None &&
            ctorSymbol.Parameters[0].Type.SpecialType == SpecialType.System_IntPtr)
        {
            return;
        }

        // Decline cleanly if the constructor body already calls DerivedConstructorBody (directly or via a same-assembly helper/local function).
        if (BodyContainsDerivedConstructorBodyCall(ctorDecl.Body, semanticModel, context.CancellationToken))
        {
            return;
        }

        context.RegisterCodeFix(
            CodeAction.Create(
                title: "Call 'ClassInjector.DerivedConstructorBody(this)'",
                createChangedDocument: ct => InsertDerivedConstructorBodyAsync(context.Document, ctorDecl, ct),
                equivalenceKey: EquivalenceKey),
            diagnostic);
    }

    private static bool BodyContainsDerivedConstructorBodyCall(
        BlockSyntax body,
        SemanticModel semanticModel,
        CancellationToken cancellationToken)
    {
        var visited = new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default);
        return NodeContainsDerivedConstructorBodyCall(body, semanticModel, semanticModel.Compilation, visited, cancellationToken);
    }

    private static bool NodeContainsDerivedConstructorBodyCall(
        SyntaxNode rootNode,
        SemanticModel semanticModel,
        Compilation compilation,
        HashSet<IMethodSymbol> visited,
        CancellationToken cancellationToken)
    {
        foreach (var invocation in rootNode.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            if (semanticModel.GetSymbolInfo(invocation, cancellationToken).Symbol is not IMethodSymbol method)
            {
                continue;
            }

            if (string.Equals(method.Name, "DerivedConstructorBody", StringComparison.Ordinal) &&
                Il2CppSymbols.IsExactType(method.ContainingType, ClassInjectorNamespace, ClassInjectorShortName))
            {
                return true;
            }

            var original = method.OriginalDefinition;
            if (original.MethodKind is not (MethodKind.Ordinary or MethodKind.LocalFunction) ||
                !SymbolEqualityComparer.Default.Equals(original.ContainingAssembly, compilation.Assembly))
            {
                continue;
            }

            var target = original.PartialImplementationPart ?? original;
            if (!visited.Add(target))
            {
                continue;
            }

            foreach (var syntaxRef in target.DeclaringSyntaxReferences)
            {
                var syntax = syntaxRef.GetSyntax(cancellationToken);
                var targetModel = ReferenceEquals(syntax.SyntaxTree, semanticModel.SyntaxTree)
                    ? semanticModel
                    : compilation.GetSemanticModel(syntax.SyntaxTree);
                if (NodeContainsDerivedConstructorBodyCall(syntax, targetModel, compilation, visited, cancellationToken))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static async Task<Document> InsertDerivedConstructorBodyAsync(
        Document document,
        ConstructorDeclarationSyntax ctorDecl,
        CancellationToken cancellationToken)
    {
        var root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        var semanticModel = await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
        if (root is null || semanticModel is null || ctorDecl.Body is null)
        {
            return document;
        }

        var sourceText = await document.GetTextAsync(cancellationToken).ConfigureAwait(false);
        var newline = DetectNewLine(root, sourceText);
        var ctorIndent = GetLineIndentation(sourceText, ctorDecl.GetFirstToken().SpanStart);
        var body = ctorDecl.Body;

        var classInjectorDisplay = ResolveClassInjectorDisplay(semanticModel, body.OpenBraceToken.Span.End);
        var statement = SyntaxFactory.ParseStatement($"{classInjectorDisplay}.DerivedConstructorBody(this);");

        var updatedBody = InsertStatementAtStartOfBlock(body, statement, sourceText, newline, ctorIndent);
        var updatedCtor = ctorDecl.WithBody(updatedBody);
        return document.WithSyntaxRoot(root.ReplaceNode(ctorDecl, updatedCtor));
    }

    private static string ResolveClassInjectorDisplay(SemanticModel semanticModel, int position)
    {
        // Resolve locally with zero top-of-file 'using' edits so WellKnownFixAllProviders.BatchFixer never collides.
        var shortLookup = semanticModel.LookupSymbols(position, name: ClassInjectorShortName);
        if (shortLookup.Length == 1 &&
            shortLookup[0] is INamedTypeSymbol classInjectorType &&
            Il2CppSymbols.IsExactType(classInjectorType, ClassInjectorNamespace, ClassInjectorShortName))
        {
            return ClassInjectorShortName;
        }

        var rootNsLookup = semanticModel.LookupNamespacesAndTypes(position, name: "Il2CppInterop");
        var rootSymbolLookup = semanticModel.LookupSymbols(position, name: "Il2CppInterop");
        var hasNonNamespaceShadow = rootSymbolLookup.Any(static s => s.Kind != SymbolKind.Namespace);
        if (!hasNonNamespaceShadow &&
            rootNsLookup.Length == 1 &&
            rootNsLookup[0] is INamespaceSymbol { Name: "Il2CppInterop", ContainingNamespace.IsGlobalNamespace: true })
        {
            return ClassInjectorFullName;
        }

        return $"global::{ClassInjectorFullName}";
    }

    private static BlockSyntax InsertStatementAtStartOfBlock(
        BlockSyntax body,
        StatementSyntax statement,
        SourceText sourceText,
        string newline,
        string ctorIndent)
    {
        var openBraceLine = sourceText.Lines.GetLineFromPosition(body.OpenBraceToken.SpanStart);
        var openBraceStartsLine = IsOnlyWhitespaceBeforeTokenOnLine(openBraceLine, body.OpenBraceToken.SpanStart);
        var braceIndent = openBraceStartsLine
            ? GetLineIndentation(sourceText, body.OpenBraceToken.SpanStart)
            : ctorIndent;

        string statementIndent;
        if (body.Statements.Count > 0)
        {
            var firstStmtStart = body.Statements[0].GetFirstToken().SpanStart;
            var firstStmtLine = sourceText.Lines.GetLineFromPosition(firstStmtStart);
            statementIndent = firstStmtLine.LineNumber == openBraceLine.LineNumber
                ? braceIndent + "    "
                : GetNonEmptyOrFallbackIndentation(sourceText, firstStmtStart, braceIndent + "    ");
        }
        else
        {
            statementIndent = braceIndent + "    ";
        }

        var insertedStmt = statement
            .WithLeadingTrivia(SyntaxFactory.Whitespace(statementIndent))
            .WithTrailingTrivia(SyntaxFactory.EndOfLine(newline));

        if (body.Statements.Count == 0)
        {
            var openHasNewline = body.OpenBraceToken.TrailingTrivia.Any(SyntaxKind.EndOfLineTrivia);
            var closeHasNewline = body.CloseBraceToken.LeadingTrivia.Any(SyntaxKind.EndOfLineTrivia);

            var openTrailing = openHasNewline
                ? body.OpenBraceToken.TrailingTrivia
                : TrimTrailingWhitespaceOnly(body.OpenBraceToken.TrailingTrivia).Add(SyntaxFactory.EndOfLine(newline));

            SyntaxTriviaList closeLeading;
            if (openHasNewline || closeHasNewline)
            {
                closeLeading = body.CloseBraceToken.LeadingTrivia;
            }
            else
            {
                var preservedComments = body.CloseBraceToken.LeadingTrivia
                    .Where(static t => !t.IsKind(SyntaxKind.WhitespaceTrivia))
                    .ToList();
                var closeList = new List<SyntaxTrivia>(preservedComments.Count + 3);
                if (preservedComments.Count > 0)
                {
                    closeList.Add(SyntaxFactory.Whitespace(statementIndent));
                    closeList.AddRange(preservedComments);
                    closeList.Add(SyntaxFactory.EndOfLine(newline));
                }

                closeList.Add(SyntaxFactory.Whitespace(braceIndent));
                closeLeading = SyntaxFactory.TriviaList(closeList);
            }

            return body
                .WithOpenBraceToken(body.OpenBraceToken.WithTrailingTrivia(openTrailing))
                .WithStatements(SyntaxFactory.SingletonList(insertedStmt))
                .WithCloseBraceToken(body.CloseBraceToken.WithLeadingTrivia(closeLeading));
        }

        if (body.OpenBraceToken.TrailingTrivia.Any(SyntaxKind.EndOfLineTrivia))
        {
            return body.WithStatements(body.Statements.Insert(0, insertedStmt));
        }

        // Single-line non-empty block, e.g. '{ _ready = true; }'
        var updatedOpenBrace = body.OpenBraceToken.WithTrailingTrivia(
            TrimTrailingWhitespaceOnly(body.OpenBraceToken.TrailingTrivia).Add(SyntaxFactory.EndOfLine(newline)));

        var statements = body.Statements;
        var firstStmt = statements[0];
        var firstToken = firstStmt.GetFirstToken();
        var adjustedFirstLeading = firstToken.LeadingTrivia.All(static t => t.IsKind(SyntaxKind.WhitespaceTrivia))
            ? SyntaxFactory.TriviaList(SyntaxFactory.Whitespace(statementIndent))
            : firstToken.LeadingTrivia.Insert(0, SyntaxFactory.Whitespace(statementIndent));
        statements = statements.Replace(firstStmt, firstStmt.ReplaceToken(firstToken, firstToken.WithLeadingTrivia(adjustedFirstLeading)));

        var closeBrace = body.CloseBraceToken;
        var lastStmt = statements[statements.Count - 1];
        if (!lastStmt.GetTrailingTrivia().Any(SyntaxKind.EndOfLineTrivia) &&
            !closeBrace.LeadingTrivia.Any(SyntaxKind.EndOfLineTrivia))
        {
            var lastToken = lastStmt.GetLastToken();
            var updatedLastTrailing = TrimTrailingWhitespaceOnly(lastToken.TrailingTrivia).Add(SyntaxFactory.EndOfLine(newline));
            statements = statements.Replace(lastStmt, lastStmt.ReplaceToken(lastToken, lastToken.WithTrailingTrivia(updatedLastTrailing)));

            var preservedClose = closeBrace.LeadingTrivia.Where(static t => !t.IsKind(SyntaxKind.WhitespaceTrivia)).ToList();
            var closeList = new List<SyntaxTrivia>(preservedClose.Count + 1);
            closeList.AddRange(preservedClose);
            closeList.Add(SyntaxFactory.Whitespace(braceIndent));
            closeBrace = closeBrace.WithLeadingTrivia(SyntaxFactory.TriviaList(closeList));
        }

        return body
            .WithOpenBraceToken(updatedOpenBrace)
            .WithStatements(statements.Insert(0, insertedStmt))
            .WithCloseBraceToken(closeBrace);
    }

    private static bool IsOnlyWhitespaceBeforeTokenOnLine(TextLine line, int tokenStart)
    {
        var lineText = line.ToString();
        var offset = tokenStart - line.Start;
        for (var i = 0; i < offset && i < lineText.Length; i++)
        {
            if (lineText[i] != ' ' && lineText[i] != '\t')
            {
                return false;
            }
        }

        return true;
    }

    private static SyntaxTriviaList TrimTrailingWhitespaceOnly(SyntaxTriviaList triviaList)
    {
        if (triviaList.Count == 0 || triviaList.Any(static t => !t.IsKind(SyntaxKind.WhitespaceTrivia)))
        {
            return triviaList;
        }

        return SyntaxTriviaList.Empty;
    }

    private static string DetectNewLine(SyntaxNode root, SourceText text)
    {
        foreach (var trivia in root.DescendantTrivia())
        {
            if (trivia.IsKind(SyntaxKind.EndOfLineTrivia))
            {
                return trivia.ToString();
            }
        }

        return text.ToString().IndexOf("\r\n", StringComparison.Ordinal) >= 0 ? "\r\n" : "\n";
    }

    private static string GetNonEmptyOrFallbackIndentation(SourceText text, int position, string fallback)
    {
        var indent = GetLineIndentation(text, position);
        return indent.Length > 0 ? indent : fallback;
    }

    private static string GetLineIndentation(SourceText text, int tokenStart)
    {
        var line = text.Lines.GetLineFromPosition(tokenStart);
        var lineText = line.ToString();
        var len = 0;
        while (len < lineText.Length && (lineText[len] == ' ' || lineText[len] == '\t'))
        {
            len++;
        }

        return lineText.Substring(0, len);
    }
}
