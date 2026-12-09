#Requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter()]
    [string]$CorpusDir,

    [Parameter()]
    [string]$ManifestPath = (Join-Path $PSScriptRoot "corpus-manifest.json"),

    [Parameter()]
    [string[]]$OnlyIds,

    [Parameter()]
    [switch]$Update,

    [Parameter()]
    [switch]$VerifyOnly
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

    return $normalizedCorpus
}

function Test-ManagedEcmaAssembly {
    param([string]$FilePath)

    try {
        $fs = [System.IO.File]::OpenRead($FilePath)
        try {
            $pe = [System.Reflection.PortableExecutable.PEReader]::new($fs)
            try {
                return $pe.HasMetadata
            }
            finally {
                $pe.Dispose()
            }
        }
        finally {
            $fs.Dispose()
        }
    }
    catch {
        return $false
    }
}

function Test-ValidGitCheckout {
    param([string]$RepoDir)

    $gitDir = Join-Path $RepoDir ".git"
    if (-not (Test-Path -LiteralPath $gitDir)) {
        return $false
    }

    & git -C $RepoDir rev-parse --verify HEAD *> $null
    if ($LASTEXITCODE -ne 0) {
        return $false
    }

    $nonGitItems = @(Get-ChildItem -LiteralPath $RepoDir -Force -ErrorAction SilentlyContinue | Where-Object { $_.Name -ne ".git" })
    return ($nonGitItems.Count -gt 0)
}

function Test-BundledThirdPartyDll {
    param([string]$FileName)

    $lower = $FileName.ToLowerInvariant()
    if ($lower.EndsWith(".resources.dll")) { return $true }
    $exactSkips = @(
        "0harmony.dll",
        "newtonsoft.json.dll",
        "yamldotnet.dll",
        "litenetlib.dll",
        "open.nat.dll",
        "netstandard.dll"
    )
    if ($exactSkips -contains $lower) { return $true }
    if ($lower.StartsWith("system.") -or
        $lower.StartsWith("microsoft.") -or
        $lower.StartsWith("mono.cecil") -or
        $lower.StartsWith("sirenix.") -or
        $lower.StartsWith("dotween")) {
        return $true
    }
    return $false
}

function Expand-CorpusArchive {
    param(
        [Parameter(Mandatory)]
        [string]$ArchivePath,
        [Parameter(Mandatory)]
        [string]$DestinationDir
    )

    New-Item -ItemType Directory -Path $DestinationDir -Force | Out-Null

    $sevenZip = Get-Command 7z -ErrorAction SilentlyContinue
    if ($null -ne $sevenZip) {
        & $sevenZip.Source x "-y" "-o$DestinationDir" $ArchivePath | Out-Null
        if ($LASTEXITCODE -eq 0) {
            return
        }
    }

    $tarCmd = Get-Command tar -ErrorAction SilentlyContinue
    if ($null -ne $tarCmd) {
        & $tarCmd.Source -xf $ArchivePath -C $DestinationDir
        if ($LASTEXITCODE -eq 0) {
            return
        }
    }

    if ($ArchivePath.EndsWith(".zip", [System.StringComparison]::OrdinalIgnoreCase)) {
        Expand-Archive -LiteralPath $ArchivePath -DestinationPath $DestinationDir -Force
        return
    }

    throw "Unable to extract archive '$ArchivePath' (neither 7z nor tar succeeded)."
}

try {
    $repoRoot = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot "..")).Path
    $resolvedCorpusDir = Resolve-ExternalCorpusRoot -ExplicitDir $CorpusDir -RepoRoot $repoRoot

    if (-not (Test-Path -LiteralPath $ManifestPath)) {
        throw "Corpus manifest not found at '$ManifestPath'."
    }

    $manifest = Get-Content -LiteralPath $ManifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($null -eq $manifest.entries -or $manifest.entries.Count -eq 0) {
        throw "Corpus manifest '$ManifestPath' contains zero entries."
    }

    $seenIds = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
    foreach ($item in $manifest.entries) {
        if ([string]::IsNullOrWhiteSpace($item.id) -or -not $seenIds.Add($item.id)) {
            throw "Duplicate or empty entry id '$($item.id)' in '$ManifestPath'."
        }
        if ($item.era -notin @("spt50", "spt41")) {
            throw "Invalid era '$($item.era)' on entry '$($item.id)'."
        }
        if ([string]::IsNullOrWhiteSpace($item.gitUrl) -or [string]::IsNullOrWhiteSpace($item.ref)) {
            throw "Missing gitUrl or ref on entry '$($item.id)'."
        }
    }

    $selectedEntries = @($manifest.entries)
    if ($null -ne $OnlyIds -and $OnlyIds.Count -gt 0) {
        $expandedIds = @($OnlyIds | ForEach-Object { $_ -split ',' } | Where-Object { -not [string]::IsNullOrWhiteSpace($_) } | ForEach-Object { $_.Trim() })
        $filterSet = [System.Collections.Generic.HashSet[string]]::new([string[]]$expandedIds, [System.StringComparer]::OrdinalIgnoreCase)
        $selectedEntries = @($selectedEntries | Where-Object { $filterSet.Contains($_.id) })
    }

    if (-not $VerifyOnly) {
        New-Item -ItemType Directory -Path $resolvedCorpusDir -Force | Out-Null
    }

    $processed = 0
    $skipped = 0
    $failed = 0
    $failures = [System.Collections.Generic.List[string]]::new()

    $prevLfsSkip = $env:GIT_LFS_SKIP_SMUDGE
    $prevGitPrompt = $env:GIT_TERMINAL_PROMPT
    $env:GIT_LFS_SKIP_SMUDGE = "1"
    $env:GIT_TERMINAL_PROMPT = "0"

    try {
        foreach ($entry in $selectedEntries) {
            $entryRoot = Join-Path $resolvedCorpusDir $entry.era $entry.id
            $repoDir = Join-Path $entryRoot "repo"
            $dllDir = Join-Path $entryRoot "dlls"
            $gitDir = Join-Path $repoDir ".git"
            $assetUrls = @($entry.releaseAssets | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })

            if ($VerifyOnly) {
                $entryOk = $true
                if (-not (Test-ValidGitCheckout -RepoDir $repoDir)) {
                    $entryOk = $false
                    $failures.Add("[$($entry.id)] Missing or incomplete git checkout at '$repoDir'.")
                }

                if ($assetUrls.Count -gt 0) {
                    $managedDlls = @(if (Test-Path -LiteralPath $dllDir) {
                        Get-ChildItem -LiteralPath $dllDir -Filter "*.dll" -File | Where-Object { Test-ManagedEcmaAssembly -FilePath $_.FullName }
                    })
                    if ($managedDlls.Count -eq 0) {
                        $entryOk = $false
                        $failures.Add("[$($entry.id)] Missing extracted managed release .dll files at '$dllDir'.")
                    }
                }

                if ($entryOk) {
                    $processed++
                }
                else {
                    $failed++
                }
                continue
            }

            $didWork = $false
            try {
                if (Test-ValidGitCheckout -RepoDir $repoDir) {
                    if ($Update) {
                        Write-Host "[$($entry.id)] Fetching $($entry.repo)@$($entry.ref)..."
                        & git -C $repoDir fetch --depth 1 origin $entry.ref --quiet
                        if ($LASTEXITCODE -ne 0) {
                            throw "git fetch failed with exit code $LASTEXITCODE"
                        }
                        & git -C $repoDir checkout -f FETCH_HEAD --quiet
                        if ($LASTEXITCODE -ne 0) {
                            throw "git checkout failed with exit code $LASTEXITCODE"
                        }
                        $didWork = $true
                    }
                }
                else {
                    if (Test-Path -LiteralPath $repoDir) {
                        Remove-Item -LiteralPath $repoDir -Recurse -Force
                    }
                    New-Item -ItemType Directory -Path $entryRoot -Force | Out-Null
                    Write-Host "[$($entry.id)] Cloning $($entry.repo)@$($entry.ref) (blob-filtered source checkout)..."
                    & git -c filter.lfs.smudge= -c filter.lfs.required=false clone --filter=blob:none --no-checkout --depth 1 --single-branch --branch $entry.ref --no-tags --quiet $entry.gitUrl $repoDir
                    if ($LASTEXITCODE -ne 0) {
                        throw "git clone failed with exit code $LASTEXITCODE"
                    }

                    $sparsePatterns = @(
                        "/*",
                        "!*.bundle",
                        "!*.unity3d",
                        "!*.assets",
                        "!*.resS",
                        "!*.resource",
                        "!*.bank",
                        "!*.wav",
                        "!*.ogg",
                        "!*.mp3",
                        "!*.mp4",
                        "!*.webm",
                        "!*.png",
                        "!*.jpg",
                        "!*.jpeg",
                        "!*.tga",
                        "!*.dds",
                        "!*.psd",
                        "!*.fbx",
                        "!*.blend",
                        "!*.7z",
                        "!*.zip",
                        "!*.rar",
                        "!*.tar.gz"
                    )
                    & git -C $repoDir sparse-checkout set --no-cone @sparsePatterns
                    if ($LASTEXITCODE -ne 0) {
                        throw "git sparse-checkout failed with exit code $LASTEXITCODE"
                    }
                    & git -c filter.lfs.smudge= -c filter.lfs.required=false -C $repoDir checkout --quiet
                    if ($LASTEXITCODE -ne 0) {
                        throw "git checkout failed with exit code $LASTEXITCODE"
                    }
                    $didWork = $true
                }

                if ($assetUrls.Count -gt 0) {
                    $markerPath = Join-Path $dllDir ".synced-assets.json"
                    $expectedKey = ($assetUrls -join "|")
                    $existingDlls = @(if (Test-Path -LiteralPath $dllDir) {
                        Get-ChildItem -LiteralPath $dllDir -Filter "*.dll" -File
                    })

                    $hasNonManagedDll = @($existingDlls | Where-Object { -not (Test-ManagedEcmaAssembly -FilePath $_.FullName) }).Count -gt 0
                    $assetsUpToDate = $false
                    if ($existingDlls.Count -gt 0 -and -not $hasNonManagedDll -and (Test-Path -LiteralPath $markerPath) -and -not $Update) {
                        $markerObj = Get-Content -LiteralPath $markerPath -Raw -Encoding UTF8 | ConvertFrom-Json
                        if ($markerObj.assetKey -eq $expectedKey) {
                            $assetsUpToDate = $true
                        }
                    }

                    if (-not $assetsUpToDate) {
                        Write-Host "[$($entry.id)] Syncing $($assetUrls.Count) release asset(s)..."
                        $downloadCacheDir = Join-Path $resolvedCorpusDir "_downloads" $entry.id
                        $stagingRoot = Join-Path $resolvedCorpusDir "_staging" "$($entry.id)_$([guid]::NewGuid().ToString('N'))"
                        New-Item -ItemType Directory -Path $downloadCacheDir -Force | Out-Null
                        New-Item -ItemType Directory -Path $stagingRoot -Force | Out-Null

                        if (Test-Path -LiteralPath $dllDir) {
                            Remove-Item -LiteralPath $dllDir -Recurse -Force
                        }
                        New-Item -ItemType Directory -Path $dllDir -Force | Out-Null

                        try {
                            $assetIdx = 0
                            foreach ($url in $assetUrls) {
                                $assetIdx++
                                $uri = [System.Uri]$url
                                $fileName = [System.IO.Path]::GetFileName($uri.LocalPath)
                                $cachedFile = Join-Path $downloadCacheDir ("{0:D2}_{1}" -f $assetIdx, $fileName)

                                if (-not (Test-Path -LiteralPath $cachedFile) -or $Update) {
                                    Invoke-WebRequest -Uri $url -OutFile $cachedFile -UseBasicParsing
                                }

                                if ($fileName.EndsWith(".dll", [System.StringComparison]::OrdinalIgnoreCase)) {
                                    if (Test-ManagedEcmaAssembly -FilePath $cachedFile) {
                                        Copy-Item -LiteralPath $cachedFile -Destination (Join-Path $dllDir $fileName) -Force
                                    }
                                    continue
                                }

                                $extractDir = Join-Path $stagingRoot ("asset_{0:D2}" -f $assetIdx)
                                Expand-CorpusArchive -ArchivePath $cachedFile -DestinationDir $extractDir

                                $allDlls = @(Get-ChildItem -LiteralPath $extractDir -Filter "*.dll" -File -Recurse | Where-Object {
                                    $norm = $_.FullName.Replace('\', '/')
                                    $norm -notmatch '/user/mods/' -and
                                    $norm -notmatch '/SPT_Data/Server/' -and
                                    $norm -notmatch '/SPT_Runtime/user/mods/' -and
                                    -not $_.Name.EndsWith(".resources.dll", [System.StringComparison]::OrdinalIgnoreCase) -and
                                    (Test-ManagedEcmaAssembly -FilePath $_.FullName)
                                })

                                $bepDlls = @($allDlls | Where-Object {
                                    $norm = $_.FullName.Replace('\', '/')
                                    $norm -match '/BepInEx/(plugins|patchers)/'
                                })
                                $candidateDlls = @(if ($bepDlls.Count -gt 0) { $bepDlls } else { $allDlls })

                                $modDlls = @($candidateDlls | Where-Object { -not (Test-BundledThirdPartyDll -FileName $_.Name) })
                                $finalDlls = @(if ($modDlls.Count -gt 0) { $modDlls } else { $candidateDlls })

                                foreach ($dll in $finalDlls) {
                                    Copy-Item -LiteralPath $dll.FullName -Destination (Join-Path $dllDir $dll.Name) -Force
                                }
                            }

                            $extractedCount = @(Get-ChildItem -LiteralPath $dllDir -Filter "*.dll" -File).Count
                            if ($extractedCount -eq 0) {
                                throw "Zero client .dll assemblies were extracted from releaseAssets for '$($entry.id)'."
                            }

                            @{
                                id = $entry.id
                                syncedAtUtc = [DateTimeOffset]::UtcNow.ToString("o")
                                assetKey = $expectedKey
                                dllCount = $extractedCount
                            } | ConvertTo-Json | Set-Content -LiteralPath $markerPath -Encoding UTF8
                            $didWork = $true
                        }
                        finally {
                            if (Test-Path -LiteralPath $stagingRoot) {
                                Remove-Item -LiteralPath $stagingRoot -Recurse -Force -ErrorAction SilentlyContinue
                            }
                        }
                    }
                }

                if ($didWork) {
                    $processed++
                }
                else {
                    $skipped++
                }
            }
            catch {
                $failed++
                $msg = "[$($entry.id)] $($_.Exception.Message)"
                $failures.Add($msg)
                Write-Warning $msg
            }
        }
    }
    finally {
        $env:GIT_LFS_SKIP_SMUDGE = $prevLfsSkip
        $env:GIT_TERMINAL_PROMPT = $prevGitPrompt
    }

    $modeLabel = if ($VerifyOnly) { "verify-only" } else { "sync" }
    Write-Host ("Corpus {0} summary (root='{1}'): processed={2}, skipped={3}, failed={4}" -f $modeLabel, $resolvedCorpusDir, $processed, $skipped, $failed)

    if ($failed -gt 0) {
        foreach ($f in $failures) {
            [Console]::Error.WriteLine("ERROR: $f")
        }
        exit 1
    }

    exit 0
}
catch {
    [Console]::Error.WriteLine("ERROR: $($_.Exception.Message)")
    exit 2
}
