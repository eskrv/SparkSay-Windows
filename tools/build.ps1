$ErrorActionPreference = 'Stop'
Set-Location (Split-Path $PSScriptRoot -Parent)
if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { throw "Requires .NET 10 SDK. Do not install automatically." }
if (-not (Get-Command cargo -ErrorAction SilentlyContinue)) { throw "Requires Rust x64 MSVC toolchain. Do not install automatically." }
cargo build --manifest-path vendor/tinyasr/Cargo.toml --release --locked --features c-api --lib
if ($LASTEXITCODE -ne 0) { throw "TinyASR compilation failed" }
if (-not (Test-Path vendor/tinyasr/target/release/tinyasr.dll)) { throw "TinyASR DLL not found" }
dotnet build app/SparkSay.Windows.csproj -c Debug
if ($LASTEXITCODE -ne 0) { throw "WPF build failed" }
dotnet build launcher/SparkSay.Launcher.csproj -c Release
if ($LASTEXITCODE -ne 0) { throw "Starter build failed" }
Copy-Item launcher/bin/Release/net48/SparkSay.exe SparkSay.exe -Force
Write-Host 'Start SparkSay.exe in the repository root: it rebuilds and runs the current code.'
