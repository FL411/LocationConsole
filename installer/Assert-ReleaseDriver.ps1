#Requires -Version 5.1
<#
.SYNOPSIS
Fail-closed, read-only preflight for the approved Sarab UMDF driver package.

.DESCRIPTION
Checks the exact SarabGnss.inf, SarabGnss.dll, and SarabGnss.cat fixture before a
formal offline Windows 11 x64 MSI is built.

The check is intentionally narrow. It pins the approved catalog hash, asserts the
reviewed INF contract with a small flat-section parser, checks the DLL PE headers,
requires the Microsoft Windows Hardware Compatibility Publisher signer with the
WHCP Windows Hardware Driver Verification EKU (1.3.6.1.4.1.311.10.3.5), and uses
SignTool's driver policy with explicit catalog membership for both INF and DLL.

The production INF must use DIRID 13 for SarabGnss.dll and
ServiceBinary=%13%\SarabGnss.dll so Windows-owned package removal owns the sole
driver DLL. Runtime HKLM SarabGnss\Parameters configuration is outside this gate;
the INF must not overwrite the runtime-seeded Enabled value.

The INF parser is a narrow reviewed-fixture check, not a general INF validator.
WDK InfVerif and Partner Center/WHCP evidence remain release steps.

Strength: the catalog pin, Microsoft publisher identity, and per-file catalog
membership bind the reviewed INF and DLL bytes. Coverage limits: this does not
prove manufacturer/hardware submission approval, that the approval covers the
target Windows 11 x64 build, revocation freshness, or that Windows will install
and load the driver. Those need Partner Center/WHCP evidence and target-machine
validation.

This script does not sign, install, import certificates, modify certificate or
driver stores, write files, or access the user desktop. It is read-only. On
failure it writes nothing to the success stream; on success it writes the
resolved driver directory.

.NOTES
Microsoft references:
https://learn.microsoft.com/windows/win32/seccrypto/signtool
https://learn.microsoft.com/windows-hardware/drivers/install/catalog-files
https://learn.microsoft.com/windows-hardware/drivers/develop/run-from-driver-store
https://learn.microsoft.com/windows-hardware/drivers/dashboard/code-signing-validate
https://learn.microsoft.com/windows-hardware/drivers/install/kernel-mode-code-signing-policy--windows-vista-and-later-
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [ValidateNotNullOrEmpty()]
    [string]$DriverDirectory,

    [Parameter(Mandatory = $true)]
    [ValidatePattern('^[0-9A-Fa-f]{64}$')]
    [string]$ExpectedCatalogSha256,

    [Parameter(Mandatory = $true)]
    [ValidateNotNullOrEmpty()]
    [string]$SignTool
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0

function Read-InfSections {
    param([string]$Path)

    $sections = @{}
    $current = $null
    $lineNumber = 0

    foreach ($line in (Get-Content -LiteralPath $Path)) {
        $lineNumber++
        $text = [string]$line
        $semicolon = $text.IndexOf(';')
        if ($semicolon -ge 0) { $text = $text.Substring(0, $semicolon) }
        $text = $text.Trim()
        if ($text.Length -eq 0) { continue }

        $sectionMatch = [regex]::Match($text, '^\[([^\]]+)\]$')
        if ($sectionMatch.Success) {
            $name = $sectionMatch.Groups[1].Value.Trim().ToLowerInvariant()
            if ($sections.ContainsKey($name)) {
                throw "INF line ${lineNumber}: duplicate section [$name]."
            }
            $sections[$name] = @()
            $current = $name
            continue
        }

        if ($null -eq $current) {
            throw "INF line ${lineNumber}: content appears before a section."
        }
        $sections[$current] += ,$text
    }

    if ($sections.Count -eq 0) { throw 'INF contains no sections.' }
    return $sections
}

function Get-InfSection {
    param(
        [hashtable]$Sections,
        [string]$Name
    )

    $key = $Name.ToLowerInvariant()
    if (-not $Sections.ContainsKey($key)) { throw "INF section [$Name] is missing." }
    return ,$Sections[$key]
}

function Unquote-InfValue {
    param([string]$Value)

    $text = $Value.Trim()
    if ($text.Length -ge 2 -and $text[0] -eq [char]'"' -and $text[$text.Length - 1] -eq [char]'"') {
        return $text.Substring(1, $text.Length - 2)
    }
    return $text
}

function Get-InfValue {
    param(
        [hashtable]$Sections,
        [string]$Section,
        [string]$Key
    )

    $values = @()
    foreach ($row in (Get-InfSection -Sections $Sections -Name $Section)) {
        $text = [string]$row
        $equals = $text.IndexOf('=')
        if ($equals -lt 1) { continue }
        $rowKey = $text.Substring(0, $equals).Trim()
        if ([string]::Equals($rowKey, $Key, [StringComparison]::OrdinalIgnoreCase)) {
            $values += $text.Substring($equals + 1).Trim()
        }
    }

    if ($values.Count -ne 1) {
        throw "INF [$Section] must contain exactly one '$Key' directive."
    }
    return (Unquote-InfValue -Value $values[0])
}

function Normalize-InfList {
    param([string]$Value)

    $parts = @($Value.Split(',') | ForEach-Object { $_.Trim() })
    return ($parts -join ',')
}

function Assert-InfValue {
    param(
        [hashtable]$Sections,
        [string]$Section,
        [string]$Key,
        [string]$Expected
    )

    $actual = Get-InfValue -Sections $Sections -Section $Section -Key $Key
    if ($actual -ine $Expected) {
        throw "INF [$Section] '$Key' does not match the reviewed contract."
    }
}

function Assert-InfContract {
    param([string]$Path)

    $sections = Read-InfSections -Path $Path
    Assert-InfSections -Sections $sections
}

function Assert-InfSections {
    param([hashtable]$Sections)

    Assert-InfValue -Sections $sections -Section 'Version' -Key 'Signature' -Expected '$WINDOWS NT$'
    Assert-InfValue -Sections $sections -Section 'Version' -Key 'Class' -Expected 'Sensor'
    Assert-InfValue -Sections $sections -Section 'Version' -Key 'ClassGuid' -Expected '{5175D334-C371-4806-B3BA-71FD53C9258D}'
    Assert-InfValue -Sections $sections -Section 'Version' -Key 'CatalogFile' -Expected 'SarabGnss.cat'

    $defaultDestination = $null
    $copyDestination = $null
    foreach ($row in @($sections['destinationdirs'])) {
        $text = [string]$row
        $equals = $text.IndexOf('=')
        if ($equals -lt 1) { continue }
        $key = $text.Substring(0, $equals).Trim()
        $value = Normalize-InfList -Value $text.Substring($equals + 1)
        if ($key -ieq 'DefaultDestDir') {
            if ($null -ne $defaultDestination) { throw 'INF has duplicate DefaultDestDir entries.' }
            $defaultDestination = $value
        } elseif ($key -ieq 'UMDFDrivers_CopyFiles') {
            if ($null -ne $copyDestination) { throw 'INF has duplicate UMDFDrivers_CopyFiles destinations.' }
            $copyDestination = $value
        }
    }
    $effectiveDestination = if ($null -ne $copyDestination) { $copyDestination } else { $defaultDestination }
    if ($effectiveDestination -ine '13') { throw 'INF SarabGnss.dll destination must be DIRID 13.' }

    $manufacturerModels = Normalize-InfList -Value (Get-InfValue -Sections $sections -Section 'Manufacturer' -Key '%ManufacturerName%')
    if ($manufacturerModels -ine 'Standard,NTamd64.10.0') {
        throw 'INF [Manufacturer] must target Standard,NTamd64.10.0.'
    }

    $model = Normalize-InfList -Value (Get-InfValue -Sections $sections -Section 'Standard.NTamd64.10.0' -Key '%SarabGnss.DeviceDesc%')
    if ($model -ine 'SarabGnss_Device,Root\SarabGnss') {
        throw 'INF model must install SarabGnss_Device for Root\SarabGnss.'
    }

    Assert-InfValue -Sections $sections -Section 'SourceDisksFiles' -Key 'SarabGnss.dll' -Expected '1,,'
    Assert-InfValue -Sections $sections -Section 'SarabGnss_Device.NT' -Key 'CopyFiles' -Expected 'UMDFDrivers_CopyFiles'
    $copyFiles = @($sections['umdfdrivers_copyfiles'])
    if ($copyFiles.Count -ne 1 -or [string]$copyFiles[0] -ine 'SarabGnss.dll') {
        throw 'INF UMDFDrivers_CopyFiles must contain only SarabGnss.dll.'
    }

    Assert-InfValue -Sections $sections -Section 'SarabGnss_Device.NT.Services' -Key 'AddService' -Expected 'WUDFRd,0x000001fa,WUDFRD_ServiceInstall'

    Assert-InfValue -Sections $sections -Section 'SarabGnss_Device.NT.Wdf' -Key 'UmdfService' -Expected 'SarabGnss, SarabGnss_Install'
    Assert-InfValue -Sections $sections -Section 'SarabGnss_Device.NT.Wdf' -Key 'UmdfServiceOrder' -Expected 'SarabGnss'
    Assert-InfValue -Sections $sections -Section 'SarabGnss_Device.NT.Wdf' -Key 'UmdfDispatcher' -Expected 'FileHandle'
    Assert-InfValue -Sections $sections -Section 'SarabGnss_Install' -Key 'ServiceBinary' -Expected '%13%\SarabGnss.dll'

    $enabledPattern = '^\s*HKLM\s*,\s*System\\CurrentControlSet\\Services\\SarabGnss\\Parameters\s*,\s*"?Enabled"?\s*,'
    foreach ($sectionRows in $sections.Values) {
        foreach ($row in $sectionRows) {
            if ([string]$row -match $enabledPattern) {
                throw 'INF must not overwrite the runtime-seeded Enabled parameter.'
            }
        }
    }
}

function Assert-X64NativeDll {
    param([string]$Path)

    $bytes = [System.IO.File]::ReadAllBytes($Path)
    if ($bytes.Length -lt 0x100 -or $bytes[0] -ne 0x4D -or $bytes[1] -ne 0x5A) {
        throw 'SarabGnss.dll is not a valid PE image.'
    }

    $peOffset = [BitConverter]::ToInt32($bytes, 0x3C)
    if ($peOffset -lt 0x40 -or ($peOffset + 24) -gt $bytes.Length) {
        throw 'SarabGnss.dll has an invalid PE header offset.'
    }
    if ($bytes[$peOffset] -ne 0x50 -or $bytes[$peOffset + 1] -ne 0x45 -or $bytes[$peOffset + 2] -ne 0 -or $bytes[$peOffset + 3] -ne 0) {
        throw 'SarabGnss.dll has no PE signature.'
    }

    $machine = [BitConverter]::ToUInt16($bytes, $peOffset + 4)
    $sectionCount = [BitConverter]::ToUInt16($bytes, $peOffset + 6)
    $optionalSize = [BitConverter]::ToUInt16($bytes, $peOffset + 20)
    $characteristics = [BitConverter]::ToUInt16($bytes, $peOffset + 22)
    $optionalOffset = $peOffset + 24

    if ($machine -ne 0x8664) { throw 'SarabGnss.dll is not an AMD64 image.' }
    if ($sectionCount -eq 0) { throw 'SarabGnss.dll has no PE sections.' }
    if ($optionalSize -lt 112 -or ($optionalOffset + $optionalSize) -gt $bytes.Length) {
        throw 'SarabGnss.dll has an invalid optional header.'
    }
    if ([BitConverter]::ToUInt16($bytes, $optionalOffset) -ne 0x20B) {
        throw 'SarabGnss.dll is not a PE32+ image.'
    }
    if (($characteristics -band 0x2000) -eq 0) {
        throw 'SarabGnss.dll is not marked as a DLL.'
    }

    $rvaCount = [BitConverter]::ToUInt32($bytes, $optionalOffset + 108)
    if ($rvaCount -gt 14) {
        $comDirectory = $optionalOffset + 112 + (14 * 8)
        if (($comDirectory + 8) -gt ($optionalOffset + $optionalSize)) {
            throw 'SarabGnss.dll has a truncated data-directory table.'
        }
        $comRva = [BitConverter]::ToUInt32($bytes, $comDirectory)
        $comSize = [BitConverter]::ToUInt32($bytes, $comDirectory + 4)
        if ($comRva -ne 0 -or $comSize -ne 0) {
            throw 'SarabGnss.dll contains a CLR header; a native UMDF DLL is required.'
        }
    }
}

function Assert-WhcpEku {
    param([System.Security.Cryptography.X509Certificates.X509Certificate2]$Certificate)

    $ekuExtensions = @($Certificate.Extensions | Where-Object { $_.Oid.Value -eq '2.5.29.37' })
    if ($ekuExtensions.Count -ne 1) { throw 'Catalog signer must have one EKU extension.' }
    $eku = New-Object System.Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension -ArgumentList @($ekuExtensions[0], $false)
    foreach ($oid in $eku.EnhancedKeyUsages) {
        if ($oid.Value -eq '1.3.6.1.4.1.311.10.3.5') { return }
    }
    throw 'Catalog signer lacks the WHCP Windows Hardware Driver Verification EKU (1.3.6.1.4.1.311.10.3.5); attestation .1 is not accepted.'
}

function Assert-MicrosoftCatalogSigner {
    param([string]$Path)

    $signature = Get-AuthenticodeSignature -LiteralPath $Path -ErrorAction Stop
    if ($signature.Status -ne [System.Management.Automation.SignatureStatus]::Valid) {
        throw "Catalog signature is not valid: $($signature.Status)."
    }

    $certificate = $signature.SignerCertificate
    if ($null -eq $certificate) { throw 'Catalog has no signer certificate.' }

    # A local test root can make Authenticode report Valid. Do not trust status
    # alone: require the Microsoft WHCP publisher identity and WHCP EKU.
    $commonName = $certificate.GetNameInfo([System.Security.Cryptography.X509Certificates.X509NameType]::SimpleName, $false)
    if ($commonName -cne 'Microsoft Windows Hardware Compatibility Publisher') {
        throw 'Catalog signer is not Microsoft Windows Hardware Compatibility Publisher.'
    }
    if ($certificate.Subject -notmatch '(?i)(^|,\s*)O=Microsoft Corporation(?:,|$)') {
        throw 'Catalog signer organization is not Microsoft Corporation.'
    }
    if ($certificate.Issuer -notmatch '(?i)(^|,\s*)O=Microsoft Corporation(?:,|$)') {
        throw 'Catalog signer issuer is not a Microsoft certificate authority.'
    }
    if ([string]::Equals($certificate.Subject, $certificate.Issuer, [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Catalog signer is self-signed.'
    }

    Assert-WhcpEku -Certificate $certificate
}

function Resolve-SignToolPath {
    param([string]$Path)

    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) {
        throw "SignTool was not found: $Path"
    }
    $item = Get-Item -LiteralPath $Path -Force
    if ($item.Name -ine 'signtool.exe') {
        throw 'SignTool path must point to signtool.exe.'
    }

    $resolved = Resolve-Path -LiteralPath $Path
    if ($resolved.Provider.Name -ne 'FileSystem') {
        throw 'SignTool must be a filesystem path.'
    }
    return $resolved.ProviderPath
}

function Invoke-SignToolMembership {
    param(
        [string]$SignToolPath,
        [string]$CatalogPath,
        [string]$FilePath
    )

    # No /pa: SignTool uses the Windows Driver Verification Policy. /c makes
    # membership in this exact catalog explicit instead of searching stores.
    $arguments = @('verify', '/q', '/c', $CatalogPath, $FilePath) |
        ForEach-Object { '"' + $_.Replace('"', '\"') + '"' }

    $startInfo = New-Object System.Diagnostics.ProcessStartInfo
    $startInfo.FileName = $SignToolPath
    $startInfo.Arguments = $arguments -join ' '
    $startInfo.UseShellExecute = $false
    $startInfo.CreateNoWindow = $true
    $startInfo.RedirectStandardOutput = $true
    $startInfo.RedirectStandardError = $true

    $process = New-Object System.Diagnostics.Process
    $process.StartInfo = $startInfo
    try {
        if (-not $process.Start()) { throw 'Could not start SignTool.' }
        $null = $process.StandardOutput.ReadToEnd()
        $null = $process.StandardError.ReadToEnd()
        $process.WaitForExit()
        if ($process.ExitCode -ne 0) {
            throw "SignTool driver-policy catalog membership failed for $([IO.Path]::GetFileName($FilePath)) (exit $($process.ExitCode))."
        }
    } finally {
        $process.Dispose()
    }
}

$resolvedDriver = Resolve-Path -LiteralPath $DriverDirectory
if ($resolvedDriver.Provider.Name -ne 'FileSystem') {
    throw 'DriverDirectory must be a filesystem path.'
}
$driverPath = $resolvedDriver.ProviderPath

$infPath = Join-Path $driverPath 'SarabGnss.inf'
$dllPath = Join-Path $driverPath 'SarabGnss.dll'
$catalogPath = Join-Path $driverPath 'SarabGnss.cat'

foreach ($requiredPath in @($infPath, $dllPath, $catalogPath)) {
    if (-not (Test-Path -LiteralPath $requiredPath -PathType Leaf)) {
        throw "Required driver file is missing: $requiredPath"
    }
}

$actualCatalogHash = (Get-FileHash -LiteralPath $catalogPath -Algorithm SHA256).Hash
if (-not [string]::Equals($actualCatalogHash, $ExpectedCatalogSha256, [StringComparison]::OrdinalIgnoreCase)) {
    throw 'Catalog SHA-256 does not match the approved submission.'
}

Assert-MicrosoftCatalogSigner -Path $catalogPath
Assert-InfContract -Path $infPath
Assert-X64NativeDll -Path $dllPath

$signToolPath = Resolve-SignToolPath -Path $SignTool
Invoke-SignToolMembership -SignToolPath $signToolPath -CatalogPath $catalogPath -FilePath $infPath
Invoke-SignToolMembership -SignToolPath $signToolPath -CatalogPath $catalogPath -FilePath $dllPath

Write-Output $driverPath
