[CmdletBinding()]
param([ValidateSet('Debug','Release')][string]$Configuration = 'Debug')
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
foreach ($project in @('tests/Koukei.Application.Tests/Koukei.Application.Tests.csproj')) {
    dotnet test (Join-Path $root $project) -c $Configuration -p:Platform=x64 --filter 'Category!=DeviceAcceptance' --nologo
    if ($LASTEXITCODE -ne 0) { throw "Tests failed for $project." }
}
