using System.Diagnostics.CodeAnalysis;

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
    public const string Sptil018ManagedJsonOnIl2Cpp = "SPTIL018";
    public const string Sptil019UndisposedIl2CppThreadScope = "SPTIL019";
    public const string Sptil020MissingDerivedConstructorBody = "SPTIL020";
    public const string Sptil021ClrFieldReflectionOnIl2CppWrapper = "SPTIL021";
    public const string Sptil022LegacyChainloaderApi = "SPTIL022";
    public const string Sptil023BareAwaitOnIl2CppTask = "SPTIL023";
    public const string Sptil024IncompleteIl2CppInterfaceRegistration = "SPTIL024";
    public const string Sptil025CustomEnumInIl2CppGeneric = "SPTIL025";
    public const string Sptil026ManagedArrayOutBuffer = "SPTIL026";
    public const string Sptil027ConditionalWeakTableOnIl2Cpp = "SPTIL027";
    public const string Sptil028ClrTypeInIl2CppReflectionSignature = "SPTIL028";
    public const string Sptil029InterfaceReferenceEquality = "SPTIL029";
    public const string Sptil030GenericManagedIl2CppSubclass = "SPTIL030";
    public const string Sptil031NullValueTypeSetter = "SPTIL031";
    public const string Sptil032PlainClassImplementsIl2CppInterface = "SPTIL032";
    public const string Sptil033ManagedLockOnIl2CppWrapper = "SPTIL033";
    public const string Sptil034UnfilteredIl2CppConstructorLookup = "SPTIL034";
    public const string Sptil035InheritedPatchReflectedType = "SPTIL035";
    public const string Sptil037CoroutinePrefixSkipWithoutResult = "SPTIL037";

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
    public const string InteropAssemblyShadow = "INTEROP_ASSEMBLY_SHADOW";
    public const string DuplicatePluginGuid = "DUPLICATE_PLUGIN_GUID";
    public const string UnbuiltProjectAssembly = "UNBUILT_PROJECT_ASSEMBLY";
}

public static class RuleCatalog
{
    private static readonly RuleDescriptor[] OrderedRules =
    [
        Create(
            RuleIds.Sptil001BaseUnityPluginOnIl2Cpp,
            "Lifecycle",
            "Mono BaseUnityPlugin cannot load under BepInEx 6 IL2CPP; inherit BasePlugin and override Load().",
            DiagnosticSeverity.Error,
            DiagnosticCertainty.ConfirmedTrap,
            "Inherit BepInEx.Unity.IL2CPP.BasePlugin instead of Mono BaseUnityPlugin and move startup logic to override void Load().",
            "public class MyPlugin : BaseUnityPlugin\n{\n    private void Awake() => Logger.LogInfo(\"Loaded\");\n}",
            "public class MyPlugin : BasePlugin\n{\n    public override void Load() => Log.LogInfo(\"Loaded\");\n}"),

        Create(
            RuleIds.Sptil002StrandedUnityMessageOnBasePlugin,
            "Lifecycle",
            "Unity MonoBehaviour lifecycle methods declared on BasePlugin are never invoked at runtime.",
            DiagnosticSeverity.Error,
            DiagnosticCertainty.ConfirmedTrap,
            "Move Awake/Start/Update/OnGUI callbacks out of BasePlugin into override void Load() or an injected MonoBehaviour added via AddComponent<T>().",
            "public class MyPlugin : BasePlugin\n{\n    public override void Load() { }\n    private void Update() { }\n}",
            "public class MyPlugin : BasePlugin\n{\n    public override void Load()\n    {\n        Il2CppInjection.RegisterAll(typeof(MyPlugin).Assembly, Log);\n        AddComponent<MyUpdateBehaviour>();\n    }\n}"),

        Create(
            RuleIds.Sptil003BepInDependencyRangeOrLegacyGuid,
            "Manifest",
            "[BepInDependency] bare version or legacy com.spt.*/com.aki.* GUID (Error on hard SPT deps).",
            DiagnosticSeverity.Warning,
            DiagnosticCertainty.ConfirmedTrap,
            "Use a SemVer range (e.g. \">=5.0.0\") in [BepInDependency] and migrate com.spt.*/com.aki.* to com.sptushonka.* (hard official SPT deps elevate to Error).",
            "[BepInDependency(\"com.spt.core\", \"5.0.0\")]",
            "[BepInDependency(\"com.sptushonka.core\", \">=5.0.0\")]"),

        Create(
            RuleIds.Sptil004RemovedPatchKind,
            "Patching",
            "Removed IL transpiler or ILManipulator patch attribute on IL2CPP target.",
            DiagnosticSeverity.Error,
            DiagnosticCertainty.ConfirmedTrap,
            "Replace removed IL transpilers or ILManipulators with [PatchPrefix], [PatchPostfix], or [PatchFinalizer].",
            "[PatchTranspiler]\nprivate static IEnumerable<CodeInstruction> Transpile(IEnumerable<CodeInstruction> instructions) => instructions;",
            "[PatchPrefix]\nprivate static bool Prefix(Player __instance) => true;"),

        Create(
            RuleIds.Sptil005TripleUnderscoreField,
            "Patching",
            "Harmony triple-underscore (___field) injection fails on IL2CPP property-backed fields.",
            DiagnosticSeverity.Error,
            DiagnosticCertainty.ConfirmedTrap,
            "Remove Harmony triple-underscore (___field) parameters and access the generated wrapper property on __instance directly.",
            "[PatchPostfix]\nprivate static void Postfix(Player __instance, ref float ___health) => ___health = 100f;",
            "[PatchPostfix]\nprivate static void Postfix(Player __instance) => __instance.health = 100f;"),

        Create(
            RuleIds.Sptil006PatchSignatureMismatch,
            "Patching",
            "Patch parameter type conflicts with IL2CPP target parameter/return signature.",
            DiagnosticSeverity.Error,
            DiagnosticCertainty.ConfirmedTrap,
            "Use the exact Il2CppSystem.* or IL2CPP interop wrapper parameter and return types expected by the target signature.",
            "[PatchPrefix]\nprivate static void Prefix(System.Collections.Generic.List<Item> items) { }",
            "[PatchPrefix]\nprivate static void Prefix(Il2CppSystem.Collections.Generic.List<Item> items) { }"),

        Create(
            RuleIds.Sptil007SyntheticOrFieldAccessorTarget,
            "Patching",
            "Patch targets an unpatchable IL2CPP field accessor, non-zero priority overload, or T(IntPtr) ctor.",
            DiagnosticSeverity.Error,
            DiagnosticCertainty.ConfirmedTrap,
            "Target the native IL2CPP overload using Il2CppSystem.* parameter types (excluding synthetic T(IntPtr) ctors), or patch a field caller.",
            "protected override MethodBase GetTargetMethod() =>\n    typeof(MonoBehaviour).GetMethod(nameof(MonoBehaviour.StartCoroutine), new[] { typeof(System.Collections.IEnumerator) })!;",
            "protected override MethodBase GetTargetMethod() =>\n    typeof(MonoBehaviour).GetMethod(nameof(MonoBehaviour.StartCoroutine), new[] { typeof(Il2CppSystem.Collections.IEnumerator) })!;"),

        Create(
            RuleIds.Sptil008InlinedTarget,
            "Patching",
            "Patch targets an AOT-inlined IL2CPP method whose native callers bypass detours.",
            DiagnosticSeverity.Warning,
            DiagnosticCertainty.ConfirmedTrap,
            "Patch named EFT/game inlining caller(s) (or non-global ForwardsTo target); CLI auto-suppresses when 100% of untruncated named callers have compatible handlers.",
            "protected override MethodBase GetTargetMethod() =>\n    AccessTools.PropertyGetter(typeof(AbstractGame), nameof(AbstractGame.InRaid));",
            "protected override MethodBase GetTargetMethod() =>\n    AccessTools.PropertyGetter(typeof(Skill), nameof(Skill.IsInRaid));"),

        Create(
            RuleIds.Sptil009GenericSharedBody,
            "Patching",
            "Patch targets a generic method or reference-type generic class sharing one native body.",
            DiagnosticSeverity.Warning,
            DiagnosticCertainty.ConfirmedTrap,
            "Patch a non-generic subclass/caller or helper MonoBehaviour; Il2CppObjectPool.Get<T> poisons sibling cache before handlers run (waive only if no sibling reaches shared body).",
            "protected override MethodBase GetTargetMethod() =>\n    typeof(PoolManager).GetMethod(nameof(PoolManager.CreateFromPool))!.MakeGenericMethod(typeof(Player));",
            "protected override MethodBase GetTargetMethod() =>\n    AccessTools.Method(typeof(LocalGame), nameof(LocalGame.SpawnPlayer));"),

        Create(
            RuleIds.Sptil010MissingIntPtrConstructor,
            "ClassInjection",
            "Managed Il2CppObjectBase lacks public (IntPtr) : base(ptr) ctor (Warning on parameterless MonoBehaviour).",
            DiagnosticSeverity.Error,
            DiagnosticCertainty.ConfirmedTrap,
            "Add public T(IntPtr ptr) : base(ptr) { } on non-abstract Il2CppObjectBase subclasses (parameterless direct MonoBehaviour/ScriptableObject warns; others error).",
            "public sealed class CustomHud : MonoBehaviour\n{\n    private void Update() { }\n}",
            "public sealed class CustomHud : MonoBehaviour\n{\n    public CustomHud(IntPtr ptr) : base(ptr) { }\n    private void Update() { }\n}"),

        Create(
            RuleIds.Sptil011MissingInvokeBaseConstructor,
            "ClassInjection",
            "DerivedConstructorPointer<T>() constructor omits ClassInjector.InvokeBaseConstructor.",
            DiagnosticSeverity.Warning,
            DiagnosticCertainty.ConfirmedTrap,
            "Call ClassInjector.InvokeBaseConstructor(this, ...) after ClassInjector.DerivedConstructorBody(this) so native base fields initialize.",
            "public CustomController() : base(ClassInjector.DerivedConstructorPointer<CustomController>())\n{\n    ClassInjector.DerivedConstructorBody(this);\n}",
            "public CustomController() : base(ClassInjector.DerivedConstructorPointer<CustomController>())\n{\n    ClassInjector.DerivedConstructorBody(this);\n    ClassInjector.InvokeBaseConstructor(this);\n}"),

        Create(
            RuleIds.Sptil012UnsupportedIl2CppExportSignature,
            "ClassInjection",
            "Injected Il2CppObjectBase member uses unsupported export signature without [HideFromIl2Cpp].",
            DiagnosticSeverity.Error,
            DiagnosticCertainty.ConfirmedTrap,
            "Add [HideFromIl2Cpp] to virtual/constructed-T generic methods, by-ref returns, or IL2CPP/Unity callback slots using non-IL2CPP types.",
            "public sealed class CustomHud : MonoBehaviour\n{\n    public CustomHud(IntPtr p) : base(p) { }\n    public void AddMarkers<T>(Il2CppSystem.Collections.Generic.List<T> items) => _ = items;\n}",
            "public sealed class CustomHud : MonoBehaviour\n{\n    public CustomHud(IntPtr p) : base(p) { }\n    [HideFromIl2Cpp]\n    public void AddMarkers<T>(Il2CppSystem.Collections.Generic.List<T> items) => _ = items;\n}"),

        Create(
            RuleIds.Sptil013InvalidIl2CppCastOrPattern,
            "TypeBoundary",
            "C# cast, 'is', 'as', or pattern fails across IL2CPP array, box, interface, or generic bounds.",
            DiagnosticSeverity.Error,
            DiagnosticCertainty.ConfirmedTrap,
            "Use .TryCast<T>()/.Cast<T>() for IL2CPP arrays, generic/unimplemented interfaces, and unresolved generics, and .Unbox<T>() for boxed value types.",
            "if (il2cppObj is Il2CppReferenceArray<Item> items) { }",
            "if (il2cppObj.TryCast<Il2CppReferenceArray<Item>>() is { } items) { }"),

        Create(
            RuleIds.Sptil014AddDisposableDelegateBinding,
            "RuntimeFootgun",
            "Generic AddDisposable<T>(T) binds a managed delegate instead of Il2CppSystem.Action.",
            DiagnosticSeverity.Warning,
            DiagnosticCertainty.ConfirmedTrap,
            "Cast or convert the cleanup callback to Il2CppSystem.Action so AddDisposable(Il2CppSystem.Action) runs on UI disposal.",
            "UI.AddDisposable(() => Unsubscribe());",
            "UI.AddDisposable((Il2CppSystem.Action)(() => Unsubscribe()));"),

        Create(
            RuleIds.Sptil015UnclonedValueTypeMutation,
            "RuntimeFootgun",
            "Non-blittable IL2CPP struct wrapper is mutated without .Clone() or on a temporary fresh box.",
            DiagnosticSeverity.Warning,
            DiagnosticCertainty.ConfirmedTrap,
            "Call .Clone() before mutating a copied Il2CppSystem.ValueType wrapper, or copy indexer/property results to a local, mutate, and write back.",
            "var nextId = baseMongoId;\nnextId._counter++;\n// Or direct write on fresh-box IL2CPP indexer:\nstates[i].IsActive = true;",
            "var nextId = baseMongoId.Clone();\nnextId._counter++;\n// Or copy-mutate-writeback:\nvar state = states[i];\nstate.IsActive = true;\nstates[i] = state;"),

        Create(
            RuleIds.Sptil016NativeJsonPlainField,
            "Serialization",
            "Injected EFT native-Newtonsoft model declares plain C# field/property instead of Il2Cpp*Field.",
            DiagnosticSeverity.Warning,
            DiagnosticCertainty.ConfirmedTrap,
            "Declare serialized fields on injected EFT native-Newtonsoft models with Il2CppStringField, Il2CppValueField<T>, or Il2CppReferenceField<T>.",
            "public sealed class ConditionCustom : Condition\n{\n    public ConditionCustom(IntPtr p) : base(p) { }\n    public string targetId = \"\";\n}",
            "public sealed class ConditionCustom : Condition\n{\n    public ConditionCustom(IntPtr p) : base(p) { }\n    public Il2CppStringField targetId;\n}"),

        Create(
            RuleIds.Sptil017NonPointerBaseConstructor,
            "ClassInjection",
            "Il2CppObjectBase ctor or new Derived() chains to non-IntPtr base instead of DerivedConstructorPointer.",
            DiagnosticSeverity.Error,
            DiagnosticCertainty.ConfirmedTrap,
            "Chain managed constructors to : base(ClassInjector.DerivedConstructorPointer<T>()) and call ClassInjector.DerivedConstructorBody(this).",
            "public CustomPayload() : base() { }",
            "public CustomPayload() : base(ClassInjector.DerivedConstructorPointer<CustomPayload>())\n{\n    ClassInjector.DerivedConstructorBody(this);\n    ClassInjector.InvokeBaseConstructor(this);\n}"),

        Create(
            RuleIds.Sptil018ManagedJsonOnIl2Cpp,
            "Serialization",
            "Managed JSON serializer cannot serialize or deserialize Il2CppObjectBase wrappers directly.",
            DiagnosticSeverity.Error,
            DiagnosticCertainty.ConfirmedTrap,
            "Use EFT's native JsonExtensions/IL2CPP Newtonsoft.Json, map to a plain managed DTO, or pass explicit custom serializer options/converters.",
            "var json = System.Text.Json.JsonSerializer.Serialize(raidSettings);",
            "var json = JsonExtensions.ToJson(raidSettings);"),

        Create(
            RuleIds.Sptil019UndisposedIl2CppThreadScope,
            "Threading",
            "MainThread.AttachToIl2Cpp() scope is discarded or never disposed.",
            DiagnosticSeverity.Warning,
            DiagnosticCertainty.ConfirmedTrap,
            "Wrap MainThread.AttachToIl2Cpp() in a using declaration (using var scope = MainThread.AttachToIl2Cpp();), call .Dispose(), or return it.",
            "Task.Run(() =>\n{\n    MainThread.AttachToIl2Cpp();\n    ReadGameState();\n});",
            "Task.Run(() =>\n{\n    using var il2cppThread = MainThread.AttachToIl2Cpp();\n    ReadGameState();\n});"),

        Create(
            RuleIds.Sptil020MissingDerivedConstructorBody,
            "ClassInjection",
            "DerivedConstructorPointer<T>() constructor omits ClassInjector.DerivedConstructorBody(this).",
            DiagnosticSeverity.Error,
            DiagnosticCertainty.ConfirmedTrap,
            "Call ClassInjector.DerivedConstructorBody(this) on every path of constructors using ClassInjector.DerivedConstructorPointer<T>().",
            "public CustomWrapper() : base(ClassInjector.DerivedConstructorPointer<CustomWrapper>())\n{\n    _initialized = true;\n}",
            "public CustomWrapper() : base(ClassInjector.DerivedConstructorPointer<CustomWrapper>())\n{\n    ClassInjector.DerivedConstructorBody(this);\n    _initialized = true;\n}"),

        Create(
            RuleIds.Sptil021ClrFieldReflectionOnIl2CppWrapper,
            "Reflection",
            "CLR field reflection misses properties generated for IL2CPP wrapper fields.",
            DiagnosticSeverity.Warning,
            DiagnosticCertainty.ConfirmedTrap,
            "Access the generated wrapper property directly, or use AccessTools.Property / Type.GetProperty (or Il2CppSystem.Type.GetFields()).",
            "private static readonly FieldInfo? SlotViews = AccessTools.Field(typeof(EquipmentTab), \"_slotViews\");",
            "var slotViews = equipmentTab._slotViews;\n// Or dynamically: AccessTools.Property(typeof(EquipmentTab), \"_slotViews\")"),

        Create(
            RuleIds.Sptil022LegacyChainloaderApi,
            "Lifecycle",
            "Legacy BepInEx 5 Chainloader API does not exist under BepInEx 6 IL2CPP.",
            DiagnosticSeverity.Error,
            DiagnosticCertainty.ConfirmedTrap,
            "Use IL2CPPChainloader.Instance.Plugins/.DependencyErrors (cast PluginInfo.Instance to BasePlugin) and AddComponent<T>()/AddUnityComponent<T>().",
            "using BepInEx.Bootstrap;\n\nif (Chainloader.PluginInfos.TryGetValue(\"com.other.mod\", out var otherMod))\n{\n    Log.LogInfo(otherMod.Metadata.Version);\n}",
            "using BepInEx.Unity.IL2CPP;\n\nif (IL2CPPChainloader.Instance.Plugins.TryGetValue(\"com.other.mod\", out var otherMod))\n{\n    Log.LogInfo(otherMod.Metadata.Version);\n    // Cast otherMod.Instance to BasePlugin to access Config\n}"),

        Create(
            RuleIds.Sptil023BareAwaitOnIl2CppTask,
            "Threading",
            "Bare await on Il2CppSystem Task bypasses MainThread.Context and managed cancellation.",
            DiagnosticSeverity.Warning,
            DiagnosticCertainty.ConfirmedTrap,
            "Call .AsManaged() from SPTushonka.Reflection.Il2Cpp before awaiting Il2CppSystem.Threading.Tasks.Task or Task<T>.",
            "await itemController.TryRunNetworkTransaction(operationResult);",
            "using SPTushonka.Reflection.Il2Cpp;\n\nawait itemController.TryRunNetworkTransaction(operationResult).AsManaged();"),

        Create(
            RuleIds.Sptil024IncompleteIl2CppInterfaceRegistration,
            "ClassInjection",
            "Explicit RegisterTypeOptions.Interfaces / [Il2CppImplements] omits base IL2CPP interface(s).",
            DiagnosticSeverity.Warning,
            DiagnosticCertainty.ConfirmedTrap,
            "Include all transitive base IL2CPP interfaces (e.g. IEventSystemHandler) or omit explicit Interfaces so ClassInjector auto-discovers them.",
            "ClassInjector.RegisterTypeInIl2Cpp<MyTrigger>(new RegisterTypeOptions\n{\n    Interfaces = new Il2CppInterfaceCollection(new[] { typeof(IPointerClickHandler) })\n});",
            "ClassInjector.RegisterTypeInIl2Cpp<MyTrigger>(new RegisterTypeOptions\n{\n    Interfaces = new Il2CppInterfaceCollection(new[] { typeof(IPointerClickHandler), typeof(IEventSystemHandler) })\n});"),

        Create(
            RuleIds.Sptil025CustomEnumInIl2CppGeneric,
            "ClassInjection",
            "Custom managed enum passed to a generated IL2CPP generic without supported registration.",
            DiagnosticSeverity.Warning,
            DiagnosticCertainty.ConfirmedTrap,
            "On 1.6.30+, call EnumInjector.RegisterEnumInIl2Cpp<T>(); on <= 1.6.29, use a built-in enum (or EnumInjector.InjectEnumValues<T>) or non-generic base.",
            "public sealed class InsuranceInteractions : ContextInteractions<InsuranceInteractions.EInsuranceAction>\n{\n    public enum EInsuranceAction { Insure }\n}",
            "// On Il2CppInterop.Runtime 1.6.30+, call EnumInjector.RegisterEnumInIl2Cpp<EInsuranceAction>() before ClassInjector.RegisterTypeInIl2Cpp<InsuranceInteractions>().\n// On <= 1.6.29, use a built-in IL2CPP enum or a non-generic/dynamic base such as EmptyContextInteractions:\npublic sealed class InsuranceInteractions : ContextInteractions<EItemInfoButton>\n{\n}"),

        Create(
            RuleIds.Sptil026ManagedArrayOutBuffer,
            "RuntimeFootgun",
            "Managed T[] converts to a throwaway IL2CPP array on out-buffer APIs, staying zero-filled.",
            DiagnosticSeverity.Warning,
            DiagnosticCertainty.ConfirmedTrap,
            "Allocate and pass an Il2CppStructArray<T>, Il2CppReferenceArray<T>, or Il2CppStringArray directly instead of a managed T[].",
            "var corners = new Vector3[4];\nrectTransform.GetWorldCorners(corners);",
            "var corners = new Il2CppStructArray<Vector3>(4);\nrectTransform.GetWorldCorners(corners);"),

        Create(
            RuleIds.Sptil027ConditionalWeakTableOnIl2Cpp,
            "RuntimeFootgun",
            "ConditionalWeakTable keyed on an IL2CPP wrapper silently loses entries on wrapper GC.",
            DiagnosticSeverity.Warning,
            DiagnosticCertainty.ConfirmedTrap,
            "Key a Dictionary/ConcurrentDictionary by native .Pointer (or stable ID, cleared on teardown), or attach an injected MonoBehaviour component.",
            "private static readonly ConditionalWeakTable<Item, ExtraState> States = new();",
            "private static readonly Dictionary<IntPtr, ExtraState> States = new();\n// Key by item.Pointer and clear on GameWorld.OnDispose / OnDestroy"),

        Create(
            RuleIds.Sptil028ClrTypeInIl2CppReflectionSignature,
            "Reflection",
            "CLR System.* or T[] in reflection Type[] misses IL2CPP overloads or hits synthetic adapters.",
            DiagnosticSeverity.Warning,
            DiagnosticCertainty.ConfirmedTrap,
            "Replace managed System.* types and T[] in reflection Type[] arrays with their Il2CppSystem.* and Il2Cpp*Array equivalents.",
            "var method = AccessTools.Method(typeof(InventoryController), \"Apply\", new[] { typeof(System.Collections.Generic.List<Item>), typeof(string[]) });",
            "var method = AccessTools.Method(typeof(InventoryController), \"Apply\", new[] { typeof(Il2CppSystem.Collections.Generic.List<Item>), typeof(Il2CppStringArray) });"),

        Create(
            RuleIds.Sptil029InterfaceReferenceEquality,
            "RuntimeFootgun",
            "CLR equality (==/!=/ReferenceEquals) on IIl2CppObjectBase compares transient proxies.",
            DiagnosticSeverity.Warning,
            DiagnosticCertainty.ConfirmedTrap,
            "Compare native pointers (a?.Pointer == b?.Pointer) or cast to Il2CppObjectBase before using == / != on IIl2CppObjectBase operands.",
            "if (currentOwner == targetOwner)\n{\n    Apply();\n}",
            "if (currentOwner?.Pointer == targetOwner?.Pointer)\n{\n    Apply();\n}"),

        Create(
            RuleIds.Sptil030GenericManagedIl2CppSubclass,
            "ClassInjection",
            "Generic managed Il2CppObjectBase subclass (or subclass of one) fails ClassInjector.",
            DiagnosticSeverity.Error,
            DiagnosticCertainty.ConfirmedTrap,
            "Extract shared generic logic into a separate non-IL2CPP helper class (composition) or remove generic type parameters.",
            "public sealed class PooledBehaviour<T> : MonoBehaviour\n{\n    public PooledBehaviour(IntPtr ptr) : base(ptr) { }\n}",
            "public sealed class PoolLogic<T>\n{\n    public void Return(T item) { }\n}\npublic sealed class IntPooledBehaviour : MonoBehaviour\n{\n    private readonly PoolLogic<int> _logic = new();\n    public IntPooledBehaviour(IntPtr ptr) : base(ptr) { }\n}"),

        Create(
            RuleIds.Sptil031NullValueTypeSetter,
            "RuntimeFootgun",
            "Assigning null/default to an IL2CPP ValueType field, array element, or Harmony ref/out parameter.",
            DiagnosticSeverity.Error,
            DiagnosticCertainty.ConfirmedTrap,
            "Assign new T() instead of null/default to instance [FieldAccessor] setters, Il2CppReferenceArray<T> indexers, and Harmony ref/out ValueType params.",
            "player.BotSettings = null;",
            "player.BotSettings = new BotControllerSettings();"),

        Create(
            RuleIds.Sptil032PlainClassImplementsIl2CppInterface,
            "ClassInjection",
            "Plain managed class implements IIl2CppObjectBase without inheriting Il2CppObjectBase.",
            DiagnosticSeverity.Error,
            DiagnosticCertainty.ConfirmedTrap,
            "Inherit Il2CppSystem.Object (or use [GameClass]) and register the interface with ClassInjector instead of implementing IIl2CppObjectBase on a plain class.",
            "public sealed class CustomPriceSource : IBasePriceSource\n{\n    public IntPtr Pointer => IntPtr.Zero;\n}",
            "public sealed class CustomPriceSource : Il2CppSystem.Object\n{\n    public CustomPriceSource(IntPtr ptr) : base(ptr) { }\n}"),

        Create(
            RuleIds.Sptil033ManagedLockOnIl2CppWrapper,
            "Threading",
            "C# lock / System.Threading.Monitor on an IL2CPP wrapper locks only the CLR proxy.",
            DiagnosticSeverity.Warning,
            DiagnosticCertainty.ConfirmedTrap,
            "Use Il2CppSystem.Threading.Monitor.Enter/Exit for native game locks, or lock on a dedicated managed object / System.Threading.Lock.",
            "lock (player)\n{\n    UpdateState();\n}",
            "private static readonly object _sync = new();\nlock (_sync)\n{\n    UpdateState();\n}"),

        Create(
            RuleIds.Sptil034UnfilteredIl2CppConstructorLookup,
            "Reflection",
            "Unfiltered GetConstructors/GetDeclaredConstructors (.Single()/.First()/[0]) hits T(IntPtr).",
            DiagnosticSeverity.Warning,
            DiagnosticCertainty.ConfirmedTrap,
            "Pass explicit parameter types to AccessTools.Constructor(typeof(T), new[] { ... }) or filter out the synthetic single-IntPtr constructor.",
            "protected override MethodBase GetTargetMethod() =>\n    AccessTools.GetDeclaredConstructors(typeof(Player)).Single();",
            "protected override MethodBase GetTargetMethod() =>\n    AccessTools.Constructor(typeof(Player), new[] { typeof(int) });"),

        Create(
            RuleIds.Sptil035InheritedPatchReflectedType,
            "Patching",
            "Patch targets inherited non-overridden member with ReflectedType != DeclaringType.",
            DiagnosticSeverity.Error,
            DiagnosticCertainty.ConfirmedTrap,
            "Target the declaring base type directly (typeof(BaseType)) or normalize the MethodBase with .GetDeclaredMember().",
            "protected override MethodBase GetTargetMethod() =>\n    AccessTools.Method(typeof(LootableContainer), nameof(LootableContainer.PlaySound));",
            "protected override MethodBase GetTargetMethod() =>\n    AccessTools.Method(typeof(WorldInteractiveObject), nameof(WorldInteractiveObject.PlaySound));"),

        Create(
            RuleIds.Sptil037CoroutinePrefixSkipWithoutResult,
            "Patching",
            "Coroutine prefix returns false on IEnumerator target without assigning __result.",
            DiagnosticSeverity.Warning,
            DiagnosticCertainty.ConfirmedTrap,
            "Add 'ref Il2CppSystem.Collections.IEnumerator __result' and assign an empty IL2CPP enumerator before returning false.",
            "[PatchPrefix]\nprivate static bool Prefix() => false;",
            "[PatchPrefix]\nprivate static bool Prefix(ref Il2CppSystem.Collections.IEnumerator __result)\n{\n    __result = EmptyCoroutine();\n    return false;\n}"),

        Create(
            RuleIds.SharedNativeBody,
            "Patching",
            "Target shares folded native RVA with other IL2CPP methods (Info/ManualCheck if Win64SlotGuarded).",
            DiagnosticSeverity.Warning,
            DiagnosticCertainty.ConfirmedTrap,
            "Patch an unshared caller/callee (1.6.16+ SharedBodyGuard -> Info/ManualCheck when Win64SlotGuarded; primitives/byref/generics/interfaces/>8B warn; 1.6.30+ refuses interfaces).",
            "protected override MethodBase GetTargetMethod() =>\n    AccessTools.Method(typeof(FoldedHelper), nameof(FoldedHelper.IsActive));",
            "protected override MethodBase GetTargetMethod() =>\n    AccessTools.Method(typeof(RaidController), nameof(RaidController.TickActiveState));"),

        Create(
            RuleIds.MissingTarget,
            "Patching",
            "Static patch target type or method could not be found in SPT 5.0 assemblies.",
            DiagnosticSeverity.Error,
            DiagnosticCertainty.ConfirmedTrap,
            "Update ModulePatch.GetTargetMethod() to the renamed or relocated SPT 5.0 target type and method signature.",
            "protected override MethodBase GetTargetMethod() =>\n    AccessTools.Method(typeof(LocalGame), \"smethod_8\");",
            "protected override MethodBase GetTargetMethod() =>\n    AccessTools.Method(typeof(LocalGame), nameof(LocalGame.ModifyBossWaveSettings));"),

        Create(
            RuleIds.UnresolvedDynamicTarget,
            "Patching",
            "Dynamic GetTargetMethod() body cannot be resolved statically; manual runtime check advised.",
            DiagnosticSeverity.Info,
            DiagnosticCertainty.ManualCheck,
            "Verify dynamic GetTargetMethod() registration and [Warning:Il2CppInterop] notices in BepInEx/LogOutput.log at startup.",
            "protected override MethodBase GetTargetMethod() =>\n    CustomRuntimeFinder.FindByConfig(PluginConfig.TargetName.Value);",
            "protected override MethodBase GetTargetMethod() =>\n    AccessTools.Method(typeof(Player), nameof(Player.Init));"),

        Create(
            RuleIds.CiDegradedMode,
            "Environment",
            "Optional SPT 5.0 binary artifacts were omitted; checks requiring missing artifacts were skipped.",
            DiagnosticSeverity.Info,
            DiagnosticCertainty.ManualCheck,
            "Pass --spt-dir <SPT root> locally to enable full target, signature, [InlinedInto], .pdata, and shared-RVA checks.",
            "spt-il2cpp-doctor check-patches ./MyMod.dll",
            "spt-il2cpp-doctor check-patches ./MyMod.dll --spt-dir D:\\SPT5.0"),

        Create(
            RuleIds.MovedAssembly,
            "ApiDiff",
            "Referenced EFT type moved out of its original assembly into another target SPT assembly.",
            DiagnosticSeverity.Warning,
            DiagnosticCertainty.ApiDiffHandoff,
            "Reference the split target assembly via EscapeFromTushonka.GameLibs on net10.0 and recompile.",
            "<Reference Include=\"Assembly-CSharp\">\n  <HintPath>..\\EscapeFromTarkov_Data\\Managed\\Assembly-CSharp.dll</HintPath>\n</Reference>",
            "<PackageReference Include=\"EscapeFromTushonka.GameLibs\" Version=\"1.3.5.1-*\" PrivateAssets=\"all\" />"),

        Create(
            RuleIds.MissingType,
            "ApiDiff",
            "Referenced EFT or Unity type no longer exists in target SPT assemblies.",
            DiagnosticSeverity.Error,
            DiagnosticCertainty.ApiDiffHandoff,
            "Migrate references from removed types to their target EFT / Unity 6 counterparts.",
            "using LegacyHelper = OldRemoved41Type;",
            "// Replace with the target EFT / Unity 6 equivalent from EscapeFromTushonka.GameLibs"),

        Create(
            RuleIds.MissingMember,
            "ApiDiff",
            "Referenced method, field, or property signature no longer exists on the target SPT type.",
            DiagnosticSeverity.Error,
            DiagnosticCertainty.ApiDiffHandoff,
            "Update member calls and accesses to match the target EFT / Unity 6 signature (use map-symbols for numbered method_N targets).",
            "rigidbody.velocity = Vector3.zero;",
            "rigidbody.linearVelocity = Vector3.zero;"),

        Create(
            RuleIds.LegacyFramework,
            "ApiDiff",
            "Assembly references legacy SPT 4.1 / BepInEx 5 Mono packages or server-only SPTarkov assemblies.",
            DiagnosticSeverity.Error,
            DiagnosticCertainty.ApiDiffHandoff,
            "Replace legacy SPT 4.1 / BepInEx 5 Mono references with SPTushonka.Modules and BepInEx.Unity.IL2CPP from nuget.sp-tushonka.com.",
            "<Reference Include=\"spt-reflection\" />\n<PackageReference Include=\"BepInEx.Core\" Version=\"5.*\" />",
            "<PackageReference Include=\"SPTushonka.Modules\" Version=\"5.0.*\" />\n<PackageReference Include=\"BepInEx.Unity.IL2CPP\" Version=\"6.0.0-be.*\" />"),

        Create(
            RuleIds.TargetFrameworkMismatch,
            "Manifest",
            "Project TargetFramework must be net10.0 for SPT 5.0 (Warning + Roslyn on net6.0-net9.0; Error if older).",
            DiagnosticSeverity.Error,
            DiagnosticCertainty.ConfirmedTrap,
            "Set <TargetFramework>net10.0</TargetFramework> in your .csproj or imported Build.props (net6.0-net9.0 warn and keep Roslyn enabled).",
            "<TargetFramework>netstandard2.1</TargetFramework>",
            "<TargetFramework>net10.0</TargetFramework>"),

        Create(
            RuleIds.NuGetSourceMapping,
            "Manifest",
            "nuget.config must map SPT 5.0 packages exclusively to nuget.sp-tushonka.com via packageSourceMapping.",
            DiagnosticSeverity.Warning,
            DiagnosticCertainty.ConfirmedTrap,
            "Add nuget.config mapping BepInEx.*, Il2CppInterop.*, UnityEngine.Modules.IL2CPP, EscapeFromTushonka.*, and SPTushonka.* exclusively to nuget.sp-tushonka.com.",
            "<packageSources>\n  <add key=\"BepInEx\" value=\"https://nuget.bepinex.dev/v3/index.json\" />\n</packageSources>",
            "<packageSourceMapping>\n  <packageSource key=\"SP-Tushonka\">\n    <package pattern=\"BepInEx.*\" />\n    <package pattern=\"Il2CppInterop.*\" />\n    <package pattern=\"UnityEngine.Modules.IL2CPP\" />\n    <package pattern=\"EscapeFromTushonka.*\" />\n    <package pattern=\"SPTushonka.*\" />\n  </packageSource>\n</packageSourceMapping>"),

        Create(
            RuleIds.ServerPackageTrap,
            "Manifest",
            "Client mod references server-only SPTushonka.* or SPTarkov.* package instead of SPTushonka.Modules.",
            DiagnosticSeverity.Error,
            DiagnosticCertainty.ConfirmedTrap,
            "Replace server-only SPTushonka.* (Reflection/Common/DI/Server.*) or SPTarkov.* packages with client SPTushonka.Modules.",
            "<PackageReference Include=\"SPTushonka.Reflection\" Version=\"5.0.*\" />",
            "<PackageReference Include=\"SPTushonka.Modules\" Version=\"5.0.*\" />"),

        Create(
            RuleIds.PrePatchVersionGate,
            "Manifest",
            "SPTushonka package dependency version breaches SPTushonka.PrePatch Major.Minor startup gate.",
            DiagnosticSeverity.Error,
            DiagnosticCertainty.ConfirmedTrap,
            "Constrain SPTushonka.* PackageReference versions to SPT 5.0 Major.Minor (e.g. \"5.0.*\" or \"[5.0.0, 5.1.0)\").",
            "<PackageReference Include=\"SPTushonka.Modules\" Version=\"*\" />",
            "<PackageReference Include=\"SPTushonka.Modules\" Version=\"5.0.*\" />"),

        Create(
            RuleIds.LegacySptGuid,
            "Manifest",
            "Legacy com.spt.* or com.aki.* plugin GUID literal must be migrated to com.sptushonka.*.",
            DiagnosticSeverity.Warning,
            DiagnosticCertainty.ConfirmedTrap,
            "Update legacy com.spt.* or com.aki.* plugin GUID literals to com.sptushonka.*.",
            "[BepInDependency(\"com.spt.singleplayer\", \">=5.0.0\")]",
            "[BepInDependency(\"com.sptushonka.singleplayer\", \">=5.0.0\")]"),

        Create(
            RuleIds.LegacySptDataPath,
            "Manifest",
            "Legacy SPT_Data or Aki_Data path literal moved under SPT_Runtime in SPT 5.0.",
            DiagnosticSeverity.Warning,
            DiagnosticCertainty.ConfirmedTrap,
            "Move root-level SPT_Data/Aki_Data under SPT_Runtime (e.g. Path.Combine(root, \"SPT_Runtime\", \"SPT_Data\", ...)) or use RequestHandler.",
            "var dataDir = Path.Combine(rootDir, \"SPT_Data\");",
            "var dataDir = Path.Combine(rootDir, \"SPT_Runtime\", \"SPT_Data\");"),

        Create(
            RuleIds.InteropAssemblyShadow,
            "Manifest",
            "Plugin package, build output, or reference collides with a BepInEx/interop/ assembly name.",
            DiagnosticSeverity.Error,
            DiagnosticCertainty.ConfirmedTrap,
            "Remove colliding DLLs (use System.Text.Json or native interop wrappers), set <Private>false</Private> on interop refs, or internalize via ILRepack.",
            "<PackageReference Include=\"Newtonsoft.Json\" Version=\"13.0.3\" />\n<None Include=\"libs\\Newtonsoft.Json.dll\" CopyToOutputDirectory=\"PreserveNewest\" />",
            "<!-- Use System.Text.Json or EFT's native Newtonsoft.Json interop wrapper (from EscapeFromTushonka.GameLibs) instead of bundling Newtonsoft.Json.dll -->"),

        Create(
            RuleIds.DuplicatePluginGuid,
            "Manifest",
            "Two or more deployed BepInEx plugins declare the same [BepInPlugin] GUID (or collide with a core SPT GUID).",
            DiagnosticSeverity.Error,
            DiagnosticCertainty.ConfirmedTrap,
            "Remove the duplicate mod copy or assign a unique reverse-DNS [BepInPlugin] GUID that does not collide with another plugin or com.sptushonka.* core module.",
            "[BepInPlugin(\"com.sptushonka.core\", \"MyMod\", \"1.0.0\")]",
            "[BepInPlugin(\"com.author.mymod\", \"MyMod\", \"1.0.0\")]"),

        Create(
            RuleIds.UnbuiltProjectAssembly,
            "Environment",
            "No compiled output assembly found; compiled-IL, diff-api, and bin/-sibling checks skipped.",
            DiagnosticSeverity.Info,
            DiagnosticCertainty.ManualCheck,
            "Run dotnet build on the project (or pass the compiled .dll path) to include compiled-IL, diff-api, and bin/-sibling shadow checks.",
            "spt-il2cpp-doctor scan ./MyMod.csproj --spt-dir D:\\SPT5.0",
            "dotnet build ./MyMod.csproj -c Release\nspt-il2cpp-doctor scan ./MyMod.csproj --spt-dir D:\\SPT5.0"),
    ];

    private static readonly Dictionary<string, RuleDescriptor> RulesById =
        OrderedRules.ToDictionary(static r => r.Id, StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyList<RuleDescriptor> All => OrderedRules;

    public static bool TryGet(string? ruleId, [NotNullWhen(true)] out RuleDescriptor? descriptor)
    {
        if (string.IsNullOrWhiteSpace(ruleId))
        {
            descriptor = null;
            return false;
        }

        return RulesById.TryGetValue(ruleId.Trim(), out descriptor);
    }

    public static IReadOnlyList<string> SuggestSimilarRules(string? token, int max = 5)
    {
        if (string.IsNullOrWhiteSpace(token) || max <= 0)
        {
            return [];
        }

        var query = token.Trim().ToUpperInvariant();
        var compactQuery = query.Replace("_", string.Empty, StringComparison.Ordinal).Replace("-", string.Empty, StringComparison.Ordinal);
        if (compactQuery.Length == 0 || !compactQuery.Any(char.IsLetterOrDigit))
        {
            return [];
        }

        var maxEditDistance = Math.Max(3, query.Length / 2);

        // Numeric shorthand e.g. "15" or "015" or "SPTIL15" -> "SPTIL015"
        string? normalizedNumericId = null;
        var digitTail = query.StartsWith("SPTIL", StringComparison.Ordinal) ? query[5..] : query;
        if (digitTail.Length is >= 1 and <= 3 && digitTail.All(char.IsAsciiDigit))
        {
            normalizedNumericId = $"SPTIL{digitTail.PadLeft(3, '0')}";
        }

        var scored = new List<(int Tier, int Distance, string Id)>();
        foreach (var rule in OrderedRules)
        {
            var idUpper = rule.Id.ToUpperInvariant();
            var compactId = idUpper.Replace("_", string.Empty, StringComparison.Ordinal);

            if (normalizedNumericId is not null && string.Equals(idUpper, normalizedNumericId, StringComparison.Ordinal))
            {
                scored.Add((0, 0, rule.Id));
                continue;
            }

            if (idUpper.Contains(query, StringComparison.Ordinal) ||
                compactId.Contains(compactQuery, StringComparison.Ordinal) ||
                (query.Length >= 4 && query.Contains(idUpper, StringComparison.Ordinal)))
            {
                scored.Add((1, Math.Abs(idUpper.Length - query.Length), rule.Id));
                continue;
            }

            var dist = Math.Min(
                ComputeLevenshteinDistance(query, idUpper),
                ComputeLevenshteinDistance(compactQuery, compactId));
            if (dist <= maxEditDistance)
            {
                scored.Add((2, dist, rule.Id));
                continue;
            }

            if (query.Length >= 4 &&
                (rule.Category.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                 rule.ShortDescription.Contains(query, StringComparison.OrdinalIgnoreCase)))
            {
                scored.Add((3, 0, rule.Id));
            }
        }

        return scored
            .OrderBy(static s => s.Tier)
            .ThenBy(static s => s.Distance)
            .ThenBy(static s => s.Id, StringComparer.Ordinal)
            .Select(static s => s.Id)
            .Take(max)
            .ToArray();
    }

    private static int ComputeLevenshteinDistance(string a, string b)
    {
        if (a.Length == 0)
        {
            return b.Length;
        }

        if (b.Length == 0)
        {
            return a.Length;
        }

        var prev = new int[b.Length + 1];
        var curr = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++)
        {
            prev[j] = j;
        }

        for (var i = 1; i <= a.Length; i++)
        {
            curr[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                curr[j] = Math.Min(
                    Math.Min(curr[j - 1] + 1, prev[j] + 1),
                    prev[j - 1] + cost);
            }

            (prev, curr) = (curr, prev);
        }

        return prev[b.Length];
    }

    public static RuleDescriptor GetOrCreate(string ruleId, DiagnosticSeverity severity, DiagnosticCertainty certainty)
    {
        if (RulesById.TryGetValue(ruleId, out var existing))
        {
            return existing;
        }

        return new RuleDescriptor(
            Id: ruleId,
            Category: "General",
            ShortDescription: ruleId,
            DefaultSeverity: severity,
            DefaultCertainty: certainty,
            DefaultRecommendedFix: string.Empty,
            HelpUri: null);
    }

    private static RuleDescriptor Create(
        string id,
        string category,
        string shortDescription,
        DiagnosticSeverity severity,
        DiagnosticCertainty certainty,
        string recommendedFix,
        string beforeSnippet,
        string afterSnippet) =>
        new(
            Id: id,
            Category: category,
            ShortDescription: shortDescription,
            DefaultSeverity: severity,
            DefaultCertainty: certainty,
            DefaultRecommendedFix: recommendedFix,
            HelpUri: SchemaConstants.BuildRuleHelpUri(id),
            BeforeSnippet: beforeSnippet,
            AfterSnippet: afterSnippet);
}
