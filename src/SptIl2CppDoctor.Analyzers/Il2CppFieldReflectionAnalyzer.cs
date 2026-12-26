using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace SptIl2CppDoctor.Analyzers;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class Il2CppFieldReflectionAnalyzer : DiagnosticAnalyzer
{
    private const int MaxLocalResolutionDepth = 4;
    private const int MaxBaseWalkDepth = 32;

    private const int BindingFlagsIgnoreCase = 1;
    private const int BindingFlagsDeclaredOnly = 2;
    private const int BindingFlagsInstance = 4;
    private const int BindingFlagsStatic = 8;
    private const int BindingFlagsPublic = 16;
    private const int BindingFlagsNonPublic = 32;

    private readonly struct FieldLookupQuery
    {
        public FieldLookupQuery(
            ITypeSymbol targetType,
            string? fieldName,
            int? constantBindingFlags,
            bool isDeclaredOnly,
            bool isBulkLookup,
            bool isStaticOnlyLookup,
            bool isPublicOnlyDefault,
            string apiDisplayName)
        {
            TargetType = targetType;
            FieldName = fieldName;
            ConstantBindingFlags = constantBindingFlags;
            IsDeclaredOnly = isDeclaredOnly;
            IsBulkLookup = isBulkLookup;
            IsStaticOnlyLookup = isStaticOnlyLookup;
            IsPublicOnlyDefault = isPublicOnlyDefault;
            ApiDisplayName = apiDisplayName;
        }

        public ITypeSymbol TargetType { get; }
        public string? FieldName { get; }
        public int? ConstantBindingFlags { get; }
        public bool IsDeclaredOnly { get; }
        public bool IsBulkLookup { get; }
        public bool IsStaticOnlyLookup { get; }
        public bool IsPublicOnlyDefault { get; }
        public string ApiDisplayName { get; }
    }

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(DiagnosticDescriptors.Sptil021ClrFieldReflectionOnIl2CppWrapper);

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

            var deferOverlapping = CoexistencePolicy.ShouldDeferOverlappingRules(compilationContext);
            var lazyPrivateProbe = new Lazy<CSharpCompilation>(
                () => Il2CppSymbols.CreatePrivateMetadataProbe(compilation),
                LazyThreadSafetyMode.ExecutionAndPublication);

            compilationContext.RegisterOperationAction(
                opContext => AnalyzeInvocation(opContext, compilation, lazyPrivateProbe, deferOverlapping),
                OperationKind.Invocation);
        });
    }

    private static void AnalyzeInvocation(
        OperationAnalysisContext context,
        Compilation compilation,
        Lazy<CSharpCompilation> lazyPrivateProbe,
        bool deferOverlapping)
    {
        var invocation = (IInvocationOperation)context.Operation;
        if (!TryExtractFieldLookupQuery(invocation, compilation, deferOverlapping, out var query))
        {
            return;
        }

        // Guard: concrete class only — skips TypeParameter (e.g. PrefabWiring.cs:32), Interface, Struct, Enum, Error, Array, dynamic.
        if (query.TargetType is not INamedTypeSymbol namedType ||
            namedType.TypeKind != TypeKind.Class ||
            namedType.IsValueType)
        {
            return;
        }

        var originalType = namedType.OriginalDefinition;

        // Guard: skip Il2CppObjectBase itself (hand-written runtime base class, not an interop-generated game wrapper).
        if (Il2CppSymbols.IsExactType(originalType, "Il2CppInterop.Runtime.InteropTypes", "Il2CppObjectBase"))
        {
            return;
        }

        // Guard: target must inherit Il2CppObjectBase.
        if (!Il2CppSymbols.InheritsFrom(namedType, "Il2CppInterop.Runtime.InteropTypes", "Il2CppObjectBase"))
        {
            return;
        }

        var isGeneratedWrapper = Il2CppSymbols.IsIl2CppGeneratedWrapper(namedType, compilation, lazyPrivateProbe.Value);
        if (!isGeneratedWrapper)
        {
            // Managed injected subclass of an IL2CPP wrapper: walk base generated wrappers for inherited native properties
            // when a named, non-DeclaredOnly field lookup finds no real CLR field.
            if (query.IsBulkLookup ||
                string.IsNullOrEmpty(query.FieldName) ||
                query.IsDeclaredOnly ||
                (query.ConstantBindingFlags is int declaredFlags && (declaredFlags & BindingFlagsDeclaredOnly) != 0) ||
                Il2CppSymbols.IsIl2CppGeneratedFieldName(query.FieldName!) ||
                HasRealClrField(namedType, query.FieldName!, query, compilation, lazyPrivateProbe))
            {
                return;
            }

            if (TryFindInheritedGeneratedWrapperProperty(namedType, query.FieldName!, query, compilation, lazyPrivateProbe, out var declaringWrapper))
            {
                var subDisplay = namedType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
                var baseDisplay = declaringWrapper.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
                var inheritedMsg =
                    $"Call to '{query.ApiDisplayName}' looks up CLR field '{query.FieldName}' on managed IL2CPP subclass '{subDisplay}', " +
                    $"but '{query.FieldName}' is an inherited generated IL2CPP property on '{baseDisplay}' rather than a CLR field, so field reflection returns null — " +
                    "access the generated property directly or use AccessTools.Property / Type.GetProperty";

                context.ReportDiagnostic(
                    Diagnostic.Create(
                        DiagnosticDescriptors.Sptil021ClrFieldReflectionOnIl2CppWrapper,
                        invocation.Syntax.GetLocation(),
                        inheritedMsg));
            }

            return;
        }

        // Guard: Static | NonPublic without Instance | Public on GetFields(...) (or dynamic-name GetField)
        // targets private static Native*Ptr_* interop pointer fields rather than game fields.
        if ((query.IsBulkLookup || query.FieldName is null) &&
            query.ConstantBindingFlags is int flags &&
            IsStaticNonPublicOnlyFlags(flags))
        {
            return;
        }

        if (query.FieldName is { Length: > 0 } fieldName)
        {
            // Guard: Native*InfoPtr_*/NativeFieldOffset_*/NativeDirectCallPtr_*/NativeClassPtr exist as real
            // private static CLR fields in full interop DLLs (even when stripped from GameLibs ref stubs).
            if (Il2CppSymbols.IsIl2CppGeneratedFieldName(fieldName))
            {
                return;
            }

            // Guard: skip real existing CLR fields on the wrapper (e.g. const literals) via privateMetadataProbe.
            if (HasRealClrField(namedType, fieldName, query, compilation, lazyPrivateProbe))
            {
                return;
            }
        }

        var typeDisplay = namedType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
        string message;
        if (query.FieldName is { Length: > 0 } lookedUpField)
        {
            message =
                $"Call to '{query.ApiDisplayName}' looks up CLR field '{lookedUpField}' on generated IL2CPP wrapper '{typeDisplay}'; " +
                "Il2CppInterop exposes native fields as C# properties rather than CLR fields, so field reflection returns null — " +
                "access the generated property directly or use AccessTools.Property / Type.GetProperty";
        }
        else if (query.IsBulkLookup)
        {
            message =
                $"Call to '{query.ApiDisplayName}' reflects CLR fields on generated IL2CPP wrapper '{typeDisplay}'; " +
                "Il2CppInterop exposes native fields as C# properties (only Native*Ptr_* and const fields exist as CLR fields) — " +
                "inspect generated wrapper properties (Type.GetProperties / AccessTools.GetDeclaredProperties) or Il2CppSystem.Type.GetFields() instead";
        }
        else
        {
            message =
                $"Call to '{query.ApiDisplayName}' reflects CLR fields on generated IL2CPP wrapper '{typeDisplay}'; " +
                "Il2CppInterop exposes native fields as C# properties rather than CLR fields, so field reflection fails or returns null — " +
                "access the generated property directly or use AccessTools.Property / Type.GetProperty";
        }

        context.ReportDiagnostic(
            Diagnostic.Create(
                DiagnosticDescriptors.Sptil021ClrFieldReflectionOnIl2CppWrapper,
                invocation.Syntax.GetLocation(),
                message));
    }

    private static bool TryExtractFieldLookupQuery(
        IInvocationOperation invocation,
        Compilation compilation,
        bool deferOverlapping,
        out FieldLookupQuery query)
    {
        query = default;
        var targetMethod = invocation.TargetMethod;
        var containingType = targetMethod.ContainingType;
        if (containingType is null || containingType.TypeKind == TypeKind.Error)
        {
            return false;
        }

        if (Il2CppSymbols.IsExactType(containingType, "HarmonyLib", "AccessTools"))
        {
            return TryExtractAccessToolsQuery(invocation, targetMethod, compilation, deferOverlapping, out query);
        }

        // Exact BCL reflection types only (explicitly excludes Il2CppSystem.Type).
        if (Il2CppSymbols.IsExactType(containingType, "System", "Type") ||
            Il2CppSymbols.IsExactType(containingType, "System.Reflection", "TypeInfo") ||
            Il2CppSymbols.IsExactType(containingType, "System.Reflection", "IReflect"))
        {
            return TryExtractSystemTypeOrReflectQuery(invocation, targetMethod, containingType, compilation, deferOverlapping, out query);
        }

        if (Il2CppSymbols.IsExactType(containingType, "System.Reflection", "RuntimeReflectionExtensions"))
        {
            return TryExtractRuntimeReflectionExtensionsQuery(invocation, targetMethod, compilation, out query);
        }

        return false;
    }

    private static bool TryExtractAccessToolsQuery(
        IInvocationOperation invocation,
        IMethodSymbol targetMethod,
        Compilation compilation,
        bool deferOverlapping,
        out FieldLookupQuery query)
    {
        query = default;
        var name = targetMethod.Name;
        var orderedArgs = OrderArgumentsByParameterOrdinal(invocation);
        var parameters = targetMethod.Parameters;
        var apiDisplay = $"AccessTools.{name}";

        switch (name)
        {
            case "Field":
            case "DeclaredField":
            {
                var isDeclaredOnly = string.Equals(name, "DeclaredField", StringComparison.Ordinal);

                // AccessTools.Field(string typeColonFieldname) / DeclaredField(string)
                // Upstream SPT0008 does not handle colon syntax, so keep active in deferred mode.
                if (parameters.Length >= 1 &&
                    parameters[0].Type.SpecialType == SpecialType.System_String)
                {
                    if (TryResolveTypeColonField(orderedArgs[0], invocation, compilation, out var colonType, out var colonField))
                    {
                        query = new FieldLookupQuery(
                            colonType,
                            colonField,
                            constantBindingFlags: null,
                            isDeclaredOnly: isDeclaredOnly,
                            isBulkLookup: false,
                            isStaticOnlyLookup: false,
                            isPublicOnlyDefault: false,
                            apiDisplayName: apiDisplay);
                        return true;
                    }

                    return false;
                }

                // AccessTools.Field(Type, string) / DeclaredField(Type, string) / DeclaredField(Type, int)
                if (parameters.Length >= 2 && IsSystemType(parameters[0].Type))
                {
                    // Upstream SPT0008 covers direct typeof(...) (including single-assigned typeof locals via PatchTargetResolver.TypeOf)
                    // + constant string name; keep dynamic field names, non-typeof Type expressions, and DeclaredField(Type, int) active.
                    if (deferOverlapping &&
                        parameters[1].Type.SpecialType == SpecialType.System_String &&
                        IsDirectOrLocalTypeOfOperation(orderedArgs[0], invocation) &&
                        IsDirectConstantNonEmptyString(orderedArgs[1]))
                    {
                        return false;
                    }

                    var targetType = TryResolveStaticType(orderedArgs[0], invocation, compilation, depth: 0);
                    if (targetType is null)
                    {
                        return false;
                    }

                    string? fieldName = null;
                    if (parameters[1].Type.SpecialType == SpecialType.System_String)
                    {
                        fieldName = TryResolveConstantString(orderedArgs[1], invocation, depth: 0);
                    }

                    query = new FieldLookupQuery(
                        targetType,
                        fieldName,
                        constantBindingFlags: null,
                        isDeclaredOnly: isDeclaredOnly,
                        isBulkLookup: false,
                        isStaticOnlyLookup: false,
                        isPublicOnlyDefault: false,
                        apiDisplayName: apiDisplay);
                    return true;
                }

                return false;
            }

            case "FieldRefAccess":
            case "StaticFieldRefAccess":
            {
                var isStaticOnly = string.Equals(name, "StaticFieldRefAccess", StringComparison.Ordinal);

                // Generic <T, F>(...) overloads: T is the declaring type.
                // Skip (FieldInfo) overloads (no System.String parameter) to avoid double-reporting alongside AccessTools.Field.
                if (targetMethod.IsGenericMethod && targetMethod.TypeArguments.Length == 2)
                {
                    var targetType = targetMethod.TypeArguments[0];
                    var hasStringParam = false;
                    IOperation? stringArgOp = null;
                    string? fieldName = null;
                    for (var i = 0; i < parameters.Length && i < orderedArgs.Length; i++)
                    {
                        if (parameters[i].Type.SpecialType == SpecialType.System_String)
                        {
                            hasStringParam = true;
                            stringArgOp = orderedArgs[i];
                            fieldName = TryResolveConstantString(stringArgOp, invocation, depth: 0);
                            break;
                        }
                    }

                    if (!hasStringParam)
                    {
                        return false;
                    }

                    // Upstream SPT0008 covers <T, F>(..., const string); keep dynamic field names active.
                    if (deferOverlapping && IsDirectConstantNonEmptyString(stringArgOp))
                    {
                        return false;
                    }

                    query = new FieldLookupQuery(
                        targetType,
                        fieldName,
                        constantBindingFlags: null,
                        isDeclaredOnly: false,
                        isBulkLookup: false,
                        isStaticOnlyLookup: isStaticOnly,
                        isPublicOnlyDefault: false,
                        apiDisplayName: apiDisplay);
                    return true;
                }

                // Generic <F>(Type, string) or <F>(string typeColonFieldname) overloads.
                if (targetMethod.IsGenericMethod && targetMethod.TypeArguments.Length == 1)
                {
                    if (parameters.Length >= 2 &&
                        IsSystemType(parameters[0].Type) &&
                        parameters[1].Type.SpecialType == SpecialType.System_String)
                    {
                        if (deferOverlapping &&
                            IsDirectOrLocalTypeOfOperation(orderedArgs[0], invocation) &&
                            IsDirectConstantNonEmptyString(orderedArgs[1]))
                        {
                            return false;
                        }

                        var targetType = TryResolveStaticType(orderedArgs[0], invocation, compilation, depth: 0);
                        if (targetType is null)
                        {
                            return false;
                        }

                        var fieldName = TryResolveConstantString(orderedArgs[1], invocation, depth: 0);
                        query = new FieldLookupQuery(
                            targetType,
                            fieldName,
                            constantBindingFlags: null,
                            isDeclaredOnly: false,
                            isBulkLookup: false,
                            isStaticOnlyLookup: isStaticOnly,
                            isPublicOnlyDefault: false,
                            apiDisplayName: apiDisplay);
                        return true;
                    }

                    // Colon syntax is not covered by upstream SPT0008, so keep active in deferred mode.
                    if (parameters.Length >= 1 &&
                        parameters[0].Type.SpecialType == SpecialType.System_String &&
                        TryResolveTypeColonField(orderedArgs[0], invocation, compilation, out var colonType, out var colonField))
                    {
                        query = new FieldLookupQuery(
                            colonType,
                            colonField,
                            constantBindingFlags: null,
                            isDeclaredOnly: false,
                            isBulkLookup: false,
                            isStaticOnlyLookup: isStaticOnly,
                            isPublicOnlyDefault: false,
                            apiDisplayName: apiDisplay);
                        return true;
                    }
                }

                return false;
            }

            case "GetDeclaredFields":
            case "GetFieldNames":
            {
                // Match System.Type overloads only (skip GetFieldNames(object) where runtime type may be a managed subclass).
                if (parameters.Length >= 1 && IsSystemType(parameters[0].Type))
                {
                    var targetType = TryResolveStaticType(orderedArgs[0], invocation, compilation, depth: 0);
                    if (targetType is null)
                    {
                        return false;
                    }

                    query = new FieldLookupQuery(
                        targetType,
                        fieldName: null,
                        constantBindingFlags: null,
                        isDeclaredOnly: string.Equals(name, "GetDeclaredFields", StringComparison.Ordinal),
                        isBulkLookup: true,
                        isStaticOnlyLookup: false,
                        isPublicOnlyDefault: false,
                        apiDisplayName: apiDisplay);
                    return true;
                }

                return false;
            }

            default:
                return false;
        }
    }

    private static bool TryExtractSystemTypeOrReflectQuery(
        IInvocationOperation invocation,
        IMethodSymbol targetMethod,
        INamedTypeSymbol containingType,
        Compilation compilation,
        bool deferOverlapping,
        out FieldLookupQuery query)
    {
        query = default;
        if (targetMethod.IsStatic || invocation.Instance is null)
        {
            return false;
        }

        var name = targetMethod.Name;
        var isGetField = string.Equals(name, "GetField", StringComparison.Ordinal);
        var isGetDeclaredField = string.Equals(name, "GetDeclaredField", StringComparison.Ordinal);
        var isGetFields = string.Equals(name, "GetFields", StringComparison.Ordinal);
        if (!isGetField && !isGetDeclaredField && !isGetFields)
        {
            return false;
        }

        var orderedArgs = OrderArgumentsByParameterOrdinal(invocation);
        var parameters = targetMethod.Parameters;
        IOperation? stringArgOp = null;
        string? fieldName = null;
        int? constantBindingFlags = null;

        for (var i = 0; i < parameters.Length && i < orderedArgs.Length; i++)
        {
            var argOp = orderedArgs[i];
            if (argOp is null)
            {
                continue;
            }

            var paramType = parameters[i].Type;
            if (paramType.SpecialType == SpecialType.System_String)
            {
                stringArgOp = argOp;
                fieldName = TryResolveConstantString(argOp, invocation, depth: 0);
            }
            else if (Il2CppSymbols.IsExactType(paramType, "System.Reflection", "BindingFlags"))
            {
                constantBindingFlags = TryResolveConstantInt(argOp, invocation, depth: 0);
            }
        }

        // In deferred mode, skip System.Type.GetField ONLY when receiver is direct/single-assigned-local typeof(...) and name is a constant string
        // (covered by upstream SPT0008), keeping dynamic field names, non-typeof Type lookups (e.g. Type.GetType(...)),
        // Type.GetFields, TypeInfo.* (even inherited GetField on TypeInfo receiver), and IReflect.* active.
        if (deferOverlapping &&
            isGetField &&
            Il2CppSymbols.IsExactType(containingType, "System", "Type") &&
            !Il2CppSymbols.IsExactType(invocation.Instance.Type, "System.Reflection", "TypeInfo") &&
            IsDirectOrLocalTypeOfOperation(invocation.Instance, invocation) &&
            IsDirectConstantNonEmptyString(stringArgOp))
        {
            return false;
        }

        var targetType = TryResolveStaticType(invocation.Instance, invocation, compilation, depth: 0);
        if (targetType is null)
        {
            return false;
        }

        var hasBindingFlagsParam = parameters.Any(
            static p => Il2CppSymbols.IsExactType(p.Type, "System.Reflection", "BindingFlags"));

        query = new FieldLookupQuery(
            targetType,
            fieldName,
            constantBindingFlags,
            isDeclaredOnly: isGetDeclaredField,
            isBulkLookup: isGetFields,
            isStaticOnlyLookup: false,
            isPublicOnlyDefault: isGetField && !hasBindingFlagsParam,
            apiDisplayName: $"{containingType.Name}.{name}");
        return true;
    }

    private static bool TryExtractRuntimeReflectionExtensionsQuery(
        IInvocationOperation invocation,
        IMethodSymbol targetMethod,
        Compilation compilation,
        out FieldLookupQuery query)
    {
        query = default;
        var name = targetMethod.Name;
        var isGetRuntimeField = string.Equals(name, "GetRuntimeField", StringComparison.Ordinal);
        var isGetRuntimeFields = string.Equals(name, "GetRuntimeFields", StringComparison.Ordinal);
        if (!isGetRuntimeField && !isGetRuntimeFields)
        {
            return false;
        }

        var orderedArgs = OrderArgumentsByParameterOrdinal(invocation);
        var parameters = targetMethod.Parameters;
        if (parameters.Length < 1 || !IsSystemType(parameters[0].Type))
        {
            return false;
        }

        var targetType = TryResolveStaticType(orderedArgs[0], invocation, compilation, depth: 0);
        if (targetType is null)
        {
            return false;
        }

        string? fieldName = null;
        if (isGetRuntimeField &&
            parameters.Length >= 2 &&
            parameters[1].Type.SpecialType == SpecialType.System_String)
        {
            fieldName = TryResolveConstantString(orderedArgs[1], invocation, depth: 0);
        }

        query = new FieldLookupQuery(
            targetType,
            fieldName,
            constantBindingFlags: null,
            isDeclaredOnly: false,
            isBulkLookup: isGetRuntimeFields,
            isStaticOnlyLookup: false,
            isPublicOnlyDefault: false,
            apiDisplayName: $"RuntimeReflectionExtensions.{name}");
        return true;
    }

    private static bool IsDirectOrLocalTypeOfOperation(IOperation? operation, IOperation contextOperation, int depth = 0)
    {
        if (operation is null)
        {
            return false;
        }

        var unwrapped = UnwrapTrivialConversions(operation);
        if (unwrapped is ITypeOfOperation)
        {
            return true;
        }

        // Upstream SPT0008 resolves at most a single local initialized from typeof(...); keep deeper chains active.
        if (depth == 0 && unwrapped is ILocalReferenceOperation localRef)
        {
            var initExpr = TryResolveSingleBlockLocalValue(localRef.Local, contextOperation);
            return initExpr is not null && IsDirectOrLocalTypeOfOperation(initExpr, initExpr, depth + 1);
        }

        return false;
    }

    private static bool IsDirectConstantNonEmptyString(IOperation? operation)
    {
        return operation is not null &&
               UnwrapTrivialConversions(operation) is { ConstantValue: { HasValue: true, Value: string value } } &&
               !string.IsNullOrWhiteSpace(value);
    }

    internal static bool TryResolveTypeColonField(
        IOperation? argOp,
        IOperation contextOperation,
        Compilation compilation,
        out ITypeSymbol resolvedType,
        out string fieldName)
    {
        resolvedType = null!;
        fieldName = string.Empty;

        var raw = TryResolveConstantString(argOp, contextOperation, depth: 0);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var colonIdx = raw!.LastIndexOf(':');
        if (colonIdx <= 0 || colonIdx + 1 >= raw.Length)
        {
            return false;
        }

        var typePart = raw.Substring(0, colonIdx);
        var fieldPart = raw.Substring(colonIdx + 1);
        if (string.IsNullOrWhiteSpace(fieldPart))
        {
            return false;
        }

        var typeSymbol = PatchTargetResolver.ResolveTypeByMetadataString(compilation, typePart);
        if (typeSymbol is null)
        {
            return false;
        }

        resolvedType = typeSymbol;
        fieldName = fieldPart;
        return true;
    }

    internal static ITypeSymbol? TryResolveStaticType(
        IOperation? operation,
        IOperation contextOperation,
        Compilation compilation,
        int depth)
    {
        if (operation is null || depth > MaxLocalResolutionDepth)
        {
            return null;
        }

        var op = UnwrapTrivialConversions(operation);
        switch (op)
        {
            case ITypeOfOperation typeOfOp:
                return typeOfOp.TypeOperand.TypeKind == TypeKind.Error ? null : typeOfOp.TypeOperand;

            case IConditionalAccessInstanceOperation:
            {
                for (var cur = op.Parent; cur is not null; cur = cur.Parent)
                {
                    if (cur is IConditionalAccessOperation condAccess)
                    {
                        return TryResolveStaticType(condAccess.Operation, condAccess, compilation, depth + 1);
                    }
                }

                return null;
            }

            case IInvocationOperation inv:
            {
                var method = inv.TargetMethod;
                // typeof(T).GetTypeInfo()
                if (string.Equals(method.Name, "GetTypeInfo", StringComparison.Ordinal) &&
                    Il2CppSymbols.IsExactType(method.ContainingType, "System.Reflection", "IntrospectionExtensions") &&
                    inv.Arguments.Length == 1)
                {
                    return TryResolveStaticType(inv.Arguments[0].Value, inv, compilation, depth + 1);
                }

                // typeInfo.AsType()
                if (string.Equals(method.Name, "AsType", StringComparison.Ordinal) &&
                    Il2CppSymbols.IsExactType(method.ContainingType, "System.Reflection", "TypeInfo") &&
                    inv.Instance is not null)
                {
                    return TryResolveStaticType(inv.Instance, inv, compilation, depth + 1);
                }

                // Type.GetType("Ns.Type") / AccessTools.TypeByName("Ns.Type")
                if ((string.Equals(method.Name, "GetType", StringComparison.Ordinal) &&
                     method.IsStatic &&
                     Il2CppSymbols.IsExactType(method.ContainingType, "System", "Type")) ||
                    (string.Equals(method.Name, "TypeByName", StringComparison.Ordinal) &&
                     Il2CppSymbols.IsExactType(method.ContainingType, "HarmonyLib", "AccessTools")))
                {
                    var args = OrderArgumentsByParameterOrdinal(inv);
                    if (args.Length >= 1 &&
                        method.Parameters.Length >= 1 &&
                        method.Parameters[0].Type.SpecialType == SpecialType.System_String)
                    {
                        var typeName = TryResolveConstantString(args[0], inv, depth + 1);
                        if (!string.IsNullOrWhiteSpace(typeName))
                        {
                            return PatchTargetResolver.ResolveTypeByMetadataString(compilation, typeName!);
                        }
                    }
                }

                return null;
            }

            case IPropertyReferenceOperation propRef:
            {
                if (propRef.Instance is not null &&
                    string.Equals(propRef.Property.Name, "BaseType", StringComparison.Ordinal) &&
                    (Il2CppSymbols.IsExactType(propRef.Property.ContainingType, "System", "Type") ||
                     Il2CppSymbols.IsExactType(propRef.Property.ContainingType, "System.Reflection", "TypeInfo")))
                {
                    var recvType = TryResolveStaticType(propRef.Instance, propRef, compilation, depth + 1);
                    if (recvType is INamedTypeSymbol { BaseType: { TypeKind: not TypeKind.Error } baseType })
                    {
                        return baseType;
                    }
                }

                return null;
            }

            case ILocalReferenceOperation localRef:
            {
                var initExpr = TryResolveSingleBlockLocalValue(localRef.Local, contextOperation);
                return initExpr is not null
                    ? TryResolveStaticType(initExpr, initExpr, compilation, depth + 1)
                    : null;
            }

            default:
                return null;
        }
    }

    internal static string? TryResolveConstantString(IOperation? operation, IOperation contextOperation, int depth)
    {
        if (operation is null || depth > MaxLocalResolutionDepth)
        {
            return null;
        }

        var op = UnwrapTrivialConversions(operation);
        if (op.ConstantValue is { HasValue: true, Value: string s })
        {
            return s;
        }

        if (op is ILocalReferenceOperation localRef)
        {
            var initExpr = TryResolveSingleBlockLocalValue(localRef.Local, contextOperation);
            return initExpr is not null
                ? TryResolveConstantString(initExpr, initExpr, depth + 1)
                : null;
        }

        return null;
    }

    private static int? TryResolveConstantInt(IOperation? operation, IOperation contextOperation, int depth)
    {
        if (operation is null || depth > MaxLocalResolutionDepth)
        {
            return null;
        }

        var op = UnwrapTrivialConversions(operation);
        if (op.ConstantValue is { HasValue: true, Value: int i })
        {
            return i;
        }

        if (op is ILocalReferenceOperation localRef)
        {
            var initExpr = TryResolveSingleBlockLocalValue(localRef.Local, contextOperation);
            return initExpr is not null
                ? TryResolveConstantInt(initExpr, initExpr, depth + 1)
                : null;
        }

        return null;
    }

    internal static IOperation? TryResolveSingleBlockLocalValue(ILocalSymbol targetLocal, IOperation useOperation)
    {
        IBlockOperation? enclosingBlock = null;
        IOperation? useStatement = null;

        for (var cur = useOperation; cur is not null; cur = cur.Parent)
        {
            if (cur.Parent is IBlockOperation block)
            {
                enclosingBlock = block;
                useStatement = cur;
                break;
            }
        }

        if (enclosingBlock is null || useStatement is null)
        {
            return null;
        }

        if (ContainsWriteToLocal(useStatement, targetLocal))
        {
            return null;
        }

        var declaredInBlock = false;
        IOperation? latestValue = null;

        foreach (var stmt in enclosingBlock.Operations)
        {
            if (ReferenceEquals(stmt, useStatement))
            {
                break;
            }

            if (stmt is IVariableDeclarationGroupOperation varGroup)
            {
                foreach (var decl in varGroup.Declarations)
                {
                    foreach (var declarator in decl.Declarators)
                    {
                        var initVal = declarator.Initializer?.Value ?? decl.Initializer?.Value;
                        if (SymbolEqualityComparer.Default.Equals(declarator.Symbol, targetLocal))
                        {
                            if (initVal is not null && ContainsWriteToLocal(initVal, targetLocal))
                            {
                                return null;
                            }

                            declaredInBlock = true;
                            latestValue = initVal;
                        }
                        else if (initVal is not null && ContainsWriteToLocal(initVal, targetLocal))
                        {
                            return null;
                        }
                    }
                }

                continue;
            }

            if (stmt is IExpressionStatementOperation
                {
                    Operation: ISimpleAssignmentOperation { Target: ILocalReferenceOperation lhs } assign,
                } &&
                SymbolEqualityComparer.Default.Equals(lhs.Local, targetLocal))
            {
                if (ContainsWriteToLocal(assign.Value, targetLocal) ||
                    ContainsReferenceToLocal(assign.Value, targetLocal))
                {
                    return null;
                }

                latestValue = assign.Value;
                continue;
            }

            if (ContainsWriteToLocal(stmt, targetLocal))
            {
                return null;
            }
        }

        return declaredInBlock ? latestValue : null;
    }

    private static bool ContainsWriteToLocal(IOperation root, ILocalSymbol targetLocal)
    {
        foreach (var op in root.DescendantsAndSelf())
        {
            switch (op)
            {
                case IAssignmentOperation assign
                    when assign.Target is ILocalReferenceOperation lhs &&
                         SymbolEqualityComparer.Default.Equals(lhs.Local, targetLocal):
                    return true;

                case IIncrementOrDecrementOperation inc
                    when inc.Target is ILocalReferenceOperation lhs &&
                         SymbolEqualityComparer.Default.Equals(lhs.Local, targetLocal):
                    return true;

                case IArgumentOperation arg
                    when arg.Parameter?.RefKind is RefKind.Out or RefKind.Ref &&
                         UnwrapTrivialConversions(arg.Value) is ILocalReferenceOperation refLocal &&
                         SymbolEqualityComparer.Default.Equals(refLocal.Local, targetLocal):
                    return true;

                case IDeclarationExpressionOperation declExpr
                    when declExpr.Expression is ILocalReferenceOperation declLocal &&
                         SymbolEqualityComparer.Default.Equals(declLocal.Local, targetLocal):
                    return true;
            }
        }

        return false;
    }

    private static bool ContainsReferenceToLocal(IOperation root, ILocalSymbol targetLocal)
    {
        foreach (var op in root.DescendantsAndSelf())
        {
            if (op is ILocalReferenceOperation localRef &&
                SymbolEqualityComparer.Default.Equals(localRef.Local, targetLocal))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryFindInheritedGeneratedWrapperProperty(
        INamedTypeSymbol targetType,
        string propertyName,
        FieldLookupQuery query,
        Compilation compilation,
        Lazy<CSharpCompilation> lazyPrivateProbe,
        out INamedTypeSymbol declaringWrapper)
    {
        declaringWrapper = null!;
        var comparison = query.ConstantBindingFlags is int flags && (flags & BindingFlagsIgnoreCase) != 0
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        var cur = (targetType.IsUnboundGenericType ? targetType.OriginalDefinition : targetType).BaseType;
        var depth = 0;

        while (cur is not null &&
               cur.TypeKind != TypeKind.Error &&
               cur.SpecialType != SpecialType.System_Object &&
               !Il2CppSymbols.IsExactType(cur.OriginalDefinition, "Il2CppInterop.Runtime.InteropTypes", "Il2CppObjectBase") &&
               depth++ < MaxBaseWalkDepth)
        {
            if (Il2CppSymbols.IsIl2CppGeneratedWrapper(cur, compilation, lazyPrivateProbe.Value))
            {
                if (TypeHasMatchingProperty(cur, propertyName, comparison, query))
                {
                    declaringWrapper = cur;
                    return true;
                }

                if (!SymbolEqualityComparer.Default.Equals(cur.OriginalDefinition.ContainingAssembly, compilation.Assembly))
                {
                    var privateType = Il2CppSymbols.ResolveTypeWithPrivateMembers(compilation, lazyPrivateProbe.Value, cur);
                    if (!SymbolEqualityComparer.Default.Equals(privateType, cur.OriginalDefinition) &&
                        TypeHasMatchingProperty(privateType, propertyName, comparison, query))
                    {
                        declaringWrapper = cur;
                        return true;
                    }
                }
            }

            cur = cur.BaseType;
        }

        return false;
    }

    private static bool TypeHasMatchingProperty(
        INamedTypeSymbol type,
        string propertyName,
        StringComparison comparison,
        FieldLookupQuery query)
    {
        foreach (var member in type.GetMembers())
        {
            if (member is not IPropertySymbol prop || prop.IsIndexer)
            {
                continue;
            }

            if (!string.Equals(prop.Name, propertyName, comparison) &&
                !string.Equals(prop.MetadataName, propertyName, comparison))
            {
                continue;
            }

            if (query.IsStaticOnlyLookup && !prop.IsStatic)
            {
                continue;
            }

            if (query.ConstantBindingFlags is int flags)
            {
                var hasInstance = (flags & BindingFlagsInstance) != 0;
                var hasStatic = (flags & BindingFlagsStatic) != 0;
                if (hasInstance || hasStatic)
                {
                    if (prop.IsStatic && !hasStatic)
                    {
                        continue;
                    }

                    if (!prop.IsStatic && !hasInstance)
                    {
                        continue;
                    }
                }
            }

            return true;
        }

        return false;
    }

    private static bool HasRealClrField(
        INamedTypeSymbol targetType,
        string fieldName,
        FieldLookupQuery query,
        Compilation compilation,
        Lazy<CSharpCompilation> lazyPrivateProbe)
    {
        var declaredOnly = query.IsDeclaredOnly ||
                           (query.ConstantBindingFlags is int bf && (bf & BindingFlagsDeclaredOnly) != 0);
        var comparison = query.ConstantBindingFlags is int flags && (flags & BindingFlagsIgnoreCase) != 0
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        var cur = targetType.IsUnboundGenericType ? targetType.OriginalDefinition : targetType;
        var depth = 0;

        while (cur is not null &&
               cur.TypeKind != TypeKind.Error &&
               cur.SpecialType != SpecialType.System_Object &&
               depth++ < MaxBaseWalkDepth)
        {
            if (TypeHasMatchingClrField(cur, fieldName, comparison, query))
            {
                return true;
            }

            if (!SymbolEqualityComparer.Default.Equals(cur.OriginalDefinition.ContainingAssembly, compilation.Assembly))
            {
                var privateType = Il2CppSymbols.ResolveTypeWithPrivateMembers(compilation, lazyPrivateProbe.Value, cur);
                if (!SymbolEqualityComparer.Default.Equals(privateType, cur.OriginalDefinition) &&
                    TypeHasMatchingClrField(privateType, fieldName, comparison, query))
                {
                    return true;
                }
            }

            if (declaredOnly)
            {
                break;
            }

            cur = cur.BaseType;
        }

        return false;
    }

    private static bool TypeHasMatchingClrField(
        INamedTypeSymbol type,
        string fieldName,
        StringComparison comparison,
        FieldLookupQuery query)
    {
        foreach (var member in type.GetMembers())
        {
            if (member is not IFieldSymbol field)
            {
                continue;
            }

            if (!string.Equals(field.Name, fieldName, comparison) &&
                !string.Equals(field.MetadataName, fieldName, comparison))
            {
                continue;
            }

            if (query.IsStaticOnlyLookup && !field.IsStatic)
            {
                continue;
            }

            if (query.ConstantBindingFlags is int flags)
            {
                var hasInstance = (flags & BindingFlagsInstance) != 0;
                var hasStatic = (flags & BindingFlagsStatic) != 0;
                if (hasInstance || hasStatic)
                {
                    if (field.IsStatic && !hasStatic)
                    {
                        continue;
                    }

                    if (!field.IsStatic && !hasInstance)
                    {
                        continue;
                    }
                }

                var hasPublic = (flags & BindingFlagsPublic) != 0;
                var hasNonPublic = (flags & BindingFlagsNonPublic) != 0;
                if (hasPublic || hasNonPublic)
                {
                    var isPublic = field.DeclaredAccessibility == Accessibility.Public;
                    if (isPublic && !hasPublic)
                    {
                        continue;
                    }

                    if (!isPublic && !hasNonPublic)
                    {
                        continue;
                    }
                }
            }
            else if (query.IsPublicOnlyDefault && field.DeclaredAccessibility != Accessibility.Public)
            {
                continue;
            }

            return true;
        }

        return false;
    }

    private static bool IsStaticNonPublicOnlyFlags(int flags)
    {
        var hasStatic = (flags & BindingFlagsStatic) != 0;
        var hasNonPublic = (flags & BindingFlagsNonPublic) != 0;
        var hasInstance = (flags & BindingFlagsInstance) != 0;
        var hasPublic = (flags & BindingFlagsPublic) != 0;
        return hasStatic && hasNonPublic && !hasInstance && !hasPublic;
    }

    internal static bool IsSystemType(ITypeSymbol? symbol) =>
        Il2CppSymbols.IsExactType(symbol, "System", "Type");

    internal static IOperation UnwrapTrivialConversions(IOperation operation)
    {
        var current = operation;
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

    internal static IOperation?[] OrderArgumentsByParameterOrdinal(IInvocationOperation invocation)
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
}
