#Requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidatePattern('^v\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$')]
    [string]$Tag,

    [Parameter(Mandatory)]
    [string]$ArtifactsDir,

    [Parameter(Mandatory)]
    [ValidatePattern('^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$')]
    [string]$Repository,

    [string]$VtApiKey = $env:VT_API_KEY,

    [ValidateRange(0, 120)]
    [int]$MinRequestIntervalSeconds = 16,

    [ValidateRange(0, 5)]
    [int]$MaxRetries = 3
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.ZipFile

if (-not (Test-Path -LiteralPath $ArtifactsDir -PathType Container)) {
    throw "Artifacts directory does not exist: '$ArtifactsDir'."
}

$assets = @(
    Get-ChildItem -LiteralPath $ArtifactsDir -File |
        Where-Object { $_.Extension -in @('.zip', '.nupkg') } |
        Sort-Object Name
)

if ($assets.Count -eq 0) {
    throw "Zero compiled release archives (.zip / .nupkg) found in '$ArtifactsDir'."
}

function Expand-ReleaseExecutableToTemp {
    param(
        [Parameter(Mandatory)][System.IO.FileInfo]$ZipAsset,
        [Parameter(Mandatory)][string]$TempRoot
    )

    $destDir = Join-Path $TempRoot ([guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $destDir -Force | Out-Null
    $resolvedDestDir = [System.IO.Path]::GetFullPath($destDir)
    if (-not $resolvedDestDir.EndsWith([System.IO.Path]::DirectorySeparatorChar)) {
        $resolvedDestDir += [System.IO.Path]::DirectorySeparatorChar
    }
    $pathComparison = if ($IsWindows) { [System.StringComparison]::OrdinalIgnoreCase } else { [System.StringComparison]::Ordinal }

    $zip = [System.IO.Compression.ZipFile]::OpenRead($ZipAsset.FullName)
    try {
        $matchedEntry = $null
        foreach ($entry in $zip.Entries) {
            $rawName = $entry.FullName
            if ([string]::IsNullOrWhiteSpace($rawName) -or
                $rawName.StartsWith('/') -or
                $rawName.StartsWith('\') -or
                $rawName.Contains(':') -or
                (($rawName -split '[\\/]') -contains '..')) {
                throw "Refusing unsafe or traversal zip entry '$rawName' inside '$($ZipAsset.Name)'."
            }

            if ($rawName -ceq 'spt-il2cpp-doctor.exe') {
                if ($null -ne $matchedEntry) {
                    throw "Duplicate 'spt-il2cpp-doctor.exe' entries found inside '$($ZipAsset.Name)'."
                }
                $matchedEntry = $entry
            }
            elseif ([System.IO.Path]::GetFileName(($rawName -replace '\\', '/')) -ieq 'spt-il2cpp-doctor.exe') {
                throw "Expected exact root entry 'spt-il2cpp-doctor.exe' inside '$($ZipAsset.Name)', found '$rawName'."
            }
        }

        if ($null -eq $matchedEntry) {
            throw "Expected exact root entry 'spt-il2cpp-doctor.exe' inside '$($ZipAsset.Name)'."
        }

        if ($matchedEntry.Length -le 0 -or $matchedEntry.Length -gt 512MB) {
            throw "Refusing unexpected uncompressed size ($($matchedEntry.Length) bytes) for 'spt-il2cpp-doctor.exe' inside '$($ZipAsset.Name)'."
        }

        $destExePath = [System.IO.Path]::GetFullPath((Join-Path $resolvedDestDir 'spt-il2cpp-doctor.exe'))
        if (-not $destExePath.StartsWith($resolvedDestDir, $pathComparison)) {
            throw "Resolved extraction path escaped isolated temp directory for '$($ZipAsset.Name)'."
        }

        [System.IO.Compression.ZipFileExtensions]::ExtractToFile($matchedEntry, $destExePath, $false)
        return (Get-Item -LiteralPath $destExePath)
    }
    finally {
        $zip.Dispose()
    }
}

$script:lastVtRequestUtc = $null

function Wait-VtRateLimit {
    if ($MinRequestIntervalSeconds -le 0 -or $null -eq $script:lastVtRequestUtc) {
        return
    }

    $elapsed = ([DateTimeOffset]::UtcNow - $script:lastVtRequestUtc).TotalSeconds
    $remaining = [double]$MinRequestIntervalSeconds - $elapsed
    if ($remaining -gt 0.05) {
        Start-Sleep -Milliseconds ([int][math]::Ceiling($remaining * 1000))
    }
}

function Get-VtRetryDelaySeconds {
    param(
        [Parameter(Mandatory)][System.Net.Http.HttpResponseMessage]$Response,
        [Parameter(Mandatory)][int]$Attempt
    )

    if ($null -ne $Response.Headers.RetryAfter) {
        if ($Response.Headers.RetryAfter.Delta.HasValue) {
            $deltaSec = [int][math]::Ceiling($Response.Headers.RetryAfter.Delta.Value.TotalSeconds)
            if ($deltaSec -gt 0) {
                return [math]::Min($deltaSec, 120)
            }
        }
        elseif ($Response.Headers.RetryAfter.Date.HasValue) {
            $deltaSec = [int][math]::Ceiling(($Response.Headers.RetryAfter.Date.Value - [DateTimeOffset]::UtcNow).TotalSeconds)
            if ($deltaSec -gt 0) {
                return [math]::Min($deltaSec, 120)
            }
        }
    }

    if ([int]$Response.StatusCode -eq 429) {
        return [math]::Min(65 * $Attempt, 180)
    }

    return [math]::Min(15 * $Attempt, 60)
}

function Invoke-VtRequestWithRetry {
    param(
        [Parameter(Mandatory)][scriptblock]$SendOnce,
        [Parameter(Mandatory)][string]$OperationLabel
    )

    for ($attempt = 1; $attempt -le ($MaxRetries + 1); $attempt++) {
        Wait-VtRateLimit
        $script:lastVtRequestUtc = [DateTimeOffset]::UtcNow
        $response = & $SendOnce
        $statusCode = [int]$response.StatusCode

        $isRetryable = ($statusCode -eq 429) -or ($statusCode -ge 500 -and $statusCode -le 599)
        if (-not $isRetryable -or $attempt -gt $MaxRetries) {
            return $response
        }

        $delaySec = Get-VtRetryDelaySeconds -Response $response -Attempt $attempt
        $reason = $response.ReasonPhrase
        $response.Dispose()
        Write-Host "VirusTotal $OperationLabel returned HTTP $statusCode ($reason); waiting ${delaySec}s before retry $attempt/$MaxRetries..."
        Start-Sleep -Seconds $delaySec
    }

    throw "VirusTotal $OperationLabel exhausted retries."
}

function Get-SafeVtErrorDetail {
    param(
        [Parameter(Mandatory)][System.Net.Http.HttpResponseMessage]$Response,
        [Parameter(Mandatory)][string]$SecretToScrub
    )

    try {
        $raw = $Response.Content.ReadAsStringAsync().GetAwaiter().GetResult()
        if ([string]::IsNullOrWhiteSpace($raw)) {
            return ''
        }
        $compact = ($raw -replace '\s+', ' ').Trim()
        if (-not [string]::IsNullOrEmpty($SecretToScrub)) {
            $compact = $compact.Replace($SecretToScrub, '[REDACTED]')
        }
        if ($compact.Length -gt 400) {
            $compact = $compact.Substring(0, 400) + '...'
        }
        return " Body: $compact"
    }
    catch {
        return ''
    }
}

$extractTempRoot = Join-Path ([System.IO.Path]::GetTempPath()) "spt_doctor_vt_extract_$([guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory -Path $extractTempRoot -Force | Out-Null

$rows = [System.Collections.Generic.List[pscustomobject]]::new()
$hasVtLinks = -not [string]::IsNullOrWhiteSpace($VtApiKey)
$version = $Tag.Substring(1)
$primaryZipName = "spt-il2cpp-doctor-$version-win-x64.zip"

try {
    $scanTargets = [System.Collections.Generic.List[pscustomobject]]::new()
    foreach ($asset in $assets) {
        $scanTargets.Add([pscustomobject]@{
            UploadName   = $asset.Name
            DisplayLabel = "``$($asset.Name)``"
            FullName     = $asset.FullName
            Length       = $asset.Length
        })

        if ($asset.Extension -ieq '.zip') {
            $primaryZipName = $asset.Name
            $extractedExe = Expand-ReleaseExecutableToTemp -ZipAsset $asset -TempRoot $extractTempRoot
            $scanTargets.Add([pscustomobject]@{
                UploadName   = 'spt-il2cpp-doctor.exe'
                DisplayLabel = "``spt-il2cpp-doctor.exe`` (inside ``$($asset.Name)``)"
                FullName     = $extractedExe.FullName
                Length       = $extractedExe.Length
            })
        }
    }

    if (-not $hasVtLinks) {
        Write-Output "::warning::VT_API_KEY secret is not configured; skipping automated VirusTotal upload for $($scanTargets.Count) target(s) and rendering SHA-256 + SLSA provenance block."
        Write-Output "VirusTotal batch summary: processed=0, skipped=$($scanTargets.Count), failed=0."

        foreach ($target in $scanTargets) {
            $sha256 = (Get-FileHash -LiteralPath $target.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
            $rows.Add([pscustomobject]@{
                DisplayLabel = $target.DisplayLabel
                Sha256       = $sha256
                Url          = $null
            })
        }
    }
    else {
        $trimmedKey = $VtApiKey.Trim()
        $directUploadLimitBytes = 32MB
        $vtBaseUri = 'https://www.virustotal.com/api/v3'

        $handler = [System.Net.Http.SocketsHttpHandler]::new()
        $handler.AllowAutoRedirect = $false
        $client = [System.Net.Http.HttpClient]::new($handler)
        $client.Timeout = [TimeSpan]::FromMinutes(5)
        $client.DefaultRequestHeaders.Add('x-apikey', $trimmedKey)
        $client.DefaultRequestHeaders.Add('Accept', 'application/json')

        $processedCount = 0
        $skippedCount = 0
        $failedCount = 0

        try {
            foreach ($target in $scanTargets) {
                $sha256 = (Get-FileHash -LiteralPath $target.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
                $guiUrl = "https://www.virustotal.com/gui/file/$sha256"

                try {
                    $lookupResponse = Invoke-VtRequestWithRetry -OperationLabel "lookup '$($target.UploadName)'" -SendOnce {
                        $client.GetAsync("$vtBaseUri/files/$sha256").GetAwaiter().GetResult()
                    }
                    try {
                        if ($lookupResponse.StatusCode -eq [System.Net.HttpStatusCode]::OK) {
                            Write-Host "Already indexed on VirusTotal: $($target.UploadName) ($sha256)"
                            $skippedCount++
                            $rows.Add([pscustomobject]@{
                                DisplayLabel = $target.DisplayLabel
                                Sha256       = $sha256
                                Url          = $guiUrl
                            })
                            continue
                        }

                        if ($lookupResponse.StatusCode -ne [System.Net.HttpStatusCode]::NotFound) {
                            $detail = Get-SafeVtErrorDetail -Response $lookupResponse -SecretToScrub $trimmedKey
                            throw "VirusTotal lookup for '$($target.UploadName)' returned HTTP $([int]$lookupResponse.StatusCode) ($($lookupResponse.ReasonPhrase)).$detail"
                        }
                    }
                    finally {
                        $lookupResponse.Dispose()
                    }

                    $uploadUrl = "$vtBaseUri/files"
                    if ($target.Length -gt $directUploadLimitBytes) {
                        $urlResponse = Invoke-VtRequestWithRetry -OperationLabel "upload_url '$($target.UploadName)'" -SendOnce {
                            $client.GetAsync("$vtBaseUri/files/upload_url").GetAwaiter().GetResult()
                        }
                        try {
                            if (-not $urlResponse.IsSuccessStatusCode) {
                                $detail = Get-SafeVtErrorDetail -Response $urlResponse -SecretToScrub $trimmedKey
                                throw "VirusTotal large-file upload_url request failed for '$($target.UploadName)' with HTTP $([int]$urlResponse.StatusCode).$detail"
                            }
                            $urlPayload = $urlResponse.Content.ReadAsStringAsync().GetAwaiter().GetResult() | ConvertFrom-Json
                            $candidateUrl = [string]$urlPayload.data
                        }
                        finally {
                            $urlResponse.Dispose()
                        }

                        $parsedUri = $null
                        if (-not [Uri]::TryCreate($candidateUrl, [UriKind]::Absolute, [ref]$parsedUri) -or
                            $parsedUri.Scheme -notin @('https', 'http') -or
                            ($parsedUri.Host -ne 'www.virustotal.com' -and -not $parsedUri.Host.EndsWith('.virustotal.com', [StringComparison]::OrdinalIgnoreCase))) {
                            throw "Refusing unexpected VirusTotal upload_url host for '$($target.UploadName)'."
                        }
                        if ($parsedUri.Scheme -eq 'http') {
                            $builder = [UriBuilder]::new($parsedUri)
                            $builder.Scheme = 'https'
                            $builder.Port = -1
                            $uploadUrl = $builder.Uri.AbsoluteUri
                        }
                        else {
                            $uploadUrl = $parsedUri.AbsoluteUri
                        }
                    }

                    Write-Host "Uploading $($target.UploadName) ($([math]::Round($target.Length / 1MB, 2)) MB) to VirusTotal..."
                    $postResponse = Invoke-VtRequestWithRetry -OperationLabel "upload '$($target.UploadName)'" -SendOnce {
                        $boundary = "----SptDoctorVt$([guid]::NewGuid().ToString('N'))"
                        $safeFileName = $target.UploadName -replace '["\r\n\\]', '_'
                        $fileStream = [System.IO.File]::OpenRead($target.FullName)
                        $multipart = [System.Net.Http.MultipartFormDataContent]::new($boundary)
                        try {
                            # Unquoted boundary + quoted Content-Disposition + buffered Content-Length for App Engine /_ah/upload compatibility
                            [void]$multipart.Headers.Remove('Content-Type')
                            [void]$multipart.Headers.TryAddWithoutValidation('Content-Type', "multipart/form-data; boundary=$boundary")

                            $streamContent = [System.Net.Http.StreamContent]::new($fileStream)
                            $streamContent.Headers.ContentType = [System.Net.Http.Headers.MediaTypeHeaderValue]::new('application/octet-stream')
                            [void]$streamContent.Headers.TryAddWithoutValidation('Content-Disposition', "form-data; name=`"file`"; filename=`"$safeFileName`"")
                            $multipart.Add($streamContent)
                            [void]$multipart.LoadIntoBufferAsync().GetAwaiter().GetResult()

                            $client.PostAsync($uploadUrl, $multipart).GetAwaiter().GetResult()
                        }
                        finally {
                            $multipart.Dispose()
                            $fileStream.Dispose()
                        }
                    }
                    try {
                        if (-not $postResponse.IsSuccessStatusCode) {
                            $detail = Get-SafeVtErrorDetail -Response $postResponse -SecretToScrub $trimmedKey
                            throw "VirusTotal upload for '$($target.UploadName)' returned HTTP $([int]$postResponse.StatusCode) ($($postResponse.ReasonPhrase)).$detail"
                        }
                    }
                    finally {
                        $postResponse.Dispose()
                    }

                    $processedCount++
                    $rows.Add([pscustomobject]@{
                        DisplayLabel = $target.DisplayLabel
                        Sha256       = $sha256
                        Url          = $guiUrl
                    })
                }
                catch {
                    $failedCount++
                    Write-Error "Failed processing '$($target.UploadName)' (sha256=$sha256): $($_.Exception.Message)" -ErrorAction Continue
                }
            }
        }
        finally {
            $client.Dispose()
            $handler.Dispose()
        }

        Write-Host "VirusTotal batch summary: processed=$processedCount, skipped=$skippedCount, failed=$failedCount."

        if ($failedCount -gt 0) {
            throw "VirusTotal submission failed for $failedCount of $($scanTargets.Count) release target(s)."
        }
    }
}
finally {
    if (Test-Path -LiteralPath $extractTempRoot) {
        Remove-Item -LiteralPath $extractTempRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}

$startMarker = '<!-- virustotal-verification:start -->'
$endMarker = '<!-- virustotal-verification:end -->'

$sectionLines = [System.Collections.Generic.List[string]]::new()
$sectionLines.Add($startMarker)
$sectionLines.Add('### Build Provenance, VirusTotal & SHA-256 Verification')
$sectionLines.Add('')
if ($hasVtLinks) {
    $sectionLines.Add('| Asset | SHA-256 | VirusTotal |')
    $sectionLines.Add('| :--- | :--- | :--- |')
    foreach ($row in $rows) {
        $sectionLines.Add("| $($row.DisplayLabel) | ``$($row.Sha256)`` | [VirusTotal Report]($($row.Url)) |")
    }
}
else {
    $sectionLines.Add('| Asset | SHA-256 |')
    $sectionLines.Add('| :--- | :--- |')
    foreach ($row in $rows) {
        $sectionLines.Add("| $($row.DisplayLabel) | ``$($row.Sha256)`` |")
    }
}
$sectionLines.Add('')
$sectionLines.Add('**Verify GitHub SLSA Build Provenance** ([GitHub CLI](https://cli.github.com/)):')
$sectionLines.Add('```powershell')
$sectionLines.Add("gh attestation verify $primaryZipName --repo $Repository")
$sectionLines.Add("gh attestation verify spt-il2cpp-doctor.exe --repo $Repository")
$sectionLines.Add('```')
$sectionLines.Add('')
$sectionLines.Add("**Windows SmartScreen / Mark-of-the-Web:** Unsigned open-source ``.NET`` single-file executables downloaded in a browser may trigger a SmartScreen prompt. Every release binary is built reproducibly on GitHub-hosted runners (``-p:ContinuousIntegrationBuild=true``) with cryptographic SLSA provenance above; clear Mark-of-the-Web before extracting with ``Unblock-File .\$primaryZipName`` (or install via ``dotnet tool install --global SptIl2CppDoctor.Cli --version $version``).")
$sectionLines.Add($endMarker)
$vtBlock = ($sectionLines -join "`n")

$existingBody = ((& gh release view $Tag --repo $Repository --json body --jq '.body' | Out-String) -replace "`r`n", "`n").TrimEnd()
if ($LASTEXITCODE -ne 0) {
    throw "gh release view failed for tag '$Tag' on '$Repository' (exit $LASTEXITCODE)."
}

$pattern = "(?s)$([regex]::Escape($startMarker)).*?$([regex]::Escape($endMarker))"
if ($existingBody -match $pattern) {
    $updatedBody = [regex]::Replace($existingBody, $pattern, { param($_) $vtBlock })
}
elseif ([string]::IsNullOrWhiteSpace($existingBody)) {
    $updatedBody = "$vtBlock`n"
}
else {
    $updatedBody = "$existingBody`n`n$vtBlock`n"
}

$notesTempPath = Join-Path ([System.IO.Path]::GetTempPath()) "vt_release_notes_$([guid]::NewGuid().ToString('N')).md"
try {
    $utf8NoBom = [System.Text.UTF8Encoding]::new($false)
    [System.IO.File]::WriteAllText($notesTempPath, $updatedBody, $utf8NoBom)

    & gh release edit $Tag --repo $Repository --notes-file $notesTempPath
    if ($LASTEXITCODE -ne 0) {
        throw "gh release edit failed for tag '$Tag' on '$Repository' (exit $LASTEXITCODE)."
    }
}
finally {
    if (Test-Path -LiteralPath $notesTempPath) {
        Remove-Item -LiteralPath $notesTempPath -Force
    }
}
