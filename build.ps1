$ErrorActionPreference = "Stop"

$ProjectDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$CscPath = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $CscPath)) {
    $CscPath = "C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe"
}
if (-not (Test-Path $CscPath)) {
    throw "csc.exe not found in .NET Framework 4.x directories."
}

$SourcePath = Join-Path $ProjectDir "SCTMakro.cs"
$ManifestPath = Join-Path $ProjectDir "app.manifest"
$IconPath = Join-Path $ProjectDir "assets\app.ico"
$LogoPngPath = Join-Path $ProjectDir "assets\logo.png"
$OutputExe = Join-Path $ProjectDir "SCTMakro.exe"

if (-not (Test-Path $SourcePath)) { throw "Missing source file: $SourcePath" }
if (-not (Test-Path $ManifestPath)) { throw "Missing manifest file: $ManifestPath" }
if (-not (Test-Path $IconPath)) { throw "Missing icon file: $IconPath" }
if (-not (Test-Path $LogoPngPath)) { throw "Missing logo PNG file: $LogoPngPath" }

# Enforce UTF-8 with BOM on SCTMakro.cs so csc.exe preserves Turkish UI strings cleanly
$utf8Bom = New-Object System.Text.UTF8Encoding($true)
$srcContent = [System.IO.File]::ReadAllText($SourcePath, [System.Text.Encoding]::UTF8)
[System.IO.File]::WriteAllText($SourcePath, $srcContent, $utf8Bom)

# Stop running SCTMakro instance if active before overwriting binary
$running = Get-Process -Name "SCTMakro" -ErrorAction SilentlyContinue
if ($running) {
    Write-Host "Stopping running SCTMakro.exe before rebuild..."
    $running | Stop-Process -Force
    Start-Sleep -Milliseconds 500
}

Write-Host "Compiling standalone SCTMakro.exe via .NET Framework csc.exe..."
$cscArgs = @(
    "/nologo",
    "/optimize+",
    "/codepage:65001",
    "/utf8output",
    "/target:winexe",
    "/platform:anycpu",
    "/out:`"$OutputExe`"",
    "/win32icon:`"$IconPath`"",
    "/win32manifest:`"$ManifestPath`"",
    "/resource:`"$IconPath`",sctmakro.app.ico",
    "/resource:`"$LogoPngPath`",sctmakro.logo.png",
    "/r:System.dll,System.Core.dll,System.Drawing.dll,System.Windows.Forms.dll",
    "`"$SourcePath`""
)

& $CscPath @cscArgs
if ($LASTEXITCODE -ne 0) {
    throw "Compilation failed with exit code $LASTEXITCODE"
}

Write-Host "Build succeeded: $OutputExe"
Get-Item $OutputExe | Select-Object Name, Length, LastWriteTime
