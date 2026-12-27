using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace SptIl2CppDoctor.Analyzers;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class HarmonyPatchSafetyAnalyzer : DiagnosticAnalyzer
{
    private static readonly ImmutableHashSet<string> UnityEngineMessageNames =
        ImmutableHashSet.Create(
            StringComparer.Ordinal,
            "Awake",
            "Start",
            "Update",
            "LateUpdate",
            "FixedUpdate",
            "Reset");

    private static readonly ImmutableHashSet<string> RemovedSptAttributeNames =
        ImmutableHashSet.Create(
            StringComparer.Ordinal,
            "PatchTranspiler",
            "PatchTranspilerAttribute",
            "PatchILManipulator",
            "PatchILManipulatorAttribute");

    private static readonly ImmutableHashSet<string> ActiveSptHandlerAttributeNames =
        ImmutableHashSet.Create(
            StringComparer.Ordinal,
            "PatchPrefix",
            "PatchPrefixAttribute",
            "PatchPostfix",
            "PatchPostfixAttribute",
            "PatchFinalizer",
            "PatchFinalizerAttribute");

    private static readonly ImmutableHashSet<string> UnsupportedHarmonyIlAttributeNames =
        ImmutableHashSet.Create(
            StringComparer.Ordinal,
            "HarmonyTranspiler",
            "HarmonyTranspilerAttribute",
            "HarmonyILManipulator",
            "HarmonyILManipulatorAttribute");

    private static readonly ImmutableHashSet<string> ActiveHarmonyHandlerAttributeNames =
        ImmutableHashSet.Create(
            StringComparer.Ordinal,
            "HarmonyPrefix",
            "HarmonyPrefixAttribute",
            "HarmonyPostfix",
            "HarmonyPostfixAttribute",
            "HarmonyFinalizer",
            "HarmonyFinalizerAttribute");

    private sealed class PatchHandlerEntry
    {
        public PatchHandlerEntry(
            IMethodSymbol method,
            bool isSignatureChecked,
            bool isPrefix,
            bool isReversePatch,
            bool hasRemovedSptAttribute,
            bool hasUnresolvedPatchReverse,
            bool hasUnsupportedHarmonyIlAttribute,
            string? badAttributeDisplayName,
            Location badAttributeLocation)
        {
            Method = method;
            IsSignatureChecked = isSignatureChecked;
            IsPrefix = isPrefix;
            IsReversePatch = isReversePatch;
            HasRemovedSptAttribute = hasRemovedSptAttribute;
            HasUnresolvedPatchReverse = hasUnresolvedPatchReverse;
            HasUnsupportedHarmonyIlAttribute = hasUnsupportedHarmonyIlAttribute;
            BadAttributeDisplayName = badAttributeDisplayName;
            BadAttributeLocation = badAttributeLocation;
        }

        public IMethodSymbol Method { get; }
        public bool IsSignatureChecked { get; }
        public bool IsPrefix { get; }
        public bool IsReversePatch { get; }
        public bool HasRemovedSptAttribute { get; }
        public bool HasUnresolvedPatchReverse { get; }
        public bool HasUnsupportedHarmonyIlAttribute { get; }
        public string? BadAttributeDisplayName { get; }
        public Location BadAttributeLocation { get; }
    }

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(
            DiagnosticDescriptors.Sptil004RemovedOrUnsupportedPatchKind,
            DiagnosticDescriptors.Sptil005TripleUnderscoreFieldInjection,
            DiagnosticDescriptors.Sptil006PatchSignatureMismatch,
            DiagnosticDescriptors.Sptil007SyntheticOrFieldAccessorTarget,
            DiagnosticDescriptors.Sptil008InlinedTarget,
            DiagnosticDescriptors.Sptil009GenericSharedBody,
            DiagnosticDescriptors.Sptil035InheritedPatchReflectedType,
            DiagnosticDescriptors.Sptil037CoroutinePrefixSkipWithoutResult);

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

            compilationContext.RegisterSymbolStartAction(
                symbolStartCtx => AnalyzeNamedTypeStart(symbolStartCtx, lazyPrivateProbe, deferOverlapping),
                SymbolKind.NamedType);

            compilationContext.RegisterOperationAction(
                opCtx => AnalyzeImperativeHarmonyPatch(opCtx, lazyPrivateProbe, deferOverlapping),
                OperationKind.Invocation);
        });
    }

    private static void AnalyzeNamedTypeStart(
        SymbolStartAnalysisContext symbolStartContext,
        Lazy<CSharpCompilation> lazyPrivateProbe,
        bool deferOverlapping)
    {
        if (symbolStartContext.Symbol is not INamedTypeSymbol namedType ||
            namedType.TypeKind != TypeKind.Class)
        {
            return;
        }

        var isModulePatch = Il2CppSymbols.InheritsModulePatch(namedType);
        var classHarmonyAttrs = CollectHarmonyPatchAttributes(namedType);
        var hasMethodPatchAttrs = HasAnyPatchRelatedMethodAttribute(namedType);

        if (!isModulePatch && classHarmonyAttrs.Count == 0 && !hasMethodPatchAttrs)
        {
            return;
        }

        var methodBlocks = new ConcurrentDictionary<IMethodSymbol, ImmutableArray<IOperation>>(SymbolEqualityComparer.Default);
        var memberInitializers = new ConcurrentDictionary<ISymbol, IOperation>(SymbolEqualityComparer.Default);

        symbolStartContext.RegisterOperationBlockAction(opBlockContext =>
        {
            if (opBlockContext.OwningSymbol is IMethodSymbol methodSym)
            {
                methodBlocks[methodSym.OriginalDefinition] = opBlockContext.OperationBlocks;
            }
            else if (opBlockContext.OwningSymbol is IFieldSymbol or IPropertySymbol)
            {
                foreach (var block in opBlockContext.OperationBlocks)
                {
                    if (block is ISymbolInitializerOperation { Value: { } valOp })
                    {
                        memberInitializers[opBlockContext.OwningSymbol.OriginalDefinition] = valOp;
                        break;
                    }
                }
            }
        });

        symbolStartContext.RegisterSymbolEndAction(symbolEndContext =>
        {
            AnalyzePatchType(
                symbolEndContext,
                namedType,
                isModulePatch,
                classHarmonyAttrs,
                methodBlocks,
                memberInitializers,
                lazyPrivateProbe,
                deferOverlapping);
        });
    }

    private static void AnalyzePatchType(
        SymbolAnalysisContext context,
        INamedTypeSymbol namedType,
        bool isModulePatch,
        List<AttributeData> classHarmonyAttrs,
        ConcurrentDictionary<IMethodSymbol, ImmutableArray<IOperation>> methodBlocks,
        ConcurrentDictionary<ISymbol, IOperation> memberInitializers,
        Lazy<CSharpCompilation> lazyPrivateProbe,
        bool deferOverlapping)
    {
        if (isModulePatch)
        {
            var handlers = CollectHandlersForType(namedType, isHarmonyClass: false, context.CancellationToken);
            if (!deferOverlapping)
            {
                ReportRemovedSptAttributes(context, namedType, handlers);
            }

            // Abstract base ModulePatch helpers without GetTargetMethod() do not execute directly;
            // concrete subclasses may inherit GetTargetMethod() from an abstract base class.
            var getTargetMethod = FindDeclaredGetTargetMethod(namedType);
            ImmutableArray<IOperation> targetBlocks;
            Location? providerLocOverride = null;

            if (getTargetMethod is not null)
            {
                methodBlocks.TryGetValue(getTargetMethod.OriginalDefinition, out targetBlocks);
            }
            else if (!namedType.IsAbstract)
            {
                getTargetMethod = FindInheritedGetTargetMethod(namedType);
                if (getTargetMethod is null ||
                    !PatchTargetResolver.TryGetOperationForMethodSymbol(context.Compilation, getTargetMethod, out targetBlocks))
                {
                    return;
                }

                providerLocOverride = Il2CppSymbols.GetPrimaryLocation(namedType);
            }
            else
            {
                return;
            }

            var target = PatchTargetResolver.ResolveFromMethodBody(
                context.Compilation,
                lazyPrivateProbe,
                getTargetMethod,
                targetBlocks,
                methodBlocks,
                memberInitializers,
                concretePatchType: namedType,
                overrideProviderLocation: providerLocOverride);

            EvaluatePatchUnit(context, namedType, target, handlers, methodBlocks, lazyPrivateProbe, deferOverlapping, isClassReversePatch: false);
            return;
        }

        AnalyzeHarmonyType(context, namedType, classHarmonyAttrs, methodBlocks, memberInitializers, lazyPrivateProbe, deferOverlapping);
    }

    private static void AnalyzeHarmonyType(
        SymbolAnalysisContext context,
        INamedTypeSymbol namedType,
        List<AttributeData> classHarmonyAttrs,
        ConcurrentDictionary<IMethodSymbol, ImmutableArray<IOperation>> methodBlocks,
        ConcurrentDictionary<ISymbol, IOperation> memberInitializers,
        Lazy<CSharpCompilation> lazyPrivateProbe,
        bool deferOverlapping)
    {
        var isClassReversePatch = HasHarmonyReversePatchAttribute(namedType);
        IMethodSymbol? harmonyTargetMethod = null;
        var hasPluralTargetMethods = false;
        var hasMethodLevelHarmonyPatch = false;

        foreach (var member in namedType.GetMembers())
        {
            if (member is not IMethodSymbol method || method.IsImplicitlyDeclared)
            {
                continue;
            }

            foreach (var attr in method.GetAttributes())
            {
                if (Il2CppSymbols.IsExactType(attr.AttributeClass, "HarmonyLib", "HarmonyTargetMethods"))
                {
                    hasPluralTargetMethods = true;
                }
                else if (Il2CppSymbols.IsExactType(attr.AttributeClass, "HarmonyLib", "HarmonyTargetMethod"))
                {
                    harmonyTargetMethod = method;
                }
                else if (Il2CppSymbols.IsExactType(attr.AttributeClass, "HarmonyLib", "HarmonyPatch"))
                {
                    hasMethodLevelHarmonyPatch = true;
                }
            }

            if (classHarmonyAttrs.Count > 0)
            {
                if (string.Equals(method.Name, "TargetMethods", StringComparison.Ordinal))
                {
                    hasPluralTargetMethods = true;
                }
                else if (harmonyTargetMethod is null && string.Equals(method.Name, "TargetMethod", StringComparison.Ordinal))
                {
                    harmonyTargetMethod = method;
                }
            }
        }

        var isHarmonyContainer = classHarmonyAttrs.Count > 0 ||
                                 hasMethodLevelHarmonyPatch ||
                                 harmonyTargetMethod is not null ||
                                 hasPluralTargetMethods;

        var allHandlers = CollectHandlersForType(namedType, isHarmonyClass: isHarmonyContainer, context.CancellationToken);
        if (!deferOverlapping)
        {
            ReportRemovedSptAttributes(context, namedType, allHandlers);
        }

        if (!isHarmonyContainer || hasPluralTargetMethods)
        {
            return;
        }

        HashSet<IMethodSymbol>? methodScopedHandlers = null;

        if (hasMethodLevelHarmonyPatch)
        {
            methodScopedHandlers = new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default);
            var handlerByMethod = new Dictionary<IMethodSymbol, PatchHandlerEntry>(SymbolEqualityComparer.Default);
            foreach (var h in allHandlers)
            {
                handlerByMethod[h.Method] = h;
            }

            foreach (var member in namedType.GetMembers())
            {
                if (member is not IMethodSymbol method || method.IsImplicitlyDeclared)
                {
                    continue;
                }

                var methodHarmonyAttrs = CollectHarmonyPatchAttributes(method);
                if (methodHarmonyAttrs.Count == 0)
                {
                    continue;
                }

                methodScopedHandlers.Add(method);

                // Method-level [HarmonyPatch] attributes take precedence over class-level defaults
                var combined = new List<AttributeData>(methodHarmonyAttrs.Count + classHarmonyAttrs.Count);
                combined.AddRange(methodHarmonyAttrs);
                combined.AddRange(classHarmonyAttrs);

                var methodAttrLocation = methodHarmonyAttrs[0].ApplicationSyntaxReference is not null
                    ? methodHarmonyAttrs[0].ApplicationSyntaxReference!.GetSyntax(context.CancellationToken).GetLocation()
                    : Il2CppSymbols.GetPrimaryLocation(method);

                var target = PatchTargetResolver.ResolveFromHarmonyAttributes(
                    context.Compilation,
                    lazyPrivateProbe,
                    combined,
                    isMethodLevel: true,
                    methodAttrLocation,
                    context.CancellationToken);

                IReadOnlyList<PatchHandlerEntry> unitHandlers = handlerByMethod.TryGetValue(method, out var singleHandler)
                    ? new[] { singleHandler }
                    : Array.Empty<PatchHandlerEntry>();

                EvaluatePatchUnit(
                    context,
                    namedType,
                    target,
                    unitHandlers,
                    methodBlocks,
                    lazyPrivateProbe,
                    deferOverlapping,
                    isClassReversePatch: isClassReversePatch || HasHarmonyReversePatchAttribute(method));
            }
        }

        IReadOnlyList<PatchHandlerEntry> classScopedHandlers = methodScopedHandlers is null
            ? allHandlers
            : allHandlers.Where(h => !methodScopedHandlers.Contains(h.Method)).ToList();

        if (harmonyTargetMethod is not null)
        {
            if (!hasMethodLevelHarmonyPatch || classScopedHandlers.Count > 0)
            {
                methodBlocks.TryGetValue(harmonyTargetMethod.OriginalDefinition, out var targetBlocks);
                var target = PatchTargetResolver.ResolveFromMethodBody(
                    context.Compilation,
                    lazyPrivateProbe,
                    harmonyTargetMethod,
                    targetBlocks,
                    methodBlocks,
                    memberInitializers);
                EvaluatePatchUnit(
                    context,
                    namedType,
                    target,
                    classScopedHandlers,
                    methodBlocks,
                    lazyPrivateProbe,
                    deferOverlapping,
                    isClassReversePatch: isClassReversePatch);
            }

            return;
        }

        if (classHarmonyAttrs.Count > 0 && (!hasMethodLevelHarmonyPatch || classScopedHandlers.Count > 0))
        {
            var classTarget = PatchTargetResolver.ResolveFromHarmonyAttributes(
                context.Compilation,
                lazyPrivateProbe,
                classHarmonyAttrs,
                isMethodLevel: false,
                Il2CppSymbols.GetPrimaryLocation(namedType),
                context.CancellationToken);

            EvaluatePatchUnit(
                context,
                namedType,
                classTarget,
                classScopedHandlers,
                methodBlocks,
                lazyPrivateProbe,
                deferOverlapping,
                isClassReversePatch: isClassReversePatch);
        }
    }

    private static void ReportRemovedSptAttributes(
        SymbolAnalysisContext context,
        INamedTypeSymbol patchType,
        IReadOnlyList<PatchHandlerEntry> handlers)
    {
        foreach (var handler in handlers)
        {
            if (handler.HasRemovedSptAttribute)
            {
                var message =
                    $"Patch method '{patchType.Name}.{handler.Method.Name}' uses removed [{handler.BadAttributeDisplayName}]; IL transpilers and ILManipulators were removed in SPT 5.0 IL2CPP — rewrite with [PatchPrefix], [PatchPostfix], or [PatchFinalizer]";
                context.ReportDiagnostic(
                    Diagnostic.Create(
                        DiagnosticDescriptors.Sptil004RemovedOrUnsupportedPatchKind,
                        handler.BadAttributeLocation,
                        message));
            }
            else if (handler.HasUnresolvedPatchReverse)
            {
                var message =
                    $"Patch method '{patchType.Name}.{handler.Method.Name}' uses unresolved [{handler.BadAttributeDisplayName}]; upgrade SPTushonka.Modules to a build that ships PatchReverseAttribute (or use [HarmonyReversePatch])";
                context.ReportDiagnostic(
                    Diagnostic.Create(
                        DiagnosticDescriptors.Sptil004RemovedOrUnsupportedPatchKind,
                        handler.BadAttributeLocation,
                        message));
            }
        }
    }

    internal static IMethodSymbol? FindInheritedGetTargetMethod(INamedTypeSymbol namedType)
    {
        for (var cur = namedType.BaseType; cur is not null; cur = cur.BaseType)
        {
            if (Il2CppSymbols.IsExactType(cur, "SPTushonka.Reflection.Patching", "ModulePatch") ||
                Il2CppSymbols.IsExactType(cur, "SPT.Reflection.Patching", "ModulePatch") ||
                Il2CppSymbols.IsExactType(cur, "Aki.Reflection.Patching", "ModulePatch"))
            {
                break;
            }

            var declared = FindDeclaredGetTargetMethod(cur);
            if (declared is not null && !declared.IsAbstract)
            {
                return declared;
            }
        }

        return null;
    }

    private static void AnalyzeImperativeHarmonyPatch(
        OperationAnalysisContext context,
        Lazy<CSharpCompilation> lazyPrivateProbe,
        bool deferOverlapping)
    {
        if (context.Operation is not IInvocationOperation invocation)
        {
            return;
        }

        var method = invocation.TargetMethod;
        if (!string.Equals(method.Name, "Patch", StringComparison.Ordinal) ||
            !Il2CppSymbols.IsExactType(method.ContainingType, "HarmonyLib", "Harmony"))
        {
            return;
        }

        IArgumentOperation? originalArg = null;
        IArgumentOperation? prefixArg = null;
        IArgumentOperation? postfixArg = null;
        IArgumentOperation? transpilerArg = null;
        IArgumentOperation? finalizerArg = null;
        IArgumentOperation? ilManipulatorArg = null;

        foreach (var arg in invocation.Arguments)
        {
            if (arg.ArgumentKind == ArgumentKind.DefaultValue || arg.Parameter is null)
            {
                continue;
            }

            switch (arg.Parameter.Name)
            {
                case "original":
                    originalArg = arg;
                    break;
                case "prefix":
                    prefixArg = arg;
                    break;
                case "postfix":
                    postfixArg = arg;
                    break;
                case "transpiler":
                    transpilerArg = arg;
                    break;
                case "finalizer":
                    finalizerArg = arg;
                    break;
                case "ilmanipulator":
                    ilManipulatorArg = arg;
                    break;
                default:
                    if (arg.Parameter.Ordinal == 0 && originalArg is null)
                    {
                        originalArg = arg;
                    }
                    break;
            }
        }

        if (originalArg is null)
        {
            return;
        }

        var enclosingType = context.ContainingSymbol?.ContainingType;
        var target = PatchTargetResolver.ResolveExpressionInEnclosingBlock(
            context.Compilation,
            lazyPrivateProbe,
            originalArg.Value,
            invocation.Syntax.GetLocation(),
            enclosingType);

        if (target.TargetType is null ||
            !Il2CppSymbols.IsIl2CppTarget(context.Compilation, lazyPrivateProbe.Value, target.TargetType, target.TargetMethod))
        {
            return;
        }

        var handlers = new List<PatchHandlerEntry>();
        var handlerBlocks = new ConcurrentDictionary<IMethodSymbol, ImmutableArray<IOperation>>(SymbolEqualityComparer.Default);

        void TryAddHandler(IArgumentOperation? arg, bool isPrefix, bool isUnsupportedIl, string? badName)
        {
            if (arg is null)
            {
                return;
            }

            var handlerMethod = PatchTargetResolver.TryResolveHarmonyMethodArgument(
                context.Compilation,
                lazyPrivateProbe,
                arg.Value,
                enclosingType);
            if (handlerMethod is null)
            {
                return;
            }

            handlers.Add(new PatchHandlerEntry(
                handlerMethod,
                isSignatureChecked: !isUnsupportedIl,
                isPrefix: isPrefix,
                isReversePatch: false,
                hasRemovedSptAttribute: false,
                hasUnresolvedPatchReverse: false,
                hasUnsupportedHarmonyIlAttribute: isUnsupportedIl,
                badAttributeDisplayName: badName,
                badAttributeLocation: arg.Value.Syntax.GetLocation()));

            if (PatchTargetResolver.TryGetOperationForMethodSymbol(context.Compilation, handlerMethod, out var blocks))
            {
                handlerBlocks[handlerMethod.OriginalDefinition] = blocks;
            }
        }

        TryAddHandler(prefixArg, isPrefix: true, isUnsupportedIl: false, badName: null);
        TryAddHandler(postfixArg, isPrefix: false, isUnsupportedIl: false, badName: null);
        TryAddHandler(finalizerArg, isPrefix: false, isUnsupportedIl: false, badName: null);
        TryAddHandler(transpilerArg, isPrefix: false, isUnsupportedIl: true, badName: "HarmonyTranspiler");
        TryAddHandler(ilManipulatorArg, isPrefix: false, isUnsupportedIl: true, badName: "HarmonyILManipulator");

        var patchOwner = enclosingType ?? target.TargetType;
        var targetDisplay = target.TargetMethod is not null
            ? FormatMethodDisplay(target.TargetType, target.TargetMethod)
            : FormatTypeDisplay(target.TargetType);

        void ReportDiag(Diagnostic diag) => context.ReportDiagnostic(diag);

        EvaluatePatchUnitWithReporter(
            context.Compilation,
            ReportDiag,
            patchOwner,
            target,
            handlers,
            handlerBlocks,
            lazyPrivateProbe,
            deferOverlapping,
            isClassReversePatch: false);
    }

    private static void EvaluatePatchUnit(
        SymbolAnalysisContext context,
        INamedTypeSymbol patchType,
        ResolvedPatchTarget target,
        IReadOnlyList<PatchHandlerEntry> handlers,
        ConcurrentDictionary<IMethodSymbol, ImmutableArray<IOperation>> methodBlocks,
        Lazy<CSharpCompilation> lazyPrivateProbe,
        bool deferOverlapping,
        bool isClassReversePatch)
    {
        EvaluatePatchUnitWithReporter(
            context.Compilation,
            context.ReportDiagnostic,
            patchType,
            target,
            handlers,
            methodBlocks,
            lazyPrivateProbe,
            deferOverlapping,
            isClassReversePatch);
    }

    private static void EvaluatePatchUnitWithReporter(
        Compilation compilation,
        Action<Diagnostic> reportDiagnostic,
        INamedTypeSymbol patchType,
        ResolvedPatchTarget target,
        IReadOnlyList<PatchHandlerEntry> handlers,
        ConcurrentDictionary<IMethodSymbol, ImmutableArray<IOperation>> methodBlocks,
        Lazy<CSharpCompilation> lazyPrivateProbe,
        bool deferOverlapping,
        bool isClassReversePatch)
    {
        if (target.TargetType is null ||
            !Il2CppSymbols.IsIl2CppTarget(compilation, lazyPrivateProbe.Value, target.TargetType, target.TargetMethod))
        {
            return;
        }

        var targetDisplay = target.TargetMethod is not null
            ? FormatMethodDisplay(target.TargetType, target.TargetMethod)
            : FormatTypeDisplay(target.TargetType);

        var isReverseOnlyPatch = isClassReversePatch ||
            (handlers.Count > 0 && handlers.All(static h => h.IsReversePatch));

        // 1. Handler checks requiring an IL2CPP target type (SPTIL004 Harmony transpiler/ILManipulator, SPTIL005 ___field, SPTIL006 signatures)
        if (!deferOverlapping)
        {
            INamedTypeSymbol? resolvedTargetTypeWithPrivates = null;
            foreach (var handler in handlers)
            {
                if (!handler.HasRemovedSptAttribute && !handler.HasUnresolvedPatchReverse && handler.HasUnsupportedHarmonyIlAttribute)
                {
                    var message =
                        $"Patch method '{patchType.Name}.{handler.Method.Name}' applies [{handler.BadAttributeDisplayName}] to IL2CPP target '{targetDisplay}', which has no original CIL body; rewrite with [HarmonyPrefix], [HarmonyPostfix], or [HarmonyFinalizer]";
                    reportDiagnostic(
                        Diagnostic.Create(
                            DiagnosticDescriptors.Sptil004RemovedOrUnsupportedPatchKind,
                            handler.BadAttributeLocation,
                            message));
                }

                foreach (var parameter in handler.Method.Parameters)
                {
                    if (parameter.Name.Length > 3 &&
                        parameter.Name.StartsWith("___", StringComparison.Ordinal))
                    {
                        var fieldName = parameter.Name.Substring(3);
                        if (target.TargetType.IsValueType)
                        {
                            resolvedTargetTypeWithPrivates ??= Il2CppSymbols.ResolveTypeWithPrivateMembers(
                                compilation,
                                lazyPrivateProbe.Value,
                                target.TargetType);
                            if (IsBindableClrFieldSpec(resolvedTargetTypeWithPrivates, fieldName))
                            {
                                continue;
                            }
                        }

                        reportDiagnostic(
                            Diagnostic.Create(
                                DiagnosticDescriptors.Sptil005TripleUnderscoreFieldInjection,
                                Il2CppSymbols.GetPrimaryLocation(parameter),
                                patchType.Name,
                                handler.Method.Name,
                                parameter.Name,
                                targetDisplay,
                                fieldName));
                        continue;
                    }

                    if (!handler.IsSignatureChecked || target.TargetMethod is null)
                    {
                        continue;
                    }

                    CheckPatchParameterSignature(
                        compilation,
                        reportDiagnostic,
                        patchType,
                        handler.Method,
                        parameter,
                        target,
                        targetDisplay);
                }
            }
        }

        if (target.TargetMethod is null)
        {
            return;
        }

        var targetMethod = target.TargetMethod;
        var declaringType = target.TargetType;

        if (PatchTargetResolver.HasNegativeOverloadResolutionPriority(targetMethod))
        {
            var msg =
                $"Target '{targetDisplay}' is a synthetic [OverloadResolutionPriority(-1)] managed-argument adapter; native C++ game calls bypass detours on this wrapper — specify native Il2CppSystem.* parameter types in GetTargetMethod() / [HarmonyPatch]";
            reportDiagnostic(
                Diagnostic.Create(
                    DiagnosticDescriptors.Sptil007SyntheticOrFieldAccessorTarget,
                    target.ProviderLocation,
                    msg));
        }
        else if (IsSyntheticIl2CppPointerConstructor(
                     compilation,
                     lazyPrivateProbe.Value,
                     declaringType,
                     targetMethod))
        {
            var msg =
                $"Target '{targetDisplay}' is Il2CppInterop's synthetic '{declaringType.Name}(IntPtr)' pointer wrapper constructor with no native IL2CPP method body; native construction bypasses detours on it — pass explicit native parameter types or filter out single-IntPtr constructors";
            reportDiagnostic(
                Diagnostic.Create(
                    DiagnosticDescriptors.Sptil007SyntheticOrFieldAccessorTarget,
                    target.ProviderLocation,
                    msg));
        }
        else if (!deferOverlapping &&
                 IsGeneratedIl2CppFieldAccessor(
                     Il2CppSymbols.ResolveTypeWithPrivateMembers(compilation, lazyPrivateProbe.Value, declaringType),
                     targetMethod))
        {
            var msg =
                $"Target '{targetDisplay}' is a generated IL2CPP field accessor ([FieldAccessor] / NativeFieldInfoPtr_*/NativeFieldOffset_*) with no native method body and cannot be detoured; patch a method that reads or mutates this field instead";
            reportDiagnostic(
                Diagnostic.Create(
                    DiagnosticDescriptors.Sptil007SyntheticOrFieldAccessorTarget,
                    target.ProviderLocation,
                    msg));
        }

        if (!deferOverlapping && !isReverseOnlyPatch)
        {
            CheckInlinedTarget(reportDiagnostic, target.ProviderLocation, targetMethod, targetDisplay);
            CheckGenericSharedBody(reportDiagnostic, target.ProviderLocation, declaringType, targetMethod, targetDisplay);
        }

        if (!isReverseOnlyPatch)
        {
            CheckInheritedPatchReflectedType(reportDiagnostic, target, targetMethod, declaringType);
            CheckCoroutinePrefixSkipWithoutResult(reportDiagnostic, patchType, targetMethod, targetDisplay, handlers, methodBlocks);
        }
    }

    private static void CheckInheritedPatchReflectedType(
        Action<Diagnostic> reportDiagnostic,
        ResolvedPatchTarget target,
        IMethodSymbol targetMethod,
        INamedTypeSymbol declaringType)
    {
        if (target.NormalizedToDeclaredMember ||
            target.QueriedType is null ||
            targetMethod.MethodKind is MethodKind.Constructor or MethodKind.StaticConstructor)
        {
            return;
        }

        // Private base methods are resolved by AccessTools walking BaseType (ReflectedType == DeclaringType).
        if (targetMethod.DeclaredAccessibility == Accessibility.Private)
        {
            return;
        }

        // Static base methods without FlattenHierarchy are walked up to DeclaringType by AccessTools.
        if (targetMethod.IsStatic &&
            !(target.ConstantBindingFlags is int bf && (bf & PatchTargetResolver.BindingFlagsFlattenHierarchy) != 0))
        {
            return;
        }

        if (SymbolEqualityComparer.Default.Equals(target.QueriedType.OriginalDefinition, declaringType.OriginalDefinition))
        {
            return;
        }

        var queriedDisplay = FormatTypeDisplay(target.QueriedType);
        var declaringDisplay = FormatTypeDisplay(declaringType);
        var msg =
            $"Patch targets '{queriedDisplay}.{targetMethod.Name}', which is inherited from '{declaringDisplay}' without being overridden (ReflectedType != DeclaringType); Harmony PatchProcessor.Patch() throws ArgumentException — target 'typeof({declaringDisplay})' directly or call '.GetDeclaredMember()'";

        reportDiagnostic(
            Diagnostic.Create(
                DiagnosticDescriptors.Sptil035InheritedPatchReflectedType,
                target.ProviderLocation,
                msg));
    }

    private static void CheckCoroutinePrefixSkipWithoutResult(
        Action<Diagnostic> reportDiagnostic,
        INamedTypeSymbol patchType,
        IMethodSymbol targetMethod,
        string targetDisplay,
        IReadOnlyList<PatchHandlerEntry> handlers,
        ConcurrentDictionary<IMethodSymbol, ImmutableArray<IOperation>> methodBlocks)
    {
        if (!Il2CppSymbols.IsEnumeratorType(targetMethod.ReturnType))
        {
            return;
        }

        foreach (var handler in handlers)
        {
            if (!handler.IsPrefix ||
                handler.Method.ReturnType.SpecialType != SpecialType.System_Boolean)
            {
                continue;
            }

            if (!methodBlocks.TryGetValue(handler.Method.OriginalDefinition, out var blocks) ||
                blocks.IsDefaultOrEmpty)
            {
                continue;
            }

            IParameterSymbol? resultParam = null;
            foreach (var p in handler.Method.Parameters)
            {
                if (string.Equals(p.Name, "__result", StringComparison.Ordinal) &&
                    p.RefKind is RefKind.Ref or RefKind.Out)
                {
                    resultParam = p;
                    break;
                }
            }

            var hasFalseReturn = false;
            var hasNonConstantReturn = false;
            var hasAnyResultWrite = false;
            Location? firstFalseReturnLoc = null;

            foreach (var block in blocks)
            {
                InspectCoroutinePrefixBody(
                    block,
                    resultParam,
                    ref hasFalseReturn,
                    ref hasNonConstantReturn,
                    ref hasAnyResultWrite,
                    ref firstFalseReturnLoc);
            }

            if (!hasFalseReturn && !hasNonConstantReturn)
            {
                continue;
            }

            if (resultParam is not null && hasAnyResultWrite)
            {
                continue;
            }

            var reportLoc = firstFalseReturnLoc ?? Il2CppSymbols.GetPrimaryLocation(handler.Method);
            var message = resultParam is null
                ? $"Coroutine prefix '{patchType.Name}.{handler.Method.Name}' can return false on IEnumerator target '{targetDisplay}' without declaring 'ref Il2CppSystem.Collections.IEnumerator __result'; returning false leaves the coroutine null and breaks StartCoroutine — add 'ref Il2CppSystem.Collections.IEnumerator __result' and assign an empty enumerator before returning false"
                : $"Coroutine prefix '{patchType.Name}.{handler.Method.Name}' returns false on IEnumerator target '{targetDisplay}' without assigning '__result'; leaving '__result' null breaks StartCoroutine — assign an empty Il2CppSystem.Collections.IEnumerator to '__result' before returning false";

            reportDiagnostic(
                Diagnostic.Create(
                    DiagnosticDescriptors.Sptil037CoroutinePrefixSkipWithoutResult,
                    reportLoc,
                    message));
        }
    }

    private static void InspectCoroutinePrefixBody(
        IOperation root,
        IParameterSymbol? resultParam,
        ref bool hasFalseReturn,
        ref bool hasNonConstantReturn,
        ref bool hasAnyResultWrite,
        ref Location? firstFalseReturnLoc)
    {
        var stack = new Stack<IOperation>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var op = stack.Pop();

            // Do not descend into nested lambdas or local functions — their return statements do not return from the prefix.
            if (op is IAnonymousFunctionOperation or ILocalFunctionOperation)
            {
                continue;
            }

            if (op is IReturnOperation { ReturnedValue: { } retVal })
            {
                if (retVal.ConstantValue is { HasValue: true, Value: bool boolVal })
                {
                    if (!boolVal)
                    {
                        hasFalseReturn = true;
                        firstFalseReturnLoc ??= op.Syntax.GetLocation();
                    }
                }
                else
                {
                    hasNonConstantReturn = true;
                }
            }
            else if (resultParam is not null && IsWriteToParameter(op, resultParam))
            {
                hasAnyResultWrite = true;
            }

            foreach (var child in op.ChildOperations)
            {
                stack.Push(child);
            }
        }
    }

    private static bool IsWriteToParameter(IOperation op, IParameterSymbol parameter)
    {
        if (op is IAssignmentOperation { Target: IParameterReferenceOperation paramRef } &&
            SymbolEqualityComparer.Default.Equals(paramRef.Parameter, parameter))
        {
            return true;
        }

        if (op is IArgumentOperation { Parameter.RefKind: RefKind.Ref or RefKind.Out, Value: IParameterReferenceOperation argParamRef } &&
            SymbolEqualityComparer.Default.Equals(argParamRef.Parameter, parameter))
        {
            return true;
        }

        return false;
    }

    private static bool IsSyntheticIl2CppPointerConstructor(
        Compilation compilation,
        CSharpCompilation privateMetadataProbe,
        INamedTypeSymbol declaringType,
        IMethodSymbol targetMethod)
    {
        return targetMethod.MethodKind == MethodKind.Constructor &&
               !targetMethod.IsStatic &&
               targetMethod.Parameters.Length == 1 &&
               targetMethod.Parameters[0].RefKind == RefKind.None &&
               targetMethod.Parameters[0].Type.SpecialType == SpecialType.System_IntPtr &&
               Il2CppSymbols.InheritsFrom(declaringType, "Il2CppInterop.Runtime.InteropTypes", "Il2CppObjectBase") &&
               Il2CppSymbols.IsIl2CppGeneratedWrapper(declaringType, compilation, privateMetadataProbe);
    }

    private static bool IsBindableClrFieldSpec(INamedTypeSymbol type, string fieldSpec)
    {
        if (IsAllAsciiDigits(fieldSpec))
        {
            if (!int.TryParse(fieldSpec, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var fieldIndex) ||
                fieldIndex < 0)
            {
                return false;
            }

            var declaredIndex = 0;
            foreach (var member in type.GetMembers())
            {
                if (member is not IFieldSymbol field || field.IsConst)
                {
                    continue;
                }

                if (declaredIndex == fieldIndex)
                {
                    return !IsSyntheticIl2CppFieldName(field.Name);
                }

                declaredIndex++;
            }

            return false;
        }

        foreach (var member in type.GetMembers(fieldSpec))
        {
            if (member is IFieldSymbol field && !IsSyntheticIl2CppFieldName(field.Name))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsAllAsciiDigits(string text)
    {
        if (text.Length == 0)
        {
            return false;
        }

        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] < '0' || text[i] > '9')
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsSyntheticIl2CppFieldName(string name) =>
        name.StartsWith("NativeFieldInfoPtr_", StringComparison.Ordinal) ||
        name.StartsWith("NativeFieldOffset_", StringComparison.Ordinal) ||
        name.StartsWith("NativeMethodInfoPtr_", StringComparison.Ordinal) ||
        name.StartsWith("NativeInterfaceMethodInfoPtr_", StringComparison.Ordinal) ||
        name.StartsWith("NativeDirectCallPtr_", StringComparison.Ordinal);

    private static void CheckPatchParameterSignature(
        Compilation compilation,
        Action<Diagnostic> reportDiagnostic,
        INamedTypeSymbol patchType,
        IMethodSymbol handlerMethod,
        IParameterSymbol parameter,
        ResolvedPatchTarget target,
        string targetDisplay)
    {
        var targetType = target.TargetType!;
        var targetMethod = target.TargetMethod!;

        if (!TryResolveExpectedPatchParameterType(
                handlerMethod,
                parameter,
                targetType,
                targetMethod,
                out var expectedType,
                out var voidResultError))
        {
            if (voidResultError)
            {
                var voidMsg =
                    $"Patch method '{patchType.Name}.{handlerMethod.Name}' declares '__result', but IL2CPP target '{targetDisplay}' returns void; remove '__result' from the patch parameter list";
                reportDiagnostic(
                    Diagnostic.Create(
                        DiagnosticDescriptors.Sptil006PatchSignatureMismatch,
                        Il2CppSymbols.GetPrimaryLocation(parameter),
                        voidMsg));
            }

            return;
        }

        if (expectedType is null)
        {
            return;
        }

        if (target.IsFromPrivateProbe)
        {
            expectedType = SubstitutePrivateProbeTypeParameters(
                compilation,
                expectedType,
                targetType,
                target.UnconstructedGenericMethodArgs);
        }

        if (ContainsErrorType(parameter.Type) || ContainsErrorType(expectedType))
        {
            return;
        }

        if (!AreTypesCompatibleForIl2CppPatch(compilation, parameter.Type, expectedType))
        {
            var declaredDisplay = FormatTypeDisplay(parameter.Type);
            var expectedDisplay = FormatTypeDisplay(expectedType);
            var msg =
                $"Patch '{patchType.Name}.{handlerMethod.Name}' declares parameter '{parameter.Name}' as '{declaredDisplay}' where IL2CPP target '{targetDisplay}' has '{expectedDisplay}'; IL2CPP passes the raw object pointer and corrupts reads — use '{expectedDisplay}'";
            reportDiagnostic(
                Diagnostic.Create(
                    DiagnosticDescriptors.Sptil006PatchSignatureMismatch,
                    Il2CppSymbols.GetPrimaryLocation(parameter),
                    msg));
        }
    }

    private static bool TryResolveExpectedPatchParameterType(
        IMethodSymbol handlerMethod,
        IParameterSymbol parameter,
        INamedTypeSymbol targetType,
        IMethodSymbol targetMethod,
        out ITypeSymbol? expectedType,
        out bool voidResultError)
    {
        expectedType = null;
        voidResultError = false;

        if (TryGetHarmonyArgumentMapping(handlerMethod, parameter, out var mappedIndex, out var mappedOriginalName))
        {
            if (mappedIndex.HasValue)
            {
                if (mappedIndex.Value >= 0 && mappedIndex.Value < targetMethod.Parameters.Length)
                {
                    expectedType = targetMethod.Parameters[mappedIndex.Value].Type;
                    return true;
                }

                return false;
            }

            if (!string.IsNullOrEmpty(mappedOriginalName))
            {
                return TryResolveByEffectiveParameterName(mappedOriginalName!, targetType, targetMethod, out expectedType, out voidResultError);
            }
        }

        return TryResolveByEffectiveParameterName(parameter.Name, targetType, targetMethod, out expectedType, out voidResultError);
    }

    private static bool TryResolveByEffectiveParameterName(
        string name,
        INamedTypeSymbol targetType,
        IMethodSymbol targetMethod,
        out ITypeSymbol? expectedType,
        out bool voidResultError)
    {
        expectedType = null;
        voidResultError = false;

        if (string.IsNullOrEmpty(name))
        {
            return false;
        }

        if (string.Equals(name, "__instance", StringComparison.Ordinal))
        {
            if (targetMethod.IsStatic)
            {
                return false;
            }

            expectedType = targetType;
            return true;
        }

        if (string.Equals(name, "__result", StringComparison.Ordinal))
        {
            // Constructors have void return type in CLR and Harmony PatchSignatureCheck (use __instance, not __result).
            if (targetMethod.MethodKind is MethodKind.Constructor or MethodKind.StaticConstructor ||
                targetMethod.ReturnsVoid)
            {
                voidResultError = true;
                return false;
            }

            expectedType = targetMethod.ReturnType;
            return true;
        }

        if (name.StartsWith("__", StringComparison.Ordinal))
        {
            if (!int.TryParse(name.Substring(2), NumberStyles.None, CultureInfo.InvariantCulture, out var posIndex) ||
                posIndex < 0 ||
                posIndex >= targetMethod.Parameters.Length)
            {
                return false;
            }

            expectedType = targetMethod.Parameters[posIndex].Type;
            return true;
        }

        foreach (var tp in targetMethod.Parameters)
        {
            if (string.Equals(tp.Name, name, StringComparison.Ordinal))
            {
                expectedType = tp.Type;
                return true;
            }
        }

        return false;
    }

    private static bool TryGetHarmonyArgumentMapping(
        IMethodSymbol handlerMethod,
        IParameterSymbol parameter,
        out int? mappedIndex,
        out string? mappedName)
    {
        mappedIndex = null;
        mappedName = null;

        foreach (var attr in parameter.GetAttributes())
        {
            if (!Il2CppSymbols.IsExactType(attr.AttributeClass, "HarmonyLib", "HarmonyArgument") ||
                attr.ConstructorArguments.Length == 0)
            {
                continue;
            }

            var first = attr.ConstructorArguments[0].Value;
            if (first is int idx)
            {
                mappedIndex = idx;
                return true;
            }

            if (first is string origName)
            {
                mappedName = origName;
                return true;
            }
        }

        foreach (var attr in handlerMethod.GetAttributes())
        {
            if (!Il2CppSymbols.IsExactType(attr.AttributeClass, "HarmonyLib", "HarmonyArgument") ||
                attr.ConstructorArguments.Length < 2 ||
                attr.ConstructorArguments[1].Value is not string targetNewName ||
                !string.Equals(targetNewName, parameter.Name, StringComparison.Ordinal))
            {
                continue;
            }

            var first = attr.ConstructorArguments[0].Value;
            if (first is int idx)
            {
                mappedIndex = idx;
                return true;
            }

            if (first is string origName)
            {
                mappedName = origName;
                return true;
            }
        }

        return false;
    }

    private static bool AreTypesCompatibleForIl2CppPatch(
        Compilation compilation,
        ITypeSymbol declared,
        ITypeSymbol expected)
    {
        var mappedDeclared = EnsureInCompilation(compilation, declared);
        var mappedExpected = EnsureInCompilation(compilation, expected);

        if (SymbolEqualityComparer.Default.Equals(mappedDeclared, mappedExpected))
        {
            return true;
        }

        // System.Object and System.IntPtr can accept any IL2CPP pointer or wrapper (PatchSignatureCheck.cs:88)
        if (mappedDeclared.SpecialType is SpecialType.System_Object or SpecialType.System_IntPtr)
        {
            return true;
        }

        if (mappedDeclared.TypeKind == TypeKind.TypeParameter || mappedExpected.TypeKind == TypeKind.TypeParameter)
        {
            return true;
        }

        // Two CLR value types (blittable struct / enum stand-in) read identical raw bytes (PatchSignatureCheck.cs:91)
        if (mappedDeclared.IsValueType && mappedExpected.IsValueType)
        {
            return true;
        }

        // CLR Type.IsAssignableFrom parity in either direction (excluding user-defined op_Implicit conversions!)
        if (IsClrAssignableFrom(compilation, toType: mappedDeclared, fromType: mappedExpected) ||
            IsClrAssignableFrom(compilation, toType: mappedExpected, fromType: mappedDeclared))
        {
            return true;
        }

        // Open generic parameter inside matching array types (e.g. BaseLocalGame<T>.Nested[])
        if (mappedDeclared is IArrayTypeSymbol arrDecl &&
            mappedExpected is IArrayTypeSymbol arrExp &&
            arrDecl.Rank == arrExp.Rank &&
            (ContainsTypeParameter(arrDecl) || ContainsTypeParameter(arrExp)))
        {
            return AreTypesCompatibleForIl2CppPatch(compilation, arrDecl.ElementType, arrExp.ElementType);
        }

        // Open generic parameter inside identical generic definition (including ContainingType generics such as BaseLocalGame<T>.Nested)
        if (mappedDeclared is INamedTypeSymbol { IsGenericType: true } namedDecl &&
            mappedExpected is INamedTypeSymbol { IsGenericType: true } namedExp &&
            (ContainsTypeParameter(namedDecl) || ContainsTypeParameter(namedExp)) &&
            SymbolEqualityComparer.Default.Equals(namedDecl.OriginalDefinition, namedExp.OriginalDefinition))
        {
            if (namedDecl.ContainingType is not null &&
                namedExp.ContainingType is not null &&
                !AreTypesCompatibleForIl2CppPatch(compilation, namedDecl.ContainingType, namedExp.ContainingType))
            {
                return false;
            }

            for (var i = 0; i < namedDecl.Arity; i++)
            {
                if (!AreTypesCompatibleForIl2CppPatch(compilation, namedDecl.TypeArguments[i], namedExp.TypeArguments[i]))
                {
                    return false;
                }
            }

            return true;
        }

        return false;
    }

    private static bool ContainsTypeParameter(ITypeSymbol type)
    {
        if (type.TypeKind == TypeKind.TypeParameter)
        {
            return true;
        }

        if (type is IArrayTypeSymbol arr)
        {
            return ContainsTypeParameter(arr.ElementType);
        }

        if (type is IPointerTypeSymbol ptr)
        {
            return ContainsTypeParameter(ptr.PointedAtType);
        }

        if (type is INamedTypeSymbol named)
        {
            if (named.ContainingType is not null && ContainsTypeParameter(named.ContainingType))
            {
                return true;
            }

            if (named.IsGenericType && !named.IsUnboundGenericType)
            {
                foreach (var arg in named.TypeArguments)
                {
                    if (ContainsTypeParameter(arg))
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }

    private static ITypeSymbol SubstitutePrivateProbeTypeParameters(
        Compilation compilation,
        ITypeSymbol type,
        INamedTypeSymbol constructedDeclaringType,
        ImmutableArray<ITypeSymbol> genericMethodArgs)
    {
        if (type is ITypeParameterSymbol tp)
        {
            if (tp.TypeParameterKind == TypeParameterKind.Type)
            {
                for (var cur = constructedDeclaringType; cur is not null; cur = cur.ContainingType)
                {
                    if (!cur.IsUnboundGenericType &&
                        tp.DeclaringType is not null &&
                        string.Equals(cur.Name, tp.DeclaringType.Name, StringComparison.Ordinal) &&
                        cur.Arity == tp.DeclaringType.Arity &&
                        tp.Ordinal >= 0 &&
                        tp.Ordinal < cur.TypeArguments.Length)
                    {
                        return cur.TypeArguments[tp.Ordinal];
                    }
                }
            }

            if (tp.TypeParameterKind == TypeParameterKind.Method &&
                !genericMethodArgs.IsDefault &&
                tp.Ordinal >= 0 &&
                tp.Ordinal < genericMethodArgs.Length)
            {
                return genericMethodArgs[tp.Ordinal];
            }

            return type;
        }

        if (type is IArrayTypeSymbol arr)
        {
            var elem = SubstitutePrivateProbeTypeParameters(compilation, arr.ElementType, constructedDeclaringType, genericMethodArgs);
            return SymbolEqualityComparer.Default.Equals(elem, arr.ElementType) || !IsTypeFullyInCompilation(compilation, elem)
                ? type
                : compilation.CreateArrayTypeSymbol(elem, arr.Rank);
        }

        if (type is IPointerTypeSymbol ptr)
        {
            var pointed = SubstitutePrivateProbeTypeParameters(compilation, ptr.PointedAtType, constructedDeclaringType, genericMethodArgs);
            return SymbolEqualityComparer.Default.Equals(pointed, ptr.PointedAtType) || !IsTypeFullyInCompilation(compilation, pointed)
                ? type
                : compilation.CreatePointerTypeSymbol(pointed);
        }

        if (type is INamedTypeSymbol named)
        {
            if (named.ContainingType is not null)
            {
                var substContaining = SubstitutePrivateProbeTypeParameters(compilation, named.ContainingType, constructedDeclaringType, genericMethodArgs);
                if (EnsureInCompilation(compilation, substContaining) is not INamedTypeSymbol reboundContaining ||
                    !IsTypeFullyInCompilation(compilation, reboundContaining))
                {
                    return EnsureInCompilation(compilation, type);
                }

                var nestedDef = FindMatchingNestedType(reboundContaining, named);
                if (nestedDef is null)
                {
                    return type;
                }

                if (named.Arity == 0 || named.IsUnboundGenericType)
                {
                    return nestedDef;
                }

                var nestedArgs = new ITypeSymbol[named.TypeArguments.Length];
                for (var i = 0; i < nestedArgs.Length; i++)
                {
                    nestedArgs[i] = EnsureInCompilation(
                        compilation,
                        SubstitutePrivateProbeTypeParameters(compilation, named.TypeArguments[i], constructedDeclaringType, genericMethodArgs));
                    if (IsForeignTypeParameter(compilation, nestedArgs[i]))
                    {
                        return nestedDef;
                    }

                    if (!IsTypeFullyInCompilation(compilation, nestedArgs[i]))
                    {
                        return type;
                    }
                }

                return nestedDef.Construct(nestedArgs);
            }

            if (!named.IsGenericType || named.IsUnboundGenericType || named.Arity == 0)
            {
                return EnsureInCompilation(compilation, named);
            }

            var reboundOrig = EnsureInCompilation(compilation, named.OriginalDefinition) as INamedTypeSymbol;
            if (reboundOrig is null ||
                !IsTypeFullyInCompilation(compilation, reboundOrig) ||
                reboundOrig.Arity != named.TypeArguments.Length)
            {
                return EnsureInCompilation(compilation, named);
            }

            var args = new ITypeSymbol[named.TypeArguments.Length];
            for (var i = 0; i < args.Length; i++)
            {
                args[i] = EnsureInCompilation(
                    compilation,
                    SubstitutePrivateProbeTypeParameters(compilation, named.TypeArguments[i], constructedDeclaringType, genericMethodArgs));
                if (IsForeignTypeParameter(compilation, args[i]))
                {
                    return reboundOrig;
                }

                if (!IsTypeFullyInCompilation(compilation, args[i]))
                {
                    return type;
                }
            }

            return reboundOrig.Construct(args);
        }

        return EnsureInCompilation(compilation, type);
    }

    private static bool IsClrAssignableFrom(Compilation compilation, ITypeSymbol toType, ITypeSymbol fromType)
    {
        var mappedTo = EnsureInCompilation(compilation, toType);
        var mappedFrom = EnsureInCompilation(compilation, fromType);
        if (SymbolEqualityComparer.Default.Equals(mappedTo, mappedFrom))
        {
            return true;
        }

        var toInCompilation = IsTypeFullyInCompilation(compilation, mappedTo);
        var fromInCompilation = IsTypeFullyInCompilation(compilation, mappedFrom);
        if (toInCompilation && fromInCompilation)
        {
            var conv = compilation.ClassifyConversion(mappedFrom, mappedTo);
            return conv.IsImplicit && !conv.IsUserDefined && (conv.IsIdentity || conv.IsReference || conv.IsBoxing);
        }

        if (toInCompilation && !fromInCompilation)
        {
            return IsUnboundProbeTypeAssignableTo(compilation, mappedTo, mappedFrom);
        }

        return false;
    }

    private static bool IsUnboundProbeTypeAssignableTo(
        Compilation compilation,
        ITypeSymbol mainToType,
        ITypeSymbol probeFromType)
    {
        if (mainToType.SpecialType == SpecialType.System_Object)
        {
            return true;
        }

        if (probeFromType is IArrayTypeSymbol arrFrom)
        {
            if (mainToType is IArrayTypeSymbol arrTo)
            {
                return arrFrom.Rank == arrTo.Rank &&
                       !arrFrom.ElementType.IsValueType &&
                       !arrTo.ElementType.IsValueType &&
                       IsClrAssignableFrom(compilation, arrTo.ElementType, arrFrom.ElementType);
            }

            var systemArray = compilation.GetTypeByMetadataName("System.Array");
            if (systemArray is not null && IsClrAssignableFrom(compilation, mainToType, systemArray))
            {
                return true;
            }

            if (arrFrom.Rank == 1 &&
                !arrFrom.ElementType.IsValueType &&
                mainToType is INamedTypeSymbol { IsGenericType: true, IsUnboundGenericType: false, TypeArguments.Length: 1 } genericTo &&
                IsSingleDimensionalArrayGenericInterface(genericTo.OriginalDefinition))
            {
                return IsClrAssignableFrom(compilation, genericTo.TypeArguments[0], arrFrom.ElementType);
            }

            return false;
        }

        if (probeFromType is not INamedTypeSymbol namedFrom)
        {
            return false;
        }

        if (namedFrom.TypeKind is TypeKind.Interface or TypeKind.Delegate &&
            IsCovariantOrCompatibleUnboundInterface(compilation, mainToType, namedFrom))
        {
            return true;
        }

        for (var baseType = namedFrom.BaseType; baseType is not null; baseType = baseType.BaseType)
        {
            var reboundBase = EnsureInCompilation(compilation, baseType);
            if (IsTypeFullyInCompilation(compilation, reboundBase) &&
                IsClrAssignableFrom(compilation, mainToType, reboundBase))
            {
                return true;
            }
        }

        foreach (var iface in namedFrom.AllInterfaces)
        {
            var reboundIface = EnsureInCompilation(compilation, iface);
            if (IsTypeFullyInCompilation(compilation, reboundIface))
            {
                if (IsClrAssignableFrom(compilation, mainToType, reboundIface))
                {
                    return true;
                }
            }
            else if (IsCovariantOrCompatibleUnboundInterface(compilation, mainToType, iface))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsSingleDimensionalArrayGenericInterface(INamedTypeSymbol originalInterface)
    {
        return Il2CppSymbols.IsExactType(originalInterface, "System.Collections.Generic", "IEnumerable`1") ||
               Il2CppSymbols.IsExactType(originalInterface, "System.Collections.Generic", "IReadOnlyCollection`1") ||
               Il2CppSymbols.IsExactType(originalInterface, "System.Collections.Generic", "IReadOnlyList`1") ||
               Il2CppSymbols.IsExactType(originalInterface, "System.Collections.Generic", "ICollection`1") ||
               Il2CppSymbols.IsExactType(originalInterface, "System.Collections.Generic", "IList`1");
    }

    private static bool IsCovariantOrCompatibleUnboundInterface(
        Compilation compilation,
        ITypeSymbol mainToType,
        INamedTypeSymbol probeInterface)
    {
        if (mainToType is not INamedTypeSymbol { IsGenericType: true, IsUnboundGenericType: false } namedTo ||
            !probeInterface.IsGenericType ||
            probeInterface.IsUnboundGenericType ||
            probeInterface.Arity != namedTo.Arity)
        {
            return false;
        }

        if (EnsureInCompilation(compilation, probeInterface.OriginalDefinition) is not INamedTypeSymbol reboundDef ||
            !SymbolEqualityComparer.Default.Equals(reboundDef, namedTo.OriginalDefinition))
        {
            return false;
        }

        var typeParams = reboundDef.TypeParameters;
        for (var i = 0; i < namedTo.Arity; i++)
        {
            var toArg = namedTo.TypeArguments[i];
            var fromArg = probeInterface.TypeArguments[i];
            if (SymbolEqualityComparer.Default.Equals(EnsureInCompilation(compilation, fromArg), toArg))
            {
                continue;
            }

            switch (typeParams[i].Variance)
            {
                case VarianceKind.Out:
                    if (toArg.IsValueType || fromArg.IsValueType || !IsClrAssignableFrom(compilation, toArg, fromArg))
                    {
                        return false;
                    }
                    break;

                case VarianceKind.In:
                    if (toArg.IsValueType || fromArg.IsValueType || !IsClrAssignableFrom(compilation, fromArg, toArg))
                    {
                        return false;
                    }
                    break;

                default:
                    return false;
            }
        }

        return true;
    }

    private static INamedTypeSymbol? FindMatchingNestedType(INamedTypeSymbol reboundContaining, INamedTypeSymbol probeNested)
    {
        var candidates = reboundContaining.GetTypeMembers(probeNested.Name, probeNested.Arity);
        if (candidates.IsDefaultOrEmpty)
        {
            return null;
        }

        if (candidates.Length == 1)
        {
            return candidates[0];
        }

        foreach (var candidate in candidates)
        {
            if (string.Equals(candidate.MetadataName, probeNested.MetadataName, StringComparison.Ordinal))
            {
                return candidate;
            }
        }

        return candidates[0];
    }

    private static ITypeSymbol EnsureInCompilation(Compilation compilation, ITypeSymbol type)
    {
        if (type is IArrayTypeSymbol arr)
        {
            var elem = EnsureInCompilation(compilation, arr.ElementType);
            return SymbolEqualityComparer.Default.Equals(elem, arr.ElementType) || !IsTypeFullyInCompilation(compilation, elem)
                ? type
                : compilation.CreateArrayTypeSymbol(elem, arr.Rank);
        }

        if (type is IPointerTypeSymbol ptr)
        {
            var pointed = EnsureInCompilation(compilation, ptr.PointedAtType);
            return SymbolEqualityComparer.Default.Equals(pointed, ptr.PointedAtType) || !IsTypeFullyInCompilation(compilation, pointed)
                ? type
                : compilation.CreatePointerTypeSymbol(pointed);
        }

        if (type is not INamedTypeSymbol named ||
            named.ContainingAssembly is null ||
            IsTypeFullyInCompilation(compilation, named))
        {
            return type;
        }

        if (named.ContainingType is not null)
        {
            if (EnsureInCompilation(compilation, named.ContainingType) is not INamedTypeSymbol reboundContaining ||
                !IsTypeFullyInCompilation(compilation, reboundContaining))
            {
                return type;
            }

            var nestedDef = FindMatchingNestedType(reboundContaining, named);
            if (nestedDef is null)
            {
                return type;
            }

            if (named.Arity == 0 ||
                named.IsUnboundGenericType ||
                SymbolEqualityComparer.Default.Equals(named, named.OriginalDefinition))
            {
                return nestedDef;
            }

            var nestedArgs = new ITypeSymbol[named.TypeArguments.Length];
            for (var i = 0; i < nestedArgs.Length; i++)
            {
                nestedArgs[i] = EnsureInCompilation(compilation, named.TypeArguments[i]);
                if (IsForeignTypeParameter(compilation, nestedArgs[i]))
                {
                    return nestedDef;
                }

                if (!IsTypeFullyInCompilation(compilation, nestedArgs[i]))
                {
                    return type;
                }
            }

            return nestedDef.Construct(nestedArgs);
        }

        // If symbol came from the private-metadata probe compilation, re-bind its OriginalDefinition in main compilation
        var metadataName = Il2CppSymbols.BuildClrMetadataTypeName(named.OriginalDefinition);
        INamedTypeSymbol? reboundDef = null;
        foreach (var reference in compilation.References)
        {
            if (compilation.GetAssemblyOrModuleSymbol(reference) is IAssemblySymbol asm &&
                string.Equals(asm.Name, named.ContainingAssembly.Name, StringComparison.OrdinalIgnoreCase))
            {
                reboundDef = asm.GetTypeByMetadataName(metadataName);
                if (reboundDef is not null)
                {
                    break;
                }
            }
        }

        reboundDef ??= compilation.GetTypeByMetadataName(metadataName);
        if (reboundDef is null)
        {
            return type;
        }

        if (!named.IsGenericType ||
            named.IsUnboundGenericType ||
            named.Arity == 0 ||
            reboundDef.Arity != named.TypeArguments.Length ||
            SymbolEqualityComparer.Default.Equals(named, named.OriginalDefinition))
        {
            return reboundDef;
        }

        var mappedArgs = new ITypeSymbol[named.TypeArguments.Length];
        for (var i = 0; i < mappedArgs.Length; i++)
        {
            mappedArgs[i] = EnsureInCompilation(compilation, named.TypeArguments[i]);
            if (IsForeignTypeParameter(compilation, mappedArgs[i]))
            {
                return reboundDef;
            }

            if (!IsTypeFullyInCompilation(compilation, mappedArgs[i]))
            {
                return type;
            }
        }

        return reboundDef.Construct(mappedArgs);
    }

    private static bool IsAssemblyInCompilation(Compilation compilation, IAssemblySymbol assembly) =>
        SymbolEqualityComparer.Default.Equals(assembly, compilation.Assembly) ||
        compilation.GetMetadataReference(assembly) is not null;

    private static bool IsForeignTypeParameter(Compilation compilation, ITypeSymbol arg) =>
        arg is ITypeParameterSymbol { ContainingAssembly: { } tpAsm } &&
        !IsAssemblyInCompilation(compilation, tpAsm);

    private static bool IsTypeFullyInCompilation(Compilation compilation, ITypeSymbol type)
    {
        if (type is IArrayTypeSymbol arr)
        {
            return IsTypeFullyInCompilation(compilation, arr.ElementType);
        }

        if (type is IPointerTypeSymbol ptr)
        {
            return IsTypeFullyInCompilation(compilation, ptr.PointedAtType);
        }

        if (type is ITypeParameterSymbol tp)
        {
            return tp.ContainingAssembly is null || IsAssemblyInCompilation(compilation, tp.ContainingAssembly);
        }

        if (type is not INamedTypeSymbol named)
        {
            return true;
        }

        if (named.ContainingAssembly is null || !IsAssemblyInCompilation(compilation, named.ContainingAssembly))
        {
            return false;
        }

        if (named.ContainingType is not null && !IsTypeFullyInCompilation(compilation, named.ContainingType))
        {
            return false;
        }

        if (named.Arity > 0 && !named.IsUnboundGenericType)
        {
            foreach (var arg in named.TypeArguments)
            {
                if (!IsTypeFullyInCompilation(compilation, arg))
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static bool ContainsErrorType(ITypeSymbol type)
    {
        if (type.TypeKind is TypeKind.Error or TypeKind.Dynamic)
        {
            return true;
        }

        if (type is IArrayTypeSymbol arr)
        {
            return ContainsErrorType(arr.ElementType);
        }

        if (type is IPointerTypeSymbol ptr)
        {
            return ContainsErrorType(ptr.PointedAtType);
        }

        if (type is INamedTypeSymbol named)
        {
            if (named.ContainingType is not null && ContainsErrorType(named.ContainingType))
            {
                return true;
            }

            if (named.IsGenericType && !named.IsUnboundGenericType)
            {
                foreach (var arg in named.TypeArguments)
                {
                    if (ContainsErrorType(arg))
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }

    private static bool IsGeneratedIl2CppFieldAccessor(INamedTypeSymbol originalDeclaringType, IMethodSymbol method)
    {
        var originalMethod = method.OriginalDefinition;
        if (Il2CppSymbols.HasAttribute(originalMethod, "Il2CppInterop.Common.Attributes", "FieldAccessorAttribute"))
        {
            return true;
        }

        string? propName = null;
        if (originalMethod.AssociatedSymbol is IPropertySymbol assocProp)
        {
            if (Il2CppSymbols.HasAttribute(assocProp, "Il2CppInterop.Common.Attributes", "FieldAccessorAttribute"))
            {
                return true;
            }

            if (assocProp.IsIndexer || assocProp.Parameters.Length > 0)
            {
                return false;
            }

            propName = assocProp.Name;
        }
        else if (method.Name.StartsWith("get_", StringComparison.Ordinal) && method.Parameters.Length == 0 && !method.ReturnsVoid)
        {
            propName = method.Name.Substring(4);
        }
        else if (method.Name.StartsWith("set_", StringComparison.Ordinal) && method.Parameters.Length == 1 && method.ReturnsVoid)
        {
            propName = method.Name.Substring(4);
        }

        if (string.IsNullOrEmpty(propName))
        {
            return false;
        }

        if (HasPropertyWithFieldAccessorAttribute(originalDeclaringType, propName!) ||
            HasStaticFieldNamed(originalDeclaringType, "NativeFieldInfoPtr_" + propName) ||
            HasStaticFieldNamed(originalDeclaringType, "NativeFieldOffset_" + propName))
        {
            return true;
        }

        // PassSptEvents moves backing-field properties on field-like events to <EventName>Field while keeping NativeFieldInfoPtr_<EventName>
        if (propName!.Length > 5 && propName.EndsWith("Field", StringComparison.Ordinal))
        {
            var baseEventName = propName.Substring(0, propName.Length - 5);
            if ((HasStaticFieldNamed(originalDeclaringType, "NativeFieldInfoPtr_" + baseEventName) ||
                 HasStaticFieldNamed(originalDeclaringType, "NativeFieldOffset_" + baseEventName)) &&
                HasEventOrAddAccessor(originalDeclaringType, baseEventName))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasPropertyWithFieldAccessorAttribute(INamedTypeSymbol type, string propName)
    {
        foreach (var member in type.GetMembers(propName))
        {
            if (member is IPropertySymbol prop &&
                Il2CppSymbols.HasAttribute(prop, "Il2CppInterop.Common.Attributes", "FieldAccessorAttribute"))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasStaticFieldNamed(INamedTypeSymbol type, string fieldName)
    {
        foreach (var member in type.GetMembers(fieldName))
        {
            if (member is IFieldSymbol { IsStatic: true })
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasEventOrAddAccessor(INamedTypeSymbol type, string eventName)
    {
        foreach (var member in type.GetMembers(eventName))
        {
            if (member is IEventSymbol)
            {
                return true;
            }
        }

        return type.GetMembers("add_" + eventName).OfType<IMethodSymbol>().Any() ||
               type.GetMembers("add_" + eventName + "_Managed").OfType<IMethodSymbol>().Any();
    }

    private static void CheckInlinedTarget(
        Action<Diagnostic> reportDiagnostic,
        Location location,
        IMethodSymbol targetMethod,
        string targetDisplay)
    {
        AttributeData? inlinedAttr = null;
        foreach (var attr in targetMethod.OriginalDefinition.GetAttributes())
        {
            if (Il2CppSymbols.IsExactType(attr.AttributeClass, "Il2CppInterop.Common.Attributes", "InlinedIntoAttribute"))
            {
                inlinedAttr = attr;
                break;
            }
        }

        if (inlinedAttr is null || inlinedAttr.ConstructorArguments.Length < 4)
        {
            return;
        }

        var callersArg = inlinedAttr.ConstructorArguments[0];
        var count = inlinedAttr.ConstructorArguments[1].Value is int c ? c : 0;
        var directCalls = inlinedAttr.ConstructorArguments[2].Value is int dc ? dc : 0;
        var forwardsTo = inlinedAttr.ConstructorArguments[3].Value as string;

        var callers = new List<string>();
        if (!callersArg.IsNull)
        {
            foreach (var elem in callersArg.Values)
            {
                if (elem.Value is string caller && !string.IsNullOrWhiteSpace(caller))
                {
                    callers.Add(caller.Trim());
                }
            }
        }

        if (count > 0)
        {
            var more = callers.Count > 0 && count > callers.Count
                ? $" and {count - callers.Count} more"
                : string.Empty;
            var callersList = callers.Count > 0 ? string.Join(", ", callers) : $"{count} native function(s)";
            string directNote;
            if (directCalls > 0)
            {
                directNote = $"({directCalls} direct calls still reach it)";
            }
            else if (targetMethod.MethodKind is not (MethodKind.Constructor or MethodKind.StaticConstructor) &&
                     IsUnityEngineMessage(targetMethod))
            {
                directNote = "(0 direct native calls; Unity message dispatch may still invoke it)";
            }
            else if (targetMethod.IsVirtual || targetMethod.IsOverride)
            {
                directNote = "(0 direct native calls; virtual/interface dispatch may still invoke it)";
            }
            else
            {
                directNote = "(0 direct native calls)";
            }

            var gameCallers = callers.Where(static item => !IsGlobalEngineOrBclMethodTarget(item)).ToList();
            string fixSuffix;
            if (callers.Count == 0 || gameCallers.Count == callers.Count)
            {
                fixSuffix = "patch the inlining caller(s) instead";
            }
            else if (gameCallers.Count > 0)
            {
                fixSuffix = $"patch the EFT/game inlining caller(s) ({string.Join(", ", gameCallers)}) and avoid hooking global engine/BCL callers";
            }
            else
            {
                fixSuffix = "do not patch global engine/BCL callers directly; patch an EFT/game caller higher in the call chain instead";
            }

            var msg =
                $"Target '{targetDisplay}' is AOT-inlined into {callersList}{more} {directNote}; calls from those functions skip this patch — {fixSuffix}";
            reportDiagnostic(
                Diagnostic.Create(
                    DiagnosticDescriptors.Sptil008InlinedTarget,
                    location,
                    msg));
            return;
        }

        if (directCalls != 0)
        {
            return;
        }

        if (targetMethod.MethodKind is not (MethodKind.Constructor or MethodKind.StaticConstructor) &&
            IsUnityEngineMessage(targetMethod))
        {
            return;
        }

        var trimmedForwardsTo = forwardsTo?.Trim();
        string stubMsg;
        if (!string.IsNullOrEmpty(trimmedForwardsTo))
        {
            if (IsGlobalEngineOrBclMethodTarget(trimmedForwardsTo))
            {
                var fallbackGameCallers = callers.Where(static item => !IsGlobalEngineOrBclMethodTarget(item)).ToList();
                var action = fallbackGameCallers.Count > 0
                    ? $"do not patch global engine/BCL method '{trimmedForwardsTo}'; patch EFT/game caller(s) ({string.Join(", ", fallbackGameCallers)}) instead"
                    : $"do not patch global engine/BCL method '{trimmedForwardsTo}'; patch the EFT/game calling methods instead unless reached via delegate/reflection";
                stubMsg =
                    $"Target '{targetDisplay}' is a small stub never called directly by the game; its callers inlined it and forward only to global engine/BCL method '{trimmedForwardsTo}' — {action}";
            }
            else
            {
                stubMsg =
                    $"Target '{targetDisplay}' is a small stub never called directly by the game; its callers inlined it and call '{trimmedForwardsTo}' instead — patch '{trimmedForwardsTo}' unless reached via delegate/reflection";
            }
        }
        else
        {
            stubMsg =
                $"Target '{targetDisplay}' is a small method never called directly by the game; its callers most likely inlined it — patch the calling methods instead unless reached via delegate/reflection";
        }

        reportDiagnostic(
            Diagnostic.Create(
                DiagnosticDescriptors.Sptil008InlinedTarget,
                location,
                stubMsg));
    }

    private static bool IsGlobalEngineOrBclMethodTarget(string? methodDescription)
    {
        if (string.IsNullOrWhiteSpace(methodDescription))
        {
            return false;
        }

        var normalized = methodDescription!.Trim();
        const string globalPrefix = "global::";
        if (normalized.StartsWith(globalPrefix, StringComparison.Ordinal))
        {
            normalized = normalized.Substring(globalPrefix.Length);
        }

        return normalized.StartsWith("UnityEngine.", StringComparison.Ordinal) ||
               normalized.StartsWith("UnityEngineInternal.", StringComparison.Ordinal) ||
               normalized.StartsWith("Unity.", StringComparison.Ordinal) ||
               normalized.StartsWith("TMPro.", StringComparison.Ordinal) ||
               normalized.StartsWith("System.", StringComparison.Ordinal) ||
               normalized.StartsWith("Il2CppSystem.", StringComparison.Ordinal) ||
               normalized.StartsWith("Il2CppMono.", StringComparison.Ordinal) ||
               normalized.StartsWith("Mono.", StringComparison.Ordinal) ||
               normalized.StartsWith("Microsoft.", StringComparison.Ordinal) ||
               normalized.StartsWith("Il2CppInterop.", StringComparison.Ordinal);
    }

    private static bool IsUnityEngineMessage(IMethodSymbol method)
    {
        if (!UnityEngineMessageNames.Contains(method.Name) &&
            !method.Name.StartsWith("On", StringComparison.Ordinal))
        {
            return false;
        }

        var host = method.ContainingType;
        return Il2CppSymbols.IsExactType(host, "UnityEngine", "MonoBehaviour") ||
               Il2CppSymbols.InheritsFrom(host, "UnityEngine", "MonoBehaviour") ||
               Il2CppSymbols.IsExactType(host, "UnityEngine", "ScriptableObject") ||
               Il2CppSymbols.InheritsFrom(host, "UnityEngine", "ScriptableObject") ||
               Il2CppSymbols.IsExactType(host, "UnityEngine", "StateMachineBehaviour") ||
               Il2CppSymbols.InheritsFrom(host, "UnityEngine", "StateMachineBehaviour");
    }

    private static void CheckGenericSharedBody(
        Action<Diagnostic> reportDiagnostic,
        Location location,
        INamedTypeSymbol declaringType,
        IMethodSymbol targetMethod,
        string targetDisplay)
    {
        if (targetMethod.IsGenericMethod)
        {
            var msg =
                $"Target '{targetDisplay}' is a generic method; IL2CPP shares one native body across reference-type instantiations, so detours intercept unrelated calls — patch a non-generic caller or callee instead";
            reportDiagnostic(
                Diagnostic.Create(
                    DiagnosticDescriptors.Sptil009GenericSharedBody,
                    location,
                    msg));
            return;
        }

        if (HasReferenceTypeGenericParameterInHierarchy(declaringType))
        {
            var msg =
                $"Target '{targetDisplay}' is declared on a generic IL2CPP class with reference-type generic parameter(s), sharing one native body across all reference-type instantiations — patch a non-generic subclass/caller or guard __instance carefully";
            reportDiagnostic(
                Diagnostic.Create(
                    DiagnosticDescriptors.Sptil009GenericSharedBody,
                    location,
                    msg));
        }
    }

    private static bool HasReferenceTypeGenericParameterInHierarchy(INamedTypeSymbol declaringType)
    {
        for (var cur = declaringType; cur is not null; cur = cur.ContainingType)
        {
            if (!cur.IsGenericType || cur.Arity == 0)
            {
                continue;
            }

            if (cur.IsUnboundGenericType || SymbolEqualityComparer.Default.Equals(cur, cur.OriginalDefinition))
            {
                foreach (var tp in cur.OriginalDefinition.TypeParameters)
                {
                    if (!tp.HasValueTypeConstraint)
                    {
                        return true;
                    }
                }
            }
            else
            {
                foreach (var arg in cur.TypeArguments)
                {
                    if (arg is ITypeParameterSymbol openTp)
                    {
                        if (!openTp.HasValueTypeConstraint)
                        {
                            return true;
                        }
                    }
                    else if (!arg.IsValueType && arg.TypeKind != TypeKind.Error)
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }

    internal static IMethodSymbol? FindDeclaredGetTargetMethod(INamedTypeSymbol namedType)
    {
        foreach (var member in namedType.GetMembers("GetTargetMethod"))
        {
            if (member is IMethodSymbol { IsImplicitlyDeclared: false, Parameters.Length: 0 } method)
            {
                return method;
            }
        }

        return null;
    }

    private static List<AttributeData> CollectHarmonyPatchAttributes(ISymbol symbol)
    {
        var list = new List<AttributeData>();
        foreach (var attr in symbol.GetAttributes())
        {
            if (Il2CppSymbols.IsExactType(attr.AttributeClass, "HarmonyLib", "HarmonyPatch"))
            {
                list.Add(attr);
            }
        }

        return list;
    }

    private static bool HasAnyPatchRelatedMethodAttribute(INamedTypeSymbol namedType)
    {
        foreach (var member in namedType.GetMembers())
        {
            if (member is not IMethodSymbol method || method.IsImplicitlyDeclared)
            {
                continue;
            }

            foreach (var attr in method.GetAttributes())
            {
                if (IsRemovedSptPatchAttribute(attr.AttributeClass) ||
                    IsUnresolvedPatchReverseAttribute(attr.AttributeClass) ||
                    Il2CppSymbols.IsExactType(attr.AttributeClass, "HarmonyLib", "HarmonyPatch") ||
                    Il2CppSymbols.IsExactType(attr.AttributeClass, "HarmonyLib", "HarmonyTargetMethod") ||
                    Il2CppSymbols.IsExactType(attr.AttributeClass, "HarmonyLib", "HarmonyTargetMethods"))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static List<PatchHandlerEntry> CollectHandlersForType(
        INamedTypeSymbol namedType,
        bool isHarmonyClass,
        CancellationToken cancellationToken)
    {
        var list = new List<PatchHandlerEntry>();

        foreach (var member in namedType.GetMembers())
        {
            if (member is not IMethodSymbol method ||
                method.IsImplicitlyDeclared ||
                method.MethodKind != MethodKind.Ordinary)
            {
                continue;
            }

            var isSigChecked = false;
            var isPrefix = false;
            var isReversePatch = false;
            var hasRemovedSpt = false;
            var hasUnresolvedPatchReverse = false;
            var hasUnsupportedHarmony = false;
            string? badAttrName = null;
            Location? badAttrLoc = null;

            foreach (var attr in method.GetAttributes())
            {
                var attrClass = attr.AttributeClass;
                if (attrClass is null)
                {
                    continue;
                }

                if (IsRemovedSptPatchAttribute(attrClass))
                {
                    hasRemovedSpt = true;
                    badAttrName ??= TrimAttributeSuffix(attrClass.Name);
                    badAttrLoc ??= GetAttributeOrSymbolLocation(attr, method, cancellationToken);
                }
                else if (IsUnresolvedPatchReverseAttribute(attrClass))
                {
                    hasUnresolvedPatchReverse = true;
                    badAttrName ??= TrimAttributeSuffix(attrClass.Name);
                    badAttrLoc ??= GetAttributeOrSymbolLocation(attr, method, cancellationToken);
                }
                else if (IsResolvedSptPatchReverseAttribute(attrClass) ||
                         Il2CppSymbols.IsExactType(attrClass, "HarmonyLib", "HarmonyReversePatch"))
                {
                    isReversePatch = true;
                }
                else if (IsUnsupportedHarmonyIlAttribute(attrClass))
                {
                    hasUnsupportedHarmony = true;
                    badAttrName ??= TrimAttributeSuffix(attrClass.Name);
                    badAttrLoc ??= GetAttributeOrSymbolLocation(attr, method, cancellationToken);
                }
                else if (IsActiveSptHandlerAttribute(attrClass) || IsActiveHarmonyHandlerAttribute(attrClass))
                {
                    isSigChecked = true;
                    if (attrClass.Name is "PatchPrefix" or "PatchPrefixAttribute" or "HarmonyPrefix" or "HarmonyPrefixAttribute")
                    {
                        isPrefix = true;
                    }
                }
            }

            if (isHarmonyClass && !isSigChecked && !isReversePatch && !hasRemovedSpt && !hasUnresolvedPatchReverse && !hasUnsupportedHarmony)
            {
                if (method.Name is "Prefix" or "Postfix" or "Finalizer")
                {
                    isSigChecked = true;
                    if (string.Equals(method.Name, "Prefix", StringComparison.Ordinal))
                    {
                        isPrefix = true;
                    }
                }
                else if (method.Name is "Transpiler" or "ILManipulator")
                {
                    hasUnsupportedHarmony = true;
                    badAttrName = "Harmony" + method.Name;
                    badAttrLoc = Il2CppSymbols.GetPrimaryLocation(method);
                }
            }

            if (isSigChecked || isReversePatch || hasRemovedSpt || hasUnresolvedPatchReverse || hasUnsupportedHarmony)
            {
                list.Add(new PatchHandlerEntry(
                    method,
                    isSigChecked,
                    isPrefix,
                    isReversePatch,
                    hasRemovedSpt,
                    hasUnresolvedPatchReverse,
                    hasUnsupportedHarmony,
                    badAttrName,
                    badAttrLoc ?? Il2CppSymbols.GetPrimaryLocation(method)));
            }
        }

        return list;
    }

    private static bool IsRemovedSptPatchAttribute(INamedTypeSymbol? attrClass)
    {
        if (attrClass is null || attrClass.ContainingType is not null)
        {
            return false;
        }

        if (!RemovedSptAttributeNames.Contains(attrClass.Name) &&
            !RemovedSptAttributeNames.Contains(attrClass.MetadataName))
        {
            return false;
        }

        return attrClass.TypeKind == TypeKind.Error
            ? Il2CppSymbols.IsSptPatchingOrGlobalErrorNamespace(attrClass.ContainingNamespace)
            : Il2CppSymbols.IsSptPatchingNamespace(attrClass.ContainingNamespace);
    }

    private static bool IsUnresolvedPatchReverseAttribute(INamedTypeSymbol? attrClass)
    {
        if (attrClass is null || attrClass.ContainingType is not null || attrClass.TypeKind != TypeKind.Error)
        {
            return false;
        }

        if (attrClass.Name is not ("PatchReverse" or "PatchReverseAttribute") &&
            attrClass.MetadataName is not ("PatchReverse" or "PatchReverseAttribute"))
        {
            return false;
        }

        return Il2CppSymbols.IsSptPatchingOrGlobalErrorNamespace(attrClass.ContainingNamespace);
    }

    private static bool IsResolvedSptPatchReverseAttribute(INamedTypeSymbol? attrClass)
    {
        if (attrClass is null || attrClass.ContainingType is not null || attrClass.TypeKind == TypeKind.Error)
        {
            return false;
        }

        if (attrClass.Name is not ("PatchReverse" or "PatchReverseAttribute") &&
            attrClass.MetadataName is not ("PatchReverse" or "PatchReverseAttribute"))
        {
            return false;
        }

        return Il2CppSymbols.IsSptPatchingNamespace(attrClass.ContainingNamespace);
    }

    private static bool HasHarmonyReversePatchAttribute(ISymbol symbol)
    {
        foreach (var attr in symbol.GetAttributes())
        {
            if (Il2CppSymbols.IsExactType(attr.AttributeClass, "HarmonyLib", "HarmonyReversePatch"))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsActiveSptHandlerAttribute(INamedTypeSymbol? attrClass)
    {
        if (attrClass is null || attrClass.ContainingType is not null)
        {
            return false;
        }

        if (!ActiveSptHandlerAttributeNames.Contains(attrClass.Name) &&
            !ActiveSptHandlerAttributeNames.Contains(attrClass.MetadataName))
        {
            return false;
        }

        return attrClass.TypeKind == TypeKind.Error
            ? Il2CppSymbols.IsSptPatchingOrGlobalErrorNamespace(attrClass.ContainingNamespace)
            : Il2CppSymbols.IsSptPatchingNamespace(attrClass.ContainingNamespace);
    }

    private static bool IsUnsupportedHarmonyIlAttribute(INamedTypeSymbol? attrClass)
    {
        if (attrClass is null || attrClass.TypeKind == TypeKind.Error || attrClass.ContainingType is not null)
        {
            return false;
        }

        return UnsupportedHarmonyIlAttributeNames.Contains(attrClass.MetadataName) &&
               Il2CppSymbols.HasFullNamespace(attrClass.ContainingNamespace, "HarmonyLib");
    }

    private static bool IsActiveHarmonyHandlerAttribute(INamedTypeSymbol? attrClass)
    {
        if (attrClass is null || attrClass.TypeKind == TypeKind.Error || attrClass.ContainingType is not null)
        {
            return false;
        }

        return ActiveHarmonyHandlerAttributeNames.Contains(attrClass.MetadataName) &&
               Il2CppSymbols.HasFullNamespace(attrClass.ContainingNamespace, "HarmonyLib");
    }

    private static Location GetAttributeOrSymbolLocation(
        AttributeData attr,
        ISymbol fallbackSymbol,
        CancellationToken cancellationToken)
    {
        return attr.ApplicationSyntaxReference is not null
            ? attr.ApplicationSyntaxReference.GetSyntax(cancellationToken).GetLocation()
            : Il2CppSymbols.GetPrimaryLocation(fallbackSymbol);
    }

    private static string TrimAttributeSuffix(string name)
    {
        const string suffix = "Attribute";
        return name.Length > suffix.Length && name.EndsWith(suffix, StringComparison.Ordinal)
            ? name.Substring(0, name.Length - suffix.Length)
            : name;
    }

    private static string FormatTypeDisplay(ITypeSymbol type)
    {
        return type.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat);
    }

    private static string FormatMethodDisplay(INamedTypeSymbol declaringType, IMethodSymbol method)
    {
        return FormatTypeDisplay(declaringType) + "." + method.Name;
    }
}
