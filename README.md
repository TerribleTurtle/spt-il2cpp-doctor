<img src="assets/icon.png" alt="spt-il2cpp-doctor" width="72" height="72" align="right" />

# spt-il2cpp-doctor

[![CI](https://github.com/TerribleTurtle/spt-il2cpp-doctor/actions/workflows/ci.yml/badge.svg)](https://github.com/TerribleTurtle/spt-il2cpp-doctor/actions/workflows/ci.yml)
[![CLI NuGet](https://img.shields.io/nuget/v/SptIl2CppDoctor.Cli?label=CLI%20NuGet)](https://www.nuget.org/packages/SptIl2CppDoctor.Cli)
[![Analyzers NuGet](https://img.shields.io/nuget/v/SptIl2CppDoctor.Analyzers?label=Analyzers%20NuGet)](https://www.nuget.org/packages/SptIl2CppDoctor.Analyzers)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/LICENSE)

Offline, read-only `.NET 10` CLI for porting SPT 4.1 client mods to SPT 5.0 (`BepInXDX`, Unity 6 IL2CPP), inspecting EFT IL2CPP methods before patching, and auditing SPT 5.0 mods across game updates.

**Verified against SPT 5.0 baseline:** `SPTushonka.Modules` `5.0.1` · `Il2CppInterop.Runtime` `1.6.30` · `BepInEx.Unity.IL2CPP` `6.0.0-be.106` · `EscapeFromTushonka.GameLibs` `1.3.5.1-48982.8` · `SPTushonka.Analyzers.IL2CPP` `1.3.5.1-48982.8` (text and Markdown reports warn offline if local `Il2CppInterop.Runtime` or `BepInEx.Unity.IL2CPP` DLLs drift).

Quick read-only try (`.NET 10`, zero install; [all install options: Windows Zip, Global CLI, Optional IDE Analyzers](#install--clean-uninstall-163)):
```powershell
dnx SptIl2CppDoctor.Cli@1.6.3 -- scan ./MyMod41.dll --spt4-dir D:\SPT --spt-dir D:\SPT5.0
```
*(For an SPT 5.0 solution, run `dnx SptIl2CppDoctor.Cli@1.6.3 -- scan ./MyMod.sln --spt-dir D:\SPT5.0`. Set `$env:SPT_DIR = "D:\SPT5.0"` once per shell; `--spt5-dir` / `$env:SPT5_DIR` also work as aliases.)*

## Pick Your Workflow

| Goal | What to run | What you get |
| :--- | :--- | :--- |
| Port an SPT 4.1 mod to 5.0 | `spt-il2cpp-doctor scan ./MyMod41.dll --spt4-dir D:\SPT --spt-dir D:\SPT5.0` | Moved/removed EFT APIs, broken transpilers, inlined detours, and inline `method_N` rename matches in under a second |
| Find a renamed `method_N` / `smethod_N` | `spt-il2cpp-doctor map-symbols EFT.LocalGame.smethod_8 --spt4-dir D:\SPT --spt-dir D:\SPT5.0` | Ranked SPT 5.0 method rename candidates anchored by neighboring methods and signatures |
| Discover EFT types or crash RVAs offline | `spt-il2cpp-doctor find HealthController --spt-dir D:\SPT5.0` | Fast substring search across interop types/`[ObfuscatedName]` (`GClass*`), or `find --rva <addr>` crash-offset symbolication (with x64 `.pdata` chain unwinding) |
| Check an EFT method before patching | `spt-il2cpp-doctor inspect EFT.AbstractGame.get_InRaid --spt-dir D:\SPT5.0` | Inlining status, 1–3 hop `[InlinedInto]` replacement callers, shared native RVAs, `SharedBodyGuard`, and `.pdata` leaf status |
| Audit an SPT 5.0 `.sln`, `.dll`, or `BepInEx/plugins/` | `spt-il2cpp-doctor scan D:\SPT5.0\BepInEx\plugins --spt-dir D:\SPT5.0` | Full 53-rule audit with wipe-proof `diff-api` type-drift, duplicate `[BepInPlugin]` GUIDs, `sptushonka/` separation, and per-DLL clean/broken summary |
| Optional IDE companion (VS / Rider) | Keep official `SPTushonka.Analyzers.IL2CPP` (bundled with `EscapeFromTushonka.GameLibs`); optionally add `SptIl2CppDoctor.Analyzers` (`1.6.3`) | Adds gap-filling IDE rules, extra `Alt+Enter` CodeFixes, and 2 suppressors (`SPTSUP01`–`SPTSUP02`); overlapping rules auto-defer by default |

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
spt-il2cpp-doctor v1.6.3 :: inspect
Check scope: Full SPT 5.0 checks (interop DLLs, MethodAddressToToken.db, and GameAssembly.dll .pdata).

[InlinedByCallers] System.Boolean get_InRaid() (token=0x06017A15, backing=NativeMethod)
  Native: rva=0x254D250, pdata=present, callerCount=0
  InlinedInto: count=5, directCalls=0
  1-Hop Callers & Forwarders:
    - (InlinedCaller) EFT.Skill.get_IsInRaid() -> [Patchable] [Assembly-CSharp]EFT.Skill.get_IsInRaid (token=0x0601AE1E, rva=0x927750)
    - (InlinedCaller) EFT.UI.GUISounds.UseStandardUIRouting() -> [Patchable] [Assembly-CSharp]EFT.UI.GUISounds.UseStandardUIRouting (token=0x0602B7D4, rva=0x1505EE0)
    ... (3 more callers)
```

Scan a compiled mod or solution for IL2CPP traps:
```text
> spt-il2cpp-doctor scan ./MyMod.dll --spt-dir D:\SPT5.0 --rule SPTIL008,SHARED_NATIVE_BODY --limit 1
spt-il2cpp-doctor v1.6.3 :: scan
Check scope: Full SPT 5.0 checks (interop DLLs, MethodAddressToToken.db, and GameAssembly.dll .pdata).

=== ConfirmedTrap — Must-Fix Runtime & Compile Traps (1) ===
[Warning][ConfirmedTrap] SPTIL008: Target 'EFT.UI.TransferItemsScreen.TryCloseScreen' (RVA 0x1737B70) is AOT-inlined into ...MoveNext() (0 direct native calls); calls from those functions skip this patch.
  Fix: Patch the inlining caller(s): EFT.UI.TransferItemsScreen+TransferItemsScreenController+_CloseScreenInterruption_d__11.MoveNext().
```

## Install & Clean Uninstall (`1.6.3`)

> Standalone developer tool, not a game mod. Never extract `spt-il2cpp-doctor-1.6.3-win-x64.zip` into `BepInEx/plugins/` or `user/mods/`. Both NuGet packages install from `nuget.org` and never require `nuget.sp-tushonka.com`.

Requirements: point `--spt-dir` (or `$env:SPT_DIR`) at an SPT 5.0 install (or its `BepInEx` / `BepInEx/interop` directory) that has been launched once so `BepInEx/interop/*.dll` and `MethodAddressToToken.db` exist. Pass `--spt4-dir` (or `$env:SPT4_DIR`) alongside it for 4.1 `map-symbols` and inline `method_N` hints. Without `--spt-dir`, `scan` runs in degraded mode (`CI_DEGRADED_MODE`) and skips binary RVA/`.pdata`/`diff-api` checks.

### 1. Standalone Windows Zip (No `.NET` SDK Required)
1. Download `spt-il2cpp-doctor-1.6.3-win-x64.zip` from [GitHub Releases (`v1.6.3`)](https://github.com/TerribleTurtle/spt-il2cpp-doctor/releases/tag/v1.6.3) (includes `README.md`, `LICENSE`, SHA-256 `checksums.txt`, SLSA provenance, and VirusTotal links).
2. Extract to a standalone tools folder (for example `C:\tools\spt-il2cpp-doctor\`) and run `.\spt-il2cpp-doctor.exe scan <path> --spt-dir D:\SPT5.0`.
3. To uninstall, delete the extracted folder.

### 2. `.NET 10` Global CLI Tool or One-Shot `dnx`
```powershell
# Install globally or update to latest
dotnet tool install --global SptIl2CppDoctor.Cli --version 1.6.3
dotnet tool update --global SptIl2CppDoctor.Cli

# Or run once without installing (.NET 10 dnx)
dnx SptIl2CppDoctor.Cli@1.6.3 -- scan ./MyMod.sln --spt-dir D:\SPT5.0

# Uninstall cleanly
dotnet tool uninstall --global SptIl2CppDoctor.Cli
```

### 3. Optional Roslyn IDE Companion (`SptIl2CppDoctor.Analyzers`)
`EscapeFromTushonka.GameLibs` already ships official `SPTushonka.Analyzers.IL2CPP` (`[GameClass]` and 37 `SPT0001`–`SPT0404` rules; map `SPTushonka.*` to `nuget.sp-tushonka.com` in `nuget.config`). Add `SptIl2CppDoctor.Analyzers` only if you want extra gap-filling rules, `Alt+Enter` CodeFixes, or suppressors (`SPTSUP01`–`SPTSUP02`):
```xml
<ItemGroup>
  <PackageReference Include="SptIl2CppDoctor.Analyzers" Version="1.6.3" PrivateAssets="all" />
</ItemGroup>
```
- Default (`<SptIl2CppDoctorCoexistenceMode>auto</SptIl2CppDoctorCoexistenceMode>`): overlapping rules auto-defer when `SPTushonka.Analyzers.IL2CPP` is active, preventing duplicate squiggles. Dormant on non-IL2CPP projects; CodeFixes run only on `Alt+Enter`.
- Full mode: set `<SptIl2CppDoctorCoexistenceMode>full</SptIl2CppDoctorCoexistenceMode>` (or elevate upstream IDs with `<WarningsAsErrors>`) to run all 36 rules + 10 CodeFixes or override `.editorconfig` disables. See the [coexistence matrix](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/docs/RULES.md#coexistence-with-sptushonkaanalyzersil2cpp).
- To uninstall, remove the `<PackageReference>` line.

## CLI Commands & Output Formats

```powershell
# Set SPT 5.0 root for this shell (or persist once for Rider / VS / new Windows terminals)
$env:SPT_DIR = "D:\SPT5.0"
[Environment]::SetEnvironmentVariable("SPT_DIR", "D:\SPT5.0", "User")

# Porting scan with inline method_N hints and rename ranking
spt-il2cpp-doctor scan ./MyMod41.dll --spt4-dir D:\SPT
spt-il2cpp-doctor map-symbols EFT.LocalGame.smethod_8 --spt4-dir D:\SPT

# Offline type/[ObfuscatedName] discovery and crash-offset RVA symbolication
spt-il2cpp-doctor find HealthController
spt-il2cpp-doctor find --rva GameAssembly.dll+0x254D264

# Offline method, RVA, 1-3 hop caller, filter, and member inspection
spt-il2cpp-doctor inspect EFT.AbstractGame.get_InRaid --caller-depth 2
spt-il2cpp-doctor inspect EFT.Player --filter Health --patchable-only --limit 10
spt-il2cpp-doctor inspect 'EFT.HealthSystem.BaseHealthController`1+BodyPartHealHelper' --members

# Full 53-rule scans, baselines, path redaction, JSON, SARIF, and rule explanations
spt-il2cpp-doctor scan
spt-il2cpp-doctor scan ./MyMod.sln --certainty ConfirmedTrap --limit 15 -f json
spt-il2cpp-doctor scan ./MyMod.sln --baseline ../prev-report.json --exclude-rule CI_DEGRADED_MODE
spt-il2cpp-doctor scan ./MyMod.sln -o ../report.md --sarif ../report.sarif --redact-paths
spt-il2cpp-doctor explain SPTIL018
```
- Exit codes: `0` below `--fail-on` (default `error`), `1` threshold breached, `2` invalid usage/input (`inspect`, `find`, `map-symbols`, `explain` exit `0` or `2`). Pass `--fail-on warn` in CI to fail on warnings too.
- Waivers & filtering: CLI `scan` honors `#pragma warning disable` / `[SuppressMessage]` for shared patch rules (`SPTIL004`–`SPTIL009`, `SPTIL035`, `SPTIL037`, including unbuilt `.pdata` `SPTIL008`) and `[SuppressMessage("SptIl2CppDoctor", "SHARED_NATIVE_BODY"|"UNRESOLVED_DYNAMIC_TARGET")]` in `.sln`/`.csproj` source (raw `.dll` scans stay strict). `--baseline <prev.json>` gates strictly on new findings; `--redact-paths` scrubs local paths for sharing. `--certainty ConfirmedTrap` omits `ApiDiffHandoff` rules, so keep an unfiltered `--fail-on error` check for API diffs. Individual stages: `check-project`, `check-patches`, `diff-api` (`<command> --help`).
- Schemas & automation: JSON output conforms to Draft 2020-12 ([doctor-report](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/schemas/doctor-report.v1.schema.json), [symbol-mapping](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/schemas/symbol-mapping.v1.schema.json), [inspect](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/schemas/inspect.v1.schema.json), [find](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/schemas/find.v1.schema.json), [explain](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/schemas/explain.v1.schema.json)); an optional porting skill lives in [skills/spt-il2cpp-porting/SKILL.md](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/skills/spt-il2cpp-porting/SKILL.md).

### IDE External Tool & GitHub Actions SARIF
- **Rider / Visual Studio External Tool** (persist User `SPT_DIR` above, then highlight any EFT symbol and run): Rider **Tools -> External Tools** (`Program`: `spt-il2cpp-doctor`, `Arguments`: `inspect "$SelectedText$"`); VS **Tools -> External Tools** (`Command`: `spt-il2cpp-doctor`, `Arguments`: `inspect "$(CurText)"`, check *Use Output window*).
- **GitHub Actions SARIF** (runs in degraded CI mode without copyrighted EFT/SPT DLLs — checks all 36 C# rules + manifests while skipping `--spt-dir` binary RVA/`.pdata`/`diff-api` checks; writes to `runner.temp` outside the workspace):
```yaml
permissions:
  contents: read
  security-events: write
steps:
  - uses: actions/checkout@v4
  - uses: actions/setup-dotnet@v4
    with: { dotnet-version: '10.0.x' }
  - run: dotnet tool install --global SptIl2CppDoctor.Cli --version 1.6.3
  - run: spt-il2cpp-doctor scan --sarif "${{ runner.temp }}/report.sarif" --fail-on warn
  - if: always()
    uses: github/codeql-action/upload-sarif@v3
    with: { sarif_file: '${{ runner.temp }}/report.sarif' }
```

## Rule Categories (53 Rules · 10 IDE CodeFixes · 2 Suppressors)

Full triggers, coexistence details, and Before/After C# fixes live in [docs/RULES.md](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/docs/RULES.md) or via `spt-il2cpp-doctor explain [ruleId]`:

| Category | Rules | What It Catches |
| :--- | :--- | :--- |
| `ApiDiff` & `Manifest` | `MOVED_ASSEMBLY`, `MISSING_TYPE`, `MISSING_MEMBER`, `LEGACY_FRAMEWORK`, `SPTIL003` (CodeFix), `TARGET_FRAMEWORK_MISMATCH`, `NUGET_SOURCE_MAPPING`, `SERVER_PACKAGE_TRAP`, `PREPATCH_VERSION_GATE`, `LEGACY_SPT_GUID`, `LEGACY_SPT_DATA_PATH`, `INTEROP_ASSEMBLY_SHADOW`, `DUPLICATE_PLUGIN_GUID` | EFT moved/removed/drifted APIs, legacy Mono refs, non-`net10.0` targets, `nuget.config` mapping mistakes, server-only packages, `PrePatch` version gates, bare `[BepInDependency]` ranges, legacy `com.spt.*` / `SPT_Data` literals, duplicate `[BepInPlugin]` GUIDs, and plugin/output DLLs shadowing `BepInEx/interop/` |
| `Patching` | `SPTIL004`–`SPTIL009`, `SPTIL035`, `SPTIL037`, `SHARED_NATIVE_BODY`, `MISSING_TARGET`, `UNRESOLVED_DYNAMIC_TARGET` | Removed transpilers, `___field` injection, signature mismatches, field accessors & synthetic `T(IntPtr)` ctors, AOT-inlined detours (`.pdata` + `[InlinedInto]`), shared generics, inherited `ReflectedType != DeclaringType` targets, coroutine prefix skips without `__result`, COMDAT-folded RVAs, and missing/dynamic targets |
| `Lifecycle` & `ClassInjection` | `SPTIL001`–`SPTIL002`, `SPTIL022` (CodeFix), `SPTIL010` (CodeFix), `SPTIL011`, `SPTIL012` (CodeFix), `SPTIL017`, `SPTIL020` (CodeFix), `SPTIL024` (CodeFix), `SPTIL025`, `SPTIL030`, `SPTIL032` | Mono `BaseUnityPlugin`, stranded `MonoBehaviour` callbacks, legacy `Chainloader` APIs, missing `(IntPtr)` ctors, omitted `DerivedConstructorBody` / `InvokeBaseConstructor`, unhidden generic/slot exports, incomplete `RegisterTypeOptions.Interfaces` / `[Il2CppImplements]`, custom managed enums in generated IL2CPP generics, generic managed `Il2CppObjectBase` subclasses, plain classes implementing `IIl2CppObjectBase`, and bad `: base(...)` chaining |
| `TypeBoundary`, `RuntimeFootgun`, `Serialization`, `Threading` & `Reflection` | `SPTIL013`, `SPTIL014` (CodeFix), `SPTIL015`, `SPTIL016`, `SPTIL018`, `SPTIL019` (CodeFix), `SPTIL021`, `SPTIL023` (CodeFix), `SPTIL026`, `SPTIL027`, `SPTIL028`, `SPTIL029`, `SPTIL031` (CodeFix), `SPTIL033`, `SPTIL034` | Broken casts/`is`/`as`/patterns across IL2CPP boundaries, generic `AddDisposable<T>` delegate binding, uncloned & fresh-box `ValueType` mutations, `null`/`default` `ValueType` setters & Harmony `ref`/`out` params, plain C# fields on native-JSON models, managed JSON on `Il2CppObjectBase`/DTOs/Unity math structs, leaked `MainThread.AttachToIl2Cpp()` scopes, C# `lock`/`Monitor` on IL2CPP wrappers, bare `await` on `Il2CppSystem` `Task`, CLR field / `Type[]` / unfiltered `GetConstructors` reflection traps, managed `T[]` out-buffers, `ConditionalWeakTable` keyed on IL2CPP wrappers, and interface reference equality |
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

`spt-il2cpp-doctor` is a free, open-source ([MIT](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/LICENSE)), independent community tool, not affiliated with the SPT (`SP-Tushonka`) or `BepInEx` teams. It runs completely offline with zero network calls or telemetry, and the CLI is strictly read-only on mod and game files. See [CHANGELOG.md](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/CHANGELOG.md), [CONTRIBUTING.md](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/CONTRIBUTING.md), or open a [GitHub Issue](https://github.com/TerribleTurtle/spt-il2cpp-doctor/issues).

```powershell
dotnet build -warnaserror
dotnet test --no-build
dotnet pack
```
