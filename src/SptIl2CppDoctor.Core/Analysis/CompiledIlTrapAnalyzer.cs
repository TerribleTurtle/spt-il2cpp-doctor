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

    public static List<DoctorDiagnostic> Analyze(IReadOnlyList<string> assemblyPaths)
    {
        ArgumentNullException.ThrowIfNull(assemblyPaths);

        var diagnostics = new List<DoctorDiagnostic>();
        foreach (var assemblyPath in assemblyPaths)
        {
            if (string.IsNullOrWhiteSpace(assemblyPath) || !File.Exists(assemblyPath))
            {
                continue;
            }

            AnalyzeAssembly(Path.GetFullPath(assemblyPath), diagnostics);
        }

        return diagnostics;
    }

    private static void AnalyzeAssembly(string fullPath, List<DoctorDiagnostic> diagnostics)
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
}
