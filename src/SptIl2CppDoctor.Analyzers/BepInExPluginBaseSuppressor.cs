using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace SptIl2CppDoctor.Analyzers;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class BepInExPluginBaseSuppressor : DiagnosticSuppressor
{
    public override ImmutableArray<SuppressionDescriptor> SupportedSuppressions =>
        ImmutableArray.Create(DiagnosticDescriptors.Sptsup01SuppressBepInEx002OnBasePlugin);

    public override void ReportSuppressions(SuppressionAnalysisContext context)
    {
        if (!Il2CppSymbols.ReferencesBepInExIl2Cpp(context.Compilation))
        {
            return;
        }

        foreach (var diagnostic in context.ReportedDiagnostics)
        {
            var syntaxTree = diagnostic.Location.SourceTree;
            if (syntaxTree is null)
            {
                continue;
            }

            var root = syntaxTree.GetRoot(context.CancellationToken);
            var node = root.FindNode(diagnostic.Location.SourceSpan, getInnermostNodeForTie: true);
            var typeDecl = node.FirstAncestorOrSelf<TypeDeclarationSyntax>();
            if (typeDecl is null)
            {
                continue;
            }

            if (node.FirstAncestorOrSelf<MemberDeclarationSyntax>() is MemberDeclarationSyntax enclosingMember &&
                enclosingMember != typeDecl)
            {
                continue;
            }

            var semanticModel = context.GetSemanticModel(syntaxTree);
            if (semanticModel.GetDeclaredSymbol(typeDecl, context.CancellationToken) is not INamedTypeSymbol typeSymbol ||
                typeSymbol.TypeKind != TypeKind.Class)
            {
                continue;
            }

            if (Il2CppSymbols.HasAttribute(typeSymbol, "BepInEx", "BepInPlugin") &&
                Il2CppSymbols.InheritsFrom(typeSymbol, "BepInEx.Unity.IL2CPP", "BasePlugin"))
            {
                context.ReportSuppression(
                    Suppression.Create(
                        DiagnosticDescriptors.Sptsup01SuppressBepInEx002OnBasePlugin,
                        diagnostic));
            }
        }
    }
}
