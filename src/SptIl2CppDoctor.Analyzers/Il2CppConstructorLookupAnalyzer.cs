using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace SptIl2CppDoctor.Analyzers;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class Il2CppConstructorLookupAnalyzer : DiagnosticAnalyzer
{
    private static readonly ImmutableHashSet<string> UnfilteredLinqSelectors = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        "First",
        "FirstOrDefault",
        "Single",
        "SingleOrDefault");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        ImmutableArray.Create(DiagnosticDescriptors.Sptil034UnfilteredIl2CppConstructorLookup);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterCompilationStartAction(static compilationContext =>
        {
            if (!Il2CppSymbols.ReferencesBepInExIl2Cpp(compilationContext.Compilation))
            {
                return;
            }

            var lazyPrivateProbe = new Lazy<CSharpCompilation>(
                () => Il2CppSymbols.CreatePrivateMetadataProbe(compilationContext.Compilation),
                LazyThreadSafetyMode.ExecutionAndPublication);

            compilationContext.RegisterOperationAction(
                opContext => AnalyzeLinqSelector(opContext, lazyPrivateProbe),
                OperationKind.Invocation);

            compilationContext.RegisterOperationAction(
                opContext => AnalyzeArrayElementAccess(opContext, lazyPrivateProbe),
                OperationKind.ArrayElementReference);

            compilationContext.RegisterOperationAction(
                opContext => AnalyzeListIndexerAccess(opContext, lazyPrivateProbe),
                OperationKind.PropertyReference);
        });
    }

    private static void AnalyzeLinqSelector(
        OperationAnalysisContext context,
        Lazy<CSharpCompilation> lazyPrivateProbe)
    {
        if (context.Operation is not IInvocationOperation invocation)
        {
            return;
        }

        var method = invocation.TargetMethod;
        if (!UnfilteredLinqSelectors.Contains(method.Name) ||
            !Il2CppSymbols.IsExactType(method.ContainingType, "System.Linq", "Enumerable"))
        {
            return;
        }

        // Only flag the predicate-less overload: Enumerable.First/Single(source) -> 1 parameter.
        if (method.Parameters.Length != 1 || invocation.Arguments.Length != 1)
        {
            return;
        }

        if (!TryResolveUnfilteredIl2CppConstructorSource(
                invocation.Arguments[0].Value,
                context.Compilation,
                lazyPrivateProbe,
                out var targetType,
                out var lookupDisplay))
        {
            return;
        }

        Report(context, invocation.Syntax.GetLocation(), targetType, lookupDisplay, $".{method.Name}()");
    }

    private static void AnalyzeArrayElementAccess(
        OperationAnalysisContext context,
        Lazy<CSharpCompilation> lazyPrivateProbe)
    {
        if (context.Operation is not IArrayElementReferenceOperation elemRef ||
            elemRef.Indices.Length != 1 ||
            elemRef.Indices[0].ConstantValue is not { HasValue: true, Value: 0 })
        {
            return;
        }

        if (!TryResolveUnfilteredIl2CppConstructorSource(
                elemRef.ArrayReference,
                context.Compilation,
                lazyPrivateProbe,
                out var targetType,
                out var lookupDisplay))
        {
            return;
        }

        Report(context, elemRef.Syntax.GetLocation(), targetType, lookupDisplay, "[0]");
    }

    private static void AnalyzeListIndexerAccess(
        OperationAnalysisContext context,
        Lazy<CSharpCompilation> lazyPrivateProbe)
    {
        if (context.Operation is not IPropertyReferenceOperation propRef ||
            !propRef.Property.IsIndexer ||
            propRef.Instance is null ||
            propRef.Arguments.Length != 1 ||
            propRef.Arguments[0].Value.ConstantValue is not { HasValue: true, Value: 0 })
        {
            return;
        }

        if (!TryResolveUnfilteredIl2CppConstructorSource(
                propRef.Instance,
                context.Compilation,
                lazyPrivateProbe,
                out var targetType,
                out var lookupDisplay))
        {
            return;
        }

        Report(context, propRef.Syntax.GetLocation(), targetType, lookupDisplay, "[0]");
    }

    private static void Report(
        OperationAnalysisContext context,
        Location location,
        INamedTypeSymbol targetType,
        string lookupDisplay,
        string selectorDisplay)
    {
        var typeDisplay = targetType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
        var message =
            $"Unfiltered '{lookupDisplay}{selectorDisplay}' on generated IL2CPP wrapper '{typeDisplay}' collides with Il2CppInterop's synthetic '{typeDisplay}(IntPtr)' pointer constructor (causing .Single() to throw or .First()/[0] to select the unpatchable IntPtr ctor); pass explicit parameter types to AccessTools.Constructor(typeof({typeDisplay}), new[] {{ ... }}) or filter out single-IntPtr constructors";

        context.ReportDiagnostic(
            Diagnostic.Create(
                DiagnosticDescriptors.Sptil034UnfilteredIl2CppConstructorLookup,
                location,
                message));
    }

    private static bool TryResolveUnfilteredIl2CppConstructorSource(
        IOperation sourceOp,
        Compilation compilation,
        Lazy<CSharpCompilation> lazyPrivateProbe,
        out INamedTypeSymbol targetType,
        out string lookupDisplay)
    {
        targetType = null!;
        lookupDisplay = string.Empty;

        var unwrapped = UnwrapConversionsAndSingleAssignedLocal(sourceOp, depth: 0);
        if (unwrapped is null)
        {
            return false;
        }

        // Case 1: typeof(T).GetConstructors(...) or AccessTools.GetDeclaredConstructors(typeof(T), ...)
        if (unwrapped is IInvocationOperation inv)
        {
            var m = inv.TargetMethod;
            if (string.Equals(m.Name, "GetConstructors", StringComparison.Ordinal) &&
                inv.Instance is not null &&
                IsSystemTypeOrReflect(m.ContainingType))
            {
                // Synthetic T(IntPtr) is always public + instance; skip queries whose BindingFlags omit Public (16) or Instance (4).
                var flagsArg = FindArgumentByOrdinal(inv, 0);
                if (flagsArg is not null &&
                    flagsArg.Value.ConstantValue is { HasValue: true, Value: int bindingFlags } &&
                    ((bindingFlags & 4) == 0 || (bindingFlags & 16) == 0))
                {
                    return false;
                }

                if (TryExtractGeneratedIl2CppTypeFromTypeExpression(inv.Instance, compilation, lazyPrivateProbe, out targetType))
                {
                    lookupDisplay = "GetConstructors(...)";
                    return true;
                }

                return false;
            }

            if (string.Equals(m.Name, "GetDeclaredConstructors", StringComparison.Ordinal) &&
                m.IsStatic &&
                Il2CppSymbols.IsExactType(m.ContainingType, "HarmonyLib", "AccessTools") &&
                inv.Arguments.Length > 0)
            {
                // AccessTools.GetDeclaredConstructors(type, searchForStatic: true) returns only .cctor, never T(IntPtr).
                var staticArg = FindArgumentByOrdinal(inv, 1);
                if (staticArg is not null &&
                    TryGetNullableBoolConstant(staticArg.Value, out var searchForStatic) &&
                    searchForStatic == true)
                {
                    return false;
                }

                var typeArg = FindArgumentByOrdinal(inv, 0);
                if (typeArg is not null &&
                    TryExtractGeneratedIl2CppTypeFromTypeExpression(typeArg.Value, compilation, lazyPrivateProbe, out targetType))
                {
                    lookupDisplay = "AccessTools.GetDeclaredConstructors(...)";
                    return true;
                }

                return false;
            }

            return false;
        }

        // Case 2: typeof(T).GetTypeInfo().DeclaredConstructors
        if (unwrapped is IPropertyReferenceOperation propRef &&
            string.Equals(propRef.Property.Name, "DeclaredConstructors", StringComparison.Ordinal) &&
            propRef.Instance is not null &&
            Il2CppSymbols.IsExactType(propRef.Property.ContainingType, "System.Reflection", "TypeInfo"))
        {
            if (TryExtractGeneratedIl2CppTypeFromTypeExpression(propRef.Instance, compilation, lazyPrivateProbe, out targetType))
            {
                lookupDisplay = "TypeInfo.DeclaredConstructors";
                return true;
            }
        }

        return false;
    }

    private static bool TryExtractGeneratedIl2CppTypeFromTypeExpression(
        IOperation typeExpr,
        Compilation compilation,
        Lazy<CSharpCompilation> lazyPrivateProbe,
        out INamedTypeSymbol targetType)
    {
        targetType = null!;
        var unwrapped = UnwrapConversionsAndSingleAssignedLocal(typeExpr, depth: 0);
        if (unwrapped is IInvocationOperation { TargetMethod.Name: "GetTypeInfo" } getTypeInfoInv)
        {
            if (getTypeInfoInv.Instance is not null)
            {
                unwrapped = UnwrapConversionsAndSingleAssignedLocal(getTypeInfoInv.Instance, depth: 0);
            }
            else if (getTypeInfoInv.Arguments.Length == 1)
            {
                unwrapped = UnwrapConversionsAndSingleAssignedLocal(getTypeInfoInv.Arguments[0].Value, depth: 0);
            }
        }

        if (unwrapped is not ITypeOfOperation typeOfOp ||
            typeOfOp.TypeOperand is not INamedTypeSymbol { TypeKind: TypeKind.Class } named ||
            named.IsUnboundGenericType ||
            !Il2CppSymbols.InheritsFrom(named, "Il2CppInterop.Runtime.InteropTypes", "Il2CppObjectBase") ||
            !Il2CppSymbols.IsIl2CppGeneratedWrapper(named, compilation, lazyPrivateProbe.Value))
        {
            return false;
        }

        targetType = named;
        return true;
    }

    private static bool IsSystemTypeOrReflect(INamedTypeSymbol? containingType) =>
        Il2CppSymbols.IsExactType(containingType, "System", "Type") ||
        Il2CppSymbols.IsExactType(containingType, "System.Reflection", "TypeInfo") ||
        Il2CppSymbols.IsExactType(containingType, "System.Reflection", "IReflect");

    private static IArgumentOperation? FindArgumentByOrdinal(IInvocationOperation inv, int ordinal)
    {
        foreach (var arg in inv.Arguments)
        {
            if (arg.Parameter is { Ordinal: var ord } && ord == ordinal)
            {
                return arg;
            }
        }

        return null;
    }

    private static bool TryGetNullableBoolConstant(IOperation op, out bool? value)
    {
        var current = op;
        while (current is IConversionOperation { IsImplicit: true } conv)
        {
            current = conv.Operand;
        }

        if (current.ConstantValue is { HasValue: true })
        {
            if (current.ConstantValue.Value is bool b)
            {
                value = b;
                return true;
            }

            if (current.ConstantValue.Value is null)
            {
                value = null;
                return true;
            }
        }

        value = null;
        return false;
    }

    private static IOperation? UnwrapConversionsAndSingleAssignedLocal(IOperation operation, int depth)
    {
        if (depth > 4)
        {
            return null;
        }

        var current = operation;
        while (current is IConversionOperation { IsImplicit: true } conv)
        {
            current = conv.Operand;
        }

        if (current is ILocalReferenceOperation localRef &&
            TryFindSingleLocalInitializer(localRef, out var initValue))
        {
            return UnwrapConversionsAndSingleAssignedLocal(initValue, depth + 1);
        }

        return current;
    }

    private static bool TryFindSingleLocalInitializer(
        ILocalReferenceOperation localRef,
        out IOperation initializerValue)
    {
        initializerValue = null!;
        var local = localRef.Local;

        IOperation root = localRef;
        while (root.Parent is not null)
        {
            root = root.Parent;
        }

        IOperation? foundInit = null;
        var writeCount = 0;

        foreach (var descendant in root.Descendants())
        {
            if (descendant is IVariableDeclaratorOperation declarator &&
                SymbolEqualityComparer.Default.Equals(declarator.Symbol, local) &&
                declarator.Initializer is not null)
            {
                writeCount++;
                foundInit = declarator.Initializer.Value;
            }
            else if (descendant is ISimpleAssignmentOperation assign &&
                     assign.Target is ILocalReferenceOperation assignLocal &&
                     SymbolEqualityComparer.Default.Equals(assignLocal.Local, local))
            {
                writeCount++;
                foundInit = assign.Value;
            }
        }

        if (writeCount == 1 && foundInit is not null)
        {
            initializerValue = foundInit;
            return true;
        }

        return false;
    }
}
