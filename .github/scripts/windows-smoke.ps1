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
if (-not $window -or -not (Find $window 'LoginEmail')) { throw 'The sign-in page never appeared.' }
$handle = $app.MainWindowHandle
[Win]::SetForegroundWindow($handle) | Out-Null

# Desktop width (two columns), then a phone-like width (one column).
[Win]::MoveWindow($handle, 0, 0, 1400, 900, $true) | Out-Null; Start-Sleep -Seconds 4; Alive
Shot '1-sign-in-desktop' $handle
[Win]::MoveWindow($handle, 0, 0, 430, 900, $true) | Out-Null; Start-Sleep -Seconds 4; Alive
Shot '2-sign-in-narrow' $handle
[Win]::MoveWindow($handle, 0, 0, 1400, 900, $true) | Out-Null; Start-Sleep -Seconds 3

$window = [System.Windows.Automation.AutomationElement]::FromHandle($handle)
foreach ($pair in @(@('LoginEmail', 'ci-smoke-no-account@example.com'), @('LoginPassword', 'NotARealPassw0rd'))) {
    $field = Find $window $pair[0]
    if (-not $field) { throw "Field $($pair[0]) not found." }
    $field.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($pair[1])
}
# The arrow button is a ContentView, which UI Automation may not list; its "Sign in" text is clickable too.
$button = Find $window 'LoginButton'
if (-not $button) {
    $named = New-Object System.Windows.Automation.PropertyCondition ([System.Windows.Automation.AutomationElement]::NameProperty), 'Sign in'
    $button = $window.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $named)
}
if (-not $button) { throw 'Sign in button not found.' }
$rect = $button.Current.BoundingRectangle
[Win]::SetForegroundWindow($handle) | Out-Null
[Win]::Click([int]($rect.X + $rect.Width / 2), [int]($rect.Y + $rect.Height / 2))

$answered = $false
for ($i = 0; $i -lt 40; $i++) {
    Start-Sleep -Seconds 2; Alive
    if (HasText $window 'Invalid email or password') { $answered = $true; break }
    if (HasText $window 'Cannot reach TravelPlanner') { Shot '3-after-sign-in' $handle; throw 'The app could not reach the deployed API.' }
}
Shot '3-after-sign-in' $handle
if (-not $answered) { throw 'No answer from the deployed API.' }
Write-Host 'The deployed API answered the sign-in: Invalid email or password.'
Stop-Process -Id $app.Id
Write-Host 'Windows smoke test passed.'
