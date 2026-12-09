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
        var reportedSymbols = new HashSet<ISymbol>(SymbolEqualityComparer.Default);

        foreach (var block in context.OperationBlocks)
        {
            WalkOperation(block, context, state, reportedSymbols);
        }
    }

    private static void WalkOperation(
        IOperation? operation,
        OperationBlockAnalysisContext context,
        FlowState state,
        HashSet<ISymbol> reportedSymbols)
    {
        if (operation is null)
        {
            return;
        }

        context.CancellationToken.ThrowIfCancellationRequested();

        switch (operation)
        {
            case IAnonymousFunctionOperation anonymousFn:
                WalkOperation(anonymousFn.Body, context, state.Clone(), reportedSymbols);
                return;

            case ILocalFunctionOperation localFn:
                WalkOperation(localFn.Body, context, state.Clone(), reportedSymbols);
                return;

            case IVariableDeclaratorOperation declarator:
                HandleVariableDeclarator(declarator, context, state, reportedSymbols);
                return;

            case ISimpleAssignmentOperation simpleAssign:
                HandleAssignment(simpleAssign.Target, simpleAssign.Value, isCompound: false, simpleAssign.Syntax.GetLocation(), context, state, reportedSymbols);
                return;

            case ICompoundAssignmentOperation compoundAssign:
                HandleAssignment(compoundAssign.Target, compoundAssign.Value, isCompound: true, compoundAssign.Syntax.GetLocation(), context, state, reportedSymbols);
                return;

            case ICoalesceAssignmentOperation coalesceAssign:
                HandleCoalesceAssignment(coalesceAssign, context, state, reportedSymbols);
                return;

            case IIncrementOrDecrementOperation incOrDec:
                WalkOperation(incOrDec.Target, context, state, reportedSymbols);
                if (TryGetMutatedWrapperRoot(incOrDec.Target, out var incRoot, out var incMember))
                {
                    CheckAndReportMutation(context, state, reportedSymbols, incRoot, incMember, incOrDec.Syntax.GetLocation());
                }
                return;

            case IInvocationOperation invocation:
                HandleInvocation(invocation, context, state, reportedSymbols);
                return;

            case IConditionalOperation conditional:
                HandleConditional(conditional, context, state, reportedSymbols);
                return;

            case ISwitchOperation switchOp:
                HandleSwitch(switchOp, context, state, reportedSymbols);
                return;

            case IWhileLoopOperation whileLoop:
                HandleWhileLoop(whileLoop, context, state, reportedSymbols);
                return;

            case IForLoopOperation forLoop:
                HandleForLoop(forLoop, context, state, reportedSymbols);
                return;

            case IForEachLoopOperation forEachLoop:
                HandleForEachLoop(forEachLoop, context, state, reportedSymbols);
                return;

            case ITryOperation tryOp:
                HandleTry(tryOp, context, state, reportedSymbols);
                return;
        }

        foreach (var child in operation.ChildOperations)
        {
            WalkOperation(child, context, state, reportedSymbols);
        }
    }

    private static void HandleVariableDeclarator(
        IVariableDeclaratorOperation declarator,
        OperationBlockAnalysisContext context,
        FlowState state,
        HashSet<ISymbol> reportedSymbols)
    {
        var initializerValue = declarator.Initializer?.Value;
        if (initializerValue is not null)
        {
            WalkOperation(initializerValue, context, state, reportedSymbols);
        }

        var local = declarator.Symbol;
        if (!Il2CppSymbols.IsNonBlittableIl2CppStructWrapper(local.Type))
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

            state.SetAliased(local, new AliasInfo(local.Name, sourceLabel, local.Type, peerSymbol, externalShared));
        }
        else
        {
            state.SetFresh(local);
        }
    }

    private static void HandleAssignment(
        IOperation target,
        IOperation value,
        bool isCompound,
        Location location,
        OperationBlockAnalysisContext context,
        FlowState state,
        HashSet<ISymbol> reportedSymbols)
    {
        WalkOperation(value, context, state, reportedSymbols);

        if (!isCompound && TryGetTrackedVariableSlot(target, out var slotSymbol, out var slotName, out var slotType))
        {
            if (target is IFieldReferenceOperation { Instance: not null } fieldTarget)
            {
                WalkOperation(fieldTarget.Instance, context, state, reportedSymbols);
            }

            state.DetachPeersReferencing(slotSymbol);

            if (TryClassifyAliasedSource(value, context.Compilation, state, out var peerSymbol, out var sourceLabel, out var externalShared))
            {
                state.SetAliased(slotSymbol, new AliasInfo(slotName, sourceLabel, slotType, peerSymbol, externalShared));
            }
            else
            {
                state.SetFresh(slotSymbol);
            }

            return;
        }

        WalkOperation(target, context, state, reportedSymbols);

        if (TryGetMutatedWrapperRoot(target, out var mutatedRoot, out var memberName))
        {
            CheckAndReportMutation(context, state, reportedSymbols, mutatedRoot, memberName, location);
        }
    }

    private static void HandleCoalesceAssignment(
        ICoalesceAssignmentOperation coalesceAssign,
        OperationBlockAnalysisContext context,
        FlowState state,
        HashSet<ISymbol> reportedSymbols)
    {
        WalkOperation(coalesceAssign.Value, context, state, reportedSymbols);

        if (TryGetTrackedVariableSlot(coalesceAssign.Target, out var slotSymbol, out _, out _))
        {
            if (coalesceAssign.Target is IFieldReferenceOperation { Instance: not null } fieldTarget)
            {
                WalkOperation(fieldTarget.Instance, context, state, reportedSymbols);
            }

            if (UnwrapWrapperConversions(coalesceAssign.Value) is IObjectCreationOperation)
            {
                state.MarkLazyAllocatedBuffer(slotSymbol);
            }

            return;
        }

        WalkOperation(coalesceAssign.Target, context, state, reportedSymbols);
        if (TryGetMutatedWrapperRoot(coalesceAssign.Target, out var mutatedRoot, out var memberName))
        {
            CheckAndReportMutation(context, state, reportedSymbols, mutatedRoot, memberName, coalesceAssign.Syntax.GetLocation());
        }
    }

    private static void HandleInvocation(
        IInvocationOperation invocation,
        OperationBlockAnalysisContext context,
        FlowState state,
        HashSet<ISymbol> reportedSymbols)
    {
        WalkOperation(invocation.Instance, context, state, reportedSymbols);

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

            WalkOperation(argument.Value, context, state, reportedSymbols);

            if (refKind is RefKind.Ref or RefKind.Out &&
                TryGetMutatedWrapperRoot(argument.Value, out var refMutatedRoot, out var refMemberName))
            {
                CheckAndReportMutation(context, state, reportedSymbols, refMutatedRoot, refMemberName, argument.Syntax.GetLocation());
            }
        }

        if (invocation.TargetMethod.MethodKind == MethodKind.PropertySet &&
            invocation.Instance is not null &&
            TryGetWrapperRootSymbol(invocation.Instance, out var setterRoot))
        {
            var propName = invocation.TargetMethod.AssociatedSymbol?.Name ?? invocation.TargetMethod.Name;
            CheckAndReportMutation(context, state, reportedSymbols, setterRoot, propName, invocation.Syntax.GetLocation());
        }
    }

    private static void HandleConditional(
        IConditionalOperation conditional,
        OperationBlockAnalysisContext context,
        FlowState state,
        HashSet<ISymbol> reportedSymbols)
    {
        WalkOperation(conditional.Condition, context, state, reportedSymbols);

        var trueState = state.Clone();
        var falseState = state.Clone();

        WalkOperation(conditional.WhenTrue, context, trueState, reportedSymbols);
        if (conditional.WhenFalse is not null)
        {
            WalkOperation(conditional.WhenFalse, context, falseState, reportedSymbols);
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
        HashSet<ISymbol> reportedSymbols)
    {
        WalkOperation(switchOp.Value, context, state, reportedSymbols);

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
                WalkOperation(bodyOp, context, caseState, reportedSymbols);
            }

            if (!CaseEndsWithReturnOrThrow(switchCase.Body))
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

    private static void HandleWhileLoop(
        IWhileLoopOperation whileLoop,
        OperationBlockAnalysisContext context,
        FlowState state,
        HashSet<ISymbol> reportedSymbols)
    {
        var entryState = state.Clone();

        if (whileLoop.ConditionIsTop)
        {
            WalkOperation(whileLoop.Condition, context, state, reportedSymbols);
        }

        WalkOperation(whileLoop.Body, context, state, reportedSymbols);

        if (!whileLoop.ConditionIsTop)
        {
            WalkOperation(whileLoop.Condition, context, state, reportedSymbols);
        }

        // Second pass over loop body to catch back-edge uncloned aliases mutated on iteration >= 2
        var secondPassState = entryState.Clone();
        secondPassState.MergeFrom(state);
        if (whileLoop.ConditionIsTop)
        {
            WalkOperation(whileLoop.Condition, context, secondPassState, reportedSymbols);
        }

        WalkOperation(whileLoop.Body, context, secondPassState, reportedSymbols);
        if (!whileLoop.ConditionIsTop)
        {
            WalkOperation(whileLoop.Condition, context, secondPassState, reportedSymbols);
        }

        secondPassState.MergeFrom(entryState);
        state.ReplaceWith(secondPassState);
    }

    private static void HandleForLoop(
        IForLoopOperation forLoop,
        OperationBlockAnalysisContext context,
        FlowState state,
        HashSet<ISymbol> reportedSymbols)
    {
        foreach (var beforeOp in forLoop.Before)
        {
            WalkOperation(beforeOp, context, state, reportedSymbols);
        }

        var entryState = state.Clone();
        WalkOperation(forLoop.Condition, context, state, reportedSymbols);
        WalkOperation(forLoop.Body, context, state, reportedSymbols);
        foreach (var atEndOp in forLoop.AtLoopBottom)
        {
            WalkOperation(atEndOp, context, state, reportedSymbols);
        }

        var secondPassState = entryState.Clone();
        secondPassState.MergeFrom(state);
        WalkOperation(forLoop.Condition, context, secondPassState, reportedSymbols);
        WalkOperation(forLoop.Body, context, secondPassState, reportedSymbols);
        foreach (var atEndOp in forLoop.AtLoopBottom)
        {
            WalkOperation(atEndOp, context, secondPassState, reportedSymbols);
        }

        secondPassState.MergeFrom(entryState);
        state.ReplaceWith(secondPassState);
    }

    private static void HandleForEachLoop(
        IForEachLoopOperation forEachLoop,
        OperationBlockAnalysisContext context,
        FlowState state,
        HashSet<ISymbol> reportedSymbols)
    {
        WalkOperation(forEachLoop.Collection, context, state, reportedSymbols);

        var entryState = state.Clone();
        BindForEachLoopControlVariable(forEachLoop, context.Compilation, state);
        WalkOperation(forEachLoop.Body, context, state, reportedSymbols);

        var secondPassState = entryState.Clone();
        secondPassState.MergeFrom(state);
        BindForEachLoopControlVariable(forEachLoop, context.Compilation, secondPassState);
        WalkOperation(forEachLoop.Body, context, secondPassState, reportedSymbols);

        secondPassState.MergeFrom(entryState);
        state.ReplaceWith(secondPassState);
    }

    private static void BindForEachLoopControlVariable(
        IForEachLoopOperation forEachLoop,
        Compilation compilation,
        FlowState state)
    {
        if (forEachLoop.LoopControlVariable is IVariableDeclaratorOperation { Symbol: var loopLocal } &&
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
        HashSet<ISymbol> reportedSymbols)
    {
        var entryState = state.Clone();
        WalkOperation(tryOp.Body, context, state, reportedSymbols);
        var postTry = state.Clone();

        var beforeFinally = postTry.Clone();
        foreach (var catchClause in tryOp.Catches)
        {
            var catchState = entryState.Clone();
            catchState.MergeFrom(postTry);
            WalkOperation(catchClause, context, catchState, reportedSymbols);
            if (!EndsWithDefiniteJump(catchClause.Handler))
            {
                beforeFinally.MergeFrom(catchState);
            }
        }

        if (tryOp.Finally is not null)
        {
            WalkOperation(tryOp.Finally, context, beforeFinally, reportedSymbols);
        }

        state.ReplaceWith(beforeFinally);
    }

    private static void CheckAndReportMutation(
        OperationBlockAnalysisContext context,
        FlowState state,
        HashSet<ISymbol> reportedSymbols,
        ISymbol mutatedRoot,
        string memberName,
        Location location)
    {
        if (state.TryGetAlias(mutatedRoot, out var directAlias))
        {
            if (!reportedSymbols.Add(mutatedRoot))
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
            if (!reportedSymbols.Add(peerCopySymbol))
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

            default:
                return false;
        }
    }

    private static bool IsFreshBoxingIl2CppPropertyOrIndexer(IPropertySymbol property, Compilation compilation)
    {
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

    private static bool EndsWithDefiniteJump(IOperation? operation)
    {
        return operation switch
        {
            IReturnOperation or IThrowOperation or IBranchOperation => true,
            IExpressionStatementOperation { Operation: IThrowOperation } => true,
            IBlockOperation block => BlockEndsWithDefiniteJump(block.Operations),
            _ => false,
        };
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

    private static bool CaseEndsWithReturnOrThrow(ImmutableArray<IOperation> operations)
    {
        for (var i = operations.Length - 1; i >= 0; i--)
        {
            var current = operations[i];
            if (current is IReturnOperation or IThrowOperation ||
                current is IExpressionStatementOperation { Operation: IThrowOperation })
            {
                return true;
            }

            if (current is IBranchOperation)
            {
                continue;
            }

            return false;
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
            bool externalOrSharedOrigin)
        {
            CopyName = copyName;
            SourceLabel = sourceLabel;
            WrapperType = wrapperType;
            PeerSymbol = peerSymbol;
            ExternalOrSharedOrigin = externalOrSharedOrigin;
        }

        public string CopyName { get; }
        public string SourceLabel { get; }
        public ITypeSymbol WrapperType { get; }
        public ISymbol? PeerSymbol { get; }
        public bool ExternalOrSharedOrigin { get; }

        public AliasInfo WithoutPeer() =>
            new(CopyName, SourceLabel, WrapperType, peerSymbol: null, ExternalOrSharedOrigin);
    }

    private sealed class FlowState
    {
        private readonly Dictionary<ISymbol, AliasInfo> _aliases = new(SymbolEqualityComparer.Default);
        private readonly HashSet<ISymbol> _ownedFresh = new(SymbolEqualityComparer.Default);
        private readonly HashSet<ISymbol> _lazyBuffers = new(SymbolEqualityComparer.Default);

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

        public FlowState Clone()
        {
            var copy = new FlowState();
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
        }
    }
}
