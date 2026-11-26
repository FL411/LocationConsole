#Requires -Version 5.1
[CmdletBinding()]
param(
    [string]$WixBin = (Join-Path $PSScriptRoot 'build\tools\wix3141'),
    [string]$OutputDirectory = (Join-Path $PSScriptRoot 'build\candidates')
)

$ErrorActionPreference = 'Stop'
& (Join-Path $PSScriptRoot 'Build-InstallerCore.ps1') -BundledSarab -WixBin $WixBin -OutputDirectory $OutputDirectory
