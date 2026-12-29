using System.Collections.Concurrent;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Operations;

namespace SptIl2CppDoctor.Analyzers;

internal enum PatchMemberKind
{
    NormalMethod = 0,
    PropertyGetter = 1,
    PropertySetter = 2,
    Constructor = 3,
    StaticConstructor = 4,
    ByNativeName = 5,
}

internal readonly struct PatchParamSpec
{
    public PatchParamSpec(ITypeSymbol type, bool isByRef)
    {
        Type = type;
        IsByRef = isByRef;
    }

    public ITypeSymbol Type { get; }
    public bool IsByRef { get; }
}

internal sealed class PatchTargetQuery
{
    public PatchTargetQuery(
        INamedTypeSymbol targetType,
        PatchMemberKind kind,
        string memberName,
        ImmutableArray<PatchParamSpec> explicitParameterTypes = default,
        ImmutableArray<ITypeSymbol> genericMethodArguments = default,
        int? explicitGenericArity = null,
        int? constantBindingFlags = null,
        bool isDeclaredOnly = false,
        bool normalizedToDeclaredMember = false)
    {
        TargetType = targetType;
        Kind = kind;
        MemberName = memberName;
        ExplicitParameterTypes = explicitParameterTypes;
        GenericMethodArguments = genericMethodArguments;
        ExplicitGenericArity = explicitGenericArity;
        ConstantBindingFlags = constantBindingFlags;
        IsDeclaredOnly = isDeclaredOnly;
        NormalizedToDeclaredMember = normalizedToDeclaredMember;
    }

    public INamedTypeSymbol TargetType { get; }
    public PatchMemberKind Kind { get; }
    public string MemberName { get; }
    public ImmutableArray<PatchParamSpec> ExplicitParameterTypes { get; }
    public ImmutableArray<ITypeSymbol> GenericMethodArguments { get; }
    public int? ExplicitGenericArity { get; }
    public int? ConstantBindingFlags { get; }
    public bool IsDeclaredOnly { get; }
    public bool NormalizedToDeclaredMember { get; }

    public PatchTargetQuery WithGenericMethodArguments(ImmutableArray<ITypeSymbol> genericArguments)
    {
        return new PatchTargetQuery(
            TargetType,
            Kind,
            MemberName,
            ExplicitParameterTypes,
            genericArguments,
            genericArguments.Length,
            ConstantBindingFlags,
            IsDeclaredOnly,
            NormalizedToDeclaredMember);
    }

    public PatchTargetQuery WithNormalizedToDeclaredMember()
    {
        return new PatchTargetQuery(
            TargetType,
            Kind,
            MemberName,
            ExplicitParameterTypes,
            GenericMethodArguments,
            ExplicitGenericArity,
            ConstantBindingFlags,
            IsDeclaredOnly,
            normalizedToDeclaredMember: true);
    }
}

internal sealed class ResolvedPatchTarget
{
    public ResolvedPatchTarget(
        INamedTypeSymbol? targetType,
        IMethodSymbol? targetMethod,
        Location providerLocation,
        ImmutableArray<ITypeSymbol> unconstructedGenericMethodArgs = default,
        bool isFromPrivateProbe = false,
        INamedTypeSymbol? queriedType = null,
        bool normalizedToDeclaredMember = false,
        int? constantBindingFlags = null,
        bool isUnresolvedDynamic = false)
    {
        TargetType = targetType;
        TargetMethod = targetMethod;
        ProviderLocation = providerLocation;
        UnconstructedGenericMethodArgs = unconstructedGenericMethodArgs;
        IsFromPrivateProbe = isFromPrivateProbe;
        QueriedType = queriedType ?? targetType;
        NormalizedToDeclaredMember = normalizedToDeclaredMember;
        ConstantBindingFlags = constantBindingFlags;
        IsUnresolvedDynamic = isUnresolvedDynamic;
    }

    public INamedTypeSymbol? TargetType { get; }
    public IMethodSymbol? TargetMethod { get; }
    public Location ProviderLocation { get; }
    public ImmutableArray<ITypeSymbol> UnconstructedGenericMethodArgs { get; }
    public bool IsFromPrivateProbe { get; }
    public INamedTypeSymbol? QueriedType { get; }
    public bool NormalizedToDeclaredMember { get; }
    public int? ConstantBindingFlags { get; }
    public bool IsUnresolvedDynamic { get; }
}

internal static class PatchTargetResolver
{
    private const int MaxStatementsPerMethod = 32;
    private const int MaxHelperCallDepth = 2;
    private const int BindingFlagsDeclaredOnly = 2;
    private const int BindingFlagsInstance = 4;
    private const int BindingFlagsStatic = 8;
    internal const int BindingFlagsFlattenHierarchy = 64;

    private abstract class EvalVal { }
    private sealed class NullVal : EvalVal
    {
        public static readonly NullVal Instance = new();
    }

    private sealed class DynamicVal : EvalVal
    {
        public static readonly DynamicVal Instance = new();
    }

    private sealed class IntVal : EvalVal
    {
        public IntVal(int value) => Value = value;
        public int Value { get; }
    }

    private sealed class BoolVal : EvalVal
    {
        public BoolVal(bool value) => Value = value;
        public bool Value { get; }
    }

    private sealed class StringVal : EvalVal
    {
        public StringVal(string value) => Value = value;
        public string Value { get; }
    }

    private sealed class TypeVal : EvalVal
    {
        public TypeVal(ITypeSymbol type, bool isByRef = false)
        {
            Type = type;
            IsByRef = isByRef;
        }

        public ITypeSymbol Type { get; }
        public bool IsByRef { get; }
    }

    private sealed class TypeArrayVal : EvalVal
    {
        public TypeArrayVal(ImmutableArray<PatchParamSpec> elements) => Elements = elements;
        public ImmutableArray<PatchParamSpec> Elements { get; }
    }

    private sealed class PropertyVal : EvalVal
    {
        public PropertyVal(
            INamedTypeSymbol declaringType,
            string propertyName,
            bool isDeclaredOnly = false,
            int? constantBindingFlags = null)
        {
            DeclaringType = declaringType;
            PropertyName = propertyName;
            IsDeclaredOnly = isDeclaredOnly;
            ConstantBindingFlags = constantBindingFlags;
        }

        public INamedTypeSymbol DeclaringType { get; }
        public string PropertyName { get; }
        public bool IsDeclaredOnly { get; }
        public int? ConstantBindingFlags { get; }
    }

    private sealed class QueryVal : EvalVal
    {
        public QueryVal(PatchTargetQuery query) => Query = query;
        public PatchTargetQuery Query { get; }
    }

    private sealed class AttributeVal : EvalVal
    {
        public AttributeVal(AttributeData attribute) => Attribute = attribute;
        public AttributeData Attribute { get; }
    }

    private sealed class InterfaceMapVal : EvalVal
    {
        public InterfaceMapVal(INamedTypeSymbol implType, INamedTypeSymbol interfaceType)
        {
            ImplType = implType;
            InterfaceType = interfaceType;
        }

        public INamedTypeSymbol ImplType { get; }
        public INamedTypeSymbol InterfaceType { get; }
    }

    private sealed class InterfaceMapMethodsVal : EvalVal
    {
        public InterfaceMapMethodsVal(INamedTypeSymbol implType, INamedTypeSymbol interfaceType, bool isTargetMethods)
        {
            ImplType = implType;
            InterfaceType = interfaceType;
            IsTargetMethods = isTargetMethods;
        }

        public INamedTypeSymbol ImplType { get; }
        public INamedTypeSymbol InterfaceType { get; }
        public bool IsTargetMethods { get; }
    }

    private sealed class InterfaceMapIndexVal : EvalVal
    {
        public InterfaceMapIndexVal(INamedTypeSymbol implType, INamedTypeSymbol interfaceType, PatchTargetQuery interfaceMethodQuery)
        {
            ImplType = implType;
            InterfaceType = interfaceType;
            InterfaceMethodQuery = interfaceMethodQuery;
        }

        public INamedTypeSymbol ImplType { get; }
        public INamedTypeSymbol InterfaceType { get; }
        public PatchTargetQuery InterfaceMethodQuery { get; }
    }

    private sealed class ResolvedSymbolVal : EvalVal
    {
        public ResolvedSymbolVal(INamedTypeSymbol targetType, IMethodSymbol targetMethod, INamedTypeSymbol? queriedType = null, bool normalizedToDeclaredMember = true)
        {
            TargetType = targetType;
            TargetMethod = targetMethod;
            QueriedType = queriedType ?? targetType;
            NormalizedToDeclaredMember = normalizedToDeclaredMember;
        }

        public INamedTypeSymbol TargetType { get; }
        public IMethodSymbol TargetMethod { get; }
        public INamedTypeSymbol QueriedType { get; }
        public bool NormalizedToDeclaredMember { get; }
    }

    private sealed class ExternalTypeVal : EvalVal
    {
        public ExternalTypeVal(string fullName) => FullName = fullName;
        public string FullName { get; }
    }

    private sealed class ExternalMethodVal : EvalVal
    {
        public static readonly ExternalMethodVal Instance = new();
    }

    private sealed class MethodCollectionVal : EvalVal
    {
        public MethodCollectionVal(
            INamedTypeSymbol targetType,
            bool isDeclaredOnly,
            int? constantBindingFlags = null,
            LinqMethodPredicate? predicate = null)
        {
            TargetType = targetType;
            IsDeclaredOnly = isDeclaredOnly;
            ConstantBindingFlags = constantBindingFlags;
            Predicate = predicate;
        }

        public INamedTypeSymbol TargetType { get; }
        public bool IsDeclaredOnly { get; }
        public int? ConstantBindingFlags { get; }
        public LinqMethodPredicate? Predicate { get; }
    }

    private sealed class LinqMethodPredicate
    {
        public string? Name { get; set; }
        public int? ParamCount { get; set; }
        public bool? IsStatic { get; set; }
        public bool? IsGenericMethod { get; set; }
        public Dictionary<int, ITypeSymbol>? ParamTypesByIndex { get; set; }

        public LinqMethodPredicate Clone()
        {
            return new LinqMethodPredicate
            {
                Name = Name,
                ParamCount = ParamCount,
                IsStatic = IsStatic,
                IsGenericMethod = IsGenericMethod,
                ParamTypesByIndex = ParamTypesByIndex is not null
                    ? new Dictionary<int, ITypeSymbol>(ParamTypesByIndex)
                    : null,
            };
        }
    }

    private sealed class EvalContext
    {
        public EvalContext(
            Compilation compilation,
            ConcurrentDictionary<IMethodSymbol, ImmutableArray<IOperation>> sameClassMethods,
            ConcurrentDictionary<ISymbol, IOperation> sameClassInitializers,
            Dictionary<IParameterSymbol, EvalVal>? callArguments,
            int depth,
            INamedTypeSymbol? concretePatchType = null,
            IReadOnlyDictionary<ITypeParameterSymbol, ITypeSymbol>? typeArguments = null)
        {
            Compilation = compilation;
            SameClassMethods = sameClassMethods;
            SameClassInitializers = sameClassInitializers;
            CallArguments = callArguments;
            Depth = depth;
            ConcretePatchType = concretePatchType;
            TypeArguments = typeArguments;
        }

        public Compilation Compilation { get; }
        public ConcurrentDictionary<IMethodSymbol, ImmutableArray<IOperation>> SameClassMethods { get; }
        public ConcurrentDictionary<ISymbol, IOperation> SameClassInitializers { get; }
        public Dictionary<IParameterSymbol, EvalVal>? CallArguments { get; }
        public Dictionary<ILocalSymbol, EvalVal> Locals { get; } = new(SymbolEqualityComparer.Default);
        public EvalVal? ConditionalInstance { get; set; }
        public int Depth { get; }
        public INamedTypeSymbol? ConcretePatchType { get; }
        public IReadOnlyDictionary<ITypeParameterSymbol, ITypeSymbol>? TypeArguments { get; }
    }

    public static ResolvedPatchTarget ResolveFromMethodBody(
        Compilation compilation,
        Lazy<CSharpCompilation> lazyPrivateProbe,
        IMethodSymbol providerMethod,
        ImmutableArray<IOperation> operationBlocks,
        ConcurrentDictionary<IMethodSymbol, ImmutableArray<IOperation>> sameClassMethods,
        ConcurrentDictionary<ISymbol, IOperation> sameClassInitializers,
        INamedTypeSymbol? concretePatchType = null,
        Location? overrideProviderLocation = null)
    {
        var location = overrideProviderLocation ?? Il2CppSymbols.GetPrimaryLocation(providerMethod);
        var eval = EvaluateMethodBlocks(
            compilation,
            operationBlocks,
            sameClassMethods,
            sameClassInitializers,
            callArguments: null,
            depth: 0,
            concretePatchType: concretePatchType ?? providerMethod.ContainingType);

        if (eval is ResolvedSymbolVal rsv)
        {
            return new ResolvedPatchTarget(
                rsv.TargetType,
                rsv.TargetMethod,
                location,
                queriedType: rsv.QueriedType,
                normalizedToDeclaredMember: rsv.NormalizedToDeclaredMember);
        }

        if (eval is ExternalMethodVal)
        {
            return new ResolvedPatchTarget(
                targetType: null,
                targetMethod: null,
                location,
                isUnresolvedDynamic: false);
        }

        PatchTargetQuery? query = eval switch
        {
            QueryVal qv => qv.Query,
            PropertyVal pv => new PatchTargetQuery(pv.DeclaringType, PatchMemberKind.PropertyGetter, pv.PropertyName),
            _ => null,
        };

        if (query is null)
        {
            return new ResolvedPatchTarget(
                targetType: null,
                targetMethod: null,
                location,
                isUnresolvedDynamic: !operationBlocks.IsDefaultOrEmpty);
        }

        var resolution = ResolveQueryToMethodSymbol(compilation, lazyPrivateProbe, query);
        var effectiveType = resolution.EffectiveContainingType ?? query.TargetType;
        return new ResolvedPatchTarget(
            effectiveType,
            resolution.Method,
            location,
            resolution.UnconstructedGenericMethodArgs,
            resolution.IsFromPrivateProbe,
            queriedType: query.TargetType,
            normalizedToDeclaredMember: query.NormalizedToDeclaredMember,
            constantBindingFlags: query.ConstantBindingFlags);
    }

    public static ResolvedPatchTarget ResolveExpressionInEnclosingBlock(
        Compilation compilation,
        Lazy<CSharpCompilation> lazyPrivateProbe,
        IOperation expression,
        Location providerLocation,
        INamedTypeSymbol? enclosingType = null)
    {
        var ctx = CreateEnclosingBlockEvalContext(compilation, expression, enclosingType);
        var eval = EvaluateExpression(expression, ctx);

        if (eval is ResolvedSymbolVal rsv)
        {
            return new ResolvedPatchTarget(
                rsv.TargetType,
                rsv.TargetMethod,
                providerLocation,
                queriedType: rsv.QueriedType,
                normalizedToDeclaredMember: rsv.NormalizedToDeclaredMember);
        }

        if (eval is ExternalMethodVal)
        {
            return new ResolvedPatchTarget(
                targetType: null,
                targetMethod: null,
                providerLocation,
                isUnresolvedDynamic: false);
        }

        PatchTargetQuery? query = eval switch
        {
            QueryVal qv => qv.Query,
            PropertyVal pv => new PatchTargetQuery(pv.DeclaringType, PatchMemberKind.PropertyGetter, pv.PropertyName),
            _ => null,
        };

        if (query is null)
        {
            return new ResolvedPatchTarget(
                targetType: null,
                targetMethod: null,
                providerLocation,
                isUnresolvedDynamic: true);
        }

        var resolution = ResolveQueryToMethodSymbol(compilation, lazyPrivateProbe, query);
        var effectiveType = resolution.EffectiveContainingType ?? query.TargetType;
        return new ResolvedPatchTarget(
            effectiveType,
            resolution.Method,
            providerLocation,
            resolution.UnconstructedGenericMethodArgs,
            resolution.IsFromPrivateProbe,
            queriedType: query.TargetType,
            normalizedToDeclaredMember: query.NormalizedToDeclaredMember,
            constantBindingFlags: query.ConstantBindingFlags);
    }

    public static IMethodSymbol? TryResolveHarmonyMethodArgument(
        Compilation compilation,
        Lazy<CSharpCompilation> lazyPrivateProbe,
        IOperation harmonyMethodArg,
        INamedTypeSymbol? enclosingType = null)
    {
        var ctx = CreateEnclosingBlockEvalContext(compilation, harmonyMethodArg, enclosingType);
        var op = UnwrapTrivialConversions(harmonyMethodArg);

        if (op is ILocalReferenceOperation localRef &&
            TryFindSingleLocalInitOperation(harmonyMethodArg, localRef.Local, out var localInit))
        {
            op = UnwrapTrivialConversions(localInit);
        }

        if (op is IObjectCreationOperation objCreation &&
            Il2CppSymbols.IsExactType(objCreation.Type, "HarmonyLib", "HarmonyMethod"))
        {
            var ordered = OrderArgumentsByParameterOrdinal(objCreation.Arguments);
            var ctorParams = objCreation.Constructor?.Parameters ?? ImmutableArray<IParameterSymbol>.Empty;
            var isTypeAndNameCtor =
                ctorParams.Length >= 2 &&
                Il2CppSymbols.IsExactType(ctorParams[0].Type, "System", "Type") &&
                ctorParams[1].Type.SpecialType == SpecialType.System_String;

            if (isTypeAndNameCtor && ordered.Length >= 2 && ordered[0] is not null && ordered[1] is not null)
            {
                if (EvaluateExpression(ordered[0]!, ctx) is TypeVal { IsByRef: false, Type: INamedTypeSymbol handlerType } &&
                    EvaluateExpression(ordered[1]!, ctx) is StringVal handlerName)
                {
                    var q = new PatchTargetQuery(handlerType, PatchMemberKind.NormalMethod, handlerName.Value);
                    return ResolveQueryToMethodSymbol(compilation, lazyPrivateProbe, q).Method;
                }

                return null;
            }

            // Real HarmonyX 2.16.1 declares 5-parameter HarmonyMethod(MethodInfo/Delegate, int priority = -1, ...)
            // constructors with optional trailing parameters, so accept ordered.Length >= 1 when param 0 is MethodInfo/Delegate.
            if (ordered.Length >= 1 && ordered[0] is not null)
            {
                var arg0 = UnwrapTrivialConversions(ordered[0]!);
                if (arg0 is IDelegateCreationOperation { Target: IMethodReferenceOperation delMethodRef })
                {
                    return delMethodRef.Method;
                }

                if (arg0 is IMethodReferenceOperation methodRef)
                {
                    return methodRef.Method;
                }

                return ResolveMethodFromEvalVal(compilation, lazyPrivateProbe, EvaluateExpression(arg0, ctx));
            }
        }

        return null;
    }

    private static IMethodSymbol? ResolveMethodFromEvalVal(
        Compilation compilation,
        Lazy<CSharpCompilation> lazyPrivateProbe,
        EvalVal val)
    {
        if (val is ResolvedSymbolVal rsv)
        {
            return rsv.TargetMethod;
        }

        if (val is QueryVal qv)
        {
            return ResolveQueryToMethodSymbol(compilation, lazyPrivateProbe, qv.Query).Method;
        }

        return null;
    }

    private static EvalContext CreateEnclosingBlockEvalContext(
        Compilation compilation,
        IOperation operation,
        INamedTypeSymbol? enclosingType)
    {
        var emptyMethods = new ConcurrentDictionary<IMethodSymbol, ImmutableArray<IOperation>>(SymbolEqualityComparer.Default);
        var emptyInits = new ConcurrentDictionary<ISymbol, IOperation>(SymbolEqualityComparer.Default);
        var ctx = new EvalContext(compilation, emptyMethods, emptyInits, callArguments: null, depth: 0, concretePatchType: enclosingType);

        IOperation root = operation;
        while (root.Parent is not null)
        {
            root = root.Parent;
        }

        var targetStart = operation.Syntax.SpanStart;
        var budget = MaxStatementsPerMethod * 2;
        SeedLocalsBeforePosition(root, targetStart, ctx, ref budget);
        return ctx;
    }

    private static void SeedLocalsBeforePosition(
        IOperation node,
        int targetStart,
        EvalContext ctx,
        ref int budget)
    {
        if (budget <= 0)
        {
            return;
        }

        foreach (var child in node.ChildOperations)
        {
            if (budget <= 0)
            {
                return;
            }

            if (child.Syntax.SpanStart >= targetStart)
            {
                continue;
            }

            if (child is IVariableDeclaratorOperation declarator &&
                declarator.Initializer is not null)
            {
                budget--;
                ctx.Locals[declarator.Symbol] = EvaluateExpression(declarator.Initializer.Value, ctx);
                continue;
            }

            if (child is ISimpleAssignmentOperation { Target: ILocalReferenceOperation localTarget } assign)
            {
                budget--;
                ctx.Locals[localTarget.Local] = EvaluateExpression(assign.Value, ctx);
                continue;
            }

            if (child is IConditionalOperation condOp)
            {
                if (condOp.Syntax.Span.Contains(targetStart))
                {
                    if (condOp.WhenTrue is not null && condOp.WhenTrue.Syntax.Span.Contains(targetStart))
                    {
                        SeedLocalsBeforePosition(condOp.WhenTrue, targetStart, ctx, ref budget);
                    }
                    else if (condOp.WhenFalse is not null && condOp.WhenFalse.Syntax.Span.Contains(targetStart))
                    {
                        SeedLocalsBeforePosition(condOp.WhenFalse, targetStart, ctx, ref budget);
                    }
                }
                else
                {
                    // Completed sibling branch before targetStart: invalidate any local it may have reassigned.
                    InvalidateBranchAssignedLocals(condOp, targetStart, ctx, ref budget);
                }

                continue;
            }

            if (child is ITryOperation or ICatchClauseOperation or IUsingOperation or IUsingDeclarationOperation or ILoopOperation)
            {
                if (child.Syntax.Span.Contains(targetStart))
                {
                    SeedLocalsBeforePosition(child, targetStart, ctx, ref budget);
                }
                else
                {
                    InvalidateBranchAssignedLocals(child, targetStart, ctx, ref budget);
                }

                continue;
            }

            if (child is IBlockOperation or IVariableDeclarationGroupOperation or IVariableDeclarationOperation or IExpressionStatementOperation)
            {
                SeedLocalsBeforePosition(child, targetStart, ctx, ref budget);
            }
        }
    }

    private static void InvalidateBranchAssignedLocals(
        IOperation container,
        int targetStart,
        EvalContext ctx,
        ref int budget)
    {
        foreach (var op in container.Descendants())
        {
            if (budget <= 0 || op.Syntax.SpanStart >= targetStart)
            {
                continue;
            }

            if (op is ISimpleAssignmentOperation { Target: ILocalReferenceOperation localTarget })
            {
                budget--;
                ctx.Locals[localTarget.Local] = DynamicVal.Instance;
            }
        }
    }

    private static bool TryFindSingleLocalInitOperation(
        IOperation anchor,
        ILocalSymbol local,
        out IOperation initOp)
    {
        initOp = null!;
        IOperation root = anchor;
        while (root.Parent is not null)
        {
            root = root.Parent;
        }

        IOperation? found = null;
        var writes = 0;
        foreach (var op in root.Descendants())
        {
            if (op is IVariableDeclaratorOperation decl &&
                SymbolEqualityComparer.Default.Equals(decl.Symbol, local) &&
                decl.Initializer is not null)
            {
                writes++;
                found = decl.Initializer.Value;
            }
            else if (op is ISimpleAssignmentOperation { Target: ILocalReferenceOperation lr } assign &&
                     SymbolEqualityComparer.Default.Equals(lr.Local, local))
            {
                writes++;
                found = assign.Value;
            }
        }

        if (writes == 1 && found is not null)
        {
            initOp = found;
            return true;
        }

        return false;
    }

    private static IOperation?[] OrderArgumentsByParameterOrdinal(ImmutableArray<IArgumentOperation> arguments)
    {
        if (arguments.IsDefaultOrEmpty)
        {
            return Array.Empty<IOperation?>();
        }

        var maxOrdinal = -1;
        foreach (var arg in arguments)
        {
            if (arg.Parameter is { Ordinal: var ord } && ord > maxOrdinal)
            {
                maxOrdinal = ord;
            }
        }

        if (maxOrdinal < 0)
        {
            return Array.Empty<IOperation?>();
        }

        var ordered = new IOperation?[maxOrdinal + 1];
        foreach (var arg in arguments)
        {
            if (arg.Parameter is { Ordinal: var ord } && ord >= 0 && ord < ordered.Length)
            {
                ordered[ord] = arg.Value;
            }
        }

        return ordered;
    }

    public static ResolvedPatchTarget ResolveFromHarmonyAttributes(
        Compilation compilation,
        Lazy<CSharpCompilation> lazyPrivateProbe,
        IReadOnlyList<AttributeData> harmonyPatchAttributes,
        bool isMethodLevel,
        Location fallbackLocation,
        CancellationToken cancellationToken)
    {
        INamedTypeSymbol? declaringType = null;
        string? memberName = null;
        int? methodType = null;
        ImmutableArray<ITypeSymbol> rawParamTypes = default;
        ImmutableArray<int> rawArgVariations = default;
        Location? firstAttrLocation = null;

        foreach (var attr in harmonyPatchAttributes)
        {
            if (firstAttrLocation is null && attr.ApplicationSyntaxReference is not null)
            {
                firstAttrLocation = attr.ApplicationSyntaxReference.GetSyntax(cancellationToken).GetLocation();
            }

            if (!TryExtractPartialHarmonyAttribute(
                    compilation,
                    attr,
                    isMethodLevel,
                    out var pType,
                    out var pName,
                    out var pMethodType,
                    out var pParamTypes,
                    out var pVariations))
            {
                return new ResolvedPatchTarget(declaringType, targetMethod: null, firstAttrLocation ?? fallbackLocation);
            }

            declaringType ??= pType;
            memberName ??= pName;
            methodType ??= pMethodType;
            if (rawParamTypes.IsDefault && !pParamTypes.IsDefault)
            {
                rawParamTypes = pParamTypes;
            }

            if (rawArgVariations.IsDefault && !pVariations.IsDefault)
            {
                rawArgVariations = pVariations;
            }
        }

        var location = firstAttrLocation ?? fallbackLocation;
        if (declaringType is null)
        {
            return new ResolvedPatchTarget(targetType: null, targetMethod: null, location);
        }

        // MethodType.Enumerator (5) and MethodType.Async (6) target synthesized state-machine MoveNext() methods
        if (methodType is 5 or 6)
        {
            return new ResolvedPatchTarget(declaringType, targetMethod: null, location);
        }

        var kind = methodType switch
        {
            1 => PatchMemberKind.PropertyGetter,
            2 => PatchMemberKind.PropertySetter,
            3 => PatchMemberKind.Constructor,
            4 => PatchMemberKind.StaticConstructor,
            _ => PatchMemberKind.NormalMethod,
        };

        string? effectiveName = kind switch
        {
            PatchMemberKind.Constructor => ".ctor",
            PatchMemberKind.StaticConstructor => ".cctor",
            _ => memberName,
        };

        if (string.IsNullOrEmpty(effectiveName))
        {
            return new ResolvedPatchTarget(declaringType, targetMethod: null, location);
        }

        ImmutableArray<PatchParamSpec> paramSpecs = default;
        if (!rawParamTypes.IsDefault)
        {
            if (!rawArgVariations.IsDefault && rawArgVariations.Length != rawParamTypes.Length)
            {
                return new ResolvedPatchTarget(declaringType, targetMethod: null, location);
            }

            var builder = ImmutableArray.CreateBuilder<PatchParamSpec>(rawParamTypes.Length);
            for (var i = 0; i < rawParamTypes.Length; i++)
            {
                var paramType = rawParamTypes[i];
                var isByRef = false;
                if (!rawArgVariations.IsDefault)
                {
                    var variation = rawArgVariations[i];
                    if (variation is 1 or 2)
                    {
                        isByRef = true;
                    }
                    else if (variation == 3)
                    {
                        paramType = compilation.CreatePointerTypeSymbol(paramType);
                    }
                }

                builder.Add(new PatchParamSpec(paramType, isByRef));
            }

            paramSpecs = builder.MoveToImmutable();
        }

        else if (kind == PatchMemberKind.Constructor)
        {
            // [HarmonyPatch(typeof(T), MethodType.Constructor)] without argumentTypes targets parameterless .ctor() only.
            paramSpecs = ImmutableArray<PatchParamSpec>.Empty;
        }

        var query = new PatchTargetQuery(declaringType, kind, effectiveName!, paramSpecs);
        var resolution = ResolveQueryToMethodSymbol(compilation, lazyPrivateProbe, query);
        var effectiveTargetType = resolution.EffectiveContainingType ?? declaringType;
        return new ResolvedPatchTarget(
            effectiveTargetType,
            resolution.Method,
            location,
            resolution.UnconstructedGenericMethodArgs,
            resolution.IsFromPrivateProbe,
            queriedType: declaringType,
            normalizedToDeclaredMember: false,
            constantBindingFlags: null);
    }

    private static bool TryExtractPartialHarmonyAttribute(
        Compilation compilation,
        AttributeData attr,
        bool isMethodLevel,
        out INamedTypeSymbol? declaringType,
        out string? memberName,
        out int? methodType,
        out ImmutableArray<ITypeSymbol> paramTypes,
        out ImmutableArray<int> argVariations)
    {
        declaringType = null;
        memberName = null;
        methodType = null;
        paramTypes = default;
        argVariations = default;

        var ctor = attr.AttributeConstructor;
        if (ctor is null)
        {
            return false;
        }

        var args = attr.ConstructorArguments;
        var stringArgs = new List<string>(2);

        for (var i = 0; i < args.Length && i < ctor.Parameters.Length; i++)
        {
            var arg = args[i];
            var paramType = ctor.Parameters[i].Type;

            if (Il2CppSymbols.IsExactType(paramType, "System", "Type"))
            {
                if (arg.IsNull)
                {
                    continue;
                }

                if (arg.Value is not INamedTypeSymbol named || named.TypeKind == TypeKind.Error)
                {
                    return false;
                }

                declaringType ??= named;
            }
            else if (paramType.SpecialType == SpecialType.System_String)
            {
                if (arg.Value is string s && !string.IsNullOrWhiteSpace(s))
                {
                    stringArgs.Add(s);
                }
            }
            else if (Il2CppSymbols.IsExactType(paramType, "HarmonyLib", "MethodType") ||
                     paramType.SpecialType == SpecialType.System_Int32)
            {
                if (arg.Value is int mt)
                {
                    methodType = mt;
                }
            }
            else if (paramType is IArrayTypeSymbol { ElementType: var elemType })
            {
                if (Il2CppSymbols.IsExactType(elemType, "System", "Type"))
                {
                    if (arg.IsNull)
                    {
                        continue;
                    }

                    var list = ImmutableArray.CreateBuilder<ITypeSymbol>(arg.Values.Length);
                    foreach (var elem in arg.Values)
                    {
                        if (elem.Value is not ITypeSymbol ts || ts.TypeKind == TypeKind.Error)
                        {
                            return false;
                        }

                        list.Add(ts);
                    }

                    paramTypes = list.MoveToImmutable();
                }
                else if (Il2CppSymbols.IsExactType(elemType, "HarmonyLib", "ArgumentType"))
                {
                    if (arg.IsNull)
                    {
                        continue;
                    }

                    var variations = ImmutableArray.CreateBuilder<int>(arg.Values.Length);
                    foreach (var elem in arg.Values)
                    {
                        if (elem.Value is not int v)
                        {
                            return false;
                        }

                        variations.Add(v);
                    }

                    argVariations = variations.MoveToImmutable();
                }
            }
        }

        if (declaringType is null && stringArgs.Count >= 2)
        {
            declaringType = ResolveTypeByMetadataString(compilation, stringArgs[0]) as INamedTypeSymbol;
            if (declaringType is null)
            {
                return false;
            }

            memberName = stringArgs[1];
        }
        else if (stringArgs.Count >= 1)
        {
            if (!isMethodLevel &&
                declaringType is null &&
                ctor.Parameters.Length == 1 &&
                stringArgs[0].IndexOf('.') >= 0 &&
                ResolveTypeByMetadataString(compilation, stringArgs[0]) is INamedTypeSymbol parsedDecl)
            {
                declaringType = parsedDecl;
            }
            else
            {
                memberName = stringArgs[0];
            }
        }

        return true;
    }

    private static EvalVal EvaluateMethodBlocks(
        Compilation compilation,
        ImmutableArray<IOperation> operationBlocks,
        ConcurrentDictionary<IMethodSymbol, ImmutableArray<IOperation>> sameClassMethods,
        ConcurrentDictionary<ISymbol, IOperation> sameClassInitializers,
        Dictionary<IParameterSymbol, EvalVal>? callArguments,
        int depth,
        INamedTypeSymbol? concretePatchType = null,
        IReadOnlyDictionary<ITypeParameterSymbol, ITypeSymbol>? typeArguments = null)
    {
        if (operationBlocks.IsDefaultOrEmpty || depth > MaxHelperCallDepth)
        {
            return DynamicVal.Instance;
        }

        IBlockOperation? bodyBlock = null;
        foreach (var block in operationBlocks)
        {
            if (block is IBlockOperation b)
            {
                bodyBlock = b;
                break;
            }
        }

        var ctx = new EvalContext(compilation, sameClassMethods, sameClassInitializers, callArguments, depth, concretePatchType, typeArguments);
        if (bodyBlock is null)
        {
            return operationBlocks.Length == 1
                ? EvaluateExpression(operationBlocks[0], ctx)
                : DynamicVal.Instance;
        }

        var stepBudget = MaxStatementsPerMethod;
        if (!TryEvaluateLinearBlock(bodyBlock, ctx, ref stepBudget, out var returnedVal) || returnedVal is null)
        {
            return DynamicVal.Instance;
        }

        return returnedVal;
    }

    private static bool TryEvaluateLinearBlock(
        IBlockOperation block,
        EvalContext ctx,
        ref int stepBudget,
        out EvalVal? singleReturnVal)
    {
        singleReturnVal = null;
        foreach (var stmt in block.Operations)
        {
            if (stepBudget-- <= 0)
            {
                return false;
            }

            switch (stmt)
            {
                case IBlockOperation nestedBlock:
                    if (!TryEvaluateLinearBlock(nestedBlock, ctx, ref stepBudget, out var nestedReturn))
                    {
                        return false;
                    }

                    if (nestedReturn is not null && nestedReturn is not NullVal)
                    {
                        if (singleReturnVal is not null)
                        {
                            return false;
                        }

                        singleReturnVal = nestedReturn;
                    }
                    break;

                case IVariableDeclarationGroupOperation varGroup:
                    foreach (var decl in varGroup.Declarations)
                    {
                        foreach (var declarator in decl.Declarators)
                        {
                            var initOp = declarator.Initializer?.Value ?? decl.Initializer?.Value;
                            ctx.Locals[declarator.Symbol] = initOp is not null
                                ? EvaluateExpression(initOp, ctx)
                                : NullVal.Instance;
                        }
                    }
                    break;

                case IExpressionStatementOperation exprStmt:
                    if (exprStmt.Operation is ISimpleAssignmentOperation { Target: ILocalReferenceOperation localTarget } assign)
                    {
                        ctx.Locals[localTarget.Local] = EvaluateExpression(assign.Value, ctx);
                    }
                    break;

                case IReturnOperation retOp:
                    if (retOp.ReturnedValue is null)
                    {
                        continue;
                    }

                    var val = EvaluateExpression(retOp.ReturnedValue, ctx);
                    if (val is DynamicVal)
                    {
                        return false;
                    }

                    if (val is not NullVal)
                    {
                        if (singleReturnVal is not null)
                        {
                            return false;
                        }

                        singleReturnVal = val;
                    }
                    break;

                case IConditionalOperation condOp:
                    if (!TryEvaluateNullGuardCondition(condOp.Condition, ctx, out var conditionHolds))
                    {
                        return false;
                    }

                    if (!conditionHolds)
                    {
                        if (condOp.WhenFalse is null && IsUnconditionalThrowOperation(condOp.WhenTrue))
                        {
                            break;
                        }

                        if (condOp.WhenFalse is not null &&
                            TryEvaluateConditionalBranch(condOp.WhenFalse, ctx, ref stepBudget, ref singleReturnVal, out var falseReturned))
                        {
                            if (falseReturned)
                            {
                                return true;
                            }
                            break;
                        }

                        return false;
                    }
                    else
                    {
                        if (IsUnconditionalThrowOperation(condOp.WhenTrue))
                        {
                            return false;
                        }

                        if (TryEvaluateConditionalBranch(condOp.WhenTrue, ctx, ref stepBudget, ref singleReturnVal, out var trueReturned))
                        {
                            if (trueReturned)
                            {
                                return true;
                            }
                            break;
                        }

                        return false;
                    }

                default:
                    // Branches, loops, switches, or exception handlers make target selection runtime-dependent
                    return false;
            }
        }

        return true;
    }

    private static bool TryEvaluateConditionalBranch(
        IOperation branch,
        EvalContext ctx,
        ref int stepBudget,
        ref EvalVal? singleReturnVal,
        out bool returnedImmediately)
    {
        returnedImmediately = false;
        switch (branch)
        {
            case IBlockOperation branchBlock:
                if (!TryEvaluateLinearBlock(branchBlock, ctx, ref stepBudget, out var blockRet))
                {
                    return false;
                }

                if (blockRet is not null && blockRet is not NullVal)
                {
                    if (singleReturnVal is not null)
                    {
                        return false;
                    }

                    singleReturnVal = blockRet;
                    returnedImmediately = true;
                }
                return true;

            case IReturnOperation retOp when retOp.ReturnedValue is not null:
                var retVal = EvaluateExpression(retOp.ReturnedValue, ctx);
                if (retVal is DynamicVal)
                {
                    return false;
                }

                if (retVal is not NullVal)
                {
                    if (singleReturnVal is not null)
                    {
                        return false;
                    }

                    singleReturnVal = retVal;
                    returnedImmediately = true;
                }
                return true;

            default:
                return false;
        }
    }

    private static bool IsUnconditionalThrowOperation(IOperation op)
    {
        switch (op)
        {
            case IThrowOperation:
                return true;

            case IExpressionStatementOperation { Operation: IThrowOperation }:
                return true;

            case IBlockOperation block:
                for (var i = block.Operations.Length - 1; i >= 0; i--)
                {
                    var stmt = block.Operations[i];
                    if (stmt is IThrowOperation or IExpressionStatementOperation { Operation: IThrowOperation })
                    {
                        return true;
                    }
                }
                return false;

            default:
                return false;
        }
    }

    private static bool TryEvaluateNullGuardCondition(IOperation condition, EvalContext ctx, out bool conditionHolds)
    {
        conditionHolds = false;
        var op = UnwrapTrivialConversions(condition);

        if (op is IUnaryOperation { OperatorKind: UnaryOperatorKind.Not } notOp)
        {
            if (TryEvaluateNullGuardCondition(notOp.Operand, ctx, out var inner))
            {
                conditionHolds = !inner;
                return true;
            }

            return false;
        }

        if (op is IBinaryOperation { OperatorKind: BinaryOperatorKind.Equals or BinaryOperatorKind.NotEquals } binOp)
        {
            var leftIsNullLit = IsNullLiteralOperation(binOp.LeftOperand);
            var rightIsNullLit = IsNullLiteralOperation(binOp.RightOperand);
            if (leftIsNullLit == rightIsNullLit)
            {
                return false;
            }

            var valueOp = leftIsNullLit ? binOp.RightOperand : binOp.LeftOperand;
            var evaluated = EvaluateExpression(valueOp, ctx);
            if (evaluated is DynamicVal)
            {
                return false;
            }

            var isNull = evaluated is NullVal;
            conditionHolds = binOp.OperatorKind == BinaryOperatorKind.Equals ? isNull : !isNull;
            return true;
        }

        if (op is IIsPatternOperation isPattern)
        {
            var evaluated = EvaluateExpression(isPattern.Value, ctx);
            if (evaluated is DynamicVal)
            {
                return false;
            }

            var isNull = evaluated is NullVal;
            if (isPattern.Pattern is IConstantPatternOperation constPat && IsNullLiteralOperation(constPat.Value))
            {
                conditionHolds = isNull;
                return true;
            }

            if (isPattern.Pattern is INegatedPatternOperation { Pattern: IConstantPatternOperation negConst } &&
                IsNullLiteralOperation(negConst.Value))
            {
                conditionHolds = !isNull;
                return true;
            }

            return false;
        }

        if (op is IInvocationOperation inv &&
            string.Equals(inv.TargetMethod.Name, "ReferenceEquals", StringComparison.Ordinal) &&
            inv.TargetMethod.ContainingType?.SpecialType == SpecialType.System_Object &&
            inv.Arguments.Length == 2)
        {
            var leftIsNullLit = IsNullLiteralOperation(inv.Arguments[0].Value);
            var rightIsNullLit = IsNullLiteralOperation(inv.Arguments[1].Value);
            if (leftIsNullLit == rightIsNullLit)
            {
                return false;
            }

            var valueOp = leftIsNullLit ? inv.Arguments[1].Value : inv.Arguments[0].Value;
            var evaluated = EvaluateExpression(valueOp, ctx);
            if (evaluated is DynamicVal)
            {
                return false;
            }

            conditionHolds = evaluated is NullVal;
            return true;
        }

        return false;
    }

    private static bool IsNullLiteralOperation(IOperation operation)
    {
        var current = UnwrapTrivialConversions(operation);
        return current is IDefaultValueOperation ||
               current.ConstantValue is { HasValue: true, Value: null };
    }

    private static EvalVal EvaluateExpression(IOperation operation, EvalContext ctx)
    {
        var op = UnwrapTrivialConversions(operation);

        if (op.ConstantValue.HasValue)
        {
            var c = op.ConstantValue.Value;
            if (c is null)
            {
                return NullVal.Instance;
            }

            if (c is string s)
            {
                return new StringVal(s);
            }

            if (c is int i)
            {
                return new IntVal(i);
            }

            if (c is bool b)
            {
                return new BoolVal(b);
            }
        }

        switch (op)
        {
            case IDefaultValueOperation:
                return NullVal.Instance;

            case ITypeOfOperation typeOfOp:
            {
                var resolved = SubstituteTypeParameters(typeOfOp.TypeOperand, ctx);
                if (resolved.TypeKind == TypeKind.Error || ContainsUnboundTypeParameter(resolved))
                {
                    return DynamicVal.Instance;
                }

                return new TypeVal(resolved);
            }

            case ILocalReferenceOperation localRef:
                return ctx.Locals.TryGetValue(localRef.Local, out var locVal)
                    ? locVal
                    : DynamicVal.Instance;

            case IParameterReferenceOperation paramRef:
                return ctx.CallArguments is not null && ctx.CallArguments.TryGetValue(paramRef.Parameter, out var argVal)
                    ? argVal
                    : DynamicVal.Instance;

            case IConditionalAccessOperation condAccess:
            {
                var baseVal = EvaluateExpression(condAccess.Operation, ctx);
                if (baseVal is DynamicVal or NullVal)
                {
                    return DynamicVal.Instance;
                }

                var previous = ctx.ConditionalInstance;
                ctx.ConditionalInstance = baseVal;
                try
                {
                    return EvaluateExpression(condAccess.WhenNotNull, ctx);
                }
                finally
                {
                    ctx.ConditionalInstance = previous;
                }
            }

            case IConditionalAccessInstanceOperation:
                return ctx.ConditionalInstance ?? DynamicVal.Instance;

            case ICoalesceOperation coalesce:
            {
                var left = EvaluateExpression(coalesce.Value, ctx);
                return left is NullVal ? EvaluateExpression(coalesce.WhenNull, ctx) : left;
            }

            case IFieldReferenceOperation fieldRef:
                return EvaluateFieldReference(fieldRef, ctx);

            case IPropertyReferenceOperation propRef:
                return EvaluatePropertyReference(propRef, ctx);

            case IArrayCreationOperation arrayCreation:
                return EvaluateArrayCreation(arrayCreation, ctx);

            case ICollectionExpressionOperation collectionExpr:
                return EvaluateCollectionExpression(collectionExpr, ctx);

            case IArrayElementReferenceOperation arrayElemRef:
                return EvaluateArrayElementReference(arrayElemRef, ctx);

            case IInvocationOperation invocation:
                return EvaluateInvocation(invocation, ctx);

            default:
                return DynamicVal.Instance;
        }
    }

    private static IOperation UnwrapTrivialConversions(IOperation op)
    {
        var current = op;
        while (true)
        {
            if (current is IParenthesizedOperation paren)
            {
                current = paren.Operand;
                continue;
            }

            if (current is IConversionOperation conv && !conv.Conversion.IsUserDefined)
            {
                current = conv.Operand;
                continue;
            }

            return current;
        }
    }

    private static EvalVal EvaluateFieldReference(IFieldReferenceOperation fieldRef, EvalContext ctx)
    {
        var field = fieldRef.Field;
        if (string.Equals(field.Name, "EmptyTypes", StringComparison.Ordinal) &&
            Il2CppSymbols.IsExactType(field.ContainingType, "System", "Type"))
        {
            return new TypeArrayVal(ImmutableArray<PatchParamSpec>.Empty);
        }

        if (fieldRef.Instance is not null &&
            Il2CppSymbols.IsExactType(field.ContainingType, "System.Reflection", "InterfaceMapping") &&
            EvaluateExpression(fieldRef.Instance, ctx) is InterfaceMapVal mapVal)
        {
            if (string.Equals(field.Name, "InterfaceMethods", StringComparison.Ordinal))
            {
                return new InterfaceMapMethodsVal(mapVal.ImplType, mapVal.InterfaceType, isTargetMethods: false);
            }

            if (string.Equals(field.Name, "TargetMethods", StringComparison.Ordinal))
            {
                return new InterfaceMapMethodsVal(mapVal.ImplType, mapVal.InterfaceType, isTargetMethods: true);
            }
        }

        if (field.IsStatic &&
            field.IsReadOnly &&
            !field.IsImplicitlyDeclared &&
            ctx.Depth < MaxHelperCallDepth &&
            ctx.SameClassInitializers.TryGetValue(field.OriginalDefinition, out var initValueOp))
        {
            var nestedCtx = new EvalContext(
                ctx.Compilation,
                ctx.SameClassMethods,
                ctx.SameClassInitializers,
                callArguments: null,
                ctx.Depth + 1,
                ctx.ConcretePatchType);
            return EvaluateExpression(initValueOp, nestedCtx);
        }

        return DynamicVal.Instance;
    }

    private static EvalVal EvaluateArrayElementReference(IArrayElementReferenceOperation arrayElemRef, EvalContext ctx)
    {
        if (arrayElemRef.Indices.Length != 1)
        {
            return DynamicVal.Instance;
        }

        if (EvaluateExpression(arrayElemRef.ArrayReference, ctx) is InterfaceMapMethodsVal { IsTargetMethods: true } mapMethods &&
            EvaluateExpression(arrayElemRef.Indices[0], ctx) is InterfaceMapIndexVal idxVal &&
            SymbolEqualityComparer.Default.Equals(mapMethods.ImplType, idxVal.ImplType) &&
            SymbolEqualityComparer.Default.Equals(mapMethods.InterfaceType, idxVal.InterfaceType))
        {
            var isIfaceGeneratedWrapper = Il2CppSymbols.IsIl2CppGeneratedWrapper(mapMethods.InterfaceType, ctx.Compilation);
            var ifaceMethod = MatchMemberOnSingleType(mapMethods.InterfaceType, idxVal.InterfaceMethodQuery, isIfaceGeneratedWrapper);
            if (ifaceMethod is not null &&
                mapMethods.ImplType.FindImplementationForInterfaceMember(ifaceMethod) is IMethodSymbol implMethod)
            {
                return new ResolvedSymbolVal(implMethod.ContainingType ?? mapMethods.ImplType, implMethod);
            }

            return new QueryVal(new PatchTargetQuery(
                mapMethods.ImplType,
                idxVal.InterfaceMethodQuery.Kind,
                idxVal.InterfaceMethodQuery.MemberName,
                idxVal.InterfaceMethodQuery.ExplicitParameterTypes,
                idxVal.InterfaceMethodQuery.GenericMethodArguments));
        }

        return DynamicVal.Instance;
    }

    private static ITypeSymbol SubstituteTypeParameters(ITypeSymbol type, EvalContext ctx)
    {
        switch (type)
        {
            case ITypeParameterSymbol tp:
                if (ctx.TypeArguments is not null &&
                    ctx.TypeArguments.TryGetValue(tp, out var mapped) &&
                    mapped.TypeKind != TypeKind.Error)
                {
                    return mapped;
                }

                if (ctx.ConcretePatchType is not null &&
                    TrySubstituteBaseTypeParameter(ctx.ConcretePatchType, tp) is { TypeKind: not TypeKind.Error } baseMapped)
                {
                    return baseMapped;
                }

                return type;

            case IArrayTypeSymbol arr:
                var subElem = SubstituteTypeParameters(arr.ElementType, ctx);
                return SymbolEqualityComparer.Default.Equals(subElem, arr.ElementType)
                    ? arr
                    : ctx.Compilation.CreateArrayTypeSymbol(subElem, arr.Rank);

            case IPointerTypeSymbol ptr:
                var subPtr = SubstituteTypeParameters(ptr.PointedAtType, ctx);
                return SymbolEqualityComparer.Default.Equals(subPtr, ptr.PointedAtType)
                    ? ptr
                    : ctx.Compilation.CreatePointerTypeSymbol(subPtr);

            case INamedTypeSymbol named:
            {
                var target = named;
                var containingChanged = false;
                if (named.ContainingType is not null)
                {
                    var subContaining = SubstituteTypeParameters(named.ContainingType, ctx);
                    if (!SymbolEqualityComparer.Default.Equals(subContaining, named.ContainingType) &&
                        subContaining is INamedTypeSymbol subNamedContaining)
                    {
                        var nestedMatch = subNamedContaining.GetTypeMembers(named.Name, named.Arity).FirstOrDefault();
                        if (nestedMatch is not null)
                        {
                            target = nestedMatch;
                            containingChanged = true;
                        }
                    }
                }

                if (target.Arity > 0 && named.TypeArguments.Length == target.Arity)
                {
                    var argsChanged = containingChanged;
                    var newArgs = new ITypeSymbol[named.TypeArguments.Length];
                    for (var i = 0; i < named.TypeArguments.Length; i++)
                    {
                        var subArg = SubstituteTypeParameters(named.TypeArguments[i], ctx);
                        if (!SymbolEqualityComparer.Default.Equals(subArg, named.TypeArguments[i]))
                        {
                            argsChanged = true;
                        }
                        newArgs[i] = subArg;
                    }

                    return argsChanged ? target.ConstructedFrom.Construct(newArgs) : named;
                }

                return containingChanged ? target : named;
            }

            default:
                return type;
        }
    }

    private static bool ContainsUnboundTypeParameter(ITypeSymbol type)
    {
        switch (type)
        {
            case ITypeParameterSymbol:
                return true;

            case IArrayTypeSymbol arr:
                return ContainsUnboundTypeParameter(arr.ElementType);

            case IPointerTypeSymbol ptr:
                return ContainsUnboundTypeParameter(ptr.PointedAtType);

            case INamedTypeSymbol named:
                foreach (var arg in named.TypeArguments)
                {
                    if (ContainsUnboundTypeParameter(arg))
                    {
                        return true;
                    }
                }

                return named.ContainingType is not null && ContainsUnboundTypeParameter(named.ContainingType);

            default:
                return false;
        }
    }

    private static ITypeSymbol? TrySubstituteBaseTypeParameter(
        INamedTypeSymbol concreteType,
        ITypeParameterSymbol typeParam)
    {
        for (var cur = concreteType; cur is not null; cur = cur.BaseType)
        {
            if (cur.IsGenericType &&
                SymbolEqualityComparer.Default.Equals(cur.OriginalDefinition, typeParam.ContainingType) &&
                typeParam.Ordinal >= 0 &&
                typeParam.Ordinal < cur.TypeArguments.Length)
            {
                return cur.TypeArguments[typeParam.Ordinal];
            }
        }

        return null;
    }

    private static EvalVal EvaluatePropertyReference(IPropertyReferenceOperation propRef, EvalContext ctx)
    {
        var prop = propRef.Property;

        if (propRef.Instance is not null &&
            EvaluateExpression(propRef.Instance, ctx) is AttributeVal attrVal)
        {
            return EvaluateAttributeProperty(attrVal.Attribute, prop.Name);
        }

        if (propRef.Instance is IInstanceReferenceOperation &&
            ctx.ConcretePatchType is not null &&
            ctx.Depth < MaxHelperCallDepth)
        {
            var overrideGetter = FindConcreteOverridePropertyGetter(ctx.ConcretePatchType, prop);
            if (overrideGetter is not null)
            {
                if (ctx.SameClassMethods.TryGetValue(overrideGetter.OriginalDefinition, out var ovBlocks))
                {
                    return EvaluateMethodBlocks(
                        ctx.Compilation,
                        ovBlocks,
                        ctx.SameClassMethods,
                        ctx.SameClassInitializers,
                        callArguments: null,
                        ctx.Depth + 1,
                        ctx.ConcretePatchType);
                }

                if (TryGetOperationForMethodSymbol(ctx.Compilation, overrideGetter, out var syntaxBlocks))
                {
                    return EvaluateMethodBlocks(
                        ctx.Compilation,
                        syntaxBlocks,
                        ctx.SameClassMethods,
                        ctx.SameClassInitializers,
                        callArguments: null,
                        ctx.Depth + 1,
                        ctx.ConcretePatchType);
                }
            }
        }

        if (propRef.Instance is not null &&
            string.Equals(prop.Name, "BaseType", StringComparison.Ordinal) &&
            IsSystemTypeOrTypeInfo(prop.ContainingType))
        {
            var recv = EvaluateExpression(propRef.Instance, ctx);
            if (recv is TypeVal { IsByRef: false, Type: INamedTypeSymbol namedType })
            {
                return namedType.BaseType is { TypeKind: not TypeKind.Error } baseType
                    ? new TypeVal(baseType)
                    : NullVal.Instance;
            }

            return DynamicVal.Instance;
        }

        if (propRef.Instance is not null &&
            Il2CppSymbols.IsExactType(prop.ContainingType, "System.Reflection", "PropertyInfo"))
        {
            var recv = EvaluateExpression(propRef.Instance, ctx);
            if (recv is PropertyVal pv)
            {
                if (string.Equals(prop.Name, "GetMethod", StringComparison.Ordinal))
                {
                    return new QueryVal(new PatchTargetQuery(
                        pv.DeclaringType,
                        PatchMemberKind.PropertyGetter,
                        pv.PropertyName,
                        constantBindingFlags: pv.ConstantBindingFlags,
                        isDeclaredOnly: pv.IsDeclaredOnly,
                        normalizedToDeclaredMember: pv.IsDeclaredOnly));
                }

                if (string.Equals(prop.Name, "SetMethod", StringComparison.Ordinal))
                {
                    return new QueryVal(new PatchTargetQuery(
                        pv.DeclaringType,
                        PatchMemberKind.PropertySetter,
                        pv.PropertyName,
                        constantBindingFlags: pv.ConstantBindingFlags,
                        isDeclaredOnly: pv.IsDeclaredOnly,
                        normalizedToDeclaredMember: pv.IsDeclaredOnly));
                }
            }

            return DynamicVal.Instance;
        }

        if (prop.IsStatic &&
            prop.GetMethod is not null &&
            ctx.Depth < MaxHelperCallDepth)
        {
            if (ctx.SameClassMethods.TryGetValue(prop.GetMethod.OriginalDefinition, out var getterBlocks))
            {
                return EvaluateMethodBlocks(
                    ctx.Compilation,
                    getterBlocks,
                    ctx.SameClassMethods,
                    ctx.SameClassInitializers,
                    callArguments: null,
                    ctx.Depth + 1);
            }

            if (ctx.SameClassInitializers.TryGetValue(prop.OriginalDefinition, out var propInitOp))
            {
                var nestedCtx = new EvalContext(
                    ctx.Compilation,
                    ctx.SameClassMethods,
                    ctx.SameClassInitializers,
                    callArguments: null,
                    ctx.Depth + 1);
                return EvaluateExpression(propInitOp, nestedCtx);
            }
        }

        return DynamicVal.Instance;
    }

    private static EvalVal EvaluateArrayCreation(IArrayCreationOperation arrayCreation, EvalContext ctx)
    {
        if (arrayCreation.Initializer is not null)
        {
            var elems = arrayCreation.Initializer.ElementValues;
            var builder = ImmutableArray.CreateBuilder<PatchParamSpec>(elems.Length);
            foreach (var elemOp in elems)
            {
                if (EvaluateExpression(elemOp, ctx) is not TypeVal tv)
                {
                    return DynamicVal.Instance;
                }

                builder.Add(new PatchParamSpec(tv.Type, tv.IsByRef));
            }

            return new TypeArrayVal(builder.MoveToImmutable());
        }

        if (arrayCreation.DimensionSizes.Length == 1 &&
            arrayCreation.DimensionSizes[0].ConstantValue is { HasValue: true, Value: 0 })
        {
            return new TypeArrayVal(ImmutableArray<PatchParamSpec>.Empty);
        }

        return DynamicVal.Instance;
    }

    private static EvalVal EvaluateCollectionExpression(ICollectionExpressionOperation collectionExpr, EvalContext ctx)
    {
        var builder = ImmutableArray.CreateBuilder<PatchParamSpec>(collectionExpr.Elements.Length);
        foreach (var elemOp in collectionExpr.Elements)
        {
            if (elemOp is ISpreadOperation spreadOp)
            {
                if (EvaluateExpression(spreadOp.Operand, ctx) is not TypeArrayVal spreadArr)
                {
                    return DynamicVal.Instance;
                }

                builder.AddRange(spreadArr.Elements);
                continue;
            }

            if (EvaluateExpression(elemOp, ctx) is not TypeVal tv)
            {
                return DynamicVal.Instance;
            }

            builder.Add(new PatchParamSpec(tv.Type, tv.IsByRef));
        }

        return new TypeArrayVal(builder.MoveToImmutable());
    }

    private static EvalVal EvaluateInvocation(IInvocationOperation invocation, EvalContext ctx)
    {
        var target = invocation.TargetMethod;
        var orderedArgs = OrderArgumentsByParameterOrdinal(invocation);

        // 1. Array.Empty<Type>() and Array.IndexOf(map.InterfaceMethods, ifaceMethod)
        if (Il2CppSymbols.IsExactType(target.ContainingType, "System", "Array"))
        {
            if (string.Equals(target.Name, "Empty", StringComparison.Ordinal))
            {
                return new TypeArrayVal(ImmutableArray<PatchParamSpec>.Empty);
            }

            if (string.Equals(target.Name, "IndexOf", StringComparison.Ordinal) &&
                orderedArgs.Length >= 2 &&
                orderedArgs[0] is not null &&
                orderedArgs[1] is not null &&
                EvaluateExpression(orderedArgs[0]!, ctx) is InterfaceMapMethodsVal { IsTargetMethods: false } ifaceMethods &&
                EvaluateExpression(orderedArgs[1]!, ctx) is QueryVal ifaceMethodQuery)
            {
                return new InterfaceMapIndexVal(ifaceMethods.ImplType, ifaceMethods.InterfaceType, ifaceMethodQuery.Query);
            }
        }

        // 1b. this.GetType() inside an inherited GetTargetMethod() resolves to ConcretePatchType
        if (string.Equals(target.Name, "GetType", StringComparison.Ordinal) &&
            target.Parameters.Length == 0 &&
            invocation.Instance is IInstanceReferenceOperation &&
            ctx.ConcretePatchType is not null)
        {
            return new TypeVal(ctx.ConcretePatchType);
        }

        // 1c. CustomAttributeExtensions.GetCustomAttribute<TAttr>(type) / type.GetCustomAttribute<TAttr>()
        if (string.Equals(target.Name, "GetCustomAttribute", StringComparison.Ordinal))
        {
            var memberArgOp = invocation.Instance ?? (orderedArgs.Length >= 1 ? orderedArgs[0] : null);
            INamedTypeSymbol? attrType = null;
            if (target.IsGenericMethod && target.TypeArguments.Length == 1 && target.TypeArguments[0] is INamedTypeSymbol genAttr)
            {
                attrType = genAttr;
            }
            else if (orderedArgs.Length >= 2 && orderedArgs[1] is not null &&
                     EvaluateExpression(orderedArgs[1]!, ctx) is TypeVal { Type: INamedTypeSymbol argAttr })
            {
                attrType = argAttr;
            }

            if (attrType is not null &&
                memberArgOp is not null &&
                EvaluateExpression(memberArgOp, ctx) is TypeVal { Type: INamedTypeSymbol targetAttributedType })
            {
                var foundAttr = FindAttributeOnTypeHierarchy(targetAttributedType, attrType);
                return foundAttr is not null ? new AttributeVal(foundAttr) : NullVal.Instance;
            }

            return DynamicVal.Instance;
        }

        // 1d. System.Linq.Enumerable.Where / First / FirstOrDefault / Single / SingleOrDefault on GetDeclaredMethods / GetMethods
        if (Il2CppSymbols.IsExactType(target.ContainingType, "System.Linq", "Enumerable"))
        {
            var linqResult = TryEvaluateLinqMethodSelection(target, orderedArgs, ctx);
            if (linqResult is not null)
            {
                return linqResult;
            }
        }

        // 2. System.Type / System.Reflection.TypeInfo static or instance methods
        if (IsSystemTypeOrTypeInfo(target.ContainingType))
        {
            if (target.IsStatic)
            {
                if (string.Equals(target.Name, "GetType", StringComparison.Ordinal) &&
                    orderedArgs.Length >= 1 &&
                    orderedArgs[0] is not null &&
                    EvaluateExpression(orderedArgs[0]!, ctx) is StringVal typeNameVal)
                {
                    if (ResolveTypeByMetadataString(ctx.Compilation, typeNameVal.Value) is { } resolvedStaticType)
                    {
                        return new TypeVal(resolvedStaticType);
                    }

                    if (!string.IsNullOrWhiteSpace(typeNameVal.Value))
                    {
                        return new ExternalTypeVal(typeNameVal.Value);
                    }
                }

                return DynamicVal.Instance;
            }

            if (invocation.Instance is null)
            {
                return DynamicVal.Instance;
            }

            var recvEval = EvaluateExpression(invocation.Instance, ctx);
            if (recvEval is ExternalTypeVal)
            {
                if (target.Name is "GetMethod" or "GetDeclaredMethod" or "GetProperty" or "GetDeclaredProperty" or "GetConstructor")
                {
                    return ExternalMethodVal.Instance;
                }

                return DynamicVal.Instance;
            }

            if (recvEval is not TypeVal recvTv)
            {
                return DynamicVal.Instance;
            }

            return EvaluateSystemTypeInstanceCall(target, recvTv, orderedArgs, ctx);
        }

        // 3. System.Reflection.PropertyInfo.GetGetMethod / GetSetMethod
        if (invocation.Instance is not null &&
            Il2CppSymbols.IsExactType(target.ContainingType, "System.Reflection", "PropertyInfo"))
        {
            if (EvaluateExpression(invocation.Instance, ctx) is not PropertyVal propVal)
            {
                return DynamicVal.Instance;
            }

            if (string.Equals(target.Name, "GetGetMethod", StringComparison.Ordinal))
            {
                return new QueryVal(new PatchTargetQuery(
                    propVal.DeclaringType,
                    PatchMemberKind.PropertyGetter,
                    propVal.PropertyName,
                    constantBindingFlags: propVal.ConstantBindingFlags,
                    isDeclaredOnly: propVal.IsDeclaredOnly,
                    normalizedToDeclaredMember: propVal.IsDeclaredOnly));
            }

            if (string.Equals(target.Name, "GetSetMethod", StringComparison.Ordinal))
            {
                return new QueryVal(new PatchTargetQuery(
                    propVal.DeclaringType,
                    PatchMemberKind.PropertySetter,
                    propVal.PropertyName,
                    constantBindingFlags: propVal.ConstantBindingFlags,
                    isDeclaredOnly: propVal.IsDeclaredOnly,
                    normalizedToDeclaredMember: propVal.IsDeclaredOnly));
            }

            return DynamicVal.Instance;
        }

        // 4. MethodInfo.MakeGenericMethod(params Type[])
        if (invocation.Instance is not null &&
            string.Equals(target.Name, "MakeGenericMethod", StringComparison.Ordinal) &&
            Il2CppSymbols.IsExactType(target.ContainingType, "System.Reflection", "MethodInfo"))
        {
            if (EvaluateExpression(invocation.Instance, ctx) is not QueryVal baseQv ||
                orderedArgs.Length != 1 ||
                orderedArgs[0] is null ||
                EvaluateExpression(orderedArgs[0]!, ctx) is not TypeArrayVal genTypeArr ||
                genTypeArr.Elements.Length == 0 ||
                !TryUnwrapPlainTypes(genTypeArr.Elements, out var genMethodTypes))
            {
                return DynamicVal.Instance;
            }

            return new QueryVal(baseQv.Query.WithGenericMethodArguments(genMethodTypes));
        }

        // 4b. HarmonyLib.GeneralExtensions.GetDeclaredMember<T>(T member) normalizes ReflectedType == DeclaringType
        if (string.Equals(target.Name, "GetDeclaredMember", StringComparison.Ordinal))
        {
            var memberOp = invocation.Instance ?? (orderedArgs.Length == 1 ? orderedArgs[0] : null);
            if (memberOp is not null)
            {
                var evaluated = EvaluateExpression(memberOp, ctx);
                if (evaluated is QueryVal declaredQv)
                {
                    return new QueryVal(declaredQv.Query.WithNormalizedToDeclaredMember());
                }

                if (evaluated is ResolvedSymbolVal rsv)
                {
                    return new ResolvedSymbolVal(rsv.TargetType, rsv.TargetMethod, rsv.QueriedType, normalizedToDeclaredMember: true);
                }
            }

            return DynamicVal.Instance;
        }

        // 5. HarmonyLib.AccessTools.*
        if (Il2CppSymbols.IsExactType(target.ContainingType, "HarmonyLib", "AccessTools"))
        {
            return EvaluateAccessToolsCall(target, orderedArgs, ctx);
        }

        // 6. SPTushonka.Reflection.Il2Cpp.Il2CppMethods.ByNativeName(Type, string)
        if (string.Equals(target.Name, "ByNativeName", StringComparison.Ordinal) &&
            target.ContainingType is not null &&
            string.Equals(target.ContainingType.Name, "Il2CppMethods", StringComparison.Ordinal))
        {
            if (orderedArgs.Length >= 2 &&
                orderedArgs[0] is not null &&
                orderedArgs[1] is not null &&
                EvaluateExpression(orderedArgs[0]!, ctx) is TypeVal { IsByRef: false, Type: INamedTypeSymbol targetNamed } &&
                EvaluateExpression(orderedArgs[1]!, ctx) is StringVal nativeName)
            {
                return new QueryVal(new PatchTargetQuery(targetNamed, PatchMemberKind.ByNativeName, nativeName.Value));
            }

            return DynamicVal.Instance;
        }

        // 7. Bounded same-class or same-compilation helper method call (depth < 2), including generic helpers
        if (ctx.Depth < MaxHelperCallDepth)
        {
            ImmutableArray<IOperation> helperBlocks = default;
            var hasHelperBlocks = ctx.SameClassMethods.TryGetValue(target.OriginalDefinition, out helperBlocks);
            if (!hasHelperBlocks &&
                SymbolEqualityComparer.Default.Equals(target.ContainingAssembly, ctx.Compilation.Assembly))
            {
                hasHelperBlocks = TryGetOperationForMethodSymbol(ctx.Compilation, target.OriginalDefinition, out helperBlocks);
            }

            if (hasHelperBlocks && !helperBlocks.IsDefaultOrEmpty)
            {
                var origParams = target.OriginalDefinition.Parameters;
                var helperArgs = new Dictionary<IParameterSymbol, EvalVal>(SymbolEqualityComparer.Default);
                for (var i = 0; i < origParams.Length; i++)
                {
                    var argOp = i < orderedArgs.Length ? orderedArgs[i] : null;
                    var val = argOp is not null ? EvaluateExpression(argOp, ctx) : DynamicVal.Instance;
                    if (val is DynamicVal)
                    {
                        return DynamicVal.Instance;
                    }

                    helperArgs[origParams[i]] = val;
                }

                Dictionary<ITypeParameterSymbol, ITypeSymbol>? helperTypeArgs = null;
                if (target.IsGenericMethod && target.OriginalDefinition.TypeParameters.Length == target.TypeArguments.Length)
                {
                    helperTypeArgs ??= new Dictionary<ITypeParameterSymbol, ITypeSymbol>(SymbolEqualityComparer.Default);
                    for (var i = 0; i < target.OriginalDefinition.TypeParameters.Length; i++)
                    {
                        var substituted = SubstituteTypeParameters(target.TypeArguments[i], ctx);
                        if (substituted.TypeKind != TypeKind.Error)
                        {
                            helperTypeArgs[target.OriginalDefinition.TypeParameters[i]] = substituted;
                        }
                    }
                }

                for (INamedTypeSymbol? curOrigType = target.OriginalDefinition.ContainingType,
                     curConcreteType = target.ContainingType;
                     curOrigType is not null && curConcreteType is not null;
                     curOrigType = curOrigType.ContainingType, curConcreteType = curConcreteType.ContainingType)
                {
                    if (curOrigType.TypeParameters.Length > 0 &&
                        curOrigType.TypeParameters.Length == curConcreteType.TypeArguments.Length)
                    {
                        helperTypeArgs ??= new Dictionary<ITypeParameterSymbol, ITypeSymbol>(SymbolEqualityComparer.Default);
                        for (var i = 0; i < curOrigType.TypeParameters.Length; i++)
                        {
                            var substituted = SubstituteTypeParameters(curConcreteType.TypeArguments[i], ctx);
                            if (substituted.TypeKind != TypeKind.Error)
                            {
                                helperTypeArgs[curOrigType.TypeParameters[i]] = substituted;
                            }
                        }
                    }
                }

                return EvaluateMethodBlocks(
                    ctx.Compilation,
                    helperBlocks,
                    ctx.SameClassMethods,
                    ctx.SameClassInitializers,
                    helperArgs,
                    ctx.Depth + 1,
                    ctx.ConcretePatchType,
                    helperTypeArgs);
            }
        }

        return DynamicVal.Instance;
    }

    private static EvalVal EvaluateSystemTypeInstanceCall(
        IMethodSymbol target,
        TypeVal recvTv,
        IOperation?[] orderedArgs,
        EvalContext ctx)
    {
        switch (target.Name)
        {
            case "MakeByRefType":
                return recvTv.IsByRef ? DynamicVal.Instance : new TypeVal(recvTv.Type, isByRef: true);

            case "MakePointerType":
                return recvTv.IsByRef
                    ? DynamicVal.Instance
                    : new TypeVal(ctx.Compilation.CreatePointerTypeSymbol(recvTv.Type));

            case "MakeArrayType":
                if (recvTv.IsByRef)
                {
                    return DynamicVal.Instance;
                }

                if (orderedArgs.Length == 0)
                {
                    return new TypeVal(ctx.Compilation.CreateArrayTypeSymbol(recvTv.Type, rank: 1));
                }

                if (orderedArgs.Length == 1 &&
                    orderedArgs[0] is not null &&
                    EvaluateExpression(orderedArgs[0]!, ctx) is IntVal { Value: >= 1 and <= 32 } rankVal)
                {
                    return new TypeVal(ctx.Compilation.CreateArrayTypeSymbol(recvTv.Type, rankVal.Value));
                }

                return DynamicVal.Instance;

            case "MakeGenericType":
                if (recvTv.IsByRef ||
                    recvTv.Type is not INamedTypeSymbol { IsGenericType: true, Arity: > 0 } genericType ||
                    orderedArgs.Length != 1 ||
                    orderedArgs[0] is null ||
                    EvaluateExpression(orderedArgs[0]!, ctx) is not TypeArrayVal genArgsArr ||
                    genArgsArr.Elements.Length != genericType.Arity ||
                    !TryUnwrapPlainTypes(genArgsArr.Elements, out var typeArgs))
                {
                    return DynamicVal.Instance;
                }

                return new TypeVal(genericType.OriginalDefinition.Construct(typeArgs.ToArray()));

            case "GetMethod":
            case "GetDeclaredMethod":
            {
                if (recvTv.IsByRef || recvTv.Type is not INamedTypeSymbol namedRecv)
                {
                    return DynamicVal.Instance;
                }

                string? methodName = null;
                ImmutableArray<PatchParamSpec> explicitParams = default;
                int? explicitGenericArity = null;
                int? constantBindingFlags = null;

                for (var i = 0; i < target.Parameters.Length && i < orderedArgs.Length; i++)
                {
                    var pType = target.Parameters[i].Type;
                    var argOp = orderedArgs[i];
                    if (argOp is null)
                    {
                        continue;
                    }

                    if (pType.SpecialType == SpecialType.System_String)
                    {
                        if (EvaluateExpression(argOp, ctx) is not StringVal sv)
                        {
                            return DynamicVal.Instance;
                        }

                        methodName = sv.Value;
                    }
                    else if (IsSystemTypeArray(pType))
                    {
                        if (EvaluateExpression(argOp, ctx) is not TypeArrayVal tvArr)
                        {
                            return DynamicVal.Instance;
                        }

                        explicitParams = tvArr.Elements;
                    }
                    else if (pType.SpecialType == SpecialType.System_Int32)
                    {
                        if (EvaluateExpression(argOp, ctx) is not IntVal iv || iv.Value < 0)
                        {
                            return DynamicVal.Instance;
                        }

                        explicitGenericArity = iv.Value;
                    }
                    else if (Il2CppSymbols.IsExactType(pType, "System.Reflection", "BindingFlags") &&
                             argOp.ConstantValue is { HasValue: true, Value: int bf })
                    {
                        constantBindingFlags = bf;
                    }
                }

                if (string.IsNullOrEmpty(methodName))
                {
                    return DynamicVal.Instance;
                }

                var isDeclaredOnly = string.Equals(target.Name, "GetDeclaredMethod", StringComparison.Ordinal) ||
                                     (constantBindingFlags is int bfVal && (bfVal & BindingFlagsDeclaredOnly) != 0);

                return new QueryVal(new PatchTargetQuery(
                    namedRecv,
                    PatchMemberKind.NormalMethod,
                    methodName!,
                    explicitParams,
                    explicitGenericArity: explicitGenericArity,
                    constantBindingFlags: constantBindingFlags,
                    isDeclaredOnly: isDeclaredOnly,
                    normalizedToDeclaredMember: isDeclaredOnly));
            }

            case "GetProperty":
            case "GetDeclaredProperty":
            {
                if (recvTv.IsByRef || recvTv.Type is not INamedTypeSymbol namedRecv)
                {
                    return DynamicVal.Instance;
                }

                string? propName = null;
                int? constantBindingFlags = null;
                for (var i = 0; i < target.Parameters.Length && i < orderedArgs.Length; i++)
                {
                    var pType = target.Parameters[i].Type;
                    var argOp = orderedArgs[i];
                    if (argOp is null)
                    {
                        continue;
                    }

                    if (pType.SpecialType == SpecialType.System_String)
                    {
                        if (EvaluateExpression(argOp, ctx) is not StringVal sv)
                        {
                            return DynamicVal.Instance;
                        }

                        propName = sv.Value;
                    }
                    else if (Il2CppSymbols.IsExactType(pType, "System.Reflection", "BindingFlags"))
                    {
                        if (EvaluateExpression(argOp, ctx) is IntVal bfVal)
                        {
                            constantBindingFlags = bfVal.Value;
                        }
                    }
                    else if (IsSystemTypeArray(pType))
                    {
                        var arrEval = EvaluateExpression(argOp, ctx);
                        if (arrEval is not (TypeArrayVal or NullVal))
                        {
                            return DynamicVal.Instance;
                        }
                    }
                }

                var isDeclaredOnly = string.Equals(target.Name, "GetDeclaredProperty", StringComparison.Ordinal) ||
                                     (constantBindingFlags.HasValue && (constantBindingFlags.Value & BindingFlagsDeclaredOnly) != 0);
                return !string.IsNullOrEmpty(propName)
                    ? new PropertyVal(namedRecv, propName!, isDeclaredOnly, constantBindingFlags)
                    : DynamicVal.Instance;
            }

            case "GetInterfaceMap":
            {
                if (recvTv.IsByRef ||
                    recvTv.Type is not INamedTypeSymbol implNamed ||
                    orderedArgs.Length != 1 ||
                    orderedArgs[0] is null ||
                    EvaluateExpression(orderedArgs[0]!, ctx) is not TypeVal { IsByRef: false, Type: INamedTypeSymbol ifaceNamed })
                {
                    return DynamicVal.Instance;
                }

                return new InterfaceMapVal(implNamed, ifaceNamed);
            }

            case "GetMethods":
            {
                if (recvTv.IsByRef || recvTv.Type is not INamedTypeSymbol namedRecv)
                {
                    return DynamicVal.Instance;
                }

                int? flags = null;
                if (orderedArgs.Length >= 1 && orderedArgs[0] is not null && EvaluateExpression(orderedArgs[0]!, ctx) is IntVal iv)
                {
                    flags = iv.Value;
                }

                var isDeclaredOnly = flags.HasValue && (flags.Value & BindingFlagsDeclaredOnly) != 0;
                return new MethodCollectionVal(namedRecv, isDeclaredOnly, flags);
            }

            case "GetConstructor":
            {
                if (recvTv.IsByRef || recvTv.Type is not INamedTypeSymbol namedRecv)
                {
                    return DynamicVal.Instance;
                }

                ImmutableArray<PatchParamSpec> ctorParams = default;
                for (var i = 0; i < target.Parameters.Length && i < orderedArgs.Length; i++)
                {
                    var pType = target.Parameters[i].Type;
                    var argOp = orderedArgs[i];
                    if (argOp is not null && IsSystemTypeArray(pType))
                    {
                        if (EvaluateExpression(argOp, ctx) is not TypeArrayVal tvArr)
                        {
                            return DynamicVal.Instance;
                        }

                        ctorParams = tvArr.Elements;
                    }
                }

                return new QueryVal(new PatchTargetQuery(namedRecv, PatchMemberKind.Constructor, ".ctor", ctorParams));
            }

            default:
                return DynamicVal.Instance;
        }
    }

    private static EvalVal EvaluateAccessToolsCall(
        IMethodSymbol target,
        IOperation?[] orderedArgs,
        EvalContext ctx)
    {
        if (string.Equals(target.Name, "TypeByName", StringComparison.Ordinal))
        {
            if (orderedArgs.Length >= 1 &&
                orderedArgs[0] is not null &&
                EvaluateExpression(orderedArgs[0]!, ctx) is StringVal sv)
            {
                if (ResolveTypeByMetadataString(ctx.Compilation, sv.Value) is { } resolved)
                {
                    return new TypeVal(resolved);
                }

                if (!string.IsNullOrWhiteSpace(sv.Value))
                {
                    return new ExternalTypeVal(sv.Value);
                }
            }

            return DynamicVal.Instance;
        }

        // AccessTools overloads taking string "Namespace.Type:MemberName" as parameter 0
        if (target.Parameters.Length >= 1 &&
            target.Parameters[0].Type.SpecialType == SpecialType.System_String)
        {
            if (orderedArgs.Length == 0 ||
                orderedArgs[0] is null ||
                EvaluateExpression(orderedArgs[0]!, ctx) is not StringVal colonVal)
            {
                return DynamicVal.Instance;
            }

            var colonIdx = colonVal.Value.LastIndexOf(':');
            if (colonIdx <= 0 || colonIdx + 1 >= colonVal.Value.Length)
            {
                return DynamicVal.Instance;
            }

            var typePart = colonVal.Value.Substring(0, colonIdx);
            var memberPart = colonVal.Value.Substring(colonIdx + 1);
            if (ResolveTypeByMetadataString(ctx.Compilation, typePart) is not INamedTypeSymbol colonTargetType)
            {
                return !string.IsNullOrWhiteSpace(typePart) && !string.IsNullOrWhiteSpace(memberPart)
                    ? ExternalMethodVal.Instance
                    : DynamicVal.Instance;
            }

            switch (target.Name)
            {
                case "Method":
                case "DeclaredMethod":
                {
                    if (!TryEvaluateOptionalTypeArrayArg(orderedArgs, 1, ctx, out var pTypes) ||
                        !TryEvaluateOptionalGenericTypeArrayArg(orderedArgs, 2, ctx, out var gTypes))
                    {
                        return DynamicVal.Instance;
                    }

                    var isDeclaredOnly = string.Equals(target.Name, "DeclaredMethod", StringComparison.Ordinal);
                    return new QueryVal(new PatchTargetQuery(
                        colonTargetType,
                        PatchMemberKind.NormalMethod,
                        memberPart,
                        pTypes,
                        gTypes,
                        isDeclaredOnly: isDeclaredOnly,
                        normalizedToDeclaredMember: isDeclaredOnly));
                }

                case "PropertyGetter":
                case "DeclaredPropertyGetter":
                {
                    var isDeclaredOnly = string.Equals(target.Name, "DeclaredPropertyGetter", StringComparison.Ordinal);
                    return new QueryVal(new PatchTargetQuery(
                        colonTargetType,
                        PatchMemberKind.PropertyGetter,
                        memberPart,
                        isDeclaredOnly: isDeclaredOnly,
                        normalizedToDeclaredMember: isDeclaredOnly));
                }

                case "PropertySetter":
                case "DeclaredPropertySetter":
                {
                    var isDeclaredOnly = string.Equals(target.Name, "DeclaredPropertySetter", StringComparison.Ordinal);
                    return new QueryVal(new PatchTargetQuery(
                        colonTargetType,
                        PatchMemberKind.PropertySetter,
                        memberPart,
                        isDeclaredOnly: isDeclaredOnly,
                        normalizedToDeclaredMember: isDeclaredOnly));
                }

                default:
                    return DynamicVal.Instance;
            }
        }

        if (orderedArgs.Length == 0 || orderedArgs[0] is null)
        {
            return DynamicVal.Instance;
        }

        var firstArgEval = EvaluateExpression(orderedArgs[0]!, ctx);
        if (firstArgEval is ExternalTypeVal)
        {
            if (target.Name is "Method" or "DeclaredMethod" or "PropertyGetter" or "DeclaredPropertyGetter"
                or "PropertySetter" or "DeclaredPropertySetter" or "Property" or "DeclaredProperty"
                or "Constructor" or "DeclaredConstructor")
            {
                return ExternalMethodVal.Instance;
            }

            return DynamicVal.Instance;
        }

        if (firstArgEval is not TypeVal { IsByRef: false, Type: INamedTypeSymbol targetType })
        {
            return DynamicVal.Instance;
        }

        if (string.Equals(target.Name, "GetDeclaredMethods", StringComparison.Ordinal))
        {
            return new MethodCollectionVal(targetType, isDeclaredOnly: true);
        }

        switch (target.Name)
        {
            case "Method":
            case "DeclaredMethod":
            {
                if (orderedArgs.Length < 2 ||
                    orderedArgs[1] is null ||
                    EvaluateExpression(orderedArgs[1]!, ctx) is not StringVal methodName ||
                    !TryEvaluateOptionalTypeArrayArg(orderedArgs, 2, ctx, out var pTypes) ||
                    !TryEvaluateOptionalGenericTypeArrayArg(orderedArgs, 3, ctx, out var gTypes))
                {
                    return DynamicVal.Instance;
                }

                var isDeclaredOnly = string.Equals(target.Name, "DeclaredMethod", StringComparison.Ordinal);
                return new QueryVal(new PatchTargetQuery(
                    targetType,
                    PatchMemberKind.NormalMethod,
                    methodName.Value,
                    pTypes,
                    gTypes,
                    isDeclaredOnly: isDeclaredOnly,
                    normalizedToDeclaredMember: isDeclaredOnly));
            }

            case "PropertyGetter":
            case "DeclaredPropertyGetter":
            {
                var isDeclaredOnly = string.Equals(target.Name, "DeclaredPropertyGetter", StringComparison.Ordinal);
                return orderedArgs.Length >= 2 &&
                       orderedArgs[1] is not null &&
                       EvaluateExpression(orderedArgs[1]!, ctx) is StringVal pgName
                    ? new QueryVal(new PatchTargetQuery(
                        targetType,
                        PatchMemberKind.PropertyGetter,
                        pgName.Value,
                        isDeclaredOnly: isDeclaredOnly,
                        normalizedToDeclaredMember: isDeclaredOnly))
                    : DynamicVal.Instance;
            }

            case "PropertySetter":
            case "DeclaredPropertySetter":
            {
                var isDeclaredOnly = string.Equals(target.Name, "DeclaredPropertySetter", StringComparison.Ordinal);
                return orderedArgs.Length >= 2 &&
                       orderedArgs[1] is not null &&
                       EvaluateExpression(orderedArgs[1]!, ctx) is StringVal psName
                    ? new QueryVal(new PatchTargetQuery(
                        targetType,
                        PatchMemberKind.PropertySetter,
                        psName.Value,
                        isDeclaredOnly: isDeclaredOnly,
                        normalizedToDeclaredMember: isDeclaredOnly))
                    : DynamicVal.Instance;
            }

            case "Property":
            case "DeclaredProperty":
            {
                var isDeclaredOnly = string.Equals(target.Name, "DeclaredProperty", StringComparison.Ordinal);
                return orderedArgs.Length >= 2 &&
                       orderedArgs[1] is not null &&
                       EvaluateExpression(orderedArgs[1]!, ctx) is StringVal propName
                    ? new PropertyVal(targetType, propName.Value, isDeclaredOnly)
                    : DynamicVal.Instance;
            }

            case "Constructor":
            case "DeclaredConstructor":
            {
                if (!TryEvaluateOptionalTypeArrayArg(orderedArgs, 1, ctx, out var cParams))
                {
                    return DynamicVal.Instance;
                }

                var isStaticCtor = false;
                if (orderedArgs.Length >= 3 && orderedArgs[2] is not null)
                {
                    if (EvaluateExpression(orderedArgs[2]!, ctx) is not BoolVal bv)
                    {
                        return DynamicVal.Instance;
                    }

                    isStaticCtor = bv.Value;
                }

                // AccessTools.Constructor / DeclaredConstructor coerce omitted/null parameters to Type.EmptyTypes (.ctor()).
                var effectiveCtorParams = !isStaticCtor && cParams.IsDefault
                    ? ImmutableArray<PatchParamSpec>.Empty
                    : cParams;

                return new QueryVal(new PatchTargetQuery(
                    targetType,
                    isStaticCtor ? PatchMemberKind.StaticConstructor : PatchMemberKind.Constructor,
                    isStaticCtor ? ".cctor" : ".ctor",
                    effectiveCtorParams));
            }

            default:
                return DynamicVal.Instance;
        }
    }

    private static EvalVal? TryEvaluateLinqMethodSelection(
        IMethodSymbol target,
        IOperation?[] orderedArgs,
        EvalContext ctx)
    {
        if (orderedArgs.Length == 0 ||
            orderedArgs[0] is null ||
            EvaluateExpression(orderedArgs[0]!, ctx) is not MethodCollectionVal collection)
        {
            return null;
        }

        var isWhere = string.Equals(target.Name, "Where", StringComparison.Ordinal);
        var isSelector = target.Name is "First" or "FirstOrDefault" or "Single" or "SingleOrDefault";
        if (!isWhere && !isSelector)
        {
            return null;
        }

        var mergedPredicate = collection.Predicate?.Clone() ?? new LinqMethodPredicate();
        if (orderedArgs.Length >= 2 && orderedArgs[1] is not null)
        {
            if (!TryExtractLinqMethodPredicate(orderedArgs[1]!, mergedPredicate, ctx))
            {
                return DynamicVal.Instance;
            }
        }
        else if (isWhere)
        {
            return DynamicVal.Instance;
        }

        if (isWhere)
        {
            return new MethodCollectionVal(
                collection.TargetType,
                collection.IsDeclaredOnly,
                collection.ConstantBindingFlags,
                mergedPredicate);
        }

        // Require at least a concrete method name or parameter-type constraint before matching
        if (string.IsNullOrEmpty(mergedPredicate.Name) &&
            (mergedPredicate.ParamTypesByIndex is null || mergedPredicate.ParamTypesByIndex.Count == 0))
        {
            return DynamicVal.Instance;
        }

        var matches = new List<IMethodSymbol>();
        var current = collection.TargetType;
        var seenSignatures = new HashSet<string>(StringComparer.Ordinal);
        while (current is not null)
        {
            foreach (var member in current.GetMembers())
            {
                if (member is not IMethodSymbol method ||
                    method.MethodKind != MethodKind.Ordinary ||
                    method.IsImplicitlyDeclared)
                {
                    continue;
                }

                if (collection.ConstantBindingFlags.HasValue)
                {
                    var flags = collection.ConstantBindingFlags.Value;
                    var wantsStatic = (flags & BindingFlagsStatic) != 0;
                    var wantsInstance = (flags & BindingFlagsInstance) != 0;
                    if (wantsStatic && !wantsInstance && !method.IsStatic)
                    {
                        continue;
                    }

                    if (wantsInstance && !wantsStatic && method.IsStatic)
                    {
                        continue;
                    }
                }

                if (mergedPredicate.Name is not null &&
                    !string.Equals(method.Name, mergedPredicate.Name, StringComparison.Ordinal))
                {
                    continue;
                }

                if (mergedPredicate.ParamCount.HasValue &&
                    method.Parameters.Length != mergedPredicate.ParamCount.Value)
                {
                    continue;
                }

                if (mergedPredicate.IsStatic.HasValue &&
                    method.IsStatic != mergedPredicate.IsStatic.Value)
                {
                    continue;
                }

                if (mergedPredicate.IsGenericMethod.HasValue &&
                    method.IsGenericMethod != mergedPredicate.IsGenericMethod.Value)
                {
                    continue;
                }

                if (mergedPredicate.ParamTypesByIndex is not null)
                {
                    var paramsMatch = true;
                    foreach (var kv in mergedPredicate.ParamTypesByIndex)
                    {
                        if (kv.Key < 0 ||
                            kv.Key >= method.Parameters.Length ||
                            !SymbolEqualityComparer.Default.Equals(method.Parameters[kv.Key].Type, kv.Value))
                        {
                            paramsMatch = false;
                            break;
                        }
                    }

                    if (!paramsMatch)
                    {
                        continue;
                    }
                }

                var sigKey = method.Name + "(" + string.Join(",", method.Parameters.Select(static p => p.Type.ToDisplayString())) + ")";
                if (seenSignatures.Add(sigKey))
                {
                    matches.Add(method);
                }
            }

            if (collection.IsDeclaredOnly)
            {
                break;
            }

            current = current.BaseType;
        }

        if (matches.Count == 1)
        {
            var matched = matches[0];
            return new ResolvedSymbolVal(
                matched.ContainingType,
                matched,
                queriedType: collection.TargetType,
                normalizedToDeclaredMember: collection.IsDeclaredOnly);
        }

        return DynamicVal.Instance;
    }

    private static bool TryExtractLinqMethodPredicate(
        IOperation lambdaArg,
        LinqMethodPredicate predicate,
        EvalContext ctx)
    {
        var current = lambdaArg;
        while (current is IConversionOperation conv)
        {
            current = conv.Operand;
        }

        if (current is IDelegateCreationOperation delCreate)
        {
            current = delCreate.Target;
        }

        if (current is not IAnonymousFunctionOperation lambda ||
            lambda.Symbol.Parameters.Length != 1 ||
            lambda.Body is null)
        {
            return false;
        }

        var paramSymbol = lambda.Symbol.Parameters[0];
        IOperation? returnExpr = null;
        foreach (var op in lambda.Body.Operations)
        {
            if (op is IReturnOperation ret && ret.ReturnedValue is not null)
            {
                if (returnExpr is not null)
                {
                    return false;
                }

                returnExpr = ret.ReturnedValue;
            }
            else
            {
                return false;
            }
        }

        return returnExpr is not null && TryParsePredicateCondition(returnExpr, paramSymbol, predicate, ctx);
    }

    private static bool TryParsePredicateCondition(
        IOperation expr,
        IParameterSymbol paramSymbol,
        LinqMethodPredicate predicate,
        EvalContext ctx)
    {
        while (expr is IParenthesizedOperation paren)
        {
            expr = paren.Operand;
        }

        if (expr is IBinaryOperation { OperatorKind: BinaryOperatorKind.ConditionalAnd } andOp)
        {
            return TryParsePredicateCondition(andOp.LeftOperand, paramSymbol, predicate, ctx) &&
                   TryParsePredicateCondition(andOp.RightOperand, paramSymbol, predicate, ctx);
        }

        if (expr is IUnaryOperation { OperatorKind: UnaryOperatorKind.Not } notOp)
        {
            if (TryMatchMethodBoolProperty(notOp.Operand, paramSymbol, out var boolPropName))
            {
                return ApplyBoolPredicate(predicate, boolPropName, expectedValue: false);
            }

            return false;
        }

        if (TryMatchMethodBoolProperty(expr, paramSymbol, out var directBoolProp))
        {
            return ApplyBoolPredicate(predicate, directBoolProp, expectedValue: true);
        }

        if (expr is IBinaryOperation { OperatorKind: BinaryOperatorKind.Equals } eqOp)
        {
            if (TryMatchEqualityClause(eqOp.LeftOperand, eqOp.RightOperand, paramSymbol, predicate, ctx) ||
                TryMatchEqualityClause(eqOp.RightOperand, eqOp.LeftOperand, paramSymbol, predicate, ctx))
            {
                return true;
            }

            return false;
        }

        if (expr is IInvocationOperation inv &&
            string.Equals(inv.TargetMethod.Name, "Equals", StringComparison.Ordinal))
        {
            if (inv.Instance is not null && inv.Arguments.Length >= 1 &&
                IsMethodNameAccess(inv.Instance, paramSymbol) &&
                EvaluateExpression(inv.Arguments[0].Value, ctx) is StringVal sv1)
            {
                predicate.Name = sv1.Value;
                return true;
            }

            if (inv.TargetMethod.IsStatic && inv.Arguments.Length >= 2)
            {
                if (IsMethodNameAccess(inv.Arguments[0].Value, paramSymbol) &&
                    EvaluateExpression(inv.Arguments[1].Value, ctx) is StringVal sv2)
                {
                    predicate.Name = sv2.Value;
                    return true;
                }

                if (IsMethodNameAccess(inv.Arguments[1].Value, paramSymbol) &&
                    EvaluateExpression(inv.Arguments[0].Value, ctx) is StringVal sv3)
                {
                    predicate.Name = sv3.Value;
                    return true;
                }
            }
        }

        return false;
    }

    private static bool TryMatchEqualityClause(
        IOperation lhs,
        IOperation rhs,
        IParameterSymbol paramSymbol,
        LinqMethodPredicate predicate,
        EvalContext ctx)
    {
        while (lhs is IConversionOperation { IsImplicit: true } lc) lhs = lc.Operand;
        while (rhs is IConversionOperation { IsImplicit: true } rc) rhs = rc.Operand;

        if (IsMethodNameAccess(lhs, paramSymbol) && EvaluateExpression(rhs, ctx) is StringVal nameVal)
        {
            predicate.Name = nameVal.Value;
            return true;
        }

        if (IsMethodParametersLengthAccess(lhs, paramSymbol) && EvaluateExpression(rhs, ctx) is IntVal lenVal)
        {
            predicate.ParamCount = lenVal.Value;
            return true;
        }

        if (TryMatchMethodBoolProperty(lhs, paramSymbol, out var boolProp) && EvaluateExpression(rhs, ctx) is BoolVal bv)
        {
            return ApplyBoolPredicate(predicate, boolProp, bv.Value);
        }

        if (TryMatchIndexedParameterTypeAccess(lhs, paramSymbol, ctx, out var paramIdx) &&
            EvaluateExpression(rhs, ctx) is TypeVal { IsByRef: false } paramTypeVal)
        {
            predicate.ParamTypesByIndex ??= new Dictionary<int, ITypeSymbol>();
            predicate.ParamTypesByIndex[paramIdx] = paramTypeVal.Type;
            return true;
        }

        return false;
    }

    private static bool IsMethodNameAccess(IOperation op, IParameterSymbol paramSymbol) =>
        op is IPropertyReferenceOperation
        {
            Property.Name: "Name",
            Instance: IParameterReferenceOperation pRef
        } && SymbolEqualityComparer.Default.Equals(pRef.Parameter, paramSymbol);

    private static bool TryMatchMethodBoolProperty(IOperation op, IParameterSymbol paramSymbol, out string propertyName)
    {
        if (op is IPropertyReferenceOperation
            {
                Property.Name: "IsStatic" or "IsGenericMethod",
                Instance: IParameterReferenceOperation pRef
            } prop &&
            SymbolEqualityComparer.Default.Equals(pRef.Parameter, paramSymbol))
        {
            propertyName = prop.Property.Name;
            return true;
        }

        propertyName = string.Empty;
        return false;
    }

    private static bool ApplyBoolPredicate(LinqMethodPredicate predicate, string propName, bool expectedValue)
    {
        switch (propName)
        {
            case "IsStatic":
                predicate.IsStatic = expectedValue;
                return true;
            case "IsGenericMethod":
                predicate.IsGenericMethod = expectedValue;
                return true;
            default:
                return false;
        }
    }

    private static bool IsGetParametersCall(IOperation op, IParameterSymbol paramSymbol) =>
        op is IInvocationOperation
        {
            TargetMethod.Name: "GetParameters",
            Arguments.Length: 0,
            Instance: IParameterReferenceOperation pRef
        } && SymbolEqualityComparer.Default.Equals(pRef.Parameter, paramSymbol);

    private static bool IsMethodParametersLengthAccess(IOperation op, IParameterSymbol paramSymbol)
    {
        if (op is IPropertyReferenceOperation { Property.Name: "Length", Instance: { } arrInst } &&
            IsGetParametersCall(arrInst, paramSymbol))
        {
            return true;
        }

        if (op is IInvocationOperation
            {
                TargetMethod.Name: "Count",
                Arguments.Length: 1
            } countInv &&
            Il2CppSymbols.IsExactType(countInv.TargetMethod.ContainingType, "System.Linq", "Enumerable") &&
            IsGetParametersCall(countInv.Arguments[0].Value, paramSymbol))
        {
            return true;
        }

        return false;
    }

    private static bool TryMatchIndexedParameterTypeAccess(
        IOperation op,
        IParameterSymbol paramSymbol,
        EvalContext ctx,
        out int index)
    {
        index = -1;
        if (op is IPropertyReferenceOperation
            {
                Property.Name: "ParameterType",
                Instance: IArrayElementReferenceOperation { Indices.Length: 1 } elemRef
            } &&
            IsGetParametersCall(elemRef.ArrayReference, paramSymbol) &&
            EvaluateExpression(elemRef.Indices[0], ctx) is IntVal idxVal)
        {
            index = idxVal.Value;
            return true;
        }

        return false;
    }

    private static bool TryEvaluateOptionalTypeArrayArg(
        IOperation?[] orderedArgs,
        int index,
        EvalContext ctx,
        out ImmutableArray<PatchParamSpec> specs)
    {
        specs = default;
        if (index >= orderedArgs.Length || orderedArgs[index] is null)
        {
            return true;
        }

        var val = EvaluateExpression(orderedArgs[index]!, ctx);
        if (val is NullVal)
        {
            return true;
        }

        if (val is TypeArrayVal arr)
        {
            specs = arr.Elements;
            return true;
        }

        return false;
    }

    private static bool TryEvaluateOptionalGenericTypeArrayArg(
        IOperation?[] orderedArgs,
        int index,
        EvalContext ctx,
        out ImmutableArray<ITypeSymbol> types)
    {
        types = default;
        if (!TryEvaluateOptionalTypeArrayArg(orderedArgs, index, ctx, out var specs))
        {
            return false;
        }

        if (specs.IsDefault)
        {
            return true;
        }

        return TryUnwrapPlainTypes(specs, out types);
    }

    private static bool TryUnwrapPlainTypes(
        ImmutableArray<PatchParamSpec> specs,
        out ImmutableArray<ITypeSymbol> types)
    {
        var builder = ImmutableArray.CreateBuilder<ITypeSymbol>(specs.Length);
        foreach (var spec in specs)
        {
            if (spec.IsByRef)
            {
                types = default;
                return false;
            }

            builder.Add(spec.Type);
        }

        types = builder.MoveToImmutable();
        return true;
    }

    private static IOperation?[] OrderArgumentsByParameterOrdinal(IInvocationOperation invocation)
    {
        var ordered = new IOperation?[invocation.TargetMethod.Parameters.Length];
        foreach (var arg in invocation.Arguments)
        {
            if (arg.Parameter is not null &&
                arg.Parameter.Ordinal >= 0 &&
                arg.Parameter.Ordinal < ordered.Length)
            {
                ordered[arg.Parameter.Ordinal] = arg.Value;
            }
        }

        return ordered;
    }

    private static bool IsSystemTypeOrTypeInfo(INamedTypeSymbol? symbol)
    {
        return Il2CppSymbols.IsExactType(symbol, "System", "Type") ||
               Il2CppSymbols.IsExactType(symbol, "System.Reflection", "TypeInfo");
    }

    private static bool IsSystemTypeArray(ITypeSymbol? symbol)
    {
        return symbol is IArrayTypeSymbol { Rank: 1, ElementType: var elem } &&
               Il2CppSymbols.IsExactType(elem, "System", "Type");
    }

    internal static ITypeSymbol? ResolveTypeByMetadataString(Compilation compilation, string rawTypeName)
    {
        if (string.IsNullOrWhiteSpace(rawTypeName))
        {
            return null;
        }

        var bracketDepth = 0;
        var splitComma = -1;
        for (var i = 0; i < rawTypeName.Length; i++)
        {
            var ch = rawTypeName[i];
            if (ch == '[')
            {
                bracketDepth++;
            }
            else if (ch == ']')
            {
                bracketDepth--;
            }
            else if (ch == ',' && bracketDepth == 0)
            {
                splitComma = i;
                break;
            }
        }

        var typeExpr = (splitComma >= 0 ? rawTypeName.Substring(0, splitComma) : rawTypeName).Trim();
        string? asmHint = null;
        if (splitComma >= 0)
        {
            var afterComma = rawTypeName.Substring(splitComma + 1).Trim();
            var nextComma = afterComma.IndexOf(',');
            asmHint = (nextComma >= 0 ? afterComma.Substring(0, nextComma) : afterComma).Trim();
            if (asmHint.Length == 0)
            {
                asmHint = null;
            }
        }

        if (typeExpr.Length > 2 &&
            typeExpr.EndsWith("[]", StringComparison.Ordinal) &&
            !typeExpr.EndsWith("]]", StringComparison.Ordinal))
        {
            var elem = ResolveTypeByMetadataString(compilation, typeExpr.Substring(0, typeExpr.Length - 2));
            return elem is not null ? compilation.CreateArrayTypeSymbol(elem, rank: 1) : null;
        }

        return LookupNamedTypeInCompilation(compilation, typeExpr, asmHint);
    }

    private static INamedTypeSymbol? LookupNamedTypeInCompilation(
        Compilation compilation,
        string metadataName,
        string? assemblyHint)
    {
        if (!string.IsNullOrEmpty(assemblyHint))
        {
            if (string.Equals(compilation.AssemblyName, assemblyHint, StringComparison.OrdinalIgnoreCase))
            {
                var ownHit = compilation.Assembly.GetTypeByMetadataName(metadataName);
                if (ownHit is not null)
                {
                    return ownHit;
                }
            }

            foreach (var reference in compilation.References)
            {
                if (compilation.GetAssemblyOrModuleSymbol(reference) is IAssemblySymbol asmSymbol &&
                    string.Equals(asmSymbol.Name, assemblyHint, StringComparison.OrdinalIgnoreCase))
                {
                    var hintedHit = asmSymbol.GetTypeByMetadataName(metadataName);
                    if (hintedHit is not null)
                    {
                        return hintedHit;
                    }
                }
            }
        }

        var direct = compilation.GetTypeByMetadataName(metadataName);
        if (direct is not null)
        {
            return direct;
        }

        var own = compilation.Assembly.GetTypeByMetadataName(metadataName);
        if (own is not null)
        {
            return own;
        }

        foreach (var reference in compilation.References)
        {
            if (compilation.GetAssemblyOrModuleSymbol(reference) is IAssemblySymbol asmSymbol)
            {
                var candidate = asmSymbol.GetTypeByMetadataName(metadataName);
                if (candidate is not null)
                {
                    return candidate;
                }
            }
        }

        return null;
    }

    private readonly struct MethodResolution
    {
        public MethodResolution(
            IMethodSymbol? method,
            INamedTypeSymbol? effectiveContainingType,
            ImmutableArray<ITypeSymbol> unconstructedGenericMethodArgs,
            bool isFromPrivateProbe)
        {
            Method = method;
            EffectiveContainingType = effectiveContainingType;
            UnconstructedGenericMethodArgs = unconstructedGenericMethodArgs;
            IsFromPrivateProbe = isFromPrivateProbe;
        }

        public IMethodSymbol? Method { get; }
        public INamedTypeSymbol? EffectiveContainingType { get; }
        public ImmutableArray<ITypeSymbol> UnconstructedGenericMethodArgs { get; }
        public bool IsFromPrivateProbe { get; }
    }

    internal static bool TryGetOperationForMethodSymbol(
        Compilation compilation,
        IMethodSymbol method,
        out ImmutableArray<IOperation> blocks)
    {
        blocks = default;
        var original = method.OriginalDefinition;
        foreach (var syntaxRef in original.DeclaringSyntaxReferences)
        {
            var syntax = syntaxRef.GetSyntax();
            if (!compilation.SyntaxTrees.Contains(syntax.SyntaxTree))
            {
                continue;
            }

            var semanticModel = compilation.GetSemanticModel(syntax.SyntaxTree);
            var op = semanticModel.GetOperation(syntax);
            if (op is IMethodBodyOperation methodBody)
            {
                var b = methodBody.BlockBody ?? methodBody.ExpressionBody;
                if (b is not null)
                {
                    blocks = ImmutableArray.Create<IOperation>(b);
                    return true;
                }
            }
            else if (op is IBlockOperation blockOp)
            {
                blocks = ImmutableArray.Create<IOperation>(blockOp);
                return true;
            }
        }

        return false;
    }

    private static AttributeData? FindAttributeOnTypeHierarchy(INamedTypeSymbol type, INamedTypeSymbol attrType)
    {
        for (var cur = type; cur is not null; cur = cur.BaseType)
        {
            foreach (var attr in cur.GetAttributes())
            {
                if (attr.AttributeClass is not null &&
                    (SymbolEqualityComparer.Default.Equals(attr.AttributeClass, attrType) ||
                     SymbolEqualityComparer.Default.Equals(attr.AttributeClass.OriginalDefinition, attrType.OriginalDefinition)))
                {
                    return attr;
                }
            }
        }

        return null;
    }

    private static EvalVal EvaluateAttributeProperty(AttributeData attr, string propertyName)
    {
        foreach (var named in attr.NamedArguments)
        {
            if (string.Equals(named.Key, propertyName, StringComparison.Ordinal))
            {
                return ConvertTypedConstant(named.Value);
            }
        }

        if (attr.AttributeConstructor is { } ctor)
        {
            for (var i = 0; i < ctor.Parameters.Length && i < attr.ConstructorArguments.Length; i++)
            {
                if (string.Equals(ctor.Parameters[i].Name, propertyName, StringComparison.OrdinalIgnoreCase))
                {
                    return ConvertTypedConstant(attr.ConstructorArguments[i]);
                }
            }
        }

        return DynamicVal.Instance;
    }

    private static EvalVal ConvertTypedConstant(TypedConstant tc)
    {
        if (tc.IsNull)
        {
            return NullVal.Instance;
        }

        if (tc.Kind == TypedConstantKind.Type && tc.Value is ITypeSymbol ts)
        {
            return new TypeVal(ts);
        }

        if (tc.Kind == TypedConstantKind.Primitive)
        {
            return tc.Value switch
            {
                string s => new StringVal(s),
                int i => new IntVal(i),
                bool b => new BoolVal(b),
                _ => DynamicVal.Instance,
            };
        }

        if (tc.Kind == TypedConstantKind.Array)
        {
            var builder = ImmutableArray.CreateBuilder<PatchParamSpec>(tc.Values.Length);
            foreach (var elem in tc.Values)
            {
                if (elem.Kind == TypedConstantKind.Type && elem.Value is ITypeSymbol elemType)
                {
                    builder.Add(new PatchParamSpec(elemType, isByRef: false));
                }
                else
                {
                    return DynamicVal.Instance;
                }
            }

            return new TypeArrayVal(builder.MoveToImmutable());
        }

        return DynamicVal.Instance;
    }

    private static IMethodSymbol? FindConcreteOverridePropertyGetter(INamedTypeSymbol concreteType, IPropertySymbol baseProp)
    {
        for (var cur = concreteType; cur is not null; cur = cur.BaseType)
        {
            foreach (var m in cur.GetMembers(baseProp.Name))
            {
                if (m is IPropertySymbol p && p.GetMethod is not null && !p.IsAbstract)
                {
                    return p.GetMethod;
                }
            }
        }

        return null;
    }

    private static MethodResolution ResolveQueryToMethodSymbol(
        Compilation compilation,
        Lazy<CSharpCompilation> lazyPrivateProbe,
        PatchTargetQuery query)
    {
        var curType = query.TargetType.IsUnboundGenericType
            ? query.TargetType.OriginalDefinition
            : query.TargetType;

        var depth = 0;
        while (curType is not null && curType.TypeKind != TypeKind.Error && depth++ < 24)
        {
            var isGeneratedWrapper = Il2CppSymbols.IsIl2CppGeneratedWrapper(curType, compilation, lazyPrivateProbe.Value);
            var matched = MatchMemberOnSingleType(curType, query, isGeneratedWrapper);
            if (matched is not null)
            {
                if (!query.GenericMethodArguments.IsDefault &&
                    matched.IsGenericMethod &&
                    matched.Arity == query.GenericMethodArguments.Length)
                {
                    matched = matched.Construct(query.GenericMethodArguments.ToArray());
                }

                return new MethodResolution(matched, curType, default, isFromPrivateProbe: false);
            }

            if (!SymbolEqualityComparer.Default.Equals(curType.ContainingAssembly, compilation.Assembly))
            {
                var privateTypeDef = Il2CppSymbols.ResolveTypeWithPrivateMembers(compilation, lazyPrivateProbe.Value, curType);
                if (!SymbolEqualityComparer.Default.Equals(privateTypeDef, curType.OriginalDefinition))
                {
                    // Match against unconstructed privateTypeDef to avoid cross-compilation TypeSymbol.Construct exceptions
                    var privateMatched = MatchMemberOnSingleType(privateTypeDef, query, isGeneratedWrapper);
                    if (privateMatched is not null)
                    {
                        return new MethodResolution(
                            privateMatched,
                            curType,
                            query.GenericMethodArguments,
                            isFromPrivateProbe: true);
                    }
                }
            }

            if (query.IsDeclaredOnly ||
                (query.ConstantBindingFlags is int bf && (bf & BindingFlagsDeclaredOnly) != 0) ||
                query.Kind is PatchMemberKind.Constructor
                or PatchMemberKind.StaticConstructor
                or PatchMemberKind.ByNativeName)
            {
                break;
            }

            curType = curType.BaseType;
        }

        return default;
    }

    private static IMethodSymbol? MatchMemberOnSingleType(
        INamedTypeSymbol type,
        PatchTargetQuery query,
        bool isGeneratedWrapper)
    {
        switch (query.Kind)
        {
            case PatchMemberKind.PropertyGetter:
            {
                var prop = FindPropertyOnType(type, query.MemberName);
                if (prop?.GetMethod is not null)
                {
                    return prop.GetMethod;
                }

                var fallback = FindCandidateMethods(type, "get_" + query.MemberName);
                return fallback.Count == 1 && fallback[0].Parameters.Length == 0 ? fallback[0] : null;
            }

            case PatchMemberKind.PropertySetter:
            {
                var prop = FindPropertyOnType(type, query.MemberName);
                if (prop?.SetMethod is not null)
                {
                    return prop.SetMethod;
                }

                var fallback = FindCandidateMethods(type, "set_" + query.MemberName);
                return fallback.Count == 1 && fallback[0].Parameters.Length == 1 ? fallback[0] : null;
            }

            case PatchMemberKind.Constructor:
                return SelectOverload(type.InstanceConstructors, query.ExplicitParameterTypes, expectedGenericArity: 0, constantBindingFlags: null, isGeneratedWrapper);

            case PatchMemberKind.StaticConstructor:
                return type.StaticConstructors.Length > 0 ? type.StaticConstructors[0] : null;

            case PatchMemberKind.ByNativeName:
                return FindMethodByNativeName(type, query.MemberName);

            default:
            {
                var candidates = FindCandidateMethods(type, query.MemberName);
                int? expectedGenArity = !query.GenericMethodArguments.IsDefault
                    ? query.GenericMethodArguments.Length
                    : query.ExplicitGenericArity;
                return SelectOverload(candidates, query.ExplicitParameterTypes, expectedGenArity, query.ConstantBindingFlags, isGeneratedWrapper);
            }
        }
    }

    private static IPropertySymbol? FindPropertyOnType(INamedTypeSymbol type, string requestedName)
    {
        foreach (var member in type.GetMembers())
        {
            if (member is not IPropertySymbol prop)
            {
                continue;
            }

            if (string.Equals(prop.Name, requestedName, StringComparison.Ordinal) ||
                string.Equals(prop.MetadataName, requestedName, StringComparison.Ordinal))
            {
                return prop;
            }

            foreach (var explicitImpl in prop.ExplicitInterfaceImplementations)
            {
                var qualified = FormatExplicitInterfaceMemberName(explicitImpl.ContainingType, explicitImpl.Name);
                if (string.Equals(qualified, requestedName, StringComparison.Ordinal))
                {
                    return prop;
                }
            }
        }

        if (requestedName.IndexOf('.') < 0)
        {
            var suffix = "." + requestedName;
            IPropertySymbol? singleExplicit = null;
            foreach (var member in type.GetMembers())
            {
                if (member is not IPropertySymbol prop)
                {
                    continue;
                }

                var matchesSuffix = prop.Name.EndsWith(suffix, StringComparison.Ordinal) ||
                                    prop.ExplicitInterfaceImplementations.Any(e => string.Equals(e.Name, requestedName, StringComparison.Ordinal));
                if (matchesSuffix)
                {
                    if (singleExplicit is not null)
                    {
                        return null;
                    }

                    singleExplicit = prop;
                }
            }

            return singleExplicit;
        }

        return null;
    }

    private static List<IMethodSymbol> FindCandidateMethods(INamedTypeSymbol type, string requestedName)
    {
        var results = new List<IMethodSymbol>();
        foreach (var member in type.GetMembers())
        {
            if (member is not IMethodSymbol method ||
                method.MethodKind is MethodKind.Constructor or MethodKind.StaticConstructor or MethodKind.Destructor)
            {
                continue;
            }

            if (string.Equals(method.Name, requestedName, StringComparison.Ordinal) ||
                string.Equals(method.MetadataName, requestedName, StringComparison.Ordinal))
            {
                results.Add(method);
                continue;
            }

            foreach (var explicitImpl in method.ExplicitInterfaceImplementations)
            {
                var qualified = FormatExplicitInterfaceMemberName(explicitImpl.ContainingType, explicitImpl.Name);
                if (string.Equals(qualified, requestedName, StringComparison.Ordinal))
                {
                    results.Add(method);
                    break;
                }
            }
        }

        if (results.Count == 0 && requestedName.IndexOf('.') < 0)
        {
            var suffix = "." + requestedName;
            foreach (var member in type.GetMembers())
            {
                if (member is not IMethodSymbol method ||
                    method.MethodKind is MethodKind.Constructor or MethodKind.StaticConstructor or MethodKind.Destructor)
                {
                    continue;
                }

                if (method.Name.EndsWith(suffix, StringComparison.Ordinal) ||
                    method.ExplicitInterfaceImplementations.Any(e => string.Equals(e.Name, requestedName, StringComparison.Ordinal)))
                {
                    results.Add(method);
                }
            }
        }

        return results;
    }

    private static IMethodSymbol? FindMethodByNativeName(INamedTypeSymbol type, string nativeName)
    {
        var sanitized = SanitizeNativeCompilerName(nativeName);
        IMethodSymbol? sanitizedMatch = null;

        foreach (var member in type.GetMembers())
        {
            if (member is not IMethodSymbol method ||
                method.MethodKind is MethodKind.Constructor or MethodKind.StaticConstructor or MethodKind.Destructor)
            {
                continue;
            }

            if (string.Equals(method.Name, nativeName, StringComparison.Ordinal))
            {
                return method;
            }

            if (sanitizedMatch is null && string.Equals(method.Name, sanitized, StringComparison.Ordinal))
            {
                sanitizedMatch = method;
            }

            foreach (var attr in method.OriginalDefinition.GetAttributes())
            {
                if (Il2CppSymbols.IsExactType(attr.AttributeClass, "Il2CppInterop.Common.Attributes", "ObfuscatedNameAttribute") &&
                    attr.ConstructorArguments.Length >= 1 &&
                    attr.ConstructorArguments[0].Value is string obf &&
                    string.Equals(obf, nativeName, StringComparison.Ordinal))
                {
                    return method;
                }
            }
        }

        return sanitizedMatch;
    }

    private static string SanitizeNativeCompilerName(string nativeName)
    {
        var chars = nativeName.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            if (chars[i] is '<' or '>' or '|')
            {
                chars[i] = '_';
            }
        }

        return new string(chars);
    }

    private static string FormatExplicitInterfaceMemberName(INamedTypeSymbol ifaceType, string memberName)
    {
        var ns = ifaceType.ContainingNamespace;
        var typePrefix = ns is null || ns.IsGlobalNamespace
            ? ifaceType.Name
            : ns.ToDisplayString() + "." + ifaceType.Name;
        return typePrefix + "." + memberName;
    }

    private static IMethodSymbol? SelectOverload(
        IReadOnlyList<IMethodSymbol> candidates,
        ImmutableArray<PatchParamSpec> explicitParameters,
        int? expectedGenericArity,
        int? constantBindingFlags,
        bool isGeneratedWrapper)
    {
        if (candidates.Count == 0)
        {
            return null;
        }

        var filtered = new List<IMethodSymbol>(candidates.Count);
        foreach (var candidate in candidates)
        {
            if (expectedGenericArity.HasValue && candidate.Arity != expectedGenericArity.Value)
            {
                continue;
            }

            if (constantBindingFlags.HasValue)
            {
                var hasInstance = (constantBindingFlags.Value & BindingFlagsInstance) != 0;
                var hasStatic = (constantBindingFlags.Value & BindingFlagsStatic) != 0;
                if (hasStatic && !hasInstance && !candidate.IsStatic)
                {
                    continue;
                }

                if (hasInstance && !hasStatic && candidate.IsStatic)
                {
                    continue;
                }
            }

            filtered.Add(candidate);
        }

        if (filtered.Count == 0)
        {
            return null;
        }

        if (!explicitParameters.IsDefault)
        {
            foreach (var candidate in filtered)
            {
                if (ParameterListMatches(candidate.Parameters, explicitParameters))
                {
                    return candidate;
                }
            }

            return null;
        }

        if (filtered.Count == 1)
        {
            return filtered[0];
        }

        var nonSynthetic = new List<IMethodSymbol>(filtered.Count);
        foreach (var candidate in filtered)
        {
            if (!(isGeneratedWrapper && TryGetNonZeroOverloadResolutionPriority(candidate, out _)))
            {
                nonSynthetic.Add(candidate);
            }
        }

        if (nonSynthetic.Count == 1)
        {
            return nonSynthetic[0];
        }

        var pool = nonSynthetic.Count > 0 ? nonSynthetic : filtered;
        if (pool[0].MethodKind == MethodKind.Constructor && pool.Count > 1)
        {
            var nonPtr = new List<IMethodSymbol>(pool.Count);
            foreach (var ctor in pool)
            {
                if (!(ctor.Parameters.Length == 1 && ctor.Parameters[0].Type.SpecialType == SpecialType.System_IntPtr))
                {
                    nonPtr.Add(ctor);
                }
            }

            if (nonPtr.Count == 1)
            {
                return nonPtr[0];
            }
        }

        // Ambiguous overload without explicit Type[] filter: do not guess
        return null;
    }

    private static bool ParameterListMatches(
        ImmutableArray<IParameterSymbol> candidateParams,
        ImmutableArray<PatchParamSpec> queriedParams)
    {
        if (candidateParams.Length != queriedParams.Length)
        {
            return false;
        }

        for (var i = 0; i < candidateParams.Length; i++)
        {
            var candParam = candidateParams[i];
            var queryParam = queriedParams[i];

            var candIsByRef = candParam.RefKind != RefKind.None;
            if (candIsByRef != queryParam.IsByRef)
            {
                return false;
            }

            if (candParam.Type.TypeKind == TypeKind.TypeParameter)
            {
                continue;
            }

            if (!TypesEquivalentForOverload(candParam.Type, queryParam.Type))
            {
                return false;
            }
        }

        return true;
    }

    private static bool TypesEquivalentForOverload(ITypeSymbol a, ITypeSymbol b)
    {
        if (SymbolEqualityComparer.Default.Equals(a, b))
        {
            return true;
        }

        if (a.TypeKind == TypeKind.TypeParameter || b.TypeKind == TypeKind.TypeParameter)
        {
            return true;
        }

        if (a is IArrayTypeSymbol arrA && b is IArrayTypeSymbol arrB)
        {
            return arrA.Rank == arrB.Rank && TypesEquivalentForOverload(arrA.ElementType, arrB.ElementType);
        }

        if (a is IPointerTypeSymbol ptrA && b is IPointerTypeSymbol ptrB)
        {
            return TypesEquivalentForOverload(ptrA.PointedAtType, ptrB.PointedAtType);
        }

        if (a is INamedTypeSymbol namedA && b is INamedTypeSymbol namedB)
        {
            if (!string.Equals(namedA.MetadataName, namedB.MetadataName, StringComparison.Ordinal) ||
                !string.Equals(
                    namedA.ContainingNamespace?.ToDisplayString() ?? string.Empty,
                    namedB.ContainingNamespace?.ToDisplayString() ?? string.Empty,
                    StringComparison.Ordinal))
            {
                return false;
            }

            if (namedA.Arity != namedB.Arity)
            {
                return false;
            }

            for (var i = 0; i < namedA.Arity; i++)
            {
                if (!TypesEquivalentForOverload(namedA.TypeArguments[i], namedB.TypeArguments[i]))
                {
                    return false;
                }
            }

            return true;
        }

        return false;
    }

    internal static bool TryGetNonZeroOverloadResolutionPriority(ISymbol symbol, out int priority)
    {
        foreach (var attr in symbol.OriginalDefinition.GetAttributes())
        {
            if (Il2CppSymbols.IsExactType(
                    attr.AttributeClass,
                    "System.Runtime.CompilerServices",
                    "OverloadResolutionPriorityAttribute") &&
                attr.ConstructorArguments.Length >= 1 &&
                attr.ConstructorArguments[0].Value is int value &&
                value != 0)
            {
                priority = value;
                return true;
            }
        }

        priority = 0;
        return false;
    }

    internal static bool TryGetSyntheticOverloadResolutionPriority(
        INamedTypeSymbol? declaringType,
        ISymbol member,
        Compilation compilation,
        CSharpCompilation? privateMetadataProbe,
        out int priority)
    {
        if (TryGetNonZeroOverloadResolutionPriority(member, out priority) &&
            Il2CppSymbols.IsIl2CppGeneratedWrapper(declaringType, compilation, privateMetadataProbe))
        {
            return true;
        }

        priority = 0;
        return false;
    }
}
