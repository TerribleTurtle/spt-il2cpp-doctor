using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace SptIl2CppDoctor.Analyzers;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class AddDisposableAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(DiagnosticDescriptors.Sptil014AddDisposableDelegateBinding);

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
        if (!targetMethod.IsGenericMethod ||
            !string.Equals(targetMethod.Name, "AddDisposable", StringComparison.Ordinal))
        {
            return;
        }

        var receiverType = ResolveReceiverIl2CppType(invocation, targetMethod);
        if (receiverType is null)
        {
            return;
        }

        var originalMethod = targetMethod.OriginalDefinition;
        var paramCount = Math.Min(originalMethod.Parameters.Length, targetMethod.Parameters.Length);
        for (var i = 0; i < paramCount; i++)
        {
            if (originalMethod.Parameters[i].Type is not ITypeParameterSymbol
                {
                    TypeParameterKind: TypeParameterKind.Method
                } typeParam)
            {
                continue;
            }

            var boundType = targetMethod.Parameters[i].Type;
            if (!IsManagedDelegateType(boundType))
            {
                continue;
            }

            var receiverDisplay = receiverType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
            var delegateDisplay = boundType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
            var message =
                $"Call to '{receiverDisplay}.AddDisposable<{delegateDisplay}>(...)' binds generic parameter '{typeParam.Name}' to managed delegate '{delegateDisplay}' instead of 'AddDisposable(Il2CppSystem.Action)', causing disposal to fail or leak at runtime; cast or convert the argument to '(Il2CppSystem.Action)'";

            context.ReportDiagnostic(
                Diagnostic.Create(
                    DiagnosticDescriptors.Sptil014AddDisposableDelegateBinding,
                    invocation.Syntax.GetLocation(),
                    message));
            return;
        }
    }

    private static ITypeSymbol? ResolveReceiverIl2CppType(IInvocationOperation invocation, IMethodSymbol targetMethod)
    {
        if (invocation.Instance?.Type is { } instanceType &&
            Il2CppSymbols.IsIl2CppReferenceOrInterface(instanceType))
        {
            return instanceType;
        }

        if (Il2CppSymbols.IsIl2CppReferenceOrInterface(targetMethod.ContainingType))
        {
            return targetMethod.ContainingType;
        }

        if (targetMethod.IsExtensionMethod &&
            invocation.Arguments.Length > 0 &&
            invocation.Arguments[0].Value.Type is { } extReceiver &&
            Il2CppSymbols.IsIl2CppReferenceOrInterface(extReceiver))
        {
            return extReceiver;
        }

        return null;
    }

    private static bool IsManagedDelegateType(ITypeSymbol? type)
    {
        if (type is null || type.TypeKind == TypeKind.Error)
        {
            return false;
        }

        return type.TypeKind == TypeKind.Delegate ||
               Il2CppSymbols.IsExactType(type, "System", "Delegate") ||
               Il2CppSymbols.IsExactType(type, "System", "MulticastDelegate");
    }
}
