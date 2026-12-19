<img src="assets/icon.png" alt="spt-il2cpp-doctor" width="72" height="72" align="right" />

# spt-il2cpp-doctor

[![CI](https://github.com/TerribleTurtle/spt-il2cpp-doctor/actions/workflows/ci.yml/badge.svg)](https://github.com/TerribleTurtle/spt-il2cpp-doctor/actions/workflows/ci.yml)
[![CLI NuGet](https://img.shields.io/nuget/vpre/SptIl2CppDoctor.Cli?label=CLI%20NuGet)](https://www.nuget.org/packages/SptIl2CppDoctor.Cli)
[![Analyzers NuGet](https://img.shields.io/nuget/vpre/SptIl2CppDoctor.Analyzers?label=Analyzers%20NuGet)](https://www.nuget.org/packages/SptIl2CppDoctor.Analyzers)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/LICENSE)

Offline, read-only `.NET 10` CLI (`SptIl2CppDoctor.Cli`, no `--fix`) and optional gap-filling Roslyn IDE companion (`SptIl2CppDoctor.Analyzers`, opt-in `Alt+Enter` CodeFixes) for writing, auditing, and upgrading SPT 5.0 (`BepInXDX`, Unity 6 IL2CPP) client mods, with SPT 4.1-to-5.0 migration built in.

> **Start with official `SPTushonka.Analyzers.IL2CPP` first:** Referencing `EscapeFromTushonka.GameLibs` (from `nuget.sp-tushonka.com`) already gives you `[GameClass]` source generation and 37 official IDE rules (`SPT0001`-`SPT0404`, including built-in CodeFixes). Add `SptIl2CppDoctor.Cli` for offline binary/manifest checks and `inspect`, and optionally add `SptIl2CppDoctor.Analyzers` for gap-filling IDE rules, extra CodeFixes, and suppressors (overlapping IDE rules auto-defer by default).

**Verified against SPT 5.0 baseline:** `Il2CppInterop.Runtime` `1.6.25` · `BepInEx.Unity.IL2CPP` `6.0.0-be.86` · `EscapeFromTushonka.GameLibs` `1.3.5.1-48982.7` · `SPTushonka.Analyzers.IL2CPP` `1.3.5.1-48982.7` (`scan` and `inspect` warn offline if your local SPT 5.0 `BepInEx/core` DLLs drift).

Quick read-only try (`.NET 10`, zero install; [all install options: IDE Analyzers, Windows Zip, Global CLI](#install--clean-uninstall-020-preview8)):
```powershell
dnx SptIl2CppDoctor.Cli@0.2.0-preview.8 -- scan ./MyMod.sln --spt-dir D:\SPT5.0
```
*(Set `$env:SPT_DIR = "D:\SPT5.0"` once per shell as a default; `--spt5-dir` and `$env:SPT5_DIR` remain accepted aliases. Omitting `--spt-dir` runs in degraded mode (`CI_DEGRADED_MODE`): manifest checks always run, C# checks require a restored `net10.0` project (`dotnet restore` or local `<HintPath>`), and `MethodAddressToToken.db`, `.pdata`, and `diff-api` checks are skipped.)*

## Pick Your Workflow

| Your goal | What to add or run | What you get |
| :--- | :--- | :--- |
| Writing an SPT 5.0 mod in VS or Rider | Keep official `SPTushonka.Analyzers.IL2CPP` (via `EscapeFromTushonka.GameLibs`); optionally add `SptIl2CppDoctor.Analyzers` (`0.2.0-preview.8`) from `nuget.org` | Default `auto` mode adds 5 unique rules, 9 narrowed gap-fill subsets, 3 always-active `Alt+Enter` CodeFixes (`SPTIL003`, `012`, `022`; plus `020` on multi-ctor bypasses), and 2 suppressors (`SPTSUP01`-`SPTSUP02`); set `full` mode for all 22 rules (`SPTIL001`-`SPTIL022`) and 7 CodeFixes (dormant on non-IL2CPP projects) |
| Checking an EFT method before patching | `spt-il2cpp-doctor inspect EFT.AbstractGame.get_InRaid --spt-dir D:\SPT5.0` | Native RVA sharers, `SharedBodyGuard` status, `.pdata` leaf check, and 1-hop `[InlinedInto]` caller verdicts |
| Auditing a built SPT 5.0 mod | `dotnet build` then `spt-il2cpp-doctor scan --spt-dir D:\SPT5.0` (defaults to `.` and `$env:SPT_DIR`) | Unified manifest, compiled `.dll`, and full 22-rule Roslyn checks (37 rules total) grouped by certainty (`ConfirmedTrap` first) |
| Upgrading an SPT 4.1 mod or `method_N` | `spt-il2cpp-doctor scan ./MyMod41.dll --spt4-dir D:\SPT --spt-dir D:\SPT5.0` | EFT `0.16.9` -> `1.3.5.1` API diffs, detour traps, and inline SPT 5.0 symbol-rename candidates |

## How It Complements BepInXDX

SPT 5.0 client mods run on [`SP-Tushonka/BepInXDX`](https://github.com/SP-Tushonka/BepInXDX) and [`SP-Tushonka/Il2CppInterop`](https://github.com/SP-Tushonka/Il2CppInterop), with official compile-time checks provided by `SPTushonka.Analyzers.IL2CPP`. `SptIl2CppDoctor.Cli` reads your local SPT 5.0 interop assemblies, `MethodAddressToToken.db`, and `GameAssembly.dll` `.pdata` tables offline (read-only, no `--fix`) for `inspect`, compiled-DLL/manifest `scan` (all 37 rules), SARIF CI gating, and 4.1-to-5.0 migration. `SptIl2CppDoctor.Analyzers` is a separate compile-time C# IDE add-on (no `.db`/`.pdata`, no manifest rules, no `[GameClass]` generator) that auto-defers overlapping rules when `SPTushonka.Analyzers.IL2CPP` is active. Catch static traps before launch, then verify live gameplay under `BepInXDX`.

| Area | `spt-il2cpp-doctor` (CLI vs Optional IDE Add-On) | `BepInXDX` + `SP-Tushonka` (Official Stack) |
| :--- | :--- | :--- |
| `Source, JSON & manifests` | **IDE (`SptIl2CppDoctor.Analyzers`):** In default `auto` mode, fills gaps with 5 unique rules (`SPTIL002`, `003`+CodeFix, `012`+CodeFix, `015`, `022`+CodeFix), 9 narrowed subsets (`SPTIL001`, `007`, `011`, `013`, `016`, `017`, `018`, `020`, `021`, including non-public `[JsonProperty]` on `ItemTemplate`, 7 non-`ItemTemplate` native-JSON bases, generic IL2CPP interfaces, colon/dynamic field reflection, and managed `Newtonsoft.Json`), and 2 suppressors (`SPTSUP01`-`SPTSUP02`); `full` mode enables all 22 rules and 7 CodeFixes. **CLI (`SptIl2CppDoctor.Cli`):** Adds `.csproj`/`nuget.config` manifest rules (`SPTushonka.*` mapping, `net10.0`, `PREPATCH_VERSION_GATE`, `SERVER_PACKAGE_TRAP`). | CoreCLR 10 host and plugin loader plus official `SPTushonka.Analyzers.IL2CPP` (`[GameClass]` source generator, 37 `SPT0001`-`SPT0404` Roslyn rules, and built-in IDE CodeFixes pulled transitively via `EscapeFromTushonka.GameLibs`). |
| `Offline target inspection` | **CLI only:** `inspect <TypeOrMember> --spt-dir <dir>` prints `[ObfuscatedName]`, base/interface chains, `ValueType` box status, RVA sharers, `SharedBodyGuard` coverage, `.pdata` leaf status, and 1-hop `[InlinedInto]` caller verdicts without booting the game. | Generates `BepInEx/interop/*.dll` and `MethodAddressToToken.db` from `GameAssembly.dll` on first launch. |
| `Detour & signature checks` | **CLI:** Offline compiled-DLL and CI checks for shared RVAs (`SHARED_NATIVE_BODY`), `.pdata` leaf inlining, synthetic `[OverloadResolutionPriority(-1)]` overloads (`SPTIL007`), and full `[HarmonyPatch]` / `ModulePatch` coverage. **IDE:** Keeps `SPTIL007` synthetic overloads in `auto` mode and defers `SPTIL004`/`005`/`006`/`008`/`009` to upstream. | Official `SPTushonka.Analyzers.IL2CPP` compile-time rules (`SPT0001`-`SPT0404`) plus runtime `[Warning:Il2CppInterop]` checks (`PatchSignatureCheck`, `SharedBodyCheck`, including reflection-computed targets) and `SharedBodyGuard`. |
| `4.1 -> 5.0 upgrades` | **CLI only:** Built-in binary API diffs (`MOVED_ASSEMBLY`, `MISSING_TYPE`, `MISSING_MEMBER`) and inline or standalone `map-symbols` neighbor anchoring for `method_N` / `smethod_N` / `vmethod_N`. | Runs against the installed SPT 5.0 build. |

## Offline CLI Output (`inspect` & `scan`)

Check whether an SPT 5.0 target is safe to detour and resolve its 1-hop `[InlinedInto]` callers before writing a patch:

`spt-il2cpp-doctor inspect EFT.AbstractGame.get_InRaid --spt-dir D:\SPT5.0`:

```text
spt-il2cpp-doctor v0.2.0-preview.8 :: inspect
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

`spt-il2cpp-doctor scan Tyfon.UIFixes.dll --spt-dir D:\SPT5.0 --rule SPTIL008,SHARED_NATIVE_BODY --limit 1`:

```text
spt-il2cpp-doctor v0.2.0-preview.8 :: scan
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

1. Class injection pointer ctors and unhidden generic exports (`SPTIL010` + `SPTIL012`, 26 hits across 6 SPT 5.0 mods; in default `auto` mode `SPTIL010` defers to upstream `SPT0301`'s CodeFix while `SPTIL012`'s `[HideFromIl2Cpp]` `Alt+Enter` CodeFix stays active): Greenfield and ported SPT 5.0 plugins (including `Spt-Vzor` and `Fika-Plugin`) hit missing `public T(IntPtr ptr) : base(ptr)` constructors and generic methods exported to `ClassInjector` without `[HideFromIl2Cpp]`.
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

## Install & Clean Uninstall (`0.2.0-preview.8`)

> **Standalone developer tool:** Never extract `spt-il2cpp-doctor-0.2.0-preview.8-win-x64.zip` into `BepInEx/plugins/` or `user/mods/`. Both NuGet packages install strictly from `nuget.org` and never require `nuget.sp-tushonka.com`.

Requirements: Local SPT 5.0 install (`--spt-dir` or `$env:SPT_DIR`, alias `--spt5-dir` / `$env:SPT5_DIR`; launched once so `BepInEx/interop/*.dll` and `MethodAddressToToken.db` exist) is required for `inspect`, `diff-api`, and `map-symbols`, and optional (recommended) on `scan` and `check-patches` for full interop, `MethodAddressToToken.db`, and `GameAssembly.dll` `.pdata` checks. Without `--spt-dir`, `scan` runs in degraded mode (`CI_DEGRADED_MODE`), skips binary RVA/`.pdata`/`diff-api` checks, and needs a prior `dotnet restore` (or local `<HintPath>`) on `net10.0` projects to run C# Roslyn checks. Local SPT 4.1 install (`--spt4-dir` or `$env:SPT4_DIR`) is required alongside `--spt-dir` for `map-symbols` and optional with `--spt-dir` for inline `method_N` hints on `scan`, `check-patches`, and `diff-api`. The `.NET 10` SDK is only needed for `dotnet tool`/`dnx`, `Analyzers`, or building from source.

### 1. Optional Roslyn IDE Add-On & `Alt+Enter` CodeFixes (`SptIl2CppDoctor.Analyzers`)
Use official `SPTushonka.Analyzers.IL2CPP` first—`EscapeFromTushonka.GameLibs` installs it transitively (map `SPTushonka.*` in `nuget.config`, not only `SPTushonka.Modules`) for `[GameClass]` source generation and 37 `SPT0001`-`SPT0404` rules. Add `SptIl2CppDoctor.Analyzers` only if you want its gap-filling IDE rules, extra `BatchFixer` CodeFixes, or diagnostic suppressors (`SPTSUP01`-`SPTSUP02`; see [docs/RULES.md](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/docs/RULES.md) or `spt-il2cpp-doctor explain`). Compile-time C# source analysis only (no `.csproj`/`nuget.config` manifest rules, no `MethodAddressToToken.db`/`.pdata` binary checks, no `[GameClass]` generator); self-gates on `BepInEx.Unity.IL2CPP` (dormant on server, 4.1, or plain `.NET` projects), applies CodeFixes only on explicit `Alt+Enter` / Fix All, and never copies into mod output (`DevelopmentDependency` + `PrivateAssets="all"`):
```xml
<ItemGroup>
  <PackageReference Include="SptIl2CppDoctor.Analyzers" Version="0.2.0-preview.8" PrivateAssets="all" />
</ItemGroup>
```
**Coexistence with `SPTushonka.Analyzers.IL2CPP` (`SptIl2CppDoctorCoexistenceMode`):** By default (`<SptIl2CppDoctorCoexistenceMode>auto</SptIl2CppDoctorCoexistenceMode>`), `SptIl2CppDoctor.Analyzers` detects `SPTushonka.Analyzers.IL2CPP` automatically, defers 8 full-overlap IDE rules (`SPTIL004`, `005`, `006`, `008`, `009`, `010`, `014`, `019`), and narrows 9 partial-overlap rules (`SPTIL001`, `007`, `011`, `013`, `016`, `017`, `018`, `020`, `021`) to unique gap-filling subsets—leaving 5 always-active unique rules (`SPTIL002`, `003`+CodeFix, `012`+CodeFix, `015`, `022`+CodeFix), 9 narrowed subsets, 3 always-active CodeFixes (plus `SPTIL020` on multi-ctor bypasses), and `SPTSUP01`-`SPTSUP02` active (offline CLI `scan` always runs all 37 rules). Because several upstream `SPT*` rules default to `Warning`/`Hint` where `SPTIL*` defaults to `Error`/`Warning` (upstream `SPT0106` and `SPT0305` also lack `SPTIL014`/`SPTIL020`'s CodeFixes, and `auto` still defers if upstream `SPT*` rules are disabled in `.editorconfig`), set `<SptIl2CppDoctorCoexistenceMode>full</SptIl2CppDoctorCoexistenceMode>` (or elevate upstream IDs with `<WarningsAsErrors>`) to enable all 22 rules and all 7 CodeFixes (`SPTIL020` evaluates single-type constructors at `SymbolEnd` for live single-file squiggles); set `defer` to force narrowed mode explicitly. See the full coexistence matrix in [docs/RULES.md](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/docs/RULES.md#coexistence-with-sptushonkaanalyzersil2cpp).

Uninstall: Delete the `<PackageReference Include="SptIl2CppDoctor.Analyzers" ... />` line from your `.csproj`.

### 2. Standalone Windows Zip (No `.NET` SDK Required)
1. Download `spt-il2cpp-doctor-0.2.0-preview.8-win-x64.zip` from [GitHub Releases (`v0.2.0-preview.8`)](https://github.com/TerribleTurtle/spt-il2cpp-doctor/releases/tag/v0.2.0-preview.8) (bundles `README.md` and `MIT` `LICENSE`, with `checksums.txt`, SLSA provenance, and VirusTotal scan links published on the release page).
2. Extract to a standalone tools directory (for example `C:\tools\spt-il2cpp-doctor\`) and run `.\spt-il2cpp-doctor.exe scan <path> --spt-dir D:\SPT5.0`.
3. Uninstall: Delete the extracted directory.

### 3. `.NET 10` Global CLI Tool or One-Shot `dnx`
```powershell
# Install globally (preview) or update to latest preview
dotnet tool install --global SptIl2CppDoctor.Cli --version 0.2.0-preview.8
dotnet tool update --global SptIl2CppDoctor.Cli --prerelease

# Or run once without installing (.NET 10 dnx)
dnx SptIl2CppDoctor.Cli@0.2.0-preview.8 -- scan ./MyMod.sln --spt-dir D:\SPT5.0

# Uninstall cleanly
dotnet tool uninstall --global SptIl2CppDoctor.Cli
```

## CLI Commands & Coding-Agent Workflow

Common daily commands (with `$env:SPT_DIR` / `$env:SPT5_DIR` and optional `$env:SPT4_DIR` fallbacks):

```powershell
$env:SPT_DIR = "D:\SPT5.0"                                                      # Default when --spt-dir is omitted (--spt-dir / --spt5-dir overrides)
spt-il2cpp-doctor inspect EFT.AbstractGame.get_InRaid                           # Offline type/method, RVA, & 1-hop caller check
spt-il2cpp-doctor inspect EFT.Player --limit 10                                 # Bounded whole-type check (hides field accessors by default)
spt-il2cpp-doctor scan                                                          # Full manifest, DLL, and Roslyn pass on '.' (or pass ./MyMod.sln)
spt-il2cpp-doctor scan ./MyMod.sln --certainty ConfirmedTrap --limit 15 -f json # Bounded triage for coding agents
spt-il2cpp-doctor scan ./MyMod41.dll --spt4-dir D:\SPT --spt-dir D:\SPT5.0      # 4.1 scan with inline symbol-rename hints
spt-il2cpp-doctor scan ./MyMod.sln -o ../report.md --sarif ../report.sarif      # Guarded Markdown + SARIF 2.1.0 outputs (outside mod/SPT dirs)
spt-il2cpp-doctor map-symbols EFT.LocalGame.smethod_8 --spt4-dir D:\SPT --spt-dir D:\SPT5.0
spt-il2cpp-doctor explain SPTIL018                                              # Rule trigger + Before/After C# fix
```
Exit codes: `0` below `--fail-on` (default `error`), `1` threshold breached, `2` invalid usage or unreadable input. Pass `--fail-on warn` in CI to also fail on warnings (`SPTIL008`, `SHARED_NATIVE_BODY`, `MOVED_ASSEMBLY`); note that `--certainty ConfirmedTrap` excludes all `ApiDiffHandoff` rules, including `Error`-level `MISSING_TYPE` and `MISSING_MEMBER`, so keep a separate `--fail-on error` check (or omit `--certainty`) when gating API diffs. Subcommands `check-project`, `check-patches`, and `diff-api` run individual stages (`<command> --help` for options).

Coding agents: Follow the bounded companion loop in [skills/spt-il2cpp-porting/SKILL.md](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/skills/spt-il2cpp-porting/SKILL.md). JSON outputs conform to Draft 2020-12 schemas ([doctor-report.v1.schema.json](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/schemas/doctor-report.v1.schema.json), [symbol-mapping.v1.schema.json](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/schemas/symbol-mapping.v1.schema.json), [inspect.v1.schema.json](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/schemas/inspect.v1.schema.json)).

## Diagnostic Rule Categories (37 Rules + 7 IDE CodeFixes + 2 Suppressors)

Full per-rule triggers, CodeFix coverage, and Before/After C# fixes live in [docs/RULES.md](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/docs/RULES.md) or via `spt-il2cpp-doctor explain [ruleId]`:

| Category | Rules | What It Catches |
| :--- | :--- | :--- |
| `Lifecycle` | `SPTIL001`-`SPTIL002`, `SPTIL022` (CodeFix) | Mono `BaseUnityPlugin` inheritance, stranded `MonoBehaviour` callbacks on `BasePlugin`, and legacy BepInEx 5 `Chainloader` APIs (`IL2CPPChainloader.Instance`) |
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

Static analysis never executes the game loop. After clearing static findings, boot SPT 5.0 under `BepInXDX` and check these 5 runtime items:
1. Dynamic reflection targets (`UNRESOLVED_DYNAMIC_TARGET`) and `Il2CppInjection.RegisterAll(...)`: Check `BepInEx/LogOutput.log` at startup for clean plugin/type registration and zero `[Warning:Il2CppInterop]` notices from `BepInXDX` (`PatchSignatureCheck`, `SharedBodyCheck`/`SharedBodyGuard`, and inlining checks) on config-driven `GetTargetMethod()` queries and `*_PDM_*` local functions.
2. EFT `0.16.9` -> `1.3.5.1` gameplay changes: Reconcile `ApiDiffHandoff` findings and behavioral changes across refactored game systems.
3. Unity 6 (`6000.5.48982`) AssetBundles and shaders: Re-export custom `.bundle` files for Unity 6, pin permanent assets when needed with `Il2CppAssets.KeepLoaded()`, and re-attach stripped `[SerializeField]` scripts in code.
4. Formerly sealed base classes (`UnsealClasses`): Managed `override` methods run only through virtual ancestor or interface dispatch, never direct non-virtual C++ calls on statically typed formerly sealed classes.
5. Background threads touching IL2CPP objects: Attach `Task.Run` / `ThreadPool` workers via `using (MainThread.AttachToIl2Cpp())` or marshal back with `MainThread.Post(...)`.

## Privacy, Security & Build from Source

`spt-il2cpp-doctor` is an independent, free, open-source ([MIT](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/LICENSE)) community tool—not affiliated with or endorsed by the SPT (`SP-Tushonka`) or `BepInEx` teams. It is unobfuscated and offline (zero network calls or telemetry); the CLI is strictly read-only on mod and game files (no `--fix`; `-o` and `--sarif` block paths overlapping scanned inputs or SPT directories), while IDE CodeFixes edit C# source only when explicitly invoked via `Alt+Enter`. Release notes live in [CHANGELOG.md](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/CHANGELOG.md). Need help, hit a false positive, or want to contribute? Open a [GitHub Issue](https://github.com/TerribleTurtle/spt-il2cpp-doctor/issues) or read [CONTRIBUTING.md](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/CONTRIBUTING.md).

```powershell
dotnet build -warnaserror
dotnet test --no-build
dotnet pack
```
