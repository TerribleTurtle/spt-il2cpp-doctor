#Requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter()]
    [switch]$CheckOnly,

    [Parameter()]
    [switch]$Update,

    [Parameter()]
    [switch]$RunScorecard,

    [Parameter()]
    [switch]$WriteBaseline,

    [Parameter()]
    [Alias('SptDir')]
    [string]$Spt5Dir,

    [Parameter()]
    [string]$Spt4Dir,

    [Parameter()]
    [string]$CorpusDir,

    [Parameter()]
    [string]$Il2CppInteropDir,

    [Parameter()]
    [string]$BaselinePath = (Join-Path $PSScriptRoot "upstream-baseline.json"),

    [Parameter()]
    [string]$OutputJsonPath,

    [Parameter()]
    [string]$OutputMarkdownPath,

    [Parameter()]
    [int]$TimeoutSec = 20
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

. (Join-Path $PSScriptRoot "Common-PathGuards.ps1")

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

function Format-ShortSha {
    param([string]$Sha)

    if ([string]::IsNullOrWhiteSpace($Sha)) {
        return "<none>"
    }

    $trimmed = $Sha.Trim()
    if ($trimmed.Length -gt 10) {
        return $trimmed.Substring(0, 10)
    }

    return $trimmed
}

function Format-IsoUtc {
    param([object]$DateValue)

    if ($null -eq $DateValue) {
        return ""
    }

    if ($DateValue -is [DateTime]) {
        return $DateValue.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ")
    }

    if ($DateValue -is [DateTimeOffset]) {
        return $DateValue.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ")
    }

    $text = [string]$DateValue
    $parsed = [DateTimeOffset]::MinValue
    if ([DateTimeOffset]::TryParse($text, [System.Globalization.CultureInfo]::InvariantCulture, [System.Globalization.DateTimeStyles]::AssumeUniversal, [ref]$parsed)) {
        return $parsed.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ")
    }

    return $text
}

function Test-ShaPrefixMatch {
    param(
        [string]$ShaA,
        [string]$ShaB
    )

    if ([string]::IsNullOrWhiteSpace($ShaA) -or [string]::IsNullOrWhiteSpace($ShaB)) {
        return $false
    }

    $a = $ShaA.Trim().ToLowerInvariant()
    $b = $ShaB.Trim().ToLowerInvariant()
    $minLen = [Math]::Min($a.Length, $b.Length)
    if ($minLen -lt 7) {
        return $false
    }

    return $a.Substring(0, $minLen) -eq $b.Substring(0, $minLen)
}

function Resolve-OptionalExistingDir {
    param(
        [string]$ExplicitDir,
        [string[]]$EnvVarNames,
        [string]$Label
    )

    $candidate = if (-not [string]::IsNullOrWhiteSpace($ExplicitDir)) {
        $ExplicitDir
    }
    else {
        $found = $null
        foreach ($envName in $EnvVarNames) {
            $val = [Environment]::GetEnvironmentVariable($envName)
            if (-not [string]::IsNullOrWhiteSpace($val)) {
                $found = $val
                break
            }
        }
        $found
    }

    if ([string]::IsNullOrWhiteSpace($candidate)) {
        return $null
    }

    $fullPath = Resolve-FullPathFromPwd -RawPath $candidate
    if (-not (Test-Path -LiteralPath $fullPath -PathType Container)) {
        throw "$Label directory not found at '$fullPath'."
    }

    return $fullPath
}

function Invoke-JsonApi {
    param(
        [Parameter(Mandatory)]
        [string]$Uri,

        [Parameter()]
        [ValidateSet("NuGet", "GitHub")]
        [string]$Kind = "NuGet",

        [Parameter()]
        [int]$RequestTimeoutSec = 20
    )

    $parsedUri = $null
    if (-not [System.Uri]::TryCreate($Uri, [System.UriKind]::Absolute, [ref]$parsedUri)) {
        throw "Invalid $Kind API URL '$Uri'."
    }
    if (-not $parsedUri.Scheme.Equals("https", [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "Refusing non-HTTPS $Kind API URL '$Uri'."
    }

    $headers = @{
        "User-Agent" = "spt-il2cpp-doctor-upstream-check/1.0"
    }

    if ($Kind -eq "GitHub") {
        $headers["Accept"] = "application/vnd.github+json"
        $headers["X-GitHub-Api-Version"] = "2022-11-28"
        if ($parsedUri.Host.Equals("api.github.com", [System.StringComparison]::OrdinalIgnoreCase)) {
            $token = if (-not [string]::IsNullOrWhiteSpace($env:GITHUB_TOKEN)) {
                $env:GITHUB_TOKEN
            }
            elseif (-not [string]::IsNullOrWhiteSpace($env:GH_TOKEN)) {
                $env:GH_TOKEN
            }
            else {
                $null
            }
            if (-not [string]::IsNullOrWhiteSpace($token)) {
                $headers["Authorization"] = "Bearer $token"
            }
        }
    }
    else {
        $headers["Accept"] = "application/json"
    }

    try {
        return Invoke-RestMethod -Uri $Uri -Headers $headers -TimeoutSec $RequestTimeoutSec -Method Get
    }
    catch {
        $statusCode = $null
        $rateLimitHint = ""
        $resp = Get-OptionalPropertyValue -Object $_.Exception -PropertyName "Response"
        if ($null -ne $resp) {
            $codeProp = Get-OptionalPropertyValue -Object $resp -PropertyName "StatusCode"
            if ($null -ne $codeProp) {
                $statusCode = [int]$codeProp
            }

            $respHeaders = Get-OptionalPropertyValue -Object $resp -PropertyName "Headers"
            if ($Kind -eq "GitHub" -and $null -ne $respHeaders -and ($statusCode -eq 403 -or $statusCode -eq 429)) {
                $remaining = $null
                $reset = $null
                try {
                    if ($respHeaders.Contains("X-RateLimit-Remaining")) {
                        $remaining = ($respHeaders.GetValues("X-RateLimit-Remaining") | Select-Object -First 1)
                    }
                    if ($respHeaders.Contains("X-RateLimit-Reset")) {
                        $reset = ($respHeaders.GetValues("X-RateLimit-Reset") | Select-Object -First 1)
                    }
                }
                catch {
                    # Ignore header inspection differences across HTTP client implementations.
                }

                if ($remaining -eq "0") {
                    $resetText = ""
                    $unixSec = [long]0
                    if ($null -ne $reset -and [long]::TryParse([string]$reset, [ref]$unixSec)) {
                        $resetText = " (resets at $([DateTimeOffset]::FromUnixTimeSeconds($unixSec).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')))"
                    }
                    $rateLimitHint = " GitHub API rate limit exhausted$resetText; set `$env:GITHUB_TOKEN to increase limits."
                }
            }
        }

        $statusLabel = if ($null -ne $statusCode) { "HTTP $statusCode" } else { "network/request error" }
        throw "$Kind API request failed ($statusLabel) for '$Uri': $($_.Exception.Message)$rateLimitHint"
    }
}

function Parse-NuGetVersion {
    param([Parameter(Mandatory)][string]$VersionString)

    $cleaned = ($VersionString.Trim() -split '\+', 2)[0]
    $dashIdx = $cleaned.IndexOf('-')
    $mainPart = if ($dashIdx -ge 0) { $cleaned.Substring(0, $dashIdx) } else { $cleaned }
    $prePart = if ($dashIdx -ge 0) { $cleaned.Substring($dashIdx + 1) } else { $null }

    $rawNums = $mainPart -split '\.'
    $nums = [System.Collections.Generic.List[System.Numerics.BigInteger]]::new()
    foreach ($token in $rawNums) {
        $val = [System.Numerics.BigInteger]::Zero
        if (-not [System.Numerics.BigInteger]::TryParse($token, [ref]$val)) {
            throw "Invalid numeric component '$token' in NuGet version '$VersionString'."
        }
        $nums.Add($val)
    }
    while ($nums.Count -lt 4) {
        $nums.Add([System.Numerics.BigInteger]::Zero)
    }

    $preTokens = [System.Collections.Generic.List[string]]::new()
    if (-not [string]::IsNullOrWhiteSpace($prePart)) {
        foreach ($pt in ($prePart -split '\.')) {
            $preTokens.Add($pt)
        }
    }

    return [pscustomobject]@{
        Raw       = $VersionString
        MainNums  = $nums.ToArray()
        PreTokens = $preTokens.ToArray()
    }
}

function Compare-NuGetVersion {
    param(
        [Parameter(Mandatory)][string]$Left,
        [Parameter(Mandatory)][string]$Right
    )

    $a = Parse-NuGetVersion -VersionString $Left
    $b = Parse-NuGetVersion -VersionString $Right

    $maxMain = [Math]::Max($a.MainNums.Length, $b.MainNums.Length)
    for ($i = 0; $i -lt $maxMain; $i++) {
        $va = if ($i -lt $a.MainNums.Length) { $a.MainNums[$i] } else { [System.Numerics.BigInteger]::Zero }
        $vb = if ($i -lt $b.MainNums.Length) { $b.MainNums[$i] } else { [System.Numerics.BigInteger]::Zero }
        $cmp = $va.CompareTo($vb)
        if ($cmp -ne 0) {
            return $cmp
        }
    }

    $aLen = if ($null -eq $a.PreTokens) { 0 } else { $a.PreTokens.Length }
    $bLen = if ($null -eq $b.PreTokens) { 0 } else { $b.PreTokens.Length }
    $aHasPre = $aLen -gt 0
    $bHasPre = $bLen -gt 0
    if (-not $aHasPre -and -not $bHasPre) { return 0 }
    if (-not $aHasPre -and $bHasPre) { return 1 }
    if ($aHasPre -and -not $bHasPre) { return -1 }

    $minPre = [Math]::Min($aLen, $bLen)
    for ($i = 0; $i -lt $minPre; $i++) {
        $ta = $a.PreTokens[$i]
        $tb = $b.PreTokens[$i]
        $na = [System.Numerics.BigInteger]::Zero
        $nb = [System.Numerics.BigInteger]::Zero
        $aIsNum = $ta -match '^\d+$' -and [System.Numerics.BigInteger]::TryParse($ta, [ref]$na)
        $bIsNum = $tb -match '^\d+$' -and [System.Numerics.BigInteger]::TryParse($tb, [ref]$nb)

        if ($aIsNum -and $bIsNum) {
            $cmp = $na.CompareTo($nb)
            if ($cmp -ne 0) { return $cmp }
        }
        elseif ($aIsNum -and -not $bIsNum) {
            return -1
        }
        elseif (-not $aIsNum -and $bIsNum) {
            return 1
        }
        else {
            $cmp = [string]::Compare($ta, $tb, [System.StringComparison]::OrdinalIgnoreCase)
            if ($cmp -ne 0) { return $cmp }
        }
    }

    return $aLen.CompareTo($bLen)
}

function Select-LatestNuGetVersion {
    param(
        [Parameter(Mandatory)][string[]]$Versions,
        [string]$FilterRegex,
        [Parameter(Mandatory)][string]$PackageId
    )

    $candidates = @($Versions | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
    if (-not [string]::IsNullOrWhiteSpace($FilterRegex)) {
        $candidates = @($candidates | Where-Object { $_ -match $FilterRegex })
    }

    if ($candidates.Count -eq 0) {
        throw "No NuGet versions found for '$PackageId' matching filter '$FilterRegex'."
    }

    $best = $candidates[0]
    for ($i = 1; $i -lt $candidates.Count; $i++) {
        if ((Compare-NuGetVersion -Left $candidates[$i] -Right $best) -gt 0) {
            $best = $candidates[$i]
        }
    }

    return $best
}

function Get-NuGetPackageBaseUrl {
    param(
        [Parameter(Mandatory)][string]$ServiceIndexUrl,
        [int]$RequestTimeoutSec = 20
    )

    $index = Invoke-JsonApi -Uri $ServiceIndexUrl -Kind "NuGet" -RequestTimeoutSec $RequestTimeoutSec
    $resources = @(Get-OptionalPropertyValue -Object $index -PropertyName "resources")
    if ($resources.Count -eq 0) {
        throw "NuGet service index '$ServiceIndexUrl' returned zero resources."
    }

    foreach ($res in $resources) {
        $typeVal = Get-OptionalPropertyValue -Object $res -PropertyName "@type"
        $types = @($typeVal | ForEach-Object { [string]$_ })
        $isPackageBase = @($types | Where-Object { $_ -like "PackageBaseAddress*" }).Count -gt 0
        if ($isPackageBase) {
            $idUrl = [string](Get-OptionalPropertyValue -Object $res -PropertyName "@id")
            if (-not [string]::IsNullOrWhiteSpace($idUrl)) {
                if (-not $idUrl.EndsWith("/")) {
                    $idUrl += "/"
                }
                return $idUrl
            }
        }
    }

    throw "NuGet service index '$ServiceIndexUrl' does not advertise a PackageBaseAddress resource."
}

function Get-NuGetPackageCommitSha {
    param(
        [Parameter(Mandatory)][string]$PackageBaseUrl,
        [Parameter(Mandatory)][string]$PackageId,
        [Parameter(Mandatory)][string]$Version,
        [int]$RequestTimeoutSec = 20
    )

    $lowerId = $PackageId.Trim().ToLowerInvariant()
    $lowerVer = (($Version.Trim() -split '\+', 2)[0]).ToLowerInvariant()
    $nuspecUri = "${PackageBaseUrl}${lowerId}/${lowerVer}/${lowerId}.nuspec"

    $parsedUri = $null
    if (-not [System.Uri]::TryCreate($nuspecUri, [System.UriKind]::Absolute, [ref]$parsedUri)) {
        throw "Invalid NuGet nuspec URL '$nuspecUri'."
    }
    if (-not $parsedUri.Scheme.Equals("https", [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "Refusing non-HTTPS NuGet nuspec URL '$nuspecUri'."
    }

    $headers = @{
        "User-Agent" = "spt-il2cpp-doctor-upstream-check/1.0"
        "Accept"     = "application/xml, text/xml;q=0.9, */*;q=0.8"
    }

    try {
        $resp = Invoke-WebRequest -Uri $nuspecUri -Headers $headers -TimeoutSec $RequestTimeoutSec -Method Get
    }
    catch {
        $statusCode = $null
        $httpResp = Get-OptionalPropertyValue -Object $_.Exception -PropertyName "Response"
        if ($null -ne $httpResp) {
            $codeProp = Get-OptionalPropertyValue -Object $httpResp -PropertyName "StatusCode"
            if ($null -ne $codeProp) {
                $statusCode = [int]$codeProp
            }
        }
        $statusLabel = if ($null -ne $statusCode) { "HTTP $statusCode" } else { "network/request error" }
        throw "NuGet nuspec request failed ($statusLabel) for '$nuspecUri': $($_.Exception.Message)"
    }

    $rawContent = $resp.Content
    $rawXml = if ($rawContent -is [byte[]]) {
        [System.Text.Encoding]::UTF8.GetString($rawContent)
    }
    else {
        [string]$rawContent
    }
    if ([string]::IsNullOrWhiteSpace($rawXml)) {
        return $null
    }

    $cleanedXml = $rawXml.TrimStart([char]0xFEFF)
    $xmlSettings = [System.Xml.XmlReaderSettings]::new()
    $xmlSettings.DtdProcessing = [System.Xml.DtdProcessing]::Prohibit
    $xmlSettings.XmlResolver = $null

    $xmlDoc = [System.Xml.XmlDocument]::new()
    $xmlDoc.XmlResolver = $null
    $stringReader = [System.IO.StringReader]::new($cleanedXml)
    try {
        $xmlReader = [System.Xml.XmlReader]::Create($stringReader, $xmlSettings)
        try {
            $xmlDoc.Load($xmlReader)
        }
        finally {
            $xmlReader.Dispose()
        }
    }
    finally {
        $stringReader.Dispose()
    }

    $commitAttr = $xmlDoc.SelectSingleNode("/*[local-name()='package']/*[local-name()='metadata']/*[local-name()='repository']/@commit")
    if ($null -eq $commitAttr -or [string]::IsNullOrWhiteSpace([string]$commitAttr.Value)) {
        return $null
    }

    $commitSha = ([string]$commitAttr.Value).Trim().ToLowerInvariant()
    if ($commitSha -notmatch '^[0-9a-f]{7,40}$') {
        return $null
    }

    return $commitSha
}

function Get-LocalBinaryVersionInfo {
    param([Parameter(Mandatory)][string]$FilePath)

    if (-not (Test-Path -LiteralPath $FilePath -PathType Leaf)) {
        return $null
    }

    $vi = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($FilePath)
    $productVer = if (-not [string]::IsNullOrWhiteSpace($vi.ProductVersion)) { $vi.ProductVersion.Trim() } else { "" }
    $fileVer = if (-not [string]::IsNullOrWhiteSpace($vi.FileVersion)) { $vi.FileVersion.Trim() } else { "" }

    $version = $null
    $commitSha = $null
    if ($productVer -match '^(?<ver>[^+]+)\+(?<sha>[0-9a-fA-F]{7,40})$') {
        $version = $Matches['ver'].Trim()
        $commitSha = $Matches['sha'].ToLowerInvariant()
    }
    elseif (-not [string]::IsNullOrWhiteSpace($productVer)) {
        $version = $productVer
    }
    elseif (-not [string]::IsNullOrWhiteSpace($fileVer)) {
        $version = $fileVer
    }

    $eftBuild = $null
    if ($productVer -match '^(?<eft>\d+\.\d+\.\d+\.\d+-\d+)') {
        $eftBuild = $Matches['eft']
    }

    return [pscustomobject]@{
        ProductVersion = $productVer
        FileVersion    = $fileVer
        Version        = $version
        CommitSha      = $commitSha
        EftBuild       = $eftBuild
    }
}

function Compute-BytesSha256 {
    param([Parameter(Mandatory)][byte[]]$Bytes)

    $sha256 = [System.Security.Cryptography.SHA256]::Create()
    try {
        $hashBytes = $sha256.ComputeHash($Bytes)
        return ([System.BitConverter]::ToString($hashBytes).Replace("-", "").ToLowerInvariant())
    }
    finally {
        $sha256.Dispose()
    }
}

function Compute-Utf8StringSha256 {
    param([AllowEmptyString()][string]$Text)

    $safeText = if ($null -eq $Text) { "" } else { $Text }
    $bytes = [System.Text.Encoding]::UTF8.GetBytes($safeText)
    return (Compute-BytesSha256 -Bytes $bytes)
}

function Compute-BlobMapAggregateSha256 {
    param([System.Collections.IDictionary]$BlobMap)

    $keys = [System.Collections.Generic.List[string]]::new()
    foreach ($rawKey in $BlobMap.Keys) {
        $keys.Add([string]$rawKey)
    }
    $keys.Sort([System.StringComparer]::Ordinal)

    $lines = [System.Collections.Generic.List[string]]::new()
    foreach ($key in $keys) {
        $lines.Add("${key}:$($BlobMap[$key])")
    }
    $payload = ($lines -join "`n")
    return (Compute-Utf8StringSha256 -Text $payload)
}

function Get-TreeExactBlobsMap {
    param(
        [Parameter(Mandatory)][object[]]$TreeEntries,
        [Parameter(Mandatory)][string[]]$ExactPaths,
        [Parameter(Mandatory)][string]$ContextLabel,
        [switch]$RequireAll
    )

    $blobByPath = [System.Collections.Generic.Dictionary[string, string]]::new([System.StringComparer]::Ordinal)
    foreach ($entry in @($TreeEntries)) {
        if ($null -eq $entry) { continue }
        if ([string]$entry.type -ne "blob") { continue }
        $entryPath = [string]$entry.path
        $entrySha = [string]$entry.sha
        if (-not [string]::IsNullOrWhiteSpace($entryPath) -and $entrySha -match '^[0-9a-fA-F]{40}$') {
            $blobByPath[$entryPath] = $entrySha.ToLowerInvariant()
        }
    }

    $map = [ordered]@{}
    $missing = [System.Collections.Generic.List[string]]::new()
    foreach ($path in @($ExactPaths | Where-Object { -not [string]::IsNullOrWhiteSpace($_) } | Sort-Object -Unique)) {
        $sha = $null
        if ($blobByPath.TryGetValue($path, [ref]$sha)) {
            $map[$path] = $sha
        }
        else {
            $missing.Add($path)
        }
    }

    if ($map.Count -eq 0) {
        $joined = ($ExactPaths -join "', '")
        throw "Found zero watched blobs ('$joined') in $ContextLabel."
    }

    if ($RequireAll -and $missing.Count -gt 0) {
        throw "Missing required watched blob(s) in ${ContextLabel}: $($missing -join ', ')."
    }

    return [pscustomobject]@{
        Files           = $map
        Count           = $map.Count
        MissingPaths    = @($missing.ToArray())
        AggregateSha256 = (Compute-BlobMapAggregateSha256 -BlobMap $map)
    }
}

function Invoke-NuGetNupkgBytes {
    param(
        [Parameter(Mandatory)][string]$PackageBaseUrl,
        [Parameter(Mandatory)][string]$PackageId,
        [Parameter(Mandatory)][string]$Version,
        [int]$MaxBytes = 5242880,
        [int]$RequestTimeoutSec = 20
    )

    $lowerId = $PackageId.Trim().ToLowerInvariant()
    $lowerVer = (($Version.Trim() -split '\+', 2)[0]).ToLowerInvariant()
    $nupkgUri = "${PackageBaseUrl}${lowerId}/${lowerVer}/${lowerId}.${lowerVer}.nupkg"

    $parsedUri = $null
    if (-not [System.Uri]::TryCreate($nupkgUri, [System.UriKind]::Absolute, [ref]$parsedUri)) {
        throw "Invalid NuGet nupkg URL '$nupkgUri'."
    }
    if (-not $parsedUri.Scheme.Equals("https", [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "Refusing non-HTTPS NuGet nupkg URL '$nupkgUri'."
    }

    $httpClient = [System.Net.Http.HttpClient]::new()
    try {
        $httpClient.Timeout = [TimeSpan]::FromSeconds($RequestTimeoutSec)
        $request = [System.Net.Http.HttpRequestMessage]::new([System.Net.Http.HttpMethod]::Get, $parsedUri)
        try {
            [void]$request.Headers.TryAddWithoutValidation("User-Agent", "spt-il2cpp-doctor-upstream-check/1.0")
            $response = $httpClient.SendAsync($request, [System.Net.Http.HttpCompletionOption]::ResponseHeadersRead).GetAwaiter().GetResult()
            try {
                if (-not $response.IsSuccessStatusCode) {
                    throw "NuGet nupkg request failed (HTTP $([int]$response.StatusCode)) for '$nupkgUri'."
                }

                $contentLen = $response.Content.Headers.ContentLength
                if ($null -ne $contentLen -and $contentLen -gt $MaxBytes) {
                    throw "Refusing to download '$nupkgUri': Content-Length ($contentLen bytes) exceeds $MaxBytes-byte limit."
                }

                $stream = $response.Content.ReadAsStreamAsync().GetAwaiter().GetResult()
                try {
                    $ms = [System.IO.MemoryStream]::new()
                    try {
                        $buffer = [byte[]]::new(16384)
                        $totalRead = 0
                        while ($true) {
                            $read = $stream.Read($buffer, 0, $buffer.Length)
                            if ($read -le 0) {
                                break
                            }
                            $totalRead += $read
                            if ($totalRead -gt $MaxBytes) {
                                throw "Refusing to buffer '$nupkgUri': payload exceeded $MaxBytes-byte limit."
                            }
                            $ms.Write($buffer, 0, $read)
                        }
                        return ,$ms.ToArray()
                    }
                    finally {
                        $ms.Dispose()
                    }
                }
                finally {
                    $stream.Dispose()
                }
            }
            finally {
                $response.Dispose()
            }
        }
        finally {
            $request.Dispose()
        }
    }
    finally {
        $httpClient.Dispose()
    }
}

function Inspect-AnalyzersNupkgSurface {
    param(
        [Parameter(Mandatory)][byte[]]$NupkgBytes,
        [Parameter(Mandatory)][string]$PackageId,
        [Parameter(Mandatory)][string]$Version,
        [string]$ReadmePath = "README.md",
        [string]$AnalyzerDllPath = "analyzers/dotnet/cs/SPTushonka.Analyzers.IL2CPP.dll"
    )

    Add-Type -AssemblyName System.IO.Compression
    [void][System.Reflection.Assembly]::Load("System.Reflection.Metadata")

    $readmeSha256 = ""
    $readmeParseFallback = $false
    $rulesRaw = @{}
    $resolvedDllPath = $AnalyzerDllPath
    $gameClassAttributesSha256 = ""
    $dllRuleIdSet = [System.Collections.Generic.SortedSet[string]]::new([System.StringComparer]::Ordinal)
    $dllInspectWarning = $false

    $ms = [System.IO.MemoryStream]::new($NupkgBytes)
    try {
        $zip = [System.IO.Compression.ZipArchive]::new($ms, [System.IO.Compression.ZipArchiveMode]::Read)
        try {
            $readmeEntry = $zip.Entries | Where-Object { $_.FullName.Equals($ReadmePath, [System.StringComparison]::OrdinalIgnoreCase) } | Select-Object -First 1
            if ($null -eq $readmeEntry) {
                $readmeParseFallback = $true
                Write-Warning "'$ReadmePath' was not found inside $PackageId $Version .nupkg; falling back to SHA-only/DLL inspection."
            }
            else {
                $readmeMs = [System.IO.MemoryStream]::new()
                try {
                    $entryStream = $readmeEntry.Open()
                    try {
                        $entryStream.CopyTo($readmeMs)
                    }
                    finally {
                        $entryStream.Dispose()
                    }
                    $readmeBytes = $readmeMs.ToArray()
                    $readmeSha256 = Compute-BytesSha256 -Bytes $readmeBytes
                    $readmeText = [System.Text.Encoding]::UTF8.GetString($readmeBytes).TrimStart([char]0xFEFF)
                    foreach ($line in ($readmeText -split "`r?`n")) {
                        if ($line -match '^\|\s*(?<id>SPT\d{4})(?<star>\s*\*)?\s*\|\s*(?<level>[^|]+?)\s*\|') {
                            $ruleId = $Matches['id'].Trim()
                            $level = $Matches['level'].Trim()
                            $hasStar = -not [string]::IsNullOrWhiteSpace($Matches['star'])
                            $rulesRaw[$ruleId] = if ($hasStar) { "${level}*" } else { $level }
                        }
                    }
                    if ($rulesRaw.Count -eq 0) {
                        $readmeParseFallback = $true
                        Write-Warning "Could not parse any SPT#### rule rows from '$ReadmePath' in $PackageId $Version; falling back to README.md SHA-256 comparison."
                    }
                }
                finally {
                    $readmeMs.Dispose()
                }
            }

            $dllEntry = $zip.Entries | Where-Object { $_.FullName.Equals($AnalyzerDllPath, [System.StringComparison]::OrdinalIgnoreCase) } | Select-Object -First 1
            if ($null -eq $dllEntry) {
                $dllEntry = $zip.Entries | Where-Object {
                    $_.FullName.StartsWith("analyzers/dotnet/cs/", [System.StringComparison]::OrdinalIgnoreCase) -and
                    $_.FullName.EndsWith(".dll", [System.StringComparison]::OrdinalIgnoreCase) -and
                    -not $_.FullName.EndsWith(".CodeFixes.dll", [System.StringComparison]::OrdinalIgnoreCase) -and
                    -not $_.FullName.EndsWith(".resources.dll", [System.StringComparison]::OrdinalIgnoreCase)
                } | Select-Object -First 1
            }

            if ($null -eq $dllEntry) {
                $dllInspectWarning = $true
                Write-Warning "Analyzer DLL '$AnalyzerDllPath' was not found inside $PackageId $Version .nupkg."
            }
            else {
                $resolvedDllPath = $dllEntry.FullName
                $dllMs = [System.IO.MemoryStream]::new()
                try {
                    $dllStream = $dllEntry.Open()
                    try {
                        $dllStream.CopyTo($dllMs)
                    }
                    finally {
                        $dllStream.Dispose()
                    }
                    $dllBytes = $dllMs.ToArray()
                    try {
                        $peStream = [System.IO.MemoryStream]::new($dllBytes)
                        try {
                            $peReader = [System.Reflection.PortableExecutable.PEReader]::new($peStream)
                            try {
                                $mr = [System.Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($peReader)
                                $usHandle = [System.Reflection.Metadata.Ecma335.MetadataTokens]::UserStringHandle(1)
                                $gameClassSource = $null
                                $fallbackGameClassSource = $null
                                while (-not $usHandle.IsNil) {
                                    $userStr = $mr.GetUserString($usHandle)
                                    if (-not [string]::IsNullOrEmpty($userStr)) {
                                        if ($userStr -match '^SPT\d{4}$') {
                                            [void]$dllRuleIdSet.Add($userStr)
                                        }
                                        if ($userStr.Contains("namespace SPTushonka.GameClasses", [System.StringComparison]::Ordinal) -and
                                            $userStr.Contains("class GameClassAttribute", [System.StringComparison]::Ordinal)) {
                                            if ($null -eq $gameClassSource -or $userStr.Length -gt $gameClassSource.Length) {
                                                $gameClassSource = $userStr
                                            }
                                        }
                                        elseif ($userStr.Contains("GameClassAttribute", [System.StringComparison]::Ordinal) -and
                                            $userStr.Contains("System.Attribute", [System.StringComparison]::Ordinal)) {
                                            if ($null -eq $fallbackGameClassSource -or $userStr.Length -gt $fallbackGameClassSource.Length) {
                                                $fallbackGameClassSource = $userStr
                                            }
                                        }
                                    }
                                    $usHandle = [System.Reflection.Metadata.Ecma335.MetadataReaderExtensions]::GetNextHandle($mr, $usHandle)
                                }

                                $selectedGameClassSource = if ($null -ne $gameClassSource) { $gameClassSource } else { $fallbackGameClassSource }
                                if (-not [string]::IsNullOrEmpty($selectedGameClassSource)) {
                                    $gameClassAttributesSha256 = Compute-Utf8StringSha256 -Text $selectedGameClassSource
                                }
                                else {
                                    Write-Warning "GameClassAttributes.g.cs source string was not found in '$resolvedDllPath' for $PackageId $Version."
                                }
                            }
                            finally {
                                $peReader.Dispose()
                            }
                        }
                        finally {
                            $peStream.Dispose()
                        }
                    }
                    catch {
                        $dllInspectWarning = $true
                        Write-Warning "Failed to inspect metadata in '$resolvedDllPath' for $PackageId $Version ($($_.Exception.Message)); falling back to SHA-only check."
                    }
                }
                finally {
                    $dllMs.Dispose()
                }
            }
        }
        finally {
            $zip.Dispose()
        }
    }
    finally {
        $ms.Dispose()
    }

    $rulesOrdered = [ordered]@{}
    foreach ($k in @($rulesRaw.Keys | Sort-Object)) {
        $rulesOrdered[$k] = $rulesRaw[$k]
    }
    $rulesAgg = if ($rulesOrdered.Count -gt 0) {
        Compute-BlobMapAggregateSha256 -BlobMap $rulesOrdered
    }
    else {
        ""
    }

    $dllRuleIds = @($dllRuleIdSet)
    $dllRuleIdsAgg = if ($dllRuleIds.Count -gt 0) {
        Compute-Utf8StringSha256 -Text ($dllRuleIds -join "`n")
    }
    else {
        ""
    }

    return [pscustomobject]@{
        PackageId                 = $PackageId
        Version                   = $Version
        ReadmePath                = $ReadmePath
        ReadmeSha256              = $readmeSha256
        ReadmeParseFallback       = $readmeParseFallback
        AnalyzerDllPath           = $resolvedDllPath
        GameClassAttributesSha256 = $gameClassAttributesSha256
        Rules                     = $rulesOrdered
        RulesCount                = $rulesOrdered.Count
        RulesAggregateSha256      = $rulesAgg
        DllRuleIds                = $dllRuleIds
        DllRuleIdsCount           = $dllRuleIds.Count
        DllRuleIdsAggregateSha256 = $dllRuleIdsAgg
        DllInspectWarning         = $dllInspectWarning
        SkippedDownload           = $false
        NupkgByteLength           = $NupkgBytes.Length
    }
}

function Add-AnalyzersSurfaceDriftRows {
    param(
        [Parameter(Mandatory)][AllowEmptyCollection()][System.Collections.Generic.List[object]]$Rows,
        [Parameter(Mandatory)][object]$BaselineSurfaceCfg,
        [Parameter(Mandatory)][bool]$BaselineWasPinned,
        [Parameter(Mandatory)][object]$LiveSurface
    )

    $baseRulesObj = Get-OptionalPropertyValue -Object $BaselineSurfaceCfg -PropertyName "rules"
    $baseRulesCountRaw = Get-OptionalPropertyValue -Object $BaselineSurfaceCfg -PropertyName "rulesCount"
    $baseRulesCount = if ($null -ne $baseRulesCountRaw) { [int]$baseRulesCountRaw } else { 0 }
    $baseRulesAgg = [string](Get-OptionalPropertyValue -Object $BaselineSurfaceCfg -PropertyName "rulesAggregateSha256")
    $baseReadmeSha = [string](Get-OptionalPropertyValue -Object $BaselineSurfaceCfg -PropertyName "readmeSha256")
    $baseDllIdsRaw = @(Get-OptionalPropertyValue -Object $BaselineSurfaceCfg -PropertyName "dllRuleIds" | Where-Object { -not [string]::IsNullOrWhiteSpace([string]$_) } | ForEach-Object { [string]$_ })
    $baseDllIdsAgg = [string](Get-OptionalPropertyValue -Object $BaselineSurfaceCfg -PropertyName "dllRuleIdsAggregateSha256")
    $baseGameClassSha = [string](Get-OptionalPropertyValue -Object $BaselineSurfaceCfg -PropertyName "gameClassAttributesSha256")

    $baseRulesAggLower = if ([string]::IsNullOrWhiteSpace($baseRulesAgg)) { "" } else { $baseRulesAgg.Trim().ToLowerInvariant() }
    $baseReadmeShaLower = if ([string]::IsNullOrWhiteSpace($baseReadmeSha)) { "" } else { $baseReadmeSha.Trim().ToLowerInvariant() }
    $baseDllIdsAggLower = if ([string]::IsNullOrWhiteSpace($baseDllIdsAgg)) { "" } else { $baseDllIdsAgg.Trim().ToLowerInvariant() }
    $baseGameClassShaLower = if ([string]::IsNullOrWhiteSpace($baseGameClassSha)) { "" } else { $baseGameClassSha.Trim().ToLowerInvariant() }

    if ($LiveSurface.SkippedDownload) {
        $expectedRulesLabel = "$baseRulesCount rules (README $(Format-ShortSha $baseReadmeShaLower))"
        Add-CheckRow -Rows $Rows `
            -Scope "Upstream" `
            -Category "RuleSurface" `
            -Signal "Analyzers:README+Rules" `
            -Expected $expectedRulesLabel `
            -Observed "$baseRulesCount rules (pinned $($LiveSurface.Version), nupkg fetch skipped)" `
            -Status "UP_TO_DATE" `
            -Action "None"

        Add-CheckRow -Rows $Rows `
            -Scope "Upstream" `
            -Category "RuleSurface" `
            -Signal "Analyzers:GameClassAttributes.g.cs" `
            -Expected (Format-ShortSha $baseGameClassShaLower) `
            -Observed "$(Format-ShortSha $baseGameClassShaLower) (pinned $($LiveSurface.Version), nupkg fetch skipped)" `
            -Status "UP_TO_DATE" `
            -Action "None"
        return
    }

    $baseRulesMap = @{}
    if ($null -ne $baseRulesObj) {
        foreach ($p in $baseRulesObj.PSObject.Properties) {
            $baseRulesMap[$p.Name] = [string]$p.Value
        }
    }

    $liveRules = $LiveSurface.Rules
    $liveRulesAgg = [string]$LiveSurface.RulesAggregateSha256
    $liveReadmeSha = [string]$LiveSurface.ReadmeSha256
    $liveDllIds = @($LiveSurface.DllRuleIds)
    $liveDllIdsAgg = [string]$LiveSurface.DllRuleIdsAggregateSha256

    $expectedRulesText = if (-not $BaselineWasPinned) {
        "<unpinned>"
    }
    elseif ($baseRulesCount -gt 0) {
        "$baseRulesCount rules (README $(Format-ShortSha $baseReadmeShaLower))"
    }
    else {
        "README $(Format-ShortSha $baseReadmeShaLower)"
    }

    $diffParts = [System.Collections.Generic.List[string]]::new()
    if (-not $LiveSurface.ReadmeParseFallback) {
        $addedRules = @($liveRules.Keys | Where-Object { -not $baseRulesMap.ContainsKey($_) })
        $removedRules = @($baseRulesMap.Keys | Where-Object { -not $liveRules.Contains($_) })
        $modifiedRules = @($liveRules.Keys | Where-Object { $baseRulesMap.ContainsKey($_) -and $baseRulesMap[$_] -ne $liveRules[$_] })

        if ($addedRules.Count -gt 0) {
            $addedSummary = ($addedRules | ForEach-Object { "$_($($liveRules[$_]))" }) -join ', '
            $diffParts.Add("+$($addedRules.Count) rules ($addedSummary)")
        }
        if ($removedRules.Count -gt 0) {
            $diffParts.Add("-$($removedRules.Count) rules ($($removedRules -join ', '))")
        }
        if ($modifiedRules.Count -gt 0) {
            $modSummary = ($modifiedRules | ForEach-Object { "${_}:$($baseRulesMap[$_])->$($liveRules[$_])" }) -join ', '
            $diffParts.Add("~$($modifiedRules.Count) rules ($modSummary)")
        }
    }

    if ($liveDllIds.Count -gt 0) {
        $baseDllSet = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::Ordinal)
        foreach ($id in $baseDllIdsRaw) { [void]$baseDllSet.Add($id) }
        $liveDllSet = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::Ordinal)
        foreach ($id in $liveDllIds) { [void]$liveDllSet.Add($id) }

        $undocumentedInReadme = @()
        if (-not $LiveSurface.ReadmeParseFallback) {
            $undocumentedInReadme = @($liveDllIds | Where-Object { -not $liveRules.Contains($_) })
        }
        if ($undocumentedInReadme.Count -gt 0) {
            $diffParts.Add("DLL-only IDs ($($undocumentedInReadme -join ', '))")
        }

        if ($BaselineWasPinned -and $baseDllSet.Count -gt 0) {
            $dllAdded = @($liveDllIds | Where-Object { -not $baseDllSet.Contains($_) })
            $dllRemoved = @($baseDllIdsRaw | Where-Object { -not $liveDllSet.Contains($_) })
            if ($dllAdded.Count -gt 0 -and ($LiveSurface.ReadmeParseFallback -or $diffParts.Count -eq 0)) {
                $diffParts.Add("DLL +$($dllAdded.Count) ($($dllAdded -join ', '))")
            }
            if ($dllRemoved.Count -gt 0 -and ($LiveSurface.ReadmeParseFallback -or $diffParts.Count -eq 0)) {
                $diffParts.Add("DLL -$($dllRemoved.Count) ($($dllRemoved -join ', '))")
            }
        }
    }

    $readmeShaMatches = (-not [string]::IsNullOrWhiteSpace($liveReadmeSha)) -and ($baseReadmeShaLower -eq $liveReadmeSha)
    $dllIdsMatch = ($baseDllIdsAggLower -eq $liveDllIdsAgg)
    $rulesMatch = if ($LiveSurface.ReadmeParseFallback) {
        $BaselineWasPinned -and ($baseRulesCount -eq 0) -and $readmeShaMatches -and $dllIdsMatch
    }
    else {
        $BaselineWasPinned -and
        ($baseRulesAggLower -eq $liveRulesAgg) -and
        $readmeShaMatches -and
        $dllIdsMatch -and
        ($diffParts.Count -eq 0)
    }

    if (-not $rulesMatch -and -not $readmeShaMatches -and -not [string]::IsNullOrWhiteSpace($liveReadmeSha)) {
        $diffParts.Add("README $(Format-ShortSha $liveReadmeSha)")
    }

    $observedRulesText = if ($LiveSurface.ReadmeParseFallback) {
        $shaLabel = if (-not [string]::IsNullOrWhiteSpace($liveReadmeSha)) { "README $(Format-ShortSha $liveReadmeSha)" } else { "README missing" }
        $extra = if ($liveDllIds.Count -gt 0) { ", DLL $($liveDllIds.Count) IDs" } else { "" }
        "SHA-only fallback ($shaLabel$extra)"
    }
    elseif ($rulesMatch) {
        "$($LiveSurface.RulesCount) rules (README $(Format-ShortSha $liveReadmeSha))"
    }
    elseif (-not $BaselineWasPinned) {
        "$($LiveSurface.RulesCount) rules, $($LiveSurface.DllRuleIdsCount) DLL IDs (README $(Format-ShortSha $liveReadmeSha))"
    }
    elseif ($diffParts.Count -gt 0) {
        "$($LiveSurface.RulesCount) rules: $($diffParts -join '; ')"
    }
    else {
        "$($LiveSurface.RulesCount) rules (README $(Format-ShortSha $liveReadmeSha))"
    }

    Add-CheckRow -Rows $Rows `
        -Scope "Upstream" `
        -Category "RuleSurface" `
        -Signal "Analyzers:README+Rules" `
        -Expected $expectedRulesText `
        -Observed $observedRulesText `
        -Status $(if ($rulesMatch) { "UP_TO_DATE" } else { "DRIFT_DETECTED" }) `
        -Action $(if ($rulesMatch) { "None" } else { "Review SPTushonka.Analyzers.IL2CPP rules/CodeFixes against coexistence policy; refresh baseline" })

    $liveGameClassSha = [string]$LiveSurface.GameClassAttributesSha256
    $gameClassExpected = if (-not $BaselineWasPinned -or [string]::IsNullOrWhiteSpace($baseGameClassShaLower)) {
        "<unpinned>"
    }
    else {
        Format-ShortSha $baseGameClassShaLower
    }
    $gameClassMatch = $BaselineWasPinned -and (-not [string]::IsNullOrWhiteSpace($liveGameClassSha)) -and ($baseGameClassShaLower -eq $liveGameClassSha)
    $gameClassObserved = if ([string]::IsNullOrWhiteSpace($liveGameClassSha)) {
        "<missing from analyzer DLL>"
    }
    else {
        Format-ShortSha $liveGameClassSha
    }

    Add-CheckRow -Rows $Rows `
        -Scope "Upstream" `
        -Category "RuleSurface" `
        -Signal "Analyzers:GameClassAttributes.g.cs" `
        -Expected $gameClassExpected `
        -Observed $gameClassObserved `
        -Status $(if ($gameClassMatch) { "UP_TO_DATE" } else { "DRIFT_DETECTED" }) `
        -Action $(if ($gameClassMatch) { "None" } else { "Verify GameClassAttribute emission (CoexistencePolicy auto-deferral & CLI stubs)" })
}

function Get-TreeCsBlobsMap {
    param(
        [Parameter(Mandatory)][object[]]$TreeEntries,
        [Parameter(Mandatory)][string[]]$DirectoryPrefixes,
        [Parameter(Mandatory)][string]$ContextLabel,
        [switch]$StripSinglePrefix
    )

    $entries = @($TreeEntries | Where-Object {
        if ($_.type -ne "blob" -or -not $_.path.EndsWith(".cs", [System.StringComparison]::OrdinalIgnoreCase)) {
            return $false
        }
        foreach ($pfx in $DirectoryPrefixes) {
            if ($_.path.StartsWith($pfx, [System.StringComparison]::Ordinal)) {
                return $true
            }
        }
        return $false
    } | Sort-Object -Property path)

    if ($entries.Count -eq 0) {
        $joined = ($DirectoryPrefixes -join "', '")
        throw "Found zero .cs blobs under '$joined' in $ContextLabel."
    }

    $stripLen = if ($StripSinglePrefix -and $DirectoryPrefixes.Count -eq 1) { $DirectoryPrefixes[0].Length } else { 0 }
    $map = [ordered]@{}
    foreach ($e in $entries) {
        $key = if ($stripLen -gt 0) { $e.path.Substring($stripLen) } else { [string]$e.path }
        $map[$key] = ([string]$e.sha).ToLowerInvariant()
    }

    return [pscustomobject]@{
        Files           = $map
        Count           = $map.Count
        AggregateSha256 = (Compute-BlobMapAggregateSha256 -BlobMap $map)
    }
}

function Get-AffectedRuleIdsForSurface {
    param(
        [Parameter(Mandatory)][string]$Signal,
        [string[]]$ChangedFiles = @()
    )

    $rules = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::Ordinal)
    $addRules = {
        param([string[]]$Ids)
        foreach ($id in $Ids) {
            if (-not [string]::IsNullOrWhiteSpace($id)) { [void]$rules.Add($id) }
        }
    }

    $coexistenceRuleIds = @(
        "SPTIL001", "SPTIL004", "SPTIL005", "SPTIL006", "SPTIL007", "SPTIL008", "SPTIL009",
        "SPTIL010", "SPTIL011", "SPTIL013", "SPTIL014", "SPTIL016", "SPTIL017", "SPTIL018",
        "SPTIL019", "SPTIL020", "SPTIL021", "SPTIL025", "SPTIL030", "SPTIL031"
    )

    foreach ($file in @($ChangedFiles)) {
        $f = ([string]$file).Replace('\', '/')
        $leaf = [System.IO.Path]::GetFileName($f)
        if ($leaf -like "MethodAddressToTokenMap*") {
            & $addRules @("SHARED_NATIVE_BODY")
            continue
        }

        switch -Exact ($leaf) {
            "Pass20GenerateStaticConstructors.cs" { & $addRules @("SPTIL007") }
            "Pass23GeneratePointerConstructors.cs" { & $addRules @("SPTIL007", "SPTIL034") }
            "Pass24GenerateInterfaceProxies.cs" { & $addRules @("SPTIL029", "SPTIL032") }
            "Pass25GenerateNonBlittableValueTypeDefaultCtors.cs" { & $addRules @("SPTIL015", "SPTIL031") }
            "Pass40GenerateFieldAccessors.cs" { & $addRules @("SPTIL005", "SPTIL007", "SPTIL021", "SPTIL031") }
            "Pass61ImplementAwaiters.cs" { & $addRules @("SPTIL023") }
            "Pass91GenerateMethodPointerMap.cs" { & $addRules @("SHARED_NATIVE_BODY") }
            "PassSptArgumentExtensions.cs" { & $addRules @("SPTIL007", "SPTIL014", "SPTIL028") }
            "PassSptBoxingConversions.cs" { & $addRules @("SPTIL013") }
            "PassSptBridgeSystemInterfaces.cs" { & $addRules @("SPTIL013") }
            "PassSptInlineMarks.cs" { & $addRules @("SPTIL008") }
            "PassSptSharedBodyMarks.cs" { & $addRules @("SHARED_NATIVE_BODY") }
            "PassSptUnsealClasses.cs" { & $addRules @("SPTIL013") }
            "PassSptValueTypeHelpers.cs" { & $addRules @("SPTIL015", "SPTIL031") }
            "FieldAccessorAttribute.cs" { & $addRules @("SPTIL007", "SPTIL031") }
            "InlinedIntoAttribute.cs" { & $addRules @("SPTIL008") }
            "SharedBodyAttribute.cs" { & $addRules @("SHARED_NATIVE_BODY") }
            "Il2CppDetourMethodPatcher.cs" { & $addRules @("SPTIL004", "SPTIL006", "SPTIL007", "SPTIL008", "SPTIL009", "SPTIL037", "SHARED_NATIVE_BODY") }
            "Il2CppInteropUtils.cs" { & $addRules @("SPTIL007", "SHARED_NATIVE_BODY") }
            "PatchSignatureCheck.cs" { & $addRules @("SPTIL006") }
            "PluginOnlyMethodCheck.cs" { & $addRules @("SPTIL007") }
            "SharedBodyCheck.cs" { & $addRules @("SHARED_NATIVE_BODY") }
            "SharedBodyGuard.cs" { & $addRules @("SHARED_NATIVE_BODY") }
            "VTableDetour.cs" { & $addRules @("SHARED_NATIVE_BODY") }
            "ClassInjector.Constructors.cs" { & $addRules @("SPTIL011", "SPTIL017", "SPTIL020") }
            "ClassInjector.cs" { & $addRules @("SPTIL010", "SPTIL011", "SPTIL012", "SPTIL016", "SPTIL017", "SPTIL020", "SPTIL024", "SPTIL030") }
            "EnumInjector.cs" { & $addRules @("SPTIL025") }
            "ClassInterfaces.cs" { & $addRules @("SPTIL024") }
            "Il2CppObjectPool.cs" { & $addRules @("SPTIL009", "SPTIL013", "SPTIL027", "SPTIL029") }
            "Il2CppWrapperTypes.cs" { & $addRules @("SPTIL013") }
            "Il2CppObjectBase.cs" { & $addRules @("SPTIL010", "SPTIL017", "SPTIL018", "SPTIL032", "SPTIL033") }
            "Il2CppObjectBase.Lifetime.cs" { & $addRules @("SPTIL027") }
            "Il2CppObjectBase.Semantics.cs" { & $addRules @("SPTIL029") }
            "IIl2CppObjectBase.cs" { & $addRules @("SPTIL029", "SPTIL032", "SPTIL033") }
            "Il2CppReferenceArray.cs" { & $addRules @("SPTIL015", "SPTIL026", "SPTIL031") }
            "Il2CppStructArray.cs" { & $addRules @("SPTIL026") }
            "Il2CppStringArray.cs" { & $addRules @("SPTIL026") }
            "StartupChecks.cs" { & $addRules @("PREPATCH_VERSION_GATE") }
            "TushonkaPrePatcher.cs" { & $addRules @("PREPATCH_VERSION_GATE", "LEGACY_SPT_GUID") }
            "Il2CppTaskExtensions.cs" { & $addRules @("SPTIL023") }
            "MainThread.cs" { & $addRules @("SPTIL019", "SPTIL023") }
            "Il2CppInjection.cs" { & $addRules @("SPTIL025", "SPTIL030") }
            "Il2CppMethods.cs" { & $addRules @("MISSING_TARGET", "UNRESOLVED_DYNAMIC_TARGET") }
            "ModulePatch.cs" { & $addRules @("SPTIL004", "SPTIL008", "SPTIL009", "SPTIL035", "SPTIL037", "MISSING_TARGET", "UNRESOLVED_DYNAMIC_TARGET") }
            "PatchAttributes.cs" { & $addRules @("SPTIL004", "SPTIL037") }
            "BasePlugin.cs" { & $addRules @("SPTIL001", "SPTIL002") }
            "IL2CPPChainloader.cs" { & $addRules @("SPTIL001", "SPTIL002", "SPTIL022") }
            "Il2CppInteropManager.cs" { & $addRules @("INTEROP_ASSEMBLY_SHADOW") }
            "UnityPreloadRunner.cs" { & $addRules @("INTEROP_ASSEMBLY_SHADOW") }
            "NuGet_Packages.md" { & $addRules @("NUGET_SOURCE_MAPPING", "SERVER_PACKAGE_TRAP", "LEGACY_FRAMEWORK", "MOVED_ASSEMBLY", "TARGET_FRAMEWORK_MISMATCH") }
            "Working_With_IL2CPP.md" { & $addRules @("SPTIL009", "SPTIL016", "SPTIL018", "SPTIL019", "SPTIL020", "SPTIL028") }
            "Porting_Client_Mods_41_to_50.md" { & $addRules @("SPTIL022", "LEGACY_FRAMEWORK", "LEGACY_SPT_GUID", "LEGACY_SPT_DATA_PATH", "MOVED_ASSEMBLY", "MISSING_TYPE", "MISSING_MEMBER") }
        }
    }

    if ($rules.Count -eq 0) {
        switch -Exact ($Signal) {
            "Il2CppInterop:SPT-Additions.md" { & $addRules @("SPTIL007", "SPTIL008", "SPTIL013", "SPTIL014", "SPTIL015", "SPTIL023", "SPTIL028", "SHARED_NATIVE_BODY") }
            "Il2CppInterop:Generator/Passes" { & $addRules @("SPTIL005", "SPTIL007", "SPTIL008", "SPTIL013", "SPTIL014", "SPTIL015", "SPTIL021", "SPTIL023", "SPTIL028", "SPTIL031", "SPTIL034", "SHARED_NATIVE_BODY") }
            "Il2CppInterop:Common" { & $addRules @("SPTIL007", "SPTIL008", "SPTIL031", "SHARED_NATIVE_BODY") }
            "Il2CppInterop:HarmonySupport" { & $addRules @("SPTIL004", "SPTIL006", "SPTIL007", "SPTIL008", "SPTIL009", "SPTIL037", "SHARED_NATIVE_BODY") }
            "Il2CppInterop:Runtime/Injection" { & $addRules @("SPTIL010", "SPTIL011", "SPTIL012", "SPTIL016", "SPTIL017", "SPTIL020", "SPTIL024", "SPTIL025", "SPTIL030") }
            "Il2CppInterop:Runtime/Runtime" { & $addRules @("SPTIL009", "SPTIL013", "SPTIL024", "SPTIL027", "SPTIL029") }
            "Il2CppInterop:Runtime/InteropTypes" { & $addRules @("SPTIL010", "SPTIL015", "SPTIL017", "SPTIL018", "SPTIL026", "SPTIL027", "SPTIL029", "SPTIL031", "SPTIL032", "SPTIL033") }
            "Il2CppInterop:ManagedArguments.cs" { & $addRules @("SPTIL014", "SPTIL028", "SPTIL037") }
            "modules:PrePatch+Reflection" { & $addRules @("SPTIL004", "SPTIL008", "SPTIL009", "SPTIL019", "SPTIL023", "SPTIL025", "SPTIL030", "SPTIL035", "SPTIL037", "PREPATCH_VERSION_GATE", "LEGACY_SPT_GUID", "MISSING_TARGET", "UNRESOLVED_DYNAMIC_TARGET") }
            "BepInXDX:BepInEx.Unity.IL2CPP" { & $addRules @("SPTIL001", "SPTIL002", "SPTIL003", "SPTIL022", "INTEROP_ASSEMBLY_SHADOW") }
            "Analyzers:README+Rules" { & $addRules $coexistenceRuleIds }
            "Analyzers:GameClassAttributes.g.cs" { & $addRules @("SPTIL010", "SPTIL011", "SPTIL016", "SPTIL017", "SPTIL020", "SPTIL030") }
            "Wiki:SP-Tushonka/wiki" { & $addRules @("SPTIL022", "NUGET_SOURCE_MAPPING", "SERVER_PACKAGE_TRAP", "LEGACY_FRAMEWORK", "LEGACY_SPT_GUID", "LEGACY_SPT_DATA_PATH") }
            "NuGet:Il2CppInterop.Runtime" { & $addRules @("SPTIL009", "SPTIL010", "SPTIL011", "SPTIL012", "SPTIL013", "SPTIL015", "SPTIL016", "SPTIL017", "SPTIL018", "SPTIL020", "SPTIL024", "SPTIL025", "SPTIL026", "SPTIL027", "SPTIL029", "SPTIL030", "SPTIL031", "SPTIL032", "SPTIL033", "SHARED_NATIVE_BODY") }
            "NuGet:BepInEx.Unity.IL2CPP" { & $addRules @("SPTIL001", "SPTIL002", "SPTIL003", "SPTIL022", "TARGET_FRAMEWORK_MISMATCH", "INTEROP_ASSEMBLY_SHADOW") }
            "NuGet:SPTushonka.Modules" { & $addRules @("SPTIL004", "SPTIL008", "SPTIL009", "SPTIL019", "SPTIL023", "SPTIL025", "SPTIL030", "SPTIL035", "SPTIL037", "PREPATCH_VERSION_GATE", "LEGACY_SPT_GUID", "NUGET_SOURCE_MAPPING", "MISSING_TARGET", "UNRESOLVED_DYNAMIC_TARGET") }
            "NuGet:EscapeFromTushonka.GameLibs" { & $addRules @("SPTIL007", "SPTIL008", "SPTIL018", "SPTIL021", "SPTIL034", "SPTIL035", "MOVED_ASSEMBLY", "MISSING_TYPE", "MISSING_MEMBER") }
            "NuGet:SPTushonka.Analyzers.IL2CPP" { & $addRules $coexistenceRuleIds }
            "NuGet:UnityEngine.Modules.IL2CPP" { & $addRules @("SPTIL018", "SPTIL026", "SPTIL037", "MISSING_TYPE", "MISSING_MEMBER") }
        }
    }

    return ,@($rules | Sort-Object)
}

function Add-BlobMapDriftRow {
    param(
        [Parameter(Mandatory)][System.Collections.Generic.List[object]]$Rows,
        [Parameter(Mandatory)][string]$Signal,
        [Parameter(Mandatory)][string]$ActionOnDrift,
        [object]$BaselineFilesObj,
        [int]$BaselineCount,
        [string]$BaselineAggregateSha,
        [Parameter(Mandatory)][object]$LiveSurface
    )

    $baseMap = @{}
    if ($null -ne $BaselineFilesObj) {
        foreach ($p in $BaselineFilesObj.PSObject.Properties) {
            $baseMap[$p.Name] = ([string]$p.Value).ToLowerInvariant()
        }
    }

    $liveFiles = $LiveSurface.Files
    $liveAgg = $LiveSurface.AggregateSha256
    $added = @($liveFiles.Keys | Where-Object { -not $baseMap.ContainsKey($_) })
    $removed = @($baseMap.Keys | Where-Object { -not $liveFiles.Contains($_) })
    $modified = @($liveFiles.Keys | Where-Object { $baseMap.ContainsKey($_) -and $baseMap[$_] -ne $liveFiles[$_] })
    $baseAgg = if ([string]::IsNullOrWhiteSpace($BaselineAggregateSha)) { "" } else { $BaselineAggregateSha.ToLowerInvariant() }
    $isMatch = ($added.Count -eq 0 -and $removed.Count -eq 0 -and $modified.Count -eq 0 -and $baseAgg -eq $liveAgg)

    $diffParts = [System.Collections.Generic.List[string]]::new()
    if ($added.Count -gt 0) { $diffParts.Add("+$($added.Count) ($($added -join ', '))") }
    if ($removed.Count -gt 0) { $diffParts.Add("-$($removed.Count) ($($removed -join ', '))") }
    if ($modified.Count -gt 0) { $diffParts.Add("~$($modified.Count) ($($modified -join ', '))") }

    $observed = if ($isMatch) {
        "$($LiveSurface.Count) files ($(Format-ShortSha $liveAgg))"
    }
    elseif ($diffParts.Count -gt 0) {
        "$($LiveSurface.Count) files: $($diffParts -join '; ')"
    }
    else {
        "$($LiveSurface.Count) files ($(Format-ShortSha $liveAgg))"
    }

    $changedFiles = @($added) + @($removed) + @($modified)
    $affectedRules = if ($isMatch) { @() } else { Get-AffectedRuleIdsForSurface -Signal $Signal -ChangedFiles $changedFiles }

    Add-CheckRow -Rows $Rows `
        -Scope "Upstream" `
        -Category "RuleSurface" `
        -Signal $Signal `
        -Expected "$BaselineCount files ($(Format-ShortSha $baseAgg))" `
        -Observed $observed `
        -Status $(if ($isMatch) { "UP_TO_DATE" } else { "DRIFT_DETECTED" }) `
        -Action $(if ($isMatch) { "None" } else { $ActionOnDrift }) `
        -AffectedRules $affectedRules
}

function Get-GitCloneState {
    param([Parameter(Mandatory)][string]$RepoDir)

    $headSha = (& git -C $RepoDir rev-parse --verify HEAD 2>&1 | Out-String).Trim()
    if ($LASTEXITCODE -ne 0 -or $headSha -notmatch '^[0-9a-fA-F]{40}$') {
        throw "Directory '$RepoDir' is not a valid git repository with a resolvable HEAD."
    }

    $branch = (& git -C $RepoDir rev-parse --abbrev-ref HEAD 2>&1 | Out-String).Trim()
    if ($LASTEXITCODE -ne 0) {
        $branch = "HEAD"
    }

    $porcelain = @(& git -C $RepoDir status --porcelain)
    if ($LASTEXITCODE -ne 0) {
        throw "git status failed in '$RepoDir' (exit $LASTEXITCODE)."
    }

    return [pscustomobject]@{
        HeadSha = $headSha.ToLowerInvariant()
        Branch  = $branch
        IsDirty = ($porcelain.Count -gt 0)
    }
}

function Invoke-ChildPwshScript {
    param(
        [Parameter(Mandatory)][string]$ScriptPath,
        [string[]]$Arguments = @()
    )

    $pwshExe = (Get-Process -Id $PID).Path
    if ([string]::IsNullOrWhiteSpace($pwshExe)) {
        $pwshCmd = Get-Command pwsh -ErrorAction Stop
        $pwshExe = $pwshCmd.Source
    }

    & $pwshExe -NoProfile -File $ScriptPath @Arguments | Out-Host
    return [int]$LASTEXITCODE
}

function Format-Truncated {
    param(
        [string]$Text,
        [int]$MaxLength = 42
    )

    if ([string]::IsNullOrWhiteSpace($Text)) {
        return ""
    }

    if ($Text.Length -le $MaxLength) {
        return $Text
    }

    return $Text.Substring(0, $MaxLength - 3) + "..."
}

function Format-DriftTable {
    param([System.Collections.Generic.List[object]]$Rows)

    $cols = @("Scope", "Signal", "Status", "Expected", "Observed", "Action")
    $widths = @{}
    foreach ($c in $cols) {
        $maxW = $c.Length
        foreach ($r in $Rows) {
            $val = [string](Get-OptionalPropertyValue -Object $r -PropertyName $c)
            if ($val.Length -gt $maxW) {
                $maxW = $val.Length
            }
        }
        $widths[$c] = $maxW
    }

    $sb = [System.Text.StringBuilder]::new()
    $headerParts = foreach ($c in $cols) { $c.PadRight($widths[$c]) }
    $sepParts = foreach ($c in $cols) { ('-' * $widths[$c]) }
    [void]$sb.AppendLine(($headerParts -join "  ").TrimEnd())
    [void]$sb.AppendLine(($sepParts -join "  ").TrimEnd())
    foreach ($r in $Rows) {
        $rowParts = foreach ($c in $cols) {
            $val = [string](Get-OptionalPropertyValue -Object $r -PropertyName $c)
            $val.PadRight($widths[$c])
        }
        [void]$sb.AppendLine(($rowParts -join "  ").TrimEnd())
    }
    return $sb.ToString().TrimEnd()
}

function Get-NuGetDriftCategory {
    param([Parameter(Mandatory)][string]$PackageId)

    switch -Exact ($PackageId) {
        "Il2CppInterop.Runtime" { return "RuleSurface" }
        "BepInEx.Unity.IL2CPP" { return "RuleSurface" }
        "SPTushonka.Modules" { return "RuleSurface" }
        "EscapeFromTushonka.GameLibs" { return "RuleSurface" }
        "SPTushonka.Analyzers.IL2CPP" { return "RuleSurface" }
        "UnityEngine.Modules.IL2CPP" { return "RuleSurface" }
        default { return "EcosystemChatter" }
    }
}

function ConvertTo-MarkdownTableCell {
    param([string]$Text)

    if ([string]::IsNullOrEmpty($Text)) {
        return ""
    }

    $cleaned = ($Text -replace "`r?`n", " ").Trim()
    $cleaned = $cleaned.Replace("|", "\|")
    $cleaned = $cleaned.Replace("<", "&lt;").Replace(">", "&gt;")
    return $cleaned
}

function Format-MarkdownRowsTable {
    param([object[]]$Rows)

    $lines = [System.Collections.Generic.List[string]]::new()
    $lines.Add("| Signal | Status | Expected | Observed | Action |")
    $lines.Add("| :--- | :--- | :--- | :--- | :--- |")
    foreach ($r in @($Rows)) {
        if ($null -eq $r) { continue }
        $sig = ConvertTo-MarkdownTableCell -Text ([string]$r.Signal)
        $status = ConvertTo-MarkdownTableCell -Text ([string]$r.Status)
        $exp = ConvertTo-MarkdownTableCell -Text ([string]$r.Expected)
        $obs = ConvertTo-MarkdownTableCell -Text ([string]$r.Observed)
        $act = ConvertTo-MarkdownTableCell -Text ([string]$r.Action)
        $lines.Add("| ``$sig`` | ``$status`` | $exp | $obs | $act |")
    }
    return ($lines -join "`n")
}

function Sort-RowsDriftedFirst {
    param([object[]]$Rows)

    $drifted = [System.Collections.Generic.List[object]]::new()
    $other = [System.Collections.Generic.List[object]]::new()
    foreach ($r in @($Rows)) {
        if ($null -eq $r) { continue }
        if ($r.Status -eq "DRIFT_DETECTED") {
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

function Convert-RowToJsonObject {
    param([Parameter(Mandatory)][object]$Row)

    $affected = @(Get-OptionalPropertyValue -Object $Row -PropertyName "AffectedRules" | Where-Object { -not [string]::IsNullOrWhiteSpace([string]$_) } | ForEach-Object { [string]$_ })
    return [ordered]@{
        scope           = [string]$Row.Scope
        category        = [string]$Row.Category
        signal          = [string]$Row.Signal
        status          = [string]$Row.Status
        expected        = [string]$Row.Expected
        observed        = [string]$Row.Observed
        action          = [string]$Row.Action
        affectedRuleIds = $affected
    }
}

function Format-DriftMarkdown {
    param(
        [Parameter(Mandatory)][string]$OverallStatus,
        [Parameter(Mandatory)][string]$BaselineCapturedAtUtc,
        [Parameter(Mandatory)][string]$GeneratedAtUtc,
        [object[]]$RuleSurfaceRows,
        [object[]]$EcosystemRows,
        [object[]]$LocalCheckedRows,
        [int]$RuleSurfaceDrifted,
        [int]$EcosystemDrifted,
        [int]$LocalDrifted,
        [int]$SkippedCount
    )

    $lines = [System.Collections.Generic.List[string]]::new()
    $lines.Add("## SPT 5.0 Upstream Drift Report")
    $lines.Add("")
    $lines.Add("- **Status:** ``$OverallStatus``")
    $lines.Add("- **Baseline captured:** ``$BaselineCapturedAtUtc`` | **Checked:** ``$GeneratedAtUtc``")
    $lines.Add("- **Rule surface:** $RuleSurfaceDrifted drifted / $($RuleSurfaceRows.Count) checked | **Ecosystem chatter:** $EcosystemDrifted drifted / $($EcosystemRows.Count) checked | **Local:** $LocalDrifted drifted / $($LocalCheckedRows.Count) checked ($SkippedCount skipped)")
    $lines.Add("")
    $lines.Add("### Rule-Surface Signals")
    $lines.Add("")
    $lines.Add((Format-MarkdownRowsTable -Rows (Sort-RowsDriftedFirst -Rows $RuleSurfaceRows)))
    $lines.Add("")
    $lines.Add("### Ecosystem Chatter")
    $lines.Add("")
    $lines.Add("<details>")
    $lines.Add("<summary>Ecosystem chatter ($EcosystemDrifted drifted / $($EcosystemRows.Count) checked)</summary>")
    $lines.Add("")
    $lines.Add((Format-MarkdownRowsTable -Rows (Sort-RowsDriftedFirst -Rows $EcosystemRows)))
    $lines.Add("")
    $lines.Add("</details>")

    if ($LocalCheckedRows.Count -gt 0) {
        $lines.Add("")
        $lines.Add("### Local Environment Parity")
        $lines.Add("")
        $lines.Add("<details>")
        $lines.Add("<summary>Local checks ($LocalDrifted drifted / $($LocalCheckedRows.Count) checked)</summary>")
        $lines.Add("")
        $lines.Add((Format-MarkdownRowsTable -Rows (Sort-RowsDriftedFirst -Rows $LocalCheckedRows)))
        $lines.Add("")
        $lines.Add("</details>")
    }

    return ($lines -join "`n") + "`n"
}

function Write-Utf8NoBomFile {
    param(
        [Parameter(Mandatory)][string]$Path,
        [Parameter(Mandatory)][string]$Content
    )

    $resolved = Resolve-FullPathFromPwd -RawPath $Path
    $parent = [System.IO.Path]::GetDirectoryName($resolved)
    if (-not [string]::IsNullOrWhiteSpace($parent) -and -not (Test-Path -LiteralPath $parent -PathType Container)) {
        [void][System.IO.Directory]::CreateDirectory($parent)
    }

    $utf8NoBom = [System.Text.UTF8Encoding]::new($false)
    [System.IO.File]::WriteAllText($resolved, $Content, $utf8NoBom)
}

function Add-CheckRow {
    param(
        [System.Collections.Generic.List[object]]$Rows,
        [string]$Scope,
        [ValidateSet("RuleSurface", "EcosystemChatter", "Local")]
        [string]$Category,
        [string]$Signal,
        [string]$Expected,
        [string]$Observed,
        [string]$Status,
        [string]$Action,
        [string[]]$AffectedRules = @()
    )

    $resolvedRules = @($AffectedRules | Where-Object { -not [string]::IsNullOrWhiteSpace($_) } | Sort-Object -Unique)
    if ($resolvedRules.Count -eq 0 -and $Status -eq "DRIFT_DETECTED") {
        $resolvedRules = Get-AffectedRuleIdsForSurface -Signal $Signal
    }

    $effectiveAction = $Action
    if ($Status -eq "DRIFT_DETECTED" -and $resolvedRules.Count -gt 0 -and -not $effectiveAction.Contains("[Rules:", [System.StringComparison]::Ordinal)) {
        $effectiveAction = "$effectiveAction [Rules: $($resolvedRules -join ', ')]"
    }

    $Rows.Add([pscustomobject]@{
        Scope         = $Scope
        Category      = $Category
        Signal        = $Signal
        Expected      = $Expected
        Observed      = $Observed
        Status        = $Status
        Action        = $effectiveAction
        AffectedRules = $resolvedRules
    })
}

try {
    if ($CheckOnly -and ($Update -or $WriteBaseline)) {
        throw "-CheckOnly cannot be combined with -Update or -WriteBaseline."
    }

    if ($TimeoutSec -lt 1 -or $TimeoutSec -gt 300) {
        throw "-TimeoutSec must be between 1 and 300 seconds."
    }

    $repoRoot = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot "..")).Path
    if (-not (Test-Path -LiteralPath $BaselinePath -PathType Leaf)) {
        throw "Upstream baseline file not found at '$BaselinePath'."
    }

    $baseline = Get-Content -LiteralPath $BaselinePath -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($null -eq $baseline -or (Get-OptionalPropertyValue -Object $baseline -PropertyName "schemaVersion") -ne 1) {
        throw "Unsupported or invalid baseline schema in '$BaselinePath' (expected schemaVersion = 1)."
    }

    $nugetCfg = Get-OptionalPropertyValue -Object $baseline -PropertyName "nuget"
    $githubCfg = Get-OptionalPropertyValue -Object $baseline -PropertyName "github"
    $surfacesCfg = Get-OptionalPropertyValue -Object $baseline -PropertyName "il2cppInteropSurfaces"
    $modulesSurfacesCfg = Get-OptionalPropertyValue -Object $baseline -PropertyName "modulesSurfaces"
    $bepInXdxSurfacesCfg = Get-OptionalPropertyValue -Object $baseline -PropertyName "bepInXdxSurfaces"
    $rawAnalyzersSurfaceCfg = Get-OptionalPropertyValue -Object $baseline -PropertyName "analyzersSurface"
    $rawWikiSurfacesCfg = Get-OptionalPropertyValue -Object $baseline -PropertyName "wikiSurfaces"
    if ($null -eq $nugetCfg -or $null -eq $githubCfg -or $null -eq $surfacesCfg) {
        throw "Baseline '$BaselinePath' is missing required sections (nuget, github, il2cppInteropSurfaces)."
    }

    # Synthesize default SPTushonka.Analyzers.IL2CPP package, analyzersSurface, and wikiSurfaces in memory
    # when absent from tools/upstream-baseline.json (keeps baseline unmodified until explicit -WriteBaseline).
    $analyzersPackageId = "SPTushonka.Analyzers.IL2CPP"
    $effectiveNuGetPackages = [System.Collections.Generic.List[object]]::new()
    foreach ($pkg in @($nugetCfg.packages)) {
        if ($null -ne $pkg) {
            $effectiveNuGetPackages.Add($pkg)
        }
    }
    $hasAnalyzersPkg = @($effectiveNuGetPackages | Where-Object { [string]$_.id -eq $analyzersPackageId }).Count -gt 0
    if (-not $hasAnalyzersPkg) {
        $effectiveNuGetPackages.Add([pscustomobject]@{
            id                 = $analyzersPackageId
            versionFilterRegex = "^1\."
            latestVersion      = ""
            localRelativePath  = $null
            localCompareMode   = "none"
            linkedGitHubRepo   = $null
            impact             = "Official SPT 5.0 IL2CPP analyzers (coexistence overlap, CodeFixes & GameClassAttribute)"
        })
    }

    $analyzersSurfaceFromBaseline = ($null -ne $rawAnalyzersSurfaceCfg)
    $analyzersSurfaceCfg = if ($analyzersSurfaceFromBaseline) {
        $rawAnalyzersSurfaceCfg
    }
    else {
        [pscustomobject]@{
            packageId                 = $analyzersPackageId
            version                   = ""
            readmePath                = "README.md"
            readmeSha256              = ""
            analyzerDllPath           = "analyzers/dotnet/cs/SPTushonka.Analyzers.IL2CPP.dll"
            gameClassAttributesSha256 = ""
            rulesCount                = 0
            rulesAggregateSha256      = ""
            rules                     = $null
            dllRuleIdsCount           = 0
            dllRuleIdsAggregateSha256 = ""
            dllRuleIds                = @()
        }
    }

    $wikiSurfacesCfg = if ($null -ne $rawWikiSurfacesCfg) {
        $rawWikiSurfacesCfg
    }
    else {
        [pscustomobject]@{
            repo                 = "SP-Tushonka/wiki"
            branch               = "main"
            watchedPaths         = @(
                "modding/NuGet_Packages.md",
                "modding/SPT_50_Modding/Working_With_IL2CPP.md",
                "modding/SPT_50_Modding/Porting_Client_Mods_41_to_50.md"
            )
            filesCount           = 0
            filesAggregateSha256 = ""
            files                = $null
        }
    }

    $resolvedSpt5Dir = Resolve-OptionalExistingDir -ExplicitDir $Spt5Dir -EnvVarNames @("SPT_DIR", "SPT5_DIR") -Label "SPT 5.0"
    $resolvedSpt4Dir = Resolve-OptionalExistingDir -ExplicitDir $Spt4Dir -EnvVarNames @("SPT4_DIR") -Label "SPT 4.1"
    $resolvedIl2CppDir = Resolve-OptionalExistingDir -ExplicitDir $Il2CppInteropDir -EnvVarNames @("SPT_IL2CPP_INTEROP_DIR") -Label "Il2CppInterop"
    $corpusRequired = ($Update.IsPresent -or $RunScorecard.IsPresent)
    $resolvedCorpusDir = Resolve-ExternalCorpusRoot -ExplicitDir $CorpusDir -RepoRoot $repoRoot -Required $corpusRequired -RequiredContext "-Update / -RunScorecard"

    $gateFailed = $false

    # 1. Optional -Update phase (external corpus via sync-corpus.ps1 + safe fetch/ff-only on optional local Il2CppInterop clone)
    if ($Update) {
        $syncScript = Join-Path $PSScriptRoot "sync-corpus.ps1"
        if (-not (Test-Path -LiteralPath $syncScript -PathType Leaf)) {
            throw "Required corpus sync script not found at '$syncScript'."
        }

        Write-Host "==> Updating external corpus via tools/sync-corpus.ps1 -Update..."
        $syncArgs = @("-CorpusDir", $resolvedCorpusDir, "-Update")
        $syncExit = Invoke-ChildPwshScript -ScriptPath $syncScript -Arguments $syncArgs
        if ($syncExit -ne 0) {
            throw "tools/sync-corpus.ps1 -Update failed with exit code $syncExit."
        }

        if ($null -ne $resolvedIl2CppDir) {
            Write-Host "==> Fetching optional local Il2CppInterop clone at '$resolvedIl2CppDir'..."
            $cloneState = Get-GitCloneState -RepoDir $resolvedIl2CppDir
            $targetBranch = [string]$surfacesCfg.branch
            & git -C $resolvedIl2CppDir fetch origin $targetBranch --quiet
            if ($LASTEXITCODE -ne 0) {
                throw "git fetch origin $targetBranch failed in '$resolvedIl2CppDir' (exit $LASTEXITCODE)."
            }

            if ($cloneState.IsDirty) {
                Write-Warning "Local Il2CppInterop clone at '$resolvedIl2CppDir' has uncommitted edits on branch '$($cloneState.Branch)'; fetched origin/$targetBranch only without touching working tree."
            }
            elseif ($cloneState.Branch -ne $targetBranch) {
                Write-Warning "Local Il2CppInterop clone at '$resolvedIl2CppDir' is on branch '$($cloneState.Branch)' (not '$targetBranch'); fetched origin/$targetBranch only."
            }
            else {
                & git -C $resolvedIl2CppDir merge --ff-only "origin/$targetBranch" --quiet
                if ($LASTEXITCODE -ne 0) {
                    Write-Warning "Fast-forward merge to origin/$targetBranch was not possible in '$resolvedIl2CppDir'; inspect branch history manually."
                }
            }
        }
    }

    # 2. Fetch live upstream signals (NuGet v3 + GitHub commits + Il2CppInterop/modules/wiki git trees + analyzers nupkg)
    $packageBaseUrl = Get-NuGetPackageBaseUrl -ServiceIndexUrl ([string]$nugetCfg.serviceIndexUrl) -RequestTimeoutSec $TimeoutSec
    $liveNuGet = @{}
    foreach ($pkg in @($effectiveNuGetPackages)) {
        $pkgId = [string]$pkg.id
        $lowerId = $pkgId.ToLowerInvariant()
        $indexUrl = "${packageBaseUrl}${lowerId}/index.json"
        $pkgIndex = Invoke-JsonApi -Uri $indexUrl -Kind "NuGet" -RequestTimeoutSec $TimeoutSec
        $versions = @((Get-OptionalPropertyValue -Object $pkgIndex -PropertyName "versions") | ForEach-Object { [string]$_ })
        $filterRegex = [string](Get-OptionalPropertyValue -Object $pkg -PropertyName "versionFilterRegex")
        $latest = Select-LatestNuGetVersion -Versions $versions -FilterRegex $filterRegex -PackageId $pkgId
        $liveNuGet[$pkgId] = $latest
    }

    $liveAnalyzersSurface = $null
    $analyzersSurfacePkgId = [string](Get-OptionalPropertyValue -Object $analyzersSurfaceCfg -PropertyName "packageId")
    if ([string]::IsNullOrWhiteSpace($analyzersSurfacePkgId)) {
        $analyzersSurfacePkgId = $analyzersPackageId
    }
    if ($liveNuGet.ContainsKey($analyzersSurfacePkgId)) {
        $liveAnalyzersVer = $liveNuGet[$analyzersSurfacePkgId]
        $analyzersPkgSpec = @($effectiveNuGetPackages | Where-Object { [string]$_.id -eq $analyzersSurfacePkgId } | Select-Object -First 1)
        $baseAnalyzersPkgVer = if ($analyzersPkgSpec.Count -gt 0) {
            [string](Get-OptionalPropertyValue -Object $analyzersPkgSpec[0] -PropertyName "latestVersion")
        }
        else {
            ""
        }
        $baseSurfaceVer = [string](Get-OptionalPropertyValue -Object $analyzersSurfaceCfg -PropertyName "version")
        $baseSurfaceReadmeSha = [string](Get-OptionalPropertyValue -Object $analyzersSurfaceCfg -PropertyName "readmeSha256")
        $baseSurfaceGameClassSha = [string](Get-OptionalPropertyValue -Object $analyzersSurfaceCfg -PropertyName "gameClassAttributesSha256")
        $baseSurfaceRulesCountRaw = Get-OptionalPropertyValue -Object $analyzersSurfaceCfg -PropertyName "rulesCount"
        $baseSurfaceRulesCount = if ($null -ne $baseSurfaceRulesCountRaw) { [int]$baseSurfaceRulesCountRaw } else { 0 }
        $baseSurfaceRulesAgg = [string](Get-OptionalPropertyValue -Object $analyzersSurfaceCfg -PropertyName "rulesAggregateSha256")
        $readmePathCfg = [string](Get-OptionalPropertyValue -Object $analyzersSurfaceCfg -PropertyName "readmePath")
        if ([string]::IsNullOrWhiteSpace($readmePathCfg)) { $readmePathCfg = "README.md" }
        $analyzerDllPathCfg = [string](Get-OptionalPropertyValue -Object $analyzersSurfaceCfg -PropertyName "analyzerDllPath")
        if ([string]::IsNullOrWhiteSpace($analyzerDllPathCfg)) { $analyzerDllPathCfg = "analyzers/dotnet/cs/SPTushonka.Analyzers.IL2CPP.dll" }

        $hasPinnedRulesOrFallback = ($baseSurfaceRulesCount -eq 0) -or (-not [string]::IsNullOrWhiteSpace($baseSurfaceRulesAgg))
        $analyzersSurfaceIsPinned = $analyzersSurfaceFromBaseline -and
            (-not [string]::IsNullOrWhiteSpace($baseSurfaceVer)) -and
            (-not [string]::IsNullOrWhiteSpace($baseSurfaceReadmeSha)) -and
            (-not [string]::IsNullOrWhiteSpace($baseSurfaceGameClassSha)) -and
            $hasPinnedRulesOrFallback

        $skipAnalyzersNupkgDownload = $CheckOnly.IsPresent -and
            $analyzersSurfaceIsPinned -and
            (-not [string]::IsNullOrWhiteSpace($baseAnalyzersPkgVer)) -and
            ($baseAnalyzersPkgVer -eq $liveAnalyzersVer) -and
            ($baseSurfaceVer -eq $liveAnalyzersVer)

        if ($skipAnalyzersNupkgDownload) {
            $liveAnalyzersSurface = [pscustomobject]@{
                PackageId                 = $analyzersSurfacePkgId
                Version                   = $liveAnalyzersVer
                ReadmePath                = $readmePathCfg
                ReadmeSha256              = $baseSurfaceReadmeSha.Trim().ToLowerInvariant()
                ReadmeParseFallback       = ($baseSurfaceRulesCount -eq 0)
                AnalyzerDllPath           = $analyzerDllPathCfg
                GameClassAttributesSha256 = $baseSurfaceGameClassSha.Trim().ToLowerInvariant()
                Rules                     = [ordered]@{}
                RulesCount                = $baseSurfaceRulesCount
                RulesAggregateSha256      = $baseSurfaceRulesAgg.Trim().ToLowerInvariant()
                DllRuleIds                = @()
                DllRuleIdsCount           = 0
                DllRuleIdsAggregateSha256 = ""
                DllInspectWarning         = $false
                SkippedDownload           = $true
                NupkgByteLength           = 0
            }
        }
        else {
            $nupkgBytes = Invoke-NuGetNupkgBytes `
                -PackageBaseUrl $packageBaseUrl `
                -PackageId $analyzersSurfacePkgId `
                -Version $liveAnalyzersVer `
                -MaxBytes 5242880 `
                -RequestTimeoutSec $TimeoutSec
            $liveAnalyzersSurface = Inspect-AnalyzersNupkgSurface `
                -NupkgBytes $nupkgBytes `
                -PackageId $analyzersSurfacePkgId `
                -Version $liveAnalyzersVer `
                -ReadmePath $readmePathCfg `
                -AnalyzerDllPath $analyzerDllPathCfg
        }
    }

    $liveGitHub = @{}
    foreach ($repoSpec in @($githubCfg.repos)) {
        $repoName = [string]$repoSpec.repo
        $branch = [string]$repoSpec.branch
        $escapedBranch = [System.Uri]::EscapeDataString($branch)
        $commitUrl = "https://api.github.com/repos/$repoName/commits/$escapedBranch"
        $commitResp = Invoke-JsonApi -Uri $commitUrl -Kind "GitHub" -RequestTimeoutSec $TimeoutSec
        $sha = [string](Get-OptionalPropertyValue -Object $commitResp -PropertyName "sha")
        if ($sha -notmatch '^[0-9a-fA-F]{40}$') {
            throw "GitHub commit response for '$repoName@$branch' returned invalid SHA '$sha'."
        }

        $commitObj = Get-OptionalPropertyValue -Object $commitResp -PropertyName "commit"
        $committerObj = Get-OptionalPropertyValue -Object $commitObj -PropertyName "committer"
        $rawMessage = [string](Get-OptionalPropertyValue -Object $commitObj -PropertyName "message")
        $subject = (($rawMessage -split "`r?`n")[0]).Trim()
        $dateUtc = Format-IsoUtc (Get-OptionalPropertyValue -Object $committerObj -PropertyName "date")

        $liveGitHub[$repoName] = [pscustomobject]@{
            Repo          = $repoName
            Branch        = $branch
            HeadSha       = $sha.ToLowerInvariant()
            CommitDateUtc = $dateUtc
            CommitSubject = $subject
        }
    }

    $surfaceRepo = [string]$surfacesCfg.repo
    if (-not $liveGitHub.ContainsKey($surfaceRepo)) {
        throw "Baseline il2cppInteropSurfaces.repo '$surfaceRepo' is not present in github.repos."
    }

    $surfaceHeadSha = $liveGitHub[$surfaceRepo].HeadSha
    $treeUrl = "https://api.github.com/repos/$surfaceRepo/git/trees/${surfaceHeadSha}?recursive=1"
    $treeResp = Invoke-JsonApi -Uri $treeUrl -Kind "GitHub" -RequestTimeoutSec $TimeoutSec
    if ([bool](Get-OptionalPropertyValue -Object $treeResp -PropertyName "truncated")) {
        throw "GitHub git tree response for '$surfaceRepo@$surfaceHeadSha' was truncated; cannot safely verify generator passes."
    }

    $treeEntries = @(Get-OptionalPropertyValue -Object $treeResp -PropertyName "tree")
    if ($treeEntries.Count -eq 0) {
        throw "GitHub git tree response for '$surfaceRepo@$surfaceHeadSha' returned zero entries."
    }

    $sptAddPath = [string]$surfacesCfg.sptAdditionsPath
    $sptAddEntry = $treeEntries | Where-Object { $_.type -eq "blob" -and $_.path -eq $sptAddPath } | Select-Object -First 1
    if ($null -eq $sptAddEntry -or [string]$sptAddEntry.sha -notmatch '^[0-9a-fA-F]{40}$') {
        throw "Could not locate blob '$sptAddPath' in '$surfaceRepo@$surfaceHeadSha'."
    }
    $liveSptAddSha = ([string]$sptAddEntry.sha).ToLowerInvariant()

    $passesPrefix = [string]$surfacesCfg.passesDirectoryPrefix
    $livePassesSurface = Get-TreeCsBlobsMap `
        -TreeEntries $treeEntries `
        -DirectoryPrefixes @($passesPrefix) `
        -ContextLabel "'$surfaceRepo@$surfaceHeadSha'" `
        -StripSinglePrefix

    $commonPrefix = [string](Get-OptionalPropertyValue -Object $surfacesCfg -PropertyName "commonDirectoryPrefix")
    $liveCommonSurface = $null
    if (-not [string]::IsNullOrWhiteSpace($commonPrefix)) {
        $liveCommonSurface = Get-TreeCsBlobsMap `
            -TreeEntries $treeEntries `
            -DirectoryPrefixes @($commonPrefix) `
            -ContextLabel "'$surfaceRepo@$surfaceHeadSha'" `
            -StripSinglePrefix
    }

    $harmonyPrefix = [string](Get-OptionalPropertyValue -Object $surfacesCfg -PropertyName "harmonySupportDirectoryPrefix")
    $liveHarmonySurface = $null
    if (-not [string]::IsNullOrWhiteSpace($harmonyPrefix)) {
        $liveHarmonySurface = Get-TreeCsBlobsMap `
            -TreeEntries $treeEntries `
            -DirectoryPrefixes @($harmonyPrefix) `
            -ContextLabel "'$surfaceRepo@$surfaceHeadSha'" `
            -StripSinglePrefix
    }

    $injectionPrefix = [string](Get-OptionalPropertyValue -Object $surfacesCfg -PropertyName "runtimeInjectionDirectoryPrefix")
    $liveInjectionSurface = $null
    if (-not [string]::IsNullOrWhiteSpace($injectionPrefix)) {
        $liveInjectionSurface = Get-TreeCsBlobsMap `
            -TreeEntries $treeEntries `
            -DirectoryPrefixes @($injectionPrefix) `
            -ContextLabel "'$surfaceRepo@$surfaceHeadSha'" `
            -StripSinglePrefix
    }

    $runtimeCorePrefix = [string](Get-OptionalPropertyValue -Object $surfacesCfg -PropertyName "runtimeCoreDirectoryPrefix")
    $liveRuntimeCoreSurface = $null
    if (-not [string]::IsNullOrWhiteSpace($runtimeCorePrefix)) {
        $liveRuntimeCoreSurface = Get-TreeCsBlobsMap `
            -TreeEntries $treeEntries `
            -DirectoryPrefixes @($runtimeCorePrefix) `
            -ContextLabel "'$surfaceRepo@$surfaceHeadSha'" `
            -StripSinglePrefix
    }

    $runtimeInteropTypesPrefix = [string](Get-OptionalPropertyValue -Object $surfacesCfg -PropertyName "runtimeInteropTypesDirectoryPrefix")
    $liveRuntimeInteropTypesSurface = $null
    if (-not [string]::IsNullOrWhiteSpace($runtimeInteropTypesPrefix)) {
        $liveRuntimeInteropTypesSurface = Get-TreeCsBlobsMap `
            -TreeEntries $treeEntries `
            -DirectoryPrefixes @($runtimeInteropTypesPrefix) `
            -ContextLabel "'$surfaceRepo@$surfaceHeadSha'" `
            -StripSinglePrefix
    }

    $managedArgsPath = [string](Get-OptionalPropertyValue -Object $surfacesCfg -PropertyName "runtimeManagedArgumentsPath")
    $liveManagedArgsSha = $null
    if (-not [string]::IsNullOrWhiteSpace($managedArgsPath)) {
        $managedArgsEntry = $treeEntries | Where-Object { $_.type -eq "blob" -and $_.path -eq $managedArgsPath } | Select-Object -First 1
        if ($null -eq $managedArgsEntry -or [string]$managedArgsEntry.sha -notmatch '^[0-9a-fA-F]{40}$') {
            throw "Could not locate blob '$managedArgsPath' in '$surfaceRepo@$surfaceHeadSha'."
        }
        $liveManagedArgsSha = ([string]$managedArgsEntry.sha).ToLowerInvariant()
    }

    $liveBepInXdxSurface = $null
    $bepInXdxSurfaceRepo = $null
    $bepInXdxWatchedPrefixes = @()
    if ($null -ne $bepInXdxSurfacesCfg) {
        $bepInXdxSurfaceRepo = [string]$bepInXdxSurfacesCfg.repo
        if (-not $liveGitHub.ContainsKey($bepInXdxSurfaceRepo)) {
            throw "Baseline bepInXdxSurfaces.repo '$bepInXdxSurfaceRepo' is not present in github.repos."
        }
        $bepInXdxHeadSha = $liveGitHub[$bepInXdxSurfaceRepo].HeadSha
        $bepInXdxTreeUrl = "https://api.github.com/repos/$bepInXdxSurfaceRepo/git/trees/${bepInXdxHeadSha}?recursive=1"
        $bepInXdxTreeResp = Invoke-JsonApi -Uri $bepInXdxTreeUrl -Kind "GitHub" -RequestTimeoutSec $TimeoutSec
        if ([bool](Get-OptionalPropertyValue -Object $bepInXdxTreeResp -PropertyName "truncated")) {
            throw "GitHub git tree response for '$bepInXdxSurfaceRepo@$bepInXdxHeadSha' was truncated; cannot safely verify BepInXDX surfaces."
        }
        $bepInXdxTreeEntries = @(Get-OptionalPropertyValue -Object $bepInXdxTreeResp -PropertyName "tree")
        if ($bepInXdxTreeEntries.Count -eq 0) {
            throw "GitHub git tree response for '$bepInXdxSurfaceRepo@$bepInXdxHeadSha' returned zero entries."
        }
        $bepInXdxWatchedPrefixes = @((Get-OptionalPropertyValue -Object $bepInXdxSurfacesCfg -PropertyName "watchedPrefixes") | ForEach-Object { [string]$_ })
        $liveBepInXdxSurface = Get-TreeCsBlobsMap `
            -TreeEntries $bepInXdxTreeEntries `
            -DirectoryPrefixes $bepInXdxWatchedPrefixes `
            -ContextLabel "'$bepInXdxSurfaceRepo@$bepInXdxHeadSha'" `
            -StripSinglePrefix
    }

    $liveModulesSurface = $null
    $modulesSurfaceRepo = $null
    $modulesWatchedPrefixes = @()
    if ($null -ne $modulesSurfacesCfg) {
        $modulesSurfaceRepo = [string]$modulesSurfacesCfg.repo
        if (-not $liveGitHub.ContainsKey($modulesSurfaceRepo)) {
            throw "Baseline modulesSurfaces.repo '$modulesSurfaceRepo' is not present in github.repos."
        }
        $modulesHeadSha = $liveGitHub[$modulesSurfaceRepo].HeadSha
        $modulesTreeUrl = "https://api.github.com/repos/$modulesSurfaceRepo/git/trees/${modulesHeadSha}?recursive=1"
        $modulesTreeResp = Invoke-JsonApi -Uri $modulesTreeUrl -Kind "GitHub" -RequestTimeoutSec $TimeoutSec
        if ([bool](Get-OptionalPropertyValue -Object $modulesTreeResp -PropertyName "truncated")) {
            throw "GitHub git tree response for '$modulesSurfaceRepo@$modulesHeadSha' was truncated; cannot safely verify modules surfaces."
        }
        $modulesTreeEntries = @(Get-OptionalPropertyValue -Object $modulesTreeResp -PropertyName "tree")
        if ($modulesTreeEntries.Count -eq 0) {
            throw "GitHub git tree response for '$modulesSurfaceRepo@$modulesHeadSha' returned zero entries."
        }
        $modulesWatchedPrefixes = @((Get-OptionalPropertyValue -Object $modulesSurfacesCfg -PropertyName "watchedPrefixes") | ForEach-Object { [string]$_ })
        $liveModulesSurface = Get-TreeCsBlobsMap `
            -TreeEntries $modulesTreeEntries `
            -DirectoryPrefixes $modulesWatchedPrefixes `
            -ContextLabel "'$modulesSurfaceRepo@$modulesHeadSha'"
    }

    # Resolve SP-Tushonka/wiki commit -> git tree directly without adding it to github.repos
    # (keeps wiki strictly in RuleSurface with zero EcosystemChatter rows).
    $liveWikiSurface = $null
    $wikiRepo = [string](Get-OptionalPropertyValue -Object $wikiSurfacesCfg -PropertyName "repo")
    $wikiBranch = [string](Get-OptionalPropertyValue -Object $wikiSurfacesCfg -PropertyName "branch")
    $wikiWatchedPaths = @((Get-OptionalPropertyValue -Object $wikiSurfacesCfg -PropertyName "watchedPaths") | Where-Object { -not [string]::IsNullOrWhiteSpace([string]$_) } | ForEach-Object { [string]$_ })
    if (-not [string]::IsNullOrWhiteSpace($wikiRepo) -and -not [string]::IsNullOrWhiteSpace($wikiBranch) -and $wikiWatchedPaths.Count -gt 0) {
        $escapedWikiBranch = [System.Uri]::EscapeDataString($wikiBranch)
        $wikiCommitUrl = "https://api.github.com/repos/$wikiRepo/commits/$escapedWikiBranch"
        $wikiCommitResp = Invoke-JsonApi -Uri $wikiCommitUrl -Kind "GitHub" -RequestTimeoutSec $TimeoutSec
        $wikiHeadSha = [string](Get-OptionalPropertyValue -Object $wikiCommitResp -PropertyName "sha")
        if ($wikiHeadSha -notmatch '^[0-9a-fA-F]{40}$') {
            throw "GitHub commit response for '$wikiRepo@$wikiBranch' returned invalid SHA '$wikiHeadSha'."
        }
        $wikiHeadSha = $wikiHeadSha.ToLowerInvariant()

        $wikiTreeUrl = "https://api.github.com/repos/$wikiRepo/git/trees/${wikiHeadSha}?recursive=1"
        $wikiTreeResp = Invoke-JsonApi -Uri $wikiTreeUrl -Kind "GitHub" -RequestTimeoutSec $TimeoutSec
        if ([bool](Get-OptionalPropertyValue -Object $wikiTreeResp -PropertyName "truncated")) {
            throw "GitHub git tree response for '$wikiRepo@$wikiHeadSha' was truncated; cannot safely verify wiki surfaces."
        }
        $wikiTreeEntries = @(Get-OptionalPropertyValue -Object $wikiTreeResp -PropertyName "tree")
        if ($wikiTreeEntries.Count -eq 0) {
            throw "GitHub git tree response for '$wikiRepo@$wikiHeadSha' returned zero entries."
        }
        $liveWikiSurface = Get-TreeExactBlobsMap `
            -TreeEntries $wikiTreeEntries `
            -ExactPaths $wikiWatchedPaths `
            -ContextLabel "'$wikiRepo@$wikiHeadSha'" `
            -RequireAll:$WriteBaseline.IsPresent
    }

    # Optional -WriteBaseline updates tools/upstream-baseline.json with freshly fetched upstream state
    if ($WriteBaseline) {
        $newPackages = @()
        foreach ($pkg in @($effectiveNuGetPackages)) {
            $newPackages += [ordered]@{
                id                 = [string]$pkg.id
                versionFilterRegex = (Get-OptionalPropertyValue -Object $pkg -PropertyName "versionFilterRegex")
                latestVersion      = $liveNuGet[[string]$pkg.id]
                localRelativePath  = (Get-OptionalPropertyValue -Object $pkg -PropertyName "localRelativePath")
                localCompareMode   = (Get-OptionalPropertyValue -Object $pkg -PropertyName "localCompareMode")
                linkedGitHubRepo   = (Get-OptionalPropertyValue -Object $pkg -PropertyName "linkedGitHubRepo")
                impact             = [string]$pkg.impact
            }
        }

        $newRepos = @()
        foreach ($repoSpec in @($githubCfg.repos)) {
            $liveR = $liveGitHub[[string]$repoSpec.repo]
            $entry = [ordered]@{
                repo          = $liveR.Repo
                branch        = $liveR.Branch
                headSha       = $liveR.HeadSha
                commitDateUtc = $liveR.CommitDateUtc
                commitSubject = $liveR.CommitSubject
            }
            $corpusEntryId = Get-OptionalPropertyValue -Object $repoSpec -PropertyName "corpusEntryId"
            if (-not [string]::IsNullOrWhiteSpace([string]$corpusEntryId)) {
                $entry["corpusEntryId"] = [string]$corpusEntryId
            }
            $entry["impact"] = [string]$repoSpec.impact
            $newRepos += $entry
        }

        $updatedIl2CppSurfaces = [ordered]@{
            repo                  = $surfaceRepo
            branch                = [string]$surfacesCfg.branch
            sptAdditionsPath      = $sptAddPath
            sptAdditionsBlobSha   = $liveSptAddSha
            passesDirectoryPrefix = $passesPrefix
            passesCount           = $livePassesSurface.Count
            passesAggregateSha256 = $livePassesSurface.AggregateSha256
            passes                = $livePassesSurface.Files
        }
        if ($null -ne $liveCommonSurface) {
            $updatedIl2CppSurfaces["commonDirectoryPrefix"] = $commonPrefix
            $updatedIl2CppSurfaces["commonCount"] = $liveCommonSurface.Count
            $updatedIl2CppSurfaces["commonAggregateSha256"] = $liveCommonSurface.AggregateSha256
            $updatedIl2CppSurfaces["common"] = $liveCommonSurface.Files
        }
        if ($null -ne $liveHarmonySurface) {
            $updatedIl2CppSurfaces["harmonySupportDirectoryPrefix"] = $harmonyPrefix
            $updatedIl2CppSurfaces["harmonySupportCount"] = $liveHarmonySurface.Count
            $updatedIl2CppSurfaces["harmonySupportAggregateSha256"] = $liveHarmonySurface.AggregateSha256
            $updatedIl2CppSurfaces["harmonySupport"] = $liveHarmonySurface.Files
        }
        if ($null -ne $liveInjectionSurface) {
            $updatedIl2CppSurfaces["runtimeInjectionDirectoryPrefix"] = $injectionPrefix
            $updatedIl2CppSurfaces["runtimeInjectionCount"] = $liveInjectionSurface.Count
            $updatedIl2CppSurfaces["runtimeInjectionAggregateSha256"] = $liveInjectionSurface.AggregateSha256
            $updatedIl2CppSurfaces["runtimeInjection"] = $liveInjectionSurface.Files
        }
        if ($null -ne $liveRuntimeCoreSurface) {
            $updatedIl2CppSurfaces["runtimeCoreDirectoryPrefix"] = $runtimeCorePrefix
            $updatedIl2CppSurfaces["runtimeCoreCount"] = $liveRuntimeCoreSurface.Count
            $updatedIl2CppSurfaces["runtimeCoreAggregateSha256"] = $liveRuntimeCoreSurface.AggregateSha256
            $updatedIl2CppSurfaces["runtimeCore"] = $liveRuntimeCoreSurface.Files
        }
        if ($null -ne $liveRuntimeInteropTypesSurface) {
            $updatedIl2CppSurfaces["runtimeInteropTypesDirectoryPrefix"] = $runtimeInteropTypesPrefix
            $updatedIl2CppSurfaces["runtimeInteropTypesCount"] = $liveRuntimeInteropTypesSurface.Count
            $updatedIl2CppSurfaces["runtimeInteropTypesAggregateSha256"] = $liveRuntimeInteropTypesSurface.AggregateSha256
            $updatedIl2CppSurfaces["runtimeInteropTypes"] = $liveRuntimeInteropTypesSurface.Files
        }
        if ($null -ne $liveManagedArgsSha) {
            $updatedIl2CppSurfaces["runtimeManagedArgumentsPath"] = $managedArgsPath
            $updatedIl2CppSurfaces["runtimeManagedArgumentsBlobSha"] = $liveManagedArgsSha
        }

        $updatedBaseline = [ordered]@{
            schemaVersion         = 1
            capturedAtUtc         = [DateTimeOffset]::UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ")
            description           = [string]$baseline.description
            nuget                 = [ordered]@{
                serviceIndexUrl = [string]$nugetCfg.serviceIndexUrl
                packages        = $newPackages
            }
            github                = [ordered]@{
                repos = $newRepos
            }
            il2cppInteropSurfaces = $updatedIl2CppSurfaces
        }
        if ($null -ne $liveModulesSurface) {
            $updatedBaseline["modulesSurfaces"] = [ordered]@{
                repo                 = $modulesSurfaceRepo
                branch               = [string]$modulesSurfacesCfg.branch
                watchedPrefixes      = $modulesWatchedPrefixes
                filesCount           = $liveModulesSurface.Count
                filesAggregateSha256 = $liveModulesSurface.AggregateSha256
                files                = $liveModulesSurface.Files
            }
        }
        if ($null -ne $liveBepInXdxSurface) {
            $updatedBaseline["bepInXdxSurfaces"] = [ordered]@{
                repo                 = $bepInXdxSurfaceRepo
                branch               = [string]$bepInXdxSurfacesCfg.branch
                watchedPrefixes      = $bepInXdxWatchedPrefixes
                filesCount           = $liveBepInXdxSurface.Count
                filesAggregateSha256 = $liveBepInXdxSurface.AggregateSha256
                files                = $liveBepInXdxSurface.Files
            }
        }
        if ($null -ne $liveAnalyzersSurface) {
            $updatedBaseline["analyzersSurface"] = [ordered]@{
                packageId                 = $liveAnalyzersSurface.PackageId
                version                   = $liveAnalyzersSurface.Version
                readmePath                = $liveAnalyzersSurface.ReadmePath
                readmeSha256              = $liveAnalyzersSurface.ReadmeSha256
                analyzerDllPath           = $liveAnalyzersSurface.AnalyzerDllPath
                gameClassAttributesSha256 = $liveAnalyzersSurface.GameClassAttributesSha256
                rulesCount                = $liveAnalyzersSurface.RulesCount
                rulesAggregateSha256      = $liveAnalyzersSurface.RulesAggregateSha256
                rules                     = $liveAnalyzersSurface.Rules
                dllRuleIdsCount           = $liveAnalyzersSurface.DllRuleIdsCount
                dllRuleIdsAggregateSha256 = $liveAnalyzersSurface.DllRuleIdsAggregateSha256
                dllRuleIds                = $liveAnalyzersSurface.DllRuleIds
            }
        }
        if ($null -ne $liveWikiSurface) {
            $updatedBaseline["wikiSurfaces"] = [ordered]@{
                repo                 = $wikiRepo
                branch               = $wikiBranch
                watchedPaths         = $wikiWatchedPaths
                filesCount           = $liveWikiSurface.Count
                filesAggregateSha256 = $liveWikiSurface.AggregateSha256
                files                = $liveWikiSurface.Files
            }
        }

        $updatedBaseline | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $BaselinePath -Encoding UTF8
        Write-Host "Updated upstream baseline at '$BaselinePath'."
        $baseline = Get-Content -LiteralPath $BaselinePath -Raw -Encoding UTF8 | ConvertFrom-Json
        $nugetCfg = $baseline.nuget
        $effectiveNuGetPackages = @($nugetCfg.packages)
        $githubCfg = $baseline.github
        $surfacesCfg = $baseline.il2cppInteropSurfaces
        $modulesSurfacesCfg = Get-OptionalPropertyValue -Object $baseline -PropertyName "modulesSurfaces"
        $bepInXdxSurfacesCfg = Get-OptionalPropertyValue -Object $baseline -PropertyName "bepInXdxSurfaces"
        $rawAnalyzersSurfaceCfg = Get-OptionalPropertyValue -Object $baseline -PropertyName "analyzersSurface"
        $analyzersSurfaceFromBaseline = ($null -ne $rawAnalyzersSurfaceCfg)
        if ($analyzersSurfaceFromBaseline) { $analyzersSurfaceCfg = $rawAnalyzersSurfaceCfg }
        $rawWikiSurfacesCfg = Get-OptionalPropertyValue -Object $baseline -PropertyName "wikiSurfaces"
        if ($null -ne $rawWikiSurfacesCfg) { $wikiSurfacesCfg = $rawWikiSurfacesCfg }
    }

    # 3. Compare live upstream vs baseline + optional local environment parity
    $rows = [System.Collections.Generic.List[object]]::new()

    # 3a. Upstream NuGet vs baseline
    foreach ($pkg in @($effectiveNuGetPackages)) {
        $pkgId = [string]$pkg.id
        $expectedVer = [string](Get-OptionalPropertyValue -Object $pkg -PropertyName "latestVersion")
        $observedVer = $liveNuGet[$pkgId]
        $isMatch = (-not [string]::IsNullOrWhiteSpace($expectedVer)) -and ($expectedVer -eq $observedVer)
        $expectedDisplay = if ([string]::IsNullOrWhiteSpace($expectedVer)) { "<unpinned>" } else { $expectedVer }
        Add-CheckRow -Rows $rows `
            -Scope "Upstream" `
            -Category (Get-NuGetDriftCategory -PackageId $pkgId) `
            -Signal "NuGet:$pkgId" `
            -Expected $expectedDisplay `
            -Observed $observedVer `
            -Status $(if ($isMatch) { "UP_TO_DATE" } else { "DRIFT_DETECTED" }) `
            -Action $(if ($isMatch) { "None" } else { "Review $($pkg.impact); refresh baseline" })
    }

    # 3b. Upstream GitHub HEADs vs baseline
    foreach ($repoSpec in @($githubCfg.repos)) {
        $repoName = [string]$repoSpec.repo
        $branch = [string]$repoSpec.branch
        $expectedSha = ([string]$repoSpec.headSha).ToLowerInvariant()
        $liveR = $liveGitHub[$repoName]
        $isMatch = ($expectedSha -eq $liveR.HeadSha)
        $obsLabel = "$(Format-ShortSha $liveR.HeadSha) ($(Format-Truncated -Text $liveR.CommitSubject -MaxLength 36))"
        Add-CheckRow -Rows $rows `
            -Scope "Upstream" `
            -Category "EcosystemChatter" `
            -Signal "GitHub:$repoName@$branch" `
            -Expected (Format-ShortSha $expectedSha) `
            -Observed $obsLabel `
            -Status $(if ($isMatch) { "UP_TO_DATE" } else { "DRIFT_DETECTED" }) `
            -Action $(if ($isMatch) { "None" } else { "Review $($repoSpec.impact); refresh baseline" })
    }

    # 3c. Upstream Il2CppInterop rule-relevant surfaces vs baseline
    $baseSptAddSha = ([string]$surfacesCfg.sptAdditionsBlobSha).ToLowerInvariant()
    $sptAddMatch = ($baseSptAddSha -eq $liveSptAddSha)
    Add-CheckRow -Rows $rows `
        -Scope "Upstream" `
        -Category "RuleSurface" `
        -Signal "Il2CppInterop:SPT-Additions.md" `
        -Expected (Format-ShortSha $baseSptAddSha) `
        -Observed (Format-ShortSha $liveSptAddSha) `
        -Status $(if ($sptAddMatch) { "UP_TO_DATE" } else { "DRIFT_DETECTED" }) `
        -Action $(if ($sptAddMatch) { "None" } else { "Review doctor rules (SPT-Additions.md changed)" })

    Add-BlobMapDriftRow `
        -Rows $rows `
        -Signal "Il2CppInterop:Generator/Passes" `
        -ActionOnDrift "Review doctor rules (generator passes changed)" `
        -BaselineFilesObj (Get-OptionalPropertyValue -Object $surfacesCfg -PropertyName "passes") `
        -BaselineCount ([int]$surfacesCfg.passesCount) `
        -BaselineAggregateSha ([string]$surfacesCfg.passesAggregateSha256) `
        -LiveSurface $livePassesSurface

    if ($null -ne $liveCommonSurface) {
        Add-BlobMapDriftRow `
            -Rows $rows `
            -Signal "Il2CppInterop:Common" `
            -ActionOnDrift "Review attributes/MethodAddressToToken/Il2CppInteropUtils rules (Common changed)" `
            -BaselineFilesObj (Get-OptionalPropertyValue -Object $surfacesCfg -PropertyName "common") `
            -BaselineCount ([int](Get-OptionalPropertyValue -Object $surfacesCfg -PropertyName "commonCount")) `
            -BaselineAggregateSha ([string](Get-OptionalPropertyValue -Object $surfacesCfg -PropertyName "commonAggregateSha256")) `
            -LiveSurface $liveCommonSurface
    }

    if ($null -ne $liveHarmonySurface) {
        Add-BlobMapDriftRow `
            -Rows $rows `
            -Signal "Il2CppInterop:HarmonySupport" `
            -ActionOnDrift "Review detour/SharedBodyGuard rules (HarmonySupport changed)" `
            -BaselineFilesObj (Get-OptionalPropertyValue -Object $surfacesCfg -PropertyName "harmonySupport") `
            -BaselineCount ([int](Get-OptionalPropertyValue -Object $surfacesCfg -PropertyName "harmonySupportCount")) `
            -BaselineAggregateSha ([string](Get-OptionalPropertyValue -Object $surfacesCfg -PropertyName "harmonySupportAggregateSha256")) `
            -LiveSurface $liveHarmonySurface
    }

    if ($null -ne $liveInjectionSurface) {
        Add-BlobMapDriftRow `
            -Rows $rows `
            -Signal "Il2CppInterop:Runtime/Injection" `
            -ActionOnDrift "Review ClassInjector/attribute rules (Runtime/Injection changed)" `
            -BaselineFilesObj (Get-OptionalPropertyValue -Object $surfacesCfg -PropertyName "runtimeInjection") `
            -BaselineCount ([int](Get-OptionalPropertyValue -Object $surfacesCfg -PropertyName "runtimeInjectionCount")) `
            -BaselineAggregateSha ([string](Get-OptionalPropertyValue -Object $surfacesCfg -PropertyName "runtimeInjectionAggregateSha256")) `
            -LiveSurface $liveInjectionSurface
    }

    if ($null -ne $liveRuntimeCoreSurface) {
        Add-BlobMapDriftRow `
            -Rows $rows `
            -Signal "Il2CppInterop:Runtime/Runtime" `
            -ActionOnDrift "Review wrapper-resolution/Il2CppObjectPool rules (Runtime/Runtime changed)" `
            -BaselineFilesObj (Get-OptionalPropertyValue -Object $surfacesCfg -PropertyName "runtimeCore") `
            -BaselineCount ([int](Get-OptionalPropertyValue -Object $surfacesCfg -PropertyName "runtimeCoreCount")) `
            -BaselineAggregateSha ([string](Get-OptionalPropertyValue -Object $surfacesCfg -PropertyName "runtimeCoreAggregateSha256")) `
            -LiveSurface $liveRuntimeCoreSurface
    }

    if ($null -ne $liveRuntimeInteropTypesSurface) {
        Add-BlobMapDriftRow `
            -Rows $rows `
            -Signal "Il2CppInterop:Runtime/InteropTypes" `
            -ActionOnDrift "Review Il2CppObjectBase/Array/Field rules (Runtime/InteropTypes changed)" `
            -BaselineFilesObj (Get-OptionalPropertyValue -Object $surfacesCfg -PropertyName "runtimeInteropTypes") `
            -BaselineCount ([int](Get-OptionalPropertyValue -Object $surfacesCfg -PropertyName "runtimeInteropTypesCount")) `
            -BaselineAggregateSha ([string](Get-OptionalPropertyValue -Object $surfacesCfg -PropertyName "runtimeInteropTypesAggregateSha256")) `
            -LiveSurface $liveRuntimeInteropTypesSurface
    }

    if ($null -ne $liveManagedArgsSha) {
        $baseManagedArgsSha = ([string](Get-OptionalPropertyValue -Object $surfacesCfg -PropertyName "runtimeManagedArgumentsBlobSha")).ToLowerInvariant()
        $managedArgsMatch = (-not [string]::IsNullOrWhiteSpace($baseManagedArgsSha)) -and ($baseManagedArgsSha -eq $liveManagedArgsSha)
        Add-CheckRow -Rows $rows `
            -Scope "Upstream" `
            -Category "RuleSurface" `
            -Signal "Il2CppInterop:ManagedArguments.cs" `
            -Expected $(if ([string]::IsNullOrWhiteSpace($baseManagedArgsSha)) { "<unpinned>" } else { Format-ShortSha $baseManagedArgsSha }) `
            -Observed (Format-ShortSha $liveManagedArgsSha) `
            -Status $(if ($managedArgsMatch) { "UP_TO_DATE" } else { "DRIFT_DETECTED" }) `
            -Action $(if ($managedArgsMatch) { "None" } else { "Review managed-argument/coroutine marshaling rules (ManagedArguments.cs changed)" })
    }

    if ($null -ne $liveModulesSurface) {
        Add-BlobMapDriftRow `
            -Rows $rows `
            -Signal "modules:PrePatch+Reflection" `
            -ActionOnDrift "Review PrePatch/MainThread/ModulePatch rules (SP-Tushonka/modules changed)" `
            -BaselineFilesObj (Get-OptionalPropertyValue -Object $modulesSurfacesCfg -PropertyName "files") `
            -BaselineCount ([int](Get-OptionalPropertyValue -Object $modulesSurfacesCfg -PropertyName "filesCount")) `
            -BaselineAggregateSha ([string](Get-OptionalPropertyValue -Object $modulesSurfacesCfg -PropertyName "filesAggregateSha256")) `
            -LiveSurface $liveModulesSurface
    }

    if ($null -ne $liveBepInXdxSurface) {
        Add-BlobMapDriftRow `
            -Rows $rows `
            -Signal "BepInXDX:BepInEx.Unity.IL2CPP" `
            -ActionOnDrift "Review BasePlugin/Chainloader/interop-loading rules (SP-Tushonka/BepInXDX changed)" `
            -BaselineFilesObj (Get-OptionalPropertyValue -Object $bepInXdxSurfacesCfg -PropertyName "files") `
            -BaselineCount ([int](Get-OptionalPropertyValue -Object $bepInXdxSurfacesCfg -PropertyName "filesCount")) `
            -BaselineAggregateSha ([string](Get-OptionalPropertyValue -Object $bepInXdxSurfacesCfg -PropertyName "filesAggregateSha256")) `
            -LiveSurface $liveBepInXdxSurface
    }

    if ($null -ne $liveAnalyzersSurface) {
        Add-AnalyzersSurfaceDriftRows `
            -Rows $rows `
            -BaselineSurfaceCfg $analyzersSurfaceCfg `
            -BaselineWasPinned $analyzersSurfaceFromBaseline `
            -LiveSurface $liveAnalyzersSurface
    }

    if ($null -ne $liveWikiSurface) {
        $baseWikiCountRaw = Get-OptionalPropertyValue -Object $wikiSurfacesCfg -PropertyName "filesCount"
        $baseWikiCount = if ($null -ne $baseWikiCountRaw) { [int]$baseWikiCountRaw } else { 0 }
        Add-BlobMapDriftRow `
            -Rows $rows `
            -Signal "Wiki:$wikiRepo" `
            -ActionOnDrift "Review SPT 5.0 wiki guidance (NuGet/IL2CPP/porting pages changed)" `
            -BaselineFilesObj (Get-OptionalPropertyValue -Object $wikiSurfacesCfg -PropertyName "files") `
            -BaselineCount $baseWikiCount `
            -BaselineAggregateSha ([string](Get-OptionalPropertyValue -Object $wikiSurfacesCfg -PropertyName "filesAggregateSha256")) `
            -LiveSurface $liveWikiSurface
    }

    # 3d. Local $env:SPT_DIR / $env:SPT5_DIR binary parity vs live upstream
    if ($null -eq $resolvedSpt5Dir) {
        Add-CheckRow -Rows $rows `
            -Scope "Local" `
            -Category "Local" `
            -Signal "Local:SPT_DIR binaries" `
            -Expected "Live upstream" `
            -Observed "<unset>" `
            -Status "SKIPPED" `
            -Action "Set `$env:SPT_DIR (or `$env:SPT5_DIR) or pass -SptDir/-Spt5Dir to check local SPT 5.0 DLLs"
    }
    else {
        foreach ($pkg in @($effectiveNuGetPackages)) {
            $relPath = [string](Get-OptionalPropertyValue -Object $pkg -PropertyName "localRelativePath")
            $compareMode = [string](Get-OptionalPropertyValue -Object $pkg -PropertyName "localCompareMode")
            if ([string]::IsNullOrWhiteSpace($relPath) -or $compareMode -eq "none") {
                continue
            }

            $pkgId = [string]$pkg.id
            $liveVer = $liveNuGet[$pkgId]
            $linkedRepo = [string](Get-OptionalPropertyValue -Object $pkg -PropertyName "linkedGitHubRepo")
            $linkedHead = if (-not [string]::IsNullOrWhiteSpace($linkedRepo) -and $liveGitHub.ContainsKey($linkedRepo)) {
                $liveGitHub[$linkedRepo].HeadSha
            }
            else {
                $null
            }
            $expectedCommitSha = $linkedHead
            $nuspecCommit = $null
            if ($compareMode -in @("nugetAndGitCommit", "gitCommit")) {
                $nuspecCommit = Get-NuGetPackageCommitSha -PackageBaseUrl $packageBaseUrl -PackageId $pkgId -Version $liveVer -RequestTimeoutSec $TimeoutSec
                if (-not [string]::IsNullOrWhiteSpace($nuspecCommit)) {
                    $expectedCommitSha = $nuspecCommit
                }
            }

            $fullBinPath = Join-Path $resolvedSpt5Dir $relPath
            $binInfo = Get-LocalBinaryVersionInfo -FilePath $fullBinPath
            if ($null -eq $binInfo) {
                Add-CheckRow -Rows $rows `
                    -Scope "Local" `
                    -Category "Local" `
                    -Signal "Local:$pkgId" `
                    -Expected $liveVer `
                    -Observed "missing ($relPath)" `
                    -Status "DRIFT_DETECTED" `
                    -Action "Verify local SPT 5.0 install ($relPath missing)"
                continue
            }

            $localMatch = $false
            $expectedLabel = $liveVer
            $observedLabel = if (-not [string]::IsNullOrWhiteSpace($binInfo.ProductVersion)) { $binInfo.ProductVersion } else { [string]$binInfo.Version }

            switch ($compareMode) {
                "nugetAndGitCommit" {
                    $verOk = ($binInfo.Version -eq $liveVer)
                    $matchesNuspecSha = (-not [string]::IsNullOrWhiteSpace($nuspecCommit)) -and (Test-ShaPrefixMatch -ShaA $binInfo.CommitSha -ShaB $nuspecCommit)
                    $matchesLinkedHeadSha = (-not [string]::IsNullOrWhiteSpace($linkedHead)) -and (Test-ShaPrefixMatch -ShaA $binInfo.CommitSha -ShaB $linkedHead)
                    $hasExpectedSha = (-not [string]::IsNullOrWhiteSpace($nuspecCommit)) -or (-not [string]::IsNullOrWhiteSpace($linkedHead))
                    $shaOk = if ($hasExpectedSha -and -not [string]::IsNullOrWhiteSpace($binInfo.CommitSha)) {
                        $matchesNuspecSha -or $matchesLinkedHeadSha
                    }
                    else {
                        $true
                    }
                    $localMatch = ($verOk -and $shaOk)
                    if (-not [string]::IsNullOrWhiteSpace($nuspecCommit) -and
                        -not [string]::IsNullOrWhiteSpace($linkedHead) -and
                        -not (Test-ShaPrefixMatch -ShaA $nuspecCommit -ShaB $linkedHead)) {
                        $expectedLabel = "$liveVer+$(Format-ShortSha $nuspecCommit) (or $(Format-ShortSha $linkedHead))"
                    }
                    elseif ($null -ne $expectedCommitSha) {
                        $expectedLabel = "$liveVer+$(Format-ShortSha $expectedCommitSha)"
                    }
                    if (-not [string]::IsNullOrWhiteSpace($binInfo.CommitSha)) {
                        $observedLabel = "$($binInfo.Version)+$(Format-ShortSha $binInfo.CommitSha)"
                    }
                }
                "gitCommit" {
                    $majorPrefix = ($liveVer -split '\.')[0] + "."
                    $majorOk = (-not [string]::IsNullOrWhiteSpace($binInfo.Version)) -and $binInfo.Version.StartsWith($majorPrefix, [System.StringComparison]::Ordinal)
                    $shaOk = ($null -ne $expectedCommitSha) -and (Test-ShaPrefixMatch -ShaA $binInfo.CommitSha -ShaB $expectedCommitSha)
                    $localMatch = ($majorOk -and $shaOk)
                    $expectedLabel = "$liveVer (commit $(Format-ShortSha $expectedCommitSha))"
                    $observedLabel = "$($binInfo.Version)+$(Format-ShortSha $binInfo.CommitSha)"
                }
                "eftBuildPrefix" {
                    $eftBuild = $binInfo.EftBuild
                    $localMatch = (-not [string]::IsNullOrWhiteSpace($eftBuild)) -and ($liveVer -match "^$([regex]::Escape($eftBuild))(\.|$)")
                    $observedLabel = if (-not [string]::IsNullOrWhiteSpace($eftBuild)) { $eftBuild } else { $observedLabel }
                }
                default {
                    throw "Unsupported localCompareMode '$compareMode' on package '$pkgId'."
                }
            }

            Add-CheckRow -Rows $rows `
                -Scope "Local" `
                -Category "Local" `
                -Signal "Local:$pkgId" `
                -Expected $expectedLabel `
                -Observed $observedLabel `
                -Status $(if ($localMatch) { "UP_TO_DATE" } else { "DRIFT_DETECTED" }) `
                -Action $(if ($localMatch) { "None" } else { "Update local SPT 5.0 install" })
        }
    }

    # 3e. Optional local -Il2CppInteropDir clone check
    if ($null -eq $resolvedIl2CppDir) {
        Add-CheckRow -Rows $rows `
            -Scope "Local" `
            -Category "Local" `
            -Signal "Local:Il2CppInterop clone" `
            -Expected (Format-ShortSha $surfaceHeadSha) `
            -Observed "<unset>" `
            -Status "SKIPPED" `
            -Action "Pass -Il2CppInteropDir to check local Il2CppInterop clone"
    }
    else {
        $cloneState = Get-GitCloneState -RepoDir $resolvedIl2CppDir
        $cloneMatch = ($cloneState.HeadSha -eq $surfaceHeadSha -and -not $cloneState.IsDirty)
        $dirtyTag = if ($cloneState.IsDirty) { ", dirty" } else { "" }
        $obsClone = "$(Format-ShortSha $cloneState.HeadSha) ($($cloneState.Branch)$dirtyTag)"
        Add-CheckRow -Rows $rows `
            -Scope "Local" `
            -Category "Local" `
            -Signal "Local:Il2CppInterop clone" `
            -Expected (Format-ShortSha $surfaceHeadSha) `
            -Observed $obsClone `
            -Status $(if ($cloneMatch) { "UP_TO_DATE" } else { "DRIFT_DETECTED" }) `
            -Action $(if ($cloneMatch) { "None" } else { "Fetch/rebase local Il2CppInterop clone against origin/$($surfacesCfg.branch)" })
    }

    # 3f. Optional local $env:SPT_CORPUS_DIR Tier-1 spt-modules-50 checkout check
    $modulesRepoSpec = @($githubCfg.repos | Where-Object { -not [string]::IsNullOrWhiteSpace([string](Get-OptionalPropertyValue -Object $_ -PropertyName "corpusEntryId")) } | Select-Object -First 1)
    if ($modulesRepoSpec.Count -gt 0) {
        $entryId = [string]$modulesRepoSpec[0].corpusEntryId
        $liveModHead = $liveGitHub[[string]$modulesRepoSpec[0].repo].HeadSha
        if ($null -eq $resolvedCorpusDir) {
            Add-CheckRow -Rows $rows `
                -Scope "Local" `
                -Category "Local" `
                -Signal "Corpus:$entryId" `
                -Expected (Format-ShortSha $liveModHead) `
                -Observed "<unset>" `
                -Status "SKIPPED" `
                -Action "Set `$env:SPT_CORPUS_DIR or pass -CorpusDir to check external corpus"
        }
        else {
            $corpusRepoPath = Join-Path $resolvedCorpusDir "spt50" $entryId "repo"
            if (-not (Test-Path -LiteralPath (Join-Path $corpusRepoPath ".git"))) {
                Add-CheckRow -Rows $rows `
                    -Scope "Local" `
                    -Category "Local" `
                    -Signal "Corpus:$entryId" `
                    -Expected (Format-ShortSha $liveModHead) `
                    -Observed "not cloned" `
                    -Status "DRIFT_DETECTED" `
                    -Action "Run tools/refresh-upstream.ps1 -Update"
            }
            else {
                $corpusState = Get-GitCloneState -RepoDir $corpusRepoPath
                $corpusMatch = ($corpusState.HeadSha -eq $liveModHead)
                Add-CheckRow -Rows $rows `
                    -Scope "Local" `
                    -Category "Local" `
                    -Signal "Corpus:$entryId" `
                    -Expected (Format-ShortSha $liveModHead) `
                    -Observed (Format-ShortSha $corpusState.HeadSha) `
                    -Status $(if ($corpusMatch) { "UP_TO_DATE" } else { "DRIFT_DETECTED" }) `
                    -Action $(if ($corpusMatch) { "None" } else { "Run tools/refresh-upstream.ps1 -Update" })
            }
        }
    }

    # 4. Print UP_TO_DATE vs DRIFT_DETECTED table
    Write-Host ""
    Write-Host "=== SPT 5.0 Upstream Drift Report (baseline captured $(Format-IsoUtc $baseline.capturedAtUtc)) ==="
    Write-Host (Format-DriftTable -Rows $rows)
    Write-Host ""

    $driftedRows = @($rows | Where-Object { $_.Status -eq "DRIFT_DETECTED" })
    $skippedRows = @($rows | Where-Object { $_.Status -eq "SKIPPED" })
    $checkedRows = @($rows | Where-Object { $_.Status -ne "SKIPPED" })
    $overallStatus = if ($driftedRows.Count -gt 0) { "DRIFT_DETECTED" } else { "UP_TO_DATE" }

    # 5. Optional -RunScorecard phase (dotnet test + tools/run-corpus-scorecard.ps1)
    if ($RunScorecard) {
        Write-Host "==> Running dotnet build & dotnet test..."
        Push-Location $repoRoot
        try {
            & dotnet build -warnaserror
            if ($LASTEXITCODE -ne 0) {
                $gateFailed = $true
                throw "dotnet build -warnaserror failed with exit code $LASTEXITCODE."
            }

            & dotnet test --no-build
            if ($LASTEXITCODE -ne 0) {
                $gateFailed = $true
                throw "dotnet test --no-build failed with exit code $LASTEXITCODE."
            }
        }
        finally {
            Pop-Location
        }

        $scorecardScript = Join-Path $PSScriptRoot "run-corpus-scorecard.ps1"
        if (-not (Test-Path -LiteralPath $scorecardScript -PathType Leaf)) {
            throw "Required scorecard script not found at '$scorecardScript'."
        }

        Write-Host "==> Running tools/run-corpus-scorecard.ps1 (fresh Release CLI build)..."
        $scoreArgs = @("-CorpusDir", $resolvedCorpusDir)
        if ($null -ne $resolvedSpt5Dir) {
            $scoreArgs += @("-Spt5Dir", $resolvedSpt5Dir)
        }
        if ($null -ne $resolvedSpt4Dir) {
            $scoreArgs += @("-Spt4Dir", $resolvedSpt4Dir)
        }

        $scoreExit = Invoke-ChildPwshScript -ScriptPath $scorecardScript -Arguments $scoreArgs
        if ($scoreExit -ne 0) {
            $gateFailed = $true
            [Console]::Error.WriteLine("ERROR: tools/run-corpus-scorecard.ps1 failed with exit code $scoreExit.")
        }
    }

    $failedCount = if ($gateFailed) { 1 } else { 0 }

    $ruleSurfaceRows = @($rows | Where-Object { $_.Category -eq "RuleSurface" })
    $ecosystemRows = @($rows | Where-Object { $_.Category -eq "EcosystemChatter" })
    $localRows = @($rows | Where-Object { $_.Category -eq "Local" })
    $localCheckedRows = @($localRows | Where-Object { $_.Status -ne "SKIPPED" })

    $ruleSurfaceDriftedCount = @($ruleSurfaceRows | Where-Object { $_.Status -eq "DRIFT_DETECTED" }).Count
    $ecosystemDriftedCount = @($ecosystemRows | Where-Object { $_.Status -eq "DRIFT_DETECTED" }).Count
    $localDriftedCount = @($localCheckedRows | Where-Object { $_.Status -eq "DRIFT_DETECTED" }).Count

    if (-not [string]::IsNullOrWhiteSpace($OutputJsonPath) -or -not [string]::IsNullOrWhiteSpace($OutputMarkdownPath)) {
        $generatedAtUtc = [DateTimeOffset]::UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ")
        $baselineCapturedUtc = Format-IsoUtc $baseline.capturedAtUtc

        if (-not [string]::IsNullOrWhiteSpace($OutputJsonPath)) {
            $allJsonRows = [System.Collections.Generic.List[object]]::new()
            foreach ($r in $rows) { $allJsonRows.Add((Convert-RowToJsonObject -Row $r)) }

            $ruleJsonRows = [System.Collections.Generic.List[object]]::new()
            foreach ($r in $ruleSurfaceRows) { $ruleJsonRows.Add((Convert-RowToJsonObject -Row $r)) }

            $ecoJsonRows = [System.Collections.Generic.List[object]]::new()
            foreach ($r in $ecosystemRows) { $ecoJsonRows.Add((Convert-RowToJsonObject -Row $r)) }

            $localJsonRows = [System.Collections.Generic.List[object]]::new()
            foreach ($r in $localRows) { $localJsonRows.Add((Convert-RowToJsonObject -Row $r)) }

            $jsonPayload = [ordered]@{
                schemaVersion         = 1
                generatedAtUtc        = $generatedAtUtc
                baselineCapturedAtUtc = $baselineCapturedUtc
                status                = $overallStatus
                hasDrift              = ($driftedRows.Count -gt 0)
                hasRuleSurfaceDrift   = ($ruleSurfaceDriftedCount -gt 0)
                hasEcosystemDrift     = ($ecosystemDriftedCount -gt 0)
                ruleSurfaceDrifted    = $ruleSurfaceDriftedCount
                ecosystemDrifted      = $ecosystemDriftedCount
                localDrifted          = $localDriftedCount
                counts                = [ordered]@{
                    processed          = $checkedRows.Count
                    drifted            = $driftedRows.Count
                    skipped            = $skippedRows.Count
                    failed             = $failedCount
                    ruleSurfaceChecked = $ruleSurfaceRows.Count
                    ruleSurfaceDrifted = $ruleSurfaceDriftedCount
                    ecosystemChecked   = $ecosystemRows.Count
                    ecosystemDrifted   = $ecosystemDriftedCount
                    localChecked       = $localCheckedRows.Count
                    localDrifted       = $localDriftedCount
                }
                rows                  = $allJsonRows
                ruleSurfaceRows       = $ruleJsonRows
                ecosystemChatterRows  = $ecoJsonRows
                localRows             = $localJsonRows
            }

            $jsonText = ($jsonPayload | ConvertTo-Json -Depth 6) + "`n"
            Write-Utf8NoBomFile -Path $OutputJsonPath -Content $jsonText
        }

        if (-not [string]::IsNullOrWhiteSpace($OutputMarkdownPath)) {
            $mdText = Format-DriftMarkdown `
                -OverallStatus $overallStatus `
                -BaselineCapturedAtUtc $baselineCapturedUtc `
                -GeneratedAtUtc $generatedAtUtc `
                -RuleSurfaceRows $ruleSurfaceRows `
                -EcosystemRows $ecosystemRows `
                -LocalCheckedRows $localCheckedRows `
                -RuleSurfaceDrifted $ruleSurfaceDriftedCount `
                -EcosystemDrifted $ecosystemDriftedCount `
                -LocalDrifted $localDriftedCount `
                -SkippedCount $skippedRows.Count
            Write-Utf8NoBomFile -Path $OutputMarkdownPath -Content $mdText
        }
    }

    Write-Host ("Upstream drift summary: status={0}, processed={1}, drifted={2}, skipped={3}, failed={4}" -f `
        $overallStatus, $checkedRows.Count, $driftedRows.Count, $skippedRows.Count, $failedCount)

    if ($gateFailed -or $driftedRows.Count -gt 0) {
        exit 1
    }

    exit 0
}
catch {
    [Console]::Error.WriteLine("ERROR: $($_.Exception.Message)")
    exit 2
}
