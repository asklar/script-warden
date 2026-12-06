param(
    [Parameter(Mandatory)][string] $Version,
    [Parameter(Mandatory)][string] $InstallerPath,
    [string] $OutputDir = "$PSScriptRoot/../artifacts/winget"
)
$ErrorActionPreference = 'Stop'
if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw 'Expected a three-part package version.' }
$InstallerPath = (Resolve-Path $InstallerPath).Path
$expectedName = "script-warden-$Version-x64.msi"
if ((Split-Path $InstallerPath -Leaf) -ne $expectedName) { throw "Expected installer named $expectedName." }
$installer = New-Object -ComObject WindowsInstaller.Installer
$database = $installer.OpenDatabase($InstallerPath, 0)
$view = $database.OpenView("SELECT ``Value`` FROM ``Property`` WHERE ``Property`` = 'ProductCode'")
$view.Execute()
$productCode = $view.Fetch().StringData(1)
$versionView = $database.OpenView("SELECT ``Value`` FROM ``Property`` WHERE ``Property`` = 'ProductVersion'")
$versionView.Execute()
if ($versionView.Fetch().StringData(1) -ne $Version) { throw 'MSI version does not match manifest version.' }
$sha256 = (Get-FileHash $InstallerPath -Algorithm SHA256).Hash
$directory = Join-Path $OutputDir "manifests/a/asklar/script-warden/$Version"
New-Item -ItemType Directory -Force $directory | Out-Null
$common = "PackageIdentifier: asklar.script-warden`nPackageVersion: $Version"
@"
# yaml-language-server: `$schema=https://aka.ms/winget-manifest.version.1.10.0.schema.json
$common
DefaultLocale: en-US
ManifestType: version
ManifestVersion: 1.10.0
"@ | Set-Content "$directory/asklar.script-warden.yaml" -Encoding utf8NoBOM
@"
# yaml-language-server: `$schema=https://aka.ms/winget-manifest.installer.1.10.0.schema.json
$common
InstallerType: wix
Scope: machine
InstallModes:
- silent
- silentWithProgress
UpgradeBehavior: install
Commands:
- script-warden
Installers:
- Architecture: x64
  InstallerUrl: https://github.com/asklar/script-warden/releases/download/v$Version/$expectedName
  InstallerSha256: $sha256
  ProductCode: '$productCode'
ManifestType: installer
ManifestVersion: 1.10.0
"@ | Set-Content "$directory/asklar.script-warden.installer.yaml" -Encoding utf8NoBOM
@"
# yaml-language-server: `$schema=https://aka.ms/winget-manifest.defaultLocale.1.10.0.schema.json
$common
PackageLocale: en-US
Publisher: asklar
PublisherUrl: https://github.com/asklar
PublisherSupportUrl: https://github.com/asklar/script-warden/issues
PackageName: script-warden
PackageUrl: https://github.com/asklar/script-warden
License: MIT
LicenseUrl: https://github.com/asklar/script-warden/blob/v$Version/LICENSE
ShortDescription: Record and review scripts running on your Windows machine.
Description: |-
  Captures script-host launches and script content for review in a local web viewer.
  Monitoring is opt-in, machine-wide, and requires administrator approval.
  Captured data stays on your machine. Installing the package does not enable monitoring.
Tags:
- scripts
- powershell
- monitoring
ManifestType: defaultLocale
ManifestVersion: 1.10.0
"@ | Set-Content "$directory/asklar.script-warden.locale.en-US.yaml" -Encoding utf8NoBOM
Write-Output $directory
