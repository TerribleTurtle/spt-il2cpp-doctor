using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using SptIl2CppDoctor.Core.Metadata;
using SptIl2CppDoctor.Core.Models;

namespace SptIl2CppDoctor.Core.Analysis;

public static partial class CompiledIlTrapAnalyzer
{
    private const string ConditionalWeakTableFullName = "System.Runtime.CompilerServices.ConditionalWeakTable`2";
    private const string Il2CppObjectBaseFullName = "Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase";
    private const int MaxTypeSigWalkDepth = 8;

    private sealed record LocalTypeInfo(
        string FullName,
        bool IsInterface,
        bool IsAbstract,
        bool IsValueType,
        bool IsGeneratedWrapper,
        TypeSig? BaseType,
        List<TypeSig> Interfaces);

    private static bool AssemblyReferencesIl2CppRuntime(MetadataReader mr)
    {
        foreach (var asmRefHandle in mr.AssemblyReferences)
        {
            var refName = mr.GetString(mr.GetAssemblyReference(asmRefHandle).Name);
            if (string.Equals(refName, "Il2CppInterop.Runtime", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(refName, "BepInEx.Unity.IL2CPP", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static Dictionary<string, LocalTypeInfo> BuildLocalTypeInfoMap(
        MetadataReader mr,
        EcmaTypeSigProvider sigProvider,
        string currentAssemblyName)
    {
        var map = new Dictionary<string, LocalTypeInfo>(StringComparer.Ordinal);
        foreach (var tdHandle in mr.TypeDefinitions)
        {
            var td = mr.GetTypeDefinition(tdHandle);
            var fullName = MetadataNameHelper.GetTypeDefinitionFullName(mr, tdHandle);
            if (string.IsNullOrEmpty(fullName) || string.Equals(fullName, "<Module>", StringComparison.Ordinal))
            {
                continue;
            }

            var typeParamNames = ReadGenericParameterNames(mr, td.GetGenericParameters());
            var genericContext = new GenericSigContext(typeParamNames, []);

            TypeSig? baseSig = null;
            if (!td.BaseType.IsNil)
            {
                try
                {
                    baseSig = MetadataNameHelper.ResolveEntityToTypeSig(mr, sigProvider, currentAssemblyName, td.BaseType, genericContext);
                }
                catch (BadImageFormatException)
                {
                    baseSig = null;
                }
            }

            var ifaces = new List<TypeSig>();
            foreach (var ifaceHandle in td.GetInterfaceImplementations())
            {
                var ifaceImpl = mr.GetInterfaceImplementation(ifaceHandle);
                try
                {
                    ifaces.Add(MetadataNameHelper.ResolveEntityToTypeSig(mr, sigProvider, currentAssemblyName, ifaceImpl.Interface, genericContext));
                }
                catch (BadImageFormatException)
                {
                    // Skip malformed interface tokens.
                }
            }

            var isInterface = (td.Attributes & TypeAttributes.ClassSemanticsMask) == TypeAttributes.Interface;
            var isAbstract = (td.Attributes & TypeAttributes.Abstract) != 0;
            var baseFullName = baseSig is not null ? GetUninstantiatedFullName(baseSig) : null;
            var isValueType = baseFullName is "System.ValueType" or "System.Enum";
            var isGenerated = HasIl2CppGeneratedMarkers(mr, td);

            map[fullName] = new LocalTypeInfo(
                fullName,
                isInterface,
                isAbstract,
                isValueType,
                isGenerated,
                baseSig,
                ifaces);
        }

        return map;
    }

    private static bool HasIl2CppGeneratedMarkers(MetadataReader mr, TypeDefinition typeDef)
    {
        foreach (var fieldHandle in typeDef.GetFields())
        {
            var fieldName = mr.GetString(mr.GetFieldDefinition(fieldHandle).Name);
            if (fieldName.StartsWith("NativeMethodInfoPtr_", StringComparison.Ordinal) ||
                fieldName.StartsWith("NativeFieldInfoPtr_", StringComparison.Ordinal) ||
                fieldName.StartsWith("NativeFieldOffset_", StringComparison.Ordinal) ||
                fieldName.StartsWith("NativeDirectCallPtr_", StringComparison.Ordinal) ||
                fieldName.StartsWith("NativeInterfaceMethodInfoPtr_", StringComparison.Ordinal) ||
                string.Equals(fieldName, "NativeClassPtr", StringComparison.Ordinal))
            {
                return true;
            }
        }

        foreach (var attrHandle in typeDef.GetCustomAttributes())
        {
            var attr = mr.GetCustomAttribute(attrHandle);
            if (TryGetCustomAttributeFullName(mr, attr) is
                "Il2CppInterop.Common.Attributes.ObfuscatedNameAttribute" or
                "Il2CppInterop.Common.Attributes.OriginalNameAttribute")
            {
                return true;
            }
        }

        return false;
    }

    private static string? TryGetCustomAttributeFullName(MetadataReader mr, CustomAttribute attr)
    {
        var ctor = attr.Constructor;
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
            return null;
        }

        if (declaringType.IsNil)
        {
            return null;
        }

        return declaringType.Kind switch
        {
            HandleKind.TypeReference => MetadataNameHelper.GetTypeReferenceIdentity(mr, string.Empty, (TypeReferenceHandle)declaringType).FullName,
            HandleKind.TypeDefinition => MetadataNameHelper.GetTypeDefinitionFullName(mr, (TypeDefinitionHandle)declaringType),
            _ => null,
        };
    }

    // =========================================================================
    // SPTIL030: Generic managed subclass of Il2CppObjectBase (or concrete subclass inheriting one)
    // =========================================================================

    private static void AnalyzeGenericManagedIl2CppSubclass(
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
            info.IsValueType ||
            info.IsGeneratedWrapper ||
            info.BaseType is null)
        {
            return;
        }

        if (!InheritsFromIl2CppObjectBase(info.BaseType, localTypeMap, universe, depth: 0))
        {
            return;
        }

        if (typeDef.GetGenericParameters().Count > 0)
        {
            var msg = info.IsAbstract
                ? $"Abstract generic managed Il2CppObjectBase base '{rawTypeName}' cannot be registered in IL2CPP because ClassInjector recursively registers managed base types and rejects generic types (Type.IsGenericType); extract shared generic logic into a separate non-IL2CPP helper class (composition) or remove generic type parameters."
                : $"Generic managed Il2CppObjectBase subclass '{rawTypeName}' cannot be registered in IL2CPP because ClassInjector rejects generic types (Type.IsGenericType); extract shared generic logic into a separate non-IL2CPP helper class (composition) or remove generic type parameters.";

            diagnostics.Add(new DoctorDiagnostic(
                RuleId: RuleIds.Sptil030GenericManagedIl2CppSubclass,
                Severity: DiagnosticSeverity.Error,
                Certainty: DiagnosticCertainty.ConfirmedTrap,
                Message: msg,
                RecommendedFix: "Extract shared generic logic into a separate non-IL2CPP helper class (composition) or remove generic type parameters (including enclosing generic outer types).",
                AssemblyName: assemblyName,
                AssemblyPath: fullPath,
                SourceType: rawTypeName,
                SourceMember: null,
                TargetAssembly: null,
                TargetType: rawTypeName,
                TargetMember: null));
            return;
        }

        if (!info.IsAbstract &&
            TryFindGenericManagedBaseInLocalHierarchy(info.BaseType, localTypeMap, out var genericBaseDisplay))
        {
            diagnostics.Add(new DoctorDiagnostic(
                RuleId: RuleIds.Sptil030GenericManagedIl2CppSubclass,
                Severity: DiagnosticSeverity.Error,
                Certainty: DiagnosticCertainty.ConfirmedTrap,
                Message: $"Concrete managed Il2CppObjectBase subclass '{rawTypeName}' inherits closed managed generic base '{genericBaseDisplay}', which throws ArgumentException during ClassInjector registration because ClassInjector recursively registers managed base types and rejects generic types (Type.IsGenericType); extract shared generic logic into a separate non-IL2CPP helper class (composition) instead.",
                RecommendedFix: "Extract shared generic logic into a separate non-IL2CPP helper class (composition) instead of inheriting a generic managed base class.",
                AssemblyName: assemblyName,
                AssemblyPath: fullPath,
                SourceType: rawTypeName,
                SourceMember: null,
                TargetAssembly: null,
                TargetType: rawTypeName,
                TargetMember: null));
        }
    }

    private static bool TryFindGenericManagedBaseInLocalHierarchy(
        TypeSig? baseSig,
        Dictionary<string, LocalTypeInfo> localTypeMap,
        out string genericBaseDisplay)
    {
        var current = baseSig;
        var depth = 0;
        while (current is not null && depth++ < 24)
        {
            var baseFullName = GetUninstantiatedFullName(current);
            if (!localTypeMap.TryGetValue(baseFullName, out var baseLocal) ||
                baseLocal.IsGeneratedWrapper ||
                baseLocal.IsInterface ||
                baseLocal.IsValueType)
            {
                break;
            }

            if (current.Kind == TypeSigKind.GenericInstantiation)
            {
                genericBaseDisplay = current.ToDisplayString();
                return true;
            }

            current = baseLocal.BaseType;
        }

        genericBaseDisplay = string.Empty;
        return false;
    }

    // =========================================================================
    // SPTIL027: ConditionalWeakTable<TKey, TValue> keyed on Il2CppObjectBase / IIl2CppObjectBase
    // =========================================================================

    private static HashSet<string> AnalyzeConditionalWeakTableFields(
        MetadataReader mr,
        EcmaTypeSigProvider sigProvider,
        string assemblyName,
        string fullPath,
        TypeDefinition typeDef,
        string rawTypeName,
        GenericSigContext genericContext,
        Dictionary<string, LocalTypeInfo> localTypeMap,
        InteropUniverse? universe,
        List<DoctorDiagnostic> diagnostics)
    {
        var reportedKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var fieldHandle in typeDef.GetFields())
        {
            var fieldDef = mr.GetFieldDefinition(fieldHandle);
            TypeSig fieldType;
            try
            {
                fieldType = fieldDef.DecodeSignature(sigProvider, genericContext);
            }
            catch (BadImageFormatException)
            {
                continue;
            }

            if (!TryFindIl2CppCwtInTypeSig(fieldType, localTypeMap, universe, depth: 0, out var cwtSig, out var keySig))
            {
                continue;
            }

            var rawFieldName = mr.GetString(fieldDef.Name);
            var memberName = NormalizeBackingFieldName(rawFieldName);
            var keyDisplay = keySig.ToDisplayString();
            var valDisplay = cwtSig.GenericArguments is { Count: > 1 } ? cwtSig.GenericArguments[1].ToDisplayString() : "TValue";
            reportedKeys.Add(keyDisplay);

            diagnostics.Add(new DoctorDiagnostic(
                RuleId: RuleIds.Sptil027ConditionalWeakTableOnIl2Cpp,
                Severity: DiagnosticSeverity.Warning,
                Certainty: DiagnosticCertainty.ConfirmedTrap,
                Message: $"'ConditionalWeakTable<{keyDisplay}, {valDisplay}>' on '{rawTypeName}.{memberName}' keys on IL2CPP wrapper '{keyDisplay}', which Il2CppObjectPool caches via WeakReference and can recreate for the same native object; entries silently vanish when CoreCLR collects the wrapper.",
                RecommendedFix: "Key a Dictionary<IntPtr, TValue> / ConcurrentDictionary<IntPtr, TValue> by native .Pointer (or a stable native ID cleared on teardown), or attach an injected MonoBehaviour component instead.",
                AssemblyName: assemblyName,
                AssemblyPath: fullPath,
                SourceType: rawTypeName,
                SourceMember: memberName,
                TargetAssembly: keySig.AssemblyName,
                TargetType: keyDisplay,
                TargetMember: null));
        }

        return reportedKeys;
    }

    private static void AnalyzeConditionalWeakTableNewobjs(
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
        HashSet<string>? reportedKeysOnType,
        List<DoctorDiagnostic> diagnostics)
    {
        HashSet<string>? emittedInMethod = null;
        foreach (var inst in instructions)
        {
            if (inst.OpCode != OpCodes.Newobj)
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
                    out _))
            {
                continue;
            }

            if (!string.Equals(targetMethodName, ".ctor", StringComparison.Ordinal) ||
                !TryFindIl2CppCwtInTypeSig(targetTypeSig, localTypeMap, universe, depth: 0, out var cwtSig, out var keySig))
            {
                continue;
            }

            var keyDisplay = keySig.ToDisplayString();
            if (sourceMember is ".ctor" or ".cctor" &&
                reportedKeysOnType is not null &&
                reportedKeysOnType.Contains(keyDisplay))
            {
                continue;
            }

            emittedInMethod ??= new HashSet<string>(StringComparer.Ordinal);
            if (!emittedInMethod.Add(keyDisplay))
            {
                continue;
            }

            var valDisplay = cwtSig.GenericArguments is { Count: > 1 } ? cwtSig.GenericArguments[1].ToDisplayString() : "TValue";
            diagnostics.Add(new DoctorDiagnostic(
                RuleId: RuleIds.Sptil027ConditionalWeakTableOnIl2Cpp,
                Severity: DiagnosticSeverity.Warning,
                Certainty: DiagnosticCertainty.ConfirmedTrap,
                Message: $"'ConditionalWeakTable<{keyDisplay}, {valDisplay}>' in '{sourceType}.{sourceMember}' keys on IL2CPP wrapper '{keyDisplay}', which Il2CppObjectPool caches via WeakReference and can recreate for the same native object; entries silently vanish when CoreCLR collects the wrapper.",
                RecommendedFix: "Key a Dictionary<IntPtr, TValue> / ConcurrentDictionary<IntPtr, TValue> by native .Pointer (or a stable native ID cleared on teardown), or attach an injected MonoBehaviour component instead.",
                AssemblyName: assemblyName,
                AssemblyPath: fullPath,
                SourceType: sourceType,
                SourceMember: sourceMember,
                TargetAssembly: keySig.AssemblyName,
                TargetType: keyDisplay,
                TargetMember: null));
        }
    }

    private static bool TryFindIl2CppCwtInTypeSig(
        TypeSig sig,
        Dictionary<string, LocalTypeInfo> localTypeMap,
        InteropUniverse? universe,
        int depth,
        out TypeSig cwtSig,
        out TypeSig keySig)
    {
        cwtSig = default!;
        keySig = default!;
        if (depth > MaxTypeSigWalkDepth)
        {
            return false;
        }

        if (sig.Kind == TypeSigKind.GenericInstantiation && sig.GenericArguments is { Count: > 0 } genericArgs)
        {
            if (string.Equals(GetUninstantiatedFullName(sig), ConditionalWeakTableFullName, StringComparison.Ordinal) &&
                genericArgs.Count == 2 &&
                IsIl2CppReferenceOrInterfaceSig(genericArgs[0], localTypeMap, universe))
            {
                cwtSig = sig;
                keySig = genericArgs[0];
                return true;
            }

            foreach (var arg in genericArgs)
            {
                if (TryFindIl2CppCwtInTypeSig(arg, localTypeMap, universe, depth + 1, out cwtSig, out keySig))
                {
                    return true;
                }
            }

            return false;
        }

        if (sig.ElementType is not null &&
            sig.Kind is TypeSigKind.Array or TypeSigKind.UnmanagedPointer or TypeSigKind.ByRef)
        {
            return TryFindIl2CppCwtInTypeSig(sig.ElementType, localTypeMap, universe, depth + 1, out cwtSig, out keySig);
        }

        return false;
    }

    private static string NormalizeBackingFieldName(string rawName)
    {
        const string suffix = ">k__BackingField";
        if (rawName.Length > suffix.Length + 1 &&
            rawName[0] == '<' &&
            rawName.EndsWith(suffix, StringComparison.Ordinal))
        {
            return rawName.Substring(1, rawName.Length - suffix.Length - 1);
        }

        return rawName;
    }

    // =========================================================================
    // SPTIL028: CLR System.* / T[] inside Type[] passed to GetMethod / AccessTools.Method
    // =========================================================================

    private abstract record ReflStackValue;
    private sealed record ReflIntValue(int Value) : ReflStackValue;
    private sealed record ReflTypeValue(TypeSig TypeSig, bool IsByRef = false) : ReflStackValue;
    private sealed record ReflStringValue(string Value) : ReflStackValue;
    private sealed record ReflTypeArrayValue((TypeSig? TypeSig, bool IsByRef)[] Elements) : ReflStackValue
    {
        public bool IsComplete { get; set; } = true;
    }

    private static void AnalyzeReflectionTypeArrayCalls(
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
        var hasReflectionCandidate = false;
        foreach (var inst in instructions)
        {
            if (inst.OpCode != OpCodes.Call && inst.OpCode != OpCodes.Callvirt)
            {
                continue;
            }

            if (TryGetCallMethodName(mr, inst.OperandToken) is
                "GetMethod" or "GetConstructor" or "GetProperty" or
                "Method" or "DeclaredMethod" or "Constructor" or "DeclaredConstructor")
            {
                hasReflectionCandidate = true;
                break;
            }
        }

        if (!hasReflectionCandidate)
        {
            return;
        }

        var stack = new List<ReflStackValue?>();
        var branchStacks = new Dictionary<int, List<ReflStackValue?>>();
        var locals = new Dictionary<int, ReflStackValue?>();
        var prevUnconditional = false;
        HashSet<string>? emittedKeys = null;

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
                        if (!Equals(stack[i], incomingStack[i]))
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
                stack.Add(new ReflIntValue(intConst));
                continue;
            }

            if (op == OpCodes.Ldstr)
            {
                try
                {
                    var str = mr.GetUserString(MetadataTokens.UserStringHandle(inst.OperandToken));
                    stack.Add(new ReflStringValue(str));
                }
                catch (ArgumentException)
                {
                    stack.Add(null);
                }

                continue;
            }

            if (op == OpCodes.Ldtoken)
            {
                ReflStackValue? pushed = null;
                try
                {
                    var handle = MetadataTokens.EntityHandle(inst.OperandToken);
                    if (handle.Kind is HandleKind.TypeDefinition or HandleKind.TypeReference or HandleKind.TypeSpecification)
                    {
                        var sig = MetadataNameHelper.ResolveEntityToTypeSig(mr, sigProvider, assemblyName, handle, genericContext);
                        pushed = new ReflTypeValue(sig);
                    }
                }
                catch (Exception ex) when (ex is ArgumentException or BadImageFormatException)
                {
                    pushed = null;
                }

                stack.Add(pushed);
                continue;
            }

            if (op == OpCodes.Newarr)
            {
                var poppedLen = PopReflStackSlots(stack, 1);
                var isSystemTypeArray = false;
                try
                {
                    var handle = MetadataTokens.EntityHandle(inst.OperandToken);
                    if (handle.Kind is HandleKind.TypeDefinition or HandleKind.TypeReference or HandleKind.TypeSpecification)
                    {
                        var elemSig = MetadataNameHelper.ResolveEntityToTypeSig(mr, sigProvider, assemblyName, handle, genericContext);
                        isSystemTypeArray = string.Equals(elemSig.FullName, "System.Type", StringComparison.Ordinal);
                    }
                }
                catch (Exception ex) when (ex is ArgumentException or BadImageFormatException)
                {
                    isSystemTypeArray = false;
                }

                stack.Add(isSystemTypeArray && poppedLen[0] is ReflIntValue { Value: >= 0 and <= 64 } lenVal
                    ? new ReflTypeArrayValue(new (TypeSig? TypeSig, bool IsByRef)[lenVal.Value])
                    : null);
                continue;
            }

            if (op == OpCodes.Stelem_Ref || op == OpCodes.Stelem)
            {
                var popped = PopReflStackSlots(stack, 3);
                if (popped[0] is ReflTypeArrayValue arrVal)
                {
                    if (popped[1] is ReflIntValue { Value: var idx } && (uint)idx < (uint)arrVal.Elements.Length)
                    {
                        if (popped[2] is ReflTypeValue tv)
                        {
                            arrVal.Elements[idx] = (tv.TypeSig, tv.IsByRef);
                        }
                        else
                        {
                            arrVal.Elements[idx] = (null, false);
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
                var popped = PopReflStackSlots(stack, 1);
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
                        assemblyName,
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
                var poppedArgs = PopReflStackSlots(stack, paramCount + (hasThisArg ? 1 : 0));
                var firstParamIdx = hasThisArg ? 1 : 0;
                var targetFullName = GetUninstantiatedFullName(targetTypeSig);

                if (op != OpCodes.Newobj &&
                    string.Equals(targetFullName, "System.Type", StringComparison.Ordinal))
                {
                    if (string.Equals(targetMethodName, "GetTypeFromHandle", StringComparison.Ordinal) && paramCount == 1)
                    {
                        stack.Add(poppedArgs[firstParamIdx] as ReflTypeValue);
                        continue;
                    }

                    if (hasThisArg && poppedArgs[0] is ReflTypeValue recvType)
                    {
                        if (string.Equals(targetMethodName, "MakeByRefType", StringComparison.Ordinal) && paramCount == 0)
                        {
                            stack.Add(new ReflTypeValue(recvType.TypeSig, IsByRef: true));
                            continue;
                        }

                        if (string.Equals(targetMethodName, "MakeArrayType", StringComparison.Ordinal) && paramCount == 0)
                        {
                            stack.Add(new ReflTypeValue(new TypeSig(TypeSigKind.Array, recvType.TypeSig.AssemblyName, $"{recvType.TypeSig.FullName}[]", ElementType: recvType.TypeSig)));
                            continue;
                        }

                        if (string.Equals(targetMethodName, "MakePointerType", StringComparison.Ordinal) && paramCount == 0)
                        {
                            stack.Add(new ReflTypeValue(new TypeSig(TypeSigKind.UnmanagedPointer, recvType.TypeSig.AssemblyName, $"{recvType.TypeSig.FullName}*", ElementType: recvType.TypeSig, IsValueTypeHint: true)));
                            continue;
                        }

                        if (string.Equals(targetMethodName, "MakeGenericType", StringComparison.Ordinal))
                        {
                            if (paramCount == 1 &&
                                poppedArgs[firstParamIdx] is ReflTypeArrayValue { IsComplete: true, Elements.Length: > 0 } genArgsArr &&
                                genArgsArr.Elements.All(static e => e.TypeSig is not null && !e.IsByRef))
                            {
                                var concreteArgs = genArgsArr.Elements.Select(static e => e.TypeSig!).ToArray();
                                stack.Add(new ReflTypeValue(new TypeSig(
                                    TypeSigKind.GenericInstantiation,
                                    recvType.TypeSig.AssemblyName,
                                    recvType.TypeSig.FullName,
                                    ElementType: recvType.TypeSig,
                                    GenericArguments: concreteArgs)));
                            }
                            else
                            {
                                stack.Add(recvType);
                            }
                            continue;
                        }
                    }
                }

                if (op != OpCodes.Newobj)
                {
                    TryEvaluateReflectionSignatureCall(
                        targetFullName,
                        targetMethodName,
                        methodSig,
                        hasThisArg,
                        poppedArgs,
                        firstParamIdx,
                        assemblyName,
                        fullPath,
                        sourceType,
                        sourceMember,
                        localTypeMap,
                        universe,
                        ref emittedKeys,
                        diagnostics);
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
                PopReflStackSlots(stack, popCount);
            }

            var pushCount = GetFixedPushCount(op.StackBehaviourPush);
            for (var i = 0; i < pushCount; i++)
            {
                stack.Add(null);
            }

            if (op.OperandType is OperandType.ShortInlineBrTarget or OperandType.InlineBrTarget)
            {
                RecordReflBranchStack(branchStacks, inst.OperandInt32, stack);
            }
            else if (op.OperandType == OperandType.InlineSwitch && inst.SwitchTargets is not null)
            {
                foreach (var target in inst.SwitchTargets)
                {
                    RecordReflBranchStack(branchStacks, target, stack);
                }
            }

            if (op.FlowControl is FlowControl.Branch or FlowControl.Return or FlowControl.Throw)
            {
                prevUnconditional = true;
            }
        }
    }

    private static void RecordReflBranchStack(
        Dictionary<int, List<ReflStackValue?>> branchStacks,
        int targetOffset,
        List<ReflStackValue?> stack)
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
                if (!Equals(existing[i], stack[i]))
                {
                    existing[i] = null;
                }
            }
        }
    }

    private static void TryEvaluateReflectionSignatureCall(
        string declaringFullName,
        string methodName,
        MethodSignature<TypeSig> methodSig,
        bool hasThisArg,
        ReflStackValue?[] poppedArgs,
        int firstParamIdx,
        string assemblyName,
        string fullPath,
        string sourceType,
        string sourceMember,
        Dictionary<string, LocalTypeInfo> localTypeMap,
        InteropUniverse? universe,
        ref HashSet<string>? emittedKeys,
        List<DoctorDiagnostic> diagnostics)
    {
        var isAccessTools = string.Equals(declaringFullName, "HarmonyLib.AccessTools", StringComparison.Ordinal);
        var isSystemType = declaringFullName is "System.Type" or "System.Reflection.TypeInfo" or "System.Reflection.IReflect";
        if (!isAccessTools && !isSystemType)
        {
            return;
        }

        TypeSig? reflectedTargetType = null;
        string? reflectedMemberName = null;
        var isConstructor = false;
        var isProperty = false;
        var isDeclaredOnly = false;
        ReflTypeArrayValue? typesArray = null;
        string apiDisplay;

        if (isAccessTools)
        {
            var isMethod = methodName is "Method" or "DeclaredMethod";
            var isCtor = methodName is "Constructor" or "DeclaredConstructor";
            if (!isMethod && !isCtor)
            {
                return;
            }

            isConstructor = isCtor;
            isDeclaredOnly = methodName is "DeclaredMethod" or "DeclaredConstructor";
            apiDisplay = $"AccessTools.{methodName}";

            var paramTypes = methodSig.ParameterTypes;
            var typeArrayIndex = -1;
            for (var p = 0; p < paramTypes.Length; p++)
            {
                if (IsSystemTypeArraySig(paramTypes[p]))
                {
                    // First Type[] parameter on AccessTools.Method/Constructor is 'parameters' (second is 'generics').
                    typeArrayIndex = p;
                    break;
                }
            }

            if (typeArrayIndex < 0 || firstParamIdx + typeArrayIndex >= poppedArgs.Length)
            {
                return;
            }

            typesArray = poppedArgs[firstParamIdx + typeArrayIndex] as ReflTypeArrayValue;
            if (typesArray is null || typesArray.Elements.Length == 0)
            {
                return;
            }

            if (paramTypes.Length >= 1 && string.Equals(paramTypes[0].FullName, "System.Type", StringComparison.Ordinal))
            {
                reflectedTargetType = (poppedArgs[firstParamIdx] as ReflTypeValue)?.TypeSig;
                if (isMethod && paramTypes.Length >= 2 && string.Equals(paramTypes[1].FullName, "System.String", StringComparison.Ordinal))
                {
                    reflectedMemberName = (poppedArgs[firstParamIdx + 1] as ReflStringValue)?.Value;
                }
            }
            else if (isMethod && paramTypes.Length >= 1 && string.Equals(paramTypes[0].FullName, "System.String", StringComparison.Ordinal))
            {
                var rawColon = (poppedArgs[firstParamIdx] as ReflStringValue)?.Value;
                if (!string.IsNullOrWhiteSpace(rawColon) && universe is not null)
                {
                    var colonIdx = rawColon.LastIndexOf(':');
                    if (colonIdx > 0 && colonIdx + 1 < rawColon.Length)
                    {
                        var typePart = rawColon[..colonIdx];
                        reflectedMemberName = rawColon[(colonIdx + 1)..];
                        if (universe.ResolveType(assemblyHint: null, typePart, out var defAsm) is { } resolved)
                        {
                            reflectedTargetType = new TypeSig(TypeSigKind.Named, defAsm?.ShortAssemblyName, resolved.FullName);
                        }
                    }
                }
            }
        }
        else
        {
            if (!hasThisArg || methodName is not ("GetMethod" or "GetConstructor" or "GetProperty"))
            {
                return;
            }

            isConstructor = string.Equals(methodName, "GetConstructor", StringComparison.Ordinal);
            isProperty = string.Equals(methodName, "GetProperty", StringComparison.Ordinal);
            apiDisplay = $"{declaringFullName[(declaringFullName.LastIndexOf('.') + 1)..]}.{methodName}";
            reflectedTargetType = (poppedArgs[0] as ReflTypeValue)?.TypeSig;

            var paramTypes = methodSig.ParameterTypes;
            for (var p = 0; p < paramTypes.Length; p++)
            {
                if (IsSystemTypeArraySig(paramTypes[p]) && poppedArgs[firstParamIdx + p] is ReflTypeArrayValue arrVal)
                {
                    typesArray = arrVal;
                }
                else if (string.Equals(paramTypes[p].FullName, "System.String", StringComparison.Ordinal) &&
                         reflectedMemberName is null &&
                         poppedArgs[firstParamIdx + p] is ReflStringValue strVal)
                {
                    reflectedMemberName = strVal.Value;
                }
            }
        }

        if (reflectedTargetType is null || typesArray is null || typesArray.Elements.Length == 0)
        {
            return;
        }

        if (!IsGeneratedIl2CppTargetForReflection(reflectedTargetType, localTypeMap, universe))
        {
            return;
        }

        var offendingPairs = new List<(string BadDisplay, string SuggestedDisplay)>();
        var allResolved = typesArray.IsComplete;
        foreach (var (elemSig, _) in typesArray.Elements)
        {
            if (elemSig is null)
            {
                allResolved = false;
                continue;
            }

            if (TryFindInvalidClrTypeSig(elemSig, universe, depth: 0, out var badDisplay, out var suggested) &&
                !offendingPairs.Any(p => string.Equals(p.BadDisplay, badDisplay, StringComparison.Ordinal)))
            {
                offendingPairs.Add((badDisplay, suggested));
            }
        }

        if (offendingPairs.Count == 0)
        {
            return;
        }

        if (allResolved &&
            HasRealNonSyntheticMemberInUniverse(reflectedTargetType, reflectedMemberName, isConstructor, isProperty, isDeclaredOnly, typesArray.Elements, universe))
        {
            return;
        }

        var targetDisplay = reflectedTargetType.ToDisplayString();
        var memberSuffix = isConstructor
            ? "..ctor"
            : !string.IsNullOrEmpty(reflectedMemberName)
                ? $".{reflectedMemberName}"
                : string.Empty;
        var badList = string.Join(", ", offendingPairs.Select(static p => $"'{p.BadDisplay}' -> '{p.SuggestedDisplay}'"));
        var dedupKey = $"{apiDisplay}|{targetDisplay}{memberSuffix}|{badList}";
        emittedKeys ??= new HashSet<string>(StringComparer.Ordinal);
        if (!emittedKeys.Add(dedupKey))
        {
            return;
        }

        diagnostics.Add(new DoctorDiagnostic(
            RuleId: RuleIds.Sptil028ClrTypeInIl2CppReflectionSignature,
            Severity: DiagnosticSeverity.Warning,
            Certainty: DiagnosticCertainty.ConfirmedTrap,
            Message: $"Call to '{apiDisplay}' on IL2CPP type '{targetDisplay}{memberSuffix}' passes managed CLR type(s) in its Type[] signature ({badList}); generated IL2CPP methods use Il2CppSystem.* and Il2CppStructArray<T>/Il2CppReferenceArray<T>/Il2CppStringArray parameters, so this lookup returns null or hits an unpatchable synthetic [OverloadResolutionPriority(-1)] overload.",
            RecommendedFix: "Replace managed System.* types and T[] arrays in the Type[] signature array with their Il2CppSystem.* and Il2CppStructArray<T>/Il2CppReferenceArray<T>/Il2CppStringArray equivalents.",
            AssemblyName: assemblyName,
            AssemblyPath: fullPath,
            SourceType: sourceType,
            SourceMember: sourceMember,
            TargetAssembly: reflectedTargetType.AssemblyName,
            TargetType: targetDisplay,
            TargetMember: reflectedMemberName));
    }

    private static bool TryFindInvalidClrTypeSig(
        TypeSig sig,
        InteropUniverse? universe,
        int depth,
        out string badDisplay,
        out string suggested)
    {
        badDisplay = string.Empty;
        suggested = string.Empty;
        if (depth > MaxTypeSigWalkDepth)
        {
            return false;
        }

        if (sig.Kind == TypeSigKind.Array && sig.ElementType is not null)
        {
            badDisplay = sig.ToDisplayString();
            var elemName = sig.ElementType.FullName;
            var isUnmanagedStructOrEnum =
                IsPrimitiveScalarFullName(elemName) ||
                sig.ElementType.IsValueTypeHint ||
                (universe is not null && universe.IsClrValueType(sig.ElementType));
            suggested = string.Equals(elemName, "System.String", StringComparison.Ordinal)
                ? "Il2CppStringArray"
                : isUnmanagedStructOrEnum
                    ? $"Il2CppStructArray<{sig.ElementType.ToDisplayString()}>"
                    : $"Il2CppReferenceArray<{sig.ElementType.ToDisplayString()}>";
            return true;
        }

        if (sig.Kind is TypeSigKind.ByRef or TypeSigKind.UnmanagedPointer && sig.ElementType is not null)
        {
            return TryFindInvalidClrTypeSig(sig.ElementType, universe, depth + 1, out badDisplay, out suggested);
        }

        var baseFullName = GetUninstantiatedFullName(sig);
        if (IsAllowedClrScalarFullName(baseFullName))
        {
            return false;
        }

        if (baseFullName.StartsWith("System.", StringComparison.Ordinal))
        {
            badDisplay = sig.ToDisplayString();
            suggested = "Il2Cpp" + badDisplay;
            return true;
        }

        if (sig.Kind == TypeSigKind.GenericInstantiation && sig.GenericArguments is { Count: > 0 } genericArgs)
        {
            foreach (var arg in genericArgs)
            {
                if (TryFindInvalidClrTypeSig(arg, universe, depth + 1, out badDisplay, out suggested))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool IsAllowedClrScalarFullName(string fullName) =>
        fullName is
            "System.Void" or
            "System.Boolean" or
            "System.Char" or
            "System.SByte" or
            "System.Byte" or
            "System.Int16" or
            "System.UInt16" or
            "System.Int32" or
            "System.UInt32" or
            "System.Int64" or
            "System.UInt64" or
            "System.Single" or
            "System.Double" or
            "System.IntPtr" or
            "System.UIntPtr" or
            "System.String";

    private static bool IsPrimitiveScalarFullName(string fullName) =>
        fullName is
            "System.Boolean" or
            "System.Char" or
            "System.SByte" or
            "System.Byte" or
            "System.Int16" or
            "System.UInt16" or
            "System.Int32" or
            "System.UInt32" or
            "System.Int64" or
            "System.UInt64" or
            "System.Single" or
            "System.Double" or
            "System.IntPtr" or
            "System.UIntPtr";

    private static bool HasRealNonSyntheticMemberInUniverse(
        TypeSig targetTypeSig,
        string? memberName,
        bool isConstructor,
        bool isProperty,
        bool isDeclaredOnly,
        (TypeSig? TypeSig, bool IsByRef)[] entries,
        InteropUniverse? universe)
    {
        if (!isConstructor && !isProperty && string.IsNullOrEmpty(memberName))
        {
            return false;
        }

        // Standard System.Object.Equals(object) is inherited by every Il2CppObjectBase wrapper even without --spt-dir.
        if (!isConstructor &&
            !isProperty &&
            !isDeclaredOnly &&
            string.Equals(memberName, "Equals", StringComparison.Ordinal) &&
            entries.Length == 1 &&
            !entries[0].IsByRef &&
            string.Equals(entries[0].TypeSig?.FullName, "System.Object", StringComparison.Ordinal))
        {
            return true;
        }

        if (universe is null)
        {
            return false;
        }

        var currentSig = targetTypeSig;
        var currentHint = currentSig.AssemblyName;
        var currentName = GetUninstantiatedFullName(currentSig);
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var lookupName = isConstructor
            ? ".ctor"
            : isProperty && !string.IsNullOrEmpty(memberName)
                ? $"get_{memberName}"
                : memberName ?? string.Empty;

        while (!string.IsNullOrEmpty(currentName) && visited.Add(currentName))
        {
            var resolved = universe.ResolveType(currentHint, currentName, out _);
            if (resolved is null)
            {
                break;
            }

            var currentTypeArgs = currentSig.Kind == TypeSigKind.GenericInstantiation
                ? currentSig.GenericArguments
                : null;

            var candidates = isProperty && string.IsNullOrEmpty(memberName)
                ? resolved.AllProperties.Where(static p => p.Getter is not null).Select(static p => p.Getter!)
                : resolved.FindMethods(lookupName);

            var isResolvedGeneratedWrapper = InteropInspector.IsGeneratedWrapperType(universe, resolved);
            foreach (var m in candidates)
            {
                if ((isResolvedGeneratedWrapper && m.HasNonZeroOverloadPriority) || m.Parameters.Count != entries.Length)
                {
                    continue;
                }

                var allMatch = true;
                for (var i = 0; i < entries.Length; i++)
                {
                    var expectedSig = entries[i].TypeSig;
                    var expectedByRef = entries[i].IsByRef;
                    var rawParamSig = m.Parameters[i].Type;
                    var paramSig = currentTypeArgs is not null
                        ? rawParamSig.Substitute(currentTypeArgs, null)
                        : rawParamSig;
                    var paramIsByRef = paramSig.Kind == TypeSigKind.ByRef;
                    if (paramIsByRef != expectedByRef || expectedSig is null)
                    {
                        allMatch = false;
                        break;
                    }

                    var actualBase = paramSig.UnwrapByRef();
                    var expectedBase = expectedSig.UnwrapByRef();
                    if (!AreTypeSigsStructurallyEqual(actualBase, expectedBase, depth: 0))
                    {
                        allMatch = false;
                        break;
                    }
                }

                if (allMatch)
                {
                    return true;
                }
            }

            if (isDeclaredOnly || isConstructor || resolved.BaseType is null)
            {
                break;
            }

            var nextBase = currentTypeArgs is not null
                ? resolved.BaseType.Substitute(currentTypeArgs, null)
                : resolved.BaseType;
            currentSig = nextBase;
            currentHint = nextBase.AssemblyName;
            currentName = GetUninstantiatedFullName(nextBase);
        }

        return false;
    }

    private static bool AreTypeSigsStructurallyEqual(TypeSig actual, TypeSig expected, int depth)
    {
        if (depth > MaxTypeSigWalkDepth)
        {
            return false;
        }

        var actualKind = NormalizeKindForStructuralMatch(actual.Kind);
        var expectedKind = NormalizeKindForStructuralMatch(expected.Kind);
        if (actualKind != expectedKind)
        {
            return false;
        }

        switch (actualKind)
        {
            case TypeSigKind.Named:
                return string.Equals(actual.FullName, expected.FullName, StringComparison.Ordinal);

            case TypeSigKind.Array:
                return actual.ElementType is not null &&
                       expected.ElementType is not null &&
                       string.Equals(ExtractArrayRankSuffix(actual.FullName), ExtractArrayRankSuffix(expected.FullName), StringComparison.Ordinal) &&
                       AreTypeSigsStructurallyEqual(actual.ElementType, expected.ElementType, depth + 1);

            case TypeSigKind.ByRef:
            case TypeSigKind.UnmanagedPointer:
                return actual.ElementType is not null &&
                       expected.ElementType is not null &&
                       AreTypeSigsStructurallyEqual(actual.ElementType, expected.ElementType, depth + 1);

            case TypeSigKind.GenericInstantiation:
                if (!string.Equals(GetUninstantiatedFullName(actual), GetUninstantiatedFullName(expected), StringComparison.Ordinal))
                {
                    return false;
                }

                var actualArgs = actual.GenericArguments;
                var expectedArgs = expected.GenericArguments;
                if (actualArgs is null || expectedArgs is null || actualArgs.Count != expectedArgs.Count)
                {
                    return false;
                }

                for (var i = 0; i < actualArgs.Count; i++)
                {
                    if (!AreTypeSigsStructurallyEqual(actualArgs[i], expectedArgs[i], depth + 1))
                    {
                        return false;
                    }
                }

                return true;

            case TypeSigKind.TypeParameter:
            case TypeSigKind.MethodParameter:
                return actual.GenericParameterIndex == expected.GenericParameterIndex;

            case TypeSigKind.FunctionPointer:
                return true;

            default:
                return string.Equals(actual.FullName, expected.FullName, StringComparison.Ordinal);
        }
    }

    private static TypeSigKind NormalizeKindForStructuralMatch(TypeSigKind kind) =>
        kind == TypeSigKind.Primitive ? TypeSigKind.Named : kind;

    private static string ExtractArrayRankSuffix(string fullName)
    {
        var openIdx = fullName.LastIndexOf('[');
        return openIdx >= 0 && fullName.EndsWith(']') ? fullName[openIdx..] : "[]";
    }

    private static bool IsSystemTypeArraySig(TypeSig sig) =>
        sig.Kind == TypeSigKind.Array &&
        sig.ElementType is not null &&
        string.Equals(sig.FullName, "System.Type[]", StringComparison.Ordinal);

    private static ReflStackValue?[] PopReflStackSlots(List<ReflStackValue?> stack, int count)
    {
        if (count <= 0)
        {
            return [];
        }

        var popped = new ReflStackValue?[count];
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

    // =========================================================================
    // SPTIL029: CLR reference equality on IIl2CppObjectBase interface operands
    // =========================================================================

    private sealed record EqStackSlot(TypeSig? TypeSig, bool IsNullLiteral, bool IsThisArg);

    private static void AnalyzeInterfaceReferenceEqualityCalls(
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
        var hasEqualityCandidate = false;
        foreach (var inst in instructions)
        {
            var op = inst.OpCode;
            if (op == OpCodes.Ceq || op == OpCodes.Beq || op == OpCodes.Beq_S || op == OpCodes.Bne_Un || op == OpCodes.Bne_Un_S)
            {
                hasEqualityCandidate = true;
                break;
            }

            if ((op == OpCodes.Call || op == OpCodes.Callvirt) &&
                string.Equals(TryGetCallMethodName(mr, inst.OperandToken), "ReferenceEquals", StringComparison.Ordinal))
            {
                hasEqualityCandidate = true;
                break;
            }
        }

        if (!hasEqualityCandidate)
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
        var stack = new List<EqStackSlot?>();
        var branchStacks = new Dictionary<int, List<EqStackSlot?>>();
        var prevUnconditional = false;
        var isEqualsMethod = string.Equals(sourceMember, "Equals", StringComparison.Ordinal);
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

            if (op == OpCodes.Ldnull)
            {
                stack.Add(new EqStackSlot(null, IsNullLiteral: true, IsThisArg: false));
                continue;
            }

            if (op == OpCodes.Dup)
            {
                stack.Add(stack.Count > 0 ? stack[^1] : null);
                continue;
            }

            if (TryGetLoadArgIndex(inst, out var argIdx))
            {
                TypeSig? argType = null;
                var isThis = false;
                if (isInstanceMethod)
                {
                    if (argIdx == 0)
                    {
                        argType = declaringSelfSig;
                        isThis = true;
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

                stack.Add(argType is not null ? new EqStackSlot(argType, IsNullLiteral: false, IsThisArg: isThis) : null);
                continue;
            }

            if (TryGetLoadLocalIndex(inst, out var ldLocIdx))
            {
                var locSig = !localTypes.IsDefaultOrEmpty && ldLocIdx >= 0 && ldLocIdx < localTypes.Length
                    ? localTypes[ldLocIdx]
                    : null;
                stack.Add(locSig is not null ? new EqStackSlot(locSig, IsNullLiteral: false, IsThisArg: false) : null);
                continue;
            }

            if (op == OpCodes.Ldfld || op == OpCodes.Ldsfld)
            {
                if (op == OpCodes.Ldfld)
                {
                    PopEqStackSlots(stack, 1);
                }

                var fieldSig = TryDecodeFieldType(mr, sigProvider, inst.OperandToken, genericContext);
                stack.Add(fieldSig is not null ? new EqStackSlot(fieldSig, IsNullLiteral: false, IsThisArg: false) : null);
                continue;
            }

            if (op == OpCodes.Ceq || op == OpCodes.Beq || op == OpCodes.Beq_S || op == OpCodes.Bne_Un || op == OpCodes.Bne_Un_S)
            {
                var popped = PopEqStackSlots(stack, 2);
                TryReportInterfaceEqualityPair(
                    popped[0],
                    popped[1],
                    isReferenceEqualsCall: false,
                    isEqualsMethod: isEqualsMethod,
                    assemblyName,
                    fullPath,
                    sourceType,
                    sourceMember,
                    localTypeMap,
                    universe,
                    ref emittedKeys,
                    diagnostics);

                if (op == OpCodes.Ceq)
                {
                    stack.Add(null);
                }
                else
                {
                    RecordEqBranchStack(branchStacks, inst.OperandInt32, stack);
                }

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
                        out var callSig))
                {
                    stack.Clear();
                    continue;
                }

                var paramCount = callSig.ParameterTypes.Length;
                var hasThis = op != OpCodes.Newobj && callSig.Header.IsInstance;
                var popped = PopEqStackSlots(stack, paramCount + (hasThis ? 1 : 0));
                var firstParam = hasThis ? 1 : 0;

                if (op != OpCodes.Newobj &&
                    string.Equals(targetTypeSig.FullName, "System.Object", StringComparison.Ordinal) &&
                    string.Equals(targetMethodName, "ReferenceEquals", StringComparison.Ordinal) &&
                    paramCount == 2)
                {
                    TryReportInterfaceEqualityPair(
                        popped[firstParam],
                        popped[firstParam + 1],
                        isReferenceEqualsCall: true,
                        isEqualsMethod: isEqualsMethod,
                        assemblyName,
                        fullPath,
                        sourceType,
                        sourceMember,
                        localTypeMap,
                        universe,
                        ref emittedKeys,
                        diagnostics);
                }

                if (op == OpCodes.Newobj)
                {
                    stack.Add(new EqStackSlot(targetTypeSig, IsNullLiteral: false, IsThisArg: false));
                }
                else if (!string.Equals(callSig.ReturnType.FullName, "System.Void", StringComparison.Ordinal))
                {
                    var substitutedReturn = callSig.ReturnType.Substitute(targetTypeSig.GenericArguments, null);
                    stack.Add(new EqStackSlot(substitutedReturn, IsNullLiteral: false, IsThisArg: false));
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
                PopEqStackSlots(stack, popCount);
            }

            var pushCount = GetFixedPushCount(op.StackBehaviourPush);
            for (var i = 0; i < pushCount; i++)
            {
                stack.Add(null);
            }

            if (op.OperandType is OperandType.ShortInlineBrTarget or OperandType.InlineBrTarget)
            {
                RecordEqBranchStack(branchStacks, inst.OperandInt32, stack);
            }
            else if (op.OperandType == OperandType.InlineSwitch && inst.SwitchTargets is not null)
            {
                foreach (var target in inst.SwitchTargets)
                {
                    RecordEqBranchStack(branchStacks, target, stack);
                }
            }

            if (op.FlowControl is FlowControl.Branch or FlowControl.Return or FlowControl.Throw)
            {
                prevUnconditional = true;
            }
        }
    }

    private static void TryReportInterfaceEqualityPair(
        EqStackSlot? left,
        EqStackSlot? right,
        bool isReferenceEqualsCall,
        bool isEqualsMethod,
        string assemblyName,
        string fullPath,
        string sourceType,
        string sourceMember,
        Dictionary<string, LocalTypeInfo> localTypeMap,
        InteropUniverse? universe,
        ref HashSet<string>? emittedKeys,
        List<DoctorDiagnostic> diagnostics)
    {
        if (left is null || right is null || left.IsNullLiteral || right.IsNullLiteral)
        {
            return;
        }

        // Roslyn lowers object.ReferenceEquals(this, other) inside Equals() to ceq/beq, so exempt this-comparisons in Equals().
        if (isEqualsMethod && (left.IsThisArg || right.IsThisArg))
        {
            return;
        }

        TypeSig? matchedIface = null;
        if (left.TypeSig is not null && IsIl2CppInterfaceSig(left.TypeSig, localTypeMap, universe))
        {
            matchedIface = left.TypeSig;
        }
        else if (right.TypeSig is not null && IsIl2CppInterfaceSig(right.TypeSig, localTypeMap, universe))
        {
            matchedIface = right.TypeSig;
        }

        if (matchedIface is null)
        {
            return;
        }

        var ifaceDisplay = matchedIface.ToDisplayString();
        var opKind = isReferenceEqualsCall ? "ReferenceEquals" : "==";
        var dedupKey = $"{opKind}|{ifaceDisplay}";
        emittedKeys ??= new HashSet<string>(StringComparer.Ordinal);
        if (!emittedKeys.Add(dedupKey))
        {
            return;
        }

        var message = isReferenceEqualsCall
            ? $"Calling 'object.ReferenceEquals' on IL2CPP interface '{ifaceDisplay}' in '{sourceType}.{sourceMember}' compares transient managed proxy identity rather than native IL2CPP pointers; compare native pointers ('a?.Pointer == b?.Pointer') instead."
            : $"Comparing IL2CPP interface '{ifaceDisplay}' in '{sourceType}.{sourceMember}' uses CLR reference equality on transient managed proxies rather than native IL2CPP pointers (C# interfaces do not inherit Il2CppObjectBase.operator ==/!=); compare native pointers ('a?.Pointer == b?.Pointer') or cast to Il2CppObjectBase instead.";

        diagnostics.Add(new DoctorDiagnostic(
            RuleId: RuleIds.Sptil029InterfaceReferenceEquality,
            Severity: DiagnosticSeverity.Warning,
            Certainty: DiagnosticCertainty.ConfirmedTrap,
            Message: message,
            RecommendedFix: "Compare native pointers (a?.Pointer == b?.Pointer) or cast to Il2CppObjectBase before using == / != on IIl2CppObjectBase interface operands.",
            AssemblyName: assemblyName,
            AssemblyPath: fullPath,
            SourceType: sourceType,
            SourceMember: sourceMember,
            TargetAssembly: matchedIface.AssemblyName,
            TargetType: ifaceDisplay,
            TargetMember: null));
    }

    private static TypeSig? TryDecodeFieldType(
        MetadataReader mr,
        EcmaTypeSigProvider sigProvider,
        int metadataToken,
        GenericSigContext genericContext)
    {
        try
        {
            var handle = MetadataTokens.EntityHandle(metadataToken);
            if (handle.Kind == HandleKind.FieldDefinition)
            {
                return mr.GetFieldDefinition((FieldDefinitionHandle)handle).DecodeSignature(sigProvider, genericContext);
            }

            if (handle.Kind == HandleKind.MemberReference)
            {
                return mr.GetMemberReference((MemberReferenceHandle)handle).DecodeFieldSignature(sigProvider, genericContext);
            }
        }
        catch (Exception ex) when (ex is ArgumentException or BadImageFormatException)
        {
            return null;
        }

        return null;
    }

    private static bool TryGetLoadArgIndex(IlInstruction inst, out int argIndex)
    {
        var op = inst.OpCode;
        if (op == OpCodes.Ldarg_0) { argIndex = 0; return true; }
        if (op == OpCodes.Ldarg_1) { argIndex = 1; return true; }
        if (op == OpCodes.Ldarg_2) { argIndex = 2; return true; }
        if (op == OpCodes.Ldarg_3) { argIndex = 3; return true; }
        if (op == OpCodes.Ldarg_S || op == OpCodes.Ldarg) { argIndex = inst.OperandInt32; return true; }
        argIndex = -1;
        return false;
    }

    private static EqStackSlot?[] PopEqStackSlots(List<EqStackSlot?> stack, int count)
    {
        if (count <= 0)
        {
            return [];
        }

        var popped = new EqStackSlot?[count];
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

    private static void RecordEqBranchStack(
        Dictionary<int, List<EqStackSlot?>> branchStacks,
        int targetOffset,
        List<EqStackSlot?> stack)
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
                existing[i] ??= stack[i];
            }
        }
    }

    // =========================================================================
    // Shared TypeSig IL2CPP Classification Helpers
    // =========================================================================

    private static bool IsIl2CppReferenceOrInterfaceSig(
        TypeSig sig,
        Dictionary<string, LocalTypeInfo> localTypeMap,
        InteropUniverse? universe)
    {
        if (sig.Kind is TypeSigKind.Primitive or TypeSigKind.Array or TypeSigKind.UnmanagedPointer or TypeSigKind.ByRef or TypeSigKind.TypeParameter or TypeSigKind.MethodParameter or TypeSigKind.FunctionPointer)
        {
            return false;
        }

        return InheritsFromIl2CppObjectBase(sig, localTypeMap, universe, depth: 0) ||
               IsIl2CppInterfaceSig(sig, localTypeMap, universe);
    }

    private static bool IsGeneratedIl2CppTargetForReflection(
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

        // Local managed subclasses can legitimately declare [HideFromIl2Cpp] CLR methods; skip them.
        if (localTypeMap.TryGetValue(fullName, out var localInfo))
        {
            if (localInfo.IsInterface)
            {
                return ImplementsIl2CppObjectBaseInterfaceLocal(localInfo, localTypeMap, universe, depth: 0);
            }

            return localInfo.IsGeneratedWrapper && InheritsFromIl2CppObjectBase(sig, localTypeMap, universe, depth: 0);
        }

        if (universe is not null && universe.ResolveType(sig.AssemblyName, fullName, out _) is { } resolved)
        {
            if (resolved.IsInterface)
            {
                return ImplementsIl2CppObjectBaseInterfaceUniverse(resolved, universe, new HashSet<string>(StringComparer.Ordinal));
            }

            if (IsClrValueTypeInUniverse(resolved))
            {
                return false;
            }

            return InheritsFromIl2CppObjectBase(sig, localTypeMap, universe, depth: 0);
        }

        return IsKnownExternalIl2CppReferenceType(fullName);
    }

    private static bool IsIl2CppInterfaceSig(
        TypeSig sig,
        Dictionary<string, LocalTypeInfo> localTypeMap,
        InteropUniverse? universe,
        int depth = 0)
    {
        if (depth > 16)
        {
            return false;
        }

        var fullName = GetUninstantiatedFullName(sig);
        if (string.IsNullOrEmpty(fullName))
        {
            return false;
        }

        if (string.Equals(fullName, Il2CppObjectBaseInterfaceFullName, StringComparison.Ordinal))
        {
            return true;
        }

        if (localTypeMap.TryGetValue(fullName, out var localInfo))
        {
            return localInfo.IsInterface &&
                   ImplementsIl2CppObjectBaseInterfaceLocal(localInfo, localTypeMap, universe, depth + 1);
        }

        if (universe is not null && universe.ResolveType(sig.AssemblyName, fullName, out _) is { } resolved)
        {
            return resolved.IsInterface &&
                   ImplementsIl2CppObjectBaseInterfaceUniverse(resolved, universe, new HashSet<string>(StringComparer.Ordinal));
        }

        return fullName is
            "Il2CppSystem.IDisposable" or
            "Il2CppSystem.Collections.IEnumerator" or
            "Il2CppSystem.Collections.IEnumerable" or
            "Il2CppSystem.Collections.Generic.IEnumerable`1";
    }

    private static bool InheritsFromIl2CppObjectBase(
        TypeSig sig,
        Dictionary<string, LocalTypeInfo> localTypeMap,
        InteropUniverse? universe,
        int depth)
    {
        if (depth > 32)
        {
            return false;
        }

        var fullName = GetUninstantiatedFullName(sig);
        if (string.IsNullOrEmpty(fullName))
        {
            return false;
        }

        if (string.Equals(fullName, Il2CppObjectBaseFullName, StringComparison.Ordinal) ||
            IsKnownExternalIl2CppReferenceType(fullName))
        {
            return true;
        }

        if (localTypeMap.TryGetValue(fullName, out var localInfo))
        {
            return !localInfo.IsInterface &&
                   !localInfo.IsValueType &&
                   localInfo.BaseType is not null &&
                   InheritsFromIl2CppObjectBase(localInfo.BaseType, localTypeMap, universe, depth + 1);
        }

        if (universe is not null)
        {
            var curHint = sig.AssemblyName;
            var curName = fullName;
            var visited = new HashSet<string>(StringComparer.Ordinal);
            while (!string.IsNullOrEmpty(curName) && visited.Add(curName))
            {
                if (string.Equals(curName, Il2CppObjectBaseFullName, StringComparison.Ordinal) ||
                    IsKnownExternalIl2CppReferenceType(curName))
                {
                    return true;
                }

                var resolved = universe.ResolveType(curHint, curName, out _);
                if (resolved is null || resolved.IsInterface || IsClrValueTypeInUniverse(resolved) || resolved.BaseType is null)
                {
                    return false;
                }

                curHint = resolved.BaseType.AssemblyName;
                curName = GetUninstantiatedFullName(resolved.BaseType);
            }
        }

        return false;
    }

    private static bool ImplementsIl2CppObjectBaseInterfaceLocal(
        LocalTypeInfo info,
        Dictionary<string, LocalTypeInfo> localTypeMap,
        InteropUniverse? universe,
        int depth)
    {
        if (depth > 16)
        {
            return false;
        }

        foreach (var iface in info.Interfaces)
        {
            if (IsIl2CppInterfaceSig(iface, localTypeMap, universe, depth + 1))
            {
                return true;
            }
        }

        return false;
    }

    private static bool ImplementsIl2CppObjectBaseInterfaceUniverse(
        IndexedType type,
        InteropUniverse universe,
        HashSet<string> visited)
    {
        if (!visited.Add(type.FullName))
        {
            return false;
        }

        if (string.Equals(type.FullName, Il2CppObjectBaseInterfaceFullName, StringComparison.Ordinal))
        {
            return true;
        }

        foreach (var iface in type.Interfaces)
        {
            var ifaceName = GetUninstantiatedFullName(iface);
            if (string.Equals(ifaceName, Il2CppObjectBaseInterfaceFullName, StringComparison.Ordinal))
            {
                return true;
            }

            if (universe.ResolveType(iface.AssemblyName, ifaceName, out _) is { } resolvedIface &&
                ImplementsIl2CppObjectBaseInterfaceUniverse(resolvedIface, universe, visited))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsClrValueTypeInUniverse(IndexedType type)
    {
        var baseName = type.BaseType is not null ? GetUninstantiatedFullName(type.BaseType) : null;
        return baseName is "System.ValueType" or "System.Enum";
    }

    private static bool IsKnownExternalIl2CppReferenceType(string fullName) =>
        fullName is
            "Il2CppSystem.Object" or
            "Il2CppSystem.ValueType" or
            "Il2CppSystem.Type" or
            "Il2CppSystem.Exception" or
            "Il2CppSystem.Action" or
            "Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppArrayBase`1" or
            "Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray`1" or
            "Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray`1" or
            "Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStringArray" or
            "UnityEngine.Object" or
            "UnityEngine.Component" or
            "UnityEngine.Behaviour" or
            "UnityEngine.MonoBehaviour" or
            "UnityEngine.ScriptableObject" or
            "UnityEngine.GameObject" or
            "UnityEngine.Transform";
}
