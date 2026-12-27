using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace SptIl2CppDoctor.Analyzers;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class Il2CppManagedLockAnalyzer : DiagnosticAnalyzer
{
    private static readonly ImmutableHashSet<string> MonitorSyncMethods = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        "Enter",
        "TryEnter",
        "Exit",
        "IsEntered",
        "Wait",
        "Pulse",
        "PulseAll");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        ImmutableArray.Create(DiagnosticDescriptors.Sptil033ManagedLockOnIl2CppWrapper);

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

            compilationContext.RegisterOperationAction(AnalyzeLockOperation, OperationKind.Lock);
            compilationContext.RegisterOperationAction(AnalyzeMonitorInvocation, OperationKind.Invocation);
        });
    }

    private static void AnalyzeLockOperation(OperationAnalysisContext context)
    {
        if (context.Operation is not ILockOperation lockOp)
        {
            return;
        }

        var lockedType = UnwrapImplicitConversions(lockOp.LockedValue).Type;
        if (!Il2CppSymbols.IsIl2CppReferenceOrInterface(lockedType))
        {
            return;
        }

        var typeDisplay = lockedType!.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
        var message =
            $"C# 'lock' on IL2CPP wrapper '{typeDisplay}' synchronizes only on the transient CoreCLR wrapper syncblock, providing zero mutual exclusion against native IL2CPP threads; use 'Il2CppSystem.Threading.Monitor.Enter/Exit' for native game locks or lock on a dedicated managed 'object' / 'System.Threading.Lock'";

        context.ReportDiagnostic(
            Diagnostic.Create(
                DiagnosticDescriptors.Sptil033ManagedLockOnIl2CppWrapper,
                lockOp.LockedValue.Syntax.GetLocation(),
                message));
    }

    private static void AnalyzeMonitorInvocation(OperationAnalysisContext context)
    {
        if (context.Operation is not IInvocationOperation invocation)
        {
            return;
        }

        var target = invocation.TargetMethod;
        if (!target.IsStatic ||
            !MonitorSyncMethods.Contains(target.Name) ||
            !Il2CppSymbols.IsExactType(target.ContainingType, "System.Threading", "Monitor") ||
            invocation.Arguments.Length == 0)
        {
            return;
        }

        IArgumentOperation? objArg = null;
        foreach (var arg in invocation.Arguments)
        {
            if (arg.Parameter is { Ordinal: 0 })
            {
                objArg = arg;
                break;
            }
        }

        if (objArg is null)
        {
            return;
        }

        var argType = UnwrapImplicitConversions(objArg.Value).Type;
        if (!Il2CppSymbols.IsIl2CppReferenceOrInterface(argType))
        {
            return;
        }

        var typeDisplay = argType!.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
        var message =
            $"'System.Threading.Monitor.{target.Name}' on IL2CPP wrapper '{typeDisplay}' synchronizes only on the transient CoreCLR wrapper syncblock, providing zero mutual exclusion against native IL2CPP threads; use 'Il2CppSystem.Threading.Monitor.{target.Name}' for native game locks or synchronize on a dedicated managed 'object'";

        context.ReportDiagnostic(
            Diagnostic.Create(
                DiagnosticDescriptors.Sptil033ManagedLockOnIl2CppWrapper,
                objArg.Value.Syntax.GetLocation(),
                message));
    }

    private static IOperation UnwrapImplicitConversions(IOperation operation)
    {
        var current = operation;
        while (current is IConversionOperation { IsImplicit: true } conv)
        {
            current = conv.Operand;
        }

        return current;
    }
}
