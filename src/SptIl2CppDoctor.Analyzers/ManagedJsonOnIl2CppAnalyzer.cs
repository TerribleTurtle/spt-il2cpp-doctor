using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace SptIl2CppDoctor.Analyzers;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ManagedJsonOnIl2CppAnalyzer : DiagnosticAnalyzer
{
    private const int MaxTypeTraversalDepth = 4;

    private static readonly ImmutableHashSet<string> CyclicUnityMathStructNames = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        "Vector2",
        "Vector3",
        "Vector4",
        "Quaternion",
        "Color",
        "Matrix4x4",
        "Bounds",
        "Rect",
        "Ray",
        "Plane");

    private static readonly ImmutableHashSet<string> StjFieldOnlyUnityStructNames = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        "Color32",
        "Vector2Int",
        "Vector3Int",
        "RectInt",
        "BoundsInt");

    private enum SerializerKind
    {
        None = 0,
        SystemTextJson = 1,
        ManagedNewtonsoft = 2,
    }

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(DiagnosticDescriptors.Sptil018ManagedJsonOnIl2Cpp);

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

            var deferOverlapping = CoexistencePolicy.ShouldDeferOverlappingRules(compilationContext);
            var lazyPrivateProbe = new Lazy<CSharpCompilation>(
                () => Il2CppSymbols.CreatePrivateMetadataProbe(compilationContext.Compilation),
                LazyThreadSafetyMode.ExecutionAndPublication);

            compilationContext.RegisterOperationAction(
                opContext => AnalyzeInvocation(opContext, lazyPrivateProbe, deferOverlapping),
                OperationKind.Invocation);
        });
    }

    private static void AnalyzeInvocation(
        OperationAnalysisContext context,
        Lazy<CSharpCompilation> lazyPrivateProbe,
        bool deferOverlapping)
    {
        var invocation = (IInvocationOperation)context.Operation;
        var targetMethod = invocation.TargetMethod;
        var serializerKind = ClassifyManagedJsonCall(targetMethod);
        // In deferred mode, skip System.Text.Json.JsonSerializer (covered by upstream SPT0105)
        // while keeping managed Newtonsoft.Json (JsonConvert.*, JObject/JToken.FromObject/ToObject).
        if (serializerKind == SerializerKind.None ||
            (deferOverlapping && serializerKind == SerializerKind.SystemTextJson))
        {
            return;
        }

        if (HasExplicitCustomSerializerConfig(invocation, serializerKind))
        {
            return;
        }

        var candidateTypes = CollectCandidateTargetTypes(invocation, serializerKind);
        if (candidateTypes.Count == 0)
        {
            return;
        }

        ITypeSymbol? matchedContainerType = null;
        ITypeSymbol? matchedIl2CppType = null;
        foreach (var candidate in candidateTypes)
        {
            var minVisitedDepth = new Dictionary<ITypeSymbol, int>(SymbolEqualityComparer.Default);
            var il2CppType = TryFindIl2CppType(candidate, serializerKind, context.Compilation, lazyPrivateProbe, minVisitedDepth, depth: 0);
            if (il2CppType is not null)
            {
                matchedContainerType = candidate;
                matchedIl2CppType = il2CppType;
                break;
            }
        }

        if (matchedContainerType is null || matchedIl2CppType is null)
        {
            return;
        }

        var methodDisplay = $"{targetMethod.ContainingType.Name}.{targetMethod.Name}";
        var targetDisplay = matchedContainerType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
        var il2CppDisplay = matchedIl2CppType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
        var serializerLabel = serializerKind == SerializerKind.SystemTextJson
            ? "System.Text.Json"
            : "managed Newtonsoft.Json";
        var targetPhrase = SymbolEqualityComparer.Default.Equals(matchedContainerType, matchedIl2CppType)
            ? $"IL2CPP wrapper type '{il2CppDisplay}'"
            : $"'{targetDisplay}' (containing IL2CPP wrapper '{il2CppDisplay}')";
        var configHint = serializerKind == SerializerKind.SystemTextJson
            ? "JsonSerializerOptions/JsonTypeInfo"
            : "JsonSerializerSettings/JsonConverter";

        var message =
            $"Call to {serializerLabel} '{methodDisplay}' targets {targetPhrase}; managed JSON serializers inspect CLR wrapper properties (including IntPtr Pointer/ObjectClass) and throw NotSupportedException or emit corrupted pointer JSON — use EFT's native JsonExtensions/IL2CPP Newtonsoft.Json, map to a plain managed DTO, or pass explicit {configHint}";

        context.ReportDiagnostic(
            Diagnostic.Create(
                DiagnosticDescriptors.Sptil018ManagedJsonOnIl2Cpp,
                invocation.Syntax.GetLocation(),
                message));
    }

    private static SerializerKind ClassifyManagedJsonCall(IMethodSymbol targetMethod)
    {
        var containingType = targetMethod.ContainingType;
        if (containingType is null || containingType.TypeKind == TypeKind.Error)
        {
            return SerializerKind.None;
        }

        // Skip native IL2CPP interop wrappers (EFT's BepInEx/interop/Newtonsoft.Json.dll inherits Il2CppSystem.Object)
        if (Il2CppSymbols.IsIl2CppReferenceOrInterface(containingType) ||
            Il2CppSymbols.IsIl2CppGeneratedWrapper(containingType))
        {
            return SerializerKind.None;
        }

        if (Il2CppSymbols.IsExactType(containingType, "System.Text.Json", "JsonSerializer"))
        {
            return targetMethod.Name switch
            {
                "Serialize" or
                "SerializeAsync" or
                "SerializeToUtf8Bytes" or
                "SerializeToDocument" or
                "SerializeToElement" or
                "SerializeToNode" or
                "Deserialize" or
                "DeserializeAsync" or
                "DeserializeAsyncEnumerable" => SerializerKind.SystemTextJson,
                _ => SerializerKind.None,
            };
        }

        if (Il2CppSymbols.IsExactType(containingType, "Newtonsoft.Json", "JsonConvert"))
        {
            return targetMethod.Name switch
            {
                "SerializeObject" or
                "DeserializeObject" or
                "PopulateObject" => SerializerKind.ManagedNewtonsoft,
                _ => SerializerKind.None,
            };
        }

        if (Il2CppSymbols.IsExactType(containingType, "Newtonsoft.Json.Linq", "JObject") ||
            Il2CppSymbols.IsExactType(containingType, "Newtonsoft.Json.Linq", "JToken"))
        {
            return targetMethod.Name switch
            {
                "FromObject" or
                "ToObject" => SerializerKind.ManagedNewtonsoft,
                _ => SerializerKind.None,
            };
        }

        return SerializerKind.None;
    }

    private static bool HasExplicitCustomSerializerConfig(IInvocationOperation invocation, SerializerKind kind)
    {
        foreach (var arg in invocation.Arguments)
        {
            if (arg.ArgumentKind == ArgumentKind.DefaultValue || arg.Parameter is null)
            {
                continue;
            }

            if (IsNullOrDefaultConstant(arg.Value))
            {
                continue;
            }

            var paramType = arg.Parameter.Type;
            if (kind == SerializerKind.SystemTextJson)
            {
                if (Il2CppSymbols.IsExactType(paramType, "System.Text.Json", "JsonSerializerOptions") ||
                    Il2CppSymbols.IsExactType(paramType.OriginalDefinition, "System.Text.Json.Serialization.Metadata", "JsonTypeInfo") ||
                    Il2CppSymbols.IsExactType(paramType.OriginalDefinition, "System.Text.Json.Serialization.Metadata", "JsonTypeInfo`1") ||
                    IsExactOrDerivedFrom(paramType, "System.Text.Json.Serialization", "JsonSerializerContext"))
                {
                    return true;
                }
            }
            else if (kind == SerializerKind.ManagedNewtonsoft)
            {
                if (Il2CppSymbols.IsExactType(paramType, "Newtonsoft.Json", "JsonSerializerSettings") ||
                    Il2CppSymbols.IsExactType(paramType, "Newtonsoft.Json", "JsonSerializer") ||
                    IsExactOrDerivedFrom(paramType, "Newtonsoft.Json", "JsonConverter"))
                {
                    return true;
                }

                if (paramType is IArrayTypeSymbol arrayType &&
                    IsExactOrDerivedFrom(arrayType.ElementType, "Newtonsoft.Json", "JsonConverter"))
                {
                    if (!IsEmptyArrayOperation(arg.Value))
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }

    private static List<ITypeSymbol> CollectCandidateTargetTypes(IInvocationOperation invocation, SerializerKind kind)
    {
        var candidates = new List<ITypeSymbol>(2);
        var targetMethod = invocation.TargetMethod;

        if (targetMethod.IsGenericMethod && targetMethod.TypeArguments.Length > 0)
        {
            candidates.Add(targetMethod.TypeArguments[0]);
        }

        foreach (var arg in invocation.Arguments)
        {
            if (arg.ArgumentKind == ArgumentKind.DefaultValue || arg.Parameter is null)
            {
                continue;
            }

            if (Il2CppSymbols.IsExactType(arg.Parameter.Type, "System", "Type"))
            {
                if (UnwrapImplicitConversions(arg.Value) is ITypeOfOperation typeOfOp)
                {
                    candidates.Add(typeOfOp.TypeOperand);
                }

                continue;
            }

            if (IsPayloadArgument(targetMethod, arg.Parameter, kind))
            {
                var unwrapped = UnwrapImplicitConversions(arg.Value);
                if (unwrapped.Type is not null)
                {
                    candidates.Add(unwrapped.Type);
                }
            }
        }

        return candidates;
    }

    private static bool IsPayloadArgument(IMethodSymbol targetMethod, IParameterSymbol parameter, SerializerKind kind)
    {
        if (kind == SerializerKind.SystemTextJson)
        {
            if (!targetMethod.Name.StartsWith("Serialize", StringComparison.Ordinal))
            {
                return false;
            }

            return string.Equals(parameter.Name, "value", StringComparison.Ordinal) ||
                   parameter.Type.SpecialType == SpecialType.System_Object ||
                   parameter.OriginalDefinition.Type is ITypeParameterSymbol;
        }

        if (kind == SerializerKind.ManagedNewtonsoft)
        {
            return targetMethod.Name switch
            {
                "SerializeObject" => string.Equals(parameter.Name, "value", StringComparison.Ordinal) || parameter.Ordinal == 0,
                "PopulateObject" => string.Equals(parameter.Name, "target", StringComparison.Ordinal) || parameter.Ordinal == 1,
                "FromObject" => string.Equals(parameter.Name, "o", StringComparison.Ordinal) || parameter.Ordinal == 0,
                _ => false,
            };
        }

        return false;
    }

    private static ITypeSymbol? TryFindIl2CppType(
        ITypeSymbol? type,
        SerializerKind kind,
        Compilation compilation,
        Lazy<CSharpCompilation> lazyPrivateProbe,
        Dictionary<ITypeSymbol, int> minVisitedDepth,
        int depth)
    {
        if (type is null || type.TypeKind == TypeKind.Error || depth > MaxTypeTraversalDepth)
        {
            return null;
        }

        if (minVisitedDepth.TryGetValue(type, out var prevDepth) && prevDepth <= depth)
        {
            return null;
        }

        minVisitedDepth[type] = depth;

        if (type.SpecialType == SpecialType.System_String)
        {
            return null;
        }

        if (HasJsonConverterAttribute(type, kind))
        {
            return null;
        }

        if (Il2CppSymbols.IsIl2CppReferenceOrInterface(type))
        {
            return type;
        }

        // System.Text.Json throws NotSupportedException on System.IntPtr / System.UIntPtr.
        if (kind == SerializerKind.SystemTextJson &&
            type.SpecialType is SpecialType.System_IntPtr or SpecialType.System_UIntPtr)
        {
            return type;
        }

        if (type is IArrayTypeSymbol arrayType)
        {
            return TryFindIl2CppType(arrayType.ElementType, kind, compilation, lazyPrivateProbe, minVisitedDepth, depth + 1);
        }

        if (type is INamedTypeSymbol namedType)
        {
            // Unwrap Nullable<T>
            if (namedType.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T &&
                namedType.TypeArguments.Length == 1)
            {
                return TryFindIl2CppType(namedType.TypeArguments[0], kind, compilation, lazyPrivateProbe, minVisitedDepth, depth + 1);
            }

            // Generated Unity math structs (e.g., UnityEngine.Vector3, Quaternion, Matrix4x4, Color):
            // cyclic properties like .normalized/.inverse blow up both STJ and Newtonsoft when unconfigured,
            // and field-only structs like Color32/Vector2Int serialize as {} in unconfigured STJ.
            if (namedType.TypeKind == TypeKind.Struct &&
                IsUnsupportedGeneratedUnityOrIl2CppStruct(namedType, kind, compilation, lazyPrivateProbe))
            {
                return namedType;
            }

            if (namedType.IsGenericType &&
                namedType.TypeArguments.Length == 2 &&
                Il2CppSymbols.IsExactType(namedType.OriginalDefinition, "System.Collections.Generic", "KeyValuePair`2"))
            {
                return TryFindIl2CppType(namedType.TypeArguments[0], kind, compilation, lazyPrivateProbe, minVisitedDepth, depth + 1)
                    ?? TryFindIl2CppType(namedType.TypeArguments[1], kind, compilation, lazyPrivateProbe, minVisitedDepth, depth + 1);
            }

            if (Il2CppSymbols.IsExactType(namedType.OriginalDefinition, "System.Collections.Generic", "IEnumerable`1") &&
                namedType.TypeArguments.Length == 1)
            {
                return TryFindIl2CppType(namedType.TypeArguments[0], kind, compilation, lazyPrivateProbe, minVisitedDepth, depth + 1);
            }

            foreach (var iface in namedType.AllInterfaces)
            {
                if (Il2CppSymbols.IsExactType(iface.OriginalDefinition, "System.Collections.Generic", "IEnumerable`1") &&
                    iface.TypeArguments.Length == 1)
                {
                    var inner = TryFindIl2CppType(iface.TypeArguments[0], kind, compilation, lazyPrivateProbe, minVisitedDepth, depth + 1);
                    if (inner is not null)
                    {
                        return inner;
                    }
                }
            }

            // Bounded managed DTO member walk (depth <= MaxTypeTraversalDepth)
            if (depth < MaxTypeTraversalDepth &&
                namedType.TypeKind is TypeKind.Class or TypeKind.Struct &&
                namedType.SpecialType == SpecialType.None &&
                !IsFrameworkNamespace(namedType.ContainingNamespace))
            {
                var seenPropertyNames = new HashSet<string>(StringComparer.Ordinal);
                var overriddenProps = new HashSet<IPropertySymbol>(SymbolEqualityComparer.Default);
                for (var cur = namedType; cur is not null && cur.SpecialType != SpecialType.System_Object; cur = cur.BaseType)
                {
                    if (IsFrameworkNamespace(cur.ContainingNamespace))
                    {
                        break;
                    }

                    foreach (var member in cur.GetMembers())
                    {
                        if (member.IsStatic || member.IsImplicitlyDeclared)
                        {
                            continue;
                        }

                        if (member is IPropertySymbol prop)
                        {
                            if (prop.IsIndexer || prop.GetMethod is null)
                            {
                                continue;
                            }

                            if (prop.OverriddenProperty is { } overridden)
                            {
                                overriddenProps.Add(overridden);
                            }

                            if (overriddenProps.Contains(prop) || !seenPropertyNames.Add(prop.Name))
                            {
                                continue;
                            }

                            var isIncluded = prop.DeclaredAccessibility == Accessibility.Public ||
                                             HasMemberJsonIncludeAttribute(prop, kind);
                            if (!isIncluded || HasMemberJsonIgnoreOrConverterAttribute(prop, kind))
                            {
                                continue;
                            }

                            var inner = TryFindIl2CppType(prop.Type, kind, compilation, lazyPrivateProbe, minVisitedDepth, depth + 1);
                            if (inner is not null)
                            {
                                return inner;
                            }
                        }
                        else if (member is IFieldSymbol field)
                        {
                            if (field.IsConst || field.AssociatedSymbol is not null)
                            {
                                continue;
                            }

                            // Newtonsoft serializes public fields by default; STJ requires [JsonInclude] unless IncludeFields=true
                            var isIncluded = kind == SerializerKind.ManagedNewtonsoft
                                ? (field.DeclaredAccessibility == Accessibility.Public || HasMemberJsonIncludeAttribute(field, kind))
                                : HasMemberJsonIncludeAttribute(field, kind);
                            if (!isIncluded || HasMemberJsonIgnoreOrConverterAttribute(field, kind))
                            {
                                continue;
                            }

                            var inner = TryFindIl2CppType(field.Type, kind, compilation, lazyPrivateProbe, minVisitedDepth, depth + 1);
                            if (inner is not null)
                            {
                                return inner;
                            }
                        }
                    }
                }
            }
        }

        return null;
    }

    private static bool IsUnsupportedGeneratedUnityOrIl2CppStruct(
        INamedTypeSymbol structType,
        SerializerKind kind,
        Compilation compilation,
        Lazy<CSharpCompilation> lazyPrivateProbe)
    {
        if (!Il2CppSymbols.IsIl2CppGeneratedWrapper(structType, compilation, lazyPrivateProbe.Value))
        {
            return false;
        }

        var isUnityNs = Il2CppSymbols.HasFullNamespace(structType.ContainingNamespace, "UnityEngine");
        if (isUnityNs)
        {
            if (CyclicUnityMathStructNames.Contains(structType.MetadataName))
            {
                return true;
            }

            if (kind == SerializerKind.SystemTextJson &&
                StjFieldOnlyUnityStructNames.Contains(structType.MetadataName))
            {
                return true;
            }
        }

        // Check for self-referential public instance properties (e.g. Vector3.normalized, Matrix4x4.inverse)
        foreach (var member in structType.GetMembers())
        {
            if (member is IPropertySymbol { IsStatic: false, IsIndexer: false, DeclaredAccessibility: Accessibility.Public, GetMethod: not null } prop &&
                SymbolEqualityComparer.Default.Equals(prop.Type, structType))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsFrameworkNamespace(INamespaceSymbol? ns)
    {
        if (ns is null || ns.IsGlobalNamespace)
        {
            return false;
        }

        var full = ns.ToDisplayString();
        return full.Equals("System", StringComparison.Ordinal) ||
               full.StartsWith("System.", StringComparison.Ordinal) ||
               full.Equals("Microsoft", StringComparison.Ordinal) ||
               full.StartsWith("Microsoft.", StringComparison.Ordinal) ||
               full.Equals("Newtonsoft", StringComparison.Ordinal) ||
               full.StartsWith("Newtonsoft.", StringComparison.Ordinal);
    }

    private static bool HasMemberJsonIncludeAttribute(ISymbol member, SerializerKind kind)
    {
        if (kind == SerializerKind.SystemTextJson)
        {
            return Il2CppSymbols.HasAttribute(member, "System.Text.Json.Serialization", "JsonIncludeAttribute");
        }

        return Il2CppSymbols.HasAttribute(member, "Newtonsoft.Json", "JsonPropertyAttribute");
    }

    private static bool HasMemberJsonIgnoreOrConverterAttribute(ISymbol member, SerializerKind kind)
    {
        if (kind == SerializerKind.SystemTextJson)
        {
            if (Il2CppSymbols.HasAttribute(member, "System.Text.Json.Serialization", "JsonConverterAttribute"))
            {
                return true;
            }

            foreach (var attr in member.GetAttributes())
            {
                if (Il2CppSymbols.IsExactType(attr.AttributeClass, "System.Text.Json.Serialization", "JsonIgnoreAttribute"))
                {
                    // Only unconditional [JsonIgnore] / [JsonIgnore(Condition = JsonIgnoreCondition.Always)] (enum value 1)
                    // skips serialization; Never (0), WhenWritingDefault (2), and WhenWritingNull (3) still serialize non-null values.
                    var isAlwaysIgnored = true;
                    foreach (var namedArg in attr.NamedArguments)
                    {
                        if (string.Equals(namedArg.Key, "Condition", StringComparison.Ordinal) &&
                            namedArg.Value.Value is int condVal &&
                            condVal != 1)
                        {
                            isAlwaysIgnored = false;
                        }
                    }

                    if (isAlwaysIgnored)
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        return Il2CppSymbols.HasAttribute(member, "Newtonsoft.Json", "JsonIgnoreAttribute") ||
               Il2CppSymbols.HasAttribute(member, "Newtonsoft.Json", "JsonConverterAttribute");
    }

    private static bool HasJsonConverterAttribute(ITypeSymbol type, SerializerKind kind)
    {
        if (kind == SerializerKind.SystemTextJson)
        {
            if (Il2CppSymbols.HasAttribute(type, "System.Text.Json.Serialization", "JsonConverterAttribute"))
            {
                return true;
            }

            if (!SymbolEqualityComparer.Default.Equals(type, type.OriginalDefinition) &&
                Il2CppSymbols.HasAttribute(type.OriginalDefinition, "System.Text.Json.Serialization", "JsonConverterAttribute"))
            {
                return true;
            }

            return false;
        }

        if (kind == SerializerKind.ManagedNewtonsoft)
        {
            for (var current = type as INamedTypeSymbol; current is not null; current = current.BaseType)
            {
                if (Il2CppSymbols.HasAttribute(current, "Newtonsoft.Json", "JsonConverterAttribute") ||
                    (!SymbolEqualityComparer.Default.Equals(current, current.OriginalDefinition) &&
                     Il2CppSymbols.HasAttribute(current.OriginalDefinition, "Newtonsoft.Json", "JsonConverterAttribute")))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool IsExactOrDerivedFrom(ITypeSymbol type, string expectedNamespace, string expectedMetadataName)
    {
        return Il2CppSymbols.IsExactType(type, expectedNamespace, expectedMetadataName) ||
               (type is INamedTypeSymbol named && Il2CppSymbols.InheritsFrom(named, expectedNamespace, expectedMetadataName));
    }

    private static IOperation UnwrapImplicitConversions(IOperation operation)
    {
        var current = operation;
        while (true)
        {
            if (current is IParenthesizedOperation paren)
            {
                current = paren.Operand;
                continue;
            }

            if (current is IConversionOperation { IsImplicit: true } conversion)
            {
                current = conversion.Operand;
                continue;
            }

            break;
        }

        return current;
    }

    private static bool IsNullOrDefaultConstant(IOperation operation)
    {
        var current = UnwrapImplicitConversions(operation);
        if (current is IDefaultValueOperation)
        {
            return true;
        }

        if (current.ConstantValue.HasValue && current.ConstantValue.Value is null)
        {
            return true;
        }

        if (current is IConversionOperation explicitConv)
        {
            return IsNullOrDefaultConstant(explicitConv.Operand);
        }

        return false;
    }

    private static bool IsEmptyArrayOperation(IOperation operation)
    {
        var current = UnwrapImplicitConversions(operation);
        if (current is IArrayCreationOperation arrayCreation)
        {
            if (arrayCreation.Initializer is { ElementValues.Length: 0 })
            {
                return true;
            }

            if (arrayCreation.Initializer is null &&
                arrayCreation.DimensionSizes.Length == 1 &&
                arrayCreation.DimensionSizes[0].ConstantValue.HasValue &&
                arrayCreation.DimensionSizes[0].ConstantValue.Value is int size &&
                size == 0)
            {
                return true;
            }
        }

        if (current is ICollectionExpressionOperation { Elements.Length: 0 })
        {
            return true;
        }

        if (current is IInvocationOperation inv &&
            string.Equals(inv.TargetMethod.Name, "Empty", StringComparison.Ordinal) &&
            Il2CppSymbols.IsExactType(inv.TargetMethod.ContainingType, "System", "Array"))
        {
            return true;
        }

        return false;
    }
}
