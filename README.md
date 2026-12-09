# spt-il2cpp-doctor

[![CI](https://github.com/TerribleTurtle/spt-il2cpp-doctor/actions/workflows/ci.yml/badge.svg)](https://github.com/TerribleTurtle/spt-il2cpp-doctor/actions/workflows/ci.yml)
[![CLI NuGet](https://img.shields.io/nuget/vpre/SptIl2CppDoctor.Cli?label=CLI%20NuGet)](https://www.nuget.org/packages/SptIl2CppDoctor.Cli)
[![Analyzers NuGet](https://img.shields.io/nuget/vpre/SptIl2CppDoctor.Analyzers?label=Analyzers%20NuGet)](https://www.nuget.org/packages/SptIl2CppDoctor.Analyzers)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/LICENSE)

An SPT 5.0 IL2CPP client mod can compile cleanly on `net10.0`, load in BepInEx 6 without a single `LogOutput.log` error, and still break silently in raid. An AOT-inlined Harmony detour gets skipped by native C++ callers, a COMDAT-folded native RVA hijacks an unrelated game method, or EFT's native Newtonsoft serializer drops plain C# fields.

`spt-il2cpp-doctor` is a read-only `.NET 10` porting CLI (`SptIl2CppDoctor.Cli`) and Roslyn IDE analyzer (`SptIl2CppDoctor.Analyzers`) for migrating SPT 4.1 Mono client mods to SPT 5.0 Unity 6 IL2CPP. It flags 32 deterministic manifest, binary detour, API diff, and C# IL2CPP semantic traps before you launch Tarkov.

## Real Scan Output (`0.1.0-preview`)

Running `spt-il2cpp-doctor scan Tyfon.UIFixes.dll --spt5-dir D:\SPT5.0 --rule SPTIL008,SHARED_NATIVE_BODY --limit 2`:

```text
spt-il2cpp-doctor v0.1.0-preview :: scan
Scanned assemblies: 1
Check scope: Full SPT 5.0 checks (interop DLLs, MethodAddressToToken.db, and GameAssembly.dll .pdata).
Patch resolution: 353/383 resolved (92.2%) — 9 dynamic, 21 missing, 351 verified in native RVA map
Summary: errors=0, warnings=33, info=0 | ConfirmedTrap=33, ApiDiffHandoff=0, ManualCheck=0

=== ConfirmedTrap — Must-Fix Runtime & Compile Traps (2) ===
[Warning][ConfirmedTrap] SPTIL008: Target 'EFT.UI.TransferItemsScreen.TryCloseScreen' is AOT-inlined into EFT.UI.TransferItemsScreen+TransferItemsScreenController+_CloseScreenInterruption_d__11.MoveNext() (0 direct native calls); calls from those functions skip this patch. (Tyfon.UIFixes :: UIFixes.TransferConfirmPatch.GetTargetMethod -> [Assembly-CSharp]EFT.UI.TransferItemsScreen.TryCloseScreen)
  at Tyfon.UIFixes.dll
  Fix: Patch the inlining caller(s): EFT.UI.TransferItemsScreen+TransferItemsScreenController+_CloseScreenInterruption_d__11.MoveNext().
[Warning][ConfirmedTrap] SPTIL008: Target 'EFT.InventoryLogic.ItemController.RunNetworkTransaction' is AOT-inlined into EFT.UI.DragAndDrop.GridView.Method_Private_Task_IOperationResult_0(IOperationResult) (6 direct calls still reach it); calls from those functions skip this patch. (Tyfon.UIFixes :: UIFixes.NetworkTransactionWatcher+NetworkTransactionPatch.GetTargetMethod -> [Assembly-CSharp]EFT.InventoryLogic.ItemController.RunNetworkTransaction)
  at Tyfon.UIFixes.dll
  Fix: Patch the inlining caller(s): EFT.UI.DragAndDrop.GridView.Method_Private_Task_IOperationResult_0(IOperationResult).

Status: ACTION REQUIRED (33 ConfirmedTrap, 0 ApiDiffHandoff, 0 ManualCheck).
Next: Fix ConfirmedTrap findings first, then re-run 'spt-il2cpp-doctor scan' to verify zero traps remain.
```

## Proven on Real SPT 5.0 Ports

Validated across 34 pinned SPT 4.1 and 5.0 mod repositories (`19` SPT 5.0, `15` SPT 4.1) with `0` crashes, `0` false positives on shipped `SP-Tushonka/modules`, and `94.87%` (`851/897`) static patch resolution across compiled corpus DLLs (`99.51%`, `205/206` across Tier-1 modules and `Fika.Core.dll`).

1. Silent AOT-inlined detours (`SPTIL008`, 43 live hits across 7 SPT 5.0 ports): In `tyfon7/UIFixes` (`AFKPatches.cs:17`), `AFKMonitor.StartWaiting` is inlined into `AFKMonitor.Start()` with 0 direct native calls, making the patch a no-op until moved to the caller.
   ```csharp
   // Before: 0 direct native calls in GameAssembly.dll; detour never runs
   protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(AFKMonitor), nameof(AFKMonitor.StartWaiting));
   // After: patch the inlining caller listed in [InlinedInto.Callers]
   protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(AFKMonitor), nameof(AFKMonitor.Start));
   ```
2. Dropped native Newtonsoft JSON fields (`SPTIL016`, `Fika-Plugin` commit `f34715a2`): EFT's native IL2CPP `Newtonsoft.Json` ignores plain C# fields on subclasses of `CommandWithOwner` and `ItemTemplate`.
   ```csharp
   // Before: plain C# fields are silently omitted from serialized raid payloads
   public sealed class SendItemsPayload : CommandWithOwner { public string Action; public string[] itemIds; }
   // After: native IL2CPP fields serialize cleanly through EFT's Newtonsoft pipeline
   public sealed class SendItemsPayload : CommandWithOwner { public Il2CppStringField Action; public Il2CppReferenceField<Il2CppStringArray> itemIds; }
   ```
3. Exported generic methods on injected types (`SPTIL012`, 9 live hits across 3 SPT 5.0 ports): `ClassInjector` exports unhidden generic methods on `Il2CppObjectBase` subclasses (such as `SPT-DynamicMaps` `ModdedMapScreen.AddRemoveMarkerProvider<T>`) with a `0x0` `MethodPointer`.
   ```csharp
   // Before: ClassInjector attempts to export an unsupported generic trampoline
   public void AddRemoveMarkerProvider<T>(bool status) where T : IDynamicMarkerProvider, new() { /* ... */ }
   // After: hide managed-only generic helpers from IL2CPP export
   [HideFromIl2Cpp] public void AddRemoveMarkerProvider<T>(bool status) where T : IDynamicMarkerProvider, new() { /* ... */ }
   ```

## Install & Clean Uninstall (`0.1.0-preview`)

> **Standalone developer tool:** Never extract `spt-il2cpp-doctor-0.1.0-preview-win-x64.zip` into `BepInEx/plugins/` or `user/mods/`. Both NuGet packages install strictly from `nuget.org` and never require `nuget.sp-tushonka.com`.

Requirements: Optional local SPT 5.0 install (`--spt5-dir` or `$env:SPT5_DIR`) for full interop, `MethodAddressToToken.db`, and `GameAssembly.dll` `.pdata` checks; optional SPT 4.1 install (`--spt4-dir` or `$env:SPT4_DIR`) for `map-symbols`. `.NET 10` SDK is required only for `dotnet tool`/`dnx`, `Analyzers`, or source builds.

### 1. Standalone Windows Zip (Zero `.NET` SDK Required)
1. Download `spt-il2cpp-doctor-0.1.0-preview-win-x64.zip` from [GitHub Releases (`v0.1.0-preview`)](https://github.com/TerribleTurtle/spt-il2cpp-doctor/releases/tag/v0.1.0-preview) (bundles `README.md` and `MIT` `LICENSE`, with `checksums.txt`, SLSA provenance, and VirusTotal scan links published on the release page).
2. Extract to a standalone tools directory (for example `C:\tools\spt-il2cpp-doctor\`) and run `.\spt-il2cpp-doctor.exe scan <path> --spt5-dir D:\SPT5.0`.
3. Uninstall: Delete the extracted directory.

### 2. `.NET 10` Global CLI Tool or One-Shot `dnx`
```powershell
# Install globally (preview)
dotnet tool install --global SptIl2CppDoctor.Cli --version 0.1.0-preview

# Or run once without installing (.NET 10 dnx)
dnx SptIl2CppDoctor.Cli@0.1.0-preview -- scan ./MyMod.sln --spt5-dir D:\SPT5.0

# Uninstall cleanly
dotnet tool uninstall --global SptIl2CppDoctor.Cli
```

### 3. Roslyn IDE Analyzer (`SptIl2CppDoctor.Analyzers`)
Add live Visual Studio, Rider, and `dotnet build` squiggles (`SPTIL001`-`SPTIL017`, `SPTSUP01`-`SPTSUP02`). Analyzers self-gate on `BepInEx.Unity.IL2CPP` (dormant on server, 4.1, or plain `.NET` projects) and never copy into your mod output (`DevelopmentDependency` + `PrivateAssets="all"`):
```xml
<ItemGroup>
  <PackageReference Include="SptIl2CppDoctor.Analyzers" Version="0.1.0-preview" PrivateAssets="all" />
</ItemGroup>
```
Uninstall: Delete the `<PackageReference Include="SptIl2CppDoctor.Analyzers" ... />` line from your `.csproj`.

## CLI Commands & Coding-Agent Workflow

```powershell
spt-il2cpp-doctor scan ./MyMod.sln --spt5-dir D:\SPT5.0                         # Full manifest, DLL, and Roslyn pass
spt-il2cpp-doctor scan ./MyMod.sln --certainty ConfirmedTrap --limit 15 -f json # Bounded triage for coding agents
spt-il2cpp-doctor scan ./MyMod.sln -o ../report.md --sarif ../report.sarif      # Guarded Markdown + SARIF 2.1.0 outputs
spt-il2cpp-doctor map-symbols EFT.LocalGame.smethod_8 --spt4-dir D:\SPT --spt5-dir D:\SPT5.0
spt-il2cpp-doctor explain SPTIL008                                              # Rule trigger + Before/After C# fix
```
Exit codes: `0` clean (below `--fail-on`, default `error`), `1` threshold breached, `2` invalid usage or unreadable input. Subcommands `check-project`, `check-patches`, and `diff-api` run individual stages; pass `<command> --help` for options.

Coding agents: Follow the bounded porting loop in [skills/spt-il2cpp-porting/SKILL.md](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/skills/spt-il2cpp-porting/SKILL.md). Structured JSON reports conform to Draft 2020-12 schemas ([doctor-report.v1.schema.json](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/schemas/doctor-report.v1.schema.json), [symbol-mapping.v1.schema.json](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/schemas/symbol-mapping.v1.schema.json)).

## Diagnostic Rule Categories (32 Rules + 2 Suppressors)

Full per-rule triggers and Before/After C# fixes live in [docs/RULES.md](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/docs/RULES.md) or via `spt-il2cpp-doctor explain [ruleId]`:

| Category | Rules | What It Catches |
| :--- | :--- | :--- |
| `Lifecycle` | `SPTIL001`-`SPTIL002` | Mono `BaseUnityPlugin` inheritance and stranded `MonoBehaviour` callbacks on `BasePlugin` |
| `Manifest` | `SPTIL003`, `TARGET_FRAMEWORK_MISMATCH`, `NUGET_SOURCE_MAPPING`, `SERVER_PACKAGE_TRAP`, `PREPATCH_VERSION_GATE`, `LEGACY_SPT_GUID`, `LEGACY_SPT_DATA_PATH` | Bare `[BepInDependency]` ranges, non-`net10.0` TFMs, missing `packageSourceMapping`, server-only packages, `PrePatch` version gates, and legacy `com.spt.*` / `SPT_Data` literals |
| `Patching` | `SPTIL004`-`SPTIL009`, `SHARED_NATIVE_BODY`, `MISSING_TARGET`, `UNRESOLVED_DYNAMIC_TARGET` | Removed transpilers, `___field` injection, signature mismatches, field accessors, AOT-inlined detours (`.pdata` + `[InlinedInto]`), shared generics, COMDAT-folded RVAs, and missing/dynamic targets |
| `ClassInjection` | `SPTIL010`-`SPTIL012`, `SPTIL017` | Missing `(IntPtr)` ctors, omitted `InvokeBaseConstructor`, unhidden generic/unsupported exports, and direct non-pointer `: base(...)` chaining |
| `TypeBoundary` & `RuntimeFootgun` | `SPTIL013`-`SPTIL015` | Broken `is`/`as`/pattern casts across IL2CPP boundaries, generic `AddDisposable<T>` delegate binding, and uncloned `ValueType` mutations |
| `Serialization` | `SPTIL016` | Plain C# fields on native-Newtonsoft EFT models instead of `Il2Cpp*Field` wrappers |
| `ApiDiff` & `Environment` | `MOVED_ASSEMBLY`, `MISSING_TYPE`, `MISSING_MEMBER`, `LEGACY_FRAMEWORK`, `CI_DEGRADED_MODE`, `UNBUILT_PROJECT_ASSEMBLY` | EFT `0.16.9` -> `1.3.5.1` split/removed types, legacy Mono references, and skipped binary checks |
| `Suppressors` | `SPTSUP01`-`SPTSUP02` | False `BepInEx002` and `IDE0051` IDE warnings on valid IL2CPP plugins and patch methods |

## Post-Scan Manual Runtime Checklist

Static analysis catches deterministic traps before launch, then verify these 5 runtime items in SPT 5.0:
1. Dynamic reflection targets (`UNRESOLVED_DYNAMIC_TARGET`): Check `BepInEx/LogOutput.log` at startup for `[Warning:Il2CppInterop]` notices on config-driven `GetTargetMethod()` queries and `*_PDM_*` local functions.
2. EFT `0.16.9` -> `1.3.5.1` gameplay changes: Reconcile `ApiDiffHandoff` findings and behavioral changes across refactored game systems.
3. Unity 6 (`6000.5.48982`) AssetBundles and shaders: Re-export custom `.bundle` files for Unity 6, keep loaded assets alive with `Il2CppAssets.KeepLoaded()`, and re-attach stripped `[SerializeField]` scripts in code.
4. Formerly sealed base classes (`UnsealClasses`): Managed `override` methods run only through virtual ancestor or interface dispatch, never direct non-virtual C++ calls on statically typed formerly sealed classes.
5. Background threads touching IL2CPP objects: Attach `Task.Run` / `ThreadPool` workers via `using (MainThread.AttachToIl2Cpp())` or marshal back with `MainThread.Post(...)`.

## Privacy, Security & Build from Source

`spt-il2cpp-doctor` is free, open-source ([MIT](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/LICENSE)), unobfuscated, offline (zero network calls or telemetry), and read-only on mod and game files (`-o` and `--sarif` block paths overlapping scanned inputs or SPT directories). Release notes live in [CHANGELOG.md](https://github.com/TerribleTurtle/spt-il2cpp-doctor/blob/main/CHANGELOG.md).

```powershell
dotnet build -warnaserror
dotnet test --no-build
dotnet pack
```
