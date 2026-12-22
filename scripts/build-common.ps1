#requires -Version 5.1
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$repo = Split-Path -Parent $PSScriptRoot
$app = Join-Path $repo 'src/Host/Netor.Saynextor.App/Netor.Saynextor.App.csproj'
$appXml = [xml](Get-Content -Raw -LiteralPath $app -Encoding UTF8)
$framework = $appXml.SelectSingleNode('/Project/PropertyGroup/TargetFramework').InnerText
$defaultVersion = $appXml.SelectSingleNode('/Project/PropertyGroup/Version').InnerText
$platforms = @('win-x64','win-arm64','linux-x64','linux-arm64','osx-x64','osx-arm64')
$projects = [ordered]@{ app = $app }
$manifests = @{}
foreach ($group in 'Providers','Animations','Tools') {
    foreach ($dir in Get-ChildItem -LiteralPath "$repo/src/$group" -Directory) {
        $file = Join-Path $dir.FullName 'plugin.json'
        if (!(Test-Path -LiteralPath $file -PathType Leaf)) { continue }
        $manifest = Get-Content -LiteralPath $file -Encoding UTF8 -Raw | ConvertFrom-Json
        $id = $manifest.id
        $cs = @(Get-ChildItem -LiteralPath $dir.FullName -File -Filter '*.csproj')
        if ($cs.Count -ne 1 -or $id -cnotmatch '^[a-z][a-z0-9-]*$' -or $projects.Contains($id)) {
            throw "Invalid or duplicate plugin: $file"
        }
        $projects[$id] = $cs[0].FullName
        $manifests[$id] = $manifest
    }
}

# Highest version already published: max of the csproj Version (last published) and releases/<x.y.z>.
function Get-LatestVersion {
    $best = [version]$defaultVersion
    $root = Join-Path $repo 'releases'
    if (Test-Path -LiteralPath $root -PathType Container) {
        foreach ($dir in Get-ChildItem -LiteralPath $root -Directory) {
            if ($dir.Name -match '^(0|[1-9][0-9]{0,4})\.(0|[1-9][0-9]{0,4})\.(0|[1-9][0-9]{0,4})$') {
                $candidate = [version]$dir.Name
                if ($candidate -gt $best) { $best = $candidate }
            }
        }
    }
    return $best
}

# Automatic version for an unspecified publish: patch + 1 over the latest published version.
function Get-NextVersion {
    $latest = Get-LatestVersion
    if ($latest.Build -ge 65534) { throw "Latest version $latest cannot auto-increment to a valid x.y.z (0..65534)" }
    return "$($latest.Major).$($latest.Minor).$($latest.Build + 1)"
}

# Record the published version into the app csproj so the sequence survives a clean checkout.
# FileVersion uses the four-part x.y.z.0 form that Publish-Component writes for Release.
function Set-DefaultVersion([string]$Version) {
    $content = [IO.File]::ReadAllText($app)
    $versionPattern = '(<Version>)[^<]*(</Version>)'
    $filePattern = '(<FileVersion>)[^<]*(</FileVersion>)'
    if (![regex]::IsMatch($content, $versionPattern) -or ![regex]::IsMatch($content, $filePattern)) {
        throw "Missing <Version> or <FileVersion> in $app"
    }
    $updated = [regex]::Replace($content, $versionPattern, "`${1}$Version`${2}")
    $updated = [regex]::Replace($updated, $filePattern, "`${1}$Version.0`${2}")
    if ($updated -cne $content) { [IO.File]::WriteAllText($app, $updated, [Text.UTF8Encoding]::new($false)) }
}

# Host FileVersion expected from the app csproj for packages produced by this checkout.
function Get-ExpectedHostFileVersion {
    $xml = [xml](Get-Content -Raw -LiteralPath $app -Encoding UTF8)
    $version = $xml.SelectSingleNode('/Project/PropertyGroup/Version').InnerText
    return "$version.0"
}
function Invoke-Sdk([string[]]$Arguments) {
    & dotnet @Arguments
    if ($LASTEXITCODE -ne 0) { throw "dotnet failed ($LASTEXITCODE): $($Arguments -join ' ')" }
}

function Get-LocalRid {
    $arch = [System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString().ToLowerInvariant()
    $os = if ($env:OS -eq 'Windows_NT') { 'win' } elseif ($IsMacOS) { 'osx' } else { 'linux' }
    $rid = "$os-$arch"
    if ($rid -notin $platforms) { throw "Unsupported local platform: $rid" }
    return $rid
}

# SHA256 without Get-FileHash: that cmdlet comes from Microsoft.PowerShell.Utility,
# which is missing when module auto-loading or PSModulePath is restricted.
function Get-Sha256([string]$Path) {
    $algorithm = [Security.Cryptography.SHA256]::Create()
    try {
        $stream = [IO.File]::OpenRead($Path)
        try { return -join ($algorithm.ComputeHash($stream) | ForEach-Object { $_.ToString('x2') }) }
        finally { $stream.Dispose() }
    } finally { $algorithm.Dispose() }
}

# Ultz.Native.SDL ships a universal Mach-O library and separate PE/ELF binaries.
function Get-SdlPackage {
    $dir = Join-Path $repo 'outputs/dependencies'
    [void][IO.Directory]::CreateDirectory($dir)
    $name = 'ultz.native.sdl.2.32.10.nupkg'
    $package = Join-Path $dir $name
    $sha = '7de50ab089a515a5f78e00b3afd95ca0f7d0496407a901168ef5f1dc0241a863'
    if (!(Test-Path -LiteralPath $package -PathType Leaf)) {
        $tmp = "$package.$([guid]::NewGuid().ToString('N')).tmp"
        try {
            $ProgressPreference = 'SilentlyContinue'
            Invoke-WebRequest -UseBasicParsing -Uri "https://api.nuget.org/v3-flatcontainer/ultz.native.sdl/2.32.10/$name" -OutFile $tmp -TimeoutSec 120
            if ((Get-Sha256 $tmp) -ne $sha) { throw 'SDL2 download checksum mismatch' }
            [IO.File]::Move($tmp,$package)
        } finally {
            if (Test-Path -LiteralPath $tmp) { Remove-Item -LiteralPath $tmp -Force }
        }
    }
    if ((Get-Sha256 $package) -ne $sha) { throw "Invalid SDL2 package: $package" }
    return $package
}

function Install-Sdl([string]$Rid, [string]$Destination) {
    if ($Rid -notin $platforms) { throw "Unsupported SDL2 platform: $Rid" }
    switch ($Rid.Split('-')[0]) {
        win { $lib = 'SDL2.dll'; $entry = "$Rid/native/SDL2.dll" }
        osx { $lib = 'libSDL2.dylib'; $entry = 'osx/native/libSDL2-2.0.dylib' }
        linux { $lib = 'libSDL2.so'; $entry = "$Rid/native/libSDL2-2.0.so" }
    }
    $source = "$repo/native/$Rid/$lib"
    if (Test-Path -LiteralPath $source -PathType Leaf) {
        Copy-Item -LiteralPath $source -Destination $Destination -Force
        return
    }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $archive = [IO.Compression.ZipFile]::OpenRead((Get-SdlPackage))
    try {
        $file = $archive.GetEntry("runtimes/$entry")
        if (!$file -or !$file.Length) { throw "No SDL2 binary for $Rid" }
        [IO.Compression.ZipFileExtensions]::ExtractToFile($file,(Join-Path $Destination $lib),$true)
    } finally { $archive.Dispose() }
}

# All current audio backends load SDL2 from their own executable directory.
function Uses-Sdl([string]$Id) {
    return $Id -in 'app','aliyun','moss','local'
}

function Get-VoiceWorkers([string]$Rid) {
    if ($Rid -notin 'win-x64','linux-x64','osx-arm64') { return }
    $suffix = if ($Rid.StartsWith('win-')) { '.exe' } else { '' }
    foreach ($slug in 'deepseek','openai') { "madorin-provider-$slug$suffix" }
}

function Get-VoiceWorkerFiles([string]$Rid) {
    $workers = @(Get-VoiceWorkers $Rid)
    if (!$workers.Count) { return }
    $base = $env:SAYNEXTOR_WORKER_ROOT
    if (!$base) { $base = "$repo/../Netor.Madorin.Ai.Runtime/releases/Madorin-Cli" }
    $bin = "$base/$Rid/madorin-cli/bin"
    $catalog = Get-Content -LiteralPath "$bin/providers.manifest.json" -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($catalog.rid -cne $Rid -or $catalog.version -cne '0.1.148') {
        throw "Expected Worker 0.1.148 for $Rid; got $($catalog.version) / $($catalog.rid). Check SAYNEXTOR_WORKER_ROOT."
    }
    foreach ($name in $workers) {
        if ($name -cnotin $catalog.workers.fileName) { throw "Missing worker manifest entry: $name" }
        $file = Get-Item -LiteralPath "$bin/$name" -ErrorAction Stop
        if ($file.PSIsContainer -or !$file.Length) { throw "Invalid worker: $name" }
        $file
    }
}

function Install-VoiceWorkers([string]$Rid,[string]$Destination) {
    $files = @(Get-VoiceWorkerFiles $Rid)
    if (!$files.Count) { return }
    [void][IO.Directory]::CreateDirectory("$Destination/workers")
    foreach ($file in $files) {
        Copy-Item -LiteralPath $file.FullName -Destination "$Destination/workers/$($file.Name)" -Force
    }
}

# Return a verified allowlist, not a recursive copy of model archives, samples or scripts.
function Get-VoiceModelFiles {
    $root = Join-Path $repo 'models'
    $packages = @(Get-ChildItem -LiteralPath "$root/stt" -Directory | Sort-Object Name)
    if (!$packages.Count) { throw "No STT model packages in $root/stt" }
    $settings = [IO.File]::ReadAllText("$repo/src/Providers/Local/Settings.cs")
    $default = [regex]::Match($settings, 'const\s+string\s+DefaultSttModel\s*=\s*"([^"]+)"').Groups[1].Value
    if (!$default -or $default -cnotin $packages.Name) { throw "Missing default STT model: $default" }
    $required = @{
        stt = @('encoder.int8.onnx','decoder.onnx','joiner.int8.onnx','tokens.txt')
        vad = @('silero_vad.onnx')
    }
    foreach ($relative in (@('vad') + @($packages | ForEach-Object { "stt/$($_.Name)" }))) {
        $kind = $relative.Split('/')[0]
        $dir = Get-Item -LiteralPath "$root/$relative"
        if (!$dir.PSIsContainer -or ($dir.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "Invalid voice model directory: $relative"
        }
        $manifest = Get-Item -LiteralPath "$($dir.FullName)/manifest.json"
        if ($manifest.PSIsContainer -or ($manifest.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "Invalid voice model manifest: $relative"
        }
        $data = Get-Content -Raw -Encoding UTF8 -LiteralPath $manifest.FullName | ConvertFrom-Json
        if ($data.kind -cne $kind -or ($kind -eq 'stt' -and $data.name -cne $dir.Name) -or $data.files -isnot [array]) {
            throw "Invalid voice model metadata: $relative"
        }
        $seen = @{}
        foreach ($item in $data.files) {
            $name = $item.path
            if ($name -isnot [string] -or $name -cnotmatch '\A[A-Za-z0-9_-][A-Za-z0-9._-]*\.(onnx|txt|model)\z' -or $seen.ContainsKey($name)) {
                throw "Unsafe or duplicate model file in $relative/manifest.json"
            }
            $seen[$name] = $true
            $file = Get-Item -LiteralPath "$($dir.FullName)/$name"
            if (($item.size -isnot [int] -and $item.size -isnot [long]) -or $item.sha256 -isnot [string] -or
                $file.PSIsContainer -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
                $file.Name -cne $name -or !$file.Length -or $file.Length -ne $item.size -or
                $item.sha256 -notmatch '\A[0-9a-f]{64}\z' -or (Get-Sha256 $file.FullName) -ine $item.sha256) {
                throw "Voice model size or SHA256 mismatch: $relative/$name"
            }
            [pscustomobject]@{ Path = "$relative/$name"; Source = $file.FullName; Hash = $item.sha256 }
        }
        foreach ($name in $required[$kind]) {
            if ($name -cnotin $seen.Keys) { throw "Missing required model entry: $relative/$name" }
        }
        [pscustomobject]@{ Path = "$relative/manifest.json"; Source = $manifest.FullName; Hash = Get-Sha256 $manifest.FullName }
    }
}

function Install-VoiceModels([string]$Destination, [object[]]$Files) {
    if (!$Files) { $Files = @(Get-VoiceModelFiles) }
    foreach ($file in $Files) {
        $target = "$Destination/models/$($file.Path)"
        [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target))
        [IO.File]::Copy($file.Source, $target, $true)
        if ((Get-Sha256 $target) -ine $file.Hash) { throw "Voice model copy failed: $target" }
    }
    Write-Host "Local STT/VAD: $($Files.Count) verified files -> $Destination/models"
}

function Publish-Component([string]$Id,[string]$Rid,[string]$Output,[string]$Configuration,[string]$ReleaseVersion,[bool]$Native) {
    $dest = $Output
    $exe = if ($Rid.StartsWith('win-')) { 'Saynextor.exe' } else { 'Saynextor' }
    if ($Id -ne 'app') {
        $manifest = $manifests[$Id]
        $package = "$Output/plugins/$Id"
        $dest = "$package/$Rid"
        $entry = $manifest.entrypoints.PSObject.Properties[$Rid]
        if (!$entry -or $entry.Value -cnotmatch "^$Rid/[a-zA-Z0-9_.-]+$" -or $entry.Value.Split('/')[1] -in '.', '..') {
            throw "Invalid or missing entrypoint: $Id / $Rid"
        }
        $exe = $entry.Value.Split('/')[1]
    }
    $release = $Configuration -eq 'Release'
    $options = @('publish',$projects[$Id],'-c',$Configuration,'-r',$Rid,'-o',$dest,
        '--self-contained',$release.ToString().ToLowerInvariant(),"-p:PublishAot=$Native","-p:Version=$ReleaseVersion")
    if ($release) { $options += @("-p:FileVersion=${ReleaseVersion}.0",'-p:DebugType=None','-p:DebugSymbols=false') }
    if ($Native) {
        $options += @('--artifacts-path',"$Output/build",'-p:PlatformTarget=AnyCPU')
        if ($Rid -ne (Get-LocalRid)) {
            if ($Rid.StartsWith('osx-')) { $options += '-p:StripSymbols=false' } # dsymutil is macOS-only
            $options += @('-p:UsePublishAotCross=true','-p:PublishAotCrossDebug=false')
        }
    }
    Write-Host "[$Configuration $Rid] $Id $ReleaseVersion -> $dest"
    Invoke-Sdk $options
    if (!(Test-Path -LiteralPath "$dest/$exe" -PathType Leaf)) { throw "Missing entry: $dest/$exe" }
    if ($Id -eq 'local') {
        Install-VoiceWorkers $Rid $dest
        # Release copies models directly into the filtered bundle, not the SDK scratch tree.
        if (!$release) { Install-VoiceModels $dest }
    }
    if (Uses-Sdl $Id) { Install-Sdl $Rid $dest }
    if ($Id -ne 'app') {
        # The catalog reads one manifest above the RID, not the SDK's nested copy.
        if (Test-Path -LiteralPath "$dest/plugin.json") { Remove-Item -LiteralPath "$dest/plugin.json" }
        $manifest.version = $ReleaseVersion
        $json = $manifest | ConvertTo-Json -Depth 32
        [IO.File]::WriteAllText("$package/plugin.json",$json,[Text.UTF8Encoding]::new($false))
    }
}

# Keep the payload separate from SDK output and never ship mutable settings.
function Copy-NativePackage([string]$Id,[string]$Rid,[string]$Raw,[string]$Bundle,[object[]]$VoiceModels) {
    $win = $Rid.StartsWith('win-')
    $mac = $Rid.StartsWith('osx-')
    $src = $Raw
    $dest = $Bundle
    $ui = $Id -eq 'app'
    $exe = if ($win) { 'Saynextor.exe' } else { 'Saynextor' }
    if (!$ui) {
        $src = "$Raw/plugins/$Id/$Rid"
        $dest = "$Bundle/plugins/$Id/$Rid"
        $exe = $manifests[$Id].entrypoints.PSObject.Properties[$Rid].Value.Split('/')[1]
        $ui = $manifests[$Id].role -eq 'animation'
    }
    [void][IO.Directory]::CreateDirectory($dest)
    if ($Id -ne 'app') {
        Copy-Item -LiteralPath "$Raw/plugins/$Id/plugin.json" -Destination "$Bundle/plugins/$Id/plugin.json"
    }
    $required = @($exe)
    $suffix = if ($mac) { 'dylib' } else { 'so' }
    if ($ui) {
        if ($win) { $required += @('av_libglesv2.dll','libHarfBuzzSharp.dll','libSkiaSharp.dll') }
        else {
            $required += @("libHarfBuzzSharp.$suffix","libSkiaSharp.$suffix")
            if ($mac) { $required += 'libAvaloniaNative.dylib' }
        }
    }
    if ($Id -eq 'app') {
        $model = 'epoch-13-avg-2-chunk-16-left-64'
        foreach ($name in 'en.phone','tokens.txt',"decoder-$model.onnx","encoder-$model.int8.onnx","joiner-$model.int8.onnx") {
            $required += "models/kws-model/$name"
        }
    }
    if ($Id -eq 'local') {
        foreach ($name in (Get-VoiceWorkers $Rid)) { $required += "workers/$name" }
        Install-VoiceModels $dest $VoiceModels
    }
    if ($Id -in 'app','local') {
        if ($win) { $required += @('onnxruntime.dll','sherpa-onnx-c-api.dll') }
        else {
            foreach ($lib in 'libonnxruntime','libsherpa-onnx-c-api') {
                $libs = @(Get-ChildItem -LiteralPath $src -File | Where-Object { $_.Name -match "^$lib(\.[0-9]+)*\.$suffix(\.[0-9]+)*$" })
                if (!$libs.Count) { throw "Missing $lib for $Rid" }
                $required += $libs.Name
            }
        }
    }
    if (Uses-Sdl $Id) {
        $sdl = if ($win) { 'SDL2.dll' } else { "libSDL2.$suffix" }
        $required += $sdl
    }
    foreach ($name in $required) {
        $file = Get-Item -LiteralPath "$src/$name" -ErrorAction Stop
        if (!$file.Length) { throw "Empty file: $file" }
        [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName("$dest/$name"))
        Copy-Item -LiteralPath $file.FullName -Destination "$dest/$name"
    }
}

# Archive previous releases outside releases/. Preserve unselected plugins on partial updates.
function Install-Bundle([string]$Source,[string]$Target,[switch]$KeepPlugins) {
    $parent = Split-Path -Parent $Target
    [void][IO.Directory]::CreateDirectory($parent)
    if (!(Test-Path -LiteralPath $Target)) { [IO.Directory]::Move($Source,$Target); return }
    if ((Get-Item -LiteralPath $Target).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Linked target: $Target" }
    if ($KeepPlugins -and (Test-Path -LiteralPath "$Target/plugins")) {
        foreach ($plugin in Get-ChildItem -LiteralPath "$Target/plugins" -Directory) {
            if ($plugin.Name -notin $projects.Keys -or (Test-Path -LiteralPath "$Source/plugins/$($plugin.Name)")) { continue }
            [void][IO.Directory]::CreateDirectory("$Source/plugins")
            Copy-Item -LiteralPath $plugin.FullName -Destination "$Source/plugins" -Recurse
        }
    }
    $old = Join-Path $repo "outputs/previous-$([guid]::NewGuid().ToString('N'))"
    [IO.Directory]::Move($Target,$old)
    try { [IO.Directory]::Move($Source,$Target) }
    catch { [IO.Directory]::Move($old,$Target); throw }
    Write-Host "Previous $Target -> $old"
}

# Skills ship with every release: copy docs/skills/<name>/ into <target>/skills/<name>/
# and write a manifest pinning the skill version (SKILL.md front matter) and file hashes.
function Get-SkillVersion([string]$SkillFile) {
    $text = [IO.File]::ReadAllText($SkillFile)
    $m = [regex]::Match($text, '(?s)^---\r?\n(.*?)\r?\n---')
    if (!$m.Success) { throw "Missing front matter: $SkillFile" }
    $v = [regex]::Match($m.Groups[1].Value, '(?m)^version:\s*(\d+\.\d+\.\d+)\s*$')
    if (!$v.Success) { throw "Missing semver version in front matter: $SkillFile" }
    return $v.Groups[1].Value
}

function Install-Skills([string]$Target, [string]$ProductVersion) {
    $source = Join-Path $repo 'docs/skills'
    if (!(Test-Path -LiteralPath $source -PathType Container)) { throw "Missing skills source: $source" }
    $stage = Join-Path $repo "outputs/skills-$([guid]::NewGuid().ToString('N'))"
    $entries = @()
    foreach ($skill in Get-ChildItem -LiteralPath $source -Directory) {
        if ($skill.Name -cnotmatch '^[a-z][a-z0-9-]*$') { throw "Invalid skill directory: $($skill.Name)" }
        if ($skill.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Linked skill: $($skill.Name)" }
        $file = Join-Path $skill.FullName 'SKILL.md'
        if (!(Test-Path -LiteralPath $file -PathType Leaf)) { throw "Missing SKILL.md: $($skill.Name)" }
        $version = Get-SkillVersion $file
        $files = @()
        foreach ($item in Get-ChildItem -LiteralPath $skill.FullName -Recurse -File) {
            if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Linked skill file: $($item.FullName)" }
            $rel = $item.FullName.Substring($skill.FullName.Length + 1).Replace('\', '/')
            if ($rel -match '(^|/)(__pycache__|\.git)(/|$)' -or $rel -match '\.pyc$') { continue }
            $dest = Join-Path $stage "$($skill.Name)/$rel"
            [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($dest))
            Copy-Item -LiteralPath $item.FullName -Destination $dest
            $files += [ordered]@{ path = $rel; bytes = $item.Length; sha256 = (Get-Sha256 $item.FullName) }
        }
        if (!$files.Count) { throw "Empty skill: $($skill.Name)" }
        $entries += [ordered]@{ name = $skill.Name; version = $version; files = $files }
        Write-Host "Skill $($skill.Name) $version ($($files.Count) files)"
    }
    if (!$entries.Count) { throw 'No skills found under docs/skills' }
    $manifest = [ordered]@{ productVersion = $ProductVersion; skills = $entries }
    $json = $manifest | ConvertTo-Json -Depth 8
    [IO.File]::WriteAllText((Join-Path $stage 'manifest.json'), $json, [Text.UTF8Encoding]::new($false))
    if (Test-Path -LiteralPath $Target) {
        if ((Get-Item -LiteralPath $Target).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Linked target: $Target" }
        $old = Join-Path $repo "outputs/previous-$([guid]::NewGuid().ToString('N'))"
        [IO.Directory]::Move($Target, $old)
        try { [IO.Directory]::Move($stage, $Target) }
        catch { [IO.Directory]::Move($old, $Target); throw }
        Write-Host "Previous $Target -> $old"
    } else {
        [void][IO.Directory]::CreateDirectory((Split-Path -Parent $Target))
        [IO.Directory]::Move($stage, $Target)
    }
}
