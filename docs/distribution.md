# Windows distribution

script-warden uses one **offline, per-machine x64 MSI** for WinGet and the Microsoft Store's
unpackaged Win32 route. It does not use MSIX: monitoring relies on an elevated, machine-wide
IFEO debugger registration at a stable Program Files path. The supported OS is Windows 10
22H2 or Windows 11 on x64. Other architectures are not packaged yet.

The MSI installs the Native AOT executable and native SQLite library, adds its directory to
the system PATH, and creates a Start menu shortcut that runs `script-warden serve`. No runtime
or network downloads are required during installation. Monitoring remains opt-in:
`script-warden install` prompts for administrator approval. An ordinary capture or viewer
launch runs as the invoking user.

Major upgrades keep the same installation path and retain monitoring. Downgrades are blocked.
Uninstall runs `script-warden uninstall --exe-path DIR` before removing the executable, and
checks its exit code. Only hooks with an exact, case-insensitive match to that installation's
quoted executable plus `shim` are removed; hooks pointing to portable copies or other tools
are left alone. Captured data, configuration, and taxonomies are retained. Windows Installer
may request a restart when files are in use; close the viewer before upgrading.

## Build a preview

On Windows with the .NET 10 SDK, Node 20+, and the MSVC Native AOT toolchain:

```powershell
cd web
npm ci
npm run build
cd ..
dotnet publish src/ScriptWarden/ScriptWarden.csproj -c Release -r win-x64 -p:Version=0.1.0 -o artifacts/publish
dotnet tool restore
./packaging/Build-Package.ps1 -Version 0.1.0
./packaging/New-WinGetManifest.ps1 -Version 0.1.0 -InstallerPath artifacts/script-warden-0.1.0-x64.msi
```

Versions must have three numeric parts within MSI limits (`255.255.65535`). The application
version and MSI version must match. `Build-Package.ps1` consumes the entire publish directory
(excluding PDBs), rather than assuming the executable is the only runtime file.

PR CI builds two unsigned versions and tests silent install, native SQLite, the embedded
viewer, upgrade with monitoring retained, downgrade rejection, scoped monitoring removal,
PATH cleanup, and preservation of user data. `Test-Package.ps1` changes HKLM: run it **only
on disposable Windows test machines**. Preview artifacts are not Store-ready.

## Sign and release

Create a GitHub Actions environment named `distribution`, preferably with required reviewer
approval. Add these environment secrets:

| Secret | Value |
| --- | --- |
| `CODE_SIGNING_PFX` | Base64-encoded PFX containing the code-signing certificate and private key |
| `CODE_SIGNING_PASSWORD` | PFX password |

The certificate must chain to a CA in the Microsoft Trusted Root Program. A self-signed
certificate is insufficient. Use an exportable certificate only if your issuer and security
policy allow it. If signing uses a hardware-backed key or a cloud signing service, adapt
`Sign-File` and the signing step to that service; do not export an otherwise non-exportable key.
Never commit keys or certificates. The temporary PFX is deleted after signing.

Run **Distribution release** manually from the reviewed commit with its version (no `v`
prefix). It tests the app, signs every published EXE/DLL with SHA-256 and a timestamp, builds
and signs the MSI, verifies signatures, and creates a **draft** GitHub release. Assets include
the signed MSI, portable ZIP, WinGet manifest ZIP, and `SHA256SUMS.txt`. Missing signing
credentials or invalid signatures fail the workflow; it never falls back to an unsigned release.

Before publishing the draft, install the signed MSI on a clean supported Windows machine and
verify enabling monitoring, a script launch, the viewer, upgrade, and removal. Confirm the
signature with `Get-AuthenticodeSignature`. Preserve the versioned release URL and its exact
bytes permanently once submitted. Never replace an existing version's MSI; rebuilds need a
new version. The workflow rejects an existing version tag.

## WinGet submission

After publishing the release, extract the manifest ZIP and validate its version directory:

```powershell
winget validate --manifest manifests/a/asklar/script-warden/0.1.0
winget settings --enable LocalManifestFiles
winget install --manifest manifests/a/asklar/script-warden/0.1.0
```

The generated manifests use the final signed MSI's SHA-256, actual MSI ProductCode, a
version-specific GitHub release URL, machine scope, and MSI's native silent switches.
`UpgradeBehavior: install` allows MSI major upgrades to retain monitoring.
Submit the directory in a PR to
[microsoft/winget-pkgs](https://github.com/microsoft/winget-pkgs), following its
[submission instructions](https://github.com/microsoft/winget-pkgs/blob/master/CONTRIBUTING.md).
Repeat for each new release; manifest generation does not itself publish to WinGet.

## Microsoft Store submission

Reserve **script-warden** in Partner Center under your publisher account and submit it using
the **MSI/EXE (unpackaged Win32)** option. The same signed release MSI is the offline installer.
Do not submit the unsigned CI preview or the portable ZIP.

| Submission field | Value |
| --- | --- |
| Package URL | `https://github.com/asklar/script-warden/releases/download/v<VERSION>/script-warden-<VERSION>-x64.msi` |
| Architecture | x64 |
| Silent install arguments | `/qn /norestart` |
| Silent uninstall | MSI product uninstall, `/qn /norestart` |
| Successful installer exit codes | `0`; `3010` means success with restart required |
| Privacy policy | `https://github.com/asklar/script-warden/blob/main/docs/privacy.md` (after this PR merges) |
| Support URL | `https://github.com/asklar/script-warden/issues` |

Complete the Store listing, age rating, pricing/availability, and screenshots. Use screenshots
containing synthetic data, never private captured scripts. Describe that monitoring is opt-in,
requires administrator approval, affects all users, and captures potentially sensitive
command lines and script contents locally. Include instructions for starting/stopping
monitoring and explain that removing the app retains captured data.

Certification notes should explain the IFEO debugger mechanism and transparent interpreter
relaunch, why elevation is required, and how to test monitoring and removal. The account,
reserved name, signing certificate, listing, and certification approval are publisher-side
requirements, not supplied by this repository. For each update, submit a **new immutable
versioned URL** in Partner Center.

References:
[Store Win32 distribution](https://learn.microsoft.com/en-us/windows/apps/distribute-through-store/how-to-distribute-your-win32-app-through-microsoft-store),
[MSI/EXE requirements](https://learn.microsoft.com/en-us/windows/apps/publish/publish-your-app/msi/app-package-requirements).
