using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace SptIl2CppDoctor.Analyzers;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class Il2CppInterfaceEqualityAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(DiagnosticDescriptors.Sptil029InterfaceReferenceEquality);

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

            compilationContext.RegisterOperationAction(AnalyzeBinaryOperator, OperationKind.BinaryOperator);
            compilationContext.RegisterOperationAction(AnalyzeInvocation, OperationKind.Invocation);
        });
    }

    private static void AnalyzeBinaryOperator(OperationAnalysisContext context)
    {
        var binaryOp = (IBinaryOperation)context.Operation;
        if (binaryOp.OperatorKind is not (BinaryOperatorKind.Equals or BinaryOperatorKind.NotEquals) ||
            binaryOp.OperatorMethod is not null)
        {
            return;
        }

        if (IsNullOrDefaultOperand(binaryOp.LeftOperand) ||
            IsNullOrDefaultOperand(binaryOp.RightOperand))
        {
            return;
        }

        var leftUnwrapped = UnwrapImplicitReferenceConversions(binaryOp.LeftOperand);
        var rightUnwrapped = UnwrapImplicitReferenceConversions(binaryOp.RightOperand);

        var matchedInterface = TryGetIl2CppInterfaceType(leftUnwrapped.Type) ??
                               TryGetIl2CppInterfaceType(rightUnwrapped.Type);
        if (matchedInterface is null)
        {
            return;
        }

        var opText = binaryOp.OperatorKind == BinaryOperatorKind.Equals ? "==" : "!=";
        var ifaceDisplay = matchedInterface.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
        var message =
            $"Comparing IL2CPP interface '{ifaceDisplay}' with '{opText}' uses CLR reference equality on transient managed proxies rather than native IL2CPP pointers " +
            $"(C# interfaces do not inherit Il2CppObjectBase.operator {opText}); compare native pointers ('a?.Pointer {opText} b?.Pointer') or cast to Il2CppObjectBase instead";

        context.ReportDiagnostic(
            Diagnostic.Create(
                DiagnosticDescriptors.Sptil029InterfaceReferenceEquality,
                binaryOp.Syntax.GetLocation(),
                message));
    }

    private static void AnalyzeInvocation(OperationAnalysisContext context)
    {
        var invocation = (IInvocationOperation)context.Operation;
        var targetMethod = invocation.TargetMethod;
        if (!string.Equals(targetMethod.Name, "ReferenceEquals", StringComparison.Ordinal) ||
            targetMethod.ContainingType?.SpecialType != SpecialType.System_Object ||
            invocation.Arguments.Length != 2)
        {
            return;
        }

        var leftArg = invocation.Arguments[0].Value;
        var rightArg = invocation.Arguments[1].Value;
        if (IsNullOrDefaultOperand(leftArg) || IsNullOrDefaultOperand(rightArg))
        {
            return;
        }

        var leftUnwrapped = UnwrapImplicitReferenceConversions(leftArg);
        var rightUnwrapped = UnwrapImplicitReferenceConversions(rightArg);

        // Allow standard IEquatable<T>.Equals / object.Equals fast-path (including explicit interface implementations):
        // if (ReferenceEquals(this, other)) return true;
        if ((leftUnwrapped is IInstanceReferenceOperation || rightUnwrapped is IInstanceReferenceOperation) &&
            context.ContainingSymbol is IMethodSymbol containingMethod &&
            (string.Equals(containingMethod.Name, "Equals", StringComparison.Ordinal) ||
             containingMethod.ExplicitInterfaceImplementations.Any(static e =>
                 string.Equals(e.Name, "Equals", StringComparison.Ordinal))))
        {
            return;
        }

        var matchedInterface = TryGetIl2CppInterfaceType(leftUnwrapped.Type) ??
                               TryGetIl2CppInterfaceType(rightUnwrapped.Type);
        if (matchedInterface is null)
        {
            return;
        }

        var ifaceDisplay = matchedInterface.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
        var message =
            $"Calling 'object.ReferenceEquals' on IL2CPP interface '{ifaceDisplay}' compares transient managed proxy identity rather than native IL2CPP pointers; " +
            "compare native pointers ('a?.Pointer == b?.Pointer') instead";

        context.ReportDiagnostic(
            Diagnostic.Create(
                DiagnosticDescriptors.Sptil029InterfaceReferenceEquality,
                invocation.Syntax.GetLocation(),
                message));
    }

    private static bool IsNullOrDefaultOperand(IOperation operation)
    {
        var current = operation;
        while (current is IParenthesizedOperation or IConversionOperation { IsImplicit: true })
        {
            if (current is IParenthesizedOperation paren)
            {
                current = paren.Operand;
            }
            else if (current is IConversionOperation conv)
            {
                current = conv.Operand;
            }
        }

        if (current is IDefaultValueOperation)
        {
            return true;
        }

        return current.ConstantValue is { HasValue: true, Value: null };
    }

    private static IOperation UnwrapImplicitReferenceConversions(IOperation operation)
    {
        var current = operation;
        while (true)
        {
            if (current is IParenthesizedOperation paren)
            {
                current = paren.Operand;
                continue;
            }

            if (current is IConversionOperation { IsImplicit: true } conv &&
                !conv.Conversion.IsUserDefined &&
                conv.Operand.Type is { IsValueType: false })
            {
                current = conv.Operand;
                continue;
            }

            return current;
        }
    }

    private static ITypeSymbol? TryGetIl2CppInterfaceType(ITypeSymbol? type)
    {
        if (type is null || type.TypeKind == TypeKind.Error)
        {
            return null;
        }

        if (type is INamedTypeSymbol { TypeKind: TypeKind.Interface } namedIface &&
            Il2CppSymbols.ImplementsInterface(namedIface, "Il2CppInterop.Runtime.InteropTypes", "IIl2CppObjectBase"))
        {
            return namedIface;
        }

        if (type is ITypeParameterSymbol typeParam)
        {
            var implementsIl2CppIface = false;
            foreach (var constraint in typeParam.ConstraintTypes)
            {
                if (constraint is INamedTypeSymbol { TypeKind: TypeKind.Class } classConstraint &&
                    (Il2CppSymbols.IsExactType(classConstraint, "Il2CppInterop.Runtime.InteropTypes", "Il2CppObjectBase") ||
                     Il2CppSymbols.InheritsFrom(classConstraint, "Il2CppInterop.Runtime.InteropTypes", "Il2CppObjectBase")))
                {
                    return null;
                }

                if (TryGetIl2CppInterfaceType(constraint) is not null)
                {
                    implementsIl2CppIface = true;
                }
            }

            return implementsIl2CppIface ? typeParam : null;
        }

        return null;
    }
}
