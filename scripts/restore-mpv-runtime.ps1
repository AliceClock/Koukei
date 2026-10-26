[CmdletBinding()]
param([string]$ManifestPath = (Join-Path $PSScriptRoot '../build/native-mpv/runtime-release.json'))
$ErrorActionPreference = 'Stop'
$repositoryRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$release = Get-Content -LiteralPath $ManifestPath -Raw | ConvertFrom-Json
if ($release.status -ne 'validated' -or $release.extensionAbi -ne 1) {
    throw 'The Koukei ABI v1 runtime has not been built and validated. Publish the native workflow result and pin its runtime-release.json first.'
}
if ($release.url -notmatch '^https://github\.com/AliceClock/Koukei/releases/download/libmpv-koukei-v[0-9]+\.[0-9]+\.[0-9]+/koukei-libmpv-win-x64\.zip$' -or $release.sha256 -notmatch '^[a-fA-F0-9]{64}$') {
    throw 'A versioned AliceClock/Koukei Release URL and fixed SHA-256 are required.'
}
$stage = Join-Path $repositoryRoot ('.benchmark/native-runtime-restore-' + [Guid]::NewGuid().ToString('N'))
$destination = [IO.Path]::GetFullPath((Join-Path $repositoryRoot 'native/mpv/win-x64'))
$backup = $destination + '.previous'
foreach ($target in @($stage, $destination, $backup)) {
    if (-not $target.StartsWith($repositoryRoot + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) { throw 'Runtime path escaped the repository.' }
}
New-Item -ItemType Directory -Path $stage -Force | Out-Null
try {
    $archive = Join-Path $stage 'runtime.zip'
    Invoke-WebRequest -Uri $release.url -OutFile $archive
    if ((Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash -ne $release.sha256) { throw 'Runtime archive SHA-256 mismatch.' }
    $package = Join-Path $stage 'package'
    [IO.Compression.ZipFile]::ExtractToDirectory($archive, $package)
    $runtime = Join-Path $package 'runtime'
    $build = Get-Content -LiteralPath (Join-Path $package 'build-manifest.json') -Raw | ConvertFrom-Json
    if ($build.extension_abi -ne 1 -or -not $build.validation.windows_runtime -or $build.gpl) { throw 'Runtime build manifest failed validation.' }
    foreach ($entry in $build.files.PSObject.Properties) {
        $file = [IO.Path]::GetFullPath((Join-Path $package $entry.Name))
        if (-not $file.StartsWith($package + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) { throw 'Manifest path escaped the package.' }
        if ((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ne $entry.Value) { throw ('Runtime file hash mismatch: ' + $entry.Name) }
    }
    if (Test-Path -LiteralPath $destination) {
        Get-ChildItem -LiteralPath $destination -Directory | ForEach-Object { Copy-Item -LiteralPath $_.FullName -Destination $runtime -Recurse }
        Get-ChildItem -LiteralPath $destination -File | Where-Object { $_.Extension -eq '.conf' } | ForEach-Object { Copy-Item -LiteralPath $_.FullName -Destination $runtime }
    }
    Copy-Item -LiteralPath (Join-Path $package 'build-manifest.json') -Destination $runtime
    & (Join-Path $PSScriptRoot 'validate-mpv-runtime.ps1') -RuntimePath $runtime -ManifestPath $ManifestPath
    if (Test-Path -LiteralPath $backup) { Remove-Item -LiteralPath $backup -Recurse -Force }
    if (Test-Path -LiteralPath $destination) { Move-Item -LiteralPath $destination -Destination $backup }
    try { Move-Item -LiteralPath $runtime -Destination $destination }
    catch { if (Test-Path -LiteralPath $backup) { Move-Item -LiteralPath $backup -Destination $destination }; throw }
    Write-Host 'Restored validated Koukei libmpv. Restart the application. Previous runtime remains in win-x64.previous for rollback.'
}
finally { Remove-Item -LiteralPath $stage -Recurse -Force }
