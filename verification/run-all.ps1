# Runs every automated check that needs no microphone or network.
# The insertion check opens a small test window and types into it: leave the
# keyboard and mouse alone for the minute it takes.
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$checks = @(
    @{ Name = 'Settings, dictionary and correction learning'; Project = 'SettingsSmoke' },
    @{ Name = 'Recognised text and revisions'; Project = 'TranscriptSmoke' },
    @{ Name = 'Streaming into the field, with and without a dictionary'; Project = 'StreamingSmoke' },
    @{ Name = 'Shortcuts, including Ctrl+Win and Right Ctrl'; Project = 'HotkeySmoke' },
    @{ Name = 'Signed updates, staging and downloads'; Project = 'UpdateSmoke' },
    @{ Name = 'Packaging leaves a mistyped folder alone'; Script = 'PackageFolder.ps1' },
    @{ Name = 'Word effects drawn off screen'; Project = 'EffectsOverlay'; Arguments = 'EffectsOverlay/artifacts' },
    @{ Name = 'Clipboard fallback rules'; Project = 'DesktopSmoke'; Arguments = '--fallback-policy' },
    @{ Name = 'Insertion into a real text field'; Project = 'DesktopSmoke'; Arguments = '--insertion' }
)
$failed = @()
foreach ($check in $checks) {
    Write-Host "== $($check.Name)" -ForegroundColor Cyan
    if ($check.Script) {
        & (Join-Path $PSScriptRoot $check.Script)
    } else {
        $arguments = @('run', '--project', $check.Project, '-v', 'q')
        if ($check.Arguments) { $arguments += '--'; $arguments += $check.Arguments }
        & dotnet @arguments
    }
    if ($LASTEXITCODE -ne 0) { $failed += $check.Name; Write-Host "FAILED: $($check.Name)" -ForegroundColor Red }
}
if ($failed.Count -eq 0) { Write-Host "`nAll checks passed." -ForegroundColor Green; exit 0 }
Write-Host "`nFailed: $($failed -join '; ')" -ForegroundColor Red
exit 1
