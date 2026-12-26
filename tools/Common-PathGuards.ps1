#Requires -Version 7.0
# Shared path normalization, symlink/reparse canonicalization, and outside-repo corpus guard helpers.

function Resolve-FullPathFromPwd {
    param([Parameter(Mandatory)][string]$RawPath)

    if ([System.IO.Path]::IsPathRooted($RawPath)) {
        return [System.IO.Path]::GetFullPath($RawPath)
    }

    return [System.IO.Path]::GetFullPath($RawPath, $PWD.ProviderPath)
}

function Test-IsExistingOrReparsePath {
    param([Parameter(Mandatory)][string]$Path)

    if (Test-Path -LiteralPath $Path) {
        return $true
    }

    try {
        $dirInfo = [System.IO.DirectoryInfo]::new($Path)
        if (-not [string]::IsNullOrEmpty($dirInfo.LinkTarget)) {
            return $true
        }
    }
    catch [System.IO.IOException], [System.UnauthorizedAccessException], [System.ArgumentException] {}

    try {
        $fileInfo = [System.IO.FileInfo]::new($Path)
        if (-not [string]::IsNullOrEmpty($fileInfo.LinkTarget)) {
            return $true
        }
    }
    catch [System.IO.IOException], [System.UnauthorizedAccessException], [System.ArgumentException] {}

    return $false
}

function ConvertFrom-Win32DevicePrefix {
    param([Parameter(Mandatory)][string]$Path)

    if ($Path.StartsWith('\??\', [System.StringComparison]::Ordinal) -or
        $Path.StartsWith('\\?\', [System.StringComparison]::Ordinal)) {
        $stripped = $Path.Substring(4)
        if ($stripped.StartsWith('UNC\', [System.StringComparison]::OrdinalIgnoreCase)) {
            return '\\' + $stripped.Substring(4)
        }
        return $stripped
    }

    return $Path
}

function Resolve-SingleSegmentLinkTarget {
    param([Parameter(Mandatory)][string]$SegmentPath)

    $linkTarget = $null
    if (Test-Path -LiteralPath $SegmentPath -PathType Container) {
        $di = [System.IO.DirectoryInfo]::new($SegmentPath)
        try {
            $resolved = $di.ResolveLinkTarget($true)
            if ($null -ne $resolved) {
                return ConvertFrom-Win32DevicePrefix -Path $resolved.FullName
            }
        }
        catch [System.IO.IOException] {}
        $linkTarget = $di.LinkTarget
    }
    elseif (Test-Path -LiteralPath $SegmentPath -PathType Leaf) {
        $fi = [System.IO.FileInfo]::new($SegmentPath)
        try {
            $resolved = $fi.ResolveLinkTarget($true)
            if ($null -ne $resolved) {
                return ConvertFrom-Win32DevicePrefix -Path $resolved.FullName
            }
        }
        catch [System.IO.IOException] {}
        $linkTarget = $fi.LinkTarget
    }
    else {
        # Dangling symlink/junction: Test-Path returns $false, so inspect LinkTarget lexically (matching CliRunner.cs).
        try {
            $di = [System.IO.DirectoryInfo]::new($SegmentPath)
            if (-not [string]::IsNullOrEmpty($di.LinkTarget)) {
                $linkTarget = $di.LinkTarget
            }
        }
        catch [System.IO.IOException], [System.UnauthorizedAccessException], [System.ArgumentException] {}

        if ([string]::IsNullOrEmpty($linkTarget)) {
            try {
                $fi = [System.IO.FileInfo]::new($SegmentPath)
                if (-not [string]::IsNullOrEmpty($fi.LinkTarget)) {
                    $linkTarget = $fi.LinkTarget
                }
            }
            catch [System.IO.IOException], [System.UnauthorizedAccessException], [System.ArgumentException] {}
        }
    }

    if ([string]::IsNullOrEmpty($linkTarget)) {
        return $null
    }

    $normalizedTarget = ConvertFrom-Win32DevicePrefix -Path $linkTarget
    if ([System.IO.Path]::IsPathRooted($normalizedTarget)) {
        return [System.IO.Path]::GetFullPath($normalizedTarget)
    }

    $parent = [System.IO.Path]::GetDirectoryName($SegmentPath)
    if ([string]::IsNullOrEmpty($parent)) {
        return [System.IO.Path]::GetFullPath($normalizedTarget)
    }

    return [System.IO.Path]::GetFullPath([System.IO.Path]::Combine($parent, $normalizedTarget))
}

function Resolve-CanonicalPath {
    param([Parameter(Mandatory)][string]$RawPath)

    $comparison = if ($IsWindows -or $IsMacOS) { [System.StringComparison]::OrdinalIgnoreCase } else { [System.StringComparison]::Ordinal }
    $full = Resolve-FullPathFromPwd -RawPath $RawPath

    for ($hop = 0; $hop -lt 16; $hop++) {
        $tail = [System.Collections.Generic.Stack[string]]::new()
        $current = $full
        while (-not [string]::IsNullOrEmpty($current) -and -not (Test-IsExistingOrReparsePath -Path $current)) {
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

        if ([string]::IsNullOrEmpty($current) -or -not (Test-IsExistingOrReparsePath -Path $current)) {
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
            $targetPath = Resolve-SingleSegmentLinkTarget -SegmentPath $rebuilt
            if ($null -ne $targetPath) {
                $rebuilt = $targetPath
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
