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
using System.Threading;
using System.Web.Script.Serialization;

namespace DeskDiveTray
{
    internal sealed class ProviderKeyEntry
    {
        public string Id;            // short GUID/slug e.g. "k_a1b2c3d4"
        public string Provider;      // "gemini", "openai", "anthropic", "openrouter", "custom"
        public string Label;         // user label e.g. "Gemini Paid", "OpenAI Work"
        public string ApiKey;        // DPAPI-protected at rest ONLY; NEVER in settings.json!
        public string BaseUrl;       // optional custom endpoint (e.g. "http://127.0.0.1:11434/v1" or "https://api.deepseek.com/v1")
        public string ModelOverride; // optional explicit model ID
        public bool Enabled;
        public int Priority;         // lower = preferred (0, 10, 20...)
        public string DetectedTier;  // "unknown", "free", "paid"
        public bool AllowLocalLoopback; // true ONLY for explicit Ollama/LM Studio local endpoints

        public ProviderKeyEntry()
        {
            Id = string.Empty;
            Provider = ProviderVault.ProviderGemini;
            Label = string.Empty;
            ApiKey = string.Empty;
            BaseUrl = string.Empty;
            ModelOverride = string.Empty;
            Enabled = true;
            Priority = 10;
            DetectedTier = "unknown";
            AllowLocalLoopback = false;
        }

        internal ProviderKeyEntry Clone()
        {
            var copy = new ProviderKeyEntry();
            copy.Id = Id ?? string.Empty;
            copy.Provider = Provider ?? ProviderVault.ProviderGemini;
            copy.Label = Label ?? string.Empty;
            copy.ApiKey = ApiKey ?? string.Empty;
            copy.BaseUrl = BaseUrl ?? string.Empty;
            copy.ModelOverride = ModelOverride ?? string.Empty;
            copy.Enabled = Enabled;
            copy.Priority = Priority;
            copy.DetectedTier = DetectedTier ?? "unknown";
            copy.AllowLocalLoopback = AllowLocalLoopback;
            return copy;
        }
    }

    internal static class ProviderVault
    {
        public const string ProviderGemini = "gemini";
        public const string ProviderOpenAi = "openai";
        public const string ProviderAnthropic = "anthropic";
        public const string ProviderOpenRouter = "openrouter";
        public const string ProviderCustom = "custom";

        private const long MaxVaultFileBytes = 131072L;
        private const long MaxLegacyKeyFileBytes = 16384L;
        private const int MaxVaultJsonLength = 262144;
        private const int MaxCooldownSec = 86400;
        private const int MinPriority = -1000;
        private const int MaxPriority = 100000;
        private const string DeepSeekDefaultBaseUrl = "https://api.deepseek.com/v1";

        private static readonly Encoding Utf8NoBom = new UTF8Encoding(false);
        private static readonly byte[] VaultEntropy = new UTF8Encoding(false).GetBytes("DeskDive.Skydive.ProviderVault.v11");

        private static readonly object VaultLock = new object();
        private static readonly object CooldownLock = new object();

        private static int _saveSeq;
        private static string _testVaultPathOverride;

        private static string _cachedPath;
        private static long _cachedLastWriteUtcTicks = -1L;
        private static long _cachedFileLength = -1L;
        private static List<ProviderKeyEntry> _cachedEntries;

        private static readonly Dictionary<string, long> Cooldowns =
            new Dictionary<string, long>(StringComparer.Ordinal);

        public static string VaultFilePath
        {
            get
            {
                lock (VaultLock)
                {
                    if (!string.IsNullOrEmpty(_testVaultPathOverride))
                    {
                        return _testVaultPathOverride;
                    }
                }
                return GetDefaultVaultFilePath();
            }
        }

        internal static void SetTestVaultPathOverride(string pathOrNull)
        {
            lock (VaultLock)
            {
                _testVaultPathOverride = string.IsNullOrWhiteSpace(pathOrNull) ? null : pathOrNull.Trim();
                InvalidateCacheLocked();
            }
        }

        public static List<ProviderKeyEntry> LoadEntries()
        {
            lock (VaultLock)
            {
                List<ProviderKeyEntry> internalList = LoadEntriesLocked();
                return CloneEntryList(internalList);
            }
        }

        public static bool SaveEntries(List<ProviderKeyEntry> entries)
        {
            lock (VaultLock)
            {
                List<ProviderKeyEntry> normalized = NormalizeEntryList(entries);
                RegisterEntriesForScrubbing(normalized);
                return SaveEntriesLocked(normalized, true);
            }
        }

        public static ProviderKeyEntry AddOrUpdateEntry(ProviderKeyEntry entry)
        {
            if (entry == null) return null;

            lock (VaultLock)
            {
                List<ProviderKeyEntry> current = CloneEntryList(LoadEntriesLocked());
                ProviderKeyEntry normalized = NormalizeSingleEntry(entry);
                bool callerProvidedId = !string.IsNullOrWhiteSpace(entry.Id);

                int matchIdx = -1;
                if (callerProvidedId)
                {
                    for (int i = 0; i < current.Count; i++)
                    {
                        if (string.Equals(current[i].Id, normalized.Id, StringComparison.OrdinalIgnoreCase))
                        {
                            matchIdx = i;
                            break;
                        }
                    }
                }

                if (matchIdx < 0 && !callerProvidedId)
                {
                    for (int i = 0; i < current.Count; i++)
                    {
                        ProviderKeyEntry existing = current[i];
                        if (string.Equals(existing.Provider, normalized.Provider, StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(existing.ApiKey, normalized.ApiKey, StringComparison.Ordinal) &&
                            string.Equals(existing.BaseUrl, normalized.BaseUrl, StringComparison.OrdinalIgnoreCase))
                        {
                            matchIdx = i;
                            normalized.Id = existing.Id;
                            break;
                        }
                    }
                }

                if (matchIdx >= 0)
                {
                    // Preserve existing secret if caller updates metadata without re-sending ApiKey
                    if (string.IsNullOrEmpty(normalized.ApiKey) && !string.IsNullOrEmpty(current[matchIdx].ApiKey))
                    {
                        normalized.ApiKey = current[matchIdx].ApiKey;
                    }
                    if (!IsEntryUsable(normalized))
                    {
                        return null;
                    }
                    current[matchIdx] = normalized;
                }
                else
                {
                    if (!IsEntryUsable(normalized))
                    {
                        return null;
                    }
                    if (string.IsNullOrWhiteSpace(normalized.Id))
                    {
                        normalized.Id = GenerateUniqueId(current);
                    }
                    current.Add(normalized);
                }

                RegisterEntriesForScrubbing(current);
                if (!SaveEntriesLocked(current, true))
                {
                    return null;
                }
                if (string.IsNullOrWhiteSpace(entry.Id))
                {
                    entry.Id = normalized.Id;
                }
                return normalized.Clone();
            }
        }

        public static bool RemoveEntry(string entryId)
        {
            if (string.IsNullOrWhiteSpace(entryId)) return false;
            string targetId = entryId.Trim();

            lock (VaultLock)
            {
                List<ProviderKeyEntry> current = CloneEntryList(LoadEntriesLocked());
                int removed = 0;
                for (int i = current.Count - 1; i >= 0; i--)
                {
                    if (string.Equals(current[i].Id, targetId, StringComparison.OrdinalIgnoreCase))
                    {
                        current.RemoveAt(i);
                        removed++;
                    }
                }

                if (removed <= 0)
                {
                    return false;
                }

                RemoveCooldownsForEntry(targetId);
                return SaveEntriesLocked(current, true);
            }
        }

        public static List<ProviderKeyEntry> GetActiveHealthyKeys(string provider, string modelName)
        {
            var result = new List<ProviderKeyEntry>();
            if (string.IsNullOrWhiteSpace(provider)) return result;

            string normProvider = NormalizeProvider(provider);
            List<ProviderKeyEntry> all = LoadEntries();
            var candidates = new List<IndexedEntry>();

            for (int i = 0; i < all.Count; i++)
            {
                ProviderKeyEntry e = all[i];
                if (e == null || !e.Enabled) continue;
                if (!string.Equals(e.Provider, normProvider, StringComparison.OrdinalIgnoreCase)) continue;
                if (!IsEntryUsable(e)) continue;
                if (IsKeyModelOnCooldown(e.Id, modelName)) continue;

                var item = new IndexedEntry();
                item.Entry = e;
                item.OriginalIndex = i;
                candidates.Add(item);
            }

            candidates.Sort(delegate(IndexedEntry a, IndexedEntry b)
            {
                int cmp = a.Entry.Priority.CompareTo(b.Entry.Priority);
                if (cmp != 0) return cmp;
                cmp = GetTierRank(a.Entry.DetectedTier).CompareTo(GetTierRank(b.Entry.DetectedTier));
                if (cmp != 0) return cmp;
                return a.OriginalIndex.CompareTo(b.OriginalIndex);
            });

            for (int i = 0; i < candidates.Count; i++)
            {
                result.Add(candidates[i].Entry);
            }
            return result;
        }

        public static List<ProviderKeyEntry> GetAllActiveHealthyKeysOrdered(string preferredProvider, string modelName)
        {
            var result = new List<ProviderKeyEntry>();
            string pref = string.Empty;
            if (!string.IsNullOrWhiteSpace(preferredProvider))
            {
                string trimmedPref = preferredProvider.Trim().ToLowerInvariant();
                if (!string.Equals(trimmedPref, "auto", StringComparison.Ordinal))
                {
                    pref = NormalizeProviderOrEmpty(trimmedPref);
                }
            }

            List<ProviderKeyEntry> all = LoadEntries();
            var candidates = new List<IndexedEntry>();

            for (int i = 0; i < all.Count; i++)
            {
                ProviderKeyEntry e = all[i];
                if (e == null || !e.Enabled) continue;
                if (!IsEntryUsable(e)) continue;
                if (IsKeyModelOnCooldown(e.Id, modelName)) continue;

                var item = new IndexedEntry();
                item.Entry = e;
                item.OriginalIndex = i;
                candidates.Add(item);
            }

            candidates.Sort(delegate(IndexedEntry a, IndexedEntry b)
            {
                if (!string.IsNullOrEmpty(pref))
                {
                    int aPref = string.Equals(a.Entry.Provider, pref, StringComparison.OrdinalIgnoreCase) ? 0 : 1;
                    int bPref = string.Equals(b.Entry.Provider, pref, StringComparison.OrdinalIgnoreCase) ? 0 : 1;
                    if (aPref != bPref) return aPref.CompareTo(bPref);
                }

                int cmp = a.Entry.Priority.CompareTo(b.Entry.Priority);
                if (cmp != 0) return cmp;

                cmp = GetTierRank(a.Entry.DetectedTier).CompareTo(GetTierRank(b.Entry.DetectedTier));
                if (cmp != 0) return cmp;

                cmp = GetDefaultProviderRank(a.Entry.Provider).CompareTo(GetDefaultProviderRank(b.Entry.Provider));
                if (cmp != 0) return cmp;

                return a.OriginalIndex.CompareTo(b.OriginalIndex);
            });

            for (int i = 0; i < candidates.Count; i++)
            {
                result.Add(candidates[i].Entry);
            }
            return result;
        }

        public static void MarkKeyModelCooldown(string entryId, string modelName, int cooldownSec, string reason)
        {
            if (string.IsNullOrWhiteSpace(entryId)) return;

            string normId = entryId.Trim().ToLowerInvariant();
            string normModel = NormalizeCooldownModel(modelName);
            string key = normId + "|" + normModel;

            lock (CooldownLock)
            {
                if (cooldownSec <= 0)
                {
                    Cooldowns.Remove(key);
                    return;
                }

                int clampedSec = cooldownSec > MaxCooldownSec ? MaxCooldownSec : cooldownSec;
                long untilMs = GetNowTickMs() + (long)clampedSec * 1000L;
                Cooldowns[key] = untilMs;
            }

            try
            {
                string safeReason = SecurityPolicy.ScrubSecretsForLog(reason ?? string.Empty);
                TrayLogger.Log(
                    "PROVIDER_VAULT_COOLDOWN id=" + normId +
                    " model=" + normModel +
                    " sec=" + (cooldownSec > MaxCooldownSec ? MaxCooldownSec : cooldownSec) +
                    " reason=" + safeReason);
            }
            catch { }
        }

        public static bool IsKeyModelOnCooldown(string entryId, string modelName)
        {
            return GetCooldownRemainingSec(entryId, modelName) > 0L;
        }

        public static long GetCooldownRemainingSec(string entryId, string modelName)
        {
            if (string.IsNullOrWhiteSpace(entryId)) return 0L;

            string normId = entryId.Trim().ToLowerInvariant();
            string normModel = NormalizeCooldownModel(modelName);
            string specificKey = normId + "|" + normModel;
            string wildcardKey = normId + "|*";
            long nowMs = GetNowTickMs();

            lock (CooldownLock)
            {
                long maxRemMs = GetRemainingMsLocked(specificKey, nowMs);
                if (!string.Equals(normModel, "*", StringComparison.Ordinal))
                {
                    long wildRemMs = GetRemainingMsLocked(wildcardKey, nowMs);
                    if (wildRemMs > maxRemMs)
                    {
                        maxRemMs = wildRemMs;
                    }
                }
                if (maxRemMs <= 0L) return 0L;
                return (maxRemMs + 999L) / 1000L;
            }
        }

        public static void ClearAllCooldowns()
        {
            lock (CooldownLock)
            {
                Cooldowns.Clear();
            }
        }

        public static void UpdateDetectedTier(string entryId, string tier)
        {
            if (string.IsNullOrWhiteSpace(entryId)) return;
            string targetId = entryId.Trim();
            string normTier = NormalizeTier(tier);

            lock (VaultLock)
            {
                List<ProviderKeyEntry> current = CloneEntryList(LoadEntriesLocked());
                bool changed = false;
                for (int i = 0; i < current.Count; i++)
                {
                    if (string.Equals(current[i].Id, targetId, StringComparison.OrdinalIgnoreCase))
                    {
                        if (!string.Equals(current[i].DetectedTier, normTier, StringComparison.Ordinal))
                        {
                            current[i].DetectedTier = normTier;
                            changed = true;
                        }
                        break;
                    }
                }
                if (changed)
                {
                    SaveEntriesLocked(current, true);
                }
            }
        }

        public static string MaskKeyForUi(string rawKey)
        {
            if (string.IsNullOrWhiteSpace(rawKey)) return string.Empty;
            string s = rawKey.Trim();
            if (s.Length <= 8) return "****";

            string suffix4 = s.Substring(s.Length - 4);
            if (s.StartsWith("AIza", StringComparison.Ordinal))
            {
                return "AIza..." + suffix4;
            }
            if (s.StartsWith("sk-", StringComparison.OrdinalIgnoreCase))
            {
                return s.Substring(0, 3) + "..." + suffix4;
            }
            if (s.StartsWith("AQ.", StringComparison.Ordinal))
            {
                return "AQ...." + suffix4;
            }
            if (s.Length >= 12)
            {
                return s.Substring(0, 4) + "..." + suffix4;
            }
            return s.Substring(0, 2) + "..." + s.Substring(s.Length - 2);
        }

        public static void RegisterAllSecretsForScrubbing()
        {
            bool isTestOverride;
            lock (VaultLock)
            {
                isTestOverride = !string.IsNullOrEmpty(_testVaultPathOverride);
                List<ProviderKeyEntry> entries = LoadEntriesLocked();
                RegisterEntriesForScrubbing(entries);
            }

            if (!isTestOverride)
            {
                RegisterLegacyEnvSecrets();
            }
        }

        public static string GetPrimaryGeminiKey()
        {
            bool isTestOverride;
            List<ProviderKeyEntry> all;
            lock (VaultLock)
            {
                isTestOverride = !string.IsNullOrEmpty(_testVaultPathOverride);
                all = CloneEntryList(LoadEntriesLocked());
            }

            var candidates = new List<IndexedEntry>();
            for (int i = 0; i < all.Count; i++)
            {
                ProviderKeyEntry e = all[i];
                if (e == null || !e.Enabled) continue;
                if (!string.Equals(e.Provider, ProviderGemini, StringComparison.OrdinalIgnoreCase)) continue;
                if (string.IsNullOrWhiteSpace(e.ApiKey)) continue;
                if (IsKeyModelOnCooldown(e.Id, "*")) continue;

                var item = new IndexedEntry();
                item.Entry = e;
                item.OriginalIndex = i;
                item.HasAnyCooldown = HasAnyActiveCooldownForEntry(e.Id);
                candidates.Add(item);
            }

            if (candidates.Count > 0)
            {
                candidates.Sort(delegate(IndexedEntry a, IndexedEntry b)
                {
                    int aCool = a.HasAnyCooldown ? 1 : 0;
                    int bCool = b.HasAnyCooldown ? 1 : 0;
                    if (aCool != bCool) return aCool.CompareTo(bCool);

                    int cmp = a.Entry.Priority.CompareTo(b.Entry.Priority);
                    if (cmp != 0) return cmp;

                    cmp = GetTierRank(a.Entry.DetectedTier).CompareTo(GetTierRank(b.Entry.DetectedTier));
                    if (cmp != 0) return cmp;

                    return a.OriginalIndex.CompareTo(b.OriginalIndex);
                });

                string primary = candidates[0].Entry.ApiKey;
                SecurityPolicy.RegisterRuntimeSecret(primary);
                return primary;
            }

            if (!isTestOverride)
            {
                return LoadLegacyPrimaryGeminiKey();
            }

            return null;
        }

        public static bool HasAnyConfiguredKeyOrCli(UserSettings settings)
        {
            bool isTestOverride;
            List<ProviderKeyEntry> all;
            lock (VaultLock)
            {
                isTestOverride = !string.IsNullOrEmpty(_testVaultPathOverride);
                all = CloneEntryList(LoadEntriesLocked());
            }

            for (int i = 0; i < all.Count; i++)
            {
                ProviderKeyEntry e = all[i];
                if (e != null && e.Enabled && IsEntryUsable(e))
                {
                    return true;
                }
            }

            if (!isTestOverride)
            {
                string legacyGemini = LoadLegacyPrimaryGeminiKey();
                if (!string.IsNullOrEmpty(legacyGemini))
                {
                    return true;
                }
            }

            bool allowClaude = (settings == null || settings.EnableClaudeCliBridge);
            if (allowClaude)
            {
                try
                {
                    if (!string.IsNullOrEmpty(CliBridgeProvider.ResolveClaudeExecutable()))
                    {
                        return true;
                    }
                }
                catch { }
            }

            bool allowCodex = (settings == null || settings.EnableCodexCliBridge);
            if (allowCodex)
            {
                try
                {
                    if (!string.IsNullOrEmpty(CliBridgeProvider.ResolveCodexExecutable()))
                    {
                        return true;
                    }
                }
                catch { }
            }

            return false;
        }

        private sealed class IndexedEntry
        {
            public ProviderKeyEntry Entry;
            public int OriginalIndex;
            public bool HasAnyCooldown;
        }

        private static string GetDefaultVaultFilePath()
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
            return Path.Combine(Path.Combine(appData, "DeskDive"), "provider_vault.dpapi");
        }

        private static void InvalidateCacheLocked()
        {
            _cachedPath = null;
            _cachedLastWriteUtcTicks = -1L;
            _cachedFileLength = -1L;
            _cachedEntries = null;
        }

        private static void QuarantineCorruptProviderVaultLocked(string path, long mtimeTicks, long len)
        {
            InvalidateCacheLocked();
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
            try
            {
                if (SecurityPolicy.HasReparsePointInHierarchy(path)) return;
                string stamp = DateTime.UtcNow.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
                string corruptPath = path + ".corrupt." + stamp + "." + Process.GetCurrentProcess().Id.ToString(CultureInfo.InvariantCulture);
                if (!File.Exists(corruptPath))
                {
                    File.Move(path, corruptPath);
                    TrayLogger.Log("PROVIDER_VAULT_QUARANTINED path=" + Path.GetFileName(corruptPath) + " bytes=" + len.ToString(CultureInfo.InvariantCulture));
                }
            }
            catch (Exception ex)
            {
                try
                {
                    TrayLogger.Log("PROVIDER_VAULT_QUARANTINE_ERR: " + SecurityPolicy.ScrubSecretsForLog(ex.Message));
                }
                catch { }
            }
        }

        private static List<ProviderKeyEntry> LoadEntriesLocked()
        {
            bool isTestOverride = !string.IsNullOrEmpty(_testVaultPathOverride);
            string path = isTestOverride ? _testVaultPathOverride : GetDefaultVaultFilePath();

            if (string.IsNullOrEmpty(path))
            {
                return new List<ProviderKeyEntry>();
            }

            try
            {
                if (SecurityPolicy.HasReparsePointInHierarchy(path))
                {
                    TrayLogger.Log("PROVIDER_VAULT_LOAD_ERR: reparse_point_blocked");
                    return new List<ProviderKeyEntry>();
                }
            }
            catch
            {
                return new List<ProviderKeyEntry>();
            }

            if (!File.Exists(path))
            {
                if (isTestOverride)
                {
                    return new List<ProviderKeyEntry>();
                }

                List<ProviderKeyEntry> migrated = CollectLegacyEntries();
                if (migrated.Count > 0)
                {
                    RegisterEntriesForScrubbing(migrated);
                    SaveEntriesLocked(migrated, true);
                    try
                    {
                        TrayLogger.Log("PROVIDER_VAULT_MIGRATED count=" + migrated.Count);
                    }
                    catch { }
                    return migrated;
                }
                return new List<ProviderKeyEntry>();
            }

            try
            {
                var fi = new FileInfo(path);
                if (fi.Length <= 0L || fi.Length > MaxVaultFileBytes)
                {
                    if (fi.Length > MaxVaultFileBytes)
                    {
                        TrayLogger.Log("PROVIDER_VAULT_LOAD_ERR: file_too_large bytes=" + fi.Length);
                    }
                    QuarantineCorruptProviderVaultLocked(path, fi.LastWriteTimeUtc.Ticks, fi.Length);
                    return new List<ProviderKeyEntry>();
                }

                long mtimeTicks = fi.LastWriteTimeUtc.Ticks;
                long fileLen = fi.Length;
                if (_cachedEntries != null &&
                    string.Equals(_cachedPath, path, StringComparison.OrdinalIgnoreCase) &&
                    _cachedLastWriteUtcTicks == mtimeTicks &&
                    _cachedFileLength == fileLen)
                {
                    return _cachedEntries;
                }

                byte[] protectedBytes = ReadAllBytesLimited(path, MaxVaultFileBytes);
                if (protectedBytes == null || protectedBytes.Length == 0)
                {
                    QuarantineCorruptProviderVaultLocked(path, mtimeTicks, fileLen);
                    return new List<ProviderKeyEntry>();
                }

                byte[] plainBytes = null;
                string json = null;
                try
                {
                    plainBytes = ProtectedData.Unprotect(protectedBytes, VaultEntropy, DataProtectionScope.CurrentUser);
                    if (plainBytes == null || plainBytes.Length == 0)
                    {
                        QuarantineCorruptProviderVaultLocked(path, mtimeTicks, fileLen);
                        return new List<ProviderKeyEntry>();
                    }
                    int offset = (plainBytes.Length >= 3 && plainBytes[0] == 0xEF && plainBytes[1] == 0xBB && plainBytes[2] == 0xBF) ? 3 : 0;
                    json = Utf8NoBom.GetString(plainBytes, offset, plainBytes.Length - offset);
                }
                catch (Exception unprotEx)
                {
                    QuarantineCorruptProviderVaultLocked(path, mtimeTicks, fileLen);
                    try
                    {
                        TrayLogger.Log("PROVIDER_VAULT_CORRUPT: " + SecurityPolicy.ScrubSecretsForLog(unprotEx.Message));
                    }
                    catch { }
                    return new List<ProviderKeyEntry>();
                }
                finally
                {
                    if (plainBytes != null)
                    {
                        Array.Clear(plainBytes, 0, plainBytes.Length);
                    }
                }

                bool migratedFlag;
                List<ProviderKeyEntry> parsed = DeserializeVaultJson(json, out migratedFlag);
                RegisterEntriesForScrubbing(parsed);

                if (!isTestOverride && parsed.Count == 0 && !migratedFlag)
                {
                    List<ProviderKeyEntry> migrated = CollectLegacyEntries();
                    if (migrated.Count > 0)
                    {
                        RegisterEntriesForScrubbing(migrated);
                        SaveEntriesLocked(migrated, true);
                        try
                        {
                            TrayLogger.Log("PROVIDER_VAULT_MIGRATED count=" + migrated.Count);
                        }
                        catch { }
                        return migrated;
                    }
                }

                _cachedPath = path;
                _cachedLastWriteUtcTicks = mtimeTicks;
                _cachedFileLength = fileLen;
                _cachedEntries = parsed;
                return parsed;
            }
            catch (Exception ex)
            {
                try
                {
                    TrayLogger.Log("PROVIDER_VAULT_LOAD_ERR: " + SecurityPolicy.ScrubSecretsForLog(ex.Message));
                }
                catch { }
                return new List<ProviderKeyEntry>();
            }
        }

        private static bool SaveEntriesLocked(List<ProviderKeyEntry> entries, bool migratedFlag)
        {
            bool isTestOverride = !string.IsNullOrEmpty(_testVaultPathOverride);
            string path = isTestOverride ? _testVaultPathOverride : GetDefaultVaultFilePath();
            if (string.IsNullOrEmpty(path)) return false;

            string tmpPath = null;
            byte[] plainBytes = null;
            try
            {
                if (SecurityPolicy.HasReparsePointInHierarchy(path))
                {
                    TrayLogger.Log("PROVIDER_VAULT_SAVE_ERR: reparse_point_blocked");
                    return false;
                }

                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir))
                {
                    if (SecurityPolicy.HasReparsePointInHierarchy(dir))
                    {
                        TrayLogger.Log("PROVIDER_VAULT_SAVE_ERR: dir_reparse_point_blocked");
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

                string json = SerializeVaultJson(entries, migratedFlag);
                plainBytes = Utf8NoBom.GetBytes(json);
                byte[] protectedBytes = ProtectedData.Protect(plainBytes, VaultEntropy, DataProtectionScope.CurrentUser);

                if (protectedBytes == null || protectedBytes.Length == 0 || protectedBytes.Length > MaxVaultFileBytes)
                {
                    TrayLogger.Log("PROVIDER_VAULT_SAVE_ERR: payload_size_out_of_range");
                    return false;
                }

                int seq = Interlocked.Increment(ref _saveSeq);
                tmpPath = path + ".tmp." + Process.GetCurrentProcess().Id + "." + seq;
                if (SecurityPolicy.IsReparsePointPath(tmpPath))
                {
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
                    _cachedPath = path;
                    _cachedLastWriteUtcTicks = fi.LastWriteTimeUtc.Ticks;
                    _cachedFileLength = fi.Length;
                    _cachedEntries = CloneEntryList(entries);
                }
                catch
                {
                    InvalidateCacheLocked();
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
                try
                {
                    TrayLogger.Log("PROVIDER_VAULT_SAVE_ERR: " + SecurityPolicy.ScrubSecretsForLog(ex.Message));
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

        private static List<ProviderKeyEntry> CollectLegacyEntries()
        {
            var collected = new List<ProviderKeyEntry>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            int nextPriority = 0;

            // 1. Environment variables
            AddSplitKeys(collected, seen, ProviderGemini, "Gemini (env)", GetEnvSafe("GEMINI_API_KEYS"), string.Empty, ref nextPriority);
            AddSingleLegacyKey(collected, seen, ProviderGemini, "Gemini (env)", GetEnvSafe("GEMINI_API_KEY"), string.Empty, ref nextPriority);
            AddSingleLegacyKey(collected, seen, ProviderOpenAi, "OpenAI (env)", GetEnvSafe("OPENAI_API_KEY"), string.Empty, ref nextPriority);
            AddSingleLegacyKey(collected, seen, ProviderAnthropic, "Anthropic (env)", GetEnvSafe("ANTHROPIC_API_KEY"), string.Empty, ref nextPriority);
            AddSingleLegacyKey(collected, seen, ProviderOpenRouter, "OpenRouter (env)", GetEnvSafe("OPENROUTER_API_KEY"), string.Empty, ref nextPriority);
            AddSingleLegacyKey(collected, seen, ProviderCustom, "DeepSeek (env)", GetEnvSafe("DEEPSEEK_API_KEY"), DeepSeekDefaultBaseUrl, ref nextPriority);

            // 2. Legacy %APPDATA%\DeskDive\api_key.dpapi (null entropy — matches GeminiClient.LoadApiKey)
            string legacyDpapiKey = ReadLegacyApiKeyDpapi();
            AddSingleLegacyKey(collected, seen, ProviderGemini, "Gemini (migrated)", legacyDpapiKey, string.Empty, ref nextPriority);

            // 3. Legacy %USERPROFILE%\.config\deskdive\env
            CollectFromLegacyEnvFile(collected, seen, ref nextPriority);

            return collected;
        }

        private static string LoadLegacyPrimaryGeminiKey()
        {
            string envSingle = CleanSecretToken(GetEnvSafe("GEMINI_API_KEY"));
            if (!string.IsNullOrEmpty(envSingle))
            {
                SecurityPolicy.RegisterRuntimeSecret(envSingle);
                return envSingle;
            }

            string envMulti = GetEnvSafe("GEMINI_API_KEYS");
            if (!string.IsNullOrEmpty(envMulti))
            {
                string[] parts = envMulti.Split(new char[] { ',', ';', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                for (int i = 0; i < parts.Length; i++)
                {
                    string tok = CleanSecretToken(parts[i]);
                    if (!string.IsNullOrEmpty(tok))
                    {
                        SecurityPolicy.RegisterRuntimeSecret(tok);
                        return tok;
                    }
                }
            }

            string dpapi = ReadLegacyApiKeyDpapi();
            if (!string.IsNullOrEmpty(dpapi))
            {
                SecurityPolicy.RegisterRuntimeSecret(dpapi);
                return dpapi;
            }

            var envOnly = new List<ProviderKeyEntry>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            int prio = 0;
            CollectFromLegacyEnvFile(envOnly, seen, ref prio);
            for (int i = 0; i < envOnly.Count; i++)
            {
                if (string.Equals(envOnly[i].Provider, ProviderGemini, StringComparison.OrdinalIgnoreCase) &&
                    !string.IsNullOrEmpty(envOnly[i].ApiKey))
                {
                    SecurityPolicy.RegisterRuntimeSecret(envOnly[i].ApiKey);
                    return envOnly[i].ApiKey;
                }
            }

            return null;
        }

        private static string ReadLegacyApiKeyDpapi()
        {
            byte[] rawBytes = null;
            try
            {
                string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                if (string.IsNullOrEmpty(appData)) return null;

                string dpapiPath = Path.Combine(appData, @"DeskDive\api_key.dpapi");
                if (!File.Exists(dpapiPath) || SecurityPolicy.IsReparsePointPath(dpapiPath)) return null;

                string parentDir = Path.GetDirectoryName(dpapiPath);
                if (!string.IsNullOrEmpty(parentDir) && SecurityPolicy.IsReparsePointPath(parentDir)) return null;

                var fi = new FileInfo(dpapiPath);
                if (fi.Length <= 0L || fi.Length > MaxLegacyKeyFileBytes) return null;

                byte[] protectedBytes = ReadAllBytesLimited(dpapiPath, MaxLegacyKeyFileBytes);
                if (protectedBytes == null || protectedBytes.Length == 0) return null;

                rawBytes = ProtectedData.Unprotect(protectedBytes, null, DataProtectionScope.CurrentUser);
                if (rawBytes == null || rawBytes.Length == 0) return null;

                string val = Utf8NoBom.GetString(rawBytes);
                if (val.StartsWith("\uFEFF", StringComparison.Ordinal))
                {
                    val = val.Substring(1);
                }
                val = CleanSecretToken(val);
                if (!string.IsNullOrEmpty(val))
                {
                    SecurityPolicy.RegisterRuntimeSecret(val);
                    return val;
                }
            }
            catch { }
            finally
            {
                if (rawBytes != null)
                {
                    Array.Clear(rawBytes, 0, rawBytes.Length);
                }
            }
            return null;
        }

        private static void CollectFromLegacyEnvFile(
            List<ProviderKeyEntry> target,
            HashSet<string> seen,
            ref int nextPriority)
        {
            try
            {
                string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                if (string.IsNullOrEmpty(profile)) return;

                string envPath = Path.Combine(profile, @".config\deskdive\env");
                if (!File.Exists(envPath) || SecurityPolicy.IsReparsePointPath(envPath)) return;

                string parentDir = Path.GetDirectoryName(envPath);
                if (!string.IsNullOrEmpty(parentDir) && SecurityPolicy.IsReparsePointPath(parentDir)) return;

                var fi = new FileInfo(envPath);
                if (fi.Length <= 0L || fi.Length > MaxLegacyKeyFileBytes) return;

                byte[] bytes = ReadAllBytesLimited(envPath, MaxLegacyKeyFileBytes);
                if (bytes == null || bytes.Length == 0) return;

                int offset = (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF) ? 3 : 0;
                string content = Utf8NoBom.GetString(bytes, offset, bytes.Length - offset);
                string[] lines = content.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);

                for (int i = 0; i < lines.Length; i++)
                {
                    string s = lines[i];
                    if (s == null) continue;
                    s = s.Trim();
                    if (s.Length == 0 || s[0] == '#') continue;
                    if (s.StartsWith("\uFEFF", StringComparison.Ordinal))
                    {
                        s = s.Substring(1).Trim();
                    }
                    if (s.StartsWith("export ", StringComparison.Ordinal))
                    {
                        s = s.Substring(7).Trim();
                    }

                    int eq = s.IndexOf('=');
                    if (eq <= 0) continue;

                    string k = s.Substring(0, eq).Trim();
                    string v = s.Substring(eq + 1).Trim();

                    if (string.Equals(k, "GEMINI_API_KEYS", StringComparison.Ordinal))
                    {
                        AddSplitKeys(target, seen, ProviderGemini, "Gemini (env file)", v, string.Empty, ref nextPriority);
                    }
                    else if (string.Equals(k, "GEMINI_API_KEY", StringComparison.Ordinal))
                    {
                        AddSingleLegacyKey(target, seen, ProviderGemini, "Gemini (env file)", v, string.Empty, ref nextPriority);
                    }
                    else if (string.Equals(k, "OPENAI_API_KEY", StringComparison.Ordinal))
                    {
                        AddSingleLegacyKey(target, seen, ProviderOpenAi, "OpenAI (env file)", v, string.Empty, ref nextPriority);
                    }
                    else if (string.Equals(k, "ANTHROPIC_API_KEY", StringComparison.Ordinal))
                    {
                        AddSingleLegacyKey(target, seen, ProviderAnthropic, "Anthropic (env file)", v, string.Empty, ref nextPriority);
                    }
                    else if (string.Equals(k, "OPENROUTER_API_KEY", StringComparison.Ordinal))
                    {
                        AddSingleLegacyKey(target, seen, ProviderOpenRouter, "OpenRouter (env file)", v, string.Empty, ref nextPriority);
                    }
                    else if (string.Equals(k, "DEEPSEEK_API_KEY", StringComparison.Ordinal))
                    {
                        AddSingleLegacyKey(target, seen, ProviderCustom, "DeepSeek (env file)", v, DeepSeekDefaultBaseUrl, ref nextPriority);
                    }
                }
            }
            catch { }
        }

        private static void AddSplitKeys(
            List<ProviderKeyEntry> target,
            HashSet<string> seen,
            string provider,
            string label,
            string rawMulti,
            string baseUrl,
            ref int nextPriority)
        {
            if (string.IsNullOrWhiteSpace(rawMulti)) return;
            string cleaned = rawMulti.Trim().Trim('"', '\'');
            string[] parts = cleaned.Split(new char[] { ',', ';', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < parts.Length; i++)
            {
                AddSingleLegacyKey(target, seen, provider, label, parts[i], baseUrl, ref nextPriority);
            }
        }

        private static void AddSingleLegacyKey(
            List<ProviderKeyEntry> target,
            HashSet<string> seen,
            string provider,
            string label,
            string rawKey,
            string baseUrl,
            ref int nextPriority)
        {
            string key = CleanSecretToken(rawKey);
            if (string.IsNullOrEmpty(key)) return;

            string normProvider = NormalizeProvider(provider);
            string dedup = normProvider + "|" + key;
            if (!seen.Add(dedup)) return;

            SecurityPolicy.RegisterRuntimeSecret(key);

            var entry = new ProviderKeyEntry();
            entry.Id = "k_" + ComputeShortSha256Hex(dedup);
            entry.Provider = normProvider;
            entry.Label = label;
            entry.ApiKey = key;
            entry.BaseUrl = baseUrl ?? string.Empty;
            entry.ModelOverride = string.Empty;
            entry.Enabled = true;
            entry.Priority = nextPriority;
            entry.DetectedTier = "unknown";
            entry.AllowLocalLoopback = false;
            nextPriority += 10;

            target.Add(entry);
        }

        private static void RegisterLegacyEnvSecrets()
        {
            string[] names = new string[]
            {
                "GEMINI_API_KEY",
                "GEMINI_API_KEYS",
                "OPENAI_API_KEY",
                "ANTHROPIC_API_KEY",
                "OPENROUTER_API_KEY",
                "DEEPSEEK_API_KEY"
            };

            for (int i = 0; i < names.Length; i++)
            {
                string raw = GetEnvSafe(names[i]);
                if (string.IsNullOrWhiteSpace(raw)) continue;
                string[] parts = raw.Split(new char[] { ',', ';', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                for (int j = 0; j < parts.Length; j++)
                {
                    string tok = CleanSecretToken(parts[j]);
                    if (!string.IsNullOrEmpty(tok))
                    {
                        SecurityPolicy.RegisterRuntimeSecret(tok);
                    }
                }
            }
        }

        private static void RegisterEntriesForScrubbing(List<ProviderKeyEntry> entries)
        {
            if (entries == null) return;
            for (int i = 0; i < entries.Count; i++)
            {
                ProviderKeyEntry e = entries[i];
                if (e != null && !string.IsNullOrWhiteSpace(e.ApiKey))
                {
                    SecurityPolicy.RegisterRuntimeSecret(e.ApiKey);
                }
            }
        }

        private static string SerializeVaultJson(List<ProviderKeyEntry> entries, bool migratedFlag)
        {
            var entryObjs = new List<object>(entries != null ? entries.Count : 0);
            if (entries != null)
            {
                for (int i = 0; i < entries.Count; i++)
                {
                    ProviderKeyEntry e = entries[i];
                    if (e == null) continue;
                    var map = new Dictionary<string, object>(10, StringComparer.Ordinal);
                    map["id"] = e.Id ?? string.Empty;
                    map["provider"] = NormalizeProvider(e.Provider);
                    map["label"] = e.Label ?? string.Empty;
                    map["apiKey"] = e.ApiKey ?? string.Empty;
                    map["baseUrl"] = e.BaseUrl ?? string.Empty;
                    map["modelOverride"] = e.ModelOverride ?? string.Empty;
                    map["enabled"] = e.Enabled;
                    map["priority"] = e.Priority;
                    map["detectedTier"] = NormalizeTier(e.DetectedTier);
                    map["allowLocalLoopback"] = e.AllowLocalLoopback;
                    entryObjs.Add(map);
                }
            }

            var root = new Dictionary<string, object>(3, StringComparer.Ordinal);
            root["version"] = 1;
            root["migrated"] = migratedFlag;
            root["entries"] = entryObjs;

            var js = new JavaScriptSerializer();
            js.MaxJsonLength = MaxVaultJsonLength;
            return js.Serialize(root);
        }

        private static List<ProviderKeyEntry> DeserializeVaultJson(string json, out bool migratedFlag)
        {
            migratedFlag = false;
            var result = new List<ProviderKeyEntry>();
            if (string.IsNullOrWhiteSpace(json)) return result;

            var js = new JavaScriptSerializer();
            js.MaxJsonLength = MaxVaultJsonLength;
            object rootObj = js.DeserializeObject(json);
            if (rootObj == null) return result;

            IList rawEntries = null;
            var rootDict = rootObj as Dictionary<string, object>;
            if (rootDict != null)
            {
                migratedFlag = ReadDictBool(rootDict, "migrated", false);
                object entriesObj;
                if (rootDict.TryGetValue("entries", out entriesObj))
                {
                    rawEntries = entriesObj as IList;
                }
            }
            else
            {
                rawEntries = rootObj as IList;
                migratedFlag = (rawEntries != null && rawEntries.Count > 0);
            }

            if (rawEntries == null) return result;

            var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < rawEntries.Count; i++)
            {
                var itemDict = rawEntries[i] as Dictionary<string, object>;
                if (itemDict == null) continue;

                var entry = new ProviderKeyEntry();
                entry.Id = ReadDictString(itemDict, "id", string.Empty);
                entry.Provider = ReadDictString(itemDict, "provider", ProviderGemini);
                entry.Label = ReadDictString(itemDict, "label", string.Empty);
                entry.ApiKey = ReadDictString(itemDict, "apiKey", string.Empty);
                entry.BaseUrl = ReadDictString(itemDict, "baseUrl", string.Empty);
                entry.ModelOverride = ReadDictString(itemDict, "modelOverride", string.Empty);
                entry.Enabled = ReadDictBool(itemDict, "enabled", true);
                entry.Priority = ReadDictInt(itemDict, "priority", 10);
                entry.DetectedTier = ReadDictString(itemDict, "detectedTier", "unknown");
                entry.AllowLocalLoopback = ReadDictBool(itemDict, "allowLocalLoopback", false);

                ProviderKeyEntry normalized = NormalizeSingleEntry(entry);
                if (!IsEntryUsable(normalized)) continue;
                if (string.IsNullOrWhiteSpace(normalized.Id) || !seenIds.Add(normalized.Id))
                {
                    normalized.Id = GenerateUniqueId(result);
                    seenIds.Add(normalized.Id);
                }
                result.Add(normalized);
            }

            return result;
        }

        private static List<ProviderKeyEntry> NormalizeEntryList(List<ProviderKeyEntry> entries)
        {
            var result = new List<ProviderKeyEntry>();
            if (entries == null) return result;

            var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < entries.Count; i++)
            {
                if (entries[i] == null) continue;
                ProviderKeyEntry norm = NormalizeSingleEntry(entries[i]);
                if (!IsEntryUsable(norm)) continue;

                if (string.IsNullOrWhiteSpace(norm.Id))
                {
                    norm.Id = GenerateUniqueId(result);
                }

                if (!seenIds.Add(norm.Id))
                {
                    for (int j = 0; j < result.Count; j++)
                    {
                        if (string.Equals(result[j].Id, norm.Id, StringComparison.OrdinalIgnoreCase))
                        {
                            result[j] = norm;
                            break;
                        }
                    }
                    continue;
                }

                result.Add(norm);
            }

            return result;
        }

        private static ProviderKeyEntry NormalizeSingleEntry(ProviderKeyEntry src)
        {
            ProviderKeyEntry e = src.Clone();
            e.Id = (e.Id ?? string.Empty).Trim();
            if (e.Id.Length > 64) e.Id = e.Id.Substring(0, 64);

            e.Provider = NormalizeProvider(e.Provider);
            e.ApiKey = CleanSecretToken(e.ApiKey);
            e.BaseUrl = (e.BaseUrl ?? string.Empty).Trim();
            if (e.BaseUrl.Length > 512) e.BaseUrl = e.BaseUrl.Substring(0, 512);

            e.ModelOverride = (e.ModelOverride ?? string.Empty).Trim();
            if (e.ModelOverride.Length > 128) e.ModelOverride = e.ModelOverride.Substring(0, 128);

            e.Label = (e.Label ?? string.Empty).Trim();
            if (e.Label.Length > 80) e.Label = e.Label.Substring(0, 80);
            if (string.IsNullOrEmpty(e.Label))
            {
                e.Label = DefaultLabelForProvider(e.Provider);
            }

            if (e.Priority < MinPriority) e.Priority = MinPriority;
            else if (e.Priority > MaxPriority) e.Priority = MaxPriority;

            e.DetectedTier = NormalizeTier(e.DetectedTier);
            if (!string.Equals(e.Provider, ProviderCustom, StringComparison.Ordinal))
            {
                e.AllowLocalLoopback = false;
            }
            return e;
        }

        private static bool IsEntryUsable(ProviderKeyEntry entry)
        {
            if (entry == null) return false;
            if (!string.IsNullOrWhiteSpace(entry.ApiKey)) return true;
            if (string.Equals(entry.Provider, ProviderCustom, StringComparison.OrdinalIgnoreCase) &&
                entry.AllowLocalLoopback &&
                !string.IsNullOrWhiteSpace(entry.BaseUrl))
            {
                return true;
            }
            return false;
        }

        private static string NormalizeProvider(string provider)
        {
            string norm = NormalizeProviderOrEmpty(provider);
            return string.IsNullOrEmpty(norm) ? ProviderGemini : norm;
        }

        private static string NormalizeProviderOrEmpty(string provider)
        {
            if (string.IsNullOrWhiteSpace(provider)) return string.Empty;
            string p = provider.Trim().ToLowerInvariant();
            if (string.Equals(p, ProviderGemini, StringComparison.Ordinal)) return ProviderGemini;
            if (string.Equals(p, ProviderOpenAi, StringComparison.Ordinal)) return ProviderOpenAi;
            if (string.Equals(p, ProviderAnthropic, StringComparison.Ordinal)) return ProviderAnthropic;
            if (string.Equals(p, ProviderOpenRouter, StringComparison.Ordinal)) return ProviderOpenRouter;
            if (string.Equals(p, ProviderCustom, StringComparison.Ordinal)) return ProviderCustom;
            return string.Empty;
        }

        private static string NormalizeTier(string tier)
        {
            if (string.IsNullOrWhiteSpace(tier)) return "unknown";
            string t = tier.Trim().ToLowerInvariant();
            if (string.Equals(t, "paid", StringComparison.Ordinal)) return "paid";
            if (string.Equals(t, "free", StringComparison.Ordinal)) return "free";
            return "unknown";
        }

        private static int GetTierRank(string tier)
        {
            string t = NormalizeTier(tier);
            if (string.Equals(t, "paid", StringComparison.Ordinal)) return 0;
            if (string.Equals(t, "unknown", StringComparison.Ordinal)) return 1;
            return 2;
        }

        private static int GetDefaultProviderRank(string provider)
        {
            string p = NormalizeProvider(provider);
            if (string.Equals(p, ProviderGemini, StringComparison.Ordinal)) return 0;
            if (string.Equals(p, ProviderOpenAi, StringComparison.Ordinal)) return 1;
            if (string.Equals(p, ProviderAnthropic, StringComparison.Ordinal)) return 2;
            if (string.Equals(p, ProviderOpenRouter, StringComparison.Ordinal)) return 3;
            return 4;
        }

        private static string DefaultLabelForProvider(string provider)
        {
            if (string.Equals(provider, ProviderOpenAi, StringComparison.Ordinal)) return "OpenAI";
            if (string.Equals(provider, ProviderAnthropic, StringComparison.Ordinal)) return "Anthropic";
            if (string.Equals(provider, ProviderOpenRouter, StringComparison.Ordinal)) return "OpenRouter";
            if (string.Equals(provider, ProviderCustom, StringComparison.Ordinal)) return "Custom API";
            return "Gemini";
        }

        private static string NormalizeCooldownModel(string modelName)
        {
            if (string.IsNullOrWhiteSpace(modelName)) return "*";
            return modelName.Trim().ToLowerInvariant();
        }

        private static long GetRemainingMsLocked(string key, long nowMs)
        {
            long untilTickMs;
            if (!Cooldowns.TryGetValue(key, out untilTickMs))
            {
                return 0L;
            }
            long rem = untilTickMs - nowMs;
            if (rem <= 0L)
            {
                Cooldowns.Remove(key);
                return 0L;
            }
            return rem;
        }

        private static bool HasAnyActiveCooldownForEntry(string entryId)
        {
            if (string.IsNullOrWhiteSpace(entryId)) return false;
            string prefix = entryId.Trim().ToLowerInvariant() + "|";
            long nowMs = GetNowTickMs();

            lock (CooldownLock)
            {
                List<string> expired = null;
                bool active = false;
                foreach (KeyValuePair<string, long> kv in Cooldowns)
                {
                    if (!kv.Key.StartsWith(prefix, StringComparison.Ordinal)) continue;
                    if (kv.Value <= nowMs)
                    {
                        if (expired == null) expired = new List<string>();
                        expired.Add(kv.Key);
                    }
                    else
                    {
                        active = true;
                    }
                }
                if (expired != null)
                {
                    for (int i = 0; i < expired.Count; i++)
                    {
                        Cooldowns.Remove(expired[i]);
                    }
                }
                return active;
            }
        }

        private static void RemoveCooldownsForEntry(string entryId)
        {
            if (string.IsNullOrWhiteSpace(entryId)) return;
            string prefix = entryId.Trim().ToLowerInvariant() + "|";

            lock (CooldownLock)
            {
                var toRemove = new List<string>();
                foreach (KeyValuePair<string, long> kv in Cooldowns)
                {
                    if (kv.Key.StartsWith(prefix, StringComparison.Ordinal))
                    {
                        toRemove.Add(kv.Key);
                    }
                }
                for (int i = 0; i < toRemove.Count; i++)
                {
                    Cooldowns.Remove(toRemove[i]);
                }
            }
        }

        private static long GetNowTickMs()
        {
            return unchecked((long)NativeMethods.GetTickCount64());
        }

        private static List<ProviderKeyEntry> CloneEntryList(List<ProviderKeyEntry> src)
        {
            var copy = new List<ProviderKeyEntry>(src != null ? src.Count : 0);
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

        private static string GenerateUniqueId(List<ProviderKeyEntry> existing)
        {
            for (int attempt = 0; attempt < 16; attempt++)
            {
                string candidate = "k_" + Guid.NewGuid().ToString("N").Substring(0, 8);
                bool clash = false;
                if (existing != null)
                {
                    for (int i = 0; i < existing.Count; i++)
                    {
                        if (string.Equals(existing[i].Id, candidate, StringComparison.OrdinalIgnoreCase))
                        {
                            clash = true;
                            break;
                        }
                    }
                }
                if (!clash) return candidate;
            }
            return "k_" + Guid.NewGuid().ToString("N").Substring(0, 12);
        }

        private static string ComputeShortSha256Hex(string input)
        {
            byte[] data = Utf8NoBom.GetBytes(input ?? string.Empty);
            try
            {
                using (SHA256 sha = SHA256.Create())
                {
                    byte[] hash = sha.ComputeHash(data);
                    var sb = new StringBuilder(8);
                    for (int i = 0; i < 4 && i < hash.Length; i++)
                    {
                        sb.Append(hash[i].ToString("x2", CultureInfo.InvariantCulture));
                    }
                    return sb.ToString();
                }
            }
            finally
            {
                Array.Clear(data, 0, data.Length);
            }
        }

        private static string CleanSecretToken(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
            string s = raw.Trim().Trim('"', '\'').Trim();
            if (s.IndexOf('\r') >= 0 || s.IndexOf('\n') >= 0 || s.IndexOf('\0') >= 0)
            {
                s = s.Replace("\r", string.Empty).Replace("\n", string.Empty).Replace("\0", string.Empty).Trim();
            }
            return s;
        }

        private static string GetEnvSafe(string name)
        {
            try
            {
                return Environment.GetEnvironmentVariable(name);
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

        private static string ReadDictString(Dictionary<string, object> dict, string key, string fallback)
        {
            object val;
            if (!dict.TryGetValue(key, out val) || val == null) return fallback;
            string s = val as string;
            return s != null ? s : Convert.ToString(val, CultureInfo.InvariantCulture);
        }

        private static bool ReadDictBool(Dictionary<string, object> dict, string key, bool fallback)
        {
            object val;
            if (!dict.TryGetValue(key, out val) || val == null) return fallback;
            if (val is bool) return (bool)val;
            bool parsed;
            if (bool.TryParse(Convert.ToString(val, CultureInfo.InvariantCulture), out parsed))
            {
                return parsed;
            }
            return fallback;
        }

        private static int ReadDictInt(Dictionary<string, object> dict, string key, int fallback)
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
    }
}
