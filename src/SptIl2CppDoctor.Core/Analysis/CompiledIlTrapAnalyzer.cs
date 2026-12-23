using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using SptIl2CppDoctor.Core.Metadata;
using SptIl2CppDoctor.Core.Models;

namespace SptIl2CppDoctor.Core.Analysis;

public static class CompiledIlTrapAnalyzer
{
    private const string Il2CppTaskFullName = "Il2CppSystem.Threading.Tasks.Task";
    private const string Il2CppGenericTaskFullName = "Il2CppSystem.Threading.Tasks.Task`1";
    private const string Il2CppConfiguredAwaitableFullName = "Il2CppSystem.Runtime.CompilerServices.ConfiguredTaskAwaitable";
    private const string Il2CppGenericConfiguredAwaitableFullName = "Il2CppSystem.Runtime.CompilerServices.ConfiguredTaskAwaitable`1";
    private const string SptReflectionAssemblyName = "SPTushonka.Reflection";
    private const string Il2CppTaskExtensionsFullName = "SPTushonka.Reflection.Il2Cpp.Il2CppTaskExtensions";
    private const string Il2CppImplementsAttrFullName = "Il2CppInterop.Runtime.Attributes.Il2CppImplementsAttribute";
    private const string Il2CppObjectBaseInterfaceFullName = "Il2CppInterop.Runtime.InteropTypes.IIl2CppObjectBase";

    public static List<DoctorDiagnostic> Analyze(
        IReadOnlyList<string> assemblyPaths,
        InteropUniverse? universe = null)
    {
        ArgumentNullException.ThrowIfNull(assemblyPaths);

        var diagnostics = new List<DoctorDiagnostic>();
        foreach (var assemblyPath in assemblyPaths)
        {
            if (string.IsNullOrWhiteSpace(assemblyPath) || !File.Exists(assemblyPath))
            {
                continue;
            }

            AnalyzeAssembly(Path.GetFullPath(assemblyPath), universe, diagnostics);
        }

        return diagnostics;
    }

    private static void AnalyzeAssembly(
        string fullPath,
        InteropUniverse? universe,
        List<DoctorDiagnostic> diagnostics)
    {
        try
        {
            using var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var peReader = new PEReader(fs);
            if (!peReader.HasMetadata)
            {
                return;
            }

            var mr = peReader.GetMetadataReader();
            var assemblyName = mr.IsAssembly
                ? MethodAddressDb.NormalizeShortAssemblyName(mr.GetString(mr.GetAssemblyDefinition().Name))
                : Path.GetFileNameWithoutExtension(fullPath);

            if (string.Equals(assemblyName, SptReflectionAssemblyName, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            var sigProvider = new EcmaTypeSigProvider(mr, assemblyName);

            foreach (var typeHandle in mr.TypeDefinitions)
            {
                var typeDef = mr.GetTypeDefinition(typeHandle);
                var rawTypeName = MetadataNameHelper.GetTypeDefinitionFullName(mr, typeHandle);
                if (IsExcludedTaskExtensionsType(rawTypeName))
                {
                    continue;
                }

                var typeParamNames = ReadGenericParameterNames(mr, typeDef.GetGenericParameters());

                if (universe is not null)
                {
                    AnalyzeIl2CppImplementsAttributes(
                        mr,
                        sigProvider,
                        assemblyName,
                        fullPath,
                        typeDef,
                        rawTypeName,
                        universe,
                        diagnostics);
                }

                foreach (var methodHandle in typeDef.GetMethods())
                {
                    var methodDef = mr.GetMethodDefinition(methodHandle);
                    if (methodDef.RelativeVirtualAddress == 0)
                    {
                        continue;
                    }

                    MethodBodyBlock body;
                    try
                    {
                        body = peReader.GetMethodBody(methodDef.RelativeVirtualAddress);
                    }
                    catch (BadImageFormatException)
                    {
                        continue;
                    }

                    var ilBytes = body.GetILContent();
                    if (ilBytes.IsEmpty)
                    {
                        continue;
                    }

                    var rawMethodName = mr.GetString(methodDef.Name);
                    var methodParamNames = ReadGenericParameterNames(mr, methodDef.GetGenericParameters());
                    var genericContext = new GenericSigContext(typeParamNames, methodParamNames);

                    var (sourceType, sourceMember, isAsyncStateMachine) = NormalizeAsyncStateMachineOwner(rawTypeName, rawMethodName);
                    if (!isAsyncStateMachine || IsExcludedTaskExtensionsType(sourceType))
                    {
                        continue;
                    }

                    var instructions = IlInstructionReader.Decode(ilBytes.AsSpan());
                    if (!ContainsAwaitContinuationCall(mr, instructions))
                    {
                        continue;
                    }

                    Dictionary<(string TargetDisplay, bool IsConfigured, string? TargetAssembly), int>? hits = null;
                    foreach (var inst in instructions)
                    {
                        if (inst.OpCode != OpCodes.Call && inst.OpCode != OpCodes.Callvirt)
                        {
                            continue;
                        }

                        if (!TryMatchIl2CppTaskGetAwaiterCall(
                                mr,
                                sigProvider,
                                assemblyName,
                                inst.OperandToken,
                                genericContext,
                                out var targetSig,
                                out var isConfigured))
                        {
                            continue;
                        }

                        hits ??= new Dictionary<(string TargetDisplay, bool IsConfigured, string? TargetAssembly), int>();
                        var key = (targetSig.ToDisplayString(), isConfigured, targetSig.AssemblyName);
                        hits[key] = hits.TryGetValue(key, out var count) ? count + 1 : 1;
                    }

                    if (hits is null)
                    {
                        continue;
                    }

                    foreach (var ((targetDisplay, isConfigured, targetAssembly), count) in hits)
                    {
                        var siteSuffix = count > 1 ? $" ({count} bare await sites in method)" : string.Empty;
                        var message = isConfigured
                            ? $"Bare 'await' on '{targetDisplay}'{siteSuffix} bypasses SPT's MainThread.Context and surfaces cancellation as Il2CppException; call '.AsManaged()' on the underlying Il2CppSystem.Threading.Tasks.Task before '.ConfigureAwait(...)' (using SPTushonka.Reflection.Il2Cpp)."
                            : $"Bare 'await' on '{targetDisplay}'{siteSuffix} bypasses SPT's MainThread.Context and surfaces cancellation as Il2CppException; call '.AsManaged()' before awaiting (using SPTushonka.Reflection.Il2Cpp).";

                        var recommendedFix = isConfigured
                            ? "Call '.AsManaged()' on the underlying Il2CppSystem.Threading.Tasks.Task before '.ConfigureAwait(...)' (using SPTushonka.Reflection.Il2Cpp)."
                            : "Call '.AsManaged()' from SPTushonka.Reflection.Il2Cpp before awaiting this Il2CppSystem.Threading.Tasks.Task.";

                        diagnostics.Add(new DoctorDiagnostic(
                            RuleId: RuleIds.Sptil023BareAwaitOnIl2CppTask,
                            Severity: DiagnosticSeverity.Warning,
                            Certainty: DiagnosticCertainty.ConfirmedTrap,
                            Message: message,
                            RecommendedFix: recommendedFix,
                            AssemblyName: assemblyName,
                            AssemblyPath: fullPath,
                            SourceType: sourceType,
                            SourceMember: sourceMember,
                            TargetAssembly: targetAssembly,
                            TargetType: targetDisplay,
                            TargetMember: "GetAwaiter"));
                    }
                }
            }
        }
        catch (BadImageFormatException)
        {
            // Malformed/native companion DLLs are handled upstream; never crash on non-ECMA-335 blobs.
        }
    }

    private static bool TryMatchIl2CppTaskGetAwaiterCall(
        MetadataReader mr,
        EcmaTypeSigProvider sigProvider,
        string currentAssemblyName,
        int metadataToken,
        GenericSigContext genericContext,
        out TypeSig targetTypeSig,
        out bool isConfiguredAwaitable)
    {
        targetTypeSig = default!;
        isConfiguredAwaitable = false;

        EntityHandle handle;
        try
        {
            handle = MetadataTokens.EntityHandle(metadataToken);
        }
        catch (ArgumentException)
        {
            return false;
        }

        if (handle.Kind == HandleKind.MethodSpecification)
        {
            handle = mr.GetMethodSpecification((MethodSpecificationHandle)handle).Method;
        }

        if (handle.Kind == HandleKind.MemberReference)
        {
            var memberRef = mr.GetMemberReference((MemberReferenceHandle)handle);
            if (!string.Equals(mr.GetString(memberRef.Name), "GetAwaiter", StringComparison.Ordinal))
            {
                return false;
            }

            if (memberRef.Parent.Kind is not (HandleKind.TypeReference or HandleKind.TypeSpecification or HandleKind.TypeDefinition))
            {
                return false;
            }

            TypeSig parentSig;
            try
            {
                parentSig = MetadataNameHelper.ResolveEntityToTypeSig(
                    mr,
                    sigProvider,
                    currentAssemblyName,
                    memberRef.Parent,
                    genericContext);
            }
            catch (BadImageFormatException)
            {
                return false;
            }

            return TryClassifyIl2CppAwaitableType(parentSig, out targetTypeSig, out isConfiguredAwaitable);
        }

        if (handle.Kind == HandleKind.MethodDefinition)
        {
            var methodDef = mr.GetMethodDefinition((MethodDefinitionHandle)handle);
            if (!string.Equals(mr.GetString(methodDef.Name), "GetAwaiter", StringComparison.Ordinal))
            {
                return false;
            }

            var declaringType = methodDef.GetDeclaringType();
            if (declaringType.IsNil)
            {
                return false;
            }

            var parentSig = sigProvider.GetTypeFromDefinition(mr, declaringType, 0);
            return TryClassifyIl2CppAwaitableType(parentSig, out targetTypeSig, out isConfiguredAwaitable);
        }

        return false;
    }

    private static bool TryClassifyIl2CppAwaitableType(
        TypeSig typeSig,
        out TypeSig matchedSig,
        out bool isConfiguredAwaitable)
    {
        var fullName = typeSig.Kind == TypeSigKind.GenericInstantiation && typeSig.ElementType is not null
            ? typeSig.ElementType.FullName
            : typeSig.FullName;

        if (string.Equals(fullName, Il2CppTaskFullName, StringComparison.Ordinal) ||
            string.Equals(fullName, Il2CppGenericTaskFullName, StringComparison.Ordinal))
        {
            matchedSig = typeSig;
            isConfiguredAwaitable = false;
            return true;
        }

        if (string.Equals(fullName, Il2CppConfiguredAwaitableFullName, StringComparison.Ordinal) ||
            string.Equals(fullName, Il2CppGenericConfiguredAwaitableFullName, StringComparison.Ordinal))
        {
            matchedSig = typeSig;
            isConfiguredAwaitable = true;
            return true;
        }

        matchedSig = default!;
        isConfiguredAwaitable = false;
        return false;
    }

    private static bool ContainsAwaitContinuationCall(MetadataReader mr, List<IlInstruction> instructions)
    {
        foreach (var inst in instructions)
        {
            if (inst.OpCode != OpCodes.Call && inst.OpCode != OpCodes.Callvirt)
            {
                continue;
            }

            EntityHandle handle;
            try
            {
                handle = MetadataTokens.EntityHandle(inst.OperandToken);
            }
            catch (ArgumentException)
            {
                continue;
            }

            if (handle.Kind == HandleKind.MethodSpecification)
            {
                handle = mr.GetMethodSpecification((MethodSpecificationHandle)handle).Method;
            }

            string? name = handle.Kind switch
            {
                HandleKind.MemberReference => mr.GetString(mr.GetMemberReference((MemberReferenceHandle)handle).Name),
                HandleKind.MethodDefinition => mr.GetString(mr.GetMethodDefinition((MethodDefinitionHandle)handle).Name),
                _ => null,
            };

            if (string.Equals(name, "AwaitUnsafeOnCompleted", StringComparison.Ordinal) ||
                string.Equals(name, "AwaitOnCompleted", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    internal static (string SourceType, string SourceMember, bool IsAsyncStateMachine) NormalizeAsyncStateMachineOwner(
        string rawTypeName,
        string rawMethodName)
    {
        if (!string.Equals(rawMethodName, "MoveNext", StringComparison.Ordinal))
        {
            return (rawTypeName, rawMethodName, false);
        }

        var plusIdx = rawTypeName.LastIndexOf('+');
        if (plusIdx <= 0 || plusIdx + 1 >= rawTypeName.Length)
        {
            return (rawTypeName, rawMethodName, false);
        }

        var nestedName = rawTypeName[(plusIdx + 1)..];
        if (nestedName[0] != '<')
        {
            return (rawTypeName, rawMethodName, false);
        }

        var closeIdx = nestedName.LastIndexOf('>');
        if (closeIdx <= 1 || closeIdx + 1 >= nestedName.Length)
        {
            return (rawTypeName, rawMethodName, false);
        }

        var suffix = nestedName[(closeIdx + 1)..];
        var backtickIdx = suffix.IndexOf('`', StringComparison.Ordinal);
        if (backtickIdx >= 0)
        {
            suffix = suffix[..backtickIdx];
        }

        var isAsyncStateMachine =
            string.Equals(suffix, "d", StringComparison.Ordinal) ||
            (suffix.StartsWith("d__", StringComparison.Ordinal) &&
             suffix.Length > 3 &&
             AllDigits(suffix.AsSpan(3)));

        if (!isAsyncStateMachine)
        {
            return (rawTypeName, rawMethodName, false);
        }

        var enclosingType = rawTypeName[..plusIdx];
        var originalMethod = nestedName[1..closeIdx];
        return (enclosingType, originalMethod, true);
    }

    private static bool AllDigits(ReadOnlySpan<char> span)
    {
        foreach (var ch in span)
        {
            if (ch < '0' || ch > '9')
            {
                return false;
            }
        }

        return span.Length > 0;
    }

    private static bool IsExcludedTaskExtensionsType(string typeFullName) =>
        string.Equals(typeFullName, Il2CppTaskExtensionsFullName, StringComparison.Ordinal) ||
        typeFullName.StartsWith(Il2CppTaskExtensionsFullName + "+", StringComparison.Ordinal);

    private static string[]? ReadGenericParameterNames(MetadataReader mr, GenericParameterHandleCollection handles)
    {
        if (handles.Count == 0)
        {
            return null;
        }

        var names = new string[handles.Count];
        var i = 0;
        foreach (var h in handles)
        {
            names[i++] = mr.GetString(mr.GetGenericParameter(h).Name);
        }

        return names;
    }

    private static void AnalyzeIl2CppImplementsAttributes(
        MetadataReader mr,
        EcmaTypeSigProvider sigProvider,
        string assemblyName,
        string fullPath,
        TypeDefinition typeDef,
        string rawTypeName,
        InteropUniverse universe,
        List<DoctorDiagnostic> diagnostics)
    {
        foreach (var attrHandle in typeDef.GetCustomAttributes())
        {
            var attr = mr.GetCustomAttribute(attrHandle);
            if (!IsIl2CppImplementsAttribute(mr, sigProvider, assemblyName, attr))
            {
                continue;
            }

            List<(string? AssemblyHint, string FullName)> listed;
            try
            {
                var decoded = attr.DecodeValue(StringCustomAttributeTypeProvider.Instance);
                listed = ExtractSerializedTypeNames(decoded);
            }
            catch (BadImageFormatException)
            {
                continue;
            }

            if (listed.Count == 0)
            {
                continue;
            }

            var explicitNames = new HashSet<string>(listed.Select(static x => x.FullName), StringComparer.Ordinal);
            var inheritedNames = new HashSet<string>(StringComparer.Ordinal);
            if (!typeDef.BaseType.IsNil)
            {
                try
                {
                    var baseSig = MetadataNameHelper.ResolveEntityToTypeSig(mr, sigProvider, assemblyName, typeDef.BaseType);
                    CollectTransitiveInterfaces(baseSig.AssemblyName, baseSig.FullName, universe, inheritedNames);
                }
                catch (BadImageFormatException)
                {
                    // Ignore unresolvable base types.
                }
            }

            var missing = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var (asmHint, ifaceName) in listed)
            {
                var bases = new HashSet<string>(StringComparer.Ordinal);
                CollectTransitiveInterfaces(asmHint, ifaceName, universe, bases);
                bases.Remove(ifaceName);

                foreach (var baseIface in bases)
                {
                    if (string.Equals(baseIface, Il2CppObjectBaseInterfaceFullName, StringComparison.Ordinal) ||
                        explicitNames.Contains(baseIface) ||
                        inheritedNames.Contains(baseIface))
                    {
                        continue;
                    }

                    missing.Add(baseIface);
                }
            }

            if (missing.Count == 0)
            {
                continue;
            }

            var missingFormatted = string.Join(", ", missing.Select(static m => $"'{m}'"));
            diagnostics.Add(new DoctorDiagnostic(
                RuleId: RuleIds.Sptil024IncompleteIl2CppInterfaceRegistration,
                Severity: DiagnosticSeverity.Warning,
                Certainty: DiagnosticCertainty.ConfirmedTrap,
                Message: $"Explicit [Il2CppImplements] list on '{rawTypeName}' omits transitive base IL2CPP interface(s) {missingFormatted}; Il2CppInterfaceCollection does not expand base interfaces automatically, which breaks native interface queries (such as Unity ExecuteEvents).",
                RecommendedFix: "Add the missing transitive base IL2CPP interface(s) to [Il2CppImplements(...)] or omit explicit Interfaces so ClassInjector.RegisterTypeInIl2Cpp<T>() discovers them automatically.",
                AssemblyName: assemblyName,
                AssemblyPath: fullPath,
                SourceType: rawTypeName,
                SourceMember: null,
                TargetAssembly: null,
                TargetType: string.Join(", ", missing),
                TargetMember: null));
        }
    }

    private static bool IsIl2CppImplementsAttribute(
        MetadataReader mr,
        EcmaTypeSigProvider sigProvider,
        string assemblyName,
        CustomAttribute attr)
    {
        EntityHandle ctor = attr.Constructor;
        EntityHandle declaringType;
        if (ctor.Kind == HandleKind.MemberReference)
        {
            declaringType = mr.GetMemberReference((MemberReferenceHandle)ctor).Parent;
        }
        else if (ctor.Kind == HandleKind.MethodDefinition)
        {
            declaringType = mr.GetMethodDefinition((MethodDefinitionHandle)ctor).GetDeclaringType();
        }
        else
        {
            return false;
        }

        if (declaringType.IsNil)
        {
            return false;
        }

        var sig = MetadataNameHelper.ResolveEntityToTypeSig(mr, sigProvider, assemblyName, declaringType);
        return string.Equals(sig.FullName, Il2CppImplementsAttrFullName, StringComparison.Ordinal);
    }

    private static List<(string? AssemblyHint, string FullName)> ExtractSerializedTypeNames(
        CustomAttributeValue<string> decoded)
    {
        var result = new List<(string? AssemblyHint, string FullName)>();
        foreach (var fixedArg in decoded.FixedArguments)
        {
            if (fixedArg.Value is string singleType)
            {
                if (TryParseSerializedTypeName(singleType, out var parsed))
                {
                    result.Add(parsed);
                }
            }
            else if (fixedArg.Value is System.Collections.Immutable.ImmutableArray<CustomAttributeTypedArgument<string>> arr)
            {
                foreach (var elem in arr)
                {
                    if (elem.Value is string elemType && TryParseSerializedTypeName(elemType, out var parsed))
                    {
                        result.Add(parsed);
                    }
                }
            }
        }

        return result;
    }

    private static bool TryParseSerializedTypeName(
        string raw,
        out (string? AssemblyHint, string FullName) parsed)
    {
        parsed = default;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var commaIdx = raw.IndexOf(',', StringComparison.Ordinal);
        if (commaIdx < 0)
        {
            parsed = (null, raw.Trim());
            return true;
        }

        var fullName = raw[..commaIdx].Trim();
        var rest = raw[(commaIdx + 1)..].Trim();
        var nextComma = rest.IndexOf(',', StringComparison.Ordinal);
        var asmName = (nextComma >= 0 ? rest[..nextComma] : rest).Trim();
        parsed = (string.IsNullOrEmpty(asmName) ? null : asmName, fullName);
        return !string.IsNullOrEmpty(fullName);
    }

    private static void CollectTransitiveInterfaces(
        string? assemblyHint,
        string typeFullName,
        InteropUniverse universe,
        HashSet<string> collected)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<(string? AssemblyHint, string FullName)>();
        queue.Enqueue((assemblyHint, typeFullName));

        while (queue.Count > 0)
        {
            var (hint, currentName) = queue.Dequeue();
            if (!visited.Add(currentName))
            {
                continue;
            }

            var resolved = universe.ResolveType(hint, currentName, out _);
            if (resolved is null)
            {
                continue;
            }

            if (resolved.BaseType is not null && !string.IsNullOrEmpty(resolved.BaseType.FullName))
            {
                queue.Enqueue((resolved.BaseType.AssemblyName, resolved.BaseType.FullName));
            }

            foreach (var iface in resolved.Interfaces)
            {
                if (string.IsNullOrEmpty(iface.FullName))
                {
                    continue;
                }

                // Only include interfaces resolvable inside the IL2CPP interop universe (excludes pure CLR interfaces like System.IDisposable)
                if (universe.ResolveType(iface.AssemblyName, iface.FullName, out _) is not null)
                {
                    collected.Add(iface.FullName);
                    queue.Enqueue((iface.AssemblyName, iface.FullName));
                }
            }
        }
    }

    private sealed class StringCustomAttributeTypeProvider : ICustomAttributeTypeProvider<string>
    {
        public static readonly StringCustomAttributeTypeProvider Instance = new();

        public string GetPrimitiveType(PrimitiveTypeCode typeCode) => typeCode.ToString();
        public string GetSystemType() => "System.Type";
        public string GetSZArrayType(string elementType) => elementType + "[]";
        public string GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind) =>
            MetadataNameHelper.GetTypeDefinitionFullName(reader, handle);
        public string GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind) =>
            MetadataNameHelper.GetTypeReferenceIdentity(reader, string.Empty, handle).FullName;
        public string GetTypeFromSerializedName(string name) => name;
        public PrimitiveTypeCode GetUnderlyingEnumType(string type) => PrimitiveTypeCode.Int32;
        public bool IsSystemType(string type) => string.Equals(type, "System.Type", StringComparison.Ordinal);
    }
}
