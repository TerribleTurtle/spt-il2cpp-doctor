# Changelog

All notable changes to `spt-il2cpp-doctor` are documented in this file.

The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and versions follow [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [0.1.0-preview.2] - 2026-12-09

### Changed
- Clarified in `README.md`, `docs/RULES.md`, and NuGet package metadata how `spt-il2cpp-doctor` complements [`SP-Tushonka/BepInXDX`](https://github.com/SP-Tushonka/BepInXDX) and [`SP-Tushonka/Il2CppInterop`](https://github.com/SP-Tushonka/Il2CppInterop) (offline IDE/CLI/CI checks before launch paired with `BepInXDX` runtime diagnostics such as `[InlinedInto]`, `PatchSignatureCheck`, and `SharedBodyGuard`).
- Removed standalone game-title wording from user-facing docs, skill metadata, and NuGet package tags.

### Fixed
- Use case-insensitive manifest and source file enumeration on Linux (`7defe54`).
- Preserve filesystem roots during ancestor and output-boundary path walks (`57bcf09`).
- Use unquoted multipart boundaries and buffered `Content-Length` for large VirusTotal release uploads (`526db57`).

## [0.1.0-preview] - 2026-12-09

First public preview of `spt-il2cpp-doctor`, a read-only `.NET 10` CLI (`SptIl2CppDoctor.Cli`) and Roslyn IDE analyzer (`SptIl2CppDoctor.Analyzers`) for migrating SPT 4.1 Mono client mods to SPT 5.0 Unity 6 IL2CPP.

### Added
- **Two-Engine Porting Architecture:**
  - **Engine A (`SptIl2CppDoctor.Core` + `SptIl2CppDoctor.Cli`, `net10.0`):** Pure XML/text manifest auditing (`check-project`), `System.Reflection.Metadata` + PE `.pdata` + `MethodAddressToToken.db` binary patch and API diffing (`check-patches`, `diff-api`), static `GetMethods()` LINQ predicate and `GetNestedTypes()` patch resolution, cross-version `method_N`/`smethod_N`/`vmethod_N` neighbor anchoring (`map-symbols`), and unified `scan`.
  - **Engine B (`SptIl2CppDoctor.Analyzers`, `netstandard2.0`):** Self-gating Roslyn analyzers (`SPTIL001`-`SPTIL017`) and IDE diagnostic suppressors (`SPTSUP01`-`SPTSUP02`) active only on compilations referencing `BepInEx.Unity.IL2CPP`.
- **32 Diagnostic Rules & 2 IDE Suppressors:** Full rule catalog across `Lifecycle`, `Manifest`, `Patching`, `ClassInjection`, `TypeBoundary`, `RuntimeFootgun`, `Serialization`, `ApiDiff`, and `Environment`, documented in [docs/RULES.md](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/docs/RULES.md) with IDE/SARIF `helpLinkUri` parity and `spt-il2cpp-doctor explain [ruleId]`.
- **Structured & Human Output Formats (`schemaVersion: 1`):**
  - Plain-English `Check scope:` and `Patch resolution:` headers, certainty-grouped `text` and `markdown` reports (`ConfirmedTrap` -> `ApiDiffHandoff` -> `ManualCheck`), and `Status:`/`Next:` guidance.
  - Draft 2020-12 JSON schemas ([doctor-report.v1.schema.json](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/schemas/doctor-report.v1.schema.json), [symbol-mapping.v1.schema.json](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/schemas/symbol-mapping.v1.schema.json)) and OASIS SARIF v2.1.0 with `%SRCROOT%`, 1-based regions, and `partialFingerprints`.
  - Bounded triage and output flags: `--certainty`, `--rule`, `--limit <N>`, `--full`, overlap-guarded `-o`/`--out`, and single-pass `--sarif`.
- **Portable Coding-Agent Skill:** Added [skills/spt-il2cpp-porting/SKILL.md](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/skills/spt-il2cpp-porting/SKILL.md) for bounded AI-assisted SPT 5.0 porting loops.
- **Distribution & Security:**
  - Compressed self-contained `spt-il2cpp-doctor-0.1.0-preview-win-x64.zip` (zero `.NET` SDK required, pinned in-memory BCL `TryGetRawMetadata` fallback, bundled `README.md` + `MIT` `LICENSE`).
  - `nuget.org`-only packages: `SptIl2CppDoctor.Cli` (`DotnetTool`) and `SptIl2CppDoctor.Analyzers` (`DevelopmentDependency`).
  - Release verification assets: `checksums.txt` (SHA-256), SLSA build provenance attestations, and automated VirusTotal scan links.

### Verification
- `135/135` offline and local-corpus unit tests passing (`dotnet build -warnaserror`, `dotnet test --no-build`, `dotnet pack`).
- Validated across 34 pinned SPT 4.1 and 5.0 community repositories with `0` crashes, `0` false positives on shipped `SP-Tushonka/modules`, and `94.87%` (`851/897`) static patch resolution (`99.51%`, `205/206` across Tier-1 modules and `Fika.Core.dll`).

### Known Limitations
- Static analysis does not execute the game loop; runtime-only checks (dynamic `GetTargetMethod()` reflection, Unity 6 AssetBundles/shaders, `UnsealClasses` direct C++ calls, and worker-thread `MainThread.AttachToIl2Cpp()` usage) require verification in SPT 5.0.
