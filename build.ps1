$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { throw "Requires .NET 10 SDK. Do not install automatically." }
if (-not (Get-Command cargo -ErrorAction SilentlyContinue)) { throw "Requires Rust x64 MSVC toolchain. Do not install automatically." }
cargo build --manifest-path vendor/tinyasr/Cargo.toml --release --locked --features c-api --lib
if ($LASTEXITCODE -ne 0) { throw "TinyASR compilation failed" }
if (-not (Test-Path vendor/tinyasr/target/release/tinyasr.dll)) { throw "TinyASR DLL not found" }
dotnet build app/SparkSay.Windows.csproj -c Release
if ($LASTEXITCODE -ne 0) { throw "WPF build failed" }
Write-Host 'Launch app/bin/Release/net10.0-windows/win-x64/SparkSay.exe'
