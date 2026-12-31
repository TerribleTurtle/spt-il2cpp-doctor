# Changelog

All notable changes to `spt-il2cpp-doctor` are documented in this file.

The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and versions follow [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [1.6.3] - 2026-12-31

### Fixed
- **x64 `UNW_FLAG_CHAININFO` `.pdata` unwinding in `find --rva`:**
  - Unwound chained x64 `RUNTIME_FUNCTION` entries (`flags & 0x4`, `unwindRva & ~1u`, even-aligned `CountOfCodes`, depth cap `32`, zero-copy `PEMemoryBlock.GetReader` lookups, safe fallback on malformed/unmapped unwind data) in `PdataIndex` (exposing 4-arg `TryGetFunctionRange` and `ChainedEntryCount`), `InteropFinder`, and `FindReportRenderer`.
  - Split cold/chained `.pdata` chunks (such as `ItemManipulator.MovePathCheck`, `ItemSpecificationPanel.GetModLockedState`, and `Mod.CanBeMoved` on SPT 5.0.1) now resolve to their primary function start instead of being misreported as unknown `NativeSubroutine` entries while keeping `schemas/find.v1.schema.json` strictly unchanged (`offsetFromStart = null` for backward cold chunks).
- **`SPTIL031` coverage for Harmony `ref`/`out` non-blittable `ValueType` parameters & `__result`:**
  - Extended `SPTIL031` across Roslyn (`Il2CppNullValueTypeSetterAnalyzer`), `BatchFixer` CodeFix (`NullValueTypeSetterCodeFixProvider`), Engine A IL (`CompiledIlTrapAnalyzer.Wave4`), `DiagnosticDescriptors`, `RuleCatalog`, and [docs/RULES.md](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/docs/RULES.md) strictly for active Harmony/`ModulePatch` handlers (`[PatchPrefix/Postfix/Finalizer]`, `[HarmonyPrefix/Postfix/Finalizer]`, and convention `Prefix`/`Postfix`/`Finalizer` on `[HarmonyPatch]` types/methods).
  - Exempted non-patch methods, helper methods inside patch classes, `[PatchReverse]`/`[HarmonyReversePatch]`, `__state`, blittable structs, `Il2CppSystem.Enum`, and `Il2CppSystem.Object`, preserved `auto`/`defer` deferral of `default`/`default(T)` to upstream `SPT0103`, and differentiated runtime diagnostics for `__result` (downstream postfix/later-read NRE) vs `ref`/`out` parameters (`Il2CppObjectBaseToPtrNotNull` NRE or silent `TrampolineHelpers.CopyBoxedStructTo` dropped write-backs).
- **`SPTIL008` covered-caller handler-kind compatibility & upstream baseline refresh:**
  - Required compatible non-reverse handler kinds (`Prefix`, `Postfix`, `Finalizer`) for `SPTIL008` covered-caller suppression across Engine A and Engine B CLI scans so `Postfix`/`Finalizer`-only callers never suppress `Prefix` callees (and `Postfix`-only callers never suppress `Finalizer` callees).
  - Refreshed tracked upstream `Il2CppInterop` baseline commit SHAs in `tools/upstream-baseline.json`.

### Verification
- `621/621` unit tests passing (`dotnet build -c Release -warnaserror`, `dotnet test -c Release --no-build`, `dotnet pack -c Release --no-build` emitting `1.6.3` `Cli` and `Analyzers` packages), `LocalCorpusOracleTests` (`6/6` on `D:\SPT5.0.1`), `34/34` external corpus scorecard PASS (`0` crashes, `0` Tier-1 FPs), `0` edits across all 5 `schemas/*.v1.schema.json`, and `Microsoft.CodeAnalysis.CSharp.Workspaces` kept isolated to `SptIl2CppDoctor.CodeFixes`.

## [1.6.2] - 2026-12-29

### Changed
- **SPT 5.0.1 calibration severity & precision hardening:**
  - `SPTIL003`: kept default severity `Warning` while elevating hard-blocking `[BepInDependency]` entries on official `com.sptushonka.*` and legacy `com.spt.*`/`com.aki.*` GUIDs (bare/invalid version ranges or legacy GUIDs) to per-instance `Error` across Engine A and Engine B (third-party exact pins and `SoftDependency` entries remain `Warning`), and included the dependency GUID in version-only `SPTIL003` messages so multi-dependency plugins identify which dependency needs a SemVer range without changing `v1` JSON or `--baseline` keys.
  - `SPTIL008`: suppressed findings in CLI scans (`PatchSafetyAnalyzer` and `RoslynPatchDiscovery` across built and unbuilt projects, including built projects whose inlining callers are covered via imperative `Harmony.Patch(...)`) when `inlined.Count == callers.Count` (untruncated), every named caller resolves uniquely (no `sub_*` or ambiguous overloads), and the same mod assembly/project already applies a non-reverse patch to 100% of those callers (uncovered partial inlining stays `Warning`, and `RecommendedFix` now filters out already-patched callers with `(N of M already patched)`), and included resolved native `(RVA 0x...)` in compiled-DLL / built-project `PatchSafetyAnalyzer` `[InlinedInto]` messages (alongside `.pdata` fallback) when `MethodAddressToToken.db` is loaded to disambiguate overloaded targets while keeping `v1` JSON and `--baseline` keys unchanged.
  - `SPTIL010`: downgraded parameterless direct `UnityEngine.MonoBehaviour` / `ScriptableObject` subclasses (no explicit constructors anywhere in the managed chain) per-instance to `Warning` (matching upstream `SPT0301`), while keeping EFT game subclasses (such as `EFT.Player`), explicit-constructor classes, and unchained `(IntPtr)` constructors as `Error`.
  - `TARGET_FRAMEWORK_MISMATCH` & `NUGET_SOURCE_MAPPING`: downgraded modern CoreCLR TFMs (`net6.0`–`net9.0`, including OS suffixes such as `net8.0-windows`) to `Warning`, emitted accurate `NET{major}_0_OR_GREATER` / `NET{major}_0` defines, unblocked Roslyn scanning (including wildcard `BepInEx/interop` / `BepInEx/plugins/sptushonka` `<Reference>` paths and `project.assets.json` target fallback) when IL2CPP client references exist, and stopped `net6.0`–`net9.0` local-`<Reference>` projects from triggering false `NUGET_SOURCE_MAPPING` warnings; missing/legacy pre-`net6.0` TFMs remain `Error` and skip Roslyn.
  - `SHARED_NATIVE_BODY`: downgraded `SharedBodyGuardStatus.Win64SlotGuarded` per-instance to `Info` / `ManualCheck` across `PatchSafetyAnalyzer` and `RoslynPatchDiscovery`, keeping `PartiallyCheckable`, `Unguarded`, and `[SharedBody]` fallbacks as `Warning` / `ConfirmedTrap`.
- **CLI help & porting skill refresh:**
  - Updated CLI `--help` usage strings for `--redact-paths` and `1-3 hop` `[InlinedInto]` callers, refreshed [skills/spt-il2cpp-porting/SKILL.md](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/skills/spt-il2cpp-porting/SKILL.md), and bumped package and CLI versions to `1.6.2`.

### Fixed
- **Generic patch target helpers, null-guard throws, `SPTIL029`, & `SPTIL017` blind spots:**
  - Propagated `methodSpecGenericArgs`, generic declaring-type `MemberReference` arguments, and inherited generic `ModulePatch` base arguments via `TypeSig.Substitute` in Engine A (`IlTargetResolver`, `PatchSafetyAnalyzer`, `EcmaTypeSignature`), and lifted generic helper + null-guard `throw`/`return` limitations with recursive `typeof(...)` substitution in Engine B (`PatchTargetResolver`), while preserving safe open-generic degradation and never skipping `OpCodes.Throw` on `MissingMethodVal`.
  - Fixed Roslyn `SPTIL029` parity (`Il2CppInterfaceEqualityAnalyzer`) to unwrap explicit `(object)` upcasts on `IIl2CppObjectBase` interface operands (`(object)iface == concrete`, `ReferenceEquals((object)iface, concrete)`) while preserving explicit interface downcasts, null/default checks, `Equals()` `this`-fast-paths, and concrete `Il2CppObjectBase` exemptions.
  - Extended `SPTIL017` (`ClassInjectionAnalyzer`, `ClassInjectionBaseConstructorAnalyzer`) to flag `new Derived()` object creations invoking compiler-synthesized implicit parameterless constructors on non-abstract, non-generic, non-`[GameClass]` managed `Il2CppObjectBase` subclasses across all coexistence modes without double-firing on non-instantiated declarations.
- **`SPTIL009` shared-generic pool-poisoning guidance & upstream watch mapping:**
  - Removed misleading `SPTIL009` advice recommending `__instance` guards or `Il2CppObjectBase` + `.TryCast<T>()` as safe workarounds across Engine B (`HarmonyPatchSafetyAnalyzer`), Engine A (`PatchSafetyAnalyzer`), `RuleCatalog`, [docs/RULES.md](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/docs/RULES.md), and [skills/spt-il2cpp-porting/SKILL.md](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/skills/spt-il2cpp-porting/SKILL.md).
  - Documented that `Il2CppDetourMethodPatcher` calls `Il2CppObjectPool.Get<T>` on `Original.DeclaringType` before handlers run, poisoning the object pool cache for sibling instantiations, recommended patching a non-generic subclass/caller or attaching a helper `MonoBehaviour`, and noted waivers are safe only when no sibling instantiation reaches the shared body.
  - Mapped `Il2CppObjectPool.cs` (and its `Il2CppInterop:Runtime/Runtime` / `NuGet:Il2CppInterop.Runtime` fallbacks) to `SPTIL009` in `tools/refresh-upstream.ps1`.

### Verification
- `613/613` unit tests passing (`dotnet build -c Release -warnaserror`, `dotnet test -c Release --no-build`, `dotnet pack -c Release --no-build` emitting `1.6.2` `Cli` and `Analyzers` packages), `0` edits across all 5 `schemas/*.v1.schema.json`, and `Microsoft.CodeAnalysis.CSharp.Workspaces` kept isolated to `SptIl2CppDoctor.CodeFixes`.

## [1.6.1] - 2026-12-27

### Fixed
- **SPT 5.0.1 non-zero `[OverloadResolutionPriority]` parity across Engine A, Engine B, and `inspect`:**
  - Decoded exact `int? OverloadResolutionPriority` on `IndexedMethod` (keeping `HasNegativeOverloadPriority` strictly `< 0`, adding `HasNonZeroOverloadPriority` and `InteropAssemblyIndex.SyntheticOverloadPriorityCount`) so SPT 5.0.1's `[OverloadResolutionPriority(1)]` synthetic `CompositeDisposable.AddDisposable(System.Action)` adapter is classified as `UnpatchableSyntheticOverload`, flagged by `SPTIL007` and `SPTIL028`, and rendered with its exact `[OverloadResolutionPriority(1)]` tag in `inspect` text output while keeping all 5 locked `schemas/*.v1.schema.json` unchanged (`hasNegativeOverloadPriority` stays `< 0` in JSON).
  - Strictly gated non-zero `[OverloadResolutionPriority]` detection on generated IL2CPP wrappers across Engine A (`InteropInspector`, `PatchSafetyAnalyzer`, and per-base-walk `CompiledIlTrapAnalyzer.Wave3`) and Engine B (`HarmonyPatchSafetyAnalyzer`, `PatchTargetResolver`, and per-base-walk `Il2CppReflectionTypeArrayAnalyzer`) so mod-authored `Il2CppObjectBase` subclasses and BCL methods with `[OverloadResolutionPriority(1)]` produce zero false positives.
- **SPT 5.0.1 `inspect` & `SHARED_NATIVE_BODY` notes (`ManagedWrapperOrUnstripped` + `NativeInterfaceMethod`):**
  - Added a concise plugin-only detour caveat on `ManagedWrapperOrUnstripped` generated wrapper methods (excluding constructors/`.cctor`) and surfaced `Il2CppInterop 1.6.30+` per-class `VTableDetour` / unguarded shared-body interface refusal nuances in `inspect` notes and `SHARED_NATIVE_BODY` diagnostics across both `PatchSafetyAnalyzer` and `RoslynPatchDiscovery`.
- **Upstream watch commit-lag handling & SPT 5.0.1 baseline refresh:**
  - Refreshed `tools/upstream-baseline.json` and `README.md` to `SPTushonka.Modules` `5.0.1` and `BepInEx.Unity.IL2CPP` `6.0.0-be.106`.
  - Updated `tools/refresh-upstream.ps1` to track `Il2CppInteropUtils.cs`, `PluginOnlyMethodCheck.cs`, `VTableDetour.cs`, and `SHARED_NATIVE_BODY` on `Il2CppDetourMethodPatcher.cs`, and to accept either the published `.nuspec` commit or linked repo `HEAD` in `nugetAndGitCommit` mode when SPT bundles a newer matching-version build ahead of NuGet.
- **P0 release metadata & documentation parity fixes:**
  - Corrected stale `52`-rule counts to `53` in `SptIl2CppDoctor.Cli.csproj` and `.github/ISSUE_TEMPLATE/config.yml`, bumped package/doc versions to `1.6.1`, fixed 6 factual contradictions in [docs/RULES.md](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/docs/RULES.md) (`SPTIL030`, `SPT0103`, `SPTIL020`, `SPTIL021`, `MISSING_TARGET`, `UNBUILT_PROJECT_ASSEMBLY`) alongside SPT 5.0.1 notes (`SPTIL007`, `SPTIL014`, `SHARED_NATIVE_BODY`), and added dynamic rule-count parity tests in `RuleDocumentationAndSchemaParityTests`.

### Verification
- `597/597` unit tests passing (`dotnet build -c Release -warnaserror`, `dotnet test -c Release --no-build`, `dotnet pack -c Release --no-build` emitting `1.6.1` packages), live `D:\SPT5.0.1` `LocalCorpusOracleTests` (`5/5` passed, including `CompositeDisposable.AddDisposable(System.Action)` -> `[UnpatchableSyntheticOverload]` `[OverloadResolutionPriority(1)]`), `tools/refresh-upstream.ps1 -CheckOnly -Spt5Dir D:\SPT5.0.1` (`26/26` `UP_TO_DATE`), `0` edits across all 5 `schemas/*.v1.schema.json`, and `Microsoft.CodeAnalysis.CSharp.Workspaces` kept isolated to `SptIl2CppDoctor.CodeFixes`.

## [1.6.0] - 2026-12-27

### Added
- **Wipe-proof `diff-api` signature/field type-drift detection, caller provenance, & surviving overloads:**
  - Strict IL2CPP-gated type-drift detection in `BinaryApiDiffer` catches arity-preserving parameter, return, generic-arity, and real CLR field type changes across EFT / SPT updates (using structural normalized `FullName` matching with base/interface generic substitution so `MOVED_ASSEMBLY` relocations never cascade into false `MISSING_MEMBER` errors, never comparing field types against `NativeFieldInfoPtr_*`/`NativeFieldOffset_*`, and keeping 4.1 Mono DLLs arity-only to avoid `System.*`/`Il2CppSystem.*` false positives).
  - Lazy reverse caller lookup populates `SourceType` and `SourceMember` on `MISSING_TYPE`, `MOVED_ASSEMBLY`, `MISSING_MEMBER`, and legacy type-ref diagnostics (unwrapping `MethodSpecification` tokens, normalizing `async` state-machine callers, and falling back to base/interface/field/method metadata with zero overhead on clean assemblies and zero `v1` JSON schema changes).
  - `MISSING_MEMBER` `RecommendedFix` hints now list up to 3 deterministically sorted surviving same-name overloads (filtering synthetic `.ctor(IntPtr)` unless queried and de-prioritizing `[OverloadResolutionPriority(-1)]` adapters, with `(+N more)` when truncated).
- **Deployed `BepInEx/plugins/` hygiene & multi-DLL wipe-day summary (`53` total rules):**
  - Added IL2CPP-gated compiled-DLL `SPTIL003` (`[BepInDependency]` SemVer range and legacy `com.spt.*`/`com.aki.*` GUID checks) reusing `BepInDependencyAnalyzer` helpers and respecting Roslyn Engine B deduplication on built C# projects.
  - Added `DUPLICATE_PLUGIN_GUID` (`Manifest`, `Error`, `ConfirmedTrap`) to detect duplicate `[BepInPlugin]` GUIDs across deployed mod `.dll`s and collisions against core `BepInEx/plugins/sptushonka/` modules.
  - Separated `sptushonka/` core directories automatically when scanning a broader `BepInEx/plugins/` folder (with a transparent non-diagnostic header notice while still reading core GUIDs for collision checks; explicitly targeting `sptushonka/` still scans it normally).
  - Added a compact pre-`--limit` `Assemblies:` clean/broken summary line in text and Markdown reports on scans with `>= 2` compiled `.dll`s (excluding `ManualCheck` / `Info`-only notices such as `CI_DEGRADED_MODE`, attributing via canonical `AssemblyPath` then `AssemblyName`, and capping displayed broken DLLs to top 5 + `(+N more)` with zero `v1` JSON/SARIF schema diff).

### Changed
- Replaced hardcoded EFT `1.3.5.1` / `in SPT 5.0` target phrasing in `BinaryApiDiffer`, `RuleCatalog`, and [docs/RULES.md](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/docs/RULES.md) with version-agnostic target wording, and bumped package and CLI versions to `1.6.0`.

### Verification
- `592/592` unit tests passing (`dotnet build -c Release -warnaserror`, `dotnet test -c Release --no-build`, `dotnet pack -c Release --no-build`, compressed single-file `win-x64` smoke publish verified `1.6.0`), Draft 2020-12 JSON schema parity verified (`0` schema edits across all 5 `v1` schemas), 34-repo corpus scan clean (`0` crashes, `0` new SPT 5.0 hits, `0` SPT 5.0 `diff-api` hits across 12 real compiled SPT 5.0 DLLs + 8 deployed `BepInEx/plugins/` DLLs), and `Microsoft.CodeAnalysis.CSharp.Workspaces` kept isolated to `SptIl2CppDoctor.CodeFixes`.

## [1.5.0] - 2026-12-27

### Added
- **Offline `find` command & interior crash-offset RVA symbolication (`schemas/find.v1.schema.json`):**
  - `find <query>` streams `BepInEx/interop/*.dll` via transient `PEReader` metadata readers (without loading native maps) to search type `FullName` and type-level `[ObfuscatedName]` (`GClass*` / `Class*`) substrings case-insensitively.
  - `find --rva <addr>` accepts `0xHEX`, plain hex, `sub_<HEX>`, `GameAssembly.dll+0xHEX`, and `GameAssembly+0xHEX` (with an explicit note when a full `0x7FF...` virtual address is pasted) and resolves crash offsets in `O(log N)` across `MethodAddressToToken.db` and `GameAssembly.dll` `.pdata` into four explicit match kinds: `Exact`, `PdataFunctionStart`, `NativeSubroutine` (preventing false attribution of native C++ `.pdata` ranges to earlier managed methods), and `ApproximateFloor`.
- **`inspect` power upgrades (`schemas/inspect.v1.schema.json` additive optional fields):**
  - `--filter <substring>` (case-insensitive match across method `Name`, `Signature`, and `ObfuscatedName`), `--patchable-only` (strict `Patchable` filter), and additive `summary.omittedByFilter` preserving the method count partition invariant while keeping default JSON output unchanged.
  - Root-level `nestedTypes` under `--members` (including closure and state-machine nested types) and bounded post-slice `--caller-depth <1..3>` recursive `[InlinedInto]` caller trees (`64`-node per-method / `256`-node per-report budgets with diamond re-visit markers).
  - Inherited-member `BaseChain` guidance (with an explicit `SPTIL035` warning), native-first overload listings on parameter-list mismatches, and copy-paste query normalization (Rider `M:`/`T:`/`P:`/`F:` and `.#ctor`, C# stack-trace `at ...` / modifier / return-type prefixes, C++ `::`, Harmony `:`, and dnSpy `/` nested-type separators while preserving file-path hints).
- **Portable baselines, scan triage & daily C# workflow parity:**
  - `--baseline <prev-report.json>` filters known `doctor-report.v1` findings via a line-shift-resilient multiset key before slicing and threshold gating (`BASELINE CLEAN`, overlap-guarded against `-o`/`--out` and `--sarif`, rejecting truncated baselines).
  - `--exclude-rule <ids>` (mutually exclusive with `--rule`) and a pre-limit `Rules:` count breakdown in text and Markdown reports.
  - Post-build `.NET` `artifacts/bin/` (`UseArtifactsOutput` / `ArtifactsPath`) and custom `<OutputPath>` / `<BaseOutputPath>` compiled-DLL discovery, non-diagnostic header notices when `.cs`/`.csproj` sources are newer than the scanned `.dll`, active imperative `Harmony.Patch(...)` source checks alongside built `.dll`s, and `FilePath:Line:Column` source-location backfilling on built-project `SHARED_NATIVE_BODY`, `MISSING_TARGET`, and `UNRESOLVED_DYNAMIC_TARGET` findings.
  - Inline `[SuppressMessage("SptIl2CppDoctor", "SHARED_NATIVE_BODY"|"UNRESOLVED_DYNAMIC_TARGET")]` waivers evaluated from in-memory Roslyn compilations across both built and unbuilt project scans.
  - Opt-in `--redact-paths` across `scan`, `check-project`, `check-patches`, `diff-api`, `inspect`, `find`, and `map-symbols` (computing SARIF `partialFingerprints` before redaction and keeping redacted SARIF URIs RFC 3986-valid), plus SARIF `invocations[0].properties` caution metadata (`checkScopeState`, `suppressedInSourceCount`, `filteredOutDiagnostics`, `upstreamBaselineDrift`).
- **Self-teaching CLI UX, docs, issue templates & release trust:**
  - Smart `--spt-dir .../BepInEx` root normalization, SPT 4.1 Mono vs. unlaunched SPT 5.0 install detection hints, `RuleCatalog` `Did you mean:` typo suggestions on `explain`/`--rule`/`--exclude-rule`, actionable `Next:` footers, top-level `--help` Quick Start, and an unhandled-exception crash boundary.
  - Rider (`$SelectedText$`) / Visual Studio (`$(CurText)`) External Tool and degraded-CI GitHub Actions SARIF setup in [README.md](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/README.md), `.github/ISSUE_TEMPLATE/config.yml` + optional scope/coexistence fields in `bug-report.yml`, `<PackageReleaseNotes>` in `Directory.Build.props`, `-p:ContinuousIntegrationBuild=true` + inner `spt-il2cpp-doctor.exe` SLSA attestation in `.github/workflows/release.yml`, and isolated-temp `spt-il2cpp-doctor.exe` VirusTotal/SHA-256 + always-on SLSA/SmartScreen verification notes in `.github/scripts/update-vt-notes.ps1`.

### Changed
- Surface computed Win64 `SharedBodyGuard` verdicts (`Win64SlotGuarded`, `PartiallyCheckable`, `Unguarded`, guarding `.db`-absent `[SharedBody]` fallbacks as `NotApplicable`) directly in `scan` `SHARED_NATIVE_BODY` diagnostic messages, tighten NuGet `<Description>` summaries in `SptIl2CppDoctor.Cli` and `SptIl2CppDoctor.Analyzers`, and bump package and CLI versions to `1.5.0`.

### Fixed
- Prevent scoped `[assembly: SuppressMessage(..., Scope = ..., Target = ...)]` attributes from globally suppressing patch diagnostics across unrelated members in the assembly.

### Verification
- `586/586` unit tests passing (`dotnet build -c Release -warnaserror`, `dotnet test -c Release --no-build`, `dotnet pack -c Release --no-build`, compressed single-file `win-x64` Engine B smoke publish verified `1.5.0`), Draft 2020-12 JSON schema parity verified (`doctor-report`, `symbol-mapping`, `inspect`, `find`, `explain`), and `Microsoft.CodeAnalysis.CSharp.Workspaces` kept isolated to `SptIl2CppDoctor.CodeFixes`.

## [1.4.0] - 2026-12-26

### Added
- Six new SPT 5.0 IL2CPP rules (`52` total rules, `36` Roslyn rules, `10` IDE CodeFixes) across both compiled-DLL and C# source analysis:
  - `SPTIL031` (`RuntimeFootgun`, `Error`, + `Alt+Enter` `new T()` CodeFix): flags `null` or `default` assigned to instance `[FieldAccessor]` or `Il2CppReferenceArray<T>` / `Il2CppArrayBase<T>` `Il2CppSystem.ValueType` setters (exempts static `[FieldAccessor]` setters; defers `default` to upstream `SPT0103` in `auto`/`defer` while keeping `null` active).
  - `SPTIL032` (`ClassInjection`, `Error`): flags plain managed classes implementing `IIl2CppObjectBase` interfaces without inheriting `Il2CppObjectBase`.
  - `SPTIL033` (`Threading`, `Warning`): flags C# `lock` and `System.Threading.Monitor` calls on `Il2CppObjectBase` or `IIl2CppObjectBase` wrappers.
  - `SPTIL034` (`Reflection`, `Warning`): flags unfiltered `GetConstructors()` / `AccessTools.GetDeclaredConstructors()` (`.Single()`, `.First()`, `[0]`) on generated `Il2CppObjectBase` wrappers that collide with synthetic `T(IntPtr)` constructors.
  - `SPTIL035` (`Patching`, `Error`): flags Harmony and `ModulePatch` targets resolving inherited non-overridden members where `ReflectedType != DeclaringType` (exempts `.GetDeclaredMember()`, `DeclaredMethod`, `DeclaredProperty`, `GetDeclaredProperty`, `BindingFlags.DeclaredOnly`, overrides, and `private`/non-`FlattenHierarchy` static base members).
  - `SPTIL037` (`Patching`, `Warning`): flags `[PatchPrefix]` / `[HarmonyPrefix]` handlers returning `false` on `Il2CppSystem.Collections.IEnumerator` coroutine targets without assigning `ref __result`.
- Synthetic `T(IntPtr)` constructor detection in `SPTIL007` (active in `auto`/`defer`) and `UnpatchableSyntheticOverload` verdicts in `inspect`.
- Deeper `SPTIL018` checks: traverses managed DTO members up to depth 4 (honoring `[JsonIgnore]`, `[JsonConverter]`, `[JsonInclude]`, and `[JsonProperty]`), and flags unconfigured generated Unity math structs and `System.Text.Json` `IntPtr`/`UIntPtr` serialization.
- Unbuilt-source binary patch checks: when `--spt-dir` is supplied on an unbuilt `net10.0` project, `scan` now runs `SHARED_NATIVE_BODY`, `.pdata` `SPTIL008` leaf-inlining, and `UNRESOLVED_DYNAMIC_TARGET` checks directly from C# source with exact `FilePath:Line:Column` locations.
- Expanded C# patch target resolution: supports inherited `GetTargetMethod()` (including `GetType().GetCustomAttribute<T>()`, generic base `typeof(T)`, and property overrides), 1-hop `Type.GetInterfaceMap`, LINQ `GetDeclaredMethods(...).First(...)` / `GetMethods().Where(...)` predicates, static external `AccessTools.TypeByName(...)` soft-dependency targets, and imperative `Harmony.Patch(...)` calls.
- Maintainer tools: added per-rule hit breakdowns and `-BaselineJson` deltas to `tools/run-corpus-scorecard.ps1`, and mapped drifted upstream files to affected Doctor rule IDs in `tools/refresh-upstream.ps1`.

### Fixed
- `SPTIL005`: flag all-digit `___0` field-by-index lookups on non-blittable IL2CPP wrapper classes while keeping real CLR field indices on blittable structs allowed (`0Harmony 2.16.1` parity).
- Deduplication and `#pragma` / `[SuppressMessage]` waivers: wired `SPTIL035`, `SPTIL037`, inherited `GetTargetMethod()`, and unbuilt `.pdata` `SPTIL008` into source/DLL deduplication and source-suppression propagation, and clarified `UNBUILT_PROJECT_ASSEMBLY` coverage wording when IL2CPP references are unrestored.
- Compiled-DLL parity with C# source rules: normalized omitted/`null` constructor `Type[]` arguments to parameterless `.ctor()` (`SPTIL007`), preserved `BindingFlags`/`DeclaredOnly`, `GetDeclaredMember()`, and `GetTypeInfo()` on property targets (`SPTIL035`), honored `GetConstructors(BindingFlags)` `Public|Instance` bits, `AccessTools.GetDeclaredConstructors(..., searchForStatic: true)`, and `Il2CppObjectBase` exclusion (`SPTIL034`), stopped `SPTIL031` from walking base types on `new` shadowing properties, and excluded `const` fields on blittable structs (`SPTIL005`).
- Patch resolution, CodeFixes, and scripts: added 5-parameter HarmonyX `HarmonyMethod` constructor support and block-nested imperative `Harmony.Patch` local tracking, stripped outer `#nullable enable` `?` annotations in `SPTIL031` `new T()` CodeFixes, guarded sparse baseline JSONs and classified zero-sum moves as `SHIFTED` in `tools/run-corpus-scorecard.ps1`, and matched exact upstream filenames in `tools/refresh-upstream.ps1`.
- Documentation: refreshed `SPTIL010` notes for `Il2CppInterop 1.6.30` and updated `UNBUILT_PROJECT_ASSEMBLY` descriptions across `docs/RULES.md`, `CONTRIBUTING.md`, `RuleCatalog`, and report headers.

### Verification
- `569/569` unit tests passing (`dotnet build -c Release -warnaserror`, `dotnet test -c Release --no-build`, `dotnet pack -c Release --no-build`, single-file `win-x64` publish verified `1.4.0`), real-upstream coexistence verified against cached `SPTushonka.Analyzers.IL2CPP` `1.3.5.1-48982.8`, `tools/refresh-upstream.ps1 -CheckOnly` (`22/22` `UP_TO_DATE`), no breaking edits to `schemas/*.v1.schema.json`, `Microsoft.CodeAnalysis.CSharp.Workspaces` kept isolated to `SptIl2CppDoctor.CodeFixes`, and 34-repo corpus scan clean (`0` crashes, `28/52` rules hit).

## [1.3.1] - 2026-12-26

### Fixed
- **False-positive hardening from 34-repo corpus & upstream audits:**
  - `ProjectHealthAnalyzer.Discovery`: ignore build-order-only `<ProjectReference ReferenceOutputAssembly="false" />` entries and skip `obj/project.assets.json` client promotion on dedicated server projects (`Microsoft.NET.Sdk.Web` or `SPTarkov.*` / `SPTushonka.Server.*` / `SPTushonka.DI`), eliminating `SERVER_PACKAGE_TRAP` and `NUGET_SOURCE_MAPPING` false positives on dual server/client solutions.
  - `SPTIL012` (`ClassInjectionExportSignatureAnalyzer`): restrict generic-method errors to virtual/abstract/override/interface/Unity-slot generics, by-ref returns, and constructed-`T` IL2CPP signatures (stopping false positives on bare-`T` non-virtual helpers), and reject external managed mod helper structs when classifying IL2CPP-backed value types.
  - `SPTIL030` (`ClassInjectionAnalyzer` & `CompiledIlTrapAnalyzer`): stop exempting `abstract` generic managed `Il2CppObjectBase` bases, flag concrete subclasses inheriting closed managed generic bases, replace broken abstract-base guidance with composition, and defer `[GameClass]` generics to upstream `SPT0401` in `auto`/`defer` modes.
  - `SPTIL013` (`Il2CppTypeBoundaryAnalyzer`): skip managed generic `Il2CppObjectBase` subclasses on generic target cast checks.
  - `LEGACY_SPT_DATA_PATH`: exempt fallback `SPT_Data` literals inside array/collection initializers when an earlier sibling already probes `SPT_Runtime/SPT_Data`.
- **Upstream `SPTushonka.Analyzers.IL2CPP` coexistence & Engine A/B parity:**
  - `SPTIL021`: unwrap single-assigned `typeof(...)` locals (1-hop) in the `auto`/`defer` deferral guard to eliminate duplicate IDE squiggles with upstream `SPT0008`.
  - `SPTIL010` & `SPTIL020`: keep unchained `public T(IntPtr)` constructors on `UnityEngine.Object` subclasses (`SPTIL010`) and single-constructor early-return/branch flow failures where a `DerivedConstructorBody` call fools upstream `SPT0305` (`SPTIL020`) active in `auto`/`defer` modes.
  - `SPTIL005`–`SPTIL009`, `SHARED_NATIVE_BODY`, & `InteropAssemblyIndex`: parse `[FieldAccessorAttribute]` and `[SharedBodyAttribute]` directly from interop metadata (enabling `.db`-absent shared-body detection), exempt reverse-only `[PatchReverse]`/`[HarmonyReversePatch]` methods from detour warnings, exempt `___0` digit prefixes and blittable struct CLR fields in `SPTIL005`, treat `.ctor` `__result` as `void` in `SPTIL006`, and add Engine A `[HarmonyArgument]` decoding and invariant-generic assignability checks.
  - `PREPATCH_VERSION_GATE`, `INTEROP_ASSEMBLY_SHADOW`, `NUGET_SOURCE_MAPPING`, `LEGACY_FRAMEWORK`, `SPTIL003`, & `LEGACY_SPT_GUID`: merge `<PackageReference Update>` metadata onto matching `Include` entries; add compiled-DLL `SPTushonka.*` Major.Minor mismatch detection (covering client `SPTushonka.Reflection` and `SPTushonka.Common` DLLs); probe transitive `BepInEx.Core`, `BepInEx.Unity.Common`, and `SPTushonka.Analyzers.IL2CPP` mappings; align compiled-DLL `LEGACY_FRAMEWORK` detection (`BepInEx.Unity.Mono`, `BepInEx.BaseLib`, `BepInEx.Core < 6`, `SPT.PrePatch`, `SPT.*`); drop non-plugin `common`/`reflection` legacy GUIDs; validate SemVer prerelease/build charsets; and key `LEGACY_SPT_GUID` deduplication by line.
- **CLI `inspect` accuracy & report readability:**
  - `InteropAssemblyIndex`: classify static constructors (`.cctor`) as `ManagedOrUnstripped` instead of falsely reporting `[Patchable]`.
  - `InspectReportRenderer` & `InspectModels`: make `Summary:` bucket totals additive using `[JsonIgnore]` helpers (keeping `schemas/inspect.v1.schema.json` unchanged), trim no-op `Native:` flags, and add blank-line separation between entries in `inspect`, `scan`, and `map-symbols`.

### Added
- Automated **Rule Snippet Proof Tests** (`RuleSnippetProofTests`) verifying `RuleCatalog` `Before` triggers and `After` clears across Roslyn and manifest rules.
- Opt-in local-cache **Real-DLL Coexistence Tests** (`RealUpstreamCoexistenceTests`) loading cached `SPTushonka.Analyzers.IL2CPP` (`1.3.5.1-48982.8`) side-by-side in `auto` mode (skipping cleanly when absent).

### Changed
- Tighten `RuleCatalog`, [docs/RULES.md](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/docs/RULES.md), and [README.md](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/README.md) prose and stale fix snippets (`SPTIL008`, `SPTIL012`, `SPTIL030`, `LEGACY_SPT_DATA_PATH`, and `SPTIL009` coexistence mapping), and bump package and CLI versions to `1.3.1`.

### Verification
- `540/540` unit tests passing (`dotnet build -c Release -warnaserror`, `dotnet test -c Release --no-build`, `dotnet pack -c Release --no-build`), `0` breaking edits to `schemas/*.v1.schema.json`, and 34-repo corpus scorecard (`0` crashes, `855/901` / `94.89%` patch-target resolution, `SERVER_PACKAGE_TRAP 9->0`, `SPTIL012 9->1`, `LEGACY_SPT_DATA_PATH 3->0`).

## [1.3.0] - 2026-12-26

### Added
- Add Engine A rule `INTEROP_ASSEMBLY_SHADOW` (`Manifest`, `ConfirmedTrap`) across `UnifiedEngineScanner` and `ProjectHealthAnalyzer` to detect managed plugin DLLs, redistributed interop copies, `bin/` managed siblings, strong-named compiled `AssemblyRef` mismatches on IL2CPP assemblies, colliding NuGet `<PackageReference>` entries (`Newtonsoft.Json`, `ZLogger`, `Utf8StringInterpolation`, `WebSocketSharp*`, plus `--spt-dir` / `project.assets.json` interop matches), and `<None>` / `<Content CopyToOutputDirectory>` copies colliding with `BepInEx/interop/*.dll` (respecting `ExcludeAssets`, `ILRepack`/`ILMerge`, and renamed `AssemblyLoadContext` payloads).
- Add always-active rule `SPTIL026` (`RuntimeFootgun`, `Warning`, `ConfirmedTrap`) in Engine B (`Il2CppOutBufferArrayAnalyzer`) and Engine A compiled-IL parity (`CompiledIlTrapAnalyzer`) to flag managed `T[]` implicitly converted to throwaway `Il2CppStructArray<T>` / `Il2CppReferenceArray<T>` / `Il2CppStringArray` / `Il2CppArrayBase<T>` buffers on `*NonAlloc*` (excluding mutable collection out-buffer signatures) and 16 curated Unity out-buffer APIs.
- Add always-active rule `SPTIL027` (`RuntimeFootgun`, `Warning`, `ConfirmedTrap`) in Engine B (`Il2CppConditionalWeakTableAnalyzer`) and Engine A compiled-IL parity (`CompiledIlTrapAnalyzer`) to flag `ConditionalWeakTable<TKey, TValue>` keyed on `Il2CppObjectBase` or `IIl2CppObjectBase` wrappers.
- Add always-active rule `SPTIL028` (`Reflection`, `Warning`, `ConfirmedTrap`) in Engine B (`Il2CppReflectionTypeArrayAnalyzer`) and Engine A compiled-IL parity (`CompiledIlTrapAnalyzer`) to flag managed CLR `System.*` non-scalar types and `T[]` arrays inside `Type[]` signature arrays passed to `Type.GetMethod`/`GetConstructor`/`GetProperty` or `AccessTools.Method`/`DeclaredMethod`/`Constructor`/`DeclaredConstructor` on generated IL2CPP targets.
- Add always-active rule `SPTIL029` (`RuntimeFootgun`, `Warning`, `ConfirmedTrap`) in Engine B (`Il2CppInterfaceEqualityAnalyzer`) and Engine A compiled-IL parity (`CompiledIlTrapAnalyzer`) to flag CLR reference equality (`==`/`!=` with `OperatorMethod == null` and non-null `object.ReferenceEquals`) on `IIl2CppObjectBase` interface operands.
- Add always-active rule `SPTIL030` (`ClassInjection`, `Error`, `ConfirmedTrap`) in `ClassInjectionAnalyzer` and Engine A compiled-IL parity (`CompiledIlTrapAnalyzer`) to flag non-abstract generic managed subclasses of `Il2CppObjectBase` (including non-abstract subclasses nested inside generic outer types).
- Expand `SPTIL015` (`Il2CppValueTypeMutationAnalyzer`) to flag direct member writes on fresh-boxing non-blittable `Il2CppSystem.ValueType` IL2CPP indexer, property, and method receivers (such as `states[i].Field = x`) whose temporary boxes are silently discarded.

### Changed
- Clarify rule documentation and fix hints across `SPTIL002`, `SPTIL003`, `SPTIL008`, `SPTIL009`, `SPTIL010`, `SPTIL021`, `SPTIL022`, `LEGACY_SPT_DATA_PATH`, and `INTEROP_ASSEMBLY_SHADOW` (exact `BepInEx 6` SemVer operators, EFT's native `Newtonsoft.Json` interop wrapper naming, Unity callback/generic sharing guidance, and `PluginInfo.Metadata.Version` `SemanticVersioning.Version` note).
- Expand `tools/refresh-upstream.ps1`, `tools/upstream-baseline.json`, and `.github/scripts/sync-upstream-issue.ps1` `RuleSurface` drift tracking to cover `Il2CppInterop.Common/`, `Il2CppInterop.Runtime/Runtime/`, `Il2CppInterop.Runtime/InteropTypes/`, `Il2CppInterop.Runtime/ManagedArguments.cs`, and `SP-Tushonka/BepInXDX` `Runtimes/Unity/BepInEx.Unity.IL2CPP/`.
- Refresh `tools/upstream-baseline.json` and [README.md](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/README.md) to `BepInEx.Unity.IL2CPP` `6.0.0-be.104` (`6496f23dd1`) and `Il2CppInterop@aeb8854345` (`Il2CppInterop.Runtime` `1.6.30`), promote `SPTIL026`–`SPTIL030` into `AnalyzerReleases.Shipped.md` (`Release 1.3.0`), and bump package and CLI versions to `1.3.0`.

### Fixed
- Fix IDE CodeFix compiler errors in `Il2CppInterfaceClosureCodeFixProvider` (`SPTIL024`: drop explicit array lengths on `new Type[1] { ... }` preventing `CS0847`, skip unbound/out-of-scope generic interfaces preventing `CS0246`, qualify shadowed generic type arguments, and unwrap parenthesized `typeof(Sub)` targets) and `IntPtrConstructorCodeFixProvider` (`SPTIL010`: support C# 14 `partial` `(IntPtr)` constructors by inspecting `PartialImplementationPart`, syncing accessibility across both parts, and never emitting `: base(ptr)` on defining declarations).
- Improve analyzer and Engine A/B precision: suppress `SPTIL002` when `BasePlugin.Load()` or a same-assembly `MonoBehaviour` registered via `AddComponent<T>()` / `AddUnityComponent<T>()` explicitly invokes the method; tailor CLI `SPTIL003` `RecommendedFix` to GUID-only, version-only, or combined failures; distinguish Unity message and virtual/interface dispatch from `(0 direct native calls)` in `SPTIL008` and `inspect`; scan referenced assemblies in `SPTIL013` for managed `Il2CppObjectBase` subclasses implementing managed interfaces; enforce Unity callback arity in `SPTIL012`; catch early `return;` bypasses in `SPTIL020`; add `OnAnimatorMove` and fix `OnAudioFilterRead(Il2CppStructArray<float>, int)` matching in `SPTSUP02`; prevent Engine A `SPTIL023` false positives on synchronous `.GetAwaiter().GetResult()` inside `async` methods; and bring Engine A `SPTIL024` to parity with `RegisterTypeOptions.Interfaces`, bracket-aware generic attribute parsing, and Interop-tier verification.
- Fix CLI, scanner, CPM, worktree, and `INTEROP_ASSEMBLY_SHADOW` edge cases: key shared-patch dedup and `#pragma` suppression in `UnifiedEngineScanner` by `(AssemblyName, RuleId, SourceType, SourceMember)`; audit transitive `project.assets.json` dependency graphs (including `<ProjectReference>` chains, respecting `ExcludeAssets` and `IncludeAssets` allowlists) in `ProjectHealthAnalyzer.InteropShadow`; resolve `Directory.Packages.props` local properties, `<Import>` chains, `Condition` evaluation (including 2-arg `StringComparison` property functions), and `VersionOverride` in CPM projects; respect unconditional `.csproj` `<TargetFramework>` overrides over `Directory.Build.props`; handle `--spt-dir .../BepInEx/interop` 2-level `GameAssembly.dll` `.pdata`, `UpstreamBaselineChecker`, and `PrePatch` version discovery; guard recursive directory scans against symlink/junction cycles and block UNC/device paths in untrusted manifest resolvers; register `--members` in `CliOptionsParser.IsKnownOptionToken`; and recognize `.git` worktree files in `FindWorkspaceBoundary`.
- Harden Wave 4 analyzers, CodeFixes, Core metadata, and performance: fix `SPTIL020` false positives on abstract generic managed bases and catch `try`/`catch`/`break`/`continue`/`goto` bypasses; fix `SPTIL028` cross-compilation private-probe matching, `MakeGenericType` type arguments (Engine A + B), and indexer `MetadataName` matching; unwrap parenthesized `IntPtr` arguments in `SPTIL010`/`SPTIL017` and guard `IntPtrConstructorCodeFixProvider` against uncompilable generic/primary-ctor managed bases; support reduced extension syntax in `AddDisposableActionCastCodeFixProvider` (`SPTIL014`) and decline unparseable/compound ranges in `BepInDependencyCodeFixProvider` (`SPTIL003`); fix `SPTIL029` explicit `IEquatable<T>.Equals` and `SPTIL011` managed base-class helper false positives; fix cyclic interface depth recursion in Engine A `CompiledIlTrapAnalyzer`, 3-arg `[InlinedInto]` ECMA-335 `NumNamed` trailer decoding, `Il2CppSystem.*` blittable struct/enum classification, stale `_PDM_` `DeclaringType` references, incomplete `AccessTools.Method("Type:Name", Type[], Type[])` arrays, multi-dimensional array display formatting, `SymbolAnchorMapper` `IsInlined` parity, and `InteropInspector` 33-sharer guard counting; optimize `SPTIL025`, `SPTIL015`, and `SPTIL013` hot paths; and harden offline test hermeticity and `tools/Common-PathGuards.ps1` / `tools/run-corpus-scorecard.ps1`.
- Harden pre-release MSBuild, scanner, Engine A IL, Roslyn flow, and watcher edge cases: reject mixed-slash UNC and Win32/NT device paths (`/\`, `\/`, `/??/`, `\??/`, `/??\`) in `IsUnsafeUncOrDevicePath`; support MSBuild backtick-quoted string literals and conditional `Directory.Packages.props` `<PropertyGroup>` evaluation; attribute local-variable initializers to their enclosing method in `UnifiedEngineScanner` and skip locked `bin/` DLLs cleanly; upgrade Engine A `SPTIL028` overload matching to structural `TypeSig` comparison with declaring/base generic substitution, track constant `ldc.i4*` indexed `stelem` updates in Engine A `SPTIL028`/`SPTIL024`, and align branch stacks across ternaries in Engine A `SPTIL024`; separate `break`/`continue`/label-keyed `goto` (including `switch` `goto case`/`goto default`) in `SPTIL020`, walk `BaseType` for referenced non-generic subclasses in `SPTIL025`, walk `OverriddenMethod` in `SPTIL002`, and fix loop second-pass entry-state clearing in `SPTIL015`; and switch `tools/refresh-upstream.ps1` blob-map hashing to locale-independent `Ordinal` key ordering.
- Preserve `BepInEx/interop` entries in `InteropUniverse` via a dedicated interop lookup map (`HasInteropAssembly`, `TryGetInteropAssemblyPath`, `InteropAssemblyShortNames`) so plugin or extra directory DLLs never overwrite interop assemblies.
- Update clean-scan footer copy in `DiagnosticModels` from 5-item to 6-item runtime checklist to match `README.md` and `skills/spt-il2cpp-porting/SKILL.md`, and scope `INTEROP_ASSEMBLY_SHADOW`'s `System.Text.Json` suggestion strictly to `Newtonsoft.Json`.
- Recurse into deployed plugin subdirectories during folder `scan`, `check-patches`, and `diff-api` even when loose top-level `.dll`s exist; guard `TryFindCompiledProjectDll` by target framework / `TargetFrameworkAttribute` (with `<BaseOutputPath>` guidance on `UNBUILT_PROJECT_ASSEMBLY`); propagate IL2CPP client classification transitively across `<ProjectReference>` and `obj/project.assets.json`; and skip 0-byte/malformed `.csproj` files during directory scans while keeping explicit single-`.csproj` targets failing loudly.
- Evaluate MSBuild `Condition`s across `<TargetFramework>`, `<PackageReference>`, `<PropertyGroup>`, and `<ItemGroup>` in dual-target projects (preferring active `net10.0` branches) and synthesize standard .NET SDK implicit global usings when `<ImplicitUsings>enable</ImplicitUsings>` lacks `obj/*.GlobalUsings.g.cs`.
- Improve manifest and resolver precision: detect `BepInEx.Core 5.*` wildcards, Mono `UnityEngine.Modules`, direct/expanded `EscapeFromTarkov_Data/Managed` paths, and semicolon-delimited `<Reference Include>` lists; exempt direct 5.0 local-reference projects from sibling server `NuGet.Config` warnings and deduplicate missing `nuget.config` per workspace; skip unexpanded `$(...)` in `PREPATCH_VERSION_GATE`; skip wildcard `SPTarkov.*.dll` server mods, non-mod desktop/tool libraries, and `UNITY_EDITOR`-only helpers; restrict `LEGACY_SPT_GUID` / `SPTIL003` to the 7 official first-party SPT module GUIDs and deduplicate same-line `[BepInDependency]` hits; flag direct `BepInEx/interop` `<Reference>` entries lacking `<Private>false</Private>` under `INTEROP_ASSEMBLY_SHADOW`; report `<TargetFrameworks>` + actual TFM in `TARGET_FRAMEWORK_MISMATCH`; fold `typeof(T).BaseType` in `PatchTargetResolver` and `SPTIL021`; walk base generated wrappers in `SPTIL021` for inherited properties on managed subclasses; and emit Engine A `SPTIL005` on IL2CPP declaring types even on `MISSING_TARGET`.

### Verification
- `486/486` unit tests passing (`dotnet build -c Release -warnaserror`, `dotnet test -c Release --no-build`, `dotnet pack -c Release --no-build`, single-file `win-x64` publish verified `1.3.0`), plus `tools/refresh-upstream.ps1 -CheckOnly` (`22/22` `UP_TO_DATE`).

## [1.2.1] - 2026-12-25

### Changed
- Narrow `SPTIL025` (`Il2CppGenericCustomEnumAnalyzer`) for `Il2CppInterop.Runtime` `1.6.30+`: exempt custom managed enums explicitly registered via `EnumInjector.RegisterEnumInIl2Cpp<T>()` (and dynamic registration calls) while keeping unregistered custom enums, circular nested-enum base lists, and all `Il2CppInterop.Runtime <= 1.6.29` usages flagged.
- Narrow `SPTIL013` (`Il2CppTypeBoundaryAnalyzer`) for `Il2CppInterop.Runtime` `1.6.30+`: exempt generated generic IL2CPP classes whose type arguments resolve via `Il2CppWrapperTypes.FindInstantiation` / `FindArgument` (primitives, `string`, generated IL2CPP wrappers, 1D `Il2Cpp*Array`s, and nested resolvable generics) while keeping interface-compatibility checks, non-generated generic type arguments, generic IL2CPP interfaces, arrays (`Il2CppArrayBase<T>`, CLR `T[]`), boxed value types, unimplemented/unbridged interfaces, and `Il2CppInterop.Runtime <= 1.6.29` generic classes flagged.
- Refresh `tools/upstream-baseline.json` and [README.md](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/README.md) to `Il2CppInterop.Runtime` `1.6.30` (`c7ec9bc583`) and `BepInEx.Unity.IL2CPP` `6.0.0-be.103` (`e6609f0976`), update `SPTIL013` docs/examples in [docs/RULES.md](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/docs/RULES.md) and `RuleCatalog.cs`, and bump package and CLI versions to `1.2.1`.

### Verification
- `377/377` unit tests passing (`dotnet build -c Release -warnaserror`, `dotnet test -c Release --no-build`, `dotnet pack -c Release --no-build`), plus `tools/refresh-upstream.ps1 -CheckOnly` (`17/17` `UP_TO_DATE`).

## [1.2.0] - 2026-12-24

### Added
- Add `SPTIL025` (`ClassInjection`, `Warning`, `ConfirmedTrap`) in `Il2CppGenericCustomEnumAnalyzer` to flag managed (non-IL2CPP) enums passed as generic type arguments to generated IL2CPP generic classes, interfaces, or methods (including through open managed generic wrappers). Base-type and interface lists stay active across all coexistence modes with a tailored circular-initialization diagnostic when a type passes its own nested enum, while `new`, static property, and method-call overlaps defer to upstream `SPT0106` in `auto` / `defer` modes and run in `full` mode and offline CLI `scan`.
- Add `inspect --members` (grouped properties and non-plumbing CLR fields), generic-arity hints (``BaseHealthController`1`` / `<T>`), and CLI `scan` source-suppression parity (`#pragma warning disable` / `[SuppressMessage]` honored on `.sln`/`.csproj` scans while raw compiled-DLL-only scans stay strict).
- Add Draft 2020-12 JSON schema for `explain` (`schemas/explain.v1.schema.json`) and an AI transparency section in [README.md](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/README.md).

### Fixed
- Expand MSBuild templated `<AssemblyName>` values (such as `$(MSBuildProjectName)`) and scope `nuget.config` source-mapping probes accurately during folder scans.
- Tighten CLI option parsing and align `--help`, [docs/RULES.md](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/docs/RULES.md), and [skills/spt-il2cpp-porting/SKILL.md](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/skills/spt-il2cpp-porting/SKILL.md).

### Changed
- Refresh `tools/upstream-baseline.json` and [README.md](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/README.md) to `Il2CppInterop.Runtime` `1.6.29` and `BepInEx.Unity.IL2CPP` `6.0.0-be.100`.
- Promote `SPTIL025` into `AnalyzerReleases.Shipped.md` (`Release 1.2.0`), bump package and CLI versions to `1.2.0`, and sync docs, `CONTRIBUTING.md`, `RuleCatalog.cs`, NuGet package descriptions, and parity tests to 40 diagnostic rules (25 Roslyn rules, 9 IDE CodeFixes, 14 Engine B analyzers).

### Verification
- `367/367` unit tests passing (`dotnet build -c Release -warnaserror`, `dotnet test -c Release --no-build`, `dotnet pack -c Release --no-build`), plus live CLI verification hitting 4 base-list `SPTIL025` sites on pre-fix `uifixes-50` (`4 -> 0` vs `spt-uifixes` `HEAD`) with `0` false positives on `spt-modules-50` and 8 personal SPT 5.0 mods.

## [1.1.0] - 2026-12-23

### Added
- Add always-active `SPTIL023` (`Threading`, `Warning`, `ConfirmedTrap`) in `Il2CppTaskAwaitAnalyzer` to flag bare `await` on `Il2CppSystem.Threading.Tasks.Task`, `Task<T>`, `ConfiguredTaskAwaitable`, and `ConfiguredTaskAwaitable<T>` (including constrained generic type parameters) while skipping `SPTushonka.Reflection.Il2Cpp.Il2CppTaskExtensions`, managed tasks, `ValueTask`, and non-task custom awaitables.
- Add deterministic `BatchFixer` `Il2CppTaskAsManagedCodeFixProvider` for `SPTIL023` with zero top-of-file `using` edits: appends `.AsManaged()` (with precedence parentheses where needed) when `SPTushonka.Reflection.Il2Cpp` is in scope, emits locally qualified `Il2CppTaskExtensions.AsManaged(...)` (or `global::...` when shadowed) otherwise, rewrites direct `task.ConfigureAwait(x)` chains to `task.AsManaged().ConfigureAwait(x)`, and declines cleanly when `Il2CppTaskExtensions` is absent or on pre-stored `ConfiguredTaskAwaitable` locals.
- Add pure ECMA-335 Engine A compiled-DLL parity for `SPTIL023` (`CompiledIlTrapAnalyzer`), normalizing async state machines (`<Method>d__N.MoveNext`) to their enclosing type and method, filtering out synchronous `.GetAwaiter().GetResult()` calls, excluding `SPTushonka.Reflection`, and skipping Engine A `SPTIL023` on `.csproj` scans where Roslyn already analyzed `Il2CppSystem.Threading.Tasks.Task`.
- Add always-active `SPTIL024` (`ClassInjection`, `Warning`, `ConfirmedTrap`) in `Il2CppInterfaceRegistrationAnalyzer` + deterministic `BatchFixer` `Il2CppInterfaceClosureCodeFixProvider` + Engine A `[Il2CppImplements]` parity (`CompiledIlTrapAnalyzer`) to catch explicit `RegisterTypeOptions.Interfaces`, `Il2CppInterfaceCollection`, and `[Il2CppImplements]` lists that omit transitive base IL2CPP interfaces (such as `IEventSystemHandler` behind `IPointer*Handler` / `IBeginDragHandler`), appending the missing `typeof(...)` entries with local qualification and zero top-of-file `using` edits.

### Changed
- Refresh `tools/upstream-baseline.json` and [README.md](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/README.md) to `Il2CppInterop.Runtime` `1.6.27` and `BepInEx.Unity.IL2CPP` `6.0.0-be.96`, and tighten `README.md`, `docs/RULES.md`, and `skills/spt-il2cpp-porting/SKILL.md` to lead with CLI porting workflows.
- Promote `SPTIL023` and `SPTIL024` into `AnalyzerReleases.Shipped.md` (`Release 1.1.0`), bump package and CLI versions to `1.1.0`, and sync [docs/RULES.md](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/docs/RULES.md), [README.md](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/README.md), [skills/spt-il2cpp-porting/SKILL.md](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/skills/spt-il2cpp-porting/SKILL.md), `RuleCatalog.cs`, NuGet package descriptions, and parity tests to 39 diagnostic rules (24 Roslyn rules, 9 IDE CodeFixes, 13 Engine B analyzers).

### Verification
- `348/348` unit tests passing (`dotnet build -c Release -warnaserror`, `dotnet test -c Release --no-build`, `dotnet pack -c Release --no-build`), plus live CLI verification hitting 5 bare awaits on pre-fix `Tyfon.UIFixes.dll` (`5 -> 0` after `spt-uifixes` `74a418d`) with `0` false positives on `spt-modules-50` and `D:\real5\BepInEx\plugins\sptushonka`.

## [1.0.1] - 2026-12-22

### Fixed
- Guard `InteropUniverse.Open` and `CollectDlls` against unlaunched SPT 5.0 installs (where `BepInEx/` exists without `BepInEx/interop/`) and non-ECMA-335 native DLLs (`GameAssembly.dll`, `UnityPlayer.dll`, `baselib.dll`) via `PEReader.HasMetadata`, so `--spt-dir` on a freshly installed game before first launch cleanly surfaces the degraded "launch SPT 5.0 once" notice instead of falsely reporting `InteropAssembliesLoaded = true`.

### Changed
- Clarify the AssetBundle rebuild Unity Editor version in [README.md](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/README.md) (`Unity 6` `6000.5.7f1`, distinct from the `UnityEngine.Modules.IL2CPP` `6000.5.48982` NuGet tag).

### Verification
- `331/331` unit tests passing (`dotnet build -c Release -warnaserror`, `dotnet test -c Release --no-build`, `dotnet pack -c Release --no-build`), plus live `inspect` verification against an unlaunched SPT 5.0.0 install (`D:\real5`) and a launched SPT 5.0.0 install (`D:\SPT5.0`).

## [1.0.0] - 2026-12-22

First stable release aligned with the official SPT `5.0.0` (`48982`) launch (`SPTushonka.Modules` `5.0.0`, `Il2CppInterop.Runtime` `1.6.26`, `BepInEx.Unity.IL2CPP` `6.0.0-be.94`, `EscapeFromTushonka.GameLibs` `1.3.5.1-48982.8`, `SPTushonka.Analyzers.IL2CPP` `1.3.5.1-48982.8`).

### Added
- Extend `SPTIL013` (`Il2CppTypeBoundaryAnalyzer`) to catch broken C# explicit casts `(T)x` across IL2CPP generic, array, boxed-value, and unimplemented-interface boundaries while skipping user-defined `op_Explicit` boxing operators and preserving `auto`/`defer` coexistence narrowing.

### Changed
- Graduate `SptIl2CppDoctor.Cli` and `SptIl2CppDoctor.Analyzers` to stable `1.0.0`, promote `SPTIL020`–`SPTIL022` into `AnalyzerReleases.Shipped.md`, and refresh `tools/upstream-baseline.json` to stable `SPTushonka.Modules` `5.0.0`.
- Update `PREPATCH_VERSION_GATE`, `SERVER_PACKAGE_TRAP`, and `LEGACY_FRAMEWORK` recommended fixes, `RuleCatalog`, and [docs/RULES.md](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/docs/RULES.md) examples to lead with stable `Version="5.0.*"` (while continuing to accept `5.0.0`, `5.0.0-pre.*`, and `[5.0.0, 5.1.0)`).
- Switch [README.md](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/README.md) badges, `dnx` / `dotnet tool` / `PackageReference` install snippets, and GitHub Releases links to stable `1.0.0` (removing `--prerelease` from `dotnet tool update`), and include `SPTushonka.Modules` `5.0.0` in the parity-tested verified baseline line.

### Fixed
- Fix `Parse-NuGetVersion` and `Compare-NuGetVersion` in `tools/refresh-upstream.ps1` under PowerShell strict mode so stable SemVer releases without a `-pre` suffix (such as `SPTushonka.Modules` `5.0.0`) no longer unroll empty prerelease arrays to `$null` or lose precedence to prerelease builds.

### Verification
- `330/330` unit tests passing (`dotnet build -c Release -warnaserror`, `dotnet test -c Release --no-build`, `dotnet pack -c Release --no-build`), plus `tools/refresh-upstream.ps1 -CheckOnly -SptDir D:\SPT5.0` (`21/21` `UP_TO_DATE`).

## [0.2.0-preview.8] - 2026-12-18

### Added
- Add version-agnostic `--spt-dir` and `SPT_DIR` as the primary target SPT directory flag and environment-variable default across `scan`, `check-patches`, `diff-api`, `inspect`, and `map-symbols`, while keeping `--spt5-dir` and `SPT5_DIR` supported as backwards-compatible aliases.
- Resolve target SPT directory precedence deterministically (`--spt-dir` / `--spt5-dir` > `SPT_DIR` > `SPT5_DIR`), reject combining `--spt-dir` and `--spt5-dir` in the same invocation with exit code `2`, and guard `-o`/`--out` and `--sarif` writes against overlapping both `SPT_DIR` and `SPT5_DIR`.

### Changed
- Update CLI `--help`, diagnostic remediation hints, [README.md](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/README.md), [docs/RULES.md](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/docs/RULES.md), [skills/spt-il2cpp-porting/SKILL.md](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/skills/spt-il2cpp-porting/SKILL.md), NuGet package description, and maintainer scripts (`tools/refresh-upstream.ps1`, `tools/run-corpus-scorecard.ps1`) to prefer `--spt-dir` / `SPT_DIR`.

### Verification
- `325/325` unit tests passing (`dotnet build -c Release -warnaserror`, `dotnet test -c Release --no-build`, `dotnet pack -c Release --no-build`), plus `tools/refresh-upstream.ps1 -CheckOnly` (`17/17` `UP_TO_DATE`) and CLI `--spt-dir` / `SPT_DIR` smoke checks.

## [0.2.0-preview.7] - 2026-12-16

### Added
- Add always-active `SPTIL022` in `PluginLifecycleAnalyzer` and deterministic `BatchFixer` `LegacyChainloaderCodeFixProvider` to flag legacy BepInEx 5 `BepInEx.Bootstrap.Chainloader` accesses (including cross-file `global using` directives and aliases while skipping `nameof(...)` expressions and disabled `#if` blocks) and rewrite `PluginInfos` / `DependencyErrors` to `IL2CPPChainloader.Instance.Plugins` / `.DependencyErrors` with local qualification (`IL2CPPChainloader`, `BepInEx.Unity.IL2CPP.IL2CPPChainloader`, or `global::...`) and clean declines on `ManagerObject`.
- Map `BepInEx.Bootstrap.Chainloader` in `BinaryApiDiffer` (`LEGACY_FRAMEWORK`) with `IL2CPPChainloader.Instance` and `BasePlugin` cast guidance when upgrading compiled SPT 4.1 `.dll` mods.
- Expand `SERVER_PACKAGE_TRAP` in `ProjectHealthAnalyzer` to catch server-only `SPTushonka.Common`, `SPTushonka.DI`, `SPTushonka.Reflection`, and `SPTushonka.Server.*` `<PackageReference>` entries in client `.csproj` files while leaving dedicated server projects and local client `<Reference>` DLLs untouched.

### Changed
- Sync `tools/upstream-baseline.json`, [README.md](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/README.md), [docs/RULES.md](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/docs/RULES.md), [skills/spt-il2cpp-porting/SKILL.md](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/skills/spt-il2cpp-porting/SKILL.md), `RuleCatalog.cs`, and NuGet package descriptions to 37 diagnostic rules, 7 CodeFixes, and the updated `SP-Tushonka/wiki` porting and NuGet pages.

### Fixed
- Split `rule-surface-fingerprint` from `drift-fingerprint` in `.github/scripts/sync-upstream-issue.ps1` so ecosystem chatter stays quiet while rule-surface drift notifies configured assignees on new issues and updates.

### Verification
- `324/324` unit tests passing (`dotnet build -c Release -warnaserror`, `dotnet test -c Release --no-build`, `dotnet pack -c Release --no-build`), plus `tools/refresh-upstream.ps1 -CheckOnly -Spt5Dir D:\SPT5.0` (`21/21` `UP_TO_DATE`) and live scans across 19 SPT 5.0 corpus repos and SPT 4.1 DLLs.

## [0.2.0-preview.6] - 2026-12-15

### Fixed
- Move `SPTIL012` in `ClassInjectionAnalyzer` to `RegisterSymbolAction(SymbolKind.NamedType)`, normalize `PartialDefinitionPart` / `PartialImplementationPart` constructor symbols and parameter references by ordinal, and add an atomic `CompilationEnd` fallback so C# 14 `partial` constructors (including `[GameClass]` parameterized types under Roslyn 5.x) never silently drop or misreport `SPTIL010`/`011`/`012`/`017`/`020`.
- Eliminate the `auto`/`defer` exact-span duplicate between `SPTIL014` and upstream `SPT0106` by deferring `SPTIL014` in `auto`/`defer` (retaining `SPTIL014` and its `(Il2CppSystem.Action)` CodeFix in `full` mode and offline CLI `scan`).
- Tighten `auto`/`defer` coexistence narrowing to eliminate double-drops on upstream analyzer blind spots: keep generic IL2CPP interfaces in `SPTIL013`, `"Type:field"` colon syntax / dynamic field names / non-`typeof(...)` / `DeclaredField(Type, int)` in `SPTIL021`, non-public JSON-attributed members on `ItemTemplate` in `SPTIL016`, resolved `BaseUnityPlugin` in `SPTIL001`, and multi-constructor `DerivedConstructorBody` / `InvokeBaseConstructor` bypasses (including delegation to single-constructor managed base classes) in `SPTIL011` and `SPTIL020`.
- Detect `[Il2CppInterop.Common.Attributes.FieldAccessorAttribute]` in `HarmonyPatchSafetyAnalyzer` so `SPTIL007` catches unpatchable field accessors on hollowed `EscapeFromTushonka.GameLibs` reference assemblies in `full` mode and degraded CLI `scan`.
- Replace filename-only reference deduplication in `UnifiedEngineScanner` with `(AssemblyName, PublicKeyHex, IsIl2CppInteropAssembly)` identity keying so IL2CPP `Newtonsoft.Json.dll` no longer shadows managed NuGet `Newtonsoft.Json.dll` (`SPTIL018`), and prefer restored `project.assets.json` compile assets ahead of local `--spt5-dir` `BepInEx/core` and `BepInEx/plugins/sptushonka` DLLs so fresh `SPTushonka.Modules` prevents false `SPTIL004` on `[PatchReverse]`.
- Add `PatchReverseAttribute` to `Il2CppUnusedMemberSuppressor` (`SPTSUP02`) and align [docs/RULES.md](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/docs/RULES.md), [README.md](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/README.md), `RuleCatalog.cs`, and NuGet package descriptions with `SP-Tushonka/wiki` (`SPTIL005` -> `SPT0008`, `ModulePatch` in `After` examples, triggering `AddMarker<T>` example for `SPTIL012`, `[GameClass]`/`[GameField]` mentions, and accurate `SPTSUP02` / coexistence counts).

### Verification
- `317/317` unit tests passing (`dotnet build -c Release -warnaserror`, `dotnet test -c Release --no-build`, `dotnet pack -c Release --no-build`), plus external `.NET 10` `LangVersion=14` split-file partial-constructor verification.

## [0.2.0-preview.5] - 2026-12-15

### Added
- Add automatic coexistence with official `SPTushonka.Analyzers.IL2CPP` via evaluation-time `buildTransitive/SptIl2CppDoctor.Analyzers.targets` and `<SptIl2CppDoctorCoexistenceMode>` (`auto` | `full` | `defer`, default `auto`): auto-defers 10 full-overlap IDE rules (`SPTIL001`, `004`, `005`, `006`, `008`, `009`, `010`, `011`, `019`, `020`) and narrows 6 partial-overlap IDE rules (`SPTIL007`, `013`, `016`, `017`, `018`, `021`) to unique gap-filling subsets when `SPTushonka.GameClasses.GameClassAttribute` is present, while keeping unique rules (`SPTIL002`, `003`+CodeFix, `012`+CodeFix, `014`+CodeFix, `015`), `SPTSUP01`–`SPTSUP02`, and full 36-rule offline CLI `scan` active.
- Support `[SPTushonka.GameClasses.GameClass]` types and manual subclasses across Roslyn analyzers (`SPTIL010`/`011`/`012`/`017`/`020`) and offline CLI `scan` (exact upstream-shaped stub injection when `SPTushonka.Analyzers.IL2CPP` or `EscapeFromTushonka.GameLibs` is referenced).
- Expand `tools/refresh-upstream.ps1`, `.github/scripts/sync-upstream-issue.ps1`, and `.github/workflows/upstream-watch.yml` (every 2 hours with drift-fingerprint deduplication) to track `SPTushonka.Analyzers.IL2CPP` rules/`GameClassAttributes.g.cs` and `SP-Tushonka/wiki` pages.
- Add [CONTRIBUTING.md](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/CONTRIBUTING.md) and a low-friction bug/false-positive GitHub Issue form (`.github/ISSUE_TEMPLATE/bug-report.yml`) with blank issues kept enabled.

### Changed
- Reframe [README.md](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/README.md) and both NuGet package descriptions to lead with the offline CLI, direct IDE users to official `SPTushonka.Analyzers.IL2CPP` first with `SptIl2CppDoctor.Analyzers` as an optional gap-filling companion, and clarify read-only/CodeFix, runtime, and `--spt5-dir` degraded-mode boundaries.
- Refresh `tools/upstream-baseline.json`, [README.md](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/README.md), [docs/RULES.md](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/docs/RULES.md), [skills/spt-il2cpp-porting/SKILL.md](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/skills/spt-il2cpp-porting/SKILL.md), and NuGet package descriptions for `Il2CppInterop.Runtime` `1.6.25`, `BepInEx.Unity.IL2CPP` `6.0.0-be.86`, `EscapeFromTushonka.GameLibs` `1.3.5.1-48982.7`, `SPTushonka.Analyzers.IL2CPP` `1.3.5.1-48982.7`, `UnityEngine.Modules.IL2CPP` `6000.5.48982.4`, and `SPTushonka.Modules` `5.0.0-pre.202612152000`, plus coexistence matrix/severity opt-outs and independent community attribution.

### Fixed
- Exempt `SPTushonka.Analyzers.*` from `PREPATCH_VERSION_GATE` and probe transitive `SPTushonka.Analyzers.IL2CPP` in `NUGET_SOURCE_MAPPING` when `EscapeFromTushonka.GameLibs` is referenced (recommending wildcard `SPTushonka.*`).
- Drop resolved reverse patches (`[HarmonyReversePatch]`, convention `ReversePatch`, and resolved `[PatchReverse]`) from `SPTIL004` across Engine A and Engine B while retaining an `Error`-level `SPTIL004` diagnostic with an `"upgrade SPTushonka.Modules"` message on unresolved `TypeKind.Error` `[PatchReverse]` in Engine B (`full` mode / CLI `scan`; deferred in `auto`/`defer`).

### Verification
- `302/302` unit tests passing (`dotnet build -warnaserror`, `dotnet test --no-build`, `dotnet pack --no-build`).

## [0.2.0-preview.4] - 2026-12-14

### Added
- Add short-name and nested-type `Did you mean:` suggestions to `spt-il2cpp-doctor inspect` when a queried type or member is not found (`InteropUniverse.SuggestSimilarTypeNames`), plus TTY-only ANSI color styling for `inspect`, `map-symbols`, and `explain` (honoring `NO_COLOR`, `TERM=dumb`, and redirected output).
- Default `scan` and `check-project` to `.` when no target path is provided, reject explicit empty/whitespace targets with exit code `2`, and suggest quoted `spt-il2cpp-doctor scan <path>` commands for path-like unknown first arguments while skipping `-`-prefixed option tokens.
- Track `[JsonIgnore]` `IsFiltered` and `FilteredOutDiagnostics` metadata on `DoctorReport.Slice` so zero-match filtered runs report `FILTERED CLEAN` (with hidden-count notices) and degraded/partial zero-diagnostic runs report `PARTIAL CLEAN` instead of unqualified `CLEAN`, with zero changes to JSON or SARIF v1 schemas.

### Changed
- Tighten `README.md` onboarding with a top-fold `Pick Your Workflow` table, an unfiltered `dnx` quick-try preview, clearer `--spt5-dir` / `$env:SPT5_DIR` guidance, and accurate `--fail-on warn` + `--certainty ConfirmedTrap` CI gating notes across `README.md`, `docs/RULES.md`, and `--help` (warning that `--certainty ConfirmedTrap` also excludes `Error`-level `ApiDiffHandoff` rules such as `MISSING_TYPE` and `MISSING_MEMBER`).
- Guard `-o`/`--out` and `--sarif` overlap-refusal hints with format-aware outside-folder examples (`../report.txt`, `../report.md`, `../report.json`, `../report.sarif`) that are omitted whenever the example path would still fall inside a nested or adjacent protected directory.
- Deduplicate PE type-name scanning in `InteropUniverse` (`ScanTypeNamesOnly`) and share `BuildInteropCheckScopeSummary` degraded-scope logic across `DoctorReport` and `InspectReport`.

### Verification
- `257/257` unit tests passing (`dotnet build -warnaserror`, `dotnet test --no-build`, `dotnet pack --no-build`).

## [0.2.0-preview.3] - 2026-12-14

### Added
- Split upstream drift reporting in `tools/refresh-upstream.ps1` via additive `-OutputJsonPath` and `-OutputMarkdownPath` flags categorizing checks into `RuleSurface` (`SPT-Additions.md`, generator passes, `Il2CppInterop.Runtime`, `EscapeFromTushonka.GameLibs`, `UnityEngine.Modules.IL2CPP`), `EcosystemChatter` (`BepInXDX` / `modules` nightlies and GitHub HEADs), and `Local` while preserving default `-CheckOnly` stdout and `0`/`1`/`2` exit codes.
- Add `.github/scripts/sync-upstream-issue.ps1` (single deduped tracking issue open/update/auto-close lifecycle via hidden HTML marker, surfacing Rule-Surface drift first and collapsing Ecosystem Chatter under `<details>`, with `-DryRun` support) and scheduled twice-weekly `.github/workflows/upstream-watch.yml` (`ubuntu-24.04`, `workflow_dispatch`, pinned `actions/checkout`, top-level `permissions: {}`, job `contents: read` + `issues: write`, failing only on exit code `2`).
- Add offline `AssemblyInformationalVersionAttribute` baseline drift detection (`UpstreamBaselineChecker`) backed by embedded `tools/upstream-baseline.json`, rendering a single non-failing `Upstream baseline:` header line in text and Markdown `scan`/`inspect` output only when local `BepInEx/core/{Il2CppInterop.Runtime,BepInEx.Unity.IL2CPP}.dll` versions drift (silent on exact matches, `+sha`-only metadata differences, or ref-stub directories; zero changes to JSON/SARIF v1 schemas or CLI exit codes).
- Add offline parity test `Readme_VerifiedBaselineAndInstallSnippets_MatchUpstreamBaselineJsonAndDirectoryBuildProps` in `RuleDocumentationAndSchemaParityTests.cs` pinning `README.md` against `tools/upstream-baseline.json` (`Il2CppInterop.Runtime`, `BepInEx.Unity.IL2CPP`, `EscapeFromTushonka.GameLibs`) and `Directory.Build.props` `<Version>`.

### Changed
- Update `README.md` with a 1-line verified SPT 5.0 baseline summary, a compact top-fold read-only `dnx` preview with an anchor to install options, `dotnet tool update --global SptIl2CppDoctor.Cli --prerelease` under Section 3, and a refreshed Section 1 `SPTIL020` IDE note reflecting the `SymbolEnd` fast path.
- Move `SPTIL020` (`ClassInjectionAnalyzer`) `OperationBlock` flow collection into `SymbolStart` and evaluate single-type/non-delegating constructors in `SymbolEnd` (deferring only cross-type or unanalyzed-partial chains to `CompilationEnd`), cutting `ClassInjectionAnalyzer` full-compilation latency by `19%`–`45%` and allocations by `23%`–`34%` on large SPT 5.0 mods (`Fika.Core`, `SAIN`, `UIFixes`) while surfacing single-file IDE `SPTIL020` squiggles without waiting for `CompilationEnd`.
- Harden `SPTIL020`, `SPTIL021`, and `DerivedConstructorBodyCodeFixProvider` edge-case tests across partial classes, nested `Il2CppObjectBase` subclasses and wrappers, inherited `const` lookups (`FlattenHierarchy`/`DeclaredOnly`/`IgnoreCase`), multi-constructor `BatchFixer` runs, and `WeakReference<Compilation>` GC collectibility (`219/219` tests passing).
- Deduplicate `BepInDependency` SemVer range and legacy SPT/AKI GUID parsing by sharing `internal static` helpers from `BepInDependencyAnalyzer` with `BepInDependencyCodeFixProvider` over `InternalsVisibleTo` (zero new public types; `Microsoft.CodeAnalysis.CSharp.Workspaces` remains isolated to `SptIl2CppDoctor.CodeFixes`).
- Extract shared path canonicalization and outside-repo `-CorpusDir` guard helpers (`Resolve-FullPathFromPwd`, `Resolve-CanonicalPath`, `Resolve-ExternalCorpusRoot`) into `tools/Common-PathGuards.ps1` and dot-source it across `tools/refresh-upstream.ps1`, `tools/run-corpus-scorecard.ps1`, and `tools/sync-corpus.ps1`.

### Fixed
- Align Engine A (`PatchSafetyAnalyzer`) Harmony patch discovery and handler checks with Engine B (`HarmonyPatchSafetyAnalyzer`): retain class-scoped handlers and give method-level `[HarmonyPatch]` attributes precedence over class defaults on mixed-scope classes, treat `[HarmonyTargetMethods]` / `TargetMethods()` as dynamic multi-target units (`UNRESOLVED_DYNAMIC_TARGET` plus `SPTIL004`/`SPTIL005` on IL2CPP assemblies without misparsing partial class `[HarmonyPatch]` specs), and report `SPTIL004` on `[HarmonyILManipulator]` and convention `ILManipulator` methods.
- Guard optional `MethodAddressToToken.db` and `GameAssembly.dll` `.pdata` loads in `InteropUniverse.Open` so corrupt, unreadable, or unsupported-version files degrade `ScanCapabilities` (`MethodAddressDbLoaded` / `PdataLoaded`) cleanly instead of aborting CLI commands with exit code `2`.
- Add reflection parity checks asserting `UnifiedEngineScanner.CreateEngineBAnalyzers()` registers all `11` exported non-suppressor Roslyn analyzers and a 1:1 Engine A (`.dll`) vs Engine B (`.cs`) differential parity test matrix across `SPTIL004`–`SPTIL009`.

### Verification
- `249/249` unit tests passing (`dotnet build -warnaserror`, `dotnet test --no-build`, `dotnet pack --no-build`).

## [0.2.0-preview.2] - 2026-12-14

### Added
- Add `SPTIL020` (`ClassInjectionAnalyzer`, `ClassInjection` / `Error` / `ConfirmedTrap`) and `DerivedConstructorBodyCodeFixProvider` (`BatchFixer` `Alt+Enter` CodeFix with local name qualification and zero top-of-file `using` edits) to catch managed `Il2CppObjectBase` constructors that allocate via `ClassInjector.DerivedConstructorPointer<T>()` without calling `ClassInjector.DerivedConstructorBody(this)` (including `Il2CppSystem.Object` and `UnityEngine.MonoBehaviour` subclasses).
- Add `SPTIL021` (`Il2CppFieldReflectionAnalyzer`, `Reflection` / `Warning` / `ConfirmedTrap`) to flag CLR field reflection (`HarmonyLib.AccessTools.{Field,DeclaredField,FieldRefAccess,StaticFieldRefAccess,GetDeclaredFields,GetFieldNames}` and `System.Type` / `TypeInfo` / `IReflect` / `RuntimeReflectionExtensions` `GetField*`) targeting statically resolved concrete generated `Il2CppObjectBase` wrapper classes whose native fields are exposed as C# properties.
- Add `--limit <N>` (including `0` for summary-only output) and `--include-field-accessors` to `spt-il2cpp-doctor inspect`, plus optional additive summary fields (`returnedMethods`, `omittedFieldAccessors`, `omittedByLimit`) in [schemas/inspect.v1.schema.json](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/schemas/inspect.v1.schema.json) (`schemaVersion: 1`). Note: consumers pinning a `0.2.0-preview.1` copy of `inspect.v1.schema.json` (`additionalProperties: false`) should update to the `0.2.0-preview.2` schema file.

### Changed
- Hide unpatchable generated field accessors (`UnpatchableFieldAccessor`) by default on whole-type `spt-il2cpp-doctor inspect <Type>` queries while preserving full pre-filter `Summary:` counts, displaying a plain-English `Check scope:` header and omitted-method footer hint (pass `--include-field-accessors` to restore all entries; explicit `inspect <Type.Member>` queries always return field accessors).
- Upgrade `Il2CppSymbols.IsIl2CppGeneratedWrapper` to recognize `NativeFieldOffset_*`, `NativeDirectCallPtr_*`, `NativeInterfaceMethodInfoPtr_*`, `[OriginalName]`, `[CachedScanResults]`, and external AsmResolver-emitted interop/`GameLibs` `ref/` assemblies while excluding C#-compiled managed mod DLLs.
- Refresh `tools/upstream-baseline.json` for `Il2CppInterop.Runtime` `1.6.23` and `BepInEx.Unity.IL2CPP` `6.0.0-be.83`, add an `Il2CppInterop 1.6.23+` `[Il2CppAttribute<T>]` note under `SPTIL016` in [docs/RULES.md](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/docs/RULES.md), and polish `inspect` and command-specific exit-code `--help` copy.

### Fixed
- Compare `ContainingAssembly` against `compilation.Assembly` in `SPTIL020` base-constructor flow checks so sibling-project `CompilationReference` managed base constructors do not trigger false `SPTIL020` errors in IDE solution workspaces.
- Skip offering the `SPTIL020` CodeFix when a constructor body conditionally invokes a same-assembly helper or local function that calls `ClassInjector.DerivedConstructorBody(this)`.
- Skip `AccessTools.FieldRefAccess<T, F>(FieldInfo)` / `StaticFieldRefAccess<T, F>(FieldInfo)` overloads (without a `System.String` field-name parameter) in `SPTIL021` to avoid double-reporting alongside `AccessTools.Field`.

### Verification
- `209/209` unit tests passing (`dotnet build -warnaserror`, `dotnet test --no-build`, `dotnet pack --no-build`).
- Verified across 34 pinned SPT 5.0 (`19`) and SPT 4.1 (`15`) repositories (`34/34` PASS, `0` crashes, `0` Tier-1 false positives on `SP-Tushonka/modules@5.0x-dev`).

## [0.2.0-preview.1] - 2026-12-14

### Added
- Add `SPTIL018` (`ManagedJsonOnIl2CppAnalyzer`, `Serialization` / `Error`) to flag managed `System.Text.Json.JsonSerializer` and NuGet `Newtonsoft.Json` calls on `Il2CppObjectBase` or `IIl2CppObjectBase` wrappers without explicit options, settings, or converters, while skipping EFT's native IL2CPP `Newtonsoft.Json`, `JsonExtensions`, plain DTOs, and blittable structs. Note: `SPTIL018` defaults to `Error` severity; projects upgrading from `0.1.x` that prefer warnings during migration can set `dotnet_diagnostic.SPTIL018.severity = warning` in `.editorconfig`.
- Add `SPTIL019` (`Il2CppThreadScopeAnalyzer`, `Threading` / `Warning`) to catch discarded or undisposed `MainThread.AttachToIl2Cpp()` scopes across value-flow and pattern-matching paths.
- Ship 5 `BatchFixer` Visual Studio and Rider `Alt+Enter` CodeFixes (`SptIl2CppDoctor.CodeFixes`, packed inside `SptIl2CppDoctor.Analyzers` under `analyzers/dotnet/cs/` with zero `Workspaces` dependencies in `SptIl2CppDoctor.Cli` or `win-x64.zip`) covering `SPTIL003`, `SPTIL010`, `SPTIL012`, `SPTIL014`, and `SPTIL019`.
- Add `spt-il2cpp-doctor inspect <TypeOrMember> --spt5-dir <dir> [-f text|json]` and Draft 2020-12 [schemas/inspect.v1.schema.json](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/schemas/inspect.v1.schema.json) for offline SPT 5.0 type and method inspection (hierarchy, `[ObfuscatedName]`, `ValueType` box status, RVA sharers, `SharedBodyGuard` coverage, `.pdata` leaf status, `PatchabilityVerdict`, and 1-hop `[InlinedInto]` caller resolution).
- Enrich numbered (`method_N` / `smethod_N` / `vmethod_N`) `MISSING_TARGET` and `MISSING_MEMBER` `RecommendedFix` hints inline when `--spt4-dir` (`$env:SPT4_DIR`) is passed alongside `--spt5-dir` on `scan`, `check-patches`, and `diff-api`, sharing one `InteropUniverse` with per-type spine memoization and zero breaking changes to [schemas/doctor-report.v1.schema.json](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/schemas/doctor-report.v1.schema.json).

### Changed
- Reposition [README.md](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/README.md), [skills/spt-il2cpp-porting/SKILL.md](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/skills/spt-il2cpp-porting/SKILL.md), [docs/RULES.md](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/docs/RULES.md) (34 rules, 5 IDE CodeFixes, 2 suppressors), CLI `--help`, and NuGet package metadata (`inspect`, `codefix`) around SPT 5.0 `BepInXDX` companion authoring first and 4.1-to-5.0 modding upgrades second.
- Surface `SP-Tushonka/Il2CppInterop` `1.6.16+` `SharedBodyGuard` Win64 register-slot coverage versus unguarded sharers in `SHARED_NATIVE_BODY` output.
- Refresh `tools/upstream-baseline.json` for `Il2CppInterop.Runtime` `1.6.22`, `BepInEx.Unity.IL2CPP` `6.0.0-be.82`, `EscapeFromTushonka.GameLibs` `1.3.5.1-48982.3`, and `UnityEngine.Modules.IL2CPP` `6000.5.48982.3`.

### Fixed
- Exclude CLR value-type structs that declare `IIl2CppObjectBase` interfaces in `Il2CppInterop` `1.6.22` (`UnityEngine.Modules.IL2CPP` `6000.5.48982.3`, such as `UnityEngine.Vector3`) from `Il2CppSymbols.IsIl2CppReferenceOrInterface` so `SPTIL018` and `SPTIL013` stay zero-false-positive on blittable structs.
- Preserve `ref var` / ref-rebind locals, pre-`break`/`continue` loop and switch aliases, and `switch`-expression flow in `SPTIL015` (`Il2CppValueTypeMutationAnalyzer`).
- Handle unbound private-probe assignability, `ContainingType` open-generic arguments, and mixed class/method `[HarmonyPatch]` attributes (with deduplicated class-level `SPTIL004`) in `SPTIL006` (`HarmonyPatchSafetyAnalyzer`).
- Filter inactive C# preprocessor branches and `"SPT_Runtime"` path-combine literals in `ProjectHealthAnalyzer` (`LEGACY_SPT_DATA_PATH`), skip standalone `<OutputType>Exe|WinExe</OutputType>` utilities without SPT/BepInEx/Unity references during directory scans, and skip 0-byte or corrupt `.dll` files during directory enumeration while keeping explicit file targets failing with exit code `2`.

### Verification
- `189/189` unit tests passing (`dotnet build -warnaserror`, `dotnet test --no-build`, `dotnet pack --no-build`).
- Verified across 34 pinned SPT 5.0 (`19`) and SPT 4.1 (`15`) repositories with `0` crashes, `0` false positives on shipped `SP-Tushonka/modules@5.0x-dev` (`.cs` sources and `6` compiled `.dll`s, `55/55` = `100%` patch resolution), and `94.87%` (`851/897`) overall static patch resolution (`96.15%`, `75/78` across compiled SPT 5.0 `.dll`s; `99.51%`, `205/206` across `SP-Tushonka/modules` and `Fika.Core.dll`).

## [0.1.0-preview.2] - 2026-12-09

### Changed
- Clarified in `README.md`, `docs/RULES.md`, and NuGet package metadata how `spt-il2cpp-doctor` complements [`SP-Tushonka/BepInXDX`](https://github.com/SP-Tushonka/BepInXDX) and [`SP-Tushonka/Il2CppInterop`](https://github.com/SP-Tushonka/Il2CppInterop) (offline IDE/CLI/CI checks before launch paired with `BepInXDX` runtime diagnostics such as `[InlinedInto]`, `PatchSignatureCheck`, and `SharedBodyGuard`).
- Removed standalone game-title wording from user-facing docs, skill metadata, and NuGet package tags.

### Fixed
- Use case-insensitive manifest and source file enumeration on Linux (`7defe54`).
- Preserve filesystem roots during ancestor and output-boundary path walks (`57bcf09`).
- Use unquoted multipart boundaries and buffered `Content-Length` for large VirusTotal release uploads (`526db57`).

## [0.1.0-preview] - 2026-12-09

First public preview of `spt-il2cpp-doctor`, a read-only `.NET 10` CLI (`SptIl2CppDoctor.Cli`) and Roslyn IDE analyzer (`SptIl2CppDoctor.Analyzers`) for SPT 4.1 -> 5.0 Unity 6 IL2CPP client mods.

### Added
- Engine A (`SptIl2CppDoctor.Core` + `SptIl2CppDoctor.Cli`, `net10.0`) for pure XML/text manifest checks (`check-project`), `System.Reflection.Metadata` + PE `.pdata` + `MethodAddressToToken.db` binary patch and API diffing (`check-patches`, `diff-api`), static `GetMethods()` LINQ and `GetNestedTypes()` patch resolution, `method_N`/`smethod_N`/`vmethod_N` neighbor anchoring (`map-symbols`), and unified `scan`.
- Engine B (`SptIl2CppDoctor.Analyzers`, `netstandard2.0`) with self-gating Roslyn analyzers (`SPTIL001`-`SPTIL017`) and IDE diagnostic suppressors (`SPTSUP01`-`SPTSUP02`) active only when `BepInEx.Unity.IL2CPP` is referenced.
- Catalog of 32 diagnostic rules and 2 IDE suppressors documented in [docs/RULES.md](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/docs/RULES.md) with IDE/SARIF `helpLinkUri` parity and `spt-il2cpp-doctor explain [ruleId]`.
- Plain-English `Check scope:` and `Patch resolution:` headers, certainty-grouped `text` and `markdown` reports (`ConfirmedTrap` -> `ApiDiffHandoff` -> `ManualCheck`), Draft 2020-12 JSON schemas ([doctor-report.v1.schema.json](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/schemas/doctor-report.v1.schema.json), [symbol-mapping.v1.schema.json](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/schemas/symbol-mapping.v1.schema.json)), OASIS SARIF v2.1.0 output, and `--certainty`, `--rule`, `--limit <N>`, `--full`, `-o`/`--out`, and `--sarif` flags.
- Portable coding-agent playbook in [skills/spt-il2cpp-porting/SKILL.md](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/skills/spt-il2cpp-porting/SKILL.md).
- Self-contained `spt-il2cpp-doctor-0.1.0-preview-win-x64.zip`, `nuget.org`-only packages (`SptIl2CppDoctor.Cli` and `SptIl2CppDoctor.Analyzers`), SHA-256 `checksums.txt`, SLSA provenance attestations, and automated VirusTotal scan links.

### Verification
- `135/135` offline and local-corpus unit tests passing (`dotnet build -warnaserror`, `dotnet test --no-build`, `dotnet pack`).
- Tested across 34 pinned SPT 4.1 and 5.0 repositories with `0` crashes, `0` false positives on shipped `SP-Tushonka/modules`, and `94.87%` (`851/897`) static patch resolution (`99.51%`, `205/206` across `SP-Tushonka/modules` and `Fika.Core.dll`).

### Known Limitations
- Static analysis does not execute the game loop; runtime checks (dynamic `GetTargetMethod()` reflection, Unity 6 AssetBundles/shaders, `UnsealClasses` direct C++ calls, and worker-thread `MainThread.AttachToIl2Cpp()` usage) require in-game verification in SPT 5.0.
