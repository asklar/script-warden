# Try the native viewer

For implementation details, see the
[native viewer design and architecture](native-viewer-architecture.md).

## Tag releases

Pushing a tag such as `v1.2.3` creates a GitHub Release after both architecture
builds and tests pass. Download `script-warden-v1.2.3-win-x64.zip` or
`script-warden-v1.2.3-win-arm64.zip` from that release and extract the whole
directory. The ZIP includes the self-contained viewer MSIX, CLI and SQLite
native dependency, public test certificate, installation script, and guides.
Use the adjacent `.zip.sha256` file to check the downloaded ZIP's SHA256.

Open an administrator PowerShell window under the account that will use the
viewer, change to the extracted directory, and run:

```powershell
.\Install-ScriptWarden.ps1
```

The script displays the test certificate identity and asks for confirmation
before adding trust and installing. To also enable machine-wide monitoring,
run it with `-EnableMonitoring`; otherwise it leaves existing hooks unchanged.
`-WhatIf` previews the requested changes without installing.
The CLI is installed with all native dependencies; do not copy just the EXE.
Before upgrading an existing installation, close the viewer, stop monitoring,
and close monitored shells/processes so the installed executable can be replaced. The installer
reports in-use files rather than terminating user processes.
Each release is test-signed, not production-signed, and has a new certificate.
Only trust a release obtained from a source you trust.

## Manual CI builds

Pull request checks build and validate the packages without uploading artifacts.
To get downloadable builds, open **Actions > CI > Run workflow**, select the
branch to test, and start a manual run. Once it succeeds, open that run's
**Summary** and download and extract both artifacts for your Windows architecture
from its **Artifacts** section:

- `script-warden-viewer-x64` or `script-warden-viewer-arm64`: the viewer MSIX
  for that architecture, its public test certificate, and this guide.
- `script-warden-win-x64` or `script-warden-win-arm64`: the self-contained
  `script-warden.exe` CLI and monitoring redirector, including the browser
  viewer, plus `e_sqlite3.dll`. No .NET runtime is needed. Keep both files together.

Use the ARM64 artifacts on Windows on Arm and the x64 artifacts on Intel or
AMD Windows PCs. To check your architecture, open **Settings > System > About**
and read **System type**. Choose the same architecture for both artifacts.

The viewer bundles .NET and the Windows App SDK. It requires Windows 10 version
1903 or later. Script preview uses the native WinUIEdit/Scintilla control with
syntax highlighting and read-only selection/copy; no WebView2 Runtime is
required. These artifacts are test builds; use a disposable test machine without
an existing Script Warden installation. The CLI executable is unsigned.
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

For ARM64, use `.\ScriptWardenViewer_arm64.msix` instead. Use the certificate
from the same viewer artifact as the MSIX you install.

To install the monitoring engine and enable monitoring, open a normal
PowerShell window in the directory containing the extracted
`script-warden.exe` and run:

```powershell
.\script-warden.exe install
.\script-warden.exe status
```

Approve the administrator prompt. This copies the executable and its SQLite
dependency to `%ProgramFiles%\script-warden` and installs machine-wide
interpreter hooks affecting all users. Review the command output for skipped
hooks or errors; hooks belonging to other tools are not replaced. If an
existing installed executable is in use, the command may keep that older
copy rather than replace it; check the output before assuming you are running
the PR build. Do not use `--no-copy` from the extracted download directory:
hooks must point to a stable location that remains available to all users.

Launch **Script Warden** from the Start menu without elevation. The
viewer uses **Events**, **Analysis**, and **Settings** navigation. In Settings,
the master monitoring switch turns off all Script Warden hooks, or turns on
every supported interpreter, with one administrator approval. It is on while
any interpreter is monitored; the summary shows how many are on. Individual
interpreter switches let you choose a subset. Each status includes both the 32-bit and 64-bit hooks;
hooks belonging to other tools are not replaced. Capture pause and exclusions
are separate, per-user preferences applied with **Save capture settings**.
Some SYSTEM capture data may be unavailable to an unelevated viewer.

Select an event and use **Details** for its metadata or **Scripts** for its
captured content. Script lines wrap by default; turn off **Wrap lines** to
inspect the original line layout with horizontal scrolling. Wrapping changes
only the preview, not the captured text or the bytes written by **Save script**.
The preview follows Windows text size and contrast-theme settings.
At narrow widths, Events and Analysis show one list or detail pane at a time;
use **Back to events** or **Back to categories** to return to the list.

Monitoring status updates automatically when hooks change outside the app,
using registry notifications rather than a polling timer. File notifications
refresh captured events and capture settings. Unsaved capture preferences are
preserved if an external change arrives; use **Reload settings** to discard
your edits and load the external settings.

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
