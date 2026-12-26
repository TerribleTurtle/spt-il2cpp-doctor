using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace SptIl2CppDoctor.Analyzers;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class Il2CppValueTypeMutationAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(DiagnosticDescriptors.Sptil015UnclonedValueTypeMutation);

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

            compilationContext.RegisterOperationBlockAction(AnalyzeOperationBlocks);
        });
    }

    private static void AnalyzeOperationBlocks(OperationBlockAnalysisContext context)
    {
        if (context.OwningSymbol.IsImplicitlyDeclared)
        {
            return;
        }

        var state = new FlowState();
        var reportedSymbols = new ReportTracker();
        var branchStates = new BranchStateTracker();

        foreach (var block in context.OperationBlocks)
        {
            WalkOperation(block, context, state, reportedSymbols, branchStates);
        }
    }

    private static void WalkOperation(
        IOperation? operation,
        OperationBlockAnalysisContext context,
        FlowState state,
        ReportTracker reportedSymbols,
        BranchStateTracker branchStates)
    {
        if (operation is null)
        {
            return;
        }

        context.CancellationToken.ThrowIfCancellationRequested();

        switch (operation)
        {
            case IAnonymousFunctionOperation anonymousFn:
                WalkOperation(anonymousFn.Body, context, state.Clone(), reportedSymbols, new BranchStateTracker());
                return;

            case ILocalFunctionOperation localFn:
                WalkOperation(localFn.Body, context, state.Clone(), reportedSymbols, new BranchStateTracker());
                return;

            case IVariableDeclaratorOperation declarator:
                HandleVariableDeclarator(declarator, context, state, reportedSymbols, branchStates);
                return;

            case ISimpleAssignmentOperation simpleAssign:
                HandleAssignment(simpleAssign, simpleAssign.Target, simpleAssign.Value, isCompound: false, simpleAssign.Syntax.GetLocation(), context, state, reportedSymbols, branchStates);
                return;

            case ICompoundAssignmentOperation compoundAssign:
                HandleAssignment(assignmentOp: null, compoundAssign.Target, compoundAssign.Value, isCompound: true, compoundAssign.Syntax.GetLocation(), context, state, reportedSymbols, branchStates);
                return;

            case ICoalesceAssignmentOperation coalesceAssign:
                HandleCoalesceAssignment(coalesceAssign, context, state, reportedSymbols, branchStates);
                return;

            case IIncrementOrDecrementOperation incOrDec:
                WalkOperation(incOrDec.Target, context, state, reportedSymbols, branchStates);
                if (TryGetMutatedWrapperRoot(incOrDec.Target, out var incRoot, out var incMember))
                {
                    CheckAndReportMutation(context, state, reportedSymbols, incRoot, incMember, incOrDec.Syntax.GetLocation());
                }
                else
                {
                    CheckAndReportFreshBoxDirectMutation(context, reportedSymbols, incOrDec.Target, incOrDec.Syntax.GetLocation());
                }
                return;

            case IInvocationOperation invocation:
                HandleInvocation(invocation, context, state, reportedSymbols, branchStates);
                return;

            case IConditionalOperation conditional:
                HandleConditional(conditional, context, state, reportedSymbols, branchStates);
                return;

            case ISwitchOperation switchOp:
                HandleSwitch(switchOp, context, state, reportedSymbols, branchStates);
                return;

            case ISwitchExpressionOperation switchExpr:
                HandleSwitchExpression(switchExpr, context, state, reportedSymbols, branchStates);
                return;

            case IWhileLoopOperation whileLoop:
                HandleWhileLoop(whileLoop, context, state, reportedSymbols, branchStates);
                return;

            case IForLoopOperation forLoop:
                HandleForLoop(forLoop, context, state, reportedSymbols, branchStates);
                return;

            case IForEachLoopOperation forEachLoop:
                HandleForEachLoop(forEachLoop, context, state, reportedSymbols, branchStates);
                return;

            case ITryOperation tryOp:
                HandleTry(tryOp, context, state, reportedSymbols, branchStates);
                return;

            case IBranchOperation branchOp:
                if (branchOp.Target is { } branchTarget)
                {
                    branchStates.Record(branchTarget, state);
                }
                return;

            case ILabeledOperation labeledOp:
                if (branchStates.TryTake(labeledOp.Label, out var jumpedState))
                {
                    state.MergeFrom(jumpedState);
                }
                WalkOperation(labeledOp.Operation, context, state, reportedSymbols, branchStates);
                return;
        }

        foreach (var child in operation.ChildOperations)
        {
            WalkOperation(child, context, state, reportedSymbols, branchStates);
        }
    }

    private static void HandleVariableDeclarator(
        IVariableDeclaratorOperation declarator,
        OperationBlockAnalysisContext context,
        FlowState state,
        ReportTracker reportedSymbols,
        BranchStateTracker branchStates)
    {
        var initializerValue = declarator.Initializer?.Value;
        if (initializerValue is not null)
        {
            WalkOperation(initializerValue, context, state, reportedSymbols, branchStates);
        }

        var local = declarator.Symbol;
        if (local.IsRef || !Il2CppSymbols.IsNonBlittableIl2CppStructWrapper(local.Type))
        {
            return;
        }

        if (initializerValue is not null &&
            TryClassifyAliasedSource(initializerValue, context.Compilation, state, out var peerSymbol, out var sourceLabel, out var externalShared))
        {
            if (peerSymbol is not null &&
                state.IsLazyAllocatedBuffer(peerSymbol) &&
                IsPureInPlaceBufferShorthand(context.OperationBlocks, declarator, local, peerSymbol))
            {
                state.SetFresh(local);
                return;
            }

            var resolvedSourceOp = ResolveEffectiveSourceOperation(initializerValue, state);
            var aliasInfo = new AliasInfo(local.Name, sourceLabel, local.Type, peerSymbol, externalShared, resolvedSourceOp);
            if (TryRegisterStraightLineCopyMutateWriteBack(declarator, local, initializerValue, aliasInfo, state))
            {
                state.SetFresh(local);
                return;
            }

            state.SetAliased(local, aliasInfo);
        }
        else
        {
            state.SetFresh(local);
        }
    }

    private static void HandleAssignment(
        ISimpleAssignmentOperation? assignmentOp,
        IOperation target,
        IOperation value,
        bool isCompound,
        Location location,
        OperationBlockAnalysisContext context,
        FlowState state,
        ReportTracker reportedSymbols,
        BranchStateTracker branchStates)
    {
        if (!isCompound &&
            assignmentOp is not null &&
            state.TryConsumePendingWriteBack(assignmentOp, out var writtenBackLocal, out var postWriteBackAlias))
        {
            WalkOperation(value, context, state, reportedSymbols, branchStates);
            WalkOperation(target, context, state, reportedSymbols, branchStates);
            state.SetAliased(writtenBackLocal, postWriteBackAlias);
            return;
        }

        WalkOperation(value, context, state, reportedSymbols, branchStates);

        if (!isCompound && assignmentOp is { IsRef: true })
        {
            if (TryGetTrackedVariableSlot(target, out var refSlot, out _, out _))
            {
                state.DetachPeersReferencing(refSlot);
                state.DetachPendingWriteBacksFor(refSlot);
                state.ClearSlot(refSlot);
            }

            return;
        }

        if (!isCompound && TryGetTrackedVariableSlot(target, out var slotSymbol, out var slotName, out var slotType))
        {
            if (target is IFieldReferenceOperation { Instance: not null } fieldTarget)
            {
                WalkOperation(fieldTarget.Instance, context, state, reportedSymbols, branchStates);
            }

            state.DetachPeersReferencing(slotSymbol);
            state.DetachPendingWriteBacksFor(slotSymbol);

            if (TryClassifyAliasedSource(value, context.Compilation, state, out var peerSymbol, out var sourceLabel, out var externalShared))
            {
                var resolvedSourceOp = ResolveEffectiveSourceOperation(value, state);
                var aliasInfo = new AliasInfo(slotName, sourceLabel, slotType, peerSymbol, externalShared, resolvedSourceOp);
                if (assignmentOp is not null &&
                    slotSymbol is ILocalSymbol { IsRef: false } assignedLocal &&
                    TryRegisterStraightLineCopyMutateWriteBack(assignmentOp, assignedLocal, value, aliasInfo, state))
                {
                    state.SetFresh(slotSymbol);
                    return;
                }

                state.SetAliased(slotSymbol, aliasInfo);
            }
            else
            {
                state.SetFresh(slotSymbol);
            }

            return;
        }

        WalkOperation(target, context, state, reportedSymbols, branchStates);

        if (TryGetMutatedWrapperRoot(target, out var mutatedRoot, out var memberName))
        {
            CheckAndReportMutation(context, state, reportedSymbols, mutatedRoot, memberName, location);
        }
        else
        {
            CheckAndReportFreshBoxDirectMutation(context, reportedSymbols, target, location);
        }
    }

    private static void HandleCoalesceAssignment(
        ICoalesceAssignmentOperation coalesceAssign,
        OperationBlockAnalysisContext context,
        FlowState state,
        ReportTracker reportedSymbols,
        BranchStateTracker branchStates)
    {
        WalkOperation(coalesceAssign.Value, context, state, reportedSymbols, branchStates);

        if (TryGetTrackedVariableSlot(coalesceAssign.Target, out var slotSymbol, out _, out _))
        {
            if (coalesceAssign.Target is IFieldReferenceOperation { Instance: not null } fieldTarget)
            {
                WalkOperation(fieldTarget.Instance, context, state, reportedSymbols, branchStates);
            }

            if (UnwrapWrapperConversions(coalesceAssign.Value) is IObjectCreationOperation)
            {
                state.MarkLazyAllocatedBuffer(slotSymbol);
            }

            return;
        }

        WalkOperation(coalesceAssign.Target, context, state, reportedSymbols, branchStates);
        if (TryGetMutatedWrapperRoot(coalesceAssign.Target, out var mutatedRoot, out var memberName))
        {
            CheckAndReportMutation(context, state, reportedSymbols, mutatedRoot, memberName, coalesceAssign.Syntax.GetLocation());
        }
        else
        {
            CheckAndReportFreshBoxDirectMutation(context, reportedSymbols, coalesceAssign.Target, coalesceAssign.Syntax.GetLocation());
        }
    }

    private static void HandleInvocation(
        IInvocationOperation invocation,
        OperationBlockAnalysisContext context,
        FlowState state,
        ReportTracker reportedSymbols,
        BranchStateTracker branchStates)
    {
        WalkOperation(invocation.Instance, context, state, reportedSymbols, branchStates);

        foreach (var argument in invocation.Arguments)
        {
            var refKind = argument.Parameter?.RefKind ?? RefKind.None;
            if (refKind == RefKind.Out &&
                TryGetTrackedVariableSlot(argument.Value, out var outSlot, out _, out _))
            {
                state.DetachPeersReferencing(outSlot);
                state.SetFresh(outSlot);
                continue;
            }

            WalkOperation(argument.Value, context, state, reportedSymbols, branchStates);

            if (refKind is RefKind.Ref or RefKind.Out)
            {
                if (TryGetMutatedWrapperRoot(argument.Value, out var refMutatedRoot, out var refMemberName))
                {
                    CheckAndReportMutation(context, state, reportedSymbols, refMutatedRoot, refMemberName, argument.Syntax.GetLocation());
                }
                else
                {
                    CheckAndReportFreshBoxDirectMutation(context, reportedSymbols, argument.Value, argument.Syntax.GetLocation());
                }
            }
        }

        if (invocation.TargetMethod.MethodKind == MethodKind.PropertySet &&
            invocation.Instance is not null)
        {
            var propName = invocation.TargetMethod.AssociatedSymbol?.Name ?? invocation.TargetMethod.Name;
            if (TryGetWrapperRootSymbol(invocation.Instance, out var setterRoot))
            {
                CheckAndReportMutation(context, state, reportedSymbols, setterRoot, propName, invocation.Syntax.GetLocation());
            }
            else
            {
                CheckAndReportFreshBoxDirectReceiver(context, reportedSymbols, invocation.Instance, propName, invocation.Syntax.GetLocation());
            }
        }
    }

    private static void HandleConditional(
        IConditionalOperation conditional,
        OperationBlockAnalysisContext context,
        FlowState state,
        ReportTracker reportedSymbols,
        BranchStateTracker branchStates)
    {
        WalkOperation(conditional.Condition, context, state, reportedSymbols, branchStates);

        var trueState = state.Clone();
        var falseState = state.Clone();

        WalkOperation(conditional.WhenTrue, context, trueState, reportedSymbols, branchStates);
        if (conditional.WhenFalse is not null)
        {
            WalkOperation(conditional.WhenFalse, context, falseState, reportedSymbols, branchStates);
        }

        var trueExits = EndsWithDefiniteJump(conditional.WhenTrue);
        var falseExits = conditional.WhenFalse is not null && EndsWithDefiniteJump(conditional.WhenFalse);

        if (trueExits && falseExits)
        {
            return;
        }

        if (trueExits)
        {
            state.ReplaceWith(falseState);
        }
        else if (falseExits)
        {
            state.ReplaceWith(trueState);
        }
        else
        {
            trueState.MergeFrom(falseState);
            state.ReplaceWith(trueState);
        }
    }

    private static void HandleSwitch(
        ISwitchOperation switchOp,
        OperationBlockAnalysisContext context,
        FlowState state,
        ReportTracker reportedSymbols,
        BranchStateTracker branchStates)
    {
        WalkOperation(switchOp.Value, context, state, reportedSymbols, branchStates);

        var entryState = state.Clone();
        FlowState? merged = null;
        var hasDefaultCase = false;

        foreach (var switchCase in switchOp.Cases)
        {
            foreach (var clause in switchCase.Clauses)
            {
                if (clause.CaseKind == CaseKind.Default)
                {
                    hasDefaultCase = true;
                }
            }

            var caseState = entryState.Clone();
            foreach (var bodyOp in switchCase.Body)
            {
                WalkOperation(bodyOp, context, caseState, reportedSymbols, branchStates);
            }

            if (!CaseExitsWithoutReachingSwitchEnd(switchCase.Body, switchOp.ExitLabel))
            {
                if (merged is null)
                {
                    merged = caseState;
                }
                else
                {
                    merged.MergeFrom(caseState);
                }
            }
        }

        if (branchStates.TryTake(switchOp.ExitLabel, out var switchBreakState))
        {
            if (merged is null)
            {
                merged = switchBreakState;
            }
            else
            {
                merged.MergeFrom(switchBreakState);
            }
        }

        if (!hasDefaultCase)
        {
            if (merged is null)
            {
                merged = entryState;
            }
            else
            {
                merged.MergeFrom(entryState);
            }
        }

        if (merged is not null)
        {
            state.ReplaceWith(merged);
        }
    }

    private static void HandleSwitchExpression(
        ISwitchExpressionOperation switchExpr,
        OperationBlockAnalysisContext context,
        FlowState state,
        ReportTracker reportedSymbols,
        BranchStateTracker branchStates)
    {
        WalkOperation(switchExpr.Value, context, state, reportedSymbols, branchStates);

        var entryState = state.Clone();
        FlowState? merged = null;

        foreach (var arm in switchExpr.Arms)
        {
            var armState = entryState.Clone();
            WalkOperation(arm.Pattern, context, armState, reportedSymbols, branchStates);
            if (arm.Guard is not null)
            {
                WalkOperation(arm.Guard, context, armState, reportedSymbols, branchStates);
            }

            WalkOperation(arm.Value, context, armState, reportedSymbols, branchStates);

            if (!IsDefiniteThrowExpression(arm.Value))
            {
                if (merged is null)
                {
                    merged = armState;
                }
                else
                {
                    merged.MergeFrom(armState);
                }
            }
        }

        if (merged is not null)
        {
            state.ReplaceWith(merged);
        }
    }

    private static void HandleWhileLoop(
        IWhileLoopOperation whileLoop,
        OperationBlockAnalysisContext context,
        FlowState state,
        ReportTracker reportedSymbols,
        BranchStateTracker branchStates)
    {
        var entryState = state.Clone();
        var bodyFallsThrough = !EndsWithDefiniteJump(whileLoop.Body);

        if (whileLoop.ConditionIsTop)
        {
            WalkOperation(whileLoop.Condition, context, state, reportedSymbols, branchStates);
        }

        WalkOperation(whileLoop.Body, context, state, reportedSymbols, branchStates);
        branchStates.TryTake(whileLoop.ExitLabel, out var pass1Exit);
        branchStates.TryTake(whileLoop.ContinueLabel, out var pass1Continue);

        var pass1ReachesBackEdge = bodyFallsThrough || pass1Continue is not null;
        if (pass1ReachesBackEdge)
        {
            if (pass1Continue is not null)
            {
                if (bodyFallsThrough)
                {
                    state.MergeFrom(pass1Continue);
                }
                else
                {
                    state.ReplaceWith(pass1Continue);
                }
            }

            if (!whileLoop.ConditionIsTop)
            {
                WalkOperation(whileLoop.Condition, context, state, reportedSymbols, branchStates);
            }
        }

        FlowState? pass2Exit = null;
        FlowState? postLoop = null;
        if (pass1ReachesBackEdge)
        {
            // Second pass over loop body to catch back-edge uncloned aliases mutated on iteration >= 2,
            // skipped when the back-edge state is empty or unchanged from loop entry (prevents O(2^d) nested-loop walks).
            var secondPassState = entryState.Clone();
            secondPassState.MergeFrom(state);
            if (!secondPassState.IsEmpty && !secondPassState.HasSameTrackedState(entryState))
            {
                if (whileLoop.ConditionIsTop)
                {
                    WalkOperation(whileLoop.Condition, context, secondPassState, reportedSymbols, branchStates);
                }

                WalkOperation(whileLoop.Body, context, secondPassState, reportedSymbols, branchStates);
                branchStates.TryTake(whileLoop.ExitLabel, out pass2Exit);
                branchStates.TryTake(whileLoop.ContinueLabel, out var pass2Continue);

                if (pass2Continue is not null)
                {
                    if (bodyFallsThrough)
                    {
                        secondPassState.MergeFrom(pass2Continue);
                    }
                    else
                    {
                        secondPassState.ReplaceWith(pass2Continue);
                    }
                }

                if (!whileLoop.ConditionIsTop && (bodyFallsThrough || pass2Continue is not null))
                {
                    WalkOperation(whileLoop.Condition, context, secondPassState, reportedSymbols, branchStates);
                }
            }

            postLoop = secondPassState;
            if (whileLoop.ConditionIsTop)
            {
                postLoop.MergeFrom(entryState);
            }
        }
        else if (whileLoop.ConditionIsTop)
        {
            postLoop = entryState.Clone();
        }

        if (pass1Exit is not null)
        {
            if (postLoop is null)
            {
                postLoop = pass1Exit;
            }
            else
            {
                postLoop.MergeFrom(pass1Exit);
            }
        }

        if (pass2Exit is not null)
        {
            if (postLoop is null)
            {
                postLoop = pass2Exit;
            }
            else
            {
                postLoop.MergeFrom(pass2Exit);
            }
        }

        if (postLoop is not null)
        {
            state.ReplaceWith(postLoop);
        }
    }

    private static void HandleForLoop(
        IForLoopOperation forLoop,
        OperationBlockAnalysisContext context,
        FlowState state,
        ReportTracker reportedSymbols,
        BranchStateTracker branchStates)
    {
        foreach (var beforeOp in forLoop.Before)
        {
            WalkOperation(beforeOp, context, state, reportedSymbols, branchStates);
        }

        var entryState = state.Clone();
        var bodyFallsThrough = !EndsWithDefiniteJump(forLoop.Body);

        WalkOperation(forLoop.Condition, context, state, reportedSymbols, branchStates);
        WalkOperation(forLoop.Body, context, state, reportedSymbols, branchStates);
        branchStates.TryTake(forLoop.ExitLabel, out var pass1Exit);
        branchStates.TryTake(forLoop.ContinueLabel, out var pass1Continue);

        var pass1ReachesBackEdge = bodyFallsThrough || pass1Continue is not null;
        if (pass1ReachesBackEdge)
        {
            if (pass1Continue is not null)
            {
                if (bodyFallsThrough)
                {
                    state.MergeFrom(pass1Continue);
                }
                else
                {
                    state.ReplaceWith(pass1Continue);
                }
            }

            foreach (var atEndOp in forLoop.AtLoopBottom)
            {
                WalkOperation(atEndOp, context, state, reportedSymbols, branchStates);
            }
        }

        FlowState? pass2Exit = null;
        FlowState postLoop;
        if (pass1ReachesBackEdge)
        {
            var secondPassState = entryState.Clone();
            secondPassState.MergeFrom(state);
            if (!secondPassState.IsEmpty && !secondPassState.HasSameTrackedState(entryState))
            {
                WalkOperation(forLoop.Condition, context, secondPassState, reportedSymbols, branchStates);
                WalkOperation(forLoop.Body, context, secondPassState, reportedSymbols, branchStates);
                branchStates.TryTake(forLoop.ExitLabel, out pass2Exit);
                branchStates.TryTake(forLoop.ContinueLabel, out var pass2Continue);

                if (pass2Continue is not null)
                {
                    if (bodyFallsThrough)
                    {
                        secondPassState.MergeFrom(pass2Continue);
                    }
                    else
                    {
                        secondPassState.ReplaceWith(pass2Continue);
                    }
                }

                if (bodyFallsThrough || pass2Continue is not null)
                {
                    foreach (var atEndOp in forLoop.AtLoopBottom)
                    {
                        WalkOperation(atEndOp, context, secondPassState, reportedSymbols, branchStates);
                    }
                }
            }

            postLoop = secondPassState;
            postLoop.MergeFrom(entryState);
        }
        else
        {
            postLoop = entryState.Clone();
        }

        if (pass1Exit is not null)
        {
            postLoop.MergeFrom(pass1Exit);
        }

        if (pass2Exit is not null)
        {
            postLoop.MergeFrom(pass2Exit);
        }

        state.ReplaceWith(postLoop);
    }

    private static void HandleForEachLoop(
        IForEachLoopOperation forEachLoop,
        OperationBlockAnalysisContext context,
        FlowState state,
        ReportTracker reportedSymbols,
        BranchStateTracker branchStates)
    {
        WalkOperation(forEachLoop.Collection, context, state, reportedSymbols, branchStates);

        var entryState = state.Clone();
        var bodyFallsThrough = !EndsWithDefiniteJump(forEachLoop.Body);

        BindForEachLoopControlVariable(forEachLoop, context.Compilation, state);
        WalkOperation(forEachLoop.Body, context, state, reportedSymbols, branchStates);
        branchStates.TryTake(forEachLoop.ExitLabel, out var pass1Exit);
        branchStates.TryTake(forEachLoop.ContinueLabel, out var pass1Continue);

        var pass1ReachesBackEdge = bodyFallsThrough || pass1Continue is not null;
        if (pass1ReachesBackEdge && pass1Continue is not null)
        {
            if (bodyFallsThrough)
            {
                state.MergeFrom(pass1Continue);
            }
            else
            {
                state.ReplaceWith(pass1Continue);
            }
        }

        FlowState? pass2Exit = null;
        FlowState postLoop;
        if (pass1ReachesBackEdge)
        {
            var secondPassState = entryState.Clone();
            secondPassState.MergeFrom(state);
            if (!secondPassState.IsEmpty && !secondPassState.HasSameTrackedState(entryState))
            {
                BindForEachLoopControlVariable(forEachLoop, context.Compilation, secondPassState);
                WalkOperation(forEachLoop.Body, context, secondPassState, reportedSymbols, branchStates);
                branchStates.TryTake(forEachLoop.ExitLabel, out pass2Exit);
                branchStates.TryTake(forEachLoop.ContinueLabel, out var pass2Continue);

                if (pass2Continue is not null)
                {
                    if (bodyFallsThrough)
                    {
                        secondPassState.MergeFrom(pass2Continue);
                    }
                    else
                    {
                        secondPassState.ReplaceWith(pass2Continue);
                    }
                }
            }

            postLoop = secondPassState;
            postLoop.MergeFrom(entryState);
        }
        else
        {
            postLoop = entryState.Clone();
        }

        if (pass1Exit is not null)
        {
            postLoop.MergeFrom(pass1Exit);
        }

        if (pass2Exit is not null)
        {
            postLoop.MergeFrom(pass2Exit);
        }

        state.ReplaceWith(postLoop);
    }

    private static void BindForEachLoopControlVariable(
        IForEachLoopOperation forEachLoop,
        Compilation compilation,
        FlowState state)
    {
        if (forEachLoop.LoopControlVariable is IVariableDeclaratorOperation { Symbol: { IsRef: false } loopLocal } &&
            Il2CppSymbols.IsNonBlittableIl2CppStructWrapper(loopLocal.Type))
        {
            if (IsManagedCollectionExpression(forEachLoop.Collection.Type, compilation))
            {
                state.SetAliased(loopLocal, new AliasInfo(loopLocal.Name, forEachLoop.Collection.Syntax.ToString(), loopLocal.Type, null, true));
            }
            else
            {
                state.SetFresh(loopLocal);
            }
        }
    }

    private static void HandleTry(
        ITryOperation tryOp,
        OperationBlockAnalysisContext context,
        FlowState state,
        ReportTracker reportedSymbols,
        BranchStateTracker branchStates)
    {
        var entryState = state.Clone();
        WalkOperation(tryOp.Body, context, state, reportedSymbols, branchStates);
        var postTry = state.Clone();

        var beforeFinally = postTry.Clone();
        foreach (var catchClause in tryOp.Catches)
        {
            var catchState = entryState.Clone();
            catchState.MergeFrom(postTry);
            WalkOperation(catchClause, context, catchState, reportedSymbols, branchStates);
            if (!EndsWithDefiniteJump(catchClause.Handler))
            {
                beforeFinally.MergeFrom(catchState);
            }
        }

        if (tryOp.Finally is not null)
        {
            WalkOperation(tryOp.Finally, context, beforeFinally, reportedSymbols, branchStates);
        }

        state.ReplaceWith(beforeFinally);
    }

    private static void CheckAndReportMutation(
        OperationBlockAnalysisContext context,
        FlowState state,
        ReportTracker reportedSymbols,
        ISymbol mutatedRoot,
        string memberName,
        Location location)
    {
        if (state.TryGetAlias(mutatedRoot, out var directAlias))
        {
            if (!reportedSymbols.TryAddSymbol(mutatedRoot))
            {
                return;
            }

            var typeDisplay = directAlias.WrapperType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
            var message =
                $"Mutating '{memberName}' on copied non-blittable IL2CPP struct wrapper '{directAlias.CopyName}' ('{typeDisplay}') also mutates '{directAlias.SourceLabel}' because reference assignment shares the native heap box; initialize '{directAlias.CopyName}' with '.Clone()' first";

            context.ReportDiagnostic(
                Diagnostic.Create(
                    DiagnosticDescriptors.Sptil015UnclonedValueTypeMutation,
                    location,
                    message));
            return;
        }

        if (state.TryFindPeerReferencing(mutatedRoot, out var peerCopySymbol, out var peerAlias))
        {
            if (!reportedSymbols.TryAddSymbol(peerCopySymbol))
            {
                return;
            }

            var typeDisplay = peerAlias.WrapperType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
            var message =
                $"Mutating '{memberName}' on non-blittable IL2CPP struct wrapper '{mutatedRoot.Name}' ('{typeDisplay}') also mutates uncloned copy '{peerAlias.CopyName}' because both share the same native heap box; call '{mutatedRoot.Name}.Clone()' when creating '{peerAlias.CopyName}'";

            context.ReportDiagnostic(
                Diagnostic.Create(
                    DiagnosticDescriptors.Sptil015UnclonedValueTypeMutation,
                    location,
                    message));
        }
    }

    private static bool TryClassifyAliasedSource(
        IOperation valueOp,
        Compilation compilation,
        FlowState state,
        out ISymbol? peerSymbol,
        out string sourceLabel,
        out bool externalOrSharedOrigin)
    {
        peerSymbol = null;
        sourceLabel = string.Empty;
        externalOrSharedOrigin = true;

        var unwrapped = UnwrapWrapperConversions(valueOp);
        switch (unwrapped)
        {
            case ILocalReferenceOperation localRef:
                peerSymbol = localRef.Local;
                sourceLabel = localRef.Local.Name;
                externalOrSharedOrigin = !state.IsOwnedFresh(localRef.Local);
                return true;

            case IParameterReferenceOperation paramRef:
                peerSymbol = paramRef.Parameter;
                sourceLabel = paramRef.Parameter.Name;
                externalOrSharedOrigin = true;
                return true;

            case IFieldReferenceOperation fieldRef:
                peerSymbol = IsThisOrStaticFieldReference(fieldRef) ? fieldRef.Field : null;
                sourceLabel = fieldRef.Field.Name;
                externalOrSharedOrigin = true;
                return true;

            case IArrayElementReferenceOperation arrayElem:
                sourceLabel = arrayElem.Syntax.ToString();
                externalOrSharedOrigin = true;
                return true;

            case IPropertyReferenceOperation propRef:
                if (IsFreshBoxingIl2CppPropertyOrIndexer(propRef.Property, compilation))
                {
                    return false;
                }

                sourceLabel = propRef.Syntax.ToString();
                externalOrSharedOrigin = true;
                return true;

            case IConditionalAccessOperation condAccess:
                return TryClassifyAliasedSource(condAccess.WhenNotNull, compilation, state, out peerSymbol, out sourceLabel, out externalOrSharedOrigin);

            case ICoalesceOperation coalesce:
                if (TryClassifyAliasedSource(coalesce.Value, compilation, state, out peerSymbol, out sourceLabel, out externalOrSharedOrigin))
                {
                    return true;
                }
                return TryClassifyAliasedSource(coalesce.WhenNull, compilation, state, out peerSymbol, out sourceLabel, out externalOrSharedOrigin);

            case IConditionalOperation ternary:
                if (ternary.WhenTrue is not null &&
                    TryClassifyAliasedSource(ternary.WhenTrue, compilation, state, out peerSymbol, out sourceLabel, out externalOrSharedOrigin))
                {
                    return true;
                }
                return ternary.WhenFalse is not null &&
                       TryClassifyAliasedSource(ternary.WhenFalse, compilation, state, out peerSymbol, out sourceLabel, out externalOrSharedOrigin);

            case ISwitchExpressionOperation switchExpr:
                foreach (var arm in switchExpr.Arms)
                {
                    if (TryClassifyAliasedSource(arm.Value, compilation, state, out peerSymbol, out sourceLabel, out externalOrSharedOrigin))
                    {
                        return true;
                    }
                }
                return false;

            default:
                return false;
        }
    }

    private static bool IsFreshBoxingIl2CppPropertyOrIndexer(IPropertySymbol property, Compilation compilation)
    {
        if (property.ReturnsByRef || property.ReturnsByRefReadonly)
        {
            return false;
        }

        var containingType = property.ContainingType;
        if (containingType is null || containingType.TypeKind == TypeKind.Error)
        {
            return false;
        }

        if (Il2CppSymbols.IsManagedIl2CppSubclass(containingType, compilation))
        {
            return false;
        }

        return Il2CppSymbols.IsIl2CppReferenceOrInterface(containingType);
    }

    private static bool IsFreshBoxingIl2CppMethod(IMethodSymbol method, Compilation compilation)
    {
        if (method.ReturnsByRef || method.ReturnsByRefReadonly)
        {
            return false;
        }

        var containingType = method.ContainingType;
        if (containingType is null || containingType.TypeKind == TypeKind.Error)
        {
            return false;
        }

        // Cast<T>() / TryCast<T>() wrap an existing native pointer in-place rather than allocating a throwaway fresh box.
        if ((string.Equals(method.Name, "Cast", StringComparison.Ordinal) ||
             string.Equals(method.Name, "TryCast", StringComparison.Ordinal)) &&
            (Il2CppSymbols.IsExactType(containingType.OriginalDefinition, "Il2CppInterop.Runtime.InteropTypes", "Il2CppObjectBase") ||
             Il2CppSymbols.IsExactType(containingType.OriginalDefinition, "Il2CppInterop.Runtime.InteropTypes", "IIl2CppObjectBase")))
        {
            return false;
        }

        if (Il2CppSymbols.IsManagedIl2CppSubclass(containingType, compilation))
        {
            return false;
        }

        return Il2CppSymbols.IsIl2CppReferenceOrInterface(containingType);
    }

    private static void CheckAndReportFreshBoxDirectMutation(
        OperationBlockAnalysisContext context,
        ReportTracker reportedSymbols,
        IOperation target,
        Location location)
    {
        string memberName;
        IOperation? instance;

        switch (target)
        {
            case IPropertyReferenceOperation propRef when propRef.Instance is not null:
                memberName = propRef.Property.Name;
                instance = propRef.Instance;
                break;

            case IFieldReferenceOperation fieldRef when fieldRef.Instance is not null:
                memberName = fieldRef.Field.Name;
                instance = fieldRef.Instance;
                break;

            default:
                return;
        }

        // Unwrap nested C# value-type struct chains while stopping at reference types
        while (instance is not null && instance.Type is { IsValueType: true })
        {
            instance = instance switch
            {
                IFieldReferenceOperation innerField => innerField.Instance,
                IPropertyReferenceOperation innerProp => innerProp.Instance,
                _ => null,
            };
        }

        if (instance is null)
        {
            return;
        }

        CheckAndReportFreshBoxDirectReceiver(context, reportedSymbols, instance, memberName, location);
    }

    private static void CheckAndReportFreshBoxDirectReceiver(
        OperationBlockAnalysisContext context,
        ReportTracker reportedSymbols,
        IOperation instanceOp,
        string memberName,
        Location location)
    {
        var unwrapped = UnwrapFreshBoxReceiver(instanceOp);
        if (unwrapped is null || !Il2CppSymbols.IsNonBlittableIl2CppStructWrapper(unwrapped.Type))
        {
            return;
        }

        var isMethodReceiver = false;
        var isFreshBox = false;
        if (unwrapped is IPropertyReferenceOperation propRef &&
            IsFreshBoxingIl2CppPropertyOrIndexer(propRef.Property, context.Compilation))
        {
            isFreshBox = true;
        }
        else if (unwrapped is IInvocationOperation inv &&
                 IsFreshBoxingIl2CppMethod(inv.TargetMethod, context.Compilation))
        {
            isFreshBox = true;
            isMethodReceiver = true;
        }

        if (!isFreshBox || !reportedSymbols.TryAddFreshBoxLocation(location))
        {
            return;
        }

        var typeDisplay = unwrapped.Type!.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
        var receiverSyntax = unwrapped.Syntax.ToString();
        var message = isMethodReceiver
            ? $"Mutating '{memberName}' directly on '{receiverSyntax}' ('{typeDisplay}') writes to a temporary native box returned by the IL2CPP call and silently discards the change; store the value in a local variable, mutate it, and pass or assign it back explicitly"
            : $"Mutating '{memberName}' directly on '{receiverSyntax}' ('{typeDisplay}') writes to a temporary native box copy and silently discards the change; copy it into a local variable, mutate the local, and assign it back (e.g., 'var tmp = {receiverSyntax}; tmp.{memberName} = ...; {receiverSyntax} = tmp;')";

        context.ReportDiagnostic(
            Diagnostic.Create(
                DiagnosticDescriptors.Sptil015UnclonedValueTypeMutation,
                location,
                message));
    }

    private static IOperation? UnwrapFreshBoxReceiver(IOperation operation)
    {
        var current = operation;
        while (current is not null)
        {
            if (current is IParenthesizedOperation paren)
            {
                current = paren.Operand;
                continue;
            }

            if (current is IConversionOperation conv &&
                !conv.Conversion.IsUserDefined &&
                (conv.Operand.Type is null || Il2CppSymbols.IsNonBlittableIl2CppStructWrapper(conv.Operand.Type)))
            {
                current = conv.Operand;
                continue;
            }

            if (current is IConditionalAccessInstanceOperation)
            {
                IOperation? owner = null;
                for (var parent = current.Parent; parent is not null; parent = parent.Parent)
                {
                    if (parent is IConditionalAccessOperation condAccess)
                    {
                        owner = condAccess.Operation;
                        break;
                    }
                }

                current = owner;
                continue;
            }

            if (current is IConditionalAccessOperation nestedCondAccess)
            {
                current = nestedCondAccess.WhenNotNull;
                continue;
            }

            break;
        }

        return current;
    }

    private static bool IsManagedCollectionExpression(ITypeSymbol? collectionType, Compilation compilation)
    {
        if (collectionType is null || collectionType.TypeKind == TypeKind.Error)
        {
            return false;
        }

        if (collectionType.TypeKind == TypeKind.Array)
        {
            return true;
        }

        if (Il2CppSymbols.IsIl2CppReferenceOrInterface(collectionType) &&
            !Il2CppSymbols.IsManagedIl2CppSubclass(collectionType as INamedTypeSymbol, compilation))
        {
            return false;
        }

        return true;
    }

    private static IOperation UnwrapWrapperConversions(IOperation operation)
    {
        var current = operation;
        while (current is IConversionOperation conversion &&
               (conversion.Operand.Type is null ||
                Il2CppSymbols.IsNonBlittableIl2CppStructWrapper(conversion.Operand.Type)))
        {
            current = conversion.Operand;
        }

        return current;
    }

    private static bool TryGetTrackedVariableSlot(
        IOperation target,
        out ISymbol slotSymbol,
        out string slotName,
        out ITypeSymbol slotType)
    {
        var unwrapped = UnwrapWrapperConversions(target);
        if (unwrapped is ILocalReferenceOperation localRef &&
            Il2CppSymbols.IsNonBlittableIl2CppStructWrapper(localRef.Local.Type))
        {
            slotSymbol = localRef.Local;
            slotName = localRef.Local.Name;
            slotType = localRef.Local.Type;
            return true;
        }

        if (unwrapped is IParameterReferenceOperation paramRef &&
            Il2CppSymbols.IsNonBlittableIl2CppStructWrapper(paramRef.Parameter.Type))
        {
            slotSymbol = paramRef.Parameter;
            slotName = paramRef.Parameter.Name;
            slotType = paramRef.Parameter.Type;
            return true;
        }

        if (unwrapped is IFieldReferenceOperation fieldRef &&
            IsThisOrStaticFieldReference(fieldRef) &&
            Il2CppSymbols.IsNonBlittableIl2CppStructWrapper(fieldRef.Field.Type))
        {
            slotSymbol = fieldRef.Field;
            slotName = fieldRef.Field.Name;
            slotType = fieldRef.Field.Type;
            return true;
        }

        slotSymbol = null!;
        slotName = string.Empty;
        slotType = null!;
        return false;
    }

    private static bool TryGetMutatedWrapperRoot(
        IOperation target,
        out ISymbol rootSymbol,
        out string memberName)
    {
        rootSymbol = null!;
        memberName = string.Empty;

        IOperation? instance;
        switch (target)
        {
            case IPropertyReferenceOperation propRef when propRef.Instance is not null:
                memberName = propRef.Property.Name;
                instance = propRef.Instance;
                break;

            case IFieldReferenceOperation fieldRef when fieldRef.Instance is not null:
                memberName = fieldRef.Field.Name;
                instance = fieldRef.Instance;
                break;

            default:
                return false;
        }

        // Unwrap nested C# value-type struct chains (e.g. wrapper.SubStruct.X = 1) while stopping at reference types
        while (instance is not null && instance.Type is { IsValueType: true })
        {
            instance = instance switch
            {
                IFieldReferenceOperation innerField => innerField.Instance,
                IPropertyReferenceOperation innerProp => innerProp.Instance,
                _ => null,
            };
        }

        return instance is not null && TryGetWrapperRootSymbol(instance, out rootSymbol);
    }

    private static bool TryGetWrapperRootSymbol(IOperation instanceOp, out ISymbol rootSymbol)
    {
        var unwrapped = UnwrapWrapperConversions(instanceOp);
        switch (unwrapped)
        {
            case ILocalReferenceOperation localRef when Il2CppSymbols.IsNonBlittableIl2CppStructWrapper(localRef.Local.Type):
                rootSymbol = localRef.Local;
                return true;

            case IParameterReferenceOperation paramRef when Il2CppSymbols.IsNonBlittableIl2CppStructWrapper(paramRef.Parameter.Type):
                rootSymbol = paramRef.Parameter;
                return true;

            case IFieldReferenceOperation fieldRef when IsThisOrStaticFieldReference(fieldRef) &&
                                                        Il2CppSymbols.IsNonBlittableIl2CppStructWrapper(fieldRef.Field.Type):
                rootSymbol = fieldRef.Field;
                return true;

            default:
                rootSymbol = null!;
                return false;
        }
    }

    private static bool IsPureInPlaceBufferShorthand(
        ImmutableArray<IOperation> blocks,
        IVariableDeclaratorOperation declarator,
        ILocalSymbol shorthandLocal,
        ISymbol bufferSlot)
    {
        var declaratorEnd = declarator.Syntax.Span.End;
        foreach (var block in blocks)
        {
            if (!VerifyShorthandSubtree(block, declaratorEnd, shorthandLocal, bufferSlot))
            {
                return false;
            }
        }

        return true;
    }

    private static bool VerifyShorthandSubtree(
        IOperation operation,
        int declaratorEnd,
        ILocalSymbol shorthandLocal,
        ISymbol bufferSlot)
    {
        if (operation.Syntax.SpanStart >= declaratorEnd)
        {
            // If the original buffer slot is read or written again after the shorthand declaration, they act as two distinct bindings
            if (TryGetTrackedVariableSlot(operation, out var refSlot, out _, out _) &&
                SymbolEqualityComparer.Default.Equals(refSlot, bufferSlot))
            {
                return false;
            }

            if (operation is ILocalReferenceOperation localRef &&
                SymbolEqualityComparer.Default.Equals(localRef.Local, shorthandLocal))
            {
                var parent = operation.Parent;
                while (parent is IConversionOperation)
                {
                    parent = parent.Parent;
                }

                // Only member reads/writes directly on the shorthand local keep it a non-escaping in-place alias
                var isDirectMemberReceiver =
                    (parent is IPropertyReferenceOperation propParent && propParent.Instance == operation) ||
                    (parent is IFieldReferenceOperation fieldParent && fieldParent.Instance == operation) ||
                    (parent is IInvocationOperation { TargetMethod.MethodKind: MethodKind.PropertyGet or MethodKind.PropertySet } invParent && invParent.Instance == operation);

                if (!isDirectMemberReceiver)
                {
                    return false;
                }
            }
        }

        foreach (var child in operation.ChildOperations)
        {
            if (!VerifyShorthandSubtree(child, declaratorEnd, shorthandLocal, bufferSlot))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsThisOrStaticFieldReference(IFieldReferenceOperation fieldRef)
    {
        if (fieldRef.Field.IsStatic || fieldRef.Instance is null)
        {
            return true;
        }

        return fieldRef.Instance is IInstanceReferenceOperation
        {
            ReferenceKind: InstanceReferenceKind.ContainingTypeInstance
        };
    }

    private static IOperation ResolveEffectiveSourceOperation(IOperation rawValueOp, FlowState state)
    {
        var unwrapped = UnwrapWrapperConversions(rawValueOp);
        if (unwrapped is ILocalReferenceOperation localRef &&
            state.TryGetAlias(localRef.Local, out var upstream) &&
            upstream.SourceOperation is not null)
        {
            return upstream.SourceOperation;
        }

        return unwrapped;
    }

    private static bool TryRegisterStraightLineCopyMutateWriteBack(
        IOperation originNode,
        ILocalSymbol copyLocal,
        IOperation sourceValueOp,
        AliasInfo postWriteBackAlias,
        FlowState state)
    {
        if (!TryLocateEnclosingBlockStatement(originNode, out var enclosingBlock, out var originStmtIndex, out var trailingOpsInOriginStmt))
        {
            return false;
        }

        var unwrappedSource = UnwrapWrapperConversions(sourceValueOp);
        if (!IsSupportedWriteBackStorageSource(
                unwrappedSource,
                originNode,
                copyLocal,
                state,
                out var dependencySymbols,
                out var receiverSymbols,
                out var usesThisReceiver))
        {
            return false;
        }

        var ownedInnerLabels = new HashSet<ILabelSymbol>(SymbolEqualityComparer.Default);
        for (var t = 0; t < trailingOpsInOriginStmt.Count; t++)
        {
            if (!IsSafeIntermediateOperation(
                    trailingOpsInOriginStmt[t],
                    unwrappedSource,
                    copyLocal,
                    dependencySymbols,
                    receiverSymbols,
                    usesThisReceiver,
                    ownedInnerLabels))
            {
                return false;
            }
        }

        var statements = enclosingBlock.Operations;
        for (var idx = originStmtIndex + 1; idx < statements.Length; idx++)
        {
            var stmt = statements[idx];
            if (stmt is IExpressionStatementOperation { Operation: ISimpleAssignmentOperation candidateAssign } &&
                UnwrapWrapperConversions(candidateAssign.Value) is ILocalReferenceOperation { Local: var rhsLocal } &&
                SymbolEqualityComparer.Default.Equals(rhsLocal, copyLocal) &&
                AreSameStorageTarget(unwrappedSource, UnwrapWrapperConversions(candidateAssign.Target)))
            {
                var declaringScope = FindLocalDeclaringScope(originNode, copyLocal);
                state.RegisterPendingWriteBack(
                    candidateAssign,
                    copyLocal,
                    postWriteBackAlias.AsPostWriteBackResidual(
                        declaringScope,
                        originNode.Syntax.SpanStart,
                        candidateAssign.Syntax.Span.End));
                return true;
            }

            if (!IsSafeIntermediateOperation(
                    stmt,
                    unwrappedSource,
                    copyLocal,
                    dependencySymbols,
                    receiverSymbols,
                    usesThisReceiver,
                    ownedInnerLabels))
            {
                return false;
            }
        }

        return false;
    }

    private static bool TryLocateEnclosingBlockStatement(
        IOperation originNode,
        out IBlockOperation enclosingBlock,
        out int originStmtIndex,
        out List<IOperation> trailingOpsInOriginStmt)
    {
        enclosingBlock = null!;
        originStmtIndex = -1;
        trailingOpsInOriginStmt = new List<IOperation>();

        IOperation? blockChildStmt = null;
        if (originNode is IVariableDeclaratorOperation declarator &&
            declarator.Parent is IVariableDeclarationOperation varDecl &&
            varDecl.Parent is IVariableDeclarationGroupOperation declGroup &&
            declGroup.Parent is IBlockOperation declBlock)
        {
            enclosingBlock = declBlock;
            blockChildStmt = declGroup;

            var seenOrigin = false;
            foreach (var groupDecl in declGroup.Declarations)
            {
                foreach (var item in groupDecl.Declarators)
                {
                    if (ReferenceEquals(item, declarator))
                    {
                        seenOrigin = true;
                        continue;
                    }

                    if (seenOrigin)
                    {
                        trailingOpsInOriginStmt.Add(item);
                    }
                }
            }
        }
        else if (originNode is ISimpleAssignmentOperation assignOp &&
                 assignOp.Parent is IExpressionStatementOperation exprStmt &&
                 exprStmt.Parent is IBlockOperation assignBlock)
        {
            enclosingBlock = assignBlock;
            blockChildStmt = exprStmt;
        }

        if (blockChildStmt is null)
        {
            return false;
        }

        var ops = enclosingBlock.Operations;
        for (var i = 0; i < ops.Length; i++)
        {
            if (ReferenceEquals(ops[i], blockChildStmt))
            {
                originStmtIndex = i;
                return true;
            }
        }

        return false;
    }

    private static bool IsSupportedWriteBackStorageSource(
        IOperation unwrappedSource,
        IOperation originNode,
        ILocalSymbol copyLocal,
        FlowState state,
        out HashSet<ISymbol> dependencySymbols,
        out HashSet<ISymbol> receiverSymbols,
        out bool usesThisReceiver)
    {
        dependencySymbols = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        receiverSymbols = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        usesThisReceiver = false;

        if (state.HasLiveAliasObservingStorage(unwrappedSource, originNode, copyLocal))
        {
            return false;
        }

        switch (unwrappedSource)
        {
            case IPropertyReferenceOperation propRef:
            {
                if (propRef.Property.GetMethod is null || propRef.Property.SetMethod is null)
                {
                    return false;
                }

                if (!IsPureRepeatableReceiver(propRef.Instance, dependencySymbols, receiverSymbols, out usesThisReceiver))
                {
                    return false;
                }

                foreach (var arg in propRef.Arguments)
                {
                    if (!IsPureRepeatableIndexExpression(arg.Value, dependencySymbols))
                    {
                        return false;
                    }
                }

                return true;
            }

            case IArrayElementReferenceOperation arrRef:
            {
                if (!IsPureRepeatableReceiver(arrRef.ArrayReference, dependencySymbols, receiverSymbols, out usesThisReceiver))
                {
                    return false;
                }

                foreach (var idxOp in arrRef.Indices)
                {
                    if (!IsPureRepeatableIndexExpression(idxOp, dependencySymbols))
                    {
                        return false;
                    }
                }

                return true;
            }

            case IFieldReferenceOperation fieldRef:
            {
                if (fieldRef.Field.IsReadOnly || fieldRef.Field.IsConst)
                {
                    return false;
                }

                return IsPureRepeatableReceiver(fieldRef.Instance, dependencySymbols, receiverSymbols, out usesThisReceiver);
            }

            default:
                return false;
        }
    }

    private static bool IsPureRepeatableReceiver(
        IOperation? receiverOp,
        HashSet<ISymbol> dependencySymbols,
        HashSet<ISymbol>? receiverSymbols,
        out bool usesThisReceiver)
    {
        usesThisReceiver = false;

        if (receiverOp is null)
        {
            return true;
        }

        var unwrapped = UnwrapNonUserConversions(receiverOp);
        switch (unwrapped)
        {
            case IInstanceReferenceOperation:
                usesThisReceiver = true;
                return true;

            case ILocalReferenceOperation localRef:
                dependencySymbols.Add(localRef.Local);
                receiverSymbols?.Add(localRef.Local);
                return true;

            case IParameterReferenceOperation paramRef when paramRef.Parameter.RefKind != RefKind.Out:
                dependencySymbols.Add(paramRef.Parameter);
                receiverSymbols?.Add(paramRef.Parameter);
                return true;

            case IFieldReferenceOperation fieldRef:
                if (!IsPureRepeatableReceiver(fieldRef.Instance, dependencySymbols, receiverSymbols, out var innerUsesThis))
                {
                    return false;
                }

                dependencySymbols.Add(fieldRef.Field);
                receiverSymbols?.Add(fieldRef.Field);
                usesThisReceiver = innerUsesThis;
                return true;

            default:
                return false;
        }
    }

    private static bool IsPureRepeatableIndexExpression(IOperation? indexOp, HashSet<ISymbol> dependencySymbols)
    {
        if (indexOp is null)
        {
            return false;
        }

        var unwrapped = UnwrapNonUserConversions(indexOp);
        if (unwrapped.ConstantValue.HasValue)
        {
            return true;
        }

        if (unwrapped is IInstanceReferenceOperation)
        {
            return false;
        }

        return IsPureRepeatableReceiver(unwrapped, dependencySymbols, receiverSymbols: null, out _);
    }

    private static IOperation UnwrapNonUserConversions(IOperation operation)
    {
        var current = operation;
        while (current is IConversionOperation conv && !conv.Conversion.IsUserDefined)
        {
            current = conv.Operand;
        }

        return current;
    }

    private static bool AreSameStorageTarget(IOperation left, IOperation right)
    {
        var a = UnwrapNonUserConversions(UnwrapWrapperConversions(left));
        var b = UnwrapNonUserConversions(UnwrapWrapperConversions(right));

        switch (a)
        {
            case IPropertyReferenceOperation propA when b is IPropertyReferenceOperation propB:
            {
                if (!SymbolEqualityComparer.Default.Equals(propA.Property, propB.Property) ||
                    propA.Arguments.Length != propB.Arguments.Length ||
                    !AreSamePureExpression(propA.Instance, propB.Instance))
                {
                    return false;
                }

                for (var i = 0; i < propA.Arguments.Length; i++)
                {
                    if (!AreSamePureExpression(propA.Arguments[i].Value, propB.Arguments[i].Value))
                    {
                        return false;
                    }
                }

                return true;
            }

            case IArrayElementReferenceOperation arrA when b is IArrayElementReferenceOperation arrB:
            {
                if (arrA.Indices.Length != arrB.Indices.Length ||
                    !AreSamePureExpression(arrA.ArrayReference, arrB.ArrayReference))
                {
                    return false;
                }

                for (var i = 0; i < arrA.Indices.Length; i++)
                {
                    if (!AreSamePureExpression(arrA.Indices[i], arrB.Indices[i]))
                    {
                        return false;
                    }
                }

                return true;
            }

            case IFieldReferenceOperation fieldA when b is IFieldReferenceOperation fieldB:
                return SymbolEqualityComparer.Default.Equals(fieldA.Field, fieldB.Field) &&
                       AreSamePureExpression(fieldA.Instance, fieldB.Instance);

            case ILocalReferenceOperation localA when b is ILocalReferenceOperation localB:
                return SymbolEqualityComparer.Default.Equals(localA.Local, localB.Local);

            case IParameterReferenceOperation paramA when b is IParameterReferenceOperation paramB:
                return SymbolEqualityComparer.Default.Equals(paramA.Parameter, paramB.Parameter);

            default:
                return false;
        }
    }

    private static bool AreSamePureExpression(IOperation? left, IOperation? right)
    {
        if (left is null && right is null)
        {
            return true;
        }

        if (left is null || right is null)
        {
            return false;
        }

        var a = UnwrapNonUserConversions(left);
        var b = UnwrapNonUserConversions(right);

        if (a.ConstantValue.HasValue && b.ConstantValue.HasValue)
        {
            return Equals(a.ConstantValue.Value, b.ConstantValue.Value);
        }

        return (a, b) switch
        {
            (IInstanceReferenceOperation instA, IInstanceReferenceOperation instB) =>
                instA.ReferenceKind == instB.ReferenceKind,
            (ILocalReferenceOperation locA, ILocalReferenceOperation locB) =>
                SymbolEqualityComparer.Default.Equals(locA.Local, locB.Local),
            (IParameterReferenceOperation parA, IParameterReferenceOperation parB) =>
                SymbolEqualityComparer.Default.Equals(parA.Parameter, parB.Parameter),
            (IFieldReferenceOperation fldA, IFieldReferenceOperation fldB) =>
                SymbolEqualityComparer.Default.Equals(fldA.Field, fldB.Field) &&
                AreSamePureExpression(fldA.Instance, fldB.Instance),
            _ => false,
        };
    }

    private static bool IsSafeIntermediateOperation(
        IOperation operation,
        IOperation unwrappedSource,
        ILocalSymbol copyLocal,
        HashSet<ISymbol> dependencySymbols,
        HashSet<ISymbol> receiverSymbols,
        bool usesThisReceiver,
        HashSet<ILabelSymbol> ownedInnerLabels)
    {
        if (operation is IAnonymousFunctionOperation or ILocalFunctionOperation)
        {
            return !ClosureTouchesProtectedState(operation, unwrappedSource, copyLocal, dependencySymbols, usesThisReceiver);
        }

        if (operation is IReturnOperation or IThrowOperation)
        {
            return false;
        }

        if (operation is IBranchOperation branchOp)
        {
            if (branchOp.Target is null || !ownedInnerLabels.Contains(branchOp.Target))
            {
                return false;
            }
        }

        if (operation is ILabeledOperation labeledOp && !ownedInnerLabels.Contains(labeledOp.Label))
        {
            return false;
        }

        if (ConflictsWithSourceStorage(operation, unwrappedSource))
        {
            return false;
        }

        if (ModifiesProtectedSymbol(operation, copyLocal, dependencySymbols))
        {
            return false;
        }

        if (EscapesReceiverBeforeWriteBack(operation, receiverSymbols, usesThisReceiver))
        {
            return false;
        }

        if (operation is ILocalReferenceOperation localRef &&
            SymbolEqualityComparer.Default.Equals(localRef.Local, copyLocal) &&
            !IsNonEscapingMemberAccessOnCopy(operation))
        {
            return false;
        }

        List<ILabelSymbol>? addedLabels = null;
        if (operation is ILoopOperation loopOp)
        {
            if (loopOp is IForEachLoopOperation { LoopControlVariable: IVariableDeclaratorOperation { Symbol: var feSym } } &&
                (SymbolEqualityComparer.Default.Equals(feSym, copyLocal) || dependencySymbols.Contains(feSym)))
            {
                return false;
            }

            if (loopOp.ExitLabel is not null && ownedInnerLabels.Add(loopOp.ExitLabel))
            {
                addedLabels ??= new List<ILabelSymbol>(2);
                addedLabels.Add(loopOp.ExitLabel);
            }

            if (loopOp.ContinueLabel is not null && ownedInnerLabels.Add(loopOp.ContinueLabel))
            {
                addedLabels ??= new List<ILabelSymbol>(2);
                addedLabels.Add(loopOp.ContinueLabel);
            }
        }
        else if (operation is ISwitchOperation switchOp &&
                 switchOp.ExitLabel is not null &&
                 ownedInnerLabels.Add(switchOp.ExitLabel))
        {
            addedLabels = new List<ILabelSymbol>(1) { switchOp.ExitLabel };
        }

        try
        {
            foreach (var child in operation.ChildOperations)
            {
                if (!IsSafeIntermediateOperation(
                        child,
                        unwrappedSource,
                        copyLocal,
                        dependencySymbols,
                        receiverSymbols,
                        usesThisReceiver,
                        ownedInnerLabels))
                {
                    return false;
                }
            }

            return true;
        }
        finally
        {
            if (addedLabels is not null)
            {
                for (var i = 0; i < addedLabels.Count; i++)
                {
                    ownedInnerLabels.Remove(addedLabels[i]);
                }
            }
        }
    }

    private static bool ClosureTouchesProtectedState(
        IOperation closureOp,
        IOperation unwrappedSource,
        ILocalSymbol copyLocal,
        HashSet<ISymbol> dependencySymbols,
        bool usesThisReceiver)
    {
        foreach (var child in closureOp.ChildOperations)
        {
            if (usesThisReceiver && child is IInstanceReferenceOperation)
            {
                return true;
            }

            if (ConflictsWithSourceStorage(child, unwrappedSource))
            {
                return true;
            }

            if (TryExtractDirectSymbol(child, out var sym) &&
                (SymbolEqualityComparer.Default.Equals(sym, copyLocal) || dependencySymbols.Contains(sym)))
            {
                return true;
            }

            if (ClosureTouchesProtectedState(child, unwrappedSource, copyLocal, dependencySymbols, usesThisReceiver))
            {
                return true;
            }
        }

        return false;
    }

    private static bool ConflictsWithSourceStorage(IOperation candidate, IOperation unwrappedSource)
    {
        if (AreSameStorageTarget(unwrappedSource, candidate))
        {
            return true;
        }

        switch (unwrappedSource)
        {
            case IPropertyReferenceOperation srcProp when candidate is IPropertyReferenceOperation candProp:
                return SymbolEqualityComparer.Default.Equals(srcProp.Property, candProp.Property);

            case IFieldReferenceOperation srcField when candidate is IFieldReferenceOperation candField:
                return SymbolEqualityComparer.Default.Equals(srcField.Field, candField.Field);

            case IArrayElementReferenceOperation srcArr when candidate is IArrayElementReferenceOperation candArr:
                return AreSamePureExpression(srcArr.ArrayReference, candArr.ArrayReference);

            default:
                return false;
        }
    }

    private static bool ModifiesProtectedSymbol(
        IOperation operation,
        ILocalSymbol copyLocal,
        HashSet<ISymbol> dependencySymbols)
    {
        ISymbol? modified = null;
        switch (operation)
        {
            case ISimpleAssignmentOperation simple when TryExtractDirectSymbol(simple.Target, out var s):
                modified = s;
                break;
            case ICompoundAssignmentOperation comp when TryExtractDirectSymbol(comp.Target, out var s):
                modified = s;
                break;
            case ICoalesceAssignmentOperation coal when TryExtractDirectSymbol(coal.Target, out var s):
                modified = s;
                break;
            case IIncrementOrDecrementOperation inc when TryExtractDirectSymbol(inc.Target, out var s):
                modified = s;
                break;
            case IArgumentOperation arg when arg.Parameter?.RefKind is RefKind.Ref or RefKind.Out &&
                                             TryExtractDirectSymbol(arg.Value, out var s):
                modified = s;
                break;
        }

        return modified is not null &&
               (SymbolEqualityComparer.Default.Equals(modified, copyLocal) || dependencySymbols.Contains(modified));
    }

    private static bool EscapesReceiverBeforeWriteBack(
        IOperation operation,
        HashSet<ISymbol> receiverSymbols,
        bool usesThisReceiver)
    {
        if (operation is not IInvocationOperation inv)
        {
            return false;
        }

        if (usesThisReceiver)
        {
            if (inv.Instance is IInstanceReferenceOperation &&
                inv.TargetMethod.MethodKind != MethodKind.PropertyGet)
            {
                return true;
            }

            foreach (var arg in inv.Arguments)
            {
                if (UnwrapNonUserConversions(arg.Value) is IInstanceReferenceOperation)
                {
                    return true;
                }
            }
        }

        if (receiverSymbols.Count > 0)
        {
            if (inv.Instance is not null &&
                inv.TargetMethod.MethodKind != MethodKind.PropertyGet &&
                TryExtractDirectSymbol(inv.Instance, out var instSym) &&
                receiverSymbols.Contains(instSym))
            {
                return true;
            }

            foreach (var arg in inv.Arguments)
            {
                if (TryExtractDirectSymbol(arg.Value, out var argSym) &&
                    receiverSymbols.Contains(argSym))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool IsNonEscapingMemberAccessOnCopy(IOperation localRefOperation)
    {
        var child = localRefOperation;
        var parent = child.Parent;
        while (parent is IConversionOperation)
        {
            child = parent;
            parent = parent.Parent;
        }

        return (parent is IPropertyReferenceOperation propParent && ReferenceEquals(propParent.Instance, child)) ||
               (parent is IFieldReferenceOperation fieldParent && ReferenceEquals(fieldParent.Instance, child)) ||
               (parent is IInvocationOperation { TargetMethod.MethodKind: MethodKind.PropertyGet or MethodKind.PropertySet } invParent &&
                ReferenceEquals(invParent.Instance, child));
    }

    private static bool TryExtractDirectSymbol(IOperation operation, out ISymbol symbol)
    {
        var unwrapped = UnwrapNonUserConversions(UnwrapWrapperConversions(operation));
        switch (unwrapped)
        {
            case ILocalReferenceOperation localRef:
                symbol = localRef.Local;
                return true;
            case IParameterReferenceOperation paramRef:
                symbol = paramRef.Parameter;
                return true;
            case IFieldReferenceOperation fieldRef:
                symbol = fieldRef.Field;
                return true;
            default:
                symbol = null!;
                return false;
        }
    }

    private static bool EndsWithDefiniteJump(IOperation? operation)
    {
        return operation switch
        {
            IReturnOperation or IThrowOperation or IBranchOperation => true,
            IExpressionStatementOperation { Operation: IThrowOperation } => true,
            IBlockOperation block => BlockEndsWithDefiniteJump(block.Operations),
            IConditionalOperation cond => cond.WhenFalse is not null &&
                                          EndsWithDefiniteJump(cond.WhenTrue) &&
                                          EndsWithDefiniteJump(cond.WhenFalse),
            IUsingOperation usingOp => EndsWithDefiniteJump(usingOp.Body),
            ILockOperation lockOp => EndsWithDefiniteJump(lockOp.Body),
            ITryOperation tryOp => TryEndsWithDefiniteJump(tryOp),
            _ => false,
        };
    }

    private static bool TryEndsWithDefiniteJump(ITryOperation tryOp)
    {
        if (tryOp.Finally is not null && EndsWithDefiniteJump(tryOp.Finally))
        {
            return true;
        }

        if (!EndsWithDefiniteJump(tryOp.Body))
        {
            return false;
        }

        foreach (var catchClause in tryOp.Catches)
        {
            if (!EndsWithDefiniteJump(catchClause.Handler))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsDefiniteThrowExpression(IOperation? operation)
    {
        var current = operation;
        while (current is IConversionOperation conv)
        {
            current = conv.Operand;
        }

        return current is IThrowOperation;
    }

    private static bool BlockEndsWithDefiniteJump(ImmutableArray<IOperation> operations)
    {
        if (operations.IsEmpty)
        {
            return false;
        }

        var last = operations[operations.Length - 1];
        return last is ILabeledOperation labeled
            ? EndsWithDefiniteJump(labeled.Operation)
            : EndsWithDefiniteJump(last);
    }

    private static bool CaseExitsWithoutReachingSwitchEnd(ImmutableArray<IOperation> operations, ILabelSymbol? switchExitLabel)
    {
        for (var i = operations.Length - 1; i >= 0; i--)
        {
            var current = operations[i];
            if (current is IReturnOperation or IThrowOperation ||
                current is IExpressionStatementOperation { Operation: IThrowOperation })
            {
                return true;
            }

            if (current is IBranchOperation branchOp)
            {
                if (branchOp.BranchKind == BranchKind.Continue ||
                    (branchOp.BranchKind == BranchKind.Break &&
                     switchExitLabel is not null &&
                     branchOp.Target is not null &&
                     !SymbolEqualityComparer.Default.Equals(branchOp.Target, switchExitLabel)))
                {
                    return true;
                }

                continue;
            }

            return false;
        }

        return false;
    }

    private static IOperation FindLocalDeclaringScope(IOperation contextOperation, ILocalSymbol targetLocal)
    {
        var root = contextOperation;
        while (root.Parent is not null)
        {
            root = root.Parent;
        }

        return TryFindDeclaratorScope(root, targetLocal, out var scope) ? scope : root;
    }

    private static bool TryFindDeclaratorScope(
        IOperation current,
        ILocalSymbol targetLocal,
        out IOperation declaringScope)
    {
        var matchesDeclarator =
            (current is IVariableDeclaratorOperation varDecl &&
             SymbolEqualityComparer.Default.Equals(varDecl.Symbol, targetLocal)) ||
            (current is IDeclarationPatternOperation patDecl &&
             SymbolEqualityComparer.Default.Equals(patDecl.DeclaredSymbol, targetLocal));

        if (matchesDeclarator)
        {
            for (var anc = current.Parent; anc is not null; anc = anc.Parent)
            {
                if (anc is IBlockOperation or ISwitchCaseOperation)
                {
                    declaringScope = anc;
                    return true;
                }
            }
        }

        foreach (var child in current.ChildOperations)
        {
            if (TryFindDeclaratorScope(child, targetLocal, out declaringScope))
            {
                return true;
            }
        }

        declaringScope = null!;
        return false;
    }

    private static bool IsOperationAncestorOf(IOperation ancestor, IOperation descendant)
    {
        for (var cur = descendant.Parent; cur is not null; cur = cur.Parent)
        {
            if (ReferenceEquals(cur, ancestor))
            {
                return true;
            }
        }

        return false;
    }

    private static ILoopOperation? FindOutermostEnclosingLoopWithinScope(IOperation declaringScope, IOperation descendant)
    {
        ILoopOperation? outermost = null;
        for (var cur = descendant.Parent; cur is not null && !ReferenceEquals(cur, declaringScope); cur = cur.Parent)
        {
            if (cur is ILoopOperation loopOp)
            {
                outermost = loopOp;
            }
        }

        return outermost;
    }

    private static bool IsLocalReadReference(ILocalReferenceOperation localRef)
    {
        if (localRef.Parent is ISimpleAssignmentOperation simpleAssign &&
            ReferenceEquals(simpleAssign.Target, localRef))
        {
            return false;
        }

        return true;
    }

    private static bool IsLocalReferencedInSubtreeAfter(
        IOperation subtree,
        int minSpanStart,
        ILocalSymbol targetLocal)
    {
        var stoppedByRedeclaration = false;
        return ScanSubtreeForReadAfter(subtree, minSpanStart, targetLocal, ref stoppedByRedeclaration);
    }

    private static bool ScanSubtreeForReadAfter(
        IOperation subtree,
        int minSpanStart,
        ILocalSymbol targetLocal,
        ref bool stoppedByRedeclaration)
    {
        if (stoppedByRedeclaration || subtree.Syntax.Span.End < minSpanStart)
        {
            return false;
        }

        if (subtree.Syntax.SpanStart >= minSpanStart)
        {
            if (subtree is IVariableDeclaratorOperation redecl &&
                SymbolEqualityComparer.Default.Equals(redecl.Symbol, targetLocal))
            {
                if (redecl.Initializer is not null &&
                    ScanSubtreeForReadAfter(redecl.Initializer, minSpanStart, targetLocal, ref stoppedByRedeclaration))
                {
                    return true;
                }

                stoppedByRedeclaration = true;
                return false;
            }

            if (subtree is ILocalReferenceOperation localRef &&
                SymbolEqualityComparer.Default.Equals(localRef.Local, targetLocal) &&
                IsLocalReadReference(localRef))
            {
                return true;
            }
        }

        foreach (var child in subtree.ChildOperations)
        {
            if (ScanSubtreeForReadAfter(child, minSpanStart, targetLocal, ref stoppedByRedeclaration))
            {
                return true;
            }

            if (stoppedByRedeclaration)
            {
                return false;
            }
        }

        return false;
    }

    private static bool IsLocalReadOutsideSpan(
        IOperation subtree,
        int excludedSpanStart,
        int excludedSpanEnd,
        ILocalSymbol targetLocal)
    {
        if (subtree is ILocalReferenceOperation localRef &&
            SymbolEqualityComparer.Default.Equals(localRef.Local, targetLocal) &&
            IsLocalReadReference(localRef))
        {
            var pos = localRef.Syntax.SpanStart;
            if (pos < excludedSpanStart || pos >= excludedSpanEnd)
            {
                return true;
            }
        }

        foreach (var child in subtree.ChildOperations)
        {
            if (IsLocalReadOutsideSpan(child, excludedSpanStart, excludedSpanEnd, targetLocal))
            {
                return true;
            }
        }

        return false;
    }

    private sealed class AliasInfo
    {
        public AliasInfo(
            string copyName,
            string sourceLabel,
            ITypeSymbol wrapperType,
            ISymbol? peerSymbol,
            bool externalOrSharedOrigin,
            IOperation? sourceOperation = null,
            bool isPostWriteBackResidual = false,
            IOperation? declaringScope = null,
            int residualCycleStart = -1,
            int residualCycleEnd = -1)
        {
            CopyName = copyName;
            SourceLabel = sourceLabel;
            WrapperType = wrapperType;
            PeerSymbol = peerSymbol;
            ExternalOrSharedOrigin = externalOrSharedOrigin;
            SourceOperation = sourceOperation;
            IsPostWriteBackResidual = isPostWriteBackResidual;
            DeclaringScope = declaringScope;
            ResidualCycleStart = residualCycleStart;
            ResidualCycleEnd = residualCycleEnd;
        }

        public string CopyName { get; }
        public string SourceLabel { get; }
        public ITypeSymbol WrapperType { get; }
        public ISymbol? PeerSymbol { get; }
        public bool ExternalOrSharedOrigin { get; }
        public IOperation? SourceOperation { get; }
        public bool IsPostWriteBackResidual { get; }
        public IOperation? DeclaringScope { get; }
        public int ResidualCycleStart { get; }
        public int ResidualCycleEnd { get; }

        public AliasInfo WithoutPeer() =>
            new(
                CopyName,
                SourceLabel,
                WrapperType,
                peerSymbol: null,
                ExternalOrSharedOrigin,
                SourceOperation,
                IsPostWriteBackResidual,
                DeclaringScope,
                ResidualCycleStart,
                ResidualCycleEnd);

        public AliasInfo AsPostWriteBackResidual(IOperation declaringScope, int cycleStart, int cycleEnd) =>
            new(
                CopyName,
                SourceLabel,
                WrapperType,
                PeerSymbol,
                ExternalOrSharedOrigin,
                SourceOperation,
                isPostWriteBackResidual: true,
                declaringScope: declaringScope,
                residualCycleStart: cycleStart,
                residualCycleEnd: cycleEnd);
    }

    private sealed class FlowState
    {
        private readonly Dictionary<ISymbol, AliasInfo> _aliases = new(SymbolEqualityComparer.Default);
        private readonly HashSet<ISymbol> _ownedFresh = new(SymbolEqualityComparer.Default);
        private readonly HashSet<ISymbol> _lazyBuffers = new(SymbolEqualityComparer.Default);
        private readonly Dictionary<IOperation, PendingWriteBackEntry> _pendingWriteBacks = new();

        public void RegisterPendingWriteBack(IOperation assignmentOp, ISymbol copySlot, AliasInfo postWriteBackAlias)
        {
            _pendingWriteBacks[assignmentOp] = new PendingWriteBackEntry(copySlot, postWriteBackAlias);
        }

        public bool TryConsumePendingWriteBack(IOperation assignmentOp, out ISymbol copySlot, out AliasInfo postWriteBackAlias)
        {
            if (_pendingWriteBacks.TryGetValue(assignmentOp, out var entry))
            {
                _pendingWriteBacks.Remove(assignmentOp);
                copySlot = entry.CopySlot;
                postWriteBackAlias = entry.PostWriteBackAlias;
                return true;
            }

            copySlot = null!;
            postWriteBackAlias = null!;
            return false;
        }

        public void DetachPendingWriteBacksFor(ISymbol slot)
        {
            List<IOperation>? toRemove = null;
            foreach (var kvp in _pendingWriteBacks)
            {
                if (SymbolEqualityComparer.Default.Equals(kvp.Value.CopySlot, slot))
                {
                    toRemove ??= new List<IOperation>();
                    toRemove.Add(kvp.Key);
                }
            }

            if (toRemove is not null)
            {
                for (var i = 0; i < toRemove.Count; i++)
                {
                    _pendingWriteBacks.Remove(toRemove[i]);
                }
            }
        }

        public void MarkLazyAllocatedBuffer(ISymbol slot)
        {
            _lazyBuffers.Add(slot);
        }

        public bool IsLazyAllocatedBuffer(ISymbol slot) =>
            _lazyBuffers.Contains(slot);

        public void SetAliased(ISymbol slot, AliasInfo info)
        {
            _ownedFresh.Remove(slot);
            _aliases[slot] = info;
        }

        public void SetFresh(ISymbol slot)
        {
            _aliases.Remove(slot);
            _ownedFresh.Add(slot);
        }

        public void ClearSlot(ISymbol slot)
        {
            _aliases.Remove(slot);
            _ownedFresh.Remove(slot);
        }

        public bool IsOwnedFresh(ISymbol slot)
        {
            if (!_ownedFresh.Contains(slot))
            {
                return false;
            }

            foreach (var kvp in _aliases)
            {
                if (kvp.Value.PeerSymbol is not null &&
                    SymbolEqualityComparer.Default.Equals(kvp.Value.PeerSymbol, slot))
                {
                    return false;
                }
            }

            return true;
        }

        public void DetachPeersReferencing(ISymbol overwrittenSlot)
        {
            List<ISymbol>? toRemove = null;
            List<KeyValuePair<ISymbol, AliasInfo>>? toUpdate = null;

            foreach (var kvp in _aliases)
            {
                if (kvp.Value.PeerSymbol is null ||
                    !SymbolEqualityComparer.Default.Equals(kvp.Value.PeerSymbol, overwrittenSlot))
                {
                    continue;
                }

                if (!kvp.Value.ExternalOrSharedOrigin)
                {
                    toRemove ??= new List<ISymbol>();
                    toRemove.Add(kvp.Key);
                }
                else
                {
                    toUpdate ??= new List<KeyValuePair<ISymbol, AliasInfo>>();
                    toUpdate.Add(new KeyValuePair<ISymbol, AliasInfo>(kvp.Key, kvp.Value.WithoutPeer()));
                }
            }

            if (toRemove is not null)
            {
                foreach (var sym in toRemove)
                {
                    _aliases.Remove(sym);
                    _ownedFresh.Add(sym);
                }
            }

            if (toUpdate is not null)
            {
                foreach (var item in toUpdate)
                {
                    _aliases[item.Key] = item.Value;
                }
            }
        }

        public bool TryGetAlias(ISymbol slot, out AliasInfo info) =>
            _aliases.TryGetValue(slot, out info!);

        public bool HasLiveAliasObservingStorage(
            IOperation unwrappedSource,
            IOperation originNode,
            ILocalSymbol copyLocal)
        {
            if (unwrappedSource is IFieldReferenceOperation fieldRef &&
                IsThisOrStaticFieldReference(fieldRef) &&
                _aliases.ContainsKey(fieldRef.Field))
            {
                return true;
            }

            var originEnd = originNode.Syntax.Span.End;
            foreach (var kvp in _aliases)
            {
                var aliasSlot = kvp.Key;
                if (SymbolEqualityComparer.Default.Equals(aliasSlot, copyLocal))
                {
                    continue;
                }

                var aliasInfo = kvp.Value;
                var observesSameStorage =
                    (unwrappedSource is IFieldReferenceOperation fRef &&
                     IsThisOrStaticFieldReference(fRef) &&
                     aliasInfo.PeerSymbol is not null &&
                     SymbolEqualityComparer.Default.Equals(aliasInfo.PeerSymbol, fRef.Field)) ||
                    (aliasInfo.SourceOperation is not null &&
                     ConflictsWithSourceStorage(aliasInfo.SourceOperation, unwrappedSource));

                if (!observesSameStorage)
                {
                    continue;
                }

                if (!aliasInfo.IsPostWriteBackResidual)
                {
                    return true;
                }

                if (aliasSlot is not ILocalSymbol residualLocal || aliasInfo.DeclaringScope is null)
                {
                    return true;
                }

                if (!IsOperationAncestorOf(aliasInfo.DeclaringScope, originNode))
                {
                    continue;
                }

                if (IsLocalReferencedInSubtreeAfter(aliasInfo.DeclaringScope, originEnd, residualLocal))
                {
                    return true;
                }

                if (FindOutermostEnclosingLoopWithinScope(aliasInfo.DeclaringScope, originNode) is { } outerLoop &&
                    IsLocalReadOutsideSpan(outerLoop, aliasInfo.ResidualCycleStart, aliasInfo.ResidualCycleEnd, residualLocal))
                {
                    return true;
                }
            }

            return false;
        }

        public bool TryFindPeerReferencing(ISymbol mutatedPeer, out ISymbol copySymbol, out AliasInfo info)
        {
            foreach (var kvp in _aliases)
            {
                if (kvp.Value.PeerSymbol is not null &&
                    SymbolEqualityComparer.Default.Equals(kvp.Value.PeerSymbol, mutatedPeer))
                {
                    copySymbol = kvp.Key;
                    info = kvp.Value;
                    return true;
                }
            }

            copySymbol = null!;
            info = null!;
            return false;
        }

        public bool IsEmpty =>
            _aliases.Count == 0 &&
            _ownedFresh.Count == 0 &&
            _lazyBuffers.Count == 0 &&
            _pendingWriteBacks.Count == 0;

        public bool HasSameTrackedState(FlowState other)
        {
            if (_aliases.Count != other._aliases.Count ||
                _ownedFresh.Count != other._ownedFresh.Count ||
                _lazyBuffers.Count != other._lazyBuffers.Count ||
                _pendingWriteBacks.Count != other._pendingWriteBacks.Count)
            {
                return false;
            }

            foreach (var kvp in _aliases)
            {
                if (!other._aliases.TryGetValue(kvp.Key, out var otherInfo) ||
                    !Equals(kvp.Value, otherInfo))
                {
                    return false;
                }
            }

            foreach (var sym in _ownedFresh)
            {
                if (!other._ownedFresh.Contains(sym))
                {
                    return false;
                }
            }

            foreach (var sym in _lazyBuffers)
            {
                if (!other._lazyBuffers.Contains(sym))
                {
                    return false;
                }
            }

            foreach (var kvp in _pendingWriteBacks)
            {
                if (!other._pendingWriteBacks.TryGetValue(kvp.Key, out var otherWb) ||
                    !Equals(kvp.Value, otherWb))
                {
                    return false;
                }
            }

            return true;
        }

        public FlowState Clone()
        {
            var copy = new FlowState();
            if (IsEmpty)
            {
                return copy;
            }
            foreach (var kvp in _aliases)
            {
                copy._aliases[kvp.Key] = kvp.Value;
            }

            foreach (var sym in _ownedFresh)
            {
                copy._ownedFresh.Add(sym);
            }

            foreach (var sym in _lazyBuffers)
            {
                copy._lazyBuffers.Add(sym);
            }

            foreach (var kvp in _pendingWriteBacks)
            {
                copy._pendingWriteBacks[kvp.Key] = kvp.Value;
            }

            return copy;
        }

        public void MergeFrom(FlowState other)
        {
            foreach (var kvp in other._aliases)
            {
                if (!_aliases.ContainsKey(kvp.Key))
                {
                    _aliases[kvp.Key] = kvp.Value;
                }
                _ownedFresh.Remove(kvp.Key);
            }

            foreach (var kvp in other._pendingWriteBacks)
            {
                if (!_pendingWriteBacks.ContainsKey(kvp.Key))
                {
                    _pendingWriteBacks[kvp.Key] = kvp.Value;
                }
            }

            _ownedFresh.IntersectWith(other._ownedFresh);
            _lazyBuffers.IntersectWith(other._lazyBuffers);
            foreach (var aliasedKey in _aliases.Keys)
            {
                _ownedFresh.Remove(aliasedKey);
            }
        }

        public void ReplaceWith(FlowState other)
        {
            _aliases.Clear();
            foreach (var kvp in other._aliases)
            {
                _aliases[kvp.Key] = kvp.Value;
            }

            _ownedFresh.Clear();
            foreach (var sym in other._ownedFresh)
            {
                _ownedFresh.Add(sym);
            }

            _lazyBuffers.Clear();
            foreach (var sym in other._lazyBuffers)
            {
                _lazyBuffers.Add(sym);
            }

            _pendingWriteBacks.Clear();
            foreach (var kvp in other._pendingWriteBacks)
            {
                _pendingWriteBacks[kvp.Key] = kvp.Value;
            }
        }
    }

    private sealed class BranchStateTracker
    {
        private readonly Dictionary<ILabelSymbol, FlowState> _byLabel = new(SymbolEqualityComparer.Default);

        public void Record(ILabelSymbol label, FlowState state)
        {
            if (_byLabel.TryGetValue(label, out var existing))
            {
                existing.MergeFrom(state);
            }
            else
            {
                _byLabel[label] = state.Clone();
            }
        }

        public bool TryTake(ILabelSymbol? label, out FlowState taken)
        {
            if (label is not null && _byLabel.TryGetValue(label, out var existing))
            {
                _byLabel.Remove(label);
                taken = existing;
                return true;
            }

            taken = null!;
            return false;
        }
    }

    private sealed class ReportTracker
    {
        private readonly HashSet<ISymbol> _reportedSymbols = new(SymbolEqualityComparer.Default);
        private readonly HashSet<Location> _reportedFreshBoxLocations = new();

        public bool TryAddSymbol(ISymbol symbol) => _reportedSymbols.Add(symbol);
        public bool TryAddFreshBoxLocation(Location location) => _reportedFreshBoxLocations.Add(location);
    }

    private readonly struct PendingWriteBackEntry
    {
        public PendingWriteBackEntry(ISymbol copySlot, AliasInfo postWriteBackAlias)
        {
            CopySlot = copySlot;
            PostWriteBackAlias = postWriteBackAlias;
        }

        public ISymbol CopySlot { get; }
        public AliasInfo PostWriteBackAlias { get; }
    }
}
