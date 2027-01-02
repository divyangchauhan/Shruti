[CmdletBinding()]
param(
    [Parameter(Mandatory, Position = 0)]
    [ValidateSet(
        'launch',
        'restart',
        'doctor',
        'snapshot',
        'screenshot',
        'invoke',
        'toggle',
        'select',
        'select-item',
        'fill',
        'scroll',
        'hover',
        'resize',
        'settings',
        'transcribe-smoke',
        'cleanup'
    )]
    [string]$Command,

    [string]$RunId,
    [ValidateSet('Release', 'Debug')]
    [string]$Configuration = 'Release',
    [switch]$SkipOnboarding,
    [string]$SeedSettingsPath,
    [ValidateSet('Main', 'Floating')]
    [string]$Window = 'Main',
    [string]$AutomationId,
    [string]$Name,
    [string]$ControlType,
    [ValidateSet('Flip', 'On', 'Off')]
    [string]$State = 'Flip',
    [string]$ItemName,
    [string]$Value,
    [double]$Percent = 50,
    [int]$Width = 1080,
    [int]$Height = 720,
    [string]$OutputPath,
    [switch]$IncludeOffscreen,
    [ValidateSet('Cpu', 'Gpu', 'Npu')]
    [string]$Backend = 'Cpu',
    [string]$ModelId,
    [switch]$Silence,
    [switch]$Stream,
    [switch]$KeepDataDir,
    [int]$TimeoutSeconds = 20
)

$ErrorActionPreference = 'Stop'

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..\..\..')).Path
$scratchRoot = Join-Path $env:TEMP 'shruti-verify'
$evidenceBase = Join-Path $repoRoot 'artifacts\verify-shruti'

function Initialize-UiAutomation {
    Add-Type -AssemblyName System.Drawing
    Add-Type -AssemblyName UIAutomationClient
    Add-Type -AssemblyName UIAutomationTypes

    if (-not ('ShrutiVerifyNative' -as [type])) {
        Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class ShrutiVerifyNative {
    [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr value);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr hWnd, IntPtr hdcBlt, uint nFlags);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern void mouse_event(uint dwFlags, int dx, int dy, uint dwData, UIntPtr dwExtraInfo);
    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left, Top, Right, Bottom; }
}
'@
    }

    [ShrutiVerifyNative]::SetProcessDpiAwarenessContext([IntPtr](-4)) | Out-Null
}

function Get-SessionPath {
    param([Parameter(Mandatory)][string]$Id)
    return Join-Path (Join-Path $scratchRoot $Id) 'session.json'
}

function Read-Session {
    param([Parameter(Mandatory)][string]$Id)
    if ([string]::IsNullOrWhiteSpace($Id)) {
        throw 'Specify -RunId <run-id>.'
    }
    $path = Get-SessionPath -Id $Id
    if (-not (Test-Path -LiteralPath $path)) {
        throw "No active verification session found for RunId '$Id' at $path."
    }
    return (Get-Content -LiteralPath $path -Raw | ConvertFrom-Json)
}

function Get-OwnedProcess {
    param([Parameter(Mandatory)]$Session)
    $proc = Get-Process -Id ([int]$Session.pid) -ErrorAction SilentlyContinue
    if (-not $proc) {
        return $null
    }
    if ($proc.ProcessName -ne 'Shruti.App.WinUI') {
        return $null
    }
    $procPath = $null
    try {
        $procPath = $proc.MainModule.FileName
    }
    catch {
        $procPath = $null
    }
    if ($procPath -and ($procPath -ne $Session.exePath)) {
        return $null
    }
    if ($Session.startTimeUtc) {
        $expectedStart = [DateTime]::Parse($Session.startTimeUtc).ToUniversalTime()
        $actualStart = $proc.StartTime.ToUniversalTime()
        if ([Math]::Abs(($actualStart - $expectedStart).TotalSeconds) -gt 5) {
            return $null
        }
    }
    return $proc
}

function Get-OwnedWindows {
    param([Parameter(Mandatory)][int]$ProcessId)
    $cond = [Windows.Automation.PropertyCondition]::new(
        [Windows.Automation.AutomationElement]::ProcessIdProperty,
        $ProcessId
    )
    $found = [Windows.Automation.AutomationElement]::RootElement.FindAll(
        [Windows.Automation.TreeScope]::Children,
        $cond
    )
    $list = New-Object System.Collections.ArrayList
    for ($i = 0; $i -lt $found.Count; $i++) {
        $win = $found.Item($i)
        try {
            $rect = $win.Current.BoundingRectangle
            if ($rect.IsEmpty -or $rect.Width -le 0 -or $rect.Height -le 0) {
                continue
            }
            [void]$list.Add($win)
        }
        catch {
            continue
        }
    }
    return ,($list.ToArray())
}

function Select-TargetWindow {
    param(
        [Parameter(Mandatory)][int]$ProcessId,
        [ValidateSet('Main', 'Floating')]
        [string]$WindowKind = 'Main'
    )
    $windows = Get-OwnedWindows -ProcessId $ProcessId
    if ($windows.Count -eq 0) {
        throw "No visible UIA windows found for owned PID $ProcessId."
    }
    if ($WindowKind -eq 'Main') {
        $main = @($windows | Where-Object { $_.Current.BoundingRectangle.Width -ge 400 } |
            Sort-Object { $_.Current.BoundingRectangle.Width * $_.Current.BoundingRectangle.Height } -Descending)
        if ($main.Count -eq 0) {
            throw "Main window not visible for owned PID $ProcessId (found $($windows.Count) smaller window(s))."
        }
        return $main[0]
    }
    else {
        $floating = @($windows | Where-Object { $_.Current.BoundingRectangle.Width -lt 400 } |
            Sort-Object { $_.Current.BoundingRectangle.Width * $_.Current.BoundingRectangle.Height })
        if ($floating.Count -eq 0) {
            throw "Floating dictation bar window is not currently visible for owned PID $ProcessId."
        }
        return $floating[0]
    }
}

function Find-UiElement {
    param(
        [Parameter(Mandatory)]$Root,
        [string]$TargetAutomationId,
        [string]$TargetName,
        [string]$TargetControlType
    )
    $conditions = New-Object System.Collections.Generic.List[Windows.Automation.Condition]
    if (-not [string]::IsNullOrWhiteSpace($TargetAutomationId)) {
        $conditions.Add([Windows.Automation.PropertyCondition]::new(
            [Windows.Automation.AutomationElement]::AutomationIdProperty,
            $TargetAutomationId
        ))
    }
    if (-not [string]::IsNullOrWhiteSpace($TargetName)) {
        $conditions.Add([Windows.Automation.PropertyCondition]::new(
            [Windows.Automation.AutomationElement]::NameProperty,
            $TargetName
        ))
    }
    if (-not [string]::IsNullOrWhiteSpace($TargetControlType)) {
        $ctProp = [Windows.Automation.ControlType]::$TargetControlType
        if (-not $ctProp) {
            throw "Unknown ControlType '$TargetControlType'."
        }
        $conditions.Add([Windows.Automation.PropertyCondition]::new(
            [Windows.Automation.AutomationElement]::ControlTypeProperty,
            $ctProp
        ))
    }
    if ($conditions.Count -eq 0) {
        throw 'Specify -AutomationId and/or -Name.'
    }
    $condition = if ($conditions.Count -eq 1) {
        $conditions[0]
    }
    else {
        [Windows.Automation.AndCondition]::new($conditions.ToArray())
    }

    $found = $Root.FindAll([Windows.Automation.TreeScope]::Descendants, $condition)
    if ($found.Count -eq 0 -and -not [string]::IsNullOrWhiteSpace($TargetName) -and [string]::IsNullOrWhiteSpace($TargetAutomationId) -and $TargetControlType -eq 'Button') {
        $textCond = [Windows.Automation.AndCondition]::new(@(
            [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::Text),
            [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty, $TargetName)
        ))
        $textMatches = $Root.FindAll([Windows.Automation.TreeScope]::Descendants, $textCond)
        $walker = [Windows.Automation.TreeWalker]::ControlViewWalker
        $fallbackBtn = $null
        for ($i = 0; $i -lt $textMatches.Count; $i++) {
            $node = $walker.GetParent($textMatches.Item($i))
            while ($node -and $node -ne $Root) {
                if ($node.Current.ControlType -eq [Windows.Automation.ControlType]::Button) {
                    if ($null -eq $fallbackBtn) { $fallbackBtn = $node }
                    if (-not $node.Current.IsOffscreen) {
                        return $node
                    }
                    break
                }
                $node = $walker.GetParent($node)
            }
        }
        if ($fallbackBtn) {
            return $fallbackBtn
        }
    }
    if ($found.Count -eq 0) {
        throw "UI element not found (AutomationId='$TargetAutomationId', Name='$TargetName', ControlType='$TargetControlType')."
    }
    $fallback = $null
    for ($i = 0; $i -lt $found.Count; $i++) {
        $candidate = $found.Item($i)
        if ($null -eq $fallback) { $fallback = $candidate }
        if (-not $candidate.Current.IsOffscreen) {
            return $candidate
        }
    }
    return $fallback
}

function Get-ElementStateSummary {
    param($Element)
    $c = $Element.Current
    $state = ''
    $toggleObj = $null
    if ($Element.TryGetCurrentPattern([Windows.Automation.TogglePattern]::Pattern, [ref]$toggleObj)) {
        $state = "Toggle=$($toggleObj.Current.ToggleState)"
    }
    else {
        $valObj = $null
        if ($Element.TryGetCurrentPattern([Windows.Automation.ValuePattern]::Pattern, [ref]$valObj)) {
            $state = "Value=$($valObj.Current.Value)"
        }
        else {
            $selObj = $null
            if ($Element.TryGetCurrentPattern([Windows.Automation.SelectionPattern]::Pattern, [ref]$selObj)) {
                $selected = @($selObj.Current.GetSelection() | ForEach-Object { $_.Current.Name })
                if ($selected.Count -gt 0) {
                    $state = "Selected=$($selected -join ',')"
                }
            }
            else {
                $selItemObj = $null
                if ($Element.TryGetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern, [ref]$selItemObj)) {
                    $state = "IsSelected=$($selItemObj.Current.IsSelected)"
                }
            }
        }
    }
    return [pscustomobject]@{
        ControlType  = $c.ControlType.ProgrammaticName -replace '^ControlType\.', ''
        AutomationId = $c.AutomationId
        Name         = $c.Name
        State        = $state
        IsEnabled    = $c.IsEnabled
        IsOffscreen  = $c.IsOffscreen
        Bounds       = "{0:N0},{1:N0},{2:N0}x{3:N0}" -f $c.BoundingRectangle.X, $c.BoundingRectangle.Y, $c.BoundingRectangle.Width, $c.BoundingRectangle.Height
    }
}

function Ensure-ParentDirectory {
    param([Parameter(Mandatory)][string]$FilePath)
    $parent = Split-Path -Parent $FilePath
    if (-not [string]::IsNullOrWhiteSpace($parent)) {
        New-Item -ItemType Directory -Force -Path $parent | Out-Null
    }
}

function Start-IsolatedShrutiProcess {
    param(
        [Parameter(Mandatory)][string]$ExePath,
        [Parameter(Mandatory)][string]$DataDir,
        [Parameter(Mandatory)][string]$InstanceId,
        [Parameter(Mandatory)][string]$RunScratchDir,
        [Parameter(Mandatory)][bool]$ExpectMainShell,
        [Parameter(Mandatory)][int]$WaitTimeoutSeconds
    )
    $stdoutLog = Join-Path $RunScratchDir 'app-stdout.log'
    $stderrLog = Join-Path $RunScratchDir 'app-stderr.log'
    $prevDataDir = $env:SHRUTI_DATA_DIR
    $prevInstanceId = $env:SHRUTI_INSTANCE_ID
    try {
        $env:SHRUTI_DATA_DIR = $DataDir
        $env:SHRUTI_INSTANCE_ID = $InstanceId
        $proc = Start-Process -FilePath $ExePath `
            -WorkingDirectory (Split-Path -Parent $ExePath) `
            -RedirectStandardOutput $stdoutLog `
            -RedirectStandardError $stderrLog `
            -PassThru
    }
    finally {
        if ($null -eq $prevDataDir) { Remove-Item Env:SHRUTI_DATA_DIR -ErrorAction SilentlyContinue }
        else { $env:SHRUTI_DATA_DIR = $prevDataDir }
        if ($null -eq $prevInstanceId) { Remove-Item Env:SHRUTI_INSTANCE_ID -ErrorAction SilentlyContinue }
        else { $env:SHRUTI_INSTANCE_ID = $prevInstanceId }
    }

    if (-not $proc) {
        throw "Failed to start $ExePath."
    }

    $deadline = [DateTime]::UtcNow.AddSeconds($WaitTimeoutSeconds)
    $readyWindow = $null
    $onboardingVisible = $false
    try {
        while ([DateTime]::UtcNow -lt $deadline) {
            if ($proc.HasExited) {
                throw "Shruti exited early during startup (ExitCode=$($proc.ExitCode)). Check $stderrLog."
            }
            $wins = Get-OwnedWindows -ProcessId $proc.Id
            $mainWin = @($wins | Where-Object { $_.Current.BoundingRectangle.Width -ge 400 } | Select-Object -First 1)
            if ($mainWin.Count -gt 0) {
                $candidate = $mainWin[0]
                $getStarted = $candidate.FindFirst(
                    [Windows.Automation.TreeScope]::Descendants,
                    [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::AutomationIdProperty, 'SetupWelcomeAction')
                )
                $historyNav = $candidate.FindFirst(
                    [Windows.Automation.TreeScope]::Descendants,
                    [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::AutomationIdProperty, 'HistoryNavButton')
                )
                if ($getStarted -and -not $getStarted.Current.IsOffscreen) {
                    $readyWindow = $candidate
                    $onboardingVisible = $true
                    break
                }
                if ($ExpectMainShell -and $historyNav -and -not $historyNav.Current.IsOffscreen) {
                    $readyWindow = $candidate
                    $onboardingVisible = $false
                    break
                }
            }
            Start-Sleep -Milliseconds 300
        }

        if (-not $readyWindow) {
            throw "Timed out after ${WaitTimeoutSeconds}s waiting for Shruti main window to become ready."
        }
    }
    catch {
        if (-not $proc.HasExited) {
            Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue
        }
        throw
    }

    return [pscustomobject]@{
        Process           = $proc
        OnboardingVisible = $onboardingVisible
        StdoutLog         = $stdoutLog
        StderrLog         = $stderrLog
    }
}

switch ($Command) {
    'launch' {
        Initialize-UiAutomation

        if ([string]::IsNullOrWhiteSpace($RunId)) {
            $RunId = "run-$([DateTime]::UtcNow.ToString('yyyyMMdd-HHmmss'))-$([guid]::NewGuid().ToString('N').Substring(0, 6))"
        }
        if ($RunId -notmatch '^[A-Za-z0-9._-]+$') {
            throw "RunId '$RunId' must contain only letters, digits, dots, underscores, or hyphens."
        }

        $exePath = Join-Path $repoRoot "src\Shruti.App.WinUI\bin\x64\$Configuration\net8.0-windows10.0.19041.0\Shruti.App.WinUI.exe"
        if (-not (Test-Path -LiteralPath $exePath)) {
            throw "Shruti binary not found at $exePath. Build first with: dotnet build src\Shruti.App.WinUI\Shruti.App.WinUI.csproj --configuration $Configuration -p:Platform=x64"
        }

        $runScratchDir = Join-Path $scratchRoot $RunId
        $sessionPath = Get-SessionPath -Id $RunId
        if (Test-Path -LiteralPath $sessionPath) {
            $existing = Read-Session -Id $RunId
            $existingProc = Get-OwnedProcess -Session $existing
            if ($existingProc) {
                throw "Verification run '$RunId' is already running (PID $($existingProc.Id)). Clean it up first or use a new -RunId."
            }
        }

        $dataDir = Join-Path $runScratchDir 'data'
        $evidenceDir = Join-Path $evidenceBase $RunId
        New-Item -ItemType Directory -Force -Path $dataDir | Out-Null
        New-Item -ItemType Directory -Force -Path $evidenceDir | Out-Null

        if (-not [string]::IsNullOrWhiteSpace($SeedSettingsPath)) {
            $settingsDir = Join-Path $dataDir 'Settings'
            New-Item -ItemType Directory -Force -Path $settingsDir | Out-Null
            Copy-Item -LiteralPath $SeedSettingsPath -Destination (Join-Path $settingsDir 'settings.json') -Force
        }
        elseif ($SkipOnboarding) {
            $settingsDir = Join-Path $dataDir 'Settings'
            New-Item -ItemType Directory -Force -Path $settingsDir | Out-Null
            $baselineSettings = [ordered]@{
                selectedModelId        = 'whisper-tiny-en'
                insertionMode          = 0
                themePreference        = 0
                audioRetentionPolicy   = 0
                backendPreference      = 0
                hasCompletedOnboarding = $true
                dictateOnTrayLeftClick = $false
                showFloatingBar        = $true
                triggerConfiguration   = [ordered]@{
                    enableGlobalHotkey           = $false
                    enablePushToTalk             = $true
                    enableFloatingButton         = $true
                    enableTrayMenu               = $true
                    hotkeyGesture                = 'Ctrl+Win+Space'
                    pushToTalkKey                = 'Ctrl+Win+Space'
                    enableFloatingWindowShortcut = $false
                    floatingWindowShortcut       = $null
                }
            }
            $baselineSettings | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $settingsDir 'settings.json') -Encoding UTF8
        }

        $instanceId = "verify-$RunId"
        $expectMainShell = [bool]($SkipOnboarding -or (-not [string]::IsNullOrWhiteSpace($SeedSettingsPath)))
        $started = Start-IsolatedShrutiProcess -ExePath $exePath -DataDir $dataDir -InstanceId $instanceId `
            -RunScratchDir $runScratchDir -ExpectMainShell $expectMainShell -WaitTimeoutSeconds $TimeoutSeconds

        $gitHead = ''
        try {
            $gitHead = (& git -C $repoRoot rev-parse --short HEAD 2>$null).Trim()
        }
        catch {
            $gitHead = ''
        }

        $binDir = Split-Path -Parent $exePath
        $session = [ordered]@{
            runId             = $RunId
            pid               = $started.Process.Id
            startTimeUtc      = $started.Process.StartTime.ToUniversalTime().ToString('O')
            exePath           = $exePath
            exeLastWriteUtc   = (Get-Item -LiteralPath $exePath).LastWriteTimeUtc.ToString('O')
            configuration     = $Configuration
            gitCommit         = $gitHead
            dataDir           = $dataDir
            instanceId        = $instanceId
            evidenceDir       = $evidenceDir
            stdoutLog         = $started.StdoutLog
            stderrLog         = $started.StderrLog
            whisperRuntime    = (Test-Path -LiteralPath (Join-Path $binDir 'shruti_whisper.dll'))
            openVinoRuntime   = (Test-Path -LiteralPath (Join-Path $binDir 'openvino_genai_c.dll'))
            onboardingVisible = $started.OnboardingVisible
            launchedAtUtc     = [DateTime]::UtcNow.ToString('O')
        }
        $session | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $sessionPath -Encoding UTF8
        $session | ConvertTo-Json -Depth 4
    }

    'restart' {
        Initialize-UiAutomation
        $session = Read-Session -Id $RunId
        $proc = Get-OwnedProcess -Session $session
        if ($proc) {
            Stop-Process -Id $proc.Id -Force
            $proc.WaitForExit(5000) | Out-Null
            Start-Sleep -Milliseconds 300
        }

        $settingsPath = Join-Path $session.dataDir 'Settings\settings.json'
        $expectMainShell = $false
        if (Test-Path -LiteralPath $settingsPath) {
            try {
                $parsed = Get-Content -LiteralPath $settingsPath -Raw | ConvertFrom-Json
                $expectMainShell = [bool]$parsed.hasCompletedOnboarding
            }
            catch {
                $expectMainShell = $false
            }
        }

        $runScratchDir = Join-Path $scratchRoot $RunId
        $started = Start-IsolatedShrutiProcess -ExePath $session.exePath -DataDir $session.dataDir -InstanceId $session.instanceId `
            -RunScratchDir $runScratchDir -ExpectMainShell $expectMainShell -WaitTimeoutSeconds $TimeoutSeconds

        $updated = [ordered]@{
            runId             = $session.runId
            pid               = $started.Process.Id
            startTimeUtc      = $started.Process.StartTime.ToUniversalTime().ToString('O')
            exePath           = $session.exePath
            exeLastWriteUtc   = $session.exeLastWriteUtc
            configuration     = $session.configuration
            gitCommit         = $session.gitCommit
            dataDir           = $session.dataDir
            instanceId        = $session.instanceId
            evidenceDir       = $session.evidenceDir
            stdoutLog         = $started.StdoutLog
            stderrLog         = $started.StderrLog
            whisperRuntime    = $session.whisperRuntime
            openVinoRuntime   = $session.openVinoRuntime
            onboardingVisible = $started.OnboardingVisible
            launchedAtUtc     = [DateTime]::UtcNow.ToString('O')
        }
        $updated | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Get-SessionPath -Id $RunId) -Encoding UTF8
        $updated | ConvertTo-Json -Depth 4
    }

    'doctor' {
        Initialize-UiAutomation
        $session = Read-Session -Id $RunId
        $proc = Get-OwnedProcess -Session $session
        $issues = New-Object System.Collections.Generic.List[string]
        $warnings = New-Object System.Collections.Generic.List[string]

        if (-not $proc) {
            $issues.Add("Owned Shruti process PID $($session.pid) is not running or no longer matches recorded binary/start time.")
        }

        $mainWindowRect = $null
        $floatingCount = 0
        $descendantCount = 0
        if ($proc) {
            $wins = Get-OwnedWindows -ProcessId $proc.Id
            $mainWin = @($wins | Where-Object { $_.Current.BoundingRectangle.Width -ge 400 } | Select-Object -First 1)
            $floatWins = @($wins | Where-Object { $_.Current.BoundingRectangle.Width -lt 400 })
            if ($mainWin.Count -eq 0) {
                $issues.Add("Main window is not visible for owned PID $($proc.Id) (may be hidden to tray).")
            }
            else {
                $r = $mainWin[0].Current.BoundingRectangle
                $mainWindowRect = "{0:N0},{1:N0},{2:N0}x{3:N0}" -f $r.X, $r.Y, $r.Width, $r.Height
                $descendantCount = $mainWin[0].FindAll([Windows.Automation.TreeScope]::Descendants, [Windows.Automation.Condition]::TrueCondition).Count
                if ($descendantCount -lt 5) {
                    $issues.Add("Main window UIA tree has unexpectedly few elements ($descendantCount).")
                }
            }
            $floatingCount = $floatWins.Count
        }

        if (-not (Test-Path -LiteralPath $session.dataDir)) {
            $issues.Add("Isolated data directory is missing: $($session.dataDir)")
        }

        $binDir = Split-Path -Parent $session.exePath
        $hasWhisper = Test-Path -LiteralPath (Join-Path $binDir 'shruti_whisper.dll')
        $hasOpenVino = Test-Path -LiteralPath (Join-Path $binDir 'openvino_genai_c.dll')
        if (-not $hasWhisper) {
            $warnings.Add("shruti_whisper.dll not present beside $($session.exePath); whisper.cpp transcription will be unavailable in this configuration.")
        }
        if (-not $hasOpenVino) {
            $warnings.Add("openvino_genai_c.dll not present beside $($session.exePath); OpenVINO transcription will be unavailable in this configuration.")
        }

        $otherShruti = @(Get-Process -Name 'Shruti.App.WinUI' -ErrorAction SilentlyContinue | Where-Object { $_.Id -ne [int]$session.pid })
        if ($otherShruti.Count -gt 0) {
            $otherIds = ($otherShruti | ForEach-Object { $_.Id }) -join ', '
            $warnings.Add("Another Shruti.App.WinUI instance is running (PID $otherIds). State is isolated via SHRUTI_DATA_DIR and SHRUTI_INSTANCE_ID, but avoid pressing global push-to-talk shortcuts that both instances listen for.")
        }

        $settingsPath = Join-Path $session.dataDir 'Settings\settings.json'
        $settingsExists = Test-Path -LiteralPath $settingsPath

        $report = [ordered]@{
            healthy          = ($issues.Count -eq 0)
            runId            = $session.runId
            pid              = $session.pid
            exePath          = $session.exePath
            configuration    = $session.configuration
            gitCommit        = $session.gitCommit
            instanceId       = $session.instanceId
            dataDir          = $session.dataDir
            evidenceDir      = $session.evidenceDir
            settingsFile     = $settingsExists
            mainWindowBounds = $mainWindowRect
            uiaDescendants   = $descendantCount
            floatingVisible  = ($floatingCount -gt 0)
            floatingCount    = $floatingCount
            whisperRuntime   = $hasWhisper
            openVinoRuntime  = $hasOpenVino
            issues           = @($issues)
            warnings         = @($warnings)
        }
        $report | ConvertTo-Json -Depth 4
        if ($issues.Count -gt 0) {
            exit 1
        }
    }

    'snapshot' {
        Initialize-UiAutomation
        $session = Read-Session -Id $RunId
        $proc = Get-OwnedProcess -Session $session
        if (-not $proc) { throw "Owned Shruti process PID $($session.pid) is not running." }
        $root = Select-TargetWindow -ProcessId $proc.Id -WindowKind $Window
        $all = $root.FindAll([Windows.Automation.TreeScope]::Descendants, [Windows.Automation.Condition]::TrueCondition)

        $lines = New-Object System.Collections.Generic.List[string]
        $lines.Add("# Shruti UIA Snapshot | RunId=$($session.runId) | PID=$($proc.Id) | Window=$Window | Title=$($root.Current.Name)")
        for ($i = 0; $i -lt $all.Count; $i++) {
            $el = $all.Item($i)
            try {
                $summary = Get-ElementStateSummary -Element $el
                if (-not $IncludeOffscreen -and $summary.IsOffscreen) {
                    continue
                }
                if ([string]::IsNullOrWhiteSpace($summary.AutomationId) -and [string]::IsNullOrWhiteSpace($summary.Name)) {
                    continue
                }
                $lines.Add(("{0} | id={1} | name={2} | {3} | enabled={4} | bounds={5}" -f `
                    $summary.ControlType, $summary.AutomationId, $summary.Name, $summary.State, $summary.IsEnabled, $summary.Bounds))
            }
            catch {
                continue
            }
        }

        if (-not [string]::IsNullOrWhiteSpace($OutputPath)) {
            Ensure-ParentDirectory -FilePath $OutputPath
            $lines | Set-Content -LiteralPath $OutputPath -Encoding UTF8
            Write-Output "Saved snapshot ($($lines.Count - 1) elements) to $OutputPath"
        }
        else {
            $lines | Write-Output
        }
    }

    'screenshot' {
        Initialize-UiAutomation
        if ([string]::IsNullOrWhiteSpace($OutputPath)) {
            throw 'Specify -OutputPath <file.png> for screenshot.'
        }
        $session = Read-Session -Id $RunId
        $proc = Get-OwnedProcess -Session $session
        if (-not $proc) { throw "Owned Shruti process PID $($session.pid) is not running." }
        $root = Select-TargetWindow -ProcessId $proc.Id -WindowKind $Window
        $hwnd = [IntPtr]$root.Current.NativeWindowHandle

        [ShrutiVerifyNative]::PostMessage($hwnd, 0x02A2, [IntPtr]::Zero, [IntPtr]::Zero) | Out-Null
        Start-Sleep -Milliseconds 250

        $rect = New-Object ShrutiVerifyNative+RECT
        if (-not [ShrutiVerifyNative]::GetWindowRect($hwnd, [ref]$rect)) {
            throw "GetWindowRect failed for HWND $hwnd."
        }
        $w = $rect.Right - $rect.Left
        $h = $rect.Bottom - $rect.Top
        if ($w -le 0 -or $h -le 0) {
            throw "Invalid window bounds (${w}x${h}) for $Window window."
        }

        Ensure-ParentDirectory -FilePath $OutputPath
        $bitmap = New-Object System.Drawing.Bitmap($w, $h)
        $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
        try {
            $hdc = $graphics.GetHdc()
            try {
                if (-not [ShrutiVerifyNative]::PrintWindow($hwnd, $hdc, 2)) {
                    throw "PrintWindow failed for $Window window."
                }
            }
            finally {
                $graphics.ReleaseHdc($hdc)
            }
            $bitmap.Save($OutputPath, [System.Drawing.Imaging.ImageFormat]::Png)
        }
        finally {
            $graphics.Dispose()
            $bitmap.Dispose()
        }
        Write-Output "Saved screenshot [$($w)x$($h)] to $OutputPath"
    }

    'invoke' {
        Initialize-UiAutomation
        $session = Read-Session -Id $RunId
        $proc = Get-OwnedProcess -Session $session
        if (-not $proc) { throw "Owned Shruti process PID $($session.pid) is not running." }
        $root = Select-TargetWindow -ProcessId $proc.Id -WindowKind $Window
        $el = Find-UiElement -Root $root -TargetAutomationId $AutomationId -TargetName $Name -TargetControlType $ControlType
        $pattern = $el.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern)
        $pattern.Invoke()
        Start-Sleep -Milliseconds 400
        (Get-ElementStateSummary -Element $el) | ConvertTo-Json
    }

    'select-item' {
        Initialize-UiAutomation
        $session = Read-Session -Id $RunId
        $proc = Get-OwnedProcess -Session $session
        if (-not $proc) { throw "Owned Shruti process PID $($session.pid) is not running." }
        $root = Select-TargetWindow -ProcessId $proc.Id -WindowKind $Window
        $el = Find-UiElement -Root $root -TargetAutomationId $AutomationId -TargetName $Name -TargetControlType $ControlType
        $pattern = $el.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern)
        $pattern.Select()
        Start-Sleep -Milliseconds 400
        (Get-ElementStateSummary -Element $el) | ConvertTo-Json
    }

    'fill' {
        Initialize-UiAutomation
        if ($null -eq $Value) {
            throw 'Specify -Value <text> for fill.'
        }
        $session = Read-Session -Id $RunId
        $proc = Get-OwnedProcess -Session $session
        if (-not $proc) { throw "Owned Shruti process PID $($session.pid) is not running." }
        $root = Select-TargetWindow -ProcessId $proc.Id -WindowKind $Window
        $el = Find-UiElement -Root $root -TargetAutomationId $AutomationId -TargetName $Name -TargetControlType $ControlType
        $pattern = $el.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)
        $pattern.SetValue($Value)
        Start-Sleep -Milliseconds 300
        (Get-ElementStateSummary -Element $el) | ConvertTo-Json
    }

    'toggle' {
        Initialize-UiAutomation
        $session = Read-Session -Id $RunId
        $proc = Get-OwnedProcess -Session $session
        if (-not $proc) { throw "Owned Shruti process PID $($session.pid) is not running." }
        $root = Select-TargetWindow -ProcessId $proc.Id -WindowKind $Window
        $el = Find-UiElement -Root $root -TargetAutomationId $AutomationId -TargetName $Name -TargetControlType $ControlType
        $pattern = $el.GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern)
        $before = $pattern.Current.ToggleState.ToString()
        $needsToggle = ($State -eq 'Flip') -or ($State -ne $before)
        if ($needsToggle) {
            $pattern.Toggle()
            Start-Sleep -Milliseconds 400
        }
        $after = $pattern.Current.ToggleState.ToString()
        [ordered]@{
            automationId = $el.Current.AutomationId
            name         = $el.Current.Name
            before       = $before
            after        = $after
            toggled      = $needsToggle
        } | ConvertTo-Json
    }

    'select' {
        Initialize-UiAutomation
        if ([string]::IsNullOrWhiteSpace($ItemName)) {
            throw 'Specify -ItemName <option text> for select.'
        }
        $session = Read-Session -Id $RunId
        $proc = Get-OwnedProcess -Session $session
        if (-not $proc) { throw "Owned Shruti process PID $($session.pid) is not running." }
        $root = Select-TargetWindow -ProcessId $proc.Id -WindowKind $Window
        $combo = Find-UiElement -Root $root -TargetAutomationId $AutomationId -TargetName $Name -TargetControlType 'ComboBox'
        $expand = $combo.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern)
        $expand.Expand()
        Start-Sleep -Milliseconds 350

        $itemCond = [Windows.Automation.AndCondition]::new(@(
            [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::ListItem),
            [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty, $ItemName)
        ))
        $item = $root.FindFirst([Windows.Automation.TreeScope]::Descendants, $itemCond)
        if (-not $item) {
            $expand.Collapse()
            throw "ComboBox item '$ItemName' not found."
        }
        $item.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
        Start-Sleep -Milliseconds 400
        if ($expand.Current.ExpandCollapseState -ne [Windows.Automation.ExpandCollapseState]::Collapsed) {
            $expand.Collapse()
            Start-Sleep -Milliseconds 200
        }
        (Get-ElementStateSummary -Element $combo) | ConvertTo-Json
    }

    'scroll' {
        Initialize-UiAutomation
        $session = Read-Session -Id $RunId
        $proc = Get-OwnedProcess -Session $session
        if (-not $proc) { throw "Owned Shruti process PID $($session.pid) is not running." }
        $root = Select-TargetWindow -ProcessId $proc.Id -WindowKind $Window
        $targetId = if ([string]::IsNullOrWhiteSpace($AutomationId)) { 'SettingsPanel' } else { $AutomationId }
        $el = Find-UiElement -Root $root -TargetAutomationId $targetId -TargetName $Name
        $scrollPattern = $el.GetCurrentPattern([Windows.Automation.ScrollPattern]::Pattern)
        $scrollPattern.SetScrollPercent(-1, $Percent)
        Start-Sleep -Milliseconds 300
        [ordered]@{
            automationId    = $targetId
            verticalPercent = $scrollPattern.Current.VerticalScrollPercent
        } | ConvertTo-Json
    }

    'hover' {
        Initialize-UiAutomation
        $session = Read-Session -Id $RunId
        $proc = Get-OwnedProcess -Session $session
        if (-not $proc) { throw "Owned Shruti process PID $($session.pid) is not running." }
        $root = Select-TargetWindow -ProcessId $proc.Id -WindowKind $Window
        if ($Window -eq 'Floating') {
            $fh = [IntPtr]$root.Current.NativeWindowHandle
            [ShrutiVerifyNative]::SetWindowPos($fh, [IntPtr](-1), 0, 0, 0, 0, 0x0013) | Out-Null
            Start-Sleep -Milliseconds 100
        }
        $target = if (-not [string]::IsNullOrWhiteSpace($AutomationId) -or -not [string]::IsNullOrWhiteSpace($Name)) {
            Find-UiElement -Root $root -TargetAutomationId $AutomationId -TargetName $Name -TargetControlType $ControlType
        }
        else {
            $root
        }
        $r = $target.Current.BoundingRectangle
        $x = [int]($r.X + $r.Width / 2)
        $y = [int]($r.Y + $r.Height / 2)
        [ShrutiVerifyNative]::SetCursorPos($x, $y) | Out-Null
        [ShrutiVerifyNative]::mouse_event(1, 0, 0, 0, [UIntPtr]::Zero)
        Start-Sleep -Milliseconds 500
        [ordered]@{
            window = $Window
            x      = $x
            y      = $y
        } | ConvertTo-Json
    }

    'resize' {
        Initialize-UiAutomation
        $session = Read-Session -Id $RunId
        $proc = Get-OwnedProcess -Session $session
        if (-not $proc) { throw "Owned Shruti process PID $($session.pid) is not running." }
        $root = Select-TargetWindow -ProcessId $proc.Id -WindowKind 'Main'
        $hwnd = [IntPtr]$root.Current.NativeWindowHandle
        $rect = New-Object ShrutiVerifyNative+RECT
        [ShrutiVerifyNative]::GetWindowRect($hwnd, [ref]$rect) | Out-Null
        [ShrutiVerifyNative]::ShowWindow($hwnd, 9) | Out-Null
        [ShrutiVerifyNative]::SetWindowPos($hwnd, [IntPtr]::Zero, $rect.Left, $rect.Top, $Width, $Height, 0x0040) | Out-Null
        Start-Sleep -Milliseconds 400
        [ShrutiVerifyNative]::GetWindowRect($hwnd, [ref]$rect) | Out-Null
        [ordered]@{
            width  = ($rect.Right - $rect.Left)
            height = ($rect.Bottom - $rect.Top)
        } | ConvertTo-Json
    }

    'settings' {
        $session = Read-Session -Id $RunId
        $settingsPath = Join-Path $session.dataDir 'Settings\settings.json'
        if (-not (Test-Path -LiteralPath $settingsPath)) {
            [ordered]@{
                exists = $false
                path   = $settingsPath
            } | ConvertTo-Json
        }
        else {
            Get-Content -LiteralPath $settingsPath -Raw
        }
    }

    'transcribe-smoke' {
        $dataDir = $null
        if (-not [string]::IsNullOrWhiteSpace($RunId)) {
            $session = Read-Session -Id $RunId
            $dataDir = $session.dataDir
        }
        else {
            $dataDir = Join-Path $scratchRoot ("smoke-" + [guid]::NewGuid().ToString('N').Substring(0, 8))
            New-Item -ItemType Directory -Force -Path $dataDir | Out-Null
        }

        $integrationProject = Join-Path $repoRoot 'tools\Shruti.RealIntegration\Shruti.RealIntegration.csproj'
        & dotnet build $integrationProject --configuration Release -p:Platform=x64 | Out-Null
        if ($LASTEXITCODE -ne 0) {
            throw "Failed to build Shruti.RealIntegration (exit code $LASTEXITCODE)."
        }

        $dllPath = Join-Path $repoRoot 'tools\Shruti.RealIntegration\bin\x64\Release\net8.0\Shruti.RealIntegration.dll'
        $cliArgs = @($dllPath)
        if ($Backend -eq 'Npu') { $cliArgs += '--npu' }
        elseif ($Backend -eq 'Gpu') { $cliArgs += '--gpu' }
        if (-not [string]::IsNullOrWhiteSpace($ModelId)) { $cliArgs += @('--model', $ModelId) }
        if ($Silence) { $cliArgs += '--silence' }
        if ($Stream) { $cliArgs += '--stream' }

        $prevDataDir = $env:SHRUTI_DATA_DIR
        $previousErrorAction = $ErrorActionPreference
        try {
            $env:SHRUTI_DATA_DIR = $dataDir
            # Windows PowerShell treats native diagnostic output on stderr as errors.
            # Capture the engine logs and check the integration tool's exit code below.
            $ErrorActionPreference = 'Continue'
            $output = & dotnet @cliArgs 2>&1
            $exitCode = $LASTEXITCODE
        }
        finally {
            $ErrorActionPreference = $previousErrorAction
            if ($null -eq $prevDataDir) {
                Remove-Item Env:SHRUTI_DATA_DIR -ErrorAction SilentlyContinue
            }
            else {
                $env:SHRUTI_DATA_DIR = $prevDataDir
            }
        }

        $text = ($output | ForEach-Object { $_.ToString() }) -join [Environment]::NewLine
        if (-not [string]::IsNullOrWhiteSpace($OutputPath)) {
            Ensure-ParentDirectory -FilePath $OutputPath
            "Command: dotnet $($cliArgs -join ' ')`nSHRUTI_DATA_DIR: $dataDir`nExitCode: $exitCode`n---`n$text" |
                Set-Content -LiteralPath $OutputPath -Encoding UTF8
        }
        Write-Output $text
        if ($exitCode -ne 0) {
            exit $exitCode
        }
    }

    'cleanup' {
        $session = Read-Session -Id $RunId
        $proc = Get-OwnedProcess -Session $session
        $stopped = $false
        if ($proc) {
            Stop-Process -Id $proc.Id -Force
            $proc.WaitForExit(5000) | Out-Null
            $stopped = $true
        }

        $runScratchDir = Join-Path $scratchRoot $RunId
        $removedScratch = $false
        if (-not $KeepDataDir -and (Test-Path -LiteralPath $runScratchDir)) {
            Remove-Item -LiteralPath $runScratchDir -Recurse -Force
            $removedScratch = $true
        }

        $evidenceFiles = @()
        if (Test-Path -LiteralPath $session.evidenceDir) {
            $evidenceFiles = @(Get-ChildItem -LiteralPath $session.evidenceDir -Recurse -File | ForEach-Object { $_.FullName })
        }

        [ordered]@{
            runId          = $RunId
            pid            = $session.pid
            processStopped = $stopped
            scratchRemoved = $removedScratch
            evidenceDir    = $session.evidenceDir
            evidenceCount  = $evidenceFiles.Count
        } | ConvertTo-Json
    }
}
