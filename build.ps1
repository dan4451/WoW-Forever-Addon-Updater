[CmdletBinding()]
param(
    [switch]$Test,
    [switch]$Package,
    [ValidatePattern('^[A-Za-z0-9][A-Za-z0-9.-]*\.exe$')]
    [string]$OutputName = 'ForeverAddonUpdater.exe'
)

$ErrorActionPreference = 'Stop'
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$compiler = Join-Path $framework 'csc.exe'
if (-not (Test-Path -LiteralPath $compiler -PathType Leaf)) {
    throw 'The .NET Framework 4.8 Windows C# compiler is required.'
}

$sourceDirectory = Join-Path $PSScriptRoot 'src'
$sources = Get-ChildItem -LiteralPath $sourceDirectory -Filter '*.cs' -File |
    Select-Object -ExpandProperty FullName
$references = @('System.Drawing.dll', 'System.Windows.Forms.dll', 'System.Web.Extensions.dll',
    'System.Net.Http.dll', 'System.IO.Compression.dll') |
    ForEach-Object { '/reference:' + (Join-Path $framework $_) }
$outputDirectory = Join-Path $PSScriptRoot 'dist'
New-Item -ItemType Directory -Path $outputDirectory -Force | Out-Null
$application = Join-Path $outputDirectory $OutputName
$manifestPath = Join-Path $sourceDirectory 'app.manifest'

& $compiler /nologo /warnaserror /codepage:65001 /optimize+ /target:winexe "/win32manifest:$manifestPath" "/out:$application" $references $sources
if ($LASTEXITCODE -ne 0) { throw 'Application compilation failed.' }
Write-Output $application

# Ship the key-free manifest next to the executable so the updater loads it by default.
$catalog = Join-Path $PSScriptRoot 'catalog.json'
$shippedCatalog = Join-Path $outputDirectory 'catalog.json'
if (Test-Path -LiteralPath $catalog) {
    Copy-Item -LiteralPath $catalog -Destination $shippedCatalog -Force
} elseif (Test-Path -LiteralPath $shippedCatalog) {
    Write-Warning 'No catalog.json in the project root; the manifest copied by an earlier build will be used.'
} else {
    Write-Warning 'No catalog.json found. The updater will rely on live providers.'
}

if ($Test) {
    $testOutput = Join-Path ([System.IO.Path]::GetTempPath()) ('ForeverUpdaterTests-' + [guid]::NewGuid().ToString('N') + '.exe')
    $testSource = Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'tests') -Filter '*Tests.cs' -File |
        Select-Object -ExpandProperty FullName
    $targetDirectory = New-Item -ItemType Directory -Path ($testOutput + '.fixture')
    $target = Join-Path $targetDirectory.FullName 'ForeverAddonUpdater.exe'
    try {
        & $compiler /nologo /warnaserror /codepage:65001 /target:winexe "/out:$target" (Join-Path $PSScriptRoot 'tests\UpdateTarget.cs')
        if ($LASTEXITCODE -ne 0) { throw 'Test update target compilation failed.' }
        & $compiler /nologo /warnaserror /codepage:65001 /target:exe /main:ForeverUpdater.PrototypeTests "/win32manifest:$manifestPath" "/out:$testOutput" $references $sources $testSource
        if ($LASTEXITCODE -ne 0) { throw 'Test compilation failed.' }
        & $testOutput $target
        if ($LASTEXITCODE -ne 0) { throw 'Prototype tests failed.' }
    } finally {
        if (Test-Path -LiteralPath $testOutput) { Remove-Item -LiteralPath $testOutput }
        if (Test-Path -LiteralPath $target) { Remove-Item -LiteralPath $target }
        Remove-Item -LiteralPath $targetDirectory.FullName
    }
}

if ($Package) {
    if (-not (Test-Path -LiteralPath $catalog -PathType Leaf)) {
        throw 'A release requires the project catalog.json.'
    }
    $version = [Reflection.AssemblyName]::GetAssemblyName($application).Version.ToString(3)
    $releaseDirectory = Join-Path $PSScriptRoot 'releases'
    New-Item -ItemType Directory -Path $releaseDirectory -Force | Out-Null
    $archive = Join-Path $releaseDirectory ("ForeverAddonUpdater-v{0}-windows.zip" -f $version)
    # Never include local tracking preferences or other files from dist.
    Compress-Archive -LiteralPath @($application, $shippedCatalog) -DestinationPath $archive -Force
    Write-Output $archive
}
