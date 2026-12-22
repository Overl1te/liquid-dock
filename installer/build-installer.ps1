[CmdletBinding()]
param([string]$Compiler = 'C:\Program Files (x86)\Inno Setup 6\ISCC.exe')
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$release = Join-Path $root 'dist\release-v2.1-overl1te.2'
$zip = Join-Path $root 'dist\LiquidDock-v2.1-overl1te.2.zip'
$expected = 'D3C2F22EE78AD5245A2066BB8E3042098CE4754F6DE11751B7D4118EDF83A750'
if ((Get-FileHash -LiteralPath (Join-Path $release 'LiquidDock.exe')).Hash -ne $expected) { throw 'Release EXE hash mismatch.' }
Add-Type -AssemblyName System.IO.Compression.FileSystem
$archive = [IO.Compression.ZipFile]::OpenRead($zip)
try {
    $files = Get-ChildItem -LiteralPath $release -File -Recurse
    $entries = @($archive.Entries | Where-Object { $_.Name })
    if ($entries.Count -ne $files.Count) { throw 'Release ZIP and source file count differ.' }
    $sha = [Security.Cryptography.SHA256]::Create()
    try {
        foreach ($file in $files) {
            $relative = $file.FullName.Substring($release.Length+1).Replace('\','/')
            $entry = $entries | Where-Object { $_.FullName.Replace('\','/') -ceq $relative }
            if (!$entry) { throw "ZIP entry missing: $relative" }
            $stream = $entry.Open()
            try { $hashed = [BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-','') } finally { $stream.Dispose() }
            if ($hashed -ne (Get-FileHash -LiteralPath $file.FullName).Hash) { throw "ZIP payload mismatch: $relative" }
        }
    } finally { $sha.Dispose() }
} finally { $archive.Dispose() }
if (!(Test-Path -LiteralPath $Compiler)) { throw 'Install Inno Setup 6 from the official website or specify -Compiler.' }
if ((Get-AuthenticodeSignature -LiteralPath $Compiler).Status -ne 'Valid') { throw 'Inno Setup compiler signature is not valid.' }
& $Compiler (Join-Path $PSScriptRoot 'LiquidDock.iss')
if ($LASTEXITCODE -ne 0) { throw "Installer build failed: $LASTEXITCODE" }
Get-FileHash (Join-Path $root 'dist\LiquidDock-Setup-v2.1-overl1te.2.exe')
