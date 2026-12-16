[CmdletBinding()]
param([ValidateSet('Debug','Release')][string]$Configuration = 'Debug', [switch]$Startup)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$project = Join-Path $root 'tests/Koukei.Application.Tests/Koukei.Application.Tests.csproj'
dotnet test $project -c $Configuration -p:Platform=x64 --filter 'Category!=DeviceAcceptance' --nologo
if ($LASTEXITCODE -ne 0) { throw "Tests failed for $project." }

if (!$Startup) { return }

$ui = Join-Path $root 'Koukei.UI/Koukei.UI.csproj'
$properties = @("-p:Configuration=$Configuration", '-p:Platform=x64', '-p:BaseOutputPath=bin/StartupTest/',
    '-p:KoukeiBuildFlavor=UnpackagedTests')
dotnet build $ui @properties --nologo
if ($LASTEXITCODE -ne 0) { throw 'The player build failed.' }

$targetPath = dotnet msbuild $ui @properties -getProperty:TargetPath
if ($LASTEXITCODE -ne 0) { throw 'Could not resolve the player executable.' }
$exe = [IO.Path]::ChangeExtension($targetPath, '.exe')
# A second player instance would redirect activation to the user's running app.
if (Get-Process -Name 'Koukei' -ErrorAction SilentlyContinue) { throw 'Another Koukei process is running.' }
$folder = [IO.Directory]::CreateDirectory((Join-Path $root 'artifacts/startup' ([Guid]::NewGuid().ToString('N')))).FullName
$log = Join-Path $folder 'startup.log'
$errors = 'Player startup failed|Unhandled XAML|Native playback runtime validation failed|Player shutdown failed'
$process = Start-Process -FilePath $exe -WorkingDirectory (Split-Path $exe) -WindowStyle Hidden -PassThru -Environment @{
    KOUKEI_PLAYER_DATA_HOME = $folder
    KOUKEI_UI_STARTUP_DIAGNOSTICS = $log
}
$closeRequested = $false
try {
    $timeout = [Diagnostics.Stopwatch]::StartNew()
    $ready = $false
    do {
        Start-Sleep -Milliseconds 250
        $process.Refresh()
        if ($process.HasExited) { throw "Koukei exited with code $($process.ExitCode). Startup log: $log" }
        if (Test-Path -LiteralPath $log) {
            $messages = Get-Content -LiteralPath $log -Raw
            if ($messages -match $errors) { throw "Koukei failed during startup. See $log" }
            $ready = $process.MainWindowHandle -ne [IntPtr]::Zero -and $messages -like '*Native playback runtime ready.*'
        }
    } until ($ready -or $timeout.Elapsed.TotalSeconds -ge 15)
    if (!$ready) { throw "Timed out waiting for the window and native runtime. See $log" }
} finally {
    if (!$process.HasExited) {
        $closeRequested = $process.CloseMainWindow()
        if (!$process.WaitForExit(10000)) {
            Stop-Process -InputObject $process
            throw "Koukei timed out during shutdown. See $log"
        }
    }
}
if (!$closeRequested -or $process.ExitCode -ne 0 -or (Select-String -LiteralPath $log -Pattern $errors -Quiet)) {
    throw "Koukei did not shut down cleanly (exit $($process.ExitCode)). See $log"
}
Write-Output "Koukei opened, loaded the native runtime and closed cleanly. See $log"
