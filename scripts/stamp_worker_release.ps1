param(
    [Parameter(Mandatory = $true)]
    [string]$ReleaseDir,
    [string]$WorkerPath = "",
    [string]$Version = "11.0.0",
    [string]$PublishedAt = (Get-Date).ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ")
)

$ErrorActionPreference = "Stop"
if ([string]::IsNullOrWhiteSpace($WorkerPath)) {
    $WorkerPath = Join-Path (Resolve-Path (Join-Path $PSScriptRoot "..")).Path "cloudflare-worker\worker.js"
}

function Get-AssetInfo([string]$dir, [string]$fileName) {
    $full = Join-Path $dir $fileName
    if (-not (Test-Path -LiteralPath $full)) {
        throw "Missing release asset: $full"
    }
    $fi = Get-Item -LiteralPath $full
    $hash = (Get-FileHash -LiteralPath $full -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($hash -notmatch '^[0-9a-f]{64}$') {
        throw "Invalid SHA-256 computed for $fileName"
    }
    return @{
        Name = $fileName
        Size = [long]$fi.Length
        Sha256 = $hash
    }
}

$exe  = Get-AssetInfo $ReleaseDir "DeskDiveTray.exe"
$cfg  = Get-AssetInfo $ReleaseDir "DeskDiveTray.exe.config"
$zip  = Get-AssetInfo $ReleaseDir ("Skydive-v" + $Version + "-win-x64.zip")

# Generate deterministic SHA256SUMS.txt (UTF-8 no-BOM, LF)
$sumsLines = @(
    ($exe.Sha256 + "  " + $exe.Name),
    ($cfg.Sha256 + "  " + $cfg.Name),
    ($zip.Sha256 + "  " + $zip.Name)
)
$sumsPath = Join-Path $ReleaseDir "SHA256SUMS.txt"
$utf8NoBom = New-Object System.Text.UTF8Encoding($false)
[System.IO.File]::WriteAllText($sumsPath, (($sumsLines -join "`n") + "`n"), $utf8NoBom)
$sums = Get-AssetInfo $ReleaseDir "SHA256SUMS.txt"

$content = [System.IO.File]::ReadAllText($WorkerPath, $utf8NoBom)
$replacements = @{
    "__PUBLISHED_AT__" = $PublishedAt
    "__EXE_SHA256__"   = $exe.Sha256
    "__EXE_SIZE__"     = [string]$exe.Size
    "__CFG_SHA256__"   = $cfg.Sha256
    "__CFG_SIZE__"     = [string]$cfg.Size
    "__ZIP_SHA256__"   = $zip.Sha256
    "__ZIP_SIZE__"     = [string]$zip.Size
    "__SUMS_SHA256__"  = $sums.Sha256
    "__SUMS_SIZE__"    = [string]$sums.Size
}

foreach ($k in $replacements.Keys) {
    $content = $content.Replace($k, $replacements[$k])
}
if ($Version -ne "11.0.0") {
    $content = $content.Replace("11.0.0", $Version)
}

if ($content -match '__[A-Z0-9_]+__') {
    throw "Unreplaced placeholder token remains in $WorkerPath"
}

[System.IO.File]::WriteAllText($WorkerPath, $content, $utf8NoBom)
Write-Host ("STAMP_WORKER_OK version=" + $Version + " exe_sha256=" + $exe.Sha256 + " exe_size=" + $exe.Size + " zip_size=" + $zip.Size)
exit 0
