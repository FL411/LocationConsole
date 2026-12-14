#Requires -Version 5.1
# Run with 64-bit Windows PowerShell. No installation or certificate changes.
[CmdletBinding()]
param([string]$WixBin, [string]$Catalog)

$ErrorActionPreference = 'Stop'
if (!$WixBin) { $WixBin = Join-Path $PSScriptRoot 'build\tools\wix3141' }
$dtf = (Resolve-Path (Join-Path $WixBin 'sdk\Microsoft.Deployment.WindowsInstaller.dll')).Path
$null = [Reflection.Assembly]::LoadFrom($dtf)
$sources = @('DriverActions.cs', 'DriverDevice.cs') | ForEach-Object { Join-Path $PSScriptRoot $_ }
Add-Type -Path $sources -ReferencedAssemblies $dtf
Add-Type -TypeDefinition @'
using System.Runtime.InteropServices;
using System.Text;
public static class RuntimeProbe
{
    [DllImport("mscoree.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    public static extern int GetRequestedRuntimeInfo(string exe, string version, string config,
        int flags, int runtimeFlags, StringBuilder directory, int capacity, out int length,
        StringBuilder selected, int maxVersion, out int versionLength);
}
'@
$directory = New-Object Text.StringBuilder 512
$version = New-Object Text.StringBuilder 128
$length = $versionLength = 0
$config = Join-Path $PSScriptRoot 'CustomAction.config'
$hr = [RuntimeProbe]::GetRequestedRuntimeInfo($null, $null, $config, 0, 0, $directory,
    $directory.Capacity, [ref]$length, $version, $version.Capacity, [ref]$versionLength)
if ($hr -ne 0 -or $version.ToString() -notlike 'v4.*') { throw ('CLR selection failed: 0x{0:X8}' -f $hr) }

$type = [LocationConsole.Setup.DriverActions].Assembly.GetType('LocationConsole.Setup.DriverStageException', $true)
$constructor = $type.GetConstructor('Instance,NonPublic', $null, [type[]]@([int], [string]), $null)
foreach ($code in 0x800B0109, 0x800B0101, 0x80096010, 0x800B0100, 5) {
    $failure = $constructor.Invoke(@([int]$code, $config.ToString()))
    if ($failure.NativeErrorCode -ne $code -or !$failure.Message.Contains(('0x{0:X8}' -f $code))) {
        throw "Lost native status $code"
    }
    if ($failure.Message.Contains('setupapi.dev.log') -ne ($code -eq 5)) { throw "Wrong diagnostic for $code" }
}
if ($Catalog) {
    # Optional fixture: the original Sarab catalog on a machine without its test root.
    $failure = $constructor.Invoke(@(0xE0000247, (Resolve-Path -LiteralPath $Catalog).Path.ToString()))
    if (!$failure.Message.Contains('自签名') -or !$failure.Message.Contains('0xE0000247')) {
        throw 'Missing driver-store error or self-signed catalog hint.'
    }
}
Write-Host 'PASS: CLR activation and driver staging diagnostics.'
