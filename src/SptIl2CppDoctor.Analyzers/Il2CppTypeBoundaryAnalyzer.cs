using System.Collections.Concurrent;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace SptIl2CppDoctor.Analyzers;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class Il2CppTypeBoundaryAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(DiagnosticDescriptors.Sptil013InvalidIl2CppCastOrPattern);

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
            var runtimeVersion = Il2CppSymbols.GetIl2CppInteropRuntimeVersion(compilationContext.Compilation);
            var supportsGenericInstantiationWrappers = Il2CppSymbols.IsVersionAtLeast(runtimeVersion, 1, 6, 30);
            var lazyPrivateProbe = new Lazy<CSharpCompilation>(
                () => Il2CppSymbols.CreatePrivateMetadataProbe(compilationContext.Compilation),
                LazyThreadSafetyMode.ExecutionAndPublication);
            var subtypeIndex = new SubtypeInterfaceIndex(compilationContext.Compilation, lazyPrivateProbe);

            compilationContext.RegisterOperationAction(
                opCtx => AnalyzeIsType(opCtx, subtypeIndex, lazyPrivateProbe, deferOverlapping, supportsGenericInstantiationWrappers),
                OperationKind.IsType);

            compilationContext.RegisterOperationAction(
                opCtx => AnalyzeConversion(opCtx, subtypeIndex, lazyPrivateProbe, deferOverlapping, supportsGenericInstantiationWrappers),
                OperationKind.Conversion);

            compilationContext.RegisterOperationAction(
                opCtx => AnalyzeDeclarationPattern(opCtx, subtypeIndex, lazyPrivateProbe, deferOverlapping, supportsGenericInstantiationWrappers),
                OperationKind.DeclarationPattern);

            compilationContext.RegisterOperationAction(
                opCtx => AnalyzeTypePattern(opCtx, subtypeIndex, lazyPrivateProbe, deferOverlapping, supportsGenericInstantiationWrappers),
                OperationKind.TypePattern);

            compilationContext.RegisterOperationAction(
                opCtx => AnalyzeRecursivePattern(opCtx, subtypeIndex, lazyPrivateProbe, deferOverlapping, supportsGenericInstantiationWrappers),
                OperationKind.RecursivePattern);
        });
    }

    private static void AnalyzeIsType(
        OperationAnalysisContext context,
        SubtypeInterfaceIndex subtypeIndex,
        Lazy<CSharpCompilation> lazyPrivateProbe,
        bool deferOverlapping,
        bool supportsGenericInstantiationWrappers)
    {
        var isTypeOp = (IIsTypeOperation)context.Operation;
        var sourceType = ResolveOperandIl2CppType(isTypeOp.ValueOperand);
        if (sourceType is null)
        {
            return;
        }

        EvaluateTypeBoundary(context, sourceType, isTypeOp.TypeOperand, isTypeOp.Syntax.GetLocation(), subtypeIndex, lazyPrivateProbe, deferOverlapping, supportsGenericInstantiationWrappers);
    }

    private static void AnalyzeConversion(
        OperationAnalysisContext context,
        SubtypeInterfaceIndex subtypeIndex,
        Lazy<CSharpCompilation> lazyPrivateProbe,
        bool deferOverlapping,
        bool supportsGenericInstantiationWrappers)
    {
        var conversionOp = (IConversionOperation)context.Operation;
        if (conversionOp.IsImplicit || conversionOp.Conversion.IsUserDefined)
        {
            return;
        }

        var sourceType = ResolveOperandIl2CppType(conversionOp.Operand);
        if (sourceType is null)
        {
            return;
        }

        EvaluateTypeBoundary(context, sourceType, conversionOp.Type, conversionOp.Syntax.GetLocation(), subtypeIndex, lazyPrivateProbe, deferOverlapping, supportsGenericInstantiationWrappers);
    }

    private static void AnalyzeDeclarationPattern(
        OperationAnalysisContext context,
        SubtypeInterfaceIndex subtypeIndex,
        Lazy<CSharpCompilation> lazyPrivateProbe,
        bool deferOverlapping,
        bool supportsGenericInstantiationWrappers)
    {
        var patternOp = (IDeclarationPatternOperation)context.Operation;
        if (patternOp.MatchesNull || patternOp.MatchedType is null)
        {
            return;
        }

        var sourceType = ResolvePatternIl2CppInputType(patternOp);
        if (sourceType is null)
        {
            return;
        }

        EvaluateTypeBoundary(context, sourceType, patternOp.MatchedType, patternOp.Syntax.GetLocation(), subtypeIndex, lazyPrivateProbe, deferOverlapping, supportsGenericInstantiationWrappers);
    }

    private static void AnalyzeTypePattern(
        OperationAnalysisContext context,
        SubtypeInterfaceIndex subtypeIndex,
        Lazy<CSharpCompilation> lazyPrivateProbe,
        bool deferOverlapping,
        bool supportsGenericInstantiationWrappers)
    {
        var patternOp = (ITypePatternOperation)context.Operation;
        var sourceType = ResolvePatternIl2CppInputType(patternOp);
        if (sourceType is null)
        {
            return;
        }

        EvaluateTypeBoundary(context, sourceType, patternOp.MatchedType, patternOp.Syntax.GetLocation(), subtypeIndex, lazyPrivateProbe, deferOverlapping, supportsGenericInstantiationWrappers);
    }

    private static void AnalyzeRecursivePattern(
        OperationAnalysisContext context,
        SubtypeInterfaceIndex subtypeIndex,
        Lazy<CSharpCompilation> lazyPrivateProbe,
        bool deferOverlapping,
        bool supportsGenericInstantiationWrappers)
    {
        var patternOp = (IRecursivePatternOperation)context.Operation;
        if (patternOp.MatchedType is null ||
            patternOp.Syntax is not RecursivePatternSyntax { Type: not null })
        {
            return;
        }

        var sourceType = ResolvePatternIl2CppInputType(patternOp);
        if (sourceType is null)
        {
            return;
        }

        EvaluateTypeBoundary(context, sourceType, patternOp.MatchedType, patternOp.Syntax.GetLocation(), subtypeIndex, lazyPrivateProbe, deferOverlapping, supportsGenericInstantiationWrappers);
    }

    private static void EvaluateTypeBoundary(
        OperationAnalysisContext context,
        ITypeSymbol sourceType,
        ITypeSymbol? targetType,
        Location location,
        SubtypeInterfaceIndex subtypeIndex,
        Lazy<CSharpCompilation> lazyPrivateProbe,
        bool deferOverlapping,
        bool supportsGenericInstantiationWrappers)
    {
        if (targetType is null || targetType.TypeKind is TypeKind.Error or TypeKind.TypeParameter)
        {
            return;
        }

        var staticConversion = context.Compilation.ClassifyConversion(sourceType, targetType);
        if (staticConversion.IsIdentity || (staticConversion.IsImplicit && staticConversion.IsReference))
        {
            return;
        }

        // 1. Boxed primitive, enum, or blittable struct: C# 'is'/'as'/pattern ignores PassSptBoxingConversions op_Explicit
        if (targetType.IsValueType)
        {
            if (deferOverlapping &&
                IsUpstreamBoxedInterfaceToIl2CppValueType(sourceType, targetType, context.Compilation, lazyPrivateProbe))
            {
                return;
            }

            var unboxedTarget = UnwrapNullableValueType(targetType);
            Report(
                context,
                location,
                $"C# casts, 'is', 'as', and pattern matching cannot unbox IL2CPP value type '{FormatType(targetType)}' from '{FormatType(sourceType)}' (without a user-defined op_Explicit boxing operator); call '.Unbox<{FormatType(unboxedTarget)}>()' instead");
            return;
        }

        // 2. IL2CppArrayBase<T> family (covered by upstream SPT0101 in deferred mode) or managed CLR T[] array
        if (IsIl2CppArrayType(targetType))
        {
            if (deferOverlapping)
            {
                return;
            }

            Report(
                context,
                location,
                $"C# casts, 'is', 'as', and pattern matching on '{FormatType(sourceType)}' fail for IL2CPP array wrapper '{FormatType(targetType)}' because Il2CppObjectPool does not materialize most-derived array wrappers; use '.TryCast<{FormatType(targetType)}>()' or '.Cast<{FormatType(targetType)}>()' instead");
            return;
        }

        if (targetType.TypeKind == TypeKind.Array)
        {
            Report(
                context,
                location,
                $"C# casts, 'is', 'as', and pattern matching cannot cast IL2CPP object '{FormatType(sourceType)}' to managed CLR array '{FormatType(targetType)}'; use '.TryCast<Il2CppStructArray<T>>()', '.TryCast<Il2CppReferenceArray<T>>()', or '.TryCast<Il2CppStringArray>()' instead");
            return;
        }

        // 3. Generic IL2CPP instantiation:
        //    - Il2CppInterop.Runtime <= 1.6.29: Il2CppWrapperTypes.Resolve skips all inflated generic classes.
        //    - Il2CppInterop.Runtime >= 1.6.30: Il2CppWrapperTypes.FindInstantiation materializes generated
        //      generic IL2CPP classes when every type argument resolves via FindArgument (primitives, string,
        //      generated IL2CPP wrappers, 1D Il2Cpp*Array, or nested resolvable generics); fall through to
        //      step 4 so interface -> unimplemented generic class checks still apply.
        //    - Generic IL2CPP interfaces and generic classes with non-generated / unresolvable type arguments
        //      still fail at runtime (upstream SPT0101 checks TypeKind.Class only, so keep generic interfaces
        //      active in deferred mode).
        if (targetType is INamedTypeSymbol { IsGenericType: true } genericTarget &&
            Il2CppSymbols.IsIl2CppReferenceOrInterface(genericTarget) &&
            !Il2CppSymbols.IsManagedIl2CppSubclass(genericTarget, context.Compilation))
        {
            if (supportsGenericInstantiationWrappers &&
                genericTarget.TypeKind == TypeKind.Class &&
                IsResolvableGenericClassInstantiation(genericTarget, context.Compilation, lazyPrivateProbe))
            {
                // Materialized by Il2CppObjectPool in 1.6.30+; fall through to step 4 for interface-compatibility checks.
            }
            else
            {
                if (deferOverlapping && genericTarget.TypeKind == TypeKind.Class)
                {
                    return;
                }

                if (genericTarget.TypeKind == TypeKind.Interface)
                {
                    Report(
                        context,
                        location,
                        $"C# casts, 'is', 'as', and pattern matching on '{FormatType(sourceType)}' fail for generic IL2CPP interface '{FormatType(genericTarget)}'; use '.TryCast<{FormatType(genericTarget)}>()' or '.Cast<{FormatType(genericTarget)}>()' instead");
                    return;
                }

                var reason = supportsGenericInstantiationWrappers
                    ? "because Il2CppObjectPool only resolves generic instantiations whose wrapper and type arguments are generated IL2CPP types (or primitives, string, or 1D Il2Cpp*Array)"
                    : "on Il2CppInterop.Runtime <= 1.6.29 because Il2CppObjectPool only resolves non-generic most-derived wrappers before 1.6.30";

                Report(
                    context,
                    location,
                    $"C# casts, 'is', 'as', and pattern matching on '{FormatType(sourceType)}' fail for generic IL2CPP type '{FormatType(genericTarget)}' {reason}; use '.TryCast<{FormatType(genericTarget)}>()' or '.Cast<{FormatType(genericTarget)}>()' instead");
                return;
            }
        }

        // 4. Unimplemented interface under UnsealClasses or unbridged System.* collection/dictionary interface
        if (sourceType.TypeKind == TypeKind.Interface &&
            targetType is INamedTypeSymbol { TypeKind: TypeKind.Class } targetClass &&
            Il2CppSymbols.IsIl2CppReferenceOrInterface(targetClass))
        {
            if (ImplementsInterfaceConvertible(context.Compilation, targetClass, sourceType) ||
                IsOpenHierarchyRootClass(targetClass) ||
                (sourceType is INamedTypeSymbol srcIface && subtypeIndex.HasSubtypeImplementing(targetClass, srcIface)))
            {
                return;
            }

            Report(
                context,
                location,
                $"C# casts, 'is', 'as', and pattern matching from interface '{FormatType(sourceType)}' to unsealed IL2CPP wrapper '{FormatType(targetClass)}' fail at runtime because '{FormatType(targetClass)}' does not implement '{FormatType(sourceType)}'; use '.TryCast<{FormatType(targetClass)}>()' or verify the target type");
            return;
        }

        if (sourceType is INamedTypeSymbol { TypeKind: TypeKind.Class } sourceClass &&
            targetType is INamedTypeSymbol { TypeKind: TypeKind.Interface } targetInterface)
        {
            if (IsOpenHierarchyRootClass(sourceClass))
            {
                if (Il2CppSymbols.ImplementsInterface(targetInterface, "Il2CppInterop.Runtime.InteropTypes", "IIl2CppObjectBase") ||
                    IsBridgedSystemInterface(targetInterface) ||
                    subtypeIndex.HasManagedSubtypeImplementing(targetInterface))
                {
                    return;
                }

                ReportUnimplementedInterface(context, location, sourceClass, targetInterface);
                return;
            }

            if (subtypeIndex.HasSubtypeImplementing(sourceClass, targetInterface))
            {
                return;
            }

            ReportUnimplementedInterface(context, location, sourceClass, targetInterface);
            return;
        }

        if (sourceType is INamedTypeSymbol { TypeKind: TypeKind.Interface } sourceIface &&
            targetType is INamedTypeSymbol { TypeKind: TypeKind.Interface } targetIface &&
            !Il2CppSymbols.ImplementsInterface(targetIface, "Il2CppInterop.Runtime.InteropTypes", "IIl2CppObjectBase") &&
            !IsBridgedSystemInterface(targetIface) &&
            !subtypeIndex.HasManagedTypeImplementingBoth(sourceIface, targetIface))
        {
            ReportUnimplementedInterface(context, location, sourceIface, targetIface);
        }
    }

    private static void ReportUnimplementedInterface(
        OperationAnalysisContext context,
        Location location,
        ITypeSymbol sourceType,
        INamedTypeSymbol targetInterface)
    {
        if (IsSystemDictionaryInterface(targetInterface))
        {
            Report(
                context,
                location,
                $"IL2CPP dictionaries are not bridged to '{FormatType(targetInterface)}' (PassSptBridgeSystemInterfaces does not bridge IDictionary); convert via 'Il2CppConversions.ToManagedDictionary' or cast to 'Il2CppSystem.Collections.Generic.Dictionary<TKey, TValue>' via '.TryCast<...>()'");
            return;
        }

        var advice = Il2CppSymbols.ImplementsInterface(targetInterface, "Il2CppInterop.Runtime.InteropTypes", "IIl2CppObjectBase")
            ? $"use '.TryCast<{FormatType(targetInterface)}>()' or '.Cast<{FormatType(targetInterface)}>()'"
            : "verify the target interface (PassSptUnsealClasses suppresses CS8121 on unsealed IL2CPP wrappers)";

        Report(
            context,
            location,
            $"C# casts, 'is', 'as', and pattern matching from '{FormatType(sourceType)}' to unimplemented interface '{FormatType(targetInterface)}' fail at runtime; {advice}");
    }

    private static void Report(OperationAnalysisContext context, Location location, string message)
    {
        context.ReportDiagnostic(
            Diagnostic.Create(
                DiagnosticDescriptors.Sptil013InvalidIl2CppCastOrPattern,
                location,
                message));
    }

    private static ITypeSymbol? ResolveOperandIl2CppType(IOperation operand)
    {
        if (Il2CppSymbols.IsIl2CppReferenceOrInterface(operand.Type))
        {
            return operand.Type;
        }

        if (operand.Type?.SpecialType is SpecialType.System_Object or SpecialType.System_ValueType)
        {
            var current = operand;
            while (current is IConversionOperation conversion &&
                   conversion.Type?.SpecialType is SpecialType.System_Object or SpecialType.System_ValueType)
            {
                current = conversion.Operand;
                if (Il2CppSymbols.IsIl2CppReferenceOrInterface(current.Type))
                {
                    return current.Type;
                }
            }
        }

        return null;
    }

    private static ITypeSymbol? ResolvePatternIl2CppInputType(IPatternOperation patternOp)
    {
        if (Il2CppSymbols.IsIl2CppReferenceOrInterface(patternOp.InputType))
        {
            return patternOp.InputType;
        }

        if (patternOp.InputType?.SpecialType is SpecialType.System_Object or SpecialType.System_ValueType)
        {
            for (var parent = patternOp.Parent; parent is not null; parent = parent.Parent)
            {
                if (parent is IIsPatternOperation isPattern)
                {
                    return ResolveOperandIl2CppType(isPattern.Value);
                }

                if (parent is ISwitchOperation switchOp)
                {
                    return ResolveOperandIl2CppType(switchOp.Value);
                }

                if (parent is ISwitchExpressionOperation switchExpr)
                {
                    return ResolveOperandIl2CppType(switchExpr.Value);
                }

                if (parent is not (IPatternOperation or ICaseClauseOperation or ISwitchCaseOperation or ISwitchExpressionArmOperation))
                {
                    break;
                }
            }
        }

        return null;
    }

    private static bool IsUpstreamBoxedInterfaceToIl2CppValueType(
        ITypeSymbol sourceType,
        ITypeSymbol targetType,
        Compilation compilation,
        Lazy<CSharpCompilation> lazyPrivateProbe)
    {
        if (sourceType.TypeKind != TypeKind.Interface ||
            !Il2CppSymbols.ImplementsInterface(sourceType, "Il2CppInterop.Runtime.InteropTypes", "IIl2CppObjectBase"))
        {
            return false;
        }

        if (targetType is not INamedTypeSymbol namedTarget ||
            namedTarget.TypeKind is not (TypeKind.Struct or TypeKind.Enum) ||
            namedTarget.SpecialType != SpecialType.None)
        {
            return false;
        }

        if (Il2CppSymbols.IsIl2CppGeneratedWrapper(namedTarget, compilation, lazyPrivateProbe.Value))
        {
            return true;
        }

        return !SymbolEqualityComparer.Default.Equals(namedTarget.OriginalDefinition.ContainingAssembly, compilation.Assembly) &&
               Il2CppSymbols.ImplementsInterface(namedTarget, "Il2CppInterop.Runtime.InteropTypes", "IIl2CppObjectBase");
    }

    private static ITypeSymbol UnwrapNullableValueType(ITypeSymbol valueType)
    {
        if (valueType is INamedTypeSymbol
            {
                OriginalDefinition.SpecialType: SpecialType.System_Nullable_T,
                TypeArguments.Length: 1
            } nullable)
        {
            return nullable.TypeArguments[0];
        }

        return valueType;
    }

    private static bool IsResolvableGenericClassInstantiation(
        INamedTypeSymbol genericClass,
        Compilation compilation,
        Lazy<CSharpCompilation> lazyPrivateProbe)
    {
        if (!Il2CppSymbols.IsIl2CppGeneratedWrapper(genericClass, compilation, lazyPrivateProbe.Value))
        {
            return false;
        }

        return AreAllGenericTypeArgumentsResolvable(genericClass, compilation, lazyPrivateProbe, depth: 0);
    }

    private static bool AreAllGenericTypeArgumentsResolvable(
        INamedTypeSymbol namedType,
        Compilation compilation,
        Lazy<CSharpCompilation> lazyPrivateProbe,
        int depth)
    {
        if (depth > 16)
        {
            return false;
        }

        for (var current = namedType; current is not null; current = current.ContainingType)
        {
            foreach (var typeArg in current.TypeArguments)
            {
                if (!IsResolvableGenericTypeArgument(typeArg, compilation, lazyPrivateProbe, depth + 1))
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static bool IsResolvableGenericTypeArgument(
        ITypeSymbol typeArg,
        Compilation compilation,
        Lazy<CSharpCompilation> lazyPrivateProbe,
        int depth)
    {
        if (depth > 16)
        {
            return false;
        }

        if (typeArg.TypeKind is TypeKind.Error or TypeKind.TypeParameter)
        {
            return true;
        }

        switch (typeArg.SpecialType)
        {
            case SpecialType.System_Boolean:
            case SpecialType.System_Char:
            case SpecialType.System_SByte:
            case SpecialType.System_Byte:
            case SpecialType.System_Int16:
            case SpecialType.System_UInt16:
            case SpecialType.System_Int32:
            case SpecialType.System_UInt32:
            case SpecialType.System_Int64:
            case SpecialType.System_UInt64:
            case SpecialType.System_Single:
            case SpecialType.System_Double:
            case SpecialType.System_IntPtr:
            case SpecialType.System_UIntPtr:
            case SpecialType.System_String:
                return true;
        }

        if (typeArg is not INamedTypeSymbol namedArg)
        {
            return false;
        }

        var original = namedArg.OriginalDefinition;
        if (Il2CppSymbols.HasFullNamespace(original.ContainingNamespace, "Il2CppInterop.Runtime.InteropTypes.Arrays"))
        {
            if (original.MetadataName == "Il2CppStringArray")
            {
                return true;
            }

            if (original.MetadataName is "Il2CppStructArray`1" or "Il2CppReferenceArray`1" &&
                namedArg.TypeArguments.Length == 1)
            {
                return IsResolvableGenericTypeArgument(namedArg.TypeArguments[0], compilation, lazyPrivateProbe, depth + 1);
            }

            return false;
        }

        // Il2CppWrapperTypes.FindWrapper maps System.String to CLR typeof(string), never Il2CppSystem.String.
        if (Il2CppSymbols.IsExactType(original, "Il2CppSystem", "String"))
        {
            return false;
        }

        if (!Il2CppSymbols.IsIl2CppGeneratedWrapper(namedArg, compilation, lazyPrivateProbe.Value))
        {
            return false;
        }

        return !namedArg.IsGenericType ||
               AreAllGenericTypeArgumentsResolvable(namedArg, compilation, lazyPrivateProbe, depth + 1);
    }

    private static bool IsIl2CppArrayType(ITypeSymbol type)
    {
        for (var current = type as INamedTypeSymbol; current is not null; current = current.BaseType)
        {
            var original = current.OriginalDefinition;
            if (Il2CppSymbols.HasFullNamespace(original.ContainingNamespace, "Il2CppInterop.Runtime.InteropTypes.Arrays") &&
                original.MetadataName is "Il2CppArrayBase`1" or "Il2CppArrayBase")
            {
                return true;
            }
        }

        return false;
    }

    private static bool ImplementsInterfaceConvertible(Compilation compilation, INamedTypeSymbol classType, ITypeSymbol interfaceType)
    {
        var conversion = compilation.ClassifyConversion(classType, interfaceType);
        return conversion.IsIdentity || (conversion.IsImplicit && conversion.IsReference);
    }

    private static bool IsOpenHierarchyRootClass(INamedTypeSymbol classType)
    {
        var original = classType.OriginalDefinition;
        return Il2CppSymbols.IsExactType(original, "Il2CppInterop.Runtime.InteropTypes", "Il2CppObjectBase") ||
               Il2CppSymbols.IsExactType(original, "Il2CppSystem", "Object") ||
               Il2CppSymbols.IsExactType(original, "Il2CppSystem", "ValueType") ||
               Il2CppSymbols.IsExactType(original, "UnityEngine", "Object") ||
               Il2CppSymbols.IsExactType(original, "UnityEngine", "Component") ||
               Il2CppSymbols.IsExactType(original, "UnityEngine", "Behaviour") ||
               Il2CppSymbols.IsExactType(original, "UnityEngine", "MonoBehaviour") ||
               Il2CppSymbols.IsExactType(original, "UnityEngine", "ScriptableObject");
    }

    private static bool IsBridgedSystemInterface(INamedTypeSymbol interfaceType)
    {
        var original = interfaceType.OriginalDefinition;
        if (Il2CppSymbols.IsExactType(original, "System", "IDisposable") ||
            Il2CppSymbols.IsExactType(original, "System.Collections", "IEnumerable") ||
            Il2CppSymbols.IsExactType(original, "System.Collections", "IEnumerator"))
        {
            return true;
        }

        if (!Il2CppSymbols.HasFullNamespace(original.ContainingNamespace, "System.Collections.Generic"))
        {
            return false;
        }

        return original.MetadataName is
            "IEnumerable`1" or
            "IEnumerator`1" or
            "IReadOnlyCollection`1" or
            "IReadOnlyList`1" or
            "ICollection`1" or
            "IList`1";
    }

    private static bool IsSystemDictionaryInterface(INamedTypeSymbol interfaceType)
    {
        var original = interfaceType.OriginalDefinition;
        if (Il2CppSymbols.IsExactType(original, "System.Collections", "IDictionary"))
        {
            return true;
        }

        return Il2CppSymbols.HasFullNamespace(original.ContainingNamespace, "System.Collections.Generic") &&
               original.MetadataName is "IDictionary`2" or "IReadOnlyDictionary`2";
    }

    private static string FormatType(ITypeSymbol type)
    {
        return type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
    }

    private sealed class SubtypeInterfaceIndex
    {
        private sealed class AncestorSubtypeBucket
        {
            public HashSet<INamedTypeSymbol> InterfaceOriginals { get; } = new(SymbolEqualityComparer.Default);
            public List<INamedTypeSymbol> DerivedClasses { get; } = new();
        }

        private readonly Compilation _compilation;
        private readonly Lazy<CSharpCompilation> _lazyPrivateProbe;
        private readonly ConcurrentDictionary<IAssemblySymbol, Lazy<Dictionary<INamedTypeSymbol, AncestorSubtypeBucket>>> _assemblyIndexes =
            new(SymbolEqualityComparer.Default);
        private readonly ConcurrentDictionary<IAssemblySymbol, Lazy<List<INamedTypeSymbol>>> _managedIl2CppClassesByAssembly =
            new(SymbolEqualityComparer.Default);

        public SubtypeInterfaceIndex(Compilation compilation, Lazy<CSharpCompilation> lazyPrivateProbe)
        {
            _compilation = compilation;
            _lazyPrivateProbe = lazyPrivateProbe;
        }

        public bool HasSubtypeImplementing(INamedTypeSymbol baseClass, INamedTypeSymbol targetInterface)
        {
            var baseOriginal = baseClass.OriginalDefinition;

            if (AssemblyHasSubtypeImplementing(_compilation.Assembly, baseOriginal, targetInterface) ||
                AssemblyHasSubtypeImplementing(baseOriginal.ContainingAssembly, baseOriginal, targetInterface))
            {
                return true;
            }

            var baseAsmName = baseOriginal.ContainingAssembly?.Name;
            if (string.IsNullOrEmpty(baseAsmName))
            {
                return false;
            }

            foreach (var reference in _compilation.References)
            {
                if (_compilation.GetAssemblyOrModuleSymbol(reference) is not IAssemblySymbol candidateAsm ||
                    SymbolEqualityComparer.Default.Equals(candidateAsm, baseOriginal.ContainingAssembly))
                {
                    continue;
                }

                if (!ReferencesAssemblyByName(candidateAsm, baseAsmName!))
                {
                    continue;
                }

                if (AssemblyHasSubtypeImplementing(candidateAsm, baseOriginal, targetInterface))
                {
                    return true;
                }
            }

            return false;
        }

        public bool HasManagedSubtypeImplementing(INamedTypeSymbol targetInterface)
        {
            var targetAsm = targetInterface.OriginalDefinition.ContainingAssembly;
            foreach (var candidateAsm in EnumerateAssembliesSeeingInterface(targetAsm, secondInterfaceAssembly: null))
            {
                var managedClasses = _managedIl2CppClassesByAssembly.GetOrAdd(
                    candidateAsm,
                    asm => new Lazy<List<INamedTypeSymbol>>(() => CollectManagedIl2CppClasses(asm), LazyThreadSafetyMode.ExecutionAndPublication)).Value;
                foreach (var managedClass in managedClasses)
                {
                    if (CanSubtypeImplementInterface(managedClass, targetInterface))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        public bool HasManagedTypeImplementingBoth(INamedTypeSymbol firstInterface, INamedTypeSymbol secondInterface)
        {
            var firstAsm = firstInterface.OriginalDefinition.ContainingAssembly;
            var secondAsm = secondInterface.OriginalDefinition.ContainingAssembly;
            foreach (var candidateAsm in EnumerateAssembliesSeeingInterface(firstAsm, secondAsm))
            {
                var managedClasses = _managedIl2CppClassesByAssembly.GetOrAdd(
                    candidateAsm,
                    asm => new Lazy<List<INamedTypeSymbol>>(() => CollectManagedIl2CppClasses(asm), LazyThreadSafetyMode.ExecutionAndPublication)).Value;
                foreach (var managedClass in managedClasses)
                {
                    if (CanSubtypeImplementInterface(managedClass, firstInterface) &&
                        CanSubtypeImplementInterface(managedClass, secondInterface))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private IEnumerable<IAssemblySymbol> EnumerateAssembliesSeeingInterface(
            IAssemblySymbol? firstInterfaceAssembly,
            IAssemblySymbol? secondInterfaceAssembly)
        {
            yield return _compilation.Assembly;

            foreach (var reference in _compilation.References)
            {
                if (_compilation.GetAssemblyOrModuleSymbol(reference) is not IAssemblySymbol candidateAsm ||
                    SymbolEqualityComparer.Default.Equals(candidateAsm, _compilation.Assembly) ||
                    IsCoreBclAssemblyName(candidateAsm.Name) ||
                    IsIl2CppRuntimeOrGeneratedAssembly(candidateAsm))
                {
                    continue;
                }

                if (firstInterfaceAssembly is not null &&
                    !SymbolEqualityComparer.Default.Equals(candidateAsm, firstInterfaceAssembly) &&
                    !ReferencesAssemblyByName(candidateAsm, firstInterfaceAssembly.Name))
                {
                    continue;
                }

                if (secondInterfaceAssembly is not null &&
                    !SymbolEqualityComparer.Default.Equals(candidateAsm, secondInterfaceAssembly) &&
                    !ReferencesAssemblyByName(candidateAsm, secondInterfaceAssembly.Name))
                {
                    continue;
                }

                yield return candidateAsm;
            }
        }

        private bool IsIl2CppRuntimeOrGeneratedAssembly(IAssemblySymbol assembly) =>
            assembly.Name.StartsWith("Il2CppInterop.", StringComparison.OrdinalIgnoreCase) ||
            Il2CppSymbols.IsExternalAsmResolverIl2CppAssembly(assembly, _compilation);

        private static bool IsCoreBclAssemblyName(string assemblyName) =>
            assemblyName.Equals("mscorlib", StringComparison.OrdinalIgnoreCase) ||
            assemblyName.Equals("netstandard", StringComparison.OrdinalIgnoreCase) ||
            assemblyName.Equals("System.Private.CoreLib", StringComparison.OrdinalIgnoreCase) ||
            assemblyName.Equals("System.Runtime", StringComparison.OrdinalIgnoreCase) ||
            assemblyName.StartsWith("System.", StringComparison.OrdinalIgnoreCase) ||
            assemblyName.StartsWith("Microsoft.", StringComparison.OrdinalIgnoreCase);

        private bool AssemblyHasSubtypeImplementing(
            IAssemblySymbol? assembly,
            INamedTypeSymbol baseOriginal,
            INamedTypeSymbol targetInterface)
        {
            if (assembly is null)
            {
                return false;
            }

            var map = _assemblyIndexes.GetOrAdd(
                assembly,
                asm => new Lazy<Dictionary<INamedTypeSymbol, AncestorSubtypeBucket>>(() => BuildAssemblyIndex(asm), LazyThreadSafetyMode.ExecutionAndPublication)).Value;
            if (!map.TryGetValue(baseOriginal, out var bucket) ||
                !bucket.InterfaceOriginals.Contains(targetInterface.OriginalDefinition))
            {
                return false;
            }

            foreach (var derivedClass in bucket.DerivedClasses)
            {
                if (CanSubtypeImplementInterface(derivedClass, targetInterface))
                {
                    return true;
                }
            }

            return false;
        }

        private bool CanSubtypeImplementInterface(INamedTypeSymbol derivedClass, INamedTypeSymbol targetInterface)
        {
            if (ImplementsInterfaceConvertible(_compilation, derivedClass, targetInterface))
            {
                return true;
            }

            if (!derivedClass.IsGenericType)
            {
                return false;
            }

            var expectedOriginal = targetInterface.OriginalDefinition;
            foreach (var iface in derivedClass.AllInterfaces)
            {
                if (SymbolEqualityComparer.Default.Equals(iface.OriginalDefinition, expectedOriginal))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool ReferencesAssemblyByName(IAssemblySymbol assembly, string targetAssemblyName)
        {
            foreach (var module in assembly.Modules)
            {
                foreach (var referenced in module.ReferencedAssemblies)
                {
                    if (string.Equals(referenced.Name, targetAssemblyName, StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private static Dictionary<INamedTypeSymbol, AncestorSubtypeBucket> BuildAssemblyIndex(IAssemblySymbol assembly)
        {
            var map = new Dictionary<INamedTypeSymbol, AncestorSubtypeBucket>(SymbolEqualityComparer.Default);
            VisitNamespace(assembly.GlobalNamespace, map);
            return map;
        }

        private static void VisitNamespace(
            INamespaceSymbol ns,
            Dictionary<INamedTypeSymbol, AncestorSubtypeBucket> map)
        {
            foreach (var member in ns.GetMembers())
            {
                if (member is INamespaceSymbol childNs)
                {
                    VisitNamespace(childNs, map);
                }
                else if (member is INamedTypeSymbol childType)
                {
                    VisitType(childType, map);
                }
            }
        }

        private static void VisitType(
            INamedTypeSymbol type,
            Dictionary<INamedTypeSymbol, AncestorSubtypeBucket> map)
        {
            if (type.TypeKind == TypeKind.Class && type.AllInterfaces.Length > 0)
            {
                for (var ancestor = type.BaseType; ancestor is not null; ancestor = ancestor.BaseType)
                {
                    var ancestorOriginal = ancestor.OriginalDefinition;
                    if (!map.TryGetValue(ancestorOriginal, out var bucket))
                    {
                        bucket = new AncestorSubtypeBucket();
                        map[ancestorOriginal] = bucket;
                    }

                    bucket.DerivedClasses.Add(type);
                    foreach (var iface in type.AllInterfaces)
                    {
                        bucket.InterfaceOriginals.Add(iface.OriginalDefinition);
                    }
                }
            }

            foreach (var nested in type.GetTypeMembers())
            {
                VisitType(nested, map);
            }
        }

        private List<INamedTypeSymbol> CollectManagedIl2CppClasses(IAssemblySymbol assembly)
        {
            var list = new List<INamedTypeSymbol>();
            CollectFromNamespace(assembly.GlobalNamespace, list);
            return list;
        }

        private void CollectFromNamespace(INamespaceSymbol ns, List<INamedTypeSymbol> list)
        {
            foreach (var member in ns.GetMembers())
            {
                if (member is INamespaceSymbol childNs)
                {
                    CollectFromNamespace(childNs, list);
                }
                else if (member is INamedTypeSymbol childType)
                {
                    CollectFromType(childType, list);
                }
            }
        }

        private void CollectFromType(INamedTypeSymbol type, List<INamedTypeSymbol> list)
        {
            if (type.TypeKind == TypeKind.Class &&
                !type.IsStatic &&
                type.AllInterfaces.Length > 0 &&
                Il2CppSymbols.InheritsFrom(type, "Il2CppInterop.Runtime.InteropTypes", "Il2CppObjectBase") &&
                !Il2CppSymbols.IsIl2CppGeneratedWrapper(type, _compilation, _lazyPrivateProbe.Value))
            {
                list.Add(type);
            }

            foreach (var nested in type.GetTypeMembers())
            {
                CollectFromType(nested, list);
            }
        }
    }
}
