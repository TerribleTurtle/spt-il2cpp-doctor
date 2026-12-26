using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace SptIl2CppDoctor.Analyzers;

internal static class ClassInjectionExportSignatureAnalyzer
{
    private static readonly ImmutableHashSet<string> ZeroArgUnityCallbackNames =
        ImmutableHashSet.Create(
            StringComparer.Ordinal,
            "Awake",
            "Start",
            "Update",
            "FixedUpdate",
            "LateUpdate",
            "OnGUI",
            "OnDestroy",
            "OnEnable",
            "OnDisable",
            "Reset",
            "OnApplicationQuit",
            "OnBecameVisible",
            "OnBecameInvisible",
            "OnBeforeTransformParentChanged",
            "OnTransformParentChanged",
            "OnTransformChildrenChanged",
            "OnRectTransformDimensionsChange",
            "OnCanvasGroupChanged",
            "OnCanvasHierarchyChanged",
            "OnValidate",
            "OnDrawGizmos",
            "OnDrawGizmosSelected",
            "OnPostRender",
            "OnPreCull",
            "OnPreRender",
            "OnWillRenderObject",
            "OnMouseDown",
            "OnMouseDrag",
            "OnMouseEnter",
            "OnMouseExit",
            "OnMouseOver",
            "OnMouseUp",
            "OnMouseUpAsButton",
            "OnParticleSystemStopped",
            "OnAnimatorMove");

    private static readonly ImmutableHashSet<string> OneArgUnityCallbackNames =
        ImmutableHashSet.Create(
            StringComparer.Ordinal,
            "OnApplicationFocus",
            "OnApplicationPause",
            "OnParticleCollision",
            "OnTriggerEnter",
            "OnTriggerExit",
            "OnTriggerStay",
            "OnCollisionEnter",
            "OnCollisionExit",
            "OnCollisionStay",
            "OnTriggerEnter2D",
            "OnTriggerExit2D",
            "OnTriggerStay2D",
            "OnCollisionEnter2D",
            "OnCollisionExit2D",
            "OnCollisionStay2D",
            "OnControllerColliderHit",
            "OnAnimatorIK");

    private static readonly ImmutableHashSet<string> TwoArgUnityCallbackNames =
        ImmutableHashSet.Create(
            StringComparer.Ordinal,
            "OnAudioFilterRead",
            "OnRenderImage");

    private static bool MatchesUnityCallbackArity(IMethodSymbol method)
    {
        var paramCount = method.Parameters.Length;
        if (paramCount == 0 && ZeroArgUnityCallbackNames.Contains(method.Name))
        {
            return true;
        }

        if (paramCount is 0 or 1 && OneArgUnityCallbackNames.Contains(method.Name))
        {
            return true;
        }

        return paramCount == 2 && TwoArgUnityCallbackNames.Contains(method.Name);
    }

    internal static void AnalyzeExportedInstanceMethods(SymbolAnalysisContext context, INamedTypeSymbol namedType)
    {
        var compilation = context.Compilation;
        var candidateMethods = new List<IMethodSymbol>();
        var boundCleanMethodNames = new HashSet<string>(StringComparer.Ordinal);

        foreach (var member in namedType.GetMembers())
        {
            if (member is not IMethodSymbol method ||
                method.IsStatic ||
                !IsClassInjectorReflectedInstanceMethodKind(method.MethodKind) ||
                string.Equals(method.Name, "Finalize", StringComparison.Ordinal))
            {
                continue;
            }

            if (method.IsImplicitlyDeclared &&
                (method.AssociatedSymbol is null || method.AssociatedSymbol.IsImplicitlyDeclared))
            {
                continue;
            }

            candidateMethods.Add(method);

            if (!HasHideFromIl2Cpp(method) &&
                !TryFindUnsupportedExportReason(method, compilation, out _))
            {
                boundCleanMethodNames.Add(method.Name);
                foreach (var explicitImpl in method.ExplicitInterfaceImplementations)
                {
                    boundCleanMethodNames.Add(explicitImpl.Name);
                }
            }
        }

        if (candidateMethods.Count == 0)
        {
            return;
        }

        var il2CppSlotNames = CollectIl2CppVirtualAndInterfaceSlotNames(namedType, compilation);
        var isUnityScript =
            Il2CppSymbols.InheritsFrom(namedType, "UnityEngine", "MonoBehaviour") ||
            Il2CppSymbols.InheritsFrom(namedType, "UnityEngine", "ScriptableObject");
        var reportedSymbols = new HashSet<ISymbol>(SymbolEqualityComparer.Default);

        foreach (var method in candidateMethods)
        {
            if (HasHideFromIl2Cpp(method))
            {
                continue;
            }

            if (!TryFindUnsupportedExportReason(method, compilation, out var unsupportedReason))
            {
                continue;
            }

            var isDirectIl2CppOverrideOrExplicitImpl = IsDirectIl2CppOverrideOrInterfaceImplementation(method, compilation);

            // Methods overriding/implementing an IL2CPP slot, matching an unbound IL2CPP base/interface slot,
            // declaring a virtual/abstract generic method, or declaring an unbound Unity message callback
            // fail IL2CPP binding when unsupported types or generic parameters are used.
            var isUnboundNamedIl2CppOrUnitySlot =
                !boundCleanMethodNames.Contains(method.Name) &&
                (il2CppSlotNames.Contains(method.Name) ||
                 (isUnityScript && MatchesUnityCallbackArity(method)));

            // Non-virtual generic helpers using only bare type parameters T (IL2CPP_TYPE_MVAR) are handled cleanly
            // by ClassInjector.cs:544-548,1489-1539 without crashing; only virtual/abstract/override generics,
            // constructed-T IL2CPP params/returns (e.g. List<T>, Il2CppReferenceArray<T>), by-ref returns, or
            // closed generic managed Il2CppObjectBase subclasses crash ConvertMethodInfo / export 0x0 trampolines.
            var crashesOrExportsNullTrampoline = method.IsGenericMethod
                ? AllTypesPassRuntimeIsTypeSupported(method, compilation) &&
                  (method.IsVirtual ||
                   method.IsAbstract ||
                   method.IsOverride ||
                   method.RefKind != RefKind.None ||
                   HasConstructedGenericIl2CppOrClosedManagedGenericType(method, compilation))
                : AllTypesPassRuntimeIsTypeSupported(method, compilation);

            if (!crashesOrExportsNullTrampoline &&
                !isDirectIl2CppOverrideOrExplicitImpl &&
                !isUnboundNamedIl2CppOrUnitySlot)
            {
                continue;
            }

            var reportSymbol = method.AssociatedSymbol ?? (ISymbol)method;
            if (!reportedSymbols.Add(reportSymbol))
            {
                continue;
            }

            var message = BuildSptil012Message(
                namedType,
                reportSymbol,
                unsupportedReason,
                isDirectIl2CppOverrideOrExplicitImpl || isUnboundNamedIl2CppOrUnitySlot);

            context.ReportDiagnostic(
                Diagnostic.Create(
                    DiagnosticDescriptors.Sptil012UnsupportedIl2CppExportSignature,
                    Il2CppSymbols.GetPrimaryLocation(reportSymbol),
                    message));
        }
    }

    private static bool IsClassInjectorReflectedInstanceMethodKind(MethodKind kind)
    {
        return kind is
            MethodKind.Ordinary or
            MethodKind.ExplicitInterfaceImplementation or
            MethodKind.PropertyGet or
            MethodKind.PropertySet or
            MethodKind.EventAdd or
            MethodKind.EventRemove;
    }

    private static string BuildSptil012Message(
        INamedTypeSymbol namedType,
        ISymbol memberSymbol,
        string unsupportedReason,
        bool targetsIl2CppOrUnitySlot)
    {
        var kindLabel = memberSymbol.Kind == SymbolKind.Method ? "Method" : "Member";
        if (targetsIl2CppOrUnitySlot)
        {
            return $"{kindLabel} '{namedType.Name}.{memberSymbol.Name}' targets an IL2CPP or Unity callback slot but {unsupportedReason}; use IL2CPP-supported interop types or mark managed-only members with '[HideFromIl2Cpp]'";
        }

        return $"Injected {kindLabel.ToLowerInvariant()} '{namedType.Name}.{memberSymbol.Name}' {unsupportedReason} and cannot be marshaled by ClassInjector; add '[HideFromIl2Cpp]' so ClassInjector does not export or crash on an invalid native entry";
    }

    private static bool HasHideFromIl2Cpp(IMethodSymbol method)
    {
        if (Il2CppSymbols.HasAttribute(method, "Il2CppInterop.Runtime.Attributes", "HideFromIl2CppAttribute"))
        {
            return true;
        }

        return method.AssociatedSymbol is not null &&
               Il2CppSymbols.HasAttribute(method.AssociatedSymbol, "Il2CppInterop.Runtime.Attributes", "HideFromIl2CppAttribute");
    }

    private static HashSet<string> CollectIl2CppVirtualAndInterfaceSlotNames(INamedTypeSymbol namedType, Compilation compilation)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);

        for (var baseType = namedType.BaseType; baseType is not null; baseType = baseType.BaseType)
        {
            if (Il2CppSymbols.IsManagedIl2CppSubclass(baseType, compilation))
            {
                continue;
            }

            foreach (var member in baseType.GetMembers())
            {
                if (member is IMethodSymbol { IsStatic: false } baseMethod &&
                    IsClassInjectorReflectedInstanceMethodKind(baseMethod.MethodKind) &&
                    (baseMethod.IsVirtual || baseMethod.IsAbstract || baseMethod.IsOverride))
                {
                    names.Add(baseMethod.Name);
                }
            }
        }

        foreach (var iface in namedType.AllInterfaces)
        {
            if (!IsNativeIl2CppInterface(iface, compilation))
            {
                continue;
            }

            foreach (var member in iface.GetMembers())
            {
                if (member is IMethodSymbol { IsStatic: false } ifaceMethod &&
                    IsClassInjectorReflectedInstanceMethodKind(ifaceMethod.MethodKind))
                {
                    names.Add(ifaceMethod.Name);
                }
            }
        }

        return names;
    }

    private static bool IsDirectIl2CppOverrideOrInterfaceImplementation(IMethodSymbol method, Compilation compilation)
    {
        for (var overridden = method.OverriddenMethod; overridden is not null; overridden = overridden.OverriddenMethod)
        {
            if (!Il2CppSymbols.IsManagedIl2CppSubclass(overridden.ContainingType, compilation))
            {
                return true;
            }
        }

        foreach (var explicitImpl in method.ExplicitInterfaceImplementations)
        {
            if (IsNativeIl2CppInterface(explicitImpl.ContainingType, compilation))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryFindUnsupportedExportReason(
        IMethodSymbol method,
        Compilation compilation,
        out string reason)
    {
        if (method.IsGenericMethod)
        {
            reason = "declares generic type parameters (ClassInjector cannot emit generic method trampolines)";
            return true;
        }

        if (method.RefKind != RefKind.None)
        {
            reason = $"uses a by-ref return ('{FormatType(method.ReturnType)}')";
            return true;
        }

        if (!IsSupportedNonGenericExportType(method.ReturnType, compilation, isByRef: false, out var returnReason))
        {
            reason = $"returns unsupported {returnReason}";
            return true;
        }

        foreach (var parameter in method.Parameters)
        {
            var isByRef = parameter.RefKind != RefKind.None;
            if (!IsSupportedNonGenericExportType(parameter.Type, compilation, isByRef, out var paramReason))
            {
                reason = $"takes parameter '{parameter.Name}' with unsupported {paramReason}";
                return true;
            }
        }

        reason = string.Empty;
        return false;
    }

    private static bool HasConstructedGenericIl2CppOrClosedManagedGenericType(IMethodSymbol method, Compilation compilation)
    {
        if (IsConstructedGenericIl2CppOrClosedManagedGeneric(method.ReturnType, compilation))
        {
            return true;
        }

        foreach (var parameter in method.Parameters)
        {
            if (IsConstructedGenericIl2CppOrClosedManagedGeneric(parameter.Type, compilation))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsConstructedGenericIl2CppOrClosedManagedGeneric(ITypeSymbol type, Compilation compilation)
    {
        if (type.TypeKind is TypeKind.TypeParameter or TypeKind.Error)
        {
            return false;
        }

        if (type is INamedTypeSymbol { TypeKind: TypeKind.Class } classType &&
            (Il2CppSymbols.IsExactType(classType, "Il2CppInterop.Runtime.InteropTypes", "Il2CppObjectBase") ||
             Il2CppSymbols.InheritsFrom(classType, "Il2CppInterop.Runtime.InteropTypes", "Il2CppObjectBase")))
        {
            if (ContainsTypeParameters(classType))
            {
                return true;
            }

            if (Il2CppSymbols.IsManagedIl2CppSubclass(classType, compilation) && classType.IsGenericType)
            {
                return true;
            }
        }

        return false;
    }

    private static bool AllTypesPassRuntimeIsTypeSupported(IMethodSymbol method, Compilation compilation)
    {
        if (!PassesRuntimeIsTypeSupported(method.ReturnType, compilation))
        {
            return false;
        }

        foreach (var parameter in method.Parameters)
        {
            if (!PassesRuntimeIsTypeSupported(parameter.Type, compilation))
            {
                return false;
            }
        }

        return true;
    }

    private static bool PassesRuntimeIsTypeSupported(ITypeSymbol type, Compilation compilation)
    {
        if (type.TypeKind == TypeKind.TypeParameter)
        {
            return true;
        }

        if (type is INamedTypeSymbol { TypeKind: TypeKind.Class } classType &&
            (Il2CppSymbols.IsExactType(classType, "Il2CppInterop.Runtime.InteropTypes", "Il2CppObjectBase") ||
             Il2CppSymbols.InheritsFrom(classType, "Il2CppInterop.Runtime.InteropTypes", "Il2CppObjectBase")) &&
            Il2CppSymbols.HasPublicIntPtrConstructor(classType))
        {
            return true;
        }

        return IsSupportedNonGenericExportType(type, compilation, isByRef: false, out _);
    }

    private static bool IsSupportedNonGenericExportType(
        ITypeSymbol? type,
        Compilation compilation,
        bool isByRef,
        out string reason)
    {
        reason = string.Empty;
        if (type is null || type.TypeKind == TypeKind.Error)
        {
            return true;
        }

        if (type.TypeKind == TypeKind.TypeParameter)
        {
            reason = $"generic type parameter '{type.Name}'";
            return false;
        }

        if (type.IsRefLikeType)
        {
            reason = $"ref-struct type '{FormatType(type)}'";
            return false;
        }

        if (type.TypeKind is TypeKind.Pointer or TypeKind.FunctionPointer or TypeKind.Dynamic)
        {
            reason = $"unmanaged pointer/dynamic type '{FormatType(type)}'";
            return false;
        }

        if (type.TypeKind == TypeKind.Array)
        {
            reason = $"managed array '{FormatType(type)}' (use 'Il2CppStructArray<T>', 'Il2CppReferenceArray<T>', or 'Il2CppStringArray')";
            return false;
        }

        if (type.TypeKind == TypeKind.Delegate)
        {
            reason = $"managed delegate '{FormatType(type)}' (use an 'Il2CppSystem.*' or game delegate wrapper)";
            return false;
        }

        if (type.SpecialType is SpecialType.System_Void or SpecialType.System_String ||
            IsClrPrimitiveSpecialType(type.SpecialType))
        {
            return true;
        }

        if (type.IsValueType)
        {
            if (IsIl2CppBackedValueType(type, compilation))
            {
                return true;
            }

            var prefix = isByRef ? "by-ref ('in'/'out'/'ref') non-IL2CPP value type" : "non-IL2CPP value type";
            reason = $"{prefix} '{FormatType(type)}'";
            return false;
        }

        if (type.TypeKind == TypeKind.Interface)
        {
            if (IsNativeIl2CppInterface(type, compilation) && !ContainsTypeParameters(type))
            {
                return true;
            }

            reason = IsManagedCollectionOrEnumeratorType(type)
                ? $"managed collection/enumerator interface '{FormatType(type)}' (use 'Il2CppSystem.Collections.*')"
                : $"managed interface '{FormatType(type)}'";
            return false;
        }

        if (type is INamedTypeSymbol { TypeKind: TypeKind.Class } classType)
        {
            if (!ContainsTypeParameters(classType) &&
                (Il2CppSymbols.IsExactType(classType, "Il2CppInterop.Runtime.InteropTypes", "Il2CppObjectBase") ||
                 Il2CppSymbols.InheritsFrom(classType, "Il2CppInterop.Runtime.InteropTypes", "Il2CppObjectBase")))
            {
                if (Il2CppSymbols.IsManagedIl2CppSubclass(classType, compilation) && classType.IsGenericType)
                {
                    reason = $"generic managed Il2CppObjectBase subclass '{FormatType(classType)}'";
                    return false;
                }

                if (Il2CppSymbols.HasPublicIntPtrConstructor(classType))
                {
                    return true;
                }

                reason = $"Il2CppObjectBase type '{FormatType(classType)}' lacking a public '(IntPtr)' constructor";
                return false;
            }

            if (IsManagedTaskType(classType))
            {
                reason = $"managed Task type '{FormatType(classType)}' (use 'Il2CppSystem.Threading.Tasks.Task' via '.ToIl2Cpp()')";
                return false;
            }

            if (IsManagedCollectionOrEnumeratorType(classType))
            {
                reason = $"managed collection '{FormatType(classType)}' (use 'Il2CppSystem.Collections.*' via 'Il2CppConversions')";
                return false;
            }
        }

        reason = $"managed type '{FormatType(type)}'";
        return false;
    }

    private static bool IsClrPrimitiveSpecialType(SpecialType specialType)
    {
        return specialType is
            SpecialType.System_Boolean or
            SpecialType.System_Byte or
            SpecialType.System_SByte or
            SpecialType.System_Int16 or
            SpecialType.System_UInt16 or
            SpecialType.System_Int32 or
            SpecialType.System_UInt32 or
            SpecialType.System_Int64 or
            SpecialType.System_UInt64 or
            SpecialType.System_IntPtr or
            SpecialType.System_UIntPtr or
            SpecialType.System_Char or
            SpecialType.System_Single or
            SpecialType.System_Double;
    }

    private static bool IsIl2CppBackedValueType(ITypeSymbol type, Compilation compilation)
    {
        if (ContainsTypeParameters(type) || !type.IsUnmanagedType)
        {
            return false;
        }

        var original = type.OriginalDefinition;
        if (SymbolEqualityComparer.Default.Equals(original.ContainingAssembly, compilation.Assembly))
        {
            return original is INamedTypeSymbol inSourceNamed &&
                   Il2CppSymbols.IsIl2CppGeneratedWrapper(inSourceNamed);
        }

        if (original is INamedTypeSymbol namedOriginal &&
            Il2CppSymbols.IsIl2CppGeneratedWrapper(namedOriginal, compilation))
        {
            return true;
        }

        var ns = original.ContainingNamespace?.ToDisplayString() ?? string.Empty;
        if (ns.Equals("System", StringComparison.Ordinal) ||
            ns.StartsWith("System.", StringComparison.Ordinal) ||
            ns.Equals("Microsoft", StringComparison.Ordinal) ||
            ns.StartsWith("Microsoft.", StringComparison.Ordinal) ||
            ns.Equals("BepInEx", StringComparison.Ordinal) ||
            ns.StartsWith("BepInEx.", StringComparison.Ordinal) ||
            ns.Equals("HarmonyLib", StringComparison.Ordinal) ||
            ns.StartsWith("HarmonyLib.", StringComparison.Ordinal) ||
            ns.Equals("SPTushonka", StringComparison.Ordinal) ||
            ns.StartsWith("SPTushonka.", StringComparison.Ordinal))
        {
            return false;
        }

        var asmName = original.ContainingAssembly?.Name ?? string.Empty;
        if (asmName.Equals("mscorlib", StringComparison.OrdinalIgnoreCase) ||
            asmName.Equals("netstandard", StringComparison.OrdinalIgnoreCase) ||
            asmName.Equals("System.Runtime", StringComparison.OrdinalIgnoreCase) ||
            asmName.Equals("System.Private.CoreLib", StringComparison.OrdinalIgnoreCase) ||
            asmName.StartsWith("System.", StringComparison.OrdinalIgnoreCase) ||
            asmName.StartsWith("Microsoft.", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // Real BepInEx/interop & GameLibs assemblies were already matched by IsIl2CppGeneratedWrapper above.
        // For synthetic Roslyn-compiled interop test stubs (which carry RuntimeCompatibilityAttribute),
        // only trust known game/Unity interop assembly names so external managed mod helper DLL structs are rejected.
        return asmName.Equals("Assembly-CSharp", StringComparison.OrdinalIgnoreCase) ||
               asmName.Equals("Assembly-CSharp-firstpass", StringComparison.OrdinalIgnoreCase) ||
               asmName.Equals("PlayerEnums", StringComparison.OrdinalIgnoreCase) ||
               asmName.StartsWith("UnityEngine", StringComparison.OrdinalIgnoreCase) ||
               asmName.StartsWith("Unity.", StringComparison.OrdinalIgnoreCase) ||
               asmName.StartsWith("Il2Cpp", StringComparison.OrdinalIgnoreCase) ||
               asmName.StartsWith("Comfort", StringComparison.OrdinalIgnoreCase) ||
               asmName.StartsWith("Diz.", StringComparison.OrdinalIgnoreCase) ||
               asmName.StartsWith("EFT", StringComparison.OrdinalIgnoreCase) ||
               asmName.StartsWith("bsg.", StringComparison.OrdinalIgnoreCase) ||
               asmName.StartsWith("Sirenix.", StringComparison.OrdinalIgnoreCase) ||
               asmName.Equals("DissonanceVoip", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsNativeIl2CppInterface(ITypeSymbol? type, Compilation compilation)
    {
        if (type is not INamedTypeSymbol { TypeKind: TypeKind.Interface } iface)
        {
            return false;
        }

        if (SymbolEqualityComparer.Default.Equals(iface.OriginalDefinition.ContainingAssembly, compilation.Assembly) &&
            !Il2CppSymbols.IsIl2CppGeneratedWrapper(iface.OriginalDefinition))
        {
            return false;
        }

        return Il2CppSymbols.ImplementsInterface(iface, "Il2CppInterop.Runtime.InteropTypes", "IIl2CppObjectBase");
    }

    private static bool ContainsTypeParameters(ITypeSymbol type)
    {
        if (type.TypeKind == TypeKind.TypeParameter)
        {
            return true;
        }

        if (type is INamedTypeSymbol { IsGenericType: true } named)
        {
            foreach (var arg in named.TypeArguments)
            {
                if (ContainsTypeParameters(arg))
                {
                    return true;
                }
            }
        }

        if (type is IArrayTypeSymbol array)
        {
            return ContainsTypeParameters(array.ElementType);
        }

        return false;
    }

    private static bool IsManagedTaskType(INamedTypeSymbol type)
    {
        var original = type.OriginalDefinition;
        return Il2CppSymbols.HasFullNamespace(original.ContainingNamespace, "System.Threading.Tasks") &&
               original.MetadataName is "Task" or "Task`1" or "ValueTask" or "ValueTask`1";
    }

    private static bool IsManagedCollectionOrEnumeratorType(ITypeSymbol type)
    {
        var ns = type.OriginalDefinition.ContainingNamespace?.ToDisplayString() ?? string.Empty;
        return ns.Equals("System.Collections", StringComparison.Ordinal) ||
               ns.StartsWith("System.Collections.", StringComparison.Ordinal);
    }

    private static string FormatType(ITypeSymbol type)
    {
        return type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
    }
}
