using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace DeskDiveTray
{
    public sealed class KbProfileSummary
    {
        public string OwnerName;
        public string Role;
        public string WorkStyle;
        public string Languages;
        public string Notes;

        public KbProfileSummary()
        {
            OwnerName = string.Empty;
            Role = string.Empty;
            WorkStyle = string.Empty;
            Languages = string.Empty;
            Notes = string.Empty;
        }

        internal KbProfileSummary Clone()
        {
            var copy = new KbProfileSummary();
            copy.OwnerName = OwnerName ?? string.Empty;
            copy.Role = Role ?? string.Empty;
            copy.WorkStyle = WorkStyle ?? string.Empty;
            copy.Languages = Languages ?? string.Empty;
            copy.Notes = Notes ?? string.Empty;
            return copy;
        }
    }

    public sealed class KbAppEntry
    {
        public string Id;
        public string Name;
        public List<string> Aliases;
        public string Kind;
        public string TargetPath;
        public string WindowTitleHint;
        public string Notes;

        public KbAppEntry()
        {
            Id = string.Empty;
            Name = string.Empty;
            Aliases = new List<string>();
            Kind = "app";
            TargetPath = string.Empty;
            WindowTitleHint = string.Empty;
            Notes = string.Empty;
        }

        internal KbAppEntry Clone()
        {
            var copy = new KbAppEntry();
            copy.Id = Id ?? string.Empty;
            copy.Name = Name ?? string.Empty;
            copy.Aliases = PersonalKnowledgeBase.CloneStringList(Aliases);
            copy.Kind = Kind ?? "app";
            copy.TargetPath = TargetPath ?? string.Empty;
            copy.WindowTitleHint = WindowTitleHint ?? string.Empty;
            copy.Notes = Notes ?? string.Empty;
            return copy;
        }
    }

    public sealed class KbPluginScriptEntry
    {
        public string Id;
        public string Name;
        public List<string> Aliases;
        public string HarnessOrTool;
        public string HowToOpen;
        public string PathOrCommand;
        public string Purpose;

        public KbPluginScriptEntry()
        {
            Id = string.Empty;
            Name = string.Empty;
            Aliases = new List<string>();
            HarnessOrTool = string.Empty;
            HowToOpen = string.Empty;
            PathOrCommand = string.Empty;
            Purpose = string.Empty;
        }

        internal KbPluginScriptEntry Clone()
        {
            var copy = new KbPluginScriptEntry();
            copy.Id = Id ?? string.Empty;
            copy.Name = Name ?? string.Empty;
            copy.Aliases = PersonalKnowledgeBase.CloneStringList(Aliases);
            copy.HarnessOrTool = HarnessOrTool ?? string.Empty;
            copy.HowToOpen = HowToOpen ?? string.Empty;
            copy.PathOrCommand = PathOrCommand ?? string.Empty;
            copy.Purpose = Purpose ?? string.Empty;
            return copy;
        }
    }

    public sealed class KbContactEntry
    {
        public string Id;
        public string Name;
        public List<string> Aliases;
        public string Messenger;
        public string AccountHint;
        public string HandleOrChatName;
        public string Notes;

        public KbContactEntry()
        {
            Id = string.Empty;
            Name = string.Empty;
            Aliases = new List<string>();
            Messenger = string.Empty;
            AccountHint = string.Empty;
            HandleOrChatName = string.Empty;
            Notes = string.Empty;
        }

        internal KbContactEntry Clone()
        {
            var copy = new KbContactEntry();
            copy.Id = Id ?? string.Empty;
            copy.Name = Name ?? string.Empty;
            copy.Aliases = PersonalKnowledgeBase.CloneStringList(Aliases);
            copy.Messenger = Messenger ?? string.Empty;
            copy.AccountHint = AccountHint ?? string.Empty;
            copy.HandleOrChatName = HandleOrChatName ?? string.Empty;
            copy.Notes = Notes ?? string.Empty;
            return copy;
        }
    }

    public sealed class KbAccountEntry
    {
        public string Id;
        public string Alias;
        public List<string> Services;
        public string Login;
        public string Notes;
        public bool HasPassword;

        public KbAccountEntry()
        {
            Id = string.Empty;
            Alias = string.Empty;
            Services = new List<string>();
            Login = string.Empty;
            Notes = string.Empty;
            HasPassword = false;
        }

        internal KbAccountEntry Clone()
        {
            var copy = new KbAccountEntry();
            copy.Id = Id ?? string.Empty;
            copy.Alias = Alias ?? string.Empty;
            copy.Services = PersonalKnowledgeBase.CloneStringList(Services);
            copy.Login = Login ?? string.Empty;
            copy.Notes = Notes ?? string.Empty;
            copy.HasPassword = HasPassword;
            return copy;
        }
    }

    public sealed class KbFactEntry
    {
        public string Id;
        public string Category;
        public string Key;
        public string Value;
        public List<string> Tags;

        public KbFactEntry()
        {
            Id = string.Empty;
            Category = "general";
            Key = string.Empty;
            Value = string.Empty;
            Tags = new List<string>();
        }

        internal KbFactEntry Clone()
        {
            var copy = new KbFactEntry();
            copy.Id = Id ?? string.Empty;
            copy.Category = Category ?? "general";
            copy.Key = Key ?? string.Empty;
            copy.Value = Value ?? string.Empty;
            copy.Tags = PersonalKnowledgeBase.CloneStringList(Tags);
            return copy;
        }
    }

    public sealed class PersonalKbDocument
    {
        public int SchemaVersion;
        public string UpdatedUtc;
        public KbProfileSummary Profile;
        public List<KbAppEntry> Apps;
        public List<KbPluginScriptEntry> Plugins;
        public List<KbContactEntry> Contacts;
        public List<KbAccountEntry> Accounts;
        public List<KbFactEntry> Facts;

        public PersonalKbDocument()
        {
            SchemaVersion = 1;
            UpdatedUtc = string.Empty;
            Profile = new KbProfileSummary();
            Apps = new List<KbAppEntry>();
            Plugins = new List<KbPluginScriptEntry>();
            Contacts = new List<KbContactEntry>();
            Accounts = new List<KbAccountEntry>();
            Facts = new List<KbFactEntry>();
        }

        internal PersonalKbDocument Clone()
        {
            var copy = new PersonalKbDocument();
            copy.SchemaVersion = SchemaVersion > 0 ? SchemaVersion : 1;
            copy.UpdatedUtc = UpdatedUtc ?? string.Empty;
            copy.Profile = Profile != null ? Profile.Clone() : new KbProfileSummary();

            if (Apps != null)
            {
                copy.Apps = new List<KbAppEntry>(Apps.Count);
                for (int i = 0; i < Apps.Count; i++)
                {
                    if (Apps[i] != null) copy.Apps.Add(Apps[i].Clone());
                }
            }
            if (Plugins != null)
            {
                copy.Plugins = new List<KbPluginScriptEntry>(Plugins.Count);
                for (int i = 0; i < Plugins.Count; i++)
                {
                    if (Plugins[i] != null) copy.Plugins.Add(Plugins[i].Clone());
                }
            }
            if (Contacts != null)
            {
                copy.Contacts = new List<KbContactEntry>(Contacts.Count);
                for (int i = 0; i < Contacts.Count; i++)
                {
                    if (Contacts[i] != null) copy.Contacts.Add(Contacts[i].Clone());
                }
            }
            if (Accounts != null)
            {
                copy.Accounts = new List<KbAccountEntry>(Accounts.Count);
                for (int i = 0; i < Accounts.Count; i++)
                {
                    if (Accounts[i] != null) copy.Accounts.Add(Accounts[i].Clone());
                }
            }
            if (Facts != null)
            {
                copy.Facts = new List<KbFactEntry>(Facts.Count);
                for (int i = 0; i < Facts.Count; i++)
                {
                    if (Facts[i] != null) copy.Facts.Add(Facts[i].Clone());
                }
            }
            return copy;
        }
    }

    public sealed class KbCompileResult
    {
        public bool Ok;
        public string SummaryRu;
        public string ErrorDetail;
        public int AddedOrUpdatedApps;
        public int AddedOrUpdatedPlugins;
        public int AddedOrUpdatedContacts;
        public int AddedOrUpdatedAccounts;
        public int AddedOrUpdatedFacts;
        public int VaultedPasswordsCount;
        public string UsedModel;

        public KbCompileResult()
        {
            Ok = false;
            SummaryRu = string.Empty;
            ErrorDetail = string.Empty;
            UsedModel = string.Empty;
        }
    }

    public sealed class KbScanResult
    {
        public bool Ok;
        public int DiscoveredTotal;
        public int AddedCount;
        public string SummaryRu;

        public KbScanResult()
        {
            Ok = false;
            SummaryRu = string.Empty;
        }
    }

    public sealed class KbAppResolution
    {
        public string Id;
        public string Name;
        public string Kind;
        public string TargetPath;
        public string WindowTitleHint;
        public string Notes;

        public KbAppResolution()
        {
            Id = string.Empty;
            Name = string.Empty;
            Kind = "app";
            TargetPath = string.Empty;
            WindowTitleHint = string.Empty;
            Notes = string.Empty;
        }
    }

    internal static class PersonalKnowledgeBase
    {
        private const int CurrentSchemaVersion = 1;
        private const long MaxKbFileBytes = 512L * 1024L;
        private const long MaxCredVaultBytes = 256L * 1024L;
        private const int MaxJsonLength = 1024 * 1024;
        private const int DefaultContextMaxChars = 1200;
        private const int CompileUtilityTimeoutMs = 35000;
        private const int MaxScannedApps = 140;
        private const long KbStatCacheTtlMs = 1000L;
        private const long CredStatCacheTtlMs = 1000L;

        private const string VaultSecretRefPrefix = "[VAULT_SECRET_REF_";
        private const string VaultSecretRefSuffix = "]";

        private static readonly Encoding Utf8NoBom = new UTF8Encoding(false);
        private static readonly byte[] CredVaultEntropy =
            new UTF8Encoding(false).GetBytes("DeskDive.Skydive.PersonalKbCredVault.v14");

        // Lock ordering rule: ALWAYS acquire KbLock before VaultLock when both are needed.
        private static readonly object KbLock = new object();
        private static readonly object VaultLock = new object();

        private static int _saveSeq;
        private static string _testKbPathOverride;
        private static string _testCredVaultPathOverride;

        // Cached KB document & search/alias index for < 1ms hot-path lookups
        private static string _cachedKbPath;
        private static string _cachedKbStatPath;
        private static long _cachedKbStatCheckMs = -10000L;
        private static long _cachedKbMtimeTicks = -1L;
        private static long _cachedKbLen = -1L;
        private static PersonalKbDocument _cachedKbDoc;
        private static KbSearchIndex _cachedSearchIndex;

        // Cached DPAPI credential map (accountId -> plaintext password, memory-only)
        private static string _cachedCredPath;
        private static string _cachedCredStatPath;
        private static long _cachedCredStatCheckMs = -10000L;
        private static long _cachedCredMtimeTicks = -1L;
        private static long _cachedCredLen = -1L;
        private static Dictionary<string, string> _cachedCredMap;

        // Deduplicate corrupt vault quarantine per (path, mtime, len)
        private static string _lastQuarantinedPath;
        private static long _lastQuarantinedMtimeTicks = -1L;
        private static long _lastQuarantinedLen = -1L;

        private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(1500);

        private const string PasswordKeywordCore =
            @"(?:парол[ьяеюи]\w*|пасс(?:ворд\w*)?|пвд|pass(?:word|code|phrase)?|pwd|секретн\w*\s+(?:код\w*(?:\s+доступа)?|слов\w*|парол\w*)|код\s+доступа)";

        private const string PasswordFillerOpt =
            @"(?:\s+(?:такой(?:-то)?|следующ(?:ий|ее)|в\s+формате|в\s+скобках|в\s+кавычках|это|будет|там|равен|стоит|is|equals|in\s+brackets|is\s+set\s+to)){0,2}";

        // SEC-R5-01: O(N) non-backtracking descriptor word allowing intra-word hyphens (вай-фая, онлайн-банка, e-mail)
        // while refusing clause conjunctions (и/а/но/или/and/but/or) and subsequent credential/PIN keywords.
        private const string PrepTargetWord =
            @"(?!(?:и|а|но|или|and|but|or|парол[ьяеюи]\w*|пасс(?:ворд\w*)?|пвд|pass(?:word|code|phrase)?|pwd|пин(?:[\s\-]?код\w*)?|pin(?:[\s\-]?code)?)(?=$|[\s.,!?;:\-\u2013\u2014=""'«»()\[\]]))[^\s.,!?;:\-\u2013\u2014=""'«»()\[\]]{1,20}(?:-[^\s.,!?;:\-\u2013\u2014=""'«»()\[\]]{1,20}){0,2}";

        private const string PasswordPrepPhraseOpt =
            @"(?:\s+(?:от|для|к|ко|на|в|во|по|for|of|to|on|in|at)\s+(?:" + PrepTargetWord + @"\s+){0,3}" + PrepTargetWord + @")?";

        // SEC-R3-01 / SEC-R5-01: Drop RegexOptions.Compiled on pre-interception patterns so cold .NET 4.8 IL emission
        // never burns >200ms of timeout budget under CPU load; require whitespace around dash delimiters so intra-word
        // hyphens (пин-код, вай-фая, онлайн-банка, e-mail) are never misparsed as key-value separators.
        // Pattern 1: Quoted password after RU/EN keyword + optional prep target (1..4 words) + optional filler
        private static readonly Regex QuotedPasswordRegex = new Regex(
            @"(?i)(?<![а-яёa-z0-9_])(" + PasswordKeywordCore + PasswordPrepPhraseOpt + PasswordFillerOpt +
            @"(?:\s*[:=]\s*|\s+[\-\u2013\u2014]\s+|\s+))(?:""([^""\r\n]{2,128})""|'([^'\r\n]{2,128})'|«([^»\r\n]{2,128})»)",
            RegexOptions.CultureInvariant,
            RegexTimeout);

        // Pattern 2a: Unquoted password after keyword + optional prep target + optional filler + explicit separator (: = or spaced - – —)
        private static readonly Regex UnquotedPasswordExplicitDelimRegex = new Regex(
            @"(?i)(?<![а-яёa-z0-9_])(" + PasswordKeywordCore + PasswordPrepPhraseOpt + PasswordFillerOpt +
            @"(?:\s*[:=]\s*|\s+[\-\u2013\u2014]\s+))([^\s""'«»]{3,128})",
            RegexOptions.CultureInvariant,
            RegexTimeout);

        // Pattern 2b: Unquoted password directly after keyword + optional filler + whitespace ("пасс 12345678", "пароль в скобках (Pass#123)")
        private static readonly Regex UnquotedPasswordDirectRegex = new Regex(
            @"(?i)(?<![а-яёa-z0-9_])(" + PasswordKeywordCore + PasswordFillerOpt + @"\s+)([^\s""'«»]{3,128})",
            RegexOptions.CultureInvariant,
            RegexTimeout);

        // Pattern 2c (SEC-R4-01): Prefix-only match for O(N) bounded local clause scanning (never greedily swallows subsequent same-line password clauses)
        private static readonly Regex UnquotedPasswordPrepPrefixRegex = new Regex(
            @"(?i)(?<![а-яёa-z0-9_])" + PasswordKeywordCore + @"\s+(?:от|для|к|ко|на|в|во|по|for|of|to|on|in|at)\s+",
            RegexOptions.CultureInvariant,
            RegexTimeout);

        private static readonly Regex NextPasswordKeywordRegex = new Regex(
            @"(?i)(?<![а-яёa-z0-9_])(?:" + PasswordKeywordCore + @"|пин(?:[\s\-]?код\w*)?|pin(?:[\s\-]?code)?)(?![а-яёa-z0-9_])",
            RegexOptions.CultureInvariant,
            RegexTimeout);

        // Pattern 3: Email followed by delimiter (/ | :) and password token
        private static readonly Regex EmailDelimPasswordRegex = new Regex(
            @"(?i)(?<![A-Za-z0-9._%+\-])([A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,})(\s*(?:/|\||:)\s*)([^\s""'«»]{4,128})",
            RegexOptions.CultureInvariant,
            RegexTimeout);

        // Pattern 4 (LC-R3-02 / SEC-R6-02): PIN code reusing PrepTargetWord (supports hyphenated targets like "пин-код от онлайн-банка 4829")
        private static readonly Regex ExplicitPinRegex = new Regex(
            @"(?i)(?<![а-яёa-z0-9_])((?:пин(?:[\s\-]?код\w*)?|pin(?:[\s\-]?code)?)(?:\s+(?:от|для|к|ко|на|for|of|to)\s+(?:" + PrepTargetWord + @"\s+){0,3}" + PrepTargetWord + @")?(?:\s+(?:это|будет|is))?(?:\s*[:=]\s*|\s+[\-\u2013\u2014]\s+|\s+))([A-Za-z0-9_\-!@#$%^&*]{4,32})",
            RegexOptions.CultureInvariant,
            RegexTimeout);

        // Placeholder cleanup regex
        private static readonly Regex VaultRefTokenRegex = new Regex(
            @"\[?VAULT_SECRET_REF_\d+\]?",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
            RegexTimeout);

        // Visible window summary parser matching ScreenAndUia.ListVisibleWindowsSummary()
        private static readonly Regex VisibleWindowLineRegex = new Regex(
            @"^#\d+\s+(?:\[ACTIVE\]\s+)?hwnd=\d+\s+([^:\r\n]{1,64}):\s+([^\r\n]+?)\s+\[(MAIN|POPUP)\s+\d+x\d+\]",
            RegexOptions.CultureInvariant | RegexOptions.Compiled,
            RegexTimeout);

        private static readonly Regex CloneNameRegex = new Regex(
            @"(?i)(?:\b(?:clone|клон|copy|копия)\b|(?:\s|[#№(\-_])\d{1,2}\)?$)",
            RegexOptions.CultureInvariant | RegexOptions.Compiled,
            RegexTimeout);

        private static readonly Regex EmailExtractRegex = new Regex(
            @"[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}",
            RegexOptions.CultureInvariant | RegexOptions.Compiled,
            RegexTimeout);

        private static readonly Regex HandleExtractRegex = new Regex(
            @"(?<![A-Za-z0-9._%+\-])@[A-Za-z0-9_]{3,40}\b",
            RegexOptions.CultureInvariant | RegexOptions.Compiled,
            RegexTimeout);

        private static readonly Regex UrlExtractRegex = new Regex(
            @"(?i)\bhttps?://[^\s""'<>]+",
            RegexOptions.CultureInvariant | RegexOptions.Compiled,
            RegexTimeout);

        private static readonly Regex WinPathExtractRegex = new Regex(
            @"(?i)(?:[A-Za-z]:\\[^\r\n""'<>|]+?\.(?:exe|lnk|bat|cmd|ps1|py))",
            RegexOptions.CultureInvariant | RegexOptions.Compiled,
            RegexTimeout);

        private static readonly HashSet<string> NonSecretStopWords = new HashSet<string>(
            new string[]
            {
                "не", "нет", "без", "нужен", "нужно", "нужна", "нужны", "от", "для", "на", "из", "по",
                "к", "ко", "в", "во", "и", "а", "или", "но", "что", "как", "где", "когда", "если", "чтобы", "пока",
                "сначала", "после", "перед", "через", "спроси", "уточни", "попроси", "скажи",
                "это", "такой", "такой-то",
                "там", "мой", "моя", "мое", "моё", "моей", "моего", "наш", "наша", "нашей", "новый", "старый",
                "текущий", "скрыт", "пустой", "пуст", "сохранен", "сохранён", "будет", "равен", "стоит",
                "хранится", "вводится", "локально", "автоматически", "зашифрован", "шифруется",
                "отдельно", "укажу", "позже", "потом", "сам", "сама", "формате", "скобках", "кавычках", "доступа",
                "is", "are", "not", "no", "none", "for", "of", "to", "from", "and", "or", "the", "in", "on", "at",
                "when", "if", "while", "before", "after", "ask",
                "my", "our", "new", "old", "hidden", "redacted", "saved", "stored", "empty", "null",
                "true", "false", "local", "dpapi", "vault", "encrypted", "unknown", "optional", "brackets"
            },
            StringComparer.OrdinalIgnoreCase);

        private static readonly HashSet<string> NegativePasswordContextVerbs = new HashSet<string>(
            new string[]
            {
                "забыл", "забыла", "забыли", "потерял", "потеряла", "сбрось", "сбросить", "сбросил",
                "смени", "сменить", "сменил", "поменяй", "поменять", "поменял", "восстанови", "восстановить",
                "узнать", "найти", "где", "какой", "какая", "какие", "вспомни", "вспомнить", "проверь",
                "спроси", "спросить", "уточни", "уточнить", "попроси", "попросить",
                "forgot", "forgotten", "lost", "reset", "change", "recover", "find", "where", "what", "ask"
            },
            StringComparer.OrdinalIgnoreCase);

        private static readonly HashSet<string> BenignTargetOrVerbWords = new HashSet<string>(
            new string[]
            {
                "я", "мы", "ты", "вы", "он", "она", "они", "мне", "меня", "себе", "всегда", "обычно", "часто",
                "ввожу", "ввести", "вводить", "храню", "хранить", "помню", "знаю", "руками", "вручную",
                "сайт", "сайте", "сайта", "сайту", "почта", "почты", "почте", "почту", "аккаунт", "аккаунта",
                "аккаунте", "аккаунту", "учетка", "учетки", "учетке", "профиль", "профиля", "профиле",
                "рабочий", "рабочего", "рабочей", "рабочем", "личный", "личного", "личной", "личном",
                "основной", "основного", "основной", "запасной", "запасного", "второй", "второго", "первый",
                "первого", "главный", "главного", "корпоративный", "корпоративного", "домашний", "домашнего",
                "гитхаб", "гитхаба", "гитхабе", "гитлаб", "гитлаба", "гугл", "гугла", "гугле",
                "яндекс", "яндекса", "яндексе", "телеграм", "телеграма", "телеграме", "телеги", "телеге",
                "дискорд", "дискорда", "стим", "стима", "вконтакте", "инстаграм", "банка", "карты", "сервиса",
                "открой", "покажи", "зайди", "войди", "сделай", "напиши", "сейчас", "сегодня", "вчера",
                "логин", "login", "email", "потом", "позже", "здесь", "тут", "очень", "просто", "только"
            },
            StringComparer.OrdinalIgnoreCase);

        private static readonly HashSet<string> CompanionAppSuffixTokens = new HashSet<string>(
            new string[]
            {
                "monitor", "updater", "update", "helper", "installer", "uninstaller", "uninstall",
                "setup", "crash", "reporter", "daemon", "service", "tray", "remote", "diagnostics",
                "diagnostic", "inspector", "viewer", "config", "configurator", "launcher",
                "монитор", "обновление", "установщик", "помощник"
            },
            StringComparer.OrdinalIgnoreCase);

        private static readonly HashSet<string> BenignBrandQualifiers = new HashSet<string>(
            new string[]
            {
                "desktop", "ide", "browser", "app", "client", "pro", "plus", "beta", "canary",
                "x64", "64", "x86", "google", "microsoft", "mozilla", "gx", "windows", "preview"
            },
            StringComparer.OrdinalIgnoreCase);

        private static readonly HashSet<string> CloneModifierTokens = new HashSet<string>(
            new string[] { "clone", "клон", "copy", "копия", "профиль", "profile", "экземпляр", "instance" },
            StringComparer.OrdinalIgnoreCase);

        private static readonly HashSet<string> PlainServiceWords = new HashSet<string>(
            new string[]
            {
                "gmail", "github", "gitlab", "telegram", "yandex", "mail", "outlook", "openai",
                "anthropic", "claude", "google", "discord", "vk", "work", "personal", "main",
                "backup", "office", "home", "admin", "dev", "prod", "test", "steam", "notion",
                "figma", "slack", "whatsapp", "spotify", "twitter", "reddit", "linkedin", "azure",
                "aws", "gcp", "cloudflare", "vercel", "stripe", "bitbucket", "jira", "confluence"
            },
            StringComparer.OrdinalIgnoreCase);

        private static readonly HashSet<string> AllowedAppKinds = new HashSet<string>(
            new string[] { "app", "clone", "browser", "harness", "url" },
            StringComparer.OrdinalIgnoreCase);

        private static readonly HashSet<string> IgnoredScanProcesses = new HashSet<string>(
            new string[]
            {
                "explorer", "applicationframehost", "textinputhost", "searchhost", "shellexperiencehost",
                "startmenuexperiencehost", "systemsettings", "lockapp", "deskdive", "deskdivetray",
                "taskmgr", "taskhostw", "dwm", "csrss", "winlogon", "conhost", "msiexec", "rundll32",
                "nvidia share", "nvcontainer", "overlay", "snippingtool", "screenclippinghost"
            },
            StringComparer.OrdinalIgnoreCase);

        private static readonly string[] IgnoredShortcutFragments = new string[]
        {
            "uninstall", "удалить", "удаление", "деинсталл", "readme", "read me", "manual",
            "documentation", "документация", "справка", "help", "license", "лицензия",
            "release notes", "website", "web site", "homepage", "visit ", "check for updates",
            "update ", "обновление", "repair", "modify", "support", "feedback", "eula",
            "character map", "narrator", "magnifier", "on-screen keyboard", "steps recorder",
            "windows fax", "component services", "event viewer", "iscsi", "odbc", "performance monitor",
            "recovery drive", "resource monitor", "services", "system configuration", "system information",
            "task scheduler", "windows defender", "windows memory", "defragment", "disk cleanup"
        };

        private static readonly string[] HarnessKeywords = new string[]
        {
            "codex", "claude", "antigravity", "cursor", "windsurf", "t3 code", "vscode",
            "visual studio", "rider", "pycharm", "intellij", "webstorm", "goland", "zed", "warp"
        };

        private static readonly string[] BrowserKeywords = new string[]
        {
            "chrome", "opera", "edge", "firefox", "brave", "vivaldi", "yandex", "chromium", "arc", "waterfox", "tor browser"
        };

        private static readonly string[] AccountIntentCues = new string[]
        {
            "логин", "парол", "войти", "войди", "залогин", "аккаунт", "учетк", "почт", "email",
            "емейл", "мэйл", "мейл", "login", "password", "sign", "account", "auth", "авториз", "вход"
        };

        private static readonly string[] ContactIntentCues = new string[]
        {
            "напиши", "написать", "отправ", "сообщен", "позвон", "контакт", "чат", "перешл",
            "скажи", "телеграм", "телег", "ватсап", "вотсап", "дискорд", "слак", "message",
            "send", "chat", "contact", "call", "reply", "ответ"
        };

        private static readonly string[] PluginIntentCues = new string[]
        {
            "плагин", "скрипт", "скилл", "воркфлоу", "харнес", "mcp", "plugin", "script",
            "skill", "harness", "workflow", "команд", "автомат", "модул", "расширен"
        };

        private static readonly string[] AppIntentCues = new string[]
        {
            "открой", "открыт", "запуст", "переключ", "зайди", "клон", "браузер", "окно",
            "приложен", "программ", "open", "launch", "switch", "focus", "clone", "browser", "app"
        };

        private sealed class IndexedKbDoc
        {
            public string Category; // "app"|"plugin"|"contact"|"account"|"fact"
            public int SourceIndex;
            public string Id;
            public string RenderLine;
            public string PrimaryNorm;
            public List<string> NormAliases;
            public Dictionary<string, int> TermFreqs;
            public Dictionary<string, int> StemmedTermFreqs;
            public List<string> UniqueTokens;
            public HashSet<string> Prefix3Set;
            public int DocLength;
        }

        private sealed class KbSearchIndex
        {
            public List<IndexedKbDoc> Docs;
            public Dictionary<string, int> DocFreq;
            public Dictionary<string, int> StemDocFreq;
            public double AvgDocLen;
            public Dictionary<string, KbAppResolution> ExactAliasMap;
            public Dictionary<string, KbAppResolution> InflectedAliasMap;
            public List<AliasCandidate> AliasCandidates;
        }

        private sealed class AliasCandidate
        {
            public KbAppResolution Resolution;
            public string NormName;
            public List<string> NormAliases;
            public HashSet<string> TokenSet;
            public string TrailingNumber;
            public bool IsPlugin;
        }

        private sealed class ScoredDoc
        {
            public IndexedKbDoc Doc;
            public double Score;
        }

        private sealed class ParsedIncomingAccount
        {
            public KbAccountEntry Entry;
            public string SecretRef;
        }

        private sealed class ParsedCompilePayload
        {
            public KbProfileSummary Profile;
            public List<KbAppEntry> Apps;
            public List<KbPluginScriptEntry> Plugins;
            public List<KbContactEntry> Contacts;
            public List<ParsedIncomingAccount> Accounts;
            public List<KbFactEntry> Facts;

            public ParsedCompilePayload()
            {
                Profile = new KbProfileSummary();
                Apps = new List<KbAppEntry>();
                Plugins = new List<KbPluginScriptEntry>();
                Contacts = new List<KbContactEntry>();
                Accounts = new List<ParsedIncomingAccount>();
                Facts = new List<KbFactEntry>();
            }
        }

        private sealed class SecretBindingEntry
        {
            public KbAccountEntry Account;
            public string SecretRef;
            public bool Bound;
        }

        private sealed class KnownBrowserSpec
        {
            public string Name;
            public string[] Aliases;
            public string WindowTitleHint;
            public string[] RelativePaths;
            public Environment.SpecialFolder[] Roots;
        }

        private sealed class WellKnownAppAliasRule
        {
            public string MatchToken;
            public string[] Aliases;
            public string Kind;
            public string WindowTitleHint;
        }

        private static readonly WellKnownAppAliasRule[] WellKnownAliasRules = new WellKnownAppAliasRule[]
        {
            // Multi-word & specific brands strictly BEFORE generic single-word brands!
            CreateAliasRule("opera gx", new string[] { "opera gx", "опера gx", "опера", "оперу", "opera" }, "browser", "Opera"),
            CreateAliasRule("visual studio code", new string[] { "vscode", "vs code", "вскод", "code" }, "harness", "Visual Studio Code"),
            CreateAliasRule("vs code", new string[] { "vscode", "vs code", "вскод" }, "harness", "Visual Studio Code"),
            CreateAliasRule("vscode", new string[] { "vscode", "vs code", "вскод" }, "harness", "Visual Studio Code"),
            CreateAliasRule("claude code", new string[] { "claude code", "клод код" }, "harness", "Claude Code"),
            CreateAliasRule("t3 code", new string[] { "t3 code", "т3 код", "t3" }, "harness", "T3 Code"),
            CreateAliasRule("codex", new string[] { "codex", "кодекс" }, "harness", "Codex"),
            CreateAliasRule("google chrome", new string[] { "chrome", "google chrome", "хром", "гугл хром" }, "browser", "Google Chrome"),
            CreateAliasRule("microsoft edge", new string[] { "edge", "microsoft edge", "эдж" }, "browser", "Edge"),
            CreateAliasRule("mozilla firefox", new string[] { "firefox", "mozilla firefox", "фаерфокс", "лиса" }, "browser", "Firefox"),
            CreateAliasRule("yandex browser", new string[] { "yandex", "яндекс", "яндекс браузер" }, "browser", "Yandex"),
            CreateAliasRule("windows terminal", new string[] { "terminal", "терминал", "wt" }, "app", "Terminal"),
            CreateAliasRule("opera", new string[] { "opera", "опера", "оперу" }, "browser", "Opera"),
            CreateAliasRule("chrome", new string[] { "chrome", "google chrome", "хром", "гугл хром" }, "browser", "Google Chrome"),
            CreateAliasRule("msedge", new string[] { "edge", "microsoft edge", "эдж" }, "browser", "Edge"),
            CreateAliasRule("firefox", new string[] { "firefox", "mozilla firefox", "фаерфокс", "лиса" }, "browser", "Firefox"),
            CreateAliasRule("brave", new string[] { "brave", "брейв" }, "browser", "Brave"),
            CreateAliasRule("vivaldi", new string[] { "vivaldi", "вивальди" }, "browser", "Vivaldi"),
            CreateAliasRule("yandex", new string[] { "yandex", "яндекс", "яндекс браузер" }, "browser", "Yandex"),
            CreateAliasRule("telegram", new string[] { "telegram", "телеграм", "телега", "тг" }, "app", "Telegram"),
            CreateAliasRule("whatsapp", new string[] { "whatsapp", "ватсап", "вотсап" }, "app", "WhatsApp"),
            CreateAliasRule("discord", new string[] { "discord", "дискорд" }, "app", "Discord"),
            CreateAliasRule("spotify", new string[] { "spotify", "спотифай" }, "app", "Spotify"),
            CreateAliasRule("antigravity", new string[] { "antigravity", "антигравити" }, "harness", "Antigravity"),
            CreateAliasRule("claude", new string[] { "claude", "клод" }, "harness", "Claude"),
            CreateAliasRule("cursor", new string[] { "cursor", "курсор" }, "harness", "Cursor"),
            CreateAliasRule("obsidian", new string[] { "obsidian", "обсидиан" }, "app", "Obsidian"),
            CreateAliasRule("notion", new string[] { "notion", "ноушн" }, "app", "Notion"),
            CreateAliasRule("figma", new string[] { "figma", "фигма" }, "app", "Figma"),
            CreateAliasRule("slack", new string[] { "slack", "слак" }, "app", "Slack"),
            CreateAliasRule("steam", new string[] { "steam", "стим" }, "app", "Steam"),
            CreateAliasRule("code", new string[] { "vscode", "vs code", "вскод" }, "harness", "Visual Studio Code")
        };

        private static WellKnownAppAliasRule CreateAliasRule(string matchToken, string[] aliases, string kind, string winHint)
        {
            var r = new WellKnownAppAliasRule();
            r.MatchToken = matchToken;
            r.Aliases = aliases;
            r.Kind = kind;
            r.WindowTitleHint = winHint;
            return r;
        }

        // =========================================================================
        // TEST HOOK & PATH RESOLUTION
        // =========================================================================

        internal static void SetPathsForTest(string kbJsonPathOrNull, string credVaultPathOrNull)
        {
            lock (KbLock)
            {
                lock (VaultLock)
                {
                    _testKbPathOverride = string.IsNullOrWhiteSpace(kbJsonPathOrNull) ? null : kbJsonPathOrNull.Trim();
                    _testCredVaultPathOverride = string.IsNullOrWhiteSpace(credVaultPathOrNull) ? null : credVaultPathOrNull.Trim();
                    InvalidateKbCacheLocked();
                    InvalidateCredCacheLocked();
                }
            }
        }

        private static string GetKbFilePathLocked()
        {
            if (!string.IsNullOrEmpty(_testKbPathOverride))
            {
                return _testKbPathOverride;
            }
            return Path.Combine(GetDefaultDeskDiveDir(), "personal_kb.json");
        }

        private static string GetCredVaultFilePathLocked()
        {
            if (!string.IsNullOrEmpty(_testCredVaultPathOverride))
            {
                return _testCredVaultPathOverride;
            }
            return Path.Combine(GetDefaultDeskDiveDir(), "account_credentials.dpapi");
        }

        private static string GetDefaultDeskDiveDir()
        {
            string appData = string.Empty;
            try
            {
                appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            }
            catch { }
            if (string.IsNullOrEmpty(appData))
            {
                try
                {
                    appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                }
                catch { }
            }
            if (string.IsNullOrEmpty(appData))
            {
                try
                {
                    appData = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                }
                catch { }
            }
            return Path.Combine(appData, "DeskDive");
        }

        private static long GetMonotonicMs()
        {
            long freq = Stopwatch.Frequency;
            if (freq <= 0L) return Environment.TickCount;
            return (Stopwatch.GetTimestamp() * 1000L) / freq;
        }

        private static void InvalidateKbCacheLocked()
        {
            _cachedKbPath = null;
            _cachedKbStatPath = null;
            _cachedKbStatCheckMs = -10000L;
            _cachedKbMtimeTicks = -1L;
            _cachedKbLen = -1L;
            _cachedKbDoc = null;
            _cachedSearchIndex = null;
        }

        private static void InvalidateCredCacheLocked()
        {
            _cachedCredPath = null;
            _cachedCredStatPath = null;
            _cachedCredStatCheckMs = -10000L;
            _cachedCredMtimeTicks = -1L;
            _cachedCredLen = -1L;
            _cachedCredMap = null;
        }

        // =========================================================================
        // CORE LOAD / SAVE / COUNT / WIPE
        // =========================================================================

        public static PersonalKbDocument Load()
        {
            lock (KbLock)
            {
                PersonalKbDocument doc = LoadDocumentInternalLocked();
                return doc.Clone();
            }
        }

        public static bool Save(PersonalKbDocument doc, out string error)
        {
            error = string.Empty;
            if (doc == null)
            {
                error = "null_document";
                return false;
            }

            lock (KbLock)
            {
                return SaveDocumentInternalLocked(doc, out error);
            }
        }

        public static int GetTotalEntryCount()
        {
            lock (KbLock)
            {
                PersonalKbDocument doc = LoadDocumentInternalLocked();
                return doc.Apps.Count + doc.Plugins.Count + doc.Contacts.Count + doc.Accounts.Count + doc.Facts.Count;
            }
        }

        public static bool IsEmpty()
        {
            lock (KbLock)
            {
                PersonalKbDocument doc = LoadDocumentInternalLocked();
                int count = doc.Apps.Count + doc.Plugins.Count + doc.Contacts.Count + doc.Accounts.Count + doc.Facts.Count;
                return count == 0 && IsProfileEmpty(doc.Profile);
            }
        }

        public static bool WipeAll(out string error)
        {
            error = string.Empty;
            lock (KbLock)
            {
                lock (VaultLock)
                {
                    string kbPath = GetKbFilePathLocked();
                    string vaultPath = GetCredVaultFilePathLocked();

                    try
                    {
                        if (!string.IsNullOrEmpty(kbPath) && File.Exists(kbPath))
                        {
                            if (SecurityPolicy.HasReparsePointInHierarchy(kbPath))
                            {
                                error = "kb_reparse_point_blocked";
                                return false;
                            }
                            File.Delete(kbPath);
                        }

                        if (!string.IsNullOrEmpty(vaultPath) && File.Exists(vaultPath))
                        {
                            if (SecurityPolicy.HasReparsePointInHierarchy(vaultPath))
                            {
                                error = "vault_reparse_point_blocked";
                                return false;
                            }
                            File.Delete(vaultPath);
                        }

                        InvalidateKbCacheLocked();
                        InvalidateCredCacheLocked();
                        return true;
                    }
                    catch (Exception ex)
                    {
                        error = SecurityPolicy.ScrubSecretsForLog(ex.Message);
                        InvalidateKbCacheLocked();
                        InvalidateCredCacheLocked();
                        return false;
                    }
                }
            }
        }

        // =========================================================================
        // ACCOUNT & DPAPI VAULT OPERATIONS
        // =========================================================================

        public static void RegisterAllVaultSecretsForScrubbing()
        {
            try
            {
                lock (VaultLock)
                {
                    Dictionary<string, string> creds = LoadCredMapLocked(true);
                    if (creds != null)
                    {
                        foreach (KeyValuePair<string, string> kv in creds)
                        {
                            if (!string.IsNullOrEmpty(kv.Value))
                            {
                                SecurityPolicy.RegisterRuntimeSecret(kv.Value);
                            }
                        }
                    }
                }
            }
            catch { }
        }

        public static bool UpsertAccountWithPassword(KbAccountEntry meta, string plainPasswordOrNull, out string error)
        {
            error = string.Empty;
            if (meta == null)
            {
                error = "null_account";
                return false;
            }

            lock (KbLock)
            {
                lock (VaultLock)
                {
                    string kbPath = GetKbFilePathLocked();
                    string vaultPath = GetCredVaultFilePathLocked();
                    if (!PreValidateStoragePathsLocked(kbPath, vaultPath, out error))
                    {
                        return false;
                    }

                    PersonalKbDocument doc = LoadDocumentInternalLocked(false).Clone();
                    Dictionary<string, string> creds = CloneCredMap(LoadCredMapLocked(false));

                    KbAccountEntry incoming = NormalizeAccount(meta);
                    if (string.IsNullOrWhiteSpace(incoming.Alias) &&
                        string.IsNullOrWhiteSpace(incoming.Login) &&
                        incoming.Services.Count == 0)
                    {
                        error = "empty_account_metadata";
                        return false;
                    }

                    int matchIdx = FindMatchingAccountIndex(doc.Accounts, incoming);
                    if (matchIdx >= 0)
                    {
                        KbAccountEntry existing = doc.Accounts[matchIdx];
                        incoming.Id = existing.Id;
                        if (string.IsNullOrWhiteSpace(incoming.Alias)) incoming.Alias = existing.Alias;
                        if (string.IsNullOrWhiteSpace(incoming.Login)) incoming.Login = existing.Login;
                        incoming.Services = UnionStrings(existing.Services, incoming.Services, 16);
                        if (string.IsNullOrWhiteSpace(incoming.Notes)) incoming.Notes = existing.Notes;
                    }
                    else
                    {
                        if (string.IsNullOrWhiteSpace(incoming.Id))
                        {
                            incoming.Id = GenerateUniqueAccountId(doc.Accounts);
                        }
                        if (string.IsNullOrWhiteSpace(incoming.Alias))
                        {
                            incoming.Alias = incoming.Services.Count > 0 ? incoming.Services[0] : incoming.Login;
                        }
                    }

                    bool hasNewSecret = !string.IsNullOrEmpty(plainPasswordOrNull);
                    bool vaultChanged = false;
                    string keyId = incoming.Id.Trim();

                    if (hasNewSecret)
                    {
                        SecurityPolicy.RegisterRuntimeSecret(plainPasswordOrNull);
                        creds[keyId] = plainPasswordOrNull;
                        incoming.HasPassword = true;
                        vaultChanged = true;
                    }
                    else
                    {
                        string existingSecret;
                        incoming.HasPassword = creds.TryGetValue(keyId, out existingSecret) && !string.IsNullOrEmpty(existingSecret);
                    }

                    // SEC-R6-03: Never persist raw vaulted secrets inside account Notes/Alias on disk in personal_kb.json
                    if (creds != null && creds.Count > 0)
                    {
                        if (!string.IsNullOrEmpty(incoming.Notes))
                        {
                            incoming.Notes = ScrubKnownVaultSecretsFromText(incoming.Notes, creds);
                        }
                        if (!string.IsNullOrEmpty(incoming.Alias))
                        {
                            incoming.Alias = ScrubKnownVaultSecretsFromText(incoming.Alias, creds);
                        }
                    }

                    if (matchIdx >= 0)
                    {
                        doc.Accounts[matchIdx] = incoming;
                    }
                    else
                    {
                        doc.Accounts.Add(incoming);
                    }

                    // Reconcile HasPassword across ALL accounts (prevents desync after corrupt vault quarantine)
                    ReconcileAccountHasPasswordFlags(doc.Accounts, creds);

                    bool prevVaultExisted = false;
                    byte[] prevVaultBytes = null;
                    if (vaultChanged)
                    {
                        SnapshotVaultBytesLocked(vaultPath, out prevVaultExisted, out prevVaultBytes);
                        string vaultErr;
                        if (!SaveCredMapLocked(creds, out vaultErr))
                        {
                            error = string.IsNullOrEmpty(vaultErr) ? "vault_save_failed" : vaultErr;
                            return false;
                        }
                    }

                    string kbErr;
                    if (!SaveDocumentInternalLocked(doc, out kbErr))
                    {
                        if (vaultChanged)
                        {
                            RollbackVaultBytesLocked(vaultPath, prevVaultExisted, prevVaultBytes);
                        }
                        error = string.IsNullOrEmpty(kbErr) ? "kb_save_failed" : kbErr;
                        return false;
                    }

                    meta.Id = incoming.Id;
                    meta.HasPassword = incoming.HasPassword;
                    return true;
                }
            }
        }

        public static bool DeleteAccount(string accountId, out string error)
        {
            error = string.Empty;
            if (string.IsNullOrWhiteSpace(accountId))
            {
                error = "empty_account_id";
                return false;
            }

            string targetId = accountId.Trim();
            lock (KbLock)
            {
                lock (VaultLock)
                {
                    PersonalKbDocument doc = LoadDocumentInternalLocked().Clone();
                    Dictionary<string, string> creds = CloneCredMap(LoadCredMapLocked());

                    bool removedFromKb = false;
                    string matchedId = targetId;
                    for (int i = doc.Accounts.Count - 1; i >= 0; i--)
                    {
                        KbAccountEntry a = doc.Accounts[i];
                        if (a != null && string.Equals(a.Id, targetId, StringComparison.OrdinalIgnoreCase))
                        {
                            matchedId = a.Id;
                            doc.Accounts.RemoveAt(i);
                            removedFromKb = true;
                        }
                    }

                    bool removedFromVault = creds.Remove(matchedId);
                    if (!removedFromVault && !string.Equals(matchedId, targetId, StringComparison.OrdinalIgnoreCase))
                    {
                        removedFromVault = creds.Remove(targetId);
                    }

                    if (!removedFromKb && !removedFromVault)
                    {
                        error = "account_not_found";
                        return false;
                    }

                    if (removedFromVault)
                    {
                        string vaultErr;
                        if (!SaveCredMapLocked(creds, out vaultErr))
                        {
                            error = string.IsNullOrEmpty(vaultErr) ? "vault_save_failed" : vaultErr;
                            return false;
                        }
                    }

                    if (removedFromKb)
                    {
                        string kbErr;
                        if (!SaveDocumentInternalLocked(doc, out kbErr))
                        {
                            error = string.IsNullOrEmpty(kbErr) ? "kb_save_failed" : kbErr;
                            return false;
                        }
                    }

                    return true;
                }
            }
        }

        public static bool TryGetCredentialForLocalFill(
            string accountIdOrAlias,
            out string resolvedAccountId,
            out string resolvedAlias,
            out string login,
            out string plainPassword,
            out string error)
        {
            resolvedAccountId = string.Empty;
            resolvedAlias = string.Empty;
            login = string.Empty;
            plainPassword = string.Empty;
            error = string.Empty;

            if (string.IsNullOrWhiteSpace(accountIdOrAlias))
            {
                error = "empty_account_query";
                return false;
            }

            string rawQuery = accountIdOrAlias.Trim();
            string normQuery = NormalizeLookupKey(rawQuery);

            lock (KbLock)
            {
                lock (VaultLock)
                {
                    PersonalKbDocument doc = LoadDocumentInternalLocked();
                    if (doc.Accounts == null || doc.Accounts.Count == 0)
                    {
                        error = "no_accounts_configured";
                        return false;
                    }

                    KbAccountEntry matched = ResolveAccountEntry(doc.Accounts, rawQuery, normQuery);
                    if (matched == null)
                    {
                        error = "account_not_found";
                        return false;
                    }

                    Dictionary<string, string> creds = LoadCredMapLocked();
                    string secret = string.Empty;
                    if (!string.IsNullOrEmpty(matched.Id))
                    {
                        string found;
                        if (creds.TryGetValue(matched.Id, out found) && found != null)
                        {
                            secret = found;
                        }
                    }

                    if (string.IsNullOrEmpty(matched.Login) && string.IsNullOrEmpty(secret))
                    {
                        error = "credential_empty";
                        return false;
                    }

                    resolvedAccountId = matched.Id ?? string.Empty;
                    resolvedAlias = matched.Alias ?? string.Empty;
                    login = matched.Login ?? string.Empty;
                    plainPassword = secret;
                    return true;
                }
            }
        }

        public static bool DeleteEntryById(string category, string id, out string error)
        {
            error = string.Empty;
            if (string.IsNullOrWhiteSpace(id))
            {
                error = "empty_id";
                return false;
            }

            string cat = (category ?? string.Empty).Trim().ToLowerInvariant();
            string targetId = id.Trim();

            if (cat == "account" || cat == "accounts")
            {
                return DeleteAccount(targetId, out error);
            }

            lock (KbLock)
            {
                PersonalKbDocument doc = LoadDocumentInternalLocked().Clone();
                bool removed = false;

                if (cat == "app" || cat == "apps" || cat.Length == 0 || cat == "all")
                {
                    for (int i = doc.Apps.Count - 1; i >= 0; i--)
                    {
                        if (doc.Apps[i] != null && string.Equals(doc.Apps[i].Id, targetId, StringComparison.OrdinalIgnoreCase))
                        {
                            doc.Apps.RemoveAt(i);
                            removed = true;
                        }
                    }
                }

                if (!removed && (cat == "plugin" || cat == "plugins" || cat == "script" || cat.Length == 0 || cat == "all"))
                {
                    for (int i = doc.Plugins.Count - 1; i >= 0; i--)
                    {
                        if (doc.Plugins[i] != null && string.Equals(doc.Plugins[i].Id, targetId, StringComparison.OrdinalIgnoreCase))
                        {
                            doc.Plugins.RemoveAt(i);
                            removed = true;
                        }
                    }
                }

                if (!removed && (cat == "contact" || cat == "contacts" || cat.Length == 0 || cat == "all"))
                {
                    for (int i = doc.Contacts.Count - 1; i >= 0; i--)
                    {
                        if (doc.Contacts[i] != null && string.Equals(doc.Contacts[i].Id, targetId, StringComparison.OrdinalIgnoreCase))
                        {
                            doc.Contacts.RemoveAt(i);
                            removed = true;
                        }
                    }
                }

                if (!removed && (cat == "fact" || cat == "facts" || cat.Length == 0 || cat == "all"))
                {
                    for (int i = doc.Facts.Count - 1; i >= 0; i--)
                    {
                        if (doc.Facts[i] != null && string.Equals(doc.Facts[i].Id, targetId, StringComparison.OrdinalIgnoreCase))
                        {
                            doc.Facts.RemoveAt(i);
                            removed = true;
                        }
                    }
                }

                if (!removed && (cat.Length == 0 || cat == "all"))
                {
                    bool isAccount = false;
                    for (int i = 0; i < doc.Accounts.Count; i++)
                    {
                        if (doc.Accounts[i] != null && string.Equals(doc.Accounts[i].Id, targetId, StringComparison.OrdinalIgnoreCase))
                        {
                            isAccount = true;
                            break;
                        }
                    }
                    if (isAccount)
                    {
                        // Release KbLock before calling DeleteAccount? No, Monitor is re-entrant on same thread,
                        // and KbLock -> VaultLock respects lock ordering!
                        return DeleteAccount(targetId, out error);
                    }
                }

                if (!removed)
                {
                    error = "entry_not_found";
                    return false;
                }

                return SaveDocumentInternalLocked(doc, out error);
            }
        }

        // =========================================================================
        // EXPORT / IMPORT (ZERO SECRETS)
        // =========================================================================

        public static string ExportSafeJsonWithoutPasswords()
        {
            lock (KbLock)
            {
                lock (VaultLock)
                {
                    PersonalKbDocument doc = LoadDocumentInternalLocked().Clone();
                    if (doc.Accounts != null)
                    {
                        for (int i = 0; i < doc.Accounts.Count; i++)
                        {
                            if (doc.Accounts[i] != null)
                            {
                                doc.Accounts[i].HasPassword = false;
                            }
                        }
                    }

                    string json = SerializeDocumentToJson(doc);
                    Dictionary<string, string> creds = LoadCredMapLocked();
                    json = ScrubKnownVaultSecretsFromText(json, creds);
                    return json;
                }
            }
        }

        public static bool ImportSafeJson(string json, bool merge, out string error)
        {
            error = string.Empty;
            if (string.IsNullOrWhiteSpace(json))
            {
                error = "empty_json";
                return false;
            }
            if (json.Length > MaxJsonLength)
            {
                error = "json_too_large";
                return false;
            }

            PersonalKbDocument incoming = DeserializeDocumentFromJson(json);
            if (incoming == null)
            {
                error = "invalid_json";
                return false;
            }

            lock (KbLock)
            {
                lock (VaultLock)
                {
                    Dictionary<string, string> creds = LoadCredMapLocked();
                    PersonalKbDocument target;

                    if (merge)
                    {
                        target = LoadDocumentInternalLocked().Clone();
                        int unused1;
                        int unused2;
                        int unused3;
                        int unused4;
                        int unused5;
                        MergeDocumentInto(target, incoming, false, out unused1, out unused2, out unused3, out unused4, out unused5);
                    }
                    else
                    {
                        target = NormalizeDocument(incoming);
                    }

                    // Ensure HasPassword strictly reflects local DPAPI vault reality, NEVER imported flags
                    for (int i = 0; i < target.Accounts.Count; i++)
                    {
                        KbAccountEntry acc = target.Accounts[i];
                        if (acc == null) continue;
                        string sec;
                        acc.HasPassword = !string.IsNullOrEmpty(acc.Id) &&
                            creds.TryGetValue(acc.Id, out sec) &&
                            !string.IsNullOrEmpty(sec);
                    }

                    return SaveDocumentInternalLocked(target, out error);
                }
            }
        }

        // =========================================================================
        // TIER-0 QUICK VOICE MEMORY ("Запомни: ...")
        // =========================================================================

        public static bool SaveQuickFact(string rawFactText, out string summaryRu, out string error)
        {
            summaryRu = string.Empty;
            error = string.Empty;

            if (string.IsNullOrWhiteSpace(rawFactText))
            {
                error = "empty_fact";
                return false;
            }

            string trimmed = rawFactText.Trim();
            if (trimmed.Length > 600)
            {
                trimmed = trimmed.Substring(0, 600).Trim();
            }

            // Security gate: if user dictated one or more passwords inside "Запомни: ...", intercept locally into DPAPI!
            Dictionary<string, string> extractedSecrets;
            string sanitized = PreInterceptPasswordsLocally(trimmed, out extractedSecrets);
            try
            {
                if (extractedSecrets.Count > 0)
                {
                    var orderedRefs = FindOrderedVaultRefsInText(sanitized, extractedSecrets);
                    if (orderedRefs.Count == 0)
                    {
                        foreach (KeyValuePair<string, string> kv in extractedSecrets)
                        {
                            if (!string.IsNullOrEmpty(kv.Value))
                            {
                                orderedRefs.Add(new KeyValuePair<string, string>(kv.Key, kv.Value));
                            }
                        }
                    }

                    var savedLabels = new List<string>(orderedRefs.Count);
                    if (orderedRefs.Count == 1)
                    {
                        KbAccountEntry acc = BuildHeuristicAccountFromText(sanitized);
                        string upsertErr;
                        if (!UpsertAccountWithPassword(acc, orderedRefs[0].Value, out upsertErr))
                        {
                            error = upsertErr;
                            return false;
                        }
                        string label = !string.IsNullOrWhiteSpace(acc.Alias) ? acc.Alias : acc.Login;
                        savedLabels.Add(TruncateInline(label, 48));
                    }
                    else
                    {
                        List<string> clauses = SegmentMultiSecretClauses(sanitized, orderedRefs);
                        for (int i = 0; i < orderedRefs.Count; i++)
                        {
                            string clause = i < clauses.Count ? clauses[i] : sanitized;
                            KbAccountEntry acc = BuildHeuristicAccountFromText(clause);
                            string upsertErr;
                            if (!UpsertAccountWithPassword(acc, orderedRefs[i].Value, out upsertErr))
                            {
                                error = upsertErr;
                                return false;
                            }
                            string label = !string.IsNullOrWhiteSpace(acc.Alias) ? acc.Alias : acc.Login;
                            savedLabels.Add(TruncateInline(label, 36));
                        }
                    }

                    if (savedLabels.Count == 1)
                    {
                        summaryRu = "Аккаунт «" + savedLabels[0] + "» сохранён в локальный сейф.";
                    }
                    else
                    {
                        summaryRu = "Сохранено аккаунтов: " + savedLabels.Count.ToString(CultureInfo.InvariantCulture) +
                            " (" + string.Join(", ", savedLabels.ToArray()) + ", пароли в локальном сейфе).";
                    }
                    return true;
                }

                // Heuristic 1: Contact detection
                KbContactEntry contact = TryParseHeuristicContact(sanitized);
                if (contact != null)
                {
                    lock (KbLock)
                    {
                        PersonalKbDocument doc = LoadDocumentInternalLocked(false).Clone();
                        MergeSingleContact(doc.Contacts, contact, false);
                        if (!SaveDocumentInternalLocked(doc, out error))
                        {
                            return false;
                        }
                    }
                    string targetDesc = !string.IsNullOrEmpty(contact.Messenger)
                        ? "«" + TruncateInline(contact.Name, 44) + "» (" + contact.Messenger + ")"
                        : "«" + TruncateInline(contact.Name, 56) + "»";
                    summaryRu = "Контакт " + targetDesc + " добавлен в базу.";
                    return true;
                }

                // Heuristic 2: App / clone / URL detection
                KbAppEntry app = TryParseHeuristicApp(sanitized);
                if (app != null)
                {
                    lock (KbLock)
                    {
                        PersonalKbDocument doc = LoadDocumentInternalLocked(false).Clone();
                        MergeSingleApp(doc.Apps, app, false);
                        if (!SaveDocumentInternalLocked(doc, out error))
                        {
                            return false;
                        }
                    }
                    summaryRu = "Приложение «" + TruncateInline(app.Name, 64) + "» добавлено в базу.";
                    return true;
                }

                // Heuristic 3: General / preference / workflow / project fact
                KbFactEntry fact = BuildHeuristicFact(sanitized);
                lock (KbLock)
                {
                    PersonalKbDocument doc = LoadDocumentInternalLocked(false).Clone();
                    MergeSingleFact(doc.Facts, fact);
                    if (!SaveDocumentInternalLocked(doc, out error))
                    {
                        return false;
                    }
                }
                summaryRu = TruncateInline(fact.Value, 90);
                return true;
            }
            finally
            {
                ClearSecretDictionary(extractedSecrets);
            }
        }

        // =========================================================================
        // < 2ms APP / CLONE ALIAS LOOKUP
        // =========================================================================

        public static bool TryResolveAppOrCloneAlias(string aliasQuery, out KbAppResolution resolution)
        {
            resolution = null;
            if (string.IsNullOrWhiteSpace(aliasQuery))
            {
                return false;
            }

            string normQuery = NormalizeLookupKey(aliasQuery);
            if (normQuery.Length == 0)
            {
                return false;
            }
            string inflectedQuery = NormalizeAliasWithInflections(normQuery);
            string synonymQuery = ApplyRuEnAppSynonyms(inflectedQuery);

            KbSearchIndex index;
            lock (KbLock)
            {
                LoadDocumentInternalLocked(true);
                index = _cachedSearchIndex;
            }

            if (index == null || index.AliasCandidates == null || index.AliasCandidates.Count == 0)
            {
                return false;
            }

            KbAppResolution found;
            if (index.ExactAliasMap.TryGetValue(normQuery, out found) && !IsCompanionAppHijack(found.Name, normQuery))
            {
                resolution = CloneResolution(found);
                return true;
            }

            if (inflectedQuery.Length > 0 && index.InflectedAliasMap.TryGetValue(inflectedQuery, out found) && !IsCompanionAppHijack(found.Name, inflectedQuery))
            {
                resolution = CloneResolution(found);
                return true;
            }

            if (synonymQuery.Length > 0 && index.InflectedAliasMap.TryGetValue(synonymQuery, out found) && !IsCompanionAppHijack(found.Name, synonymQuery))
            {
                resolution = CloneResolution(found);
                return true;
            }

            // Token-level high-precision fallback (respecting clone numbers & blocking companion hijacks!)
            List<string> qTokens = ExtractNormalizedTokens(synonymQuery, false);
            if (qTokens.Count == 0)
            {
                return false;
            }
            string queryNumber = ExtractTrailingNumberToken(qTokens);

            KbAppResolution best = null;
            double bestScore = 0.0;

            for (int i = 0; i < index.AliasCandidates.Count; i++)
            {
                AliasCandidate cand = index.AliasCandidates[i];
                if (IsCompanionAppHijack(cand.Resolution.Name, synonymQuery))
                {
                    continue;
                }

                bool candIsCloneOrNumbered = string.Equals(cand.Resolution.Kind, "clone", StringComparison.OrdinalIgnoreCase) ||
                                             !string.IsNullOrEmpty(cand.TrailingNumber);

                if (!string.IsNullOrEmpty(queryNumber))
                {
                    if (!string.Equals(queryNumber, cand.TrailingNumber, StringComparison.Ordinal))
                    {
                        continue;
                    }
                }
                else if (!string.IsNullOrEmpty(cand.TrailingNumber))
                {
                    // Do not match a numbered clone when user asked for unnumbered base app
                    continue;
                }

                int matchedTokens = 0;
                int nonModifierQueryTokens = 0;
                int matchedNonModifier = 0;
                for (int t = 0; t < qTokens.Count; t++)
                {
                    string qt = qTokens[t];
                    bool isCloneMod = CloneModifierTokens.Contains(qt);
                    if (!isCloneMod) nonModifierQueryTokens++;

                    if (cand.TokenSet.Contains(qt) || HasStemMatchInSet(cand.TokenSet, qt))
                    {
                        matchedTokens++;
                        if (!isCloneMod) matchedNonModifier++;
                    }
                    else if (isCloneMod && candIsCloneOrNumbered)
                    {
                        // Allow optional "клон"/"clone" modifier when targeting a numbered/clone app
                        matchedTokens++;
                    }
                }

                if (matchedTokens != qTokens.Count || nonModifierQueryTokens == 0 || matchedNonModifier != nonModifierQueryTokens)
                {
                    continue;
                }

                double coverage = (double)matchedNonModifier / (double)Math.Max(1, cand.TokenSet.Count);
                if (nonModifierQueryTokens == 1 && string.IsNullOrEmpty(queryNumber) && coverage < 0.75)
                {
                    // Single-token base-app query must NOT hijack multi-word companion/other apps
                    continue;
                }

                double score = 1.0 + coverage - (cand.IsPlugin ? 0.15 : 0.0);
                if (score > bestScore)
                {
                    bestScore = score;
                    best = cand.Resolution;
                }
            }

            if (best != null && bestScore >= 1.35)
            {
                resolution = CloneResolution(best);
                return true;
            }

            return false;
        }

        // =========================================================================
        // < 2ms SELECTIVE TOP-K BM25 CONTEXT BLOCK BUILDER
        // =========================================================================

        public static string BuildRelevantContextBlock(
            string utterance,
            string activeWindowTitle,
            string nonce,
            int maxChars)
        {
            int effectiveMax = maxChars > 0 ? maxChars : DefaultContextMaxChars;
            if (effectiveMax < 160) effectiveMax = 160;

            PersonalKbDocument doc;
            KbSearchIndex index;
            lock (KbLock)
            {
                doc = LoadDocumentInternalLocked(true);
                index = _cachedSearchIndex;
            }

            int totalItems = doc.Apps.Count + doc.Plugins.Count + doc.Contacts.Count + doc.Accounts.Count + doc.Facts.Count;
            bool profileEmpty = IsProfileEmpty(doc.Profile);
            if (totalItems == 0 && profileEmpty)
            {
                return string.Empty;
            }

            string safeNonce = SanitizeNonceForBudget(nonce);
            // Wrapper format from SecurityPolicy.WrapUntrustedData("PERSONAL_KB", body, nonce, maxLen):
            // "[[BEGIN_UNTRUSTED_DATA nonce=<n> source=PERSONAL_KB]]\n<body>\n[[END_UNTRUSTED_DATA nonce=<n>]]"
            int wrapperOverhead = 68 + (safeNonce.Length * 2) + "PERSONAL_KB".Length;
            int bodyBudget = effectiveMax - wrapperOverhead;
            if (bodyBudget < 48)
            {
                bodyBudget = 48;
            }

            StringBuilder body = new StringBuilder(Math.Min(bodyBudget + 32, 1600));

            if (!profileEmpty)
            {
                string profLine = BuildCompactProfileLine(doc.Profile, Math.Min(200, bodyBudget / 3));
                if (profLine.Length > 0)
                {
                    body.Append(profLine);
                }
            }

            if (index != null && index.Docs != null && index.Docs.Count > 0)
            {
                string normUtt = NormalizeLookupKey(utterance);
                string normWin = NormalizeLookupKey(activeWindowTitle);

                List<string> uttTokens = ExpandQueryTokensWithRuEnSynonyms(ExtractNormalizedTokens(normUtt, true));
                List<string> winTokens = ExpandQueryTokensWithRuEnSynonyms(ExtractNormalizedTokens(normWin, true));

                bool boostAccounts = ContainsAnyCue(normUtt, AccountIntentCues) || ContainsAnyCue(normWin, AccountIntentCues);
                bool boostContacts = ContainsAnyCue(normUtt, ContactIntentCues);
                bool boostPlugins = ContainsAnyCue(normUtt, PluginIntentCues);
                bool boostApps = ContainsAnyCue(normUtt, AppIntentCues);

                var scored = new List<ScoredDoc>(index.Docs.Count);
                int totalDocs = index.Docs.Count;
                double avgDl = index.AvgDocLen > 0.0 ? index.AvgDocLen : 8.0;
                const double k1 = 1.2;
                const double b = 0.75;

                for (int i = 0; i < index.Docs.Count; i++)
                {
                    IndexedKbDoc item = index.Docs[i];
                    double score = 0.0;

                    // BM25 over utterance tokens (exact + Russian stem + prefix)
                    for (int t = 0; t < uttTokens.Count; t++)
                    {
                        score += ScoreTokenAgainstDoc(uttTokens[t], item, index.DocFreq, index.StemDocFreq, totalDocs, avgDl, k1, b, 1.0);
                    }

                    // Active window title context boost
                    for (int t = 0; t < winTokens.Count; t++)
                    {
                        score += ScoreTokenAgainstDoc(winTokens[t], item, index.DocFreq, index.StemDocFreq, totalDocs, avgDl, k1, b, 0.55);
                    }

                    // Direct normalized phrase/alias hit in utterance or active window
                    if (normUtt.Length >= 2)
                    {
                        if (item.PrimaryNorm.Length >= 2 && ContainsWholeOrPrefixPhrase(normUtt, item.PrimaryNorm))
                        {
                            score += 4.0;
                        }
                        else
                        {
                            for (int a = 0; a < item.NormAliases.Count; a++)
                            {
                                string al = item.NormAliases[a];
                                if (al.Length >= 2 && ContainsWholeOrPrefixPhrase(normUtt, al))
                                {
                                    score += 3.5;
                                    break;
                                }
                            }
                        }
                    }

                    if (normWin.Length >= 2 && item.PrimaryNorm.Length >= 3 &&
                        normWin.IndexOf(item.PrimaryNorm, StringComparison.Ordinal) >= 0)
                    {
                        score += 1.6;
                    }

                    // Intent-aware category boosts (strongly prioritize lexically matched items over generic fallback)
                    if (boostAccounts && item.Category == "account")
                    {
                        score += (score > 0.0 ? 2.4 : 1.0);
                    }
                    else if (boostContacts && item.Category == "contact")
                    {
                        score += (score > 0.0 ? 2.0 : 0.25);
                    }
                    else if (boostPlugins && item.Category == "plugin")
                    {
                        score += (score > 0.0 ? 1.8 : 0.25);
                    }
                    else if (boostApps && item.Category == "app")
                    {
                        score += (score > 0.0 ? 1.5 : 0.20);
                    }
                    else if (item.Category == "fact" && score > 0.0)
                    {
                        score += 0.35;
                    }

                    if (score > 0.05)
                    {
                        var sd = new ScoredDoc();
                        sd.Doc = item;
                        sd.Score = score;
                        scored.Add(sd);
                    }
                }

                // Always include top preference facts softly if utterance had zero direct hits and we have budget
                if (scored.Count == 0 && doc.Facts.Count > 0)
                {
                    for (int i = 0; i < index.Docs.Count; i++)
                    {
                        IndexedKbDoc item = index.Docs[i];
                        if (item.Category == "fact")
                        {
                            var sd = new ScoredDoc();
                            sd.Doc = item;
                            sd.Score = 0.2;
                            scored.Add(sd);
                        }
                    }
                }

                scored.Sort(delegate(ScoredDoc x, ScoredDoc y)
                {
                    int cmp = y.Score.CompareTo(x.Score);
                    if (cmp != 0) return cmp;
                    return x.Doc.SourceIndex.CompareTo(y.Doc.SourceIndex);
                });

                int countApp = 0;
                int countPlugin = 0;
                int countContact = 0;
                int countAccount = 0;
                int countFact = 0;
                bool addedAccountHint = false;

                for (int i = 0; i < scored.Count; i++)
                {
                    IndexedKbDoc d = scored[i].Doc;
                    if (d.Category == "app")
                    {
                        if (countApp >= 4) continue;
                        countApp++;
                    }
                    else if (d.Category == "plugin")
                    {
                        if (countPlugin >= 3) continue;
                        countPlugin++;
                    }
                    else if (d.Category == "contact")
                    {
                        if (countContact >= 3) continue;
                        countContact++;
                    }
                    else if (d.Category == "account")
                    {
                        if (countAccount >= 3) continue;
                        countAccount++;
                    }
                    else if (d.Category == "fact")
                    {
                        if (countFact >= 4) continue;
                        countFact++;
                    }

                    if (d.Category == "account" && !addedAccountHint)
                    {
                        const string accRule = "Accounts (use fill_vault_credential, NEVER guess passwords):";
                        if (CanAppendLine(body, accRule, bodyBudget))
                        {
                            AppendLineCompact(body, accRule);
                            addedAccountHint = true;
                        }
                    }

                    if (!CanAppendLine(body, d.RenderLine, bodyBudget))
                    {
                        int rem = bodyBudget - body.Length - (body.Length > 0 ? 1 : 0);
                        if (rem >= 32)
                        {
                            AppendLineCompact(body, TruncateInline(d.RenderLine, rem));
                        }
                        break;
                    }

                    AppendLineCompact(body, d.RenderLine);
                }
            }

            if (body.Length == 0)
            {
                return string.Empty;
            }

            // Defense-in-depth (R5): eagerly hydrate DPAPI vault on cold start (stat-cached) so stored secrets are ALWAYS scrubbed
            string rawBody = body.ToString();
            lock (VaultLock)
            {
                Dictionary<string, string> creds = LoadCredMapLocked(true);
                if (creds != null && creds.Count > 0)
                {
                    rawBody = ScrubKnownVaultSecretsFromText(rawBody, creds);
                }
            }

            string wrapped = SecurityPolicy.WrapUntrustedData("PERSONAL_KB", rawBody, safeNonce, bodyBudget);
            if (wrapped.Length > effectiveMax)
            {
                // Re-wrap with tighter inner budget so total length NEVER exceeds maxChars while keeping end nonce intact
                int overflow = wrapped.Length - effectiveMax;
                int tighterBudget = Math.Max(16, bodyBudget - overflow - 4);
                wrapped = SecurityPolicy.WrapUntrustedData("PERSONAL_KB", rawBody, safeNonce, tighterBudget);
            }
            return wrapped;
        }

        // =========================================================================
        // LOCAL PRE-EXTRACTION PASSWORD INTERCEPTOR (CRITICAL SECURITY GATE)
        // =========================================================================

        public static string PreInterceptPasswordsLocally(
            string rawPrompt,
            out Dictionary<string, string> extractedSecretRefs)
        {
            bool ignoredTimeout;
            return PreInterceptPasswordsLocallyStrict(rawPrompt, out extractedSecretRefs, out ignoredTimeout);
        }

        internal static string PreInterceptPasswordsLocallyStrict(
            string rawPrompt,
            out Dictionary<string, string> extractedSecretRefs,
            out bool hadTimeout)
        {
            hadTimeout = false;
            var refsDict = new Dictionary<string, string>(StringComparer.Ordinal);
            extractedSecretRefs = refsDict;
            if (string.IsNullOrEmpty(rawPrompt))
            {
                return string.Empty;
            }

            var secretToRef = new Dictionary<string, string>(StringComparer.Ordinal);
            int nextIndex = 1;

            Func<string, string> registerSecret = delegate(string secret)
            {
                string existingRef;
                if (secretToRef.TryGetValue(secret, out existingRef))
                {
                    return existingRef;
                }
                string token = VaultSecretRefPrefix + nextIndex.ToString(CultureInfo.InvariantCulture) + VaultSecretRefSuffix;
                nextIndex++;
                secretToRef[secret] = token;
                refsDict[token] = secret;
                SecurityPolicy.RegisterRuntimeSecret(secret);
                return token;
            };

            string working = rawPrompt;

            // 1. Quoted passwords after RU/EN keywords + optional prep target + optional filler
            try
            {
                working = QuotedPasswordRegex.Replace(working, delegate(Match m)
                {
                    string prefix = m.Groups[1].Value;
                    string secret = m.Groups[2].Success ? m.Groups[2].Value :
                                    (m.Groups[3].Success ? m.Groups[3].Value : m.Groups[4].Value);
                    if (string.IsNullOrWhiteSpace(secret) || IsAlreadyVaultRef(secret))
                    {
                        return m.Value;
                    }
                    string trimmedSecret = secret.Trim();
                    if (trimmedSecret.Length < 2 || NonSecretStopWords.Contains(trimmedSecret))
                    {
                        return m.Value;
                    }
                    string refToken = registerSecret(trimmedSecret);
                    return prefix + refToken;
                });
            }
            catch (RegexMatchTimeoutException)
            {
                hadTimeout = true;
                try { TrayLogger.Log("PERSONAL_KB_PRE_INTERCEPT_TIMEOUT pass=quoted"); } catch { }
            }

            // 2a. Unquoted passwords with explicit separator (: = - – —)
            try
            {
                working = UnquotedPasswordExplicitDelimRegex.Replace(working, delegate(Match m)
                {
                    string prefix = m.Groups[1].Value;
                    string rawToken = m.Groups[2].Value;
                    if (string.IsNullOrEmpty(rawToken) || IsAlreadyVaultRef(rawToken))
                    {
                        return m.Value;
                    }

                    string leadingWrap;
                    string core;
                    string trailing;
                    SplitProsePunctuationAndOuterParens(rawToken, m.Index + m.Length, working, out leadingWrap, out core, out trailing);
                    if (core.Length < 3 || IsAlreadyVaultRef(core) || LooksLikeUrlOrPathOrEmail(core))
                    {
                        return m.Value;
                    }
                    if (NonSecretStopWords.Contains(core) && !HasDigitOrSymbol(core))
                    {
                        return m.Value;
                    }

                    string refToken = registerSecret(core);
                    return prefix + leadingWrap + refToken + trailing;
                });
            }
            catch (RegexMatchTimeoutException)
            {
                hadTimeout = true;
                try { TrayLogger.Log("PERSONAL_KB_PRE_INTERCEPT_TIMEOUT pass=explicit_delim"); } catch { }
            }

            // 2b. Unquoted passwords immediately following keyword + optional filler + whitespace ("пасс 12345678", "пароль в скобках (Pass#123)")
            try
            {
                working = UnquotedPasswordDirectRegex.Replace(working, delegate(Match m)
                {
                    string prefix = m.Groups[1].Value;
                    string rawToken = m.Groups[2].Value;
                    if (string.IsNullOrEmpty(rawToken) || IsAlreadyVaultRef(rawToken))
                    {
                        return m.Value;
                    }

                    string leadingWrap;
                    string core;
                    string trailing;
                    SplitProsePunctuationAndOuterParens(rawToken, m.Index + m.Length, working, out leadingWrap, out core, out trailing);
                    if (core.Length < 3 || IsAlreadyVaultRef(core) || LooksLikeUrlOrPathOrEmail(core))
                    {
                        return m.Value;
                    }
                    string coreNoColon = core.TrimEnd(':');
                    if (NonSecretStopWords.Contains(core) || NonSecretStopWords.Contains(coreNoColon))
                    {
                        return m.Value;
                    }
                    // If Pass 1 / Pass 2a already placed [VAULT_SECRET_REF_N] immediately after this colon-terminated filler/label, do NOT re-capture it
                    if (core.EndsWith(":", StringComparison.Ordinal))
                    {
                        int nextIdx = m.Index + m.Length;
                        while (nextIdx < working.Length && char.IsWhiteSpace(working[nextIdx])) nextIdx++;
                        if (nextIdx < working.Length &&
                            string.Compare(working, nextIdx, VaultSecretRefPrefix, 0, VaultSecretRefPrefix.Length, StringComparison.Ordinal) == 0)
                        {
                            return m.Value;
                        }
                    }

                    bool negCtx = IsPrecededByNegativePasswordVerb(working, m.Index);
                    if (negCtx && !HasDigitOrSymbol(core) && !HasMixedAsciiCase(core))
                    {
                        return m.Value;
                    }
                    if (BenignTargetOrVerbWords.Contains(core) && !HasDigitOrSymbol(core) && !HasMixedAsciiCase(core))
                    {
                        return m.Value;
                    }

                    string refToken = registerSecret(core);
                    return prefix + leadingWrap + refToken + trailing;
                });
            }
            catch (RegexMatchTimeoutException)
            {
                hadTimeout = true;
                try { TrayLogger.Log("PERSONAL_KB_PRE_INTERCEPT_TIMEOUT pass=direct"); } catch { }
            }

            // 2c (SEC-R4-01). O(N) prefix-match cursor loop bounding each local clause at punctuation, sentence break, OR next password keyword.
            // Handles multi-sentence & mixed-delimiter single-line dictation without EVER swallowing 2nd+ password clauses!
            try
            {
                int searchPos = 0;
                int loopGuard = 0;
                while (searchPos < working.Length && loopGuard < 256)
                {
                    loopGuard++;
                    Match m = UnquotedPasswordPrepPrefixRegex.Match(working, searchPos);
                    if (!m.Success)
                    {
                        break;
                    }

                    int clauseStart = m.Index + m.Length;
                    int maxLen = Math.Min(160, working.Length - clauseStart);
                    if (maxLen < 3)
                    {
                        searchPos = clauseStart;
                        continue;
                    }

                    int clauseEnd = FindLocalPrepClauseEnd(working, clauseStart, clauseStart + maxLen);
                    if (clauseEnd - clauseStart < 3)
                    {
                        searchPos = clauseStart;
                        continue;
                    }

                    string clause = working.Substring(clauseStart, clauseEnd - clauseStart);
                    bool negCtx = IsPrecededByNegativePasswordVerb(working, m.Index);
                    int replacedEndInClause;
                    string replacedClause = TryInterceptPrepClauseSecret(clause, clauseStart, working, negCtx, registerSecret, out replacedEndInClause);
                    if (replacedClause == null)
                    {
                        // Advance ONLY past this prefix so subsequent password clauses on the same line are still scanned!
                        searchPos = clauseStart;
                        continue;
                    }

                    working = working.Substring(0, clauseStart) + replacedClause + working.Substring(clauseEnd);
                    int advance = replacedEndInClause > 0 ? replacedEndInClause : replacedClause.Length;
                    searchPos = Math.Min(working.Length, clauseStart + advance);
                }
            }
            catch (RegexMatchTimeoutException)
            {
                hadTimeout = true;
                try { TrayLogger.Log("PERSONAL_KB_PRE_INTERCEPT_TIMEOUT pass=prep_clause"); } catch { }
            }

            // 3. Email + (/ | :) + password token
            try
            {
                working = EmailDelimPasswordRegex.Replace(working, delegate(Match m)
                {
                    string email = m.Groups[1].Value;
                    string sep = m.Groups[2].Value;
                    string rawToken = m.Groups[3].Value;
                    if (string.IsNullOrEmpty(rawToken) || IsAlreadyVaultRef(rawToken))
                    {
                        return m.Value;
                    }

                    string leadingWrap;
                    string core;
                    string trailing;
                    SplitProsePunctuationAndOuterParens(rawToken, m.Index + m.Length, working, out leadingWrap, out core, out trailing);
                    if (core.Length < 4 || IsAlreadyVaultRef(core))
                    {
                        return m.Value;
                    }

                    if (LooksLikeUrlOrPathOrEmail(core))
                    {
                        return m.Value;
                    }

                    if (NonSecretStopWords.Contains(core) && !HasDigitOrSymbol(core))
                    {
                        return m.Value;
                    }

                    bool isSpacedColon = sep.IndexOf(':') >= 0 && sep.Length > 1;
                    if (!HasDigitOrSymbol(core) && !HasMixedAsciiCase(core))
                    {
                        if (isSpacedColon || PlainServiceWords.Contains(core) || IsAllCyrillicLetters(core))
                        {
                            return m.Value;
                        }
                    }

                    string refToken = registerSecret(core);
                    return email + sep + leadingWrap + refToken + trailing;
                });
            }
            catch (RegexMatchTimeoutException)
            {
                hadTimeout = true;
                try { TrayLogger.Log("PERSONAL_KB_PRE_INTERCEPT_TIMEOUT pass=email_delim"); } catch { }
            }

            // 4. PIN codes (with explicit separator OR whitespace: "пин-код 4829", "пин-код: 4829", "pin 1234")
            try
            {
                working = ExplicitPinRegex.Replace(working, delegate(Match m)
                {
                    string prefix = m.Groups[1].Value;
                    string rawToken = m.Groups[2].Value;
                    if (string.IsNullOrEmpty(rawToken) || IsAlreadyVaultRef(rawToken))
                    {
                        return m.Value;
                    }

                    string leadingWrap;
                    string core;
                    string trailing;
                    SplitProsePunctuationAndOuterParens(rawToken, m.Index + m.Length, working, out leadingWrap, out core, out trailing);
                    if (core.Length < 4 || !HasAnyDigit(core))
                    {
                        return m.Value;
                    }

                    string refToken = registerSecret(core);
                    return prefix + leadingWrap + refToken + trailing;
                });
            }
            catch (RegexMatchTimeoutException)
            {
                hadTimeout = true;
                try { TrayLogger.Log("PERSONAL_KB_PRE_INTERCEPT_TIMEOUT pass=explicit_pin"); } catch { }
            }

            // 5. Final sweep: ensure any repeated occurrence of an already-extracted secret is also replaced
            if (extractedSecretRefs.Count > 0)
            {
                var orderedSecrets = new List<KeyValuePair<string, string>>(extractedSecretRefs);
                orderedSecrets.Sort(delegate(KeyValuePair<string, string> a, KeyValuePair<string, string> b)
                {
                    return b.Value.Length.CompareTo(a.Value.Length);
                });

                for (int i = 0; i < orderedSecrets.Count; i++)
                {
                    string sec = orderedSecrets[i].Value;
                    string refTok = orderedSecrets[i].Key;
                    if (sec.Length >= 4 && working.IndexOf(sec, StringComparison.Ordinal) >= 0)
                    {
                        working = working.Replace(sec, refTok);
                    }
                }
            }

            return working;
        }

        // =========================================================================
        // AI KNOWLEDGE COMPILER
        // =========================================================================

        public static KbCompileResult CompileFromPrompt(
            UserSettings settings,
            string rawPrompt,
            CancellationToken cancel)
        {
            var result = new KbCompileResult();
            if (string.IsNullOrWhiteSpace(rawPrompt))
            {
                result.ErrorDetail = "empty_prompt";
                result.SummaryRu = "Введите или надиктуйте описание, чтобы собрать базу знаний.";
                return result;
            }

            if (cancel.IsCancellationRequested)
            {
                result.ErrorDetail = "cancelled";
                result.SummaryRu = "Сборка базы отменена.";
                return result;
            }

            Dictionary<string, string> extractedRefs;
            bool interceptTimeout;
            string sanitizedPrompt = PreInterceptPasswordsLocallyStrict(rawPrompt, out extractedRefs, out interceptTimeout);
            if (interceptTimeout)
            {
                // SEC-R3-01: Fail closed before calling any external LLM if any local password-interception pass timed out
                result.ErrorDetail = "password_pre_intercept_timeout_aborted";
                result.SummaryRu = "Сборка остановлена для защиты паролей (таймаут локальной очистки). Повторите попытку.";
                return result;
            }

            try
            {
                string systemPrompt = BuildCompilerSystemPrompt();
                string usedModel;
                string routerError;

                string rawResponse = ProviderRouter.TryGenerateTextJsonForUtility(
                    settings,
                    systemPrompt,
                    sanitizedPrompt,
                    CompileUtilityTimeoutMs,
                    cancel,
                    out usedModel,
                    out routerError);

                result.UsedModel = usedModel ?? string.Empty;

                if (cancel.IsCancellationRequested)
                {
                    result.ErrorDetail = "cancelled";
                    result.SummaryRu = "Сборка базы отменена.";
                    return result;
                }

                if (string.IsNullOrWhiteSpace(rawResponse))
                {
                    result.ErrorDetail = string.IsNullOrEmpty(routerError) ? "empty_llm_response" : routerError;
                    result.SummaryRu = "Не удалось получить ответ от ИИ (" + TruncateInline(result.ErrorDetail, 90) + ").";
                    return result;
                }

                string jsonBlock = ExtractJsonObjectFromResponse(rawResponse);
                if (string.IsNullOrWhiteSpace(jsonBlock))
                {
                    result.ErrorDetail = "invalid_json_response";
                    result.SummaryRu = "ИИ вернул невалидный JSON — попробуйте уточнить запрос.";
                    return result;
                }

                ParsedCompilePayload payload = ParseCompilePayloadJson(jsonBlock);
                if (payload == null)
                {
                    result.ErrorDetail = "json_parse_failed";
                    result.SummaryRu = "Не удалось разобрать структуру знаний из ответа ИИ.";
                    return result;
                }

                lock (KbLock)
                {
                    lock (VaultLock)
                    {
                        string kbPath = GetKbFilePathLocked();
                        string vaultPath = GetCredVaultFilePathLocked();
                        string preErr;
                        if (!PreValidateStoragePathsLocked(kbPath, vaultPath, out preErr))
                        {
                            result.ErrorDetail = preErr;
                            result.SummaryRu = "Небезопасный путь сохранения базы знаний.";
                            return result;
                        }

                        PersonalKbDocument doc = LoadDocumentInternalLocked(false).Clone();
                        Dictionary<string, string> creds = CloneCredMap(LoadCredMapLocked(false));

                        // Merge profile
                        MergeProfileInto(doc.Profile, payload.Profile, false);

                        // Merge apps
                        int appsChanged = 0;
                        for (int i = 0; i < payload.Apps.Count; i++)
                        {
                            if (MergeSingleApp(doc.Apps, payload.Apps[i], false))
                            {
                                appsChanged++;
                            }
                        }

                        // Merge plugins
                        int pluginsChanged = 0;
                        for (int i = 0; i < payload.Plugins.Count; i++)
                        {
                            if (MergeSinglePlugin(doc.Plugins, payload.Plugins[i], false))
                            {
                                pluginsChanged++;
                            }
                        }

                        // Merge contacts
                        int contactsChanged = 0;
                        for (int i = 0; i < payload.Contacts.Count; i++)
                        {
                            if (MergeSingleContact(doc.Contacts, payload.Contacts[i], false))
                            {
                                contactsChanged++;
                            }
                        }

                        // Merge accounts and collect local secret bindings
                        int accountsChanged = 0;
                        var bindings = new List<SecretBindingEntry>(payload.Accounts.Count);
                        for (int i = 0; i < payload.Accounts.Count; i++)
                        {
                            ParsedIncomingAccount pa = payload.Accounts[i];
                            if (pa == null || pa.Entry == null) continue;
                            KbAccountEntry mergedAcc = MergeSingleAccount(doc.Accounts, pa.Entry);
                            if (mergedAcc != null)
                            {
                                accountsChanged++;
                                var b = new SecretBindingEntry();
                                b.Account = mergedAcc;
                                b.SecretRef = NormalizeVaultRefToken(pa.SecretRef);
                                b.Bound = false;
                                bindings.Add(b);
                            }
                        }

                        // Re-bind local DPAPI secrets strictly on-device
                        int vaultedCount = BindExtractedSecretsLocally(bindings, extractedRefs, sanitizedPrompt, creds);

                        // Merge facts
                        int factsChanged = 0;
                        for (int i = 0; i < payload.Facts.Count; i++)
                        {
                            if (MergeSingleFact(doc.Facts, payload.Facts[i]))
                            {
                                factsChanged++;
                            }
                        }

                        // Sync HasPassword flags from vault across ALL accounts
                        ReconcileAccountHasPasswordFlags(doc.Accounts, creds);

                        bool prevVaultExisted = false;
                        byte[] prevVaultBytes = null;
                        if (vaultedCount > 0)
                        {
                            SnapshotVaultBytesLocked(vaultPath, out prevVaultExisted, out prevVaultBytes);
                            string vaultErr;
                            if (!SaveCredMapLocked(creds, out vaultErr))
                            {
                                result.ErrorDetail = string.IsNullOrEmpty(vaultErr) ? "vault_save_failed" : vaultErr;
                                result.SummaryRu = "Ошибка сохранения локального сейфа паролей.";
                                return result;
                            }
                        }

                        string saveErr;
                        if (!SaveDocumentInternalLocked(doc, out saveErr))
                        {
                            if (vaultedCount > 0)
                            {
                                RollbackVaultBytesLocked(vaultPath, prevVaultExisted, prevVaultBytes);
                            }
                            result.ErrorDetail = string.IsNullOrEmpty(saveErr) ? "kb_save_failed" : saveErr;
                            result.SummaryRu = "Ошибка сохранения файла базы знаний.";
                            return result;
                        }

                        result.Ok = true;
                        result.AddedOrUpdatedApps = appsChanged;
                        result.AddedOrUpdatedPlugins = pluginsChanged;
                        result.AddedOrUpdatedContacts = contactsChanged;
                        result.AddedOrUpdatedAccounts = accountsChanged;
                        result.AddedOrUpdatedFacts = factsChanged;
                        result.VaultedPasswordsCount = vaultedCount;
                        result.SummaryRu = FormatCompileSummaryRu(result);
                        return result;
                    }
                }
            }
            catch (Exception ex)
            {
                result.Ok = false;
                result.ErrorDetail = SecurityPolicy.ScrubSecretsForLog(ex.Message);
                result.SummaryRu = "Ошибка компиляции базы: " + TruncateInline(result.ErrorDetail, 90);
                return result;
            }
            finally
            {
                ClearSecretDictionary(extractedRefs);
            }
        }

        // =========================================================================
        // 1-CLICK LOCAL PC ENVIRONMENT AUTO-SCANNER
        // =========================================================================

        public static KbScanResult ScanPcEnvironmentAndMerge()
        {
            var result = new KbScanResult();
            try
            {
                var discovered = new List<KbAppEntry>(96);
                var seenNormNames = new HashSet<string>(StringComparer.Ordinal);
                var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                // 1. Installed browsers in Program Files / LocalAppData
                ScanKnownBrowsers(discovered, seenNormNames, seenPaths);

                // 2. Start Menu .lnk (User + Common ProgramData)
                try
                {
                    string userStart = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                        @"Microsoft\Windows\Start Menu\Programs");
                    ScanShortcutFolder(userStart, 0, 3, discovered, seenNormNames, seenPaths);
                }
                catch { }

                try
                {
                    string commonStart = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                        @"Microsoft\Windows\Start Menu\Programs");
                    ScanShortcutFolder(commonStart, 0, 3, discovered, seenNormNames, seenPaths);
                }
                catch { }

                // 3. Desktop .lnk (User + Public)
                try
                {
                    string userDesktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                    ScanShortcutFolder(userDesktop, 0, 0, discovered, seenNormNames, seenPaths);
                }
                catch { }

                try
                {
                    string commonDesktop = Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);
                    ScanShortcutFolder(commonDesktop, 0, 0, discovered, seenNormNames, seenPaths);
                }
                catch { }

                // 4. Currently running visible GUI windows via ScreenAndUia
                ScanRunningVisibleWindows(discovered, seenNormNames);

                int addedCount = 0;
                lock (KbLock)
                {
                    PersonalKbDocument doc = LoadDocumentInternalLocked().Clone();
                    int beforeCount = doc.Apps.Count;

                    for (int i = 0; i < discovered.Count; i++)
                    {
                        // preserveExistingMetadata = true -> NEVER overwrite user-edited notes/aliases!
                        MergeSingleApp(doc.Apps, discovered[i], true);
                    }

                    addedCount = Math.Max(0, doc.Apps.Count - beforeCount);

                    string saveErr;
                    if (!SaveDocumentInternalLocked(doc, out saveErr))
                    {
                        result.Ok = false;
                        result.DiscoveredTotal = discovered.Count;
                        result.AddedCount = 0;
                        result.SummaryRu = "Сканирование завершено, но не удалось сохранить базу: " + saveErr;
                        return result;
                    }
                }

                result.Ok = true;
                result.DiscoveredTotal = discovered.Count;
                result.AddedCount = addedCount;
                result.SummaryRu = "Найдено на ПК: " + discovered.Count.ToString(CultureInfo.InvariantCulture) +
                    ", добавлено новых: " + addedCount.ToString(CultureInfo.InvariantCulture) + ".";
                return result;
            }
            catch (Exception ex)
            {
                result.Ok = false;
                result.SummaryRu = "Ошибка сканирования ПК: " + SecurityPolicy.ScrubSecretsForLog(ex.Message);
                return result;
            }
        }

        // =========================================================================
        // INTERNAL STORAGE HELPERS (REPARSE-POINT GUARDED + ATOMIC WRITE)
        // =========================================================================

        private static PersonalKbDocument LoadDocumentInternalLocked()
        {
            return LoadDocumentInternalLocked(false);
        }

        private static PersonalKbDocument LoadDocumentInternalLocked(bool allowStatCache)
        {
            string path = GetKbFilePathLocked();
            if (string.IsNullOrEmpty(path))
            {
                return EnsureEmptyCachedDocLocked(null);
            }

            long nowMs = GetMonotonicMs();
            if (allowStatCache &&
                _cachedKbDoc != null &&
                _cachedSearchIndex != null &&
                string.Equals(_cachedKbStatPath, path, StringComparison.OrdinalIgnoreCase) &&
                nowMs >= _cachedKbStatCheckMs &&
                (nowMs - _cachedKbStatCheckMs) < KbStatCacheTtlMs)
            {
                return _cachedKbDoc;
            }

            try
            {
                if (SecurityPolicy.HasReparsePointInHierarchy(path))
                {
                    TrayLogger.Log("PERSONAL_KB_LOAD_ERR: reparse_point_blocked");
                    return EnsureEmptyCachedDocLocked(null);
                }

                if (!File.Exists(path))
                {
                    return EnsureEmptyCachedDocLocked(path);
                }

                var fi = new FileInfo(path);
                if (fi.Length <= 0L || fi.Length > MaxKbFileBytes)
                {
                    if (fi.Length > MaxKbFileBytes)
                    {
                        TrayLogger.Log("PERSONAL_KB_LOAD_ERR: file_too_large bytes=" + fi.Length);
                    }
                    return EnsureEmptyCachedDocLocked(null);
                }

                long mtimeTicks = fi.LastWriteTimeUtc.Ticks;
                long len = fi.Length;
                if (_cachedKbDoc != null &&
                    _cachedSearchIndex != null &&
                    string.Equals(_cachedKbPath, path, StringComparison.OrdinalIgnoreCase) &&
                    _cachedKbMtimeTicks == mtimeTicks &&
                    _cachedKbLen == len)
                {
                    _cachedKbStatPath = path;
                    _cachedKbStatCheckMs = nowMs;
                    return _cachedKbDoc;
                }

                byte[] raw = ReadAllBytesLimited(path, MaxKbFileBytes);
                if (raw == null || raw.Length == 0)
                {
                    return EnsureEmptyCachedDocLocked(null);
                }

                int offset = (raw.Length >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF) ? 3 : 0;
                string json = Utf8NoBom.GetString(raw, offset, raw.Length - offset);
                PersonalKbDocument parsed = DeserializeDocumentFromJson(json);
                if (parsed == null)
                {
                    TrayLogger.Log("PERSONAL_KB_LOAD_ERR: corrupt_json_fallback_empty");
                    return EnsureEmptyCachedDocLocked(null);
                }

                PersonalKbDocument normalized = NormalizeDocument(parsed);
                _cachedKbPath = path;
                _cachedKbStatPath = path;
                _cachedKbStatCheckMs = nowMs;
                _cachedKbMtimeTicks = mtimeTicks;
                _cachedKbLen = len;
                _cachedKbDoc = normalized;
                _cachedSearchIndex = BuildSearchIndex(normalized);
                return normalized;
            }
            catch (Exception ex)
            {
                try
                {
                    TrayLogger.Log("PERSONAL_KB_LOAD_ERR: " + SecurityPolicy.ScrubSecretsForLog(ex.Message));
                }
                catch { }
                return EnsureEmptyCachedDocLocked(null);
            }
        }

        private static PersonalKbDocument EnsureEmptyCachedDocLocked(string verifiedAbsentPath)
        {
            long nowMs = GetMonotonicMs();
            if (_cachedKbDoc != null &&
                _cachedKbPath == null &&
                _cachedSearchIndex != null)
            {
                _cachedKbStatPath = verifiedAbsentPath;
                _cachedKbStatCheckMs = verifiedAbsentPath != null ? nowMs : -10000L;
                return _cachedKbDoc;
            }

            var empty = new PersonalKbDocument();
            _cachedKbPath = null;
            _cachedKbStatPath = verifiedAbsentPath;
            _cachedKbStatCheckMs = verifiedAbsentPath != null ? nowMs : -10000L;
            _cachedKbMtimeTicks = -1L;
            _cachedKbLen = -1L;
            _cachedKbDoc = empty;
            _cachedSearchIndex = BuildSearchIndex(empty);
            return empty;
        }

        private static bool SaveDocumentInternalLocked(PersonalKbDocument doc, out string error)
        {
            error = string.Empty;
            string path = GetKbFilePathLocked();
            if (string.IsNullOrEmpty(path))
            {
                error = "invalid_kb_path";
                return false;
            }

            string tmpPath = null;
            try
            {
                if (SecurityPolicy.HasReparsePointInHierarchy(path))
                {
                    error = "kb_reparse_point_blocked";
                    TrayLogger.Log("PERSONAL_KB_SAVE_ERR: reparse_point_blocked");
                    return false;
                }

                if (!EnsureParentDirectorySecure(path, out error))
                {
                    return false;
                }

                PersonalKbDocument normalized = NormalizeDocument(doc);
                normalized.SchemaVersion = CurrentSchemaVersion;
                normalized.UpdatedUtc = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

                string json = SerializeDocumentToJson(normalized);
                byte[] bytes = Utf8NoBom.GetBytes(json);
                if (bytes.Length > MaxKbFileBytes)
                {
                    error = "kb_too_large";
                    return false;
                }

                int seq = Interlocked.Increment(ref _saveSeq);
                tmpPath = path + ".tmp." + Process.GetCurrentProcess().Id + "." + seq;
                if (SecurityPolicy.HasReparsePointInHierarchy(tmpPath))
                {
                    error = "tmp_reparse_point_blocked";
                    return false;
                }

                using (var fs = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    fs.Write(bytes, 0, bytes.Length);
                    fs.Flush(true);
                }

                if (File.Exists(path))
                {
                    File.Replace(tmpPath, path, null, true);
                }
                else
                {
                    File.Move(tmpPath, path);
                }

                try
                {
                    var fi = new FileInfo(path);
                    _cachedKbPath = path;
                    _cachedKbStatPath = path;
                    _cachedKbStatCheckMs = GetMonotonicMs();
                    _cachedKbMtimeTicks = fi.LastWriteTimeUtc.Ticks;
                    _cachedKbLen = fi.Length;
                    _cachedKbDoc = normalized;
                    _cachedSearchIndex = BuildSearchIndex(normalized);
                }
                catch
                {
                    InvalidateKbCacheLocked();
                }

                return true;
            }
            catch (Exception ex)
            {
                CleanupTempFileSafe(tmpPath);
                error = SecurityPolicy.ScrubSecretsForLog(ex.Message);
                try
                {
                    TrayLogger.Log("PERSONAL_KB_SAVE_ERR: " + error);
                }
                catch { }
                return false;
            }
        }

        private static Dictionary<string, string> LoadCredMapLocked()
        {
            return LoadCredMapLocked(false);
        }

        private static Dictionary<string, string> LoadCredMapLocked(bool allowStatCache)
        {
            string path = GetCredVaultFilePathLocked();
            if (string.IsNullOrEmpty(path))
            {
                return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            }

            long nowMs = GetMonotonicMs();
            if (allowStatCache &&
                _cachedCredMap != null &&
                string.Equals(_cachedCredStatPath, path, StringComparison.OrdinalIgnoreCase) &&
                nowMs >= _cachedCredStatCheckMs &&
                (nowMs - _cachedCredStatCheckMs) < CredStatCacheTtlMs)
            {
                return _cachedCredMap;
            }

            try
            {
                if (SecurityPolicy.HasReparsePointInHierarchy(path))
                {
                    TrayLogger.Log("PERSONAL_KB_VAULT_LOAD_ERR: reparse_point_blocked");
                    return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                }

                if (!File.Exists(path))
                {
                    var emptyMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    _cachedCredPath = null;
                    _cachedCredStatPath = path;
                    _cachedCredStatCheckMs = nowMs;
                    _cachedCredMtimeTicks = -1L;
                    _cachedCredLen = -1L;
                    _cachedCredMap = emptyMap;
                    return emptyMap;
                }

                var fi = new FileInfo(path);
                if (fi.Length <= 0L || fi.Length > MaxCredVaultBytes)
                {
                    QuarantineCorruptVaultLocked(path, fi.LastWriteTimeUtc.Ticks, fi.Length);
                    return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                }

                long mtimeTicks = fi.LastWriteTimeUtc.Ticks;
                long len = fi.Length;
                if (_cachedCredMap != null &&
                    string.Equals(_cachedCredPath, path, StringComparison.OrdinalIgnoreCase) &&
                    _cachedCredMtimeTicks == mtimeTicks &&
                    _cachedCredLen == len)
                {
                    _cachedCredStatPath = path;
                    _cachedCredStatCheckMs = nowMs;
                    return _cachedCredMap;
                }

                byte[] protectedBytes = ReadAllBytesLimited(path, MaxCredVaultBytes);
                if (protectedBytes == null || protectedBytes.Length == 0)
                {
                    QuarantineCorruptVaultLocked(path, mtimeTicks, len);
                    return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                }

                byte[] plainBytes = null;
                string json = null;
                try
                {
                    plainBytes = ProtectedData.Unprotect(protectedBytes, CredVaultEntropy, DataProtectionScope.CurrentUser);
                    if (plainBytes == null || plainBytes.Length == 0)
                    {
                        QuarantineCorruptVaultLocked(path, mtimeTicks, len);
                        return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    }
                    int offset = (plainBytes.Length >= 3 && plainBytes[0] == 0xEF && plainBytes[1] == 0xBB && plainBytes[2] == 0xBF) ? 3 : 0;
                    json = Utf8NoBom.GetString(plainBytes, offset, plainBytes.Length - offset);
                }
                catch (Exception unprotEx)
                {
                    QuarantineCorruptVaultLocked(path, mtimeTicks, len);
                    try
                    {
                        TrayLogger.Log("PERSONAL_KB_VAULT_CORRUPT: " + SecurityPolicy.ScrubSecretsForLog(unprotEx.Message));
                    }
                    catch { }
                    return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                }
                finally
                {
                    if (plainBytes != null)
                    {
                        Array.Clear(plainBytes, 0, plainBytes.Length);
                    }
                }

                bool jsonValid;
                Dictionary<string, string> parsed = DeserializeCredVaultJson(json, out jsonValid);
                if (!jsonValid)
                {
                    QuarantineCorruptVaultLocked(path, mtimeTicks, len);
                    return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                }

                foreach (KeyValuePair<string, string> kv in parsed)
                {
                    if (!string.IsNullOrEmpty(kv.Value))
                    {
                        SecurityPolicy.RegisterRuntimeSecret(kv.Value);
                    }
                }

                _cachedCredPath = path;
                _cachedCredStatPath = path;
                _cachedCredStatCheckMs = nowMs;
                _cachedCredMtimeTicks = mtimeTicks;
                _cachedCredLen = len;
                _cachedCredMap = parsed;
                return parsed;
            }
            catch (Exception ex)
            {
                try
                {
                    TrayLogger.Log("PERSONAL_KB_VAULT_LOAD_ERR: " + SecurityPolicy.ScrubSecretsForLog(ex.Message));
                }
                catch { }
                return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            }
        }

        private static bool SaveCredMapLocked(Dictionary<string, string> creds, out string error)
        {
            error = string.Empty;
            string path = GetCredVaultFilePathLocked();
            if (string.IsNullOrEmpty(path))
            {
                error = "invalid_vault_path";
                return false;
            }

            string tmpPath = null;
            byte[] plainBytes = null;
            try
            {
                if (SecurityPolicy.HasReparsePointInHierarchy(path))
                {
                    error = "vault_reparse_point_blocked";
                    TrayLogger.Log("PERSONAL_KB_VAULT_SAVE_ERR: reparse_point_blocked");
                    return false;
                }

                if (!EnsureParentDirectorySecure(path, out error))
                {
                    return false;
                }

                if (creds != null)
                {
                    foreach (KeyValuePair<string, string> kv in creds)
                    {
                        if (!string.IsNullOrEmpty(kv.Value))
                        {
                            SecurityPolicy.RegisterRuntimeSecret(kv.Value);
                        }
                    }
                }

                string json = SerializeCredVaultJson(creds);
                plainBytes = Utf8NoBom.GetBytes(json);
                byte[] protectedBytes = ProtectedData.Protect(plainBytes, CredVaultEntropy, DataProtectionScope.CurrentUser);
                if (protectedBytes == null || protectedBytes.Length == 0 || protectedBytes.Length > MaxCredVaultBytes)
                {
                    error = "vault_payload_size_out_of_range";
                    return false;
                }

                int seq = Interlocked.Increment(ref _saveSeq);
                tmpPath = path + ".tmp." + Process.GetCurrentProcess().Id + "." + seq;
                if (SecurityPolicy.HasReparsePointInHierarchy(tmpPath))
                {
                    error = "tmp_reparse_point_blocked";
                    return false;
                }

                using (var fs = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    fs.Write(protectedBytes, 0, protectedBytes.Length);
                    fs.Flush(true);
                }

                if (File.Exists(path))
                {
                    File.Replace(tmpPath, path, null, true);
                }
                else
                {
                    File.Move(tmpPath, path);
                }

                try
                {
                    var fi = new FileInfo(path);
                    _cachedCredPath = path;
                    _cachedCredStatPath = path;
                    _cachedCredStatCheckMs = GetMonotonicMs();
                    _cachedCredMtimeTicks = fi.LastWriteTimeUtc.Ticks;
                    _cachedCredLen = fi.Length;
                    _cachedCredMap = CloneCredMap(creds);
                }
                catch
                {
                    InvalidateCredCacheLocked();
                }

                return true;
            }
            catch (Exception ex)
            {
                CleanupTempFileSafe(tmpPath);
                error = SecurityPolicy.ScrubSecretsForLog(ex.Message);
                try
                {
                    TrayLogger.Log("PERSONAL_KB_VAULT_SAVE_ERR: " + error);
                }
                catch { }
                return false;
            }
            finally
            {
                if (plainBytes != null)
                {
                    Array.Clear(plainBytes, 0, plainBytes.Length);
                }
            }
        }

        private static bool PreValidateStoragePathsLocked(string kbPath, string vaultPath, out string error)
        {
            error = string.Empty;
            if (string.IsNullOrEmpty(kbPath))
            {
                error = "invalid_kb_path";
                return false;
            }
            if (string.IsNullOrEmpty(vaultPath))
            {
                error = "invalid_vault_path";
                return false;
            }
            if (SecurityPolicy.HasReparsePointInHierarchy(kbPath))
            {
                error = "kb_reparse_point_blocked";
                return false;
            }
            if (SecurityPolicy.HasReparsePointInHierarchy(vaultPath))
            {
                error = "vault_reparse_point_blocked";
                return false;
            }
            string kbDir = Path.GetDirectoryName(kbPath);
            if (!string.IsNullOrEmpty(kbDir) && SecurityPolicy.HasReparsePointInHierarchy(kbDir))
            {
                error = "kb_dir_reparse_point_blocked";
                return false;
            }
            string vaultDir = Path.GetDirectoryName(vaultPath);
            if (!string.IsNullOrEmpty(vaultDir) && SecurityPolicy.HasReparsePointInHierarchy(vaultDir))
            {
                error = "vault_dir_reparse_point_blocked";
                return false;
            }
            return true;
        }

        private static void ReconcileAccountHasPasswordFlags(List<KbAccountEntry> accounts, Dictionary<string, string> creds)
        {
            if (accounts == null) return;
            for (int i = 0; i < accounts.Count; i++)
            {
                KbAccountEntry a = accounts[i];
                if (a == null) continue;
                string sec;
                a.HasPassword = creds != null &&
                    !string.IsNullOrEmpty(a.Id) &&
                    creds.TryGetValue(a.Id, out sec) &&
                    !string.IsNullOrEmpty(sec);
            }
        }

        private static void SnapshotVaultBytesLocked(string vaultPath, out bool existed, out byte[] bytes)
        {
            existed = false;
            bytes = null;
            try
            {
                if (!string.IsNullOrEmpty(vaultPath) && File.Exists(vaultPath) && !SecurityPolicy.HasReparsePointInHierarchy(vaultPath))
                {
                    bytes = ReadAllBytesLimited(vaultPath, MaxCredVaultBytes);
                    existed = true;
                }
            }
            catch
            {
                existed = false;
                bytes = null;
            }
        }

        private static void RollbackVaultBytesLocked(string vaultPath, bool prevExisted, byte[] prevBytes)
        {
            string tmpPath = null;
            try
            {
                if (string.IsNullOrEmpty(vaultPath) || SecurityPolicy.HasReparsePointInHierarchy(vaultPath))
                {
                    InvalidateCredCacheLocked();
                    return;
                }
                if (!prevExisted)
                {
                    if (File.Exists(vaultPath))
                    {
                        File.Delete(vaultPath);
                    }
                }
                else if (prevBytes != null && prevBytes.Length > 0)
                {
                    int seq = Interlocked.Increment(ref _saveSeq);
                    tmpPath = vaultPath + ".rollback." + Process.GetCurrentProcess().Id + "." + seq;
                    if (!SecurityPolicy.HasReparsePointInHierarchy(tmpPath))
                    {
                        using (var fs = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None))
                        {
                            fs.Write(prevBytes, 0, prevBytes.Length);
                            fs.Flush(true);
                        }
                        if (File.Exists(vaultPath))
                        {
                            File.Replace(tmpPath, vaultPath, null, true);
                        }
                        else
                        {
                            File.Move(tmpPath, vaultPath);
                        }
                    }
                }
            }
            catch
            {
                CleanupTempFileSafe(tmpPath);
            }
            finally
            {
                InvalidateCredCacheLocked();
            }
        }

        private static void QuarantineCorruptVaultLocked(string vaultPath, long mtimeTicks, long len)
        {
            try
            {
                if (string.IsNullOrEmpty(vaultPath) || !File.Exists(vaultPath)) return;
                if (SecurityPolicy.HasReparsePointInHierarchy(vaultPath)) return;

                if (string.Equals(_lastQuarantinedPath, vaultPath, StringComparison.OrdinalIgnoreCase) &&
                    _lastQuarantinedMtimeTicks == mtimeTicks &&
                    _lastQuarantinedLen == len)
                {
                    return;
                }

                string quarantinePath = vaultPath + ".corrupt." +
                    DateTime.UtcNow.ToString("yyyyMMddHHmmssfff", CultureInfo.InvariantCulture);
                if (SecurityPolicy.HasReparsePointInHierarchy(quarantinePath)) return;

                byte[] corruptBytes = ReadAllBytesLimited(vaultPath, MaxCredVaultBytes);
                using (var fs = new FileStream(quarantinePath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    if (corruptBytes != null && corruptBytes.Length > 0)
                    {
                        fs.Write(corruptBytes, 0, corruptBytes.Length);
                    }
                    fs.Flush(true);
                }

                FileSecurity fsec = BuildCurrentUserFileSecurity();
                if (fsec != null)
                {
                    try { File.SetAccessControl(quarantinePath, fsec); } catch { }
                }

                _lastQuarantinedPath = vaultPath;
                _lastQuarantinedMtimeTicks = mtimeTicks;
                _lastQuarantinedLen = len;
                TrayLogger.Log("PERSONAL_KB_VAULT_CORRUPT_QUARANTINED");
            }
            catch { }
        }

        private static FileSecurity BuildCurrentUserFileSecurity()
        {
            try
            {
                using (WindowsIdentity id = WindowsIdentity.GetCurrent())
                {
                    if (id == null || id.User == null) return null;
                    var sec = new FileSecurity();
                    sec.SetAccessRuleProtection(true, false);
                    sec.AddAccessRule(new FileSystemAccessRule(
                        id.User,
                        FileSystemRights.FullControl,
                        AccessControlType.Allow));
                    return sec;
                }
            }
            catch
            {
                return null;
            }
        }

        private static bool EnsureParentDirectorySecure(string filePath, out string error)
        {
            error = string.Empty;
            string dir = Path.GetDirectoryName(filePath);
            if (string.IsNullOrEmpty(dir))
            {
                return true;
            }

            if (SecurityPolicy.HasReparsePointInHierarchy(dir))
            {
                error = "dir_reparse_point_blocked";
                return false;
            }

            bool isDeskDiveDir = string.Equals(
                Path.GetFileName(dir.TrimEnd('\\', '/')),
                "DeskDive",
                StringComparison.OrdinalIgnoreCase);

            if (!Directory.Exists(dir))
            {
                DirectorySecurity sec = isDeskDiveDir ? BuildCurrentUserDirectorySecurity() : null;
                if (sec != null)
                {
                    Directory.CreateDirectory(dir, sec);
                }
                else
                {
                    Directory.CreateDirectory(dir);
                }
            }
            else if (isDeskDiveDir)
            {
                DirectorySecurity sec = BuildCurrentUserDirectorySecurity();
                if (sec != null)
                {
                    try { Directory.SetAccessControl(dir, sec); } catch { }
                }
            }

            return true;
        }

        private static DirectorySecurity BuildCurrentUserDirectorySecurity()
        {
            try
            {
                using (WindowsIdentity id = WindowsIdentity.GetCurrent())
                {
                    if (id == null || id.User == null) return null;
                    var sec = new DirectorySecurity();
                    sec.SetAccessRuleProtection(true, false);
                    sec.AddAccessRule(new FileSystemAccessRule(
                        id.User,
                        FileSystemRights.FullControl,
                        InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                        PropagationFlags.None,
                        AccessControlType.Allow));
                    return sec;
                }
            }
            catch
            {
                return null;
            }
        }

        private static byte[] ReadAllBytesLimited(string path, long maxBytes)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                long len = fs.Length;
                if (len <= 0L || len > maxBytes) return new byte[0];
                int toRead = (int)len;
                byte[] buf = new byte[toRead];
                int offset = 0;
                while (offset < toRead)
                {
                    int n = fs.Read(buf, offset, toRead - offset);
                    if (n <= 0) break;
                    offset += n;
                }
                if (offset == toRead) return buf;
                byte[] trimmed = new byte[offset];
                Buffer.BlockCopy(buf, 0, trimmed, 0, offset);
                return trimmed;
            }
        }

        private static void CleanupTempFileSafe(string tmpPath)
        {
            try
            {
                if (!string.IsNullOrEmpty(tmpPath) && File.Exists(tmpPath))
                {
                    File.Delete(tmpPath);
                }
            }
            catch { }
        }

        // =========================================================================
        // JSON SERIALIZATION / DESERIALIZATION
        // =========================================================================

        private static string SerializeDocumentToJson(PersonalKbDocument doc)
        {
            var root = new Dictionary<string, object>(8, StringComparer.Ordinal);
            root["schemaVersion"] = doc.SchemaVersion > 0 ? doc.SchemaVersion : CurrentSchemaVersion;
            root["updatedUtc"] = doc.UpdatedUtc ?? string.Empty;

            KbProfileSummary p = doc.Profile ?? new KbProfileSummary();
            var profMap = new Dictionary<string, object>(5, StringComparer.Ordinal);
            profMap["ownerName"] = p.OwnerName ?? string.Empty;
            profMap["role"] = p.Role ?? string.Empty;
            profMap["workStyle"] = p.WorkStyle ?? string.Empty;
            profMap["languages"] = p.Languages ?? string.Empty;
            profMap["notes"] = p.Notes ?? string.Empty;
            root["profile"] = profMap;

            var appsArr = new List<object>(doc.Apps != null ? doc.Apps.Count : 0);
            if (doc.Apps != null)
            {
                for (int i = 0; i < doc.Apps.Count; i++)
                {
                    KbAppEntry a = doc.Apps[i];
                    if (a == null) continue;
                    var m = new Dictionary<string, object>(7, StringComparer.Ordinal);
                    m["id"] = a.Id ?? string.Empty;
                    m["name"] = a.Name ?? string.Empty;
                    m["aliases"] = CloneStringList(a.Aliases);
                    m["kind"] = NormalizeAppKind(a.Kind);
                    m["targetPath"] = a.TargetPath ?? string.Empty;
                    m["windowTitleHint"] = a.WindowTitleHint ?? string.Empty;
                    m["notes"] = a.Notes ?? string.Empty;
                    appsArr.Add(m);
                }
            }
            root["apps"] = appsArr;

            var pluginsArr = new List<object>(doc.Plugins != null ? doc.Plugins.Count : 0);
            if (doc.Plugins != null)
            {
                for (int i = 0; i < doc.Plugins.Count; i++)
                {
                    KbPluginScriptEntry pl = doc.Plugins[i];
                    if (pl == null) continue;
                    var m = new Dictionary<string, object>(7, StringComparer.Ordinal);
                    m["id"] = pl.Id ?? string.Empty;
                    m["name"] = pl.Name ?? string.Empty;
                    m["aliases"] = CloneStringList(pl.Aliases);
                    m["harnessOrTool"] = pl.HarnessOrTool ?? string.Empty;
                    m["howToOpen"] = pl.HowToOpen ?? string.Empty;
                    m["pathOrCommand"] = pl.PathOrCommand ?? string.Empty;
                    m["purpose"] = pl.Purpose ?? string.Empty;
                    pluginsArr.Add(m);
                }
            }
            root["plugins"] = pluginsArr;

            var contactsArr = new List<object>(doc.Contacts != null ? doc.Contacts.Count : 0);
            if (doc.Contacts != null)
            {
                for (int i = 0; i < doc.Contacts.Count; i++)
                {
                    KbContactEntry c = doc.Contacts[i];
                    if (c == null) continue;
                    var m = new Dictionary<string, object>(7, StringComparer.Ordinal);
                    m["id"] = c.Id ?? string.Empty;
                    m["name"] = c.Name ?? string.Empty;
                    m["aliases"] = CloneStringList(c.Aliases);
                    m["messenger"] = c.Messenger ?? string.Empty;
                    m["accountHint"] = c.AccountHint ?? string.Empty;
                    m["handleOrChatName"] = c.HandleOrChatName ?? string.Empty;
                    m["notes"] = c.Notes ?? string.Empty;
                    contactsArr.Add(m);
                }
            }
            root["contacts"] = contactsArr;

            // Accounts metadata ONLY — ZERO password field!
            var accountsArr = new List<object>(doc.Accounts != null ? doc.Accounts.Count : 0);
            if (doc.Accounts != null)
            {
                for (int i = 0; i < doc.Accounts.Count; i++)
                {
                    KbAccountEntry acc = doc.Accounts[i];
                    if (acc == null) continue;
                    var m = new Dictionary<string, object>(6, StringComparer.Ordinal);
                    m["id"] = acc.Id ?? string.Empty;
                    m["alias"] = acc.Alias ?? string.Empty;
                    m["services"] = CloneStringList(acc.Services);
                    m["login"] = acc.Login ?? string.Empty;
                    m["notes"] = acc.Notes ?? string.Empty;
                    m["hasPassword"] = acc.HasPassword;
                    accountsArr.Add(m);
                }
            }
            root["accounts"] = accountsArr;

            var factsArr = new List<object>(doc.Facts != null ? doc.Facts.Count : 0);
            if (doc.Facts != null)
            {
                for (int i = 0; i < doc.Facts.Count; i++)
                {
                    KbFactEntry f = doc.Facts[i];
                    if (f == null) continue;
                    var m = new Dictionary<string, object>(5, StringComparer.Ordinal);
                    m["id"] = f.Id ?? string.Empty;
                    m["category"] = f.Category ?? "general";
                    m["key"] = f.Key ?? string.Empty;
                    m["value"] = f.Value ?? string.Empty;
                    m["tags"] = CloneStringList(f.Tags);
                    factsArr.Add(m);
                }
            }
            root["facts"] = factsArr;

            var js = new JavaScriptSerializer();
            js.MaxJsonLength = MaxJsonLength;
            return js.Serialize(root);
        }

        private static PersonalKbDocument DeserializeDocumentFromJson(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            try
            {
                var js = new JavaScriptSerializer();
                js.MaxJsonLength = MaxJsonLength;
                var root = js.DeserializeObject(json) as Dictionary<string, object>;
                if (root == null) return null;

                var doc = new PersonalKbDocument();
                doc.SchemaVersion = ReadIntAny(root, new string[] { "schemaVersion", "SchemaVersion", "schema_version" }, CurrentSchemaVersion);
                doc.UpdatedUtc = ReadStringAny(root, new string[] { "updatedUtc", "UpdatedUtc", "updated_utc" });

                Dictionary<string, object> profDict = ReadDictAny(root, new string[] { "profile", "Profile" });
                if (profDict != null)
                {
                    doc.Profile = ParseProfileDict(profDict);
                }

                IList rawApps = ReadListAny(root, new string[] { "apps", "Apps" });
                if (rawApps != null)
                {
                    for (int i = 0; i < rawApps.Count; i++)
                    {
                        var d = rawApps[i] as Dictionary<string, object>;
                        if (d == null) continue;
                        KbAppEntry app = ParseAppDict(d);
                        if (!string.IsNullOrWhiteSpace(app.Name) || !string.IsNullOrWhiteSpace(app.TargetPath))
                        {
                            doc.Apps.Add(app);
                        }
                    }
                }

                IList rawPlugins = ReadListAny(root, new string[] { "plugins", "Plugins", "scripts", "Scripts" });
                if (rawPlugins != null)
                {
                    for (int i = 0; i < rawPlugins.Count; i++)
                    {
                        var d = rawPlugins[i] as Dictionary<string, object>;
                        if (d == null) continue;
                        KbPluginScriptEntry pl = ParsePluginDict(d);
                        if (!string.IsNullOrWhiteSpace(pl.Name) || !string.IsNullOrWhiteSpace(pl.PathOrCommand))
                        {
                            doc.Plugins.Add(pl);
                        }
                    }
                }

                IList rawContacts = ReadListAny(root, new string[] { "contacts", "Contacts" });
                if (rawContacts != null)
                {
                    for (int i = 0; i < rawContacts.Count; i++)
                    {
                        var d = rawContacts[i] as Dictionary<string, object>;
                        if (d == null) continue;
                        KbContactEntry c = ParseContactDict(d);
                        if (!string.IsNullOrWhiteSpace(c.Name) || !string.IsNullOrWhiteSpace(c.HandleOrChatName))
                        {
                            doc.Contacts.Add(c);
                        }
                    }
                }

                IList rawAccounts = ReadListAny(root, new string[] { "accounts", "Accounts" });
                if (rawAccounts != null)
                {
                    for (int i = 0; i < rawAccounts.Count; i++)
                    {
                        var d = rawAccounts[i] as Dictionary<string, object>;
                        if (d == null) continue;
                        KbAccountEntry acc = ParseAccountDict(d);
                        if (!string.IsNullOrWhiteSpace(acc.Alias) || !string.IsNullOrWhiteSpace(acc.Login) || acc.Services.Count > 0)
                        {
                            doc.Accounts.Add(acc);
                        }
                    }
                }

                IList rawFacts = ReadListAny(root, new string[] { "facts", "Facts" });
                if (rawFacts != null)
                {
                    for (int i = 0; i < rawFacts.Count; i++)
                    {
                        var d = rawFacts[i] as Dictionary<string, object>;
                        if (d == null) continue;
                        KbFactEntry f = ParseFactDict(d);
                        if (!string.IsNullOrWhiteSpace(f.Key) || !string.IsNullOrWhiteSpace(f.Value))
                        {
                            doc.Facts.Add(f);
                        }
                    }
                }

                return doc;
            }
            catch
            {
                return null;
            }
        }

        private static string SerializeCredVaultJson(Dictionary<string, string> creds)
        {
            var secretsMap = new Dictionary<string, object>(creds != null ? creds.Count : 0, StringComparer.Ordinal);
            if (creds != null)
            {
                foreach (KeyValuePair<string, string> kv in creds)
                {
                    if (!string.IsNullOrWhiteSpace(kv.Key) && !string.IsNullOrEmpty(kv.Value))
                    {
                        secretsMap[kv.Key.Trim()] = kv.Value;
                    }
                }
            }

            var root = new Dictionary<string, object>(2, StringComparer.Ordinal);
            root["version"] = 1;
            root["secrets"] = secretsMap;

            var js = new JavaScriptSerializer();
            js.MaxJsonLength = MaxJsonLength;
            return js.Serialize(root);
        }

        private static Dictionary<string, string> DeserializeCredVaultJson(string json, out bool isValid)
        {
            isValid = false;
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(json)) return map;

            try
            {
                var js = new JavaScriptSerializer();
                js.MaxJsonLength = MaxJsonLength;
                var root = js.DeserializeObject(json) as Dictionary<string, object>;
                if (root == null) return map;

                object secretsObj;
                if (!root.TryGetValue("secrets", out secretsObj)) return map;
                var secretsDict = secretsObj as Dictionary<string, object>;
                if (secretsDict == null) return map;

                foreach (KeyValuePair<string, object> kv in secretsDict)
                {
                    string id = (kv.Key ?? string.Empty).Trim();
                    string val = kv.Value as string;
                    if (id.Length > 0 && !string.IsNullOrEmpty(val))
                    {
                        map[id] = val;
                    }
                }
                isValid = true;
                return map;
            }
            catch
            {
                return map;
            }
        }

        private static KbProfileSummary ParseProfileDict(Dictionary<string, object> d)
        {
            var p = new KbProfileSummary();
            p.OwnerName = StripVaultRefTokens(ReadStringAny(d, new string[] { "ownerName", "OwnerName", "owner_name", "name" }));
            p.Role = StripVaultRefTokens(ReadStringAny(d, new string[] { "role", "Role" }));
            p.WorkStyle = StripVaultRefTokens(ReadStringAny(d, new string[] { "workStyle", "WorkStyle", "work_style" }));
            p.Languages = StripVaultRefTokens(ReadStringAny(d, new string[] { "languages", "Languages" }));
            p.Notes = StripVaultRefTokens(ReadStringAny(d, new string[] { "notes", "Notes" }));
            return p;
        }

        private static KbAppEntry ParseAppDict(Dictionary<string, object> d)
        {
            var a = new KbAppEntry();
            a.Id = ReadStringAny(d, new string[] { "id", "Id" });
            a.Name = StripVaultRefTokens(ReadStringAny(d, new string[] { "name", "Name" }));
            a.Aliases = ReadStringListAny(d, new string[] { "aliases", "Aliases" });
            a.Kind = NormalizeAppKind(ReadStringAny(d, new string[] { "kind", "Kind" }));
            a.TargetPath = StripVaultRefTokens(ReadStringAny(d, new string[] { "targetPath", "TargetPath", "target_path", "path" }));
            a.WindowTitleHint = StripVaultRefTokens(ReadStringAny(d, new string[] { "windowTitleHint", "WindowTitleHint", "window_title_hint" }));
            a.Notes = StripVaultRefTokens(ReadStringAny(d, new string[] { "notes", "Notes" }));
            return a;
        }

        private static KbPluginScriptEntry ParsePluginDict(Dictionary<string, object> d)
        {
            var pl = new KbPluginScriptEntry();
            pl.Id = ReadStringAny(d, new string[] { "id", "Id" });
            pl.Name = StripVaultRefTokens(ReadStringAny(d, new string[] { "name", "Name" }));
            pl.Aliases = ReadStringListAny(d, new string[] { "aliases", "Aliases" });
            pl.HarnessOrTool = StripVaultRefTokens(ReadStringAny(d, new string[] { "harnessOrTool", "HarnessOrTool", "harness_or_tool", "tool", "harness" }));
            pl.HowToOpen = StripVaultRefTokens(ReadStringAny(d, new string[] { "howToOpen", "HowToOpen", "how_to_open" }));
            pl.PathOrCommand = StripVaultRefTokens(ReadStringAny(d, new string[] { "pathOrCommand", "PathOrCommand", "path_or_command", "command", "path" }));
            pl.Purpose = StripVaultRefTokens(ReadStringAny(d, new string[] { "purpose", "Purpose", "notes" }));
            return pl;
        }

        private static KbContactEntry ParseContactDict(Dictionary<string, object> d)
        {
            var c = new KbContactEntry();
            c.Id = ReadStringAny(d, new string[] { "id", "Id" });
            c.Name = StripVaultRefTokens(ReadStringAny(d, new string[] { "name", "Name" }));
            c.Aliases = ReadStringListAny(d, new string[] { "aliases", "Aliases" });
            c.Messenger = StripVaultRefTokens(ReadStringAny(d, new string[] { "messenger", "Messenger", "app" }));
            c.AccountHint = StripVaultRefTokens(ReadStringAny(d, new string[] { "accountHint", "AccountHint", "account_hint" }));
            c.HandleOrChatName = StripVaultRefTokens(ReadStringAny(d, new string[] { "handleOrChatName", "HandleOrChatName", "handle_or_chat_name", "handle", "chat" }));
            c.Notes = StripVaultRefTokens(ReadStringAny(d, new string[] { "notes", "Notes" }));
            return c;
        }

        private static KbAccountEntry ParseAccountDict(Dictionary<string, object> d)
        {
            var acc = new KbAccountEntry();
            acc.Id = ReadStringAny(d, new string[] { "id", "Id" });
            acc.Alias = StripVaultRefTokens(ReadStringAny(d, new string[] { "alias", "Alias", "name" }));
            acc.Services = ReadStringListAny(d, new string[] { "services", "Services" });
            acc.Login = StripVaultRefTokens(ReadStringAny(d, new string[] { "login", "Login", "email", "username" }));
            acc.Notes = StripVaultRefTokens(ReadStringAny(d, new string[] { "notes", "Notes" }));
            acc.HasPassword = ReadBoolAny(d, new string[] { "hasPassword", "HasPassword", "has_password" }, false);
            return acc;
        }

        private static KbFactEntry ParseFactDict(Dictionary<string, object> d)
        {
            var f = new KbFactEntry();
            f.Id = ReadStringAny(d, new string[] { "id", "Id" });
            f.Category = ReadStringAny(d, new string[] { "category", "Category" });
            if (string.IsNullOrWhiteSpace(f.Category)) f.Category = "general";
            f.Key = StripVaultRefTokens(ReadStringAny(d, new string[] { "key", "Key" }));
            f.Value = StripVaultRefTokens(ReadStringAny(d, new string[] { "value", "Value" }));
            f.Tags = ReadStringListAny(d, new string[] { "tags", "Tags" });
            return f;
        }

        // =========================================================================
        // COMPILER PROMPT & PAYLOAD PARSER & SECRET RE-BINDER
        // =========================================================================

        private static string BuildCompilerSystemPrompt()
        {
            return
                "You are a strict JSON compiler for a Windows desktop assistant's Personal Knowledge Base.\n" +
                "Extract structured personal knowledge from the user's free-form Russian or English text.\n" +
                "Return ONLY ONE valid JSON object (no markdown fences, no commentary) with this exact schema:\n" +
                "{\n" +
                "  \"profile\": {\"ownerName\":\"\",\"role\":\"\",\"workStyle\":\"\",\"languages\":\"\",\"notes\":\"\"},\n" +
                "  \"apps\": [{\"name\":\"\",\"aliases\":[\"\"],\"kind\":\"app|clone|browser|harness|url\",\"targetPath\":\"\",\"windowTitleHint\":\"\",\"notes\":\"\"}],\n" +
                "  \"plugins\": [{\"name\":\"\",\"aliases\":[\"\"],\"harnessOrTool\":\"\",\"howToOpen\":\"\",\"pathOrCommand\":\"\",\"purpose\":\"\"}],\n" +
                "  \"contacts\": [{\"name\":\"\",\"aliases\":[\"\"],\"messenger\":\"\",\"accountHint\":\"\",\"handleOrChatName\":\"\",\"notes\":\"\"}],\n" +
                "  \"accounts\": [{\"alias\":\"\",\"services\":[\"\"],\"login\":\"\",\"notes\":\"\",\"secretRef\":\"\"}],\n" +
                "  \"facts\": [{\"category\":\"preference|workflow|hardware|project|general\",\"key\":\"\",\"value\":\"\",\"tags\":[\"\"]}]\n" +
                "}\n" +
                "RULES:\n" +
                "1. Extract ONLY facts explicitly mentioned by the user. Do NOT invent paths, accounts, or contacts.\n" +
                "2. Add helpful Russian and English aliases for apps/clones/plugins/contacts (e.g. \"Кодекс 2\" -> [\"кодекс 2\",\"codex 2\",\"клон кодекс 2\"]).\n" +
                "3. If the input contains placeholders like [VAULT_SECRET_REF_1], put that EXACT placeholder string into the matching account's \"secretRef\" field and NEVER put it in notes or facts.\n" +
                "4. Omit empty items; use empty arrays [] when a category has no items.\n" +
                "5. Keep all text concise, accurate, and UTF-8 clean.";
        }

        private static string ExtractJsonObjectFromResponse(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
            string s = raw.Trim();

            // Strip markdown ```json ... ``` fences if present
            if (s.StartsWith("```", StringComparison.Ordinal))
            {
                int firstNl = s.IndexOf('\n');
                if (firstNl >= 0)
                {
                    s = s.Substring(firstNl + 1);
                }
                int lastFence = s.LastIndexOf("```", StringComparison.Ordinal);
                if (lastFence >= 0)
                {
                    s = s.Substring(0, lastFence);
                }
                s = s.Trim();
            }

            int start = s.IndexOf('{');
            int end = s.LastIndexOf('}');
            if (start < 0 || end <= start)
            {
                return string.Empty;
            }
            return s.Substring(start, end - start + 1);
        }

        private static ParsedCompilePayload ParseCompilePayloadJson(string json)
        {
            try
            {
                var js = new JavaScriptSerializer();
                js.MaxJsonLength = MaxJsonLength;
                var root = js.DeserializeObject(json) as Dictionary<string, object>;
                if (root == null) return null;

                var payload = new ParsedCompilePayload();
                Dictionary<string, object> profDict = ReadDictAny(root, new string[] { "profile", "Profile" });
                if (profDict != null)
                {
                    payload.Profile = ParseProfileDict(profDict);
                }

                IList rawApps = ReadListAny(root, new string[] { "apps", "Apps" });
                if (rawApps != null)
                {
                    for (int i = 0; i < rawApps.Count; i++)
                    {
                        var d = rawApps[i] as Dictionary<string, object>;
                        if (d == null) continue;
                        KbAppEntry a = ParseAppDict(d);
                        if (!string.IsNullOrWhiteSpace(a.Name) || !string.IsNullOrWhiteSpace(a.TargetPath))
                        {
                            payload.Apps.Add(a);
                        }
                    }
                }

                IList rawPlugins = ReadListAny(root, new string[] { "plugins", "Plugins", "scripts", "Scripts" });
                if (rawPlugins != null)
                {
                    for (int i = 0; i < rawPlugins.Count; i++)
                    {
                        var d = rawPlugins[i] as Dictionary<string, object>;
                        if (d == null) continue;
                        KbPluginScriptEntry pl = ParsePluginDict(d);
                        if (!string.IsNullOrWhiteSpace(pl.Name) || !string.IsNullOrWhiteSpace(pl.PathOrCommand))
                        {
                            payload.Plugins.Add(pl);
                        }
                    }
                }

                IList rawContacts = ReadListAny(root, new string[] { "contacts", "Contacts" });
                if (rawContacts != null)
                {
                    for (int i = 0; i < rawContacts.Count; i++)
                    {
                        var d = rawContacts[i] as Dictionary<string, object>;
                        if (d == null) continue;
                        KbContactEntry c = ParseContactDict(d);
                        if (!string.IsNullOrWhiteSpace(c.Name) || !string.IsNullOrWhiteSpace(c.HandleOrChatName))
                        {
                            payload.Contacts.Add(c);
                        }
                    }
                }

                IList rawAccounts = ReadListAny(root, new string[] { "accounts", "Accounts" });
                if (rawAccounts != null)
                {
                    for (int i = 0; i < rawAccounts.Count; i++)
                    {
                        var d = rawAccounts[i] as Dictionary<string, object>;
                        if (d == null) continue;
                        string rawSecretRef = ReadStringAny(d, new string[] { "secretRef", "SecretRef", "secret_ref", "passwordRef", "password_ref", "password" });
                        KbAccountEntry acc = ParseAccountDict(d);
                        acc.HasPassword = false; // Set strictly during local DPAPI bind!
                        if (!string.IsNullOrWhiteSpace(acc.Alias) || !string.IsNullOrWhiteSpace(acc.Login) || acc.Services.Count > 0)
                        {
                            var pa = new ParsedIncomingAccount();
                            pa.Entry = acc;
                            pa.SecretRef = rawSecretRef;
                            payload.Accounts.Add(pa);
                        }
                    }
                }

                IList rawFacts = ReadListAny(root, new string[] { "facts", "Facts" });
                if (rawFacts != null)
                {
                    for (int i = 0; i < rawFacts.Count; i++)
                    {
                        var d = rawFacts[i] as Dictionary<string, object>;
                        if (d == null) continue;
                        KbFactEntry f = ParseFactDict(d);
                        if (!string.IsNullOrWhiteSpace(f.Key) || !string.IsNullOrWhiteSpace(f.Value))
                        {
                            payload.Facts.Add(f);
                        }
                    }
                }

                return payload;
            }
            catch
            {
                return null;
            }
        }

        private static int BindExtractedSecretsLocally(
            List<SecretBindingEntry> bindings,
            Dictionary<string, string> extractedRefs,
            string sanitizedPrompt,
            Dictionary<string, string> creds)
        {
            if (extractedRefs == null || extractedRefs.Count == 0 || bindings == null || bindings.Count == 0)
            {
                return 0;
            }

            var usedRefs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int vaultedCount = 0;

            // Pass 1: Explicit secretRef returned by LLM
            for (int i = 0; i < bindings.Count; i++)
            {
                SecretBindingEntry b = bindings[i];
                if (string.IsNullOrEmpty(b.SecretRef)) continue;

                string rawSecret;
                if (TryResolveExtractedRef(extractedRefs, b.SecretRef, out rawSecret))
                {
                    creds[b.Account.Id] = rawSecret;
                    b.Account.HasPassword = true;
                    b.Bound = true;
                    usedRefs.Add(b.SecretRef);
                    vaultedCount++;
                }
            }

            // Pass 2: Single-ref / single-account fallback if LLM omitted secretRef
            if (extractedRefs.Count == 1 && bindings.Count == 1 && !bindings[0].Bound)
            {
                foreach (KeyValuePair<string, string> kv in extractedRefs)
                {
                    if (!string.IsNullOrEmpty(kv.Value))
                    {
                        creds[bindings[0].Account.Id] = kv.Value;
                        bindings[0].Account.HasPassword = true;
                        bindings[0].Bound = true;
                        usedRefs.Add(kv.Key);
                        vaultedCount++;
                        break;
                    }
                }
                return vaultedCount;
            }

            // Pass 3: Proximity matching in sanitizedPrompt for any unbound refs
            if (!string.IsNullOrEmpty(sanitizedPrompt))
            {
                foreach (KeyValuePair<string, string> kv in extractedRefs)
                {
                    if (usedRefs.Contains(kv.Key) || string.IsNullOrEmpty(kv.Value)) continue;

                    int refPos = sanitizedPrompt.IndexOf(kv.Key, StringComparison.OrdinalIgnoreCase);
                    if (refPos < 0) continue;

                    SecretBindingEntry bestBinding = null;
                    int bestDistance = int.MaxValue;

                    for (int i = 0; i < bindings.Count; i++)
                    {
                        SecretBindingEntry b = bindings[i];
                        if (b.Bound) continue;

                        int dist = FindClosestAccountMentionDistance(sanitizedPrompt, refPos, b.Account);
                        if (dist < bestDistance)
                        {
                            bestDistance = dist;
                            bestBinding = b;
                        }
                    }

                    if (bestBinding != null && bestDistance <= 180)
                    {
                        creds[bestBinding.Account.Id] = kv.Value;
                        bestBinding.Account.HasPassword = true;
                        bestBinding.Bound = true;
                        usedRefs.Add(kv.Key);
                        vaultedCount++;
                    }
                }
            }

            return vaultedCount;
        }

        private static bool TryResolveExtractedRef(
            Dictionary<string, string> extractedRefs,
            string refToken,
            out string rawSecret)
        {
            rawSecret = string.Empty;
            if (string.IsNullOrWhiteSpace(refToken)) return false;

            string norm = NormalizeVaultRefToken(refToken);
            if (norm.Length == 0) return false;

            string val;
            if (extractedRefs.TryGetValue(norm, out val) && !string.IsNullOrEmpty(val))
            {
                rawSecret = val;
                return true;
            }
            return false;
        }

        private static string NormalizeVaultRefToken(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
            try
            {
                Match m = VaultRefTokenRegex.Match(raw);
                if (!m.Success) return string.Empty;
                string tok = m.Value.ToUpperInvariant();
                if (!tok.StartsWith("[", StringComparison.Ordinal)) tok = "[" + tok;
                if (!tok.EndsWith("]", StringComparison.Ordinal)) tok = tok + "]";
                return tok;
            }
            catch
            {
                return string.Empty;
            }
        }

        private static int FindClosestAccountMentionDistance(string prompt, int refPos, KbAccountEntry acc)
        {
            int best = int.MaxValue;
            if (!string.IsNullOrWhiteSpace(acc.Login))
            {
                int idx = FindClosestIndex(prompt, acc.Login, refPos);
                if (idx >= 0) best = Math.Min(best, Math.Abs(refPos - idx));
            }
            if (!string.IsNullOrWhiteSpace(acc.Alias))
            {
                int idx = FindClosestIndex(prompt, acc.Alias, refPos);
                if (idx >= 0) best = Math.Min(best, Math.Abs(refPos - idx));
            }
            if (acc.Services != null)
            {
                for (int i = 0; i < acc.Services.Count; i++)
                {
                    if (!string.IsNullOrWhiteSpace(acc.Services[i]))
                    {
                        int idx = FindClosestIndex(prompt, acc.Services[i], refPos);
                        if (idx >= 0) best = Math.Min(best, Math.Abs(refPos - idx));
                    }
                }
            }
            return best;
        }

        private static int FindClosestIndex(string text, string needle, int aroundPos)
        {
            int bestIdx = -1;
            int bestDist = int.MaxValue;
            int searchFrom = 0;
            while (searchFrom < text.Length)
            {
                int idx = text.IndexOf(needle, searchFrom, StringComparison.OrdinalIgnoreCase);
                if (idx < 0) break;
                int dist = Math.Abs(aroundPos - idx);
                if (dist < bestDist)
                {
                    bestDist = dist;
                    bestIdx = idx;
                }
                searchFrom = idx + needle.Length;
            }
            return bestIdx;
        }

        private static string FormatCompileSummaryRu(KbCompileResult r)
        {
            var parts = new List<string>(6);
            if (r.AddedOrUpdatedApps > 0) parts.Add("приложений: " + r.AddedOrUpdatedApps);
            if (r.AddedOrUpdatedPlugins > 0) parts.Add("плагинов: " + r.AddedOrUpdatedPlugins);
            if (r.AddedOrUpdatedContacts > 0) parts.Add("контактов: " + r.AddedOrUpdatedContacts);
            if (r.AddedOrUpdatedAccounts > 0) parts.Add("аккаунтов: " + r.AddedOrUpdatedAccounts);
            if (r.AddedOrUpdatedFacts > 0) parts.Add("фактов: " + r.AddedOrUpdatedFacts);
            if (r.VaultedPasswordsCount > 0) parts.Add("паролей в сейфе: " + r.VaultedPasswordsCount);

            if (parts.Count == 0)
            {
                return "Профиль и база знаний обновлены.";
            }
            return "База знаний обновлена — " + string.Join(", ", parts.ToArray()) + ".";
        }

        // =========================================================================
        // NORMALIZATION & SMART MERGE / DEDUP
        // =========================================================================

        private static PersonalKbDocument NormalizeDocument(PersonalKbDocument src)
        {
            var doc = new PersonalKbDocument();
            if (src == null) return doc;

            doc.SchemaVersion = src.SchemaVersion > 0 ? src.SchemaVersion : CurrentSchemaVersion;
            doc.UpdatedUtc = (src.UpdatedUtc ?? string.Empty).Trim();
            doc.Profile = NormalizeProfile(src.Profile);

            if (src.Apps != null)
            {
                for (int i = 0; i < src.Apps.Count; i++)
                {
                    if (src.Apps[i] != null) MergeSingleApp(doc.Apps, src.Apps[i], false);
                }
            }
            if (src.Plugins != null)
            {
                for (int i = 0; i < src.Plugins.Count; i++)
                {
                    if (src.Plugins[i] != null) MergeSinglePlugin(doc.Plugins, src.Plugins[i], false);
                }
            }
            if (src.Contacts != null)
            {
                for (int i = 0; i < src.Contacts.Count; i++)
                {
                    if (src.Contacts[i] != null) MergeSingleContact(doc.Contacts, src.Contacts[i], false);
                }
            }
            if (src.Accounts != null)
            {
                for (int i = 0; i < src.Accounts.Count; i++)
                {
                    if (src.Accounts[i] != null) MergeSingleAccount(doc.Accounts, src.Accounts[i]);
                }
            }
            if (src.Facts != null)
            {
                for (int i = 0; i < src.Facts.Count; i++)
                {
                    if (src.Facts[i] != null) MergeSingleFact(doc.Facts, src.Facts[i]);
                }
            }
            return doc;
        }

        private static KbProfileSummary NormalizeProfile(KbProfileSummary src)
        {
            var p = new KbProfileSummary();
            if (src == null) return p;
            p.OwnerName = CleanField(src.OwnerName, 80);
            p.Role = CleanField(src.Role, 120);
            p.WorkStyle = CleanField(src.WorkStyle, 160);
            p.Languages = CleanField(src.Languages, 80);
            p.Notes = CleanField(src.Notes, 400);
            return p;
        }

        private static KbAppEntry NormalizeApp(KbAppEntry src)
        {
            var a = new KbAppEntry();
            if (src == null) return a;
            a.Id = CleanId(src.Id);
            a.Name = CleanField(src.Name, 100);
            a.Aliases = CleanStringList(src.Aliases, 16, 64);
            a.Kind = NormalizeAppKind(src.Kind);
            a.TargetPath = CleanField(src.TargetPath, 320);
            a.WindowTitleHint = CleanField(src.WindowTitleHint, 100);
            a.Notes = CleanField(src.Notes, 240);
            return a;
        }

        private static KbPluginScriptEntry NormalizePlugin(KbPluginScriptEntry src)
        {
            var pl = new KbPluginScriptEntry();
            if (src == null) return pl;
            pl.Id = CleanId(src.Id);
            pl.Name = CleanField(src.Name, 100);
            pl.Aliases = CleanStringList(src.Aliases, 16, 64);
            pl.HarnessOrTool = CleanField(src.HarnessOrTool, 80);
            pl.HowToOpen = CleanField(src.HowToOpen, 160);
            pl.PathOrCommand = CleanField(src.PathOrCommand, 320);
            pl.Purpose = CleanField(src.Purpose, 240);
            return pl;
        }

        private static KbContactEntry NormalizeContact(KbContactEntry src)
        {
            var c = new KbContactEntry();
            if (src == null) return c;
            c.Id = CleanId(src.Id);
            c.Name = CleanField(src.Name, 100);
            c.Aliases = CleanStringList(src.Aliases, 16, 64);
            c.Messenger = CleanField(src.Messenger, 60);
            c.AccountHint = CleanField(src.AccountHint, 100);
            c.HandleOrChatName = CleanField(src.HandleOrChatName, 120);
            c.Notes = CleanField(src.Notes, 240);
            return c;
        }

        private static KbAccountEntry NormalizeAccount(KbAccountEntry src)
        {
            var acc = new KbAccountEntry();
            if (src == null) return acc;
            acc.Id = CleanId(src.Id);
            acc.Alias = CleanField(src.Alias, 100);
            acc.Services = CleanStringList(src.Services, 16, 64);
            acc.Login = CleanField(src.Login, 160);
            acc.Notes = CleanField(src.Notes, 240);
            acc.HasPassword = src.HasPassword;
            return acc;
        }

        private static KbFactEntry NormalizeFact(KbFactEntry src)
        {
            var f = new KbFactEntry();
            if (src == null) return f;
            f.Id = CleanId(src.Id);
            f.Category = CleanField(src.Category, 40).ToLowerInvariant();
            if (f.Category.Length == 0) f.Category = "general";
            f.Key = CleanField(src.Key, 100);
            f.Value = CleanField(src.Value, 320);
            f.Tags = CleanStringList(src.Tags, 16, 48);
            return f;
        }

        private static void MergeDocumentInto(
            PersonalKbDocument target,
            PersonalKbDocument incoming,
            bool preserveExistingMetadata,
            out int appsChanged,
            out int pluginsChanged,
            out int contactsChanged,
            out int accountsChanged,
            out int factsChanged)
        {
            appsChanged = 0;
            pluginsChanged = 0;
            contactsChanged = 0;
            accountsChanged = 0;
            factsChanged = 0;

            if (target == null || incoming == null) return;
            MergeProfileInto(target.Profile, incoming.Profile, preserveExistingMetadata);

            if (incoming.Apps != null)
            {
                for (int i = 0; i < incoming.Apps.Count; i++)
                {
                    if (MergeSingleApp(target.Apps, incoming.Apps[i], preserveExistingMetadata)) appsChanged++;
                }
            }
            if (incoming.Plugins != null)
            {
                for (int i = 0; i < incoming.Plugins.Count; i++)
                {
                    if (MergeSinglePlugin(target.Plugins, incoming.Plugins[i], preserveExistingMetadata)) pluginsChanged++;
                }
            }
            if (incoming.Contacts != null)
            {
                for (int i = 0; i < incoming.Contacts.Count; i++)
                {
                    if (MergeSingleContact(target.Contacts, incoming.Contacts[i], preserveExistingMetadata)) contactsChanged++;
                }
            }
            if (incoming.Accounts != null)
            {
                for (int i = 0; i < incoming.Accounts.Count; i++)
                {
                    if (MergeSingleAccount(target.Accounts, incoming.Accounts[i]) != null) accountsChanged++;
                }
            }
            if (incoming.Facts != null)
            {
                for (int i = 0; i < incoming.Facts.Count; i++)
                {
                    if (MergeSingleFact(target.Facts, incoming.Facts[i])) factsChanged++;
                }
            }
        }

        private static void MergeProfileInto(KbProfileSummary target, KbProfileSummary incoming, bool preserveExisting)
        {
            if (target == null || incoming == null) return;
            KbProfileSummary norm = NormalizeProfile(incoming);
            if (!string.IsNullOrEmpty(norm.OwnerName) && (!preserveExisting || string.IsNullOrEmpty(target.OwnerName)))
            {
                target.OwnerName = norm.OwnerName;
            }
            if (!string.IsNullOrEmpty(norm.Role) && (!preserveExisting || string.IsNullOrEmpty(target.Role)))
            {
                target.Role = norm.Role;
            }
            if (!string.IsNullOrEmpty(norm.WorkStyle) && (!preserveExisting || string.IsNullOrEmpty(target.WorkStyle)))
            {
                target.WorkStyle = norm.WorkStyle;
            }
            if (!string.IsNullOrEmpty(norm.Languages) && (!preserveExisting || string.IsNullOrEmpty(target.Languages)))
            {
                target.Languages = norm.Languages;
            }
            if (!string.IsNullOrEmpty(norm.Notes))
            {
                if (string.IsNullOrEmpty(target.Notes))
                {
                    target.Notes = norm.Notes;
                }
                else if (!preserveExisting && target.Notes.IndexOf(norm.Notes, StringComparison.OrdinalIgnoreCase) < 0)
                {
                    target.Notes = TruncateInline(target.Notes + "; " + norm.Notes, 400);
                }
            }
        }

        private static bool MergeSingleApp(List<KbAppEntry> list, KbAppEntry src, bool preserveExistingMetadata)
        {
            if (src == null) return false;
            KbAppEntry norm = NormalizeApp(src);
            if (string.IsNullOrEmpty(norm.Name) && string.IsNullOrEmpty(norm.TargetPath)) return false;
            if (string.IsNullOrEmpty(norm.Name))
            {
                norm.Name = Path.GetFileNameWithoutExtension(norm.TargetPath);
            }

            string normName = NormalizeLookupKey(norm.Name);
            int idx = -1;
            for (int i = 0; i < list.Count; i++)
            {
                KbAppEntry e = list[i];
                if (e == null) continue;
                if (!string.IsNullOrEmpty(norm.Id) && string.Equals(e.Id, norm.Id, StringComparison.OrdinalIgnoreCase))
                {
                    idx = i;
                    break;
                }
                bool eitherClone =
                    string.Equals(e.Kind, "clone", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(norm.Kind, "clone", StringComparison.OrdinalIgnoreCase) ||
                    LooksLikeCloneAppName(e.Name) ||
                    LooksLikeCloneAppName(norm.Name);
                string eNormName = NormalizeLookupKey(e.Name);
                bool distinctNames = normName.Length > 0 && eNormName.Length > 0 &&
                    !string.Equals(eNormName, normName, StringComparison.Ordinal);
                bool sameWindowHint =
                    string.IsNullOrEmpty(e.WindowTitleHint) ||
                    string.IsNullOrEmpty(norm.WindowTitleHint) ||
                    string.Equals(e.WindowTitleHint, norm.WindowTitleHint, StringComparison.OrdinalIgnoreCase);
                if (preserveExistingMetadata && !eitherClone && !distinctNames && sameWindowHint &&
                    !string.IsNullOrEmpty(norm.TargetPath) && !string.IsNullOrEmpty(e.TargetPath) &&
                    string.Equals(e.TargetPath, norm.TargetPath, StringComparison.OrdinalIgnoreCase))
                {
                    idx = i;
                    break;
                }
                if (normName.Length > 0 && string.Equals(eNormName, normName, StringComparison.Ordinal))
                {
                    idx = i;
                    break;
                }
            }

            if (idx >= 0)
            {
                KbAppEntry existing = list[idx];
                existing.Aliases = UnionStrings(existing.Aliases, norm.Aliases, 16);
                if (!string.IsNullOrEmpty(norm.TargetPath) && (!preserveExistingMetadata || string.IsNullOrEmpty(existing.TargetPath)))
                {
                    existing.TargetPath = norm.TargetPath;
                }
                if (!string.IsNullOrEmpty(norm.WindowTitleHint) && (!preserveExistingMetadata || string.IsNullOrEmpty(existing.WindowTitleHint)))
                {
                    existing.WindowTitleHint = norm.WindowTitleHint;
                }
                if (!preserveExistingMetadata && !string.IsNullOrEmpty(norm.Kind) && existing.Kind == "app")
                {
                    existing.Kind = norm.Kind;
                }
                if (!string.IsNullOrEmpty(norm.Notes))
                {
                    if (string.IsNullOrEmpty(existing.Notes))
                    {
                        existing.Notes = norm.Notes;
                    }
                    else if (!preserveExistingMetadata && existing.Notes.IndexOf(norm.Notes, StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        existing.Notes = TruncateInline(existing.Notes + "; " + norm.Notes, 240);
                    }
                }
                return true;
            }

            if (string.IsNullOrEmpty(norm.Id))
            {
                norm.Id = GenerateUniquePrefixId("app_", list.Count, delegate(string cand)
                {
                    for (int i = 0; i < list.Count; i++)
                    {
                        if (list[i] != null && string.Equals(list[i].Id, cand, StringComparison.OrdinalIgnoreCase)) return true;
                    }
                    return false;
                });
            }
            list.Add(norm);
            return true;
        }

        private static bool MergeSinglePlugin(List<KbPluginScriptEntry> list, KbPluginScriptEntry src, bool preserveExistingMetadata)
        {
            if (src == null) return false;
            KbPluginScriptEntry norm = NormalizePlugin(src);
            if (string.IsNullOrEmpty(norm.Name) && string.IsNullOrEmpty(norm.PathOrCommand)) return false;
            if (string.IsNullOrEmpty(norm.Name)) norm.Name = TruncateInline(norm.PathOrCommand, 64);

            string normName = NormalizeLookupKey(norm.Name);
            int idx = -1;
            for (int i = 0; i < list.Count; i++)
            {
                KbPluginScriptEntry e = list[i];
                if (e == null) continue;
                if (!string.IsNullOrEmpty(norm.Id) && string.Equals(e.Id, norm.Id, StringComparison.OrdinalIgnoreCase))
                {
                    idx = i;
                    break;
                }
                if (normName.Length > 0 && string.Equals(NormalizeLookupKey(e.Name), normName, StringComparison.Ordinal))
                {
                    idx = i;
                    break;
                }
                if (!string.IsNullOrEmpty(norm.PathOrCommand) && !string.IsNullOrEmpty(e.PathOrCommand) &&
                    string.Equals(e.PathOrCommand, norm.PathOrCommand, StringComparison.OrdinalIgnoreCase))
                {
                    idx = i;
                    break;
                }
            }

            if (idx >= 0)
            {
                KbPluginScriptEntry existing = list[idx];
                existing.Aliases = UnionStrings(existing.Aliases, norm.Aliases, 16);
                if (!string.IsNullOrEmpty(norm.HarnessOrTool) && (!preserveExistingMetadata || string.IsNullOrEmpty(existing.HarnessOrTool)))
                {
                    existing.HarnessOrTool = norm.HarnessOrTool;
                }
                if (!string.IsNullOrEmpty(norm.HowToOpen) && (!preserveExistingMetadata || string.IsNullOrEmpty(existing.HowToOpen)))
                {
                    existing.HowToOpen = norm.HowToOpen;
                }
                if (!string.IsNullOrEmpty(norm.PathOrCommand) && (!preserveExistingMetadata || string.IsNullOrEmpty(existing.PathOrCommand)))
                {
                    existing.PathOrCommand = norm.PathOrCommand;
                }
                if (!string.IsNullOrEmpty(norm.Purpose) && (!preserveExistingMetadata || string.IsNullOrEmpty(existing.Purpose)))
                {
                    existing.Purpose = norm.Purpose;
                }
                return true;
            }

            if (string.IsNullOrEmpty(norm.Id))
            {
                norm.Id = GenerateUniquePrefixId("plg_", list.Count, delegate(string cand)
                {
                    for (int i = 0; i < list.Count; i++)
                    {
                        if (list[i] != null && string.Equals(list[i].Id, cand, StringComparison.OrdinalIgnoreCase)) return true;
                    }
                    return false;
                });
            }
            list.Add(norm);
            return true;
        }

        private static bool MergeSingleContact(List<KbContactEntry> list, KbContactEntry src, bool preserveExistingMetadata)
        {
            if (src == null) return false;
            KbContactEntry norm = NormalizeContact(src);
            if (string.IsNullOrEmpty(norm.Name) && string.IsNullOrEmpty(norm.HandleOrChatName)) return false;
            if (string.IsNullOrEmpty(norm.Name)) norm.Name = norm.HandleOrChatName;

            string normName = NormalizeLookupKey(norm.Name);
            string normMsg = NormalizeLookupKey(norm.Messenger);
            int idx = -1;
            for (int i = 0; i < list.Count; i++)
            {
                KbContactEntry e = list[i];
                if (e == null) continue;
                if (!string.IsNullOrEmpty(norm.Id) && string.Equals(e.Id, norm.Id, StringComparison.OrdinalIgnoreCase))
                {
                    idx = i;
                    break;
                }
                string eMsg = NormalizeLookupKey(e.Messenger);
                bool sameMsg = normMsg.Length == 0 || eMsg.Length == 0 || string.Equals(normMsg, eMsg, StringComparison.Ordinal);
                if (sameMsg && normName.Length > 0 && string.Equals(NormalizeLookupKey(e.Name), normName, StringComparison.Ordinal))
                {
                    idx = i;
                    break;
                }
                if (sameMsg && !string.IsNullOrEmpty(norm.HandleOrChatName) && !string.IsNullOrEmpty(e.HandleOrChatName) &&
                    string.Equals(e.HandleOrChatName, norm.HandleOrChatName, StringComparison.OrdinalIgnoreCase))
                {
                    idx = i;
                    break;
                }
            }

            if (idx >= 0)
            {
                KbContactEntry existing = list[idx];
                existing.Aliases = UnionStrings(existing.Aliases, norm.Aliases, 16);
                if (!string.IsNullOrEmpty(norm.Messenger) && (!preserveExistingMetadata || string.IsNullOrEmpty(existing.Messenger)))
                {
                    existing.Messenger = norm.Messenger;
                }
                if (!string.IsNullOrEmpty(norm.AccountHint) && (!preserveExistingMetadata || string.IsNullOrEmpty(existing.AccountHint)))
                {
                    existing.AccountHint = norm.AccountHint;
                }
                if (!string.IsNullOrEmpty(norm.HandleOrChatName) && (!preserveExistingMetadata || string.IsNullOrEmpty(existing.HandleOrChatName)))
                {
                    existing.HandleOrChatName = norm.HandleOrChatName;
                }
                if (!string.IsNullOrEmpty(norm.Notes))
                {
                    if (string.IsNullOrEmpty(existing.Notes))
                    {
                        existing.Notes = norm.Notes;
                    }
                    else if (!preserveExistingMetadata && existing.Notes.IndexOf(norm.Notes, StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        existing.Notes = TruncateInline(existing.Notes + "; " + norm.Notes, 240);
                    }
                }
                return true;
            }

            if (string.IsNullOrEmpty(norm.Id))
            {
                norm.Id = GenerateUniquePrefixId("cnt_", list.Count, delegate(string cand)
                {
                    for (int i = 0; i < list.Count; i++)
                    {
                        if (list[i] != null && string.Equals(list[i].Id, cand, StringComparison.OrdinalIgnoreCase)) return true;
                    }
                    return false;
                });
            }
            list.Add(norm);
            return true;
        }

        private static KbAccountEntry MergeSingleAccount(List<KbAccountEntry> list, KbAccountEntry src)
        {
            if (src == null) return null;
            KbAccountEntry norm = NormalizeAccount(src);
            if (string.IsNullOrEmpty(norm.Alias) && string.IsNullOrEmpty(norm.Login) && norm.Services.Count == 0)
            {
                return null;
            }
            if (string.IsNullOrEmpty(norm.Alias))
            {
                norm.Alias = norm.Services.Count > 0 ? norm.Services[0] : norm.Login;
            }

            int idx = FindMatchingAccountIndex(list, norm);
            if (idx >= 0)
            {
                KbAccountEntry existing = list[idx];
                if (!string.IsNullOrEmpty(norm.Alias)) existing.Alias = norm.Alias;
                if (!string.IsNullOrEmpty(norm.Login)) existing.Login = norm.Login;
                existing.Services = UnionStrings(existing.Services, norm.Services, 16);
                if (!string.IsNullOrEmpty(norm.Notes))
                {
                    if (string.IsNullOrEmpty(existing.Notes))
                    {
                        existing.Notes = norm.Notes;
                    }
                    else if (existing.Notes.IndexOf(norm.Notes, StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        existing.Notes = TruncateInline(existing.Notes + "; " + norm.Notes, 240);
                    }
                }
                if (norm.HasPassword) existing.HasPassword = true;
                return existing;
            }

            if (string.IsNullOrEmpty(norm.Id))
            {
                norm.Id = GenerateUniqueAccountId(list);
            }
            list.Add(norm);
            return norm;
        }

        private static bool MergeSingleFact(List<KbFactEntry> list, KbFactEntry src)
        {
            if (src == null) return false;
            KbFactEntry norm = NormalizeFact(src);
            if (string.IsNullOrEmpty(norm.Key) && string.IsNullOrEmpty(norm.Value)) return false;
            if (string.IsNullOrEmpty(norm.Key)) norm.Key = DeriveFactKey(norm.Value);
            if (string.IsNullOrEmpty(norm.Value)) norm.Value = norm.Key;

            string normKey = NormalizeLookupKey(norm.Key);
            string normVal = NormalizeLookupKey(norm.Value);

            int idx = -1;
            for (int i = 0; i < list.Count; i++)
            {
                KbFactEntry e = list[i];
                if (e == null) continue;
                if (!string.IsNullOrEmpty(norm.Id) && string.Equals(e.Id, norm.Id, StringComparison.OrdinalIgnoreCase))
                {
                    idx = i;
                    break;
                }
                if (normKey.Length > 0 && string.Equals(NormalizeLookupKey(e.Key), normKey, StringComparison.Ordinal))
                {
                    idx = i;
                    break;
                }
                if (normVal.Length > 0 && string.Equals(NormalizeLookupKey(e.Value), normVal, StringComparison.Ordinal))
                {
                    idx = i;
                    break;
                }
            }

            if (idx >= 0)
            {
                KbFactEntry existing = list[idx];
                if (!string.IsNullOrEmpty(norm.Category) && norm.Category != "general")
                {
                    existing.Category = norm.Category;
                }
                existing.Value = norm.Value;
                existing.Tags = UnionStrings(existing.Tags, norm.Tags, 16);
                return true;
            }

            if (string.IsNullOrEmpty(norm.Id))
            {
                norm.Id = GenerateUniquePrefixId("fct_", list.Count, delegate(string cand)
                {
                    for (int i = 0; i < list.Count; i++)
                    {
                        if (list[i] != null && string.Equals(list[i].Id, cand, StringComparison.OrdinalIgnoreCase)) return true;
                    }
                    return false;
                });
            }
            list.Add(norm);
            return true;
        }

        private static int FindMatchingAccountIndex(List<KbAccountEntry> list, KbAccountEntry incoming)
        {
            string normAlias = NormalizeLookupKey(incoming.Alias);
            for (int i = 0; i < list.Count; i++)
            {
                KbAccountEntry e = list[i];
                if (e == null) continue;
                if (!string.IsNullOrEmpty(incoming.Id) && string.Equals(e.Id, incoming.Id, StringComparison.OrdinalIgnoreCase))
                {
                    return i;
                }
            }
            for (int i = 0; i < list.Count; i++)
            {
                KbAccountEntry e = list[i];
                if (e == null) continue;
                if (normAlias.Length > 0 && string.Equals(NormalizeLookupKey(e.Alias), normAlias, StringComparison.Ordinal))
                {
                    return i;
                }
                if (!string.IsNullOrEmpty(incoming.Login) && !string.IsNullOrEmpty(e.Login) &&
                    string.Equals(e.Login, incoming.Login, StringComparison.OrdinalIgnoreCase))
                {
                    if (incoming.Services.Count == 0 || e.Services.Count == 0 || HasAnyServiceOverlap(e.Services, incoming.Services))
                    {
                        return i;
                    }
                }
            }
            return -1;
        }

        private static KbAccountEntry ResolveAccountEntry(List<KbAccountEntry> accounts, string rawQuery, string normQuery)
        {
            // 1. Exact Id match
            for (int i = 0; i < accounts.Count; i++)
            {
                KbAccountEntry a = accounts[i];
                if (a != null && string.Equals(a.Id, rawQuery, StringComparison.OrdinalIgnoreCase))
                {
                    return a;
                }
            }
            // 2. Exact Alias match
            for (int i = 0; i < accounts.Count; i++)
            {
                KbAccountEntry a = accounts[i];
                if (a != null && string.Equals(NormalizeLookupKey(a.Alias), normQuery, StringComparison.Ordinal))
                {
                    return a;
                }
            }
            // 3. Exact Login match
            for (int i = 0; i < accounts.Count; i++)
            {
                KbAccountEntry a = accounts[i];
                if (a != null && string.Equals(a.Login, rawQuery, StringComparison.OrdinalIgnoreCase))
                {
                    return a;
                }
            }
            // 4. Exact Service name match
            for (int i = 0; i < accounts.Count; i++)
            {
                KbAccountEntry a = accounts[i];
                if (a == null || a.Services == null) continue;
                for (int s = 0; s < a.Services.Count; s++)
                {
                    if (string.Equals(NormalizeLookupKey(a.Services[s]), normQuery, StringComparison.Ordinal))
                    {
                        return a;
                    }
                }
            }
            // 5. Partial / token match across Alias + Services + Login
            List<string> qTokens = ExtractNormalizedTokens(normQuery, false);
            KbAccountEntry best = null;
            int bestScore = 0;
            for (int i = 0; i < accounts.Count; i++)
            {
                KbAccountEntry a = accounts[i];
                if (a == null) continue;
                string blob = NormalizeLookupKey(
                    (a.Alias ?? string.Empty) + " " +
                    string.Join(" ", a.Services != null ? a.Services.ToArray() : new string[0]) + " " +
                    (a.Login ?? string.Empty));
                if (blob.Length == 0) continue;

                int score = 0;
                if (normQuery.Length >= 3 && blob.IndexOf(normQuery, StringComparison.Ordinal) >= 0)
                {
                    score += 5;
                }
                for (int t = 0; t < qTokens.Count; t++)
                {
                    if (blob.IndexOf(qTokens[t], StringComparison.Ordinal) >= 0)
                    {
                        score += 2;
                    }
                }
                if (score > bestScore)
                {
                    bestScore = score;
                    best = a;
                }
            }
            return bestScore >= 2 ? best : null;
        }

        // =========================================================================
        // SEARCH & ALIAS INDEX BUILDER (PRECOMPUTED FOR < 2ms HOT PATH)
        // =========================================================================

        private static KbSearchIndex BuildSearchIndex(PersonalKbDocument doc)
        {
            var idx = new KbSearchIndex();
            idx.Docs = new List<IndexedKbDoc>(64);
            idx.DocFreq = new Dictionary<string, int>(StringComparer.Ordinal);
            idx.StemDocFreq = new Dictionary<string, int>(StringComparer.Ordinal);
            idx.ExactAliasMap = new Dictionary<string, KbAppResolution>(StringComparer.Ordinal);
            idx.InflectedAliasMap = new Dictionary<string, KbAppResolution>(StringComparer.Ordinal);
            idx.AliasCandidates = new List<AliasCandidate>(32);

            if (doc == null) return idx;

            int totalLen = 0;

            // Index Apps
            if (doc.Apps != null)
            {
                for (int i = 0; i < doc.Apps.Count; i++)
                {
                    KbAppEntry a = doc.Apps[i];
                    if (a == null) continue;

                    var res = new KbAppResolution();
                    res.Id = a.Id ?? string.Empty;
                    res.Name = a.Name ?? string.Empty;
                    res.Kind = NormalizeAppKind(a.Kind);
                    res.TargetPath = a.TargetPath ?? string.Empty;
                    res.WindowTitleHint = a.WindowTitleHint ?? string.Empty;
                    res.Notes = a.Notes ?? string.Empty;

                    RegisterAliasResolution(idx, res, a.Name, a.Aliases, false);

                    string text = BuildAppIndexText(a);
                    string line = FormatAppContextLine(a);
                    IndexedKbDoc d = CreateIndexedDoc("app", i, a.Id, a.Name, a.Aliases, text, line);
                    AddIndexedDoc(idx, d, ref totalLen);
                }
            }

            // Index Plugins
            if (doc.Plugins != null)
            {
                for (int i = 0; i < doc.Plugins.Count; i++)
                {
                    KbPluginScriptEntry pl = doc.Plugins[i];
                    if (pl == null) continue;

                    if (!string.IsNullOrWhiteSpace(pl.PathOrCommand))
                    {
                        var res = new KbAppResolution();
                        res.Id = pl.Id ?? string.Empty;
                        res.Name = pl.Name ?? string.Empty;
                        res.Kind = "plugin";
                        res.TargetPath = pl.PathOrCommand ?? string.Empty;
                        res.WindowTitleHint = pl.HarnessOrTool ?? string.Empty;
                        res.Notes = pl.Purpose ?? string.Empty;
                        RegisterAliasResolution(idx, res, pl.Name, pl.Aliases, true);
                    }

                    string text = BuildPluginIndexText(pl);
                    string line = FormatPluginContextLine(pl);
                    IndexedKbDoc d = CreateIndexedDoc("plugin", i, pl.Id, pl.Name, pl.Aliases, text, line);
                    AddIndexedDoc(idx, d, ref totalLen);
                }
            }

            // Index Contacts
            if (doc.Contacts != null)
            {
                for (int i = 0; i < doc.Contacts.Count; i++)
                {
                    KbContactEntry c = doc.Contacts[i];
                    if (c == null) continue;
                    string text = BuildContactIndexText(c);
                    string line = FormatContactContextLine(c);
                    IndexedKbDoc d = CreateIndexedDoc("contact", i, c.Id, c.Name, c.Aliases, text, line);
                    AddIndexedDoc(idx, d, ref totalLen);
                }
            }

            // Index Accounts (METADATA ONLY — ZERO PASSWORDS)
            if (doc.Accounts != null)
            {
                for (int i = 0; i < doc.Accounts.Count; i++)
                {
                    KbAccountEntry acc = doc.Accounts[i];
                    if (acc == null) continue;
                    string text = BuildAccountIndexText(acc);
                    string line = FormatAccountContextLine(acc);
                    IndexedKbDoc d = CreateIndexedDoc("account", i, acc.Id, acc.Alias, acc.Services, text, line);
                    AddIndexedDoc(idx, d, ref totalLen);
                }
            }

            // Index Facts
            if (doc.Facts != null)
            {
                for (int i = 0; i < doc.Facts.Count; i++)
                {
                    KbFactEntry f = doc.Facts[i];
                    if (f == null) continue;
                    string text = BuildFactIndexText(f);
                    string line = FormatFactContextLine(f);
                    IndexedKbDoc d = CreateIndexedDoc("fact", i, f.Id, f.Key, f.Tags, text, line);
                    AddIndexedDoc(idx, d, ref totalLen);
                }
            }

            idx.AvgDocLen = idx.Docs.Count > 0 ? (double)totalLen / (double)idx.Docs.Count : 8.0;
            return idx;
        }

        private static void RegisterAliasResolution(
            KbSearchIndex idx,
            KbAppResolution res,
            string primaryName,
            List<string> aliases,
            bool isPlugin)
        {
            var cand = new AliasCandidate();
            cand.Resolution = res;
            cand.NormName = NormalizeLookupKey(primaryName);
            cand.NormAliases = new List<string>();
            cand.TokenSet = new HashSet<string>(StringComparer.Ordinal);
            cand.IsPlugin = isPlugin;

            var allNames = new List<string>();
            if (!string.IsNullOrWhiteSpace(primaryName)) allNames.Add(primaryName);
            if (aliases != null)
            {
                for (int i = 0; i < aliases.Count; i++)
                {
                    if (!string.IsNullOrWhiteSpace(aliases[i])) allNames.Add(aliases[i]);
                }
            }

            for (int i = 0; i < allNames.Count; i++)
            {
                string norm = NormalizeLookupKey(allNames[i]);
                if (norm.Length == 0) continue;
                cand.NormAliases.Add(norm);

                if (!idx.ExactAliasMap.ContainsKey(norm))
                {
                    idx.ExactAliasMap[norm] = res;
                }

                string infl = NormalizeAliasWithInflections(norm);
                if (infl.Length > 0 && !idx.InflectedAliasMap.ContainsKey(infl))
                {
                    idx.InflectedAliasMap[infl] = res;
                }

                string ruEn = ApplyRuEnAppSynonyms(infl);
                if (ruEn.Length > 0 && !string.Equals(ruEn, infl, StringComparison.Ordinal) && !idx.InflectedAliasMap.ContainsKey(ruEn))
                {
                    idx.InflectedAliasMap[ruEn] = res;
                }

                List<string> toks = ExtractNormalizedTokens(ruEn, false);
                for (int t = 0; t < toks.Count; t++)
                {
                    cand.TokenSet.Add(toks[t]);
                }
            }

            List<string> nameTokens = ExtractNormalizedTokens(NormalizeAliasWithInflections(cand.NormName), false);
            cand.TrailingNumber = ExtractTrailingNumberToken(nameTokens);
            idx.AliasCandidates.Add(cand);
        }

        private static IndexedKbDoc CreateIndexedDoc(
            string category,
            int sourceIndex,
            string id,
            string primaryName,
            List<string> aliases,
            string indexText,
            string renderLine)
        {
            var d = new IndexedKbDoc();
            d.Category = category;
            d.SourceIndex = sourceIndex;
            d.Id = id ?? string.Empty;
            d.RenderLine = renderLine;
            d.PrimaryNorm = NormalizeLookupKey(primaryName);
            d.NormAliases = new List<string>();
            if (aliases != null)
            {
                for (int i = 0; i < aliases.Count; i++)
                {
                    string na = NormalizeLookupKey(aliases[i]);
                    if (na.Length > 0) d.NormAliases.Add(na);
                }
            }

            List<string> rawTokens = ExtractNormalizedTokens(NormalizeLookupKey(indexText), false);
            var tokens = new List<string>(rawTokens.Count + 4);
            for (int i = 0; i < rawTokens.Count; i++)
            {
                string rt = rawTokens[i];
                tokens.Add(rt);
                string normTok = NormalizeRussianAliasToken(rt);
                if (!string.Equals(normTok, rt, StringComparison.Ordinal))
                {
                    tokens.Add(normTok);
                }
                string mapped = MapRuToEnBrandToken(normTok);
                if (mapped.Length > 0 && !string.Equals(mapped, normTok, StringComparison.Ordinal))
                {
                    tokens.Add(mapped);
                }
            }

            d.TermFreqs = new Dictionary<string, int>(tokens.Count, StringComparer.Ordinal);
            d.StemmedTermFreqs = new Dictionary<string, int>(tokens.Count, StringComparer.Ordinal);
            d.UniqueTokens = new List<string>(tokens.Count);
            d.Prefix3Set = new HashSet<string>(StringComparer.Ordinal);
            d.DocLength = Math.Max(1, rawTokens.Count);

            for (int i = 0; i < tokens.Count; i++)
            {
                string tok = tokens[i];
                int cur;
                if (d.TermFreqs.TryGetValue(tok, out cur))
                {
                    d.TermFreqs[tok] = cur + 1;
                }
                else
                {
                    d.TermFreqs[tok] = 1;
                    d.UniqueTokens.Add(tok);
                    if (tok.Length >= 3)
                    {
                        d.Prefix3Set.Add(tok.Substring(0, 3));
                    }
                }

                string stem = StemRussianToken(tok);
                if (stem.Length >= 2)
                {
                    int scur;
                    if (d.StemmedTermFreqs.TryGetValue(stem, out scur))
                    {
                        d.StemmedTermFreqs[stem] = scur + 1;
                    }
                    else
                    {
                        d.StemmedTermFreqs[stem] = 1;
                    }
                }
            }
            return d;
        }

        private static void AddIndexedDoc(KbSearchIndex idx, IndexedKbDoc d, ref int totalLen)
        {
            idx.Docs.Add(d);
            totalLen += d.DocLength;
            for (int i = 0; i < d.UniqueTokens.Count; i++)
            {
                string tok = d.UniqueTokens[i];
                int df;
                if (idx.DocFreq.TryGetValue(tok, out df))
                {
                    idx.DocFreq[tok] = df + 1;
                }
                else
                {
                    idx.DocFreq[tok] = 1;
                }
            }
            foreach (KeyValuePair<string, int> kv in d.StemmedTermFreqs)
            {
                int sdf;
                if (idx.StemDocFreq.TryGetValue(kv.Key, out sdf))
                {
                    idx.StemDocFreq[kv.Key] = sdf + 1;
                }
                else
                {
                    idx.StemDocFreq[kv.Key] = 1;
                }
            }
        }

        private static double ScoreTokenAgainstDoc(
            string qTok,
            IndexedKbDoc doc,
            Dictionary<string, int> docFreq,
            Dictionary<string, int> stemDocFreq,
            int totalDocs,
            double avgDl,
            double k1,
            double b,
            double weight)
        {
            if (string.IsNullOrEmpty(qTok) || doc.DocLength == 0) return 0.0;

            int tf;
            if (doc.TermFreqs.TryGetValue(qTok, out tf))
            {
                int df;
                if (!docFreq.TryGetValue(qTok, out df)) df = 1;
                double idf = Math.Log(1.0 + (((double)totalDocs - (double)df + 0.5) / ((double)df + 0.5)));
                double denom = (double)tf + k1 * (1.0 - b + b * ((double)doc.DocLength / avgDl));
                return weight * idf * (((double)tf * (k1 + 1.0)) / denom);
            }

            // O(1) Russian case-ending stem match (handles 3-4 char short names like Ване->Ваня, Ане->Аня, Диме->Дима, Саше->Саша, Кириллу->Кирилл)
            string qStem = StemRussianToken(qTok);
            if (qStem.Length >= 2)
            {
                int stf;
                if (doc.StemmedTermFreqs.TryGetValue(qStem, out stf))
                {
                    int sdf;
                    if (!stemDocFreq.TryGetValue(qStem, out sdf)) sdf = 1;
                    double idf = Math.Log(1.0 + (((double)totalDocs - (double)sdf + 0.5) / ((double)sdf + 0.5)));
                    double denom = (double)stf + k1 * (1.0 - b + b * ((double)doc.DocLength / avgDl));
                    return weight * 0.92 * idf * (((double)stf * (k1 + 1.0)) / denom);
                }
            }

            // Prefix fallback for longer irregular inflections (O(1) Prefix3Set fast-reject eliminates O(Q*D*T) scans at 100+ docs)
            if (qTok.Length >= 4 && doc.Prefix3Set != null && doc.Prefix3Set.Contains(qTok.Substring(0, 3)))
            {
                for (int i = 0; i < doc.UniqueTokens.Count; i++)
                {
                    string dt = doc.UniqueTokens[i];
                    if (dt.Length < 3) continue;
                    int minLen = Math.Min(qTok.Length, dt.Length);
                    if (Math.Abs(qTok.Length - dt.Length) > 3) continue;
                    int prefixLen = minLen >= 6 ? 5 : (minLen >= 5 ? 4 : 3);
                    if (prefixLen >= 3 && minLen >= prefixLen &&
                        string.Compare(qTok, 0, dt, 0, prefixLen, StringComparison.Ordinal) == 0)
                    {
                        int df;
                        if (!docFreq.TryGetValue(dt, out df)) df = 1;
                        double idf = Math.Log(1.0 + (((double)totalDocs - (double)df + 0.5) / ((double)df + 0.5)));
                        return weight * 0.68 * idf;
                    }
                }
            }
            return 0.0;
        }

        private static string BuildCompactProfileLine(KbProfileSummary p, int maxLen)
        {
            var parts = new List<string>(5);
            if (!string.IsNullOrEmpty(p.OwnerName)) parts.Add(p.OwnerName);
            if (!string.IsNullOrEmpty(p.Role)) parts.Add(p.Role);
            if (!string.IsNullOrEmpty(p.WorkStyle)) parts.Add(p.WorkStyle);
            if (!string.IsNullOrEmpty(p.Languages)) parts.Add("lang=" + p.Languages);
            if (!string.IsNullOrEmpty(p.Notes)) parts.Add(p.Notes);
            if (parts.Count == 0) return string.Empty;
            return TruncateInline("Profile: " + string.Join(" | ", parts.ToArray()), Math.Max(48, maxLen));
        }

        private static string BuildAppIndexText(KbAppEntry a)
        {
            return (a.Name ?? string.Empty) + " " +
                string.Join(" ", a.Aliases != null ? a.Aliases.ToArray() : new string[0]) + " " +
                (a.Kind ?? string.Empty) + " " +
                (a.WindowTitleHint ?? string.Empty) + " " +
                (a.Notes ?? string.Empty);
        }

        private static string FormatAppContextLine(KbAppEntry a)
        {
            var sb = new StringBuilder(140);
            sb.Append("- App: ").Append(TruncateInline(a.Name, 40));
            if (!string.IsNullOrEmpty(a.Kind) && a.Kind != "app")
            {
                sb.Append(" [").Append(a.Kind).Append(']');
            }
            if (a.Aliases != null && a.Aliases.Count > 0)
            {
                sb.Append(" aliases=").Append(TruncateInline(string.Join(",", a.Aliases.ToArray()), 48));
            }
            if (!string.IsNullOrEmpty(a.TargetPath))
            {
                sb.Append(" path=").Append(TruncateInline(a.TargetPath, 80));
            }
            if (!string.IsNullOrEmpty(a.WindowTitleHint))
            {
                sb.Append(" win=").Append(TruncateInline(a.WindowTitleHint, 36));
            }
            if (!string.IsNullOrEmpty(a.Notes))
            {
                sb.Append(" (").Append(TruncateInline(a.Notes, 56)).Append(')');
            }
            return sb.ToString();
        }

        private static string BuildPluginIndexText(KbPluginScriptEntry pl)
        {
            return (pl.Name ?? string.Empty) + " " +
                string.Join(" ", pl.Aliases != null ? pl.Aliases.ToArray() : new string[0]) + " " +
                (pl.HarnessOrTool ?? string.Empty) + " " +
                (pl.HowToOpen ?? string.Empty) + " " +
                (pl.Purpose ?? string.Empty);
        }

        private static string FormatPluginContextLine(KbPluginScriptEntry pl)
        {
            var sb = new StringBuilder(140);
            sb.Append("- Plugin: ").Append(TruncateInline(pl.Name, 40));
            if (!string.IsNullOrEmpty(pl.HarnessOrTool))
            {
                sb.Append(" [").Append(TruncateInline(pl.HarnessOrTool, 28)).Append(']');
            }
            if (!string.IsNullOrEmpty(pl.HowToOpen))
            {
                sb.Append(" open=").Append(TruncateInline(pl.HowToOpen, 48));
            }
            if (!string.IsNullOrEmpty(pl.PathOrCommand))
            {
                sb.Append(" cmd=").Append(TruncateInline(pl.PathOrCommand, 64));
            }
            if (!string.IsNullOrEmpty(pl.Purpose))
            {
                sb.Append(" (").Append(TruncateInline(pl.Purpose, 56)).Append(')');
            }
            return sb.ToString();
        }

        private static string BuildContactIndexText(KbContactEntry c)
        {
            return (c.Name ?? string.Empty) + " " +
                string.Join(" ", c.Aliases != null ? c.Aliases.ToArray() : new string[0]) + " " +
                (c.Messenger ?? string.Empty) + " " +
                (c.AccountHint ?? string.Empty) + " " +
                (c.HandleOrChatName ?? string.Empty) + " " +
                (c.Notes ?? string.Empty);
        }

        private static string FormatContactContextLine(KbContactEntry c)
        {
            var sb = new StringBuilder(140);
            sb.Append("- Contact: ").Append(TruncateInline(c.Name, 36));
            if (!string.IsNullOrEmpty(c.Messenger))
            {
                sb.Append(" [").Append(TruncateInline(c.Messenger, 24)).Append(']');
            }
            if (!string.IsNullOrEmpty(c.HandleOrChatName))
            {
                sb.Append(" chat=").Append(TruncateInline(c.HandleOrChatName, 40));
            }
            if (!string.IsNullOrEmpty(c.AccountHint))
            {
                sb.Append(" acc=").Append(TruncateInline(c.AccountHint, 36));
            }
            if (!string.IsNullOrEmpty(c.Notes))
            {
                sb.Append(" (").Append(TruncateInline(c.Notes, 48)).Append(')');
            }
            return sb.ToString();
        }

        private static string BuildAccountIndexText(KbAccountEntry acc)
        {
            return (acc.Alias ?? string.Empty) + " " +
                string.Join(" ", acc.Services != null ? acc.Services.ToArray() : new string[0]) + " " +
                (acc.Login ?? string.Empty) + " " +
                (acc.Notes ?? string.Empty);
        }

        private static string FormatAccountContextLine(KbAccountEntry acc)
        {
            // STRICT ZERO-PASSWORD FORMAT: metadata only
            var sb = new StringBuilder(140);
            sb.Append("- account_id=").Append(acc.Id ?? string.Empty);
            if (!string.IsNullOrEmpty(acc.Alias))
            {
                sb.Append(" alias=").Append(TruncateInline(acc.Alias, 36));
            }
            if (acc.Services != null && acc.Services.Count > 0)
            {
                sb.Append(" services=").Append(TruncateInline(string.Join(",", acc.Services.ToArray()), 44));
            }
            if (!string.IsNullOrEmpty(acc.Login))
            {
                sb.Append(" login=").Append(TruncateInline(acc.Login, 48));
            }
            sb.Append(" has_password=").Append(acc.HasPassword ? "true" : "false");
            if (!string.IsNullOrEmpty(acc.Notes))
            {
                sb.Append(" (").Append(TruncateInline(acc.Notes, 40)).Append(')');
            }
            return sb.ToString();
        }

        private static string BuildFactIndexText(KbFactEntry f)
        {
            return (f.Category ?? string.Empty) + " " +
                (f.Key ?? string.Empty) + " " +
                (f.Value ?? string.Empty) + " " +
                string.Join(" ", f.Tags != null ? f.Tags.ToArray() : new string[0]);
        }

        private static string FormatFactContextLine(KbFactEntry f)
        {
            var sb = new StringBuilder(120);
            sb.Append("- [").Append(string.IsNullOrEmpty(f.Category) ? "fact" : f.Category).Append("] ");
            if (!string.IsNullOrEmpty(f.Key) && !string.Equals(f.Key, f.Value, StringComparison.OrdinalIgnoreCase))
            {
                sb.Append(TruncateInline(f.Key, 36)).Append(": ");
            }
            sb.Append(TruncateInline(f.Value, 110));
            return sb.ToString();
        }

        // =========================================================================
        // PC ENVIRONMENT AUTO-SCANNER HELPERS
        // =========================================================================

        private static void ScanKnownBrowsers(
            List<KbAppEntry> dest,
            HashSet<string> seenNames,
            HashSet<string> seenPaths)
        {
            KnownBrowserSpec[] specs = BuildKnownBrowserSpecs();
            for (int i = 0; i < specs.Length && dest.Count < MaxScannedApps; i++)
            {
                KnownBrowserSpec spec = specs[i];
                string foundExe = null;

                for (int r = 0; r < spec.Roots.Length && foundExe == null; r++)
                {
                    string rootDir = string.Empty;
                    try { rootDir = Environment.GetFolderPath(spec.Roots[r]); } catch { }
                    if (string.IsNullOrEmpty(rootDir)) continue;

                    for (int p = 0; p < spec.RelativePaths.Length; p++)
                    {
                        string candidate = Path.Combine(rootDir, spec.RelativePaths[p]);
                        try
                        {
                            if (File.Exists(candidate) && !SecurityPolicy.IsReparsePointPath(candidate))
                            {
                                foundExe = candidate;
                                break;
                            }
                        }
                        catch { }
                    }
                }

                if (string.IsNullOrEmpty(foundExe)) continue;
                if (!seenPaths.Add(foundExe)) continue;

                string normName = NormalizeLookupKey(spec.Name);
                seenNames.Add(normName);

                var entry = new KbAppEntry();
                entry.Name = spec.Name;
                entry.Kind = "browser";
                entry.TargetPath = foundExe;
                entry.WindowTitleHint = spec.WindowTitleHint;
                entry.Aliases = new List<string>(spec.Aliases);
                dest.Add(entry);
            }
        }

        private static KnownBrowserSpec[] BuildKnownBrowserSpecs()
        {
            var pfRoots = new Environment.SpecialFolder[]
            {
                Environment.SpecialFolder.ProgramFiles,
                Environment.SpecialFolder.ProgramFilesX86,
                Environment.SpecialFolder.LocalApplicationData
            };
            var localOnly = new Environment.SpecialFolder[]
            {
                Environment.SpecialFolder.LocalApplicationData
            };

            return new KnownBrowserSpec[]
            {
                CreateBrowserSpec("Opera GX", new string[] { "opera gx", "опера gx", "опера", "оперу", "opera" }, "Opera",
                    localOnly, new string[] { @"Programs\Opera GX\opera.exe", @"Programs\Opera GX\launcher.exe" }),
                CreateBrowserSpec("Opera", new string[] { "opera", "опера", "оперу" }, "Opera",
                    localOnly, new string[] { @"Programs\Opera\opera.exe", @"Programs\Opera\launcher.exe" }),
                CreateBrowserSpec("Google Chrome", new string[] { "chrome", "google chrome", "хром", "гугл хром" }, "Google Chrome",
                    pfRoots, new string[] { @"Google\Chrome\Application\chrome.exe" }),
                CreateBrowserSpec("Microsoft Edge", new string[] { "edge", "microsoft edge", "эдж" }, "Edge",
                    pfRoots, new string[] { @"Microsoft\Edge\Application\msedge.exe" }),
                CreateBrowserSpec("Mozilla Firefox", new string[] { "firefox", "фаерфокс", "лиса" }, "Firefox",
                    pfRoots, new string[] { @"Mozilla Firefox\firefox.exe" }),
                CreateBrowserSpec("Brave", new string[] { "brave", "брейв" }, "Brave",
                    pfRoots, new string[] { @"BraveSoftware\Brave-Browser\Application\brave.exe" }),
                CreateBrowserSpec("Vivaldi", new string[] { "vivaldi", "вивальди" }, "Vivaldi",
                    pfRoots, new string[] { @"Vivaldi\Application\vivaldi.exe" }),
                CreateBrowserSpec("Yandex Browser", new string[] { "yandex", "яндекс", "яндекс браузер" }, "Yandex",
                    localOnly, new string[] { @"Yandex\YandexBrowser\Application\browser.exe" })
            };
        }

        private static KnownBrowserSpec CreateBrowserSpec(
            string name,
            string[] aliases,
            string winHint,
            Environment.SpecialFolder[] roots,
            string[] relPaths)
        {
            var s = new KnownBrowserSpec();
            s.Name = name;
            s.Aliases = aliases;
            s.WindowTitleHint = winHint;
            s.Roots = roots;
            s.RelativePaths = relPaths;
            return s;
        }

        private static void ScanShortcutFolder(
            string dirPath,
            int depth,
            int maxDepth,
            List<KbAppEntry> dest,
            HashSet<string> seenNames,
            HashSet<string> seenPaths)
        {
            if (string.IsNullOrWhiteSpace(dirPath) || dest.Count >= MaxScannedApps) return;
            try
            {
                if (!Directory.Exists(dirPath) || SecurityPolicy.IsReparsePointPath(dirPath)) return;

                string[] files = Directory.GetFiles(dirPath, "*.lnk");
                for (int i = 0; i < files.Length && dest.Count < MaxScannedApps; i++)
                {
                    string lnk = files[i];
                    if (string.IsNullOrEmpty(lnk) || SecurityPolicy.IsReparsePointPath(lnk)) continue;

                    string displayName = Path.GetFileNameWithoutExtension(lnk);
                    if (string.IsNullOrWhiteSpace(displayName)) continue;
                    displayName = displayName.Trim();
                    if (IsIgnoredShortcutName(displayName)) continue;

                    string normName = NormalizeLookupKey(displayName);
                    if (normName.Length < 2) continue;
                    if (!seenPaths.Add(lnk)) continue;
                    if (!seenNames.Add(normName)) continue;

                    KbAppEntry entry = BuildDiscoveredAppEntry(displayName, lnk, string.Empty);
                    dest.Add(entry);
                }

                if (depth < maxDepth)
                {
                    string[] subDirs = Directory.GetDirectories(dirPath);
                    for (int i = 0; i < subDirs.Length && dest.Count < MaxScannedApps; i++)
                    {
                        string sub = subDirs[i];
                        string subName = Path.GetFileName(sub);
                        if (!string.IsNullOrEmpty(subName) && IsIgnoredShortcutName(subName)) continue;
                        ScanShortcutFolder(sub, depth + 1, maxDepth, dest, seenNames, seenPaths);
                    }
                }
            }
            catch { }
        }

        private static void ScanRunningVisibleWindows(
            List<KbAppEntry> dest,
            HashSet<string> seenNames)
        {
            string summary = string.Empty;
            try
            {
                summary = ScreenAndUia.ListVisibleWindowsSummary();
            }
            catch { }

            if (string.IsNullOrWhiteSpace(summary) || summary.StartsWith("(no ", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            string[] lines = summary.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < lines.Length && dest.Count < MaxScannedApps; i++)
            {
                Match m;
                try
                {
                    m = VisibleWindowLineRegex.Match(lines[i]);
                }
                catch
                {
                    continue;
                }
                if (!m.Success) continue;

                string proc = m.Groups[1].Value.Trim();
                string title = m.Groups[2].Value.Trim();
                string winKind = m.Groups[3].Value.Trim();
                if (!string.Equals(winKind, "MAIN", StringComparison.OrdinalIgnoreCase)) continue;
                if (string.IsNullOrWhiteSpace(proc) || IgnoredScanProcesses.Contains(proc)) continue;

                string friendlyName = DeriveFriendlyAppNameFromWindow(proc, title);
                string normName = NormalizeLookupKey(friendlyName);
                if (normName.Length < 2 || !seenNames.Add(normName)) continue;

                KbAppEntry entry = BuildDiscoveredAppEntry(friendlyName, string.Empty, ExtractStableWindowHint(proc, title));
                if (!string.Equals(proc, friendlyName, StringComparison.OrdinalIgnoreCase))
                {
                    entry.Aliases = UnionStrings(entry.Aliases, new List<string>(new string[] { proc }), 16);
                }
                dest.Add(entry);
            }
        }

        private static KbAppEntry BuildDiscoveredAppEntry(string displayName, string targetPath, string winTitleHint)
        {
            var entry = new KbAppEntry();
            entry.Name = CleanField(displayName, 100);
            entry.TargetPath = CleanField(targetPath, 320);
            entry.WindowTitleHint = CleanField(winTitleHint, 100);
            entry.Kind = InferAppKind(entry.Name, entry.TargetPath);

            var aliases = new List<string>();
            string normName = NormalizeLookupKey(entry.Name);
            bool isCompanion = HasCompanionAppSuffix(normName);

            if (!isCompanion)
            {
                for (int i = 0; i < WellKnownAliasRules.Length; i++)
                {
                    WellKnownAppAliasRule rule = WellKnownAliasRules[i];
                    if (!MatchesRuleTokenBounded(normName, rule.MatchToken))
                    {
                        continue;
                    }

                    // Avoid giving generic primary aliases to numbered clones
                    if (entry.Kind != "clone")
                    {
                        for (int a = 0; a < rule.Aliases.Length; a++)
                        {
                            aliases.Add(rule.Aliases[a]);
                        }
                    }
                    if (entry.Kind == "app" && !string.IsNullOrEmpty(rule.Kind))
                    {
                        entry.Kind = rule.Kind;
                    }
                    if (string.IsNullOrEmpty(entry.WindowTitleHint) && !string.IsNullOrEmpty(rule.WindowTitleHint))
                    {
                        entry.WindowTitleHint = rule.WindowTitleHint;
                    }
                    break;
                }
            }

            if (string.IsNullOrEmpty(entry.WindowTitleHint))
            {
                entry.WindowTitleHint = entry.Name;
            }

            entry.Aliases = CleanStringList(aliases, 16, 64);
            return entry;
        }

        private static string InferAppKind(string name, string targetPath)
        {
            string lowName = (name ?? string.Empty).ToLowerInvariant();
            string lowPath = (targetPath ?? string.Empty).ToLowerInvariant();

            if (lowPath.StartsWith("http://", StringComparison.Ordinal) || lowPath.StartsWith("https://", StringComparison.Ordinal))
            {
                return "url";
            }

            try
            {
                if (CloneNameRegex.IsMatch(lowName))
                {
                    return "clone";
                }
            }
            catch { }

            for (int i = 0; i < BrowserKeywords.Length; i++)
            {
                if (lowName.IndexOf(BrowserKeywords[i], StringComparison.Ordinal) >= 0)
                {
                    return "browser";
                }
            }
            for (int i = 0; i < HarnessKeywords.Length; i++)
            {
                if (lowName.IndexOf(HarnessKeywords[i], StringComparison.Ordinal) >= 0)
                {
                    return "harness";
                }
            }
            return "app";
        }

        private static bool IsIgnoredShortcutName(string name)
        {
            string low = (name ?? string.Empty).Trim().ToLowerInvariant();
            if (low.Length < 2) return true;
            for (int i = 0; i < IgnoredShortcutFragments.Length; i++)
            {
                if (low.IndexOf(IgnoredShortcutFragments[i], StringComparison.Ordinal) >= 0)
                {
                    return true;
                }
            }
            return false;
        }

        private static string DeriveFriendlyAppNameFromWindow(string proc, string title)
        {
            string lowProc = proc.ToLowerInvariant();
            if (lowProc == "code") return "Visual Studio Code";
            if (lowProc == "msedge") return "Microsoft Edge";
            if (lowProc == "chrome") return "Google Chrome";
            if (lowProc == "firefox") return "Mozilla Firefox";
            if (lowProc == "windowsterminal") return "Windows Terminal";

            // For Electron/clone apps, prefer trailing app segment from title when clean
            if (!string.IsNullOrEmpty(title))
            {
                int sepIdx = title.LastIndexOf(" - ", StringComparison.Ordinal);
                if (sepIdx > 0 && sepIdx + 3 < title.Length)
                {
                    string tail = title.Substring(sepIdx + 3).Trim();
                    if (tail.Length >= 2 && tail.Length <= 40)
                    {
                        return tail;
                    }
                }
            }
            return proc;
        }

        private static string ExtractStableWindowHint(string proc, string title)
        {
            if (!string.IsNullOrEmpty(title))
            {
                int sepIdx = title.LastIndexOf(" - ", StringComparison.Ordinal);
                if (sepIdx > 0 && sepIdx + 3 < title.Length)
                {
                    string tail = title.Substring(sepIdx + 3).Trim();
                    if (tail.Length >= 2 && tail.Length <= 48)
                    {
                        return tail;
                    }
                }
                if (title.Length <= 48) return title;
            }
            return proc;
        }

        // =========================================================================
        // HEURISTIC QUICK-FACT PARSERS
        // =========================================================================

        private static KbAccountEntry BuildHeuristicAccountFromText(string sanitized)
        {
            var acc = new KbAccountEntry();
            string cleaned = StripVaultRefTokens(sanitized);

            try
            {
                Match em = EmailExtractRegex.Match(cleaned);
                if (em.Success)
                {
                    acc.Login = em.Value.Trim();
                }
            }
            catch { }

            string low = cleaned.ToLowerInvariant();
            string[] knownServices = new string[]
            {
                "github", "gitlab", "gmail", "google", "yandex", "яндекс", "mail.ru", "outlook",
                "telegram", "телеграм", "openai", "claude", "anthropic", "discord", "slack",
                "notion", "figma", "steam", "vk", "вк", "cloudflare", "aws", "azure", "vercel"
            };
            for (int i = 0; i < knownServices.Length; i++)
            {
                if (low.IndexOf(knownServices[i], StringComparison.Ordinal) >= 0)
                {
                    acc.Services.Add(knownServices[i]);
                }
            }

            if (acc.Services.Count > 0)
            {
                acc.Alias = acc.Services[0];
            }
            else if (!string.IsNullOrEmpty(acc.Login))
            {
                acc.Alias = acc.Login;
            }
            else
            {
                acc.Alias = DeriveFactKey(cleaned);
            }

            acc.Notes = TruncateInline(cleaned, 180);
            return acc;
        }

        private static KbContactEntry TryParseHeuristicContact(string text)
        {
            string low = text.ToLowerInvariant();
            string messenger = DetectMessengerKeyword(low);
            bool hasContactCue = low.IndexOf("контакт", StringComparison.Ordinal) >= 0 ||
                                 low.IndexOf("пиши ", StringComparison.Ordinal) >= 0 ||
                                 low.IndexOf("напиши ", StringComparison.Ordinal) >= 0 ||
                                 low.IndexOf("чат ", StringComparison.Ordinal) >= 0 ||
                                 low.IndexOf("коллег", StringComparison.Ordinal) >= 0 ||
                                 low.IndexOf("дизайнер", StringComparison.Ordinal) >= 0 ||
                                 low.IndexOf("менеджер", StringComparison.Ordinal) >= 0 ||
                                 low.IndexOf("разработчик", StringComparison.Ordinal) >= 0 ||
                                 low.IndexOf("contact", StringComparison.Ordinal) >= 0;

            string handle = string.Empty;
            try
            {
                Match hm = HandleExtractRegex.Match(text);
                if (hm.Success) handle = hm.Value;
            }
            catch { }

            string naturalName = string.Empty;
            if (!string.IsNullOrEmpty(messenger) && !hasContactCue && string.IsNullOrEmpty(handle))
            {
                naturalName = TryExtractLeadingPersonNameInMessenger(text, messenger);
            }

            if (string.IsNullOrEmpty(handle) &&
                string.IsNullOrEmpty(naturalName) &&
                !(hasContactCue && !string.IsNullOrEmpty(messenger)))
            {
                return null;
            }

            var c = new KbContactEntry();
            c.Messenger = messenger;
            c.HandleOrChatName = handle;
            c.AccountHint = ExtractMessengerAccountHint(text);
            c.Notes = TruncateInline(text, 200);

            // Extract contact name (natural leading name, first capitalized word, or text before dash/messenger)
            string name = !string.IsNullOrEmpty(naturalName)
                ? naturalName
                : ExtractContactNameHeuristic(text, handle, messenger);
            c.Name = string.IsNullOrEmpty(name) ? (!string.IsNullOrEmpty(handle) ? handle : DeriveFactKey(text)) : name;
            return c;
        }

        private static string TryExtractLeadingPersonNameInMessenger(string text, string messenger)
        {
            if (string.IsNullOrWhiteSpace(text) || string.IsNullOrEmpty(messenger)) return string.Empty;
            string work = text.Trim();
            string[] leadStrips = new string[] { "что ", "что, ", "у меня ", "наш ", "мой ", "моя " };
            for (int i = 0; i < leadStrips.Length; i++)
            {
                if (work.StartsWith(leadStrips[i], StringComparison.OrdinalIgnoreCase))
                {
                    work = work.Substring(leadStrips[i].Length).Trim();
                }
            }

            string[] words = work.Split(new char[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length < 3) return string.Empty;

            string first = words[0].Trim(',', '.', ':', ';', '—', '-');
            if (first.Length < 2 || first.Length > 24 || !char.IsUpper(first[0])) return string.Empty;

            string firstLow = first.ToLowerInvariant();
            string[] nonPersonStarters = new string[]
            {
                "я", "мы", "мой", "моя", "мое", "моё", "мои", "мне", "меня", "наш", "наша", "основной",
                "рабочий", "личный", "предпочитаю", "использую", "работаю", "открой", "запусти", "всегда",
                "telegram", "телеграм", "whatsapp", "ватсап", "discord", "дискорд", "slack", "слак", "vk"
            };
            for (int i = 0; i < nonPersonStarters.Length; i++)
            {
                if (string.Equals(firstLow, nonPersonStarters[i], StringComparison.Ordinal)) return string.Empty;
            }

            // Must have preposition ("в"/"во"/"через"/"на"/"из"/"—") shortly after the name leading into messenger mention
            int checkMax = Math.Min(words.Length, 4);
            bool hasLocPrep = false;
            for (int i = 1; i < checkMax; i++)
            {
                string w = words[i].Trim(',', '.', ':', ';').ToLowerInvariant();
                if (w == "в" || w == "во" || w == "через" || w == "на" || w == "из" || w == "—" || w == "-" || w == "in" || w == "on")
                {
                    hasLocPrep = true;
                    break;
                }
            }
            if (!hasLocPrep) return string.Empty;

            // Optional surname if 2nd word is also capitalized and not messenger
            string second = words[1].Trim(',', '.', ':', ';', '—', '-');
            if (second.Length >= 2 && char.IsUpper(second[0]) &&
                !string.Equals(second, messenger, StringComparison.OrdinalIgnoreCase) &&
                DetectMessengerKeyword(second.ToLowerInvariant()).Length == 0)
            {
                return first + " " + second;
            }
            return first;
        }

        private static string ExtractMessengerAccountHint(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return string.Empty;
            string low = text.ToLowerInvariant().Replace('ё', 'е');
            if (low.IndexOf("втором аккаунт", StringComparison.Ordinal) >= 0 || low.IndexOf("второй аккаунт", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("2 аккаунт", StringComparison.Ordinal) >= 0 || low.IndexOf("втором телег", StringComparison.Ordinal) >= 0)
                return "второй аккаунт";
            if (low.IndexOf("первом аккаунт", StringComparison.Ordinal) >= 0 || low.IndexOf("первый аккаунт", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("1 аккаунт", StringComparison.Ordinal) >= 0)
                return "первый аккаунт";
            if (low.IndexOf("третьем аккаунт", StringComparison.Ordinal) >= 0 || low.IndexOf("третий аккаунт", StringComparison.Ordinal) >= 0)
                return "третий аккаунт";
            if (low.IndexOf("рабочем аккаунт", StringComparison.Ordinal) >= 0 || low.IndexOf("рабочий аккаунт", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("рабочем телег", StringComparison.Ordinal) >= 0)
                return "рабочий аккаунт";
            if (low.IndexOf("личном аккаунт", StringComparison.Ordinal) >= 0 || low.IndexOf("личный аккаунт", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("личном телег", StringComparison.Ordinal) >= 0)
                return "личный аккаунт";
            if (low.IndexOf("основном аккаунт", StringComparison.Ordinal) >= 0 || low.IndexOf("основной аккаунт", StringComparison.Ordinal) >= 0)
                return "основной аккаунт";
            return string.Empty;
        }

        private static List<KeyValuePair<string, string>> FindOrderedVaultRefsInText(
            string sanitized,
            Dictionary<string, string> extractedSecrets)
        {
            var found = new List<KeyValuePair<string, string>>();
            if (string.IsNullOrEmpty(sanitized) || extractedSecrets == null || extractedSecrets.Count == 0)
            {
                return found;
            }

            var positioned = new List<KeyValuePair<int, KeyValuePair<string, string>>>();
            foreach (KeyValuePair<string, string> kv in extractedSecrets)
            {
                if (string.IsNullOrEmpty(kv.Value)) continue;
                int pos = sanitized.IndexOf(kv.Key, StringComparison.OrdinalIgnoreCase);
                positioned.Add(new KeyValuePair<int, KeyValuePair<string, string>>(pos >= 0 ? pos : int.MaxValue, kv));
            }
            positioned.Sort(delegate(KeyValuePair<int, KeyValuePair<string, string>> a, KeyValuePair<int, KeyValuePair<string, string>> b)
            {
                return a.Key.CompareTo(b.Key);
            });
            for (int i = 0; i < positioned.Count; i++)
            {
                found.Add(positioned[i].Value);
            }
            return found;
        }

        private static List<string> SegmentMultiSecretClauses(
            string sanitized,
            List<KeyValuePair<string, string>> orderedRefs)
        {
            var clauses = new List<string>(orderedRefs.Count);
            int cursor = 0;
            for (int i = 0; i < orderedRefs.Count; i++)
            {
                string tok = orderedRefs[i].Key;
                int pos = sanitized.IndexOf(tok, cursor, StringComparison.OrdinalIgnoreCase);
                if (pos < 0)
                {
                    clauses.Add(sanitized);
                    continue;
                }
                int end = pos + tok.Length;
                string rawClause = sanitized.Substring(cursor, end - cursor).Trim();
                rawClause = TrimLeadingClauseConjunction(rawClause);
                clauses.Add(rawClause);
                cursor = end;
            }
            return clauses;
        }

        private static string TrimLeadingClauseConjunction(string clause)
        {
            if (string.IsNullOrWhiteSpace(clause)) return string.Empty;
            string s = clause.TrimStart(',', ';', '.', ' ', '\t', '—', '-');
            string[] conjs = new string[] { "и ", "а ", "а также ", "также ", "плюс ", "and ", "also ", "plus " };
            for (int i = 0; i < conjs.Length; i++)
            {
                if (s.StartsWith(conjs[i], StringComparison.OrdinalIgnoreCase))
                {
                    s = s.Substring(conjs[i].Length).TrimStart();
                    break;
                }
            }
            return s;
        }

        private static string DetectMessengerKeyword(string low)
        {
            if (low.IndexOf("telegram", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("телеграм", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("телег", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("в тг", StringComparison.Ordinal) >= 0) return "Telegram";
            if (low.IndexOf("whatsapp", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("ватсап", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("вотсап", StringComparison.Ordinal) >= 0) return "WhatsApp";
            if (low.IndexOf("discord", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("дискорд", StringComparison.Ordinal) >= 0) return "Discord";
            if (low.IndexOf("slack", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("слак", StringComparison.Ordinal) >= 0) return "Slack";
            if (low.IndexOf("вконтакте", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("в вк", StringComparison.Ordinal) >= 0) return "VK";
            return string.Empty;
        }

        private static string ExtractContactNameHeuristic(string text, string handle, string messenger)
        {
            string work = text;
            if (!string.IsNullOrEmpty(handle)) work = work.Replace(handle, " ");

            string[] stripPrefixes = new string[] { "контакт:", "контакт ", "пиши ", "чат с ", "contact:", "contact " };
            for (int i = 0; i < stripPrefixes.Length; i++)
            {
                if (work.StartsWith(stripPrefixes[i], StringComparison.OrdinalIgnoreCase))
                {
                    work = work.Substring(stripPrefixes[i].Length).Trim();
                }
            }

            int cut = work.IndexOfAny(new char[] { '—', '-', ':', ',', '(' });
            if (cut > 1 && cut <= 48)
            {
                string left = work.Substring(0, cut).Trim();
                if (left.Length >= 2) return left;
            }

            string[] words = work.Split(new char[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < words.Length; i++)
            {
                string w = words[i].Trim(',', '.', ':', ';');
                if (w.Length >= 2 && char.IsUpper(w[0]))
                {
                    if (!string.IsNullOrEmpty(messenger) && string.Equals(w, messenger, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    return w;
                }
            }
            return string.Empty;
        }

        private static KbAppEntry TryParseHeuristicApp(string text)
        {
            string targetPath = string.Empty;
            string kind = "app";

            try
            {
                Match pm = WinPathExtractRegex.Match(text);
                if (pm.Success)
                {
                    targetPath = pm.Value.Trim();
                }
            }
            catch { }

            if (string.IsNullOrEmpty(targetPath))
            {
                try
                {
                    Match um = UrlExtractRegex.Match(text);
                    if (um.Success)
                    {
                        targetPath = um.Value.Trim().TrimEnd('.', ',', ';', ')');
                        kind = "url";
                    }
                }
                catch { }
            }

            if (string.IsNullOrEmpty(targetPath))
            {
                return null;
            }

            var app = new KbAppEntry();
            app.TargetPath = targetPath;
            app.Notes = TruncateInline(text, 200);

            int sep = text.IndexOfAny(new char[] { '—', ':', '=' });
            if (sep > 1 && sep <= 60)
            {
                app.Name = text.Substring(0, sep).Trim();
            }
            else if (kind == "url")
            {
                app.Name = DeriveFactKey(text.Replace(targetPath, " "));
            }
            else
            {
                app.Name = Path.GetFileNameWithoutExtension(targetPath);
            }

            if (string.IsNullOrWhiteSpace(app.Name))
            {
                app.Name = DeriveFactKey(text);
            }
            app.Kind = kind == "url" ? "url" : InferAppKind(app.Name, targetPath);
            return app;
        }

        private static KbFactEntry BuildHeuristicFact(string text)
        {
            var f = new KbFactEntry();
            string low = text.ToLowerInvariant();

            if (low.IndexOf("предпочита", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("всегда ", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("отвечай", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("любим", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("стиль", StringComparison.Ordinal) >= 0 ||
                low.IndexOf("prefer", StringComparison.Ordinal) >= 0)
            {
                f.Category = "preference";
            }
            else if (low.IndexOf("проект", StringComparison.Ordinal) >= 0 ||
                     low.IndexOf("репозитор", StringComparison.Ordinal) >= 0 ||
                     low.IndexOf("project", StringComparison.Ordinal) >= 0)
            {
                f.Category = "project";
            }
            else if (low.IndexOf("обычно", StringComparison.Ordinal) >= 0 ||
                     low.IndexOf("утром", StringComparison.Ordinal) >= 0 ||
                     low.IndexOf("воркфлоу", StringComparison.Ordinal) >= 0 ||
                     low.IndexOf("workflow", StringComparison.Ordinal) >= 0)
            {
                f.Category = "workflow";
            }
            else
            {
                f.Category = "general";
            }

            int splitIdx = FindFactKeyValueSplit(text);
            if (splitIdx > 1 && splitIdx + 1 < text.Length)
            {
                f.Key = CleanField(text.Substring(0, splitIdx), 80);
                f.Value = CleanField(text.Substring(splitIdx + 1).TrimStart('-', '—', ':', '=', ' '), 320);
            }
            else
            {
                f.Key = DeriveFactKey(text);
                f.Value = CleanField(text, 320);
            }

            List<string> toks = ExtractNormalizedTokens(NormalizeLookupKey(text), false);
            var tags = new List<string>();
            for (int i = 0; i < toks.Count && tags.Count < 8; i++)
            {
                if (toks[i].Length >= 3) tags.Add(toks[i]);
            }
            f.Tags = CleanStringList(tags, 8, 40);
            return f;
        }

        private static int FindFactKeyValueSplit(string text)
        {
            char[] seps = new char[] { ':', '—', '=' };
            for (int i = 0; i < seps.Length; i++)
            {
                int idx = text.IndexOf(seps[i]);
                if (idx >= 2 && idx <= 64 && idx + 2 < text.Length)
                {
                    return idx;
                }
            }
            int dash = text.IndexOf(" - ", StringComparison.Ordinal);
            if (dash >= 2 && dash <= 64)
            {
                return dash;
            }
            return -1;
        }

        private static string DeriveFactKey(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return "fact";
            string[] words = text.Trim().Split(new char[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            int take = Math.Min(4, words.Length);
            var sb = new StringBuilder(64);
            for (int i = 0; i < take; i++)
            {
                if (i > 0) sb.Append(' ');
                sb.Append(words[i]);
            }
            return TruncateInline(sb.ToString().Trim(',', '.', ':', ';'), 60);
        }

        // =========================================================================
        // TEXT NORMALIZATION, INFLECTION & SECURITY UTILITY HELPERS
        // =========================================================================

        internal static List<string> CloneStringList(List<string> src)
        {
            var copy = new List<string>(src != null ? src.Count : 0);
            if (src == null) return copy;
            for (int i = 0; i < src.Count; i++)
            {
                if (!string.IsNullOrWhiteSpace(src[i]))
                {
                    copy.Add(src[i].Trim());
                }
            }
            return copy;
        }

        private static List<string> CleanStringList(List<string> src, int maxCount, int maxItemLen)
        {
            var res = new List<string>();
            if (src == null) return res;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < src.Count && res.Count < maxCount; i++)
            {
                string s = CleanField(src[i], maxItemLen);
                if (s.Length > 0 && seen.Add(s))
                {
                    res.Add(s);
                }
            }
            return res;
        }

        private static List<string> UnionStrings(List<string> existing, List<string> added, int maxCount)
        {
            var combined = new List<string>();
            if (existing != null) combined.AddRange(existing);
            if (added != null) combined.AddRange(added);
            return CleanStringList(combined, maxCount, 64);
        }

        private static string CleanField(string raw, int maxLen)
        {
            if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
            string s = StripVaultRefTokens(raw).Trim();
            if (s.IndexOf('\r') >= 0 || s.IndexOf('\n') >= 0 || s.IndexOf('\0') >= 0)
            {
                s = s.Replace("\r", " ").Replace("\n", " ").Replace("\0", string.Empty).Trim();
            }
            if (s.Length > maxLen)
            {
                s = s.Substring(0, maxLen).Trim();
            }
            return s;
        }

        private static string CleanId(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
            string s = raw.Trim();
            if (s.Length > 64) s = s.Substring(0, 64);
            return s;
        }

        private static string NormalizeAppKind(string kind)
        {
            if (string.IsNullOrWhiteSpace(kind)) return "app";
            string k = kind.Trim().ToLowerInvariant();
            if (AllowedAppKinds.Contains(k)) return k;
            return "app";
        }

        private static bool IsProfileEmpty(KbProfileSummary p)
        {
            if (p == null) return true;
            return string.IsNullOrWhiteSpace(p.OwnerName) &&
                   string.IsNullOrWhiteSpace(p.Role) &&
                   string.IsNullOrWhiteSpace(p.WorkStyle) &&
                   string.IsNullOrWhiteSpace(p.Languages) &&
                   string.IsNullOrWhiteSpace(p.Notes);
        }

        private static string NormalizeLookupKey(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return string.Empty;
            var sb = new StringBuilder(text.Length);
            bool lastWasSpace = true;
            for (int i = 0; i < text.Length; i++)
            {
                char c = char.ToLowerInvariant(text[i]);
                if (c == 'ё') c = 'е';

                // Keep '#' only for programming languages like C#/F# (NOT clone markers like "Codex #2")
                bool keepHash = (c == '#') &&
                    i > 0 &&
                    (text[i - 1] == 'c' || text[i - 1] == 'C' || text[i - 1] == 'f' || text[i - 1] == 'F') &&
                    (i + 1 >= text.Length || !char.IsDigit(text[i + 1]));

                if (char.IsLetterOrDigit(c) || c == '@' || c == '.' || c == '+' || keepHash)
                {
                    sb.Append(c);
                    lastWasSpace = false;
                }
                else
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

        private static string NormalizeAliasWithInflections(string normKey)
        {
            if (string.IsNullOrEmpty(normKey)) return string.Empty;
            string[] parts = normKey.Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            var sb = new StringBuilder(normKey.Length);
            for (int i = 0; i < parts.Length; i++)
            {
                string tok = NormalizeRussianAliasToken(parts[i]);
                if (tok.Length == 0) continue;
                if (sb.Length > 0) sb.Append(' ');
                sb.Append(tok);
            }
            return sb.ToString();
        }

        private static string NormalizeRussianAliasToken(string tok)
        {
            if (string.IsNullOrEmpty(tok)) return string.Empty;
            // Russian cardinals & ordinals 1..10 across all cases
            if (tok == "один" || tok == "одна" || tok == "одно" || tok == "первый" || tok == "первая" || tok == "первое" || tok == "первую" || tok == "первого" || tok == "первому" || tok == "первом" || tok == "первой") return "1";
            if (tok == "два" || tok == "две" || tok == "второй" || tok == "вторая" || tok == "второе" || tok == "вторую" || tok == "второго" || tok == "второму" || tok == "втором") return "2";
            if (tok == "три" || tok == "третий" || tok == "третья" || tok == "третье" || tok == "третью" || tok == "третьего" || tok == "третьему" || tok == "третьем" || tok == "третьей") return "3";
            if (tok == "четыре" || tok == "четвертый" || tok == "четвертая" || tok == "четвертое" || tok == "четвертую" || tok == "четвертого" || tok == "четвертому" || tok == "четвертом" || tok == "четвертой") return "4";
            if (tok == "пять" || tok == "пятый" || tok == "пятая" || tok == "пятое" || tok == "пятую" || tok == "пятого" || tok == "пятому" || tok == "пятом" || tok == "пятой") return "5";
            if (tok == "шесть" || tok == "шестой" || tok == "шестая" || tok == "шестое" || tok == "шестую" || tok == "шестого" || tok == "шестому" || tok == "шестом") return "6";
            if (tok == "семь" || tok == "седьмой" || tok == "седьмая" || tok == "седьмое" || tok == "седьмую" || tok == "седьмого" || tok == "седьмому" || tok == "седьмом") return "7";
            if (tok == "восемь" || tok == "восьмой" || tok == "восьмая" || tok == "восьмое" || tok == "восьмую" || tok == "восьмого" || tok == "восьмому" || tok == "восьмом") return "8";
            if (tok == "девять" || tok == "девятый" || tok == "девятая" || tok == "девятое" || tok == "девятую" || tok == "девятого" || tok == "девятому" || tok == "девятом" || tok == "девятой") return "9";
            if (tok == "десять" || tok == "десятый" || tok == "десятая" || tok == "десятое" || tok == "десятую" || tok == "десятого" || tok == "десятому" || tok == "десятом" || tok == "десятой") return "10";
            if (tok == "оперу" || tok == "опере") return "опера";
            if (tok == "телегу" || tok == "телеге") return "телега";
            if (tok == "телеграме" || tok == "телеграма" || tok == "телеграму") return "телеграм";
            if (tok == "хроме" || tok == "хрома" || tok == "хрому") return "хром";
            if (tok == "кодексе" || tok == "кодекса" || tok == "кодексу") return "кодекс";
            if (tok == "дискорде" || tok == "дискорда") return "дискорд";
            if (tok == "спотифае" || tok == "спотифая") return "спотифай";
            if (tok == "вскоде" || tok == "вскода") return "вскод";
            if (tok == "клона" || tok == "клоне" || tok == "клону" || tok == "клоны") return "клон";
            return tok;
        }

        private static string StemRussianToken(string tok)
        {
            if (string.IsNullOrEmpty(tok) || tok.Length < 3 || !IsAllCyrillicLetters(tok))
            {
                return string.Empty;
            }

            if (tok.Length >= 6)
            {
                string[] e3 = new string[] { "ого", "его", "ому", "ему", "ыми", "ими", "ами", "ями" };
                for (int i = 0; i < e3.Length; i++)
                {
                    if (tok.EndsWith(e3[i], StringComparison.Ordinal))
                    {
                        return tok.Substring(0, tok.Length - 3);
                    }
                }
            }

            if (tok.Length >= 5)
            {
                string[] e2 = new string[] { "ом", "ем", "ой", "ей", "ов", "ев", "ам", "ям", "ах", "ях", "ую", "юю", "ии", "ия", "ие", "ию", "ый", "ий", "ая", "яя", "ое", "ее" };
                for (int i = 0; i < e2.Length; i++)
                {
                    if (tok.EndsWith(e2[i], StringComparison.Ordinal))
                    {
                        return tok.Substring(0, tok.Length - 2);
                    }
                }
            }

            char last = tok[tok.Length - 1];
            if (last == 'а' || last == 'я' || last == 'у' || last == 'ю' || last == 'е' || last == 'и' || last == 'ы' || last == 'о' || last == 'ь' || last == 'й')
            {
                return tok.Substring(0, tok.Length - 1);
            }
            return tok;
        }

        private static bool LooksLikeCloneAppName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return false;
            try
            {
                return CloneNameRegex.IsMatch(name.Trim());
            }
            catch
            {
                return false;
            }
        }

        private static bool HasCompanionAppSuffix(string normName)
        {
            if (string.IsNullOrWhiteSpace(normName)) return false;
            string[] parts = normName.Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < parts.Length; i++)
            {
                if (CompanionAppSuffixTokens.Contains(parts[i]))
                {
                    return true;
                }
            }
            return false;
        }

        private static string CanonicalizeCompanionToken(string token)
        {
            if (string.IsNullOrEmpty(token)) return string.Empty;
            string t = token.Trim().ToLowerInvariant();
            if (t == "monitor" || t.StartsWith("монитор", StringComparison.Ordinal)) return "monitor";
            if (t == "updater" || t == "update" || t.StartsWith("обновлен", StringComparison.Ordinal) || t.StartsWith("обновлят", StringComparison.Ordinal) || t.StartsWith("апдейт", StringComparison.Ordinal)) return "update";
            if (t == "installer" || t == "setup" || t.StartsWith("установщ", StringComparison.Ordinal) || t.StartsWith("инсталл", StringComparison.Ordinal)) return "installer";
            if (t == "uninstaller" || t == "uninstall" || t.StartsWith("деинсталл", StringComparison.Ordinal)) return "uninstall";
            if (t == "helper" || t.StartsWith("помощник", StringComparison.Ordinal) || t.StartsWith("хелпер", StringComparison.Ordinal)) return "helper";
            if (t == "service" || t.StartsWith("сервис", StringComparison.Ordinal) || t.StartsWith("служб", StringComparison.Ordinal)) return "service";
            if (t == "daemon" || t.StartsWith("демон", StringComparison.Ordinal)) return "daemon";
            if (t == "tray" || t.StartsWith("трей", StringComparison.Ordinal) || t.StartsWith("трее", StringComparison.Ordinal)) return "tray";
            if (t == "diagnostics" || t == "diagnostic" || t.StartsWith("диагностик", StringComparison.Ordinal)) return "diagnostic";
            if (t == "inspector" || t.StartsWith("инспектор", StringComparison.Ordinal)) return "inspector";
            if (t == "viewer" || t.StartsWith("просмотр", StringComparison.Ordinal)) return "viewer";
            if (t == "config" || t == "configurator" || t.StartsWith("конфиг", StringComparison.Ordinal)) return "config";
            if (t == "launcher" || t.StartsWith("лаунчер", StringComparison.Ordinal)) return "launcher";
            if (t == "crash" || t == "reporter" || t == "remote") return t;
            return CompanionAppSuffixTokens.Contains(t) ? t : string.Empty;
        }

        private static bool IsCompanionAppHijack(string candidateName, string normQuery)
        {
            string normCand = NormalizeLookupKey(candidateName);
            if (string.IsNullOrEmpty(normCand)) return false;
            string[] candParts = normCand.Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            string[] queryParts = string.IsNullOrEmpty(normQuery)
                ? new string[0]
                : normQuery.Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);

            bool hasCompanion = false;
            for (int i = 0; i < candParts.Length; i++)
            {
                string candCanon = CanonicalizeCompanionToken(candParts[i]);
                if (candCanon.Length > 0)
                {
                    hasCompanion = true;
                    for (int q = 0; q < queryParts.Length; q++)
                    {
                        string qCanon = CanonicalizeCompanionToken(queryParts[q]);
                        if (qCanon.Length > 0 && string.Equals(qCanon, candCanon, StringComparison.Ordinal))
                        {
                            // User explicitly mentioned the companion token in EN or RU (e.g. "antigravity monitor" / "антигравити монитор")
                            return false;
                        }
                    }
                }
            }
            return hasCompanion;
        }

        private static bool MatchesRuleTokenBounded(string normName, string ruleToken)
        {
            if (string.IsNullOrEmpty(normName) || string.IsNullOrEmpty(ruleToken)) return false;
            if (string.Equals(normName, ruleToken, StringComparison.Ordinal)) return true;

            // Bare "code" rule MUST ONLY match exact "code" (never "codex", "t3 code", "claude code", etc.)
            if (string.Equals(ruleToken, "code", StringComparison.Ordinal))
            {
                return false;
            }

            string[] nameWords = normName.Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            string[] ruleWords = ruleToken.Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (ruleWords.Length == 0 || nameWords.Length < ruleWords.Length) return false;

            int matchStart = -1;
            for (int i = 0; i <= nameWords.Length - ruleWords.Length; i++)
            {
                bool ok = true;
                for (int j = 0; j < ruleWords.Length; j++)
                {
                    if (!string.Equals(nameWords[i + j], ruleWords[j], StringComparison.Ordinal))
                    {
                        ok = false;
                        break;
                    }
                }
                if (ok)
                {
                    matchStart = i;
                    break;
                }
            }
            if (matchStart < 0) return false;

            // Every remaining word outside the matched brand must be a harmless qualifier (or clone digit)
            for (int i = 0; i < nameWords.Length; i++)
            {
                if (i >= matchStart && i < matchStart + ruleWords.Length) continue;
                string w = nameWords[i];
                if (BenignBrandQualifiers.Contains(w) || IsAllAsciiDigits(w))
                {
                    continue;
                }
                return false;
            }
            return true;
        }

        private static string MapRuToEnBrandToken(string tok)
        {
            if (string.IsNullOrEmpty(tok)) return string.Empty;
            if (tok == "гитхаб" || tok == "гитхабе" || tok == "гитхаба") return "github";
            if (tok == "гитлаб" || tok == "гитлабе") return "gitlab";
            if (tok == "гмайл" || tok == "джмейл" || tok == "джимейл" || tok == "гмейл") return "gmail";
            if (tok == "гугл" || tok == "гугла" || tok == "гугле") return "google";
            if (tok == "яндекс" || tok == "яндексе" || tok == "яндекса") return "yandex";
            if (tok == "телеграм" || tok == "телега" || tok == "тг") return "telegram";
            if (tok == "ватсап" || tok == "вотсап" || tok == "ватсапе") return "whatsapp";
            if (tok == "дискорд") return "discord";
            if (tok == "опера") return "opera";
            if (tok == "хром") return "chrome";
            if (tok == "кодекс") return "codex";
            if (tok == "антигравити") return "antigravity";
            if (tok == "клод" || tok == "клода") return "claude";
            if (tok == "опенаи") return "openai";
            if (tok == "слак" || tok == "слаке") return "slack";
            if (tok == "ноушн" || tok == "ноушене") return "notion";
            if (tok == "фигма" || tok == "фигме") return "figma";
            if (tok == "вскод") return "vscode";
            if (tok == "стим" || tok == "стиме") return "steam";
            if (tok == "спотифай") return "spotify";
            if (tok == "эдж") return "edge";
            if (tok == "фаерфокс" || tok == "лиса") return "firefox";
            if (tok == "клон") return "clone";
            return string.Empty;
        }

        private static string ApplyRuEnAppSynonyms(string inflectedKey)
        {
            if (string.IsNullOrEmpty(inflectedKey)) return string.Empty;
            string[] parts = inflectedKey.Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            var sb = new StringBuilder(inflectedKey.Length + 8);
            for (int i = 0; i < parts.Length; i++)
            {
                string mapped = MapRuToEnBrandToken(parts[i]);
                string tok = mapped.Length > 0 ? mapped : parts[i];
                if (sb.Length > 0) sb.Append(' ');
                sb.Append(tok);
            }
            return sb.ToString();
        }

        private static List<string> ExpandQueryTokensWithRuEnSynonyms(List<string> baseTokens)
        {
            if (baseTokens == null || baseTokens.Count == 0) return new List<string>();
            var expanded = new List<string>(baseTokens.Count + 4);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < baseTokens.Count; i++)
            {
                string tok = NormalizeRussianAliasToken(baseTokens[i]);
                if (tok.Length > 0 && seen.Add(tok))
                {
                    expanded.Add(tok);
                }
                string mapped = MapRuToEnBrandToken(tok);
                if (mapped.Length > 0 && seen.Add(mapped))
                {
                    expanded.Add(mapped);
                }
            }
            return expanded;
        }

        private static List<string> ExtractNormalizedTokens(string normText, bool dedup)
        {
            var tokens = new List<string>();
            if (string.IsNullOrEmpty(normText)) return tokens;

            HashSet<string> seen = dedup ? new HashSet<string>(StringComparer.Ordinal) : null;
            int start = -1;
            for (int i = 0; i <= normText.Length; i++)
            {
                bool isWordChar = i < normText.Length && (char.IsLetterOrDigit(normText[i]) || normText[i] == '@' || normText[i] == '#');
                if (isWordChar)
                {
                    if (start < 0) start = i;
                }
                else if (start >= 0)
                {
                    int len = i - start;
                    if (len >= 2 || (len == 1 && char.IsDigit(normText[start])))
                    {
                        string tok = normText.Substring(start, len);
                        if (seen == null || seen.Add(tok))
                        {
                            tokens.Add(tok);
                        }
                    }
                    start = -1;
                }
            }
            return tokens;
        }

        private static string ExtractTrailingNumberToken(List<string> tokens)
        {
            if (tokens == null || tokens.Count == 0) return string.Empty;
            for (int i = tokens.Count - 1; i >= 0; i--)
            {
                string t = tokens[i];
                if (t.Length >= 1 && t.Length <= 2 && IsAllAsciiDigits(t))
                {
                    return t;
                }
            }
            return string.Empty;
        }

        private static bool HasStemMatchInSet(HashSet<string> set, string qTok)
        {
            if (qTok.Length < 4) return false;
            int prefixLen = qTok.Length >= 5 ? 5 : 4;
            foreach (string s in set)
            {
                if (s.Length >= prefixLen && string.Compare(s, 0, qTok, 0, prefixLen, StringComparison.Ordinal) == 0)
                {
                    return true;
                }
            }
            return false;
        }

        private static bool ContainsAnyCue(string normText, string[] cues)
        {
            if (string.IsNullOrEmpty(normText) || cues == null) return false;
            for (int i = 0; i < cues.Length; i++)
            {
                if (normText.IndexOf(cues[i], StringComparison.Ordinal) >= 0)
                {
                    return true;
                }
            }
            return false;
        }

        private static bool ContainsWholeOrPrefixPhrase(string haystack, string phrase)
        {
            int idx = haystack.IndexOf(phrase, StringComparison.Ordinal);
            if (idx < 0) return false;
            bool leftOk = (idx == 0) || !char.IsLetterOrDigit(haystack[idx - 1]);
            return leftOk;
        }

        private static bool CanAppendLine(StringBuilder sb, string line, int maxChars)
        {
            int needed = line.Length + (sb.Length > 0 ? 1 : 0);
            return sb.Length + needed <= maxChars;
        }

        private static void AppendLineCompact(StringBuilder sb, string line)
        {
            if (sb.Length > 0) sb.Append('\n');
            sb.Append(line);
        }

        private static string SanitizeNonceForBudget(string nonce)
        {
            if (string.IsNullOrWhiteSpace(nonce))
            {
                return SecurityPolicy.GeneratePromptNonce();
            }
            var sb = new StringBuilder(nonce.Length);
            for (int i = 0; i < nonce.Length && sb.Length < 32; i++)
            {
                char c = nonce[i];
                if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '_' || c == '-')
                {
                    sb.Append(c);
                }
            }
            return sb.Length > 0 ? sb.ToString() : SecurityPolicy.GeneratePromptNonce();
        }

        private static KbAppResolution CloneResolution(KbAppResolution src)
        {
            var copy = new KbAppResolution();
            copy.Id = src.Id ?? string.Empty;
            copy.Name = src.Name ?? string.Empty;
            copy.Kind = src.Kind ?? "app";
            copy.TargetPath = src.TargetPath ?? string.Empty;
            copy.WindowTitleHint = src.WindowTitleHint ?? string.Empty;
            copy.Notes = src.Notes ?? string.Empty;
            return copy;
        }

        private static Dictionary<string, string> CloneCredMap(Dictionary<string, string> src)
        {
            var copy = new Dictionary<string, string>(src != null ? src.Count : 0, StringComparer.OrdinalIgnoreCase);
            if (src == null) return copy;
            foreach (KeyValuePair<string, string> kv in src)
            {
                copy[kv.Key] = kv.Value;
            }
            return copy;
        }

        private static void ClearSecretDictionary(Dictionary<string, string> dict)
        {
            if (dict == null || dict.Count == 0) return;
            var keys = new List<string>(dict.Keys);
            for (int i = 0; i < keys.Count; i++)
            {
                dict[keys[i]] = string.Empty;
            }
            dict.Clear();
        }

        private static string ScrubKnownVaultSecretsFromText(string text, Dictionary<string, string> creds)
        {
            if (string.IsNullOrEmpty(text) || creds == null || creds.Count == 0) return text;
            var ordered = new List<string>(creds.Count);
            foreach (KeyValuePair<string, string> kv in creds)
            {
                string sec = kv.Value;
                if (!string.IsNullOrEmpty(sec) && sec.Length >= 4)
                {
                    ordered.Add(sec);
                }
            }
            if (ordered.Count == 0) return text;
            ordered.Sort(delegate(string a, string b)
            {
                int cmp = b.Length.CompareTo(a.Length);
                return cmp != 0 ? cmp : string.CompareOrdinal(a, b);
            });

            string s = text;
            for (int i = 0; i < ordered.Count; i++)
            {
                string sec = ordered[i];
                if (s.IndexOf(sec, StringComparison.Ordinal) < 0)
                {
                    continue;
                }
                if (sec.Length < 8)
                {
                    s = SecurityPolicy.ReplaceShortSecretBoundaryAware(s, sec, "[REDACTED_SECRET]");
                }
                else
                {
                    s = s.Replace(sec, "[REDACTED_SECRET]");
                }
            }
            return s;
        }

        private static string StripVaultRefTokens(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return string.Empty;
            if (raw.IndexOf("VAULT_SECRET_REF_", StringComparison.OrdinalIgnoreCase) < 0)
            {
                return raw;
            }
            try
            {
                return VaultRefTokenRegex.Replace(raw, string.Empty).Trim();
            }
            catch
            {
                return raw;
            }
        }

        private static bool IsAlreadyVaultRef(string tok)
        {
            return !string.IsNullOrEmpty(tok) &&
                   tok.IndexOf("VAULT_SECRET_REF_", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool IsPrecededByNegativePasswordVerb(string fullText, int keywordIndex)
        {
            if (string.IsNullOrEmpty(fullText) || keywordIndex <= 0) return false;
            int start = Math.Max(0, keywordIndex - 42);
            string before = fullText.Substring(start, keywordIndex - start);
            // Stop at previous sentence boundary
            int lastBreak = before.LastIndexOfAny(new char[] { '.', '!', '?', '\r', '\n', ',', ';' });
            if (lastBreak >= 0)
            {
                before = before.Substring(lastBreak + 1);
            }
            string[] words = before.Split(new char[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            int checkFrom = Math.Max(0, words.Length - 3);
            for (int i = checkFrom; i < words.Length; i++)
            {
                string w = words[i].Trim(',', '.', ':', ';', '—', '-').ToLowerInvariant().Replace('ё', 'е');
                if (NegativePasswordContextVerbs.Contains(w))
                {
                    return true;
                }
            }
            return false;
        }

        private static int FindLocalPrepClauseEnd(string text, int start, int limit)
        {
            int end = Math.Min(limit, text.Length);
            for (int p = start; p < end; p++)
            {
                char ch = text[p];
                if (ch == '\r' || ch == '\n' || ch == ',' || ch == ';' || ch == '"' || ch == '\'' || ch == '«' || ch == '»')
                {
                    end = p;
                    break;
                }
                if ((ch == '.' || ch == '?') && (p + 1 >= end || char.IsWhiteSpace(text[p + 1])))
                {
                    // Include the trailing sentence terminator attached to the final token, then stop right after it
                    end = p + 1;
                    break;
                }
            }

            if (end > start)
            {
                Match nextKw = NextPasswordKeywordRegex.Match(text, start, end - start);
                if (nextKw.Success && nextKw.Index < end)
                {
                    end = nextKw.Index;
                }
            }
            return end;
        }

        private static string TryInterceptPrepClauseSecret(
            string clause,
            int clauseStartInFull,
            string fullText,
            bool negCtx,
            Func<string, string> registerSecret,
            out int replacedEndInClause)
        {
            replacedEndInClause = 0;
            if (string.IsNullOrWhiteSpace(clause)) return null;

            // LC-R3-02: If Pass 1 or Pass 2a already intercepted a password in this clause (e.g. "пароль от моей почты: [VAULT_SECRET_REF_1]"),
            // do NOT re-scan and falsely capture the colon-suffixed descriptor noun.
            if (clause.IndexOf(VaultSecretRefPrefix, StringComparison.Ordinal) >= 0)
            {
                return null;
            }

            // Scan up to 6 whitespace-delimited tokens within the same sentence
            var tokStarts = new List<int>(8);
            var tokLens = new List<int>(8);
            int pos = 0;
            while (pos < clause.Length && tokStarts.Count < 7)
            {
                while (pos < clause.Length && char.IsWhiteSpace(clause[pos])) pos++;
                if (pos >= clause.Length) break;
                int s = pos;
                while (pos < clause.Length && !char.IsWhiteSpace(clause[pos])) pos++;
                int len = pos - s;
                tokStarts.Add(s);
                tokLens.Add(len);

                // Stop at sentence boundary ('.' / '?' / '!' at end of token followed by space/EOS)
                char lastCh = clause[s + len - 1];
                if ((lastCh == '.' || lastCh == '?') && (pos >= clause.Length || char.IsWhiteSpace(clause[pos])))
                {
                    // Allow secret right before trailing sentence period (e.g. "пароль от гитхаба MyPass2026!.")
                    break;
                }
            }

            // Need at least 1 target word (index 0) + 1 secret word (index >= 1)
            if (tokStarts.Count < 2) return null;

            // Priority A: Strong secret token (digits/symbols or mixed ASCII case) at token index 1..5
            int scanLimit = Math.Min(tokStarts.Count, 6);
            for (int i = 1; i < scanLimit; i++)
            {
                string rawTok = clause.Substring(tokStarts[i], tokLens[i]);
                if (IsAlreadyVaultRef(rawTok)) return null;

                string lead;
                string core;
                string trail;
                SplitProsePunctuationAndOuterParens(rawTok, clauseStartInFull + tokStarts[i] + tokLens[i], fullText, out lead, out core, out trail);
                if (core.Length == 0) continue;

                string coreLow = core.ToLowerInvariant();
                // Stop if we hit a clause boundary conjunction or personal pronoun before finding a strong secret
                if (coreLow == "и" || coreLow == "а" || coreLow == "но" || coreLow == "или" ||
                    coreLow == "я" || coreLow == "мы" || coreLow == "and" || coreLow == "but" || coreLow == "or")
                {
                    break;
                }

                if (core.Length >= 3 && !LooksLikeUrlOrPathOrEmail(core) && !NonSecretStopWords.Contains(core))
                {
                    bool strongMixedCase = HasMixedAsciiCase(core) &&
                                           !PlainServiceWords.Contains(core) &&
                                           !IsSimpleAsciiTitleCase(core);
                    // SEC-R6-01: Do NOT treat purely alphabetic hyphenated compound nouns ("вай-фая", "онлайн-банка", "e-mail")
                    // as strong secrets in Priority A so 2+ word prepositional targets don't steal the match from the real password!
                    bool strongSymbolOrDigit = HasDigitOrSymbol(core) && !IsPureAlphabeticHyphenatedWord(core);
                    if (strongSymbolOrDigit || strongMixedCase)
                    {
                        string refToken = registerSecret(core);
                        replacedEndInClause = tokStarts[i] + lead.Length + refToken.Length + trail.Length;
                        return clause.Substring(0, tokStarts[i]) + lead + refToken + trail + clause.Substring(tokStarts[i] + tokLens[i]);
                    }
                }
            }

            if (negCtx) return null;

            // Priority B: Pure alphabetic/Cyrillic password right after 1..2 target words (e.g. "пароль от почты солнышко")
            // Also handles optional filler word like "это" / "будет" at index 1..3
            int alphaLimit = Math.Min(tokStarts.Count, 4);
            for (int i = 1; i < alphaLimit; i++)
            {
                string rawTok = clause.Substring(tokStarts[i], tokLens[i]);
                if (IsAlreadyVaultRef(rawTok)) return null;

                string lead;
                string core;
                string trail;
                SplitProsePunctuationAndOuterParens(rawTok, clauseStartInFull + tokStarts[i] + tokLens[i], fullText, out lead, out core, out trail);
                if (core.Length < 4 || LooksLikeUrlOrPathOrEmail(core)) continue;

                string coreLow = core.ToLowerInvariant().Replace('ё', 'е');
                if (coreLow == "и" || coreLow == "а" || coreLow == "но" || coreLow == "или" ||
                    coreLow == "я" || coreLow == "мы" || coreLow == "and" || coreLow == "but")
                {
                    break;
                }
                if (NonSecretStopWords.Contains(coreLow) ||
                    PlainServiceWords.Contains(coreLow) ||
                    BenignTargetOrVerbWords.Contains(coreLow))
                {
                    continue;
                }

                string refToken = registerSecret(core);
                replacedEndInClause = tokStarts[i] + lead.Length + refToken.Length + trail.Length;
                return clause.Substring(0, tokStarts[i]) + lead + refToken + trail + clause.Substring(tokStarts[i] + tokLens[i]);
            }

            return null;
        }

        private static void SplitProsePunctuationAndOuterParens(
            string token,
            int matchEndIndex,
            string fullText,
            out string leadingWrap,
            out string core,
            out string trailing)
        {
            leadingWrap = string.Empty;
            core = token;
            trailing = string.Empty;
            if (string.IsNullOrEmpty(token)) return;

            int cut = token.Length;
            while (cut > 0)
            {
                char last = token[cut - 1];
                if (last == ',' || last == ';' || last == '»' || last == '"' || last == '\'')
                {
                    cut--;
                    continue;
                }
                if (last == ')')
                {
                    // Trim trailing ')' ONLY if unmatched (more ')' than '(' in token[0..cut])
                    int openCount = 0;
                    int closeCount = 0;
                    for (int i = 0; i < cut; i++)
                    {
                        if (token[i] == '(') openCount++;
                        else if (token[i] == ')') closeCount++;
                    }
                    if (closeCount > openCount)
                    {
                        cut--;
                        continue;
                    }
                }
                if (last == ']')
                {
                    // Trim trailing ']' ONLY if unmatched (keeps intact passwords like "[Sec!99]")
                    int openCount = 0;
                    int closeCount = 0;
                    for (int i = 0; i < cut; i++)
                    {
                        if (token[i] == '[') openCount++;
                        else if (token[i] == ']') closeCount++;
                    }
                    if (closeCount > openCount)
                    {
                        cut--;
                        continue;
                    }
                }
                if (last == '.')
                {
                    bool atSentenceBoundary = (matchEndIndex >= fullText.Length) || char.IsWhiteSpace(fullText[matchEndIndex]);
                    if (atSentenceBoundary && (cut < 2 || token[cut - 2] != '.'))
                    {
                        cut--;
                        continue;
                    }
                }
                break;
            }

            core = token.Substring(0, cut);
            trailing = token.Substring(cut);

            // Unwrap outer balanced parentheses "(Pass#123)" -> leadingWrap="(", core="Pass#123", trailing=")" + trailing
            // Does NOT unwrap internal parens like "P@ss(2026)!" (which stays 100% intact!)
            if (core.Length >= 5 && core[0] == '(' && core[core.Length - 1] == ')')
            {
                string inner = core.Substring(1, core.Length - 2);
                if (inner.IndexOf('(') < 0 && inner.IndexOf(')') < 0)
                {
                    leadingWrap = "(";
                    core = inner;
                    trailing = ")" + trailing;
                }
            }
        }

        private static bool LooksLikeUrlOrPathOrEmail(string tok)
        {
            if (string.IsNullOrEmpty(tok)) return false;
            if (tok.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                tok.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            if (tok.Length >= 3 && char.IsLetter(tok[0]) && tok[1] == ':' && (tok[2] == '\\' || tok[2] == '/'))
            {
                return true;
            }
            if (tok.StartsWith(@"\\", StringComparison.Ordinal))
            {
                return true;
            }
            int at = tok.IndexOf('@');
            if (at > 0 && tok.IndexOf('.', at + 1) > at + 1 && tok.IndexOf(' ') < 0)
            {
                // Email-like token (only treat as email if tail after dot is 2+ letters)
                int lastDot = tok.LastIndexOf('.');
                if (lastDot > at + 1 && tok.Length - lastDot - 1 >= 2 && IsAllAsciiLetters(tok.Substring(lastDot + 1)))
                {
                    return true;
                }
            }
            return false;
        }

        private static bool HasDigitOrSymbol(string s)
        {
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (!char.IsLetter(c)) return true;
            }
            return false;
        }

        private static bool IsPureAlphabeticHyphenatedWord(string s)
        {
            if (string.IsNullOrEmpty(s) || s.Length < 3) return false;
            if (s[0] == '-' || s[s.Length - 1] == '-') return false;
            bool hasHyphen = false;
            bool prevHyphen = false;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '-')
                {
                    if (prevHyphen) return false;
                    hasHyphen = true;
                    prevHyphen = true;
                }
                else if (char.IsLetter(c))
                {
                    prevHyphen = false;
                }
                else
                {
                    return false;
                }
            }
            return hasHyphen && !HasMixedAsciiCase(s);
        }

        private static bool HasAnyDigit(string s)
        {
            for (int i = 0; i < s.Length; i++)
            {
                if (s[i] >= '0' && s[i] <= '9') return true;
            }
            return false;
        }

        private static bool HasMixedAsciiCase(string s)
        {
            bool hasUpper = false;
            bool hasLower = false;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c >= 'A' && c <= 'Z') hasUpper = true;
                else if (c >= 'a' && c <= 'z') hasLower = true;
            }
            return hasUpper && hasLower;
        }

        private static bool IsSimpleAsciiTitleCase(string s)
        {
            if (string.IsNullOrEmpty(s) || s.Length < 2) return false;
            if (!(s[0] >= 'A' && s[0] <= 'Z')) return false;
            for (int i = 1; i < s.Length; i++)
            {
                if (!(s[i] >= 'a' && s[i] <= 'z')) return false;
            }
            return true;
        }

        private static bool IsAllCyrillicLetters(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                bool cyr = (c >= '\u0400' && c <= '\u04FF');
                if (!cyr) return false;
            }
            return true;
        }

        private static bool IsAllAsciiLetters(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (!((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z'))) return false;
            }
            return true;
        }

        private static bool IsAllAsciiDigits(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            for (int i = 0; i < s.Length; i++)
            {
                if (s[i] < '0' || s[i] > '9') return false;
            }
            return true;
        }

        private static bool HasAnyServiceOverlap(List<string> a, List<string> b)
        {
            if (a == null || b == null) return false;
            for (int i = 0; i < a.Count; i++)
            {
                string na = NormalizeLookupKey(a[i]);
                if (na.Length == 0) continue;
                for (int j = 0; j < b.Count; j++)
                {
                    if (string.Equals(na, NormalizeLookupKey(b[j]), StringComparison.Ordinal))
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        private static string GenerateUniqueAccountId(List<KbAccountEntry> existing)
        {
            return GenerateUniquePrefixId("acc_", existing != null ? existing.Count : 0, delegate(string cand)
            {
                if (existing == null) return false;
                for (int i = 0; i < existing.Count; i++)
                {
                    if (existing[i] != null && string.Equals(existing[i].Id, cand, StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
                return false;
            });
        }

        private static string GenerateUniquePrefixId(string prefix, int seed, Predicate<string> exists)
        {
            for (int attempt = 0; attempt < 16; attempt++)
            {
                string cand = prefix + Guid.NewGuid().ToString("N").Substring(0, 8);
                if (exists == null || !exists(cand))
                {
                    return cand;
                }
            }
            return prefix + seed.ToString(CultureInfo.InvariantCulture) + "_" + Guid.NewGuid().ToString("N").Substring(0, 8);
        }

        private static string TruncateInline(string text, int maxLen)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            string s = text.Replace('\r', ' ').Replace('\n', ' ').Trim();
            if (maxLen > 0 && s.Length > maxLen)
            {
                return s.Substring(0, maxLen).TrimEnd();
            }
            return s;
        }

        private static string ReadStringAny(Dictionary<string, object> dict, string[] keys)
        {
            if (dict == null || keys == null) return string.Empty;
            for (int i = 0; i < keys.Length; i++)
            {
                object val;
                if (dict.TryGetValue(keys[i], out val) && val != null)
                {
                    string s = val as string;
                    if (s != null) return s.Trim();
                    return Convert.ToString(val, CultureInfo.InvariantCulture).Trim();
                }
            }
            return string.Empty;
        }

        private static int ReadIntAny(Dictionary<string, object> dict, string[] keys, int fallback)
        {
            if (dict == null || keys == null) return fallback;
            for (int i = 0; i < keys.Length; i++)
            {
                object val;
                if (dict.TryGetValue(keys[i], out val) && val != null)
                {
                    try { return Convert.ToInt32(val, CultureInfo.InvariantCulture); } catch { }
                }
            }
            return fallback;
        }

        private static bool ReadBoolAny(Dictionary<string, object> dict, string[] keys, bool fallback)
        {
            if (dict == null || keys == null) return fallback;
            for (int i = 0; i < keys.Length; i++)
            {
                object val;
                if (dict.TryGetValue(keys[i], out val) && val != null)
                {
                    if (val is bool) return (bool)val;
                    bool parsed;
                    if (bool.TryParse(Convert.ToString(val, CultureInfo.InvariantCulture), out parsed))
                    {
                        return parsed;
                    }
                }
            }
            return fallback;
        }

        private static Dictionary<string, object> ReadDictAny(Dictionary<string, object> dict, string[] keys)
        {
            if (dict == null || keys == null) return null;
            for (int i = 0; i < keys.Length; i++)
            {
                object val;
                if (dict.TryGetValue(keys[i], out val) && val != null)
                {
                    var d = val as Dictionary<string, object>;
                    if (d != null) return d;
                }
            }
            return null;
        }

        private static IList ReadListAny(Dictionary<string, object> dict, string[] keys)
        {
            if (dict == null || keys == null) return null;
            for (int i = 0; i < keys.Length; i++)
            {
                object val;
                if (dict.TryGetValue(keys[i], out val) && val != null)
                {
                    var list = val as IList;
                    if (list != null) return list;
                }
            }
            return null;
        }

        private static List<string> ReadStringListAny(Dictionary<string, object> dict, string[] keys)
        {
            var res = new List<string>();
            if (dict == null || keys == null) return res;
            for (int i = 0; i < keys.Length; i++)
            {
                object val;
                if (!dict.TryGetValue(keys[i], out val) || val == null) continue;

                var list = val as IList;
                if (list != null)
                {
                    for (int j = 0; j < list.Count; j++)
                    {
                        if (list[j] == null) continue;
                        string s = StripVaultRefTokens(Convert.ToString(list[j], CultureInfo.InvariantCulture)).Trim();
                        if (s.Length > 0) res.Add(s);
                    }
                    return res;
                }

                string single = val as string;
                if (!string.IsNullOrWhiteSpace(single))
                {
                    string[] parts = single.Split(new char[] { ',', ';', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                    for (int j = 0; j < parts.Length; j++)
                    {
                        string s = StripVaultRefTokens(parts[j]).Trim();
                        if (s.Length > 0) res.Add(s);
                    }
                    return res;
                }
            }
            return res;
        }
    }
}
