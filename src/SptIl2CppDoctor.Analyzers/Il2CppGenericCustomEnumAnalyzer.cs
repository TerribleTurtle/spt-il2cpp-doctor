using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace SptIl2CppDoctor.Analyzers;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class Il2CppGenericCustomEnumAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(DiagnosticDescriptors.Sptil025CustomEnumInIl2CppGeneric);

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
            var compilation = compilationContext.Compilation;
            if (!Il2CppSymbols.ReferencesBepInExIl2Cpp(compilation))
            {
                return;
            }

            var privateMetadataProbe = Il2CppSymbols.CreatePrivateMetadataProbe(compilation);
            var deferOperations = CoexistencePolicy.ShouldDeferOverlappingRules(compilationContext);

            // Base-type and interface lists are never checked by upstream SPT0106; always keep active.
            compilationContext.RegisterSyntaxNodeAction(
                syntaxContext => AnalyzeBaseTypeSyntax(syntaxContext, privateMetadataProbe),
                SyntaxKind.SimpleBaseType,
                SyntaxKind.PrimaryConstructorBaseType);

            // In auto (with SPTushonka.Analyzers.IL2CPP) / defer mode, defer operation-level overlaps
            // (new, static property, call) to upstream SPT0106 to avoid duplicate squiggles.
            if (!deferOperations)
            {
                compilationContext.RegisterOperationAction(
                    opContext => AnalyzeObjectCreation(opContext, privateMetadataProbe),
                    OperationKind.ObjectCreation);

                compilationContext.RegisterOperationAction(
                    opContext => AnalyzePropertyReference(opContext, privateMetadataProbe),
                    OperationKind.PropertyReference);

                compilationContext.RegisterOperationAction(
                    opContext => AnalyzeInvocation(opContext, privateMetadataProbe),
                    OperationKind.Invocation);
            }
        });
    }

    private static void AnalyzeBaseTypeSyntax(
        SyntaxNodeAnalysisContext context,
        CSharpCompilation privateMetadataProbe)
    {
        if (context.Node is not BaseTypeSyntax baseTypeSyntax ||
            baseTypeSyntax.Parent is not BaseListSyntax { Parent: TypeDeclarationSyntax typeDecl })
        {
            return;
        }

        if (context.SemanticModel.GetTypeInfo(baseTypeSyntax.Type, context.CancellationToken).Type is not INamedTypeSymbol baseOrInterfaceType)
        {
            return;
        }

        var declaringType = context.SemanticModel.GetDeclaredSymbol(typeDecl, context.CancellationToken);
        InspectNamedTypeForCustomEnums(
            baseOrInterfaceType,
            context.Compilation,
            privateMetadataProbe,
            enclosingTypeForCircularCheck: declaringType,
            resolveLocation: () => baseTypeSyntax.Type.GetLocation(),
            report: context.ReportDiagnostic);
    }

    private static void AnalyzeObjectCreation(
        OperationAnalysisContext context,
        CSharpCompilation privateMetadataProbe)
    {
        var creation = (IObjectCreationOperation)context.Operation;
        if (creation.Type is not INamedTypeSymbol createdType)
        {
            return;
        }

        InspectNamedTypeForCustomEnums(
            createdType,
            context.Compilation,
            privateMetadataProbe,
            enclosingTypeForCircularCheck: null,
            resolveLocation: () => creation.Syntax.GetLocation(),
            report: context.ReportDiagnostic);
    }

    private static void AnalyzePropertyReference(
        OperationAnalysisContext context,
        CSharpCompilation privateMetadataProbe)
    {
        var propRef = (IPropertyReferenceOperation)context.Operation;
        if (!propRef.Property.IsStatic || propRef.Property.ContainingType is not { } containingType)
        {
            return;
        }

        InspectNamedTypeForCustomEnums(
            containingType,
            context.Compilation,
            privateMetadataProbe,
            enclosingTypeForCircularCheck: null,
            resolveLocation: () => propRef.Syntax.GetLocation(),
            report: context.ReportDiagnostic);
    }

    private static void AnalyzeInvocation(
        OperationAnalysisContext context,
        CSharpCompilation privateMetadataProbe)
    {
        var invocation = (IInvocationOperation)context.Operation;
        var targetMethod = invocation.TargetMethod;
        var containingType = targetMethod.ContainingType;
        if (containingType is null)
        {
            return;
        }

        Location? cachedLocation = null;
        Location GetLocation() => cachedLocation ??= invocation.Syntax.GetLocation();

        if (targetMethod.IsStatic)
        {
            InspectNamedTypeForCustomEnums(
                containingType,
                context.Compilation,
                privateMetadataProbe,
                enclosingTypeForCircularCheck: null,
                resolveLocation: GetLocation,
                report: context.ReportDiagnostic);
        }

        if (targetMethod.TypeArguments.Length > 0 &&
            IsGeneratedIl2CppType(containingType, context.Compilation, privateMetadataProbe))
        {
            var reportedDirect = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
            var visitedNested = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
            var reportedNested = new HashSet<(INamedTypeSymbol GenericType, INamedTypeSymbol CustomEnum)>(SymbolPairComparer.Instance);
            foreach (var typeArg in targetMethod.TypeArguments)
            {
                if (IsCustomManagedEnum(typeArg, context.Compilation, privateMetadataProbe, out var customEnum))
                {
                    if (reportedDirect.Add(customEnum))
                    {
                        ReportCustomEnum(
                            context.ReportDiagnostic,
                            GetLocation(),
                            genericSymbolDisplay: targetMethod.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat),
                            customEnum,
                            enclosingCircularType: null);
                    }
                }
                else if (typeArg is INamedTypeSymbol nestedNamed)
                {
                    InspectNamedTypeForCustomEnums(
                        nestedNamed,
                        context.Compilation,
                        privateMetadataProbe,
                        enclosingTypeForCircularCheck: null,
                        resolveLocation: GetLocation,
                        report: context.ReportDiagnostic,
                        visited: visitedNested,
                        reported: reportedNested);
                }
            }
        }
    }

    private static void InspectNamedTypeForCustomEnums(
        INamedTypeSymbol rootType,
        Compilation compilation,
        CSharpCompilation privateMetadataProbe,
        INamedTypeSymbol? enclosingTypeForCircularCheck,
        Func<Location> resolveLocation,
        Action<Diagnostic> report,
        HashSet<INamedTypeSymbol>? visited = null,
        HashSet<(INamedTypeSymbol GenericType, INamedTypeSymbol CustomEnum)>? reported = null)
    {
        visited ??= new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        reported ??= new HashSet<(INamedTypeSymbol GenericType, INamedTypeSymbol CustomEnum)>(SymbolPairComparer.Instance);
        Location? cachedLocation = null;

        void Walk(INamedTypeSymbol type)
        {
            if (type.TypeKind == TypeKind.Error || !visited.Add(type))
            {
                return;
            }

            for (var current = type; current is not null; current = current.ContainingType)
            {
                if (current.TypeArguments.Length == 0 || IsIl2CppInteropRuntimeType(current))
                {
                    continue;
                }

                if (!IsGeneratedIl2CppType(current, compilation, privateMetadataProbe))
                {
                    if (current.BaseType is { } wrappedBase)
                    {
                        Walk(wrappedBase);
                    }

                    foreach (var wrappedIface in current.Interfaces)
                    {
                        Walk(wrappedIface);
                    }

                    continue;
                }

                foreach (var typeArg in current.TypeArguments)
                {
                    if (IsCustomManagedEnum(typeArg, compilation, privateMetadataProbe, out var customEnum))
                    {
                        if (reported.Add((current, customEnum)))
                        {
                            var circularEnclosing = enclosingTypeForCircularCheck is not null &&
                                IsNestedInsideType(customEnum, enclosingTypeForCircularCheck)
                                ? enclosingTypeForCircularCheck
                                : null;

                            cachedLocation ??= resolveLocation();
                            ReportCustomEnum(
                                report,
                                cachedLocation,
                                genericSymbolDisplay: current.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat),
                                customEnum,
                                circularEnclosing);
                        }
                    }
                    else if (typeArg is INamedTypeSymbol nestedNamed)
                    {
                        Walk(nestedNamed);
                    }
                }
            }
        }

        Walk(rootType);
    }

    private static bool IsGeneratedIl2CppType(
        INamedTypeSymbol? type,
        Compilation compilation,
        CSharpCompilation privateMetadataProbe)
    {
        if (type is null || type.TypeKind == TypeKind.Error)
        {
            return false;
        }

        if (IsIl2CppInteropRuntimeType(type))
        {
            return false;
        }

        return Il2CppSymbols.IsIl2CppGeneratedWrapper(type, compilation, privateMetadataProbe);
    }

    private static bool IsIl2CppInteropRuntimeType(INamedTypeSymbol type)
    {
        if (string.Equals(type.ContainingAssembly?.Name, "Il2CppInterop.Runtime", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var ns = type.ContainingNamespace;
        if (ns is null || ns.IsGlobalNamespace)
        {
            return false;
        }

        var fullNs = ns.ToDisplayString();
        return string.Equals(fullNs, "Il2CppInterop", StringComparison.Ordinal) ||
               fullNs.StartsWith("Il2CppInterop.", StringComparison.Ordinal);
    }

    private static bool IsCustomManagedEnum(
        ITypeSymbol typeArg,
        Compilation compilation,
        CSharpCompilation privateMetadataProbe,
        out INamedTypeSymbol customEnum)
    {
        if (typeArg is INamedTypeSymbol { TypeKind: TypeKind.Enum } enumType &&
            !Il2CppSymbols.IsIl2CppGeneratedWrapper(enumType, compilation, privateMetadataProbe))
        {
            customEnum = enumType;
            return true;
        }

        customEnum = null!;
        return false;
    }

    private static bool IsNestedInsideType(INamedTypeSymbol nestedType, INamedTypeSymbol enclosingType)
    {
        var enclosingOriginal = enclosingType.OriginalDefinition;
        for (var current = nestedType.ContainingType; current is not null; current = current.ContainingType)
        {
            if (SymbolEqualityComparer.Default.Equals(current.OriginalDefinition, enclosingOriginal))
            {
                return true;
            }
        }

        return false;
    }

    private static void ReportCustomEnum(
        Action<Diagnostic> report,
        Location location,
        string genericSymbolDisplay,
        INamedTypeSymbol customEnum,
        INamedTypeSymbol? enclosingCircularType)
    {
        var enumDisplay = customEnum.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat);
        string message;
        if (enclosingCircularType is not null)
        {
            var enclosingDisplay = enclosingCircularType.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat);
            message =
                $"Type '{enclosingDisplay}' passes its own nested managed (non-IL2CPP) enum '{enumDisplay}' to generated IL2CPP generic '{genericSymbolDisplay}'; " +
                $"this causes circular static constructor initialization in Il2CppClassPointerStore<{enumDisplay}>..cctor() (NullReferenceException) and EnumInjector cannot synthesize a complete native generic value-type specialization — " +
                "use a built-in IL2CPP enum (optionally extended via EnumInjector.InjectEnumValues<T>) or a non-generic/dynamic IL2CPP base instead";
        }
        else
        {
            message =
                $"Managed (non-IL2CPP) enum '{enumDisplay}' cannot be used as a generic type argument on generated IL2CPP generic '{genericSymbolDisplay}'; " +
                "IL2CPP has no AOT value-type specialization for managed enums (even after EnumInjector.RegisterEnumInIl2Cpp<T>(), which constructs an incomplete native Il2CppClass) — " +
                "use a built-in IL2CPP enum (optionally extended via EnumInjector.InjectEnumValues<T>) or a non-generic/dynamic IL2CPP base instead";
        }

        report(Diagnostic.Create(
            DiagnosticDescriptors.Sptil025CustomEnumInIl2CppGeneric,
            location,
            message));
    }

    private sealed class SymbolPairComparer : IEqualityComparer<(INamedTypeSymbol GenericType, INamedTypeSymbol CustomEnum)>
    {
        public static readonly SymbolPairComparer Instance = new();

        public bool Equals(
            (INamedTypeSymbol GenericType, INamedTypeSymbol CustomEnum) x,
            (INamedTypeSymbol GenericType, INamedTypeSymbol CustomEnum) y)
        {
            return SymbolEqualityComparer.Default.Equals(x.GenericType, y.GenericType) &&
                   SymbolEqualityComparer.Default.Equals(x.CustomEnum, y.CustomEnum);
        }

        public int GetHashCode((INamedTypeSymbol GenericType, INamedTypeSymbol CustomEnum) obj)
        {
            unchecked
            {
                return (SymbolEqualityComparer.Default.GetHashCode(obj.GenericType) * 397) ^
                       SymbolEqualityComparer.Default.GetHashCode(obj.CustomEnum);
            }
        }
    }
}
