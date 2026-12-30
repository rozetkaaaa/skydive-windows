using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace DeskDiveTray
{
    public sealed class ProceduralSkillEntry
    {
        public string Id;
        public string Title;
        public string AppName;
        public List<string> TriggerKeywords;
        public List<string> StepsSummary;
        public int SuccessCount;
        public long AvgDurationMs;
        public string LastUsedUtc;
        public bool UserPinned;

        public ProceduralSkillEntry()
        {
            Id = string.Empty;
            Title = string.Empty;
            AppName = string.Empty;
            TriggerKeywords = new List<string>();
            StepsSummary = new List<string>();
            SuccessCount = 0;
            AvgDurationMs = 0L;
            LastUsedUtc = string.Empty;
            UserPinned = false;
        }

        internal ProceduralSkillEntry Clone()
        {
            var copy = new ProceduralSkillEntry();
            copy.Id = Id ?? string.Empty;
            copy.Title = Title ?? string.Empty;
            copy.AppName = AppName ?? string.Empty;
            copy.TriggerKeywords = ProceduralSkillMemory.CloneStringList(TriggerKeywords);
            copy.StepsSummary = ProceduralSkillMemory.CloneStringList(StepsSummary);
            copy.SuccessCount = SuccessCount;
            copy.AvgDurationMs = AvgDurationMs;
            copy.LastUsedUtc = LastUsedUtc ?? string.Empty;
            copy.UserPinned = UserPinned;
            return copy;
        }
    }

    internal static class ProceduralSkillMemory
    {
        private const int CurrentSchemaVersion = 1;
        private const int MaxEntries = 64;
        private const int MinWorkflowSteps = 2;
        private const int MaxWorkflowSteps = 16;
        private const int MaxTriggerKeywords = 16;
        private const int MaxTitleChars = 96;
        private const int MaxAppNameChars = 48;
        private const int MaxStepSummaryChars = 72;
        private const int DefaultPlaybookMaxChars = 460;
        private const double MinMatchScore = 0.35;
        private const long MaxSkillsFileBytes = 256L * 1024L;
        private const int MaxJsonLength = 512 * 1024;
        private const long StatCacheTtlMs = 1000L;

        private const string UserTextPlaceholder = "<user_text>";
        private const string KeyboardTypePlaceholder = "keyboard(type:<user_text>)";
        private const string RedactedTimeoutPlaceholder = "[redacted_timeout]";

        private static readonly Encoding Utf8NoBom = new UTF8Encoding(false);
        private static readonly object StoreLock = new object();
        private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(500);

        private static int _saveSeq;
        private static string _testPathOverride;

        // Cached entries & precomputed search index for < 1ms hot-path playbook matching
        private static string _cachedPath;
        private static string _cachedStatPath;
        private static long _cachedStatCheckMs = -10000L;
        private static long _cachedMtimeTicks = -1L;
        private static long _cachedFileLen = -1L;
        private static List<ProceduralSkillEntry> _cachedEntries;
        private static SkillSearchIndex _cachedIndex;

        // Deduplicate corrupt quarantine per (path, mtime, len)
        private static string _lastQuarantinedPath;
        private static long _lastQuarantinedMtimeTicks = -1L;
        private static long _lastQuarantinedLen = -1L;

        private static readonly Regex HwndTagRegex = new Regex(
            @"\[hwnd=[0-9A-Za-z_xX\-]+\]",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
            RegexTimeout);

        private static readonly Regex HwndArgRegex = new Regex(
            @"\bhwnd=\d+\b",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
            RegexTimeout);

        private static readonly Regex ClickMarkWithTextRegex = new Regex(
            @"^(click|hover)\(\s*#\d+\s*,\s*(text=.+)\)$",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
            RegexTimeout);

        private static readonly Regex ClickCoordsWithTextRegex = new Regex(
            @"^(click|hover)\(\s*-?\d+(?:\.\d+)?\s*,\s*-?\d+(?:\.\d+)?\s*,\s*(text=.+)\)$",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
            RegexTimeout);

        private static readonly Regex SkeletonMarkRegex = new Regex(
            @"#\d+",
            RegexOptions.CultureInvariant,
            RegexTimeout);

        private static readonly Regex SkeletonCoordsRegex = new Regex(
            @"\(\s*-?\d+(?:\.\d+)?\s*,\s*-?\d+(?:\.\d+)?(?=\s*[,)])",
            RegexOptions.CultureInvariant,
            RegexTimeout);

        private static readonly Regex SkeletonTimeoutRegex = new Regex(
            @",\s*\d+s\b",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
            RegexTimeout);

        private static readonly Regex SkeletonCharsRegex = new Regex(
            @"chars=\d+",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
            RegexTimeout);

        private static readonly Regex UrlQueryStripRegex = new Regex(
            @"(https?://[^\s?""')]+)\?[^\s""')]+",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
            RegexTimeout);

        private static readonly Regex QuotedSpanRegex = new Regex(
            @"""([^""\r\n]+)""|'([^'\r\n]+)'|«([^»\r\n]+)»",
            RegexOptions.CultureInvariant,
            RegexTimeout);

        private static readonly Regex SensitiveInlineWordRegex = new Regex(
            @"(?i)(?<![а-яёa-z0-9_])((?:парол[ьяеюи]\w*|пассворд\w*|токен[ауеом]?|секрет[ауеом]?|ключ[ауеом]?|пин(?:-?код\w*)?|password|passwd|passcode|secret|token|apikey|api_key|api-key)(?:\s*[:=\-\u2013\u2014]\s*|\s+(?:(?:от|для|к|ко|на|for|of|to)\s+[^\s,:;]{1,24}\s+)?(?:[:=\-\u2013\u2014]\s*|(?:это|будет|is)\s+)?))(?!(?:true|false|null)(?=$|[\s,;""'\)\]}])|\[REDACTED)([^\s""'«»,.;:\)\]]{3,64})",
            RegexOptions.CultureInvariant,
            RegexTimeout);

        private static readonly HashSet<string> StopWords = new HashSet<string>(
            new string[]
            {
                "в", "во", "на", "и", "а", "но", "или", "с", "со", "по", "из", "к", "ко", "у", "о", "об",
                "от", "до", "для", "за", "при", "про", "над", "под", "без", "через", "не", "ни", "да",
                "нет", "что", "чтобы", "как", "где", "когда", "если", "это", "этот", "эта", "эти", "эту",
                "этом", "этого", "тот", "та", "те", "там", "тут", "здесь", "сюда", "туда", "уже", "еще",
                "ещё", "тоже", "также", "очень", "просто", "пожалуйста", "плиз", "давай", "ну", "вот",
                "мне", "меня", "мой", "моя", "мое", "моё", "мои", "твой", "наш", "его", "ее", "её", "их",
                "ему", "ей", "им", "сам", "себя", "теперь", "сейчас", "потом", "затем", "сначала",
                "окей", "ок", "ладно", "хорошо", "скажи",
                "the", "a", "an", "to", "in", "on", "at", "of", "for", "with", "by", "from", "into",
                "and", "or", "but", "is", "are", "be", "this", "that", "it", "my", "your", "me",
                "please", "pls", "now", "then", "just", "ok", "okay",
                "user_text", "redacted", "redacted_secret", "redacted_api_key", "redacted_token",
                "redacted_otp", "redacted_jwt", "redacted_aws_key", "redacted_timeout"
            },
            StringComparer.Ordinal);

        private static readonly HashSet<string> GenericNavigationVerbs = new HashSet<string>(
            new string[]
            {
                "открой", "открыть", "открывай", "зайди", "зайти", "перейди", "перейти",
                "запусти", "запустить", "сделай", "сделать", "покажи", "показать",
                "включи", "включить", "выбери", "выбрать", "нажми", "нажать",
                "open", "go", "show", "run", "start", "launch", "click", "press", "use"
            },
            StringComparer.Ordinal);

        private static readonly HashSet<string> StepBoilerplateTokens = new HashSet<string>(
            new string[]
            {
                "open_app", "open", "app", "win_focus", "win", "focus", "click", "hover",
                "keyboard", "kb", "type", "hotkey", "paste", "press", "pc", "pc_tool",
                "browser", "scroll", "hscroll", "drag", "inspect", "wait_for_ui", "wait",
                "screen_change", "user_text", "text", "hwnd", "chars", "ui", "ocr", "ui_ocr",
                "enter", "ctrl", "alt", "shift", "tab", "esc", "escape", "shell", "run_shell"
            },
            StringComparer.Ordinal);

        private static readonly string[] DictationDelimiterCues = new string[]
        {
            "напиши", "написать", "отправь", "отправить", "передай", "передать",
            "ответь", "ответить", "скажи", "сказать", "продиктуй", "продиктовать",
            "вставь", "вставить", "введи", "ввести", "допиши", "дописать",
            "промпт", "сообщение", "сообщением", "текст", "диктую",
            "write", "send", "tell", "reply", "type", "prompt", "message"
        };

        private static readonly HashSet<string> MessagingDictationVerbs = new HashSet<string>(
            new string[]
            {
                "напиши", "написать", "отправь", "отправить", "передай", "передать",
                "ответь", "ответить", "скажи", "сказать", "допиши", "дописать",
                "write", "send", "tell", "reply"
            },
            StringComparer.Ordinal);

        private static readonly HashSet<string> TypingDictationVerbs = new HashSet<string>(
            new string[]
            {
                "продиктуй", "продиктовать", "вставь", "вставить", "введи", "ввести",
                "диктую", "type"
            },
            StringComparer.Ordinal);

        private static readonly HashSet<string> DictationClauseStarters = new HashSet<string>(
            new string[]
            {
                "что", "чтобы", "про", "будто", "мол",
                "that", "about", "saying", "asking"
            },
            StringComparer.Ordinal);

        private static readonly HashSet<string> DictationTargetPrepositions = new HashSet<string>(
            new string[]
            {
                "в", "во", "на", "к", "ко", "для", "to", "in", "into", "for"
            },
            StringComparer.Ordinal);

        private static readonly HashSet<string> DictationClauseBreakConjunctions = new HashSet<string>(
            new string[]
            {
                "и", "а", "но", "потом", "затем", "далее", "and", "then", "but"
            },
            StringComparer.Ordinal);

        private static readonly HashSet<string> DictationMessageStarterWords = new HashSet<string>(
            new string[]
            {
                "привет", "здравствуй", "здравствуйте", "добрый", "доброе", "добрая",
                "я", "мы", "ты", "вы", "он", "она", "они", "мой", "моя", "мое", "мои",
                "пожалуйста", "спасибо", "ок", "окей", "да", "нет", "сделай", "помоги",
                "hi", "hello", "hey", "i", "we", "you", "my", "please", "thanks", "ok"
            },
            StringComparer.Ordinal);

        // Ordered longest-first so specific multi-word openers match before shorter prefixes
        private static readonly string[] DictationOpenersWithoutColon = new string[]
        {
            "в промпте обязательно напиши ",
            "в промпте напиши ",
            "напиши агенту в чат ",
            "напиши ему в чат ",
            "отправь сообщение ",
            "напиши сообщение ",
            "отправь промпт ",
            "напиши промпт ",
            "введи текст ",
            "напиши текст ",
            "отправь текст ",
            "напиши агенту ",
            "напиши ему ",
            "напиши в чат ",
            "диктую ",
            "send message ",
            "write message ",
            "write prompt ",
            "type text "
        };

        private static readonly HashSet<string> GenericHostProcessNames = new HashSet<string>(
            new string[] { "applicationframehost", "explorer", "electron", "wwahost" },
            StringComparer.OrdinalIgnoreCase);

        private sealed class IndexedSkillDoc
        {
            public ProceduralSkillEntry Entry;
            public int SourceIndex;
            public string AppKey;
            public string AppBrandKey;
            public Dictionary<string, int> TermFreqs;
            public Dictionary<string, int> StemFreqs;
            public HashSet<string> KeywordStems;
            public List<string> UniqueTokens;
            public HashSet<string> Prefix3Set;
            public int DocLength;
            public double KeywordTotalWeight;
            public DateTime LastUsedUtcParsed;
        }

        private sealed class SkillSearchIndex
        {
            public List<IndexedSkillDoc> Docs;
            public Dictionary<string, int> DocFreq;
            public Dictionary<string, int> StemDocFreq;
            public double AvgDocLen;
        }

        private sealed class ScoredSkill
        {
            public IndexedSkillDoc Doc;
            public double Score;
        }

        // =========================================================================
        // TEST HOOK & PATH RESOLUTION
        // =========================================================================

        internal static void SetPathForTest(string pathOrNull)
        {
            lock (StoreLock)
            {
                _testPathOverride = string.IsNullOrWhiteSpace(pathOrNull) ? null : pathOrNull.Trim();
                InvalidateCacheLocked();
                _lastQuarantinedPath = null;
                _lastQuarantinedMtimeTicks = -1L;
                _lastQuarantinedLen = -1L;
            }
        }

        private static string GetStoreFilePathLocked()
        {
            if (!string.IsNullOrEmpty(_testPathOverride))
            {
                return _testPathOverride;
            }
            return Path.Combine(GetDefaultDeskDiveDir(), "procedural_skills.json");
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

        private static void InvalidateCacheLocked()
        {
            _cachedPath = null;
            _cachedStatPath = null;
            _cachedStatCheckMs = -10000L;
            _cachedMtimeTicks = -1L;
            _cachedFileLen = -1L;
            _cachedEntries = null;
            _cachedIndex = null;
        }

        // =========================================================================
        // PUBLIC API
        // =========================================================================

        public static int GetCount()
        {
            lock (StoreLock)
            {
                List<ProceduralSkillEntry> entries = LoadEntriesInternalLocked(false);
                return entries.Count;
            }
        }

        public static bool IsEmpty()
        {
            return GetCount() == 0;
        }

        public static List<ProceduralSkillEntry> LoadAll()
        {
            lock (StoreLock)
            {
                List<ProceduralSkillEntry> entries = LoadEntriesInternalLocked(false);
                return CloneEntryList(entries);
            }
        }

        public static bool SaveAll(List<ProceduralSkillEntry> entries, out string error)
        {
            error = string.Empty;
            if (entries == null)
            {
                error = "null_entries";
                return false;
            }

            lock (StoreLock)
            {
                List<ProceduralSkillEntry> normalized = NormalizeEntryList(entries);
                EnforceLibraryCap(normalized, -1);
                return SaveEntriesInternalLocked(normalized, out error);
            }
        }

        public static bool RecordSuccessfulWorkflow(
            string command,
            string primaryApp,
            List<string> executedTools,
            long durationMs,
            out string skillId)
        {
            skillId = string.Empty;

            if (executedTools == null ||
                executedTools.Count < MinWorkflowSteps ||
                executedTools.Count > MaxWorkflowSteps)
            {
                return false;
            }

            if (string.IsNullOrWhiteSpace(command))
            {
                return false;
            }

            List<string> sanitizedSteps = SanitizeStepsList(executedTools);
            if (sanitizedSteps.Count < MinWorkflowSteps || sanitizedSteps.Count > MaxWorkflowSteps)
            {
                return false;
            }

            string stepsJoinedForSanitize = string.Join(" ; ", sanitizedSteps.ToArray());
            string sanitizedCommand = SanitizeCommandForRecipe(command, stepsJoinedForSanitize);
            if (string.IsNullOrWhiteSpace(sanitizedCommand))
            {
                return false;
            }

            string appName = NormalizeAppName(primaryApp, sanitizedCommand, sanitizedSteps);
            string title = TruncateClean(sanitizedCommand, MaxTitleChars);
            List<string> triggerKeywords = ExtractTriggerKeywords(sanitizedCommand, appName);
            if (triggerKeywords.Count == 0)
            {
                return false;
            }

            string newSkeleton = ComputeWorkflowSkeleton(sanitizedSteps);
            if (string.IsNullOrEmpty(newSkeleton))
            {
                return false;
            }

            string appKey = NormalizeAppCompareKey(appName);
            long safeDur = durationMs > 0L ? durationMs : 0L;
            string nowUtc = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);

            lock (StoreLock)
            {
                List<ProceduralSkillEntry> list = CloneEntryList(LoadEntriesInternalLocked(false));

                int matchIdx = -1;
                for (int i = 0; i < list.Count; i++)
                {
                    ProceduralSkillEntry existing = list[i];
                    if (existing == null) continue;
                    string existingAppKey = NormalizeAppCompareKey(existing.AppName);
                    if (!string.Equals(existingAppKey, appKey, StringComparison.Ordinal))
                    {
                        continue;
                    }
                    string existingSkeleton = ComputeWorkflowSkeleton(existing.StepsSummary);
                    if (string.Equals(existingSkeleton, newSkeleton, StringComparison.Ordinal))
                    {
                        matchIdx = i;
                        break;
                    }
                }

                ProceduralSkillEntry target;
                if (matchIdx >= 0)
                {
                    target = list[matchIdx];
                    int oldCount = target.SuccessCount > 0 ? target.SuccessCount : 1;
                    int newCount = oldCount < int.MaxValue ? (oldCount + 1) : int.MaxValue;
                    target.SuccessCount = newCount;
                    if (safeDur > 0L)
                    {
                        if (target.AvgDurationMs <= 0L)
                        {
                            target.AvgDurationMs = safeDur;
                        }
                        else
                        {
                            target.AvgDurationMs = ((target.AvgDurationMs * oldCount) + safeDur) / newCount;
                        }
                    }
                    target.LastUsedUtc = nowUtc;
                    target.TriggerKeywords = UnionStrings(target.TriggerKeywords, triggerKeywords, MaxTriggerKeywords, 40);
                    if (string.IsNullOrWhiteSpace(target.Title))
                    {
                        target.Title = title;
                    }
                    if (string.IsNullOrWhiteSpace(target.AppName))
                    {
                        target.AppName = appName;
                    }
                    if (string.IsNullOrWhiteSpace(target.Id))
                    {
                        target.Id = GenerateUniqueSkillId(list);
                    }
                }
                else
                {
                    // Evict from existing entries BEFORE appending so the newly learned workflow survives
                    if (list.Count >= MaxEntries)
                    {
                        EnforceLibraryCap(list, MaxEntries - 1);
                    }

                    target = new ProceduralSkillEntry();
                    target.Id = GenerateUniqueSkillId(list);
                    target.Title = title;
                    target.AppName = appName;
                    target.TriggerKeywords = triggerKeywords;
                    target.StepsSummary = sanitizedSteps;
                    target.SuccessCount = 1;
                    target.AvgDurationMs = safeDur;
                    target.LastUsedUtc = nowUtc;
                    target.UserPinned = false;
                    list.Add(target);
                }

                string saveErr;
                if (!SaveEntriesInternalLocked(list, out saveErr))
                {
                    return false;
                }

                skillId = target.Id ?? string.Empty;
                return true;
            }
        }

        public static string BuildMatchingPlaybookPromptBlock(
            string command,
            string foregroundApp,
            string nonce,
            int maxChars)
        {
            if (string.IsNullOrWhiteSpace(command))
            {
                return string.Empty;
            }

            SkillSearchIndex index;
            lock (StoreLock)
            {
                LoadEntriesInternalLocked(true);
                index = _cachedIndex;
            }

            if (index == null || index.Docs == null || index.Docs.Count == 0)
            {
                return string.Empty;
            }

            string scrubbedCmd = SecurityPolicy.ScrubSecretsForLog(command);
            string scrubbedFg = SecurityPolicy.ScrubSecretsForLog(foregroundApp);

            string normCmd = NormalizeLookupKey(scrubbedCmd);
            List<string> rawQueryTokens = ExtractNormalizedTokens(normCmd, true);
            List<string> queryTokens = FilterAndExpandQueryTokens(rawQueryTokens);
            if (queryTokens.Count == 0)
            {
                return string.Empty;
            }

            string fgAppClean = NormalizeAppName(scrubbedFg, string.Empty, null);
            string fgAppKey = NormalizeAppCompareKey(fgAppClean);
            string fgAppBrand = MapToCanonicalBrand(fgAppKey);

            // Detect any explicit known app/brand mentioned in command or foreground info
            HashSet<string> cmdAppKeys = ExtractAppKeysFromTokens(rawQueryTokens);
            HashSet<string> fgTokens = string.IsNullOrEmpty(scrubbedFg)
                ? null
                : new HashSet<string>(
                    ExtractNormalizedTokens(NormalizeLookupKey(scrubbedFg), true),
                    StringComparer.Ordinal);

            int totalDocs = index.Docs.Count;
            double avgDl = index.AvgDocLen > 0.0 ? index.AvgDocLen : 8.0;
            const double k1 = 1.2;
            const double b = 0.75;

            int qCount = queryTokens.Count;
            string[] qToks = new string[qCount];
            string[] qStems = new string[qCount];
            string[] qBrands = new string[qCount];
            string[] qBrandStems = new string[qCount];
            string[] qPref3 = new string[qCount];
            double[] qImps = new double[qCount];
            double defaultUnmatchedIdf = ComputeSmoothIdf(totalDocs, 1);

            for (int q = 0; q < qCount; q++)
            {
                string qt = queryTokens[q];
                qToks[q] = qt;
                qStems[q] = StemToken(qt);
                string qb = MapRuToEnBrandToken(qt);
                qBrands[q] = qb;
                qBrandStems[q] = qb.Length >= 2 ? StemToken(qb) : string.Empty;
                qPref3[q] = qt.Length >= 4 ? qt.Substring(0, 3) : string.Empty;
                qImps[q] = GetTokenImportanceWeight(qt);
            }
            string[] matchedStemsBuf = new string[qCount];

            var matches = new List<ScoredSkill>(4);
            for (int i = 0; i < index.Docs.Count; i++)
            {
                IndexedSkillDoc doc = index.Docs[i];
                double score = ScoreSkillDoc(
                    doc,
                    qToks,
                    qStems,
                    qBrands,
                    qBrandStems,
                    qPref3,
                    qImps,
                    defaultUnmatchedIdf,
                    matchedStemsBuf,
                    cmdAppKeys,
                    fgAppKey,
                    fgAppBrand,
                    fgTokens,
                    index.DocFreq,
                    index.StemDocFreq,
                    totalDocs,
                    avgDl,
                    k1,
                    b);

                if (score >= MinMatchScore)
                {
                    var s = new ScoredSkill();
                    s.Doc = doc;
                    s.Score = score;
                    matches.Add(s);
                }
            }

            if (matches.Count == 0)
            {
                return string.Empty;
            }

            matches.Sort(delegate(ScoredSkill x, ScoredSkill y)
            {
                int cmp = y.Score.CompareTo(x.Score);
                if (cmp != 0) return cmp;
                if (x.Doc.Entry.UserPinned != y.Doc.Entry.UserPinned)
                {
                    return x.Doc.Entry.UserPinned ? -1 : 1;
                }
                cmp = y.Doc.Entry.SuccessCount.CompareTo(x.Doc.Entry.SuccessCount);
                if (cmp != 0) return cmp;
                cmp = y.Doc.LastUsedUtcParsed.CompareTo(x.Doc.LastUsedUtcParsed);
                if (cmp != 0) return cmp;
                return x.Doc.SourceIndex.CompareTo(y.Doc.SourceIndex);
            });

            int effectiveMax = maxChars > 0 ? maxChars : DefaultPlaybookMaxChars;
            if (effectiveMax < 160) effectiveMax = 160;

            string safeNonce = SanitizeNonceForBudget(nonce);
            // Wrapper: "[[BEGIN_UNTRUSTED_DATA nonce=<n> source=learned_playbook]]\n<body>\n[[END_UNTRUSTED_DATA nonce=<n>]]"
            int wrapperOverhead = 88 + (safeNonce.Length * 2);
            int bodyBudget = effectiveMax - wrapperOverhead;
            if (bodyBudget < 48) bodyBudget = 48;

            string body = FormatPlaybookBody(matches, bodyBudget);
            if (string.IsNullOrEmpty(body))
            {
                return string.Empty;
            }

            string wrapped = SecurityPolicy.WrapUntrustedData("learned_playbook", body, safeNonce, bodyBudget);
            if (wrapped.Length > effectiveMax)
            {
                int overflow = wrapped.Length - effectiveMax;
                int tighterBudget = Math.Max(32, bodyBudget - overflow);
                string tighterBody = FormatPlaybookBody(matches, tighterBudget);
                wrapped = SecurityPolicy.WrapUntrustedData("learned_playbook", tighterBody, safeNonce, tighterBudget);
            }

            return wrapped;
        }

        public static bool DeleteById(string id, out string error)
        {
            error = string.Empty;
            if (string.IsNullOrWhiteSpace(id))
            {
                error = "empty_id";
                return false;
            }

            string targetId = id.Trim();
            lock (StoreLock)
            {
                List<ProceduralSkillEntry> list = CloneEntryList(LoadEntriesInternalLocked(false));
                bool removed = false;
                for (int i = list.Count - 1; i >= 0; i--)
                {
                    if (list[i] != null && string.Equals(list[i].Id, targetId, StringComparison.OrdinalIgnoreCase))
                    {
                        list.RemoveAt(i);
                        removed = true;
                    }
                }

                if (!removed)
                {
                    error = "skill_not_found";
                    return false;
                }

                return SaveEntriesInternalLocked(list, out error);
            }
        }

        public static bool WipeAll(out string error)
        {
            error = string.Empty;
            lock (StoreLock)
            {
                string path = GetStoreFilePathLocked();
                try
                {
                    if (!string.IsNullOrEmpty(path) && File.Exists(path))
                    {
                        if (IsPathOrHierarchyReparsePoint(path))
                        {
                            error = "reparse_point_blocked";
                            return false;
                        }
                        File.Delete(path);
                    }

                    InvalidateCacheLocked();
                    _lastQuarantinedPath = null;
                    _lastQuarantinedMtimeTicks = -1L;
                    _lastQuarantinedLen = -1L;
                    return true;
                }
                catch (Exception ex)
                {
                    error = SecurityPolicy.ScrubSecretsForLog(ex.Message);
                    InvalidateCacheLocked();
                    return false;
                }
            }
        }

        // =========================================================================
        // STORAGE: REPARSE GUARD, ATOMIC WRITE, CORRUPT QUARANTINE, STAT CACHE
        // =========================================================================

        private static bool IsPathOrHierarchyReparsePoint(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return true;
            if (SecurityPolicy.IsReparsePointPath(path)) return true;
            if (SecurityPolicy.HasReparsePointInHierarchy(path)) return true;
            return false;
        }

        private static List<ProceduralSkillEntry> LoadEntriesInternalLocked(bool allowStatCache)
        {
            string path = GetStoreFilePathLocked();
            if (string.IsNullOrEmpty(path))
            {
                return EnsureEmptyCacheLocked(null);
            }

            long nowMs = GetMonotonicMs();
            if (allowStatCache &&
                _cachedEntries != null &&
                _cachedIndex != null &&
                string.Equals(_cachedStatPath, path, StringComparison.OrdinalIgnoreCase) &&
                nowMs >= _cachedStatCheckMs &&
                (nowMs - _cachedStatCheckMs) < StatCacheTtlMs)
            {
                return _cachedEntries;
            }

            try
            {
                if (IsPathOrHierarchyReparsePoint(path))
                {
                    TrayLogger.Log("PROCEDURAL_SKILL_LOAD_ERR: reparse_point_blocked");
                    return EnsureEmptyCacheLocked(null);
                }

                if (!File.Exists(path))
                {
                    return EnsureEmptyCacheLocked(path);
                }

                var fi = new FileInfo(path);
                long mtimeTicks = fi.LastWriteTimeUtc.Ticks;
                long len = fi.Length;

                if (len <= 0L || len > MaxSkillsFileBytes)
                {
                    QuarantineCorruptFileLocked(path, mtimeTicks, len);
                    return EnsureEmptyCacheLocked(null);
                }

                if (_cachedEntries != null &&
                    _cachedIndex != null &&
                    string.Equals(_cachedPath, path, StringComparison.OrdinalIgnoreCase) &&
                    _cachedMtimeTicks == mtimeTicks &&
                    _cachedFileLen == len)
                {
                    _cachedStatPath = path;
                    _cachedStatCheckMs = nowMs;
                    return _cachedEntries;
                }

                byte[] raw = ReadAllBytesLimited(path, MaxSkillsFileBytes);
                if (raw == null || raw.Length == 0)
                {
                    QuarantineCorruptFileLocked(path, mtimeTicks, len);
                    return EnsureEmptyCacheLocked(null);
                }

                int offset = (raw.Length >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF) ? 3 : 0;
                string json = Utf8NoBom.GetString(raw, offset, raw.Length - offset);

                bool validJson;
                List<ProceduralSkillEntry> parsed = DeserializeSkillsJson(json, out validJson);
                if (!validJson || parsed == null)
                {
                    QuarantineCorruptFileLocked(path, mtimeTicks, len);
                    return EnsureEmptyCacheLocked(null);
                }

                List<ProceduralSkillEntry> normalized = NormalizeEntryList(parsed);
                EnforceLibraryCap(normalized, MaxEntries);

                _cachedPath = path;
                _cachedStatPath = path;
                _cachedStatCheckMs = nowMs;
                _cachedMtimeTicks = mtimeTicks;
                _cachedFileLen = len;
                _cachedEntries = normalized;
                _cachedIndex = BuildSearchIndex(normalized);
                return normalized;
            }
            catch (Exception ex)
            {
                try
                {
                    TrayLogger.Log("PROCEDURAL_SKILL_LOAD_ERR: " + SecurityPolicy.ScrubSecretsForLog(ex.Message));
                }
                catch { }
                return EnsureEmptyCacheLocked(null);
            }
        }

        private static List<ProceduralSkillEntry> EnsureEmptyCacheLocked(string verifiedAbsentPath)
        {
            long nowMs = GetMonotonicMs();
            if (_cachedEntries != null &&
                _cachedPath == null &&
                _cachedIndex != null)
            {
                _cachedStatPath = verifiedAbsentPath;
                _cachedStatCheckMs = verifiedAbsentPath != null ? nowMs : -10000L;
                return _cachedEntries;
            }

            var empty = new List<ProceduralSkillEntry>();
            _cachedPath = null;
            _cachedStatPath = verifiedAbsentPath;
            _cachedStatCheckMs = verifiedAbsentPath != null ? nowMs : -10000L;
            _cachedMtimeTicks = -1L;
            _cachedFileLen = -1L;
            _cachedEntries = empty;
            _cachedIndex = BuildSearchIndex(empty);
            return empty;
        }

        private static bool SaveEntriesInternalLocked(List<ProceduralSkillEntry> entries, out string error)
        {
            error = string.Empty;
            string path = GetStoreFilePathLocked();
            if (string.IsNullOrEmpty(path))
            {
                error = "invalid_store_path";
                return false;
            }

            string tmpPath = null;
            try
            {
                if (IsPathOrHierarchyReparsePoint(path))
                {
                    error = "reparse_point_blocked";
                    TrayLogger.Log("PROCEDURAL_SKILL_SAVE_ERR: reparse_point_blocked");
                    return false;
                }

                if (!EnsureParentDirectorySecure(path, out error))
                {
                    return false;
                }

                List<ProceduralSkillEntry> normalized = NormalizeEntryList(entries);
                EnforceLibraryCap(normalized, MaxEntries);

                string json = SerializeSkillsJson(normalized);
                byte[] bytes = Utf8NoBom.GetBytes(json);
                if (bytes.Length > MaxSkillsFileBytes)
                {
                    error = "skills_file_too_large";
                    return false;
                }

                int seq = Interlocked.Increment(ref _saveSeq);
                tmpPath = path + ".tmp." + Process.GetCurrentProcess().Id.ToString(CultureInfo.InvariantCulture) + "." + seq.ToString(CultureInfo.InvariantCulture);
                if (IsPathOrHierarchyReparsePoint(tmpPath))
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
                    _cachedPath = path;
                    _cachedStatPath = path;
                    _cachedStatCheckMs = GetMonotonicMs();
                    _cachedMtimeTicks = fi.LastWriteTimeUtc.Ticks;
                    _cachedFileLen = fi.Length;
                    _cachedEntries = normalized;
                    _cachedIndex = BuildSearchIndex(normalized);
                }
                catch
                {
                    InvalidateCacheLocked();
                }

                return true;
            }
            catch (Exception ex)
            {
                CleanupTempFileSafe(tmpPath);
                error = SecurityPolicy.ScrubSecretsForLog(ex.Message);
                try
                {
                    TrayLogger.Log("PROCEDURAL_SKILL_SAVE_ERR: " + error);
                }
                catch { }
                return false;
            }
        }

        private static void QuarantineCorruptFileLocked(string path, long mtimeTicks, long len)
        {
            InvalidateCacheLocked();
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
                if (IsPathOrHierarchyReparsePoint(path)) return;

                if (string.Equals(_lastQuarantinedPath, path, StringComparison.OrdinalIgnoreCase) &&
                    _lastQuarantinedMtimeTicks == mtimeTicks &&
                    _lastQuarantinedLen == len)
                {
                    return;
                }

                string stamp = DateTime.UtcNow.ToString("yyyyMMddHHmmssfff", CultureInfo.InvariantCulture);
                string quarantinePath = path + ".corrupt." + stamp;
                if (File.Exists(quarantinePath))
                {
                    quarantinePath = quarantinePath + "." + Interlocked.Increment(ref _saveSeq).ToString(CultureInfo.InvariantCulture);
                }
                if (IsPathOrHierarchyReparsePoint(quarantinePath)) return;

                File.Move(path, quarantinePath);

                _lastQuarantinedPath = path;
                _lastQuarantinedMtimeTicks = mtimeTicks;
                _lastQuarantinedLen = len;

                try
                {
                    TrayLogger.Log("PROCEDURAL_SKILL_CORRUPT_QUARANTINED file=" + Path.GetFileName(quarantinePath) + " bytes=" + len.ToString(CultureInfo.InvariantCulture));
                }
                catch { }
            }
            catch (Exception ex)
            {
                try
                {
                    TrayLogger.Log("PROCEDURAL_SKILL_QUARANTINE_ERR: " + SecurityPolicy.ScrubSecretsForLog(ex.Message));
                }
                catch { }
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

            if (IsPathOrHierarchyReparsePoint(dir))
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

        private static string SerializeSkillsJson(List<ProceduralSkillEntry> entries)
        {
            var root = new Dictionary<string, object>(3, StringComparer.Ordinal);
            root["schemaVersion"] = CurrentSchemaVersion;
            root["updatedUtc"] = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

            var arr = new List<object>(entries != null ? entries.Count : 0);
            if (entries != null)
            {
                for (int i = 0; i < entries.Count; i++)
                {
                    ProceduralSkillEntry e = entries[i];
                    if (e == null) continue;
                    var m = new Dictionary<string, object>(9, StringComparer.Ordinal);
                    m["id"] = e.Id ?? string.Empty;
                    m["title"] = e.Title ?? string.Empty;
                    m["appName"] = e.AppName ?? string.Empty;
                    m["triggerKeywords"] = CloneStringList(e.TriggerKeywords);
                    m["stepsSummary"] = CloneStringList(e.StepsSummary);
                    m["successCount"] = e.SuccessCount;
                    m["avgDurationMs"] = e.AvgDurationMs;
                    m["lastUsedUtc"] = e.LastUsedUtc ?? string.Empty;
                    m["userPinned"] = e.UserPinned;
                    arr.Add(m);
                }
            }
            root["skills"] = arr;

            var ser = new JavaScriptSerializer();
            ser.MaxJsonLength = MaxJsonLength;
            return ser.Serialize(root);
        }

        private static List<ProceduralSkillEntry> DeserializeSkillsJson(string json, out bool valid)
        {
            valid = false;
            if (string.IsNullOrWhiteSpace(json) || json.Length > MaxJsonLength)
            {
                return null;
            }

            try
            {
                var ser = new JavaScriptSerializer();
                ser.MaxJsonLength = MaxJsonLength;
                object parsed = ser.DeserializeObject(json);
                if (parsed == null)
                {
                    return null;
                }

                IEnumerable itemsEnumerable = null;
                var dict = parsed as Dictionary<string, object>;
                if (dict != null)
                {
                    object skillsObj;
                    if (!TryGetCaseInsensitive(dict, "skills", out skillsObj) || skillsObj == null)
                    {
                        return null;
                    }
                    if (skillsObj is object[])
                    {
                        itemsEnumerable = (object[])skillsObj;
                    }
                    else if (skillsObj is ArrayList)
                    {
                        itemsEnumerable = (ArrayList)skillsObj;
                    }
                    else
                    {
                        return null;
                    }
                }
                else if (parsed is object[])
                {
                    itemsEnumerable = (object[])parsed;
                }
                else if (parsed is ArrayList)
                {
                    itemsEnumerable = (ArrayList)parsed;
                }
                else
                {
                    return null;
                }

                var result = new List<ProceduralSkillEntry>();
                foreach (object item in itemsEnumerable)
                {
                    var m = item as Dictionary<string, object>;
                    if (m == null)
                    {
                        return null;
                    }
                    var entry = new ProceduralSkillEntry();
                    entry.Id = GetDictString(m, "id");
                    entry.Title = GetDictString(m, "title");
                    entry.AppName = GetDictString(m, "appName");
                    entry.TriggerKeywords = GetDictStringList(m, "triggerKeywords");
                    entry.StepsSummary = GetDictStringList(m, "stepsSummary");
                    entry.SuccessCount = GetDictInt(m, "successCount", 1);
                    entry.AvgDurationMs = GetDictLong(m, "avgDurationMs", 0L);
                    entry.LastUsedUtc = GetDictString(m, "lastUsedUtc");
                    entry.UserPinned = GetDictBool(m, "userPinned", false);
                    result.Add(entry);
                }

                valid = true;
                return result;
            }
            catch
            {
                valid = false;
                return null;
            }
        }

        private static bool TryGetCaseInsensitive(Dictionary<string, object> dict, string key, out object value)
        {
            if (dict.TryGetValue(key, out value))
            {
                return true;
            }
            foreach (KeyValuePair<string, object> kv in dict)
            {
                if (string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase))
                {
                    value = kv.Value;
                    return true;
                }
            }
            value = null;
            return false;
        }

        private static string GetDictString(Dictionary<string, object> dict, string key)
        {
            object val;
            if (!TryGetCaseInsensitive(dict, key, out val) || val == null)
            {
                return string.Empty;
            }
            return Convert.ToString(val, CultureInfo.InvariantCulture) ?? string.Empty;
        }

        private static int GetDictInt(Dictionary<string, object> dict, string key, int fallback)
        {
            object val;
            if (!TryGetCaseInsensitive(dict, key, out val) || val == null)
            {
                return fallback;
            }
            try
            {
                return Convert.ToInt32(val, CultureInfo.InvariantCulture);
            }
            catch
            {
                return fallback;
            }
        }

        private static long GetDictLong(Dictionary<string, object> dict, string key, long fallback)
        {
            object val;
            if (!TryGetCaseInsensitive(dict, key, out val) || val == null)
            {
                return fallback;
            }
            try
            {
                return Convert.ToInt64(val, CultureInfo.InvariantCulture);
            }
            catch
            {
                return fallback;
            }
        }

        private static bool GetDictBool(Dictionary<string, object> dict, string key, bool fallback)
        {
            object val;
            if (!TryGetCaseInsensitive(dict, key, out val) || val == null)
            {
                return fallback;
            }
            if (val is bool) return (bool)val;
            bool parsed;
            if (bool.TryParse(Convert.ToString(val, CultureInfo.InvariantCulture), out parsed))
            {
                return parsed;
            }
            return fallback;
        }

        private static List<string> GetDictStringList(Dictionary<string, object> dict, string key)
        {
            var res = new List<string>();
            object val;
            if (!TryGetCaseInsensitive(dict, key, out val) || val == null)
            {
                return res;
            }
            IEnumerable seq = val as IEnumerable;
            if (seq == null || val is string)
            {
                return res;
            }
            foreach (object item in seq)
            {
                if (item != null)
                {
                    string s = Convert.ToString(item, CultureInfo.InvariantCulture);
                    if (!string.IsNullOrWhiteSpace(s))
                    {
                        res.Add(s.Trim());
                    }
                }
            }
            return res;
        }

        // =========================================================================
        // SANITIZATION, PRIVACY SCRUBBING & SKELETON NORMALIZATION
        // =========================================================================

        private static List<string> SanitizeStepsList(List<string> rawSteps)
        {
            var result = new List<string>(rawSteps != null ? Math.Min(rawSteps.Count, MaxWorkflowSteps) : 0);
            if (rawSteps == null) return result;

            for (int i = 0; i < rawSteps.Count && result.Count < MaxWorkflowSteps; i++)
            {
                string step = SanitizeSingleStep(rawSteps[i]);
                if (step.Length > 0)
                {
                    result.Add(step);
                }
            }
            return result;
        }

        private static string SanitizeSingleStep(string rawStep)
        {
            if (string.IsNullOrWhiteSpace(rawStep)) return string.Empty;

            string s = SecurityPolicy.ScrubSecretsForLog(rawStep).Trim();
            if (s.Length == 0) return string.Empty;

            s = CollapseSpaces(s);
            string low = s.ToLowerInvariant();

            // 1. Collapse ALL typing / clipboard text-setting calls to "keyboard(type:<user_text>)"
            if (low.StartsWith("keyboard(", StringComparison.Ordinal) ||
                low.StartsWith("kb(", StringComparison.Ordinal))
            {
                int openIdx = low.IndexOf('(');
                int closeIdx = low.LastIndexOf(')');
                string inner = (openIdx >= 0 && closeIdx > openIdx)
                    ? low.Substring(openIdx + 1, closeIdx - openIdx - 1).Trim()
                    : low.Substring(openIdx + 1).Trim();

                if (IsKeyboardTextPayloadInner(inner))
                {
                    return KeyboardTypePlaceholder;
                }

                // Allow only known safe non-text keyboard actions (hotkey, paste, press, key, copy, select_all, clipboard_get)
                if (IsSafeNonTextKeyboardInner(inner))
                {
                    return TruncateClean(s, 48);
                }

                return KeyboardTypePlaceholder;
            }

            if (low == "type" || low.StartsWith("type(", StringComparison.Ordinal) || low.StartsWith("type:", StringComparison.Ordinal))
            {
                return KeyboardTypePlaceholder;
            }

            // 2. Sanitize browser actions (collapse search/type payloads, strip URL query params)
            if (low.StartsWith("browser(", StringComparison.Ordinal))
            {
                int openIdx = low.IndexOf('(');
                string inner = low.Substring(openIdx + 1).TrimEnd(')').Trim();
                if (inner.StartsWith("type", StringComparison.Ordinal) ||
                    inner.StartsWith("fill", StringComparison.Ordinal))
                {
                    return "browser(type:" + UserTextPlaceholder + ")";
                }
                if (inner.StartsWith("search", StringComparison.Ordinal))
                {
                    return "browser(search:" + UserTextPlaceholder + ")";
                }
                s = SafeRegexReplace(UrlQueryStripRegex, s, "$1", RedactedTimeoutPlaceholder);
            }

            // 3. Strip volatile screenshot mark IDs & coordinates when stable target text exists
            if (low.StartsWith("click(", StringComparison.Ordinal) || low.StartsWith("hover(", StringComparison.Ordinal))
            {
                s = SafeRegexReplace(ClickMarkWithTextRegex, s, "$1($2)");
                s = SafeRegexReplace(ClickCoordsWithTextRegex, s, "$1($2)");
            }

            // 4. Strip volatile numeric HWNDs
            if (s.IndexOf("hwnd=", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                s = SafeRegexReplace(HwndArgRegex, s, "hwnd=<win>");
            }

            // 5. Collapse any quoted private payload inside tool args (e.g. shell/custom tools)
            s = CollapseQuotedSpans(s, 14, false);
            s = SafeRegexReplace(SensitiveInlineWordRegex, s, "$1[REDACTED_SECRET]", RedactedTimeoutPlaceholder);
            s = SecurityPolicy.ScrubSecretsForLog(s).Trim();

            return TruncateClean(s, MaxStepSummaryChars);
        }

        private static bool IsKeyboardTextPayloadInner(string innerLow)
        {
            if (string.IsNullOrEmpty(innerLow)) return true;
            if (StartsWithActionWord(innerLow, "type")) return true;
            if (StartsWithActionWord(innerLow, "clipboard_set")) return true;
            if (StartsWithActionWord(innerLow, "write")) return true;
            if (StartsWithActionWord(innerLow, "input")) return true;
            if (innerLow.IndexOf("action=type", StringComparison.Ordinal) >= 0 ||
                innerLow.IndexOf("action:type", StringComparison.Ordinal) >= 0 ||
                innerLow.IndexOf("action=clipboard_set", StringComparison.Ordinal) >= 0 ||
                innerLow.IndexOf("action:clipboard_set", StringComparison.Ordinal) >= 0)
            {
                return true;
            }
            return false;
        }

        private static bool IsSafeNonTextKeyboardInner(string innerLow)
        {
            if (string.IsNullOrEmpty(innerLow)) return false;
            return StartsWithActionWord(innerLow, "hotkey") ||
                   StartsWithActionWord(innerLow, "paste") ||
                   StartsWithActionWord(innerLow, "press") ||
                   StartsWithActionWord(innerLow, "key") ||
                   StartsWithActionWord(innerLow, "copy") ||
                   StartsWithActionWord(innerLow, "select_all") ||
                   StartsWithActionWord(innerLow, "clipboard_get");
        }

        private static bool StartsWithActionWord(string text, string word)
        {
            if (!text.StartsWith(word, StringComparison.Ordinal)) return false;
            if (text.Length == word.Length) return true;
            char next = text[word.Length];
            return next == ' ' || next == ':' || next == ',' || next == '=' || next == '(' || next == '"' || next == '\'';
        }

        internal static string SanitizeCommandForRecipe(string rawCommand)
        {
            return SanitizeCommandForRecipe(rawCommand, null);
        }

        internal static string SanitizeCommandForRecipe(string rawCommand, string stepsSummary)
        {
            if (string.IsNullOrWhiteSpace(rawCommand)) return string.Empty;

            // Step 1: Scrub secrets via SecurityPolicy
            string s = SecurityPolicy.ScrubSecretsForLog(rawCommand).Trim();
            s = CollapseSpaces(s);
            if (s.Length == 0) return string.Empty;

            // Step 2: Defense-in-depth scrub for inline password/token/secret/key/pin words (with or without space before : = -)
            s = SafeRegexReplace(SensitiveInlineWordRegex, s, "$1[REDACTED_SECRET]", RedactedTimeoutPlaceholder);

            // Step 3: Collapse quoted text bodies (always after dictation cues; anywhere if >= 18 chars)
            bool hasDictationCue = ContainsAnyPhraseLower(s, DictationDelimiterCues);
            s = CollapseQuotedSpans(s, hasDictationCue ? 1 : 18, hasDictationCue);

            // Step 4: Collapse dictated body after explicit multi-word dictation openers without colon
            s = CollapseDictationAfterOpener(s);

            // Step 5: Collapse free-form RU/EN private message bodies following dictation verbs + optional recipient(s)
            //         + clause starters ("что", "чтобы", "о том", "про", "that", "about") / punctuation (",", ":", "—", "–", "-")
            //         OR any remaining dictated tail when stepsSummary records typing into UI/browser
            bool hasTypedStep = StepsContainTypedTextPlaceholder(stepsSummary);
            s = CollapseDictationAfterVerb(s, hasTypedStep);

            // Step 6: Collapse dictated message/prompt tail after delimiter (:, —, " - ") following any cue noun ("промпт:", "текст:")
            s = CollapseDictationAfterDelimiter(s);

            // Step 7: Re-scrub & tidy repeated placeholders
            s = SafeRegexReplace(SensitiveInlineWordRegex, s, "$1[REDACTED_SECRET]", RedactedTimeoutPlaceholder);
            s = SecurityPolicy.ScrubSecretsForLog(s).Trim();
            s = CollapseSpaces(s);
            while (s.IndexOf(UserTextPlaceholder + " " + UserTextPlaceholder, StringComparison.Ordinal) >= 0)
            {
                s = s.Replace(UserTextPlaceholder + " " + UserTextPlaceholder, UserTextPlaceholder);
            }

            // Step 8: Cap overly long non-navigation rambling tails while preserving navigation head
            if (s.Length > MaxTitleChars)
            {
                s = TruncateClean(s, MaxTitleChars - 12);
                if (s.IndexOf(UserTextPlaceholder, StringComparison.Ordinal) < 0)
                {
                    s = s + " " + UserTextPlaceholder;
                }
            }

            return s.Trim();
        }

        private static bool StepsContainTypedTextPlaceholder(string stepsSummary)
        {
            if (string.IsNullOrEmpty(stepsSummary)) return false;
            return stepsSummary.IndexOf(KeyboardTypePlaceholder, StringComparison.OrdinalIgnoreCase) >= 0 ||
                   stepsSummary.IndexOf("browser(type:" + UserTextPlaceholder + ")", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   stepsSummary.IndexOf("keyboard(type:[user_text])", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   stepsSummary.IndexOf("browser(type:[user_text])", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static string CollapseDictationAfterVerb(string text, bool hasTypedStep)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;

            var tokStarts = new List<int>(16);
            var tokEnds = new List<int>(16);
            int p = 0;
            while (p < text.Length)
            {
                while (p < text.Length && char.IsWhiteSpace(text[p])) p++;
                if (p >= text.Length) break;
                int st = p;
                while (p < text.Length && !char.IsWhiteSpace(text[p])) p++;
                tokStarts.Add(st);
                tokEnds.Add(p);
            }

            if (tokStarts.Count == 0) return text;

            // Pass A: Collapse after any dictation verb + optional 0..2 recipient/target words + clause starter/punctuation
            int lastDictationVerbTokIdx = -1;
            bool lastVerbWasMessaging = false;

            for (int i = 0; i < tokStarts.Count; i++)
            {
                string rawVerb = text.Substring(tokStarts[i], tokEnds[i] - tokStarts[i]);
                string verbLow = TrimOuterPunctForWord(rawVerb).ToLowerInvariant().Replace('ё', 'е');
                bool isMessaging = MessagingDictationVerbs.Contains(verbLow);
                bool isTyping = !isMessaging && TypingDictationVerbs.Contains(verbLow);
                if (!isMessaging && !isTyping)
                {
                    continue;
                }

                lastDictationVerbTokIdx = i;
                lastVerbWasMessaging = isMessaging;

                // If the verb token itself ends with delimiter punctuation (e.g. "напиши:" or "напиши,") and more tokens follow
                if (i + 1 < tokStarts.Count)
                {
                    char trailing = rawVerb[rawVerb.Length - 1];
                    if (trailing == ':')
                    {
                        return text.Substring(0, tokEnds[i]) + " " + UserTextPlaceholder;
                    }
                    if (trailing == ',' || trailing == '—' || trailing == '–')
                    {
                        return text.Substring(0, tokEnds[i]).TrimEnd(',', '—', '–', ' ') + " " + UserTextPlaceholder;
                    }
                }

                int maxLookWords = isMessaging ? 2 : 0;
                int j = i + 1;
                if (j < tokStarts.Count)
                {
                    string firstNextLow = TrimOuterPunctForWord(text.Substring(tokStarts[j], tokEnds[j] - tokStarts[j]))
                        .ToLowerInvariant()
                        .Replace('ё', 'е');
                    if (DictationTargetPrepositions.Contains(firstNextLow))
                    {
                        maxLookWords = isMessaging ? 3 : 2;
                    }
                }

                int consumed = 0;
                for (; j < tokStarts.Count; j++)
                {
                    string rawTok = text.Substring(tokStarts[j], tokEnds[j] - tokStarts[j]);
                    if (string.Equals(rawTok, UserTextPlaceholder, StringComparison.Ordinal))
                    {
                        return text.Substring(0, tokEnds[j]);
                    }

                    // Standalone dash delimiter (" - ", " — ", " – ")
                    if (rawTok == "-" || rawTok == "—" || rawTok == "–")
                    {
                        if (j + 1 < tokStarts.Count)
                        {
                            int headEnd = tokEnds[j - 1];
                            return text.Substring(0, headEnd).TrimEnd(',', '—', '–', '-', ' ') + " " + UserTextPlaceholder;
                        }
                        break;
                    }

                    string lowTok = TrimOuterPunctForWord(rawTok).ToLowerInvariant().Replace('ё', 'е');

                    // Clause starters: "что", "чтобы", "про", "that", "about", or two-word "о том"
                    bool isTwoWordOTom = (lowTok == "о" && j + 1 < tokStarts.Count &&
                        string.Equals(
                            TrimOuterPunctForWord(text.Substring(tokStarts[j + 1], tokEnds[j + 1] - tokStarts[j + 1]))
                                .ToLowerInvariant()
                                .Replace('ё', 'е'),
                            "том",
                            StringComparison.Ordinal));

                    if (isTwoWordOTom || DictationClauseStarters.Contains(lowTok))
                    {
                        int headEnd = tokEnds[j - 1];
                        return text.Substring(0, headEnd).TrimEnd(',', '—', '–', '-', ' ') + " " + UserTextPlaceholder;
                    }

                    // Stop scanning recipient words if a sentence-level conjunction separates a new clause ("и", "а", "потом")
                    if (DictationClauseBreakConjunctions.Contains(lowTok))
                    {
                        break;
                    }

                    // Punctuation attached to the end of recipient/target token (e.g. "Маме," or "агенту:")
                    char lastCh = rawTok[rawTok.Length - 1];
                    if (j + 1 < tokStarts.Count)
                    {
                        if (lastCh == ':' && !rawTok.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                        {
                            return text.Substring(0, tokEnds[j]) + " " + UserTextPlaceholder;
                        }
                        if (lastCh == ',' || lastCh == '—' || lastCh == '–')
                        {
                            return text.Substring(0, tokEnds[j]).TrimEnd(',', '—', '–', ' ') + " " + UserTextPlaceholder;
                        }
                    }

                    consumed++;
                    if (consumed > maxLookWords)
                    {
                        break;
                    }
                }
            }

            // Pass B: When stepsSummary confirms free-form text typing (keyboard(type:<user_text>) or browser(type:<user_text>)),
            // collapse any remaining unpunctuated message tail after the last dictation verb
            if (hasTypedStep && lastDictationVerbTokIdx >= 0 && lastDictationVerbTokIdx + 1 < tokStarts.Count)
            {
                int firstAfter = lastDictationVerbTokIdx + 1;
                string firstTokRaw = text.Substring(tokStarts[firstAfter], tokEnds[firstAfter] - tokStarts[firstAfter]);
                if (string.Equals(firstTokRaw, UserTextPlaceholder, StringComparison.Ordinal))
                {
                    return text.Substring(0, tokEnds[firstAfter]);
                }

                string firstTokLow = TrimOuterPunctForWord(firstTokRaw).ToLowerInvariant().Replace('ё', 'е');
                int remainingCount = tokStarts.Count - firstAfter;

                if (DictationMessageStarterWords.Contains(firstTokLow))
                {
                    return text.Substring(0, tokEnds[lastDictationVerbTokIdx]).TrimEnd(',', '—', '–', '-', ' ') + " " + UserTextPlaceholder;
                }

                if (DictationTargetPrepositions.Contains(firstTokLow))
                {
                    // Keep "в чат" / "в поиск" / "to mom" (2 tokens) and collapse everything after when a message tail exists
                    if (remainingCount >= 3)
                    {
                        return text.Substring(0, tokEnds[firstAfter + 1]).TrimEnd(',', '—', '–', '-', ' ') + " " + UserTextPlaceholder;
                    }
                    return text;
                }

                if (!lastVerbWasMessaging)
                {
                    // Typing verb ("введи", "вставь", "продиктуй", "type") without preposition -> entire tail is typed payload
                    return text.Substring(0, tokEnds[lastDictationVerbTokIdx]).TrimEnd(',', '—', '–', '-', ' ') + " " + UserTextPlaceholder;
                }

                if (remainingCount >= 2)
                {
                    // Keep 2 proper-noun recipient words (e.g., "Ивану Петрову") if both are capitalized and a message tail follows
                    int keepEndTok = firstAfter;
                    if (remainingCount >= 3 &&
                        firstTokRaw.Length > 0 && char.IsUpper(firstTokRaw[0]))
                    {
                        string secondTokRaw = text.Substring(tokStarts[firstAfter + 1], tokEnds[firstAfter + 1] - tokStarts[firstAfter + 1]);
                        string secondTokLow = TrimOuterPunctForWord(secondTokRaw).ToLowerInvariant().Replace('ё', 'е');
                        if (secondTokRaw.Length > 0 &&
                            char.IsUpper(secondTokRaw[0]) &&
                            !DictationMessageStarterWords.Contains(secondTokLow) &&
                            !DictationClauseBreakConjunctions.Contains(secondTokLow))
                        {
                            keepEndTok = firstAfter + 1;
                        }
                    }

                    return text.Substring(0, tokEnds[keepEndTok]).TrimEnd(',', '—', '–', '-', ' ') + " " + UserTextPlaceholder;
                }
            }

            return text;
        }

        private static string TrimOuterPunctForWord(string tok)
        {
            if (string.IsNullOrEmpty(tok)) return string.Empty;
            return tok.Trim(',', '.', ':', ';', '!', '?', '"', '\'', '«', '»', '(', ')', '[', ']', '—', '–', '-');
        }

        private static string CollapseQuotedSpans(string text, int minLenToCollapse, bool collapseOnlyIfAfterCueOrLong)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            if (text.IndexOf('"') < 0 && text.IndexOf('\'') < 0 && text.IndexOf('«') < 0)
            {
                return text;
            }

            try
            {
                return QuotedSpanRegex.Replace(text, delegate(Match m)
                {
                    string inner = m.Groups[1].Success
                        ? m.Groups[1].Value
                        : (m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value);
                    if (string.IsNullOrEmpty(inner)) return UserTextPlaceholder;
                    if (inner.IndexOf(UserTextPlaceholder, StringComparison.Ordinal) >= 0) return UserTextPlaceholder;

                    if (inner.Length >= minLenToCollapse)
                    {
                        if (!collapseOnlyIfAfterCueOrLong || inner.Length >= 18)
                        {
                            return UserTextPlaceholder;
                        }

                        // Check whether a dictation cue precedes this quote
                        int lookStart = Math.Max(0, m.Index - 48);
                        string before = text.Substring(lookStart, m.Index - lookStart);
                        if (ContainsAnyPhraseLower(before, DictationDelimiterCues))
                        {
                            return UserTextPlaceholder;
                        }
                    }
                    return m.Value;
                });
            }
            catch (RegexMatchTimeoutException)
            {
                return text;
            }
        }

        private static string CollapseDictationAfterDelimiter(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            string low = text.ToLowerInvariant().Replace('ё', 'е');

            int earliestCueIdx = -1;
            for (int i = 0; i < DictationDelimiterCues.Length; i++)
            {
                int idx = FindWordBoundaryPhrase(low, DictationDelimiterCues[i]);
                if (idx >= 0 && (earliestCueIdx < 0 || idx < earliestCueIdx))
                {
                    earliestCueIdx = idx;
                }
            }

            if (earliestCueIdx < 0) return text;

            int searchLimit = Math.Min(text.Length, earliestCueIdx + 48);
            int delimIdx = -1;
            int delimLen = 0;
            for (int p = earliestCueIdx; p < searchLimit; p++)
            {
                char c = text[p];
                if (c == ':')
                {
                    // Skip drive letters (C:\) or URLs (https://)
                    if (p + 1 < text.Length && (text[p + 1] == '\\' || text[p + 1] == '/'))
                    {
                        continue;
                    }
                    delimIdx = p;
                    delimLen = 1;
                    break;
                }
                if (c == '—' || c == '–')
                {
                    delimIdx = p;
                    delimLen = 1;
                    break;
                }
                if (c == '-' && p > 0 && p + 1 < text.Length && text[p - 1] == ' ' && text[p + 1] == ' ')
                {
                    delimIdx = p;
                    delimLen = 1;
                    break;
                }
            }

            if (delimIdx >= 0 && delimIdx + delimLen < text.Length)
            {
                string head = text.Substring(0, delimIdx + delimLen).TrimEnd();
                return head + " " + UserTextPlaceholder;
            }

            return text;
        }

        private static string CollapseDictationAfterOpener(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            string low = text.ToLowerInvariant().Replace('ё', 'е');

            for (int i = 0; i < DictationOpenersWithoutColon.Length; i++)
            {
                string opener = DictationOpenersWithoutColon[i];
                int idx = FindWordBoundaryPhrase(low, opener);
                if (idx < 0) continue;

                int tailStart = idx + opener.Length;
                if (tailStart >= text.Length) continue;

                string tail = text.Substring(tailStart).Trim();
                if (tail.Length == 0 || tail.StartsWith(UserTextPlaceholder, StringComparison.Ordinal))
                {
                    return text.Substring(0, tailStart).TrimEnd() + " " + UserTextPlaceholder;
                }

                // Always replace raw dictated body after explicit dictation opener
                return text.Substring(0, tailStart).TrimEnd() + " " + UserTextPlaceholder;
            }

            return text;
        }

        private static string NormalizeAppName(string primaryApp, string fallbackCommand, List<string> steps)
        {
            string candidate = CleanAppNameRaw(primaryApp);
            if (candidate.Length > 0)
            {
                return candidate;
            }

            // Try extracting target app from first open_app(...) or win_focus(...) step
            if (steps != null)
            {
                for (int i = 0; i < steps.Count; i++)
                {
                    string st = steps[i];
                    if (string.IsNullOrEmpty(st)) continue;
                    string extracted = TryExtractAppFromStep(st);
                    if (extracted.Length > 0)
                    {
                        return extracted;
                    }
                }
            }

            // Try detecting known app brand from command
            if (!string.IsNullOrWhiteSpace(fallbackCommand))
            {
                List<string> toks = ExtractNormalizedTokens(NormalizeLookupKey(fallbackCommand), true);
                for (int i = 0; i < toks.Count; i++)
                {
                    string brand = MapRuToEnBrandToken(toks[i]);
                    if (brand.Length > 0)
                    {
                        return brand;
                    }
                }
            }

            return "desktop";
        }

        private static string CleanAppNameRaw(string rawApp)
        {
            if (string.IsNullOrWhiteSpace(rawApp)) return string.Empty;

            string s = SecurityPolicy.ScrubSecretsForLog(rawApp).Trim();
            if (s.IndexOf("[hwnd=", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                s = SafeRegexReplace(HwndTagRegex, s, string.Empty).Trim();
            }
            if (s.Length == 0) return string.Empty;

            int pipeIdx = s.IndexOf('|');
            if (pipeIdx >= 0)
            {
                string left = s.Substring(0, pipeIdx).Trim();
                string right = s.Substring(pipeIdx + 1).Trim();
                if (left.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && left.Length > 4)
                {
                    left = left.Substring(0, left.Length - 4).Trim();
                }

                if (left.Length > 0 && !GenericHostProcessNames.Contains(left))
                {
                    s = left;
                }
                else if (right.Length > 0)
                {
                    int sep = right.LastIndexOf(" - ", StringComparison.Ordinal);
                    s = (sep > 0 && sep + 3 < right.Length) ? right.Substring(sep + 3).Trim() : right;
                }
                else
                {
                    s = left;
                }
            }

            if (s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && s.Length > 4)
            {
                s = s.Substring(0, s.Length - 4).Trim();
            }

            s = CollapseSpaces(s);
            return TruncateClean(s, MaxAppNameChars);
        }

        private static string TryExtractAppFromStep(string step)
        {
            string low = step.ToLowerInvariant();
            string prefix = null;
            if (low.StartsWith("open_app(", StringComparison.Ordinal)) prefix = "open_app(";
            else if (low.StartsWith("win_focus(", StringComparison.Ordinal)) prefix = "win_focus(";
            if (prefix == null) return string.Empty;

            int closeIdx = step.LastIndexOf(')');
            if (closeIdx <= prefix.Length) return string.Empty;
            string inner = step.Substring(prefix.Length, closeIdx - prefix.Length).Trim();
            if (inner.Length == 0 || inner.StartsWith("hwnd=", StringComparison.OrdinalIgnoreCase))
            {
                return string.Empty;
            }
            return CleanAppNameRaw(inner);
        }

        private static string ComputeWorkflowSkeleton(List<string> steps)
        {
            if (steps == null || steps.Count == 0) return string.Empty;

            var parts = new List<string>(steps.Count);
            for (int i = 0; i < steps.Count; i++)
            {
                string st = steps[i];
                if (string.IsNullOrWhiteSpace(st)) continue;

                string norm = st.Trim().ToLowerInvariant();
                if (norm.StartsWith("kb(", StringComparison.Ordinal))
                {
                    norm = "keyboard(" + norm.Substring(3);
                }
                norm = SafeRegexReplace(SkeletonMarkRegex, norm, "#m");
                norm = SafeRegexReplace(SkeletonCoordsRegex, norm, "(x,y");
                norm = SafeRegexReplace(SkeletonTimeoutRegex, norm, ",ts");
                norm = SafeRegexReplace(SkeletonCharsRegex, norm, "chars=n");
                norm = SafeRegexReplace(HwndArgRegex, norm, "hwnd=w");
                norm = CollapseSpaces(norm);

                if (norm.Length > 0)
                {
                    parts.Add(norm);
                }
            }
            return string.Join(" -> ", parts.ToArray());
        }

        private static List<string> ExtractTriggerKeywords(string sanitizedCommand, string appName)
        {
            string stripped = (sanitizedCommand ?? string.Empty).Replace(UserTextPlaceholder, " ");
            string normCmd = NormalizeLookupKey(stripped);
            List<string> cmdTokens = ExtractNormalizedTokens(normCmd, true);

            var keywords = new List<string>(MaxTriggerKeywords);
            var seen = new HashSet<string>(StringComparer.Ordinal);

            // Include normalized app tokens first
            if (!string.IsNullOrWhiteSpace(appName) && !string.Equals(appName, "desktop", StringComparison.OrdinalIgnoreCase))
            {
                List<string> appToks = ExtractNormalizedTokens(NormalizeLookupKey(appName), true);
                for (int i = 0; i < appToks.Count && keywords.Count < MaxTriggerKeywords; i++)
                {
                    string at = appToks[i];
                    if (at.Length >= 2 && !StopWords.Contains(at) && seen.Add(at))
                    {
                        keywords.Add(at);
                    }
                    string mapped = MapRuToEnBrandToken(at);
                    if (mapped.Length >= 2 && seen.Add(mapped) && keywords.Count < MaxTriggerKeywords)
                    {
                        keywords.Add(mapped);
                    }
                }
            }

            // Add non-stopword tokens from sanitized command
            for (int i = 0; i < cmdTokens.Count && keywords.Count < MaxTriggerKeywords; i++)
            {
                string tok = cmdTokens[i];
                if (tok.Length < 2 || StopWords.Contains(tok) || IsRedactedToken(tok))
                {
                    continue;
                }
                if (seen.Add(tok))
                {
                    keywords.Add(tok);
                }
                string mapped = MapRuToEnBrandToken(tok);
                if (mapped.Length >= 2 && seen.Add(mapped) && keywords.Count < MaxTriggerKeywords)
                {
                    keywords.Add(mapped);
                }
            }

            return keywords;
        }

        private static List<ProceduralSkillEntry> NormalizeEntryList(List<ProceduralSkillEntry> src)
        {
            var result = new List<ProceduralSkillEntry>(src != null ? Math.Min(src.Count, MaxEntries) : 0);
            if (src == null) return result;

            var usedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < src.Count; i++)
            {
                ProceduralSkillEntry raw = src[i];
                if (raw == null) continue;

                var clean = new ProceduralSkillEntry();
                string id = CleanSingleLine(raw.Id, 64);
                if (id.Length == 0 || !usedIds.Add(id))
                {
                    id = GenerateUniqueSkillIdFromSet(usedIds);
                    usedIds.Add(id);
                }
                clean.Id = id;

                clean.StepsSummary = SanitizeStepsList(raw.StepsSummary);
                clean.AppName = NormalizeAppName(raw.AppName, raw.Title, clean.StepsSummary);
                string stepsJoinedForNorm = clean.StepsSummary.Count > 0
                    ? string.Join(" ; ", clean.StepsSummary.ToArray())
                    : string.Empty;
                clean.Title = TruncateClean(SanitizeCommandForRecipe(raw.Title, stepsJoinedForNorm), MaxTitleChars);
                if (clean.Title.Length == 0)
                {
                    clean.Title = clean.AppName + " workflow";
                }

                var cleanKw = CleanStringList(raw.TriggerKeywords, MaxTriggerKeywords, 40);
                if (cleanKw.Count == 0)
                {
                    cleanKw = ExtractTriggerKeywords(clean.Title, clean.AppName);
                }
                else
                {
                    var scrubbedKw = new List<string>(cleanKw.Count);
                    for (int k = 0; k < cleanKw.Count; k++)
                    {
                        string preScrub = SafeRegexReplace(SensitiveInlineWordRegex, cleanKw[k], "$1[REDACTED_SECRET]", RedactedTimeoutPlaceholder);
                        string kw = NormalizeLookupKey(SecurityPolicy.ScrubSecretsForLog(preScrub));
                        if (kw.Length >= 2 && !StopWords.Contains(kw) && !IsRedactedToken(kw))
                        {
                            scrubbedKw.Add(kw);
                        }
                    }
                    cleanKw = CleanStringList(scrubbedKw, MaxTriggerKeywords, 40);
                }
                clean.TriggerKeywords = cleanKw;

                clean.SuccessCount = raw.SuccessCount > 0 ? raw.SuccessCount : 1;
                clean.AvgDurationMs = raw.AvgDurationMs >= 0L ? raw.AvgDurationMs : 0L;
                clean.LastUsedUtc = CleanUtcString(raw.LastUsedUtc);
                clean.UserPinned = raw.UserPinned;

                result.Add(clean);
            }
            return result;
        }

        private static void EnforceLibraryCap(List<ProceduralSkillEntry> list, int cap)
        {
            if (list == null) return;
            int targetCap = cap >= 0 ? cap : MaxEntries;
            while (list.Count > targetCap)
            {
                int victimIdx = SelectEvictionVictimIndex(list, true);
                if (victimIdx < 0)
                {
                    victimIdx = SelectEvictionVictimIndex(list, false);
                }
                if (victimIdx < 0)
                {
                    break;
                }
                list.RemoveAt(victimIdx);
            }
        }

        private static int SelectEvictionVictimIndex(List<ProceduralSkillEntry> list, bool nonPinnedOnly)
        {
            int bestIdx = -1;
            int bestSuccess = int.MaxValue;
            DateTime bestLastUsed = DateTime.MaxValue;

            for (int i = 0; i < list.Count; i++)
            {
                ProceduralSkillEntry e = list[i];
                if (e == null) return i;
                if (nonPinnedOnly && e.UserPinned) continue;

                int sc = e.SuccessCount > 0 ? e.SuccessCount : 0;
                DateTime lu = ParseUtcSafe(e.LastUsedUtc);

                if (bestIdx < 0 ||
                    sc < bestSuccess ||
                    (sc == bestSuccess && lu < bestLastUsed))
                {
                    bestIdx = i;
                    bestSuccess = sc;
                    bestLastUsed = lu;
                }
            }

            return bestIdx;
        }

        // =========================================================================
        // < 1ms PRECOMPUTED RU-STEMMED BM25 + APP MATCHER
        // =========================================================================

        private static SkillSearchIndex BuildSearchIndex(List<ProceduralSkillEntry> entries)
        {
            var idx = new SkillSearchIndex();
            idx.Docs = new List<IndexedSkillDoc>(entries != null ? entries.Count : 0);
            idx.DocFreq = new Dictionary<string, int>(StringComparer.Ordinal);
            idx.StemDocFreq = new Dictionary<string, int>(StringComparer.Ordinal);

            if (entries == null || entries.Count == 0)
            {
                idx.AvgDocLen = 8.0;
                return idx;
            }

            int totalLen = 0;
            for (int i = 0; i < entries.Count; i++)
            {
                ProceduralSkillEntry e = entries[i];
                if (e == null) continue;

                IndexedSkillDoc doc = CreateIndexedSkillDoc(e, i);
                idx.Docs.Add(doc);
                totalLen += doc.DocLength;

                for (int t = 0; t < doc.UniqueTokens.Count; t++)
                {
                    string tok = doc.UniqueTokens[t];
                    int df;
                    idx.DocFreq[tok] = idx.DocFreq.TryGetValue(tok, out df) ? (df + 1) : 1;
                }
                foreach (KeyValuePair<string, int> kv in doc.StemFreqs)
                {
                    int sdf;
                    idx.StemDocFreq[kv.Key] = idx.StemDocFreq.TryGetValue(kv.Key, out sdf) ? (sdf + 1) : 1;
                }
            }

            idx.AvgDocLen = idx.Docs.Count > 0 ? ((double)totalLen / (double)idx.Docs.Count) : 8.0;
            return idx;
        }

        private static IndexedSkillDoc CreateIndexedSkillDoc(ProceduralSkillEntry e, int sourceIndex)
        {
            var doc = new IndexedSkillDoc();
            doc.Entry = e;
            doc.SourceIndex = sourceIndex;
            doc.AppKey = NormalizeAppCompareKey(e.AppName);
            doc.AppBrandKey = MapToCanonicalBrand(doc.AppKey);
            doc.TermFreqs = new Dictionary<string, int>(24, StringComparer.Ordinal);
            doc.StemFreqs = new Dictionary<string, int>(24, StringComparer.Ordinal);
            doc.KeywordStems = new HashSet<string>(StringComparer.Ordinal);
            doc.UniqueTokens = new List<string>(24);
            doc.Prefix3Set = new HashSet<string>(StringComparer.Ordinal);
            doc.LastUsedUtcParsed = ParseUtcSafe(e.LastUsedUtc);

            int tokenCount = 0;

            // Index TriggerKeywords (strongest signal, tf boost = 2)
            if (e.TriggerKeywords != null)
            {
                for (int i = 0; i < e.TriggerKeywords.Count; i++)
                {
                    List<string> toks = ExtractNormalizedTokens(NormalizeLookupKey(e.TriggerKeywords[i]), false);
                    for (int t = 0; t < toks.Count; t++)
                    {
                        AddDocTokenWithVariants(doc, toks[t], 2, true, ref tokenCount);
                    }
                }
            }

            // Index Title tokens (tf boost = 1)
            if (!string.IsNullOrWhiteSpace(e.Title))
            {
                string titleClean = e.Title.Replace(UserTextPlaceholder, " ");
                List<string> toks = ExtractNormalizedTokens(NormalizeLookupKey(titleClean), false);
                for (int t = 0; t < toks.Count; t++)
                {
                    AddDocTokenWithVariants(doc, toks[t], 1, true, ref tokenCount);
                }
            }

            // Index AppName tokens (tf boost = 2)
            if (!string.IsNullOrWhiteSpace(e.AppName) && !string.Equals(e.AppName, "desktop", StringComparison.OrdinalIgnoreCase))
            {
                List<string> toks = ExtractNormalizedTokens(NormalizeLookupKey(e.AppName), false);
                for (int t = 0; t < toks.Count; t++)
                {
                    AddDocTokenWithVariants(doc, toks[t], 2, true, ref tokenCount);
                }
            }

            // Index semantic targets from StepsSummary (excluding boilerplate tool names)
            if (e.StepsSummary != null)
            {
                for (int i = 0; i < e.StepsSummary.Count; i++)
                {
                    string st = (e.StepsSummary[i] ?? string.Empty).Replace(UserTextPlaceholder, " ");
                    List<string> toks = ExtractNormalizedTokens(NormalizeLookupKey(st), false);
                    for (int t = 0; t < toks.Count; t++)
                    {
                        if (!StepBoilerplateTokens.Contains(toks[t]))
                        {
                            AddDocTokenWithVariants(doc, toks[t], 1, false, ref tokenCount);
                        }
                    }
                }
            }

            doc.DocLength = Math.Max(1, tokenCount);

            double kwWeight = 0.0;
            foreach (string ks in doc.KeywordStems)
            {
                kwWeight += GetTokenImportanceWeight(ks);
            }
            doc.KeywordTotalWeight = kwWeight > 0.0 ? kwWeight : 1.0;

            return doc;
        }

        private static void AddDocTokenWithVariants(
            IndexedSkillDoc doc,
            string rawTok,
            int tfWeight,
            bool isPrimaryKeyword,
            ref int tokenCount)
        {
            if (string.IsNullOrEmpty(rawTok) || rawTok.Length < 2 || StopWords.Contains(rawTok) || IsRedactedToken(rawTok))
            {
                return;
            }

            tokenCount++;
            AddSingleDocToken(doc, rawTok, tfWeight, isPrimaryKeyword);

            string brand = MapRuToEnBrandToken(rawTok);
            if (brand.Length >= 2 && !string.Equals(brand, rawTok, StringComparison.Ordinal))
            {
                AddSingleDocToken(doc, brand, tfWeight, isPrimaryKeyword);
            }
        }

        private static void AddSingleDocToken(IndexedSkillDoc doc, string tok, int tfWeight, bool isPrimaryKeyword)
        {
            int cur;
            if (doc.TermFreqs.TryGetValue(tok, out cur))
            {
                doc.TermFreqs[tok] = cur + tfWeight;
            }
            else
            {
                doc.TermFreqs[tok] = tfWeight;
                doc.UniqueTokens.Add(tok);
                if (tok.Length >= 3)
                {
                    doc.Prefix3Set.Add(tok.Substring(0, 3));
                }
            }

            string stem = StemToken(tok);
            if (stem.Length >= 2)
            {
                int scur;
                doc.StemFreqs[stem] = doc.StemFreqs.TryGetValue(stem, out scur) ? (scur + tfWeight) : tfWeight;
                if (isPrimaryKeyword)
                {
                    doc.KeywordStems.Add(stem);
                }
            }
            else if (isPrimaryKeyword)
            {
                doc.KeywordStems.Add(tok);
            }
        }

        private static double ScoreSkillDoc(
            IndexedSkillDoc doc,
            string[] qToks,
            string[] qStems,
            string[] qBrands,
            string[] qBrandStems,
            string[] qPref3,
            double[] qImps,
            double defaultUnmatchedIdf,
            string[] matchedStemsBuf,
            HashSet<string> cmdAppKeys,
            string fgAppKey,
            string fgAppBrand,
            HashSet<string> fgTokens,
            Dictionary<string, int> docFreq,
            Dictionary<string, int> stemDocFreq,
            int totalDocs,
            double avgDl,
            double k1,
            double b)
        {
            double matchedBm25 = 0.0;
            double idealBm25 = 0.0;
            double matchedDocKwWeight = 0.0;
            int specificMatches = 0;
            int totalMatches = 0;
            int matchedStemsCount = 0;
            double docLenRatio = k1 * (1.0 - b + b * ((double)doc.DocLength / avgDl));

            for (int i = 0; i < qToks.Length; i++)
            {
                string qt = qToks[i];
                double imp = qImps[i];
                string qStem = qStems[i];

                double matchFactor = 0.0;
                int tf = 0;
                int df = 1;
                string matchedCanonicalStem = qStem.Length >= 2 ? qStem : qt;

                // 1. Exact token match
                if (doc.TermFreqs.TryGetValue(qt, out tf))
                {
                    matchFactor = 1.0;
                    if (!docFreq.TryGetValue(qt, out df)) df = 1;
                }
                else if (qStem.Length >= 2 && doc.StemFreqs.TryGetValue(qStem, out tf))
                {
                    // 2. RU/EN stemmed match (O(1))
                    matchFactor = 0.94;
                    if (!stemDocFreq.TryGetValue(qStem, out df)) df = 1;
                }
                else
                {
                    // 3. Brand synonym exact/stem match
                    string qBrand = qBrands[i];
                    if (qBrand.Length >= 2 && doc.TermFreqs.TryGetValue(qBrand, out tf))
                    {
                        matchFactor = 0.96;
                        if (!docFreq.TryGetValue(qBrand, out df)) df = 1;
                        matchedCanonicalStem = qBrandStems[i].Length >= 2 ? qBrandStems[i] : qBrand;
                    }
                    else
                    {
                        string pref3 = qPref3[i];
                        if (pref3.Length == 3 && doc.Prefix3Set.Contains(pref3))
                        {
                            // 4. Irregular Russian inflection prefix fallback
                            for (int u = 0; u < doc.UniqueTokens.Count; u++)
                            {
                                string dt = doc.UniqueTokens[u];
                                if (dt.Length < 4 || Math.Abs(qt.Length - dt.Length) > 3) continue;
                                int minLen = Math.Min(qt.Length, dt.Length);
                                int pLen = minLen >= 6 ? 5 : 4;
                                if (string.Compare(qt, 0, dt, 0, pLen, StringComparison.Ordinal) == 0)
                                {
                                    matchFactor = 0.72;
                                    tf = 1;
                                    if (!docFreq.TryGetValue(dt, out df)) df = 1;
                                    matchedCanonicalStem = StemToken(dt);
                                    if (matchedCanonicalStem.Length < 2) matchedCanonicalStem = dt;
                                    break;
                                }
                            }
                        }
                    }
                }

                double idf = matchFactor > 0.0 ? ComputeSmoothIdf(totalDocs, df) : defaultUnmatchedIdf;
                idealBm25 += imp * idf;

                if (matchFactor > 0.0)
                {
                    totalMatches++;
                    if (imp >= 0.8)
                    {
                        specificMatches++;
                    }
                    double bm25Gain = ((double)tf * (k1 + 1.0)) / ((double)tf + docLenRatio);
                    if (bm25Gain > 1.35) bm25Gain = 1.35;
                    matchedBm25 += imp * matchFactor * idf * bm25Gain;

                    if (doc.KeywordStems.Contains(matchedCanonicalStem))
                    {
                        bool alreadyCounted = false;
                        for (int m = 0; m < matchedStemsCount; m++)
                        {
                            if (string.Equals(matchedStemsBuf[m], matchedCanonicalStem, StringComparison.Ordinal))
                            {
                                alreadyCounted = true;
                                break;
                            }
                        }
                        if (!alreadyCounted)
                        {
                            matchedStemsBuf[matchedStemsCount++] = matchedCanonicalStem;
                            matchedDocKwWeight += imp;
                        }
                    }
                }
            }

            // ZERO lexical overlap -> NEVER trigger playbook (even if foregroundApp matches!)
            if (totalMatches == 0)
            {
                return 0.0;
            }

            double queryNormBm25 = idealBm25 > 0.0 ? Math.Min(1.0, matchedBm25 / idealBm25) : 0.0;
            double docCoverage = Math.Min(1.0, matchedDocKwWeight / doc.KeywordTotalWeight);
            double lexicalScore = (0.58 * queryNormBm25) + (0.42 * docCoverage);

            // Check app affinity against both explicit command app and foregroundApp
            bool docHasApp = doc.AppKey.Length > 0 && !string.Equals(doc.AppKey, "desktop", StringComparison.Ordinal);
            bool matchesCmdApp = docHasApp && (cmdAppKeys.Contains(doc.AppKey) || (doc.AppBrandKey.Length > 0 && cmdAppKeys.Contains(doc.AppBrandKey)));
            bool matchesFgApp = docHasApp && (
                (fgAppKey.Length > 0 && string.Equals(doc.AppKey, fgAppKey, StringComparison.Ordinal)) ||
                (fgAppBrand.Length > 0 && doc.AppBrandKey.Length > 0 && string.Equals(doc.AppBrandKey, fgAppBrand, StringComparison.Ordinal)) ||
                (fgTokens != null && fgTokens.Count > 0 && (fgTokens.Contains(doc.AppKey) || (doc.AppBrandKey.Length > 0 && fgTokens.Contains(doc.AppBrandKey)))));

            double score = lexicalScore;
            if (matchesCmdApp)
            {
                score += 0.22;
            }
            else if (matchesFgApp)
            {
                score += (specificMatches > 0 ? 0.18 : 0.08);
            }
            else if (docHasApp && cmdAppKeys.Count > 0)
            {
                // User explicitly named a DIFFERENT known application -> strong cross-app penalty
                score *= 0.42;
            }

            // Guard: a lone generic navigation verb ("открой ...") without any specific match or app match must never cross 0.35
            if (specificMatches == 0 && !matchesCmdApp && !matchesFgApp)
            {
                score = Math.Min(score, 0.22);
            }

            // Mild confidence boost from proven repeated successes (capped at +0.06)
            if (doc.Entry.SuccessCount > 1 && score > 0.15)
            {
                double boost = Math.Log(1.0 + (double)(doc.Entry.SuccessCount - 1)) * 0.03;
                if (boost > 0.06) boost = 0.06;
                score += boost;
            }

            return score;
        }

        private static double ComputeSmoothIdf(int totalDocs, int df)
        {
            int n = Math.Max(1, totalDocs);
            int d = Math.Max(0, Math.Min(df, n));
            return Math.Log(1.0 + (((double)n - (double)d + 1.0) / ((double)d + 0.5)));
        }

        private static double GetTokenImportanceWeight(string tok)
        {
            if (string.IsNullOrEmpty(tok)) return 0.0;
            if (GenericNavigationVerbs.Contains(tok)) return 0.35;
            string stem = StemToken(tok);
            if (stem == "откр" || stem == "зайд" || stem == "перейд" || stem == "сдел" || stem == "покаж")
            {
                return 0.35;
            }
            return 1.0;
        }

        private static string FormatPlaybookBody(List<ScoredSkill> matches, int bodyBudget)
        {
            if (matches == null || matches.Count == 0 || bodyBudget < 32)
            {
                return string.Empty;
            }

            var sb = new StringBuilder(Math.Min(bodyBudget + 32, 600));
            sb.Append("[LEARNED_PLAYBOOK]");

            int included = 0;
            for (int i = 0; i < matches.Count && included < 2; i++)
            {
                ProceduralSkillEntry e = matches[i].Doc.Entry;
                string stepsJoined = (e.StepsSummary != null && e.StepsSummary.Count > 0)
                    ? string.Join(" ; ", e.StepsSummary.ToArray())
                    : string.Empty;
                if (stepsJoined.Length == 0) continue;

                string appPart = !string.IsNullOrWhiteSpace(e.AppName) ? ("[" + e.AppName + "] ") : string.Empty;
                string titlePart = TruncateClean(e.Title, 52);
                string metaPart = "(ok=" + e.SuccessCount.ToString(CultureInfo.InvariantCulture) + ")";
                string line = "- " + appPart + titlePart + " " + metaPart + ": " + stepsJoined;

                int remaining = bodyBudget - sb.Length - 1;
                if (remaining < 24)
                {
                    break;
                }

                if (line.Length > remaining)
                {
                    if (included == 0)
                    {
                        line = TruncateClean(line, remaining);
                    }
                    else
                    {
                        break;
                    }
                }

                sb.Append('\n');
                sb.Append(line);
                included++;
            }

            if (included == 0)
            {
                return string.Empty;
            }

            return SecurityPolicy.ScrubSecretsPreserveNewlines(sb.ToString());
        }

        // =========================================================================
        // TEXT NORMALIZATION, RU/EN STEMMING & UTILITY HELPERS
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

        private static List<ProceduralSkillEntry> CloneEntryList(List<ProceduralSkillEntry> src)
        {
            var copy = new List<ProceduralSkillEntry>(src != null ? src.Count : 0);
            if (src == null) return copy;
            for (int i = 0; i < src.Count; i++)
            {
                if (src[i] != null)
                {
                    copy.Add(src[i].Clone());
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
                string s = CleanSingleLine(src[i], maxItemLen);
                if (s.Length > 0 && seen.Add(s))
                {
                    res.Add(s);
                }
            }
            return res;
        }

        private static List<string> UnionStrings(List<string> existing, List<string> added, int maxCount, int maxItemLen)
        {
            var combined = new List<string>();
            if (existing != null) combined.AddRange(existing);
            if (added != null) combined.AddRange(added);
            return CleanStringList(combined, maxCount, maxItemLen);
        }

        private static string CleanSingleLine(string raw, int maxLen)
        {
            if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
            string s = SecurityPolicy.ScrubSecretsForLog(raw).Trim();
            s = CollapseSpaces(s);
            return TruncateClean(s, maxLen);
        }

        private static string CollapseSpaces(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            var sb = new StringBuilder(text.Length);
            bool lastWasSpace = true;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (char.IsWhiteSpace(c) || c < 0x20)
                {
                    if (!lastWasSpace)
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
            int len = sb.Length;
            if (len > 0 && sb[len - 1] == ' ')
            {
                sb.Length = len - 1;
            }
            return sb.ToString();
        }

        private static string TruncateClean(string text, int maxLen)
        {
            if (string.IsNullOrEmpty(text) || maxLen <= 0) return string.Empty;
            if (text.Length <= maxLen) return text;
            int cut = maxLen;
            if (cut > 0 && char.IsHighSurrogate(text[cut - 1]))
            {
                cut--;
            }
            int lastSpace = text.LastIndexOf(' ', Math.Max(0, cut - 1));
            if (lastSpace >= (maxLen * 2) / 3)
            {
                cut = lastSpace;
            }
            return text.Substring(0, cut).TrimEnd(' ', ',', ';', '-');
        }

        private static string CleanUtcString(string raw)
        {
            if (!string.IsNullOrWhiteSpace(raw))
            {
                DateTime dt;
                if (DateTime.TryParse(
                    raw.Trim(),
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal,
                    out dt))
                {
                    return dt.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
                }
            }
            return DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
        }

        private static DateTime ParseUtcSafe(string utc)
        {
            if (string.IsNullOrWhiteSpace(utc)) return DateTime.MinValue;
            DateTime dt;
            if (DateTime.TryParse(
                utc.Trim(),
                CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal,
                out dt))
            {
                return dt;
            }
            return DateTime.MinValue;
        }

        private static string GenerateUniqueSkillId(List<ProceduralSkillEntry> existing)
        {
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (existing != null)
            {
                for (int i = 0; i < existing.Count; i++)
                {
                    if (existing[i] != null && !string.IsNullOrEmpty(existing[i].Id))
                    {
                        used.Add(existing[i].Id);
                    }
                }
            }
            return GenerateUniqueSkillIdFromSet(used);
        }

        private static string GenerateUniqueSkillIdFromSet(HashSet<string> usedIds)
        {
            for (int attempt = 0; attempt < 16; attempt++)
            {
                string cand = "skl_" + Guid.NewGuid().ToString("N").Substring(0, 10);
                if (!usedIds.Contains(cand))
                {
                    return cand;
                }
            }
            return "skl_" + Guid.NewGuid().ToString("N");
        }

        private static string NormalizeAppCompareKey(string appName)
        {
            string norm = NormalizeLookupKey(appName);
            if (norm.Length == 0) return "desktop";
            string brand = MapRuToEnBrandToken(norm);
            return brand.Length > 0 ? brand : norm;
        }

        private static string MapToCanonicalBrand(string normAppKey)
        {
            if (string.IsNullOrEmpty(normAppKey)) return string.Empty;
            string direct = MapRuToEnBrandToken(normAppKey);
            if (direct.Length > 0) return direct;

            string[] parts = normAppKey.Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < parts.Length; i++)
            {
                string b = MapRuToEnBrandToken(parts[i]);
                if (b.Length > 0) return b;
                if (IsKnownCanonicalBrand(parts[i])) return parts[i];
            }
            return IsKnownCanonicalBrand(normAppKey) ? normAppKey : string.Empty;
        }

        private static HashSet<string> ExtractAppKeysFromTokens(List<string> rawTokens)
        {
            var keys = new HashSet<string>(StringComparer.Ordinal);
            if (rawTokens == null) return keys;
            for (int i = 0; i < rawTokens.Count; i++)
            {
                string tok = rawTokens[i];
                string brand = MapRuToEnBrandToken(tok);
                if (brand.Length > 0)
                {
                    keys.Add(brand);
                }
                else if (IsKnownCanonicalBrand(tok))
                {
                    keys.Add(tok);
                }
            }
            return keys;
        }

        private static bool IsKnownCanonicalBrand(string tok)
        {
            if (string.IsNullOrEmpty(tok)) return false;
            return tok == "telegram" || tok == "antigravity" || tok == "chrome" || tok == "opera" ||
                   tok == "edge" || tok == "firefox" || tok == "yandex" || tok == "discord" ||
                   tok == "whatsapp" || tok == "codex" || tok == "claude" || tok == "vscode" ||
                   tok == "cursor" || tok == "windsurf" || tok == "github" || tok == "gitlab" ||
                   tok == "gmail" || tok == "google" || tok == "spotify" || tok == "slack" ||
                   tok == "notion" || tok == "figma" || tok == "steam" || tok == "excel" ||
                   tok == "word" || tok == "notepad" || tok == "terminal" || tok == "obsidian" ||
                   tok == "youtube" || tok == "outlook" || tok == "vk";
        }

        private static string MapRuToEnBrandToken(string tok)
        {
            if (string.IsNullOrEmpty(tok)) return string.Empty;
            if (tok == "телеграм" || tok == "телеграме" || tok == "телеграма" || tok == "телеграму" ||
                tok == "телега" || tok == "телегу" || tok == "телеге" || tok == "тг") return "telegram";
            if (tok == "антигравити") return "antigravity";
            if (tok == "хром" || tok == "хроме" || tok == "хрома" || tok == "хрому") return "chrome";
            if (tok == "опера" || tok == "оперу" || tok == "опере") return "opera";
            if (tok == "эдж" || tok == "эдже" || tok == "msedge") return "edge";
            if (tok == "фаерфокс" || tok == "фаерфоксе" || tok == "лиса") return "firefox";
            if (tok == "яндекс" || tok == "яндексе" || tok == "яндекса") return "yandex";
            if (tok == "дискорд" || tok == "дискорде" || tok == "дискорда") return "discord";
            if (tok == "ватсап" || tok == "вотсап" || tok == "ватсапе" || tok == "вотсапе") return "whatsapp";
            if (tok == "кодекс" || tok == "кодексе" || tok == "кодекса") return "codex";
            if (tok == "клод" || tok == "клода" || tok == "клоде") return "claude";
            if (tok == "вскод" || tok == "вскоде" || tok == "вскода" || tok == "vs code" || tok == "visual studio code") return "vscode";
            if (tok == "курсор" || tok == "курсоре") return "cursor";
            if (tok == "виндсерф" || tok == "виндсерфе") return "windsurf";
            if (tok == "гитхаб" || tok == "гитхабе" || tok == "гитхаба") return "github";
            if (tok == "гитлаб" || tok == "гитлабе") return "gitlab";
            if (tok == "гмайл" || tok == "джмейл" || tok == "джимейл" || tok == "гмейл") return "gmail";
            if (tok == "гугл" || tok == "гугле" || tok == "гугла") return "google";
            if (tok == "спотифай" || tok == "спотифае" || tok == "спотифая") return "spotify";
            if (tok == "слак" || tok == "слаке") return "slack";
            if (tok == "ноушн" || tok == "ноушене") return "notion";
            if (tok == "фигма" || tok == "фигме" || tok == "фигму") return "figma";
            if (tok == "стим" || tok == "стиме") return "steam";
            if (tok == "эксель" || tok == "экселе") return "excel";
            if (tok == "ворд" || tok == "ворде") return "word";
            if (tok == "блокнот" || tok == "блокноте") return "notepad";
            if (tok == "терминал" || tok == "терминале" || tok == "windowsterminal") return "terminal";
            if (tok == "обсидиан" || tok == "обсидиане") return "obsidian";
            if (tok == "ютуб" || tok == "ютубе") return "youtube";
            if (tok == "вконтакте" || tok == "вк") return "vk";
            return string.Empty;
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
                if (char.IsLetterOrDigit(c) || c == '_' || c == '@')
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
            int len = sb.Length;
            if (len > 0 && sb[len - 1] == ' ')
            {
                sb.Length = len - 1;
            }
            return sb.ToString();
        }

        private static List<string> ExtractNormalizedTokens(string normText, bool dedup)
        {
            var tokens = new List<string>();
            if (string.IsNullOrEmpty(normText)) return tokens;

            HashSet<string> seen = dedup ? new HashSet<string>(StringComparer.Ordinal) : null;
            int start = -1;
            for (int i = 0; i <= normText.Length; i++)
            {
                bool isWordChar = i < normText.Length && (char.IsLetterOrDigit(normText[i]) || normText[i] == '_' || normText[i] == '@');
                if (isWordChar)
                {
                    if (start < 0) start = i;
                }
                else if (start >= 0)
                {
                    int len = i - start;
                    if (len >= 2)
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

        private static List<string> FilterAndExpandQueryTokens(List<string> rawTokens)
        {
            var res = new List<string>(rawTokens != null ? rawTokens.Count : 0);
            if (rawTokens == null || rawTokens.Count == 0) return res;

            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < rawTokens.Count; i++)
            {
                string tok = rawTokens[i];
                if (tok.Length < 2 || StopWords.Contains(tok) || IsRedactedToken(tok))
                {
                    continue;
                }

                // Prefer canonical EN brand token when RU brand form appears so query denominator isn't double-counted
                string brand = MapRuToEnBrandToken(tok);
                string chosen = brand.Length > 0 ? brand : tok;
                if (seen.Add(chosen))
                {
                    res.Add(chosen);
                }
            }
            return res;
        }

        private static string StemToken(string tok)
        {
            if (string.IsNullOrEmpty(tok) || tok.Length < 3) return tok ?? string.Empty;
            if (IsAllCyrillicLetters(tok))
            {
                return StemRussianToken(tok);
            }
            if (IsAllAsciiLetters(tok))
            {
                return StemEnglishToken(tok);
            }
            return tok;
        }

        private static string StemRussianToken(string tok)
        {
            if (string.IsNullOrEmpty(tok) || tok.Length < 3) return tok ?? string.Empty;

            if (tok.Length >= 6)
            {
                string[] e3 = new string[]
                {
                    "ого", "его", "ому", "ему", "ыми", "ими", "ами", "ями",
                    "ать", "ять", "ить", "еть", "ешь", "ишь", "ает", "яет",
                    "ите", "ают", "яют", "иях", "иям", "ией"
                };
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
                string[] e2 = new string[]
                {
                    "ом", "ем", "ой", "ей", "ов", "ев", "ам", "ям", "ах", "ях",
                    "ую", "юю", "ии", "ия", "ие", "ию", "ый", "ий", "ая", "яя",
                    "ое", "ее", "ть", "ся", "сь", "ал", "ил", "ел"
                };
                for (int i = 0; i < e2.Length; i++)
                {
                    if (tok.EndsWith(e2[i], StringComparison.Ordinal))
                    {
                        return tok.Substring(0, tok.Length - 2);
                    }
                }
            }

            if (tok.Length >= 4)
            {
                char last = tok[tok.Length - 1];
                if (last == 'а' || last == 'я' || last == 'у' || last == 'ю' ||
                    last == 'е' || last == 'и' || last == 'ы' || last == 'о' ||
                    last == 'ь' || last == 'й')
                {
                    return tok.Substring(0, tok.Length - 1);
                }
            }

            return tok;
        }

        private static string StemEnglishToken(string tok)
        {
            if (tok.Length >= 6 && tok.EndsWith("ing", StringComparison.Ordinal))
            {
                return tok.Substring(0, tok.Length - 3);
            }
            if (tok.Length >= 5 && tok.EndsWith("ies", StringComparison.Ordinal))
            {
                return tok.Substring(0, tok.Length - 3) + "y";
            }
            if (tok.Length >= 5 && tok.EndsWith("ed", StringComparison.Ordinal))
            {
                return tok.Substring(0, tok.Length - 2);
            }
            if (tok.Length >= 5 && tok.EndsWith("es", StringComparison.Ordinal))
            {
                return tok.Substring(0, tok.Length - 2);
            }
            if (tok.Length >= 4 && tok.EndsWith("s", StringComparison.Ordinal) && !tok.EndsWith("ss", StringComparison.Ordinal))
            {
                return tok.Substring(0, tok.Length - 1);
            }
            return tok;
        }

        private static bool IsAllCyrillicLetters(string s)
        {
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c < '\u0400' || c > '\u04FF') return false;
            }
            return true;
        }

        private static bool IsAllAsciiLetters(string s)
        {
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (!((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z'))) return false;
            }
            return true;
        }

        private static bool IsRedactedToken(string tok)
        {
            return !string.IsNullOrEmpty(tok) &&
                   (tok.StartsWith("redacted", StringComparison.Ordinal) ||
                    tok.StartsWith("nonce_redacted", StringComparison.Ordinal));
        }

        private static bool ContainsAnyPhraseLower(string text, string[] phrases)
        {
            if (string.IsNullOrEmpty(text) || phrases == null) return false;
            string low = text.ToLowerInvariant().Replace('ё', 'е');
            for (int i = 0; i < phrases.Length; i++)
            {
                if (FindWordBoundaryPhrase(low, phrases[i]) >= 0)
                {
                    return true;
                }
            }
            return false;
        }

        private static int FindWordBoundaryPhrase(string lowText, string phrase)
        {
            if (string.IsNullOrEmpty(lowText) || string.IsNullOrEmpty(phrase)) return -1;
            int idx = lowText.IndexOf(phrase, StringComparison.Ordinal);
            while (idx >= 0)
            {
                bool leftOk = (idx == 0) || !char.IsLetterOrDigit(lowText[idx - 1]);
                int end = idx + phrase.Length;
                bool rightOk = phrase.EndsWith(" ", StringComparison.Ordinal) ||
                               end >= lowText.Length ||
                               !char.IsLetterOrDigit(lowText[end]);
                if (leftOk && rightOk)
                {
                    return idx;
                }
                idx = lowText.IndexOf(phrase, idx + 1, StringComparison.Ordinal);
            }
            return -1;
        }

        internal static string SafeRegexReplace(Regex regex, string input, string replacement)
        {
            return SafeRegexReplace(regex, input, replacement, null);
        }

        // SEC-R2-MIN-02: Fail-closed overload for secret-scrubbing calls (returns timeoutReplacement,
        // e.g. "[redacted_timeout]", on RegexMatchTimeoutException), while preserving safe fallback
        // to input for non-secret normalization when timeoutReplacement is null.
        internal static string SafeRegexReplace(Regex regex, string input, string replacement, string timeoutReplacement)
        {
            if (string.IsNullOrEmpty(input)) return string.Empty;
            if (regex == null)
            {
                return timeoutReplacement != null ? timeoutReplacement : input;
            }
            try
            {
                return regex.Replace(input, replacement ?? string.Empty);
            }
            catch (RegexMatchTimeoutException)
            {
                return timeoutReplacement != null ? timeoutReplacement : input;
            }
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
    }
}
