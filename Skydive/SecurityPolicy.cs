using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace DeskDiveTray
{
    internal static class SecurityPolicy
    {
        private static readonly object SecretLock = new object();
        private static readonly List<string> RegisteredSecretsList = new List<string>();
        private static volatile string[] _registeredSecrets = new string[0];

        private static readonly object RngLock = new object();
        private static readonly RNGCryptoServiceProvider Rng = new RNGCryptoServiceProvider();

        // Compiled regexes for secret scrubbing (SEC-R1-04: explicit 500ms per-Regex timeout)
        private static readonly TimeSpan ScrubRegexTimeout = TimeSpan.FromMilliseconds(500);

        private static readonly Regex GoogleApiKeyRegex = new Regex(
            @"\bAIza[0-9A-Za-z_\-]{16,}\b",
            RegexOptions.CultureInvariant | RegexOptions.Compiled,
            ScrubRegexTimeout);

        private static readonly Regex GoogleAqApiKeyRegex = new Regex(
            @"\bAQ\.[0-9A-Za-z_\-]{16,}\b",
            RegexOptions.CultureInvariant | RegexOptions.Compiled,
            ScrubRegexTimeout);

        private static readonly Regex OpenAiOrSkKeyRegex = new Regex(
            @"\bsk-(?:proj-|ant-|or-v1-|live-|test-)?[0-9A-Za-z_\-]{16,}\b",
            RegexOptions.CultureInvariant | RegexOptions.Compiled,
            ScrubRegexTimeout);

        private static readonly Regex GitHubTokenRegex = new Regex(
            @"\b(?:(?:ghp|gho|ghu|ghs|ghr)_[0-9A-Za-z]{20,}|github_pat_[0-9A-Za-z_]{20,})\b",
            RegexOptions.CultureInvariant | RegexOptions.Compiled,
            ScrubRegexTimeout);

        private static readonly Regex AwsKeyRegex = new Regex(
            @"\bAKIA[0-9A-Z]{16}\b",
            RegexOptions.CultureInvariant | RegexOptions.Compiled,
            ScrubRegexTimeout);

        private static readonly Regex BearerTokenRegex = new Regex(
            @"(?i)\b(Bearer\s+)[0-9A-Za-z\-._~+/]+=*",
            RegexOptions.CultureInvariant | RegexOptions.Compiled,
            ScrubRegexTimeout);

        private static readonly Regex SlackTokenRegex = new Regex(
            @"(?<![0-9A-Za-z_\-])xox[baprs]-[0-9A-Za-z\-]{8,}(?![0-9A-Za-z\-])",
            RegexOptions.CultureInvariant | RegexOptions.Compiled,
            ScrubRegexTimeout);

        private static readonly Regex TelegramBotTokenRegex = new Regex(
            @"(?i)(?:(?<![0-9A-Za-z_\-])|(?<=\bbot))\d{8,12}:[A-Za-z0-9_\-]{30,}(?![A-Za-z0-9_\-])",
            RegexOptions.CultureInvariant | RegexOptions.Compiled,
            ScrubRegexTimeout);

        private static readonly Regex JwtTokenRegex = new Regex(
            @"(?<![0-9A-Za-z_\-])eyJ[A-Za-z0-9_\-]{8,}\.[A-Za-z0-9_\-]{8,}\.[A-Za-z0-9_\-]{8,}(?![A-Za-z0-9_\-])",
            RegexOptions.CultureInvariant | RegexOptions.Compiled,
            ScrubRegexTimeout);

        private static readonly Regex KeyHeaderOrEnvRegex = new Regex(
            @"(?i)(?<![\p{L}\p{N}_])((?:x-goog-api-key|gemini_api_key|api[_-]?key|api[_-]?secret|client[_-]?secret|secret[_-]?key|private[_-]?key|access[_-]?token|refresh[_-]?token|auth[_-]?token|bot[_-]?token|password|passcode|парол[ьяеюи]\w*|токен(?:[ауе]|ом)?|секрет(?:[ауе]|ом)?|(?<![a-z_])(?:token|secret))\s*(?::(?!//|[\\/])|=)\s*)(?!(?:true|false|null|none|empty|enabled|disabled|ok|fail|error|\[REDACTED[A-Z0-9_]*\]|\[VAULT_SECRET_REF_\d+\])(?=$|[\s,;.:""'\)\]}?!]))[^\s,;""']+",
            RegexOptions.CultureInvariant,
            ScrubRegexTimeout);

        private static readonly Regex QuerySecretParamRegex = new Regex(
            @"(?i)([?&](?:key|api_key|apikey|token|access_token|auth|sig|tl|marl)=)[^&\s""']+",
            RegexOptions.CultureInvariant | RegexOptions.Compiled,
            ScrubRegexTimeout);

        // v13 R1/RC-8 Russian & English OTP/2FA and spoken password/PIN scrubbers (ReDoS-safe linear character classes)
        private static readonly Regex OtpAfterLabelRegex = new Regex(
            @"(?i)(?<![а-яёa-z0-9])(" +
            @"(?:код(?:а|ом|у)?\s+(?:из\s+(?:смс|с\s+м\s+с|sms|эсэмэс)|(?:для\s+)?подтверждения|доступа|безопасности|верификации|авторизации|входа|активации|2fa|2фа|otp)" +
            @"|одноразов(?:ый|ого|ым)\s+код(?:а|ом)?" +
            @"|проверочн(?:ый|ого|ым)\s+код(?:а|ом)?" +
            @"|(?:смс|sms|эсэмэс)[\s\-]+код(?:а|ом)?" +
            @"|(?:смс|sms|эсэмэс)\s+(?:с\s+)?код(?:ом|а)?" +
            @"|(?:2fa|2фа|otp|totp)(?:[\s\-]+(?:код|code))?" +
            @"|(?:verification|security|one[\s\-]?time|auth|access)\s+code)" +
            @"(?:\s+(?:это|is|equals))?\s*[:=\-\u2013\u2014]?\s*)" +
            @"(?:\d{4,8}|\d{2,3}[\s\-]\d{2,3}(?:[\s\-]\d{2,3})?)(?![а-яёa-z0-9])",
            RegexOptions.CultureInvariant | RegexOptions.Compiled,
            ScrubRegexTimeout);

        private static readonly Regex OtpSplitLabelRegex = new Regex(
            @"(?i)(?<![а-яёa-z0-9])(код(?:а|у)?\s*[:=\-\u2013\u2014]?\s+)" +
            @"(?:\d{4,8}|\d{2,3}[\s\-]\d{2,3}(?:[\s\-]\d{2,3})?)" +
            @"(\s+(?:(?:это\s+)?(?:из\s+(?:смс|с\s+м\s+с|sms|эсэмэс)|(?:для\s+)?подтверждения|доступа|безопасности|верификации|авторизации|входа|активации)))(?![а-яёa-z0-9])",
            RegexOptions.CultureInvariant | RegexOptions.Compiled,
            ScrubRegexTimeout);

        private static readonly Regex OtpBeforeLabelRegex = new Regex(
            @"(?i)(?<![а-яёa-z0-9])(?:\d{4,8}|\d{2,3}[\s\-]\d{2,3}(?:[\s\-]\d{2,3})?)" +
            @"(\s*[,:\-\u2013\u2014]?\s+(?:(?:это\s+)?(?:мой\s+|наш\s+)?)?" +
            @"(?:из\s+(?:смс|с\s+м\s+с|sms|эсэмэс)" +
            @"|код(?:а|ом)?\s+(?:из\s+(?:смс|с\s+м\s+с|sms|эсэмэс)|(?:для\s+)?подтверждения|доступа|безопасности|верификации|авторизации|входа|2fa|2фа|otp)" +
            @"|одноразов(?:ый|ого)\s+код" +
            @"|(?:смс|sms|эсэмэс)[\s\-]?код" +
            @"|(?:2fa|2фа|otp|totp)(?:[\s\-]+(?:код|code))?" +
            @"|(?:verification|security|one[\s\-]?time)\s+code))(?![а-яёa-z0-9])",
            RegexOptions.CultureInvariant | RegexOptions.Compiled,
            ScrubRegexTimeout);

        private static readonly Regex LeadingPasswordExplicitDelimRegex = new Regex(
            @"(?i)(?<![\p{L}\p{N}_])((?:парол[ьяеюи]\w*|пин[\s\-]?код|pin[\s\-]?code|password|passcode)(?:\s+(?:от|для|к|ко|на|у|for|of|to|on|in|at)\s+(?:[^\s,:;]|:(?://|[\\/])){1,64}(?:\s+(?:[^\s,:;]|:(?://|[\\/])){1,64})?|\s*\([^\r\n()]{1,128}\))?(?:\s+(?:это|is))?(?:\s*(?::(?!//|[\\/])|=)\s*|\s+[\-\u2013\u2014]\s+|\s*[\u2013\u2014]\s*)(?:(?:это|is)\s+)?)(?!(?:true|false|null|none|не|not|нет|пуст\w*|ист[её]к\w*|неверн\w*|ошибк\w*|expired|invalid|missing|empty|required|reset|changed|\[REDACTED[A-Z0-9_]*\]|\[VAULT_SECRET_REF_\d+\])(?=$|[\s,;.:""'\)\]}?!]))[^\s,;""']+",
            RegexOptions.CultureInvariant,
            ScrubRegexTimeout);

        private static readonly Regex LeadingPasswordOrPinRegex = new Regex(
            @"(?i)(?<![\p{L}\p{N}_])((?:парол[ьяеюи]\w*|пин[\s\-]?код|pin[\s\-]?code|password|passcode)(?:\s+(?:от|для|к|ко|на|у|for|of|to|on|in|at)\s+(?:[^\s,:;]|:(?://|[\\/])){1,64}(?:\s+(?:[^\s,:;]|:(?://|[\\/])){1,64})?)?\s+(?:(?:это|is)\s+)?(?=[A-Za-z0-9_\-!@#$%^&*]*\d))(?!(?:true|false|null|\[REDACTED[A-Z0-9_]*\]|\[VAULT_SECRET_REF_\d+\])(?=$|[\s,;.:""'\)\]}?!]))[^\s,;""']+",
            RegexOptions.CultureInvariant,
            ScrubRegexTimeout);

        private static readonly Regex LeadingTokenOrSecretExplicitDelimRegex = new Regex(
            @"(?i)(?<![\p{L}\p{N}_])((?:токен(?:[ауе]|ом)?|секрет(?:[ауе]|ом)?|api[_-]?key|api[_-]?secret|access[_-]?token|refresh[_-]?token|auth[_-]?token|bot[_-]?token|client[_-]?secret|secret[_-]?key|private[_-]?key|(?<![a-z_])(?:token|secret))(?:\s+(?:от|для|к|ко|на|у|for|of|to|on|in|at)\s+(?:[^\s,:;]|:(?://|[\\/])){1,64}(?:\s+(?:[^\s,:;]|:(?://|[\\/])){1,64})?|\s*\([^\r\n()]{1,128}\))?(?:\s+(?:это|is))?(?:\s*(?::(?!//|[\\/])|=)\s*|\s+[\-\u2013\u2014]\s+)(?:(?:это|is)\s+)?)(?!(?:true|false|null|none|empty|enabled|disabled|ok|fail|error|не|нет|без|not|no|пуст\w*|ист[её]к\w*|неверн\w*|ошибк\w*|expired|invalid|missing|required|reset|changed|\[REDACTED[A-Z0-9_]*\]|\[VAULT_SECRET_REF_\d+\])(?=$|[\s,;.:""'\)\]}?!]))[^\s,;""']+",
            RegexOptions.CultureInvariant,
            ScrubRegexTimeout);

        private static readonly Regex SpaceDelimitedTokenOrSecretRegex = new Regex(
            @"(?<![\p{L}\p{N}_])((?i:токен(?:[ауе]|ом)?|секрет(?:[ауе]|ом)?|api[_-]?key|api[_-]?secret|access[_-]?token|refresh[_-]?token|auth[_-]?token|bot[_-]?token|client[_-]?secret|secret[_-]?key|private[_-]?key|(?<![a-z_])(?:token|secret))\s+(?:(?i:от|для|к|ко|на|у|for|of|to|on|in|at)\s+(?:[^\s,:;]|:(?://|[\\/])){1,64}(?:\s+(?:[^\s,:;]|:(?://|[\\/])){1,64})?\s+)?(?:(?i:это|is)\s+)?)(?!(?i:true|false|null|http|https|\[REDACTED[A-Z0-9_]*\]|\[VAULT_SECRET_REF_\d+\])(?=$|[\s,.:;""'\)\]/?!]))(?=(?:[A-Za-z0-9_\-!@#$%^&*+=/~.]{3,}\d|\d+[A-Za-z_\-!@#$%^&*+=/~.]|[A-Za-z0-9_\-]{3,}[!@#$%^&*+=]|[A-Za-z]*[a-z][A-Za-z]*[A-Z][A-Za-z]{2,}|[A-Z][a-z]+[A-Z][A-Za-z0-9_\-]{2,}))[A-Za-z0-9_\-!@#$%^&*+=/~.]{4,}",
            RegexOptions.CultureInvariant,
            ScrubRegexTimeout);

        private static readonly Regex TrailingPasswordOrPinRegex = new Regex(
            @"(?i)(?<![\p{L}\p{N}_+\-@])(?<!\+\d{1,3}[\s\-]?\(?\d{2,4}\)?[\s\-]+(?:\d{2,3}[\s\-]+)?)(?<!(?<![\p{L}\p{N}_])[78][\s\-]?\(?\d{3}\)?[\s\-]+(?:\d{2,3}[\s\-]+)?)(?!\d{3}-\d{2}-\d{2}(?![A-Za-z0-9_]))(?!@[A-Za-z][A-Za-z0-9_]{2,31}(?![A-Za-z0-9_]))(?:[0-9]{3,16}|[A-Za-z_\-!@#$%^&*]+[0-9][A-Za-z0-9_\-!@#$%^&*]{0,63}|[0-9]+[A-Za-z_\-!@#$%^&*][A-Za-z0-9_\-!@#$%^&*]{1,63})(\s*[,:\-\u2013\u2014]?\s+(?:это\s+)?(?:(?:мой|мои|наш|новый|старый|текущий|my|the)\s+)?(?:парол[ьяеюи]\w*|password|passcode|пин[\s\-]?код|pin[\s\-]?code))(?![\p{L}\p{N}_])",
            RegexOptions.CultureInvariant,
            ScrubRegexTimeout);

        private static readonly Regex GluedSpoofedVaultRefRegex = new Regex(
            @"(?i)(?:[^\s,;.:=""'\(\[{\]]+\[VAULT_SECRET_REF_\d+\][^\s,;""'\)\]}]*|\[VAULT_SECRET_REF_\d+\](?=[^\s,;.:""'\)\]}?!])[^\s,;""'\)\]}]+)",
            RegexOptions.CultureInvariant,
            ScrubRegexTimeout);

        // Prompt injection marker scrubbing
        private static readonly Regex FlatUntrustedBracketRegex = new Regex(
            @"\[\[\s*(?:BEGIN|END)_UNTRUSTED_DATA\b",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Compiled,
            ScrubRegexTimeout);

        private static readonly Regex UntrustedMarkerRegex = new Regex(
            @"(?:BEGIN_|END_)?UNTRUSTED_(?:DATA)?",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Compiled,
            ScrubRegexTimeout);

        private static readonly Regex UserCmdStartMarkerRegex = new Regex(
            @"===\s*КОМАНДА",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Compiled,
            ScrubRegexTimeout);

        private static readonly Regex UserCmdEndMarkerRegex = new Regex(
            @"===\s*КОНЕЦ",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Compiled,
            ScrubRegexTimeout);

        // SEC-R1-02: Trusted v15 prompt/control delimiters that untrusted data must never forge
        private static readonly string[] TrustedV15Delimiters = new string[]
        {
            "[MISSION_STATE]",
            "[/MISSION_STATE]",
            "[UI_STATE_SIGNALS]",
            "[/UI_STATE_SIGNALS]",
            "[КОРРЕКТИРОВКА ПОЛЬЗОВАТЕЛЯ В РЕАЛЬНОМ ВРЕМЕНИ]",
            "[/КОРРЕКТИРОВКА ПОЛЬЗОВАТЕЛЯ В РЕАЛЬНОМ ВРЕМЕНИ]",
            "[РАБОЧАЯ ПАМЯТЬ ЗАДАЧИ]",
            "[/РАБОЧАЯ ПАМЯТЬ ЗАДАЧИ]",
            "[FAILOVER_HANDOVER]",
            "[/FAILOVER_HANDOVER]"
        };

        private static readonly string[] TrustedV15DelimiterReplacements = new string[]
        {
            "(MISSION_STATE)",
            "(/MISSION_STATE)",
            "(UI_STATE_SIGNALS)",
            "(/UI_STATE_SIGNALS)",
            "(КОРРЕКТИРОВКА ПОЛЬЗОВАТЕЛЯ В РЕАЛЬНОМ ВРЕМЕНИ)",
            "(/КОРРЕКТИРОВКА ПОЛЬЗОВАТЕЛЯ В РЕАЛЬНОМ ВРЕМЕНИ)",
            "(РАБОЧАЯ ПАМЯТЬ ЗАДАЧИ)",
            "(/РАБОЧАЯ ПАМЯТЬ ЗАДАЧИ)",
            "(FAILOVER_HANDOVER)",
            "(/FAILOVER_HANDOVER)"
        };

        // Allowed public HTTP/HTTPS ports for WebFetch
        private static readonly HashSet<int> AllowedPublicWebPorts = new HashSet<int>(new int[] { 80, 443, 8080, 8443 });

        // Secret directories (blocked for BOTH read and write)
        private static readonly string[] SecretDirFragments = new string[]
        {
            @"\.config\deskdive\",
            @"\.gemini\config\",
            @"\.ssh\",
            @"\.aws\",
            @"\.azure\",
            @"\.kube\",
            @"\.gnupg\",
            @"\telegram desktop\tdata\",
            @"\discord\local storage\",
            @"\adspower\",
            @"\adspower_global\",
            @"\microsoft\protect\",
            @"\microsoft\credentials\",
            @"\microsoft\vault\",
            @"\microsoft\crypto\"
        };

        // Secret exact file names (blocked for BOTH read and write)
        private static readonly HashSet<string> SecretExactFileNames = new HashSet<string>(
            new string[]
            {
                "env",
                ".env",
                "auth.toml",
                "credentials.toml",
                "credentials",
                "credentials.json",
                "config.json",
                "agent-desktop-apps.json",
                "local state",
                "login data",
                "login data for account",
                "web data",
                "web data-journal",
                "secure preferences",
                "history",
                "history-journal",
                "cookies",
                "cookies-journal",
                "key4.db",
                "key3.db",
                "logins.json",
                "api_key.dpapi",
                "account_credentials.dpapi",
                "provider_vault.dpapi",
                "personal_kb.json",
                ".netrc",
                "_netrc",
                ".npmrc",
                ".pypirc",
                ".git-credentials"
            },
            StringComparer.OrdinalIgnoreCase);

        // Secret file name prefixes
        private static readonly string[] SecretFileNamePrefixes = new string[]
        {
            ".env.",
            "id_rsa",
            "id_ed25519",
            "id_ecdsa",
            "id_dsa",
            "account_credentials",
            "provider_vault",
            "personal_kb",
            "api_key.dpapi"
        };

        // Secret file extensions
        private static readonly HashSet<string> SecretFileExtensions = new HashSet<string>(
            new string[]
            {
                ".pem",
                ".key",
                ".pfx",
                ".p12",
                ".kdbx",
                ".ppk",
                ".jks",
                ".dpapi"
            },
            StringComparer.OrdinalIgnoreCase);

        // Persistence and system directories (blocked for write)
        private static readonly string[] PersistenceWriteDirFragments = new string[]
        {
            @"\start menu\programs\startup\",
            @"\.config\deskdive\",
            @"\.gemini\config\",
            @"\appdata\roaming\deskdive\",
            @"\appdata\local\deskdive\",
            @"\.ssh\",
            @":\windows\",
            @":\program files\",
            @":\program files (x86)\"
        };

        // Dynamic application install directory prefixes (self-protection without hardcoded dev paths)
        private static readonly string[] DynamicAppInstallDirPrefixes = BuildProtectedAppBaseDirPrefixes();

        // Official remote AI API hostnames (exempt from redundant sync DNS lookup on every turn)
        private static readonly HashSet<string> KnownPublicAiEndpointHosts = new HashSet<string>(
            new string[]
            {
                "generativelanguage.googleapis.com",
                "api.openai.com",
                "api.anthropic.com",
                "openrouter.ai",
                "api.deepseek.com"
            },
            StringComparer.OrdinalIgnoreCase);

        // Strict HTTPS allowlist for GitHub release asset CDN hosts
        private static readonly HashSet<string> AllowedUpdateCdnHosts = new HashSet<string>(
            new string[]
            {
                "objects.githubusercontent.com",
                "release-assets.githubusercontent.com",
                "github-releases.githubusercontent.com"
            },
            StringComparer.OrdinalIgnoreCase);

        private const string PinnedUpdateWorkerHost = "skydive-releases.seryak-license-control.workers.dev";
        private const string PinnedGitHubReleasesPathPrefix = "/rozetkaaaa/skydive-windows/releases";
        private const string PinnedGitHubApiReleasesPathPrefix = "/repos/rozetkaaaa/skydive-windows/releases";

        // Hardened local/loopback CDP port 9222 detector across CLI flags, assignments, and quotes
        private static readonly Regex BlockedLocalCdpPortRegex = new Regex(
            @"(?i)(?:(?:https?|wss?)://)?(?:(?:[a-z0-9\-]+\.)*localhost|ip6-localhost|ip6-loopback|\[[0-9a-f:.]+\]|127(?:\.\d{1,3}){3}|0\.0\.0\.0)\s*:\s*9222(?![0-9])",
            RegexOptions.CultureInvariant | RegexOptions.Compiled,
            ScrubRegexTimeout);

        // Reserved Windows DOS device names
        private static readonly HashSet<string> ReservedDeviceNames = new HashSet<string>(
            new string[]
            {
                "CON", "PRN", "AUX", "NUL",
                "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
                "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
            },
            StringComparer.OrdinalIgnoreCase);

        // OpenApp URI scheme whitelist
        private static readonly HashSet<string> AllowedOpenAppSchemes = new HashSet<string>(
            new string[]
            {
                "http",
                "https",
                "ms-settings",
                "ms-screenclip"
            },
            StringComparer.OrdinalIgnoreCase);

        private static readonly Regex UriSchemeRegex = new Regex(
            @"^([a-zA-Z][a-zA-Z0-9+\-.]{1,}):",
            RegexOptions.CultureInvariant | RegexOptions.Compiled,
            ScrubRegexTimeout);

        private static readonly Regex SafeAppsFolderRegex = new Regex(
            @"^shell:AppsFolder\\[A-Za-z0-9._!\-]+$",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Compiled,
            ScrubRegexTimeout);

        // Interpreters / LOLBins whose arguments are forbidden in OpenApp
        private static readonly HashSet<string> DisallowedInterpreterArgTargets = new HashSet<string>(
            new string[]
            {
                "cmd", "cmd.exe",
                "powershell", "powershell.exe",
                "pwsh", "pwsh.exe",
                "mshta", "mshta.exe",
                "wscript", "wscript.exe",
                "cscript", "cscript.exe",
                "rundll32", "rundll32.exe",
                "regsvr32", "regsvr32.exe",
                "certutil", "certutil.exe",
                "bitsadmin", "bitsadmin.exe",
                "msiexec", "msiexec.exe",
                "schtasks", "schtasks.exe",
                "forfiles", "forfiles.exe",
                "pcalua", "pcalua.exe",
                "conhost", "conhost.exe",
                "cmstp", "cmstp.exe",
                "installutil", "installutil.exe",
                "regasm", "regasm.exe",
                "regsvcs", "regsvcs.exe"
            },
            StringComparer.OrdinalIgnoreCase);

        // Dangerous browser/Electron CLI flag stems (matched across --, -, / and Unicode dashes)
        private static readonly string[] DangerousBrowserFlagStems = new string[]
        {
            "remote-debugging-port",
            "remote-debugging-pipe",
            "remote-allow-origins",
            "load-extension",
            "disable-extensions-except",
            "disable-web-security",
            "user-data-dir",
            "proxy-server",
            "proxy-pac-url",
            "gpu-launcher",
            "utility-cmd-prefix",
            "renderer-cmd-prefix",
            "browser-subprocess-path",
            "allow-file-access-from-files",
            "disable-gpu-sandbox",
            "no-sandbox",
            "js-flags",
            "host-resolver-rules",
            "app"
        };

        private static readonly HashSet<string> BrowserOpenAppTargets = new HashSet<string>(
            new string[]
            {
                "opera", "opera.exe", "opera_gx", "opera_gx.exe", "launcher.exe",
                "chrome", "chrome.exe", "chromium", "chromium.exe",
                "msedge", "msedge.exe", "edge", "edge.exe",
                "firefox", "firefox.exe", "brave", "brave.exe",
                "browser", "browser.exe", "yandex", "yandex.exe",
                "vivaldi", "vivaldi.exe"
            },
            StringComparer.OrdinalIgnoreCase);

        private static readonly Regex DangerousBrowserFlagRegex = new Regex(
            @"(?i)(?:^|[\s""'=;,])(?:--|-|/)(?:remote-debugging-port|remote-debugging-pipe|remote-allow-origins|load-extension|disable-extensions-except|disable-web-security|user-data-dir|proxy-server|proxy-pac-url|gpu-launcher|utility-cmd-prefix|renderer-cmd-prefix|browser-subprocess-path|allow-file-access-from-files|disable-gpu-sandbox|no-sandbox|js-flags|host-resolver-rules|app)(?:$|=|\s|:|[""';,])",
            RegexOptions.CultureInvariant,
            ScrubRegexTimeout);

        private static readonly Regex HwndTokenRegex = new Regex(
            @"\[hwnd=[0-9A-Za-z_xX\-]+\]",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Compiled,
            ScrubRegexTimeout);

        // Blocked browser navigation schemes
        private static readonly string[] BlockedBrowserNavigationPrefixes = new string[]
        {
            "javascript:",
            "vbscript:",
            "data:",
            "file:",
            "blob:",
            "filesystem:",
            "chrome://",
            "chrome-extension://",
            "chrome-untrusted://",
            "devtools://",
            "opera://",
            "opera-extension://",
            "edge://",
            "brave://",
            "vivaldi://",
            "browser://",
            "about:",
            "view-source:",
            "ms-msdt:",
            "search-ms:"
        };

        // Shell hard-block patterns (secret exfiltration; non-Compiled to avoid >500ms cold-JIT timeout under CPU throttling)
        private static readonly Regex ShellSecretHardBlockRegex = new Regex(
            @"(?i)(deskdive[\\/]+env\b|\.config[\\/]+deskdive|\.gemini[\\/]+config(?:[\\/]|$|\b)|\bauth\.toml\b|\bconfig\.json\b|(?:^|[\\/\s""'])\.env(?:\.[a-z0-9_\-]+)?\b|\bcredentials\.(?:json|toml)\b|\.(?:pem|key|pfx|p12|kdbx|ppk|jks|dpapi)\b|\.(?:git-credentials|netrc|npmrc|pypirc)\b|gemini_api_key|api_key\.dpapi|\baccount_credentials|\bprovider_vault|\bpersonal_kb|(?:appdata[\\/]+roaming|\$\{?env:appdata\}?|%appdata%)[\\/]+deskdive\b|\bcrypt32(?:\.dll)?\b|\bwin32crypt\b|agent-desktop-apps\.json|\.ssh[\\/]+id_|[\\/]\.ssh(?:[\\/]|$)|\blogin\s+data\b|\bweb\s+data(?:-journal)?\b|\bsecure\s+preferences\b|\blocal\s+state\b|\bcookies(?:-journal)?\b|\btdata\b|microsoft[\\/]+protect|[\\/]+protect\b|cryptunprotectdata|protecteddata|key4\.db|logins\.json|\.aws[\\/]+credentials|\.kube[\\/]+config|\.gnupg[\\/]|(?:get-childitem|gci|get-item|gi|dir|ls|get-content|gc|cat|type|set-location|sl|cd|chdir|push-location|pushd)\b[^\r\n|;]*?\benv\s*:|(?:^|[\s""'=:;(\[,|{])env\s*:|\benvironment\s*::|\bgetenvironmentvariables?\b|\bcmd(?:\.exe)?\b[^\r\n]*?[-/][ckr](?:\s*[""'(]*\s*|(?:\s|[""'(])[^\r\n]*?[&|(\s""'])set\b)",
            RegexOptions.CultureInvariant,
            ScrubRegexTimeout);

        // Non-env subset of ShellSecretHardBlockRegex (defense-in-depth inside IsSafeClipboardImageCheckShell)
        private static readonly Regex ShellSecretHardBlockNonEnvRegex = new Regex(
            @"(?i)(deskdive[\\/]+env\b|\.config[\\/]+deskdive|\.gemini[\\/]+config(?:[\\/]|$|\b)|\bauth\.toml\b|\bconfig\.json\b|(?:^|[\\/\s""'])\.env(?:\.[a-z0-9_\-]+)?\b|\bcredentials\.(?:json|toml)\b|\.(?:pem|key|pfx|p12|kdbx|ppk|jks|dpapi)\b|\.(?:git-credentials|netrc|npmrc|pypirc)\b|gemini_api_key|api_key\.dpapi|\baccount_credentials|\bprovider_vault|\bpersonal_kb|(?:appdata[\\/]+roaming|\$\{?env:appdata\}?|%appdata%)[\\/]+deskdive\b|\bcrypt32(?:\.dll)?\b|\bwin32crypt\b|agent-desktop-apps\.json|\.ssh[\\/]+id_|[\\/]\.ssh(?:[\\/]|$)|\blogin\s+data\b|\bweb\s+data(?:-journal)?\b|\bsecure\s+preferences\b|\blocal\s+state\b|\bcookies(?:-journal)?\b|\btdata\b|microsoft[\\/]+protect|[\\/]+protect\b|cryptunprotectdata|protecteddata|key4\.db|logins\.json|\.aws[\\/]+credentials|\.kube[\\/]+config|\.gnupg[\\/]|(?:^|[\s""'=:;(\[,|{])env\s*:|\benvironment\s*::|\bgetenvironmentvariables?\b|\bcmd(?:\.exe)?\b[^\r\n]*?[-/][ckr](?:\s*[""'(]*\s*|(?:\s|[""'(])[^\r\n]*?[&|(\s""'])set\b)",
            RegexOptions.CultureInvariant,
            ScrubRegexTimeout);

        // Shell hard-block patterns for clipboard text/data/image exfiltration
        // (strictly NO Get-Clipboard/gcb/GetClipboardData/OpenClipboard/GetText/GetData/GetDataObject/GetFileDropList/GetContent/GetImage in ANY order or alias)
        private static readonly Regex ShellClipboardExfilHardBlockRegex = new Regex(
            @"(?i)(?:\bget-clipboard\b|\bgcb\b|\bgetclipboarddata\b|\bopenclipboard\b|\bgetdataobject\s*\(|\bgetfiledroplist\s*\(|::\s*(?:gettext|getdata|getdataobject|getfiledroplist|getcontent|getimage|getaudiostream)\b|\bclipboard\b.*?\b(?:gettext|getdata|getdataobject|getfiledroplist|getcontent|getimage|getaudiostream)\b|\b(?:gettext|getdata|getdataobject|getfiledroplist|getcontent|getimage|getaudiostream)\b.*?\bclipboard\b)",
            RegexOptions.CultureInvariant | RegexOptions.Singleline,
            ScrubRegexTimeout);

        // Colon-less local CDP port 9222 detector in shell commands (e.g. -Port 9222, TcpClient('127.0.0.1', 9222), localhost 9222)
        private static readonly Regex StandalonePort9222Regex = new Regex(
            @"(?<![0-9])9222(?![0-9])",
            RegexOptions.CultureInvariant,
            ScrubRegexTimeout);

        private static readonly Regex ColonlessCdpContextRegex = new Regex(
            @"(?i)(?:[-/](?:local|remote)?port\b|\bport\s*[:=]\s*9222(?![0-9])|\b(?:127(?:\.\d{1,3}){3}|localhost|ip6-localhost|ip6-loopback|0\.0\.0\.0)\b|(?:^|[\s""'(\[,=])::1(?=$|[\s""')\],;/])|\b(?:tcpclient|udpclient|socket|sockets|connect|create_connection|test-netconnection|tnc|nc|ncat|netcat|telnet|socat|http|https|ws|wss|websocket|wscat|curl|wget|iwr|irm|invoke-webrequest|invoke-restmethod|webclient|httpclient|chrome|chromium|msedge|edge|opera|brave|vivaldi|electron|antigravity|cdp|devtools|debugger|remote-debugging)\b)",
            RegexOptions.CultureInvariant,
            ScrubRegexTimeout);

        // Safe read-only Add-Type for WinForms/WPF Clipboard assembly ONLY (no -TypeDefinition / -Path / C# compile)
        private static readonly Regex SafeClipboardAddTypeStmtRegex = new Regex(
            @"^(?i)Add-Type\s+-(?:AssemblyName|Assembly)\s+(?:System\.Windows\.Forms|PresentationCore|System\.Drawing|'(?:System\.Windows\.Forms|PresentationCore|System\.Drawing)'|""(?:System\.Windows\.Forms|PresentationCore|System\.Drawing)"")(?:\s*,\s*(?:System\.Windows\.Forms|PresentationCore|System\.Drawing|'(?:System\.Windows\.Forms|PresentationCore|System\.Drawing)'|""(?:System\.Windows\.Forms|PresentationCore|System\.Drawing)""))*$",
            RegexOptions.CultureInvariant,
            ScrubRegexTimeout);

        // Safe read-only Clipboard::ContainsImage() existence probe (strictly NO GetText/GetData/GetImage/Get-Clipboard)
        private static readonly Regex SafeClipboardContainsImageStmtRegex = new Regex(
            @"^(?i)(?:(?:Write-Output|Write-Host|echo)\s+)?(?:\(\s*)?(?:(?:'[A-Za-z0-9_=\-:\s]{0,40}'|""[A-Za-z0-9_=\-:\s]{0,40}"")\s*\+\s*)?\[(?:System\.)?Windows(?:\.Forms)?\.Clipboard\]\s*::\s*ContainsImage\s*\(\s*\)(?:\s*\))?(?:\s*\|\s*Out-String)?$",
            RegexOptions.CultureInvariant,
            ScrubRegexTimeout);

        // Safe read-only interpolated string containing ONLY $([...Clipboard]::ContainsImage())
        private static readonly Regex SafeClipboardContainsImageInterpStmtRegex = new Regex(
            @"^(?i)(?:(?:Write-Output|Write-Host|echo)\s+)?""[A-Za-z0-9_=\-:\s]{0,40}\$\(\s*\[(?:System\.)?Windows(?:\.Forms)?\.Clipboard\]\s*::\s*ContainsImage\s*\(\s*\)\s*\)[A-Za-z0-9_=\-:\s]{0,20}""(?:\s*\|\s*Out-String)?$",
            RegexOptions.CultureInvariant,
            ScrubRegexTimeout);

        // Safe screenshots directory patterns (strictly Pictures\Screenshots, Рисунки\Screenshots, or OneDrive variants; NO traversal/secrets)
        private static readonly Regex SafeScreenshotsDirPathRegex = new Regex(
            @"^(?i)(?:\$env:USERPROFILE\\(?:OneDrive(?: - [A-Za-z0-9_\u0400-\u04FF ]{1,32})?\\)?|\$env:OneDrive\\|%USERPROFILE%\\(?:OneDrive(?: - [A-Za-z0-9_\u0400-\u04FF ]{1,32})?\\)?|~\\(?:OneDrive(?: - [A-Za-z0-9_\u0400-\u04FF ]{1,32})?\\)?|\$HOME\\(?:OneDrive(?: - [A-Za-z0-9_\u0400-\u04FF ]{1,32})?\\)?|[A-Za-z]:\\Users\\[^\\/:*?""<>|\s][^\\/:*?""<>|]{0,80}\\(?:OneDrive(?: - [A-Za-z0-9_\u0400-\u04FF ]{1,32})?\\)?|(?:OneDrive\\)?)(?:Pictures|Рисунки)\\(?:Screenshots|Снимки экрана)(?:\\(?:\*|\*\.(?:png|jpg|jpeg|bmp|webp|gif)))?$",
            RegexOptions.CultureInvariant,
            ScrubRegexTimeout);

        private static readonly Regex SafeScreenshotsFilterPatternRegex = new Regex(
            @"^[A-Za-z0-9_.*?,\-\s]{1,48}$",
            RegexOptions.CultureInvariant | RegexOptions.Compiled,
            ScrubRegexTimeout);

        private static readonly Regex SafeDigitsRegex = new Regex(
            @"^\d{1,4}$",
            RegexOptions.CultureInvariant | RegexOptions.Compiled,
            ScrubRegexTimeout);

        private static readonly Regex SafeWhereLiteralRegex = new Regex(
            @"^(?i)(?:\$true|\$false|\d{1,12}|'[A-Za-z0-9_.*?\-\\()|^$+]{1,48}'|""[A-Za-z0-9_.*?\-\\()|^$+]{1,48}""|\.[A-Za-z0-9]{1,8})$",
            RegexOptions.CultureInvariant | RegexOptions.Compiled,
            ScrubRegexTimeout);

        private static readonly HashSet<string> SafeScreenshotsListCmdlets = new HashSet<string>(
            new string[] { "get-childitem", "gci", "dir", "ls" },
            StringComparer.OrdinalIgnoreCase);

        private static readonly HashSet<string> SafeScreenshotsProperties = new HashSet<string>(
            new string[]
            {
                "Name", "FullName", "LastWriteTime", "LastWriteTimeUtc",
                "CreationTime", "CreationTimeUtc", "Length", "Extension",
                "BaseName", "DirectoryName", "PSIsContainer"
            },
            StringComparer.OrdinalIgnoreCase);

        private static readonly HashSet<string> SafeErrorActionValues = new HashSet<string>(
            new string[] { "SilentlyContinue", "Ignore", "Continue", "Stop" },
            StringComparer.OrdinalIgnoreCase);

        private static readonly HashSet<string> SafeWhereOperators = new HashSet<string>(
            new string[]
            {
                "-eq", "-ne", "-gt", "-ge", "-lt", "-le",
                "-like", "-notlike", "-match", "-notmatch", "-in", "-notin"
            },
            StringComparer.OrdinalIgnoreCase);

        // Shell high-risk patterns requiring 1-click inline confirmation (non-Compiled to avoid cold-JIT timeout cliff)
        private static readonly Regex ShellDownloadExecRegex = new Regex(
            @"(?i)(?:\b(?:iex|invoke-expression)\b.*?\b(?:iwr|irm|invoke-webrequest|invoke-restmethod|downloadstring|downloadfile|webclient|curl|wget)\b|\b(?:iwr|irm|invoke-webrequest|invoke-restmethod|downloadstring|downloadfile|webclient|curl|wget)\b.*?(?:\||;|\r|\n).*?\b(?:iex|invoke-expression)\b)",
            RegexOptions.CultureInvariant | RegexOptions.Singleline,
            ScrubRegexTimeout);

        private static readonly Regex ShellEncodedCommandRegex = new Regex(
            @"(?i)(?:^|\s)[-/\u2013\u2014\u2015](?:e|ec|en|enc|enco|encod|encode|encoded|encodedc|encodedco|encodedcom|encodedcomm|encodedcomma|encodedcomman|encodedcommand)(?:\s|:|$)",
            RegexOptions.CultureInvariant,
            ScrubRegexTimeout);

        private static readonly Regex ShellDestructiveOrPersistenceRegex = new Regex(
            @"(?i)(?:\bvssadmin\b.*?\b(?:delete|resize)\b|\bwbadmin\b.*?\bdelete\b|\b(?:format-volume|clear-disk|initialize-disk|diskpart)\b|\bbcdedit\b|\bwevtutil\b\s+cl\b|\bclear-eventlog\b|\b(?:set|add|remove)-mppreference\b|\bdisablerealtimemonitoring\b|\bschtasks(?:\.exe)?\b.*?/create\b|\bregister-scheduledtask\b|currentversion[\\/]+run(?:once)?\b|start\s+menu[\\/]+programs[\\/]+startup\b|[\\/]+startup(?:\b|[\\/])|\bnew-service\b|\bsc(?:\.exe)?\s+create\b|\bcipher\s+/w\b|\b(?:stop-computer|restart-computer)\b|\bshutdown(?:\.exe)?\b\s+[-/][sr]\b)",
            RegexOptions.CultureInvariant | RegexOptions.Singleline,
            ScrubRegexTimeout);

        private static readonly Regex ShellRecursiveForceDeleteRegex = new Regex(
            @"(?i)\b(?:remove-item|rm|ri|del|erase|rd|rmdir)\b(?:(?=.*?(?:\s-r(?:e(?:c(?:u(?:r(?:s(?:e)?)?)?)?)?)?\b|(?:\s|(?<=rd|rmdir|del|erase)|/[a-z])/s(?=$|[\s/""'])))(?=.*?(?:\s-fo(?:r(?:c(?:e)?)?)?\b|(?:\s|(?<=rd|rmdir|del|erase)|/[a-z])/q(?=$|[\s/""'])))|(?=.*?(?:\s-rf\b|\s-fr\b)))",
            RegexOptions.CultureInvariant | RegexOptions.Singleline,
            ScrubRegexTimeout);

        static SecurityPolicy()
        {
            try
            {
                string envKey = Environment.GetEnvironmentVariable("GEMINI_API_KEY");
                if (!string.IsNullOrEmpty(envKey))
                {
                    RegisterRuntimeSecret(envKey);
                }
            }
            catch { }
        }

        public static void RegisterRuntimeSecret(string secret)
        {
            if (string.IsNullOrEmpty(secret)) return;
            string trimmed = secret.Trim();
            if (trimmed.Length < 4) return;

            lock (SecretLock)
            {
                for (int i = 0; i < RegisteredSecretsList.Count; i++)
                {
                    if (string.Equals(RegisteredSecretsList[i], trimmed, StringComparison.Ordinal))
                    {
                        return;
                    }
                }

                RegisteredSecretsList.Add(trimmed);
                RegisteredSecretsList.Sort(delegate(string a, string b)
                {
                    return b.Length.CompareTo(a.Length);
                });
                _registeredSecrets = RegisteredSecretsList.ToArray();
            }
        }

        public static string ScrubSecretsForLog(string text)
        {
            return ScrubSecretsInternal(text, true);
        }

        public static string ScrubSecretsPreserveNewlines(string text)
        {
            return ScrubSecretsInternal(text, false);
        }

        public static string ScrubSpokenCredentialsForLog(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            if (VoicePolicy.ContainsSpokenCredentialHint(text))
            {
                return ScrubSecretsForLog("[redacted_credential_speech]");
            }
            return ScrubSecretsForLog(text);
        }

        private static bool TryScrubRegex(Regex regex, ref string value, string replacement)
        {
            try
            {
                value = regex.Replace(value, replacement);
                return true;
            }
            catch (RegexMatchTimeoutException)
            {
                value = "[redacted_timeout]";
                return false;
            }
        }

        private static string ScrubSecretsInternal(string text, bool stripNewlines)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;

            string s = text;
            string[] secrets = _registeredSecrets;
            for (int i = 0; i < secrets.Length; i++)
            {
                string sec = secrets[i];
                if (string.IsNullOrEmpty(sec) || s.IndexOf(sec, StringComparison.Ordinal) < 0)
                {
                    continue;
                }
                if (sec.Length < 8)
                {
                    s = ReplaceShortSecretBoundaryAware(s, sec, "[REDACTED_SECRET]");
                }
                else
                {
                    s = s.Replace(sec, "[REDACTED_SECRET]");
                }
            }

            // R3-COMBAT-MIN-01: Guard every regex evaluation against global REGEX_DEFAULT_MATCH_TIMEOUT (500ms),
            // failing closed to "[redacted_timeout]" on any matched sensitive path so scrubbing can never throw.
            if (s.IndexOf("AIza", StringComparison.Ordinal) >= 0)
            {
                if (!TryScrubRegex(GoogleApiKeyRegex, ref s, "[REDACTED_API_KEY]")) return "[redacted_timeout]";
            }
            if (s.IndexOf("AQ.", StringComparison.Ordinal) >= 0)
            {
                if (!TryScrubRegex(GoogleAqApiKeyRegex, ref s, "[REDACTED_API_KEY]")) return "[redacted_timeout]";
            }
            if (s.IndexOf("sk-", StringComparison.Ordinal) >= 0)
            {
                if (!TryScrubRegex(OpenAiOrSkKeyRegex, ref s, "[REDACTED_API_KEY]")) return "[redacted_timeout]";
            }
            if (s.IndexOf("gh", StringComparison.Ordinal) >= 0 || s.IndexOf("github_pat_", StringComparison.Ordinal) >= 0)
            {
                if (!TryScrubRegex(GitHubTokenRegex, ref s, "[REDACTED_TOKEN]")) return "[redacted_timeout]";
            }
            if (s.IndexOf("AKIA", StringComparison.Ordinal) >= 0)
            {
                if (!TryScrubRegex(AwsKeyRegex, ref s, "[REDACTED_AWS_KEY]")) return "[redacted_timeout]";
            }
            if (s.IndexOf("bearer", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                if (!TryScrubRegex(BearerTokenRegex, ref s, "$1[REDACTED_TOKEN]")) return "[redacted_timeout]";
            }
            if (s.IndexOf("xox", StringComparison.Ordinal) >= 0)
            {
                if (!TryScrubRegex(SlackTokenRegex, ref s, "[REDACTED_TOKEN]")) return "[redacted_timeout]";
            }
            if (s.IndexOf(':') >= 0)
            {
                if (!TryScrubRegex(TelegramBotTokenRegex, ref s, "[REDACTED_TOKEN]")) return "[redacted_timeout]";
            }
            if (s.IndexOf("eyJ", StringComparison.Ordinal) >= 0)
            {
                if (!TryScrubRegex(JwtTokenRegex, ref s, "[REDACTED_JWT]")) return "[redacted_timeout]";
            }
            if (s.IndexOf("key", StringComparison.OrdinalIgnoreCase) >= 0 ||
                s.IndexOf("secret", StringComparison.OrdinalIgnoreCase) >= 0 ||
                s.IndexOf("token", StringComparison.OrdinalIgnoreCase) >= 0 ||
                s.IndexOf("pass", StringComparison.OrdinalIgnoreCase) >= 0 ||
                s.IndexOf("парол", StringComparison.OrdinalIgnoreCase) >= 0 ||
                s.IndexOf("токен", StringComparison.OrdinalIgnoreCase) >= 0 ||
                s.IndexOf("секрет", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                if (!TryScrubRegex(KeyHeaderOrEnvRegex, ref s, "$1[REDACTED_API_KEY]")) return "[redacted_timeout]";
            }
            if (s.IndexOf('?') >= 0 || s.IndexOf('&') >= 0)
            {
                if (!TryScrubRegex(QuerySecretParamRegex, ref s, "$1[REDACTED]")) return "[redacted_timeout]";
            }
            if (s.IndexOf("[VAULT_SECRET_REF_", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                if (!TryScrubRegex(GluedSpoofedVaultRefRegex, ref s, "[REDACTED_SECRET]")) return "[redacted_timeout]";
            }

            bool hasPasswordCue =
                s.IndexOf("парол", StringComparison.OrdinalIgnoreCase) >= 0 ||
                s.IndexOf("password", StringComparison.OrdinalIgnoreCase) >= 0 ||
                s.IndexOf("passcode", StringComparison.OrdinalIgnoreCase) >= 0 ||
                s.IndexOf("пин", StringComparison.OrdinalIgnoreCase) >= 0 ||
                s.IndexOf("pin", StringComparison.OrdinalIgnoreCase) >= 0;

            if (hasPasswordCue &&
                (s.IndexOf(':') >= 0 || s.IndexOf('=') >= 0 || s.IndexOf('-') >= 0 ||
                 s.IndexOf('\u2013') >= 0 || s.IndexOf('\u2014') >= 0))
            {
                if (!TryScrubRegex(LeadingPasswordExplicitDelimRegex, ref s, "$1[REDACTED_SECRET]")) return "[redacted_timeout]";
            }

            if (HasAnyAsciiDigit(s))
            {
                if (s.IndexOf("код", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    s.IndexOf("смс", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    s.IndexOf("sms", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    s.IndexOf("2fa", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    s.IndexOf("2фа", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    s.IndexOf("otp", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    s.IndexOf("code", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    s.IndexOf("эсэмэс", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    if (!TryScrubRegex(OtpAfterLabelRegex, ref s, "$1[REDACTED_OTP]")) return "[redacted_timeout]";
                    if (!TryScrubRegex(OtpSplitLabelRegex, ref s, "$1[REDACTED_OTP]$2")) return "[redacted_timeout]";
                    if (!TryScrubRegex(OtpBeforeLabelRegex, ref s, "[REDACTED_OTP]$1")) return "[redacted_timeout]";
                }
                if (hasPasswordCue)
                {
                    if (!TryScrubRegex(LeadingPasswordOrPinRegex, ref s, "$1[REDACTED_SECRET]")) return "[redacted_timeout]";
                    if (!TryScrubRegex(TrailingPasswordOrPinRegex, ref s, "[REDACTED_SECRET]$1")) return "[redacted_timeout]";
                }
            }
            bool hasTokenOrSecretCue =
                s.IndexOf("токен", StringComparison.OrdinalIgnoreCase) >= 0 ||
                s.IndexOf("token", StringComparison.OrdinalIgnoreCase) >= 0 ||
                s.IndexOf("секрет", StringComparison.OrdinalIgnoreCase) >= 0 ||
                s.IndexOf("secret", StringComparison.OrdinalIgnoreCase) >= 0 ||
                s.IndexOf("api_key", StringComparison.OrdinalIgnoreCase) >= 0 ||
                s.IndexOf("api-key", StringComparison.OrdinalIgnoreCase) >= 0 ||
                s.IndexOf("apikey", StringComparison.OrdinalIgnoreCase) >= 0 ||
                s.IndexOf("private_key", StringComparison.OrdinalIgnoreCase) >= 0 ||
                s.IndexOf("private-key", StringComparison.OrdinalIgnoreCase) >= 0;

            if (hasTokenOrSecretCue)
            {
                if (s.IndexOf(':') >= 0 || s.IndexOf('=') >= 0 || s.IndexOf('-') >= 0 ||
                    s.IndexOf('\u2013') >= 0 || s.IndexOf('\u2014') >= 0)
                {
                    if (!TryScrubRegex(LeadingTokenOrSecretExplicitDelimRegex, ref s, "$1[REDACTED_SECRET]")) return "[redacted_timeout]";
                }
                if (!TryScrubRegex(SpaceDelimitedTokenOrSecretRegex, ref s, "$1[REDACTED_SECRET]")) return "[redacted_timeout]";
            }

            if (stripNewlines)
            {
                var sb = new StringBuilder(s.Length);
                for (int i = 0; i < s.Length; i++)
                {
                    char c = s[i];
                    if (c == '\r' || c == '\n' || c == '\u0085' || c == '\u2028' || c == '\u2029')
                    {
                        if (sb.Length > 0 && sb[sb.Length - 1] != ' ')
                        {
                            sb.Append(' ');
                        }
                    }
                    else if (c < 0x20 && c != '\t')
                    {
                        sb.Append(' ');
                    }
                    else
                    {
                        sb.Append(c);
                    }
                }
                return sb.ToString();
            }

            return s;
        }

        private static bool HasAnyAsciiDigit(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c >= '0' && c <= '9')
                {
                    return true;
                }
            }
            return false;
        }

        internal static string ReplaceShortSecretBoundaryAware(string source, string secret, string replacement)
        {
            if (string.IsNullOrEmpty(source) || string.IsNullOrEmpty(secret)) return source;
            int idx = source.IndexOf(secret, StringComparison.Ordinal);
            if (idx < 0) return source;

            StringBuilder sb = null;
            int pos = 0;
            while (idx >= 0)
            {
                int end = idx + secret.Length;
                bool leftOk = (idx == 0) || !IsShortSecretWordChar(source[idx - 1]);
                bool rightOk = (end >= source.Length) || !IsShortSecretWordChar(source[end]);
                if (leftOk && rightOk)
                {
                    if (sb == null) sb = new StringBuilder(source.Length + 16);
                    sb.Append(source, pos, idx - pos);
                    sb.Append(replacement);
                    pos = end;
                    idx = source.IndexOf(secret, pos, StringComparison.Ordinal);
                }
                else
                {
                    idx = source.IndexOf(secret, idx + 1, StringComparison.Ordinal);
                }
            }

            if (sb == null) return source;
            sb.Append(source, pos, source.Length - pos);
            return sb.ToString();
        }

        private static bool IsShortSecretWordChar(char c)
        {
            return char.IsLetterOrDigit(c) || c == '_';
        }

        public static string GeneratePromptNonce()
        {
            byte[] bytes = new byte[6];
            lock (RngLock)
            {
                Rng.GetBytes(bytes);
            }

            const string hex = "0123456789abcdef";
            char[] chars = new char[12];
            for (int i = 0; i < 6; i++)
            {
                chars[i * 2] = hex[(bytes[i] >> 4) & 0x0F];
                chars[i * 2 + 1] = hex[bytes[i] & 0x0F];
            }
            return new string(chars);
        }

        public static string SanitizeUntrustedText(string text, string nonce, int maxLen)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;

            string s = ScrubSecretsInternal(text, false);

            var sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '<')
                {
                    sb.Append('[');
                }
                else if (c == '>')
                {
                    sb.Append(']');
                }
                else if (c == '\r')
                {
                    if (i + 1 < s.Length && s[i + 1] == '\n')
                    {
                        continue;
                    }
                    sb.Append('\n');
                }
                else if (c == '\u0085' || c == '\u2028' || c == '\u2029')
                {
                    sb.Append('\n');
                }
                else if (c == '\0' || c == 0x7F)
                {
                    continue;
                }
                else if (IsBidiOrInvisibleFormatChar(c) ||
                         CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.Format)
                {
                    continue;
                }
                else if (c < 0x20 && c != '\n' && c != '\t')
                {
                    sb.Append(' ');
                }
                else
                {
                    sb.Append(c);
                }
            }

            s = sb.ToString();

            if (!string.IsNullOrEmpty(nonce))
            {
                s = ReplaceOrdinalIgnoreCase(s, nonce, "[NONCE_REDACTED]");
            }

            if (s.IndexOf("UNTRUSTED_", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                try
                {
                    s = FlatUntrustedBracketRegex.Replace(s, "[DATA_BOUNDARY");
                    s = UntrustedMarkerRegex.Replace(s, "[DATA_]");
                }
                catch (RegexMatchTimeoutException)
                {
                    s = ReplaceOrdinalIgnoreCase(s, "UNTRUSTED_", "[DATA_]");
                }
            }
            if (s.IndexOf("КОМАНДА", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                try
                {
                    s = UserCmdStartMarkerRegex.Replace(s, "[КОМАНДА]");
                }
                catch (RegexMatchTimeoutException)
                {
                    s = ReplaceOrdinalIgnoreCase(s, "КОМАНДА", "[КОМАНДА]");
                }
            }
            if (s.IndexOf("КОНЕЦ", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                try
                {
                    s = UserCmdEndMarkerRegex.Replace(s, "[КОНЕЦ]");
                }
                catch (RegexMatchTimeoutException)
                {
                    s = ReplaceOrdinalIgnoreCase(s, "КОНЕЦ", "[КОНЕЦ]");
                }
            }

            if (s.IndexOf('[') >= 0)
            {
                for (int pass = 0; pass < 4; pass++)
                {
                    bool changed = false;
                    for (int d = 0; d < TrustedV15Delimiters.Length; d++)
                    {
                        if (s.IndexOf(TrustedV15Delimiters[d], StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            s = ReplaceOrdinalIgnoreCase(s, TrustedV15Delimiters[d], TrustedV15DelimiterReplacements[d]);
                            changed = true;
                        }
                    }
                    if (!changed)
                    {
                        break;
                    }
                }

                // SEC-V17-R1-04: Bounded fixed-point neutralization of forged/nested [VAULT_SECRET_REF_*] tokens
                if (s.IndexOf("[VAULT_SECRET_REF_", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    for (int pass = 0; pass < 6; pass++)
                    {
                        if (s.IndexOf("[VAULT_SECRET_REF_", StringComparison.OrdinalIgnoreCase) < 0)
                        {
                            break;
                        }
                        s = ReplaceOrdinalIgnoreCase(s, "[VAULT_SECRET_REF_", "(vault_ref_blocked_");
                    }
                }
            }

            if (maxLen > 0 && s.Length > maxLen)
            {
                int cut = maxLen;
                if (cut > 0 && char.IsHighSurrogate(s[cut - 1]))
                {
                    cut--;
                }
                s = s.Substring(0, cut);
            }

            return s;
        }

        public static string WrapUntrustedData(string label, string data, string nonce, int maxLen)
        {
            string safeNonce = SanitizeNonceToken(nonce);
            if (safeNonce.Length == 0)
            {
                safeNonce = GeneratePromptNonce();
            }

            string safeLabel = SanitizeLabelToken(label);
            string sanitized;
            const string uiSignalsPrefix = "[UI_STATE_SIGNALS]";
            if (string.Equals(safeLabel, "screen_context_signals", StringComparison.Ordinal) &&
                !string.IsNullOrEmpty(data))
            {
                string trimmedData = data.TrimStart();
                if (trimmedData.StartsWith(uiSignalsPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    string remainder = trimmedData.Substring(uiSignalsPrefix.Length).TrimStart();
                    int payloadBudget = maxLen > 0 ? Math.Max(1, maxLen - uiSignalsPrefix.Length - 1) : 0;
                    string safePayload = SanitizeUntrustedText(remainder, safeNonce, payloadBudget);
                    sanitized = safePayload.Length > 0
                        ? (uiSignalsPrefix + " " + safePayload)
                        : uiSignalsPrefix;
                }
                else
                {
                    sanitized = SanitizeUntrustedText(data, safeNonce, maxLen);
                }
            }
            else
            {
                sanitized = SanitizeUntrustedText(data, safeNonce, maxLen);
            }

            var sb = new StringBuilder(sanitized.Length + safeNonce.Length * 2 + safeLabel.Length + 80);
            sb.Append("[[BEGIN_UNTRUSTED_DATA nonce=").Append(safeNonce);
            if (safeLabel.Length > 0)
            {
                sb.Append(" source=").Append(safeLabel);
            }
            sb.Append("]]\n");
            sb.Append(sanitized);
            if (sanitized.Length > 0 && sanitized[sanitized.Length - 1] != '\n')
            {
                sb.Append('\n');
            }
            sb.Append("[[END_UNTRUSTED_DATA nonce=").Append(safeNonce).Append("]]");
            return sb.ToString();
        }

        public static string RedactIgnoredTranscriptForLog(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return string.Empty;
            string trimmed = text.Trim();
            int words = 0;
            bool inWord = false;
            for (int i = 0; i < trimmed.Length; i++)
            {
                if (!char.IsWhiteSpace(trimmed[i]))
                {
                    if (!inWord)
                    {
                        words++;
                        inWord = true;
                    }
                }
                else
                {
                    inWord = false;
                }
            }
            return "[redacted_ignore chars=" + trimmed.Length + " words=" + words + "]";
        }

        public static string SanitizeWindowDescForLog(string rawDesc)
        {
            if (string.IsNullOrEmpty(rawDesc)) return string.Empty;
            string scrubbed = ScrubSecretsForLog(rawDesc);
            if (scrubbed.Length == 0) return string.Empty;

            // Redact pipe-delimited foreground chat/window titles ("proc | title" -> "proc | [redacted_title]")
            // while preserving process name and any [hwnd=...] diagnostic tags.
            int pipeIdx = scrubbed.IndexOf('|');
            if (pipeIdx >= 0)
            {
                string leftPart = StripParenthesizedAndCollapseSpaces(scrubbed.Substring(0, pipeIdx));
                string rightRaw = scrubbed.Substring(pipeIdx + 1);

                var hwndTokens = new List<string>();
                string rightWithoutHwnd;
                try
                {
                    MatchCollection hwndMatches = HwndTokenRegex.Matches(rightRaw);
                    for (int i = 0; i < hwndMatches.Count; i++)
                    {
                        string tok = hwndMatches[i].Value;
                        if (!string.IsNullOrEmpty(tok))
                        {
                            hwndTokens.Add(tok);
                        }
                    }

                    rightWithoutHwnd = HwndTokenRegex.Replace(rightRaw, string.Empty).Trim();
                }
                catch (RegexMatchTimeoutException)
                {
                    hwndTokens.Clear();
                    rightWithoutHwnd = "[redacted_timeout]";
                }
                var outSb = new StringBuilder(leftPart.Length + 48);
                if (leftPart.Length > 0)
                {
                    outSb.Append(leftPart);
                }
                if (rightWithoutHwnd.Length > 0)
                {
                    if (outSb.Length > 0) outSb.Append(" | ");
                    outSb.Append("[redacted_title]");
                }
                for (int i = 0; i < hwndTokens.Count; i++)
                {
                    if (outSb.Length > 0) outSb.Append(' ');
                    outSb.Append(hwndTokens[i]);
                }
                return outSb.ToString().Trim();
            }

            return StripParenthesizedAndCollapseSpaces(scrubbed);
        }

        private static string StripParenthesizedAndCollapseSpaces(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;

            var sb = new StringBuilder(text.Length);
            int parenDepth = 0;
            bool lastWasSpace = false;

            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '(')
                {
                    parenDepth++;
                    continue;
                }
                if (c == ')')
                {
                    if (parenDepth > 0)
                    {
                        parenDepth--;
                    }
                    continue;
                }
                if (parenDepth > 0)
                {
                    if (c == '[' &&
                        i + 6 <= text.Length &&
                        string.Compare(text, i, "[hwnd=", 0, 6, StringComparison.OrdinalIgnoreCase) == 0)
                    {
                        parenDepth = 0;
                    }
                    else
                    {
                        continue;
                    }
                }

                if (char.IsWhiteSpace(c))
                {
                    if (sb.Length > 0 && !lastWasSpace)
                    {
                        sb.Append(' ');
                        lastWasSpace = true;
                    }
                }
                else
                {
                    sb.Append(c);
                    lastWasSpace = false;
                }
            }

            return sb.ToString().Trim();
        }

        public static bool ValidateSidecarExecutableAndScript(
            string pythonExePath,
            string scriptPath,
            string expectedScriptSha256Hex,
            out string canonicalPython,
            out string canonicalScript,
            out string denyReason)
        {
            canonicalPython = string.Empty;
            canonicalScript = string.Empty;
            denyReason = string.Empty;

            string pyResolved;
            string pyReason;
            if (!ValidateSidecarSingleFile(pythonExePath, "python", out pyResolved, out pyReason))
            {
                denyReason = pyReason;
                return false;
            }

            string pyName = string.Empty;
            try { pyName = Path.GetFileName(pyResolved) ?? string.Empty; } catch { }
            if (!pyName.StartsWith("python", StringComparison.OrdinalIgnoreCase) ||
                !pyName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                denyReason = "python_invalid_executable_name";
                return false;
            }

            string scriptResolved;
            string scriptReason;
            if (!ValidateSidecarSingleFile(scriptPath, "script", out scriptResolved, out scriptReason))
            {
                denyReason = scriptReason;
                return false;
            }

            string scriptName = string.Empty;
            try { scriptName = Path.GetFileName(scriptResolved) ?? string.Empty; } catch { }
            if (!scriptName.EndsWith(".py", StringComparison.OrdinalIgnoreCase))
            {
                denyReason = "script_invalid_extension";
                return false;
            }

            const long maxSidecarScriptBytes = 512L * 1024L;
            try
            {
                var fi = new FileInfo(scriptResolved);
                if (!fi.Exists || fi.Length <= 0L)
                {
                    denyReason = "script_empty_or_missing";
                    return false;
                }
                if (fi.Length > maxSidecarScriptBytes)
                {
                    denyReason = "script_too_large";
                    return false;
                }

                if (!string.IsNullOrWhiteSpace(expectedScriptSha256Hex))
                {
                    string expectedClean = expectedScriptSha256Hex.Trim();
                    string actualHex = ComputeFileSha256Hex(scriptResolved, maxSidecarScriptBytes);
                    if (string.IsNullOrEmpty(actualHex))
                    {
                        denyReason = "script_hash_read_failed";
                        return false;
                    }
                    if (!string.Equals(actualHex, expectedClean, StringComparison.OrdinalIgnoreCase))
                    {
                        denyReason = "script_sha256_mismatch";
                        return false;
                    }
                }
            }
            catch
            {
                denyReason = "script_inspect_failed";
                return false;
            }

            canonicalPython = pyResolved;
            canonicalScript = scriptResolved;
            return true;
        }

        private static bool ValidateSidecarSingleFile(
            string rawPath,
            string kindPrefix,
            out string resolvedPath,
            out string denyReason)
        {
            resolvedPath = string.Empty;
            denyReason = string.Empty;

            if (string.IsNullOrWhiteSpace(rawPath))
            {
                denyReason = kindPrefix + "_empty_path";
                return false;
            }
            if (rawPath.IndexOf('\0') >= 0)
            {
                denyReason = kindPrefix + "_invalid_null_char";
                return false;
            }

            string probe = rawPath.Trim().Trim('"');
            if (probe.Length == 0)
            {
                denyReason = kindPrefix + "_empty_path";
                return false;
            }
            if (HasTrailingDotOrSpaceViolation(probe))
            {
                denyReason = kindPrefix + "_trailing_dot_or_space";
                return false;
            }
            if (IsUncOrDevicePath(probe))
            {
                denyReason = kindPrefix + "_unc_or_device_blocked";
                return false;
            }
            if (HasNtfsAlternateDataStream(probe))
            {
                denyReason = kindPrefix + "_ads_blocked";
                return false;
            }
            if (!IsDriveRootedPath(probe))
            {
                denyReason = kindPrefix + "_not_absolute";
                return false;
            }

            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(probe);
            }
            catch
            {
                denyReason = kindPrefix + "_invalid_path";
                return false;
            }

            if (IsUncOrDevicePath(fullPath))
            {
                denyReason = kindPrefix + "_unc_or_device_blocked";
                return false;
            }
            if (HasNtfsAlternateDataStream(fullPath))
            {
                denyReason = kindPrefix + "_ads_blocked";
                return false;
            }
            if (HasReservedDeviceSegment(fullPath))
            {
                denyReason = kindPrefix + "_reserved_device";
                return false;
            }
            if (!File.Exists(fullPath))
            {
                denyReason = kindPrefix + "_not_found";
                return false;
            }
            if (HasReparsePointInHierarchy(fullPath))
            {
                denyReason = kindPrefix + "_reparse_point_blocked";
                return false;
            }

            string finalPath;
            if (NativeMethods.TryGetFinalPathName(fullPath, out finalPath) && !string.IsNullOrWhiteSpace(finalPath))
            {
                if (IsUncOrDevicePath(finalPath))
                {
                    denyReason = kindPrefix + "_unc_resolved_target";
                    return false;
                }
                if (HasNtfsAlternateDataStream(finalPath))
                {
                    denyReason = kindPrefix + "_ads_blocked";
                    return false;
                }
                if (HasReparsePointInHierarchy(finalPath))
                {
                    denyReason = kindPrefix + "_reparse_point_blocked";
                    return false;
                }
                resolvedPath = finalPath;
            }
            else
            {
                resolvedPath = fullPath;
            }

            return true;
        }

        private static bool IsDriveRootedPath(string path)
        {
            if (string.IsNullOrEmpty(path) || path.Length < 3) return false;
            return IsAsciiLetter(path[0]) && path[1] == ':' && (path[2] == '\\' || path[2] == '/');
        }

        public static bool HasReparsePointInHierarchy(string fullPath)
        {
            if (string.IsNullOrWhiteSpace(fullPath)) return true;

            string cur = fullPath.Trim();
            try
            {
                if (!Path.IsPathRooted(cur))
                {
                    cur = Path.GetFullPath(cur);
                }
            }
            catch
            {
                return true;
            }

            cur = cur.TrimEnd('\\', '/');
            int guard = 0;
            while (!string.IsNullOrEmpty(cur) && cur.Length > 3 && guard < 128)
            {
                guard++;
                if (IsReparsePointPath(cur))
                {
                    return true;
                }

                string parent = null;
                try
                {
                    parent = Path.GetDirectoryName(cur);
                }
                catch
                {
                    return true;
                }

                if (string.IsNullOrEmpty(parent))
                {
                    break;
                }
                string parentTrim = parent.TrimEnd('\\', '/');
                if (string.Equals(parentTrim, cur, StringComparison.OrdinalIgnoreCase))
                {
                    break;
                }
                cur = parentTrim;
            }

            if (guard >= 128)
            {
                return true;
            }

            return false;
        }

        private static string ComputeFileSha256Hex(string filePath, long maxBytes)
        {
            try
            {
                using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    if (fs.Length <= 0L || fs.Length > maxBytes)
                    {
                        return string.Empty;
                    }

                    using (var sha = SHA256.Create())
                    {
                        byte[] buf = new byte[16384];
                        long totalRead = 0L;
                        while (true)
                        {
                            int n = fs.Read(buf, 0, buf.Length);
                            if (n <= 0) break;
                            totalRead += n;
                            if (totalRead > maxBytes)
                            {
                                return string.Empty;
                            }
                            sha.TransformBlock(buf, 0, n, null, 0);
                        }
                        sha.TransformFinalBlock(new byte[0], 0, 0);
                        byte[] hash = sha.Hash;
                        if (hash == null || hash.Length == 0) return string.Empty;

                        const string hex = "0123456789abcdef";
                        char[] chars = new char[hash.Length * 2];
                        for (int i = 0; i < hash.Length; i++)
                        {
                            chars[i * 2] = hex[(hash[i] >> 4) & 0x0F];
                            chars[i * 2 + 1] = hex[hash[i] & 0x0F];
                        }
                        return new string(chars);
                    }
                }
            }
            catch
            {
                return string.Empty;
            }
        }

        public static bool IsAllowedGeminiWsHost(Uri uri)
        {
            if (uri == null || !uri.IsAbsoluteUri)
            {
                return false;
            }

            if (!string.Equals(uri.Scheme, "wss", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (!string.IsNullOrEmpty(uri.UserInfo))
            {
                return false;
            }

            if (uri.Port != 443)
            {
                return false;
            }

            if (uri.IsLoopback || uri.HostNameType != UriHostNameType.Dns)
            {
                return false;
            }

            string host = uri.Host ?? string.Empty;
            string dnsHost = uri.DnsSafeHost ?? string.Empty;
            if (!string.Equals(host, "generativelanguage.googleapis.com", StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(dnsHost, "generativelanguage.googleapis.com", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            string orig = uri.OriginalString ?? string.Empty;
            for (int i = 0; i < orig.Length; i++)
            {
                char c = orig[i];
                if (c < 0x20 || c == 0x7F || c == '\\')
                {
                    return false;
                }
            }

            // Reject ANY '@' in authority (before path/query/fragment), including empty-userinfo "wss://@host/..."
            int schemeEnd = orig.IndexOf("://", StringComparison.Ordinal);
            if (schemeEnd < 0)
            {
                return false;
            }
            int authStart = schemeEnd + 3;
            int pathStart = orig.IndexOfAny(new char[] { '/', '?', '#' }, authStart);
            int authEnd = (pathStart >= 0) ? pathStart : orig.Length;
            if (orig.IndexOf('@', authStart, authEnd - authStart) >= 0)
            {
                return false;
            }

            // Enforce strict /ws/ endpoint prefix and reject any path traversal (.., %2e, %2f, %5c)
            string absPath = uri.AbsolutePath ?? string.Empty;
            if (!absPath.StartsWith("/ws/", StringComparison.Ordinal) || absPath.Length <= 4)
            {
                return false;
            }
            if (absPath.IndexOf("..", StringComparison.Ordinal) >= 0 ||
                absPath.IndexOf("%2e", StringComparison.OrdinalIgnoreCase) >= 0 ||
                absPath.IndexOf("%5c", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return false;
            }

            if (pathStart < 0 || orig[pathStart] != '/')
            {
                return false;
            }
            int rawPathEnd = orig.IndexOfAny(new char[] { '?', '#' }, pathStart);
            if (rawPathEnd < 0) rawPathEnd = orig.Length;
            string rawPath = orig.Substring(pathStart, rawPathEnd - pathStart);
            if (!rawPath.StartsWith("/ws/", StringComparison.Ordinal) ||
                rawPath.IndexOf("..", StringComparison.Ordinal) >= 0 ||
                rawPath.IndexOf("%2e", StringComparison.OrdinalIgnoreCase) >= 0 ||
                rawPath.IndexOf("%2f", StringComparison.OrdinalIgnoreCase) >= 0 ||
                rawPath.IndexOf("%5c", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return false;
            }

            return true;
        }

        public static bool IsAllowedAiEndpointUri(Uri uri, bool allowLoopbackLocalAi)
        {
            if (uri == null || !uri.IsAbsoluteUri)
            {
                return false;
            }

            if (HasUnsafeUriStructure(uri))
            {
                return false;
            }

            // Never allow CDP remote-debugging port 9222 as an AI endpoint (even on loopback)
            if (uri.Port == 9222)
            {
                return false;
            }

            string scheme = (uri.Scheme ?? string.Empty).ToLowerInvariant();
            if (scheme != "https" && scheme != "http")
            {
                return false;
            }

            string rawHost = uri.DnsSafeHost;
            if (string.IsNullOrEmpty(rawHost))
            {
                rawHost = uri.Host;
            }
            string host = (rawHost ?? string.Empty).Trim().Trim('[', ']').TrimEnd('.').ToLowerInvariant();
            if (host.Length == 0)
            {
                return false;
            }

            for (int i = 0; i < host.Length; i++)
            {
                char ch = host[i];
                if (ch <= 0x20 || ch == '\\' || ch == '/' || ch == '@' || ch == '?' || ch == '#')
                {
                    return false;
                }
            }

            IPAddress literalIp;
            bool isIpLiteral = IPAddress.TryParse(host, out literalIp);
            if (isIpLiteral &&
                literalIp.AddressFamily == AddressFamily.InterNetwork &&
                (host.IndexOf('.') < 0 || host.IndexOf("0x", StringComparison.OrdinalIgnoreCase) >= 0))
            {
                return false;
            }

            bool isExplicitLoopback =
                string.Equals(host, "localhost", StringComparison.Ordinal) ||
                string.Equals(host, "127.0.0.1", StringComparison.Ordinal) ||
                string.Equals(host, "::1", StringComparison.Ordinal);

            bool isAnyLoopback =
                isExplicitLoopback ||
                string.Equals(host, "ip6-localhost", StringComparison.Ordinal) ||
                string.Equals(host, "ip6-loopback", StringComparison.Ordinal) ||
                host.EndsWith(".localhost", StringComparison.Ordinal) ||
                (isIpLiteral && IPAddress.IsLoopback(literalIp));

            if (isAnyLoopback)
            {
                if (!allowLoopbackLocalAi || !isExplicitLoopback)
                {
                    return false;
                }
                if (uri.Port < 1 || uri.Port > 65535 || uri.Port == 9222)
                {
                    return false;
                }
                return true;
            }

            // Non-loopback AI providers MUST use HTTPS on standard TLS ports
            if (scheme != "https")
            {
                return false;
            }
            if (uri.Port != 443 && uri.Port != 8443)
            {
                return false;
            }

            if (host == "metadata" ||
                host == "metadata.google.internal" ||
                host.EndsWith(".local", StringComparison.Ordinal) ||
                host.EndsWith(".internal", StringComparison.Ordinal) ||
                host.EndsWith(".localdomain", StringComparison.Ordinal) ||
                host.EndsWith(".home.arpa", StringComparison.Ordinal))
            {
                return false;
            }

            if (isIpLiteral)
            {
                return !IsBlockedIpAddress(literalIp);
            }

            if (host.IndexOf('.') < 0)
            {
                return false;
            }

            if (KnownPublicAiEndpointHosts.Contains(host))
            {
                return true;
            }

            string webReason;
            return IsSafePublicWebUri(uri, out webReason);
        }

        public static bool IsAllowedUpdateUri(Uri uri)
        {
            if (uri == null || !uri.IsAbsoluteUri)
            {
                return false;
            }

            if (!string.Equals(uri.Scheme, "https", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (uri.Port != 443)
            {
                return false;
            }

            if (uri.IsLoopback || uri.HostNameType != UriHostNameType.Dns)
            {
                return false;
            }

            if (HasUnsafeUriStructure(uri))
            {
                return false;
            }

            string host = (uri.Host ?? string.Empty).Trim().TrimEnd('.').ToLowerInvariant();
            string dnsHost = (uri.DnsSafeHost ?? string.Empty).Trim().TrimEnd('.').ToLowerInvariant();
            if (host.Length == 0 || !string.Equals(host, dnsHost, StringComparison.Ordinal))
            {
                return false;
            }

            if (string.Equals(host, PinnedUpdateWorkerHost, StringComparison.Ordinal))
            {
                return true;
            }

            if (AllowedUpdateCdnHosts.Contains(host))
            {
                return true;
            }

            string orig = uri.OriginalString ?? string.Empty;
            if (orig.IndexOf("%2f", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return false;
            }

            string absPath = uri.AbsolutePath ?? string.Empty;
            if (string.Equals(host, "github.com", StringComparison.Ordinal))
            {
                return MatchesPinnedPathPrefix(absPath, PinnedGitHubReleasesPathPrefix);
            }

            if (string.Equals(host, "api.github.com", StringComparison.Ordinal))
            {
                return MatchesPinnedPathPrefix(absPath, PinnedGitHubApiReleasesPathPrefix);
            }

            return false;
        }

        private static bool MatchesPinnedPathPrefix(string absPath, string pinnedPrefix)
        {
            if (string.IsNullOrEmpty(absPath) || string.IsNullOrEmpty(pinnedPrefix))
            {
                return false;
            }
            if (string.Equals(absPath, pinnedPrefix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            return absPath.StartsWith(pinnedPrefix + "/", StringComparison.OrdinalIgnoreCase);
        }

        private static bool HasUnsafeUriStructure(Uri uri)
        {
            if (uri == null) return true;
            if (!string.IsNullOrEmpty(uri.UserInfo)) return true;

            string orig = uri.OriginalString ?? string.Empty;
            for (int i = 0; i < orig.Length; i++)
            {
                char c = orig[i];
                if (c < 0x20 || c == 0x7F || c == '\\')
                {
                    return true;
                }
            }

            int schemeEnd = orig.IndexOf("://", StringComparison.Ordinal);
            if (schemeEnd < 0) return true;

            int authStart = schemeEnd + 3;
            int pathStart = orig.IndexOfAny(new char[] { '/', '?', '#' }, authStart);
            int authEnd = (pathStart >= 0) ? pathStart : orig.Length;
            if (authEnd <= authStart) return true;

            // Reject ANY '@' in authority (including empty-userinfo "https://@host/...")
            if (orig.IndexOf('@', authStart, authEnd - authStart) >= 0)
            {
                return true;
            }

            string absPath = uri.AbsolutePath ?? string.Empty;
            if (absPath.IndexOf("..", StringComparison.Ordinal) >= 0 ||
                absPath.IndexOf("%2e", StringComparison.OrdinalIgnoreCase) >= 0 ||
                absPath.IndexOf("%5c", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }

            if (pathStart >= 0 && orig[pathStart] == '/')
            {
                int rawPathEnd = orig.IndexOfAny(new char[] { '?', '#' }, pathStart);
                if (rawPathEnd < 0) rawPathEnd = orig.Length;
                string rawPath = orig.Substring(pathStart, rawPathEnd - pathStart);
                if (rawPath.IndexOf("..", StringComparison.Ordinal) >= 0 ||
                    rawPath.IndexOf("%2e", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    rawPath.IndexOf("%5c", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
            }

            return false;
        }

        private static string[] BuildProtectedAppBaseDirPrefixes()
        {
            var prefixes = new List<string>();
            try
            {
                string baseDir = AppDomain.CurrentDomain.BaseDirectory;
                if (!string.IsNullOrWhiteSpace(baseDir))
                {
                    string full = Path.GetFullPath(baseDir).Replace('/', '\\').TrimEnd('\\');
                    if (full.Length > 3)
                    {
                        string normLower = full.ToLowerInvariant() + "\\";
                        prefixes.Add(normLower);

                        string phys;
                        if (NativeMethods.TryGetFinalPathName(full, out phys) && !string.IsNullOrWhiteSpace(phys))
                        {
                            string physNorm = phys.Replace('/', '\\').TrimEnd('\\');
                            if (physNorm.Length > 3)
                            {
                                string physLower = physNorm.ToLowerInvariant() + "\\";
                                if (!string.Equals(physLower, normLower, StringComparison.Ordinal))
                                {
                                    prefixes.Add(physLower);
                                }
                            }
                        }
                    }
                }
            }
            catch { }
            return prefixes.ToArray();
        }

        public static string SanitizeOverlayText(string rawText)
        {
            if (string.IsNullOrEmpty(rawText)) return string.Empty;

            string scrubbed = ScrubSecretsForLog(rawText);
            if (string.IsNullOrEmpty(scrubbed)) return string.Empty;

            var sb = new StringBuilder(Math.Min(scrubbed.Length, 320));
            bool lastWasSpace = true;
            for (int i = 0; i < scrubbed.Length; i++)
            {
                char c = scrubbed[i];
                if (c < 0x20 || c == 0x7F || c == '\u0085' || c == '\u2028' || c == '\u2029')
                {
                    if (!lastWasSpace && sb.Length > 0)
                    {
                        sb.Append(' ');
                        lastWasSpace = true;
                    }
                    continue;
                }

                if (IsBidiOrInvisibleFormatChar(c))
                {
                    continue;
                }

                UnicodeCategory cat = CharUnicodeInfo.GetUnicodeCategory(c);
                if (cat == UnicodeCategory.Control ||
                    cat == UnicodeCategory.Format ||
                    cat == UnicodeCategory.LineSeparator ||
                    cat == UnicodeCategory.ParagraphSeparator)
                {
                    continue;
                }

                if (char.IsWhiteSpace(c) || cat == UnicodeCategory.SpaceSeparator)
                {
                    if (!lastWasSpace && sb.Length > 0)
                    {
                        sb.Append(' ');
                        lastWasSpace = true;
                    }
                    continue;
                }

                sb.Append(c);
                lastWasSpace = false;
            }

            string cleaned = sb.ToString().Trim();
            const int maxOverlayChars = 280;
            if (cleaned.Length > maxOverlayChars)
            {
                int cut = maxOverlayChars - 1;
                if (cut > 0 && char.IsHighSurrogate(cleaned[cut - 1]))
                {
                    cut--;
                }
                cleaned = cleaned.Substring(0, cut).TrimEnd() + "\u2026";
            }

            return cleaned;
        }

        public static string SanitizeExtractedScreenText(string rawText, int maxChars)
        {
            if (string.IsNullOrEmpty(rawText)) return string.Empty;

            string scrubbed = ScrubSecretsPreserveNewlines(rawText);
            if (string.IsNullOrEmpty(scrubbed)) return string.Empty;

            var sb = new StringBuilder(scrubbed.Length);
            int consecutiveNewlines = 0;
            for (int i = 0; i < scrubbed.Length; i++)
            {
                char c = scrubbed[i];
                if (c == '\0')
                {
                    continue;
                }
                if (c == '\r')
                {
                    if (i + 1 < scrubbed.Length && scrubbed[i + 1] == '\n')
                    {
                        continue;
                    }
                    c = '\n';
                }
                else if (c == '\u0085' || c == '\u2028' || c == '\u2029')
                {
                    c = '\n';
                }

                if (c == '\n')
                {
                    if (consecutiveNewlines < 2)
                    {
                        sb.Append('\n');
                        consecutiveNewlines++;
                    }
                    continue;
                }

                if (IsBidiOrInvisibleFormatChar(c))
                {
                    continue;
                }

                if (c < 0x20 && c != '\t')
                {
                    sb.Append(' ');
                    consecutiveNewlines = 0;
                    continue;
                }

                if (c == 0x7F)
                {
                    continue;
                }

                UnicodeCategory cat = CharUnicodeInfo.GetUnicodeCategory(c);
                if (cat == UnicodeCategory.Control && c != '\t')
                {
                    continue;
                }
                if (cat == UnicodeCategory.Format)
                {
                    continue;
                }

                sb.Append(c);
                consecutiveNewlines = 0;
            }

            string cleaned = sb.ToString().Trim();
            if (maxChars > 0 && cleaned.Length > maxChars)
            {
                int cut = maxChars;
                if (cut > 0 && char.IsHighSurrogate(cleaned[cut - 1]))
                {
                    cut--;
                }
                cleaned = cleaned.Substring(0, cut).TrimEnd();
            }

            return cleaned;
        }

        private static bool IsBidiOrInvisibleFormatChar(char c)
        {
            return (c >= '\u200B' && c <= '\u200F') ||
                   (c >= '\u202A' && c <= '\u202E') ||
                   (c >= '\u2066' && c <= '\u2069') ||
                   c == '\u061C' ||
                   c == '\u00AD' ||
                   c == '\u034F' ||
                   c == '\u180E' ||
                   c == '\u2060' ||
                   c == '\uFEFF' ||
                   c == '\uFFFC' ||
                   c == '\uFFFD';
        }

        public static bool IsSafePublicWebUri(Uri uri, out string reason)
        {
            reason = string.Empty;
            if (uri == null)
            {
                reason = "null_uri";
                return false;
            }
            if (!uri.IsAbsoluteUri)
            {
                reason = "relative_uri";
                return false;
            }

            string scheme = (uri.Scheme ?? string.Empty).ToLowerInvariant();
            if (scheme != "http" && scheme != "https")
            {
                reason = "disallowed_scheme";
                return false;
            }

            if (!string.IsNullOrEmpty(uri.UserInfo))
            {
                reason = "userinfo_not_allowed";
                return false;
            }

            if (!AllowedPublicWebPorts.Contains(uri.Port))
            {
                reason = "disallowed_port";
                return false;
            }

            string rawHost = uri.DnsSafeHost;
            if (string.IsNullOrEmpty(rawHost))
            {
                rawHost = uri.Host;
            }
            string host = (rawHost ?? string.Empty).Trim().Trim('[', ']').TrimEnd('.').ToLowerInvariant();
            if (host.Length == 0)
            {
                reason = "empty_host";
                return false;
            }

            for (int i = 0; i < host.Length; i++)
            {
                char ch = host[i];
                if (ch <= 0x20 || ch == '\\' || ch == '/' || ch == '@' || ch == '?' || ch == '#')
                {
                    reason = "invalid_host_char";
                    return false;
                }
            }

            if (host == "localhost" ||
                host == "ip6-localhost" ||
                host == "ip6-loopback" ||
                host == "metadata" ||
                host == "metadata.google.internal" ||
                host.EndsWith(".localhost", StringComparison.Ordinal) ||
                host.EndsWith(".local", StringComparison.Ordinal) ||
                host.EndsWith(".internal", StringComparison.Ordinal) ||
                host.EndsWith(".localdomain", StringComparison.Ordinal) ||
                host.EndsWith(".home.arpa", StringComparison.Ordinal))
            {
                reason = "blocked_local_hostname";
                return false;
            }

            IPAddress literalIp;
            if (IPAddress.TryParse(host, out literalIp))
            {
                // Block obfuscated integer/hex/short IPv4 representations like 2130706433 or 0x7f000001
                if (literalIp.AddressFamily == AddressFamily.InterNetwork &&
                    (host.IndexOf('.') < 0 || host.IndexOf("0x", StringComparison.OrdinalIgnoreCase) >= 0))
                {
                    reason = "obfuscated_ip_literal";
                    return false;
                }

                if (IsBlockedIpAddress(literalIp))
                {
                    reason = "blocked_ip";
                    return false;
                }
                return true;
            }

            // Reject single-label intranet hostnames
            if (host.IndexOf('.') < 0)
            {
                reason = "single_label_host";
                return false;
            }

            IPAddress[] resolved = null;
            try
            {
                IAsyncResult ar = Dns.BeginGetHostAddresses(host, null, null);
                if (!ar.AsyncWaitHandle.WaitOne(2500))
                {
                    reason = "dns_timeout";
                    return false;
                }
                resolved = Dns.EndGetHostAddresses(ar);
            }
            catch
            {
                reason = "dns_resolution_failed";
                return false;
            }

            if (resolved == null || resolved.Length == 0)
            {
                reason = "dns_empty";
                return false;
            }

            for (int i = 0; i < resolved.Length; i++)
            {
                if (IsBlockedIpAddress(resolved[i]))
                {
                    reason = "blocked_resolved_ip";
                    return false;
                }
            }

            return true;
        }

        public static bool IsBlockedIpAddress(IPAddress ip)
        {
            if (ip == null) return true;

            if (ip.AddressFamily == AddressFamily.InterNetwork)
            {
                byte[] b = ip.GetAddressBytes();
                return IsBlockedIPv4Bytes(b[0], b[1], b[2], b[3]);
            }

            if (ip.AddressFamily == AddressFamily.InterNetworkV6)
            {
                if (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.IPv6None) || ip.Equals(IPAddress.IPv6Any))
                {
                    return true;
                }

                byte[] b = ip.GetAddressBytes();
                if (b.Length != 16) return true;

                // All-zero (::) and ::1
                bool first12Zero = true;
                for (int i = 0; i < 12; i++)
                {
                    if (b[i] != 0)
                    {
                        first12Zero = false;
                        break;
                    }
                }
                if (first12Zero)
                {
                    // ::, ::1, and deprecated IPv4-compatible IPv6 ::a.b.c.d
                    return true;
                }

                // IPv4-mapped IPv6 ::ffff:a.b.c.d
                bool first10Zero = true;
                for (int i = 0; i < 10; i++)
                {
                    if (b[i] != 0)
                    {
                        first10Zero = false;
                        break;
                    }
                }
                if (first10Zero && b[10] == 0xFF && b[11] == 0xFF)
                {
                    return IsBlockedIPv4Bytes(b[12], b[13], b[14], b[15]);
                }

                // NAT64 well-known prefix 64:ff9b::/96
                if (b[0] == 0x00 && b[1] == 0x64 && b[2] == 0xFF && b[3] == 0x9B &&
                    b[4] == 0 && b[5] == 0 && b[6] == 0 && b[7] == 0 &&
                    b[8] == 0 && b[9] == 0 && b[10] == 0 && b[11] == 0)
                {
                    return IsBlockedIPv4Bytes(b[12], b[13], b[14], b[15]);
                }

                // 6to4 (2002::/16) with embedded IPv4
                if (b[0] == 0x20 && b[1] == 0x02)
                {
                    if (IsBlockedIPv4Bytes(b[2], b[3], b[4], b[5]))
                    {
                        return true;
                    }
                }

                // Teredo tunneling (2001:0000::/32)
                if (b[0] == 0x20 && b[1] == 0x01 && b[2] == 0x00 && b[3] == 0x00)
                {
                    return true;
                }

                // Link-Local fe80::/10
                if (b[0] == 0xFE && (b[1] & 0xC0) == 0x80)
                {
                    return true;
                }

                // Site-Local (deprecated) fec0::/10
                if (b[0] == 0xFE && (b[1] & 0xC0) == 0xC0)
                {
                    return true;
                }

                // Unique Local Address (ULA) fc00::/7
                if ((b[0] & 0xFE) == 0xFC)
                {
                    return true;
                }

                // Multicast ff00::/8
                if (b[0] == 0xFF)
                {
                    return true;
                }

                // Discard-only 100::/64
                if (b[0] == 0x01 && b[1] == 0x00 && b[2] == 0 && b[3] == 0 &&
                    b[4] == 0 && b[5] == 0 && b[6] == 0 && b[7] == 0)
                {
                    return true;
                }

                return false;
            }

            // Fail-closed for any unknown address family
            return true;
        }

        private static bool IsBlockedIPv4Bytes(byte b0, byte b1, byte b2, byte b3)
        {
            // 0.0.0.0/8 (Unspecified / this network)
            if (b0 == 0) return true;
            // 10.0.0.0/8 (RFC1918)
            if (b0 == 10) return true;
            // 100.64.0.0/10 (CGNAT RFC 6598)
            if (b0 == 100 && (b1 & 0xC0) == 64) return true;
            // 127.0.0.0/8 (Loopback)
            if (b0 == 127) return true;
            // 169.254.0.0/16 (Link-Local / Cloud IMDS)
            if (b0 == 169 && b1 == 254) return true;
            // 172.16.0.0/12 (RFC1918)
            if (b0 == 172 && b1 >= 16 && b1 <= 31) return true;
            // 192.0.0.0/24 (IETF Protocol Assignments)
            if (b0 == 192 && b1 == 0 && b2 == 0) return true;
            // 192.168.0.0/16 (RFC1918)
            if (b0 == 192 && b1 == 168) return true;
            // 224.0.0.0/4 (Multicast) and 240.0.0.0/4 (Reserved + 255.255.255.255 Broadcast)
            if (b0 >= 224) return true;
            // Unused param safeguard: b3 is valid for all public hosts
            return (b0 == 192 && b1 == 0 && b2 == 2 && b3 == 0);
        }

        public static bool ValidateFilePathPolicy(
            string rawResolvedPath,
            bool isWrite,
            out string canonicalPath,
            out string denyReason)
        {
            canonicalPath = string.Empty;
            denyReason = string.Empty;

            if (string.IsNullOrWhiteSpace(rawResolvedPath))
            {
                denyReason = "empty_path";
                return false;
            }

            if (rawResolvedPath.IndexOf('\0') >= 0)
            {
                denyReason = "invalid_null_char";
                return false;
            }

            string probe = rawResolvedPath.Trim('"');
            if (probe.Length == 0)
            {
                denyReason = "empty_path";
                return false;
            }

            if (HasTrailingDotOrSpaceViolation(probe))
            {
                denyReason = "trailing_dot_or_space";
                return false;
            }

            if (IsUncOrDevicePath(probe))
            {
                denyReason = "unc_or_device_path";
                return false;
            }

            if (HasNtfsAlternateDataStream(probe))
            {
                denyReason = "ntfs_ads_blocked";
                return false;
            }

            string expanded = probe;
            if (expanded == "~")
            {
                expanded = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            }
            else if (expanded.StartsWith("~\\", StringComparison.Ordinal) || expanded.StartsWith("~/", StringComparison.Ordinal))
            {
                expanded = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), expanded.Substring(2));
            }
            if (expanded.IndexOf('%') >= 0)
            {
                expanded = Environment.ExpandEnvironmentVariables(expanded);
                if (HasTrailingDotOrSpaceViolation(expanded))
                {
                    denyReason = "trailing_dot_or_space";
                    return false;
                }
                if (IsUncOrDevicePath(expanded))
                {
                    denyReason = "unc_or_device_path";
                    return false;
                }
                if (HasNtfsAlternateDataStream(expanded))
                {
                    denyReason = "ntfs_ads_blocked";
                    return false;
                }
            }

            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(expanded);
            }
            catch
            {
                denyReason = "invalid_path";
                return false;
            }

            if (IsUncOrDevicePath(fullPath))
            {
                denyReason = "unc_or_device_path";
                return false;
            }
            if (HasNtfsAlternateDataStream(fullPath))
            {
                denyReason = "ntfs_ads_blocked";
                return false;
            }
            if (HasReservedDeviceSegment(fullPath))
            {
                denyReason = "reserved_device_name";
                return false;
            }

            // Check logical fullPath BEFORE physical resolution as defense-in-depth
            string preReason;
            if (!CheckCanonicalPathAgainstDenylists(fullPath, isWrite, out preReason))
            {
                denyReason = preReason;
                return false;
            }

            // Resolve physical canonical path (symlinks, junctions, 8.3 short names) via GetFinalPathNameByHandleW
            string resolvedPhysical;
            bool resolvedOk = TryResolvePhysicalPath(fullPath, out resolvedPhysical);
            if (!resolvedOk)
            {
                // If it's a dangling reparse point, block it explicitly
                if (IsReparsePointPath(fullPath))
                {
                    denyReason = "dangling_reparse_point";
                    return false;
                }
                resolvedPhysical = fullPath;
            }

            if (IsUncOrDevicePath(resolvedPhysical))
            {
                denyReason = "unc_resolved_target";
                return false;
            }
            if (HasNtfsAlternateDataStream(resolvedPhysical))
            {
                denyReason = "ntfs_ads_blocked";
                return false;
            }

            string postReason;
            if (!CheckCanonicalPathAgainstDenylists(resolvedPhysical, isWrite, out postReason))
            {
                denyReason = postReason;
                return false;
            }

            canonicalPath = resolvedPhysical;
            return true;
        }

        private static bool CheckCanonicalPathAgainstDenylists(string fullPath, bool isWrite, out string denyReason)
        {
            denyReason = string.Empty;
            string norm = fullPath.Replace('/', '\\').TrimEnd('\\');
            string normLower = norm.ToLowerInvariant();
            string normDirProbe = normLower + "\\";

            // 1. Secret directories (blocked for BOTH read and write)
            for (int i = 0; i < SecretDirFragments.Length; i++)
            {
                if (normDirProbe.IndexOf(SecretDirFragments[i], StringComparison.Ordinal) >= 0)
                {
                    denyReason = "protected_secret_dir";
                    return false;
                }
            }

            // 2. Secret file names & extensions (blocked for BOTH read and write)
            string fileName = string.Empty;
            try
            {
                fileName = Path.GetFileName(norm).ToLowerInvariant();
            }
            catch
            {
                fileName = string.Empty;
            }

            if (fileName.Length > 0)
            {
                if (SecretExactFileNames.Contains(fileName))
                {
                    denyReason = "protected_secret_file";
                    return false;
                }

                for (int i = 0; i < SecretFileNamePrefixes.Length; i++)
                {
                    if (fileName.StartsWith(SecretFileNamePrefixes[i], StringComparison.Ordinal))
                    {
                        denyReason = "protected_secret_file";
                        return false;
                    }
                }

                string ext = string.Empty;
                try
                {
                    ext = Path.GetExtension(fileName).ToLowerInvariant();
                }
                catch { }
                if (ext.Length > 0 && SecretFileExtensions.Contains(ext))
                {
                    denyReason = "protected_secret_extension";
                    return false;
                }
            }

            // 2b. Protect DeskDive roaming data directory (DPAPI vaults, personal KB, temp/quarantine files) for BOTH read and write,
            // while keeping non-secret .log files under \Logs\ readable if needed.
            if (normDirProbe.IndexOf(@"\appdata\roaming\deskdive\", StringComparison.Ordinal) >= 0)
            {
                bool isReadableNonSecretLog = !isWrite &&
                                              normDirProbe.IndexOf(@"\appdata\roaming\deskdive\logs\", StringComparison.Ordinal) >= 0 &&
                                              fileName.EndsWith(".log", StringComparison.Ordinal);
                if (!isReadableNonSecretLog)
                {
                    denyReason = "protected_secret_dir";
                    return false;
                }
            }

            // 3. Persistence & system directories (blocked for write)
            if (isWrite)
            {
                for (int i = 0; i < PersistenceWriteDirFragments.Length; i++)
                {
                    if (normDirProbe.IndexOf(PersistenceWriteDirFragments[i], StringComparison.Ordinal) >= 0)
                    {
                        denyReason = "protected_persistence_write";
                        return false;
                    }
                }

                for (int i = 0; i < DynamicAppInstallDirPrefixes.Length; i++)
                {
                    if (normDirProbe.StartsWith(DynamicAppInstallDirPrefixes[i], StringComparison.Ordinal))
                    {
                        denyReason = "protected_app_install_write";
                        return false;
                    }
                }

                if (fileName.EndsWith("profile.ps1", StringComparison.Ordinal))
                {
                    denyReason = "protected_powershell_profile";
                    return false;
                }

                if ((normDirProbe.IndexOf(@"\windowspowershell\", StringComparison.Ordinal) >= 0 ||
                     normDirProbe.IndexOf(@"\powershell\", StringComparison.Ordinal) >= 0) &&
                    (fileName.EndsWith(".ps1", StringComparison.Ordinal) ||
                     fileName.EndsWith(".psm1", StringComparison.Ordinal)))
                {
                    denyReason = "protected_powershell_profile";
                    return false;
                }
            }

            return true;
        }

        private static bool TryResolvePhysicalPath(string fullPath, out string physicalPath)
        {
            physicalPath = fullPath;

            // Try exact path first
            string exact;
            if (NativeMethods.TryGetFinalPathName(fullPath, out exact))
            {
                physicalPath = exact;
                return true;
            }

            // If target does not exist yet (e.g. write to new file/dir), resolve nearest existing ancestor
            string cur = fullPath;
            var tailSegments = new Stack<string>();
            int guard = 0;
            while (!string.IsNullOrEmpty(cur) && guard < 64)
            {
                guard++;
                string parent = null;
                try
                {
                    parent = Path.GetDirectoryName(cur);
                }
                catch
                {
                    return false;
                }

                if (string.IsNullOrEmpty(parent) || string.Equals(parent, cur, StringComparison.OrdinalIgnoreCase))
                {
                    break;
                }

                string leaf = Path.GetFileName(cur);
                if (!string.IsNullOrEmpty(leaf))
                {
                    tailSegments.Push(leaf);
                }

                string resolvedAncestor;
                if (NativeMethods.TryGetFinalPathName(parent, out resolvedAncestor))
                {
                    string rebuilt = resolvedAncestor;
                    while (tailSegments.Count > 0)
                    {
                        rebuilt = Path.Combine(rebuilt, tailSegments.Pop());
                    }
                    physicalPath = rebuilt;
                    return true;
                }

                cur = parent;
            }

            return false;
        }

        public static bool ValidateOpenAppTarget(
            string rawTarget,
            string resolvedTarget,
            string args,
            out string denyReason)
        {
            denyReason = string.Empty;

            string raw = (rawTarget ?? string.Empty).Trim().Trim('"');
            string resolved = (resolvedTarget ?? string.Empty).Trim().Trim('"');

            if (raw.Length == 0 && resolved.Length == 0)
            {
                denyReason = "empty_target";
                return false;
            }

            if (IsUncOrDevicePath(raw) || IsUncOrDevicePath(resolved))
            {
                denyReason = "unc_target_blocked";
                return false;
            }

            // Check URI scheme restrictions on raw and resolved targets
            string schemeErr;
            if (!ValidateTargetUriScheme(raw, out schemeErr) || !ValidateTargetUriScheme(resolved, out schemeErr))
            {
                denyReason = schemeErr;
                return false;
            }

            // Enforce hardened URL validation when OpenApp target is an HTTP(S) URL
            string navErr;
            if (IsHttpOrHttpsTarget(raw) && !ValidateBrowserNavigationInput(raw, out navErr))
            {
                denyReason = navErr;
                return false;
            }
            if (IsHttpOrHttpsTarget(resolved) && !ValidateBrowserNavigationInput(resolved, out navErr))
            {
                denyReason = navErr;
                return false;
            }

            // Block NTFS ADS on non-URI file targets
            if (!LooksLikeUriScheme(raw) && HasNtfsAlternateDataStream(raw))
            {
                denyReason = "ntfs_ads_blocked";
                return false;
            }
            if (!LooksLikeUriScheme(resolved) && HasNtfsAlternateDataStream(resolved))
            {
                denyReason = "ntfs_ads_blocked";
                return false;
            }

            // Block dangerous browser/Electron flags even if smuggled in raw/resolved target tokens
            if (ContainsDangerousBrowserFlag(raw) || ContainsDangerousBrowserFlag(resolved))
            {
                denyReason = "dangerous_browser_flag";
                return false;
            }

            // Block opening local secret files directly as OpenApp target (bare drive/relative paths bypassing file:///)
            if (IsDriveRootedPath(raw) || raw.IndexOf('\\') >= 0 || raw.IndexOf('/') >= 0)
            {
                if (!LooksLikeUriScheme(raw) && !IsAllowedExecutableTargetExtension(raw))
                {
                    string rawCanon;
                    string rawPathErr;
                    if (!ValidateFilePathPolicy(raw, false, out rawCanon, out rawPathErr))
                    {
                        denyReason = rawPathErr;
                        return false;
                    }
                }
            }
            if (resolved.Length > 0 && (IsDriveRootedPath(resolved) || resolved.IndexOf('\\') >= 0 || resolved.IndexOf('/') >= 0))
            {
                if (!LooksLikeUriScheme(resolved) && !IsAllowedExecutableTargetExtension(resolved))
                {
                    string resCanon;
                    string resPathErr;
                    if (!ValidateFilePathPolicy(resolved, false, out resCanon, out resPathErr))
                    {
                        denyReason = resPathErr;
                        return false;
                    }
                }
            }

            string effectiveTarget = resolved.Length > 0 ? resolved : raw;
            string exeName = ExtractExecutableBaseName(effectiveTarget);
            string rawExeName = ExtractExecutableBaseName(raw);
            bool isBrowserTarget = BrowserOpenAppTargets.Contains(exeName) || BrowserOpenAppTargets.Contains(rawExeName);

            // Disallow passing arguments to script/shell interpreters and LOLBins
            if (!string.IsNullOrWhiteSpace(args))
            {
                if (DisallowedInterpreterArgTargets.Contains(exeName) ||
                    DisallowedInterpreterArgTargets.Contains(rawExeName))
                {
                    denyReason = "interpreter_args_blocked";
                    return false;
                }

                // Reject ASCII/Unicode control, format/invisible (\uFEFF, \u200B..\u200F, \u00A0), and non-ASCII whitespace in args
                for (int i = 0; i < args.Length; i++)
                {
                    char c = args[i];
                    if (c < 0x20 || c == 0x7F || c == '\u0085' || c == '\u2028' || c == '\u2029')
                    {
                        denyReason = "blocked_control_char";
                        return false;
                    }
                    UnicodeCategory cat = CharUnicodeInfo.GetUnicodeCategory(c);
                    if (cat == UnicodeCategory.Control ||
                        cat == UnicodeCategory.Format ||
                        cat == UnicodeCategory.LineSeparator ||
                        cat == UnicodeCategory.ParagraphSeparator ||
                        c == '\u034F' || c == '\u180E' || c == '\uFFFC' || c == '\uFFFD')
                    {
                        denyReason = "blocked_unicode_format_char";
                        return false;
                    }
                    if (c != ' ' && c != '\t' && (cat == UnicodeCategory.SpaceSeparator || char.IsWhiteSpace(c)))
                    {
                        denyReason = "blocked_non_ascii_whitespace";
                        return false;
                    }
                }

                // Reject --flag, -flag, /flag, and Unicode-dash variants of dangerous browser/Electron switches
                if (ContainsDangerousBrowserFlag(args))
                {
                    denyReason = "dangerous_browser_flag";
                    return false;
                }

                if (IsBlockedCdpNavigationInput(args))
                {
                    denyReason = "blocked_cdp_debug_port";
                    return false;
                }

                // Whole-string check before tokenization: catches spaced secret paths (both quoted and unquoted!),
                // e.g. C:\Users\...\Chrome\User Data\Default\Login Data or Telegram Desktop\tdata\key_datas
                string wholeArgsTrimmed = args.Trim().Trim('"', '\'');
                if (wholeArgsTrimmed.Length > 0)
                {
                    if (IsUncOrDevicePath(wholeArgsTrimmed))
                    {
                        denyReason = "unc_target_blocked";
                        return false;
                    }
                    if (!LooksLikeUriScheme(wholeArgsTrimmed) && HasNtfsAlternateDataStream(wholeArgsTrimmed))
                    {
                        denyReason = "ntfs_ads_blocked";
                        return false;
                    }
                    if (ContainsSecretPathInArgs(wholeArgsTrimmed))
                    {
                        denyReason = "secret_file_blocked";
                        return false;
                    }
                    if (!isBrowserTarget &&
                        (IsDriveRootedPath(wholeArgsTrimmed) || wholeArgsTrimmed.IndexOf('\\') >= 0 || wholeArgsTrimmed.IndexOf('/') >= 0))
                    {
                        string wholeCanon;
                        string wholePathErr;
                        if (!ValidateFilePathPolicy(wholeArgsTrimmed, false, out wholeCanon, out wholePathErr))
                        {
                            denyReason = wholePathErr;
                            return false;
                        }
                    }
                }

                // Quote-preserving argument tokenization (never splits quoted spaced paths!)
                string[] argTokens = SplitArgsPreserveQuotes(args);
                for (int i = 0; i < argTokens.Length; i++)
                {
                    string tok = argTokens[i].Trim().Trim('"', '\'');
                    if (tok.Length == 0) continue;

                    if (IsUncOrDevicePath(tok))
                    {
                        denyReason = "unc_target_blocked";
                        return false;
                    }

                    if (!LooksLikeUriScheme(tok) && HasNtfsAlternateDataStream(tok))
                    {
                        denyReason = "ntfs_ads_blocked";
                        return false;
                    }

                    if (isBrowserTarget)
                    {
                        string browserArgErr;
                        if (!ValidateBrowserNavigationInput(tok, out browserArgErr))
                        {
                            denyReason = browserArgErr;
                            return false;
                        }
                        continue;
                    }

                    string argSchemeErr;
                    if (!ValidateTargetUriScheme(tok, out argSchemeErr))
                    {
                        denyReason = argSchemeErr;
                        return false;
                    }
                    if (IsHttpOrHttpsTarget(tok))
                    {
                        string argNavErr;
                        if (!ValidateBrowserNavigationInput(tok, out argNavErr))
                        {
                            denyReason = argNavErr;
                            return false;
                        }
                    }
                    else if (IsDriveRootedPath(tok) || tok.IndexOf('\\') >= 0 || tok.IndexOf('/') >= 0 ||
                             tok.StartsWith(".", StringComparison.Ordinal))
                    {
                        string tokCanon;
                        string tokPathErr;
                        if (!ValidateFilePathPolicy(tok, false, out tokCanon, out tokPathErr))
                        {
                            denyReason = tokPathErr;
                            return false;
                        }
                    }

                    int eqIdx = tok.IndexOf('=');
                    if (eqIdx > 0 && eqIdx + 1 < tok.Length)
                    {
                        string valPart = tok.Substring(eqIdx + 1).Trim().Trim('"', '\'');
                        if (valPart.Length > 0)
                        {
                            if (IsUncOrDevicePath(valPart))
                            {
                                denyReason = "unc_target_blocked";
                                return false;
                            }
                            if (!LooksLikeUriScheme(valPart) && HasNtfsAlternateDataStream(valPart))
                            {
                                denyReason = "ntfs_ads_blocked";
                                return false;
                            }
                            if (!ValidateTargetUriScheme(valPart, out argSchemeErr))
                            {
                                denyReason = argSchemeErr;
                                return false;
                            }
                            if (IsBlockedCdpNavigationInput(valPart))
                            {
                                denyReason = "blocked_cdp_debug_port";
                                return false;
                            }
                            if (IsDriveRootedPath(valPart) || valPart.IndexOf('\\') >= 0 || valPart.IndexOf('/') >= 0)
                            {
                                string valCanon;
                                string valPathErr;
                                if (!ValidateFilePathPolicy(valPart, false, out valCanon, out valPathErr))
                                {
                                    denyReason = valPathErr;
                                    return false;
                                }
                            }
                        }
                    }
                }
            }

            return true;
        }

        public static bool ValidateBrowserNavigationInput(string input, out string denyReason)
        {
            denyReason = string.Empty;
            if (string.IsNullOrWhiteSpace(input))
            {
                denyReason = "empty_navigation_input";
                return false;
            }

            // Block ASCII/Unicode control, format/invisible (\uFEFF, \u200B..\u200F, \u2060, \u00AD, bidi),
            // line/paragraph separators, and non-ASCII whitespace (\u00A0, \u3000, etc.) before trimming
            for (int i = 0; i < input.Length; i++)
            {
                char c = input[i];
                if (c < 0x20 || c == 0x7F || c == '\u0085' || c == '\u2028' || c == '\u2029')
                {
                    denyReason = "blocked_control_char";
                    return false;
                }
                UnicodeCategory cat = CharUnicodeInfo.GetUnicodeCategory(c);
                if (cat == UnicodeCategory.Control ||
                    cat == UnicodeCategory.Format ||
                    cat == UnicodeCategory.LineSeparator ||
                    cat == UnicodeCategory.ParagraphSeparator ||
                    c == '\u034F' || c == '\u180E' || c == '\uFFFC' || c == '\uFFFD')
                {
                    denyReason = "blocked_unicode_format_char";
                    return false;
                }
                if (c != ' ' && (cat == UnicodeCategory.SpaceSeparator || char.IsWhiteSpace(c)))
                {
                    denyReason = "blocked_non_ascii_whitespace";
                    return false;
                }
            }

            string trimmed = input.Trim();
            if (trimmed.Length == 0)
            {
                denyReason = "empty_navigation_input";
                return false;
            }
            if (trimmed.Length > 2048)
            {
                denyReason = "navigation_input_too_long";
                return false;
            }

            if (IsUncOrDevicePath(trimmed))
            {
                denyReason = "blocked_unc_navigation";
                return false;
            }

            // Block direct local Windows drive paths (e.g. C:\Windows\win.ini or C:/Windows/win.ini)
            if (IsDriveRootedPath(trimmed) ||
                (trimmed.Length == 2 && IsAsciiLetter(trimmed[0]) && trimmed[1] == ':'))
            {
                denyReason = "blocked_local_drive_navigation";
                return false;
            }

            // Block shell / CLI argument injection metacharacters while keeping standard URL chars (&, +, =, ?, $, %, /, :, @, #, _)
            for (int i = 0; i < trimmed.Length; i++)
            {
                char c = trimmed[i];
                if (c == '"' || c == '`' || c == '|' || c == ';' ||
                    c == '<' || c == '>' || c == '^' || c == '\\')
                {
                    denyReason = "blocked_shell_injection_char";
                    return false;
                }
            }
            if (trimmed.IndexOf("&&", StringComparison.Ordinal) >= 0 ||
                trimmed.IndexOf("$(", StringComparison.Ordinal) >= 0 ||
                trimmed.IndexOf("${", StringComparison.Ordinal) >= 0)
            {
                denyReason = "blocked_shell_injection_char";
                return false;
            }

            string trimmedLower = trimmed.ToLowerInvariant();
            if (trimmedLower.IndexOf("%00", StringComparison.Ordinal) >= 0 ||
                trimmedLower.IndexOf("%0a", StringComparison.Ordinal) >= 0 ||
                trimmedLower.IndexOf("%0d", StringComparison.Ordinal) >= 0)
            {
                denyReason = "blocked_control_char";
                return false;
            }

            // Block CLI switch / dangerous Chromium flag injection (--flag, -flag, /flag, Unicode dashes)
            string normTrimmed = NormalizeFlagProbe(trimmed).TrimStart();
            if (trimmed[0] == '-' ||
                trimmed[0] == '/' ||
                (normTrimmed.Length > 0 && (normTrimmed[0] == '-' || normTrimmed[0] == '/')) ||
                trimmed.IndexOf(" --", StringComparison.Ordinal) >= 0 ||
                ContainsDangerousBrowserFlag(trimmed))
            {
                denyReason = "blocked_browser_flag";
                return false;
            }

            // Strip all whitespace and format chars before probing schemes (defeats "j a v a s c r i p t :" obfuscation)
            var probeSb = new StringBuilder(Math.Min(trimmed.Length, 64));
            for (int i = 0; i < trimmed.Length && probeSb.Length < 64; i++)
            {
                char c = trimmed[i];
                if (c <= 0x20 || char.IsWhiteSpace(c)) continue;
                if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.Format) continue;
                probeSb.Append(char.ToLowerInvariant(c));
            }
            string schemeProbe = probeSb.ToString();

            for (int i = 0; i < BlockedBrowserNavigationPrefixes.Length; i++)
            {
                if (schemeProbe.StartsWith(BlockedBrowserNavigationPrefixes[i], StringComparison.Ordinal))
                {
                    denyReason = "blocked_browser_scheme";
                    return false;
                }
            }

            // If input uses a URI scheme (not host.tld:port / localhost:port), ONLY allow http and https
            Match schemeMatch = UriSchemeRegex.Match(schemeProbe);
            if (schemeMatch.Success)
            {
                string scheme = schemeMatch.Groups[1].Value;
                int afterColonIdx = schemeMatch.Length;
                bool looksLikeHostPort = (scheme.IndexOf('.') >= 0 || scheme == "localhost") &&
                                         afterColonIdx < schemeProbe.Length &&
                                         schemeProbe[afterColonIdx] >= '0' &&
                                         schemeProbe[afterColonIdx] <= '9';
                if (!looksLikeHostPort)
                {
                    if (scheme != "http" && scheme != "https")
                    {
                        denyReason = "blocked_browser_scheme";
                        return false;
                    }

                    // HTTP(S) URLs must never contain unencoded whitespace (prevents Process.Start arg splitting)
                    for (int i = 0; i < trimmed.Length; i++)
                    {
                        if (char.IsWhiteSpace(trimmed[i]))
                        {
                            denyReason = "blocked_url_whitespace";
                            return false;
                        }
                    }

                    Uri parsedUri;
                    if (!Uri.TryCreate(trimmed, UriKind.Absolute, out parsedUri) ||
                        parsedUri == null ||
                        (parsedUri.Scheme != "http" && parsedUri.Scheme != "https") ||
                        string.IsNullOrEmpty(parsedUri.Host))
                    {
                        denyReason = "invalid_browser_url";
                        return false;
                    }

                    if (!string.IsNullOrEmpty(parsedUri.UserInfo))
                    {
                        denyReason = "blocked_url_userinfo";
                        return false;
                    }

                    // Never allow navigating to local/loopback/unspecified/private CDP remote-debugging port 9222
                    if (IsBlockedCdpEndpoint(parsedUri))
                    {
                        denyReason = "blocked_cdp_debug_port";
                        return false;
                    }
                }
                else
                {
                    // Scheme-less host:port (e.g. local.localhost:9222/json, localhost:9222, example.com:8080)
                    for (int i = 0; i < trimmed.Length; i++)
                    {
                        if (char.IsWhiteSpace(trimmed[i]))
                        {
                            denyReason = "blocked_url_whitespace";
                            return false;
                        }
                    }

                    Uri hostPortUri;
                    if (!Uri.TryCreate("http://" + trimmed, UriKind.Absolute, out hostPortUri) ||
                        hostPortUri == null ||
                        string.IsNullOrEmpty(hostPortUri.Host))
                    {
                        denyReason = "invalid_browser_url";
                        return false;
                    }

                    if (!string.IsNullOrEmpty(hostPortUri.UserInfo))
                    {
                        denyReason = "blocked_url_userinfo";
                        return false;
                    }

                    if (IsBlockedCdpEndpoint(hostPortUri))
                    {
                        denyReason = "blocked_cdp_debug_port";
                        return false;
                    }
                }
            }

            // Catch ALL scheme-less IP/IPv6/obfuscated CDP port 9222 forms (127.0.0.1:9222, 0.0.0.0:9222, [::1]:9222, [::]:9222, etc.)
            if (IsBlockedCdpNavigationInput(trimmed))
            {
                denyReason = "blocked_cdp_debug_port";
                return false;
            }

            return true;
        }

        private static bool ContainsDangerousBrowserFlag(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;

            string norm = NormalizeFlagProbe(text);
            if (norm.Length == 0) return false;

            if (DangerousBrowserFlagRegex.IsMatch(norm))
            {
                return true;
            }

            string normLower = norm.ToLowerInvariant();
            for (int i = 0; i < DangerousBrowserFlagStems.Length; i++)
            {
                if (normLower.IndexOf("--" + DangerousBrowserFlagStems[i], StringComparison.Ordinal) >= 0)
                {
                    return true;
                }
            }

            return false;
        }

        private static string NormalizeFlagProbe(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            var sb = new StringBuilder(text.Length);
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                UnicodeCategory cat = CharUnicodeInfo.GetUnicodeCategory(c);
                if (cat == UnicodeCategory.Format || c == '\u034F' || c == '\u180E')
                {
                    continue;
                }
                if (c == '\u2010' || c == '\u2011' || c == '\u2012' || c == '\u2013' ||
                    c == '\u2014' || c == '\u2015' || c == '\u2212' || c == '\uFE58' ||
                    c == '\uFE63' || c == '\uFF0D')
                {
                    sb.Append('-');
                }
                else if (c == '\uFF0F')
                {
                    sb.Append('/');
                }
                else if (c == '\u2018' || c == '\u2019' || c == '\u201A' || c == '\u201B' || c == '\uFF07')
                {
                    sb.Append('\'');
                }
                else if (c == '\u201C' || c == '\u201D' || c == '\u201E' || c == '\u201F' || c == '\uFF02')
                {
                    sb.Append('"');
                }
                else if (char.IsWhiteSpace(c))
                {
                    sb.Append(' ');
                }
                else
                {
                    sb.Append(c);
                }
            }
            return sb.ToString();
        }

        private static bool IsBlockedCdpEndpoint(Uri uri)
        {
            if (uri == null || uri.Port != 9222) return false;
            if (uri.IsLoopback) return true;

            string rawHost = uri.DnsSafeHost;
            if (string.IsNullOrEmpty(rawHost))
            {
                rawHost = uri.Host;
            }
            string host = (rawHost ?? string.Empty).Trim().Trim('[', ']').TrimEnd('.').ToLowerInvariant();
            if (host.Length == 0) return true;

            if (host == "localhost" ||
                host == "ip6-localhost" ||
                host == "ip6-loopback" ||
                host.EndsWith(".localhost", StringComparison.Ordinal) ||
                host.EndsWith(".localdomain", StringComparison.Ordinal))
            {
                return true;
            }

            IPAddress ip;
            if (IPAddress.TryParse(host, out ip))
            {
                if (IsBlockedIpAddress(ip))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool IsBlockedCdpNavigationInput(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return false;
            if (raw.IndexOf("9222", StringComparison.Ordinal) < 0) return false;

            string trimmed = raw.Trim().Trim('"', '\'');
            if (BlockedLocalCdpPortRegex.IsMatch(trimmed)) return true;
            if (TryMatchesBlockedCdpCandidate(trimmed)) return true;

            // Split across whitespace, shell operators, assignment '=', quotes, and braces
            // (defeats curl --url=http://127.0.0.1:9222/json, $u='http://127.0.0.1:9222/json'; iwr $u, -Uri:http://...)
            string[] tokens = trimmed.Split(
                new char[] { ' ', '\t', '\r', '\n', ';', '|', ',', '(', ')', '=', '"', '\'', '{', '}' },
                StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < tokens.Length; i++)
            {
                string tok = tokens[i].Trim('"', '\'');
                if (tok.IndexOf("9222", StringComparison.Ordinal) < 0) continue;

                if (BlockedLocalCdpPortRegex.IsMatch(tok) || TryMatchesBlockedCdpCandidate(tok))
                {
                    return true;
                }

                // Strip PowerShell/CLI -Param: or /Param: prefix before URLs (e.g. -Uri:http://127.0.0.1:9222/json)
                if ((tok[0] == '-' || tok[0] == '/') && tok.Length > 2)
                {
                    int colonIdx = tok.IndexOf(':');
                    if (colonIdx > 1 && colonIdx + 1 < tok.Length)
                    {
                        string afterColon = tok.Substring(colonIdx + 1).Trim('"', '\'');
                        if (BlockedLocalCdpPortRegex.IsMatch(afterColon) || TryMatchesBlockedCdpCandidate(afterColon))
                        {
                            return true;
                        }
                    }
                }
            }

            var compactSb = new StringBuilder(trimmed.Length);
            for (int i = 0; i < trimmed.Length; i++)
            {
                char c = trimmed[i];
                if (!char.IsWhiteSpace(c) && c != '"' && c != '\'')
                {
                    compactSb.Append(c);
                }
            }
            string compact = compactSb.ToString();
            if (compact.Length > 0 && !string.Equals(compact, trimmed, StringComparison.Ordinal))
            {
                if (BlockedLocalCdpPortRegex.IsMatch(compact) || TryMatchesBlockedCdpCandidate(compact)) return true;
            }

            return false;
        }

        private static bool TryMatchesBlockedCdpCandidate(string candidate)
        {
            if (string.IsNullOrEmpty(candidate) || candidate.IndexOf(':') < 0) return false;

            Uri u;
            if (Uri.TryCreate(candidate, UriKind.Absolute, out u) &&
                u != null &&
                (u.Scheme == "http" || u.Scheme == "https" || u.Scheme == "ws" || u.Scheme == "wss") &&
                IsBlockedCdpEndpoint(u))
            {
                return true;
            }

            if (candidate.IndexOf("://", StringComparison.Ordinal) < 0)
            {
                if (Uri.TryCreate("http://" + candidate, UriKind.Absolute, out u) &&
                    u != null &&
                    IsBlockedCdpEndpoint(u))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool IsHttpOrHttpsTarget(string target)
        {
            if (string.IsNullOrEmpty(target)) return false;
            return target.StartsWith("http:", StringComparison.OrdinalIgnoreCase) ||
                   target.StartsWith("https:", StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsSafeClipboardImageCheckShell(string command)
        {
            if (string.IsNullOrWhiteSpace(command)) return false;
            if (command.Length > 2048) return false;

            // Reject control chars, Unicode invisible/format chars, Unicode smart quotes, backtick obfuscation, scriptblocks, and shell operators
            for (int i = 0; i < command.Length; i++)
            {
                char c = command[i];
                if (c == '\0' || c == '`' || c == '{' || c == '}' || c == '&' || c == '<')
                {
                    return false;
                }
                if (IsUnicodeSmartQuote(c))
                {
                    return false;
                }
                if (c < 0x20 && c != '\t' && c != '\r' && c != '\n')
                {
                    return false;
                }
                if (c == 0x7F || c == '\u0085' || c == '\u2028' || c == '\u2029')
                {
                    return false;
                }
                if (IsBidiOrInvisibleFormatChar(c))
                {
                    return false;
                }
                if (c == '\u2010' || c == '\u2011' || c == '\u2012' || c == '\u2013' ||
                    c == '\u2014' || c == '\u2015' || c == '\u2212' || c == '\uFE58' ||
                    c == '\uFE63' || c == '\uFF0D' || c == '\uFF0F')
                {
                    return false;
                }
                UnicodeCategory cat = CharUnicodeInfo.GetUnicodeCategory(c);
                if (cat == UnicodeCategory.Format ||
                    cat == UnicodeCategory.LineSeparator ||
                    cat == UnicodeCategory.ParagraphSeparator)
                {
                    return false;
                }
            }

            if (command.IndexOf("..", StringComparison.Ordinal) >= 0 ||
                command.IndexOf("${", StringComparison.Ordinal) >= 0)
            {
                return false;
            }

            if (!HasOnlySafeNullStderrRedirection(command))
            {
                return false;
            }

            string deobf = NormalizeShellCommandDeobf(command);
            string unquotedDeobf = StripQuotesForFlagScan(deobf);

            // Defense-in-depth: NEVER allow any secret, clipboard text/data/image exfil, CDP, browser flag, or high-risk pattern (fail-closed on timeout)
            try
            {
                if (ShellSecretHardBlockNonEnvRegex.IsMatch(command) ||
                    ShellSecretHardBlockNonEnvRegex.IsMatch(deobf) ||
                    ShellClipboardExfilHardBlockRegex.IsMatch(command) ||
                    ShellClipboardExfilHardBlockRegex.IsMatch(deobf) ||
                    IsBlockedCdpNavigationInput(command) ||
                    IsBlockedCdpNavigationInput(deobf) ||
                    IsBlockedColonlessCdpShell(command) ||
                    IsBlockedColonlessCdpShell(deobf) ||
                    IsBlockedColonlessCdpShell(unquotedDeobf) ||
                    ContainsDangerousBrowserFlag(command) ||
                    ContainsDangerousBrowserFlag(deobf) ||
                    ShellDownloadExecRegex.IsMatch(command) ||
                    ShellDownloadExecRegex.IsMatch(deobf) ||
                    ShellEncodedCommandRegex.IsMatch(command) ||
                    ShellEncodedCommandRegex.IsMatch(deobf) ||
                    ShellEncodedCommandRegex.IsMatch(unquotedDeobf) ||
                    ShellDestructiveOrPersistenceRegex.IsMatch(command) ||
                    ShellDestructiveOrPersistenceRegex.IsMatch(deobf) ||
                    ShellDestructiveOrPersistenceRegex.IsMatch(unquotedDeobf) ||
                    ShellRecursiveForceDeleteRegex.IsMatch(command) ||
                    ShellRecursiveForceDeleteRegex.IsMatch(deobf) ||
                    ShellRecursiveForceDeleteRegex.IsMatch(unquotedDeobf))
                {
                    return false;
                }
            }
            catch (RegexMatchTimeoutException)
            {
                return false;
            }

            List<string> statements;
            if (!TrySplitPowerShellStatements(command, out statements) || statements.Count == 0)
            {
                return false;
            }

            bool hasClipboardImageCheck = false;
            bool hasScreenshotsList = false;

            for (int i = 0; i < statements.Count; i++)
            {
                string stmt = statements[i].Trim();
                if (stmt.Length == 0) continue;

                if (IsSafeClipboardAddTypeStatement(stmt))
                {
                    continue;
                }

                if (IsSafeClipboardContainsImageStatement(stmt))
                {
                    hasClipboardImageCheck = true;
                    continue;
                }

                if (stmt.IndexOf("$(", StringComparison.Ordinal) >= 0)
                {
                    return false;
                }

                if (IsSafeScreenshotsTestPathStatement(stmt))
                {
                    continue;
                }

                if (IsSafeScreenshotsListingStatement(stmt))
                {
                    hasScreenshotsList = true;
                    continue;
                }

                return false;
            }

            return hasClipboardImageCheck || hasScreenshotsList;
        }

        private static bool HasOnlySafeNullStderrRedirection(string command)
        {
            if (string.IsNullOrEmpty(command)) return true;
            int idx = command.IndexOf('>');
            while (idx >= 0)
            {
                // Allow ONLY exact standalone "2>$null" (never file redirection "> path" or ">> path")
                bool prefixOk = (idx >= 2 &&
                    command[idx - 1] == '2' &&
                    char.IsWhiteSpace(command[idx - 2]));
                bool suffixOk = (idx + 6 <= command.Length &&
                    string.Compare(command, idx + 1, "$null", 0, 5, StringComparison.OrdinalIgnoreCase) == 0 &&
                    (idx + 6 == command.Length ||
                     char.IsWhiteSpace(command[idx + 6]) ||
                     command[idx + 6] == '|' ||
                     command[idx + 6] == ';'));
                if (!prefixOk || !suffixOk)
                {
                    return false;
                }
                idx = command.IndexOf('>', idx + 1);
            }
            return true;
        }

        private static bool TrySplitPowerShellStatements(string command, out List<string> statements)
        {
            statements = new List<string>();
            if (string.IsNullOrEmpty(command)) return false;

            var cur = new StringBuilder();
            bool inQuote = false;
            char quoteChar = '\0';

            for (int i = 0; i < command.Length; i++)
            {
                char c = command[i];
                if (inQuote)
                {
                    cur.Append(c);
                    if (c == quoteChar)
                    {
                        inQuote = false;
                    }
                }
                else
                {
                    if (c == '\'' || c == '"')
                    {
                        inQuote = true;
                        quoteChar = c;
                        cur.Append(c);
                    }
                    else if (c == ';' || c == '\r' || c == '\n')
                    {
                        string piece = cur.ToString().Trim();
                        if (piece.Length > 0)
                        {
                            statements.Add(piece);
                        }
                        cur.Length = 0;
                    }
                    else
                    {
                        cur.Append(c);
                    }
                }
            }

            if (inQuote) return false;

            string tail = cur.ToString().Trim();
            if (tail.Length > 0)
            {
                statements.Add(tail);
            }
            return statements.Count > 0;
        }

        private static bool IsSafeClipboardAddTypeStatement(string stmt)
        {
            if (string.IsNullOrEmpty(stmt)) return false;
            if (stmt.IndexOf("$(", StringComparison.Ordinal) >= 0) return false;
            return SafeClipboardAddTypeStmtRegex.IsMatch(stmt);
        }

        private static bool IsSafeClipboardContainsImageStatement(string stmt)
        {
            if (string.IsNullOrEmpty(stmt)) return false;
            if (SafeClipboardContainsImageStmtRegex.IsMatch(stmt))
            {
                return stmt.IndexOf("$(", StringComparison.Ordinal) < 0;
            }
            return SafeClipboardContainsImageInterpStmtRegex.IsMatch(stmt);
        }

        private static bool IsSafeScreenshotsTestPathStatement(string stmt)
        {
            if (string.IsNullOrEmpty(stmt)) return false;
            if (stmt.IndexOf('|') >= 0) return false;

            List<string> tokens;
            if (!TryTokenizePowerShellStage(stmt, out tokens) || tokens.Count < 2)
            {
                return false;
            }

            if (!string.Equals(tokens[0], "Test-Path", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            int pathCount = 0;
            for (int i = 1; i < tokens.Count; i++)
            {
                string tok = tokens[i];
                if (string.Equals(tok, "2>$null", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string paramName;
                string paramVal;
                if (TrySplitPowerShellParamColon(tok, out paramName, out paramVal))
                {
                    if (string.Equals(paramName, "-Path", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(paramName, "-LiteralPath", StringComparison.OrdinalIgnoreCase))
                    {
                        int added;
                        if (!AreAllSafeScreenshotsDirectoryPaths(paramVal, out added)) return false;
                        pathCount += added;
                        continue;
                    }
                    return false;
                }

                if (tok.StartsWith("-", StringComparison.Ordinal))
                {
                    if (string.Equals(tok, "-Path", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(tok, "-LiteralPath", StringComparison.OrdinalIgnoreCase))
                    {
                        if (i + 1 >= tokens.Count) return false;
                        i++;
                        int added;
                        if (!AreAllSafeScreenshotsDirectoryPaths(tokens[i], out added)) return false;
                        pathCount += added;
                        continue;
                    }
                    return false;
                }

                int posAdded;
                if (!AreAllSafeScreenshotsDirectoryPaths(tok, out posAdded)) return false;
                pathCount += posAdded;
            }

            return pathCount > 0;
        }

        private static bool IsSafeScreenshotsListingStatement(string stmt)
        {
            if (string.IsNullOrEmpty(stmt)) return false;

            List<string> stages;
            if (!TrySplitPowerShellPipeline(stmt, out stages) || stages.Count == 0 || stages.Count > 6)
            {
                return false;
            }

            if (!IsSafeScreenshotsListingStage(stages[0]))
            {
                return false;
            }

            for (int i = 1; i < stages.Count; i++)
            {
                if (!IsSafeScreenshotsPostStage(stages[i]))
                {
                    return false;
                }
            }

            return true;
        }

        private static bool TrySplitPowerShellPipeline(string stmt, out List<string> stages)
        {
            stages = new List<string>();
            if (string.IsNullOrEmpty(stmt)) return false;

            var cur = new StringBuilder();
            bool inQuote = false;
            char quoteChar = '\0';

            for (int i = 0; i < stmt.Length; i++)
            {
                char c = stmt[i];
                if (inQuote)
                {
                    cur.Append(c);
                    if (c == quoteChar)
                    {
                        inQuote = false;
                    }
                }
                else
                {
                    if (c == '\'' || c == '"')
                    {
                        inQuote = true;
                        quoteChar = c;
                        cur.Append(c);
                    }
                    else if (c == '|')
                    {
                        string piece = cur.ToString().Trim();
                        if (piece.Length == 0) return false;
                        stages.Add(piece);
                        cur.Length = 0;
                    }
                    else
                    {
                        cur.Append(c);
                    }
                }
            }

            if (inQuote) return false;

            string tail = cur.ToString().Trim();
            if (tail.Length == 0) return false;
            stages.Add(tail);
            return stages.Count > 0;
        }

        private static bool IsSafeScreenshotsListingStage(string stage)
        {
            List<string> tokens;
            if (!TryTokenizePowerShellStage(stage, out tokens) || tokens.Count < 2)
            {
                return false;
            }

            if (!SafeScreenshotsListCmdlets.Contains(tokens[0]))
            {
                return false;
            }

            int pathCount = 0;
            for (int i = 1; i < tokens.Count; i++)
            {
                string tok = tokens[i];
                if (string.Equals(tok, "2>$null", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string paramName;
                string paramVal;
                if (TrySplitPowerShellParamColon(tok, out paramName, out paramVal))
                {
                    if (string.Equals(paramName, "-Path", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(paramName, "-LiteralPath", StringComparison.OrdinalIgnoreCase))
                    {
                        int added;
                        if (!AreAllSafeScreenshotsDirectoryPaths(paramVal, out added)) return false;
                        pathCount += added;
                        continue;
                    }
                    if (string.Equals(paramName, "-ErrorAction", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(paramName, "-EA", StringComparison.OrdinalIgnoreCase))
                    {
                        string eaVal = UnquotePowerShellToken(paramVal);
                        if (eaVal == null || !SafeErrorActionValues.Contains(eaVal)) return false;
                        continue;
                    }
                    if (string.Equals(paramName, "-Filter", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(paramName, "-Include", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(paramName, "-Exclude", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!AreAllSafeScreenshotsFilterItems(paramVal)) return false;
                        continue;
                    }
                    if (string.Equals(paramName, "-Depth", StringComparison.OrdinalIgnoreCase))
                    {
                        string depthVal = UnquotePowerShellToken(paramVal);
                        if (depthVal == null || !SafeDigitsRegex.IsMatch(depthVal)) return false;
                        continue;
                    }
                    return false;
                }

                if (tok.StartsWith("-", StringComparison.Ordinal))
                {
                    if (string.Equals(tok, "-File", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(tok, "-Name", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    if (string.Equals(tok, "-Path", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(tok, "-LiteralPath", StringComparison.OrdinalIgnoreCase))
                    {
                        if (i + 1 >= tokens.Count) return false;
                        i++;
                        int added;
                        if (!AreAllSafeScreenshotsDirectoryPaths(tokens[i], out added)) return false;
                        pathCount += added;
                        continue;
                    }
                    if (string.Equals(tok, "-ErrorAction", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(tok, "-EA", StringComparison.OrdinalIgnoreCase))
                    {
                        if (i + 1 >= tokens.Count) return false;
                        i++;
                        string eaVal = UnquotePowerShellToken(tokens[i]);
                        if (eaVal == null || !SafeErrorActionValues.Contains(eaVal)) return false;
                        continue;
                    }
                    if (string.Equals(tok, "-Filter", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(tok, "-Include", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(tok, "-Exclude", StringComparison.OrdinalIgnoreCase))
                    {
                        if (i + 1 >= tokens.Count) return false;
                        i++;
                        if (!AreAllSafeScreenshotsFilterItems(tokens[i])) return false;
                        continue;
                    }
                    if (string.Equals(tok, "-Depth", StringComparison.OrdinalIgnoreCase))
                    {
                        if (i + 1 >= tokens.Count) return false;
                        i++;
                        string depthVal = UnquotePowerShellToken(tokens[i]);
                        if (depthVal == null || !SafeDigitsRegex.IsMatch(depthVal)) return false;
                        continue;
                    }
                    return false;
                }

                int posAdded;
                if (!AreAllSafeScreenshotsDirectoryPaths(tok, out posAdded)) return false;
                pathCount += posAdded;
            }

            return pathCount > 0;
        }

        private static bool IsSafeScreenshotsPostStage(string stage)
        {
            List<string> tokens;
            if (!TryTokenizePowerShellStage(stage, out tokens) || tokens.Count == 0)
            {
                return false;
            }

            string cmd = tokens[0].ToLowerInvariant();

            if (cmd == "sort-object" || cmd == "sort")
            {
                for (int i = 1; i < tokens.Count; i++)
                {
                    string tok = tokens[i];
                    string pName;
                    string pVal;
                    if (TrySplitPowerShellParamColon(tok, out pName, out pVal))
                    {
                        if (string.Equals(pName, "-Property", StringComparison.OrdinalIgnoreCase))
                        {
                            if (!AreAllSafeScreenshotsProperties(pVal)) return false;
                            continue;
                        }
                        if (string.Equals(pName, "-Top", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(pName, "-Bottom", StringComparison.OrdinalIgnoreCase))
                        {
                            string n = UnquotePowerShellToken(pVal);
                            if (n == null || !SafeDigitsRegex.IsMatch(n)) return false;
                            continue;
                        }
                        return false;
                    }
                    if (tok.StartsWith("-", StringComparison.Ordinal))
                    {
                        if (string.Equals(tok, "-Descending", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(tok, "-Desc", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(tok, "-Unique", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(tok, "-CaseSensitive", StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }
                        if (string.Equals(tok, "-Property", StringComparison.OrdinalIgnoreCase))
                        {
                            if (i + 1 >= tokens.Count) return false;
                            i++;
                            if (!AreAllSafeScreenshotsProperties(tokens[i])) return false;
                            continue;
                        }
                        if (string.Equals(tok, "-Top", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(tok, "-Bottom", StringComparison.OrdinalIgnoreCase))
                        {
                            if (i + 1 >= tokens.Count) return false;
                            i++;
                            string n = UnquotePowerShellToken(tokens[i]);
                            if (n == null || !SafeDigitsRegex.IsMatch(n)) return false;
                            continue;
                        }
                        return false;
                    }
                    if (!AreAllSafeScreenshotsProperties(tok)) return false;
                }
                return true;
            }

            if (cmd == "select-object" || cmd == "select")
            {
                for (int i = 1; i < tokens.Count; i++)
                {
                    string tok = tokens[i];
                    string pName;
                    string pVal;
                    if (TrySplitPowerShellParamColon(tok, out pName, out pVal))
                    {
                        if (string.Equals(pName, "-Property", StringComparison.OrdinalIgnoreCase))
                        {
                            if (!AreAllSafeScreenshotsProperties(pVal)) return false;
                            continue;
                        }
                        if (string.Equals(pName, "-ExpandProperty", StringComparison.OrdinalIgnoreCase))
                        {
                            string prop = UnquotePowerShellToken(pVal);
                            if (prop == null || !SafeScreenshotsProperties.Contains(prop)) return false;
                            continue;
                        }
                        if (string.Equals(pName, "-First", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(pName, "-Last", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(pName, "-Skip", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(pName, "-SkipLast", StringComparison.OrdinalIgnoreCase))
                        {
                            string n = UnquotePowerShellToken(pVal);
                            if (n == null || !SafeDigitsRegex.IsMatch(n)) return false;
                            continue;
                        }
                        return false;
                    }
                    if (tok.StartsWith("-", StringComparison.Ordinal))
                    {
                        if (string.Equals(tok, "-Unique", StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }
                        if (string.Equals(tok, "-Property", StringComparison.OrdinalIgnoreCase))
                        {
                            if (i + 1 >= tokens.Count) return false;
                            i++;
                            if (!AreAllSafeScreenshotsProperties(tokens[i])) return false;
                            continue;
                        }
                        if (string.Equals(tok, "-ExpandProperty", StringComparison.OrdinalIgnoreCase))
                        {
                            if (i + 1 >= tokens.Count) return false;
                            i++;
                            string prop = UnquotePowerShellToken(tokens[i]);
                            if (prop == null || !SafeScreenshotsProperties.Contains(prop)) return false;
                            continue;
                        }
                        if (string.Equals(tok, "-First", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(tok, "-Last", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(tok, "-Skip", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(tok, "-SkipLast", StringComparison.OrdinalIgnoreCase))
                        {
                            if (i + 1 >= tokens.Count) return false;
                            i++;
                            string n = UnquotePowerShellToken(tokens[i]);
                            if (n == null || !SafeDigitsRegex.IsMatch(n)) return false;
                            continue;
                        }
                        return false;
                    }
                    if (!AreAllSafeScreenshotsProperties(tok)) return false;
                }
                return true;
            }

            if (cmd == "format-table" || cmd == "ft" || cmd == "format-list" || cmd == "fl")
            {
                for (int i = 1; i < tokens.Count; i++)
                {
                    string tok = tokens[i];
                    string pName;
                    string pVal;
                    if (TrySplitPowerShellParamColon(tok, out pName, out pVal))
                    {
                        if (string.Equals(pName, "-Property", StringComparison.OrdinalIgnoreCase))
                        {
                            if (!AreAllSafeScreenshotsProperties(pVal)) return false;
                            continue;
                        }
                        return false;
                    }
                    if (tok.StartsWith("-", StringComparison.Ordinal))
                    {
                        if (string.Equals(tok, "-AutoSize", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(tok, "-Auto", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(tok, "-HideTableHeaders", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(tok, "-Wrap", StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }
                        if (string.Equals(tok, "-Property", StringComparison.OrdinalIgnoreCase))
                        {
                            if (i + 1 >= tokens.Count) return false;
                            i++;
                            if (!AreAllSafeScreenshotsProperties(tokens[i])) return false;
                            continue;
                        }
                        return false;
                    }
                    if (!AreAllSafeScreenshotsProperties(tok)) return false;
                }
                return true;
            }

            if (cmd == "out-string")
            {
                for (int i = 1; i < tokens.Count; i++)
                {
                    string tok = tokens[i];
                    string pName;
                    string pVal;
                    if (TrySplitPowerShellParamColon(tok, out pName, out pVal))
                    {
                        if (string.Equals(pName, "-Width", StringComparison.OrdinalIgnoreCase))
                        {
                            string w = UnquotePowerShellToken(pVal);
                            if (w == null || !SafeDigitsRegex.IsMatch(w)) return false;
                            continue;
                        }
                        return false;
                    }
                    if (string.Equals(tok, "-Stream", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    if (string.Equals(tok, "-Width", StringComparison.OrdinalIgnoreCase))
                    {
                        if (i + 1 >= tokens.Count) return false;
                        i++;
                        string w = UnquotePowerShellToken(tokens[i]);
                        if (w == null || !SafeDigitsRegex.IsMatch(w)) return false;
                        continue;
                    }
                    return false;
                }
                return true;
            }

            if (cmd == "measure-object" || cmd == "measure")
            {
                for (int i = 1; i < tokens.Count; i++)
                {
                    string tok = tokens[i];
                    if (string.Equals(tok, "-Sum", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(tok, "-Average", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(tok, "-Maximum", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(tok, "-Minimum", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    if (string.Equals(tok, "-Property", StringComparison.OrdinalIgnoreCase))
                    {
                        if (i + 1 >= tokens.Count) return false;
                        i++;
                        if (!AreAllSafeScreenshotsProperties(tokens[i])) return false;
                        continue;
                    }
                    if (!tok.StartsWith("-", StringComparison.Ordinal) && AreAllSafeScreenshotsProperties(tok))
                    {
                        continue;
                    }
                    return false;
                }
                return true;
            }

            if (cmd == "convertto-json")
            {
                for (int i = 1; i < tokens.Count; i++)
                {
                    string tok = tokens[i];
                    if (string.Equals(tok, "-Compress", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    if (string.Equals(tok, "-Depth", StringComparison.OrdinalIgnoreCase))
                    {
                        if (i + 1 >= tokens.Count) return false;
                        i++;
                        string d = UnquotePowerShellToken(tokens[i]);
                        if (d == null || !SafeDigitsRegex.IsMatch(d)) return false;
                        continue;
                    }
                    return false;
                }
                return true;
            }

            if (cmd == "where-object" || cmd == "where" || cmd == "?")
            {
                // Strictly comparison-statement syntax (NO scriptblocks): Where-Object [-Property] Prop -op Literal
                int idx = 1;
                if (idx < tokens.Count && string.Equals(tokens[idx], "-Property", StringComparison.OrdinalIgnoreCase))
                {
                    idx++;
                }
                if (idx + 3 != tokens.Count) return false;
                string prop = UnquotePowerShellToken(tokens[idx]);
                string op = tokens[idx + 1];
                string val = tokens[idx + 2];
                if (prop == null || !SafeScreenshotsProperties.Contains(prop)) return false;
                if (!SafeWhereOperators.Contains(op)) return false;
                return AreAllSafeWhereLiterals(val);
            }

            return false;
        }

        private static bool TryTokenizePowerShellStage(string stage, out List<string> tokens)
        {
            tokens = new List<string>();
            if (string.IsNullOrWhiteSpace(stage)) return false;

            var raw = new List<string>();
            var cur = new StringBuilder();
            bool inQuote = false;
            char quoteChar = '\0';

            for (int i = 0; i < stage.Length; i++)
            {
                char c = stage[i];
                if (inQuote)
                {
                    cur.Append(c);
                    if (c == quoteChar)
                    {
                        inQuote = false;
                    }
                }
                else
                {
                    if (c == '\'' || c == '"')
                    {
                        inQuote = true;
                        quoteChar = c;
                        cur.Append(c);
                    }
                    else if (char.IsWhiteSpace(c))
                    {
                        if (cur.Length > 0)
                        {
                            raw.Add(cur.ToString());
                            cur.Length = 0;
                        }
                    }
                    else
                    {
                        cur.Append(c);
                    }
                }
            }

            if (inQuote) return false;
            if (cur.Length > 0)
            {
                raw.Add(cur.ToString());
            }
            if (raw.Count == 0) return false;

            // Merge comma-separated list continuations across whitespace (e.g. "a", "b" or "a" , "b" -> "a","b")
            for (int i = 0; i < raw.Count; i++)
            {
                string tok = raw[i];
                if (tokens.Count > 0 &&
                    (EndsWithUnquotedComma(tokens[tokens.Count - 1]) || StartsWithUnquotedComma(tok)))
                {
                    tokens[tokens.Count - 1] = tokens[tokens.Count - 1] + tok;
                }
                else
                {
                    tokens.Add(tok);
                }
            }

            return tokens.Count > 0;
        }

        private static bool EndsWithUnquotedComma(string tok)
        {
            if (string.IsNullOrEmpty(tok) || tok[tok.Length - 1] != ',') return false;
            bool inQuote = false;
            char quoteChar = '\0';
            for (int i = 0; i < tok.Length - 1; i++)
            {
                char c = tok[i];
                if (inQuote)
                {
                    if (c == quoteChar) inQuote = false;
                }
                else if (c == '\'' || c == '"')
                {
                    inQuote = true;
                    quoteChar = c;
                }
            }
            return !inQuote;
        }

        private static bool StartsWithUnquotedComma(string tok)
        {
            return !string.IsNullOrEmpty(tok) && tok[0] == ',';
        }

        private static bool TrySplitTopLevelCommas(string text, out List<string> items)
        {
            items = new List<string>();
            if (string.IsNullOrWhiteSpace(text)) return false;

            var cur = new StringBuilder();
            bool inQuote = false;
            char quoteChar = '\0';

            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (inQuote)
                {
                    cur.Append(c);
                    if (c == quoteChar) inQuote = false;
                }
                else
                {
                    if (c == '\'' || c == '"')
                    {
                        inQuote = true;
                        quoteChar = c;
                        cur.Append(c);
                    }
                    else if (c == ',')
                    {
                        string part = cur.ToString().Trim();
                        if (part.Length == 0) return false;
                        items.Add(part);
                        cur.Length = 0;
                    }
                    else
                    {
                        cur.Append(c);
                    }
                }
            }

            if (inQuote) return false;

            string tail = cur.ToString().Trim();
            if (tail.Length == 0) return false;
            items.Add(tail);
            return items.Count > 0;
        }

        private static bool TrySplitPowerShellParamColon(string tok, out string paramName, out string paramVal)
        {
            paramName = string.Empty;
            paramVal = string.Empty;
            if (string.IsNullOrEmpty(tok) || tok[0] != '-') return false;

            int colonIdx = tok.IndexOf(':');
            if (colonIdx <= 1 || colonIdx + 1 >= tok.Length) return false;

            for (int i = 1; i < colonIdx; i++)
            {
                if (!IsAsciiLetter(tok[i])) return false;
            }

            paramName = tok.Substring(0, colonIdx);
            paramVal = tok.Substring(colonIdx + 1);
            return true;
        }

        private static string UnquotePowerShellToken(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            string s = raw.Trim();
            if (s.Length >= 2 &&
                ((s[0] == '"' && s[s.Length - 1] == '"') ||
                 (s[0] == '\'' && s[s.Length - 1] == '\'')))
            {
                s = s.Substring(1, s.Length - 2);
            }
            if (s.IndexOf('"') >= 0 || s.IndexOf('\'') >= 0)
            {
                return null;
            }
            return s.Trim();
        }

        private static bool IsSafeScreenshotsDirectoryPath(string rawPath)
        {
            string unquoted = UnquotePowerShellToken(rawPath);
            if (string.IsNullOrWhiteSpace(unquoted)) return false;
            if (unquoted.IndexOf("..", StringComparison.Ordinal) >= 0) return false;
            if (IsUncOrDevicePath(unquoted)) return false;

            string norm = unquoted.Replace('/', '\\').TrimEnd('\\');
            if (norm.Length == 0) return false;
            if (norm.IndexOf(@"\\", StringComparison.Ordinal) >= 0) return false;

            return SafeScreenshotsDirPathRegex.IsMatch(norm);
        }

        private static bool AreAllSafeScreenshotsDirectoryPaths(string rawList, out int count)
        {
            count = 0;
            List<string> items;
            if (!TrySplitTopLevelCommas(rawList, out items)) return false;

            for (int i = 0; i < items.Count; i++)
            {
                if (!IsSafeScreenshotsDirectoryPath(items[i])) return false;
                count++;
            }
            return count > 0;
        }

        private static bool AreAllSafeScreenshotsProperties(string rawList)
        {
            List<string> items;
            if (!TrySplitTopLevelCommas(rawList, out items)) return false;

            for (int i = 0; i < items.Count; i++)
            {
                string prop = UnquotePowerShellToken(items[i]);
                if (prop == null || !SafeScreenshotsProperties.Contains(prop)) return false;
            }
            return true;
        }

        private static bool AreAllSafeScreenshotsFilterItems(string rawList)
        {
            List<string> items;
            if (!TrySplitTopLevelCommas(rawList, out items)) return false;

            for (int i = 0; i < items.Count; i++)
            {
                string pat = UnquotePowerShellToken(items[i]);
                if (string.IsNullOrEmpty(pat)) return false;
                if (pat.IndexOf("..", StringComparison.Ordinal) >= 0 ||
                    pat.IndexOf('\\') >= 0 ||
                    pat.IndexOf('/') >= 0 ||
                    pat.IndexOf(':') >= 0)
                {
                    return false;
                }
                if (!SafeScreenshotsFilterPatternRegex.IsMatch(pat)) return false;
            }
            return true;
        }

        private static bool AreAllSafeWhereLiterals(string rawList)
        {
            List<string> items;
            if (!TrySplitTopLevelCommas(rawList, out items)) return false;

            for (int i = 0; i < items.Count; i++)
            {
                string lit = items[i].Trim();
                if (!SafeWhereLiteralRegex.IsMatch(lit)) return false;
            }
            return true;
        }

        public static bool CheckShellCommandPolicy(
            string command,
            out bool requiresConfirmation,
            out string denyReason)
        {
            requiresConfirmation = false;
            denyReason = string.Empty;

            if (string.IsNullOrWhiteSpace(command))
            {
                denyReason = "empty_command";
                return false;
            }

            try
            {
                // Create de-obfuscated view (strip PowerShell backtick escapes & invisible format chars; normalize Unicode dashes, smart quotes, & fullwidth slash)
                string deobf = NormalizeShellCommandDeobf(command);
                string unquotedDeobf = StripQuotesForFlagScan(deobf);

                // 0. Explicitly allow strictly validated read-only clipboard image existence probe & Pictures\Screenshots (or Рисунки\Screenshots) listing
                //    (keeps 100% of existing secret/env:/Get-Clipboard/auth.toml/CDP/:9222/high-risk blocks intact)
                if (IsSafeClipboardImageCheckShell(command))
                {
                    return true;
                }

                // 1. Hard block: secret file / credential / API key / clipboard exfiltration (NEVER allowed, no confirm)
                if (ShellSecretHardBlockRegex.IsMatch(command) ||
                    ShellSecretHardBlockRegex.IsMatch(deobf) ||
                    ShellClipboardExfilHardBlockRegex.IsMatch(command) ||
                    ShellClipboardExfilHardBlockRegex.IsMatch(deobf))
                {
                    requiresConfirmation = false;
                    denyReason = "blocked_secret_access_in_shell";
                    return false;
                }

                // 1b. Hard block: local CDP :9222 (colon or colon-less) access or dangerous browser/Electron debug flags in shell commands
                if (IsBlockedCdpNavigationInput(command) ||
                    IsBlockedCdpNavigationInput(deobf) ||
                    IsBlockedColonlessCdpShell(command) ||
                    IsBlockedColonlessCdpShell(deobf) ||
                    IsBlockedColonlessCdpShell(unquotedDeobf) ||
                    ContainsDangerousBrowserFlag(command) ||
                    ContainsDangerousBrowserFlag(deobf))
                {
                    requiresConfirmation = false;
                    denyReason = "blocked_cdp_or_browser_flag_in_shell";
                    return false;
                }

                // 2. High-risk destructive / persistence / download-exec / encoded commands -> require 1-click confirm
                if (ShellDownloadExecRegex.IsMatch(command) ||
                    ShellDownloadExecRegex.IsMatch(deobf))
                {
                    requiresConfirmation = true;
                    denyReason = "confirm_required_download_exec";
                    return false;
                }

                if (ShellEncodedCommandRegex.IsMatch(command) ||
                    ShellEncodedCommandRegex.IsMatch(deobf) ||
                    ShellEncodedCommandRegex.IsMatch(unquotedDeobf))
                {
                    requiresConfirmation = true;
                    denyReason = "confirm_required_encoded_command";
                    return false;
                }

                if (ShellDestructiveOrPersistenceRegex.IsMatch(command) ||
                    ShellDestructiveOrPersistenceRegex.IsMatch(deobf) ||
                    ShellDestructiveOrPersistenceRegex.IsMatch(unquotedDeobf))
                {
                    requiresConfirmation = true;
                    denyReason = "confirm_required_destructive_or_persistence";
                    return false;
                }

                if (ShellRecursiveForceDeleteRegex.IsMatch(command) ||
                    ShellRecursiveForceDeleteRegex.IsMatch(deobf) ||
                    ShellRecursiveForceDeleteRegex.IsMatch(unquotedDeobf))
                {
                    requiresConfirmation = true;
                    denyReason = "confirm_required_recursive_force_delete";
                    return false;
                }

                // 3. Hard block Unicode smart-quote smuggling (PowerShell lexer treats \u2018..\u201F / \uFF02 / \uFF07 as string delimiters)
                if (ContainsUnicodeSmartQuote(command))
                {
                    requiresConfirmation = false;
                    denyReason = "blocked_unicode_smart_quote_in_shell";
                    return false;
                }

                return true;
            }
            catch (RegexMatchTimeoutException)
            {
                requiresConfirmation = false;
                denyReason = "blocked_policy_regex_timeout";
                return false;
            }
        }

        private static bool IsUnicodeSmartQuote(char c)
        {
            return (c >= '\u2018' && c <= '\u201F') || c == '\uFF02' || c == '\uFF07';
        }

        private static bool ContainsUnicodeSmartQuote(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            for (int i = 0; i < text.Length; i++)
            {
                if (IsUnicodeSmartQuote(text[i])) return true;
            }
            return false;
        }

        private static bool IsBlockedColonlessCdpShell(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return false;
            try
            {
                if (!StandalonePort9222Regex.IsMatch(raw)) return false;
                return ColonlessCdpContextRegex.IsMatch(raw);
            }
            catch (RegexMatchTimeoutException)
            {
                return true;
            }
        }

        private static string StripQuotesForFlagScan(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            var sb = new StringBuilder(text.Length);
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '\'' || c == '"' || c == ',' || c == '(' || c == ')')
                {
                    sb.Append(' ');
                }
                else
                {
                    sb.Append(c);
                }
            }
            return sb.ToString();
        }

        private static string NormalizeShellCommandDeobf(string command)
        {
            if (string.IsNullOrEmpty(command)) return string.Empty;
            var sb = new StringBuilder(command.Length);
            for (int i = 0; i < command.Length; i++)
            {
                char c = command[i];
                if (c == '`') continue;

                UnicodeCategory cat = CharUnicodeInfo.GetUnicodeCategory(c);
                if (cat == UnicodeCategory.Format || c == '\u034F' || c == '\u180E')
                {
                    continue;
                }

                if (c == '\u2010' || c == '\u2011' || c == '\u2012' || c == '\u2013' ||
                    c == '\u2014' || c == '\u2015' || c == '\u2212' || c == '\uFE58' ||
                    c == '\uFE63' || c == '\uFF0D')
                {
                    sb.Append('-');
                }
                else if (c == '\uFF0F')
                {
                    sb.Append('/');
                }
                else if (c == '\u2018' || c == '\u2019' || c == '\u201A' || c == '\u201B' || c == '\uFF07')
                {
                    sb.Append('\'');
                }
                else if (c == '\u201C' || c == '\u201D' || c == '\u201E' || c == '\u201F' || c == '\uFF02')
                {
                    sb.Append('"');
                }
                else
                {
                    sb.Append(c);
                }
            }
            return sb.ToString();
        }

        public static bool IsReparsePointPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            try
            {
                uint attrs = NativeMethods.GetFileAttributesW(path);
                if (attrs == NativeMethods.INVALID_FILE_ATTRIBUTES)
                {
                    return false;
                }
                return (attrs & NativeMethods.FILE_ATTRIBUTE_REPARSE_POINT) != 0u;
            }
            catch
            {
                return false;
            }
        }

        public static string FilterSafeAppHint(string rawHint)
        {
            if (string.IsNullOrEmpty(rawHint)) return string.Empty;

            var sb = new StringBuilder(Math.Min(rawHint.Length, 160));
            bool lastWasSpace = true;

            for (int i = 0; i < rawHint.Length && sb.Length < 160; i++)
            {
                char c = rawHint[i];
                bool allowed =
                    (c >= 'A' && c <= 'Z') ||
                    (c >= 'a' && c <= 'z') ||
                    (c >= '0' && c <= '9') ||
                    (c >= 'А' && c <= 'Я') ||
                    (c >= 'а' && c <= 'я') ||
                    c == 'Ё' || c == 'ё' ||
                    c == '.' || c == '_' || c == ',' || c == '-';

                if (allowed)
                {
                    sb.Append(c);
                    lastWasSpace = false;
                }
                else if (c == ' ' || c == '\t' || c == '\r' || c == '\n')
                {
                    if (!lastWasSpace)
                    {
                        sb.Append(' ');
                        lastWasSpace = true;
                    }
                }
            }

            return sb.ToString().Trim();
        }

        private static bool LooksLikeUriScheme(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            if (s.Length >= 2 && IsAsciiLetter(s[0]) && s[1] == ':')
            {
                // Windows drive letter (e.g. C:\...)
                return false;
            }
            return UriSchemeRegex.IsMatch(s);
        }

        private static bool ValidateTargetUriScheme(string target, out string denyReason)
        {
            denyReason = string.Empty;
            if (string.IsNullOrEmpty(target)) return true;

            if (target.Length >= 2 && IsAsciiLetter(target[0]) && target[1] == ':')
            {
                // Standard local drive path (C:\...)
                return true;
            }

            Match m = UriSchemeRegex.Match(target);
            if (!m.Success)
            {
                return true;
            }

            string scheme = m.Groups[1].Value.ToLowerInvariant();
            if (AllowedOpenAppSchemes.Contains(scheme))
            {
                return true;
            }

            if (scheme == "shell" && SafeAppsFolderRegex.IsMatch(target))
            {
                return true;
            }

            denyReason = "disallowed_uri_scheme_" + scheme;
            return false;
        }

        private static string ExtractExecutableBaseName(string target)
        {
            if (string.IsNullOrEmpty(target)) return string.Empty;
            try
            {
                string trimmed = target.Trim().Trim('"');
                if (LooksLikeUriScheme(trimmed)) return string.Empty;
                return Path.GetFileName(trimmed).ToLowerInvariant();
            }
            catch
            {
                return string.Empty;
            }
        }

        private static bool IsUncOrDevicePath(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            return path.StartsWith(@"\\", StringComparison.Ordinal) ||
                   path.StartsWith("//", StringComparison.Ordinal) ||
                   path.StartsWith(@"\??\", StringComparison.Ordinal);
        }

        private static bool HasNtfsAlternateDataStream(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            int firstColon = path.IndexOf(':');
            if (firstColon < 0) return false;
            if (firstColon == 0) return true;
            if (firstColon == 1)
            {
                if (!IsAsciiLetter(path[0])) return true;
                return path.IndexOf(':', 2) >= 0;
            }
            return true;
        }

        private static bool HasTrailingDotOrSpaceViolation(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            if (path.EndsWith(".", StringComparison.Ordinal) || path.EndsWith(" ", StringComparison.Ordinal))
            {
                return true;
            }

            string[] parts = path.Split(new char[] { '\\', '/' });
            for (int i = 0; i < parts.Length; i++)
            {
                string seg = parts[i];
                if (seg.Length == 0 || seg == "." || seg == "..") continue;
                if (seg.EndsWith(".", StringComparison.Ordinal) || seg.EndsWith(" ", StringComparison.Ordinal))
                {
                    return true;
                }
            }
            return false;
        }

        private static bool HasReservedDeviceSegment(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            string[] parts = path.Split(new char[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < parts.Length; i++)
            {
                string seg = parts[i];
                if (i == 0 && seg.Length == 2 && seg[1] == ':') continue;
                int dot = seg.IndexOf('.');
                string stem = dot >= 0 ? seg.Substring(0, dot) : seg;
                if (ReservedDeviceNames.Contains(stem))
                {
                    return true;
                }
            }
            return false;
        }

        private static bool IsAsciiLetter(char c)
        {
            return (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z');
        }

        private static string SanitizeNonceToken(string nonce)
        {
            if (string.IsNullOrEmpty(nonce)) return string.Empty;
            var sb = new StringBuilder(nonce.Length);
            for (int i = 0; i < nonce.Length && sb.Length < 32; i++)
            {
                char c = nonce[i];
                if ((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F'))
                {
                    sb.Append(char.ToLowerInvariant(c));
                }
            }
            return sb.ToString();
        }

        private static string SanitizeLabelToken(string label)
        {
            if (string.IsNullOrEmpty(label)) return string.Empty;
            var sb = new StringBuilder(Math.Min(label.Length, 48));
            for (int i = 0; i < label.Length && sb.Length < 48; i++)
            {
                char c = label[i];
                if ((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') ||
                    c == '_' || c == '-' || c == '.' || c == ':')
                {
                    sb.Append(c);
                }
            }
            return sb.ToString();
        }

        private static bool IsAllowedExecutableTargetExtension(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            string low = path.Trim().Trim('"').Replace('/', '\\').ToLowerInvariant();
            for (int i = 0; i < SecretDirFragments.Length; i++)
            {
                if (low.IndexOf(SecretDirFragments[i], StringComparison.Ordinal) >= 0)
                {
                    return false;
                }
            }
            return low.EndsWith(".exe", StringComparison.Ordinal) ||
                   low.EndsWith(".lnk", StringComparison.Ordinal) ||
                   low.EndsWith(".appref-ms", StringComparison.Ordinal) ||
                   low.EndsWith(".msc", StringComparison.Ordinal);
        }

        private static bool ContainsSecretPathInArgs(string rawArgs)
        {
            if (string.IsNullOrWhiteSpace(rawArgs)) return false;
            string low = rawArgs.Replace('/', '\\').ToLowerInvariant();
            string lowProbe = low + "\\";
            for (int i = 0; i < SecretDirFragments.Length; i++)
            {
                if (lowProbe.IndexOf(SecretDirFragments[i], StringComparison.Ordinal) >= 0)
                {
                    return true;
                }
            }
            // Browser profile & token stores (may contain spaces like "User Data\Default\Login Data")
            if (low.IndexOf(@"\user data\", StringComparison.Ordinal) >= 0 ||
                low.IndexOf(@"\opera software\", StringComparison.Ordinal) >= 0 ||
                low.IndexOf(@"\firefox\profiles\", StringComparison.Ordinal) >= 0 ||
                low.IndexOf(@"\tdata\", StringComparison.Ordinal) >= 0 ||
                low.IndexOf(".dpapi", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("account_credentials", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("provider_vault", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("personal_kb", StringComparison.Ordinal) >= 0)
            {
                return true;
            }
            if (lowProbe.IndexOf(@"\appdata\roaming\deskdive\", StringComparison.Ordinal) >= 0 &&
                lowProbe.IndexOf(@"\appdata\roaming\deskdive\logs\", StringComparison.Ordinal) < 0)
            {
                return true;
            }
            foreach (string secretName in SecretExactFileNames)
            {
                if (string.IsNullOrEmpty(secretName) || secretName.Length < 4) continue;
                int idx = low.IndexOf(secretName, StringComparison.Ordinal);
                while (idx >= 0)
                {
                    bool leftOk = (idx == 0) || (low[idx - 1] == '\\' || low[idx - 1] == ' ' || low[idx - 1] == '"' || low[idx - 1] == '\'');
                    int end = idx + secretName.Length;
                    bool rightOk = (end == low.Length) || (low[end] == '\\' || low[end] == ' ' || low[end] == '"' || low[end] == '\'' || low[end] == ':');
                    if (leftOk && rightOk)
                    {
                        return true;
                    }
                    idx = low.IndexOf(secretName, idx + 1, StringComparison.Ordinal);
                }
            }
            return false;
        }

        private static string[] SplitArgsPreserveQuotes(string args)
        {
            var list = new List<string>();
            if (string.IsNullOrEmpty(args)) return list.ToArray();
            var cur = new StringBuilder();
            bool inQuotes = false;
            char quoteChar = '\0';
            for (int i = 0; i < args.Length; i++)
            {
                char c = args[i];
                if (inQuotes)
                {
                    if (c == quoteChar)
                    {
                        inQuotes = false;
                    }
                    else
                    {
                        cur.Append(c);
                    }
                }
                else
                {
                    if (c == '"' || c == '\'')
                    {
                        inQuotes = true;
                        quoteChar = c;
                    }
                    else if (c == ' ' || c == '\t')
                    {
                        if (cur.Length > 0)
                        {
                            list.Add(cur.ToString());
                            cur.Length = 0;
                        }
                    }
                    else
                    {
                        cur.Append(c);
                    }
                }
            }
            if (cur.Length > 0) list.Add(cur.ToString());
            return list.ToArray();
        }

        private static string ReplaceOrdinalIgnoreCase(string source, string oldValue, string newValue)
        {
            if (string.IsNullOrEmpty(source) || string.IsNullOrEmpty(oldValue)) return source;
            int idx = source.IndexOf(oldValue, StringComparison.OrdinalIgnoreCase);
            if (idx < 0) return source;

            var sb = new StringBuilder(source.Length);
            int pos = 0;
            while (idx >= 0)
            {
                sb.Append(source, pos, idx - pos);
                sb.Append(newValue);
                pos = idx + oldValue.Length;
                idx = source.IndexOf(oldValue, pos, StringComparison.OrdinalIgnoreCase);
            }
            sb.Append(source, pos, source.Length - pos);
            return sb.ToString();
        }
    }
}
