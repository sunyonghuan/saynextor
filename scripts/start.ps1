#requires -Version 5.1
param([Alias('h','?')][switch]$Help, [switch]$NoLaunch)
if ($Help) {
    Write-Host 'start.cmd [-NoLaunch]  构建 Debug 宿主、部署当前平台全部插件并启动。-NoLaunch 仅准备调试目录。'
    return
}
. "$PSScriptRoot/build-common.ps1"
$rid = Get-LocalRid
$outDir = Join-Path (Split-Path $app) "bin/Debug/$framework"
Invoke-Sdk @('build',$app,'-c','Debug','-p:PublishAot=false',"-p:WakeRid=$rid")
Install-Sdl $rid $outDir
foreach ($id in $projects.Keys) {
    if ($id -ne 'app') { Publish-Component $id $rid $outDir Debug $manifests[$id].version $false }
}
$exe = if ($rid.StartsWith('win-')) { 'Saynextor.exe' } else { 'Saynextor' }
Write-Host "Debug: $outDir"
if (!$NoLaunch) { Start-Process -FilePath (Join-Path $outDir $exe) -WorkingDirectory $outDir }
