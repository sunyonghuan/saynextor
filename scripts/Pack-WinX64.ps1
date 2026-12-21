# Windows PowerShell 5.1+. Never execute input binaries.
param([Parameter(Mandatory)][ValidatePattern('^rpc11-portable-[0-9]{8}-[0-9]{6}$')][string]$ReleaseName)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
. (Join-Path $PSScriptRoot 'sha256.ps1')
$repo = Split-Path $PSScriptRoot
$src = "outputs/$ReleaseName"
function PlainPath($relative) {
    $p = $repo
    foreach ($part in $relative.Split('/')) {
        if ($part -cnotmatch '^[a-zA-Z0-9_-][a-zA-Z0-9._-]*$' -or $part.EndsWith('.')) { throw $relative }
        $p = Join-Path $p $part
        if ([IO.File]::GetAttributes($p) -band [IO.FileAttributes]::ReparsePoint) { throw "Link: $relative" }
    }
    $p
}
function CheckPE($path) {
    $r = [IO.BinaryReader]::new([IO.File]::OpenRead($path))
    try {
        if ($r.ReadUInt16() -ne 0x5A4D) { throw $path }
        $r.BaseStream.Position = 60
        $offset = $r.ReadUInt32()
        $r.BaseStream.Position = $offset
        if ($r.ReadUInt32() -ne 0x4550 -or $r.ReadUInt16() -ne 0x8664) { throw "Not AMD64: $path" }
        $r.BaseStream.Position = $offset + 24
        if ($r.ReadUInt16() -ne 0x20b) { throw "Not PE32+: $path" }
    } finally { $r.Dispose() }
}
$hostHash = Get-Content -LiteralPath (PlainPath "$src/portable-host.sha256") -Raw -Encoding ASCII
$hostHash = $hostHash.Trim()
$hostExe = PlainPath "$src/Netor.Saynextor.App/Saynextor.exe"
$expectedVersion = ([xml](Get-Content -Raw -LiteralPath "$repo/src/Host/Netor.Saynextor.App/Netor.Saynextor.App.csproj" -Encoding UTF8)).SelectSingleNode('/Project/PropertyGroup/Version').InnerText + '.0'
if ([Diagnostics.FileVersionInfo]::GetVersionInfo($hostExe).FileVersion -ne $expectedVersion -or
    (Get-Sha256 $hostExe) -ne $hostHash) { throw 'Stale or mismatched portable host' }
$plan = [ordered]@{}
$ui = 'av_libglesv2.dll','libHarfBuzzSharp.dll','libSkiaSharp.dll'
foreach ($name in $ui + @('Saynextor.exe','onnxruntime.dll','SDL2.dll','sherpa-onnx-c-api.dll')) {
    $plan[$name] = "$src/Netor.Saynextor.App/$name"
}
$suffix = 'epoch-13-avg-2-chunk-16-left-64'
foreach ($model in 'en.phone','tokens.txt',"decoder-$suffix.onnx","encoder-$suffix.int8.onnx","joiner-$suffix.int8.onnx") {
    $name = "models/kws-model/$model"
    $plan[$name] = "$src/Netor.Saynextor.App/$name"
}
# Pin reviewed manifests (including all keys) to reject duplicate keys and extra config.
$packages = @(
    @{Id='atom'; Role='animation'; Dir='Atom'; Manifest='src/Animations/Atom/plugin.json'; Hash='F081EF5E8C99E303862A1CAF4A5731FD63D2CE455DE37B5DCB500B202A588A15'},
    @{Id='blink'; Role='animation'; Dir='Blink'; Manifest='src/Animations/Blink/plugin.json'; Hash='43ABB152F14149A3B1F0D4D9855FE3752A8F9797B1BDEDB418DF91E0447489C2'},
    @{Id='moss'; Role='provider'; Dir='Moss'; Manifest="$src/Moss/plugin.json"; Hash='90AD318FB4A83901675B9AC0E2066691C3F43E4B9655130A5E1126B45BCAB794'},
    @{Id='notes'; Role='tools'; Dir='Notes'; Manifest='src/Tools/Notes/plugin.json'; Hash='2652003DDC84164E46A023BF1A27B365A654CB5BCF1E4F918D4EBF27DFF65C0E'},
    @{Id='mcp'; Role='tools'; Dir='Mcp'; Manifest='src/Tools/Mcp/plugin.json'; Hash='111E9B25634A062E48CE04EBFCB27181BBA42713DD6D6882448D1DA7B98CB084'}
)
foreach ($pkg in $packages) {
    $id = $pkg.Id
    $file = PlainPath $pkg.Manifest
    if ((Get-Item -LiteralPath $file).Length -gt 1MB -or (Get-Sha256 $file) -ne $pkg.Hash) { throw "Review manifest: $id" }
    $m = Get-Content -LiteralPath $file -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($m.id -cne $id -or $m.role -cne $pkg.Role -or $m.version -cne '0.0.1' -or $m.protocolMajor -ne 1) { throw $id }
    foreach ($e in $m.entrypoints.psobject.Properties) {
        if ($e.Value -cnotmatch '^[a-z0-9-]+/[a-z0-9-]+(\.[a-z0-9-]+)*$') { throw "Unsafe entry: $id" }
    }
    $exe = "$id.$($pkg.Role).exe"
    if ($m.entrypoints.'win-x64' -cne "win-x64/$exe") { throw "RID: $id" }
    $plan["plugins/$id/plugin.json"] = $pkg.Manifest
    $plan["plugins/$id/win-x64/$exe"] = "$src/$($pkg.Dir)/$exe"
}
foreach ($dll in $ui) {
    $plan["plugins/atom/win-x64/$dll"] = "$src/Atom/$dll"
    $plan["plugins/blink/win-x64/$dll"] = "$src/Blink/$dll"
}
# The provider opens audio through SDL2; it must load from the provider's own directory.
$plan['plugins/moss/win-x64/SDL2.dll'] = "$src/Netor.Saynextor.App/SDL2.dll"
$parent = PlainPath 'outputs'
$run = (New-Item -Type Directory -Path (Join-Path $parent "bundle-portable-win-x64-$(Get-Date -Format yyyyMMdd-HHmmss-fff)")).FullName
$dest = Join-Path $run 'Saynextor'
$rows = foreach ($rel in $plan.Keys) {
    if ($rel -match '(^|[\\/])(settings|data)([\\/]|$)') { throw 'Private configuration in package plan' }
    $from = PlainPath $plan[$rel]
    $to = Join-Path $dest $rel
    [IO.Directory]::CreateDirectory((Split-Path $to)) | Out-Null
    $hash = Get-Sha256 $from
    if ($rel -eq 'Saynextor.exe' -and $hash -ne $hostHash) { throw 'Host changed' }
    [IO.File]::Copy($from,$to,$false)
    $bytes = (Get-Item -LiteralPath $to).Length
    if (!$bytes -or (Get-Sha256 $to) -ne $hash) { throw $rel }
    if ($rel -match '\.(dll|exe)$') { CheckPE $to }
    [pscustomobject]@{Path=$rel; Bytes=$bytes; SHA256=$hash; Source=$plan[$rel]}
}
if ($all | Where-Object { $_.Name -in 'settings','data' }) { throw 'Private settings in bundle' }
if (($all | Where-Object { $_.Attributes -band [IO.FileAttributes]::ReparsePoint }) -or @($all | Where-Object { !$_.PSIsContainer }).Count -ne $plan.Count) { throw 'Unexpected package contents' }
$rows | Export-Csv "$run/inventory.csv" -NoTypeInformation -Encoding UTF8
$dest
$rows | Measure-Object Bytes -Sum
Write-Host "inventory.csv SHA256: $(Get-Sha256 "$run/inventory.csv")"
