# Try the native viewer

Download and extract the `script-warden-viewer-x64` artifact from the pull
request's **CI** workflow run. It contains an x64 MSIX, its public test
certificate, and this guide. The viewer requires Windows 10 version 1809 or
later and the Microsoft Edge WebView2 Runtime.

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

Launch **ScriptWardenViewer** from the Start menu without elevation. To remove
the application, uninstall it from Windows Settings. To remove trust afterwards,
open an administrator PowerShell window in the extracted artifact directory:

```powershell
$thumbprint = (Get-PfxCertificate .\viewer-test.cer).Thumbprint
Remove-Item "Cert:\LocalMachine\TrustedPeople\$thumbprint"
```

The viewer is separate from the monitoring engine. Monitoring controls expect
the existing `script-warden.exe` CLI at
`%ProgramFiles%\script-warden\script-warden.exe`; installing the viewer does
not install or remove monitoring hooks. Enabling or disabling machine-wide
monitoring requires administrator approval. Capture pause is a separate setting.
Some SYSTEM capture data may be unavailable to an unelevated viewer.
