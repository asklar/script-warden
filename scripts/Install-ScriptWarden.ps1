#Requires -Version 5.1
#Requires -RunAsAdministrator
[CmdletBinding(SupportsShouldProcess, ConfirmImpact = 'High')]
param(
    [switch]$EnableMonitoring
)

$ErrorActionPreference = 'Stop'
$bundle = $PSScriptRoot
$release = Get-Content -LiteralPath (Join-Path $bundle 'release-info.json') -Raw | ConvertFrom-Json
$architecture = $env:PROCESSOR_ARCHITEW6432
if (!$architecture) { $architecture = $env:PROCESSOR_ARCHITECTURE }
$architecture = switch ($architecture) {
    'AMD64' { 'x64' }
    'ARM64' { 'arm64' }
    default { throw "Unsupported Windows architecture: $architecture" }
}
if ($release.architecture -ne $architecture) {
    throw "This bundle is for $($release.architecture); download the $architecture release."
}
if ([Environment]::OSVersion.Version.Build -lt 18362) {
    throw 'Windows 10 version 1903 or later is required.'
}
$msix = Join-Path $bundle "ScriptWardenViewer_$architecture.msix"
$certificatePath = Join-Path $bundle 'viewer-test.cer'
$cli = Join-Path $bundle 'cli'
foreach ($file in @($msix, $certificatePath, (Join-Path $cli 'script-warden.exe'), (Join-Path $cli 'e_sqlite3.dll'))) {
    if (!(Test-Path -LiteralPath $file -PathType Leaf)) { throw "Release bundle is incomplete: $file" }
}
$certificate = [Security.Cryptography.X509Certificates.X509Certificate2]::new($certificatePath)
if ($certificate.Subject -ne 'CN=AppPublisher' -or $certificate.HasPrivateKey) {
    throw 'Unexpected release test certificate.'
}
$destination = Join-Path $env:ProgramFiles 'script-warden'
$action = "Trust TEST certificate $($certificate.Thumbprint) ($($certificate.Subject)) in LocalMachine\TrustedPeople; install the viewer for this Windows account and the CLI in $destination"
if ($EnableMonitoring) { $action += '; enable machine-wide monitoring of the default interpreters' }
Write-Warning 'This release uses a self-signed TEST certificate, not a publicly trusted production signing identity. Trust it only if you trust the release source. A new certificate is generated for each tag.'
if (!$PSCmdlet.ShouldProcess("Script Warden $($release.tag)", $action)) { return }

if (@(Get-Process -Name ScriptWardenViewer -ErrorAction SilentlyContinue).Count) {
    throw 'Close Script Warden before installing or upgrading. No files or certificate trust have been changed.'
}
foreach ($source in Get-ChildItem -LiteralPath $cli -Recurse -File) {
    $target = Join-Path $destination $source.FullName.Substring($cli.Length + 1)
    if (Test-Path -LiteralPath $target) {
        try {
            $stream = [IO.File]::Open($target, [IO.FileMode]::Open, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)
            $stream.Dispose()
        }
        catch [IO.IOException] {
            throw "Cannot replace $target because it is in use. Stop monitoring and close monitored shells/processes before upgrading. No files or certificate trust have been changed."
        }
    }
}
Import-Certificate -FilePath $certificatePath -CertStoreLocation Cert:\LocalMachine\TrustedPeople | Out-Null
New-Item -ItemType Directory -Path $destination -Force | Out-Null
Copy-Item -Path (Join-Path $cli '*') -Destination $destination -Recurse -Force -ErrorAction Stop
Add-AppxPackage -Path $msix -ForceUpdateFromAnyVersion -ErrorAction Stop
if ($EnableMonitoring) {
    & (Join-Path $destination 'script-warden.exe') install --no-copy
    if ($LASTEXITCODE -ne 0) { throw "Monitoring installation failed (exit $LASTEXITCODE). Review the output for partial changes." }
}
Write-Output "Installed viewer for $env:USERNAME and CLI with native dependencies in $destination."
if (!$EnableMonitoring) {
    Write-Output 'Monitoring hooks were not changed. Enable monitoring in the viewer Settings when ready.'
}
Write-Output "Test certificate thumbprint: $($certificate.Thumbprint). See native-viewer-install.md for removal instructions."
