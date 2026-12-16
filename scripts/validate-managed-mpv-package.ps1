[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$feed = Join-Path $root 'dependencies/nuget'
$manifest = Get-Content -LiteralPath (Join-Path $feed 'LibMpv.Managed.manifest.json') -Raw | ConvertFrom-Json
if ($manifest.packageId -ne 'LibMpv.Managed' -or $manifest.version -notmatch '^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$') {
    throw 'Invalid managed package manifest.'
}
$name = "LibMpv.Managed.$($manifest.version)"
foreach ($entry in @(@("$name.nupkg", $manifest.packageSha256), @("$name.sources.zip", $manifest.sourceArchiveSha256))) {
    if ($entry[1] -notmatch '^[a-fA-F0-9]{64}$' -or
        (Get-FileHash -LiteralPath (Join-Path $feed $entry[0]) -Algorithm SHA256).Hash -ne $entry[1]) {
        throw "Managed package hash mismatch: $($entry[0])"
    }
}
[xml]$project = Get-Content -LiteralPath (Join-Path $root 'Koukei.Mpv/Koukei.Mpv.csproj') -Raw
$reference = @($project.Project.ItemGroup.PackageReference | Where-Object Include -eq 'LibMpv.Managed')
if ($reference.Count -ne 1 -or $reference[0].Version -ne "[$($manifest.version)]") {
    throw 'Koukei package reference does not match the pinned managed package.'
}
Write-Output 'Managed libmpv package and source archive hashes passed.'
