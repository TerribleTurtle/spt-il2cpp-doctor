using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Threading;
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
            var runtimeVersion = Il2CppSymbols.GetIl2CppInteropRuntimeVersion(compilation);
            var supportsRegisteredCustomEnums = Il2CppSymbols.IsVersionAtLeast(runtimeVersion, 1, 6, 30);

            if (!supportsRegisteredCustomEnums)
            {
                // Il2CppInterop.Runtime <= 1.6.29 (or unversioned stub): EnumInjector.RegisterEnumInIl2Cpp
                // constructs an incomplete native Il2CppClass, so report immediately for fast IDE feedback.
                RegisterDetectionActions(
                    compilationContext,
                    privateMetadataProbe,
                    deferOperations,
                    recordFinding: static (report, finding) =>
                        ReportCustomEnum(report, finding, supportsRegisteredCustomEnums: false));
                return;
            }

            // Il2CppInterop.Runtime >= 1.6.30 fixes EnumInjector.RegisterEnumInIl2Cpp<T>() for game generics
            // (InterfaceOffsets, Public|Static enum fields, StackSlotSize, ValueType). Track explicit enum
            // registrations across the compilation and only flag unregistered custom enums at CompilationEnd.
            var registeredEnums = new ConcurrentDictionary<ISymbol, byte>(SymbolEqualityComparer.Default);
            var pendingFindings = new ConcurrentBag<PendingFinding>();
            var hasDynamicEnumRegistration = 0;

            compilationContext.RegisterOperationAction(
                opContext => RecordEnumRegistration(
                    (IInvocationOperation)opContext.Operation,
                    registeredEnums,
                    ref hasDynamicEnumRegistration),
                OperationKind.Invocation);

            RegisterDetectionActions(
                compilationContext,
                privateMetadataProbe,
                deferOperations,
                recordFinding: (_, finding) => pendingFindings.Add(finding));

            compilationContext.RegisterCompilationEndAction(endContext =>
            {
                if (Volatile.Read(ref hasDynamicEnumRegistration) != 0)
                {
                    return;
                }

                foreach (var finding in pendingFindings)
                {
                    if (registeredEnums.ContainsKey(finding.CustomEnum))
                    {
                        continue;
                    }

                    ReportCustomEnum(endContext.ReportDiagnostic, finding, supportsRegisteredCustomEnums: true);
                }
            });
        });
    }

    private static void RegisterDetectionActions(
        CompilationStartAnalysisContext compilationContext,
        CSharpCompilation privateMetadataProbe,
        bool deferOperations,
        Action<Action<Diagnostic>, PendingFinding> recordFinding)
    {
        // Base-type and interface lists are never checked by upstream SPT0106; always keep active.
        compilationContext.RegisterSyntaxNodeAction(
            syntaxContext => AnalyzeBaseTypeSyntax(syntaxContext, privateMetadataProbe, recordFinding),
            SyntaxKind.SimpleBaseType,
            SyntaxKind.PrimaryConstructorBaseType);

        // In auto (with SPTushonka.Analyzers.IL2CPP) / defer mode, defer operation-level overlaps
        // (new, static property, call) to upstream SPT0106 to avoid duplicate squiggles.
        if (!deferOperations)
        {
            compilationContext.RegisterOperationAction(
                opContext => AnalyzeObjectCreation(opContext, privateMetadataProbe, recordFinding),
                OperationKind.ObjectCreation);

            compilationContext.RegisterOperationAction(
                opContext => AnalyzePropertyReference(opContext, privateMetadataProbe, recordFinding),
                OperationKind.PropertyReference);

            compilationContext.RegisterOperationAction(
                opContext => AnalyzeInvocation(opContext, privateMetadataProbe, recordFinding),
                OperationKind.Invocation);
        }
    }

    private static void RecordEnumRegistration(
        IInvocationOperation invocation,
        ConcurrentDictionary<ISymbol, byte> registeredEnums,
        ref int hasDynamicEnumRegistration)
    {
        var targetMethod = invocation.TargetMethod;
        if (!string.Equals(targetMethod.Name, "RegisterEnumInIl2Cpp", StringComparison.Ordinal) ||
            !Il2CppSymbols.IsExactType(targetMethod.ContainingType, "Il2CppInterop.Runtime.Injection", "EnumInjector"))
        {
            return;
        }

        if (targetMethod.TypeArguments.Length == 1)
        {
            var typeArg = targetMethod.TypeArguments[0];
            if (typeArg is INamedTypeSymbol { TypeKind: TypeKind.Enum } enumSymbol)
            {
                RecordEnumTypeSymbol(enumSymbol, registeredEnums, ref hasDynamicEnumRegistration);
            }
            else if (typeArg.TypeKind == TypeKind.TypeParameter)
            {
                Interlocked.Exchange(ref hasDynamicEnumRegistration, 1);
            }

            return;
        }

        if (targetMethod.TypeArguments.Length == 0 && invocation.Arguments.Length > 0)
        {
            IArgumentOperation? typeArgOp = null;
            foreach (var arg in invocation.Arguments)
            {
                if (string.Equals(arg.Parameter?.Name, "type", StringComparison.Ordinal))
                {
                    typeArgOp = arg;
                    break;
                }
            }

            typeArgOp ??= invocation.Arguments[0];
            var value = UnwrapImplicitConversions(typeArgOp.Value);
            if (value is ITypeOfOperation typeOfOp)
            {
                if (typeOfOp.TypeOperand is INamedTypeSymbol { TypeKind: TypeKind.Enum } enumSymbol)
                {
                    RecordEnumTypeSymbol(enumSymbol, registeredEnums, ref hasDynamicEnumRegistration);
                }
                else if (typeOfOp.TypeOperand.TypeKind == TypeKind.TypeParameter)
                {
                    Interlocked.Exchange(ref hasDynamicEnumRegistration, 1);
                }
            }
            else
            {
                Interlocked.Exchange(ref hasDynamicEnumRegistration, 1);
            }
        }
    }

    private static void RecordEnumTypeSymbol(
        INamedTypeSymbol enumSymbol,
        ConcurrentDictionary<ISymbol, byte> registeredEnums,
        ref int hasDynamicEnumRegistration)
    {
        if (ContainsOpenTypeParameter(enumSymbol))
        {
            Interlocked.Exchange(ref hasDynamicEnumRegistration, 1);
            return;
        }

        registeredEnums.TryAdd(enumSymbol, 0);
    }

    private static bool ContainsOpenTypeParameter(ITypeSymbol type)
    {
        if (type.TypeKind == TypeKind.TypeParameter)
        {
            return true;
        }

        if (type is IArrayTypeSymbol arrayType)
        {
            return ContainsOpenTypeParameter(arrayType.ElementType);
        }

        if (type is INamedTypeSymbol named)
        {
            for (var current = named; current is not null; current = current.ContainingType)
            {
                foreach (var typeArg in current.TypeArguments)
                {
                    if (ContainsOpenTypeParameter(typeArg))
                    {
                        return true;
                    }
                }
            }
        }

        return false;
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

    private static void AnalyzeBaseTypeSyntax(
        SyntaxNodeAnalysisContext context,
        CSharpCompilation privateMetadataProbe,
        Action<Action<Diagnostic>, PendingFinding> recordFinding)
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
            onFinding: finding => recordFinding(context.ReportDiagnostic, finding));
    }

    private static void AnalyzeObjectCreation(
        OperationAnalysisContext context,
        CSharpCompilation privateMetadataProbe,
        Action<Action<Diagnostic>, PendingFinding> recordFinding)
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
            onFinding: finding => recordFinding(context.ReportDiagnostic, finding));
    }

    private static void AnalyzePropertyReference(
        OperationAnalysisContext context,
        CSharpCompilation privateMetadataProbe,
        Action<Action<Diagnostic>, PendingFinding> recordFinding)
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
            onFinding: finding => recordFinding(context.ReportDiagnostic, finding));
    }

    private static void AnalyzeInvocation(
        OperationAnalysisContext context,
        CSharpCompilation privateMetadataProbe,
        Action<Action<Diagnostic>, PendingFinding> recordFinding)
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
                onFinding: finding => recordFinding(context.ReportDiagnostic, finding));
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
                        recordFinding(
                            context.ReportDiagnostic,
                            new PendingFinding(
                                GetLocation(),
                                genericSymbolDisplay: targetMethod.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat),
                                customEnum,
                                enclosingCircularType: null));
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
                        onFinding: finding => recordFinding(context.ReportDiagnostic, finding),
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
        Action<PendingFinding> onFinding,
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
                            onFinding(new PendingFinding(
                                cachedLocation,
                                genericSymbolDisplay: current.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat),
                                customEnum,
                                circularEnclosing));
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
        if (string.Equals(type.ContainingAssembly?.Name, Il2CppSymbols.Il2CppInteropRuntimeAssemblyName, StringComparison.OrdinalIgnoreCase))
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
        PendingFinding finding,
        bool supportsRegisteredCustomEnums)
    {
        var enumDisplay = finding.CustomEnum.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat);
        string message;
        if (supportsRegisteredCustomEnums)
        {
            if (finding.EnclosingCircularType is not null)
            {
                var enclosingDisplay = finding.EnclosingCircularType.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat);
                message =
                    $"Type '{enclosingDisplay}' passes its own nested managed (non-IL2CPP) enum '{enumDisplay}' to generated IL2CPP generic '{finding.GenericSymbolDisplay}' without a matching EnumInjector.RegisterEnumInIl2Cpp<{enumDisplay}>() call; " +
                    $"Il2CppInjection.RegisterAll and lazy first-use registration skip enums and trigger circular static constructor initialization in Il2CppClassPointerStore<{enumDisplay}>..cctor() — " +
                    $"call EnumInjector.RegisterEnumInIl2Cpp<{enumDisplay}>() before registering '{enclosingDisplay}', or use a built-in IL2CPP enum (optionally extended via EnumInjector.InjectEnumValues<T>) or a non-generic/dynamic IL2CPP base instead";
            }
            else
            {
                message =
                    $"Managed (non-IL2CPP) enum '{enumDisplay}' is passed as a generic type argument to generated IL2CPP generic '{finding.GenericSymbolDisplay}' without a matching EnumInjector.RegisterEnumInIl2Cpp<{enumDisplay}>() call; " +
                    "Il2CppInjection.RegisterAll and lazy first-use registration skip enums, causing TypeLoadException at runtime — " +
                    $"call EnumInjector.RegisterEnumInIl2Cpp<{enumDisplay}>() before registering or using '{finding.GenericSymbolDisplay}', or use a built-in IL2CPP enum (optionally extended via EnumInjector.InjectEnumValues<T>) or a non-generic/dynamic IL2CPP base instead";
            }
        }
        else if (finding.EnclosingCircularType is not null)
        {
            var enclosingDisplay = finding.EnclosingCircularType.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat);
            message =
                $"Type '{enclosingDisplay}' passes its own nested managed (non-IL2CPP) enum '{enumDisplay}' to generated IL2CPP generic '{finding.GenericSymbolDisplay}'; " +
                $"this triggers circular static constructor initialization in Il2CppClassPointerStore<{enumDisplay}>..cctor() when unregistered, and Il2CppInterop.Runtime <= 1.6.29 constructs an incomplete native Il2CppClass for EnumInjector.RegisterEnumInIl2Cpp<T>() — " +
                "upgrade to Il2CppInterop.Runtime 1.6.30+ and call EnumInjector.RegisterEnumInIl2Cpp<T>() before class registration, or use a built-in IL2CPP enum (optionally extended via EnumInjector.InjectEnumValues<T>) or a non-generic/dynamic IL2CPP base instead";
        }
        else
        {
            message =
                $"Managed (non-IL2CPP) enum '{enumDisplay}' cannot be used as a generic type argument on generated IL2CPP generic '{finding.GenericSymbolDisplay}' on Il2CppInterop.Runtime <= 1.6.29; " +
                "EnumInjector.RegisterEnumInIl2Cpp<T>() constructs an incomplete native Il2CppClass (missing InterfaceOffsets, StackSlotSize, and Public|Static enum fields) until Il2CppInterop.Runtime 1.6.30+ — " +
                "upgrade to Il2CppInterop.Runtime 1.6.30+ and call EnumInjector.RegisterEnumInIl2Cpp<T>() before class registration, or use a built-in IL2CPP enum (optionally extended via EnumInjector.InjectEnumValues<T>) or a non-generic/dynamic IL2CPP base instead";
        }

        report(Diagnostic.Create(
            DiagnosticDescriptors.Sptil025CustomEnumInIl2CppGeneric,
            finding.Location,
            message));
    }

    private readonly struct PendingFinding
    {
        public PendingFinding(
            Location location,
            string genericSymbolDisplay,
            INamedTypeSymbol customEnum,
            INamedTypeSymbol? enclosingCircularType)
        {
            Location = location;
            GenericSymbolDisplay = genericSymbolDisplay;
            CustomEnum = customEnum;
            EnclosingCircularType = enclosingCircularType;
        }

        public Location Location { get; }
        public string GenericSymbolDisplay { get; }
        public INamedTypeSymbol CustomEnum { get; }
        public INamedTypeSymbol? EnclosingCircularType { get; }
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
