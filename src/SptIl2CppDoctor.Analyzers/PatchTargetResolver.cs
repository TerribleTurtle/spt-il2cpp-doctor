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
        int? constantBindingFlags = null)
    {
        TargetType = targetType;
        TargetMethod = targetMethod;
        ProviderLocation = providerLocation;
        UnconstructedGenericMethodArgs = unconstructedGenericMethodArgs;
        IsFromPrivateProbe = isFromPrivateProbe;
        QueriedType = queriedType ?? targetType;
        NormalizedToDeclaredMember = normalizedToDeclaredMember;
        ConstantBindingFlags = constantBindingFlags;
    }

    public INamedTypeSymbol? TargetType { get; }
    public IMethodSymbol? TargetMethod { get; }
    public Location ProviderLocation { get; }
    public ImmutableArray<ITypeSymbol> UnconstructedGenericMethodArgs { get; }
    public bool IsFromPrivateProbe { get; }
    public INamedTypeSymbol? QueriedType { get; }
    public bool NormalizedToDeclaredMember { get; }
    public int? ConstantBindingFlags { get; }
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
        public PropertyVal(INamedTypeSymbol declaringType, string propertyName)
        {
            DeclaringType = declaringType;
            PropertyName = propertyName;
        }

        public INamedTypeSymbol DeclaringType { get; }
        public string PropertyName { get; }
    }

    private sealed class QueryVal : EvalVal
    {
        public QueryVal(PatchTargetQuery query) => Query = query;
        public PatchTargetQuery Query { get; }
    }

    private sealed class EvalContext
    {
        public EvalContext(
            Compilation compilation,
            ConcurrentDictionary<IMethodSymbol, ImmutableArray<IOperation>> sameClassMethods,
            ConcurrentDictionary<ISymbol, IOperation> sameClassInitializers,
            Dictionary<IParameterSymbol, EvalVal>? callArguments,
            int depth)
        {
            Compilation = compilation;
            SameClassMethods = sameClassMethods;
            SameClassInitializers = sameClassInitializers;
            CallArguments = callArguments;
            Depth = depth;
        }

        public Compilation Compilation { get; }
        public ConcurrentDictionary<IMethodSymbol, ImmutableArray<IOperation>> SameClassMethods { get; }
        public ConcurrentDictionary<ISymbol, IOperation> SameClassInitializers { get; }
        public Dictionary<IParameterSymbol, EvalVal>? CallArguments { get; }
        public Dictionary<ILocalSymbol, EvalVal> Locals { get; } = new(SymbolEqualityComparer.Default);
        public EvalVal? ConditionalInstance { get; set; }
        public int Depth { get; }
    }

    public static ResolvedPatchTarget ResolveFromMethodBody(
        Compilation compilation,
        Lazy<CSharpCompilation> lazyPrivateProbe,
        IMethodSymbol providerMethod,
        ImmutableArray<IOperation> operationBlocks,
        ConcurrentDictionary<IMethodSymbol, ImmutableArray<IOperation>> sameClassMethods,
        ConcurrentDictionary<ISymbol, IOperation> sameClassInitializers)
    {
        var location = Il2CppSymbols.GetPrimaryLocation(providerMethod);
        var eval = EvaluateMethodBlocks(
            compilation,
            operationBlocks,
            sameClassMethods,
            sameClassInitializers,
            callArguments: null,
            depth: 0);

        PatchTargetQuery? query = eval switch
        {
            QueryVal qv => qv.Query,
            PropertyVal pv => new PatchTargetQuery(pv.DeclaringType, PatchMemberKind.PropertyGetter, pv.PropertyName),
            _ => null,
        };

        if (query is null)
        {
            return new ResolvedPatchTarget(targetType: null, targetMethod: null, location);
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
        int depth)
    {
        if (operationBlocks.IsDefaultOrEmpty)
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

        var ctx = new EvalContext(compilation, sameClassMethods, sameClassInitializers, callArguments, depth);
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

                default:
                    // Branches, loops, switches, or exception handlers make target selection runtime-dependent
                    return false;
            }
        }

        return true;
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
                return typeOfOp.TypeOperand.TypeKind == TypeKind.Error
                    ? DynamicVal.Instance
                    : new TypeVal(typeOfOp.TypeOperand);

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
                ctx.Depth + 1);
            return EvaluateExpression(initValueOp, nestedCtx);
        }

        return DynamicVal.Instance;
    }

    private static EvalVal EvaluatePropertyReference(IPropertyReferenceOperation propRef, EvalContext ctx)
    {
        var prop = propRef.Property;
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
                    return new QueryVal(new PatchTargetQuery(pv.DeclaringType, PatchMemberKind.PropertyGetter, pv.PropertyName));
                }

                if (string.Equals(prop.Name, "SetMethod", StringComparison.Ordinal))
                {
                    return new QueryVal(new PatchTargetQuery(pv.DeclaringType, PatchMemberKind.PropertySetter, pv.PropertyName));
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

        // 1. Array.Empty<Type>()
        if (string.Equals(target.Name, "Empty", StringComparison.Ordinal) &&
            Il2CppSymbols.IsExactType(target.ContainingType, "System", "Array"))
        {
            return new TypeArrayVal(ImmutableArray<PatchParamSpec>.Empty);
        }

        // 2. System.Type / System.Reflection.TypeInfo static or instance methods
        if (IsSystemTypeOrTypeInfo(target.ContainingType))
        {
            if (target.IsStatic)
            {
                if (string.Equals(target.Name, "GetType", StringComparison.Ordinal) &&
                    orderedArgs.Length >= 1 &&
                    orderedArgs[0] is not null &&
                    EvaluateExpression(orderedArgs[0]!, ctx) is StringVal typeNameVal &&
                    ResolveTypeByMetadataString(ctx.Compilation, typeNameVal.Value) is { } resolvedStaticType)
                {
                    return new TypeVal(resolvedStaticType);
                }

                return DynamicVal.Instance;
            }

            if (invocation.Instance is null ||
                EvaluateExpression(invocation.Instance, ctx) is not TypeVal recvTv)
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
                return new QueryVal(new PatchTargetQuery(propVal.DeclaringType, PatchMemberKind.PropertyGetter, propVal.PropertyName));
            }

            if (string.Equals(target.Name, "GetSetMethod", StringComparison.Ordinal))
            {
                return new QueryVal(new PatchTargetQuery(propVal.DeclaringType, PatchMemberKind.PropertySetter, propVal.PropertyName));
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
            if (memberOp is not null && EvaluateExpression(memberOp, ctx) is QueryVal declaredQv)
            {
                return new QueryVal(declaredQv.Query.WithNormalizedToDeclaredMember());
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

        // 7. Bounded same-class helper method call (depth < 2)
        if (ctx.Depth < MaxHelperCallDepth &&
            !target.IsGenericMethod &&
            ctx.SameClassMethods.TryGetValue(target.OriginalDefinition, out var helperBlocks))
        {
            var helperArgs = new Dictionary<IParameterSymbol, EvalVal>(SymbolEqualityComparer.Default);
            for (var i = 0; i < target.Parameters.Length; i++)
            {
                var argOp = i < orderedArgs.Length ? orderedArgs[i] : null;
                var val = argOp is not null ? EvaluateExpression(argOp, ctx) : DynamicVal.Instance;
                if (val is DynamicVal)
                {
                    return DynamicVal.Instance;
                }

                helperArgs[target.Parameters[i]] = val;
            }

            return EvaluateMethodBlocks(
                ctx.Compilation,
                helperBlocks,
                ctx.SameClassMethods,
                ctx.SameClassInitializers,
                helperArgs,
                ctx.Depth + 1);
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
                    recvTv.Type is not INamedTypeSymbol { IsGenericType: true } genericType ||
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
                    else if (IsSystemTypeArray(pType))
                    {
                        var arrEval = EvaluateExpression(argOp, ctx);
                        if (arrEval is not (TypeArrayVal or NullVal))
                        {
                            return DynamicVal.Instance;
                        }
                    }
                }

                return !string.IsNullOrEmpty(propName)
                    ? new PropertyVal(namedRecv, propName!)
                    : DynamicVal.Instance;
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
                EvaluateExpression(orderedArgs[0]!, ctx) is StringVal sv &&
                ResolveTypeByMetadataString(ctx.Compilation, sv.Value) is { } resolved)
            {
                return new TypeVal(resolved);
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
                return DynamicVal.Instance;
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

        if (orderedArgs.Length == 0 ||
            orderedArgs[0] is null ||
            EvaluateExpression(orderedArgs[0]!, ctx) is not TypeVal { IsByRef: false, Type: INamedTypeSymbol targetType })
        {
            return DynamicVal.Instance;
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
                return orderedArgs.Length >= 2 &&
                       orderedArgs[1] is not null &&
                       EvaluateExpression(orderedArgs[1]!, ctx) is StringVal propName
                    ? new PropertyVal(targetType, propName.Value)
                    : DynamicVal.Instance;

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

                return new QueryVal(new PatchTargetQuery(
                    targetType,
                    isStaticCtor ? PatchMemberKind.StaticConstructor : PatchMemberKind.Constructor,
                    isStaticCtor ? ".cctor" : ".ctor",
                    cParams));
            }

            default:
                return DynamicVal.Instance;
        }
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
            var matched = MatchMemberOnSingleType(curType, query);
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
                    var privateMatched = MatchMemberOnSingleType(privateTypeDef, query);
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

    private static IMethodSymbol? MatchMemberOnSingleType(INamedTypeSymbol type, PatchTargetQuery query)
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
                return SelectOverload(type.InstanceConstructors, query.ExplicitParameterTypes, expectedGenericArity: 0, constantBindingFlags: null);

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
                return SelectOverload(candidates, query.ExplicitParameterTypes, expectedGenArity, query.ConstantBindingFlags);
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
        int? constantBindingFlags)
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
            if (!HasNegativeOverloadResolutionPriority(candidate))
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

    internal static bool HasNegativeOverloadResolutionPriority(IMethodSymbol method)
    {
        foreach (var attr in method.OriginalDefinition.GetAttributes())
        {
            if (Il2CppSymbols.IsExactType(
                    attr.AttributeClass,
                    "System.Runtime.CompilerServices",
                    "OverloadResolutionPriorityAttribute") &&
                attr.ConstructorArguments.Length >= 1 &&
                attr.ConstructorArguments[0].Value is int priority &&
                priority < 0)
            {
                return true;
            }
        }

        return false;
    }
}
