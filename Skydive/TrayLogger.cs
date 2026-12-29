using System;
using System.Diagnostics;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace DeskDiveTray
{
    internal static class TrayLogger
    {
        private const long MaxLogBytes = 256L * 1024L;
        private const int KeepTailBytes = 64 * 1024;
        private const string LogMutexName = "Local\\DeskDiveTray_LogLock_v7";

        private static readonly object LockObj = new object();
        private static readonly Encoding Utf8NoBom = new UTF8Encoding(false);
        private static readonly string DefaultLogDir = ResolveDefaultLogDir();
        private static string _logFile = Path.Combine(DefaultLogDir, "deskdive_tray.log");
        private static int _sessionApiCalls;
        private static FileStream _stream;
        private static long _writtenBytes;
        private static bool _exitHooked;
        private static bool _dirSecured;

        public static string LogFile
        {
            get
            {
                lock (LockObj)
                {
                    return _logFile;
                }
            }
        }

        public static int SessionApiCalls
        {
            get { return Interlocked.CompareExchange(ref _sessionApiCalls, 0, 0); }
        }

        public static int IncrementApiCalls()
        {
            return Interlocked.Increment(ref _sessionApiCalls);
        }

        public static void UseSeparateLogFile(string fileNameOnly)
        {
            string safeName = SanitizeLogFileName(fileNameOnly);
            lock (LockObj)
            {
                CloseStreamLocked();
                _logFile = Path.Combine(DefaultLogDir, safeName);
                _writtenBytes = 0;
            }
        }

        public static void Reset(string header)
        {
            string rawHeader = string.IsNullOrEmpty(header) ? "Skydive" : header;
            string scrubbedHeader;
            try
            {
                scrubbedHeader = SecurityPolicy.ScrubSecretsForLog(rawHeader);
            }
            catch (RegexMatchTimeoutException)
            {
                scrubbedHeader = BuildRegexTimeoutFallback(rawHeader);
            }
            catch
            {
                scrubbedHeader = "Skydive";
            }
            if (string.IsNullOrWhiteSpace(scrubbedHeader))
            {
                scrubbedHeader = "Skydive";
            }
            string text = "=== " + scrubbedHeader + " (" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + ") ===" + Environment.NewLine;
            byte[] bytes = Utf8NoBom.GetBytes(text);

            lock (LockObj)
            {
                EnsureExitHookLocked();
                CloseStreamLocked();

                if (!EnsureSecureLogDirLocked())
                {
                    _writtenBytes = 0;
                    return;
                }

                string targetPath = _logFile;
                if (SecurityPolicy.IsReparsePointPath(targetPath))
                {
                    _writtenBytes = 0;
                    return;
                }

                Mutex interProc = null;
                bool mutexAcquired = TryAcquireLogMutex(out interProc);
                try
                {
                    using (var createFs = new FileStream(targetPath, FileMode.Create, FileAccess.Write, FileShare.Read))
                    {
                        createFs.Write(bytes, 0, bytes.Length);
                        createFs.Flush();
                    }
                    _stream = new FileStream(targetPath, FileMode.Append, FileAccess.Write, FileShare.Read);
                    _writtenBytes = _stream.Length;
                }
                catch
                {
                    CloseStreamLocked();
                    _writtenBytes = 0;
                }
                finally
                {
                    ReleaseLogMutex(interProc, mutexAcquired);
                }
            }
        }

        public static void Log(string msg)
        {
            string safeMsg;
            try
            {
                safeMsg = SecurityPolicy.ScrubSecretsForLog(msg ?? string.Empty);
            }
            catch (RegexMatchTimeoutException)
            {
                safeMsg = BuildRegexTimeoutFallback(msg);
            }
            catch
            {
                safeMsg = "[redacted_timeout]";
            }
            string line = "[" + DateTime.Now.ToString("HH:mm:ss.fff") + "] " + safeMsg + Environment.NewLine;
            byte[] bytes = Utf8NoBom.GetBytes(line);

            lock (LockObj)
            {
                EnsureExitHookLocked();
                if (!EnsureSecureLogDirLocked())
                {
                    return;
                }

                if (SecurityPolicy.IsReparsePointPath(_logFile))
                {
                    CloseStreamLocked();
                    return;
                }

                try
                {
                    if (_stream == null)
                    {
                        OpenAppendStreamLocked();
                    }

                    if (_writtenBytes + bytes.Length > MaxLogBytes)
                    {
                        TrimLocked();
                        if (_stream == null)
                        {
                            OpenAppendStreamLocked();
                        }
                    }

                    _stream.Write(bytes, 0, bytes.Length);
                    _stream.Flush();
                    _writtenBytes = _stream.Length;
                }
                catch
                {
                    CloseStreamLocked();
                    try
                    {
                        if (!SecurityPolicy.IsReparsePointPath(_logFile))
                        {
                            OpenAppendStreamLocked();
                            _stream.Write(bytes, 0, bytes.Length);
                            _stream.Flush();
                            _writtenBytes = _stream.Length;
                        }
                    }
                    catch
                    {
                        CloseStreamLocked();
                    }
                }
            }
        }

        private static string BuildRegexTimeoutFallback(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return string.Empty;
            if (ContainsSensitiveHintForFallback(raw))
            {
                return "[redacted_timeout]";
            }

            const int maxPassthroughChars = 160;
            int limit = raw.Length > maxPassthroughChars ? maxPassthroughChars : raw.Length;
            var sb = new StringBuilder(limit + 24);
            for (int i = 0; i < limit; i++)
            {
                char c = raw[i];
                if (c == '\r' || c == '\n' || c == '\u0085' || c == '\u2028' || c == '\u2029' || (c < 0x20 && c != '\t'))
                {
                    if (sb.Length > 0 && sb[sb.Length - 1] != ' ')
                    {
                        sb.Append(' ');
                    }
                }
                else
                {
                    sb.Append(c);
                }
            }
            if (raw.Length > maxPassthroughChars)
            {
                sb.Append("...[truncated_timeout]");
            }
            return sb.ToString();
        }

        private static bool ContainsSensitiveHintForFallback(string raw)
        {
            return raw.IndexOf("AIza", StringComparison.Ordinal) >= 0 ||
                   raw.IndexOf("AQ.", StringComparison.Ordinal) >= 0 ||
                   raw.IndexOf("sk-", StringComparison.Ordinal) >= 0 ||
                   raw.IndexOf("ghp_", StringComparison.Ordinal) >= 0 ||
                   raw.IndexOf("gho_", StringComparison.Ordinal) >= 0 ||
                   raw.IndexOf("ghu_", StringComparison.Ordinal) >= 0 ||
                   raw.IndexOf("ghs_", StringComparison.Ordinal) >= 0 ||
                   raw.IndexOf("ghr_", StringComparison.Ordinal) >= 0 ||
                   raw.IndexOf("github_pat_", StringComparison.Ordinal) >= 0 ||
                   raw.IndexOf("AKIA", StringComparison.Ordinal) >= 0 ||
                   raw.IndexOf("bearer", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   raw.IndexOf("xox", StringComparison.Ordinal) >= 0 ||
                   raw.IndexOf("eyJ", StringComparison.Ordinal) >= 0 ||
                   raw.IndexOf("key", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   raw.IndexOf("secret", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   raw.IndexOf("token", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   raw.IndexOf("pass", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   raw.IndexOf("парол", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   raw.IndexOf("код", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   raw.IndexOf("смс", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   raw.IndexOf("sms", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   raw.IndexOf("2fa", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   raw.IndexOf("2фа", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   raw.IndexOf("otp", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   raw.IndexOf("пин", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   raw.IndexOf("pin", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   raw.IndexOf("auth=", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   raw.IndexOf("sig=", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static string ResolveDefaultLogDir()
        {
            string baseDir = string.Empty;
            try
            {
                baseDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            }
            catch { }

            if (string.IsNullOrEmpty(baseDir))
            {
                try
                {
                    baseDir = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                }
                catch { }
            }

            if (string.IsNullOrEmpty(baseDir))
            {
                baseDir = ".";
            }

            return Path.Combine(Path.Combine(baseDir, "DeskDive"), "Logs");
        }

        private static string SanitizeLogFileName(string fileNameOnly)
        {
            if (string.IsNullOrWhiteSpace(fileNameOnly))
            {
                return "deskdive_test.log";
            }

            string candidate = fileNameOnly.Trim();
            try
            {
                candidate = Path.GetFileName(candidate);
            }
            catch
            {
                return "deskdive_test.log";
            }

            if (string.IsNullOrWhiteSpace(candidate))
            {
                return "deskdive_test.log";
            }

            var sb = new StringBuilder(candidate.Length);
            for (int i = 0; i < candidate.Length && sb.Length < 64; i++)
            {
                char c = candidate[i];
                if ((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') ||
                    c == '_' || c == '-' || c == '.')
                {
                    sb.Append(c);
                }
            }

            string clean = sb.ToString().Trim('.', ' ');
            if (clean.Length == 0 || clean.IndexOf("..", StringComparison.Ordinal) >= 0)
            {
                return "deskdive_test.log";
            }
            if (!clean.EndsWith(".log", StringComparison.OrdinalIgnoreCase))
            {
                clean = clean + ".log";
            }
            return clean;
        }

        private static bool EnsureSecureLogDirLocked()
        {
            try
            {
                string parentDir = Path.GetDirectoryName(DefaultLogDir);
                if (!string.IsNullOrEmpty(parentDir))
                {
                    if (SecurityPolicy.IsReparsePointPath(parentDir)) return false;
                    if (!Directory.Exists(parentDir))
                    {
                        Directory.CreateDirectory(parentDir);
                    }
                }

                if (SecurityPolicy.IsReparsePointPath(DefaultLogDir))
                {
                    return false;
                }

                if (_dirSecured && Directory.Exists(DefaultLogDir))
                {
                    return true;
                }

                DirectorySecurity sec = BuildCurrentUserDirectorySecurity();
                if (!Directory.Exists(DefaultLogDir))
                {
                    if (sec != null)
                    {
                        Directory.CreateDirectory(DefaultLogDir, sec);
                    }
                    else
                    {
                        Directory.CreateDirectory(DefaultLogDir);
                    }
                }
                else if (sec != null)
                {
                    try { Directory.SetAccessControl(DefaultLogDir, sec); } catch { }
                }

                _dirSecured = true;
                return !SecurityPolicy.IsReparsePointPath(DefaultLogDir);
            }
            catch
            {
                return false;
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

        private static bool TryAcquireLogMutex(out Mutex mutex)
        {
            mutex = null;
            try
            {
                bool createdNew;
                MutexSecurity mSec = BuildCurrentUserMutexSecurity();
                if (mSec != null)
                {
                    mutex = new Mutex(false, LogMutexName, out createdNew, mSec);
                }
                else
                {
                    mutex = new Mutex(false, LogMutexName, out createdNew);
                }

                try
                {
                    return mutex.WaitOne(300);
                }
                catch (AbandonedMutexException)
                {
                    return true;
                }
            }
            catch
            {
                if (mutex != null)
                {
                    try { mutex.Dispose(); } catch { }
                    mutex = null;
                }
                return false;
            }
        }

        private static void ReleaseLogMutex(Mutex mutex, bool acquired)
        {
            if (mutex == null) return;
            if (acquired)
            {
                try { mutex.ReleaseMutex(); } catch { }
            }
            try { mutex.Dispose(); } catch { }
        }

        private static MutexSecurity BuildCurrentUserMutexSecurity()
        {
            try
            {
                using (WindowsIdentity id = WindowsIdentity.GetCurrent())
                {
                    if (id == null || id.User == null) return null;
                    var sec = new MutexSecurity();
                    sec.SetAccessRuleProtection(true, false);
                    sec.AddAccessRule(new MutexAccessRule(
                        id.User,
                        MutexRights.FullControl,
                        AccessControlType.Allow));
                    return sec;
                }
            }
            catch
            {
                return null;
            }
        }

        private static void EnsureExitHookLocked()
        {
            if (_exitHooked) return;
            _exitHooked = true;
            try
            {
                AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
            }
            catch { }
        }

        private static void OnProcessExit(object sender, EventArgs e)
        {
            bool taken = false;
            try
            {
                Monitor.TryEnter(LockObj, 150, ref taken);
                if (taken)
                {
                    CloseStreamLocked();
                }
            }
            catch { }
            finally
            {
                if (taken) Monitor.Exit(LockObj);
            }
        }

        private static void OpenAppendStreamLocked()
        {
            if (SecurityPolicy.IsReparsePointPath(_logFile))
            {
                throw new IOException("Refusing to open reparse point log file.");
            }
            _stream = new FileStream(_logFile, FileMode.Append, FileAccess.Write, FileShare.Read);
            _writtenBytes = _stream.Length;
        }

        private static void CloseStreamLocked()
        {
            FileStream fs = _stream;
            _stream = null;
            if (fs != null)
            {
                try { fs.Flush(); } catch { }
                try { fs.Dispose(); } catch { }
            }
        }

        private static void TrimLocked()
        {
            CloseStreamLocked();

            string targetPath = _logFile;
            if (SecurityPolicy.IsReparsePointPath(targetPath) || !File.Exists(targetPath))
            {
                _writtenBytes = 0;
                return;
            }

            Mutex interProc = null;
            bool mutexAcquired = TryAcquireLogMutex(out interProc);
            string tmpPath = targetPath + ".tmp." + Process.GetCurrentProcess().Id;

            try
            {
                if (SecurityPolicy.IsReparsePointPath(targetPath) || SecurityPolicy.IsReparsePointPath(tmpPath))
                {
                    _writtenBytes = 0;
                    return;
                }

                byte[] tailBytes = null;
                int tailOffset = 0;
                int tailCount = 0;

                using (var fs = new FileStream(targetPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    long len = fs.Length;
                    if (len <= MaxLogBytes)
                    {
                        _writtenBytes = len;
                        return;
                    }

                    int toRead = (int)Math.Min((long)KeepTailBytes, len);
                    fs.Seek(len - toRead, SeekOrigin.Begin);
                    tailBytes = new byte[toRead];
                    int read = 0;
                    while (read < toRead)
                    {
                        int n = fs.Read(tailBytes, read, toRead - read);
                        if (n <= 0) break;
                        read += n;
                    }

                    // Start right after the first LF (0x0A) so we never split a line or multi-byte UTF-8 sequence.
                    int start = read;
                    for (int i = 0; i < read; i++)
                    {
                        if (tailBytes[i] == (byte)'\n')
                        {
                            start = i + 1;
                            break;
                        }
                    }
                    tailOffset = start;
                    tailCount = read - start;
                }

                string marker = "=== Log trimmed (>256KB) at " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " ===" + Environment.NewLine;
                byte[] markerBytes = Utf8NoBom.GetBytes(marker);

                using (var outFs = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    outFs.Write(markerBytes, 0, markerBytes.Length);
                    if (tailBytes != null && tailCount > 0)
                    {
                        outFs.Write(tailBytes, tailOffset, tailCount);
                    }
                    outFs.Flush();
                }

                if (File.Exists(targetPath))
                {
                    File.Replace(tmpPath, targetPath, null, true);
                }
                else
                {
                    File.Move(tmpPath, targetPath);
                }

                _stream = new FileStream(targetPath, FileMode.Append, FileAccess.Write, FileShare.Read);
                _writtenBytes = _stream.Length;
            }
            catch
            {
                try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
                CloseStreamLocked();
            }
            finally
            {
                ReleaseLogMutex(interProc, mutexAcquired);
            }
        }
    }
}
