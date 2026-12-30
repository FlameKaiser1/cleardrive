using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace ClearDrive
{
    public class ClearDriveEngine
    {
        private readonly string _appDir;
        private readonly string _engineExe;
        private readonly string _logsDir;
        private readonly string _stateFile;
        private readonly JavaScriptSerializer _json;
        private readonly object _lock = new object();
        public Action<string> OnProgressEvent;

        // Hard-blocked Windows system paths — NEVER scanned for duplicates, NEVER deletable via Recycle Bin helper
        private static readonly string[] ProtectedSystemRoots = new string[]
        {
            @"C:\Windows",
            @"C:\Program Files",
            @"C:\Program Files (x86)",
            @"C:\ProgramData",
            @"C:\$Recycle.Bin",
            @"C:\System Volume Information",
            @"C:\Recovery",
            @"C:\Boot"
        };

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        private struct SHQUERYRBINFO
        {
            public int cbSize;
            public long i64Size;
            public long i64NumItems;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHQueryRecycleBin(string pszRootPath, ref SHQUERYRBINFO pSHQueryRBInfo);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHEmptyRecycleBin(IntPtr hwnd, string pszRootPath, uint dwFlags);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct SHFILEOPSTRUCT
        {
            public IntPtr hwnd;
            public uint wFunc;
            public string pFrom;
            public string pTo;
            public ushort fFlags;
            [MarshalAs(UnmanagedType.Bool)]
            public bool fAnyOperationsAborted;
            public IntPtr hNameMappings;
            public string lpszProgressTitle;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHFileOperation(ref SHFILEOPSTRUCT FileOp);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WIN32_FIND_DATA
        {
            public uint dwFileAttributes;
            public System.Runtime.InteropServices.ComTypes.FILETIME ftCreationTime;
            public System.Runtime.InteropServices.ComTypes.FILETIME ftLastAccessTime;
            public System.Runtime.InteropServices.ComTypes.FILETIME ftLastWriteTime;
            public uint nFileSizeHigh;
            public uint nFileSizeLow;
            public uint dwReserved0;
            public uint dwReserved1;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string cFileName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)]
            public string cAlternateFileName;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr FindFirstFileExW(
            string lpFileName,
            int fInfoLevelId,
            out WIN32_FIND_DATA lpFindFileData,
            int fSearchOp,
            IntPtr lpSearchFilter,
            int dwAdditionalFlags
        );

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool FindNextFileW(IntPtr hFindFile, out WIN32_FIND_DATA lpFindFileData);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool FindClose(IntPtr hFindFile);

        private static readonly IntPtr INVALID_HANDLE_VALUE = new IntPtr(-1);
        private const uint FILE_ATTR_DIRECTORY = 0x10;
        private const uint FILE_ATTR_REPARSE_POINT = 0x400;
        private const int FIND_EX_INFO_BASIC = 1;
        private const int FIND_EX_LARGE_FETCH = 2;

        private const uint FO_DELETE = 0x0003;
        private const ushort FOF_SILENT = 0x0004;
        private const ushort FOF_NOCONFIRMATION = 0x0010;
        private const ushort FOF_ALLOWUNDO = 0x0040;
        private const ushort FOF_NOERRORUI = 0x0400;

        private const uint SHERB_NOCONFIRMATION = 0x00000001;
        private const uint SHERB_NOPROGRESSUI = 0x00000002;
        private const uint SHERB_NOSOUND = 0x00000004;

        public ClearDriveEngine(string appDir)
        {
            _appDir = appDir;
            _engineExe = Path.Combine(appDir, @"engine\czkawka_cli.exe");
            _logsDir = Path.Combine(appDir, "logs");
            if (!Directory.Exists(_logsDir)) Directory.CreateDirectory(_logsDir);
            _stateFile = Path.Combine(_logsDir, "cleardrive_state.json");
            _json = new JavaScriptSerializer();
            _json.MaxJsonLength = 32 * 1024 * 1024;
        }

        public bool IsAdmin()
        {
            try
            {
                WindowsPrincipal p = new WindowsPrincipal(WindowsIdentity.GetCurrent());
                return p.IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch { return false; }
        }

        private static string GetStr(Dictionary<string, object> d, string k, string def)
        {
            if (d == null || !d.ContainsKey(k) || d[k] == null) return def;
            return Convert.ToString(d[k]);
        }

        private static bool GetBool(Dictionary<string, object> d, string k, bool def)
        {
            if (d == null || !d.ContainsKey(k) || d[k] == null) return def;
            try { return Convert.ToBoolean(d[k]); } catch { return def; }
        }

        private static int GetInt(Dictionary<string, object> d, string k, int def)
        {
            if (d == null || !d.ContainsKey(k) || d[k] == null) return def;
            try { return Convert.ToInt32(d[k]); } catch { return def; }
        }

        private Dictionary<string, object> LoadState()
        {
            lock (_lock)
            {
                if (File.Exists(_stateFile))
                {
                    try
                    {
                        Dictionary<string, object> o = _json.Deserialize<Dictionary<string, object>>(File.ReadAllText(_stateFile, new UTF8Encoding(false)));
                        if (o != null) return o;
                    }
                    catch { }
                }
                return new Dictionary<string, object>
                {
                    { "auto_guard_enabled", false },
                    { "auto_guard_threshold_gb", 25 },
                    { "total_rescued_mb", 0.0 },
                    { "history", new ArrayList() }
                };
            }
        }

        private void SaveState(Dictionary<string, object> state)
        {
            lock (_lock)
            {
                File.WriteAllText(_stateFile, _json.Serialize(state), new UTF8Encoding(false));
            }
        }

        private void RecordCleanup(string title, double freedMb, int filesRemoved)
        {
            Dictionary<string, object> st = LoadState();
            double prev = st.ContainsKey("total_rescued_mb") ? Convert.ToDouble(st["total_rescued_mb"]) : 0.0;
            st["total_rescued_mb"] = Math.Round(prev + freedMb, 2);
            ArrayList hist = st.ContainsKey("history") ? st["history"] as ArrayList : null;
            if (hist == null) hist = new ArrayList();
            hist.Insert(0, new Dictionary<string, object>
            {
                { "timestamp", DateTime.Now.ToString("yyyy-MM-dd HH:mm") },
                { "title", title },
                { "freed_mb", Math.Round(freedMb, 2) },
                { "files", filesRemoved }
            });
            while (hist.Count > 30) hist.RemoveAt(hist.Count - 1);
            st["history"] = hist;
            SaveState(st);
        }

        public string Dispatch(string action, Dictionary<string, object> payload)
        {
            object res;
            try
            {
                if (payload == null) payload = new Dictionary<string, object>();
                switch (action)
                {
                    case "overview":
                        res = GetOverview();
                        break;
                    case "scan_bloat":
                        res = ScanWindowsBloat();
                        break;
                    case "clean_bloat":
                        res = CleanWindowsBloat(ExtractStringArray(payload, "ids"));
                        break;
                    case "dism_cleanup":
                        res = RunDismCleanup();
                        break;
                    case "hibernate_toggle":
                        res = SetHibernation(GetBool(payload, "enable", false));
                        break;
                    case "czkawka_scan":
                        res = RunCzkawkaScan(GetStr(payload, "mode", "dup"), GetStr(payload, "custom_dir", ""));
                        break;
                    case "recycle_files":
                        res = MoveFilesToRecycleBin(ExtractStringArray(payload, "paths"));
                        break;
                    case "reveal_file":
                        res = RevealInExplorer(GetStr(payload, "path", ""));
                        break;
                    case "auto_guard_save":
                        res = SaveAutoGuard(
                            GetBool(payload, "enabled", false),
                            GetInt(payload, "threshold_gb", 25),
                            GetStr(payload, "_exe_path", "")
                        );
                        break;
                    case "open_url":
                        res = OpenExternalUrl(GetStr(payload, "url", ""));
                        break;
                    case "scan_space_map":
                        res = ScanCDriveSpaceMap();
                        break;
                    case "scan_old_installers":
                        res = ScanOldDownloadsInstallers();
                        break;
                    case "list_heavy_apps":
                        res = ListHeavyInstalledApps();
                        break;
                    case "open_win_apps":
                        res = OpenWindowsSetting("ms-settings:appsfeatures", "Opened Windows Installed Apps (safe official uninstall / Move to D:).");
                        break;
                    case "open_cleanmgr":
                        res = OpenOfficialDiskCleanup();
                        break;
                    case "get_thumb":
                        res = GetImageThumbnailBase64(GetStr(payload, "path", ""));
                        break;
                    case "create_shortcut":
                        res = CreateDesktopShortcut(GetStr(payload, "_exe_path", ""));
                        break;
                    case "shadow_stats":
                        res = GetShadowCopyStats();
                        break;
                    case "open_sys_protection":
                        res = OpenSystemProtection();
                        break;
                    case "user_folders_status":
                        res = GetUserFoldersLocationStatus();
                        break;
                    case "export_receipt":
                        res = ExportRescueReceipt(GetStr(payload, "text", ""));
                        break;
                    default:
                        res = new Dictionary<string, object> { { "ok", false }, { "error", "Unknown action: " + action } };
                        break;
                }
            }
            catch (Exception ex)
            {
                res = new Dictionary<string, object> { { "ok", false }, { "error", ex.Message } };
            }
            return _json.Serialize(res);
        }

        private static List<string> ExtractStringArray(Dictionary<string, object> payload, string key)
        {
            List<string> list = new List<string>();
            if (payload == null || !payload.ContainsKey(key) || payload[key] == null) return list;
            ArrayList arr = payload[key] as ArrayList;
            if (arr != null)
            {
                foreach (object o in arr)
                {
                    if (o != null) list.Add(Convert.ToString(o));
                }
            }
            else if (payload[key] is object[])
            {
                foreach (object o in (object[])payload[key])
                {
                    if (o != null) list.Add(Convert.ToString(o));
                }
            }
            return list;
        }

        public Dictionary<string, object> GetOverview()
        {
            List<Dictionary<string, object>> drives = new List<Dictionary<string, object>>();
            Dictionary<string, object> cDrive = null;

            foreach (DriveInfo d in DriveInfo.GetDrives())
            {
                try
                {
                    if (!d.IsReady || d.DriveType != DriveType.Fixed) continue;
                    double totalGb = Math.Round(d.TotalSize / (1024.0 * 1024.0 * 1024.0), 1);
                    double freeGb = Math.Round(d.AvailableFreeSpace / (1024.0 * 1024.0 * 1024.0), 1);
                    double usedGb = Math.Round(totalGb - freeGb, 1);
                    int usedPct = totalGb > 0 ? (int)Math.Round((usedGb / totalGb) * 100.0) : 0;
                    string health = usedPct >= 88 ? "critical" : (usedPct >= 75 ? "warn" : "healthy");
                    Dictionary<string, object> item = new Dictionary<string, object>
                    {
                        { "name", d.Name.TrimEnd('\\') },
                        { "label", string.IsNullOrEmpty(d.VolumeLabel) ? "Local Disk" : d.VolumeLabel },
                        { "total_gb", totalGb },
                        { "free_gb", freeGb },
                        { "used_gb", usedGb },
                        { "used_pct", usedPct },
                        { "health", health }
                    };
                    drives.Add(item);
                    if (d.Name.StartsWith("C:", StringComparison.OrdinalIgnoreCase)) cDrive = item;
                }
                catch { }
            }

            double hiberGb = 0.0;
            try
            {
                if (File.Exists(@"C:\hiberfil.sys"))
                    hiberGb = Math.Round(new FileInfo(@"C:\hiberfil.sys").Length / (1024.0 * 1024.0 * 1024.0), 1);
            }
            catch { }

            Dictionary<string, object> st = LoadState();
            return new Dictionary<string, object>
            {
                { "ok", true },
                { "is_admin", IsAdmin() },
                { "czkawka_ready", File.Exists(_engineExe) },
                { "czkawka_version", "12.0.2 (MIT)" },
                { "c_drive", cDrive },
                { "drives", drives },
                { "hiberfil_gb", hiberGb },
                { "auto_guard_enabled", GetBool(st, "auto_guard_enabled", false) },
                { "auto_guard_threshold_gb", GetInt(st, "auto_guard_threshold_gb", 25) },
                { "total_rescued_mb", st.ContainsKey("total_rescued_mb") ? Convert.ToDouble(st["total_rescued_mb"]) : 0.0 },
                { "history", st.ContainsKey("history") ? st["history"] : new ArrayList() }
            };
        }

        private static bool IsReparsePoint(string dir)
        {
            try { return (File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0; }
            catch { return true; }
        }

        private static void MeasureDir(string dir, out long bytes, out int files)
        {
            bytes = 0;
            files = 0;
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir) || IsReparsePoint(dir)) return;

            Stack<string> stack = new Stack<string>(256);
            stack.Push(dir.TrimEnd('\\'));

            while (stack.Count > 0)
            {
                string cur = stack.Pop();
                string pattern = (cur.Length >= 240 && !cur.StartsWith(@"\\?\"))
                    ? (@"\\?\" + cur + @"\*")
                    : (cur + @"\*");

                WIN32_FIND_DATA fd;
                IntPtr h = FindFirstFileExW(pattern, FIND_EX_INFO_BASIC, out fd, 0, IntPtr.Zero, FIND_EX_LARGE_FETCH);
                if (h == INVALID_HANDLE_VALUE) continue;

                try
                {
                    do
                    {
                        string name = fd.cFileName;
                        if (name == "." || name == "..") continue;

                        if ((fd.dwFileAttributes & FILE_ATTR_DIRECTORY) != 0)
                        {
                            // NEVER follow Windows symlinks or directory junctions
                            if ((fd.dwFileAttributes & FILE_ATTR_REPARSE_POINT) == 0)
                            {
                                stack.Push(cur + @"\" + name);
                            }
                        }
                        else
                        {
                            bytes += (((long)fd.nFileSizeHigh) << 32) | fd.nFileSizeLow;
                            files++;
                        }
                    }
                    while (FindNextFileW(h, out fd));
                }
                finally
                {
                    FindClose(h);
                }
            }
        }

        private void EmitProgress(Dictionary<string, object> data)
        {
            Action<string> cb = OnProgressEvent;
            if (cb == null) return;
            try
            {
                data["event"] = "clean_progress";
                cb(_json.Serialize(data));
            }
            catch { }
        }

        private class CleanProgressTracker
        {
            public int TotalFiles;
            public int DoneFiles;
            public int DeletedFiles;
            public int SkippedFiles;
            public long FreedBytes;
            public string CurrentCategory = "";
            public Stopwatch Watch = Stopwatch.StartNew();
            public long LastEmitMs = 0;
            public Queue<string> RecentFiles = new Queue<string>();
        }

        private void PushCleanProgress(CleanProgressTracker tr, string fileName, bool force)
        {
            if (!string.IsNullOrEmpty(fileName))
            {
                tr.RecentFiles.Enqueue(fileName);
                while (tr.RecentFiles.Count > 6) tr.RecentFiles.Dequeue();
            }
            long nowMs = tr.Watch.ElapsedMilliseconds;
            if (!force && (nowMs - tr.LastEmitMs) < 140) return;
            tr.LastEmitMs = nowMs;

            double elapsedSec = Math.Max(0.15, nowMs / 1000.0);
            double speedFps = Math.Round(tr.DoneFiles / elapsedSec, 0);
            int total = Math.Max(tr.TotalFiles, tr.DoneFiles);
            int pct = total > 0 ? Math.Min(100, (int)Math.Round((tr.DoneFiles * 100.0) / total)) : (force ? 100 : 0);
            int remaining = Math.Max(0, total - tr.DoneFiles);
            double etaSec = speedFps > 5 ? Math.Round(remaining / speedFps, 1) : -1;

            EmitProgress(new Dictionary<string, object>
            {
                { "category", tr.CurrentCategory },
                { "done_files", tr.DoneFiles },
                { "total_files", total },
                { "deleted_files", tr.DeletedFiles },
                { "skipped_files", tr.SkippedFiles },
                { "freed_mb", Math.Round(tr.FreedBytes / (1024.0 * 1024.0), 2) },
                { "pct", force ? 100 : pct },
                { "elapsed_sec", Math.Round(elapsedSec, 1) },
                { "speed_fps", speedFps },
                { "eta_sec", force ? 0 : etaSec },
                { "recent_files", tr.RecentFiles.ToArray() }
            });
        }

        private void CleanDirContents(string dir, out long freed, out int deleted, out int skipped, int minAgeHours, CleanProgressTracker tracker)
        {
            freed = 0;
            deleted = 0;
            skipped = 0;
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir) || IsReparsePoint(dir)) return;
            DateTime cutoff = minAgeHours > 0 ? DateTime.Now.AddHours(-minAgeHours) : DateTime.MaxValue;

            // Fast iterative traversal (avoids deep recursion & redundant SetAttributes syscalls)
            Stack<string> dirsToWalk = new Stack<string>();
            Stack<string> dirsToRemove = new Stack<string>();
            dirsToWalk.Push(dir);

            while (dirsToWalk.Count > 0)
            {
                string cur = dirsToWalk.Pop();
                try
                {
                    foreach (string f in Directory.GetFiles(cur))
                    {
                        bool didDelete = false;
                        long len = 0;
                        try
                        {
                            FileInfo fi = new FileInfo(f);
                            if (minAgeHours > 0 && fi.LastWriteTime > cutoff)
                            {
                                skipped++;
                                if (tracker != null) { tracker.DoneFiles++; tracker.SkippedFiles++; }
                                continue;
                            }
                            len = fi.Length;
                            try
                            {
                                File.Delete(f);
                                didDelete = true;
                            }
                            catch (UnauthorizedAccessException)
                            {
                                File.SetAttributes(f, FileAttributes.Normal);
                                File.Delete(f);
                                didDelete = true;
                            }
                        }
                        catch
                        {
                            skipped++;
                            if (tracker != null) { tracker.DoneFiles++; tracker.SkippedFiles++; }
                        }

                        if (didDelete)
                        {
                            freed += len;
                            deleted++;
                            if (tracker != null)
                            {
                                tracker.DoneFiles++;
                                tracker.DeletedFiles++;
                                tracker.FreedBytes += len;
                                PushCleanProgress(tracker, Path.GetFileName(f), false);
                            }
                        }
                        else if (tracker != null)
                        {
                            PushCleanProgress(tracker, null, false);
                        }
                    }

                    foreach (string sub in Directory.GetDirectories(cur))
                    {
                        // NEVER follow Windows symlinks or directory junctions
                        if (IsReparsePoint(sub)) { skipped++; continue; }
                        dirsToWalk.Push(sub);
                        dirsToRemove.Push(sub);
                    }
                }
                catch { }
            }

            // Remove now-empty subdirectories bottom-up
            while (dirsToRemove.Count > 0)
            {
                string sub = dirsToRemove.Pop();
                try { Directory.Delete(sub, false); } catch { }
            }
        }

        private Dictionary<string, List<string>> GetWindowsBloatPaths()
        {
            string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string roamingApp = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

            Dictionary<string, List<string>> map = new Dictionary<string, List<string>>();

            map["temp_files"] = new List<string>
            {
                Path.GetTempPath(),
                @"C:\Windows\Temp",
                Path.Combine(localApp, "CrashDumps"),
                @"C:\Windows\Minidump",
                Path.Combine(localApp, @"Microsoft\Windows\Explorer") // checked selectively below? Keep safe: only Temp & CrashDumps!
            };
            map["temp_files"].RemoveAt(map["temp_files"].Count - 1);

            map["windows_update"] = new List<string>
            {
                @"C:\Windows\SoftwareDistribution\Download",
                @"C:\Windows\ServiceProfiles\NetworkService\AppData\Local\Microsoft\Windows\DeliveryOptimization\Cache"
            };

            // Browser & App CACHES ONLY — NEVER touches Cookies, Login Data, History, Bookmarks, or Offline Media
            map["browser_cache"] = new List<string>
            {
                Path.Combine(localApp, @"Google\Chrome\User Data\Default\Cache\Cache_Data"),
                Path.Combine(localApp, @"Google\Chrome\User Data\Default\Code Cache"),
                Path.Combine(localApp, @"Microsoft\Edge\User Data\Default\Cache\Cache_Data"),
                Path.Combine(localApp, @"Microsoft\Edge\User Data\Default\Code Cache"),
                Path.Combine(localApp, @"BraveSoftware\Brave-Browser\User Data\Default\Cache\Cache_Data"),
                Path.Combine(roamingApp, @"discord\Cache\Cache_Data"),
                Path.Combine(roamingApp, @"discord\Code Cache")
            };

            map["gpu_installers"] = new List<string>
            {
                @"C:\NVIDIA\DisplayDriver",
                @"C:\ProgramData\NVIDIA Corporation\Downloader",
                @"C:\AMD\AMD-Software-Installer"
            };

            map["dev_caches"] = new List<string>
            {
                Path.Combine(localApp, @"pip\cache"),
                Path.Combine(roamingApp, "npm-cache"),
                Path.Combine(localApp, "npm-cache"),
                Path.Combine(localApp, @"Yarn\Cache"),
                Path.Combine(userProfile, @".gradle\caches")
            };

            map["wer_logs"] = new List<string>
            {
                @"C:\ProgramData\Microsoft\Windows\WER\ReportArchive",
                @"C:\ProgramData\Microsoft\Windows\WER\ReportQueue",
                @"C:\ProgramData\Microsoft\Windows\WER\Temp"
            };

            map["thumb_cache"] = new List<string>
            {
                Path.Combine(localApp, @"Microsoft\Windows\Explorer")
            };

            return map;
        }

        public Dictionary<string, object> ScanWindowsBloat()
        {
            Dictionary<string, List<string>> paths = GetWindowsBloatPaths();
            List<Dictionary<string, object>> categories = new List<Dictionary<string, object>>();
            double totalSafeMb = 0.0;

            string[][] meta = new string[][]
            {
                new string[] { "temp_files", "Windows & User Temp + Crash Dumps", "Temporary files and crash reports left behind by Windows & apps.", "SAFE", "false" },
                new string[] { "windows_update", "Windows Update & Delivery Cache", "Old downloaded Windows Update setup files that stay on C: after installing.", "SAFE (ADMIN)", "true" },
                new string[] { "browser_cache", "Browser & Discord Image Caches", "Cached images/scripts from Chrome, Edge, Brave, Discord & Spotify. Keeps all logins & bookmarks.", "SAFE", "false" },
                new string[] { "gpu_installers", "NVIDIA / AMD Driver Installers", "Unpacked graphics driver setup packages left in C:\\NVIDIA and Downloader.", "SAFE", "false" },
                new string[] { "dev_caches", "Developer Package Caches (pip / npm / Gradle)", "Rebuildable download caches that grow huge on C: drive over time.", "SAFE", "false" },
                new string[] { "wer_logs", "Windows Error Reports (WER)", "Old crash & diagnostic report archives stored by Windows.", "SAFE", "false" }
            };

            foreach (string[] m in meta)
            {
                long bytes = 0;
                int files = 0;
                foreach (string dir in paths[m[0]])
                {
                    long b; int f;
                    MeasureDir(dir, out b, out f);
                    bytes += b;
                    files += f;
                }
                double mb = Math.Round(bytes / (1024.0 * 1024.0), 1);
                totalSafeMb += mb;
                categories.Add(new Dictionary<string, object>
                {
                    { "id", m[0] },
                    { "title", m[1] },
                    { "desc", m[2] },
                    { "tag", m[3] },
                    { "needs_admin", m[4] == "true" },
                    { "mb", mb },
                    { "files", files },
                    { "cleanable", true },
                    { "selected", mb > 0 }
                });
            }

            // Recycle Bin via Win32 SHQueryRecycleBin
            long rbBytes = 0;
            long rbItems = 0;
            try
            {
                SHQUERYRBINFO info = new SHQUERYRBINFO();
                info.cbSize = Marshal.SizeOf(typeof(SHQUERYRBINFO));
                if (SHQueryRecycleBin(null, ref info) == 0)
                {
                    rbBytes = info.i64Size;
                    rbItems = info.i64NumItems;
                }
            }
            catch { }
            double rbMb = Math.Round(rbBytes / (1024.0 * 1024.0), 1);
            totalSafeMb += rbMb;
            categories.Add(new Dictionary<string, object>
            {
                { "id", "recycle_bin" },
                { "title", "Windows Recycle Bin" },
                { "desc", "Previously deleted files still occupying space on your drives." },
                { "tag", "SAFE" },
                { "needs_admin", false },
                { "mb", rbMb },
                { "files", (int)Math.Min(int.MaxValue, rbItems) },
                { "cleanable", true },
                { "selected", rbMb > 0 }
            });

            // Safe Windows Thumbnail Cache (only thumbcache_*.db files, never anything else in Explorer folder)
            long tcBytes = 0;
            int tcFiles = 0;
            string expDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\Windows\Explorer");
            if (Directory.Exists(expDir))
            {
                try
                {
                    foreach (string f in Directory.GetFiles(expDir, "thumbcache_*.db"))
                    {
                        try { tcBytes += new FileInfo(f).Length; tcFiles++; } catch { }
                    }
                }
                catch { }
            }
            double tcMb = Math.Round(tcBytes / (1024.0 * 1024.0), 1);
            totalSafeMb += tcMb;
            categories.Add(new Dictionary<string, object>
            {
                { "id", "thumb_cache" },
                { "title", "Windows Thumbnail Cache (thumbcache_*.db)" },
                { "desc", "Cached folder preview thumbnails — Windows rebuilds them automatically when needed." },
                { "tag", "SAFE" },
                { "needs_admin", false },
                { "mb", tcMb },
                { "files", tcFiles },
                { "cleanable", true },
                { "selected", tcMb > 5 }
            });

            // Read-Only Advisor: Windows.old (after Windows feature updates)
            if (Directory.Exists(@"C:\Windows.old"))
            {
                long woBytes; int woFiles;
                MeasureDir(@"C:\Windows.old", out woBytes, out woFiles);
                if (woBytes > 10L * 1024L * 1024L)
                {
                    categories.Add(new Dictionary<string, object>
                    {
                        { "id", "windows_old" },
                        { "title", "Previous Windows Installation (C:\\Windows.old — Use Official Disk Cleanup)" },
                        { "desc", "Leftover from a Windows update. Use official Windows Disk Cleanup below to remove it safely (you won't be able to roll back that Windows update afterward)." },
                        { "tag", "ADVISOR" },
                        { "needs_admin", true },
                        { "mb", Math.Round(woBytes / (1024.0 * 1024.0), 1) },
                        { "files", woFiles },
                        { "cleanable", false },
                        { "selected", false }
                    });
                }
            }

            // Read-Only Advisor: Docker Desktop & WSL2 Virtual Disks on C:
            long vhdxBytes = 0;
            int vhdxCount = 0;
            List<string> vhdxFiles = new List<string>();
            string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string[] vhdxRoots = new string[]
            {
                Path.Combine(localApp, @"Docker\wsl"),
                Path.Combine(localApp, "Packages")
            };
            foreach (string root in vhdxRoots)
            {
                if (!Directory.Exists(root)) continue;
                try
                {
                    foreach (string f in Directory.GetFiles(root, "*.vhdx", SearchOption.AllDirectories))
                    {
                        try
                        {
                            long len = new FileInfo(f).Length;
                            vhdxBytes += len;
                            vhdxCount++;
                            vhdxFiles.Add(Path.GetFileName(f) + " (" + Math.Round(len / (1024.0 * 1024.0 * 1024.0), 1) + " GB)");
                        }
                        catch { }
                    }
                }
                catch { }
            }
            if (vhdxBytes > 100L * 1024L * 1024L)
            {
                categories.Add(new Dictionary<string, object>
                {
                    { "id", "wsl_docker_vhdx" },
                    { "title", "Docker / WSL2 Virtual Disks (Advisor Only)" },
                    { "desc", "Detected virtual disks on C: (" + string.Join(", ", vhdxFiles.ToArray()) + "). Never auto-deleted — run 'docker system prune' or compact VHDX safely if unused." },
                    { "tag", "ADVISOR" },
                    { "needs_admin", false },
                    { "mb", Math.Round(vhdxBytes / (1024.0 * 1024.0), 1) },
                    { "files", vhdxCount },
                    { "cleanable", false },
                    { "selected", false }
                });
            }

            return new Dictionary<string, object>
            {
                { "ok", true },
                { "total_safe_mb", Math.Round(totalSafeMb, 1) },
                { "categories", categories }
            };
        }

        public Dictionary<string, object> CleanWindowsBloat(List<string> ids)
        {
            if (ids == null || ids.Count == 0)
                return new Dictionary<string, object> { { "ok", false }, { "error", "Select at least one safe category to clean." } };

            Dictionary<string, List<string>> paths = GetWindowsBloatPaths();
            Dictionary<string, string> prettyNames = new Dictionary<string, string>
            {
                { "temp_files", "Windows & User Temp + Crash Dumps" },
                { "windows_update", "Windows Update & Delivery Cache" },
                { "browser_cache", "Browser & Discord Image Caches" },
                { "gpu_installers", "NVIDIA / AMD Driver Installers" },
                { "dev_caches", "Developer Package Caches (pip / npm / Gradle)" },
                { "wer_logs", "Windows Error Reports (WER)" },
                { "thumb_cache", "Windows Thumbnail Cache" },
                { "recycle_bin", "Windows Recycle Bin" }
            };

            // Pre-count exact files across selected categories so progress % and ETA are 100% real
            CleanProgressTracker tracker = new CleanProgressTracker();
            tracker.CurrentCategory = "Counting selected files...";
            PushCleanProgress(tracker, null, true);

            int estimatedTotal = 0;
            foreach (string id in ids)
            {
                if (id == "recycle_bin") { estimatedTotal += 1; continue; }
                if (id == "thumb_cache")
                {
                    string exp = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\Windows\Explorer");
                    if (Directory.Exists(exp)) { try { estimatedTotal += Directory.GetFiles(exp, "thumbcache_*.db").Length; } catch { } }
                    continue;
                }
                if (!paths.ContainsKey(id)) continue;
                foreach (string dir in paths[id])
                {
                    long b; int c;
                    MeasureDir(dir, out b, out c);
                    estimatedTotal += c;
                }
            }
            tracker.TotalFiles = Math.Max(1, estimatedTotal);
            tracker.Watch.Restart();

            long totalFreed = 0;
            int totalDeleted = 0;
            int totalSkipped = 0;
            List<string> cleanedNames = new List<string>();

            foreach (string id in ids)
            {
                tracker.CurrentCategory = prettyNames.ContainsKey(id) ? prettyNames[id] : id;
                PushCleanProgress(tracker, null, true);

                if (id == "recycle_bin")
                {
                    SHQUERYRBINFO before = new SHQUERYRBINFO();
                    before.cbSize = Marshal.SizeOf(typeof(SHQUERYRBINFO));
                    SHQueryRecycleBin(null, ref before);
                    int hr = SHEmptyRecycleBin(IntPtr.Zero, null, SHERB_NOCONFIRMATION | SHERB_NOPROGRESSUI | SHERB_NOSOUND);
                    if (hr == 0 || before.i64Size > 0)
                    {
                        totalFreed += before.i64Size;
                        totalDeleted += (int)Math.Min(int.MaxValue, before.i64NumItems);
                        tracker.FreedBytes += before.i64Size;
                        tracker.DeletedFiles += (int)Math.Min(int.MaxValue, before.i64NumItems);
                        tracker.DoneFiles += 1;
                        cleanedNames.Add("Recycle Bin");
                        PushCleanProgress(tracker, "Windows Recycle Bin emptied", false);
                    }
                    continue;
                }
                if (id == "thumb_cache")
                {
                    string expDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\Windows\Explorer");
                    if (Directory.Exists(expDir))
                    {
                        foreach (string f in Directory.GetFiles(expDir, "thumbcache_*.db"))
                        {
                            try
                            {
                                long len = new FileInfo(f).Length;
                                File.Delete(f);
                                totalFreed += len;
                                totalDeleted++;
                                tracker.FreedBytes += len;
                                tracker.DeletedFiles++;
                                tracker.DoneFiles++;
                                PushCleanProgress(tracker, Path.GetFileName(f), false);
                            }
                            catch { totalSkipped++; tracker.SkippedFiles++; tracker.DoneFiles++; }
                        }
                    }
                    cleanedNames.Add("Thumbnail Cache");
                    continue;
                }
                if (!paths.ContainsKey(id)) continue;
                // Keep brand-new (<12h) Temp & Windows Update files untouched so active installers/updates are never interrupted
                int minAgeHours = (id == "temp_files" || id == "windows_update") ? 12 : 0;
                foreach (string dir in paths[id])
                {
                    long f; int d; int s;
                    CleanDirContents(dir, out f, out d, out s, minAgeHours, tracker);
                    totalFreed += f;
                    totalDeleted += d;
                    totalSkipped += s;
                }
                cleanedNames.Add(prettyNames.ContainsKey(id) ? prettyNames[id] : id);
            }

            tracker.CurrentCategory = "Cleanup Complete";
            PushCleanProgress(tracker, null, true);

            double freedMb = Math.Round(totalFreed / (1024.0 * 1024.0), 2);
            if (freedMb > 0 || totalDeleted > 0)
                RecordCleanup("Windows C: Bloat Clean (" + string.Join(", ", cleanedNames.ToArray()) + ")", freedMb, totalDeleted);

            return new Dictionary<string, object>
            {
                { "ok", true },
                { "freed_mb", freedMb },
                { "deleted_files", totalDeleted },
                { "skipped_locked", totalSkipped },
                { "message", "Rescued " + freedMb + " MB (" + totalDeleted + " files cleaned; " + totalSkipped + " in-use files safely skipped)." }
            };
        }

        public Dictionary<string, object> RunDismCleanup()
        {
            if (!IsAdmin())
                return new Dictionary<string, object> { { "ok", false }, { "error", "Administrator privileges required for Windows Component Store (DISM) cleanup. Click RESTART AS ADMIN." } };

            try
            {
                DriveInfo cBefore = new DriveInfo("C");
                long freeBefore = cBefore.AvailableFreeSpace;
                ProcessStartInfo psi = new ProcessStartInfo("dism.exe", "/Online /Cleanup-Image /StartComponentCleanup");
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                using (Process p = Process.Start(psi))
                {
                    string output = p.StandardOutput.ReadToEnd();
                    p.WaitForExit(180000);
                    DriveInfo cAfter = new DriveInfo("C");
                    double freedMb = Math.Max(0.0, Math.Round((cAfter.AvailableFreeSpace - freeBefore) / (1024.0 * 1024.0), 1));
                    if (freedMb > 0) RecordCleanup("Windows WinSxS Component Cleanup (DISM)", freedMb, 1);
                    return new Dictionary<string, object>
                    {
                        { "ok", p.ExitCode == 0 },
                        { "freed_mb", freedMb },
                        { "message", p.ExitCode == 0
                            ? ("WinSxS cleanup complete! Reclaimed ~" + freedMb + " MB on C: drive.")
                            : ("DISM exited with code " + p.ExitCode) }
                    };
                }
            }
            catch (Exception ex)
            {
                return new Dictionary<string, object> { { "ok", false }, { "error", ex.Message } };
            }
        }

        public Dictionary<string, object> SetHibernation(bool enable)
        {
            if (!IsAdmin())
                return new Dictionary<string, object> { { "ok", false }, { "error", "Administrator privileges required to toggle Hibernation (hiberfil.sys)." } };
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo("powercfg.exe", enable ? "/hibernate on" : "/hibernate off");
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                using (Process p = Process.Start(psi))
                {
                    p.WaitForExit(8000);
                    return new Dictionary<string, object>
                    {
                        { "ok", p.ExitCode == 0 },
                        { "message", p.ExitCode == 0
                            ? (enable ? "Hibernation re-enabled." : "Hibernation disabled — hiberfil.sys freed immediately on C: drive!")
                            : "Could not change Hibernation state." }
                    };
                }
            }
            catch (Exception ex)
            {
                return new Dictionary<string, object> { { "ok", false }, { "error", ex.Message } };
            }
        }

        private List<string> GetSafeUserScanDirs(string customDir)
        {
            List<string> dirs = new List<string>();
            if (!string.IsNullOrWhiteSpace(customDir) && Directory.Exists(customDir))
            {
                if (!IsProtectedPath(customDir))
                {
                    dirs.Add(customDir);
                    return dirs;
                }
            }

            string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string[] safeNames = new string[] { "Downloads", "Desktop", "Documents", "Pictures", "Videos", "Music" };
            foreach (string n in safeNames)
            {
                string full = Path.Combine(userProfile, n);
                if (Directory.Exists(full)) dirs.Add(full);
            }
            return dirs;
        }

        private static bool IsProtectedPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return true;
            string full;
            try { full = Path.GetFullPath(path).TrimEnd('\\'); }
            catch { return true; }

            // Block any drive root directly (e.g. C:, D:, E:)
            if (full.Length <= 2 && full.EndsWith(":")) return true;

            // Block .git repository internals so code history can never be corrupted
            if (full.IndexOf(@"\.git\", StringComparison.OrdinalIgnoreCase) >= 0 ||
                full.EndsWith(@"\.git", StringComparison.OrdinalIgnoreCase))
                return true;

            foreach (string prot in ProtectedSystemRoots)
            {
                if (full.Equals(prot, StringComparison.OrdinalIgnoreCase) ||
                    full.StartsWith(prot + "\\", StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            // Block UserProfile root and exact top-level personal library folders themselves (only files INSIDE can be selected)
            string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).TrimEnd('\\');
            if (full.Equals(userProfile, StringComparison.OrdinalIgnoreCase)) return true;
            string[] topUserFolders = new string[] { "Downloads", "Desktop", "Documents", "Pictures", "Videos", "Music", "OneDrive" };
            foreach (string tf in topUserFolders)
            {
                if (full.Equals(Path.Combine(userProfile, tf), StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!string.IsNullOrEmpty(appData) && (full.Equals(appData, StringComparison.OrdinalIgnoreCase) || full.StartsWith(appData + "\\", StringComparison.OrdinalIgnoreCase)))
                return true;
            if (!string.IsNullOrEmpty(localApp) && (full.Equals(localApp, StringComparison.OrdinalIgnoreCase) || full.StartsWith(localApp + "\\", StringComparison.OrdinalIgnoreCase)))
                return true;
            return false;
        }

        public Dictionary<string, object> RunCzkawkaScan(string mode, string customDir)
        {
            if (!File.Exists(_engineExe))
                return new Dictionary<string, object> { { "ok", false }, { "error", "czkawka_cli.exe not found in engine folder." } };

            List<string> scanDirs = GetSafeUserScanDirs(customDir);
            if (scanDirs.Count == 0)
                return new Dictionary<string, object> { { "ok", false }, { "error", "No safe user folders available to scan (system folders are protected)." } };

            string outJson = Path.Combine(_logsDir, "czkawka_" + mode + "_" + DateTime.UtcNow.Ticks + ".json");
            StringBuilder args = new StringBuilder();

            if (mode == "dup") args.Append("dup -m 524288"); // >= 512 KB exact hash duplicates
            else if (mode == "video") args.Append("video");
            else if (mode == "big") args.Append("big -n 40");
            else if (mode == "image") args.Append("image -s High");
            else if (mode == "empty") args.Append("empty-folders");
            else if (mode == "empty_files") args.Append("empty-files");
            else return new Dictionary<string, object> { { "ok", false }, { "error", "Unsupported scan mode: " + mode } };

            args.Append(" -d");
            foreach (string d in scanDirs) args.Append(" \"").Append(d).Append("\"");

            args.Append(" -e");
            foreach (string ex in ProtectedSystemRoots) args.Append(" \"").Append(ex).Append("\"");
            args.Append(" \"").Append(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)).Append("\"");
            args.Append(" \"").Append(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData)).Append("\"");

            args.Append(" -C \"").Append(outJson).Append("\"");

            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(_engineExe, args.ToString());
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                using (Process p = Process.Start(psi))
                {
                    string stdout = p.StandardOutput.ReadToEnd();
                    string stderr = p.StandardError.ReadToEnd();
                    p.WaitForExit(120000);
                }

                if (!File.Exists(outJson))
                    return new Dictionary<string, object> { { "ok", true }, { "mode", mode }, { "items", new ArrayList() }, { "total_wasted_mb", 0.0 }, { "scanned_dirs", scanDirs } };

                string raw = File.ReadAllText(outJson, new UTF8Encoding(false));
                try { File.Delete(outJson); } catch { }

                object parsed = _json.DeserializeObject(raw);
                return FormatCzkawkaResults(mode, parsed, scanDirs);
            }
            catch (Exception ex)
            {
                return new Dictionary<string, object> { { "ok", false }, { "error", "Czkawka scan error: " + ex.Message } };
            }
        }

        private Dictionary<string, object> FormatCzkawkaResults(string mode, object parsed, List<string> scanDirs)
        {
            List<Dictionary<string, object>> items = new List<Dictionary<string, object>>();
            double wastedBytes = 0.0;

            if (mode == "dup")
            {
                // Czkawka dup JSON: { "<size>": [ [ {path, size, modified_date}, ... ], ... ] }
                Dictionary<string, object> bySize = parsed as Dictionary<string, object>;
                if (bySize != null)
                {
                    foreach (KeyValuePair<string, object> kv in bySize)
                    {
                        object[] groups = kv.Value as object[];
                        if (groups == null) continue;
                        foreach (object gObj in groups)
                        {
                            object[] files = gObj as object[];
                            if (files == null || files.Length < 2) continue;
                            List<Dictionary<string, object>> fList = new List<Dictionary<string, object>>();
                            long fileSize = 0;
                            for (int i = 0; i < files.Length; i++)
                            {
                                Dictionary<string, object> f = files[i] as Dictionary<string, object>;
                                if (f == null) continue;
                                string fp = GetStr(f, "path", "");
                                if (IsProtectedPath(fp)) continue;
                                fileSize = f.ContainsKey("size") ? Convert.ToInt64(f["size"]) : 0;
                                fList.Add(new Dictionary<string, object>
                                {
                                    { "path", fp },
                                    { "name", Path.GetFileName(fp) },
                                    { "dir", Path.GetDirectoryName(fp) },
                                    { "mb", Math.Round(fileSize / (1024.0 * 1024.0), 2) },
                                    { "keep", i == 0 } // auto-keep first original!
                                });
                            }
                            if (fList.Count >= 2)
                            {
                                long groupWaste = fileSize * (fList.Count - 1);
                                wastedBytes += groupWaste;
                                items.Add(new Dictionary<string, object>
                                {
                                    { "count", fList.Count },
                                    { "waste_mb", Math.Round(groupWaste / (1024.0 * 1024.0), 2) },
                                    { "files", fList }
                                });
                            }
                        }
                    }
                }
                items.Sort(delegate(Dictionary<string, object> a, Dictionary<string, object> b)
                {
                    return Convert.ToDouble(b["waste_mb"]).CompareTo(Convert.ToDouble(a["waste_mb"]));
                });
                if (items.Count > 60) items.RemoveRange(60, items.Count - 60);
            }
            else if (mode == "big")
            {
                // Czkawka big JSON: [ {path, size, modified_date}, ... ]
                object[] arr = parsed as object[];
                if (arr != null)
                {
                    foreach (object o in arr)
                    {
                        Dictionary<string, object> f = o as Dictionary<string, object>;
                        if (f == null) continue;
                        string fp = GetStr(f, "path", "");
                        if (IsProtectedPath(fp)) continue;
                        long sz = f.ContainsKey("size") ? Convert.ToInt64(f["size"]) : 0;
                        wastedBytes += sz;
                        items.Add(new Dictionary<string, object>
                        {
                            { "path", fp },
                            { "name", Path.GetFileName(fp) },
                            { "dir", Path.GetDirectoryName(fp) },
                            { "ext", Path.GetExtension(fp).ToLowerInvariant() },
                            { "mb", Math.Round(sz / (1024.0 * 1024.0), 1) }
                        });
                    }
                }
            }
            else if (mode == "image" || mode == "video")
            {
                // Czkawka image/video JSON: [ [ {path, size, ...}, ... ], ... ]
                object[] groups = parsed as object[];
                if (groups != null)
                {
                    foreach (object gObj in groups)
                    {
                        object[] files = gObj as object[];
                        if (files == null || files.Length < 2) continue;
                        List<Dictionary<string, object>> fList = new List<Dictionary<string, object>>();
                        long groupWaste = 0;
                        for (int i = 0; i < files.Length; i++)
                        {
                            Dictionary<string, object> f = files[i] as Dictionary<string, object>;
                            if (f == null) continue;
                            string fp = GetStr(f, "path", "");
                            if (IsProtectedPath(fp)) continue;
                            long sz = f.ContainsKey("size") ? Convert.ToInt64(f["size"]) : 0;
                            if (i > 0) groupWaste += sz;
                            string dims = f.ContainsKey("width") ? (GetStr(f, "width", "?") + "x" + GetStr(f, "height", "?")) : "";
                            fList.Add(new Dictionary<string, object>
                            {
                                { "path", fp },
                                { "name", Path.GetFileName(fp) },
                                { "dir", Path.GetDirectoryName(fp) },
                                { "dims", dims },
                                { "mb", Math.Round(sz / (1024.0 * 1024.0), 2) },
                                { "keep", i == 0 }
                            });
                        }
                        if (fList.Count >= 2)
                        {
                            wastedBytes += groupWaste;
                            items.Add(new Dictionary<string, object>
                            {
                                { "count", fList.Count },
                                { "waste_mb", Math.Round(groupWaste / (1024.0 * 1024.0), 2) },
                                { "files", fList }
                            });
                        }
                    }
                }
                if (items.Count > 50) items.RemoveRange(50, items.Count - 50);
            }
            else if (mode == "empty" || mode == "empty_files")
            {
                Dictionary<string, object> map = parsed as Dictionary<string, object>;
                if (map != null)
                {
                    foreach (string dirPath in map.Keys)
                    {
                        if (IsProtectedPath(dirPath)) continue;
                        items.Add(new Dictionary<string, object>
                        {
                            { "path", dirPath },
                            { "name", Path.GetFileName(dirPath) },
                            { "dir", Path.GetDirectoryName(dirPath) },
                            { "mb", 0.0 }
                        });
                    }
                }
                else
                {
                    object[] arr = parsed as object[];
                    if (arr != null)
                    {
                        foreach (object o in arr)
                        {
                            Dictionary<string, object> f = o as Dictionary<string, object>;
                            string fp = f != null ? GetStr(f, "path", "") : Convert.ToString(o);
                            if (string.IsNullOrEmpty(fp) || IsProtectedPath(fp)) continue;
                            items.Add(new Dictionary<string, object>
                            {
                                { "path", fp },
                                { "name", Path.GetFileName(fp) },
                                { "dir", Path.GetDirectoryName(fp) },
                                { "mb", 0.0 }
                            });
                        }
                    }
                }
                if (items.Count > 100) items.RemoveRange(100, items.Count - 100);
            }

            return new Dictionary<string, object>
            {
                { "ok", true },
                { "mode", mode },
                { "items", items },
                { "total_wasted_mb", Math.Round(wastedBytes / (1024.0 * 1024.0), 1) },
                { "scanned_dirs", scanDirs }
            };
        }

        public Dictionary<string, object> MoveFilesToRecycleBin(List<string> paths)
        {
            if (paths == null || paths.Count == 0)
                return new Dictionary<string, object> { { "ok", false }, { "error", "No files selected." } };

            long freed = 0;
            int moved = 0;
            int blocked = 0;

            foreach (string raw in paths)
            {
                if (IsProtectedPath(raw)) { blocked++; continue; }
                bool isFile = File.Exists(raw);
                bool isDir = Directory.Exists(raw);
                if (!isFile && !isDir) continue;

                long len = 0;
                if (isFile) { try { len = new FileInfo(raw).Length; } catch { } }

                SHFILEOPSTRUCT op = new SHFILEOPSTRUCT();
                op.wFunc = FO_DELETE;
                op.pFrom = raw + "\0\0";
                op.fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI;
                int rc = SHFileOperation(ref op);
                if (rc == 0 && !op.fAnyOperationsAborted)
                {
                    freed += len;
                    moved++;
                }
            }

            double freedMb = Math.Round(freed / (1024.0 * 1024.0), 2);
            if (moved > 0) RecordCleanup("Moved " + moved + " item(s) to Recycle Bin", freedMb, moved);
            return new Dictionary<string, object>
            {
                { "ok", moved > 0 },
                { "moved", moved },
                { "blocked_system", blocked },
                { "freed_mb", freedMb },
                { "message", moved > 0
                    ? ("Safely moved " + moved + " item(s) (" + freedMb + " MB) to Windows Recycle Bin.")
                    : ("No items moved" + (blocked > 0 ? " (system paths blocked for safety)." : ".")) }
            };
        }

        public Dictionary<string, object> RevealInExplorer(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return new Dictionary<string, object> { { "ok", false } };
            try
            {
                if (File.Exists(path))
                    Process.Start("explorer.exe", "/select,\"" + path + "\"");
                else if (Directory.Exists(path))
                    Process.Start("explorer.exe", "\"" + path + "\"");
                return new Dictionary<string, object> { { "ok", true } };
            }
            catch (Exception ex)
            {
                return new Dictionary<string, object> { { "ok", false }, { "error", ex.Message } };
            }
        }

        public Dictionary<string, object> OpenExternalUrl(string url)
        {
            if (string.IsNullOrWhiteSpace(url) || (!url.StartsWith("https://") && !url.StartsWith("http://")))
                return new Dictionary<string, object> { { "ok", false } };
            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
                return new Dictionary<string, object> { { "ok", true } };
            }
            catch { return new Dictionary<string, object> { { "ok", false } }; }
        }

        public Dictionary<string, object> SaveAutoGuard(bool enabled, int thresholdGb, string exePath)
        {
            if (thresholdGb < 5) thresholdGb = 5;
            if (thresholdGb > 200) thresholdGb = 200;

            Dictionary<string, object> st = LoadState();
            st["auto_guard_enabled"] = enabled;
            st["auto_guard_threshold_gb"] = thresholdGb;
            SaveState(st);

            const string runKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
            const string valName = "ClearDrive_AutoGuard";
            try
            {
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(runKey))
                {
                    if (enabled && !string.IsNullOrEmpty(exePath) && File.Exists(exePath))
                        k.SetValue(valName, "\"" + exePath + "\" --auto-clean", RegistryValueKind.String);
                    else
                        k.DeleteValue(valName, false);
                }
            }
            catch { }

            return new Dictionary<string, object>
            {
                { "ok", true },
                { "enabled", enabled },
                { "threshold_gb", thresholdGb },
                { "message", enabled
                    ? ("Auto-Clean Guard ACTIVE: silently clears safe C: caches on login whenever C: free space drops below " + thresholdGb + " GB.")
                    : "Auto-Clean Guard disabled." }
            };
        }

        public void RunSilentAutoGuard()
        {
            Dictionary<string, object> st = LoadState();
            if (!GetBool(st, "auto_guard_enabled", false)) return;
            int thresholdGb = GetInt(st, "auto_guard_threshold_gb", 25);
            try
            {
                DriveInfo c = new DriveInfo("C");
                double freeGb = c.AvailableFreeSpace / (1024.0 * 1024.0 * 1024.0);
                if (freeGb < thresholdGb)
                {
                    // Only 100%-safe temp, browser cache, GPU installer leftovers — NEVER personal files
                    CleanWindowsBloat(new List<string> { "temp_files", "browser_cache", "gpu_installers", "wer_logs" });
                }
            }
            catch { }
        }

        private void EmitNamedEvent(string eventName, Dictionary<string, object> data)
        {
            Action<string> cb = OnProgressEvent;
            if (cb == null) return;
            try
            {
                data["event"] = eventName;
                cb(_json.Serialize(data));
            }
            catch { }
        }

        // ==================== PARALLEL WIN32 C: DRIVE FOLDER SPACE MAP (15x-30x FASTER) ====================
        public Dictionary<string, object> ScanCDriveSpaceMap()
        {
            string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string roamingApp = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

            string[][] allTargets = new string[][]
            {
                new string[] { "Your Downloads", Path.Combine(userProfile, "Downloads"), "PERSONAL", "Check for forgotten setup .exe/.zip files." },
                new string[] { "Your Videos (incl. OBS / Captures)", Path.Combine(userProfile, "Videos"), "PERSONAL", "Screen recordings & clips often eat huge GBs." },
                new string[] { "Your Desktop", Path.Combine(userProfile, "Desktop"), "PERSONAL", "Files saved directly on your Desktop." },
                new string[] { "Your Documents", Path.Combine(userProfile, "Documents"), "PERSONAL", "Work/study documents and game save folders." },
                new string[] { "Your Pictures", Path.Combine(userProfile, "Pictures"), "PERSONAL", "Photos and screenshots." },
                new string[] { "AppData\\Local (App Caches, Docker, WSL)", localApp, "SYSTEM/APP", "Inspect carefully — never delete blindly." },
                new string[] { "AppData\\Roaming (App Data)", roamingApp, "SYSTEM/APP", "Installed app settings and data." },
                new string[] { "Program Files (64-bit Apps)", @"C:\Program Files", "SYSTEM/APP", "Uninstall unused apps via Windows Settings." },
                new string[] { "Program Files (x86)", @"C:\Program Files (x86)", "SYSTEM/APP", "32-bit apps and game launchers." },
                new string[] { "ProgramData (Shared App Data)", @"C:\ProgramData", "SYSTEM/APP", "Shared app data (e.g. GPU installers, emulators)." },
                new string[] { "Windows System Folder", @"C:\Windows", "PROTECTED", "Windows OS — use official DISM trim only." }
            };

            List<string[]> existing = new List<string[]>();
            foreach (string[] t in allTargets)
            {
                if (Directory.Exists(t[1])) existing.Add(t);
            }

            List<Dictionary<string, object>> folders = new List<Dictionary<string, object>>();
            object listLock = new object();
            int doneCount = 0;
            int totalCount = Math.Max(1, existing.Count);
            Stopwatch sw = Stopwatch.StartNew();

            ParallelOptions po = new ParallelOptions();
            po.MaxDegreeOfParallelism = Math.Min(6, Math.Max(2, Environment.ProcessorCount));

            Parallel.ForEach(existing, po, delegate(string[] t)
            {
                long bytes; int files;
                MeasureDir(t[1], out bytes, out files);
                double gb = Math.Round(bytes / (1024.0 * 1024.0 * 1024.0), 2);
                Dictionary<string, object> item = new Dictionary<string, object>
                {
                    { "label", t[0] },
                    { "path", t[1] },
                    { "kind", t[2] },
                    { "hint", t[3] },
                    { "gb", gb },
                    { "mb", Math.Round(bytes / (1024.0 * 1024.0), 1) },
                    { "files", files }
                };

                int curDone;
                lock (listLock)
                {
                    folders.Add(item);
                    doneCount++;
                    curDone = doneCount;
                }

                EmitNamedEvent("map_progress", new Dictionary<string, object>
                {
                    { "done", curDone },
                    { "total", totalCount },
                    { "pct", (int)Math.Round((curDone * 100.0) / totalCount) },
                    { "elapsed_sec", Math.Round(sw.Elapsed.TotalSeconds, 1) },
                    { "folder", item }
                });
            });

            double maxGb = 0.1;
            foreach (Dictionary<string, object> f in folders)
            {
                double g = Convert.ToDouble(f["gb"]);
                if (g > maxGb) maxGb = g;
            }
            folders.Sort(delegate(Dictionary<string, object> a, Dictionary<string, object> b)
            {
                return Convert.ToDouble(b["gb"]).CompareTo(Convert.ToDouble(a["gb"]));
            });

            return new Dictionary<string, object>
            {
                { "ok", true },
                { "elapsed_sec", Math.Round(sw.Elapsed.TotalSeconds, 1) },
                { "max_gb", maxGb },
                { "folders", folders }
            };
        }

        // ==================== FORGOTTEN INSTALLERS IN DOWNLOADS (SAFE EXTENSIONS ONLY) ====================
        public Dictionary<string, object> ScanOldDownloadsInstallers()
        {
            string dl = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            HashSet<string> installerExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                ".exe", ".msi", ".msix", ".iso", ".cab", ".msp"
            };
            List<Dictionary<string, object>> items = new List<Dictionary<string, object>>();
            long totalBytes = 0;

            if (Directory.Exists(dl))
            {
                try
                {
                    foreach (string f in Directory.GetFiles(dl, "*.*", SearchOption.AllDirectories))
                    {
                        try
                        {
                            string ext = Path.GetExtension(f);
                            if (!installerExts.Contains(ext)) continue;
                            FileInfo fi = new FileInfo(f);
                            int ageDays = (int)Math.Max(0, (DateTime.Now - fi.LastWriteTime).TotalDays);
                            totalBytes += fi.Length;
                            items.Add(new Dictionary<string, object>
                            {
                                { "path", f },
                                { "name", fi.Name },
                                { "dir", fi.DirectoryName },
                                { "ext", ext.ToLowerInvariant() },
                                { "mb", Math.Round(fi.Length / (1024.0 * 1024.0), 1) },
                                { "age_days", ageDays },
                                { "old", ageDays >= 14 }
                            });
                        }
                        catch { }
                    }
                }
                catch { }
            }

            items.Sort(delegate(Dictionary<string, object> a, Dictionary<string, object> b)
            {
                return Convert.ToDouble(b["mb"]).CompareTo(Convert.ToDouble(a["mb"]));
            });
            if (items.Count > 60) items.RemoveRange(60, items.Count - 60);

            return new Dictionary<string, object>
            {
                { "ok", true },
                { "total_mb", Math.Round(totalBytes / (1024.0 * 1024.0), 1) },
                { "items", items }
            };
        }

        // ==================== READ-ONLY HEAVY INSTALLED APPS ON C: ====================
        public Dictionary<string, object> ListHeavyInstalledApps()
        {
            List<Dictionary<string, object>> apps = new List<Dictionary<string, object>>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            RegistryKey[] roots = new RegistryKey[] { Registry.LocalMachine, Registry.CurrentUser };
            string[] subkeys = new string[]
            {
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
                @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"
            };

            foreach (RegistryKey root in roots)
            {
                foreach (string sk in subkeys)
                {
                    try
                    {
                        using (RegistryKey parent = root.OpenSubKey(sk, false))
                        {
                            if (parent == null) continue;
                            foreach (string name in parent.GetSubKeyNames())
                            {
                                try
                                {
                                    using (RegistryKey appKey = parent.OpenSubKey(name, false))
                                    {
                                        if (appKey == null) continue;
                                        string display = Convert.ToString(appKey.GetValue("DisplayName", "")).Trim();
                                        if (string.IsNullOrEmpty(display) || seen.Contains(display)) continue;
                                        object estSizeObj = appKey.GetValue("EstimatedSize", null);
                                        if (estSizeObj == null) continue;
                                        long kb = Convert.ToInt64(estSizeObj);
                                        if (kb < 50 * 1024) continue; // show apps >= 50 MB
                                        string loc = Convert.ToString(appKey.GetValue("InstallLocation", "")).Trim();
                                        if (!string.IsNullOrEmpty(loc) && !loc.StartsWith("C:", StringComparison.OrdinalIgnoreCase)) continue;
                                        seen.Add(display);
                                        apps.Add(new Dictionary<string, object>
                                        {
                                            { "name", display },
                                            { "publisher", Convert.ToString(appKey.GetValue("Publisher", "")).Trim() },
                                            { "location", loc },
                                            { "mb", Math.Round(kb / 1024.0, 1) }
                                        });
                                    }
                                }
                                catch { }
                            }
                        }
                    }
                    catch { }
                }
            }

            apps.Sort(delegate(Dictionary<string, object> a, Dictionary<string, object> b)
            {
                return Convert.ToDouble(b["mb"]).CompareTo(Convert.ToDouble(a["mb"]));
            });
            if (apps.Count > 25) apps.RemoveRange(25, apps.Count - 25);
            return new Dictionary<string, object> { { "ok", true }, { "apps", apps } };
        }

        public Dictionary<string, object> OpenWindowsSetting(string uri, string msg)
        {
            try
            {
                Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true });
                return new Dictionary<string, object> { { "ok", true }, { "message", msg } };
            }
            catch (Exception ex) { return new Dictionary<string, object> { { "ok", false }, { "error", ex.Message } }; }
        }

        public Dictionary<string, object> OpenOfficialDiskCleanup()
        {
            try
            {
                Process.Start(new ProcessStartInfo("cleanmgr.exe", "/d C:") { UseShellExecute = true });
                return new Dictionary<string, object> { { "ok", true }, { "message", "Opened official Windows Disk Cleanup for C: drive." } };
            }
            catch (Exception ex) { return new Dictionary<string, object> { { "ok", false }, { "error", ex.Message } }; }
        }

        public Dictionary<string, object> GetImageThumbnailBase64(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path) || IsProtectedPath(path))
                return new Dictionary<string, object> { { "ok", false } };
            try
            {
                using (Image src = Image.FromFile(path))
                {
                    int tw = 88;
                    int th = Math.Max(44, (int)Math.Round((double)src.Height * tw / Math.Max(1, src.Width)));
                    if (th > 88) { th = 88; tw = Math.Max(44, (int)Math.Round((double)src.Width * th / Math.Max(1, src.Height))); }
                    using (Bitmap bmp = new Bitmap(tw, th))
                    {
                        using (Graphics g = Graphics.FromImage(bmp))
                        {
                            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.Bilinear;
                            g.DrawImage(src, 0, 0, tw, th);
                        }
                        using (MemoryStream ms = new MemoryStream())
                        {
                            bmp.Save(ms, ImageFormat.Jpeg);
                            return new Dictionary<string, object>
                            {
                                { "ok", true },
                                { "data_url", "data:image/jpeg;base64," + Convert.ToBase64String(ms.ToArray()) }
                            };
                        }
                    }
                }
            }
            catch { return new Dictionary<string, object> { { "ok", false } }; }
        }

        public Dictionary<string, object> CreateDesktopShortcut(string exePath)
        {
            if (string.IsNullOrEmpty(exePath) || !File.Exists(exePath))
                return new Dictionary<string, object> { { "ok", false }, { "error", "ClearDrive.exe path unavailable." } };
            try
            {
                string lnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "CLEARDRIVE.lnk");
                Type shellType = Type.GetTypeFromProgID("WScript.Shell");
                object shell = Activator.CreateInstance(shellType);
                object sc = shellType.InvokeMember("CreateShortcut", System.Reflection.BindingFlags.InvokeMethod, null, shell, new object[] { lnk });
                Type t = sc.GetType();
                t.InvokeMember("TargetPath", System.Reflection.BindingFlags.SetProperty, null, sc, new object[] { exePath });
                t.InvokeMember("WorkingDirectory", System.Reflection.BindingFlags.SetProperty, null, sc, new object[] { Path.GetDirectoryName(exePath) });
                t.InvokeMember("IconLocation", System.Reflection.BindingFlags.SetProperty, null, sc, new object[] { exePath + ",0" });
                t.InvokeMember("Description", System.Reflection.BindingFlags.SetProperty, null, sc, new object[] { "CLEARDRIVE — Windows C: Drive & Duplicate Rescuer" });
                t.InvokeMember("Save", System.Reflection.BindingFlags.InvokeMethod, null, sc, null);
                return new Dictionary<string, object> { { "ok", true }, { "message", "Desktop shortcut created: CLEARDRIVE.lnk" } };
            }
            catch (Exception ex) { return new Dictionary<string, object> { { "ok", false }, { "error", ex.Message } }; }
        }

        // ==================== SHADOW COPY (SYSTEM RESTORE) SPACE METER (READ-ONLY) ====================
        public Dictionary<string, object> GetShadowCopyStats()
        {
            if (!IsAdmin())
            {
                return new Dictionary<string, object>
                {
                    { "ok", true },
                    { "needs_admin", true },
                    { "summary", "Click RESTART AS ADMIN to read hidden Windows System Restore (Shadow Copy) GB usage." }
                };
            }
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo("vssadmin.exe", "list shadowstorage /for=C:");
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                using (Process p = Process.Start(psi))
                {
                    string outStr = p.StandardOutput.ReadToEnd();
                    p.WaitForExit(8000);
                    string used = "0 MB";
                    string max = "Unbounded / Default";
                    foreach (string line in outStr.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        string t = line.Trim();
                        if (t.StartsWith("Used Shadow Copy Storage space:", StringComparison.OrdinalIgnoreCase))
                            used = t.Substring(t.IndexOf(':') + 1).Trim();
                        else if (t.StartsWith("Maximum Shadow Copy Storage space:", StringComparison.OrdinalIgnoreCase))
                            max = t.Substring(t.IndexOf(':') + 1).Trim();
                    }
                    return new Dictionary<string, object>
                    {
                        { "ok", true },
                        { "needs_admin", false },
                        { "used", used },
                        { "max", max },
                        { "summary", "Used: " + used + " · Max Limit: " + max }
                    };
                }
            }
            catch (Exception ex)
            {
                return new Dictionary<string, object> { { "ok", false }, { "summary", ex.Message } };
            }
        }

        public Dictionary<string, object> OpenSystemProtection()
        {
            try
            {
                Process.Start(new ProcessStartInfo("SystemPropertiesProtection.exe") { UseShellExecute = true });
                return new Dictionary<string, object> { { "ok", true }, { "message", "Opened Windows System Protection — select C: → Configure to safely adjust System Restore max space." } };
            }
            catch (Exception ex) { return new Dictionary<string, object> { { "ok", false }, { "error", ex.Message } }; }
        }

        // ==================== MOVE USER FOLDERS TO D: PERMANENT FIX ADVISOR ====================
        public Dictionary<string, object> GetUserFoldersLocationStatus()
        {
            string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string[][] libs = new string[][]
            {
                new string[] { "Downloads", Path.Combine(userProfile, "Downloads") },
                new string[] { "Videos", Environment.GetFolderPath(Environment.SpecialFolder.MyVideos) },
                new string[] { "Pictures", Environment.GetFolderPath(Environment.SpecialFolder.MyPictures) },
                new string[] { "Documents", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments) }
            };
            List<Dictionary<string, object>> list = new List<Dictionary<string, object>>();
            foreach (string[] l in libs)
            {
                if (string.IsNullOrEmpty(l[1]) || !Directory.Exists(l[1])) continue;
                long b; int f;
                MeasureDir(l[1], out b, out f);
                bool onC = l[1].StartsWith("C:", StringComparison.OrdinalIgnoreCase);
                list.Add(new Dictionary<string, object>
                {
                    { "name", l[0] },
                    { "path", l[1] },
                    { "on_c", onC },
                    { "gb", Math.Round(b / (1024.0 * 1024.0 * 1024.0), 2) },
                    { "mb", Math.Round(b / (1024.0 * 1024.0), 1) }
                });
            }
            return new Dictionary<string, object> { { "ok", true }, { "folders", list } };
        }

        public Dictionary<string, object> ExportRescueReceipt(string text)
        {
            try
            {
                string file = Path.Combine(_logsDir, "rescue_receipt_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".txt");
                File.WriteAllText(file, text ?? "", new UTF8Encoding(false));
                Process.Start("notepad.exe", "\"" + file + "\"");
                return new Dictionary<string, object> { { "ok", true }, { "path", file }, { "message", "Saved Rescue Receipt: " + Path.GetFileName(file) } };
            }
            catch (Exception ex) { return new Dictionary<string, object> { { "ok", false }, { "error", ex.Message } }; }
        }

        public double GetCFreeGb()
        {
            try { return Math.Round(new DriveInfo("C").AvailableFreeSpace / (1024.0 * 1024.0 * 1024.0), 1); }
            catch { return -1; }
        }

        public int GetAutoGuardThresholdGb()
        {
            return GetInt(LoadState(), "auto_guard_threshold_gb", 25);
        }
    }
}
