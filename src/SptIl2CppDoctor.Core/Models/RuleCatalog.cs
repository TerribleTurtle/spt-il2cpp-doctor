namespace SptIl2CppDoctor.Core.Models;

public static class RuleIds
{
    public const string Sptil001BaseUnityPluginOnIl2Cpp = "SPTIL001";
    public const string Sptil002StrandedUnityMessageOnBasePlugin = "SPTIL002";
    public const string Sptil003BepInDependencyRangeOrLegacyGuid = "SPTIL003";
    public const string Sptil004RemovedPatchKind = "SPTIL004";
    public const string Sptil005TripleUnderscoreField = "SPTIL005";
    public const string Sptil006PatchSignatureMismatch = "SPTIL006";
    public const string Sptil007SyntheticOrFieldAccessorTarget = "SPTIL007";
    public const string Sptil008InlinedTarget = "SPTIL008";
    public const string Sptil009GenericSharedBody = "SPTIL009";
    public const string Sptil010MissingIntPtrConstructor = "SPTIL010";
    public const string Sptil011MissingInvokeBaseConstructor = "SPTIL011";
    public const string Sptil012UnsupportedIl2CppExportSignature = "SPTIL012";
    public const string Sptil013InvalidIl2CppCastOrPattern = "SPTIL013";
    public const string Sptil014AddDisposableDelegateBinding = "SPTIL014";
    public const string Sptil015UnclonedValueTypeMutation = "SPTIL015";
    public const string Sptil016NativeJsonPlainField = "SPTIL016";
    public const string Sptil017NonPointerBaseConstructor = "SPTIL017";

    public const string SharedNativeBody = "SHARED_NATIVE_BODY";
    public const string MissingTarget = "MISSING_TARGET";
    public const string UnresolvedDynamicTarget = "UNRESOLVED_DYNAMIC_TARGET";
    public const string CiDegradedMode = "CI_DEGRADED_MODE";

    public const string MovedAssembly = "MOVED_ASSEMBLY";
    public const string MissingType = "MISSING_TYPE";
    public const string MissingMember = "MISSING_MEMBER";
    public const string LegacyFramework = "LEGACY_FRAMEWORK";

    public const string TargetFrameworkMismatch = "TARGET_FRAMEWORK_MISMATCH";
    public const string NuGetSourceMapping = "NUGET_SOURCE_MAPPING";
    public const string ServerPackageTrap = "SERVER_PACKAGE_TRAP";
    public const string PrePatchVersionGate = "PREPATCH_VERSION_GATE";
    public const string LegacySptGuid = "LEGACY_SPT_GUID";
    public const string LegacySptDataPath = "LEGACY_SPT_DATA_PATH";
    public const string UnbuiltProjectAssembly = "UNBUILT_PROJECT_ASSEMBLY";
}

public static class RuleCatalog
{
    private static readonly Dictionary<string, RuleDescriptor> Rules = new(StringComparer.Ordinal)
    {
        [RuleIds.Sptil001BaseUnityPluginOnIl2Cpp] = new(
            RuleIds.Sptil001BaseUnityPluginOnIl2Cpp,
            "Mono BaseUnityPlugin cannot load under BepInEx 6 IL2CPP; inherit BasePlugin and override Load().",
            DiagnosticSeverity.Error,
            DiagnosticCertainty.ConfirmedTrap),
        [RuleIds.Sptil002StrandedUnityMessageOnBasePlugin] = new(
            RuleIds.Sptil002StrandedUnityMessageOnBasePlugin,
            "Unity MonoBehaviour lifecycle methods declared on BasePlugin are never invoked at runtime.",
            DiagnosticSeverity.Error,
            DiagnosticCertainty.ConfirmedTrap),
        [RuleIds.Sptil003BepInDependencyRangeOrLegacyGuid] = new(
            RuleIds.Sptil003BepInDependencyRangeOrLegacyGuid,
            "[BepInDependency] uses a bare exact-match version string or legacy com.spt.*/com.aki.* GUID.",
            DiagnosticSeverity.Warning,
            DiagnosticCertainty.ConfirmedTrap),
        [RuleIds.Sptil004RemovedPatchKind] = new(
            RuleIds.Sptil004RemovedPatchKind,
            "Removed IL transpiler, ILManipulator, or reverse patch attribute on IL2CPP target.",
            DiagnosticSeverity.Error,
            DiagnosticCertainty.ConfirmedTrap),
        [RuleIds.Sptil005TripleUnderscoreField] = new(
            RuleIds.Sptil005TripleUnderscoreField,
            "Harmony triple-underscore (___field) injection fails on IL2CPP property-backed fields.",
            DiagnosticSeverity.Error,
            DiagnosticCertainty.ConfirmedTrap),
        [RuleIds.Sptil006PatchSignatureMismatch] = new(
            RuleIds.Sptil006PatchSignatureMismatch,
            "Patch parameter type conflicts with IL2CPP target parameter/return signature.",
            DiagnosticSeverity.Error,
            DiagnosticCertainty.ConfirmedTrap),
        [RuleIds.Sptil007SyntheticOrFieldAccessorTarget] = new(
            RuleIds.Sptil007SyntheticOrFieldAccessorTarget,
            "Patch targets an unpatchable IL2CPP field accessor or synthetic [OverloadResolutionPriority(-1)] overload.",
            DiagnosticSeverity.Error,
            DiagnosticCertainty.ConfirmedTrap),
        [RuleIds.Sptil008InlinedTarget] = new(
            RuleIds.Sptil008InlinedTarget,
            "Patch targets an AOT-inlined IL2CPP method whose native callers bypass detours.",
            DiagnosticSeverity.Warning,
            DiagnosticCertainty.ConfirmedTrap),
        [RuleIds.Sptil009GenericSharedBody] = new(
            RuleIds.Sptil009GenericSharedBody,
            "Patch targets a generic method or reference-type generic class sharing one native IL2CPP body.",
            DiagnosticSeverity.Warning,
            DiagnosticCertainty.ConfirmedTrap),
        [RuleIds.Sptil010MissingIntPtrConstructor] = new(
            RuleIds.Sptil010MissingIntPtrConstructor,
            "Non-abstract managed Il2CppObjectBase subclass lacks a public (IntPtr) constructor chaining to base(ptr).",
            DiagnosticSeverity.Error,
            DiagnosticCertainty.ConfirmedTrap),
        [RuleIds.Sptil011MissingInvokeBaseConstructor] = new(
            RuleIds.Sptil011MissingInvokeBaseConstructor,
            "Managed Il2CppObjectBase constructor allocates via DerivedConstructorPointer<T>() without calling ClassInjector.InvokeBaseConstructor.",
            DiagnosticSeverity.Warning,
            DiagnosticCertainty.ConfirmedTrap),
        [RuleIds.Sptil012UnsupportedIl2CppExportSignature] = new(
            RuleIds.Sptil012UnsupportedIl2CppExportSignature,
            "Injected Il2CppObjectBase instance member uses unsupported IL2CPP-export signature without [HideFromIl2Cpp].",
            DiagnosticSeverity.Error,
            DiagnosticCertainty.ConfirmedTrap),
        [RuleIds.Sptil013InvalidIl2CppCastOrPattern] = new(
            RuleIds.Sptil013InvalidIl2CppCastOrPattern,
            "C# 'is', 'as', or pattern match silently fails across IL2CPP generic, array, boxed-value, or unimplemented-interface boundaries.",
            DiagnosticSeverity.Error,
            DiagnosticCertainty.ConfirmedTrap),
        [RuleIds.Sptil014AddDisposableDelegateBinding] = new(
            RuleIds.Sptil014AddDisposableDelegateBinding,
            "Generic AddDisposable<T>(T) binds a managed delegate instead of AddDisposable(Il2CppSystem.Action).",
            DiagnosticSeverity.Warning,
            DiagnosticCertainty.ConfirmedTrap),
        [RuleIds.Sptil015UnclonedValueTypeMutation] = new(
            RuleIds.Sptil015UnclonedValueTypeMutation,
            "Copied non-blittable IL2CPP struct wrapper is mutated without calling .Clone().",
            DiagnosticSeverity.Warning,
            DiagnosticCertainty.ConfirmedTrap),
        [RuleIds.Sptil016NativeJsonPlainField] = new(
            RuleIds.Sptil016NativeJsonPlainField,
            "Managed subclass of EFT native-Newtonsoft model declares plain C# field or auto-property instead of Il2Cpp*Field.",
            DiagnosticSeverity.Warning,
            DiagnosticCertainty.ConfirmedTrap),
        [RuleIds.Sptil017NonPointerBaseConstructor] = new(
            RuleIds.Sptil017NonPointerBaseConstructor,
            "Non-abstract managed Il2CppObjectBase constructor chains directly to a non-IntPtr base constructor instead of ClassInjector.DerivedConstructorPointer<T>().",
            DiagnosticSeverity.Error,
            DiagnosticCertainty.ConfirmedTrap),
        [RuleIds.SharedNativeBody] = new(
            RuleIds.SharedNativeBody,
            "Target method shares its native COMDAT/folded RVA with other IL2CPP methods.",
            DiagnosticSeverity.Warning,
            DiagnosticCertainty.ConfirmedTrap),
        [RuleIds.MissingTarget] = new(
            RuleIds.MissingTarget,
            "Static patch target type or method could not be found in SPT 5.0 assemblies.",
            DiagnosticSeverity.Error,
            DiagnosticCertainty.ConfirmedTrap),
        [RuleIds.UnresolvedDynamicTarget] = new(
            RuleIds.UnresolvedDynamicTarget,
            "Dynamic GetTargetMethod() body cannot be resolved statically; manual runtime check advised.",
            DiagnosticSeverity.Info,
            DiagnosticCertainty.ManualCheck),
        [RuleIds.CiDegradedMode] = new(
            RuleIds.CiDegradedMode,
            "Optional SPT 5.0 binary artifacts were omitted; checks requiring missing artifacts were skipped.",
            DiagnosticSeverity.Info,
            DiagnosticCertainty.ManualCheck),
        [RuleIds.MovedAssembly] = new(
            RuleIds.MovedAssembly,
            "Referenced EFT type moved out of Assembly-CSharp into a split SPT 5.0 assembly.",
            DiagnosticSeverity.Warning,
            DiagnosticCertainty.ApiDiffHandoff),
        [RuleIds.MissingType] = new(
            RuleIds.MissingType,
            "Referenced EFT or Unity type no longer exists in SPT 5.0 assemblies.",
            DiagnosticSeverity.Error,
            DiagnosticCertainty.ApiDiffHandoff),
        [RuleIds.MissingMember] = new(
            RuleIds.MissingMember,
            "Referenced method, field, or property no longer exists on the SPT 5.0 target type.",
            DiagnosticSeverity.Error,
            DiagnosticCertainty.ApiDiffHandoff),
        [RuleIds.LegacyFramework] = new(
            RuleIds.LegacyFramework,
            "Assembly references legacy SPT 4.1 / BepInEx 5 Mono packages or server-only SPTarkov assemblies.",
            DiagnosticSeverity.Error,
            DiagnosticCertainty.ApiDiffHandoff),
        [RuleIds.TargetFrameworkMismatch] = new(
            RuleIds.TargetFrameworkMismatch,
            "Project TargetFramework must be net10.0 for SPT 5.0 CoreCLR 10.",
            DiagnosticSeverity.Error,
            DiagnosticCertainty.ConfirmedTrap),
        [RuleIds.NuGetSourceMapping] = new(
            RuleIds.NuGetSourceMapping,
            "nuget.config must map SPT 5.0 packages exclusively to nuget.sp-tushonka.com via packageSourceMapping.",
            DiagnosticSeverity.Warning,
            DiagnosticCertainty.ConfirmedTrap),
        [RuleIds.ServerPackageTrap] = new(
            RuleIds.ServerPackageTrap,
            "Client mod references server-only SPTushonka.Reflection NuGet package instead of SPTushonka.Modules.",
            DiagnosticSeverity.Error,
            DiagnosticCertainty.ConfirmedTrap),
        [RuleIds.PrePatchVersionGate] = new(
            RuleIds.PrePatchVersionGate,
            "SPTushonka package dependency version breaches SPTushonka.PrePatch Major.Minor startup gate.",
            DiagnosticSeverity.Error,
            DiagnosticCertainty.ConfirmedTrap),
        [RuleIds.LegacySptGuid] = new(
            RuleIds.LegacySptGuid,
            "Legacy com.spt.* or com.aki.* plugin GUID literal must be migrated to com.sptushonka.*.",
            DiagnosticSeverity.Warning,
            DiagnosticCertainty.ConfirmedTrap),
        [RuleIds.LegacySptDataPath] = new(
            RuleIds.LegacySptDataPath,
            "Legacy SPT_Data or Aki_Data path literal moved to SPT_Runtime in SPT 5.0.",
            DiagnosticSeverity.Warning,
            DiagnosticCertainty.ConfirmedTrap),
        [RuleIds.UnbuiltProjectAssembly] = new(
            RuleIds.UnbuiltProjectAssembly,
            "No compiled output assembly was found on disk for project; binary checks were skipped.",
            DiagnosticSeverity.Info,
            DiagnosticCertainty.ManualCheck),
    };

    public static RuleDescriptor GetOrCreate(string ruleId, DiagnosticSeverity severity, DiagnosticCertainty certainty)
    {
        if (Rules.TryGetValue(ruleId, out var existing))
        {
            return existing;
        }

        return new RuleDescriptor(ruleId, ruleId, severity, certainty);
    }
}
