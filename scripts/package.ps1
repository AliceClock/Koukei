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
        -p:AppxBundle=Never -p:GenerateAppxPackageOnBuild=true -p:AppxPackageSigningEnabled=false -p:WindowsAppSDKSelfContained=true `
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
    if ($names -notcontains 'Koukei.exe' -or $names -notcontains 'ffmpeg/win-x64/avcodec-62.dll') { throw 'The app or FFmpeg is missing.' }
    if ($names -notcontains 'mpv/win-x64/libmpv-2.dll') { throw 'Koukei libmpv runtime is missing.' }
    if ($names -contains 'Koukei.Data.dll') { throw 'The library database assembly leaked into Koukei.' }
} finally { $zip.Dispose() }
$output = Join-Path $destination "Koukei-$Version-win-x64.msix"
Move-Item -LiteralPath $packages[0].FullName -Destination $output -Force
$output
