---
name: spt-il2cpp-porting
description: Use when writing, auditing, fixing, or porting SPT 5.0 .NET 10 IL2CPP client mods (BepInXDX companion workflow and 4.1-to-5.0 upgrades) with spt-il2cpp-doctor or SptIl2CppDoctor.Analyzers.
---

<!-- last_verified: 2026-12-16 -->

# SPT 5.0 IL2CPP Client Mod Companion & Upgrade Loop

Follow this bounded companion loop whenever authoring, reviewing, or upgrading an SPT 5.0 client plugin (`BepInXDX` / `BepInEx.Unity.IL2CPP` on `net10.0`). Set `$env:SPT_DIR` (plus `$env:SPT4_DIR` when upgrading an SPT 4.1 mod) or pass `--spt-dir` / `--spt4-dir` explicitly (`--spt5-dir` / `$env:SPT5_DIR` remain accepted aliases).

## 1. Inspect Targets Offline & Clear `ConfirmedTrap` Findings
Before hooking an SPT 5.0 method or subclassing a wrapper, check its native RVA sharers, `SharedBodyGuard` status, `.pdata` leaf inlining, non-blittable `ValueType` box semantics, and 1-hop `[InlinedInto]` callers offline:
```powershell
spt-il2cpp-doctor inspect EFT.AbstractGame.get_InRaid --format json
spt-il2cpp-doctor inspect EFT.Player --limit 10 --format json
spt-il2cpp-doctor scan ./MyMod.sln --certainty ConfirmedTrap --limit 15 --format json
```
- Whole-type `inspect` hides unpatchable field accessors by default (`--include-field-accessors` restores all; member queries always show them).
- Treat every `ConfirmedTrap` as mandatory, including `Warning`-severity traps (`SPTIL003`, `SPTIL008`, `SPTIL009`, `SPTIL011`, `SPTIL014`, `SPTIL015`, `SPTIL016`, `SPTIL019`, `SPTIL021`, `SHARED_NATIVE_BODY`, `NUGET_SOURCE_MAPPING`, `LEGACY_SPT_GUID`, `LEGACY_SPT_DATA_PATH`).
- Pull rule triggers and Before/After C# fixes on demand (`spt-il2cpp-doctor explain SPTIL018 --format json`). In Visual Studio or Rider, `SptIl2CppDoctor.Analyzers` ships `Alt+Enter` / Fix All CodeFixes (`SPTIL003`, `SPTIL010`, `SPTIL012`, `SPTIL014`, `SPTIL019`, `SPTIL020`, `SPTIL022`) and auto-defers/narrows overlapping IDE rules alongside official `SPTushonka.Analyzers.IL2CPP` (`<SptIl2CppDoctorCoexistenceMode>auto</SptIl2CppDoctorCoexistenceMode>`; set `full` for strict build-breaking errors or if upstream `SPT*` rules are disabled in `.editorconfig`). Offline CLI `scan` always runs all 37 rules at full fidelity.
- **Done when:** `scan --certainty ConfirmedTrap --limit 0 --format json` reports `summary.confirmedTrapCount == 0`.

## 2. Verify Manifests, NuGet Feeds, & Optional 4.1 Symbol Upgrades
1. Target `<TargetFramework>net10.0</TargetFramework>`, map `BepInEx.*`, `Il2CppInterop.*`, `UnityEngine.Modules.IL2CPP`, `EscapeFromTushonka.*`, and `SPTushonka.*` to `https://nuget.sp-tushonka.com/v3/index.json` in `nuget.config`, and reference `SPTushonka.Modules` (never server-only `SPTushonka.Reflection`/`Common`/`DI`/`Server.*`) plus `SptIl2CppDoctor.Analyzers`.
2. When upgrading an SPT 4.1 mod with numbered methods (`method_N`, `smethod_N`, `vmethod_N`) or EFT API drift, pass `--spt4-dir` alongside `--spt-dir` on `scan`/`check-patches`/`diff-api` for inline `RecommendedFix` candidates, or query neighbor anchors directly:
   ```powershell
   spt-il2cpp-doctor map-symbols EFT.LocalGame.smethod_8 --format json
   ```
   Apply `High` confidence matches directly; verify `Medium` / `Ambiguous` candidates against call sites before binding.
- **Done when:** `dotnet build -c Release` exits `0` with `SptIl2CppDoctor.Analyzers` enabled.

## 3. Run Full Compiled-Binary + Roslyn Verification
Once the `.dll` builds on `net10.0`, run an unfiltered `scan` so `MethodAddressToToken.db` (`SHARED_NATIVE_BODY`), `GameAssembly.dll` `.pdata` leaf inlining (`SPTIL008`), and `diff-api` check the compiled binary alongside all 22 Roslyn source rules (`SPTIL001`-`SPTIL022`; 37 rules total):
```powershell
spt-il2cpp-doctor scan ./MyMod.sln --format json --fail-on warn
```
- Save human and CI reports outside mod and game directories in one pass if needed (`-o ../doctor-report.md --sarif ../doctor-report.sarif`).
- **Done when:** `scan` reports `confirmedTrapCount == 0`, `apiDiffHandoffCount == 0`, and exits `0`.

## 4. Complete the 5-Item Runtime Checklist in BepInXDX
Static analysis does not execute the game loop. Verify in SPT 5.0 under `BepInXDX` (or flag explicitly as unverified when no game install is present):
1. `BepInEx/LogOutput.log` shows plugin startup, `Il2CppInjection.RegisterAll(...)`, and zero `[Warning:Il2CppInterop]` detour notices.
2. Every `UNRESOLVED_DYNAMIC_TARGET` (`ManualCheck`) reflection patch binds and fires in raid.
3. Background `Task.Run` / `ThreadPool` workers wrap IL2CPP access in `using (MainThread.AttachToIl2Cpp())` or marshal via `MainThread.Post(...)`.
4. Unity 6 AssetBundles load shaders cleanly and re-attach custom prefab scripts in code.
5. Custom injected `Il2Cpp*Field` payloads and managed DTO JSON round-trip cleanly in raid.
- **Done when:** All 5 runtime checks pass in SPT 5.0 under `BepInXDX` or are explicitly flagged for manual in-game testing.
