using System.Collections.Immutable;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace SptIl2CppDoctor.Analyzers;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class Il2CppReflectionTypeArrayAnalyzer : DiagnosticAnalyzer
{
    private const int MaxBaseWalkDepth = 32;
    private const int MaxTypeWalkDepth = 6;
    private const int BindingFlagsDeclaredOnly = 2;

    private readonly struct ResolvedTypeEntry
    {
        public ResolvedTypeEntry(ITypeSymbol? type, bool isByRef)
        {
            Type = type;
            IsByRef = isByRef;
        }

        public ITypeSymbol? Type { get; }
        public bool IsByRef { get; }
    }

    private readonly struct ReflectionSignatureQuery
    {
        public ReflectionSignatureQuery(
            ITypeSymbol targetType,
            string? memberName,
            bool isConstructor,
            bool isProperty,
            bool isDeclaredOnly,
            IOperation typesArrayArg,
            string apiDisplayName)
        {
            TargetType = targetType;
            MemberName = memberName;
            IsConstructor = isConstructor;
            IsProperty = isProperty;
            IsDeclaredOnly = isDeclaredOnly;
            TypesArrayArg = typesArrayArg;
            ApiDisplayName = apiDisplayName;
        }

        public ITypeSymbol TargetType { get; }
        public string? MemberName { get; }
        public bool IsConstructor { get; }
        public bool IsProperty { get; }
        public bool IsDeclaredOnly { get; }
        public IOperation TypesArrayArg { get; }
        public string ApiDisplayName { get; }
    }

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(DiagnosticDescriptors.Sptil028ClrTypeInIl2CppReflectionSignature);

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

            var lazyPrivateProbe = new Lazy<CSharpCompilation>(
                () => Il2CppSymbols.CreatePrivateMetadataProbe(compilation),
                LazyThreadSafetyMode.ExecutionAndPublication);

            compilationContext.RegisterOperationAction(
                opContext => AnalyzeInvocation(opContext, compilation, lazyPrivateProbe),
                OperationKind.Invocation);
        });
    }

    private static void AnalyzeInvocation(
        OperationAnalysisContext context,
        Compilation compilation,
        Lazy<CSharpCompilation> lazyPrivateProbe)
    {
        var invocation = (IInvocationOperation)context.Operation;
        if (!TryExtractReflectionSignatureQuery(invocation, compilation, out var query))
        {
            return;
        }

        if (query.TargetType is not INamedTypeSymbol namedType ||
            namedType.TypeKind is not (TypeKind.Class or TypeKind.Interface) ||
            namedType.IsValueType)
        {
            return;
        }

        var originalType = namedType.OriginalDefinition;
        if (Il2CppSymbols.IsExactType(originalType, "Il2CppInterop.Runtime.InteropTypes", "Il2CppObjectBase"))
        {
            return;
        }

        var isIl2CppTarget = namedType.TypeKind == TypeKind.Interface
            ? Il2CppSymbols.ImplementsInterface(namedType, "Il2CppInterop.Runtime.InteropTypes", "IIl2CppObjectBase")
            : Il2CppSymbols.InheritsFrom(namedType, "Il2CppInterop.Runtime.InteropTypes", "Il2CppObjectBase") &&
              Il2CppSymbols.IsIl2CppGeneratedWrapper(namedType, compilation, lazyPrivateProbe.Value);

        if (!isIl2CppTarget)
        {
            return;
        }

        if (!TryExtractTypeArrayEntries(query.TypesArrayArg, invocation, compilation, out var entries) ||
            entries.Count == 0)
        {
            return;
        }

        var offendingPairs = new List<(string BadDisplay, string SuggestedDisplay)>();
        var allResolved = true;

        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            if (entry.Type is null)
            {
                allResolved = false;
                continue;
            }

            if (TryFindInvalidClrTypeForIl2CppSignature(entry.Type, depth: 0, out var offending, out var suggested))
            {
                var badDisplay = offending.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat);
                var duplicate = false;
                for (var j = 0; j < offendingPairs.Count; j++)
                {
                    if (string.Equals(offendingPairs[j].BadDisplay, badDisplay, StringComparison.Ordinal))
                    {
                        duplicate = true;
                        break;
                    }
                }

                if (!duplicate)
                {
                    offendingPairs.Add((badDisplay, suggested));
                }
            }
        }

        if (offendingPairs.Count == 0)
        {
            return;
        }

        // Zero-FP guard: if the target type genuinely declares (or inherits) a non-synthetic method/ctor/indexer
        // matching this exact parameter list (e.g. object.Equals(object)), do not flag.
        if (allResolved &&
            HasRealNonSyntheticMatchingMember(namedType, query, entries, compilation, lazyPrivateProbe))
        {
            return;
        }

        var targetDisplay = namedType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
        var memberSuffix = query.IsConstructor
            ? "..ctor"
            : !string.IsNullOrEmpty(query.MemberName)
                ? $".{query.MemberName}"
                : string.Empty;

        var badList = string.Join(", ", offendingPairs.Select(static p => $"'{p.BadDisplay}' -> '{p.SuggestedDisplay}'"));
        var message =
            $"Call to '{query.ApiDisplayName}' on IL2CPP type '{targetDisplay}{memberSuffix}' passes managed CLR type(s) in its Type[] signature ({badList}); " +
            "generated IL2CPP methods use Il2CppSystem.* and Il2CppStructArray<T>/Il2CppReferenceArray<T>/Il2CppStringArray parameters, so this lookup returns null or hits an unpatchable synthetic [OverloadResolutionPriority(-1)] overload";

        context.ReportDiagnostic(
            Diagnostic.Create(
                DiagnosticDescriptors.Sptil028ClrTypeInIl2CppReflectionSignature,
                query.TypesArrayArg.Syntax.GetLocation(),
                message));
    }

    private static bool TryExtractReflectionSignatureQuery(
        IInvocationOperation invocation,
        Compilation compilation,
        out ReflectionSignatureQuery query)
    {
        query = default;
        var method = invocation.TargetMethod;
        var containingType = method.ContainingType;
        if (containingType is null || containingType.TypeKind == TypeKind.Error)
        {
            return false;
        }

        if (Il2CppSymbols.IsExactType(containingType, "HarmonyLib", "AccessTools"))
        {
            return TryExtractAccessToolsQuery(invocation, method, compilation, out query);
        }

        if (Il2CppSymbols.IsExactType(containingType, "System", "Type") ||
            Il2CppSymbols.IsExactType(containingType, "System.Reflection", "TypeInfo") ||
            Il2CppSymbols.IsExactType(containingType, "System.Reflection", "IReflect"))
        {
            return TryExtractSystemTypeQuery(invocation, method, containingType, compilation, out query);
        }

        return false;
    }

    private static bool TryExtractAccessToolsQuery(
        IInvocationOperation invocation,
        IMethodSymbol method,
        Compilation compilation,
        out ReflectionSignatureQuery query)
    {
        query = default;
        var name = method.Name;
        var isMethod = name is "Method" or "DeclaredMethod";
        var isCtor = name is "Constructor" or "DeclaredConstructor";
        if (!isMethod && !isCtor)
        {
            return false;
        }

        var isDeclaredOnly = name is "DeclaredMethod" or "DeclaredConstructor";
        var orderedArgs = Il2CppFieldReflectionAnalyzer.OrderArgumentsByParameterOrdinal(invocation);
        var parameters = method.Parameters;

        IOperation? typesArrayArg = null;
        for (var i = 0; i < parameters.Length && i < orderedArgs.Length; i++)
        {
            if (IsSystemTypeArray(parameters[i].Type) &&
                string.Equals(parameters[i].Name, "parameters", StringComparison.Ordinal))
            {
                typesArrayArg = orderedArgs[i];
                break;
            }
        }

        if (typesArrayArg is null)
        {
            return false;
        }

        ITypeSymbol? targetType = null;
        string? memberName = null;

        if (isMethod && parameters.Length >= 1 && parameters[0].Type.SpecialType == SpecialType.System_String)
        {
            if (!Il2CppFieldReflectionAnalyzer.TryResolveTypeColonField(orderedArgs[0], invocation, compilation, out targetType, out memberName))
            {
                return false;
            }
        }
        else if (parameters.Length >= 1 && Il2CppFieldReflectionAnalyzer.IsSystemType(parameters[0].Type))
        {
            targetType = Il2CppFieldReflectionAnalyzer.TryResolveStaticType(orderedArgs[0], invocation, compilation, depth: 0);
            if (targetType is null)
            {
                return false;
            }

            if (isMethod && parameters.Length >= 2 && parameters[1].Type.SpecialType == SpecialType.System_String)
            {
                memberName = Il2CppFieldReflectionAnalyzer.TryResolveConstantString(orderedArgs[1], invocation, depth: 0);
            }
        }
        else
        {
            return false;
        }

        query = new ReflectionSignatureQuery(
            targetType,
            memberName,
            isConstructor: isCtor,
            isProperty: false,
            isDeclaredOnly: isDeclaredOnly,
            typesArrayArg: typesArrayArg,
            apiDisplayName: $"AccessTools.{name}");
        return true;
    }

    private static bool TryExtractSystemTypeQuery(
        IInvocationOperation invocation,
        IMethodSymbol method,
        INamedTypeSymbol containingType,
        Compilation compilation,
        out ReflectionSignatureQuery query)
    {
        query = default;
        if (method.IsStatic || invocation.Instance is null)
        {
            return false;
        }

        var name = method.Name;
        var isMethod = string.Equals(name, "GetMethod", StringComparison.Ordinal);
        var isCtor = string.Equals(name, "GetConstructor", StringComparison.Ordinal);
        var isProperty = string.Equals(name, "GetProperty", StringComparison.Ordinal);
        if (!isMethod && !isCtor && !isProperty)
        {
            return false;
        }

        var orderedArgs = Il2CppFieldReflectionAnalyzer.OrderArgumentsByParameterOrdinal(invocation);
        var parameters = method.Parameters;
        IOperation? typesArrayArg = null;
        string? memberName = null;
        var isDeclaredOnly = false;

        for (var i = 0; i < parameters.Length && i < orderedArgs.Length; i++)
        {
            var argOp = orderedArgs[i];
            if (argOp is null)
            {
                continue;
            }

            var paramType = parameters[i].Type;
            if (IsSystemTypeArray(paramType))
            {
                typesArrayArg = argOp;
            }
            else if (paramType.SpecialType == SpecialType.System_String && memberName is null)
            {
                memberName = Il2CppFieldReflectionAnalyzer.TryResolveConstantString(argOp, invocation, depth: 0);
            }
            else if (Il2CppSymbols.IsExactType(paramType, "System.Reflection", "BindingFlags"))
            {
                var unwrappedFlags = Il2CppFieldReflectionAnalyzer.UnwrapTrivialConversions(argOp);
                if (unwrappedFlags.ConstantValue is { HasValue: true, Value: int flagInt } &&
                    (flagInt & BindingFlagsDeclaredOnly) != 0)
                {
                    isDeclaredOnly = true;
                }
            }
        }

        if (typesArrayArg is null)
        {
            return false;
        }

        var targetType = Il2CppFieldReflectionAnalyzer.TryResolveStaticType(invocation.Instance, invocation, compilation, depth: 0);
        if (targetType is null)
        {
            return false;
        }

        query = new ReflectionSignatureQuery(
            targetType,
            memberName,
            isConstructor: isCtor,
            isProperty: isProperty,
            isDeclaredOnly: isDeclaredOnly,
            typesArrayArg: typesArrayArg,
            apiDisplayName: $"{containingType.Name}.{name}");
        return true;
    }

    private static bool TryExtractTypeArrayEntries(
        IOperation typesArrayArg,
        IOperation contextOperation,
        Compilation compilation,
        out List<ResolvedTypeEntry> entries)
    {
        entries = new List<ResolvedTypeEntry>();
        var current = Il2CppFieldReflectionAnalyzer.UnwrapTrivialConversions(typesArrayArg);

        if (current is ILocalReferenceOperation localRef)
        {
            var initExpr = Il2CppFieldReflectionAnalyzer.TryResolveSingleBlockLocalValue(localRef.Local, contextOperation);
            if (initExpr is null)
            {
                return false;
            }

            current = Il2CppFieldReflectionAnalyzer.UnwrapTrivialConversions(initExpr);
            contextOperation = initExpr;
        }

        if (current is IArrayCreationOperation arrayCreation)
        {
            if (arrayCreation.Initializer is null)
            {
                return false;
            }

            foreach (var elem in arrayCreation.Initializer.ElementValues)
            {
                entries.Add(ResolveTypeArrayElement(elem, contextOperation, compilation));
            }

            return true;
        }

        if (current is ICollectionExpressionOperation collectionExpr)
        {
            foreach (var elem in collectionExpr.Elements)
            {
                if (elem is ISpreadOperation)
                {
                    return false;
                }

                entries.Add(ResolveTypeArrayElement(elem, contextOperation, compilation));
            }

            return true;
        }

        return false;
    }

    private static ResolvedTypeEntry ResolveTypeArrayElement(
        IOperation elem,
        IOperation contextOperation,
        Compilation compilation)
    {
        var unwrapped = Il2CppFieldReflectionAnalyzer.UnwrapTrivialConversions(elem);

        if (unwrapped is IInvocationOperation inv &&
            inv.Instance is not null &&
            Il2CppSymbols.IsExactType(inv.TargetMethod.ContainingType, "System", "Type"))
        {
            if (string.Equals(inv.TargetMethod.Name, "MakeByRefType", StringComparison.Ordinal))
            {
                var inner = ResolveTypeArrayElement(inv.Instance, inv, compilation);
                return new ResolvedTypeEntry(inner.Type, isByRef: true);
            }

            if (string.Equals(inv.TargetMethod.Name, "MakeArrayType", StringComparison.Ordinal))
            {
                var elemType = Il2CppFieldReflectionAnalyzer.TryResolveStaticType(inv.Instance, inv, compilation, depth: 0);
                if (elemType is not null)
                {
                    return new ResolvedTypeEntry(compilation.CreateArrayTypeSymbol(elemType), isByRef: false);
                }
            }

            if (string.Equals(inv.TargetMethod.Name, "MakePointerType", StringComparison.Ordinal))
            {
                var elemType = Il2CppFieldReflectionAnalyzer.TryResolveStaticType(inv.Instance, inv, compilation, depth: 0);
                if (elemType is not null)
                {
                    return new ResolvedTypeEntry(compilation.CreatePointerTypeSymbol(elemType), isByRef: false);
                }
            }

            if (string.Equals(inv.TargetMethod.Name, "MakeGenericType", StringComparison.Ordinal))
            {
                var genericDef = Il2CppFieldReflectionAnalyzer.TryResolveStaticType(inv.Instance, inv, compilation, depth: 0);
                if (genericDef is INamedTypeSymbol namedGeneric && namedGeneric.Arity > 0)
                {
                    var argEntries = TryResolveMakeGenericTypeArguments(inv, compilation);
                    if (argEntries is not null && argEntries.Length == namedGeneric.Arity)
                    {
                        return new ResolvedTypeEntry(namedGeneric.OriginalDefinition.Construct(argEntries), isByRef: false);
                    }
                }

                if (genericDef is not null)
                {
                    return new ResolvedTypeEntry(genericDef, isByRef: false);
                }
            }
        }

        var resolved = Il2CppFieldReflectionAnalyzer.TryResolveStaticType(unwrapped, contextOperation, compilation, depth: 0);
        return new ResolvedTypeEntry(resolved, isByRef: false);
    }

    internal static bool TryFindInvalidClrTypeForIl2CppSignature(
        ITypeSymbol type,
        int depth,
        out ITypeSymbol offendingType,
        out string suggestedReplacement)
    {
        offendingType = null!;
        suggestedReplacement = string.Empty;

        if (type.TypeKind == TypeKind.Error || depth > MaxTypeWalkDepth)
        {
            return false;
        }

        if (type is IArrayTypeSymbol arrayType)
        {
            offendingType = arrayType;
            var elemDisplay = arrayType.ElementType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
            suggestedReplacement = arrayType.ElementType.SpecialType == SpecialType.System_String
                ? "Il2CppStringArray"
                : arrayType.ElementType.IsUnmanagedType
                    ? $"Il2CppStructArray<{elemDisplay}>"
                    : $"Il2CppReferenceArray<{elemDisplay}>";
            return true;
        }

        if (type is IPointerTypeSymbol ptrType)
        {
            return TryFindInvalidClrTypeForIl2CppSignature(ptrType.PointedAtType, depth + 1, out offendingType, out suggestedReplacement);
        }

        if (type is not INamedTypeSymbol namedType)
        {
            return false;
        }

        if (IsAllowedClrScalarForIl2CppSignature(namedType))
        {
            return false;
        }

        var ns = namedType.ContainingNamespace;
        if (ns is not null && !ns.IsGlobalNamespace)
        {
            var nsString = ns.ToDisplayString();
            if (string.Equals(nsString, "System", StringComparison.Ordinal) ||
                nsString.StartsWith("System.", StringComparison.Ordinal))
            {
                offendingType = namedType;
                var display = namedType.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat);
                suggestedReplacement = display.StartsWith("System.", StringComparison.Ordinal)
                    ? "Il2Cpp" + display
                    : "Il2CppSystem." + namedType.Name;
                return true;
            }
        }

        foreach (var typeArg in namedType.TypeArguments)
        {
            if (TryFindInvalidClrTypeForIl2CppSignature(typeArg, depth + 1, out offendingType, out suggestedReplacement))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsAllowedClrScalarForIl2CppSignature(INamedTypeSymbol type)
    {
        return type.SpecialType is
            SpecialType.System_Void or
            SpecialType.System_Boolean or
            SpecialType.System_Char or
            SpecialType.System_SByte or
            SpecialType.System_Byte or
            SpecialType.System_Int16 or
            SpecialType.System_UInt16 or
            SpecialType.System_Int32 or
            SpecialType.System_UInt32 or
            SpecialType.System_Int64 or
            SpecialType.System_UInt64 or
            SpecialType.System_Single or
            SpecialType.System_Double or
            SpecialType.System_IntPtr or
            SpecialType.System_UIntPtr or
            SpecialType.System_String;
    }

    private static bool HasRealNonSyntheticMatchingMember(
        INamedTypeSymbol targetType,
        ReflectionSignatureQuery query,
        List<ResolvedTypeEntry> entries,
        Compilation compilation,
        Lazy<CSharpCompilation> lazyPrivateProbe)
    {
        if (!query.IsConstructor && !query.IsProperty && string.IsNullOrEmpty(query.MemberName))
        {
            return false;
        }

        var cur = targetType.IsUnboundGenericType ? targetType.OriginalDefinition : targetType;
        var depth = 0;

        while (cur is not null && cur.TypeKind != TypeKind.Error && depth++ < MaxBaseWalkDepth)
        {
            if (TypeHasMatchingNonSyntheticMember(cur, query, entries, isCrossCompilation: false))
            {
                return true;
            }

            if (!SymbolEqualityComparer.Default.Equals(cur.OriginalDefinition.ContainingAssembly, compilation.Assembly))
            {
                var privateType = Il2CppSymbols.ResolveTypeWithPrivateMembers(compilation, lazyPrivateProbe.Value, cur);
                if (!SymbolEqualityComparer.Default.Equals(privateType, cur.OriginalDefinition) &&
                    TypeHasMatchingNonSyntheticMember(privateType, query, entries, isCrossCompilation: true))
                {
                    return true;
                }
            }

            if (query.IsDeclaredOnly || query.IsConstructor)
            {
                break;
            }

            cur = cur.BaseType;
        }

        return false;
    }

    private static ITypeSymbol[]? TryResolveMakeGenericTypeArguments(
        IInvocationOperation makeGenericInvocation,
        Compilation compilation)
    {
        if (makeGenericInvocation.Arguments.Length != 1)
        {
            return null;
        }

        var argValue = Il2CppFieldReflectionAnalyzer.UnwrapTrivialConversions(makeGenericInvocation.Arguments[0].Value);
        if (argValue is IArrayCreationOperation { Initializer: { } initializer })
        {
            var resolved = new ITypeSymbol[initializer.ElementValues.Length];
            for (var i = 0; i < initializer.ElementValues.Length; i++)
            {
                var entry = ResolveTypeArrayElement(initializer.ElementValues[i], makeGenericInvocation, compilation);
                if (entry.Type is null || entry.IsByRef)
                {
                    return null;
                }

                resolved[i] = entry.Type;
            }

            return resolved;
        }

        return null;
    }

    private static bool TypeHasMatchingNonSyntheticMember(
        INamedTypeSymbol type,
        ReflectionSignatureQuery query,
        List<ResolvedTypeEntry> entries,
        bool isCrossCompilation)
    {
        if (query.IsProperty)
        {
            foreach (var member in type.GetMembers())
            {
                if (member is not IPropertySymbol prop)
                {
                    continue;
                }

                if (!string.IsNullOrEmpty(query.MemberName) &&
                    !string.Equals(prop.Name, query.MemberName, StringComparison.Ordinal) &&
                    !string.Equals(prop.MetadataName, query.MemberName, StringComparison.Ordinal))
                {
                    continue;
                }

                if (!HasNegativeOverloadResolutionPriority(prop) &&
                    ParametersMatchEntries(prop.Parameters, entries, isCrossCompilation))
                {
                    return true;
                }
            }

            return false;
        }

        var members = query.IsConstructor
            ? type.InstanceConstructors.Cast<ISymbol>()
            : type.GetMembers(query.MemberName!);

        foreach (var member in members)
        {
            if (member is not IMethodSymbol method)
            {
                continue;
            }

            if (HasNegativeOverloadResolutionPriority(method))
            {
                continue;
            }

            if (ParametersMatchEntries(method.Parameters, entries, isCrossCompilation))
            {
                return true;
            }
        }

        return false;
    }

    private static bool ParametersMatchEntries(
        ImmutableArray<IParameterSymbol> parameters,
        List<ResolvedTypeEntry> entries,
        bool isCrossCompilation)
    {
        if (parameters.Length != entries.Count)
        {
            return false;
        }

        for (var i = 0; i < parameters.Length; i++)
        {
            var param = parameters[i];
            var entry = entries[i];
            if (entry.Type is null)
            {
                return false;
            }

            var paramIsByRef = param.RefKind is RefKind.Ref or RefKind.Out or RefKind.In or RefKind.RefReadOnlyParameter;
            if (paramIsByRef != entry.IsByRef)
            {
                return false;
            }

            var typesMatch = isCrossCompilation
                ? AreEquivalentTypesAcrossCompilations(param.Type, entry.Type, depth: 0)
                : SymbolEqualityComparer.Default.Equals(param.Type, entry.Type);
            if (!typesMatch)
            {
                return false;
            }
        }

        return true;
    }

    private static bool AreEquivalentTypesAcrossCompilations(ITypeSymbol first, ITypeSymbol second, int depth)
    {
        if (depth > MaxTypeWalkDepth)
        {
            return false;
        }

        if (SymbolEqualityComparer.Default.Equals(first, second))
        {
            return true;
        }

        if (first is IArrayTypeSymbol firstArr && second is IArrayTypeSymbol secondArr)
        {
            return firstArr.Rank == secondArr.Rank &&
                   AreEquivalentTypesAcrossCompilations(firstArr.ElementType, secondArr.ElementType, depth + 1);
        }

        if (first is IPointerTypeSymbol firstPtr && second is IPointerTypeSymbol secondPtr)
        {
            return AreEquivalentTypesAcrossCompilations(firstPtr.PointedAtType, secondPtr.PointedAtType, depth + 1);
        }

        if (first is ITypeParameterSymbol firstTp && second is ITypeParameterSymbol secondTp)
        {
            return firstTp.TypeParameterKind == secondTp.TypeParameterKind &&
                   firstTp.Ordinal == secondTp.Ordinal;
        }

        if (first is not INamedTypeSymbol firstNamed || second is not INamedTypeSymbol secondNamed)
        {
            return false;
        }

        if (firstNamed.SpecialType != SpecialType.None || secondNamed.SpecialType != SpecialType.None)
        {
            return firstNamed.SpecialType == secondNamed.SpecialType;
        }

        if (firstNamed.Arity != secondNamed.Arity ||
            !string.Equals(firstNamed.MetadataName, secondNamed.MetadataName, StringComparison.Ordinal))
        {
            return false;
        }

        if (firstNamed.ContainingType is not null || secondNamed.ContainingType is not null)
        {
            if (firstNamed.ContainingType is null || secondNamed.ContainingType is null ||
                !AreEquivalentTypesAcrossCompilations(firstNamed.ContainingType, secondNamed.ContainingType, depth + 1))
            {
                return false;
            }
        }
        else if (!string.Equals(
                     firstNamed.ContainingNamespace?.ToDisplayString() ?? string.Empty,
                     secondNamed.ContainingNamespace?.ToDisplayString() ?? string.Empty,
                     StringComparison.Ordinal))
        {
            return false;
        }

        var firstAsm = firstNamed.OriginalDefinition.ContainingAssembly?.Name;
        var secondAsm = secondNamed.OriginalDefinition.ContainingAssembly?.Name;
        if (!string.IsNullOrEmpty(firstAsm) &&
            !string.IsNullOrEmpty(secondAsm) &&
            !string.Equals(firstAsm, secondAsm, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (firstNamed.TypeArguments.Length != secondNamed.TypeArguments.Length)
        {
            return false;
        }

        for (var i = 0; i < firstNamed.TypeArguments.Length; i++)
        {
            if (!AreEquivalentTypesAcrossCompilations(firstNamed.TypeArguments[i], secondNamed.TypeArguments[i], depth + 1))
            {
                return false;
            }
        }

        return true;
    }

    private static bool HasNegativeOverloadResolutionPriority(ISymbol symbol)
    {
        foreach (var attr in symbol.GetAttributes())
        {
            if (Il2CppSymbols.IsExactType(attr.AttributeClass, "System.Runtime.CompilerServices", "OverloadResolutionPriorityAttribute") &&
                attr.ConstructorArguments.Length == 1 &&
                attr.ConstructorArguments[0].Value is int priority &&
                priority < 0)
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsSystemTypeArray(ITypeSymbol? type) =>
        type is IArrayTypeSymbol { Rank: 1 } arr &&
        Il2CppFieldReflectionAnalyzer.IsSystemType(arr.ElementType);
}
