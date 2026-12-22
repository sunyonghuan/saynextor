#requires -Version 5.1
param(
    [Alias('p','rid','platforms')][string[]]$Platform,
    [Alias('v')][string]$Version,
    [Alias('j','id','projects')][string[]]$Project = @('all'),
    [switch]$Aot = $true,
    [switch]$PlanOnly,
    [Alias('h','?')][switch]$Help
)
. "$PSScriptRoot/build-common.ps1"
if (!$PSBoundParameters.ContainsKey('Platform')) { $Platform = @(Get-LocalRid) }
$latest = Get-LatestVersion
$nextVersion = Get-NextVersion
$short = @{ host='app'; main='app'; saynextor='app'; saynext='app'; a='atom'; b='blink'; m='moss'; n='notes'; c='command'; al='aliyun'; l='local'; mc='mcp'; o='orca' }
if ($Help) {
    Write-Host @"
用法: publish.cmd [-Platform 平台列表] [-Project 项目列表] [-Version x.y.z] [-Aot] [-PlanOnly] [-Help]
  -p, -Platform   默认当前平台；指定 all 发布全部平台: $($platforms -join ',')
  -j, -Project    默认 all: $($projects.Keys -join ',')
                  host=app, a=atom, b=blink, m=moss, n=notes, c=command, al=aliyun, l=local, mc=mcp, o=orca
                  分组: animation, provider, tools
  -v, -Version    省略时自动取最高已发布版本（含 csproj 默认版本）补丁号 +1，当前为 $nextVersion；
                  指定时范围 0..65534，写入程序集及插件清单
  -Aot            默认开启 Native AOT，异平台使用 PublishAotCross.Tools
  -PlanOnly       只列出发布项目、目标平台和 Local 依赖，不构建、不写版本
  -h, -Help       只显示帮助
  输出: releases/<版本>/<RID>/，单插件仅更新 plugins/<id>/；skills/ 始终随发布更新
  publish.cmd -p win-x64,linux-x64 -j a,b -v 1.2.3
  publish.cmd -p win-x64 -j local,mcp
  publish.cmd -PlanOnly
  publish.cmd -p all -PlanOnly
  Local 的 Worker 取自 SAYNEXTOR_WORKER_ROOT 或同级 Runtime 仓库；STT/VAD 模型不打入发布包，
  由独立模型包分发（models-pack）。
"@
    return
}
if (!$Version) { $Version = $nextVersion }
if ($Version -notmatch '^(0|[1-9][0-9]{0,4})\.(0|[1-9][0-9]{0,4})\.(0|[1-9][0-9]{0,4})$' -or
    @($Version.Split('.') | Where-Object { [int]$_ -gt 65534 }).Count) { throw 'Expected version x.y.z (0..65534)' }
$targets = @()
foreach ($part in ($Platform -split ',')) {
    $key = $part.Trim().ToLowerInvariant()
    if ($key -eq 'all') { $targets += $platforms }
    elseif ($key -in $platforms) { $targets += $key }
    else { throw "Unknown platform: '$part'. Use -Help." }
}
$selected = @()
foreach ($part in ($Project -split ',')) {
    $key = $part.Trim().ToLowerInvariant()
    if ($short.ContainsKey($key)) { $key = $short[$key] }
    if ($key -eq 'all') { $selected += @($projects.Keys) }
    elseif ($projects.Contains($key)) { $selected += $key }
    elseif ($key -in 'animation','provider','tools') {
        $selected += @($manifests.Keys | Where-Object { $manifests[$_].role -eq $key })
    } else { throw "Unknown project: '$part'. Use -Help." }
}
if ([version]$Version -le $latest) {
    throw "Version $Version is not newer than published version $latest; omit -Version to publish $nextVersion"
}
$targets = @($targets | Select-Object -Unique)
if (!$targets.Count -or !$selected.Count) { throw 'Nothing selected' }
if (!$Aot) { throw 'Release packages require Native AOT.' }
$selected = @($projects.Keys | Where-Object { $_ -in $selected })
if ($PlanOnly) {
    foreach ($rid in $targets) {
        Write-Output "[$rid] $($selected -join ',')"
        if ('local' -in $selected) {
            Write-Output "  local/models: not packaged; STT/VAD models ship as the separate model package"
            $workers = @(Get-VoiceWorkers $rid)
            if ($workers.Count) { Write-Output "  local/workers: $($workers -join ',')" }
            else { Write-Output '  local: no bundled worker (unsupported_capability)' }
        }
    }
    return
}
# Check all requested RIDs before any build or install. Avoid a partially published version.
# STT/VAD models are never packaged into releases; they ship as the separate model package.
if ('local' -in $selected) {
    foreach ($rid in $targets) { $null = Get-VoiceWorkerFiles $rid }
}
foreach ($rid in $targets) {
    $outDir = Join-Path $repo "releases/$Version/$rid"
    $work = Join-Path $repo "outputs/publish-$([guid]::NewGuid().ToString('N'))"
    $bundle = "$work/package"
    try {
        foreach ($id in $selected) {
            $raw = Join-Path ([IO.Path]::GetTempPath()) "saynextor-$([guid]::NewGuid().ToString('N'))"
            try {
                Publish-Component $id $rid $raw Release $Version $true
                Copy-NativePackage $id $rid $raw $bundle
            } finally {
                if (Test-Path -LiteralPath $raw) { Remove-Item -LiteralPath $raw -Recurse -Force }
            }
        }
        if ($selected -contains 'app') {
            Install-Bundle $bundle $outDir -KeepPlugins:($selected.Count -lt $projects.Count)
        } else {
            foreach ($id in $selected) {
                Install-Bundle "$bundle/plugins/$id" "$outDir/plugins/$id"
            }
        }
        Install-Skills (Join-Path $outDir 'skills') $Version
        Write-Host "Published: $outDir"
    } finally {
        if (Test-Path -LiteralPath $work) { Remove-Item -LiteralPath $work -Recurse -Force }
    }
}
Set-DefaultVersion $Version
Write-Host "Version $Version recorded in $app"
