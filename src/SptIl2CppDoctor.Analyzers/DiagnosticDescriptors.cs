using Microsoft.CodeAnalysis;

namespace SptIl2CppDoctor.Analyzers;

internal static class DiagnosticDescriptors
{
    private const string RulesDocBaseUri = "https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/docs/RULES.md";

    public static readonly DiagnosticDescriptor Sptil001BaseUnityPluginOnIl2Cpp = new(
        id: "SPTIL001",
        title: "Mono BaseUnityPlugin cannot load under BepInEx 6 IL2CPP",
        messageFormat: "Plugin '{0}' inherits Mono 'BaseUnityPlugin' while targeting 'BepInEx.Unity.IL2CPP'; inherit 'BepInEx.Unity.IL2CPP.BasePlugin' and override 'Load()'",
        category: "Lifecycle",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "BepInEx 6 IL2CPP plugins inherit BepInEx.Unity.IL2CPP.BasePlugin (not Mono BaseUnityPlugin) and execute initialization in override void Load().",
        helpLinkUri: RulesDocBaseUri + "#sptil001");

    public static readonly DiagnosticDescriptor Sptil002StrandedUnityMessageOnBasePlugin = new(
        id: "SPTIL002",
        title: "Unity MonoBehaviour lifecycle methods are never called on BasePlugin",
        messageFormat: "BasePlugin subclass '{0}' declares Unity lifecycle method '{1}()', which is silently ignored on IL2CPP BasePlugin; move it to 'override void Load()' or an injected MonoBehaviour registered via 'AddComponent<T>()'",
        category: "Lifecycle",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "BepInEx.Unity.IL2CPP.BasePlugin inherits System.Object rather than UnityEngine.MonoBehaviour, so Unity never invokes Awake, Start, Update, or other MonoBehaviour callbacks declared on it.",
        helpLinkUri: RulesDocBaseUri + "#sptil002",
        customTags: [WellKnownDiagnosticTags.CompilationEnd]);

    public static readonly DiagnosticDescriptor Sptil003BepInDependencyRangeOrLegacyGuid = new(
        id: "SPTIL003",
        title: "[BepInDependency] uses bare exact-version string or legacy SPT GUID",
        messageFormat: "{0}",
        category: "Manifest",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "BepInEx 6 parses [BepInDependency(guid, version)] as a SemVer range where bare versions match only that exact release (unlike BepInEx 5 minimum >= matching), and SPT 5.0 modules use com.sptushonka.* GUIDs; hard dependencies on official com.sptushonka.* or legacy com.spt.*/com.aki.* GUIDs elevate per-instance to Error while third-party exact pins and SoftDependency remain Warning.",
        helpLinkUri: RulesDocBaseUri + "#sptil003");

    public static readonly DiagnosticDescriptor Sptil004RemovedOrUnsupportedPatchKind = new(
        id: "SPTIL004",
        title: "IL transpilers and ILManipulators cannot patch IL2CPP targets",
        messageFormat: "{0}",
        category: "Patching",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "SPT 5.0 removed [PatchTranspiler] and [PatchILManipulator], and Harmony IL transpilers/ILManipulators fail against IL2CPP native wrapper methods that lack original CIL bodies; rewrite with [PatchPrefix], [PatchPostfix], or [PatchFinalizer].",
        helpLinkUri: RulesDocBaseUri + "#sptil004");

    public static readonly DiagnosticDescriptor Sptil005TripleUnderscoreFieldInjection = new(
        id: "SPTIL005",
        title: "Harmony triple-underscore (___field) injection fails on IL2CPP wrapper properties",
        messageFormat: "Patch method '{0}.{1}' uses Harmony triple-underscore parameter '{2}' against IL2CPP target '{3}'; access '__instance.{4}' property directly instead",
        category: "Patching",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "Il2CppInterop generates native fields as C# properties backed by NativeFieldInfoPtr_* offsets rather than CLR instance fields, so Harmony ___fieldName parameter injection fails at patch time.",
        helpLinkUri: RulesDocBaseUri + "#sptil005");

    public static readonly DiagnosticDescriptor Sptil006PatchSignatureMismatch = new(
        id: "SPTIL006",
        title: "Patch parameter type conflicts with IL2CPP target signature",
        messageFormat: "{0}",
        category: "Patching",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "IL2CPP detours pass raw Il2CppSystem.* or interop wrapper pointers directly to patch handlers; declaring non-assignable managed System.* types corrupts reads or throws invalid-cast failures (PatchSignatureCheck parity).",
        helpLinkUri: RulesDocBaseUri + "#sptil006");

    public static readonly DiagnosticDescriptor Sptil007SyntheticOrFieldAccessorTarget = new(
        id: "SPTIL007",
        title: "Patch targets an unpatchable IL2CPP field accessor, synthetic (non-zero priority) overload, or synthetic T(IntPtr) constructor",
        messageFormat: "{0}",
        category: "Patching",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "Generated [FieldAccessor] / NativeFieldInfoPtr_* / NativeFieldOffset_* field accessors and synthetic T(IntPtr) pointer constructors have no native method body to detour, and synthetic non-zero [OverloadResolutionPriority] managed-argument overloads are bypassed by native C++ game calls.",
        helpLinkUri: RulesDocBaseUri + "#sptil007");

    public static readonly DiagnosticDescriptor Sptil008InlinedTarget = new(
        id: "SPTIL008",
        title: "Patch targets an AOT-inlined IL2CPP method whose native callers bypass detours",
        messageFormat: "{0}",
        category: "Patching",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Methods marked [InlinedInto] with inlined native copies (Count > 0) or zero direct native callers (DirectCalls == 0) skip native detours at inlined call sites; patch the EFT/game callers or non-global ForwardsTo target instead (avoid hooking global UnityEngine.*/System.* methods; CLI scans auto-suppress when the same mod patches 100% of untruncated named callers with compatible handler kinds, never letting Postfix/Finalizer-only callers suppress Prefix callees).",
        helpLinkUri: RulesDocBaseUri + "#sptil008");

    public static readonly DiagnosticDescriptor Sptil009GenericSharedBody = new(
        id: "SPTIL009",
        title: "Patch targets a generic method or reference-type generic IL2CPP class sharing one native body",
        messageFormat: "{0}",
        category: "Patching",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "IL2CPP shares a single native function body across all reference-type instantiations of generic methods and generic classes, so a native detour intercepts unrelated instantiations with mismatched type arguments.",
        helpLinkUri: RulesDocBaseUri + "#sptil009");

    public static readonly DiagnosticDescriptor Sptil010MissingIntPtrConstructor = new(
        id: "SPTIL010",
        title: "Non-abstract managed Il2CppObjectBase subclass lacks public (IntPtr) constructor chaining to base(ptr)",
        messageFormat: "Managed Il2CppObjectBase subclass '{0}' must declare 'public {0}(IntPtr ptr) : base(ptr)' so IL2CPP trampolines and Il2CppObjectPool can wrap native instances; register explicitly if needed (Il2CppInterop 1.6.30+ also supports lazy first-use registration)",
        category: "ClassInjection",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "Non-abstract managed subclasses of Il2CppObjectBase require a public single-parameter (IntPtr) constructor forwarding the pointer to base(ptr) so ClassInjector trampolines and Il2CppObjectPool can materialize managed wrappers; parameterless direct UnityEngine.MonoBehaviour/ScriptableObject subclasses downgrade per-instance to Warning while EFT subclasses, explicit-constructor classes, and unchained (IntPtr) constructors stay Error.",
        helpLinkUri: RulesDocBaseUri + "#sptil010");

    public static readonly DiagnosticDescriptor Sptil011MissingInvokeBaseConstructor = new(
        id: "SPTIL011",
        title: "Managed Il2CppObjectBase constructor allocates via DerivedConstructorPointer<T>() without calling ClassInjector.InvokeBaseConstructor",
        messageFormat: "Constructor '{0}' allocates an IL2CPP instance via 'ClassInjector.DerivedConstructorPointer' on native base '{1}' without calling 'ClassInjector.InvokeBaseConstructor(this, ...)'; native base fields remain uninitialized",
        category: "ClassInjection",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "ClassInjector.DerivedConstructorPointer<T>() allocates raw IL2CPP object memory without running any native base constructor; call ClassInjector.InvokeBaseConstructor(this, ...) after ClassInjector.DerivedConstructorBody(this) when the native base declares constructors.",
        helpLinkUri: RulesDocBaseUri + "#sptil011");

    public static readonly DiagnosticDescriptor Sptil012UnsupportedIl2CppExportSignature = new(
        id: "SPTIL012",
        title: "Injected Il2CppObjectBase instance member uses unsupported IL2CPP-export signature without [HideFromIl2Cpp]",
        messageFormat: "{0}",
        category: "ClassInjection",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "ClassInjector cannot generate native trampolines for virtual/interface/Unity-slot generic methods, generic methods with constructed-T IL2CPP parameters/returns, by-ref return methods/properties, closed generic managed Il2CppObjectBase parameters, or IL2CPP slot/explicit-interface/Unity callback members taking non-IL2CPP types (Task, Span<T>, managed delegates/collections/arrays, or non-IL2CPP structs); rewrite with IL2CPP interop types or mark managed-only members with [HideFromIl2Cpp].",
        helpLinkUri: RulesDocBaseUri + "#sptil012");

    public static readonly DiagnosticDescriptor Sptil013InvalidIl2CppCastOrPattern = new(
        id: "SPTIL013",
        title: "C# casts, 'is', 'as', or pattern match fail across IL2CPP generic, array, boxed-value, or unimplemented-interface boundaries",
        messageFormat: "{0}",
        category: "TypeBoundary",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "Il2CppObjectPool does not materialize arrays, generic IL2CPP interfaces, or generic classes with non-generated type arguments (nor any inflated generic class on Il2CppInterop.Runtime <= 1.6.29; 1.6.30+ resolves generated generic classes with resolvable type arguments), C# casts/pattern matching without op_Explicit fail on boxed value types, and PassSptUnsealClasses suppresses CS8121 on unimplemented interfaces; use .TryCast<T>() / .Cast<T>() or .Unbox<T>().",
        helpLinkUri: RulesDocBaseUri + "#sptil013");

    public static readonly DiagnosticDescriptor Sptil014AddDisposableDelegateBinding = new(
        id: "SPTIL014",
        title: "Generic AddDisposable<T>(T) binds managed delegate instead of Il2CppSystem.Action overload",
        messageFormat: "{0}",
        category: "RuntimeFootgun",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Generated IL2CPP AddDisposable<T>(T) overloads lack generic constraints and outrank synthetic [OverloadResolutionPriority(-1)] overloads in C# 13, causing managed delegates and natural-type lambdas (System.Action) to bind T instead of AddDisposable(Il2CppSystem.Action); cast or convert the delegate to Il2CppSystem.Action.",
        helpLinkUri: RulesDocBaseUri + "#sptil014");

    public static readonly DiagnosticDescriptor Sptil015UnclonedValueTypeMutation = new(
        id: "SPTIL015",
        title: "Non-blittable IL2CPP struct wrapper is mutated without .Clone() or directly on a temporary fresh box",
        messageFormat: "{0}",
        category: "RuntimeFootgun",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Non-blittable IL2CPP structs are emitted as C# classes (Il2CppSystem.ValueType subclasses) wrapping a native heap box: reference assignment shares the box (call .Clone() before mutating a copied wrapper), while IL2CPP indexers, properties, and methods return a fresh temporary box so direct member writes like states[i].Field = x are silently discarded (copy to a local, mutate, and write back).",
        helpLinkUri: RulesDocBaseUri + "#sptil015");

    public static readonly DiagnosticDescriptor Sptil016NativeJsonPlainField = new(
        id: "SPTIL016",
        title: "Managed subclass of EFT native-Newtonsoft model declares plain C# field or auto-property instead of Il2Cpp*Field",
        messageFormat: "{0}",
        category: "Serialization",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "EFT's native IL2CPP Newtonsoft.Json serializer only sees fields exported into the native Il2CppClass table; declare payload members on injected EFT command, quest condition, item template, hideout requirement, or dialog model subclasses using Il2CppStringField, Il2CppValueField<T>, or Il2CppReferenceField<T>.",
        helpLinkUri: RulesDocBaseUri + "#sptil016");

    public static readonly DiagnosticDescriptor Sptil017NonPointerBaseConstructor = new(
        id: "SPTIL017",
        title: "Non-abstract managed Il2CppObjectBase constructor chains directly to non-IntPtr base constructor instead of ClassInjector.DerivedConstructorPointer<T>()",
        messageFormat: "{0}",
        category: "ClassInjection",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "Calling a generated non-IntPtr IL2CPP base constructor directly (including via new Derived() on a compiler-synthesized implicit parameterless constructor) allocates BaseType.NativeClassPtr via il2cpp_object_new without InjectedClassData GCHandle storage or managed virtual overrides; non-abstract managed Il2CppObjectBase constructors must chain to ClassInjector.DerivedConstructorPointer<T>() (directly or via : this(...)) or wrap an incoming IntPtr.",
        helpLinkUri: RulesDocBaseUri + "#sptil017");

    public static readonly DiagnosticDescriptor Sptil018ManagedJsonOnIl2Cpp = new(
        id: "SPTIL018",
        title: "Managed JSON serializer cannot serialize or deserialize Il2CppObjectBase wrappers directly",
        messageFormat: "{0}",
        category: "Serialization",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "System.Text.Json.JsonSerializer and managed Newtonsoft.Json reflect over CLR wrapper properties (including IntPtr Pointer and ObjectClass) on Il2CppObjectBase types, throwing NotSupportedException on .NET 10 or producing corrupted pointer JSON / NullReferenceException; use EFT's native JsonExtensions/IL2CPP Newtonsoft.Json, map to a plain managed DTO, or pass explicit custom options/settings/converters.",
        helpLinkUri: RulesDocBaseUri + "#sptil018");

    public static readonly DiagnosticDescriptor Sptil019UndisposedIl2CppThreadScope = new(
        id: "SPTIL019",
        title: "MainThread.AttachToIl2Cpp() scope is discarded or never disposed",
        messageFormat: "{0}",
        category: "Threading",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "MainThread.AttachToIl2Cpp() returns an IDisposable Il2CppThreadScope struct that detaches the CLR worker thread from IL2CPP on Dispose(); discarding or leaking the scope leaves thread-pool workers attached and hangs game shutdown APCs.",
        helpLinkUri: RulesDocBaseUri + "#sptil019");

    public static readonly DiagnosticDescriptor Sptil020MissingDerivedConstructorBody = new(
        id: "SPTIL020",
        title: "Managed Il2CppObjectBase constructor allocates via DerivedConstructorPointer<T>() without calling ClassInjector.DerivedConstructorBody(this)",
        messageFormat: "Constructor '{0}' on managed Il2CppObjectBase subclass '{1}' allocates via 'ClassInjector.DerivedConstructorPointer' without calling 'ClassInjector.DerivedConstructorBody(this)'; Il2Cpp*Field descriptors and managed GCHandle wiring will be skipped",
        category: "ClassInjection",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "ClassInjector.DerivedConstructorPointer<T>() allocates raw IL2CPP object memory without wiring Il2Cpp*Field wrappers or allocating and assigning the managed GCHandle; every non-wrapping constructor using DerivedConstructorPointer<T>() must call ClassInjector.DerivedConstructorBody(this).",
        helpLinkUri: RulesDocBaseUri + "#sptil020",
        customTags: WellKnownDiagnosticTags.CompilationEnd);

    public static readonly DiagnosticDescriptor Sptil021ClrFieldReflectionOnIl2CppWrapper = new(
        id: "SPTIL021",
        title: "CLR field reflection misses properties generated for IL2CPP wrapper fields",
        messageFormat: "{0}",
        category: "Reflection",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Il2CppInterop converts all instance and static native fields on generated Il2CppObjectBase wrapper classes into C# properties backed by NativeFieldInfoPtr_*/NativeFieldOffset_* offsets, so Harmony AccessTools field lookups and System.Type field reflection return null or empty results at runtime; access the generated wrapper property directly (or via AccessTools.Property / Type.GetProperty).",
        helpLinkUri: RulesDocBaseUri + "#sptil021");

    public static readonly DiagnosticDescriptor Sptil022LegacyChainloaderApi = new(
        id: "SPTIL022",
        title: "Legacy BepInEx 5 Chainloader API does not exist under BepInEx 6 IL2CPP",
        messageFormat: "{0}",
        category: "Lifecycle",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "BepInEx 6 IL2CPP replaced static BepInEx.Bootstrap.Chainloader (PluginInfos, DependencyErrors, ManagerObject) with BepInEx.Unity.IL2CPP.IL2CPPChainloader.Instance (Plugins, DependencyErrors, and AddUnityComponent<T>()/AddComponent<T>()), and PluginInfo.Instance is object (cast to BasePlugin to access Config).",
        helpLinkUri: RulesDocBaseUri + "#sptil022");

    public static readonly DiagnosticDescriptor Sptil023BareAwaitOnIl2CppTask = new(
        id: "SPTIL023",
        title: "Bare await on Il2CppSystem.Threading.Tasks.Task bypasses MainThread.Context and loses managed cancellation",
        messageFormat: "{0}",
        category: "Threading",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Il2CppInterop implements INotifyCompletion on Il2CppSystem TaskAwaiter so bare await compiles, but CoreCLR 10 AwaitOnCompleted delegates continuation scheduling to IL2CPP TaskAwaiter, bypassing SPTushonka.Reflection.Il2Cpp.MainThread.Context and surfacing cancellation as Il2CppException instead of TaskCanceledException; call .AsManaged() before awaiting.",
        helpLinkUri: RulesDocBaseUri + "#sptil023");

    public static readonly DiagnosticDescriptor Sptil024IncompleteIl2CppInterfaceRegistration = new(
        id: "SPTIL024",
        title: "Explicit IL2CPP interface registration omits transitive base IL2CPP interface",
        messageFormat: "{0}",
        category: "ClassInjection",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Il2CppInterfaceCollection and [Il2CppImplements] register only the exact interface types listed without expanding transitive base IL2CPP interfaces (such as IEventSystemHandler behind IPointer*Handler), breaking native Unity/EFT interface queries like ExecuteEvents; include the missing base IL2CPP interface(s) or omit explicit Interfaces so ClassInjector discovers them automatically from the class's C# interface list.",
        helpLinkUri: RulesDocBaseUri + "#sptil024");

    public static readonly DiagnosticDescriptor Sptil025CustomEnumInIl2CppGeneric = new(
        id: "SPTIL025",
        title: "Custom managed enum used as a generic type argument on generated IL2CPP generic without supported registration",
        messageFormat: "{0}",
        category: "ClassInjection",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Passing an unregistered custom managed (non-IL2CPP) enum as a generic type argument to a generated IL2CPP generic class, interface, or method fails at runtime (Il2CppInjection.RegisterAll and lazy first-use registration skip enums), and Il2CppInterop.Runtime <= 1.6.29 constructs an incomplete native Il2CppClass even after EnumInjector.RegisterEnumInIl2Cpp<T>(); on 1.6.30+, call EnumInjector.RegisterEnumInIl2Cpp<T>() before class registration, or use a built-in IL2CPP enum (optionally extended via EnumInjector.InjectEnumValues<T>) or a non-generic/dynamic base instead.",
        helpLinkUri: RulesDocBaseUri + "#sptil025",
        customTags: WellKnownDiagnosticTags.CompilationEnd);

    public static readonly DiagnosticDescriptor Sptil026ManagedArrayOutBuffer = new(
        id: "SPTIL026",
        title: "Managed T[] implicitly converts to a throwaway IL2CPP array on mutating out-buffer API",
        messageFormat: "{0}",
        category: "RuntimeFootgun",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Passing a managed T[] to a mutating IL2CPP out-buffer method (such as *NonAlloc*, AudioClip.GetData, RectTransform.GetWorldCorners, or GeometryUtility.CalculateFrustumPlanes) invokes op_Implicit(T[]) to allocate a temporary native Il2CppStructArray<T>/Il2CppReferenceArray<T>/Il2CppStringArray with zero copy-back, leaving the managed T[] silently zero-filled; allocate and pass an Il2CppStructArray<T>/Il2CppReferenceArray<T>/Il2CppStringArray directly instead.",
        helpLinkUri: RulesDocBaseUri + "#sptil026");

    public static readonly DiagnosticDescriptor Sptil027ConditionalWeakTableOnIl2Cpp = new(
        id: "SPTIL027",
        title: "ConditionalWeakTable<TKey, TValue> keyed on Il2CppObjectBase / IIl2CppObjectBase wrapper loses entries on wrapper GC",
        messageFormat: "{0}",
        category: "RuntimeFootgun",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Il2CppObjectPool caches native-to-managed wrappers using WeakReference and materializes fresh proxies on demand, so ConditionalWeakTable keyed on Il2CppObjectBase or IIl2CppObjectBase tracks managed wrapper identity rather than native object lifetime and silently drops state when CoreCLR collects the wrapper; key a Dictionary/ConcurrentDictionary by native IntPtr (.Pointer) or a stable native ID (and clear on teardown), or attach an injected MonoBehaviour component.",
        helpLinkUri: RulesDocBaseUri + "#sptil027");

    public static readonly DiagnosticDescriptor Sptil028ClrTypeInIl2CppReflectionSignature = new(
        id: "SPTIL028",
        title: "CLR System.* or T[] type in reflection Type[] signature misses IL2CPP method overload",
        messageFormat: "{0}",
        category: "Reflection",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Generated IL2CPP wrapper methods use Il2CppSystem.* types and Il2CppStructArray<T>/Il2CppReferenceArray<T>/Il2CppStringArray instead of managed System.* collections, delegates, objects, nullables, or T[] arrays; passing managed CLR types in Type[] to Type.GetMethod/GetConstructor/GetProperty or AccessTools.Method/Constructor silently returns null or matches an unpatchable [OverloadResolutionPriority(-1)] synthetic overload.",
        helpLinkUri: RulesDocBaseUri + "#sptil028");

    public static readonly DiagnosticDescriptor Sptil029InterfaceReferenceEquality = new(
        id: "SPTIL029",
        title: "CLR reference equality on IIl2CppObjectBase interface compares transient managed proxies instead of native pointers",
        messageFormat: "{0}",
        category: "RuntimeFootgun",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "C# interfaces cannot inherit Il2CppObjectBase.operator ==/!=, so ==, != (with OperatorMethod == null), and object.ReferenceEquals on IIl2CppObjectBase interface operands (including explicit (object) upcasts) compare managed proxy object identity rather than native IL2CPP pointers and silently return false for two wrappers of the same native object; compare native pointers (a?.Pointer == b?.Pointer) or cast to Il2CppObjectBase.",
        helpLinkUri: RulesDocBaseUri + "#sptil029");

    public static readonly DiagnosticDescriptor Sptil030GenericManagedIl2CppSubclass = new(
        id: "SPTIL030",
        title: "Generic managed subclass of Il2CppObjectBase (or concrete subclass of one) cannot be registered by ClassInjector",
        messageFormat: "{0}",
        category: "ClassInjection",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "ClassInjector.RegisterTypeInIl2Cpp rejects any managed type where Type.IsGenericType is true — including abstract generic bases and concrete subclasses inheriting a closed managed generic base — because it recursively registers managed base types; extract shared generic logic into a separate non-IL2CPP helper class (composition) or remove generic type parameters.",
        helpLinkUri: RulesDocBaseUri + "#sptil030");

    public static readonly DiagnosticDescriptor Sptil031NullValueTypeSetter = new(
        id: "SPTIL031",
        title: "Assigning null or default to an IL2CPP ValueType field, array element, or Harmony ref/out parameter",
        messageFormat: "{0}",
        category: "RuntimeFootgun",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "Instance [FieldAccessor] setters and Il2CppReferenceArray<T>[i] indexers for non-blittable Il2CppSystem.ValueType wrappers unbox via Il2CppObjectBaseToPtrNotNull / IL2CPP.StoreValue and throw NullReferenceException on null or default; in Harmony/ModulePatch handlers, assigning null or default to ref/out ValueType parameters throws in Il2CppObjectBaseToPtrNotNull (when the original runs) or silently drops write-backs in TrampolineHelpers.CopyBoxedStructTo, and assigning null or default to ref/out __result leaves a null wrapper that can throw NullReferenceException in downstream Harmony postfixes or later reads. Assign new T() instead.",
        helpLinkUri: RulesDocBaseUri + "#sptil031");

    public static readonly DiagnosticDescriptor Sptil032PlainClassImplementsIl2CppInterface = new(
        id: "SPTIL032",
        title: "Plain managed class implements IIl2CppObjectBase interface without inheriting Il2CppObjectBase",
        messageFormat: "{0}",
        category: "ClassInjection",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "Passing a plain managed class implementing a generated IL2CPP interface (derived from IIl2CppObjectBase) into native code enters IL2CPP.InterfaceToObjectBase -> BoxStruct and throws InvalidCastException; inherit Il2CppSystem.Object (or another Il2CppObjectBase class, or use [GameClass]) and register the interface with ClassInjector.",
        helpLinkUri: RulesDocBaseUri + "#sptil032");

    public static readonly DiagnosticDescriptor Sptil033ManagedLockOnIl2CppWrapper = new(
        id: "SPTIL033",
        title: "C# lock or System.Threading.Monitor on Il2CppObjectBase / IIl2CppObjectBase locks only the managed wrapper",
        messageFormat: "{0}",
        category: "Threading",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "C# lock(...) and System.Threading.Monitor synchronize on the transient CoreCLR wrapper object's syncblock, providing zero mutual exclusion against native IL2CPP threads synchronizing via Il2CppSystem.Threading.Monitor; use Il2CppSystem.Threading.Monitor for native locks or lock on a dedicated managed object.",
        helpLinkUri: RulesDocBaseUri + "#sptil033");

    public static readonly DiagnosticDescriptor Sptil034UnfilteredIl2CppConstructorLookup = new(
        id: "SPTIL034",
        title: "Unfiltered GetConstructors / GetDeclaredConstructors (.Single() / .First() / [0]) on generated IL2CPP wrapper collides with synthetic T(IntPtr)",
        messageFormat: "{0}",
        category: "Reflection",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Il2CppInterop generates a synthetic public T(IntPtr) pointer wrapper constructor on every generated Il2CppObjectBase class; unfiltered GetConstructors() or AccessTools.GetDeclaredConstructors() followed by .Single() throws InvalidOperationException and .First() / [0] selects the unpatchable IntPtr constructor.",
        helpLinkUri: RulesDocBaseUri + "#sptil034");

    public static readonly DiagnosticDescriptor Sptil035InheritedPatchReflectedType = new(
        id: "SPTIL035",
        title: "Patch target resolves an inherited non-overridden method with ReflectedType != DeclaringType",
        messageFormat: "{0}",
        category: "Patching",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "Harmony PatchProcessor.Patch() throws ArgumentException when a target MethodBase has ReflectedType != DeclaringType (such as resolving an inherited non-overridden method via a derived class); target the declaring base type directly or normalize with .GetDeclaredMember().",
        helpLinkUri: RulesDocBaseUri + "#sptil035");

    public static readonly DiagnosticDescriptor Sptil037CoroutinePrefixSkipWithoutResult = new(
        id: "SPTIL037",
        title: "Coroutine [PatchPrefix] / [HarmonyPrefix] returns false without assigning __result",
        messageFormat: "{0}",
        category: "Patching",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Skipping an Il2CppSystem.Collections.IEnumerator coroutine method by returning false from a prefix without assigning ref __result leaves the return value null, passing null to StartCoroutine; assign an empty Il2CppSystem.Collections.IEnumerator to __result before returning false.",
        helpLinkUri: RulesDocBaseUri + "#sptil037");

    public static readonly SuppressionDescriptor Sptsup01SuppressBepInEx002OnBasePlugin = new(
        id: "SPTSUP01",
        suppressedDiagnosticId: "BepInEx002",
        justification: "BepInEx 6 IL2CPP plugins inherit BepInEx.Unity.IL2CPP.BasePlugin instead of Mono BepInEx.BaseUnityPlugin.");

    public static readonly SuppressionDescriptor Sptsup02SuppressIde0051OnIl2CppCallbacks = new(
        id: "SPTSUP02",
        suppressedDiagnosticId: "IDE0051",
        justification: "SPT [PatchPrefix]/[PatchPostfix]/[PatchFinalizer]/[PatchReverse] handlers and Unity messages on Il2CppObjectBase subclasses are invoked dynamically by ModulePatch or the Unity IL2CPP runtime.");
}
