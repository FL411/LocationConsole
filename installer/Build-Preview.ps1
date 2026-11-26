param(
    [string]$WixBin = (Join-Path $PSScriptRoot 'build\tools\wix3141'),
    [string]$OutputDirectory = (Join-Path $PSScriptRoot 'dist')
)

& (Join-Path $PSScriptRoot 'Build-InstallerCore.ps1') -WixBin $WixBin -OutputDirectory $OutputDirectory
