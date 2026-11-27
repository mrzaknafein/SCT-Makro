$ErrorActionPreference = "Stop"

$ProjectDir = Split-Path -Parent $MyInvocation.MyCommand.Path
Write-Host "=== SCT Makro Structural Verification ==="

# 1. Sync & validate version.json against SCTMakro.cs
node (Join-Path $ProjectDir "scripts\push-github.mjs") --dry-run
if ($LASTEXITCODE -ne 0) { throw "push-github.mjs dry-run failed" }

$csText = [System.IO.File]::ReadAllText((Join-Path $ProjectDir "SCTMakro.cs"), [System.Text.Encoding]::UTF8)
$verJson = Get-Content (Join-Path $ProjectDir "version.json") -Raw -Encoding UTF8 | ConvertFrom-Json

if ($csText -notmatch ('APP_VERSION\s*=\s*"' + [regex]::Escape($verJson.version) + '"')) {
    throw "APP_VERSION mismatch between SCTMakro.cs and version.json"
}
if ($csText -notmatch ('APP_BUILD_ID\s*=\s*"' + [regex]::Escape($verJson.buildId) + '"')) {
    throw "APP_BUILD_ID mismatch between SCTMakro.cs and version.json"
}
Write-Host "[OK] Build ID & Version synchronized: v$($verJson.version) ($($verJson.buildId))"

# 2. Check no hardcoded GitHub PAT tokens leaked into tracked files
$trackedFiles = @("SCTMakro.cs", "app.manifest", "version.json", "build.ps1", "build.bat", "RULES.md", "README.md", "scripts\push-github.mjs", "scripts\apply_logo.py")
foreach ($rel in $trackedFiles) {
    $full = Join-Path $ProjectDir $rel
    if (Test-Path $full) {
        $content = [System.IO.File]::ReadAllText($full, [System.Text.Encoding]::UTF8)
        if ($content -match "ghp_[A-Za-z0-9_]{20,}|github_pat_[A-Za-z0-9_]{20,}") {
            throw "SECURITY VIOLATION: GitHub token detected inside tracked file: $rel"
        }
    }
}
Write-Host "[OK] Zero secrets in tracked repository files"

# 3. Compile standalone SCTMakro.exe
& (Join-Path $ProjectDir "build.ps1")
if ($LASTEXITCODE -ne 0) { throw "build.ps1 failed" }

# 4. Run built-in headless --selftest assertions
$exePath = Join-Path $ProjectDir "SCTMakro.exe"
$pinfo = New-Object System.Diagnostics.ProcessStartInfo
$pinfo.FileName = $exePath
$pinfo.Arguments = "--selftest"
$pinfo.UseShellExecute = $false
$pinfo.RedirectStandardOutput = $true
$pinfo.RedirectStandardError = $true
$pinfo.CreateNoWindow = $true
$proc = [System.Diagnostics.Process]::Start($pinfo)
$stdout = $proc.StandardOutput.ReadToEnd()
$stderr = $proc.StandardError.ReadToEnd()
$proc.WaitForExit(15000)

if ($stdout) { Write-Host $stdout.Trim() }
if ($stderr) { Write-Host $stderr.Trim() }
if ($proc.ExitCode -ne 0) {
    throw "SCTMakro.exe --selftest failed with exit code $($proc.ExitCode)"
}

Write-Host "=== ALL VERIFICATION CHECKS PASSED ==="
