[CmdletBinding()]
param(
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Debug",

    [switch]$SkipUiAutomation
)

$ErrorActionPreference = "Stop"
$repositoryRoot = Split-Path -Parent $PSScriptRoot
$uiTestOutputArguments = @(
    "-p:BaseOutputPath=bin/UnpackagedTests/",
    "-p:KoukeiBuildFlavor=UnpackagedTests"
)

function Invoke-TestCommand {
    param(
        [Parameter(Mandatory)]
        [string[]]$Arguments
    )

    & dotnet @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet $($Arguments -join ' ') failed with exit code $LASTEXITCODE."
    }
}

Push-Location $repositoryRoot
try {
    & (Join-Path $PSScriptRoot 'validate-mpv-runtime.ps1')
    Write-Host "Running metadata tests..."
    Invoke-TestCommand @(
        "test",
        "Koukei.Metadata/Tests/Koukei.Metadata.Tests.csproj",
        "-c", $Configuration,
        "--nologo",
        "--verbosity:minimal"
    )

    Write-Host "Running core tests..."
    Invoke-TestCommand @(
        "test",
        "tests/Koukei.Core.Tests/Koukei.Core.Tests.csproj",
        "-c", $Configuration,
        "--filter", "Category!=Performance",
        "--nologo",
        "--verbosity:minimal"
    )

    Write-Host "Running Application tests (device and native integration are separate)..."
    Invoke-TestCommand @(
        "test", "tests/Koukei.Application.Tests/Koukei.Application.Tests.csproj",
        "-c", $Configuration, "--filter", "Category!=DeviceIntegration&Category!=NativeIntegration&Category!=DeviceAcceptance",
        "--nologo", "--verbosity:minimal"
    )

    Write-Host "Running UI contract tests..."
    $uiContractArguments = @(
        "test",
        "tests/Koukei.UI.Tests/Koukei.UI.Tests.csproj",
        "-m:1",
        "-c", $Configuration,
        "-p:Platform=x64",
        "-p:WindowsPackageType=None",
        "-p:WindowsAppSDKSelfContained=true",
        "--filter", "Category!=UIAutomation",
        "--nologo",
        "--verbosity:minimal"
    ) + $uiTestOutputArguments
    Invoke-TestCommand $uiContractArguments

    if (-not $SkipUiAutomation) {
        Write-Host "Running interactive UI navigation smoke test..."
        $uiExecutablePath = Join-Path $repositoryRoot (
            "Koukei.UI\bin\UnpackagedTests\x64\{0}\net8.0-windows10.0.19041.0\win-x64\Koukei.UI.exe" -f $Configuration)
        if (-not (Test-Path -LiteralPath $uiExecutablePath)) {
            throw "The isolated unpackaged UI executable was not generated at '$uiExecutablePath'."
        }

        $previousUiExecutable = [Environment]::GetEnvironmentVariable("KOUKEI_UI_EXE", "Process")
        try {
            $env:KOUKEI_UI_EXE = $uiExecutablePath
            $uiAutomationArguments = @(
                "test",
                "tests/Koukei.UI.Tests/Koukei.UI.Tests.csproj",
                "-c", $Configuration,
                "-p:Platform=x64",
                "-p:WindowsPackageType=None",
                "-p:WindowsAppSDKSelfContained=true",
                "--no-build",
                "--no-restore",
                "--filter", "Category=UIAutomation",
                "--nologo",
                "--verbosity:minimal"
            ) + $uiTestOutputArguments
            Invoke-TestCommand $uiAutomationArguments
        }
        finally {
            if ($null -eq $previousUiExecutable) {
                Remove-Item Env:KOUKEI_UI_EXE -ErrorAction SilentlyContinue
            }
            else {
                $env:KOUKEI_UI_EXE = $previousUiExecutable
            }
        }
    }
}
finally {
    Pop-Location
}
