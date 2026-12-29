---
name: spt-il2cpp-porting
description: Use when porting SPT 4.1 client mods to SPT 5.0 or writing and auditing SPT 5.0 .NET 10 IL2CPP client mods with spt-il2cpp-doctor.
---

<!-- last_verified: 2026-12-27 -->

# SPT 4.1 -> 5.0 Porting & SPT 5.0 Client Mod Loop

Use this CLI workflow when porting an SPT 4.1 client mod or authoring/auditing an SPT 5.0 client mod (`BepInXDX` on `net10.0`). Set `$env:SPT_DIR` (plus `$env:SPT4_DIR` when porting from 4.1) or pass `--spt-dir` / `--spt4-dir`.

## 1. Porting Triage (4.1 -> 5.0), Offline Lookup & Target Inspection
When porting a 4.1 mod, scan the existing compiled `.dll` first to surface API moves/removals, broken patches, and ranked `method_N` / `smethod_N` renames before editing code. Use `find` to locate types, `[ObfuscatedName]` symbols, or crash-offset RVAs (`--rva`), and `inspect` targets offline before writing any new 5.0 patch:
```powershell
spt-il2cpp-doctor scan ./MyMod41.dll --format json
spt-il2cpp-doctor map-symbols EFT.LocalGame.smethod_8 --format json
spt-il2cpp-doctor find HealthController --format json
spt-il2cpp-doctor find --rva GameAssembly.dll+0x1A2B30 --format json
spt-il2cpp-doctor inspect EFT.AbstractGame.get_InRaid --caller-depth 2 --format json
```
- Apply `High` confidence `map-symbols` matches directly; verify `Medium` / `Ambiguous` candidates at call sites.
- Whole-type `inspect EFT.Player --limit 10` hides unpatchable field accessors by default (`--include-field-accessors` shows all; `--filter <text>` and `--patchable-only` narrow large types; `--caller-depth <1..3>` traces recursive `[InlinedInto]` callers; `--members` adds grouped properties, non-plumbing CLR fields, and nested types). In PowerShell, single-quote backtick generic names (`'EFT.HealthSystem.BaseHealthController`1+BodyPartHealHelper'`) or use C# `<T>` syntax.
- **Done when:** Every broken 4.1 target or crash RVA is mapped to a verified patchable 5.0 target or `[InlinedInto]` caller.

## 2. Fix Project Setup & Clear `ConfirmedTrap` Findings
Target `<TargetFramework>net10.0</TargetFramework>`, map `BepInEx.*`, `Il2CppInterop.*`, `UnityEngine.Modules.IL2CPP`, `EscapeFromTushonka.*`, and `SPTushonka.*` to `https://nuget.sp-tushonka.com/v3/index.json` in `nuget.config`, and reference `SPTushonka.Modules` (`5.0.*`) plus `EscapeFromTushonka.GameLibs` (which pulls official `SPTushonka.Analyzers.IL2CPP`; `SptIl2CppDoctor.Analyzers` is an optional IDE companion whose `SptIl2CppDoctorCoexistenceMode` defaults to `auto`).
```powershell
spt-il2cpp-doctor scan ./MyMod.sln --certainty ConfirmedTrap --limit 15 --format json
spt-il2cpp-doctor explain SPTIL018 --format json
```
- Fix every `ConfirmedTrap`, including warning-level traps (`SPTIL003`, `SPTIL008`, `SPTIL009`, `SPTIL011`, `SPTIL014`, `SPTIL015`, `SPTIL016`, `SPTIL019`, `SPTIL021`, `SPTIL023`, `SPTIL024`, `SPTIL025`, `SPTIL026`, `SPTIL027`, `SPTIL028`, `SPTIL029`, `SPTIL033`, `SPTIL034`, `SPTIL037`, `SHARED_NATIVE_BODY`, `NUGET_SOURCE_MAPPING`, `LEGACY_SPT_GUID`, `LEGACY_SPT_DATA_PATH`).
- **Done when:** `dotnet build -c Release` succeeds and `scan --certainty ConfirmedTrap --limit 0 --format json` reports `summary.confirmedTrapCount == 0`.

## 3. Run Full Compiled-Binary, Plugins & Baseline Verification
Once the `net10.0` `.dll` builds, run an unfiltered `scan` to check `MethodAddressToToken.db`, `GameAssembly.dll` `.pdata`, signature/field `diff-api`, and all 53 rules together (or scan a deployed `BepInEx/plugins/` folder to catch `DUPLICATE_PLUGIN_GUID` and compiled `[BepInDependency]` traps while automatically separating core `sptushonka/` modules):
```powershell
spt-il2cpp-doctor scan ./MyMod.sln --format json --fail-on warn
spt-il2cpp-doctor scan ./BepInEx/plugins --baseline ../prev-scan.json --redact-paths
```
- Use `--baseline <prev.json>` to suppress prior known `doctor-report.v1` findings, `--redact-paths` to scrub local user/workspace/SPT prefixes before sharing, and save reports outside mod and game folders (`-o ../doctor-report.md --sarif ../doctor-report.sarif`).
- Intentionally waived patch findings using `#pragma warning disable` (e.g., `SPTIL008`, or `SPTIL009` only when no sibling instantiation reaches the shared body) or `[SuppressMessage]` in C# source are honored by CLI `scan` across built and unbuilt projects (raw compiled-DLL-only scans stay strict).
- **Done when:** `scan` reports `confirmedTrapCount == 0`, `apiDiffHandoffCount == 0`, and exits `0`.

## 4. Complete the 6-Item Runtime Checklist in BepInXDX
Static analysis never runs the game loop. Verify in SPT 5.0 under `BepInXDX` (or flag explicitly for manual in-game testing):
1. `BepInEx/LogOutput.log` shows clean plugin load, `Il2CppInjection.RegisterAll(...)`, zero `BepInXDX` `Ignored ...` assembly-shadow notices, and zero `[Warning:Il2CppInterop]` detour notices.
2. Any `UNRESOLVED_DYNAMIC_TARGET` (`ManualCheck`) patches bind and fire in raid.
3. Background `Task.Run` / `ThreadPool` workers use `using (MainThread.AttachToIl2Cpp())` or `MainThread.Post(...)`.
4. Unity 6 (`6000.5.7f1`) AssetBundles load shaders cleanly and re-attach custom prefab scripts in code.
5. Injected `Il2Cpp*Field` payloads and managed DTO JSON round-trip cleanly in raid.
6. Raid-scoped `Il2CppObjectBase` static caches (`Dictionary`/`List`/`HashSet`) are cleared on `GameWorld.OnDispose`.
- **Done when:** All 6 runtime checks pass in SPT 5.0 or are explicitly noted for in-game testing.
