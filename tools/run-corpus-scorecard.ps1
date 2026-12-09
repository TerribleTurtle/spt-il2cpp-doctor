#Requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter()]
    [string]$CorpusDir,

    [Parameter()]
    [string]$Spt5Dir,

    [Parameter()]
    [string]$Spt4Dir,

    [Parameter()]
    [string]$ManifestPath = (Join-Path $PSScriptRoot "corpus-manifest.json"),

    [Parameter()]
    [string]$OutMarkdown = (Join-Path ([System.IO.Path]::GetTempPath()) "spt-il2cpp-doctor-corpus-scorecard.md"),

    [Parameter()]
    [string]$OutJson = (Join-Path ([System.IO.Path]::GetTempPath()) "spt-il2cpp-doctor-corpus-scorecard.json"),

    [Parameter()]
    [switch]$NoBuild
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Resolve-FullPathFromPwd {
    param([Parameter(Mandatory)][string]$RawPath)

    if ([System.IO.Path]::IsPathRooted($RawPath)) {
        return [System.IO.Path]::GetFullPath($RawPath)
    }

    return [System.IO.Path]::GetFullPath($RawPath, $PWD.ProviderPath)
}

function Resolve-CanonicalPath {
    param([Parameter(Mandatory)][string]$RawPath)

    $comparison = if ($IsWindows -or $IsMacOS) { [System.StringComparison]::OrdinalIgnoreCase } else { [System.StringComparison]::Ordinal }
    $full = Resolve-FullPathFromPwd -RawPath $RawPath

    for ($hop = 0; $hop -lt 16; $hop++) {
        $tail = [System.Collections.Generic.Stack[string]]::new()
        $current = $full
        while (-not [string]::IsNullOrEmpty($current) -and -not (Test-Path -LiteralPath $current)) {
            $leaf = [System.IO.Path]::GetFileName($current)
            $parent = [System.IO.Path]::GetDirectoryName($current)
            if ([string]::IsNullOrEmpty($parent) -or $parent -eq $current) {
                break
            }
            if (-not [string]::IsNullOrEmpty($leaf)) {
                $tail.Push($leaf)
            }
            $current = $parent
        }

        if ([string]::IsNullOrEmpty($current) -or -not (Test-Path -LiteralPath $current)) {
            return $full.TrimEnd('\', '/')
        }

        $root = [System.IO.Path]::GetPathRoot($current)
        $segments = [System.Collections.Generic.Stack[string]]::new()
        $probe = $current
        while (-not [string]::IsNullOrEmpty($probe) -and -not $probe.Equals($root, $comparison)) {
            $trimmed = $probe.TrimEnd('\', '/')
            $name = [System.IO.Path]::GetFileName($trimmed)
            if (-not [string]::IsNullOrEmpty($name)) {
                $segments.Push($name)
            }
            $parent = [System.IO.Path]::GetDirectoryName($trimmed)
            if ([string]::IsNullOrEmpty($parent) -or $parent -eq $probe) {
                break
            }
            $probe = $parent
        }

        $rebuilt = if ([string]::IsNullOrEmpty($root)) { $current } else { $root }
        $redirected = $false
        while ($segments.Count -gt 0) {
            $rebuilt = Join-Path $rebuilt $segments.Pop()
            $targetInfo = $null
            if (Test-Path -LiteralPath $rebuilt -PathType Container) {
                $targetInfo = ([System.IO.DirectoryInfo]::new($rebuilt)).ResolveLinkTarget($true)
            }
            elseif (Test-Path -LiteralPath $rebuilt -PathType Leaf) {
                $targetInfo = ([System.IO.FileInfo]::new($rebuilt)).ResolveLinkTarget($true)
            }

            if ($null -ne $targetInfo) {
                $rebuilt = $targetInfo.FullName
                $redirected = $true
            }
        }

        while ($tail.Count -gt 0) {
            $rebuilt = Join-Path $rebuilt $tail.Pop()
        }

        $nextFull = [System.IO.Path]::GetFullPath($rebuilt)
        if (-not $redirected -or $nextFull.Equals($full, $comparison)) {
            return $nextFull.TrimEnd('\', '/')
        }
        $full = $nextFull
    }

    throw "Symbolic link cycle or excessive reparse depth while resolving '$RawPath'."
}

function Resolve-ExternalCorpusRoot {
    param(
        [string]$ExplicitDir,
        [string]$RepoRoot
    )

    $candidate = if (-not [string]::IsNullOrWhiteSpace($ExplicitDir)) {
        $ExplicitDir
    }
    else {
        $env:SPT_CORPUS_DIR
    }

    $normalizedRepo = (Resolve-FullPathFromPwd -RawPath $RepoRoot).TrimEnd('\', '/')
    $canonicalRepo = Resolve-CanonicalPath -RawPath $RepoRoot
    if ([string]::IsNullOrWhiteSpace($candidate)) {
        throw "Corpus directory is required. Pass -CorpusDir <external-path> or set `$env:SPT_CORPUS_DIR to a path strictly outside '$normalizedRepo'."
    }

    $normalizedCorpus = (Resolve-FullPathFromPwd -RawPath $candidate).TrimEnd('\', '/')
    $canonicalCorpus = Resolve-CanonicalPath -RawPath $candidate
    $sep = [System.IO.Path]::DirectorySeparatorChar
    $comparison = if ($IsWindows -or $IsMacOS) { [System.StringComparison]::OrdinalIgnoreCase } else { [System.StringComparison]::Ordinal }

    foreach ($corpusCheck in @($normalizedCorpus, $canonicalCorpus)) {
        foreach ($repoCheck in @($normalizedRepo, $canonicalRepo)) {
            if ($corpusCheck.Equals($repoCheck, $comparison) -or
                $corpusCheck.StartsWith("$repoCheck$sep", $comparison)) {
                throw "Refusing CorpusDir '$corpusCheck': corpus root must be strictly outside repository root '$repoCheck'."
            }
        }
    }

    if (-not (Test-Path -LiteralPath $normalizedCorpus)) {
        throw "Corpus directory '$normalizedCorpus' does not exist. Run tools/sync-corpus.ps1 first."
    }

    return $normalizedCorpus
}

function Resolve-OptionalGameDir {
    param(
        [string]$ExplicitPath,
        [string]$EnvVarName,
        [string[]]$ProbeSegments
    )

    if ($env:SPT_DOCTOR_SKIP_LOCAL_CORPUS -eq "1") {
        return $null
    }

    foreach ($cand in @($ExplicitPath, [Environment]::GetEnvironmentVariable($EnvVarName))) {
        if (-not [string]::IsNullOrWhiteSpace($cand)) {
            $fullCand = Resolve-FullPathFromPwd -RawPath $cand
            $probePath = $fullCand
            foreach ($seg in $ProbeSegments) {
                $probePath = Join-Path $probePath $seg
            }

            if (Test-Path -LiteralPath $probePath) {
                return $fullCand
            }
        }
    }

    return $null
}

function Invoke-DoctorJson {
    param(
        [Parameter(Mandatory)]
        [string]$CliDllPath,
        [Parameter(Mandatory)]
        [string[]]$CliArgs
    )

    $psi = [System.Diagnostics.ProcessStartInfo]::new()
    $psi.FileName = "dotnet"
    $psi.UseShellExecute = $false
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.CreateNoWindow = $true
    $psi.StandardOutputEncoding = [System.Text.Encoding]::UTF8
    $psi.StandardErrorEncoding = [System.Text.Encoding]::UTF8

    $psi.ArgumentList.Add($CliDllPath)
    foreach ($a in $CliArgs) {
        $psi.ArgumentList.Add($a)
    }

    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    $proc = [System.Diagnostics.Process]::Start($psi)
    $stdoutTask = $proc.StandardOutput.ReadToEndAsync()
    $stderrTask = $proc.StandardError.ReadToEndAsync()
    $proc.WaitForExit()
    $sw.Stop()

    $stdout = $stdoutTask.GetAwaiter().GetResult()
    $stderr = $stderrTask.GetAwaiter().GetResult()
    $exitCode = $proc.ExitCode

    $parsed = $null
    $parseError = $null
    if ($exitCode -eq 0 -and -not [string]::IsNullOrWhiteSpace($stdout)) {
        try {
            $parsed = $stdout | ConvertFrom-Json
        }
        catch {
            $parseError = $_.Exception.Message
        }
    }

    return [pscustomobject]@{
        ExitCode   = $exitCode
        ElapsedMs  = [math]::Round($sw.Elapsed.TotalMilliseconds, 1)
        StdOut     = $stdout
        StdErr     = $stderr.Trim()
        Report     = $parsed
        ParseError = $parseError
        Crashed    = ($exitCode -ne 0 -or $null -eq $parsed -or $null -ne $parseError)
    }
}

function Get-Percentile {
    param(
        [double[]]$Values,
        [double]$Percentile
    )
    if ($null -eq $Values -or $Values.Count -eq 0) { return 0.0 }
    $sorted = @($Values | Sort-Object)
    $idx = [int][math]::Ceiling(($Percentile / 100.0) * $sorted.Count) - 1
    if ($idx -lt 0) { $idx = 0 }
    if ($idx -ge $sorted.Count) { $idx = $sorted.Count - 1 }
    return [math]::Round([double]$sorted[$idx], 1)
}

try {
    $suiteSw = [System.Diagnostics.Stopwatch]::StartNew()
    $repoRoot = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot "..")).Path
    $resolvedCorpusDir = Resolve-ExternalCorpusRoot -ExplicitDir $CorpusDir -RepoRoot $repoRoot

    if (-not (Test-Path -LiteralPath $ManifestPath)) {
        throw "Corpus manifest not found at '$ManifestPath'."
    }

    $manifest = Get-Content -LiteralPath $ManifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
    $entries = @($manifest.entries)
    if ($entries.Count -eq 0) {
        throw "Corpus manifest '$ManifestPath' contains zero entries."
    }

    $resolvedSpt5Dir = Resolve-OptionalGameDir -ExplicitPath $Spt5Dir -EnvVarName "SPT5_DIR" -ProbeSegments @("BepInEx", "interop", "Assembly-CSharp.dll")
    $resolvedSpt4Dir = Resolve-OptionalGameDir -ExplicitPath $Spt4Dir -EnvVarName "SPT4_DIR" -ProbeSegments @("EscapeFromTarkov_Data", "Managed", "Assembly-CSharp.dll")

    $cliProj = Join-Path $repoRoot "src" "SptIl2CppDoctor.Cli" "SptIl2CppDoctor.Cli.csproj"
    $cliDll = Join-Path $repoRoot "src" "SptIl2CppDoctor.Cli" "bin" "Release" "net10.0" "SptIl2CppDoctor.Cli.dll"

    if (-not $NoBuild -or -not (Test-Path -LiteralPath $cliDll)) {
        Write-Host "Building SptIl2CppDoctor.Cli (Release)..."
        & dotnet build $cliProj -c Release --nologo -v quiet
        if ($LASTEXITCODE -ne 0) {
            throw "Failed to build '$cliProj' (exit code $LASTEXITCODE)."
        }
    }

    if (-not (Test-Path -LiteralPath $cliDll)) {
        throw "Compiled CLI assembly not found at '$cliDll'."
    }

    $processed = 0
    $skipped = 0
    $failed = 0
    $totalInvocations = 0
    $crashCount = 0
    $tier1FalsePositiveCount = 0
    $crashDetails = [System.Collections.Generic.List[string]]::new()
    $tier1FpDetails = [System.Collections.Generic.List[string]]::new()

    $ruleStats = @{}
    $scanLatencies = [System.Collections.Generic.List[double]]::new()
    $patchLatencies = [System.Collections.Generic.List[double]]::new()
    $diffLatencies = [System.Collections.Generic.List[double]]::new()
    $entryResults = [System.Collections.Generic.List[object]]::new()

    $totalPatchesAll = 0
    $resolvedPatchesAll = 0
    $unresolvedDynamicAll = 0
    $totalPatches50 = 0
    $resolvedPatches50 = 0

    function Add-RuleHits {
        param(
            [object[]]$Diagnostics,
            [string]$EntryId,
            [string]$Era,
            [string]$Bucket
        )
        if ($null -eq $Diagnostics) { return }
        foreach ($d in $Diagnostics) {
            $rid = [string]$d.ruleId
            if (-not $ruleStats.ContainsKey($rid)) {
                $ruleStats[$rid] = @{
                    ruleId           = $rid
                    severity         = [string]$d.severity
                    certainty        = [string]$d.certainty
                    spt50ScanHits    = 0
                    spt41ScanHits    = 0
                    checkPatchesHits = 0
                    diffApiHits      = 0
                    totalHits        = 0
                    mods             = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
                }
            }
            $st = $ruleStats[$rid]
            $st.totalHits++
            [void]$st.mods.Add($EntryId)
            switch ($Bucket) {
                "scan" {
                    if ($Era -eq "spt50") { $st.spt50ScanHits++ } else { $st.spt41ScanHits++ }
                }
                "check-patches" { $st.checkPatchesHits++ }
                "diff-api" { $st.diffApiHits++ }
            }
        }
    }

    foreach ($entry in $entries) {
        $entryRoot = Join-Path $resolvedCorpusDir $entry.era $entry.id
        $entryRepoDir = Join-Path $entryRoot "repo"
        $entryDllDir = Join-Path $entryRoot "dlls"

        if (-not (Test-Path -LiteralPath (Join-Path $entryRepoDir ".git"))) {
            $failed++
            $crashCount++
            $crashDetails.Add("[$($entry.id)] Missing synced git repository at '$entryRepoDir'.")
            continue
        }

        $gitHead = (& git -C $entryRepoDir rev-parse --short=8 HEAD 2>$null)
        if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($gitHead)) {
            $gitHead = "unknown"
        }
        else {
            $gitHead = $gitHead.Trim()
        }

        # 1. Unified scan on repository directory
        $scanArgs = [System.Collections.Generic.List[string]]::new()
        $scanArgs.AddRange([string[]]@("scan", $entryRepoDir, "--format", "json", "--fail-on", "none"))
        if (-not [string]::IsNullOrWhiteSpace($resolvedSpt5Dir)) {
            $scanArgs.AddRange([string[]]@("--spt5-dir", $resolvedSpt5Dir))
        }

        $scanRun = Invoke-DoctorJson -CliDllPath $cliDll -CliArgs $scanArgs.ToArray()
        $totalInvocations++
        $scanLatencies.Add($scanRun.ElapsedMs)

        $entryCrashed = $false
        if ($scanRun.Crashed) {
            $entryCrashed = $true
            $crashCount++
            $crashDetails.Add("[$($entry.id)] scan crashed (exit=$($scanRun.ExitCode), parseErr=$($scanRun.ParseError)): $($scanRun.StdErr)")
        }

        $scanDiags = @(if ($null -ne $scanRun.Report -and $null -ne $scanRun.Report.diagnostics) { $scanRun.Report.diagnostics })
        Add-RuleHits -Diagnostics $scanDiags -EntryId $entry.id -Era $entry.era -Bucket "scan"

        $confirmedTraps = @($scanDiags | Where-Object { $_.certainty -eq "ConfirmedTrap" }).Count
        $apiDiffHandoffs = @($scanDiags | Where-Object { $_.certainty -eq "ApiDiffHandoff" }).Count
        $manualChecks = @($scanDiags | Where-Object { $_.certainty -eq "ManualCheck" }).Count
        $scannedProjectCount = if ($null -ne $scanRun.Report) { @($scanRun.Report.scannedAssemblies).Count } else { 0 }

        # Tier-1 C# source & manifest zero-FP hard gate
        if ([bool]$entry.zeroFpGate) {
            $nonUnbuiltScanFps = @($scanDiags | Where-Object { $_.ruleId -ne "UNBUILT_PROJECT_ASSEMBLY" })
            if ($nonUnbuiltScanFps.Count -gt 0) {
                $tier1FalsePositiveCount += $nonUnbuiltScanFps.Count
                foreach ($fp in $nonUnbuiltScanFps) {
                    $tier1FpDetails.Add("[$($entry.id) scan] $($fp.ruleId) ($($fp.severity)/$($fp.certainty)) in $($fp.assemblyName): $($fp.message)")
                }
            }
        }

        # 2. Resolve optional compiled .dll target directory (extracted release assets or local Tier-1/4.1 SPT modules)
        $dllTargetDir = $null
        if ((Test-Path -LiteralPath $entryDllDir) -and @(Get-ChildItem -LiteralPath $entryDllDir -Filter "*.dll" -File).Count -gt 0) {
            $dllTargetDir = $entryDllDir
        }
        elseif ($entry.id -eq "spt-modules-50" -and -not [string]::IsNullOrWhiteSpace($resolvedSpt5Dir)) {
            $tier1PluginsDir = Join-Path $resolvedSpt5Dir "BepInEx" "plugins" "sptushonka"
            if ((Test-Path -LiteralPath $tier1PluginsDir) -and @(Get-ChildItem -LiteralPath $tier1PluginsDir -Filter "*.dll" -File).Count -gt 0) {
                $dllTargetDir = $tier1PluginsDir
            }
        }
        elseif ($entry.id -eq "spt-modules-41" -and -not [string]::IsNullOrWhiteSpace($resolvedSpt4Dir)) {
            $spt41PluginsDir = Join-Path $resolvedSpt4Dir "BepInEx" "plugins" "spt"
            if ((Test-Path -LiteralPath $spt41PluginsDir) -and @(Get-ChildItem -LiteralPath $spt41PluginsDir -Filter "*.dll" -File).Count -gt 0) {
                $dllTargetDir = $spt41PluginsDir
            }
        }

        $dllCount = 0
        $patchMs = $null
        $patchTotal = $null
        $patchResolved = $null
        $patchDynamic = $null
        $patchMissing = $null
        $staticExtracted = $null
        $patchPct = $null
        $patchDiagCount = $null
        $diffMs = $null
        $diffDiagCount = $null

        if (-not [string]::IsNullOrWhiteSpace($dllTargetDir)) {
            $dllCount = @(Get-ChildItem -LiteralPath $dllTargetDir -Filter "*.dll" -File).Count

            # 2a. check-patches
            $patchArgs = [System.Collections.Generic.List[string]]::new()
            $patchArgs.AddRange([string[]]@("check-patches", $dllTargetDir, "--format", "json", "--fail-on", "none"))
            if (-not [string]::IsNullOrWhiteSpace($resolvedSpt5Dir)) {
                $patchArgs.AddRange([string[]]@("--spt5-dir", $resolvedSpt5Dir))
            }

            $patchRun = Invoke-DoctorJson -CliDllPath $cliDll -CliArgs $patchArgs.ToArray()
            $totalInvocations++
            $patchMs = $patchRun.ElapsedMs
            $patchLatencies.Add($patchRun.ElapsedMs)

            if ($patchRun.Crashed) {
                $entryCrashed = $true
                $crashCount++
                $crashDetails.Add("[$($entry.id)] check-patches crashed (exit=$($patchRun.ExitCode), parseErr=$($patchRun.ParseError)): $($patchRun.StdErr)")
            }
            elseif ($null -ne $patchRun.Report) {
                $patchDiags = @(if ($null -ne $patchRun.Report.diagnostics) { $patchRun.Report.diagnostics })
                $patchDiagCount = $patchDiags.Count
                Add-RuleHits -Diagnostics $patchDiags -EntryId $entry.id -Era $entry.era -Bucket "check-patches"

                $prProp = $patchRun.Report.PSObject.Properties["patchResolution"]
                if ($null -ne $prProp -and $null -ne $prProp.Value) {
                    $pr = $prProp.Value
                    $patchTotal = [int]$pr.totalPatches
                    $patchResolved = [int]$pr.resolvedPatches
                    $patchDynamic = [int]$pr.unresolvedDynamicPatches
                    $patchMissing = [int]$pr.missingTargetPatches
                    $staticExtracted = $patchTotal - $patchDynamic
                    $patchPct = if ($patchTotal -gt 0) { [math]::Round((100.0 * $staticExtracted) / $patchTotal, 2) } else { 100.0 }

                    $totalPatchesAll += $patchTotal
                    $resolvedPatchesAll += $staticExtracted
                    $unresolvedDynamicAll += $patchDynamic
                    if ($entry.era -eq "spt50") {
                        $totalPatches50 += $patchTotal
                        $resolvedPatches50 += $patchResolved
                    }
                }

                if ([bool]$entry.zeroFpGate -and $patchDiags.Count -gt 0) {
                    $tier1FalsePositiveCount += $patchDiags.Count
                    foreach ($fp in $patchDiags) {
                        $tier1FpDetails.Add("[$($entry.id) check-patches] $($fp.ruleId) ($($fp.severity)/$($fp.certainty)) in $($fp.assemblyName): $($fp.message)")
                    }
                }
            }

            # 2b. diff-api (requires --spt5-dir)
            if (-not [string]::IsNullOrWhiteSpace($resolvedSpt5Dir)) {
                $diffArgs = @("diff-api", $dllTargetDir, "--spt5-dir", $resolvedSpt5Dir, "--format", "json", "--fail-on", "none")
                $diffRun = Invoke-DoctorJson -CliDllPath $cliDll -CliArgs $diffArgs
                $totalInvocations++
                $diffMs = $diffRun.ElapsedMs
                $diffLatencies.Add($diffRun.ElapsedMs)

                if ($diffRun.Crashed) {
                    $entryCrashed = $true
                    $crashCount++
                    $crashDetails.Add("[$($entry.id)] diff-api crashed (exit=$($diffRun.ExitCode), parseErr=$($diffRun.ParseError)): $($diffRun.StdErr)")
                }
                elseif ($null -ne $diffRun.Report) {
                    $diffDiags = @(if ($null -ne $diffRun.Report.diagnostics) { $diffRun.Report.diagnostics })
                    $diffDiagCount = $diffDiags.Count
                    Add-RuleHits -Diagnostics $diffDiags -EntryId $entry.id -Era $entry.era -Bucket "diff-api"

                    if ([bool]$entry.zeroFpGate -and $diffDiags.Count -gt 0) {
                        $tier1FalsePositiveCount += $diffDiags.Count
                        foreach ($fp in $diffDiags) {
                            $tier1FpDetails.Add("[$($entry.id) diff-api] $($fp.ruleId) ($($fp.severity)/$($fp.certainty)) in $($fp.assemblyName): $($fp.message)")
                        }
                    }
                }
            }
        }

        $status = "PASS"
        if ($entryCrashed) {
            $status = "CRASH"
            $failed++
        }
        elseif ([bool]$entry.zeroFpGate -and $tier1FalsePositiveCount -gt 0) {
            $status = "TIER1_FP"
            $failed++
        }
        else {
            $processed++
        }

        Write-Host ("[{0}] {1} ({2}@{3} #{4}) -> scan={5}ms (projs={6}, trap={7}, diff={8}, manual={9}), dlls={10}, status={11}" -f `
            $entry.era, $entry.id, $entry.repo, $entry.ref, $gitHead, $scanRun.ElapsedMs, $scannedProjectCount, $confirmedTraps, $apiDiffHandoffs, $manualChecks, $dllCount, $status)

        $entryResults.Add([pscustomobject]@{
            id                     = $entry.id
            era                    = $entry.era
            stratum                = $entry.stratum
            repo                   = $entry.repo
            ref                    = $entry.ref
            commit                 = $gitHead
            zeroFpGate             = [bool]$entry.zeroFpGate
            scannedProjects        = $scannedProjectCount
            scanMs                 = $scanRun.ElapsedMs
            scanTotalDiagnostics   = $scanDiags.Count
            confirmedTrapCount     = $confirmedTraps
            apiDiffHandoffCount    = $apiDiffHandoffs
            manualCheckCount       = $manualChecks
            dllCount               = $dllCount
            checkPatchesMs         = $patchMs
            checkPatchesDiagCount  = $patchDiagCount
            totalPatches           = $patchTotal
            resolvedPatches        = $patchResolved
            missingTargetPatches   = $patchMissing
            staticExtractedPatches = $staticExtracted
            unresolvedDynamicCount = $patchDynamic
            patchResolutionPct     = $patchPct
            diffApiMs              = $diffMs
            diffApiDiagCount       = $diffDiagCount
            status                 = $status
        })
    }

    $suiteSw.Stop()

    $overallPatchPct = if ($totalPatchesAll -gt 0) { [math]::Round((100.0 * $resolvedPatchesAll) / $totalPatchesAll, 2) } else { 100.0 }
    $spt50PatchPct = if ($totalPatches50 -gt 0) { [math]::Round((100.0 * $resolvedPatches50) / $totalPatches50, 2) } else { 100.0 }
    $lowRes50Entries = @($entryResults | Where-Object { $_.era -eq "spt50" -and $null -ne $_.totalPatches -and $_.totalPatches -gt 0 -and $_.patchResolutionPct -lt 90.0 })

    $orderedRules = @(
        $ruleStats.Values |
        Sort-Object -Property @{ Expression = { $_.totalHits }; Descending = $true }, @{ Expression = { $_.ruleId }; Descending = $false } |
        ForEach-Object {
            [pscustomobject]@{
                ruleId           = $_.ruleId
                severity         = $_.severity
                certainty        = $_.certainty
                totalHits        = $_.totalHits
                distinctModsHit  = $_.mods.Count
                spt50ScanHits    = $_.spt50ScanHits
                spt41ScanHits    = $_.spt41ScanHits
                checkPatchesHits = $_.checkPatchesHits
                diffApiHits      = $_.diffApiHits
            }
        }
    )

    $scanVals = $scanLatencies.ToArray()
    $patchVals = $patchLatencies.ToArray()
    $diffVals = $diffLatencies.ToArray()

    $scorecardObj = [ordered]@{
        generatedAtUtc      = [DateTimeOffset]::UtcNow.ToString("o")
        corpusRoot          = $resolvedCorpusDir
        spt5DirUsed         = $resolvedSpt5Dir
        spt4DirUsed         = $resolvedSpt4Dir
        hardGates           = [ordered]@{
            passed              = ($crashCount -eq 0 -and $tier1FalsePositiveCount -eq 0 -and $failed -eq 0)
            unhandledCrashes    = $crashCount
            tier1FalsePositives = $tier1FalsePositiveCount
            crashDetails        = $crashDetails.ToArray()
            tier1FpDetails      = $tier1FpDetails.ToArray()
        }
        summary             = [ordered]@{
            totalEntries        = $entries.Count
            spt50Entries        = @($entryResults | Where-Object { $_.era -eq "spt50" }).Count
            spt41Entries        = @($entryResults | Where-Object { $_.era -eq "spt41" }).Count
            entriesWithDlls     = @($entryResults | Where-Object { $_.dllCount -gt 0 }).Count
            processed           = $processed
            skipped             = $skipped
            failed              = $failed
            totalCliInvocations = $totalInvocations
            totalElapsedMs      = [math]::Round($suiteSw.Elapsed.TotalMilliseconds, 1)
        }
        latencyMs           = [ordered]@{
            scan         = [ordered]@{ count = $scanVals.Count; min = (Get-Percentile $scanVals 0); median = (Get-Percentile $scanVals 50); p95 = (Get-Percentile $scanVals 95); max = (Get-Percentile $scanVals 100) }
            checkPatches = [ordered]@{ count = $patchVals.Count; min = (Get-Percentile $patchVals 0); median = (Get-Percentile $patchVals 50); p95 = (Get-Percentile $patchVals 95); max = (Get-Percentile $patchVals 100) }
            diffApi      = [ordered]@{ count = $diffVals.Count; min = (Get-Percentile $diffVals 0); median = (Get-Percentile $diffVals 50); p95 = (Get-Percentile $diffVals 95); max = (Get-Percentile $diffVals 100) }
        }
        patchResolution     = [ordered]@{
            allEntries   = [ordered]@{ resolved = $resolvedPatchesAll; total = $totalPatchesAll; unresolvedDynamic = $unresolvedDynamicAll; resolutionPct = $overallPatchPct }
            spt50Entries = [ordered]@{ resolved = $resolvedPatches50; total = $totalPatches50; resolutionPct = $spt50PatchPct; entriesBelow90Pct = @($lowRes50Entries | ForEach-Object { $_.id }) }
        }
        ruleHitDistribution = $orderedRules
        entries             = $entryResults.ToArray()
    }

    $fullOutJson = Resolve-FullPathFromPwd -RawPath $OutJson
    $fullOutMd = Resolve-FullPathFromPwd -RawPath $OutMarkdown
    New-Item -ItemType Directory -Path ([System.IO.Path]::GetDirectoryName($fullOutJson)) -Force | Out-Null
    New-Item -ItemType Directory -Path ([System.IO.Path]::GetDirectoryName($fullOutMd)) -Force | Out-Null

    $scorecardObj | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $fullOutJson -Encoding UTF8

    $md = [System.Text.StringBuilder]::new()
    [void]$md.AppendLine("# Corpus Scorecard — spt-il2cpp-doctor (Wave 6 Baseline)")
    [void]$md.AppendLine()
    [void]$md.AppendLine("- **Generated (UTC):** ``$($scorecardObj.generatedAtUtc)``")
    [void]$md.AppendLine("- **External Corpus Root:** ``$resolvedCorpusDir``")
    [void]$md.AppendLine("- **SPT 5.0 Reference Root:** ``$(if ($resolvedSpt5Dir) { $resolvedSpt5Dir } else { 'none (offline mode)' })``")
    [void]$md.AppendLine("- **Hard Gate Verdict:** **$(if ($scorecardObj.hardGates.passed) { 'PASS' } else { 'FAIL' })** (unhandled crashes: ``$crashCount``, Tier-1 FPs: ``$tier1FalsePositiveCount``)")
    [void]$md.AppendLine("- **Coverage:** ``$($entries.Count)`` pinned entries (``$($scorecardObj.summary.spt50Entries)`` SPT 5.0 + ``$($scorecardObj.summary.spt41Entries)`` SPT 4.1; ``$($scorecardObj.summary.entriesWithDlls)`` with compiled client ``.dll`` sets; ``$totalInvocations`` CLI runs in ``$([math]::Round($suiteSw.Elapsed.TotalSeconds, 1))s``)")
    [void]$md.AppendLine()
    [void]$md.AppendLine("## 1. Latency & Patch-Target Resolution Summary")
    [void]$md.AppendLine()
    [void]$md.AppendLine("| Command | Runs | Min (ms) | Median (ms) | P95 (ms) | Max (ms) |")
    [void]$md.AppendLine("| :--- | ---: | ---: | ---: | ---: | ---: |")
    [void]$md.AppendLine("| ``scan`` | $($scanVals.Count) | $($scorecardObj.latencyMs.scan.min) | $($scorecardObj.latencyMs.scan.median) | $($scorecardObj.latencyMs.scan.p95) | $($scorecardObj.latencyMs.scan.max) |")
    [void]$md.AppendLine("| ``check-patches`` | $($patchVals.Count) | $($scorecardObj.latencyMs.checkPatches.min) | $($scorecardObj.latencyMs.checkPatches.median) | $($scorecardObj.latencyMs.checkPatches.p95) | $($scorecardObj.latencyMs.checkPatches.max) |")
    [void]$md.AppendLine("| ``diff-api`` | $($diffVals.Count) | $($scorecardObj.latencyMs.diffApi.min) | $($scorecardObj.latencyMs.diffApi.median) | $($scorecardObj.latencyMs.diffApi.p95) | $($scorecardObj.latencyMs.diffApi.max) |")
    [void]$md.AppendLine()
    [void]$md.AppendLine("- **Overall Static Patch Target Resolution (all compiled ``.dll`` sets):** ``$resolvedPatchesAll / $totalPatchesAll`` (``$overallPatchPct%``, dynamic unresolved: ``$unresolvedDynamicAll``)")
    [void]$md.AppendLine("- **SPT 5.0 Compiled ``.dll`` Patch Target Resolution:** ``$resolvedPatches50 / $totalPatches50`` (``$spt50PatchPct%``; entries ``< 90%``: ``$(if ($lowRes50Entries.Count -eq 0) { 'none' } else { ($lowRes50Entries.id -join ', ') })``)")
    [void]$md.AppendLine()
    [void]$md.AppendLine("## 2. Rule Hit Distribution Across Corpus")
    [void]$md.AppendLine()
    [void]$md.AppendLine("| Rule ID | Certainty | Severity | Total Hits | Distinct Entries | 5.0 ``scan`` | 4.1 ``scan`` | ``check-patches`` | ``diff-api`` |")
    [void]$md.AppendLine("| :--- | :--- | :--- | ---: | ---: | ---: | ---: | ---: | ---: |")
    foreach ($r in $orderedRules) {
        [void]$md.AppendLine("| ``$($r.ruleId)`` | $($r.certainty) | $($r.severity) | $($r.totalHits) | $($r.distinctModsHit) | $($r.spt50ScanHits) | $($r.spt41ScanHits) | $($r.checkPatchesHits) | $($r.diffApiHits) |")
    }
    [void]$md.AppendLine()
    [void]$md.AppendLine("## 3. Per-Entry Results")
    [void]$md.AppendLine()
    [void]$md.AppendLine("| Era | Stratum | Entry ID | Repo @ Ref (Commit) | Projs | ``scan`` (ms) | Trap / Diff / Manual | DLLs | Patch Resolution | ``diff-api`` Hits | Status |")
    [void]$md.AppendLine("| :--- | :--- | :--- | :--- | ---: | ---: | ---: | ---: | ---: | ---: | :--- |")
    foreach ($er in $entryResults) {
        $patchCell = if ($null -ne $er.totalPatches) { "$($er.staticExtractedPatches)/$($er.totalPatches) ($($er.patchResolutionPct)%, 5.0-hit=$($er.resolvedPatches))" } else { "-" }
        $diffCell = if ($null -ne $er.diffApiDiagCount) { "$($er.diffApiDiagCount)" } else { "-" }
        [void]$md.AppendLine("| $($er.era) | $($er.stratum) | ``$($er.id)`` | ``$($er.repo)@$($er.ref)`` (``$($er.commit)``) | $($er.scannedProjects) | $($er.scanMs) | $($er.confirmedTrapCount) / $($er.apiDiffHandoffCount) / $($er.manualCheckCount) | $($er.dllCount) | $patchCell | $diffCell | **$($er.status)** |")
    }

    if ($crashDetails.Count -gt 0 -or $tier1FpDetails.Count -gt 0) {
        [void]$md.AppendLine()
        [void]$md.AppendLine("## 4. Gate Failures")
        foreach ($cd in $crashDetails) { [void]$md.AppendLine("- **CRASH:** $cd") }
        foreach ($fp in $tier1FpDetails) { [void]$md.AppendLine("- **TIER1_FP:** $fp") }
    }

    Set-Content -LiteralPath $fullOutMd -Value $md.ToString() -Encoding UTF8

    Write-Host ("Corpus scorecard summary: processed={0}, skipped={1}, failed={2}, crashes={3}, tier1_fps={4}, elapsed={5}s" -f `
        $processed, $skipped, $failed, $crashCount, $tier1FalsePositiveCount, [math]::Round($suiteSw.Elapsed.TotalSeconds, 1))
    Write-Host "Scorecard written to '$fullOutMd' and '$fullOutJson'."

    if (-not $scorecardObj.hardGates.passed) {
        foreach ($cd in $crashDetails) { [Console]::Error.WriteLine("CRASH: $cd") }
        foreach ($fp in $tier1FpDetails) { [Console]::Error.WriteLine("TIER1_FP: $fp") }
        exit 1
    }

    exit 0
}
catch {
    [Console]::Error.WriteLine("ERROR: $($_.Exception.Message)")
    exit 2
}
