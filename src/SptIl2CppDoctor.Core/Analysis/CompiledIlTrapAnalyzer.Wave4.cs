using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using SptIl2CppDoctor.Core.Metadata;
using SptIl2CppDoctor.Core.Models;

namespace SptIl2CppDoctor.Core.Analysis;

public static partial class CompiledIlTrapAnalyzer
{
    private const string Il2CppValueTypeFullName = "Il2CppSystem.ValueType";
    private const string Il2CppEnumFullName = "Il2CppSystem.Enum";

    private static readonly HashSet<string> MonitorSyncMethodNames = new(StringComparer.Ordinal)
    {
        "Enter",
        "TryEnter",
        "Exit",
        "IsEntered",
        "Wait",
        "Pulse",
        "PulseAll",
    };

    private static readonly HashSet<string> UnfilteredConstructorLinqNames = new(StringComparer.Ordinal)
    {
        "First",
        "FirstOrDefault",
        "Single",
        "SingleOrDefault",
    };

    // =========================================================================
    // SPTIL032: Plain managed class implementing IIl2CppObjectBase without inheriting Il2CppObjectBase
    // =========================================================================

    private static void AnalyzePlainClassImplementingIl2CppInterface(
        string assemblyName,
        string fullPath,
        TypeDefinition typeDef,
        string rawTypeName,
        Dictionary<string, LocalTypeInfo> localTypeMap,
        InteropUniverse? universe,
        List<DoctorDiagnostic> diagnostics)
    {
        if ((typeDef.Attributes & TypeAttributes.ClassSemanticsMask) == TypeAttributes.Interface ||
            rawTypeName.Contains('<', StringComparison.Ordinal))
        {
            return;
        }

        if (!localTypeMap.TryGetValue(rawTypeName, out var info) ||
            info.IsInterface ||
            info.IsValueType ||
            info.IsGeneratedWrapper)
        {
            return;
        }

        // Static classes are abstract + sealed with no base other than System.Object and no interfaces
        if ((typeDef.Attributes & (TypeAttributes.Abstract | TypeAttributes.Sealed)) ==
            (TypeAttributes.Abstract | TypeAttributes.Sealed))
        {
            return;
        }

        if (info.BaseType is not null &&
            InheritsFromIl2CppObjectBase(info.BaseType, localTypeMap, universe, depth: 0))
        {
            return;
        }

        var matchedIface = FindImplementedIl2CppInterface(info, localTypeMap, universe);
        if (matchedIface is null)
        {
            return;
        }

        diagnostics.Add(new DoctorDiagnostic(
            RuleId: RuleIds.Sptil032PlainClassImplementsIl2CppInterface,
            Severity: DiagnosticSeverity.Error,
            Certainty: DiagnosticCertainty.ConfirmedTrap,
            Message: $"Plain managed class '{rawTypeName}' implements IL2CPP interface '{matchedIface}' without inheriting 'Il2CppObjectBase'; passing it to IL2CPP throws InvalidCastException in IL2CPP.InterfaceToObjectBase.",
            RecommendedFix: "Inherit Il2CppSystem.Object (or another Il2CppObjectBase class, or use [GameClass]) and register the interface with ClassInjector.",
            AssemblyName: assemblyName,
            AssemblyPath: fullPath,
            SourceType: rawTypeName,
            SourceMember: null,
            TargetAssembly: null,
            TargetType: matchedIface,
            TargetMember: null));
    }

    private static string? FindImplementedIl2CppInterface(
        LocalTypeInfo startInfo,
        Dictionary<string, LocalTypeInfo> localTypeMap,
        InteropUniverse? universe)
    {
        foreach (var iface in startInfo.Interfaces)
        {
            if (IsIl2CppInterfaceSig(iface, localTypeMap, universe, depth: 0))
            {
                return iface.ToDisplayString();
            }
        }

        var visited = new HashSet<string>(StringComparer.Ordinal);
        var curBase = startInfo.BaseType;
        var depth = 0;
        while (curBase is not null && depth++ < 16)
        {
            var baseName = GetUninstantiatedFullName(curBase);
            if (string.IsNullOrWhiteSpace(baseName) ||
                string.Equals(baseName, "System.Object", StringComparison.Ordinal) ||
                !visited.Add(baseName))
            {
                break;
            }

            if (localTypeMap.TryGetValue(baseName, out var localBase))
            {
                foreach (var iface in localBase.Interfaces)
                {
                    if (IsIl2CppInterfaceSig(iface, localTypeMap, universe, depth: 0))
                    {
                        return iface.ToDisplayString();
                    }
                }

                curBase = localBase.BaseType;
                continue;
            }

            var resolvedBase = universe?.ResolveType(curBase.AssemblyName, baseName, out _);
            if (resolvedBase is null)
            {
                break;
            }

            foreach (var iface in resolvedBase.Interfaces)
            {
                if (IsIl2CppInterfaceSig(iface, localTypeMap, universe, depth: 0))
                {
                    return iface.ToDisplayString();
                }
            }

            curBase = resolvedBase.BaseType;
        }

        return null;
    }

    // =========================================================================
    // SPTIL031: null/default assigned to instance [FieldAccessor], Il2CppReferenceArray<T>, or Harmony ref/out ValueType param
    // =========================================================================

    private static void AnalyzeNullValueTypeSetterCalls(
        MetadataReader mr,
        EcmaTypeSigProvider sigProvider,
        string assemblyName,
        string fullPath,
        TypeDefinition typeDef,
        MethodDefinition methodDef,
        string rawMethodName,
        string sourceType,
        string sourceMember,
        GenericSigContext genericContext,
        List<IlInstruction> instructions,
        Dictionary<string, LocalTypeInfo> localTypeMap,
        InteropUniverse? universe,
        List<DoctorDiagnostic> diagnostics)
    {
        HashSet<string>? emittedKeys = null;
        var hasStindRef = false;
        for (var i = 0; i < instructions.Count; i++)
        {
            var inst = instructions[i];
            if (inst.OpCode == OpCodes.Stind_Ref)
            {
                hasStindRef = true;
                continue;
            }

            if (i == 0 || (inst.OpCode != OpCodes.Call && inst.OpCode != OpCodes.Callvirt))
            {
                continue;
            }

            if (instructions[i - 1].OpCode != OpCodes.Ldnull)
            {
                continue;
            }

            if (!TryDecodeCallTarget(
                    mr,
                    sigProvider,
                    assemblyName,
                    inst.OperandToken,
                    genericContext,
                    out var targetTypeSig,
                    out var targetMethodName,
                    out var methodSig))
            {
                continue;
            }

            if (!methodSig.Header.IsInstance)
            {
                continue;
            }

            var targetTypeFullName = GetUninstantiatedFullName(targetTypeSig);

            // Case 1: Il2CppReferenceArray<T>.set_Item(int, T) / Il2CppArrayBase<T>.set_Item(int, T)
            if (string.Equals(targetMethodName, "set_Item", StringComparison.Ordinal) &&
                methodSig.ParameterTypes.Length == 2 &&
                targetTypeFullName is Il2CppReferenceArrayFullName or Il2CppArrayBaseFullName &&
                targetTypeSig.GenericArguments is { Count: 1 } arrArgs &&
                IsIl2CppBoxedValueTypeSig(arrArgs[0], localTypeMap, universe))
            {
                var elemDisplay = arrArgs[0].ToDisplayString();
                var key = $"arr:{targetTypeFullName}:{elemDisplay}";
                emittedKeys ??= new HashSet<string>(StringComparer.Ordinal);
                if (!emittedKeys.Add(key))
                {
                    continue;
                }

                diagnostics.Add(new DoctorDiagnostic(
                    RuleId: RuleIds.Sptil031NullValueTypeSetter,
                    Severity: DiagnosticSeverity.Error,
                    Certainty: DiagnosticCertainty.ConfirmedTrap,
                    Message: $"Assigning null/default to '{targetTypeSig.ToDisplayString()}[...]' in '{sourceType}.{sourceMember}' throws NullReferenceException at runtime because Il2CppReferenceArray<T>.StoreValue rejects IntPtr.Zero for Il2CppSystem.ValueType elements.",
                    RecommendedFix: $"Assign 'new {elemDisplay}()' instead of null or default.",
                    AssemblyName: assemblyName,
                    AssemblyPath: fullPath,
                    SourceType: sourceType,
                    SourceMember: sourceMember,
                    TargetAssembly: targetTypeSig.AssemblyName,
                    TargetType: targetTypeSig.ToDisplayString(),
                    TargetMember: "set_Item"));
                continue;
            }

            // Case 2: Instance [FieldAccessor] / NativeFieldInfoPtr_* / NativeFieldOffset_* setter on Il2CppObjectBase
            if (!targetMethodName.StartsWith("set_", StringComparison.Ordinal) ||
                methodSig.ParameterTypes.Length != 1)
            {
                continue;
            }

            var valueTypeSig = methodSig.ParameterTypes[0].Substitute(targetTypeSig.GenericArguments, null);
            if (!IsIl2CppBoxedValueTypeSig(valueTypeSig, localTypeMap, universe))
            {
                continue;
            }

            var propName = targetMethodName[4..];
            if (!IsGeneratedFieldAccessorSetterInUniverse(targetTypeSig, targetMethodName, propName, universe))
            {
                continue;
            }

            var valDisplay = valueTypeSig.ToDisplayString();
            var fieldKey = $"field:{targetTypeFullName}.{propName}";
            emittedKeys ??= new HashSet<string>(StringComparer.Ordinal);
            if (!emittedKeys.Add(fieldKey))
            {
                continue;
            }

            diagnostics.Add(new DoctorDiagnostic(
                RuleId: RuleIds.Sptil031NullValueTypeSetter,
                Severity: DiagnosticSeverity.Error,
                Certainty: DiagnosticCertainty.ConfirmedTrap,
                Message: $"Assigning null/default to IL2CPP field accessor '{targetTypeFullName}.{propName}' (type '{valDisplay}') in '{sourceType}.{sourceMember}' throws NullReferenceException at runtime because instance Il2CppSystem.ValueType field setters unbox via Il2CppObjectBaseToPtrNotNull.",
                RecommendedFix: $"Assign 'new {valDisplay}()' instead of null or default.",
                AssemblyName: assemblyName,
                AssemblyPath: fullPath,
                SourceType: sourceType,
                SourceMember: sourceMember,
                TargetAssembly: targetTypeSig.AssemblyName,
                TargetType: targetTypeFullName,
                TargetMember: targetMethodName));
        }

        // Case 3: Active Harmony / ModulePatch handler assigning null/default to ref/out non-blittable Il2CppSystem.ValueType param or __result
        if (!hasStindRef || !IsActiveHarmonyOrModulePatchHandler(mr, typeDef, methodDef, rawMethodName))
        {
            return;
        }

        MethodSignature<TypeSig> handlerSig;
        try
        {
            handlerSig = methodDef.DecodeSignature(sigProvider, genericContext);
        }
        catch (BadImageFormatException)
        {
            return;
        }

        if (handlerSig.ParameterTypes.Length == 0)
        {
            return;
        }

        Dictionary<int, (string Name, ParameterAttributes Attributes)>? paramMeta = null;
        foreach (var paramHandle in methodDef.GetParameters())
        {
            var param = mr.GetParameter(paramHandle);
            if (param.SequenceNumber <= 0)
            {
                continue;
            }

            paramMeta ??= new Dictionary<int, (string Name, ParameterAttributes Attributes)>();
            paramMeta[param.SequenceNumber] = (mr.GetString(param.Name), param.Attributes);
        }

        var isInstance = handlerSig.Header.IsInstance;
        for (var i = 2; i < instructions.Count; i++)
        {
            if (instructions[i].OpCode != OpCodes.Stind_Ref ||
                instructions[i - 1].OpCode != OpCodes.Ldnull ||
                !TryGetLoadArgIndex(instructions[i - 2], out var argIdx))
            {
                continue;
            }

            var paramIdx = isInstance ? argIdx - 1 : argIdx;
            if (paramIdx < 0 || paramIdx >= handlerSig.ParameterTypes.Length)
            {
                continue;
            }

            var paramSig = handlerSig.ParameterTypes[paramIdx];
            if (paramSig.Kind != TypeSigKind.ByRef ||
                paramSig.ElementType is not { } elemSig ||
                !IsIl2CppBoxedValueTypeSig(elemSig, localTypeMap, universe))
            {
                continue;
            }

            var paramName = string.Empty;
            var paramAttrs = ParameterAttributes.None;
            if (paramMeta is not null && paramMeta.TryGetValue(paramIdx + 1, out var info))
            {
                paramName = info.Name;
                paramAttrs = info.Attributes;
            }

            if (string.Equals(paramName, "__state", StringComparison.Ordinal))
            {
                continue;
            }

            var paramKey = $"param:{paramIdx}";
            emittedKeys ??= new HashSet<string>(StringComparer.Ordinal);
            if (!emittedKeys.Add(paramKey))
            {
                continue;
            }

            var refKindLabel = (paramAttrs & ParameterAttributes.Out) != 0 ? "out" : "ref";
            var displayParamName = !string.IsNullOrEmpty(paramName) ? paramName : $"arg{paramIdx}";
            var elemDisplay = elemSig.ToDisplayString();

            var message = string.Equals(paramName, "__result", StringComparison.Ordinal)
                ? $"Assigning null/default to Harmony '{refKindLabel} __result' (type '{elemDisplay}') in '{sourceType}.{sourceMember}' leaves a null wrapper that can throw NullReferenceException in downstream Harmony postfixes or later reads (even though native return unboxing zero-initializes via Initblk/Initobj)."
                : $"Assigning null/default to Harmony '{refKindLabel} {displayParamName}' (type '{elemDisplay}') in '{sourceType}.{sourceMember}' throws NullReferenceException in Il2CppObjectBaseToPtrNotNull when the original runs or silently drops the write-back in TrampolineHelpers.CopyBoxedStructTo.";

            diagnostics.Add(new DoctorDiagnostic(
                RuleId: RuleIds.Sptil031NullValueTypeSetter,
                Severity: DiagnosticSeverity.Error,
                Certainty: DiagnosticCertainty.ConfirmedTrap,
                Message: message,
                RecommendedFix: $"Assign 'new {elemDisplay}()' instead of null or default.",
                AssemblyName: assemblyName,
                AssemblyPath: fullPath,
                SourceType: sourceType,
                SourceMember: sourceMember,
                TargetAssembly: elemSig.AssemblyName,
                TargetType: elemDisplay,
                TargetMember: displayParamName));
        }
    }

    private static bool IsActiveHarmonyOrModulePatchHandler(
        MetadataReader mr,
        TypeDefinition typeDef,
        MethodDefinition methodDef,
        string methodName)
    {
        var typeHasHarmonyPatch = false;
        foreach (var caHandle in typeDef.GetCustomAttributes())
        {
            var fullName = TryGetCustomAttributeFullName(mr, mr.GetCustomAttribute(caHandle));
            if (fullName is null)
            {
                continue;
            }

            if (IsReversePatchAttributeFullName(fullName))
            {
                return false;
            }

            if (fullName is "HarmonyLib.HarmonyPatch" or "HarmonyLib.HarmonyPatchAttribute")
            {
                typeHasHarmonyPatch = true;
            }
        }

        var hasActiveAttr = false;
        var methodHasHarmonyPatch = false;
        foreach (var caHandle in methodDef.GetCustomAttributes())
        {
            var fullName = TryGetCustomAttributeFullName(mr, mr.GetCustomAttribute(caHandle));
            if (fullName is null)
            {
                continue;
            }

            if (IsReversePatchAttributeFullName(fullName))
            {
                return false;
            }

            if (IsActivePatchHandlerAttributeFullName(fullName))
            {
                hasActiveAttr = true;
            }
            else if (fullName is "HarmonyLib.HarmonyPatch" or "HarmonyLib.HarmonyPatchAttribute")
            {
                methodHasHarmonyPatch = true;
            }
        }

        return hasActiveAttr ||
               ((typeHasHarmonyPatch || methodHasHarmonyPatch) &&
                methodName is "Prefix" or "Postfix" or "Finalizer");
    }

    private static bool IsReversePatchAttributeFullName(string fullName) =>
        fullName is
            "HarmonyLib.HarmonyReversePatch" or
            "HarmonyLib.HarmonyReversePatchAttribute" or
            "SPTushonka.Reflection.Patching.PatchReverseAttribute" or
            "SPTushonka.Reflection.Patching.PatchReverse" or
            "SPT.Reflection.Patching.PatchReverseAttribute" or
            "SPT.Reflection.Patching.PatchReverse" or
            "Aki.Reflection.Patching.PatchReverseAttribute" or
            "Aki.Reflection.Patching.PatchReverse";

    private static bool IsActivePatchHandlerAttributeFullName(string fullName) =>
        fullName is
            "HarmonyLib.HarmonyPrefix" or
            "HarmonyLib.HarmonyPrefixAttribute" or
            "HarmonyLib.HarmonyPostfix" or
            "HarmonyLib.HarmonyPostfixAttribute" or
            "HarmonyLib.HarmonyFinalizer" or
            "HarmonyLib.HarmonyFinalizerAttribute" or
            "SPTushonka.Reflection.Patching.PatchPrefixAttribute" or
            "SPTushonka.Reflection.Patching.PatchPrefix" or
            "SPTushonka.Reflection.Patching.PatchPostfixAttribute" or
            "SPTushonka.Reflection.Patching.PatchPostfix" or
            "SPTushonka.Reflection.Patching.PatchFinalizerAttribute" or
            "SPTushonka.Reflection.Patching.PatchFinalizer" or
            "SPT.Reflection.Patching.PatchPrefixAttribute" or
            "SPT.Reflection.Patching.PatchPrefix" or
            "SPT.Reflection.Patching.PatchPostfixAttribute" or
            "SPT.Reflection.Patching.PatchPostfix" or
            "SPT.Reflection.Patching.PatchFinalizerAttribute" or
            "SPT.Reflection.Patching.PatchFinalizer" or
            "Aki.Reflection.Patching.PatchPrefixAttribute" or
            "Aki.Reflection.Patching.PatchPrefix" or
            "Aki.Reflection.Patching.PatchPostfixAttribute" or
            "Aki.Reflection.Patching.PatchPostfix" or
            "Aki.Reflection.Patching.PatchFinalizerAttribute" or
            "Aki.Reflection.Patching.PatchFinalizer";

    private static bool IsIl2CppBoxedValueTypeSig(
        TypeSig sig,
        Dictionary<string, LocalTypeInfo> localTypeMap,
        InteropUniverse? universe)
    {
        if (sig.Kind is TypeSigKind.Primitive or TypeSigKind.Array or TypeSigKind.ByRef or TypeSigKind.UnmanagedPointer or TypeSigKind.TypeParameter or TypeSigKind.MethodParameter)
        {
            return false;
        }

        var fullName = GetUninstantiatedFullName(sig);
        if (string.IsNullOrEmpty(fullName) ||
            string.Equals(fullName, Il2CppEnumFullName, StringComparison.Ordinal) ||
            string.Equals(fullName, Il2CppValueTypeFullName, StringComparison.Ordinal))
        {
            return false;
        }

        if (localTypeMap.TryGetValue(fullName, out var localInfo))
        {
            if (localInfo.IsInterface || localInfo.IsValueType || localInfo.IsAbstract || localInfo.BaseType is null)
            {
                return false;
            }

            return InheritsFromIl2CppValueType(localInfo.BaseType, localTypeMap, universe, depth: 0);
        }

        if (universe is not null &&
            universe.ResolveType(sig.AssemblyName, fullName, out _) is { } resolved)
        {
            if (resolved.IsInterface || resolved.IsAbstract || IsClrValueTypeInUniverse(resolved) || resolved.BaseType is null)
            {
                return false;
            }

            return InheritsFromIl2CppValueType(resolved.BaseType, localTypeMap, universe, depth: 0);
        }

        return false;
    }

    private static bool InheritsFromIl2CppValueType(
        TypeSig sig,
        Dictionary<string, LocalTypeInfo> localTypeMap,
        InteropUniverse? universe,
        int depth)
    {
        if (depth > 24)
        {
            return false;
        }

        var fullName = GetUninstantiatedFullName(sig);
        if (string.Equals(fullName, Il2CppEnumFullName, StringComparison.Ordinal))
        {
            return false;
        }

        if (string.Equals(fullName, Il2CppValueTypeFullName, StringComparison.Ordinal))
        {
            return true;
        }

        if (localTypeMap.TryGetValue(fullName, out var localInfo))
        {
            return localInfo.BaseType is not null &&
                   InheritsFromIl2CppValueType(localInfo.BaseType, localTypeMap, universe, depth + 1);
        }

        if (universe is not null &&
            universe.ResolveType(sig.AssemblyName, fullName, out _) is { } resolved &&
            resolved.BaseType is not null)
        {
            return InheritsFromIl2CppValueType(resolved.BaseType, localTypeMap, universe, depth + 1);
        }

        return false;
    }

    private static bool IsGeneratedFieldAccessorSetterInUniverse(
        TypeSig targetTypeSig,
        string setterMethodName,
        string propName,
        InteropUniverse? universe)
    {
        if (universe is null)
        {
            return false;
        }

        var curName = GetUninstantiatedFullName(targetTypeSig);
        if (string.IsNullOrEmpty(curName))
        {
            return false;
        }

        // Inspect only the direct resolved declaring type: unshadowed inherited property assignments
        // already emit callvirt Base::set_Prop in CIL, while 'new' shadowing properties emit
        // callvirt Derived::set_Prop and must not walk up to a base [FieldAccessor].
        var resolved = universe.ResolveType(targetTypeSig.AssemblyName, curName, out var definingAsm);
        if (resolved is null || definingAsm is null)
        {
            return false;
        }

        if (resolved.HasField("NativeFieldInfoPtr_" + propName) ||
            resolved.HasField("NativeFieldOffset_" + propName))
        {
            return true;
        }

        foreach (var m in resolved.FindMethods(setterMethodName))
        {
            if (!m.IsStatic && m.Parameters.Count == 1)
            {
                if (m.HasFieldAccessorAttribute ||
                    definingAsm.GetBackingKind(m) == Il2CppBackingKind.FieldAccessor)
                {
                    return true;
                }
            }
        }

        return false;
    }

    // =========================================================================
    // SPTIL033: C# lock / System.Threading.Monitor on Il2CppObjectBase / IIl2CppObjectBase
    // =========================================================================

    private static void AnalyzeManagedLockOnIl2CppCalls(
        MetadataReader mr,
        EcmaTypeSigProvider sigProvider,
        string assemblyName,
        string fullPath,
        string rawDeclaringTypeName,
        MethodDefinition methodDef,
        MethodBodyBlock body,
        string sourceType,
        string sourceMember,
        GenericSigContext genericContext,
        List<IlInstruction> instructions,
        Dictionary<string, LocalTypeInfo> localTypeMap,
        InteropUniverse? universe,
        List<DoctorDiagnostic> diagnostics)
    {
        var hasMonitorCandidate = false;
        foreach (var inst in instructions)
        {
            if ((inst.OpCode == OpCodes.Call || inst.OpCode == OpCodes.Callvirt) &&
                TryGetCallMethodName(mr, inst.OperandToken) is { } name &&
                MonitorSyncMethodNames.Contains(name))
            {
                hasMonitorCandidate = true;
                break;
            }
        }

        if (!hasMonitorCandidate)
        {
            return;
        }

        MethodSignature<TypeSig> currentMethodSig;
        try
        {
            currentMethodSig = methodDef.DecodeSignature(sigProvider, genericContext);
        }
        catch (BadImageFormatException)
        {
            return;
        }

        System.Collections.Immutable.ImmutableArray<TypeSig> localTypes = default;
        if (!body.LocalSignature.IsNil)
        {
            try
            {
                localTypes = mr.GetStandaloneSignature(body.LocalSignature).DecodeLocalSignature(sigProvider, genericContext);
            }
            catch (BadImageFormatException)
            {
                localTypes = default;
            }
        }

        var isInstanceMethod = currentMethodSig.Header.IsInstance;
        var declaringSelfSig = new TypeSig(TypeSigKind.Named, assemblyName, rawDeclaringTypeName);
        var stack = new List<TypeSig?>();
        var branchStacks = new Dictionary<int, List<TypeSig?>>();
        var localStoredTypes = new Dictionary<int, TypeSig?>();
        var prevUnconditional = false;
        HashSet<string>? enteredTypes = null;
        HashSet<string>? emittedKeys = null;

        foreach (var inst in instructions)
        {
            if (prevUnconditional)
            {
                stack.Clear();
                if (branchStacks.TryGetValue(inst.Offset, out var restored))
                {
                    stack.AddRange(restored);
                }

                prevUnconditional = false;
            }
            else if (branchStacks.TryGetValue(inst.Offset, out var incoming) && incoming.Count == stack.Count)
            {
                for (var i = 0; i < stack.Count; i++)
                {
                    stack[i] ??= incoming[i];
                }
            }

            var op = inst.OpCode;

            if (op == OpCodes.Dup)
            {
                stack.Add(stack.Count > 0 ? stack[^1] : null);
                continue;
            }

            if (TryGetLoadArgIndex(inst, out var argIdx))
            {
                TypeSig? argType = null;
                if (isInstanceMethod)
                {
                    if (argIdx == 0)
                    {
                        argType = declaringSelfSig;
                    }
                    else if (argIdx - 1 < currentMethodSig.ParameterTypes.Length)
                    {
                        argType = currentMethodSig.ParameterTypes[argIdx - 1];
                    }
                }
                else if (argIdx < currentMethodSig.ParameterTypes.Length)
                {
                    argType = currentMethodSig.ParameterTypes[argIdx];
                }

                stack.Add(argType);
                continue;
            }

            if (TryGetStoreLocalIndex(inst, out var stLocIdx))
            {
                var popped = PopTypeStack(stack, 1);
                var valType = popped[0];
                var isGenericParam = valType is { Kind: TypeSigKind.TypeParameter or TypeSigKind.MethodParameter };
                if (valType is not null &&
                    !isGenericParam &&
                    !string.Equals(valType.FullName, "System.Object", StringComparison.Ordinal))
                {
                    localStoredTypes[stLocIdx] = valType;
                }
                else if (localTypes.IsDefaultOrEmpty || stLocIdx >= localTypes.Length)
                {
                    localStoredTypes[stLocIdx] = isGenericParam ? null : valType;
                }
                else
                {
                    localStoredTypes[stLocIdx] = localTypes[stLocIdx];
                }

                continue;
            }

            if (TryGetLoadLocalIndex(inst, out var ldLocIdx))
            {
                if (localStoredTypes.TryGetValue(ldLocIdx, out var stored) && stored is not null)
                {
                    stack.Add(stored);
                }
                else if (!localTypes.IsDefaultOrEmpty && ldLocIdx >= 0 && ldLocIdx < localTypes.Length)
                {
                    stack.Add(localTypes[ldLocIdx]);
                }
                else
                {
                    stack.Add(null);
                }

                continue;
            }

            if (op == OpCodes.Ldfld || op == OpCodes.Ldsfld)
            {
                if (op == OpCodes.Ldfld)
                {
                    PopTypeStack(stack, 1);
                }

                stack.Add(TryDecodeFieldType(mr, sigProvider, inst.OperandToken, genericContext));
                continue;
            }

            if (op == OpCodes.Castclass || op == OpCodes.Isinst)
            {
                PopTypeStack(stack, 1);
                TypeSig? castSig = null;
                try
                {
                    var handle = MetadataTokens.EntityHandle(inst.OperandToken);
                    if (handle.Kind is HandleKind.TypeDefinition or HandleKind.TypeReference or HandleKind.TypeSpecification)
                    {
                        castSig = MetadataNameHelper.ResolveEntityToTypeSig(mr, sigProvider, assemblyName, handle, genericContext);
                    }
                }
                catch (Exception ex) when (ex is ArgumentException or BadImageFormatException)
                {
                    castSig = null;
                }

                stack.Add(castSig);
                continue;
            }

            if (op == OpCodes.Call || op == OpCodes.Callvirt || op == OpCodes.Newobj)
            {
                if (!TryDecodeCallTarget(
                        mr,
                        sigProvider,
                        assemblyName,
                        inst.OperandToken,
                        genericContext,
                        out var targetTypeSig,
                        out var targetMethodName,
                        out var methodSig,
                        out var methodSpecArgs))
                {
                    stack.Clear();
                    continue;
                }

                var paramCount = methodSig.ParameterTypes.Length;
                var hasThis = op != OpCodes.Newobj && methodSig.Header.IsInstance;
                var popped = PopTypeStack(stack, paramCount + (hasThis ? 1 : 0));

                if (op != OpCodes.Newobj &&
                    !hasThis &&
                    paramCount >= 1 &&
                    string.Equals(GetUninstantiatedFullName(targetTypeSig), "System.Threading.Monitor", StringComparison.Ordinal) &&
                    MonitorSyncMethodNames.Contains(targetMethodName))
                {
                    var objType = popped[0];
                    if (objType is not null && IsIl2CppReferenceOrInterfaceSig(objType, localTypeMap, universe))
                    {
                        var typeDisplay = objType.ToDisplayString();
                        if (string.Equals(targetMethodName, "Enter", StringComparison.Ordinal) ||
                            string.Equals(targetMethodName, "TryEnter", StringComparison.Ordinal))
                        {
                            enteredTypes ??= new HashSet<string>(StringComparer.Ordinal);
                            enteredTypes.Add(typeDisplay);
                        }

                        // C# lock(x) compiles to Monitor.Enter(x, ref taken) + finally { Monitor.Exit(x) };
                        // suppress the paired Exit when Enter already fired on the same wrapper type in this method.
                        if (!(string.Equals(targetMethodName, "Exit", StringComparison.Ordinal) &&
                              enteredTypes is not null &&
                              enteredTypes.Contains(typeDisplay)))
                        {
                            var key = $"{typeDisplay}:{targetMethodName}";
                            emittedKeys ??= new HashSet<string>(StringComparer.Ordinal);
                            if (emittedKeys.Add(key))
                            {
                                diagnostics.Add(new DoctorDiagnostic(
                                    RuleId: RuleIds.Sptil033ManagedLockOnIl2CppWrapper,
                                    Severity: DiagnosticSeverity.Warning,
                                    Certainty: DiagnosticCertainty.ConfirmedTrap,
                                    Message: $"C# lock / System.Threading.Monitor.{targetMethodName} on IL2CPP wrapper '{typeDisplay}' in '{sourceType}.{sourceMember}' locks only the transient CoreCLR wrapper syncblock, providing zero mutual exclusion against native IL2CPP threads.",
                                    RecommendedFix: "Use Il2CppSystem.Threading.Monitor.Enter/Exit for native game locks or synchronize on a dedicated managed object / System.Threading.Lock.",
                                    AssemblyName: assemblyName,
                                    AssemblyPath: fullPath,
                                    SourceType: sourceType,
                                    SourceMember: sourceMember,
                                    TargetAssembly: objType.AssemblyName,
                                    TargetType: typeDisplay,
                                    TargetMember: targetMethodName));
                            }
                        }
                    }
                }

                if (op == OpCodes.Newobj)
                {
                    stack.Add(targetTypeSig);
                }
                else if (!string.Equals(methodSig.ReturnType.FullName, "System.Void", StringComparison.Ordinal))
                {
                    var substitutedReturn = methodSig.ReturnType.Substitute(
                        targetTypeSig.GenericArguments,
                        methodSpecArgs.IsDefaultOrEmpty ? null : methodSpecArgs);
                    stack.Add(substitutedReturn);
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
                PopTypeStack(stack, popCount);
            }

            var pushCount = GetFixedPushCount(op.StackBehaviourPush);
            for (var i = 0; i < pushCount; i++)
            {
                stack.Add(null);
            }

            if (op.OperandType is OperandType.ShortInlineBrTarget or OperandType.InlineBrTarget)
            {
                RecordTypeBranchStack(branchStacks, inst.OperandInt32, stack);
            }
            else if (op.OperandType == OperandType.InlineSwitch && inst.SwitchTargets is not null)
            {
                foreach (var target in inst.SwitchTargets)
                {
                    RecordTypeBranchStack(branchStacks, target, stack);
                }
            }

            if (op.FlowControl is FlowControl.Branch or FlowControl.Return or FlowControl.Throw)
            {
                prevUnconditional = true;
            }
        }
    }

    private static TypeSig?[] PopTypeStack(List<TypeSig?> stack, int count)
    {
        if (count <= 0)
        {
            return [];
        }

        var popped = new TypeSig?[count];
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

    private static void RecordTypeBranchStack(
        Dictionary<int, List<TypeSig?>> branchStacks,
        int targetOffset,
        List<TypeSig?> stack)
    {
        if (!branchStacks.ContainsKey(targetOffset))
        {
            branchStacks[targetOffset] = [.. stack];
        }
    }

    // =========================================================================
    // SPTIL034: Unfiltered GetConstructors / AccessTools.GetDeclaredConstructors (.Single()/.First()/[0])
    // =========================================================================

    private abstract record CtorLookupSlot;
    private sealed record CtorLookupTypeSlot(TypeSig TypeSig) : CtorLookupSlot;
    private sealed record CtorLookupSourceSlot(TypeSig TargetTypeSig, string LookupDisplay) : CtorLookupSlot;
    private sealed record CtorLookupIntSlot(int Value) : CtorLookupSlot;

    private static void AnalyzeUnfilteredIl2CppConstructorLookups(
        MetadataReader mr,
        EcmaTypeSigProvider sigProvider,
        string assemblyName,
        string fullPath,
        string sourceType,
        string sourceMember,
        GenericSigContext genericContext,
        List<IlInstruction> instructions,
        Dictionary<string, LocalTypeInfo> localTypeMap,
        InteropUniverse? universe,
        List<DoctorDiagnostic> diagnostics)
    {
        var hasCtorLookupCandidate = false;
        foreach (var inst in instructions)
        {
            if ((inst.OpCode == OpCodes.Call || inst.OpCode == OpCodes.Callvirt) &&
                TryGetCallMethodName(mr, inst.OperandToken) is
                    "GetConstructors" or "GetDeclaredConstructors" or "get_DeclaredConstructors")
            {
                hasCtorLookupCandidate = true;
                break;
            }
        }

        if (!hasCtorLookupCandidate)
        {
            return;
        }

        var stack = new List<CtorLookupSlot?>();
        var branchStacks = new Dictionary<int, List<CtorLookupSlot?>>();
        var locals = new Dictionary<int, CtorLookupSlot?>();
        var prevUnconditional = false;
        HashSet<string>? emittedKeys = null;

        foreach (var inst in instructions)
        {
            if (prevUnconditional)
            {
                stack.Clear();
                if (branchStacks.TryGetValue(inst.Offset, out var restored))
                {
                    stack.AddRange(restored);
                }

                prevUnconditional = false;
            }
            else if (branchStacks.TryGetValue(inst.Offset, out var incoming) && incoming.Count == stack.Count)
            {
                for (var i = 0; i < stack.Count; i++)
                {
                    if (!Equals(stack[i], incoming[i]))
                    {
                        stack[i] = null;
                    }
                }
            }

            var op = inst.OpCode;

            if (op == OpCodes.Dup)
            {
                stack.Add(stack.Count > 0 ? stack[^1] : null);
                continue;
            }

            if (TryGetLdcI4Constant(inst, out var intVal))
            {
                stack.Add(new CtorLookupIntSlot(intVal));
                continue;
            }

            if (op == OpCodes.Ldtoken)
            {
                CtorLookupSlot? pushed = null;
                try
                {
                    var handle = MetadataTokens.EntityHandle(inst.OperandToken);
                    if (handle.Kind is HandleKind.TypeDefinition or HandleKind.TypeReference or HandleKind.TypeSpecification)
                    {
                        var sig = MetadataNameHelper.ResolveEntityToTypeSig(mr, sigProvider, assemblyName, handle, genericContext);
                        pushed = new CtorLookupTypeSlot(sig);
                    }
                }
                catch (Exception ex) when (ex is ArgumentException or BadImageFormatException)
                {
                    pushed = null;
                }

                stack.Add(pushed);
                continue;
            }

            if (TryGetStoreLocalIndex(inst, out var stLocIdx))
            {
                var popped = PopCtorLookupStack(stack, 1);
                locals[stLocIdx] = popped[0];
                continue;
            }

            if (TryGetLoadLocalIndex(inst, out var ldLocIdx))
            {
                stack.Add(locals.TryGetValue(ldLocIdx, out var locVal) ? locVal : null);
                continue;
            }

            if (op == OpCodes.Ldloca || op == OpCodes.Ldloca_S)
            {
                locals[inst.OperandInt32] = null;
                stack.Add(null);
                continue;
            }

            if (op == OpCodes.Ldelem_Ref || op == OpCodes.Ldelem)
            {
                var popped = PopCtorLookupStack(stack, 2);
                if (popped[0] is CtorLookupSourceSlot src &&
                    popped[1] is CtorLookupIntSlot { Value: 0 })
                {
                    EmitUnfilteredConstructorDiagnostic(
                        src,
                        "[0]",
                        assemblyName,
                        fullPath,
                        sourceType,
                        sourceMember,
                        ref emittedKeys,
                        diagnostics);
                }

                stack.Add(null);
                continue;
            }

            if (op == OpCodes.Call || op == OpCodes.Callvirt || op == OpCodes.Newobj)
            {
                if (!TryDecodeCallTarget(
                        mr,
                        sigProvider,
                        assemblyName,
                        inst.OperandToken,
                        genericContext,
                        out var targetTypeSig,
                        out var targetMethodName,
                        out var methodSig,
                        out var methodSpecArgs))
                {
                    stack.Clear();
                    continue;
                }

                var paramCount = methodSig.ParameterTypes.Length;
                var hasThis = op != OpCodes.Newobj && methodSig.Header.IsInstance;
                var popped = PopCtorLookupStack(stack, paramCount + (hasThis ? 1 : 0));
                var firstParamIdx = hasThis ? 1 : 0;
                var targetFullName = GetUninstantiatedFullName(targetTypeSig);

                CtorLookupSlot? resultSlot = null;

                if (op == OpCodes.Newobj)
                {
                    if (string.Equals(targetFullName, "System.Nullable`1", StringComparison.Ordinal) &&
                        string.Equals(targetMethodName, ".ctor", StringComparison.Ordinal) &&
                        paramCount == 1 &&
                        targetTypeSig.GenericArguments is [{ FullName: "System.Boolean" }])
                    {
                        resultSlot = popped[0] as CtorLookupIntSlot;
                    }
                }
                else
                {
                    if (string.Equals(targetFullName, "System.Type", StringComparison.Ordinal) &&
                        string.Equals(targetMethodName, "GetTypeFromHandle", StringComparison.Ordinal) &&
                        paramCount == 1)
                    {
                        resultSlot = popped[firstParamIdx] as CtorLookupTypeSlot;
                    }
                    else if (string.Equals(targetMethodName, "GetTypeInfo", StringComparison.Ordinal) &&
                             ((hasThis && paramCount == 0 && popped[0] is CtorLookupTypeSlot) ||
                              (!hasThis && paramCount == 1 && popped[0] is CtorLookupTypeSlot)))
                    {
                        resultSlot = popped[0];
                    }
                    else if (string.Equals(targetMethodName, "GetConstructors", StringComparison.Ordinal) &&
                             hasThis &&
                             targetFullName is "System.Type" or "System.Reflection.TypeInfo" or "System.Reflection.IReflect" &&
                             popped[0] is CtorLookupTypeSlot ts &&
                             // Synthetic T(IntPtr) is always public + instance; skip BindingFlags lacking Instance (4) or Public (16).
                             !(paramCount == 1 &&
                               popped[1] is CtorLookupIntSlot { Value: var bf } &&
                               ((bf & 4) == 0 || (bf & 16) == 0)) &&
                             IsGeneratedIl2CppClassSig(ts.TypeSig, localTypeMap, universe))
                    {
                        resultSlot = new CtorLookupSourceSlot(ts.TypeSig, "GetConstructors(...)");
                    }
                    else if (string.Equals(targetMethodName, "GetDeclaredConstructors", StringComparison.Ordinal) &&
                             !hasThis &&
                             string.Equals(targetFullName, "HarmonyLib.AccessTools", StringComparison.Ordinal) &&
                             paramCount >= 1 &&
                             popped[0] is CtorLookupTypeSlot ats &&
                             // AccessTools.GetDeclaredConstructors(type, searchForStatic: true) returns only .cctor, never T(IntPtr).
                             !(paramCount >= 2 && popped[1] is CtorLookupIntSlot { Value: not 0 }) &&
                             IsGeneratedIl2CppClassSig(ats.TypeSig, localTypeMap, universe))
                    {
                        resultSlot = new CtorLookupSourceSlot(ats.TypeSig, "AccessTools.GetDeclaredConstructors(...)");
                    }
                    else if (string.Equals(targetMethodName, "get_DeclaredConstructors", StringComparison.Ordinal) &&
                             hasThis &&
                             string.Equals(targetFullName, "System.Reflection.TypeInfo", StringComparison.Ordinal) &&
                             popped[0] is CtorLookupTypeSlot tits &&
                             IsGeneratedIl2CppClassSig(tits.TypeSig, localTypeMap, universe))
                    {
                        resultSlot = new CtorLookupSourceSlot(tits.TypeSig, "TypeInfo.DeclaredConstructors");
                    }
                    else if (string.Equals(targetMethodName, "get_Item", StringComparison.Ordinal) &&
                             hasThis &&
                             paramCount == 1 &&
                             popped[0] is CtorLookupSourceSlot listSrc &&
                             popped[1] is CtorLookupIntSlot { Value: 0 })
                    {
                        EmitUnfilteredConstructorDiagnostic(
                            listSrc,
                            "[0]",
                            assemblyName,
                            fullPath,
                            sourceType,
                            sourceMember,
                            ref emittedKeys,
                            diagnostics);
                    }
                    else if (!hasThis &&
                             paramCount == 1 &&
                             string.Equals(targetFullName, "System.Linq.Enumerable", StringComparison.Ordinal) &&
                             UnfilteredConstructorLinqNames.Contains(targetMethodName) &&
                             popped[0] is CtorLookupSourceSlot linqSrc)
                    {
                        EmitUnfilteredConstructorDiagnostic(
                            linqSrc,
                            $".{targetMethodName}()",
                            assemblyName,
                            fullPath,
                            sourceType,
                            sourceMember,
                            ref emittedKeys,
                            diagnostics);
                    }
                }

                if (op == OpCodes.Newobj || !string.Equals(methodSig.ReturnType.FullName, "System.Void", StringComparison.Ordinal))
                {
                    stack.Add(resultSlot);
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
                PopCtorLookupStack(stack, popCount);
            }

            var pushCount = GetFixedPushCount(op.StackBehaviourPush);
            for (var i = 0; i < pushCount; i++)
            {
                stack.Add(null);
            }

            if (op.OperandType is OperandType.ShortInlineBrTarget or OperandType.InlineBrTarget)
            {
                if (!branchStacks.ContainsKey(inst.OperandInt32))
                {
                    branchStacks[inst.OperandInt32] = [.. stack];
                }
            }
            else if (op.OperandType == OperandType.InlineSwitch && inst.SwitchTargets is not null)
            {
                foreach (var target in inst.SwitchTargets)
                {
                    if (!branchStacks.ContainsKey(target))
                    {
                        branchStacks[target] = [.. stack];
                    }
                }
            }

            if (op.FlowControl is FlowControl.Branch or FlowControl.Return or FlowControl.Throw)
            {
                prevUnconditional = true;
            }
        }
    }

    private static void EmitUnfilteredConstructorDiagnostic(
        CtorLookupSourceSlot source,
        string selectorDisplay,
        string assemblyName,
        string fullPath,
        string sourceType,
        string sourceMember,
        ref HashSet<string>? emittedKeys,
        List<DoctorDiagnostic> diagnostics)
    {
        var typeDisplay = source.TargetTypeSig.ToDisplayString();
        var key = $"{typeDisplay}:{source.LookupDisplay}:{selectorDisplay}";
        emittedKeys ??= new HashSet<string>(StringComparer.Ordinal);
        if (!emittedKeys.Add(key))
        {
            return;
        }

        diagnostics.Add(new DoctorDiagnostic(
            RuleId: RuleIds.Sptil034UnfilteredIl2CppConstructorLookup,
            Severity: DiagnosticSeverity.Warning,
            Certainty: DiagnosticCertainty.ConfirmedTrap,
            Message: $"Unfiltered '{source.LookupDisplay}{selectorDisplay}' on generated IL2CPP wrapper '{typeDisplay}' in '{sourceType}.{sourceMember}' collides with Il2CppInterop's synthetic '{typeDisplay}(IntPtr)' pointer constructor.",
            RecommendedFix: $"Pass explicit parameter types to AccessTools.Constructor(typeof({typeDisplay}), new[] {{ ... }}) or filter out single-IntPtr constructors.",
            AssemblyName: assemblyName,
            AssemblyPath: fullPath,
            SourceType: sourceType,
            SourceMember: sourceMember,
            TargetAssembly: source.TargetTypeSig.AssemblyName,
            TargetType: typeDisplay,
            TargetMember: ".ctor"));
    }

    private static bool IsGeneratedIl2CppClassSig(
        TypeSig sig,
        Dictionary<string, LocalTypeInfo> localTypeMap,
        InteropUniverse? universe)
    {
        var fullName = GetUninstantiatedFullName(sig);
        if (string.IsNullOrEmpty(fullName) ||
            string.Equals(fullName, Il2CppObjectBaseFullName, StringComparison.Ordinal))
        {
            return false;
        }

        if (localTypeMap.TryGetValue(fullName, out var localInfo))
        {
            return localInfo.IsGeneratedWrapper &&
                   !localInfo.IsInterface &&
                   !localInfo.IsValueType &&
                   localInfo.BaseType is not null &&
                   InheritsFromIl2CppObjectBase(localInfo.BaseType, localTypeMap, universe, depth: 0);
        }

        if (universe is not null &&
            universe.ResolveType(sig.AssemblyName, fullName, out var definingAsm) is { } resolved &&
            definingAsm is not null)
        {
            return !resolved.IsInterface &&
                   !IsClrValueTypeInUniverse(resolved) &&
                   universe.IsIl2CppObjectType(resolved) &&
                   (universe.GetAssemblyTier(definingAsm.ShortAssemblyName) == AssemblyOriginTier.Interop ||
                    resolved.HasField("NativeClassPtr") ||
                    resolved.AllMethods.Any(static m => m.Name == ".ctor" && m.Parameters.Count == 1 && m.Parameters[0].Type.FullName == "System.IntPtr"));
        }

        // Offline fallback when --spt-dir is omitted: recognize well-known generated EFT/Unity/Il2CppSystem classes
        return IsKnownExternalIl2CppReferenceType(fullName);
    }

    private static CtorLookupSlot?[] PopCtorLookupStack(List<CtorLookupSlot?> stack, int count)
    {
        if (count <= 0)
        {
            return [];
        }

        var popped = new CtorLookupSlot?[count];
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
}
