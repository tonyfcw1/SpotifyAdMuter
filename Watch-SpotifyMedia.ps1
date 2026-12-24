# Run with Windows PowerShell 5.1. Ctrl+C to stop. No audio controls are used.
param([switch]$Once)
$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSEdition -ne 'Desktop') {
    throw 'Run with powershell.exe -NoProfile -File .\Watch-SpotifyMedia.ps1'
}
Add-Type -AssemblyName System.Runtime.WindowsRuntime
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
$scope = [System.Windows.Automation.TreeScope]::Descendants
$barName = [System.Windows.Automation.PropertyCondition]::new(
    [System.Windows.Automation.AutomationElement]::NameProperty, 'Now playing bar')
function Get-PlaybackBar([IntPtr]$Handle) {
    try {
        $root = [System.Windows.Automation.AutomationElement]::FromHandle($Handle)
        $bar = $root.FindFirst($scope, $barName)
        if (!$bar) { return 'Now playing bar unavailable' }
        $elements = $bar.FindAll($scope, [System.Windows.Automation.Condition]::TrueCondition)
        $labels = foreach ($element in $elements) {
            $item = $element.Current
            if ($item.Name -match '^(Previous|Next|Pause|Play)$') {
                "$($item.Name)=$($item.IsEnabled)"
            } elseif ($item.Name -match '^Now playing:|advertisement|sponsored' -or
                ($item.ControlType -eq [System.Windows.Automation.ControlType]::Text -and
                $item.Name -and $item.Name -notmatch '^[0-9: -]+$')) {
                $item.Name
            }
        }
        ($labels | Select-Object -Unique) -join ', '
    } catch { "UIA unavailable: $($_.Exception.Message)" }
}
$managerType = [Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager,Windows.Media.Control,ContentType=WindowsRuntime]
$propertiesType = [Windows.Media.Control.GlobalSystemMediaTransportControlsSessionMediaProperties,Windows.Media.Control,ContentType=WindowsRuntime]
$asTask = [System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object {
    $_.Name -eq 'AsTask' -and $_.IsGenericMethod -and
    $_.GetParameters().Count -eq 1 -and $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation`1'
} | Select-Object -First 1
function Wait-MediaResult($Operation, [type]$ResultType) {
    $task = $asTask.MakeGenericMethod($ResultType).Invoke($null, @($Operation))
    if (!$task.Wait(5000)) { throw 'Media request timed out' }
    $task.GetAwaiter().GetResult()
}
$manager = Wait-MediaResult ($managerType::RequestAsync()) $managerType
$last = $null
do {
    try {
        $windows = @(Get-Process -Name Spotify -ErrorAction SilentlyContinue |
            Where-Object { $_.MainWindowHandle -ne 0 } |
            ForEach-Object { "$($_.Id) [$($_.MainWindowTitle)] UIA=[$(Get-PlaybackBar $_.MainWindowHandle)]" })
        $sessions = @($manager.GetSessions() | Where-Object { $_.SourceAppUserModelId -match 'Spotify' })
        $rows = foreach ($session in $sessions) {
            $media = Wait-MediaResult ($session.TryGetMediaPropertiesAsync()) $propertiesType
            $info = $session.GetPlaybackInfo()
            $status = $info.PlaybackStatus
            $controls = $info.Controls
            $timeline = $session.GetTimelineProperties()
            $seconds = [math]::Round(($timeline.EndTime - $timeline.StartTime).TotalSeconds, 1)
            "source=$($session.SourceAppUserModelId) status=$status title=[$($media.Title)] artist=[$($media.Artist)] album=[$($media.AlbumTitle)] duration=${seconds}s next=$($controls.IsNextEnabled) prev=$($controls.IsPreviousEnabled) seek=$($controls.IsPlaybackPositionEnabled)"
        }
        if (!$rows) { $rows = 'No Spotify media session' }
        $line = "window=$($windows -join ', ') | $($rows -join ' | ')"
    } catch {
        if ($Once) { throw }
        $line = "Read error: $($_.Exception.Message)"
    }
    if ($line -ne $last) {
        "$(Get-Date -Format 'HH:mm:ss.fff') $line"
        $last = $line
    }
    if (!$Once) { Start-Sleep -Seconds 2 }
} until ($Once)
