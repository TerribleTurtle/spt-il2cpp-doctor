using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace SptIl2CppDoctor.Analyzers;

internal static class Il2CppSymbols
{
    public const string BepInExIl2CppAssemblyName = "BepInEx.Unity.IL2CPP";
    public const string Il2CppInteropRuntimeAssemblyName = "Il2CppInterop.Runtime";

    public static bool ReferencesBepInExIl2Cpp(Compilation compilation)
    {
        foreach (var identity in compilation.ReferencedAssemblyNames)
        {
            if (string.Equals(identity.Name, BepInExIl2CppAssemblyName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public static Version? GetIl2CppInteropRuntimeVersion(Compilation compilation)
    {
        foreach (var identity in compilation.ReferencedAssemblyNames)
        {
            if (string.Equals(identity.Name, Il2CppInteropRuntimeAssemblyName, StringComparison.OrdinalIgnoreCase))
            {
                return identity.Version;
            }
        }

        return null;
    }

    public static bool IsVersionAtLeast(Version? version, int major, int minor, int build)
    {
        if (version is null)
        {
            return false;
        }

        if (version.Major != major)
        {
            return version.Major > major;
        }

        if (version.Minor != minor)
        {
            return version.Minor > minor;
        }

        var normalizedBuild = version.Build < 0 ? 0 : version.Build;
        return normalizedBuild >= build;
    }

    public static bool IsExactType(ITypeSymbol? symbol, string expectedNamespace, string expectedMetadataName)
    {
        if (symbol is null || symbol.TypeKind == TypeKind.Error || symbol.ContainingType is not null)
        {
            return false;
        }

        if (!string.Equals(symbol.MetadataName, expectedMetadataName, StringComparison.Ordinal))
        {
            return false;
        }

        return HasFullNamespace(symbol.ContainingNamespace, expectedNamespace);
    }

    public static bool InheritsFrom(INamedTypeSymbol? type, string expectedNamespace, string expectedMetadataName)
    {
        for (var current = type?.BaseType; current is not null; current = current.BaseType)
        {
            if (IsExactType(current, expectedNamespace, expectedMetadataName))
            {
                return true;
            }
        }

        return false;
    }

    public static bool ImplementsInterface(ITypeSymbol? type, string expectedNamespace, string expectedMetadataName)
    {
        if (IsExactType(type, expectedNamespace, expectedMetadataName))
        {
            return true;
        }

        if (type is null || type.TypeKind == TypeKind.Error)
        {
            return false;
        }

        foreach (var iface in type.AllInterfaces)
        {
            if (IsExactType(iface, expectedNamespace, expectedMetadataName))
            {
                return true;
            }
        }

        return false;
    }

    public static CSharpCompilation CreatePrivateMetadataProbe(Compilation compilation)
    {
        return CSharpCompilation.Create(
            assemblyName: "SptIl2CppDoctor.MetadataProbe",
            syntaxTrees: null,
            references: compilation.References,
            options: new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                metadataImportOptions: MetadataImportOptions.All));
    }

    public static INamedTypeSymbol ResolveTypeWithPrivateMembers(
        Compilation mainCompilation,
        CSharpCompilation? privateMetadataProbe,
        INamedTypeSymbol type)
    {
        var original = type.OriginalDefinition;
        if (privateMetadataProbe is null ||
            SymbolEqualityComparer.Default.Equals(original.ContainingAssembly, mainCompilation.Assembly))
        {
            return original;
        }

        var metadataName = BuildClrMetadataTypeName(original);
        if (mainCompilation.GetMetadataReference(original.ContainingAssembly) is { } peRef &&
            privateMetadataProbe.GetAssemblyOrModuleSymbol(peRef) is IAssemblySymbol probeAsm &&
            probeAsm.GetTypeByMetadataName(metadataName) is { } exactAsmType)
        {
            return exactAsmType;
        }

        return privateMetadataProbe.GetTypeByMetadataName(metadataName) ?? original;
    }

    public static string BuildClrMetadataTypeName(INamedTypeSymbol originalType)
    {
        var stack = new Stack<string>();
        for (var cur = originalType; cur is not null; cur = cur.ContainingType)
        {
            stack.Push(cur.MetadataName);
        }

        var sb = new StringBuilder();
        var ns = originalType.ContainingNamespace;
        if (ns is not null && !ns.IsGlobalNamespace)
        {
            sb.Append(ns.ToDisplayString());
            sb.Append('.');
        }

        var first = true;
        while (stack.Count > 0)
        {
            if (!first)
            {
                sb.Append('+');
            }

            sb.Append(stack.Pop());
            first = false;
        }

        return sb.ToString();
    }

    public static bool IsIl2CppTarget(
        Compilation mainCompilation,
        CSharpCompilation? privateMetadataProbe,
        INamedTypeSymbol? targetType,
        IMethodSymbol? targetMethod)
    {
        if (targetType is null || targetType.TypeKind == TypeKind.Error)
        {
            return false;
        }

        if (IsExactType(targetType, "Il2CppInterop.Runtime.InteropTypes", "Il2CppObjectBase") ||
            InheritsFrom(targetType, "Il2CppInterop.Runtime.InteropTypes", "Il2CppObjectBase") ||
            ImplementsInterface(targetType, "Il2CppInterop.Runtime.InteropTypes", "IIl2CppObjectBase"))
        {
            return true;
        }

        if (targetMethod is not null && HasIl2CppInteropAttribute(targetMethod.OriginalDefinition))
        {
            return true;
        }

        var fullType = ResolveTypeWithPrivateMembers(mainCompilation, privateMetadataProbe, targetType);
        return HasIl2CppGeneratedPointerField(fullType);
    }

    public static bool InheritsModulePatch(INamedTypeSymbol? type)
    {
        for (var current = type?.BaseType; current is not null; current = current.BaseType)
        {
            if (IsExactType(current, "SPTushonka.Reflection.Patching", "ModulePatch") ||
                IsExactType(current, "SPT.Reflection.Patching", "ModulePatch") ||
                IsExactType(current, "Aki.Reflection.Patching", "ModulePatch"))
            {
                return true;
            }

            if (current.TypeKind == TypeKind.Error &&
                current.ContainingType is null &&
                string.Equals(current.Name, "ModulePatch", StringComparison.Ordinal) &&
                IsSptPatchingOrGlobalErrorNamespace(current.ContainingNamespace))
            {
                return true;
            }
        }

        return false;
    }

    public static bool IsSptPatchingNamespace(INamespaceSymbol? ns)
    {
        return HasFullNamespace(ns, "SPTushonka.Reflection.Patching") ||
               HasFullNamespace(ns, "SPT.Reflection.Patching") ||
               HasFullNamespace(ns, "Aki.Reflection.Patching");
    }

    public static bool IsSptPatchingOrGlobalErrorNamespace(INamespaceSymbol? ns)
    {
        return ns is null || ns.IsGlobalNamespace || IsSptPatchingNamespace(ns);
    }

    private static bool HasIl2CppInteropAttribute(IMethodSymbol method)
    {
        foreach (var attribute in method.GetAttributes())
        {
            var attrClass = attribute.AttributeClass;
            if (attrClass is null ||
                attrClass.TypeKind == TypeKind.Error ||
                attrClass.ContainingType is not null ||
                !HasFullNamespace(attrClass.ContainingNamespace, "Il2CppInterop.Common.Attributes"))
            {
                continue;
            }

            if (attrClass.MetadataName is
                "InlinedIntoAttribute" or
                "CallerCountAttribute" or
                "CachedScanResultsAttribute" or
                "ObfuscatedNameAttribute")
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasIl2CppGeneratedMethodMarker(INamedTypeSymbol originalType)
    {
        foreach (var member in originalType.GetMembers())
        {
            if (member is IMethodSymbol method && HasIl2CppInteropAttribute(method))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasIl2CppGeneratedPointerField(INamedTypeSymbol originalType)
    {
        foreach (var member in originalType.GetMembers())
        {
            if (member is IFieldSymbol { IsStatic: true } field &&
                IsIl2CppGeneratedFieldName(field.Name))
            {
                return true;
            }
        }

        return false;
    }

    public static bool IsIl2CppGeneratedFieldName(string fieldName)
    {
        return fieldName.StartsWith("NativeMethodInfoPtr_", StringComparison.Ordinal) ||
               fieldName.StartsWith("NativeFieldInfoPtr_", StringComparison.Ordinal) ||
               fieldName.StartsWith("NativeFieldOffset_", StringComparison.Ordinal) ||
               fieldName.StartsWith("NativeDirectCallPtr_", StringComparison.Ordinal) ||
               fieldName.StartsWith("NativeInterfaceMethodInfoPtr_", StringComparison.Ordinal) ||
               string.Equals(fieldName, "NativeClassPtr", StringComparison.Ordinal);
    }

    internal static bool IsExternalAsmResolverIl2CppAssembly(IAssemblySymbol? assembly, Compilation? compilation)
    {
        if (assembly is null)
        {
            return false;
        }

        if (compilation is not null &&
            SymbolEqualityComparer.Default.Equals(assembly, compilation.Assembly))
        {
            return false;
        }

        if (HasAttribute(assembly, "System.Runtime.CompilerServices", "RuntimeCompatibilityAttribute"))
        {
            return false;
        }

        foreach (var module in assembly.Modules)
        {
            foreach (var referenced in module.ReferencedAssemblies)
            {
                if (string.Equals(referenced.Name, "Il2CppInterop.Runtime", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }

    public static bool HasAttribute(ISymbol symbol, string expectedNamespace, string expectedMetadataName)
    {
        foreach (var attribute in symbol.GetAttributes())
        {
            if (IsExactType(attribute.AttributeClass, expectedNamespace, expectedMetadataName))
            {
                return true;
            }
        }

        return false;
    }

    public static bool HasFullNamespace(INamespaceSymbol? ns, string expectedNamespace)
    {
        if (ns is null || ns.IsGlobalNamespace)
        {
            return expectedNamespace.Length == 0;
        }

        return string.Equals(ns.ToDisplayString(), expectedNamespace, StringComparison.Ordinal);
    }

    public static bool IsEnumeratorType(ITypeSymbol? type)
    {
        return IsExactType(type, "System.Collections", "IEnumerator") ||
               IsExactType(type, "Il2CppSystem.Collections", "IEnumerator");
    }

    public static bool IsIl2CppGeneratedWrapper(INamedTypeSymbol? type) =>
        IsIl2CppGeneratedWrapper(type, compilation: null, privateMetadataProbe: null);

    public static bool IsIl2CppGeneratedWrapper(
        INamedTypeSymbol? type,
        Compilation? compilation,
        CSharpCompilation? privateMetadataProbe = null)
    {
        if (type is null || type.TypeKind == TypeKind.Error)
        {
            return false;
        }

        var original = type.OriginalDefinition;
        var inspected = compilation is not null && privateMetadataProbe is not null
            ? ResolveTypeWithPrivateMembers(compilation, privateMetadataProbe, original)
            : original;

        if (HasAttribute(inspected, "Il2CppInterop.Common.Attributes", "ObfuscatedNameAttribute") ||
            HasAttribute(inspected, "Il2CppInterop.Common.Attributes", "OriginalNameAttribute") ||
            HasIl2CppGeneratedPointerField(inspected) ||
            HasIl2CppGeneratedMethodMarker(inspected))
        {
            return true;
        }

        return original.DeclaringSyntaxReferences.IsEmpty &&
               IsExternalAsmResolverIl2CppAssembly(original.ContainingAssembly, compilation);
    }

    public static bool IsManagedIl2CppSubclass(INamedTypeSymbol? type, Compilation compilation)
    {
        if (type is null ||
            type.TypeKind != TypeKind.Class ||
            type.IsStatic ||
            !SymbolEqualityComparer.Default.Equals(type.OriginalDefinition.ContainingAssembly, compilation.Assembly))
        {
            return false;
        }

        return InheritsFrom(type, "Il2CppInterop.Runtime.InteropTypes", "Il2CppObjectBase") &&
               !IsIl2CppGeneratedWrapper(type, compilation);
    }

    public static bool IsIl2CppReferenceOrInterface(ITypeSymbol? type)
    {
        if (type is null || type.TypeKind == TypeKind.Error || type.IsValueType)
        {
            return false;
        }

        if (type is ITypeParameterSymbol typeParam)
        {
            if (ImplementsInterface(typeParam, "Il2CppInterop.Runtime.InteropTypes", "IIl2CppObjectBase"))
            {
                return true;
            }

            foreach (var constraint in typeParam.ConstraintTypes)
            {
                if (IsIl2CppReferenceOrInterface(constraint))
                {
                    return true;
                }
            }

            return false;
        }

        if (type is not INamedTypeSymbol namedType)
        {
            return false;
        }

        return IsExactType(namedType, "Il2CppInterop.Runtime.InteropTypes", "Il2CppObjectBase") ||
               InheritsFrom(namedType, "Il2CppInterop.Runtime.InteropTypes", "Il2CppObjectBase") ||
               ImplementsInterface(namedType, "Il2CppInterop.Runtime.InteropTypes", "IIl2CppObjectBase");
    }

    public static bool HasGameClassAttribute(INamedTypeSymbol? type)
    {
        if (type is null || type.TypeKind != TypeKind.Class)
        {
            return false;
        }

        foreach (var attr in type.GetAttributes())
        {
            if (IsExactType(attr.AttributeClass, "SPTushonka.GameClasses", "GameClassAttribute"))
            {
                return true;
            }
        }

        return false;
    }

    public static bool HasPublicIntPtrConstructor(INamedTypeSymbol? type)
    {
        if (type is null || type.TypeKind != TypeKind.Class)
        {
            return false;
        }

        if (HasGameClassAttribute(type))
        {
            return true;
        }

        foreach (var ctor in type.InstanceConstructors)
        {
            if (ctor.DeclaredAccessibility == Accessibility.Public &&
                ctor.Parameters.Length == 1 &&
                ctor.Parameters[0].RefKind == RefKind.None &&
                ctor.Parameters[0].Type.SpecialType == SpecialType.System_IntPtr)
            {
                return true;
            }
        }

        return false;
    }

    private static readonly (string Namespace, string MetadataName)[] NativeNewtonsoftModelBases =
    {
        ("EFT.InventoryLogic.Operations", "BaseInventoryCommand"),
        ("EFT.InventoryLogic.Operations", "CommandWithOwner"),
        ("EFT.Quests", "Condition"),
        ("EFT.InventoryLogic", "ItemTemplate"),
        ("EFT.Hideout", "Requirement"),
        ("EFT.Dialogs", "DialogAction"),
        ("EFT.Dialogs", "DialogCondition"),
        ("EFT.Dialogs", "BackendDialogNodeConditionData"),
    };

    public static bool IsNonBlittableIl2CppStructWrapper(ITypeSymbol? type)
    {
        if (type is not INamedTypeSymbol { TypeKind: TypeKind.Class } namedType)
        {
            return false;
        }

        var original = namedType.OriginalDefinition;
        if (!InheritsFrom(namedType, "Il2CppSystem", "ValueType"))
        {
            return false;
        }

        if (IsExactType(original, "Il2CppSystem", "Nullable`1") ||
            IsExactType(original, "Il2CppSystem", "Enum") ||
            InheritsFrom(namedType, "Il2CppSystem", "Enum") ||
            IsSharedBufferHandleWrapper(namedType))
        {
            return false;
        }

        return true;
    }

    public static bool IsSharedBufferHandleWrapper(ITypeSymbol? type)
    {
        if (type is not INamedTypeSymbol namedType)
        {
            return false;
        }

        var original = namedType.OriginalDefinition;
        if (IsExactType(original, "Unity.Collections", "NativeArray`1") ||
            IsExactType(original, "Unity.Collections", "NativeSlice`1") ||
            IsExactType(original, "Il2CppSystem", "ArraySegment`1") ||
            IsExactType(original, "Il2CppSystem", "Span`1") ||
            IsExactType(original, "Il2CppSystem", "ReadOnlySpan`1") ||
            IsExactType(original, "Il2CppSystem", "Memory`1") ||
            IsExactType(original, "Il2CppSystem", "ReadOnlyMemory`1"))
        {
            return true;
        }

        return original.ContainingType is { } containing &&
               string.Equals(original.MetadataName, "ReadOnly", StringComparison.Ordinal) &&
               IsExactType(containing.OriginalDefinition, "Unity.Collections", "NativeArray`1");
    }

    public static bool IsIl2CppExportedFieldWrapper(ITypeSymbol? type)
    {
        if (type is not INamedTypeSymbol { TypeKind: TypeKind.Class } namedType)
        {
            return false;
        }

        var original = namedType.OriginalDefinition;
        return IsExactType(original, "Il2CppInterop.Runtime.InteropTypes.Fields", "Il2CppStringField") ||
               IsExactType(original, "Il2CppInterop.Runtime.InteropTypes.Fields", "Il2CppValueField`1") ||
               IsExactType(original, "Il2CppInterop.Runtime.InteropTypes.Fields", "Il2CppReferenceField`1");
    }

    public static bool TryFindNativeNewtonsoftModelBase(
        INamedTypeSymbol? type,
        out INamedTypeSymbol? matchedBase)
    {
        for (var current = type?.BaseType; current is not null; current = current.BaseType)
        {
            var original = current.OriginalDefinition;
            for (var i = 0; i < NativeNewtonsoftModelBases.Length; i++)
            {
                var candidate = NativeNewtonsoftModelBases[i];
                if (IsExactType(original, candidate.Namespace, candidate.MetadataName))
                {
                    matchedBase = current;
                    return true;
                }
            }
        }

        matchedBase = null;
        return false;
    }

    public static Location GetPrimaryLocation(ISymbol symbol)
    {
        return symbol.Locations.Length > 0 ? symbol.Locations[0] : Location.None;
    }
}
