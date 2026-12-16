[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Artifacts,
    [string]$SourcePath = (Join-Path $PSScriptRoot '../../LibMpv.Managed')
)
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$source = (Resolve-Path -LiteralPath $SourcePath).Path
$artifactsPath = (Resolve-Path -LiteralPath $Artifacts).Path
[xml]$definition = Get-Content -LiteralPath (Join-Path $source 'native/package/LibMpv.Managed.Native.WinX64.csproj') -Raw
$version = [string]$definition.Project.PropertyGroup.Version
if ($version -notmatch '^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$') { throw 'Invalid native package version.' }
[xml]$consumer = Get-Content -LiteralPath (Join-Path $root 'Koukei.Mpv/Koukei.Mpv.csproj') -Raw
$reference = @($consumer.Project.ItemGroup.PackageReference | Where-Object Include -eq 'LibMpv.Managed.Native.WinX64')
if ($reference.Count -ne 1 -or $reference[0].Version -ne "[$version]") {
    throw "Pin Koukei.Mpv to native [$version] before updating its package."
}
$stage = Join-Path $root ('artifacts/native-mpv-package-' + [Guid]::NewGuid().ToString('N'))
$feed = Join-Path $root 'dependencies/nuget'
New-Item -ItemType Directory -Force -Path $stage, $feed | Out-Null
& (Join-Path $source 'scripts/Pack-Native.ps1') -Artifacts $artifactsPath -Output $stage
$package = Join-Path $stage "LibMpv.Managed.Native.WinX64.$version.nupkg"
if (!(Test-Path -LiteralPath $package)) { throw 'Expected native package was not produced.' }
$commit = git -C $source -c core.fsmonitor=false rev-parse HEAD
if ($LASTEXITCODE -ne 0) { throw 'Could not read independent repository revision.' }
$changes = @(git -C $source -c core.fsmonitor=false status --porcelain)
if ($LASTEXITCODE -ne 0) { throw 'Could not read independent repository status.' }
$manifest = [ordered]@{
    packageId = 'LibMpv.Managed.Native.WinX64'
    version = $version
    repository = 'https://github.com/AliceClock/LibMpv.Managed'
    baseCommit = $commit.Trim()
    sourceHasUncommittedChanges = $changes.Count -gt 0
    packageSha256 = (Get-FileHash -LiteralPath $package -Algorithm SHA256).Hash.ToLowerInvariant()
    runtimeSha256 = (Get-FileHash -LiteralPath (Join-Path $artifactsPath 'runtime/libmpv-2.dll') -Algorithm SHA256).Hash.ToLowerInvariant()
    sourceArchiveSha256 = (Get-FileHash -LiteralPath (Join-Path $artifactsPath 'corresponding-source.tar.xz') -Algorithm SHA256).Hash.ToLowerInvariant()
}
Copy-Item -LiteralPath $package -Destination $feed -Force
$manifest | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $feed 'LibMpv.Managed.Native.WinX64.manifest.json') -Encoding utf8
& (Join-Path $PSScriptRoot 'validate-native-mpv-package.ps1')
Write-Output "Updated native $version in $feed. No package was published."
