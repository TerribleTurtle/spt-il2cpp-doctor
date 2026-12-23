using System.Collections.Immutable;
using System.Composition;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using Microsoft.CodeAnalysis.Text;
using SptIl2CppDoctor.Analyzers;

namespace SptIl2CppDoctor.CodeFixes;

[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(Il2CppInterfaceClosureCodeFixProvider)), Shared]
public sealed class Il2CppInterfaceClosureCodeFixProvider : CodeFixProvider
{
    private const string EquivalenceKey = "SPTIL024_AddMissingBaseIl2CppInterfaces";

    public override ImmutableArray<string> FixableDiagnosticIds =>
        ImmutableArray.Create(DiagnosticDescriptors.Sptil024IncompleteIl2CppInterfaceRegistration.Id);

    public override FixAllProvider GetFixAllProvider() => WellKnownFixAllProviders.BatchFixer;

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var root = await context.Document.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false);
        if (root is null)
        {
            return;
        }

        var semanticModel = await context.Document.GetSemanticModelAsync(context.CancellationToken).ConfigureAwait(false);
        if (semanticModel is null)
        {
            return;
        }

        var diagnostic = context.Diagnostics[0];
        var target = FindFixTarget(root, diagnostic.Location.SourceSpan, semanticModel, context.CancellationToken);
        if (target is null || target.MissingInterfaces.Count == 0)
        {
            return;
        }

        var title = target.MissingInterfaces.Count == 1
            ? $"Add missing base IL2CPP interface 'typeof({target.MissingInterfaces[0].Name})'"
            : "Add missing base IL2CPP interfaces";

        context.RegisterCodeFix(
            CodeAction.Create(
                title: title,
                createChangedDocument: ct => AddMissingInterfacesAsync(context.Document, diagnostic.Location.SourceSpan, ct),
                equivalenceKey: EquivalenceKey),
            diagnostic);
    }

    private sealed class FixTarget
    {
        public FixTarget(SyntaxNode nodeToReplace, List<INamedTypeSymbol> missingInterfaces)
        {
            NodeToReplace = nodeToReplace;
            MissingInterfaces = missingInterfaces;
        }

        public SyntaxNode NodeToReplace { get; }
        public List<INamedTypeSymbol> MissingInterfaces { get; }
    }

    private static FixTarget? FindFixTarget(
        SyntaxNode root,
        TextSpan diagnosticSpan,
        SemanticModel semanticModel,
        CancellationToken cancellationToken)
    {
        var node = root.FindNode(diagnosticSpan, getInnermostNodeForTie: true);

        // 1. [Il2CppImplements(typeof(...), ...)]
        var attrSyntax = node.FirstAncestorOrSelf<AttributeSyntax>();
        if (attrSyntax is not null && attrSyntax.Span.IntersectsWith(diagnosticSpan))
        {
            var typeDecl = attrSyntax.FirstAncestorOrSelf<TypeDeclarationSyntax>();
            if (typeDecl is not null &&
                semanticModel.GetDeclaredSymbol(typeDecl, cancellationToken) is INamedTypeSymbol declaredType)
            {
                foreach (var attr in declaredType.GetAttributes())
                {
                    if (!Il2CppSymbols.IsExactType(
                            attr.AttributeClass,
                            Il2CppInterfaceRegistrationAnalyzer.Il2CppAttributesNamespace,
                            Il2CppInterfaceRegistrationAnalyzer.Il2CppImplementsMetadataName))
                    {
                        continue;
                    }

                    if (attr.ApplicationSyntaxReference?.GetSyntax(cancellationToken) != attrSyntax)
                    {
                        continue;
                    }

                    if (!Il2CppInterfaceRegistrationAnalyzer.TryExtractAttributeInterfaceTypes(attr, out var listed))
                    {
                        return null;
                    }

                    var missing = Il2CppInterfaceRegistrationAnalyzer.FindMissingBaseIl2CppInterfaces(
                        listed,
                        declaredType.BaseType,
                        semanticModel.Compilation);
                    if (missing.Count == 0 || attrSyntax.ArgumentList is null || attrSyntax.ArgumentList.Arguments.Count == 0)
                    {
                        return null;
                    }

                    // If passed as explicit `new[] { typeof(...) }` inside attribute arg, edit that array initializer; otherwise append to attribute args.
                    if (attrSyntax.ArgumentList.Arguments.Count == 1 &&
                        TryFindInitializerSyntax(attrSyntax.ArgumentList.Arguments[0].Expression) is { } attrArrayInit)
                    {
                        return new FixTarget(attrArrayInit, missing);
                    }

                    return new FixTarget(attrSyntax.ArgumentList, missing);
                }
            }

            return null;
        }

        // 2. new Il2CppInterfaceCollection(new[] { ... }) or implicit RegisterTypeOptions.Interfaces = new[] { ... }
        var exprNode = FindMatchingExpression(node, diagnosticSpan);
        if (exprNode is null)
        {
            return null;
        }

        var op = semanticModel.GetOperation(exprNode, cancellationToken);
        if (op is null)
        {
            return null;
        }

        IOperation? listOp = null;
        if (op is IObjectCreationOperation objCreation &&
            Il2CppSymbols.IsExactType(
                objCreation.Type,
                Il2CppInterfaceRegistrationAnalyzer.Il2CppInjectionNamespace,
                Il2CppInterfaceRegistrationAnalyzer.Il2CppInterfaceCollectionMetadataName) &&
            objCreation.Arguments.Length == 1)
        {
            listOp = objCreation.Arguments[0].Value;
        }
        else if (op is IConversionOperation conv &&
                 conv.Conversion.IsUserDefined &&
                 Il2CppSymbols.IsExactType(
                     conv.Type,
                     Il2CppInterfaceRegistrationAnalyzer.Il2CppInjectionNamespace,
                     Il2CppInterfaceRegistrationAnalyzer.Il2CppInterfaceCollectionMetadataName))
        {
            listOp = conv.Operand;
        }
        else if (op.Parent is IConversionOperation parentConv &&
                 parentConv.Conversion.IsUserDefined &&
                 Il2CppSymbols.IsExactType(
                     parentConv.Type,
                     Il2CppInterfaceRegistrationAnalyzer.Il2CppInjectionNamespace,
                     Il2CppInterfaceRegistrationAnalyzer.Il2CppInterfaceCollectionMetadataName))
        {
            listOp = op;
        }

        if (listOp is null ||
            !Il2CppInterfaceRegistrationAnalyzer.TryExtractStaticTypeOfList(listOp, out var listedInterfaces))
        {
            return null;
        }

        var targetBaseType = TryFindRegisteredBaseType(op);
        var missingBases = Il2CppInterfaceRegistrationAnalyzer.FindMissingBaseIl2CppInterfaces(
            listedInterfaces,
            targetBaseType,
            semanticModel.Compilation);
        if (missingBases.Count == 0)
        {
            return null;
        }

        var containerNode = TryFindInitializerOrCollectionSyntax(listOp.Syntax);
        return containerNode is not null ? new FixTarget(containerNode, missingBases) : null;
    }

    private static async Task<Document> AddMissingInterfacesAsync(
        Document document,
        TextSpan diagnosticSpan,
        CancellationToken cancellationToken)
    {
        var root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        var semanticModel = await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
        if (root is null || semanticModel is null)
        {
            return document;
        }

        var target = FindFixTarget(root, diagnosticSpan, semanticModel, cancellationToken);
        if (target is null || target.MissingInterfaces.Count == 0)
        {
            return document;
        }

        var position = target.NodeToReplace.SpanStart;
        var typeOfExpressions = target.MissingInterfaces
            .Select(iface =>
            {
                var display = ResolveTypeDisplay(semanticModel, position, iface);
                return SyntaxFactory.ParseExpression($"typeof({display})");
            })
            .ToArray();

        SyntaxNode updatedNode;
        if (target.NodeToReplace is AttributeArgumentListSyntax attrArgList)
        {
            var newArgs = attrArgList.Arguments;
            foreach (var expr in typeOfExpressions)
            {
                newArgs = newArgs.Add(SyntaxFactory.AttributeArgument(expr).WithLeadingTrivia(SyntaxFactory.Space));
            }

            updatedNode = attrArgList.WithArguments(newArgs);
        }
        else if (target.NodeToReplace is InitializerExpressionSyntax initExpr)
        {
            var newExprs = initExpr.Expressions;
            var preserveTrailingSpace = newExprs.Count > 0 &&
                newExprs[newExprs.Count - 1].GetTrailingTrivia().Any(static t => t.IsKind(SyntaxKind.WhitespaceTrivia));

            if (preserveTrailingSpace)
            {
                var last = newExprs[newExprs.Count - 1];
                newExprs = newExprs.Replace(last, last.WithTrailingTrivia(SyntaxTriviaList.Empty));
            }

            for (var i = 0; i < typeOfExpressions.Length; i++)
            {
                var added = typeOfExpressions[i].WithLeadingTrivia(SyntaxFactory.Space);
                if (preserveTrailingSpace && i == typeOfExpressions.Length - 1)
                {
                    added = added.WithTrailingTrivia(SyntaxFactory.Space);
                }

                newExprs = newExprs.Add(added);
            }

            updatedNode = initExpr.WithExpressions(newExprs);
        }
        else if (target.NodeToReplace is CollectionExpressionSyntax collExpr)
        {
            var newElems = collExpr.Elements;
            foreach (var expr in typeOfExpressions)
            {
                newElems = newElems.Add(
                    SyntaxFactory.ExpressionElement(expr).WithLeadingTrivia(SyntaxFactory.Space));
            }

            updatedNode = collExpr.WithElements(newElems);
        }
        else
        {
            return document;
        }

        return document.WithSyntaxRoot(root.ReplaceNode(target.NodeToReplace, updatedNode));
    }

    private static string ResolveTypeDisplay(
        SemanticModel semanticModel,
        int position,
        INamedTypeSymbol type)
    {
        // Resolve locally with zero top-of-file 'using' edits so WellKnownFixAllProviders.BatchFixer never collides.
        var shortName = type.Name;
        if (type.ContainingType is null && type.TypeArguments.Length == 0)
        {
            var shortLookup = semanticModel.LookupSymbols(position, name: shortName);
            if (shortLookup.Length == 1 &&
                SymbolEqualityComparer.Default.Equals(shortLookup[0], type))
            {
                return shortName;
            }
        }

        var fullName = type.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat);
        var ns = type.ContainingNamespace;
        if (ns is null || ns.IsGlobalNamespace)
        {
            return fullName;
        }

        var rootNsName = GetRootNamespaceName(ns);
        var rootNsLookup = semanticModel.LookupNamespacesAndTypes(position, name: rootNsName);
        var rootSymbolLookup = semanticModel.LookupSymbols(position, name: rootNsName);
        var hasNonNamespaceShadow = rootSymbolLookup.Any(static s => s.Kind != SymbolKind.Namespace);
        if (!hasNonNamespaceShadow &&
            rootNsLookup.Length == 1 &&
            rootNsLookup[0] is INamespaceSymbol { ContainingNamespace.IsGlobalNamespace: true } foundNs &&
            string.Equals(foundNs.Name, rootNsName, StringComparison.Ordinal))
        {
            return fullName;
        }

        return $"global::{fullName}";
    }

    private static string GetRootNamespaceName(INamespaceSymbol ns)
    {
        var current = ns;
        while (current.ContainingNamespace is { IsGlobalNamespace: false })
        {
            current = current.ContainingNamespace;
        }

        return current.Name;
    }

    private static ExpressionSyntax? FindMatchingExpression(SyntaxNode node, TextSpan diagnosticSpan)
    {
        for (var current = node; current is not null; current = current.Parent)
        {
            if (current is ExpressionSyntax expr && expr.Span == diagnosticSpan)
            {
                return expr;
            }
        }

        return node.FirstAncestorOrSelf<ExpressionSyntax>();
    }

    private static SyntaxNode? TryFindInitializerOrCollectionSyntax(SyntaxNode node)
    {
        if (node is CollectionExpressionSyntax coll)
        {
            return coll;
        }

        return TryFindInitializerSyntax(node);
    }

    private static InitializerExpressionSyntax? TryFindInitializerSyntax(SyntaxNode node)
    {
        return node switch
        {
            InitializerExpressionSyntax init => init,
            ImplicitArrayCreationExpressionSyntax implicitArr => implicitArr.Initializer,
            ArrayCreationExpressionSyntax explicitArr => explicitArr.Initializer,
            ParenthesizedExpressionSyntax paren => TryFindInitializerSyntax(paren.Expression),
            _ => null,
        };
    }

    private static INamedTypeSymbol? TryFindRegisteredBaseType(IOperation operation)
    {
        for (var current = operation.Parent; current is not null; current = current.Parent)
        {
            if (current is IInvocationOperation inv &&
                string.Equals(inv.TargetMethod.Name, "RegisterTypeInIl2Cpp", StringComparison.Ordinal) &&
                Il2CppSymbols.IsExactType(
                    inv.TargetMethod.ContainingType,
                    Il2CppInterfaceRegistrationAnalyzer.Il2CppInjectionNamespace,
                    Il2CppInterfaceRegistrationAnalyzer.ClassInjectorMetadataName))
            {
                if (inv.TargetMethod.TypeArguments.Length == 1 &&
                    inv.TargetMethod.TypeArguments[0] is INamedTypeSymbol genericTarget)
                {
                    return genericTarget.BaseType;
                }

                if (inv.Arguments.Length >= 1 &&
                    inv.Arguments[0].Value is ITypeOfOperation typeOfArg &&
                    typeOfArg.TypeOperand is INamedTypeSymbol typeofTarget)
                {
                    return typeofTarget.BaseType;
                }

                return null;
            }
        }

        return null;
    }
}
