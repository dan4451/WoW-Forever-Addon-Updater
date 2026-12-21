<#
.SYNOPSIS
Regenerates the key-free catalog.json manifest that ForeverAddonUpdater uses to
check and download CurseForge addons without a CurseForge API key at runtime.

Keyless mode (default recommendation, no CurseForge key required) uses the
api.curse.tools community proxy for live file metadata and verifies every
download with a Range GET against mediafilez.forgecdn.net before recording it:

    powershell -NoProfile -File .\tools\Refresh-Catalog.ps1 -Keyless

Legacy mode (official API; the key is only needed for the refresh itself):

    powershell -NoProfile -File .\tools\Refresh-Catalog.ps1 -Key <your-key>
    powershell -NoProfile -File .\tools\Refresh-Catalog.ps1   # uses CURSEFORGE_API_KEY or FOREVER_CF_KEY

The addon list is read from src\Inventory.cs so the manifest never drifts from
the built-in catalog. Review the printed versions before committing, then ship
catalog.json next to the executable, or host it anywhere (GitHub raw works) and
point --catalog / FOREVER_UPDATER_CATALOG at the copy.
#>
[CmdletBinding()]
param(
    [string]$Key,
    [int]$GameId = 1,
    [string]$Flavor = 'wow_classic',
    [string]$Output,
    [switch]$Keyless,
    [string]$ForeverTag = '1.60.1',
    [int]$DelayMs = 1500
)

$ErrorActionPreference = 'Stop'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

if ([string]::IsNullOrWhiteSpace($Key)) {
    foreach ($name in 'CURSEFORGE_API_KEY', 'FOREVER_CF_KEY') {
        $value = [Environment]::GetEnvironmentVariable($name)
        if (-not [string]::IsNullOrWhiteSpace($value)) { $Key = $value; break }
    }
}
if (-not $Keyless -and [string]::IsNullOrWhiteSpace($Key)) {
    # No key supplied and no key in the environment: fall back to the keyless
    # community proxy automatically (this is the recommended path anyway).
    Write-Warning 'No CurseForge API key found - switching to keyless mode via api.curse.tools community proxy.'
    $Keyless = $true
}

$inventoryPath = Join-Path $PSScriptRoot '..\src\Inventory.cs'
$inventory = Get-Content -LiteralPath $inventoryPath -Raw -Encoding UTF8
$pattern = 'new AddonSource\("([^"]+)", "([^"]+)", "([^"]+)", (\d+)(?:\s*,\s*(?:"([^"]+)"|null))?'
$tracked = @()
foreach ($match in [regex]::Matches($inventory, $pattern)) {
    # GitHub remains the live source for repo-hosted addons, but pinning their
    # CurseForge file too gives the offline catalog a fallback when both the live
    # feed and GitHub are unavailable (Details!, BigWigs, Atlas, ...). Projects
    # without a Forever-tagged file simply produce a warning and are skipped.
    $tracked += [pscustomobject]@{
        Name      = $match.Groups[1].Value
        Slug      = $match.Groups[3].Value
        ProjectId = [int]$match.Groups[4].Value
    }
}
if (-not $tracked) { throw ('Could not read the addon catalog from ' + $inventoryPath + '.') }
$catalogPath = Join-Path (Split-Path -Parent $PSScriptRoot) 'catalog.json'
$extraProjects = @{}
if (Test-Path -LiteralPath $catalogPath) {
    $previous = Get-Content -Raw -Encoding UTF8 -LiteralPath $catalogPath | ConvertFrom-Json
    foreach ($item in $previous.addons) {
        if (!$item.folder -or !$item.name -or !$item.author -or !$item.projectId -or
            $item.projectId -in $tracked.ProjectId) { continue }
        $extraProjects[[int]$item.projectId] = $item
        $tracked += [pscustomobject]@{ Name = $item.folder; Slug = $item.slug; ProjectId = [int]$item.projectId }
    }
}
Write-Host ('Tracking ' + $tracked.Count + ' addons from the built-in and local catalogs.')

function Get-TocVersion {
    param([string]$Url)
    # Some authors upload files with no version in the name (e.g. LFGForever.zip);
    # the real version lives in the addon's .toc (## Version:). Fetch the archive
    # in memory and read it from there instead of falling back to the file date.
    try {
        Add-Type -AssemblyName System.IO.Compression -ErrorAction SilentlyContinue | Out-Null
        Add-Type -AssemblyName System.IO.Compression.FileSystem -ErrorAction SilentlyContinue | Out-Null
        $req = [System.Net.HttpWebRequest]::Create($Url)
        $req.UserAgent = 'ForeverAddonUpdater-Catalog/0.1'
        $req.Timeout = 60000
        $resp = $req.GetResponse()
        $ms = New-Object System.IO.MemoryStream
        $stream = $resp.GetResponseStream()
        $stream.CopyTo($ms)
        $stream.Close()
        $resp.Close()
        $zip = New-Object System.IO.Compression.ZipArchive($ms, [System.IO.Compression.ZipArchiveMode]::Read)
        foreach ($entry in @($zip.Entries | Sort-Object -Property @{ Expression = { ($_.FullName -split '/').Count } })) {
            if ($entry.FullName -notmatch '\.toc$') { continue }
            $reader = New-Object System.IO.StreamReader($entry.Open())
            $text = $reader.ReadToEnd()
            $reader.Close()
            if ($text -match '(?m)^##\s*Version:\s*([^\r\n]+)') {
                $zip.Dispose(); $ms.Close()
                return $Matches[1].Trim()
            }
        }
        $zip.Dispose(); $ms.Close()
    } catch {
        Write-Host ('    (could not read a version from the .toc inside the archive: ' + $_.Exception.Message + ')')
    }
    return $null
}

$entries = @()
$warnings = @()
if ($Keyless) {
    $headers = @{ 'User-Agent' = 'ForeverAddonUpdater-Catalog/0.1'; 'Accept' = 'application/json' }
    foreach ($addon in $tracked) {
        Write-Host ('Querying ' + $addon.Slug + ' (' + $addon.ProjectId + ') via api.curse.tools...')
        Start-Sleep -Milliseconds 700
        $uri = 'https://api.curse.tools/v1/cf/mods/{0}/files?pageSize=25' -f $addon.ProjectId
        try {
            $resp = Invoke-RestMethod -Uri $uri -TimeoutSec 30 -Headers $headers
        } catch {
            Write-Warning ($addon.Slug + ': api.curse.tools request failed (' + $_.Exception.Message + ') - skipped')
            continue
        }
        # The proxy ignores gameVersionTypeId filters, so select client-side:
        # Forever files are tagged with the Forever gameVersion string.
        $files = @($resp.data) | Where-Object { $_.isAvailable -and @($_.gameVersions) -contains $ForeverTag }
        if (-not $files) {
            $warnings += ($addon.Slug + ': no files tagged gameVersion "' + $ForeverTag + '" via api.curse.tools - skipped')
            continue
        }
        $chosen = $null
        foreach ($file in @($files | Sort-Object -Property @{ Expression = { $_.fileDate }; Descending = $true })) {
            $url = ([string]$file.downloadUrl) -replace '^https://edge\.forgecdn\.net', 'https://mediafilez.forgecdn.net'
            if (-not $url) { continue }
            # Verify the file is actually downloadable keyless (new uploads can lag on the CDN).
            $verified = $false
            try {
                # 'Range' is a restricted header on HttpWebRequest in PowerShell 5.1:
                # it must be set via AddRange(), not the Headers collection.
                $req = [System.Net.HttpWebRequest]::Create($url)
                $req.Method = 'GET'
                $req.UserAgent = $headers['User-Agent']
                $req.Timeout = 30000
                $req.AddRange(0, 1)   # fetch only the first 2 bytes (HTTP 206)
                $resp = $req.GetResponse()
                $null = $resp.ContentLength
                $resp.Close()
                $verified = $true
            } catch {
                Write-Host ('    file ' + $file.fileName + ' not yet on the CDN (' + $_.Exception.Message + '); trying older...')
            }
            if ($verified) { $chosen = [pscustomobject]@{ File = $file; Url = $url }; break }
        }
        if (-not $chosen) {
            $warnings += ($addon.Slug + ': none of its ' + $files.Count + ' Forever files could be verified on mediafilez - skipped')
            continue
        }
        $file = $chosen.File
        if ($file.fileDate -and @($files | Sort-Object -Property @{ Expression = { $_.fileDate }; Descending = $true })[0].id -ne $file.id) {
            $warnings += ($addon.Slug + ': newest Forever file is not downloadable keyless yet; recorded an older verified one')
        }
        $version = $null
        $releaseName = ([string]$file.fileName) -replace ('^' + [regex]::Escape($addon.Name)), ''
        if ($releaseName -match '(\d+(?:\.\d+)+)') { $version = $Matches[1] }
        elseif (([string]$file.displayName) -match '^[\w.+\-]*\d[\w.+\-]*$') { $version = [string]$file.displayName }
        if (-not $version) {
            $version = Get-TocVersion -Url $chosen.Url
            if ($version) { Write-Host ('    version ' + $version + ' read from the .toc inside the archive') }
        }
        if (-not $version) {
            $version = ([string]$file.fileDate)
            if ($version.Length -ge 10) { $version = $version.Substring(0, 10) }
            $warnings += ($addon.Slug + ': no version found in the file name or .toc; using the file date; review it')
        }
        # CurseForge hash algorithms: 1 = SHA-1 (verified against downloaded bytes), 2 is not SHA-1.
        $sha1 = ($file.hashes | Where-Object { $_.algo -eq 1 } | Select-Object -First 1).value
        $entries += [ordered]@{
            projectId   = $addon.ProjectId
            slug        = $addon.Slug
            fileId      = [int]$file.id
            fileName    = [string]$file.fileName
            version     = $version
            fileDate    = if ($file.fileDate) { ([string]$file.fileDate).Substring(0, 10) } else { $null }
            downloadUrl = $chosen.Url
            sha1        = if ($sha1) { [string]$sha1 } else { $null }
        }
        Write-Host ('  -> ' + $version + ' (file ' + $file.id + ')')
        Start-Sleep -Milliseconds $DelayMs
    }
} else {
foreach ($addon in $tracked) {
    $uri = 'https://api.curseforge.com/v1/games/{0}/mods/{1}' -f $GameId, $addon.ProjectId
    Write-Host ('Querying ' + $addon.Slug + ' (' + $addon.ProjectId + ')...')
    try {
        $response = Invoke-RestMethod -Uri $uri -TimeoutSec 30 -Headers @{
            'x-api-key' = $Key
            'User-Agent' = 'ForeverAddonUpdater-Catalog/0.1'
        }
    } catch {
        Write-Warning ($addon.Slug + ': request failed (' + $_.Exception.Message + ') - skipped')
        continue
    }
    $files = @($response.data.latestFiles)
    if (-not $files) { Write-Warning ($addon.Slug + ': the API returned no files - skipped'); continue }
    $matching = @($files | Where-Object { $_.installationStatus -and `
        $_.installationStatus.ToString().ToLowerInvariant() -eq $Flavor.ToLowerInvariant() })
    if (-not $matching) {
        $warnings += ($addon.Slug + ': no "' + $Flavor + '" files; using the newest file of any flavor')
        $matching = $files
    }
    $file = @($matching | Sort-Object -Property @{ Expression = { $_.fileDate }; Descending = $true })[0]
    if (-not $file) { Write-Warning ($addon.Slug + ': no usable file - skipped'); continue }

    $version = $null
    $releaseName = ([string]$file.name) -replace ('^' + [regex]::Escape($addon.Name)), ''
    if ($releaseName -match '(\d+(?:\.\d+)+)') { $version = $Matches[1] }
    elseif (([string]$file.displayName) -match '^[\w.+\-]*\d[\w.+\-]*$') { $version = [string]$file.displayName }
    if (-not $version -and $file.gameVersion) {
        $version = [string]$file.gameVersion
        $warnings += ($addon.Slug + ': version taken from gameVersion ("' + $version + '"); review it')
    }
    $download = $null
    if ($file.downloadUrl) { $download = [string]$file.downloadUrl }
    elseif ($file.url) { $download = [string]$file.url }
    if (-not $version) {
        $version = Get-TocVersion -Url $download
        if ($version) { Write-Host ('    version ' + $version + ' read from the .toc inside the archive') }
    }
    if (-not $version) {
        $version = ([string]$file.fileDate)
        if ($version.Length -ge 10) { $version = $version.Substring(0, 10) }
        $warnings += ($addon.Slug + ': no version found in the file name or .toc; using the file date; review it')
    }
    $sha1 = $null
    if ($file.hash -is [string]) { $sha1 = $file.hash }
    elseif ($file.hash -and $file.hash.sha1) { $sha1 = [string]$file.hash.sha1 }

    $entries += [ordered]@{
        projectId   = $addon.ProjectId
        slug        = $addon.Slug
        fileId      = if ($file.id) { [int]$file.id } else { 0 }
        fileName    = [string]$file.name
        version     = $version
        fileDate    = [string]$file.fileDate
        downloadUrl = $download
        sha1        = $sha1
    }
    Write-Host ('  -> ' + $version + ' (file ' + $file.id + ')')
}
}

if (-not $entries) { throw 'No addons were refreshed; the manifest was not written.' }
foreach ($id in $extraProjects.Keys) {
    $previous = $extraProjects[$id]
    $updated = $entries | Where-Object { $_.projectId -eq $id } | Select-Object -First 1
    if (!$updated -or !$updated.sha1 -or !$updated.fileId) {
        $entries = @($entries | Where-Object { $_.projectId -ne $id }) + $previous
        Write-Warning ('Keeping the last verified file for ' + $previous.slug)
        continue
    }
    $updated.folder = $previous.folder
    $updated.name = $previous.name
    $updated.author = $previous.author
}

$manifest = [ordered]@{
    generated = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')
    source    = if ($Keyless) { 'api.curse.tools v1 (keyless community proxy, gameVersion "' + $ForeverTag + '", mediafilez Range-GET verified)' } else { 'api.curseforge.com v1 (game ' + $GameId + ', flavor ' + $Flavor + ')' }
    addons    = $entries
}

if ([string]::IsNullOrWhiteSpace($Output)) { $Output = $catalogPath }
Set-Content -LiteralPath $Output -Value ($manifest | ConvertTo-Json -Depth 6) -Encoding UTF8
Write-Output ('Wrote ' + $entries.Count + ' catalog entries to ' + $Output)
foreach ($warning in $warnings) { Write-Warning $warning }
Write-Output 'Next: review the versions, commit catalog.json, and refresh any hosted copy you serve through --catalog.'
