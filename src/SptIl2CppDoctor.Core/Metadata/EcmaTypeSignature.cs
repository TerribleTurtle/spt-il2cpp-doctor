using System.Collections.Immutable;
using System.Reflection.Metadata;

namespace SptIl2CppDoctor.Core.Metadata;

public enum TypeSigKind
{
    Primitive = 0,
    Named = 1,
    GenericInstantiation = 2,
    ByRef = 3,
    UnmanagedPointer = 4,
    Array = 5,
    TypeParameter = 6,
    MethodParameter = 7,
    FunctionPointer = 8,
}

public sealed record TypeSig(
    TypeSigKind Kind,
    string? AssemblyName,
    string FullName,
    TypeSig? ElementType = null,
    IReadOnlyList<TypeSig>? GenericArguments = null,
    int GenericParameterIndex = -1,
    bool IsValueTypeHint = false)
{
    public TypeSig UnwrapByRef() => Kind == TypeSigKind.ByRef && ElementType is not null ? ElementType : this;

    public TypeSig Substitute(IReadOnlyList<TypeSig>? typeArgs, IReadOnlyList<TypeSig>? methodArgs) =>
        Kind switch
        {
            TypeSigKind.TypeParameter when typeArgs is not null && (uint)GenericParameterIndex < (uint)typeArgs.Count =>
                typeArgs[GenericParameterIndex],
            TypeSigKind.MethodParameter when methodArgs is not null && (uint)GenericParameterIndex < (uint)methodArgs.Count =>
                methodArgs[GenericParameterIndex],
            TypeSigKind.ByRef when ElementType is not null =>
                SubstituteUnary(ElementType.Substitute(typeArgs, methodArgs), "&"),
            TypeSigKind.UnmanagedPointer when ElementType is not null =>
                SubstituteUnary(ElementType.Substitute(typeArgs, methodArgs), "*"),
            TypeSigKind.Array when ElementType is not null =>
                SubstituteUnary(ElementType.Substitute(typeArgs, methodArgs), ExtractArrayBracketSuffix(FullName)),
            TypeSigKind.GenericInstantiation when ElementType is not null && GenericArguments is not null =>
                new TypeSig(
                    TypeSigKind.GenericInstantiation,
                    ElementType.AssemblyName,
                    ElementType.FullName,
                    ElementType,
                    GenericArguments.Select(a => a.Substitute(typeArgs, methodArgs)).ToArray(),
                    IsValueTypeHint: IsValueTypeHint),
            _ => this,
        };

    private TypeSig SubstituteUnary(TypeSig substitutedElement, string suffix) =>
        this with
        {
            AssemblyName = substitutedElement.AssemblyName,
            FullName = $"{substitutedElement.FullName}{suffix}",
            ElementType = substitutedElement,
        };

    public bool ContainsOpenGenericParameter() =>
        Kind switch
        {
            TypeSigKind.TypeParameter or TypeSigKind.MethodParameter => true,
            TypeSigKind.ByRef or TypeSigKind.UnmanagedPointer or TypeSigKind.Array =>
                ElementType is not null && ElementType.ContainsOpenGenericParameter(),
            TypeSigKind.GenericInstantiation =>
                (ElementType is not null && ElementType.ContainsOpenGenericParameter()) ||
                (GenericArguments is not null && GenericArguments.Any(static a => a.ContainsOpenGenericParameter())),
            _ => false,
        };

    public string ToDisplayString() =>
        Kind switch
        {
            TypeSigKind.ByRef when ElementType is not null => $"{ElementType.ToDisplayString()}&",
            TypeSigKind.UnmanagedPointer when ElementType is not null => $"{ElementType.ToDisplayString()}*",
            TypeSigKind.Array when ElementType is not null =>
                $"{ElementType.ToDisplayString()}{ExtractArrayBracketSuffix(FullName)}",
            TypeSigKind.GenericInstantiation when GenericArguments is { Count: > 0 } =>
                $"{StripBacktick(FullName)}<{string.Join(", ", GenericArguments.Select(a => a.ToDisplayString()))}>",
            _ => FullName,
        };

    public static string StripBacktick(string name)
    {
        var idx = name.IndexOf('`', StringComparison.Ordinal);
        return idx >= 0 ? name[..idx] : name;
    }

    /// <summary>
    /// Structural type comparison on normalized FullNames, ignoring owning AssemblyName
    /// so MOVED_ASSEMBLY relocations never cascade into false MISSING_MEMBER drift errors.
    /// </summary>
    public static bool MatchesNormalized(TypeSig left, TypeSig right)
    {
        if (ReferenceEquals(left, right))
        {
            return true;
        }

        if (left.Kind is TypeSigKind.Primitive or TypeSigKind.Named &&
            right.Kind is TypeSigKind.Primitive or TypeSigKind.Named)
        {
            return string.Equals(left.FullName, right.FullName, StringComparison.Ordinal);
        }

        if (left.Kind != right.Kind)
        {
            return false;
        }

        return left.Kind switch
        {
            TypeSigKind.ByRef or TypeSigKind.UnmanagedPointer =>
                left.ElementType is not null &&
                right.ElementType is not null &&
                MatchesNormalized(left.ElementType, right.ElementType),

            TypeSigKind.Array =>
                left.ElementType is not null &&
                right.ElementType is not null &&
                string.Equals(ExtractArrayBracketSuffix(left.FullName), ExtractArrayBracketSuffix(right.FullName), StringComparison.Ordinal) &&
                MatchesNormalized(left.ElementType, right.ElementType),

            TypeSigKind.TypeParameter or TypeSigKind.MethodParameter =>
                left.GenericParameterIndex == right.GenericParameterIndex,

            TypeSigKind.GenericInstantiation =>
                string.Equals(left.FullName, right.FullName, StringComparison.Ordinal) &&
                GenericArgsMatchNormalized(left.GenericArguments, right.GenericArguments),

            TypeSigKind.FunctionPointer => true,

            _ => string.Equals(left.FullName, right.FullName, StringComparison.Ordinal),
        };
    }

    private static bool GenericArgsMatchNormalized(IReadOnlyList<TypeSig>? left, IReadOnlyList<TypeSig>? right)
    {
        var leftCount = left?.Count ?? 0;
        var rightCount = right?.Count ?? 0;
        if (leftCount != rightCount)
        {
            return false;
        }

        for (var i = 0; i < leftCount; i++)
        {
            if (!MatchesNormalized(left![i], right![i]))
            {
                return false;
            }
        }

        return true;
    }

    private static string ExtractArrayBracketSuffix(string fullName)
    {
        var openIdx = fullName.LastIndexOf('[');
        return openIdx >= 0 && fullName.EndsWith(']') ? fullName[openIdx..] : "[]";
    }
}

public readonly record struct GenericSigContext(
    IReadOnlyList<string>? TypeParameterNames,
    IReadOnlyList<string>? MethodParameterNames);

public sealed class EcmaTypeSigProvider : ISignatureTypeProvider<TypeSig, GenericSigContext>
{
    private readonly MetadataReader _mr;
    private readonly string _currentAssemblyName;

    public EcmaTypeSigProvider(MetadataReader mr, string currentAssemblyName)
    {
        _mr = mr;
        _currentAssemblyName = currentAssemblyName;
    }

    public TypeSig GetPrimitiveType(PrimitiveTypeCode typeCode)
    {
        var (name, isVal) = typeCode switch
        {
            PrimitiveTypeCode.Void => ("System.Void", false),
            PrimitiveTypeCode.Boolean => ("System.Boolean", true),
            PrimitiveTypeCode.Char => ("System.Char", true),
            PrimitiveTypeCode.SByte => ("System.SByte", true),
            PrimitiveTypeCode.Byte => ("System.Byte", true),
            PrimitiveTypeCode.Int16 => ("System.Int16", true),
            PrimitiveTypeCode.UInt16 => ("System.UInt16", true),
            PrimitiveTypeCode.Int32 => ("System.Int32", true),
            PrimitiveTypeCode.UInt32 => ("System.UInt32", true),
            PrimitiveTypeCode.Int64 => ("System.Int64", true),
            PrimitiveTypeCode.UInt64 => ("System.UInt64", true),
            PrimitiveTypeCode.Single => ("System.Single", true),
            PrimitiveTypeCode.Double => ("System.Double", true),
            PrimitiveTypeCode.IntPtr => ("System.IntPtr", true),
            PrimitiveTypeCode.UIntPtr => ("System.UIntPtr", true),
            PrimitiveTypeCode.String => ("System.String", false),
            PrimitiveTypeCode.Object => ("System.Object", false),
            PrimitiveTypeCode.TypedReference => ("System.TypedReference", true),
            _ => ($"System.{typeCode}", false),
        };
        return new TypeSig(TypeSigKind.Primitive, "System.Runtime", name, IsValueTypeHint: isVal);
    }

    public TypeSig GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind)
    {
        var fullName = MetadataNameHelper.GetTypeDefinitionFullName(reader, handle);
        return new TypeSig(TypeSigKind.Named, _currentAssemblyName, fullName, IsValueTypeHint: rawTypeKind == 0x11);
    }

    public TypeSig GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind)
    {
        var (asm, fullName) = MetadataNameHelper.GetTypeReferenceIdentity(reader, _currentAssemblyName, handle);
        return new TypeSig(TypeSigKind.Named, asm, fullName, IsValueTypeHint: rawTypeKind == 0x11);
    }

    public TypeSig GetTypeFromSpecification(MetadataReader reader, GenericSigContext genericContext, TypeSpecificationHandle handle, byte rawTypeKind)
    {
        var spec = reader.GetTypeSpecification(handle);
        return spec.DecodeSignature(this, genericContext);
    }

    public TypeSig GetSZArrayType(TypeSig elementType) =>
        new(TypeSigKind.Array, elementType.AssemblyName, $"{elementType.FullName}[]", ElementType: elementType);

    public TypeSig GetArrayType(TypeSig elementType, ArrayShape shape) =>
        new(TypeSigKind.Array, elementType.AssemblyName, $"{elementType.FullName}[{new string(',', Math.Max(0, shape.Rank - 1))}]", ElementType: elementType);

    public TypeSig GetByReferenceType(TypeSig elementType) =>
        new(TypeSigKind.ByRef, elementType.AssemblyName, $"{elementType.FullName}&", ElementType: elementType);

    public TypeSig GetPointerType(TypeSig elementType) =>
        new(TypeSigKind.UnmanagedPointer, elementType.AssemblyName, $"{elementType.FullName}*", ElementType: elementType, IsValueTypeHint: true);

    public TypeSig GetGenericInstantiation(TypeSig genericType, ImmutableArray<TypeSig> typeArguments) =>
        new(
            TypeSigKind.GenericInstantiation,
            genericType.AssemblyName,
            genericType.FullName,
            ElementType: genericType,
            GenericArguments: typeArguments.ToArray(),
            IsValueTypeHint: genericType.IsValueTypeHint);

    public TypeSig GetGenericTypeParameter(GenericSigContext genericContext, int index)
    {
        var name = genericContext.TypeParameterNames is not null && (uint)index < (uint)genericContext.TypeParameterNames.Count
            ? genericContext.TypeParameterNames[index]
            : $"!{index}";
        return new TypeSig(TypeSigKind.TypeParameter, null, name, GenericParameterIndex: index);
    }

    public TypeSig GetGenericMethodParameter(GenericSigContext genericContext, int index)
    {
        var name = genericContext.MethodParameterNames is not null && (uint)index < (uint)genericContext.MethodParameterNames.Count
            ? genericContext.MethodParameterNames[index]
            : $"!!{index}";
        return new TypeSig(TypeSigKind.MethodParameter, null, name, GenericParameterIndex: index);
    }

    public TypeSig GetFunctionPointerType(MethodSignature<TypeSig> signature) =>
        new(TypeSigKind.FunctionPointer, null, "delegate*");

    public TypeSig GetModifiedType(TypeSig modifier, TypeSig unmodifiedType, bool isRequired) =>
        unmodifiedType;

    public TypeSig GetPinnedType(TypeSig elementType) =>
        elementType;
}

internal static class MetadataNameHelper
{
    public static string GetTypeDefinitionFullName(MetadataReader mr, TypeDefinitionHandle handle)
    {
        var td = mr.GetTypeDefinition(handle);
        var name = mr.GetString(td.Name);
        var declaring = td.GetDeclaringType();
        if (!declaring.IsNil)
        {
            return $"{GetTypeDefinitionFullName(mr, declaring)}+{name}";
        }

        var ns = mr.GetString(td.Namespace);
        return string.IsNullOrEmpty(ns) ? name : $"{ns}.{name}";
    }

    public static (string? AssemblyShortName, string FullName) GetTypeReferenceIdentity(
        MetadataReader mr,
        string currentAssemblyName,
        TypeReferenceHandle handle)
    {
        var tr = mr.GetTypeReference(handle);
        var name = mr.GetString(tr.Name);
        var scope = tr.ResolutionScope;

        if (scope.Kind == HandleKind.TypeReference)
        {
            var (parentAsm, parentName) = GetTypeReferenceIdentity(mr, currentAssemblyName, (TypeReferenceHandle)scope);
            return (parentAsm, $"{parentName}+{name}");
        }

        var ns = mr.GetString(tr.Namespace);
        var fullName = string.IsNullOrEmpty(ns) ? name : $"{ns}.{name}";

        if (scope.Kind == HandleKind.AssemblyReference)
        {
            var asmRef = mr.GetAssemblyReference((AssemblyReferenceHandle)scope);
            return (MethodAddressDb.NormalizeShortAssemblyName(mr.GetString(asmRef.Name)), fullName);
        }

        if (scope.Kind is HandleKind.ModuleDefinition or HandleKind.AssemblyDefinition)
        {
            return (currentAssemblyName, fullName);
        }

        return (null, fullName);
    }

    public static TypeSig ResolveEntityToTypeSig(
        MetadataReader mr,
        EcmaTypeSigProvider provider,
        string currentAssemblyName,
        EntityHandle handle,
        GenericSigContext genericContext = default)
    {
        return handle.Kind switch
        {
            HandleKind.TypeDefinition => provider.GetTypeFromDefinition(mr, (TypeDefinitionHandle)handle, 0),
            HandleKind.TypeReference => provider.GetTypeFromReference(mr, (TypeReferenceHandle)handle, 0),
            HandleKind.TypeSpecification => mr.GetTypeSpecification((TypeSpecificationHandle)handle).DecodeSignature(provider, genericContext),
            _ => new TypeSig(TypeSigKind.Named, currentAssemblyName, $"UnknownHandle_{handle.Kind}"),
        };
    }
}
