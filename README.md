# spt-il2cpp-doctor

[![CI](https://github.com/TerribleTurtle/spt-il2cpp-doctor/actions/workflows/ci.yml/badge.svg)](https://github.com/TerribleTurtle/spt-il2cpp-doctor/actions/workflows/ci.yml)
[![CLI NuGet](https://img.shields.io/nuget/vpre/SptIl2CppDoctor.Cli?label=CLI%20NuGet)](https://www.nuget.org/packages/SptIl2CppDoctor.Cli)
[![Analyzers NuGet](https://img.shields.io/nuget/vpre/SptIl2CppDoctor.Analyzers?label=Analyzers%20NuGet)](https://www.nuget.org/packages/SptIl2CppDoctor.Analyzers)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/LICENSE)

Roslyn IDE companion (`SptIl2CppDoctor.Analyzers` with `Alt+Enter` CodeFixes) and offline `.NET 10` CLI (`SptIl2CppDoctor.Cli`) for writing, auditing, and upgrading SPT 5.0 (`BepInXDX`, Unity 6 IL2CPP) client mods, with SPT 4.1-to-5.0 migration built in. Read-only on mod and game files.

**Verified against SPT 5.0 baseline:** `Il2CppInterop.Runtime` `1.6.25` · `BepInEx.Unity.IL2CPP` `6.0.0-be.86` · `EscapeFromTushonka.GameLibs` `1.3.5.1-48982.7` · `SPTushonka.Analyzers.IL2CPP` `1.3.5.1-48982.7` (`scan` and `inspect` warn offline if your local SPT 5.0 `BepInEx/core` DLLs drift).

Quick read-only try (`.NET 10`, zero install; [all install options: IDE Analyzers, Windows Zip, Global CLI](#install--clean-uninstall-020-preview4)):
```powershell
dnx SptIl2CppDoctor.Cli@0.2.0-preview.4 -- scan ./MyMod.sln --spt5-dir D:\SPT5.0
```
*(Omit `--spt5-dir` to run manifest and C# checks without an SPT 5.0 install, or set `$env:SPT5_DIR = "D:\SPT5.0"` once per shell as a default.)*

## Pick Your Workflow

| Your goal | What to add or run | What you get |
| :--- | :--- | :--- |
| Writing an SPT 5.0 mod in VS or Rider | Add `SptIl2CppDoctor.Analyzers` (`0.2.0-preview.4`) from `nuget.org` | Live squiggles (`SPTIL001`-`SPTIL021`), 6 `Alt+Enter` CodeFixes, and 2 IDE suppressors (dormant on non-IL2CPP projects) |
| Checking an EFT method before patching | `spt-il2cpp-doctor inspect EFT.AbstractGame.get_InRaid --spt5-dir D:\SPT5.0` | Native RVA sharers, `SharedBodyGuard` status, `.pdata` leaf check, and 1-hop `[InlinedInto]` caller verdicts |
| Auditing a built SPT 5.0 mod | `dotnet build` then `spt-il2cpp-doctor scan` (defaults to `.`) | Unified manifest, compiled `.dll`, and Roslyn checks grouped by certainty (`ConfirmedTrap` first) |
| Upgrading an SPT 4.1 mod or `method_N` | `spt-il2cpp-doctor scan ./MyMod41.dll --spt4-dir D:\SPT --spt5-dir D:\SPT5.0` | EFT `0.16.9` -> `1.3.5.1` API diffs, detour traps, and inline SPT 5.0 symbol-rename candidates |

## How It Complements BepInXDX

SPT 5.0 client mods run on [`SP-Tushonka/BepInXDX`](https://github.com/SP-Tushonka/BepInXDX) and [`SP-Tushonka/Il2CppInterop`](https://github.com/SP-Tushonka/Il2CppInterop). `spt-il2cpp-doctor` reads your SPT 5.0 interop assemblies, `MethodAddressToToken.db`, and `GameAssembly.dll` `.pdata` tables offline to run 36 deterministic rules, 6 IDE CodeFixes, and `inspect` queries in your IDE, terminal, and CI. Catch IL2CPP traps while coding, then verify live gameplay under `BepInXDX`.

| Area | `spt-il2cpp-doctor` (IDE / CLI / CI) | `BepInXDX` + `SP-Tushonka/Il2CppInterop` (Runtime) |
| :--- | :--- | :--- |
| `Source, JSON & manifests` | Live Visual Studio / Rider squiggles, `Alt+Enter` CodeFixes (`SPTIL003`, `SPTIL010`, `SPTIL012`, `SPTIL014`, `SPTIL019`, `SPTIL020`), suppressors (`SPTSUP01`-`SPTSUP02`), native/managed JSON checks (`SPTIL016`, `SPTIL018`), and `.csproj`/`nuget.config` rules (`SPTushonka.*` mapping); auto-defers overlapping IDE rules when `SPTushonka.Analyzers.IL2CPP` is active. | CoreCLR 10 host and plugin loader plus official `SPTushonka.Analyzers.IL2CPP` (`[GameClass]` source generator and `SPT0001`-`SPT0404` Roslyn rules pulled transitively via `EscapeFromTushonka.GameLibs`). |
| `Offline target inspection` | `inspect <TypeOrMember>` prints `[ObfuscatedName]`, base/interface chains, `ValueType` box status, RVA sharers, `SharedBodyGuard` coverage, `.pdata` leaf status, and 1-hop `[InlinedInto]` caller verdicts without booting the game. | Generates `BepInEx/interop/*.dll` and `MethodAddressToToken.db` from `GameAssembly.dll`. |
| `Detour & signature checks` | Static `[HarmonyPatch]` / `ModulePatch` signature, inlining (`SPTIL008`), generic (`SPTIL009`), and shared-RVA (`SHARED_NATIVE_BODY`) checks at compile and CI time. | Logs `[Warning:Il2CppInterop]` on live detours (`PatchSignatureCheck`, `SharedBodyCheck`), including reflection-computed targets, and applies `SharedBodyGuard` where register slots distinguish sharers. |
| `4.1 -> 5.0 upgrades` | Built-in binary API diffs (`MOVED_ASSEMBLY`, `MISSING_TYPE`, `MISSING_MEMBER`) and inline or standalone `map-symbols` neighbor anchoring for `method_N` / `smethod_N` / `vmethod_N`. | Runs against the installed SPT 5.0 build. |

## Offline CLI Output (`inspect` & `scan`)

Check whether an SPT 5.0 target is safe to detour and resolve its 1-hop `[InlinedInto]` callers before writing a patch:

`spt-il2cpp-doctor inspect EFT.AbstractGame.get_InRaid --spt5-dir D:\SPT5.0`:

```text
spt-il2cpp-doctor v0.2.0-preview.4 :: inspect
Query: EFT.AbstractGame.get_InRaid
Check scope: Full SPT 5.0 checks (interop DLLs, MethodAddressToToken.db, and GameAssembly.dll .pdata).

Type: [Assembly-CSharp] EFT.AbstractGame (Class, tier=Interop, token=0x020010EE)
  IL2CPP status: Il2CppObjectBase reference wrapper

Summary: methods=1 | Patchable=0, Inlined=1, SharedRva=0, GenericShared=0, Unpatchable=0 | 1-hop callers=5 (ambiguous=0)

[InlinedByCallers] System.Boolean get_InRaid() (token=0x06017A15, backing=NativeMethod)
  Native: rva=0x254D250, sharedCount=1, sharedBodyGuard=NotShared, pdata=present, callerCount=0
  InlinedInto: count=5, directCalls=0
  1-Hop Callers & Forwarders:
    - (InlinedCaller) EFT.Skill.get_IsInRaid() -> [Patchable] [Assembly-CSharp]EFT.Skill.get_IsInRaid (token=0x0601AE1E, rva=0x927750)
    - (InlinedCaller) EFT.UI.GUISounds.UseStandardUIRouting() -> [Patchable] [Assembly-CSharp]EFT.UI.GUISounds.UseStandardUIRouting (token=0x0602B7D4, rva=0x1505EE0)
    ... (3 more callers)
```

Scan a solution or compiled mod DLL against SPT 5.0:

`spt-il2cpp-doctor scan Tyfon.UIFixes.dll --spt5-dir D:\SPT5.0 --rule SPTIL008,SHARED_NATIVE_BODY --limit 1`:

```text
spt-il2cpp-doctor v0.2.0-preview.4 :: scan
Scanned assemblies: 1
Check scope: Full SPT 5.0 checks (interop DLLs, MethodAddressToToken.db, and GameAssembly.dll .pdata).
Patch resolution: 353/383 resolved (92.2%) — 9 dynamic, 21 missing, 351 verified in native RVA map
Summary: errors=0, warnings=33, info=0 | ConfirmedTrap=33, ApiDiffHandoff=0, ManualCheck=0

=== ConfirmedTrap — Must-Fix Runtime & Compile Traps (1) ===
[Warning][ConfirmedTrap] SPTIL008: Target 'EFT.UI.TransferItemsScreen.TryCloseScreen' is AOT-inlined into EFT.UI.TransferItemsScreen+TransferItemsScreenController+_CloseScreenInterruption_d__11.MoveNext() (0 direct native calls); calls from those functions skip this patch. (Tyfon.UIFixes :: UIFixes.TransferConfirmPatch.GetTargetMethod -> [Assembly-CSharp]EFT.UI.TransferItemsScreen.TryCloseScreen)
  at Tyfon.UIFixes.dll
  Fix: Patch the inlining caller(s): EFT.UI.TransferItemsScreen+TransferItemsScreenController+_CloseScreenInterruption_d__11.MoveNext().

Status: ACTION REQUIRED (33 ConfirmedTrap, 0 ApiDiffHandoff, 0 ManualCheck).
Next: Fix ConfirmedTrap findings first, then re-run 'spt-il2cpp-doctor scan' to verify zero traps remain.
```

## Real Findings Across 34 SPT 5.0 & 4.1 Mods

Validated across 34 pinned repositories (`19` SPT 5.0, `15` SPT 4.1) with `0` crashes, `0` false positives on shipped `SP-Tushonka/modules` (`.cs` sources and `6` compiled `.dll`s, `55/55` = `100%` patch resolution), and `94.87%` (`851/897`) overall static patch resolution (`96.15%`, `75/78` across compiled SPT 5.0 `.dll`s; `99.51%`, `205/206` across `SP-Tushonka/modules` and `Fika.Core.dll`).

1. Class injection pointer ctors and unhidden generic exports (`SPTIL010` + `SPTIL012`, 26 hits across 6 SPT 5.0 mods, both with `Alt+Enter` CodeFixes): Greenfield and ported SPT 5.0 plugins (including `Spt-Vzor` and `Fika-Plugin`) hit missing `public T(IntPtr ptr) : base(ptr)` constructors and generic methods exported to `ClassInjector` without `[HideFromIl2Cpp]`.
   ```csharp
   // Before: ClassInjector exports an unsupported generic trampoline with a 0x0 MethodPointer
   public void AddRemoveMarkerProvider<T>(bool status) where T : IDynamicMarkerProvider, new() { /* ... */ }
   // After (Alt+Enter CodeFix): hide managed-only generic helpers from IL2CPP export
   [HideFromIl2Cpp] public void AddRemoveMarkerProvider<T>(bool status) where T : IDynamicMarkerProvider, new() { /* ... */ }
   ```
2. Native and managed JSON traps on IL2CPP wrappers (`SPTIL016` & `SPTIL018`): EFT's native IL2CPP `Newtonsoft.Json` ignores plain C# fields on injected `CommandWithOwner` / `Condition` subclasses (`Fika-Plugin` commit `f34715a2`), while managed `System.Text.Json` and NuGet `Newtonsoft.Json` serialize raw `IntPtr Pointer`/`ObjectClass` properties or throw `NotSupportedException` on `Il2CppObjectBase` wrappers.
   ```csharp
   // Before: plain C# fields are omitted by EFT's native Newtonsoft serializer
   public sealed class SendItemsPayload : CommandWithOwner { public string Action; public string[] itemIds; }
   // After: Il2Cpp*Field wrappers bind directly to EFT's native serializer
   public sealed class SendItemsPayload : CommandWithOwner { public Il2CppStringField Action; public Il2CppReferenceField<Il2CppStringArray> itemIds; }
   ```
3. AOT-inlined detours surfaced before launch (`SPTIL008`, 43 hits across 7 SPT 5.0 mods): In `tyfon7/UIFixes` (`AFKPatches.cs:17`), `AFKMonitor.StartWaiting` is inlined into `AFKMonitor.Start()` with 0 direct native calls.
   ```csharp
   // Before: 0 direct native calls in GameAssembly.dll; native callers skip this detour
   protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(AFKMonitor), nameof(AFKMonitor.StartWaiting));
   // After: patch the non-inlined caller verified via 'spt-il2cpp-doctor inspect'
   protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(AFKMonitor), nameof(AFKMonitor.Start));
   ```

## Install & Clean Uninstall (`0.2.0-preview.4`)

> **Standalone developer tool:** Never extract `spt-il2cpp-doctor-0.2.0-preview.4-win-x64.zip` into `BepInEx/plugins/` or `user/mods/`. Both NuGet packages install strictly from `nuget.org` and never require `nuget.sp-tushonka.com`.

Requirements: Local SPT 5.0 install (`--spt5-dir` or `$env:SPT5_DIR`) is required for `inspect` and `diff-api`, and optional (recommended) on `scan` and `check-patches` for full interop, `MethodAddressToToken.db`, and `GameAssembly.dll` `.pdata` checks. Local SPT 4.1 install (`--spt4-dir` or `$env:SPT4_DIR`) is required for `map-symbols` and optional with `--spt5-dir` for inline `method_N` hints on `scan`, `check-patches`, and `diff-api`. The `.NET 10` SDK is only needed for `dotnet tool`/`dnx`, `Analyzers`, or building from source.

### 1. Roslyn IDE Analyzer & `Alt+Enter` CodeFixes (`SptIl2CppDoctor.Analyzers`)
Add live Visual Studio, Rider, and `dotnet build` diagnostics (`SPTIL001`-`SPTIL021`), 6 deterministic `BatchFixer` CodeFixes, and 2 IDE suppressors (see [docs/RULES.md](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/docs/RULES.md) or `spt-il2cpp-doctor explain`). Self-gates on `BepInEx.Unity.IL2CPP` (dormant on server, 4.1, or plain `.NET` projects) and never copies into mod output (`DevelopmentDependency` + `PrivateAssets="all"`). Note: `SPTIL020` evaluates single-type constructors immediately at `SymbolEnd` for live single-file IDE squiggles, deferring only cross-type or partial-class constructor/helper chains to compilation-end:
```xml
<ItemGroup>
  <PackageReference Include="SptIl2CppDoctor.Analyzers" Version="0.2.0-preview.4" PrivateAssets="all" />
</ItemGroup>
```
**Coexistence with `SPTushonka.Analyzers.IL2CPP` (`SptIl2CppDoctorCoexistenceMode`):** `EscapeFromTushonka.GameLibs` transitively installs official `SPTushonka.Analyzers.IL2CPP` (so map `SPTushonka.*` in `nuget.config`, not only `SPTushonka.Modules`). By default (`<SptIl2CppDoctorCoexistenceMode>auto</SptIl2CppDoctorCoexistenceMode>`), `SptIl2CppDoctor.Analyzers` detects `SPTushonka.Analyzers.IL2CPP` automatically, defers 10 full-overlap IDE rules (`SPTIL001`, `004`, `005`, `006`, `008`, `009`, `010`, `011`, `019`, `020`), and narrows 6 partial-overlap rules (`SPTIL007`, `013`, `016`, `017`, `018`, `021`) to unique gap-filling subsets while keeping unique rules (`SPTIL002`, `003`+CodeFix, `012`+CodeFix, `014`+CodeFix, `015`), `SPTSUP01`-`SPTSUP02`, and offline CLI `scan` (all 36 rules) active. Because several upstream `SPT*` rules default to `Warning`/`Hint` where `SPTIL*` defaults to `Error`/`Warning` (and `auto` still defers if upstream `SPT*` rules are disabled in `.editorconfig`), set `<SptIl2CppDoctorCoexistenceMode>full</SptIl2CppDoctorCoexistenceMode>` (or elevate upstream IDs with `<WarningsAsErrors>`) if you want strict build-breaking errors; set `defer` to force narrowed mode explicitly. See the full coexistence matrix in [docs/RULES.md](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/docs/RULES.md#coexistence-with-sptushonkaanalyzersil2cpp).

Uninstall: Delete the `<PackageReference Include="SptIl2CppDoctor.Analyzers" ... />` line from your `.csproj`.

### 2. Standalone Windows Zip (No `.NET` SDK Required)
1. Download `spt-il2cpp-doctor-0.2.0-preview.4-win-x64.zip` from [GitHub Releases (`v0.2.0-preview.4`)](https://github.com/TerribleTurtle/spt-il2cpp-doctor/releases/tag/v0.2.0-preview.4) (bundles `README.md` and `MIT` `LICENSE`, with `checksums.txt`, SLSA provenance, and VirusTotal scan links published on the release page).
2. Extract to a standalone tools directory (for example `C:\tools\spt-il2cpp-doctor\`) and run `.\spt-il2cpp-doctor.exe scan <path> --spt5-dir D:\SPT5.0`.
3. Uninstall: Delete the extracted directory.

### 3. `.NET 10` Global CLI Tool or One-Shot `dnx`
```powershell
# Install globally (preview) or update to latest preview
dotnet tool install --global SptIl2CppDoctor.Cli --version 0.2.0-preview.4
dotnet tool update --global SptIl2CppDoctor.Cli --prerelease

# Or run once without installing (.NET 10 dnx)
dnx SptIl2CppDoctor.Cli@0.2.0-preview.4 -- scan ./MyMod.sln --spt5-dir D:\SPT5.0

# Uninstall cleanly
dotnet tool uninstall --global SptIl2CppDoctor.Cli
```

## CLI Commands & Coding-Agent Workflow

Common daily commands (with `$env:SPT5_DIR` and optional `$env:SPT4_DIR` fallbacks):

```powershell
$env:SPT5_DIR = "D:\SPT5.0"                                                     # Default when --spt5-dir is omitted (--spt5-dir overrides)
spt-il2cpp-doctor inspect EFT.AbstractGame.get_InRaid                           # Offline type/method, RVA, & 1-hop caller check
spt-il2cpp-doctor inspect EFT.Player --limit 10                                 # Bounded whole-type check (hides field accessors by default)
spt-il2cpp-doctor scan                                                          # Full manifest, DLL, and Roslyn pass on '.' (or pass ./MyMod.sln)
spt-il2cpp-doctor scan ./MyMod.sln --certainty ConfirmedTrap --limit 15 -f json # Bounded triage for coding agents
spt-il2cpp-doctor scan ./MyMod41.dll --spt4-dir D:\SPT --spt5-dir D:\SPT5.0     # 4.1 scan with inline symbol-rename hints
spt-il2cpp-doctor scan ./MyMod.sln -o ../report.md --sarif ../report.sarif      # Guarded Markdown + SARIF 2.1.0 outputs (outside mod/SPT dirs)
spt-il2cpp-doctor map-symbols EFT.LocalGame.smethod_8 --spt4-dir D:\SPT --spt5-dir D:\SPT5.0
spt-il2cpp-doctor explain SPTIL018                                              # Rule trigger + Before/After C# fix
```
Exit codes: `0` below `--fail-on` (default `error`), `1` threshold breached, `2` invalid usage or unreadable input. Pass `--fail-on warn` in CI to also fail on warnings (`SPTIL008`, `SHARED_NATIVE_BODY`, `MOVED_ASSEMBLY`); note that `--certainty ConfirmedTrap` excludes all `ApiDiffHandoff` rules, including `Error`-level `MISSING_TYPE` and `MISSING_MEMBER`, so keep a separate `--fail-on error` check (or omit `--certainty`) when gating API diffs. Subcommands `check-project`, `check-patches`, and `diff-api` run individual stages (`<command> --help` for options).

Coding agents: Follow the bounded companion loop in [skills/spt-il2cpp-porting/SKILL.md](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/skills/spt-il2cpp-porting/SKILL.md). JSON outputs conform to Draft 2020-12 schemas ([doctor-report.v1.schema.json](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/schemas/doctor-report.v1.schema.json), [symbol-mapping.v1.schema.json](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/schemas/symbol-mapping.v1.schema.json), [inspect.v1.schema.json](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/schemas/inspect.v1.schema.json)).

## Diagnostic Rule Categories (36 Rules + 6 IDE CodeFixes + 2 Suppressors)

Full per-rule triggers, CodeFix coverage, and Before/After C# fixes live in [docs/RULES.md](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/docs/RULES.md) or via `spt-il2cpp-doctor explain [ruleId]`:

| Category | Rules | What It Catches |
| :--- | :--- | :--- |
| `Lifecycle` | `SPTIL001`-`SPTIL002` | Mono `BaseUnityPlugin` inheritance and stranded `MonoBehaviour` callbacks on `BasePlugin` |
| `Manifest` | `SPTIL003` (CodeFix), `TARGET_FRAMEWORK_MISMATCH`, `NUGET_SOURCE_MAPPING`, `SERVER_PACKAGE_TRAP`, `PREPATCH_VERSION_GATE`, `LEGACY_SPT_GUID`, `LEGACY_SPT_DATA_PATH` | Bare `[BepInDependency]` ranges, non-`net10.0` TFMs, missing `packageSourceMapping`, server-only packages, `PrePatch` version gates, and legacy `com.spt.*` / `SPT_Data` literals |
| `Patching` | `SPTIL004`-`SPTIL009`, `SHARED_NATIVE_BODY`, `MISSING_TARGET`, `UNRESOLVED_DYNAMIC_TARGET` | Removed transpilers, `___field` injection, signature mismatches, field accessors, AOT-inlined detours (`.pdata` + `[InlinedInto]`), shared generics, COMDAT-folded RVAs, and missing/dynamic targets |
| `ClassInjection` | `SPTIL010` (CodeFix), `SPTIL011`, `SPTIL012` (CodeFix), `SPTIL017`, `SPTIL020` (CodeFix) | Missing `(IntPtr)` ctors, omitted `InvokeBaseConstructor`, unhidden generic/unsupported exports, direct non-pointer `: base(...)` chaining, and omitted `DerivedConstructorBody(this)` |
| `TypeBoundary` & `RuntimeFootgun` | `SPTIL013`, `SPTIL014` (CodeFix), `SPTIL015` | Broken `is`/`as`/pattern casts across IL2CPP generic, array, boxed-value, or unwrapped boundaries, generic `AddDisposable<T>` delegate binding, and uncloned `ValueType` mutations |
| `Serialization` | `SPTIL016`, `SPTIL018` | Plain C# fields on native-Newtonsoft EFT models instead of `Il2Cpp*Field` wrappers, and managed `System.Text.Json` / NuGet `Newtonsoft.Json` on `Il2CppObjectBase` |
| `Threading` | `SPTIL019` (CodeFix) | Discarded or undisposed `MainThread.AttachToIl2Cpp()` scopes that hang game shutdown |
| `Reflection` | `SPTIL021` | CLR field reflection (`AccessTools.*Field*` / `Type.GetField*`) targeting generated `Il2CppObjectBase` wrapper properties |
| `ApiDiff` & `Environment` | `MOVED_ASSEMBLY`, `MISSING_TYPE`, `MISSING_MEMBER`, `LEGACY_FRAMEWORK`, `CI_DEGRADED_MODE`, `UNBUILT_PROJECT_ASSEMBLY` | EFT `0.16.9` -> `1.3.5.1` split/removed types, legacy Mono references, and skipped binary checks |
| `Suppressors` | `SPTSUP01`-`SPTSUP02` | False `BepInEx002` and `IDE0051` IDE warnings on valid IL2CPP plugins and patch methods |

## Verify at Runtime in BepInXDX

After clearing static findings, boot SPT 5.0 under `BepInXDX` and check these 5 runtime items:
1. Dynamic reflection targets (`UNRESOLVED_DYNAMIC_TARGET`): Check `BepInEx/LogOutput.log` at startup for `[Warning:Il2CppInterop]` notices from `BepInXDX` (`PatchSignatureCheck`, `SharedBodyCheck`/`SharedBodyGuard`, and inlining checks) on config-driven `GetTargetMethod()` queries and `*_PDM_*` local functions.
2. EFT `0.16.9` -> `1.3.5.1` gameplay changes: Reconcile `ApiDiffHandoff` findings and behavioral changes across refactored game systems.
3. Unity 6 (`6000.5.48982`) AssetBundles and shaders: Re-export custom `.bundle` files for Unity 6, pin permanent assets when needed with `Il2CppAssets.KeepLoaded()`, and re-attach stripped `[SerializeField]` scripts in code.
4. Formerly sealed base classes (`UnsealClasses`): Managed `override` methods run only through virtual ancestor or interface dispatch, never direct non-virtual C++ calls on statically typed formerly sealed classes.
5. Background threads touching IL2CPP objects: Attach `Task.Run` / `ThreadPool` workers via `using (MainThread.AttachToIl2Cpp())` or marshal back with `MainThread.Post(...)`.

## Privacy, Security & Build from Source

`spt-il2cpp-doctor` is an independent, free, open-source ([MIT](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/LICENSE)) community tool—not affiliated with or endorsed by the SPT (`SP-Tushonka`) or `BepInEx` teams. It is unobfuscated, offline (zero network calls or telemetry), and read-only on mod and game files (`-o` and `--sarif` block paths overlapping scanned inputs or SPT directories). Release notes live in [CHANGELOG.md](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/CHANGELOG.md). Need help, hit a false positive, or want to contribute? Open a [GitHub Issue](https://github.com/TerribleTurtle/spt-il2cpp-doctor/issues) or read [CONTRIBUTING.md](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/CONTRIBUTING.md).

```powershell
dotnet build -warnaserror
dotnet test --no-build
dotnet pack
```
