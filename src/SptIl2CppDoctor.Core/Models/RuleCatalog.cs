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
            "[BepInDependency] uses a bare exact-match version string or legacy com.spt.*/com.aki.* GUID.",
            DiagnosticSeverity.Warning,
            DiagnosticCertainty.ConfirmedTrap,
            "Use a SemVer range operator (e.g. \">=5.0.0\") in [BepInDependency] and migrate com.spt.*/com.aki.* GUIDs to com.sptushonka.*.",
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
            "Patch targets an unpatchable IL2CPP field accessor or synthetic [OverloadResolutionPriority(-1)] overload.",
            DiagnosticSeverity.Error,
            DiagnosticCertainty.ConfirmedTrap,
            "Target the native-backed IL2CPP method overload using Il2CppSystem.* parameter types, or patch a caller that accesses the field.",
            "protected override MethodBase GetTargetMethod() =>\n    typeof(MonoBehaviour).GetMethod(nameof(MonoBehaviour.StartCoroutine), new[] { typeof(System.Collections.IEnumerator) })!;",
            "protected override MethodBase GetTargetMethod() =>\n    typeof(MonoBehaviour).GetMethod(nameof(MonoBehaviour.StartCoroutine), new[] { typeof(Il2CppSystem.Collections.IEnumerator) })!;"),

        Create(
            RuleIds.Sptil008InlinedTarget,
            "Patching",
            "Patch targets an AOT-inlined IL2CPP method whose native callers bypass detours.",
            DiagnosticSeverity.Warning,
            DiagnosticCertainty.ConfirmedTrap,
            "Patch the named inlining EFT/game caller(s) (or postfix the caller and inspect __result for inlined constructors) or a non-global ForwardsTo target instead of the AOT-inlined method.",
            "protected override MethodBase GetTargetMethod() =>\n    AccessTools.PropertyGetter(typeof(AbstractGame), nameof(AbstractGame.InRaid));",
            "protected override MethodBase GetTargetMethod() =>\n    AccessTools.Method(typeof(LocalGame), nameof(LocalGame.Stop));"),

        Create(
            RuleIds.Sptil009GenericSharedBody,
            "Patching",
            "Patch targets a generic method or reference-type generic class sharing one native IL2CPP body.",
            DiagnosticSeverity.Warning,
            DiagnosticCertainty.ConfirmedTrap,
            "Patch a non-generic caller or inner helper instead of detouring a shared reference-type generic IL2CPP body (for Unity callbacks, attach a MonoBehaviour or guard __instance as Il2CppObjectBase with .TryCast<T>()).",
            "protected override MethodBase GetTargetMethod() =>\n    typeof(PoolManager).GetMethod(nameof(PoolManager.CreateFromPool))!.MakeGenericMethod(typeof(Player));",
            "protected override MethodBase GetTargetMethod() =>\n    AccessTools.Method(typeof(LocalGame), nameof(LocalGame.SpawnPlayer));"),

        Create(
            RuleIds.Sptil010MissingIntPtrConstructor,
            "ClassInjection",
            "Non-abstract managed Il2CppObjectBase subclass lacks a public (IntPtr) constructor chaining to base(ptr).",
            DiagnosticSeverity.Error,
            DiagnosticCertainty.ConfirmedTrap,
            "Add public T(IntPtr ptr) : base(ptr) { } on non-abstract managed Il2CppObjectBase subclasses and ensure the type is registered (ClassInjector.RegisterTypeInIl2Cpp<T>(), AddComponent<T>(), or Il2CppInjection.RegisterAll).",
            "public sealed class CustomHud : MonoBehaviour\n{\n    private void Update() { }\n}",
            "public sealed class CustomHud : MonoBehaviour\n{\n    public CustomHud(IntPtr ptr) : base(ptr) { }\n    private void Update() { }\n}"),

        Create(
            RuleIds.Sptil011MissingInvokeBaseConstructor,
            "ClassInjection",
            "Managed Il2CppObjectBase constructor allocates via DerivedConstructorPointer<T>() without calling ClassInjector.InvokeBaseConstructor.",
            DiagnosticSeverity.Warning,
            DiagnosticCertainty.ConfirmedTrap,
            "Call ClassInjector.InvokeBaseConstructor(this, ...) after ClassInjector.DerivedConstructorBody(this) so native base fields initialize.",
            "public CustomController() : base(ClassInjector.DerivedConstructorPointer<CustomController>())\n{\n    ClassInjector.DerivedConstructorBody(this);\n}",
            "public CustomController() : base(ClassInjector.DerivedConstructorPointer<CustomController>())\n{\n    ClassInjector.DerivedConstructorBody(this);\n    ClassInjector.InvokeBaseConstructor(this);\n}"),

        Create(
            RuleIds.Sptil012UnsupportedIl2CppExportSignature,
            "ClassInjection",
            "Injected Il2CppObjectBase instance member uses unsupported IL2CPP-export signature without [HideFromIl2Cpp].",
            DiagnosticSeverity.Error,
            DiagnosticCertainty.ConfirmedTrap,
            "Add [HideFromIl2Cpp] to generic methods, by-ref returns, closed generic managed Il2CppObjectBase parameters, or IL2CPP/Unity callback slots using non-IL2CPP types on Il2CppObjectBase subclasses.",
            "public sealed class CustomHud : MonoBehaviour\n{\n    public CustomHud(IntPtr p) : base(p) { }\n    public void AddMarker<T>(bool status) => _ = status;\n}",
            "public sealed class CustomHud : MonoBehaviour\n{\n    public CustomHud(IntPtr p) : base(p) { }\n    [HideFromIl2Cpp]\n    public void AddMarker<T>(bool status) => _ = status;\n}"),

        Create(
            RuleIds.Sptil013InvalidIl2CppCastOrPattern,
            "TypeBoundary",
            "C# casts, 'is', 'as', or pattern match fail across IL2CPP array, boxed-value, unimplemented-interface, or unresolved-generic boundaries.",
            DiagnosticSeverity.Error,
            DiagnosticCertainty.ConfirmedTrap,
            "Use .TryCast<T>() / .Cast<T>() for IL2CPP arrays, generic interfaces, unimplemented interfaces, and unresolved generic classes (1.6.30+ resolves generated generic classes with generated/primitive/string/1D-Il2Cpp-array arguments; <= 1.6.29 requires .TryCast<T>() for all generics), and .Unbox<T>() for boxed value types.",
            "if (il2cppObj is Il2CppReferenceArray<Item> items) { }",
            "if (il2cppObj.TryCast<Il2CppReferenceArray<Item>>() is { } items) { }"),

        Create(
            RuleIds.Sptil014AddDisposableDelegateBinding,
            "RuntimeFootgun",
            "Generic AddDisposable<T>(T) binds a managed delegate instead of AddDisposable(Il2CppSystem.Action).",
            DiagnosticSeverity.Warning,
            DiagnosticCertainty.ConfirmedTrap,
            "Cast or convert the cleanup callback to Il2CppSystem.Action so AddDisposable(Il2CppSystem.Action) executes on UI disposal.",
            "UI.AddDisposable(() => Unsubscribe());",
            "UI.AddDisposable((Il2CppSystem.Action)(() => Unsubscribe()));"),

        Create(
            RuleIds.Sptil015UnclonedValueTypeMutation,
            "RuntimeFootgun",
            "Non-blittable IL2CPP struct wrapper is mutated without calling .Clone() or directly on a temporary fresh-box receiver.",
            DiagnosticSeverity.Warning,
            DiagnosticCertainty.ConfirmedTrap,
            "Call .Clone() before mutating a copied non-blittable Il2CppSystem.ValueType wrapper; for direct writes on IL2CPP indexers/properties/methods (e.g. states[i].Field = x), copy into a local, mutate the local, and assign it back.",
            "var nextId = baseMongoId;\nnextId._counter++;\n// Or direct write on fresh-box IL2CPP indexer:\nstates[i].IsActive = true;",
            "var nextId = baseMongoId.Clone();\nnextId._counter++;\n// Or copy-mutate-writeback:\nvar state = states[i];\nstate.IsActive = true;\nstates[i] = state;"),

        Create(
            RuleIds.Sptil016NativeJsonPlainField,
            "Serialization",
            "Managed subclass of EFT native-Newtonsoft model declares plain C# field or auto-property instead of Il2Cpp*Field.",
            DiagnosticSeverity.Warning,
            DiagnosticCertainty.ConfirmedTrap,
            "Declare serialized fields on injected EFT native-Newtonsoft models using Il2CppStringField, Il2CppValueField<T>, or Il2CppReferenceField<T> (in Il2CppInterop 1.6.23+, apply [Il2CppAttribute<T>] on Il2Cpp*Field declarations rather than plain C# fields).",
            "public sealed class ConditionCustom : Condition\n{\n    public ConditionCustom(IntPtr p) : base(p) { }\n    public string targetId = \"\";\n}",
            "public sealed class ConditionCustom : Condition\n{\n    public ConditionCustom(IntPtr p) : base(p) { }\n    public Il2CppStringField targetId;\n}"),

        Create(
            RuleIds.Sptil017NonPointerBaseConstructor,
            "ClassInjection",
            "Non-abstract managed Il2CppObjectBase constructor chains directly to a non-IntPtr base constructor instead of ClassInjector.DerivedConstructorPointer<T>().",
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
            "Use EFT's native JsonExtensions/IL2CPP Newtonsoft.Json, map to a plain managed DTO, or pass explicit JsonSerializerOptions/JsonSerializerSettings/JsonConverter.",
            "var json = System.Text.Json.JsonSerializer.Serialize(raidSettings);",
            "var json = JsonExtensions.ToJson(raidSettings);"),

        Create(
            RuleIds.Sptil019UndisposedIl2CppThreadScope,
            "Threading",
            "MainThread.AttachToIl2Cpp() scope is discarded or never disposed.",
            DiagnosticSeverity.Warning,
            DiagnosticCertainty.ConfirmedTrap,
            "Wrap MainThread.AttachToIl2Cpp() in a using declaration/statement (using var il2cppThread = MainThread.AttachToIl2Cpp();), call .Dispose() explicitly, or return the scope.",
            "Task.Run(() =>\n{\n    MainThread.AttachToIl2Cpp();\n    ReadGameState();\n});",
            "Task.Run(() =>\n{\n    using var il2cppThread = MainThread.AttachToIl2Cpp();\n    ReadGameState();\n});"),

        Create(
            RuleIds.Sptil020MissingDerivedConstructorBody,
            "ClassInjection",
            "Managed Il2CppObjectBase constructor allocates via DerivedConstructorPointer<T>() without calling ClassInjector.DerivedConstructorBody(this).",
            DiagnosticSeverity.Error,
            DiagnosticCertainty.ConfirmedTrap,
            "Call ClassInjector.DerivedConstructorBody(this) as the first statement of every non-wrapping constructor that allocates via ClassInjector.DerivedConstructorPointer<T>() (before InvokeBaseConstructor or field access).",
            "public CustomWrapper() : base(ClassInjector.DerivedConstructorPointer<CustomWrapper>())\n{\n    _initialized = true;\n}",
            "public CustomWrapper() : base(ClassInjector.DerivedConstructorPointer<CustomWrapper>())\n{\n    ClassInjector.DerivedConstructorBody(this);\n    _initialized = true;\n}"),

        Create(
            RuleIds.Sptil021ClrFieldReflectionOnIl2CppWrapper,
            "Reflection",
            "CLR field reflection (AccessTools.*Field* / Type.GetField*) misses properties generated for IL2CPP wrapper fields.",
            DiagnosticSeverity.Warning,
            DiagnosticCertainty.ConfirmedTrap,
            "Access the generated wrapper property directly on the IL2CPP instance, or use AccessTools.Property / Type.GetProperty (or Il2CppSystem.Type.GetFields() for native IL2CPP metadata).",
            "private static readonly FieldInfo? SlotViews = AccessTools.Field(typeof(EquipmentTab), \"_slotViews\");",
            "var slotViews = equipmentTab._slotViews;\n// Or dynamically: AccessTools.Property(typeof(EquipmentTab), \"_slotViews\")"),

        Create(
            RuleIds.Sptil022LegacyChainloaderApi,
            "Lifecycle",
            "Legacy BepInEx 5 Chainloader API (PluginInfos / DependencyErrors / ManagerObject) does not exist under BepInEx 6 IL2CPP; use IL2CPPChainloader.Instance.",
            DiagnosticSeverity.Error,
            DiagnosticCertainty.ConfirmedTrap,
            "Replace BepInEx.Bootstrap.Chainloader.PluginInfos / .DependencyErrors with BepInEx.Unity.IL2CPP.IL2CPPChainloader.Instance.Plugins / .DependencyErrors (and cast PluginInfo.Instance to BasePlugin to reach Config); replace ManagerObject with AddComponent<T>() or IL2CPPChainloader.AddUnityComponent<T>().",
            "using BepInEx.Bootstrap;\n\nif (Chainloader.PluginInfos.TryGetValue(\"com.other.mod\", out var otherMod))\n{\n    Log.LogInfo(otherMod.Metadata.Version);\n}",
            "using BepInEx.Unity.IL2CPP;\n\nif (IL2CPPChainloader.Instance.Plugins.TryGetValue(\"com.other.mod\", out var otherMod))\n{\n    Log.LogInfo(otherMod.Metadata.Version);\n    // Cast otherMod.Instance to BasePlugin to access Config\n}"),

        Create(
            RuleIds.Sptil023BareAwaitOnIl2CppTask,
            "Threading",
            "Bare await on Il2CppSystem.Threading.Tasks.Task / ConfiguredTaskAwaitable bypasses MainThread.Context and loses managed cancellation.",
            DiagnosticSeverity.Warning,
            DiagnosticCertainty.ConfirmedTrap,
            "Call .AsManaged() from SPTushonka.Reflection.Il2Cpp before awaiting an Il2CppSystem.Threading.Tasks.Task or Task<T> (e.g., await task.AsManaged() or await task.AsManaged().ConfigureAwait(false)).",
            "await itemController.TryRunNetworkTransaction(operationResult);",
            "using SPTushonka.Reflection.Il2Cpp;\n\nawait itemController.TryRunNetworkTransaction(operationResult).AsManaged();"),

        Create(
            RuleIds.Sptil024IncompleteIl2CppInterfaceRegistration,
            "ClassInjection",
            "Explicit RegisterTypeOptions.Interfaces / [Il2CppImplements] list omits transitive base IL2CPP interface(s).",
            DiagnosticSeverity.Warning,
            DiagnosticCertainty.ConfirmedTrap,
            "Include all transitive base IL2CPP interfaces (e.g., typeof(IEventSystemHandler) alongside IPointer*Handler) in RegisterTypeOptions.Interfaces / [Il2CppImplements], or omit explicit Interfaces so ClassInjector.RegisterTypeInIl2Cpp<T>() discovers them automatically from the class's C# interface list.",
            "ClassInjector.RegisterTypeInIl2Cpp<MyTrigger>(new RegisterTypeOptions\n{\n    Interfaces = new Il2CppInterfaceCollection(new[] { typeof(IPointerClickHandler) })\n});",
            "ClassInjector.RegisterTypeInIl2Cpp<MyTrigger>(new RegisterTypeOptions\n{\n    Interfaces = new Il2CppInterfaceCollection(new[] { typeof(IPointerClickHandler), typeof(IEventSystemHandler) })\n});"),

        Create(
            RuleIds.Sptil025CustomEnumInIl2CppGeneric,
            "ClassInjection",
            "Custom managed enum passed as a generic type argument to a generated IL2CPP generic without supported registration.",
            DiagnosticSeverity.Warning,
            DiagnosticCertainty.ConfirmedTrap,
            "On Il2CppInterop.Runtime 1.6.30+, call EnumInjector.RegisterEnumInIl2Cpp<T>() before registering or using the generic type (Il2CppInjection.RegisterAll skips enums); on <= 1.6.29, use a built-in IL2CPP enum (optionally extended via EnumInjector.InjectEnumValues<T>) or inherit a non-generic/dynamic IL2CPP base such as EmptyContextInteractions or DynamicContextInteractions.",
            "public sealed class InsuranceInteractions : ContextInteractions<InsuranceInteractions.EInsuranceAction>\n{\n    public enum EInsuranceAction { Insure }\n}",
            "// On Il2CppInterop.Runtime 1.6.30+, call EnumInjector.RegisterEnumInIl2Cpp<EInsuranceAction>() before ClassInjector.RegisterTypeInIl2Cpp<InsuranceInteractions>().\n// On <= 1.6.29, use a built-in IL2CPP enum or a non-generic/dynamic base such as EmptyContextInteractions:\npublic sealed class InsuranceInteractions : ContextInteractions<EItemInfoButton>\n{\n}"),

        Create(
            RuleIds.Sptil026ManagedArrayOutBuffer,
            "RuntimeFootgun",
            "Managed T[] implicitly converts to a throwaway IL2CPP array on a mutating out-buffer API, leaving the managed array silently zero-filled.",
            DiagnosticSeverity.Warning,
            DiagnosticCertainty.ConfirmedTrap,
            "Allocate and pass an Il2CppStructArray<T>, Il2CppReferenceArray<T>, or Il2CppStringArray directly instead of a managed T[] (or copy results out of the IL2CPP array after the call).",
            "var corners = new Vector3[4];\nrectTransform.GetWorldCorners(corners);",
            "var corners = new Il2CppStructArray<Vector3>(4);\nrectTransform.GetWorldCorners(corners);"),

        Create(
            RuleIds.Sptil027ConditionalWeakTableOnIl2Cpp,
            "RuntimeFootgun",
            "ConditionalWeakTable<TKey, TValue> keyed on an Il2CppObjectBase or IIl2CppObjectBase wrapper silently loses entries on wrapper GC.",
            DiagnosticSeverity.Warning,
            DiagnosticCertainty.ConfirmedTrap,
            "Key a Dictionary<IntPtr, TValue> / ConcurrentDictionary<IntPtr, TValue> by native .Pointer (or a stable native ID like GetInstanceID() / Item.Id) cleared on teardown, or attach an injected MonoBehaviour component.",
            "private static readonly ConditionalWeakTable<Item, ExtraState> States = new();",
            "private static readonly Dictionary<IntPtr, ExtraState> States = new();\n// Key by item.Pointer and clear on GameWorld.OnDispose / OnDestroy"),

        Create(
            RuleIds.Sptil028ClrTypeInIl2CppReflectionSignature,
            "Reflection",
            "CLR System.* or T[] type in reflection Type[] signature misses the IL2CPP method overload or hits a synthetic wrapper.",
            DiagnosticSeverity.Warning,
            DiagnosticCertainty.ConfirmedTrap,
            "Replace managed System.* types and T[] arrays in Type[] passed to Type.GetMethod/GetConstructor/GetProperty or AccessTools.Method/Constructor with their Il2CppSystem.* and Il2CppStructArray<T>/Il2CppReferenceArray<T>/Il2CppStringArray equivalents.",
            "var method = AccessTools.Method(typeof(InventoryController), \"Apply\", new[] { typeof(System.Collections.Generic.List<Item>), typeof(string[]) });",
            "var method = AccessTools.Method(typeof(InventoryController), \"Apply\", new[] { typeof(Il2CppSystem.Collections.Generic.List<Item>), typeof(Il2CppStringArray) });"),

        Create(
            RuleIds.Sptil029InterfaceReferenceEquality,
            "RuntimeFootgun",
            "CLR reference equality (==, !=, or ReferenceEquals) on IIl2CppObjectBase interface operands compares transient managed proxies instead of native pointers.",
            DiagnosticSeverity.Warning,
            DiagnosticCertainty.ConfirmedTrap,
            "Compare native pointers (a?.Pointer == b?.Pointer) or cast to Il2CppObjectBase before using == / != on IIl2CppObjectBase interface operands.",
            "if (currentOwner == targetOwner)\n{\n    Apply();\n}",
            "if (currentOwner?.Pointer == targetOwner?.Pointer)\n{\n    Apply();\n}"),

        Create(
            RuleIds.Sptil030GenericManagedIl2CppSubclass,
            "ClassInjection",
            "Non-abstract generic managed subclass of Il2CppObjectBase cannot be registered by ClassInjector.",
            DiagnosticSeverity.Error,
            DiagnosticCertainty.ConfirmedTrap,
            "Move shared generic logic onto an abstract base class with non-generic concrete subclasses, or remove the generic type parameters (including enclosing generic outer types).",
            "public sealed class PooledBehaviour<T> : MonoBehaviour\n{\n    public PooledBehaviour(IntPtr ptr) : base(ptr) { }\n}",
            "public abstract class PooledBehaviourBase<T> : MonoBehaviour\n{\n    protected PooledBehaviourBase(IntPtr ptr) : base(ptr) { }\n}\npublic sealed class IntPooledBehaviour : PooledBehaviourBase<int>\n{\n    public IntPooledBehaviour(IntPtr ptr) : base(ptr) { }\n}"),

        Create(
            RuleIds.SharedNativeBody,
            "Patching",
            "Target method shares its native COMDAT/folded RVA with other IL2CPP methods.",
            DiagnosticSeverity.Warning,
            DiagnosticCertainty.ConfirmedTrap,
            "Patch a caller or callee that owns an unshared native RVA in MethodAddressToToken.db (Il2CppInterop 1.6.16+ SharedBodyGuard filters distinct checkable class slots on Win64, not primitives, byref args, value-type 'this', Il2CppSystem.Object, generics, interfaces, or >8B struct return buffers).",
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
            "Referenced EFT type moved out of Assembly-CSharp into a split SPT 5.0 assembly.",
            DiagnosticSeverity.Warning,
            DiagnosticCertainty.ApiDiffHandoff,
            "Reference the split SPT 5.0 assembly via EscapeFromTushonka.GameLibs (1.3.5.1+) on net10.0 and recompile.",
            "<Reference Include=\"Assembly-CSharp\">\n  <HintPath>..\\EscapeFromTarkov_Data\\Managed\\Assembly-CSharp.dll</HintPath>\n</Reference>",
            "<PackageReference Include=\"EscapeFromTushonka.GameLibs\" Version=\"1.3.5.1-*\" PrivateAssets=\"all\" />"),

        Create(
            RuleIds.MissingType,
            "ApiDiff",
            "Referenced EFT or Unity type no longer exists in SPT 5.0 assemblies.",
            DiagnosticSeverity.Error,
            DiagnosticCertainty.ApiDiffHandoff,
            "Migrate references from removed EFT 0.16.9 / Unity 2022 types to their EFT 1.3.5.1 / Unity 6 counterparts.",
            "using LegacyHelper = OldRemoved41Type;",
            "// Replace with the EFT 1.3.5.1 / Unity 6 equivalent from EscapeFromTushonka.GameLibs"),

        Create(
            RuleIds.MissingMember,
            "ApiDiff",
            "Referenced method, field, or property no longer exists on the SPT 5.0 target type.",
            DiagnosticSeverity.Error,
            DiagnosticCertainty.ApiDiffHandoff,
            "Update member calls and accesses to match the EFT 1.3.5.1 / Unity 6 signature (use map-symbols for numbered method_N targets).",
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
            "Project TargetFramework must be net10.0 for SPT 5.0 CoreCLR 10.",
            DiagnosticSeverity.Error,
            DiagnosticCertainty.ConfirmedTrap,
            "Set <TargetFramework>net10.0</TargetFramework> in your .csproj or imported Build.props.",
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
            "Client mod references server-only SPTushonka.* (Reflection/Common/DI/Server.*) or SPTarkov.* NuGet packages instead of SPTushonka.Modules.",
            DiagnosticSeverity.Error,
            DiagnosticCertainty.ConfirmedTrap,
            "Replace server-only SPTushonka.Reflection / SPTushonka.Common / SPTushonka.DI / SPTushonka.Server.* or SPTarkov.* packages with client SPTushonka.Modules from nuget.sp-tushonka.com.",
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
            "Update root-level SPT_Data or Aki_Data literals to live under SPT_Runtime (e.g. Path.Combine(root, \"SPT_Runtime\", \"SPT_Data\", ...)), or use RequestHandler HTTP endpoints.",
            "var dataDir = Path.Combine(rootDir, \"SPT_Data\");",
            "var dataDir = Path.Combine(rootDir, \"SPT_Runtime\");"),

        Create(
            RuleIds.InteropAssemblyShadow,
            "Manifest",
            "Plugin package, build output, or assembly reference collides with an assembly name shipped in BepInEx/interop/.",
            DiagnosticSeverity.Error,
            DiagnosticCertainty.ConfirmedTrap,
            "Remove colliding managed DLLs from BepInEx/plugins/ and output copies: use System.Text.Json or EFT's native Newtonsoft.Json interop wrapper instead of managed Newtonsoft.Json, set <Private>false</Private> on interop references, or internalize with ILRepack / load a renamed payload via AssemblyLoadContext.",
            "<PackageReference Include=\"Newtonsoft.Json\" Version=\"13.0.3\" />\n<None Include=\"libs\\Newtonsoft.Json.dll\" CopyToOutputDirectory=\"PreserveNewest\" />",
            "<!-- Use System.Text.Json or EFT's native Newtonsoft.Json interop wrapper (from EscapeFromTushonka.GameLibs) instead of bundling Newtonsoft.Json.dll -->"),

        Create(
            RuleIds.UnbuiltProjectAssembly,
            "Environment",
            "No compiled output assembly was found on disk for project; binary checks were skipped.",
            DiagnosticSeverity.Info,
            DiagnosticCertainty.ManualCheck,
            "Run dotnet build on the project (or pass the compiled .dll path) to include binary RVA, .pdata, and API diff checks.",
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
