# SPDX-License-Identifier: GPL-2.0-or-later
[CmdletBinding()]
param([switch]$Test, [switch]$WithLighting, [switch]$Offline, [switch]$Preview, [switch]$LightingReplay)
$ErrorActionPreference = 'Stop'
$cache = Join-Path $PSScriptRoot 'cache'
$out = Join-Path $PSScriptRoot 'build'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$facade = Get-ChildItem "$env:WINDIR\Microsoft.NET\assembly\GAC_MSIL\netstandard" -Recurse -Filter netstandard.dll | Select-Object -First 1 -ExpandProperty FullName
if (!(Test-Path $compiler) -or !$facade) { throw 'Requires 64-bit Windows and .NET Framework 4.8.' }
New-Item -ItemType Directory -Force -Path $cache,$out,"$out\lib" | Out-Null
Add-Type -AssemblyName System.IO.Compression.FileSystem

function Get-CheckedArchive($FileName, $Url, $Digest) {
    $path = Join-Path $cache $FileName
    if (!(Test-Path -LiteralPath $path)) {
        if ($Offline) { throw "Missing cached file $FileName. Run once without -Offline." }
        Invoke-WebRequest -Uri $Url -OutFile "$path.part" -UseBasicParsing
        if ((Get-FileHash "$path.part").Hash -ne $Digest) { throw "Checksum mismatch for $FileName" }
        Move-Item -LiteralPath "$path.part" -Destination $path
    }
    if ((Get-FileHash $path).Hash -ne $Digest) { throw "Checksum mismatch for $FileName" }
    return $path
}

$packages = @{
    'NAudio.Core'   = '794645DBFD30E4880663D52D9D9224D55C301FA54228FF623C95D572C7887347'
    'NAudio.Wasapi' = 'C8396B8DBAB86A2619EDFD9158BEAF18C21CB86677099B5594950FD8651B9D1A'
}
$refs = @('System.Windows.Forms.dll','System.Drawing.dll','System.Web.Extensions.dll',$facade)
foreach ($name in $packages.Keys) {
    $package = $name.ToLowerInvariant()
    $archive = Get-CheckedArchive "$package.2.2.1.zip" "https://api.nuget.org/v3-flatcontainer/$package/2.2.1/$package.2.2.1.nupkg" $packages[$name]
    $zip = [IO.Compression.ZipFile]::OpenRead($archive)
    try {
        $dll = "$out\lib\$name.dll"
        [IO.Compression.ZipFileExtensions]::ExtractToFile($zip.GetEntry("lib/netstandard2.0/$name.dll"),$dll,$true)
        $refs += $dll
    } finally { $zip.Dispose() }
}
$arguments = @('/nologo','/platform:x64','/optimize+','/codepage:65001') + @($refs | ForEach-Object { "/reference:$_" })
$sources = @(Get-ChildItem "$PSScriptRoot\src" -Filter '*.cs' | Sort-Object Name | Select-Object -ExpandProperty FullName)
& $compiler @arguments /target:winexe "/out:$out\HuntsmanLocal.exe" @sources
if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }
Copy-Item "$PSScriptRoot\HuntsmanLocal.exe.config","$PSScriptRoot\NAudio-LICENSE.txt","$PSScriptRoot\LICENSE" $out -Force
if ($WithLighting) {
    $file = 'OpenRGB_1.0_Windows_64_81bbe18.zip'
    $archive = Get-CheckedArchive $file "https://codeberg.org/OpenRGB/OpenRGB/releases/download/release_1.0/$file" '182A52A3C97C4C4AE52C80286B4260C9666C51C3447DBC416EE8945F66192E90'
    $staging = Join-Path $cache ([guid]::NewGuid().ToString('N'))
    [IO.Compression.ZipFile]::ExtractToDirectory($archive, $staging)
    $runtime = Join-Path $out 'OpenRGB'
    New-Item -ItemType Directory -Path "$runtime\config" -Force | Out-Null
    Copy-Item -Path "$staging\OpenRGB Windows 64-bit\*" -Destination $runtime -Recurse -Force
    Copy-Item "$PSScriptRoot\OpenRGB.json" "$runtime\config\OpenRGB.json" -Force
    if (!(Test-Path "$runtime\OpenRGB.exe")) { throw 'Missing OpenRGB executable.' }
    if ((Split-Path -Parent $staging) -eq $cache) { Remove-Item -LiteralPath $staging -Recurse -Force }
}
if ($Test) {
    $tests = Get-ChildItem "$PSScriptRoot\tests" -Filter '*-tests.cs'
    if (!$tests) { throw 'No test files found.' }
    foreach ($testFile in $tests) {
        $class = (Select-String -Path $testFile.FullName -Pattern '^class (\w+Tests)\b').Matches.Groups[1].Value
        if (!$class) { throw "Missing test entry point in $testFile." }
        $exe = Join-Path $out "$class.exe"
        & $compiler @arguments /target:exe "/main:$class" "/out:$exe" @sources $testFile.FullName
        if ($LASTEXITCODE -ne 0) { throw "$class compilation failed." }
        Copy-Item "$out\HuntsmanLocal.exe.config" "$exe.config" -Force
        & $exe
        if ($LASTEXITCODE -ne 0) { throw "$class failed." }
    }
}
if ($LightingReplay) {
    $example = Join-Path $PSScriptRoot 'examples\lighting-check'
    $export = Join-Path $example 'ExportLightingReplay.cs'
    $template = Join-Path $example 'replay-template.html'
    $replay = Join-Path $out 'lighting-check.html'
    $fixture = Join-Path $out 'lighting-check-example.ChromaEffects'
    $exe = Join-Path $out 'ExportLightingReplay.exe'
    & $compiler @arguments /target:exe /main:ExportLightingReplay "/out:$exe" @sources $export
    if ($LASTEXITCODE -ne 0) { throw 'Lighting replay compilation failed.' }
    Copy-Item "$out\HuntsmanLocal.exe.config" "$exe.config" -Force
    & $exe $template $replay $fixture
    if ($LASTEXITCODE -ne 0) { throw 'Lighting replay generation failed.' }
    Write-Host "Lighting replay: $replay"
}
if ($Preview) {
    $process = Start-Process -FilePath "$out\HuntsmanLocal.exe" -ArgumentList '--ui-preview' -WindowStyle Hidden -Wait -PassThru
    if ($process.ExitCode -ne 0 -or !(Test-Path "$out\interface-preview.png")) { throw 'Preview failed. Close other running copies and try again.' }
}
Write-Host "Ready: $out\HuntsmanLocal.exe"
