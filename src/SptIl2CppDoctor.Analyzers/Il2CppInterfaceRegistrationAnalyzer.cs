using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace SptIl2CppDoctor.Analyzers;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class Il2CppInterfaceRegistrationAnalyzer : DiagnosticAnalyzer
{
    internal const string Il2CppAttributesNamespace = "Il2CppInterop.Runtime.Attributes";
    internal const string Il2CppImplementsMetadataName = "Il2CppImplementsAttribute";
    internal const string Il2CppInjectionNamespace = "Il2CppInterop.Runtime.Injection";
    internal const string Il2CppInterfaceCollectionMetadataName = "Il2CppInterfaceCollection";
    internal const string ClassInjectorMetadataName = "ClassInjector";
    private const string Il2CppObjectBaseInterfaceNamespace = "Il2CppInterop.Runtime.InteropTypes";
    private const string Il2CppObjectBaseInterfaceMetadataName = "IIl2CppObjectBase";

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(DiagnosticDescriptors.Sptil024IncompleteIl2CppInterfaceRegistration);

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

            compilationContext.RegisterSymbolAction(
                AnalyzeNamedType,
                SymbolKind.NamedType);

            compilationContext.RegisterOperationAction(
                AnalyzeObjectCreation,
                OperationKind.ObjectCreation);

            compilationContext.RegisterOperationAction(
                AnalyzeConversion,
                OperationKind.Conversion);
        });
    }

    private static void AnalyzeNamedType(SymbolAnalysisContext context)
    {
        if (context.Symbol is not INamedTypeSymbol namedType || namedType.TypeKind != TypeKind.Class)
        {
            return;
        }

        foreach (var attr in namedType.GetAttributes())
        {
            if (!Il2CppSymbols.IsExactType(attr.AttributeClass, Il2CppAttributesNamespace, Il2CppImplementsMetadataName))
            {
                continue;
            }

            if (!TryExtractAttributeInterfaceTypes(attr, out var listedInterfaces) || listedInterfaces.Count == 0)
            {
                continue;
            }

            var missing = FindMissingBaseIl2CppInterfaces(listedInterfaces, namedType.BaseType, context.Compilation);
            if (missing.Count == 0)
            {
                continue;
            }

            var location = attr.ApplicationSyntaxReference?.GetSyntax(context.CancellationToken).GetLocation()
                ?? Il2CppSymbols.GetPrimaryLocation(namedType);

            ReportMissingBases(context.ReportDiagnostic, location, "[Il2CppImplements]", missing);
        }
    }

    private static void AnalyzeObjectCreation(OperationAnalysisContext context)
    {
        var creation = (IObjectCreationOperation)context.Operation;
        if (!Il2CppSymbols.IsExactType(creation.Type, Il2CppInjectionNamespace, Il2CppInterfaceCollectionMetadataName))
        {
            return;
        }

        if (creation.Arguments.Length != 1)
        {
            return;
        }

        if (!TryExtractStaticTypeOfList(creation.Arguments[0].Value, out var listedInterfaces) ||
            listedInterfaces.Count == 0)
        {
            return;
        }

        var registeredBaseType = TryFindRegisteredTargetBaseType(creation);
        var missing = FindMissingBaseIl2CppInterfaces(listedInterfaces, registeredBaseType, context.Compilation);
        if (missing.Count == 0)
        {
            return;
        }

        ReportMissingBases(
            context.ReportDiagnostic,
            creation.Syntax.GetLocation(),
            "Il2CppInterfaceCollection",
            missing);
    }

    private static void AnalyzeConversion(OperationAnalysisContext context)
    {
        var conversion = (IConversionOperation)context.Operation;
        if (!conversion.Conversion.IsUserDefined ||
            !Il2CppSymbols.IsExactType(conversion.Type, Il2CppInjectionNamespace, Il2CppInterfaceCollectionMetadataName))
        {
            return;
        }

        if (!TryExtractStaticTypeOfList(conversion.Operand, out var listedInterfaces) ||
            listedInterfaces.Count == 0)
        {
            return;
        }

        var registeredBaseType = TryFindRegisteredTargetBaseType(conversion);
        var missing = FindMissingBaseIl2CppInterfaces(listedInterfaces, registeredBaseType, context.Compilation);
        if (missing.Count == 0)
        {
            return;
        }

        ReportMissingBases(
            context.ReportDiagnostic,
            conversion.Syntax.GetLocation(),
            "RegisterTypeOptions.Interfaces",
            missing);
    }

    private static void ReportMissingBases(
        Action<Diagnostic> report,
        Location location,
        string surfaceLabel,
        List<INamedTypeSymbol> missing)
    {
        var missingNames = string.Join(
            ", ",
            missing.Select(static t => $"'{t.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat)}'"));

        var message =
            $"Explicit {surfaceLabel} list omits transitive base IL2CPP interface(s) {missingNames}; " +
            "Il2CppInterfaceCollection does not expand base interfaces automatically, which breaks native interface queries (such as Unity ExecuteEvents) — add the missing base interface(s) or omit explicit Interfaces to let ClassInjector discover them from the class's C# interface list";

        report(Diagnostic.Create(
            DiagnosticDescriptors.Sptil024IncompleteIl2CppInterfaceRegistration,
            location,
            message));
    }

    internal static List<INamedTypeSymbol> FindMissingBaseIl2CppInterfaces(
        IReadOnlyList<INamedTypeSymbol> listedInterfaces,
        INamedTypeSymbol? registeredBaseType,
        Compilation compilation)
    {
        var explicitSet = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        foreach (var iface in listedInterfaces)
        {
            explicitSet.Add(iface);
        }

        var inheritedByBase = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        if (registeredBaseType is not null && registeredBaseType.TypeKind != TypeKind.Error)
        {
            foreach (var baseIface in registeredBaseType.AllInterfaces)
            {
                inheritedByBase.Add(baseIface);
            }
        }

        var missing = new List<INamedTypeSymbol>();
        var missingSeen = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);

        foreach (var iface in listedInterfaces)
        {
            foreach (var candidateBase in iface.AllInterfaces)
            {
                if (!IsIl2CppInterface(candidateBase, compilation))
                {
                    continue;
                }

                if (explicitSet.Contains(candidateBase) || inheritedByBase.Contains(candidateBase))
                {
                    continue;
                }

                if (missingSeen.Add(candidateBase))
                {
                    missing.Add(candidateBase);
                }
            }
        }

        missing.Sort(static (a, b) => string.CompareOrdinal(
            a.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat),
            b.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat)));

        return missing;
    }

    internal static bool IsIl2CppInterface(INamedTypeSymbol iface, Compilation compilation)
    {
        if (iface.TypeKind != TypeKind.Interface || iface.TypeKind == TypeKind.Error)
        {
            return false;
        }

        if (Il2CppSymbols.IsExactType(iface, Il2CppObjectBaseInterfaceNamespace, Il2CppObjectBaseInterfaceMetadataName))
        {
            return false;
        }

        return Il2CppSymbols.ImplementsInterface(iface, Il2CppObjectBaseInterfaceNamespace, Il2CppObjectBaseInterfaceMetadataName) ||
               Il2CppSymbols.IsIl2CppGeneratedWrapper(iface, compilation);
    }

    internal static bool TryExtractAttributeInterfaceTypes(
        AttributeData attr,
        out List<INamedTypeSymbol> interfaces)
    {
        interfaces = [];
        if (attr.ConstructorArguments.Length == 0)
        {
            return false;
        }

        foreach (var arg in attr.ConstructorArguments)
        {
            if (arg.Kind == TypedConstantKind.Array)
            {
                if (arg.IsNull)
                {
                    return false;
                }

                foreach (var elem in arg.Values)
                {
                    if (elem.Value is not INamedTypeSymbol named || named.TypeKind != TypeKind.Interface)
                    {
                        return false;
                    }

                    interfaces.Add(named);
                }
            }
            else if (arg.Kind == TypedConstantKind.Type)
            {
                if (arg.Value is not INamedTypeSymbol named || named.TypeKind != TypeKind.Interface)
                {
                    return false;
                }

                interfaces.Add(named);
            }
            else
            {
                return false;
            }
        }

        return interfaces.Count > 0;
    }

    internal static bool TryExtractStaticTypeOfList(
        IOperation operation,
        out List<INamedTypeSymbol> interfaces)
    {
        interfaces = [];
        var current = UnwrapConversionsAndParens(operation);

        if (current is IArrayCreationOperation arrayCreation)
        {
            if (arrayCreation.Initializer is null)
            {
                return false;
            }

            return ExtractTypeOfElements(arrayCreation.Initializer.ElementValues, interfaces);
        }

        if (current is IArrayInitializerOperation arrayInit)
        {
            return ExtractTypeOfElements(arrayInit.ElementValues, interfaces);
        }

        if (current is ICollectionExpressionOperation collectionExpr)
        {
            return ExtractTypeOfElements(collectionExpr.Elements, interfaces);
        }

        return false;
    }

    private static bool ExtractTypeOfElements(
        ImmutableArray<IOperation> elements,
        List<INamedTypeSymbol> interfaces)
    {
        if (elements.IsEmpty)
        {
            return false;
        }

        foreach (var elem in elements)
        {
            var unwrapped = UnwrapConversionsAndParens(elem);
            if (unwrapped is not ITypeOfOperation typeOfOp ||
                typeOfOp.TypeOperand is not INamedTypeSymbol named ||
                named.TypeKind != TypeKind.Interface)
            {
                return false;
            }

            interfaces.Add(named);
        }

        return interfaces.Count > 0;
    }

    private static IOperation UnwrapConversionsAndParens(IOperation operation)
    {
        var current = operation;
        while (current is IConversionOperation or IParenthesizedOperation)
        {
            current = current is IConversionOperation conv
                ? conv.Operand
                : ((IParenthesizedOperation)current).Operand;
        }

        return current;
    }

    internal static INamedTypeSymbol? TryFindRegisteredTargetBaseType(IOperation operation)
    {
        for (var current = operation.Parent; current is not null; current = current.Parent)
        {
            if (current is IInvocationOperation inv &&
                string.Equals(inv.TargetMethod.Name, "RegisterTypeInIl2Cpp", StringComparison.Ordinal) &&
                Il2CppSymbols.IsExactType(inv.TargetMethod.ContainingType, Il2CppInjectionNamespace, ClassInjectorMetadataName))
            {
                if (inv.TargetMethod.TypeArguments.Length == 1 &&
                    inv.TargetMethod.TypeArguments[0] is INamedTypeSymbol genericTarget)
                {
                    return genericTarget.BaseType;
                }

                if (inv.Arguments.Length >= 1 &&
                    UnwrapConversionsAndParens(inv.Arguments[0].Value) is ITypeOfOperation typeOfArg &&
                    typeOfArg.TypeOperand is INamedTypeSymbol typeofTarget)
                {
                    return typeofTarget.BaseType;
                }

                return null;
            }
        }

        return null;
    }
}
