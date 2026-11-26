$ErrorActionPreference = 'Stop'

function Restore-MapLibrary($id, $version, $entryPath, $sha256) {
    $assembly = [IO.Path]::GetFileName($entryPath)
    $path = Join-Path $PSScriptRoot $assembly
    if ((Test-Path -LiteralPath $path -PathType Leaf) -and (Get-FileHash -LiteralPath $path).Hash -eq $sha256) { return $path }

    $package = [IO.Path]::GetTempFileName()
    try {
        Invoke-WebRequest -UseBasicParsing -Uri "https://api.nuget.org/v3-flatcontainer/$id/$version/$id.$version.nupkg" -OutFile $package -TimeoutSec 45
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        $zip = [IO.Compression.ZipFile]::OpenRead($package)
        try {
            $entry = $zip.GetEntry($entryPath)
            if ($null -eq $entry) { throw "Missing $assembly in $id $version" }
            $data = [IO.MemoryStream]::new()
            try {
                $stream = $entry.Open()
                try { $stream.CopyTo($data) } finally { $stream.Dispose() }
                $data.Position = 0
                if ((Get-FileHash -InputStream $data).Hash -ne $sha256) { throw "$assembly SHA-256 mismatch" }
                [IO.File]::WriteAllBytes($path, $data.ToArray())
            } finally { $data.Dispose() }
        } finally { $zip.Dispose() }
    } finally { Remove-Item -LiteralPath $package }
    return $path
}

$mapCore = Restore-MapLibrary 'gmap.net.core' '2.1.7' 'lib/net48/GMap.NET.Core.dll' 'D960ACD438A14F2F9F2E0E5206717005D5B22F2987A1D7683B71DCB93B09FFBC'
$mapForms = Restore-MapLibrary 'gmap.net.winforms' '2.1.7' 'lib/net48/GMap.NET.WindowsForms.dll' '7D21A6919ACA3CB1917761F94F61CC6858F5A027B060E6B4EF796468E58EA43C'
$null = Restore-MapLibrary 'newtonsoft.json' '13.0.4' 'lib/net45/Newtonsoft.Json.dll' 'F0C07AF0E84D4DD4DA4BD7823BA4535BC0481B3BF623ED40B659B68147A6BB75'
# GMap probes its SQLite cache engine at startup even in ServerOnly mode.
$null = Restore-MapLibrary 'system.data.sqlite' '2.0.4' 'lib/net471/System.Data.SQLite.dll' '833F96850D8FAE7AA30398A2EC5A048F34AA2CCA0391469019A5CB64BFCFC7EF'
$null = Restore-MapLibrary 'sourcegear.sqlite3' '3.53.4' 'runtimes/win-x64/native/e_sqlite3.dll' '6AD8E149F8CE3ED3716402B4B3A2268EBBDC7B64391B5FAFED747E03BB1B9418'

$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$metadata = Join-Path $env:WINDIR 'System32\WinMetadata'
$compiler = Join-Path $framework 'csc.exe'
$references = @('System.Drawing.dll', 'System.Windows.Forms.dll', 'System.Management.dll', 'System.Runtime.dll') | ForEach-Object {
    '/reference:' + (Join-Path $framework $_)
}
$references += @('Windows.Devices.winmd', 'Windows.Foundation.winmd') | ForEach-Object {
    '/reference:' + (Join-Path $metadata $_)
}
$references += @("/reference:$mapCore", "/reference:$mapForms")
$sources = @('Backends.cs', 'SettingsUi.cs', 'ConsoleForm.cs', 'MapPicker.cs') | ForEach-Object { Join-Path $PSScriptRoot $_ }
$manifest = Join-Path $PSScriptRoot 'app.manifest'
$common = @('/nologo', '/platform:x64', '/codepage:65001', '/warnaserror+', '/optimize+') + $references
if ($args -contains '--installed') {
    $common += '/define:INSTALLED_BUILD'
}
$app = Join-Path $PSScriptRoot 'LocationConsole.exe'
$config = Join-Path $PSScriptRoot 'app.config'
& $compiler @common "/win32manifest:$manifest" /target:winexe ('/out:' + $app) @sources
if ($LASTEXITCODE -ne 0) { throw "LocationConsole compile error: $LASTEXITCODE" }
$xml = [xml](Get-Content -LiteralPath $manifest -Raw)
if ((Get-Item -LiteralPath $app).VersionInfo.FileVersion -ne $xml.DocumentElement.assemblyIdentity.version) {
    throw 'The EXE file version and app.manifest do not match.'
}
Copy-Item -LiteralPath $config -Destination "$app.config"
Write-Output $app

if ($args -contains '--test') {
    $output = Join-Path $PSScriptRoot 'test-output'
    $null = New-Item -ItemType Directory -Force -Path $output
    $checks = Join-Path $output 'ContractChecks.exe'
    # The regression runner never needs elevation, including when testing the installed build.
    $checksManifest = Join-Path $output 'ContractChecks.manifest'
    $xml.SelectSingleNode("//*[local-name()='requestedExecutionLevel']").SetAttribute('level', 'asInvoker')
    $xml.Save($checksManifest)
    foreach ($file in 'GMap.NET.Core.dll','GMap.NET.WindowsForms.dll','Newtonsoft.Json.dll','System.Data.SQLite.dll','e_sqlite3.dll') {
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot $file) -Destination $output
    }
    & $compiler @common "/win32manifest:$checksManifest" /target:exe /main:LocationConsole.ContractChecks ('/out:' + $checks) @sources (Join-Path $PSScriptRoot 'ContractChecks.cs')
    if ($LASTEXITCODE -ne 0) { throw "ContractChecks compile error: $LASTEXITCODE" }
    Copy-Item -LiteralPath $config -Destination "$checks.config"
    $checksArgs = @($output) + @($args | Where-Object { $_ -notin '--test','--installed' })
    & $checks @checksArgs
    if ($LASTEXITCODE -ne 0) { throw "ContractChecks failed: $LASTEXITCODE" }
}
