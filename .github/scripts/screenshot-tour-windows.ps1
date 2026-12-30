# Screenshot tour of the Windows app (run by .github/workflows/screenshots.yml from TravelPlanner/).
# Starts the Debug build in demo mode (TRAVELPLANNER_DEMO=1: signed in as a sample traveller, sample trips, no API),
# visits every page and saves a desktop-sized screenshot of each, in the light theme and, when the build has the
# Appearance setting, in the dark theme too. Pages are reached the way a user reaches them, by their buttons.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing, System.Windows.Forms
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
    public static void Wheel(int x, int y, int clicks) { SetCursorPos(x, y); mouse_event(0x800, 0, 0, (uint)(clicks * 120), UIntPtr.Zero); }
}
'@
[Win]::SetProcessDPIAware() | Out-Null
$out = Join-Path $PWD 'screenshots/windows'
New-Item -ItemType Directory -Force $out | Out-Null
$exe = Get-ChildItem -Recurse -Filter 'TravelPlanner.Maui.exe' TravelPlanner.Maui/bin | Select-Object -First 1
if (-not $exe) { throw 'The Windows app was not built.' }
$env:TRAVELPLANNER_DEMO = '1'
$app = Start-Process -FilePath $exe.FullName -PassThru
$jpeg = [System.Drawing.Imaging.ImageCodecInfo]::GetImageEncoders() | Where-Object { $_.MimeType -eq 'image/jpeg' }
$quality = New-Object System.Drawing.Imaging.EncoderParameters 1
$quality.Param[0] = New-Object System.Drawing.Imaging.EncoderParameter ([System.Drawing.Imaging.Encoder]::Quality), 80L

function Alive { $app.Refresh(); if ($app.HasExited) { throw "The app exited (code $($app.ExitCode))." } }
function Window { [System.Windows.Automation.AutomationElement]::FromHandle($app.MainWindowHandle) }
# A tapped Border may only show in UI Automation under its SemanticProperties.Description, so it has a name too.
$names = @{ LisbonCard = 'Lisbon'; SettingsButton = 'Settings'; OpenTripVersionsButton = 'Plan history' }
function Find($automationId) {
    $window = Window
    $condition = New-Object System.Windows.Automation.PropertyCondition ([System.Windows.Automation.AutomationElement]::AutomationIdProperty), $automationId
    $found = $window.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
    if (-not $found -and $names.ContainsKey($automationId)) {
        $byName = New-Object System.Windows.Automation.PropertyCondition ([System.Windows.Automation.AutomationElement]::NameProperty), $names[$automationId]
        $found = $window.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $byName)
    }
    $found
}
function WaitFor($automationId, $seconds = 20) {
    for ($i = 0; $i -lt $seconds * 2; $i++) { Alive; $e = Find $automationId; if ($e) { return $e }; Start-Sleep -Milliseconds 500 }
    Write-Host "  (not found: $automationId)"; return $null
}
function Shot($name) {
    Start-Sleep -Seconds 2
    $rect = (Window).Current.BoundingRectangle
    $bitmap = New-Object System.Drawing.Bitmap ([int]$rect.Width), ([int]$rect.Height)
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
    $graphics.CopyFromScreen([int]$rect.X, [int]$rect.Y, 0, 0, $bitmap.Size)
    $bitmap.Save((Join-Path $out "$name.jpg"), $jpeg, $quality)
    $graphics.Dispose(); $bitmap.Dispose()
    Write-Host "  saved $name"
}
# Buttons are invoked; anything else (a tapped card or tile) gets a real click in its middle.
function Tap($automationId) {
    try { return (TapOnce $automationId) } catch { Write-Host "  (tap failed: ${automationId}: $($_.Exception.Message))"; return $false }
}
function TapOnce($automationId) {
    $e = WaitFor $automationId
    if (-not $e) { return $false }
    [Win]::SetForegroundWindow($app.MainWindowHandle) | Out-Null
    $invoke = $null
    if ($e.TryGetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern, [ref]$invoke)) { $invoke.Invoke() }
    else {
        # Scroll it into the window first (the page scrolls; the wheel goes to the middle of the window). An element
        # far below has no position yet (NaN), so that means scroll down too.
        $w = (Window).Current.BoundingRectangle
        $visible = $false
        # The page's scroll view, found from the element: scrolled by UI Automation, or by the wheel if it has none.
        $walker = [System.Windows.Automation.TreeWalker]::ControlViewWalker
        $scroller = $null; $parent = $walker.GetParent($e)
        while ($parent) {
            $pattern = $null
            if ($parent.TryGetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern, [ref]$pattern) -and $pattern.Current.VerticallyScrollable) { $scroller = $pattern; break }
            $parent = $walker.GetParent($parent)
        }
        for ($i = 0; $i -lt 30; $i++) {
            $r = $e.Current.BoundingRectangle
            $known = -not ([double]::IsNaN($r.Y) -or [double]::IsInfinity($r.Y) -or $r.Height -le 0)
            if ($known -and $r.Y + $r.Height / 2 -lt $w.Y + $w.Height - 20 -and $r.Y -gt $w.Y + 40) { $visible = $true; break }
            $up = $known -and $r.Y -le $w.Y + 40
            # A page at a time while it is far away (no position yet), a little at a time once it is close; the
            # wheel when there is no scroll pattern, or for the second half of the tries.
            if ($scroller -and $i -lt 15) {
                $step = if ($up) { [System.Windows.Automation.ScrollAmount]::SmallDecrement }
                        elseif ($known) { [System.Windows.Automation.ScrollAmount]::SmallIncrement }
                        else { [System.Windows.Automation.ScrollAmount]::LargeIncrement }
                try { $scroller.ScrollVertical($step) } catch { $scroller = $null }
            } else {
                [Win]::Wheel([int]($w.X + $w.Width / 2), [int]($w.Y + $w.Height / 2), $(if ($up) { 3 } else { -3 }))
            }
            Start-Sleep -Milliseconds 400
            $e = Find $automationId
            if (-not $e) { return $false }
        }
        if (-not $visible) { Write-Host "  (could not scroll to: $automationId)"; return $false }
        [Win]::Click([int]($r.X + $r.Width / 2), [int]($r.Y + $r.Height / 2))
    }
    Start-Sleep -Seconds 2
    return $true
}
function TypeInto($automationId, $text) {
    $e = WaitFor $automationId
    if (-not $e) { return }
    [Win]::SetForegroundWindow($app.MainWindowHandle) | Out-Null
    $e.SetFocus(); Start-Sleep -Milliseconds 300
    [System.Windows.Forms.SendKeys]::SendWait($text); Start-Sleep -Milliseconds 300
}

# Every signed-in page, then the sign-in pages after Sign out. $theme names the files.
function Tour($theme) {
    Write-Host "Tour: $theme"
    if (-not (WaitFor 'TripList' 60)) { throw 'My Trips never appeared.' }
    Shot "01-my-trips-$theme"
    # Lisbon: the sample trip with a plan, so the trip page shows its tabs.
    if (Tap 'LisbonCard') {
        WaitFor 'TripTitle' | Out-Null
        Shot "02-trip-plan-$theme"
        foreach ($tab in @(@('TravelTab', '03-trip-travel'), @('BudgetTab', '04-trip-budget'), @('FriendsTab', '05-trip-friends'))) {
            if (Tap $tab[0]) { Shot "$($tab[1])-$theme" }
        }
        Tap 'PlanTab' | Out-Null
        if (Tap 'EditTripButton') { WaitFor 'EditBackButton' | Out-Null; Shot "06-edit-trip-$theme"; Tap 'EditBackButton' | Out-Null }
        if (Tap 'OpenTripVersionsButton') { WaitFor 'TripVersionsBackButton' | Out-Null; Shot "07-plan-history-$theme"; Tap 'TripVersionsBackButton' | Out-Null }
        Tap 'TripBackButton' | Out-Null
    }
    if (Tap 'NewTripButton') { WaitFor 'BackToTripsButton' | Out-Null; Shot "08-new-trip-$theme"; Tap 'BackToTripsButton' | Out-Null }
    if (Tap 'SettingsButton') { WaitFor 'SettingsBackButton' | Out-Null; Shot "09-settings-$theme"; Tap 'SettingsBackButton' | Out-Null }
    if (Tap 'SignOutButton') {
        if (WaitFor 'LoginEmail') {
            Shot "10-sign-in-$theme"
            if (Tap 'GoToRegisterButton') { Shot "11-create-account-$theme"; Tap 'GoToLoginButton' | Out-Null }
            if (Tap 'ForgotPasswordButton') { Shot "12-forgot-password-$theme"; Tap 'ForgotBackToLoginButton' | Out-Null }
            # Any email and password sign the demo traveller in again.
            TypeInto 'LoginEmail' 'demo@triply.example'
            TypeInto 'LoginPassword' 'Demo-passw0rd'
            [System.Windows.Forms.SendKeys]::SendWait('{ENTER}')
            if (-not (WaitFor 'TripList' 15)) { Tap 'LoginButton' | Out-Null; WaitFor 'TripList' 30 | Out-Null }
        }
    }
}

for ($i = 0; $i -lt 60 -and $app.MainWindowHandle -eq 0; $i++) { Start-Sleep -Seconds 2; Alive }
$handle = $app.MainWindowHandle
[Win]::SetForegroundWindow($handle) | Out-Null
[Win]::ShowWindow($handle, 9) | Out-Null; Start-Sleep -Seconds 1
# As large as the runner's screen allows (wide enough for two columns): everything clicked must be on the screen.
$area = [System.Windows.Forms.Screen]::PrimaryScreen.WorkingArea
$width = [Math]::Min(1400, $area.Width); $height = [Math]::Min(900, $area.Height)
Write-Host "Screen $($area.Width)x$($area.Height), window ${width}x${height}"
[Win]::MoveWindow($handle, $area.X, $area.Y, $width, $height, $true) | Out-Null; Start-Sleep -Seconds 3

Tour 'light'
# The Appearance setting (only in builds that have it): Dark, then the same tour.
if ((WaitFor 'TripList' 30) -and (Tap 'SettingsButton') -and (WaitFor 'AppearanceDark' 10)) {
    Tap 'AppearanceDark' | Out-Null
    Shot '09-settings-dark-chosen'
    Tap 'SettingsBackButton' | Out-Null
    Tour 'dark'
} else { Write-Host 'No Appearance setting found: light only.'; Shot 'zz-no-appearance' }
Stop-Process -Id $app.Id -ErrorAction SilentlyContinue
Write-Host "Screenshots: $((Get-ChildItem $out).Count)"
