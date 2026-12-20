#requires -Version 5.1
[CmdletBinding()]
param([string]$PackageCache = $env:NUGET_PACKAGES)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if ($env:OS -ne 'Windows_NT' -or ![Environment]::Is64BitProcess) { throw 'Use x64 Windows PowerShell' }
$repo = Split-Path $PSScriptRoot
$pack = Get-Item -LiteralPath "$PSScriptRoot/Pack-WinX64.ps1"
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
    'Netor.Seenextor.App' = 'Host/Netor.Seenextor.App/Netor.Seenextor.App.csproj'
    Moss = 'Providers/Moss/Netor.Seenextor.Providers.Moss.csproj'
    Atom = 'Animations/Atom/Netor.Seenextor.Animations.Atom.csproj'
    Blink = 'Animations/Blink/Netor.Seenextor.Animations.Blink.csproj'
    Notes = 'Tools/Notes/Netor.Seenextor.Tools.Notes.csproj'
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
$exe = "$out/Netor.Seenextor.App/Seenextor.exe"
if ([Diagnostics.FileVersionInfo]::GetVersionInfo($exe).FileVersion -ne '0.0.1.1') { throw 'Wrong host version' }
if ((Get-FileHash -LiteralPath "$repo/src/Providers/Moss/plugin.json").Hash -ne
    (Get-FileHash -LiteralPath "$out/Moss/plugin.json").Hash) { throw 'Moss manifest mismatch' }
if ((Get-FileHash -LiteralPath "$repo/src/Tools/Notes/plugin.json").Hash -ne
    (Get-FileHash -LiteralPath "$out/Notes/plugin.json").Hash) { throw 'Notes manifest mismatch' }
foreach ($toolExe in "$out/Notes/notes.tools.exe") {
    if (!(Test-Path -LiteralPath $toolExe)) { throw "Missing tools binary: $toolExe" }
}
(Get-FileHash -LiteralPath $exe).Hash | Set-Content -LiteralPath "$out/portable-host.sha256" -Encoding ASCII
& $pack.FullName -ReleaseName $name
