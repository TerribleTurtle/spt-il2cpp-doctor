using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace SptIl2CppDoctor.Analyzers;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class Il2CppConditionalWeakTableAnalyzer : DiagnosticAnalyzer
{
    private const string CompilerServicesNamespace = "System.Runtime.CompilerServices";
    private const string ConditionalWeakTableMetadataName = "ConditionalWeakTable`2";
    private const int MaxTypeWalkDepth = 8;

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(DiagnosticDescriptors.Sptil027ConditionalWeakTableOnIl2Cpp);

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

            compilationContext.RegisterSymbolAction(AnalyzeFieldSymbol, SymbolKind.Field);
            compilationContext.RegisterSymbolAction(AnalyzePropertySymbol, SymbolKind.Property);
            compilationContext.RegisterSymbolAction(AnalyzeMethodSymbol, SymbolKind.Method);
            compilationContext.RegisterOperationAction(AnalyzeVariableDeclarator, OperationKind.VariableDeclarator);
            compilationContext.RegisterOperationAction(AnalyzeObjectCreation, OperationKind.ObjectCreation);
        });
    }

    private static void AnalyzeFieldSymbol(SymbolAnalysisContext context)
    {
        if (context.Symbol is not IFieldSymbol field || field.IsImplicitlyDeclared)
        {
            return;
        }

        ReportIfContainsIl2CppCwt(field.Type, Il2CppSymbols.GetPrimaryLocation(field), context.ReportDiagnostic);
    }

    private static void AnalyzePropertySymbol(SymbolAnalysisContext context)
    {
        if (context.Symbol is not IPropertySymbol property || property.IsImplicitlyDeclared)
        {
            return;
        }

        ReportIfContainsIl2CppCwt(property.Type, Il2CppSymbols.GetPrimaryLocation(property), context.ReportDiagnostic);
    }

    private static void AnalyzeMethodSymbol(SymbolAnalysisContext context)
    {
        if (context.Symbol is not IMethodSymbol method ||
            method.IsImplicitlyDeclared ||
            method.MethodKind is MethodKind.PropertyGet or MethodKind.PropertySet or MethodKind.EventAdd or MethodKind.EventRemove or MethodKind.EventRaise)
        {
            return;
        }

        ReportIfContainsIl2CppCwt(method.ReturnType, Il2CppSymbols.GetPrimaryLocation(method), context.ReportDiagnostic);

        foreach (var parameter in method.Parameters)
        {
            if (parameter.IsImplicitlyDeclared)
            {
                continue;
            }

            ReportIfContainsIl2CppCwt(parameter.Type, Il2CppSymbols.GetPrimaryLocation(parameter), context.ReportDiagnostic);
        }
    }

    private static void AnalyzeVariableDeclarator(OperationAnalysisContext context)
    {
        var declarator = (IVariableDeclaratorOperation)context.Operation;
        if (declarator.Symbol.IsImplicitlyDeclared)
        {
            return;
        }

        ReportIfContainsIl2CppCwt(declarator.Symbol.Type, declarator.Syntax.GetLocation(), context.ReportDiagnostic);
    }

    private static void AnalyzeObjectCreation(OperationAnalysisContext context)
    {
        var creation = (IObjectCreationOperation)context.Operation;
        if (!TryFindIl2CppConditionalWeakTable(creation.Type, out var cwtType, out var keyType))
        {
            return;
        }

        // Avoid double-reporting when the enclosing field, property, or local variable declaration already reports this CWT.
        if (IsDirectInitializerOfAlreadyReportedDeclaration(creation))
        {
            return;
        }

        ReportDiagnostic(cwtType, keyType, creation.Syntax.GetLocation(), context.ReportDiagnostic);
    }

    private static bool IsDirectInitializerOfAlreadyReportedDeclaration(IObjectCreationOperation creation)
    {
        var current = creation.Parent;
        while (current is IConversionOperation or IParenthesizedOperation)
        {
            current = current.Parent;
        }

        switch (current)
        {
            case IVariableInitializerOperation { Parent: IVariableDeclaratorOperation declarator }:
                return TryFindIl2CppConditionalWeakTable(declarator.Symbol.Type, out _, out _);

            case IFieldInitializerOperation fieldInit:
                foreach (var field in fieldInit.InitializedFields)
                {
                    if (!field.IsImplicitlyDeclared &&
                        TryFindIl2CppConditionalWeakTable(field.Type, out _, out _))
                    {
                        return true;
                    }
                }
                return false;

            case IPropertyInitializerOperation propInit:
                foreach (var prop in propInit.InitializedProperties)
                {
                    if (!prop.IsImplicitlyDeclared &&
                        TryFindIl2CppConditionalWeakTable(prop.Type, out _, out _))
                    {
                        return true;
                    }
                }
                return false;

            case ISimpleAssignmentOperation assign when assign.Target is IFieldReferenceOperation or IPropertyReferenceOperation or ILocalReferenceOperation:
                return TryFindIl2CppConditionalWeakTable(assign.Target.Type, out _, out _);

            default:
                return false;
        }
    }

    private static void ReportIfContainsIl2CppCwt(
        ITypeSymbol? type,
        Location location,
        Action<Diagnostic> reportDiagnostic)
    {
        if (TryFindIl2CppConditionalWeakTable(type, out var cwtType, out var keyType))
        {
            ReportDiagnostic(cwtType, keyType, location, reportDiagnostic);
        }
    }

    private static void ReportDiagnostic(
        INamedTypeSymbol cwtType,
        ITypeSymbol keyType,
        Location location,
        Action<Diagnostic> reportDiagnostic)
    {
        var keyDisplay = keyType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
        var valueDisplay = cwtType.TypeArguments.Length > 1
            ? cwtType.TypeArguments[1].ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)
            : "TValue";

        var message =
            $"'ConditionalWeakTable<{keyDisplay}, {valueDisplay}>' keys on IL2CPP wrapper '{keyDisplay}', which Il2CppObjectPool caches via WeakReference and can recreate for the same native object; " +
            "entries silently vanish when CoreCLR collects the wrapper — key a Dictionary/ConcurrentDictionary by native IntPtr (.Pointer) or a stable native ID (cleared on teardown), or attach an injected MonoBehaviour component instead";

        reportDiagnostic(
            Diagnostic.Create(
                DiagnosticDescriptors.Sptil027ConditionalWeakTableOnIl2Cpp,
                location,
                message));
    }

    private static bool TryFindIl2CppConditionalWeakTable(
        ITypeSymbol? type,
        out INamedTypeSymbol cwtType,
        out ITypeSymbol keyType)
    {
        return TryFindIl2CppConditionalWeakTableCore(type, depth: 0, out cwtType, out keyType);
    }

    private static bool TryFindIl2CppConditionalWeakTableCore(
        ITypeSymbol? type,
        int depth,
        out INamedTypeSymbol cwtType,
        out ITypeSymbol keyType)
    {
        cwtType = null!;
        keyType = null!;

        if (type is null || type.TypeKind == TypeKind.Error || depth > MaxTypeWalkDepth)
        {
            return false;
        }

        if (type is IArrayTypeSymbol arrayType)
        {
            return TryFindIl2CppConditionalWeakTableCore(arrayType.ElementType, depth + 1, out cwtType, out keyType);
        }

        if (type is IPointerTypeSymbol pointerType)
        {
            return TryFindIl2CppConditionalWeakTableCore(pointerType.PointedAtType, depth + 1, out cwtType, out keyType);
        }

        if (type is not INamedTypeSymbol namedType)
        {
            return false;
        }

        if (Il2CppSymbols.IsExactType(namedType.OriginalDefinition, CompilerServicesNamespace, ConditionalWeakTableMetadataName) &&
            namedType.TypeArguments.Length == 2 &&
            Il2CppSymbols.IsIl2CppReferenceOrInterface(namedType.TypeArguments[0]))
        {
            cwtType = namedType;
            keyType = namedType.TypeArguments[0];
            return true;
        }

        if (namedType.IsTupleType)
        {
            foreach (var elem in namedType.TupleElements)
            {
                if (TryFindIl2CppConditionalWeakTableCore(elem.Type, depth + 1, out cwtType, out keyType))
                {
                    return true;
                }
            }

            return false;
        }

        foreach (var typeArg in namedType.TypeArguments)
        {
            if (TryFindIl2CppConditionalWeakTableCore(typeArg, depth + 1, out cwtType, out keyType))
            {
                return true;
            }
        }

        return false;
    }
}
