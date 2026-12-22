# Runs every automated check that needs no microphone or network.
#
#   run-all.ps1              all of them; the last one opens a small test window and types
#                            into it: leave the keyboard and mouse alone for that minute
#   run-all.ps1 -Unattended  without that one
#
# The recorded speech is not in git: the check that needs it is skipped where there is none.
param([switch] $Unattended)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$checks = @(
    @{ Name = 'Settings, dictionary and correction learning'; Project = 'SettingsSmoke' },
    @{ Name = 'Recording: the microphone, its failures and limits'; Project = 'RecordingSmoke' },
    @{ Name = 'A dictation, from the key press to the text'; Project = 'DictationSmoke' },
    @{ Name = 'The window around a dictation'; Project = 'StartSmoke' },
    @{ Name = 'The window, the panel and the dictionary card, on a desktop nobody sees'; Project = 'WindowSmoke' },
    @{ Name = 'Recognised text and revisions'; Project = 'TranscriptSmoke' },
    @{ Name = 'Streaming into the field, with and without a dictionary'; Project = 'StreamingSmoke' },
    @{ Name = 'Insertion into editors with habits of their own'; Project = 'InsertionSmoke' },
    @{ Name = 'Shortcuts, including Ctrl+Win and Right Ctrl'; Project = 'HotkeySmoke' },
    @{ Name = 'Signed updates, staging and downloads'; Project = 'UpdateSmoke' },
    @{ Name = 'Files of the additional models'; Project = 'ModelSmoke' },
    @{ Name = 'The streaming engine on recorded speech'; Project = 'EngineSmoke'; Needs = 'russian-synthetic-qa.wav' },
    @{ Name = 'Packaging leaves a mistyped folder alone'; Script = 'PackageFolder.ps1' },
    @{ Name = 'Word effects drawn off screen'; Project = 'EffectsOverlay'; Arguments = 'EffectsOverlay/artifacts' },
    @{ Name = 'Insertion into a real text field'; Project = 'DesktopSmoke'; Arguments = '--insertion'; Attended = $true }
)
$failed = @()
foreach ($check in $checks) {
    if (($Unattended -and $check.Attended) -or ($check.Needs -and -not (Test-Path $check.Needs))) {
        Write-Host "== Skipped: $($check.Name)" -ForegroundColor DarkGray
        continue
    }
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
