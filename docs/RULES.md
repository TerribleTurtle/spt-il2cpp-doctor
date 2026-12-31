# Diagnostic Rule Reference (`spt-il2cpp-doctor`)

Reference for all **53 diagnostic rules** (`SPTIL001`–`SPTIL035`, `SPTIL037` plus 17 compiled-DLL, API-diff, and manifest rules), **10 IDE CodeFixes**, and **2 IDE suppressors** (`SPTSUP01`–`SPTSUP02`) used for porting SPT 4.1 client mods to SPT 5.0 (`BepInXDX`, Unity 6 IL2CPP) and auditing SPT 5.0 client mods.

Every diagnostic carries a **Severity** (`Error`, `Warning`, `Info`) and a **Certainty Tier**:
- **`ConfirmedTrap`**: Deterministic compile-time, load-time, or silent in-raid IL2CPP bug. Fix these first.
- **`ApiDiffHandoff`**: SPT 4.1 type, member, or assembly moved or removed in SPT 5.0.
- **`ManualCheck`**: Dynamic reflection target or skipped optional binary check (`--spt-dir`) requiring quick verification.

CLI exit gating defaults to `--fail-on error`; pass `--fail-on warn` in CI to also fail on warnings. Note that `--certainty ConfirmedTrap` hides `ApiDiffHandoff` rules (including `MISSING_TYPE`, `MISSING_MEMBER`, and `LEGACY_FRAMEWORK`), so run an unfiltered `--fail-on error` check when gating API diffs.

> **CLI lookup:** Run `spt-il2cpp-doctor explain [RULE_ID]` for on-demand triggers and Before/After C# fixes, or `spt-il2cpp-doctor inspect <TypeOrMember> --spt-dir <dir>` to check RVA sharers, `SharedBodyGuard`, `.pdata` leaf status, and 1-hop `[InlinedInto]` callers offline.

> **Suppressing & Reporting False Positives:** Waive intentional `SPTIL###` Roslyn rules inline with `#pragma warning disable SPTIL###` (or `[SuppressMessage("SptIl2CppDoctor", "SPTIL###", Justification = "...")]`), filter noisy rules in CLI runs via `--exclude-rule <ids>`, or gate only newly introduced findings with `--baseline <prev-report.json>`. Hit a genuine false positive or unexpected crash? File a bug report at https://github.com/TerribleTurtle/spt-il2cpp-doctor/issues/new?template=bug-report.yml with the minimal snippet and rule ID.

---

## Quick Index

### IL2CPP Semantic & Patch Rules (`SPTIL001`–`SPTIL035`, `SPTIL037`)

| Rule ID | Category | Severity | Certainty | Engine | Summary |
| :--- | :--- | :--- | :--- | :--- | :--- |
| [`SPTIL001`](#sptil001) | `Lifecycle` | `Error` | `ConfirmedTrap` | Engine B | Mono `BaseUnityPlugin` cannot load under BepInEx 6 IL2CPP; inherit `BasePlugin` and override `Load()`. |
| [`SPTIL002`](#sptil002) | `Lifecycle` | `Error` | `ConfirmedTrap` | Engine B | Unity `MonoBehaviour` lifecycle methods declared on `BasePlugin` are never invoked at runtime. |
| [`SPTIL003`](#sptil003) | `Manifest` | `Warning` | `ConfirmedTrap` | Engine A + B | `[BepInDependency]` uses a bare exact-match version string or legacy `com.spt.*` / `com.aki.*` GUID (`Error` on hard official SPT deps; `Warning` on third-party/`SoftDependency`). |
| [`SPTIL004`](#sptil004) | `Patching` | `Error` | `ConfirmedTrap` | Engine A + B | Removed IL transpiler or `ILManipulator` patch attribute targets an IL2CPP method. |
| [`SPTIL005`](#sptil005) | `Patching` | `Error` | `ConfirmedTrap` | Engine A + B | Harmony triple-underscore (`___field`) injection fails on IL2CPP property-backed fields. |
| [`SPTIL006`](#sptil006) | `Patching` | `Error` | `ConfirmedTrap` | Engine A + B | Patch parameter or return type conflicts with the IL2CPP target signature (`PatchSignatureCheck` parity). |
| [`SPTIL007`](#sptil007) | `Patching` | `Error` | `ConfirmedTrap` | Engine A + B | Patch targets an unpatchable IL2CPP field accessor, synthetic `T(IntPtr)` wrapper constructor, or synthetic non-zero `[OverloadResolutionPriority]` overload. |
| [`SPTIL008`](#sptil008) | `Patching` | `Warning` | `ConfirmedTrap` | Engine A + B | Patch targets an AOT-inlined IL2CPP method whose native callers bypass detours (CLI scans auto-suppress when the same mod patches 100% of untruncated named callers with compatible handler kinds). |
| [`SPTIL009`](#sptil009) | `Patching` | `Warning` | `ConfirmedTrap` | Engine A + B | Patch targets a generic method or reference-type generic class sharing one native IL2CPP body. |
| [`SPTIL010`](#sptil010) | `ClassInjection` | `Error` | `ConfirmedTrap` | Engine B | Non-abstract managed `Il2CppObjectBase` subclass lacks `public T(IntPtr ptr) : base(ptr)` (`Warning` on parameterless direct `MonoBehaviour`/`ScriptableObject`; `Error` otherwise). |
| [`SPTIL011`](#sptil011) | `ClassInjection` | `Warning` | `ConfirmedTrap` | Engine B | Managed `Il2CppObjectBase` constructor uses `DerivedConstructorPointer<T>()` without `InvokeBaseConstructor`. |
| [`SPTIL012`](#sptil012) | `ClassInjection` | `Error` | `ConfirmedTrap` | Engine B | Injected `Il2CppObjectBase` instance member uses an unsupported IL2CPP-export signature without `[HideFromIl2Cpp]`. |
| [`SPTIL013`](#sptil013) | `TypeBoundary` | `Error` | `ConfirmedTrap` | Engine B | C# casts, `is`, `as`, or pattern match fail across IL2CPP array, boxed-value, unimplemented-interface, or unresolved-generic boundaries (`1.6.30+` resolves generated generic classes with resolvable type arguments). |
| [`SPTIL014`](#sptil014) | `RuntimeFootgun` | `Warning` | `ConfirmedTrap` | Engine B | Generic `AddDisposable<T>(T)` binds a managed delegate instead of `AddDisposable(Il2CppSystem.Action)`. |
| [`SPTIL015`](#sptil015) | `RuntimeFootgun` | `Warning` | `ConfirmedTrap` | Engine B | Non-blittable IL2CPP struct wrapper is mutated without calling `.Clone()` or directly on a temporary fresh-box receiver. |
| [`SPTIL016`](#sptil016) | `Serialization` | `Warning` | `ConfirmedTrap` | Engine B | Managed subclass of EFT native-Newtonsoft model declares plain C# field or auto-property instead of `Il2Cpp*Field`. |
| [`SPTIL017`](#sptil017) | `ClassInjection` | `Error` | `ConfirmedTrap` | Engine B | Non-abstract managed `Il2CppObjectBase` constructor (or `new Derived()` implicit constructor) chains directly to a non-`IntPtr` base constructor instead of `DerivedConstructorPointer<T>()`. |
| [`SPTIL018`](#sptil018) | `Serialization` | `Error` | `ConfirmedTrap` | Engine B | Managed JSON serializer (`System.Text.Json` / managed `Newtonsoft.Json`) targets `Il2CppObjectBase` wrappers, nested IL2CPP DTOs, or unconfigured Unity math structs / STJ `IntPtr`. |
| [`SPTIL019`](#sptil019) | `Threading` | `Warning` | `ConfirmedTrap` | Engine B | `MainThread.AttachToIl2Cpp()` scope is discarded or stored in a non-`using` local that is never disposed or returned. |
| [`SPTIL020`](#sptil020) | `ClassInjection` | `Error` | `ConfirmedTrap` | Engine B | Managed `Il2CppObjectBase` constructor allocates via `DerivedConstructorPointer<T>()` without calling `ClassInjector.DerivedConstructorBody(this)`. |
| [`SPTIL021`](#sptil021) | `Reflection` | `Warning` | `ConfirmedTrap` | Engine B | CLR field reflection (`AccessTools.*Field*` / `Type.GetField*`) misses properties generated for IL2CPP wrapper fields. |
| [`SPTIL022`](#sptil022) | `Lifecycle` | `Error` | `ConfirmedTrap` | Engine B | Legacy BepInEx 5 `Chainloader` API (`PluginInfos` / `DependencyErrors` / `ManagerObject`) does not exist under BepInEx 6 IL2CPP; use `IL2CPPChainloader.Instance`. |
| [`SPTIL023`](#sptil023) | `Threading` | `Warning` | `ConfirmedTrap` | Engine A + B | Bare `await` on `Il2CppSystem.Threading.Tasks.Task` / `ConfiguredTaskAwaitable` bypasses `MainThread.Context` and loses managed cancellation; call `.AsManaged()`. |
| [`SPTIL024`](#sptil024) | `ClassInjection` | `Warning` | `ConfirmedTrap` | Engine A + B | Explicit `RegisterTypeOptions.Interfaces` / `[Il2CppImplements]` list omits transitive base IL2CPP interface(s) such as `IEventSystemHandler`. |
| [`SPTIL025`](#sptil025) | `ClassInjection` | `Warning` | `ConfirmedTrap` | Engine B | Custom managed enum passed as a generic type argument to a generated IL2CPP generic without supported `EnumInjector.RegisterEnumInIl2Cpp` registration (`1.6.30+` exempts registered enums). |
| [`SPTIL026`](#sptil026) | `RuntimeFootgun` | `Warning` | `ConfirmedTrap` | Engine A + B | Managed `T[]` implicitly converts to a throwaway IL2CPP array on a mutating out-buffer API, leaving the managed array silently zero-filled. |
| [`SPTIL027`](#sptil027) | `RuntimeFootgun` | `Warning` | `ConfirmedTrap` | Engine A + B | `ConditionalWeakTable<TKey, TValue>` keyed on an `Il2CppObjectBase` or `IIl2CppObjectBase` wrapper silently loses entries on wrapper GC. |
| [`SPTIL028`](#sptil028) | `Reflection` | `Warning` | `ConfirmedTrap` | Engine A + B | CLR `System.*` or `T[]` type in reflection `Type[]` signature misses the IL2CPP method overload or hits a synthetic wrapper. |
| [`SPTIL029`](#sptil029) | `RuntimeFootgun` | `Warning` | `ConfirmedTrap` | Engine A + B | CLR reference equality (`==`, `!=`, or `ReferenceEquals`) on `IIl2CppObjectBase` interface operands compares transient managed proxies instead of native pointers. |
| [`SPTIL030`](#sptil030) | `ClassInjection` | `Error` | `ConfirmedTrap` | Engine A + B | Generic managed subclass of `Il2CppObjectBase` (or concrete subclass of one) cannot be registered by `ClassInjector`. |
| [`SPTIL031`](#sptil031) | `RuntimeFootgun` | `Error` | `ConfirmedTrap` | Engine A + B | Assigning `null` or `default` to an IL2CPP `ValueType` field accessor, array element, or Harmony `ref`/`out` parameter throws `NullReferenceException` or silently drops write-backs. |
| [`SPTIL032`](#sptil032) | `ClassInjection` | `Error` | `ConfirmedTrap` | Engine A + B | Plain managed class implements an `IIl2CppObjectBase` interface without inheriting `Il2CppObjectBase`. |
| [`SPTIL033`](#sptil033) | `Threading` | `Warning` | `ConfirmedTrap` | Engine A + B | `lock(...)` or `Monitor.Enter(...)` on an `Il2CppObjectBase` / `IIl2CppObjectBase` wrapper locks a transient proxy instead of native identity. |
| [`SPTIL034`](#sptil034) | `Reflection` | `Warning` | `ConfirmedTrap` | Engine A + B | Unfiltered constructor reflection on an IL2CPP wrapper includes synthetic `T(IntPtr)` constructors and throws `InvalidOperationException` on `.Single()`. |
| [`SPTIL035`](#sptil035) | `Patching` | `Error` | `ConfirmedTrap` | Engine A + B | Patch targets an inherited method through a derived type (`ReflectedType != DeclaringType`); Harmony throws `ArgumentException`. |
| [`SPTIL037`](#sptil037) | `Patching` | `Warning` | `ConfirmedTrap` | Engine A + B | Harmony prefix skips an `IEnumerator` coroutine (`return false`) without assigning `__result`, risking a `NullReferenceException` in Unity `StartCoroutine`. |

### Binary Metadata, API Diff, & Project Manifest Rules

| Rule ID | Category | Severity | Certainty | Engine | Summary |
| :--- | :--- | :--- | :--- | :--- | :--- |
| [`SHARED_NATIVE_BODY`](#shared_native_body) | `Patching` | `Warning` | `ConfirmedTrap` | Engine A | Target method shares its native COMDAT/folded RVA with other IL2CPP methods in `MethodAddressToToken.db` (`Info`/`ManualCheck` when `Win64SlotGuarded`; `Warning`/`ConfirmedTrap` otherwise). |
| [`MISSING_TARGET`](#missing_target) | `Patching` | `Error` | `ConfirmedTrap` | Engine A | Static patch target type or method could not be found in SPT 5.0 assemblies. |
| [`UNRESOLVED_DYNAMIC_TARGET`](#unresolved_dynamic_target) | `Patching` | `Info` | `ManualCheck` | Engine A | Dynamic `GetTargetMethod()` body cannot be resolved statically; verify startup registration in `LogOutput.log`. |
| [`CI_DEGRADED_MODE`](#ci_degraded_mode) | `Environment` | `Info` | `ManualCheck` | Engine A | Optional SPT 5.0 binary artifacts (`--spt-dir`, `.db`, `.pdata`) were omitted; binary-only checks were skipped. |
| [`MOVED_ASSEMBLY`](#moved_assembly) | `ApiDiff` | `Warning` | `ApiDiffHandoff` | Engine A | Referenced EFT type moved out of its original assembly into another target SPT assembly. |
| [`MISSING_TYPE`](#missing_type) | `ApiDiff` | `Error` | `ApiDiffHandoff` | Engine A | Referenced EFT or Unity type no longer exists in target SPT assemblies. |
| [`MISSING_MEMBER`](#missing_member) | `ApiDiff` | `Error` | `ApiDiffHandoff` | Engine A | Referenced method, field, or property signature no longer exists on the target SPT type. |
| [`LEGACY_FRAMEWORK`](#legacy_framework) | `ApiDiff` | `Error` | `ApiDiffHandoff` | Engine A | Assembly references legacy SPT 4.1 / BepInEx 5 Mono packages or server-only `SPTarkov.*` assemblies. |
| [`TARGET_FRAMEWORK_MISMATCH`](#target_framework_mismatch) | `Manifest` | `Error` | `ConfirmedTrap` | Engine A | Client project `<TargetFramework>` must be `net10.0` for SPT 5.0 CoreCLR 10 (`Warning` + Roslyn enabled on `net6.0`–`net9.0`; `Error` on legacy/missing TFMs). |
| [`NUGET_SOURCE_MAPPING`](#nuget_source_mapping) | `Manifest` | `Warning` | `ConfirmedTrap` | Engine A | `nuget.config` must map SPT 5.0 packages exclusively to `nuget.sp-tushonka.com` via `<packageSourceMapping>`. |
| [`SERVER_PACKAGE_TRAP`](#server_package_trap) | `Manifest` | `Error` | `ConfirmedTrap` | Engine A | Client mod references server-only `SPTushonka.*` (`Reflection`/`Common`/`DI`/`Server.*`) or `SPTarkov.*` NuGet packages instead of `SPTushonka.Modules`. |
| [`PREPATCH_VERSION_GATE`](#prepatch_version_gate) | `Manifest` | `Error` | `ConfirmedTrap` | Engine A | `SPTushonka.*` package dependency version breaches the `SPTushonka.PrePatch` `Major.Minor` startup gate. |
| [`LEGACY_SPT_GUID`](#legacy_spt_guid) | `Manifest` | `Warning` | `ConfirmedTrap` | Engine A | Legacy `com.spt.*` or `com.aki.*` plugin GUID literal must be migrated to `com.sptushonka.*`. |
| [`LEGACY_SPT_DATA_PATH`](#legacy_spt_data_path) | `Manifest` | `Warning` | `ConfirmedTrap` | Engine A | Root-level `SPT_Data` or `Aki_Data` path literal moved under `SPT_Runtime` in SPT 5.0. |
| [`INTEROP_ASSEMBLY_SHADOW`](#interop_assembly_shadow) | `Manifest` | `Error` | `ConfirmedTrap` | Engine A | Plugin package, build output, or assembly reference collides with an assembly name shipped in `BepInEx/interop/`. |
| [`DUPLICATE_PLUGIN_GUID`](#duplicate_plugin_guid) | `Manifest` | `Error` | `ConfirmedTrap` | Engine A | Two or more deployed BepInEx plugins declare the same `[BepInPlugin]` GUID (or collide with a core `sptushonka/` plugin GUID). |
| [`UNBUILT_PROJECT_ASSEMBLY`](#unbuilt_project_assembly) | `Environment` | `Info` | `ManualCheck` | Engine A | No compiled output `.dll` was found on disk for project; ran manifest, Roslyn semantic, and source-level `.db`/`.pdata` checks (compiled-IL checks skipped). |

### Roslyn IDE Diagnostic Suppressors

| Suppressor ID | Suppressed ID | Scope | Purpose |
| :--- | :--- | :--- | :--- |
| [`SPTSUP01`](#sptsup01) | `BepInEx002` | `SptIl2CppDoctor.Analyzers` | Suppresses false `BepInEx.Analyzers` warning demanding Mono `BaseUnityPlugin` on `[BepInPlugin]` classes inheriting `BepInEx.Unity.IL2CPP.BasePlugin`. |
| [`SPTSUP02`](#sptsup02) | `IDE0051` | `SptIl2CppDoctor.Analyzers` | Suppresses false unused-private-member warnings on `[PatchPrefix]`, `[PatchPostfix]`, `[PatchFinalizer]`, `[PatchReverse]`, and Unity messages on `Il2CppObjectBase` subclasses. |

---

## Coexistence with `SPTushonka.Analyzers.IL2CPP`

When `SptIl2CppDoctor.Analyzers` runs inside an IDE or `dotnet build` alongside official `SPTushonka.Analyzers.IL2CPP` (pulled transitively by `EscapeFromTushonka.GameLibs`), the MSBuild property `<SptIl2CppDoctorCoexistenceMode>` controls overlap handling:

- **`auto` (default):** Defers overlapping rules automatically when `SPTushonka.GameClasses.GameClassAttribute` is present in the compilation (emitted unconditionally by `SPTushonka.Analyzers.IL2CPP`). Empty or unknown values resolve to `auto`.
- **`full`:** Runs all 36 Roslyn rules at full fidelity even when `SPTushonka.Analyzers.IL2CPP` is installed (also used automatically by `spt-il2cpp-doctor scan` so offline CLI reports never self-defer).
- **`defer`:** Forces deferred/narrowed coexistence mode even without `SPTushonka.Analyzers.IL2CPP` detected.

| Rule ID | Doctor Severity | `auto` (detected) / `defer` | Upstream ID(s) | Upstream Severity | Retained Gap-Filling Coverage |
| :--- | :--- | :--- | :--- | :--- | :--- |
| `SPTIL001` | `Error` | Narrowed | `SPT0304` | `Warning` (CodeFix) | Keeps resolved `BepInEx.BaseUnityPlugin` / `BepInEx.Unity.Mono.BaseUnityPlugin` (skips unresolved error symbols) |
| `SPTIL004` | `Error` | Deferred | `SPT0005` | `Warning` | Handled upstream (`full` / CLI `scan` keep `Error`) |
| `SPTIL005` | `Error` | Deferred | `SPT0008` | `Warning` (CodeFix) | Handled upstream (`full` / CLI `scan` keep `Error`) |
| `SPTIL006` | `Error` | Deferred | `SPT0007` | `Warning` | Handled upstream (`full` / CLI `scan` keep `Error`) |
| `SPTIL007` | `Error` | Narrowed | `SPT0010` | `Warning` | Keeps synthetic non-zero `[OverloadResolutionPriority]` overloads (`-1` / `+1`) and synthetic `T(IntPtr)` pointer constructors |
| `SPTIL008` | `Warning` | Deferred | `SPT0001`, `SPT0002` | `Warning`, `Warning` | Handled upstream (CLI `scan` + `inspect` add `.pdata` & 1-hop callers) |
| `SPTIL009` | `Warning` | Deferred | `SPT0004` | `Hint` (`Info`) | Handled upstream (`full` / CLI `scan` keep `Warning`) |
| `SPTIL010` | `Error` | Narrowed | `SPT0301` | `Warning` (CodeFix) | Keeps unchained `public T(IntPtr)` constructors on `UnityEngine.Object` subclasses (upstream `SPT0301` checks signature existence only and `SPT0305` skips `UnityEngine.Object`); no competing lightbulb |
| `SPTIL011` | `Warning` | Narrowed | `SPT0306` | `Hint` (`Info`) | Keeps multi-constructor bypasses where another constructor calls `InvokeBaseConstructor` |
| `SPTIL013` | `Error` | Narrowed | `SPT0101`, `SPT0102` | `Warning` (CodeFix), `Warning` | Keeps generic IL2CPP interfaces, `interface -> BCL/mod-local struct`, non-interface boxes, CLR `T[]`, unbridged `System.*` interfaces |
| `SPTIL014` | `Warning` | Deferred | `SPT0106` | `Warning` | Handled upstream (`SPT0106` has no CodeFix; use `full` mode to keep `SPTIL014` + its `(Il2CppSystem.Action)` CodeFix) |
| `SPTIL016` | `Warning` | Narrowed | `SPT0302` | `Warning` (CodeFix) | Keeps non-public JSON-attributed members on `ItemTemplate` plus all 7 other EFT native-Newtonsoft bases |
| `SPTIL017` | `Error` | Narrowed | `SPT0305` | `Warning` | Keeps `new Derived()` implicit-ctor creations, `UnityEngine.Object` `: base()`, `IntPtr.Zero`/`default`, and `int` -> `nint` widening |
| `SPTIL018` | `Error` | Narrowed | `SPT0105` | `Hint` (`Info`) | Keeps managed `Newtonsoft.Json` (`JsonConvert.*`, `JObject`/`JToken`), including nested DTO graphs and cyclic generated Unity math structs; defers `System.Text.Json` calls to `SPT0105` |
| `SPTIL019` | `Warning` | Deferred | `SPT0201` | `Warning` (CodeFix) | Handled upstream; no competing `SPTIL019` lightbulb |
| `SPTIL020` | `Error` | Narrowed | `SPT0305` | `Warning` | Keeps multi-constructor bypasses and single-constructor early-return/branch flow failures where a `DerivedConstructorBody` call fools upstream `SPT0305` |
| `SPTIL021` | `Warning` | Narrowed | `SPT0008` | `Warning` (CodeFix) | Keeps `"Type:field"` colon syntax, dynamic field names, non-`typeof(...)` lookups (defers direct and single-assigned `typeof(...)` locals), `DeclaredField(Type, int)`, bulk `GetDeclaredFields`/`GetFieldNames`/`GetFields`, `TypeInfo.*`, `IReflect.*`, `RuntimeReflectionExtensions` |
| `SPTIL025` | `Warning` | Narrowed | `SPT0106` | `Warning` | Keeps base-type and interface lists on generated IL2CPP generics (always active, including nested circular enums); defers `new`, static property, and method-call overlaps to `SPT0106` |
| `SPTIL030` | `Error` | Narrowed | `SPT0401` | `Error` | Always active for non-`[GameClass]` generic managed `Il2CppObjectBase` subclasses (abstract and concrete) plus concrete subclasses inheriting closed managed generic bases; defers `[GameClass]` generics to `SPT0401` |
| `SPTIL031` | `Error` | Narrowed | `SPT0103` | `Hint` (`Info`) (CodeFix) | Defers `default` / `default(T)` assignments to `SPT0103`; stays active on `null` assignments (and its `new T()` CodeFix) where `SPT0103` does not fire |

- **Always active:** `SPTIL002`, `SPTIL003` (+ CodeFix), `SPTIL012` (+ CodeFix), `SPTIL015`, `SPTIL022` (+ CodeFix), `SPTIL023` (+ CodeFix), `SPTIL024` (+ CodeFix), `SPTIL026`, `SPTIL027`, `SPTIL028`, `SPTIL029`, `SPTIL032`, `SPTIL033`, `SPTIL034`, `SPTIL035`, `SPTIL037`, `SPTSUP01`–`SPTSUP02`, and all 53 CLI `scan` rules. CodeFixes for deferred rules emit zero competing lightbulbs because no `SPTIL*` diagnostic is raised where upstream rules fire.

> **Severity & `.editorconfig` note:** Several upstream `SPT*` diagnostics default to lower severity than their `SPTIL*` counterparts (`SPT0304`/`SPT0005`/`SPT0007`/`SPT0008`/`SPT0010`/`SPT0101`/`SPT0102`/`SPT0301`/`SPT0305` are `Warning` vs `Error`; `SPT0004`/`SPT0306`/`SPT0105`/`SPT0103` are `Hint` / `Info` vs `Warning` / `Error`; `SPT0106` and `SPT0305` also lack `SPTIL014`/`SPTIL020`'s CodeFixes), and `auto` mode still defers if you disable upstream `SPT*` rules in `.editorconfig`. To keep strict build-breaking errors or override disabled upstream rules, set `<SptIl2CppDoctorCoexistenceMode>full</SptIl2CppDoctorCoexistenceMode>` (or elevate upstream IDs with `<WarningsAsErrors>`).

---

## IL2CPP Semantic & Patch Rules (`SPTIL001`–`SPTIL035`, `SPTIL037`)

### SPTIL001
**Mono `BaseUnityPlugin` cannot load under BepInEx 6 IL2CPP**
- **Category:** `Lifecycle` · **Severity:** `Error` · **Certainty:** `ConfirmedTrap` · **Engine:** `Engine B (Roslyn)`
- **Trigger:** A class decorated with `[BepInPlugin]` inherits `BepInEx.BaseUnityPlugin` (or `BepInEx.Unity.Mono.BaseUnityPlugin`) inside a compilation referencing `BepInEx.Unity.IL2CPP`.
- **Why it breaks in SPT 5.0 IL2CPP:** BepInEx 6 IL2CPP loads plugins through `IL2CPPChainloader`, which discovers subclasses of `BepInEx.Unity.IL2CPP.BasePlugin` and invokes `public override void Load()`. Mono `BaseUnityPlugin` types cannot be instantiated by the IL2CPP chainloader and fail at startup.
- **Coexistence (`auto` / `defer`):** Skips unresolved `BaseUnityPlugin` error symbols (covered by upstream `SPT0304`), while keeping resolved `BepInEx.BaseUnityPlugin` / `BepInEx.Unity.Mono.BaseUnityPlugin` inheritance active (dual-referenced projects); `full` mode and CLI `scan` check both.

**Before (SPT 4.1 Mono):**
```csharp
[BepInPlugin("com.author.mymod", "MyMod", "1.0.0")]
public class MyPlugin : BaseUnityPlugin
{
    private void Awake()
    {
        Logger.LogInfo("Loaded");
    }
}
```

**After (SPT 5.0 IL2CPP):**
```csharp
using BepInEx;
using BepInEx.Unity.IL2CPP;

[BepInPlugin("com.author.mymod", "MyMod", "2.0.0")]
public class MyPlugin : BasePlugin
{
    public override void Load()
    {
        Log.LogInfo("Loaded");
    }
}
```

---

### SPTIL002
**Unity `MonoBehaviour` lifecycle methods are never called on `BasePlugin`**
- **Category:** `Lifecycle` · **Severity:** `Error` · **Certainty:** `ConfirmedTrap` · **Engine:** `Engine B (Roslyn)`
- **Trigger:** A subclass of `BepInEx.Unity.IL2CPP.BasePlugin` declares a 0-argument Unity message callback (`Awake`, `Start`, `Update`, `FixedUpdate`, `LateUpdate`, `OnEnable`, `OnDisable`, `OnDestroy`, or `OnGUI`), unless the method (or a virtual base-plugin method it overrides) is explicitly invoked from `BasePlugin.Load()` or from a same-assembly `MonoBehaviour` driver registered via `AddComponent<T>()` / `AddUnityComponent<T>()` (or a base class of such a driver).
- **Why it breaks in SPT 5.0 IL2CPP:** Unlike Mono `BaseUnityPlugin` (which inherited `UnityEngine.MonoBehaviour`), `BepInEx.Unity.IL2CPP.BasePlugin` inherits `System.Object`. Unity's player loop never dispatches `Awake`, `Update`, or `OnGUI` to `BasePlugin`, so hotkeys, HUD overlays, and deferred init silently never run unless explicitly forwarded.

**Before (silent no-op in SPT 5.0):**
```csharp
public class MyPlugin : BasePlugin
{
    public override void Load() => Log.LogInfo("Init");

    private void Update()
    {
        PollHotkey(); // Never called!
    }
}
```

**After (register and attach an injected `MonoBehaviour`):**
```csharp
using BepInEx.Unity.IL2CPP;
using SPTushonka.Reflection.Il2Cpp;
using UnityEngine;

public class MyPlugin : BasePlugin
{
    public override void Load()
    {
        Il2CppInjection.RegisterAll(typeof(MyPlugin).Assembly, Log);
        AddComponent<HotkeyBehaviour>();
    }
}

public sealed class HotkeyBehaviour : MonoBehaviour
{
    public HotkeyBehaviour(IntPtr ptr) : base(ptr) { }

    private void Update() => PollHotkey();
}
```

---

### SPTIL003
**`[BepInDependency]` uses bare exact-version string or legacy SPT GUID**
- **Category:** `Manifest` · **Severity:** `Warning` · **Certainty:** `ConfirmedTrap` · **Engine:** `Engine A (compiled IL2CPP DLLs) + Engine B (Roslyn)`
- **Trigger:** `[BepInDependency(guid, version)]` specifies a bare `Major.Minor.Patch` string without a BepInEx 6 npm-style SemVer range operator (`>=`, `>`, `<=`, `<`, `=`, `^`, `~`, `*`/`x`/`X`, `||`, or hyphen range; NuGet interval brackets `[` / `(` are rejected) or references a legacy official first-party SPT module GUID (`com.spt.{core,custom,singleplayer,debugging,prepatch}`, `com.aki.*` equivalents, or bare `com.spt` / `com.aki`, case-insensitive; third-party mod GUIDs starting with `com.spt.` are ignored). Hard dependencies on official `com.sptushonka.*` or legacy `com.spt.*` / `com.aki.*` module GUIDs with bare/invalid version ranges or legacy GUIDs are elevated per-instance to `Error` (since BepInEx 6 hard-blocks plugin load on minor updates like `5.0.0` vs `5.0.1`), while third-party exact pins and `SoftDependency` entries remain `Warning`. Version-only diagnostics include the dependency GUID (`for '<guid>'`) in the message across Engine A and Engine B so plugins with multiple `[BepInDependency]` attributes identify the offending entry cleanly. Compiled-DLL checks run on IL2CPP-referencing assemblies when Roslyn Engine B did not already analyze the project.
- **Why it breaks in SPT 5.0 IL2CPP:** BepInEx 5 treated `"5.0.0"` as a minimum version (`>= 5.0.0`), whereas BepInEx 6 `SemanticVersioning.Range` parses a bare `"5.0.0"` as an **exact-only** match, breaking your mod on `5.0.1` or `5.0.0-pre.*`. In addition, all first-party SPT 5.0 client plugins migrated from `com.spt.*` to `com.sptushonka.*`.
- **IDE CodeFix (`Alt+Enter` / Fix All):** Rewrites legacy official `com.spt.*` / `com.aki.*` module GUIDs to `com.sptushonka.*` and normalizes bare or 4-part version strings to explicit 3-part SemVer ranges (`>=Major.Minor.Patch`, `BatchFixer`-enabled). CLI `scan` tailors `RecommendedFix` to match whether only the GUID, only the version string, or both failed.

**Before:**
```csharp
[BepInDependency("com.spt.core", "5.0.0")]
```

**After:**
```csharp
[BepInDependency("com.sptushonka.core", ">=5.0.0")]
```

---

### SPTIL004
**IL transpilers and `ILManipulator`s cannot patch IL2CPP targets**
- **Category:** `Patching` · **Severity:** `Error` · **Certainty:** `ConfirmedTrap` · **Engine:** `Engine A + B`
- **Trigger:** A patch class or method uses `[PatchTranspiler]`, `[PatchILManipulator]`, `[HarmonyTranspiler]`, `[HarmonyILManipulator]`, or convention `Transpiler`/`ILManipulator` against an IL2CPP-backed target type. Reverse patches (`[HarmonyReversePatch]`, convention `ReversePatch`, and resolved `[PatchReverse]`) are allowed; an unresolved `[PatchReverse]` against an older `SPTushonka.Modules` build that omits `PatchReverseAttribute` still emits `SPTIL004` (`Error`) with an `"upgrade SPTushonka.Modules"` message in Engine B (`full` mode and CLI `scan`; deferred in `auto`/`defer` mode).
- **Why it breaks in SPT 5.0 IL2CPP:** EFT's game logic was AOT-compiled by Unity IL2CPP into native x64 machine code inside `GameAssembly.dll`. Interop DLL methods only contain thin `il2cpp_runtime_invoke` stubs rather than original CIL instructions, so CIL transpilers and `ILManipulator`s have no game instructions to rewrite and `SPTushonka.Reflection` removed `[PatchTranspiler]` and `[PatchILManipulator]`.

**Before:**
```csharp
[PatchTranspiler]
private static IEnumerable<CodeInstruction> PatchTranspile(IEnumerable<CodeInstruction> instructions)
{
    // Rewriting CIL opcodes that no longer exist in IL2CPP wrappers
    return instructions;
}
```

**After:**
```csharp
[PatchPrefix]
private static bool PatchPrefix(Player __instance)
{
    // Express behavior via state check / replacement in Prefix, Postfix, or Finalizer
    return true;
}
```

---

### SPTIL005
**Harmony triple-underscore (`___field`) injection fails on IL2CPP wrapper properties**
- **Category:** `Patching` · **Severity:** `Error` · **Certainty:** `ConfirmedTrap` · **Engine:** `Engine A + B`
- **Trigger:** A `[PatchPrefix]`, `[PatchPostfix]`, `[PatchFinalizer]`, or Harmony patch handler targeting an IL2CPP declaring type declares a `___fieldName` parameter — including all-digit `___0` field-by-index lookups on non-blittable IL2CPP classes (`0Harmony 2.16.1` `HarmonyManipulator.cs:1091`), while exempting valid CLR fields and field indices on blittable structs (in Engine A, fires on resolved IL2CPP declaring types even when the target method itself is `MISSING_TARGET` or `UNRESOLVED_DYNAMIC_TARGET`).
- **Why it breaks in SPT 5.0 IL2CPP:** `Il2CppInterop` exposes native C++ instance and static fields as generated C# **properties** (reading/writing raw memory at `IL2CPP.Il2CppObjectBaseToPtrNotNull(this) + offset`) rather than CLR `FieldInfo` metadata. Harmony's `___fieldName` binding searches for CLR fields and throws a patch initialization exception at startup.

**Before:**
```csharp
[PatchPostfix]
private static void Postfix(Player __instance, ref float ___health)
{
    ___health = 100f;
}
```

**After:**
```csharp
[PatchPostfix]
private static void Postfix(Player __instance)
{
    __instance.health = 100f;
}
```

---

### SPTIL006
**Patch parameter type conflicts with IL2CPP target signature**
- **Category:** `Patching` · **Severity:** `Error` · **Certainty:** `ConfirmedTrap` · **Engine:** `Engine A + B`
- **Trigger:** A patch handler's `__instance`, `__result`, `__N` positional parameter, or named target parameter uses a managed CLR type (such as `System.Collections.Generic.List<T>`, `T[]`, `System.Action`, or an incompatible wrapper) that is not assignable from the IL2CPP target method's `Il2CppSystem.*` / `Il2CppArrayBase<T>` parameter or return type (`PatchSignatureCheck` parity).
- **Why it breaks in SPT 5.0 IL2CPP:** Native-to-managed detours marshal IL2CPP pointers into `Il2CppInterop` wrapper types (`Il2CppSystem.Collections.Generic.List<T>`, `Il2CppReferenceArray<T>`, `Il2CppStructArray<T>`), never auto-converting them into managed `System.Collections.Generic.List<T>` or CLR arrays. Signature mismatches fail `PatchSignatureCheck` or throw `InvalidCastException` on detour entry.

**Before:**
```csharp
[PatchPrefix]
private static void Prefix(System.Collections.Generic.List<Item> items) { }
```

**After:**
```csharp
[PatchPrefix]
private static void Prefix(Il2CppSystem.Collections.Generic.List<Item> items) { }
```

---

### SPTIL007
**Patch targets an unpatchable IL2CPP field accessor, synthetic `T(IntPtr)` constructor, or synthetic non-zero `[OverloadResolutionPriority]` overload**
- **Category:** `Patching` · **Severity:** `Error` · **Certainty:** `ConfirmedTrap` · **Engine:** `Engine A + B`
- **Trigger:** `GetTargetMethod()` or `[HarmonyPatch]` resolves to a generated `Il2CppInterop` property getter/setter marked `[FieldAccessor]` or backed solely by `NativeFieldInfoPtr_*` / `NativeFieldOffset_*` (no `NativeMethodInfoPtr_*`), resolves to a synthetic `T(IntPtr)` wrapper constructor (`IsSyntheticPointerConstructor`), or resolves to a synthetic convenience overload on a generated wrapper marked with a non-zero `[OverloadResolutionPriority]` (such as `-1` or SPT 5.0.1's `+1` on `CompositeDisposable.AddDisposable(System.Action)`).
- **Why it breaks in SPT 5.0 IL2CPP:** Field-backed interop properties are pure managed pointer-offset helpers with no native function address in `GameAssembly.dll` to detour. Synthetic `T(IntPtr)` constructors and non-zero `[OverloadResolutionPriority]` overloads (`PassSptArgumentExtensions` / `System.Collections.IEnumerator` convenience wrappers) exist only in managed interop assemblies and are never called by native C++ game code.
- **Coexistence (`auto` / `defer`):** Skips generated IL2CPP field accessors (covered by upstream `SPT0010`) while keeping synthetic `T(IntPtr)` pointer constructor and non-zero `[OverloadResolutionPriority]` overload checks active; `full` mode and CLI `scan` check all three.

**Before:**
```csharp
protected override MethodBase GetTargetMethod() =>
    typeof(MonoBehaviour).GetMethod(
        nameof(MonoBehaviour.StartCoroutine),
        new[] { typeof(System.Collections.IEnumerator) })!;
```

**After:**
```csharp
protected override MethodBase GetTargetMethod() =>
    typeof(MonoBehaviour).GetMethod(
        nameof(MonoBehaviour.StartCoroutine),
        new[] { typeof(Il2CppSystem.Collections.IEnumerator) })!;
```

---

### SPTIL008
**Patch targets an AOT-inlined IL2CPP method whose native callers bypass detours**
- **Category:** `Patching` · **Severity:** `Warning` · **Certainty:** `ConfirmedTrap` · **Engine:** `Engine A + B`
- **Trigger:** `GetTargetMethod()` or `[HarmonyPatch]` resolves to an IL2CPP method carrying `[InlinedInto]` (`Count > 0` or `DirectCalls == 0`) or a zero-caller leaf method with no `GameAssembly.dll` `.pdata` runtime-function entry. When `DirectCalls == 0` on a Unity message callback (such as `Awake` / `Update`) or a `virtual`/`override` method, the diagnostic notes that Unity message or virtual/interface dispatch may still invoke the standalone body. In CLI scans (`PatchSafetyAnalyzer`), `[InlinedInto]` diagnostics include the resolved native `(RVA 0x...)` when `MethodAddressToToken.db` is loaded (disambiguating overloaded targets without changing `v1` JSON or `--baseline` keys), and `SPTIL008` is automatically suppressed across `PatchSafetyAnalyzer` and `RoslynPatchDiscovery` when `inlined.Count == callers.Count` (untruncated), every named caller resolves unambiguously to a single overload (no `sub_*` or ambiguous entries), and the same mod assembly/project already applies a compatible non-reverse patch handler (`Prefix`, `Postfix`, or `Finalizer`; 0-handler units ignored) to 100% of those callers—specifically, a `Postfix`/`Finalizer`-only caller never suppresses a `Prefix` callee, and a `Postfix`-only caller never suppresses a `Finalizer` callee (without requiring `bool` caller returns, so `void` `Prefix` callers mutating `ref` flags remain eligible).
- **Why it breaks in SPT 5.0 IL2CPP:** During C++ AOT compilation, MSVC inlined small getters and helpers (such as `AbstractGame.get_InRaid` or `Succeed = true` wrappers) directly into their C++ callers. Hooking the standalone function entry point succeeds without throwing an exception, yet inlined native call sites execute their embedded copy and bypass your patch in raid. `SP-Tushonka/Il2CppInterop` (`BepInXDX`) warns about this at runtime when the detour applies; `SPTIL008` reads the same `[InlinedInto]` metadata and `.pdata` table offline so you catch it before launching the game, and `spt-il2cpp-doctor inspect <Type.Method> --spt-dir <dir>` resolves 1-hop inlining callers and `ForwardsTo` patchability (flagging callers that are themselves transitively inlined or shared-RVA; for inlined constructors with zero direct native calls, postfix the caller and inspect `__result`). (Global `UnityEngine.*` and `System.*` `ForwardsTo` thunks are automatically filtered out of fix hints so you never hook engine-wide primitives.)

**Before:**
```csharp
protected override MethodBase GetTargetMethod() =>
    AccessTools.PropertyGetter(typeof(AbstractGame), nameof(AbstractGame.InRaid));
```

**After:**
```csharp
// Patch a verified [Patchable] 1-hop EFT caller reported by SPTIL008 / `inspect`
protected override MethodBase GetTargetMethod() =>
    AccessTools.PropertyGetter(typeof(Skill), nameof(Skill.IsInRaid));
```

---

### SPTIL009
**Patch targets a generic method or reference-type generic IL2CPP class sharing one native body**
- **Category:** `Patching` · **Severity:** `Warning` · **Certainty:** `ConfirmedTrap` · **Engine:** `Engine A + B`
- **Trigger:** `GetTargetMethod()` or `[HarmonyPatch]` targets a generic method (`IsGenericMethod`, including closed `MakeGenericMethod(...)` instantiations) or an instance/static method on a generic IL2CPP type instantiated with reference-type arguments.
- **Why it breaks in SPT 5.0 IL2CPP:** IL2CPP generic sharing compiles one shared C++ function body (`__Canon`) for all reference-type instantiations (`PoolManager.CreateFromPool<Player>`, `PoolManager.CreateFromPool<LootItem>`, `BaseLocalGame<TPlayerOwner>`), and native callers can also execute unreachable compiled generic copies or COMDAT-folded enum/value-type bodies (`SHARED_NATIVE_BODY`). Placing a native detour on one closed instantiation intercepts **every** reference-type call across the game. For methods on reference-type generic classes, `Il2CppDetourMethodPatcher` calls `Il2CppObjectPool.Get<T>` on `Original.DeclaringType` **before** patch handlers run, poisoning the object pool cache with the wrong closed generic wrapper type for sibling instantiations—so guarding `__instance` or typing `__instance` as `Il2CppObjectBase` with `.TryCast<T>()` does **not** prevent cache poisoning. Instead, patch a non-generic subclass or caller, or attach a helper `MonoBehaviour` component for Unity callbacks on generic screens/behaviours (such as `ItemObserveScreen<,>.Update`).
- **Source suppression (`scan` parity):** Suppressing `SPTIL009` with `#pragma warning disable SPTIL009` or `[SuppressMessage]` in C# source is honored by both IDE builds and CLI `scan` (text and Markdown reports print an auditable `Suppressed in source` count; raw compiled-DLL-only scans stay strict). A waiver is safe **only when no sibling reference-type instantiation reaches the shared native body**—runtime `__instance` or `ObjectClass` checks inside a handler run too late to stop `Il2CppObjectPool` cache poisoning.

**Before:**
```csharp
protected override MethodBase GetTargetMethod() =>
    typeof(PoolManager)
        .GetMethod(nameof(PoolManager.CreateFromPool))!
        .MakeGenericMethod(typeof(Player));
```

**After:**
```csharp
// Detour a non-generic caller or non-generic inner method instead
protected override MethodBase GetTargetMethod() =>
    AccessTools.Method(typeof(LocalGame), nameof(LocalGame.SpawnPlayer));
```

---

### SPTIL010
**Non-abstract managed `Il2CppObjectBase` subclass lacks `public (IntPtr)` constructor chaining to `base(ptr)`**
- **Category:** `ClassInjection` · **Severity:** `Error` · **Certainty:** `ConfirmedTrap` · **Engine:** `Engine B (Roslyn)`
- **Trigger:** A non-abstract managed class inherits `Il2CppObjectBase` (directly or indirectly, such as `MonoBehaviour`, `ScriptableObject`, or an EFT class) without declaring `public T(IntPtr ptr) : base(ptr)`. Classes decorated with `[SPTushonka.GameClasses.GameClass]` are skipped because `SPTushonka.Analyzers.IL2CPP` generates their `(IntPtr)` constructor, and manual subclasses chaining `: base(ptr)` to a `[GameClass]` base are recognized in both IDE and offline CLI scans. Direct `UnityEngine.MonoBehaviour` / `ScriptableObject` subclasses with no explicit constructors (implicit parameterless constructor only) are downgraded per-instance to `Warning` (matching upstream `SPT0301` — `CreateEmptyCtor` / `InitializerStore<T>` keeps them running, though `MonoBehaviour..ctor()` still allocates and discards a throwaway native object), while EFT game subclasses (e.g., `EFT.Player`), explicit-constructor classes, and unchained `(IntPtr)` constructors stay `Error`.
- **Why it breaks in SPT 5.0 IL2CPP:** In `Il2CppInterop 1.6.30`, `ClassInjector.IsTypeSupported` returns `false` for any `Il2CppObjectBase` subclass lacking a `public T(IntPtr)` constructor (silently dropping injected methods using that type), while `ClassInjector.CreateEmptyCtor` and `Il2CppObjectBase.InitializerStore<T>.Create()` fall back to `RuntimeHelpers.GetUninitializedObject` plus the parameterless `.ctor()`—skipping C# field initializers on parameterized subclasses or double-invoking/leaking native base construction on `MonoBehaviour`. An unchained `public T(IntPtr) : base(DerivedConstructorPointer<T>())` discards the native pointer handed in by Unity or `Il2CppObjectPool.Get<T>(IntPtr)`.
- **Coexistence (`auto` / `defer`):** Defers missing `(IntPtr)` constructors to upstream `SPT0301`, while keeping unchained `public T(IntPtr)` constructors on `UnityEngine.Object` subclasses active (upstream `SPT0301` checks signature existence only and `SPT0305` skips `UnityEngine.Object`); `full` mode and CLI `scan` check all cases.
- **IDE CodeFix (`Alt+Enter` / Fix All):** Inserts `public T(IntPtr ptr) : base(ptr) { }` (or promotes an existing non-public/unchained `(IntPtr)` constructor in place across partial declarations, including C# 14 `partial` constructors where accessibility is synced across both parts and `: base(ptr)` is only placed on the implementing declaration; `BatchFixer`-enabled).

**Before:**
```csharp
public sealed class CustomHud : MonoBehaviour
{
    private void Update() { }
}
```

**After:**
```csharp
public sealed class CustomHud : MonoBehaviour
{
    public CustomHud(IntPtr ptr) : base(ptr) { }

    private void Update() { }
}
```

---

### SPTIL011
**Managed `Il2CppObjectBase` constructor allocates via `DerivedConstructorPointer<T>()` without calling `ClassInjector.InvokeBaseConstructor`**
- **Category:** `ClassInjection` · **Severity:** `Warning` · **Certainty:** `ConfirmedTrap` · **Engine:** `Engine B (Roslyn)`
- **Trigger:** A managed `Il2CppObjectBase` subclass constructor chains to `: base(ClassInjector.DerivedConstructorPointer<T>())` on a native base hierarchy that declares instance constructors (excluding `[SPTushonka.GameClasses.GameClass]` types and Unity `Object`/`Component`/`Behaviour`/`MonoBehaviour`/`ScriptableObject`, which Unity constructs natively via `AddComponent` / `CreateInstance`), without calling `ClassInjector.InvokeBaseConstructor(...)`.
- **Why it breaks in SPT 5.0 IL2CPP:** `ClassInjector.DerivedConstructorPointer<T>()` allocates zeroed native object memory (`il2cpp_object_new`) without executing any native C++ base constructor. Internal native collections, default field values, and state machines initialized by the EFT base `.ctor` stay null (`IntPtr.Zero`), causing `AccessViolationException` or `NullReferenceException` when EFT reads the object. For new SPT 5.0 subclasses, prefer `[GameClass]` (with C# 14 `partial` constructors for parameterized game bases) to generate native constructor wiring automatically.
- **Coexistence (`auto` / `defer`):** Skips single-constructor or all-missing classes (covered by upstream `SPT0306`), while keeping multi-constructor bypasses active when another constructor on the same type already calls `InvokeBaseConstructor`; `full` mode and CLI `scan` check every constructor.

**Before:**
```csharp
public CustomError() : base(ClassInjector.DerivedConstructorPointer<CustomError>())
{
    ClassInjector.DerivedConstructorBody(this);
}
```

**After:**
```csharp
public CustomError() : base(ClassInjector.DerivedConstructorPointer<CustomError>())
{
    ClassInjector.DerivedConstructorBody(this);
    ClassInjector.InvokeBaseConstructor<InventoryError>(this);
}
```

---

### SPTIL012
**Injected `Il2CppObjectBase` instance member uses unsupported IL2CPP-export signature without `[HideFromIl2Cpp]`**
- **Category:** `ClassInjection` · **Severity:** `Error` · **Certainty:** `ConfirmedTrap` · **Engine:** `Engine B (Roslyn)`
- **Trigger:** An instance method, property, or event on a non-abstract managed `Il2CppObjectBase` subclass (including `[SPTushonka.GameClasses.GameClass]` types with C# 14 `partial` constructors) lacks `[HideFromIl2Cpp]` and either:
  1. Passes runtime `ClassInjector.IsTypeSupported` yet cannot be exported cleanly (virtual/abstract/override generic methods, generic methods with constructed-`T` IL2CPP parameters/returns such as `Il2CppSystem.Collections.Generic.List<T>`, `ref` returns, or closed generic managed `Il2CppObjectBase` parameters — exporting a `0x0` `MethodPointer` or crashing `ConvertMethodInfo`; non-virtual generic helpers using only bare `T` are handled cleanly by `ClassInjector` and are not flagged), or
  2. Targets a native IL2CPP virtual/interface slot or Unity callback slot (`Update`, `Awake`, explicit IL2CPP interface implementation, etc., matching Unity's expected callback parameter arity) with non-IL2CPP types (`Task`, `Span<T>`, `List<T>`, `Dictionary<K,V>`, managed delegates, `string[]`, or non-IL2CPP structs from current or external managed helper assemblies). Ordinary non-generic managed-only methods outside IL2CPP/Unity slots (including managed overloads whose parameter count does not match Unity's callback arity) are silently skipped by `ClassInjector` and do not trigger `SPTIL012`. Types decorated with `[GameClass]` satisfy the `public (IntPtr)` constructor check when referenced as exported parameter or return types.
- **Why it breaks in SPT 5.0 IL2CPP:** During `ClassInjector.RegisterTypeInIl2Cpp<T>()`, `Il2CppInterop` attempts to synthesize native-to-managed function-pointer trampolines for virtual/constructed-`T` generic methods, by-ref returns, and IL2CPP/Unity slot overrides not marked `[HideFromIl2Cpp]`, resulting in `0x0` trampolines, startup registration crashes, or silently unbound Unity/virtual callbacks.
- **IDE CodeFix (`Alt+Enter` / Fix All):** Decorates the unsupported instance method, property, or event with `[HideFromIl2Cpp]` (`BatchFixer`-enabled).

**Before:**
```csharp
public sealed class CustomHud : MonoBehaviour
{
    public CustomHud(IntPtr ptr) : base(ptr) { }

    public void AddMarkers<T>(Il2CppSystem.Collections.Generic.List<T> items) => _ = items;
}
```

**After:**
```csharp
using Il2CppInterop.Runtime.Attributes;

public sealed class CustomHud : MonoBehaviour
{
    public CustomHud(IntPtr ptr) : base(ptr) { }

    [HideFromIl2Cpp]
    public void AddMarkers<T>(Il2CppSystem.Collections.Generic.List<T> items) => _ = items;
}
```

---

### SPTIL013
**C# casts, `is`, `as`, or pattern match fail across IL2CPP generic, array, boxed-value, or unimplemented-interface boundaries**
- **Category:** `TypeBoundary` · **Severity:** `Error` · **Certainty:** `ConfirmedTrap` · **Engine:** `Engine B (Roslyn)`
- **Trigger:** Managed C# explicit casts `(T)x` (excluding user-defined `op_Explicit` boxing operators), `is`, `as`, or `switch` / pattern matching test an `Il2CppObjectBase` reference wrapper or `IIl2CppObjectBase` interface (excluding plain CLR value-type `struct` sources in `Il2CppInterop` `1.6.22+` that declare `IIl2CppObjectBase` interfaces, such as `UnityEngine.Vector3`) against:
  1. A closed generic IL2CPP interface (`Il2CppSystem.Collections.Generic.IEnumerable<Item>`), a generic IL2CPP class with a non-generated/custom type argument (`List<MyInjectedComponent>`, `List<MyCustomEnum>`), or—on `Il2CppInterop.Runtime <= 1.6.29`—any closed generic IL2CPP class (`Il2CppSystem.Collections.Generic.List<Item>`). On `Il2CppInterop.Runtime 1.6.30+`, `Il2CppWrapperTypes.FindInstantiation` materializes generated generic IL2CPP classes whose type arguments are primitives, `string`, generated IL2CPP wrappers, 1D `Il2Cpp*Array`s, or nested resolvable generics, so `obj is Il2CppSystem.Collections.Generic.List<Item>` is exempted (while interface -> unimplemented generic class checks still apply),
  2. An `Il2CppArrayBase<T>` wrapper (`Il2CppReferenceArray<T>`, `Il2CppStructArray<T>`, `Il2CppStringArray`) or managed CLR array `T[]`,
  3. A CLR primitive, enum, struct, or `Il2CppSystem.ValueType` box (`obj is int`, `(int)(object)obj`, `iface is NoContainerResizeResult`), or
  4. An IL2CPP interface not statically declared on the compile-time source wrapper type (where `PassSptUnsealClasses` suppressed `CS8121`), or a managed interface not implemented by any managed `Il2CppObjectBase` subclass in the compilation or its referenced mod assemblies.
- **Why it breaks in SPT 5.0 IL2CPP:** `Il2CppObjectPool` falls back to the static wrapper type `T` for native arrays, boxed value types, generic IL2CPP interfaces, and generics with non-generated type arguments (plus all inflated generic classes on `Il2CppInterop.Runtime <= 1.6.29`), and C# casts/`is`/`as` inspect only the managed CLR wrapper object rather than `il2cpp_class_is_assignable_from` on the native `Il2CppClass*`. As a result, `is`/`as` silently evaluate to `false` / `null` and explicit `(T)x` casts throw `InvalidCastException` at runtime even when the native object matches.
- **Coexistence (`auto` / `defer`):** Skips generic IL2CPP *classes* and `Il2CppArrayBase` wrappers (covered by upstream `SPT0101`) plus `IIl2CppObjectBase`-interface -> external IL2CPP-generated `struct`/`enum` casts (covered by upstream `SPT0102`), while keeping generic IL2CPP *interfaces* (`Il2CppSystem.Collections.Generic.IList<T>`, `IEnumerable<T>`), `interface -> BCL/mod-local struct`, non-interface boxed value-type casts, managed CLR `T[]` casts, and unimplemented/unbridged `System.*` interface checks active; `full` mode and CLI `scan` check all cases (respecting `Il2CppInterop.Runtime 1.6.30+` generic class resolution).

**Before:**
```csharp
if (il2cppObj is Il2CppReferenceArray<Item> items)
{
    Process(items); // Silently skipped at runtime!
}
```

**After:**
```csharp
if (il2cppObj.TryCast<Il2CppReferenceArray<Item>>() is { } items)
{
    Process(items);
}
// For boxed value types (int, float, Vector3, etc.), use il2cppObj.Unbox<int>().
```

---

### SPTIL014
**Generic `AddDisposable<T>(T)` binds managed delegate instead of `Il2CppSystem.Action` overload**
- **Category:** `RuntimeFootgun` · **Severity:** `Warning` · **Certainty:** `ConfirmedTrap` · **Engine:** `Engine B (Roslyn)`
- **Trigger:** An invocation of unconstrained generic `AddDisposable<T>(T)` on `CompositeDisposable`, `UIInputNode`, or an EFT UI class binds `T` to a managed delegate (`System.Action` or natural-type C# lambda `() => ...`).
- **Why it breaks in SPT 5.0 IL2CPP:** In SPT 4.1 Mono, `T` had `where T : IDisposable`, so `UI.AddDisposable(() => Cleanup())` bound `AddDisposable(Action)`. In generated IL2CPP interop assemblies, `AddDisposable<T>(T)` has no generic constraint and outranks synthetic `[OverloadResolutionPriority(-1)]` `System.Action` overloads in C# 13 overload resolution (SPT 5.0.1 / `Il2CppInterop 1.6.30+` raised `CompositeDisposable.AddDisposable(System.Action)` to `[OverloadResolutionPriority(1)]`, while earlier interop builds and other unconstrained generic `AddDisposable<T>(T)` calls still bind `T`). At runtime, `CompositeDisposable` tries `TryCast<Il2CppSystem.IDisposable>()` on your `System.Action`, silently drops the callback, and leaks event subscriptions across raid transitions.
- **IDE CodeFix (`Alt+Enter` / Fix All):** Casts or wraps the delegate argument to `(Il2CppSystem.Action)` and strips explicit `AddDisposable<...>` generic type arguments when the return value is unused (`BatchFixer`-enabled).
- **Coexistence (`auto` / `defer`):** Deferred to upstream `SPT0106` (which covers managed delegates passed to generic IL2CPP methods without duplicating the squiggle; `SPT0106` has no CodeFix, so set `<SptIl2CppDoctorCoexistenceMode>full</SptIl2CppDoctorCoexistenceMode>` if you want `SPTIL014` and its `Alt+Enter` CodeFix active in IDE). Offline CLI `scan` always checks `SPTIL014`.

**Before:**
```csharp
UI.AddDisposable(() => Unsubscribe());
```

**After:**
```csharp
UI.AddDisposable((Il2CppSystem.Action)(() => Unsubscribe()));
```

---

### SPTIL015
**Non-blittable IL2CPP struct wrapper is mutated without calling `.Clone()` or directly on a temporary fresh-box receiver**
- **Category:** `RuntimeFootgun` · **Severity:** `Warning` · **Certainty:** `ConfirmedTrap` · **Engine:** `Engine B (Roslyn)`
- **Trigger:**
  1. A non-blittable IL2CPP struct wrapper (`Il2CppSystem.ValueType` subclass, such as `EFT.MongoID` or a struct containing `string` / reference fields) is copied by reference (`var copy = src;`) and mutated in place without calling `.Clone()`.
  2. A member of a non-blittable `Il2CppSystem.ValueType` wrapper is written directly on a fresh-boxing IL2CPP indexer, property, or method receiver (such as `states[i].IsActive = true`, `ctrl.ActiveState.Mode += 1`, or `ctrl.GetState().IsActive = false`) without copying to a local variable and writing it back.
  - **Excluded safe patterns:**
    1. `Il2CppSystem.Nullable<T>`, `Il2CppSystem.Enum`, and shared native buffer handles (`Unity.Collections.NativeArray<T>`, `Unity.Collections.NativeSlice<T>`, `Il2CppSystem.ArraySegment<T>`, `Il2CppSystem.Span<T>`, `Il2CppSystem.ReadOnlySpan<T>`, `Il2CppSystem.Memory<T>`, `Il2CppSystem.ReadOnlyMemory<T>`) that view shared unmanaged/array buffers by design.
    2. Fresh boxes copied into a local variable from native IL2CPP wrapper properties or `Il2CppReferenceArray<T>` indexers (`var state = states[i]; state.IsActive = true; states[i] = state;`), plain managed CLR arrays (`T[]`) or managed `List<T>` / helper properties, and mutations on reference-type fields accessed through a struct (`states[i].Owner.Health = 100f`).
    3. Strict same-block straight-line `CS1612` copy-mutate-writeback on properties, indexers, array slots, or fields (`var x = holder.Prop; x._counter = 1; holder.Prop = x;` or `var x = list[i]; x._counter++; list[i] = x;`) when there is **no** pre-existing live alias observing the slot, **no** early exit (`return`, `throw`, outer `break`/`continue`), **no** intervening read of the source slot, **no** receiver escape or index mutation before write-back, and **no** mutation of `x` after write-back.
- **Why it breaks in SPT 5.0 IL2CPP:** C# cannot represent structs containing managed/IL2CPP reference pointers as unmanaged blittable value types, so `Il2CppInterop` emits them as C# **classes** inheriting `Il2CppSystem.ValueType` backed by a boxed native heap allocation (check `isNonBlittableValueTypeBox` via `spt-il2cpp-doctor inspect <Type> --spt-dir <dir>`). Plain variable assignment (`var nextId = baseId;`) copies the wrapper reference rather than the struct bytes (silently mutating `baseId`), while IL2CPP indexers (`Il2CppReferenceArray<T>.this[int]`), properties, and methods allocate a fresh temporary box via `il2cpp_value_box` — because C# sees a class rather than a struct, `CS1612` never fires and direct writes like `states[i].IsActive = true` silently modify and discard the throwaway box.

**Before:**
```csharp
var nextId = baseMongoId;
nextId._counter++; // Corrupts baseMongoId in place!

// Or direct write on a fresh-box IL2CPP indexer (silently discarded!):
states[i].IsActive = true;
```

**After:**
```csharp
var nextId = baseMongoId.Clone();
nextId._counter++;

// Copy to a local, mutate, and write back:
var state = states[i];
state.IsActive = true;
states[i] = state;
```

---

### SPTIL016
**Managed subclass of EFT native-Newtonsoft model declares plain C# field or auto-property instead of `Il2Cpp*Field`**
- **Category:** `Serialization` · **Severity:** `Warning` · **Certainty:** `ConfirmedTrap` · **Engine:** `Engine B (Roslyn)`
- **Trigger:** A managed subclass of an EFT model serialized by EFT's native IL2CPP `Newtonsoft.Json` pipeline (`BaseInventoryCommand`, `CommandWithOwner`, `EFT.Quests.Condition`, `ItemTemplate`, `EFT.Hideout.Requirement`, `DialogAction`, `DialogCondition`, `BackendDialogNodeConditionData`) declares an exported plain C# field or auto-property (unless marked `[NonSerialized]`, `[JsonIgnore]`, or `[HideFromIl2Cpp]`, or declared `private` without JSON attributes).
- **Why it breaks in SPT 5.0 IL2CPP:** EFT's client-server inventory commands, quest conditions, and hideout requirements are serialized by the native C++ `Newtonsoft.Json` compiled inside `GameAssembly.dll`. That serializer reflects over the native `Il2CppClass` field table and cannot see managed CoreCLR fields or auto-properties unless they are registered via `ClassInjector` `Il2CppStringField`, `Il2CppValueField<T>`, or `Il2CppReferenceField<T>`. Plain C# fields serialize as empty `{}` payloads without throwing an exception.
- **Note (`Il2CppInterop 1.6.23+` & `[GameClass]`):** On SPT 5.0, prefer `[GameClass]` + `[GameField]` (`SPTushonka.GameClasses`, which generates `Il2Cpp*Field` backing fields and constructors automatically); when writing manual `Il2Cpp*Field` declarations, attach `[Il2CppAttribute<T>]` only on `Il2Cpp*Field` fields because plain C# fields are skipped by `ClassInjector` attribute reflection.
- **Coexistence (`auto` / `defer`):** Skips *public* fields/auto-properties on `EFT.InventoryLogic.ItemTemplate` subclasses (covered by upstream `SPT0302`) while keeping non-public JSON-attributed members (`[JsonProperty]`, `[JsonPropertyName]`, `[SerializeField]`, etc.) on `ItemTemplate` and all exported members on the remaining 7 EFT native-Newtonsoft model hierarchies (`BaseInventoryCommand`, `CommandWithOwner`, `Condition`, `Requirement`, `DialogAction`, `DialogCondition`, `BackendDialogNodeConditionData`) active; `full` mode and CLI `scan` check all 8 bases.

**Before:**
```csharp
public sealed class SendItemsPayload : CommandWithOwner
{
    public SendItemsPayload(IntPtr ptr) : base(ptr) { }

    public string Action = "SendToPlayer"; // Silently omitted from JSON!
}
```

**After:**
```csharp
using Il2CppInterop.Runtime.Injection;
using Il2CppInterop.Runtime.InteropTypes.Fields;

public sealed class SendItemsPayload : CommandWithOwner
{
    public Il2CppStringField Action = null!;

    public SendItemsPayload(IntPtr ptr) : base(ptr) { }

    public SendItemsPayload() : base(ClassInjector.DerivedConstructorPointer<SendItemsPayload>())
    {
        ClassInjector.DerivedConstructorBody(this);
        ClassInjector.InvokeBaseConstructor<CommandWithOwner>(this);
        Action.Set("SendToPlayer");
    }
}
```

---

### SPTIL017
**Non-abstract managed `Il2CppObjectBase` constructor chains directly to non-`IntPtr` base constructor instead of `ClassInjector.DerivedConstructorPointer<T>()`**
- **Category:** `ClassInjection` · **Severity:** `Error` · **Certainty:** `ConfirmedTrap` · **Engine:** `Engine B (Roslyn)`
- **Trigger:** A constructor on a non-abstract managed `Il2CppObjectBase` subclass (excluding `[SPTushonka.GameClasses.GameClass]` types) chains directly to a generated parameterless or parameterized non-`IntPtr` IL2CPP base constructor (`: base()` or `: base(arg)`), passes `IntPtr.Zero` / `default` to `: base(...)`, or instantiates a non-abstract managed `Il2CppObjectBase` subclass via `new Derived()` invoking its compiler-synthesized implicit parameterless constructor (`: base()`), instead of `ClassInjector.DerivedConstructorPointer<T>()`.
- **Why it breaks in SPT 5.0 IL2CPP:** Generated non-`IntPtr` IL2CPP constructors allocate `il2cpp_object_new(BaseType.NativeClassPtr)`, creating a native object typed as the **base** C++ class without `InjectedClassData` `GCHandle` storage, `Il2Cpp*Field` offsets, or virtual method overrides for your derived managed class. Any virtual call from native code dispatches to the base class and any `Il2Cpp*Field` access reads out-of-bounds memory. For new SPT 5.0 subclasses, prefer `[GameClass]` (with C# 14 `partial` constructors for parameterized game bases) to generate native allocation and constructor chaining automatically.
- **Coexistence (`auto` / `defer`):** Skips explicit non-`IntPtr` base constructor declarations only on non-`UnityEngine.Object` subclasses (covered by upstream `SPT0305`), while keeping `new Derived()` implicit-constructor object creations, `UnityEngine.Object` `: base()`, `IntPtr.Zero`/`default`, and implicit `int` -> `nint` widening checks active across all subclasses; `full` mode and CLI `scan` check all cases.

**Before:**
```csharp
public sealed class CustomHealthController : BotHealthController
{
    public CustomHealthController(IntPtr ptr) : base(ptr) { }

    public CustomHealthController() : base() { } // Allocates BaseType.NativeClassPtr!
}
```

**After:**
```csharp
using Il2CppInterop.Runtime.Injection;

public sealed class CustomHealthController : BotHealthController
{
    public CustomHealthController(IntPtr ptr) : base(ptr) { }

    public CustomHealthController()
        : base(ClassInjector.DerivedConstructorPointer<CustomHealthController>())
    {
        ClassInjector.DerivedConstructorBody(this);
        ClassInjector.InvokeBaseConstructor<BotHealthController>(this);
    }
}
```

---

### SPTIL018
**Managed JSON serializer cannot serialize or deserialize `Il2CppObjectBase` wrappers directly**
- **Category:** `Serialization` · **Severity:** `Error` · **Certainty:** `ConfirmedTrap` · **Engine:** `Engine B (Roslyn)`
- **Trigger:** An invocation of `System.Text.Json.JsonSerializer` (`Serialize*`, `Deserialize*`) or **managed** NuGet `Newtonsoft.Json` (`JsonConvert.SerializeObject`, `DeserializeObject`, `PopulateObject`, `JObject.FromObject`, `JToken.FromObject`, `JToken.ToObject`) targets an `Il2CppObjectBase` reference wrapper, an `IIl2CppObjectBase` interface, a managed DTO whose serialized fields/properties recursively (bounded depth 4, respecting unconditional `[JsonIgnore]` / `[JsonIgnore(Condition = JsonIgnoreCondition.Always)]` and `[JsonConverter]`; conditional `WhenWritingNull` / `WhenWritingDefault` still serialize non-null values) contain one, an unconfigured generated IL2CPP Unity math struct (`UnityEngine.Vector2/3/4`, `Quaternion`, `Color`, `Color32`, `Rect`, `Bounds`, `Matrix4x4`), or `System.IntPtr` / `System.UIntPtr` (in `System.Text.Json`) without explicit custom `JsonSerializerOptions`, `JsonTypeInfo`, `JsonSerializerContext`, `JsonSerializerSettings`, `JsonConverter`, `JsonSerializer`, or a type-level `[JsonConverter]` attribute.
  - **Excluded safe patterns:** EFT's native IL2CPP `Newtonsoft.Json` interop (`BepInEx/interop/Newtonsoft.Json.dll`, where `JsonConvert` inherits `Il2CppSystem.Object`), `Il2CppNewtonsoft.Json.*`, EFT's `JsonExtensions`, custom mod wrappers in other namespaces, plain managed DTOs with no IL2CPP fields/properties, non-IL2CPP blittable CLR structs, and calls passing explicit non-null serializer options/settings/converters (such as `FikaJson.Options`).
- **Why it breaks in SPT 5.0 IL2CPP:** `Il2CppObjectBase` exposes `IntPtr Pointer` and `IntPtr ObjectClass` properties. On .NET 10, `System.Text.Json.JsonSerializer` throws `NotSupportedException` when encountering `IntPtr`, while managed `Newtonsoft.Json` reflects over CLR wrapper properties, serializes raw pointer fields, or fails during deserialization with `NullReferenceException` / `MissingMethodException`. Generated IL2CPP Unity math structs serialize self-referential properties (`normalized` / `magnitude`) or omit native fields without a converter.
- **Coexistence (`auto` / `defer`):** Skips `System.Text.Json.JsonSerializer` calls (covered by upstream `SPT0105`, including DTO walks and generated Unity math structs) while keeping managed `Newtonsoft.Json` (`JsonConvert.*`, `JObject`/`JToken.FromObject`/`ToObject`, including nested managed DTO graphs and cyclic Unity math structs) active; `full` mode and CLI `scan` check both serializers.

**Before:**
```csharp
using System.Text.Json;

var json = JsonSerializer.Serialize(raidSettings); // Throws NotSupportedException on IntPtr Pointer!
```

**After:**
```csharp
using EFT;

// Use EFT's native IL2CPP serializer, a plain managed DTO, or custom JsonSerializerOptions with a converter
var json = JsonExtensions.ToJson(raidSettings);
```

---

### SPTIL019
**`MainThread.AttachToIl2Cpp()` scope is discarded or never disposed**
- **Category:** `Threading` · **Severity:** `Warning` · **Certainty:** `ConfirmedTrap` · **Engine:** `Engine B (Roslyn)`
- **Trigger:** A call to `SPTushonka.Reflection.Il2Cpp.MainThread.AttachToIl2Cpp()` is discarded as a bare expression statement, void lambda body, or `_ = ...` discard, or assigned to a non-`using` local variable that is neither disposed (`.Dispose()`, `?.Dispose()`, `using (scope)`) nor returned/transferred to another owner.
- **Why it breaks in SPT 5.0 IL2CPP:** `MainThread.AttachToIl2Cpp()` returns a `readonly struct Il2CppThreadScope : IDisposable` that calls `IL2CPP.il2cpp_thread_detach(...)` on `Dispose()`. During game exit, IL2CPP aborts every attached native thread with an APC and joins it; CLR thread-pool workers never wait alertably, so a leaked attachment scope hangs EFT on shutdown.
- **IDE CodeFix (`Alt+Enter` / Fix All):** Adds `using` to non-`using` local declarations or rewrites bare/discard `MainThread.AttachToIl2Cpp()` statements to `using var` when enclosed in a block or top-level scope with at least one subsequent statement (`BatchFixer`-enabled).

**Before:**
```csharp
Task.Run(() =>
{
    MainThread.AttachToIl2Cpp(); // Leaked attachment hangs game shutdown!
    ReadNativeState();
});
```

**After:**
```csharp
Task.Run(() =>
{
    using var il2cppThread = MainThread.AttachToIl2Cpp();
    ReadNativeState();
});
```

---

### SPTIL020
**Managed `Il2CppObjectBase` constructor allocates via `DerivedConstructorPointer<T>()` without calling `ClassInjector.DerivedConstructorBody(this)`**
- **Category:** `ClassInjection` · **Severity:** `Error` · **Certainty:** `ConfirmedTrap` · **Engine:** `Engine B (Roslyn)`
- **Trigger:** A non-single-`(IntPtr)` constructor on a managed `Il2CppObjectBase` subclass (excluding `[SPTushonka.GameClasses.GameClass]` types) passes `ClassInjector.DerivedConstructorPointer<T>()` to an `IntPtr` initializer parameter (`: base(...)` or `: this(...)`) without definitely calling `ClassInjector.DerivedConstructorBody(this)` on every non-throwing return path (including early `return;` inside `if`/`switch`/loops; directly, via a same-compilation `: this(...)`/`: base(...)` chain, or via a `this`-bound instance helper). Unlike `SPTIL011`, this applies to every native base including `Il2CppSystem.Object` and `UnityEngine.MonoBehaviour`.
- **Why it breaks in SPT 5.0 IL2CPP:** `ClassInjector.DerivedConstructorPointer<T>()` only allocates raw native IL2CPP object memory. Omitting `ClassInjector.DerivedConstructorBody(this)` skips `Il2Cpp*Field` descriptor wiring and skips `GCHandle.Alloc` / `AssignGcHandle`, causing `NullReferenceException` on injected fields and dangling or lost managed wrapper identity when native code calls virtual overrides. For new SPT 5.0 subclasses, prefer `[GameClass]` (with C# 14 `partial` constructors for parameterized game bases) so generated constructors wire native bodies automatically.
- **IDE CodeFix (`Alt+Enter` / Fix All):** Inserts `ClassInjector.DerivedConstructorBody(this);` as statement `0` of block-bodied constructors using local name qualification (zero top-of-file `using` edits, `BatchFixer`-enabled) while preserving coexisting `SPTIL011` warnings and cleanly declining primary, expression-bodied, and partial-branch constructors.
- **Coexistence (`auto` / `defer`):** Skips single-constructor or all-missing classes where upstream `SPT0305` fires, while keeping multi-constructor bypasses (when another constructor on the same type already calls `DerivedConstructorBody(this)`) and single-constructor early-return/branch flow failures where a `DerivedConstructorBody(this)` call fools upstream `SPT0305`; `full` mode and CLI `scan` check every constructor (and keep `SPTIL020`'s CodeFix active on single-constructor classes too).
- **IDE Timing Note:** `SPTIL020` evaluates single-type constructors immediately at `SymbolEnd` for live single-file IDE squiggles, deferring only cross-type or partial-class constructor/helper chains to compilation-end (`RegisterCompilationEndAction`).

**Before:**
```csharp
public sealed class DisplayableErrorWrapper : Il2CppSystem.Object
{
    public DisplayableErrorWrapper(IntPtr ptr) : base(ptr) { }

    public DisplayableErrorWrapper(string message)
        : base(ClassInjector.DerivedConstructorPointer<DisplayableErrorWrapper>())
    {
        _message = message; // Il2Cpp*Fields and managed GCHandle are never wired!
    }
}
```

**After:**
```csharp
public sealed class DisplayableErrorWrapper : Il2CppSystem.Object
{
    public DisplayableErrorWrapper(IntPtr ptr) : base(ptr) { }

    public DisplayableErrorWrapper(string message)
        : base(ClassInjector.DerivedConstructorPointer<DisplayableErrorWrapper>())
    {
        ClassInjector.DerivedConstructorBody(this);
        _message = message;
    }
}
```

---

### SPTIL021
**CLR field reflection misses properties generated for IL2CPP wrapper fields**
- **Category:** `Reflection` · **Severity:** `Warning` · **Certainty:** `ConfirmedTrap` · **Engine:** `Engine B (Roslyn)`
- **Trigger:** An invocation of `HarmonyLib.AccessTools` (`Field`, `DeclaredField`, `FieldRefAccess`, `StaticFieldRefAccess`, `GetDeclaredFields`, `GetFieldNames`) or `System.Type` / `System.Reflection.TypeInfo` / `System.Reflection.IReflect` / `System.Reflection.RuntimeReflectionExtensions` (`GetField`, `GetFields`, `GetDeclaredField`, `GetRuntimeField`, `GetRuntimeFields`) targets a statically resolved concrete generated `Il2CppObjectBase` wrapper class (via `typeof(T)`, `typeof(T).BaseType`, single-block local `Type`, generic `<T, F>`, or `"Ns.Type:field"`), or performs a named non-`DeclaredOnly` field lookup on a managed `Il2CppObjectBase` subclass where the name resolves to an inherited generated wrapper property rather than a real CLR field.
  - **Excluded safe patterns:** Blittable structs and enums (`IsValueType`), interfaces, unconstrained or constrained generic type parameters (`typeof(T).GetFields(...)`), dynamic/unknown `Type` values, `Il2CppObjectBase` itself, native `Il2CppSystem.Type` reflection, real CLR fields / `DeclaredOnly` / bulk `GetFields()` on managed injected subclasses (`!IsIl2CppGeneratedWrapper`), `Native*InfoPtr_*` / `NativeFieldOffset_*` / `NativeDirectCallPtr_*` / `NativeClassPtr` literals, real existing CLR fields (such as `const` literals), and `GetFields(BindingFlags.Static | BindingFlags.NonPublic)` without `Instance` or `Public`.
- **Why it breaks in SPT 5.0 IL2CPP:** `Il2CppInterop` (`Pass40GenerateFieldAccessors`) converts every instance and static native field on generated `Il2CppObjectBase` wrapper classes (including originally `private` / `protected` fields) into a public C# **property** backed by `NativeFieldInfoPtr_*` / `NativeFieldOffset_*` offsets rather than a CLR field, and sanitizes C# auto-property backing fields from `<Prop>k__BackingField` to `_Prop_k__BackingField`. At runtime, `AccessTools.Field`, `AccessTools.FieldRefAccess`, and `Type.GetField` return `null` (or throw) on those names while `GetFields()` returns only private static pointer fields and `const` literals. Prefer direct property access first, or `AccessTools.Property` / `Type.GetProperty` with the sanitized property name.
- **Coexistence (`auto` / `defer`):** Skips only direct or single-assigned `typeof(...)` local + constant field-name calls to `AccessTools.{Field,DeclaredField,FieldRefAccess,StaticFieldRefAccess}` (including `<T, F>(const string)`) and `System.Type.GetField` (covered by upstream `SPT0008`), while keeping `"Type:field"` colon syntax, dynamic/non-constant field names, non-`typeof(...)` lookups (`Type.GetType(...)?.GetField(...)`), `AccessTools.DeclaredField(Type, int)`, `AccessTools.{GetDeclaredFields,GetFieldNames}`, `Type.GetFields`, `TypeInfo.*` (including inherited `TypeInfo.GetField`), `IReflect.*`, and `RuntimeReflectionExtensions.GetRuntimeField(s)` active; `full` mode and CLI `scan` check all APIs.

**Before:**
```csharp
private static readonly FieldInfo? SlotViewsField =
    AccessTools.Field(typeof(EquipmentTab), "_slotViews"); // Always null on IL2CPP wrapper!
```

**After:**
```csharp
// Access the generated wrapper property directly (all interop fields are public properties):
var slotViews = equipmentTab._slotViews;

// Or if reflection is needed dynamically:
var slotViewsProp = AccessTools.Property(typeof(EquipmentTab), "_slotViews");
```

---

### SPTIL022
**Legacy BepInEx 5 `Chainloader` API does not exist under BepInEx 6 IL2CPP**
- **Category:** `Lifecycle` · **Severity:** `Error` · **Certainty:** `ConfirmedTrap` · **Engine:** `Engine B (Roslyn)`
- **IDE CodeFix:** `Alt+Enter` / Fix All (`BatchFixer`) in `SptIl2CppDoctor.Analyzers` rewrites `Chainloader.PluginInfos` -> `IL2CPPChainloader.Instance.Plugins` and `Chainloader.DependencyErrors` -> `IL2CPPChainloader.Instance.DependencyErrors` (qualifying locally as `BepInEx.Unity.IL2CPP.IL2CPPChainloader` when `using BepInEx.Unity.IL2CPP;` is not imported; non-deterministic `Chainloader.ManagerObject` sites decline cleanly).
- **Trigger:** Code inside a compilation referencing `BepInEx.Unity.IL2CPP` accesses a member on BepInEx 5 `BepInEx.Bootstrap.Chainloader` (resolved in dual-referenced projects, or unresolved `BepInEx.Bootstrap.Chainloader.*` / `Chainloader.PluginInfos` / `Chainloader.DependencyErrors` / `using BepInEx.Bootstrap; Chainloader.*`).
- **Why it breaks in SPT 5.0 IL2CPP:** BepInEx 6 IL2CPP replaced static `BepInEx.Bootstrap.Chainloader` with `BepInEx.Unity.IL2CPP.IL2CPPChainloader.Instance`, renamed `PluginInfos` to `Plugins`, moved `PluginInfo.Metadata.Version` from `System.Version` to `SemanticVersioning.Version`, and changed `PluginInfo.Instance` to `object` (cast it to `BasePlugin` to access another mod's `Config`). Active `#if` blocks targeting Mono and user-defined `Chainloader` symbols are ignored.

**Before (SPT 4.1 BepInEx 5):**
```csharp
using BepInEx.Bootstrap;

if (Chainloader.PluginInfos.TryGetValue("com.other.mod", out var otherMod))
{
    Log.LogInfo(otherMod.Metadata.Version);
}
Chainloader.DependencyErrors.Add("Missing required dependency.");
```

**After (SPT 5.0 BepInEx 6 IL2CPP):**
```csharp
using BepInEx.Unity.IL2CPP;

if (IL2CPPChainloader.Instance.Plugins.TryGetValue("com.other.mod", out var otherMod))
{
    Log.LogInfo(otherMod.Metadata.Version);
    var otherConfig = (otherMod.Instance as BasePlugin)?.Config;
}
IL2CPPChainloader.Instance.DependencyErrors.Add("Missing required dependency.");
```

---

### SPTIL023
**Bare `await` on `Il2CppSystem.Threading.Tasks.Task` bypasses `MainThread.Context` and loses managed cancellation**
- **Category:** `Threading` · **Severity:** `Warning` · **Certainty:** `ConfirmedTrap` · **Engine:** `Engine A + B (Compiled DLL + Roslyn)`
- **IDE CodeFix:** `Alt+Enter` / Fix All (`BatchFixer`) in `SptIl2CppDoctor.Analyzers` appends `.AsManaged()` when `SPTushonka.Reflection.Il2Cpp` is in scope (with precedence parentheses where needed), emits `SPTushonka.Reflection.Il2Cpp.Il2CppTaskExtensions.AsManaged(expr)` (or `global::...` if shadowed) without editing top-of-file `using` directives when not in scope, and rewrites direct `task.ConfigureAwait(x)` to `task.AsManaged().ConfigureAwait(x)`. Declines cleanly if `Il2CppTaskExtensions` is not referenced or on pre-stored `ConfiguredTaskAwaitable` locals.
- **Trigger:** Code inside a compilation referencing `BepInEx.Unity.IL2CPP` (or a standalone compiled `.dll` scanned by Engine A) directly awaits `Il2CppSystem.Threading.Tasks.Task`, `Il2CppSystem.Threading.Tasks.Task<T>`, `Il2CppSystem.Runtime.CompilerServices.ConfiguredTaskAwaitable`, or `ConfiguredTaskAwaitable<T>`. `SPTushonka.Reflection.Il2Cpp.Il2CppTaskExtensions` itself, synchronous `.GetAwaiter().GetResult()` calls (including inside `async` methods in Engine A), `.ContinueWith(...)` callbacks, managed `System.Threading.Tasks.Task` / `ValueTask`, and non-task custom awaitables (such as `Diz.Jobs.IJobAwaitable`) are ignored.
- **Why it breaks in SPT 5.0 IL2CPP:** `Il2CppInterop` implements `INotifyCompletion` on `Il2CppSystem` `TaskAwaiter` types so bare `await` compiles cleanly under `.NET 10`, but CoreCLR 10 `AwaitOnCompleted` delegates continuation scheduling to the IL2CPP `TaskAwaiter`, bypassing `SPTushonka.Reflection.Il2Cpp.MainThread.Context` and surfacing cancellation as `Il2CppException` instead of `TaskCanceledException` / `OperationCanceledException`. Always active across `auto`, `full`, and `defer` coexistence modes.

**Before (Bare IL2CPP Task Await):**
```csharp
await itemController.TryRunNetworkTransaction(operationResult);
var items = await session.GetItemsAsync().ConfigureAwait(false);
```

**After (Managed Bridge via `.AsManaged()`):**
```csharp
using SPTushonka.Reflection.Il2Cpp;

await itemController.TryRunNetworkTransaction(operationResult).AsManaged();
var items = await session.GetItemsAsync().AsManaged().ConfigureAwait(false);
```

---

### SPTIL024
**Explicit IL2CPP interface registration omits transitive base IL2CPP interface**
- **Category:** `ClassInjection` · **Severity:** `Warning` · **Certainty:** `ConfirmedTrap` · **Engine:** `Engine A + B (Compiled DLL + Roslyn)`
- **IDE CodeFix:** `Alt+Enter` / Fix All (`BatchFixer`) in `SptIl2CppDoctor.Analyzers` appends the missing `typeof(BaseInterface)` entries to `[Il2CppImplements(...)]`, `new Il2CppInterfaceCollection(new[] { ... })`, `RegisterTypeOptions.Interfaces = new[] { ... }`, or collection expressions `[typeof(...)]` using local qualification (zero top-of-file `using` edits), dropping explicit array rank lengths (`new Type[1] { ... }` -> `new Type[] { ... }`), unwrapping parenthesized `typeof(Sub)` targets, and skipping unbound or out-of-scope generic interfaces.
- **Trigger:** An explicit static `typeof(...)` interface list in `[Il2CppImplements(...)]`, `new Il2CppInterfaceCollection(...)`, or `RegisterTypeOptions.Interfaces` (checked in both Engine B Roslyn and Engine A compiled IL) lists an IL2CPP interop interface (such as `IPointerClickHandler`, `IPointerEnterHandler`, or `IBeginDragHandler`) without including its transitive base IL2CPP interface(s) (such as `IEventSystemHandler`), excluding interfaces already inherited by the registered class's base type. Dynamic `Type[]` parameters/locals are ignored.
- **Why it breaks in SPT 5.0 IL2CPP:** `Il2CppInterfaceCollection(IEnumerable<Type>)` registers only the exact interface pointers passed and does not expand base interfaces automatically, causing native Unity/EFT interface queries such as `ExecuteEvents` to fail or crash. Either include the missing base IL2CPP interface(s) or omit explicit `Interfaces` so `ClassInjector.RegisterTypeInIl2Cpp<T>()` auto-discovers the full transitive closure via `type.GetInterfaces()`. Always active across `auto`, `full`, and `defer` coexistence modes.

**Before (Missing Base Interface `IEventSystemHandler`):**
```csharp
ClassInjector.RegisterTypeInIl2Cpp<EmptySlotMenuTrigger>(new RegisterTypeOptions
{
    Interfaces = new Il2CppInterfaceCollection(new[] { typeof(IPointerClickHandler) })
});
```

**After (Include Base Interface or Let `ClassInjector` Auto-Discover):**
```csharp
ClassInjector.RegisterTypeInIl2Cpp<EmptySlotMenuTrigger>(new RegisterTypeOptions
{
    Interfaces = new Il2CppInterfaceCollection(new[] { typeof(IPointerClickHandler), typeof(IEventSystemHandler) })
});
// Or simply: ClassInjector.RegisterTypeInIl2Cpp<EmptySlotMenuTrigger>();
```

---

### SPTIL025
**Custom managed enum used as a generic type argument on generated IL2CPP generic without supported registration**
- **Category:** `ClassInjection` · **Severity:** `Warning` · **Certainty:** `ConfirmedTrap` · **Engine:** `Engine B (Roslyn)`
- **Trigger:** A non-IL2CPP (custom managed) enum is passed as a generic type argument to a generated IL2CPP generic class, interface, or method — in base-type/interface lists (always active) or in `new`, static property, and method-call operations (`full` mode and offline CLI `scan`).
  - **Version-aware narrowing (`Il2CppInterop.Runtime >= 1.6.30`):** Automatically exempts custom enums registered via `EnumInjector.RegisterEnumInIl2Cpp<T>()` / `EnumInjector.RegisterEnumInIl2Cpp(typeof(T))` anywhere in the compilation (as well as compilations with dynamic/generic `EnumInjector.RegisterEnumInIl2Cpp` registration helpers), while continuing to flag unregistered custom enums.
  - **On `Il2CppInterop.Runtime <= 1.6.29`:** Flags all custom managed enums in generated IL2CPP generics even when `EnumInjector.RegisterEnumInIl2Cpp<T>()` is called.
  - Built-in interop enums (`[OriginalName]`/`[ObfuscatedName]`/interop assemblies, including `EnumInjector.InjectEnumValues<T>`), managed generics, `Il2CppInterop.Runtime` helpers (`Il2CppValueField<T>`, `Il2CppStructArray<T>`, `EnumInjector.RegisterEnumInIl2Cpp<T>`), open type parameters, and non-IL2CPP projects are always exempt.
- **Why it breaks in SPT 5.0 IL2CPP:** `Il2CppInjection.RegisterAll` and lazy `ClassInjector.RegisterOnFirstUse` only register `Il2CppObjectBase` classes and skip enums, so an unregistered custom enum throws `TypeLoadException` (`has no il2cpp class`) at runtime (and a nested enum in a generic base list hits `Il2CppClassPointerStore<Outer.E>..cctor()` before registration). On `Il2CppInterop.Runtime <= 1.6.29`, even calling `EnumInjector.RegisterEnumInIl2Cpp<T>()` still fails in game generics (`OutOfMemoryException` / `MethodAccessException` on `IConvertible.GetTypeCode`, missing `StackSlotSize`, and non-public/non-static enum fields); upstream `SP-Tushonka/Il2CppInterop` PR #23 (`315f580471` + `f147788911` + `13c429e11c`) fixes `EnumInjector` for `1.6.30+`. On `1.6.30+`, call `EnumInjector.RegisterEnumInIl2Cpp<T>()` before `ClassInjector.RegisterTypeInIl2Cpp<...>()`; on `<= 1.6.29`, use a built-in IL2CPP enum (optionally extended via `EnumInjector.InjectEnumValues<T>`) or inherit a non-generic/dynamic IL2CPP base (such as `EmptyContextInteractions` or `DynamicContextInteractions`).
- **Coexistence (`auto` / `defer`):** Base-type and interface lists stay active in every mode (upstream `SPT0106` does not inspect base lists); `new`, static property, and method-call overlaps defer to `SPT0106` in `auto` (when `SPTushonka.Analyzers.IL2CPP` is detected) and `defer` modes.

**Before (Unregistered Custom Enum on Generated IL2CPP Generic Base):**
```csharp
public sealed class InsuranceInteractions : ContextInteractions<InsuranceInteractions.EInsuranceAction>
{
    public InsuranceInteractions(IntPtr ptr) : base(ptr) { }

    public enum EInsuranceAction { Insure }
}
```

**After (Register via `EnumInjector` on `1.6.30+`, or Use Built-In IL2CPP Enum / Non-Generic Base on `<= 1.6.29`):**
```csharp
// On Il2CppInterop.Runtime 1.6.30+, register the enum BEFORE registering or using the class:
EnumInjector.RegisterEnumInIl2Cpp<InsuranceInteractions.EInsuranceAction>();
ClassInjector.RegisterTypeInIl2Cpp<InsuranceInteractions>();

// On Il2CppInterop.Runtime <= 1.6.29 (or without custom enum injection), use a built-in IL2CPP enum
// or inherit a non-generic/dynamic base such as EmptyContextInteractions / DynamicContextInteractions:
public sealed class InsuranceInteractions : ContextInteractions<EItemInfoButton>
{
    public InsuranceInteractions(IntPtr ptr) : base(ptr) { }
}
```

---

### SPTIL026
**Managed `T[]` implicitly converts to a throwaway IL2CPP array on a mutating out-buffer API**
- **Category:** `RuntimeFootgun` · **Severity:** `Warning` · **Certainty:** `ConfirmedTrap` · **Engine:** `Engine A (Compiled IL) + Engine B (Roslyn)`
- **Trigger:** A managed CLR array (`T[]`) is passed as an argument to a mutating out-buffer IL2CPP method (any `*NonAlloc*` method or curated Unity out-buffer methods including `GeometryUtility.CalculateFrustumPlanes`, `RectTransform.GetWorldCorners` / `GetLocalCorners`, `AudioClip.GetData`, `LineRenderer.GetPositions`, `TrailRenderer.GetPositions`, `ParticleSystem.GetParticles`, `Collision`/`Collision2D`/`Collider2D`/`Rigidbody2D.GetContacts`, `AudioSource`/`AudioListener.GetOutputData` & `GetSpectrumData`, and `Camera.CalculateFrustumCorners`) whose parameter type is `Il2CppStructArray<T>`, `Il2CppReferenceArray<T>`, `Il2CppStringArray`, or `Il2CppArrayBase<T>`.
  - Passing `Il2CppStructArray<T>` / `Il2CppReferenceArray<T>` / `Il2CppStringArray` directly, passing `Il2CppSystem.Collections.Generic.List<T>`, `*NonAlloc*` methods whose out-buffer is a mutable `List<T>` / `IList<T>` / `ICollection<T>` / `HashSet<T>` parameter (such as `InventoryController.GetAcceptableItemsNonAlloc(EquipmentSlot[], IList<T>)`), and read-only IN-buffer calls (`GeometryUtility.TestPlanesAABB`, `AudioClip.SetData`, `LineRenderer.SetPositions`, `ParticleSystem.SetParticles`) are never flagged.
  - Always active in `auto` and `defer` coexistence modes (`0/37` overlap with `SPTushonka.Analyzers.IL2CPP`); self-gates off on non-IL2CPP compilations.
- **Why it breaks in SPT 5.0 IL2CPP:** `Il2CppStructArray<T>.op_Implicit(T[])`, `Il2CppReferenceArray<T>.op_Implicit(T[])`, and `Il2CppStringArray.op_Implicit(string[])` allocate a brand-new native IL2CPP array, copy the managed elements in, pass that temporary native buffer to Unity/EFT, and discard it with **zero copy-back**. The call compiles and runs without throwing, while the caller's managed `T[]` remains silently zero-filled (for example, `AudioClip.GetData(float[], 0)` returning all zeros or `RectTransform.GetWorldCorners(Vector3[])` leaving every corner at `(0, 0, 0)`).

**Before:**
```csharp
var corners = new Vector3[4];
rectTransform.GetWorldCorners(corners); // Writes into throwaway Il2CppStructArray<Vector3>; corners stays all zeros
```

**After:**
```csharp
var corners = new Il2CppStructArray<Vector3>(4);
rectTransform.GetWorldCorners(corners);
```

---

### SPTIL027
**`ConditionalWeakTable<TKey, TValue>` keyed on `Il2CppObjectBase` / `IIl2CppObjectBase` wrapper loses entries on wrapper GC**
- **Category:** `RuntimeFootgun` · **Severity:** `Warning` · **Certainty:** `ConfirmedTrap` · **Engine:** `Engine A (Compiled IL) + Engine B (Roslyn)`
- **Trigger:** A field, property, method signature, local variable, or `new` expression uses `System.Runtime.CompilerServices.ConditionalWeakTable<TKey, TValue>` whose key type `TKey` is `Il2CppObjectBase`, a subclass of `Il2CppObjectBase`, `IIl2CppObjectBase`, an interface implementing `IIl2CppObjectBase`, or a generic type parameter constrained to one.
  - Plain managed keys (`ConditionalWeakTable<ManagedKey, Player>` where IL2CPP types appear only in `TValue`), `object`/`string` keys, and unconstrained generic `TKey` parameters are never flagged.
  - Always active in `auto` and `defer` coexistence modes (`0/37` overlap with `SPTushonka.Analyzers.IL2CPP`); self-gates off on non-IL2CPP compilations.
- **Why it breaks in SPT 5.0 IL2CPP:** `Il2CppObjectPool` caches native-to-managed wrappers through `WeakReference` and allocates fresh proxy wrappers on demand. `ConditionalWeakTable` tracks **CoreCLR managed wrapper identity** rather than native IL2CPP object lifetime: even while the native EFT/Unity object stays alive in raid, CoreCLR can collect the transient wrapper and silently drop the table entry, causing subsequent lookups on a newly materialized wrapper for the same native pointer to miss.

**Before:**
```csharp
private static readonly ConditionalWeakTable<Item, ExtraState> States = new();
```

**After:**
```csharp
private static readonly Dictionary<IntPtr, ExtraState> States = new();
// Key by item.Pointer (or a stable native ID like GetInstanceID() / Item.Id) and clear on GameWorld.OnDispose / OnDestroy.
```

---

### SPTIL028
**CLR `System.*` or `T[]` type in reflection `Type[]` signature misses IL2CPP method overload**
- **Category:** `Reflection` · **Severity:** `Warning` · **Certainty:** `ConfirmedTrap` · **Engine:** `Engine A (Compiled IL) + Engine B (Roslyn)`
- **Trigger:** A call to `Type.GetMethod`, `Type.GetConstructor`, `Type.GetProperty` (`Type` / `TypeInfo` / `IReflect`), or `HarmonyLib.AccessTools.Method` / `DeclaredMethod` / `Constructor` / `DeclaredConstructor` targeting a generated IL2CPP wrapper class or `IIl2CppObjectBase` interface passes a `Type[]` signature array containing a managed CLR `System.*` non-scalar type (such as `System.Collections.Generic.List<T>`, `System.Action`, `System.Object`, `System.Collections.IEnumerator`, `System.Nullable<T>`, `System.Guid`, `System.DateTime`) or a managed CLR array (`T[]`, including `MakeArrayType()` / `MakeByRefType()`).
  - Allowed IL2CPP-marshaled CLR scalar/string/pointer types (`bool`, numeric primitives, `char`, `string`, `IntPtr`, `UIntPtr`, `void`), EFT/Unity enums, `Il2CppSystem.*` / `Il2Cpp*Array` types, managed subclasses of `Il2CppObjectBase` (which can declare `[HideFromIl2Cpp]` CLR methods), and real non-synthetic methods matching the exact signature (such as `object.Equals(object)`) are never flagged.
  - Always active in `auto` and `defer` coexistence modes (`0/37` overlap with `SPTushonka.Analyzers.IL2CPP`); self-gates off on non-IL2CPP compilations.
- **Why it breaks in SPT 5.0 IL2CPP:** Generated IL2CPP wrapper methods expose native parameters as `Il2CppSystem.*` types and `Il2CppStructArray<T>` / `Il2CppReferenceArray<T>` / `Il2CppStringArray` rather than managed `System.*` collections/delegates or `T[]`. Passing managed CLR types in `Type[]` silently returns `null` at runtime or binds an unpatchable synthetic `[OverloadResolutionPriority(-1)]` overload.

**Before:**
```csharp
var method = AccessTools.Method(
    typeof(InventoryController),
    "Apply",
    new[] { typeof(System.Collections.Generic.List<Item>), typeof(string[]) });
```

**After:**
```csharp
var method = AccessTools.Method(
    typeof(InventoryController),
    "Apply",
    new[] { typeof(Il2CppSystem.Collections.Generic.List<Item>), typeof(Il2CppStringArray) });
```

---

### SPTIL029
**CLR reference equality on `IIl2CppObjectBase` interface compares transient managed proxies instead of native pointers**
- **Category:** `RuntimeFootgun` · **Severity:** `Warning` · **Certainty:** `ConfirmedTrap` · **Engine:** `Engine A (Compiled IL) + Engine B (Roslyn)`
- **Trigger:** An equality (`==` / `!=` with `OperatorMethod == null`) or `object.ReferenceEquals(a, b)` comparison has at least one operand typed as an `IIl2CppObjectBase` interface (including when explicitly upcast via `(object)iface` to silence `CS0252`/`CS0253`, or a type parameter constrained only to `IIl2CppObjectBase` interfaces) and neither operand is `null` or `default`.
  - Null/default checks (`a == null`, `a != null`, `a is null`, `ReferenceEquals(a, null)`), native pointer comparisons (`a?.Pointer == b?.Pointer`), concrete `Il2CppObjectBase` / `UnityEngine.Object` `==`/`!=` (which bind `Il2CppObjectBase.operator ==`) and concrete `ReferenceEquals` (`Sprite`, `GameWorld`), standard `ReferenceEquals(this, other)` fast-paths inside `Equals`, and plain managed interfaces are never flagged.
  - Always active in `auto` and `defer` coexistence modes (`0/37` overlap with `SPTushonka.Analyzers.IL2CPP`); self-gates off on non-IL2CPP compilations.
- **Why it breaks in SPT 5.0 IL2CPP:** C# interfaces cannot inherit static `Il2CppObjectBase.operator ==` / `!=`, so `a == b` and `a != b` on `IIl2CppObjectBase` interface variables (even against a concrete `Il2CppObjectBase` class) compile to IL `ceq` CLR object-reference equality. Because `Il2CppInterop` can wrap the same native EFT object in separate managed interface proxies, `a == b` silently evaluates to `false` even when `a.Pointer == b.Pointer`.

**Before:**
```csharp
if (currentOwner == targetOwner)
{
    Apply();
}
```

**After:**
```csharp
if (currentOwner?.Pointer == targetOwner?.Pointer)
{
    Apply();
}
```

---

### SPTIL030
**Generic managed subclass of `Il2CppObjectBase` (or concrete subclass of one) cannot be registered by `ClassInjector`**
- **Category:** `ClassInjection` · **Severity:** `Error` · **Certainty:** `ConfirmedTrap` · **Engine:** `Engine A (Compiled IL) + Engine B (Roslyn)`
- **Trigger:** Any managed class inheriting `Il2CppObjectBase` (such as `MonoBehaviour`, `ScriptableObject`, or an EFT class) with generic type parameters (`Type.IsGenericType == true` — both `abstract` and concrete, including subclasses nested inside a generic outer type `Outer<T>.NestedBehaviour`), or a concrete managed subclass inheriting a closed managed generic `Il2CppObjectBase` base (`ConcreteChild : ManagedGenericBase<int>`).
  - Plain managed generic classes and generated IL2CPP generic wrappers (or concrete subclasses inheriting generated IL2CPP generics) are never flagged.
  - **Coexistence (`auto` / `defer`):** Defers generic `[GameClass]` types to upstream `SPT0401`, while staying active on all other generic managed `Il2CppObjectBase` subclasses and concrete subclasses of closed managed generic bases; self-gates off on non-IL2CPP compilations.
- **Why it breaks in SPT 5.0 IL2CPP:** `ClassInjector.RegisterTypeInIl2Cpp` recursively registers managed base types and explicitly rejects any type with `Type.IsGenericType == true` (both open definitions and closed instantiations), throwing `ArgumentException` even when the generic base is `abstract` and only a non-generic concrete child is registered.

**Before:**
```csharp
public sealed class PooledBehaviour<T> : MonoBehaviour
{
    public PooledBehaviour(IntPtr ptr) : base(ptr) { }
}
```

**After:**
```csharp
public sealed class PoolLogic<T>
{
    public void Return(T item) { }
}

public sealed class IntPooledBehaviour : MonoBehaviour
{
    private readonly PoolLogic<int> _logic = new();
    public IntPooledBehaviour(IntPtr ptr) : base(ptr) { }
}
```

---

### SPTIL031
**Assigning `null` or `default` to an IL2CPP `ValueType` field, array element, or Harmony `ref`/`out` parameter**
- **Category:** `RuntimeFootgun` · **Severity:** `Error` · **Certainty:** `ConfirmedTrap` · **Engine:** `Engine A (Compiled IL) + Engine B (Roslyn)`
- **Trigger:** Assigning `null`, `default`, or `default(T)` to a non-blittable `Il2CppSystem.ValueType` wrapper (such as `Il2CppSystem.Nullable<T>`, `Il2CppSystem.Guid`, `EFT.MongoID`, or EFT non-blittable struct wrappers) via:
  1. An instance IL2CPP `[FieldAccessor]` property setter;
  2. An `Il2CppReferenceArray<T>` / `Il2CppArrayBase<T>` indexer; or
  3. A `ref` or `out` parameter (including `__result`) inside an active Harmony / `ModulePatch` handler (`[PatchPrefix]`/`[PatchPostfix]`/`[PatchFinalizer]`, `[HarmonyPrefix]`/`[HarmonyPostfix]`/`[HarmonyFinalizer]`, or convention `Prefix`/`Postfix`/`Finalizer` on a `[HarmonyPatch]` type or method).
  Non-patch methods, helper methods inside patch classes, `[PatchReverse]`/`[HarmonyReversePatch]`, Harmony `__state`, closed static `[FieldAccessor]` setters (which call `Il2CppValueTypeToPtr` and safely zero-box), blittable C# structs, `Il2CppSystem.Enum`, and `Il2CppSystem.Object` are exempt.
- **Why it breaks in SPT 5.0 IL2CPP:** `Il2CppInterop` represents non-blittable IL2CPP structs as managed reference wrapper classes inheriting `Il2CppSystem.ValueType`:
  - Instance `[FieldAccessor]` setters and `Il2CppReferenceArray<T>.StoreValue` unbox via `IL2CPP.Il2CppObjectBaseToPtrNotNull(value)` and throw `NullReferenceException` on `null`/`default`.
  - Harmony `ref`/`out` parameters throw `NullReferenceException` inside `Il2CppObjectBaseToPtrNotNull` when the original method runs, or silently drop the native write-back in `TrampolineHelpers.CopyBoxedStructTo`.
  - Harmony `ref`/`out` `__result` leaves a `null` wrapper that can throw `NullReferenceException` in downstream Harmony postfixes or later reads (even though `Il2CppDetourMethodPatcher` native return unboxing zero-initializes via `Initblk`/`Initobj`).
- **Coexistence (`auto` / `defer`):** Defers `default` / `default(T)` assignments to upstream `SPT0103`, while keeping `null` assignments active (with zero duplicate lightbulbs); `full` mode and CLI `scan` check both.
- **IDE CodeFix (`Alt+Enter` / Fix All):** Replaces `null` or `default` with `new T()` (`BatchFixer`-enabled) across field setters, array indexers, and Harmony `ref`/`out` parameters.

**Before:**
```csharp
item.NullableDuration = null; // Throws NullReferenceException inside Il2CppObjectBaseToPtrNotNull!
```

**After:**
```csharp
item.NullableDuration = new Il2CppSystem.Nullable<float>();
```

---

### SPTIL032
**Plain managed class cannot implement an `IIl2CppObjectBase` interface**
- **Category:** `ClassInjection` · **Severity:** `Error` · **Certainty:** `ConfirmedTrap` · **Engine:** `Engine A (Compiled IL) + Engine B (Roslyn)`
- **Trigger:** A non-static managed `class` declares an `IIl2CppObjectBase` interface (such as an EFT or `Il2CppSystem.*` interop interface) in its base list without inheriting `Il2CppObjectBase`.
- **Why it breaks in SPT 5.0 IL2CPP:** Native IL2CPP code expects any object passed through an IL2CPP interface parameter or vtable slot to have a valid native `Il2CppObject*` header registered via `ClassInjector`. A plain CLR class has no native object pointer, causing `InvalidCastException` or native crashes when handed to game code.

**Before:**
```csharp
public sealed class CustomDamageFilter : IDamageFilter
{
    public IntPtr Pointer => IntPtr.Zero;
}
```

**After:**
```csharp
public sealed class CustomDamageFilter : Il2CppSystem.Object
{
    public CustomDamageFilter(IntPtr ptr) : base(ptr) { }
}
// Register with ClassInjector.RegisterTypeInIl2Cpp<CustomDamageFilter>(new RegisterTypeOptions { Interfaces = ... })
// or decorate with [GameClass] + [Il2CppImplements(typeof(IDamageFilter))].
```

---

### SPTIL033
**`lock(...)` or `Monitor.Enter(...)` on an `Il2CppObjectBase` wrapper locks a transient proxy**
- **Category:** `Threading` · **Severity:** `Warning` · **Certainty:** `ConfirmedTrap` · **Engine:** `Engine A (Compiled IL) + Engine B (Roslyn)`
- **Trigger:** A `lock (obj)` statement or `Monitor.Enter` / `Monitor.TryEnter` / `Monitor.Exit` / `Monitor.Wait` / `Monitor.Pulse` / `Monitor.PulseAll` call uses an expression typed as `Il2CppObjectBase` or `IIl2CppObjectBase`.
- **Why it breaks in SPT 5.0 IL2CPP:** Each managed call into IL2CPP can wrap the same native EFT object in a fresh managed wrapper instance with its own CLR sync block. Locking on the wrapper synchronizes only that transient proxy, leaving concurrent threads unguarded (and never locking native IL2CPP monitors).

**Before:**
```csharp
lock (gameWorld)
{
    UpdateCache();
}
```

**After:**
```csharp
// For mod-only synchronization, lock a dedicated managed object (or use Il2CppSystem.Threading.Monitor
// when coordinating with native IL2CPP locks on the game object).
private static readonly object _cacheLock = new();

lock (_cacheLock)
{
    UpdateCache();
}
```

---

### SPTIL034
**Unfiltered constructor reflection on an IL2CPP type includes synthetic `T(IntPtr)` constructors**
- **Category:** `Reflection` · **Severity:** `Warning` · **Certainty:** `ConfirmedTrap` · **Engine:** `Engine A (Compiled IL) + Engine B (Roslyn)`
- **Trigger:** A call to `AccessTools.GetDeclaredConstructors(typeof(T))` or `typeof(T).GetConstructors(...)` on an `Il2CppObjectBase` type is immediately chained with `.Single()`, `.SingleOrDefault()`, `.First()`, `.FirstOrDefault()`, or `[0]` without filtering out the synthetic single-`IntPtr` pointer constructor (`p.Length == 1 && p[0].ParameterType == typeof(IntPtr)`).
- **Why it breaks in SPT 5.0 IL2CPP:** `Il2CppInterop` synthesizes a `public T(IntPtr pointer)` wrapper constructor on every generated IL2CPP reference type. Code ported from SPT 4.1 that assumed a game type had a single constructor throws `InvalidOperationException` on `.Single()` or binds the unpatchable synthetic `T(IntPtr)` constructor on `.First()` / `[0]`.

**Before:**
```csharp
protected override MethodBase GetTargetMethod() =>
    AccessTools.GetDeclaredConstructors(typeof(Player)).Single();
```

**After:**
```csharp
protected override MethodBase GetTargetMethod() =>
    AccessTools.Constructor(typeof(Player), new[] { typeof(int) });
```

---

### SPTIL035
**Harmony patch targets an inherited method through a derived type (`ReflectedType != DeclaringType`)**
- **Category:** `Patching` · **Severity:** `Error` · **Certainty:** `ConfirmedTrap` · **Engine:** `Engine A (Compiled IL) + Engine B (Roslyn)`
- **Trigger:** `GetTargetMethod()`, `[HarmonyPatch]`, or imperative `Harmony.Patch(...)` resolves an inherited method or property accessor through a derived type (e.g., `AccessTools.Method(typeof(Derived), nameof(Base.Foo))` or `typeof(Derived).GetMethod("Foo")` where `Derived` does not override `Foo`), producing a `MethodInfo` with `ReflectedType != DeclaringType`. Exempts `.GetDeclaredMember()`, `AccessTools.DeclaredMethod`, `AccessTools.DeclaredProperty`, `Type.GetDeclaredProperty`, `BindingFlags.DeclaredOnly`, overrides, and `private`/non-`FlattenHierarchy` static base members.
- **Why it breaks in SPT 5.0 IL2CPP:** `0Harmony 2.16.1` rejects `MethodInfo` handles whose `ReflectedType != DeclaringType` inside `PatchProcessor.Patch()` with `ArgumentException: You can only patch implemented methods/constructors. Patch the declared method ... instead.`, and `SPTushonka.Modules.ModulePatch` passes `GetTargetMethod()` directly to Harmony.

**Before:**
```csharp
protected override MethodBase GetTargetMethod() =>
    AccessTools.Method(typeof(ClientGameWorld), nameof(GameWorld.HandleError));
```

**After:**
```csharp
protected override MethodBase GetTargetMethod() =>
    AccessTools.Method(typeof(GameWorld), nameof(GameWorld.HandleError));
```

---

### SPTIL037
**Coroutine prefix returns `false` without assigning `__result`**
- **Category:** `Patching` · **Severity:** `Warning` · **Certainty:** `ConfirmedTrap` · **Engine:** `Engine A (Compiled IL) + Engine B (Roslyn)`
- **Trigger:** A `[PatchPrefix]` or Harmony prefix method returning `bool` (that can return `false`; always-`true` prefixes, including those containing nested lambdas/local functions, are never flagged) targets a method returning `Il2CppSystem.Collections.IEnumerator` or `System.Collections.IEnumerator` without declaring and assigning `ref`/`out` `__result`.
- **Why it breaks in SPT 5.0 IL2CPP:** When a prefix skips a coroutine method by returning `false` without setting `__result`, the return value stays `null`. Passing `null` into `MonoBehaviour.StartCoroutine(...)` logs an error or throws `NullReferenceException` in Unity 6 IL2CPP callers that expect a valid enumerator.

**Before:**
```csharp
[PatchPrefix]
private static bool Prefix()
{
    return false; // Leaves __result null for StartCoroutine!
}
```

**After:**
```csharp
[PatchPrefix]
private static bool Prefix(ref Il2CppSystem.Collections.IEnumerator __result)
{
    __result = EmptyCoroutine().WrapToIl2Cpp();
    return false;
}
```

---

## Binary Metadata, API Diff, & Project Manifest Rules

### SHARED_NATIVE_BODY
**Target method shares its native COMDAT/folded RVA with other IL2CPP methods**
- **Category:** `Patching` · **Severity:** `Warning` · **Certainty:** `ConfirmedTrap` · **Engine:** `Engine A (Compiled DLL or Unbuilt Source + MethodAddressToToken.db)`
- **Trigger:** `PatchSafetyAnalyzer` (compiled `.dll`) or `RoslynPatchDiscovery` (unbuilt source with `--spt-dir`) resolves a static patch target whose native RVA in `MethodAddressToToken.db` (`60,528` folded entries in SPT 5.0) maps to multiple distinct IL2CPP `MethodDef` tokens. When `EvaluateSharedBodyGuard` proves disjoint Win64 reference-class slot guarding (`SharedBodyGuard == Win64SlotGuarded`), the finding is downgraded per-instance to `Info` / `ManualCheck` (clearing `--fail-on warn` and `--certainty ConfirmedTrap` while remaining visible in unfiltered `scan` and `inspect`); `PartiallyCheckable`, `Unguarded`, and `[SharedBody]` attribute fallbacks remain `Warning` / `ConfirmedTrap`.
- **Why it breaks in SPT 5.0 IL2CPP:** MSVC identical-COMDAT folding (`/OPT:ICF`) merges byte-identical native C++ functions (such as `return true;`, `return 0;`, or identical field getters across unrelated classes) onto a single x64 address in `GameAssembly.dll`. Detouring that RVA intercepts calls to other folded methods sharing that address across EFT. On Windows x64, `SP-Tushonka/Il2CppInterop 1.6.16+` (`BepInXDX`) logs a runtime warning (`SharedBodyCheck`) and attaches a `SharedBodyGuard` slot-check trampoline when at least one shared register slot holds a distinct checkable non-generic, non-interface class (`!= Il2CppSystem.Object`), while leaving primitives, `ref`/`out`/`in` byref arguments, value-type `this` or struct parameters, `Il2CppSystem.Object`, generic/inflated classes, interfaces, assignable class hierarchies, `null` arguments, and methods using `>8B` (non-1/2/4/8-byte) struct return buffers unguarded. For `NativeInterfaceMethod` (`NativeInterfaceMethodInfoPtr_*`) targets, `Il2CppInterop 1.6.30+` hooks interface methods via per-class `VTableDetour` and refuses unguarded shared-body interface detours altogether. `SHARED_NATIVE_BODY` catches all folded RVAs offline before launch (and `spt-il2cpp-doctor inspect <Type.Method> --spt-dir <dir>` reports exact RVA sharers, `SharedBodyGuard` slot-check status, and `VTableDetour` refusal notes) so you can patch an unshared caller or callee.

**Before:**
```csharp
protected override MethodBase GetTargetMethod() =>
    AccessTools.Method(typeof(FoldedHelper), nameof(FoldedHelper.IsActive));
```

**After:**
```csharp
// Detour a caller or lifecycle method that owns a unique native RVA
protected override MethodBase GetTargetMethod() =>
    AccessTools.Method(typeof(RaidController), nameof(RaidController.TickActiveState));
```

---

### MISSING_TARGET
**Static patch target type or method could not be found in SPT 5.0 assemblies**
- **Category:** `Patching` · **Severity:** `Error` · **Certainty:** `ConfirmedTrap` · **Engine:** `Engine A (Compiled DLL)`
- **Trigger:** A static `[HarmonyPatch]` or `ModulePatch.GetTargetMethod()` target type or method signature cannot be found in SPT 5.0 interop / framework assemblies.
- **Why it breaks in SPT 5.0 IL2CPP:** `Enable()` or `Harmony.PatchAll()` throws `NullReferenceException` or fails target lookup at startup because a game / Unity 6 update renamed, moved, or changed the signature of the target method (for example, numbered `smethod_8` methods or deobfuscated types). Pass `--spt4-dir` (or set `$env:SPT4_DIR` alongside `--spt-dir`) on `scan` or `check-patches` to enrich `RecommendedFix` inline with SPT 5.0 replacement candidates for numbered `method_N` / `smethod_N` / `vmethod_N` targets.

**Before:**
```csharp
protected override MethodBase GetTargetMethod() =>
    AccessTools.Method(typeof(LocalGame), "smethod_8");
```

**After:**
```csharp
// Use 'spt-il2cpp-doctor map-symbols EFT.LocalGame.smethod_8' to locate the 5.0 symbol
// (always use ModulePatch subclasses in SPT 5.0)
protected override MethodBase GetTargetMethod() =>
    AccessTools.Method(typeof(LocalGame), nameof(LocalGame.ModifyBossWaveSettings));
```

---

### UNRESOLVED_DYNAMIC_TARGET
**Dynamic `GetTargetMethod()` body cannot be resolved statically**
- **Category:** `Patching` · **Severity:** `Info` · **Certainty:** `ManualCheck` · **Engine:** `Engine A (Compiled DLL or Unbuilt Source)`
- **Trigger:** `GetTargetMethod()`, `[HarmonyTargetMethod]`, `[HarmonyTargetMethods]` / `TargetMethods()`, or imperative `Harmony.Patch(...)` computes target methods via runtime-only state (config values, arbitrary delegates, or unsupported dynamic reflection) beyond Engine A's static IL / LINQ predicate evaluator or Engine B's `PatchTargetResolver` (both resolve bounded generic static helpers, inherited generic `ModulePatch` bases, and null-guard `throw`/`return` checks statically). Static soft-dependency plugin strings (e.g., `AccessTools.TypeByName("ConfigurationManager.ConfigurationManager")`) and reusable helper methods accepting a `MethodBase` parameter are exempt.
- **Why it matters in SPT 5.0 IL2CPP:** Static analysis refuses to guess dynamic targets to preserve zero false positives. Confirm at SPT 5.0 startup that `BepInEx/LogOutput.log` shows clean patch registration with zero `[Warning:Il2CppInterop]` inlining or shared-RVA warnings.

**Before (dynamic runtime lookup):**
```csharp
protected override MethodBase GetTargetMethod() =>
    CustomRuntimeFinder.FindByConfig(PluginConfig.TargetMethodName.Value);
```

**After (prefer direct `AccessTools` / `typeof` when target is fixed):**
```csharp
protected override MethodBase GetTargetMethod() =>
    AccessTools.Method(typeof(Player), nameof(Player.Init));
```

---

### CI_DEGRADED_MODE
**Optional SPT 5.0 binary artifacts were omitted; binary-only checks were skipped**
- **Category:** `Environment` · **Severity:** `Info` · **Certainty:** `ManualCheck` · **Engine:** `Engine A`
- **Trigger:** `check-patches` or `scan` ran without `--spt-dir` (or against `EscapeFromTushonka.GameLibs` NuGet reference stubs that omit `MethodAddressToToken.db` and `GameAssembly.dll`).
- **Why it matters in SPT 5.0 IL2CPP:** Offline CI runs still enforce manifest, Roslyn semantic (`SPTIL001`–`SPTIL035`, `SPTIL037`), and self-contained IL rules, while `SHARED_NATIVE_BODY` (`MethodAddressToToken.db`), `.pdata` leaf-size inlining, and interop signature checks require a full SPT 5.0 install directory.

**Before:**
```powershell
spt-il2cpp-doctor scan ./MyMod.sln
```

**After:**
```powershell
spt-il2cpp-doctor scan ./MyMod.sln --spt-dir D:\SPT5.0
```

---

### MOVED_ASSEMBLY
**Referenced EFT type moved out of its original assembly into another target SPT assembly**
- **Category:** `ApiDiff` · **Severity:** `Warning` · **Certainty:** `ApiDiffHandoff` · **Engine:** `Engine A (diff-api / scan)`
- **Trigger:** A compiled mod assembly references a type in one assembly (such as `Assembly-CSharp`) that exists in the target SPT install under a different interop assembly (such as `Comfort`, `CommonAssets`, `ItemComponent.Types`, `Bsg.*`, or split Unity 6 modules).
- **Why it breaks in SPT 5.0 IL2CPP:** Old local `<Reference Include="Assembly-CSharp">` hint paths or stale build references fail to bind relocated types at load time unless the project recompiles against `EscapeFromTushonka.GameLibs` on `net10.0`.

**Before:**
```xml
<Reference Include="Assembly-CSharp">
  <HintPath>..\EscapeFromTarkov_Data\Managed\Assembly-CSharp.dll</HintPath>
</Reference>
```

**After:**
```xml
<PackageReference Include="EscapeFromTushonka.GameLibs" Version="1.3.5.1-*" PrivateAssets="all" />
```

---

### MISSING_TYPE
**Referenced EFT or Unity type no longer exists in target SPT assemblies**
- **Category:** `ApiDiff` · **Severity:** `Error` · **Certainty:** `ApiDiffHandoff` · **Engine:** `Engine A (diff-api / scan)`
- **Trigger:** A compiled mod assembly references an EFT or Unity `TypeRef` that does not exist in any target SPT interop or framework assembly.
- **Why it breaks in SPT 5.0 IL2CPP:** Calling code referencing removed types throws `TypeLoadException` at JIT/load time until migrated to the target EFT / Unity 6 counterpart.

**Before:**
```csharp
using LegacyHelper = OldRemoved41Type;
```

**After:**
```csharp
// Migrate to the target EFT / Unity 6 type exposed by EscapeFromTushonka.GameLibs
using EFT.UI;
```

---

### MISSING_MEMBER
**Referenced method, field, or property signature no longer exists on the target SPT type**
- **Category:** `ApiDiff` · **Severity:** `Error` · **Certainty:** `ApiDiffHandoff` · **Engine:** `Engine A (diff-api / scan)`
- **Trigger:** A compiled mod assembly references a `MemberRef` whose declaring type exists in the target SPT install, but no matching method, field, or property signature exists on that type or its base hierarchy (including arity-preserving parameter, return, generic-arity, or CLR field type drift on IL2CPP assemblies; 4.1 Mono assemblies stay arity-only).
- **Why it breaks in SPT 5.0 IL2CPP:** EFT updates, Unity 6 renames (for example, `Rigidbody.velocity` -> `Rigidbody.linearVelocity`), and `Il2CppInterop` signature changes cause stale binaries to throw `MissingMethodException` or `MissingFieldException` at runtime. `RecommendedFix` lists up to 3 surviving same-name overloads when available; for numbered 4.1 `method_N` / `smethod_N` / `vmethod_N` targets, pass `--spt4-dir` (or set `$env:SPT4_DIR` alongside `--spt-dir`) on `scan` or `diff-api` for inline replacement candidates, or run `spt-il2cpp-doctor map-symbols`.

**Before:**
```csharp
rigidbody.velocity = Vector3.zero;
```

**After:**
```csharp
rigidbody.linearVelocity = Vector3.zero;
```

---

### LEGACY_FRAMEWORK
**Assembly references legacy SPT 4.1 / BepInEx 5 Mono packages or server-only `SPTarkov.*` assemblies**
- **Category:** `ApiDiff` · **Severity:** `Error` · **Certainty:** `ApiDiffHandoff` · **Engine:** `Engine A (check-project / diff-api / scan)`
- **Trigger:** A compiled mod `.dll` or `.csproj` manifest carries references to `spt-common`, `spt-reflection`, `spt-core`, `spt-custom`, `spt-singleplayer`, `Aki.*`, `BepInEx` v5 (`5.*` / `BepInEx.Core` `< 6`), legacy Mono `UnityEngine.Modules`, direct/glob or property-expanded `<Reference>` / `<HintPath>` paths into `EscapeFromTarkov_Data/Managed`, or server-only `SPTarkov.*` assemblies.
- **Why it breaks in SPT 5.0 IL2CPP:** SPT 5.0 replaced Mono BepInEx 5 and `spt-*` client assemblies with CoreCLR 10 `BepInEx.Unity.IL2CPP` (`6.0.0-be.*`) and unified `SPTushonka.Modules`. Legacy assembly references fail binding in `IL2CPPChainloader`.

**Before:**
```xml
<Reference Include="spt-reflection" />
<PackageReference Include="BepInEx.Core" Version="5.*" />
```

**After:**
```xml
<PackageReference Include="BepInEx.Unity.IL2CPP" Version="6.0.0-be.*" PrivateAssets="all" />
<PackageReference Include="SPTushonka.Modules" Version="5.0.*" PrivateAssets="all" />
```

---

### TARGET_FRAMEWORK_MISMATCH
**Project `TargetFramework` must be `net10.0` for SPT 5.0 CoreCLR 10**
- **Category:** `Manifest` · **Severity:** `Error` · **Certainty:** `ConfirmedTrap` · **Engine:** `Engine A (check-project / scan)`
- **Trigger:** A discovered client mod `.csproj` (excluding dedicated server projects, test/benchmark projects, standalone `<OutputType>Exe</OutputType>` / `WinExe` utilities and non-mod desktop/tool libraries without mod ecosystem references, `UNITY_EDITOR`-only preview helpers, and build-suppressed packaging projects) resolves `<TargetFramework>` / `<TargetFrameworks>` without `net10.0` (for example, `netstandard2.1`, `net472`, `net6.0`, or `net9.0`). Dual-target projects that include a `net10.0` branch prefer the active SPT 5.0 branch. Modern CoreCLR TFMs (`net6.0`–`net9.0`, including OS suffixes such as `net8.0-windows`) are reported per-instance as `Warning`, continue Roslyn analysis with accurate `NET{major}_0_OR_GREATER` defines when IL2CPP client references are present (including wildcard `BepInEx/interop` and `BepInEx/plugins/sptushonka` `<Reference>` paths), and do not trigger false `NUGET_SOURCE_MAPPING` warnings on direct local-`<Reference>` projects; missing or legacy TFMs (`netstandard*`, `net4*`, `netcoreapp*`, `net5.0`) stay `Error` and skip Roslyn.
- **Why it breaks in SPT 5.0 IL2CPP:** SPT 5.0 embeds the `.NET 10` CoreCLR host (`BepInXDX`) and publishes `SPTushonka.Modules` + `EscapeFromTushonka.GameLibs` (`OverloadResolutionPriorityAttribute`, C# 13 interop extensions) exclusively for `net10.0`. Older TFMs fail NuGet restore against `SPTushonka.Modules` or miss `net10.0` runtime APIs.

**Before:**
```xml
<PropertyGroup>
  <TargetFramework>netstandard2.1</TargetFramework>
</PropertyGroup>
```

**After:**
```xml
<PropertyGroup>
  <TargetFramework>net10.0</TargetFramework>
</PropertyGroup>
```

---

### NUGET_SOURCE_MAPPING
**`nuget.config` must map SPT 5.0 packages exclusively to `nuget.sp-tushonka.com` via `packageSourceMapping`**
- **Category:** `Manifest` · **Severity:** `Warning` · **Certainty:** `ConfirmedTrap` · **Engine:** `Engine A (check-project / scan)`
- **Trigger:** An SPT 5.0 client project using `<PackageReference>` for `BepInEx.*`, `Il2CppInterop.*`, `UnityEngine.Modules.IL2CPP`, `EscapeFromTushonka.*`, or `SPTushonka.*` (or an unported legacy pre-`net6.0` / legacy-referenced project) lacks a `nuget.config` declaring `https://nuget.sp-tushonka.com/v3/index.json` with exclusive `<packageSourceMapping>` rules preventing `nuget.org` / `nuget.bepinex.dev` shadowing (direct local-`<Reference>` `net6.0`–`net10.0` projects with zero SPT NuGet packages are exempt even when a sibling server `NuGet.Config` exists, and missing-config warnings deduplicate once per workspace/solution). Mappings are required only for the SPT-feed packages actually referenced by the project and their SPT-feed transitive dependencies (for example, `EscapeFromTushonka.GameLibs` also probes `SPTushonka.Analyzers.IL2CPP`, whereas a hybrid local-`<Reference>` project whose only SPT `<PackageReference>` is `SPTushonka.Analyzers.IL2CPP` only needs `SPTushonka.Analyzers.IL2CPP` or `SPTushonka.*` mapped).
- **Why it breaks in SPT 5.0 IL2CPP:** Upstream `nuget.org` and `nuget.bepinex.dev` host incompatible generic `Il2CppInterop.*`, `BepInEx.*`, and server-only `SPTushonka.Reflection` packages that lack SPT's `PassSpt*` interop extensions (`[InlinedInto]`, `.Unbox<T>()`, `Il2Cpp*Field`, EFT v107 metadata support). Without `<packageSourceMapping>`, `dotnet restore` can silently pull the wrong feed's package.

**Before:**
```xml
<configuration>
  <packageSources>
    <add key="NuGet" value="https://api.nuget.org/v3/index.json" />
    <add key="BepInEx" value="https://nuget.bepinex.dev/v3/index.json" />
  </packageSources>
</configuration>
```

**After:**
```xml
<configuration>
  <packageSources>
    <clear />
    <add key="NuGet" value="https://api.nuget.org/v3/index.json" />
    <add key="SP-Tushonka" value="https://nuget.sp-tushonka.com/v3/index.json" />
  </packageSources>
  <packageSourceMapping>
    <packageSource key="SP-Tushonka">
      <package pattern="BepInEx.*" />
      <package pattern="Il2CppInterop.*" />
      <package pattern="UnityEngine.Modules.IL2CPP" />
      <package pattern="EscapeFromTushonka.*" />
      <package pattern="SPTushonka.*" />
    </packageSource>
    <packageSource key="NuGet">
      <package pattern="*" />
    </packageSource>
  </packageSourceMapping>
</configuration>
```

---

### SERVER_PACKAGE_TRAP
**Client mod references server-only `SPTushonka.*` or `SPTarkov.*` NuGet packages instead of `SPTushonka.Modules`**
- **Category:** `Manifest` · **Severity:** `Error` · **Certainty:** `ConfirmedTrap` · **Engine:** `Engine A (check-project / scan)`
- **Trigger:** A client mod `.csproj` (one that also references `BepInEx.*`, `Il2CppInterop.*`, `EscapeFromTushonka.*`, `UnityEngine*`, or `SPTushonka.Modules`) includes a `<PackageReference>` to server-only `SPTushonka.Reflection`, `SPTushonka.Common`, `SPTushonka.DI`, `SPTushonka.Server.Core`, `SPTushonka.Server.Web` (`SPTushonka.Server.*`), or `SPTarkov.*`, or a `<Reference>` to `SPTarkov.*`.
- **Why it breaks in SPT 5.0 IL2CPP:** Despite sharing the `SPTushonka.*` prefix with client namespaces such as `SPTushonka.Reflection.Patching` and `SPTushonka.Common.Http` (and being mirrored on `nuget.sp-tushonka.com` alongside `nuget.org`), `SPTushonka.Reflection`, `SPTushonka.Common`, `SPTushonka.DI`, `SPTushonka.Server.Core`, and `SPTushonka.Server.Web` are ASP.NET server-mod packages packing `SPTarkov.*` assemblies. Client mods must reference `SPTushonka.Modules` from `nuget.sp-tushonka.com`.

**Before:**
```xml
<PackageReference Include="SPTushonka.Reflection" Version="5.0.*" />
```

**After:**
```xml
<PackageReference Include="SPTushonka.Modules" Version="5.0.*" PrivateAssets="all" />
```

---

### PREPATCH_VERSION_GATE
**`SPTushonka.*` package dependency version breaches `SPTushonka.PrePatch` `Major.Minor` startup gate**
- **Category:** `Manifest` · **Severity:** `Error` · **Certainty:** `ConfirmedTrap` · **Engine:** `Engine A (check-project / scan)`
- **Trigger:** A `<PackageReference Include="SPTushonka.*" Version="..." />` (including Central Package Management versions resolved from `Directory.Packages.props` local properties, `<Import>` chains, and `VersionOverride`; excluding compile-time analyzer packages `SPTushonka.Analyzers.*`, which follow EFT GameLibs versioning such as `1.3.5.1-*`, and unexpanded MSBuild property expressions such as `$(SptVersion)`) omits a version, uses an unconstrained wildcard (`*`), or specifies a `Major.Minor` range outside `5.0.*`.
- **Why it breaks in SPT 5.0 IL2CPP:** `SPTushonka.PrePatch` validates compiled assembly reference versions before `IL2CPPChainloader` runs and blocks client plugins whose `SPTushonka.*` `Major.Minor` version does not match the running SPT `5.0` client.

**Before:**
```xml
<PackageReference Include="SPTushonka.Modules" Version="*" />
```

**After:**
```xml
<PackageReference Include="SPTushonka.Modules" Version="5.0.*" PrivateAssets="all" />
```

---

### LEGACY_SPT_GUID
**Legacy `com.spt.*` or `com.aki.*` plugin GUID literal must be migrated to `com.sptushonka.*`**
- **Category:** `Manifest` · **Severity:** `Warning` · **Certainty:** `ConfirmedTrap` · **Engine:** `Engine A (check-project / scan)`
- **Trigger:** Active C# string literals (respecting active `DefineConstants`) or XML manifest values in a discovered client project contain official first-party legacy SPT plugin GUID literals (`com.spt.{core,custom,singleplayer,debugging,prepatch}` or `com.aki.*` equivalents, case-insensitive; third-party mod GUIDs starting with `com.spt.` are ignored, and `scan` deduplicates hits already covered by `SPTIL003` on the same `[BepInDependency]` line without swallowing later lines).
- **Why it breaks in SPT 5.0 IL2CPP:** SPT 5.0 renamed its core client plugin GUIDs to `com.sptushonka.core`, `com.sptushonka.singleplayer`, `com.sptushonka.custom`, etc. Referencing `com.spt.*` in `[BepInDependency]` or `IL2CPPChainloader.Instance.Plugins` causes hard dependencies to fail load-order checks or report SPT as missing.

**Before:**
```csharp
public const string SptCoreGuid = "com.SPT.core";
```

**After:**
```csharp
public const string SptCoreGuid = "com.sptushonka.core";
```

---

### LEGACY_SPT_DATA_PATH
**Legacy `SPT_Data` or `Aki_Data` path literal moved to `SPT_Runtime` in SPT 5.0**
- **Category:** `Manifest` · **Severity:** `Warning` · **Certainty:** `ConfirmedTrap` · **Engine:** `Engine A (check-project / scan)`
- **Trigger:** Active C# string literals or XML manifest values in a discovered client project reference root-level `SPT_Data` or `Aki_Data` (excluding valid SPT 5.0 `SPT_Runtime/SPT_Data` joins such as `Path.Combine(root, "SPT_Runtime", "SPT_Data", ...)` and legacy fallback entries inside array/collection initializers whose earlier element already probes `SPT_Runtime/SPT_Data`).
- **Why it breaks in SPT 5.0 IL2CPP:** SPT 5.0 relocated the server and runtime folder tree from top-level `SPT/` / `SPT_Data/` into `SPT_Runtime/` (for example, `SPT_Runtime/user/` and `SPT_Runtime/SPT_Data/`). Hardcoded root-level `Path.Combine(Environment.CurrentDirectory, "SPT_Data", ...)` paths fail with `DirectoryNotFoundException`, and client mods should prefer `RequestHandler` HTTP routes over reading server files from disk directly so remote/headless Fika sessions continue to work.

**Before:**
```csharp
var profilesDir = Path.Combine(Environment.CurrentDirectory, "SPT_Data", "Server");
```

**After:**
```csharp
// Prefer RequestHandler HTTP endpoints for server data; if local runtime path is required:
var profilesDir = Path.Combine(Environment.CurrentDirectory, "SPT_Runtime", "SPT_Data", "Server");
```

---

### INTEROP_ASSEMBLY_SHADOW
**Plugin package, build output, or assembly reference collides with an assembly name shipped in `BepInEx/interop/`**
- **Category:** `Manifest` · **Severity:** `Error` · **Certainty:** `ConfirmedTrap` · **Engine:** `Engine A (check-project / scan)`
- **Trigger:** Detected across three Engine A surfaces on SPT 5.0 `net10.0` client mods:
  1. Deployed folder scans (`BepInEx/plugins/**`, recursively): any ECMA-335 `.dll` whose filename matches an assembly in `BepInEx/interop/*.dll` (`Error` for managed DLLs; `Warning` for redistributed IL2CPP interop copies). Renamed `AssemblyLoadContext` payloads that do not share an interop filename pass cleanly.
  2. Project `bin/` sibling scans & compiled IL2CPP `AssemblyRef` checks: managed (non-interop) colliding sibling `.dll`s in `bin/` (`Error`; interop copies from `<Reference>` without `Private=false` in `bin/` are ignored), or compiled IL2CPP assemblies (`BepInEx.Unity.IL2CPP` / `Il2CppInterop.Runtime`) holding a strong-named `AssemblyRef` (`PublicKeyToken` non-empty) against an unsigned `BepInEx/interop/*.dll` (`Error`; legacy 4.1 Mono DLLs are skipped).
  3. `.csproj` manifests (`net10.0` client projects only): direct `BepInEx/interop` `<Reference>` entries lacking `<Private>false</Private>` (`Warning`, honoring `<ItemDefinitionGroup>` and `<Reference Update ... Private="false" />`), `<None>` / `<Content CopyToOutputDirectory>` copying a colliding `.dll` (`Error`), or colliding `<PackageReference>`s (`Newtonsoft.Json`, `ZLogger`, `Utf8StringInterpolation`, `WebSocketSharp*`, plus direct and transitive `project.assets.json` / `<ProjectReference>` `--spt-dir` interop matches; `Error` when `CopyLocalLockFileAssemblies=true`, `Warning` on bare reference). Respects `ExcludeAssets="all"` / `compile;runtime`, `IncludeAssets` allowlists (`analyzers;build` skips; `compile`-only downgrades to `Warning`), exempted SPT platform packages (`BepInEx.*`, `SPTushonka.*`, `Il2CppInterop.*`, `EscapeFromTushonka.*`, `UnityEngine.Modules*`), and `ILRepack`/`ILMerge` (unless an explicit output copy exists); `PrivateAssets="all"` and `Costura.Fody` do not exempt.
- **Why it breaks in SPT 5.0 IL2CPP:** `BepInXDX` resolves assemblies by simple filename across `BepInEx/plugins/**` and `BepInEx/interop/`. On `BepInXDX <= be.102`, a managed plugin DLL such as `Newtonsoft.Json.dll` loads before `BepInEx/interop/Newtonsoft.Json.dll` and crashes other mods expecting IL2CPP wrappers; on `>= be.103`, `BepInXDX` prioritizes `BepInEx/interop/`, logs `Ignored ...`, and forces the offending mod onto incompatible IL2CPP wrappers.

**Before:**
```xml
<ItemGroup>
  <PackageReference Include="Newtonsoft.Json" Version="13.0.3" />
  <None Include="libs\Newtonsoft.Json.dll" CopyToOutputDirectory="PreserveNewest" />
</ItemGroup>
```

**After:**
```xml
<!-- Use System.Text.Json or EFT's native Newtonsoft.Json interop wrapper from EscapeFromTushonka.GameLibs,
     or internalize the managed library with ILRepack / load a renamed payload in a custom AssemblyLoadContext. -->
```

---

### DUPLICATE_PLUGIN_GUID
**Two or more deployed BepInEx plugins declare the same `[BepInPlugin]` GUID**
- **Category:** `Manifest` · **Severity:** `Error` · **Certainty:** `ConfirmedTrap` · **Engine:** `Engine A (scan)`
- **Trigger:** Two or more non-abstract plugin classes across scanned compiled `.dll`s declare the same `[BepInEx.BepInPlugin]` GUID (case-insensitive), or a mod declares a GUID already owned by a core SPT module under `BepInEx/plugins/sptushonka/`.
- **Why it breaks in SPT 5.0 IL2CPP:** `BepInXDX` `IL2CPPChainloader` indexes plugins by GUID and skips duplicate entries at startup, leaving one mod silently unloaded or breaking `[BepInDependency]` resolution across the load order.

**Before:**
```csharp
[BepInPlugin("com.sptushonka.core", "MyMod", "1.0.0")]
public sealed class MyPlugin : BasePlugin { public override void Load() { } }
```

**After:**
```csharp
[BepInPlugin("com.author.mymod", "MyMod", "1.0.0")]
public sealed class MyPlugin : BasePlugin { public override void Load() { } }
```

---

### UNBUILT_PROJECT_ASSEMBLY
**No compiled output assembly was found on disk for project; compiled-IL checks were skipped**
- **Category:** `Environment` · **Severity:** `Info` · **Certainty:** `ManualCheck` · **Engine:** `Engine A (scan)`
- **Trigger:** `spt-il2cpp-doctor scan` discovered a client `.csproj`, ran XML manifest checks (`check-project`), in-memory Roslyn semantic checks (`SPTIL001`–`SPTIL035`, `SPTIL037`) when `net6.0`–`net10.0` IL2CPP references were restored, and (when `--spt-dir` is also supplied) source-level `MethodAddressToToken.db` (`SHARED_NATIVE_BODY`) and `.pdata` leaf (`SPTIL008`) patch checks, and found no target-framework-matching `<AssemblyName>.dll` under `bin/`, `Build/`, `.NET` `artifacts/bin/` (`UseArtifactsOutput` / `ArtifactsPath`), or resolved custom `<OutputPath>` / `<BaseOutputPath>` directories (stale `netstandard2.1` / `.NETFramework` binaries are skipped for `net6.0`–`net10.0` projects; if your build uses dynamic MSBuild output paths that cannot be resolved statically, pass the compiled `.dll` directly).
- **Why it matters in SPT 5.0 IL2CPP:** In-memory Roslyn analysis plus source-level `.db`/`.pdata` lookup catches C# source traps and folded/inlined patch targets even before your first build, while compiled-binary checks (`IlTargetResolver` IL body evaluation, compiled-IL `SPTIL023`–`035`/`SPTIL037` parity, and `diff-api`) inspect the compiled `.dll`. Build the project once and re-run `scan` before shipping.

**Before:**
```powershell
spt-il2cpp-doctor scan ./MyMod.csproj --spt-dir D:\SPT5.0
```

**After:**
```powershell
dotnet build ./MyMod.csproj -c Release
spt-il2cpp-doctor scan ./MyMod.csproj --spt-dir D:\SPT5.0
```

---

## Roslyn IDE Diagnostic Suppressors (`SPTSUP01`–`SPTSUP02`)

### SPTSUP01
**Suppress `BepInEx002` on `[BepInPlugin]` classes inheriting `BepInEx.Unity.IL2CPP.BasePlugin`**
- **Suppressed Diagnostic:** `BepInEx002` (`BepInEx.Analyzers`) · **Engine:** `Engine B (DiagnosticSuppressor)`
- **Trigger:** `BepInEx.Analyzers` reports `BepInEx002` on a `[BepInPlugin]` class that already inherits `BepInEx.Unity.IL2CPP.BasePlugin`.
- **Why it exists:** Legacy versions of `BepInEx.Analyzers` check only for Mono `BepInEx.BaseUnityPlugin` and offer a CodeFix that breaks IL2CPP plugins (`SPTIL001`). `SPTSUP01` automatically silences `BepInEx002` when `BasePlugin` is used correctly.

```csharp
[BepInPlugin("com.author.mymod", "MyMod", "2.0.0")]
public sealed class MyPlugin : BasePlugin // BepInEx002 automatically suppressed by SPTSUP01
{
    public override void Load() { }
}
```

---

### SPTSUP02
**Suppress `IDE0051` on SPT `ModulePatch` callbacks and injected Unity messages**
- **Suppressed Diagnostic:** `IDE0051` (Remove unused private members) · **Engine:** `Engine B (DiagnosticSuppressor)`
- **Trigger:** Roslyn reports `IDE0051` on a private method decorated with `[PatchPrefix]`, `[PatchPostfix]`, `[PatchFinalizer]`, or `[PatchReverse]`, or on a Unity message callback (`Awake`, `Start`, `Update`, `FixedUpdate`, `LateUpdate`, `OnEnable`, `OnDisable`, `OnDestroy`, `OnGUI`, `OnAnimatorMove`, `OnAudioFilterRead(Il2CppStructArray<float>, int)`, etc.) declared on a managed `Il2CppObjectBase` subclass.
- **Why it exists:** Both `ModulePatch` and Unity's IL2CPP player loop invoke these private methods dynamically via reflection or `ClassInjector` trampolines. `SPTSUP02` prevents Visual Studio and Rider from dimming them as dead code or offering destructive "Remove unused member" quick-fixes.

```csharp
internal sealed class PlayerInitPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(Player), nameof(Player.Init));

    [PatchPostfix]
    private static void Postfix(Player __instance) // IDE0051 automatically suppressed by SPTSUP02
    {
    }
}
```
