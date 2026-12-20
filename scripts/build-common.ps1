#requires -Version 5.1
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$repo = Split-Path -Parent $PSScriptRoot
$app = Join-Path $repo 'src/Host/Netor.Seenextor.App/Netor.Seenextor.App.csproj'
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
            if ((Get-FileHash -LiteralPath $tmp -Algorithm SHA256).Hash -ne $sha) { throw 'SDL2 download checksum mismatch' }
            [IO.File]::Move($tmp,$package)
        } finally {
            if (Test-Path -LiteralPath $tmp) { Remove-Item -LiteralPath $tmp -Force }
        }
    }
    if ((Get-FileHash -LiteralPath $package -Algorithm SHA256).Hash -ne $sha) { throw "Invalid SDL2 package: $package" }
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
function Publish-Component([string]$Id,[string]$Rid,[string]$Output,[string]$Configuration,[string]$ReleaseVersion,[bool]$Native) {
    $dest = $Output
    $exe = if ($Rid.StartsWith('win-')) { 'Seenextor.exe' } else { 'Seenextor' }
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
    if ($Id -in 'app','moss') { Install-Sdl $Rid $dest }
    if ($Id -ne 'app') {
        # The catalog reads one manifest above the RID, not the SDK's nested copy.
        if (Test-Path -LiteralPath "$dest/plugin.json") { Remove-Item -LiteralPath "$dest/plugin.json" }
        $manifest.version = $ReleaseVersion
        $json = $manifest | ConvertTo-Json -Depth 32
        [IO.File]::WriteAllText("$package/plugin.json",$json,[Text.UTF8Encoding]::new($false))
    }
}

# Keep the payload separate from SDK output and never ship mutable settings.
function Copy-NativePackage([string]$Id,[string]$Rid,[string]$Raw,[string]$Bundle) {
    $win = $Rid.StartsWith('win-')
    $mac = $Rid.StartsWith('osx-')
    $src = $Raw
    $dest = $Bundle
    $ui = $Id -eq 'app'
    $exe = if ($win) { 'Seenextor.exe' } else { 'Seenextor' }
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
        if ($win) { $required += @('onnxruntime.dll','sherpa-onnx-c-api.dll') }
        else {
            foreach ($lib in 'libonnxruntime','libsherpa-onnx-c-api') {
                $libs = @(Get-ChildItem -LiteralPath $src -File | Where-Object { $_.Name -match "^$lib(\.[0-9]+)*\.$suffix(\.[0-9]+)*$" })
                if (!$libs.Count) { throw "Missing $lib for $Rid" }
                $required += $libs.Name
            }
        }
    }
    if ($Id -in 'app','moss') {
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
