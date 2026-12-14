---
name: spt-il2cpp-porting
description: Use when porting, auditing, or fixing SPT client mods from SPT 4.1 Mono to SPT 5.0 .NET 10 IL2CPP with spt-il2cpp-doctor or SptIl2CppDoctor.Analyzers.
---

<!-- last_verified: 2026-12-14 -->

# SPT 4.1 -> 5.0 IL2CPP Client Mod Porting Loop

Follow this bounded verification loop whenever migrating or reviewing an SPT 5.0 client plugin (`BepInEx.Unity.IL2CPP` on `net10.0`). Set `$env:SPT5_DIR` (and `$env:SPT4_DIR` when mapping legacy 4.1 symbols) or pass `--spt5-dir` / `--spt4-dir` explicitly.

## 1. Triage `ConfirmedTrap` Blockers First (Bounded Context)
Slice initial scans to `ConfirmedTrap` findings so `ApiDiffHandoff` rows do not flood context before project manifests and IL2CPP traps are fixed:
```powershell
spt-il2cpp-doctor scan ./MyMod.sln --certainty ConfirmedTrap --limit 15 --format json
```
- Note `Warning`-level `ConfirmedTrap` rules (`SPTIL003`, `SPTIL008`, `SPTIL009`, `SPTIL011`, `SPTIL014`, `SPTIL015`, `SPTIL016`, `SPTIL019`, `SHARED_NATIVE_BODY`, `NUGET_SOURCE_MAPPING`, `LEGACY_SPT_GUID`, `LEGACY_SPT_DATA_PATH`) are real porting traps—treat every `ConfirmedTrap` as mandatory, not just `Error` severities.
- Inspect unfamiliar rule triggers and Before/After C# fixes on demand:
  ```powershell
  spt-il2cpp-doctor explain SPTIL008 --format json
  ```
- **Done when:** `scan --certainty ConfirmedTrap --limit 0 --format json` reports `summary.confirmedTrapCount == 0`.

## 2. Migrate Project Manifests, NuGet Feeds, & `ApiDiffHandoff` Symbols
1. Target `<TargetFramework>net10.0</TargetFramework>`, add `nuget.config` mapping `BepInEx.*`, `Il2CppInterop.*`, `UnityEngine.Modules.IL2CPP`, `EscapeFromTushonka.*`, and `SPTushonka.*` to `https://nuget.sp-tushonka.com/v3/index.json`, and reference `SPTushonka.Modules` (never server-only `SPTushonka.Reflection`) plus `SptIl2CppDoctor.Analyzers`.
2. For numbered SPT 4.1 targets (`method_N`, `smethod_N`, `vmethod_N`), pass `--spt4-dir` (or `$env:SPT4_DIR` alongside `--spt5-dir`) on `scan`/`check-patches`/`diff-api` for inline `RecommendedFix` candidates, or resolve directly via neighbor anchoring:
   ```powershell
   spt-il2cpp-doctor map-symbols EFT.LocalGame.smethod_8 --format json
   ```
   Apply `High` confidence matches directly; inspect `Medium` / `Ambiguous` candidates against surrounding call sites before binding.
- **Done when:** `dotnet build -c Release` exits `0` with `SptIl2CppDoctor.Analyzers` enabled.

## 3. Run Full Compiled-Binary + Roslyn Verification
Once the `.dll` builds on `net10.0`, run a full unfiltered `scan` so `MethodAddressToToken.db` (`SHARED_NATIVE_BODY`), `GameAssembly.dll` `.pdata` leaf inlining (`SPTIL008`), and `diff-api` verify the compiled binary alongside Roslyn source rules:
```powershell
spt-il2cpp-doctor scan ./MyMod.sln --format json --fail-on warn
```
- To save human + CI reports outside the mod and game directories in one pass:
  ```powershell
  spt-il2cpp-doctor scan ./MyMod.sln -o ../porting-report.md --sarif ../porting-report.sarif
  ```
- **Done when:** `scan` reports `confirmedTrapCount == 0`, `apiDiffHandoffCount == 0`, and exits `0`.

## 4. Complete the 5-Item Post-Scan Runtime Checklist
Static analysis cannot execute the game loop. Before declaring a port finished, verify in SPT 5.0 (or list as unverified if no game install is present):
1. `BepInEx/LogOutput.log` shows plugin startup, `Il2CppInjection.RegisterAll(...)`, and zero `[Warning:Il2CppInterop]` detour notices.
2. Every `UNRESOLVED_DYNAMIC_TARGET` (`ManualCheck`) patch binds and fires in raid.
3. Background `Task.Run` / `ThreadPool` workers call `MainThread.AttachToIl2Cpp()` (or marshal to Unity main thread) before touching `Il2CppObjectBase`.
4. Unity 6 AssetBundles load shaders cleanly and retain custom prefab scripts (`PrefabWiring` / `.KeepLoaded()`).
5. Custom injected `Il2Cpp*Field` JSON payloads round-trip through EFT client/server endpoints in raid.
- **Done when:** All 5 runtime checks pass in SPT 5.0 or are explicitly flagged for manual in-game testing.
