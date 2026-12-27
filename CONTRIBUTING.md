# Contributing to `spt-il2cpp-doctor`

Thanks for your interest in helping improve `spt-il2cpp-doctor`! Questions, false-positive reports, rule ideas, documentation fixes, and pull requests are all welcome.

## Getting Help & Reporting Issues

- **Questions or general help:** Open a [blank GitHub Issue](https://github.com/TerribleTurtle/spt-il2cpp-doctor/issues/new) (no template required).
- **False positives, bugs, or CodeFix issues:** Use the [Bug report / False positive](https://github.com/TerribleTurtle/spt-il2cpp-doctor/issues/new?template=bug-report.yml) form with your tool version, command or rule ID, and a minimal C# snippet (never upload EFT or SPT game binaries).

## Build, Test & Pack Locally

Requires the **.NET 10 SDK**. All unit tests run 100% offline with zero SPT/EFT game files required:

```powershell
dotnet build -warnaserror
dotnet test --no-build
dotnet pack
```

Pull requests target `main` and must pass the dual-OS CI check (`Build, Test & Pack` on `ubuntu-24.04` and `windows-latest`).

## Solution Layout

- `src/SptIl2CppDoctor.Core` (`net10.0`) — Binary/manifest analysis (`System.Reflection.Metadata` + XML/text), `InteropUniverse`, `inspect`, `map-symbols`, `RuleCatalog`, and report formatters.
- `src/SptIl2CppDoctor.Analyzers` (`netstandard2.0`) — Roslyn C# analyzers (`SPTIL001`–`SPTIL035`, `SPTIL037`), coexistence policy, and IDE suppressors (`SPTSUP01`–`SPTSUP02`).
- `src/SptIl2CppDoctor.CodeFixes` (`netstandard2.0`) — Deterministic `BatchFixer` IDE CodeFixes and `buildTransitive/` MSBuild targets packed into `SptIl2CppDoctor.Analyzers.nupkg`.
- `src/SptIl2CppDoctor.Cli` (`net10.0`) — Read-only CLI host (`DotnetTool` and single-file `win-x64`).

## Project Guardrails (Enforced by CI)

1. **Read-only CLI:** Never add `--fix` or in-place writes to mod/game files; IDE quick-fixes belong strictly in `SptIl2CppDoctor.CodeFixes`.
2. **Workspaces isolation:** `Microsoft.CodeAnalysis.CSharp.Workspaces` belongs only in `SptIl2CppDoctor.CodeFixes` (never `Analyzers`, `Core`, or `Cli`).
3. **`nuget.org`-only & zero game binaries:** Never reference `nuget.sp-tushonka.com` packages or commit EFT/SPT DLLs, `.db` files, or game assets (`NuGetPackagingTests` enforces this).
4. **Rule & docs parity:** Rule additions or metadata edits must stay synced across `RuleIds`, `RuleCatalog`, `DiagnosticDescriptors`, and `docs/RULES.md` (`RuleDocumentationAndSchemaParityTests`).
5. **No runtime helper duplication:** Point diagnostics to existing `SPTushonka.Reflection.Il2Cpp` helpers instead of shipping a parallel runtime library.

## AI-Assisted Contributions

AI-assisted pull requests are welcome. Please review every line of your diff, run `dotnet build -warnaserror` and `dotnet test --no-build` locally, include regression tests for bugfixes or new rules, and be ready to discuss the change in review.
