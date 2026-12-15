#Requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$ReportJsonPath,

    [Parameter()]
    [string]$Repository = $env:GITHUB_REPOSITORY,

    [Parameter()]
    [string]$RunUrl,

    [Parameter()]
    [switch]$DryRun,

    [Parameter()]
    [ValidateRange(0, [int]::MaxValue)]
    [int]$DryRunExistingIssueNumber = 0,

    [Parameter()]
    [string]$DryRunOutputPath
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$script:IssueMarker = '<!-- spt-il2cpp-doctor:upstream-watch -->'

function Get-OptionalPropertyValue {
    param(
        [object]$Object,
        [Parameter(Mandatory)]
        [string]$PropertyName
    )

    if ($null -eq $Object) {
        return $null
    }

    $prop = $Object.PSObject.Properties[$PropertyName]
    if ($null -eq $prop) {
        return $null
    }

    return $prop.Value
}

function Format-IsoUtc {
    param([object]$DateValue)

    if ($null -eq $DateValue) {
        return ''
    }
    if ($DateValue -is [DateTime]) {
        return $DateValue.ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')
    }
    if ($DateValue -is [DateTimeOffset]) {
        return $DateValue.ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')
    }
    $text = [string]$DateValue
    $parsed = [DateTimeOffset]::MinValue
    if ([DateTimeOffset]::TryParse($text, [System.Globalization.CultureInfo]::InvariantCulture, [System.Globalization.DateTimeStyles]::AssumeUniversal, [ref]$parsed)) {
        return $parsed.ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')
    }
    return $text
}

function ConvertTo-MarkdownCell {
    param([string]$Text)

    if ([string]::IsNullOrEmpty($Text)) {
        return ''
    }

    $cleaned = ($Text -replace "`r?`n", ' ').Trim()
    $cleaned = $cleaned.Replace('|', '\|')
    $cleaned = $cleaned.Replace('<', '&lt;').Replace('>', '&gt;')
    return $cleaned
}

function Sort-RowsDriftedFirst {
    param([object[]]$Rows)

    $drifted = [System.Collections.Generic.List[object]]::new()
    $other = [System.Collections.Generic.List[object]]::new()
    foreach ($r in @($Rows)) {
        if ($null -eq $r) { continue }
        if ([string]$r.status -eq 'DRIFT_DETECTED') {
            $drifted.Add($r)
        }
        else {
            $other.Add($r)
        }
    }

    $combined = [System.Collections.Generic.List[object]]::new()
    foreach ($r in $drifted) { $combined.Add($r) }
    foreach ($r in $other) { $combined.Add($r) }
    return ,$combined.ToArray()
}

function Format-RowsMarkdownTable {
    param(
        [object[]]$Rows,
        [switch]$IncludeStatus
    )

    $lines = [System.Collections.Generic.List[string]]::new()
    if ($IncludeStatus) {
        $lines.Add('| Signal | Status | Expected | Observed | Action |')
        $lines.Add('| :--- | :--- | :--- | :--- | :--- |')
    }
    else {
        $lines.Add('| Signal | Expected | Observed | Action |')
        $lines.Add('| :--- | :--- | :--- | :--- |')
    }

    foreach ($r in @($Rows)) {
        if ($null -eq $r) { continue }
        $sig = ConvertTo-MarkdownCell -Text ([string]$r.signal)
        $status = ConvertTo-MarkdownCell -Text ([string]$r.status)
        $exp = ConvertTo-MarkdownCell -Text ([string]$r.expected)
        $obs = ConvertTo-MarkdownCell -Text ([string]$r.observed)
        $act = ConvertTo-MarkdownCell -Text ([string]$r.action)
        if ($IncludeStatus) {
            $lines.Add("| ``$sig`` | ``$status`` | $exp | $obs | $act |")
        }
        else {
            $lines.Add("| ``$sig`` | $exp | $obs | $act |")
        }
    }

    return ($lines -join "`n")
}

function Get-SafeHttpsUrl {
    param([string]$Url)

    if ([string]::IsNullOrWhiteSpace($Url)) {
        return $null
    }

    $parsed = $null
    if (-not [System.Uri]::TryCreate($Url.Trim(), [System.UriKind]::Absolute, [ref]$parsed)) {
        throw "Invalid RunUrl '$Url'."
    }
    if (-not $parsed.Scheme.Equals('https', [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "Refusing non-HTTPS RunUrl '$Url'."
    }

    return $parsed.AbsoluteUri
}

function Build-IssueTitle {
    param(
        [int]$RuleSurfaceDrifted,
        [int]$EcosystemDrifted
    )

    if ($RuleSurfaceDrifted -gt 0 -and $EcosystemDrifted -gt 0) {
        return "Upstream SPT 5.0 drift: $RuleSurfaceDrifted rule-surface, $EcosystemDrifted ecosystem"
    }
    if ($RuleSurfaceDrifted -gt 0) {
        return "Upstream SPT 5.0 drift: $RuleSurfaceDrifted rule-surface"
    }
    if ($EcosystemDrifted -gt 0) {
        return "Upstream SPT 5.0 ecosystem chatter: $EcosystemDrifted update(s)"
    }

    return 'Upstream SPT 5.0 drift tracking'
}

function Build-IssueBody {
    param(
        [Parameter(Mandatory)][string]$BaselineCapturedAtUtc,
        [Parameter(Mandatory)][string]$GeneratedAtUtc,
        [object[]]$RuleSurfaceRows,
        [object[]]$EcosystemRows,
        [string]$SafeRunUrl
    )

    $ruleDrifted = @($RuleSurfaceRows | Where-Object { [string]$_.status -eq 'DRIFT_DETECTED' })
    $ruleUpToDate = @($RuleSurfaceRows | Where-Object { [string]$_.status -ne 'DRIFT_DETECTED' })
    $ecoDrifted = @($EcosystemRows | Where-Object { [string]$_.status -eq 'DRIFT_DETECTED' })
    $ecoSorted = Sort-RowsDriftedFirst -Rows $EcosystemRows

    $lines = [System.Collections.Generic.List[string]]::new()
    $lines.Add($script:IssueMarker)
    $lines.Add('')

    if ($ruleDrifted.Count -gt 0) {
        $lines.Add("> **Action needed:** $($ruleDrifted.Count) rule-surface signal(s) drifted from ``tools/upstream-baseline.json``.")
    }
    else {
        $lines.Add("> **Informational only:** All $($RuleSurfaceRows.Count) rule-surface signals match ``tools/upstream-baseline.json``. $($ecoDrifted.Count) ecosystem chatter signal(s) moved ahead.")
    }
    $lines.Add('')

    $metaLine = "- **Baseline captured:** ``$BaselineCapturedAtUtc`` | **Last checked:** ``$GeneratedAtUtc``"
    if (-not [string]::IsNullOrWhiteSpace($SafeRunUrl)) {
        $metaLine += " | [Workflow run]($SafeRunUrl)"
    }
    $lines.Add($metaLine)
    $lines.Add("- **Summary:** $($ruleDrifted.Count) / $($RuleSurfaceRows.Count) rule-surface drifted | $($ecoDrifted.Count) / $($EcosystemRows.Count) ecosystem chatter drifted")
    $lines.Add('')
    $lines.Add('## Rule-Surface Signals')
    $lines.Add('')

    if ($ruleDrifted.Count -gt 0) {
        $lines.Add((Format-RowsMarkdownTable -Rows $ruleDrifted))
        if ($ruleUpToDate.Count -gt 0) {
            $lines.Add('')
            $lines.Add('<details>')
            $lines.Add("<summary>Up-to-date rule-surface signals ($($ruleUpToDate.Count) / $($RuleSurfaceRows.Count))</summary>")
            $lines.Add('')
            $lines.Add((Format-RowsMarkdownTable -Rows $ruleUpToDate -IncludeStatus))
            $lines.Add('')
            $lines.Add('</details>')
        }
    }
    else {
        $lines.Add("All $($RuleSurfaceRows.Count) rule-surface signals match ``tools/upstream-baseline.json``.")
        $lines.Add('')
        $lines.Add('<details>')
        $lines.Add("<summary>Rule-surface signals checked ($($RuleSurfaceRows.Count) up to date)</summary>")
        $lines.Add('')
        $lines.Add((Format-RowsMarkdownTable -Rows $RuleSurfaceRows -IncludeStatus))
        $lines.Add('')
        $lines.Add('</details>')
    }

    $lines.Add('')
    $lines.Add('## Ecosystem Chatter')
    $lines.Add('')
    $lines.Add('<details>')
    $lines.Add("<summary>Ecosystem chatter ($($ecoDrifted.Count) drifted / $($EcosystemRows.Count) checked)</summary>")
    $lines.Add('')
    $lines.Add((Format-RowsMarkdownTable -Rows $ecoSorted -IncludeStatus))
    $lines.Add('')
    $lines.Add('</details>')
    $lines.Add('')
    $lines.Add('## Refresh Checklist')
    $lines.Add('')
    $lines.Add('1. Review any `Il2CppInterop` (`SPT-Additions.md`, generator passes, `HarmonySupport`, `Runtime/Injection`) or `SP-Tushonka/modules` (`PrePatch`/`Reflection`) changes against doctor rules. If `EscapeFromTushonka.GameLibs` bumped, also check `spt-data-diff` against the new EFT build.')
    $lines.Add('2. Refresh the pinned baseline: `pwsh -NoProfile -File tools/refresh-upstream.ps1 -WriteBaseline`.')
    $lines.Add('3. Update `README.md` baseline versions if changed and verify `dotnet build -warnaserror && dotnet test --no-build`.')
    $lines.Add('')
    $lines.Add('_Managed by `.github/workflows/upstream-watch.yml`. Opens only on rule-surface or NuGet package drift, updates in place, and auto-closes once all rule-surface signals match `tools/upstream-baseline.json`._')

    return ($lines -join "`n") + "`n"
}

function Write-Utf8NoBomFile {
    param(
        [Parameter(Mandatory)][string]$Path,
        [Parameter(Mandatory)][string]$Content
    )

    $fullPath = if ([System.IO.Path]::IsPathRooted($Path)) {
        [System.IO.Path]::GetFullPath($Path)
    }
    else {
        [System.IO.Path]::GetFullPath($Path, $PWD.ProviderPath)
    }

    $parent = [System.IO.Path]::GetDirectoryName($fullPath)
    if (-not [string]::IsNullOrWhiteSpace($parent) -and -not (Test-Path -LiteralPath $parent -PathType Container)) {
        [void][System.IO.Directory]::CreateDirectory($parent)
    }

    $utf8NoBom = [System.Text.UTF8Encoding]::new($false)
    [System.IO.File]::WriteAllText($fullPath, $Content, $utf8NoBom)
}

if (-not (Test-Path -LiteralPath $ReportJsonPath -PathType Leaf)) {
    throw "Drift report JSON file not found at '$ReportJsonPath'."
}

if (-not $DryRun) {
    if ([string]::IsNullOrWhiteSpace($Repository) -or $Repository -notmatch '^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$') {
        throw "Repository must be specified in 'owner/name' format (got '$Repository')."
    }
}
elseif (-not [string]::IsNullOrWhiteSpace($Repository) -and $Repository -notmatch '^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$') {
    throw "Repository must be in 'owner/name' format when provided (got '$Repository')."
}

$safeRunUrl = Get-SafeHttpsUrl -Url $RunUrl

$report = Get-Content -LiteralPath $ReportJsonPath -Raw -Encoding UTF8 | ConvertFrom-Json
if ($null -eq $report -or (Get-OptionalPropertyValue -Object $report -PropertyName 'schemaVersion') -ne 1) {
    throw "Unsupported or invalid drift report JSON in '$ReportJsonPath' (expected schemaVersion = 1)."
}

$ruleSurfaceRows = @(Get-OptionalPropertyValue -Object $report -PropertyName 'ruleSurfaceRows')
$ecosystemRows = @(Get-OptionalPropertyValue -Object $report -PropertyName 'ecosystemChatterRows')
if ($ruleSurfaceRows.Count -eq 0 -and $ecosystemRows.Count -eq 0) {
    $allRows = @(Get-OptionalPropertyValue -Object $report -PropertyName 'rows')
    $ruleSurfaceRows = @($allRows | Where-Object { [string]$_.category -eq 'RuleSurface' })
    $ecosystemRows = @($allRows | Where-Object { [string]$_.category -eq 'EcosystemChatter' })
}

$ruleSurfaceDrifted = @($ruleSurfaceRows | Where-Object { [string]$_.status -eq 'DRIFT_DETECTED' }).Count
$ecosystemDrifted = @($ecosystemRows | Where-Object { [string]$_.status -eq 'DRIFT_DETECTED' }).Count

$reportedRuleDrifted = Get-OptionalPropertyValue -Object $report -PropertyName 'ruleSurfaceDrifted'
if ($null -ne $reportedRuleDrifted -and [int]$reportedRuleDrifted -ne $ruleSurfaceDrifted) {
    throw "Drift report mismatch: ruleSurfaceDrifted ($reportedRuleDrifted) does not match drifted ruleSurfaceRows count ($ruleSurfaceDrifted)."
}

$reportedEcoDrifted = Get-OptionalPropertyValue -Object $report -PropertyName 'ecosystemDrifted'
if ($null -ne $reportedEcoDrifted -and [int]$reportedEcoDrifted -ne $ecosystemDrifted) {
    throw "Drift report mismatch: ecosystemDrifted ($reportedEcoDrifted) does not match drifted ecosystemChatterRows count ($ecosystemDrifted)."
}

$totalUpstreamDrifted = $ruleSurfaceDrifted + $ecosystemDrifted
$baselineUtc = Format-IsoUtc (Get-OptionalPropertyValue -Object $report -PropertyName 'baselineCapturedAtUtc')
$generatedUtc = Format-IsoUtc (Get-OptionalPropertyValue -Object $report -PropertyName 'generatedAtUtc')

$existingIssueNumber = $null
if ($DryRun) {
    if ($DryRunExistingIssueNumber -gt 0) {
        $existingIssueNumber = $DryRunExistingIssueNumber
    }
}
else {
    $rawIssues = (& gh issue list --repo $Repository --state open --limit 100 --json number,title,body,url | Out-String).Trim()
    if ($LASTEXITCODE -ne 0) {
        throw "gh issue list failed for '$Repository' (exit $LASTEXITCODE)."
    }

    $openIssues = if ([string]::IsNullOrWhiteSpace($rawIssues)) { @() } else { @($rawIssues | ConvertFrom-Json) }
    $matchingIssues = @(
        $openIssues |
            Where-Object {
                $bodyText = [string](Get-OptionalPropertyValue -Object $_ -PropertyName 'body')
                $bodyText.Contains($script:IssueMarker, [System.StringComparison]::Ordinal)
            } |
            Sort-Object -Property number
    )

    if ($matchingIssues.Count -gt 1) {
        $nums = ($matchingIssues | ForEach-Object { "#$($_.number)" }) -join ', '
        Write-Output "::warning::Found $($matchingIssues.Count) open upstream-watch issues ($nums); operating on oldest #$($matchingIssues[0].number)."
    }
    if ($matchingIssues.Count -gt 0) {
        $existingIssueNumber = [int]$matchingIssues[0].number
    }
}

$action = 'noop'
$title = $null
$body = $null
$closeComment = $null

if ($ruleSurfaceDrifted -gt 0) {
    $title = Build-IssueTitle -RuleSurfaceDrifted $ruleSurfaceDrifted -EcosystemDrifted $ecosystemDrifted
    $body = Build-IssueBody `
        -BaselineCapturedAtUtc $baselineUtc `
        -GeneratedAtUtc $generatedUtc `
        -RuleSurfaceRows $ruleSurfaceRows `
        -EcosystemRows $ecosystemRows `
        -SafeRunUrl $safeRunUrl

    if ($null -eq $existingIssueNumber) {
        $action = 'create'
    }
    else {
        $action = 'update'
    }
}
elseif ($null -ne $existingIssueNumber) {
    $action = 'close'
    $runSuffix = if (-not [string]::IsNullOrWhiteSpace($safeRunUrl)) { " ([Workflow run]($safeRunUrl))" } else { '' }
    $closeComment = "All tracked rule-surface upstream SPT 5.0 signals now match ``tools/upstream-baseline.json`` (checked ``$generatedUtc``).$runSuffix Auto-closing."
}

if ($DryRun) {
    $issueRef = if ($null -ne $existingIssueNumber) { "#$existingIssueNumber" } else { 'none' }
    Write-Host "DRY-RUN: action=$action, issue=$issueRef, ruleSurfaceDrifted=$ruleSurfaceDrifted, ecosystemDrifted=$ecosystemDrifted"
    if (-not [string]::IsNullOrWhiteSpace($title)) {
        Write-Host "DRY-RUN Title: $title"
    }
    if (-not [string]::IsNullOrWhiteSpace($body)) {
        if (-not [string]::IsNullOrWhiteSpace($DryRunOutputPath)) {
            Write-Utf8NoBomFile -Path $DryRunOutputPath -Content $body
        }
        Write-Host '--- DRY-RUN BODY START ---'
        Write-Host $body.TrimEnd()
        Write-Host '--- DRY-RUN BODY END ---'
    }
    elseif (-not [string]::IsNullOrWhiteSpace($closeComment)) {
        if (-not [string]::IsNullOrWhiteSpace($DryRunOutputPath)) {
            Write-Utf8NoBomFile -Path $DryRunOutputPath -Content ($closeComment + "`n")
        }
        Write-Host "DRY-RUN Close Comment: $closeComment"
    }

    Write-Host "Upstream issue sync: action=$action, ruleSurfaceDrifted=$ruleSurfaceDrifted, ecosystemDrifted=$ecosystemDrifted, issue=$issueRef, dryRun=True"
    exit 0
}

$targetIssueRef = if ($null -ne $existingIssueNumber) { "#$existingIssueNumber" } else { 'none' }

switch ($action) {
    'create' {
        $tempPath = Join-Path ([System.IO.Path]::GetTempPath()) "upstream_watch_issue_$([guid]::NewGuid().ToString('N')).md"
        try {
            Write-Utf8NoBomFile -Path $tempPath -Content $body
            $createdUrl = (& gh issue create --repo $Repository --title $title --body-file $tempPath | Out-String).Trim()
            if ($LASTEXITCODE -ne 0) {
                throw "gh issue create failed for '$Repository' (exit $LASTEXITCODE)."
            }
            if ($createdUrl -match '/issues/(\d+)$') {
                $targetIssueRef = "#$($Matches[1])"
            }
            Write-Host "Created upstream tracking issue: $createdUrl"
        }
        finally {
            if (Test-Path -LiteralPath $tempPath) {
                Remove-Item -LiteralPath $tempPath -Force
            }
        }
    }
    'update' {
        $tempPath = Join-Path ([System.IO.Path]::GetTempPath()) "upstream_watch_issue_$([guid]::NewGuid().ToString('N')).md"
        try {
            Write-Utf8NoBomFile -Path $tempPath -Content $body
            & gh issue edit $existingIssueNumber --repo $Repository --title $title --body-file $tempPath | Out-Host
            if ($LASTEXITCODE -ne 0) {
                throw "gh issue edit #$existingIssueNumber failed for '$Repository' (exit $LASTEXITCODE)."
            }
            Write-Host "Updated upstream tracking issue #$existingIssueNumber."
        }
        finally {
            if (Test-Path -LiteralPath $tempPath) {
                Remove-Item -LiteralPath $tempPath -Force
            }
        }
    }
    'close' {
        & gh issue close $existingIssueNumber --repo $Repository --reason completed --comment $closeComment | Out-Host
        if ($LASTEXITCODE -ne 0) {
            throw "gh issue close #$existingIssueNumber failed for '$Repository' (exit $LASTEXITCODE)."
        }
        Write-Host "Closed resolved upstream tracking issue #$existingIssueNumber."
    }
    'noop' {
        Write-Host 'No upstream drift detected and no open tracking issue to close.'
    }
}

Write-Host "Upstream issue sync: action=$action, ruleSurfaceDrifted=$ruleSurfaceDrifted, ecosystemDrifted=$ecosystemDrifted, issue=$targetIssueRef, dryRun=False"
exit 0
