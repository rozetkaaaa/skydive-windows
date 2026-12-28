using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;

namespace DeskDiveTray
{
    internal sealed class UserSettings
    {
        public const string AnchorBottomCenter = "BottomCenter";
        public const string AnchorTopRight = "TopRight";
        public const string AnchorBottomRight = "BottomRight";
        public const string AnchorBottomLeft = "BottomLeft";
        public const string AnchorTopCenter = "TopCenter";
        public const string AnchorCustom = "Custom";

        public const string ModeSmartHandsFree = "SmartHandsFree";
        public const string ModeWakeWord = "WakeWord";
        public const string ModePushToTalk = "PushToTalk";

        public const uint DefaultHotkeyMods = 0x0003u;     // Ctrl + Alt
        public const uint DefaultHotkeyVk = 0x20u;         // Space
        public const uint DefaultTypeHotkeyMods = 0x0003u; // Ctrl + Alt
        public const uint DefaultTypeHotkeyVk = 0x4Bu;     // 'K' (Ctrl+Alt+K)
        public const int DefaultAnswerAutoHideSec = 16;
        public const int DefaultDialogTimeoutSec = 30;
        public const int MinDialogTimeoutSec = 10;
        public const int MaxDialogTimeoutSec = 60;

        public const int CurrentSettingsVersion = 11;
        public const string LocalAsrAuto = "auto";
        public const string LocalAsrVadOnly = "vad_only";
        public const string LocalAsrCloudOnly = "cloud_only";

        public const string StrategyAuto = "auto";
        public const string StrategyHybridFastDeep = "hybrid_fast_deep";
        public const string DefaultUpdateManifestUrl = "https://skydive-releases.seryak-license-control.workers.dev/manifest.json";
        public const string DefaultGitHubRepoSlug = "rozetkaaaa/skydive-windows";

        private const uint RealHotkeyModsMask = 0x000Fu;
        private const uint AllowedHotkeyModsMask = 0x400Fu; // Real mods + MOD_NOREPEAT
        private const long MaxSettingsFileBytes = 65536L;

        private static readonly Encoding Utf8NoBom = new UTF8Encoding(false);
        private static int _saveSeq;

        public int SettingsVersion;
        public bool OnboardingSeen;
        public string LocalAsrMode;
        public string LocalPythonPath;
        public bool NeedsMigrationSave; // runtime-only, NOT serialized to JSON

        public string AnchorPreset;
        public double CustomLeft;
        public double CustomTop;
        public bool CompactMode;
        public string ListeningMode;
        public string ModelTier;
        public bool SoundCuesEnabled;
        public bool ClickThroughIdle;
        public bool ExcludeFromCapture;
        public uint HotkeyMods;
        public uint HotkeyVk;
        public uint TypeHotkeyMods;
        public uint TypeHotkeyVk;
        public int AnswerAutoHideSec;
        public int DialogTimeoutSec = DefaultDialogTimeoutSec;
        public bool EnableLiveStreaming = true;
        public bool EnableScreenOverlay = true;
        public bool EnableLiveBrainWs = false;

        // Skydive v11 multi-provider, CLI bridge, and auto-updater preferences (ZERO secrets in JSON!)
        public string ActiveProviderStrategy = StrategyAuto;
        public bool EnableClaudeCliBridge = true;
        public bool EnableCodexCliBridge = true;
        public bool EnableAutoUpdateCheck = true;
        public string UpdateManifestUrl = DefaultUpdateManifestUrl;
        public string GitHubRepoSlug = DefaultGitHubRepoSlug;
        public string PreferredSmartModel = string.Empty;
        public string PreferredFastModel = string.Empty;
        public string PreferredClaudeCliModel = string.Empty;
        public string PreferredCodexCliModel = string.Empty;

        // Skydive v14 Personal Knowledge Base, speculative Live ASR capture, and Tier-0 window focus preferences
        public bool EnablePersonalKnowledgeBase = true;
        public bool EnableSpeculativeLiveCapture = true;
        public bool EnableFastPathWindowFocus = true;

        public UserSettings()
        {
            SettingsVersion = CurrentSettingsVersion;
            OnboardingSeen = false;
            LocalAsrMode = LocalAsrAuto;
            LocalPythonPath = string.Empty;
            NeedsMigrationSave = false;

            AnchorPreset = AnchorBottomCenter;
            CustomLeft = double.NaN;
            CustomTop = double.NaN;
            CompactMode = true;
            ListeningMode = ModeWakeWord;
            ModelTier = "SmartFast";
            SoundCuesEnabled = false;
            ClickThroughIdle = false;
            ExcludeFromCapture = true;
            HotkeyMods = DefaultHotkeyMods;
            HotkeyVk = DefaultHotkeyVk;
            TypeHotkeyMods = DefaultTypeHotkeyMods;
            TypeHotkeyVk = DefaultTypeHotkeyVk;
            AnswerAutoHideSec = DefaultAnswerAutoHideSec;
            DialogTimeoutSec = DefaultDialogTimeoutSec;
            EnableLiveStreaming = true;
            EnableScreenOverlay = true;
            EnableLiveBrainWs = false;
            ActiveProviderStrategy = StrategyAuto;
            EnableClaudeCliBridge = true;
            EnableCodexCliBridge = true;
            EnableAutoUpdateCheck = true;
            UpdateManifestUrl = DefaultUpdateManifestUrl;
            GitHubRepoSlug = DefaultGitHubRepoSlug;
            PreferredSmartModel = string.Empty;
            PreferredFastModel = string.Empty;
            PreferredClaudeCliModel = string.Empty;
            PreferredCodexCliModel = string.Empty;
            EnablePersonalKnowledgeBase = true;
            EnableSpeculativeLiveCapture = true;
            EnableFastPathWindowFocus = true;
        }

        public static string SettingsFilePath
        {
            get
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
                return Path.Combine(Path.Combine(appData, "DeskDive"), "settings.json");
            }
        }

        public static UserSettings Load()
        {
            return LoadFromPath(SettingsFilePath, true);
        }

        public static UserSettings LoadFromPath(string path)
        {
            return LoadFromPath(path, false);
        }

        public static UserSettings LoadFromPath(string path, bool allowAutoMigrate)
        {
            var settings = new UserSettings();
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                settings.Normalize();
                return settings;
            }

            int loadedVersion = CurrentSettingsVersion;
            bool migrated = false;

            try
            {
                if (SecurityPolicy.IsReparsePointPath(path))
                {
                    TrayLogger.Log("SETTINGS_LOAD_ERR: reparse_point_blocked");
                    settings.Normalize();
                    return settings;
                }

                string parentDir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(parentDir) &&
                    SecurityPolicy.IsReparsePointPath(parentDir))
                {
                    TrayLogger.Log("SETTINGS_LOAD_ERR: parent_reparse_point_blocked");
                    settings.Normalize();
                    return settings;
                }

                var fi = new FileInfo(path);
                if (fi.Length <= 0L || fi.Length > MaxSettingsFileBytes)
                {
                    if (fi.Length > MaxSettingsFileBytes)
                    {
                        TrayLogger.Log("SETTINGS_LOAD_ERR: file_too_large bytes=" + fi.Length);
                    }
                    settings.Normalize();
                    return settings;
                }

                string json;
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    int toRead = (int)Math.Min(fs.Length, MaxSettingsFileBytes);
                    byte[] raw = new byte[toRead];
                    int read = 0;
                    while (read < toRead)
                    {
                        int n = fs.Read(raw, read, toRead - read);
                        if (n <= 0) break;
                        read += n;
                    }
                    int offset = (read >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF) ? 3 : 0;
                    json = Utf8NoBom.GetString(raw, offset, read - offset);
                }

                if (string.IsNullOrWhiteSpace(json))
                {
                    settings.Normalize();
                    return settings;
                }

                Dictionary<string, object> dict = FlatJsonCodec.ParseObject(json);
                if (dict == null)
                {
                    settings.Normalize();
                    return settings;
                }

                loadedVersion = ReadInt(dict, "SettingsVersion", 0);
                settings.SettingsVersion = loadedVersion;
                settings.OnboardingSeen = ReadBool(dict, "OnboardingSeen", false);
                settings.LocalAsrMode = ReadString(dict, "LocalAsrMode", settings.LocalAsrMode);
                settings.LocalPythonPath = ReadString(dict, "LocalPythonPath", string.Empty);

                settings.AnchorPreset = ReadString(dict, "AnchorPreset", settings.AnchorPreset);
                settings.CustomLeft = ReadDoubleOrNaN(dict, "CustomLeft", double.NaN);
                settings.CustomTop = ReadDoubleOrNaN(dict, "CustomTop", double.NaN);
                settings.CompactMode = ReadBool(dict, "CompactMode", settings.CompactMode);
                settings.ListeningMode = ReadString(dict, "ListeningMode", settings.ListeningMode);
                settings.ModelTier = ReadString(dict, "ModelTier", settings.ModelTier);
                settings.SoundCuesEnabled = ReadBool(dict, "SoundCuesEnabled", settings.SoundCuesEnabled);
                settings.ClickThroughIdle = ReadBool(dict, "ClickThroughIdle", settings.ClickThroughIdle);
                settings.ExcludeFromCapture = ReadBool(dict, "ExcludeFromCapture", settings.ExcludeFromCapture);
                settings.HotkeyMods = ReadUInt(dict, "HotkeyMods", settings.HotkeyMods);
                settings.HotkeyVk = ReadUInt(dict, "HotkeyVk", settings.HotkeyVk);
                settings.TypeHotkeyMods = ReadUInt(dict, "TypeHotkeyMods", settings.TypeHotkeyMods);
                settings.TypeHotkeyVk = ReadUInt(dict, "TypeHotkeyVk", settings.TypeHotkeyVk);
                settings.AnswerAutoHideSec = ReadInt(dict, "AnswerAutoHideSec", settings.AnswerAutoHideSec);
                settings.DialogTimeoutSec = ReadInt(dict, "DialogTimeoutSec", DefaultDialogTimeoutSec);
                settings.EnableLiveStreaming = ReadBool(dict, "EnableLiveStreaming", settings.EnableLiveStreaming);
                settings.EnableScreenOverlay = ReadBool(dict, "EnableScreenOverlay", settings.EnableScreenOverlay);
                settings.EnableLiveBrainWs = ReadBool(dict, "EnableLiveBrainWs", settings.EnableLiveBrainWs);
                settings.ActiveProviderStrategy = ReadString(dict, "ActiveProviderStrategy", settings.ActiveProviderStrategy);
                settings.EnableClaudeCliBridge = ReadBool(dict, "EnableClaudeCliBridge", settings.EnableClaudeCliBridge);
                settings.EnableCodexCliBridge = ReadBool(dict, "EnableCodexCliBridge", settings.EnableCodexCliBridge);
                settings.EnableAutoUpdateCheck = ReadBool(dict, "EnableAutoUpdateCheck", settings.EnableAutoUpdateCheck);
                settings.UpdateManifestUrl = ReadString(dict, "UpdateManifestUrl", settings.UpdateManifestUrl);
                settings.GitHubRepoSlug = ReadString(dict, "GitHubRepoSlug", settings.GitHubRepoSlug);
                settings.PreferredSmartModel = ReadString(dict, "PreferredSmartModel", settings.PreferredSmartModel);
                settings.PreferredFastModel = ReadString(dict, "PreferredFastModel", settings.PreferredFastModel);
                settings.PreferredClaudeCliModel = ReadString(dict, "PreferredClaudeCliModel", settings.PreferredClaudeCliModel);
                settings.PreferredCodexCliModel = ReadString(dict, "PreferredCodexCliModel", settings.PreferredCodexCliModel);
                settings.EnablePersonalKnowledgeBase = ReadBool(dict, "EnablePersonalKnowledgeBase", settings.EnablePersonalKnowledgeBase);
                settings.EnableSpeculativeLiveCapture = ReadBool(dict, "EnableSpeculativeLiveCapture", settings.EnableSpeculativeLiveCapture);
                settings.EnableFastPathWindowFocus = ReadBool(dict, "EnableFastPathWindowFocus", settings.EnableFastPathWindowFocus);

                // Non-destructive S2-4 backfill from legacy PreferredSmartModel when bridge-specific fields are empty
                string backfillSmart = NormalizeModelPreference(settings.PreferredSmartModel);
                if (string.IsNullOrEmpty(settings.PreferredClaudeCliModel) && IsClaudeCliModelName(backfillSmart))
                {
                    settings.PreferredClaudeCliModel = backfillSmart;
                }
                if (string.IsNullOrEmpty(settings.PreferredCodexCliModel) && IsCodexCliModelName(backfillSmart))
                {
                    settings.PreferredCodexCliModel = backfillSmart;
                }

                if (loadedVersion < 8)
                {
                    // One-time migration from legacy v6/v7 settings (SettingsVersion < 8)
                    settings.ExcludeFromCapture = true;
                    if (string.Equals(settings.AnchorPreset, AnchorCustom, StringComparison.OrdinalIgnoreCase))
                    {
                        settings.AnchorPreset = AnchorBottomCenter;
                        settings.CustomLeft = double.NaN;
                        settings.CustomTop = double.NaN;
                    }
                    if (string.Equals(settings.ListeningMode, ModeSmartHandsFree, StringComparison.OrdinalIgnoreCase))
                    {
                        settings.ListeningMode = ModeWakeWord;
                    }
                    settings.OnboardingSeen = false;
                }

                if (loadedVersion < 9)
                {
                    // One-time migration from legacy (< 9) dialog timeout to v9 default 30s while preserving v9+ customizations
                    settings.DialogTimeoutSec = DefaultDialogTimeoutSec;
                }

                if (loadedVersion < 10)
                {
                    // One-time migration from legacy (< 10) settings: disable opt-in Live Brain WS
                    // so default Gemini routing uses reliable gemini-3-flash-preview REST (RC-2).
                    // Explicit user toggles saved at SettingsVersion >= 10 are preserved.
                    settings.EnableLiveBrainWs = false;
                }

                if (loadedVersion < CurrentSettingsVersion)
                {
                    settings.SettingsVersion = CurrentSettingsVersion;
                    settings.NeedsMigrationSave = true;
                    migrated = true;
                }
            }
            catch (Exception ex)
            {
                TrayLogger.Log("SETTINGS_LOAD_ERR: " + ex.Message);
            }

            settings.Normalize();

            if (migrated && allowAutoMigrate)
            {
                bool saved = settings.SaveToPath(path);
                if (saved)
                {
                    settings.NeedsMigrationSave = false;
                }
                TrayLogger.Log(
                    "SETTINGS_MIGRATED from=" + loadedVersion +
                    " to=" + CurrentSettingsVersion +
                    " ExcludeFromCapture=" + settings.ExcludeFromCapture +
                    " Mode=" + settings.ListeningMode +
                    " DialogTimeoutSec=" + settings.DialogTimeoutSec +
                    " EnableLiveBrainWs=" + settings.EnableLiveBrainWs +
                    " EnablePersonalKnowledgeBase=" + settings.EnablePersonalKnowledgeBase +
                    " EnableSpeculativeLiveCapture=" + settings.EnableSpeculativeLiveCapture +
                    " EnableFastPathWindowFocus=" + settings.EnableFastPathWindowFocus);
            }

            return settings;
        }

        public bool Save()
        {
            return SaveToPath(SettingsFilePath);
        }

        public bool SaveToPath(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            Normalize();

            string tmpPath = null;
            try
            {
                if (SecurityPolicy.IsReparsePointPath(path))
                {
                    TrayLogger.Log("SETTINGS_SAVE_ERR: reparse_point_blocked");
                    return false;
                }

                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir))
                {
                    if (SecurityPolicy.IsReparsePointPath(dir))
                    {
                        TrayLogger.Log("SETTINGS_SAVE_ERR: dir_reparse_point_blocked");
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
                }

                string json = SerializeJson();
                byte[] bytes = Utf8NoBom.GetBytes(json);

                int seq = Interlocked.Increment(ref _saveSeq);
                tmpPath = path + ".tmp." + Process.GetCurrentProcess().Id + "." + seq;
                if (SecurityPolicy.IsReparsePointPath(tmpPath))
                {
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
                return true;
            }
            catch (Exception ex)
            {
                try
                {
                    if (!string.IsNullOrEmpty(tmpPath) && File.Exists(tmpPath))
                    {
                        File.Delete(tmpPath);
                    }
                }
                catch { }
                TrayLogger.Log("SETTINGS_SAVE_ERR: " + ex.Message);
                return false;
            }
        }

        public void Normalize()
        {
            if (SettingsVersion <= 0)
            {
                SettingsVersion = CurrentSettingsVersion;
            }

            if (!string.Equals(LocalAsrMode, LocalAsrAuto, StringComparison.Ordinal) &&
                !string.Equals(LocalAsrMode, LocalAsrVadOnly, StringComparison.Ordinal) &&
                !string.Equals(LocalAsrMode, LocalAsrCloudOnly, StringComparison.Ordinal))
            {
                LocalAsrMode = LocalAsrAuto;
            }

            if (LocalPythonPath == null)
            {
                LocalPythonPath = string.Empty;
            }
            else
            {
                LocalPythonPath = LocalPythonPath.Trim();
                if (LocalPythonPath.Length > 512)
                {
                    LocalPythonPath = string.Empty;
                }
            }

            if (!string.Equals(AnchorPreset, AnchorBottomCenter, StringComparison.Ordinal) &&
                !string.Equals(AnchorPreset, AnchorTopRight, StringComparison.Ordinal) &&
                !string.Equals(AnchorPreset, AnchorBottomRight, StringComparison.Ordinal) &&
                !string.Equals(AnchorPreset, AnchorBottomLeft, StringComparison.Ordinal) &&
                !string.Equals(AnchorPreset, AnchorTopCenter, StringComparison.Ordinal) &&
                !string.Equals(AnchorPreset, AnchorCustom, StringComparison.Ordinal))
            {
                AnchorPreset = AnchorBottomCenter;
            }

            if (double.IsInfinity(CustomLeft)) CustomLeft = double.NaN;
            if (double.IsInfinity(CustomTop)) CustomTop = double.NaN;

            if (string.Equals(AnchorPreset, AnchorCustom, StringComparison.Ordinal) &&
                (double.IsNaN(CustomLeft) || double.IsNaN(CustomTop)))
            {
                AnchorPreset = AnchorBottomCenter;
            }

            if (!string.Equals(ListeningMode, ModeSmartHandsFree, StringComparison.Ordinal) &&
                !string.Equals(ListeningMode, ModeWakeWord, StringComparison.Ordinal) &&
                !string.Equals(ListeningMode, ModePushToTalk, StringComparison.Ordinal))
            {
                ListeningMode = ModeWakeWord;
            }

            if (!string.Equals(ModelTier, "SmartFast", StringComparison.Ordinal) &&
                !string.Equals(ModelTier, "TurboLite", StringComparison.Ordinal) &&
                !string.Equals(ModelTier, "DeepSmart", StringComparison.Ordinal))
            {
                ModelTier = "SmartFast";
            }

            HotkeyMods &= AllowedHotkeyModsMask;
            if ((HotkeyMods & RealHotkeyModsMask) == 0u)
            {
                HotkeyMods = DefaultHotkeyMods;
            }
            if (!IsSafeHotkeyVk(HotkeyVk))
            {
                HotkeyVk = DefaultHotkeyVk;
            }

            TypeHotkeyMods &= AllowedHotkeyModsMask;
            if ((TypeHotkeyMods & RealHotkeyModsMask) == 0u)
            {
                TypeHotkeyMods = DefaultTypeHotkeyMods;
            }
            if (!IsSafeHotkeyVk(TypeHotkeyVk))
            {
                TypeHotkeyVk = DefaultTypeHotkeyVk;
            }

            // Avoid accidental duplicate registration between voice hotkey and text-input hotkey
            if ((TypeHotkeyMods & RealHotkeyModsMask) == (HotkeyMods & RealHotkeyModsMask) &&
                TypeHotkeyVk == HotkeyVk)
            {
                if ((DefaultTypeHotkeyMods & RealHotkeyModsMask) != (HotkeyMods & RealHotkeyModsMask) ||
                    DefaultTypeHotkeyVk != HotkeyVk)
                {
                    TypeHotkeyMods = DefaultTypeHotkeyMods;
                    TypeHotkeyVk = DefaultTypeHotkeyVk;
                }
                else
                {
                    TypeHotkeyMods = DefaultTypeHotkeyMods;
                    TypeHotkeyVk = 0x54u; // 'T' fallback if Ctrl+Alt+K is already taken by voice hotkey
                }
            }

            // Preserve 0 ("never auto-hide")
            if (AnswerAutoHideSec < 0) AnswerAutoHideSec = 0;
            else if (AnswerAutoHideSec > 0 && AnswerAutoHideSec < 4) AnswerAutoHideSec = 4;
            else if (AnswerAutoHideSec > 120) AnswerAutoHideSec = 120;

            if (DialogTimeoutSec < MinDialogTimeoutSec) DialogTimeoutSec = MinDialogTimeoutSec;
            else if (DialogTimeoutSec > MaxDialogTimeoutSec) DialogTimeoutSec = MaxDialogTimeoutSec;

            ActiveProviderStrategy = NormalizeProviderStrategy(ActiveProviderStrategy);
            UpdateManifestUrl = NormalizeManifestUrl(UpdateManifestUrl);
            GitHubRepoSlug = NormalizeRepoSlug(GitHubRepoSlug);
            PreferredSmartModel = NormalizeModelPreference(PreferredSmartModel);
            PreferredFastModel = NormalizeModelPreference(PreferredFastModel);
            PreferredClaudeCliModel = NormalizeModelPreference(PreferredClaudeCliModel);
            PreferredCodexCliModel = NormalizeModelPreference(PreferredCodexCliModel);
        }

        public ModelTier GetModelTierEnum()
        {
            if (string.Equals(ModelTier, "TurboLite", StringComparison.OrdinalIgnoreCase))
            {
                return DeskDiveTray.ModelTier.TurboLite;
            }
            if (string.Equals(ModelTier, "DeepSmart", StringComparison.OrdinalIgnoreCase))
            {
                return DeskDiveTray.ModelTier.DeepSmart;
            }
            return DeskDiveTray.ModelTier.SmartFast;
        }

        public void SetModelTierEnum(ModelTier tier)
        {
            if (tier == DeskDiveTray.ModelTier.TurboLite) ModelTier = "TurboLite";
            else if (tier == DeskDiveTray.ModelTier.DeepSmart) ModelTier = "DeepSmart";
            else ModelTier = "SmartFast";
        }

        private static string NormalizeProviderStrategy(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return StrategyAuto;
            string s = raw.Trim().ToLowerInvariant();
            if (string.Equals(s, StrategyHybridFastDeep, StringComparison.Ordinal) ||
                string.Equals(s, "hybrid", StringComparison.Ordinal) ||
                string.Equals(s, "fast_deep", StringComparison.Ordinal))
            {
                return StrategyHybridFastDeep;
            }
            if (string.Equals(s, "auto", StringComparison.Ordinal) ||
                string.Equals(s, "gemini", StringComparison.Ordinal) ||
                string.Equals(s, "openai", StringComparison.Ordinal) ||
                string.Equals(s, "anthropic", StringComparison.Ordinal) ||
                string.Equals(s, "openrouter", StringComparison.Ordinal) ||
                string.Equals(s, "custom", StringComparison.Ordinal) ||
                string.Equals(s, "claude_cli", StringComparison.Ordinal) ||
                string.Equals(s, "codex_cli", StringComparison.Ordinal))
            {
                return s;
            }
            return StrategyAuto;
        }

        private static string NormalizeManifestUrl(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return DefaultUpdateManifestUrl;
            string s = raw.Trim();
            if (s.Length > 512 ||
                !s.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                ContainsWhitespaceOrControl(s) ||
                LooksLikeSecretValue(s))
            {
                return DefaultUpdateManifestUrl;
            }
            Uri parsed;
            if (!Uri.TryCreate(s, UriKind.Absolute, out parsed) ||
                !SecurityPolicy.IsAllowedUpdateUri(parsed))
            {
                return DefaultUpdateManifestUrl;
            }
            return s;
        }

        private static string NormalizeRepoSlug(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return DefaultGitHubRepoSlug;
            string s = raw.Trim();
            if (s.Length < 3 || s.Length > 128 || s.IndexOf("..", StringComparison.Ordinal) >= 0)
            {
                return DefaultGitHubRepoSlug;
            }
            int slashIdx = s.IndexOf('/');
            if (slashIdx <= 0 || slashIdx >= s.Length - 1 || s.IndexOf('/', slashIdx + 1) >= 0)
            {
                return DefaultGitHubRepoSlug;
            }
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                bool ok = (c >= 'a' && c <= 'z') ||
                          (c >= 'A' && c <= 'Z') ||
                          (c >= '0' && c <= '9') ||
                          c == '/' || c == '-' || c == '_' || c == '.';
                if (!ok) return DefaultGitHubRepoSlug;
            }
            return s;
        }

        private static string NormalizeModelPreference(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
            string s = raw.Trim();
            if (s.Length > 128 || ContainsWhitespaceOrControl(s) || LooksLikeSecretValue(s))
            {
                return string.Empty;
            }
            return s;
        }

        private static bool IsClaudeCliModelName(string model)
        {
            if (string.IsNullOrWhiteSpace(model)) return false;
            string m = model.Trim().ToLowerInvariant();
            return m.StartsWith("claude-", StringComparison.Ordinal) ||
                   string.Equals(m, "sonnet", StringComparison.Ordinal) ||
                   string.Equals(m, "haiku", StringComparison.Ordinal) ||
                   string.Equals(m, "opus", StringComparison.Ordinal);
        }

        private static bool IsCodexCliModelName(string model)
        {
            if (string.IsNullOrWhiteSpace(model)) return false;
            string m = model.Trim().ToLowerInvariant();
            return m.StartsWith("gpt-", StringComparison.Ordinal) ||
                   m.StartsWith("o1", StringComparison.Ordinal) ||
                   m.StartsWith("o3", StringComparison.Ordinal) ||
                   m.StartsWith("o4", StringComparison.Ordinal) ||
                   m.IndexOf("codex", StringComparison.Ordinal) >= 0 ||
                   m.IndexOf("astra", StringComparison.Ordinal) >= 0;
        }

        private static bool ContainsWhitespaceOrControl(string s)
        {
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c <= 0x20 || char.IsWhiteSpace(c) || char.IsControl(c))
                {
                    return true;
                }
            }
            return false;
        }

        private static bool LooksLikeSecretValue(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            if (s.IndexOf("AIza", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (s.IndexOf("AQ.", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (s.IndexOf("sk-ant-", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (s.IndexOf("sk-proj-", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (s.IndexOf("sk-or-v1-", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (s.StartsWith("sk-", StringComparison.OrdinalIgnoreCase) && s.Length >= 16) return true;
            if (s.IndexOf("ghp_", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (s.IndexOf("github_pat_", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        private static bool IsSafeHotkeyVk(uint vk)
        {
            if (vk == 0x20u || vk == 0x09u || vk == 0xC0u) return true; // Space, Tab, Oem3 (`/~)
            if (vk >= 0x30u && vk <= 0x39u) return true;               // 0-9
            if (vk >= 0x41u && vk <= 0x5Au) return true;               // A-Z
            if (vk >= 0x70u && vk <= 0x7Bu) return true;               // F1-F12
            return false;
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

        private string SerializeJson()
        {
            var sb = new StringBuilder(1536);
            sb.Append('{');
            AppendJsonLongField(sb, "SettingsVersion", (long)SettingsVersion, true);
            AppendJsonStringField(sb, "AnchorPreset", AnchorPreset, false);
            AppendJsonDoubleOrNullField(sb, "CustomLeft", CustomLeft, false);
            AppendJsonDoubleOrNullField(sb, "CustomTop", CustomTop, false);
            AppendJsonBoolField(sb, "CompactMode", CompactMode, false);
            AppendJsonStringField(sb, "ListeningMode", ListeningMode, false);
            AppendJsonStringField(sb, "ModelTier", ModelTier, false);
            AppendJsonBoolField(sb, "SoundCuesEnabled", SoundCuesEnabled, false);
            AppendJsonBoolField(sb, "ClickThroughIdle", ClickThroughIdle, false);
            AppendJsonBoolField(sb, "ExcludeFromCapture", ExcludeFromCapture, false);
            AppendJsonLongField(sb, "HotkeyMods", (long)HotkeyMods, false);
            AppendJsonLongField(sb, "HotkeyVk", (long)HotkeyVk, false);
            AppendJsonLongField(sb, "TypeHotkeyMods", (long)TypeHotkeyMods, false);
            AppendJsonLongField(sb, "TypeHotkeyVk", (long)TypeHotkeyVk, false);
            AppendJsonLongField(sb, "AnswerAutoHideSec", (long)AnswerAutoHideSec, false);
            AppendJsonLongField(sb, "DialogTimeoutSec", (long)DialogTimeoutSec, false);
            AppendJsonBoolField(sb, "OnboardingSeen", OnboardingSeen, false);
            AppendJsonStringField(sb, "LocalAsrMode", LocalAsrMode, false);
            AppendJsonStringField(sb, "LocalPythonPath", LocalPythonPath, false);
            AppendJsonBoolField(sb, "EnableLiveStreaming", EnableLiveStreaming, false);
            AppendJsonBoolField(sb, "EnableScreenOverlay", EnableScreenOverlay, false);
            AppendJsonBoolField(sb, "EnableLiveBrainWs", EnableLiveBrainWs, false);
            AppendJsonStringField(sb, "ActiveProviderStrategy", ActiveProviderStrategy, false);
            AppendJsonBoolField(sb, "EnableClaudeCliBridge", EnableClaudeCliBridge, false);
            AppendJsonBoolField(sb, "EnableCodexCliBridge", EnableCodexCliBridge, false);
            AppendJsonBoolField(sb, "EnableAutoUpdateCheck", EnableAutoUpdateCheck, false);
            AppendJsonStringField(sb, "UpdateManifestUrl", UpdateManifestUrl, false);
            AppendJsonStringField(sb, "GitHubRepoSlug", GitHubRepoSlug, false);
            AppendJsonStringField(sb, "PreferredSmartModel", PreferredSmartModel, false);
            AppendJsonStringField(sb, "PreferredFastModel", PreferredFastModel, false);
            AppendJsonStringField(sb, "PreferredClaudeCliModel", PreferredClaudeCliModel, false);
            AppendJsonStringField(sb, "PreferredCodexCliModel", PreferredCodexCliModel, false);
            AppendJsonBoolField(sb, "EnablePersonalKnowledgeBase", EnablePersonalKnowledgeBase, false);
            AppendJsonBoolField(sb, "EnableSpeculativeLiveCapture", EnableSpeculativeLiveCapture, false);
            AppendJsonBoolField(sb, "EnableFastPathWindowFocus", EnableFastPathWindowFocus, false);
            sb.Append('}');
            return sb.ToString();
        }

        private static void AppendJsonKey(StringBuilder sb, string key, bool first)
        {
            if (!first) sb.Append(',');
            sb.Append('"');
            sb.Append(key);
            sb.Append("\":");
        }

        private static void AppendJsonStringField(StringBuilder sb, string key, string value, bool first)
        {
            AppendJsonKey(sb, key, first);
            if (value == null)
            {
                sb.Append("null");
                return;
            }
            sb.Append('"');
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                if (c == '"') sb.Append("\\\"");
                else if (c == '\\') sb.Append("\\\\");
                else if (c == '\b') sb.Append("\\b");
                else if (c == '\f') sb.Append("\\f");
                else if (c == '\n') sb.Append("\\n");
                else if (c == '\r') sb.Append("\\r");
                else if (c == '\t') sb.Append("\\t");
                else if (c < 0x20)
                {
                    sb.Append("\\u");
                    sb.Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                }
                else
                {
                    sb.Append(c);
                }
            }
            sb.Append('"');
        }

        private static void AppendJsonBoolField(StringBuilder sb, string key, bool value, bool first)
        {
            AppendJsonKey(sb, key, first);
            sb.Append(value ? "true" : "false");
        }

        private static void AppendJsonLongField(StringBuilder sb, string key, long value, bool first)
        {
            AppendJsonKey(sb, key, first);
            sb.Append(value.ToString(CultureInfo.InvariantCulture));
        }

        private static void AppendJsonDoubleOrNullField(StringBuilder sb, string key, double value, bool first)
        {
            AppendJsonKey(sb, key, first);
            if (double.IsNaN(value) || double.IsInfinity(value))
            {
                sb.Append("null");
            }
            else
            {
                sb.Append(value.ToString("R", CultureInfo.InvariantCulture));
            }
        }

        private static string ReadString(Dictionary<string, object> dict, string key, string fallback)
        {
            object val;
            if (!dict.TryGetValue(key, out val) || val == null) return fallback;
            string s = val as string;
            return string.IsNullOrEmpty(s) ? fallback : s.Trim();
        }

        private static bool ReadBool(Dictionary<string, object> dict, string key, bool fallback)
        {
            object val;
            if (!dict.TryGetValue(key, out val) || val == null) return fallback;
            if (val is bool) return (bool)val;
            bool parsed;
            if (bool.TryParse(val.ToString(), out parsed)) return parsed;
            return fallback;
        }

        private static int ReadInt(Dictionary<string, object> dict, string key, int fallback)
        {
            object val;
            if (!dict.TryGetValue(key, out val) || val == null) return fallback;
            try
            {
                return Convert.ToInt32(val, CultureInfo.InvariantCulture);
            }
            catch
            {
                return fallback;
            }
        }

        private static uint ReadUInt(Dictionary<string, object> dict, string key, uint fallback)
        {
            object val;
            if (!dict.TryGetValue(key, out val) || val == null) return fallback;
            try
            {
                long n = Convert.ToInt64(val, CultureInfo.InvariantCulture);
                if (n < 0 || n > (long)uint.MaxValue) return fallback;
                return (uint)n;
            }
            catch
            {
                return fallback;
            }
        }

        private static double ReadDoubleOrNaN(Dictionary<string, object> dict, string key, double fallback)
        {
            object val;
            if (!dict.TryGetValue(key, out val) || val == null) return double.NaN;
            try
            {
                double d = Convert.ToDouble(val, CultureInfo.InvariantCulture);
                return (double.IsNaN(d) || double.IsInfinity(d)) ? double.NaN : d;
            }
            catch
            {
                return fallback;
            }
        }

        // Compact zero-dependency flat JSON object parser (avoids loading System.Web.Extensions at startup)
        private static class FlatJsonCodec
        {
            public static Dictionary<string, object> ParseObject(string json)
            {
                if (string.IsNullOrEmpty(json)) return null;
                int pos = 0;
                SkipWs(json, ref pos);
                if (pos >= json.Length || json[pos] != '{') return null;
                pos++;

                var dict = new Dictionary<string, object>(44, StringComparer.Ordinal);
                SkipWs(json, ref pos);
                if (pos < json.Length && json[pos] == '}')
                {
                    return dict;
                }

                while (pos < json.Length)
                {
                    SkipWs(json, ref pos);
                    if (pos >= json.Length || json[pos] != '"') return null;
                    string key = ReadJsonString(json, ref pos);
                    if (key == null) return null;

                    SkipWs(json, ref pos);
                    if (pos >= json.Length || json[pos] != ':') return null;
                    pos++;

                    SkipWs(json, ref pos);
                    object val;
                    if (!ReadJsonValue(json, ref pos, 0, out val)) return null;
                    dict[key] = val;

                    SkipWs(json, ref pos);
                    if (pos >= json.Length) return null;
                    if (json[pos] == ',')
                    {
                        pos++;
                        continue;
                    }
                    if (json[pos] == '}')
                    {
                        return dict;
                    }
                    return null;
                }

                return null;
            }

            private static bool ReadJsonValue(string s, ref int pos, int depth, out object val)
            {
                val = null;
                if (depth > 8 || pos >= s.Length) return false;

                char c = s[pos];
                if (c == '"')
                {
                    string str = ReadJsonString(s, ref pos);
                    if (str == null) return false;
                    val = str;
                    return true;
                }
                if (c == 't' && MatchesLiteral(s, pos, "true"))
                {
                    pos += 4;
                    val = true;
                    return true;
                }
                if (c == 'f' && MatchesLiteral(s, pos, "false"))
                {
                    pos += 5;
                    val = false;
                    return true;
                }
                if (c == 'n' && MatchesLiteral(s, pos, "null"))
                {
                    pos += 4;
                    val = null;
                    return true;
                }
                if (c == '-' || (c >= '0' && c <= '9'))
                {
                    int start = pos;
                    bool isFloat = false;
                    if (s[pos] == '-') pos++;
                    while (pos < s.Length)
                    {
                        char d = s[pos];
                        if (d >= '0' && d <= '9') { pos++; continue; }
                        if (d == '.' || d == 'e' || d == 'E' || d == '+' || d == '-')
                        {
                            isFloat = true;
                            pos++;
                            continue;
                        }
                        break;
                    }
                    string token = s.Substring(start, pos - start);
                    if (!isFloat)
                    {
                        long lv;
                        if (long.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out lv))
                        {
                            val = lv;
                            return true;
                        }
                    }
                    double dv;
                    if (double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out dv))
                    {
                        val = dv;
                        return true;
                    }
                    return false;
                }
                if (c == '{' || c == '[')
                {
                    return SkipComposite(s, ref pos, depth + 1);
                }
                return false;
            }

            private static bool SkipComposite(string s, ref int pos, int depth)
            {
                if (depth > 8 || pos >= s.Length) return false;
                char open = s[pos];
                char close = (open == '{') ? '}' : ']';
                pos++;
                while (pos < s.Length)
                {
                    SkipWs(s, ref pos);
                    if (pos >= s.Length) return false;
                    if (s[pos] == close)
                    {
                        pos++;
                        return true;
                    }
                    if (s[pos] == '"')
                    {
                        if (ReadJsonString(s, ref pos) == null) return false;
                    }
                    else if (s[pos] == '{' || s[pos] == '[')
                    {
                        if (!SkipComposite(s, ref pos, depth + 1)) return false;
                    }
                    else
                    {
                        pos++;
                    }
                }
                return false;
            }

            private static string ReadJsonString(string s, ref int pos)
            {
                if (pos >= s.Length || s[pos] != '"') return null;
                pos++;
                var sb = new StringBuilder(32);
                while (pos < s.Length)
                {
                    char c = s[pos++];
                    if (c == '"') return sb.ToString();
                    if (c == '\\')
                    {
                        if (pos >= s.Length) return null;
                        char esc = s[pos++];
                        if (esc == '"' || esc == '\\' || esc == '/') sb.Append(esc);
                        else if (esc == 'b') sb.Append('\b');
                        else if (esc == 'f') sb.Append('\f');
                        else if (esc == 'n') sb.Append('\n');
                        else if (esc == 'r') sb.Append('\r');
                        else if (esc == 't') sb.Append('\t');
                        else if (esc == 'u' && pos + 4 <= s.Length)
                        {
                            int code;
                            if (!int.TryParse(s.Substring(pos, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code))
                            {
                                return null;
                            }
                            sb.Append((char)code);
                            pos += 4;
                        }
                        else
                        {
                            return null;
                        }
                    }
                    else
                    {
                        sb.Append(c);
                    }
                }
                return null;
            }

            private static bool MatchesLiteral(string s, int pos, string lit)
            {
                if (pos + lit.Length > s.Length) return false;
                for (int i = 0; i < lit.Length; i++)
                {
                    if (s[pos + i] != lit[i]) return false;
                }
                int end = pos + lit.Length;
                if (end < s.Length && char.IsLetterOrDigit(s[end])) return false;
                return true;
            }

            private static void SkipWs(string s, ref int pos)
            {
                while (pos < s.Length)
                {
                    char c = s[pos];
                    if (c == ' ' || c == '\t' || c == '\r' || c == '\n') pos++;
                    else break;
                }
            }
        }
    }
}
