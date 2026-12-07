# Builds the folder people unpack and run:
#
#   SparkSay.exe   starts the program
#   app\           the program: SparkSay itself and the libraries it uses
#   app\models\    the base model, copied to the data folder on first start
#   app\runtime\   its own copy of .NET, in the standard layout (host, shared frameworks)
#   Licenses\      licence texts, including LICENSE and THIRD-PARTY.md
#
#   package.ps1 -Output release\SparkSay-1.2.0               a release folder
#   package.ps1 -Output release\SparkSay-1.2.0 -Zip           also the download and update archives
#
# Nothing has to be installed: app\SparkSay.exe looks for .NET only in app\runtime,
# never in the system, so the copy behaves the same on every computer.
param(
    [Parameter(Mandatory)] [string] $Output,
    [ValidateSet('Release', 'Debug')] [string] $Configuration = 'Release',
    [switch] $Zip
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$Output = [IO.Path]::GetFullPath((Join-Path $repo $Output))
if (Test-Path $Output) { Remove-Item $Output -Recurse -Force }
$app = Join-Path $Output 'app'

# The program, without .NET itself. Other processors' libraries are dropped.
dotnet publish (Join-Path $repo 'app/SparkSay.Windows.csproj') -c $Configuration -r win-x64 --self-contained false -o $app `
    -p:DebugType=none -p:DebugSymbols=false -p:SatelliteResourceLanguages=ru `
    -p:AppHostDotNetSearch=AppRelative -p:AppHostRelativeDotNet=runtime --nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'Publishing the application failed.' }
foreach ($other in 'win-arm64', 'win-x86') {
    $path = Join-Path $app "runtimes/$other"
    if (Test-Path $path) { Remove-Item $path -Recurse -Force }
}

# .NET, copied from this computer's installation: the newest 10.0 runtime with its desktop part.
$dotnet = Split-Path (Get-Command dotnet).Source -Parent
function Newest($folder) {
    Get-ChildItem $folder -Directory | Where-Object { $_.Name -match '^10\.0\.\d+$' } |
        Sort-Object { [version]$_.Name } | Select-Object -Last 1
}
$core = Newest (Join-Path $dotnet 'shared/Microsoft.NETCore.App')
$desktop = Newest (Join-Path $dotnet 'shared/Microsoft.WindowsDesktop.App')
$fxr = Newest (Join-Path $dotnet 'host/fxr')
if (-not $core -or -not $desktop -or -not $fxr -or $core.Name -ne $desktop.Name) { throw 'Matching .NET 10 runtimes are not installed.' }
$runtime = Join-Path $app 'runtime'
foreach ($part in @(@($fxr, 'host/fxr'), @($core, 'shared/Microsoft.NETCore.App'), @($desktop, 'shared/Microsoft.WindowsDesktop.App'))) {
    $target = Join-Path $runtime $part[1]
    New-Item -ItemType Directory -Force $target | Out-Null
    Copy-Item $part[0].FullName $target -Recurse
}
# Translations of .NET's own messages: only Russian is kept (English is built in).
Get-ChildItem (Join-Path $runtime "shared/Microsoft.WindowsDesktop.App/$($desktop.Name)") -Directory |
    Where-Object { $_.Name -ne 'ru' } | Remove-Item -Recurse -Force

# The base model, so dictation works right after unpacking. Taken from this computer's
# data folder or downloaded from the pinned TinyASR revision; either way checked by SHA-256.
$models = Join-Path $app 'models'
New-Item -ItemType Directory -Force $models | Out-Null
$source = 'https://raw.githubusercontent.com/dkaraush/tinyasr/5144cc9dc6251fc6f451d59f3431e1664ab07fc3/models/'
foreach ($model in @(
        @('en-ru-uk.tzf', '78ab8bfdf294829dcc804ec9403283bb9ce4e69483ea59812c49ea5934b7ee69'),
        @('silero_vad.onnx', 'f6f4407b41e05e277e7f5cfd9b9ae957b1dfe763c6076a934734c0b448e09b31'))) {
    $target = Join-Path $models $model[0]
    $local = Join-Path $env:LOCALAPPDATA "SparkSay/Models/$($model[0])"
    if ((Test-Path $local) -and (Get-FileHash $local -Algorithm SHA256).Hash -eq $model[1]) {
        Copy-Item $local $target
    } else {
        $gz = "$target.gz"
        Invoke-WebRequest "$source$($model[0]).gz" -OutFile $gz -UseBasicParsing
        $in = [IO.File]::OpenRead($gz); $out = [IO.File]::Create($target)
        try { $unzip = New-Object IO.Compression.GZipStream($in, [IO.Compression.CompressionMode]::Decompress); $unzip.CopyTo($out) }
        finally { $out.Dispose(); $in.Dispose() }
        Remove-Item $gz
    }
    if ((Get-FileHash $target -Algorithm SHA256).Hash -ne $model[1]) { throw "$($model[0]) does not match its pinned hash." }
}

# The starter at the top of the folder.
$launcher = Join-Path $repo 'launcher'
dotnet build (Join-Path $launcher 'SparkSay.Launcher.csproj') -c Release --nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'Building the starter failed.' }
Copy-Item (Join-Path $launcher 'bin/Release/net48/SparkSay.exe') $Output

$licenses = Join-Path $Output 'Licenses'
Copy-Item (Join-Path $repo 'Licenses') $licenses -Recurse
Copy-Item (Join-Path $repo 'LICENSE'), (Join-Path $repo 'THIRD-PARTY.md') $licenses

$check = Start-Process (Join-Path $Output 'SparkSay.exe') -ArgumentList '--self-test' -Wait -PassThru
if ($check.ExitCode -ne 0) { throw "Self-test failed with exit code $($check.ExitCode)." }

if ($Zip) {
    # Windows' own tar writes standard ZIP entry names (forward slashes).
    function New-Zip($folder, $archive, $entries) {
        if (Test-Path $archive) { Remove-Item $archive }
        & (Join-Path $env:SystemRoot 'System32\tar.exe') -a -c -f $archive -C $folder @entries
        if ($LASTEXITCODE -ne 0) { throw "Packing $archive failed." }
    }
    $name = Split-Path $Output -Leaf
    $parent = Split-Path $Output -Parent
    # The archive people download.
    $download = Join-Path $parent "$name-Windows-x64.zip"
    New-Zip $Output $download @('SparkSay.exe', 'app', 'Licenses')
    # The archive the built-in updater installs. Versions 1.0.0-1.1.0 accept a package
    # only with SparkSay.dll at the top, so this copy carries one; it is never loaded.
    $staging = Join-Path $parent "$name-update"
    if (Test-Path $staging) { Remove-Item $staging -Recurse -Force }
    Copy-Item $Output $staging -Recurse
    Copy-Item (Join-Path $app 'SparkSay.dll') $staging
    # Installed copies already have the model in the data folder: updates stay small.
    Remove-Item (Join-Path $staging 'app/models') -Recurse -Force
    $update = Join-Path $parent "$name-Windows-x64-update.zip"
    New-Zip $staging $update @('SparkSay.exe', 'SparkSay.dll', 'app', 'Licenses')
    Remove-Item $staging -Recurse -Force
    Write-Host "Download: $download"
    Write-Host "Update:   $update"
}
Write-Host "Ready: $Output"
