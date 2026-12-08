# Try the native viewer

Download and extract both artifacts from the same pull request **CI** workflow
run:

- `script-warden-viewer-x64`: the x64 viewer MSIX, its public test certificate,
  and this guide.
- `script-warden-win-x64`: the self-contained `script-warden.exe` CLI and
  monitoring redirector, including the browser viewer. No .NET runtime is
  needed for this executable.

The viewer requires Windows 10 version 1809 or later and the Microsoft Edge
WebView2 Runtime. These artifacts are test builds; use a disposable test machine
without an existing Script Warden installation. The CLI executable is unsigned.
Download artifacts only from a workflow run you trust.

The package is signed with a new self-signed certificate for each workflow run,
not a production certificate. Only trust an artifact obtained from a workflow
run you trust. Installing the certificate grants trust to packages signed with
its corresponding private key. Administrator approval is required to add or
remove that trust.

In an **administrator** PowerShell window, change to the extracted artifact
directory and run:

```powershell
Import-Certificate -FilePath .\viewer-test.cer -CertStoreLocation Cert:\LocalMachine\TrustedPeople
```

In a normal PowerShell window in the same directory, install the package:

```powershell
Add-AppxPackage .\ScriptWardenViewer_x64.msix
```

To install the monitoring engine and enable monitoring, open a normal
PowerShell window in the directory containing the extracted
`script-warden.exe` and run:

```powershell
.\script-warden.exe install
.\script-warden.exe status
```

Approve the administrator prompt. This copies the executable to
`%ProgramFiles%\script-warden\script-warden.exe` and installs machine-wide
interpreter hooks affecting all users. Review the command output for skipped
hooks or errors; hooks belonging to other tools are not replaced. If an
existing installed executable is in use, the command may keep that older
copy rather than replace it; check the output before assuming you are running
the PR build. Do not use `--no-copy` from the extracted download directory:
hooks must point to a stable location that remains available to all users.

Launch **ScriptWardenViewer** from the Start menu without elevation. The
viewer can enable or disable hooks using the installed CLI; capture pause is a
separate setting. Some SYSTEM capture data may be unavailable to an unelevated
viewer.

To stop monitoring, run `.\script-warden.exe uninstall` from the extracted
CLI directory and approve the administrator prompt. This removes Script
Warden's hooks but leaves the installed executable and captured data in place.
Verify the result with `.\script-warden.exe status`.

To remove the application, uninstall it from Windows Settings. To remove trust
afterwards, open an administrator PowerShell window in the extracted viewer
artifact directory:

```powershell
$thumbprint = (Get-PfxCertificate .\viewer-test.cer).Thumbprint
Remove-Item "Cert:\LocalMachine\TrustedPeople\$thumbprint"
```
