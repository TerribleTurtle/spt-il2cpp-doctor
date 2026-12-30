using System.Globalization;
using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using SptIl2CppDoctor.Core.Metadata;
using SptIl2CppDoctor.Core.Models;

namespace SptIl2CppDoctor.Core.Analysis;

public static class PatchSafetyAnalyzer
{
    private static readonly HashSet<string> UnityEngineMessageNames = new(StringComparer.Ordinal)
    {
        "Awake", "Start", "Update", "LateUpdate", "FixedUpdate", "Reset",
    };

    private static readonly HashSet<string> RemovedSptPatchAttributes = new(StringComparer.Ordinal)
    {
        "PatchTranspilerAttribute",
        "PatchILManipulatorAttribute",
    };

    private static readonly HashSet<string> HarmonyIlUnsupportedAttributes = new(StringComparer.Ordinal)
    {
        "HarmonyTranspiler",
        "HarmonyTranspilerAttribute",
        "HarmonyILManipulator",
        "HarmonyILManipulatorAttribute",
    };

    private static readonly HashSet<string> ActivePatchHandlerAttributes = new(StringComparer.Ordinal)
    {
        "PatchPrefix",
        "PatchPrefixAttribute",
        "PatchPostfix",
        "PatchPostfixAttribute",
        "PatchFinalizer",
        "PatchFinalizerAttribute",
        "HarmonyPrefix",
        "HarmonyPrefixAttribute",
        "HarmonyPostfix",
        "HarmonyPostfixAttribute",
        "HarmonyFinalizer",
        "HarmonyFinalizerAttribute",
    };

    [Flags]
    internal enum PatchHandlerKinds
    {
        None = 0,
        Prefix = 1,
        Postfix = 2,
        Finalizer = 4,
    }

    internal static bool IsCallerHandlerKindCompatible(
        PatchHandlerKinds calleeKinds,
        PatchHandlerKinds callerKinds)
    {
        if (calleeKinds == PatchHandlerKinds.None || callerKinds == PatchHandlerKinds.None)
        {
            return false;
        }

        // A Postfix/Finalizer-only caller executes after the inlined callee body and can never cover a Prefix callee.
        if ((calleeKinds & PatchHandlerKinds.Prefix) != 0 &&
            (callerKinds & PatchHandlerKinds.Prefix) == 0)
        {
            return false;
        }

        // A Postfix-only caller does not execute on thrown exceptions, so it cannot cover a Finalizer callee.
        if ((calleeKinds & PatchHandlerKinds.Finalizer) != 0 &&
            (callerKinds & (PatchHandlerKinds.Prefix | PatchHandlerKinds.Finalizer)) == 0)
        {
            return false;
        }

        return true;
    }

    public static DoctorReport Analyze(
        IReadOnlyList<string> assemblyPaths,
        string? spt5Dir,
        string? spt4Dir = null)
    {
        ArgumentNullException.ThrowIfNull(assemblyPaths);

        var extraDirs = assemblyPaths
            .Select(Path.GetDirectoryName)
            .Where(static d => !string.IsNullOrWhiteSpace(d))
            .Select(static d => d!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        using var universe = InteropUniverse.Open(spt5Dir, extraDirs);
        var diagnostics = new List<DoctorDiagnostic>();
        var summary = AnalyzeCore(assemblyPaths, universe, diagnostics);

        if (!string.IsNullOrWhiteSpace(spt4Dir))
        {
            SymbolAnchorMapper.EnrichDiagnostics(diagnostics, universe, spt4Dir);
        }

        return new DoctorReport(
            Command: "check-patches",
            ScannedAssemblies: assemblyPaths,
            Capabilities: universe.Capabilities,
            PatchResolution: summary,
            Diagnostics: diagnostics,
            UpstreamBaseline: universe.UpstreamBaseline,
            Spt4EnrichmentActive: !string.IsNullOrWhiteSpace(spt4Dir));
    }

    internal static DoctorReport Analyze(IReadOnlyList<string> assemblyPaths, InteropUniverse universe)
    {
        ArgumentNullException.ThrowIfNull(assemblyPaths);
        ArgumentNullException.ThrowIfNull(universe);

        var diagnostics = new List<DoctorDiagnostic>();
        var summary = AnalyzeCore(assemblyPaths, universe, diagnostics);

        return new DoctorReport(
            Command: "check-patches",
            ScannedAssemblies: assemblyPaths,
            Capabilities: universe.Capabilities,
            PatchResolution: summary,
            Diagnostics: diagnostics,
            UpstreamBaseline: universe.UpstreamBaseline);
    }

    private static PatchResolutionSummary AnalyzeCore(
        IReadOnlyList<string> assemblyPaths,
        InteropUniverse universe,
        List<DoctorDiagnostic> diagnostics)
    {

        if (!universe.Capabilities.InteropAssembliesLoaded)
        {
            diagnostics.Add(new DoctorDiagnostic(
                RuleId: RuleIds.CiDegradedMode,
                Severity: DiagnosticSeverity.Info,
                Certainty: DiagnosticCertainty.ManualCheck,
                Message: "No --spt-dir interop assemblies were loaded; running self-contained attribute/parameter checks only.",
                RecommendedFix: "Pass --spt-dir <SPT root> locally to enable full target, signature, inline, and shared-RVA checks.",
                AssemblyName: assemblyPaths.Count > 0 ? Path.GetFileNameWithoutExtension(assemblyPaths[0]) : "spt-il2cpp-doctor",
                AssemblyPath: assemblyPaths.Count > 0 ? assemblyPaths[0] : null,
                SourceType: null,
                SourceMember: null,
                TargetAssembly: null,
                TargetType: null,
                TargetMember: null));
        }

        var totalPatches = 0;
        var resolvedPatches = 0;
        var dynamicPatches = 0;
        var missingPatches = 0;
        var dbMatchedPatches = 0;

        foreach (var dllPath in assemblyPaths)
        {
            using var modAsm = InteropAssemblyIndex.Load(dllPath);
            var modReferencesIl2Cpp = ModReferencesIl2CppRuntime(modAsm);
            var resolverUniverse = universe.Capabilities.InteropAssembliesLoaded ? universe : null;
            var discoveredPatches = DiscoverPatchesInAssembly(modAsm, resolverUniverse);

            Dictionary<(string AssemblyName, int MetadataToken), PatchHandlerKinds>? patchedCallerKindsByMethod = null;
            if (universe.Capabilities.InteropAssembliesLoaded && discoveredPatches.Count > 1)
            {
                patchedCallerKindsByMethod = new Dictionary<(string AssemblyName, int MetadataToken), PatchHandlerKinds>();
                foreach (var candidate in discoveredPatches)
                {
                    var candidateKinds = ComputeActiveHandlerKinds(candidate.Handlers);
                    if (candidate.IsReverseOnlyPatch ||
                        candidateKinds == PatchHandlerKinds.None ||
                        candidate.Extraction.Outcome != TargetExtractionOutcome.StaticQuery ||
                        candidate.Extraction.Query is null)
                    {
                        continue;
                    }

                    var candidateResolution = ResolveQueryInUniverse(universe, candidate.Extraction.Query);
                    if (candidateResolution.Status == QueryResolutionStatus.Resolved &&
                        candidateResolution.TargetMethod is not null &&
                        candidateResolution.DefiningAssembly is not null)
                    {
                        var callerKey = (
                            candidateResolution.DefiningAssembly.ShortAssemblyName,
                            candidateResolution.TargetMethod.MetadataToken);
                        patchedCallerKindsByMethod[callerKey] = patchedCallerKindsByMethod.TryGetValue(callerKey, out var existingKinds)
                            ? existingKinds | candidateKinds
                            : candidateKinds;
                    }
                }
            }

            foreach (var unit in discoveredPatches)
            {
                totalPatches++;

                // 1. Self-contained SPTIL004 check on removed SPT patch attributes (fires even without --spt-dir!)
                foreach (var handler in unit.Handlers)
                {
                    if (handler.HasRemovedSptAttribute)
                    {
                        diagnostics.Add(new DoctorDiagnostic(
                            RuleId: RuleIds.Sptil004RemovedPatchKind,
                            Severity: DiagnosticSeverity.Error,
                            Certainty: DiagnosticCertainty.ConfirmedTrap,
                            Message: $"Patch method '{unit.PatchType.FullName}.{handler.Method.Name}' uses removed [{handler.RemovedOrUnsupportedAttributeName}]; IL transpilers and ILManipulators do not exist in SPT 5.0 IL2CPP.",
                            RecommendedFix: "Rewrite using [PatchPrefix], [PatchPostfix], or [PatchFinalizer].",
                            AssemblyName: modAsm.ShortAssemblyName,
                            AssemblyPath: modAsm.FilePath,
                            SourceType: unit.PatchType.FullName,
                            SourceMember: handler.Method.Name,
                            TargetAssembly: null,
                            TargetType: null,
                            TargetMember: null));
                    }
                }

                // Extract target query
                var extraction = unit.Extraction;
                if (extraction.Outcome == TargetExtractionOutcome.UnresolvedDynamic || extraction.Query is null)
                {
                    dynamicPatches++;
                    diagnostics.Add(new DoctorDiagnostic(
                        RuleId: RuleIds.UnresolvedDynamicTarget,
                        Severity: DiagnosticSeverity.Info,
                        Certainty: DiagnosticCertainty.ManualCheck,
                        Message: $"Patch '{unit.PatchType.FullName}' uses a dynamic target ({extraction.DynamicReason ?? "runtime reflection"}); verify target registration in BepInEx/LogOutput.log.",
                        RecommendedFix: "Verify patch registration and any [Warning:Il2CppInterop] notices at game startup.",
                        AssemblyName: modAsm.ShortAssemblyName,
                        AssemblyPath: modAsm.FilePath,
                        SourceType: unit.PatchType.FullName,
                        SourceMember: unit.TargetProviderMemberName,
                        TargetAssembly: null,
                        TargetType: null,
                        TargetMember: null));

                    CheckSelfContainedHandlerTrapsWhenTargetUnresolved(modAsm, unit, modReferencesIl2Cpp, diagnostics);
                    continue;
                }

                if (!universe.Capabilities.InteropAssembliesLoaded)
                {
                    CheckSelfContainedHandlerTrapsWhenTargetUnresolved(modAsm, unit, modReferencesIl2Cpp, diagnostics);
                    continue;
                }

                // Resolve query against InteropUniverse
                var query = extraction.Query;
                var resolution = ResolveQueryInUniverse(universe, query);

                if (resolution.Status == QueryResolutionStatus.UnresolvedDynamicPdm)
                {
                    dynamicPatches++;
                    diagnostics.Add(new DoctorDiagnostic(
                        RuleId: RuleIds.UnresolvedDynamicTarget,
                        Severity: DiagnosticSeverity.Info,
                        Certainty: DiagnosticCertainty.ManualCheck,
                        Message: resolution.FailureReason!,
                        RecommendedFix: "Verify Il2CppMethods.ByNativeName resolves non-null at startup in BepInEx/LogOutput.log.",
                        AssemblyName: modAsm.ShortAssemblyName,
                        AssemblyPath: modAsm.FilePath,
                        SourceType: unit.PatchType.FullName,
                        SourceMember: unit.TargetProviderMemberName,
                        TargetAssembly: resolution.DefiningAssembly?.ShortAssemblyName,
                        TargetType: query.TargetType.FullName,
                        TargetMember: query.MemberName));
                    EmitSptil005IfDeclaringTypeIsIl2Cpp(modAsm, unit, universe, query, diagnostics);
                    continue;
                }

                if (resolution.Status == QueryResolutionStatus.MissingTarget ||
                    resolution.TargetMethod is null ||
                    resolution.DefiningAssembly is null)
                {
                    missingPatches++;
                    diagnostics.Add(new DoctorDiagnostic(
                        RuleId: RuleIds.MissingTarget,
                        Severity: DiagnosticSeverity.Error,
                        Certainty: DiagnosticCertainty.ConfirmedTrap,
                        Message: resolution.FailureReason ?? $"Patch target '{query.TargetType.ToDisplayString()}.{query.MemberName}' could not be found in SPT 5.0 assemblies.",
                        RecommendedFix: "Update GetTargetMethod() / [HarmonyPatch] to the renamed or relocated SPT 5.0 method signature.",
                        AssemblyName: modAsm.ShortAssemblyName,
                        AssemblyPath: modAsm.FilePath,
                        SourceType: unit.PatchType.FullName,
                        SourceMember: unit.TargetProviderMemberName,
                        TargetAssembly: query.TargetType.AssemblyName,
                        TargetType: query.TargetType.FullName,
                        TargetMember: query.MemberName));
                    EmitSptil005IfDeclaringTypeIsIl2Cpp(modAsm, unit, universe, query, diagnostics);
                    continue;
                }

                resolvedPatches++;
                var targetMethod = resolution.TargetMethod;
                var targetType = targetMethod.DeclaringType;
                var definingAsm = resolution.DefiningAssembly;
                var effectiveTypeArgs = resolution.EffectiveDeclaringTypeArguments
                                        ?? query.DeclaringTypeArguments
                                        ?? query.TargetType.GenericArguments;

                var backingKind = definingAsm.GetBackingKind(targetMethod);
                var isIl2CppTarget =
                    universe.GetAssemblyTier(definingAsm.ShortAssemblyName) == AssemblyOriginTier.Interop ||
                    universe.IsIl2CppObjectType(targetType) ||
                    backingKind is Il2CppBackingKind.NativeMethod
                        or Il2CppBackingKind.NativeInterfaceMethod
                        or Il2CppBackingKind.FieldAccessor;

                // MethodAddressToToken.db lookup & SHARED_NATIVE_BODY (with [SharedBodyAttribute] fallback when .db is absent)
                long targetRva = 0;
                var reportedSharedBody = false;
                if (universe.MethodAddressDb is { } db &&
                    db.TryGetRva(definingAsm.ShortAssemblyName, targetMethod.MetadataToken, out targetRva) &&
                    targetRva > 0)
                {
                    dbMatchedPatches++;
                    var sharedCount = db.GetSharedCount(targetRva);
                    if (isIl2CppTarget && !unit.IsReverseOnlyPatch && sharedCount > 1)
                    {
                        reportedSharedBody = true;
                        var sharerNames = db.GetSharers(targetRva, maxResults: 5)
                            .Select(universe.FormatSharerDescription);
                        var guardStatus = InteropInspector.EvaluateSharedBodyGuard(
                            universe,
                            definingAsm,
                            targetType,
                            targetMethod,
                            targetRva,
                            sharedCount);
                        var guardSuffix = InteropInspector.FormatSharedBodyGuardSuffix(guardStatus, backingKind);
                        var isWin64Guarded = guardStatus == SharedBodyGuardStatus.Win64SlotGuarded;
                        diagnostics.Add(new DoctorDiagnostic(
                            RuleId: RuleIds.SharedNativeBody,
                            Severity: isWin64Guarded ? DiagnosticSeverity.Info : DiagnosticSeverity.Warning,
                            Certainty: isWin64Guarded ? DiagnosticCertainty.ManualCheck : DiagnosticCertainty.ConfirmedTrap,
                            Message: $"Target '{targetType.FullName}.{targetMethod.Name}' shares native RVA 0x{targetRva:X} with {sharedCount - 1} other method(s) ({string.Join(", ", sharerNames)}); a native detour intercepts all of them with mismatched arguments.{guardSuffix}",
                            RecommendedFix: "Patch a caller or callee that owns an unshared native body (Il2CppInterop 1.6.16+ SharedBodyGuard checks distinct class slots on Win64, not primitives, byref args, value-type 'this', Il2CppSystem.Object, generics, interfaces, or non-{1,2,4,8}B (>8B) struct return buffers).",
                            AssemblyName: modAsm.ShortAssemblyName,
                            AssemblyPath: modAsm.FilePath,
                            SourceType: unit.PatchType.FullName,
                            SourceMember: unit.TargetProviderMemberName,
                            TargetAssembly: definingAsm.ShortAssemblyName,
                            TargetType: targetType.FullName,
                            TargetMember: targetMethod.Name));
                    }
                }

                if (!reportedSharedBody &&
                    isIl2CppTarget &&
                    !unit.IsReverseOnlyPatch &&
                    targetMethod.SharedBody is { Count: > 1 } sharedBodyAttr)
                {
                    var sharerList = sharedBodyAttr.Methods.Count > 0
                        ? string.Join(", ", sharedBodyAttr.Methods.Take(5))
                        : $"{sharedBodyAttr.Count - 1} other method(s)";
                    diagnostics.Add(new DoctorDiagnostic(
                        RuleId: RuleIds.SharedNativeBody,
                        Severity: DiagnosticSeverity.Warning,
                        Certainty: DiagnosticCertainty.ConfirmedTrap,
                        Message: $"Target '{targetType.FullName}.{targetMethod.Name}' carries [SharedBody] sharing a native body with {sharedBodyAttr.Count - 1} other method(s) ({sharerList}); a native detour intercepts all of them with mismatched arguments.",
                        RecommendedFix: "Patch a caller or callee that owns an unshared native body (Il2CppInterop 1.6.16+ SharedBodyGuard checks distinct class slots on Win64, not primitives, byref args, value-type 'this', Il2CppSystem.Object, generics, interfaces, or non-{1,2,4,8}B (>8B) struct return buffers).",
                        AssemblyName: modAsm.ShortAssemblyName,
                        AssemblyPath: modAsm.FilePath,
                        SourceType: unit.PatchType.FullName,
                        SourceMember: unit.TargetProviderMemberName,
                        TargetAssembly: definingAsm.ShortAssemblyName,
                        TargetType: targetType.FullName,
                        TargetMember: targetMethod.Name));
                }

                if (!isIl2CppTarget)
                {
                    continue;
                }

                // Handler checks against resolved IL2CPP target: Harmony transpiler (SPTIL004), ___field (SPTIL005), PatchSignatureCheck (SPTIL006)
                var targetIsClrValueType = universe.IsClrValueType(new TypeSig(TypeSigKind.Named, definingAsm.ShortAssemblyName, targetType.FullName));
                foreach (var handler in unit.Handlers)
                {
                    if (!handler.HasRemovedSptAttribute && handler.HasUnsupportedHarmonyIlAttribute)
                    {
                        diagnostics.Add(new DoctorDiagnostic(
                            RuleId: RuleIds.Sptil004RemovedPatchKind,
                            Severity: DiagnosticSeverity.Error,
                            Certainty: DiagnosticCertainty.ConfirmedTrap,
                            Message: $"Patch method '{unit.PatchType.FullName}.{handler.Method.Name}' applies [{handler.RemovedOrUnsupportedAttributeName}] to IL2CPP target '{targetType.FullName}.{targetMethod.Name}', which has no original CIL body.",
                            RecommendedFix: "Replace IL transpiler/ILManipulator with [PatchPrefix], [PatchPostfix], or [PatchFinalizer].",
                            AssemblyName: modAsm.ShortAssemblyName,
                            AssemblyPath: modAsm.FilePath,
                            SourceType: unit.PatchType.FullName,
                            SourceMember: handler.Method.Name,
                            TargetAssembly: definingAsm.ShortAssemblyName,
                            TargetType: targetType.FullName,
                            TargetMember: targetMethod.Name));
                    }

                    for (var paramIdx = 0; paramIdx < handler.Method.Parameters.Count; paramIdx++)
                    {
                        var p = handler.Method.Parameters[paramIdx];
                        if (p.Name.Length > 3 &&
                            p.Name.StartsWith("___", StringComparison.Ordinal))
                        {
                            var fieldName = p.Name[3..];
                            // Pass40GenerateFieldAccessors skips blittable struct instance fields (real CLR fields remain bindable).
                            // 0Harmony 2.16.1 HarmonyManipulator.cs:1091 routes all-digit ___N to AccessTools.DeclaredField(declaringType, int.Parse(N)).
                            if (targetIsClrValueType && IsBindableClrFieldSpec(targetType, fieldName))
                            {
                                continue;
                            }

                            diagnostics.Add(new DoctorDiagnostic(
                                RuleId: RuleIds.Sptil005TripleUnderscoreField,
                                Severity: DiagnosticSeverity.Error,
                                Certainty: DiagnosticCertainty.ConfirmedTrap,
                                Message: $"Patch method '{unit.PatchType.FullName}.{handler.Method.Name}' uses Harmony triple-underscore parameter '{p.Name}', which fails on IL2CPP wrapper types where fields are generated as properties.",
                                RecommendedFix: $"Access '__instance.{fieldName}' property directly instead of '{p.Name}'.",
                                AssemblyName: modAsm.ShortAssemblyName,
                                AssemblyPath: modAsm.FilePath,
                                SourceType: unit.PatchType.FullName,
                                SourceMember: handler.Method.Name,
                                TargetAssembly: definingAsm.ShortAssemblyName,
                                TargetType: targetType.FullName,
                                TargetMember: targetMethod.Name));
                            continue;
                        }

                        if (!handler.IsSignatureCheckedHandler)
                        {
                            continue;
                        }

                        var mapping = handler.HarmonyArgumentMappings is not null &&
                                      handler.HarmonyArgumentMappings.TryGetValue(paramIdx, out var mapped)
                            ? mapped
                            : null;

                        if (!TryResolveExpectedPatchParameterType(query, targetType, targetMethod, effectiveTypeArgs, p.Name, mapping, out var expectedSig, out var voidResultError))
                        {
                            if (voidResultError)
                            {
                                diagnostics.Add(new DoctorDiagnostic(
                                    RuleId: RuleIds.Sptil006PatchSignatureMismatch,
                                    Severity: DiagnosticSeverity.Error,
                                    Certainty: DiagnosticCertainty.ConfirmedTrap,
                                    Message: $"Patch method '{unit.PatchType.FullName}.{handler.Method.Name}' declares '__result', but target '{targetType.FullName}.{targetMethod.Name}' returns void.",
                                    RecommendedFix: "Remove '__result' from the patch parameter list.",
                                    AssemblyName: modAsm.ShortAssemblyName,
                                    AssemblyPath: modAsm.FilePath,
                                    SourceType: unit.PatchType.FullName,
                                    SourceMember: handler.Method.Name,
                                    TargetAssembly: definingAsm.ShortAssemblyName,
                                    TargetType: targetType.FullName,
                                    TargetMember: targetMethod.Name));
                            }
                            continue;
                        }

                        if (!universe.AreTypesAssignableOrCompatibleForPatch(p.Type, expectedSig))
                        {
                            diagnostics.Add(new DoctorDiagnostic(
                                RuleId: RuleIds.Sptil006PatchSignatureMismatch,
                                Severity: DiagnosticSeverity.Error,
                                Certainty: DiagnosticCertainty.ConfirmedTrap,
                                Message: $"Patch '{unit.PatchType.FullName}.{handler.Method.Name}' declares parameter '{p.Name}' as '{p.Type.ToDisplayString()}' where target '{targetType.FullName}.{targetMethod.Name}' expects '{expectedSig.ToDisplayString()}'; IL2CPP passes the raw object pointer and corrupts reads.",
                                RecommendedFix: $"Change parameter '{p.Name}' to '{expectedSig.UnwrapByRef().ToDisplayString()}'.",
                                AssemblyName: modAsm.ShortAssemblyName,
                                AssemblyPath: modAsm.FilePath,
                                SourceType: unit.PatchType.FullName,
                                SourceMember: handler.Method.Name,
                                TargetAssembly: definingAsm.ShortAssemblyName,
                                TargetType: targetType.FullName,
                                TargetMember: targetMethod.Name));
                        }
                    }
                }

                // SPTIL007: strictly generated-wrapper [OverloadResolutionPriority(N != 0)] synthetic overloads,
                // synthetic T(IntPtr) pointer constructors, and [FieldAccessor] / NativeFieldInfoPtr_*/NativeFieldOffset_* field accessors
                if (InteropInspector.IsSyntheticOverloadPriority(universe, targetType, targetMethod))
                {
                    var prio = targetMethod.OverloadResolutionPriority!.Value;
                    diagnostics.Add(new DoctorDiagnostic(
                        RuleId: RuleIds.Sptil007SyntheticOrFieldAccessorTarget,
                        Severity: DiagnosticSeverity.Error,
                        Certainty: DiagnosticCertainty.ConfirmedTrap,
                        Message: string.Create(
                            CultureInfo.InvariantCulture,
                            $"Target '{targetType.FullName}.{targetMethod.Name}' is a synthetic [OverloadResolutionPriority({prio})] managed-argument adapter; native C++ calls bypass detours on this wrapper."),
                        RecommendedFix: "Specify the native IL2CPP parameter types (e.g., Il2CppSystem.*) in GetTargetMethod() to resolve the native-backed overload.",
                        AssemblyName: modAsm.ShortAssemblyName,
                        AssemblyPath: modAsm.FilePath,
                        SourceType: unit.PatchType.FullName,
                        SourceMember: unit.TargetProviderMemberName,
                        TargetAssembly: definingAsm.ShortAssemblyName,
                        TargetType: targetType.FullName,
                        TargetMember: targetMethod.Name));
                }
                else if (InteropInspector.IsSyntheticPointerConstructor(universe, targetType, targetMethod))
                {
                    diagnostics.Add(new DoctorDiagnostic(
                        RuleId: RuleIds.Sptil007SyntheticOrFieldAccessorTarget,
                        Severity: DiagnosticSeverity.Error,
                        Certainty: DiagnosticCertainty.ConfirmedTrap,
                        Message: $"Target '{targetType.FullName}..ctor(System.IntPtr)' is Il2CppInterop's synthetic pointer wrapper constructor with no native IL2CPP method body; native construction bypasses detours on it.",
                        RecommendedFix: "Pass explicit native parameter types to AccessTools.Constructor(...) or filter out single-IntPtr constructors.",
                        AssemblyName: modAsm.ShortAssemblyName,
                        AssemblyPath: modAsm.FilePath,
                        SourceType: unit.PatchType.FullName,
                        SourceMember: unit.TargetProviderMemberName,
                        TargetAssembly: definingAsm.ShortAssemblyName,
                        TargetType: targetType.FullName,
                        TargetMember: targetMethod.Name));
                }
                else if (backingKind == Il2CppBackingKind.FieldAccessor)
                {
                    diagnostics.Add(new DoctorDiagnostic(
                        RuleId: RuleIds.Sptil007SyntheticOrFieldAccessorTarget,
                        Severity: DiagnosticSeverity.Error,
                        Certainty: DiagnosticCertainty.ConfirmedTrap,
                        Message: $"Target '{targetType.FullName}.{targetMethod.Name}' is a generated IL2CPP field accessor ([FieldAccessor] / NativeFieldInfoPtr_*/NativeFieldOffset_*) with no native method body and cannot be patched.",
                        RecommendedFix: "Patch the method that reads or mutates this field instead of the generated field property accessor.",
                        AssemblyName: modAsm.ShortAssemblyName,
                        AssemblyPath: modAsm.FilePath,
                        SourceType: unit.PatchType.FullName,
                        SourceMember: unit.TargetProviderMemberName,
                        TargetAssembly: definingAsm.ShortAssemblyName,
                        TargetType: targetType.FullName,
                        TargetMember: targetMethod.Name));
                }

                if (!unit.IsReverseOnlyPatch)
                {
                    // SPTIL008: [InlinedInto] + PdataIndex unmarked leaf-function fallback
                    CheckInlinedTarget(modAsm, unit, universe, definingAsm, targetType, targetMethod, targetRva, patchedCallerKindsByMethod, diagnostics);

                    // SPTIL009: generic method or reference-type generic class body sharing
                    CheckGenericSharedBody(modAsm, unit, universe, definingAsm, query, targetType, targetMethod, effectiveTypeArgs, diagnostics);

                    // SPTIL035: inherited non-overridden target where ReflectedType != DeclaringType
                    CheckInheritedReflectedType(modAsm, unit, definingAsm, query, resolution, targetType, targetMethod, diagnostics);

                    // SPTIL037: coroutine prefix returning false without assigning __result
                    CheckCoroutinePrefixSkipWithoutResult(modAsm, unit, definingAsm, targetType, targetMethod, diagnostics);
                }
            }
        }

        return new PatchResolutionSummary(
            TotalPatches: totalPatches,
            ResolvedPatches: resolvedPatches,
            UnresolvedDynamicPatches: dynamicPatches,
            MissingTargetPatches: missingPatches,
            MatchedMethodAddressDbPatches: dbMatchedPatches);
    }

    private static void CheckInheritedReflectedType(
        InteropAssemblyIndex modAsm,
        DiscoveredPatchUnit unit,
        InteropAssemblyIndex definingAsm,
        PatchTargetQuery query,
        QueryResolution resolution,
        IndexedType targetType,
        IndexedMethod targetMethod,
        List<DoctorDiagnostic> diagnostics)
    {
        if (!resolution.ResolvedViaInheritedBase ||
            query.NormalizedToDeclaredMember ||
            targetMethod.IsConstructor ||
            (targetMethod.Attributes & MethodAttributes.MemberAccessMask) == MethodAttributes.Private)
        {
            return;
        }

        if (targetMethod.IsStatic &&
            !(query.ExplicitBindingFlags.HasValue && (query.ExplicitBindingFlags.Value & BindingFlags.FlattenHierarchy) != 0))
        {
            return;
        }

        var queriedName = resolution.QueriedTypeFullName ?? query.TargetType.FullName;
        diagnostics.Add(new DoctorDiagnostic(
            RuleId: RuleIds.Sptil035InheritedPatchReflectedType,
            Severity: DiagnosticSeverity.Error,
            Certainty: DiagnosticCertainty.ConfirmedTrap,
            Message: $"Patch '{unit.PatchType.FullName}' targets '{queriedName}.{targetMethod.Name}', which is inherited from '{targetType.FullName}' without being overridden (ReflectedType != DeclaringType); Harmony PatchProcessor.Patch() throws ArgumentException.",
            RecommendedFix: $"Target 'typeof({targetType.FullName})' directly or normalize the MethodBase with '.GetDeclaredMember()'.",
            AssemblyName: modAsm.ShortAssemblyName,
            AssemblyPath: modAsm.FilePath,
            SourceType: unit.PatchType.FullName,
            SourceMember: unit.TargetProviderMemberName,
            TargetAssembly: definingAsm.ShortAssemblyName,
            TargetType: targetType.FullName,
            TargetMember: targetMethod.Name));
    }

    private static void CheckCoroutinePrefixSkipWithoutResult(
        InteropAssemblyIndex modAsm,
        DiscoveredPatchUnit unit,
        InteropAssemblyIndex definingAsm,
        IndexedType targetType,
        IndexedMethod targetMethod,
        List<DoctorDiagnostic> diagnostics)
    {
        if (targetMethod.ReturnType.FullName is not ("Il2CppSystem.Collections.IEnumerator" or "System.Collections.IEnumerator"))
        {
            return;
        }

        foreach (var handler in unit.Handlers)
        {
            if (!handler.IsPrefix ||
                !string.Equals(handler.Method.ReturnType.FullName, "System.Boolean", StringComparison.Ordinal) ||
                handler.Method.RelativeVirtualAddress <= 0)
            {
                continue;
            }

            List<IlInstruction> instructions;
            try
            {
                var body = modAsm.PeReader.GetMethodBody(handler.Method.RelativeVirtualAddress);
                instructions = IlInstructionReader.Decode(body.GetILContent().AsSpan());
            }
            catch (BadImageFormatException)
            {
                continue;
            }

            if (instructions.Count == 0)
            {
                continue;
            }

            // Skip trivial always-true prefixes (e.g., ldc.i4.1; ret)
            if (IsTrivialAlwaysTruePrefix(instructions))
            {
                continue;
            }

            var resultArgIndex = -1;
            var argOffset = handler.Method.IsStatic ? 0 : 1;
            for (var i = 0; i < handler.Method.Parameters.Count; i++)
            {
                var p = handler.Method.Parameters[i];
                if (string.Equals(p.Name, "__result", StringComparison.Ordinal) &&
                    p.Type.Kind == TypeSigKind.ByRef)
                {
                    resultArgIndex = i + argOffset;
                    break;
                }
            }

            if (resultArgIndex >= 0 && MethodWritesByRefArgument(modAsm, instructions, resultArgIndex))
            {
                continue;
            }

            var message = resultArgIndex < 0
                ? $"Coroutine prefix '{unit.PatchType.FullName}.{handler.Method.Name}' can return false on IEnumerator target '{targetType.FullName}.{targetMethod.Name}' without declaring 'ref Il2CppSystem.Collections.IEnumerator __result'; returning false leaves the coroutine null and breaks StartCoroutine."
                : $"Coroutine prefix '{unit.PatchType.FullName}.{handler.Method.Name}' can return false on IEnumerator target '{targetType.FullName}.{targetMethod.Name}' without assigning '__result'; leaving '__result' null breaks StartCoroutine.";

            diagnostics.Add(new DoctorDiagnostic(
                RuleId: RuleIds.Sptil037CoroutinePrefixSkipWithoutResult,
                Severity: DiagnosticSeverity.Warning,
                Certainty: DiagnosticCertainty.ConfirmedTrap,
                Message: message,
                RecommendedFix: "Add 'ref Il2CppSystem.Collections.IEnumerator __result' and assign an empty IL2CPP enumerator before returning false.",
                AssemblyName: modAsm.ShortAssemblyName,
                AssemblyPath: modAsm.FilePath,
                SourceType: unit.PatchType.FullName,
                SourceMember: handler.Method.Name,
                TargetAssembly: definingAsm.ShortAssemblyName,
                TargetType: targetType.FullName,
                TargetMember: targetMethod.Name));
        }
    }

    private static bool IsTrivialAlwaysTruePrefix(List<IlInstruction> instructions)
    {
        var sawRet = false;
        for (var i = 0; i < instructions.Count; i++)
        {
            if (instructions[i].OpCode != OpCodes.Ret)
            {
                continue;
            }

            sawRet = true;
            var prevIdx = FindPrevNonNopIndex(instructions, i - 1);
            if (prevIdx < 0)
            {
                return false;
            }

            var prev = instructions[prevIdx];
            if (IsLdcOne(prev))
            {
                continue;
            }

            // Handle Debug-compiled / merged-epilogue return locals: ldc.i4.1; stloc.N; br.s ...; ldloc.N; ret
            if (TryGetLoadLocalIndex(prev, out var retLocalIndex) &&
                AllStoresToLocalAreConstantOne(instructions, retLocalIndex))
            {
                continue;
            }

            return false;
        }

        return sawRet;
    }

    private static int FindPrevNonNopIndex(List<IlInstruction> instructions, int startIndex)
    {
        for (var k = startIndex; k >= 0; k--)
        {
            if (instructions[k].OpCode != OpCodes.Nop)
            {
                return k;
            }
        }

        return -1;
    }

    private static bool IsLdcOne(IlInstruction inst) =>
        inst.OpCode == OpCodes.Ldc_I4_1 ||
        (inst.OpCode == OpCodes.Ldc_I4_S && inst.OperandInt32 == 1) ||
        (inst.OpCode == OpCodes.Ldc_I4 && inst.OperandInt32 == 1);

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

    private static bool AllStoresToLocalAreConstantOne(List<IlInstruction> instructions, int localIndex)
    {
        var sawStore = false;
        for (var i = 0; i < instructions.Count; i++)
        {
            var op = instructions[i].OpCode;
            // If the local's address is taken (ldloca), we cannot prove all writes are constant 1
            if ((op == OpCodes.Ldloca || op == OpCodes.Ldloca_S) && instructions[i].OperandInt32 == localIndex)
            {
                return false;
            }

            if (!TryGetStoreLocalIndex(instructions[i], out var storeIdx) || storeIdx != localIndex)
            {
                continue;
            }

            sawStore = true;
            var valIdx = FindPrevNonNopIndex(instructions, i - 1);
            if (valIdx < 0 || !IsLdcOne(instructions[valIdx]))
            {
                return false;
            }
        }

        return sawStore;
    }

    private static bool MethodWritesByRefArgument(InteropAssemblyIndex modAsm, List<IlInstruction> instructions, int argIndex)
    {
        // Track whether each evaluation-stack slot holds the address of the target byref argument (&__result).
        // This avoids breaking on unrelated ldind.* reads (e.g., __result = Build(__instance)) and removes arbitrary instruction caps.
        var stack = new List<bool>(16);
        var branchTargets = new HashSet<int>();
        foreach (var inst in instructions)
        {
            if (inst.OpCode.OperandType is OperandType.ShortInlineBrTarget or OperandType.InlineBrTarget)
            {
                branchTargets.Add(inst.OperandInt32);
            }
            else if (inst.OpCode.OperandType == OperandType.InlineSwitch && inst.SwitchTargets is not null)
            {
                foreach (var targetOffset in inst.SwitchTargets)
                {
                    branchTargets.Add(targetOffset);
                }
            }
        }

        for (var i = 0; i < instructions.Count; i++)
        {
            var inst = instructions[i];
            if (branchTargets.Contains(inst.Offset))
            {
                stack.Clear();
            }

            var op = inst.OpCode;
            if (op == OpCodes.Nop)
            {
                continue;
            }

            if (IsLoadArgInstruction(inst, argIndex))
            {
                stack.Add(true);
                continue;
            }

            if (op == OpCodes.Dup)
            {
                stack.Add(stack.Count > 0 && stack[^1]);
                continue;
            }

            if (op == OpCodes.Stind_Ref || op == OpCodes.Stobj)
            {
                var addrIsTarget = stack.Count >= 2 && stack[^2];
                PopBoolStack(stack, 2);
                if (addrIsTarget)
                {
                    return true;
                }

                continue;
            }

            if (op == OpCodes.Initobj)
            {
                var addrIsTarget = stack.Count >= 1 && stack[^1];
                PopBoolStack(stack, 1);
                if (addrIsTarget)
                {
                    return true;
                }

                continue;
            }

            if (IsIndirectLoadOpCode(op))
            {
                // Dereferencing consumes the address on top of stack and pushes the loaded value (never &__result).
                PopBoolStack(stack, 1);
                stack.Add(false);
                continue;
            }

            if (op == OpCodes.Call || op == OpCodes.Callvirt || op == OpCodes.Newobj)
            {
                if (TryDecodeCallSignatureForByRefCheck(modAsm, inst.OperandToken, out var sig))
                {
                    var hasThis = op != OpCodes.Newobj && sig.Header.IsInstance;
                    var paramCount = sig.ParameterTypes.Length;
                    var totalPop = paramCount + (hasThis ? 1 : 0);

                    if (op != OpCodes.Newobj && stack.Count >= totalPop)
                    {
                        var argBase = stack.Count - paramCount;
                        for (var p = 0; p < paramCount; p++)
                        {
                            if (sig.ParameterTypes[p].Kind == TypeSigKind.ByRef && stack[argBase + p])
                            {
                                return true;
                            }
                        }
                    }

                    PopBoolStack(stack, totalPop);
                    if (op == OpCodes.Newobj || !string.Equals(sig.ReturnType.FullName, "System.Void", StringComparison.Ordinal))
                    {
                        stack.Add(false);
                    }
                }
                else
                {
                    stack.Clear();
                }

                continue;
            }

            if (op == OpCodes.Ret || op == OpCodes.Throw || op == OpCodes.Rethrow || op == OpCodes.Endfinally || op == OpCodes.Leave || op == OpCodes.Leave_S)
            {
                stack.Clear();
                continue;
            }

            var popCount = GetStackPopCount(op.StackBehaviourPop);
            if (popCount < 0)
            {
                stack.Clear();
                continue;
            }

            PopBoolStack(stack, popCount);
            var pushCount = GetStackPushCount(op.StackBehaviourPush);
            for (var p = 0; p < pushCount; p++)
            {
                stack.Add(false);
            }
        }

        return false;
    }

    private static void PopBoolStack(List<bool> stack, int count)
    {
        if (count <= 0)
        {
            return;
        }

        if (count >= stack.Count)
        {
            stack.Clear();
        }
        else
        {
            stack.RemoveRange(stack.Count - count, count);
        }
    }

    private static int GetStackPopCount(StackBehaviour pop) => pop switch
    {
        StackBehaviour.Pop0 => 0,
        StackBehaviour.Pop1 or StackBehaviour.Popi or StackBehaviour.Popref => 1,
        StackBehaviour.Pop1_pop1 or StackBehaviour.Popi_pop1 or StackBehaviour.Popi_popi
            or StackBehaviour.Popi_popi8 or StackBehaviour.Popi_popr4 or StackBehaviour.Popi_popr8
            or StackBehaviour.Popref_pop1 or StackBehaviour.Popref_popi => 2,
        StackBehaviour.Popi_popi_popi or StackBehaviour.Popref_popi_popi or StackBehaviour.Popref_popi_popi8
            or StackBehaviour.Popref_popi_popr4 or StackBehaviour.Popref_popi_popr8 or StackBehaviour.Popref_popi_popref
            or StackBehaviour.Popref_popi_pop1 => 3,
        _ => -1,
    };

    private static int GetStackPushCount(StackBehaviour push) => push switch
    {
        StackBehaviour.Push0 => 0,
        StackBehaviour.Push1 or StackBehaviour.Pushi or StackBehaviour.Pushi8
            or StackBehaviour.Pushr4 or StackBehaviour.Pushr8 or StackBehaviour.Pushref => 1,
        StackBehaviour.Push1_push1 => 2,
        _ => 0,
    };

    private static bool IsIndirectLoadOpCode(OpCode op) =>
        op == OpCodes.Ldind_Ref ||
        op == OpCodes.Ldobj ||
        op == OpCodes.Ldind_I ||
        op == OpCodes.Ldind_I1 ||
        op == OpCodes.Ldind_I2 ||
        op == OpCodes.Ldind_I4 ||
        op == OpCodes.Ldind_I8 ||
        op == OpCodes.Ldind_U1 ||
        op == OpCodes.Ldind_U2 ||
        op == OpCodes.Ldind_U4 ||
        op == OpCodes.Ldind_R4 ||
        op == OpCodes.Ldind_R8;

    private static bool TryDecodeCallSignatureForByRefCheck(
        InteropAssemblyIndex modAsm,
        int token,
        out MethodSignature<TypeSig> decoded)
    {
        decoded = default;
        if (token == 0)
        {
            return false;
        }

        var mr = modAsm.MetadataReader;
        try
        {
            var handle = System.Reflection.Metadata.Ecma335.MetadataTokens.EntityHandle(token);
            if (handle.Kind == HandleKind.MethodSpecification)
            {
                handle = mr.GetMethodSpecification((MethodSpecificationHandle)handle).Method;
            }

            if (handle.Kind == HandleKind.MethodDefinition)
            {
                decoded = mr.GetMethodDefinition((MethodDefinitionHandle)handle)
                    .DecodeSignature(modAsm.SignatureProvider, default);
                return true;
            }

            if (handle.Kind == HandleKind.MemberReference)
            {
                var memRef = mr.GetMemberReference((MemberReferenceHandle)handle);
                if (memRef.GetKind() != MemberReferenceKind.Method)
                {
                    return false;
                }

                decoded = memRef.DecodeMethodSignature(modAsm.SignatureProvider, default);
                return true;
            }

            return false;
        }
        catch (Exception ex) when (ex is ArgumentException or BadImageFormatException)
        {
            return false;
        }
    }

    private static bool IsLoadArgInstruction(IlInstruction inst, int argIndex)
    {
        var op = inst.OpCode;
        if (op == OpCodes.Ldarg_0) return argIndex == 0;
        if (op == OpCodes.Ldarg_1) return argIndex == 1;
        if (op == OpCodes.Ldarg_2) return argIndex == 2;
        if (op == OpCodes.Ldarg_3) return argIndex == 3;
        if (op == OpCodes.Ldarg_S || op == OpCodes.Ldarg) return inst.OperandInt32 == argIndex;
        return false;
    }

    internal static (List<string> Callers, List<string> UncoveredCallers, int PatchedNamedCount, bool AllCallersPatched)
        PartitionInliningCallers(
            InlinedIntoInfo inlined,
            InteropUniverse universe,
            PatchHandlerKinds calleeHandlerKinds,
            IReadOnlyDictionary<(string AssemblyName, int MetadataToken), PatchHandlerKinds>? patchedCallerKindsByMethod)
    {
        var callers = inlined.Callers
            .Where(static c => !string.IsNullOrWhiteSpace(c))
            .Select(static c => c.Trim())
            .ToList();

        if (calleeHandlerKinds == PatchHandlerKinds.None ||
            patchedCallerKindsByMethod is null ||
            patchedCallerKindsByMethod.Count == 0 ||
            inlined.Count <= 0 ||
            callers.Count == 0)
        {
            return (callers, callers, 0, false);
        }

        var uncoveredCallers = new List<string>(callers.Count);
        var patchedNamedCount = 0;

        foreach (var caller in callers)
        {
            if (InteropInspector.TryResolveExactSingleCaller(universe, caller, out var callerAsm, out var callerToken) &&
                patchedCallerKindsByMethod.TryGetValue((callerAsm, callerToken), out var callerKinds) &&
                IsCallerHandlerKindCompatible(calleeHandlerKinds, callerKinds))
            {
                patchedNamedCount++;
            }
            else
            {
                uncoveredCallers.Add(caller);
            }
        }

        // Never suppress when PassSptInlineMarks truncated the caller list (Count > Callers.Length).
        var allCallersPatched = callers.Count == inlined.Count && uncoveredCallers.Count == 0 && patchedNamedCount == inlined.Count;
        return (callers, uncoveredCallers, patchedNamedCount, allCallersPatched);
    }

    internal static string BuildInlinedCallersRecommendedFix(
        InlinedIntoInfo inlined,
        IReadOnlyList<string> callers,
        IReadOnlyList<string> uncoveredCallers,
        int patchedNamedCount)
    {
        if (callers.Count == 0)
        {
            return "Patch the inlining caller(s) instead.";
        }

        if (patchedNamedCount <= 0)
        {
            var gameCallers = callers.Where(static c => !IsGlobalEngineOrBclMethodTarget(c)).ToList();
            if (gameCallers.Count == callers.Count)
            {
                return $"Patch the inlining caller(s): {string.Join(", ", callers)}.";
            }

            if (gameCallers.Count > 0)
            {
                return $"Patch the EFT/game inlining caller(s): {string.Join(", ", gameCallers)} (do not hook global engine/BCL callers).";
            }

            return "Do not patch global engine/BCL callers directly; patch an EFT/game caller higher in the call chain instead.";
        }

        var hiddenMoreCount = Math.Max(0, inlined.Count - callers.Count);
        var alreadyPatchedNote = string.Create(
            CultureInfo.InvariantCulture,
            $" ({patchedNamedCount} of {inlined.Count} already patched)");

        if (uncoveredCallers.Count == 0)
        {
            return string.Create(
                CultureInfo.InvariantCulture,
                $"Patch the remaining {hiddenMoreCount} unlisted inlining caller(s){alreadyPatchedNote}.");
        }

        var moreFixNote = hiddenMoreCount > 0
            ? string.Create(CultureInfo.InvariantCulture, $" and {hiddenMoreCount} more unlisted caller(s)")
            : string.Empty;
        var remainingGameCallers = uncoveredCallers.Where(static c => !IsGlobalEngineOrBclMethodTarget(c)).ToList();

        if (remainingGameCallers.Count == uncoveredCallers.Count)
        {
            return $"Patch the remaining inlining caller(s): {string.Join(", ", uncoveredCallers)}{moreFixNote}{alreadyPatchedNote}.";
        }

        if (remainingGameCallers.Count > 0)
        {
            return string.Create(
                CultureInfo.InvariantCulture,
                $"Patch the remaining EFT/game inlining caller(s): {string.Join(", ", remainingGameCallers)}{moreFixNote} (do not hook global engine/BCL callers; {patchedNamedCount} of {inlined.Count} already patched).");
        }

        return $"Do not patch global engine/BCL callers directly; patch an EFT/game caller higher in the call chain instead{moreFixNote}{alreadyPatchedNote}.";
    }

    private static void CheckInlinedTarget(
        InteropAssemblyIndex modAsm,
        DiscoveredPatchUnit unit,
        InteropUniverse universe,
        InteropAssemblyIndex definingAsm,
        IndexedType targetType,
        IndexedMethod targetMethod,
        long targetRva,
        IReadOnlyDictionary<(string AssemblyName, int MetadataToken), PatchHandlerKinds>? patchedCallerKindsByMethod,
        List<DoctorDiagnostic> diagnostics)
    {
        if (targetMethod.InlinedInto is { } inlined)
        {
            var rvaSuffix = targetRva > 0
                ? string.Create(CultureInfo.InvariantCulture, $" (RVA 0x{targetRva:X})")
                : string.Empty;

            if (inlined.Count > 0)
            {
                var calleeHandlerKinds = ComputeActiveHandlerKinds(unit.Handlers);
                var (callers, uncoveredCallers, patchedNamedCount, allCallersPatched) =
                    PartitionInliningCallers(inlined, universe, calleeHandlerKinds, patchedCallerKindsByMethod);
                if (allCallersPatched)
                {
                    return;
                }
                var more = callers.Count > 0 && inlined.Count > callers.Count
                    ? $" and {inlined.Count - callers.Count} more"
                    : string.Empty;
                var callersList = callers.Count > 0
                    ? string.Join(", ", callers)
                    : $"{inlined.Count} native function(s)";
                string directNote;
                if (inlined.DirectCalls > 0)
                {
                    directNote = $"({inlined.DirectCalls} direct calls still reach it)";
                }
                else if (!targetMethod.IsConstructor && IsUnityEngineMessage(targetMethod, universe))
                {
                    directNote = "(0 direct native calls; Unity message dispatch may still invoke it)";
                }
                else if (targetMethod.IsVirtual)
                {
                    directNote = "(0 direct native calls; virtual/interface dispatch may still invoke it)";
                }
                else
                {
                    directNote = "(0 direct native calls)";
                }

                var recommendedFix = BuildInlinedCallersRecommendedFix(inlined, callers, uncoveredCallers, patchedNamedCount);

                diagnostics.Add(new DoctorDiagnostic(
                    RuleId: RuleIds.Sptil008InlinedTarget,
                    Severity: DiagnosticSeverity.Warning,
                    Certainty: DiagnosticCertainty.ConfirmedTrap,
                    Message: $"Target '{targetType.FullName}.{targetMethod.Name}'{rvaSuffix} is AOT-inlined into {callersList}{more} {directNote}; calls from those functions skip this patch.",
                    RecommendedFix: recommendedFix,
                    AssemblyName: modAsm.ShortAssemblyName,
                    AssemblyPath: modAsm.FilePath,
                    SourceType: unit.PatchType.FullName,
                    SourceMember: unit.TargetProviderMemberName,
                    TargetAssembly: definingAsm.ShortAssemblyName,
                    TargetType: targetType.FullName,
                    TargetMember: targetMethod.Name));
                return;
            }

            var stubCallers = inlined.Callers
                .Where(static c => !string.IsNullOrWhiteSpace(c))
                .Select(static c => c.Trim())
                .ToList();

            if (inlined.DirectCalls != 0)
            {
                return;
            }

            if (!targetMethod.IsConstructor && IsUnityEngineMessage(targetMethod, universe))
            {
                return;
            }

            var trimmedForwardsTo = inlined.ForwardsTo?.Trim();
            string stubMsg;
            string stubFix;

            if (!string.IsNullOrEmpty(trimmedForwardsTo))
            {
                if (IsGlobalEngineOrBclMethodTarget(trimmedForwardsTo))
                {
                    var fallbackGameCallers = stubCallers.Where(static c => !IsGlobalEngineOrBclMethodTarget(c)).ToList();
                    stubMsg =
                        $"Target '{targetType.FullName}.{targetMethod.Name}'{rvaSuffix} is a small stub never called directly by the game; its callers inlined it and forward only to global engine/BCL method '{trimmedForwardsTo}'.";
                    stubFix = fallbackGameCallers.Count > 0
                        ? $"Do not patch global engine/BCL method '{trimmedForwardsTo}'; patch EFT/game caller(s) instead: {string.Join(", ", fallbackGameCallers)}."
                        : $"Do not patch global engine/BCL method '{trimmedForwardsTo}'; patch the EFT/game calling methods instead unless reached via delegate/reflection.";
                }
                else
                {
                    stubMsg =
                        $"Target '{targetType.FullName}.{targetMethod.Name}'{rvaSuffix} is a small stub never called directly by the game; its callers inlined it and call '{trimmedForwardsTo}' instead.";
                    stubFix =
                        $"Patch '{trimmedForwardsTo}' instead unless reached via delegate/reflection.";
                }
            }
            else
            {
                stubMsg =
                    $"Target '{targetType.FullName}.{targetMethod.Name}'{rvaSuffix} is a small method never called directly by the game; its callers most likely inlined it.";
                stubFix =
                    "Patch the calling methods instead unless reached via delegate/reflection.";
            }

            diagnostics.Add(new DoctorDiagnostic(
                RuleId: RuleIds.Sptil008InlinedTarget,
                Severity: DiagnosticSeverity.Warning,
                Certainty: DiagnosticCertainty.ConfirmedTrap,
                Message: stubMsg,
                RecommendedFix: stubFix,
                AssemblyName: modAsm.ShortAssemblyName,
                AssemblyPath: modAsm.FilePath,
                SourceType: unit.PatchType.FullName,
                SourceMember: unit.TargetProviderMemberName,
                TargetAssembly: definingAsm.ShortAssemblyName,
                TargetType: targetType.FullName,
                TargetMember: targetMethod.Name));
            return;
        }

        // Cross-platform PdataIndex leaf-function fallback (mirrors Il2CppDetourMethodPatcher.cs:472-486)
        if (!targetMethod.IsConstructor &&
            !targetMethod.IsVirtual &&
            !targetMethod.IsAbstract &&
            targetMethod.CallerCount == 0 &&
            !IsUnityEngineMessage(targetMethod, universe) &&
            universe.PdataIndex.IsAvailable &&
            targetRva > 0 &&
            !universe.PdataIndex.Contains(targetRva))
        {
            diagnostics.Add(new DoctorDiagnostic(
                RuleId: RuleIds.Sptil008InlinedTarget,
                Severity: DiagnosticSeverity.Warning,
                Certainty: DiagnosticCertainty.ConfirmedTrap,
                Message: $"Target '{targetType.FullName}.{targetMethod.Name}' is a leaf function with CallerCount=0 and no GameAssembly.dll .pdata unwind entry (RVA 0x{targetRva:X}), so native callers most likely inlined it.",
                RecommendedFix: "Patch the calling method instead.",
                AssemblyName: modAsm.ShortAssemblyName,
                AssemblyPath: modAsm.FilePath,
                SourceType: unit.PatchType.FullName,
                SourceMember: unit.TargetProviderMemberName,
                TargetAssembly: definingAsm.ShortAssemblyName,
                TargetType: targetType.FullName,
                TargetMember: targetMethod.Name));
        }
    }

    private static void CheckGenericSharedBody(
        InteropAssemblyIndex modAsm,
        DiscoveredPatchUnit unit,
        InteropUniverse universe,
        InteropAssemblyIndex definingAsm,
        PatchTargetQuery query,
        IndexedType targetType,
        IndexedMethod targetMethod,
        IReadOnlyList<TypeSig>? effectiveTypeArgs,
        List<DoctorDiagnostic> diagnostics)
    {
        if (targetMethod.IsGenericMethod)
        {
            diagnostics.Add(new DoctorDiagnostic(
                RuleId: RuleIds.Sptil009GenericSharedBody,
                Severity: DiagnosticSeverity.Warning,
                Certainty: DiagnosticCertainty.ConfirmedTrap,
                Message: $"Target '{targetType.FullName}.{targetMethod.Name}' is a generic method; IL2CPP shares one native body across reference-type instantiations, so detours intercept unrelated calls.",
                RecommendedFix: "Patch a non-generic caller or non-generic inner helper instead.",
                AssemblyName: modAsm.ShortAssemblyName,
                AssemblyPath: modAsm.FilePath,
                SourceType: unit.PatchType.FullName,
                SourceMember: unit.TargetProviderMemberName,
                TargetAssembly: definingAsm.ShortAssemblyName,
                TargetType: targetType.FullName,
                TargetMember: targetMethod.Name));
            return;
        }

        if (targetType.GenericArity <= 0)
        {
            return;
        }

        bool hasRefTypeArg;
        if (effectiveTypeArgs is { Count: > 0 } typeArgs && typeArgs.Count == targetType.GenericArity)
        {
            hasRefTypeArg = typeArgs.Any(arg => !universe.IsClrValueType(arg));
        }
        else
        {
            hasRefTypeArg = targetType.GenericParamIsValueTypeConstrained.Any(static isStruct => !isStruct);
        }

        if (hasRefTypeArg)
        {
            var displayTargetType = FormatGenericTargetTypeDisplay(query.TargetType, targetType, effectiveTypeArgs);
            diagnostics.Add(new DoctorDiagnostic(
                RuleId: RuleIds.Sptil009GenericSharedBody,
                Severity: DiagnosticSeverity.Warning,
                Certainty: DiagnosticCertainty.ConfirmedTrap,
                Message: $"Target '{displayTargetType}.{targetMethod.Name}' is declared on a generic IL2CPP class with reference-type generic parameter(s), sharing one native body across all reference-type instantiations; Il2CppDetourMethodPatcher calls Il2CppObjectPool.Get<T> on Original.DeclaringType before handlers run, poisoning the pool cache for sibling instantiations.",
                RecommendedFix: "Patch a non-generic subclass/caller or attach a helper MonoBehaviour instead; waive only when no sibling instantiation reaches the shared body.",
                AssemblyName: modAsm.ShortAssemblyName,
                AssemblyPath: modAsm.FilePath,
                SourceType: unit.PatchType.FullName,
                SourceMember: unit.TargetProviderMemberName,
                TargetAssembly: definingAsm.ShortAssemblyName,
                TargetType: targetType.FullName,
                TargetMember: targetMethod.Name));
        }
    }

    private static string FormatGenericTargetTypeDisplay(
        TypeSig queryTargetType,
        IndexedType targetType,
        IReadOnlyList<TypeSig>? effectiveTypeArgs)
    {
        var typeArgs = effectiveTypeArgs is { Count: > 0 } && effectiveTypeArgs.Count == targetType.GenericArity
            ? effectiveTypeArgs
            : queryTargetType.Kind == TypeSigKind.GenericInstantiation
                ? queryTargetType.GenericArguments
                : null;

        if (typeArgs is not { Count: > 0 } ||
            !targetType.FullName.Contains('+', StringComparison.Ordinal))
        {
            return queryTargetType.ToDisplayString();
        }

        var segments = targetType.FullName.Split('+');
        var formatted = new string[segments.Length];
        var argIndex = 0;

        for (var i = 0; i < segments.Length; i++)
        {
            var seg = segments[i];
            var tickIdx = seg.IndexOf('`', StringComparison.Ordinal);
            if (tickIdx > 0 &&
                int.TryParse(seg.AsSpan(tickIdx + 1), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var arity) &&
                arity > 0 &&
                argIndex + arity <= typeArgs.Count)
            {
                var argDisplay = string.Join(
                    ", ",
                    typeArgs.Skip(argIndex).Take(arity).Select(static a => a.ToDisplayString()));
                formatted[i] = $"{seg[..tickIdx]}<{argDisplay}>";
                argIndex += arity;
            }
            else
            {
                formatted[i] = seg;
            }
        }

        return string.Join('+', formatted);
    }

    private static void EmitSptil005IfDeclaringTypeIsIl2Cpp(
        InteropAssemblyIndex modAsm,
        DiscoveredPatchUnit unit,
        InteropUniverse universe,
        PatchTargetQuery query,
        List<DoctorDiagnostic> diagnostics)
    {
        var declaringType = universe.ResolveType(query.TargetType.AssemblyName, query.TargetType.FullName, out var declAsm);
        if (declaringType is null || declAsm is null)
        {
            return;
        }

        var isIl2CppDeclaringType =
            universe.GetAssemblyTier(declAsm.ShortAssemblyName) == AssemblyOriginTier.Interop ||
            universe.IsIl2CppObjectType(declaringType);
        if (!isIl2CppDeclaringType)
        {
            return;
        }

        var declaringIsClrValueType = universe.IsClrValueType(new TypeSig(TypeSigKind.Named, declAsm.ShortAssemblyName, declaringType.FullName));
        foreach (var handler in unit.Handlers)
        {
            foreach (var p in handler.Method.Parameters)
            {
                if (p.Name.Length > 3 &&
                    p.Name.StartsWith("___", StringComparison.Ordinal))
                {
                    var fieldName = p.Name[3..];
                    if (declaringIsClrValueType && IsBindableClrFieldSpec(declaringType, fieldName))
                    {
                        continue;
                    }

                    diagnostics.Add(new DoctorDiagnostic(
                        RuleId: RuleIds.Sptil005TripleUnderscoreField,
                        Severity: DiagnosticSeverity.Error,
                        Certainty: DiagnosticCertainty.ConfirmedTrap,
                        Message: $"Patch method '{unit.PatchType.FullName}.{handler.Method.Name}' uses Harmony triple-underscore parameter '{p.Name}', which fails on IL2CPP wrapper types where fields are generated as properties.",
                        RecommendedFix: $"Access '__instance.{fieldName}' property directly instead of '{p.Name}'.",
                        AssemblyName: modAsm.ShortAssemblyName,
                        AssemblyPath: modAsm.FilePath,
                        SourceType: unit.PatchType.FullName,
                        SourceMember: handler.Method.Name,
                        TargetAssembly: declAsm.ShortAssemblyName,
                        TargetType: declaringType.FullName,
                        TargetMember: query.MemberName));
                }
            }
        }
    }

    private static void CheckSelfContainedHandlerTrapsWhenTargetUnresolved(
        InteropAssemblyIndex modAsm,
        DiscoveredPatchUnit unit,
        bool modReferencesIl2Cpp,
        List<DoctorDiagnostic> diagnostics)
    {
        if (!modReferencesIl2Cpp)
        {
            return;
        }

        foreach (var handler in unit.Handlers)
        {
            if (!handler.HasRemovedSptAttribute && handler.HasUnsupportedHarmonyIlAttribute)
            {
                diagnostics.Add(new DoctorDiagnostic(
                    RuleId: RuleIds.Sptil004RemovedPatchKind,
                    Severity: DiagnosticSeverity.Error,
                    Certainty: DiagnosticCertainty.ConfirmedTrap,
                    Message: $"Patch method '{unit.PatchType.FullName}.{handler.Method.Name}' uses [{handler.RemovedOrUnsupportedAttributeName}] in an IL2CPP plugin assembly.",
                    RecommendedFix: "Replace IL transpiler or ILManipulator with [PatchPrefix], [PatchPostfix], or [PatchFinalizer].",
                    AssemblyName: modAsm.ShortAssemblyName,
                    AssemblyPath: modAsm.FilePath,
                    SourceType: unit.PatchType.FullName,
                    SourceMember: handler.Method.Name,
                    TargetAssembly: null,
                    TargetType: null,
                    TargetMember: null));
            }

            foreach (var p in handler.Method.Parameters)
            {
                if (p.Name.Length > 3 &&
                    p.Name.StartsWith("___", StringComparison.Ordinal))
                {
                    var fieldName = p.Name[3..];
                    diagnostics.Add(new DoctorDiagnostic(
                        RuleId: RuleIds.Sptil005TripleUnderscoreField,
                        Severity: DiagnosticSeverity.Error,
                        Certainty: DiagnosticCertainty.ConfirmedTrap,
                        Message: $"Patch method '{unit.PatchType.FullName}.{handler.Method.Name}' uses Harmony triple-underscore parameter '{p.Name}', which fails on IL2CPP wrapper types where fields are generated as properties.",
                        RecommendedFix: $"Access '__instance.{fieldName}' property directly instead of '{p.Name}'.",
                        AssemblyName: modAsm.ShortAssemblyName,
                        AssemblyPath: modAsm.FilePath,
                        SourceType: unit.PatchType.FullName,
                        SourceMember: handler.Method.Name,
                        TargetAssembly: null,
                        TargetType: null,
                        TargetMember: null));
                }
            }
        }
    }

    private sealed record HarmonyArgumentTarget(int? Index, string? OriginalName);

    private static bool IsBindableClrFieldSpec(IndexedType type, string fieldSpec)
    {
        if (IsAllAsciiDigits(fieldSpec))
        {
            if (!int.TryParse(fieldSpec, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var fieldIndex) ||
                fieldIndex < 0)
            {
                return false;
            }

            var declaredIndex = 0;
            foreach (var field in type.AllFields)
            {
                if (field.IsLiteral)
                {
                    continue;
                }

                if (declaredIndex == fieldIndex)
                {
                    return !IsSyntheticIl2CppFieldName(field.Name);
                }

                declaredIndex++;
            }

            return false;
        }

        return type.AllFields.Any(f =>
                   !f.IsLiteral &&
                   string.Equals(f.Name, fieldSpec, StringComparison.Ordinal)) &&
               !type.HasField("NativeFieldInfoPtr_" + fieldSpec) &&
               !type.HasField("NativeFieldOffset_" + fieldSpec) &&
               !IsSyntheticIl2CppFieldName(fieldSpec);
    }

    private static bool IsAllAsciiDigits(string text)
    {
        if (text.Length == 0)
        {
            return false;
        }

        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] < '0' || text[i] > '9')
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsSyntheticIl2CppFieldName(string name) =>
        string.Equals(name, "NativeClassPtr", StringComparison.Ordinal) ||
        name.StartsWith("NativeFieldInfoPtr_", StringComparison.Ordinal) ||
        name.StartsWith("NativeFieldOffset_", StringComparison.Ordinal) ||
        name.StartsWith("NativeMethodInfoPtr_", StringComparison.Ordinal) ||
        name.StartsWith("NativeInterfaceMethodInfoPtr_", StringComparison.Ordinal) ||
        name.StartsWith("NativeDirectCallPtr_", StringComparison.Ordinal);

    private static bool TryResolveExpectedPatchParameterType(
        PatchTargetQuery query,
        IndexedType targetType,
        IndexedMethod targetMethod,
        IReadOnlyList<TypeSig>? effectiveTypeArgs,
        string patchParamName,
        HarmonyArgumentTarget? harmonyArgMapping,
        out TypeSig expected,
        out bool voidResultError)
    {
        expected = null!;
        voidResultError = false;

        var typeArgs = effectiveTypeArgs ?? query.TargetType.GenericArguments;
        var methodArgs = query.GenericMethodArguments;

        if (harmonyArgMapping is not null)
        {
            if (harmonyArgMapping.Index is { } mappedIdx)
            {
                if (mappedIdx >= 0 && mappedIdx < targetMethod.Parameters.Count)
                {
                    expected = targetMethod.Parameters[mappedIdx].Type.Substitute(typeArgs, methodArgs);
                    return true;
                }

                return false;
            }

            if (!string.IsNullOrEmpty(harmonyArgMapping.OriginalName))
            {
                patchParamName = harmonyArgMapping.OriginalName;
            }
        }

        if (string.IsNullOrEmpty(patchParamName))
        {
            return false;
        }

        if (patchParamName == "__instance")
        {
            if (targetMethod.IsStatic)
            {
                return false;
            }

            expected = query.TargetType.Kind == TypeSigKind.GenericInstantiation
                ? query.TargetType
                : new TypeSig(TypeSigKind.Named, targetType.Assembly.ShortAssemblyName, targetType.FullName);
            return true;
        }

        if (patchParamName == "__result")
        {
            // Constructors have void return type in CLR and Harmony PatchSignatureCheck (use __instance, not __result).
            if (targetMethod.IsConstructor)
            {
                voidResultError = true;
                return false;
            }

            var ret = targetMethod.ReturnType.Substitute(typeArgs, methodArgs);
            if (ret.FullName == "System.Void")
            {
                voidResultError = true;
                return false;
            }

            expected = ret;
            return true;
        }

        if (patchParamName.StartsWith("__", StringComparison.Ordinal))
        {
            if (!int.TryParse(patchParamName.AsSpan(2), out var posIndex) ||
                posIndex < 0 ||
                posIndex >= targetMethod.Parameters.Count)
            {
                return false;
            }

            expected = targetMethod.Parameters[posIndex].Type.Substitute(typeArgs, methodArgs);
            return true;
        }

        foreach (var tp in targetMethod.Parameters)
        {
            if (string.Equals(tp.Name, patchParamName, StringComparison.Ordinal))
            {
                expected = tp.Type.Substitute(typeArgs, methodArgs);
                return true;
            }
        }

        return false;
    }

    internal static bool IsGlobalEngineOrBclMethodTarget(string? methodDescription)
    {
        if (string.IsNullOrWhiteSpace(methodDescription))
        {
            return false;
        }

        var normalized = methodDescription.Trim();
        const string globalPrefix = "global::";
        if (normalized.StartsWith(globalPrefix, StringComparison.Ordinal))
        {
            normalized = normalized[globalPrefix.Length..];
        }

        return normalized.StartsWith("UnityEngine.", StringComparison.Ordinal) ||
               normalized.StartsWith("UnityEngineInternal.", StringComparison.Ordinal) ||
               normalized.StartsWith("Unity.", StringComparison.Ordinal) ||
               normalized.StartsWith("TMPro.", StringComparison.Ordinal) ||
               normalized.StartsWith("System.", StringComparison.Ordinal) ||
               normalized.StartsWith("Il2CppSystem.", StringComparison.Ordinal) ||
               normalized.StartsWith("Il2CppMono.", StringComparison.Ordinal) ||
               normalized.StartsWith("Mono.", StringComparison.Ordinal) ||
               normalized.StartsWith("Microsoft.", StringComparison.Ordinal) ||
               normalized.StartsWith("Il2CppInterop.", StringComparison.Ordinal);
    }

    internal static bool IsUnityEngineMessage(IndexedMethod method, InteropUniverse universe)
    {
        if (!UnityEngineMessageNames.Contains(method.Name) &&
            !method.Name.StartsWith("On", StringComparison.Ordinal))
        {
            return false;
        }

        return universe.IsUnityEngineMessageHost(method.DeclaringType);
    }

    private enum QueryResolutionStatus
    {
        Resolved = 0,
        MissingTarget = 1,
        UnresolvedDynamicPdm = 2,
    }

    private sealed record QueryResolution(
        QueryResolutionStatus Status,
        InteropAssemblyIndex? DefiningAssembly,
        IndexedMethod? TargetMethod,
        string? FailureReason,
        IReadOnlyList<TypeSig>? EffectiveDeclaringTypeArguments = null,
        bool ResolvedViaInheritedBase = false,
        string? QueriedTypeFullName = null);

    internal static bool TryResolveStaticQueryInUniverse(
        InteropUniverse universe,
        PatchTargetQuery query,
        out InteropAssemblyIndex? definingAssembly,
        out IndexedMethod? targetMethod,
        out IReadOnlyList<TypeSig>? effectiveDeclaringTypeArguments)
    {
        var res = ResolveQueryInUniverse(universe, query);
        if (res.Status == QueryResolutionStatus.Resolved && res.DefiningAssembly is not null && res.TargetMethod is not null)
        {
            definingAssembly = res.DefiningAssembly;
            targetMethod = res.TargetMethod;
            effectiveDeclaringTypeArguments = res.EffectiveDeclaringTypeArguments;
            return true;
        }

        definingAssembly = null;
        targetMethod = null;
        effectiveDeclaringTypeArguments = null;
        return false;
    }

    private static QueryResolution ResolveQueryInUniverse(InteropUniverse universe, PatchTargetQuery query)
    {
        if (query.ExactMetadataToken is { } exactToken && !string.IsNullOrWhiteSpace(query.ExactAssemblyName))
        {
            var exactAsm = universe.TryGetAssembly(query.ExactAssemblyName);
            var exactMethod = exactAsm?.FindMethodByMetadataToken(exactToken);
            if (exactAsm is not null && exactMethod is not null)
            {
                var isDeclaredOnly = query.ExplicitBindingFlags.HasValue &&
                                     (query.ExplicitBindingFlags.Value & BindingFlags.DeclaredOnly) != 0;
                var queriedFullName = query.TargetType.FullName;
                var canonicalQueriedFullName = queriedFullName;
                if (!string.IsNullOrWhiteSpace(queriedFullName))
                {
                    var resolvedQueried = universe.ResolveType(query.TargetType.AssemblyName, queriedFullName, out _);
                    if (resolvedQueried is not null)
                    {
                        canonicalQueriedFullName = resolvedQueried.FullName;
                    }
                    else
                    {
                        canonicalQueriedFullName = queriedFullName.Replace('/', '+');
                    }
                }

                var resolvedViaInherited = !isDeclaredOnly &&
                                           !string.IsNullOrWhiteSpace(canonicalQueriedFullName) &&
                                           !string.Equals(canonicalQueriedFullName, exactMethod.DeclaringType.FullName, StringComparison.Ordinal) &&
                                           !string.Equals(
                                               canonicalQueriedFullName.Replace('+', '.'),
                                               exactMethod.DeclaringType.FullName.Replace('+', '.'),
                                               StringComparison.Ordinal);
                return new QueryResolution(
                    QueryResolutionStatus.Resolved,
                    exactAsm,
                    exactMethod,
                    null,
                    query.DeclaringTypeArguments ?? query.TargetType.GenericArguments,
                    ResolvedViaInheritedBase: resolvedViaInherited,
                    QueriedTypeFullName: queriedFullName);
            }
        }

        var startType = universe.ResolveType(query.TargetType.AssemblyName, query.TargetType.FullName, out var startAsm);
        if (startType is null || startAsm is null)
        {
            return new QueryResolution(
                QueryResolutionStatus.MissingTarget,
                null,
                null,
                $"Target type '{query.TargetType.ToDisplayString()}' was not found in SPT 5.0 assemblies.");
        }

        var curType = startType;
        var curAsm = startAsm;
        var curTypeArgs = query.DeclaringTypeArguments ?? query.TargetType.GenericArguments;
        var depth = 0;

        while (curType is not null && curAsm is not null && depth < 24)
        {
            var matched = MatchMemberOnSingleType(universe, curType, query, curTypeArgs, isInheritedBase: depth > 0);
            if (matched is not null)
            {
                return new QueryResolution(
                    QueryResolutionStatus.Resolved,
                    curAsm,
                    matched,
                    null,
                    curTypeArgs,
                    ResolvedViaInheritedBase: depth > 0,
                    QueriedTypeFullName: startType.FullName);
            }

            depth++;

            // Constructors, ByNativeName, and BindingFlags.DeclaredOnly stay on the queried type
            if (query.Kind is TargetMemberKind.Constructor or TargetMemberKind.StaticConstructor or TargetMemberKind.ByNativeName ||
                (query.ExplicitBindingFlags.HasValue && (query.ExplicitBindingFlags.Value & BindingFlags.DeclaredOnly) != 0))
            {
                break;
            }

            if (curType.BaseType is null)
            {
                break;
            }

            var substitutedBase = curType.BaseType.Substitute(curTypeArgs, null);
            curTypeArgs = substitutedBase.GenericArguments;
            curType = universe.ResolveType(substitutedBase.AssemblyName, substitutedBase.FullName, out curAsm);
        }

        if (query.Kind == TargetMemberKind.ByNativeName &&
            (startType.HasPdmMethods ||
             query.MemberName.Contains("g__", StringComparison.Ordinal) ||
             query.MemberName.Contains('<', StringComparison.Ordinal)))
        {
            return new QueryResolution(
                QueryResolutionStatus.UnresolvedDynamicPdm,
                startAsm,
                null,
                $"Il2CppMethods.ByNativeName('{startType.FullName}', '{query.MemberName}') targets a compiler-generated/PDM local function whose native symbol resides only in global-metadata.dat.");
        }

        return new QueryResolution(
            QueryResolutionStatus.MissingTarget,
            startAsm,
            null,
            $"Target member '{query.TargetType.ToDisplayString()}.{query.MemberName}' was not found on '{startType.FullName}'.");
    }

    private static IndexedMethod? MatchMemberOnSingleType(
        InteropUniverse universe,
        IndexedType type,
        PatchTargetQuery query,
        IReadOnlyList<TypeSig>? effectiveTypeArgs,
        bool isInheritedBase = false)
    {
        switch (query.Kind)
        {
            case TargetMemberKind.PropertyGetter:
            {
                var prop = type.FindProperty(query.MemberName);
                if (prop?.Getter is not null)
                {
                    return prop.Getter;
                }

                var fallback = type.FindMethods($"get_{query.MemberName}");
                return fallback.Count > 0 ? fallback[0] : null;
            }

            case TargetMemberKind.PropertySetter:
            {
                var prop = type.FindProperty(query.MemberName);
                if (prop?.Setter is not null)
                {
                    return prop.Setter;
                }

                var fallback = type.FindMethods($"set_{query.MemberName}");
                return fallback.Count > 0 ? fallback[0] : null;
            }

            case TargetMemberKind.ByNativeName:
                return type.FindMethodByObfuscatedOrSanitizedName(query.MemberName);

            case TargetMemberKind.Constructor:
            case TargetMemberKind.StaticConstructor:
            {
                var ctorName = query.Kind == TargetMemberKind.StaticConstructor ? ".cctor" : ".ctor";
                var ctors = type.FindMethods(ctorName);
                if (query.ExplicitBindingFlags is { } cFlags)
                {
                    ctors = ctors.Where(m => MatchesMethodBindingFlags(m, cFlags, isInheritedBase)).ToList();
                }
                return SelectOverload(universe, type, ctors, query.ParameterTypes, genericArity: null);
            }

            default:
            {
                var candidates = type.FindMethods(query.MemberName);
                if (candidates.Count == 0 && !query.MemberName.Contains('.', StringComparison.Ordinal))
                {
                    // Fallback if explicit interface implementation method name was queried without prefix
                    var suffix = $".{query.MemberName}";
                    candidates = type.AllMethods.Where(m => m.Name.EndsWith(suffix, StringComparison.Ordinal)).ToList();
                }

                if (query.ExplicitBindingFlags is { } mFlags)
                {
                    candidates = candidates.Where(m => MatchesMethodBindingFlags(m, mFlags, isInheritedBase)).ToList();
                }

                int? expectedGenArity = query.GenericMethodArguments?.Count;
                return SelectOverload(universe, type, candidates, query.ParameterTypes, expectedGenArity, effectiveTypeArgs);
            }
        }
    }

    internal static bool MatchesMethodBindingFlags(IndexedMethod method, BindingFlags flags, bool isInheritedBase)
    {
        if (method.IsStatic)
        {
            if ((flags & BindingFlags.Static) == 0)
            {
                return false;
            }

            if (isInheritedBase && (flags & BindingFlags.FlattenHierarchy) == 0)
            {
                return false;
            }
        }
        else if ((flags & BindingFlags.Instance) == 0)
        {
            return false;
        }

        var access = method.Attributes & MethodAttributes.MemberAccessMask;
        if (access == MethodAttributes.Public)
        {
            return (flags & BindingFlags.Public) != 0;
        }

        if (isInheritedBase && access == MethodAttributes.Private)
        {
            return false;
        }

        return (flags & BindingFlags.NonPublic) != 0;
    }

    private static IndexedMethod? SelectOverload(
        InteropUniverse universe,
        IndexedType declaringType,
        IReadOnlyList<IndexedMethod> candidates,
        IReadOnlyList<TypeSig>? parameterTypes,
        int? genericArity,
        IReadOnlyList<TypeSig>? declaringTypeArgs = null)
    {
        if (candidates.Count == 0)
        {
            return null;
        }

        IEnumerable<IndexedMethod> filtered = candidates;
        if (genericArity.HasValue)
        {
            filtered = filtered.Where(m => m.GenericArity == genericArity.Value);
        }

        if (parameterTypes is not null)
        {
            var exact = filtered
                .Where(m => m.Parameters.Count == parameterTypes.Count &&
                            ParameterListMatches(m.Parameters, parameterTypes, declaringTypeArgs))
                .ToList();
            if (exact.Count > 0)
            {
                return exact[0];
            }
            return null;
        }

        var list = filtered.ToList();
        if (list.Count == 0)
        {
            return null;
        }

        if (list.Count == 1)
        {
            return list[0];
        }

        // When no parameter types are specified, prefer non-synthetic native methods on generated wrappers,
        // and for constructors on IL2CPP wrappers prefer non-(IntPtr) constructor if unambiguous
        var nonSynthetic = list.Where(m => !InteropInspector.IsSyntheticOverloadPriority(universe, declaringType, m)).ToList();
        if (nonSynthetic.Count == 1)
        {
            return nonSynthetic[0];
        }

        var pool = nonSynthetic.Count > 0 ? nonSynthetic : list;
        if (pool[0].Name == ".ctor" && pool.Count > 1)
        {
            var nonPtr = pool.Where(static c => !(c.Parameters.Count == 1 && c.Parameters[0].Type.FullName == "System.IntPtr")).ToList();
            if (nonPtr.Count == 1)
            {
                return nonPtr[0];
            }
        }

        _ = declaringType;
        return pool[0];
    }

    private static bool ParameterListMatches(
        IReadOnlyList<MethodParamInfo> candidateParams,
        IReadOnlyList<TypeSig> queriedParams,
        IReadOnlyList<TypeSig>? declaringTypeArgs)
    {
        for (var i = 0; i < candidateParams.Count; i++)
        {
            var candSig = candidateParams[i].Type.Substitute(declaringTypeArgs, null).UnwrapByRef();
            var querySig = queriedParams[i].UnwrapByRef();

            if (candSig.Kind is TypeSigKind.TypeParameter or TypeSigKind.MethodParameter)
            {
                continue;
            }

            if (!TypeNamesEquivalent(candSig, querySig))
            {
                return false;
            }
        }

        return true;
    }

    private static bool TypeNamesEquivalent(TypeSig a, TypeSig b)
    {
        if (string.Equals(a.FullName, b.FullName, StringComparison.Ordinal))
        {
            if (a.Kind == TypeSigKind.GenericInstantiation &&
                b.Kind == TypeSigKind.GenericInstantiation &&
                a.GenericArguments is not null &&
                b.GenericArguments is not null &&
                a.GenericArguments.Count == b.GenericArguments.Count)
            {
                for (var i = 0; i < a.GenericArguments.Count; i++)
                {
                    if (!TypeNamesEquivalent(a.GenericArguments[i], b.GenericArguments[i]))
                    {
                        return false;
                    }
                }
            }
            return true;
        }

        // Normalize nested '+' vs '.'
        return string.Equals(a.FullName.Replace('+', '.'), b.FullName.Replace('+', '.'), StringComparison.Ordinal);
    }

    private sealed record PatchHandlerInfo(
        IndexedMethod Method,
        bool IsSignatureCheckedHandler,
        PatchHandlerKinds HandlerKinds,
        bool IsReversePatch,
        bool HasRemovedSptAttribute,
        bool HasUnsupportedHarmonyIlAttribute,
        string? RemovedOrUnsupportedAttributeName,
        Dictionary<int, HarmonyArgumentTarget>? HarmonyArgumentMappings)
    {
        public bool IsPrefix => (HandlerKinds & PatchHandlerKinds.Prefix) != 0;
    }

    private static PatchHandlerKinds ComputeActiveHandlerKinds(IReadOnlyList<PatchHandlerInfo> handlers)
    {
        var kinds = PatchHandlerKinds.None;
        foreach (var handler in handlers)
        {
            if (!handler.IsReversePatch && !handler.HasRemovedSptAttribute && !handler.HasUnsupportedHarmonyIlAttribute)
            {
                kinds |= handler.HandlerKinds;
            }
        }

        return kinds;
    }

    private sealed record DiscoveredPatchUnit(
        IndexedType PatchType,
        string TargetProviderMemberName,
        TargetExtractionResult Extraction,
        IReadOnlyList<PatchHandlerInfo> Handlers,
        bool IsReverseOnlyPatch = false);

    internal static IEnumerable<PatchTargetQuery> DiscoverStaticPatchQueries(
        InteropAssemblyIndex modAsm,
        InteropUniverse? universe = null)
    {
        foreach (var unit in DiscoverPatchesInAssembly(modAsm, universe))
        {
            if (unit.Extraction.Outcome == TargetExtractionOutcome.StaticQuery && unit.Extraction.Query is { } q)
            {
                yield return q;
            }
        }
    }

    private static List<DiscoveredPatchUnit> DiscoverPatchesInAssembly(
        InteropAssemblyIndex modAsm,
        InteropUniverse? universe)
    {
        var mr = modAsm.MetadataReader;
        var units = new List<DiscoveredPatchUnit>();

        // Pre-collect local base types inside modAsm so derived ModulePatch helper hierarchies are recognized
        var modulePatchTypes = new Dictionary<string, TypeDefinitionHandle>(StringComparer.Ordinal);
        foreach (var tdHandle in mr.TypeDefinitions)
        {
            var td = mr.GetTypeDefinition(tdHandle);
            var fullName = MetadataNameHelper.GetTypeDefinitionFullName(mr, tdHandle);
            modulePatchTypes[fullName] = tdHandle;
        }

        foreach (var tdHandle in mr.TypeDefinitions)
        {
            var td = mr.GetTypeDefinition(tdHandle);
            var indexedType = modAsm.GetOrBuildIndexedType(tdHandle);
            if (indexedType.IsInterface || indexedType.FullName == "<Module>")
            {
                continue;
            }

            // ModulePatch subclasses must be non-abstract instantiable classes (note: C# static classes are Abstract | Sealed)
            if (!indexedType.IsAbstract && InheritsModulePatch(modAsm, indexedType, modulePatchTypes))
            {
                var (providerName, extraction) = FindAndExtractGetTargetMethod(modAsm, indexedType, modulePatchTypes, universe);
                var handlers = CollectPatchHandlers(modAsm, td, indexedType, isModulePatch: true);
                var isReverseOnly = handlers.Count > 0 && handlers.All(static h => h.IsReversePatch);
                units.Add(new DiscoveredPatchUnit(indexedType, providerName, extraction, handlers, isReverseOnly));
                continue;
            }

            // Check [HarmonyPatch] on class or methods (including C# static classes, which have Abstract | Sealed)
            DiscoverHarmonyAttributePatches(modAsm, td, indexedType, units, universe);
        }

        return units;
    }

    private static bool InheritsModulePatch(
        InteropAssemblyIndex modAsm,
        IndexedType type,
        Dictionary<string, TypeDefinitionHandle> localTypes,
        int depth = 0)
    {
        if (depth > 12 || type.BaseType is null)
        {
            return false;
        }

        var baseName = TypeSig.StripBacktick(type.BaseType.FullName);
        if (baseName is "SPTushonka.Reflection.Patching.ModulePatch"
            or "SPT.Reflection.Patching.ModulePatch"
            or "Aki.Reflection.Patching.ModulePatch" ||
            baseName.EndsWith(".ModulePatch", StringComparison.Ordinal))
        {
            return true;
        }

        if (localTypes.TryGetValue(type.BaseType.FullName, out var baseHandle))
        {
            return InheritsModulePatch(modAsm, modAsm.GetOrBuildIndexedType(baseHandle), localTypes, depth + 1);
        }

        return false;
    }

    private static (string ProviderName, TargetExtractionResult Result) FindAndExtractGetTargetMethod(
        InteropAssemblyIndex modAsm,
        IndexedType type,
        Dictionary<string, TypeDefinitionHandle> localTypes,
        InteropUniverse? universe)
    {
        var cur = type;
        var depth = 0;
        IReadOnlyList<TypeSig>? activeTypeArgs = null;
        while (cur is not null && depth++ < 12)
        {
            var getTarget = cur.FindMethods("GetTargetMethod").FirstOrDefault(static m => m.Parameters.Count == 0);
            if (getTarget is not null)
            {
                return ("GetTargetMethod", IlTargetResolver.ExtractFromMethodBody(modAsm, getTarget.Handle, universe, activeTypeArgs));
            }

            if (cur.BaseType is not null && localTypes.TryGetValue(cur.BaseType.FullName, out var baseHandle))
            {
                if (cur.BaseType.Kind == TypeSigKind.GenericInstantiation &&
                    cur.BaseType.GenericArguments is { Count: > 0 } rawBaseArgs)
                {
                    activeTypeArgs = activeTypeArgs is null
                        ? rawBaseArgs
                        : rawBaseArgs.Select(a => a.Substitute(activeTypeArgs, null)).ToArray();
                }
                else
                {
                    activeTypeArgs = null;
                }

                cur = modAsm.GetOrBuildIndexedType(baseHandle);
            }
            else
            {
                break;
            }
        }

        return ("GetTargetMethod", new TargetExtractionResult(
            TargetExtractionOutcome.UnresolvedDynamic,
            null,
            "No GetTargetMethod() override found on ModulePatch subclass."));
    }

    private static List<PatchHandlerInfo> CollectPatchHandlers(
        InteropAssemblyIndex modAsm,
        TypeDefinition td,
        IndexedType indexedType,
        bool isModulePatch)
    {
        var mr = modAsm.MetadataReader;
        var methodByHandle = indexedType.AllMethods.ToDictionary(static m => m.Handle);
        var list = new List<PatchHandlerInfo>();

        foreach (var mdHandle in td.GetMethods())
        {
            if (!methodByHandle.TryGetValue(mdHandle, out var indexedMethod))
            {
                continue;
            }

            var md = mr.GetMethodDefinition(mdHandle);
            var isSigChecked = false;
            var handlerKinds = PatchHandlerKinds.None;
            var isReversePatch = false;
            var hasRemovedSpt = false;
            var hasUnsupportedHarmony = false;
            string? badAttrName = null;

            foreach (var caHandle in md.GetCustomAttributes())
            {
                var attrName = GetAttributeTypeShortName(mr, caHandle);
                if (attrName is null)
                {
                    continue;
                }

                if (RemovedSptPatchAttributes.Contains(attrName))
                {
                    hasRemovedSpt = true;
                    badAttrName ??= TrimAttributeSuffix(attrName);
                }
                else if (HarmonyIlUnsupportedAttributes.Contains(attrName))
                {
                    hasUnsupportedHarmony = true;
                    badAttrName ??= TrimAttributeSuffix(attrName);
                }
                else if (attrName is "PatchReverse" or "PatchReverseAttribute" or "HarmonyReversePatch" or "HarmonyReversePatchAttribute")
                {
                    isReversePatch = true;
                }
                else if (ActivePatchHandlerAttributes.Contains(attrName))
                {
                    isSigChecked = true;
                    if (attrName is "PatchPrefix" or "PatchPrefixAttribute" or "HarmonyPrefix" or "HarmonyPrefixAttribute")
                    {
                        handlerKinds |= PatchHandlerKinds.Prefix;
                    }
                    else if (attrName is "PatchPostfix" or "PatchPostfixAttribute" or "HarmonyPostfix" or "HarmonyPostfixAttribute")
                    {
                        handlerKinds |= PatchHandlerKinds.Postfix;
                    }
                    else if (attrName is "PatchFinalizer" or "PatchFinalizerAttribute" or "HarmonyFinalizer" or "HarmonyFinalizerAttribute")
                    {
                        handlerKinds |= PatchHandlerKinds.Finalizer;
                    }
                }
            }

            // Harmony convention method names on [HarmonyPatch] classes
            if (!isModulePatch && !isSigChecked && !isReversePatch && !hasRemovedSpt && !hasUnsupportedHarmony)
            {
                if (indexedMethod.Name is "Prefix" or "Postfix" or "Finalizer")
                {
                    isSigChecked = true;
                    handlerKinds |= indexedMethod.Name switch
                    {
                        "Prefix" => PatchHandlerKinds.Prefix,
                        "Postfix" => PatchHandlerKinds.Postfix,
                        "Finalizer" => PatchHandlerKinds.Finalizer,
                        _ => PatchHandlerKinds.None,
                    };
                }
                else if (indexedMethod.Name is "Transpiler" or "ILManipulator")
                {
                    hasUnsupportedHarmony = true;
                    badAttrName = $"Harmony{indexedMethod.Name}";
                }
            }

            if (isSigChecked || isReversePatch || hasRemovedSpt || hasUnsupportedHarmony)
            {
                var harmonyArgMappings = isSigChecked
                    ? CollectHarmonyArgumentMappings(modAsm, md, indexedMethod)
                    : null;
                list.Add(new PatchHandlerInfo(
                    indexedMethod,
                    isSigChecked,
                    handlerKinds,
                    isReversePatch,
                    hasRemovedSpt,
                    hasUnsupportedHarmony,
                    badAttrName,
                    harmonyArgMappings));
            }
        }

        return list;
    }

    private static void DiscoverHarmonyAttributePatches(
        InteropAssemblyIndex modAsm,
        TypeDefinition td,
        IndexedType indexedType,
        List<DiscoveredPatchUnit> units,
        InteropUniverse? universe)
    {
        var mr = modAsm.MetadataReader;
        var classHarmonyAttrs = ExtractHarmonyPatchAttributes(modAsm, td.GetCustomAttributes(), isOnMethod: false);
        var isClassReversePatch = HasReversePatchAttribute(mr, td.GetCustomAttributes());

        // Check for [HarmonyTargetMethod] / TargetMethod(), [HarmonyTargetMethods] / TargetMethods(), and method-level [HarmonyPatch]
        MethodDefinitionHandle targetMethodAttrHandle = default;
        MethodDefinitionHandle targetMethodsAttrHandle = default;
        var hasHarmonyMethodAttrs = false;
        foreach (var mdHandle in td.GetMethods())
        {
            var md = mr.GetMethodDefinition(mdHandle);
            foreach (var caHandle in md.GetCustomAttributes())
            {
                var attrName = GetAttributeTypeShortName(mr, caHandle);
                if (attrName is "HarmonyTargetMethods" or "HarmonyTargetMethodsAttribute")
                {
                    targetMethodsAttrHandle = mdHandle;
                }
                else if (attrName is "HarmonyTargetMethod" or "HarmonyTargetMethodAttribute")
                {
                    targetMethodAttrHandle = mdHandle;
                }
                else if (attrName is "HarmonyPatch" or "HarmonyPatchAttribute")
                {
                    hasHarmonyMethodAttrs = true;
                }
            }

            if (classHarmonyAttrs.Count > 0)
            {
                if (targetMethodsAttrHandle.IsNil &&
                    mr.StringComparer.Equals(md.Name, "TargetMethods"))
                {
                    targetMethodsAttrHandle = mdHandle;
                }
                else if (targetMethodAttrHandle.IsNil &&
                    mr.StringComparer.Equals(md.Name, "TargetMethod"))
                {
                    targetMethodAttrHandle = mdHandle;
                }
            }
        }

        if (classHarmonyAttrs.Count == 0 &&
            !hasHarmonyMethodAttrs &&
            targetMethodAttrHandle.IsNil &&
            targetMethodsAttrHandle.IsNil)
        {
            return;
        }

        var handlers = CollectPatchHandlers(modAsm, td, indexedType, isModulePatch: false);

        // Plural [HarmonyTargetMethods] / TargetMethods() supplies multiple runtime targets; emit a single dynamic unit
        // instead of misparsing any partial class-level [HarmonyPatch] attributes (mirrors HarmonyPatchSafetyAnalyzer).
        if (!targetMethodsAttrHandle.IsNil)
        {
            var targetMethodsName = mr.GetString(mr.GetMethodDefinition(targetMethodsAttrHandle).Name);
            var dynamicExtraction = new TargetExtractionResult(
                TargetExtractionOutcome.UnresolvedDynamic,
                null,
                "Multi-target [HarmonyTargetMethods] / TargetMethods() specification.");
            units.Add(new DiscoveredPatchUnit(indexedType, targetMethodsName, dynamicExtraction, handlers));
            return;
        }

        HashSet<MethodDefinitionHandle>? methodScopedHandles = null;

        // If individual methods carry [HarmonyPatch], emit one independent unit per [HarmonyPatch]-decorated method
        if (hasHarmonyMethodAttrs)
        {
            methodScopedHandles = [];
            var handlerByMethodHandle = handlers.ToDictionary(static h => h.Method.Handle);
            foreach (var mdHandle in td.GetMethods())
            {
                var md = mr.GetMethodDefinition(mdHandle);
                var mSpecs = ExtractHarmonyPatchAttributes(modAsm, md.GetCustomAttributes(), isOnMethod: true);
                if (mSpecs.Count == 0)
                {
                    continue;
                }

                methodScopedHandles.Add(mdHandle);

                // Method-level [HarmonyPatch] attributes take precedence over class-level defaults
                var methodMerged = MergeHarmonySpecs([.. mSpecs, .. classHarmonyAttrs]);
                IReadOnlyList<PatchHandlerInfo> methodHandlers = handlerByMethodHandle.TryGetValue(mdHandle, out var singleHandler)
                    ? [singleHandler]
                    : [];
                var methodIsReverseOnly = isClassReversePatch ||
                                          HasReversePatchAttribute(mr, md.GetCustomAttributes()) ||
                                          (methodHandlers.Count > 0 && methodHandlers.All(static h => h.IsReversePatch));
                var methodLabel = mr.GetString(md.Name);
                units.Add(BuildHarmonyPatchUnit(indexedType, methodLabel, methodMerged, methodHandlers, methodIsReverseOnly));
            }
        }

        IReadOnlyList<PatchHandlerInfo> classScopedHandlers = methodScopedHandles is null
            ? handlers
            : handlers.Where(h => !methodScopedHandles.Contains(h.Method.Handle)).ToList();
        var classIsReverseOnly = isClassReversePatch ||
                                 (classScopedHandlers.Count > 0 && classScopedHandlers.All(static h => h.IsReversePatch));

        if (!targetMethodAttrHandle.IsNil)
        {
            if (!hasHarmonyMethodAttrs || classScopedHandlers.Count > 0)
            {
                var targetMethodName = mr.GetString(mr.GetMethodDefinition(targetMethodAttrHandle).Name);
                var extraction = IlTargetResolver.ExtractFromMethodBody(modAsm, targetMethodAttrHandle, universe);
                units.Add(new DiscoveredPatchUnit(indexedType, targetMethodName, extraction, classScopedHandlers, classIsReverseOnly));
            }

            return;
        }

        if (classHarmonyAttrs.Count > 0 && (!hasHarmonyMethodAttrs || classScopedHandlers.Count > 0))
        {
            var merged = MergeHarmonySpecs(classHarmonyAttrs);
            units.Add(BuildHarmonyPatchUnit(indexedType, "[HarmonyPatch]", merged, classScopedHandlers, classIsReverseOnly));
        }
    }

    private static bool HasReversePatchAttribute(MetadataReader mr, CustomAttributeHandleCollection attributes)
    {
        foreach (var caHandle in attributes)
        {
            if (GetAttributeTypeShortName(mr, caHandle) is "HarmonyReversePatch" or "HarmonyReversePatchAttribute")
            {
                return true;
            }
        }

        return false;
    }

    private static Dictionary<int, HarmonyArgumentTarget>? CollectHarmonyArgumentMappings(
        InteropAssemblyIndex modAsm,
        MethodDefinition md,
        IndexedMethod indexedMethod)
    {
        var mr = modAsm.MetadataReader;
        Dictionary<int, HarmonyArgumentTarget>? mappings = null;

        // 1. Parameter-level [HarmonyArgument(int index)] or [HarmonyArgument(string originalName)]
        foreach (var paramHandle in md.GetParameters())
        {
            var param = mr.GetParameter(paramHandle);
            if (param.SequenceNumber <= 0 || param.SequenceNumber > indexedMethod.Parameters.Count)
            {
                continue;
            }

            foreach (var caHandle in param.GetCustomAttributes())
            {
                if (GetAttributeTypeShortName(mr, caHandle) is not ("HarmonyArgument" or "HarmonyArgumentAttribute"))
                {
                    continue;
                }

                if (TryDecodeHarmonyArgumentAttribute(modAsm, mr.GetCustomAttribute(caHandle), out var idx, out var origName, out _))
                {
                    mappings ??= [];
                    mappings[param.SequenceNumber - 1] = new HarmonyArgumentTarget(idx, origName);
                    break;
                }
            }
        }

        // 2. Method-level [HarmonyArgument(int index, string newName)] or [HarmonyArgument(string originalName, string newName)]
        foreach (var caHandle in md.GetCustomAttributes())
        {
            if (GetAttributeTypeShortName(mr, caHandle) is not ("HarmonyArgument" or "HarmonyArgumentAttribute"))
            {
                continue;
            }

            if (TryDecodeHarmonyArgumentAttribute(modAsm, mr.GetCustomAttribute(caHandle), out var idx, out var origName, out var newName) &&
                !string.IsNullOrEmpty(newName))
            {
                for (var i = 0; i < indexedMethod.Parameters.Count; i++)
                {
                    if (string.Equals(indexedMethod.Parameters[i].Name, newName, StringComparison.Ordinal))
                    {
                        mappings ??= [];
                        mappings.TryAdd(i, new HarmonyArgumentTarget(idx, origName));
                        break;
                    }
                }
            }
        }

        return mappings;
    }

    private static bool TryDecodeHarmonyArgumentAttribute(
        InteropAssemblyIndex modAsm,
        CustomAttribute ca,
        out int? mappedIndex,
        out string? originalName,
        out string? newName)
    {
        mappedIndex = null;
        originalName = null;
        newName = null;

        var mr = modAsm.MetadataReader;
        MethodSignature<TypeSig> ctorSig;
        if (ca.Constructor.Kind == HandleKind.MemberReference)
        {
            ctorSig = mr.GetMemberReference((MemberReferenceHandle)ca.Constructor)
                .DecodeMethodSignature(modAsm.SignatureProvider, default);
        }
        else if (ca.Constructor.Kind == HandleKind.MethodDefinition)
        {
            ctorSig = mr.GetMethodDefinition((MethodDefinitionHandle)ca.Constructor)
                .DecodeSignature(modAsm.SignatureProvider, default);
        }
        else
        {
            return false;
        }

        if (ca.Value.IsNil || ctorSig.ParameterTypes.Length == 0)
        {
            return false;
        }

        var blob = mr.GetBlobReader(ca.Value);
        if (blob.RemainingBytes < 2 || blob.ReadUInt16() != 0x0001)
        {
            return false;
        }

        try
        {
            var firstType = ctorSig.ParameterTypes[0].FullName;
            if (firstType == "System.Int32")
            {
                mappedIndex = blob.ReadInt32();
            }
            else if (firstType == "System.String")
            {
                originalName = blob.ReadSerializedString();
            }
            else
            {
                return false;
            }

            if (ctorSig.ParameterTypes.Length >= 2 && ctorSig.ParameterTypes[1].FullName == "System.String")
            {
                newName = blob.ReadSerializedString();
            }

            return mappedIndex.HasValue || !string.IsNullOrEmpty(originalName);
        }
        catch (BadImageFormatException)
        {
            return false;
        }
    }

    private static DiscoveredPatchUnit BuildHarmonyPatchUnit(
        IndexedType indexedType,
        string providerLabel,
        PartialHarmonySpec merged,
        IReadOnlyList<PatchHandlerInfo> handlers,
        bool isReverseOnlyPatch = false)
    {
        if (merged.DeclaringType is not null &&
            (merged.MemberName is not null || merged.MethodType is 3 or 4))
        {
            var kind = merged.MethodType switch
            {
                1 => TargetMemberKind.PropertyGetter,
                2 => TargetMemberKind.PropertySetter,
                3 => TargetMemberKind.Constructor,
                4 => TargetMemberKind.StaticConstructor,
                _ => TargetMemberKind.NormalMethod,
            };
            var memberName = kind switch
            {
                TargetMemberKind.Constructor => ".ctor",
                TargetMemberKind.StaticConstructor => ".cctor",
                _ => merged.MemberName!,
            };
            // [HarmonyPatch(typeof(T), MethodType.Constructor)] without argumentTypes targets parameterless .ctor() only.
            var effectiveParameterTypes = merged.ParameterTypes is null && kind == TargetMemberKind.Constructor
                ? Array.Empty<TypeSig>()
                : merged.ParameterTypes;
            var query = new PatchTargetQuery(merged.DeclaringType, kind, memberName, effectiveParameterTypes);
            return new DiscoveredPatchUnit(
                indexedType,
                providerLabel,
                new TargetExtractionResult(TargetExtractionOutcome.StaticQuery, query, null),
                handlers,
                isReverseOnlyPatch);
        }

        return new DiscoveredPatchUnit(
            indexedType,
            providerLabel,
            new TargetExtractionResult(TargetExtractionOutcome.UnresolvedDynamic, null, "Dynamic or multi-target [HarmonyPatch] specification."),
            handlers,
            isReverseOnlyPatch);
    }

    private sealed record PartialHarmonySpec(
        TypeSig? DeclaringType,
        string? MemberName,
        int? MethodType,
        IReadOnlyList<TypeSig>? ParameterTypes);

    private static List<PartialHarmonySpec> ExtractHarmonyPatchAttributes(
        InteropAssemblyIndex modAsm,
        CustomAttributeHandleCollection attributes,
        bool isOnMethod)
    {
        var mr = modAsm.MetadataReader;
        var specs = new List<PartialHarmonySpec>();
        foreach (var caHandle in attributes)
        {
            var attrName = GetAttributeTypeShortName(mr, caHandle);
            if (attrName is not ("HarmonyPatch" or "HarmonyPatchAttribute"))
            {
                continue;
            }

            if (TryDecodeHarmonyPatchBlob(modAsm, mr.GetCustomAttribute(caHandle), isOnMethod, out var spec))
            {
                specs.Add(spec);
            }
        }

        return specs;
    }

    private static PartialHarmonySpec MergeHarmonySpecs(IReadOnlyList<PartialHarmonySpec> specs)
    {
        TypeSig? declType = null;
        string? memberName = null;
        int? methodType = null;
        IReadOnlyList<TypeSig>? paramTypes = null;

        foreach (var s in specs)
        {
            declType ??= s.DeclaringType;
            memberName ??= s.MemberName;
            methodType ??= s.MethodType;
            paramTypes ??= s.ParameterTypes;
        }

        return new PartialHarmonySpec(declType, memberName, methodType, paramTypes);
    }

    private static bool TryDecodeHarmonyPatchBlob(
        InteropAssemblyIndex modAsm,
        CustomAttribute ca,
        bool isOnMethod,
        out PartialHarmonySpec spec)
    {
        spec = null!;
        var mr = modAsm.MetadataReader;
        MethodSignature<TypeSig> ctorSig;
        if (ca.Constructor.Kind == HandleKind.MemberReference)
        {
            ctorSig = mr.GetMemberReference((MemberReferenceHandle)ca.Constructor)
                .DecodeMethodSignature(modAssemblyProvider(modAsm), default);
        }
        else if (ca.Constructor.Kind == HandleKind.MethodDefinition)
        {
            ctorSig = mr.GetMethodDefinition((MethodDefinitionHandle)ca.Constructor)
                .DecodeSignature(modAssemblyProvider(modAsm), default);
        }
        else
        {
            return false;
        }

        if (ca.Value.IsNil)
        {
            return false;
        }

        var blob = mr.GetBlobReader(ca.Value);
        if (blob.RemainingBytes < 2 || blob.ReadUInt16() != 0x0001)
        {
            return false;
        }

        TypeSig? declType = null;
        string? memberName = null;
        int? methodType = null;
        IReadOnlyList<TypeSig>? paramTypes = null;
        var stringArgs = new List<string>();

        try
        {
            foreach (var pSig in ctorSig.ParameterTypes)
            {
                if (pSig.FullName == "System.Type")
                {
                    var raw = blob.ReadSerializedString();
                    if (!string.IsNullOrWhiteSpace(raw))
                    {
                        declType ??= IlTargetResolver.ParseSerializedTypeName(raw);
                    }
                }
                else if (pSig.FullName == "System.String")
                {
                    var str = blob.ReadSerializedString();
                    if (!string.IsNullOrWhiteSpace(str))
                    {
                        stringArgs.Add(str);
                    }
                }
                else if (pSig.FullName.EndsWith("MethodType", StringComparison.Ordinal) || pSig.FullName == "System.Int32")
                {
                    methodType = blob.ReadInt32();
                }
                else if (pSig.Kind == TypeSigKind.Array && pSig.ElementType?.FullName == "System.Type")
                {
                    var count = blob.ReadUInt32();
                    if (count != 0xFFFFFFFFu && count <= 64)
                    {
                        var arr = new List<TypeSig>((int)count);
                        for (var i = 0; i < count; i++)
                        {
                            var rawElem = blob.ReadSerializedString();
                            if (string.IsNullOrWhiteSpace(rawElem))
                            {
                                return false;
                            }
                            arr.Add(IlTargetResolver.ParseSerializedTypeName(rawElem));
                        }
                        paramTypes = arr;
                    }
                }
                else
                {
                    // ArgumentType[] or unparsed overload tail
                    break;
                }
            }
        }
        catch (BadImageFormatException)
        {
            return false;
        }

        if (declType is null && stringArgs.Count >= 2)
        {
            declType = new TypeSig(TypeSigKind.Named, null, stringArgs[0]);
            memberName = stringArgs[1];
        }
        else if (stringArgs.Count >= 1)
        {
            if (!isOnMethod && declType is null && ctorSig.ParameterTypes.Length == 1 && stringArgs[0].Contains('.', StringComparison.Ordinal))
            {
                declType = IlTargetResolver.ParseSerializedTypeName(stringArgs[0]);
            }
            else
            {
                memberName = stringArgs[0];
            }
        }

        spec = new PartialHarmonySpec(declType, memberName, methodType, paramTypes);
        return true;

        static EcmaTypeSigProvider modAssemblyProvider(InteropAssemblyIndex asm) => asm.SignatureProvider;
    }

    private static bool ModReferencesIl2CppRuntime(InteropAssemblyIndex modAsm)
    {
        var mr = modAsm.MetadataReader;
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

    private static string? GetAttributeTypeShortName(MetadataReader mr, CustomAttributeHandle caHandle)
    {
        var ca = mr.GetCustomAttribute(caHandle);
        if (ca.Constructor.Kind == HandleKind.MemberReference)
        {
            var memRef = mr.GetMemberReference((MemberReferenceHandle)ca.Constructor);
            return memRef.Parent.Kind switch
            {
                HandleKind.TypeReference => mr.GetString(mr.GetTypeReference((TypeReferenceHandle)memRef.Parent).Name),
                HandleKind.TypeDefinition => mr.GetString(mr.GetTypeDefinition((TypeDefinitionHandle)memRef.Parent).Name),
                _ => null,
            };
        }

        if (ca.Constructor.Kind == HandleKind.MethodDefinition)
        {
            var md = mr.GetMethodDefinition((MethodDefinitionHandle)ca.Constructor);
            var decl = md.GetDeclaringType();
            return decl.IsNil ? null : mr.GetString(mr.GetTypeDefinition(decl).Name);
        }

        return null;
    }

    private static string TrimAttributeSuffix(string attrName) =>
        attrName.EndsWith("Attribute", StringComparison.Ordinal) && attrName.Length > "Attribute".Length
            ? attrName[..^"Attribute".Length]
            : attrName;
}
