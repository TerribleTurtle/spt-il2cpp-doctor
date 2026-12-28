using System.Collections.Concurrent;
using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;

namespace SptIl2CppDoctor.Core.Metadata;

public enum Il2CppBackingKind
{
    Unknown = 0,
    NativeMethod = 1,
    NativeInterfaceMethod = 2,
    FieldAccessor = 3,
    ManagedOrUnstripped = 4,
}

public sealed record InlinedIntoInfo(
    IReadOnlyList<string> Callers,
    int Count,
    int DirectCalls,
    string? ForwardsTo);

public sealed record SharedBodyInfo(
    IReadOnlyList<string> Methods,
    int Count);

public sealed record MethodParamInfo(string Name, TypeSig Type);

public sealed class IndexedMethod
{
    internal IndexedMethod(
        IndexedType declaringType,
        MethodDefinitionHandle handle,
        int metadataToken,
        string name,
        string? obfuscatedName,
        MethodAttributes attributes,
        int genericArity,
        TypeSig returnType,
        IReadOnlyList<MethodParamInfo> parameters,
        InlinedIntoInfo? inlinedInto,
        SharedBodyInfo? sharedBody,
        bool hasFieldAccessorAttribute,
        int? overloadResolutionPriority,
        int? callerCount,
        int rva)
    {
        DeclaringType = declaringType;
        Handle = handle;
        MetadataToken = metadataToken;
        Name = name;
        ObfuscatedName = obfuscatedName;
        Attributes = attributes;
        GenericArity = genericArity;
        ReturnType = returnType;
        Parameters = parameters;
        InlinedInto = inlinedInto;
        SharedBody = sharedBody;
        HasFieldAccessorAttribute = hasFieldAccessorAttribute;
        OverloadResolutionPriority = overloadResolutionPriority;
        CallerCount = callerCount;
        RelativeVirtualAddress = rva;
    }

    public IndexedType DeclaringType { get; }
    public MethodDefinitionHandle Handle { get; }
    public int MetadataToken { get; }
    public string Name { get; }
    public string? ObfuscatedName { get; }
    public MethodAttributes Attributes { get; }
    public int GenericArity { get; }
    public TypeSig ReturnType { get; }
    public IReadOnlyList<MethodParamInfo> Parameters { get; }
    public InlinedIntoInfo? InlinedInto { get; }
    public SharedBodyInfo? SharedBody { get; }
    public bool HasFieldAccessorAttribute { get; private set; }
    public int? OverloadResolutionPriority { get; }
    public bool HasNegativeOverloadPriority => OverloadResolutionPriority is < 0;
    public bool HasNonZeroOverloadPriority => OverloadResolutionPriority is not null and not 0;
    public int? CallerCount { get; }
    public int RelativeVirtualAddress { get; }

    internal void MarkFieldAccessorAttribute() => HasFieldAccessorAttribute = true;

    public bool IsStatic => (Attributes & MethodAttributes.Static) != 0;
    public bool IsVirtual => (Attributes & MethodAttributes.Virtual) != 0;
    public bool IsAbstract => (Attributes & MethodAttributes.Abstract) != 0;
    public bool IsConstructor => Name is ".ctor" or ".cctor";
    public bool IsGenericMethod => GenericArity > 0;

    internal Il2CppBackingKind CachedBackingKind;
}

public sealed record IndexedProperty(
    string Name,
    IndexedMethod? Getter,
    IndexedMethod? Setter);

public sealed record IndexedField(
    string Name,
    TypeSig Type,
    bool IsStatic,
    bool IsLiteral,
    bool IsInitOnly,
    bool IsPublic);

public sealed class IndexedType
{
    private readonly Dictionary<string, List<IndexedMethod>> _methodsByName;
    private readonly Dictionary<string, IndexedProperty> _propertiesByName;
    private readonly List<IndexedProperty> _allProperties;
    private readonly HashSet<string> _fieldNames;
    private readonly List<IndexedField> _allFields;
    private readonly List<IndexedMethod> _allMethods;

    internal IndexedType(
        InteropAssemblyIndex assembly,
        TypeDefinitionHandle handle,
        string fullName,
        string? obfuscatedName,
        TypeAttributes attributes,
        TypeSig? baseType,
        IReadOnlyList<TypeSig> interfaces,
        int genericArity,
        IReadOnlyList<bool> genericParamIsValueTypeConstrained,
        List<IndexedMethod> allMethods,
        Dictionary<string, List<IndexedMethod>> methodsByName,
        Dictionary<string, IndexedProperty> propertiesByName,
        List<IndexedProperty> allProperties,
        HashSet<string> fieldNames,
        List<IndexedField> allFields,
        bool hasPdmMethods)
    {
        Assembly = assembly;
        Handle = handle;
        FullName = fullName;
        ObfuscatedName = obfuscatedName;
        Attributes = attributes;
        BaseType = baseType;
        Interfaces = interfaces;
        GenericArity = genericArity;
        GenericParamIsValueTypeConstrained = genericParamIsValueTypeConstrained;
        _allMethods = allMethods;
        _methodsByName = methodsByName;
        _propertiesByName = propertiesByName;
        _allProperties = allProperties;
        _fieldNames = fieldNames;
        _allFields = allFields;
        HasPdmMethods = hasPdmMethods;
    }

    public InteropAssemblyIndex Assembly { get; }
    public TypeDefinitionHandle Handle { get; }
    public string FullName { get; }
    public string? ObfuscatedName { get; }
    public TypeAttributes Attributes { get; }
    public TypeSig? BaseType { get; }
    public IReadOnlyList<TypeSig> Interfaces { get; }
    public int GenericArity { get; }
    public IReadOnlyList<bool> GenericParamIsValueTypeConstrained { get; }
    public bool HasPdmMethods { get; private set; }

    internal void MarkHasPdmMethods() => HasPdmMethods = true;
    public int FieldCount => _fieldNames.Count;
    public int PropertyCount => _propertiesByName.Count;
    public IReadOnlyList<IndexedMethod> AllMethods => _allMethods;
    public IReadOnlyList<IndexedProperty> AllProperties => _allProperties;
    public IReadOnlyList<IndexedField> AllFields => _allFields;

    public bool IsInterface => (Attributes & TypeAttributes.ClassSemanticsMask) == TypeAttributes.Interface;
    public bool IsAbstract => (Attributes & TypeAttributes.Abstract) != 0;
    public bool IsSealed => (Attributes & TypeAttributes.Sealed) != 0;

    public IReadOnlyList<IndexedMethod> FindMethods(string methodName) =>
        _methodsByName.TryGetValue(methodName, out var list) ? list : [];

    public IndexedProperty? FindProperty(string propertyName)
    {
        if (_propertiesByName.TryGetValue(propertyName, out var exact))
        {
            return exact;
        }

        // Fallback for explicit interface property requested by bare name (e.g., "Type" -> "Dissonance.IDissonancePlayer.Type")
        var suffix = $".{propertyName}";
        IndexedProperty? candidate = null;
        foreach (var kv in _propertiesByName)
        {
            if (kv.Key.EndsWith(suffix, StringComparison.Ordinal))
            {
                if (candidate is not null)
                {
                    return null; // ambiguous across two explicit interfaces
                }
                candidate = kv.Value;
            }
        }

        return candidate;
    }

    public bool HasField(string fieldName) => _fieldNames.Contains(fieldName);

    public IndexedField? FindField(string fieldName)
    {
        if (!_fieldNames.Contains(fieldName))
        {
            return null;
        }

        foreach (var field in _allFields)
        {
            if (string.Equals(field.Name, fieldName, StringComparison.Ordinal))
            {
                return field;
            }
        }

        return null;
    }

    public bool HasFieldOrProperty(string memberName) =>
        _fieldNames.Contains(memberName) || _propertiesByName.ContainsKey(memberName);

    public IndexedMethod? FindMethodByObfuscatedOrSanitizedName(string nativeName)
    {
        if (_methodsByName.TryGetValue(nativeName, out var direct) && direct.Count > 0)
        {
            return direct[0];
        }

        var sanitized = SanitizeNativeCompilerName(nativeName);
        if (_methodsByName.TryGetValue(sanitized, out var sanList) && sanList.Count > 0)
        {
            return sanList[0];
        }

        foreach (var method in _allMethods)
        {
            if (string.Equals(method.ObfuscatedName, nativeName, StringComparison.Ordinal))
            {
                return method;
            }
        }

        return null;
    }

    public static string SanitizeNativeCompilerName(string nativeName)
    {
        Span<char> buf = nativeName.Length <= 256 ? stackalloc char[nativeName.Length] : new char[nativeName.Length];
        for (var i = 0; i < nativeName.Length; i++)
        {
            var ch = nativeName[i];
            buf[i] = ch is '<' or '>' or '|' ? '_' : ch;
        }
        return new string(buf);
    }
}

public sealed class InteropAssemblyIndex : IDisposable
{
    private enum KnownAttributeKind : byte
    {
        None = 0,
        InlinedInto = 1,
        OverloadResolutionPriority = 2,
        CallerCount = 3,
        ObfuscatedName = 4,
        ReferenceAssembly = 5,
        FieldAccessor = 6,
        SharedBody = 7,
    }

    private readonly PEReader _peReader;
    private readonly MetadataReader _mr;
    private readonly EcmaTypeSigProvider _sigProvider;
    private readonly Dictionary<string, TypeDefinitionHandle> _typesByFullName;
    private readonly Dictionary<string, TypeDefinitionHandle> _typesByDotAlias;
    private readonly Dictionary<TypeDefinitionHandle, List<TypeDefinitionHandle>> _nestedTypesByParent;
    private readonly Dictionary<int, InlinedIntoInfo> _inlinedByMethodRow;
    private readonly Dictionary<int, SharedBodyInfo> _sharedBodyByMethodRow;
    private readonly HashSet<int> _fieldAccessorMethodRows;
    private readonly HashSet<PropertyDefinitionHandle> _fieldAccessorPropertyHandles;
    private readonly Dictionary<int, int> _overloadPriorityByMethodRow;
    private readonly int[] _callerCountByMethodRow;
    private readonly Dictionary<EntityHandle, string> _obfuscatedNames;
    private readonly ConcurrentDictionary<TypeDefinitionHandle, IndexedType> _loadedTypes = new();
    private Dictionary<string, string>? _forwardedTypeToAssembly;
    private readonly object _forwarderLock = new();

    private InteropAssemblyIndex(
        string filePath,
        PEReader peReader,
        MetadataReader mr,
        string shortAssemblyName,
        bool isReferenceAssembly,
        int topLevelTypeCount,
        Dictionary<string, TypeDefinitionHandle> typesByFullName,
        Dictionary<string, TypeDefinitionHandle> typesByDotAlias,
        Dictionary<TypeDefinitionHandle, List<TypeDefinitionHandle>> nestedTypesByParent,
        Dictionary<int, InlinedIntoInfo> inlinedByMethodRow,
        Dictionary<int, SharedBodyInfo> sharedBodyByMethodRow,
        HashSet<int> fieldAccessorMethodRows,
        HashSet<PropertyDefinitionHandle> fieldAccessorPropertyHandles,
        Dictionary<int, int> overloadPriorityByMethodRow,
        int[] callerCountByMethodRow,
        int callerCountAttrTotal,
        Dictionary<EntityHandle, string> obfuscatedNames)
    {
        FilePath = filePath;
        _peReader = peReader;
        _mr = mr;
        ShortAssemblyName = shortAssemblyName;
        IsReferenceAssembly = isReferenceAssembly;
        TopLevelTypeCount = topLevelTypeCount;
        _sigProvider = new EcmaTypeSigProvider(mr, shortAssemblyName);
        _typesByFullName = typesByFullName;
        _typesByDotAlias = typesByDotAlias;
        _nestedTypesByParent = nestedTypesByParent;
        _inlinedByMethodRow = inlinedByMethodRow;
        _sharedBodyByMethodRow = sharedBodyByMethodRow;
        _fieldAccessorMethodRows = fieldAccessorMethodRows;
        _fieldAccessorPropertyHandles = fieldAccessorPropertyHandles;
        _overloadPriorityByMethodRow = overloadPriorityByMethodRow;
        var negativeCount = 0;
        var nonZeroCount = 0;
        foreach (var prio in overloadPriorityByMethodRow.Values)
        {
            if (prio != 0)
            {
                nonZeroCount++;
                if (prio < 0)
                {
                    negativeCount++;
                }
            }
        }
        NegativeOverloadPriorityCount = negativeCount;
        SyntheticOverloadPriorityCount = nonZeroCount;
        _callerCountByMethodRow = callerCountByMethodRow;
        CallerCountAttributeCount = callerCountAttrTotal;
        _obfuscatedNames = obfuscatedNames;
    }

    public string FilePath { get; }
    public string ShortAssemblyName { get; }
    public bool IsReferenceAssembly { get; }
    public int TypeDefinitionCount => _mr.TypeDefinitions.Count;
    public int TopLevelTypeCount { get; }
    public int MethodDefinitionCount => _mr.MethodDefinitions.Count;
    public int InlinedIntoCount => _inlinedByMethodRow.Count;
    public int NegativeOverloadPriorityCount { get; }
    public int SyntheticOverloadPriorityCount { get; }
    public int CallerCountAttributeCount { get; }
    public int ObfuscatedNameCount => _obfuscatedNames.Count;

    internal PEReader PeReader => _peReader;
    internal MetadataReader MetadataReader => _mr;
    internal EcmaTypeSigProvider SignatureProvider => _sigProvider;

    internal static bool ReferencesIl2CppRuntime(MetadataReader mr)
    {
        foreach (var asmRefHandle in mr.AssemblyReferences)
        {
            var name = mr.GetString(mr.GetAssemblyReference(asmRefHandle).Name);
            if (name.StartsWith("Il2Cpp", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("IL2CPP", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("SPTushonka.", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public IEnumerable<string> AllTypeFullNames => _typesByFullName.Keys;

    public static InteropAssemblyIndex Load(string assemblyPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(assemblyPath);
        var bytes = File.ReadAllBytes(assemblyPath);
        return LoadFromBytes(assemblyPath, bytes);
    }

    public static InteropAssemblyIndex LoadFromBytes(string virtualOrFilePath, byte[] peBytes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(virtualOrFilePath);
        ArgumentNullException.ThrowIfNull(peBytes);

        var immutable = ImmutableCollectionsMarshal.AsImmutableArray(peBytes);
        var peReader = new PEReader(immutable);
        try
        {
            if (!peReader.HasMetadata)
            {
                throw new InvalidDataException($"PE file '{virtualOrFilePath}' does not contain ECMA-335 metadata.");
            }

            var mr = peReader.GetMetadataReader();
            var shortAsmName = mr.IsAssembly
                ? MethodAddressDb.NormalizeShortAssemblyName(mr.GetString(mr.GetAssemblyDefinition().Name))
                : Path.GetFileNameWithoutExtension(virtualOrFilePath);

            // 1. Index all TypeDefinitions in a single sequential pass
            var typeCount = mr.TypeDefinitions.Count;
            var typesByFullName = new Dictionary<string, TypeDefinitionHandle>(typeCount, StringComparer.Ordinal);
            var typesByDotAlias = new Dictionary<string, TypeDefinitionHandle>(StringComparer.Ordinal);
            var nestedTypesByParent = new Dictionary<TypeDefinitionHandle, List<TypeDefinitionHandle>>();
            var knownAttrCtors = new Dictionary<EntityHandle, KnownAttributeKind>();
            var topLevelCount = 0;

            foreach (var tdHandle in mr.TypeDefinitions)
            {
                var td = mr.GetTypeDefinition(tdHandle);
                var declaring = td.GetDeclaringType();
                if (declaring.IsNil)
                {
                    topLevelCount++;
                    var name = mr.GetString(td.Name);
                    if (name == "<Module>")
                    {
                        continue;
                    }

                    var ns = mr.GetString(td.Namespace);
                    var fullName = string.IsNullOrEmpty(ns) ? name : $"{ns}.{name}";
                    typesByFullName[fullName] = tdHandle;

                    var localAttrKind = ClassifyAttributeTypeName(name);
                    if (localAttrKind != KnownAttributeKind.None)
                    {
                        foreach (var mHandle in td.GetMethods())
                        {
                            var md = mr.GetMethodDefinition(mHandle);
                            if (mr.StringComparer.Equals(md.Name, ".ctor"))
                            {
                                knownAttrCtors[mHandle] = localAttrKind;
                            }
                        }
                    }
                }
                else
                {
                    if (!nestedTypesByParent.TryGetValue(declaring, out var siblings))
                    {
                        siblings = [];
                        nestedTypesByParent[declaring] = siblings;
                    }
                    siblings.Add(tdHandle);

                    var fullName = MetadataNameHelper.GetTypeDefinitionFullName(mr, tdHandle);
                    typesByFullName[fullName] = tdHandle;
                    var dotAlias = fullName.Replace('+', '.');
                    typesByDotAlias.TryAdd(dotAlias, tdHandle);
                }
            }

            // 2. Pre-match MemberReference attribute constructors (zero string allocations for non-.ctor MemberRefs)
            foreach (var mrHandle in mr.MemberReferences)
            {
                var memberRef = mr.GetMemberReference(mrHandle);
                if (!mr.StringComparer.Equals(memberRef.Name, ".ctor"))
                {
                    continue;
                }

                var parent = memberRef.Parent;
                string? attrTypeName = parent.Kind switch
                {
                    HandleKind.TypeReference => mr.GetString(mr.GetTypeReference((TypeReferenceHandle)parent).Name),
                    HandleKind.TypeDefinition => mr.GetString(mr.GetTypeDefinition((TypeDefinitionHandle)parent).Name),
                    _ => null,
                };

                if (attrTypeName is not null)
                {
                    var kind = ClassifyAttributeTypeName(attrTypeName);
                    if (kind != KnownAttributeKind.None)
                    {
                        knownAttrCtors[mrHandle] = kind;
                    }
                }
            }

            // 3. Single sequential scan over CustomAttributes filtering strictly by constructor handle
            var inlinedByMethodRow = new Dictionary<int, InlinedIntoInfo>();
            var sharedBodyByMethodRow = new Dictionary<int, SharedBodyInfo>();
            var fieldAccessorMethodRows = new HashSet<int>();
            var fieldAccessorPropertyHandles = new HashSet<PropertyDefinitionHandle>();
            var overloadPriorityByRow = new Dictionary<int, int>();
            var callerCountByRow = new int[mr.MethodDefinitions.Count + 1];
            Array.Fill(callerCountByRow, -1);
            var callerCountTotal = 0;
            var obfuscatedNames = new Dictionary<EntityHandle, string>();
            var isReferenceAssembly = false;

            if (knownAttrCtors.Count > 0)
            {
                foreach (var caHandle in mr.CustomAttributes)
                {
                    var ca = mr.GetCustomAttribute(caHandle);
                    if (!knownAttrCtors.TryGetValue(ca.Constructor, out var kind))
                    {
                        continue;
                    }

                    switch (kind)
                    {
                        case KnownAttributeKind.ReferenceAssembly:
                            if (ca.Parent.Kind == HandleKind.AssemblyDefinition)
                            {
                                isReferenceAssembly = true;
                            }
                            break;

                        case KnownAttributeKind.CallerCount:
                            if (ca.Parent.Kind == HandleKind.MethodDefinition &&
                                TryDecodeSingleInt32Attribute(mr, ca.Value, out var callerCount))
                            {
                                var row = MetadataTokens.GetRowNumber(ca.Parent);
                                callerCountByRow[row] = callerCount;
                                callerCountTotal++;
                            }
                            break;

                        case KnownAttributeKind.OverloadResolutionPriority:
                            if (ca.Parent.Kind == HandleKind.MethodDefinition &&
                                TryDecodeSingleInt32Attribute(mr, ca.Value, out var priority))
                            {
                                overloadPriorityByRow[MetadataTokens.GetRowNumber(ca.Parent)] = priority;
                            }
                            break;

                        case KnownAttributeKind.InlinedInto:
                            if (ca.Parent.Kind == HandleKind.MethodDefinition &&
                                TryDecodeInlinedIntoAttribute(mr, ca.Constructor, ca.Value, out var inlinedInfo))
                            {
                                inlinedByMethodRow[MetadataTokens.GetRowNumber(ca.Parent)] = inlinedInfo;
                            }
                            break;

                        case KnownAttributeKind.ObfuscatedName:
                            if (TryDecodeSingleStringAttribute(mr, ca.Value, out var obfName) && obfName is not null)
                            {
                                obfuscatedNames[ca.Parent] = obfName;
                            }
                            break;

                        case KnownAttributeKind.FieldAccessor:
                            if (ca.Parent.Kind == HandleKind.MethodDefinition)
                            {
                                fieldAccessorMethodRows.Add(MetadataTokens.GetRowNumber(ca.Parent));
                            }
                            else if (ca.Parent.Kind == HandleKind.PropertyDefinition)
                            {
                                fieldAccessorPropertyHandles.Add((PropertyDefinitionHandle)ca.Parent);
                            }
                            break;

                        case KnownAttributeKind.SharedBody:
                            if (ca.Parent.Kind == HandleKind.MethodDefinition &&
                                TryDecodeSharedBodyAttribute(mr, ca.Value, out var sharedBodyInfo))
                            {
                                sharedBodyByMethodRow[MetadataTokens.GetRowNumber(ca.Parent)] = sharedBodyInfo;
                            }
                            break;
                    }
                }
            }

            return new InteropAssemblyIndex(
                virtualOrFilePath,
                peReader,
                mr,
                shortAsmName,
                isReferenceAssembly,
                topLevelCount,
                typesByFullName,
                typesByDotAlias,
                nestedTypesByParent,
                inlinedByMethodRow,
                sharedBodyByMethodRow,
                fieldAccessorMethodRows,
                fieldAccessorPropertyHandles,
                overloadPriorityByRow,
                callerCountByRow,
                callerCountTotal,
                obfuscatedNames);
        }
        catch
        {
            peReader.Dispose();
            throw;
        }
    }

    public IndexedType? FindType(string fullName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fullName);
        if (_typesByFullName.TryGetValue(fullName, out var handle) ||
            _typesByDotAlias.TryGetValue(fullName, out handle))
        {
            return GetOrBuildIndexedType(handle);
        }

        // Also handle generic arity suffix searches or slash-separated nested type syntax ("Outer/Inner")
        if (fullName.Contains('/', StringComparison.Ordinal))
        {
            var normalized = fullName.Replace('/', '+');
            if (_typesByFullName.TryGetValue(normalized, out handle))
            {
                return GetOrBuildIndexedType(handle);
            }
        }

        return null;
    }

    public IReadOnlyList<IndexedType> GetDirectNestedTypes(IndexedType declaringType, BindingFlags bindingFlags)
    {
        ArgumentNullException.ThrowIfNull(declaringType);
        if (!_nestedTypesByParent.TryGetValue(declaringType.Handle, out var nestedHandles) || nestedHandles.Count == 0)
        {
            return [];
        }

        var includePublic = (bindingFlags & BindingFlags.Public) != 0;
        var includeNonPublic = (bindingFlags & BindingFlags.NonPublic) != 0;
        if (!includePublic && !includeNonPublic)
        {
            return [];
        }

        var results = new List<IndexedType>(nestedHandles.Count);
        foreach (var nh in nestedHandles)
        {
            var td = _mr.GetTypeDefinition(nh);
            var isNestedPublic = (td.Attributes & TypeAttributes.VisibilityMask) == TypeAttributes.NestedPublic;
            if (isNestedPublic ? includePublic : includeNonPublic)
            {
                results.Add(GetOrBuildIndexedType(nh));
            }
        }

        return results;
    }

    public bool TryGetForwardedAssembly(string fullTypeName, out string targetShortAssemblyName)
    {
        targetShortAssemblyName = string.Empty;
        if (_mr.ExportedTypes.Count == 0)
        {
            return false;
        }

        var map = GetOrBuildForwardedTypes();
        return map.TryGetValue(fullTypeName, out targetShortAssemblyName!);
    }

    private Dictionary<string, string> GetOrBuildForwardedTypes()
    {
        if (_forwardedTypeToAssembly is not null)
        {
            return _forwardedTypeToAssembly;
        }

        lock (_forwarderLock)
        {
            if (_forwardedTypeToAssembly is not null)
            {
                return _forwardedTypeToAssembly;
            }

            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var etHandle in _mr.ExportedTypes)
            {
                var (fullName, asmShort) = ResolveExportedTypeIdentity(etHandle);
                if (asmShort is not null && !string.IsNullOrEmpty(fullName))
                {
                    map.TryAdd(fullName, asmShort);
                }
            }

            _forwardedTypeToAssembly = map;
            return map;
        }
    }

    private (string FullName, string? AssemblyShortName) ResolveExportedTypeIdentity(ExportedTypeHandle handle)
    {
        var et = _mr.GetExportedType(handle);
        var name = _mr.GetString(et.Name);
        if (et.Implementation.Kind == HandleKind.ExportedType)
        {
            var (parentName, parentAsm) = ResolveExportedTypeIdentity((ExportedTypeHandle)et.Implementation);
            return ($"{parentName}+{name}", parentAsm);
        }

        var ns = _mr.GetString(et.Namespace);
        var fullName = string.IsNullOrEmpty(ns) ? name : $"{ns}.{name}";
        if (et.IsForwarder && et.Implementation.Kind == HandleKind.AssemblyReference)
        {
            var asmRef = _mr.GetAssemblyReference((AssemblyReferenceHandle)et.Implementation);
            return (fullName, MethodAddressDb.NormalizeShortAssemblyName(_mr.GetString(asmRef.Name)));
        }

        return (fullName, null);
    }

    public IndexedMethod? FindMethodByMetadataToken(int metadataToken)
    {
        var handle = MetadataTokens.EntityHandle(metadataToken);
        if (handle.Kind != HandleKind.MethodDefinition)
        {
            return null;
        }

        var mdHandle = (MethodDefinitionHandle)handle;
        var row = MetadataTokens.GetRowNumber(mdHandle);
        if (row <= 0 || row > _mr.MethodDefinitions.Count)
        {
            return null;
        }

        var md = _mr.GetMethodDefinition(mdHandle);
        var declaringHandle = md.GetDeclaringType();
        if (declaringHandle.IsNil)
        {
            return null;
        }

        var indexedType = GetOrBuildIndexedType(declaringHandle);
        foreach (var method in indexedType.AllMethods)
        {
            if (method.MetadataToken == metadataToken)
            {
                return method;
            }
        }

        return null;
    }

    public Il2CppBackingKind GetBackingKind(IndexedMethod method)
    {
        ArgumentNullException.ThrowIfNull(method);
        if (method.CachedBackingKind != Il2CppBackingKind.Unknown)
        {
            return method.CachedBackingKind;
        }

        var kind = ClassifyMethodIlBacking(method);
        method.CachedBackingKind = kind;
        return kind;
    }

    public void Dispose() => _peReader.Dispose();

    internal IndexedType GetOrBuildIndexedType(TypeDefinitionHandle tdHandle) =>
        _loadedTypes.GetOrAdd(tdHandle, BuildIndexedType);

    private IndexedType BuildIndexedType(TypeDefinitionHandle tdHandle)
    {
        var td = _mr.GetTypeDefinition(tdHandle);
        var fullName = MetadataNameHelper.GetTypeDefinitionFullName(_mr, tdHandle);

        var genericParams = td.GetGenericParameters();
        var typeParamNames = new List<string>(genericParams.Count);
        var valueTypeConstrained = new List<bool>(genericParams.Count);
        foreach (var gpHandle in genericParams)
        {
            var gp = _mr.GetGenericParameter(gpHandle);
            typeParamNames.Add(_mr.GetString(gp.Name));
            var isStructConstrained = (gp.Attributes & GenericParameterAttributes.NotNullableValueTypeConstraint) != 0;
            valueTypeConstrained.Add(isStructConstrained);
        }

        var typeGenericCtx = new GenericSigContext(typeParamNames, null);
        TypeSig? baseType = td.BaseType.IsNil
            ? null
            : MetadataNameHelper.ResolveEntityToTypeSig(_mr, _sigProvider, ShortAssemblyName, td.BaseType, typeGenericCtx);

        var interfaceImpls = td.GetInterfaceImplementations();
        var interfaces = new List<TypeSig>(interfaceImpls.Count);
        foreach (var ifaceImplHandle in interfaceImpls)
        {
            var ifaceImpl = _mr.GetInterfaceImplementation(ifaceImplHandle);
            interfaces.Add(MetadataNameHelper.ResolveEntityToTypeSig(_mr, _sigProvider, ShortAssemblyName, ifaceImpl.Interface, typeGenericCtx));
        }

        var allMethods = new List<IndexedMethod>();
        var methodsByName = new Dictionary<string, List<IndexedMethod>>(StringComparer.Ordinal);
        var methodByHandle = new Dictionary<MethodDefinitionHandle, IndexedMethod>();
        var propertiesByName = new Dictionary<string, IndexedProperty>(StringComparer.Ordinal);
        var allProperties = new List<IndexedProperty>();
        var fieldNames = new HashSet<string>(StringComparer.Ordinal);
        var allFields = new List<IndexedField>();
        var hasPdmMethods = false;

        foreach (var fdHandle in td.GetFields())
        {
            var fd = _mr.GetFieldDefinition(fdHandle);
            var fieldName = _mr.GetString(fd.Name);
            fieldNames.Add(fieldName);
            var fieldType = fd.DecodeSignature(_sigProvider, typeGenericCtx);
            var fieldAttrs = fd.Attributes;
            allFields.Add(new IndexedField(
                Name: fieldName,
                Type: fieldType,
                IsStatic: (fieldAttrs & FieldAttributes.Static) != 0,
                IsLiteral: (fieldAttrs & FieldAttributes.Literal) != 0,
                IsInitOnly: (fieldAttrs & FieldAttributes.InitOnly) != 0,
                IsPublic: (fieldAttrs & FieldAttributes.FieldAccessMask) == FieldAttributes.Public));
        }

        _obfuscatedNames.TryGetValue(tdHandle, out var typeObfName);

        // Allocate IndexedType shell after collecting methods; use placeholder list reference populated in place
        var indexedType = new IndexedType(
            this,
            tdHandle,
            fullName,
            typeObfName,
            td.Attributes,
            baseType,
            interfaces,
            genericParams.Count,
            valueTypeConstrained,
            allMethods,
            methodsByName,
            propertiesByName,
            allProperties,
            fieldNames,
            allFields,
            hasPdmMethods: false);

        foreach (var mdHandle in td.GetMethods())
        {
            var md = _mr.GetMethodDefinition(mdHandle);
            var methodName = _mr.GetString(md.Name);
            if (methodName.Contains("_PDM_", StringComparison.Ordinal))
            {
                hasPdmMethods = true;
            }

            var row = MetadataTokens.GetRowNumber(mdHandle);
            var token = MetadataTokens.GetToken(mdHandle);

            var mdGenericParams = md.GetGenericParameters();
            List<string>? mdParamNames = null;
            if (mdGenericParams.Count > 0)
            {
                mdParamNames = new List<string>(mdGenericParams.Count);
                foreach (var gpH in mdGenericParams)
                {
                    mdParamNames.Add(_mr.GetString(_mr.GetGenericParameter(gpH).Name));
                }
            }

            var methodSigCtx = new GenericSigContext(typeParamNames, mdParamNames);
            var sig = md.DecodeSignature(_sigProvider, methodSigCtx);

            var paramHandles = md.GetParameters();
            var paramNamesBySeq = new Dictionary<int, string>(paramHandles.Count);
            foreach (var pHandle in paramHandles)
            {
                var p = _mr.GetParameter(pHandle);
                if (p.SequenceNumber > 0)
                {
                    paramNamesBySeq[p.SequenceNumber] = _mr.GetString(p.Name);
                }
            }

            var parameters = new List<MethodParamInfo>(sig.ParameterTypes.Length);
            for (var i = 0; i < sig.ParameterTypes.Length; i++)
            {
                paramNamesBySeq.TryGetValue(i + 1, out var pName);
                parameters.Add(new MethodParamInfo(pName ?? $"arg{i}", sig.ParameterTypes[i]));
            }

            _inlinedByMethodRow.TryGetValue(row, out var inlinedInfo);
            _sharedBodyByMethodRow.TryGetValue(row, out var sharedBodyInfo);
            var hasFieldAccessorAttr = _fieldAccessorMethodRows.Contains(row);
            int? overloadPriority = _overloadPriorityByMethodRow.TryGetValue(row, out var prioVal) ? prioVal : null;
            int? callerCount = row < _callerCountByMethodRow.Length && _callerCountByMethodRow[row] >= 0
                ? _callerCountByMethodRow[row]
                : null;
            _obfuscatedNames.TryGetValue(mdHandle, out var obfName);

            var indexedMethod = new IndexedMethod(
                indexedType,
                mdHandle,
                token,
                methodName,
                obfName,
                md.Attributes,
                mdGenericParams.Count,
                sig.ReturnType,
                parameters,
                inlinedInfo,
                sharedBodyInfo,
                hasFieldAccessorAttr,
                overloadPriority,
                callerCount,
                md.RelativeVirtualAddress);

            allMethods.Add(indexedMethod);
            methodByHandle[mdHandle] = indexedMethod;
            if (!methodsByName.TryGetValue(methodName, out var byNameList))
            {
                byNameList = [];
                methodsByName[methodName] = byNameList;
            }
            byNameList.Add(indexedMethod);
        }

        foreach (var pdHandle in td.GetProperties())
        {
            var pd = _mr.GetPropertyDefinition(pdHandle);
            var propName = _mr.GetString(pd.Name);
            var accessors = pd.GetAccessors();
            IndexedMethod? getter = !accessors.Getter.IsNil && methodByHandle.TryGetValue(accessors.Getter, out var g) ? g : null;
            IndexedMethod? setter = !accessors.Setter.IsNil && methodByHandle.TryGetValue(accessors.Setter, out var s) ? s : null;
            if (_fieldAccessorPropertyHandles.Contains(pdHandle))
            {
                getter?.MarkFieldAccessorAttribute();
                setter?.MarkFieldAccessorAttribute();
            }
            var indexedProp = new IndexedProperty(propName, getter, setter);
            propertiesByName[propName] = indexedProp;
            allProperties.Add(indexedProp);
        }

        if (hasPdmMethods)
        {
            indexedType.MarkHasPdmMethods();
        }

        return indexedType;
    }

    private Il2CppBackingKind ClassifyMethodIlBacking(IndexedMethod method)
    {
        // Pass20GenerateStaticConstructors emits Ldsfld NativeMethodInfoPtr_* inside wrapper .cctor() to cache
        // direct-call pointers; .cctor() itself is managed wrapper initialization, never a patchable native body.
        if (string.Equals(method.Name, ".cctor", StringComparison.Ordinal))
        {
            return Il2CppBackingKind.ManagedOrUnstripped;
        }

        // Hollowed GameLibs reference assemblies strip IL bodies (RVA == 0) while keeping [FieldAccessorAttribute].
        if (method.HasFieldAccessorAttribute)
        {
            return Il2CppBackingKind.FieldAccessor;
        }

        if (method.RelativeVirtualAddress <= 0)
        {
            return Il2CppBackingKind.ManagedOrUnstripped;
        }

        MethodBodyBlock body;
        try
        {
            body = _peReader.GetMethodBody(method.RelativeVirtualAddress);
        }
        catch (BadImageFormatException)
        {
            return Il2CppBackingKind.ManagedOrUnstripped;
        }

        var ilBytes = body.GetILBytes();
        if (ilBytes is null || ilBytes.Length == 0)
        {
            return Il2CppBackingKind.ManagedOrUnstripped;
        }

        var sawInterfacePtr = false;
        var sawFieldAccessor = false;

        foreach (var inst in IlInstructionReader.Decode(ilBytes))
        {
            if (inst.OpCode != OpCodes.Ldsfld)
            {
                continue;
            }

            var (declaringTypeName, fieldName) = ResolveFieldTokenName(inst.OperandToken);
            if (fieldName is null)
            {
                continue;
            }

            if (fieldName.StartsWith("NativeMethodInfoPtr_", StringComparison.Ordinal))
            {
                return Il2CppBackingKind.NativeMethod;
            }

            if (fieldName == "Pointer" &&
                declaringTypeName is not null &&
                declaringTypeName.Contains("MethodInfoStoreGeneric_", StringComparison.Ordinal))
            {
                return Il2CppBackingKind.NativeMethod;
            }

            if (fieldName.StartsWith("NativeInterfaceMethodInfoPtr_", StringComparison.Ordinal))
            {
                sawInterfacePtr = true;
            }
            else if (fieldName.StartsWith("NativeFieldInfoPtr_", StringComparison.Ordinal) ||
                     fieldName.StartsWith("NativeFieldOffset_", StringComparison.Ordinal))
            {
                sawFieldAccessor = true;
            }
        }

        if (sawInterfacePtr)
        {
            return Il2CppBackingKind.NativeInterfaceMethod;
        }

        if (sawFieldAccessor)
        {
            return Il2CppBackingKind.FieldAccessor;
        }

        return Il2CppBackingKind.ManagedOrUnstripped;
    }

    private (string? DeclaringTypeName, string? FieldName) ResolveFieldTokenName(int token)
    {
        var handle = MetadataTokens.EntityHandle(token);
        if (handle.Kind == HandleKind.FieldDefinition)
        {
            var fd = _mr.GetFieldDefinition((FieldDefinitionHandle)handle);
            var fName = _mr.GetString(fd.Name);
            var decl = fd.GetDeclaringType();
            var dName = decl.IsNil ? null : _mr.GetString(_mr.GetTypeDefinition(decl).Name);
            return (dName, fName);
        }

        if (handle.Kind == HandleKind.MemberReference)
        {
            var memRef = _mr.GetMemberReference((MemberReferenceHandle)handle);
            var fName = _mr.GetString(memRef.Name);
            var parent = memRef.Parent;
            string? dName = parent.Kind switch
            {
                HandleKind.TypeReference => _mr.GetString(_mr.GetTypeReference((TypeReferenceHandle)parent).Name),
                HandleKind.TypeDefinition => _mr.GetString(_mr.GetTypeDefinition((TypeDefinitionHandle)parent).Name),
                HandleKind.TypeSpecification => ResolveTypeSpecSimpleName((TypeSpecificationHandle)parent),
                _ => null,
            };
            return (dName, fName);
        }

        return (null, null);
    }

    private string? ResolveTypeSpecSimpleName(TypeSpecificationHandle handle)
    {
        var sig = _mr.GetTypeSpecification(handle).DecodeSignature(_sigProvider, default);
        return sig.FullName;
    }

    private static KnownAttributeKind ClassifyAttributeTypeName(string typeName) =>
        typeName switch
        {
            "InlinedIntoAttribute" => KnownAttributeKind.InlinedInto,
            "OverloadResolutionPriorityAttribute" => KnownAttributeKind.OverloadResolutionPriority,
            "CallerCountAttribute" => KnownAttributeKind.CallerCount,
            "ObfuscatedNameAttribute" => KnownAttributeKind.ObfuscatedName,
            "ReferenceAssemblyAttribute" => KnownAttributeKind.ReferenceAssembly,
            "FieldAccessorAttribute" => KnownAttributeKind.FieldAccessor,
            "SharedBodyAttribute" => KnownAttributeKind.SharedBody,
            _ => KnownAttributeKind.None,
        };

    private static bool TryDecodeSingleInt32Attribute(MetadataReader mr, BlobHandle blobHandle, out int value)
    {
        value = 0;
        if (blobHandle.IsNil)
        {
            return false;
        }

        var reader = mr.GetBlobReader(blobHandle);
        if (reader.RemainingBytes < 6 || reader.ReadUInt16() != 0x0001)
        {
            return false;
        }

        value = reader.ReadInt32();
        return true;
    }

    private static bool TryDecodeSingleStringAttribute(MetadataReader mr, BlobHandle blobHandle, out string? value)
    {
        value = null;
        if (blobHandle.IsNil)
        {
            return false;
        }

        var reader = mr.GetBlobReader(blobHandle);
        if (reader.RemainingBytes < 3 || reader.ReadUInt16() != 0x0001)
        {
            return false;
        }

        try
        {
            value = reader.ReadSerializedString();
            return true;
        }
        catch (BadImageFormatException)
        {
            return false;
        }
    }

    private static int TryReadConstructorParamCount(MetadataReader mr, EntityHandle ctorHandle)
    {
        try
        {
            BlobHandle sigBlob = ctorHandle.Kind switch
            {
                HandleKind.MethodDefinition => mr.GetMethodDefinition((MethodDefinitionHandle)ctorHandle).Signature,
                HandleKind.MemberReference => mr.GetMemberReference((MemberReferenceHandle)ctorHandle).Signature,
                _ => default,
            };

            if (sigBlob.IsNil)
            {
                return -1;
            }

            var sigReader = mr.GetBlobReader(sigBlob);
            if (sigReader.RemainingBytes < 2)
            {
                return -1;
            }

            var header = sigReader.ReadByte();
            if ((header & 0x10) != 0)
            {
                _ = sigReader.ReadCompressedInteger();
            }

            return sigReader.ReadCompressedInteger();
        }
        catch (BadImageFormatException)
        {
            return -1;
        }
    }

    private static bool TryDecodeInlinedIntoAttribute(
        MetadataReader mr,
        EntityHandle ctorHandle,
        BlobHandle blobHandle,
        out InlinedIntoInfo info)
    {
        info = null!;
        if (blobHandle.IsNil)
        {
            return false;
        }

        var reader = mr.GetBlobReader(blobHandle);
        if (reader.RemainingBytes < 14 || reader.ReadUInt16() != 0x0001)
        {
            return false;
        }

        try
        {
            var numElem = reader.ReadUInt32();
            string[] callers;
            if (numElem == 0xFFFFFFFFu)
            {
                callers = [];
            }
            else
            {
                if (numElem > 4096)
                {
                    return false;
                }

                callers = new string[numElem];
                for (var i = 0; i < numElem; i++)
                {
                    callers[i] = reader.ReadSerializedString() ?? string.Empty;
                }
            }

            var count = reader.ReadInt32();
            var directCalls = reader.ReadInt32();

            // Per ECMA-335 II.23.3, every CustomAttrib blob ends with a 2-byte uint16 NumNamed trailer.
            // Only decode a 4th fixed `string forwardsTo` argument when the attribute constructor declares >= 4 parameters
            // (or fallback: more than the 2-byte trailer remains when ctor param count cannot be read).
            var fixedParamCount = TryReadConstructorParamCount(mr, ctorHandle);
            var hasForwardsToFixedArg = fixedParamCount >= 4 || (fixedParamCount < 0 && reader.RemainingBytes > 2);
            var forwardsTo = hasForwardsToFixedArg && reader.RemainingBytes > 2
                ? reader.ReadSerializedString()
                : null;
            info = new InlinedIntoInfo(callers, count, directCalls, forwardsTo);
            return true;
        }
        catch (BadImageFormatException)
        {
            return false;
        }
    }

    private static bool TryDecodeSharedBodyAttribute(
        MetadataReader mr,
        BlobHandle blobHandle,
        out SharedBodyInfo info)
    {
        info = null!;
        if (blobHandle.IsNil)
        {
            return false;
        }

        var reader = mr.GetBlobReader(blobHandle);
        if (reader.RemainingBytes < 10 || reader.ReadUInt16() != 0x0001)
        {
            return false;
        }

        try
        {
            var numElem = reader.ReadUInt32();
            string[] methods;
            if (numElem == 0xFFFFFFFFu)
            {
                methods = [];
            }
            else
            {
                if (numElem > 4096)
                {
                    return false;
                }

                methods = new string[numElem];
                for (var i = 0; i < numElem; i++)
                {
                    methods[i] = reader.ReadSerializedString() ?? string.Empty;
                }
            }

            var count = reader.ReadInt32();
            info = new SharedBodyInfo(methods, count);
            return true;
        }
        catch (BadImageFormatException)
        {
            return false;
        }
    }
}
