[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Application,
    [Parameter(Mandatory)][string]$Catalog,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [switch]$RequireSignature
)

$ErrorActionPreference = 'Stop'
$exe = Get-Item -LiteralPath $Application
$metadata = $exe.VersionInfo
$version = [Reflection.AssemblyName]::GetAssemblyName($exe.FullName).Version
if ($metadata.ProductName -cne 'WoW Forever Addon Updater' -or
    $metadata.CompanyName -cne 'dan4451' -or $metadata.ProductVersion -ne $version.ToString()) {
    throw 'Unexpected Windows product metadata.'
}
if (-not (Test-Path -LiteralPath $Catalog -PathType Leaf)) {
    throw 'A release requires the project catalog.json.'
}
if ($RequireSignature) {
    $signature = Get-AuthenticodeSignature -LiteralPath $exe.FullName
    if ($signature.Status -ne 'Valid' -or $null -eq $signature.SignerCertificate -or
        $signature.SignerCertificate.GetNameInfo([Security.Cryptography.X509Certificates.X509NameType]::SimpleName, $false) -ne 'SignPath Foundation') {
        throw 'The executable does not have a valid SignPath Foundation signature. No release was packaged.'
    }
}
New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
$archive = Join-Path $OutputDirectory ("ForeverAddonUpdater-v{0}-windows.zip" -f $version.ToString(3))
# The self-updater expects exactly the executable and catalog, without a wrapping directory.
Compress-Archive -LiteralPath @($exe.FullName, $Catalog) -DestinationPath $archive -Force
Write-Output $archive
