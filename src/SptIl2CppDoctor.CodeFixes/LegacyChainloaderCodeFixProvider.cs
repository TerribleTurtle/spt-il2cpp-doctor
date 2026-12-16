using System.Collections.Immutable;
using System.Composition;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using SptIl2CppDoctor.Analyzers;

namespace SptIl2CppDoctor.CodeFixes;

[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(LegacyChainloaderCodeFixProvider)), Shared]
public sealed class LegacyChainloaderCodeFixProvider : CodeFixProvider
{
    private const string EquivalenceKey = "SPTIL022_ReplaceLegacyChainloader";
    private const string Il2CppNamespace = "BepInEx.Unity.IL2CPP";
    private const string Il2CppChainloaderShortName = "IL2CPPChainloader";
    private const string Il2CppChainloaderFullName = "BepInEx.Unity.IL2CPP.IL2CPPChainloader";

    public override ImmutableArray<string> FixableDiagnosticIds =>
        ImmutableArray.Create(DiagnosticDescriptors.Sptil022LegacyChainloaderApi.Id);

    public override FixAllProvider GetFixAllProvider() => WellKnownFixAllProviders.BatchFixer;

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var root = await context.Document.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false);
        if (root is null)
        {
            return;
        }

        var diagnostic = context.Diagnostics[0];
        var memberAccess = FindTargetMemberAccess(root, diagnostic.Location.SourceSpan);
        if (memberAccess is null || memberAccess.Name is not IdentifierNameSyntax memberNameSyntax)
        {
            return;
        }

        var legacyMember = memberNameSyntax.Identifier.ValueText;
        var targetMember = legacyMember switch
        {
            "PluginInfos" => "Plugins",
            "DependencyErrors" => "DependencyErrors",
            _ => null,
        };

        if (targetMember is null)
        {
            return;
        }

        context.RegisterCodeFix(
            CodeAction.Create(
                title: $"Replace with 'IL2CPPChainloader.Instance.{targetMember}'",
                createChangedDocument: ct => ReplaceChainloaderAccessAsync(context.Document, memberAccess, targetMember, ct),
                equivalenceKey: EquivalenceKey),
            diagnostic);
    }

    private static MemberAccessExpressionSyntax? FindTargetMemberAccess(
        SyntaxNode root,
        Microsoft.CodeAnalysis.Text.TextSpan diagnosticSpan)
    {
        var node = root.FindNode(diagnosticSpan, getInnermostNodeForTie: true);
        for (var current = node; current is not null; current = current.Parent)
        {
            if (current is MemberAccessExpressionSyntax memberAccess &&
                memberAccess.Span == diagnosticSpan)
            {
                return memberAccess;
            }
        }

        return node.FirstAncestorOrSelf<MemberAccessExpressionSyntax>();
    }

    private static async Task<Document> ReplaceChainloaderAccessAsync(
        Document document,
        MemberAccessExpressionSyntax memberAccess,
        string targetMember,
        CancellationToken cancellationToken)
    {
        var root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        var semanticModel = await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
        if (root is null || semanticModel is null)
        {
            return document;
        }

        var chainloaderDisplay = ResolveIl2CppChainloaderDisplay(semanticModel, memberAccess.SpanStart);
        var replacement = SyntaxFactory
            .ParseExpression($"{chainloaderDisplay}.Instance.{targetMember}")
            .WithTriviaFrom(memberAccess);

        return document.WithSyntaxRoot(root.ReplaceNode(memberAccess, replacement));
    }

    private static string ResolveIl2CppChainloaderDisplay(SemanticModel semanticModel, int position)
    {
        // Resolve locally with zero top-of-file 'using' edits so WellKnownFixAllProviders.BatchFixer never collides.
        var shortLookup = semanticModel.LookupSymbols(position, name: Il2CppChainloaderShortName);
        if (shortLookup.Length == 1 &&
            shortLookup[0] is INamedTypeSymbol chainloaderType &&
            Il2CppSymbols.IsExactType(chainloaderType, Il2CppNamespace, Il2CppChainloaderShortName))
        {
            return Il2CppChainloaderShortName;
        }

        var rootNsLookup = semanticModel.LookupNamespacesAndTypes(position, name: "BepInEx");
        var rootSymbolLookup = semanticModel.LookupSymbols(position, name: "BepInEx");
        var hasNonNamespaceShadow = rootSymbolLookup.Any(static s => s.Kind != SymbolKind.Namespace);
        if (!hasNonNamespaceShadow &&
            rootNsLookup.Length == 1 &&
            rootNsLookup[0] is INamespaceSymbol { Name: "BepInEx", ContainingNamespace.IsGlobalNamespace: true })
        {
            return Il2CppChainloaderFullName;
        }

        return $"global::{Il2CppChainloaderFullName}";
    }
}
