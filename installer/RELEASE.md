# Location Console 1.0.0 for Windows 11 x64

## Build with the existing Sarab v1.0.6 driver

Run `installer\Build-BundledSarab.ps1` to create
`LocationConsole-Setup-1.0.0-x64-Sarab-TestSigned.msi` in `installer\build\candidates`.
This channel embeds the original, pinned catalog, INF and DLL, not the upstream
setup executable or test certificate. It is only usable where Windows policy
accepts that driver. It does not weaken the production driver checks below.
Before distribution, test install, location read-back, uninstall, and failure
rollback on a separate machine, including a non-default new direct child of
native Program Files. Verify the legacy UMDF binary is no longer active and
check for any residual driver files after reboot; do not delete shared files.

`LocationConsole-Setup-1.0.0-x64-Preview.msi` is application-only. It requires
an existing, working Sarab driver. Keep it separate from the release candidate.
The release MSI is per-machine and installs the console, map libraries, pinned
Sarab CLI and virtual GNSS driver from one local file. Driver setup does not
import certificates or change TESTSIGNING, Secure Boot, Windows location privacy,
or any Sarab service, device, or configuration owned by another installation.
The console requests Windows administrator approval at launch; the driver starts
with virtual location turned off. Tiles require network access; typed coordinates do not.

## Build a candidate

Obtain the approved Windows 11 x64 production-signed driver package and its
approved catalog SHA-256 from the driver publisher or signing submission. The
input folder must contain `SarabGnss.inf`, `SarabGnss.cat`, and `SarabGnss.dll`.
The public Sarab v1.0.6 driver is self-signed and is not a release input. Signing
the MSI with an application certificate does not authorize the driver.

The candidate must use `ROOT\SarabGnss`, the Sensor class, and the existing
Sarab v1.0.6 control contract. It runs the UMDF DLL from the Driver Store (DIRID
13); its INF must not overwrite the initial `Enabled=0` value. Validate the final
INF with the target WDK and the driver publisher. The build verifies the staged
catalog and both of its members; it does not certify driver compatibility.
Check the driver's runtime registry accesses against the applicable WHCP
isolation requirements. If the driver has to change how it stores settings,
update the console and installer to match before signing and qualification.

On the build machine, use PowerShell, WiX 3.14.1 (including `sdk`), and a trusted
Windows SDK `signtool.exe`. From the workspace:

```powershell
& .\installer\Build-ReleaseCandidate.ps1 `
  -DriverDirectory 'C:\path\to\approved-driver' `
  -ExpectedCatalogSha256 '<approved 64-character SHA-256>' `
  -SignTool 'C:\path\to\Windows SDK\x64\signtool.exe'
```

The script emits `LocationConsole-Setup-1.0.0-x64-Candidate.msi` under
`installer\build\candidates` by default. This is not a release. Sign the MSI
with the app publisher's certificate, then qualify that exact signed artifact.
The distribution name after qualification is `LocationConsole-Setup-1.0.0-x64.msi`.

## Installer regression checks

From the repository root in x64 Windows PowerShell 5.1 with the WiX SDK available,
run `& .\installer\Test-DriverActions.ps1`. On a machine without the Sarab test
root, add `-Catalog .\sarab\app\SarabGnss.cat` to exercise the driver-store
wrapper error with the original test catalog. These checks do not install a driver.

On a clean disposable machine, launch the test MSI from a normal terminal with
`& .\installer\Install-LocationConsole.ps1 -Package <path-to-msi>`. Approve UAC
and check the printed log for CLR v4 activation. If Windows rejects the catalog,
verify the dialog reports the native staging code and the transaction rolls back.
Check the matching SarabGnss.inf entry in `%windir%\INF\setupapi.dev.log` for
the underlying trust error (e.g. `0x800B0109`). Verify that both the machine
Root and TrustedPublisher stores are unchanged. Repeat from an elevated terminal.

For distribution, obtain the approved WHCP package from the driver publisher,
pin its catalog digest independently, and rebuild via the candidate command above.
Do not promote the test MSI by signing or renaming it. Repeat the checks below
with the signed candidate and no test certificates present.

## Release checks on a disposable Windows 11 x64 machine

1. Start with Secure Boot enabled, test signing off, no Sarab test certificate
   or driver. Install offline, check the Sensor device is started and that the
   console opens from Start, and verify no test watermark or security changes.
2. Check the initial disabled state. Apply a test position with altitude and
   accuracy, verify independent Windows location read-back, then stop it.
   Verify map selection separately with a network connection.
3. Uninstall from Installed apps. Check that the exact installed device, OEM
   package, app files, Start shortcut, and private config/ownership records are
   gone. Keep Windows shared caches and pre-existing data. Test the restart
   path as well and repeat the checks after reboot.
4. Repeat with an existing Sarab install and with an injected failure after
   driver attachment. Verify the conflict is non-destructive and rollback does
   not leave the new virtual sensor, OEM package, or settings behind. Also
   verify that uninstall never detaches a second device using the same INF.
   Record pass/fail and the Windows version before making the candidate distributable.
