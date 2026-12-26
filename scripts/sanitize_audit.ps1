param(
    [string]$RootDir = ""
)

$ErrorActionPreference = "Stop"
if ([string]::IsNullOrWhiteSpace($RootDir)) {
    $RootDir = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
}
$violations = New-Object System.Collections.Generic.List[string]

$secretPatterns = @(
    @{ Name = "Google_AIza_Literal";    Regex = "AIzaSy[0-9A-Za-z_\-]{10,}" },
    @{ Name = "Google_AQ_Key";          Regex = "\bAQ\.[0-9A-Za-z_\-]{18,}" },
    @{ Name = "OpenAI_SK_Key";          Regex = "\bsk-(?:proj-)?[0-9A-Za-z_\-]{20,}" },
    @{ Name = "Anthropic_Key";          Regex = "\bsk-ant-[0-9A-Za-z_\-]{20,}" },
    @{ Name = "OpenRouter_Key";         Regex = "\bsk-or-v1-[0-9A-Za-z]{20,}" },
    @{ Name = "GitHub_PAT";             Regex = "\bgh[pousr]_[0-9A-Za-z]{20,}" },
    @{ Name = "Local_Windows_UserPath"; Regex = "(?i)(?:[A-Z]:[/\\]|[/\\]{1,2})Users[/\\](?!Public\b|Default\b|Test\b|TestUser\b|<user>|\.\.\.)([A-Za-z0-9._\-]{2,})[/\\]" },
    @{ Name = "Personal_Email_Leak";    Regex = "(?i)\b[A-Za-z0-9._%+\-]+@(?:gmail|yandex|mail|outlook|hotmail|proton|icloud)\.[a-z]{2,}\b" }
)

$forbiddenExtensions = @(".dpapi", ".key", ".pem", ".pfx", ".p12", ".log", ".pdb", ".exe")
$skipDirs = @(".git", "__pycache__", "node_modules")

$files = Get-ChildItem -Path $RootDir -Recurse -File | Where-Object {
    $rel = $_.FullName.Substring($RootDir.Length).TrimStart('\', '/')
    $parts = $rel -split '[\\/]'
    $skip = $false
    foreach ($d in $skipDirs) {
        if ($parts -contains $d) { $skip = $true; break }
    }
    -not $skip
}

$checked = 0
foreach ($f in $files) {
    $checked++
    $rel = $f.FullName.Substring($RootDir.Length).TrimStart('\', '/')
    if ($forbiddenExtensions -contains $f.Extension.ToLowerInvariant()) {
        $violations.Add("FORBIDDEN_FILE: $rel")
        continue
    }

    $bytes = [System.IO.File]::ReadAllBytes($f.FullName)
    if ($bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF) {
        $violations.Add("UTF8_BOM: $rel")
    }

    $text = [System.Text.Encoding]::UTF8.GetString($bytes)
    foreach ($pat in $secretPatterns) {
        if ([System.Text.RegularExpressions.Regex]::IsMatch($text, $pat.Regex)) {
            $violations.Add("$($pat.Name): $rel")
        }
    }
}

Write-Host ("SANITIZE_AUDIT checked=" + $checked + " violations=" + $violations.Count)
if ($violations.Count -gt 0) {
    foreach ($v in $violations) { Write-Host ("  [FAIL] " + $v) }
    exit 1
}
Write-Host "SANITIZE_AUDIT_PASS=True"
exit 0
