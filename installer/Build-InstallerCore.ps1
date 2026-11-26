param(
    [string]$WixBin = (Join-Path $PSScriptRoot 'build\tools\wix3141'),
    [string]$OutputDirectory = (Join-Path $PSScriptRoot 'dist'),
    [string]$DriverDirectory,
    [string]$ExpectedCatalogSha256,
    [string]$SignTool,
    [switch]$BundledSarab
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$console = Join-Path $root 'location-console'
$wix = (Resolve-Path -LiteralPath $WixBin).ProviderPath
$output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
$release = -not [string]::IsNullOrWhiteSpace($DriverDirectory)
if ($release -and $BundledSarab) { throw 'Select one driver source.' }
$withDriver = $release -or $BundledSarab
$channel = if ($BundledSarab) { 'bundled' } elseif ($release) { 'candidate' } else { 'preview' }
$manifest = [xml](Get-Content -LiteralPath (Join-Path $console 'app.manifest') -Raw)
$version = [version]$manifest.DocumentElement.SelectSingleNode("*[local-name()='assemblyIdentity']").GetAttribute('version')
$productVersion = $version.ToString(3)
$suffix = if ($BundledSarab) { 'Sarab-TestSigned' } elseif ($release) { 'Candidate' } else { 'Preview' }
$name = "LocationConsole-Setup-$productVersion-x64-$suffix.msi"
$destination = Join-Path $output $name
if (Test-Path -LiteralPath $destination) { throw "Output already exists: $destination" }

$work = Join-Path $PSScriptRoot ('build\' + $channel + '-' + [Guid]::NewGuid().ToString('N'))
$definitions = @()
if ($withDriver) {
    $driverStage = Join-Path $work 'driver'
    $null = New-Item -ItemType Directory -Path $driverStage
    if ($BundledSarab) { $DriverDirectory = Join-Path $root 'sarab\app' }
    foreach ($file in 'SarabGnss.inf','SarabGnss.dll','SarabGnss.cat') {
        Copy-Item -LiteralPath (Join-Path $DriverDirectory $file) -Destination $driverStage
    }
    # Bundled mode is limited to the existing, unmodified Sarab package. It is not a release-gate override.
    if ($BundledSarab) {
        $pins = @{
            'SarabGnss.inf' = '27ACABE983E2D1B2BA5970543A2B4CF3A8E1D52F1AA67F50F510F9BA887DB7A4'
            'SarabGnss.dll' = '828AC8A24C23370A1A126E809FB8FA94FA8A8177F9411B84AD01E9903BE53312'
            'SarabGnss.cat' = 'CD8923BBC1D4AAB939C4E9D55A0BDECD7430E6945A70BE931BCAEE55197D1A7D'
        }
        foreach ($file in $pins.Keys) {
            if ((Get-FileHash -LiteralPath (Join-Path $driverStage $file)).Hash -ne $pins[$file]) { throw "Bundled Sarab driver does not match the reviewed bytes: $file" }
        }
        $ExpectedCatalogSha256 = $pins['SarabGnss.cat']
    } else {
        $null = & (Join-Path $PSScriptRoot 'Assert-ReleaseDriver.ps1') -DriverDirectory $driverStage `
            -ExpectedCatalogSha256 $ExpectedCatalogSha256 -SignTool $SignTool
    }

    $sdk = Join-Path $wix 'sdk'
    $dtf = Join-Path $sdk 'Microsoft.Deployment.WindowsInstaller.dll'
    $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    $helper = Join-Path $work 'LocationConsole.Driver.dll'
    $actions = Join-Path $work 'LocationConsole.Driver.CA.dll'
    & $compiler /nologo /platform:x64 /target:library /codepage:65001 /warnaserror+ /optimize+ `
        "/reference:$dtf" "/out:$helper" (Join-Path $PSScriptRoot 'DriverDevice.cs') (Join-Path $PSScriptRoot 'DriverActions.cs')
    if ($LASTEXITCODE -ne 0) { throw "Driver action compilation failed: $LASTEXITCODE" }
    & (Join-Path $sdk 'MakeSfxCA.exe') $actions (Join-Path $sdk 'x64\SfxCA.dll') $helper $dtf (Join-Path $PSScriptRoot 'CustomAction.config')
    if ($LASTEXITCODE -ne 0) { throw "Driver action packaging failed: $LASTEXITCODE" }
    $definitions = @("-dDriverStage=$driverStage", "-dDriverActions=$actions", "-dDriverCatalog=$($ExpectedCatalogSha256.ToUpperInvariant())")
    if ($BundledSarab) { $definitions += '-dBundledSarab=1' }
}
$appStage = Join-Path $work 'location-console'
$sarabStage = Join-Path $work 'sarab\app'
$null = New-Item -ItemType Directory -Path $appStage, $sarabStage
$appFiles = @('Build.ps1', 'ConsoleForm.cs', 'Backends.cs', 'MapPicker.cs', 'SettingsUi.cs', 'ContractChecks.cs',
    'app.config', 'app.manifest', 'GMap.NET.Core.dll', 'GMap.NET.WindowsForms.dll', 'Newtonsoft.Json.dll',
    'System.Data.SQLite.dll', 'e_sqlite3.dll')
foreach ($file in $appFiles) {
    $source = Join-Path $console $file
    if (Test-Path -LiteralPath $source -PathType Leaf) { Copy-Item -LiteralPath $source -Destination $appStage }
}

# The CLI and notices come from the pinned upstream ZIP, not a live Sarab installation.
$upstream = Join-Path $root 'sarab\download\sarab-v1.0.6-x64.zip'
if ((Get-FileHash -LiteralPath $upstream).Hash -ne '1786677103F799586678DC07E700ADC9FDF9BB490B4D6EF25A85950F01901873') {
    throw 'Sarab v1.0.6 archive SHA-256 mismatch'
}
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = [IO.Compression.ZipFile]::OpenRead($upstream)
try {
    foreach ($file in @('sarab.exe', 'LICENSE-MIT', 'LICENSE-APACHE', 'NOTICE', 'THIRD-PARTY-NOTICES.md')) {
        $entry = $zip.GetEntry($file)
        if ($null -eq $entry) { throw "Sarab archive is missing $file" }
        [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, (Join-Path $sarabStage $file))
    }
} finally { $zip.Dispose() }

& (Join-Path $appStage 'Build.ps1') --test --no-windows --installed
$obj = Join-Path $work 'package.wixobj'
$msi = Join-Path $work $name
$ext = @('-ext', (Join-Path $wix 'WixNetFxExtension.dll'), '-ext', (Join-Path $wix 'WixUIExtension.dll'))
& (Join-Path $wix 'candle.exe') -nologo -wx -arch x64 @ext @definitions "-dAppStage=$appStage" "-dSarabStage=$sarabStage" `
    "-dInstallerSource=$PSScriptRoot" "-dConsoleSource=$console" "-dProductVersion=$productVersion" -out $obj (Join-Path $PSScriptRoot 'LocationConsolePreview.wxs')
if ($LASTEXITCODE -ne 0) { throw "WiX compilation failed: $LASTEXITCODE" }
& (Join-Path $wix 'light.exe') -nologo -wx @ext -cultures:zh-cn -out $msi $obj
if ($LASTEXITCODE -ne 0) { throw "WiX link or MSI validation failed: $LASTEXITCODE" }

$null = New-Item -ItemType Directory -Path $output -Force
[IO.File]::Copy($msi, $destination, $false)
Write-Output $destination
