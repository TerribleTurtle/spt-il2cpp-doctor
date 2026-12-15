using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace SptIl2CppDoctor.Analyzers;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class Il2CppThreadScopeAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(DiagnosticDescriptors.Sptil019UndisposedIl2CppThreadScope);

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
            if (!Il2CppSymbols.ReferencesBepInExIl2Cpp(compilationContext.Compilation) ||
                CoexistencePolicy.ShouldDeferOverlappingRules(compilationContext))
            {
                return;
            }

            compilationContext.RegisterOperationAction(
                AnalyzeInvocation,
                OperationKind.Invocation);
        });
    }

    private static void AnalyzeInvocation(OperationAnalysisContext context)
    {
        var invocation = (IInvocationOperation)context.Operation;
        var targetMethod = invocation.TargetMethod;
        if (!targetMethod.IsStatic ||
            targetMethod.Parameters.Length != 0 ||
            !string.Equals(targetMethod.Name, "AttachToIl2Cpp", StringComparison.Ordinal) ||
            !Il2CppSymbols.IsExactType(targetMethod.ContainingType, "SPTushonka.Reflection.Il2Cpp", "MainThread"))
        {
            return;
        }

        if (IsScopeDisposedOrEscaped(invocation, out var trackedLocalName))
        {
            return;
        }

        var reason = trackedLocalName is not null
            ? $"is stored in non-'using' local '{trackedLocalName}' without calling '.Dispose()' or returning the scope"
            : "is discarded without disposal";

        var message =
            $"Scope returned by 'MainThread.AttachToIl2Cpp()' {reason}; leaving a CLR worker thread attached to IL2CPP hangs game shutdown APCs — wrap the call in 'using var scope = MainThread.AttachToIl2Cpp();' or dispose/return the scope";

        context.ReportDiagnostic(
            Diagnostic.Create(
                DiagnosticDescriptors.Sptil019UndisposedIl2CppThreadScope,
                invocation.Syntax.GetLocation(),
                message));
    }

    private static bool IsScopeDisposedOrEscaped(IInvocationOperation originInvocation, out string? primaryLocalName)
    {
        primaryLocalName = null;

        Dictionary<ILocalSymbol, List<ILocalReferenceOperation>>? localReferences = null;
        var visitedOps = new HashSet<IOperation>();
        var visitedLocals = new HashSet<ILocalSymbol>(SymbolEqualityComparer.Default);
        var valueQueue = new Queue<(IOperation Op, bool IncludeNullableValue)>();
        var localQueue = new Queue<ILocalSymbol>();

        visitedOps.Add(originInvocation);
        valueQueue.Enqueue((originInvocation, false));

        while (valueQueue.Count > 0 || localQueue.Count > 0)
        {
            while (valueQueue.Count > 0)
            {
                var (startOp, includeNullableValue) = valueQueue.Dequeue();
                var current = WalkUpValueFlow(startOp, includeNullableValue);
                var parent = current.Parent;
                if (parent is null)
                {
                    continue;
                }

                // 1. Directly disposed via `using (...)`, `.Dispose()`, or `?.Dispose()`
                if (parent is IUsingOperation usingOp && usingOp.Resources == current)
                {
                    return true;
                }

                if (parent is IInvocationOperation parentInvocation &&
                    parentInvocation.Instance == current &&
                    IsDisposeMethod(parentInvocation.TargetMethod))
                {
                    return true;
                }

                if (parent is IConditionalAccessOperation condAccess &&
                    condAccess.Operation == current &&
                    IsConditionalDispose(condAccess.WhenNotNull))
                {
                    return true;
                }

                // 2. Directly returned, yielded, or ownership-transferred
                if (parent is IReturnOperation retOp && retOp.ReturnedValue == current)
                {
                    return true;
                }

                if (parent is IArgumentOperation or
                    ITupleOperation or
                    IArrayInitializerOperation or
                    IMemberInitializerOperation or
                    ICollectionExpressionOperation or
                    IAnonymousObjectCreationOperation or
                    IFieldInitializerOperation or
                    IPropertyInitializerOperation)
                {
                    return true;
                }

                // 3. Assignment expression (`lhs = rhs` or `lhs ??= rhs`):
                //    The assignment expression itself evaluates to the assigned value (e.g. `using (scope = ...)` or `return scope = ...;`),
                //    and its target may also store or transfer ownership.
                if (parent is ISimpleAssignmentOperation assignment && assignment.Value == current)
                {
                    if (visitedOps.Add(assignment))
                    {
                        valueQueue.Enqueue((assignment, includeNullableValue));
                    }

                    if (assignment.Target is IDiscardOperation)
                    {
                        continue;
                    }

                    if (assignment.Target is ILocalReferenceOperation assignedLocal)
                    {
                        primaryLocalName ??= assignedLocal.Local.Name;
                        if (visitedLocals.Add(assignedLocal.Local))
                        {
                            localQueue.Enqueue(assignedLocal.Local);
                        }

                        continue;
                    }

                    // Assigned to field, property, out/ref parameter, or array element -> ownership transferred
                    return true;
                }

                if (parent is ICoalesceAssignmentOperation coalesceAssignment && coalesceAssignment.Value == current)
                {
                    if (visitedOps.Add(coalesceAssignment))
                    {
                        valueQueue.Enqueue((coalesceAssignment, includeNullableValue));
                    }

                    if (coalesceAssignment.Target is ILocalReferenceOperation assignedLocal)
                    {
                        primaryLocalName ??= assignedLocal.Local.Name;
                        if (visitedLocals.Add(assignedLocal.Local))
                        {
                            localQueue.Enqueue(assignedLocal.Local);
                        }

                        continue;
                    }

                    return true;
                }

                // 4. Local variable declaration (`using var ...` vs plain `var ...`)
                if (parent is IVariableInitializerOperation varInit &&
                    varInit.Parent is IVariableDeclaratorOperation declarator)
                {
                    if (IsUsingDeclarationOrStatement(declarator))
                    {
                        return true;
                    }

                    primaryLocalName ??= declarator.Symbol.Name;
                    if (visitedLocals.Add(declarator.Symbol))
                    {
                        localQueue.Enqueue(declarator.Symbol);
                    }

                    continue;
                }

                // 5. Pattern matching binding the scope value (`if (scope is { } s) s.Dispose();`, `switch (scope) { case IDisposable d: ... }`)
                if (parent is IIsPatternOperation isPattern && isPattern.Value == current)
                {
                    EnqueueValuePatternLocals(isPattern.Pattern, visitedLocals, localQueue, ref primaryLocalName);
                    continue;
                }

                if (parent is ISwitchOperation switchOp && switchOp.Value == current)
                {
                    foreach (var switchCase in switchOp.Cases)
                    {
                        foreach (var clause in switchCase.Clauses)
                        {
                            if (clause is IPatternCaseClauseOperation patternClause)
                            {
                                EnqueueValuePatternLocals(patternClause.Pattern, visitedLocals, localQueue, ref primaryLocalName);
                            }
                        }
                    }

                    continue;
                }

                if (parent is ISwitchExpressionOperation switchExpr && switchExpr.Value == current)
                {
                    foreach (var arm in switchExpr.Arms)
                    {
                        EnqueueValuePatternLocals(arm.Pattern, visitedLocals, localQueue, ref primaryLocalName);
                    }
                }
            }

            while (localQueue.Count > 0)
            {
                localReferences ??= IndexLocalReferences(GetExecutableRoot(originInvocation));
                var currentLocal = localQueue.Dequeue();
                if (!localReferences.TryGetValue(currentLocal, out var refs))
                {
                    continue;
                }

                foreach (var localRef in refs)
                {
                    // Ignore LHS assignment targets writing into the local
                    if ((localRef.Parent is ISimpleAssignmentOperation lhsAssign && lhsAssign.Target == localRef) ||
                        (localRef.Parent is ICoalesceAssignmentOperation lhsCoalesce && lhsCoalesce.Target == localRef))
                    {
                        continue;
                    }

                    if (visitedOps.Add(localRef))
                    {
                        valueQueue.Enqueue((localRef, true));
                    }
                }
            }
        }

        return false;
    }

    private static Dictionary<ILocalSymbol, List<ILocalReferenceOperation>> IndexLocalReferences(IOperation root)
    {
        var map = new Dictionary<ILocalSymbol, List<ILocalReferenceOperation>>(SymbolEqualityComparer.Default);
        foreach (var op in root.Descendants())
        {
            if (op is ILocalReferenceOperation localRef)
            {
                if (!map.TryGetValue(localRef.Local, out var list))
                {
                    list = new List<ILocalReferenceOperation>(2);
                    map[localRef.Local] = list;
                }

                list.Add(localRef);
            }
        }

        return map;
    }

    private static void EnqueueValuePatternLocals(
        IPatternOperation pattern,
        HashSet<ILocalSymbol> visitedLocals,
        Queue<ILocalSymbol> localQueue,
        ref string? primaryLocalName)
    {
        if (pattern is IDeclarationPatternOperation { DeclaredSymbol: ILocalSymbol declLocal })
        {
            primaryLocalName ??= declLocal.Name;
            if (visitedLocals.Add(declLocal))
            {
                localQueue.Enqueue(declLocal);
            }

            return;
        }

        if (pattern is IRecursivePatternOperation { DeclaredSymbol: ILocalSymbol recLocal })
        {
            primaryLocalName ??= recLocal.Name;
            if (visitedLocals.Add(recLocal))
            {
                localQueue.Enqueue(recLocal);
            }

            return;
        }

        if (pattern is IBinaryPatternOperation binaryPattern)
        {
            EnqueueValuePatternLocals(binaryPattern.LeftPattern, visitedLocals, localQueue, ref primaryLocalName);
            EnqueueValuePatternLocals(binaryPattern.RightPattern, visitedLocals, localQueue, ref primaryLocalName);
        }
    }

    private static IOperation WalkUpValueFlow(IOperation start, bool includeNullableValue)
    {
        var current = start;
        while (current.Parent is { } parent)
        {
            if (parent is IConversionOperation or IParenthesizedOperation)
            {
                current = parent;
                continue;
            }

            if (includeNullableValue &&
                parent is IPropertyReferenceOperation propRef &&
                propRef.Instance == current &&
                string.Equals(propRef.Property.Name, "Value", StringComparison.Ordinal) &&
                propRef.Property.ContainingType is { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T })
            {
                current = parent;
                continue;
            }

            if (parent is IConditionalOperation cond &&
                (cond.WhenTrue == current || cond.WhenFalse == current))
            {
                current = parent;
                continue;
            }

            if (parent is ICoalesceOperation)
            {
                current = parent;
                continue;
            }

            if (parent is ISwitchExpressionArmOperation arm &&
                arm.Value == current &&
                arm.Parent is ISwitchExpressionOperation switchExpr)
            {
                current = switchExpr;
                continue;
            }

            break;
        }

        return current;
    }

    private static bool IsUsingDeclarationOrStatement(IVariableDeclaratorOperation declarator)
    {
        if (declarator.Parent is not IVariableDeclarationOperation decl)
        {
            return false;
        }

        if (decl.Parent is IUsingDeclarationOperation)
        {
            return true;
        }

        if (decl.Parent is IUsingOperation directUsing && directUsing.Resources == decl)
        {
            return true;
        }

        if (decl.Parent is IVariableDeclarationGroupOperation declGroup)
        {
            if (declGroup.Parent is IUsingDeclarationOperation)
            {
                return true;
            }

            if (declGroup.Parent is IUsingOperation groupUsing && groupUsing.Resources == declGroup)
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsDisposeMethod(IMethodSymbol method)
    {
        if (method.Parameters.Length != 0)
        {
            return false;
        }

        if (string.Equals(method.Name, "Dispose", StringComparison.Ordinal))
        {
            return true;
        }

        foreach (var explicitImpl in method.ExplicitInterfaceImplementations)
        {
            if (string.Equals(explicitImpl.Name, "Dispose", StringComparison.Ordinal) &&
                Il2CppSymbols.IsExactType(explicitImpl.ContainingType, "System", "IDisposable"))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsConditionalDispose(IOperation whenNotNull)
    {
        var current = whenNotNull;
        while (current is IConversionOperation or IParenthesizedOperation)
        {
            current = current is IConversionOperation conv
                ? conv.Operand
                : ((IParenthesizedOperation)current).Operand;
        }

        if (current is not IInvocationOperation inv || !IsDisposeMethod(inv.TargetMethod) || inv.Instance is null)
        {
            return false;
        }

        var instance = inv.Instance;
        while (instance is IConversionOperation or IParenthesizedOperation)
        {
            instance = instance is IConversionOperation conv
                ? conv.Operand
                : ((IParenthesizedOperation)instance).Operand;
        }

        return instance is IConditionalAccessInstanceOperation;
    }

    private static IOperation GetExecutableRoot(IOperation operation)
    {
        var current = operation;
        while (current.Parent is not null)
        {
            current = current.Parent;
        }

        return current;
    }
}
