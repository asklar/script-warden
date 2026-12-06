param(
    [Parameter(Mandatory)][string] $InstallerPath,
    [Parameter(Mandatory)][string] $UpgradeInstallerPath,
    [Parameter(Mandatory)][string] $UpgradeVersion
)
$ErrorActionPreference = 'Stop'
$InstallerPath = (Resolve-Path $InstallerPath).Path
$UpgradeInstallerPath = (Resolve-Path $UpgradeInstallerPath).Path
$root = 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options'
$exe = "$env:ProgramFiles/script-warden/script-warden.exe"
$installedHook = "`"$($exe.Replace('/', '\'))`" shim"
$portableHook = '"C:\portable\script-warden.exe" shim'
$data = Join-Path $env:RUNNER_TEMP "script-warden-package-test-$([guid]::NewGuid())"
$env:SCRIPT_WARDEN_DATA = $data
$installed = $false
$activeInstallerPath = $InstallerPath
$createdHooks = $false

function Invoke-Msi([string] $Arguments, [int[]] $Expected = @(0, 3010)) {
    $log = Join-Path $env:RUNNER_TEMP "msi-$([guid]::NewGuid()).log"
    $process = Start-Process msiexec.exe -ArgumentList "$Arguments /qn /norestart /l*v `"$log`"" -Wait -PassThru
    if ($process.ExitCode -notin $Expected) {
        Get-Content $log | Write-Output
        throw "msiexec failed with exit code $($process.ExitCode)."
    }
}

function Assert-PathEntry([bool] $Expected) {
    $path = [Environment]::GetEnvironmentVariable('PATH', 'Machine').Split(';')
    $found = @($path | Where-Object { $_.TrimEnd('\') -ieq (Split-Path $exe).Replace('/', '\') }).Count -gt 0
    if ($found -ne $Expected) { throw "Unexpected machine PATH entry (expected $Expected)." }
}

try {
    # Run only on disposable Windows CI runners. Never touch an existing monitoring setup.
    foreach ($image in @('wscript.exe', 'cscript.exe')) {
        if (Test-Path "$root/$image") { throw "Refusing to modify existing IFEO key for $image." }
    }
    Invoke-Msi "/i `"$InstallerPath`""
    $installed = $true
    if (-not (Test-Path $exe) -or -not (Test-Path "$(Split-Path $exe)/e_sqlite3.dll")) {
        throw 'MSI did not install the executable and native SQLite dependency.'
    }
    Assert-PathEntry $true
    if (-not (Test-Path "$env:ProgramData/Microsoft/Windows/Start Menu/Programs/script-warden/script-warden.lnk")) {
        Get-ChildItem "$env:ProgramData/Microsoft/Windows/Start Menu", "$env:APPDATA/Microsoft/Windows/Start Menu" `
            -Recurse -Filter '*warden*' | Select-Object FullName | Write-Output
        throw 'Viewer shortcut is missing.'
    }
    foreach ($image in @('powershell.exe', 'cmd.exe', 'pwsh.exe', 'cscript.exe', 'wscript.exe')) {
        if (Get-ItemProperty "$root/$image" -Name Debugger -ErrorAction SilentlyContinue) {
            throw 'Installing the MSI unexpectedly enabled monitoring.'
        }
    }
    & $exe analyze --json
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path "$data/analysis.db")) {
        throw 'Installed application failed to use native SQLite.'
    }
    $server = Start-Process $exe -ArgumentList 'serve --no-open --port 18787' -PassThru
    try {
        $response = $null
        for ($attempt = 0; $attempt -lt 30; $attempt++) {
            try { $response = Invoke-WebRequest 'http://localhost:18787/' }
            catch [System.Net.Http.HttpRequestException] { Start-Sleep -Seconds 1; continue }
            break
        }
        if (-not $response -or $response.Content -notmatch '<html') { throw 'Embedded viewer did not load.' }
    }
    finally {
        if (-not $server.HasExited) { Stop-Process -Id $server.Id -Force }
    }

    $createdHooks = $true
    New-Item "$root/wscript.exe" -Force | Out-Null
    Set-ItemProperty "$root/wscript.exe" -Name Debugger -Value $installedHook
    New-Item "$root/cscript.exe" -Force | Out-Null
    Set-ItemProperty "$root/cscript.exe" -Name Debugger -Value $portableHook

    Invoke-Msi "/i `"$UpgradeInstallerPath`""
    $activeInstallerPath = $UpgradeInstallerPath
    if ((& $exe version) -ne "script-warden $UpgradeVersion.0") { throw 'Upgrade did not replace the executable.' }
    if ((Get-ItemProperty "$root/wscript.exe").Debugger -ne $installedHook) {
        throw 'Major upgrade removed monitoring.'
    }
    Assert-PathEntry $true
    Invoke-Msi "/i `"$InstallerPath`"" @(1603)
    if ((& $exe version) -ne "script-warden $UpgradeVersion.0") { throw 'Downgrade was not blocked.' }

    Invoke-Msi "/x `"$UpgradeInstallerPath`""
    $installed = $false
    if (Get-ItemProperty "$root/wscript.exe" -Name Debugger -ErrorAction SilentlyContinue) {
        throw 'Uninstall left a hook pointing to the removed executable.'
    }
    if ((Get-ItemProperty "$root/cscript.exe").Debugger -ne $portableHook) {
        throw 'Uninstall removed monitoring owned by a different installation.'
    }
    if (Test-Path $exe) { throw 'Uninstall left the executable behind.' }
    Assert-PathEntry $false
    if (-not (Test-Path "$data/analysis.db")) { throw 'Uninstall deleted captured user data.' }
}
finally {
    if ($installed) { Invoke-Msi "/x `"$activeInstallerPath`"" @(0, 3010, 1605) }
    if ($createdHooks) {
        foreach ($image in @('wscript.exe', 'cscript.exe')) {
            $key = "$root/$image"
            $value = (Get-ItemProperty $key -ErrorAction SilentlyContinue).Debugger
            if ($value -in @($installedHook, $portableHook)) {
                Remove-ItemProperty $key -Name Debugger
            }
        }
    }
    Remove-Item Env:SCRIPT_WARDEN_DATA
}
