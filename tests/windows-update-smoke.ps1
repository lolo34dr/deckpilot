param([Parameter(Mandatory = $true)][string]$Executable)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'WindowsTestIO.ps1')
function Read-RegistryValue([string]$Path, [string]$Name) {
    try { return (Get-ItemProperty -LiteralPath $Path -ErrorAction Stop).$Name }
    catch { return $null }
}
$script:phase = 'initialization'
$script:smokePassed = $false
$testStarted = Get-Date
trap {
    $failure = $_
    $message = ($script:phase + ': ' + $failure.Exception.Message + ' | ' + $failure.ScriptStackTrace + ' | ' + $script:failureState + ' | Last drag: ' + $script:lastDrag + ' | Last scroll: ' + $script:lastScroll).Replace('%','%25').Replace("`r",'%0D').Replace("`n",'%0A')
    Write-Host "::error title=Windows smoke::$message"
    throw
}
function Read-TestState {
    $uiState = ''
    try {
        if ($root) {
            $uiState = 'Status=' + (Find-Control $root 'StatusText').Current.Name + '; selection=' + (Find-Control $root 'SelectedTitle').Current.Name + '; editorKind=' + (Find-Control $root 'EditorActionTitle').Current.Name + '; redoEnabled=' + (Find-Control $root 'RedoProfileButton').Current.IsEnabled
            $uiState += '; label=' + (Find-Control $root 'LabelEditor').GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).Current.Value
        }
        if (Test-Path $settingsPath) {
            $savedState = Read-SharedJson $settingsPath
            $uiState += '; kinds=' + (($savedState.Profiles[0].Buttons | ForEach-Object { $_.Kind }) -join ',')
        }
    } catch { }
    return $uiState
}
if ($env:GITHUB_ACTIONS -ne 'true') { throw 'Ce test lance des processus et utilise la configuration du compte de test. Exécutez-le dans GitHub Actions.' }
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing

# Previous installer-upgrade checks run in this same disposable Windows user
# session. Clear any process they may have left so it cannot own DeckPilot's
# single-instance mutex and hide the splash window from this test.
foreach ($staleProcess in @(Get-Process -Name DeckPilot -ErrorAction SilentlyContinue)) {
    try {
        Stop-Process -Id $staleProcess.Id -Force -ErrorAction Stop
        $staleProcess.WaitForExit()
    } catch {
        if (!$staleProcess.HasExited) { throw "Could not stop a previous DeckPilot test instance (PID $($staleProcess.Id)): $($_.Exception.Message)" }
    }
}

function Wait-Until([scriptblock]$Condition, [int]$Seconds = 45) {
    $deadline = [DateTime]::UtcNow.AddSeconds($Seconds)
    do {
        if (& $Condition) { return }
        Start-Sleep -Milliseconds 200
    } while ([DateTime]::UtcNow -lt $deadline)
    throw 'Délai dépassé pendant le test Windows.'
}
function Find-Control($Root, [string]$Id) {
    $condition = [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::AutomationIdProperty, $Id)
    return $Root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
}
function Select-ControlPanel($Root, [string]$Id) {
    $tab = Find-Control $Root $Id
    if (!$tab) { throw "Control panel tab is missing: $Id" }
    $selection = $tab.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern)
    $selection.Select()
    Wait-Until { $selection.Current.IsSelected }
}
function Assert-ControlPanelHeaders($Root) {
    $scale = [DeckPilotDragMouse]::GetDpiForWindow($replacement.MainWindowHandle) / 96.0
    $headers = @('ActionsTab', 'AudioTab', 'SettingsTab') | ForEach-Object { (Find-Control $Root $_).Current.BoundingRectangle }
    $first = $headers[0]
    foreach ($bounds in $headers) {
        if ($bounds.Width / $scale -lt 70 -or $bounds.Height / $scale -lt 39) { throw 'A control panel tab is too small or clipped' }
        if ([Math]::Abs($bounds.Width - $first.Width) -gt 2 * $scale -or [Math]::Abs($bounds.Top - $first.Top) -gt $scale -or [Math]::Abs($bounds.Bottom - $first.Bottom) -gt $scale) { throw 'Control panel tabs must share one aligned row with equal widths' }
        if ($bounds.Right -gt $Root.Current.BoundingRectangle.Right -or $bounds.Bottom -gt $Root.Current.BoundingRectangle.Bottom) { throw 'A control panel tab overflows the window' }
    }
}
function Find-TopLevelById([int]$ProcessId, [string]$Id) {
    $processCondition = [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ProcessIdProperty, $ProcessId)
    $idCondition = [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::AutomationIdProperty, $Id)
    $condition = [System.Windows.Automation.AndCondition]::new($processCondition, $idCondition)
    return [System.Windows.Automation.AutomationElement]::RootElement.FindFirst([System.Windows.Automation.TreeScope]::Children, $condition)
}
function Invoke-Control($Element) {
    if ($null -eq $Element) { throw 'Contrôle introuvable.' }
    $Element.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
}
function Find-ButtonLike($Root, [string]$Name) {
    $type = [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Button)
    try { $buttons = $Root.FindAll([System.Windows.Automation.TreeScope]::Descendants, $type) }
    catch [System.Runtime.InteropServices.COMException] { return $null }
    catch [System.Windows.Automation.ElementNotAvailableException] { return $null }
    foreach ($button in $buttons) {
        try { if ($button.Current.Name -like $Name) { return $button } }
        catch [System.Runtime.InteropServices.COMException] { continue }
        catch [System.Windows.Automation.ElementNotAvailableException] { continue }
    }
    return $null
}
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class DeckPilotDragMouse {
    [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr window);
    [DllImport("user32.dll", EntryPoint="GetWindowLongW")] public static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll", SetLastError=true)] static extern bool SetPhysicalCursorPos(int x, int y);
    [DllImport("user32.dll", SetLastError=true)] static extern bool GetPhysicalCursorPos(out Point point);
    [StructLayout(LayoutKind.Sequential)] public struct Point { public int X, Y; }
    public static void Move(int x, int y) {
        Point position;
        if (!SetPhysicalCursorPos(x, y) || !GetPhysicalCursorPos(out position))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        if (position.X != x || position.Y != y)
            throw new InvalidOperationException("Physical cursor did not reach " + x + "," + y + "; got " + position.X + "," + position.Y);
    }
    [DllImport("user32.dll")] public static extern void mouse_event(uint flags, uint dx, uint dy, uint data, UIntPtr extra);
}
'@
function Drag-Control($Source, $Destination) {
    if (!$Source -or !$Destination) { throw 'Drag source or target is missing' }
    [void][DeckPilotDragMouse]::SetForegroundWindow($replacement.MainWindowHandle)
    $left = (Find-Control $root 'DeckEditorScroll').GetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern)
    if ($left.Current.VerticallyScrollable) { $left.SetScrollPercent([System.Windows.Automation.ScrollPattern]::NoScroll, 0) }
    $sourceScroll = if ($Source.Current.AutomationId -like 'DeckKey*') { 'DeckEditorScroll' } else { 'SidebarScroll' }
    $Source = Show-InScroll $root $Source $sourceScroll
    # Focus can ask WPF to bring a control into view. Do this before measuring
    # either end of the drag, rather than allowing mouse-down to shift the page.
    $Source.SetFocus()
    Start-Sleep -Milliseconds 200
    $Source = Show-InScroll $root $Source $sourceScroll
    $Destination = Find-CurrentControl $root $Destination
    $a = $Source.Current.BoundingRectangle; $b = $Destination.Current.BoundingRectangle
    $x = [int]($a.Left + $a.Width / 2); $y = [int]($a.Top + $a.Height / 2)
    $toX = [int]($b.Left + $b.Width / 2); $toY = [int]($b.Top + $b.Height / 2)
    $script:lastDrag = "source=$($Source.Current.Name) bounds=$a destination=$($Destination.Current.Name) bounds=$b DPI=$([DeckPilotDragMouse]::GetDpiForWindow($replacement.MainWindowHandle))"
    [DeckPilotDragMouse]::Move($x, $y)
    Start-Sleep -Milliseconds 100
    [DeckPilotDragMouse]::mouse_event(2,0,0,0,[UIntPtr]::Zero)
    Start-Sleep -Milliseconds 200
    try {
        # Cross the WPF drag threshold while still inside the source button.
        [DeckPilotDragMouse]::Move(($x - 8), $y)
        Start-Sleep -Milliseconds 150
        for ($step = 1; $step -le 16; $step++) {
            [DeckPilotDragMouse]::Move([int]($x + ($toX - $x) * $step / 16), [int]($y + ($toY - $y) * $step / 16))
            Start-Sleep -Milliseconds 60
        }
        Start-Sleep -Milliseconds 250
    }
    finally { [DeckPilotDragMouse]::mouse_event(4,0,0,0,[UIntPtr]::Zero) }
}
function Find-CurrentControl($Root, $Reference) {
    $automationId = $Reference.Current.AutomationId
    if (![string]::IsNullOrEmpty($automationId)) { return Find-Control $Root $automationId }
    $nameFilter = [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::NameProperty, $Reference.Current.Name)
    $typeFilter = [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ControlTypeProperty, $Reference.Current.ControlType)
    $identityFilter = [System.Windows.Automation.AndCondition]::new($nameFilter, $typeFilter)
    return $Root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $identityFilter)
}
function Show-InScroll($Root, $Control, [string]$Id) {
    $viewer = Find-Control $Root $Id
    $pattern = $viewer.GetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern)
    # Scan percentages, not a fixed number of tiny line increments. UIA can
    # report empty/clipped rectangles for controls outside the viewport.
    for ($percent = 0; $percent -le 105; $percent += 5) {
        $Control = Find-CurrentControl $Root $Control
        if (!$Control) { throw "Control disappeared while scrolling $Id" }
        $bounds = $Control.Current.BoundingRectangle; $viewport = $viewer.Current.BoundingRectangle
        $center = $bounds.Top + $bounds.Height / 2
        $script:lastScroll = "$Id percent=$percent control=$($Control.Current.Name) bounds=$bounds viewport=$viewport offscreen=$($Control.Current.IsOffscreen)"
        if (!$bounds.IsEmpty -and !$Control.Current.IsOffscreen -and $center -gt $viewport.Top + 4 -and $center -lt $viewport.Bottom - 4) { return $Control }
        if (!$pattern.Current.VerticallyScrollable -or $percent -gt 100) { break }
        $pattern.SetScrollPercent([System.Windows.Automation.ScrollPattern]::NoScroll, $percent)
        Start-Sleep -Milliseconds 100
    }
    throw "Control did not become visible: $script:lastScroll"
}
function Select-ComboItem($Root, [string]$Id, [string]$Name, [int]$ProcessId, [string]$ScrollId = 'DeckEditorScroll') {
    $combo = Find-Control $Root $Id
    $combo = Show-InScroll $Root $combo $ScrollId
    $expand = $combo.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern)
    $expand.Expand()
    $nameCondition = [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::NameProperty, $Name)
    $processCondition = [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ProcessIdProperty, $ProcessId)
    $typeCondition = [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::ListItem)
    $comboCondition = [System.Windows.Automation.AndCondition]::new([System.Windows.Automation.Condition[]]@($nameCondition, $processCondition, $typeCondition))
    Wait-Until { $script:gestureItem = [System.Windows.Automation.AutomationElement]::RootElement.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $comboCondition); $null -ne $script:gestureItem }
    $itemBounds = $script:gestureItem.Current.BoundingRectangle
    if ($itemBounds.IsEmpty -or $script:gestureItem.Current.IsOffscreen) { throw "Combo option is not visible: $Id / $Name" }
    [DeckPilotDragMouse]::Move([int]($itemBounds.Left + $itemBounds.Width / 2), [int]($itemBounds.Top + $itemBounds.Height / 2))
    [DeckPilotDragMouse]::mouse_event(2,0,0,0,[UIntPtr]::Zero)
    [DeckPilotDragMouse]::mouse_event(4,0,0,0,[UIntPtr]::Zero)
    Wait-Until { $expand.Current.ExpandCollapseState -eq [System.Windows.Automation.ExpandCollapseState]::Collapsed }
}
function Select-ListItem($Root, [string]$Id, [string]$Name, [int]$ProcessId, [string]$ScrollId = 'DeckEditorScroll') {
    $list = Show-InScroll $Root (Find-Control $Root $Id) $ScrollId
    $nameCondition = [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::NameProperty, $Name)
    $processCondition = [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ProcessIdProperty, $ProcessId)
    $typeCondition = [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::ListItem)
    $itemCondition = [System.Windows.Automation.AndCondition]::new([System.Windows.Automation.Condition[]]@($nameCondition, $processCondition, $typeCondition))
    Wait-Until { $script:listItem = $list.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $itemCondition); $null -ne $script:listItem }
    $selection = $script:listItem.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern)
    $selection.Select()
    Wait-Until { $selection.Current.IsSelected }
}

$source = (Resolve-Path $Executable).Path
$stage = Join-Path $env:LOCALAPPDATA ('DeckPilot\Updates\' + [Guid]::NewGuid().ToString('N'))
$installed = Join-Path $env:TEMP ('DeckPilot smoke with spaces ' + [Guid]::NewGuid().ToString('N'))
$settingsPath = Join-Path $env:APPDATA 'DeckPilot\settings.json'
$existingSettings = if (Test-Path $settingsPath) { [IO.File]::ReadAllBytes($settingsPath) } else { $null }
$startupKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$startupBefore = Read-RegistryValue $startupKey DeckPilot
$preferenceBefore = Read-RegistryValue 'HKCU:\Software\DeckPilot' StartupConfigured
$startupEnabledBefore = Read-RegistryValue 'HKCU:\Software\DeckPilot' StartupEnabled
$parent = $null; $worker = $null; $replacement = $null; $splashProcess = $null
try {
    New-Item -ItemType Directory -Force $stage, $installed, (Split-Path $settingsPath) | Out-Null
    $script:phase = 'interactive splash and main window handoff'
    $splashProcess = Start-Process $source -PassThru
    Wait-Until {
        $splashProcess.Refresh()
        if ($splashProcess.HasExited) {
            $startupLog = Join-Path $env:LOCALAPPDATA 'DeckPilot/startup-error.log'
            $diagnostic = if (Test-Path $startupLog) { Get-Content $startupLog -Raw } else { 'No startup-error.log was created.' }
            throw "DeckPilot exited before showing its splash (exit=$($splashProcess.ExitCode)). $diagnostic"
        }
        $script:splashWindow = Find-TopLevelById $splashProcess.Id 'DeckPilotSplash'
        $null -ne $script:splashWindow
    }
    if ($script:splashWindow.Current.Name -notmatch 'DeckPilot') { throw 'The branded splash screen has an unexpected accessible name.' }
    Wait-Until { $script:mainWindow = Find-TopLevelById $splashProcess.Id 'DeckPilotMainWindow'; $null -ne $script:mainWindow }
    Wait-Until { $null -eq (Find-TopLevelById $splashProcess.Id 'DeckPilotSplash') }
    if ($splashProcess.HasExited) { throw 'DeckPilot exited after the splash screen closed.' }
    Stop-Process -Id $splashProcess.Id -Force
    $splashProcess.WaitForExit()
    $splashProcess = $null

    $target = Join-Path $installed 'DeckPilot renamed.exe'
    $downloaded = Join-Path $stage 'DeckPilot.exe'
    Copy-Item $source $target
    Copy-Item $source $downloaded
    $profileId = [Guid]::NewGuid().ToString()
    $buttons = @(1..12 | ForEach-Object { @{ Label = ''; Kind = 'Passthrough'; Target = ''; Arguments = ''; Key = 65; Ctrl = $false; Alt = $false; Shift = $false; Win = $false } })
    $buttons[1].Label = 'Terminal test'
    $buttons[1].Kind = 'Application'
    $buttons[1].Target = Join-Path $env:SystemRoot 'System32\cmd.exe'
    $buttons[1].Arguments = '/c exit 0'
    @{ Version = 1; LayoutColumns = 4; AutoCheckUpdates = $false; KeyMap = @(124..135); ActiveProfileId = $profileId; Profiles = @(@{ Id = $profileId; Name = 'Profil test de mise à jour'; Buttons = $buttons }) } |
        ConvertTo-Json -Depth 10 | Set-Content -Path $settingsPath -Encoding UTF8
    $script:phase = 'start original app'
    $parent = Start-Process $target -ArgumentList '--background' -PassThru
    if (!$parent.WaitForInputIdle(30000)) { throw 'Le processus original ne répond pas.' }
    if ($parent.HasExited) { throw 'Le processus original a quitté prématurément.' }
    $version = [Diagnostics.FileVersionInfo]::GetVersionInfo($source).FileVersion.Split('.')[0..2] -join '.'
    $hash = (Get-FileHash $source -Algorithm SHA256).Hash.ToLowerInvariant()
    $plan = @{ ParentProcessId = $parent.Id; ParentStartTicks = $parent.StartTime.ToUniversalTime().Ticks; TargetPath = $target; OriginalHash = $hash; DownloadHash = $hash; NewVersion = $version; Background = $false }
    $planPath = Join-Path $stage 'update.json'
    # Write UTF-8 without a BOM, as the application itself does.
    [IO.File]::WriteAllText($planPath, ($plan | ConvertTo-Json), ([Text.UTF8Encoding]::new($false)))
    $script:phase = 'start update helper'
    $worker = Start-Process $downloaded -ArgumentList @('--apply-update', ('"{0}"' -f $planPath)) -PassThru
    $script:phase = 'wait helper readiness'
    Wait-Until { (Test-Path (Join-Path $stage 'ready')) -or $worker.HasExited }
    if ($worker.HasExited) { throw "L'assistant de mise à jour a échoué : $(Get-Content (Join-Path $stage 'error.txt') -ErrorAction SilentlyContinue)" }
    if ((Get-FileHash $target -Algorithm SHA256).Hash.ToLowerInvariant() -ne $hash) { throw 'Le fichier installé a changé avant la fermeture du parent.' }
    Stop-Process -Id $parent.Id
    $parent.WaitForExit()
    $script:phase = 'wait new app startup'
    Wait-Until { (Test-Path (Join-Path $stage 'healthy.json')) -or $worker.HasExited }
    $health = Get-Content (Join-Path $stage 'healthy.json') -Raw | ConvertFrom-Json
    $replacement = Get-Process -Id $health.ProcessId
    Wait-Until { $worker.HasExited }
    $worker.WaitForExit()
    if ($worker.ExitCode -ne 0) { throw (Get-Content (Join-Path $stage 'error.txt') -Raw) }
    if (Test-Path ($target + '.previous-' + (Split-Path $stage -Leaf))) { throw 'Sauvegarde non nettoyée après confirmation.' }
    if ((Get-FileHash $target -Algorithm SHA256).Hash.ToLowerInvariant() -ne $hash) { throw 'Le fichier installé ne correspond pas au téléchargement.' }
    if ($health.Version -ne $version) { throw 'Version redémarrée incorrecte.' }
    $settings = Read-SharedJson $settingsPath
    if ($settings.Profiles[0].Id -ne $profileId -or $settings.KeyMap.Count -ne 12) { throw "Les réglages n’ont pas été conservés." }
    Write-Host 'PASS real Windows updater: parent exit, atomic replacement, app startup, health confirmation and settings preservation'

    $script:phase = 'find main window'
    Wait-Until { $replacement.Refresh(); $replacement.MainWindowHandle -ne [IntPtr]::Zero }
    $root = [System.Windows.Automation.AutomationElement]::FromHandle($replacement.MainWindowHandle)
    $notesClose = Find-Control $root 'CloseReleaseNotesButton'
    if ($notesClose -and !$notesClose.Current.IsOffscreen) { Invoke-Control $notesClose }

    $buttonType = [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Button)
    $deckButtons = @($root.FindAll([System.Windows.Automation.TreeScope]::Descendants, $buttonType) | Where-Object { $_.Current.Name -like 'Ligne *colonne*' })
    if ($deckButtons.Count -ne 12) { throw "Grille inaccessible ou incomplète : $($deckButtons.Count) boutons." }
    $rowCount = @($deckButtons | ForEach-Object { $_.Current.BoundingRectangle.Top } | Sort-Object -Unique).Count
    $columnCount = @($deckButtons | ForEach-Object { $_.Current.BoundingRectangle.Left } | Sort-Object -Unique).Count
    if ($rowCount -ne 3 -or $columnCount -ne 4) { throw 'The rendered keypad must contain three rows of four keys' }
    $positions = @($deckButtons | ForEach-Object { $_.Current.Name })
    if (!($positions -like 'Ligne 1, colonne 4*') -or !($positions -like 'Ligne 3, colonne 4*') -or ($positions -like 'Ligne 4,*')) { throw 'Deck layout must have three rows and four columns' }
    Assert-ControlPanelHeaders $root
    $script:phase = 'check connection dashboard without a physical board'
    Select-ControlPanel $root 'SettingsTab'
    $connection = Find-Control $root 'BoardConnectionStatus'
    if (!$connection) { throw 'Connection dashboard is missing' }
    Wait-Until { $connection.Current.Name -like 'Macropad d*connect*' }
    Select-ControlPanel $root 'ActionsTab'
    if ((Find-Control $root 'DeckAvailabilityStatus').Current.Name -ne 'Hors ligne') { throw 'The keypad must clearly show its offline state' }
    if ((Find-Control $root 'DeckAvailabilityHint').Current.Name -notlike '*Modifiez et testez*') { throw 'Offline configuration guidance is missing' }
    if (@($deckButtons | Where-Object { !$_.Current.IsEnabled -or $_.Current.BoundingRectangle.Width -lt 56 -or $_.Current.BoundingRectangle.Height -lt 50 }).Count -gt 0) { throw 'Keys must stay editable offline and remain usable when the keypad scales to the desktop' }
    Select-ControlPanel $root 'AudioTab'
    $script:phase = 'automatic virtual microphone startup preference'
    $soundSection = (Find-Control $root 'SoundboardExpander').GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern)
    $soundSection.Expand()
    $autoSound = (Find-Control $root 'SoundboardAutoStartCheck').GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
    if ($autoSound.Current.ToggleState -ne [System.Windows.Automation.ToggleState]::On) { throw 'Automatic virtual microphone startup should default to enabled' }
    $autoSound.Toggle()
    Wait-Until { (Read-SharedJson $settingsPath).Soundboard.AutoStart -eq $false }
    $autoSound.Toggle()
    Wait-Until { (Read-SharedJson $settingsPath).Soundboard.AutoStart -eq $true }
    $script:phase = 'microphone noise-suppression preferences'
    $noiseSuppression = (Find-Control $root 'SoundboardNoiseSuppressionCheck').GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
    if ($noiseSuppression.Current.ToggleState -ne [System.Windows.Automation.ToggleState]::On) { throw 'Microphone noise suppression should default to enabled' }
    $noiseStrength = (Find-Control $root 'SoundboardNoiseSuppressionSlider').GetCurrentPattern([System.Windows.Automation.RangeValuePattern]::Pattern)
    $noiseStrength.SetValue(64)
    Wait-Until { (Read-SharedJson $settingsPath).Soundboard.NoiseSuppressionStrengthPercent -eq 64 }
    $noiseSuppression.Toggle()
    Wait-Until { (Read-SharedJson $settingsPath).Soundboard.NoiseSuppressionEnabled -eq $false }
    $noiseSuppression.Toggle()
    Wait-Until { (Read-SharedJson $settingsPath).Soundboard.NoiseSuppressionEnabled -eq $true }
    Write-Host 'PASS microphone noise suppression: enabled by default, intensity and toggle persist without a physical microphone'
    $script:phase = 'persist soundboard-only speaker return preferences'
    $monitor = (Find-Control $root 'SoundboardMonitorCheck').GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
    if ($monitor.Current.ToggleState -ne [System.Windows.Automation.ToggleState]::Off) { throw 'The speaker return should default to off' }
    $monitor.Toggle()
    Wait-Until { (Read-SharedJson $settingsPath).Soundboard.MonitorEnabled -eq $true }
    $monitorVolume = (Find-Control $root 'SoundboardMonitorVolumeSlider').GetCurrentPattern([System.Windows.Automation.RangeValuePattern]::Pattern)
    $monitorVolume.SetValue(37)
    Wait-Until { (Read-SharedJson $settingsPath).Soundboard.MonitorVolumePercent -eq 37 }
    if (!(Find-Control $root 'SoundboardMonitorOutputPicker')) { throw 'The physical speaker selector is missing' }
    $monitor.Toggle()
    Wait-Until { (Read-SharedJson $settingsPath).Soundboard.MonitorEnabled -eq $false }
    $soundSection.Collapse()
    Select-ControlPanel $root 'ActionsTab'
    $script:phase = 'test collapsed advanced settings and offline action feedback'
    # Windows PowerShell 5.1 does not assume UTF-8 for scripts without a BOM.
    $sentStatus = "Action envoy$([char]0xE9)e"
    $failedStatus = "$([char]0xC9)chec de l$([char]0x2019)action"
    $readyStatus = "Pr$([char]0xEA)t"
    $secondKey = Find-Control $root 'DeckKey02'
    Invoke-Control $secondKey
    $advanced = Find-Control $root 'AdvancedOptionsExpander'
    $expand = $advanced.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern)
    if ($expand.Current.ExpandCollapseState -ne [System.Windows.Automation.ExpandCollapseState]::Collapsed) { throw 'Advanced application settings must start collapsed' }
    $testAction = Find-Control $root 'TestActionButton'
    if (!$testAction.Current.IsEnabled) { throw 'Actions should be testable without the physical board' }
    Invoke-Control $testAction
    Wait-Until { $secondKey.Current.ItemStatus -eq $sentStatus }
    if ((Find-Control $root 'ActionExecutionStatus').Current.Name -notlike ($sentStatus + '*')) { throw 'Successful action feedback is missing from the editor' }
    $expand.Expand()
    $targetEditor = Find-Control $root 'TargetEditor'
    $targetEditor.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue((Join-Path $installed 'missing-app.exe'))
    $expand.Collapse()
    Invoke-Control $testAction
    Wait-Until { $secondKey.Current.ItemStatus -eq $failedStatus }
    if ((Find-Control $root 'ActionExecutionStatus').Current.Name -notlike '*introuvable*') { throw 'Failed action feedback should explain the problem' }
    Invoke-Control (Find-Control $root 'DeckKey03')
    if ((Find-Control $root 'DeckKey03').Current.ItemStatus -ne $readyStatus) { throw 'Action feedback leaked into another key' }
    $savedSettings = Read-SharedJson $settingsPath
    if ($savedSettings.Profiles[0].Buttons[1].Arguments -ne '/c exit 0') { throw 'Collapsing advanced options lost existing arguments' }
    Invoke-Control (Find-Control $root 'DeckKey01')
    Write-Host 'PASS offline keypad: 3x4 large keys, editable configuration, collapsed advanced options, actual action success and failure feedback'
    Select-ControlPanel $root 'SettingsTab'
    $script:phase = 'check firmware startup preference'
    $details = Find-Control $root 'BoardDiagnosticExpander'
    $details.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
    $firmwareCheck = Find-Control $root 'AutoFirmwareCheck'
    if ($firmwareCheck.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Current.ToggleState -ne [System.Windows.Automation.ToggleState]::On) { throw 'Firmware checking should default to enabled' }
    $details.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Collapse()
    Select-ControlPanel $root 'ActionsTab'
    if (Find-ButtonLike $root 'OBS / Streamlabs') { throw 'The retired streaming action is still offered' }
    $applicationAction = $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants,
        ([System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::NameProperty, 'Ouvrir une application')))
    $script:phase = 'select application action'
    Invoke-Control $applicationAction
    $script:phase = 'open application picker'
    Invoke-Control (Find-Control $root 'ChooseApplication')
    $script:phase = 'find application picker'
    $picker = $null
    Wait-Until {
        $windowId = [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'ApplicationPickerWindow')
        $processId = [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ProcessIdProperty, $replacement.Id)
        $condition = [System.Windows.Automation.AndCondition]::new($windowId, $processId)
        $script:picker = [System.Windows.Automation.AutomationElement]::RootElement.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
        $null -ne $script:picker
    }
    $list = Find-Control $picker 'InstalledApplications'
    $script:phase = 'list installed applications'
    (Find-Control $picker 'ApplicationSearchBox').GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('DeckPilot')
    $deckPilotItem = $null
    Wait-Until {
        $name = [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::NameProperty, 'DeckPilot')
        $type = [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::ListItem)
        $script:deckPilotItem = $list.FindFirst([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.AndCondition]::new($name, $type))
        $null -ne $script:deckPilotItem
    } 60
    $deckPilotItem.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
    Invoke-Control (Find-Control $picker 'ChooseInstalledApplication')
    Wait-Until {
        try { $data = Read-SharedJson $settingsPath; return $data.Profiles[0].Buttons[0].Target -eq 'deckpilot:self' } catch { return $false }
    }
    Invoke-Control (Find-Control $root 'TestActionButton')
    Wait-Until { (Find-Control $root 'DeckKey01').Current.ItemStatus -eq $sentStatus }
    Write-Host 'PASS built-in DeckPilot action: searchable without an executable path and opens the existing window'
    Select-ControlPanel $root 'SettingsTab'
    $script:phase = 'open firmware dialog without hardware'
    (Find-Control $root 'BoardSettingsExpander').GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
    Invoke-Control (Find-Control $root 'OpenFirmware')
    $firmwareWindow = $null
    Wait-Until {
        $windowId = [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'FirmwareWindow')
        $processId = [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ProcessIdProperty, $replacement.Id)
        $condition = [System.Windows.Automation.AndCondition]::new($windowId, $processId)
        $script:firmwareWindow = [System.Windows.Automation.AutomationElement]::RootElement.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
        $null -ne $script:firmwareWindow
    }
    $script:phase = 'verify embedded firmware bundle and disabled flash'
    Wait-Until {
        $label = Find-Control $firmwareWindow 'PackageStatus'
        $label -and $label.Current.Name -match '^Firmware inclus : \d+\.\d+\.\d+\.'
    }
    $installFirmware = Find-Control $firmwareWindow 'InstallFirmware'
    if ($installFirmware.Current.IsEnabled) { throw 'Flash enabled without explicit device selection and confirmation' }
    $firmwareRoot = Join-Path $env:LOCALAPPDATA 'DeckPilot\Firmware'
    $firmwareStages = @(Get-ChildItem $firmwareRoot -Directory | Where-Object { Test-Path (Join-Path $_.FullName 'manifest.json') })
    if ($firmwareStages.Count -ne 1) { throw 'Expected exactly one extracted firmware bundle' }
    $firmwareStage = $firmwareStages[0].FullName
    $manifest = Get-Content (Join-Path $firmwareStage 'manifest.json') -Raw | ConvertFrom-Json
    if ((Find-Control $firmwareWindow 'PackageStatus').Current.Name -notlike "Firmware inclus : $($manifest.Version).*") { throw 'Firmware dialog version differs from the manifest' }
    $imageHash = (Get-FileHash (Join-Path $firmwareStage 'DeckPilot.hex') -Algorithm SHA256).Hash
    if ($manifest.Sha256 -ne $imageHash -or $manifest.Board -ne 'promicro-32u4-16mhz') { throw 'Embedded firmware manifest mismatch' }
    if (!(Test-Path (Join-Path $firmwareStage 'avrdude-source.zip'))) { throw 'AVRDUDE source was not bundled' }
    Wait-Until { (Find-Control $firmwareWindow 'RefreshButton').Current.IsEnabled }
    Invoke-Control (Find-Control $firmwareWindow 'CloseButton')
    Wait-Until { !(Test-Path $firmwareStage) }
    Write-Host 'PASS firmware dialog: embedded tools and image validated, flash disabled without a selected board, temporary files cleaned'
    Select-ControlPanel $root 'ActionsTab'
    $script:phase = 'search and drag dedicated Spotify actions'
    $sidebarPattern = (Find-Control $root 'SidebarScroll').GetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern)
    if ($sidebarPattern.Current.VerticallyScrollable) { $sidebarPattern.SetScrollPercent([System.Windows.Automation.ScrollPattern]::NoScroll, 0) }
    $search = (Find-Control $root 'ActionSearchBox').GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
    $search.SetValue('volume')
    Wait-Until { $null -ne (Find-ButtonLike $root 'Multim*Volume +') }
    $search.SetValue('spotify')
    Wait-Until { $null -ne (Find-ButtonLike $root 'Spotify*Piste suivante') -and (Find-Control $root 'ActionSearchStatus').Current.Name -notlike '*Recherche des applications*' }
    $script:phase = 'preserve search buttons across equivalent result refreshes'
    $presetRuntimeId = (Find-ButtonLike $root 'Spotify*Piste suivante').GetRuntimeId() -join ','
    $search.SetValue('SPOTIFY')
    Start-Sleep -Milliseconds 500
    if (((Find-ButtonLike $root 'Spotify*Piste suivante').GetRuntimeId() -join ',') -ne $presetRuntimeId) { throw 'Equivalent search results replaced the drag source control' }
    $script:phase = 'search and drag dedicated Spotify actions'
    $spotifyAssigned = {
        $data = Read-SharedJson $settingsPath
        $data.Profiles[0].Buttons[3].Kind -eq 'Spotify' -and $data.Profiles[0].Buttons[3].Key -eq 176
    }
    Drag-Control (Find-ButtonLike $root 'Spotify*Piste suivante') (Find-Control $root 'DeckKey04')
    Wait-Until $spotifyAssigned
    $script:phase = 'swap configured keys with a native mouse drag'
    Drag-Control (Find-Control $root 'DeckKey04') (Find-Control $root 'DeckKey05')
    Wait-Until {
        $data = Read-SharedJson $settingsPath
        $data.Profiles[0].Buttons[4].Kind -eq 'Spotify' -and $data.Profiles[0].Buttons[3].Kind -eq 'Passthrough'
    }
    $data = Read-SharedJson $settingsPath
    if (($data.KeyMap -join ',') -ne ((124..135) -join ',')) { throw 'Dragging actions changed physical calibration' }
    $settingsReadLease = Open-SharedSettings $settingsPath
    try {
        foreach ($cycle in 1..3) {
            $script:phase = "undo an actual key swap (cycle $cycle)"
            Invoke-Control (Find-Control $root 'UndoProfileButton')
            Wait-Until {
                (Read-SharedJson $settingsPath).Profiles[0].Buttons[3].Kind -eq 'Spotify' -and
                (Find-Control $root 'StatusText').Current.Name -like 'Modification annul*' -and
                (Find-Control $root 'RedoProfileButton').Current.IsEnabled
            }
            if ($cycle -eq 1) {
                # The old handle remains a complete old snapshot even though the path
                # now contains the undo result. No in-place/truncated writes are allowed.
                $oldReader = [IO.StreamReader]::new($settingsReadLease, [Text.Encoding]::UTF8, $true, 1024, $true)
                try { $oldSnapshot = $oldReader.ReadToEnd() | ConvertFrom-Json }
                finally { $oldReader.Dispose() }
                if ($oldSnapshot.Profiles[0].Buttons[4].Kind -ne 'Spotify' -or $oldSnapshot.Profiles[0].Buttons[3].Kind -ne 'Passthrough') { throw 'Atomic save modified the snapshot held by an existing reader' }
            }
            $script:phase = "redo the completed key-swap undo (cycle $cycle)"
            Invoke-Control (Find-Control $root 'RedoProfileButton')
            Wait-Until {
                (Read-SharedJson $settingsPath).Profiles[0].Buttons[4].Kind -eq 'Spotify' -and
                (Find-Control $root 'StatusText').Current.Name -like 'Modification r*'
            }
        }
    } finally { $settingsReadLease.Dispose() }
    Write-Host 'PASS history: three native undo/redo cycles with a settings reader held open; old snapshots remain complete'
    $script:phase = 'configure short and long actions with a custom threshold'
    $longCheck = Find-Control $root 'LongPressCheck'
    $longCheck.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle()
    Invoke-Control (Find-Control $root 'SaveActionButton')
    (Find-Control $root 'LongPressThreshold').GetCurrentPattern([System.Windows.Automation.RangeValuePattern]::Pattern).SetValue(850)
    Invoke-Control (Find-Control $root 'SaveActionButton')
    Select-ListItem $root 'GesturePicker' 'Appui long' $replacement.Id
    $search.SetValue('microphone')
    Wait-Until { $null -ne (Find-ButtonLike $root 'Microphone Windows') }
    Invoke-Control (Find-ButtonLike $root 'Microphone Windows')
    Wait-Until {
        $configured = (Read-SharedJson $settingsPath).Profiles[0].Buttons[4]
        $configured.Kind -eq 'Spotify' -and $configured.LongPressEnabled -and $configured.LongPressMilliseconds -eq 850 -and $configured.LongPressAction.Kind -eq 'Microphone'
    }
    Select-ListItem $root 'GesturePicker' 'Appui court' $replacement.Id
    $data = Read-SharedJson $settingsPath
    $script:phase = 'search for an installed application and assign it'
    $knownName = $data.Profiles[0].Buttons[0].ApplicationName
    if ([string]::IsNullOrWhiteSpace($knownName)) { throw 'The earlier application picker did not save its application name' }
    $search.SetValue($knownName)
    Wait-Until { $null -ne (Find-ButtonLike $root ([WildcardPattern]::Escape($knownName))) }
    Invoke-Control (Find-ButtonLike $root ([WildcardPattern]::Escape($knownName)))
    Wait-Until { (Read-SharedJson $settingsPath).Profiles[0].Buttons[4].Kind -eq 'Application' }
    $search.SetValue('')
    if (!(Find-Control $root 'HeaderMicrophoneStatus')) { throw 'Global microphone status is missing from the header' }
    $backups = @(Get-ChildItem (Join-Path $env:APPDATA 'DeckPilot\Backups') -Filter '*.deckpilot.json')
    if ($backups.Count -eq 0 -or $backups.Count -gt 20) { throw 'Automatic profile backup retention is not active' }
    Write-Host 'PASS action tools: volume search, Spotify-specific preset drag, swapping keys without recalibration, installed app search and assignment'
    $script:phase = 'resize with all sidebar sections expanded'
    Select-ControlPanel $root 'SettingsTab'
    (Find-Control $root 'BoardDiagnosticExpander').GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
    $transform = $root.GetCurrentPattern([System.Windows.Automation.TransformPattern]::Pattern)
    (Find-Control $root 'BoardSettingsExpander').GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
    foreach ($size in @(@(960,720), @(1280,1000))) {
        Select-ControlPanel $root 'SettingsTab'
        $transform.Resize($size[0], $size[1])
        Start-Sleep -Milliseconds 200
        Assert-ControlPanelHeaders $root
        $calibrate = Show-InScroll $root (Find-Control $root 'CalibrateButton') 'SettingsScroll'
        $bounds = $calibrate.Current.BoundingRectangle
        if ($bounds.Bottom -gt $root.Current.BoundingRectangle.Bottom -or $bounds.Left -lt $root.Current.BoundingRectangle.Left) { throw 'Calibration button overflows after expanding sidebar sections' }
        Select-ControlPanel $root 'ActionsTab'
        $deckScroll = (Find-Control $root 'DeckEditorScroll').GetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern)
        if ($deckScroll.Current.VerticallyScrollable) { $deckScroll.SetScrollPercent([System.Windows.Automation.ScrollPattern]::NoScroll, 0) }
        $profileBounds = (Find-Control $root 'ProfilePicker').Current.BoundingRectangle
        $keyBounds = (Find-Control $root 'DeckKey01').Current.BoundingRectangle
        $dpi = [DeckPilotDragMouse]::GetDpiForWindow($replacement.MainWindowHandle)
        if ([Math]::Abs($keyBounds.Width * 96 / $dpi - 104) -gt 1) { throw 'Key text is being fractionally resized with the window rather than rendered at native size' }
        if ($keyBounds.Top -lt $profileBounds.Bottom + 20) { throw 'Profile selector overlaps the keypad after resizing' }
    }
    Write-Host 'PASS responsive layout: expanded sections remain scrollable, calibration stays reachable, profile and keypad remain separated'
    $script:phase = 'minimize and restore without modifying profiles'
    $settingsBeforeMinimize = (Read-SharedJson $settingsPath | ConvertTo-Json -Depth 15 -Compress)
    $windowPattern = $root.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern)
    $windowPattern.SetWindowVisualState([System.Windows.Automation.WindowVisualState]::Minimized)
    Wait-Until { $windowPattern.Current.WindowVisualState -eq [System.Windows.Automation.WindowVisualState]::Minimized }
    $windowPattern.SetWindowVisualState([System.Windows.Automation.WindowVisualState]::Normal)
    Wait-Until { $windowPattern.Current.WindowVisualState -eq [System.Windows.Automation.WindowVisualState]::Normal }
    Wait-Until { (Find-Control $root 'HeaderMicrophoneStatus').Current.Name -notlike '*lecture*' }
    if ((Read-SharedJson $settingsPath | ConvertTo-Json -Depth 15 -Compress) -cne $settingsBeforeMinimize) { throw 'Window activity modified the saved configuration' }
    Write-Host 'PASS window activity: minimize/restore preserves settings and keeps the audio indicator available'
    Select-ControlPanel $root 'SettingsTab'
    foreach ($id in @('ProfilesExpander', 'ApplicationPreferences')) {
        (Find-Control $root $id).GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
    }
    $script:phase = 'add a complete profile template and preserve calibration'
    $originalCalibration = (Read-SharedJson $settingsPath).KeyMap -join ','
    Select-ComboItem $root 'ProfileTemplatePicker' 'Musique et audio' $replacement.Id 'SettingsScroll'
    Invoke-Control (Find-Control $root 'AddTemplateButton')
    Wait-Until { (Read-SharedJson $settingsPath).Profiles.Count -eq 2 }
    $templateState = Read-SharedJson $settingsPath
    $templateId = $templateState.ActiveProfileId
    $templateProfile = @($templateState.Profiles | Where-Object { $_.Id -eq $templateId })[0]
    if ($templateId -eq $profileId -or $templateProfile.Buttons.Count -ne 12 -or $templateProfile.Name -ne 'Musique et audio') { throw 'The profile template was not created as an independent twelve-key profile' }
    if (($templateState.KeyMap -join ',') -ne $originalCalibration) { throw 'Creating a profile template changed calibration' }
    if ($templateProfile.Buttons[0].Kind -ne 'Spotify' -or $templateProfile.Buttons[11].Kind -ne 'Profile' -or $templateProfile.Buttons[11].Target -ne 'next') { throw 'The template lost its dedicated playback or profile-navigation actions' }
    Select-ControlPanel $root 'ActionsTab'
    Invoke-Control (Find-Control $root 'UndoProfileButton')
    Wait-Until { (Read-SharedJson $settingsPath).Profiles.Count -eq 1 -and (Find-Control $root 'RedoProfileButton').Current.IsEnabled }
    Invoke-Control (Find-Control $root 'RedoProfileButton')
    Wait-Until { (Read-SharedJson $settingsPath).Profiles.Count -eq 2 -and (Read-SharedJson $settingsPath).ActiveProfileId -eq $templateId }
    Write-Host 'PASS templates: independent twelve-key profile, undo/redo and physical calibration preservation'

    $script:phase = 'execute profile navigation without launching another program'
    Invoke-Control (Find-Control $root 'DeckKey12')
    if (!(Find-Control $root 'ProfileTargetPicker')) { throw 'Profile-navigation settings are missing' }
    Select-ComboItem $root 'ProfileTargetPicker' 'Profil suivant' $replacement.Id
    Invoke-Control (Find-Control $root 'SaveActionButton')
    Invoke-Control (Find-Control $root 'TestActionButton')
    Wait-Until { (Read-SharedJson $settingsPath).ActiveProfileId -eq $profileId }
    if (((Read-SharedJson $settingsPath).KeyMap -join ',') -ne $originalCalibration) { throw 'Profile navigation changed calibration' }
    Select-ComboItem $root 'ProfilePicker' 'Musique et audio' $replacement.Id
    Wait-Until { (Read-SharedJson $settingsPath).ActiveProfileId -eq $templateId }
    $script:phase = 'show the profile overlay without taking focus'
    $overlay = $null
    Wait-Until { $script:overlay = Find-TopLevelById $replacement.Id 'DeckPilotProfileOverlay'; $null -ne $script:overlay } 8
    if ((Find-Control $overlay 'ProfileOverlayName').Current.Name -ne 'Musique et audio') { throw 'The overlay did not show the active profile name' }
    $overlayHandle = [IntPtr]::new($overlay.Current.NativeWindowHandle)
    $overlayStyle = [DeckPilotDragMouse]::GetWindowLong($overlayHandle, -20)
    if (($overlayStyle -band 0x08000020) -ne 0x08000020 -or [DeckPilotDragMouse]::GetForegroundWindow() -eq $overlayHandle) { throw 'The overlay intercepted focus or mouse input' }
    Write-Host 'PASS profile action: a deck key changes the active profile and the selector remains synchronized'
    Select-ControlPanel $root 'SettingsTab'
    $script:phase = 'validate exact colour selection and native palette cancellation'
    $background = (Find-Control $root 'ThemeBackgroundInput').GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
    $originalBackground = (Read-SharedJson $settingsPath).Theme.Background
    $background.SetValue('#ZZZZZZ')
    Invoke-Control (Find-Control $root 'ApplyThemeButton')
    Wait-Until { (Find-Control $root 'StatusText').Current.Name -like '*#RRGGBB*' }
    if ((Read-SharedJson $settingsPath).Theme.Background -ne $originalBackground) { throw 'Invalid colour changed saved settings' }
    $background.SetValue('#123456')
    Invoke-Control (Find-Control $root 'ApplyThemeButton')
    Wait-Until { (Read-SharedJson $settingsPath).Theme.Background -eq '#123456' }
    $background.SetValue($originalBackground)
    Invoke-Control (Find-Control $root 'ApplyThemeButton')
    Wait-Until { (Read-SharedJson $settingsPath).Theme.Background -eq $originalBackground }
    Invoke-Control (Show-InScroll $root (Find-Control $root 'ThemeBackgroundPaletteButton') 'SettingsScroll')
    $paletteCondition = [System.Windows.Automation.AndCondition]::new(
        [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ProcessIdProperty, $replacement.Id),
        [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ClassNameProperty, '#32770'))
    $palette = $null
    Wait-Until { $script:palette = [System.Windows.Automation.AutomationElement]::RootElement.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $paletteCondition); $null -ne $script:palette }
    Invoke-Control (Find-Control $palette '2')
    Wait-Until { $null -eq [System.Windows.Automation.AutomationElement]::RootElement.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $paletteCondition) }
    if ($background.Current.Value -ne $originalBackground -or (Read-SharedJson $settingsPath).Theme.Background -ne $originalBackground) { throw 'Cancelling the palette changed the colour' }
    Write-Host 'PASS custom colours: precise value persists, invalid code is rejected and cancelling the native picker preserves settings'
    $script:phase = 'save and preview a custom profile overlay position'
    $preferences = (Find-Control $root 'NotificationsExpander').GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern)
    if ($preferences.Current.ExpandCollapseState -eq [System.Windows.Automation.ExpandCollapseState]::Collapsed) { $preferences.Expand() }
    Select-ComboItem $root 'ProfileOverlayPositionPicker' 'Position personnalisée' $replacement.Id 'SettingsScroll'
    (Find-Control $root 'ProfileOverlayXSlider').GetCurrentPattern([System.Windows.Automation.RangeValuePattern]::Pattern).SetValue(35)
    (Find-Control $root 'ProfileOverlayYSlider').GetCurrentPattern([System.Windows.Automation.RangeValuePattern]::Pattern).SetValue(70)
    Invoke-Control (Show-InScroll $root (Find-Control $root 'ProfileOverlayPreviewButton') 'SettingsScroll')
    Wait-Until {
        $saved = Read-SharedJson $settingsPath
        $saved.ProfileOverlay.Position -eq 'Custom' -and $saved.ProfileOverlay.XPercent -eq 35 -and $saved.ProfileOverlay.YPercent -eq 70
    }
    Wait-Until { $script:overlay = Find-TopLevelById $replacement.Id 'DeckPilotProfileOverlay'; $null -ne $script:overlay } 8
    if ((Find-Control $overlay 'ProfileOverlayName').Current.Name -ne 'Musique et audio') { throw 'The custom overlay preview did not show the active profile' }
    Write-Host 'PASS profile overlay: active name, no focus capture and persistent custom placement'
    Select-ControlPanel $root 'ActionsTab'
    Select-ComboItem $root 'ProfileTargetPicker' 'Musique et audio' $replacement.Id
    Invoke-Control (Find-Control $root 'SaveActionButton')
    Invoke-Control (Find-Control $root 'TestActionButton')
    Wait-Until { (Find-Control $root 'DeckKey12').Current.ItemStatus -eq 'Action envoyée' -and (Find-Control $root 'TestActionButton').Current.IsEnabled }
    if ((Read-SharedJson $settingsPath).ActiveProfileId -ne $templateId) { throw 'A self-profile action changed the active profile' }
    Select-ComboItem $root 'ProfileTargetPicker' 'Profil suivant' $replacement.Id
    Invoke-Control (Find-Control $root 'SaveActionButton')
    Write-Host 'PASS profile self-reference: selecting the current profile finishes feedback and permits another action'

    $script:phase = 'save a custom key accent and retain it after changing selection'
    Invoke-Control (Find-Control $root 'DeckKey01')
    Select-ComboItem $root 'AccentPicker' 'Bleu' $replacement.Id
    Invoke-Control (Find-Control $root 'SaveActionButton')
    Wait-Until {
        $state = Read-SharedJson $settingsPath
        (@($state.Profiles | Where-Object { $_.Id -eq $templateId })[0]).Buttons[0].Accent -eq '#70A7E8'
    }
    Invoke-Control (Find-Control $root 'DeckKey02')
    Invoke-Control (Find-Control $root 'DeckKey01')
    $accentSelection = (Find-Control $root 'AccentPicker').GetCurrentPattern([System.Windows.Automation.SelectionPattern]::Pattern).Current.GetSelection()
    if ($accentSelection.Count -ne 1 -or $accentSelection[0].Current.Name -ne 'Bleu') { throw 'The accent picker lost its saved selection' }
    Write-Host 'PASS key appearance: accent persists and reloads when returning to the key'

    Select-ControlPanel $root 'ActionsTab'
    $script:phase = 'record a shortcut without running it'
    Invoke-Control (Find-Control $root 'DeckKey04')
    Invoke-Control (Find-ButtonLike $root 'Raccourci clavier')
    $record = Show-InScroll $root (Find-Control $root 'RecordShortcutButton') 'DeckEditorScroll'
    [void][DeckPilotDragMouse]::SetForegroundWindow($replacement.MainWindowHandle)
    $record.SetFocus()
    Invoke-Control $record
    Wait-Until { (Find-Control $root 'RecordShortcutButton').Current.ItemStatus -eq 'Enregistrement du raccourci en cours' }
    [System.Windows.Forms.SendKeys]::SendWait('^z')
    Wait-Until { (Find-Control $root 'RecordShortcutButton').Current.ItemStatus -eq '' }
    Invoke-Control (Find-Control $root 'SaveActionButton')
    Wait-Until {
        $state = Read-SharedJson $settingsPath
        $action = (@($state.Profiles | Where-Object { $_.Id -eq $templateId })[0]).Buttons[3]
        $action.Kind -eq 'Shortcut' -and $action.Key -eq 90 -and $action.Ctrl
    }
    if ((Read-SharedJson $settingsPath).Profiles.Count -ne 2) { throw 'Shortcut recording invoked profile undo' }
    Invoke-Control $record
    Wait-Until { (Find-Control $root 'RecordShortcutButton').Current.ItemStatus -eq 'Enregistrement du raccourci en cours' }
    [System.Windows.Forms.SendKeys]::SendWait('^+k')
    Wait-Until { (Find-Control $root 'RecordShortcutButton').Current.ItemStatus -eq '' }
    Invoke-Control (Find-Control $root 'SaveActionButton')
    Wait-Until {
        $state = Read-SharedJson $settingsPath
        $action = (@($state.Profiles | Where-Object { $_.Id -eq $templateId })[0]).Buttons[3]
        $action.Kind -eq 'Shortcut' -and $action.Key -eq 75 -and $action.Ctrl -and $action.Shift -and !$action.Alt -and !$action.Win
    }
    if ((Read-SharedJson $settingsPath).ActiveProfileId -ne $templateId) { throw 'Recording a shortcut unexpectedly changed the profile' }
    Write-Host 'PASS shortcut recorder: Ctrl+Z bypasses history, Ctrl+Shift+K captured without executing the configured action'

    $script:phase = 'copy, paste and clear a key using the keyboard'
    $sourceKey = Show-InScroll $root (Find-Control $root 'DeckKey04') 'DeckEditorScroll'
    [void][DeckPilotDragMouse]::SetForegroundWindow($replacement.MainWindowHandle)
    $sourceKey.SetFocus()
    [System.Windows.Forms.SendKeys]::SendWait('^c')
    Wait-Until { (Find-Control $root 'StatusText').Current.Name -like 'Touche copi*' }
    # Ordinary text editing must not replace DeckPilot's internal key clipboard.
    $label = Show-InScroll $root (Find-Control $root 'LabelEditor') 'DeckEditorScroll'
    $label.SetFocus()
    [System.Windows.Forms.SendKeys]::SendWait('^a^c')
    $destinationKey = Show-InScroll $root (Find-Control $root 'DeckKey05') 'DeckEditorScroll'
    Invoke-Control $destinationKey
    $destinationKey.SetFocus()
    [System.Windows.Forms.SendKeys]::SendWait('^v')
    Wait-Until {
        $state = Read-SharedJson $settingsPath
        $editedProfile = @($state.Profiles | Where-Object { $_.Id -eq $templateId })[0]
        ($editedProfile.Buttons[3] | ConvertTo-Json -Depth 10 -Compress) -ceq ($editedProfile.Buttons[4] | ConvertTo-Json -Depth 10 -Compress)
    }
    $destinationKey.SetFocus()
    [System.Windows.Forms.SendKeys]::SendWait('{DELETE}')
    Wait-Until {
        $state = Read-SharedJson $settingsPath
        (@($state.Profiles | Where-Object { $_.Id -eq $templateId })[0]).Buttons[4].Kind -eq 'Passthrough'
    }
    Invoke-Control (Find-Control $root 'UndoProfileButton')
    Wait-Until {
        $state = Read-SharedJson $settingsPath
        (@($state.Profiles | Where-Object { $_.Id -eq $templateId })[0]).Buttons[4].Kind -eq 'Shortcut'
    }
    if (((Read-SharedJson $settingsPath).KeyMap -join ',') -ne $originalCalibration) { throw 'Editing key actions changed calibration' }
    Write-Host 'PASS key clipboard: keyboard copy/paste, reset and undo preserve the source and calibration'

    Select-ControlPanel $root 'SettingsTab'
    $script:phase = 'persist reduced motion preference'
    $motionCheck = Show-InScroll $root (Find-Control $root 'ReduceMotionCheck') 'SettingsScroll'
    $motionCheck.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle()
    Wait-Until { (Read-SharedJson $settingsPath).ReduceMotion -eq $true }
    Write-Host 'PASS preferences: reduced motion setting is persisted'

    $script:phase = 'duplicate a profile with the maximum name length'
    $profileNameEditor = Show-InScroll $root (Find-Control $root 'ProfileName') 'SettingsScroll'
    $profileNameEditor.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue(('P' * 60))
    Invoke-Control (Find-ButtonLike $root 'Dupliquer')
    Wait-Until { (Read-SharedJson $settingsPath).Profiles.Count -eq 3 }
    $duplicateState = Read-SharedJson $settingsPath
    $duplicate = @($duplicateState.Profiles | Where-Object { $_.Id -eq $duplicateState.ActiveProfileId })[0]
    if ($duplicate.Name.Length -gt 60 -or !$duplicate.Name.EndsWith(' (copie)')) { throw 'Duplicating the maximum name produced an invalid profile' }
    Select-ControlPanel $root 'ActionsTab'
    Invoke-Control (Find-Control $root 'UndoProfileButton')
    Wait-Until { (Read-SharedJson $settingsPath).Profiles.Count -eq 2 }
    Write-Host 'PASS profile duplication: the maximum-length name remains valid and can be undone'

    Select-ControlPanel $root 'SettingsTab'
    foreach ($id in @('BoardDiagnosticExpander', 'ActivityExpander')) {
        (Find-Control $root $id).GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Collapse()
    }
    Select-ControlPanel $root 'AudioTab'
    (Find-Control $root 'SoundboardExpander').GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Collapse()
    Select-ControlPanel $root 'SettingsTab'
    $script:phase = 'capture the actual Windows interface'
    foreach ($id in @('BoardDiagnosticExpander', 'ProfilesExpander', 'ApplicationPreferences', 'ActivityExpander')) {
        $section = Find-Control $root $id
        if ($section) { $section.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Collapse() }
    }
    # Leave a clean, populated profile visible instead of the test configuration.
    $profilesSection = (Find-Control $root 'ProfilesExpander').GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern)
    $profilesSection.Expand()
    Select-ComboItem $root 'ProfileTemplatePicker' 'Musique et audio' $replacement.Id 'SettingsScroll'
    Invoke-Control (Find-Control $root 'AddTemplateButton')
    Wait-Until { (Read-SharedJson $settingsPath).Profiles.Count -eq 3 }
    $profilesSection.Collapse()
    Select-ControlPanel $root 'ActionsTab'
    Invoke-Control (Find-Control $root 'DeckKey02')
    $screen = [System.Windows.Forms.Screen]::PrimaryScreen.WorkingArea
    $transform.Resize([Math]::Max(960, [Math]::Min(1180, $screen.Width)), [Math]::Max(720, [Math]::Min(900, $screen.Height)))
    $transform.Move($screen.Left, $screen.Top)
    foreach ($id in @('DeckEditorScroll', 'SidebarScroll')) {
        $scroll = (Find-Control $root $id).GetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern)
        if ($scroll.Current.VerticallyScrollable) { $scroll.SetScrollPercent([System.Windows.Automation.ScrollPattern]::NoScroll, 0) }
    }
    [void][DeckPilotDragMouse]::SetForegroundWindow($replacement.MainWindowHandle)
    Start-Sleep -Milliseconds 700
    $bounds = $root.Current.BoundingRectangle
    $captureFolder = Join-Path (Get-Location) 'artifacts/ui'
    New-Item -ItemType Directory -Force $captureFolder | Out-Null
    $bitmap = [System.Drawing.Bitmap]::new([int]$bounds.Width, [int]$bounds.Height)
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
    try {
        $graphics.CopyFromScreen([int]$bounds.Left, [int]$bounds.Top, 0, 0, $bitmap.Size)
        $bitmap.Save((Join-Path $captureFolder 'DeckPilot.png'), [System.Drawing.Imaging.ImageFormat]::Png)
    }
    finally { $graphics.Dispose(); $bitmap.Dispose() }
    Write-Host 'PASS screenshot: actual running application captured to artifacts/ui/DeckPilot.png'
    # A second native capture makes the editor reviewable on smaller hosted desktops.
    $editorScroll = (Find-Control $root 'DeckEditorScroll').GetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern)
    if ($editorScroll.Current.VerticallyScrollable) { $editorScroll.SetScrollPercent([System.Windows.Automation.ScrollPattern]::NoScroll, 100) }
    Start-Sleep -Milliseconds 500
    $bitmap = [System.Drawing.Bitmap]::new([int]$bounds.Width, [int]$bounds.Height)
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
    try {
        $graphics.CopyFromScreen([int]$bounds.Left, [int]$bounds.Top, 0, 0, $bitmap.Size)
        $bitmap.Save((Join-Path $captureFolder 'DeckPilot-editor.png'), [System.Drawing.Imaging.ImageFormat]::Png)
    }
    finally { $graphics.Dispose(); $bitmap.Dispose() }

    $script:smokePassed = $true
    Write-Host 'PASS Windows UI and installed apps: twelve keys, vector templates, application catalog and persisted selection'
}
catch {
    $script:failureState = Read-TestState
    throw
}
finally {
    if (!$script:smokePassed) {
        $errorFile = Join-Path $stage 'error.txt'
        if (Test-Path $errorFile) {
            $detail = (Get-Content $errorFile -Raw).Replace('%','%25').Replace("`r",'%0D').Replace("`n",'%0A')
            Write-Host "::error title=Update helper::$detail"
        }
        Get-WinEvent -FilterHashtable @{ LogName = 'Application'; Id = @(1000,1026); StartTime = $testStarted } -ErrorAction SilentlyContinue |
            Where-Object { $_.Message -match 'DeckPilot' } | Select-Object -First 3 | ForEach-Object {
                $detail = $_.Message.Replace('%','%25').Replace("`r",'%0D').Replace("`n",'%0A')
                Write-Host "::error title=Windows application::$detail"
            }
    }
    if ($replacement -and !$replacement.HasExited) { Stop-Process -Id $replacement.Id -Force; $replacement.WaitForExit() }
    if ($worker -and !$worker.HasExited) { Stop-Process -Id $worker.Id -Force; $worker.WaitForExit() }
    if ($parent -and !$parent.HasExited) { Stop-Process -Id $parent.Id -Force; $parent.WaitForExit() }
    if ($splashProcess -and !$splashProcess.HasExited) { Stop-Process -Id $splashProcess.Id -Force; $splashProcess.WaitForExit() }
    if ($null -ne $existingSettings) { [IO.File]::WriteAllBytes($settingsPath, $existingSettings) }
    elseif (Test-Path $settingsPath) { Remove-Item $settingsPath }
    if ($null -ne $startupBefore) { Set-ItemProperty $startupKey DeckPilot $startupBefore }
    else { try { Remove-ItemProperty $startupKey DeckPilot -ErrorAction Stop } catch { } }
    if ($null -ne $preferenceBefore) { Set-ItemProperty 'HKCU:\Software\DeckPilot' StartupConfigured $preferenceBefore }
    else { try { Remove-ItemProperty 'HKCU:\Software\DeckPilot' StartupConfigured -ErrorAction Stop } catch { } }
    if ($null -ne $startupEnabledBefore) { Set-ItemProperty 'HKCU:\Software\DeckPilot' StartupEnabled $startupEnabledBefore }
    else { try { Remove-ItemProperty 'HKCU:\Software\DeckPilot' StartupEnabled -ErrorAction Stop } catch { } }
    Remove-Item $stage, $installed -Recurse -Force -ErrorAction SilentlyContinue
}
