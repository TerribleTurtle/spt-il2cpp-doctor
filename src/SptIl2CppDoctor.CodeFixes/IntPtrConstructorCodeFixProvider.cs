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

[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(IntPtrConstructorCodeFixProvider)), Shared]
public sealed class IntPtrConstructorCodeFixProvider : CodeFixProvider
{
    private const string EquivalenceKey = "SPTIL010_AddPublicIntPtrConstructor";

    public override ImmutableArray<string> FixableDiagnosticIds =>
        ImmutableArray.Create(DiagnosticDescriptors.Sptil010MissingIntPtrConstructor.Id);

    public override FixAllProvider GetFixAllProvider() => WellKnownFixAllProviders.BatchFixer;

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var root = await context.Document.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false);
        if (root is null)
        {
            return;
        }

        var diagnostic = context.Diagnostics[0];
        var classDecl = root
            .FindNode(diagnostic.Location.SourceSpan, getInnermostNodeForTie: true)
            .FirstAncestorOrSelf<ClassDeclarationSyntax>();
        if (classDecl is null)
        {
            return;
        }

        var semanticModel = await context.Document.GetSemanticModelAsync(context.CancellationToken).ConfigureAwait(false);
        if (semanticModel?.GetDeclaredSymbol(classDecl, context.CancellationToken) is not INamedTypeSymbol namedType ||
            namedType.IsAbstract ||
            namedType.IsStatic ||
            namedType.IsGenericType)
        {
            return;
        }

        // 1. Check ALL partial declarations for a C# 12 primary constructor (CS8862 forbids secondary ': base(...)' ctors
        //    whenever any partial declaration of the class declares a primary constructor parameter list).
        var primaryPartial = await FindPrimaryConstructorPartialAsync(namedType, context.CancellationToken).ConfigureAwait(false);
        if (primaryPartial is not null)
        {
            if (!CanChainToBaseIntPtrConstructor(namedType, semanticModel.Compilation))
            {
                return;
            }

            var (canRepairPrimary, primaryDoc, primaryParamId) = await TryInspectFixablePrimaryConstructorAsync(
                context.Document.Project,
                namedType,
                primaryPartial,
                context.CancellationToken).ConfigureAwait(false);
            if (!canRepairPrimary || primaryDoc is null)
            {
                return;
            }

            context.RegisterCodeFix(
                CodeAction.Create(
                    title: $"Forward '{primaryParamId}' to base(ptr) constructor",
                    createChangedSolution: async ct =>
                    {
                        var updatedDoc = await RepairPrimaryConstructorBaseListAsync(primaryDoc, primaryPartial, primaryParamId, ct).ConfigureAwait(false);
                        return updatedDoc.Project.Solution;
                    },
                    equivalenceKey: EquivalenceKey),
                diagnostic);
            return;
        }

        // 2. Check across all partial declarations for an existing single-(IntPtr) instance constructor.
        var existingCtor = await FindExistingSingleIntPtrConstructorAsync(
            context.Document.Project,
            namedType,
            context.CancellationToken).ConfigureAwait(false);

        var className = classDecl.Identifier.ValueText;
        if (existingCtor is not null)
        {
            if (existingCtor.IsUnfixablePartial)
            {
                return;
            }

            var implCtorSymbol = existingCtor.ImplementingSymbol;
            var alreadyForwardsValidly = await ExistingInitializerForwardsIntPtrToBaseAsync(
                context.Document.Project,
                implCtorSymbol,
                implCtorSymbol.Parameters[0],
                new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default),
                context.CancellationToken).ConfigureAwait(false);

            if (!alreadyForwardsValidly && !CanChainToBaseIntPtrConstructor(namedType, semanticModel.Compilation))
            {
                return;
            }

            var repairTitle = alreadyForwardsValidly
                ? $"Make '{className}(IntPtr)' constructor public"
                : $"Make '{className}(IntPtr)' public and forward pointer to 'base(...)'";

            context.RegisterCodeFix(
                CodeAction.Create(
                    title: repairTitle,
                    createChangedSolution: ct => RepairExistingIntPtrConstructorSolutionAsync(
                        context.Document.Project.Solution,
                        existingCtor,
                        rewriteInitializerToBase: !alreadyForwardsValidly,
                        ct),
                    equivalenceKey: EquivalenceKey),
                diagnostic);
            return;
        }

        // 3. No primary constructor and no existing single-(IntPtr) constructor: insert a new public T(IntPtr ptr) : base(ptr) { }.
        if (!CanChainToBaseIntPtrConstructor(namedType, semanticModel.Compilation) ||
            (classDecl.OpenBraceToken.IsMissing &&
             (classDecl.SemicolonToken.IsKind(SyntaxKind.None) || classDecl.SemicolonToken.IsMissing)))
        {
            return;
        }

        context.RegisterCodeFix(
            CodeAction.Create(
                title: $"Add 'public {className}(IntPtr ptr) : base(ptr)'",
                createChangedDocument: ct => InsertPublicIntPtrConstructorAsync(context.Document, classDecl, ct),
                equivalenceKey: EquivalenceKey),
            diagnostic);
    }

    private static async Task<ClassDeclarationSyntax?> FindPrimaryConstructorPartialAsync(
        INamedTypeSymbol namedType,
        CancellationToken cancellationToken)
    {
        foreach (var syntaxRef in namedType.DeclaringSyntaxReferences)
        {
            if (await syntaxRef.GetSyntaxAsync(cancellationToken).ConfigureAwait(false) is ClassDeclarationSyntax
                {
                    ParameterList: not null
                } primaryClassDecl)
            {
                return primaryClassDecl;
            }
        }

        return null;
    }

    private static async Task<(bool CanRepair, Document? Document, string ParamIdentifier)> TryInspectFixablePrimaryConstructorAsync(
        Project project,
        INamedTypeSymbol namedType,
        ClassDeclarationSyntax primaryClassDecl,
        CancellationToken cancellationToken)
    {
        if (primaryClassDecl.ParameterList is not { Parameters.Count: 1 } paramList ||
            primaryClassDecl.BaseList is not { Types.Count: > 0 } baseList ||
            project.GetDocument(primaryClassDecl.SyntaxTree) is not { } primaryDoc)
        {
            return (false, null, string.Empty);
        }

        var primaryModel = await primaryDoc.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
        if (primaryModel is null)
        {
            return (false, null, string.Empty);
        }

        var paramSyntax = paramList.Parameters[0];
        if (primaryModel.GetDeclaredSymbol(paramSyntax, cancellationToken) is not IParameterSymbol
            {
                RefKind: RefKind.None,
                Type.SpecialType: SpecialType.System_IntPtr
            })
        {
            return (false, null, string.Empty);
        }

        // Verify that Types[0] on the primary partial declaration actually binds to the base class (not an interface on another partial).
        var firstBase = baseList.Types[0];
        if (firstBase is not SimpleBaseTypeSyntax && firstBase is not PrimaryConstructorBaseTypeSyntax)
        {
            return (false, null, string.Empty);
        }

        var resolvedBaseType = primaryModel.GetTypeInfo(firstBase.Type, cancellationToken).Type;
        if (namedType.BaseType is null ||
            !SymbolEqualityComparer.Default.Equals(resolvedBaseType, namedType.BaseType))
        {
            return (false, null, string.Empty);
        }

        var paramIdentifier = paramSyntax.Identifier.Text;
        return (!string.IsNullOrWhiteSpace(paramIdentifier), primaryDoc, paramIdentifier);
    }

    private static bool CanChainToBaseIntPtrConstructor(INamedTypeSymbol namedType, Compilation compilation)
    {
        var baseType = namedType.BaseType;
        if (baseType is null || baseType.TypeKind == TypeKind.Error)
        {
            return false;
        }

        var sameAssembly = SymbolEqualityComparer.Default.Equals(baseType.ContainingAssembly, compilation.Assembly);
        foreach (var ctor in baseType.InstanceConstructors)
        {
            if (ctor.Parameters.Length != 1 ||
                ctor.Parameters[0].RefKind != RefKind.None ||
                ctor.Parameters[0].Type.SpecialType != SpecialType.System_IntPtr)
            {
                continue;
            }

            if (ctor.DeclaredAccessibility is Accessibility.Public or Accessibility.Protected or Accessibility.ProtectedOrInternal ||
                (sameAssembly && ctor.DeclaredAccessibility is Accessibility.Internal or Accessibility.ProtectedAndInternal))
            {
                return true;
            }
        }

        if (!sameAssembly ||
            baseType.IsAbstract ||
            baseType.IsGenericType ||
            !Il2CppSymbols.IsManagedIl2CppSubclass(baseType, compilation))
        {
            return false;
        }

        foreach (var syntaxRef in baseType.OriginalDefinition.DeclaringSyntaxReferences)
        {
            if (syntaxRef.GetSyntax() is ClassDeclarationSyntax { ParameterList: not null })
            {
                return false;
            }
        }

        return true;
    }

    internal sealed class ExistingIntPtrConstructorInfo
    {
        private ExistingIntPtrConstructorInfo(
            IMethodSymbol implementingSymbol,
            ConstructorDeclarationSyntax? implementingSyntax,
            DocumentId? implementingDocumentId,
            ConstructorDeclarationSyntax? definingSyntax,
            DocumentId? definingDocumentId,
            bool isUnfixablePartial)
        {
            ImplementingSymbol = implementingSymbol;
            ImplementingSyntax = implementingSyntax;
            ImplementingDocumentId = implementingDocumentId;
            DefiningSyntax = definingSyntax;
            DefiningDocumentId = definingDocumentId;
            IsUnfixablePartial = isUnfixablePartial;
        }

        public IMethodSymbol ImplementingSymbol { get; }
        public ConstructorDeclarationSyntax? ImplementingSyntax { get; }
        public DocumentId? ImplementingDocumentId { get; }
        public ConstructorDeclarationSyntax? DefiningSyntax { get; }
        public DocumentId? DefiningDocumentId { get; }
        public bool IsUnfixablePartial { get; }

        public static ExistingIntPtrConstructorInfo Unfixable(IMethodSymbol symbol) =>
            new(symbol, null, null, null, null, isUnfixablePartial: true);

        public static ExistingIntPtrConstructorInfo Regular(
            IMethodSymbol symbol,
            ConstructorDeclarationSyntax ctorSyntax,
            DocumentId documentId) =>
            new(symbol, ctorSyntax, documentId, definingSyntax: null, definingDocumentId: null, isUnfixablePartial: false);

        public static ExistingIntPtrConstructorInfo Partial(
            IMethodSymbol implementingSymbol,
            ConstructorDeclarationSyntax definingSyntax,
            DocumentId definingDocumentId,
            ConstructorDeclarationSyntax implementingSyntax,
            DocumentId implementingDocumentId) =>
            new(implementingSymbol, implementingSyntax, implementingDocumentId, definingSyntax, definingDocumentId, isUnfixablePartial: false);
    }

    private static async Task<ExistingIntPtrConstructorInfo?> FindExistingSingleIntPtrConstructorAsync(
        Project project,
        INamedTypeSymbol namedType,
        CancellationToken cancellationToken)
    {
        foreach (var ctor in namedType.InstanceConstructors)
        {
            if (ctor.IsImplicitlyDeclared ||
                ctor.Parameters.Length != 1 ||
                ctor.Parameters[0].RefKind != RefKind.None ||
                ctor.Parameters[0].Type.SpecialType != SpecialType.System_IntPtr)
            {
                continue;
            }

            var isPartial = ctor.IsPartialDefinition ||
                            ctor.PartialDefinitionPart is not null ||
                            ctor.PartialImplementationPart is not null;

            if (isPartial)
            {
                var defSymbol = (ctor.PartialDefinitionPart ?? ctor).OriginalDefinition;
                var implSymbol = defSymbol.PartialImplementationPart?.OriginalDefinition;
                if (implSymbol is null)
                {
                    return ExistingIntPtrConstructorInfo.Unfixable(defSymbol);
                }

                var (defSyntax, defDoc) = await TryGetConstructorSyntaxAndDocumentAsync(project, defSymbol, cancellationToken).ConfigureAwait(false);
                var (implSyntax, implDoc) = await TryGetConstructorSyntaxAndDocumentAsync(project, implSymbol, cancellationToken).ConfigureAwait(false);
                if (defSyntax is null || defDoc is null || implSyntax is null || implDoc is null ||
                    IsPartialDefiningDeclaration(implSyntax) || !IsPartialDefiningDeclaration(defSyntax))
                {
                    return ExistingIntPtrConstructorInfo.Unfixable(defSymbol);
                }

                return ExistingIntPtrConstructorInfo.Partial(
                    implSymbol,
                    defSyntax,
                    defDoc.Id,
                    implSyntax,
                    implDoc.Id);
            }

            var (regularSyntax, regularDoc) = await TryGetConstructorSyntaxAndDocumentAsync(project, ctor.OriginalDefinition, cancellationToken).ConfigureAwait(false);
            if (regularSyntax is not null && regularDoc is not null)
            {
                if (IsPartialDefiningDeclaration(regularSyntax))
                {
                    return ExistingIntPtrConstructorInfo.Unfixable(ctor.OriginalDefinition);
                }

                return ExistingIntPtrConstructorInfo.Regular(ctor.OriginalDefinition, regularSyntax, regularDoc.Id);
            }
        }

        return null;
    }

    private static async Task<(ConstructorDeclarationSyntax? Syntax, Document? Document)> TryGetConstructorSyntaxAndDocumentAsync(
        Project project,
        IMethodSymbol ctor,
        CancellationToken cancellationToken)
    {
        foreach (var syntaxRef in ctor.DeclaringSyntaxReferences)
        {
            if (await syntaxRef.GetSyntaxAsync(cancellationToken).ConfigureAwait(false) is ConstructorDeclarationSyntax ctorSyntax &&
                project.GetDocument(ctorSyntax.SyntaxTree) is { } ctorDoc)
            {
                return (ctorSyntax, ctorDoc);
            }
        }

        return (null, null);
    }

    internal static bool IsPartialDefiningDeclaration(ConstructorDeclarationSyntax ctorSyntax) =>
        ctorSyntax.Modifiers.Any(SyntaxKind.PartialKeyword) &&
        ctorSyntax.Body is null &&
        ctorSyntax.ExpressionBody is null;

    private static async Task<bool> ExistingInitializerForwardsIntPtrToBaseAsync(
        Project project,
        IMethodSymbol ctor,
        IParameterSymbol ptrParam,
        HashSet<IMethodSymbol> visited,
        CancellationToken cancellationToken)
    {
        var canonicalCtor = ClassInjectionConstructorHelpers.NormalizeMethodSymbol(ctor);
        if (!visited.Add(canonicalCtor))
        {
            return false;
        }

        var implCtor = (canonicalCtor.PartialImplementationPart ?? canonicalCtor).OriginalDefinition;
        IInvocationOperation? initializerOp = null;
        foreach (var syntaxRef in implCtor.DeclaringSyntaxReferences)
        {
            var syntax = await syntaxRef.GetSyntaxAsync(cancellationToken).ConfigureAwait(false);
            if (syntax is ConstructorDeclarationSyntax { Initializer: { } initSyntax } &&
                project.GetDocument(initSyntax.SyntaxTree) is { } doc &&
                await doc.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false) is { } model)
            {
                initializerOp = model.GetOperation(initSyntax, cancellationToken) as IInvocationOperation;
                break;
            }
        }

        if (initializerOp is null || initializerOp.IsImplicit)
        {
            return false;
        }

        IParameterSymbol? forwardedTargetParam = null;
        foreach (var arg in initializerOp.Arguments)
        {
            if (arg.Parameter is null)
            {
                continue;
            }

            var unwrapped = UnwrapIdentityOrIntPtrConversion(arg.Value);
            if (unwrapped is IParameterReferenceOperation paramRef &&
                IsMatchingConstructorParameter(paramRef.Parameter, ptrParam, canonicalCtor))
            {
                forwardedTargetParam = arg.Parameter.OriginalDefinition;
                break;
            }
        }

        if (forwardedTargetParam is null ||
            forwardedTargetParam.RefKind != RefKind.None ||
            forwardedTargetParam.Type.SpecialType != SpecialType.System_IntPtr)
        {
            return false;
        }

        var targetCtor = ClassInjectionConstructorHelpers.NormalizeMethodSymbol(initializerOp.TargetMethod);
        if (SymbolEqualityComparer.Default.Equals(targetCtor.ContainingType.OriginalDefinition, canonicalCtor.ContainingType.OriginalDefinition))
        {
            return await ExistingInitializerForwardsIntPtrToBaseAsync(
                project,
                targetCtor,
                forwardedTargetParam,
                visited,
                cancellationToken).ConfigureAwait(false);
        }

        return true;
    }

    private static bool IsMatchingConstructorParameter(
        IParameterSymbol candidate,
        IParameterSymbol expected,
        IMethodSymbol canonicalOwner)
    {
        if (SymbolEqualityComparer.Default.Equals(candidate.OriginalDefinition, expected.OriginalDefinition))
        {
            return true;
        }

        return candidate.Ordinal == expected.Ordinal &&
               candidate.ContainingSymbol is IMethodSymbol candidateMethod &&
               SymbolEqualityComparer.Default.Equals(
                   ClassInjectionConstructorHelpers.NormalizeMethodSymbol(candidateMethod),
                   canonicalOwner);
    }

    private static IOperation UnwrapIdentityOrIntPtrConversion(IOperation operation)
    {
        var current = operation;
        while (current is IParenthesizedOperation or IConversionOperation)
        {
            if (current is IParenthesizedOperation paren)
            {
                current = paren.Operand;
                continue;
            }

            var conv = (IConversionOperation)current;
            if (conv.Conversion.IsIdentity ||
                (conv.Type?.SpecialType == SpecialType.System_IntPtr &&
                 conv.Operand.Type?.SpecialType == SpecialType.System_IntPtr))
            {
                current = conv.Operand;
                continue;
            }

            break;
        }

        return current;
    }

    private static async Task<Document> RepairPrimaryConstructorBaseListAsync(
        Document document,
        ClassDeclarationSyntax classDecl,
        string paramIdentifier,
        CancellationToken cancellationToken)
    {
        var root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is null || classDecl.BaseList is not { Types.Count: > 0 } baseList)
        {
            return document;
        }

        var firstBase = baseList.Types[0];
        var argList = SyntaxFactory.ArgumentList(
            SyntaxFactory.SingletonSeparatedList(
                SyntaxFactory.Argument(SyntaxFactory.IdentifierName(paramIdentifier))));

        var updatedFirstBase = SyntaxFactory.PrimaryConstructorBaseType(firstBase.Type.WithoutTrailingTrivia(), argList)
            .WithLeadingTrivia(firstBase.GetLeadingTrivia())
            .WithTrailingTrivia(firstBase.GetTrailingTrivia());

        var updatedBaseList = baseList.WithTypes(baseList.Types.Replace(firstBase, updatedFirstBase));
        var updatedClass = classDecl.WithBaseList(updatedBaseList);
        return document.WithSyntaxRoot(root.ReplaceNode(classDecl, updatedClass));
    }

    internal static async Task<Solution> RepairExistingIntPtrConstructorSolutionAsync(
        Solution solution,
        ExistingIntPtrConstructorInfo existingCtor,
        bool rewriteInitializerToBase,
        CancellationToken cancellationToken)
    {
        if (existingCtor.ImplementingSyntax is null || existingCtor.ImplementingDocumentId is null)
        {
            return solution;
        }

        var implDocId = existingCtor.ImplementingDocumentId;
        var defDocId = existingCtor.DefiningDocumentId;

        // Same-document partial constructor: replace defining + implementing declarations in a single ReplaceNodes pass.
        if (existingCtor.DefiningSyntax is not null && defDocId is not null && defDocId == implDocId)
        {
            var doc = solution.GetDocument(implDocId);
            var root = doc is not null ? await doc.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false) : null;
            if (doc is null || root is null)
            {
                return solution;
            }

            var updatedDef = RepairConstructorDeclarationSyntax(existingCtor.DefiningSyntax, rewriteInitializerToBase: false);
            var updatedImpl = RepairConstructorDeclarationSyntax(existingCtor.ImplementingSyntax, rewriteInitializerToBase);
            var newRoot = root.ReplaceNodes(
                new[] { existingCtor.DefiningSyntax, existingCtor.ImplementingSyntax },
                (orig, _) => orig == existingCtor.DefiningSyntax ? updatedDef : updatedImpl);
            return solution.WithDocumentSyntaxRoot(implDocId, newRoot);
        }

        var updatedSolution = solution;
        if (existingCtor.DefiningSyntax is not null && defDocId is not null)
        {
            var defDoc = updatedSolution.GetDocument(defDocId);
            var defRoot = defDoc is not null ? await defDoc.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false) : null;
            if (defDoc is not null && defRoot is not null)
            {
                var updatedDef = RepairConstructorDeclarationSyntax(existingCtor.DefiningSyntax, rewriteInitializerToBase: false);
                updatedSolution = updatedSolution.WithDocumentSyntaxRoot(defDocId, defRoot.ReplaceNode(existingCtor.DefiningSyntax, updatedDef));
            }
        }

        var implDoc = updatedSolution.GetDocument(implDocId);
        var implRoot = implDoc is not null ? await implDoc.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false) : null;
        if (implDoc is not null && implRoot is not null)
        {
            var updatedImpl = RepairConstructorDeclarationSyntax(existingCtor.ImplementingSyntax, rewriteInitializerToBase);
            updatedSolution = updatedSolution.WithDocumentSyntaxRoot(implDocId, implRoot.ReplaceNode(existingCtor.ImplementingSyntax, updatedImpl));
        }

        return updatedSolution;
    }

    internal static ConstructorDeclarationSyntax RepairConstructorDeclarationSyntax(
        ConstructorDeclarationSyntax ctorSyntax,
        bool rewriteInitializerToBase)
    {
        var updatedCtor = EnsurePublicAccessibility(ctorSyntax);
        // C# 14 forbids constructor initializers on partial defining declarations (CS9279/CS9280).
        if (!rewriteInitializerToBase || IsPartialDefiningDeclaration(updatedCtor))
        {
            return updatedCtor;
        }

        var paramIdentifier = ctorSyntax.ParameterList.Parameters[0].Identifier.Text;
        var baseArgList = SyntaxFactory.ArgumentList(
            SyntaxFactory.SingletonSeparatedList(
                SyntaxFactory.Argument(SyntaxFactory.IdentifierName(paramIdentifier))));

        if (updatedCtor.Initializer is { } existingInit)
        {
            var newInit = SyntaxFactory.ConstructorInitializer(SyntaxKind.BaseConstructorInitializer, baseArgList)
                .WithColonToken(existingInit.ColonToken)
                .WithThisOrBaseKeyword(
                    SyntaxFactory.Token(
                        existingInit.ThisOrBaseKeyword.LeadingTrivia,
                        SyntaxKind.BaseKeyword,
                        existingInit.ThisOrBaseKeyword.TrailingTrivia))
                .WithArgumentList(baseArgList.WithTrailingTrivia(existingInit.ArgumentList.GetTrailingTrivia()));

            return updatedCtor.WithInitializer(newInit);
        }

        var closeParen = updatedCtor.ParameterList.CloseParenToken;
        var hadTrailingWhitespace = closeParen.TrailingTrivia.Any(static t =>
            t.IsKind(SyntaxKind.WhitespaceTrivia) || t.IsKind(SyntaxKind.EndOfLineTrivia));
        var colonLeading = hadTrailingWhitespace
            ? SyntaxTriviaList.Empty
            : SyntaxTriviaList.Create(SyntaxFactory.Space);

        var trailingAfterInitializer = NeedsTrailingSpaceBeforeBody(updatedCtor)
            ? SyntaxTriviaList.Create(SyntaxFactory.Space)
            : SyntaxTriviaList.Empty;

        var addedInit = SyntaxFactory.ConstructorInitializer(SyntaxKind.BaseConstructorInitializer, baseArgList)
            .WithColonToken(SyntaxFactory.Token(colonLeading, SyntaxKind.ColonToken, SyntaxTriviaList.Create(SyntaxFactory.Space)))
            .WithThisOrBaseKeyword(SyntaxFactory.Token(SyntaxKind.BaseKeyword))
            .WithTrailingTrivia(trailingAfterInitializer);

        return updatedCtor.WithInitializer(addedInit);
    }

    private static bool NeedsTrailingSpaceBeforeBody(ConstructorDeclarationSyntax ctorSyntax)
    {
        if (ctorSyntax.Body is { } body)
        {
            return !body.OpenBraceToken.LeadingTrivia.Any(static t =>
                t.IsKind(SyntaxKind.WhitespaceTrivia) || t.IsKind(SyntaxKind.EndOfLineTrivia));
        }

        if (ctorSyntax.ExpressionBody is { } exprBody)
        {
            return !exprBody.ArrowToken.LeadingTrivia.Any(static t =>
                t.IsKind(SyntaxKind.WhitespaceTrivia) || t.IsKind(SyntaxKind.EndOfLineTrivia));
        }

        return false;
    }

    private static ConstructorDeclarationSyntax EnsurePublicAccessibility(ConstructorDeclarationSyntax ctorSyntax)
    {
        if (ctorSyntax.Modifiers.Any(SyntaxKind.PublicKeyword) &&
            !ctorSyntax.Modifiers.Any(static m =>
                m.IsKind(SyntaxKind.PrivateKeyword) ||
                m.IsKind(SyntaxKind.ProtectedKeyword) ||
                m.IsKind(SyntaxKind.InternalKeyword)))
        {
            return ctorSyntax;
        }

        var firstToken = ctorSyntax.Modifiers.Count > 0 ? ctorSyntax.Modifiers[0] : ctorSyntax.Identifier;
        var leadingTrivia = firstToken.LeadingTrivia;

        var keptModifiers = new List<SyntaxToken>();
        foreach (var mod in ctorSyntax.Modifiers)
        {
            if (mod.IsKind(SyntaxKind.PublicKeyword) ||
                mod.IsKind(SyntaxKind.PrivateKeyword) ||
                mod.IsKind(SyntaxKind.ProtectedKeyword) ||
                mod.IsKind(SyntaxKind.InternalKeyword) ||
                mod.IsKind(SyntaxKind.FileKeyword))
            {
                continue;
            }

            keptModifiers.Add(mod.WithLeadingTrivia(SyntaxTriviaList.Empty));
        }

        var publicToken = SyntaxFactory.Token(leadingTrivia, SyntaxKind.PublicKeyword, SyntaxFactory.TriviaList(SyntaxFactory.Space));
        var newModifiers = new List<SyntaxToken>(1 + keptModifiers.Count) { publicToken };
        newModifiers.AddRange(keptModifiers);

        var strippedIdentifier = ctorSyntax.Modifiers.Count == 0
            ? ctorSyntax.Identifier.WithLeadingTrivia(SyntaxTriviaList.Empty)
            : ctorSyntax.Identifier;

        return ctorSyntax
            .WithIdentifier(strippedIdentifier)
            .WithModifiers(SyntaxFactory.TokenList(newModifiers));
    }

    private static async Task<Document> InsertPublicIntPtrConstructorAsync(
        Document document,
        ClassDeclarationSyntax classDecl,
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
        var classIndent = GetLineIndentation(sourceText, classDecl.GetFirstToken().SpanStart);
        var memberIndent = classDecl.Members.Count > 0
            ? GetNonEmptyOrFallbackIndentation(sourceText, classDecl.Members[0].GetFirstToken().SpanStart, classIndent + "    ")
            : classIndent + "    ";

        var intPtrTypeName = ResolveIntPtrTypeDisplay(semanticModel, classDecl.SpanStart);
        var className = classDecl.Identifier.Text;

        var ctorDeclaration = ParseConstructorMember(className, intPtrTypeName);

        ClassDeclarationSyntax updatedClass;
        if (!classDecl.SemicolonToken.IsKind(SyntaxKind.None) && classDecl.OpenBraceToken.IsKind(SyntaxKind.None))
        {
            var trailingAfterSemicolon = classDecl.SemicolonToken.TrailingTrivia;
            var bracedCtor = ctorDeclaration
                .WithLeadingTrivia(SyntaxFactory.Whitespace(memberIndent))
                .WithTrailingTrivia(SyntaxFactory.EndOfLine(newline));

            updatedClass = StripTrailingSpaceBeforeNewLineOnHeader(classDecl)
                .WithSemicolonToken(default)
                .WithOpenBraceToken(
                    SyntaxFactory.Token(
                        SyntaxFactory.TriviaList(SyntaxFactory.EndOfLine(newline), SyntaxFactory.Whitespace(classIndent)),
                        SyntaxKind.OpenBraceToken,
                        SyntaxFactory.TriviaList(SyntaxFactory.EndOfLine(newline))))
                .WithMembers(SyntaxFactory.SingletonList<MemberDeclarationSyntax>(bracedCtor))
                .WithCloseBraceToken(
                    SyntaxFactory.Token(
                        SyntaxFactory.TriviaList(SyntaxFactory.Whitespace(classIndent)),
                        SyntaxKind.CloseBraceToken,
                        trailingAfterSemicolon));
        }
        else if (classDecl.Members.Count == 0)
        {
            var openBraceHasNewline = classDecl.OpenBraceToken.TrailingTrivia.Any(SyntaxKind.EndOfLineTrivia) ||
                                      classDecl.CloseBraceToken.LeadingTrivia.Any(SyntaxKind.EndOfLineTrivia);
            var openBraceLeading = openBraceHasNewline
                ? classDecl.OpenBraceToken.LeadingTrivia
                : SyntaxFactory.TriviaList(SyntaxFactory.EndOfLine(newline), SyntaxFactory.Whitespace(classIndent));

            var preservedInnerComments = classDecl.CloseBraceToken.LeadingTrivia
                .Where(static t => !t.IsKind(SyntaxKind.WhitespaceTrivia))
                .ToList();

            var closeLeading = new List<SyntaxTrivia>(preservedInnerComments.Count + 1);
            closeLeading.AddRange(preservedInnerComments);
            closeLeading.Add(SyntaxFactory.Whitespace(classIndent));

            var singleCtor = ctorDeclaration
                .WithLeadingTrivia(SyntaxFactory.Whitespace(memberIndent))
                .WithTrailingTrivia(SyntaxFactory.EndOfLine(newline));

            var normalizedHeader = openBraceHasNewline ? classDecl : StripTrailingSpaceBeforeNewLineOnHeader(classDecl);
            updatedClass = normalizedHeader
                .WithOpenBraceToken(
                    SyntaxFactory.Token(
                        openBraceLeading,
                        SyntaxKind.OpenBraceToken,
                        SyntaxFactory.TriviaList(SyntaxFactory.EndOfLine(newline))))
                .WithMembers(SyntaxFactory.SingletonList<MemberDeclarationSyntax>(singleCtor))
                .WithCloseBraceToken(
                    classDecl.CloseBraceToken.WithLeadingTrivia(SyntaxFactory.TriviaList(closeLeading)));
        }
        else
        {
            var members = classDecl.Members;
            var openBrace = classDecl.OpenBraceToken;
            if (!openBrace.TrailingTrivia.Any(SyntaxKind.EndOfLineTrivia) &&
                !members[0].GetLeadingTrivia().Any(SyntaxKind.EndOfLineTrivia))
            {
                openBrace = openBrace.WithTrailingTrivia(openBrace.TrailingTrivia.Add(SyntaxFactory.EndOfLine(newline)));
                var firstMemberToken = members[0].GetFirstToken();
                var adjustedFirstMember = members[0].ReplaceToken(
                    firstMemberToken,
                    firstMemberToken.WithLeadingTrivia(SyntaxFactory.Whitespace(memberIndent)));
                members = members.Replace(members[0], adjustedFirstMember);
            }

            var insertedCtor = ctorDeclaration
                .WithLeadingTrivia(SyntaxFactory.Whitespace(memberIndent))
                .WithTrailingTrivia(SyntaxFactory.EndOfLine(newline), SyntaxFactory.EndOfLine(newline));

            updatedClass = classDecl
                .WithOpenBraceToken(openBrace)
                .WithMembers(members.Insert(0, insertedCtor));
        }

        return document.WithSyntaxRoot(root.ReplaceNode(classDecl, updatedClass));
    }

    private static ConstructorDeclarationSyntax ParseConstructorMember(string className, string intPtrTypeName)
    {
        return (ConstructorDeclarationSyntax)SyntaxFactory.ParseMemberDeclaration(
            $"public {className}({intPtrTypeName} ptr) : base(ptr) {{ }}")!;
    }

    private static ClassDeclarationSyntax StripTrailingSpaceBeforeNewLineOnHeader(ClassDeclarationSyntax classDecl)
    {
        if (classDecl.BaseList is { } baseList)
        {
            var lastToken = baseList.GetLastToken();
            var trimmed = TrimTrailingWhitespaceOnly(lastToken.TrailingTrivia);
            return classDecl.WithBaseList(baseList.ReplaceToken(lastToken, lastToken.WithTrailingTrivia(trimmed)));
        }

        var id = classDecl.Identifier;
        return classDecl.WithIdentifier(id.WithTrailingTrivia(TrimTrailingWhitespaceOnly(id.TrailingTrivia)));
    }

    private static SyntaxTriviaList TrimTrailingWhitespaceOnly(SyntaxTriviaList triviaList)
    {
        if (triviaList.Count == 0 || triviaList.Any(static t => !t.IsKind(SyntaxKind.WhitespaceTrivia)))
        {
            return triviaList;
        }

        return SyntaxTriviaList.Empty;
    }

    private static string ResolveIntPtrTypeDisplay(SemanticModel semanticModel, int position)
    {
        var intPtrSymbols = semanticModel.LookupSymbols(position, name: "IntPtr");
        if (intPtrSymbols.Length == 1 &&
            intPtrSymbols[0] is INamedTypeSymbol { SpecialType: SpecialType.System_IntPtr })
        {
            return "IntPtr";
        }

        var systemLookup = semanticModel.LookupNamespacesAndTypes(position, name: "System");
        if (systemLookup.Length == 1 &&
            systemLookup[0] is INamespaceSymbol { Name: "System", ContainingNamespace.IsGlobalNamespace: true })
        {
            return "System.IntPtr";
        }

        return "global::System.IntPtr";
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
