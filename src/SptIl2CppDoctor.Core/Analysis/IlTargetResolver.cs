using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using SptIl2CppDoctor.Core.Metadata;

namespace SptIl2CppDoctor.Core.Analysis;

public enum TargetMemberKind
{
    NormalMethod = 0,
    PropertyGetter = 1,
    PropertySetter = 2,
    Constructor = 3,
    StaticConstructor = 4,
    ByNativeName = 5,
}

public sealed record PatchTargetQuery(
    TypeSig TargetType,
    TargetMemberKind Kind,
    string MemberName,
    IReadOnlyList<TypeSig>? ParameterTypes = null,
    IReadOnlyList<TypeSig>? GenericMethodArguments = null,
    BindingFlags? ExplicitBindingFlags = null,
    string? ExactAssemblyName = null,
    int? ExactMetadataToken = null,
    IReadOnlyList<TypeSig>? DeclaringTypeArguments = null,
    bool NormalizedToDeclaredMember = false);

public enum TargetExtractionOutcome
{
    StaticQuery = 0,
    UnresolvedDynamic = 1,
}

public sealed record TargetExtractionResult(
    TargetExtractionOutcome Outcome,
    PatchTargetQuery? Query,
    string? DynamicReason);

public static class IlTargetResolver
{
    private const int MaxMethodInstructions = 16_384;
    private const int MaxPredicateInstructions = 256;
    private const int MaxTotalInstructions = 131_072;
    private const int MaxLoopBackEdges = 1_024;
    private const int MaxSequenceElements = 8_192;
    private const int MaxClosureFields = 16;
    private const int MaxEvalStackDepth = 128;
    private const int MaxCallDepth = 3;
    private const int MaxTypeHierarchyDepth = 24;

    private const BindingFlags DefaultPublicMethodsFlags =
        BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static;

    private const BindingFlags AllMethodsFlags =
        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

    private const BindingFlags AllDeclaredMethodsFlags =
        AllMethodsFlags | BindingFlags.DeclaredOnly;

    private abstract record EvalValue;
    private sealed record NullVal : EvalValue;
    private sealed record IntVal(long Value) : EvalValue;
    private sealed record StringVal(string Value) : EvalValue;
    private sealed record TypeVal(TypeSig Type) : EvalValue;
    private sealed record TypeArrayVal(List<TypeSig?> Elements) : EvalValue;
    private sealed record PropertyVal(
        TypeSig DeclaringType,
        string PropertyName,
        BindingFlags? ExplicitBindingFlags = null,
        bool NormalizedToDeclaredMember = false) : EvalValue;
    private sealed record MethodQueryVal(PatchTargetQuery Query) : EvalValue;
    private sealed record MissingMethodVal(PatchTargetQuery AttemptedQuery) : EvalValue;

    private sealed record ConcreteMethodVal(
        TypeSig QueriedTargetType,
        InteropAssemblyIndex DefiningAssembly,
        IndexedMethod Method,
        IReadOnlyList<TypeSig>? GenericMethodArguments = null,
        IReadOnlyList<TypeSig>? DeclaringTypeArguments = null,
        BindingFlags? ExplicitBindingFlags = null) : EvalValue
    {
        public IReadOnlyList<TypeSig>? EffectiveTypeArguments =>
            DeclaringTypeArguments ?? QueriedTargetType.GenericArguments;

        public PatchTargetQuery ToQuery() => new(
            TargetType: QueriedTargetType,
            Kind: Method.Name == ".cctor"
                ? TargetMemberKind.StaticConstructor
                : Method.Name == ".ctor"
                    ? TargetMemberKind.Constructor
                    : TargetMemberKind.NormalMethod,
            MemberName: Method.Name,
            ParameterTypes: Method.Parameters.Select(p => p.Type.Substitute(EffectiveTypeArguments, null)).ToArray(),
            GenericMethodArguments: GenericMethodArguments,
            ExplicitBindingFlags: ExplicitBindingFlags,
            ExactAssemblyName: DefiningAssembly.ShortAssemblyName,
            ExactMetadataToken: Method.MetadataToken,
            DeclaringTypeArguments: EffectiveTypeArguments);
    }

    private sealed record ParamInfoVal(string Name, TypeSig ParameterType, int Position) : EvalValue;
    private sealed record SequenceVal(IReadOnlyList<EvalValue> Elements) : EvalValue;
    private sealed record MethodPtrVal(MethodDefinitionHandle MethodHandle) : EvalValue;
    private sealed record ClosureInstanceVal(
        TypeDefinitionHandle ClosureType,
        Dictionary<FieldDefinitionHandle, EvalValue> Fields) : EvalValue;
    private sealed record DelegateVal(EvalValue? Target, MethodDefinitionHandle MethodHandle) : EvalValue;
    private sealed record DynamicVal(string Reason) : EvalValue;

    private sealed class SimulationState
    {
        public SimulationState(InteropUniverse? universe)
        {
            Universe = universe is { Capabilities.InteropAssembliesLoaded: true } ? universe : null;
        }

        public InteropUniverse? Universe { get; }
        public int RemainingTotalSteps { get; set; } = MaxTotalInstructions;
        public HashSet<MethodDefinitionHandle> ActiveCalls { get; } = [];
    }

    public static TargetExtractionResult ExtractFromMethodBody(
        InteropAssemblyIndex modAssembly,
        MethodDefinitionHandle methodHandle,
        InteropUniverse? universe = null,
        IReadOnlyList<TypeSig>? declaringTypeArgs = null)
    {
        ArgumentNullException.ThrowIfNull(modAssembly);
        var state = new SimulationState(universe);
        var val = SimulateMethod(
            modAssembly,
            methodHandle,
            instanceReceiver: null,
            args: [],
            depth: 0,
            maxMethodSteps: MaxMethodInstructions,
            state,
            declaringTypeArgs: declaringTypeArgs,
            methodTypeArgs: null);

        return val switch
        {
            MethodQueryVal mq => new TargetExtractionResult(TargetExtractionOutcome.StaticQuery, mq.Query, null),
            ConcreteMethodVal cm => new TargetExtractionResult(TargetExtractionOutcome.StaticQuery, cm.ToQuery(), null),
            MissingMethodVal mm => new TargetExtractionResult(TargetExtractionOutcome.StaticQuery, mm.AttemptedQuery, null),
            PropertyVal pv => new TargetExtractionResult(
                TargetExtractionOutcome.StaticQuery,
                new PatchTargetQuery(
                    pv.DeclaringType,
                    TargetMemberKind.PropertyGetter,
                    pv.PropertyName,
                    ExplicitBindingFlags: pv.ExplicitBindingFlags,
                    NormalizedToDeclaredMember: pv.NormalizedToDeclaredMember),
                null),
            DynamicVal dv => new TargetExtractionResult(TargetExtractionOutcome.UnresolvedDynamic, null, dv.Reason),
            _ => new TargetExtractionResult(
                TargetExtractionOutcome.UnresolvedDynamic,
                null,
                "GetTargetMethod() returned a runtime/non-constant value."),
        };
    }

    private static EvalValue SimulateMethod(
        InteropAssemblyIndex modAssembly,
        MethodDefinitionHandle methodHandle,
        EvalValue? instanceReceiver,
        IReadOnlyList<EvalValue> args,
        int depth,
        int maxMethodSteps,
        SimulationState state,
        IReadOnlyList<TypeSig>? declaringTypeArgs = null,
        IReadOnlyList<TypeSig>? methodTypeArgs = null)
    {
        if (!state.ActiveCalls.Add(methodHandle))
        {
            return new DynamicVal("Recursive helper call cycle in GetTargetMethod().");
        }

        try
        {
            return SimulateMethodCore(
                modAssembly,
                methodHandle,
                instanceReceiver,
                args,
                depth,
                maxMethodSteps,
                state,
                declaringTypeArgs,
                methodTypeArgs);
        }
        finally
        {
            state.ActiveCalls.Remove(methodHandle);
        }
    }

    private static EvalValue SimulateMethodCore(
        InteropAssemblyIndex modAssembly,
        MethodDefinitionHandle methodHandle,
        EvalValue? instanceReceiver,
        IReadOnlyList<EvalValue> args,
        int depth,
        int maxMethodSteps,
        SimulationState state,
        IReadOnlyList<TypeSig>? declaringTypeArgs,
        IReadOnlyList<TypeSig>? methodTypeArgs)
    {
        var mr = modAssembly.MetadataReader;
        var md = mr.GetMethodDefinition(methodHandle);
        if (md.RelativeVirtualAddress <= 0)
        {
            return new DynamicVal("Target method has no IL body.");
        }

        MethodBodyBlock body;
        try
        {
            body = modAssembly.PeReader.GetMethodBody(md.RelativeVirtualAddress);
        }
        catch (BadImageFormatException)
        {
            return new DynamicVal("Malformed IL method body.");
        }

        var ilBytes = body.GetILBytes();
        if (ilBytes is null || ilBytes.Length == 0)
        {
            return new DynamicVal("Empty IL method body.");
        }

        var instructions = IlInstructionReader.Decode(ilBytes);
        if (instructions.Count == 0)
        {
            return new DynamicVal("Zero decoded IL instructions.");
        }

        var offsetToIndex = new Dictionary<int, int>(instructions.Count);
        for (var i = 0; i < instructions.Count; i++)
        {
            offsetToIndex[instructions[i].Offset] = i;
        }

        var stack = new Stack<EvalValue>(16);
        var locals = new Dictionary<int, EvalValue>();
        var pc = 0;
        var steps = 0;
        var backEdges = 0;
        string? lastDynamicReason = null;

        while ((uint)pc < (uint)instructions.Count && steps++ < maxMethodSteps)
        {
            if (state.RemainingTotalSteps-- <= 0)
            {
                return new DynamicVal("Exceeded total static simulation step budget.");
            }

            if (stack.Count > MaxEvalStackDepth)
            {
                return new DynamicVal("Exceeded evaluation stack depth bound in GetTargetMethod().");
            }

            var inst = instructions[pc];
            var op = inst.OpCode;

            if (op == OpCodes.Nop || op == OpCodes.Volatile || op == OpCodes.Tailcall || op == OpCodes.Constrained)
            {
                pc++;
                continue;
            }

            if (op == OpCodes.Ret)
            {
                if (stack.Count > 0)
                {
                    var ret = stack.Pop();
                    if (ret is NullVal && lastDynamicReason is not null)
                    {
                        return new DynamicVal(lastDynamicReason);
                    }
                    return ret;
                }
                return new DynamicVal(lastDynamicReason ?? "Method returned void/empty stack.");
            }

            if (op == OpCodes.Dup)
            {
                stack.Push(PopOrDynamic(stack, "stack underflow on dup"));
                var top = stack.Peek();
                stack.Push(top);
                pc++;
                continue;
            }

            if (op == OpCodes.Pop)
            {
                if (stack.Count > 0)
                {
                    var popped = stack.Pop();
                    if (popped is DynamicVal dv)
                    {
                        lastDynamicReason ??= dv.Reason;
                    }
                }
                pc++;
                continue;
            }

            if (op == OpCodes.Ldnull)
            {
                stack.Push(new NullVal());
                pc++;
                continue;
            }

            if (TryDecodeLdcI4(inst, out var i4Val))
            {
                stack.Push(new IntVal(i4Val));
                pc++;
                continue;
            }

            if (op == OpCodes.Ldc_I8)
            {
                stack.Push(new IntVal(inst.OperandInt64));
                pc++;
                continue;
            }

            if (op == OpCodes.Conv_I4 || op == OpCodes.Conv_I8 || op == OpCodes.Conv_U4 || op == OpCodes.Conv_U8 || op == OpCodes.Conv_I)
            {
                pc++;
                continue;
            }

            if (op == OpCodes.Not)
            {
                var operand = PopOrDynamic(stack, "bitwise not");
                stack.Push(operand is IntVal iv ? new IntVal(~iv.Value) : new DynamicVal("Non-constant bitwise complement."));
                pc++;
                continue;
            }

            if (op == OpCodes.Or || op == OpCodes.And || op == OpCodes.Xor || op == OpCodes.Add || op == OpCodes.Sub)
            {
                var b = PopOrDynamic(stack, "binary op rhs");
                var a = PopOrDynamic(stack, "binary op lhs");
                if (a is IntVal ia && b is IntVal ib)
                {
                    var res = op == OpCodes.Or ? (ia.Value | ib.Value)
                        : op == OpCodes.And ? (ia.Value & ib.Value)
                        : op == OpCodes.Xor ? (ia.Value ^ ib.Value)
                        : op == OpCodes.Add ? (ia.Value + ib.Value)
                        : (ia.Value - ib.Value);
                    stack.Push(new IntVal(res));
                }
                else
                {
                    stack.Push(new DynamicVal("Non-constant arithmetic expression."));
                }
                pc++;
                continue;
            }

            if (op == OpCodes.Ceq || op == OpCodes.Cgt || op == OpCodes.Cgt_Un || op == OpCodes.Clt || op == OpCodes.Clt_Un)
            {
                var b = PopOrDynamic(stack, "cmp rhs");
                var a = PopOrDynamic(stack, "cmp lhs");
                if (a is DynamicVal dvA)
                {
                    lastDynamicReason ??= dvA.Reason;
                    stack.Push(dvA);
                }
                else if (b is DynamicVal dvB)
                {
                    lastDynamicReason ??= dvB.Reason;
                    stack.Push(dvB);
                }
                else if (op == OpCodes.Ceq && TryEvaluateValueEquality(a, b, out var eq))
                {
                    stack.Push(new IntVal(eq ? 1 : 0));
                }
                else if (op == OpCodes.Cgt_Un && IsNullLike(b))
                {
                    stack.Push(new IntVal(IsNullLike(a) ? 0 : 1));
                }
                else if (a is IntVal ia && b is IntVal ib)
                {
                    var cmp = op == OpCodes.Cgt ? (ia.Value > ib.Value)
                        : op == OpCodes.Clt ? (ia.Value < ib.Value)
                        : op == OpCodes.Cgt_Un ? ((ulong)ia.Value > (ulong)ib.Value)
                        : ((ulong)ia.Value < (ulong)ib.Value);
                    stack.Push(new IntVal(cmp ? 1 : 0));
                }
                else
                {
                    stack.Push(new DynamicVal("Dynamic relational comparison."));
                }
                pc++;
                continue;
            }

            if (op == OpCodes.Ldstr)
            {
                var userStrHandle = MetadataTokens.UserStringHandle(inst.OperandToken);
                stack.Push(new StringVal(mr.GetUserString(userStrHandle)));
                pc++;
                continue;
            }

            if (TryDecodeLdloc(inst, out var ldLocIdx))
            {
                stack.Push(locals.TryGetValue(ldLocIdx, out var locVal) ? locVal : new NullVal());
                pc++;
                continue;
            }

            if (TryDecodeStloc(inst, out var stLocIdx))
            {
                var val = PopOrDynamic(stack, "stloc");
                if (val is DynamicVal dv)
                {
                    lastDynamicReason ??= dv.Reason;
                }
                locals[stLocIdx] = val;
                pc++;
                continue;
            }

            if (TryDecodeLdarg(inst, out var argIdx))
            {
                var isStatic = (md.Attributes & MethodAttributes.Static) != 0;
                if (!isStatic && argIdx == 0)
                {
                    stack.Push(instanceReceiver ?? new DynamicVal("Runtime 'this' receiver."));
                }
                else
                {
                    var effectiveIdx = isStatic ? argIdx : argIdx - 1;
                    if (effectiveIdx >= 0 && effectiveIdx < args.Count)
                    {
                        stack.Push(args[effectiveIdx]);
                    }
                    else
                    {
                        stack.Push(new DynamicVal($"Runtime argument {argIdx}."));
                    }
                }
                pc++;
                continue;
            }

            if (op == OpCodes.Ldtoken)
            {
                var handle = MetadataTokens.EntityHandle(inst.OperandToken);
                if (handle.Kind is HandleKind.TypeDefinition or HandleKind.TypeReference or HandleKind.TypeSpecification)
                {
                    var typeSig = MetadataNameHelper.ResolveEntityToTypeSig(
                        mr,
                        modAssembly.SignatureProvider,
                        modAssembly.ShortAssemblyName,
                        handle);
                    if (declaringTypeArgs is not null || methodTypeArgs is not null)
                    {
                        typeSig = typeSig.Substitute(declaringTypeArgs, methodTypeArgs);
                    }

                    if (typeSig.ContainsOpenGenericParameter())
                    {
                        stack.Push(new DynamicVal($"Unbound generic type parameter '{typeSig.ToDisplayString()}' in ldtoken."));
                    }
                    else
                    {
                        stack.Push(new TypeVal(typeSig));
                    }
                }
                else
                {
                    stack.Push(new DynamicVal($"Unsupported ldtoken kind {handle.Kind}."));
                }
                pc++;
                continue;
            }

            if (op == OpCodes.Ldftn)
            {
                var handle = MetadataTokens.EntityHandle(inst.OperandToken);
                if (handle.Kind == HandleKind.MethodDefinition)
                {
                    stack.Push(new MethodPtrVal((MethodDefinitionHandle)handle));
                }
                else
                {
                    stack.Push(new DynamicVal($"Unsupported external ldftn kind {handle.Kind}."));
                }
                pc++;
                continue;
            }

            if (op == OpCodes.Newarr)
            {
                var lenVal = PopOrDynamic(stack, "newarr length");
                if (lenVal is IntVal len && len.Value is >= 0 and <= 64)
                {
                    var elems = new List<TypeSig?>((int)len.Value);
                    for (var i = 0; i < len.Value; i++)
                    {
                        elems.Add(null);
                    }
                    stack.Push(new TypeArrayVal(elems));
                }
                else
                {
                    stack.Push(new DynamicVal("Dynamic array allocation length."));
                }
                pc++;
                continue;
            }

            if (op == OpCodes.Ldlen)
            {
                var arrVal = PopOrDynamic(stack, "ldlen");
                if (arrVal is DynamicVal dv)
                {
                    lastDynamicReason ??= dv.Reason;
                    stack.Push(dv);
                }
                else if (arrVal is SequenceVal seq)
                {
                    stack.Push(new IntVal(seq.Elements.Count));
                }
                else if (arrVal is TypeArrayVal tArr)
                {
                    stack.Push(new IntVal(tArr.Elements.Count));
                }
                else
                {
                    stack.Push(new DynamicVal("ldlen on non-array value."));
                }
                pc++;
                continue;
            }

            if (op == OpCodes.Ldelem_Ref || op == OpCodes.Ldelem)
            {
                var idxVal = PopOrDynamic(stack, "ldelem index");
                var arrVal = PopOrDynamic(stack, "ldelem array");
                if (arrVal is DynamicVal dvArr)
                {
                    lastDynamicReason ??= dvArr.Reason;
                    stack.Push(dvArr);
                }
                else if (idxVal is DynamicVal dvIdx)
                {
                    lastDynamicReason ??= dvIdx.Reason;
                    stack.Push(dvIdx);
                }
                else if (idxVal is IntVal idx)
                {
                    if (arrVal is SequenceVal seq && (uint)idx.Value < (uint)seq.Elements.Count)
                    {
                        stack.Push(seq.Elements[(int)idx.Value]);
                    }
                    else if (arrVal is TypeArrayVal tArr &&
                             (uint)idx.Value < (uint)tArr.Elements.Count &&
                             tArr.Elements[(int)idx.Value] is { } elemSig)
                    {
                        stack.Push(new TypeVal(elemSig));
                    }
                    else
                    {
                        stack.Push(new DynamicVal("Array index out of bounds in GetTargetMethod()."));
                    }
                }
                else
                {
                    stack.Push(new DynamicVal("Non-constant array index in GetTargetMethod()."));
                }
                pc++;
                continue;
            }

            if (op == OpCodes.Stelem_Ref || op == OpCodes.Stelem)
            {
                var elemVal = PopOrDynamic(stack, "stelem value");
                var idxVal = PopOrDynamic(stack, "stelem index");
                var arrVal = PopOrDynamic(stack, "stelem array");
                if (arrVal is TypeArrayVal arr && idxVal is IntVal idx && (uint)idx.Value < (uint)arr.Elements.Count)
                {
                    arr.Elements[(int)idx.Value] = elemVal is TypeVal tv ? tv.Type : null;
                }
                pc++;
                continue;
            }

            if (op == OpCodes.Castclass || op == OpCodes.Isinst || op == OpCodes.Box || op == OpCodes.Unbox_Any)
            {
                pc++;
                continue;
            }

            if (op == OpCodes.Ldsfld)
            {
                stack.Push(EvaluateStaticFieldLoad(modAssembly, inst.OperandToken, depth));
                pc++;
                continue;
            }

            if (op == OpCodes.Stsfld)
            {
                _ = PopOrDynamic(stack, "stsfld");
                pc++;
                continue;
            }

            if (op == OpCodes.Ldfld)
            {
                var fieldOwner = PopOrDynamic(stack, "ldfld instance");
                var fHandle = MetadataTokens.EntityHandle(inst.OperandToken);
                if (fieldOwner is DynamicVal dvOwner)
                {
                    lastDynamicReason ??= dvOwner.Reason;
                    stack.Push(dvOwner);
                }
                else if (fieldOwner is ClosureInstanceVal closure &&
                         fHandle.Kind == HandleKind.FieldDefinition &&
                         closure.Fields.TryGetValue((FieldDefinitionHandle)fHandle, out var capturedVal))
                {
                    stack.Push(capturedVal);
                }
                else
                {
                    stack.Push(new DynamicVal("Runtime instance field load in GetTargetMethod()."));
                }
                pc++;
                continue;
            }

            if (op == OpCodes.Stfld)
            {
                var fieldVal = PopOrDynamic(stack, "stfld value");
                var fieldOwner = PopOrDynamic(stack, "stfld instance");
                var fHandle = MetadataTokens.EntityHandle(inst.OperandToken);
                if (fieldVal is DynamicVal dvField)
                {
                    lastDynamicReason ??= dvField.Reason;
                }
                if (fieldOwner is ClosureInstanceVal closure && fHandle.Kind == HandleKind.FieldDefinition)
                {
                    var fdh = (FieldDefinitionHandle)fHandle;
                    if (closure.Fields.ContainsKey(fdh) || closure.Fields.Count < MaxClosureFields)
                    {
                        closure.Fields[fdh] = fieldVal;
                    }
                    else
                    {
                        return new DynamicVal("Exceeded closure field bound in GetTargetMethod().");
                    }
                }
                pc++;
                continue;
            }

            if (op == OpCodes.Br || op == OpCodes.Br_S)
            {
                if (!TryJump(offsetToIndex, inst.OperandInt32, ref pc, ref backEdges, out var jumpErr))
                {
                    return jumpErr!;
                }
                continue;
            }

            if (op == OpCodes.Brtrue || op == OpCodes.Brtrue_S || op == OpCodes.Brfalse || op == OpCodes.Brfalse_S)
            {
                var cond = PopOrDynamic(stack, "conditional branch");
                if (cond is DynamicVal dv)
                {
                    return dv;
                }

                var isTruthy = cond switch
                {
                    NullVal or MissingMethodVal => false,
                    IntVal iv => iv.Value != 0,
                    _ => true,
                };
                var takeBranch = (op == OpCodes.Brtrue || op == OpCodes.Brtrue_S) ? isTruthy : !isTruthy;
                if (takeBranch)
                {
                    if (!TryJump(offsetToIndex, inst.OperandInt32, ref pc, ref backEdges, out var jumpErr))
                    {
                        return jumpErr!;
                    }
                }
                else
                {
                    pc++;
                }
                continue;
            }

            if (op == OpCodes.Beq || op == OpCodes.Beq_S || op == OpCodes.Bne_Un || op == OpCodes.Bne_Un_S)
            {
                var rhs = PopOrDynamic(stack, "branch cmp rhs");
                var lhs = PopOrDynamic(stack, "branch cmp lhs");
                if (lhs is DynamicVal dvL) return dvL;
                if (rhs is DynamicVal dvR) return dvR;

                if (!TryEvaluateValueEquality(lhs, rhs, out var areEqual))
                {
                    return new DynamicVal("Unsupported conditional branch equality operands.");
                }

                var take = (op == OpCodes.Beq || op == OpCodes.Beq_S) ? areEqual : !areEqual;
                if (take)
                {
                    if (!TryJump(offsetToIndex, inst.OperandInt32, ref pc, ref backEdges, out var jumpErr))
                    {
                        return jumpErr!;
                    }
                }
                else
                {
                    pc++;
                }
                continue;
            }

            if (TryEvaluateRelationalBranch(op, stack, out var relTake, out var relErr))
            {
                if (relErr is not null)
                {
                    return relErr;
                }

                if (relTake)
                {
                    if (!TryJump(offsetToIndex, inst.OperandInt32, ref pc, ref backEdges, out var jumpErr))
                    {
                        return jumpErr!;
                    }
                }
                else
                {
                    pc++;
                }
                continue;
            }

            if (op == OpCodes.Call || op == OpCodes.Callvirt || op == OpCodes.Newobj)
            {
                var callResult = EvaluateCall(
                    modAssembly,
                    inst.OperandToken,
                    isNewObj: op == OpCodes.Newobj,
                    stack,
                    depth,
                    state,
                    callerDeclaringType: md.GetDeclaringType(),
                    callerDeclaringTypeArgs: declaringTypeArgs,
                    callerMethodTypeArgs: methodTypeArgs);
                if (callResult is not null)
                {
                    if (callResult is DynamicVal dv)
                    {
                        lastDynamicReason ??= dv.Reason;
                    }
                    stack.Push(callResult);
                }
                pc++;
                continue;
            }

            // Any unfamiliar control flow / indirect call transitions gracefully to UnresolvedDynamic
            return new DynamicVal($"Unsupported dynamic IL opcode '{op.Name}' in GetTargetMethod().");
        }

        return new DynamicVal(lastDynamicReason ?? "Dynamic loop or exceeded static simulation step budget.");
    }

    private static bool TryJump(
        Dictionary<int, int> offsetToIndex,
        int targetOffset,
        ref int pc,
        ref int backEdges,
        out DynamicVal? error)
    {
        if (!offsetToIndex.TryGetValue(targetOffset, out var targetPc))
        {
            error = new DynamicVal("Unresolved branch target.");
            return false;
        }

        if (targetPc <= pc && ++backEdges > MaxLoopBackEdges)
        {
            error = new DynamicVal("Exceeded static loop iteration bound in GetTargetMethod().");
            return false;
        }

        pc = targetPc;
        error = null;
        return true;
    }

    private static bool TryEvaluateRelationalBranch(
        OpCode op,
        Stack<EvalValue> stack,
        out bool takeBranch,
        out DynamicVal? error)
    {
        takeBranch = false;
        error = null;

        var isBlt = op == OpCodes.Blt || op == OpCodes.Blt_S;
        var isBle = op == OpCodes.Ble || op == OpCodes.Ble_S;
        var isBgt = op == OpCodes.Bgt || op == OpCodes.Bgt_S;
        var isBge = op == OpCodes.Bge || op == OpCodes.Bge_S;
        var isBltUn = op == OpCodes.Blt_Un || op == OpCodes.Blt_Un_S;
        var isBleUn = op == OpCodes.Ble_Un || op == OpCodes.Ble_Un_S;
        var isBgtUn = op == OpCodes.Bgt_Un || op == OpCodes.Bgt_Un_S;
        var isBgeUn = op == OpCodes.Bge_Un || op == OpCodes.Bge_Un_S;

        if (!isBlt && !isBle && !isBgt && !isBge && !isBltUn && !isBleUn && !isBgtUn && !isBgeUn)
        {
            return false;
        }

        var rhs = PopOrDynamic(stack, "relational branch rhs");
        var lhs = PopOrDynamic(stack, "relational branch lhs");
        if (lhs is DynamicVal dvL)
        {
            error = dvL;
            return true;
        }
        if (rhs is DynamicVal dvR)
        {
            error = dvR;
            return true;
        }

        if (lhs is not IntVal ia || rhs is not IntVal ib)
        {
            error = new DynamicVal("Non-integer relational branch operands.");
            return true;
        }

        takeBranch = isBlt ? ia.Value < ib.Value
            : isBle ? ia.Value <= ib.Value
            : isBgt ? ia.Value > ib.Value
            : isBge ? ia.Value >= ib.Value
            : isBltUn ? (ulong)ia.Value < (ulong)ib.Value
            : isBleUn ? (ulong)ia.Value <= (ulong)ib.Value
            : isBgtUn ? (ulong)ia.Value > (ulong)ib.Value
            : (ulong)ia.Value >= (ulong)ib.Value;
        return true;
    }

    private static bool IsNullLike(EvalValue value) => value is NullVal or MissingMethodVal;

    private static bool TryEvaluateValueEquality(EvalValue a, EvalValue b, out bool areEqual)
    {
        if (IsNullLike(a) && IsNullLike(b))
        {
            areEqual = true;
            return true;
        }

        if (IsNullLike(a) || IsNullLike(b))
        {
            areEqual = false;
            return true;
        }

        if (a is IntVal ia && b is IntVal ib)
        {
            areEqual = ia.Value == ib.Value;
            return true;
        }

        if (a is StringVal sa && b is StringVal sb)
        {
            areEqual = string.Equals(sa.Value, sb.Value, StringComparison.Ordinal);
            return true;
        }

        if (a is TypeVal ta && b is TypeVal tb)
        {
            areEqual = AreRuntimeTypeSigsEqual(ta.Type, tb.Type);
            return true;
        }

        if (a is ConcreteMethodVal ma && b is ConcreteMethodVal mb)
        {
            areEqual = ma.Method.MetadataToken == mb.Method.MetadataToken &&
                       string.Equals(ma.DefiningAssembly.ShortAssemblyName, mb.DefiningAssembly.ShortAssemblyName, StringComparison.OrdinalIgnoreCase);
            return true;
        }

        areEqual = false;
        return false;
    }

    private static bool AreRuntimeTypeSigsEqual(TypeSig a, TypeSig b)
    {
        if (a.Kind == TypeSigKind.ByRef || b.Kind == TypeSigKind.ByRef)
        {
            return a.Kind == b.Kind &&
                   a.ElementType is not null &&
                   b.ElementType is not null &&
                   AreRuntimeTypeSigsEqual(a.ElementType, b.ElementType);
        }

        if (a.Kind == TypeSigKind.UnmanagedPointer || b.Kind == TypeSigKind.UnmanagedPointer)
        {
            return a.Kind == b.Kind &&
                   a.ElementType is not null &&
                   b.ElementType is not null &&
                   AreRuntimeTypeSigsEqual(a.ElementType, b.ElementType);
        }

        if (a.Kind == TypeSigKind.Array || b.Kind == TypeSigKind.Array)
        {
            return a.Kind == b.Kind &&
                   string.Equals(a.FullName, b.FullName, StringComparison.Ordinal) &&
                   a.ElementType is not null &&
                   b.ElementType is not null &&
                   AreRuntimeTypeSigsEqual(a.ElementType, b.ElementType);
        }

        if (a.Kind == TypeSigKind.GenericInstantiation || b.Kind == TypeSigKind.GenericInstantiation)
        {
            if (a.Kind != b.Kind ||
                !NormalizedTypeNamesMatch(a.FullName, b.FullName) ||
                a.GenericArguments is null ||
                b.GenericArguments is null ||
                a.GenericArguments.Count != b.GenericArguments.Count)
            {
                return false;
            }

            for (var i = 0; i < a.GenericArguments.Count; i++)
            {
                if (!AreRuntimeTypeSigsEqual(a.GenericArguments[i], b.GenericArguments[i]))
                {
                    return false;
                }
            }
            return true;
        }

        if (a.Kind is TypeSigKind.TypeParameter or TypeSigKind.MethodParameter ||
            b.Kind is TypeSigKind.TypeParameter or TypeSigKind.MethodParameter)
        {
            return a.Kind == b.Kind && a.GenericParameterIndex == b.GenericParameterIndex;
        }

        return NormalizedTypeNamesMatch(a.FullName, b.FullName);
    }

    private static bool NormalizedTypeNamesMatch(string a, string b) =>
        string.Equals(a, b, StringComparison.Ordinal) ||
        string.Equals(a.Replace('+', '.'), b.Replace('+', '.'), StringComparison.Ordinal);

    private static EvalValue EvaluateStaticFieldLoad(InteropAssemblyIndex modAssembly, int fieldToken, int depth)
    {
        var mr = modAssembly.MetadataReader;
        var handle = MetadataTokens.EntityHandle(fieldToken);
        if (handle.Kind == HandleKind.MemberReference)
        {
            var memRef = mr.GetMemberReference((MemberReferenceHandle)handle);
            var fieldName = mr.GetString(memRef.Name);
            if (fieldName == "EmptyTypes")
            {
                return new TypeArrayVal([]);
            }

            var parentName = ResolveMemberRefParentName(mr, modAssembly, memRef.Parent);
            if (parentName.EndsWith("AccessTools", StringComparison.Ordinal))
            {
                if (fieldName == "allDeclared")
                {
                    return new IntVal((long)AllDeclaredMethodsFlags);
                }

                if (fieldName is "all" or "allAccess")
                {
                    return new IntVal((long)AllMethodsFlags);
                }
            }

            return new DynamicVal($"External static field '{fieldName}'.");
        }

        if (handle.Kind == HandleKind.FieldDefinition)
        {
            var fd = mr.GetFieldDefinition((FieldDefinitionHandle)handle);
            var fieldName = mr.GetString(fd.Name);
            var declaring = fd.GetDeclaringType();
            var declaringSimpleName = declaring.IsNil ? string.Empty : mr.GetString(mr.GetTypeDefinition(declaring).Name);

            // Compiler-generated <>c / <>O lambda delegate caches
            if (fieldName == "<>9" && declaringSimpleName.StartsWith("<>c", StringComparison.Ordinal))
            {
                return new ClosureInstanceVal(declaring, []);
            }

            if (fieldName.StartsWith("<>9__", StringComparison.Ordinal) ||
                (declaringSimpleName == "<>O" && fieldName.StartsWith('<')))
            {
                return new NullVal();
            }

            if ((fd.Attributes & FieldAttributes.Literal) != 0)
            {
                var constHandle = fd.GetDefaultValue();
                if (!constHandle.IsNil)
                {
                    var constant = mr.GetConstant(constHandle);
                    var blob = mr.GetBlobReader(constant.Value);
                    if (constant.TypeCode == ConstantTypeCode.String)
                    {
                        return new StringVal(blob.ReadUTF16(blob.RemainingBytes));
                    }
                    if (constant.TypeCode == ConstantTypeCode.Int32 && blob.RemainingBytes >= 4)
                    {
                        return new IntVal(blob.ReadInt32());
                    }
                    if (constant.TypeCode == ConstantTypeCode.Boolean && blob.RemainingBytes >= 1)
                    {
                        return new IntVal(blob.ReadBoolean() ? 1 : 0);
                    }
                }
            }

            // Try inspecting declaring type's .cctor to see if static readonly field is assigned a constant Type/String
            if (depth < MaxCallDepth &&
                !declaring.IsNil &&
                TryExtractStaticFieldValueFromCctor(modAssembly, declaring, (FieldDefinitionHandle)handle, depth + 1, out var initVal))
            {
                return initVal;
            }

            return new DynamicVal($"Runtime static field '{fieldName}'.");
        }

        return new DynamicVal("Unresolved static field token.");
    }

    private static bool TryExtractStaticFieldValueFromCctor(
        InteropAssemblyIndex modAssembly,
        TypeDefinitionHandle declaringType,
        FieldDefinitionHandle targetField,
        int depth,
        out EvalValue value)
    {
        value = null!;
        var mr = modAssembly.MetadataReader;
        var td = mr.GetTypeDefinition(declaringType);
        foreach (var mHandle in td.GetMethods())
        {
            var md = mr.GetMethodDefinition(mHandle);
            if (!mr.StringComparer.Equals(md.Name, ".cctor") || md.RelativeVirtualAddress <= 0)
            {
                continue;
            }

            MethodBodyBlock body;
            try
            {
                body = modAssembly.PeReader.GetMethodBody(md.RelativeVirtualAddress);
            }
            catch (BadImageFormatException)
            {
                return false;
            }

            var il = body.GetILBytes();
            if (il is null)
            {
                return false;
            }

            var insts = IlInstructionReader.Decode(il);
            var targetToken = MetadataTokens.GetToken(targetField);
            for (var i = 1; i < insts.Count; i++)
            {
                if (insts[i].OpCode != OpCodes.Stsfld || insts[i].OperandToken != targetToken)
                {
                    continue;
                }

                // Pattern 1: ldstr "..." -> stsfld
                if (insts[i - 1].OpCode == OpCodes.Ldstr)
                {
                    value = new StringVal(mr.GetUserString(MetadataTokens.UserStringHandle(insts[i - 1].OperandToken)));
                    return true;
                }

                // Pattern 2: ldtoken T -> call Type.GetTypeFromHandle -> stsfld
                if (i >= 2 && insts[i - 2].OpCode == OpCodes.Ldtoken &&
                    (insts[i - 1].OpCode == OpCodes.Call || insts[i - 1].OpCode == OpCodes.Callvirt))
                {
                    var tokHandle = MetadataTokens.EntityHandle(insts[i - 2].OperandToken);
                    if (tokHandle.Kind is HandleKind.TypeDefinition or HandleKind.TypeReference or HandleKind.TypeSpecification)
                    {
                        var sig = MetadataNameHelper.ResolveEntityToTypeSig(mr, modAssembly.SignatureProvider, modAssembly.ShortAssemblyName, tokHandle);
                        value = new TypeVal(sig);
                        return true;
                    }
                }
            }
        }

        _ = depth;
        return false;
    }

    private static EvalValue? EvaluateCall(
        InteropAssemblyIndex modAssembly,
        int methodToken,
        bool isNewObj,
        Stack<EvalValue> stack,
        int depth,
        SimulationState state,
        TypeDefinitionHandle callerDeclaringType,
        IReadOnlyList<TypeSig>? callerDeclaringTypeArgs,
        IReadOnlyList<TypeSig>? callerMethodTypeArgs)
    {
        var mr = modAssembly.MetadataReader;
        var handle = MetadataTokens.EntityHandle(methodToken);
        IReadOnlyList<TypeSig>? methodSpecGenericArgs = null;

        if (handle.Kind == HandleKind.MethodSpecification)
        {
            var spec = mr.GetMethodSpecification((MethodSpecificationHandle)handle);
            var rawMethodArgs = spec.DecodeSignature(modAssembly.SignatureProvider, default);
            methodSpecGenericArgs = SubstituteTypeArgList(rawMethodArgs, callerDeclaringTypeArgs, callerMethodTypeArgs);
            handle = spec.Method;
        }

        string declaringTypeName;
        string methodName;
        IReadOnlyList<TypeSig> signatureParamTypes;
        bool isStatic;
        bool returnsVoid;
        MethodDefinitionHandle localMethodDef = default;
        IReadOnlyList<TypeSig>? calleeDeclaringTypeArgs = null;

        if (handle.Kind == HandleKind.MemberReference)
        {
            var memRef = mr.GetMemberReference((MemberReferenceHandle)handle);
            methodName = mr.GetString(memRef.Name);
            var sig = memRef.DecodeMethodSignature(modAssembly.SignatureProvider, default);
            signatureParamTypes = sig.ParameterTypes;
            isStatic = !sig.Header.IsInstance;
            returnsVoid = sig.ReturnType.FullName == "System.Void" && !isNewObj;
            declaringTypeName = ResolveMemberRefParentName(mr, modAssembly, memRef.Parent);

            if (isStatic && !isNewObj && memRef.Parent.Kind == HandleKind.TypeSpecification)
            {
                var rawParentSig = mr.GetTypeSpecification((TypeSpecificationHandle)memRef.Parent)
                    .DecodeSignature(modAssembly.SignatureProvider, default);
                var substitutedParentSig = callerDeclaringTypeArgs is not null || callerMethodTypeArgs is not null
                    ? rawParentSig.Substitute(callerDeclaringTypeArgs, callerMethodTypeArgs)
                    : rawParentSig;
                if (substitutedParentSig.Kind == TypeSigKind.GenericInstantiation &&
                    substitutedParentSig.ElementType is { } elemType &&
                    string.Equals(elemType.AssemblyName, modAssembly.ShortAssemblyName, StringComparison.OrdinalIgnoreCase) &&
                    TryResolveLocalStaticGenericHelper(
                        modAssembly,
                        elemType.FullName,
                        methodName,
                        methodSpecGenericArgs?.Count ?? 0,
                        signatureParamTypes,
                        out var resolvedLocalHandle))
                {
                    localMethodDef = resolvedLocalHandle;
                    calleeDeclaringTypeArgs = substitutedParentSig.GenericArguments;
                }
            }
        }
        else if (handle.Kind == HandleKind.MethodDefinition)
        {
            localMethodDef = (MethodDefinitionHandle)handle;
            var md = mr.GetMethodDefinition(localMethodDef);
            methodName = mr.GetString(md.Name);
            var sig = md.DecodeSignature(modAssembly.SignatureProvider, default);
            signatureParamTypes = sig.ParameterTypes;
            isStatic = (md.Attributes & MethodAttributes.Static) != 0;
            returnsVoid = sig.ReturnType.FullName == "System.Void" && !isNewObj;
            var decl = md.GetDeclaringType();
            declaringTypeName = decl.IsNil ? string.Empty : MetadataNameHelper.GetTypeDefinitionFullName(mr, decl);
            if (!decl.IsNil && decl == callerDeclaringType)
            {
                calleeDeclaringTypeArgs = callerDeclaringTypeArgs;
            }
        }
        else
        {
            return new DynamicVal($"Unsupported call token kind {handle.Kind}.");
        }

        var paramCount = signatureParamTypes.Count;
        var poppedArgs = new EvalValue[paramCount];
        for (var i = paramCount - 1; i >= 0; i--)
        {
            poppedArgs[i] = PopOrDynamic(stack, $"arg {i} of {methodName}");
        }

        EvalValue? receiver = null;
        if (!isStatic && !isNewObj)
        {
            receiver = PopOrDynamic(stack, $"receiver of {methodName}");
        }

        if (returnsVoid)
        {
            return null;
        }

        // Propagate DynamicVal immediately if receiver or critical args are dynamic
        if (receiver is DynamicVal recDyn)
        {
            return recDyn;
        }
        foreach (var arg in poppedArgs)
        {
            if (arg is DynamicVal argDyn)
            {
                return argDyn;
            }
        }

        // 0A. Delegate construction: new Func<..., bool>(target, ldftn) / new Predicate<...>(target, ldftn)
        if (isNewObj && methodName == ".ctor" && poppedArgs is [var delTarget, MethodPtrVal methodPtr])
        {
            return new DelegateVal(delTarget, methodPtr.MethodHandle);
        }

        // 0B. Compiler-generated closure display-class construction: new <>c__DisplayClass0_0()
        if (isNewObj &&
            methodName == ".ctor" &&
            !localMethodDef.IsNil &&
            poppedArgs.Length == 0 &&
            (declaringTypeName.Contains("<>c__DisplayClass", StringComparison.Ordinal) ||
             declaringTypeName.EndsWith("+<>c", StringComparison.Ordinal)))
        {
            var decl = mr.GetMethodDefinition(localMethodDef).GetDeclaringType();
            return new ClosureInstanceVal(decl, []);
        }

        // 0C. Equality operators on String, Type, MethodInfo, MethodBase, MemberInfo, ParameterInfo, PropertyInfo
        if (methodName is "op_Equality" or "op_Inequality" && poppedArgs.Length == 2)
        {
            if (TryEvaluateValueEquality(poppedArgs[0], poppedArgs[1], out var isEq))
            {
                var result = methodName == "op_Equality" ? isEq : !isEq;
                return new IntVal(result ? 1 : 0);
            }
            return new DynamicVal($"Unsupported {declaringTypeName}.{methodName} operands.");
        }

        // 0D. System.String comparison/predicate helpers
        if (declaringTypeName == "System.String")
        {
            if (methodName == "Equals")
            {
                return EvaluateStringEquals(receiver, poppedArgs);
            }

            if (receiver is StringVal recvStr &&
                methodName is "StartsWith" or "EndsWith" or "Contains" &&
                poppedArgs.Length >= 1 &&
                poppedArgs[0] is StringVal needle)
            {
                var comparison = ExtractStringComparison(poppedArgs, startIndex: 1);
                var matched = methodName switch
                {
                    "StartsWith" => recvStr.Value.StartsWith(needle.Value, comparison),
                    "EndsWith" => recvStr.Value.EndsWith(needle.Value, comparison),
                    _ => recvStr.Value.Contains(needle.Value, comparison),
                };
                return new IntVal(matched ? 1 : 0);
            }
        }

        // 1. System.Type.GetTypeFromHandle(RuntimeTypeHandle) & IntrospectionExtensions.GetTypeInfo(Type)
        if (methodName == "GetTypeFromHandle" && poppedArgs is [TypeVal tv])
        {
            return tv;
        }

        if (methodName == "GetTypeInfo" &&
            ((receiver is TypeVal && poppedArgs.Length == 0) ||
             (receiver is null && poppedArgs is [TypeVal])))
        {
            return receiver ?? poppedArgs[0];
        }

        // 2. Array.Empty<Type>()
        if (methodName == "Empty" && declaringTypeName == "System.Array")
        {
            return new TypeArrayVal([]);
        }

        // 3. Type / MemberInfo properties & MakeByRefType / MakeArrayType / MakeGenericType
        if (receiver is TypeVal recvType &&
            declaringTypeName is "System.Type" or "System.Reflection.TypeInfo" or "System.Reflection.MemberInfo")
        {
            switch (methodName)
            {
                case "get_Name":
                    return new StringVal(ExtractReflectionTypeShortName(recvType.Type));
                case "get_FullName":
                    return new StringVal(recvType.Type.FullName);
                case "get_Namespace":
                    return new StringVal(ExtractReflectionTypeNamespace(recvType.Type));
                case "get_IsByRef":
                    return new IntVal(recvType.Type.Kind == TypeSigKind.ByRef ? 1 : 0);
                case "get_IsArray":
                    return new IntVal(recvType.Type.Kind == TypeSigKind.Array ? 1 : 0);
                case "get_IsPointer":
                    return new IntVal(recvType.Type.Kind == TypeSigKind.UnmanagedPointer ? 1 : 0);
                case "get_IsGenericType":
                    return new IntVal(
                        recvType.Type.Kind == TypeSigKind.GenericInstantiation ||
                        recvType.Type.FullName.Contains('`', StringComparison.Ordinal) ? 1 : 0);
                case "MakeByRefType":
                    return new TypeVal(new TypeSig(TypeSigKind.ByRef, recvType.Type.AssemblyName, $"{recvType.Type.FullName}&", recvType.Type));
                case "MakeArrayType" when poppedArgs.Length == 0:
                    return new TypeVal(new TypeSig(TypeSigKind.Array, recvType.Type.AssemblyName, $"{recvType.Type.FullName}[]", recvType.Type));
                case "MakeGenericType" when poppedArgs is [TypeArrayVal genTypeArr] && TryUnwrapCompleteTypeArray(genTypeArr, out var gArgs):
                    return new TypeVal(new TypeSig(
                        TypeSigKind.GenericInstantiation,
                        recvType.Type.AssemblyName,
                        recvType.Type.FullName,
                        recvType.Type,
                        gArgs));
            }
        }

        // 4. AccessTools.TypeByName(string) / Type.GetType(string, ...)
        if ((methodName == "TypeByName" && declaringTypeName.EndsWith("AccessTools", StringComparison.Ordinal)) ||
            (methodName == "GetType" && declaringTypeName == "System.Type" && isStatic))
        {
            if (poppedArgs.Length >= 1 && poppedArgs[0] is StringVal typeNameStr)
            {
                return new TypeVal(ParseSerializedTypeName(typeNameStr.Value));
            }
            return new DynamicVal($"Dynamic string argument to {methodName}.");
        }

        // 5. HarmonyLib.AccessTools.* target & enumeration helpers
        if (declaringTypeName.EndsWith("AccessTools", StringComparison.Ordinal))
        {
            return EvaluateAccessToolsCall(methodName, poppedArgs, state);
        }

        // 6. SPTushonka.Reflection.Il2Cpp.Il2CppMethods.ByNativeName(Type, string)
        if (methodName == "ByNativeName" && declaringTypeName.EndsWith("Il2CppMethods", StringComparison.Ordinal))
        {
            if (poppedArgs is [TypeVal targetType, StringVal nativeName, ..])
            {
                return new MethodQueryVal(new PatchTargetQuery(
                    targetType.Type,
                    TargetMemberKind.ByNativeName,
                    nativeName.Value));
            }
            return new DynamicVal("Dynamic arguments to Il2CppMethods.ByNativeName.");
        }

        // 7. System.Type.GetMethod / GetMethods / GetNestedTypes / GetProperty / GetConstructor
        if (declaringTypeName is "System.Type" or "System.Reflection.TypeInfo" && receiver is TypeVal targetTv)
        {
            if (methodName is "GetMethod" or "GetDeclaredMethod")
            {
                var nameStr = poppedArgs.OfType<StringVal>().FirstOrDefault();
                if (nameStr is null)
                {
                    return new DynamicVal("Type.GetMethod called with non-constant method name.");
                }

                IReadOnlyList<TypeSig>? explicitParams = null;
                var typeArr = poppedArgs.OfType<TypeArrayVal>().FirstOrDefault();
                if (typeArr is not null)
                {
                    if (!TryUnwrapCompleteTypeArray(typeArr, out var unwrapped))
                    {
                        return new DynamicVal("Type.GetMethod called with dynamic parameter Type[] array.");
                    }
                    explicitParams = unwrapped;
                }

                var flags = methodName == "GetDeclaredMethod"
                    ? AllDeclaredMethodsFlags
                    : ExtractOptionalBindingFlags(signatureParamTypes, poppedArgs) ?? DefaultPublicMethodsFlags;

                return ResolveOrWrapMethodQuery(
                    state,
                    new PatchTargetQuery(
                        targetTv.Type,
                        TargetMemberKind.NormalMethod,
                        nameStr.Value,
                        explicitParams,
                        ExplicitBindingFlags: flags));
            }

            if (methodName == "GetMethods")
            {
                var flags = ExtractOptionalBindingFlags(signatureParamTypes, poppedArgs) ?? DefaultPublicMethodsFlags;
                return EnumerateMethodsInUniverse(state, targetTv.Type, flags);
            }

            if (methodName == "GetNestedTypes")
            {
                var flags = ExtractOptionalBindingFlags(signatureParamTypes, poppedArgs) ?? BindingFlags.Public;
                return EnumerateNestedTypesInUniverse(state, targetTv.Type, flags);
            }

            if (methodName == "GetNestedType")
            {
                var nestedName = poppedArgs.OfType<StringVal>().FirstOrDefault();
                if (nestedName is null)
                {
                    return new DynamicVal("Type.GetNestedType called with non-constant name.");
                }
                var flags = ExtractOptionalBindingFlags(signatureParamTypes, poppedArgs) ?? BindingFlags.Public;
                var seq = EnumerateNestedTypesInUniverse(state, targetTv.Type, flags);
                if (seq is DynamicVal dvNested)
                {
                    return dvNested;
                }
                if (seq is SequenceVal nestedSeq)
                {
                    var hit = nestedSeq.Elements
                        .OfType<TypeVal>()
                        .FirstOrDefault(t => ExtractReflectionTypeShortName(t.Type) == nestedName.Value);
                    return hit is not null ? hit : new NullVal();
                }
                return new NullVal();
            }

            if (methodName is "GetProperty" or "GetDeclaredProperty")
            {
                var propStr = poppedArgs.OfType<StringVal>().FirstOrDefault();
                if (propStr is null)
                {
                    return new DynamicVal($"Type.{methodName} called with non-constant property name.");
                }

                var isDeclaredProp = methodName == "GetDeclaredProperty";
                var flags = isDeclaredProp
                    ? AllDeclaredMethodsFlags
                    : ExtractOptionalBindingFlags(signatureParamTypes, poppedArgs);
                var isDeclaredOnly = isDeclaredProp ||
                                     (flags.HasValue && (flags.Value & BindingFlags.DeclaredOnly) != 0);
                return new PropertyVal(
                    targetTv.Type,
                    propStr.Value,
                    ExplicitBindingFlags: flags,
                    NormalizedToDeclaredMember: isDeclaredOnly);
            }

            if (methodName == "GetConstructor")
            {
                var typeArr = poppedArgs.OfType<TypeArrayVal>().FirstOrDefault();
                IReadOnlyList<TypeSig>? ctorParams = null;
                if (typeArr is not null)
                {
                    if (!TryUnwrapCompleteTypeArray(typeArr, out var unwrapped))
                    {
                        return new DynamicVal("Type.GetConstructor called with dynamic parameter Type[] array.");
                    }
                    ctorParams = unwrapped;
                }

                var flags = ExtractOptionalBindingFlags(signatureParamTypes, poppedArgs);
                return ResolveOrWrapMethodQuery(
                    state,
                    new PatchTargetQuery(
                        targetTv.Type,
                        TargetMemberKind.Constructor,
                        ".ctor",
                        ctorParams,
                        ExplicitBindingFlags: flags));
            }

            if (methodName is "GetProperties" or "GetConstructors" or "GetMembers")
            {
                return new DynamicVal($"Dynamic reflection enumeration via Type.{methodName}().");
            }
        }

        // 8A. ConcreteMethodVal inspection inside LINQ predicates (MemberInfo / MethodBase / MethodInfo)
        if (receiver is ConcreteMethodVal cmRecv)
        {
            switch (methodName)
            {
                case "get_Name":
                    return new StringVal(cmRecv.Method.Name);
                case "get_IsStatic":
                    return new IntVal(cmRecv.Method.IsStatic ? 1 : 0);
                case "get_IsPublic":
                    return new IntVal((cmRecv.Method.Attributes & MethodAttributes.MemberAccessMask) == MethodAttributes.Public ? 1 : 0);
                case "get_IsPrivate":
                    return new IntVal((cmRecv.Method.Attributes & MethodAttributes.MemberAccessMask) == MethodAttributes.Private ? 1 : 0);
                case "get_IsVirtual":
                    return new IntVal(cmRecv.Method.IsVirtual ? 1 : 0);
                case "get_IsAbstract":
                    return new IntVal(cmRecv.Method.IsAbstract ? 1 : 0);
                case "get_IsConstructor":
                    return new IntVal(cmRecv.Method.IsConstructor ? 1 : 0);
                case "get_IsGenericMethod":
                case "get_IsGenericMethodDefinition":
                case "get_ContainsGenericParameters":
                    return new IntVal(cmRecv.Method.GenericArity > 0 ? 1 : 0);
                case "get_ReturnType":
                    return new TypeVal(cmRecv.Method.ReturnType.Substitute(cmRecv.EffectiveTypeArguments, cmRecv.GenericMethodArguments));
                case "get_DeclaringType":
                    return new TypeVal(new TypeSig(TypeSigKind.Named, cmRecv.DefiningAssembly.ShortAssemblyName, cmRecv.Method.DeclaringType.FullName));
                case "GetParameters":
                {
                    var paramList = new List<EvalValue>(cmRecv.Method.Parameters.Count);
                    for (var i = 0; i < cmRecv.Method.Parameters.Count; i++)
                    {
                        var p = cmRecv.Method.Parameters[i];
                        paramList.Add(new ParamInfoVal(
                            p.Name,
                            p.Type.Substitute(cmRecv.EffectiveTypeArguments, cmRecv.GenericMethodArguments),
                            i));
                    }
                    return new SequenceVal(paramList);
                }
                case "GetGenericArguments":
                {
                    var genList = new List<EvalValue>(cmRecv.Method.GenericArity);
                    for (var i = 0; i < cmRecv.Method.GenericArity; i++)
                    {
                        genList.Add(new TypeVal(new TypeSig(TypeSigKind.MethodParameter, null, $"!!{i}", GenericParameterIndex: i)));
                    }
                    return new SequenceVal(genList);
                }
                case "MakeGenericMethod":
                    if (poppedArgs is [TypeArrayVal cmGenArr] && TryUnwrapCompleteTypeArray(cmGenArr, out var cmGenTypes))
                    {
                        return cmRecv.Method.GenericArity == cmGenTypes.Count
                            ? cmRecv with { GenericMethodArguments = cmGenTypes }
                            : new DynamicVal("MakeGenericMethod type-argument count mismatch.");
                    }
                    return new DynamicVal("MakeGenericMethod called with non-constant type arguments.");
            }
        }

        // 8B. ParamInfoVal inspection inside LINQ predicates (ParameterInfo)
        if (receiver is ParamInfoVal paramRecv)
        {
            switch (methodName)
            {
                case "get_Name":
                    return new StringVal(paramRecv.Name);
                case "get_ParameterType":
                    return new TypeVal(paramRecv.ParameterType);
                case "get_Position":
                    return new IntVal(paramRecv.Position);
            }
        }

        // 8C. SequenceVal collection accessors (List<T>.Count, List<T>[i], Array.Length)
        if (receiver is SequenceVal seqRecv)
        {
            if (methodName is "get_Count" or "get_Length")
            {
                return new IntVal(seqRecv.Elements.Count);
            }

            if (methodName == "get_Item" && poppedArgs is [IntVal itemIdx])
            {
                return (uint)itemIdx.Value < (uint)seqRecv.Elements.Count
                    ? seqRecv.Elements[(int)itemIdx.Value]
                    : new DynamicVal("Sequence index out of bounds in GetTargetMethod().");
            }
        }

        // 8D. PropertyInfo.GetGetMethod / get_GetMethod / GetSetMethod / get_SetMethod
        if (receiver is PropertyVal propVal &&
            declaringTypeName is "System.Reflection.PropertyInfo")
        {
            if (methodName is "GetGetMethod" or "get_GetMethod")
            {
                return new MethodQueryVal(new PatchTargetQuery(
                    propVal.DeclaringType,
                    TargetMemberKind.PropertyGetter,
                    propVal.PropertyName,
                    ExplicitBindingFlags: propVal.ExplicitBindingFlags,
                    NormalizedToDeclaredMember: propVal.NormalizedToDeclaredMember));
            }

            if (methodName is "GetSetMethod" or "get_SetMethod")
            {
                return new MethodQueryVal(new PatchTargetQuery(
                    propVal.DeclaringType,
                    TargetMemberKind.PropertySetter,
                    propVal.PropertyName,
                    ExplicitBindingFlags: propVal.ExplicitBindingFlags,
                    NormalizedToDeclaredMember: propVal.NormalizedToDeclaredMember));
            }
        }

        // 9. MethodInfo.MakeGenericMethod(params Type[]) on unresolved/deferred query
        if (methodName == "MakeGenericMethod")
        {
            if (receiver is MethodQueryVal mqVal)
            {
                return poppedArgs is [TypeArrayVal genArr] && TryUnwrapCompleteTypeArray(genArr, out var genMethodTypes)
                    ? new MethodQueryVal(mqVal.Query with { GenericMethodArguments = genMethodTypes })
                    : new DynamicVal("MakeGenericMethod called with non-constant type arguments.");
            }

            if (receiver is MissingMethodVal mmVal)
            {
                return poppedArgs is [TypeArrayVal genArr] && TryUnwrapCompleteTypeArray(genArr, out var genMethodTypes)
                    ? new MissingMethodVal(mmVal.AttemptedQuery with { GenericMethodArguments = genMethodTypes })
                    : new DynamicVal("MakeGenericMethod called with non-constant type arguments.");
            }
        }

        // 9b. HarmonyLib.GeneralExtensions.GetDeclaredMember<T>(T member) normalizes ReflectedType == DeclaringType
        if (methodName == "GetDeclaredMember")
        {
            var argVal = receiver ?? (poppedArgs.Length == 1 ? poppedArgs[0] : null);
            if (argVal is MethodQueryVal declMq)
            {
                return new MethodQueryVal(declMq.Query with { NormalizedToDeclaredMember = true });
            }

            if (argVal is ConcreteMethodVal declCm)
            {
                return new MethodQueryVal(declCm.ToQuery() with { NormalizedToDeclaredMember = true });
            }

            if (argVal is PropertyVal declProp)
            {
                return declProp with { NormalizedToDeclaredMember = true };
            }
        }

        // 10. System.Linq.Enumerable static query operators over SequenceVal
        if (declaringTypeName == "System.Linq.Enumerable")
        {
            return EvaluateLinqCall(modAssembly, methodName, poppedArgs, depth, state);
        }

        // 11. Local static helper call inside the same mod assembly (bounded depth + active cycle guard)
        if (!localMethodDef.IsNil && isStatic && depth < MaxCallDepth)
        {
            return SimulateMethod(
                modAssembly,
                localMethodDef,
                instanceReceiver: null,
                poppedArgs,
                depth + 1,
                MaxMethodInstructions,
                state,
                declaringTypeArgs: calleeDeclaringTypeArgs,
                methodTypeArgs: methodSpecGenericArgs);
        }

        return new DynamicVal($"Dynamic call to {declaringTypeName}.{methodName}().");
    }

    private static IReadOnlyList<TypeSig> SubstituteTypeArgList(
        IReadOnlyList<TypeSig> rawArgs,
        IReadOnlyList<TypeSig>? callerTypeArgs,
        IReadOnlyList<TypeSig>? callerMethodArgs)
    {
        if (rawArgs.Count == 0)
        {
            return [];
        }

        if (callerTypeArgs is null && callerMethodArgs is null)
        {
            return rawArgs;
        }

        var result = new TypeSig[rawArgs.Count];
        for (var i = 0; i < rawArgs.Count; i++)
        {
            result[i] = rawArgs[i].Substitute(callerTypeArgs, callerMethodArgs);
        }

        return result;
    }

    private static bool TryResolveLocalStaticGenericHelper(
        InteropAssemblyIndex modAssembly,
        string localTypeFullName,
        string methodName,
        int genericArity,
        IReadOnlyList<TypeSig> refParamTypes,
        out MethodDefinitionHandle handle)
    {
        handle = default;
        var localType = modAssembly.FindType(localTypeFullName);
        if (localType is null)
        {
            return false;
        }

        var candidates = localType.FindMethods(methodName)
            .Where(m => m.IsStatic && m.GenericArity == genericArity && m.Parameters.Count == refParamTypes.Count)
            .ToList();

        if (candidates.Count == 1)
        {
            handle = candidates[0].Handle;
            return true;
        }

        if (candidates.Count > 1)
        {
            var exactMatches = candidates
                .Where(m =>
                {
                    for (var i = 0; i < refParamTypes.Count; i++)
                    {
                        if (!TypeSig.MatchesNormalized(m.Parameters[i].Type, refParamTypes[i]))
                        {
                            return false;
                        }
                    }

                    return true;
                })
                .ToList();

            if (exactMatches.Count == 1)
            {
                handle = exactMatches[0].Handle;
                return true;
            }
        }

        return false;
    }

    private static EvalValue EvaluateLinqCall(
        InteropAssemblyIndex modAssembly,
        string methodName,
        EvalValue[] args,
        int depth,
        SimulationState state)
    {
        if (args.Length == 0 || args[0] is not SequenceVal seq)
        {
            return new DynamicVal($"Dynamic source passed to Enumerable.{methodName}().");
        }

        if (args.Length == 1)
        {
            return methodName switch
            {
                "First" => seq.Elements.Count > 0
                    ? seq.Elements[0]
                    : new DynamicVal("Static LINQ First() matched 0 elements."),
                "FirstOrDefault" => seq.Elements.Count > 0
                    ? seq.Elements[0]
                    : new NullVal(),
                "Single" => seq.Elements.Count == 1
                    ? seq.Elements[0]
                    : new DynamicVal($"Static LINQ Single() matched {seq.Elements.Count} elements."),
                "SingleOrDefault" => seq.Elements.Count == 0
                    ? new NullVal()
                    : seq.Elements.Count == 1
                        ? seq.Elements[0]
                        : new DynamicVal($"Static LINQ SingleOrDefault() matched {seq.Elements.Count} elements."),
                "Any" => new IntVal(seq.Elements.Count > 0 ? 1 : 0),
                "Count" => new IntVal(seq.Elements.Count),
                "ToArray" or "ToList" or "AsEnumerable" => seq,
                _ => new DynamicVal($"Unsupported LINQ operator Enumerable.{methodName}()."),
            };
        }

        if (args.Length != 2 || args[1] is not DelegateVal predicate || depth >= MaxCallDepth)
        {
            return new DynamicVal($"Unsupported predicate passed to Enumerable.{methodName}().");
        }

        switch (methodName)
        {
            case "Where":
            {
                var filtered = new List<EvalValue>();
                foreach (var element in seq.Elements)
                {
                    if (!TryInvokeBooleanPredicate(modAssembly, predicate, element, depth, state, out var keep, out var predErr))
                    {
                        return predErr!;
                    }
                    if (keep)
                    {
                        filtered.Add(element);
                    }
                }
                return new SequenceVal(filtered);
            }

            case "First":
            case "FirstOrDefault":
            {
                foreach (var element in seq.Elements)
                {
                    if (!TryInvokeBooleanPredicate(modAssembly, predicate, element, depth, state, out var matched, out var predErr))
                    {
                        return predErr!;
                    }
                    if (matched)
                    {
                        return element;
                    }
                }

                return methodName == "FirstOrDefault"
                    ? new NullVal()
                    : new DynamicVal("Static LINQ First() predicate matched 0 candidates.");
            }

            case "Single":
            case "SingleOrDefault":
            {
                EvalValue? uniqueMatch = null;
                foreach (var element in seq.Elements)
                {
                    if (!TryInvokeBooleanPredicate(modAssembly, predicate, element, depth, state, out var matched, out var predErr))
                    {
                        return predErr!;
                    }
                    if (matched)
                    {
                        if (uniqueMatch is not null)
                        {
                            return new DynamicVal($"Static LINQ {methodName}() predicate matched multiple candidates.");
                        }
                        uniqueMatch = element;
                    }
                }

                if (uniqueMatch is not null)
                {
                    return uniqueMatch;
                }

                return methodName == "SingleOrDefault"
                    ? new NullVal()
                    : new DynamicVal("Static LINQ Single() predicate matched 0 candidates.");
            }

            case "Any":
            {
                foreach (var element in seq.Elements)
                {
                    if (!TryInvokeBooleanPredicate(modAssembly, predicate, element, depth, state, out var matched, out var predErr))
                    {
                        return predErr!;
                    }
                    if (matched)
                    {
                        return new IntVal(1);
                    }
                }
                return new IntVal(0);
            }

            case "Count":
            {
                var count = 0;
                foreach (var element in seq.Elements)
                {
                    if (!TryInvokeBooleanPredicate(modAssembly, predicate, element, depth, state, out var matched, out var predErr))
                    {
                        return predErr!;
                    }
                    if (matched)
                    {
                        count++;
                    }
                }
                return new IntVal(count);
            }

            default:
                return new DynamicVal($"Unsupported LINQ operator Enumerable.{methodName}().");
        }
    }

    private static bool TryInvokeBooleanPredicate(
        InteropAssemblyIndex modAssembly,
        DelegateVal predicate,
        EvalValue element,
        int depth,
        SimulationState state,
        out bool matched,
        out DynamicVal? error)
    {
        var mr = modAssembly.MetadataReader;
        var predMd = mr.GetMethodDefinition(predicate.MethodHandle);
        var predSig = predMd.DecodeSignature(modAssembly.SignatureProvider, default);
        if (predSig.ParameterTypes.Length != 1)
        {
            matched = false;
            error = new DynamicVal($"Unsupported LINQ predicate parameter count ({predSig.ParameterTypes.Length}).");
            return false;
        }

        var result = SimulateMethod(
            modAssembly,
            predicate.MethodHandle,
            instanceReceiver: predicate.Target,
            args: [element],
            depth: depth + 1,
            maxMethodSteps: MaxPredicateInstructions,
            state);

        if (result is IntVal iv)
        {
            matched = iv.Value != 0;
            error = null;
            return true;
        }

        matched = false;
        error = result as DynamicVal ?? new DynamicVal("Static LINQ predicate returned a non-boolean value.");
        return false;
    }

    private static EvalValue EnumerateMethodsInUniverse(
        SimulationState state,
        TypeSig targetTypeSig,
        BindingFlags flags)
    {
        if (state.Universe is null)
        {
            return new DynamicVal("Static GetMethods() resolution requires --spt-dir interop assemblies.");
        }

        var curType = state.Universe.ResolveType(targetTypeSig.AssemblyName, targetTypeSig.FullName, out var curAsm);
        if (curType is null || curAsm is null)
        {
            return new DynamicVal($"Target type '{targetTypeSig.ToDisplayString()}' could not be resolved for GetMethods().");
        }

        var list = new List<EvalValue>();
        var depth = 0;
        var declaredOnly = (flags & BindingFlags.DeclaredOnly) != 0;
        var visitedTypes = new HashSet<(string Assembly, string FullName)>();
        var occupiedVirtualSlots = new HashSet<string>(StringComparer.Ordinal);
        var curTypeArgs = targetTypeSig.GenericArguments;

        while (curType is not null && curAsm is not null && depth < MaxTypeHierarchyDepth)
        {
            if (!visitedTypes.Add((curAsm.ShortAssemblyName, curType.FullName)))
            {
                break;
            }

            var isInherited = depth > 0;
            foreach (var method in curType.AllMethods)
            {
                if (method.IsConstructor)
                {
                    continue;
                }

                string? virtualSlotKey = null;
                var isNewVirtualSlot = false;
                if (method.IsVirtual)
                {
                    virtualSlotKey = BuildVirtualSlotKey(method, curTypeArgs);
                    isNewVirtualSlot = (method.Attributes & MethodAttributes.VtableLayoutMask) == MethodAttributes.NewSlot;
                    if (isInherited && occupiedVirtualSlots.Contains(virtualSlotKey))
                    {
                        if (isNewVirtualSlot)
                        {
                            occupiedVirtualSlots.Remove(virtualSlotKey);
                        }
                        continue;
                    }
                }

                if (virtualSlotKey is not null && !isNewVirtualSlot)
                {
                    occupiedVirtualSlots.Add(virtualSlotKey);
                }

                if (!PatchSafetyAnalyzer.MatchesMethodBindingFlags(method, flags, isInherited))
                {
                    continue;
                }

                if (list.Count >= MaxSequenceElements)
                {
                    return new DynamicVal($"Type '{targetTypeSig.ToDisplayString()}' exceeded static GetMethods() candidate bound ({MaxSequenceElements}).");
                }

                list.Add(new ConcreteMethodVal(targetTypeSig, curAsm, method, DeclaringTypeArguments: curTypeArgs, ExplicitBindingFlags: flags));
            }

            depth++;
            if (declaredOnly || curType.BaseType is null)
            {
                break;
            }

            var substitutedBase = curType.BaseType.Substitute(curTypeArgs, null);
            curTypeArgs = substitutedBase.GenericArguments;
            curType = state.Universe.ResolveType(substitutedBase.AssemblyName, substitutedBase.FullName, out curAsm);
        }

        return new SequenceVal(list);
    }

    private static string BuildVirtualSlotKey(IndexedMethod method, IReadOnlyList<TypeSig>? declaringTypeArgs)
    {
        if (method.Parameters.Count == 0)
        {
            return $"{method.Name}`{method.GenericArity}()";
        }

        var paramSigs = string.Join(
            ",",
            method.Parameters.Select(p => p.Type.Substitute(declaringTypeArgs, null).ToDisplayString()));
        return $"{method.Name}`{method.GenericArity}({paramSigs})";
    }

    private static EvalValue EnumerateNestedTypesInUniverse(
        SimulationState state,
        TypeSig targetTypeSig,
        BindingFlags flags)
    {
        if (state.Universe is null)
        {
            return new DynamicVal("Static GetNestedTypes() resolution requires --spt-dir interop assemblies.");
        }

        var parentType = state.Universe.ResolveType(targetTypeSig.AssemblyName, targetTypeSig.FullName, out var definingAsm);
        if (parentType is null || definingAsm is null)
        {
            return new DynamicVal($"Target type '{targetTypeSig.ToDisplayString()}' could not be resolved for GetNestedTypes().");
        }

        var nestedTypes = definingAsm.GetDirectNestedTypes(parentType, flags);
        if (nestedTypes.Count > MaxSequenceElements)
        {
            return new DynamicVal($"Type '{targetTypeSig.ToDisplayString()}' exceeded static GetNestedTypes() candidate bound ({MaxSequenceElements}).");
        }

        var elements = new List<EvalValue>(nestedTypes.Count);
        foreach (var nested in nestedTypes)
        {
            elements.Add(new TypeVal(new TypeSig(TypeSigKind.Named, definingAsm.ShortAssemblyName, nested.FullName)));
        }

        return new SequenceVal(elements);
    }

    private static EvalValue ResolveOrWrapMethodQuery(SimulationState state, PatchTargetQuery query)
    {
        if (state.Universe is null || query.Kind == TargetMemberKind.ByNativeName)
        {
            return new MethodQueryVal(query);
        }

        if (PatchSafetyAnalyzer.TryResolveStaticQueryInUniverse(
                state.Universe,
                query,
                out var defAsm,
                out var targetMethod,
                out var effectiveDeclaringTypeArgs) &&
            defAsm is not null &&
            targetMethod is not null)
        {
            return new ConcreteMethodVal(
                query.TargetType,
                defAsm,
                targetMethod,
                query.GenericMethodArguments,
                effectiveDeclaringTypeArgs,
                query.ExplicitBindingFlags);
        }

        return new MissingMethodVal(query);
    }

    private static BindingFlags? ExtractOptionalBindingFlags(IReadOnlyList<TypeSig> paramTypes, EvalValue[] args)
    {
        for (var i = 0; i < paramTypes.Count && i < args.Length; i++)
        {
            if (paramTypes[i].FullName == "System.Reflection.BindingFlags" && args[i] is IntVal iv)
            {
                return (BindingFlags)(int)iv.Value;
            }
        }

        return null;
    }

    private static EvalValue EvaluateStringEquals(EvalValue? receiver, EvalValue[] args)
    {
        if (receiver is StringVal recvStr && args.Length is 1 or 2)
        {
            if (IsNullLike(args[0]))
            {
                return new IntVal(0);
            }
            if (args[0] is StringVal otherStr)
            {
                var cmp = ExtractStringComparison(args, startIndex: 1);
                return new IntVal(string.Equals(recvStr.Value, otherStr.Value, cmp) ? 1 : 0);
            }
        }
        else if (receiver is null && args.Length is 2 or 3)
        {
            if (IsNullLike(args[0]) && IsNullLike(args[1]))
            {
                return new IntVal(1);
            }
            if (IsNullLike(args[0]) || IsNullLike(args[1]))
            {
                return new IntVal(0);
            }
            if (args[0] is StringVal a && args[1] is StringVal b)
            {
                var cmp = ExtractStringComparison(args, startIndex: 2);
                return new IntVal(string.Equals(a.Value, b.Value, cmp) ? 1 : 0);
            }
        }

        return new DynamicVal("Dynamic arguments to String.Equals().");
    }

    private static StringComparison ExtractStringComparison(EvalValue[] args, int startIndex)
    {
        if (startIndex < args.Length &&
            args[startIndex] is IntVal iv &&
            Enum.IsDefined(typeof(StringComparison), (int)iv.Value))
        {
            return (StringComparison)(int)iv.Value;
        }

        return StringComparison.Ordinal;
    }

    private static string ExtractReflectionTypeShortName(TypeSig sig)
    {
        var fullName = sig.FullName;
        var plusIdx = fullName.LastIndexOf('+');
        if (plusIdx >= 0 && plusIdx + 1 < fullName.Length)
        {
            return fullName[(plusIdx + 1)..];
        }

        var dotIdx = fullName.LastIndexOf('.');
        return dotIdx >= 0 && dotIdx + 1 < fullName.Length
            ? fullName[(dotIdx + 1)..]
            : fullName;
    }

    private static string ExtractReflectionTypeNamespace(TypeSig sig)
    {
        var fullName = sig.UnwrapByRef().FullName;
        var plusIdx = fullName.IndexOf('+');
        var topLevel = plusIdx >= 0 ? fullName[..plusIdx] : fullName;
        var dotIdx = topLevel.LastIndexOf('.');
        return dotIdx > 0 ? topLevel[..dotIdx] : string.Empty;
    }

    private static EvalValue EvaluateAccessToolsCall(string methodName, EvalValue[] args, SimulationState state)
    {
        // AccessTools.Method(string typeColonMethodName, Type[]?, Type[]?)
        if (methodName is "Method" or "DeclaredMethod" && args.Length >= 1 && args[0] is StringVal colonStr)
        {
            var colonIdx = colonStr.Value.LastIndexOf(':');
            if (colonIdx > 0 && colonIdx + 1 < colonStr.Value.Length)
            {
                var typePart = colonStr.Value[..colonIdx];
                var memberPart = colonStr.Value[(colonIdx + 1)..];
                IReadOnlyList<TypeSig>? pTypes = null;
                if (args.Length >= 2 && args[1] is TypeArrayVal pArr)
                {
                    if (!TryUnwrapCompleteTypeArray(pArr, out var u1))
                    {
                        return new DynamicVal($"Dynamic Type[] parameters in AccessTools.{methodName}().");
                    }
                    pTypes = u1;
                }
                IReadOnlyList<TypeSig>? gTypes = null;
                if (args.Length >= 3 && args[2] is TypeArrayVal gArr)
                {
                    if (!TryUnwrapCompleteTypeArray(gArr, out var u2))
                    {
                        return new DynamicVal($"Dynamic generic Type[] arguments in AccessTools.{methodName}().");
                    }
                    gTypes = u2;
                }
                BindingFlags? flags = methodName == "DeclaredMethod" ? AllDeclaredMethodsFlags : null;
                return ResolveOrWrapMethodQuery(
                    state,
                    new PatchTargetQuery(
                        new TypeSig(TypeSigKind.Named, null, typePart),
                        TargetMemberKind.NormalMethod,
                        memberPart,
                        pTypes,
                        gTypes,
                        ExplicitBindingFlags: flags));
            }
            return new DynamicVal($"Unrecognized AccessTools.{methodName} string '{colonStr.Value}'.");
        }

        if (args.Length == 0 || args[0] is not TypeVal targetTv)
        {
            return new DynamicVal($"Dynamic target Type passed to AccessTools.{methodName}().");
        }

        switch (methodName)
        {
            case "GetDeclaredMethods":
                return EnumerateMethodsInUniverse(state, targetTv.Type, AllDeclaredMethodsFlags);

            case "InnerTypes":
                return EnumerateNestedTypesInUniverse(state, targetTv.Type, BindingFlags.Public | BindingFlags.NonPublic);

            case "Inner":
                if (args.Length >= 2 && args[1] is StringVal innerName)
                {
                    var seq = EnumerateNestedTypesInUniverse(state, targetTv.Type, BindingFlags.Public | BindingFlags.NonPublic);
                    if (seq is DynamicVal dvInner)
                    {
                        return dvInner;
                    }
                    if (seq is SequenceVal nestedSeq)
                    {
                        var hit = nestedSeq.Elements
                            .OfType<TypeVal>()
                            .FirstOrDefault(t => ExtractReflectionTypeShortName(t.Type) == innerName.Value);
                        return hit is not null ? hit : new NullVal();
                    }
                    return new NullVal();
                }
                return new DynamicVal("Non-constant nested type name in AccessTools.Inner().");

            case "Method":
            case "DeclaredMethod":
            {
                if (args.Length < 2 || args[1] is not StringVal mName)
                {
                    return new DynamicVal($"Non-constant method name in AccessTools.{methodName}().");
                }

                IReadOnlyList<TypeSig>? pTypes = null;
                if (args.Length >= 3 && args[2] is TypeArrayVal pArr)
                {
                    if (!TryUnwrapCompleteTypeArray(pArr, out var unwrapped))
                    {
                        return new DynamicVal("Dynamic Type[] parameters in AccessTools.Method().");
                    }
                    pTypes = unwrapped;
                }

                IReadOnlyList<TypeSig>? gTypes = null;
                if (args.Length >= 4 && args[3] is TypeArrayVal gArr)
                {
                    if (!TryUnwrapCompleteTypeArray(gArr, out var unwrappedG))
                    {
                        return new DynamicVal("Dynamic generic Type[] arguments in AccessTools.Method().");
                    }
                    gTypes = unwrappedG;
                }

                BindingFlags? flags = methodName == "DeclaredMethod" ? AllDeclaredMethodsFlags : null;
                return ResolveOrWrapMethodQuery(
                    state,
                    new PatchTargetQuery(
                        targetTv.Type,
                        TargetMemberKind.NormalMethod,
                        mName.Value,
                        pTypes,
                        gTypes,
                        ExplicitBindingFlags: flags));
            }

            case "PropertyGetter":
            case "DeclaredPropertyGetter":
                return args.Length >= 2 && args[1] is StringVal pgName
                    ? new MethodQueryVal(new PatchTargetQuery(
                        targetTv.Type,
                        TargetMemberKind.PropertyGetter,
                        pgName.Value,
                        ExplicitBindingFlags: methodName == "DeclaredPropertyGetter" ? AllDeclaredMethodsFlags : null))
                    : new DynamicVal($"Non-constant property name in AccessTools.{methodName}().");

            case "PropertySetter":
            case "DeclaredPropertySetter":
                return args.Length >= 2 && args[1] is StringVal psName
                    ? new MethodQueryVal(new PatchTargetQuery(
                        targetTv.Type,
                        TargetMemberKind.PropertySetter,
                        psName.Value,
                        ExplicitBindingFlags: methodName == "DeclaredPropertySetter" ? AllDeclaredMethodsFlags : null))
                    : new DynamicVal($"Non-constant property name in AccessTools.{methodName}().");

            case "Property":
            case "DeclaredProperty":
            {
                var isDeclaredProp = methodName == "DeclaredProperty";
                return args.Length >= 2 && args[1] is StringVal propName
                    ? new PropertyVal(
                        targetTv.Type,
                        propName.Value,
                        ExplicitBindingFlags: isDeclaredProp ? AllDeclaredMethodsFlags : null,
                        NormalizedToDeclaredMember: isDeclaredProp)
                    : new DynamicVal($"Non-constant property name in AccessTools.{methodName}().");
            }

            case "Constructor":
            case "DeclaredConstructor":
            {
                IReadOnlyList<TypeSig>? cParams = null;
                if (args.Length >= 2)
                {
                    if (args[1] is TypeArrayVal cArr)
                    {
                        if (!TryUnwrapCompleteTypeArray(cArr, out var unwrapped))
                        {
                            return new DynamicVal("Dynamic Type[] parameters in AccessTools.Constructor().");
                        }
                        cParams = unwrapped;
                    }
                    else if (!IsNullLike(args[1]))
                    {
                        return new DynamicVal("Dynamic Type[] parameters in AccessTools.Constructor().");
                    }
                }

                var isStaticCtor = args.Length >= 3 && args[2] is IntVal iv && iv.Value != 0;
                // AccessTools.Constructor / DeclaredConstructor coerce omitted or null parameters to Type.EmptyTypes (.ctor()).
                var effectiveCtorParams = !isStaticCtor && cParams is null
                    ? Array.Empty<TypeSig>()
                    : cParams;
                return ResolveOrWrapMethodQuery(
                    state,
                    new PatchTargetQuery(
                        targetTv.Type,
                        isStaticCtor ? TargetMemberKind.StaticConstructor : TargetMemberKind.Constructor,
                        isStaticCtor ? ".cctor" : ".ctor",
                        effectiveCtorParams));
            }

            default:
                return new DynamicVal($"Dynamic reflection call AccessTools.{methodName}().");
        }
    }

    internal static TypeSig ParseSerializedTypeName(string raw)
    {
        var bracketDepth = 0;
        var splitComma = -1;
        for (var i = 0; i < raw.Length; i++)
        {
            var ch = raw[i];
            if (ch == '[') bracketDepth++;
            else if (ch == ']') bracketDepth--;
            else if (ch == ',' && bracketDepth == 0)
            {
                splitComma = i;
                break;
            }
        }

        var typeExpr = (splitComma >= 0 ? raw[..splitComma] : raw).Trim();
        string? asmHint = null;
        if (splitComma >= 0)
        {
            var normalizedAsm = MethodAddressDb.NormalizeShortAssemblyName(raw[(splitComma + 1)..]);
            asmHint = string.IsNullOrWhiteSpace(normalizedAsm) ? null : normalizedAsm;
        }

        return ParseTypeExpression(typeExpr, asmHint);
    }

    private static TypeSig ParseTypeExpression(string typeExpr, string? asmHint)
    {
        typeExpr = typeExpr.Trim();

        if (typeExpr.EndsWith('&') && typeExpr.Length > 1)
        {
            var elem = ParseTypeExpression(typeExpr[..^1], asmHint);
            return new TypeSig(TypeSigKind.ByRef, elem.AssemblyName, $"{elem.FullName}&", elem);
        }

        if (typeExpr.EndsWith('*') && typeExpr.Length > 1)
        {
            var elem = ParseTypeExpression(typeExpr[..^1], asmHint);
            return new TypeSig(TypeSigKind.UnmanagedPointer, elem.AssemblyName, $"{elem.FullName}*", elem, IsValueTypeHint: true);
        }

        if (TrySplitTrailingArrayRankSuffix(typeExpr, out var elementExpr, out var rankSuffix))
        {
            var elem = ParseTypeExpression(elementExpr, asmHint);
            return new TypeSig(TypeSigKind.Array, elem.AssemblyName, $"{elem.FullName}{rankSuffix}", elem);
        }

        var openBracket = typeExpr.IndexOf("[[", StringComparison.Ordinal);
        if (openBracket > 0 && typeExpr.EndsWith("]]", StringComparison.Ordinal))
        {
            var genericDefName = typeExpr[..openBracket].Trim();
            var inner = typeExpr[(openBracket + 1)..^1]; // "[Arg1],[Arg2]"
            var genericArgs = SplitBracketedGenericArguments(inner);
            if (genericArgs.Count > 0)
            {
                var baseNamed = new TypeSig(TypeSigKind.Named, asmHint, genericDefName);
                return new TypeSig(TypeSigKind.GenericInstantiation, asmHint, genericDefName, baseNamed, genericArgs);
            }
        }

        return new TypeSig(TypeSigKind.Named, asmHint, StripGenericBracketArgs(typeExpr));
    }

    private static bool TrySplitTrailingArrayRankSuffix(string typeExpr, out string elementExpr, out string rankSuffix)
    {
        elementExpr = string.Empty;
        rankSuffix = string.Empty;
        if (typeExpr.Length < 3 || typeExpr[^1] != ']')
        {
            return false;
        }

        var cursor = typeExpr.Length - 2;
        while (cursor > 0 && typeExpr[cursor] == ',')
        {
            cursor--;
        }

        if (cursor <= 0 || typeExpr[cursor] != '[' || typeExpr[cursor - 1] == '[')
        {
            return false;
        }

        elementExpr = typeExpr[..cursor];
        rankSuffix = typeExpr[cursor..];
        return true;
    }

    private static List<TypeSig> SplitBracketedGenericArguments(string inner)
    {
        var args = new List<TypeSig>();
        var depth = 0;
        var currentStart = -1;
        for (var i = 0; i < inner.Length; i++)
        {
            var ch = inner[i];
            if (ch == '[')
            {
                if (depth == 0)
                {
                    currentStart = i + 1;
                }
                depth++;
            }
            else if (ch == ']')
            {
                depth--;
                if (depth == 0 && currentStart >= 0)
                {
                    args.Add(ParseSerializedTypeName(inner[currentStart..i]));
                    currentStart = -1;
                }
            }
        }

        return args;
    }

    private static string StripGenericBracketArgs(string typeName)
    {
        var bracket = typeName.IndexOf('[', StringComparison.Ordinal);
        return bracket > 0 ? typeName[..bracket] : typeName;
    }

    private static bool TryUnwrapCompleteTypeArray(TypeArrayVal arr, out IReadOnlyList<TypeSig> types)
    {
        var list = new List<TypeSig>(arr.Elements.Count);
        foreach (var el in arr.Elements)
        {
            if (el is null)
            {
                types = [];
                return false;
            }
            list.Add(el);
        }

        types = list;
        return true;
    }

    private static string ResolveMemberRefParentName(MetadataReader mr, InteropAssemblyIndex modAssembly, EntityHandle parent)
    {
        return parent.Kind switch
        {
            HandleKind.TypeReference => MetadataNameHelper.GetTypeReferenceIdentity(mr, modAssembly.ShortAssemblyName, (TypeReferenceHandle)parent).FullName,
            HandleKind.TypeDefinition => MetadataNameHelper.GetTypeDefinitionFullName(mr, (TypeDefinitionHandle)parent),
            HandleKind.TypeSpecification => mr.GetTypeSpecification((TypeSpecificationHandle)parent).DecodeSignature(modAssembly.SignatureProvider, default).FullName,
            _ => string.Empty,
        };
    }

    private static EvalValue PopOrDynamic(Stack<EvalValue> stack, string context) =>
        stack.Count > 0 ? stack.Pop() : new DynamicVal($"Stack underflow ({context}).");

    private static bool TryDecodeLdcI4(IlInstruction inst, out int value)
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

    private static bool TryDecodeLdloc(IlInstruction inst, out int index)
    {
        var op = inst.OpCode;
        if (op == OpCodes.Ldloc_0) { index = 0; return true; }
        if (op == OpCodes.Ldloc_1) { index = 1; return true; }
        if (op == OpCodes.Ldloc_2) { index = 2; return true; }
        if (op == OpCodes.Ldloc_3) { index = 3; return true; }
        if (op == OpCodes.Ldloc_S || op == OpCodes.Ldloc) { index = inst.OperandInt32; return true; }
        index = 0;
        return false;
    }

    private static bool TryDecodeStloc(IlInstruction inst, out int index)
    {
        var op = inst.OpCode;
        if (op == OpCodes.Stloc_0) { index = 0; return true; }
        if (op == OpCodes.Stloc_1) { index = 1; return true; }
        if (op == OpCodes.Stloc_2) { index = 2; return true; }
        if (op == OpCodes.Stloc_3) { index = 3; return true; }
        if (op == OpCodes.Stloc_S || op == OpCodes.Stloc) { index = inst.OperandInt32; return true; }
        index = 0;
        return false;
    }

    private static bool TryDecodeLdarg(IlInstruction inst, out int index)
    {
        var op = inst.OpCode;
        if (op == OpCodes.Ldarg_0) { index = 0; return true; }
        if (op == OpCodes.Ldarg_1) { index = 1; return true; }
        if (op == OpCodes.Ldarg_2) { index = 2; return true; }
        if (op == OpCodes.Ldarg_3) { index = 3; return true; }
        if (op == OpCodes.Ldarg_S || op == OpCodes.Ldarg) { index = inst.OperandInt32; return true; }
        index = 0;
        return false;
    }
}
