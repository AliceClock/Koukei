[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^\d{1,5}(\.\d{1,5}){3}$')][string]$Version,
    [ValidateSet('Debug','Release')][string]$Configuration = 'Release'
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$destination = Join-Path $root 'artifacts/msix'
$manifest = Join-Path $root 'Koukei.UI/Package.appxmanifest'
$original = [IO.File]::ReadAllText($manifest)
try {
    $updated = $original -replace '(?s)(<Identity\b[^>]*?\bVersion=")[^"]+(")', ('${1}' + $Version + '${2}')
    [IO.File]::WriteAllText($manifest, $updated)
    dotnet build (Join-Path $root 'Koukei.UI/Koukei.UI.csproj') -c $Configuration -p:Platform=x64 -p:RuntimeIdentifier=win-x64 `
        -p:WindowsPackageType=MSIX -p:AppxBundle=Never -p:GenerateAppxPackageOnBuild=true -p:AppxPackageSigningEnabled=false -p:WindowsAppSDKSelfContained=true `
        "-p:AppxPackageDir=$destination\"
    if ($LASTEXITCODE -ne 0) { throw 'MSIX build failed.' }
} finally {
    [IO.File]::WriteAllText($manifest, $original)
}

$packages = @(Get-ChildItem -LiteralPath $destination -Recurse -Filter "*_${Version}_x64*.msix" |
    Where-Object { $_.Name -like 'Koukei.UI_*' })
if ($packages.Count -ne 1) { throw 'Expected exactly one app MSIX for this version.' }
$zip = [IO.Compression.ZipFile]::OpenRead($packages[0].FullName)
try {
    $names = @($zip.Entries.FullName)
    if ($names -notcontains 'coreclr.dll') { throw 'The .NET runtime is missing from this package.' }
    $reader = [IO.StreamReader]::new($zip.GetEntry('AppxManifest.xml').Open())
    try { [xml]$actual = $reader.ReadToEnd() } finally { $reader.Dispose() }
    if ($actual.Package.Identity.Name -ne 'AliceClock.Koukei.Player' -or $actual.Package.Identity.Version -ne $Version) {
        throw 'Unexpected package identity or version.'
    }
    if ($names -notcontains 'Koukei.exe') { throw 'The app executable is missing.' }
    if ($names -match '^ffmpeg/|(^|/)((?:ffmpeg|ffprobe)(?:\.exe)?|Koukei\.Ffmpeg\.dll|FFmpeg\.AutoGen[^/]*\.dll|(?:avcodec|avformat|avdevice|avfilter|avutil|swresample|swscale)-\d+\.dll)$') {
        throw 'An obsolete standalone FFmpeg dependency leaked into the package.'
    }
    if ($names -match '^mpv/win-x64/') { throw 'An obsolete private libmpv runtime leaked into the package.' }
    if ($names -notcontains 'libmpv-2.dll' -and $names -notcontains 'runtimes/win-x64/native/libmpv-2.dll') {
        throw 'The standard libmpv native runtime package is missing.'
    }
    if ($names -notcontains 'LibMpv.Managed.dll') { throw 'Independent managed libmpv wrapper is missing.' }
    if ($names -notcontains 'licenses/LibMpv.Managed.LICENSE.txt' -or $names -notcontains 'licenses/LibMpv.Managed.NOTICES.txt') {
        throw 'Independent managed libmpv license notices are missing.'
    }
    foreach ($notice in @('LICENSES.md', 'RUNTIME.md', 'runtime.sha256', 'corresponding-source.tar.xz', 'corresponding-source.tar.xz.sha256', 'sources.lock.tsv', 'build-environment.txt', 'toolchain-packages.tsv')) {
        if ($names -notcontains "libmpv-notices/$notice") { throw "Native libmpv distribution notice is missing: $notice" }
    }
    if ($names -notcontains 'libmpv-notices/licenses/harfbuzz/src/ms-use/COPYING') {
        throw 'HarfBuzz ms-use license is missing from the package.'
    }
    foreach ($component in @('mpv', 'ffmpeg')) {
        if (-not ($names -match "^libmpv-notices/licenses/$component/[^/]+")) {
            throw "Native libmpv component licenses are missing: $component"
        }
    }
    if ($names -contains 'Koukei.Data.dll') { throw 'The library database assembly leaked into Koukei.' }
} finally { $zip.Dispose() }
$output = Join-Path $destination "Koukei-$Version-win-x64.msix"
Move-Item -LiteralPath $packages[0].FullName -Destination $output -Force
$output
