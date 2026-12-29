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

            compilationContext.RegisterOperationAction(
                ClassInjectionBaseConstructorAnalyzer.AnalyzeImplicitConstructorObjectCreation,
                OperationKind.ObjectCreation);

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
            // Upstream SPT0401 already flags generic [GameClass] types; avoid duplicate squiggle in auto/defer.
            if (!(Il2CppSymbols.HasGameClassAttribute(namedType) && compilationState.DeferOverlapping))
            {
                var display = namedType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
                var message = namedType.IsAbstract
                    ? $"Abstract generic managed Il2CppObjectBase base '{display}' cannot be registered in IL2CPP because ClassInjector recursively registers managed base types and rejects generic types (Type.IsGenericType); extract shared generic logic into a separate non-IL2CPP helper class (composition) or remove generic type parameters"
                    : $"Generic managed Il2CppObjectBase subclass '{display}' cannot be registered in IL2CPP because ClassInjector rejects generic types (Type.IsGenericType); extract shared generic logic into a separate non-IL2CPP helper class (composition) or remove generic type parameters";
                context.ReportDiagnostic(
                    Diagnostic.Create(
                        DiagnosticDescriptors.Sptil030GenericManagedIl2CppSubclass,
                        Il2CppSymbols.GetPrimaryLocation(namedType),
                        message));
            }

            return;
        }

        if (!namedType.IsAbstract &&
            TryFindGenericManagedIl2CppBase(namedType, context.Compilation, compilationState.LazyPrivateProbe, out var genericBase))
        {
            var display = namedType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
            var baseDisplay = genericBase.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
            var message =
                $"Concrete managed Il2CppObjectBase subclass '{display}' inherits closed managed generic base '{baseDisplay}', which throws ArgumentException during ClassInjector registration because ClassInjector recursively registers managed base types and rejects generic types (Type.IsGenericType); extract shared generic logic into a separate non-IL2CPP helper class (composition) instead of inheriting a generic managed base";
            context.ReportDiagnostic(
                Diagnostic.Create(
                    DiagnosticDescriptors.Sptil030GenericManagedIl2CppSubclass,
                    Il2CppSymbols.GetPrimaryLocation(namedType),
                    message));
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
            // Record constructor/helper body flows on abstract generic bases so subclasses do not get spurious SPTIL020
            // diagnostics alongside SPTIL030 while refactoring to composition.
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
                            compilationState);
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
                    compilationState);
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
            // In auto/defer, upstream SPT0301 checks signature existence only and SPT0305 skips UnityEngine.Object,
            // leaving an unchained public T(IntPtr) ctor on UnityEngine.Object silent unless SPTIL010 stays active.
            var hasValidPublicIntPtrCtor = ClassInjectionBaseConstructorAnalyzer.HasValidPublicIntPtrConstructor(namedType, state.MethodOperations);
            if (!hasValidPublicIntPtrCtor &&
                (!compilationState.DeferOverlapping ||
                 (Il2CppSymbols.InheritsFrom(namedType, "UnityEngine", "Object") &&
                  ClassInjectionBaseConstructorAnalyzer.HasExplicitPublicIntPtrConstructor(namedType))))
            {
                var isParameterlessUnityComponent =
                    IsParameterlessDirectUnityComponent(namedType, compilation);
                var effectiveSeverity = isParameterlessUnityComponent
                    ? DiagnosticSeverity.Warning
                    : DiagnosticSeverity.Error;

                reportDiagnostic(
                    Diagnostic.Create(
                        DiagnosticDescriptors.Sptil010MissingIntPtrConstructor,
                        Il2CppSymbols.GetPrimaryLocation(namedType),
                        effectiveSeverity,
                        additionalLocations: null,
                        properties: null,
                        messageArgs: [namedType.Name]));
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
            state,
            compilationState);
    }

    private static bool TryFindGenericManagedIl2CppBase(
        INamedTypeSymbol namedType,
        Compilation compilation,
        Lazy<CSharpCompilation> lazyPrivateProbe,
        out INamedTypeSymbol genericBase)
    {
        for (var current = namedType.BaseType; current is not null; current = current.BaseType)
        {
            if (current.TypeKind == TypeKind.Error)
            {
                break;
            }

            var original = current.OriginalDefinition;
            if (Il2CppSymbols.IsExactType(original, "Il2CppInterop.Runtime.InteropTypes", "Il2CppObjectBase") ||
                Il2CppSymbols.IsIl2CppGeneratedWrapper(current, compilation, lazyPrivateProbe.Value))
            {
                break;
            }

            if (!SymbolEqualityComparer.Default.Equals(original.ContainingAssembly, compilation.Assembly) &&
                IsKnownNativeOrSyntheticIl2CppBaseNamespace(original.ContainingNamespace))
            {
                break;
            }

            if (current.IsGenericType)
            {
                genericBase = current;
                return true;
            }
        }

        genericBase = null!;
        return false;
    }

    private static bool IsKnownNativeOrSyntheticIl2CppBaseNamespace(INamespaceSymbol? ns)
    {
        if (ns is null || ns.IsGlobalNamespace)
        {
            return false;
        }

        var full = ns.ToDisplayString();
        return full.Equals("Il2CppSystem", StringComparison.Ordinal) ||
               full.StartsWith("Il2CppSystem.", StringComparison.Ordinal) ||
               full.Equals("Il2CppInterop", StringComparison.Ordinal) ||
               full.StartsWith("Il2CppInterop.", StringComparison.Ordinal) ||
               full.Equals("UnityEngine", StringComparison.Ordinal) ||
               full.StartsWith("UnityEngine.", StringComparison.Ordinal) ||
               full.Equals("TMPro", StringComparison.Ordinal) ||
               full.StartsWith("TMPro.", StringComparison.Ordinal) ||
               full.Equals("EFT", StringComparison.Ordinal) ||
               full.StartsWith("EFT.", StringComparison.Ordinal) ||
               full.Equals("Comfort", StringComparison.Ordinal) ||
               full.StartsWith("Comfort.", StringComparison.Ordinal) ||
               full.Equals("Diz", StringComparison.Ordinal) ||
               full.StartsWith("Diz.", StringComparison.Ordinal);
    }

    private static bool IsParameterlessDirectUnityComponent(INamedTypeSymbol namedType, Compilation compilation)
    {
        if (!namedType.InstanceConstructors.All(static c => c.IsImplicitlyDeclared))
        {
            return false;
        }

        // Walk past any intermediate managed subclasses in the same assembly to the first generated IL2CPP base.
        // Only direct UnityEngine.MonoBehaviour / ScriptableObject subclasses (e.g., AyaBehaviour : MonoBehaviour)
        // safely survive via CreateEmptyCtor; EFT game subclasses like EFT.Player : MonoBehaviour stay Error.
        var cur = namedType.BaseType;
        var guard = 0;
        while (cur is not null && guard++ < 16 && Il2CppSymbols.IsManagedIl2CppSubclass(cur, compilation))
        {
            if (!cur.InstanceConstructors.All(static c => c.IsImplicitlyDeclared))
            {
                return false;
            }

            cur = cur.BaseType;
        }

        return cur is not null &&
               (Il2CppSymbols.IsExactType(cur, "UnityEngine", "MonoBehaviour") ||
                Il2CppSymbols.IsExactType(cur, "UnityEngine", "ScriptableObject"));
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
    private int _hasDerivedConstructorBodyCallToken;

    public TypeAnalysisState(INamedTypeSymbol namedType)
    {
        NamedType = namedType;
    }

    public INamedTypeSymbol NamedType { get; }
    public ConcurrentDictionary<IMethodSymbol, ImmutableArray<IOperation>> MethodOperations { get; } =
        new(SymbolEqualityComparer.Default);
    public ConcurrentBag<IMethodSymbol> LocalSptil020Candidates { get; } = new();
    public bool HasDerivedConstructorBodyCallToken => Volatile.Read(ref _hasDerivedConstructorBodyCallToken) != 0;

    public void MarkHasDerivedConstructorBodyCallToken() => Volatile.Write(ref _hasDerivedConstructorBodyCallToken, 1);

    public bool TryClaimForAnalysis() => Interlocked.Exchange(ref _processed, 1) == 0;

    public void ClearAfterAnalysis()
    {
        MethodOperations.Clear();
        while (LocalSptil020Candidates.TryTake(out _))
        {
        }
    }
}
