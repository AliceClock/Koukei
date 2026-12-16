[CmdletBinding(DefaultParameterSetName='Run')]
param(
    [ValidateSet('Light','Dark','Default')][string]$Theme = 'Light',
    [ValidateSet('All','Video','Music')][string]$Part = 'All',
    [switch]$English,
    [Parameter(ParameterSetName='Run')][switch]$NoBuild,
    [Parameter(ParameterSetName='Compile')][switch]$BuildOnly
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$project = Join-Path $root 'Koukei.UI/Koukei.UI.csproj'
$targets = Join-Path $PSScriptRoot 'WinUIRegression.targets'
$output = (New-Item -ItemType Directory -Path (Join-Path $root 'artifacts/modern-ui') -Force).FullName
$buildLog = Join-Path $output "winui-build-$Theme.log"
$variant = if ($English) { 'WinUIRegressionEnglish' } else { 'WinUIRegression' }
if (!$NoBuild) {
    dotnet build $project -c Debug -p:Platform=x64 -p:KoukeiBuildFlavor=UnpackagedTests "-p:BaseIntermediateOutputPath=obj/$variant/" "-p:BaseOutputPath=bin/$variant/" "-p:KoukeiEnglishTest=$English" "-p:CustomAfterMicrosoftCommonTargets=$targets" --nologo --disable-build-servers *> $buildLog
    if ($LASTEXITCODE -ne 0) {
        Select-String -LiteralPath $buildLog -Pattern 'error ' | Select-Object -First 8
        throw "Test build failed. See $buildLog"
    }
    Get-Content $buildLog -Tail 5
}
$executables = @(Get-ChildItem (Join-Path $root "Koukei.UI/bin/$variant/x64/Debug") -Filter Koukei.exe -File -Recurse)
if ($executables.Count -ne 1) { throw 'Expected one isolated test executable.' }
if ($BuildOnly) { return }
if (Get-Process -Name 'Koukei' -ErrorAction SilentlyContinue) { throw 'Another Koukei process is running.' }
$exe = $executables[0]
$video = Join-Path $root 'tests/Koukei.Application.Tests/Fixtures/black-intro.mp4'
$folder = (New-Item -ItemType Directory -Path (Join-Path $output ('winui-' + $Theme + '-' + [Guid]::NewGuid().ToString('N')))).FullName
$log = Join-Path $folder 'winui.log'
Set-Content -LiteralPath (Join-Path $folder 'app-theme.txt') -Value $Theme
Write-Output "WinUI log $log"
$process = Start-Process -FilePath $exe.FullName -WorkingDirectory $exe.DirectoryName -WindowStyle Hidden -PassThru -Environment @{
    KOUKEI_PLAYER_DATA_HOME = $folder
    KOUKEI_UI_STARTUP_DIAGNOSTICS = $log
    KOUKEI_SMOKE_VIDEO = $video
    KOUKEI_SMOKE_SECOND_VIDEO = (Join-Path $root 'tests/Koukei.Application.Tests/Fixtures/white-intro.mp4')
    KOUKEI_TEST_PART = $Part
    KOUKEI_QA_ENGLISH = $English.ToString()
}
try {
    if (!$process.WaitForExit(120000)) { throw 'Isolated test timed out.' }
    if ($process.ExitCode -ne 0) { throw "Test exited with code $($process.ExitCode)" }
    $messages = Get-Content -LiteralPath $log -Raw
    if ($messages -notmatch "WINUI PASS $Part" -or $messages -match 'WINUI ERROR|Unhandled XAML|Player shutdown failed|Native playback runtime validation failed') {
        throw "UI checks failed. See $log"
    }
} finally {
    if (Test-Path $log) { Get-Content -LiteralPath $log -Tail 25 }
    if (!$process.HasExited) {
        $process.CloseMainWindow() | Out-Null
        if (!$process.WaitForExit(7000)) { Stop-Process -InputObject $process }
    }
}
