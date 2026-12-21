$ErrorActionPreference='Stop'
$root=(Resolve-Path "$PSScriptRoot/../../..").Path
$out=(New-Item -Type Directory "$root/outputs/rpc11-portable-$(Get-Date -Format yyyyMMdd-HHmmss)").FullName
Write-Host $out
$env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
$env:DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE='true'
$env:NUGET_CERT_REVOCATION_MODE='offline'
Set-Content "$out/NuGet.Config" '<configuration><packageSources><clear/></packageSources></configuration>' -Encoding ascii
$cache=(Get-Content "$root/src/Animations/Atom/obj/project.assets.json" -Encoding UTF8 -Raw | ConvertFrom-Json).packageFolders.psobject.Properties.Name | Select-Object -First 1
if(!(Test-Path "$cache/avalonia.desktop/12.2.0")){throw 'Missing cache'}
Push-Location $out
try {
 foreach($dir in 'Providers/Moss','Animations/Atom','Host/Netor.Saynextor.App'){
  $name=Split-Path $dir -Leaf
  dotnet publish "$root/src/$dir" -c Release -r win-x64 -p:PublishAot=true -p:NuGetAudit=false "-p:RestoreConfigFile=$out/NuGet.Config" "-p:RestorePackagesPath=$cache" --artifacts-path "$out/build" -o "$out/$name" > "$out/$name.log"
  if($LASTEXITCODE){Get-Content "$out/$name.log" -Tail 8; throw $name}
 }
} finally {Pop-Location}


python "$PSScriptRoot/Native11.py" $out | Tee-Object "$out/probe.log"
if($LASTEXITCODE){throw 'RPC smoke failed'}
$exe = "$out/Netor.Saynextor.App/Saynextor.exe"
$expectedVersion = ([xml](Get-Content -Raw -LiteralPath "$root/src/Host/Netor.Saynextor.App/Netor.Saynextor.App.csproj" -Encoding UTF8)).SelectSingleNode('/Project/PropertyGroup/Version').InnerText + '.0'
if ([Diagnostics.FileVersionInfo]::GetVersionInfo($exe).FileVersion -ne $expectedVersion) { throw 'Wrong host version' }
function Get-Sha256([string]$Path) {
    $algorithm = [Security.Cryptography.SHA256]::Create()
    try {
        $stream = [IO.File]::OpenRead($Path)
        try { return -join ($algorithm.ComputeHash($stream) | ForEach-Object { $_.ToString('X2') }) }
        finally { $stream.Dispose() }
    } finally { $algorithm.Dispose() }
}
(Get-Sha256 $exe) | Set-Content "$out/portable-host.sha256" -Encoding ascii
