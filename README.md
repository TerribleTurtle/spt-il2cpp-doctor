<img src="assets/icon.png" alt="spt-il2cpp-doctor" width="72" height="72" align="right" />

# spt-il2cpp-doctor

[![CI](https://github.com/TerribleTurtle/spt-il2cpp-doctor/actions/workflows/ci.yml/badge.svg)](https://github.com/TerribleTurtle/spt-il2cpp-doctor/actions/workflows/ci.yml)
[![CLI NuGet](https://img.shields.io/nuget/v/SptIl2CppDoctor.Cli?label=CLI%20NuGet)](https://www.nuget.org/packages/SptIl2CppDoctor.Cli)
[![Analyzers NuGet](https://img.shields.io/nuget/v/SptIl2CppDoctor.Analyzers?label=Analyzers%20NuGet)](https://www.nuget.org/packages/SptIl2CppDoctor.Analyzers)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/LICENSE)

Offline, read-only `.NET 10` CLI for **porting SPT 4.1 client mods to SPT 5.0** (`BepInXDX`, Unity 6 IL2CPP), **inspecting EFT IL2CPP methods before patching**, and **auditing SPT 5.0 mods across game updates**.

**Verified against SPT 5.0 baseline:** `SPTushonka.Modules` `5.0.0` · `Il2CppInterop.Runtime` `1.6.30` · `BepInEx.Unity.IL2CPP` `6.0.0-be.104` · `EscapeFromTushonka.GameLibs` `1.3.5.1-48982.8` · `SPTushonka.Analyzers.IL2CPP` `1.3.5.1-48982.8` (text and Markdown reports warn offline if local `Il2CppInterop.Runtime` or `BepInEx.Unity.IL2CPP` DLLs drift).

Quick read-only try (`.NET 10`, zero install; [all install options: Windows Zip, Global CLI, Optional IDE Analyzers](#install--clean-uninstall-130)):
```powershell
dnx SptIl2CppDoctor.Cli@1.3.0 -- scan ./MyMod41.dll --spt4-dir D:\SPT --spt-dir D:\SPT5.0
```
*(For an SPT 5.0 solution, run `dnx SptIl2CppDoctor.Cli@1.3.0 -- scan ./MyMod.sln --spt-dir D:\SPT5.0`. Set `$env:SPT_DIR = "D:\SPT5.0"` once per shell as a default; `--spt5-dir` / `$env:SPT5_DIR` remain accepted aliases, though the `--spt-dir` and `--spt5-dir` CLI flags cannot be combined.)*

## Pick Your Workflow

| Goal | What to run | What you get |
| :--- | :--- | :--- |
| **Port an SPT 4.1 mod to 5.0** | `spt-il2cpp-doctor scan ./MyMod41.dll --spt4-dir D:\SPT --spt-dir D:\SPT5.0` | Moved/removed EFT APIs, broken transpilers, inlined detours, and inline `method_N` rename matches in under a second |
| **Find a renamed `method_N` / `smethod_N`** | `spt-il2cpp-doctor map-symbols EFT.LocalGame.smethod_8 --spt4-dir D:\SPT --spt-dir D:\SPT5.0` | Ranked SPT 5.0 method rename candidates anchored by neighboring methods and signatures |
| **Check an EFT method before patching** | `spt-il2cpp-doctor inspect EFT.AbstractGame.get_InRaid --spt-dir D:\SPT5.0` | Inlining status, safe 1-hop `[InlinedInto]` replacement callers, shared native RVAs, `SharedBodyGuard`, and `.pdata` leaf status |
| **Audit an SPT 5.0 `.sln` or `.dll`** | `dotnet build` then `spt-il2cpp-doctor scan --spt-dir D:\SPT5.0` | Full 46-rule manifest, compiled `.dll`, and C# check grouped by certainty (`ConfirmedTrap` first) |
| **Optional IDE companion (VS / Rider)** | Keep official `SPTushonka.Analyzers.IL2CPP` (bundled with `EscapeFromTushonka.GameLibs`); optionally add `SptIl2CppDoctor.Analyzers` (`1.3.0`) | Adds gap-filling IDE rules, extra `Alt+Enter` CodeFixes, and 2 suppressors (`SPTSUP01`–`SPTSUP02`); overlapping rules auto-defer by default |

## Porting & Inspection Examples

Find where an obfuscated 4.1 method moved in SPT 5.0:
```text
> spt-il2cpp-doctor map-symbols EFT.LocalGame.smethod_8 --spt4-dir D:\SPT --spt-dir D:\SPT5.0
[High] EFT.LocalGame.smethod_8 -> [Assembly-CSharp]EFT.LocalGame.ModifyBossWaveSettings (score=96.0, window=[ModifySettings .. CreateBotByProfile] (sharedAnchors=10))
  5.0 sig: static Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<BossLocationSpawn> ModifyBossWaveSettings(...)
```

Check whether an EFT method is safe to patch before launching the game:
```text
> spt-il2cpp-doctor inspect EFT.AbstractGame.get_InRaid --spt-dir D:\SPT5.0
spt-il2cpp-doctor v1.3.0 :: inspect
Check scope: Full SPT 5.0 checks (interop DLLs, MethodAddressToToken.db, and GameAssembly.dll .pdata).

[InlinedByCallers] System.Boolean get_InRaid() (token=0x06017A15, backing=NativeMethod)
  Native: rva=0x254D250, sharedCount=1, sharedBodyGuard=NotShared, pdata=present, callerCount=0
  InlinedInto: count=5, directCalls=0
  1-Hop Callers & Forwarders:
    - (InlinedCaller) EFT.Skill.get_IsInRaid() -> [Patchable] [Assembly-CSharp]EFT.Skill.get_IsInRaid (token=0x0601AE1E, rva=0x927750)
    - (InlinedCaller) EFT.UI.GUISounds.UseStandardUIRouting() -> [Patchable] [Assembly-CSharp]EFT.UI.GUISounds.UseStandardUIRouting (token=0x0602B7D4, rva=0x1505EE0)
    ... (3 more callers)
```

Scan a compiled mod or solution for IL2CPP traps:
```text
> spt-il2cpp-doctor scan ./MyMod.dll --spt-dir D:\SPT5.0 --rule SPTIL008,SHARED_NATIVE_BODY --limit 1
spt-il2cpp-doctor v1.3.0 :: scan
Check scope: Full SPT 5.0 checks (interop DLLs, MethodAddressToToken.db, and GameAssembly.dll .pdata).

=== ConfirmedTrap — Must-Fix Runtime & Compile Traps (1) ===
[Warning][ConfirmedTrap] SPTIL008: Target 'EFT.UI.TransferItemsScreen.TryCloseScreen' is AOT-inlined into ...MoveNext() (0 direct native calls); calls from those functions skip this patch.
  Fix: Patch the inlining caller(s): EFT.UI.TransferItemsScreen+TransferItemsScreenController+_CloseScreenInterruption_d__11.MoveNext().
```

## Install & Clean Uninstall (`1.3.0`)

> **Standalone developer tool — not a game mod.** Never extract `spt-il2cpp-doctor-1.3.0-win-x64.zip` into `BepInEx/plugins/` or `user/mods/`. Both NuGet packages install from `nuget.org` and never require `nuget.sp-tushonka.com`.

**Requirements:** Point `--spt-dir` (or `$env:SPT_DIR`) at an SPT 5.0 install (or its `BepInEx/interop` directory) that has been launched once so `BepInEx/interop/*.dll` and `MethodAddressToToken.db` exist. Pass `--spt4-dir` (or `$env:SPT4_DIR`) alongside it for 4.1 `map-symbols` and inline `method_N` hints. Without `--spt-dir`, `scan` runs in degraded mode (`CI_DEGRADED_MODE`) and skips binary RVA/`.pdata`/`diff-api` checks.

### 1. Standalone Windows Zip (No `.NET` SDK Required)
1. Download `spt-il2cpp-doctor-1.3.0-win-x64.zip` from [GitHub Releases (`v1.3.0`)](https://github.com/TerribleTurtle/spt-il2cpp-doctor/releases/tag/v1.3.0) (includes `README.md`, `LICENSE`, SHA-256 `checksums.txt`, SLSA provenance, and VirusTotal links).
2. Extract to a standalone tools folder (for example `C:\tools\spt-il2cpp-doctor\`) and run `.\spt-il2cpp-doctor.exe scan <path> --spt-dir D:\SPT5.0`.
3. **Uninstall:** Delete the extracted folder.

### 2. `.NET 10` Global CLI Tool or One-Shot `dnx`
```powershell
# Install globally or update to latest
dotnet tool install --global SptIl2CppDoctor.Cli --version 1.3.0
dotnet tool update --global SptIl2CppDoctor.Cli

# Or run once without installing (.NET 10 dnx)
dnx SptIl2CppDoctor.Cli@1.3.0 -- scan ./MyMod.sln --spt-dir D:\SPT5.0

# Uninstall cleanly
dotnet tool uninstall --global SptIl2CppDoctor.Cli
```

### 3. Optional Roslyn IDE Companion (`SptIl2CppDoctor.Analyzers`)
Referencing `EscapeFromTushonka.GameLibs` already gives you official `SPTushonka.Analyzers.IL2CPP` (`[GameClass]` generation and 37 `SPT0001`–`SPT0404` rules; make sure `nuget.config` maps wildcard `SPTushonka.*` to `nuget.sp-tushonka.com`). Add `SptIl2CppDoctor.Analyzers` only if you want extra gap-filling IDE rules, `Alt+Enter` CodeFixes, or suppressors (`SPTSUP01`–`SPTSUP02`):
```xml
<ItemGroup>
  <PackageReference Include="SptIl2CppDoctor.Analyzers" Version="1.3.0" PrivateAssets="all" />
</ItemGroup>
```
By default (`<SptIl2CppDoctorCoexistenceMode>auto</SptIl2CppDoctorCoexistenceMode>`), overlapping IDE rules auto-defer when `SPTushonka.Analyzers.IL2CPP` is active, avoiding duplicate squiggles (dormant on non-IL2CPP projects; CodeFixes run only on explicit `Alt+Enter`). Set `<SptIl2CppDoctorCoexistenceMode>full</SptIl2CppDoctorCoexistenceMode>` (or elevate upstream IDs with `<WarningsAsErrors>`) if you want all 30 rules and 9 CodeFixes active or if upstream rules are disabled in `.editorconfig`. See [docs/RULES.md](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/docs/RULES.md#coexistence-with-sptushonkaanalyzersil2cpp) for the full coexistence matrix. **Uninstall:** Remove the `<PackageReference>` line.

## CLI Commands & CI / Agent Output

```powershell
$env:SPT_DIR = "D:\SPT5.0"                                                      # Default for --spt-dir
spt-il2cpp-doctor scan ./MyMod41.dll --spt4-dir D:\SPT                          # Porting scan with inline method_N hints
spt-il2cpp-doctor map-symbols EFT.LocalGame.smethod_8 --spt4-dir D:\SPT         # Rank 4.1 -> 5.0 rename matches
spt-il2cpp-doctor inspect EFT.AbstractGame.get_InRaid                           # Offline method, RVA & 1-hop caller check
spt-il2cpp-doctor inspect EFT.Player --limit 10                                 # Bounded type check (add --members for properties/fields or --include-field-accessors)
spt-il2cpp-doctor inspect 'EFT.HealthSystem.BaseHealthController`1+BodyPartHealHelper' --members  # Single-quote `N in PowerShell, or use <T> syntax
spt-il2cpp-doctor scan                                                          # Full 46-rule scan on '.'
spt-il2cpp-doctor scan ./MyMod.sln --certainty ConfirmedTrap --limit 15 -f json # Bounded JSON for coding agents
spt-il2cpp-doctor scan ./MyMod.sln -o ../report.md --sarif ../report.sarif      # Guarded Markdown + SARIF 2.1.0 outputs
spt-il2cpp-doctor explain SPTIL018                                              # Rule trigger + Before/After C# fix
```
Exit codes: `0` below `--fail-on` (default `error`), `1` threshold breached on analysis commands, `2` invalid usage or unreadable input (`inspect`, `map-symbols`, and `explain` exit `0` or `2`). Pass `--fail-on warn` in CI to also fail on warnings (`SPTIL008`, `SHARED_NATIVE_BODY`, `MOVED_ASSEMBLY`); source-level `#pragma warning disable SPTIL009` / `[SuppressMessage]` waivers on intentionally guarded shared-generic patches are honored by CLI `scan` when scanning `.sln`/`.csproj` source (raw compiled-DLL-only scans stay strict). Note that `--certainty ConfirmedTrap` omits `ApiDiffHandoff` rules (`MISSING_TYPE`, `MISSING_MEMBER`), so keep an unfiltered `--fail-on error` check when gating API diffs. Individual stages are available via `check-project`, `check-patches`, and `diff-api` (`<command> --help`).

For coding agents, use the drop-in workflow in [skills/spt-il2cpp-porting/SKILL.md](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/skills/spt-il2cpp-porting/SKILL.md). JSON outputs conform to Draft 2020-12 schemas ([doctor-report](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/schemas/doctor-report.v1.schema.json), [symbol-mapping](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/schemas/symbol-mapping.v1.schema.json), [inspect](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/schemas/inspect.v1.schema.json), [explain](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/schemas/explain.v1.schema.json)).

## Rule Categories (46 Rules · 9 IDE CodeFixes · 2 Suppressors)

Full triggers, coexistence details, and Before/After C# fixes live in [docs/RULES.md](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/docs/RULES.md) or via `spt-il2cpp-doctor explain [ruleId]`:

| Category | Rules | What It Catches |
| :--- | :--- | :--- |
| `ApiDiff` & `Manifest` | `MOVED_ASSEMBLY`, `MISSING_TYPE`, `MISSING_MEMBER`, `LEGACY_FRAMEWORK`, `SPTIL003` (CodeFix), `TARGET_FRAMEWORK_MISMATCH`, `NUGET_SOURCE_MAPPING`, `SERVER_PACKAGE_TRAP`, `PREPATCH_VERSION_GATE`, `LEGACY_SPT_GUID`, `LEGACY_SPT_DATA_PATH`, `INTEROP_ASSEMBLY_SHADOW` | EFT 4.1 -> 5.0 moved/removed types, legacy Mono refs, non-`net10.0` targets, `nuget.config` mapping mistakes, server-only packages, `PrePatch` version gates, bare `[BepInDependency]` ranges, legacy `com.spt.*` / `SPT_Data` literals, and plugin/output DLLs shadowing `BepInEx/interop/` |
| `Patching` | `SPTIL004`–`SPTIL009`, `SHARED_NATIVE_BODY`, `MISSING_TARGET`, `UNRESOLVED_DYNAMIC_TARGET` | Removed transpilers, `___field` injection, signature mismatches, field accessors, AOT-inlined detours (`.pdata` + `[InlinedInto]`), shared generics, COMDAT-folded RVAs, and missing/dynamic targets |
| `Lifecycle` & `ClassInjection` | `SPTIL001`–`SPTIL002`, `SPTIL022` (CodeFix), `SPTIL010` (CodeFix), `SPTIL011`, `SPTIL012` (CodeFix), `SPTIL017`, `SPTIL020` (CodeFix), `SPTIL024` (CodeFix), `SPTIL025`, `SPTIL030` | Mono `BaseUnityPlugin`, stranded `MonoBehaviour` callbacks, legacy `Chainloader` APIs, missing `(IntPtr)` ctors, omitted `DerivedConstructorBody` / `InvokeBaseConstructor`, unhidden generic exports, incomplete `RegisterTypeOptions.Interfaces` / `[Il2CppImplements]`, custom managed enums in generated IL2CPP generics, non-abstract generic managed `Il2CppObjectBase` subclasses, and bad `: base(...)` chaining |
| `TypeBoundary`, `RuntimeFootgun`, `Serialization`, `Threading` & `Reflection` | `SPTIL013`, `SPTIL014` (CodeFix), `SPTIL015`, `SPTIL016`, `SPTIL018`, `SPTIL019` (CodeFix), `SPTIL021`, `SPTIL023` (CodeFix), `SPTIL026`, `SPTIL027`, `SPTIL028`, `SPTIL029` | Broken casts/`is`/`as`/patterns across IL2CPP boundaries, generic `AddDisposable<T>` delegate binding, uncloned & fresh-box `ValueType` mutations, plain C# fields on native-JSON models, managed JSON on `Il2CppObjectBase`, leaked `MainThread.AttachToIl2Cpp()` scopes, bare `await` on `Il2CppSystem` `Task`, CLR field & `Type[]` reflection traps, managed `T[]` out-buffers, `ConditionalWeakTable` keyed on IL2CPP wrappers, and interface reference equality |
| `Environment` & `Suppressors` | `CI_DEGRADED_MODE`, `UNBUILT_PROJECT_ASSEMBLY`, `SPTSUP01`–`SPTSUP02` | Skipped binary checks, missing built mod DLLs, and false `BepInEx002` / `IDE0051` IDE warnings |

## Verify at Runtime in BepInXDX

Static analysis never runs the game loop. After clearing static findings, launch SPT 5.0 under `BepInXDX` and check:
1. `BepInEx/LogOutput.log` for clean startup, `Il2CppInjection.RegisterAll(...)`, dynamic `GetTargetMethod()` bindings, zero `BepInXDX` `Ignored ...` assembly-shadow notices, and zero `[Warning:Il2CppInterop]` detour warnings.
2. Gameplay behavior changes from EFT 4.1 -> 5.0 across refactored systems.
3. Unity 6 (`6000.5.7f1`) AssetBundles and shaders (re-export custom `.bundle` files and re-attach stripped `[SerializeField]` scripts in code).
4. Formerly sealed base classes (`override` methods run only through virtual ancestor or interface dispatch).
5. Background `Task.Run` / `ThreadPool` threads touching IL2CPP objects (`using (MainThread.AttachToIl2Cpp())` or `MainThread.Post(...)`).
6. Raid-scoped `Il2CppObjectBase` static caches (`Dictionary`/`List`/`HashSet`) cleared on `GameWorld.OnDispose` so strong native GCHandles do not leak across raids.

## How this is built

AI writes the code; I handle the design, testing, and maintenance.

## Privacy, Security & Build from Source

`spt-il2cpp-doctor` is a free, open-source ([MIT](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/LICENSE)), independent community tool—not affiliated with the SPT (`SP-Tushonka`) or `BepInEx` teams. It runs completely offline with zero network calls or telemetry, and the CLI is strictly read-only on mod and game files. See [CHANGELOG.md](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/CHANGELOG.md), [CONTRIBUTING.md](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/CONTRIBUTING.md), or open a [GitHub Issue](https://github.com/TerribleTurtle/spt-il2cpp-doctor/issues).

```powershell
dotnet build -warnaserror
dotnet test --no-build
dotnet pack
```
