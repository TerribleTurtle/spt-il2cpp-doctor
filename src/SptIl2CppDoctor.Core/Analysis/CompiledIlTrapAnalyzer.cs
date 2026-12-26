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

                    // 2. SPTIL023: Bare await on Il2CppSystem.Threading.Tasks.Task / ConfiguredTaskAwaitable
                    if (!isAsyncStateMachine || IsExcludedTaskExtensionsType(sourceType))
                    {
                        continue;
                    }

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
        out MethodSignature<TypeSig> methodSignature)
    {
        declaringTypeSig = default!;
        methodName = string.Empty;
        methodSignature = default;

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

        try
        {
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
        catch (BadImageFormatException)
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
