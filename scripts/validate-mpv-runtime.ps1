[CmdletBinding()]
param(
    [string]$RuntimePath = (Join-Path $PSScriptRoot '../native/mpv/win-x64'),
    [string]$ManifestPath = (Join-Path $PSScriptRoot '../build/native-mpv/runtime-release.json')
)
$ErrorActionPreference = 'Stop'
$release = Get-Content -LiteralPath $ManifestPath -Raw | ConvertFrom-Json
if ($release.status -ne 'validated' -or $release.extensionAbi -ne 1) { throw 'Koukei extension ABI v1 runtime release is pending. The previous DLL cannot be used with this application version.' }
$build = Get-Content -LiteralPath (Join-Path $RuntimePath 'build-manifest.json') -Raw | ConvertFrom-Json
if ((Get-FileHash -LiteralPath (Join-Path $RuntimePath 'build-manifest.json') -Algorithm SHA256).Hash -ne $release.manifestSha256) { throw 'Native manifest does not match the pinned Release manifest.' }
if ($build.extension_abi -ne 1 -or -not $build.validation.windows_runtime -or $build.gpl) { throw 'Native build manifest is not validated for this application.' }
foreach ($entry in $release.files.PSObject.Properties) {
    $relative = $entry.Name -replace '^runtime/', ''
    $root = [IO.Path]::GetFullPath($RuntimePath)
    $file = [IO.Path]::GetFullPath((Join-Path $root $relative))
    if (-not $file.StartsWith($root + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) { throw 'Runtime manifest path escaped the runtime directory.' }
    if ((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ne $entry.Value) { throw ('Native runtime hash mismatch: ' + $relative) }
}
if (-not (Test-Path -LiteralPath (Join-Path $RuntimePath 'vulkan-1.dll'))) { throw 'The non-system Vulkan loader is missing.' }
Write-Host 'Native runtime manifest and DLL hashes passed.'
