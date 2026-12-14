#Requires -Version 7.0
# Shared path normalization, symlink/reparse canonicalization, and outside-repo corpus guard helpers.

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
        [Parameter(Mandatory)]
        [string]$RepoRoot,
        [bool]$Required = $true,
        [switch]$MustExist,
        [string]$RequiredContext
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
        if ($Required) {
            $contextSuffix = if ([string]::IsNullOrWhiteSpace($RequiredContext)) { "" } else { " for $RequiredContext" }
            throw "Corpus directory is required$contextSuffix. Pass -CorpusDir <external-path> or set `$env:SPT_CORPUS_DIR to a path strictly outside '$normalizedRepo'."
        }
        return $null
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

    if ($MustExist -and -not (Test-Path -LiteralPath $normalizedCorpus)) {
        throw "Corpus directory '$normalizedCorpus' does not exist. Run tools/sync-corpus.ps1 first."
    }

    return $normalizedCorpus
}
