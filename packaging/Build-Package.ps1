param(
    [Parameter(Mandatory)][string] $Version,
    [string] $PublishDir = "$PSScriptRoot/../artifacts/publish",
    [string] $OutputDir = "$PSScriptRoot/../artifacts",
    [switch] $Sign
)
$ErrorActionPreference = 'Stop'
if ($Version -notmatch '^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$') {
    throw 'Version must be a three-part version such as 0.1.0 (no v prefix).'
}
$parts = $Version.Split('.')
if ([long]$parts[0] -gt 255 -or [long]$parts[1] -gt 255 -or [long]$parts[2] -gt 65535) {
    throw 'Version exceeds Windows Installer limits (255.255.65535).'
}
$PublishDir = (Resolve-Path $PublishDir).Path
New-Item -ItemType Directory -Force $OutputDir | Out-Null
$OutputDir = (Resolve-Path $OutputDir).Path
Copy-Item "$PSScriptRoot/../LICENSE" "$PublishDir/LICENSE.txt" -Force
foreach ($file in @('script-warden.exe', 'e_sqlite3.dll')) {
    if (-not (Test-Path "$PublishDir/$file")) { throw "Missing published file: $file" }
}
$msi = Join-Path $OutputDir "script-warden-$Version-x64.msi"

function Sign-File([string] $Path) {
    & $script:SignTool sign /fd SHA256 /f $script:CertificateFile /p $env:CODE_SIGNING_PASSWORD `
        /tr https://timestamp.digicert.com /td SHA256 $Path
    if ($LASTEXITCODE -ne 0) { throw "Signing failed: $Path" }
    $signature = Get-AuthenticodeSignature $Path
    if ($signature.Status -ne 'Valid') { throw "Signature validation failed: $Path ($($signature.Status))" }
}

try {
    if ($Sign) {
        if (-not $env:CODE_SIGNING_PFX -or -not $env:CODE_SIGNING_PASSWORD) {
            throw 'Signing requires CODE_SIGNING_PFX (base64 PFX) and CODE_SIGNING_PASSWORD.'
        }
        $script:CertificateFile = Join-Path ([IO.Path]::GetTempPath()) "script-warden-signing-$([guid]::NewGuid()).pfx"
        [IO.File]::WriteAllBytes($script:CertificateFile, [Convert]::FromBase64String($env:CODE_SIGNING_PFX))
        $script:SignTool = (Get-ChildItem "${env:ProgramFiles(x86)}/Windows Kits/10/bin/*/x64/signtool.exe" |
            Sort-Object FullName -Descending | Select-Object -First 1).FullName
        if (-not $script:SignTool) { throw 'Windows SDK signtool.exe was not found.' }
        Get-ChildItem $PublishDir -Recurse -File |
            Where-Object Extension -In '.exe', '.dll' |
            ForEach-Object { Sign-File $_.FullName }
    }

    dotnet tool run wix build "$PSScriptRoot/Package.wxs" -arch x64 `
        -d "Version=$Version" -d "PublishDir=$PublishDir" -o $msi
    if ($LASTEXITCODE -ne 0) { throw 'WiX build failed.' }
    if ($Sign) { Sign-File $msi }
    Write-Output $msi
}
finally {
    if ($script:CertificateFile -and (Test-Path $script:CertificateFile)) {
        Remove-Item $script:CertificateFile -Force
    }
}
