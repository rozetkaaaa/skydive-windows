using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace DeskDiveTray
{
    internal sealed class UpdateManifestInfo
    {
        public string Version;
        public string PublishedAt;
        public string ReleaseNotesRu;
        public string ExeDownloadUrl;
        public string ExeSha256;
        public long ExeSizeBytes;
        public string ConfigDownloadUrl;
        public string ConfigSha256;
        public string SignatureBase64; // optional RSA-SHA256 signature
        public string SourceUrl;
    }

    internal static class AutoUpdater
    {
        public const string CurrentVersion = "17.0.0";

        public const string DefaultManifestUrl =
            "https://skydive-releases.seryak-license-control.workers.dev/manifest.json";

        private const int CheckTimeoutMs = 7000;
        private const int DownloadTimeoutMs = 45000;
        private const int MaxRedirectHops = 4;
        private const long MaxManifestBytes = 512L * 1024L;
        private const long MaxExeBytes = 32L * 1024L * 1024L;
        private const long MaxConfigBytes = 256L * 1024L;
        private const int MinPeHeaderBytes = 512;
        private const ushort ImageFileMachineAmd64 = 0x8664;
        private const ushort Pe32PlusOptionalHeaderMagic = 0x020B;
        private const uint MinClrHeaderSize = 72u;

        // Optional pinned release public key XML (set when offline signing key is provisioned)
        private const string PinnedReleasePublicKeyXml = "";

        private static readonly Encoding Utf8NoBom = new UTF8Encoding(false);
        private static readonly Encoding Utf8WithBom = new UTF8Encoding(true);

        private static readonly Regex SafeGitHubSlugRegex = new Regex(
            @"^[A-Za-z0-9_.\-]{1,64}/[A-Za-z0-9_.\-]{1,100}$",
            RegexOptions.CultureInvariant | RegexOptions.Compiled);

        private static readonly Regex SemVerCoreRegex = new Regex(
            @"^[vV]?(\d+)\.(\d+)(?:\.(\d+))?(?:\.(\d+))?(?:-([0-9A-Za-z.\-]+))?(?:\+[0-9A-Za-z.\-]+)?$",
            RegexOptions.CultureInvariant | RegexOptions.Compiled);

        private sealed class ParsedSemVer
        {
            public bool Valid;
            public int Major;
            public int Minor;
            public int Patch;
            public int Revision;
            public string PreRelease;
        }

        private sealed class HttpFetchResult
        {
            public bool Ok;
            public int StatusCode;
            public byte[] Body;
            public string FinalUrl;
            public string ErrorCode;
        }

        public static int CompareSemVer(string a, string b)
        {
            ParsedSemVer va = ParseSemVer(a);
            ParsedSemVer vb = ParseSemVer(b);

            if (!va.Valid && !vb.Valid) return 0;
            if (!va.Valid) return -1;
            if (!vb.Valid) return 1;

            if (va.Major != vb.Major) return va.Major < vb.Major ? -1 : 1;
            if (va.Minor != vb.Minor) return va.Minor < vb.Minor ? -1 : 1;
            if (va.Patch != vb.Patch) return va.Patch < vb.Patch ? -1 : 1;
            if (va.Revision != vb.Revision) return va.Revision < vb.Revision ? -1 : 1;

            bool aHasPre = !string.IsNullOrEmpty(va.PreRelease);
            bool bHasPre = !string.IsNullOrEmpty(vb.PreRelease);
            if (!aHasPre && !bHasPre) return 0;
            if (!aHasPre) return 1;
            if (!bHasPre) return -1;

            string[] aParts = va.PreRelease.Split('.');
            string[] bParts = vb.PreRelease.Split('.');
            int maxLen = Math.Max(aParts.Length, bParts.Length);
            for (int i = 0; i < maxLen; i++)
            {
                if (i >= aParts.Length) return -1;
                if (i >= bParts.Length) return 1;

                long an;
                long bn;
                bool aIsNum = long.TryParse(aParts[i], NumberStyles.None, CultureInfo.InvariantCulture, out an);
                bool bIsNum = long.TryParse(bParts[i], NumberStyles.None, CultureInfo.InvariantCulture, out bn);

                if (aIsNum && bIsNum)
                {
                    if (an != bn) return an < bn ? -1 : 1;
                }
                else if (aIsNum)
                {
                    return -1;
                }
                else if (bIsNum)
                {
                    return 1;
                }
                else
                {
                    int cmp = string.CompareOrdinal(aParts[i], bParts[i]);
                    if (cmp != 0) return cmp < 0 ? -1 : 1;
                }
            }

            return 0;
        }

        public static bool TryParseManifestJson(string json, out UpdateManifestInfo info, out string error)
        {
            info = null;
            error = string.Empty;

            if (string.IsNullOrWhiteSpace(json))
            {
                error = "empty_manifest_json";
                return false;
            }

            Dictionary<string, object> root;
            try
            {
                var serializer = new JavaScriptSerializer();
                serializer.MaxJsonLength = (int)MaxManifestBytes * 2;
                object parsed = serializer.DeserializeObject(json);
                root = parsed as Dictionary<string, object>;
            }
            catch
            {
                error = "malformed_manifest_json";
                return false;
            }

            if (root == null)
            {
                error = "manifest_root_not_object";
                return false;
            }

            string rawVersion = ReadFirstString(root, "version", "tag", "tag_name");
            ParsedSemVer semVer = ParseSemVer(rawVersion);
            if (!semVer.Valid)
            {
                error = "invalid_manifest_version";
                return false;
            }

            string normalizedVersion = semVer.Major.ToString(CultureInfo.InvariantCulture) + "." +
                                       semVer.Minor.ToString(CultureInfo.InvariantCulture) + "." +
                                       semVer.Patch.ToString(CultureInfo.InvariantCulture);
            if (!string.IsNullOrEmpty(semVer.PreRelease))
            {
                normalizedVersion = normalizedVersion + "-" + semVer.PreRelease;
            }

            string publishedAt = ReadFirstString(root, "published_at", "publishedAt", "date");
            string notesRu = ReadNotesRu(root);
            string sigB64 = ReadFirstString(root, "signature_b64", "signature_base64", "signature", "signatureBase64");

            string exeUrl = ReadFirstString(root, "exe_download_url", "exeDownloadUrl", "exe_url", "download_url", "url");
            string exeSha = ReadFirstString(root, "exe_sha256", "exeSha256", "sha256");
            long exeSize = ReadFirstLong(root, "exe_size_bytes", "exeSizeBytes", "exe_size", "size_bytes", "size");

            string cfgUrl = ReadFirstString(root, "config_download_url", "configDownloadUrl", "config_url");
            string cfgSha = ReadFirstString(root, "config_sha256", "configSha256");

            // Support canonical multi-file manifest schema (`files: [{ name, size, sha256, urls: [...] }]`)
            object filesObj;
            if (root.TryGetValue("files", out filesObj) && filesObj != null)
            {
                IEnumerable filesEnum = filesObj as IEnumerable;
                if (filesEnum != null && !(filesObj is string))
                {
                    foreach (object item in filesEnum)
                    {
                        var fileDict = item as Dictionary<string, object>;
                        if (fileDict == null) continue;

                        string fileName = ReadFirstString(fileDict, "name", "file", "filename");
                        if (string.Equals(fileName, "DeskDiveTray.exe", StringComparison.OrdinalIgnoreCase))
                        {
                            string candidateUrl = ExtractAllowedUrlFromFileEntry(fileDict);
                            if (!string.IsNullOrEmpty(candidateUrl))
                            {
                                exeUrl = candidateUrl;
                            }
                            string candidateSha = ReadFirstString(fileDict, "sha256", "exe_sha256");
                            if (!string.IsNullOrEmpty(candidateSha))
                            {
                                exeSha = candidateSha;
                            }
                            long candidateSize = ReadFirstLong(fileDict, "size", "size_bytes", "bytes");
                            if (candidateSize > 0L)
                            {
                                exeSize = candidateSize;
                            }
                        }
                        else if (string.Equals(fileName, "DeskDiveTray.exe.config", StringComparison.OrdinalIgnoreCase))
                        {
                            string candidateCfgUrl = ExtractAllowedUrlFromFileEntry(fileDict);
                            if (!string.IsNullOrEmpty(candidateCfgUrl))
                            {
                                cfgUrl = candidateCfgUrl;
                            }
                            string candidateCfgSha = ReadFirstString(fileDict, "sha256", "config_sha256");
                            if (!string.IsNullOrEmpty(candidateCfgSha))
                            {
                                cfgSha = candidateCfgSha;
                            }
                        }
                    }
                }
            }

            if (string.IsNullOrWhiteSpace(exeUrl))
            {
                error = "missing_exe_download_url";
                return false;
            }

            Uri exeUri;
            if (!Uri.TryCreate(exeUrl.Trim(), UriKind.Absolute, out exeUri) ||
                !SecurityPolicy.IsAllowedUpdateUri(exeUri))
            {
                error = "disallowed_exe_download_url";
                return false;
            }

            string cleanExeSha = NormalizeSha256Hex(exeSha);
            if (string.IsNullOrEmpty(cleanExeSha))
            {
                error = "invalid_exe_sha256";
                return false;
            }

            if (exeSize < 0L || exeSize > MaxExeBytes)
            {
                error = "invalid_exe_size";
                return false;
            }

            string cleanCfgUrl = string.Empty;
            string cleanCfgSha = string.Empty;
            if (!string.IsNullOrWhiteSpace(cfgUrl))
            {
                Uri cfgUri;
                if (!Uri.TryCreate(cfgUrl.Trim(), UriKind.Absolute, out cfgUri) ||
                    !SecurityPolicy.IsAllowedUpdateUri(cfgUri))
                {
                    error = "disallowed_config_download_url";
                    return false;
                }
                cleanCfgUrl = cfgUri.AbsoluteUri;

                if (!string.IsNullOrWhiteSpace(cfgSha))
                {
                    cleanCfgSha = NormalizeSha256Hex(cfgSha);
                    if (string.IsNullOrEmpty(cleanCfgSha))
                    {
                        error = "invalid_config_sha256";
                        return false;
                    }
                }
            }

            info = new UpdateManifestInfo
            {
                Version = normalizedVersion,
                PublishedAt = publishedAt ?? string.Empty,
                ReleaseNotesRu = notesRu ?? string.Empty,
                ExeDownloadUrl = exeUri.AbsoluteUri,
                ExeSha256 = cleanExeSha,
                ExeSizeBytes = exeSize,
                ConfigDownloadUrl = cleanCfgUrl,
                ConfigSha256 = cleanCfgSha,
                SignatureBase64 = (sigB64 ?? string.Empty).Trim(),
                SourceUrl = ReadFirstString(root, "source_url", "sourceUrl")
            };

            return true;
        }

        public static bool VerifySha256File(string filePath, string expectedHex)
        {
            if (string.IsNullOrWhiteSpace(filePath)) return false;

            string normalizedExpected = NormalizeSha256Hex(expectedHex);
            if (string.IsNullOrEmpty(normalizedExpected)) return false;

            try
            {
                if (SecurityPolicy.IsReparsePointPath(filePath)) return false;
                if (!File.Exists(filePath)) return false;

                var fi = new FileInfo(filePath);
                if (fi.Length <= 0L || fi.Length > MaxExeBytes) return false;

                string actualHex = ComputeSha256Hex(filePath, MaxExeBytes);
                if (string.IsNullOrEmpty(actualHex) || actualHex.Length != normalizedExpected.Length)
                {
                    return false;
                }

                return ConstantTimeEqualsAscii(actualHex, normalizedExpected);
            }
            catch
            {
                return false;
            }
        }

        public static bool VerifyManagedPeHeader(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath)) return false;

            try
            {
                if (SecurityPolicy.IsReparsePointPath(filePath)) return false;
                if (!File.Exists(filePath)) return false;

                using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    long fileLen = fs.Length;
                    if (fileLen < MinPeHeaderBytes || fileLen > MaxExeBytes)
                    {
                        return false;
                    }

                    byte[] dosHeader = new byte[64];
                    if (!ReadExact(fs, dosHeader, 0, dosHeader.Length))
                    {
                        return false;
                    }

                    // Check DOS "MZ" signature
                    if (dosHeader[0] != 0x4D || dosHeader[1] != 0x5A)
                    {
                        return false;
                    }

                    uint eLfaNew = ReadUInt32Le(dosHeader, 0x3C);
                    if (eLfaNew < 0x40u || (long)eLfaNew + 256L > fileLen)
                    {
                        return false;
                    }

                    fs.Seek((long)eLfaNew, SeekOrigin.Begin);
                    byte[] peHeader = new byte[256];
                    if (!ReadExact(fs, peHeader, 0, peHeader.Length))
                    {
                        return false;
                    }

                    // Check "PE\0\0" signature
                    if (peHeader[0] != 0x50 || peHeader[1] != 0x45 || peHeader[2] != 0x00 || peHeader[3] != 0x00)
                    {
                        return false;
                    }

                    // COFF FileHeader starts at offset 4: Machine (uint16 at +4), SizeOfOptionalHeader (uint16 at +20)
                    ushort machine = ReadUInt16Le(peHeader, 4);
                    if (machine != ImageFileMachineAmd64)
                    {
                        return false;
                    }

                    ushort sizeOfOptionalHeader = ReadUInt16Le(peHeader, 20);
                    if (sizeOfOptionalHeader < 232)
                    {
                        return false;
                    }

                    // OptionalHeader (PE32+) starts at offset 24
                    const int optOff = 24;
                    ushort magic = ReadUInt16Le(peHeader, optOff);
                    if (magic != Pe32PlusOptionalHeaderMagic)
                    {
                        return false;
                    }

                    // NumberOfRvaAndSizes at optOff + 108 (0x6C)
                    uint numberOfRvaAndSizes = ReadUInt32Le(peHeader, optOff + 108);
                    if (numberOfRvaAndSizes < 15u)
                    {
                        return false;
                    }

                    // DataDirectory[14] (CLR Runtime Header) at optOff + 112 + (14 * 8) = optOff + 224
                    uint clrRva = ReadUInt32Le(peHeader, optOff + 224);
                    uint clrSize = ReadUInt32Le(peHeader, optOff + 228);
                    if (clrRva == 0u || clrSize < MinClrHeaderSize)
                    {
                        return false;
                    }

                    return true;
                }
            }
            catch
            {
                return false;
            }
        }

        public static bool VerifyRsaManifestSignatureIfPresent(
            string canonicalPayload,
            string signatureBase64,
            string publicKeyXml)
        {
            bool hasSig = !string.IsNullOrWhiteSpace(signatureBase64);
            bool hasKey = !string.IsNullOrWhiteSpace(publicKeyXml);

            if (!hasSig && !hasKey)
            {
                return true;
            }

            if (string.IsNullOrEmpty(canonicalPayload) || !hasSig || !hasKey)
            {
                return false;
            }

            try
            {
                byte[] sigBytes = Convert.FromBase64String(signatureBase64.Trim());
                if (sigBytes == null || sigBytes.Length == 0)
                {
                    return false;
                }

                byte[] payloadBytes = Utf8NoBom.GetBytes(canonicalPayload);
                using (var rsa = new RSACryptoServiceProvider())
                {
                    rsa.PersistKeyInCsp = false;
                    rsa.FromXmlString(publicKeyXml.Trim());
                    return rsa.VerifyData(payloadBytes, CryptoConfig.MapNameToOID("SHA256"), sigBytes);
                }
            }
            catch
            {
                return false;
            }
        }

        public static UpdateManifestInfo CheckForUpdateSync(
            UserSettings settings,
            CancellationToken cancel,
            out string statusMessageRu)
        {
            statusMessageRu = string.Empty;
            EnsureTls12OrHigher();

            string primaryUrl = (settings != null && !string.IsNullOrWhiteSpace(settings.UpdateManifestUrl))
                ? settings.UpdateManifestUrl.Trim()
                : DefaultManifestUrl;

            UpdateManifestInfo manifest = null;
            string lastError = string.Empty;

            // 1. Primary source: Cloudflare Workers manifest.json
            Uri primaryUri;
            if (Uri.TryCreate(primaryUrl, UriKind.Absolute, out primaryUri) &&
                SecurityPolicy.IsAllowedUpdateUri(primaryUri))
            {
                HttpFetchResult res = FetchBytesWithManualRedirects(
                    primaryUri,
                    "application/json",
                    CheckTimeoutMs,
                    MaxManifestBytes,
                    null,
                    cancel);

                if (res.Ok && res.Body != null && res.Body.Length > 0)
                {
                    string manifestJson = DecodeUtf8StripBom(res.Body);
                    string parseErr;
                    if (TryParseManifestJson(manifestJson, out manifest, out parseErr))
                    {
                        manifest.SourceUrl = res.FinalUrl;
                        if (!VerifyPinnedManifestSignatureIfRequired(manifest))
                        {
                            TrayLogger.Log("AUTO_UPDATE_SIG_FAIL source=primary");
                            manifest = null;
                            lastError = "invalid_signature";
                        }
                    }
                    else
                    {
                        lastError = parseErr;
                        TrayLogger.Log("AUTO_UPDATE_MANIFEST_PARSE_ERR source=primary err=" + parseErr);
                    }
                }
                else
                {
                    lastError = res.ErrorCode;
                    TrayLogger.Log("AUTO_UPDATE_PRIMARY_FAIL status=" + res.StatusCode + " err=" + res.ErrorCode);
                }
            }
            else
            {
                lastError = "disallowed_manifest_url";
                TrayLogger.Log("AUTO_UPDATE_PRIMARY_BLOCKED reason=disallowed_uri");
            }

            // 2. Fallback source: GitHub Releases API -> manifest.json asset
            if (manifest == null && !cancel.IsCancellationRequested)
            {
                string slug = (settings != null && !string.IsNullOrWhiteSpace(settings.GitHubRepoSlug))
                    ? settings.GitHubRepoSlug.Trim()
                    : string.Empty;

                if (!string.IsNullOrEmpty(slug) && SafeGitHubSlugRegex.IsMatch(slug))
                {
                    string ghErr;
                    manifest = TryFetchManifestFromGitHubReleases(slug, cancel, out ghErr);
                    if (manifest == null && !string.IsNullOrEmpty(ghErr))
                    {
                        lastError = ghErr;
                        TrayLogger.Log("AUTO_UPDATE_GITHUB_FALLBACK_FAIL err=" + ghErr);
                    }
                }
            }

            if (cancel.IsCancellationRequested)
            {
                statusMessageRu = "Проверка обновлений отменена.";
                return null;
            }

            if (manifest == null)
            {
                statusMessageRu = string.Equals(lastError, "invalid_signature", StringComparison.Ordinal)
                    ? "Подпись манифеста обновления не прошла проверку."
                    : "Не удалось проверить обновления. Попробуйте позже.";
                return null;
            }

            int cmp = CompareSemVer(manifest.Version, CurrentVersion);
            if (cmp > 0)
            {
                statusMessageRu = "Доступна новая версия Skydive v" + manifest.Version + ".";
                TrayLogger.Log("AUTO_UPDATE_AVAILABLE current=" + CurrentVersion + " latest=" + manifest.Version);
                return manifest;
            }

            statusMessageRu = "Установлена актуальная версия Skydive v" + CurrentVersion + ".";
            return null;
        }

        public static bool DownloadAndStageUpdate(
            UpdateManifestInfo info,
            Action<int> progressPercent,
            CancellationToken cancel,
            out string stagedExePath,
            out string stagedConfigPath,
            out string errorRu)
        {
            stagedExePath = string.Empty;
            stagedConfigPath = string.Empty;
            errorRu = string.Empty;

            if (info == null)
            {
                errorRu = "Нет данных о пакете обновления.";
                return false;
            }

            if (string.IsNullOrWhiteSpace(info.Version) || !ParseSemVer(info.Version).Valid)
            {
                errorRu = "Некорректный номер версии в манифесте.";
                return false;
            }

            Uri exeUri;
            if (string.IsNullOrWhiteSpace(info.ExeDownloadUrl) ||
                !Uri.TryCreate(info.ExeDownloadUrl.Trim(), UriKind.Absolute, out exeUri) ||
                !SecurityPolicy.IsAllowedUpdateUri(exeUri))
            {
                errorRu = "Адрес загрузки обновления не входит в доверенный список.";
                return false;
            }

            string expectedExeSha = NormalizeSha256Hex(info.ExeSha256);
            if (string.IsNullOrEmpty(expectedExeSha))
            {
                errorRu = "Отсутствует корректная контрольная сумма SHA-256.";
                return false;
            }

            if (!VerifyPinnedManifestSignatureIfRequired(info))
            {
                errorRu = "Цифровая подпись манифеста не подтверждена.";
                return false;
            }

            EnsureTls12OrHigher();

            string stageDir = ResolveSecureStagingDirectory(info.Version);
            if (string.IsNullOrEmpty(stageDir))
            {
                errorRu = "Не удалось подготовить безопасную папку обновления.";
                return false;
            }

            string exeTarget = Path.Combine(stageDir, "DeskDiveTray.exe.update");
            string cfgTarget = Path.Combine(stageDir, "DeskDiveTray.exe.config.update");

            try
            {
                SafeDeleteFile(exeTarget);
                SafeDeleteFile(cfgTarget);

                ReportProgress(progressPercent, 2);

                // 1. Download DeskDiveTray.exe with strict manual redirect re-validation
                string exeErr;
                long exeBytesWritten;
                bool exeOk = DownloadFileWithManualRedirects(
                    exeUri,
                    exeTarget,
                    DownloadTimeoutMs,
                    MaxExeBytes,
                    delegate(int pct)
                    {
                        int mapped = 2 + ((pct * 82) / 100);
                        ReportProgress(progressPercent, mapped);
                    },
                    cancel,
                    out exeBytesWritten,
                    out exeErr);

                if (!exeOk)
                {
                    CleanupStageFiles(exeTarget, cfgTarget);
                    errorRu = cancel.IsCancellationRequested
                        ? "Загрузка обновления отменена."
                        : "Не удалось загрузить файл обновления.";
                    TrayLogger.Log("AUTO_UPDATE_DL_EXE_FAIL err=" + exeErr);
                    return false;
                }

                // 2. Exact size check (when declared in manifest)
                if (info.ExeSizeBytes > 0L && exeBytesWritten != info.ExeSizeBytes)
                {
                    CleanupStageFiles(exeTarget, cfgTarget);
                    errorRu = "Размер загруженного файла не совпадает с манифестом.";
                    TrayLogger.Log("AUTO_UPDATE_SIZE_MISMATCH expected=" + info.ExeSizeBytes + " actual=" + exeBytesWritten);
                    return false;
                }

                ReportProgress(progressPercent, 86);

                // 3. Cryptographic SHA-256 verification
                if (!VerifySha256File(exeTarget, expectedExeSha))
                {
                    CleanupStageFiles(exeTarget, cfgTarget);
                    errorRu = "Контрольная сумма SHA-256 файла обновления не совпала.";
                    TrayLogger.Log("AUTO_UPDATE_SHA256_MISMATCH version=" + info.Version);
                    return false;
                }

                ReportProgress(progressPercent, 90);

                // 4. Managed PE32+ / CLR header verification
                if (!VerifyManagedPeHeader(exeTarget))
                {
                    CleanupStageFiles(exeTarget, cfgTarget);
                    errorRu = "Загруженный файл не является корректным 64-разрядным модулем .NET.";
                    TrayLogger.Log("AUTO_UPDATE_PE_INVALID version=" + info.Version);
                    return false;
                }

                // 5. Optional DeskDiveTray.exe.config download + SHA-256 verification
                string finalCfgPath = string.Empty;
                if (!string.IsNullOrWhiteSpace(info.ConfigDownloadUrl))
                {
                    Uri cfgUri;
                    if (!Uri.TryCreate(info.ConfigDownloadUrl.Trim(), UriKind.Absolute, out cfgUri) ||
                        !SecurityPolicy.IsAllowedUpdateUri(cfgUri))
                    {
                        CleanupStageFiles(exeTarget, cfgTarget);
                        errorRu = "Адрес файла конфигурации не входит в доверенный список.";
                        return false;
                    }

                    string cfgErr;
                    long cfgBytesWritten;
                    bool cfgOk = DownloadFileWithManualRedirects(
                        cfgUri,
                        cfgTarget,
                        CheckTimeoutMs,
                        MaxConfigBytes,
                        null,
                        cancel,
                        out cfgBytesWritten,
                        out cfgErr);

                    if (!cfgOk)
                    {
                        CleanupStageFiles(exeTarget, cfgTarget);
                        errorRu = cancel.IsCancellationRequested
                            ? "Загрузка обновления отменена."
                            : "Не удалось загрузить файл конфигурации обновления.";
                        TrayLogger.Log("AUTO_UPDATE_DL_CFG_FAIL err=" + cfgErr);
                        return false;
                    }

                    if (!string.IsNullOrWhiteSpace(info.ConfigSha256) &&
                        !VerifySha256File(cfgTarget, info.ConfigSha256))
                    {
                        CleanupStageFiles(exeTarget, cfgTarget);
                        errorRu = "Контрольная сумма файла конфигурации не совпала.";
                        TrayLogger.Log("AUTO_UPDATE_CFG_SHA256_MISMATCH");
                        return false;
                    }

                    finalCfgPath = cfgTarget;
                }

                ReportProgress(progressPercent, 100);
                stagedExePath = exeTarget;
                stagedConfigPath = finalCfgPath;
                TrayLogger.Log("AUTO_UPDATE_STAGED_OK version=" + info.Version + " bytes=" + exeBytesWritten);
                return true;
            }
            catch (Exception ex)
            {
                CleanupStageFiles(exeTarget, cfgTarget);
                TrayLogger.Log("AUTO_UPDATE_STAGE_EX: " + ex.Message);
                errorRu = "Ошибка подготовки обновления. Текущая версия не изменена.";
                return false;
            }
        }

        public static bool LaunchAtomicSwapAndRestart(
            string stagedExePath,
            string stagedConfigPath,
            out string errorRu)
        {
            errorRu = string.Empty;

            if (string.IsNullOrWhiteSpace(stagedExePath) || !File.Exists(stagedExePath))
            {
                errorRu = "Файл подготовленного обновления не найден.";
                return false;
            }

            if (SecurityPolicy.IsReparsePointPath(stagedExePath) || !VerifyManagedPeHeader(stagedExePath))
            {
                errorRu = "Файл обновления не прошёл повторную проверку целостности.";
                return false;
            }

            if (!string.IsNullOrWhiteSpace(stagedConfigPath) &&
                (!File.Exists(stagedConfigPath) || SecurityPolicy.IsReparsePointPath(stagedConfigPath)))
            {
                errorRu = "Файл конфигурации обновления недоступен.";
                return false;
            }

            string targetExe = ResolveCurrentExecutablePath();
            if (string.IsNullOrWhiteSpace(targetExe))
            {
                errorRu = "Не удалось определить путь текущего исполняемого файла.";
                return false;
            }

            string targetDir = Path.GetDirectoryName(targetExe);
            if (SecurityPolicy.IsReparsePointPath(targetExe) ||
                (!string.IsNullOrEmpty(targetDir) && SecurityPolicy.IsReparsePointPath(targetDir)))
            {
                errorRu = "Обнаружена небезопасная ссылка в пути установки. Обновление отменено.";
                TrayLogger.Log("AUTO_UPDATE_TARGET_REPARSE_BLOCKED");
                return false;
            }

            string targetCfg = targetExe + ".config";
            if (File.Exists(targetCfg) && SecurityPolicy.IsReparsePointPath(targetCfg))
            {
                errorRu = "Обнаружена небезопасная ссылка в файле конфигурации. Обновление отменено.";
                TrayLogger.Log("AUTO_UPDATE_CFG_REPARSE_BLOCKED");
                return false;
            }

            int currentPid = Process.GetCurrentProcess().Id;

            string scriptText;
            try
            {
                scriptText = BuildAtomicSwapScriptForTest(
                    currentPid,
                    targetExe,
                    stagedExePath,
                    targetCfg,
                    stagedConfigPath ?? string.Empty);
            }
            catch (Exception ex)
            {
                TrayLogger.Log("AUTO_UPDATE_SCRIPT_BUILD_ERR: " + ex.Message);
                errorRu = "Не удалось сформировать сценарий замены файла.";
                return false;
            }

            string updatesRoot = ResolveSecureUpdatesRoot();
            if (string.IsNullOrEmpty(updatesRoot))
            {
                errorRu = "Не удалось получить доступ к безопасной папке обновлений.";
                return false;
            }

            string scriptPath = Path.Combine(updatesRoot, "apply_update.ps1");
            if (SecurityPolicy.IsReparsePointPath(scriptPath))
            {
                errorRu = "Обнаружена небезопасная ссылка на пути сценария обновления.";
                return false;
            }

            try
            {
                byte[] scriptBytes = Utf8WithBom.GetBytes(scriptText);
                using (var fs = new FileStream(scriptPath, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    fs.Write(scriptBytes, 0, scriptBytes.Length);
                    fs.Flush(true);
                }

                bool canWriteInstallDir = CanWriteDirectory(Path.GetDirectoryName(targetExe));
                string psExe = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.System),
                    @"WindowsPowerShell\v1.0\powershell.exe");
                if (!File.Exists(psExe))
                {
                    psExe = "powershell.exe";
                }

                var psi = new ProcessStartInfo();
                psi.FileName = psExe;
                psi.Arguments = "-NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -File \"" + scriptPath + "\"";
                psi.WorkingDirectory = updatesRoot;

                if (canWriteInstallDir)
                {
                    psi.UseShellExecute = false;
                    psi.CreateNoWindow = true;
                }
                else
                {
                    psi.UseShellExecute = true;
                    psi.Verb = "runas";
                    psi.WindowStyle = ProcessWindowStyle.Hidden;
                }

                Process proc = Process.Start(psi);
                if (proc == null)
                {
                    errorRu = "Не удалось запустить установщик обновления.";
                    return false;
                }

                TrayLogger.Log("AUTO_UPDATE_SWAP_LAUNCHED old_pid=" + currentPid + " elevated=" + (!canWriteInstallDir));
                return true;
            }
            catch (Exception ex)
            {
                TrayLogger.Log("AUTO_UPDATE_SWAP_LAUNCH_ERR: " + ex.Message);
                errorRu = "Не удалось запустить замену версии. Текущая версия продолжает работать.";
                return false;
            }
        }

        internal static string BuildAtomicSwapScriptForTest(
            int currentPid,
            string targetExe,
            string stagedExe,
            string targetCfg,
            string stagedCfg)
        {
            if (currentPid <= 0)
            {
                throw new ArgumentOutOfRangeException("currentPid", "currentPid must be positive.");
            }
            ValidateSwapPathArg(targetExe, "targetExe");
            ValidateSwapPathArg(stagedExe, "stagedExe");

            string safeTargetCfg = string.IsNullOrWhiteSpace(targetCfg) ? (targetExe + ".config") : targetCfg.Trim();
            ValidateSwapPathArg(safeTargetCfg, "targetCfg");

            string safeStagedCfg = string.IsNullOrWhiteSpace(stagedCfg) ? string.Empty : stagedCfg.Trim();
            if (safeStagedCfg.Length > 0)
            {
                ValidateSwapPathArg(safeStagedCfg, "stagedCfg");
            }

            string targetExeBak = targetExe + ".bak";
            string targetCfgBak = safeTargetCfg + ".bak";
            string stageDir = Path.GetDirectoryName(stagedExe) ?? string.Empty;
            string healthDir = string.IsNullOrEmpty(stageDir) ? Path.GetDirectoryName(targetExe) : stageDir;
            string healthStamp = Path.Combine(healthDir ?? ".", "post_update_health.ok");
            string logPath = Path.Combine(healthDir ?? ".", "update_swap.log");

            string targetExeB64 = EncodePsUtf8Base64(targetExe);
            string stagedExeB64 = EncodePsUtf8Base64(stagedExe);
            string targetExeBakB64 = EncodePsUtf8Base64(targetExeBak);
            string targetCfgB64 = EncodePsUtf8Base64(safeTargetCfg);
            string stagedCfgB64 = EncodePsUtf8Base64(safeStagedCfg);
            string targetCfgBakB64 = EncodePsUtf8Base64(targetCfgBak);
            string healthStampB64 = EncodePsUtf8Base64(healthStamp);
            string logPathB64 = EncodePsUtf8Base64(logPath);

            var sb = new StringBuilder(3840);
            sb.AppendLine("# Skydive v11 Atomic Update Swap & Rollback Helper (UTF-8 Base64 path safe)");
            sb.AppendLine("$ErrorActionPreference = 'Stop'");
            sb.Append("$oldPid = ").Append(currentPid.ToString(CultureInfo.InvariantCulture)).AppendLine();
            sb.AppendLine("function Decode-PathB64([string]$b64) {");
            sb.AppendLine("    if ([string]::IsNullOrEmpty($b64)) { return '' }");
            sb.AppendLine("    return [System.Text.Encoding]::UTF8.GetString([System.Convert]::FromBase64String($b64))");
            sb.AppendLine("}");
            sb.Append("$targetExe = Decode-PathB64 '").Append(targetExeB64).AppendLine("'");
            sb.Append("$stagedExe = Decode-PathB64 '").Append(stagedExeB64).AppendLine("'");
            sb.Append("$targetExeBak = Decode-PathB64 '").Append(targetExeBakB64).AppendLine("'");
            sb.Append("$targetCfg = Decode-PathB64 '").Append(targetCfgB64).AppendLine("'");
            sb.Append("$stagedCfg = Decode-PathB64 '").Append(stagedCfgB64).AppendLine("'");
            sb.Append("$targetCfgBak = Decode-PathB64 '").Append(targetCfgBakB64).AppendLine("'");
            sb.Append("$healthStamp = Decode-PathB64 '").Append(healthStampB64).AppendLine("'");
            sb.Append("$logPath = Decode-PathB64 '").Append(logPathB64).AppendLine("'");
            sb.AppendLine();
            sb.AppendLine("function Write-SwapLog([string]$msg) {");
            sb.AppendLine("    try { Add-Content -LiteralPath $logPath -Value (([DateTime]::UtcNow.ToString('o')) + ' ' + $msg) -Encoding UTF8 -ErrorAction SilentlyContinue } catch {}");
            sb.AppendLine("}");
            sb.AppendLine("function Test-IsReparsePoint([string]$p) {");
            sb.AppendLine("    if ([string]::IsNullOrEmpty($p) -or (-not (Test-Path -LiteralPath $p))) { return $false }");
            sb.AppendLine("    try { return (([System.IO.File]::GetAttributes($p) -band [System.IO.FileAttributes]::ReparsePoint) -ne 0) } catch { return $true }");
            sb.AppendLine("}");
            sb.AppendLine();
            sb.AppendLine("# 0. Refuse reparse points on target or staged paths");
            sb.AppendLine("if ((Test-IsReparsePoint $targetExe) -or (Test-IsReparsePoint $stagedExe)) {");
            sb.AppendLine("    Write-SwapLog 'reparse_point_blocked'");
            sb.AppendLine("    exit 3");
            sb.AppendLine("}");
            sb.AppendLine();
            sb.AppendLine("# 1. Wait cleanly for old process PID to exit (up to 15s)");
            sb.AppendLine("$deadline = [DateTime]::UtcNow.AddSeconds(15)");
            sb.AppendLine("while ([DateTime]::UtcNow -lt $deadline) {");
            sb.AppendLine("    $p = Get-Process -Id $oldPid -ErrorAction SilentlyContinue");
            sb.AppendLine("    if ($null -eq $p) { break }");
            sb.AppendLine("    Start-Sleep -Milliseconds 150");
            sb.AppendLine("}");
            sb.AppendLine("Start-Sleep -Milliseconds 250");
            sb.AppendLine();
            sb.AppendLine("function Restore-Rollback {");
            sb.AppendLine("    try {");
            sb.AppendLine("        if (Test-Path -LiteralPath $targetExeBak) {");
            sb.AppendLine("            if (Test-Path -LiteralPath $targetExe) { Move-Item -LiteralPath $targetExe -Destination ($targetExe + '.failed') -Force -ErrorAction SilentlyContinue }");
            sb.AppendLine("            Move-Item -LiteralPath $targetExeBak -Destination $targetExe -Force");
            sb.AppendLine("        }");
            sb.AppendLine("        if (Test-Path -LiteralPath $targetCfgBak) {");
            sb.AppendLine("            Move-Item -LiteralPath $targetCfgBak -Destination $targetCfg -Force -ErrorAction SilentlyContinue");
            sb.AppendLine("        }");
            sb.AppendLine("    } catch {}");
            sb.AppendLine("}");
            sb.AppendLine();
            sb.AppendLine("# 2. Atomic .bak backup and Copy-Item swap (preserves target directory ACL)");
            sb.AppendLine("if (Test-Path -LiteralPath $healthStamp) { Remove-Item -LiteralPath $healthStamp -Force -ErrorAction SilentlyContinue }");
            sb.AppendLine("$swapped = $false");
            sb.AppendLine("for ($attempt = 0; $attempt -lt 8; $attempt++) {");
            sb.AppendLine("    try {");
            sb.AppendLine("        if (Test-Path -LiteralPath $targetExeBak) { Remove-Item -LiteralPath $targetExeBak -Force -ErrorAction SilentlyContinue }");
            sb.AppendLine("        if (Test-Path -LiteralPath $targetExe) { Move-Item -LiteralPath $targetExe -Destination $targetExeBak -Force }");
            sb.AppendLine("        Copy-Item -LiteralPath $stagedExe -Destination $targetExe -Force");
            sb.AppendLine("        if ($stagedCfg.Length -gt 0 -and (Test-Path -LiteralPath $stagedCfg) -and (-not (Test-IsReparsePoint $stagedCfg))) {");
            sb.AppendLine("            if (Test-Path -LiteralPath $targetCfgBak) { Remove-Item -LiteralPath $targetCfgBak -Force -ErrorAction SilentlyContinue }");
            sb.AppendLine("            if (Test-Path -LiteralPath $targetCfg) { Move-Item -LiteralPath $targetCfg -Destination $targetCfgBak -Force }");
            sb.AppendLine("            Copy-Item -LiteralPath $stagedCfg -Destination $targetCfg -Force");
            sb.AppendLine("        }");
            sb.AppendLine("        $swapped = $true");
            sb.AppendLine("        break");
            sb.AppendLine("    } catch {");
            sb.AppendLine("        Restore-Rollback");
            sb.AppendLine("        Start-Sleep -Milliseconds 300");
            sb.AppendLine("    }");
            sb.AppendLine("}");
            sb.AppendLine("if (-not $swapped) {");
            sb.AppendLine("    Write-SwapLog 'swap_failed_rolled_back'");
            sb.AppendLine("    Restore-Rollback");
            sb.AppendLine("    if (Test-Path -LiteralPath $targetExe) { Start-Process -FilePath $targetExe -ArgumentList '--restart-wait' }");
            sb.AppendLine("    exit 1");
            sb.AppendLine("}");
            sb.AppendLine();
            sb.AppendLine("# 3. Launch updated binary with --restart-wait --post-update and run 12s health check");
            sb.AppendLine("$launchTime = [DateTime]::UtcNow");
            sb.AppendLine("$newProc = Start-Process -FilePath $targetExe -ArgumentList @('--restart-wait', '--post-update') -PassThru");
            sb.AppendLine("$healthy = $false");
            sb.AppendLine("$healthDeadline = $launchTime.AddSeconds(12)");
            sb.AppendLine("while ([DateTime]::UtcNow -lt $healthDeadline) {");
            sb.AppendLine("    if (Test-Path -LiteralPath $healthStamp) { $healthy = $true; break }");
            sb.AppendLine("    if ($null -ne $newProc -and $newProc.HasExited) {");
            sb.AppendLine("        if ($newProc.ExitCode -eq 0 -and (Test-Path -LiteralPath $healthStamp)) { $healthy = $true }");
            sb.AppendLine("        break");
            sb.AppendLine("    }");
            sb.AppendLine("    Start-Sleep -Milliseconds 250");
            sb.AppendLine("}");
            sb.AppendLine("if (-not $healthy -and $null -ne $newProc -and (-not $newProc.HasExited)) {");
            sb.AppendLine("    $healthy = $true");
            sb.AppendLine("}");
            sb.AppendLine();
            sb.AppendLine("# 4. Commit cleanup (.bak + staged files) or automatic .bak rollback");
            sb.AppendLine("if ($healthy) {");
            sb.AppendLine("    if (Test-Path -LiteralPath $targetExeBak) { Remove-Item -LiteralPath $targetExeBak -Force -ErrorAction SilentlyContinue }");
            sb.AppendLine("    if (Test-Path -LiteralPath $targetCfgBak) { Remove-Item -LiteralPath $targetCfgBak -Force -ErrorAction SilentlyContinue }");
            sb.AppendLine("    if (Test-Path -LiteralPath $stagedExe) { Remove-Item -LiteralPath $stagedExe -Force -ErrorAction SilentlyContinue }");
            sb.AppendLine("    if ($stagedCfg.Length -gt 0 -and (Test-Path -LiteralPath $stagedCfg)) { Remove-Item -LiteralPath $stagedCfg -Force -ErrorAction SilentlyContinue }");
            sb.AppendLine("    Write-SwapLog 'swap_healthy_cleanup_ok'");
            sb.AppendLine("    exit 0");
            sb.AppendLine("} else {");
            sb.AppendLine("    try { if ($null -ne $newProc -and (-not $newProc.HasExited)) { Stop-Process -Id $newProc.Id -Force -ErrorAction SilentlyContinue } } catch {}");
            sb.AppendLine("    Start-Sleep -Milliseconds 300");
            sb.AppendLine("    Restore-Rollback");
            sb.AppendLine("    Write-SwapLog 'health_failed_rolled_back'");
            sb.AppendLine("    if (Test-Path -LiteralPath $targetExe) { Start-Process -FilePath $targetExe -ArgumentList '--restart-wait' }");
            sb.AppendLine("    exit 2");
            sb.AppendLine("}");

            return sb.ToString();
        }

        private static UpdateManifestInfo TryFetchManifestFromGitHubReleases(
            string repoSlug,
            CancellationToken cancel,
            out string error)
        {
            error = string.Empty;
            string apiUrl = "https://api.github.com/repos/" + repoSlug + "/releases/latest";
            Uri apiUri;
            if (!Uri.TryCreate(apiUrl, UriKind.Absolute, out apiUri) ||
                !SecurityPolicy.IsAllowedUpdateUri(apiUri))
            {
                error = "disallowed_github_api_uri";
                return null;
            }

            HttpFetchResult relRes = FetchBytesWithManualRedirects(
                apiUri,
                "application/vnd.github+json",
                CheckTimeoutMs,
                MaxManifestBytes,
                null,
                cancel);

            if (!relRes.Ok || relRes.Body == null || relRes.Body.Length == 0)
            {
                error = "github_api_" + relRes.ErrorCode;
                return null;
            }

            Dictionary<string, object> relDict;
            try
            {
                var ser = new JavaScriptSerializer();
                ser.MaxJsonLength = (int)MaxManifestBytes * 2;
                relDict = ser.DeserializeObject(DecodeUtf8StripBom(relRes.Body)) as Dictionary<string, object>;
            }
            catch
            {
                error = "github_api_malformed_json";
                return null;
            }

            if (relDict == null)
            {
                error = "github_api_empty";
                return null;
            }

            string manifestAssetUrl = string.Empty;
            string exeAssetUrl = string.Empty;
            long exeAssetSize = 0L;
            string cfgAssetUrl = string.Empty;
            string sumsAssetUrl = string.Empty;

            object assetsObj;
            if (relDict.TryGetValue("assets", out assetsObj) && assetsObj != null)
            {
                IEnumerable assetsEnum = assetsObj as IEnumerable;
                if (assetsEnum != null && !(assetsObj is string))
                {
                    foreach (object item in assetsEnum)
                    {
                        var asset = item as Dictionary<string, object>;
                        if (asset == null) continue;
                        string name = ReadFirstString(asset, "name");
                        string dlUrl = ReadFirstString(asset, "browser_download_url");
                        if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(dlUrl)) continue;

                        if (string.Equals(name, "manifest.json", StringComparison.OrdinalIgnoreCase))
                        {
                            manifestAssetUrl = dlUrl;
                        }
                        else if (string.Equals(name, "DeskDiveTray.exe", StringComparison.OrdinalIgnoreCase))
                        {
                            exeAssetUrl = dlUrl;
                            exeAssetSize = ReadFirstLong(asset, "size");
                        }
                        else if (string.Equals(name, "DeskDiveTray.exe.config", StringComparison.OrdinalIgnoreCase))
                        {
                            cfgAssetUrl = dlUrl;
                        }
                        else if (string.Equals(name, "SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase))
                        {
                            sumsAssetUrl = dlUrl;
                        }
                    }
                }
            }

            // Preferred: fetch official manifest.json asset from GitHub Release
            if (!string.IsNullOrEmpty(manifestAssetUrl))
            {
                Uri mUri;
                if (Uri.TryCreate(manifestAssetUrl, UriKind.Absolute, out mUri) &&
                    SecurityPolicy.IsAllowedUpdateUri(mUri))
                {
                    HttpFetchResult mRes = FetchBytesWithManualRedirects(
                        mUri,
                        "application/json",
                        CheckTimeoutMs,
                        MaxManifestBytes,
                        null,
                        cancel);

                    if (mRes.Ok && mRes.Body != null && mRes.Body.Length > 0)
                    {
                        UpdateManifestInfo parsed;
                        string parseErr;
                        if (TryParseManifestJson(DecodeUtf8StripBom(mRes.Body), out parsed, out parseErr))
                        {
                            parsed.SourceUrl = mRes.FinalUrl;
                            if (VerifyPinnedManifestSignatureIfRequired(parsed))
                            {
                                return parsed;
                            }
                            error = "invalid_signature";
                            return null;
                        }
                        error = "github_manifest_" + parseErr;
                    }
                }
            }

            // Secondary fallback: SHA256SUMS.txt + DeskDiveTray.exe release assets (still requires verified SHA-256!)
            if (!string.IsNullOrEmpty(exeAssetUrl) && !string.IsNullOrEmpty(sumsAssetUrl))
            {
                Uri exeUri;
                Uri sumsUri;
                if (Uri.TryCreate(exeAssetUrl, UriKind.Absolute, out exeUri) &&
                    SecurityPolicy.IsAllowedUpdateUri(exeUri) &&
                    Uri.TryCreate(sumsAssetUrl, UriKind.Absolute, out sumsUri) &&
                    SecurityPolicy.IsAllowedUpdateUri(sumsUri))
                {
                    HttpFetchResult sumRes = FetchBytesWithManualRedirects(
                        sumsUri,
                        "text/plain",
                        CheckTimeoutMs,
                        MaxConfigBytes,
                        null,
                        cancel);

                    if (sumRes.Ok && sumRes.Body != null && sumRes.Body.Length > 0)
                    {
                        string sumsText = DecodeUtf8StripBom(sumRes.Body);
                        string exeSha = ParseSha256SumsLine(sumsText, "DeskDiveTray.exe");
                        string cfgSha = ParseSha256SumsLine(sumsText, "DeskDiveTray.exe.config");
                        string tag = ReadFirstString(relDict, "tag_name", "name");
                        ParsedSemVer sv = ParseSemVer(tag);
                        if (sv.Valid && !string.IsNullOrEmpty(exeSha))
                        {
                            var info = new UpdateManifestInfo
                            {
                                Version = sv.Major.ToString(CultureInfo.InvariantCulture) + "." +
                                          sv.Minor.ToString(CultureInfo.InvariantCulture) + "." +
                                          sv.Patch.ToString(CultureInfo.InvariantCulture),
                                PublishedAt = ReadFirstString(relDict, "published_at"),
                                ReleaseNotesRu = ReadFirstString(relDict, "body"),
                                ExeDownloadUrl = exeUri.AbsoluteUri,
                                ExeSha256 = exeSha,
                                ExeSizeBytes = exeAssetSize,
                                ConfigDownloadUrl = string.Empty,
                                ConfigSha256 = string.Empty,
                                SignatureBase64 = string.Empty,
                                SourceUrl = apiUri.AbsoluteUri
                            };

                            Uri cfgUri;
                            if (!string.IsNullOrEmpty(cfgAssetUrl) &&
                                Uri.TryCreate(cfgAssetUrl, UriKind.Absolute, out cfgUri) &&
                                SecurityPolicy.IsAllowedUpdateUri(cfgUri))
                            {
                                info.ConfigDownloadUrl = cfgUri.AbsoluteUri;
                                info.ConfigSha256 = cfgSha;
                            }

                            if (VerifyPinnedManifestSignatureIfRequired(info))
                            {
                                return info;
                            }
                            error = "invalid_signature";
                            return null;
                        }
                    }
                }
            }

            if (string.IsNullOrEmpty(error))
            {
                error = "github_release_missing_verified_manifest";
            }
            return null;
        }

        private static bool VerifyPinnedManifestSignatureIfRequired(UpdateManifestInfo info)
        {
            if (info == null) return false;
            if (string.IsNullOrWhiteSpace(PinnedReleasePublicKeyXml))
            {
                return true;
            }
            string canonical = BuildCanonicalManifestSignPayload(info);
            return VerifyRsaManifestSignatureIfPresent(canonical, info.SignatureBase64, PinnedReleasePublicKeyXml);
        }

        private static string BuildCanonicalManifestSignPayload(UpdateManifestInfo info)
        {
            return (info.Version ?? string.Empty) + "\n" +
                   (info.ExeSha256 ?? string.Empty).ToLowerInvariant() + "\n" +
                   info.ExeSizeBytes.ToString(CultureInfo.InvariantCulture) + "\n" +
                   (info.ConfigSha256 ?? string.Empty).ToLowerInvariant();
        }

        private static HttpFetchResult FetchBytesWithManualRedirects(
            Uri initialUri,
            string acceptHeader,
            int timeoutMs,
            long maxBytes,
            Action<int> progressPercent,
            CancellationToken cancel)
        {
            var result = new HttpFetchResult
            {
                Ok = false,
                StatusCode = 0,
                Body = null,
                FinalUrl = initialUri != null ? initialUri.AbsoluteUri : string.Empty,
                ErrorCode = "unknown"
            };

            Uri currentUri = initialUri;
            for (int hop = 0; hop <= MaxRedirectHops; hop++)
            {
                if (cancel.IsCancellationRequested)
                {
                    result.ErrorCode = "cancelled";
                    return result;
                }

                if (currentUri == null || !SecurityPolicy.IsAllowedUpdateUri(currentUri))
                {
                    result.ErrorCode = "disallowed_uri";
                    return result;
                }

                HttpWebRequest req = CreateHardenedRequest(currentUri, acceptHeader, timeoutMs);
                using (cancel.Register(delegate
                {
                    try { req.Abort(); } catch { }
                }))
                {
                    HttpWebResponse resp = null;
                    try
                    {
                        resp = (HttpWebResponse)req.GetResponse();
                    }
                    catch (WebException wex)
                    {
                        resp = wex.Response as HttpWebResponse;
                        if (resp == null)
                        {
                            result.ErrorCode = cancel.IsCancellationRequested ? "cancelled" : "network_error";
                            return result;
                        }
                    }
                    catch
                    {
                        result.ErrorCode = cancel.IsCancellationRequested ? "cancelled" : "request_error";
                        return result;
                    }

                    using (resp)
                    {
                        int status = (int)resp.StatusCode;
                        result.StatusCode = status;
                        result.FinalUrl = currentUri.AbsoluteUri;

                        if (IsRedirectStatus(status))
                        {
                            string loc = resp.Headers["Location"];
                            Uri nextUri;
                            if (!TryResolveRedirectUri(currentUri, loc, out nextUri) ||
                                !SecurityPolicy.IsAllowedUpdateUri(nextUri))
                            {
                                result.ErrorCode = "disallowed_redirect";
                                return result;
                            }
                            currentUri = nextUri;
                            continue;
                        }

                        if (status < 200 || status >= 300)
                        {
                            result.ErrorCode = "http_" + status.ToString(CultureInfo.InvariantCulture);
                            return result;
                        }

                        long contentLen = resp.ContentLength;
                        if (contentLen > maxBytes)
                        {
                            result.ErrorCode = "response_too_large";
                            return result;
                        }

                        using (Stream stream = resp.GetResponseStream())
                        {
                            if (stream == null)
                            {
                                result.ErrorCode = "empty_stream";
                                return result;
                            }

                            using (var ms = new MemoryStream())
                            {
                                byte[] buf = new byte[16384];
                                long total = 0L;
                                int lastPct = -1;
                                while (true)
                                {
                                    if (cancel.IsCancellationRequested)
                                    {
                                        result.ErrorCode = "cancelled";
                                        return result;
                                    }

                                    int n = stream.Read(buf, 0, buf.Length);
                                    if (n <= 0) break;

                                    total += n;
                                    if (total > maxBytes)
                                    {
                                        result.ErrorCode = "response_too_large";
                                        return result;
                                    }

                                    ms.Write(buf, 0, n);
                                    if (progressPercent != null && contentLen > 0L)
                                    {
                                        int pct = (int)Math.Min(100L, (total * 100L) / contentLen);
                                        if (pct != lastPct)
                                        {
                                            lastPct = pct;
                                            ReportProgress(progressPercent, pct);
                                        }
                                    }
                                }

                                result.Body = ms.ToArray();
                                result.Ok = true;
                                result.ErrorCode = string.Empty;
                                return result;
                            }
                        }
                    }
                }
            }

            result.ErrorCode = "too_many_redirects";
            return result;
        }

        private static bool DownloadFileWithManualRedirects(
            Uri initialUri,
            string destinationPath,
            int timeoutMs,
            long maxBytes,
            Action<int> progressPercent,
            CancellationToken cancel,
            out long bytesWritten,
            out string errorCode)
        {
            bytesWritten = 0L;
            errorCode = string.Empty;

            if (SecurityPolicy.IsReparsePointPath(destinationPath))
            {
                errorCode = "reparse_point_blocked";
                return false;
            }

            Uri currentUri = initialUri;
            for (int hop = 0; hop <= MaxRedirectHops; hop++)
            {
                if (cancel.IsCancellationRequested)
                {
                    errorCode = "cancelled";
                    return false;
                }

                if (currentUri == null || !SecurityPolicy.IsAllowedUpdateUri(currentUri))
                {
                    errorCode = "disallowed_uri";
                    return false;
                }

                HttpWebRequest req = CreateHardenedRequest(currentUri, "application/octet-stream", timeoutMs);
                using (cancel.Register(delegate
                {
                    try { req.Abort(); } catch { }
                }))
                {
                    HttpWebResponse resp = null;
                    try
                    {
                        resp = (HttpWebResponse)req.GetResponse();
                    }
                    catch (WebException wex)
                    {
                        resp = wex.Response as HttpWebResponse;
                        if (resp == null)
                        {
                            errorCode = cancel.IsCancellationRequested ? "cancelled" : "network_error";
                            return false;
                        }
                    }
                    catch
                    {
                        errorCode = cancel.IsCancellationRequested ? "cancelled" : "request_error";
                        return false;
                    }

                    using (resp)
                    {
                        int status = (int)resp.StatusCode;
                        if (IsRedirectStatus(status))
                        {
                            string loc = resp.Headers["Location"];
                            Uri nextUri;
                            if (!TryResolveRedirectUri(currentUri, loc, out nextUri) ||
                                !SecurityPolicy.IsAllowedUpdateUri(nextUri))
                            {
                                errorCode = "disallowed_redirect";
                                return false;
                            }
                            currentUri = nextUri;
                            continue;
                        }

                        if (status < 200 || status >= 300)
                        {
                            errorCode = "http_" + status.ToString(CultureInfo.InvariantCulture);
                            return false;
                        }

                        long contentLen = resp.ContentLength;
                        if (contentLen > maxBytes)
                        {
                            errorCode = "file_too_large";
                            return false;
                        }

                        using (Stream stream = resp.GetResponseStream())
                        {
                            if (stream == null)
                            {
                                errorCode = "empty_stream";
                                return false;
                            }

                            using (var fs = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None))
                            {
                                byte[] buf = new byte[32768];
                                long total = 0L;
                                int lastPct = -1;
                                while (true)
                                {
                                    if (cancel.IsCancellationRequested)
                                    {
                                        errorCode = "cancelled";
                                        return false;
                                    }

                                    int n = stream.Read(buf, 0, buf.Length);
                                    if (n <= 0) break;

                                    total += n;
                                    if (total > maxBytes)
                                    {
                                        errorCode = "file_too_large";
                                        return false;
                                    }

                                    fs.Write(buf, 0, n);
                                    if (progressPercent != null && contentLen > 0L)
                                    {
                                        int pct = (int)Math.Min(100L, (total * 100L) / contentLen);
                                        if (pct != lastPct)
                                        {
                                            lastPct = pct;
                                            ReportProgress(progressPercent, pct);
                                        }
                                    }
                                }

                                fs.Flush(true);
                                bytesWritten = total;
                            }
                        }

                        return bytesWritten > 0L;
                    }
                }
            }

            errorCode = "too_many_redirects";
            return false;
        }

        private static HttpWebRequest CreateHardenedRequest(Uri uri, string accept, int timeoutMs)
        {
            var req = (HttpWebRequest)WebRequest.Create(uri);
            req.Method = "GET";
            req.AllowAutoRedirect = false; // MUST validate every redirect hop via SecurityPolicy.IsAllowedUpdateUri
            req.Timeout = timeoutMs;
            req.ReadWriteTimeout = timeoutMs;
            req.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            req.UserAgent = "Skydive/" + CurrentVersion + " (Windows x64)";
            req.Accept = string.IsNullOrEmpty(accept) ? "*/*" : accept;
            req.Headers["Cache-Control"] = "no-cache";
            req.KeepAlive = false;
            return req;
        }

        private static bool IsRedirectStatus(int statusCode)
        {
            return statusCode == 301 || statusCode == 302 || statusCode == 303 ||
                   statusCode == 307 || statusCode == 308;
        }

        private static bool TryResolveRedirectUri(Uri baseUri, string location, out Uri resolved)
        {
            resolved = null;
            if (baseUri == null || string.IsNullOrWhiteSpace(location)) return false;

            string trimmed = location.Trim();
            Uri candidate;
            if (!Uri.TryCreate(trimmed, UriKind.Absolute, out candidate))
            {
                if (!Uri.TryCreate(baseUri, trimmed, out candidate))
                {
                    return false;
                }
            }

            if (candidate == null || !candidate.IsAbsoluteUri) return false;
            resolved = candidate;
            return true;
        }

        private static void EnsureTls12OrHigher()
        {
            try
            {
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12 | (SecurityProtocolType)12288;
            }
            catch
            {
                try
                {
                    ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                }
                catch { }
            }
        }

        private static ParsedSemVer ParseSemVer(string raw)
        {
            var result = new ParsedSemVer();
            if (string.IsNullOrWhiteSpace(raw)) return result;

            Match m = SemVerCoreRegex.Match(raw.Trim());
            if (!m.Success) return result;

            int maj;
            int min;
            int pat = 0;
            int rev = 0;

            if (!int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out maj)) return result;
            if (!int.TryParse(m.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out min)) return result;
            if (m.Groups[3].Success && !int.TryParse(m.Groups[3].Value, NumberStyles.None, CultureInfo.InvariantCulture, out pat)) return result;
            if (m.Groups[4].Success && !int.TryParse(m.Groups[4].Value, NumberStyles.None, CultureInfo.InvariantCulture, out rev)) return result;

            result.Valid = true;
            result.Major = maj;
            result.Minor = min;
            result.Patch = pat;
            result.Revision = rev;
            result.PreRelease = m.Groups[5].Success ? m.Groups[5].Value : string.Empty;
            return result;
        }

        private static string ExtractAllowedUrlFromFileEntry(Dictionary<string, object> fileDict)
        {
            if (fileDict == null) return string.Empty;

            object urlsObj;
            if (fileDict.TryGetValue("urls", out urlsObj) && urlsObj != null)
            {
                IEnumerable urlsEnum = urlsObj as IEnumerable;
                if (urlsEnum != null && !(urlsObj is string))
                {
                    foreach (object u in urlsEnum)
                    {
                        string s = u as string;
                        if (string.IsNullOrWhiteSpace(s)) continue;
                        Uri uri;
                        if (Uri.TryCreate(s.Trim(), UriKind.Absolute, out uri) &&
                            SecurityPolicy.IsAllowedUpdateUri(uri))
                        {
                            return uri.AbsoluteUri;
                        }
                    }
                }
            }

            return ReadFirstString(fileDict, "url", "download_url", "downloadUrl");
        }

        private static string ReadNotesRu(Dictionary<string, object> root)
        {
            string[] keys = new string[] { "release_notes_ru", "releaseNotesRu", "release_notes", "notes_ru", "notes" };
            for (int i = 0; i < keys.Length; i++)
            {
                object val;
                if (!root.TryGetValue(keys[i], out val) || val == null) continue;

                string strVal = val as string;
                if (strVal != null)
                {
                    string trimmed = strVal.Trim();
                    if (trimmed.Length > 0) return trimmed;
                    continue;
                }

                IEnumerable seq = val as IEnumerable;
                if (seq != null)
                {
                    var sb = new StringBuilder();
                    foreach (object lineObj in seq)
                    {
                        string line = lineObj as string;
                        if (string.IsNullOrWhiteSpace(line)) continue;
                        if (sb.Length > 0) sb.Append('\n');
                        sb.Append("• ").Append(line.Trim());
                    }
                    if (sb.Length > 0) return sb.ToString();
                }
            }
            return string.Empty;
        }

        private static string ReadFirstString(Dictionary<string, object> dict, params string[] keys)
        {
            if (dict == null || keys == null) return string.Empty;
            for (int i = 0; i < keys.Length; i++)
            {
                object val;
                if (dict.TryGetValue(keys[i], out val) && val != null)
                {
                    string s = val as string;
                    if (s != null)
                    {
                        string t = s.Trim();
                        if (t.Length > 0) return t;
                    }
                }
            }
            return string.Empty;
        }

        private static long ReadFirstLong(Dictionary<string, object> dict, params string[] keys)
        {
            if (dict == null || keys == null) return 0L;
            for (int i = 0; i < keys.Length; i++)
            {
                object val;
                if (!dict.TryGetValue(keys[i], out val) || val == null) continue;
                try
                {
                    return Convert.ToInt64(val, CultureInfo.InvariantCulture);
                }
                catch { }
            }
            return 0L;
        }

        private static string ParseSha256SumsLine(string sumsText, string targetFileName)
        {
            if (string.IsNullOrWhiteSpace(sumsText) || string.IsNullOrWhiteSpace(targetFileName))
            {
                return string.Empty;
            }

            string[] lines = sumsText.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (line.Length < 66) continue;

                int wsIdx = -1;
                for (int j = 0; j < line.Length; j++)
                {
                    if (char.IsWhiteSpace(line[j]))
                    {
                        wsIdx = j;
                        break;
                    }
                }
                if (wsIdx != 64) continue;

                string hashPart = line.Substring(0, 64);
                string filePart = line.Substring(wsIdx).Trim().TrimStart('*');
                if (string.Equals(filePart, targetFileName, StringComparison.OrdinalIgnoreCase))
                {
                    return NormalizeSha256Hex(hashPart);
                }
            }
            return string.Empty;
        }

        private static string NormalizeSha256Hex(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
            string trimmed = raw.Trim();
            if (trimmed.Length != 64) return string.Empty;

            char[] outChars = new char[64];
            for (int i = 0; i < 64; i++)
            {
                char c = trimmed[i];
                if (c >= '0' && c <= '9')
                {
                    outChars[i] = c;
                }
                else if (c >= 'a' && c <= 'f')
                {
                    outChars[i] = c;
                }
                else if (c >= 'A' && c <= 'F')
                {
                    outChars[i] = (char)(c + ('a' - 'A'));
                }
                else
                {
                    return string.Empty;
                }
            }
            return new string(outChars);
        }

        private static string ComputeSha256Hex(string filePath, long maxBytes)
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
                    if (hash == null || hash.Length != 32) return string.Empty;

                    const string hex = "0123456789abcdef";
                    char[] chars = new char[64];
                    for (int i = 0; i < 32; i++)
                    {
                        chars[i * 2] = hex[(hash[i] >> 4) & 0x0F];
                        chars[i * 2 + 1] = hex[hash[i] & 0x0F];
                    }
                    return new string(chars);
                }
            }
        }

        private static bool ConstantTimeEqualsAscii(string a, string b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            int diff = 0;
            for (int i = 0; i < a.Length; i++)
            {
                diff |= (a[i] ^ b[i]);
            }
            return diff == 0;
        }

        private static bool ReadExact(Stream stream, byte[] buffer, int offset, int count)
        {
            int total = 0;
            while (total < count)
            {
                int n = stream.Read(buffer, offset + total, count - total);
                if (n <= 0) return false;
                total += n;
            }
            return true;
        }

        private static ushort ReadUInt16Le(byte[] buf, int offset)
        {
            return (ushort)(buf[offset] | (buf[offset + 1] << 8));
        }

        private static uint ReadUInt32Le(byte[] buf, int offset)
        {
            return (uint)buf[offset] |
                   ((uint)buf[offset + 1] << 8) |
                   ((uint)buf[offset + 2] << 16) |
                   ((uint)buf[offset + 3] << 24);
        }

        private static string DecodeUtf8StripBom(byte[] raw)
        {
            if (raw == null || raw.Length == 0) return string.Empty;
            int offset = (raw.Length >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF) ? 3 : 0;
            return Utf8NoBom.GetString(raw, offset, raw.Length - offset);
        }

        private static string ResolveSecureUpdatesRoot()
        {
            try
            {
                string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (string.IsNullOrEmpty(localAppData))
                {
                    localAppData = Path.GetTempPath();
                }

                string deskDiveDir = Path.Combine(localAppData, "DeskDive");
                if (SecurityPolicy.IsReparsePointPath(deskDiveDir)) return string.Empty;

                EnsureUserOnlyDirectory(deskDiveDir);

                string updatesDir = Path.Combine(deskDiveDir, "Updates");
                if (SecurityPolicy.IsReparsePointPath(updatesDir)) return string.Empty;

                EnsureUserOnlyDirectory(updatesDir);
                return updatesDir;
            }
            catch
            {
                return string.Empty;
            }
        }

        private static string ResolveSecureStagingDirectory(string version)
        {
            string updatesRoot = ResolveSecureUpdatesRoot();
            if (string.IsNullOrEmpty(updatesRoot)) return string.Empty;

            var cleanSb = new StringBuilder(32);
            cleanSb.Append('v');
            for (int i = 0; i < version.Length && cleanSb.Length < 30; i++)
            {
                char c = version[i];
                if ((c >= '0' && c <= '9') || (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || c == '.' || c == '-')
                {
                    cleanSb.Append(c);
                }
            }

            string dirName = cleanSb.ToString().TrimEnd('.');
            if (dirName.Length < 2 || dirName.IndexOf("..", StringComparison.Ordinal) >= 0)
            {
                return string.Empty;
            }

            string stageDir = Path.Combine(updatesRoot, dirName);
            if (SecurityPolicy.IsReparsePointPath(stageDir)) return string.Empty;

            try
            {
                EnsureUserOnlyDirectory(stageDir);
                return stageDir;
            }
            catch
            {
                return string.Empty;
            }
        }

        private static void EnsureUserOnlyDirectory(string dirPath)
        {
            DirectorySecurity sec = BuildCurrentUserDirectorySecurity();
            if (!Directory.Exists(dirPath))
            {
                if (sec != null)
                {
                    Directory.CreateDirectory(dirPath, sec);
                }
                else
                {
                    Directory.CreateDirectory(dirPath);
                }
            }
            else if (sec != null)
            {
                try { Directory.SetAccessControl(dirPath, sec); } catch { }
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

        private static string ResolveCurrentExecutablePath()
        {
            try
            {
                Process proc = Process.GetCurrentProcess();
                if (proc != null && proc.MainModule != null && !string.IsNullOrWhiteSpace(proc.MainModule.FileName))
                {
                    return proc.MainModule.FileName;
                }
            }
            catch { }

            try
            {
                string baseDir = AppDomain.CurrentDomain.BaseDirectory;
                if (!string.IsNullOrWhiteSpace(baseDir))
                {
                    return Path.Combine(baseDir, "DeskDiveTray.exe");
                }
            }
            catch { }

            return string.Empty;
        }

        private static bool CanWriteDirectory(string dirPath)
        {
            if (string.IsNullOrWhiteSpace(dirPath) || !Directory.Exists(dirPath)) return false;
            string probe = Path.Combine(dirPath, ".skydive_write_probe_" + Process.GetCurrentProcess().Id + ".tmp");
            try
            {
                using (var fs = new FileStream(probe, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    fs.WriteByte(0x00);
                }
                File.Delete(probe);
                return true;
            }
            catch
            {
                SafeDeleteFile(probe);
                return false;
            }
        }

        private static void ValidateSwapPathArg(string path, string paramName)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                throw new ArgumentException("Swap path cannot be empty.", paramName);
            }
            for (int i = 0; i < path.Length; i++)
            {
                char c = path[i];
                if (c == '\0' || c == '\r' || c == '\n')
                {
                    throw new ArgumentException("Swap path contains invalid control characters.", paramName);
                }
            }
        }

        private static string EncodePsUtf8Base64(string value)
        {
            if (string.IsNullOrEmpty(value)) return string.Empty;
            return Convert.ToBase64String(Utf8NoBom.GetBytes(value));
        }

        internal static string EscapePsSingleQuoted(string value)
        {
            if (string.IsNullOrEmpty(value)) return string.Empty;
            // Escape ASCII single quote and PowerShell 5.1 Unicode smart single-quote delimiters (U+2018..U+201B)
            return value
                .Replace("'", "''")
                .Replace("\u2018", "''")
                .Replace("\u2019", "''")
                .Replace("\u201A", "''")
                .Replace("\u201B", "''");
        }

        private static void CleanupStageFiles(string exeTarget, string cfgTarget)
        {
            SafeDeleteFile(exeTarget);
            SafeDeleteFile(cfgTarget);
        }

        private static void SafeDeleteFile(string path)
        {
            try
            {
                if (!string.IsNullOrEmpty(path) && File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch { }
        }

        private static void ReportProgress(Action<int> callback, int pct)
        {
            if (callback == null) return;
            try
            {
                int clamped = pct < 0 ? 0 : (pct > 100 ? 100 : pct);
                callback(clamped);
            }
            catch { }
        }
    }
}
