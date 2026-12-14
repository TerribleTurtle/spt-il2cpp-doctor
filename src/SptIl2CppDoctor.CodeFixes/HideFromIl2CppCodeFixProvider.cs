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

[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(HideFromIl2CppCodeFixProvider)), Shared]
public sealed class HideFromIl2CppCodeFixProvider : CodeFixProvider
{
    private const string EquivalenceKey = "SPTIL012_AddHideFromIl2CppAttribute";
    private const string HideFromIl2CppNamespace = "Il2CppInterop.Runtime.Attributes";
    private const string HideFromIl2CppShortName = "HideFromIl2Cpp";
    private const string HideFromIl2CppFullName = "Il2CppInterop.Runtime.Attributes.HideFromIl2Cpp";
    private const string HideFromIl2CppMetadataName = "HideFromIl2CppAttribute";

    public override ImmutableArray<string> FixableDiagnosticIds =>
        ImmutableArray.Create(DiagnosticDescriptors.Sptil012UnsupportedIl2CppExportSignature.Id);

    public override FixAllProvider GetFixAllProvider() => WellKnownFixAllProviders.BatchFixer;

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var root = await context.Document.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false);
        if (root is null)
        {
            return;
        }

        var diagnostic = context.Diagnostics[0];
        var memberDecl = FindTargetMemberDeclaration(root, diagnostic.Location.SourceSpan);
        if (memberDecl is null)
        {
            return;
        }

        context.RegisterCodeFix(
            CodeAction.Create(
                title: "Add '[HideFromIl2Cpp]' attribute",
                createChangedDocument: ct => AddHideFromIl2CppAsync(context.Document, memberDecl, ct),
                equivalenceKey: EquivalenceKey),
            diagnostic);
    }

    private static MemberDeclarationSyntax? FindTargetMemberDeclaration(SyntaxNode root, TextSpan span)
    {
        var node = root.FindNode(span, getInnermostNodeForTie: true);
        for (var current = node; current is not null; current = current.Parent)
        {
            if (current is MethodDeclarationSyntax or
                BasePropertyDeclarationSyntax or
                EventDeclarationSyntax or
                EventFieldDeclarationSyntax)
            {
                return (MemberDeclarationSyntax)current;
            }

            if (current is BaseTypeDeclarationSyntax)
            {
                break;
            }
        }

        return null;
    }

    private static async Task<Document> AddHideFromIl2CppAsync(
        Document document,
        MemberDeclarationSyntax memberDecl,
        CancellationToken cancellationToken)
    {
        var root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        var semanticModel = await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
        if (root is null || semanticModel is null)
        {
            return document;
        }

        var sourceText = await document.GetTextAsync(cancellationToken).ConfigureAwait(false);
        var newline = DetectNewLine(root, sourceText);

        var attributeSyntax = BuildHideFromIl2CppAttributeSyntax(semanticModel, memberDecl.SpanStart);
        var decoratedMember = DecorateMemberWithAttribute(memberDecl, attributeSyntax, sourceText, newline);

        return document.WithSyntaxRoot(root.ReplaceNode(memberDecl, decoratedMember));
    }

    private static AttributeSyntax BuildHideFromIl2CppAttributeSyntax(SemanticModel semanticModel, int position)
    {
        // Use short '[HideFromIl2Cpp]' when Il2CppInterop.Runtime.Attributes is already in scope and no short-name
        // symbol shadows it; otherwise emit qualified '[Il2CppInterop.Runtime.Attributes.HideFromIl2Cpp]' locally so
        // WellKnownFixAllProviders.BatchFixer never hits Roslyn TextChangeMerger's >=3-insertion top-of-file drop.
        var existingAttrLookup = semanticModel.LookupSymbols(position, name: HideFromIl2CppMetadataName);
        var shortLookup = semanticModel.LookupSymbols(position, name: HideFromIl2CppShortName);

        if (shortLookup.Length == 0 &&
            existingAttrLookup.Length == 1 &&
            existingAttrLookup[0] is INamedTypeSymbol existingType &&
            Il2CppSymbols.IsExactType(existingType, HideFromIl2CppNamespace, HideFromIl2CppMetadataName))
        {
            return SyntaxFactory.Attribute(SyntaxFactory.IdentifierName(HideFromIl2CppShortName));
        }

        var rootNsLookup = semanticModel.LookupNamespacesAndTypes(position, name: "Il2CppInterop");
        var qualifiedName = rootNsLookup.Length == 1 &&
                            rootNsLookup[0] is INamespaceSymbol { Name: "Il2CppInterop", ContainingNamespace.IsGlobalNamespace: true }
            ? HideFromIl2CppFullName
            : $"global::{HideFromIl2CppFullName}";

        return SyntaxFactory.Attribute(SyntaxFactory.ParseName(qualifiedName));
    }

    private static MemberDeclarationSyntax DecorateMemberWithAttribute(
        MemberDeclarationSyntax memberDecl,
        AttributeSyntax attribute,
        SourceText sourceText,
        string newline)
    {
        var rawAttrList = SyntaxFactory.AttributeList(SyntaxFactory.SingletonSeparatedList(attribute));

        if (memberDecl.AttributeLists.Count > 0)
        {
            var lastAttrList = memberDecl.AttributeLists[memberDecl.AttributeLists.Count - 1];
            var memberIndent = GetLineIndentation(sourceText, lastAttrList.GetFirstToken().SpanStart);
            var appended = rawAttrList
                .WithLeadingTrivia(SyntaxFactory.Whitespace(memberIndent))
                .WithTrailingTrivia(SyntaxFactory.EndOfLine(newline));

            if (!lastAttrList.GetTrailingTrivia().Any(SyntaxKind.EndOfLineTrivia))
            {
                var updatedLast = lastAttrList.WithTrailingTrivia(
                    lastAttrList.GetTrailingTrivia().Add(SyntaxFactory.EndOfLine(newline)));
                var updatedMember = memberDecl
                    .WithAttributeLists(memberDecl.AttributeLists.Replace(lastAttrList, updatedLast).Add(appended));
                var refreshedToken = updatedMember.AttributeLists[updatedMember.AttributeLists.Count - 1].CloseBracketToken.GetNextToken();
                if (refreshedToken != default)
                {
                    updatedMember = updatedMember.ReplaceToken(
                        refreshedToken,
                        refreshedToken.WithLeadingTrivia(SyntaxFactory.Whitespace(memberIndent)));
                }

                return updatedMember;
            }

            return memberDecl.WithAttributeLists(memberDecl.AttributeLists.Add(appended));
        }

        var firstToken = memberDecl.GetFirstToken();
        var memberLineIndent = GetLineIndentation(sourceText, firstToken.SpanStart);
        var placedAttrList = rawAttrList
            .WithLeadingTrivia(firstToken.LeadingTrivia)
            .WithTrailingTrivia(SyntaxFactory.EndOfLine(newline));

        var memberWithIndentOnly = memberDecl.ReplaceToken(
            firstToken,
            firstToken.WithLeadingTrivia(SyntaxFactory.Whitespace(memberLineIndent)));

        return memberWithIndentOnly.WithAttributeLists(SyntaxFactory.SingletonList(placedAttrList));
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
