# Updates a real copy of an earlier release to the published version and watches it happen:
# the earlier copy is started, has to offer the new version, its update button is pressed,
# and the new version has to come up from %LOCALAPPDATA%\SparkSay\Versions with the
# settings, the journal and the statistics as they were.
#
#   LiveUpdate.ps1 -From release\old\SparkSay-1.2.0 -To 1.2.1
#
# Run it once the feed of the new version is published. It needs the network and the
# published release, so it is not part of run-all.ps1. -From is an unpacked release folder,
# 1.2.0 or later (the window's elements are found by their 1.2.0 names).
#
# Nothing here is a sandbox: the program works with this computer's own data folder, and
# the new version stays installed in Versions afterwards. SparkSay must not be running; it
# is closed again at the end. A version newer than -From that is already installed would
# simply take over when the earlier copy starts: -RemoveInstalled removes such versions
# from Versions first.
param(
    [Parameter(Mandatory)] [string] $From,
    [Parameter(Mandatory)] [version] $To,
    [switch] $RemoveInstalled
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
$automation = [System.Windows.Automation.AutomationElement]
$repo = Split-Path $PSScriptRoot -Parent
if (-not [IO.Path]::IsPathRooted($From)) { $From = Join-Path $repo $From }
$From = [IO.Path]::GetFullPath($From).TrimEnd('\')
$data = Join-Path $env:LOCALAPPDATA 'SparkSay'
$versions = Join-Path $data 'Versions'
$marker = Join-Path $versions 'current.txt'
$installed = Join-Path $versions "$To"
$launcher = Join-Path $From 'SparkSay.exe'
$application = Join-Path $From 'app\SparkSay.exe'
$failed = 0

function Check($ok, $what) {
    if ($ok) { Write-Host "PASS $what" } else { Write-Host "FAIL $what" -ForegroundColor Red; $script:failed++ }
}
function Get-Release($file) {
    $v = (Get-Item -LiteralPath $file).VersionInfo
    New-Object version $v.FileMajorPart, $v.FileMinorPart, $v.FileBuildPart
}
# The application of one copy (its app\SparkSay.exe), once its window is there.
function Wait-Copy($folder, $seconds) {
    $exe = Join-Path $folder 'app\SparkSay.exe'
    $until = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $until) {
        $found = Get-Process SparkSay -ErrorAction SilentlyContinue |
            Where-Object { $_.Path -eq $exe -and $_.MainWindowHandle -ne 0 } | Select-Object -First 1
        if ($found) { return $found }
        Start-Sleep -Milliseconds 400
    }
}
function Get-Window($process) {
    $own = New-Object System.Windows.Automation.PropertyCondition($automation::ProcessIdProperty, [int]$process.Id)
    $automation::RootElement.FindFirst([System.Windows.Automation.TreeScope]::Children, $own)
}
# A named element of the window (the x:Name from MainWindow.xaml), or nothing.
function Find-Part($window, $name) {
    try {
        $named = New-Object System.Windows.Automation.PropertyCondition($automation::AutomationIdProperty, $name)
        $window.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $named)
    } catch { }
}
function Get-Text($window, $name) {
    $part = Find-Part $window $name
    if ($part) { try { $part.Current.Name } catch { } }
}
function Wait-Text($window, $name, $pattern, $seconds) {
    $until = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $until) {
        $text = Get-Text $window $name
        if ($text -match $pattern) { return $text }
        Start-Sleep -Milliseconds 400
    }
}
function Push-Button($window, $name) {
    $until = (Get-Date).AddSeconds(5)
    do {
        $part = Find-Part $window $name
        if ($part) {
            $part.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
            return $true
        }
        Start-Sleep -Milliseconds 300
    } while ((Get-Date) -lt $until)
    $false
}
# Closes the copies this check starts: the earlier folder and the versions installed from it.
function Stop-Copies {
    $mine = {
        $_.Path -and ($_.Path.StartsWith($From + '\', [StringComparison]::OrdinalIgnoreCase) -or
            $_.Path.StartsWith($versions + '\', [StringComparison]::OrdinalIgnoreCase))
    }
    Get-Process SparkSay -ErrorAction SilentlyContinue | Where-Object $mine | Stop-Process -Force
    $until = (Get-Date).AddSeconds(15)
    while ((Get-Process SparkSay -ErrorAction SilentlyContinue | Where-Object $mine) -and (Get-Date) -lt $until) {
        Start-Sleep -Milliseconds 300
    }
}
function Get-Kept {
    $kept = @{}
    foreach ($name in 'history.json', 'statistics.json') {
        $file = Join-Path $data $name
        if (Test-Path -LiteralPath $file) { $kept[$name] = (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash }
    }
    $kept
}
# Every setting with its value. A new version may add settings; it must not change these.
function Get-Settings {
    $values = @{}
    $file = Join-Path $data 'settings.json'
    if (Test-Path -LiteralPath $file) {
        (Get-Content -LiteralPath $file -Raw -Encoding UTF8 | ConvertFrom-Json).PSObject.Properties |
            ForEach-Object { $values[$_.Name] = ConvertTo-Json $_.Value -Depth 20 -Compress }
    }
    $values
}

if (-not (Test-Path -LiteralPath $launcher) -or -not (Test-Path -LiteralPath $application)) {
    throw "$From is not an unpacked release folder (SparkSay.exe and app\SparkSay.exe)."
}
$earlier = Get-Release $application
if ($earlier -ge $To) { throw "The copy in $From is ${earlier}: it has to be older than $To." }
if (Get-Process SparkSay -ErrorAction SilentlyContinue) { throw 'SparkSay is running: close it first (Exit in its tray menu).' }
$newer = @(Get-ChildItem -LiteralPath $versions -Directory -ErrorAction SilentlyContinue |
    Where-Object { $v = $null; [version]::TryParse($_.Name, [ref]$v) -and $v -gt $earlier })
if ($newer) {
    if (-not $RemoveInstalled) {
        throw "Version $($newer.Name -join ', ') is installed in $versions, and the copy of $earlier would hand over to it instead of updating. Pass -RemoveInstalled to remove it first."
    }
    $newer | Remove-Item -Recurse -Force
    Write-Host "Removed the installed $($newer.Name -join ', ')."
}
# A mark left for a version that is not installed any more.
$active = $null
if ((Test-Path -LiteralPath $marker) -and [version]::TryParse((Get-Content -LiteralPath $marker -Raw).Trim(), [ref]$active) `
        -and $active -gt $earlier -and -not (Test-Path -LiteralPath (Join-Path $versions "$active"))) {
    Remove-Item -LiteralPath $marker
}

function Test-Update {
    $keptBefore = Get-Kept
    $settingsBefore = Get-Settings
    $version = '(?<![\d.])' + [regex]::Escape("$To") + '(?![\d.])'

    Start-Process -FilePath $launcher
    $old = Wait-Copy $From 40
    Check ([bool]$old) "the copy of $earlier starts and shows its window"
    if (-not $old) { return }
    $window = Get-Window $old

    # With "check at startup" on, the copy offers the update by itself; otherwise it is asked.
    $offer = Wait-Text $window 'UpdateBannerText' '\d' 30
    if (-not $offer -and (Push-Button $window 'NavSettings') -and (Push-Button $window 'UpdateButton')) {
        $offer = Wait-Text $window 'UpdateBannerText' '\d' 40
    }
    Check ($offer -match $version) "it offers ${To}: '$offer'"
    if ($offer -notmatch $version) { return }

    $pressed = Get-Date
    if (-not (Push-Button $window 'UpdateBannerInstall')) { Check $false 'the update button is there'; return }
    $note = ''
    while (-not $old.HasExited -and ((Get-Date) - $pressed).TotalMinutes -lt 20) {
        Start-Sleep -Milliseconds 400
        $now = Get-Text $window 'UpdateBannerNote'
        if ($now -and $now -ne $note) {
            $note = $now
            Write-Host ("     {0,5:N1} s  {1}" -f ((Get-Date) - $pressed).TotalSeconds, $note)
        }
        # The button is disabled while the update runs. Enabled again, with the copy still
        # there, it has given up, and the note says why.
        $button = Find-Part $window 'UpdateBannerInstall'
        $enabled = $false
        if ($button) { try { $enabled = $button.Current.IsEnabled } catch { } }
        if ($enabled -and ((Get-Date) - $pressed).TotalSeconds -gt 3) { break }
    }
    $left = $old.WaitForExit(20000)
    Check $left "the copy of $earlier downloads the update, installs it and leaves"
    if (-not $left) { Write-Host "     it says: $note"; return }

    $new = Wait-Copy $installed 60
    $seconds = [int]((Get-Date) - $pressed).TotalSeconds
    Check ([bool]$new) "version $To comes up from $installed, $seconds s after the button"
    if (-not $new) { return }
    $window = Get-Window $new
    Check ((Get-Release $new.Path) -eq $To) "the running program is $To"
    $shown = Wait-Text $window 'SidebarVersion' $version 15
    Check ([bool]$shown) "its window says so: '$shown'"
    $until = (Get-Date).AddSeconds(10)
    do {
        $recorded = if (Test-Path -LiteralPath $marker) { (Get-Content -LiteralPath $marker -Raw).Trim() } else { '' }
        if ($recorded -eq "$To") { break }
        Start-Sleep -Milliseconds 300
    } while ((Get-Date) -lt $until)
    Check ($recorded -eq "$To") "the active version is recorded as $To"
    $until = (Get-Date).AddSeconds(15)
    do {
        $packages = @(Get-ChildItem -LiteralPath (Join-Path $data 'Updates') -File -Recurse -ErrorAction SilentlyContinue)
        if (-not $packages) { break }
        Start-Sleep -Milliseconds 500
    } while ((Get-Date) -lt $until)
    Check (-not $packages) 'the downloaded archive is removed'

    $keptAfter = Get-Kept
    Check (-not ($keptBefore.Keys | Where-Object { $keptBefore[$_] -ne $keptAfter[$_] })) 'the journal and the statistics are untouched'
    $settingsAfter = Get-Settings
    $changed = @($settingsBefore.Keys | Where-Object { $settingsBefore[$_] -ne $settingsAfter[$_] })
    Check (-not $changed) "every setting kept its value$(if ($changed) { ' (changed: ' + ($changed -join ', ') + ')' })"
    $login = (Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name SparkSay -ErrorAction SilentlyContinue).SparkSay
    if ($login) {
        $target = if ($login -match '^"([^"]+)"') { $Matches[1] } else { $login }
        Check (Test-Path -LiteralPath $target) "the login entry points at a program that exists: $target"
    }
    # Newer versions start SparkSay at sign-in from a Task Scheduler task of the user's own.
    $sid = [System.Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    $task = Get-ScheduledTask -TaskName "SparkSay $sid" -ErrorAction SilentlyContinue
    if ($task) {
        $target = $task.Actions[0].Execute
        Check (Test-Path -LiteralPath $target) "the sign-in task points at a program that exists: $target"
    }

    # The new version reads the same feed. After its own check the version line gains
    # a remark after a comma ("SparkSay X, ...") and no update is offered.
    Check ((Push-Button $window 'NavSettings') -and (Push-Button $window 'UpdateButton')) "version $To is asked to look for updates"
    $latest = Wait-Text $window 'SidebarVersion' ('^SparkSay ' + [regex]::Escape("$To") + ',') 40
    Check ([bool]$latest -and -not (Get-Text $window 'UpdateBannerText')) "it finds nothing newer: '$latest'"

    # Started from the earlier folder again (an old shortcut), the installed version runs.
    Stop-Copies
    Start-Process -FilePath $launcher
    Check ([bool](Wait-Copy $installed 40)) "started from the folder of $earlier again, $To runs instead"
}

try { Test-Update } finally { Stop-Copies }
if ($failed) { Write-Host "Failed: $failed" -ForegroundColor Red; exit 1 }
Write-Host "The update from $earlier to $To works. $To stays installed in $versions; SparkSay is closed."
exit 0
