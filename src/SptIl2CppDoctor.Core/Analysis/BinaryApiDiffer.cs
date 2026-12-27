using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using SptIl2CppDoctor.Core.Metadata;
using SptIl2CppDoctor.Core.Models;

namespace SptIl2CppDoctor.Core.Analysis;

public static class BinaryApiDiffer
{
    private const int MaxHierarchyWalkDepth = 24;
    private const int MaxSurvivingOverloadsToShow = 3;

    private static readonly Dictionary<string, string> LegacyAssembliesAndFixes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["BepInEx"] = "Migrate from Mono BepInEx 5 to BepInEx.Unity.IL2CPP (6.0.0-be.*) on net10.0.",
        ["BepInEx.BaseLib"] = "Replace legacy BepInEx 5 / Mono 'BepInEx.BaseLib' with 'BepInEx.Unity.IL2CPP' (6.0.0-be.*) from nuget.sp-tushonka.com.",
        ["BepInEx.Unity.Mono"] = "Replace Mono 'BepInEx.Unity.Mono' with 'BepInEx.Unity.IL2CPP' (6.0.0-be.*) on net10.0.",
        ["BepInEx.Core"] = "Upgrade legacy 'BepInEx.Core' (< 6.0) to BepInEx 6 IL2CPP ('BepInEx.Unity.IL2CPP' 6.0.0-be.*).",
        ["spt-common"] = "Replace legacy SPT 4.1 'spt-common' reference with 'SPTushonka.Modules' from nuget.sp-tushonka.com.",
        ["spt-core"] = "Replace legacy SPT 4.1 'spt-core' reference with 'SPTushonka.Modules' from nuget.sp-tushonka.com.",
        ["spt-custom"] = "Replace legacy SPT 4.1 'spt-custom' reference with 'SPTushonka.Modules' from nuget.sp-tushonka.com.",
        ["spt-debugging"] = "Replace legacy SPT 4.1 'spt-debugging' reference with 'SPTushonka.Modules' from nuget.sp-tushonka.com.",
        ["spt-prepatch"] = "Replace legacy SPT 4.1 'spt-prepatch' reference with 'SPTushonka.Modules' from nuget.sp-tushonka.com.",
        ["spt-reflection"] = "Replace legacy SPT 4.1 'spt-reflection' reference with 'SPTushonka.Modules' from nuget.sp-tushonka.com.",
        ["spt-singleplayer"] = "Replace legacy SPT 4.1 'spt-singleplayer' reference with 'SPTushonka.Modules' from nuget.sp-tushonka.com.",
        ["SPT.Common"] = "Replace legacy 'SPT.Common' with 'SPTushonka.Common' (via SPTushonka.Modules).",
        ["SPT.Core"] = "Replace legacy 'SPT.Core' with 'SPTushonka.Core' (via SPTushonka.Modules).",
        ["SPT.Custom"] = "Replace legacy 'SPT.Custom' with 'SPTushonka.Custom' (via SPTushonka.Modules).",
        ["SPT.Debugging"] = "Replace legacy 'SPT.Debugging' with 'SPTushonka.Debugging' (via SPTushonka.Modules).",
        ["SPT.PrePatch"] = "Replace legacy 'SPT.PrePatch' with 'SPTushonka.Modules' from nuget.sp-tushonka.com.",
        ["SPT.Reflection"] = "Replace legacy 'SPT.Reflection' with 'SPTushonka.Reflection' (via SPTushonka.Modules).",
        ["SPT.SinglePlayer"] = "Replace legacy 'SPT.SinglePlayer' with 'SPTushonka.SinglePlayer' (via SPTushonka.Modules).",
        ["SPTarkov.Reflection"] = "Remove server-only 'SPTarkov.Reflection' (SPTushonka.Reflection on nuget.org is a server package!); reference client 'SPTushonka.Modules' from nuget.sp-tushonka.com.",
    };

    private static readonly Dictionary<string, string> LegacyFrameworkTypesAndFixes = new(StringComparer.Ordinal)
    {
        ["BepInEx.BaseUnityPlugin"] = "Inherit 'BepInEx.Unity.IL2CPP.BasePlugin' and override 'Load()' instead of Mono 'BaseUnityPlugin'.",
        ["BepInEx.Bootstrap.Chainloader"] = "Replace BepInEx 5 'Chainloader.PluginInfos' / 'Chainloader.DependencyErrors' with 'BepInEx.Unity.IL2CPP.IL2CPPChainloader.Instance.Plugins' / '.DependencyErrors' (and cast 'PluginInfo.Instance' to 'BasePlugin' to access 'Config').",
        ["SPT.Common.Utils.Json"] = "Replace removed 'SPT.Common.Utils.Json' with 'System.Text.Json.JsonSerializer'.",
        ["Aki.Common.Utils.Json"] = "Replace removed 'Aki.Common.Utils.Json' with 'System.Text.Json.JsonSerializer'.",
    };

    private static readonly HashSet<string> ObjectRootMethodNames = new(StringComparer.Ordinal)
    {
        "ToString",
        "GetHashCode",
        "Equals",
        "GetType",
        "Finalize",
        "MemberwiseClone",
    };

    private enum FieldLookupOutcome
    {
        Matched = 0,
        Missing = 1,
        TypeDrifted = 2,
    }

    private enum MethodLookupOutcome
    {
        Matched = 0,
        Missing = 1,
        SignatureDrifted = 2,
    }

    private readonly record struct FieldLookupResult(
        FieldLookupOutcome Outcome,
        TypeSig? ActualFieldType = null);

    private readonly record struct MethodLookupResult(
        MethodLookupOutcome Outcome,
        IReadOnlyList<string> SurvivingOverloads,
        int OmittedOverloadCount);

    private readonly record struct PendingCallerEntry(
        int DiagnosticIndex,
        EntityHandle Handle,
        string? TypeFullName);

    public static DoctorReport Analyze(
        IReadOnlyList<string> assemblyPaths,
        string spt5Dir,
        string? spt4Dir = null)
    {
        ArgumentNullException.ThrowIfNull(assemblyPaths);
        ArgumentException.ThrowIfNullOrWhiteSpace(spt5Dir);

        var extraDirs = assemblyPaths
            .Select(Path.GetDirectoryName)
            .Where(static d => !string.IsNullOrWhiteSpace(d))
            .Select(static d => d!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        using var universe = InteropUniverse.Open(spt5Dir, extraDirs, loadNativeMaps: false);
        var diagnostics = new List<DoctorDiagnostic>();

        foreach (var dllPath in assemblyPaths)
        {
            using var modAsm = InteropAssemblyIndex.Load(dllPath);
            AnalyzeSingleAssembly(modAsm, universe, diagnostics);
        }

        if (!string.IsNullOrWhiteSpace(spt4Dir))
        {
            SymbolAnchorMapper.EnrichDiagnostics(diagnostics, universe, spt4Dir);
        }

        return new DoctorReport(
            Command: "diff-api",
            ScannedAssemblies: assemblyPaths,
            Capabilities: universe.Capabilities,
            PatchResolution: null,
            Diagnostics: diagnostics,
            UpstreamBaseline: universe.UpstreamBaseline);
    }

    internal static DoctorReport Analyze(IReadOnlyList<string> assemblyPaths, InteropUniverse universe)
    {
        ArgumentNullException.ThrowIfNull(assemblyPaths);
        ArgumentNullException.ThrowIfNull(universe);

        var diagnostics = new List<DoctorDiagnostic>();
        foreach (var dllPath in assemblyPaths)
        {
            using var modAsm = InteropAssemblyIndex.Load(dllPath);
            AnalyzeSingleAssembly(modAsm, universe, diagnostics);
        }

        return new DoctorReport(
            Command: "diff-api",
            ScannedAssemblies: assemblyPaths,
            Capabilities: universe.Capabilities,
            PatchResolution: null,
            Diagnostics: diagnostics,
            UpstreamBaseline: universe.UpstreamBaseline);
    }

    private static void AnalyzeSingleAssembly(
        InteropAssemblyIndex modAsm,
        InteropUniverse universe,
        List<DoctorDiagnostic> diagnostics)
    {
        var mr = modAsm.MetadataReader;
        var strictTypeDrift = InteropAssemblyIndex.ReferencesIl2CppRuntime(mr);
        var legacyRefNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pendingCallers = new List<PendingCallerEntry>();

        // 1. Scan AssemblyReferences for legacy 4.1 / BepInEx 5 / server-only SPTarkov traps
        foreach (var asmRefHandle in mr.AssemblyReferences)
        {
            var asmRef = mr.GetAssemblyReference(asmRefHandle);
            var shortName = MethodAddressDb.NormalizeShortAssemblyName(mr.GetString(asmRef.Name));

            string? legacyFix = null;
            if (LegacyAssembliesAndFixes.TryGetValue(shortName, out var exactFix))
            {
                var requiresPreV6Version =
                    string.Equals(shortName, "BepInEx", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(shortName, "BepInEx.Core", StringComparison.OrdinalIgnoreCase);
                if (!requiresPreV6Version || asmRef.Version.Major < 6)
                {
                    legacyFix = exactFix;
                }
            }
            else if (shortName.StartsWith("Aki.", StringComparison.OrdinalIgnoreCase) ||
                     shortName.StartsWith("SPT.", StringComparison.OrdinalIgnoreCase) ||
                     shortName.StartsWith("spt-", StringComparison.OrdinalIgnoreCase))
            {
                legacyFix = "Migrate legacy SPT 3.x/4.x client reference to 'SPTushonka.Modules' (net10.0).";
            }
            else if (shortName.StartsWith("SPTarkov.", StringComparison.OrdinalIgnoreCase))
            {
                legacyFix = "Remove server-only 'SPTarkov.*' reference; client mods must reference 'SPTushonka.Modules' from nuget.sp-tushonka.com.";
            }

            if (legacyFix is not null && legacyRefNames.Add(shortName))
            {
                diagnostics.Add(new DoctorDiagnostic(
                    RuleId: RuleIds.LegacyFramework,
                    Severity: DiagnosticSeverity.Error,
                    Certainty: DiagnosticCertainty.ApiDiffHandoff,
                    Message: $"Assembly references legacy or incompatible framework '{shortName} ({asmRef.Version})'.",
                    RecommendedFix: legacyFix,
                    AssemblyName: modAsm.ShortAssemblyName,
                    AssemblyPath: modAsm.FilePath,
                    SourceType: null,
                    SourceMember: null,
                    TargetAssembly: shortName,
                    TargetType: null,
                    TargetMember: null));
            }
        }

        // 2. Scan TypeReferences for legacy framework types, MOVED_ASSEMBLY, and MISSING_TYPE
        var resolvedTypeRefs = new Dictionary<TypeReferenceHandle, IndexedType>();
        var missingTypeNames = new HashSet<string>(StringComparer.Ordinal);
        var reportedMovedTypes = new HashSet<string>(StringComparer.Ordinal);
        var reportedLegacyTypes = new HashSet<string>(StringComparer.Ordinal);

        foreach (var trHandle in mr.TypeReferences)
        {
            var (refAsm, fullName) = MetadataNameHelper.GetTypeReferenceIdentity(mr, modAsm.ShortAssemblyName, trHandle);

            if (LegacyFrameworkTypesAndFixes.TryGetValue(fullName, out var legacyTypeFix))
            {
                if (reportedLegacyTypes.Add(fullName))
                {
                    pendingCallers.Add(new PendingCallerEntry(diagnostics.Count, trHandle, fullName));
                    diagnostics.Add(new DoctorDiagnostic(
                        RuleId: RuleIds.LegacyFramework,
                        Severity: DiagnosticSeverity.Error,
                        Certainty: DiagnosticCertainty.ApiDiffHandoff,
                        Message: $"Assembly references legacy 4.1 framework type '{fullName}'.",
                        RecommendedFix: legacyTypeFix,
                        AssemblyName: modAsm.ShortAssemblyName,
                        AssemblyPath: modAsm.FilePath,
                        SourceType: null,
                        SourceMember: null,
                        TargetAssembly: refAsm,
                        TargetType: fullName,
                        TargetMember: null));
                }
                missingTypeNames.Add(fullName);
                continue;
            }

            if (refAsm is null || !ShouldDiffTargetAssembly(refAsm, modAsm.ShortAssemblyName, legacyRefNames, universe))
            {
                continue;
            }

            var sameAsmIndex = universe.TryGetAssembly(refAsm);
            if (sameAsmIndex is not null)
            {
                if (sameAsmIndex.FindType(fullName) is { } inPlaceType)
                {
                    resolvedTypeRefs[trHandle] = inPlaceType;
                    continue;
                }

                if (sameAsmIndex.TryGetForwardedAssembly(fullName, out var forwardedTargetAsm) &&
                    universe.TryGetAssembly(forwardedTargetAsm)?.FindType(fullName) is { } forwardedType)
                {
                    resolvedTypeRefs[trHandle] = forwardedType;
                    continue;
                }
            }

            // Search across all target SPT assemblies for moved types (e.g. Assembly-CSharp -> PlayerEnums / Diz.*)
            var relocatedType = universe.ResolveType(assemblyHint: null, fullName, out var newAsm);
            if (relocatedType is not null && newAsm is not null)
            {
                resolvedTypeRefs[trHandle] = relocatedType;
                if (!string.Equals(newAsm.ShortAssemblyName, refAsm, StringComparison.OrdinalIgnoreCase) &&
                    reportedMovedTypes.Add(fullName))
                {
                    pendingCallers.Add(new PendingCallerEntry(diagnostics.Count, trHandle, fullName));
                    diagnostics.Add(new DoctorDiagnostic(
                        RuleId: RuleIds.MovedAssembly,
                        Severity: DiagnosticSeverity.Warning,
                        Certainty: DiagnosticCertainty.ApiDiffHandoff,
                        Message: $"Type '{fullName}' moved from '{refAsm}' to '{newAsm.ShortAssemblyName}' in target SPT assemblies.",
                        RecommendedFix: $"Reference '{newAsm.ShortAssemblyName}.dll' (from EscapeFromTushonka.GameLibs) and recompile.",
                        AssemblyName: modAsm.ShortAssemblyName,
                        AssemblyPath: modAsm.FilePath,
                        SourceType: null,
                        SourceMember: null,
                        TargetAssembly: newAsm.ShortAssemblyName,
                        TargetType: fullName,
                        TargetMember: null));
                }
                continue;
            }

            if (missingTypeNames.Add(fullName))
            {
                pendingCallers.Add(new PendingCallerEntry(diagnostics.Count, trHandle, fullName));
                diagnostics.Add(new DoctorDiagnostic(
                    RuleId: RuleIds.MissingType,
                    Severity: DiagnosticSeverity.Error,
                    Certainty: DiagnosticCertainty.ApiDiffHandoff,
                    Message: $"Referenced type '[{refAsm}]{fullName}' no longer exists in target SPT assemblies.",
                    RecommendedFix: "Locate the target EFT / Unity 6 replacement type or remove the obsolete feature path.",
                    AssemblyName: modAsm.ShortAssemblyName,
                    AssemblyPath: modAsm.FilePath,
                    SourceType: null,
                    SourceMember: null,
                    TargetAssembly: refAsm,
                    TargetType: fullName,
                    TargetMember: null));
            }
        }

        // 3. Scan MemberReferences on resolved types for MISSING_MEMBER (including strict IL2CPP type-drift)
        var reportedMissingMembers = new HashSet<(string TypeName, string MemberName, string SigKey)>();

        foreach (var mrHandle in mr.MemberReferences)
        {
            var memRef = mr.GetMemberReference(mrHandle);
            var memberName = mr.GetString(memRef.Name);

            var targetType = ResolveMemberParentType(
                mr,
                modAsm,
                memRef.Parent,
                resolvedTypeRefs,
                missingTypeNames,
                legacyRefNames,
                universe);
            if (targetType is null)
            {
                continue;
            }

            var kind = memRef.GetKind();
            if (kind == MemberReferenceKind.Field)
            {
                var queriedFieldType = strictTypeDrift
                    ? TryDecodeFieldSignature(memRef, modAsm.SignatureProvider)
                    : null;
                var fieldLookup = FieldOrPropertyExistsInHierarchy(
                    targetType,
                    memberName,
                    queriedFieldType,
                    strictTypeDrift,
                    universe);

                if (fieldLookup.Outcome != FieldLookupOutcome.Matched)
                {
                    var sigKey = fieldLookup.Outcome == FieldLookupOutcome.TypeDrifted && queriedFieldType is not null
                        ? $"F:{queriedFieldType.ToDisplayString()}"
                        : "F";
                    if (reportedMissingMembers.Add((targetType.FullName, memberName, sigKey)))
                    {
                        var (message, fix) = fieldLookup.Outcome == FieldLookupOutcome.TypeDrifted &&
                                             queriedFieldType is not null &&
                                             fieldLookup.ActualFieldType is not null
                            ? (
                                $"Field or property '{targetType.FullName}.{memberName}' changed type from '{queriedFieldType.ToDisplayString()}' to '{fieldLookup.ActualFieldType.ToDisplayString()}' in target SPT assemblies.",
                                $"Update '{targetType.FullName}.{memberName}' accesses for target type '{fieldLookup.ActualFieldType.ToDisplayString()}' and recompile.")
                            : (
                                $"Field or property '{targetType.FullName}.{memberName}' no longer exists in target SPT assemblies.",
                                $"Update '{targetType.FullName}.{memberName}' to match the target EFT / Unity 6 field or property.");

                        pendingCallers.Add(new PendingCallerEntry(diagnostics.Count, mrHandle, null));
                        diagnostics.Add(new DoctorDiagnostic(
                            RuleId: RuleIds.MissingMember,
                            Severity: DiagnosticSeverity.Error,
                            Certainty: DiagnosticCertainty.ApiDiffHandoff,
                            Message: message,
                            RecommendedFix: fix,
                            AssemblyName: modAsm.ShortAssemblyName,
                            AssemblyPath: modAsm.FilePath,
                            SourceType: null,
                            SourceMember: null,
                            TargetAssembly: targetType.Assembly.ShortAssemblyName,
                            TargetType: targetType.FullName,
                            TargetMember: memberName));
                    }
                }
            }
            else if (kind == MemberReferenceKind.Method)
            {
                MethodSignature<TypeSig> sig;
                try
                {
                    sig = memRef.DecodeMethodSignature(modAsm.SignatureProvider, default);
                }
                catch (BadImageFormatException)
                {
                    continue;
                }

                var paramCount = sig.ParameterTypes.Length;
                var methodLookup = MethodExistsInHierarchy(
                    targetType,
                    memberName,
                    sig,
                    strictTypeDrift,
                    universe);

                if (methodLookup.Outcome != MethodLookupOutcome.Matched)
                {
                    var sigKey = strictTypeDrift
                        ? $"M:{FormatMethodSignature(memberName, sig.GenericParameterCount, sig.ReturnType, sig.ParameterTypes)}"
                        : $"M:{paramCount}";

                    if (reportedMissingMembers.Add((targetType.FullName, memberName, sigKey)))
                    {
                        var expectedSig = FormatMethodSignature(
                            memberName,
                            sig.GenericParameterCount,
                            sig.ReturnType,
                            sig.ParameterTypes);

                        var message = methodLookup.Outcome == MethodLookupOutcome.SignatureDrifted
                            ? $"Method '{targetType.FullName}.{memberName}' ({paramCount} parameter(s)) signature changed in target SPT assemblies (expected '{expectedSig}')."
                            : $"Method '{targetType.FullName}.{memberName}' ({paramCount} parameter(s)) no longer exists in target SPT assemblies.";

                        var fix = BuildMissingMethodRecommendedFix(
                            targetType.FullName,
                            memberName,
                            methodLookup.SurvivingOverloads,
                            methodLookup.OmittedOverloadCount);

                        pendingCallers.Add(new PendingCallerEntry(diagnostics.Count, mrHandle, null));
                        diagnostics.Add(new DoctorDiagnostic(
                            RuleId: RuleIds.MissingMember,
                            Severity: DiagnosticSeverity.Error,
                            Certainty: DiagnosticCertainty.ApiDiffHandoff,
                            Message: message,
                            RecommendedFix: fix,
                            AssemblyName: modAsm.ShortAssemblyName,
                            AssemblyPath: modAsm.FilePath,
                            SourceType: null,
                            SourceMember: null,
                            TargetAssembly: targetType.Assembly.ShortAssemblyName,
                            TargetType: targetType.FullName,
                            TargetMember: memberName));
                    }
                }
            }
        }

        // 4. Lazy reverse caller lookup (only runs when diagnostics were emitted for this assembly)
        if (pendingCallers.Count > 0)
        {
            PopulateCallerProvenance(modAsm, diagnostics, pendingCallers);
        }
    }

    private static string BuildMissingMethodRecommendedFix(
        string targetTypeFullName,
        string memberName,
        IReadOnlyList<string> survivingOverloads,
        int omittedOverloadCount)
    {
        if (survivingOverloads.Count == 0)
        {
            return $"Update calls to '{targetTypeFullName}.{memberName}' for the target EFT / Unity 6 signature.";
        }

        var moreSuffix = omittedOverloadCount > 0 ? $" (+{omittedOverloadCount} more)" : string.Empty;
        return $"Update calls to '{targetTypeFullName}.{memberName}' to match a surviving target signature: {string.Join("; ", survivingOverloads)}{moreSuffix}.";
    }

    private static TypeSig? TryDecodeFieldSignature(MemberReference memRef, EcmaTypeSigProvider sigProvider)
    {
        try
        {
            return memRef.DecodeFieldSignature(sigProvider, default);
        }
        catch (BadImageFormatException)
        {
            return null;
        }
    }

    private static IndexedType? ResolveMemberParentType(
        MetadataReader mr,
        InteropAssemblyIndex modAsm,
        EntityHandle parent,
        Dictionary<TypeReferenceHandle, IndexedType> resolvedTypeRefs,
        HashSet<string> missingTypeNames,
        HashSet<string> legacyRefNames,
        InteropUniverse universe)
    {
        if (parent.Kind == HandleKind.TypeReference)
        {
            return resolvedTypeRefs.TryGetValue((TypeReferenceHandle)parent, out var resolved) ? resolved : null;
        }

        if (parent.Kind == HandleKind.TypeSpecification)
        {
            TypeSig specSig;
            try
            {
                specSig = mr.GetTypeSpecification((TypeSpecificationHandle)parent)
                    .DecodeSignature(modAsm.SignatureProvider, default);
            }
            catch (BadImageFormatException)
            {
                return null;
            }

            // Skip compiler array intrinsics (T[,].Get / Set / Address / .ctor)
            if (specSig.Kind == TypeSigKind.Array)
            {
                return null;
            }

            if (specSig.Kind == TypeSigKind.GenericInstantiation && specSig.ElementType is { } elem)
            {
                if (missingTypeNames.Contains(elem.FullName))
                {
                    return null;
                }

                if (elem.AssemblyName is null ||
                    !ShouldDiffTargetAssembly(elem.AssemblyName, modAsm.ShortAssemblyName, legacyRefNames, universe))
                {
                    return null;
                }

                return universe.ResolveType(elem.AssemblyName, elem.FullName, out _);
            }
        }

        return null;
    }

    private static TypeSig[] CreateIdentityTypeArgs(int genericArity)
    {
        if (genericArity <= 0)
        {
            return [];
        }

        var args = new TypeSig[genericArity];
        for (var i = 0; i < genericArity; i++)
        {
            args[i] = new TypeSig(TypeSigKind.TypeParameter, null, $"!{i}", GenericParameterIndex: i);
        }

        return args;
    }

    private static FieldLookupResult FieldOrPropertyExistsInHierarchy(
        IndexedType startType,
        string fieldOrPropName,
        TypeSig? queriedFieldType,
        bool strictTypeDrift,
        InteropUniverse universe)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<(IndexedType Type, IReadOnlyList<TypeSig> TypeArgs, int Depth)>();
        queue.Enqueue((startType, CreateIdentityTypeArgs(startType.GenericArity), 0));

        TypeSig? firstDriftedActualType = null;

        while (queue.Count > 0)
        {
            var (cur, curTypeArgs, depth) = queue.Dequeue();
            if (depth >= MaxHierarchyWalkDepth ||
                !visited.Add(BuildHierarchyVisitKey(cur, curTypeArgs)))
            {
                continue;
            }

            // 1. Check real CLR fields first; compare substituted type only when strictTypeDrift is enabled.
            if (cur.FindField(fieldOrPropName) is { } realField)
            {
                if (!strictTypeDrift || queriedFieldType is null)
                {
                    return new FieldLookupResult(FieldLookupOutcome.Matched);
                }

                var actualType = realField.Type.Substitute(curTypeArgs, null);
                if (TypeSig.MatchesNormalized(queriedFieldType, actualType))
                {
                    return new FieldLookupResult(FieldLookupOutcome.Matched);
                }

                firstDriftedActualType ??= actualType;
            }
            // 2. Never compare field types against NativeFieldInfoPtr_* / NativeFieldOffset_* (IntPtr) or properties.
            else if (cur.FindProperty(fieldOrPropName) is not null ||
                     cur.HasField($"NativeFieldInfoPtr_{fieldOrPropName}") ||
                     cur.HasField($"NativeFieldOffset_{fieldOrPropName}"))
            {
                return new FieldLookupResult(FieldLookupOutcome.Matched);
            }

            if (cur.BaseType is not null)
            {
                var substitutedBase = cur.BaseType.Substitute(curTypeArgs, null);
                if (universe.ResolveType(substitutedBase.AssemblyName, substitutedBase.FullName, out _) is { } baseType)
                {
                    queue.Enqueue((baseType, substitutedBase.GenericArguments ?? [], depth + 1));
                }
            }

            foreach (var ifaceSig in cur.Interfaces)
            {
                var substitutedIface = ifaceSig.Substitute(curTypeArgs, null);
                if (universe.ResolveType(substitutedIface.AssemblyName, substitutedIface.FullName, out _) is { } ifaceType)
                {
                    queue.Enqueue((ifaceType, substitutedIface.GenericArguments ?? [], depth + 1));
                }
            }
        }

        return firstDriftedActualType is not null
            ? new FieldLookupResult(FieldLookupOutcome.TypeDrifted, firstDriftedActualType)
            : new FieldLookupResult(FieldLookupOutcome.Missing);
    }

    private static MethodLookupResult MethodExistsInHierarchy(
        IndexedType startType,
        string methodName,
        MethodSignature<TypeSig> queriedSig,
        bool strictTypeDrift,
        InteropUniverse universe)
    {
        var queriedParameters = queriedSig.ParameterTypes;
        if (ObjectRootMethodNames.Contains(methodName) && queriedParameters.Length <= 1)
        {
            return new MethodLookupResult(MethodLookupOutcome.Matched, [], 0);
        }

        var paramCount = queriedParameters.Length;
        var queriedIntPtrCtor = methodName == ".ctor" &&
                                paramCount == 1 &&
                                queriedParameters[0].FullName == "System.IntPtr";
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<(IndexedType Type, IReadOnlyList<TypeSig> TypeArgs, int Depth)>();
        queue.Enqueue((startType, CreateIdentityTypeArgs(startType.GenericArity), 0));

        var hadArityMatch = false;
        var surviving = new List<(bool HasNegativePriority, int ParamCount, string DisplaySignature)>();
        var seenSignatures = new HashSet<string>(StringComparer.Ordinal);

        while (queue.Count > 0)
        {
            var (cur, curTypeArgs, depth) = queue.Dequeue();
            if (depth >= MaxHierarchyWalkDepth ||
                !visited.Add(BuildHierarchyVisitKey(cur, curTypeArgs)))
            {
                continue;
            }

            var candidates = cur.FindMethods(methodName);
            foreach (var cand in candidates)
            {
                var isSyntheticIntPtrCtor = methodName == ".ctor" &&
                                            cand.Parameters.Count == 1 &&
                                            cand.Parameters[0].Type.FullName == "System.IntPtr";
                if (isSyntheticIntPtrCtor && !queriedIntPtrCtor)
                {
                    continue;
                }

                var substitutedReturn = cand.ReturnType.Substitute(curTypeArgs, null);
                var substitutedParams = SubstituteParameters(cand.Parameters, curTypeArgs);

                if (cand.Parameters.Count == paramCount)
                {
                    hadArityMatch = true;
                    if (!strictTypeDrift ||
                        MethodSignatureMatchesStrict(queriedSig, cand.GenericArity, cand.IsStatic, substitutedReturn, substitutedParams))
                    {
                        return new MethodLookupResult(MethodLookupOutcome.Matched, [], 0);
                    }
                }

                var displaySig = FormatMethodSignature(methodName, cand.GenericArity, substitutedReturn, substitutedParams);
                if (seenSignatures.Add(displaySig))
                {
                    surviving.Add((cand.HasNegativeOverloadPriority, cand.Parameters.Count, displaySig));
                }
            }

            // Constructors are not inherited across base types
            if (methodName is ".ctor" or ".cctor")
            {
                break;
            }

            if (cur.BaseType is not null)
            {
                var substitutedBase = cur.BaseType.Substitute(curTypeArgs, null);
                if (universe.ResolveType(substitutedBase.AssemblyName, substitutedBase.FullName, out _) is { } baseType)
                {
                    queue.Enqueue((baseType, substitutedBase.GenericArguments ?? [], depth + 1));
                }
            }

            foreach (var ifaceSig in cur.Interfaces)
            {
                var substitutedIface = ifaceSig.Substitute(curTypeArgs, null);
                if (universe.ResolveType(substitutedIface.AssemblyName, substitutedIface.FullName, out _) is { } ifaceType)
                {
                    queue.Enqueue((ifaceType, substitutedIface.GenericArguments ?? [], depth + 1));
                }
            }
        }

        surviving.Sort((a, b) =>
        {
            var prioCmp = a.HasNegativePriority.CompareTo(b.HasNegativePriority);
            if (prioCmp != 0)
            {
                return prioCmp;
            }

            var arityMatchCmp = (a.ParamCount == paramCount ? 0 : 1).CompareTo(b.ParamCount == paramCount ? 0 : 1);
            if (arityMatchCmp != 0)
            {
                return arityMatchCmp;
            }

            var countCmp = a.ParamCount.CompareTo(b.ParamCount);
            if (countCmp != 0)
            {
                return countCmp;
            }

            return string.Compare(a.DisplaySignature, b.DisplaySignature, StringComparison.Ordinal);
        });

        var shownCount = Math.Min(MaxSurvivingOverloadsToShow, surviving.Count);
        var shown = new string[shownCount];
        for (var i = 0; i < shownCount; i++)
        {
            shown[i] = surviving[i].DisplaySignature;
        }

        var outcome = strictTypeDrift && hadArityMatch
            ? MethodLookupOutcome.SignatureDrifted
            : MethodLookupOutcome.Missing;

        return new MethodLookupResult(outcome, shown, surviving.Count - shownCount);
    }

    private static TypeSig[] SubstituteParameters(IReadOnlyList<MethodParamInfo> parameters, IReadOnlyList<TypeSig> typeArgs)
    {
        if (parameters.Count == 0)
        {
            return [];
        }

        var result = new TypeSig[parameters.Count];
        for (var i = 0; i < parameters.Count; i++)
        {
            result[i] = typeArgs.Count > 0
                ? parameters[i].Type.Substitute(typeArgs, null)
                : parameters[i].Type;
        }

        return result;
    }

    private static bool MethodSignatureMatchesStrict(
        MethodSignature<TypeSig> queriedSig,
        int candidateGenericArity,
        bool candidateIsStatic,
        TypeSig candidateReturn,
        TypeSig[] candidateParams)
    {
        if (queriedSig.Header.IsInstance == candidateIsStatic ||
            queriedSig.GenericParameterCount != candidateGenericArity ||
            queriedSig.ParameterTypes.Length != candidateParams.Length)
        {
            return false;
        }

        if (!TypeSig.MatchesNormalized(queriedSig.ReturnType, candidateReturn))
        {
            return false;
        }

        for (var i = 0; i < candidateParams.Length; i++)
        {
            if (!TypeSig.MatchesNormalized(queriedSig.ParameterTypes[i], candidateParams[i]))
            {
                return false;
            }
        }

        return true;
    }

    private static string FormatMethodSignature(
        string methodName,
        int genericArity,
        TypeSig returnType,
        IReadOnlyList<TypeSig> paramTypes)
    {
        var genericSuffix = genericArity > 0 ? $"<{new string(',', genericArity - 1)}>" : string.Empty;
        var paramList = string.Join(", ", paramTypes.Select(static p => p.ToDisplayString()));
        if (methodName is ".ctor" or ".cctor")
        {
            return $"{methodName}({paramList})";
        }

        return $"{returnType.ToDisplayString()} {methodName}{genericSuffix}({paramList})";
    }

    private static string BuildHierarchyVisitKey(IndexedType type, IReadOnlyList<TypeSig> typeArgs)
    {
        if (typeArgs.Count == 0)
        {
            return $"{type.Assembly.ShortAssemblyName}:{type.FullName}";
        }

        return $"{type.Assembly.ShortAssemblyName}:{type.FullName}<{string.Join(",", typeArgs.Select(static a => a.ToDisplayString()))}>";
    }

    private static void PopulateCallerProvenance(
        InteropAssemblyIndex modAsm,
        List<DoctorDiagnostic> diagnostics,
        List<PendingCallerEntry> pendingCallers)
    {
        var mr = modAsm.MetadataReader;
        var peReader = modAsm.PeReader;

        var neededHandles = new HashSet<EntityHandle>();
        foreach (var entry in pendingCallers)
        {
            neededHandles.Add(entry.Handle);
        }

        var handleToCaller = new Dictionary<EntityHandle, (string SourceType, string? SourceMember)>();

        // Pass 1: Scan IL method bodies for MemberReference / TypeReference tokens (unwrapping MethodSpecification).
        foreach (var tdHandle in mr.TypeDefinitions)
        {
            if (handleToCaller.Count == neededHandles.Count)
            {
                break;
            }

            var typeDef = mr.GetTypeDefinition(tdHandle);
            var rawTypeName = MetadataNameHelper.GetTypeDefinitionFullName(mr, tdHandle);
            if (string.IsNullOrEmpty(rawTypeName) || string.Equals(rawTypeName, "<Module>", StringComparison.Ordinal))
            {
                continue;
            }

            foreach (var mdHandle in typeDef.GetMethods())
            {
                if (handleToCaller.Count == neededHandles.Count)
                {
                    break;
                }

                var methodDef = mr.GetMethodDefinition(mdHandle);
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
                (string SourceType, string SourceMember)? normalizedOwner = null;
                var instructions = IlInstructionReader.Decode(ilBytes.AsSpan());

                foreach (var inst in instructions)
                {
                    if (inst.OpCode.OperandType is not (OperandType.InlineMethod or OperandType.InlineField or OperandType.InlineType or OperandType.InlineTok))
                    {
                        continue;
                    }

                    EntityHandle targetHandle;
                    try
                    {
                        targetHandle = MetadataTokens.EntityHandle(inst.OperandToken);
                    }
                    catch (ArgumentException)
                    {
                        continue;
                    }

                    if (targetHandle.Kind == HandleKind.MethodSpecification && !targetHandle.IsNil)
                    {
                        try
                        {
                            targetHandle = mr.GetMethodSpecification((MethodSpecificationHandle)targetHandle).Method;
                        }
                        catch (BadImageFormatException)
                        {
                            continue;
                        }
                    }

                    if (neededHandles.Contains(targetHandle) && !handleToCaller.ContainsKey(targetHandle))
                    {
                        normalizedOwner ??= NormalizeCallerOwner(rawTypeName, rawMethodName);
                        handleToCaller[targetHandle] = (normalizedOwner.Value.SourceType, normalizedOwner.Value.SourceMember);
                        if (handleToCaller.Count == neededHandles.Count)
                        {
                            break;
                        }
                    }

                    // Also attribute MemberReference parent TypeReferences (e.g. static calls or newobj on a missing/moved/legacy type)
                    if (targetHandle.Kind == HandleKind.MemberReference && !targetHandle.IsNil)
                    {
                        EntityHandle parentHandle;
                        try
                        {
                            parentHandle = mr.GetMemberReference((MemberReferenceHandle)targetHandle).Parent;
                        }
                        catch (BadImageFormatException)
                        {
                            continue;
                        }

                        if (neededHandles.Contains(parentHandle) && !handleToCaller.ContainsKey(parentHandle))
                        {
                            normalizedOwner ??= NormalizeCallerOwner(rawTypeName, rawMethodName);
                            handleToCaller[parentHandle] = (normalizedOwner.Value.SourceType, normalizedOwner.Value.SourceMember);
                            if (handleToCaller.Count == neededHandles.Count)
                            {
                                break;
                            }
                        }
                    }
                }
            }
        }

        // Pass 2: Metadata fallback for unresolved TypeReference handles (base types, interfaces, field/method signatures).
        var unresolvedTypeNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in pendingCallers)
        {
            if (!handleToCaller.ContainsKey(entry.Handle) && !string.IsNullOrEmpty(entry.TypeFullName))
            {
                unresolvedTypeNames.Add(entry.TypeFullName);
            }
        }

        var typeNameToCaller = new Dictionary<string, (string SourceType, string? SourceMember)>(StringComparer.Ordinal);
        if (unresolvedTypeNames.Count > 0)
        {
            var sigProvider = modAsm.SignatureProvider;
            foreach (var tdHandle in mr.TypeDefinitions)
            {
                if (typeNameToCaller.Count == unresolvedTypeNames.Count)
                {
                    break;
                }

                var typeDef = mr.GetTypeDefinition(tdHandle);
                var rawTypeName = MetadataNameHelper.GetTypeDefinitionFullName(mr, tdHandle);
                if (string.IsNullOrEmpty(rawTypeName) || string.Equals(rawTypeName, "<Module>", StringComparison.Ordinal))
                {
                    continue;
                }

                if (!typeDef.BaseType.IsNil)
                {
                    RecordReferencedTypesInEntity(mr, sigProvider, modAsm.ShortAssemblyName, typeDef.BaseType, unresolvedTypeNames, typeNameToCaller, rawTypeName, null);
                }

                foreach (var ifaceHandle in typeDef.GetInterfaceImplementations())
                {
                    var ifaceImpl = mr.GetInterfaceImplementation(ifaceHandle);
                    RecordReferencedTypesInEntity(mr, sigProvider, modAsm.ShortAssemblyName, ifaceImpl.Interface, unresolvedTypeNames, typeNameToCaller, rawTypeName, null);
                }

                foreach (var fieldHandle in typeDef.GetFields())
                {
                    if (typeNameToCaller.Count == unresolvedTypeNames.Count)
                    {
                        break;
                    }

                    var fieldDef = mr.GetFieldDefinition(fieldHandle);
                    try
                    {
                        var fieldSig = fieldDef.DecodeSignature(sigProvider, default);
                        RecordReferencedTypesInSig(fieldSig, unresolvedTypeNames, typeNameToCaller, rawTypeName, mr.GetString(fieldDef.Name));
                    }
                    catch (BadImageFormatException)
                    {
                    }
                }

                foreach (var mdHandle in typeDef.GetMethods())
                {
                    if (typeNameToCaller.Count == unresolvedTypeNames.Count)
                    {
                        break;
                    }

                    var methodDef = mr.GetMethodDefinition(mdHandle);
                    try
                    {
                        var methodSig = methodDef.DecodeSignature(sigProvider, default);
                        var (normType, normMember) = NormalizeCallerOwner(rawTypeName, mr.GetString(methodDef.Name));
                        RecordReferencedTypesInSig(methodSig.ReturnType, unresolvedTypeNames, typeNameToCaller, normType, normMember);
                        foreach (var paramType in methodSig.ParameterTypes)
                        {
                            RecordReferencedTypesInSig(paramType, unresolvedTypeNames, typeNameToCaller, normType, normMember);
                        }
                    }
                    catch (BadImageFormatException)
                    {
                    }
                }
            }
        }

        foreach (var entry in pendingCallers)
        {
            if (handleToCaller.TryGetValue(entry.Handle, out var caller) ||
                (!string.IsNullOrEmpty(entry.TypeFullName) && typeNameToCaller.TryGetValue(entry.TypeFullName, out caller)))
            {
                diagnostics[entry.DiagnosticIndex] = diagnostics[entry.DiagnosticIndex] with
                {
                    SourceType = caller.SourceType,
                    SourceMember = caller.SourceMember,
                };
            }
        }
    }

    private static (string SourceType, string SourceMember) NormalizeCallerOwner(string rawTypeName, string rawMethodName)
    {
        var (sourceType, sourceMember, _) = CompiledIlTrapAnalyzer.NormalizeAsyncStateMachineOwner(rawTypeName, rawMethodName);
        return (sourceType, sourceMember);
    }

    private static void RecordReferencedTypesInEntity(
        MetadataReader mr,
        EcmaTypeSigProvider sigProvider,
        string currentAsmName,
        EntityHandle handle,
        HashSet<string> unresolvedTypeNames,
        Dictionary<string, (string SourceType, string? SourceMember)> typeNameToCaller,
        string sourceType,
        string? sourceMember)
    {
        try
        {
            var sig = MetadataNameHelper.ResolveEntityToTypeSig(mr, sigProvider, currentAsmName, handle);
            RecordReferencedTypesInSig(sig, unresolvedTypeNames, typeNameToCaller, sourceType, sourceMember);
        }
        catch (BadImageFormatException)
        {
        }
    }

    private static void RecordReferencedTypesInSig(
        TypeSig sig,
        HashSet<string> unresolvedTypeNames,
        Dictionary<string, (string SourceType, string? SourceMember)> typeNameToCaller,
        string sourceType,
        string? sourceMember)
    {
        if (unresolvedTypeNames.Contains(sig.FullName) && !typeNameToCaller.ContainsKey(sig.FullName))
        {
            typeNameToCaller[sig.FullName] = (sourceType, sourceMember);
        }

        if (sig.ElementType is not null)
        {
            RecordReferencedTypesInSig(sig.ElementType, unresolvedTypeNames, typeNameToCaller, sourceType, sourceMember);
        }

        if (sig.GenericArguments is not null)
        {
            foreach (var arg in sig.GenericArguments)
            {
                RecordReferencedTypesInSig(arg, unresolvedTypeNames, typeNameToCaller, sourceType, sourceMember);
            }
        }
    }

    private static bool ShouldDiffTargetAssembly(
        string refAssemblyShortName,
        string currentModAssemblyName,
        HashSet<string> legacyRefNames,
        InteropUniverse universe)
    {
        if (string.Equals(refAssemblyShortName, currentModAssemblyName, StringComparison.OrdinalIgnoreCase) ||
            legacyRefNames.Contains(refAssemblyShortName))
        {
            return false;
        }

        // Skip standard .NET BCL & common third-party managed runtime libraries unless part of IL2CPP interop
        if (refAssemblyShortName is "mscorlib" or "netstandard" or "System" or "0Harmony" or "HarmonyX" or "Newtonsoft.Json" ||
            refAssemblyShortName.StartsWith("System.", StringComparison.OrdinalIgnoreCase) ||
            refAssemblyShortName.StartsWith("Microsoft.", StringComparison.OrdinalIgnoreCase) ||
            refAssemblyShortName.StartsWith("Mono.", StringComparison.OrdinalIgnoreCase) ||
            refAssemblyShortName.StartsWith("MonoMod.", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (universe.HasRegisteredAssembly(refAssemblyShortName))
        {
            return true;
        }

        return refAssemblyShortName.StartsWith("Assembly-CSharp", StringComparison.OrdinalIgnoreCase) ||
               refAssemblyShortName.StartsWith("UnityEngine", StringComparison.OrdinalIgnoreCase) ||
               refAssemblyShortName.StartsWith("Unity.", StringComparison.OrdinalIgnoreCase) ||
               refAssemblyShortName.StartsWith("Comfort", StringComparison.OrdinalIgnoreCase) ||
               refAssemblyShortName.StartsWith("Diz.", StringComparison.OrdinalIgnoreCase) ||
               refAssemblyShortName.StartsWith("EFT", StringComparison.OrdinalIgnoreCase) ||
               refAssemblyShortName.StartsWith("bsg.", StringComparison.OrdinalIgnoreCase) ||
               refAssemblyShortName.StartsWith("Sirenix.", StringComparison.OrdinalIgnoreCase) ||
               refAssemblyShortName.Equals("DissonanceVoip", StringComparison.OrdinalIgnoreCase);
    }
}
