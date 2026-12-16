[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$feed = Join-Path $root 'dependencies/nuget'
$manifest = Get-Content -LiteralPath (Join-Path $feed 'LibMpv.Managed.Native.WinX64.manifest.json') -Raw | ConvertFrom-Json
if ($manifest.packageId -ne 'LibMpv.Managed.Native.WinX64' -or $manifest.version -notmatch '^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$') {
    throw 'Invalid native package manifest.'
}
$package = Join-Path $feed "LibMpv.Managed.Native.WinX64.$($manifest.version).nupkg"
if ($manifest.packageSha256 -notmatch '^[a-fA-F0-9]{64}$' -or
    (Get-FileHash -LiteralPath $package -Algorithm SHA256).Hash -ne $manifest.packageSha256) {
    throw 'Native package hash mismatch.'
}
[xml]$project = Get-Content -LiteralPath (Join-Path $root 'Koukei.Mpv/Koukei.Mpv.csproj') -Raw
$reference = @($project.Project.ItemGroup.PackageReference | Where-Object Include -eq $manifest.packageId)
if ($reference.Count -ne 1 -or $reference[0].Version -ne "[$($manifest.version)]") {
    throw 'Koukei package reference does not match the pinned native package.'
}
$zip = [IO.Compression.ZipFile]::OpenRead($package)
try {
    foreach ($pair in @(
        @('runtimes/win-x64/native/libmpv-2.dll', $manifest.runtimeSha256),
        @('corresponding-source.tar.xz', $manifest.sourceArchiveSha256)
    )) {
        $entry = $zip.GetEntry($pair[0])
        if (!$entry -or $pair[1] -notmatch '^[a-fA-F0-9]{64}$') { throw "Missing native artifact or hash: $($pair[0])" }
        $stream = $entry.Open()
        try { $hash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream)) }
        finally { $stream.Dispose() }
        if ($hash -ne $pair[1]) { throw "Native artifact hash mismatch: $($pair[0])" }
    }
    foreach ($path in @('LICENSES.md', 'RUNTIME.md', 'runtime.sha256', 'sources.lock.tsv', 'build-environment.txt', 'toolchain-packages.tsv', 'buildTransitive/LibMpv.Managed.Native.WinX64.targets')) {
        if (!$zip.GetEntry($path)) { throw "Missing native package material: $path" }
    }
} finally { $zip.Dispose() }
Write-Output 'Native libmpv package, runtime and corresponding source hashes passed.'
