# Windows smoke test for the MAUI app (run by .github/workflows/app-smoke-tests.yml from TravelPlanner/).
# Starts the unpackaged Debug build, checks it keeps running, signs in with an address that has no account (the
# deployed API must answer "Invalid email or password."), and saves screenshots at a phone-like and a desktop width.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing
Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class Win {
    [DllImport("user32.dll")] public static extern bool MoveWindow(IntPtr h, int x, int y, int w, int ht, bool repaint);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int command);
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern void mouse_event(uint flags, uint dx, uint dy, uint data, UIntPtr extra);
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    public static void Click(int x, int y) { SetCursorPos(x, y); mouse_event(2, 0, 0, 0, UIntPtr.Zero); mouse_event(4, 0, 0, 0, UIntPtr.Zero); }
}
'@
[Win]::SetProcessDPIAware() | Out-Null
$out = Join-Path $PWD 'windows-smoke'
New-Item -ItemType Directory -Force $out | Out-Null
$exe = Get-ChildItem -Recurse -Filter 'TravelPlanner.Maui.exe' TravelPlanner.Maui/bin | Select-Object -First 1
if (-not $exe) { throw 'The Windows app was not built.' }
Write-Host "Starting $($exe.FullName)"
$app = Start-Process -FilePath $exe.FullName -PassThru

function Shot($name, $handle) {
    $rect = [System.Windows.Automation.AutomationElement]::FromHandle($handle).Current.BoundingRectangle
    $bitmap = New-Object System.Drawing.Bitmap ([int]$rect.Width), ([int]$rect.Height)
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
    $graphics.CopyFromScreen([int]$rect.X, [int]$rect.Y, 0, 0, $bitmap.Size)
    $bitmap.Save((Join-Path $out "$name.png"))
    $graphics.Dispose(); $bitmap.Dispose()
}
function Find($root, $automationId) {
    $condition = New-Object System.Windows.Automation.PropertyCondition ([System.Windows.Automation.AutomationElement]::AutomationIdProperty), $automationId
    $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
}
function HasText($root, $text) {
    $all = $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)
    foreach ($element in $all) { if ($element.Current.Name -like "*$text*") { return $true } }
    return $false
}
function Texts($root) {
    $all = $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)
    Write-Host 'Window texts:'
    $all | ForEach-Object { $_.Current.Name } | Where-Object { $_ } | Sort-Object -Unique | Select-Object -First 50 | ForEach-Object { Write-Host "  $_" }
}
function Alive { $app.Refresh(); if ($app.HasExited) { throw "The app exited (code $($app.ExitCode))." } }

# Wait for the main window and the sign-in page.
$window = $null
for ($i = 0; $i -lt 60; $i++) {
    Start-Sleep -Seconds 2; Alive
    if ($app.MainWindowHandle -ne 0) {
        $window = [System.Windows.Automation.AutomationElement]::FromHandle($app.MainWindowHandle)
        if (Find $window 'LoginEmail') { break }
    }
}
if (-not $window -or -not (Find $window 'LoginEmail')) { if ($window) { Texts $window }; throw 'The sign-in page never appeared.' }
$handle = $app.MainWindowHandle
[Win]::SetForegroundWindow($handle) | Out-Null
# The app opens maximized; restore it (SW_RESTORE) so the sizes below apply.
[Win]::ShowWindow($handle, 9) | Out-Null; Start-Sleep -Seconds 1

# Desktop width (two columns), then a phone-like width (one column).
[Win]::MoveWindow($handle, 0, 0, 1400, 900, $true) | Out-Null; Start-Sleep -Seconds 4; Alive
Shot '1-sign-in-desktop' $handle
[Win]::MoveWindow($handle, 0, 0, 430, 900, $true) | Out-Null; Start-Sleep -Seconds 4; Alive
Shot '2-sign-in-narrow' $handle
[Win]::MoveWindow($handle, 0, 0, 1400, 900, $true) | Out-Null; Start-Sleep -Seconds 3

# Type like a user: focus each field and send key presses (UI Automation's SetValue bypasses MAUI's password box).
Add-Type -AssemblyName System.Windows.Forms
$window = [System.Windows.Automation.AutomationElement]::FromHandle($handle)
foreach ($pair in @(@('LoginEmail', 'ci-smoke-no-account@example.com'), @('LoginPassword', 'NotARealPassw0rd'))) {
    $field = Find $window $pair[0]
    if (-not $field) { throw "Field $($pair[0]) not found." }
    [Win]::SetForegroundWindow($handle) | Out-Null
    $field.SetFocus()
    Start-Sleep -Milliseconds 400
    [System.Windows.Forms.SendKeys]::SendWait($pair[1])
    Start-Sleep -Milliseconds 400
}
$typed = (Find $window 'LoginEmail').GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).Current.Value
Write-Host "Email field now holds: $typed"
# Enter in the password field signs in (its ReturnCommand), as it does for a user.
[System.Windows.Forms.SendKeys]::SendWait('{ENTER}')

$answered = $false
for ($i = 0; $i -lt 40; $i++) {
    Start-Sleep -Seconds 2; Alive
    if (HasText $window 'Invalid email or password') { $answered = $true; break }
    if (HasText $window 'Cannot reach Triply') { Shot '3-after-sign-in' $handle; throw 'The app could not reach the deployed API.' }
}
Shot '3-after-sign-in' $handle
if (-not $answered) { Texts $window; throw 'No answer from the deployed API.' }
Write-Host 'The deployed API answered the sign-in: Invalid email or password.'
Stop-Process -Id $app.Id
Write-Host 'Windows smoke test passed.'
