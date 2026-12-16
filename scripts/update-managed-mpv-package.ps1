[CmdletBinding()]
param([string]$SourcePath = (Join-Path $PSScriptRoot '../../LibMpv.Managed'))
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$source = (Resolve-Path -LiteralPath $SourcePath).Path
$project = Join-Path $source 'src/LibMpv.Managed/LibMpv.Managed.csproj'
[xml]$definition = Get-Content -LiteralPath $project -Raw
$version = [string]$definition.Project.PropertyGroup.Version
if ($version -notmatch '^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$') { throw 'Invalid managed package version.' }
[xml]$consumer = Get-Content -LiteralPath (Join-Path $root 'Koukei.Mpv/Koukei.Mpv.csproj') -Raw
$reference = @($consumer.Project.ItemGroup.PackageReference | Where-Object Include -eq 'LibMpv.Managed')
if ($reference.Count -ne 1 -or $reference[0].Version -ne "[$version]") {
    throw "Pin Koukei.Mpv to [$version] before updating its package."
}

$stage = Join-Path $root ('artifacts/managed-mpv-package-' + [Guid]::NewGuid().ToString('N'))
$feed = Join-Path $root 'dependencies/nuget'
New-Item -ItemType Directory -Force -Path $stage, $feed | Out-Null
dotnet pack $project -c Release -o $stage --nologo --disable-build-servers
if ($LASTEXITCODE -ne 0) { throw 'Managed libmpv package build failed.' }
$name = "LibMpv.Managed.$version"
$package = Join-Path $stage "$name.nupkg"
if (!(Test-Path -LiteralPath $package)) { throw 'Expected managed package was not produced.' }

# Keep the exact build inputs beside the binary so this unpublished snapshot can be rebuilt.
# This archive is a distribution artifact; editable source remains in LibMpv.Managed.
$inputs = @('Directory.Build.props', 'README.md', 'LICENSE', 'THIRD-PARTY-NOTICES.txt')
$inputs += @(Get-ChildItem -LiteralPath (Join-Path $source 'src/LibMpv.Managed') -Recurse -File |
    Where-Object { $_.Extension -in @('.cs', '.csproj') -and $_.FullName -notmatch '[\\/](bin|obj)[\\/]' } |
    ForEach-Object { [IO.Path]::GetRelativePath($source, $_.FullName).Replace('\', '/') })
$hashes = [ordered]@{}
$archive = Join-Path $stage "$name.sources.zip"
$zip = [IO.Compression.ZipFile]::Open($archive, [IO.Compression.ZipArchiveMode]::Create)
try {
    foreach ($relative in ($inputs | Sort-Object -Unique)) {
        $file = Join-Path $source $relative
        $hashes[$relative] = (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash.ToLowerInvariant()
        [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $file, $relative) | Out-Null
    }
} finally { $zip.Dispose() }
$commit = git -C $source -c core.fsmonitor=false rev-parse HEAD
if ($LASTEXITCODE -ne 0) { throw 'Could not read independent source repository revision.' }
$changes = @(git -C $source -c core.fsmonitor=false status --porcelain)
if ($LASTEXITCODE -ne 0) { throw 'Could not read independent source repository status.' }
$manifest = [ordered]@{
    packageId = 'LibMpv.Managed'
    version = $version
    repository = 'https://github.com/AliceClock/LibMpv.Managed'
    baseCommit = $commit.Trim()
    sourceHasUncommittedChanges = $changes.Count -gt 0
    packageFile = "$name.nupkg"
    packageSha256 = (Get-FileHash -LiteralPath $package -Algorithm SHA256).Hash.ToLowerInvariant()
    sourceArchive = "$name.sources.zip"
    sourceArchiveSha256 = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash.ToLowerInvariant()
    sourceFiles = $hashes
}
Copy-Item -LiteralPath $package, $archive -Destination $feed -Force
$manifest | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $feed 'LibMpv.Managed.manifest.json') -Encoding utf8
Write-Output "Updated $name in $feed. No package was published."
