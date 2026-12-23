using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace SptIl2CppDoctor.Analyzers;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class Il2CppTaskAwaitAnalyzer : DiagnosticAnalyzer
{
    private const string Il2CppTasksNamespace = "Il2CppSystem.Threading.Tasks";
    private const string Il2CppCompilerServicesNamespace = "Il2CppSystem.Runtime.CompilerServices";
    private const string SptIl2CppReflectionNamespace = "SPTushonka.Reflection.Il2Cpp";

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(DiagnosticDescriptors.Sptil023BareAwaitOnIl2CppTask);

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

            compilationContext.RegisterOperationAction(
                AnalyzeAwait,
                OperationKind.Await);
        });
    }

    private static void AnalyzeAwait(OperationAnalysisContext context)
    {
        if (IsInsideIl2CppTaskExtensions(context.ContainingSymbol))
        {
            return;
        }

        var awaitOp = (IAwaitOperation)context.Operation;
        var awaitedType = awaitOp.Operation?.Type;
        if (awaitedType is null || awaitedType.TypeKind == TypeKind.Error)
        {
            return;
        }

        var kind = ClassifyAwaitedType(awaitedType);
        if (kind == AwaitedIl2CppTaskKind.None)
        {
            return;
        }

        var displayType = awaitedType.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat);
        var message = kind == AwaitedIl2CppTaskKind.ConfiguredTaskAwaitable
            ? $"Bare 'await' on '{displayType}' bypasses SPT's MainThread.Context and surfaces cancellation as Il2CppException; call '.AsManaged()' on the underlying Il2CppSystem.Threading.Tasks.Task before '.ConfigureAwait(...)' (using SPTushonka.Reflection.Il2Cpp)"
            : $"Bare 'await' on '{displayType}' bypasses SPT's MainThread.Context and surfaces cancellation as Il2CppException; call '.AsManaged()' before awaiting (using SPTushonka.Reflection.Il2Cpp)";

        context.ReportDiagnostic(
            Diagnostic.Create(
                DiagnosticDescriptors.Sptil023BareAwaitOnIl2CppTask,
                awaitOp.Syntax.GetLocation(),
                message));
    }

    private enum AwaitedIl2CppTaskKind
    {
        None = 0,
        Task = 1,
        ConfiguredTaskAwaitable = 2,
    }

    private static AwaitedIl2CppTaskKind ClassifyAwaitedType(ITypeSymbol type)
    {
        if (type is ITypeParameterSymbol typeParam)
        {
            foreach (var constraint in typeParam.ConstraintTypes)
            {
                var constraintKind = ClassifyAwaitedType(constraint);
                if (constraintKind != AwaitedIl2CppTaskKind.None)
                {
                    return constraintKind;
                }
            }

            return AwaitedIl2CppTaskKind.None;
        }

        if (type is not INamedTypeSymbol namedType || namedType.TypeKind == TypeKind.Error)
        {
            return AwaitedIl2CppTaskKind.None;
        }

        var original = namedType.OriginalDefinition;

        if (Il2CppSymbols.IsExactType(original, Il2CppTasksNamespace, "Task") ||
            Il2CppSymbols.IsExactType(original, Il2CppTasksNamespace, "Task`1") ||
            Il2CppSymbols.InheritsFrom(namedType, Il2CppTasksNamespace, "Task"))
        {
            return AwaitedIl2CppTaskKind.Task;
        }

        if (Il2CppSymbols.IsExactType(original, Il2CppCompilerServicesNamespace, "ConfiguredTaskAwaitable") ||
            Il2CppSymbols.IsExactType(original, Il2CppCompilerServicesNamespace, "ConfiguredTaskAwaitable`1"))
        {
            return AwaitedIl2CppTaskKind.ConfiguredTaskAwaitable;
        }

        return AwaitedIl2CppTaskKind.None;
    }

    private static bool IsInsideIl2CppTaskExtensions(ISymbol? symbol)
    {
        for (var type = symbol?.ContainingType; type is not null; type = type.ContainingType)
        {
            if (Il2CppSymbols.IsExactType(type, SptIl2CppReflectionNamespace, "Il2CppTaskExtensions"))
            {
                return true;
            }
        }

        return false;
    }
}
