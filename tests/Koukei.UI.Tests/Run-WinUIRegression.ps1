# Recovery calls the playback coordinator directly. Sleep waits for actual Windows
# sleep after "SLEEP READY" in winui.log. The launcher never changes system power.
[CmdletBinding(DefaultParameterSetName='Run')]
param(
    [ValidateSet('Light','Dark','Default')][string]$Theme = 'Light',
    [ValidateSet('All','Network','Queues','Video','Music','Recovery','Sleep','Preview','States','Foreground','ForegroundVideo','LoopKeys','MusicKeys','MusicSwitch','MediaControls','ShellControls','MediaKeys','ShellMessages','MiniAudio','DesktopLyrics','Subtitles','Shortcuts','VideoPreferences','VideoAdvanced','Settings','Hdr','HdrRecovery','HdrSleep','HdrMiniRecovery','HdrDisplays','HdrHotplug')][string]$Part = 'All',
    [ValidateSet('Off','Watch','Hide')][string]$FrameTrace = 'Off',
    [ValidateRange(1,5)][int]$HdrBursts = 1,
    [ValidateSet('Auto','Off','Verify')][string]$GpuBoost = 'Auto',
    [switch]$HotplugPointer,
    [switch]$SubtitlePointer,
    [ValidateSet('Start','CustomLyrics','Home','HomeCustom')][string]$MusicKeysFrom = 'Start',
    [switch]$MusicSwitchBurst,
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
if ($HdrBursts -gt 1 -and ($Part -ne 'Hdr' -or !(Test-Path -LiteralPath "$env:KOUKEI_HDR_STRESS" -PathType Leaf))) {
    throw 'Repeated HDR transitions require -Part Hdr and a KOUKEI_HDR_STRESS file.'
}
if ($GpuBoost -ne 'Auto' -and ($Part -ne 'Hdr' -or !(Test-Path -LiteralPath "$env:KOUKEI_HDR_STRESS" -PathType Leaf))) {
    throw 'GPU boost comparisons require -Part Hdr and a KOUKEI_HDR_STRESS file.'
}
if (Get-Process -Name 'Koukei' -ErrorAction SilentlyContinue) { throw 'Another Koukei process is running.' }
$exe = $executables[0]
$video = Join-Path $root 'tests/Koukei.Application.Tests/Fixtures/black-intro.mp4'
$folder = (New-Item -ItemType Directory -Path (Join-Path $output ('winui-' + $Theme + '-' + [Guid]::NewGuid().ToString('N')))).FullName
$log = Join-Path $folder 'winui.log'
Set-Content -LiteralPath (Join-Path $folder 'app-theme.txt') -Value $Theme
Write-Output "WinUI log $log"
# The opt-in foreground test needs a real window on a separate process and UI thread.
# Only hand focus back while our own helper is foreground. Never send desktop input.
$peer = $null
$returnFocus = $null
if ($Part -in 'Foreground','ForegroundVideo') {
    Add-Type -AssemblyName System.Windows.Forms
    Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public static class ForegroundPeer {
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hwnd);
}
"@
    $peer = [System.Windows.Forms.Form]::new()
    $peer.Text = "Koukei - foreground test"
    $peer.StartPosition = 'Manual'
    $peer.SetBounds(40, 64, 350, 120)
    $label = [System.Windows.Forms.Label]::new()
    $label.Dock = 'Fill'
    $label.TextAlign = 'MiddleCenter'
    $label.Text = 'Koukei · 正在验证前台切换'
    $peer.Controls.Add($label)
    $returnFocus = [Threading.EventWaitHandle]::new($false, 'AutoReset', (Split-Path $folder -Leaf))
    $peer.Show()
}
$process = $null
try {
    $style = if ($SubtitlePointer -or $peer -or ($Part -eq 'Hdr' -and $env:KOUKEI_HDR_INSPECT -eq '1') -or $Part -in 'LoopKeys','MusicKeys','MusicSwitch','MediaControls','ShellControls','MediaKeys','HdrDisplays','HdrHotplug','HdrSleep') { 'Normal' } else { 'Hidden' }
    $process = Start-Process -FilePath $exe.FullName -WorkingDirectory $exe.DirectoryName -WindowStyle $style -PassThru -Environment @{
        KOUKEI_PLAYER_DATA_HOME = $folder
        KOUKEI_UI_STARTUP_DIAGNOSTICS = $log
        KOUKEI_SMOKE_VIDEO = $video
        KOUKEI_SMOKE_SECOND_VIDEO = (Join-Path $root 'tests/Koukei.Application.Tests/Fixtures/white-intro.mp4')
        KOUKEI_TEST_PART = $Part
        KOUKEI_MUSIC_KEYS_FROM = $MusicKeysFrom
        KOUKEI_MUSIC_SWITCH_BURST = $MusicSwitchBurst.ToString()
        KOUKEI_FRAME_TRACE = $FrameTrace
        KOUKEI_HDR_BURSTS = $HdrBursts.ToString()
        KOUKEI_TEST_GPU_BOOST = $GpuBoost
        KOUKEI_SUBTITLE_POINTER = $SubtitlePointer.ToString()
        KOUKEI_HOTPLUG_POINTER = $HotplugPointer.ToString()
        KOUKEI_QA_ENGLISH = $English.ToString()
        KOUKEI_TEST_PEER = if ($peer) { "$($peer.Handle)" } else { '' }
    }
    $timeout = if ($Part -in 'MusicKeys','MusicSwitch','MediaControls','ShellControls','MediaKeys','HdrHotplug') { 720000 } elseif ($Part -in 'LoopKeys','HdrSleep') { 420000 } elseif ($peer -or $Part -in 'Sleep','Network') { 240000 } else { 120000 }
    if ($SubtitlePointer) { $timeout += 300000 }
    if ($GpuBoost -eq 'Verify') { $timeout += 30000 }
    if ($peer) {
        $deadline = [datetime]::UtcNow.AddMilliseconds($timeout)
        $initial = $true
        while (!$process.WaitForExit(10)) {
            if ([datetime]::UtcNow -ge $deadline) { throw 'Foreground test timed out.' }
            [System.Windows.Forms.Application]::DoEvents()
            if ($peer.IsDisposed) { throw 'Foreground peer was closed.' }
            if ($initial) { $process.Refresh() }
            if ($initial -and $process.MainWindowHandle -ne 0 -and [ForegroundPeer]::GetForegroundWindow() -eq $process.MainWindowHandle) { $initial = $false }
            if (($initial -or $returnFocus.WaitOne(0)) -and [ForegroundPeer]::GetForegroundWindow() -eq $peer.Handle) {
                $process.Refresh()
                if ($process.MainWindowHandle -ne 0) {
                    $initial = $false
                    [void][ForegroundPeer]::SetForegroundWindow($process.MainWindowHandle)
                }
            }
        }
    } elseif (!$process.WaitForExit($timeout)) {
        throw 'Isolated test timed out.'
    }
    if ($process.ExitCode -ne 0) { throw "Test exited with code $($process.ExitCode)" }
    $messages = Get-Content -LiteralPath $log -Raw
    if ($messages -notmatch "WINUI PASS $Part" -or $messages -match 'WINUI ERROR|Unhandled XAML|Player shutdown failed|Native playback runtime validation failed') {
        throw "UI checks failed. See $log"
    }
} finally {
    if (Test-Path $log) { Get-Content -LiteralPath $log -Tail 25 }
    if ($peer) { $peer.Dispose(); $returnFocus.Dispose() }
    if ($process -and !$process.HasExited) {
        $process.CloseMainWindow() | Out-Null
        if (!$process.WaitForExit(7000)) { Stop-Process -InputObject $process }
    }
}
