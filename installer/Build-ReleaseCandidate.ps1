#Requires -Version 5.1
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [ValidateNotNullOrEmpty()] [string]$DriverDirectory,
    [Parameter(Mandatory)] [ValidatePattern('^[0-9A-Fa-f]{64}$')] [string]$ExpectedCatalogSha256,
    [Parameter(Mandatory)] [ValidateNotNullOrEmpty()] [string]$SignTool,
    [string]$WixBin = (Join-Path $PSScriptRoot 'build\tools\wix3141'),
    [string]$OutputDirectory = (Join-Path $PSScriptRoot 'build\candidates')
)

$ErrorActionPreference = 'Stop'
if ([string]::IsNullOrWhiteSpace($DriverDirectory)) { throw 'An approved signed driver package is required.' }
& (Join-Path $PSScriptRoot 'Build-InstallerCore.ps1') -DriverDirectory $DriverDirectory `
    -ExpectedCatalogSha256 $ExpectedCatalogSha256 -SignTool $SignTool -WixBin $WixBin -OutputDirectory $OutputDirectory
