#requires -Version 5.1
param(
    [Parameter(Mandatory)][string]$Bundle,
    [Parameter(Mandatory)][ValidatePattern('^[0-9a-fA-F]{64}$')][string]$InventoryHash,
    [switch]$DisposableOfflineVM
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if (!$DisposableOfflineVM -or $env:OS -ne 'Windows_NT') { throw 'Requires a fresh offline VM with recording devices disabled' }
$local = [Environment]::GetFolderPath('LocalApplicationData')
if (!$local -or (Test-Path -LiteralPath "$local/Seenextor")) { throw 'Requires a clean disposable profile' }
$source = (Get-Item -LiteralPath $Bundle).FullName
$csv = Join-Path (Split-Path $source) inventory.csv
if ((Get-FileHash -LiteralPath $csv).Hash -ne $InventoryHash) { throw 'Wrong inventory' }
$rows = @(Import-Csv -LiteralPath $csv -Encoding UTF8)
if ($rows.Count -ne 19) { throw 'Expected 19 files' }
function Check-File($path) {
    if ([IO.File]::GetAttributes($path) -band [IO.FileAttributes]::ReparsePoint) { throw "Link: $path" }
}
function Assert-Clean {
    if ((Test-Path -LiteralPath "$local/Seenextor") -or (Test-Path -LiteralPath "$source/settings")) { throw 'Unexpected settings or user plugins' }
    if (Get-Process -Name Seenextor,atom.animation,moss.provider -ErrorAction SilentlyContinue) { throw 'Unexpected running processes' }
}
Assert-Clean
Check-File $source
$temp = (New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString('N')))).FullName
try {
    $app = Join-Path $temp app
    foreach ($row in $rows) {
        $from = $source
        foreach ($part in $row.Path.Split('/')) {
            if ($part -notmatch '^[a-z0-9_-][a-z0-9._-]*$' -or $part.EndsWith('.') -or $part -eq 'settings') { throw 'Unsafe inventory path' }
            $from = Join-Path $from $part
            Check-File $from
        }
        $to = Join-Path $app $row.Path
        [IO.Directory]::CreateDirectory((Split-Path $to)) | Out-Null
        [IO.File]::Copy($from,$to,$false)
        if ((Get-FileHash -LiteralPath $to).Hash -ne $row.SHA256) { throw $row.Path }
    }
    $exe = Join-Path $app Seenextor.exe
    if ([Diagnostics.FileVersionInfo]::GetVersionInfo($exe).FileVersion -ne '0.0.1.1') { throw 'Wrong version' }
    $prefs = Join-Path $app 'settings/settings.json'
    foreach ($phase in 1,2) {
        Assert-Clean
        $cwd = (New-Item -ItemType Directory -Path "$temp/cwd$phase").FullName
        $info = [Diagnostics.ProcessStartInfo]::new($exe)
        $info.WorkingDirectory = $cwd
        $info.UseShellExecute = $false
        $info.EnvironmentVariables.Clear()
        foreach ($key in 'SystemRoot','WINDIR','USERPROFILE','APPDATA','LOCALAPPDATA','COMSPEC','PROCESSOR_ARCHITECTURE') {
            $info.EnvironmentVariables[$key] = [Environment]::GetEnvironmentVariable($key)
        }
        $info.EnvironmentVariables['PATH'] = "$env:SystemRoot\System32;$env:SystemRoot"
        $info.EnvironmentVariables['TEMP'] = $temp
        $info.EnvironmentVariables['TMP'] = $temp
        $atom = @()
        $proc = [Diagnostics.Process]::Start($info)
        try {
            if ($phase -eq 1) { Write-Host 'Check defaults. Select moss and Atom, then check Pause ring animation.' }
            else { Write-Host 'Verify restored moss, Atom and paused ring WITHOUT editing anything.' }
            if ((Read-Host 'Verify discovery, standby OFF and Atom visible. Type OK while open') -cne 'OK') { throw 'UI check failed' }
            $atom = @(Get-Process -Name atom.animation | Where-Object { $_.Path -eq (Join-Path $app 'plugins/atom/win-x64/atom.animation.exe').Replace('/','\') })
            if ($proc.HasExited -or $atom.Count -ne 1) { throw 'Missing host or Atom' }
            # Retain the original process handle before the user closes the tray.
            $null = $atom[0].Handle
            Write-Host 'Exit via tray within 60 seconds.'
            if (!$proc.WaitForExit(60000) -or $proc.ExitCode -ne 0 -or !$atom[0].WaitForExit(5000) -or $atom[0].ExitCode -ne 0) { throw 'Exit failed' }
        } finally {
            if (!$proc.HasExited) { & "$env:SystemRoot/System32/taskkill.exe" /PID $proc.Id /T /F | Out-Null }
            foreach ($child in $atom) { $child.Dispose() }
            $proc.Dispose()
        }
        Assert-Clean
        if (Get-ChildItem -LiteralPath $cwd -Force) { throw 'Unexpected CWD writes' }
        $data = Get-Content -LiteralPath $prefs -Raw -Encoding UTF8 | ConvertFrom-Json
        if ($data.providerId -cne 'moss' -or $data.animationId -cne 'atom' -or $data.pauseMotion -ne $true -or
            $data.standby -ne $false -or $data.wakeConsent -ne $false -or @($data.voice.psobject.Properties | ForEach-Object { $_.Name }).Count) { throw 'Unexpected preferences' }
    }
} finally { Remove-Item -LiteralPath $temp -Recurse -Force }
Write-Host 'Two-pass portable acceptance completed.'
