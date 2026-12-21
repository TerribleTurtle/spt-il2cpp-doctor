using System.Collections.Concurrent;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Operations;

namespace SptIl2CppDoctor.Analyzers;

internal static class DerivedConstructorBodyFlowAnalyzer
{
    internal abstract class BodyFlowNode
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

    private enum LocalBodyFlowOutcome
    {
        False = 0,
        True = 1,
        NeedsCrossTypeResolution = 2,
    }

    internal static void RecordMethodBodyFlows(
        INamedTypeSymbol namedType,
        IMethodSymbol method,
        IMethodSymbol originalMethod,
        ImmutableArray<IOperation> operationBlocks,
        TypeAnalysisState state,
        ClassInjectionCompilationState compilationState,
        bool trackBodyFlows)
    {
        compilationState.DerivedBodyFlows[originalMethod] = BuildBodyFlowForBlocks(operationBlocks);

        foreach (var block in operationBlocks)
        {
            foreach (var localFunc in block.Descendants().OfType<ILocalFunctionOperation>())
            {
                compilationState.DerivedBodyFlows[ClassInjectionConstructorHelpers.NormalizeMethodSymbol(localFunc.Symbol)] =
                    BuildBodyFlow(localFunc.Body);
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
            !ClassInjectionConstructorHelpers.IsSingleIntPtrParameterConstructor(method))
        {
            var initializer = ClassInjectionConstructorHelpers.FindConstructorInitializerInvocation(operationBlocks);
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
                var rawInitializer = ClassInjectionConstructorHelpers.FindConstructorBodyInitializerOperation(operationBlocks);
                if (rawInitializer is not null &&
                    !rawInitializer.IsImplicit &&
                    ClassInjectionConstructorHelpers.ContainsDerivedConstructorPointerCall(rawInitializer))
                {
                    state.LocalSptil020Candidates.Add(originalMethod);
                }
            }
        }
    }

    internal static void AnalyzeLocalSptil020Candidates(
        Action<Diagnostic> reportDiagnostic,
        Compilation compilation,
        INamedTypeSymbol namedType,
        ConcurrentBag<IMethodSymbol> localSptil020Candidates,
        ClassInjectionCompilationState compilationState)
    {
        var deferOverlapping = compilationState.DeferOverlapping;
        if (localSptil020Candidates.IsEmpty ||
            (deferOverlapping && !ClassInjectionConstructorHelpers.HasMultipleNonIntPtrConstructors(namedType)))
        {
            return;
        }

        var derivedBodyFlows = compilationState.DerivedBodyFlows;
        var lazyPrivateProbe = compilationState.LazyPrivateProbe;

        var anyOtherCtorSatisfiedLocally = false;
        var anyOtherCtorDeferred = false;
        if (deferOverlapping)
        {
            foreach (var ctor in namedType.InstanceConstructors)
            {
                if (ctor.IsImplicitlyDeclared || ClassInjectionConstructorHelpers.IsSingleIntPtrParameterConstructor(ctor))
                {
                    continue;
                }

                var siblingStack = new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default);
                var siblingOutcome = EvaluateBodyFlowCallLocally(
                    ClassInjectionConstructorHelpers.NormalizeMethodSymbol(ctor),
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
            var canonicalCtor = ClassInjectionConstructorHelpers.NormalizeMethodSymbol(ctor);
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
                    compilationState.DeferredSptil020Candidates.Add((namedType, canonicalCtor, RequireSiblingBodyCall: true));
                }
                else
                {
                    reportDiagnostic(
                        Diagnostic.Create(
                            DiagnosticDescriptors.Sptil020MissingDerivedConstructorBody,
                            ClassInjectionConstructorHelpers.GetConstructorPrimaryLocation(canonicalCtor),
                            ClassInjectionConstructorHelpers.FormatConstructorSignature(namedType, canonicalCtor),
                            namedType.Name));
                }
            }
            else if (outcome == LocalBodyFlowOutcome.NeedsCrossTypeResolution)
            {
                compilationState.DeferredSptil020Candidates.Add((namedType, canonicalCtor, RequireSiblingBodyCall: deferOverlapping));
            }
        }
    }

    internal static void EvaluateDeferredCandidate(
        Action<Diagnostic> reportDiagnostic,
        Compilation compilation,
        INamedTypeSymbol containingType,
        IMethodSymbol ctor,
        bool requireSiblingBodyCall,
        ClassInjectionCompilationState compilationState)
    {
        var canonicalCtor = ClassInjectionConstructorHelpers.NormalizeMethodSymbol(ctor);
        if (requireSiblingBodyCall &&
            !HasOtherConstructorCallingDerivedConstructorBody(
                containingType,
                canonicalCtor,
                compilationState.DerivedBodyFlows,
                compilation,
                compilationState.LazyPrivateProbe))
        {
            return;
        }

        var activeStack = new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default);
        if (!EvaluateBodyFlowCall(
                canonicalCtor,
                compilationState.DerivedBodyFlows,
                compilation,
                compilationState.LazyPrivateProbe,
                activeStack))
        {
            reportDiagnostic(
                Diagnostic.Create(
                    DiagnosticDescriptors.Sptil020MissingDerivedConstructorBody,
                    ClassInjectionConstructorHelpers.GetConstructorPrimaryLocation(ctor),
                    ClassInjectionConstructorHelpers.FormatConstructorSignature(containingType, ctor),
                    containingType.Name));
        }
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

            if (ClassInjectionConstructorHelpers.ContainsDerivedConstructorPointerCall(argument.Value))
            {
                return true;
            }
        }

        return false;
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
                    return new BodyFlowNode.CallNode(ClassInjectionConstructorHelpers.NormalizeMethodSymbol(target));
                }

                if (target.MethodKind == MethodKind.Ordinary &&
                    !target.IsStatic &&
                    IsThisInstanceReference(invocation.Instance) &&
                    (!target.OriginalDefinition.DeclaringSyntaxReferences.IsEmpty || target.PartialImplementationPart is not null))
                {
                    return new BodyFlowNode.CallNode(ClassInjectionConstructorHelpers.NormalizeMethodSymbol(target));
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

    private static bool HasOtherConstructorCallingDerivedConstructorBody(
        INamedTypeSymbol containingType,
        IMethodSymbol excludedCtor,
        ConcurrentDictionary<IMethodSymbol, BodyFlowNode> derivedBodyFlows,
        Compilation compilation,
        Lazy<CSharpCompilation> lazyPrivateProbe)
    {
        foreach (var ctor in containingType.InstanceConstructors)
        {
            if (ctor.IsImplicitlyDeclared || ClassInjectionConstructorHelpers.IsSingleIntPtrParameterConstructor(ctor))
            {
                continue;
            }

            var canonical = ClassInjectionConstructorHelpers.NormalizeMethodSymbol(ctor);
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
        var original = ClassInjectionConstructorHelpers.NormalizeMethodSymbol(method);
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
               !ClassInjectionConstructorHelpers.IsSingleIntPtrParameterConstructor(original) &&
               !Il2CppSymbols.IsIl2CppGeneratedWrapper(owner, compilation, lazyPrivateProbe.Value);
    }

    private static bool EvaluateBodyFlowCall(
        IMethodSymbol method,
        ConcurrentDictionary<IMethodSymbol, BodyFlowNode> derivedBodyFlows,
        Compilation compilation,
        Lazy<CSharpCompilation> lazyPrivateProbe,
        HashSet<IMethodSymbol> activeStack)
    {
        var original = ClassInjectionConstructorHelpers.NormalizeMethodSymbol(method);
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
}
