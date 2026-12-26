using System.Reflection.Metadata;
using SptIl2CppDoctor.Core.Metadata;
using SptIl2CppDoctor.Core.Models;

namespace SptIl2CppDoctor.Core.Analysis;

public static class BinaryApiDiffer
{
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
        var legacyRefNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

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

            // Search across all SPT 5.0 assemblies for moved types (e.g. Assembly-CSharp -> PlayerEnums / Diz.*)
            var relocatedType = universe.ResolveType(assemblyHint: null, fullName, out var newAsm);
            if (relocatedType is not null && newAsm is not null)
            {
                resolvedTypeRefs[trHandle] = relocatedType;
                if (!string.Equals(newAsm.ShortAssemblyName, refAsm, StringComparison.OrdinalIgnoreCase) &&
                    reportedMovedTypes.Add(fullName))
                {
                    diagnostics.Add(new DoctorDiagnostic(
                        RuleId: RuleIds.MovedAssembly,
                        Severity: DiagnosticSeverity.Warning,
                        Certainty: DiagnosticCertainty.ApiDiffHandoff,
                        Message: $"Type '{fullName}' moved from '{refAsm}' to '{newAsm.ShortAssemblyName}' in SPT 5.0.",
                        RecommendedFix: $"Reference '{newAsm.ShortAssemblyName}.dll' (included in EscapeFromTushonka.GameLibs 1.3.5.1+) and recompile.",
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
                diagnostics.Add(new DoctorDiagnostic(
                    RuleId: RuleIds.MissingType,
                    Severity: DiagnosticSeverity.Error,
                    Certainty: DiagnosticCertainty.ApiDiffHandoff,
                    Message: $"Referenced type '[{refAsm}]{fullName}' no longer exists in SPT 5.0 assemblies.",
                    RecommendedFix: "Locate the EFT 1.3.5.1 / Unity 6 replacement type or remove the obsolete feature path.",
                    AssemblyName: modAsm.ShortAssemblyName,
                    AssemblyPath: modAsm.FilePath,
                    SourceType: null,
                    SourceMember: null,
                    TargetAssembly: refAsm,
                    TargetType: fullName,
                    TargetMember: null));
            }
        }

        // 3. Scan MemberReferences on resolved types for MISSING_MEMBER
        var reportedMissingMembers = new HashSet<(string TypeName, string MemberName, int Arity)>();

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
                if (!FieldOrPropertyExistsInHierarchy(targetType, memberName, universe))
                {
                    if (reportedMissingMembers.Add((targetType.FullName, memberName, -1)))
                    {
                        diagnostics.Add(new DoctorDiagnostic(
                            RuleId: RuleIds.MissingMember,
                            Severity: DiagnosticSeverity.Error,
                            Certainty: DiagnosticCertainty.ApiDiffHandoff,
                            Message: $"Field or property '{targetType.FullName}.{memberName}' no longer exists in SPT 5.0.",
                            RecommendedFix: $"Update '{targetType.FullName}.{memberName}' to its EFT 1.3.5.1 field/property counterpart.",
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
                var sig = memRef.DecodeMethodSignature(modAsm.SignatureProvider, default);
                var paramCount = sig.ParameterTypes.Length;
                if (!MethodExistsInHierarchy(targetType, memberName, sig.ParameterTypes, universe))
                {
                    if (reportedMissingMembers.Add((targetType.FullName, memberName, paramCount)))
                    {
                        diagnostics.Add(new DoctorDiagnostic(
                            RuleId: RuleIds.MissingMember,
                            Severity: DiagnosticSeverity.Error,
                            Certainty: DiagnosticCertainty.ApiDiffHandoff,
                            Message: $"Method '{targetType.FullName}.{memberName}' ({paramCount} parameter(s)) no longer exists in SPT 5.0.",
                            RecommendedFix: $"Update calls to '{targetType.FullName}.{memberName}' for the EFT 1.3.5.1 / Unity 6 signature.",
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
            var specSig = mr.GetTypeSpecification((TypeSpecificationHandle)parent)
                .DecodeSignature(modAsm.SignatureProvider, default);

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

    private static bool FieldOrPropertyExistsInHierarchy(
        IndexedType startType,
        string fieldOrPropName,
        InteropUniverse universe)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<IndexedType>();
        queue.Enqueue(startType);

        while (queue.Count > 0)
        {
            var cur = queue.Dequeue();
            if (!visited.Add($"{cur.Assembly.ShortAssemblyName}:{cur.FullName}"))
            {
                continue;
            }

            if (cur.HasFieldOrProperty(fieldOrPropName) ||
                cur.HasField($"NativeFieldInfoPtr_{fieldOrPropName}") ||
                cur.HasField($"NativeFieldOffset_{fieldOrPropName}"))
            {
                return true;
            }

            if (cur.BaseType is not null &&
                universe.ResolveType(cur.BaseType.AssemblyName, cur.BaseType.FullName, out _) is { } baseType)
            {
                queue.Enqueue(baseType);
            }

            foreach (var ifaceSig in cur.Interfaces)
            {
                if (universe.ResolveType(ifaceSig.AssemblyName, ifaceSig.FullName, out _) is { } ifaceType)
                {
                    queue.Enqueue(ifaceType);
                }
            }
        }

        return false;
    }

    private static bool MethodExistsInHierarchy(
        IndexedType startType,
        string methodName,
        IReadOnlyList<TypeSig> queriedParameters,
        InteropUniverse universe)
    {
        if (ObjectRootMethodNames.Contains(methodName) && queriedParameters.Count <= 1)
        {
            return true;
        }

        var paramCount = queriedParameters.Count;
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<IndexedType>();
        queue.Enqueue(startType);

        while (queue.Count > 0)
        {
            var cur = queue.Dequeue();
            if (!visited.Add($"{cur.Assembly.ShortAssemblyName}:{cur.FullName}"))
            {
                continue;
            }

            var candidates = cur.FindMethods(methodName);
            foreach (var cand in candidates)
            {
                if (cand.Parameters.Count != paramCount)
                {
                    continue;
                }

                // Prevent synthetic IL2CPP pointer constructor .ctor(IntPtr) from masking a removed 1-arg .ctor(SomeType)
                if (methodName == ".ctor" &&
                    paramCount == 1 &&
                    cand.Parameters[0].Type.FullName == "System.IntPtr" &&
                    queriedParameters[0].FullName != "System.IntPtr")
                {
                    continue;
                }

                return true;
            }

            // Constructors are not inherited across base types
            if (methodName is ".ctor" or ".cctor")
            {
                break;
            }

            if (cur.BaseType is not null &&
                universe.ResolveType(cur.BaseType.AssemblyName, cur.BaseType.FullName, out _) is { } baseType)
            {
                queue.Enqueue(baseType);
            }

            foreach (var ifaceSig in cur.Interfaces)
            {
                if (universe.ResolveType(ifaceSig.AssemblyName, ifaceSig.FullName, out _) is { } ifaceType)
                {
                    queue.Enqueue(ifaceType);
                }
            }
        }

        return false;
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
