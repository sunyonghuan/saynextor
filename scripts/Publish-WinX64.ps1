#requires -Version 5.1
[CmdletBinding(DefaultParameterSetName='Review')]
param(
    [Parameter(ParameterSetName='Review')][string]$PackageCache = $env:NUGET_PACKAGES,
    [Parameter(ParameterSetName='Current', Mandatory)][switch]$Current,
    [Parameter(ParameterSetName='Current')][switch]$PlanOnly
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if ($env:OS -ne 'Windows_NT' -or ![Environment]::Is64BitProcess) { throw 'Use x64 Windows PowerShell' }
# The pinned portable review package is intentionally separate from current releases.
if ($Current) {
    & "$PSScriptRoot/publish.ps1" -Platform win-x64 -Project all -PlanOnly:$PlanOnly
    return
}
$repo = Split-Path $PSScriptRoot
$pack = Get-Item -LiteralPath "$PSScriptRoot/Pack-WinX64.ps1"
. (Join-Path $PSScriptRoot 'sha256.ps1')
$dotnet = (Get-Command dotnet.exe -CommandType Application | Select-Object -First 1).Source
if (!$PackageCache) { $PackageCache = Join-Path $env:USERPROFILE '.nuget/packages' }
$cache = (Get-Item -LiteralPath $PackageCache).FullName
if (!(Test-Path -LiteralPath "$cache/avalonia.desktop/12.2.0" -PathType Container)) { throw 'Specify a populated offline -PackageCache' }
$parent = Join-Path $repo outputs
[IO.Directory]::CreateDirectory($parent) | Out-Null
if ([IO.File]::GetAttributes($parent) -band [IO.FileAttributes]::ReparsePoint) { throw 'Linked outputs' }
$name = 'rpc11-portable-' + (Get-Date -Format yyyyMMdd-HHmmss)
$out = (New-Item -ItemType Directory -Path "$parent/$name").FullName
Write-Host "Release: $out"
$config = Join-Path $out NuGet.Config
Set-Content -LiteralPath $config -Encoding ASCII -Value '<configuration><packageSources><clear/></packageSources></configuration>'
$projects = [ordered]@{
    'Netor.Saynextor.App' = 'Host/Netor.Saynextor.App/Netor.Saynextor.App.csproj'
    Moss = 'Providers/Moss/Netor.Saynextor.Providers.Moss.csproj'
    Atom = 'Animations/Atom/Netor.Saynextor.Animations.Atom.csproj'
    Blink = 'Animations/Blink/Netor.Saynextor.Animations.Blink.csproj'
    Notes = 'Tools/Notes/Netor.Saynextor.Tools.Notes.csproj'
    Mcp = 'Tools/Mcp/Netor.Saynextor.Tools.Mcp.csproj'
}
$offline = @{
    DOTNET_CLI_TELEMETRY_OPTOUT='1'
    DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE='true'
    NUGET_CERT_REVOCATION_MODE='offline'
}
$before = @{}
Push-Location -LiteralPath $out
try {
    foreach ($key in $offline.Keys) {
        $before[$key] = [Environment]::GetEnvironmentVariable($key)
        [Environment]::SetEnvironmentVariable($key, $offline[$key])
    }
    foreach ($part in $projects.Keys) {
        Write-Host "Publishing $part"
        & $dotnet publish "$repo/src/$($projects[$part])" -c Release -r win-x64 --self-contained true `
            -p:PublishAot=true -p:NuGetAudit=false "-p:RestoreConfigFile=$config" "-p:RestorePackagesPath=$cache" `
            --artifacts-path "$out/build/$part" -o "$out/$part"
        if ($LASTEXITCODE -ne 0) { throw "$part publish failed ($LASTEXITCODE)" }
    }
} finally {
    Pop-Location
    foreach ($key in $before.Keys) { [Environment]::SetEnvironmentVariable($key, $before[$key]) }
}
$exe = "$out/Netor.Saynextor.App/Saynextor.exe"
$expectedVersion = ([xml](Get-Content -Raw -LiteralPath "$repo/src/Host/Netor.Saynextor.App/Netor.Saynextor.App.csproj" -Encoding UTF8)).SelectSingleNode('/Project/PropertyGroup/Version').InnerText + '.0'
if ([Diagnostics.FileVersionInfo]::GetVersionInfo($exe).FileVersion -ne $expectedVersion) { throw 'Wrong host version' }
if ((Get-Sha256 "$repo/src/Providers/Moss/plugin.json") -ne
    (Get-Sha256 "$out/Moss/plugin.json")) { throw 'Moss manifest mismatch' }
if ((Get-Sha256 "$repo/src/Tools/Notes/plugin.json") -ne
    (Get-Sha256 "$out/Notes/plugin.json")) { throw 'Notes manifest mismatch' }
if ((Get-Sha256 "$repo/src/Tools/Mcp/plugin.json") -ne
    (Get-Sha256 "$out/Mcp/plugin.json")) { throw 'Mcp manifest mismatch' }
foreach ($toolExe in "$out/Notes/notes.tools.exe", "$out/Mcp/mcp.tools.exe") {
    if (!(Test-Path -LiteralPath $toolExe)) { throw "Missing tools binary: $toolExe" }
}
(Get-Sha256 $exe) | Set-Content -LiteralPath "$out/portable-host.sha256" -Encoding ASCII
& $pack.FullName -ReleaseName $name
