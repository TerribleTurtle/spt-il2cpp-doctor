using System.Collections.Concurrent;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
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
        ClassInjectionCompilationState compilationState)
    {
        compilationState.DerivedBodyFlows[originalMethod] = BuildBodyFlowForBlocks(operationBlocks);

        foreach (var block in operationBlocks)
        {
            foreach (var op in block.DescendantsAndSelf())
            {
                if (op is ILocalFunctionOperation localFunc)
                {
                    compilationState.DerivedBodyFlows[ClassInjectionConstructorHelpers.NormalizeMethodSymbol(localFunc.Symbol)] =
                        BuildBodyFlow(localFunc.Body);
                }
                else if (op is IInvocationOperation inv &&
                         string.Equals(inv.TargetMethod.Name, "DerivedConstructorBody", StringComparison.Ordinal) &&
                         Il2CppSymbols.IsExactType(inv.TargetMethod.ContainingType, "Il2CppInterop.Runtime.Injection", "ClassInjector"))
                {
                    state.MarkHasDerivedConstructorBodyCallToken();
                }
            }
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
        TypeAnalysisState state,
        ClassInjectionCompilationState compilationState)
    {
        var localSptil020Candidates = state.LocalSptil020Candidates;
        var deferOverlapping = compilationState.DeferOverlapping;
        // Upstream SPT0305 checks token presence only (and only per-type), so it is fooled both when a sibling ctor
        // calls DerivedConstructorBody AND when a single ctor has a conditional/early-return DerivedConstructorBody call.
        var upstreamFooledByTokenPresence = state.HasDerivedConstructorBodyCallToken;
        if (localSptil020Candidates.IsEmpty ||
            (deferOverlapping &&
             !upstreamFooledByTokenPresence &&
             !ClassInjectionConstructorHelpers.HasMultipleNonIntPtrConstructors(namedType)))
        {
            return;
        }

        var derivedBodyFlows = compilationState.DerivedBodyFlows;
        var lazyPrivateProbe = compilationState.LazyPrivateProbe;

        var anyOtherCtorSatisfiedLocally = upstreamFooledByTokenPresence;
        var anyOtherCtorDeferred = false;
        if (deferOverlapping && !anyOtherCtorSatisfiedLocally)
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
                compilationState.DeferredSptil020Candidates.Add((namedType, canonicalCtor, RequireSiblingBodyCall: deferOverlapping && !upstreamFooledByTokenPresence));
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

    private readonly struct StatementFlowResult
    {
        public StatementFlowResult(
            BodyFlowNode fallthrough,
            BodyFlowNode? earlyReturn,
            bool alwaysExits,
            BodyFlowNode? breakFlow = null,
            BodyFlowNode? continueFlow = null,
            ImmutableDictionary<ILabelSymbol, BodyFlowNode>? goToFlows = null)
        {
            Fallthrough = fallthrough;
            EarlyReturn = earlyReturn;
            AlwaysExits = alwaysExits;
            BreakFlow = breakFlow;
            ContinueFlow = continueFlow;
            GoToFlows = goToFlows;
        }

        public BodyFlowNode Fallthrough { get; }
        public BodyFlowNode? EarlyReturn { get; }
        public bool AlwaysExits { get; }
        public BodyFlowNode? BreakFlow { get; }
        public BodyFlowNode? ContinueFlow { get; }
        public ImmutableDictionary<ILabelSymbol, BodyFlowNode>? GoToFlows { get; }

        public static readonly StatementFlowResult Empty = new(BodyFlowNode.AlwaysFalse, earlyReturn: null, alwaysExits: false);
        public static readonly StatementFlowResult AlwaysSatisfiedFallthrough = new(BodyFlowNode.AlwaysTrue, earlyReturn: null, alwaysExits: false);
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
        var result = AnalyzeStatementFlow(operation);
        BodyFlowNode flow;
        if (result.AlwaysExits)
        {
            flow = result.EarlyReturn ?? BodyFlowNode.AlwaysFalse;
        }
        else
        {
            flow = result.EarlyReturn is not null
                ? CombineAll(result.Fallthrough, result.EarlyReturn)
                : result.Fallthrough;
        }

        if (result.BreakFlow is not null)
        {
            flow = CombineAll(flow, result.BreakFlow);
        }

        if (result.ContinueFlow is not null)
        {
            flow = CombineAll(flow, result.ContinueFlow);
        }

        if (result.GoToFlows is { Count: > 0 })
        {
            foreach (var kvp in result.GoToFlows)
            {
                flow = CombineAll(flow, kvp.Value);
            }
        }

        return flow;
    }

    private static StatementFlowResult AnalyzeStatementFlow(IOperation? operation)
    {
        switch (operation)
        {
            case null:
            case IAnonymousFunctionOperation:
            case ILocalFunctionOperation:
                return StatementFlowResult.Empty;

            case IConstructorBodyOperation ctorBody:
            {
                var initFlow = BuildBodyFlow(ctorBody.Initializer);
                var bodyResult = ctorBody.BlockBody is not null
                    ? AnalyzeStatementFlow(ctorBody.BlockBody)
                    : AnalyzeStatementFlow(ctorBody.ExpressionBody);
                return PrependGuaranteedFlow(initFlow, bodyResult);
            }

            case IMethodBodyOperation methodBody:
                return methodBody.BlockBody is not null
                    ? AnalyzeStatementFlow(methodBody.BlockBody)
                    : AnalyzeStatementFlow(methodBody.ExpressionBody);

            case IBlockOperation block:
                return AnalyzeStatementSequence(block.Operations);

            case IExpressionStatementOperation exprStmt:
                return AnalyzeStatementFlow(exprStmt.Operation);

            case IThrowOperation:
                return new StatementFlowResult(BodyFlowNode.AlwaysFalse, earlyReturn: null, alwaysExits: true);

            case IReturnOperation returnOp:
                return new StatementFlowResult(
                    BodyFlowNode.AlwaysFalse,
                    earlyReturn: BuildBodyFlow(returnOp.ReturnedValue),
                    alwaysExits: true);

            case IBranchOperation { BranchKind: BranchKind.Break }:
                return new StatementFlowResult(
                    BodyFlowNode.AlwaysFalse,
                    earlyReturn: null,
                    alwaysExits: true,
                    breakFlow: BodyFlowNode.AlwaysFalse);

            case IBranchOperation { BranchKind: BranchKind.Continue }:
                return new StatementFlowResult(
                    BodyFlowNode.AlwaysFalse,
                    earlyReturn: null,
                    alwaysExits: true,
                    continueFlow: BodyFlowNode.AlwaysFalse);

            case IBranchOperation { BranchKind: BranchKind.GoTo } gotoOp:
                if (gotoOp.Syntax is not GotoStatementSyntax { CaseOrDefaultKeyword.RawKind: not 0 } &&
                    gotoOp.Target is { } gotoTarget)
                {
                    var targetMap = ImmutableDictionary
                        .Create<ILabelSymbol, BodyFlowNode>(SymbolEqualityComparer.Default)
                        .Add(gotoTarget, BodyFlowNode.AlwaysFalse);
                    return new StatementFlowResult(
                        BodyFlowNode.AlwaysFalse,
                        earlyReturn: null,
                        alwaysExits: true,
                        goToFlows: targetMap);
                }

                return new StatementFlowResult(
                    BodyFlowNode.AlwaysFalse,
                    earlyReturn: null,
                    alwaysExits: true,
                    breakFlow: BodyFlowNode.AlwaysFalse);

            case IInvocationOperation invocation:
                if (IsDerivedConstructorBodyOnThis(invocation))
                {
                    return StatementFlowResult.AlwaysSatisfiedFallthrough;
                }

                var target = invocation.TargetMethod;
                if (target.MethodKind is MethodKind.Constructor or MethodKind.LocalFunction)
                {
                    return new StatementFlowResult(
                        new BodyFlowNode.CallNode(ClassInjectionConstructorHelpers.NormalizeMethodSymbol(target)),
                        earlyReturn: null,
                        alwaysExits: false);
                }

                if (target.MethodKind == MethodKind.Ordinary &&
                    !target.IsStatic &&
                    IsThisInstanceReference(invocation.Instance) &&
                    (!target.OriginalDefinition.DeclaringSyntaxReferences.IsEmpty || target.PartialImplementationPart is not null))
                {
                    return new StatementFlowResult(
                        new BodyFlowNode.CallNode(ClassInjectionConstructorHelpers.NormalizeMethodSymbol(target)),
                        earlyReturn: null,
                        alwaysExits: false);
                }

                return StatementFlowResult.Empty;

            case IConditionalOperation conditional:
            {
                var trueResult = AnalyzeStatementFlow(conditional.WhenTrue);
                if (conditional.WhenFalse is null)
                {
                    // Single-branch if: fallthrough can skip WhenTrue (so fallthrough flow is AlwaysFalse),
                    // but any early `return`, `break`, `continue`, or `goto` inside WhenTrue MUST still be tracked!
                    return new StatementFlowResult(
                        BodyFlowNode.AlwaysFalse,
                        earlyReturn: trueResult.EarlyReturn,
                        alwaysExits: false,
                        breakFlow: trueResult.BreakFlow,
                        continueFlow: trueResult.ContinueFlow,
                        goToFlows: trueResult.GoToFlows);
                }

                var falseResult = AnalyzeStatementFlow(conditional.WhenFalse);
                var mergedEarlyReturn = MergeOptionalAll(trueResult.EarlyReturn, falseResult.EarlyReturn);
                var mergedBreakFlow = MergeOptionalAll(trueResult.BreakFlow, falseResult.BreakFlow);
                var mergedContinueFlow = MergeOptionalAll(trueResult.ContinueFlow, falseResult.ContinueFlow);
                var mergedGoToFlows = MergeOptionalGoToFlows(trueResult.GoToFlows, falseResult.GoToFlows);

                if (trueResult.AlwaysExits && falseResult.AlwaysExits)
                {
                    return new StatementFlowResult(BodyFlowNode.AlwaysFalse, mergedEarlyReturn, alwaysExits: true, mergedBreakFlow, mergedContinueFlow, mergedGoToFlows);
                }

                if (trueResult.AlwaysExits)
                {
                    return new StatementFlowResult(falseResult.Fallthrough, mergedEarlyReturn, alwaysExits: false, mergedBreakFlow, mergedContinueFlow, mergedGoToFlows);
                }

                if (falseResult.AlwaysExits)
                {
                    return new StatementFlowResult(trueResult.Fallthrough, mergedEarlyReturn, alwaysExits: false, mergedBreakFlow, mergedContinueFlow, mergedGoToFlows);
                }

                return new StatementFlowResult(
                    CombineAll(trueResult.Fallthrough, falseResult.Fallthrough),
                    mergedEarlyReturn,
                    alwaysExits: false,
                    mergedBreakFlow,
                    mergedContinueFlow,
                    mergedGoToFlows);
            }

            case ISwitchOperation switchOp:
            {
                var hasDefault = false;
                var anyCaseExitsToAfterSwitch = false;
                BodyFlowNode? mergedEarlyReturn = null;
                BodyFlowNode? mergedContinueFlow = null;
                ImmutableDictionary<ILabelSymbol, BodyFlowNode>? mergedGoToFlows = null;
                var requiredArms = ImmutableArray.CreateBuilder<BodyFlowNode>(switchOp.Cases.Length);
                var allAfterSwitchArmsSatisfied = true;

                foreach (var switchCase in switchOp.Cases)
                {
                    foreach (var clause in switchCase.Clauses)
                    {
                        if (clause is IDefaultCaseClauseOperation)
                        {
                            hasDefault = true;
                        }
                    }

                    var caseResult = AnalyzeStatementSequence(switchCase.Body);
                    mergedEarlyReturn = MergeOptionalAll(mergedEarlyReturn, caseResult.EarlyReturn);
                    mergedContinueFlow = MergeOptionalAll(mergedContinueFlow, caseResult.ContinueFlow);
                    mergedGoToFlows = MergeOptionalGoToFlows(mergedGoToFlows, caseResult.GoToFlows);

                    // ISwitchOperation consumes BreakFlow (break exits the switch) while propagating ContinueFlow to enclosing loops.
                    var caseAfterSwitch = MergeOptionalAll(
                        caseResult.AlwaysExits ? null : caseResult.Fallthrough,
                        caseResult.BreakFlow);
                    if (caseAfterSwitch is null)
                    {
                        continue;
                    }

                    anyCaseExitsToAfterSwitch = true;
                    if (ReferenceEquals(caseAfterSwitch, BodyFlowNode.AlwaysFalse))
                    {
                        allAfterSwitchArmsSatisfied = false;
                    }
                    else
                    {
                        requiredArms.Add(caseAfterSwitch);
                    }
                }

                if (hasDefault && !anyCaseExitsToAfterSwitch)
                {
                    return new StatementFlowResult(BodyFlowNode.AlwaysFalse, mergedEarlyReturn, alwaysExits: true, breakFlow: null, mergedContinueFlow, mergedGoToFlows);
                }

                var switchFallthrough = hasDefault && allAfterSwitchArmsSatisfied && requiredArms.Count > 0
                    ? SimplifyAll(requiredArms)
                    : BodyFlowNode.AlwaysFalse;

                return new StatementFlowResult(switchFallthrough, mergedEarlyReturn, alwaysExits: false, breakFlow: null, mergedContinueFlow, mergedGoToFlows);
            }

            case ITryOperation tryOp:
            {
                var bodyResult = AnalyzeStatementFlow(tryOp.Body);
                var finallyResult = AnalyzeStatementFlow(tryOp.Finally);

                // A finally block runs on normal completion, caught fallthrough, and early returns/breaks/continues/gotos.
                var preFinallyFallthroughArms = ImmutableArray.CreateBuilder<BodyFlowNode>();
                if (!bodyResult.AlwaysExits)
                {
                    preFinallyFallthroughArms.Add(bodyResult.Fallthrough);
                }

                BodyFlowNode? combinedEarlyReturn = finallyResult.EarlyReturn;
                if (bodyResult.EarlyReturn is not null)
                {
                    var bodyReturnAfterFinally = CombineAny(bodyResult.EarlyReturn, finallyResult.Fallthrough);
                    combinedEarlyReturn = MergeOptionalAll(combinedEarlyReturn, bodyReturnAfterFinally);
                }

                BodyFlowNode? combinedBreakFlow = finallyResult.BreakFlow;
                if (bodyResult.BreakFlow is not null)
                {
                    var bodyBreakAfterFinally = CombineAny(bodyResult.BreakFlow, finallyResult.Fallthrough);
                    combinedBreakFlow = MergeOptionalAll(combinedBreakFlow, bodyBreakAfterFinally);
                }

                BodyFlowNode? combinedContinueFlow = finallyResult.ContinueFlow;
                if (bodyResult.ContinueFlow is not null)
                {
                    var bodyContinueAfterFinally = CombineAny(bodyResult.ContinueFlow, finallyResult.Fallthrough);
                    combinedContinueFlow = MergeOptionalAll(combinedContinueFlow, bodyContinueAfterFinally);
                }

                var combinedGoToFlows = MergeOptionalGoToFlows(
                    finallyResult.GoToFlows,
                    ApplyGuaranteedFlowToGoToFlows(bodyResult.GoToFlows, finallyResult.Fallthrough));

                var allCatchesAlwaysExit = true;
                foreach (var catchClause in tryOp.Catches)
                {
                    var catchResult = AnalyzeStatementFlow(catchClause.Handler);
                    if (!catchResult.AlwaysExits)
                    {
                        allCatchesAlwaysExit = false;
                        preFinallyFallthroughArms.Add(catchResult.Fallthrough);
                    }

                    if (catchResult.EarlyReturn is not null)
                    {
                        var catchReturnAfterFinally = CombineAny(catchResult.EarlyReturn, finallyResult.Fallthrough);
                        combinedEarlyReturn = MergeOptionalAll(combinedEarlyReturn, catchReturnAfterFinally);
                    }

                    if (catchResult.BreakFlow is not null)
                    {
                        var catchBreakAfterFinally = CombineAny(catchResult.BreakFlow, finallyResult.Fallthrough);
                        combinedBreakFlow = MergeOptionalAll(combinedBreakFlow, catchBreakAfterFinally);
                    }

                    if (catchResult.ContinueFlow is not null)
                    {
                        var catchContinueAfterFinally = CombineAny(catchResult.ContinueFlow, finallyResult.Fallthrough);
                        combinedContinueFlow = MergeOptionalAll(combinedContinueFlow, catchContinueAfterFinally);
                    }

                    combinedGoToFlows = MergeOptionalGoToFlows(
                        combinedGoToFlows,
                        ApplyGuaranteedFlowToGoToFlows(catchResult.GoToFlows, finallyResult.Fallthrough));
                }

                var preFinallyFallthrough = preFinallyFallthroughArms.Count > 0
                    ? SimplifyAll(preFinallyFallthroughArms)
                    : BodyFlowNode.AlwaysFalse;
                var combinedFallthrough = CombineAny(preFinallyFallthrough, finallyResult.Fallthrough);
                var alwaysExits = finallyResult.AlwaysExits || (bodyResult.AlwaysExits && allCatchesAlwaysExit);
                return new StatementFlowResult(combinedFallthrough, combinedEarlyReturn, alwaysExits, combinedBreakFlow, combinedContinueFlow, combinedGoToFlows);
            }

            case IUsingOperation usingOp:
                return AnalyzeStatementFlow(usingOp.Body);

            case ILockOperation lockOp:
                return AnalyzeStatementFlow(lockOp.Body);

            case ILabeledOperation labeledOp:
                return AnalyzeStatementFlow(labeledOp.Operation);

            case IWhileLoopOperation { ConditionIsTop: false } doWhileLoop:
            {
                var bodyResult = AnalyzeStatementFlow(doWhileLoop.Body);
                // Both `break` and `continue` (when the post-condition evaluates false) can exit a do-while loop.
                var loopExitFlow = MergeOptionalAll(bodyResult.BreakFlow, bodyResult.ContinueFlow);
                var loopFallthrough = MergeOptionalAll(
                    bodyResult.AlwaysExits ? null : bodyResult.Fallthrough,
                    loopExitFlow);
                return new StatementFlowResult(
                    loopFallthrough ?? BodyFlowNode.AlwaysFalse,
                    bodyResult.EarlyReturn,
                    alwaysExits: bodyResult.AlwaysExits && loopExitFlow is null,
                    breakFlow: null,
                    continueFlow: null,
                    goToFlows: bodyResult.GoToFlows);
            }

            case ILoopOperation loopOp:
            {
                // Top-tested loops may execute 0 times (fallthrough is AlwaysFalse),
                // but an early `return` or outward `goto` inside the loop body still exits the loop.
                var bodyResult = AnalyzeStatementFlow(loopOp.Body);
                return new StatementFlowResult(
                    BodyFlowNode.AlwaysFalse,
                    bodyResult.EarlyReturn,
                    alwaysExits: false,
                    breakFlow: null,
                    continueFlow: null,
                    goToFlows: bodyResult.GoToFlows);
            }

            default:
                return StatementFlowResult.Empty;
        }
    }

    private static StatementFlowResult AnalyzeStatementSequence(ImmutableArray<IOperation> statements)
    {
        var reachable = true;
        var fallthrough = BodyFlowNode.AlwaysFalse;
        BodyFlowNode? earlyReturn = null;
        BodyFlowNode? breakFlow = null;
        BodyFlowNode? continueFlow = null;
        Dictionary<ILabelSymbol, BodyFlowNode>? goToFlows = null;

        foreach (var stmt in statements)
        {
            var currentStmt = stmt;
            while (currentStmt is ILabeledOperation labeled)
            {
                if (goToFlows is not null && goToFlows.TryGetValue(labeled.Label, out var jumpedFlow))
                {
                    goToFlows.Remove(labeled.Label);
                    fallthrough = reachable
                        ? CombineAll(fallthrough, jumpedFlow)
                        : jumpedFlow;
                    reachable = true;
                }

                currentStmt = labeled.Operation;
            }

            if (currentStmt is null || !reachable)
            {
                continue;
            }

            var stmtResult = AnalyzeStatementFlow(currentStmt);
            if (stmtResult.EarlyReturn is not null)
            {
                var returnPathFlow = CombineAny(fallthrough, stmtResult.EarlyReturn);
                earlyReturn = MergeOptionalAll(earlyReturn, returnPathFlow);
            }

            if (stmtResult.BreakFlow is not null)
            {
                var breakPathFlow = CombineAny(fallthrough, stmtResult.BreakFlow);
                breakFlow = MergeOptionalAll(breakFlow, breakPathFlow);
            }

            if (stmtResult.ContinueFlow is not null)
            {
                var continuePathFlow = CombineAny(fallthrough, stmtResult.ContinueFlow);
                continueFlow = MergeOptionalAll(continueFlow, continuePathFlow);
            }

            if (stmtResult.GoToFlows is { Count: > 0 })
            {
                goToFlows ??= new Dictionary<ILabelSymbol, BodyFlowNode>(SymbolEqualityComparer.Default);
                foreach (var kvp in stmtResult.GoToFlows)
                {
                    var jumpPathFlow = CombineAny(fallthrough, kvp.Value);
                    goToFlows[kvp.Key] = goToFlows.TryGetValue(kvp.Key, out var existingFlow)
                        ? CombineAll(existingFlow, jumpPathFlow)
                        : jumpPathFlow;
                }
            }

            if (stmtResult.AlwaysExits)
            {
                reachable = false;
                fallthrough = BodyFlowNode.AlwaysFalse;
            }
            else
            {
                fallthrough = CombineAny(fallthrough, stmtResult.Fallthrough);
            }
        }

        var immutableGoTos = goToFlows is { Count: > 0 }
            ? goToFlows.ToImmutableDictionary(SymbolEqualityComparer.Default)
            : null;
        return new StatementFlowResult(
            reachable ? fallthrough : BodyFlowNode.AlwaysFalse,
            earlyReturn,
            alwaysExits: !reachable,
            breakFlow,
            continueFlow,
            immutableGoTos);
    }

    private static StatementFlowResult PrependGuaranteedFlow(BodyFlowNode prefixFlow, StatementFlowResult suffix)
    {
        if (ReferenceEquals(prefixFlow, BodyFlowNode.AlwaysTrue))
        {
            return new StatementFlowResult(
                suffix.AlwaysExits ? BodyFlowNode.AlwaysFalse : BodyFlowNode.AlwaysTrue,
                suffix.EarlyReturn is not null ? BodyFlowNode.AlwaysTrue : null,
                suffix.AlwaysExits,
                suffix.BreakFlow is not null ? BodyFlowNode.AlwaysTrue : null,
                suffix.ContinueFlow is not null ? BodyFlowNode.AlwaysTrue : null,
                ApplyGuaranteedFlowToGoToFlows(suffix.GoToFlows, BodyFlowNode.AlwaysTrue));
        }

        if (ReferenceEquals(prefixFlow, BodyFlowNode.AlwaysFalse))
        {
            return suffix;
        }

        return new StatementFlowResult(
            CombineAny(prefixFlow, suffix.Fallthrough),
            suffix.EarlyReturn is not null ? CombineAny(prefixFlow, suffix.EarlyReturn) : null,
            suffix.AlwaysExits,
            suffix.BreakFlow is not null ? CombineAny(prefixFlow, suffix.BreakFlow) : null,
            suffix.ContinueFlow is not null ? CombineAny(prefixFlow, suffix.ContinueFlow) : null,
            ApplyGuaranteedFlowToGoToFlows(suffix.GoToFlows, prefixFlow));
    }

    private static ImmutableDictionary<ILabelSymbol, BodyFlowNode>? MergeOptionalGoToFlows(
        ImmutableDictionary<ILabelSymbol, BodyFlowNode>? first,
        ImmutableDictionary<ILabelSymbol, BodyFlowNode>? second)
    {
        if (first is null || first.Count == 0)
        {
            return second is { Count: > 0 } ? second : null;
        }

        if (second is null || second.Count == 0)
        {
            return first;
        }

        var builder = first.ToBuilder();
        foreach (var kvp in second)
        {
            builder[kvp.Key] = builder.TryGetValue(kvp.Key, out var existing)
                ? CombineAll(existing, kvp.Value)
                : kvp.Value;
        }

        return builder.ToImmutable();
    }

    private static ImmutableDictionary<ILabelSymbol, BodyFlowNode>? ApplyGuaranteedFlowToGoToFlows(
        ImmutableDictionary<ILabelSymbol, BodyFlowNode>? goToFlows,
        BodyFlowNode guaranteedFlow)
    {
        if (goToFlows is null || goToFlows.Count == 0)
        {
            return null;
        }

        if (ReferenceEquals(guaranteedFlow, BodyFlowNode.AlwaysFalse))
        {
            return goToFlows;
        }

        var builder = ImmutableDictionary.CreateBuilder<ILabelSymbol, BodyFlowNode>(SymbolEqualityComparer.Default);
        foreach (var kvp in goToFlows)
        {
            builder[kvp.Key] = ReferenceEquals(guaranteedFlow, BodyFlowNode.AlwaysTrue)
                ? BodyFlowNode.AlwaysTrue
                : CombineAny(kvp.Value, guaranteedFlow);
        }

        return builder.ToImmutable();
    }

    private static BodyFlowNode? MergeOptionalAll(BodyFlowNode? first, BodyFlowNode? second)
    {
        if (first is null)
        {
            return second;
        }

        if (second is null)
        {
            return first;
        }

        return CombineAll(first, second);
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
}
