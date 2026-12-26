using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace SptIl2CppDoctor.Analyzers;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ClassInjectionAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(
            DiagnosticDescriptors.Sptil010MissingIntPtrConstructor,
            DiagnosticDescriptors.Sptil011MissingInvokeBaseConstructor,
            DiagnosticDescriptors.Sptil012UnsupportedIl2CppExportSignature,
            DiagnosticDescriptors.Sptil017NonPointerBaseConstructor,
            DiagnosticDescriptors.Sptil020MissingDerivedConstructorBody,
            DiagnosticDescriptors.Sptil030GenericManagedIl2CppSubclass);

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

            var compilationState = new ClassInjectionCompilationState(compilationContext);

            // SPTIL012 uses RegisterSymbolAction so C# 14 partial constructors (e.g. [GameClass] types under Roslyn 5.x)
            // never lose diagnostics if RegisterSymbolEndAction is skipped by the compiler driver.
            compilationContext.RegisterSymbolAction(
                symbolContext => AnalyzeNamedTypeSymbol(symbolContext, compilationState),
                SymbolKind.NamedType);

            compilationContext.RegisterSymbolStartAction(
                symbolStartContext => AnalyzeNamedTypeStart(symbolStartContext, compilationState),
                SymbolKind.NamedType);

            compilationContext.RegisterCompilationEndAction(endContext =>
            {
                // Fallback for types whose SymbolEnd action was skipped by the compiler driver (e.g. C# 14 partial constructors).
                foreach (var state in compilationState.TypeStates.Values)
                {
                    if (!state.TryClaimForAnalysis())
                    {
                        continue;
                    }

                    AnalyzeManagedSubclass(
                        endContext.ReportDiagnostic,
                        endContext.Compilation,
                        state.NamedType,
                        state,
                        compilationState);

                    state.ClearAfterAnalysis();
                }

                if (compilationState.DeferredSptil020Candidates.IsEmpty)
                {
                    return;
                }

                foreach (var (containingType, ctor, requireSiblingBodyCall) in compilationState.DeferredSptil020Candidates)
                {
                    DerivedConstructorBodyFlowAnalyzer.EvaluateDeferredCandidate(
                        endContext.ReportDiagnostic,
                        endContext.Compilation,
                        containingType,
                        ctor,
                        requireSiblingBodyCall,
                        compilationState);
                }
            });
        });
    }

    private static void AnalyzeNamedTypeSymbol(
        SymbolAnalysisContext context,
        ClassInjectionCompilationState compilationState)
    {
        if (context.Symbol is not INamedTypeSymbol namedType ||
            !Il2CppSymbols.IsManagedIl2CppSubclass(namedType, context.Compilation))
        {
            return;
        }

        if (namedType.IsGenericType)
        {
            if (!namedType.IsAbstract)
            {
                context.ReportDiagnostic(
                    Diagnostic.Create(
                        DiagnosticDescriptors.Sptil030GenericManagedIl2CppSubclass,
                        Il2CppSymbols.GetPrimaryLocation(namedType),
                        namedType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)));
            }

            return;
        }

        ClassInjectionExportSignatureAnalyzer.AnalyzeExportedInstanceMethods(context, namedType);

        if (!Il2CppSymbols.HasGameClassAttribute(namedType) &&
            ClassInjectionConstructorHelpers.HasPartialConstructor(namedType))
        {
            compilationState.TypeStates.GetOrAdd(namedType.OriginalDefinition, _ => new TypeAnalysisState(namedType));
        }
    }

    private static void AnalyzeNamedTypeStart(
        SymbolStartAnalysisContext symbolStartContext,
        ClassInjectionCompilationState compilationState)
    {
        if (symbolStartContext.Symbol is not INamedTypeSymbol namedType ||
            !Il2CppSymbols.IsManagedIl2CppSubclass(namedType, symbolStartContext.Compilation))
        {
            return;
        }

        if (namedType.IsGenericType)
        {
            // Concrete subclasses can inherit from an abstract generic base (recommended by SPTIL030).
            // Record the abstract generic base's constructor/helper body flows without emitting
            // SPTIL010/011/017/020 directly on the abstract generic definition itself.
            if (namedType.IsAbstract && !Il2CppSymbols.HasGameClassAttribute(namedType))
            {
                var abstractState = new TypeAnalysisState(namedType);
                symbolStartContext.RegisterOperationBlockAction(
                    opBlockContext =>
                    {
                        if (opBlockContext.OwningSymbol is not IMethodSymbol method ||
                            method.ContainingType is not { } containingType ||
                            !SymbolEqualityComparer.Default.Equals(containingType.OriginalDefinition, namedType.OriginalDefinition))
                        {
                            return;
                        }

                        var originalMethod = ClassInjectionConstructorHelpers.NormalizeMethodSymbol(method);
                        DerivedConstructorBodyFlowAnalyzer.RecordMethodBodyFlows(
                            namedType,
                            method,
                            originalMethod,
                            opBlockContext.OperationBlocks,
                            abstractState,
                            compilationState,
                            trackBodyFlows: true);
                    });
            }

            return;
        }

        var isGameClass = Il2CppSymbols.HasGameClassAttribute(namedType);
        if (isGameClass)
        {
            return;
        }

        var state = compilationState.TypeStates.GetOrAdd(namedType.OriginalDefinition, _ => new TypeAnalysisState(namedType));
        var trackBodyFlows = !compilationState.DeferOverlapping ||
                             ClassInjectionConstructorHelpers.HasMultipleNonIntPtrConstructors(namedType);

        symbolStartContext.RegisterOperationBlockAction(
            opBlockContext =>
            {
                if (opBlockContext.OwningSymbol is not IMethodSymbol method ||
                    method.ContainingType is not { } containingType ||
                    !SymbolEqualityComparer.Default.Equals(containingType.OriginalDefinition, namedType.OriginalDefinition))
                {
                    return;
                }

                var originalMethod = ClassInjectionConstructorHelpers.NormalizeMethodSymbol(method);
                state.MethodOperations[originalMethod] = opBlockContext.OperationBlocks;
                DerivedConstructorBodyFlowAnalyzer.RecordMethodBodyFlows(
                    namedType,
                    method,
                    originalMethod,
                    opBlockContext.OperationBlocks,
                    state,
                    compilationState,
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
                    state,
                    compilationState);

                state.ClearAfterAnalysis();
            });
    }

    private static void AnalyzeManagedSubclass(
        Action<Diagnostic> reportDiagnostic,
        Compilation compilation,
        INamedTypeSymbol namedType,
        TypeAnalysisState state,
        ClassInjectionCompilationState compilationState)
    {
        if (namedType.IsGenericType || Il2CppSymbols.HasGameClassAttribute(namedType))
        {
            return;
        }

        if (!namedType.IsAbstract)
        {
            if (!compilationState.DeferOverlapping &&
                !ClassInjectionBaseConstructorAnalyzer.HasValidPublicIntPtrConstructor(namedType, state.MethodOperations))
            {
                reportDiagnostic(
                    Diagnostic.Create(
                        DiagnosticDescriptors.Sptil010MissingIntPtrConstructor,
                        Il2CppSymbols.GetPrimaryLocation(namedType),
                        namedType.Name));
            }

            ClassInjectionBaseConstructorAnalyzer.AnalyzeNonPointerBaseConstructors(
                reportDiagnostic,
                compilation,
                namedType,
                state.MethodOperations,
                compilationState.DeferOverlapping);
        }

        InvokeBaseConstructorAnalyzer.AnalyzeDerivedConstructorPointerFlows(
            reportDiagnostic,
            compilation,
            namedType,
            state.MethodOperations,
            compilationState.DeferOverlapping);

        DerivedConstructorBodyFlowAnalyzer.AnalyzeLocalSptil020Candidates(
            reportDiagnostic,
            compilation,
            namedType,
            state.LocalSptil020Candidates,
            compilationState);
    }
}

internal sealed class ClassInjectionCompilationState
{
    public ClassInjectionCompilationState(CompilationStartAnalysisContext compilationContext)
    {
        DeferOverlapping = CoexistencePolicy.ShouldDeferOverlappingRules(compilationContext);
        LazyPrivateProbe = new Lazy<CSharpCompilation>(
            () => Il2CppSymbols.CreatePrivateMetadataProbe(compilationContext.Compilation),
            LazyThreadSafetyMode.ExecutionAndPublication);
    }

    public bool DeferOverlapping { get; }
    public Lazy<CSharpCompilation> LazyPrivateProbe { get; }
    public ConcurrentDictionary<INamedTypeSymbol, TypeAnalysisState> TypeStates { get; } =
        new(SymbolEqualityComparer.Default);
    public ConcurrentDictionary<IMethodSymbol, DerivedConstructorBodyFlowAnalyzer.BodyFlowNode> DerivedBodyFlows { get; } =
        new(SymbolEqualityComparer.Default);
    public ConcurrentBag<(INamedTypeSymbol ContainingType, IMethodSymbol Constructor, bool RequireSiblingBodyCall)> DeferredSptil020Candidates { get; } =
        new();
}

internal sealed class TypeAnalysisState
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
