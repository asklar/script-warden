[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('x64', 'arm64')][string]$Architecture,
    [Parameter(Mandatory)][string]$Tag,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [string]$WinApp = 'winapp'
)

$ErrorActionPreference = 'Stop'
if ($Tag -notmatch '^v([1-9]\d*|0)\.(\d+)\.(\d+)(-[0-9A-Za-z]+(?:[.-][0-9A-Za-z]+)*)?$') {
    throw 'Release tags must be vMAJOR.MINOR.PATCH with an optional prerelease suffix.'
}
$numbers = @([int]$Matches[1], [int]$Matches[2], [int]$Matches[3])
if ($numbers[0] -eq 0 -or @($numbers | Where-Object { $_ -gt 65535 }).Count) {
    throw 'MSIX requires a major version of at least 1 and version components no larger than 65535.'
}
$revision = if ($env:GITHUB_RUN_NUMBER) { [int]$env:GITHUB_RUN_NUMBER } else { 0 }
if ($revision -gt 65535 -or $revision -lt 0) { throw 'The release run number exceeds the MSIX revision range.' }
$version = ($numbers -join '.') + ".$revision"
$repo = Split-Path $PSScriptRoot -Parent
$output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
New-Item -ItemType Directory -Path $output -Force | Out-Null
$bundle = Join-Path $output "script-warden-$Tag-win-$Architecture"
if (Test-Path -LiteralPath $bundle) { throw "Choose a fresh output directory; bundle already exists: $bundle" }
New-Item -ItemType Directory -Path $bundle | Out-Null
$cli = Join-Path $bundle 'cli'
$certificate = Join-Path $output "viewer-$Architecture.pfx"
$publicCertificate = [IO.Path]::ChangeExtension($certificate, '.cer')
$password = [Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
if ($env:GITHUB_ACTIONS -eq 'true') { Write-Output "::add-mask::$password" }

Push-Location $repo
try {
    & npm.cmd --prefix web ci
    if ($LASTEXITCODE -ne 0) { throw 'Web dependency restore failed.' }
    & npm.cmd --prefix web run build
    if ($LASTEXITCODE -ne 0) { throw 'Web UI build failed.' }
    & dotnet publish src\ScriptWarden\ScriptWarden.csproj -c Release -r "win-$Architecture" -o $cli
    if ($LASTEXITCODE -ne 0) { throw 'Native AOT CLI publish failed.' }
    foreach ($required in @('script-warden.exe', 'e_sqlite3.dll')) {
        if (!(Test-Path -LiteralPath (Join-Path $cli $required))) { throw "CLI publish is missing $required." }
    }
    Get-ChildItem -LiteralPath $cli -Filter '*.pdb' -File | Remove-Item
    & $WinApp cert generate --manifest src\ScriptWarden.Viewer\Package.appxmanifest --output $certificate --password $password --export-cer
    if ($LASTEXITCODE -ne 0) { throw 'Test certificate generation failed.' }
    $msix = Join-Path $bundle "ScriptWardenViewer_$Architecture.msix"
    $viewer = 'src\ScriptWarden.Viewer\ScriptWardenViewer.csproj'
    $layout = Join-Path $output "viewer-layout-$Architecture"
    & dotnet publish $viewer -c Release -r "win-$Architecture" "-p:Platform=$Architecture" --self-contained true -p:WindowsAppSDKSelfContained=true -o $layout
    if ($LASTEXITCODE -ne 0) { throw 'Self-contained viewer publish failed.' }
    $targetDirectory = & dotnet msbuild $viewer -nologo -p:Configuration=Release "-p:Platform=$Architecture" "-p:RuntimeIdentifier=win-$Architecture" -getProperty:TargetDir
    if ($LASTEXITCODE -ne 0) { throw 'Could not resolve the generated viewer manifest.' }
    [xml]$releaseManifest = Get-Content -LiteralPath (Join-Path "$targetDirectory".Trim() 'AppxManifest.xml')
    $releaseManifest.Package.Identity.Version = $version
    $versionedManifest = Join-Path $layout 'AppxManifest.xml'
    $releaseManifest.Save($versionedManifest)
    & $WinApp package $layout --manifest $versionedManifest --exe ScriptWardenViewer.exe --cert $certificate --cert-password $password --output $msix
    if ($LASTEXITCODE -ne 0) { throw 'Viewer MSIX packaging failed.' }
    $archive = [IO.Compression.ZipFile]::OpenRead($msix)
    try {
        foreach ($required in @('coreclr.dll', 'WinUIEditor.dll', 'WinUIEditorCsWinRT.dll', 'WinUIEditor.pri')) {
            if (!$archive.GetEntry($required)) { throw "MSIX is missing $required." }
        }
        $reader = [IO.StreamReader]::new($archive.GetEntry('AppxManifest.xml').Open())
        try { [xml]$manifest = $reader.ReadToEnd() } finally { $reader.Dispose() }
        if ($manifest.Package.Identity.Version -ne $version) { throw 'MSIX version does not match the release tag.' }
    } finally { $archive.Dispose() }
    Copy-Item -LiteralPath $publicCertificate -Destination (Join-Path $bundle 'viewer-test.cer')
    Copy-Item -LiteralPath (Join-Path $repo 'scripts\Install-ScriptWarden.ps1') -Destination (Join-Path $bundle 'Install-ScriptWarden.ps1')
    Copy-Item -LiteralPath (Join-Path $repo 'docs\native-viewer-install.md') -Destination $bundle
    Copy-Item -LiteralPath (Join-Path $repo 'docs\native-viewer-architecture.md') -Destination $bundle
    Copy-Item -LiteralPath (Join-Path $repo 'LICENSE') -Destination $bundle
    @{ tag = $Tag; architecture = $Architecture; packageVersion = $version; signing = 'self-signed-test-certificate' } |
        ConvertTo-Json | Set-Content -LiteralPath (Join-Path $bundle 'release-info.json') -Encoding utf8
    Get-ChildItem -LiteralPath $bundle -Recurse -File | ForEach-Object {
        $relative = $_.FullName.Substring($bundle.Length + 1).Replace('\', '/')
        '{0}  {1}' -f (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant(), $relative
    } | Set-Content -LiteralPath (Join-Path $bundle 'SHA256SUMS.txt') -Encoding ascii
    $zip = "$bundle.zip"
    Compress-Archive -LiteralPath $bundle -DestinationPath $zip -CompressionLevel Optimal
    '{0}  {1}' -f (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant(), ([IO.Path]::GetFileName($zip)) |
        Set-Content -LiteralPath "$zip.sha256" -Encoding ascii
    Write-Output "Release bundle: $zip"
}
finally {
    Pop-Location
    if (Test-Path -LiteralPath $certificate) { Remove-Item -LiteralPath $certificate -Force }
}
