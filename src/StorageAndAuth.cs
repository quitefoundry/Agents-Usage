using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace AgentsPlugin
{
    public static class JsonHelper
    {
        public static JavaScriptSerializer Create()
        {
            return new JavaScriptSerializer { MaxJsonLength = 32 * 1024 * 1024 };
        }

        public static string Serialize(object obj)
        {
            return Create().Serialize(obj);
        }

        public static Dictionary<string, object> ParseDict(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return new Dictionary<string, object>();
            try
            {
                var obj = Create().DeserializeObject(json) as Dictionary<string, object>;
                return obj ?? new Dictionary<string, object>();
            }
            catch
            {
                return new Dictionary<string, object>();
            }
        }

        public static T Deserialize<T>(string json) where T : new()
        {
            if (string.IsNullOrWhiteSpace(json)) return new T();
            try
            {
                var result = Create().Deserialize<T>(json);
                return result != null ? result : new T();
            }
            catch
            {
                return new T();
            }
        }

        public static string Str(Dictionary<string, object> d, string key, string fallback = "")
        {
            if (d == null || !d.ContainsKey(key) || d[key] == null) return fallback;
            return Convert.ToString(d[key]) ?? fallback;
        }

        public static double Num(Dictionary<string, object> d, string key, double fallback = double.NaN)
        {
            if (d == null || !d.ContainsKey(key) || d[key] == null) return fallback;
            var v = d[key];
            if (v is bool) return fallback;
            double result;
            if (double.TryParse(Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture),
                System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out result))
            {
                return double.IsNaN(result) || double.IsInfinity(result) ? fallback : result;
            }
            return fallback;
        }

        public static long Long(Dictionary<string, object> d, string key, long fallback = 0)
        {
            double n = Num(d, key, double.NaN);
            return double.IsNaN(n) ? fallback : (long)n;
        }

        public static bool Bool(Dictionary<string, object> d, string key, bool fallback = false)
        {
            if (d == null || !d.ContainsKey(key) || d[key] == null) return fallback;
            if (d[key] is bool) return (bool)d[key];
            bool b;
            return bool.TryParse(Convert.ToString(d[key]), out b) ? b : fallback;
        }

        public static Dictionary<string, object> Dict(Dictionary<string, object> d, string key)
        {
            if (d == null || !d.ContainsKey(key)) return null;
            return d[key] as Dictionary<string, object>;
        }

        public static object[] Arr(Dictionary<string, object> d, string key)
        {
            if (d == null || !d.ContainsKey(key)) return null;
            return d[key] as object[];
        }
    }

    public static class AppPaths
    {
        public static readonly string UserHome = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        public static readonly string LocalAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        public static readonly string AppData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        public static readonly string Root = Path.Combine(LocalAppData, "Agents");
        public static readonly string CacheDir = Path.Combine(Root, "cache");
        public static readonly string AccountsDir = Path.Combine(Root, "accounts");
        public static readonly string UsageDir = Path.Combine(Root, "usage");
        public static readonly string ThemesDir = Path.Combine(Root, "themes");
        public static readonly string SettingsPath = Path.Combine(Root, "settings.json");
        public static readonly string OrderPath = Path.Combine(Root, "order.json");
        public static readonly string LaunchModesPath = Path.Combine(Root, "launch-modes.json");
        public static readonly string CredentialsPath = Path.Combine(Root, "credentials.dat");

        public static void EnsureDirs()
        {
            Directory.CreateDirectory(Root);
            Directory.CreateDirectory(CacheDir);
            Directory.CreateDirectory(AccountsDir);
            Directory.CreateDirectory(UsageDir);
            Directory.CreateDirectory(ThemesDir);
        }
    }

    public static class AppStorage
    {
        private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Agents-Win11-v1");

        public static AppSettings LoadSettings()
        {
            AppPaths.EnsureDirs();
            if (!File.Exists(AppPaths.SettingsPath)) return new AppSettings();
            try
            {
                var json = File.ReadAllText(AppPaths.SettingsPath, Encoding.UTF8);
                var s = JsonHelper.Deserialize<AppSettings>(json);
                if (s.RefreshIntervalSec < 30) s.RefreshIntervalSec = 900;
                if (s.DisabledProviders == null) s.DisabledProviders = new List<string>();
                if (s.Order == null) s.Order = new List<string>();
                if (s.CustomAgents == null) s.CustomAgents = new List<CustomAgentDef>();
                if (s.SwitchAlertThreshold <= 0) s.SwitchAlertThreshold = 95;
                return s;
            }
            catch
            {
                return new AppSettings();
            }
        }

        private static void WriteAllBytesAtomic(string path, byte[] bytes)
        {
            string tmp = path + ".tmp." + Process.GetCurrentProcess().Id;
            try
            {
                File.WriteAllBytes(tmp, bytes);
                if (File.Exists(path))
                {
                    try { File.Replace(tmp, path, null); }
                    catch
                    {
                        File.Copy(tmp, path, true);
                        try { File.Delete(tmp); } catch { }
                    }
                }
                else
                {
                    File.Move(tmp, path);
                }
            }
            catch
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                throw;
            }
        }

        private static void WriteAllTextAtomic(string path, string text)
        {
            WriteAllBytesAtomic(path, Encoding.UTF8.GetBytes(text ?? ""));
        }

        public static void SaveSettings(AppSettings settings)
        {
            AppPaths.EnsureDirs();
            WriteAllTextAtomic(AppPaths.SettingsPath, JsonHelper.Serialize(settings));
        }

        public static List<string> LoadOrder()
        {
            AppPaths.EnsureDirs();
            if (!File.Exists(AppPaths.OrderPath)) return new List<string>();
            try
            {
                return JsonHelper.Deserialize<List<string>>(File.ReadAllText(AppPaths.OrderPath, Encoding.UTF8));
            }
            catch
            {
                return new List<string>();
            }
        }

        public static void SaveOrder(List<string> order)
        {
            AppPaths.EnsureDirs();
            WriteAllTextAtomic(AppPaths.OrderPath, JsonHelper.Serialize(order ?? new List<string>()));
        }

        public static Dictionary<string, string> LoadLaunchModes()
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (!File.Exists(AppPaths.LaunchModesPath)) return map;
                var d = JsonHelper.ParseDict(File.ReadAllText(AppPaths.LaunchModesPath, Encoding.UTF8));
                foreach (var kv in d)
                {
                    string v = Convert.ToString(kv.Value);
                    if (v == "gui" || v == "terminal") map[kv.Key] = v;
                }
            }
            catch { }
            return map;
        }

        public static string GetLaunchMode(string lineId)
        {
            if (string.IsNullOrEmpty(lineId)) return "terminal";
            var map = LoadLaunchModes();
            string mode;
            return map.TryGetValue(lineId, out mode) ? mode : "terminal";
        }

        public static void SetLaunchMode(string lineId, string mode)
        {
            if (string.IsNullOrEmpty(lineId) || (mode != "gui" && mode != "terminal")) return;
            try
            {
                AppPaths.EnsureDirs();
                var map = LoadLaunchModes();
                map[lineId] = mode;
                WriteAllTextAtomic(AppPaths.LaunchModesPath, JsonHelper.Serialize(map));
            }
            catch { }
        }

        public static List<StoredCredential> LoadCredentials()
        {
            AppPaths.EnsureDirs();
            if (!File.Exists(AppPaths.CredentialsPath)) return new List<StoredCredential>();
            try
            {
                byte[] encrypted = File.ReadAllBytes(AppPaths.CredentialsPath);
                byte[] raw = ProtectedData.Unprotect(encrypted, Entropy, DataProtectionScope.CurrentUser);
                string json = Encoding.UTF8.GetString(raw);
                return JsonHelper.Deserialize<List<StoredCredential>>(json);
            }
            catch
            {
                return new List<StoredCredential>();
            }
        }

        public static void SaveCredentials(List<StoredCredential> list)
        {
            AppPaths.EnsureDirs();
            string json = JsonHelper.Serialize(list ?? new List<StoredCredential>());
            byte[] raw = Encoding.UTF8.GetBytes(json);
            byte[] encrypted = ProtectedData.Protect(raw, Entropy, DataProtectionScope.CurrentUser);
            WriteAllBytesAtomic(AppPaths.CredentialsPath, encrypted);
        }

        public static void AddOrUpdateCredential(StoredCredential cred)
        {
            var list = LoadCredentials();
            int idx = list.FindIndex(c => string.Equals(c.Id, cred.Id, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0)
            {
                list[idx] = cred;
            }
            else
            {
                var def = ProviderCatalog.Find(cred.ProviderId);
                if (def != null && !def.SupportsMultiAccount)
                {
                    list.RemoveAll(c => string.Equals(c.ProviderId, cred.ProviderId, StringComparison.OrdinalIgnoreCase));
                }
                if (cred.Active)
                {
                    foreach (var existing in list)
                    {
                        if (string.Equals(existing.ProviderId, cred.ProviderId, StringComparison.OrdinalIgnoreCase))
                            existing.Active = false;
                    }
                }
                list.Add(cred);
            }
            SaveCredentials(list);
        }

        public static void SetActiveAccount(string providerId, string credId)
        {
            var list = LoadCredentials();
            foreach (var c in list)
            {
                if (string.Equals(c.ProviderId, providerId, StringComparison.OrdinalIgnoreCase))
                    c.Active = string.Equals(c.Id, credId, StringComparison.OrdinalIgnoreCase);
            }
            SaveCredentials(list);
        }

        public static void RenameCredential(string credId, string newLabel)
        {
            var list = LoadCredentials();
            foreach (var c in list)
            {
                if (string.Equals(c.Id, credId, StringComparison.OrdinalIgnoreCase))
                {
                    c.Label = (newLabel ?? "").Trim();
                    break;
                }
            }
            SaveCredentials(list);
        }

        public static void RemoveCredential(string credId)
        {
            var list = LoadCredentials();
            var target = list.Find(c => string.Equals(c.Id, credId, StringComparison.OrdinalIgnoreCase));
            list.RemoveAll(c => string.Equals(c.Id, credId, StringComparison.OrdinalIgnoreCase));
            if (target != null && target.Active)
            {
                var next = list.Find(c => string.Equals(c.ProviderId, target.ProviderId, StringComparison.OrdinalIgnoreCase));
                if (next != null) next.Active = true;
            }
            SaveCredentials(list);
        }

        public static string GetAccountHome(string providerId, string accountId)
        {
            string dir = Path.Combine(AppPaths.AccountsDir, SanitizeName(providerId), SanitizeName(accountId));
            Directory.CreateDirectory(dir);
            // Share instructions & skills from primary home so secondary accounts inherit user rules
            try
            {
                string primary = Path.Combine(AppPaths.UserHome, "." + SanitizeName(providerId));
                if (Directory.Exists(primary))
                {
                    foreach (var fname in new[] { "CLAUDE.md", "AGENTS.md", "settings.json", "config.toml" })
                    {
                        string src = Path.Combine(primary, fname);
                        string dst = Path.Combine(dir, fname);
                        if (File.Exists(src) && !File.Exists(dst)) File.Copy(src, dst, false);
                    }
                    string srcSkills = Path.Combine(primary, "skills");
                    string dstSkills = Path.Combine(dir, "skills");
                    if (Directory.Exists(srcSkills) && !Directory.Exists(dstSkills))
                        CopyDirectory(srcSkills, dstSkills);
                }
            }
            catch { }
            return dir;
        }

        private static void CopyDirectory(string sourceDir, string targetDir)
        {
            Directory.CreateDirectory(targetDir);
            foreach (var file in Directory.GetFiles(sourceDir))
                File.Copy(file, Path.Combine(targetDir, Path.GetFileName(file)), true);
            foreach (var sub in Directory.GetDirectories(sourceDir))
                CopyDirectory(sub, Path.Combine(targetDir, Path.GetFileName(sub)));
        }

        private static string SanitizeName(string s)
        {
            var sb = new StringBuilder();
            foreach (char ch in s ?? "default")
            {
                if (char.IsLetterOrDigit(ch) || ch == '-' || ch == '_') sb.Append(ch);
                else sb.Append('_');
            }
            return sb.Length > 0 ? sb.ToString() : "default";
        }

        public static string CacheFile(string key)
        {
            return Path.Combine(AppPaths.CacheDir, SanitizeName(key) + ".json");
        }

        public static void SaveCache(string key, Dictionary<string, object> payload)
        {
            try
            {
                AppPaths.EnsureDirs();
                WriteAllTextAtomic(CacheFile(key), JsonHelper.Serialize(payload));
            }
            catch { }
        }

        public static Dictionary<string, object> LoadCache(string key)
        {
            try
            {
                string path = CacheFile(key);
                if (!File.Exists(path)) return null;
                return JsonHelper.ParseDict(File.ReadAllText(path, Encoding.UTF8));
            }
            catch
            {
                return null;
            }
        }

        private static string SnapshotPath
        {
            get { return Path.Combine(AppPaths.CacheDir, "last-snapshot.json"); }
        }

        public static void SaveSnapshot(List<AgentRecord> records)
        {
            try
            {
                AppPaths.EnsureDirs();
                var slim = new List<AgentRecord>();
                foreach (var r in (records ?? new List<AgentRecord>()))
                {
                    if (r == null) continue;
                    slim.Add(new AgentRecord
                    {
                        Id = r.Id,
                        Name = r.Name,
                        IconId = r.IconId,
                        LineId = r.LineId,
                        TierLabel = r.TierLabel,
                        Ready = r.Ready,
                        UsageStatusText = r.UsageStatusText,
                        AuthHelpText = r.AuthHelpText,
                        Limits = r.Limits ?? new List<LimitWindow>(),
                        LimitsStale = true,
                        LimitsFetchedAtMs = r.LimitsFetchedAtMs,
                        ResetCredits = r.ResetCredits,
                        Balance = r.Balance,
                        Spend = r.Spend,
                        LocalModel = r.LocalModel,
                        HasLocalStats = r.HasLocalStats,
                        HasPromptStats = r.HasPromptStats,
                        Scope = r.Scope,
                        SyncDeviceCount = r.SyncDeviceCount,
                        TodayPrompts = r.TodayPrompts,
                        TodaySessions = r.TodaySessions,
                        TodayTotalTokens = r.TodayTotalTokens,
                        RecentDays = r.RecentDays ?? new List<DayTokens>(),
                        Account = r.Account == null ? null : new AccountEntry
                        {
                            Id = r.Account.Id,
                            Label = r.Account.Label,
                            Email = r.Account.Email,
                            Plan = r.Account.Plan,
                            Active = r.Account.Active,
                            Primary = r.Account.Primary
                        }
                    });
                }
                WriteAllTextAtomic(SnapshotPath, JsonHelper.Serialize(slim));
            }
            catch { }
        }

        public static List<AgentRecord> LoadSnapshot()
        {
            try
            {
                if (!File.Exists(SnapshotPath)) return new List<AgentRecord>();
                var list = JsonHelper.Deserialize<List<AgentRecord>>(File.ReadAllText(SnapshotPath, Encoding.UTF8));
                return list ?? new List<AgentRecord>();
            }
            catch
            {
                return new List<AgentRecord>();
            }
        }

        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string RunValueName = "AgentsPlugin";

        public static bool IsAutoStartEnabled()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(RunKey, false))
                {
                    return k != null && k.GetValue(RunValueName) != null;
                }
            }
            catch { return false; }
        }

        public static void SetAutoStart(bool enable)
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(RunKey, true))
                {
                    if (k == null) return;
                    if (enable)
                    {
                        string exe = Process.GetCurrentProcess().MainModule.FileName;
                        k.SetValue(RunValueName, "\"" + exe + "\"");
                    }
                    else
                    {
                        k.DeleteValue(RunValueName, false);
                    }
                }
            }
            catch { }
        }
    }

    public static class AgentsInstructionsManager
    {
        private const string HeaderComment =
            "<!-- Your instructions for every coding agent. Agents links this file into each agent harness " +
            "(Claude Code, Codex, Pi, OpenCode, Antigravity, Copilot), so what you write here applies to all of them. -->";

        public static string CanonicalPath
        {
            get { return Path.Combine(AppPaths.UserHome, ".agents", "AGENTS.md"); }
        }

        public static List<string> SyncAndEnsure()
        {
            var linked = new List<string>();
            string canonicalDir = Path.GetDirectoryName(CanonicalPath);
            Directory.CreateDirectory(canonicalDir);

            if (!File.Exists(CanonicalPath) || string.IsNullOrWhiteSpace(File.ReadAllText(CanonicalPath)))
            {
                File.WriteAllText(CanonicalPath, HeaderComment + Environment.NewLine + Environment.NewLine, Encoding.UTF8);
            }

            string content = File.ReadAllText(CanonicalPath, Encoding.UTF8);
            var targets = new[]
            {
                Path.Combine(AppPaths.UserHome, ".claude", "CLAUDE.md"),
                Path.Combine(AppPaths.UserHome, ".codex", "AGENTS.md"),
                Path.Combine(AppPaths.UserHome, ".gemini", "config", "AGENTS.md"),
                Path.Combine(AppPaths.UserHome, ".gemini", "AGENTS.md"),
                Path.Combine(AppPaths.UserHome, ".config", "opencode", "AGENTS.md"),
                Path.Combine(AppPaths.UserHome, ".copilot", "copilot-instructions.md"),
                Path.Combine(AppPaths.UserHome, ".pi", "agent", "AGENTS.md"),
                Path.Combine(AppPaths.UserHome, ".qwen", "AGENTS.md"),
                Path.Combine(AppPaths.UserHome, ".grok", "AGENTS.md"),
                Path.Combine(AppPaths.UserHome, ".minimax", "AGENTS.md")
            };

            foreach (var target in targets)
            {
                try
                {
                    string parent = Path.GetDirectoryName(target);
                    if (!Directory.Exists(parent)) continue;

                    if (File.Exists(target))
                    {
                        string existing = File.ReadAllText(target, Encoding.UTF8);
                        if (string.Equals(existing, content, StringComparison.Ordinal))
                        {
                            linked.Add(target);
                            continue;
                        }
                        if (!string.IsNullOrWhiteSpace(existing) && existing.Trim() != HeaderComment)
                        {
                            string bak = target + ".bak";
                            if (File.Exists(bak))
                                bak = target + "." + DateTime.Now.ToString("yyyyMMddHHmmss") + ".bak";
                            File.Copy(target, bak, true);
                        }
                    }

                    File.WriteAllText(target, content, Encoding.UTF8);
                    linked.Add(target);
                }
                catch { }
            }

            // Sync Windows 11 make skills (agents-make-theme/plugin/app/game) into ~/.agents/skills & harnesses
            SyncSkills();

            return linked;
        }

        public static void SyncSkills()
        {
            try
            {
                string exeDir = Path.GetDirectoryName(Process.GetCurrentProcess().MainModule.FileName);
                string parentDir = Directory.GetParent(exeDir) != null ? Directory.GetParent(exeDir).FullName : exeDir;
                string sourceSkills = Directory.Exists(Path.Combine(exeDir, "skills"))
                    ? Path.Combine(exeDir, "skills")
                    : Path.Combine(parentDir, "skills");

                if (!Directory.Exists(sourceSkills)) return;

                var skillRoots = new[]
                {
                    Path.Combine(AppPaths.UserHome, ".agents", "skills"),
                    Path.Combine(AppPaths.UserHome, ".claude", "skills"),
                    Path.Combine(AppPaths.UserHome, ".codex", "skills"),
                    Path.Combine(AppPaths.UserHome, ".gemini", "skills"),
                    Path.Combine(AppPaths.UserHome, ".gemini", "config", "skills"),
                    Path.Combine(AppPaths.UserHome, ".config", "opencode", "skills"),
                    Path.Combine(AppPaths.UserHome, ".copilot", "skills"),
                    Path.Combine(AppPaths.UserHome, ".pi", "agent", "skills")
                };

                foreach (var root in skillRoots)
                {
                    // Create canonical ~/.agents/skills always; for harnesses, only sync if harness folder exists
                    string harnessRoot = Path.GetDirectoryName(root);
                    if (!root.Contains(".agents") && !Directory.Exists(harnessRoot)) continue;
                    Directory.CreateDirectory(root);
                    foreach (var skillDir in Directory.GetDirectories(sourceSkills))
                    {
                        string skillName = Path.GetFileName(skillDir);
                        string dst = Path.Combine(root, skillName);
                        Directory.CreateDirectory(dst);
                        foreach (var f in Directory.GetFiles(skillDir))
                        {
                            File.Copy(f, Path.Combine(dst, Path.GetFileName(f)), true);
                        }
                    }
                }
            }
            catch { }
        }

        public static void OpenInEditor()
        {
            SyncAndEnsure();
            string zed = Path.Combine(AppPaths.LocalAppData, "Programs", "Zed", "Zed.exe");
            string code = Path.Combine(AppPaths.LocalAppData, "Programs", "Microsoft VS Code", "Code.exe");
            string agy = Path.Combine(AppPaths.LocalAppData, "Programs", "antigravity", "Antigravity.exe");

            string editor = File.Exists(zed) ? zed
                : File.Exists(code) ? code
                : File.Exists(agy) ? agy
                : "notepad.exe";

            try
            {
                using (Process.Start(new ProcessStartInfo
                {
                    FileName = editor,
                    Arguments = "\"" + CanonicalPath + "\"",
                    UseShellExecute = true
                })) { }
            }
            catch { }
        }
    }

    public static class Launcher
    {
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        public static string WorkDir
        {
            get
            {
                string w = Path.Combine(AppPaths.UserHome, "Work");
                return Directory.Exists(w) ? w : AppPaths.UserHome;
            }
        }

        private static IEnumerable<string> SearchDirectories()
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var dirs = new List<string>();

            Action<string> addDirs = raw =>
            {
                if (string.IsNullOrEmpty(raw)) return;
                foreach (var p in raw.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    string clean = p.Trim();
                    if (!string.IsNullOrEmpty(clean) && seen.Add(clean)) dirs.Add(clean);
                }
            };

            addDirs(Environment.GetEnvironmentVariable("PATH"));
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey("Environment", false))
                {
                    if (k != null) addDirs(Convert.ToString(k.GetValue("Path")));
                }
                using (var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager\Environment", false))
                {
                    if (k != null) addDirs(Convert.ToString(k.GetValue("Path")));
                }
            }
            catch { }

            // Standard Windows user CLI bin folders
            addDirs(Path.Combine(AppPaths.UserHome, ".local", "bin"));
            addDirs(Path.Combine(AppPaths.AppData, "npm"));
            addDirs(Path.Combine(AppPaths.LocalAppData, "Microsoft", "WinGet", "Links"));
            addDirs(Path.Combine(AppPaths.UserHome, ".claude", "bin"));
            addDirs(Path.Combine(AppPaths.UserHome, ".codex", "bin"));
            addDirs(Path.Combine(AppPaths.UserHome, ".grok", "bin"));
            addDirs(Path.Combine(AppPaths.UserHome, ".antigravity", "bin"));
            addDirs(Path.Combine(AppPaths.LocalAppData, "agy", "bin"));
            addDirs(Path.Combine(AppPaths.LocalAppData, "Programs", "antigravity", "bin"));
            addDirs(Path.Combine(AppPaths.LocalAppData, "Programs", "antigravity", "resources", "app", "bin"));
            addDirs(Path.Combine(AppPaths.LocalAppData, "Programs", "OpenCode"));
            addDirs(Path.Combine(AppPaths.LocalAppData, "Programs", "OpenCode", "bin"));
            addDirs(Path.Combine(AppPaths.LocalAppData, "cursor-agent"));
            addDirs(Path.Combine(AppPaths.LocalAppData, "GitHubCopilotCLI"));
            addDirs(Path.Combine(AppPaths.UserHome, ".kimi-code", "bin"));
            addDirs(Path.Combine(AppPaths.UserHome, ".cargo", "bin"));
            addDirs(Path.Combine(AppPaths.UserHome, ".bun", "bin"));
            addDirs(@"C:\Program Files\nodejs");

            return dirs;
        }

        public static string FindCommand(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            string[] exts = { ".exe", ".cmd", ".bat", ".ps1", "" };
            foreach (var dir in SearchDirectories())
            {
                foreach (var ext in exts)
                {
                    try
                    {
                        string candidate = Path.Combine(dir, name + ext);
                        if (File.Exists(candidate)) return candidate;
                    }
                    catch { }
                }
            }
            return null;
        }

        public static string FindDesktopApp(string providerId)
        {
            string[] candidates;
            switch ((providerId ?? "").ToLowerInvariant())
            {
                case "agy":
                case "gemini":
                    candidates = new[] { Path.Combine(AppPaths.LocalAppData, "Programs", "antigravity", "Antigravity.exe") };
                    break;
                case "claude":
                    candidates = new[]
                    {
                        Path.Combine(AppPaths.LocalAppData, "AnthropicClaude", "claude.exe"),
                        Path.Combine(AppPaths.LocalAppData, "Programs", "claude", "Claude.exe")
                    };
                    break;
                case "cursor":
                    candidates = new[] { Path.Combine(AppPaths.LocalAppData, "Programs", "cursor", "Cursor.exe") };
                    break;
                case "opencode":
                    candidates = new[] { Path.Combine(AppPaths.LocalAppData, "Programs", "OpenCode", "OpenCode.exe") };
                    break;
                case "codex":
                    candidates = new[]
                    {
                        Path.Combine(AppPaths.LocalAppData, "Programs", "ChatGPT", "ChatGPT.exe"),
                        Path.Combine(AppPaths.LocalAppData, "Programs", "OpenAI", "ChatGPT.exe")
                    };
                    break;
                case "grok":
                case "grokbot":
                    candidates = new[] { Path.Combine(AppPaths.LocalAppData, "Programs", "Grok", "Grok.exe") };
                    break;
                default:
                    return null;
            }
            foreach (var p in candidates)
            {
                if (File.Exists(p)) return p;
            }
            return null;
        }

        public static void OpenDesktopApp(string providerId, AccountEntry account = null)
        {
            string path = FindDesktopApp(providerId);
            if (path == null) return;
            try
            {
                bool secondary = account != null && !account.Primary && !string.IsNullOrEmpty(account.Id);
                if (!secondary)
                {
                    string procName = Path.GetFileNameWithoutExtension(path);
                    var procs = Process.GetProcessesByName(procName);
                    try
                    {
                        foreach (var p in procs)
                        {
                            if (p.MainWindowHandle != IntPtr.Zero)
                            {
                                ShowWindow(p.MainWindowHandle, 9); // SW_RESTORE
                                SetForegroundWindow(p.MainWindowHandle);
                                return;
                            }
                        }
                    }
                    finally
                    {
                        foreach (var p in procs)
                        {
                            try { p.Dispose(); } catch { }
                        }
                    }
                    using (Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true })) { }
                }
                else
                {
                    // Isolated --user-data-dir for secondary Claude/Codex accounts.
                    string profileDir = Path.Combine(AppPaths.AccountsDir, SanitizeFilePart(providerId), ".desktop", SanitizeFilePart(account.Id));
                    Directory.CreateDirectory(profileDir);
                    var psi = new ProcessStartInfo
                    {
                        FileName = path,
                        Arguments = "--user-data-dir=\"" + profileDir + "\"",
                        UseShellExecute = false
                    };
                    if (string.Equals(providerId, "codex", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(account.HomeDir))
                        psi.EnvironmentVariables["CODEX_HOME"] = account.HomeDir;
                    using (Process.Start(psi)) { }
                }
            }
            catch { }
        }

        private static string SanitizeFilePart(string s)
        {
            var sb = new StringBuilder();
            foreach (char ch in (s ?? "default"))
            {
                if (char.IsLetterOrDigit(ch) || ch == '-' || ch == '_') sb.Append(ch);
                else sb.Append('_');
            }
            return sb.Length > 0 ? sb.ToString() : "default";
        }

        private static bool IsSafeHttpUrl(string url)
        {
            Uri uri;
            return !string.IsNullOrWhiteSpace(url)
                && Uri.TryCreate(url.Trim(), UriKind.Absolute, out uri)
                && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
        }

        public static bool IsSafeIdentifier(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return false;
            foreach (char ch in s)
            {
                if (!(char.IsLetterOrDigit(ch) || ch == '-' || ch == '_' || ch == '.'))
                    return false;
            }
            return true;
        }

        public static bool IsSafeModelTarget(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return false;
            foreach (char ch in s)
            {
                if (!(char.IsLetterOrDigit(ch) || ch == '-' || ch == '_' || ch == '.' || ch == ':' || ch == '/'))
                    return false;
            }
            return true;
        }

        public static void LaunchPrivateBrowser(string url)
        {
            if (!IsSafeHttpUrl(url)) return;
            string safeUrl = new Uri(url.Trim()).AbsoluteUri;
            try
            {
                string edge = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Microsoft", "Edge", "Application", "msedge.exe");
                string chrome = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Google", "Chrome", "Application", "chrome.exe");
                if (File.Exists(edge))
                {
                    using (Process.Start(new ProcessStartInfo { FileName = edge, Arguments = "--inprivate \"" + safeUrl + "\"", UseShellExecute = true })) { }
                }
                else if (File.Exists(chrome))
                {
                    using (Process.Start(new ProcessStartInfo { FileName = chrome, Arguments = "--incognito \"" + safeUrl + "\"", UseShellExecute = true })) { }
                }
                else
                {
                    OpenUrl(safeUrl);
                }
            }
            catch { OpenUrl(safeUrl); }
        }

        public static void ControlLocalModel(string target, bool start)
        {
            if (string.IsNullOrEmpty(target) || target.StartsWith("lmstudio/", StringComparison.OrdinalIgnoreCase)) return;
            if (!IsSafeModelTarget(target)) return;
            try
            {
                string ollama = FindCommand("ollama");
                if (ollama == null) return;
                string args = start ? "run \"" + target + "\" \"\"" : "stop \"" + target + "\"";
                using (Process.Start(new ProcessStartInfo
                {
                    FileName = ollama,
                    Arguments = args,
                    UseShellExecute = false,
                    CreateNoWindow = true
                })) { }
            }
            catch { }
        }

        public static void LaunchAgentTerminal(string providerId, AccountEntry account = null, string prompt = null, string localModelTarget = null, bool loginMode = false)
        {
            var def = ProviderCatalog.Find(providerId);
            CustomAgentDef custom = null;
            if (def == null && !string.IsNullOrEmpty(providerId) && providerId.StartsWith("custom:", StringComparison.OrdinalIgnoreCase))
            {
                string cId = providerId.Substring("custom:".Length);
                var st = AppStorage.LoadSettings();
                custom = st.CustomAgents != null
                    ? st.CustomAgents.Find(x => string.Equals(x.Id, cId, StringComparison.OrdinalIgnoreCase))
                    : null;
                if (custom == null) return;
            }
            string rawCmd = !string.IsNullOrEmpty(localModelTarget)
                ? "opencode"
                : (custom != null ? custom.Cmd : (def != null && !string.IsNullOrEmpty(def.HarnessCmd) ? def.HarnessCmd : providerId));
            string cmd = IsSafeIdentifier(rawCmd) ? rawCmd : "";
            if (string.IsNullOrEmpty(cmd)) return;
            if (!string.IsNullOrEmpty(localModelTarget) && !IsSafeModelTarget(localModelTarget))
                localModelTarget = null;

            var sb = new StringBuilder();
            sb.AppendLine("$ErrorActionPreference = 'Continue'");
            sb.AppendLine("Set-Location '" + EscapePs(WorkDir) + "'");

            if (account != null && !string.IsNullOrEmpty(account.HomeDir))
            {
                if (providerId == "claude") sb.AppendLine("$env:CLAUDE_CONFIG_DIR = '" + EscapePs(account.HomeDir) + "'");
                else if (providerId == "codex") sb.AppendLine("$env:CODEX_HOME = '" + EscapePs(account.HomeDir) + "'");
                else if (providerId == "grok") sb.AppendLine("$env:GROK_HOME = '" + EscapePs(account.HomeDir) + "'");
            }

            var creds = AppStorage.LoadCredentials();
            var matchCred = creds.Find(c =>
                string.Equals(c.ProviderId, providerId, StringComparison.OrdinalIgnoreCase) &&
                (account == null || string.Equals(c.Id, account.Id, StringComparison.OrdinalIgnoreCase)));
            string secretEnvName = null;
            string secretEnvValue = null;
            if (matchCred != null && !string.IsNullOrEmpty(matchCred.ApiKey) && def != null && IsSafeIdentifier(def.EnvVarName))
            {
                // Pass API key via process environment instead of embedding it inside -EncodedCommand.
                secretEnvName = def.EnvVarName;
                secretEnvValue = matchCred.ApiKey;
            }

            // Helper inside terminal to refresh PATH after installing a CLI
            sb.AppendLine("function Refresh-AgentPath {");
            sb.AppendLine("  $machine = [Environment]::GetEnvironmentVariable('Path','Machine')");
            sb.AppendLine("  $user = [Environment]::GetEnvironmentVariable('Path','User')");
            sb.AppendLine("  $extra = @(\"$env:USERPROFILE\\.local\\bin\", \"$env:APPDATA\\npm\", \"$env:LOCALAPPDATA\\Microsoft\\WinGet\\Links\", \"$env:LOCALAPPDATA\\agy\\bin\", \"$env:USERPROFILE\\.antigravity\\bin\", \"$env:LOCALAPPDATA\\GitHubCopilotCLI\", \"$env:LOCALAPPDATA\\Programs\\OpenCode\", \"$env:LOCALAPPDATA\\Programs\\OpenCode\\bin\", \"$env:USERPROFILE\\.claude\\bin\", \"$env:USERPROFILE\\.codex\\bin\", \"$env:USERPROFILE\\.grok\\bin\", \"$env:LOCALAPPDATA\\cursor-agent\", \"$env:USERPROFILE\\.kimi-code\\bin\", \"C:\\Program Files\\nodejs\") -join ';'");
            sb.AppendLine("  $env:PATH = \"$extra;$user;$machine;$env:PATH\"");
            sb.AppendLine("}");
            sb.AppendLine("function Test-IsAdmin {");
            sb.AppendLine("  $id = [Security.Principal.WindowsIdentity]::GetCurrent()");
            sb.AppendLine("  $p = New-Object Security.Principal.WindowsPrincipal($id)");
            sb.AppendLine("  return $p.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)");
            sb.AppendLine("}");
            sb.AppendLine("function Get-CliCandidatePaths([string]$CmdName) {");
            sb.AppendLine("  $dirs = @(\"$env:USERPROFILE\\.local\\bin\", \"$env:APPDATA\\npm\", \"$env:LOCALAPPDATA\\agy\\bin\", \"$env:USERPROFILE\\.antigravity\\bin\", \"$env:LOCALAPPDATA\\GitHubCopilotCLI\", \"$env:LOCALAPPDATA\\Programs\\OpenCode\", \"$env:LOCALAPPDATA\\Programs\\OpenCode\\bin\", \"$env:USERPROFILE\\.claude\\bin\", \"$env:USERPROFILE\\.codex\\bin\", \"$env:USERPROFILE\\.grok\\bin\", \"$env:LOCALAPPDATA\\cursor-agent\", \"$env:USERPROFILE\\.kimi-code\\bin\")");
            sb.AppendLine("  $found = @()");
            sb.AppendLine("  foreach ($d in $dirs) { foreach ($e in @('.exe','.cmd','.bat','.ps1')) { $p = Join-Path $d ($CmdName + $e); if (Test-Path -LiteralPath $p) { $found += $p } } }");
            sb.AppendLine("  $gc = Get-Command $CmdName -ErrorAction SilentlyContinue");
            sb.AppendLine("  if ($gc -and $gc.Source -and (Test-Path -LiteralPath $gc.Source) -and ($found -notcontains $gc.Source)) { $found += $gc.Source }");
            sb.AppendLine("  return $found");
            sb.AppendLine("}");
            sb.AppendLine("function Clear-StaleCliArtifacts([string]$ProvId) {");
            sb.AppendLine("  if ($ProvId -eq 'codex') {");
            sb.AppendLine("    $lk = Join-Path $env:USERPROFILE '.codex\\packages\\standalone\\install.lock'");
            sb.AppendLine("    if (Test-Path -LiteralPath $lk) { Remove-Item -Force -ErrorAction SilentlyContinue -LiteralPath $lk }");
            sb.AppendLine("  } elseif ($ProvId -eq 'claude') {");
            sb.AppendLine("    $dl = Join-Path $env:USERPROFILE '.claude\\downloads'");
            sb.AppendLine("    if (Test-Path -LiteralPath $dl) { Get-ChildItem -LiteralPath $dl -File -ErrorAction SilentlyContinue | Where-Object { $_.Extension -in @('.exe','.part','.tmp') } | Remove-Item -Force -ErrorAction SilentlyContinue }");
            sb.AppendLine("  }");
            sb.AppendLine("  foreach ($d in @(\"$env:USERPROFILE\\.grok\\bin\", \"$env:USERPROFILE\\.local\\bin\", \"$env:USERPROFILE\\.kimi-code\\bin\")) {");
            sb.AppendLine("    if (Test-Path -LiteralPath $d) { Get-ChildItem -LiteralPath $d -File -ErrorAction SilentlyContinue | Where-Object { $_.Extension -in @('.part','.tmp') } | Remove-Item -Force -ErrorAction SilentlyContinue }");
            sb.AppendLine("  }");
            sb.AppendLine("}");
            sb.AppendLine("function Test-AgentCliHealthy([string]$CmdName) {");
            sb.AppendLine("  $gc = Get-Command $CmdName -ErrorAction SilentlyContinue");
            sb.AppendLine("  if (-not $gc -or -not $gc.Source -or -not (Test-Path -LiteralPath $gc.Source)) { return $false }");
            sb.AppendLine("  $src = $gc.Source");
            sb.AppendLine("  $fi = Get-Item -LiteralPath $src -ErrorAction SilentlyContinue");
            sb.AppendLine("  if (-not $fi -or $fi.Length -le 0) { return $false }");
            sb.AppendLine("  $ext = [IO.Path]::GetExtension($src).ToLowerInvariant()");
            sb.AppendLine("  if ($ext -eq '.exe') {");
            sb.AppendLine("    try {");
            sb.AppendLine("      $fs = [IO.File]::OpenRead($src)");
            sb.AppendLine("      $b = New-Object byte[] 2");
            sb.AppendLine("      $read = $fs.Read($b, 0, 2); $fs.Close()");
            sb.AppendLine("      if ($read -lt 2 -or $b[0] -ne 0x4D -or $b[1] -ne 0x5A) { return $false }");
            sb.AppendLine("    } catch { return $false }");
            sb.AppendLine("  }");
            sb.AppendLine("  try {");
            sb.AppendLine("    $psi = New-Object System.Diagnostics.ProcessStartInfo");
            sb.AppendLine("    if ($ext -in @('.cmd','.bat')) { $psi.FileName = 'cmd.exe'; $psi.Arguments = '/c \"\"' + $src + '\" --version\"' }");
            sb.AppendLine("    elseif ($ext -eq '.ps1') { $psi.FileName = 'powershell.exe'; $psi.Arguments = '-NoProfile -ExecutionPolicy Bypass -File \"' + $src + '\" --version' }");
            sb.AppendLine("    else { $psi.FileName = $src; $psi.Arguments = '--version' }");
            sb.AppendLine("    $psi.UseShellExecute = $false; $psi.RedirectStandardOutput = $true; $psi.RedirectStandardError = $true; $psi.CreateNoWindow = $true");
            sb.AppendLine("    $p = [System.Diagnostics.Process]::Start($psi)");
            sb.AppendLine("    if (-not $p) { return $false }");
            sb.AppendLine("    $ot = $p.StandardOutput.ReadToEndAsync(); $et = $p.StandardError.ReadToEndAsync()");
            sb.AppendLine("    if (-not $p.WaitForExit(15000)) { try { $p.Kill() } catch {}; return $true }");
            sb.AppendLine("    $outText = ($ot.GetAwaiter().GetResult() + ' ' + $et.GetAwaiter().GetResult()).Trim()");
            sb.AppendLine("    return ($p.ExitCode -eq 0 -or $outText.Length -gt 0)");
            sb.AppendLine("  } catch { return $false }");
            sb.AppendLine("}");
            sb.AppendLine("function Invoke-ElevatedInstall([string]$InstallScript) {");
            sb.AppendLine("  $innerB64 = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($InstallScript))");
            sb.AppendLine("  $elevCmd = \"try { `$s = [Text.Encoding]::Unicode.GetString([Convert]::FromBase64String('$innerB64')); Invoke-Expression `$s } catch { Write-Host `\"Error: `$_`\" -ForegroundColor Red; Read-Host 'Press Enter to close'; exit 1 }\"");
            sb.AppendLine("  $enc = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($elevCmd))");
            sb.AppendLine("  Write-Host 'Requesting Administrator permission (Windows UAC prompt)...' -ForegroundColor Yellow");
            sb.AppendLine("  try {");
            sb.AppendLine("    $proc = Start-Process -FilePath 'powershell.exe' -Verb RunAs -Wait -PassThru -ArgumentList '-NoLogo','-ExecutionPolicy','Bypass','-EncodedCommand',$enc");
            sb.AppendLine("    if ($proc.ExitCode -eq 0) { Write-Host 'Elevated install finished.' -ForegroundColor Green }");
            sb.AppendLine("    else { Write-Host \"Elevated install exited with code $($proc.ExitCode).\" -ForegroundColor Red }");
            sb.AppendLine("  } catch [System.ComponentModel.Win32Exception] {");
            sb.AppendLine("    Write-Host 'Administrator prompt was cancelled. Continuing without elevation.' -ForegroundColor Yellow");
            sb.AppendLine("  } catch {");
            sb.AppendLine("    Write-Host \"Elevation error: $_\" -ForegroundColor Red");
            sb.AppendLine("  }");
            sb.AppendLine("}");
            sb.AppendLine("Refresh-AgentPath");

            string installPs = custom != null ? (custom.InstallPs ?? "") : (def != null ? def.WindowsInstallPs : "");
            string displayName = custom != null ? custom.Name : (def != null ? def.Name : cmd);

            // Auto-install missing or corrupted CLI (atomic: pre-clean stale temp/lock, verify health, rollback new broken files)
            sb.AppendLine("$cliHealthy = Test-AgentCliHealthy '" + EscapePs(cmd) + "'");
            sb.AppendLine("if (-not $cliHealthy) {");
            sb.AppendLine("  $existingBroken = Get-Command '" + EscapePs(cmd) + "' -ErrorAction SilentlyContinue");
            sb.AppendLine("  if ($existingBroken -and $existingBroken.Source) {");
            sb.AppendLine("    Write-Host \"Found incomplete or broken `" + EscapePs(cmd) + "` at $($existingBroken.Source).\" -ForegroundColor Yellow");
            sb.AppendLine("    $bFi = Get-Item -LiteralPath $existingBroken.Source -ErrorAction SilentlyContinue");
            sb.AppendLine("    if ($bFi -and $bFi.Length -eq 0) { Remove-Item -Force -ErrorAction SilentlyContinue -LiteralPath $existingBroken.Source }");
            sb.AppendLine("  }");
            if (!string.IsNullOrEmpty(installPs))
            {
                sb.AppendLine("  $provId = '" + EscapePs(providerId ?? "") + "'");
                sb.AppendLine("  $prePaths = Get-CliCandidatePaths '" + EscapePs(cmd) + "'");
                sb.AppendLine("  Clear-StaleCliArtifacts $provId");
                sb.AppendLine("  Write-Host 'Installing " + EscapePs(displayName) + " CLI (`" + EscapePs(cmd) + "`)...' -ForegroundColor Cyan");
                sb.AppendLine("  Write-Host 'Large download (~100-250 MB). The vendor installer may stay quiet for 1-3 minutes while downloading. Please keep this window open.' -ForegroundColor DarkGray");
                sb.AppendLine("  $needElevation = $false");
                sb.AppendLine("  $installScript = '" + EscapePs(installPs) + "'");
                sb.AppendLine("  $global:LASTEXITCODE = 0");
                sb.AppendLine("  try {");
                sb.AppendLine("    Invoke-Expression $installScript");
                sb.AppendLine("    if ($LASTEXITCODE -and $LASTEXITCODE -ne 0) {");
                sb.AppendLine("      Write-Host \"Installer exited with code $LASTEXITCODE.\" -ForegroundColor Yellow");
                sb.AppendLine("    }");
                sb.AppendLine("  } catch {");
                sb.AppendLine("    $msg = \"$($_)\"");
                sb.AppendLine("    Write-Host \"Install error: $msg\" -ForegroundColor Yellow");
                sb.AppendLine("    if ($msg -match 'access|denied|permission|admin|elevat|unauthorized|EACCES|EPERM') { $needElevation = $true }");
                sb.AppendLine("  }");
                sb.AppendLine("  Refresh-AgentPath");
                sb.AppendLine("  $cliHealthy = Test-AgentCliHealthy '" + EscapePs(cmd) + "'");
                sb.AppendLine("  if (-not $cliHealthy -and -not (Test-IsAdmin) -and $needElevation) {");
                sb.AppendLine("    Clear-StaleCliArtifacts $provId");
                sb.AppendLine("    Invoke-ElevatedInstall $installScript");
                sb.AppendLine("    Refresh-AgentPath");
                sb.AppendLine("    $cliHealthy = Test-AgentCliHealthy '" + EscapePs(cmd) + "'");
                sb.AppendLine("  }");
                sb.AppendLine("  if (-not $cliHealthy) {");
                sb.AppendLine("    $postPaths = Get-CliCandidatePaths '" + EscapePs(cmd) + "'");
                sb.AppendLine("    $rolledBack = 0");
                sb.AppendLine("    foreach ($np in $postPaths) { if ($prePaths -notcontains $np) { Remove-Item -Force -ErrorAction SilentlyContinue -LiteralPath $np; $rolledBack++ } }");
                sb.AppendLine("    Clear-StaleCliArtifacts $provId");
                sb.AppendLine("    if ($rolledBack -gt 0) { Write-Host 'Rolled back incomplete install files. Nothing half-installed was kept.' -ForegroundColor Yellow }");
                sb.AppendLine("    Write-Host '`n" + EscapePs(displayName) + " CLI (`" + EscapePs(cmd) + "`) install did not complete cleanly.' -ForegroundColor Yellow");
                sb.AppendLine("    if (-not (Test-IsAdmin)) {");
                sb.AppendLine("      $ans = Read-Host 'Retry clean install as Administrator (Windows UAC prompt)? [y/N]'");
                sb.AppendLine("      if ($ans -match '^[Yy]') { Clear-StaleCliArtifacts $provId; Invoke-ElevatedInstall $installScript; Refresh-AgentPath; $cliHealthy = Test-AgentCliHealthy '" + EscapePs(cmd) + "' }");
                sb.AppendLine("    }");
                sb.AppendLine("  } else {");
                sb.AppendLine("    Write-Host '" + EscapePs(displayName) + " CLI verified and ready.' -ForegroundColor Green");
                sb.AppendLine("  }");
            }
            sb.AppendLine("}");

            sb.AppendLine("if ($cliHealthy) {");
            if (loginMode && def != null && !string.IsNullOrEmpty(def.LoginCmdHint))
            {
                sb.AppendLine("  Write-Host 'Signing in to " + EscapePs(displayName) + "...' -ForegroundColor Cyan");
                sb.AppendLine("  " + def.LoginCmdHint);
            }
            else
            {
                string cliArgs = BuildCliArgs(providerId, cmd, prompt, localModelTarget);
                sb.AppendLine("  & '" + EscapePs(cmd) + "'" + (string.IsNullOrEmpty(cliArgs) ? "" : " " + cliArgs));
            }
            sb.AppendLine("} else {");
            sb.AppendLine("  Write-Host '`" + EscapePs(cmd) + "` CLI was not found on PATH.' -ForegroundColor Yellow");
            if (!string.IsNullOrEmpty(installPs))
                sb.AppendLine("  Write-Host 'Install command: " + EscapePs(installPs) + "' -ForegroundColor DarkCyan");
            sb.AppendLine("  Read-Host 'Press Enter to close'");
            sb.AppendLine("}");

            // Encode as UTF-16LE Base64 so Windows Terminal (wt.exe) NEVER splits semicolons or quotes
            string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(sb.ToString()));
            string wt = FindCommand("wt");
            string shell = FindCommand("pwsh") ?? "powershell.exe";
            string psArgs = "-NoLogo -NoExit -ExecutionPolicy Bypass -EncodedCommand " + encoded;

            try
            {
                if (!string.IsNullOrEmpty(secretEnvName))
                {
                    // Launch shell directly so secrets travel via ProcessStartInfo.EnvironmentVariables (never CLI args).
                    var psi = new ProcessStartInfo
                    {
                        FileName = shell,
                        Arguments = psArgs,
                        WorkingDirectory = WorkDir,
                        UseShellExecute = false
                    };
                    psi.EnvironmentVariables[secretEnvName] = secretEnvValue;
                    using (Process.Start(psi)) { }
                }
                else if (wt != null)
                {
                    using (Process.Start(new ProcessStartInfo
                    {
                        FileName = wt,
                        Arguments = "-d \"" + WorkDir + "\" \"" + shell + "\" " + psArgs,
                        UseShellExecute = true
                    })) { }
                }
                else
                {
                    using (Process.Start(new ProcessStartInfo
                    {
                        FileName = shell,
                        Arguments = psArgs,
                        WorkingDirectory = WorkDir,
                        UseShellExecute = true
                    })) { }
                }
            }
            catch { }
        }

        public static bool CanUninstallCli(string providerId)
        {
            var def = ProviderCatalog.Find(providerId);
            if (def == null || string.IsNullOrEmpty(def.HarnessCmd) || string.IsNullOrEmpty(def.WindowsUninstallPs))
                return false;
            return FindCommand(def.HarnessCmd) != null;
        }

        public static void UninstallAgentCli(string providerId)
        {
            var def = ProviderCatalog.Find(providerId);
            if (def == null || string.IsNullOrEmpty(def.HarnessCmd) || string.IsNullOrEmpty(def.WindowsUninstallPs))
                return;
            string cmd = IsSafeIdentifier(def.HarnessCmd) ? def.HarnessCmd : "";
            if (string.IsNullOrEmpty(cmd)) return;

            var sb = new StringBuilder();
            sb.AppendLine("$ErrorActionPreference = 'Continue'");
            sb.AppendLine("Write-Host 'Uninstalling " + EscapePs(def.Name) + " CLI (`" + EscapePs(cmd) + "`)...' -ForegroundColor Cyan");
            sb.AppendLine("Write-Host 'Note: Your conversation history and transcripts are NOT deleted.' -ForegroundColor DarkGray");
            sb.AppendLine("try {");
            sb.AppendLine("  " + def.WindowsUninstallPs);
            sb.AppendLine("} catch {");
            sb.AppendLine("  Write-Host \"Uninstall error: $_\" -ForegroundColor Yellow");
            sb.AppendLine("}");
            if (string.Equals(providerId, "codex", StringComparison.OrdinalIgnoreCase))
                sb.AppendLine("Remove-Item -Force -ErrorAction SilentlyContinue \"$env:USERPROFILE\\.codex\\packages\\standalone\\install.lock\"");
            else if (string.Equals(providerId, "claude", StringComparison.OrdinalIgnoreCase))
                sb.AppendLine("if (Test-Path \"$env:USERPROFILE\\.claude\\downloads\") { Get-ChildItem \"$env:USERPROFILE\\.claude\\downloads\" -File -ErrorAction SilentlyContinue | Where-Object { $_.Extension -in @('.exe','.part','.tmp') } | Remove-Item -Force -ErrorAction SilentlyContinue }");
            sb.AppendLine("$env:PATH = @(\"$env:USERPROFILE\\.local\\bin\", \"$env:APPDATA\\npm\", \"$env:LOCALAPPDATA\\Microsoft\\WinGet\\Links\", \"$env:LOCALAPPDATA\\agy\\bin\", \"$env:USERPROFILE\\.antigravity\\bin\", \"$env:LOCALAPPDATA\\GitHubCopilotCLI\", \"$env:LOCALAPPDATA\\Programs\\OpenCode\", \"$env:LOCALAPPDATA\\Programs\\OpenCode\\bin\", \"$env:USERPROFILE\\.claude\\bin\", \"$env:USERPROFILE\\.codex\\bin\", \"$env:USERPROFILE\\.grok\\bin\", \"$env:LOCALAPPDATA\\cursor-agent\", \"$env:USERPROFILE\\.kimi-code\\bin\", [Environment]::GetEnvironmentVariable('Path','User'), [Environment]::GetEnvironmentVariable('Path','Machine'), $env:PATH) -join ';'");
            sb.AppendLine("$remain = Get-Command '" + EscapePs(cmd) + "' -ErrorAction SilentlyContinue");
            sb.AppendLine("if ($remain -and ($remain.Source -like 'C:\\Program Files*')) {");
            sb.AppendLine("  Write-Host \"Remaining system copy found at $($remain.Source). Requesting Administrator (UAC)...\" -ForegroundColor Yellow");
            sb.AppendLine("  $elev = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes('" + EscapePs(def.WindowsUninstallPs) + "'))");
            sb.AppendLine("  try { Start-Process -FilePath 'powershell.exe' -Verb RunAs -Wait -ArgumentList '-NoLogo','-ExecutionPolicy','Bypass','-EncodedCommand',$elev } catch { Write-Host 'Cancelled.' -ForegroundColor Yellow }");
            sb.AppendLine("}");
            sb.AppendLine("Write-Host 'Done. You can close this window.' -ForegroundColor Green");

            string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(sb.ToString()));
            string wt = FindCommand("wt");
            string shell = FindCommand("pwsh") ?? "powershell.exe";
            string psArgs = "-NoLogo -NoExit -ExecutionPolicy Bypass -EncodedCommand " + encoded;
            try
            {
                if (wt != null)
                {
                    using (Process.Start(new ProcessStartInfo { FileName = wt, Arguments = "\"" + shell + "\" " + psArgs, UseShellExecute = true })) { }
                }
                else
                {
                    using (Process.Start(new ProcessStartInfo { FileName = shell, Arguments = psArgs, UseShellExecute = true })) { }
                }
            }
            catch { }
        }

        public static bool LaunchMakePrompt(string kind, string providerId = null, AccountEntry account = null, string localModelTarget = null)
        {
            string prompt;
            switch (kind)
            {
                case "theme":
                    prompt = "Make me a new Windows 11 theme. Ask me what look or inspiration I have in mind, then build it following the agents-make-theme skill and apply it.";
                    break;
                case "plugin":
                    prompt = "Make me a new plugin or collector for my Windows 11 Agents tray app. Ask me what I'd like it to track or do, then build it following the agents-make-plugin skill.";
                    break;
                case "app":
                    prompt = "Make me a new lightweight native Windows 11 desktop app. Ask me what it should do, then build it following the agents-make-app skill and add a Start Menu shortcut.";
                    break;
                case "game":
                    prompt = "Make me a new single-page playable web/Three.js game. Ask me what kind of game I'd like, then build it following the agents-make-game skill and open it in the browser.";
                    break;
                default:
                    prompt = "Help me build something cool.";
                    break;
            }

            AgentsInstructionsManager.SyncAndEnsure();

            string target = providerId;
            if (string.IsNullOrEmpty(target))
            {
                var settings = AppStorage.LoadSettings();
                target = settings.DefaultAgent;
            }
            if (string.IsNullOrEmpty(target))
            {
                try { System.Windows.Clipboard.SetText(prompt); } catch { }
                return false;
            }
            LaunchAgentTerminal(target, account, prompt, localModelTarget);
            return true;
        }

        public static void OpenUrl(string url)
        {
            if (!IsSafeHttpUrl(url)) return;
            try
            {
                using (Process.Start(new ProcessStartInfo { FileName = new Uri(url.Trim()).AbsoluteUri, UseShellExecute = true })) { }
            }
            catch { }
        }

        private static string BuildCliArgs(string providerId, string cmd, string prompt, string localModelTarget)
        {
            string qPrompt = string.IsNullOrEmpty(prompt) ? "" : "'" + EscapePs(prompt) + "'";
            switch (cmd)
            {
                case "claude":
                    return string.IsNullOrEmpty(qPrompt) ? "--permission-mode auto" : "--permission-mode auto -- " + qPrompt;
                case "codex":
                    return string.IsNullOrEmpty(qPrompt) ? "--approve-for-me" : "--approve-for-me -- " + qPrompt;
                case "agy":
                    return string.IsNullOrEmpty(qPrompt) ? "--dangerously-skip-permissions" : "--dangerously-skip-permissions --prompt-interactive " + qPrompt;
                case "copilot":
                    return string.IsNullOrEmpty(qPrompt) ? "--allow-all" : "--allow-all --interactive " + qPrompt;
                case "grok":
                    return string.IsNullOrEmpty(qPrompt) ? "--permission-mode bypassPermissions" : "--permission-mode bypassPermissions -- " + qPrompt;
                case "cursor-agent":
                    return string.IsNullOrEmpty(qPrompt) ? "--yolo --trust" : "--yolo --trust agent -- " + qPrompt;
                case "opencode":
                    if (!string.IsNullOrEmpty(localModelTarget))
                        return "--model ollama/" + localModelTarget + (string.IsNullOrEmpty(qPrompt) ? "" : " --prompt " + qPrompt);
                    return string.IsNullOrEmpty(qPrompt) ? "" : "--prompt " + qPrompt;
                default:
                    return qPrompt;
            }
        }

        private static string EscapePs(string s)
        {
            return (s ?? "").Replace("'", "''");
        }
    }
}
