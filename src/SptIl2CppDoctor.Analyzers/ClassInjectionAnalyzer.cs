using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace SptIl2CppDoctor.Analyzers;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ClassInjectionAnalyzer : DiagnosticAnalyzer
{
    private static readonly ImmutableHashSet<string> UnityCallbackMethodNames =
        ImmutableHashSet.Create(
            StringComparer.Ordinal,
            "Awake",
            "Start",
            "Update",
            "FixedUpdate",
            "LateUpdate",
            "OnGUI",
            "OnDestroy",
            "OnEnable",
            "OnDisable",
            "Reset",
            "OnApplicationQuit",
            "OnApplicationFocus",
            "OnApplicationPause",
            "OnBecameVisible",
            "OnBecameInvisible",
            "OnBeforeTransformParentChanged",
            "OnTransformParentChanged",
            "OnTransformChildrenChanged",
            "OnRectTransformDimensionsChange",
            "OnCanvasGroupChanged",
            "OnCanvasHierarchyChanged",
            "OnValidate",
            "OnDrawGizmos",
            "OnDrawGizmosSelected",
            "OnPostRender",
            "OnPreCull",
            "OnPreRender",
            "OnWillRenderObject",
            "OnMouseDown",
            "OnMouseDrag",
            "OnMouseEnter",
            "OnMouseExit",
            "OnMouseOver",
            "OnMouseUp",
            "OnMouseUpAsButton",
            "OnParticleSystemStopped",
            "OnParticleCollision",
            "OnTriggerEnter",
            "OnTriggerExit",
            "OnTriggerStay",
            "OnCollisionEnter",
            "OnCollisionExit",
            "OnCollisionStay",
            "OnTriggerEnter2D",
            "OnTriggerExit2D",
            "OnTriggerStay2D",
            "OnCollisionEnter2D",
            "OnCollisionExit2D",
            "OnCollisionStay2D",
            "OnControllerColliderHit",
            "OnAnimatorIK",
            "OnAnimatorMove",
            "OnAudioFilterRead",
            "OnRenderImage");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(
            DiagnosticDescriptors.Sptil010MissingIntPtrConstructor,
            DiagnosticDescriptors.Sptil011MissingInvokeBaseConstructor,
            DiagnosticDescriptors.Sptil012UnsupportedIl2CppExportSignature,
            DiagnosticDescriptors.Sptil017NonPointerBaseConstructor,
            DiagnosticDescriptors.Sptil020MissingDerivedConstructorBody);

    public override void Initialize(AnalysisContext context)
    {
        if (context is null)
        {
            throw new ArgumentNullException(nameof(context));
        }

        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterCompilationStartAction(static compilationContext =>
        {
            if (!Il2CppSymbols.ReferencesBepInExIl2Cpp(compilationContext.Compilation))
            {
                return;
            }

            var deferOverlapping = CoexistencePolicy.ShouldDeferOverlappingRules(compilationContext);
            var lazyPrivateProbe = new Lazy<CSharpCompilation>(
                () => Il2CppSymbols.CreatePrivateMetadataProbe(compilationContext.Compilation),
                LazyThreadSafetyMode.ExecutionAndPublication);

            var typeStates = new ConcurrentDictionary<INamedTypeSymbol, TypeAnalysisState>(SymbolEqualityComparer.Default);
            var derivedBodyFlows = new ConcurrentDictionary<IMethodSymbol, BodyFlowNode>(SymbolEqualityComparer.Default);
            var deferredSptil020Candidates = new ConcurrentBag<(INamedTypeSymbol ContainingType, IMethodSymbol Constructor, bool RequireSiblingBodyCall)>();

            // SPTIL012 uses RegisterSymbolAction so C# 14 partial constructors (e.g. [GameClass] types under Roslyn 5.x)
            // never lose diagnostics if RegisterSymbolEndAction is skipped by the compiler driver.
            compilationContext.RegisterSymbolAction(
                symbolContext => AnalyzeNamedTypeSymbol(symbolContext, typeStates),
                SymbolKind.NamedType);

            compilationContext.RegisterSymbolStartAction(
                symbolStartContext => AnalyzeNamedTypeStart(
                    symbolStartContext,
                    typeStates,
                    derivedBodyFlows,
                    deferredSptil020Candidates,
                    lazyPrivateProbe,
                    deferOverlapping),
                SymbolKind.NamedType);

            compilationContext.RegisterCompilationEndAction(endContext =>
            {
                // Fallback for types whose SymbolEnd action was skipped by the compiler driver (e.g. C# 14 partial constructors).
                foreach (var state in typeStates.Values)
                {
                    if (!state.TryClaimForAnalysis())
                    {
                        continue;
                    }

                    AnalyzeManagedSubclass(
                        endContext.ReportDiagnostic,
                        endContext.Compilation,
                        state.NamedType,
                        state.MethodOperations,
                        derivedBodyFlows,
                        state.LocalSptil020Candidates,
                        deferredSptil020Candidates,
                        lazyPrivateProbe,
                        deferOverlapping);

                    state.ClearAfterAnalysis();
                }

                if (deferredSptil020Candidates.IsEmpty)
                {
                    return;
                }

                foreach (var (containingType, ctor, requireSiblingBodyCall) in deferredSptil020Candidates)
                {
                    var canonicalCtor = NormalizeMethodSymbol(ctor);
                    if (requireSiblingBodyCall &&
                        !HasOtherConstructorCallingDerivedConstructorBody(
                            containingType,
                            canonicalCtor,
                            derivedBodyFlows,
                            endContext.Compilation,
                            lazyPrivateProbe))
                    {
                        continue;
                    }

                    var activeStack = new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default);
                    if (!EvaluateBodyFlowCall(
                            canonicalCtor,
                            derivedBodyFlows,
                            endContext.Compilation,
                            lazyPrivateProbe,
                            activeStack))
                    {
                        endContext.ReportDiagnostic(
                            Diagnostic.Create(
                                DiagnosticDescriptors.Sptil020MissingDerivedConstructorBody,
                                GetConstructorPrimaryLocation(ctor),
                                FormatConstructorSignature(containingType, ctor),
                                containingType.Name));
                    }
                }
            });
        });
    }

    private sealed class TypeAnalysisState
    {
        private int _processed;

        public TypeAnalysisState(INamedTypeSymbol namedType)
        {
            NamedType = namedType;
        }

        public INamedTypeSymbol NamedType { get; }
        public ConcurrentDictionary<IMethodSymbol, ImmutableArray<IOperation>> MethodOperations { get; } =
            new(SymbolEqualityComparer.Default);
        public ConcurrentBag<IMethodSymbol> LocalSptil020Candidates { get; } = new();

        public bool TryClaimForAnalysis() => Interlocked.Exchange(ref _processed, 1) == 0;

        public void ClearAfterAnalysis()
        {
            MethodOperations.Clear();
            while (LocalSptil020Candidates.TryTake(out _))
            {
            }
        }
    }

    private static void AnalyzeNamedTypeSymbol(
        SymbolAnalysisContext context,
        ConcurrentDictionary<INamedTypeSymbol, TypeAnalysisState> typeStates)
    {
        if (context.Symbol is not INamedTypeSymbol namedType ||
            namedType.IsGenericType ||
            !Il2CppSymbols.IsManagedIl2CppSubclass(namedType, context.Compilation))
        {
            return;
        }

        AnalyzeExportedInstanceMethods(context, namedType);

        if (!Il2CppSymbols.HasGameClassAttribute(namedType) &&
            HasPartialConstructor(namedType))
        {
            typeStates.GetOrAdd(namedType.OriginalDefinition, _ => new TypeAnalysisState(namedType));
        }
    }

    private static void AnalyzeNamedTypeStart(
        SymbolStartAnalysisContext symbolStartContext,
        ConcurrentDictionary<INamedTypeSymbol, TypeAnalysisState> typeStates,
        ConcurrentDictionary<IMethodSymbol, BodyFlowNode> derivedBodyFlows,
        ConcurrentBag<(INamedTypeSymbol ContainingType, IMethodSymbol Constructor, bool RequireSiblingBodyCall)> deferredSptil020Candidates,
        Lazy<CSharpCompilation> lazyPrivateProbe,
        bool deferOverlapping)
    {
        if (symbolStartContext.Symbol is not INamedTypeSymbol namedType ||
            namedType.IsGenericType ||
            !Il2CppSymbols.IsManagedIl2CppSubclass(namedType, symbolStartContext.Compilation))
        {
            return;
        }

        var isGameClass = Il2CppSymbols.HasGameClassAttribute(namedType);
        if (isGameClass)
        {
            return;
        }

        var state = typeStates.GetOrAdd(namedType.OriginalDefinition, _ => new TypeAnalysisState(namedType));
        var trackBodyFlows = !deferOverlapping || HasMultipleNonIntPtrConstructors(namedType);

        symbolStartContext.RegisterOperationBlockAction(
            opBlockContext =>
            {
                if (opBlockContext.OwningSymbol is not IMethodSymbol method ||
                    method.ContainingType is not { } containingType ||
                    !SymbolEqualityComparer.Default.Equals(containingType.OriginalDefinition, namedType.OriginalDefinition))
                {
                    return;
                }

                RecordMethodOperationBlocks(
                    namedType,
                    method,
                    opBlockContext.OperationBlocks,
                    state,
                    derivedBodyFlows,
                    trackBodyFlows);
            });

        symbolStartContext.RegisterSymbolEndAction(
            symbolEndContext =>
            {
                if (!state.TryClaimForAnalysis())
                {
                    return;
                }

                AnalyzeManagedSubclass(
                    symbolEndContext.ReportDiagnostic,
                    symbolEndContext.Compilation,
                    namedType,
                    state.MethodOperations,
                    derivedBodyFlows,
                    state.LocalSptil020Candidates,
                    deferredSptil020Candidates,
                    lazyPrivateProbe,
                    deferOverlapping);

                state.ClearAfterAnalysis();
            });
    }

    private static void RecordMethodOperationBlocks(
        INamedTypeSymbol namedType,
        IMethodSymbol method,
        ImmutableArray<IOperation> operationBlocks,
        TypeAnalysisState state,
        ConcurrentDictionary<IMethodSymbol, BodyFlowNode> derivedBodyFlows,
        bool trackBodyFlows)
    {
        var originalMethod = NormalizeMethodSymbol(method);
        state.MethodOperations[originalMethod] = operationBlocks;
        derivedBodyFlows[originalMethod] = BuildBodyFlowForBlocks(operationBlocks);

        foreach (var block in operationBlocks)
        {
            foreach (var localFunc in block.Descendants().OfType<ILocalFunctionOperation>())
            {
                derivedBodyFlows[NormalizeMethodSymbol(localFunc.Symbol)] = BuildBodyFlow(localFunc.Body);
            }
        }

        if (!trackBodyFlows)
        {
            return;
        }

        if (!namedType.IsGenericType &&
            method.MethodKind == MethodKind.Constructor &&
            !method.IsStatic &&
            !method.IsImplicitlyDeclared &&
            !IsSingleIntPtrParameterConstructor(method))
        {
            var initializer = FindConstructorInitializerInvocation(operationBlocks);
            if (initializer is not null)
            {
                if (!initializer.IsImplicit &&
                    PassesDerivedConstructorPointerToIntPtrParameter(initializer))
                {
                    state.LocalSptil020Candidates.Add(originalMethod);
                }
            }
            else if (Il2CppSymbols.HasGameClassAttribute(namedType.BaseType))
            {
                var rawInitializer = FindConstructorBodyInitializerOperation(operationBlocks);
                if (rawInitializer is not null &&
                    !rawInitializer.IsImplicit &&
                    ContainsDerivedConstructorPointerCall(rawInitializer))
                {
                    state.LocalSptil020Candidates.Add(originalMethod);
                }
            }
        }
    }

    private static bool HasPartialConstructor(INamedTypeSymbol namedType)
    {
        foreach (var ctor in namedType.InstanceConstructors)
        {
            if (ctor.IsImplicitlyDeclared)
            {
                continue;
            }

            if (ctor.IsPartialDefinition ||
                ctor.PartialDefinitionPart is not null ||
                ctor.PartialImplementationPart is not null)
            {
                return true;
            }

            foreach (var syntaxRef in ctor.DeclaringSyntaxReferences)
            {
                if (syntaxRef.GetSyntax() is ConstructorDeclarationSyntax ctorSyntax &&
                    ctorSyntax.Modifiers.Any(SyntaxKind.PartialKeyword))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool HasMultipleNonIntPtrConstructors(INamedTypeSymbol namedType)
    {
        var count = 0;
        foreach (var ctor in namedType.InstanceConstructors)
        {
            if (ctor.IsImplicitlyDeclared || IsSingleIntPtrParameterConstructor(ctor))
            {
                continue;
            }

            count++;
            if (count >= 2)
            {
                return true;
            }
        }

        return false;
    }

    private static IMethodSymbol NormalizeMethodSymbol(IMethodSymbol method) =>
        (method.PartialDefinitionPart ?? method).OriginalDefinition;

    private static bool IsSameNormalizedParameter(IParameterSymbol first, IParameterSymbol second)
    {
        var firstOriginal = first.OriginalDefinition;
        var secondOriginal = second.OriginalDefinition;
        if (SymbolEqualityComparer.Default.Equals(firstOriginal, secondOriginal))
        {
            return true;
        }

        if (firstOriginal.Ordinal != secondOriginal.Ordinal)
        {
            return false;
        }

        return firstOriginal.ContainingSymbol is IMethodSymbol firstMethod &&
               secondOriginal.ContainingSymbol is IMethodSymbol secondMethod &&
               SymbolEqualityComparer.Default.Equals(
                   NormalizeMethodSymbol(firstMethod),
                   NormalizeMethodSymbol(secondMethod));
    }

    private static Location GetConstructorPrimaryLocation(IMethodSymbol ctor)
    {
        var canonical = NormalizeMethodSymbol(ctor);
        return Il2CppSymbols.GetPrimaryLocation(canonical.PartialImplementationPart ?? canonical);
    }

    private static IEnumerable<SyntaxReference> GetConstructorSyntaxReferences(IMethodSymbol ctor)
    {
        var canonical = NormalizeMethodSymbol(ctor);
        foreach (var syntaxRef in canonical.DeclaringSyntaxReferences)
        {
            yield return syntaxRef;
        }

        if (canonical.PartialImplementationPart is { } impl)
        {
            foreach (var syntaxRef in impl.DeclaringSyntaxReferences)
            {
                yield return syntaxRef;
            }
        }
    }

    private static void AnalyzeManagedSubclass(
        Action<Diagnostic> reportDiagnostic,
        Compilation compilation,
        INamedTypeSymbol namedType,
        ConcurrentDictionary<IMethodSymbol, ImmutableArray<IOperation>> methodOperations,
        ConcurrentDictionary<IMethodSymbol, BodyFlowNode> derivedBodyFlows,
        ConcurrentBag<IMethodSymbol> localSptil020Candidates,
        ConcurrentBag<(INamedTypeSymbol ContainingType, IMethodSymbol Constructor, bool RequireSiblingBodyCall)> deferredSptil020Candidates,
        Lazy<CSharpCompilation> lazyPrivateProbe,
        bool deferOverlapping)
    {
        if (namedType.IsGenericType || Il2CppSymbols.HasGameClassAttribute(namedType))
        {
            return;
        }

        if (!namedType.IsAbstract)
        {
            if (!deferOverlapping && !HasValidPublicIntPtrConstructor(namedType, methodOperations))
            {
                reportDiagnostic(
                    Diagnostic.Create(
                        DiagnosticDescriptors.Sptil010MissingIntPtrConstructor,
                        Il2CppSymbols.GetPrimaryLocation(namedType),
                        namedType.Name));
            }

            AnalyzeNonPointerBaseConstructors(reportDiagnostic, compilation, namedType, methodOperations, deferOverlapping);
        }

        AnalyzeDerivedConstructorPointerFlows(reportDiagnostic, compilation, namedType, methodOperations, deferOverlapping);
        AnalyzeLocalSptil020Candidates(
            reportDiagnostic,
            compilation,
            namedType,
            derivedBodyFlows,
            localSptil020Candidates,
            deferredSptil020Candidates,
            lazyPrivateProbe,
            deferOverlapping);
    }

    private static bool HasValidPublicIntPtrConstructor(
        INamedTypeSymbol namedType,
        ConcurrentDictionary<IMethodSymbol, ImmutableArray<IOperation>> methodOperations)
    {
        foreach (var ctor in namedType.InstanceConstructors)
        {
            if (ctor.IsImplicitlyDeclared ||
                ctor.DeclaredAccessibility != Accessibility.Public ||
                !IsSingleIntPtrParameterConstructor(ctor))
            {
                continue;
            }

            var visited = new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default);
            if (ForwardsParameterToBaseIntPtrConstructor(ctor, ctor.Parameters[0], methodOperations, visited))
            {
                return true;
            }
        }

        return false;
    }

    private static bool ForwardsParameterToBaseIntPtrConstructor(
        IMethodSymbol ctor,
        IParameterSymbol ptrParam,
        ConcurrentDictionary<IMethodSymbol, ImmutableArray<IOperation>> methodOperations,
        HashSet<IMethodSymbol> visited)
    {
        var canonicalCtor = NormalizeMethodSymbol(ctor);
        if (!visited.Add(canonicalCtor))
        {
            return false;
        }

        var initializer = FindConstructorInitializerInvocation(canonicalCtor, methodOperations);
        if (initializer is null)
        {
            return Il2CppSymbols.HasGameClassAttribute(ctor.ContainingType?.BaseType) &&
                   ForwardsParameterToGameClassBaseBySyntax(canonicalCtor, ptrParam);
        }

        if (initializer.IsImplicit)
        {
            return false;
        }

        IParameterSymbol? forwardedTargetParam = null;
        foreach (var argument in initializer.Arguments)
        {
            if (argument.Parameter is null)
            {
                continue;
            }

            var unwrapped = UnwrapIdentityOrIntPtrConversion(argument.Value);
            if (unwrapped is IParameterReferenceOperation paramRef &&
                IsSameNormalizedParameter(paramRef.Parameter, ptrParam))
            {
                forwardedTargetParam = argument.Parameter.OriginalDefinition;
                break;
            }
        }

        if (forwardedTargetParam is null)
        {
            return false;
        }

        var targetCtor = NormalizeMethodSymbol(initializer.TargetMethod);
        if (SymbolEqualityComparer.Default.Equals(targetCtor.ContainingType.OriginalDefinition, ctor.ContainingType.OriginalDefinition))
        {
            return ForwardsParameterToBaseIntPtrConstructor(targetCtor, forwardedTargetParam, methodOperations, visited);
        }

        return forwardedTargetParam.Type.SpecialType == SpecialType.System_IntPtr;
    }

    private static void AnalyzeDerivedConstructorPointerFlows(
        Action<Diagnostic> reportDiagnostic,
        Compilation compilation,
        INamedTypeSymbol namedType,
        ConcurrentDictionary<IMethodSymbol, ImmutableArray<IOperation>> methodOperations,
        bool deferOverlapping)
    {
        if (deferOverlapping && !HasMultipleNonIntPtrConstructors(namedType))
        {
            return;
        }

        var nativeBase = FindNearestNativeIl2CppBase(namedType, compilation);
        if (!RequiresNativeBaseConstructorInvocation(nativeBase))
        {
            return;
        }

        List<IMethodSymbol>? missingInvokeBaseCtors = null;
        var anyConstructorCallsInvokeBase = false;

        foreach (var ctor in namedType.InstanceConstructors)
        {
            if (ctor.IsImplicitlyDeclared)
            {
                continue;
            }

            var canonicalCtor = NormalizeMethodSymbol(ctor);
            var initializer = FindConstructorInitializerInvocation(canonicalCtor, methodOperations);
            IOperation? effectiveInitializer = initializer;
            if (effectiveInitializer is null && Il2CppSymbols.HasGameClassAttribute(namedType.BaseType))
            {
                effectiveInitializer = FindConstructorBodyInitializerOperation(canonicalCtor, methodOperations);
            }

            var callsInvokeBase = false;
            var checkedInvokeBase = false;
            if (deferOverlapping && !IsSingleIntPtrParameterConstructor(ctor))
            {
                var anyVisited = new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default);
                callsInvokeBase = CallsInvokeBaseConstructorInChain(canonicalCtor, methodOperations, compilation, anyVisited);
                checkedInvokeBase = true;
                if (callsInvokeBase)
                {
                    anyConstructorCallsInvokeBase = true;
                }
            }

            if (effectiveInitializer is null || effectiveInitializer.IsImplicit || !ContainsDerivedConstructorPointerCall(effectiveInitializer))
            {
                continue;
            }

            if (!checkedInvokeBase)
            {
                var visited = new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default);
                callsInvokeBase = CallsInvokeBaseConstructorInChain(canonicalCtor, methodOperations, compilation, visited);
                if (callsInvokeBase)
                {
                    anyConstructorCallsInvokeBase = true;
                }
            }

            if (!callsInvokeBase)
            {
                missingInvokeBaseCtors ??= new List<IMethodSymbol>();
                missingInvokeBaseCtors.Add(ctor);
            }
        }

        if (missingInvokeBaseCtors is null || (deferOverlapping && !anyConstructorCallsInvokeBase))
        {
            return;
        }

        foreach (var ctor in missingInvokeBaseCtors)
        {
            reportDiagnostic(
                Diagnostic.Create(
                    DiagnosticDescriptors.Sptil011MissingInvokeBaseConstructor,
                    GetConstructorPrimaryLocation(ctor),
                    FormatConstructorSignature(namedType, ctor),
                    nativeBase!.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat)));
        }
    }

    private static void AnalyzeNonPointerBaseConstructors(
        Action<Diagnostic> reportDiagnostic,
        Compilation compilation,
        INamedTypeSymbol namedType,
        ConcurrentDictionary<IMethodSymbol, ImmutableArray<IOperation>> methodOperations,
        bool deferOverlapping)
    {
        var directBase = namedType.BaseType;
        if (directBase is null || directBase.TypeKind == TypeKind.Error)
        {
            return;
        }

        // In deferred mode, skip NonIntPtrBaseConstructor ONLY on non-UnityEngine.Object subclasses (covered by upstream SPT0305),
        // keeping UnityEngine.Object : base() plus ZeroOrDefaultIntPtr and ImplicitIntWidening everywhere.
        var skipNonIntPtrBaseConstructor =
            deferOverlapping &&
            !Il2CppSymbols.InheritsFrom(namedType, "UnityEngine", "Object");

        foreach (var ctor in namedType.InstanceConstructors)
        {
            if (ctor.IsImplicitlyDeclared || IsSingleIntPtrParameterConstructor(ctor))
            {
                continue;
            }

            var canonicalCtor = NormalizeMethodSymbol(ctor);
            var initializer = FindConstructorInitializerInvocation(canonicalCtor, methodOperations);
            if (initializer is null)
            {
                if (skipNonIntPtrBaseConstructor || !HasImplicitParameterlessBaseInitializer(canonicalCtor, namedType))
                {
                    continue;
                }

                reportDiagnostic(
                    Diagnostic.Create(
                        DiagnosticDescriptors.Sptil017NonPointerBaseConstructor,
                        GetConstructorPrimaryLocation(ctor),
                        BuildSptil017Message(
                            namedType,
                            ctor,
                            baseCtorSignature: $"{directBase.Name}()",
                            baseTypeDisplay: directBase.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat))));
                continue;
            }

            var targetCtor = NormalizeMethodSymbol(initializer.TargetMethod);
            var targetOwner = targetCtor.ContainingType;
            if (targetOwner is null || targetOwner.TypeKind == TypeKind.Error)
            {
                continue;
            }

            if (SymbolEqualityComparer.Default.Equals(targetOwner.OriginalDefinition, namedType.OriginalDefinition))
            {
                if (TryDetectInvalidThisPointerDelegation(
                        initializer,
                        targetCtor,
                        methodOperations,
                        out var thisIsIntWidening))
                {
                    reportDiagnostic(
                        Diagnostic.Create(
                            DiagnosticDescriptors.Sptil017NonPointerBaseConstructor,
                            GetConstructorPrimaryLocation(ctor),
                            BuildSptil017ZeroOrWidenedPointerMessage(
                                namedType,
                                ctor,
                                FormatConstructorSignature(namedType, targetCtor),
                                thisIsIntWidening)));
                }

                continue;
            }

            if (CallsValidIntPtrBaseConstructor(
                    initializer,
                    targetCtor,
                    targetOwner,
                    compilation,
                    out var failureKind))
            {
                continue;
            }

            if (skipNonIntPtrBaseConstructor &&
                failureKind == NonPointerBaseFailureKind.NonIntPtrBaseConstructor)
            {
                continue;
            }

            var message = failureKind == NonPointerBaseFailureKind.NonIntPtrBaseConstructor
                ? BuildSptil017Message(
                    namedType,
                    ctor,
                    FormatConstructorSignature(targetOwner, targetCtor),
                    targetOwner.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat))
                : BuildSptil017ZeroOrWidenedPointerMessage(
                    namedType,
                    ctor,
                    FormatConstructorSignature(targetOwner, targetCtor),
                    isImplicitIntToIntPtrWidening: failureKind == NonPointerBaseFailureKind.ImplicitIntWidening);

            reportDiagnostic(
                Diagnostic.Create(
                    DiagnosticDescriptors.Sptil017NonPointerBaseConstructor,
                    GetConstructorPrimaryLocation(ctor),
                    message));
        }
    }

    private enum NonPointerBaseFailureKind
    {
        None = 0,
        NonIntPtrBaseConstructor = 1,
        ImplicitIntWidening = 2,
        ZeroOrDefaultIntPtr = 3,
    }

    private static string BuildSptil017Message(
        INamedTypeSymbol namedType,
        IMethodSymbol ctor,
        string baseCtorSignature,
        string baseTypeDisplay)
    {
        var ctorSignature = FormatConstructorSignature(namedType, ctor);
        return $"Constructor '{ctorSignature}' on managed Il2CppObjectBase subclass '{namedType.Name}' chains to non-IntPtr base constructor '{baseCtorSignature}', allocating '{baseTypeDisplay}' without InjectedClassData or subclass overrides; chain to ': base(ClassInjector.DerivedConstructorPointer<{namedType.Name}>())' and call 'ClassInjector.DerivedConstructorBody(this)' (plus 'ClassInjector.InvokeBaseConstructor(this, ...)' when needed)";
    }

    private static string BuildSptil017ZeroOrWidenedPointerMessage(
        INamedTypeSymbol namedType,
        IMethodSymbol ctor,
        string targetCtorSignature,
        bool isImplicitIntToIntPtrWidening)
    {
        var ctorSignature = FormatConstructorSignature(namedType, ctor);
        if (isImplicitIntToIntPtrWidening)
        {
            return $"Constructor '{ctorSignature}' on managed Il2CppObjectBase subclass '{namedType.Name}' passes a 32-bit integer to pointer constructor '{targetCtorSignature}' via implicit 'int' -> 'nint' conversion instead of 'ClassInjector.DerivedConstructorPointer<{namedType.Name}>()'; allocate via 'ClassInjector.DerivedConstructorPointer<{namedType.Name}>()' and pass constructor arguments via 'ClassInjector.InvokeBaseConstructor(this, ...)'";
        }

        return $"Constructor '{ctorSignature}' on managed Il2CppObjectBase subclass '{namedType.Name}' passes a zero/default IntPtr to pointer constructor '{targetCtorSignature}' instead of 'ClassInjector.DerivedConstructorPointer<{namedType.Name}>()'; allocate via 'ClassInjector.DerivedConstructorPointer<{namedType.Name}>()' and call 'ClassInjector.DerivedConstructorBody(this)'";
    }

    private static bool TryDetectInvalidThisPointerDelegation(
        IInvocationOperation initializer,
        IMethodSymbol targetCtor,
        ConcurrentDictionary<IMethodSymbol, ImmutableArray<IOperation>> methodOperations,
        out bool isImplicitIntToIntPtrWidening)
    {
        isImplicitIntToIntPtrWidening = false;
        foreach (var argument in initializer.Arguments)
        {
            if (argument.Parameter is null)
            {
                continue;
            }

            var targetParam = argument.Parameter.OriginalDefinition;
            if (targetParam.RefKind != RefKind.None ||
                targetParam.Type.SpecialType != SpecialType.System_IntPtr)
            {
                continue;
            }

            var visited = new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default);
            if (!ForwardsParameterToBaseIntPtrConstructor(targetCtor, targetParam, methodOperations, visited))
            {
                continue;
            }

            if (IsImplicitNonPointerIntegerToIntPtrConversion(argument.Value))
            {
                isImplicitIntToIntPtrWidening = true;
                return true;
            }

            if (IsZeroOrDefaultIntPtr(argument.Value))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasImplicitParameterlessBaseInitializer(IMethodSymbol originalCtor, INamedTypeSymbol namedType)
    {
        var isPrimaryCtor = false;
        foreach (var syntaxRef in GetConstructorSyntaxReferences(originalCtor))
        {
            var syntax = syntaxRef.GetSyntax();
            if (syntax is ConstructorDeclarationSyntax ctorSyntax)
            {
                if (ctorSyntax.Initializer is not null)
                {
                    return false;
                }

                if (ctorSyntax.Body is not null || ctorSyntax.ExpressionBody is not null)
                {
                    return true;
                }
            }
            else if (syntax is ClassDeclarationSyntax { ParameterList: not null })
            {
                isPrimaryCtor = true;
            }
        }

        if (!isPrimaryCtor)
        {
            return false;
        }

        foreach (var typeSyntaxRef in namedType.DeclaringSyntaxReferences)
        {
            if (typeSyntaxRef.GetSyntax() is ClassDeclarationSyntax { BaseList: { } baseList })
            {
                foreach (var baseEntry in baseList.Types)
                {
                    if (baseEntry is PrimaryConstructorBaseTypeSyntax)
                    {
                        return false;
                    }
                }
            }
        }

        return true;
    }

    private static bool IsSingleIntPtrParameterConstructor(IMethodSymbol method)
    {
        return method.Parameters.Length == 1 &&
               method.Parameters[0].RefKind == RefKind.None &&
               method.Parameters[0].Type.SpecialType == SpecialType.System_IntPtr;
    }

    private static bool CallsValidIntPtrBaseConstructor(
        IInvocationOperation initializer,
        IMethodSymbol targetCtor,
        INamedTypeSymbol targetOwner,
        Compilation compilation,
        out NonPointerBaseFailureKind failureKind)
    {
        failureKind = NonPointerBaseFailureKind.NonIntPtrBaseConstructor;
        if (initializer.IsImplicit)
        {
            return false;
        }

        if (!Il2CppSymbols.IsManagedIl2CppSubclass(targetOwner, compilation))
        {
            if (!IsSingleIntPtrParameterConstructor(targetCtor) || initializer.Arguments.Length != 1)
            {
                return false;
            }

            var argValue = initializer.Arguments[0].Value;
            if (IsImplicitNonPointerIntegerToIntPtrConversion(argValue))
            {
                failureKind = NonPointerBaseFailureKind.ImplicitIntWidening;
                return false;
            }

            if (IsZeroOrDefaultIntPtr(argValue))
            {
                failureKind = NonPointerBaseFailureKind.ZeroOrDefaultIntPtr;
                return false;
            }

            failureKind = NonPointerBaseFailureKind.None;
            return true;
        }

        var sawFallbackFailure = NonPointerBaseFailureKind.NonIntPtrBaseConstructor;
        foreach (var argument in initializer.Arguments)
        {
            if (argument.Parameter is null)
            {
                continue;
            }

            var targetParam = argument.Parameter.OriginalDefinition;
            if (targetParam.RefKind != RefKind.None ||
                targetParam.Type.SpecialType != SpecialType.System_IntPtr)
            {
                continue;
            }

            var visited = new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default);
            if (!ManagedAncestorConstructorForwardsIntPtrParameter(targetCtor, targetParam, compilation, visited))
            {
                continue;
            }

            if (IsImplicitNonPointerIntegerToIntPtrConversion(argument.Value))
            {
                sawFallbackFailure = NonPointerBaseFailureKind.ImplicitIntWidening;
                continue;
            }

            if (IsZeroOrDefaultIntPtr(argument.Value))
            {
                sawFallbackFailure = NonPointerBaseFailureKind.ZeroOrDefaultIntPtr;
                continue;
            }

            failureKind = NonPointerBaseFailureKind.None;
            return true;
        }

        failureKind = sawFallbackFailure;
        return false;
    }

    private static bool IsZeroOrDefaultIntPtr(IOperation operation)
    {
        var unwrapped = UnwrapIdentityOrIntPtrConversion(operation);
        if (unwrapped is IDefaultValueOperation)
        {
            return true;
        }

        if (unwrapped is IFieldReferenceOperation fieldRef &&
            string.Equals(fieldRef.Field.Name, "Zero", StringComparison.Ordinal) &&
            fieldRef.Field.ContainingType?.SpecialType == SpecialType.System_IntPtr)
        {
            return true;
        }

        if (unwrapped is IObjectCreationOperation { Type.SpecialType: SpecialType.System_IntPtr } creation)
        {
            return creation.Arguments.Length == 0 ||
                   (creation.Arguments.Length == 1 && IsZeroIntegerConstant(creation.Arguments[0].Value));
        }

        return IsZeroIntegerConstant(unwrapped);
    }

    private static bool IsZeroIntegerConstant(IOperation operation)
    {
        if (!operation.ConstantValue.HasValue)
        {
            return false;
        }

        return operation.ConstantValue.Value switch
        {
            int i => i == 0,
            long l => l == 0L,
            short s => s == 0,
            sbyte sb => sb == 0,
            byte b => b == 0,
            ushort us => us == 0,
            uint ui => ui == 0U,
            ulong ul => ul == 0UL,
            _ => false,
        };
    }

    private static bool IsImplicitNonPointerIntegerToIntPtrConversion(IOperation operation)
    {
        if (operation is IConversionOperation { IsImplicit: true } conversion &&
            conversion.Type?.SpecialType == SpecialType.System_IntPtr &&
            conversion.Operand.Type is { } operandType)
        {
            return operandType.SpecialType is
                SpecialType.System_SByte or
                SpecialType.System_Byte or
                SpecialType.System_Int16 or
                SpecialType.System_UInt16 or
                SpecialType.System_Int32;
        }

        return false;
    }

    private static bool ManagedAncestorConstructorForwardsIntPtrParameter(
        IMethodSymbol ancestorCtor,
        IParameterSymbol intPtrParam,
        Compilation compilation,
        HashSet<IMethodSymbol> visited)
    {
        var originalCtor = NormalizeMethodSymbol(ancestorCtor);
        if (!visited.Add(originalCtor))
        {
            return false;
        }

        if (originalCtor.DeclaringSyntaxReferences.IsEmpty && originalCtor.PartialImplementationPart is null)
        {
            return true;
        }

        if (Il2CppSymbols.HasGameClassAttribute(originalCtor.ContainingType) &&
            IsSingleIntPtrParameterConstructor(originalCtor))
        {
            return true;
        }

        foreach (var syntaxRef in GetConstructorSyntaxReferences(originalCtor))
        {
            var syntax = syntaxRef.GetSyntax();
            if (syntax is ConstructorDeclarationSyntax ctorSyntax)
            {
                if (ctorSyntax.Initializer is { } initializer)
                {
                    var paramName = intPtrParam.Ordinal >= 0 && intPtrParam.Ordinal < ctorSyntax.ParameterList.Parameters.Count
                        ? ctorSyntax.ParameterList.Parameters[intPtrParam.Ordinal].Identifier.ValueText
                        : intPtrParam.Name;
                    if (InitializerSyntaxForwardsIntPtrParameter(
                            originalCtor,
                            paramName,
                            initializer.ArgumentList,
                            isThisInitializer: string.Equals(initializer.ThisOrBaseKeyword.ValueText, "this", StringComparison.Ordinal),
                            compilation,
                            visited))
                    {
                        return true;
                    }
                }
            }
            else if (syntax is ClassDeclarationSyntax { ParameterList: not null, BaseList: { } baseList })
            {
                foreach (var baseEntry in baseList.Types)
                {
                    if (baseEntry is PrimaryConstructorBaseTypeSyntax primaryBase &&
                        InitializerSyntaxForwardsIntPtrParameter(
                            originalCtor,
                            intPtrParam.Name,
                            primaryBase.ArgumentList,
                            isThisInitializer: false,
                            compilation,
                            visited))
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }

    private static bool InitializerSyntaxForwardsIntPtrParameter(
        IMethodSymbol sourceCtor,
        string intPtrParamName,
        ArgumentListSyntax argumentList,
        bool isThisInitializer,
        Compilation compilation,
        HashSet<IMethodSymbol> visited)
    {
        var arguments = argumentList.Arguments;
        var forwardedArgIndex = -1;
        string? forwardedNamedParam = null;

        for (var i = 0; i < arguments.Count; i++)
        {
            var expr = UnwrapParenthesesAndIntPtrCastSyntax(arguments[i].Expression);
            if (expr is IdentifierNameSyntax id &&
                string.Equals(id.Identifier.ValueText, intPtrParamName, StringComparison.Ordinal))
            {
                forwardedArgIndex = i;
                forwardedNamedParam = arguments[i].NameColon?.Name.Identifier.ValueText;
                break;
            }
        }

        if (forwardedArgIndex < 0)
        {
            return false;
        }

        var targetType = isThisInitializer
            ? sourceCtor.ContainingType
            : sourceCtor.ContainingType.BaseType;
        if (targetType is null || targetType.TypeKind == TypeKind.Error)
        {
            return true;
        }

        if (!Il2CppSymbols.IsManagedIl2CppSubclass(targetType, compilation))
        {
            return arguments.Count == 1 && HasAccessibleSingleIntPtrConstructor(targetType);
        }

        if (!isThisInitializer && Il2CppSymbols.HasGameClassAttribute(targetType))
        {
            return arguments.Count == 1;
        }

        foreach (var candidate in targetType.InstanceConstructors)
        {
            if (candidate.IsImplicitlyDeclared || !AcceptsArgumentCount(candidate, arguments.Count))
            {
                continue;
            }

            var candidateParam = ResolveCandidateParameter(candidate.OriginalDefinition, forwardedArgIndex, forwardedNamedParam);
            if (candidateParam is null ||
                candidateParam.RefKind != RefKind.None ||
                candidateParam.Type.SpecialType != SpecialType.System_IntPtr)
            {
                continue;
            }

            var branchVisited = new HashSet<IMethodSymbol>(visited, SymbolEqualityComparer.Default);
            if (ManagedAncestorConstructorForwardsIntPtrParameter(candidate.OriginalDefinition, candidateParam, compilation, branchVisited))
            {
                return true;
            }
        }

        return false;
    }

    private static ExpressionSyntax UnwrapParenthesesAndIntPtrCastSyntax(ExpressionSyntax expression)
    {
        var current = expression;
        while (true)
        {
            if (current is ParenthesizedExpressionSyntax parenthesized)
            {
                current = parenthesized.Expression;
                continue;
            }

            if (current is CastExpressionSyntax cast && IsIntPtrTypeSyntax(cast.Type))
            {
                current = cast.Expression;
                continue;
            }

            return current;
        }
    }

    private static bool IsIntPtrTypeSyntax(TypeSyntax typeSyntax)
    {
        return typeSyntax switch
        {
            IdentifierNameSyntax id => id.Identifier.ValueText is "IntPtr" or "nint",
            QualifiedNameSyntax qualified => qualified.Right.Identifier.ValueText is "IntPtr",
            AliasQualifiedNameSyntax aliasQualified => aliasQualified.Name.Identifier.ValueText is "IntPtr",
            _ => false,
        };
    }

    private static bool HasAccessibleSingleIntPtrConstructor(INamedTypeSymbol targetType)
    {
        foreach (var ctor in targetType.InstanceConstructors)
        {
            if (ctor.DeclaredAccessibility != Accessibility.Private && IsSingleIntPtrParameterConstructor(ctor))
            {
                return true;
            }
        }

        return false;
    }

    private static IParameterSymbol? ResolveCandidateParameter(
        IMethodSymbol candidate,
        int argIndex,
        string? namedParam)
    {
        if (!string.IsNullOrEmpty(namedParam))
        {
            foreach (var param in candidate.Parameters)
            {
                if (string.Equals(param.Name, namedParam, StringComparison.Ordinal))
                {
                    return param;
                }
            }

            return null;
        }

        return argIndex < candidate.Parameters.Length ? candidate.Parameters[argIndex] : null;
    }

    private static void AnalyzeExportedInstanceMethods(SymbolAnalysisContext context, INamedTypeSymbol namedType)
    {
        var compilation = context.Compilation;
        var candidateMethods = new List<IMethodSymbol>();
        var boundCleanMethodNames = new HashSet<string>(StringComparer.Ordinal);

        foreach (var member in namedType.GetMembers())
        {
            if (member is not IMethodSymbol method ||
                method.IsStatic ||
                !IsClassInjectorReflectedInstanceMethodKind(method.MethodKind) ||
                string.Equals(method.Name, "Finalize", StringComparison.Ordinal))
            {
                continue;
            }

            if (method.IsImplicitlyDeclared &&
                (method.AssociatedSymbol is null || method.AssociatedSymbol.IsImplicitlyDeclared))
            {
                continue;
            }

            candidateMethods.Add(method);

            if (!HasHideFromIl2Cpp(method) &&
                !TryFindUnsupportedExportReason(method, compilation, out _))
            {
                boundCleanMethodNames.Add(method.Name);
                foreach (var explicitImpl in method.ExplicitInterfaceImplementations)
                {
                    boundCleanMethodNames.Add(explicitImpl.Name);
                }
            }
        }

        if (candidateMethods.Count == 0)
        {
            return;
        }

        var il2CppSlotNames = CollectIl2CppVirtualAndInterfaceSlotNames(namedType, compilation);
        var isUnityScript =
            Il2CppSymbols.InheritsFrom(namedType, "UnityEngine", "MonoBehaviour") ||
            Il2CppSymbols.InheritsFrom(namedType, "UnityEngine", "ScriptableObject");
        var reportedSymbols = new HashSet<ISymbol>(SymbolEqualityComparer.Default);

        foreach (var method in candidateMethods)
        {
            if (HasHideFromIl2Cpp(method))
            {
                continue;
            }

            if (!TryFindUnsupportedExportReason(method, compilation, out var unsupportedReason))
            {
                continue;
            }

            var isDirectIl2CppOverrideOrExplicitImpl = IsDirectIl2CppOverrideOrInterfaceImplementation(method, compilation);

            // Any unsupported method whose types still pass runtime ClassInjector.IsTypeSupported (generic methods,
            // by-ref returns, or closed generic managed Il2CppObjectBase subclasses) bypasses ReportIneligible and
            // either exports a 0x0 MethodPointer or crashes ConvertMethodInfo at registration time.
            var crashesOrExportsNullTrampoline = AllTypesPassRuntimeIsTypeSupported(method, compilation);

            // Methods overriding/implementing an IL2CPP slot, matching an unbound IL2CPP base/interface slot,
            // or declaring an unbound Unity message callback silently fail IL2CPP binding when unsupported types are used.
            var isUnboundNamedIl2CppOrUnitySlot =
                !boundCleanMethodNames.Contains(method.Name) &&
                (il2CppSlotNames.Contains(method.Name) ||
                 (isUnityScript && UnityCallbackMethodNames.Contains(method.Name)));

            if (!crashesOrExportsNullTrampoline &&
                !isDirectIl2CppOverrideOrExplicitImpl &&
                !isUnboundNamedIl2CppOrUnitySlot)
            {
                continue;
            }

            var reportSymbol = method.AssociatedSymbol ?? (ISymbol)method;
            if (!reportedSymbols.Add(reportSymbol))
            {
                continue;
            }

            var message = BuildSptil012Message(
                namedType,
                reportSymbol,
                unsupportedReason,
                isDirectIl2CppOverrideOrExplicitImpl || isUnboundNamedIl2CppOrUnitySlot);

            context.ReportDiagnostic(
                Diagnostic.Create(
                    DiagnosticDescriptors.Sptil012UnsupportedIl2CppExportSignature,
                    Il2CppSymbols.GetPrimaryLocation(reportSymbol),
                    message));
        }
    }

    private static bool IsClassInjectorReflectedInstanceMethodKind(MethodKind kind)
    {
        return kind is
            MethodKind.Ordinary or
            MethodKind.ExplicitInterfaceImplementation or
            MethodKind.PropertyGet or
            MethodKind.PropertySet or
            MethodKind.EventAdd or
            MethodKind.EventRemove;
    }

    private static string BuildSptil012Message(
        INamedTypeSymbol namedType,
        ISymbol memberSymbol,
        string unsupportedReason,
        bool targetsIl2CppOrUnitySlot)
    {
        var kindLabel = memberSymbol.Kind == SymbolKind.Method ? "Method" : "Member";
        if (targetsIl2CppOrUnitySlot)
        {
            return $"{kindLabel} '{namedType.Name}.{memberSymbol.Name}' targets an IL2CPP or Unity callback slot but {unsupportedReason}; use IL2CPP-supported interop types or mark managed-only members with '[HideFromIl2Cpp]'";
        }

        return $"Injected {kindLabel.ToLowerInvariant()} '{namedType.Name}.{memberSymbol.Name}' {unsupportedReason} and cannot be marshaled by ClassInjector; add '[HideFromIl2Cpp]' so ClassInjector does not export or crash on an invalid native entry";
    }

    private static bool HasHideFromIl2Cpp(IMethodSymbol method)
    {
        if (Il2CppSymbols.HasAttribute(method, "Il2CppInterop.Runtime.Attributes", "HideFromIl2CppAttribute"))
        {
            return true;
        }

        return method.AssociatedSymbol is not null &&
               Il2CppSymbols.HasAttribute(method.AssociatedSymbol, "Il2CppInterop.Runtime.Attributes", "HideFromIl2CppAttribute");
    }

    private static HashSet<string> CollectIl2CppVirtualAndInterfaceSlotNames(INamedTypeSymbol namedType, Compilation compilation)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);

        for (var baseType = namedType.BaseType; baseType is not null; baseType = baseType.BaseType)
        {
            if (Il2CppSymbols.IsManagedIl2CppSubclass(baseType, compilation))
            {
                continue;
            }

            foreach (var member in baseType.GetMembers())
            {
                if (member is IMethodSymbol { IsStatic: false } baseMethod &&
                    IsClassInjectorReflectedInstanceMethodKind(baseMethod.MethodKind) &&
                    (baseMethod.IsVirtual || baseMethod.IsAbstract || baseMethod.IsOverride))
                {
                    names.Add(baseMethod.Name);
                }
            }
        }

        foreach (var iface in namedType.AllInterfaces)
        {
            if (!IsNativeIl2CppInterface(iface, compilation))
            {
                continue;
            }

            foreach (var member in iface.GetMembers())
            {
                if (member is IMethodSymbol { IsStatic: false } ifaceMethod &&
                    IsClassInjectorReflectedInstanceMethodKind(ifaceMethod.MethodKind))
                {
                    names.Add(ifaceMethod.Name);
                }
            }
        }

        return names;
    }

    private static bool IsDirectIl2CppOverrideOrInterfaceImplementation(IMethodSymbol method, Compilation compilation)
    {
        for (var overridden = method.OverriddenMethod; overridden is not null; overridden = overridden.OverriddenMethod)
        {
            if (!Il2CppSymbols.IsManagedIl2CppSubclass(overridden.ContainingType, compilation))
            {
                return true;
            }
        }

        foreach (var explicitImpl in method.ExplicitInterfaceImplementations)
        {
            if (IsNativeIl2CppInterface(explicitImpl.ContainingType, compilation))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryFindUnsupportedExportReason(
        IMethodSymbol method,
        Compilation compilation,
        out string reason)
    {
        if (method.IsGenericMethod)
        {
            reason = "declares generic type parameters (ClassInjector cannot emit generic method trampolines)";
            return true;
        }

        if (method.RefKind != RefKind.None)
        {
            reason = $"uses a by-ref return ('{FormatType(method.ReturnType)}')";
            return true;
        }

        if (!IsSupportedNonGenericExportType(method.ReturnType, compilation, isByRef: false, out var returnReason))
        {
            reason = $"returns unsupported {returnReason}";
            return true;
        }

        foreach (var parameter in method.Parameters)
        {
            var isByRef = parameter.RefKind != RefKind.None;
            if (!IsSupportedNonGenericExportType(parameter.Type, compilation, isByRef, out var paramReason))
            {
                reason = $"takes parameter '{parameter.Name}' with unsupported {paramReason}";
                return true;
            }
        }

        reason = string.Empty;
        return false;
    }

    private static bool AllTypesPassRuntimeIsTypeSupported(IMethodSymbol method, Compilation compilation)
    {
        if (!PassesRuntimeIsTypeSupported(method.ReturnType, compilation))
        {
            return false;
        }

        foreach (var parameter in method.Parameters)
        {
            if (!PassesRuntimeIsTypeSupported(parameter.Type, compilation))
            {
                return false;
            }
        }

        return true;
    }

    private static bool PassesRuntimeIsTypeSupported(ITypeSymbol type, Compilation compilation)
    {
        if (type.TypeKind == TypeKind.TypeParameter)
        {
            return true;
        }

        if (type is INamedTypeSymbol { TypeKind: TypeKind.Class } classType &&
            (Il2CppSymbols.IsExactType(classType, "Il2CppInterop.Runtime.InteropTypes", "Il2CppObjectBase") ||
             Il2CppSymbols.InheritsFrom(classType, "Il2CppInterop.Runtime.InteropTypes", "Il2CppObjectBase")) &&
            Il2CppSymbols.HasPublicIntPtrConstructor(classType))
        {
            return true;
        }

        return IsSupportedNonGenericExportType(type, compilation, isByRef: false, out _);
    }

    private static bool IsSupportedNonGenericExportType(
        ITypeSymbol? type,
        Compilation compilation,
        bool isByRef,
        out string reason)
    {
        reason = string.Empty;
        if (type is null || type.TypeKind == TypeKind.Error)
        {
            return true;
        }

        if (type.TypeKind == TypeKind.TypeParameter)
        {
            reason = $"generic type parameter '{type.Name}'";
            return false;
        }

        if (type.IsRefLikeType)
        {
            reason = $"ref-struct type '{FormatType(type)}'";
            return false;
        }

        if (type.TypeKind is TypeKind.Pointer or TypeKind.FunctionPointer or TypeKind.Dynamic)
        {
            reason = $"unmanaged pointer/dynamic type '{FormatType(type)}'";
            return false;
        }

        if (type.TypeKind == TypeKind.Array)
        {
            reason = $"managed array '{FormatType(type)}' (use 'Il2CppStructArray<T>', 'Il2CppReferenceArray<T>', or 'Il2CppStringArray')";
            return false;
        }

        if (type.TypeKind == TypeKind.Delegate)
        {
            reason = $"managed delegate '{FormatType(type)}' (use an 'Il2CppSystem.*' or game delegate wrapper)";
            return false;
        }

        if (type.SpecialType is SpecialType.System_Void or SpecialType.System_String ||
            IsClrPrimitiveSpecialType(type.SpecialType))
        {
            return true;
        }

        if (type.IsValueType)
        {
            if (IsIl2CppBackedValueType(type, compilation))
            {
                return true;
            }

            var prefix = isByRef ? "by-ref ('in'/'out'/'ref') non-IL2CPP value type" : "non-IL2CPP value type";
            reason = $"{prefix} '{FormatType(type)}'";
            return false;
        }

        if (type.TypeKind == TypeKind.Interface)
        {
            if (IsNativeIl2CppInterface(type, compilation) && !ContainsTypeParameters(type))
            {
                return true;
            }

            reason = IsManagedCollectionOrEnumeratorType(type)
                ? $"managed collection/enumerator interface '{FormatType(type)}' (use 'Il2CppSystem.Collections.*')"
                : $"managed interface '{FormatType(type)}'";
            return false;
        }

        if (type is INamedTypeSymbol { TypeKind: TypeKind.Class } classType)
        {
            if (!ContainsTypeParameters(classType) &&
                (Il2CppSymbols.IsExactType(classType, "Il2CppInterop.Runtime.InteropTypes", "Il2CppObjectBase") ||
                 Il2CppSymbols.InheritsFrom(classType, "Il2CppInterop.Runtime.InteropTypes", "Il2CppObjectBase")))
            {
                if (Il2CppSymbols.IsManagedIl2CppSubclass(classType, compilation) && classType.IsGenericType)
                {
                    reason = $"generic managed Il2CppObjectBase subclass '{FormatType(classType)}'";
                    return false;
                }

                if (Il2CppSymbols.HasPublicIntPtrConstructor(classType))
                {
                    return true;
                }

                reason = $"Il2CppObjectBase type '{FormatType(classType)}' lacking a public '(IntPtr)' constructor";
                return false;
            }

            if (IsManagedTaskType(classType))
            {
                reason = $"managed Task type '{FormatType(classType)}' (use 'Il2CppSystem.Threading.Tasks.Task' via '.ToIl2Cpp()')";
                return false;
            }

            if (IsManagedCollectionOrEnumeratorType(classType))
            {
                reason = $"managed collection '{FormatType(classType)}' (use 'Il2CppSystem.Collections.*' via 'Il2CppConversions')";
                return false;
            }
        }

        reason = $"managed type '{FormatType(type)}'";
        return false;
    }

    private static bool IsClrPrimitiveSpecialType(SpecialType specialType)
    {
        return specialType is
            SpecialType.System_Boolean or
            SpecialType.System_Byte or
            SpecialType.System_SByte or
            SpecialType.System_Int16 or
            SpecialType.System_UInt16 or
            SpecialType.System_Int32 or
            SpecialType.System_UInt32 or
            SpecialType.System_Int64 or
            SpecialType.System_UInt64 or
            SpecialType.System_IntPtr or
            SpecialType.System_UIntPtr or
            SpecialType.System_Char or
            SpecialType.System_Single or
            SpecialType.System_Double;
    }

    private static bool IsIl2CppBackedValueType(ITypeSymbol type, Compilation compilation)
    {
        if (ContainsTypeParameters(type))
        {
            return false;
        }

        var original = type.OriginalDefinition;
        if (SymbolEqualityComparer.Default.Equals(original.ContainingAssembly, compilation.Assembly))
        {
            return original is INamedTypeSymbol inSourceNamed &&
                   Il2CppSymbols.IsIl2CppGeneratedWrapper(inSourceNamed);
        }

        var ns = original.ContainingNamespace?.ToDisplayString() ?? string.Empty;
        if (ns.Equals("System", StringComparison.Ordinal) ||
            ns.StartsWith("System.", StringComparison.Ordinal) ||
            ns.Equals("Microsoft", StringComparison.Ordinal) ||
            ns.StartsWith("Microsoft.", StringComparison.Ordinal) ||
            ns.Equals("BepInEx", StringComparison.Ordinal) ||
            ns.StartsWith("BepInEx.", StringComparison.Ordinal) ||
            ns.Equals("HarmonyLib", StringComparison.Ordinal) ||
            ns.StartsWith("HarmonyLib.", StringComparison.Ordinal) ||
            ns.Equals("SPTushonka", StringComparison.Ordinal) ||
            ns.StartsWith("SPTushonka.", StringComparison.Ordinal))
        {
            return false;
        }

        var asmName = original.ContainingAssembly?.Name ?? string.Empty;
        if (asmName.Equals("mscorlib", StringComparison.OrdinalIgnoreCase) ||
            asmName.Equals("netstandard", StringComparison.OrdinalIgnoreCase) ||
            asmName.Equals("System.Runtime", StringComparison.OrdinalIgnoreCase) ||
            asmName.Equals("System.Private.CoreLib", StringComparison.OrdinalIgnoreCase) ||
            asmName.StartsWith("System.", StringComparison.OrdinalIgnoreCase) ||
            asmName.StartsWith("Microsoft.", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return true;
    }

    private static bool IsNativeIl2CppInterface(ITypeSymbol? type, Compilation compilation)
    {
        if (type is not INamedTypeSymbol { TypeKind: TypeKind.Interface } iface)
        {
            return false;
        }

        if (SymbolEqualityComparer.Default.Equals(iface.OriginalDefinition.ContainingAssembly, compilation.Assembly) &&
            !Il2CppSymbols.IsIl2CppGeneratedWrapper(iface.OriginalDefinition))
        {
            return false;
        }

        return Il2CppSymbols.ImplementsInterface(iface, "Il2CppInterop.Runtime.InteropTypes", "IIl2CppObjectBase");
    }

    private static bool ContainsTypeParameters(ITypeSymbol type)
    {
        if (type.TypeKind == TypeKind.TypeParameter)
        {
            return true;
        }

        if (type is INamedTypeSymbol { IsGenericType: true } named)
        {
            foreach (var arg in named.TypeArguments)
            {
                if (ContainsTypeParameters(arg))
                {
                    return true;
                }
            }
        }

        if (type is IArrayTypeSymbol array)
        {
            return ContainsTypeParameters(array.ElementType);
        }

        return false;
    }

    private static bool IsManagedTaskType(INamedTypeSymbol type)
    {
        var original = type.OriginalDefinition;
        return Il2CppSymbols.HasFullNamespace(original.ContainingNamespace, "System.Threading.Tasks") &&
               original.MetadataName is "Task" or "Task`1" or "ValueTask" or "ValueTask`1";
    }

    private static bool IsManagedCollectionOrEnumeratorType(ITypeSymbol type)
    {
        var ns = type.OriginalDefinition.ContainingNamespace?.ToDisplayString() ?? string.Empty;
        return ns.Equals("System.Collections", StringComparison.Ordinal) ||
               ns.StartsWith("System.Collections.", StringComparison.Ordinal);
    }

    private static string FormatType(ITypeSymbol type)
    {
        return type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
    }

    private static INamedTypeSymbol? FindNearestNativeIl2CppBase(INamedTypeSymbol namedType, Compilation compilation)
    {
        var current = namedType.BaseType;
        while (current is not null && Il2CppSymbols.IsManagedIl2CppSubclass(current, compilation))
        {
            current = current.BaseType;
        }

        return current;
    }

    private static bool RequiresNativeBaseConstructorInvocation(INamedTypeSymbol? nativeBase)
    {
        if (nativeBase is null || nativeBase.TypeKind == TypeKind.Error)
        {
            return false;
        }

        var original = nativeBase.OriginalDefinition;
        if (Il2CppSymbols.IsExactType(original, "Il2CppInterop.Runtime.InteropTypes", "Il2CppObjectBase") ||
            Il2CppSymbols.IsExactType(original, "Il2CppSystem", "Object") ||
            IsUnityEngineLifecycleObjectBase(original))
        {
            return false;
        }

        foreach (var ctor in nativeBase.InstanceConstructors)
        {
            if (ctor.DeclaredAccessibility is Accessibility.Private)
            {
                continue;
            }

            if (!IsSingleIntPtrParameterConstructor(ctor))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsUnityEngineLifecycleObjectBase(INamedTypeSymbol original)
    {
        return Il2CppSymbols.IsExactType(original, "UnityEngine", "Object") ||
               Il2CppSymbols.IsExactType(original, "UnityEngine", "Component") ||
               Il2CppSymbols.IsExactType(original, "UnityEngine", "Behaviour") ||
               Il2CppSymbols.IsExactType(original, "UnityEngine", "MonoBehaviour") ||
               Il2CppSymbols.IsExactType(original, "UnityEngine", "ScriptableObject");
    }

    private static bool ContainsDerivedConstructorPointerCall(IOperation operation)
    {
        foreach (var child in operation.DescendantsAndSelf())
        {
            if (child is IInvocationOperation invocation &&
                string.Equals(invocation.TargetMethod.Name, "DerivedConstructorPointer", StringComparison.Ordinal) &&
                Il2CppSymbols.IsExactType(invocation.TargetMethod.ContainingType, "Il2CppInterop.Runtime.Injection", "ClassInjector"))
            {
                return true;
            }
        }

        return false;
    }

    private static bool PassesDerivedConstructorPointerToIntPtrParameter(IInvocationOperation initializer)
    {
        foreach (var argument in initializer.Arguments)
        {
            if (argument.Parameter is null ||
                argument.Parameter.RefKind != RefKind.None ||
                argument.Parameter.Type.SpecialType != SpecialType.System_IntPtr)
            {
                continue;
            }

            if (ContainsDerivedConstructorPointerCall(argument.Value))
            {
                return true;
            }
        }

        return false;
    }

    private abstract class BodyFlowNode
    {
        public static readonly BodyFlowNode AlwaysFalse = new ConstantNode(false);
        public static readonly BodyFlowNode AlwaysTrue = new ConstantNode(true);

        public sealed class ConstantNode : BodyFlowNode
        {
            public ConstantNode(bool value) => Value = value;
            public bool Value { get; }
        }

        public sealed class CallNode : BodyFlowNode
        {
            public CallNode(IMethodSymbol target) => Target = target;
            public IMethodSymbol Target { get; }
        }

        public sealed class AnyNode : BodyFlowNode
        {
            public AnyNode(ImmutableArray<BodyFlowNode> items) => Items = items;
            public ImmutableArray<BodyFlowNode> Items { get; }
        }

        public sealed class AllNode : BodyFlowNode
        {
            public AllNode(ImmutableArray<BodyFlowNode> items) => Items = items;
            public ImmutableArray<BodyFlowNode> Items { get; }
        }
    }

    private static BodyFlowNode BuildBodyFlowForBlocks(ImmutableArray<IOperation> blocks)
    {
        if (blocks.IsDefaultOrEmpty)
        {
            return BodyFlowNode.AlwaysFalse;
        }

        var builder = ImmutableArray.CreateBuilder<BodyFlowNode>(blocks.Length);
        foreach (var block in blocks)
        {
            var flow = BuildBodyFlow(block);
            if (ReferenceEquals(flow, BodyFlowNode.AlwaysTrue))
            {
                return BodyFlowNode.AlwaysTrue;
            }

            if (!ReferenceEquals(flow, BodyFlowNode.AlwaysFalse))
            {
                builder.Add(flow);
            }
        }

        return SimplifyAny(builder);
    }

    private static BodyFlowNode BuildBodyFlow(IOperation? operation)
    {
        switch (operation)
        {
            case null:
            case IAnonymousFunctionOperation:
            case ILocalFunctionOperation:
                return BodyFlowNode.AlwaysFalse;

            case IConstructorBodyOperation ctorBody:
                return CombineAny(
                    BuildBodyFlow(ctorBody.Initializer),
                    BuildBodyFlow(ctorBody.BlockBody),
                    BuildBodyFlow(ctorBody.ExpressionBody));

            case IMethodBodyOperation methodBody:
                return CombineAny(
                    BuildBodyFlow(methodBody.BlockBody),
                    BuildBodyFlow(methodBody.ExpressionBody));

            case IBlockOperation block:
                var blockBuilder = ImmutableArray.CreateBuilder<BodyFlowNode>(block.Operations.Length);
                foreach (var stmt in block.Operations)
                {
                    var flow = BuildBodyFlow(stmt);
                    if (ReferenceEquals(flow, BodyFlowNode.AlwaysTrue))
                    {
                        return BodyFlowNode.AlwaysTrue;
                    }

                    if (!ReferenceEquals(flow, BodyFlowNode.AlwaysFalse))
                    {
                        blockBuilder.Add(flow);
                    }
                }

                return SimplifyAny(blockBuilder);

            case IExpressionStatementOperation exprStmt:
                return BuildBodyFlow(exprStmt.Operation);

            case IInvocationOperation invocation:
                if (IsDerivedConstructorBodyOnThis(invocation))
                {
                    return BodyFlowNode.AlwaysTrue;
                }

                var target = invocation.TargetMethod;
                if (target.MethodKind is MethodKind.Constructor or MethodKind.LocalFunction)
                {
                    return new BodyFlowNode.CallNode(NormalizeMethodSymbol(target));
                }

                if (target.MethodKind == MethodKind.Ordinary &&
                    !target.IsStatic &&
                    IsThisInstanceReference(invocation.Instance) &&
                    (!target.OriginalDefinition.DeclaringSyntaxReferences.IsEmpty || target.PartialImplementationPart is not null))
                {
                    return new BodyFlowNode.CallNode(NormalizeMethodSymbol(target));
                }

                return BodyFlowNode.AlwaysFalse;

            case IConditionalOperation conditional:
                if (conditional.WhenTrue is null || conditional.WhenFalse is null)
                {
                    return BodyFlowNode.AlwaysFalse;
                }

                var trueFlow = BuildBodyFlow(conditional.WhenTrue);
                var falseFlow = BuildBodyFlow(conditional.WhenFalse);
                var trueThrows = AlwaysThrows(conditional.WhenTrue);
                var falseThrows = AlwaysThrows(conditional.WhenFalse);

                if (trueThrows && falseThrows)
                {
                    return BodyFlowNode.AlwaysFalse;
                }

                if (trueThrows)
                {
                    return falseFlow;
                }

                if (falseThrows)
                {
                    return trueFlow;
                }

                return CombineAll(trueFlow, falseFlow);

            case ISwitchOperation switchOp:
                var hasDefault = false;
                var requiredArms = ImmutableArray.CreateBuilder<BodyFlowNode>(switchOp.Cases.Length);
                foreach (var switchCase in switchOp.Cases)
                {
                    foreach (var clause in switchCase.Clauses)
                    {
                        if (clause is IDefaultCaseClauseOperation)
                        {
                            hasDefault = true;
                        }
                    }

                    var caseThrows = false;
                    var caseBuilder = ImmutableArray.CreateBuilder<BodyFlowNode>(switchCase.Body.Length);
                    foreach (var stmt in switchCase.Body)
                    {
                        var stmtFlow = BuildBodyFlow(stmt);
                        if (ReferenceEquals(stmtFlow, BodyFlowNode.AlwaysTrue))
                        {
                            caseBuilder.Clear();
                            caseBuilder.Add(BodyFlowNode.AlwaysTrue);
                            break;
                        }

                        if (!ReferenceEquals(stmtFlow, BodyFlowNode.AlwaysFalse))
                        {
                            caseBuilder.Add(stmtFlow);
                        }

                        if (AlwaysThrows(stmt))
                        {
                            caseThrows = true;
                        }
                    }

                    var caseFlow = SimplifyAny(caseBuilder);
                    if (caseThrows && ReferenceEquals(caseFlow, BodyFlowNode.AlwaysFalse))
                    {
                        continue;
                    }

                    if (ReferenceEquals(caseFlow, BodyFlowNode.AlwaysFalse))
                    {
                        return BodyFlowNode.AlwaysFalse;
                    }

                    requiredArms.Add(caseFlow);
                }

                return hasDefault && requiredArms.Count > 0
                    ? SimplifyAll(requiredArms)
                    : BodyFlowNode.AlwaysFalse;

            case ITryOperation tryOp:
                return CombineAny(BuildBodyFlow(tryOp.Body), BuildBodyFlow(tryOp.Finally));

            case IUsingOperation usingOp:
                return BuildBodyFlow(usingOp.Body);

            case ILockOperation lockOp:
                return BuildBodyFlow(lockOp.Body);

            case ILabeledOperation labeledOp:
                return BuildBodyFlow(labeledOp.Operation);

            case IWhileLoopOperation { ConditionIsTop: false } doWhileLoop:
                return BuildBodyFlow(doWhileLoop.Body);

            case IReturnOperation returnOp:
                return BuildBodyFlow(returnOp.ReturnedValue);

            default:
                return BodyFlowNode.AlwaysFalse;
        }
    }

    private static BodyFlowNode CombineAny(params BodyFlowNode[] nodes)
    {
        var builder = ImmutableArray.CreateBuilder<BodyFlowNode>(nodes.Length);
        foreach (var node in nodes)
        {
            if (ReferenceEquals(node, BodyFlowNode.AlwaysTrue))
            {
                return BodyFlowNode.AlwaysTrue;
            }

            if (!ReferenceEquals(node, BodyFlowNode.AlwaysFalse))
            {
                builder.Add(node);
            }
        }

        return SimplifyAny(builder);
    }

    private static BodyFlowNode SimplifyAny(ImmutableArray<BodyFlowNode>.Builder builder)
    {
        return builder.Count switch
        {
            0 => BodyFlowNode.AlwaysFalse,
            1 => builder[0],
            _ => new BodyFlowNode.AnyNode(builder.ToImmutable()),
        };
    }

    private static BodyFlowNode CombineAll(BodyFlowNode first, BodyFlowNode second)
    {
        if (ReferenceEquals(first, BodyFlowNode.AlwaysFalse) || ReferenceEquals(second, BodyFlowNode.AlwaysFalse))
        {
            return BodyFlowNode.AlwaysFalse;
        }

        if (ReferenceEquals(first, BodyFlowNode.AlwaysTrue))
        {
            return second;
        }

        if (ReferenceEquals(second, BodyFlowNode.AlwaysTrue))
        {
            return first;
        }

        return new BodyFlowNode.AllNode(ImmutableArray.Create(first, second));
    }

    private static BodyFlowNode SimplifyAll(ImmutableArray<BodyFlowNode>.Builder builder)
    {
        var filtered = ImmutableArray.CreateBuilder<BodyFlowNode>(builder.Count);
        foreach (var node in builder)
        {
            if (ReferenceEquals(node, BodyFlowNode.AlwaysFalse))
            {
                return BodyFlowNode.AlwaysFalse;
            }

            if (!ReferenceEquals(node, BodyFlowNode.AlwaysTrue))
            {
                filtered.Add(node);
            }
        }

        return filtered.Count switch
        {
            0 => BodyFlowNode.AlwaysTrue,
            1 => filtered[0],
            _ => new BodyFlowNode.AllNode(filtered.ToImmutable()),
        };
    }

    private enum LocalBodyFlowOutcome
    {
        False = 0,
        True = 1,
        NeedsCrossTypeResolution = 2,
    }

    private static void AnalyzeLocalSptil020Candidates(
        Action<Diagnostic> reportDiagnostic,
        Compilation compilation,
        INamedTypeSymbol namedType,
        ConcurrentDictionary<IMethodSymbol, BodyFlowNode> derivedBodyFlows,
        ConcurrentBag<IMethodSymbol> localSptil020Candidates,
        ConcurrentBag<(INamedTypeSymbol ContainingType, IMethodSymbol Constructor, bool RequireSiblingBodyCall)> deferredSptil020Candidates,
        Lazy<CSharpCompilation> lazyPrivateProbe,
        bool deferOverlapping)
    {
        if (localSptil020Candidates.IsEmpty ||
            (deferOverlapping && !HasMultipleNonIntPtrConstructors(namedType)))
        {
            return;
        }

        var anyOtherCtorSatisfiedLocally = false;
        var anyOtherCtorDeferred = false;
        if (deferOverlapping)
        {
            foreach (var ctor in namedType.InstanceConstructors)
            {
                if (ctor.IsImplicitlyDeclared || IsSingleIntPtrParameterConstructor(ctor))
                {
                    continue;
                }

                var siblingStack = new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default);
                var siblingOutcome = EvaluateBodyFlowCallLocally(
                    NormalizeMethodSymbol(ctor),
                    namedType.OriginalDefinition,
                    derivedBodyFlows,
                    compilation,
                    lazyPrivateProbe,
                    siblingStack);

                if (siblingOutcome == LocalBodyFlowOutcome.True)
                {
                    anyOtherCtorSatisfiedLocally = true;
                    break;
                }

                if (siblingOutcome == LocalBodyFlowOutcome.NeedsCrossTypeResolution)
                {
                    anyOtherCtorDeferred = true;
                }
            }

            if (!anyOtherCtorSatisfiedLocally && !anyOtherCtorDeferred)
            {
                return;
            }
        }

        foreach (var ctor in localSptil020Candidates)
        {
            var canonicalCtor = NormalizeMethodSymbol(ctor);
            var activeStack = new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default);
            var outcome = EvaluateBodyFlowCallLocally(
                canonicalCtor,
                namedType.OriginalDefinition,
                derivedBodyFlows,
                compilation,
                lazyPrivateProbe,
                activeStack);

            if (outcome == LocalBodyFlowOutcome.False)
            {
                if (deferOverlapping && !anyOtherCtorSatisfiedLocally)
                {
                    deferredSptil020Candidates.Add((namedType, canonicalCtor, RequireSiblingBodyCall: true));
                }
                else
                {
                    reportDiagnostic(
                        Diagnostic.Create(
                            DiagnosticDescriptors.Sptil020MissingDerivedConstructorBody,
                            GetConstructorPrimaryLocation(canonicalCtor),
                            FormatConstructorSignature(namedType, canonicalCtor),
                            namedType.Name));
                }
            }
            else if (outcome == LocalBodyFlowOutcome.NeedsCrossTypeResolution)
            {
                deferredSptil020Candidates.Add((namedType, canonicalCtor, RequireSiblingBodyCall: deferOverlapping));
            }
        }
    }

    private static bool HasOtherConstructorCallingDerivedConstructorBody(
        INamedTypeSymbol containingType,
        IMethodSymbol excludedCtor,
        ConcurrentDictionary<IMethodSymbol, BodyFlowNode> derivedBodyFlows,
        Compilation compilation,
        Lazy<CSharpCompilation> lazyPrivateProbe)
    {
        foreach (var ctor in containingType.InstanceConstructors)
        {
            if (ctor.IsImplicitlyDeclared || IsSingleIntPtrParameterConstructor(ctor))
            {
                continue;
            }

            var canonical = NormalizeMethodSymbol(ctor);
            if (SymbolEqualityComparer.Default.Equals(canonical, excludedCtor))
            {
                continue;
            }

            var stack = new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default);
            if (EvaluateBodyFlowCall(canonical, derivedBodyFlows, compilation, lazyPrivateProbe, stack))
            {
                return true;
            }
        }

        return false;
    }

    private static LocalBodyFlowOutcome EvaluateBodyFlowCallLocally(
        IMethodSymbol method,
        INamedTypeSymbol currentType,
        ConcurrentDictionary<IMethodSymbol, BodyFlowNode> derivedBodyFlows,
        Compilation compilation,
        Lazy<CSharpCompilation> lazyPrivateProbe,
        HashSet<IMethodSymbol> activeStack)
    {
        var original = NormalizeMethodSymbol(method);
        if (!activeStack.Add(original))
        {
            return LocalBodyFlowOutcome.False;
        }

        try
        {
            if (SymbolEqualityComparer.Default.Equals(original.ContainingType?.OriginalDefinition, currentType))
            {
                if (derivedBodyFlows.TryGetValue(original, out var flow))
                {
                    return EvaluateBodyFlowNodeLocally(flow, currentType, derivedBodyFlows, compilation, lazyPrivateProbe, activeStack);
                }

                // In single-file IDE semantic analysis (GetAnalyzerSemanticDiagnosticsAsync), a sibling partial file's
                // method body may not have executed its OperationBlockAction yet; defer to CompilationEnd instead of FP.
                return !original.DeclaringSyntaxReferences.IsEmpty
                    ? LocalBodyFlowOutcome.NeedsCrossTypeResolution
                    : LocalBodyFlowOutcome.False;
            }

            if (!SymbolEqualityComparer.Default.Equals(original.ContainingAssembly, compilation.Assembly))
            {
                return IsExternalManagedMultiArgConstructor(original, compilation, lazyPrivateProbe)
                    ? LocalBodyFlowOutcome.True
                    : LocalBodyFlowOutcome.False;
            }

            return LocalBodyFlowOutcome.NeedsCrossTypeResolution;
        }
        finally
        {
            activeStack.Remove(original);
        }
    }

    private static LocalBodyFlowOutcome EvaluateBodyFlowNodeLocally(
        BodyFlowNode node,
        INamedTypeSymbol currentType,
        ConcurrentDictionary<IMethodSymbol, BodyFlowNode> derivedBodyFlows,
        Compilation compilation,
        Lazy<CSharpCompilation> lazyPrivateProbe,
        HashSet<IMethodSymbol> activeStack)
    {
        switch (node)
        {
            case BodyFlowNode.ConstantNode constant:
                return constant.Value ? LocalBodyFlowOutcome.True : LocalBodyFlowOutcome.False;

            case BodyFlowNode.CallNode call:
                return EvaluateBodyFlowCallLocally(
                    call.Target,
                    currentType,
                    derivedBodyFlows,
                    compilation,
                    lazyPrivateProbe,
                    activeStack);

            case BodyFlowNode.AnyNode any:
            {
                var sawDeferred = false;
                foreach (var item in any.Items)
                {
                    var itemOutcome = EvaluateBodyFlowNodeLocally(
                        item,
                        currentType,
                        derivedBodyFlows,
                        compilation,
                        lazyPrivateProbe,
                        activeStack);
                    if (itemOutcome == LocalBodyFlowOutcome.True)
                    {
                        return LocalBodyFlowOutcome.True;
                    }

                    if (itemOutcome == LocalBodyFlowOutcome.NeedsCrossTypeResolution)
                    {
                        sawDeferred = true;
                    }
                }

                return sawDeferred ? LocalBodyFlowOutcome.NeedsCrossTypeResolution : LocalBodyFlowOutcome.False;
            }

            case BodyFlowNode.AllNode all:
            {
                var sawDeferred = false;
                foreach (var item in all.Items)
                {
                    var itemOutcome = EvaluateBodyFlowNodeLocally(
                        item,
                        currentType,
                        derivedBodyFlows,
                        compilation,
                        lazyPrivateProbe,
                        activeStack);
                    if (itemOutcome == LocalBodyFlowOutcome.False)
                    {
                        return LocalBodyFlowOutcome.False;
                    }

                    if (itemOutcome == LocalBodyFlowOutcome.NeedsCrossTypeResolution)
                    {
                        sawDeferred = true;
                    }
                }

                return sawDeferred ? LocalBodyFlowOutcome.NeedsCrossTypeResolution : LocalBodyFlowOutcome.True;
            }

            default:
                return LocalBodyFlowOutcome.False;
        }
    }

    private static bool IsExternalManagedMultiArgConstructor(
        IMethodSymbol original,
        Compilation compilation,
        Lazy<CSharpCompilation> lazyPrivateProbe)
    {
        return !SymbolEqualityComparer.Default.Equals(original.ContainingAssembly, compilation.Assembly) &&
               original.MethodKind == MethodKind.Constructor &&
               original.ContainingType is { TypeKind: not TypeKind.Error } owner &&
               original.Parameters.Length > 1 &&
               !IsSingleIntPtrParameterConstructor(original) &&
               !Il2CppSymbols.IsIl2CppGeneratedWrapper(owner, compilation, lazyPrivateProbe.Value);
    }

    private static bool EvaluateBodyFlowCall(
        IMethodSymbol method,
        ConcurrentDictionary<IMethodSymbol, BodyFlowNode> derivedBodyFlows,
        Compilation compilation,
        Lazy<CSharpCompilation> lazyPrivateProbe,
        HashSet<IMethodSymbol> activeStack)
    {
        var original = NormalizeMethodSymbol(method);
        if (!activeStack.Add(original))
        {
            return false;
        }

        try
        {
            if (derivedBodyFlows.TryGetValue(original, out var flow))
            {
                return EvaluateBodyFlowNode(flow, derivedBodyFlows, compilation, lazyPrivateProbe, activeStack);
            }

            return IsExternalManagedMultiArgConstructor(original, compilation, lazyPrivateProbe);
        }
        finally
        {
            activeStack.Remove(original);
        }
    }

    private static bool EvaluateBodyFlowNode(
        BodyFlowNode node,
        ConcurrentDictionary<IMethodSymbol, BodyFlowNode> derivedBodyFlows,
        Compilation compilation,
        Lazy<CSharpCompilation> lazyPrivateProbe,
        HashSet<IMethodSymbol> activeStack)
    {
        switch (node)
        {
            case BodyFlowNode.ConstantNode constant:
                return constant.Value;

            case BodyFlowNode.CallNode call:
                return EvaluateBodyFlowCall(call.Target, derivedBodyFlows, compilation, lazyPrivateProbe, activeStack);

            case BodyFlowNode.AnyNode any:
                foreach (var item in any.Items)
                {
                    if (EvaluateBodyFlowNode(item, derivedBodyFlows, compilation, lazyPrivateProbe, activeStack))
                    {
                        return true;
                    }
                }

                return false;

            case BodyFlowNode.AllNode all:
                foreach (var item in all.Items)
                {
                    if (!EvaluateBodyFlowNode(item, derivedBodyFlows, compilation, lazyPrivateProbe, activeStack))
                    {
                        return false;
                    }
                }

                return true;

            default:
                return false;
        }
    }

    private static bool IsDerivedConstructorBodyOnThis(IInvocationOperation invocation)
    {
        var target = invocation.TargetMethod;
        if (!string.Equals(target.Name, "DerivedConstructorBody", StringComparison.Ordinal) ||
            !Il2CppSymbols.IsExactType(target.ContainingType, "Il2CppInterop.Runtime.Injection", "ClassInjector") ||
            invocation.Arguments.Length != 1)
        {
            return false;
        }

        return IsThisInstanceReference(invocation.Arguments[0].Value);
    }

    private static bool IsThisInstanceReference(IOperation? operation)
    {
        var current = operation;
        while (current is not null)
        {
            if (current is IParenthesizedOperation paren)
            {
                current = paren.Operand;
                continue;
            }

            if (current is IConversionOperation conversion &&
                (conversion.Conversion.IsIdentity || conversion.Conversion.IsReference))
            {
                current = conversion.Operand;
                continue;
            }

            break;
        }

        return current is IInstanceReferenceOperation { ReferenceKind: InstanceReferenceKind.ContainingTypeInstance };
    }

    private static bool AlwaysThrows(IOperation? operation)
    {
        switch (operation)
        {
            case null:
                return false;
            case IThrowOperation:
                return true;
            case IExpressionStatementOperation exprStmt:
                return exprStmt.Operation is IThrowOperation;
            case IBlockOperation block:
                foreach (var stmt in block.Operations)
                {
                    if (AlwaysThrows(stmt))
                    {
                        return true;
                    }
                }

                return false;
            case IConditionalOperation cond:
                return cond.WhenFalse is not null &&
                       AlwaysThrows(cond.WhenTrue) &&
                       AlwaysThrows(cond.WhenFalse);
            default:
                return false;
        }
    }

    private static bool CallsInvokeBaseConstructorInChain(
        IMethodSymbol currentMethod,
        ConcurrentDictionary<IMethodSymbol, ImmutableArray<IOperation>> methodOperations,
        Compilation compilation,
        HashSet<IMethodSymbol> visited)
    {
        var original = NormalizeMethodSymbol(currentMethod);
        if (!visited.Add(original))
        {
            return false;
        }

        if (methodOperations.TryGetValue(original, out var blocks))
        {
            foreach (var block in blocks)
            {
                if (ScanOperationForInvokeBaseConstructor(block, methodOperations, compilation, visited))
                {
                    return true;
                }
            }

            return false;
        }

        return ManagedAncestorConstructorSyntaxInvokesBase(original, compilation, visited);
    }

    private static bool ScanOperationForInvokeBaseConstructor(
        IOperation root,
        ConcurrentDictionary<IMethodSymbol, ImmutableArray<IOperation>> methodOperations,
        Compilation compilation,
        HashSet<IMethodSymbol> visited)
    {
        if (root is IAnonymousFunctionOperation)
        {
            return false;
        }

        if (root is IInvocationOperation invocation)
        {
            var target = invocation.TargetMethod;
            if (string.Equals(target.Name, "InvokeBaseConstructor", StringComparison.Ordinal) &&
                Il2CppSymbols.IsExactType(target.ContainingType, "Il2CppInterop.Runtime.Injection", "ClassInjector"))
            {
                return true;
            }

            if (target.MethodKind == MethodKind.Constructor &&
                Il2CppSymbols.IsManagedIl2CppSubclass(target.ContainingType, compilation) &&
                CallsInvokeBaseConstructorInChain(NormalizeMethodSymbol(target), methodOperations, compilation, visited))
            {
                return true;
            }

            if (target.MethodKind == MethodKind.Ordinary &&
                !target.IsStatic &&
                Il2CppSymbols.IsManagedIl2CppSubclass(target.ContainingType, compilation) &&
                CallsInvokeBaseConstructorInChain(NormalizeMethodSymbol(target), methodOperations, compilation, visited))
            {
                return true;
            }
        }

        foreach (var child in root.ChildOperations)
        {
            if (ScanOperationForInvokeBaseConstructor(child, methodOperations, compilation, visited))
            {
                return true;
            }
        }

        return false;
    }

    private static bool ManagedAncestorConstructorSyntaxInvokesBase(
        IMethodSymbol ancestorCtor,
        Compilation compilation,
        HashSet<IMethodSymbol> visited)
    {
        foreach (var syntaxRef in GetConstructorSyntaxReferences(ancestorCtor))
        {
            var syntax = syntaxRef.GetSyntax();
            if (syntax is ConstructorDeclarationSyntax ctorSyntax)
            {
                if (SyntaxNodeContainsInvokeBaseConstructor(ctorSyntax.Body) ||
                    SyntaxNodeContainsInvokeBaseConstructor(ctorSyntax.ExpressionBody))
                {
                    return true;
                }

                if (ctorSyntax.Initializer is { } initializer)
                {
                    var argCount = initializer.ArgumentList.Arguments.Count;
                    var targetType = initializer.ThisOrBaseKeyword.ValueText == "this"
                        ? ancestorCtor.ContainingType
                        : ancestorCtor.ContainingType.BaseType;

                    if (TryRecurseManagedConstructorTargets(targetType, argCount, compilation, visited))
                    {
                        return true;
                    }
                }
            }
            else if (syntax is ClassDeclarationSyntax { BaseList: { } baseList })
            {
                foreach (var baseEntry in baseList.Types)
                {
                    if (baseEntry is PrimaryConstructorBaseTypeSyntax primaryBase &&
                        TryRecurseManagedConstructorTargets(
                            ancestorCtor.ContainingType.BaseType,
                            primaryBase.ArgumentList.Arguments.Count,
                            compilation,
                            visited))
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }

    private static bool SyntaxNodeContainsInvokeBaseConstructor(SyntaxNode? node)
    {
        if (node is null)
        {
            return false;
        }

        foreach (var invocation in node.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>())
        {
            if (IsInvokeBaseConstructorSyntax(invocation))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryRecurseManagedConstructorTargets(
        INamedTypeSymbol? targetType,
        int argCount,
        Compilation compilation,
        HashSet<IMethodSymbol> visited)
    {
        if (!Il2CppSymbols.IsManagedIl2CppSubclass(targetType, compilation))
        {
            return false;
        }

        foreach (var candidate in targetType!.InstanceConstructors)
        {
            if (!candidate.IsImplicitlyDeclared &&
                AcceptsArgumentCount(candidate, argCount) &&
                visited.Add(candidate.OriginalDefinition) &&
                ManagedAncestorConstructorSyntaxInvokesBase(candidate.OriginalDefinition, compilation, visited))
            {
                return true;
            }
        }

        return false;
    }

    private static bool AcceptsArgumentCount(IMethodSymbol method, int argCount)
    {
        var required = 0;
        var hasParams = false;
        foreach (var param in method.Parameters)
        {
            if (param.IsParams)
            {
                hasParams = true;
            }
            else if (!param.IsOptional)
            {
                required++;
            }
        }

        return argCount >= required && (hasParams || argCount <= method.Parameters.Length);
    }

    private static bool IsInvokeBaseConstructorSyntax(InvocationExpressionSyntax invocation)
    {
        var invokedName = invocation.Expression switch
        {
            MemberAccessExpressionSyntax memberAccess => memberAccess.Name.Identifier.ValueText,
            SimpleNameSyntax simpleName => simpleName.Identifier.ValueText,
            _ => null,
        };

        return string.Equals(invokedName, "InvokeBaseConstructor", StringComparison.Ordinal);
    }

    private static IInvocationOperation? FindConstructorInitializerInvocation(
        IMethodSymbol originalCtor,
        ConcurrentDictionary<IMethodSymbol, ImmutableArray<IOperation>> methodOperations)
    {
        if (!methodOperations.TryGetValue(originalCtor, out var blocks))
        {
            return null;
        }

        return FindConstructorInitializerInvocation(blocks);
    }

    private static IInvocationOperation? FindConstructorInitializerInvocation(ImmutableArray<IOperation> blocks)
    {
        foreach (var block in blocks)
        {
            foreach (var op in block.DescendantsAndSelf())
            {
                if (op is IInvocationOperation { TargetMethod.MethodKind: MethodKind.Constructor } ctorInvocation)
                {
                    return ctorInvocation;
                }
            }
        }

        return null;
    }

    private static IOperation? FindConstructorBodyInitializerOperation(
        IMethodSymbol originalCtor,
        ConcurrentDictionary<IMethodSymbol, ImmutableArray<IOperation>> methodOperations)
    {
        if (!methodOperations.TryGetValue(originalCtor, out var blocks))
        {
            return null;
        }

        return FindConstructorBodyInitializerOperation(blocks);
    }

    private static IOperation? FindConstructorBodyInitializerOperation(ImmutableArray<IOperation> blocks)
    {
        foreach (var block in blocks)
        {
            if (block is IConstructorBodyOperation { Initializer: { } initializer })
            {
                return initializer;
            }

            if (block.Syntax is ConstructorInitializerSyntax or PrimaryConstructorBaseTypeSyntax)
            {
                return block;
            }
        }

        return null;
    }

    private static bool ForwardsParameterToGameClassBaseBySyntax(
        IMethodSymbol originalCtor,
        IParameterSymbol ptrParam)
    {
        foreach (var syntaxRef in GetConstructorSyntaxReferences(originalCtor))
        {
            var syntax = syntaxRef.GetSyntax();
            if (syntax is ConstructorDeclarationSyntax { Initializer: { } init } ctorSyntax &&
                init.IsKind(SyntaxKind.BaseConstructorInitializer) &&
                init.ArgumentList.Arguments.Count == 1)
            {
                var paramName = ptrParam.Ordinal >= 0 && ptrParam.Ordinal < ctorSyntax.ParameterList.Parameters.Count
                    ? ctorSyntax.ParameterList.Parameters[ptrParam.Ordinal].Identifier.ValueText
                    : ptrParam.Name;
                var expr = UnwrapParenthesesAndIntPtrCastSyntax(init.ArgumentList.Arguments[0].Expression);
                if (expr is IdentifierNameSyntax id &&
                    string.Equals(id.Identifier.ValueText, paramName, StringComparison.Ordinal))
                {
                    return true;
                }
            }
            else if (syntax is ClassDeclarationSyntax { ParameterList: { } paramList, BaseList: { } baseList })
            {
                var paramName = ptrParam.Ordinal >= 0 && ptrParam.Ordinal < paramList.Parameters.Count
                    ? paramList.Parameters[ptrParam.Ordinal].Identifier.ValueText
                    : ptrParam.Name;
                foreach (var baseEntry in baseList.Types)
                {
                    if (baseEntry is PrimaryConstructorBaseTypeSyntax primaryBase &&
                        primaryBase.ArgumentList.Arguments.Count == 1)
                    {
                        var expr = UnwrapParenthesesAndIntPtrCastSyntax(primaryBase.ArgumentList.Arguments[0].Expression);
                        if (expr is IdentifierNameSyntax id &&
                            string.Equals(id.Identifier.ValueText, paramName, StringComparison.Ordinal))
                        {
                            return true;
                        }
                    }
                }
            }
        }

        return false;
    }

    private static IOperation UnwrapIdentityOrIntPtrConversion(IOperation operation)
    {
        var current = operation;
        while (current is IConversionOperation conversion &&
               (conversion.Conversion.IsIdentity ||
                conversion.Type?.SpecialType == SpecialType.System_IntPtr))
        {
            current = conversion.Operand;
        }

        return current;
    }

    private static string FormatConstructorSignature(INamedTypeSymbol namedType, IMethodSymbol ctor)
    {
        if (ctor.Parameters.Length == 0)
        {
            return $"{namedType.Name}()";
        }

        var paramList = string.Join(
            ", ",
            ctor.Parameters.Select(static p => p.Type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)));
        return $"{namedType.Name}({paramList})";
    }
}
