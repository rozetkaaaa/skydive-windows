param(
    [Parameter(Mandatory = $true)]
    [string]$Version,
    [string]$RepoSlug = "rozetkaaaa/skydive-windows",
    [switch]$SkipTests
)

$ErrorActionPreference = "Stop"
$repoDir = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$relDir  = Join-Path $env:TEMP ("skydive_release_v" + $Version)

# 1. Build clean x64 binary
Push-Location $repoDir
try {
    cmd /c "Build_Skydive.bat"
    if ($LASTEXITCODE -ne 0) { throw "Build_Skydive.bat failed" }

    # 2. Run CLI verification gates unless skipped
    if (-not $SkipTests) {
        $env:DESKDIVE_ALLOW_CLI_TESTS = "1"
        foreach ($flag in @("--test-v17", "--test-kb-local", "--test-v16", "--test-v15", "--test-v14", "--test-v13", "--test-v12-gates", "--test-v11-gates", "--test-v10-gates", "--test-ux")) {
            & (Join-Path $repoDir "DeskDiveTray.exe") $flag
            if ($LASTEXITCODE -ne 0) { throw "Gate suite failed: $flag" }
        }
    }

    # 3. Package release assets outside git tree
    if (Test-Path $relDir) { Remove-Item $relDir -Recurse -Force }
    New-Item -ItemType Directory -Path $relDir -Force | Out-Null
    $zipStage = Join-Path $relDir "_zip_stage"
    New-Item -ItemType Directory -Path $zipStage -Force | Out-Null

    foreach ($asset in @("DeskDiveTray.exe", "DeskDiveTray.exe.config")) {
        Copy-Item (Join-Path $repoDir $asset) (Join-Path $relDir $asset) -Force
        Copy-Item (Join-Path $repoDir $asset) $zipStage -Force
    }
    foreach ($doc in @("Launch_DeskDive.bat", "skydive_asr_sidecar.py", "README.md", "LICENSE")) {
        Copy-Item (Join-Path $repoDir $doc) $zipStage -Force
    }

    $zipName = "Skydive-v" + $Version + "-win-x64.zip"
    $zipPath = Join-Path $relDir $zipName
    Compress-Archive -Path (Join-Path $zipStage "*") -DestinationPath $zipPath -CompressionLevel Optimal -Force
    Remove-Item $zipStage -Recurse -Force

    # Remove untracked build outputs from repo root before git commit/audit
    Remove-Item (Join-Path $repoDir "DeskDiveTray.exe") -Force -ErrorAction SilentlyContinue
    Remove-Item (Join-Path $repoDir "DeskDiveTray.exe.config") -Force -ErrorAction SilentlyContinue
    Remove-Item (Join-Path $repoDir "DeskDiveTray.pdb") -Force -ErrorAction SilentlyContinue

    # 4. Stamp Worker manifest + run full sanitization audit
    powershell -ExecutionPolicy Bypass -File (Join-Path $repoDir "scripts\stamp_worker_release.ps1") -ReleaseDir $relDir -Version $Version
    if ($LASTEXITCODE -ne 0) { throw "stamp_worker_release.ps1 failed" }

    powershell -ExecutionPolicy Bypass -File (Join-Path $repoDir "scripts\sanitize_audit.ps1") -RootDir $repoDir
    if ($LASTEXITCODE -ne 0) { throw "sanitize_audit.ps1 failed" }

    # 5. Commit & push source changes + publish GitHub Release
    git add -A
    $pending = git status --porcelain
    if ($pending) {
        git commit -m ("Release Skydive v" + $Version)
    }
    git push origin main

    $tag = "v" + $Version
    gh release create $tag `
        (Join-Path $relDir "DeskDiveTray.exe") `
        (Join-Path $relDir "DeskDiveTray.exe.config") `
        $zipPath `
        (Join-Path $relDir "SHA256SUMS.txt") `
        --repo $RepoSlug `
        --title ("Skydive " + $tag + " — Windows 11 x64") `
        --generate-notes
    if ($LASTEXITCODE -ne 0) { throw "gh release create failed" }

    Write-Host ("PUBLISH_RELEASE_OK tag=" + $tag + " assets=" + $relDir)
} finally {
    Pop-Location
}
