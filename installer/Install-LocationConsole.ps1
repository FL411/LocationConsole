#Requires -Version 5.1
[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory, Position = 0)]
    [ValidateNotNullOrEmpty()]
    [string]$Package
)

$ErrorActionPreference = 'Stop'
$file = Get-Item -LiteralPath $Package
if ($file -isnot [System.IO.FileInfo] -or $file.Extension -ine '.msi') {
    throw 'Select a Location Console MSI file.'
}

# Elevate the client before WiX extracts the immediate managed action.
# Keep the full MSI UI for folder checks and driver trust errors.
$log = Join-Path ([IO.Path]::GetTempPath()) ('LocationConsole-' + [Guid]::NewGuid().ToString('N') + '.log')
$arguments = '/i "{0}" /norestart /L*V "{1}"' -f $file.FullName, $log
$installer = Join-Path ([Environment]::SystemDirectory) 'msiexec.exe'
if ($PSCmdlet.ShouldProcess($file.FullName, 'Run Windows Installer as administrator')) {
    Write-Host "MSI log: $log"
    $process = Start-Process -FilePath $installer -ArgumentList $arguments -Verb RunAs -Wait -PassThru
    if ($process.ExitCode -eq 3010) { Write-Warning 'Restart Windows to finish installation.' }
    exit $process.ExitCode
}
