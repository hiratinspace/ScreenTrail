<#
.SYNOPSIS
    The second half of the demo recording: opens ScreenTrail's window, walks the sessions list (the note and
    its screenshots), Settings, and then shows the note as the demo PSA received it. Best effort: a control
    that cannot be found is logged and skipped, so the recording always continues.
#>
param(
    [Parameter(Mandatory)][string]$AppDir,
    [Parameter(Mandatory)][string]$BackendUrl,
    [Parameter(Mandatory)][string]$Log
)

Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, WindowsBase

function Say([string]$Text) {
    Write-Host "tour: $Text"
    [IO.File]::AppendAllText($Log, "tour: $Text`r`n", (New-Object Text.UTF8Encoding $false))
}

$root = [Windows.Automation.AutomationElement]::RootElement
$tree = [Windows.Automation.TreeScope]

function Find-ByName($Scope, [string]$Name, [int]$Seconds = 10) {
    $condition = New-Object Windows.Automation.PropertyCondition ([Windows.Automation.AutomationElement]::NameProperty), $Name
    $deadline = (Get-Date).AddSeconds($Seconds)
    do {
        $found = $Scope.FindFirst($tree::Descendants, $condition)
        if ($found) { return $found }
        Start-Sleep -Milliseconds 500
    } while ((Get-Date) -lt $deadline)
    return $null
}

function Invoke-Element($Element) {
    foreach ($pattern in @([Windows.Automation.InvokePattern]::Pattern, [Windows.Automation.SelectionItemPattern]::Pattern, [Windows.Automation.TogglePattern]::Pattern)) {
        $p = $null
        if ($Element.TryGetCurrentPattern($pattern, [ref]$p)) {
            switch ($pattern.ProgrammaticName) {
                { $_ -like '*Invoke*' } { $p.Invoke(); return $true }
                { $_ -like '*SelectionItem*' } { $p.Select(); return $true }
                { $_ -like '*Toggle*' } { $p.Toggle(); return $true }
            }
        }
    }
    return $false
}

function Click-Name($Scope, [string]$Name, [int]$Hold = 6) {
    $el = Find-ByName $Scope $Name 8
    if (-not $el) { Say "no '$Name' found, skipped"; return $false }
    $ok = Invoke-Element $el
    Say "clicked '$Name' ($ok)"
    Start-Sleep -Seconds $Hold
    return $ok
}

# A start without --background asks the running UI for its window.
Start-Process -FilePath (Join-Path $AppDir 'ScreenTrail.UI.exe') -WorkingDirectory $AppDir | Out-Null
$window = $null
$deadline = (Get-Date).AddSeconds(20)
while (-not $window -and (Get-Date) -lt $deadline) {
    foreach ($w in $root.FindAll($tree::Children, [Windows.Automation.Condition]::TrueCondition)) {
        if ($w.Current.ProcessId -and (Get-Process -Id $w.Current.ProcessId -ErrorAction SilentlyContinue).ProcessName -eq 'ScreenTrail.UI' -and $w.Current.BoundingRectangle.Width -gt 400) { $window = $w; break }
    }
    if (-not $window) { Start-Sleep -Milliseconds 500 }
}
if (-not $window) { Say 'the ScreenTrail window did not open'; return }
Say "window open: '$($window.Current.Name)'"
try {
    $wp = $null
    if ($window.TryGetCurrentPattern([Windows.Automation.WindowPattern]::Pattern, [ref]$wp)) { $wp.SetWindowVisualState([Windows.Automation.WindowVisualState]::Maximized) }
} catch { }
$window.SetFocus()
Start-Sleep -Seconds 8

# The session list and the latest session's note with its screenshots.
$null = Click-Name $window 'All sessions' 5
$items = $window.FindAll($tree::Descendants, (New-Object Windows.Automation.PropertyCondition ([Windows.Automation.AutomationElement]::ControlTypeProperty), ([Windows.Automation.ControlType]::ListItem)))
Say "$($items.Count) list item(s) visible"
if ($items.Count -gt 0) {
    $null = Invoke-Element $items[0]
    Say 'opened the first session'
    Start-Sleep -Seconds 12
    # Scroll the note pane, slowly, so the screenshots come into view.
    Add-Type -AssemblyName System.Windows.Forms
    for ($i = 0; $i -lt 6; $i++) { [System.Windows.Forms.SendKeys]::SendWait('{PGDN}'); Start-Sleep -Seconds 3 }
    for ($i = 0; $i -lt 6; $i++) { [System.Windows.Forms.SendKeys]::SendWait('{PGUP}') }
    Start-Sleep -Seconds 3
}

$null = Click-Name $window 'Settings' 8
$null = Click-Name $window 'Keyboard shortcuts' 6
$null = Click-Name $window 'All sessions' 4

# The note as the demo PSA received it.
$edge = "${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe"
if (Test-Path -LiteralPath $edge) {
    $p = Start-Process -FilePath $edge -ArgumentList @('--new-window', '--start-maximized', '--no-first-run', "$BackendUrl/dev/demo-psa/tickets/48213") -PassThru
    Say 'showing the demo ticket in Edge'
    Start-Sleep -Seconds 15
    try { Get-Process msedge -ErrorAction SilentlyContinue | Where-Object { $_.MainWindowTitle -like '*48213*' } | ForEach-Object { $_.CloseMainWindow() | Out-Null } } catch { }
}
Say 'done'
