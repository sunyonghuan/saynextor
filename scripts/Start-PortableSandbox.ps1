#requires -Version 5.1
param([switch]$CheckOnly)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
. (Join-Path $PSScriptRoot 'sha256.ps1')
$out = Join-Path (Split-Path $PSScriptRoot) outputs
$run = Join-Path $out bundle-portable-win-x64-20261220-110440-970
$src = Join-Path $run Saynextor
$pin = '53B09C81CC0C82D828D49DC2EB044036088E3D51B13AA1E8C77D48CAAFB18480'
$test = 'Test-PortableWinX64.ps1'
$client = "$env:SystemRoot\System32\WindowsSandbox.exe"
function Plain($path) {
    if ([IO.File]::GetAttributes($path) -band [IO.FileAttributes]::ReparsePoint) { throw "Link: $path" }
}
function Verify($file,$digest) {
    Plain $file
    if ((Get-Sha256 $file) -ne $digest) { throw "Hash: $file" }
}
function Tree($dir,$prefix) {
    foreach ($item in Get-ChildItem -LiteralPath $dir -Force) {
        Plain $item.FullName
        $key = $prefix + $item.Name
        if ($item.PSIsContainer) {
            if (!$dirs.ContainsKey($key)) { throw "Unexpected directory: $key" }
            Tree $item.FullName "$key/"
        } else {
            if (!$files.ContainsKey($key)) { throw "Unexpected file: $key" }
            $row = $files[$key]
            if ($item.Length -ne [long]$row.Bytes) { throw "Length: $key" }
            Verify $item.FullName $row.SHA256
            $key
        }
    }
}
foreach ($path in $out,$run,$src,$PSScriptRoot) { Plain $path }
$csv = Join-Path $run inventory.csv
Verify $csv $pin
$stage = (New-Item -ItemType Directory -Path (Join-Path $out ('sandbox-'+[guid]::NewGuid().ToString('N')))).FullName
try {
    $share = (New-Item -ItemType Directory -Path "$stage\input").FullName
    $copy = "$share\Saynextor"
    [IO.File]::Copy($csv,"$share\inventory.csv")
    Verify "$share\inventory.csv" $pin
    $files = @{}
    $dirs = @{}
    foreach ($row in Import-Csv -LiteralPath "$share\inventory.csv" -Encoding UTF8) {
        $files.Add($row.Path,$row)
        $d = $row.Path
        while ($d.Contains('/')) {
            $d = $d.Substring(0,$d.LastIndexOf('/'))
            $dirs[$d] = 1
        }
    }
    if ($files.Count -ne 19 -or @(Tree $src '').Count -ne 19) { throw 'Incomplete bundle' }
    foreach ($key in $files.Keys) {
        $dest = Join-Path $copy $key
        [void][IO.Directory]::CreateDirectory((Split-Path $dest))
        [IO.File]::Copy((Join-Path $src $key),$dest)
    }
    if (@(Tree $copy '').Count -ne 19) { throw 'Bad copy' }
    $exe = "$copy\Saynextor.exe"
    $expectedVersion = (Get-Content -LiteralPath "$src/plugins/atom/plugin.json" -Raw -Encoding UTF8 | ConvertFrom-Json).version + '.0'
if ([Diagnostics.FileVersionInfo]::GetVersionInfo($exe).FileVersion -ne $expectedVersion) { throw 'Version' }
    Plain "$PSScriptRoot\$test"
    [IO.File]::Copy("$PSScriptRoot\$test","$share\$test")
    Verify "$share\$test" '07CB830F7118C4F7248DA49197DB6B000F9D0FD8B1F46BA967B12D46A2E78133'
    $guest = @"
`$ErrorActionPreference = 'Stop'
if (`$env:USERNAME -ne 'WDAGUtilityAccount' -or `$PSScriptRoot -ne 'C:\Acceptance') { throw 'Sandbox only' }
if (Get-CimInstance Win32_NetworkAdapter -Filter 'NetEnabled=True') { throw 'Network enabled' }
if (Get-ChildItem 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Capture' | Where-Object { (Get-ItemProperty -LiteralPath `$_.PSPath -Name DeviceState).DeviceState -band 1 }) { throw 'Recording endpoint active' }
if ((Read-Host 'Fresh Sandbox, offline, no recording or clipboard. Type OFFLINE to proceed') -cne 'OFFLINE') { throw 'Cancelled' }
& 'C:\Acceptance\$test' -Bundle 'C:\Acceptance\Saynextor' -InventoryHash '$pin' -DisposableOfflineVM
"@
    Set-Content -LiteralPath "$share\Guest.ps1" -Value $guest -Encoding UTF8
    foreach ($name in $test,'Guest.ps1') {
        $errors = $null
        [void][Management.Automation.Language.Parser]::ParseFile("$share\$name",[ref]$null,[ref]$errors)
        if ($errors) { throw $errors[0] }
    }
    $wsb = "$stage\Offline.wsb"
    $escaped = [Security.SecurityElement]::Escape($share)
    @"
<Configuration>
  <Networking>Disable</Networking>
  <AudioInput>Disable</AudioInput>
  <VideoInput>Disable</VideoInput>
  <ClipboardRedirection>Disable</ClipboardRedirection>
  <PrinterRedirection>Disable</PrinterRedirection>
  <MappedFolders><MappedFolder>
    <HostFolder>$escaped</HostFolder><SandboxFolder>C:\Acceptance</SandboxFolder><ReadOnly>true</ReadOnly>
  </MappedFolder></MappedFolders>
  <LogonCommand><Command>powershell.exe -NoProfile -NoExit -ExecutionPolicy Bypass -File C:\Acceptance\Guest.ps1</Command></LogonCommand>
</Configuration>
"@ | Set-Content -LiteralPath $wsb -Encoding UTF8
    [xml]$xml = Get-Content -LiteralPath $wsb -Raw
    $cfg = $xml.Configuration
    $map = $cfg.MappedFolders.MappedFolder
    if ($xml.SelectNodes('//MappedFolder').Count -ne 1 -or $map.HostFolder -ne $share -or $map.ReadOnly -ne 'true' -or
        $cfg.Networking -ne 'Disable' -or $cfg.AudioInput -ne 'Disable' -or $cfg.ClipboardRedirection -ne 'Disable') { throw 'Isolation config' }
    Write-Host "Verified 29 files, host $expectedVersion, scripts and WSB XML."
    if ($CheckOnly) { return }
    $feature = Get-CimInstance Win32_OptionalFeature -Filter "Name='Containers-DisposableClientVM'"
    if (!$feature -or $feature.InstallState -ne 1 -or !(Test-Path -LiteralPath $client)) { throw 'Sandbox unavailable' }
    Start-Process -FilePath $client -ArgumentList ('"'+$wsb+'"')
    [void](Read-Host 'After closing Sandbox, press Enter to delete staged input')
} finally {
    Remove-Item -LiteralPath $stage -Recurse -Force
}
