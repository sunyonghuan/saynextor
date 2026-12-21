#requires -Version 5.1
param([Parameter(Mandatory)][string]$Bundle,
      [Parameter(Mandatory)][string]$Target,
      [Parameter(Mandatory)][ValidatePattern('^[0-9a-fA-F]{64}$')][string]$InventoryHash)
$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot 'sha256.ps1')
$root=Join-Path (Split-Path $PSScriptRoot) 'outputs'
$dest=Join-Path $root 'local-test\Saynextor'
if ($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Target).TrimEnd('\') -ne $dest) { throw 'Specify outputs/local-test/Saynextor explicitly' }
$src=(Get-Item -LiteralPath $Bundle).FullName
$parent=Split-Path $src
if ((Split-Path $parent) -ne $root -or (Split-Path $parent -Leaf) -notmatch '^bundle-portable-win-x64-\d{8}-\d{6}-\d{3}$' -or (Split-Path $src -Leaf) -ne 'Saynextor') { throw 'Expected an explicit portable bundle' }
function CheckPath($p) {
    while ($p -and $p.Length -ge $root.Length) {
        if ((Test-Path -LiteralPath $p) -and ([IO.File]::GetAttributes($p) -band [IO.FileAttributes]::ReparsePoint)) { throw 'Linked path' }
        $p=Split-Path $p
    }
}
function CheckIdle {
    foreach ($proc in (Get-Process Saynextor,moss.provider,atom.animation,blink.animation,notes.tools,mcp.tools -ErrorAction SilentlyContinue)) {
        if (!$proc.Path -or $proc.Path.StartsWith($dest+'\',[StringComparison]::OrdinalIgnoreCase)) { throw 'Target busy' }
    }
}
CheckPath $dest
CheckIdle
$csv=Join-Path $parent 'inventory.csv'
CheckPath $csv
if ((Get-Sha256 $csv) -ne $InventoryHash) { throw 'Inventory mismatch' }
$rows=@(Import-Csv -LiteralPath $csv)
$allowed=@(
    'av_libglesv2.dll'
    'libHarfBuzzSharp.dll'
    'libSkiaSharp.dll'
    'Saynextor.exe'
    'onnxruntime.dll'
    'SDL2.dll'
    'sherpa-onnx-c-api.dll'
    'models/kws-model/en.phone'
    'models/kws-model/tokens.txt'
    'models/kws-model/decoder-epoch-13-avg-2-chunk-16-left-64.onnx'
    'models/kws-model/encoder-epoch-13-avg-2-chunk-16-left-64.int8.onnx'
    'models/kws-model/joiner-epoch-13-avg-2-chunk-16-left-64.int8.onnx'
    'plugins/blink/plugin.json'
    'plugins/blink/win-x64/blink.animation.exe'
    'plugins/blink/win-x64/av_libglesv2.dll'
    'plugins/blink/win-x64/libHarfBuzzSharp.dll'
    'plugins/blink/win-x64/libSkiaSharp.dll'
    'plugins/notes/plugin.json'
    'plugins/notes/win-x64/notes.tools.exe'
    'plugins/mcp/plugin.json'
    'plugins/mcp/win-x64/mcp.tools.exe'
    'plugins/atom/plugin.json'
    'plugins/atom/win-x64/atom.animation.exe'
    'plugins/moss/plugin.json'
    'plugins/moss/win-x64/moss.provider.exe'
    'plugins/moss/win-x64/SDL2.dll'
    'plugins/atom/win-x64/av_libglesv2.dll'
    'plugins/atom/win-x64/libHarfBuzzSharp.dll'
    'plugins/atom/win-x64/libSkiaSharp.dll'
)
if ($rows.Count -ne $allowed.Count -or (Compare-Object $allowed @($rows.Path))) { throw 'Unexpected file set' }
$changes=foreach ($row in $rows) {
    $from=Join-Path $src $row.Path
    $to=Join-Path $dest $row.Path
    CheckPath $from
    CheckPath $to
    if ((Get-Sha256 $from) -ne $row.SHA256) { throw 'Bundle mismatch' }
    if (!(Test-Path -LiteralPath $to) -or (Get-Sha256 $to) -ne $row.SHA256) { $row }
}
$count=0
foreach ($row in $changes) {
    $to=Join-Path $dest $row.Path
    [IO.Directory]::CreateDirectory((Split-Path $to)) | Out-Null
    $tmp=$to+'.'+[guid]::NewGuid().ToString('N')
    try {
        [IO.File]::Copy((Join-Path $src $row.Path),$tmp)
        if ((Get-Sha256 $tmp) -ne $row.SHA256) { throw 'Copy mismatch' }
        CheckIdle
        if ([IO.File]::Exists($to)) { [IO.File]::Replace($tmp,$to,($tmp+'.bak')); [IO.File]::Delete($tmp+'.bak') }
        else { [IO.File]::Move($tmp,$to) }
        $count++
    } finally { [IO.File]::Delete($tmp) }
}
Write-Host "Verified $($rows.Count); updated $count"
