using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using SptIl2CppDoctor.Analyzers;
using SptIl2CppDoctor.Core.Metadata;
using SptIl2CppDoctor.Core.Models;

namespace SptIl2CppDoctor.Core.Analysis;

public static partial class CompiledIlTrapAnalyzer
{
    private const string Il2CppTaskFullName = "Il2CppSystem.Threading.Tasks.Task";
    private const string Il2CppGenericTaskFullName = "Il2CppSystem.Threading.Tasks.Task`1";
    private const string Il2CppConfiguredAwaitableFullName = "Il2CppSystem.Runtime.CompilerServices.ConfiguredTaskAwaitable";
    private const string Il2CppGenericConfiguredAwaitableFullName = "Il2CppSystem.Runtime.CompilerServices.ConfiguredTaskAwaitable`1";
    private const string Il2CppTaskAwaiterFullName = "Il2CppSystem.Runtime.CompilerServices.TaskAwaiter";
    private const string Il2CppGenericTaskAwaiterFullName = "Il2CppSystem.Runtime.CompilerServices.TaskAwaiter`1";
    private const string Il2CppConfiguredTaskAwaiterFullName = "Il2CppSystem.Runtime.CompilerServices.ConfiguredTaskAwaitable+ConfiguredTaskAwaiter";
    private const string Il2CppGenericConfiguredTaskAwaiterFullName = "Il2CppSystem.Runtime.CompilerServices.ConfiguredTaskAwaitable`1+ConfiguredTaskAwaiter";
    private const string SptReflectionAssemblyName = "SPTushonka.Reflection";
    private const string Il2CppTaskExtensionsFullName = "SPTushonka.Reflection.Il2Cpp.Il2CppTaskExtensions";
    private const string Il2CppImplementsAttrFullName = "Il2CppInterop.Runtime.Attributes.Il2CppImplementsAttribute";
    private const string Il2CppInterfaceCollectionFullName = "Il2CppInterop.Runtime.Injection.Il2CppInterfaceCollection";
    private const string RegisterTypeOptionsFullName = "Il2CppInterop.Runtime.Injection.RegisterTypeOptions";
    private const string ClassInjectorFullName = "Il2CppInterop.Runtime.Injection.ClassInjector";
    private const string Il2CppObjectBaseInterfaceFullName = "Il2CppInterop.Runtime.InteropTypes.IIl2CppObjectBase";
    private const string Il2CppStructArrayFullName = "Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray`1";
    private const string Il2CppReferenceArrayFullName = "Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray`1";
    private const string Il2CppStringArrayFullName = "Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStringArray";
    private const string Il2CppArrayBaseFullName = "Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppArrayBase`1";

    private static readonly HashSet<(string DeclaringType, string MethodName)> CuratedUnityOutBufferMethods =
    [
        ("UnityEngine.GeometryUtility", "CalculateFrustumPlanes"),
        ("UnityEngine.RectTransform", "GetWorldCorners"),
        ("UnityEngine.RectTransform", "GetLocalCorners"),
        ("UnityEngine.AudioClip", "GetData"),
        ("UnityEngine.LineRenderer", "GetPositions"),
        ("UnityEngine.TrailRenderer", "GetPositions"),
        ("UnityEngine.ParticleSystem", "GetParticles"),
        ("UnityEngine.Collision", "GetContacts"),
        ("UnityEngine.Collision2D", "GetContacts"),
        ("UnityEngine.Collider2D", "GetContacts"),
        ("UnityEngine.Rigidbody2D", "GetContacts"),
        ("UnityEngine.AudioSource", "GetOutputData"),
        ("UnityEngine.AudioSource", "GetSpectrumData"),
        ("UnityEngine.AudioListener", "GetOutputData"),
        ("UnityEngine.AudioListener", "GetSpectrumData"),
        ("UnityEngine.Camera", "CalculateFrustumCorners"),
    ];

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

    private static void AnalyzeBepInDependencyAttributes(
        MetadataReader mr,
        EcmaTypeSigProvider sigProvider,
        string assemblyName,
        string fullPath,
        TypeDefinition typeDef,
        string rawTypeName,
        List<DoctorDiagnostic> diagnostics)
    {
        foreach (var caHandle in typeDef.GetCustomAttributes())
        {
            var ca = mr.GetCustomAttribute(caHandle);
            if (!IsExactCustomAttributeType(mr, ca.Constructor, "BepInEx", "BepInDependency"))
            {
                continue;
            }

            if (!TryDecodeBepInDependencyConstructorSignature(mr, sigProvider, ca.Constructor, out var hasVersionStringParam, out var hasFlagsEnumParam))
            {
                continue;
            }

            if (ca.Value.IsNil)
            {
                continue;
            }

            string? rawGuid;
            string? rawVersion = null;
            var isSoftDependency = false;
            try
            {
                var blob = mr.GetBlobReader(ca.Value);
                if (blob.RemainingBytes < 2 || blob.ReadUInt16() != 0x0001)
                {
                    continue;
                }

                rawGuid = blob.ReadSerializedString();
                if (hasVersionStringParam)
                {
                    rawVersion = blob.ReadSerializedString();
                }
                else if (hasFlagsEnumParam && blob.RemainingBytes >= 4)
                {
                    isSoftDependency = (blob.ReadInt32() & 2) != 0;
                }

                if (!isSoftDependency && blob.RemainingBytes >= 2)
                {
                    var namedCount = blob.ReadUInt16();
                    for (var n = 0; n < namedCount && blob.RemainingBytes > 0; n++)
                    {
                        var memberKind = blob.ReadByte();
                        if (memberKind is not (0x53 or 0x54))
                        {
                            break;
                        }

                        var fieldType = blob.ReadByte();
                        if (fieldType == 0x55)
                        {
                            _ = blob.ReadSerializedString(); // enum type name
                            var propName = blob.ReadSerializedString();
                            if (blob.RemainingBytes < 4)
                            {
                                break;
                            }

                            var enumVal = blob.ReadInt32();
                            if (string.Equals(propName, "Flags", StringComparison.Ordinal) && (enumVal & 2) != 0)
                            {
                                isSoftDependency = true;
                            }
                        }
                        else if (fieldType == 0x0E)
                        {
                            _ = blob.ReadSerializedString();
                            _ = blob.ReadSerializedString();
                        }
                        else
                        {
                            break;
                        }
                    }
                }
            }
            catch (BadImageFormatException)
            {
                continue;
            }

            var hasLegacyGuid = BepInDependencyAnalyzer.TryMapLegacySptGuid(rawGuid, out var replacementGuid);
            var hasBadVersionRange = hasVersionStringParam && !BepInDependencyAnalyzer.IsValidExplicitSemVerRange(rawVersion);
            if (!hasLegacyGuid && !hasBadVersionRange)
            {
                continue;
            }

            var isHardBlocking = BepInDependencyAnalyzer.IsHardBlockingSptDependency(
                rawGuid,
                hasLegacyGuid,
                hasBadVersionRange,
                isSoftDependency);

            var message = BepInDependencyAnalyzer.BuildDiagnosticMessage(
                rawGuid,
                replacementGuid,
                hasLegacyGuid,
                rawVersion,
                hasBadVersionRange);
            var recommendedFix = BepInDependencyAnalyzer.BuildRecommendedFix(
                rawGuid,
                replacementGuid,
                hasLegacyGuid,
                rawVersion,
                hasBadVersionRange);

            diagnostics.Add(new DoctorDiagnostic(
                RuleId: RuleIds.Sptil003BepInDependencyRangeOrLegacyGuid,
                Severity: isHardBlocking ? DiagnosticSeverity.Error : DiagnosticSeverity.Warning,
                Certainty: DiagnosticCertainty.ConfirmedTrap,
                Message: message,
                RecommendedFix: recommendedFix,
                AssemblyName: assemblyName,
                AssemblyPath: fullPath,
                SourceType: rawTypeName,
                SourceMember: null,
                TargetAssembly: null,
                TargetType: null,
                TargetMember: null));
        }
    }

    internal static bool IsExactCustomAttributeType(
        MetadataReader mr,
        EntityHandle ctorHandle,
        string expectedNamespace,
        string expectedName)
    {
        if (ctorHandle.Kind == HandleKind.MemberReference)
        {
            var memRef = mr.GetMemberReference((MemberReferenceHandle)ctorHandle);
            if (memRef.Parent.Kind == HandleKind.TypeReference)
            {
                var tr = mr.GetTypeReference((TypeReferenceHandle)memRef.Parent);
                return string.Equals(mr.GetString(tr.Namespace), expectedNamespace, StringComparison.Ordinal) &&
                       string.Equals(mr.GetString(tr.Name), expectedName, StringComparison.Ordinal);
            }

            if (memRef.Parent.Kind == HandleKind.TypeDefinition)
            {
                var td = mr.GetTypeDefinition((TypeDefinitionHandle)memRef.Parent);
                return string.Equals(mr.GetString(td.Namespace), expectedNamespace, StringComparison.Ordinal) &&
                       string.Equals(mr.GetString(td.Name), expectedName, StringComparison.Ordinal);
            }

            return false;
        }

        if (ctorHandle.Kind == HandleKind.MethodDefinition)
        {
            var md = mr.GetMethodDefinition((MethodDefinitionHandle)ctorHandle);
            var decl = md.GetDeclaringType();
            if (decl.IsNil)
            {
                return false;
            }

            var td = mr.GetTypeDefinition(decl);
            return string.Equals(mr.GetString(td.Namespace), expectedNamespace, StringComparison.Ordinal) &&
                   string.Equals(mr.GetString(td.Name), expectedName, StringComparison.Ordinal);
        }

        return false;
    }

    private static bool TryDecodeBepInDependencyConstructorSignature(
        MetadataReader mr,
        EcmaTypeSigProvider sigProvider,
        EntityHandle ctorHandle,
        out bool hasVersionStringParam,
        out bool hasFlagsEnumParam)
    {
        hasVersionStringParam = false;
        hasFlagsEnumParam = false;
        try
        {
            MethodSignature<TypeSig> sig;
            if (ctorHandle.Kind == HandleKind.MemberReference)
            {
                sig = mr.GetMemberReference((MemberReferenceHandle)ctorHandle).DecodeMethodSignature(sigProvider, default);
            }
            else if (ctorHandle.Kind == HandleKind.MethodDefinition)
            {
                sig = mr.GetMethodDefinition((MethodDefinitionHandle)ctorHandle).DecodeSignature(sigProvider, default);
            }
            else
            {
                return false;
            }

            if (sig.ParameterTypes.Length == 0 ||
                !string.Equals(sig.ParameterTypes[0].FullName, "System.String", StringComparison.Ordinal))
            {
                return false;
            }

            hasVersionStringParam =
                sig.ParameterTypes.Length >= 2 &&
                string.Equals(sig.ParameterTypes[1].FullName, "System.String", StringComparison.Ordinal);
            hasFlagsEnumParam =
                sig.ParameterTypes.Length >= 2 &&
                sig.ParameterTypes[1].FullName.EndsWith("DependencyFlags", StringComparison.Ordinal);
            return true;
        }
        catch (BadImageFormatException)
        {
            return false;
        }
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
            var assemblyReferencesIl2Cpp = AssemblyReferencesIl2CppRuntime(mr);
            var localTypeMap = BuildLocalTypeInfoMap(mr, sigProvider, assemblyName);

            foreach (var typeHandle in mr.TypeDefinitions)
            {
                var typeDef = mr.GetTypeDefinition(typeHandle);
                var rawTypeName = MetadataNameHelper.GetTypeDefinitionFullName(mr, typeHandle);
                if (IsExcludedTaskExtensionsType(rawTypeName))
                {
                    continue;
                }

                var typeParamNames = ReadGenericParameterNames(mr, typeDef.GetGenericParameters());
                var typeGenericContext = new GenericSigContext(typeParamNames, []);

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

                // SPTIL003: Compiled-DLL [BepInDependency] SemVer range / legacy com.spt.*/com.aki.* GUID check
                // SPTIL030: Non-abstract generic managed subclass of Il2CppObjectBase
                // SPTIL032: Plain managed class implementing IIl2CppObjectBase without inheriting Il2CppObjectBase
                if (assemblyReferencesIl2Cpp)
                {
                    AnalyzeBepInDependencyAttributes(
                        mr,
                        sigProvider,
                        assemblyName,
                        fullPath,
                        typeDef,
                        rawTypeName,
                        diagnostics);

                    AnalyzeGenericManagedIl2CppSubclass(
                        assemblyName,
                        fullPath,
                        typeDef,
                        rawTypeName,
                        localTypeMap,
                        universe,
                        diagnostics);

                    AnalyzePlainClassImplementingIl2CppInterface(
                        assemblyName,
                        fullPath,
                        typeDef,
                        rawTypeName,
                        localTypeMap,
                        universe,
                        diagnostics);
                }

                // SPTIL027 (fields/auto-props): ConditionalWeakTable<TKey, TValue> keyed on Il2CppObjectBase / IIl2CppObjectBase
                var reportedCwtKeysOnType = assemblyReferencesIl2Cpp
                    ? AnalyzeConditionalWeakTableFields(
                        mr,
                        sigProvider,
                        assemblyName,
                        fullPath,
                        typeDef,
                        rawTypeName,
                        typeGenericContext,
                        localTypeMap,
                        universe,
                        diagnostics)
                    : null;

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
                    var instructions = IlInstructionReader.Decode(ilBytes.AsSpan());

                    // 1. SPTIL026: Managed T[] implicitly converted via op_Implicit into mutating-out-buffer IL2CPP APIs
                    AnalyzeOutBufferManagedArrayCalls(
                        mr,
                        sigProvider,
                        assemblyName,
                        fullPath,
                        sourceType,
                        sourceMember,
                        genericContext,
                        instructions,
                        diagnostics);

                    // 1b. SPTIL024: RegisterTypeOptions.Interfaces / Il2CppInterfaceCollection missing transitive base IL2CPP interfaces
                    if (universe is not null)
                    {
                        AnalyzeInterfaceRegistrationCalls(
                            mr,
                            sigProvider,
                            assemblyName,
                            fullPath,
                            sourceType,
                            sourceMember,
                            genericContext,
                            instructions,
                            universe,
                            diagnostics);
                    }

                    // 1c. SPTIL027 (newobj), SPTIL028 (Type[] reflection), SPTIL029 (IIl2CppObjectBase == / != / ReferenceEquals)
                    if (assemblyReferencesIl2Cpp)
                    {
                        AnalyzeConditionalWeakTableNewobjs(
                            mr,
                            sigProvider,
                            assemblyName,
                            fullPath,
                            sourceType,
                            sourceMember,
                            genericContext,
                            instructions,
                            localTypeMap,
                            universe,
                            reportedCwtKeysOnType,
                            diagnostics);

                        AnalyzeReflectionTypeArrayCalls(
                            mr,
                            sigProvider,
                            assemblyName,
                            fullPath,
                            sourceType,
                            sourceMember,
                            genericContext,
                            instructions,
                            localTypeMap,
                            universe,
                            diagnostics);

                        AnalyzeInterfaceReferenceEqualityCalls(
                            mr,
                            sigProvider,
                            assemblyName,
                            fullPath,
                            rawTypeName,
                            methodDef,
                            body,
                            sourceType,
                            sourceMember,
                            genericContext,
                            instructions,
                            localTypeMap,
                            universe,
                            diagnostics);

                        // 1d. Wave 4 parity: SPTIL031 (null/default ValueType setter & Harmony ref/out params), SPTIL033 (lock/Monitor), SPTIL034 (unfiltered GetConstructors)
                        AnalyzeNullValueTypeSetterCalls(
                            mr,
                            sigProvider,
                            assemblyName,
                            fullPath,
                            typeDef,
                            methodDef,
                            rawMethodName,
                            sourceType,
                            sourceMember,
                            genericContext,
                            instructions,
                            localTypeMap,
                            universe,
                            diagnostics);

                        AnalyzeManagedLockOnIl2CppCalls(
                            mr,
                            sigProvider,
                            assemblyName,
                            fullPath,
                            rawTypeName,
                            methodDef,
                            body,
                            sourceType,
                            sourceMember,
                            genericContext,
                            instructions,
                            localTypeMap,
                            universe,
                            diagnostics);

                        AnalyzeUnfilteredIl2CppConstructorLookups(
                            mr,
                            sigProvider,
                            assemblyName,
                            fullPath,
                            sourceType,
                            sourceMember,
                            genericContext,
                            instructions,
                            localTypeMap,
                            universe,
                            diagnostics);
                    }

                    // 2. SPTIL023: Bare await on Il2CppSystem.Threading.Tasks.Task / ConfiguredTaskAwaitable
                    if (!isAsyncStateMachine || IsExcludedTaskExtensionsType(sourceType))
                    {
                        continue;
                    }

                    var awaitedIl2CppKinds = CollectAwaitedIl2CppAwaiterKinds(
                        mr,
                        sigProvider,
                        assemblyName,
                        genericContext,
                        instructions);
                    if (awaitedIl2CppKinds.Count == 0)
                    {
                        continue;
                    }

                    Dictionary<(string TargetDisplay, bool IsConfigured, string? TargetAssembly), int>? hits = null;
                    for (var idx = 0; idx < instructions.Count; idx++)
                    {
                        var inst = instructions[idx];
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
                                out var isGeneric,
                                out var isConfigured))
                        {
                            continue;
                        }

                        if (!awaitedIl2CppKinds.Contains((isGeneric, isConfigured)) ||
                            IsImmediateSyncGetResultCall(mr, instructions, idx))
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
        out bool isGenericTask,
        out bool isConfiguredAwaitable)
    {
        targetTypeSig = default!;
        isGenericTask = false;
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

            return TryClassifyIl2CppAwaitableType(parentSig, out targetTypeSig, out isGenericTask, out isConfiguredAwaitable);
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
            return TryClassifyIl2CppAwaitableType(parentSig, out targetTypeSig, out isGenericTask, out isConfiguredAwaitable);
        }

        return false;
    }

    private static bool TryClassifyIl2CppAwaitableType(
        TypeSig typeSig,
        out TypeSig matchedSig,
        out bool isGenericTask,
        out bool isConfiguredAwaitable)
    {
        var fullName = typeSig.Kind == TypeSigKind.GenericInstantiation && typeSig.ElementType is not null
            ? typeSig.ElementType.FullName
            : typeSig.FullName;

        if (string.Equals(fullName, Il2CppTaskFullName, StringComparison.Ordinal))
        {
            matchedSig = typeSig;
            isGenericTask = false;
            isConfiguredAwaitable = false;
            return true;
        }

        if (string.Equals(fullName, Il2CppGenericTaskFullName, StringComparison.Ordinal))
        {
            matchedSig = typeSig;
            isGenericTask = true;
            isConfiguredAwaitable = false;
            return true;
        }

        if (string.Equals(fullName, Il2CppConfiguredAwaitableFullName, StringComparison.Ordinal))
        {
            matchedSig = typeSig;
            isGenericTask = false;
            isConfiguredAwaitable = true;
            return true;
        }

        if (string.Equals(fullName, Il2CppGenericConfiguredAwaitableFullName, StringComparison.Ordinal))
        {
            matchedSig = typeSig;
            isGenericTask = true;
            isConfiguredAwaitable = true;
            return true;
        }

        matchedSig = default!;
        isGenericTask = false;
        isConfiguredAwaitable = false;
        return false;
    }

    private static HashSet<(bool IsGeneric, bool IsConfigured)> CollectAwaitedIl2CppAwaiterKinds(
        MetadataReader mr,
        EcmaTypeSigProvider sigProvider,
        string currentAssemblyName,
        GenericSigContext genericContext,
        List<IlInstruction> instructions)
    {
        var result = new HashSet<(bool IsGeneric, bool IsConfigured)>();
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

            if (handle.Kind != HandleKind.MethodSpecification)
            {
                continue;
            }

            var methodSpec = mr.GetMethodSpecification((MethodSpecificationHandle)handle);
            var baseHandle = methodSpec.Method;
            string? name = baseHandle.Kind switch
            {
                HandleKind.MemberReference => mr.GetString(mr.GetMemberReference((MemberReferenceHandle)baseHandle).Name),
                HandleKind.MethodDefinition => mr.GetString(mr.GetMethodDefinition((MethodDefinitionHandle)baseHandle).Name),
                _ => null,
            };

            if (!string.Equals(name, "AwaitUnsafeOnCompleted", StringComparison.Ordinal) &&
                !string.Equals(name, "AwaitOnCompleted", StringComparison.Ordinal))
            {
                continue;
            }

            System.Collections.Immutable.ImmutableArray<TypeSig> typeArgs;
            try
            {
                typeArgs = methodSpec.DecodeSignature(sigProvider, genericContext);
            }
            catch (BadImageFormatException)
            {
                continue;
            }

            if (typeArgs.IsDefaultOrEmpty)
            {
                continue;
            }

            var awaiterSig = typeArgs[0];
            var awaiterFullName = GetUninstantiatedFullName(awaiterSig);
            if (string.Equals(awaiterFullName, Il2CppTaskAwaiterFullName, StringComparison.Ordinal))
            {
                result.Add((IsGeneric: false, IsConfigured: false));
            }
            else if (string.Equals(awaiterFullName, Il2CppGenericTaskAwaiterFullName, StringComparison.Ordinal))
            {
                result.Add((IsGeneric: true, IsConfigured: false));
            }
            else if (string.Equals(awaiterFullName, Il2CppConfiguredTaskAwaiterFullName, StringComparison.Ordinal))
            {
                result.Add((IsGeneric: false, IsConfigured: true));
            }
            else if (string.Equals(awaiterFullName, Il2CppGenericConfiguredTaskAwaiterFullName, StringComparison.Ordinal))
            {
                result.Add((IsGeneric: true, IsConfigured: true));
            }
        }

        return result;
    }

    private static bool IsImmediateSyncGetResultCall(
        MetadataReader mr,
        List<IlInstruction> instructions,
        int getAwaiterIndex)
    {
        var maxLookahead = Math.Min(instructions.Count, getAwaiterIndex + 6);
        for (var i = getAwaiterIndex + 1; i < maxLookahead; i++)
        {
            var op = instructions[i].OpCode;
            if (op == OpCodes.Nop ||
                op == OpCodes.Dup ||
                op == OpCodes.Stloc_0 || op == OpCodes.Stloc_1 || op == OpCodes.Stloc_2 || op == OpCodes.Stloc_3 ||
                op == OpCodes.Stloc_S || op == OpCodes.Stloc ||
                op == OpCodes.Ldloc_0 || op == OpCodes.Ldloc_1 || op == OpCodes.Ldloc_2 || op == OpCodes.Ldloc_3 ||
                op == OpCodes.Ldloc_S || op == OpCodes.Ldloc ||
                op == OpCodes.Ldloca_S || op == OpCodes.Ldloca)
            {
                continue;
            }

            if (op == OpCodes.Call || op == OpCodes.Callvirt)
            {
                var methodName = TryGetCallMethodName(mr, instructions[i].OperandToken);
                if (string.Equals(methodName, "GetResult", StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        return false;
    }

    private static string? TryGetCallMethodName(MetadataReader mr, int metadataToken)
    {
        EntityHandle handle;
        try
        {
            handle = MetadataTokens.EntityHandle(metadataToken);
        }
        catch (ArgumentException)
        {
            return null;
        }

        if (handle.Kind == HandleKind.MethodSpecification)
        {
            handle = mr.GetMethodSpecification((MethodSpecificationHandle)handle).Method;
        }

        return handle.Kind switch
        {
            HandleKind.MemberReference => mr.GetString(mr.GetMemberReference((MemberReferenceHandle)handle).Name),
            HandleKind.MethodDefinition => mr.GetString(mr.GetMethodDefinition((MethodDefinitionHandle)handle).Name),
            _ => null,
        };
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

    private sealed record ImplicitManagedArrayValue(
        string SourceArrayDisplay,
        string TargetIl2CppArrayDisplay);

    private static void AnalyzeOutBufferManagedArrayCalls(
        MetadataReader mr,
        EcmaTypeSigProvider sigProvider,
        string currentAssemblyName,
        string fullPath,
        string sourceType,
        string sourceMember,
        GenericSigContext genericContext,
        List<IlInstruction> instructions,
        List<DoctorDiagnostic> diagnostics)
    {
        // Fast path: skip methods that never call op_Implicit (eliminates work on >99% of methods).
        var hasPotentialImplicitOp = false;
        foreach (var inst in instructions)
        {
            if (inst.OpCode != OpCodes.Call && inst.OpCode != OpCodes.Callvirt)
            {
                continue;
            }

            if (IsOpImplicitCallToken(mr, inst.OperandToken))
            {
                hasPotentialImplicitOp = true;
                break;
            }
        }

        if (!hasPotentialImplicitOp)
        {
            return;
        }

        var stack = new List<ImplicitManagedArrayValue?>();
        var branchTargetStacks = new Dictionary<int, List<ImplicitManagedArrayValue?>>();
        var prevWasUnconditionalFlow = false;
        Dictionary<(string SourceArray, string TargetArray, string TargetType, string TargetMethod, string? TargetAssembly), int>? hits = null;

        foreach (var inst in instructions)
        {
            if (prevWasUnconditionalFlow)
            {
                stack.Clear();
                if (branchTargetStacks.TryGetValue(inst.Offset, out var restored))
                {
                    stack.AddRange(restored);
                }

                prevWasUnconditionalFlow = false;
            }
            else if (branchTargetStacks.TryGetValue(inst.Offset, out var incoming) &&
                     incoming.Count == stack.Count)
            {
                for (var i = 0; i < stack.Count; i++)
                {
                    stack[i] ??= incoming[i];
                }
            }

            var op = inst.OpCode;

            if (op == OpCodes.Dup)
            {
                var top = stack.Count > 0 ? stack[^1] : null;
                stack.Add(top);
                continue;
            }

            if (op == OpCodes.Call || op == OpCodes.Callvirt || op == OpCodes.Newobj)
            {
                if (!TryDecodeCallTarget(
                        mr,
                        sigProvider,
                        currentAssemblyName,
                        inst.OperandToken,
                        genericContext,
                        out var targetTypeSig,
                        out var targetMethodName,
                        out var methodSig))
                {
                    stack.Clear();
                    continue;
                }

                var paramCount = methodSig.ParameterTypes.Length;
                var hasThisArg = op != OpCodes.Newobj && methodSig.Header.IsInstance;
                var totalPop = paramCount + (hasThisArg ? 1 : 0);

                var poppedArgs = PopStackSlots(stack, totalPop);
                var firstParamIdx = hasThisArg ? 1 : 0;

                if (op != OpCodes.Newobj &&
                    TryMatchIl2CppArrayImplicitFromManagedArray(targetTypeSig, targetMethodName, methodSig, out var implicitVal))
                {
                    stack.Add(implicitVal);
                    continue;
                }

                if (op != OpCodes.Newobj &&
                    IsMutatingOutBufferMethod(targetTypeSig, targetMethodName, methodSig))
                {
                    for (var p = 0; p < paramCount; p++)
                    {
                        if (!IsIl2CppArrayParameterType(methodSig.ParameterTypes[p]))
                        {
                            continue;
                        }

                        var slotIdx = firstParamIdx + p;
                        if (slotIdx < poppedArgs.Length && poppedArgs[slotIdx] is { } tainted)
                        {
                            hits ??= new Dictionary<(string, string, string, string, string?), int>();
                            var key = (
                                tainted.SourceArrayDisplay,
                                tainted.TargetIl2CppArrayDisplay,
                                targetTypeSig.FullName,
                                targetMethodName,
                                targetTypeSig.AssemblyName);
                            hits[key] = hits.TryGetValue(key, out var existingCount) ? existingCount + 1 : 1;
                        }
                    }
                }

                if (op == OpCodes.Newobj || !string.Equals(methodSig.ReturnType.FullName, "System.Void", StringComparison.Ordinal))
                {
                    stack.Add(null);
                }

                continue;
            }

            if (op == OpCodes.Calli)
            {
                stack.Clear();
                continue;
            }

            var popCount = GetFixedPopCount(op.StackBehaviourPop);
            if (popCount < 0)
            {
                stack.Clear();
            }
            else if (popCount > 0)
            {
                PopStackSlots(stack, popCount);
            }

            var pushCount = GetFixedPushCount(op.StackBehaviourPush);
            for (var i = 0; i < pushCount; i++)
            {
                stack.Add(null);
            }

            if (op.OperandType is OperandType.ShortInlineBrTarget or OperandType.InlineBrTarget)
            {
                RecordBranchStack(branchTargetStacks, inst.OperandInt32, stack);
            }
            else if (op.OperandType == OperandType.InlineSwitch && inst.SwitchTargets is not null)
            {
                foreach (var target in inst.SwitchTargets)
                {
                    RecordBranchStack(branchTargetStacks, target, stack);
                }
            }

            if (op.FlowControl is FlowControl.Branch or FlowControl.Return or FlowControl.Throw)
            {
                prevWasUnconditionalFlow = true;
            }
        }

        if (hits is null)
        {
            return;
        }

        foreach (var ((sourceArr, targetArr, targetType, targetMethod, targetAssembly), count) in hits)
        {
            var siteSuffix = count > 1 ? $" ({count} sites in method)" : string.Empty;
            var shortTypeName = targetType.LastIndexOf('.') is var dotIdx and >= 0
                ? targetType[(dotIdx + 1)..]
                : targetType;

            diagnostics.Add(new DoctorDiagnostic(
                RuleId: RuleIds.Sptil026ManagedArrayOutBuffer,
                Severity: DiagnosticSeverity.Warning,
                Certainty: DiagnosticCertainty.ConfirmedTrap,
                Message: $"Passing managed '{sourceArr}' to '{shortTypeName}.{targetMethod}'{siteSuffix} implicitly allocates a throwaway '{targetArr}' with zero copy-back, leaving the managed array silently zero-filled; allocate and pass '{targetArr}' directly instead.",
                RecommendedFix: $"Allocate and pass '{targetArr}' directly instead of a managed '{sourceArr}' (or copy results out of the IL2CPP array after the call).",
                AssemblyName: currentAssemblyName,
                AssemblyPath: fullPath,
                SourceType: sourceType,
                SourceMember: sourceMember,
                TargetAssembly: targetAssembly,
                TargetType: targetType,
                TargetMember: targetMethod));
        }
    }

    private static bool IsOpImplicitCallToken(MetadataReader mr, int metadataToken)
    {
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

        string? name = handle.Kind switch
        {
            HandleKind.MemberReference => mr.GetString(mr.GetMemberReference((MemberReferenceHandle)handle).Name),
            HandleKind.MethodDefinition => mr.GetString(mr.GetMethodDefinition((MethodDefinitionHandle)handle).Name),
            _ => null,
        };

        return string.Equals(name, "op_Implicit", StringComparison.Ordinal);
    }

    private static bool TryDecodeCallTarget(
        MetadataReader mr,
        EcmaTypeSigProvider sigProvider,
        string currentAssemblyName,
        int metadataToken,
        GenericSigContext genericContext,
        out TypeSig declaringTypeSig,
        out string methodName,
        out MethodSignature<TypeSig> methodSignature) =>
        TryDecodeCallTarget(
            mr,
            sigProvider,
            currentAssemblyName,
            metadataToken,
            genericContext,
            out declaringTypeSig,
            out methodName,
            out methodSignature,
            out _);

    private static bool TryDecodeCallTarget(
        MetadataReader mr,
        EcmaTypeSigProvider sigProvider,
        string currentAssemblyName,
        int metadataToken,
        GenericSigContext genericContext,
        out TypeSig declaringTypeSig,
        out string methodName,
        out MethodSignature<TypeSig> methodSignature,
        out System.Collections.Immutable.ImmutableArray<TypeSig> methodSpecArgs)
    {
        declaringTypeSig = default!;
        methodName = string.Empty;
        methodSignature = default;
        methodSpecArgs = System.Collections.Immutable.ImmutableArray<TypeSig>.Empty;

        try
        {
            var handle = MetadataTokens.EntityHandle(metadataToken);
            if (handle.Kind == HandleKind.MethodSpecification)
            {
                var spec = mr.GetMethodSpecification((MethodSpecificationHandle)handle);
                methodSpecArgs = spec.DecodeSignature(sigProvider, genericContext);
                handle = spec.Method;
            }

            if (handle.Kind == HandleKind.MemberReference)
            {
                var memberRef = mr.GetMemberReference((MemberReferenceHandle)handle);
                if (memberRef.Parent.Kind is not (HandleKind.TypeReference or HandleKind.TypeSpecification or HandleKind.TypeDefinition))
                {
                    return false;
                }

                methodName = mr.GetString(memberRef.Name);
                declaringTypeSig = MetadataNameHelper.ResolveEntityToTypeSig(
                    mr,
                    sigProvider,
                    currentAssemblyName,
                    memberRef.Parent,
                    genericContext);
                methodSignature = memberRef.DecodeMethodSignature(sigProvider, genericContext);
                return true;
            }

            if (handle.Kind == HandleKind.MethodDefinition)
            {
                var methodDef = mr.GetMethodDefinition((MethodDefinitionHandle)handle);
                var declaringType = methodDef.GetDeclaringType();
                if (declaringType.IsNil)
                {
                    return false;
                }

                methodName = mr.GetString(methodDef.Name);
                declaringTypeSig = sigProvider.GetTypeFromDefinition(mr, declaringType, 0);
                methodSignature = methodDef.DecodeSignature(sigProvider, genericContext);
                return true;
            }
        }
        catch (Exception ex) when (ex is ArgumentException or BadImageFormatException)
        {
            return false;
        }

        return false;
    }

    private static bool TryMatchIl2CppArrayImplicitFromManagedArray(
        TypeSig declaringTypeSig,
        string methodName,
        MethodSignature<TypeSig> methodSignature,
        out ImplicitManagedArrayValue? result)
    {
        result = null;
        if (!string.Equals(methodName, "op_Implicit", StringComparison.Ordinal) ||
            methodSignature.ParameterTypes.Length != 1 ||
            methodSignature.ParameterTypes[0].Kind != TypeSigKind.Array)
        {
            return false;
        }

        var baseName = GetUninstantiatedFullName(declaringTypeSig);
        if (!string.Equals(baseName, Il2CppStructArrayFullName, StringComparison.Ordinal) &&
            !string.Equals(baseName, Il2CppReferenceArrayFullName, StringComparison.Ordinal) &&
            !string.Equals(baseName, Il2CppStringArrayFullName, StringComparison.Ordinal))
        {
            return false;
        }

        var substitutedParam = methodSignature.ParameterTypes[0].Substitute(declaringTypeSig.GenericArguments, null);
        result = new ImplicitManagedArrayValue(
            substitutedParam.ToDisplayString(),
            declaringTypeSig.ToDisplayString());
        return true;
    }

    private static bool IsMutatingOutBufferMethod(
        TypeSig declaringTypeSig,
        string methodName,
        MethodSignature<TypeSig> methodSignature)
    {
        if (methodName.Contains("NonAlloc", StringComparison.Ordinal))
        {
            return !HasMutableCollectionOutBufferParameter(methodSignature);
        }

        var baseName = GetUninstantiatedFullName(declaringTypeSig);
        return CuratedUnityOutBufferMethods.Contains((baseName, methodName));
    }

    private static bool HasMutableCollectionOutBufferParameter(MethodSignature<TypeSig> methodSignature)
    {
        foreach (var paramSig in methodSignature.ParameterTypes)
        {
            var baseName = GetUninstantiatedFullName(paramSig);
            if (baseName is
                "Il2CppSystem.Collections.Generic.List`1" or
                "Il2CppSystem.Collections.Generic.IList`1" or
                "Il2CppSystem.Collections.Generic.ICollection`1" or
                "Il2CppSystem.Collections.Generic.HashSet`1" or
                "Il2CppSystem.Collections.IList" or
                "System.Collections.Generic.List`1" or
                "System.Collections.Generic.IList`1" or
                "System.Collections.Generic.ICollection`1" or
                "System.Collections.Generic.HashSet`1" or
                "System.Collections.IList")
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsIl2CppArrayParameterType(TypeSig paramSig)
    {
        var baseName = GetUninstantiatedFullName(paramSig);
        return string.Equals(baseName, Il2CppStructArrayFullName, StringComparison.Ordinal) ||
               string.Equals(baseName, Il2CppReferenceArrayFullName, StringComparison.Ordinal) ||
               string.Equals(baseName, Il2CppStringArrayFullName, StringComparison.Ordinal) ||
               string.Equals(baseName, Il2CppArrayBaseFullName, StringComparison.Ordinal);
    }

    private static string GetUninstantiatedFullName(TypeSig typeSig) =>
        typeSig.Kind == TypeSigKind.GenericInstantiation && typeSig.ElementType is not null
            ? typeSig.ElementType.FullName
            : typeSig.FullName;

    private static ImplicitManagedArrayValue?[] PopStackSlots(List<ImplicitManagedArrayValue?> stack, int count)
    {
        if (count <= 0)
        {
            return [];
        }

        var popped = new ImplicitManagedArrayValue?[count];
        for (var i = count - 1; i >= 0; i--)
        {
            if (stack.Count > 0)
            {
                popped[i] = stack[^1];
                stack.RemoveAt(stack.Count - 1);
            }
        }

        return popped;
    }

    private static void RecordBranchStack(
        Dictionary<int, List<ImplicitManagedArrayValue?>> branchTargetStacks,
        int targetOffset,
        List<ImplicitManagedArrayValue?> stack)
    {
        if (!branchTargetStacks.TryGetValue(targetOffset, out var existing))
        {
            branchTargetStacks[targetOffset] = [.. stack];
            return;
        }

        if (existing.Count == stack.Count)
        {
            for (var i = 0; i < existing.Count; i++)
            {
                existing[i] ??= stack[i];
            }
        }
    }

    private static int GetFixedPopCount(StackBehaviour behaviour) =>
        behaviour switch
        {
            StackBehaviour.Pop0 => 0,
            StackBehaviour.Pop1 or StackBehaviour.Popi or StackBehaviour.Popref => 1,
            StackBehaviour.Pop1_pop1 or StackBehaviour.Popi_pop1 or StackBehaviour.Popi_popi or
            StackBehaviour.Popi_popi8 or StackBehaviour.Popi_popr4 or StackBehaviour.Popi_popr8 or
            StackBehaviour.Popref_pop1 or StackBehaviour.Popref_popi => 2,
            StackBehaviour.Popi_popi_popi or StackBehaviour.Popref_popi_popi or StackBehaviour.Popref_popi_popi8 or
            StackBehaviour.Popref_popi_popr4 or StackBehaviour.Popref_popi_popr8 or StackBehaviour.Popref_popi_popref or
            StackBehaviour.Popref_popi_pop1 => 3,
            _ => -1,
        };

    private static int GetFixedPushCount(StackBehaviour behaviour) =>
        behaviour switch
        {
            StackBehaviour.Push0 => 0,
            StackBehaviour.Push1 or StackBehaviour.Pushi or StackBehaviour.Pushi8 or
            StackBehaviour.Pushr4 or StackBehaviour.Pushr8 or StackBehaviour.Pushref => 1,
            _ => 0,
        };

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

    private abstract class InterfaceRegStackValue;

    private sealed class IntConstStackValue(int value) : InterfaceRegStackValue
    {
        public int Value { get; } = value;
    }

    private sealed class TypeSigStackValue(TypeSig typeSig) : InterfaceRegStackValue
    {
        public TypeSig TypeSig { get; } = typeSig;
    }

    private sealed class TypeArrayStackValue(int length) : InterfaceRegStackValue
    {
        public TypeSig?[] Elements { get; } = new TypeSig?[length];
        public bool IsComplete { get; set; } = true;
    }

    private sealed class InterfaceCollectionStackValue(List<TypeSig> elements, string surfaceLabel) : InterfaceRegStackValue
    {
        public List<TypeSig> Elements { get; } = elements;
        public string SurfaceLabel { get; } = surfaceLabel;
        public TypeSig? RegisteredTargetType { get; set; }
    }

    private sealed class RegisterOptionsStackValue : InterfaceRegStackValue
    {
        public InterfaceCollectionStackValue? Interfaces { get; set; }
    }

    private static void AnalyzeInterfaceRegistrationCalls(
        MetadataReader mr,
        EcmaTypeSigProvider sigProvider,
        string currentAssemblyName,
        string fullPath,
        string sourceType,
        string sourceMember,
        GenericSigContext genericContext,
        List<IlInstruction> instructions,
        InteropUniverse universe,
        List<DoctorDiagnostic> diagnostics)
    {
        // Fast path: skip methods that never construct or implicitly convert to Il2CppInterfaceCollection
        var referencesInterfaceCollection = false;
        foreach (var inst in instructions)
        {
            if (inst.OpCode != OpCodes.Call && inst.OpCode != OpCodes.Callvirt && inst.OpCode != OpCodes.Newobj)
            {
                continue;
            }

            if (TryDecodeCallTarget(
                    mr,
                    sigProvider,
                    currentAssemblyName,
                    inst.OperandToken,
                    genericContext,
                    out var targetTypeSig,
                    out _,
                    out _) &&
                string.Equals(GetUninstantiatedFullName(targetTypeSig), Il2CppInterfaceCollectionFullName, StringComparison.Ordinal))
            {
                referencesInterfaceCollection = true;
                break;
            }
        }

        if (!referencesInterfaceCollection)
        {
            return;
        }

        var stack = new List<InterfaceRegStackValue?>();
        var branchStacks = new Dictionary<int, List<InterfaceRegStackValue?>>();
        var locals = new Dictionary<int, InterfaceRegStackValue?>();
        var prevUnconditional = false;
        var createdCollections = new List<InterfaceCollectionStackValue>();

        foreach (var inst in instructions)
        {
            if (branchStacks.TryGetValue(inst.Offset, out var incomingStack))
            {
                if (prevUnconditional)
                {
                    stack = [.. incomingStack];
                }
                else if (stack.Count == incomingStack.Count)
                {
                    for (var i = 0; i < stack.Count; i++)
                    {
                        if (!AreInterfaceRegStackValuesCompatible(stack[i], incomingStack[i]))
                        {
                            stack[i] = null;
                        }
                    }
                }
                else
                {
                    stack = [.. incomingStack];
                }
            }
            else if (prevUnconditional)
            {
                stack.Clear();
            }

            prevUnconditional = false;
            var op = inst.OpCode;

            if (op == OpCodes.Dup)
            {
                stack.Add(stack.Count > 0 ? stack[^1] : null);
                continue;
            }

            if (TryGetLdcI4Constant(inst, out var intConst))
            {
                stack.Add(new IntConstStackValue(intConst));
                continue;
            }

            if (op == OpCodes.Ldtoken)
            {
                TypeSig? tokenType = null;
                try
                {
                    var tokenHandle = MetadataTokens.EntityHandle(inst.OperandToken);
                    if (tokenHandle.Kind is HandleKind.TypeDefinition or HandleKind.TypeReference or HandleKind.TypeSpecification)
                    {
                        tokenType = MetadataNameHelper.ResolveEntityToTypeSig(
                            mr,
                            sigProvider,
                            currentAssemblyName,
                            tokenHandle,
                            genericContext);
                    }
                }
                catch (Exception ex) when (ex is ArgumentException or BadImageFormatException)
                {
                    tokenType = null;
                }

                stack.Add(tokenType is not null ? new TypeSigStackValue(tokenType) : null);
                continue;
            }

            if (op == OpCodes.Newarr)
            {
                var poppedLen = PopGenericStackSlots(stack, 1);
                var isSystemTypeArray = false;
                try
                {
                    var elemHandle = MetadataTokens.EntityHandle(inst.OperandToken);
                    if (elemHandle.Kind is HandleKind.TypeDefinition or HandleKind.TypeReference or HandleKind.TypeSpecification)
                    {
                        var elemSig = MetadataNameHelper.ResolveEntityToTypeSig(
                            mr,
                            sigProvider,
                            currentAssemblyName,
                            elemHandle,
                            genericContext);
                        isSystemTypeArray = string.Equals(elemSig.FullName, "System.Type", StringComparison.Ordinal);
                    }
                }
                catch (Exception ex) when (ex is ArgumentException or BadImageFormatException)
                {
                    isSystemTypeArray = false;
                }

                stack.Add(isSystemTypeArray && poppedLen[0] is IntConstStackValue { Value: >= 0 and <= 64 } lenVal
                    ? new TypeArrayStackValue(lenVal.Value)
                    : null);
                continue;
            }

            if (op == OpCodes.Stelem_Ref || op == OpCodes.Stelem)
            {
                var popped = PopGenericStackSlots(stack, 3);
                if (popped[0] is TypeArrayStackValue arrVal)
                {
                    if (popped[1] is IntConstStackValue { Value: var idx } && (uint)idx < (uint)arrVal.Elements.Length)
                    {
                        if (popped[2] is TypeSigStackValue typeVal)
                        {
                            arrVal.Elements[idx] = typeVal.TypeSig;
                        }
                        else
                        {
                            arrVal.Elements[idx] = null;
                            arrVal.IsComplete = false;
                        }
                    }
                    else
                    {
                        Array.Clear(arrVal.Elements);
                        arrVal.IsComplete = false;
                    }
                }

                continue;
            }

            if (TryGetStoreLocalIndex(inst, out var stLocIdx))
            {
                var popped = PopGenericStackSlots(stack, 1);
                locals[stLocIdx] = popped[0];
                continue;
            }

            if (TryGetLoadLocalIndex(inst, out var ldLocIdx))
            {
                stack.Add(locals.TryGetValue(ldLocIdx, out var locVal) ? locVal : null);
                continue;
            }

            if (op == OpCodes.Call || op == OpCodes.Callvirt || op == OpCodes.Newobj)
            {
                if (!TryDecodeCallTarget(
                        mr,
                        sigProvider,
                        currentAssemblyName,
                        inst.OperandToken,
                        genericContext,
                        out var targetTypeSig,
                        out var targetMethodName,
                        out var methodSig))
                {
                    stack.Clear();
                    continue;
                }

                var paramCount = methodSig.ParameterTypes.Length;
                var hasThisArg = op != OpCodes.Newobj && methodSig.Header.IsInstance;
                var poppedArgs = PopGenericStackSlots(stack, paramCount + (hasThisArg ? 1 : 0));
                var firstParamIdx = hasThisArg ? 1 : 0;
                var targetFullName = GetUninstantiatedFullName(targetTypeSig);

                // Type.GetTypeFromHandle(RuntimeTypeHandle) preserves TypeSigStackValue
                if (op != OpCodes.Newobj &&
                    string.Equals(targetFullName, "System.Type", StringComparison.Ordinal) &&
                    string.Equals(targetMethodName, "GetTypeFromHandle", StringComparison.Ordinal) &&
                    paramCount == 1)
                {
                    stack.Add(poppedArgs[firstParamIdx] as TypeSigStackValue);
                    continue;
                }

                // new Il2CppInterfaceCollection(Type[]/IEnumerable<Type>) or implicit Type[] -> Il2CppInterfaceCollection
                if (string.Equals(targetFullName, Il2CppInterfaceCollectionFullName, StringComparison.Ordinal) &&
                    ((op == OpCodes.Newobj && string.Equals(targetMethodName, ".ctor", StringComparison.Ordinal)) ||
                     (op != OpCodes.Newobj && string.Equals(targetMethodName, "op_Implicit", StringComparison.Ordinal))) &&
                    paramCount == 1)
                {
                    InterfaceCollectionStackValue? collVal = null;
                    if (poppedArgs[firstParamIdx] is TypeArrayStackValue { IsComplete: true, Elements.Length: > 0 } arr &&
                        arr.Elements.All(static e => e is not null))
                    {
                        var label = op == OpCodes.Newobj ? "Il2CppInterfaceCollection" : "RegisterTypeOptions.Interfaces";
                        var nonNullElements = new List<TypeSig>(arr.Elements.Length);
                        foreach (var elem in arr.Elements)
                        {
                            nonNullElements.Add(elem!);
                        }

                        collVal = new InterfaceCollectionStackValue(nonNullElements, label);
                        createdCollections.Add(collVal);
                    }

                    stack.Add(collVal);
                    continue;
                }

                // new RegisterTypeOptions()
                if (op == OpCodes.Newobj &&
                    string.Equals(targetFullName, RegisterTypeOptionsFullName, StringComparison.Ordinal) &&
                    string.Equals(targetMethodName, ".ctor", StringComparison.Ordinal))
                {
                    stack.Add(new RegisterOptionsStackValue());
                    continue;
                }

                // RegisterTypeOptions.set_Interfaces(Il2CppInterfaceCollection)
                if (op != OpCodes.Newobj &&
                    hasThisArg &&
                    string.Equals(targetFullName, RegisterTypeOptionsFullName, StringComparison.Ordinal) &&
                    string.Equals(targetMethodName, "set_Interfaces", StringComparison.Ordinal) &&
                    paramCount == 1)
                {
                    if (poppedArgs[0] is RegisterOptionsStackValue opts &&
                        poppedArgs[firstParamIdx] is InterfaceCollectionStackValue coll)
                    {
                        opts.Interfaces = coll;
                    }

                    continue;
                }

                // ClassInjector.RegisterTypeInIl2Cpp<T>(options) or ClassInjector.RegisterTypeInIl2Cpp(typeof(T), options)
                if (op != OpCodes.Newobj &&
                    string.Equals(targetFullName, ClassInjectorFullName, StringComparison.Ordinal) &&
                    string.Equals(targetMethodName, "RegisterTypeInIl2Cpp", StringComparison.Ordinal))
                {
                    TypeSig? registeredType = TryDecodeFirstMethodSpecTypeArg(mr, sigProvider, genericContext, inst.OperandToken);
                    if (registeredType is null && paramCount >= 1 && poppedArgs[firstParamIdx] is TypeSigStackValue typeofArg)
                    {
                        registeredType = typeofArg.TypeSig;
                    }

                    if (registeredType is not null)
                    {
                        for (var p = 0; p < paramCount; p++)
                        {
                            if (poppedArgs[firstParamIdx + p] is RegisterOptionsStackValue { Interfaces: { } coll })
                            {
                                coll.RegisteredTargetType = registeredType;
                            }
                        }
                    }
                }

                if (op == OpCodes.Newobj || !string.Equals(methodSig.ReturnType.FullName, "System.Void", StringComparison.Ordinal))
                {
                    stack.Add(null);
                }

                continue;
            }

            if (op == OpCodes.Calli)
            {
                stack.Clear();
                continue;
            }

            var popCount = GetFixedPopCount(op.StackBehaviourPop);
            if (popCount < 0)
            {
                stack.Clear();
            }
            else if (popCount > 0)
            {
                PopGenericStackSlots(stack, popCount);
            }

            var pushCount = GetFixedPushCount(op.StackBehaviourPush);
            for (var i = 0; i < pushCount; i++)
            {
                stack.Add(null);
            }

            if (op == OpCodes.Leave || op == OpCodes.Leave_S)
            {
                stack.Clear();
            }

            if (op.OperandType is OperandType.ShortInlineBrTarget or OperandType.InlineBrTarget)
            {
                RecordInterfaceRegBranchStack(branchStacks, inst.OperandInt32, stack);
            }
            else if (op.OperandType == OperandType.InlineSwitch && inst.SwitchTargets is not null)
            {
                foreach (var target in inst.SwitchTargets)
                {
                    RecordInterfaceRegBranchStack(branchStacks, target, stack);
                }
            }

            if (op.FlowControl is FlowControl.Branch or FlowControl.Return or FlowControl.Throw)
            {
                prevUnconditional = true;
            }
        }

        if (createdCollections.Count == 0)
        {
            return;
        }

        var emittedKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var coll in createdCollections)
        {
            var listed = coll.Elements
                .Select(static sig => (AssemblyHint: sig.AssemblyName, FullName: GetUninstantiatedFullName(sig)))
                .Where(static x => !string.IsNullOrWhiteSpace(x.FullName))
                .ToList();
            if (listed.Count == 0)
            {
                continue;
            }

            var inheritedNames = new HashSet<string>(StringComparer.Ordinal);
            if (coll.RegisteredTargetType is { } targetSig)
            {
                CollectRegisteredTypeBaseInterfaces(mr, sigProvider, currentAssemblyName, targetSig, universe, inheritedNames);
            }

            var missing = FindMissingTransitiveIl2CppInterfaces(listed, inheritedNames, universe);
            if (missing.Count == 0)
            {
                continue;
            }

            var targetList = string.Join(", ", missing);
            if (!emittedKeys.Add($"{coll.SurfaceLabel}|{targetList}"))
            {
                continue;
            }

            var missingFormatted = string.Join(", ", missing.Select(static m => $"'{m}'"));
            diagnostics.Add(new DoctorDiagnostic(
                RuleId: RuleIds.Sptil024IncompleteIl2CppInterfaceRegistration,
                Severity: DiagnosticSeverity.Warning,
                Certainty: DiagnosticCertainty.ConfirmedTrap,
                Message: $"Explicit {coll.SurfaceLabel} list in '{sourceType}.{sourceMember}' omits transitive base IL2CPP interface(s) {missingFormatted}; Il2CppInterfaceCollection does not expand base interfaces automatically, which breaks native interface queries (such as Unity ExecuteEvents).",
                RecommendedFix: "Add the missing transitive base IL2CPP interface(s) to RegisterTypeOptions.Interfaces / Il2CppInterfaceCollection, or omit explicit Interfaces so ClassInjector.RegisterTypeInIl2Cpp<T>() discovers them automatically.",
                AssemblyName: currentAssemblyName,
                AssemblyPath: fullPath,
                SourceType: sourceType,
                SourceMember: sourceMember,
                TargetAssembly: null,
                TargetType: targetList,
                TargetMember: null));
        }
    }

    private static void CollectRegisteredTypeBaseInterfaces(
        MetadataReader mr,
        EcmaTypeSigProvider sigProvider,
        string currentAssemblyName,
        TypeSig targetTypeSig,
        InteropUniverse universe,
        HashSet<string> inheritedNames)
    {
        var targetFullName = GetUninstantiatedFullName(targetTypeSig);

        // First try resolving the target class inside the scanned mod assembly to read its BaseType
        foreach (var tdHandle in mr.TypeDefinitions)
        {
            var tdFullName = MetadataNameHelper.GetTypeDefinitionFullName(mr, tdHandle);
            if (!string.Equals(tdFullName, targetFullName, StringComparison.Ordinal))
            {
                continue;
            }

            var td = mr.GetTypeDefinition(tdHandle);
            if (!td.BaseType.IsNil)
            {
                try
                {
                    var baseSig = MetadataNameHelper.ResolveEntityToTypeSig(mr, sigProvider, currentAssemblyName, td.BaseType);
                    CollectTransitiveInterfaces(baseSig.AssemblyName, GetUninstantiatedFullName(baseSig), universe, inheritedNames, requireRootInteropTier: false);
                }
                catch (BadImageFormatException)
                {
                    // Ignore unresolvable base types.
                }
            }

            return;
        }

        // Fallback: resolve target in InteropUniverse and walk its BaseType
        var resolvedTarget = universe.ResolveType(targetTypeSig.AssemblyName, targetFullName, out _);
        if (resolvedTarget?.BaseType is { } baseType && !string.IsNullOrEmpty(baseType.FullName))
        {
            CollectTransitiveInterfaces(baseType.AssemblyName, GetUninstantiatedFullName(baseType), universe, inheritedNames, requireRootInteropTier: false);
        }
    }

    private static TypeSig? TryDecodeFirstMethodSpecTypeArg(
        MetadataReader mr,
        EcmaTypeSigProvider sigProvider,
        GenericSigContext genericContext,
        int metadataToken)
    {
        try
        {
            var handle = MetadataTokens.EntityHandle(metadataToken);
            if (handle.Kind != HandleKind.MethodSpecification)
            {
                return null;
            }

            var spec = mr.GetMethodSpecification((MethodSpecificationHandle)handle);
            var typeArgs = spec.DecodeSignature(sigProvider, genericContext);
            return typeArgs.IsDefaultOrEmpty ? null : typeArgs[0];
        }
        catch (Exception ex) when (ex is ArgumentException or BadImageFormatException)
        {
            return null;
        }
    }

    private static bool AreInterfaceRegStackValuesCompatible(InterfaceRegStackValue? left, InterfaceRegStackValue? right)
    {
        if (ReferenceEquals(left, right))
        {
            return true;
        }

        if (left is IntConstStackValue li && right is IntConstStackValue ri)
        {
            return li.Value == ri.Value;
        }

        if (left is TypeSigStackValue lt && right is TypeSigStackValue rt)
        {
            return Equals(lt.TypeSig, rt.TypeSig);
        }

        return false;
    }

    private static void RecordInterfaceRegBranchStack(
        Dictionary<int, List<InterfaceRegStackValue?>> branchStacks,
        int targetOffset,
        List<InterfaceRegStackValue?> stack)
    {
        if (!branchStacks.TryGetValue(targetOffset, out var existing))
        {
            branchStacks[targetOffset] = [.. stack];
            return;
        }

        if (existing.Count == stack.Count)
        {
            for (var i = 0; i < existing.Count; i++)
            {
                if (!AreInterfaceRegStackValuesCompatible(existing[i], stack[i]))
                {
                    existing[i] = null;
                }
            }
        }
    }

    private static bool TryGetLdcI4Constant(IlInstruction inst, out int value)
    {
        var op = inst.OpCode;
        if (op == OpCodes.Ldc_I4_M1) { value = -1; return true; }
        if (op == OpCodes.Ldc_I4_0) { value = 0; return true; }
        if (op == OpCodes.Ldc_I4_1) { value = 1; return true; }
        if (op == OpCodes.Ldc_I4_2) { value = 2; return true; }
        if (op == OpCodes.Ldc_I4_3) { value = 3; return true; }
        if (op == OpCodes.Ldc_I4_4) { value = 4; return true; }
        if (op == OpCodes.Ldc_I4_5) { value = 5; return true; }
        if (op == OpCodes.Ldc_I4_6) { value = 6; return true; }
        if (op == OpCodes.Ldc_I4_7) { value = 7; return true; }
        if (op == OpCodes.Ldc_I4_8) { value = 8; return true; }
        if (op == OpCodes.Ldc_I4_S || op == OpCodes.Ldc_I4) { value = inst.OperandInt32; return true; }
        value = 0;
        return false;
    }

    private static InterfaceRegStackValue?[] PopGenericStackSlots(List<InterfaceRegStackValue?> stack, int count)
    {
        if (count <= 0)
        {
            return [];
        }

        var popped = new InterfaceRegStackValue?[count];
        for (var i = count - 1; i >= 0; i--)
        {
            if (stack.Count > 0)
            {
                popped[i] = stack[^1];
                stack.RemoveAt(stack.Count - 1);
            }
        }

        return popped;
    }

    private static bool TryGetStoreLocalIndex(IlInstruction inst, out int localIndex)
    {
        var op = inst.OpCode;
        if (op == OpCodes.Stloc_0) { localIndex = 0; return true; }
        if (op == OpCodes.Stloc_1) { localIndex = 1; return true; }
        if (op == OpCodes.Stloc_2) { localIndex = 2; return true; }
        if (op == OpCodes.Stloc_3) { localIndex = 3; return true; }
        if (op == OpCodes.Stloc_S || op == OpCodes.Stloc) { localIndex = inst.OperandInt32; return true; }
        localIndex = -1;
        return false;
    }

    private static bool TryGetLoadLocalIndex(IlInstruction inst, out int localIndex)
    {
        var op = inst.OpCode;
        if (op == OpCodes.Ldloc_0) { localIndex = 0; return true; }
        if (op == OpCodes.Ldloc_1) { localIndex = 1; return true; }
        if (op == OpCodes.Ldloc_2) { localIndex = 2; return true; }
        if (op == OpCodes.Ldloc_3) { localIndex = 3; return true; }
        if (op == OpCodes.Ldloc_S || op == OpCodes.Ldloc) { localIndex = inst.OperandInt32; return true; }
        localIndex = -1;
        return false;
    }

    private static SortedSet<string> FindMissingTransitiveIl2CppInterfaces(
        List<(string? AssemblyHint, string FullName)> listed,
        HashSet<string> inheritedNames,
        InteropUniverse universe)
    {
        var explicitNames = new HashSet<string>(listed.Select(static x => x.FullName), StringComparer.Ordinal);
        var missing = new SortedSet<string>(StringComparer.Ordinal);

        foreach (var (asmHint, ifaceName) in listed)
        {
            var bases = new HashSet<string>(StringComparer.Ordinal);
            CollectTransitiveInterfaces(asmHint, ifaceName, universe, bases, requireRootInteropTier: true);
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

        return missing;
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

            var inheritedNames = new HashSet<string>(StringComparer.Ordinal);
            if (!typeDef.BaseType.IsNil)
            {
                try
                {
                    var baseSig = MetadataNameHelper.ResolveEntityToTypeSig(mr, sigProvider, assemblyName, typeDef.BaseType);
                    CollectTransitiveInterfaces(baseSig.AssemblyName, GetUninstantiatedFullName(baseSig), universe, inheritedNames, requireRootInteropTier: false);
                }
                catch (BadImageFormatException)
                {
                    // Ignore unresolvable base types.
                }
            }

            var missing = FindMissingTransitiveIl2CppInterfaces(listed, inheritedNames, universe);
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

    internal static bool TryParseSerializedTypeName(
        string raw,
        out (string? AssemblyHint, string FullName) parsed)
    {
        parsed = default;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        // Split on the first top-level comma outside generic argument brackets `[[...],[...]]`.
        var topLevelComma = -1;
        var bracketDepth = 0;
        var escaped = false;
        for (var i = 0; i < raw.Length; i++)
        {
            var ch = raw[i];
            if (escaped)
            {
                escaped = false;
                continue;
            }

            if (ch == '\\')
            {
                escaped = true;
                continue;
            }

            if (ch == '[')
            {
                bracketDepth++;
            }
            else if (ch == ']' && bracketDepth > 0)
            {
                bracketDepth--;
            }
            else if (ch == ',' && bracketDepth == 0)
            {
                topLevelComma = i;
                break;
            }
        }

        var rawTypePart = (topLevelComma < 0 ? raw : raw[..topLevelComma]).Trim();
        var genericArgsIdx = rawTypePart.IndexOf("[[", StringComparison.Ordinal);
        var fullName = (genericArgsIdx > 0 ? rawTypePart[..genericArgsIdx] : rawTypePart).Trim();

        string? asmName = null;
        if (topLevelComma >= 0)
        {
            var rest = raw[(topLevelComma + 1)..].Trim();
            var nextComma = rest.IndexOf(',', StringComparison.Ordinal);
            var candidateAsm = (nextComma >= 0 ? rest[..nextComma] : rest).Trim();
            if (!string.IsNullOrEmpty(candidateAsm))
            {
                asmName = candidateAsm;
            }
        }

        parsed = (asmName, fullName);
        return !string.IsNullOrEmpty(fullName);
    }

    private static void CollectTransitiveInterfaces(
        string? assemblyHint,
        string typeFullName,
        InteropUniverse universe,
        HashSet<string> collected,
        bool requireRootInteropTier)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<(string? AssemblyHint, string FullName, bool IsRoot)>();
        queue.Enqueue((assemblyHint, typeFullName, true));

        while (queue.Count > 0)
        {
            var (hint, currentName, isRoot) = queue.Dequeue();
            if (!visited.Add(currentName))
            {
                continue;
            }

            var resolved = universe.ResolveType(hint, currentName, out var defAsm);
            if (resolved is null)
            {
                continue;
            }

            if (isRoot && requireRootInteropTier &&
                (!resolved.IsInterface ||
                 defAsm is null ||
                 universe.GetAssemblyTier(defAsm.ShortAssemblyName) != AssemblyOriginTier.Interop))
            {
                continue;
            }

            if (resolved.BaseType is not null && !string.IsNullOrEmpty(resolved.BaseType.FullName))
            {
                queue.Enqueue((resolved.BaseType.AssemblyName, GetUninstantiatedFullName(resolved.BaseType), false));
            }

            foreach (var iface in resolved.Interfaces)
            {
                var ifaceFullName = GetUninstantiatedFullName(iface);
                if (string.IsNullOrEmpty(ifaceFullName))
                {
                    continue;
                }

                // Only include interfaces defined in Interop-tier assemblies (excludes pure CLR and managed mod/plugin interfaces)
                var resolvedIface = universe.ResolveType(iface.AssemblyName, ifaceFullName, out var ifaceDefAsm);
                if (resolvedIface is not null &&
                    resolvedIface.IsInterface &&
                    ifaceDefAsm is not null &&
                    universe.GetAssemblyTier(ifaceDefAsm.ShortAssemblyName) == AssemblyOriginTier.Interop)
                {
                    collected.Add(ifaceFullName);
                    queue.Enqueue((iface.AssemblyName, ifaceFullName, false));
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
