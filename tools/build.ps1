$ErrorActionPreference = 'Stop'
Set-Location (Split-Path $PSScriptRoot -Parent)
if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { throw "Requires .NET 10 SDK. Do not install automatically." }
if (-not (Get-Command cargo -ErrorAction SilentlyContinue)) { throw "Requires Rust x64 MSVC toolchain. Do not install automatically." }
# Builds the recognition engine too, if its source is newer than its library.
dotnet build app/SparkSay.Windows.csproj -c Debug
if ($LASTEXITCODE -ne 0) { throw "WPF build failed" }
dotnet build launcher/SparkSay.Launcher.csproj -c Release
if ($LASTEXITCODE -ne 0) { throw "Starter build failed" }
Copy-Item launcher/bin/Release/net48/SparkSay.exe SparkSay.exe -Force
Write-Host 'Start SparkSay.exe in the repository root: it rebuilds and runs the current code.'
