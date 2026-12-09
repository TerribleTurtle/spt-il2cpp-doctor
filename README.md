# spt-il2cpp-doctor

Read-only `.NET 10` porting doctor for migrating Single Player Tarkov (SPT) `4.1` Mono client mods to SPT `5.0` Unity 6 IL2CPP.

`spt-il2cpp-doctor` uses a two-engine architecture requiring zero game execution, zero MSBuild workspace or `MetadataLoadContext`, zero network calls, and only standard `nuget.org` packages to build, install, or test:

- **Engine A (`SptIl2CppDoctor.Cli` + `SptIl2CppDoctor.Core`, `net10.0`):** Audits `.sln`/`.slnx`/`.csproj`/`nuget.config` manifests via pure XML/text scanning, inspects compiled `4.1` or `5.0` mod `.dll` assemblies via `System.Reflection.Metadata` and `System.Reflection.PortableExecutable` (including bounded static `GetMethods()` LINQ predicate and `GetNestedTypes()` loop patch resolution), and anchors obfuscated `4.1` symbols to `5.0` targets.
- **Engine B (`SptIl2CppDoctor.Analyzers`, `netstandard2.0`):** Runs live inside Visual Studio, Rider, `dotnet build`, and `spt-il2cpp-doctor scan` on `net10.0` client mods (self-gating strictly on `BepInEx.Unity.IL2CPP`) to catch C# semantic traps (`SPTIL001`–`SPTIL017`) and suppress broken Mono/dead-code IDE warnings (`SPTSUP01`–`SPTSUP02`).

## Requirements

- `.NET 10.0` SDK (`10.0.100` or newer)
- Optional local SPT `5.0` directory (`--spt5-dir`) for full interop signature, `[InlinedInto]`, `MethodAddressToToken.db` shared-RVA, `GameAssembly.dll` `.pdata` leaf-inlining, binary API diff, and un-restored Roslyn `scan` checks
- Optional local SPT `4.1` directory (`--spt4-dir`) paired with `--spt5-dir` for `map-symbols` cross-version symbol anchoring

## Installation & Removal

Both packages depend strictly on `nuget.org` (never requiring `nuget.sp-tushonka.com` to install) and never write to or modify your SPT game directory.

### Global CLI Tool (`SptIl2CppDoctor.Cli`)

```powershell
# Install (append --prerelease for 0.1.0-preview builds)
dotnet tool install --global SptIl2CppDoctor.Cli

# Uninstall cleanly
dotnet tool uninstall --global SptIl2CppDoctor.Cli
```

### Roslyn IDE Analyzer (`SptIl2CppDoctor.Analyzers`)

Add the analyzer package (mapped via your `nuget.org` `*` wildcard if using `packageSourceMapping`; use `0.1.0-preview` during preview releases) or reference the project directly in an SPT `5.0` client-mod `.csproj`:

```xml
<ItemGroup>
  <PackageReference Include="SptIl2CppDoctor.Analyzers" Version="0.1.0" PrivateAssets="all" />
</ItemGroup>
```

To remove the analyzer cleanly, delete the `<PackageReference Include="SptIl2CppDoctor.Analyzers" ... />` entry from your `.csproj` (`DevelopmentDependency` / `PrivateAssets="all"` ensures `SptIl2CppDoctor.Analyzers.dll` is never copied into your mod's build output or `BepInEx/plugins` folder).

## Build, Test, and Pack from Source

```powershell
dotnet build -warnaserror
dotnet test --no-build
dotnet pack
```

All unit tests pass offline in CI without `--spt4-dir` or `--spt5-dir` using synthetic manifests, ECMA-335 PE assemblies, `.pdata`, `MethodAddressToToken.db`, and in-memory Roslyn compilation fixtures. When `SPT5_DIR` / `D:\SPT5.0` (plus optional `SPT4_DIR` / `D:\SPT`, `GAMELIBS_REF_DIR` / local NuGet `EscapeFromTushonka.GameLibs` cache, and `FIKA_SOURCE_DIR`) are present locally, opt-in corpus tests also verify zero false positives across shipped SPT `5.0` modules, `GameLibs` reference stubs, and real mod projects (set `$env:SPT_DOCTOR_SKIP_LOCAL_CORPUS="1"` to run CI-only fixtures locally).

## Privacy & Security

`spt-il2cpp-doctor` is 100% free, open-source (`MIT`), unobfuscated, and strictly read-only:

- **Zero file mutations:** No command modifies `.cs` sources, `.csproj` manifests, `nuget.config`, or SPT/EFT installation files.
- **Zero network calls:** Neither the CLI nor the Roslyn analyzer performs telemetry, update checks, or outbound HTTP requests.

## CLI Usage

All CLI commands stream reports to `stdout` (`spt-il2cpp-doctor <command>` when installed as a global tool, or `dotnet run --project src/SptIl2CppDoctor.Cli -- <command>` from source):

```powershell
# Unified Engine A + Engine B pass: chains check-project + check-patches + diff-api + in-memory Roslyn SPTIL001-SPTIL017
spt-il2cpp-doctor scan <path> [--spt5-dir <dir>] [--format text|json|sarif] [--fail-on error|warn|none]

# Audit .sln/.slnx/.csproj, nuget.config packageSourceMapping, PrePatch version gates, GUIDs, and runtime paths
spt-il2cpp-doctor check-project <sln-or-csproj-or-dir> [--spt5-dir <dir>] [--format text|json|sarif] [--fail-on error|warn|none]

# Audit Harmony and ModulePatch targets for IL2CPP detour traps
spt-il2cpp-doctor check-patches <dll-or-dir> [--spt5-dir <dir>] [--format text|json|sarif] [--fail-on error|warn|none]

# Diff compiled 4.1 or 5.0 mod references against SPT 5.0 assemblies
spt-il2cpp-doctor diff-api <dll-or-dir> --spt5-dir <dir> [--format text|json|sarif] [--fail-on error|warn|none]

# Anchor 4.1 method_N / smethod_N / vmethod_N and *_PDM_N local-function candidates to SPT 5.0 symbols
spt-il2cpp-doctor map-symbols <symbol-or-dll> --spt4-dir <dir> --spt5-dir <dir> [--format text|json]

# Print CLI usage or tool version
spt-il2cpp-doctor --help
spt-il2cpp-doctor --version
```

### Exit Codes

- `0` — Command completed without breaching `--fail-on` (defaults to `error`; `map-symbols` always exits `0` on valid inputs)
- `1` — One or more diagnostics met or exceeded `--fail-on`
- `2` — Invalid CLI arguments, missing input path, or unreadable manifest/PE file (`stderr`)

## Roslyn Analyzer Self-Gating (`SptIl2CppDoctor.Analyzers`)

Every analyzer and `DiagnosticSuppressor` in `SptIl2CppDoctor.Analyzers` self-gates on whether the compilation references `BepInEx.Unity.IL2CPP`, staying completely dormant on SPT server projects, Mono `4.1` projects, and shared plain-`.NET` libraries. Active analyzers cover `BasePlugin` lifecycle and `[BepInDependency]` SemVer range checks (`SPTIL001`–`SPTIL003`), static `ModulePatch.GetTargetMethod()` and `[HarmonyPatch]` IL2CPP detour safety (`SPTIL004`–`SPTIL009`), `ClassInjector` constructor/export safety (`SPTIL010`–`SPTIL012`, `SPTIL017`) and IL2CPP cast/pattern boundary checks (`SPTIL013`), subtle runtime footguns covering generic `AddDisposable<T>` delegate binding, non-blittable struct wrapper `.Clone()` box aliasing, and native-Newtonsoft `Il2Cpp*Field` serialization (`SPTIL014`–`SPTIL016`), and false-positive IDE suppressors (`SPTSUP01`–`SPTSUP02`) against both full `BepInEx/interop` assemblies and `EscapeFromTushonka.GameLibs` reference stubs.

## Certainty & Confidence Classifications

### Three-Tier CLI Certainty Labels (`text`, `json`, OASIS `sarif` `v2.1.0`)

| Certainty | Meaning |
| :--- | :--- |
| `ConfirmedTrap` | Proven build/load break, runtime crash, silent detour bypass, native memory corruption, or missing `5.0` target |
| `ManualCheck` | Hard static-analysis boundary (non-constant runtime reflection, `*_PDM_*` local-function native names, unbuilt project output, or omitted `--spt5-dir` artifacts) |
| `ApiDiffHandoff` | EFT `0.16.9` to `1.3.5.1` / SPT `4.1` to `5.0` type relocation, removed API, or legacy Mono framework reference |

### Symbol Mapping Confidence Bands (`map-symbols`)

`map-symbols` accepts a `Namespace.Type.Method` symbol (such as `EFT.LocalGame.smethod_8`), a whole `Namespace.Type`, or a compiled `4.1` `.dll` / directory, and classifies each entry into four deterministic bands without silently guessing:

| Band | `bestMatch` | Meaning |
| :--- | :--- | :--- |
| `High` | Populated | Deterministic `MethodDef` neighbor-anchor and normalized IL2CPP signature match (or unique `*_PDM_N` signature inside anchor window) |
| `Medium` | Populated | Unique leading candidate with cross-version parameter drift or positional tie-break among non-local methods |
| `Ambiguous` | `null` | Two or more `5.0` methods (or identical-signature `*_PDM_N` local functions) compete inside the neighbor window; inspect `candidates` |
| `Unmatched` | `null` | Source type/method is missing, shares zero method anchors, or has an empty bounded `5.0` neighbor interval |

## Diagnostic Rules

| Rule ID | Surface | Severity | Certainty | Trigger |
| :--- | :--- | :--- | :--- | :--- |
| `SPTIL001` | Roslyn IDE / CLI `scan` | `Error` | `ConfirmedTrap` | `[BepInPlugin]` class inherits Mono `BaseUnityPlugin` (resolved or unresolved) instead of `BepInEx.Unity.IL2CPP.BasePlugin` |
| `SPTIL002` | Roslyn IDE / CLI `scan` | `Error` | `ConfirmedTrap` | `BasePlugin` subclass declares stranded Unity `MonoBehaviour` callbacks (`Awake`, `Start`, `Update`, `FixedUpdate`, `LateUpdate`, `OnGUI`, `OnDestroy`, `OnEnable`, `OnDisable`) |
| `SPTIL003` | Roslyn IDE / CLI `scan` | `Warning` | `ConfirmedTrap` | `[BepInDependency]` uses a bare exact-match or 4-part `System.Version` string without a 3-part SemVer range operator (`>=`, `^`, `~`, `*`, ` - `, `||`), or uses a legacy `com.spt.*` / `com.aki.*` GUID |
| `SPTIL004` | Roslyn IDE / CLI `check-patches` / CLI `scan` | `Error` | `ConfirmedTrap` | Removed `[PatchTranspiler]`, `[PatchILManipulator]`, `[PatchReverse]`, or `[HarmonyTranspiler]` / `[HarmonyILManipulator]` / `[HarmonyReversePatch]` on an IL2CPP target |
| `SPTIL005` | Roslyn IDE / CLI `check-patches` / CLI `scan` | `Error` | `ConfirmedTrap` | Harmony `___fieldName` triple-underscore field injection on an IL2CPP property-backed wrapper |
| `SPTIL006` | Roslyn IDE / CLI `check-patches` / CLI `scan` | `Error` | `ConfirmedTrap` | Patch parameter (`__instance`, `__result`, `__N`, or named/`[HarmonyArgument]` param) uses managed `System.*` where target expects `Il2CppSystem.*`, declares `__result` on a `void` target, or violates wrapper/generic assignability |
| `SPTIL007` | Roslyn IDE / CLI `check-patches` / CLI `scan` | `Error` | `ConfirmedTrap` | Target resolves to a synthetic `[OverloadResolutionPriority(-1)]` overload or unpatchable `NativeFieldInfoPtr_*` / `NativeFieldOffset_*` field accessor (including moved `<EventName>Field` properties, while excluding `NativeInterfaceMethodInfoPtr_*` explicit-interface accessors and reference-only stubs) |
| `SPTIL008` | Roslyn IDE / CLI `check-patches` / CLI `scan` | `Warning` | `ConfirmedTrap` | Target is AOT-inlined (`[InlinedInto]` with `Count > 0` or `DirectCalls == 0`, preferring `EFT`/game callers and warning against hooking global `UnityEngine.*` / `System.*` / `Il2CppSystem.*` `ForwardsTo` targets) or, in CLI `check-patches`, an unmarked `CallerCount == 0` leaf function absent from `GameAssembly.dll` `.pdata` |
| `SPTIL009` | Roslyn IDE / CLI `check-patches` / CLI `scan` | `Warning` | `ConfirmedTrap` | Target is a generic method or declared on a reference-type generic IL2CPP class sharing one native body |
| `SPTIL010` | Roslyn IDE / CLI `scan` | `Error` | `ConfirmedTrap` | Non-abstract managed `Il2CppObjectBase` subclass lacks a `public T(IntPtr)` constructor forwarding its pointer to `base(ptr)` |
| `SPTIL011` | Roslyn IDE / CLI `scan` | `Warning` | `ConfirmedTrap` | Managed `Il2CppObjectBase` constructor allocates via `ClassInjector.DerivedConstructorPointer<T>()` on a native base with constructors without calling `ClassInjector.InvokeBaseConstructor(this, ...)` |
| `SPTIL012` | Roslyn IDE / CLI `scan` | `Error` | `ConfirmedTrap` | Unhidden (`[HideFromIl2Cpp]`) `Il2CppObjectBase` instance method, explicit interface implementation, or property/event accessor exports a broken generic, by-ref-return, or closed-generic-managed signature, or targets an IL2CPP/Unity callback slot using unsupported managed types (`Task`, `Span<T>`, `in`/`out`/`ref` non-IL2CPP structs, managed delegates/collections/arrays, or wrapper types lacking `public (IntPtr)`) |
| `SPTIL013` | Roslyn IDE / CLI `scan` | `Error` | `ConfirmedTrap` | C# `is`, `as`, or pattern `switch`/`case`/recursive pattern crosses from `Il2CppObjectBase`/`IIl2CppObjectBase` to a generic IL2CPP instantiation, `Il2CppArrayBase<T>`, boxed primitive/enum/blittable struct (`.Unbox<T>()`), or unimplemented `UnsealClasses` / unbridged `IDictionary` interface (`.TryCast<T>()`) |
| `SPTIL014` | Roslyn IDE / CLI `scan` | `Warning` | `ConfirmedTrap` | Generic `AddDisposable<T>(T)` binds `T` to a managed delegate or natural-type `System.Action` lambda (outranking `[OverloadResolutionPriority(-1)]` overloads) instead of `AddDisposable(Il2CppSystem.Action)` |
| `SPTIL015` | Roslyn IDE / CLI `scan` | `Warning` | `ConfirmedTrap` | Copied non-blittable IL2CPP struct wrapper (`Il2CppSystem.ValueType` subclass other than `Nullable<T>` or `Enum`) is mutated in the same method without calling `.Clone()`, mutating the shared native heap box |
| `SPTIL016` | Roslyn IDE / CLI `scan` | `Warning` | `ConfirmedTrap` | Managed subclass of an EFT native-Newtonsoft serialized model (`BaseInventoryCommand` / `CommandWithOwner`, `Condition`, `ItemTemplate`, `Hideout.Requirement`, `DialogAction`, `DialogCondition`, `BackendDialogNodeConditionData`) declares a plain C# field or auto-property instead of `Il2CppStringField`, `Il2CppValueField<T>`, or `Il2CppReferenceField<T>` |
| `SPTIL017` | Roslyn IDE / CLI `scan` | `Error` | `ConfirmedTrap` | Non-abstract managed `Il2CppObjectBase` subclass declares an explicit constructor chaining directly to a non-`IntPtr` base constructor (or passing a zero/default `IntPtr` or widened 32-bit `int` to a pointer constructor) instead of `ClassInjector.DerivedConstructorPointer<T>()`, allocating `BaseType.NativeClassPtr` without `InjectedClassData` or subclass overrides |
| `SHARED_NATIVE_BODY` | CLI `check-patches` / CLI `scan` | `Warning` | `ConfirmedTrap` | Target shares its native RVA in `MethodAddressToToken.db` with folded COMDAT methods |
| `MISSING_TARGET` | CLI `check-patches` / CLI `scan` | `Error` | `ConfirmedTrap` | Static patch target type or member does not exist in SPT `5.0` assemblies |
| `UNRESOLVED_DYNAMIC_TARGET` | CLI `check-patches` / CLI `scan` | `Info` | `ManualCheck` | Non-constant runtime `GetTargetMethod()` reflection or `*_PDM_*` local-function target requires startup log verification |
| `CI_DEGRADED_MODE` | CLI `check-patches` / CLI `scan` | `Info` | `ManualCheck` | Optional `--spt5-dir` interop assemblies were omitted; self-contained checks ran only |
| `TARGET_FRAMEWORK_MISMATCH` | CLI `check-project` / CLI `scan` | `Error` | `ConfirmedTrap` | Project omits `net10.0` or targets legacy `netstandard2.1` / `net472` |
| `NUGET_SOURCE_MAPPING` | CLI `check-project` / CLI `scan` | `Warning` | `ConfirmedTrap` | `nuget.config` omits `nuget.sp-tushonka.com` or fails to route SPT `5.0` package prefixes exclusively via `packageSourceMapping` |
| `SERVER_PACKAGE_TRAP` | CLI `check-project` / CLI `scan` | `Error` | `ConfirmedTrap` | Client mod references server-only `SPTushonka.Reflection` or `SPTarkov.*` instead of `SPTushonka.Modules` |
| `PREPATCH_VERSION_GATE` | CLI `check-project` / CLI `scan` | `Error` | `ConfirmedTrap` | `SPTushonka.*` package dependency version does not lock `Major.Minor` to installed SPT `5.0` (`SPTushonka.PrePatch` exit gate) |
| `LEGACY_SPT_GUID` | CLI `check-project` / CLI `scan` | `Warning` | `ConfirmedTrap` | Manifest or C# string literal uses legacy `com.spt.*` / `com.aki.*` GUID instead of `com.sptushonka.*` |
| `LEGACY_SPT_DATA_PATH` | CLI `check-project` / CLI `scan` | `Warning` | `ConfirmedTrap` | Manifest or C# string literal references legacy `SPT_Data` / `Aki_Data` directory instead of `SPT_Runtime` |
| `UNBUILT_PROJECT_ASSEMBLY` | CLI `scan` | `Info` | `ManualCheck` | Unified `scan` found no compiled `.dll` on disk for a scanned `.csproj` and ran manifest and C# source checks only |
| `MOVED_ASSEMBLY` | CLI `diff-api` / CLI `scan` | `Warning` | `ApiDiffHandoff` | Type moved out of `Assembly-CSharp.dll` into a split SPT `5.0` assembly (such as `PlayerEnums.dll` or `Diz.*.dll`) |
| `MISSING_TYPE` | CLI `diff-api` / CLI `scan` | `Error` | `ApiDiffHandoff` | Referenced game or Unity type was removed or renamed in SPT `5.0` |
| `MISSING_MEMBER` | CLI `diff-api` / CLI `scan` | `Error` | `ApiDiffHandoff` | Referenced method, field, or property no longer exists on the SPT `5.0` target type hierarchy |
| `LEGACY_FRAMEWORK` | CLI `check-project` / `diff-api` / `scan` | `Error` | `ApiDiffHandoff` | Project or assembly references Mono `BepInEx` 5, legacy `spt-*` / `SPT.*` packages, `BaseUnityPlugin`, `SPT.Common.Utils.Json`, or `EscapeFromTarkov_Data/Managed` |

### Roslyn Diagnostic Suppressors (`SptIl2CppDoctor.Analyzers`)

| Suppressor ID | Suppressed Rule | Purpose |
| :--- | :--- | :--- |
| `SPTSUP01` | `BepInEx002` | Suppresses false `BepInEx.Analyzers` `BaseUnityPlugin` inheritance warnings on valid `[BepInPlugin]` classes inheriting `BepInEx.Unity.IL2CPP.BasePlugin` |
| `SPTSUP02` | `IDE0051` | Suppresses false unused-private-member warnings on SPT `[PatchPrefix]` / `[PatchPostfix]` / `[PatchFinalizer]` methods and non-`[HideFromIl2Cpp]` Unity messages on `Il2CppObjectBase` subclasses |

## What This Tool Does Not Verify (Post-Scan Manual Checklist)

A clean static scan eliminates deterministic IL2CPP interop, detour, manifest, and type-boundary traps, but static analysis cannot replace in-raid runtime testing for the items below:

1. **Dynamic reflection targets (`UNRESOLVED_DYNAMIC_TARGET`):** Static `GetMethods()` LINQ predicates and `GetNestedTypes()` loops resolve deterministically when `--spt5-dir` is provided, but runtime/config-driven `GetTargetMethod()` queries and `Il2CppMethods.ByNativeName` `*_PDM_*` local functions still require checking `BepInEx/LogOutput.log` on game startup for `[Warning:Il2CppInterop]` notices.
2. **EFT `0.16.9` -> `1.3.5.1` gameplay & refactored types:** Reconcile behavioral changes in EFT `1.3.5.1` and the `730` removed or refactored `4.1` top-level types flagged under `ApiDiffHandoff` (`MISSING_TYPE`, `MISSING_MEMBER`, `MOVED_ASSEMBLY`).
3. **Unity 6 (`6000.5.48982`) AssetBundles & shaders:** Re-export custom `.bundle` files with Unity 6 shaders, retain loaded assets via `Il2CppAssets.KeepLoaded()`, and re-attach stripped managed `[SerializeField]` scripts in code.
4. **Formerly sealed IL2CPP base classes (`UnsealClasses`):** Native C++ game calls on variables statically typed as a formerly sealed class use direct non-virtual calls and exact class-pointer `is` checks; managed `override` methods only run when dispatched through a virtual ancestor or interface slot.
5. **Worker threads touching IL2CPP objects:** Any `Task.Run` or `ThreadPool` worker accessing `Il2CppObjectBase` wrappers must attach via `using (MainThread.AttachToIl2Cpp())` or marshal back via `MainThread.Post(...)`.
