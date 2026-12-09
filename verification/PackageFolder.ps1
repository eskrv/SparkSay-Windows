# tools/package.ps1 replaces the folder named by -Output. A mistyped name must not erase
# anything that is not an earlier package: this check gives it such folders and looks at
# what is left. The build tools are hidden from the script, so it stops before building.
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$id = [Guid]::NewGuid().ToString('N')
$stray = "release\package-check-$id-stray"        # in release, but not a package
$outside = "verification\package-check-$id"       # looks like a package, but not in release
$earlier = "release\package-check-$id-earlier"    # an earlier package
$failed = @()
function Run($output) {
    $start = New-Object Diagnostics.ProcessStartInfo (Get-Process -Id $PID).Path
    $start.Arguments = "-NoProfile -ExecutionPolicy Bypass -File `"$repo\tools\package.ps1`" -Output `"$output`""
    $start.UseShellExecute = $false
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    # No dotnet on the path: a run that gets past the folder check fails at once.
    $start.EnvironmentVariables['PATH'] = Join-Path $env:SystemRoot 'System32'
    $process = [Diagnostics.Process]::Start($start)
    $text = $process.StandardOutput.ReadToEnd() + $process.StandardError.ReadToEnd()
    $process.WaitForExit()
    @{ Code = $process.ExitCode; Text = $text }
}
function Check($ok, $label) {
    if ($ok) { Write-Host "PASS $label" } else { Write-Host "FAIL $label" -ForegroundColor Red; $script:failed += $label }
}
try {
    foreach ($folder in $stray, $outside, $earlier) { New-Item -ItemType Directory -Force (Join-Path $repo $folder) | Out-Null }
    Set-Content (Join-Path $repo "$stray\notes.txt") 'kept'
    New-Item -ItemType Directory (Join-Path $repo "$outside\app") | Out-Null
    Set-Content (Join-Path $repo "$outside\SparkSay.exe") 'kept'
    New-Item -ItemType Directory (Join-Path $repo "$earlier\app") | Out-Null
    Set-Content (Join-Path $repo "$earlier\app\old.txt") 'replaced'

    $run = Run $stray
    Check ($run.Code -ne 0 -and (Test-Path (Join-Path $repo "$stray\notes.txt"))) 'a folder in release that is not a package is left alone'
    $run = Run $outside
    Check ($run.Code -ne 0 -and (Test-Path (Join-Path $repo "$outside\SparkSay.exe"))) 'a folder outside release is left alone'
    $run = Run $earlier
    Check ($run.Code -ne 0 -and -not (Test-Path (Join-Path $repo "$earlier\app\old.txt"))) 'an earlier package in release is replaced'
}
finally {
    foreach ($folder in $stray, $outside, $earlier) {
        $path = Join-Path $repo $folder
        if (Test-Path $path) { Remove-Item $path -Recurse -Force }
    }
}
if ($failed.Count -ne 0) { exit 1 }
Write-Host 'Package folder: PASS'
exit 0
