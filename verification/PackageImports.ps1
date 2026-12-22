# A packaged folder must bring every library its programs need: a computer it is unpacked on
# may have nothing but Windows. Reads the import tables of all its .dll and .exe files and
# fails when an imported library is neither beside the file that asks for it nor a part of Windows.
# The one exception is whisper.cpp: it needs Microsoft's Visual C++ package, and SparkSay asks the
# user to install it (app/VisualCpp.cs).
#
#   PackageImports.ps1 -Package release\SparkSay-1.2.0
param([Parameter(Mandatory)] [string] $Package)
$ErrorActionPreference = 'Stop'
$Package = (Resolve-Path -LiteralPath $Package).ProviderPath

# The names in the import and delay-load import tables of a 64-bit or 32-bit PE file.
function Get-Imports([string] $path) {
    $bytes = [IO.File]::ReadAllBytes($path)
    if ($bytes.Length -lt 0x40 -or $bytes[0] -ne 0x4D -or $bytes[1] -ne 0x5A) { return }
    $pe = [BitConverter]::ToInt32($bytes, 0x3C)
    $sectionCount = [BitConverter]::ToUInt16($bytes, $pe + 6)
    $optional = $pe + 24
    $sections = $optional + [BitConverter]::ToUInt16($bytes, $pe + 20)
    # The table directory starts later in the 64-bit header.
    $tables = $optional + $(if ([BitConverter]::ToUInt16($bytes, $optional) -eq 0x20B) { 112 } else { 96 })
    $toOffset = {
        param([uint32] $address)
        for ($i = 0; $i -lt $sectionCount; $i++) {
            $section = $sections + 40 * $i
            $start = [BitConverter]::ToUInt32($bytes, $section + 12)
            $size = [Math]::Max([BitConverter]::ToUInt32($bytes, $section + 8), [BitConverter]::ToUInt32($bytes, $section + 16))
            if ($address -ge $start -and $address -lt $start + $size) {
                return [int]($address - $start + [BitConverter]::ToUInt32($bytes, $section + 20))
            }
        }
        throw "$path has a damaged import table."
    }
    # Table number, length of its records, where a record keeps the address of the name.
    foreach ($table in @(@(1, 20, 12), @(13, 32, 4))) {
        $address = [BitConverter]::ToUInt32($bytes, $tables + 8 * $table[0])
        if ($address -eq 0) { continue }
        for ($record = & $toOffset $address; ; $record += $table[1]) {
            $name = [BitConverter]::ToUInt32($bytes, $record + $table[2])
            if ($name -eq 0) { break }
            $from = & $toOffset $name
            $to = [Array]::IndexOf($bytes, [byte]0, $from)
            [Text.Encoding]::ASCII.GetString($bytes, $from, $to - $from)
        }
    }
}

# System32 also holds what other installers put there, the Visual C++ libraries first of all,
# so the file itself has to say it belongs to Windows.
$known = @{}
function Test-Windows([string] $name) {
    if ($name -match '^(api|ext)-ms-') { return $true }
    if (-not $known.ContainsKey($name)) {
        $file = Join-Path ([Environment]::SystemDirectory) $name
        $known[$name] = (Test-Path -LiteralPath $file) -and
            [Diagnostics.FileVersionInfo]::GetVersionInfo($file).ProductName -match 'Windows|\.NET Framework'
    }
    $known[$name]
}

$whisper = '^app\\runtimes\\win-x64\\(whisper|ggml[\w-]*)\.dll$'
$visualCpp = '^(vcruntime140|vcruntime140_1|msvcp140|vcomp140)\.dll$'
$checked = 0
$missing = @()
foreach ($file in Get-ChildItem -LiteralPath $Package -Recurse -File | Where-Object { $_.Extension -in '.dll', '.exe' }) {
    $names = @(Get-Imports $file.FullName | Sort-Object -Unique)
    if ($names.Count -gt 0) { $checked++ }
    $path = $file.FullName.Substring($Package.Length + 1)
    foreach ($name in $names) {
        if ($path -match $whisper -and $name -match $visualCpp) { continue }
        if (-not (Test-Path -LiteralPath (Join-Path $file.DirectoryName $name)) -and -not (Test-Windows $name)) {
            $missing += "$path needs $name"
        }
    }
}
if ($checked -eq 0) { Write-Host "FAIL  no programs or libraries in $Package"; exit 1 }
if ($missing.Count -gt 0) {
    Write-Host "FAIL  $($missing.Count) imports are neither beside the file that asks for them nor part of Windows:"
    $missing | ForEach-Object { Write-Host "      $_" }
    exit 1
}
Write-Host "PASS  all imports of $checked files are in the package or in Windows (Whisper also needs the Visual C++ package)"
exit 0
