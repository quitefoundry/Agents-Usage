using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace AgentsPlugin
{
    public static class Collectors
    {
        private static readonly HttpClient Http;

        static Collectors()
        {
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12 | (SecurityProtocolType)3072; // TLS 1.2 + 1.3
            var handler = new HttpClientHandler
            {
                AllowAutoRedirect = false
            };
            Http = new HttpClient(handler)
            {
                Timeout = TimeSpan.FromSeconds(10)
            };
        }

        public static long NowMs()
        {
            return DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        }

        private sealed class HttpResult
        {
            public int Status;
            public string Body;
            public bool TransportError;
            public string ErrorMessage;
        }

        private const int MaxHttpBodyBytes = 4 * 1024 * 1024;
        private const long MaxDropInFileBytes = 2 * 1024 * 1024;
        private const long ProbeMinIntervalMs = 15000; // Minimum interval between remote usage probes
        private const long CliFailCooldownMs = 5L * 60 * 1000; // Pause background CLI retries for 5m after failure
        private static long _agyFailCooldownUntilMs;
        private static long _codexFailCooldownUntilMs;
        private static long _cursorFailCooldownUntilMs;
        private const double FireworksUncappedSpend = 1e9;
        private const long GrokRefreshLifetimeSec = 30L * 24 * 3600;

        public static bool IsNetworkAvailable()
        {
            try { return NetworkInterface.GetIsNetworkAvailable(); }
            catch { return true; }
        }

        private static void ApplyNoBrowserEnv(ProcessStartInfo psi)
        {
            try
            {
                psi.EnvironmentVariables["NO_OPEN_BROWSER"] = "1";
                psi.EnvironmentVariables["DISABLE_BROWSER"] = "1";
                psi.EnvironmentVariables["GH_PROMPT_DISABLED"] = "1";
                psi.EnvironmentVariables["GH_NO_UPDATE_NOTIFIER"] = "1";
            }
            catch { }
        }

        private static bool IsCliAuthOk(string exePath, string args, string homeEnvKey = null, string homeEnvVal = null)
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = exePath,
                    Arguments = args,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8
                };
                ApplyNoBrowserEnv(psi);
                if (!string.IsNullOrEmpty(homeEnvKey) && !string.IsNullOrEmpty(homeEnvVal))
                    psi.EnvironmentVariables[homeEnvKey] = homeEnvVal;
                using (var p = Process.Start(psi))
                {
                    if (p == null) return false;
                    try { p.StandardInput.Close(); } catch { }
                    var outTask = p.StandardOutput.ReadToEndAsync();
                    var errTask = p.StandardError.ReadToEndAsync();
                    if (!p.WaitForExit(5000))
                    {
                        try { p.Kill(); } catch { }
                        return false;
                    }
                    Task.WaitAll(new Task[] { outTask, errTask }, 500);
                    return p.ExitCode == 0;
                }
            }
            catch { return false; }
        }

        private static async Task<HttpResult> SendAsync(HttpMethod method, string url, Dictionary<string, string> headers = null, string jsonBody = null)
        {
            if (!IsNetworkAvailable())
                return new HttpResult { TransportError = true, ErrorMessage = "Offline." };
            Uri parsed;
            if (!Uri.TryCreate(url, UriKind.Absolute, out parsed)
                || (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps))
            {
                return new HttpResult { TransportError = true, ErrorMessage = "Blocked unsafe URL." };
            }
            try
            {
                using (var req = new HttpRequestMessage(method, parsed))
                {
                    req.Headers.TryAddWithoutValidation("User-Agent", AppInfo.UserAgent);
                    req.Headers.TryAddWithoutValidation("Accept", "application/json");
                    if (headers != null)
                    {
                        foreach (var kv in headers)
                            req.Headers.TryAddWithoutValidation(kv.Key, kv.Value);
                    }
                    if (jsonBody != null)
                    {
                        req.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");
                    }
                    using (var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false))
                    {
                        if (resp.Content.Headers.ContentLength.HasValue && resp.Content.Headers.ContentLength.Value > MaxHttpBodyBytes)
                            return new HttpResult { Status = (int)resp.StatusCode, ErrorMessage = "Response too large." };
                        using (var stream = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false))
                        using (var ms = new MemoryStream())
                        {
                            var buf = new byte[8192];
                            int read;
                            while ((read = await stream.ReadAsync(buf, 0, buf.Length).ConfigureAwait(false)) > 0)
                            {
                                if (ms.Length + read > MaxHttpBodyBytes)
                                    return new HttpResult { Status = (int)resp.StatusCode, ErrorMessage = "Response too large." };
                                ms.Write(buf, 0, read);
                            }
                            string text = Encoding.UTF8.GetString(ms.ToArray());
                            return new HttpResult { Status = (int)resp.StatusCode, Body = text };
                        }
                    }
                }
            }
            catch (TaskCanceledException)
            {
                return new HttpResult { TransportError = true, ErrorMessage = "Request timed out." };
            }
            catch (HttpRequestException ex)
            {
                return new HttpResult { TransportError = true, ErrorMessage = ex.Message };
            }
            catch (Exception ex)
            {
                return new HttpResult { TransportError = true, ErrorMessage = ex.Message };
            }
        }

        public static async Task<List<AgentRecord>> CollectAllAsync(AppSettings settings, bool force = false)
        {
            if (settings.DemoMode)
                return BuildDemoRecords();

            var creds = AppStorage.LoadCredentials();
            var tasks = new List<Task<List<AgentRecord>>>();

            // Group credentials by providerId
            var byProvider = new Dictionary<string, List<StoredCredential>>(StringComparer.OrdinalIgnoreCase);
            foreach (var c in creds)
            {
                if (!byProvider.ContainsKey(c.ProviderId))
                    byProvider[c.ProviderId] = new List<StoredCredential>();
                byProvider[c.ProviderId].Add(c);
            }

            // Collect configured accounts + auto-discovered primary homes
            tasks.Add(CollectClaudeAsync(GetList(byProvider, "claude"), force));
            tasks.Add(CollectCodexAsync(GetList(byProvider, "codex"), force));
            tasks.Add(CollectAgyAsync(GetList(byProvider, "agy"), force));
            tasks.Add(CollectCopilotAsync(GetList(byProvider, "copilot"), force));
            tasks.Add(CollectCursorAsync(GetList(byProvider, "cursor"), force));
            tasks.Add(CollectGrokAsync(GetList(byProvider, "grok"), force));
            tasks.Add(CollectOpenRouterAsync(GetList(byProvider, "openrouter"), force));
            tasks.Add(CollectDeepSeekAsync(GetList(byProvider, "deepseek"), force));
            tasks.Add(CollectFireworksAsync(GetList(byProvider, "fireworks"), force));
            tasks.Add(CollectSyntheticAsync(GetList(byProvider, "synthetic"), force));
            tasks.Add(CollectZaiAsync(GetList(byProvider, "zai"), force));
            tasks.Add(CollectMiniMaxAsync(GetList(byProvider, "minimax"), force));
            tasks.Add(CollectOllamaCloudAsync(GetList(byProvider, "ollama"), force));
            tasks.Add(CollectOpenCodeAsync(GetList(byProvider, "opencode"), GetList(byProvider, "opencode-go"), force));
            tasks.Add(CollectKimiAsync(GetList(byProvider, "kimi"), force));
            tasks.Add(CollectMuseAsync(GetList(byProvider, "muse"), force));
            tasks.Add(CollectGrokBotAsync(GetList(byProvider, "cursor"), force));
            tasks.Add(CollectKimchiAsync(GetList(byProvider, "kimchi"), force));
            tasks.Add(CollectHermesAsync());
            tasks.Add(CollectDevinAsync());
            tasks.Add(CollectVibeAsync());
            tasks.Add(CollectQwenAsync());
            tasks.Add(CollectLocalModelsAsync(GetList(byProvider, "local")));
            tasks.Add(CollectDropInPluginsAsync());

            var results = await Task.WhenAll(tasks).ConfigureAwait(false);
            var merged = new List<AgentRecord>();
            var seenLines = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var batch in results)
            {
                if (batch == null) continue;
                foreach (var rec in batch)
                {
                    if (rec != null && rec.Ready && !settings.DisabledProviders.Exists(x => string.Equals(x, rec.Id, StringComparison.OrdinalIgnoreCase)) && seenLines.Add(rec.LineId))
                    {
                        merged.Add(rec);
                        if (!string.IsNullOrEmpty(rec.Id)) seenIds.Add(rec.Id);
                    }
                }
            }

            if (settings.CustomAgents != null)
            {
                foreach (var ca in settings.CustomAgents)
                {
                    if (ca == null || string.IsNullOrWhiteSpace(ca.Id) || string.IsNullOrWhiteSpace(ca.Cmd)) continue;
                    // Skip fallback card if a drop-in JSON collector already supplies live data for this agent.
                    if (seenIds.Contains(ca.Id)) continue;
                    string lineId = "custom:" + ca.Id;
                    if (!seenLines.Add(lineId)) continue;
                    if (settings.DisabledProviders.Exists(x => string.Equals(x, lineId, StringComparison.OrdinalIgnoreCase))) continue;
                    bool installed = Launcher.FindCommand(ca.Cmd) != null;
                    merged.Add(new AgentRecord
                    {
                        Id = lineId,
                        Name = string.IsNullOrWhiteSpace(ca.Name) ? ca.Cmd : ca.Name,
                        IconId = "custom:" + (string.IsNullOrWhiteSpace(ca.Name) ? ca.Cmd : ca.Name),
                        LineId = lineId,
                        TierLabel = installed ? "CLI" : "",
                        UsageStatusText = installed ? "No usage collector" : "CLI not installed",
                        AuthHelpText = installed
                            ? "Custom CLI (`" + ca.Cmd + "`) ready to launch. Add %LOCALAPPDATA%\\Agents\\usage\\" + ca.Id + ".json to show usage bars."
                            : "Click the terminal icon to run your install command or install `" + ca.Cmd + "` on PATH.",
                        HasPromptStats = false,
                        Ready = true
                    });
                }
            }

            if (settings.SyncMode && !string.IsNullOrWhiteSpace(settings.SyncDir))
                ApplyCrossDeviceSync(settings, merged);

            return ApplyOrder(merged, AppStorage.LoadOrder());
        }

        private static string SafeId(string raw, string fallback)
        {
            var sb = new StringBuilder();
            foreach (char ch in (raw ?? ""))
            {
                if (char.IsLetterOrDigit(ch) || ch == '-' || ch == '_' || ch == '.') sb.Append(ch);
            }
            string s = sb.ToString().Trim('.');
            return string.IsNullOrEmpty(s) ? fallback : s;
        }

        private static async Task<List<AgentRecord>> CollectDropInPluginsAsync()
        {
            var outList = new List<AgentRecord>();
            try
            {
                if (!Directory.Exists(AppPaths.UsageDir)) return outList;
                foreach (var file in Directory.GetFiles(AppPaths.UsageDir, "*.json"))
                {
                    try
                    {
                        var fi = new FileInfo(file);
                        if (!fi.Exists || fi.Length > MaxDropInFileBytes) continue;
                        var d = JsonHelper.ParseDict(File.ReadAllText(file, Encoding.UTF8));
                        if (!JsonHelper.Bool(d, "ready", true)) continue;
                        string fileBase = SafeId(Path.GetFileNameWithoutExtension(file), "plugin");
                        string id = SafeId(JsonHelper.Str(d, "id", fileBase), fileBase);
                        string name = JsonHelper.Str(d, "name", id);
                        var acctDict = JsonHelper.Dict(d, "account");
                        AccountEntry acct = null;
                        if (acctDict != null)
                        {
                            acct = new AccountEntry
                            {
                                Id = SafeId(JsonHelper.Str(acctDict, "id", fileBase), fileBase),
                                Label = JsonHelper.Str(acctDict, "label"),
                                Email = JsonHelper.Str(acctDict, "email"),
                                Active = JsonHelper.Bool(acctDict, "active", true),
                                Primary = JsonHelper.Bool(acctDict, "primary", false)
                            };
                        }
                        string lineId = JsonHelper.Str(d, "lineId");
                        if (string.IsNullOrEmpty(lineId))
                            lineId = acct != null ? "plugin:" + id + ":" + acct.Id : "plugin:" + fileBase;
                        var rec = new AgentRecord
                        {
                            Id = id,
                            Name = name,
                            IconId = SafeId(JsonHelper.Str(d, "iconId", id), id),
                            LineId = lineId,
                            TierLabel = JsonHelper.Str(d, "tierLabel"),
                            Ready = true,
                            Account = acct,
                            LimitsStale = JsonHelper.Bool(d, "limitsStale", false),
                            LimitsFetchedAtMs = JsonHelper.Long(d, "limitsFetchedAtMs"),
                            UsageStatusText = JsonHelper.Str(d, "usageStatusText"),
                            AuthHelpText = JsonHelper.Str(d, "authHelpText"),
                            Scope = JsonHelper.Str(d, "scope"),
                            HasPromptStats = JsonHelper.Bool(d, "hasPromptStats", true),
                            TodayPrompts = JsonHelper.Long(d, "todayPrompts"),
                            TodaySessions = JsonHelper.Long(d, "todaySessions"),
                            TodayTotalTokens = JsonHelper.Long(d, "todayTotalTokens")
                        };
                        var lims = JsonHelper.Arr(d, "limits");
                        if (lims != null)
                        {
                            foreach (var lo in lims)
                            {
                                var ld = lo as Dictionary<string, object>;
                                if (ld == null) continue;
                                var lw = new LimitWindow
                                {
                                    Label = JsonHelper.Str(ld, "label"),
                                    Title = JsonHelper.Str(ld, "title"),
                                    Percent = Clamp01(JsonHelper.Num(ld, "percent", 0)),
                                    ResetsAt = JsonHelper.Str(ld, "resetsAt")
                                };
                                var scArr = JsonHelper.Arr(ld, "scoped");
                                if (scArr != null)
                                {
                                    foreach (var sco in scArr)
                                    {
                                        var sd = sco as Dictionary<string, object>;
                                        if (sd == null) continue;
                                        lw.Scoped.Add(new LimitWindow
                                        {
                                            Title = JsonHelper.Str(sd, "title"),
                                            Percent = Clamp01(JsonHelper.Num(sd, "percent", 0)),
                                            ResetsAt = JsonHelper.Str(sd, "resetsAt")
                                        });
                                    }
                                }
                                rec.Limits.Add(lw);
                            }
                        }
                        var bal = JsonHelper.Dict(d, "balance");
                        if (bal != null)
                        {
                            rec.Balance = new BalanceInfo
                            {
                                Remaining = JsonHelper.Num(bal, "remaining", 0),
                                Funded = JsonHelper.Num(bal, "funded", 0),
                                Currency = JsonHelper.Str(bal, "currency", "USD"),
                                Estimated = JsonHelper.Bool(bal, "estimated")
                            };
                        }
                        var rc = JsonHelper.Dict(d, "resetCredits");
                        if (rc != null)
                        {
                            int cnt = (int)JsonHelper.Long(rc, "count");
                            if (cnt > 0)
                                rec.ResetCredits = new ResetCreditsInfo { Count = cnt, ExpiresAt = JsonHelper.Str(rc, "expiresAt") };
                        }
                        var sp = JsonHelper.Dict(d, "spend");
                        if (sp != null)
                        {
                            var daysList = new List<double>();
                            var daysArr = JsonHelper.Arr(sp, "days");
                            if (daysArr != null)
                            {
                                foreach (var dv in daysArr)
                                {
                                    double v;
                                    if (double.TryParse(Convert.ToString(dv, CultureInfo.InvariantCulture), NumberStyles.Any, CultureInfo.InvariantCulture, out v))
                                        daysList.Add(v);
                                }
                            }
                            rec.Spend = new SpendInfo
                            {
                                Amount = JsonHelper.Num(sp, "amount", 0),
                                Cap = JsonHelper.Num(sp, "cap", 0),
                                Currency = JsonHelper.Str(sp, "currency", "USD"),
                                Days = daysList,
                                Estimated = JsonHelper.Bool(sp, "estimated")
                            };
                        }
                        var rdArr = JsonHelper.Arr(d, "recentDays");
                        if (rdArr != null)
                        {
                            foreach (var rdo in rdArr)
                            {
                                var rdd = rdo as Dictionary<string, object>;
                                if (rdd == null) continue;
                                string dk = JsonHelper.Str(rdd, "date");
                                long mc = JsonHelper.Long(rdd, "messageCount");
                                if (!string.IsNullOrEmpty(dk) && mc > 0)
                                    rec.RecentDays.Add(new DayTokens { Date = dk, MessageCount = mc });
                            }
                        }
                        var muDict = JsonHelper.Dict(d, "modelUsage");
                        if (muDict != null)
                        {
                            foreach (var mkv in muDict)
                            {
                                var mb = mkv.Value as Dictionary<string, object>;
                                if (mb == null) continue;
                                rec.ModelUsage[mkv.Key] = new ModelTokenBucket
                                {
                                    InputTokens = JsonHelper.Long(mb, "inputTokens"),
                                    OutputTokens = JsonHelper.Long(mb, "outputTokens"),
                                    CacheReadInputTokens = JsonHelper.Long(mb, "cacheReadInputTokens"),
                                    CacheCreationInputTokens = JsonHelper.Long(mb, "cacheCreationInputTokens")
                                };
                            }
                        }
                        outList.Add(rec);
                    }
                    catch { }
                }
            }
            catch { }
            await Task.CompletedTask;
            return outList;
        }

        private static void ApplyCrossDeviceSync(AppSettings settings, List<AgentRecord> records)
        {
            try
            {
                Directory.CreateDirectory(settings.SyncDir);
                string host = string.IsNullOrWhiteSpace(settings.SyncDeviceId) ? Environment.MachineName : settings.SyncDeviceId.Trim();
                string rawName = string.IsNullOrWhiteSpace(settings.SyncFileName) ? host + ".json" : settings.SyncFileName.Trim();
                string fileName = SafeId(Path.GetFileNameWithoutExtension(Path.GetFileName(rawName)), "device") + ".json";

                var provSnap = new Dictionary<string, object>();
                foreach (var r in records)
                {
                    if (provSnap.ContainsKey(r.Id)) continue;
                    var daysMap = new Dictionary<string, long>();
                    foreach (var d in r.RecentDays) daysMap[d.Date] = d.MessageCount;
                    provSnap[r.Id] = new Dictionary<string, object>
                    {
                        { "name", r.Name },
                        { "scope", r.Scope ?? "" },
                        { "todayPrompts", r.TodayPrompts },
                        { "todaySessions", r.TodaySessions },
                        { "todayTotalTokens", r.TodayTotalTokens },
                        { "recentDays", daysMap }
                    };
                }

                var mySnap = new Dictionary<string, object>
                {
                    { "deviceId", host },
                    { "updatedAtMs", NowMs() },
                    { "providers", provSnap }
                };
                File.WriteAllText(Path.Combine(settings.SyncDir, fileName), JsonHelper.Serialize(mySnap), Encoding.UTF8);

                var peerFiles = Directory.GetFiles(settings.SyncDir, "*.json");
                int deviceCount = 0;
                foreach (var pf in peerFiles)
                {
                    var peer = JsonHelper.ParseDict(File.ReadAllText(pf, Encoding.UTF8));
                    string peerId = JsonHelper.Str(peer, "deviceId");
                    if (string.IsNullOrEmpty(peerId)) continue;
                    deviceCount++;
                    if (string.Equals(peerId, host, StringComparison.OrdinalIgnoreCase)) continue;

                    var pMap = JsonHelper.Dict(peer, "providers");
                    if (pMap == null) continue;
                    foreach (var kv in pMap)
                    {
                        var pd = kv.Value as Dictionary<string, object>;
                        if (pd == null) continue;
                        var target = records.Find(r => string.Equals(r.Id, kv.Key, StringComparison.OrdinalIgnoreCase));
                        if (target == null) continue;

                        bool acctScoped = string.Equals(target.Scope, "account", StringComparison.OrdinalIgnoreCase)
                                       || string.Equals(JsonHelper.Str(pd, "scope"), "account", StringComparison.OrdinalIgnoreCase);

                        long pt = JsonHelper.Long(pd, "todayTotalTokens");
                        long pp = JsonHelper.Long(pd, "todayPrompts");
                        long ps = JsonHelper.Long(pd, "todaySessions");
                        if (acctScoped)
                        {
                            target.TodayTotalTokens = Math.Max(target.TodayTotalTokens, pt);
                            target.TodayPrompts = Math.Max(target.TodayPrompts, pp);
                            target.TodaySessions = Math.Max(target.TodaySessions, ps);
                        }
                        else
                        {
                            target.TodayTotalTokens += pt;
                            target.TodayPrompts += pp;
                            target.TodaySessions += ps;
                        }

                        var peerDays = JsonHelper.Dict(pd, "recentDays");
                        if (peerDays != null)
                        {
                            foreach (var dkv in peerDays)
                            {
                                long cnt = JsonHelper.Long(peerDays, dkv.Key);
                                var existing = target.RecentDays.Find(x => x.Date == dkv.Key);
                                if (existing != null)
                                    existing.MessageCount = acctScoped ? Math.Max(existing.MessageCount, cnt) : existing.MessageCount + cnt;
                                else
                                    target.RecentDays.Add(new DayTokens { Date = dkv.Key, MessageCount = cnt });
                            }
                        }
                    }
                }
                foreach (var r in records) r.SyncDeviceCount = deviceCount;
            }
            catch { }
        }

        private static List<StoredCredential> GetList(Dictionary<string, List<StoredCredential>> map, string key)
        {
            List<StoredCredential> list;
            return map.TryGetValue(key, out list) ? list : new List<StoredCredential>();
        }

        private static List<AgentRecord> ApplyOrder(List<AgentRecord> records, List<string> order)
        {
            if (order == null || order.Count == 0) return records;
            var rank = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < order.Count; i++)
            {
                if (!rank.ContainsKey(order[i])) rank[order[i]] = i;
            }
            records.Sort((a, b) =>
            {
                int ra = rank.ContainsKey(a.LineId) ? rank[a.LineId] : int.MaxValue;
                int rb = rank.ContainsKey(b.LineId) ? rank[b.LineId] : int.MaxValue;
                if (ra != rb) return ra.CompareTo(rb);
                return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            });
            return records;
        }

        // ------------------------------------------------------------ Local Discovery & Transcripts

        public static async Task<List<LocalModelInfo>> DiscoverLocalRuntimesAsync()
        {
            var found = new List<LocalModelInfo>();
            // 1. Ollama local daemon (11434)
            try
            {
                var tagsResp = await SendAsync(HttpMethod.Get, "http://127.0.0.1:11434/api/tags").ConfigureAwait(false);
                var psResp = await SendAsync(HttpMethod.Get, "http://127.0.0.1:11434/api/ps").ConfigureAwait(false);
                var runningNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (psResp.Status == 200)
                {
                    var psDict = JsonHelper.ParseDict(psResp.Body);
                    var models = JsonHelper.Arr(psDict, "models");
                    if (models != null)
                    {
                        foreach (var item in models)
                        {
                            var m = item as Dictionary<string, object>;
                            string name = JsonHelper.Str(m, "name");
                            if (!string.IsNullOrEmpty(name)) runningNames.Add(name);
                        }
                    }
                }
                if (tagsResp.Status == 200)
                {
                    var tagsDict = JsonHelper.ParseDict(tagsResp.Body);
                    var models = JsonHelper.Arr(tagsDict, "models");
                    if (models != null)
                    {
                        foreach (var item in models)
                        {
                            var m = item as Dictionary<string, object>;
                            string name = JsonHelper.Str(m, "name");
                            if (string.IsNullOrEmpty(name) || name.EndsWith(":cloud", StringComparison.OrdinalIgnoreCase) || name.EndsWith("-cloud", StringComparison.OrdinalIgnoreCase))
                                continue;
                            long sizeBytes = JsonHelper.Long(m, "size");
                            found.Add(new LocalModelInfo
                            {
                                Target = name,
                                Name = name,
                                Vendor = GuessModelVendor(name),
                                Runtime = "ollama",
                                SizeGb = Math.Round(sizeBytes / (1024.0 * 1024.0 * 1024.0), 1),
                                Running = runningNames.Contains(name),
                                Endpoint = "http://127.0.0.1:11434"
                            });
                        }
                    }
                }
            }
            catch { }

            // 2. LM Studio (1234)
            try
            {
                var lmResp = await SendAsync(HttpMethod.Get, "http://127.0.0.1:1234/v1/models").ConfigureAwait(false);
                if (lmResp.Status == 200)
                {
                    var dict = JsonHelper.ParseDict(lmResp.Body);
                    var arr = JsonHelper.Arr(dict, "data");
                    if (arr != null)
                    {
                        foreach (var item in arr)
                        {
                            var m = item as Dictionary<string, object>;
                            string id = JsonHelper.Str(m, "id");
                            if (string.IsNullOrEmpty(id)) continue;
                            found.Add(new LocalModelInfo
                            {
                                Target = "lmstudio/" + id,
                                Name = id,
                                Vendor = GuessModelVendor(id),
                                Runtime = "lmstudio",
                                Running = true,
                                Endpoint = "http://127.0.0.1:1234"
                            });
                        }
                    }
                }
            }
            catch { }

            return found;
        }

        private static string GuessModelVendor(string name)
        {
            string l = (name ?? "").ToLowerInvariant();
            if (l.Contains("qwen")) return "qwen";
            if (l.Contains("deepseek")) return "deepseek";
            if (l.Contains("glm")) return "zai";
            if (l.Contains("kimi")) return "kimi";
            if (l.Contains("minimax")) return "minimax";
            return "ollama";
        }

        private static async Task<List<AgentRecord>> CollectLocalModelsAsync(List<StoredCredential> pinned)
        {
            var outList = new List<AgentRecord>();
            var discovered = await DiscoverLocalRuntimesAsync().ConfigureAwait(false);
            var addedTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var cred in pinned) addedTargets.Add(cred.ApiKey);

            foreach (var model in discovered)
            {
                if (!model.Running && !addedTargets.Contains(model.Target)) continue;
                outList.Add(new AgentRecord
                {
                    Id = "local",
                    Name = model.Name,
                    IconId = model.Vendor,
                    LineId = "local/" + model.Target,
                    TierLabel = model.Runtime == "lmstudio" ? "LM Studio" : "Ollama",
                    Ready = true,
                    LocalModel = model,
                    HasPromptStats = false
                });
            }
            return outList;
        }

        // ------------------------------------------------------------ Claude Code

        private static async Task<List<AgentRecord>> CollectClaudeAsync(List<StoredCredential> creds, bool force)
        {
            var list = new List<AgentRecord>();
            string primaryHome = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
            if (string.IsNullOrWhiteSpace(primaryHome)) primaryHome = Path.Combine(AppPaths.UserHome, ".claude");
            var accounts = new List<StoredCredential>(creds);

            bool hasPrimaryCred = File.Exists(Path.Combine(primaryHome, ".credentials.json"));
            bool hasPrimaryProjects = Directory.Exists(Path.Combine(primaryHome, "projects"));
            if (accounts.Count == 0 && (hasPrimaryCred || hasPrimaryProjects || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CLAUDE_CODE_OAUTH_TOKEN"))))
            {
                accounts.Add(new StoredCredential { Id = "primary", ProviderId = "claude", Label = "", Active = true });
            }

            foreach (var acc in accounts)
            {
                bool isPrimary = IsPrimaryId("claude", acc.Id);
                string home = isPrimary ? primaryHome : AppStorage.GetAccountHome("claude", acc.Id);
                string token = acc.ApiKey;
                string plan = "";
                string email = acc.Email;

                var credFile = Path.Combine(home, ".credentials.json");
                if (File.Exists(credFile))
                {
                    var root = JsonHelper.ParseDict(File.ReadAllText(credFile));
                    var oauth = JsonHelper.Dict(root, "claudeAiOauth");
                    if (oauth != null)
                    {
                        if (string.IsNullOrEmpty(token)) token = JsonHelper.Str(oauth, "accessToken");
                        string sub = JsonHelper.Str(oauth, "subscriptionType");
                        string tier = JsonHelper.Str(oauth, "rateLimitTier");
                        plan = FormatClaudePlan(tier, sub);
                    }
                }
                if (string.IsNullOrEmpty(token) && isPrimary)
                    token = Environment.GetEnvironmentVariable("CLAUDE_CODE_OAUTH_TOKEN") ?? "";

                var rec = new AgentRecord
                {
                    Id = "claude",
                    Name = "Claude",
                    IconId = "claude",
                    LineId = accounts.Count > 1 || !isPrimary ? "claude:" + acc.Id : "claude",
                    TierLabel = plan,
                    Ready = !string.IsNullOrEmpty(token) || (isPrimary && hasPrimaryProjects),
                    Account = accounts.Count > 1 || !string.IsNullOrEmpty(acc.Label) ? new AccountEntry
                    {
                        Id = acc.Id,
                        Label = acc.Label,
                        Email = email,
                        Plan = plan,
                        Active = acc.Active,
                        Primary = isPrimary,
                        HomeDir = home
                    } : null
                };

                if (isPrimary && hasPrimaryProjects)
                    ScanClaudeLocalStats(primaryHome, rec);

                if (!string.IsNullOrEmpty(token))
                {
                    string cacheKey = "claude_" + acc.Id;
                    var cached = AppStorage.LoadCache(cacheKey);
                    bool fresh = !force && cached != null && (NowMs() - JsonHelper.Long(cached, "fetchedAtMs")) < ProbeMinIntervalMs;
                    if (fresh)
                    {
                        ApplyCachedLimits(rec, cached, false);
                    }
                    else
                    {
                        var resp = await SendAsync(HttpMethod.Get, "https://api.anthropic.com/api/oauth/usage",
                            new Dictionary<string, string>
                            {
                                { "Authorization", "Bearer " + token },
                                { "anthropic-beta", "oauth-2025-04-20" }
                            }).ConfigureAwait(false);

                        if (resp.Status == 200)
                        {
                            var payload = JsonHelper.ParseDict(resp.Body);
                            var limits = ParseClaudeLimits(payload);
                            rec.Limits = limits;
                            rec.LimitsFetchedAtMs = NowMs();
                            SaveLimitsCache(cacheKey, limits, plan);
                        }
                        else if (resp.Status == 401 || resp.Status == 403)
                        {
                            if (cached != null) ApplyCachedLimits(rec, cached, true);
                            rec.UsageStatusText = "Sign-in expired";
                            rec.AuthHelpText = "Run `claude auth login` or re-authenticate from the panel.";
                        }
                        else
                        {
                            if (cached != null) ApplyCachedLimits(rec, cached, resp.Status != 429);
                            rec.RetryAdvised = resp.TransportError;
                            if (rec.Limits.Count == 0)
                            {
                                rec.UsageStatusText = "Claude limits unavailable";
                                rec.AuthHelpText = resp.TransportError ? "Couldn't reach Anthropic API." : ("HTTP " + resp.Status);
                            }
                        }
                    }
                }
                else if (rec.Ready)
                {
                    rec.UsageStatusText = "Waiting for auth";
                    rec.AuthHelpText = "Sign in to Claude Code to read live limits.";
                }

                if (rec.Ready) list.Add(rec);
            }
            return list;
        }

        private static string FormatClaudePlan(string tier, string sub)
        {
            string p = string.IsNullOrEmpty(sub) ? "" : char.ToUpperInvariant(sub[0]) + sub.Substring(1);
            var m = Regex.Match(tier ?? "", @"max_(\d+x)", RegexOptions.IgnoreCase);
            if (!m.Success) return p;
            return (string.IsNullOrEmpty(p) ? "Max" : p) + " " + m.Groups[1].Value;
        }

        private static List<LimitWindow> ParseClaudeLimits(Dictionary<string, object> payload)
        {
            var limits = new List<LimitWindow>();
            var fiveHour = JsonHelper.Dict(payload, "five_hour");
            if (fiveHour != null)
            {
                double u = JsonHelper.Num(fiveHour, "utilization");
                if (!double.IsNaN(u))
                    limits.Add(new LimitWindow { Label = "Session (5-hour)", Title = "Session", Percent = Clamp01(u / 100.0), ResetsAt = JsonHelper.Str(fiveHour, "resets_at") });
            }
            var sevenDay = JsonHelper.Dict(payload, "seven_day");
            if (sevenDay != null)
            {
                double u = JsonHelper.Num(sevenDay, "utilization");
                if (!double.IsNaN(u))
                    limits.Add(new LimitWindow { Label = "Weekly (7-day)", Title = "Weekly", Percent = Clamp01(u / 100.0), ResetsAt = JsonHelper.Str(sevenDay, "resets_at") });
            }
            var arr = JsonHelper.Arr(payload, "limits");
            if (arr != null)
            {
                foreach (var item in arr)
                {
                    var d = item as Dictionary<string, object>;
                    if (d == null) continue;
                    var scope = JsonHelper.Dict(d, "scope");
                    var model = JsonHelper.Dict(scope, "model");
                    if (model == null) continue;
                    string name = JsonHelper.Str(model, "display_name");
                    if (string.IsNullOrEmpty(name)) name = JsonHelper.Str(model, "id");
                    double pct = JsonHelper.Num(d, "percent");
                    if (string.IsNullOrEmpty(name) || double.IsNaN(pct)) continue;
                    string kind = JsonHelper.Str(d, "kind").ToLowerInvariant();
                    string win = kind.Contains("week") ? "Weekly" : kind.Contains("month") ? "Monthly" : "Session";
                    limits.Add(new LimitWindow { Label = name + " " + win, Title = name + " " + win, Percent = Clamp01(pct / 100.0), ResetsAt = JsonHelper.Str(d, "resets_at") });
                }
            }
            return limits;
        }

        private static void ScanClaudeLocalStats(string claudeDir, AgentRecord rec)
        {
            try
            {
                long todayStartMs = new DateTimeOffset(DateTime.Today).ToUnixTimeMilliseconds();
                DateTime weekStart = DateTime.Today.AddDays(-6);
                var dayTotals = new Dictionary<string, long>();

                string historyPath = Path.Combine(claudeDir, "history.jsonl");
                if (File.Exists(historyPath))
                {
                    var sessionsToday = new HashSet<string>();
                    long promptsToday = 0;
                    foreach (var line in File.ReadLines(historyPath))
                    {
                        if (string.IsNullOrWhiteSpace(line)) continue;
                        var d = JsonHelper.ParseDict(line);
                        long ts = JsonHelper.Long(d, "timestamp");
                        if (ts >= todayStartMs)
                        {
                            promptsToday++;
                            string sid = JsonHelper.Str(d, "sessionId");
                            if (!string.IsNullOrEmpty(sid)) sessionsToday.Add(sid);
                        }
                    }
                    rec.TodayPrompts = promptsToday;
                    rec.TodaySessions = sessionsToday.Count;
                }

                string projectsDir = Path.Combine(claudeDir, "projects");
                if (Directory.Exists(projectsDir))
                {
                    string todayKey = DateTime.Today.ToString("yyyy-MM-dd");
                    foreach (var file in Directory.EnumerateFiles(projectsDir, "*.jsonl", SearchOption.AllDirectories))
                    {
                        DateTime lastWrite = File.GetLastWriteTime(file).Date;
                        if (lastWrite < weekStart) continue;
                        foreach (var line in File.ReadLines(file))
                        {
                            if (!line.Contains("\"usage\"")) continue;
                            var d = JsonHelper.ParseDict(line);
                            var msg = JsonHelper.Dict(d, "message");
                            var usage = msg != null ? JsonHelper.Dict(msg, "usage") : JsonHelper.Dict(d, "usage");
                            if (usage == null) continue;
                            long inp = JsonHelper.Long(usage, "input_tokens");
                            long outp = JsonHelper.Long(usage, "output_tokens");
                            long cr = JsonHelper.Long(usage, "cache_read_input_tokens");
                            long cc = JsonHelper.Long(usage, "cache_creation_input_tokens");
                            long tot = inp + outp + cr + cc;
                            if (tot <= 0) continue;

                            string model = msg != null ? JsonHelper.Str(msg, "model", "claude") : "claude";
                            if (!rec.ModelUsage.ContainsKey(model)) rec.ModelUsage[model] = new ModelTokenBucket();
                            rec.ModelUsage[model].InputTokens += inp;
                            rec.ModelUsage[model].OutputTokens += outp;
                            rec.ModelUsage[model].CacheReadInputTokens += cr;
                            rec.ModelUsage[model].CacheCreationInputTokens += cc;

                            string tsStr = JsonHelper.Str(d, "timestamp");
                            DateTimeOffset dto;
                            string dayKey = DateTimeOffset.TryParse(tsStr, out dto) ? dto.LocalDateTime.ToString("yyyy-MM-dd") : lastWrite.ToString("yyyy-MM-dd");
                            dayTotals[dayKey] = (dayTotals.ContainsKey(dayKey) ? dayTotals[dayKey] : 0) + tot;
                            if (dayKey == todayKey) rec.TodayTotalTokens += tot;
                        }
                    }
                    foreach (var kv in dayTotals)
                        rec.RecentDays.Add(new DayTokens { Date = kv.Key, MessageCount = kv.Value });
                }
            }
            catch { }
        }

        // ------------------------------------------------------------ Gemini / Antigravity (agy)

        private static async Task<List<AgentRecord>> CollectAgyAsync(List<StoredCredential> creds, bool force)
        {
            var list = new List<AgentRecord>();
            string geminiDir = Path.Combine(AppPaths.UserHome, ".gemini");
            string agyDirOverride = Environment.GetEnvironmentVariable("AGY_DIR");
            string agyCliDir = !string.IsNullOrWhiteSpace(agyDirOverride) ? agyDirOverride : Path.Combine(geminiDir, "antigravity-cli");
            string agyBrainDir = Path.Combine(geminiDir, "antigravity", "brain");
            string agyApp = Launcher.FindDesktopApp("agy");
            string agyCmd = Launcher.FindCommand("agy");

            bool hasLocal = Directory.Exists(agyCliDir) || Directory.Exists(agyBrainDir) || agyApp != null || agyCmd != null;
            if (creds.Count == 0 && !hasLocal) return list;

            var accounts = creds.Count > 0 ? creds : new List<StoredCredential> { new StoredCredential { Id = "primary", ProviderId = "agy", Active = true } };

            foreach (var acc in accounts)
            {
                var rec = new AgentRecord
                {
                    Id = "agy",
                    Name = "Gemini",
                    IconId = "agy",
                    LineId = accounts.Count > 1 ? "agy:" + acc.Id : "agy",
                    Ready = true,
                    Account = accounts.Count > 1 || !string.IsNullOrEmpty(acc.Label) ? new AccountEntry
                    {
                        Id = acc.Id, Label = acc.Label, Email = acc.Email, Active = acc.Active, Primary = IsPrimaryId("agy", acc.Id)
                    } : null
                };

                // Local Antigravity session count today from ~/.gemini/antigravity/brain & antigravity-cli
                ScanAgyLocalStats(geminiDir, rec);

                string token = acc.ApiKey;
                string cacheKey = "agy_" + acc.Id;
                var cached = AppStorage.LoadCache(cacheKey);
                // Reuse recent cached quota answers for 15s (allow_empty=True on agy cache).
                bool fresh = !force && cached != null && (NowMs() - JsonHelper.Long(cached, "fetchedAtMs")) < 15000;

                bool offline = !IsNetworkAvailable();
                if (fresh)
                {
                    ApplyCachedLimits(rec, cached, false);
                }
                else if (offline)
                {
                    if (cached != null) ApplyCachedLimits(rec, cached, true);
                    rec.RetryAdvised = false;
                    rec.AuthHelpText = "Offline — showing last known limits.";
                    if (rec.Limits.Count == 0)
                        rec.UsageStatusText = "Offline";
                }
                else if (string.IsNullOrEmpty(token) && agyCmd != null)
                {
                    if (!force && NowMs() < _agyFailCooldownUntilMs)
                    {
                        if (cached != null) ApplyCachedLimits(rec, cached, true);
                        rec.AuthHelpText = "Waiting before retrying `agy`.";
                    }
                    else
                    {
                        // Use dedicated read-only `agy usage --json` (after `agy login --status`) so it never triggers interactive browser login.
                        var cliRes = await TryRunAgyUsageCliAsync(agyCmd).ConfigureAwait(false);
                        if (cliRes.Limits != null)
                        {
                            _agyFailCooldownUntilMs = 0;
                            rec.Limits = cliRes.Limits;
                            rec.LimitsFetchedAtMs = NowMs();
                            rec.LimitsStale = false;
                            SaveLimitsCache(cacheKey, cliRes.Limits, rec.TierLabel);
                        }
                        else if (cliRes.ErrKind == "auth")
                        {
                            _agyFailCooldownUntilMs = NowMs() + CliFailCooldownMs;
                            if (cached != null) ApplyCachedLimits(rec, cached, true);
                            rec.UsageStatusText = "Sign-in expired";
                            rec.AuthHelpText = "Google refused this Antigravity sign-in. Sign in again with `agy login`.";
                        }
                        else
                        {
                            _agyFailCooldownUntilMs = NowMs() + CliFailCooldownMs;
                            if (cached != null) ApplyCachedLimits(rec, cached, true);
                            bool transport = cliRes.ErrKind == "transport";
                            rec.RetryAdvised = transport;
                            rec.AuthHelpText = transport
                                ? "Couldn't reach Google's quota service. Retrying shortly."
                                : "Couldn't read usage from `agy`.";
                            if (rec.Limits.Count == 0)
                                rec.UsageStatusText = "Gemini limits unavailable";
                        }
                    }
                }
                else
                {
                    string tokenFile = Path.Combine(agyCliDir, "antigravity-oauth-token");
                    if (string.IsNullOrEmpty(token) && File.Exists(tokenFile))
                    {
                        try { token = File.ReadAllText(tokenFile).Trim(); } catch { }
                    }

                    if (!string.IsNullOrEmpty(token))
                    {
                        var headers = new Dictionary<string, string>
                        {
                            { "Authorization", "Bearer " + token },
                            { "User-Agent", "antigravity" }
                        };
                        var codeAssist = await SendAsync(HttpMethod.Post, "https://daily-cloudcode-pa.googleapis.com/v1internal:loadCodeAssist", headers, "{}").ConfigureAwait(false);
                        if (codeAssist.Status == 200)
                        {
                            var caDict = JsonHelper.ParseDict(codeAssist.Body);
                            var currentTier = JsonHelper.Dict(caDict, "currentTier") ?? JsonHelper.Dict(caDict, "paidTier");
                            if (currentTier != null)
                                rec.TierLabel = JsonHelper.Str(currentTier, "name");
                            string proj = JsonHelper.Str(caDict, "cloudaicompanionProject");
                            string bodyJson = string.IsNullOrEmpty(proj) ? "{}" : "{\"project\":\"" + proj + "\"}";
                            var qSummary = await SendAsync(HttpMethod.Post, "https://daily-cloudcode-pa.googleapis.com/v1internal:retrieveUserQuotaSummary", headers, bodyJson).ConfigureAwait(false);
                            if (qSummary.Status == 200)
                            {
                                var qDict = JsonHelper.ParseDict(qSummary.Body);
                                var limits = ParseAgyLimits(qDict);
                                if (limits != null)
                                {
                                    rec.Limits = limits;
                                    rec.LimitsFetchedAtMs = NowMs();
                                    SaveLimitsCache(cacheKey, limits, rec.TierLabel);
                                }
                            }
                        }
                        else if (codeAssist.Status == 401 || codeAssist.Status == 403)
                        {
                            // Fallback to local `agy` CLI keyring session if a pasted token expired/was invalid
                            if (agyCmd != null)
                            {
                                var cliRes = await TryRunAgyUsageCliAsync(agyCmd).ConfigureAwait(false);
                                if (cliRes.Limits != null)
                                {
                                    rec.Limits = cliRes.Limits;
                                    rec.LimitsFetchedAtMs = NowMs();
                                    rec.LimitsStale = false;
                                    rec.UsageStatusText = "";
                                    rec.AuthHelpText = "";
                                    SaveLimitsCache(cacheKey, cliRes.Limits, rec.TierLabel);
                                }
                                else
                                {
                                    if (cached != null) ApplyCachedLimits(rec, cached, true);
                                    rec.UsageStatusText = "Sign-in expired";
                                    rec.AuthHelpText = "Sign in again with Antigravity (`agy login`).";
                                }
                            }
                            else
                            {
                                if (cached != null) ApplyCachedLimits(rec, cached, true);
                                rec.UsageStatusText = "Sign-in expired";
                                rec.AuthHelpText = "Sign in again with Antigravity (`agy login`).";
                            }
                        }
                        else
                        {
                            if (cached != null) ApplyCachedLimits(rec, cached, true);
                            rec.RetryAdvised = codeAssist.TransportError;
                            if (rec.Limits.Count == 0)
                            {
                                rec.UsageStatusText = "Gemini limits unavailable";
                                rec.AuthHelpText = codeAssist.TransportError
                                    ? "Couldn't reach Google's quota service. Retrying shortly."
                                    : ("HTTP " + codeAssist.Status);
                            }
                        }
                    }
                    else
                    {
                        if (cached != null) ApplyCachedLimits(rec, cached, true);
                        rec.UsageStatusText = "Waiting for auth";
                        rec.AuthHelpText = agyCmd == null
                            ? "Install `agy` to read Gemini's limits."
                            : "Run `agy` to sign in.";
                    }
                }

                if (rec.Ready) list.Add(rec);
            }
            return list;
        }

        private sealed class AgyCliResult
        {
            public List<LimitWindow> Limits;
            public string ErrKind = "";
        }

        private static double? AgyBucketUsed(Dictionary<string, object> b)
        {
            if (b == null || JsonHelper.Bool(b, "disabled")) return null;
            string resets = JsonHelper.Str(b, "resetTime");
            if (string.IsNullOrEmpty(resets)) resets = JsonHelper.Str(b, "reset_time");

            bool hasRemFrac = (b.ContainsKey("remainingFraction") && b["remainingFraction"] != null)
                || (b.ContainsKey("remaining_fraction") && b["remaining_fraction"] != null);
            bool hasRemAmt = (b.ContainsKey("remainingAmount") && b["remainingAmount"] != null)
                || (b.ContainsKey("remaining_amount") && b["remaining_amount"] != null);

            if (!hasRemFrac && hasRemAmt)
            {
                double amt = JsonHelper.Num(b, "remainingAmount");
                if (double.IsNaN(amt)) amt = JsonHelper.Num(b, "remaining_amount");
                return (!double.IsNaN(amt) && amt == 0) ? 1.0 : (double?)null;
            }
            if (!hasRemFrac && !string.IsNullOrEmpty(resets))
                return 1.0; // Proto3 omits zero remainingFraction when resetTime is present.

            double rem = JsonHelper.Num(b, "remainingFraction");
            if (double.IsNaN(rem)) rem = JsonHelper.Num(b, "remaining_fraction");
            if (double.IsNaN(rem)) return null;
            return Math.Round(Clamp01(1.0 - rem), 4);
        }

        private static string AgyBucketReset(Dictionary<string, object> b)
        {
            string resets = JsonHelper.Str(b, "resetTime");
            if (string.IsNullOrEmpty(resets)) resets = JsonHelper.Str(b, "reset_time");
            DateTimeOffset dt;
            if (!string.IsNullOrEmpty(resets) && DateTimeOffset.TryParse(resets, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out dt))
                return dt.ToUniversalTime().ToString("o");
            return "";
        }

        // Parses Antigravity /usage quota summary groups into normalized LimitWindow entries.
        private static List<LimitWindow> ParseAgyLimits(Dictionary<string, object> data)
        {
            if (data == null || data.ContainsKey("error")) return null;
            var groupsRaw = JsonHelper.Arr(data, "groups");
            var topBuckets = JsonHelper.Arr(data, "buckets");
            if (data.ContainsKey("groups") && data["groups"] != null && groupsRaw == null) return null;
            if (data.ContainsKey("buckets") && data["buckets"] != null && topBuckets == null) return null;

            var groups = new List<Dictionary<string, object>>();
            if (groupsRaw != null)
            {
                foreach (var gObj in groupsRaw)
                {
                    var gd = gObj as Dictionary<string, object>;
                    if (gd != null) groups.Add(gd);
                }
            }
            if (groups.Count == 0 && topBuckets != null && topBuckets.Length > 0)
            {
                groups.Add(new Dictionary<string, object> { { "displayName", "Gemini" }, { "buckets", topBuckets } });
            }
            if (groups.Count == 0) return new List<LimitWindow>();

            Dictionary<string, object> gemini = null;
            foreach (var g in groups)
            {
                string gn = JsonHelper.Str(g, "displayName");
                if (string.IsNullOrEmpty(gn)) gn = JsonHelper.Str(g, "name");
                if (gn.ToLowerInvariant().Contains("gemini")) { gemini = g; break; }
            }
            if (gemini != null && gemini.ContainsKey("buckets") && gemini["buckets"] != null && JsonHelper.Arr(gemini, "buckets") == null)
                return null;

            var limits = new List<LimitWindow>();
            Dictionary<string, object> session = null;
            Dictionary<string, object> weekly = null;

            if (gemini != null)
            {
                var gBuckets = JsonHelper.Arr(gemini, "buckets");
                if (gBuckets != null)
                {
                    foreach (var bObj in gBuckets)
                    {
                        var b = bObj as Dictionary<string, object>;
                        if (b == null || AgyBucketUsed(b) == null) continue;
                        string win = JsonHelper.Str(b, "window").ToLowerInvariant();
                        string bid = JsonHelper.Str(b, "bucketId");
                        if (string.IsNullOrEmpty(bid)) bid = JsonHelper.Str(b, "id");
                        bid = bid.ToLowerInvariant();
                        string bname = JsonHelper.Str(b, "displayName");
                        if (string.IsNullOrEmpty(bname)) bname = JsonHelper.Str(b, "name");
                        bname = bname.ToLowerInvariant();

                        if (win == "5h" || bid.Contains("5h") || bname.Contains("five"))
                            session = b;
                        else if (win == "weekly" || bid.Contains("weekly") || bname.Contains("week"))
                            weekly = b;
                    }
                }
            }

            if (session != null)
            {
                var pct = AgyBucketUsed(session);
                if (pct.HasValue)
                    limits.Add(new LimitWindow { Label = "Session (5-hour)", Title = "Session", Percent = pct.Value, ResetsAt = AgyBucketReset(session) });
            }
            if (weekly != null)
            {
                var pct = AgyBucketUsed(weekly);
                if (pct.HasValue)
                    limits.Add(new LimitWindow { Label = "Weekly (7-day)", Title = "Weekly", Percent = pct.Value, ResetsAt = AgyBucketReset(weekly) });
            }

            foreach (var g in groups)
            {
                if (ReferenceEquals(g, gemini)) continue;
                string gName = JsonHelper.Str(g, "displayName");
                if (string.IsNullOrEmpty(gName)) gName = JsonHelper.Str(g, "name");
                gName = gName.Trim();
                string shortName = gName.ToLowerInvariant().Contains("claude") ? "Claude/GPT" : (string.IsNullOrEmpty(gName) ? "3P" : gName);
                var buckets = JsonHelper.Arr(g, "buckets");
                if (buckets == null) continue;
                foreach (var bObj in buckets)
                {
                    var b = bObj as Dictionary<string, object>;
                    if (b == null) continue;
                    var used = AgyBucketUsed(b);
                    if (used.HasValue && used.Value > 0)
                    {
                        string win = JsonHelper.Str(b, "window").ToLowerInvariant();
                        string title = shortName + (win.Contains("week") ? " Weekly" : " Session");
                        limits.Add(new LimitWindow { Label = title, Title = title, Percent = used.Value, ResetsAt = AgyBucketReset(b) });
                    }
                }
            }
            return limits;
        }

        private static async Task<AgyCliResult> TryRunAgyUsageCliAsync(string agyCmd)
        {
            if (!IsNetworkAvailable())
                return new AgyCliResult { ErrKind = "transport" };
            return await Task.Run(() =>
            {
                const string authPrompt = "authentication required.";
                try
                {
                    // Never invoke `agy usage` if not signed in — prevents triggering a browser OAuth prompt.
                    if (!IsCliAuthOk(agyCmd, "login --status"))
                        return new AgyCliResult { ErrKind = "auth" };

                    var psi = new ProcessStartInfo
                    {
                        FileName = agyCmd,
                        Arguments = "usage --json",
                        RedirectStandardInput = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        StandardOutputEncoding = Encoding.UTF8,
                        StandardErrorEncoding = Encoding.UTF8
                    };
                    ApplyNoBrowserEnv(psi);
                    using (var p = Process.Start(psi))
                    {
                        try { p.StandardInput.Close(); } catch { }
                        var outTask = p.StandardOutput.ReadToEndAsync();
                        var errTask = p.StandardError.ReadToEndAsync();
                        if (!p.WaitForExit(30000))
                        {
                            try { p.Kill(); } catch { }
                            string partial = (outTask.IsCompleted ? outTask.Result : "") + (errTask.IsCompleted ? errTask.Result : "");
                            return new AgyCliResult { ErrKind = partial.ToLowerInvariant().Contains(authPrompt) ? "auth" : "transport" };
                        }
                        Task.WaitAll(new Task[] { outTask, errTask }, 2000);
                        string stdout = outTask.IsCompleted ? outTask.Result : "";
                        string stderr = errTask.IsCompleted ? errTask.Result : "";

                        if ((stdout + stderr).ToLowerInvariant().Contains(authPrompt))
                            return new AgyCliResult { ErrKind = "auth" };
                        if (string.IsNullOrWhiteSpace(stdout))
                            return new AgyCliResult { ErrKind = "error" };

                        var payload = JsonHelper.ParseDict(stdout);
                        if (payload == null || payload.Count == 0)
                            return new AgyCliResult { ErrKind = "error" };

                        string status = JsonHelper.Str(payload, "status").ToUpperInvariant();
                        if (p.ExitCode != 0 || (!string.IsNullOrEmpty(status) && status != "SUCCESS"))
                        {
                            string err = (JsonHelper.Str(payload, "error") + " " + JsonHelper.Str(payload, "response") + " " + stderr).ToLowerInvariant();
                            if (err.Contains("auth") || err.Contains("login") || err.Contains("sign in") || err.Contains("sign-in") || err.Contains("eligib") || err.Contains("unauthenticated") || err.Contains("unauthorized") || err.Contains("401") || err.Contains("403"))
                                return new AgyCliResult { ErrKind = "auth" };
                            if (err.Contains("timeout") || err.Contains("timed out") || err.Contains("connection") || err.Contains("dial") || err.Contains("lookup") || err.Contains("dns") || err.Contains("network") || err.Contains("unreachable") || err.Contains("eof"))
                                return new AgyCliResult { ErrKind = "transport" };
                            return new AgyCliResult { ErrKind = "error" };
                        }

                        var command = JsonHelper.Dict(payload, "command");
                        var data = command != null ? JsonHelper.Dict(command, "data") : null;
                        if (data == null)
                            return new AgyCliResult { ErrKind = "error" };

                        var limits = ParseAgyLimits(data);
                        return limits != null
                            ? new AgyCliResult { Limits = limits }
                            : new AgyCliResult { ErrKind = "error" };
                    }
                }
                catch
                {
                    return new AgyCliResult { ErrKind = "error" };
                }
            }).ConfigureAwait(false);
        }

        private static readonly Regex ModelSelectionRx = new Regex(@"Model Selection` (?:from .+? )?to (.+?)\.(?:\s|$|<)", RegexOptions.Compiled);

        private static string AgyModelKey(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            string s = Regex.Replace(raw, @"[()]", " ").Trim().ToLowerInvariant();
            s = Regex.Replace(s, @"[\s_]+", "-");
            s = Regex.Replace(s, @"-+", "-").Trim('-');
            return s;
        }

        // Scans Antigravity local conversation transcripts for real token counts
        // counts real token usage from transcript.jsonl (NOT conversation folder counts!).
        public static void ScanAgyLocalStats(string geminiDir, AgentRecord rec)
        {
            try
            {
                DateTime today = DateTime.Today;
                string todayKey = today.ToString("yyyy-MM-dd");
                DateTime weekStart = today.AddDays(-6);

                var dayTokens = new Dictionary<string, long>(StringComparer.Ordinal);
                var activeDates = new HashSet<string>(StringComparer.Ordinal);
                var todaySessions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var allSessions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                long todayTokens = 0;
                long todayPrompts = 0;
                long totalPrompts = 0;

                var brainRoots = new[]
                {
                    Path.Combine(geminiDir, "antigravity", "brain"),
                    Path.Combine(geminiDir, "antigravity-cli", "brain")
                };

                foreach (var brain in brainRoots)
                {
                    if (!Directory.Exists(brain)) continue;
                    foreach (var convoDir in Directory.GetDirectories(brain))
                    {
                        string convoId = Path.GetFileName(convoDir);
                        string transcript = Path.Combine(convoDir, ".system_generated", "logs", "transcript.jsonl");
                        if (!File.Exists(transcript)) continue;

                        allSessions.Add(convoId);
                        string currentModel = "";
                        bool convoTouchedToday = false;

                        foreach (var line in File.ReadLines(transcript))
                        {
                            if (string.IsNullOrWhiteSpace(line)) continue;
                            if (!line.Contains("token") && !line.Contains("USER_INPUT") && !line.Contains("Model Selection")) continue;

                            var step = JsonHelper.ParseDict(line);
                            if (step == null || step.Count == 0) continue;

                            string model = AgyModelKey(JsonHelper.Str(step, "model"));
                            if (string.IsNullOrEmpty(model)) model = AgyModelKey(JsonHelper.Str(step, "model_name"));
                            if (string.IsNullOrEmpty(model)) model = AgyModelKey(JsonHelper.Str(step, "model_id"));
                            if (string.IsNullOrEmpty(model))
                            {
                                string content = JsonHelper.Str(step, "content");
                                if (!string.IsNullOrEmpty(content) && content.Contains("Model Selection"))
                                {
                                    var m = ModelSelectionRx.Match(content);
                                    if (m.Success) model = AgyModelKey(m.Groups[1].Value);
                                }
                            }
                            if (!string.IsNullOrEmpty(model)) currentModel = model;

                            string createdRaw = JsonHelper.Str(step, "created_at");
                            if (string.IsNullOrEmpty(createdRaw)) createdRaw = JsonHelper.Str(step, "timestamp");
                            DateTimeOffset dto;
                            string dayKey = "";
                            DateTime? localDate = null;
                            if (!string.IsNullOrEmpty(createdRaw) && DateTimeOffset.TryParse(createdRaw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out dto))
                            {
                                DateTime ld = dto.ToLocalTime().Date;
                                if (ld.Year >= 2000 && ld.Year <= 2100)
                                {
                                    localDate = ld;
                                    dayKey = ld.ToString("yyyy-MM-dd");
                                    activeDates.Add(dayKey);
                                    if (ld == today) convoTouchedToday = true;
                                }
                            }

                            string stepType = JsonHelper.Str(step, "type");
                            if (string.Equals(stepType, "USER_INPUT", StringComparison.OrdinalIgnoreCase))
                            {
                                totalPrompts++;
                                if (dayKey == todayKey) todayPrompts++;
                            }

                            long inp = 0, outp = 0, cacheR = 0, cacheW = 0;
                            var usage = JsonHelper.Dict(step, "usage");
                            var sources = usage != null ? new[] { usage, step } : new[] { step };
                            bool foundUsage = false;
                            foreach (var src in sources)
                            {
                                if (src.ContainsKey("prompt_token_count") || src.ContainsKey("candidates_token_count"))
                                {
                                    long promptTok = Math.Max(0, JsonHelper.Long(src, "prompt_token_count"));
                                    long cachedTok = Math.Min(promptTok, Math.Max(0, JsonHelper.Long(src, "cached_content_token_count")));
                                    long candTok = Math.Max(0, JsonHelper.Long(src, "candidates_token_count"));
                                    long thoughtTok = Math.Max(0, JsonHelper.Long(src, "thoughts_token_count"));
                                    inp = promptTok - cachedTok;
                                    outp = candTok + thoughtTok;
                                    cacheR = cachedTok;
                                    cacheW = 0;
                                    foundUsage = true;
                                    break;
                                }
                                if (src.ContainsKey("input_tokens") || src.ContainsKey("output_tokens") || src.ContainsKey("cache_read_tokens") || src.ContainsKey("cache_write_tokens"))
                                {
                                    inp = Math.Max(0, JsonHelper.Long(src, "input_tokens"));
                                    outp = Math.Max(0, JsonHelper.Long(src, "output_tokens"));
                                    cacheR = Math.Max(0, JsonHelper.Long(src, "cache_read_tokens"));
                                    cacheW = Math.Max(0, JsonHelper.Long(src, "cache_write_tokens"));
                                    foundUsage = true;
                                    break;
                                }
                            }
                            if (!foundUsage) continue;
                            long totalStepTok = inp + outp + cacheR + cacheW;
                            if (totalStepTok <= 0) continue;

                            string modelKey = string.IsNullOrEmpty(currentModel) ? "unknown" : currentModel;
                            ModelTokenBucket bucket;
                            if (!rec.ModelUsage.TryGetValue(modelKey, out bucket))
                            {
                                bucket = new ModelTokenBucket();
                                rec.ModelUsage[modelKey] = bucket;
                            }
                            bucket.InputTokens += inp;
                            bucket.OutputTokens += outp;
                            bucket.CacheReadInputTokens += cacheR;
                            bucket.CacheCreationInputTokens += cacheW;

                            if (localDate.HasValue && localDate.Value >= weekStart && localDate.Value <= today)
                            {
                                dayTokens[dayKey] = (dayTokens.ContainsKey(dayKey) ? dayTokens[dayKey] : 0) + totalStepTok;
                            }
                            if (dayKey == todayKey)
                            {
                                todayTokens += totalStepTok;
                                rec.TodayTokensByModel[modelKey] = (rec.TodayTokensByModel.ContainsKey(modelKey) ? rec.TodayTokensByModel[modelKey] : 0) + totalStepTok;
                            }
                        }

                        if (convoTouchedToday) todaySessions.Add(convoId);
                    }
                }

                // Also count dated CLI prompts in history.jsonl
                string hist = Path.Combine(geminiDir, "antigravity-cli", "history.jsonl");
                if (File.Exists(hist))
                {
                    foreach (var line in File.ReadLines(hist))
                    {
                        if (string.IsNullOrWhiteSpace(line)) continue;
                        var entry = JsonHelper.ParseDict(line);
                        if (entry == null || entry.Count == 0) continue;
                        string ts = JsonHelper.Str(entry, "timestamp");
                        DateTimeOffset dto;
                        long epoch;
                        string dk = "";
                        if (long.TryParse(ts, out epoch) && epoch > 0)
                        {
                            var baseDto = epoch > 1000000000000L
                                ? DateTimeOffset.FromUnixTimeMilliseconds(epoch)
                                : DateTimeOffset.FromUnixTimeSeconds(epoch);
                            dk = baseDto.ToLocalTime().Date.ToString("yyyy-MM-dd");
                        }
                        else if (!string.IsNullOrEmpty(ts) && DateTimeOffset.TryParse(ts, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out dto))
                        {
                            dk = dto.ToLocalTime().Date.ToString("yyyy-MM-dd");
                        }
                        if (string.IsNullOrEmpty(dk)) continue;
                        totalPrompts++;
                        activeDates.Add(dk);
                        if (dk == todayKey) todayPrompts++;
                        string cid = JsonHelper.Str(entry, "conversationId");
                        if (string.IsNullOrEmpty(cid)) cid = JsonHelper.Str(entry, "conversation_id");
                        if (string.IsNullOrEmpty(cid)) cid = JsonHelper.Str(entry, "sessionId");
                        if (!string.IsNullOrEmpty(cid))
                        {
                            allSessions.Add(cid);
                            if (dk == todayKey) todaySessions.Add(cid);
                        }
                    }
                }

                rec.TodayTotalTokens += todayTokens;
                rec.TodayPrompts += todayPrompts;
                rec.TotalPrompts += totalPrompts;
                rec.TodaySessions += todaySessions.Count;
                rec.TotalSessions += allSessions.Count;
                rec.ActiveDays = activeDates.Count;
                foreach (var d in activeDates)
                    if (!rec.ActiveDates.Contains(d)) rec.ActiveDates.Add(d);

                for (int i = 6; i >= 0; i--)
                {
                    string dk = today.AddDays(-i).ToString("yyyy-MM-dd");
                    long tok = dayTokens.ContainsKey(dk) ? dayTokens[dk] : 0;
                    if (tok > 0)
                        rec.RecentDays.Add(new DayTokens { Date = dk, MessageCount = tok });
                }
            }
            catch { }
        }

        // ------------------------------------------------------------ Codex (app-server JSON-RPC)

        private static async Task<List<AgentRecord>> CollectCodexAsync(List<StoredCredential> creds, bool force)
        {
            var list = new List<AgentRecord>();
            string primaryHome = Environment.GetEnvironmentVariable("CODEX_HOME");
            if (string.IsNullOrWhiteSpace(primaryHome)) primaryHome = Path.Combine(AppPaths.UserHome, ".codex");
            var accounts = new List<StoredCredential>(creds);
            if (accounts.Count == 0 && (File.Exists(Path.Combine(primaryHome, "auth.json")) || Directory.Exists(Path.Combine(primaryHome, "sessions"))))
                accounts.Add(new StoredCredential { Id = "primary", ProviderId = "codex", Active = true });

            string codexCmd = Launcher.FindCommand("codex");
            foreach (var acc in accounts)
            {
                bool isPrimary = IsPrimaryId("codex", acc.Id);
                string home = isPrimary ? primaryHome : AppStorage.GetAccountHome("codex", acc.Id);
                string authPath = Path.Combine(home, "auth.json");
                bool hasAuth = File.Exists(authPath) || !string.IsNullOrEmpty(acc.ApiKey);
                var rec = new AgentRecord
                {
                    Id = "codex",
                    Name = "Codex",
                    IconId = "codex",
                    LineId = accounts.Count > 1 || !isPrimary ? "codex:" + acc.Id : "codex",
                    Ready = hasAuth || Directory.Exists(Path.Combine(home, "sessions")),
                    Account = accounts.Count > 1 || !string.IsNullOrEmpty(acc.Label) ? new AccountEntry
                    {
                        Id = acc.Id, Label = acc.Label, Email = acc.Email, Active = acc.Active, Primary = isPrimary, HomeDir = home
                    } : null
                };

                if (File.Exists(authPath))
                {
                    var d = JsonHelper.ParseDict(File.ReadAllText(authPath));
                    string plan = JsonHelper.Str(d, "plan");
                    if (!string.IsNullOrEmpty(plan)) rec.TierLabel = plan;
                }

                // Scan Codex recent session JSONL files + Pi/OpenCode Codex usage
                var codexStats = new StatsAccumulator();
                LocalScanners.ScanCodexSessions(home, codexStats);
                if (isPrimary)
                {
                    LocalScanners.ScanPiSessions(p => string.Equals(p, "openai-codex", StringComparison.OrdinalIgnoreCase), codexStats);
                    LocalScanners.ScanOpenCodeDb(p => string.Equals(p, "openai", StringComparison.OrdinalIgnoreCase), codexStats);
                }
                codexStats.ApplyTo(rec, false);

                if (!hasAuth && rec.Ready)
                {
                    rec.UsageStatusText = "Waiting for auth";
                    rec.AuthHelpText = "Run `codex login` to read ChatGPT/Codex plan limits.";
                }
                else if (hasAuth && codexCmd != null)
                {
                    string cacheKey = "codex_" + acc.Id;
                    var cached = AppStorage.LoadCache(cacheKey);
                    bool fresh = !force && cached != null && (NowMs() - JsonHelper.Long(cached, "fetchedAtMs")) < ProbeMinIntervalMs;
                    if (fresh)
                    {
                        ApplyCachedLimits(rec, cached, false);
                    }
                    else if (!IsNetworkAvailable())
                    {
                        if (cached != null) ApplyCachedLimits(rec, cached, true);
                        rec.RetryAdvised = false;
                        rec.AuthHelpText = "Offline — showing last known limits.";
                        if (rec.Limits.Count == 0)
                            rec.UsageStatusText = "Offline";
                    }
                    else if (!force && NowMs() < _codexFailCooldownUntilMs)
                    {
                        if (cached != null) ApplyCachedLimits(rec, cached, true);
                    }
                    else
                    {
                        var rpcRes = await TryRunCodexRpcAsync(codexCmd, home, acc.ApiKey).ConfigureAwait(false);
                        if (rpcRes.Ok)
                        {
                            _codexFailCooldownUntilMs = 0;
                            rec.Limits = rpcRes.Limits;
                            if (!string.IsNullOrEmpty(rpcRes.TierLabel)) rec.TierLabel = rpcRes.TierLabel;
                            rec.ResetCredits = rpcRes.ResetCredits;
                            rec.LimitsFetchedAtMs = NowMs();
                            rec.LimitsStale = false;
                            SaveLimitsCache(cacheKey, rec.Limits, rec.TierLabel);
                        }
                        else
                        {
                            _codexFailCooldownUntilMs = NowMs() + CliFailCooldownMs;
                            if (cached != null) ApplyCachedLimits(rec, cached, true);
                            rec.RetryAdvised = rpcRes.TransportError;
                            if (!string.IsNullOrEmpty(rpcRes.StatusText) && rec.Limits.Count == 0)
                                rec.UsageStatusText = rpcRes.StatusText;
                            if (!string.IsNullOrEmpty(rpcRes.HelpText))
                                rec.AuthHelpText = rpcRes.HelpText;
                        }
                    }
                }

                if (rec.Ready) list.Add(rec);
            }
            return list;
        }

        private sealed class CodexRpcResult
        {
            public bool Ok;
            public bool TransportError;
            public string TierLabel = "";
            public string StatusText = "";
            public string HelpText = "";
            public List<LimitWindow> Limits = new List<LimitWindow>();
            public ResetCreditsInfo ResetCredits;
        }

        private static string CodexWindowTitle(long mins)
        {
            if (mins >= 28L * 24 * 60) return "Monthly";
            if (mins >= 24L * 60) return "Weekly";
            if (mins > 0) return "Session";
            return "";
        }

        public static List<LimitWindow> ParseCodexRateLimits(Dictionary<string, object> rpcResult, out string planType, out ResetCreditsInfo credits)
        {
            planType = "";
            credits = null;
            var limits = new List<LimitWindow>();
            if (rpcResult == null) return limits;

            var buckets = new List<KeyValuePair<string, Dictionary<string, object>>>();
            var byId = JsonHelper.Dict(rpcResult, "rateLimitsByLimitId");
            if (byId != null)
            {
                foreach (var kv in byId)
                {
                    var bd = kv.Value as Dictionary<string, object>;
                    if (bd != null) buckets.Add(new KeyValuePair<string, Dictionary<string, object>>(kv.Key, bd));
                }
                buckets.Sort((a, b) => (a.Key == "codex" ? 0 : 1).CompareTo(b.Key == "codex" ? 0 : 1));
            }
            if (buckets.Count == 0)
            {
                var legacy = JsonHelper.Dict(rpcResult, "rateLimits");
                if (legacy != null) buckets.Add(new KeyValuePair<string, Dictionary<string, object>>("codex", legacy));
            }

            foreach (var entry in buckets)
            {
                string limitId = entry.Key;
                var bucket = entry.Value;
                if (string.IsNullOrEmpty(planType))
                    planType = JsonHelper.Str(bucket, "planType");

                bool general = limitId == "codex" || (buckets.Count == 1 && string.IsNullOrEmpty(JsonHelper.Str(bucket, "limitName")));
                string name = JsonHelper.Str(bucket, "limitName");
                if (string.IsNullOrEmpty(name)) name = limitId;

                foreach (var wk in new[] { "primary", "secondary" })
                {
                    var w = JsonHelper.Dict(bucket, wk);
                    if (w == null) continue;
                    double used = JsonHelper.Num(w, "usedPercent");
                    if (double.IsNaN(used)) continue;
                    long mins = JsonHelper.Long(w, "windowDurationMins");
                    string label = mins >= 28L * 24 * 60 ? "Monthly"
                        : mins == 10080 ? "Weekly (7-day)"
                        : (mins > 0 && mins % 60 == 0) ? (mins / 60) + "h window"
                        : mins > 0 ? mins + "m window"
                        : "Limit";
                    long resetEpoch = JsonHelper.Long(w, "resetsAt");
                    string resetIso = resetEpoch > 0
                        ? DateTimeOffset.FromUnixTimeSeconds(resetEpoch > 100000000000L ? resetEpoch / 1000 : resetEpoch).ToUniversalTime().ToString("o")
                        : "";
                    string title = general ? "" : (string.IsNullOrEmpty(CodexWindowTitle(mins)) ? name : name + " " + CodexWindowTitle(mins));
                    limits.Add(new LimitWindow { Label = label, Title = title, Percent = Clamp01(used / 100.0), ResetsAt = resetIso });
                }
            }

            var rc = JsonHelper.Dict(rpcResult, "resetCredits");
            if (rc == null)
            {
                var rl = JsonHelper.Dict(rpcResult, "rateLimits");
                rc = rl != null ? JsonHelper.Dict(rl, "resetCredits") : null;
            }
            if (rc != null)
            {
                int cnt = (int)JsonHelper.Long(rc, "remaining");
                if (cnt <= 0) cnt = (int)JsonHelper.Long(rc, "count");
                if (cnt > 0)
                    credits = new ResetCreditsInfo { Count = cnt, ExpiresAt = JsonHelper.Str(rc, "expiresAt") };
            }
            return limits;
        }

        private static async Task<CodexRpcResult> TryRunCodexRpcAsync(string codexCmd, string codexHome, string accessToken)
        {
            if (!IsNetworkAvailable())
                return new CodexRpcResult { TransportError = true, StatusText = "Offline", HelpText = "Offline — showing last known limits." };
            return await Task.Run(() =>
            {
                var res = new CodexRpcResult();
                try
                {
                    if (string.IsNullOrEmpty(accessToken) && !IsCliAuthOk(codexCmd, "login status", "CODEX_HOME", codexHome))
                    {
                        res.StatusText = "Waiting for auth";
                        res.HelpText = "Run `codex login` to read ChatGPT/Codex plan limits.";
                        return res;
                    }
                    var psi = new ProcessStartInfo
                    {
                        FileName = codexCmd,
                        Arguments = "-s read-only -a on-request app-server",
                        RedirectStandardInput = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        StandardOutputEncoding = Encoding.UTF8,
                        StandardErrorEncoding = Encoding.UTF8
                    };
                    ApplyNoBrowserEnv(psi);
                    if (!string.IsNullOrEmpty(codexHome))
                        psi.EnvironmentVariables["CODEX_HOME"] = codexHome;
                    if (!string.IsNullOrEmpty(accessToken))
                        psi.EnvironmentVariables["CODEX_ACCESS_TOKEN"] = accessToken;

                    using (var p = Process.Start(psi))
                    {
                        var errTask = p.StandardError.ReadToEndAsync();
                        p.StandardInput.WriteLine("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"clientInfo\":{\"name\":\"agents-win11\",\"version\":\"1.0\"}}}");
                        p.StandardInput.Flush();

                        var initResp = ReadCodexRpcLine(p, 1, 8000);
                        if (initResp == null)
                        {
                            try { p.Kill(); } catch { }
                            res.TransportError = true;
                            res.StatusText = "Codex limits unavailable";
                            res.HelpText = "Codex app-server did not respond to initialize.";
                            return res;
                        }

                        p.StandardInput.WriteLine("{\"jsonrpc\":\"2.0\",\"method\":\"initialized\",\"params\":{}}");
                        p.StandardInput.WriteLine("{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"account/rateLimits/read\",\"params\":{}}");
                        p.StandardInput.Flush();

                        var limitsMsg = ReadCodexRpcLine(p, 2, 8000);
                        try { p.StandardInput.Close(); } catch { }
                        if (!p.WaitForExit(1500)) { try { p.Kill(); } catch { } }

                        if (limitsMsg == null)
                        {
                            res.TransportError = true;
                            res.StatusText = "Codex limits unavailable";
                            res.HelpText = "Codex app-server did not answer account/rateLimits/read.";
                            return res;
                        }
                        var errObj = JsonHelper.Dict(limitsMsg, "error");
                        if (errObj != null)
                        {
                            string emsg = JsonHelper.Str(errObj, "message");
                            res.StatusText = emsg.ToLowerInvariant().Contains("auth") ? "Waiting for auth" : "Codex limits unavailable";
                            res.HelpText = emsg;
                            return res;
                        }
                        var rpcResult = JsonHelper.Dict(limitsMsg, "result");
                        string plan;
                        ResetCreditsInfo credits;
                        var limits = ParseCodexRateLimits(rpcResult, out plan, out credits);
                        if (limits.Count == 0 && rpcResult == null)
                        {
                            res.StatusText = "Codex limits unavailable";
                            res.HelpText = "Codex app-server answered without rate limits.";
                            return res;
                        }
                        res.Ok = true;
                        res.Limits = limits;
                        res.TierLabel = string.IsNullOrEmpty(plan) ? "" : char.ToUpperInvariant(plan[0]) + plan.Substring(1);
                        res.ResetCredits = credits;
                        return res;
                    }
                }
                catch (Exception ex)
                {
                    res.StatusText = "Codex limits unavailable";
                    res.HelpText = ex.Message;
                    return res;
                }
            }).ConfigureAwait(false);
        }

        private static Dictionary<string, object> ReadCodexRpcLine(Process p, int expectedId, int timeoutMs)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                int rem = Math.Max(100, timeoutMs - (int)sw.ElapsedMilliseconds);
                var readTask = p.StandardOutput.ReadLineAsync();
                if (!readTask.Wait(rem)) return null;
                string line = readTask.Result;
                if (line == null) return null;
                var d = JsonHelper.ParseDict(line);
                if (d != null && d.ContainsKey("id") && JsonHelper.Long(d, "id", -1) == expectedId)
                    return d;
            }
            return null;
        }

        // ------------------------------------------------------------ Copilot (with gh auth token fallback)

        private static string TryGetGhAuthToken()
        {
            string gh = Launcher.FindCommand("gh");
            if (gh == null) return "";
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = gh,
                    Arguments = "auth token --hostname github.com",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                ApplyNoBrowserEnv(psi);
                using (var p = Process.Start(psi))
                {
                    var outTask = p.StandardOutput.ReadToEndAsync();
                    if (!p.WaitForExit(4000)) { try { p.Kill(); } catch { } return ""; }
                    return p.ExitCode == 0 && outTask.IsCompleted ? (outTask.Result ?? "").Trim() : "";
                }
            }
            catch { return ""; }
        }

        public static List<LimitWindow> ParseCopilotQuota(Dictionary<string, object> payload, out string planLabel, out bool isUnlimited)
        {
            planLabel = "";
            isUnlimited = false;
            var limits = new List<LimitWindow>();
            if (payload == null) return limits;

            string rawPlan = JsonHelper.Str(payload, "copilot_plan").Trim().ToLowerInvariant();
            switch (rawPlan)
            {
                case "individual": planLabel = "Individual"; break;
                case "individual_pro": planLabel = "Pro"; break;
                case "individual_pro_plus": planLabel = "Pro+"; break;
                case "business": planLabel = "Business"; break;
                case "enterprise": planLabel = "Enterprise"; break;
                case "free": planLabel = "Free"; break;
                default:
                    planLabel = string.IsNullOrEmpty(rawPlan) ? "" : char.ToUpperInvariant(rawPlan[0]) + rawPlan.Substring(1);
                    break;
            }

            var snaps = JsonHelper.Dict(payload, "quota_snapshots");
            var prem = snaps != null ? JsonHelper.Dict(snaps, "premium_interactions") : null;
            if (prem == null) return limits;
            if (JsonHelper.Bool(prem, "unlimited"))
            {
                isUnlimited = true;
                return limits;
            }

            double ent = JsonHelper.Num(prem, "entitlement");
            double used = JsonHelper.Num(prem, "credits_used");
            if (double.IsNaN(used) && !double.IsNaN(ent))
            {
                double rem = JsonHelper.Num(prem, "remaining");
                if (double.IsNaN(rem)) rem = JsonHelper.Num(prem, "quota_remaining");
                double pctRem = JsonHelper.Num(prem, "percent_remaining");
                if (!double.IsNaN(rem))
                    used = Math.Max(0, ent - rem);
                else if (!double.IsNaN(pctRem))
                    used = ent * Math.Max(0, 100.0 - pctRem) / 100.0;
            }
            if (!double.IsNaN(ent) && ent > 0 && !double.IsNaN(used))
            {
                limits.Add(new LimitWindow
                {
                    Label = "Monthly",
                    Title = "Monthly",
                    Percent = Clamp01(used / ent),
                    ResetsAt = JsonHelper.Str(payload, "quota_reset_date_utc")
                });
            }
            return limits;
        }

        private static Dictionary<string, object> TryReadCopilotUserCache(out long retrievedAtMs)
        {
            retrievedAtMs = 0;
            try
            {
                string cacheFile = Path.Combine(AppPaths.LocalAppData, "copilot", "copilot-user-cache.json");
                if (!File.Exists(cacheFile)) return null;
                var fi = new FileInfo(cacheFile);
                if (fi.Length > MaxDropInFileBytes) return null;

                // Copilot CLI writes JSONC (// comment header lines)
                var sb = new StringBuilder();
                foreach (var line in File.ReadLines(cacheFile, Encoding.UTF8))
                {
                    if (line.TrimStart().StartsWith("//")) continue;
                    sb.AppendLine(line);
                }
                var root = JsonHelper.ParseDict(sb.ToString());
                var map = JsonHelper.Dict(root, "copilotUserCache");
                if (map == null || map.Count == 0) return null;

                Dictionary<string, object> bestResp = null;
                DateTimeOffset bestTime = DateTimeOffset.MinValue;
                foreach (var kv in map)
                {
                    var entry = kv.Value as Dictionary<string, object>;
                    if (entry == null) continue;
                    var resp = JsonHelper.Dict(entry, "response");
                    if (resp == null) continue;
                    DateTimeOffset rt = DateTimeOffset.MinValue;
                    DateTimeOffset.TryParse(JsonHelper.Str(entry, "retrievedAt"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out rt);
                    if (bestResp == null || rt >= bestTime)
                    {
                        bestTime = rt;
                        bestResp = resp;
                    }
                }
                if (bestTime > DateTimeOffset.MinValue)
                    retrievedAtMs = bestTime.ToUnixTimeMilliseconds();
                return bestResp;
            }
            catch
            {
                return null;
            }
        }

        private static async Task<List<AgentRecord>> CollectCopilotAsync(List<StoredCredential> creds, bool force)
        {
            var list = new List<AgentRecord>();
            string copilotDir = Environment.GetEnvironmentVariable("COPILOT_HOME");
            if (string.IsNullOrWhiteSpace(copilotDir)) copilotDir = Path.Combine(AppPaths.UserHome, ".copilot");
            string copilotCacheFile = Path.Combine(AppPaths.LocalAppData, "copilot", "copilot-user-cache.json");
            string token = creds.Count > 0 ? creds[0].ApiKey : "";
            if (string.IsNullOrEmpty(token))
                token = Environment.GetEnvironmentVariable("COPILOT_QUOTA_TOKEN")
                     ?? Environment.GetEnvironmentVariable("GH_TOKEN")
                     ?? Environment.GetEnvironmentVariable("GITHUB_TOKEN") ?? "";
            if (string.IsNullOrEmpty(token))
                token = await Task.Run(() => TryGetGhAuthToken()).ConfigureAwait(false);

            bool hasLocalCache = File.Exists(copilotCacheFile);
            bool hasCopilot = Directory.Exists(copilotDir) || hasLocalCache || !string.IsNullOrEmpty(token) || Launcher.FindCommand("copilot") != null;
            if (!hasCopilot && creds.Count == 0) return list;

            var rec = new AgentRecord
            {
                Id = "copilot",
                Name = "Copilot",
                IconId = "copilot",
                LineId = "copilot",
                Ready = Directory.Exists(copilotDir) || hasLocalCache || creds.Count > 0 || !string.IsNullOrEmpty(token)
            };

            double localCreditsUsed = 0;
            if (Directory.Exists(copilotDir))
            {
                var copStats = new StatsAccumulator();
                localCreditsUsed = LocalScanners.ScanCopilotStore(copilotDir, copStats);
                copStats.ApplyTo(rec, false);
            }

            // Optional %LOCALAPPDATA%\Agents\copilot.json { "monthlyCredits": 1500, "remote": true }
            string cfgPath = Path.Combine(AppPaths.Root, "copilot.json");
            double monthlyBudget = 0;
            bool allowRemote = true;
            if (File.Exists(cfgPath))
            {
                var cfg = JsonHelper.ParseDict(File.ReadAllText(cfgPath, Encoding.UTF8));
                monthlyBudget = Math.Max(0, JsonHelper.Num(cfg, "monthlyCredits", 0));
                allowRemote = JsonHelper.Bool(cfg, "remote", true);
            }

            if (!allowRemote) token = "";

            string cacheKey = "copilot_primary";
            var cached = AppStorage.LoadCache(cacheKey);

            if (!string.IsNullOrEmpty(token))
            {
                bool fresh = !force && cached != null && (NowMs() - JsonHelper.Long(cached, "fetchedAtMs")) < ProbeMinIntervalMs;
                if (fresh)
                {
                    ApplyCachedLimits(rec, cached, false);
                }
                else
                {
                    var resp = await SendAsync(HttpMethod.Get, "https://api.github.com/copilot_internal/user",
                        new Dictionary<string, string> { { "Authorization", "Bearer " + token } }).ConfigureAwait(false);
                    if (resp.Status == 200)
                    {
                        string plan;
                        bool unlimited;
                        var limits = ParseCopilotQuota(JsonHelper.ParseDict(resp.Body), out plan, out unlimited);
                        if (!string.IsNullOrEmpty(plan)) rec.TierLabel = plan;
                        rec.Limits = limits;
                        rec.LimitsFetchedAtMs = NowMs();
                        SaveLimitsCache(cacheKey, limits, rec.TierLabel);
                        rec.Ready = true;
                    }
                    else if (resp.Status == 401 || resp.Status == 403)
                    {
                        if (cached != null) ApplyCachedLimits(rec, cached, true);
                        rec.UsageStatusText = "Sign-in expired";
                        rec.AuthHelpText = "Run `gh auth login` or update your GitHub token.";
                    }
                    else
                    {
                        if (cached != null) ApplyCachedLimits(rec, cached, true);
                        rec.RetryAdvised = resp.TransportError;
                        if (rec.Limits.Count == 0)
                            rec.UsageStatusText = "Copilot limits unavailable";
                    }
                }
            }
            else if (hasLocalCache)
            {
                // Read Copilot CLI's own cached quota response (zero secrets/tokens inside).
                long retrievedMs;
                var localResp = TryReadCopilotUserCache(out retrievedMs);
                if (localResp != null)
                {
                    string plan;
                    bool unlimited;
                    var limits = ParseCopilotQuota(localResp, out plan, out unlimited);
                    if (!string.IsNullOrEmpty(plan)) rec.TierLabel = plan;
                    rec.Limits = limits;
                    rec.LimitsFetchedAtMs = retrievedMs;
                    rec.LimitsStale = retrievedMs > 0 && (NowMs() - retrievedMs) > 15 * 60 * 1000;
                    if (limits.Count > 0)
                        SaveLimitsCache(cacheKey, limits, rec.TierLabel);
                }
            }

            if (rec.Limits.Count == 0 && monthlyBudget > 0 && localCreditsUsed >= 0)
            {
                var nextMonth = new DateTimeOffset(DateTime.UtcNow.Year, DateTime.UtcNow.Month, 1, 0, 0, 0, TimeSpan.Zero).AddMonths(1);
                rec.Limits.Add(new LimitWindow
                {
                    Label = "Monthly (est.)",
                    Title = "Monthly",
                    Percent = Clamp01(localCreditsUsed / monthlyBudget),
                    ResetsAt = nextMonth.ToString("o")
                });
            }

            if (rec.Limits.Count == 0 && string.IsNullOrEmpty(token) && !hasLocalCache && rec.Ready)
            {
                rec.UsageStatusText = "Waiting for auth";
                rec.AuthHelpText = "Sign in with Copilot CLI (`copilot login`), or run `gh auth login` / set COPILOT_QUOTA_TOKEN.";
            }

            if (rec.Ready) list.Add(rec);
            return list;
        }

        // ------------------------------------------------------------ Cursor (official Connect-RPC DashboardService port)

        public static List<LimitWindow> ParseCursorLimits(Dictionary<string, object> period, Dictionary<string, object> planInfo)
        {
            var limits = new List<LimitWindow>();
            if (period == null) return limits;
            var plan = JsonHelper.Dict(period, "planUsage") ?? new Dictionary<string, object>();
            var spend = JsonHelper.Dict(period, "spendLimitUsage") ?? new Dictionary<string, object>();

            long endMs = JsonHelper.Long(period, "billingCycleEnd");
            string cycleReset = endMs > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(endMs > 100000000000L ? endMs : endMs * 1000).ToUniversalTime().ToString("o") : "";

            string incPeriod = planInfo != null ? JsonHelper.Str(planInfo, "includedUsagePeriod").ToUpperInvariant() : "";
            bool isWeekly = incPeriod == "WEEKLY" || incPeriod == "INCLUDED_USAGE_PERIOD_WEEKLY"
                || (planInfo != null && JsonHelper.Long(planInfo, "includedUsagePeriod") == 2);
            string window = isWeekly ? "Weekly" : "Monthly";
            string incReset = cycleReset;
            if (isWeekly && planInfo != null)
            {
                long wr = JsonHelper.Long(planInfo, "includedUsageResetsAt");
                if (wr > 0) incReset = DateTimeOffset.FromUnixTimeMilliseconds(wr > 100000000000L ? wr : wr * 1000).ToUniversalTime().ToString("o");
            }

            foreach (var spec in new[]
            {
                new[] { "Included total", window, "totalPercentUsed" },
                new[] { "Auto models", "Auto models " + window, "autoPercentUsed" },
                new[] { "Named models", "Named models " + window, "apiPercentUsed" }
            })
            {
                if (!plan.ContainsKey(spec[2])) continue;
                double pct = JsonHelper.Num(plan, spec[2]);
                if (double.IsNaN(pct)) continue;
                limits.Add(new LimitWindow { Label = spec[0], Title = spec[1], Percent = Clamp01(pct / 100.0), ResetsAt = incReset });
            }

            double limCents = JsonHelper.Num(spend, "individualLimit", 0);
            if (!double.IsNaN(limCents) && limCents > 0)
            {
                double usedCents = Math.Max(0, JsonHelper.Num(spend, "individualUsed", 0));
                string lbl = string.Format(CultureInfo.InvariantCulture, "On-demand ${0:0.00} / ${1:0.00}", usedCents / 100.0, limCents / 100.0);
                limits.Add(new LimitWindow { Label = lbl, Title = lbl + " Monthly", Percent = Clamp01(usedCents / limCents), ResetsAt = cycleReset });
            }
            return limits;
        }

        private static async Task<Tuple<bool, string>> TryRunCursorAboutAsync(string cursorCmd)
        {
            if (string.IsNullOrEmpty(cursorCmd) || !File.Exists(cursorCmd) || !IsNetworkAvailable())
                return Tuple.Create(false, "");
            try
            {
                bool isScript = cursorCmd.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase)
                    || cursorCmd.EndsWith(".bat", StringComparison.OrdinalIgnoreCase);
                var psi = new ProcessStartInfo
                {
                    FileName = isScript ? "cmd.exe" : cursorCmd,
                    Arguments = isScript ? "/c \"\"" + cursorCmd + "\" about --format json\"" : "about --format json",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };
                ApplyNoBrowserEnv(psi);
                using (var p = Process.Start(psi))
                {
                    if (p == null) return Tuple.Create(false, "");
                    var outTask = p.StandardOutput.ReadToEndAsync();
                    var errTask = p.StandardError.ReadToEndAsync();
                    var done = await Task.Run(() => p.WaitForExit(10000)).ConfigureAwait(false);
                    if (!done)
                    {
                        try { p.Kill(); } catch { }
                        return Tuple.Create(false, "");
                    }
                    string stdout = await outTask.ConfigureAwait(false);
                    await errTask.ConfigureAwait(false);
                    bool loggedIn = false;
                    string tier = "";
                    string trimmed = (stdout ?? "").Trim();
                    if (trimmed.StartsWith("{"))
                    {
                        var jd = JsonHelper.ParseDict(trimmed);
                        tier = JsonHelper.Str(jd, "subscriptionTier");
                        string em = JsonHelper.Str(jd, "userEmail");
                        if (!string.IsNullOrEmpty(em) && em.Contains("@")) loggedIn = true;
                        if (!string.IsNullOrEmpty(tier)) loggedIn = true;
                    }
                    if (!loggedIn && string.IsNullOrEmpty(tier))
                    {
                        foreach (var raw in (stdout ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                        {
                            string line = raw.Trim();
                            if (line.StartsWith("Subscription Tier", StringComparison.OrdinalIgnoreCase))
                            {
                                tier = line.Substring("Subscription Tier".Length).Trim();
                            }
                            else if (line.StartsWith("User Email", StringComparison.OrdinalIgnoreCase))
                            {
                                string em = line.Substring("User Email".Length).Trim();
                                if (!string.IsNullOrEmpty(em) && em.Contains("@")) loggedIn = true;
                            }
                        }
                        if (!string.IsNullOrEmpty(tier)) loggedIn = true;
                    }
                    return Tuple.Create(loggedIn, tier);
                }
            }
            catch
            {
                return Tuple.Create(false, "");
            }
        }

        private static async Task<List<AgentRecord>> CollectCursorAsync(List<StoredCredential> creds, bool force)
        {
            var list = new List<AgentRecord>();
            string cursorDb = Path.Combine(AppPaths.AppData, "Cursor", "User", "globalStorage", "state.vscdb");
            string cursorAuth = Path.Combine(AppPaths.UserHome, ".config", "cursor", "auth.json");
            if (!File.Exists(cursorAuth)) cursorAuth = Path.Combine(AppPaths.AppData, "cursor", "auth.json");
            string cursorCmd = Launcher.FindCommand("cursor-agent");
            string token = creds.Count > 0 ? creds[0].ApiKey : (Environment.GetEnvironmentVariable("CURSOR_AUTH_TOKEN") ?? "");
            if (string.IsNullOrEmpty(token) && File.Exists(cursorAuth))
            {
                var d = JsonHelper.ParseDict(File.ReadAllText(cursorAuth));
                token = JsonHelper.Str(d, "accessToken");
            }
            if (string.IsNullOrEmpty(token))
                token = LocalScanners.TryReadCursorIdeToken();
            if (creds.Count == 0 && string.IsNullOrEmpty(token) && !File.Exists(cursorDb) && cursorCmd == null) return list;

            var rec = new AgentRecord
            {
                Id = "cursor",
                Name = "Cursor",
                IconId = "cursor",
                LineId = "cursor",
                Scope = "account",
                HasPromptStats = false,
                Ready = true
            };
            string cacheKey = "cursor_primary";
            var cached = AppStorage.LoadCache(cacheKey);
            if (string.IsNullOrEmpty(token))
            {
                // Windows Cursor CLI keeps its token in auth.dpapi (os-secret-store).
                // Query the official `cursor-agent about` command for live login & subscription tier.
                bool cliFresh = !force && cached != null && (NowMs() - JsonHelper.Long(cached, "fetchedAtMs")) < ProbeMinIntervalMs
                    && !string.IsNullOrEmpty(JsonHelper.Str(cached, "plan"));
                if (cliFresh)
                {
                    rec.TierLabel = JsonHelper.Str(cached, "plan");
                    rec.UsageStatusText = string.Equals(rec.TierLabel, "Free", StringComparison.OrdinalIgnoreCase)
                        ? "Free tier"
                        : "Signed in (limits need token)";
                    rec.AuthHelpText = string.Equals(rec.TierLabel, "Free", StringComparison.OrdinalIgnoreCase)
                        ? "Signed in on Cursor Free tier. Upgrade or set CURSOR_AUTH_TOKEN to show paid quota bars."
                        : "Cursor CLI stores credentials in Windows secret store. Set CURSOR_AUTH_TOKEN or use Cursor IDE to show quota bars.";
                }
                else if (!IsNetworkAvailable() || (!force && NowMs() < _cursorFailCooldownUntilMs))
                {
                    string cachedPlan = cached != null ? JsonHelper.Str(cached, "plan") : "";
                    if (!string.IsNullOrEmpty(cachedPlan))
                    {
                        rec.TierLabel = cachedPlan;
                        rec.UsageStatusText = string.Equals(rec.TierLabel, "Free", StringComparison.OrdinalIgnoreCase)
                            ? "Free tier"
                            : "Signed in (limits need token)";
                        rec.AuthHelpText = !IsNetworkAvailable()
                            ? "Offline — showing last known tier."
                            : "Cursor CLI stores credentials in Windows secret store.";
                    }
                    else
                    {
                        rec.UsageStatusText = !IsNetworkAvailable() ? "Offline" : "Waiting for auth";
                        rec.AuthHelpText = !IsNetworkAvailable()
                            ? "No internet connection."
                            : "Run `cursor-agent login` or paste CURSOR_AUTH_TOKEN.";
                    }
                }
                else if (cursorCmd != null)
                {
                    var about = await TryRunCursorAboutAsync(cursorCmd).ConfigureAwait(false);
                    if (about.Item1)
                    {
                        _cursorFailCooldownUntilMs = 0;
                        rec.TierLabel = string.IsNullOrEmpty(about.Item2) ? "Free" : about.Item2;
                        SaveLimitsCache(cacheKey, new List<LimitWindow>(), rec.TierLabel);
                        rec.UsageStatusText = string.Equals(rec.TierLabel, "Free", StringComparison.OrdinalIgnoreCase)
                            ? "Free tier"
                            : "Signed in (limits need token)";
                        rec.AuthHelpText = string.Equals(rec.TierLabel, "Free", StringComparison.OrdinalIgnoreCase)
                            ? "Signed in on Cursor Free tier. Upgrade or set CURSOR_AUTH_TOKEN to show paid quota bars."
                            : "Cursor CLI stores credentials in Windows secret store. Set CURSOR_AUTH_TOKEN or use Cursor IDE to show quota bars.";
                    }
                    else
                    {
                        _cursorFailCooldownUntilMs = NowMs() + CliFailCooldownMs;
                        rec.UsageStatusText = "Waiting for auth";
                        rec.AuthHelpText = "Run `cursor-agent login` or paste CURSOR_AUTH_TOKEN.";
                    }
                }
                else
                {
                    rec.UsageStatusText = "Waiting for auth";
                    rec.AuthHelpText = "Run `cursor-agent login` or paste CURSOR_AUTH_TOKEN.";
                }
                list.Add(rec);
                return list;
            }

            bool fresh = !force && cached != null && (NowMs() - JsonHelper.Long(cached, "fetchedAtMs")) < ProbeMinIntervalMs;
            if (fresh)
            {
                ApplyCachedLimits(rec, cached, false);
            }
            else
            {
                var headers = new Dictionary<string, string>
                {
                    { "Authorization", "Bearer " + token },
                    { "Connect-Protocol-Version", "1" },
                    { "x-cursor-client-type", "cli" }
                };
                var periodResp = await SendAsync(HttpMethod.Post, "https://api2.cursor.sh/aiserver.v1.DashboardService/GetCurrentPeriodUsage", headers, "{}").ConfigureAwait(false);
                if (periodResp.Status == 200)
                {
                    var period = JsonHelper.ParseDict(periodResp.Body);
                    Dictionary<string, object> planInfo = null;
                    var planResp = await SendAsync(HttpMethod.Post, "https://api2.cursor.sh/aiserver.v1.DashboardService/GetPlanInfo", headers, "{}").ConfigureAwait(false);
                    if (planResp.Status == 200)
                    {
                        var pd = JsonHelper.ParseDict(planResp.Body);
                        planInfo = JsonHelper.Dict(pd, "planInfo");
                        string pName = planInfo != null ? JsonHelper.Str(planInfo, "planName") : "";
                        if (!string.IsNullOrEmpty(pName)) rec.TierLabel = pName;
                    }
                    var limits = ParseCursorLimits(period, planInfo);
                    if (string.IsNullOrEmpty(rec.TierLabel) && limits.Count == 0)
                        rec.TierLabel = "Free";
                    rec.Limits = limits;
                    rec.LimitsFetchedAtMs = NowMs();
                    SaveLimitsCache(cacheKey, limits, rec.TierLabel);

                    // Fetch last 7 days aggregated token counts (GetAggregatedUsageEvents)
                    var aggStart = new DateTimeOffset(DateTime.Today.AddDays(-6), DateTimeOffset.Now.Offset).ToUnixTimeMilliseconds();
                    var aggEnd = NowMs();
                    string aggBody = "{\"startDate\":\"" + aggStart + "\",\"endDate\":\"" + aggEnd + "\"}";
                    var aggResp = await SendAsync(HttpMethod.Post, "https://api2.cursor.sh/aiserver.v1.DashboardService/GetAggregatedUsageEvents", headers, aggBody).ConfigureAwait(false);
                    if (aggResp.Status == 200)
                    {
                        var aggs = JsonHelper.Arr(JsonHelper.ParseDict(aggResp.Body), "aggregations");
                        if (aggs != null)
                        {
                            long tot = 0;
                            foreach (var ao in aggs)
                            {
                                var a = ao as Dictionary<string, object>;
                                if (a == null) continue;
                                long tok = JsonHelper.Long(a, "totalInputTokens") + JsonHelper.Long(a, "totalOutputTokens")
                                    + JsonHelper.Long(a, "totalCacheReadTokens") + JsonHelper.Long(a, "totalCacheWriteTokens");
                                if (tok <= 0) continue;
                                tot += tok;
                                string mn = JsonHelper.Str(a, "modelIntent");
                                if (string.IsNullOrEmpty(mn)) mn = "cursor";
                                ModelTokenBucket mb;
                                if (!rec.ModelUsage.TryGetValue(mn, out mb)) { mb = new ModelTokenBucket(); rec.ModelUsage[mn] = mb; }
                                mb.InputTokens += JsonHelper.Long(a, "totalInputTokens");
                                mb.OutputTokens += JsonHelper.Long(a, "totalOutputTokens");
                                mb.CacheReadInputTokens += JsonHelper.Long(a, "totalCacheReadTokens");
                                mb.CacheCreationInputTokens += JsonHelper.Long(a, "totalCacheWriteTokens");
                            }
                            if (tot > 0)
                                rec.RecentDays.Add(new DayTokens { Date = DateTime.Today.ToString("yyyy-MM-dd"), MessageCount = tot });
                        }
                    }
                }
                else if (periodResp.Status == 401 || periodResp.Status == 403)
                {
                    if (cached != null) ApplyCachedLimits(rec, cached, true);
                    rec.UsageStatusText = "Sign-in expired";
                    rec.AuthHelpText = "Run `cursor-agent login` to refresh your Cursor session.";
                }
                else
                {
                    if (cached != null) ApplyCachedLimits(rec, cached, true);
                    rec.RetryAdvised = periodResp.TransportError;
                    if (rec.Limits.Count == 0)
                        rec.UsageStatusText = "Cursor limits unavailable";
                }
            }
            list.Add(rec);
            return list;
        }

        // ------------------------------------------------------------ Grok (billing + monthly + local usage.json)

        private static double GrokAmount(Dictionary<string, object> d, string key)
        {
            if (d == null || !d.ContainsKey(key) || d[key] == null) return double.NaN;
            var sub = d[key] as Dictionary<string, object>;
            if (sub != null)
            {
                if (!sub.ContainsKey("val") || sub["val"] == null) return 0; // proto3 zero omission
                return JsonHelper.Num(sub, "val", 0);
            }
            return JsonHelper.Num(d, key);
        }

        public static LimitWindow ParseGrokCreditsLimit(Dictionary<string, object> data, bool unified = true)
        {
            var cfg = JsonHelper.Dict(data, "config");
            var period = cfg != null ? JsonHelper.Dict(cfg, "currentPeriod") : null;
            if (cfg == null || period == null) return null;
            string endIso = JsonHelper.Str(period, "end");
            DateTimeOffset endDt;
            bool hasEnd = DateTimeOffset.TryParse(endIso, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out endDt);
            double used;
            if (!cfg.ContainsKey("creditUsagePercent") || cfg["creditUsagePercent"] == null)
            {
                if (unified && JsonHelper.Bool(cfg, "isUnifiedBillingUser")) return null;
                if (hasEnd && endDt <= DateTimeOffset.UtcNow) return null;
                used = 0;
            }
            else
            {
                used = GrokAmount(cfg, "creditUsagePercent");
                if (double.IsNaN(used)) return null;
            }
            string pType = JsonHelper.Str(period, "type").ToUpperInvariant();
            string lbl = pType.Contains("WEEK") ? "Weekly" : "Monthly";
            return new LimitWindow { Label = lbl, Title = lbl, Percent = Clamp01(used / 100.0), ResetsAt = hasEnd ? endDt.ToUniversalTime().ToString("o") : "" };
        }

        public static LimitWindow ParseGrokMonthlyLimit(Dictionary<string, object> data)
        {
            var cfg = JsonHelper.Dict(data, "config");
            if (cfg == null) return null;
            double quota = GrokAmount(cfg, "monthlyLimit");
            double used = GrokAmount(cfg, "used");
            if (double.IsNaN(quota) || quota <= 0 || double.IsNaN(used)) return null;
            string endIso = JsonHelper.Str(cfg, "billingPeriodEnd");
            return new LimitWindow { Label = "Monthly", Title = "Monthly", Percent = Clamp01(used / quota), ResetsAt = endIso };
        }

        private static async Task<List<AgentRecord>> CollectGrokAsync(List<StoredCredential> creds, bool force)
        {
            var list = new List<AgentRecord>();
            string primaryHome = Environment.GetEnvironmentVariable("GROK_HOME");
            if (string.IsNullOrWhiteSpace(primaryHome)) primaryHome = Path.Combine(AppPaths.UserHome, ".grok");
            var accounts = new List<StoredCredential>(creds);
            if (accounts.Count == 0 && File.Exists(Path.Combine(primaryHome, "auth.json")))
                accounts.Add(new StoredCredential { Id = "primary", ProviderId = "grok", Active = true });

            foreach (var acc in accounts)
            {
                bool isPrimary = IsPrimaryId("grok", acc.Id);
                string home = isPrimary ? primaryHome : AppStorage.GetAccountHome("grok", acc.Id);
                string token = acc.ApiKey;
                string refreshTok = "";
                string expiresAt = "";
                string authPath = Path.Combine(home, "auth.json");
                if (File.Exists(authPath))
                {
                    var d = JsonHelper.ParseDict(File.ReadAllText(authPath));
                    if (string.IsNullOrEmpty(token)) token = JsonHelper.Str(d, "accessToken");
                    if (string.IsNullOrEmpty(token)) token = JsonHelper.Str(d, "key");
                    refreshTok = JsonHelper.Str(d, "refresh_token");
                    expiresAt = JsonHelper.Str(d, "expires_at");
                    if (string.IsNullOrEmpty(token))
                    {
                        foreach (var kv in d)
                        {
                            var entry = kv.Value as Dictionary<string, object>;
                            if (entry == null) continue;
                            token = JsonHelper.Str(entry, "key");
                            refreshTok = JsonHelper.Str(entry, "refresh_token");
                            expiresAt = JsonHelper.Str(entry, "expires_at");
                            if (!string.IsNullOrEmpty(token)) break;
                        }
                    }
                }
                string tier = "";
                string settingsCache = Path.Combine(home, "settings_cache.json");
                if (File.Exists(settingsCache))
                {
                    var sc = JsonHelper.ParseDict(File.ReadAllText(settingsCache));
                    var payload = JsonHelper.ParseDict(JsonHelper.Str(sc, "payload"));
                    var settings = JsonHelper.Dict(payload, "settings");
                    if (settings != null) tier = JsonHelper.Str(settings, "subscription_tier_display");
                }

                var rec = new AgentRecord
                {
                    Id = "grok",
                    Name = "Grok",
                    IconId = "grok",
                    LineId = accounts.Count > 1 || !isPrimary ? "grok:" + acc.Id : "grok",
                    TierLabel = tier,
                    Ready = !string.IsNullOrEmpty(token) || Directory.Exists(Path.Combine(home, "sessions")),
                    Account = accounts.Count > 1 || !string.IsNullOrEmpty(acc.Label) ? new AccountEntry
                    {
                        Id = acc.Id, Label = acc.Label, Email = acc.Email, Active = acc.Active, Primary = isPrimary, HomeDir = home
                    } : null
                };
                if (!rec.Ready) continue;

                var grokStats = new StatsAccumulator();
                LocalScanners.ScanGrokSessions(home, grokStats);
                grokStats.ApplyTo(rec, false);

                if (string.IsNullOrEmpty(token))
                {
                    rec.UsageStatusText = "Waiting for auth";
                    rec.AuthHelpText = "Start Grok, or run `grok login`, to sign in.";
                    list.Add(rec);
                    continue;
                }

                string cacheKey = "grok_" + acc.Id;
                var cached = AppStorage.LoadCache(cacheKey);
                DateTimeOffset expDt = DateTimeOffset.MinValue;
                bool accessLapsed = !string.IsNullOrEmpty(expiresAt)
                    && DateTimeOffset.TryParse(expiresAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out expDt)
                    && expDt <= DateTimeOffset.UtcNow;

                if (accessLapsed)
                {
                    if (cached != null) ApplyCachedLimits(rec, cached, true);
                    bool withinRefresh = !string.IsNullOrEmpty(refreshTok)
                        && (DateTimeOffset.UtcNow - expDt).TotalSeconds < GrokRefreshLifetimeSec;
                    rec.UsageStatusText = withinRefresh ? "Limits paused" : "Sign-in expired";
                    rec.AuthHelpText = withinRefresh
                        ? "Grok's access token has lapsed. Start Grok to refresh it; signing in again is not needed."
                        : "Grok's saved sign-in expired. Start Grok to refresh it.";
                }
                else if (!force && cached != null && (NowMs() - JsonHelper.Long(cached, "fetchedAtMs")) < ProbeMinIntervalMs)
                {
                    ApplyCachedLimits(rec, cached, false);
                }
                else
                {
                    var headers = new Dictionary<string, string> { { "Authorization", "Bearer " + token } };
                    var credResp = await SendAsync(HttpMethod.Get, "https://cli-chat-proxy.grok.com/v1/billing?format=credits", headers).ConfigureAwait(false);
                    if (credResp.Status == 200)
                    {
                        var credData = JsonHelper.ParseDict(credResp.Body);
                        var weekly = ParseGrokCreditsLimit(credData, true);
                        var limits = new List<LimitWindow>();
                        if (weekly == null)
                        {
                            var monthlyResp = await SendAsync(HttpMethod.Get, "https://cli-chat-proxy.grok.com/v1/billing", headers).ConfigureAwait(false);
                            if (monthlyResp.Status == 200)
                            {
                                var mData = JsonHelper.ParseDict(monthlyResp.Body);
                                var ml = ParseGrokMonthlyLimit(mData);
                                if (ml != null) limits.Add(ml);
                                else
                                {
                                    var fallbackW = ParseGrokCreditsLimit(credData, false);
                                    if (fallbackW != null) limits.Add(fallbackW);
                                }
                            }
                        }
                        else
                        {
                            limits.Add(weekly);
                            var cfg = JsonHelper.Dict(credData, "config");
                            if (cfg != null && JsonHelper.Bool(cfg, "isUnifiedBillingUser") && weekly.Label == "Weekly")
                            {
                                var monthlyResp = await SendAsync(HttpMethod.Get, "https://cli-chat-proxy.grok.com/v1/billing", headers).ConfigureAwait(false);
                                if (monthlyResp.Status == 200)
                                {
                                    var ml = ParseGrokMonthlyLimit(JsonHelper.ParseDict(monthlyResp.Body));
                                    if (ml != null) limits.Add(ml);
                                }
                            }
                        }
                        if (limits.Count > 0)
                        {
                            var gCfg = JsonHelper.Dict(credData, "config");
                            var gPre = gCfg != null ? JsonHelper.Dict(gCfg, "prepaidBalance") : null;
                            var gCap = gCfg != null ? JsonHelper.Dict(gCfg, "onDemandCap") : null;
                            double preVal = gPre != null ? JsonHelper.Num(gPre, "val", 0) : 0;
                            double capVal = gCap != null ? JsonHelper.Num(gCap, "val", 0) : 0;
                            bool freeUnified = gCfg != null && JsonHelper.Bool(gCfg, "isUnifiedBillingUser") && preVal <= 0 && capVal <= 0;
                            if (string.IsNullOrEmpty(rec.TierLabel) && freeUnified)
                                rec.TierLabel = "Free";
                            rec.Limits = limits;
                            rec.LimitsFetchedAtMs = NowMs();
                            SaveLimitsCache(cacheKey, limits, rec.TierLabel);
                        }
                        else if (cached != null)
                        {
                            ApplyCachedLimits(rec, cached, true);
                        }
                        else
                        {
                            var cfgObj = JsonHelper.Dict(credData, "config");
                            var prepaidObj = cfgObj != null ? JsonHelper.Dict(cfgObj, "prepaidBalance") : null;
                            double prepaidVal = prepaidObj != null ? JsonHelper.Num(prepaidObj, "val", 0) : 0;
                            if (!double.IsNaN(prepaidVal) && prepaidVal > 0)
                            {
                                rec.Balance = new BalanceInfo { Remaining = prepaidVal, Funded = prepaidVal, Currency = "USD" };
                            }
                            else
                            {
                                rec.UsageStatusText = "No active subscription";
                                rec.AuthHelpText = "Signed in, but no active Grok Build plan or credits were found.";
                            }
                        }
                    }
                    else if (credResp.Status == 401 || credResp.Status == 403)
                    {
                        if (cached != null) ApplyCachedLimits(rec, cached, true);
                        rec.UsageStatusText = "Sign-in expired";
                        rec.AuthHelpText = "Run `grok login` to renew session.";
                    }
                    else
                    {
                        if (cached != null) ApplyCachedLimits(rec, cached, true);
                        rec.RetryAdvised = credResp.TransportError;
                        if (rec.Limits.Count == 0)
                            rec.UsageStatusText = "Grok limits unavailable";
                    }
                }
                list.Add(rec);
            }
            return list;
        }

        // ------------------------------------------------------------ OpenRouter (with Tier-2 /activity 30-day spend sparkline)

        private static async Task<List<AgentRecord>> CollectOpenRouterAsync(List<StoredCredential> creds, bool force)
        {
            var list = new List<AgentRecord>();
            var accounts = new List<StoredCredential>(creds);
            string envKey = Environment.GetEnvironmentVariable("OPENROUTER_API_KEY") ?? "";
            string envMgmt = Environment.GetEnvironmentVariable("OPENROUTER_MANAGEMENT_KEY") ?? "";
            if (accounts.Count == 0 && (!string.IsNullOrEmpty(envKey) || !string.IsNullOrEmpty(envMgmt)))
                accounts.Add(new StoredCredential { Id = "primary", ProviderId = "openrouter", ApiKey = envKey, ManagementKey = envMgmt, Active = true });

            foreach (var acc in accounts)
            {
                string key = !string.IsNullOrEmpty(acc.ApiKey) ? acc.ApiKey : envKey;
                string mgmt = !string.IsNullOrEmpty(acc.ManagementKey) ? acc.ManagementKey : envMgmt;
                if (string.IsNullOrEmpty(key) && string.IsNullOrEmpty(mgmt)) continue;

                var rec = new AgentRecord
                {
                    Id = "openrouter",
                    Name = "OpenRouter",
                    IconId = "openrouter",
                    LineId = accounts.Count > 1 ? "openrouter:" + acc.Id : "openrouter",
                    TierLabel = "Prepaid",
                    Ready = true,
                    HasPromptStats = false,
                    Account = accounts.Count > 1 || !string.IsNullOrEmpty(acc.Label) ? new AccountEntry
                    {
                        Id = acc.Id, Label = acc.Label, Active = acc.Active, Primary = IsPrimaryId("openrouter", acc.Id)
                    } : null
                };

                string creditsKey = !string.IsNullOrEmpty(mgmt) ? mgmt : key;
                var credResp = await SendAsync(HttpMethod.Get, "https://openrouter.ai/api/v1/credits",
                    new Dictionary<string, string> { { "Authorization", "Bearer " + creditsKey } }).ConfigureAwait(false);
                if (credResp.Status == 200)
                {
                    var d = JsonHelper.Dict(JsonHelper.ParseDict(credResp.Body), "data");
                    if (d != null)
                    {
                        double total = JsonHelper.Num(d, "total_credits", 0);
                        double used = JsonHelper.Num(d, "total_usage", 0);
                        if (total <= 0)
                            rec.TierLabel = "Free";
                        rec.Balance = new BalanceInfo
                        {
                            Funded = total,
                            Spent = used,
                            Remaining = Math.Max(0, total - used),
                            Currency = "USD",
                            Estimated = false
                        };
                    }
                }

                if (!string.IsNullOrEmpty(key))
                {
                    var keyResp = await SendAsync(HttpMethod.Get, "https://openrouter.ai/api/v1/key",
                        new Dictionary<string, string> { { "Authorization", "Bearer " + key } }).ConfigureAwait(false);
                    if (keyResp.Status == 200)
                    {
                        var d = JsonHelper.Dict(JsonHelper.ParseDict(keyResp.Body), "data");
                        if (d != null)
                        {
                            double limit = JsonHelper.Num(d, "limit");
                            double usage = JsonHelper.Num(d, "usage", 0);
                            if (!double.IsNaN(limit) && limit > 0)
                            {
                                string lr = JsonHelper.Str(d, "limit_reset");
                                rec.Limits.Add(new LimitWindow
                                {
                                    Label = "Key limit",
                                    Title = string.IsNullOrEmpty(lr) ? "Key limit" : lr,
                                    Percent = Clamp01(usage / limit)
                                });
                            }
                        }
                    }
                    else if (keyResp.Status == 401 || keyResp.Status == 403)
                    {
                        rec.UsageStatusText = "Sign-in expired";
                        rec.AuthHelpText = "OpenRouter rejected the saved API key.";
                    }
                }

                // Tier 2: management key unlocks 30-day /activity spend + token history
                if (!string.IsNullOrEmpty(mgmt))
                {
                    var actResp = await SendAsync(HttpMethod.Get, "https://openrouter.ai/api/v1/activity",
                        new Dictionary<string, string> { { "Authorization", "Bearer " + mgmt } }).ConfigureAwait(false);
                    if (actResp.Status == 200)
                    {
                        var items = JsonHelper.Arr(JsonHelper.ParseDict(actResp.Body), "data");
                        if (items != null) ApplyOpenRouterActivity(rec, items);
                    }
                }

                list.Add(rec);
            }
            return list;
        }

        private static void ApplyOpenRouterActivity(AgentRecord rec, object[] items)
        {
            DateTime today = DateTime.Today;
            string todayKey = today.ToString("yyyy-MM-dd");
            var spendByDay = new Dictionary<string, double>(StringComparer.Ordinal);
            var recentByDay = new Dictionary<string, long>(StringComparer.Ordinal);
            for (int i = 29; i >= 0; i--) spendByDay[today.AddDays(-i).ToString("yyyy-MM-dd")] = 0;
            for (int i = 6; i >= 0; i--) recentByDay[today.AddDays(-i).ToString("yyyy-MM-dd")] = 0;

            foreach (var raw in items)
            {
                var row = raw as Dictionary<string, object>;
                if (row == null) continue;
                string dayRaw = JsonHelper.Str(row, "date").Trim();
                string dk = dayRaw.Length >= 10 ? dayRaw.Substring(0, 10) : "";
                double cost = Math.Max(0, JsonHelper.Num(row, "usage", 0));
                if (spendByDay.ContainsKey(dk)) spendByDay[dk] += cost;

                long promptTok = Math.Max(0, JsonHelper.Long(row, "prompt_tokens"));
                long compTok = Math.Max(JsonHelper.Long(row, "completion_tokens"), JsonHelper.Long(row, "reasoning_tokens"));
                long total = promptTok + compTok;
                if (total <= 0) continue;

                string model = JsonHelper.Str(row, "model_permaslug");
                if (string.IsNullOrEmpty(model)) model = JsonHelper.Str(row, "model");
                int slash = model.LastIndexOf('/');
                if (slash >= 0 && slash < model.Length - 1) model = model.Substring(slash + 1);
                if (string.IsNullOrEmpty(model)) model = "openrouter";

                ModelTokenBucket b;
                if (!rec.ModelUsage.TryGetValue(model, out b)) { b = new ModelTokenBucket(); rec.ModelUsage[model] = b; }
                b.InputTokens += promptTok;
                b.OutputTokens += compTok;
                if (recentByDay.ContainsKey(dk)) recentByDay[dk] += total;
                if (dk == todayKey) rec.TodayTotalTokens += total;
            }

            var days = new List<double>();
            double sum = 0;
            bool anySpend = false;
            for (int i = 29; i >= 0; i--)
            {
                double v = Math.Round(spendByDay[today.AddDays(-i).ToString("yyyy-MM-dd")], 4);
                if (v > 0) anySpend = true;
                sum += v;
                days.Add(v);
            }
            if (anySpend)
                rec.Spend = new SpendInfo { Amount = Math.Round(sum, 4), Cap = 0, Currency = "USD", Days = days, Estimated = false };
            for (int i = 6; i >= 0; i--)
            {
                string dk = today.AddDays(-i).ToString("yyyy-MM-dd");
                if (recentByDay[dk] > 0)
                    rec.RecentDays.Add(new DayTokens { Date = dk, MessageCount = recentByDay[dk] });
            }
        }

        // ------------------------------------------------------------ DeepSeek

        private static async Task<List<AgentRecord>> CollectDeepSeekAsync(List<StoredCredential> creds, bool force)
        {
            var list = new List<AgentRecord>();
            string key = creds.Count > 0 ? creds[0].ApiKey : (Environment.GetEnvironmentVariable("DEEPSEEK_API_KEY") ?? "");
            if (string.IsNullOrEmpty(key)) return list;

            var rec = new AgentRecord
            {
                Id = "deepseek",
                Name = "DeepSeek",
                IconId = "deepseek",
                LineId = "deepseek",
                TierLabel = "Prepaid",
                Ready = true,
                HasPromptStats = false
            };

            var resp = await SendAsync(HttpMethod.Get, "https://api.deepseek.com/user/balance",
                new Dictionary<string, string> { { "Authorization", "Bearer " + key } }).ConfigureAwait(false);
            if (resp.Status == 200)
            {
                var d = JsonHelper.ParseDict(resp.Body);
                var infos = JsonHelper.Arr(d, "balance_infos");
                if (infos != null && infos.Length > 0)
                {
                    Dictionary<string, object> chosen = infos[0] as Dictionary<string, object>;
                    foreach (var item in infos)
                    {
                        var info = item as Dictionary<string, object>;
                        if (JsonHelper.Num(info, "total_balance", 0) > 0) { chosen = info; break; }
                    }
                    if (chosen != null)
                    {
                        double rem = JsonHelper.Num(chosen, "total_balance", 0);
                        string cur = JsonHelper.Str(chosen, "currency", "USD");
                        rec.Balance = new BalanceInfo { Remaining = rem, Currency = cur, Estimated = false };
                        if (!JsonHelper.Bool(d, "is_available", true) || rem <= 0)
                        {
                            rec.UsageStatusText = "Out of credits";
                            rec.AuthHelpText = "Top up your DeepSeek balance at platform.deepseek.com.";
                        }
                    }
                }
            }
            else if (resp.Status == 401 || resp.Status == 403)
            {
                rec.UsageStatusText = "Sign-in expired";
                rec.AuthHelpText = "DeepSeek rejected the saved API key.";
            }

            var dsStats = new StatsAccumulator();
            LocalScanners.ScanPiSessions(p => string.Equals(p, "deepseek", StringComparison.OrdinalIgnoreCase), dsStats);
            LocalScanners.ScanOpenCodeDb(p => string.Equals(p, "deepseek", StringComparison.OrdinalIgnoreCase), dsStats);
            dsStats.ApplyTo(rec, true);

            list.Add(rec);
            return list;
        }

        // ------------------------------------------------------------ Fireworks (30d spend + monthly cap)

        private static double FireworksMoney(Dictionary<string, object> obj)
        {
            if (obj == null) return 0;
            double units = JsonHelper.Num(obj, "units", 0);
            double nanos = JsonHelper.Num(obj, "nanos", 0);
            double amt = units + nanos / 1e9;
            return double.IsNaN(amt) || double.IsInfinity(amt) || amt < 0 ? 0 : amt;
        }

        private static async Task<List<AgentRecord>> CollectFireworksAsync(List<StoredCredential> creds, bool force)
        {
            var list = new List<AgentRecord>();
            string key = creds.Count > 0 ? creds[0].ApiKey : (Environment.GetEnvironmentVariable("FIREWORKS_API_KEY") ?? "");
            if (string.IsNullOrEmpty(key)) return list;

            var rec = new AgentRecord
            {
                Id = "fireworks",
                Name = "Fireworks",
                IconId = "fireworks",
                LineId = "fireworks",
                TierLabel = "Pay as you go",
                Ready = true,
                HasPromptStats = false
            };

            string cacheKey = "fireworks_primary";
            var cached = AppStorage.LoadCache(cacheKey);
            var headers = new Dictionary<string, string> { { "Authorization", "Bearer " + key } };
            var resp = await SendAsync(HttpMethod.Get, "https://api.fireworks.ai/v1/accounts", headers).ConfigureAwait(false);
            if (resp.Status == 200)
            {
                var accBody = JsonHelper.ParseDict(resp.Body);
                var accs = JsonHelper.Arr(accBody, "accounts");
                string accountId = Environment.GetEnvironmentVariable("FIREWORKS_ACCOUNT_ID") ?? "";
                if (accs != null && accs.Length == 1)
                {
                    var a0 = accs[0] as Dictionary<string, object>;
                    if (a0 != null)
                    {
                        string name = JsonHelper.Str(a0, "name");
                        int idx = name.LastIndexOf('/');
                        if (string.IsNullOrEmpty(accountId))
                            accountId = idx >= 0 ? name.Substring(idx + 1) : name;
                        long tier = JsonHelper.Long(a0, "ratelimitTier");
                        if (tier > 0) rec.TierLabel = "Tier " + tier;
                    }
                }
                if (!string.IsNullOrEmpty(accountId) && Launcher.IsSafeIdentifier(accountId))
                {
                    string qId = Uri.EscapeDataString(accountId);
                    var nowUtc = DateTimeOffset.UtcNow;
                    var startUtc = new DateTimeOffset(nowUtc.Year, nowUtc.Month, nowUtc.Day, 0, 0, 0, TimeSpan.Zero).AddDays(-29);
                    string body = "{\"startTime\":\"" + startUtc.ToString("yyyy-MM-ddTHH:mm:ssZ") + "\",\"endTime\":\"" + nowUtc.ToString("yyyy-MM-ddTHH:mm:ssZ") + "\",\"scope\":\"ACCOUNT\",\"groupBy\":[\"DAY\"]}";
                    var days = new List<double>(new double[30]);
                    var costResp = await SendAsync(HttpMethod.Post, "https://api.fireworks.ai/v1/accounts/" + qId + "/usageCosts:query", headers, body).ConfigureAwait(false);
                    if (costResp.Status == 200)
                    {
                        var rows = JsonHelper.Arr(JsonHelper.ParseDict(costResp.Body), "rows");
                        if (rows != null)
                        {
                            foreach (var ro in rows)
                            {
                                var r = ro as Dictionary<string, object>;
                                var dims = r != null ? JsonHelper.Dict(r, "dimensions") : null;
                                DateTimeOffset when;
                                if (dims != null && DateTimeOffset.TryParse(JsonHelper.Str(dims, "startTime"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out when))
                                {
                                    int di = (when.UtcDateTime.Date - startUtc.UtcDateTime.Date).Days;
                                    if (di >= 0 && di < 30)
                                        days[di] = Math.Round(days[di] + FireworksMoney(JsonHelper.Dict(r, "subtotal")), 4);
                                }
                            }
                        }
                    }
                    double sumDays = 0;
                    foreach (var v in days) sumDays += v;
                    double cap = 0, amount = Math.Round(sumDays, 4);
                    var qResp = await SendAsync(HttpMethod.Get, "https://api.fireworks.ai/v1/accounts/" + qId + "/quotas/monthly-spend-usd", headers).ConfigureAwait(false);
                    if (qResp.Status == 200)
                    {
                        var qd = JsonHelper.ParseDict(qResp.Body);
                        double qCap = JsonHelper.Num(qd, "value", 0);
                        double qUse = JsonHelper.Num(qd, "usage", 0);
                        if (!double.IsNaN(qCap) && qCap > 0 && qCap < FireworksUncappedSpend)
                        {
                            cap = qCap;
                            amount = Math.Max(0, qUse);
                        }
                    }
                    rec.Spend = new SpendInfo { Amount = amount, Cap = cap, Currency = "USD", Days = days, Estimated = false, Utc = true };
                }
            }
            else if (resp.Status == 401 || resp.Status == 403)
            {
                if (cached != null) ApplyCachedLimits(rec, cached, true);
                rec.UsageStatusText = "Sign-in expired";
                rec.AuthHelpText = "Fireworks rejected the saved API key.";
            }
            else
            {
                rec.RetryAdvised = resp.TransportError;
            }

            list.Add(rec);
            return list;
        }

        // ------------------------------------------------------------ Synthetic

        public static List<LimitWindow> ParseSyntheticQuotas(Dictionary<string, object> p)
        {
            var limits = new List<LimitWindow>();
            if (p == null) return limits;
            var rolling = JsonHelper.Dict(p, "rollingFiveHourLimit");
            if (rolling != null)
            {
                double rem = JsonHelper.Num(rolling, "remaining");
                double max = JsonHelper.Num(rolling, "max");
                if (!double.IsNaN(rem) && !double.IsNaN(max) && max > 0)
                {
                    double pct = JsonHelper.Bool(rolling, "limited") ? 1.0 : Clamp01(1.0 - rem / max);
                    limits.Add(new LimitWindow { Label = "Rolling (5h)", Title = "Session", Percent = pct });
                }
            }
            var weekly = JsonHelper.Dict(p, "weeklyTokenLimit");
            if (weekly != null)
            {
                double pctRem = JsonHelper.Num(weekly, "percentRemaining");
                if (!double.IsNaN(pctRem))
                    limits.Add(new LimitWindow { Label = "Weekly credits", Title = "Weekly", Percent = Clamp01(1.0 - pctRem / 100.0) });
            }
            if (limits.Count == 0)
            {
                var sub = JsonHelper.Dict(p, "subscription");
                if (sub != null)
                {
                    double req = JsonHelper.Num(sub, "requests");
                    double lim = JsonHelper.Num(sub, "limit");
                    if (!double.IsNaN(req) && !double.IsNaN(lim) && lim > 0)
                        limits.Add(new LimitWindow { Label = "Subscription requests", Title = "Session", Percent = Clamp01(req / lim), ResetsAt = JsonHelper.Str(sub, "renewsAt") });
                }
            }
            return limits;
        }

        private static async Task<List<AgentRecord>> CollectSyntheticAsync(List<StoredCredential> creds, bool force)
        {
            var list = new List<AgentRecord>();
            string key = creds.Count > 0 ? creds[0].ApiKey : (Environment.GetEnvironmentVariable("SYNTHETIC_API_KEY") ?? "");
            if (string.IsNullOrEmpty(key)) return list;

            var rec = new AgentRecord
            {
                Id = "synthetic",
                Name = "Synthetic",
                IconId = "synthetic",
                LineId = "synthetic",
                Ready = true
            };

            string cacheKey = "synthetic_primary";
            var cached = AppStorage.LoadCache(cacheKey);
            if (!force && cached != null && (NowMs() - JsonHelper.Long(cached, "fetchedAtMs")) < ProbeMinIntervalMs)
            {
                ApplyCachedLimits(rec, cached, false);
            }
            else
            {
                var resp = await SendAsync(HttpMethod.Get, "https://api.synthetic.new/v2/quotas",
                    new Dictionary<string, string> { { "Authorization", "Bearer " + key } }).ConfigureAwait(false);
                if (resp.Status == 200)
                {
                    var limits = ParseSyntheticQuotas(JsonHelper.ParseDict(resp.Body));
                    rec.Limits = limits;
                    rec.LimitsFetchedAtMs = NowMs();
                    SaveLimitsCache(cacheKey, limits, rec.TierLabel);
                }
                else if (resp.Status == 401 || resp.Status == 403)
                {
                    if (cached != null) ApplyCachedLimits(rec, cached, true);
                    rec.UsageStatusText = "Sign-in expired";
                    rec.AuthHelpText = "Synthetic rejected the saved API key.";
                }
                else
                {
                    if (cached != null) ApplyCachedLimits(rec, cached, true);
                    rec.RetryAdvised = resp.TransportError;
                }
            }
            list.Add(rec);
            return list;
        }

        // ------------------------------------------------------------ Z.ai

        private static async Task<List<AgentRecord>> CollectZaiAsync(List<StoredCredential> creds, bool force)
        {
            var list = new List<AgentRecord>();
            string key = creds.Count > 0 ? creds[0].ApiKey : (Environment.GetEnvironmentVariable("ZAI_API_KEY") ?? "");
            if (string.IsNullOrEmpty(key)) return list;

            var rec = new AgentRecord
            {
                Id = "zai",
                Name = "Z.ai",
                IconId = "zai",
                LineId = "zai",
                Ready = true
            };

            string cacheKey = "zai_primary";
            var cached = AppStorage.LoadCache(cacheKey);
            if (!force && cached != null && (NowMs() - JsonHelper.Long(cached, "fetchedAtMs")) < ProbeMinIntervalMs)
            {
                ApplyCachedLimits(rec, cached, false);
                list.Add(rec);
                return list;
            }

            var resp = await SendAsync(HttpMethod.Get, "https://api.z.ai/api/monitor/usage/quota/limit",
                new Dictionary<string, string> { { "Authorization", key }, { "Accept-Language", "en-US,en" } }).ConfigureAwait(false);
            if (resp.Status == 200)
            {
                var body = JsonHelper.ParseDict(resp.Body);
                long zCode = JsonHelper.Long(body, "code", 200);
                if (zCode == 401 || zCode == 403 || (body.ContainsKey("success") && !JsonHelper.Bool(body, "success", true)))
                {
                    if (cached != null) ApplyCachedLimits(rec, cached, true);
                    rec.UsageStatusText = "Sign-in expired";
                    rec.AuthHelpText = "Z.ai rejected the saved API key.";
                    list.Add(rec);
                    return list;
                }
                var data = JsonHelper.Dict(body, "data");
                var limitsArr = JsonHelper.Arr(data, "limits");
                if (limitsArr != null)
                {
                    foreach (var item in limitsArr)
                    {
                        var l = item as Dictionary<string, object>;
                        if (l == null) continue;
                        long unit = JsonHelper.Long(l, "unit");
                        long num = JsonHelper.Long(l, "number");
                        double pct = JsonHelper.Num(l, "percentage");
                        if (double.IsNaN(pct)) continue;
                        string title = (unit == 3 && num == 5) ? "Session" : (unit == 6 && num == 1) ? "Weekly" : "Limit";
                        long nextReset = JsonHelper.Long(l, "nextResetTime");
                        string resetIso = nextReset > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(nextReset < 1000000000000L ? nextReset * 1000 : nextReset).UtcDateTime.ToString("o") : "";
                        rec.Limits.Add(new LimitWindow { Label = title, Title = title, Percent = Clamp01(pct / 100.0), ResetsAt = resetIso });
                    }
                    rec.LimitsFetchedAtMs = NowMs();
                    SaveLimitsCache(cacheKey, rec.Limits, rec.TierLabel);
                }
            }
            else if (resp.Status == 401 || resp.Status == 403)
            {
                if (cached != null) ApplyCachedLimits(rec, cached, true);
                rec.UsageStatusText = "Sign-in expired";
                rec.AuthHelpText = "Z.ai rejected the saved API key.";
            }
            else
            {
                if (cached != null) ApplyCachedLimits(rec, cached, true);
                rec.RetryAdvised = resp.TransportError;
            }
            list.Add(rec);
            return list;
        }

        // ------------------------------------------------------------ MiniMax (/v1/token_plan/remains)

        private static string MiniMaxResetAt(Dictionary<string, object> row, string endKey, string remainsKey)
        {
            long endMs = JsonHelper.Long(row, endKey);
            if (endMs > 0)
                return DateTimeOffset.FromUnixTimeMilliseconds(endMs > 100000000000L ? endMs : endMs * 1000).ToUniversalTime().ToString("o");
            long remMs = JsonHelper.Long(row, remainsKey);
            if (remMs > 0)
                return DateTimeOffset.UtcNow.AddMilliseconds(remMs).ToString("o");
            return "";
        }

        public static List<LimitWindow> ParseMiniMaxLimits(Dictionary<string, object> payload)
        {
            var limits = new List<LimitWindow>();
            var rows = payload != null ? JsonHelper.Arr(payload, "model_remains") : null;
            if (rows == null) return limits;

            Dictionary<string, object> general = null;
            Dictionary<string, object> fallback = null;
            string[] mediaWords = { "video", "image", "audio", "vision" };
            foreach (var ro in rows)
            {
                var r = ro as Dictionary<string, object>;
                if (r == null) continue;
                bool notInPlan = JsonHelper.Long(r, "current_interval_total_count") == 0
                    && JsonHelper.Long(r, "current_weekly_total_count") == 0
                    && JsonHelper.Long(r, "current_interval_status") == 3
                    && JsonHelper.Long(r, "current_weekly_status") == 3;
                if (notInPlan) continue;
                string mName = JsonHelper.Str(r, "model_name").Trim().ToLowerInvariant();
                if (mName == "general") { general = r; break; }
                bool isMedia = false;
                foreach (var mw in mediaWords) if (mName.Contains(mw)) isMedia = true;
                if (!isMedia && fallback == null) fallback = r;
            }
            var chosen = general ?? fallback;
            if (chosen == null) return limits;

            foreach (var spec in new[]
            {
                new[] { "Session (5-hour)", "Session", "current_interval_remaining_percent", "current_interval_status", "end_time", "remains_time" },
                new[] { "Weekly (7-day)", "Weekly", "current_weekly_remaining_percent", "current_weekly_status", "weekly_end_time", "weekly_remains_time" }
            })
            {
                long st = JsonHelper.Long(chosen, spec[3]);
                if (st == 3) continue; // unlimited
                double pct;
                if (st == 2) pct = 1.0; // exhausted
                else
                {
                    double rem = JsonHelper.Num(chosen, spec[2]);
                    if (double.IsNaN(rem)) continue;
                    pct = Clamp01(1.0 - rem / 100.0);
                }
                limits.Add(new LimitWindow { Label = spec[0], Title = spec[1], Percent = pct, ResetsAt = MiniMaxResetAt(chosen, spec[4], spec[5]) });
            }
            return limits;
        }

        private static async Task<List<AgentRecord>> CollectMiniMaxAsync(List<StoredCredential> creds, bool force)
        {
            var list = new List<AgentRecord>();
            string key = creds.Count > 0 ? creds[0].ApiKey : (Environment.GetEnvironmentVariable("MINIMAX_API_KEY") ?? "");
            if (string.IsNullOrEmpty(key)) return list;

            string baseUrl = string.Equals(Environment.GetEnvironmentVariable("MINIMAX_REGION"), "cn", StringComparison.OrdinalIgnoreCase)
                ? "https://api.minimaxi.com"
                : "https://api.minimax.io";
            var rec = new AgentRecord
            {
                Id = "minimax",
                Name = "MiniMax",
                IconId = "minimax",
                LineId = "minimax",
                TierLabel = "Token Plan",
                Ready = true
            };

            string cacheKey = "minimax_primary";
            var cached = AppStorage.LoadCache(cacheKey);
            if (!force && cached != null && (NowMs() - JsonHelper.Long(cached, "fetchedAtMs")) < ProbeMinIntervalMs)
            {
                ApplyCachedLimits(rec, cached, false);
            }
            else
            {
                var resp = await SendAsync(HttpMethod.Get, baseUrl + "/v1/token_plan/remains",
                    new Dictionary<string, string> { { "Authorization", "Bearer " + key } }).ConfigureAwait(false);
                if (resp.Status == 200)
                {
                    var d = JsonHelper.ParseDict(resp.Body);
                    var br = JsonHelper.Dict(d, "base_resp");
                    long code = br != null ? JsonHelper.Long(br, "status_code", 0) : 0;
                    if (code == 1004 || code == 2049)
                    {
                        if (cached != null) ApplyCachedLimits(rec, cached, true);
                        rec.UsageStatusText = "Sign-in expired";
                        rec.AuthHelpText = "MiniMax rejected the saved credentials.";
                    }
                    else
                    {
                        var limits = ParseMiniMaxLimits(d);
                        rec.Limits = limits;
                        rec.LimitsFetchedAtMs = NowMs();
                        SaveLimitsCache(cacheKey, limits, rec.TierLabel);
                    }
                }
                else if (resp.Status == 401 || resp.Status == 403)
                {
                    if (cached != null) ApplyCachedLimits(rec, cached, true);
                    rec.UsageStatusText = "Sign-in expired";
                    rec.AuthHelpText = "MiniMax rejected the saved API key.";
                }
                else
                {
                    if (cached != null) ApplyCachedLimits(rec, cached, true);
                    rec.RetryAdvised = resp.TransportError;
                }
            }
            list.Add(rec);
            return list;
        }

        // ------------------------------------------------------------ Ollama Cloud

        private static async Task<List<AgentRecord>> CollectOllamaCloudAsync(List<StoredCredential> creds, bool force)
        {
            var list = new List<AgentRecord>();
            string key = creds.Count > 0 ? creds[0].ApiKey : (Environment.GetEnvironmentVariable("OLLAMA_API_KEY") ?? "");
            if (string.IsNullOrEmpty(key)) return list;

            var rec = new AgentRecord
            {
                Id = "ollama",
                Name = "Ollama Cloud",
                IconId = "ollama",
                LineId = "ollama",
                Ready = true
            };
            string cacheKey = "ollama_primary";
            var cached = AppStorage.LoadCache(cacheKey);
            var resp = await SendAsync(HttpMethod.Get, "https://ollama.com/api/balance",
                new Dictionary<string, string> { { "Authorization", "Bearer " + key } }).ConfigureAwait(false);
            if (resp.Status == 200)
            {
                var p = JsonHelper.ParseDict(resp.Body);
                var inc = JsonHelper.Dict(p, "included");
                if (inc != null)
                {
                    var sess = JsonHelper.Dict(inc, "session");
                    if (sess != null)
                    {
                        double remPct = JsonHelper.Num(sess, "remaining_percent");
                        if (!double.IsNaN(remPct))
                            rec.Limits.Add(new LimitWindow { Label = "Session", Title = "Session", Percent = Clamp01(1.0 - remPct / 100.0), ResetsAt = JsonHelper.Str(sess, "resets_at") });
                    }
                    var wk = JsonHelper.Dict(inc, "weekly");
                    if (wk != null)
                    {
                        double remPct = JsonHelper.Num(wk, "remaining_percent");
                        if (!double.IsNaN(remPct))
                            rec.Limits.Add(new LimitWindow { Label = "Weekly", Title = "Weekly", Percent = Clamp01(1.0 - remPct / 100.0), ResetsAt = JsonHelper.Str(wk, "resets_at") });
                    }
                    double balUsd = JsonHelper.Num(inc, "balance_usd");
                    double allowUsd = JsonHelper.Num(inc, "allowance_usd");
                    if (!double.IsNaN(balUsd) && !double.IsNaN(allowUsd) && allowUsd > 0)
                    {
                        rec.Limits.Add(new LimitWindow { Label = "Included credits", Title = "Monthly", Percent = Clamp01((allowUsd - balUsd) / allowUsd) });
                    }
                }
                rec.LimitsFetchedAtMs = NowMs();
                SaveLimitsCache(cacheKey, rec.Limits, rec.TierLabel);
                var pur = JsonHelper.Dict(p, "purchased");
                if (pur != null)
                {
                    double rem = JsonHelper.Num(pur, "balance_usd");
                    if (!double.IsNaN(rem) && rem > 0)
                        rec.Balance = new BalanceInfo { Remaining = rem, Currency = "USD" };
                }
            }
            else if (resp.Status == 401 || resp.Status == 403)
            {
                if (cached != null) ApplyCachedLimits(rec, cached, true);
                rec.UsageStatusText = "Sign-in expired";
                rec.AuthHelpText = "Ollama Cloud rejected the saved API key.";
            }
            else
            {
                if (cached != null) ApplyCachedLimits(rec, cached, true);
                rec.RetryAdvised = resp.TransportError;
            }
            list.Add(rec);
            return list;
        }

        // ------------------------------------------------------------ OpenCode, Kimi, Muse

        public static List<LimitWindow> ParseOpenCodeUsage(Dictionary<string, object> payload)
        {
            var limits = new List<LimitWindow>();
            if (payload == null) return limits;
            var usage = JsonHelper.Dict(payload, "usage") ?? payload;
            foreach (var spec in new[]
            {
                new[] { "rolling", "Rolling (5h)", "Session" },
                new[] { "weekly", "Weekly (7-day)", "Weekly" },
                new[] { "monthly", "Monthly", "Monthly" }
            })
            {
                var w = JsonHelper.Dict(usage, spec[0]) ?? JsonHelper.Dict(payload, spec[0] + "Usage");
                if (w == null) continue;
                double pct = JsonHelper.Num(w, "percent");
                if (double.IsNaN(pct)) pct = JsonHelper.Num(w, "usagePercent");
                if (double.IsNaN(pct)) continue;
                pct = string.Equals(JsonHelper.Str(w, "status"), "rate-limited", StringComparison.OrdinalIgnoreCase)
                    ? 1.0
                    : Clamp01(pct / 100.0);
                string resetIso = JsonHelper.Str(w, "resetsAt");
                if (string.IsNullOrEmpty(resetIso))
                {
                    long sec = JsonHelper.Long(w, "resetInSec");
                    if (sec > 0) resetIso = DateTimeOffset.UtcNow.AddSeconds(sec).ToString("o");
                }
                limits.Add(new LimitWindow { Label = spec[1], Title = spec[2], Percent = pct, ResetsAt = resetIso });
            }
            return limits;
        }

        private static async Task<List<AgentRecord>> CollectOpenCodeAsync(List<StoredCredential> zenCreds, List<StoredCredential> goCreds, bool force)
        {
            var list = new List<AgentRecord>();
            string key = goCreds.Count > 0 ? goCreds[0].ApiKey : (zenCreds.Count > 0 ? zenCreds[0].ApiKey : (Environment.GetEnvironmentVariable("OPENCODE_API_KEY") ?? Environment.GetEnvironmentVariable("OPENCODE_GO_API_KEY") ?? ""));
            string authJson = Path.Combine(AppPaths.LocalAppData, "opencode", "auth.json");
            if (!File.Exists(authJson)) authJson = Path.Combine(AppPaths.AppData, "opencode", "auth.json");
            if (!File.Exists(authJson)) authJson = Path.Combine(AppPaths.UserHome, ".local", "share", "opencode", "auth.json");
            if (string.IsNullOrEmpty(key) && File.Exists(authJson))
            {
                var d = JsonHelper.ParseDict(File.ReadAllText(authJson));
                var oc = JsonHelper.Dict(d, "opencode-go") ?? JsonHelper.Dict(d, "opencode");
                if (oc != null) key = JsonHelper.Str(oc, "key");
            }
            if (string.IsNullOrEmpty(key) && zenCreds.Count == 0 && goCreds.Count == 0) return list;

            var rec = new AgentRecord
            {
                Id = "opencode",
                Name = goCreds.Count > 0 ? "OpenCode Go" : "OpenCode",
                IconId = "opencode",
                LineId = "opencode",
                Ready = true
            };
            if (!string.IsNullOrEmpty(key))
            {
                string cacheKey = "opencode_primary";
                var cached = AppStorage.LoadCache(cacheKey);
                if (!force && cached != null && (NowMs() - JsonHelper.Long(cached, "fetchedAtMs")) < ProbeMinIntervalMs)
                {
                    ApplyCachedLimits(rec, cached, false);
                }
                else
                {
                    var ocHeaders = new Dictionary<string, string> { { "Authorization", "Bearer " + key }, { "User-Agent", AppInfo.UserAgent } };
                    var resp = await SendAsync(HttpMethod.Get, "https://opencode.ai/inference/go/v1/usage", ocHeaders).ConfigureAwait(false);
                    if (resp.Status == 404)
                        resp = await SendAsync(HttpMethod.Get, "https://opencode.ai/zen/go/v1/usage", ocHeaders).ConfigureAwait(false);
                    if (resp.Status == 200)
                    {
                        var limits = ParseOpenCodeUsage(JsonHelper.ParseDict(resp.Body));
                        rec.Limits = limits;
                        rec.TierLabel = limits.Count > 0 ? "Go" : "Free";
                        if (limits.Count == 0 && string.IsNullOrEmpty(rec.UsageStatusText))
                            rec.UsageStatusText = "Free tier";
                        rec.LimitsFetchedAtMs = NowMs();
                        SaveLimitsCache(cacheKey, limits, rec.TierLabel);
                    }
                    else if (resp.Status == 401)
                    {
                        if (cached != null) ApplyCachedLimits(rec, cached, true);
                        rec.UsageStatusText = "Sign-in expired";
                        rec.AuthHelpText = "OpenCode rejected the saved key.";
                    }
                    else if (resp.Status == 403)
                    {
                        rec.TierLabel = "Free";
                        rec.UsageStatusText = "Free tier";
                        rec.AuthHelpText = "OpenCode Go plan is not active on this key (Free/Zen). Upgrades appear on next refresh.";
                    }
                    else
                    {
                        if (cached != null) ApplyCachedLimits(rec, cached, true);
                        rec.RetryAdvised = resp.TransportError;
                    }
                }
            }
            var ocStats = new StatsAccumulator();
            LocalScanners.ScanPiSessions(p => p == "opencode" || p == "opencode-go", ocStats);
            LocalScanners.ScanOpenCodeDb(p => p == "opencode" || p == "opencode-go", ocStats);
            ocStats.ApplyTo(rec, false);

            list.Add(rec);
            return list;
        }

        public static List<LimitWindow> ParseKimiLimits(Dictionary<string, object> data)
        {
            var limits = new List<LimitWindow>();
            if (data == null) return limits;
            var usages = JsonHelper.Dict(data, "usages");
            if (usages != null)
            {
                foreach (var spec in new[]
                {
                    new[] { "limit_5h", "Session (5-hour)", "Session" },
                    new[] { "limit_7d", "Weekly limit", "Weekly" },
                    new[] { "limit_month_total", "Monthly total", "Monthly" },
                    new[] { "limit_month_code", "Monthly code", "Code Monthly" }
                })
                {
                    var det = JsonHelper.Dict(usages, spec[0]);
                    if (det == null) continue;
                    double ratio = JsonHelper.Num(det, "used_ratio");
                    if (double.IsNaN(ratio)) continue;
                    limits.Add(new LimitWindow { Label = spec[1], Title = spec[2], Percent = Clamp01(ratio), ResetsAt = JsonHelper.Str(det, "reset_at") });
                }
                return limits;
            }
            var entries = JsonHelper.Arr(data, "limits");
            if (entries != null)
            {
                foreach (var eo in entries)
                {
                    var e = eo as Dictionary<string, object>;
                    if (e == null) continue;
                    var det = JsonHelper.Dict(e, "detail") ?? e;
                    double lim = JsonHelper.Num(det, "limit", 0);
                    double used = JsonHelper.Num(det, "used");
                    if (double.IsNaN(used) && lim > 0)
                    {
                        double rem = JsonHelper.Num(det, "remaining");
                        if (!double.IsNaN(rem)) used = lim - rem;
                    }
                    if (lim <= 0 || double.IsNaN(used)) continue;
                    string lbl = JsonHelper.Str(det, "name");
                    if (string.IsNullOrEmpty(lbl)) lbl = JsonHelper.Str(e, "name", "Limit");
                    string rst = JsonHelper.Str(det, "reset_at");
                    if (string.IsNullOrEmpty(rst)) rst = JsonHelper.Str(det, "resetTime");
                    limits.Add(new LimitWindow { Label = lbl, Percent = Clamp01(used / lim), ResetsAt = rst });
                }
            }
            return limits;
        }

        private static async Task<List<AgentRecord>> CollectKimiAsync(List<StoredCredential> creds, bool force)
        {
            var list = new List<AgentRecord>();
            string key = creds.Count > 0 ? creds[0].ApiKey : (Environment.GetEnvironmentVariable("KIMI_API_KEY") ?? "");
            if (string.IsNullOrEmpty(key)) return list;
            var rec = new AgentRecord { Id = "kimi", Name = "Kimi", IconId = "kimi", LineId = "kimi", Ready = true };
            string cacheKey = "kimi_primary";
            var cached = AppStorage.LoadCache(cacheKey);
            if (!force && cached != null && (NowMs() - JsonHelper.Long(cached, "fetchedAtMs")) < ProbeMinIntervalMs)
            {
                ApplyCachedLimits(rec, cached, false);
            }
            else
            {
                var resp = await SendAsync(HttpMethod.Get, "https://api.kimi.com/coding/v1/usages",
                    new Dictionary<string, string> { { "Authorization", "Bearer " + key } }).ConfigureAwait(false);
                if (resp.Status == 200)
                {
                    var limits = ParseKimiLimits(JsonHelper.ParseDict(resp.Body));
                    rec.Limits = limits;
                    rec.LimitsFetchedAtMs = NowMs();
                    SaveLimitsCache(cacheKey, limits, rec.TierLabel);
                }
                else if (resp.Status == 401 || resp.Status == 403)
                {
                    if (cached != null) ApplyCachedLimits(rec, cached, true);
                    rec.UsageStatusText = "Sign-in expired";
                    rec.AuthHelpText = "Kimi rejected the credentials. Update KIMI_API_KEY or run `kimi login`.";
                }
                else
                {
                    if (cached != null) ApplyCachedLimits(rec, cached, true);
                    rec.RetryAdvised = resp.TransportError;
                }
            }
            var kimiStats = new StatsAccumulator();
            string kimiHome = Environment.GetEnvironmentVariable("KIMI_CODE_HOME");
            if (string.IsNullOrEmpty(kimiHome)) kimiHome = Path.Combine(AppPaths.UserHome, ".kimi-code");
            LocalScanners.ScanKimiSessions(kimiHome, kimiStats);
            LocalScanners.ScanPiSessions(p => p == "kimi-coding" || p == "kimi-code" || p == "kimi-code-plan-global" || p == "kimi-code-plan-cn" || p == "moonshotai" || p == "moonshotai-cn" || p == "moonshot", kimiStats);
            LocalScanners.ScanOpenCodeDb(p => p == "kimi-coding" || p == "kimi-code" || p == "kimi-code-plan-global" || p == "kimi-code-plan-cn" || p == "moonshotai" || p == "moonshotai-cn", kimiStats);
            kimiStats.ApplyTo(rec, true);

            list.Add(rec);
            return list;
        }

        public static List<LimitWindow> ParseMuseLimits(Dictionary<string, object> payload, out string tierLabel)
        {
            tierLabel = payload != null ? JsonHelper.Str(payload, "subs_tier_name") : "";
            var limits = new List<LimitWindow>();
            var usage = payload != null ? JsonHelper.Dict(payload, "subs_usage") : null;
            if (usage == null) return limits;

            var win = JsonHelper.Dict(usage, "window");
            if (win != null && !double.IsNaN(JsonHelper.Num(win, "used_percent")))
            {
                long mins = JsonHelper.Long(win, "window_duration_mins");
                string lbl = (mins >= 60 && mins % 60 == 0) ? "Session (" + (mins / 60) + "-hour)" : (mins > 0 ? "Session (" + mins + "m)" : "Session");
                limits.Add(new LimitWindow { Label = lbl, Title = "Session", Percent = Clamp01(JsonHelper.Num(win, "used_percent") / 100.0), ResetsAt = NormalizeIsoOrEpoch(win, "resets_at") });
            }
            var wk = JsonHelper.Dict(usage, "weekly");
            if (wk != null && !double.IsNaN(JsonHelper.Num(wk, "used_percent")))
            {
                limits.Add(new LimitWindow { Label = "Weekly (7-day)", Title = "Weekly", Percent = Clamp01(JsonHelper.Num(wk, "used_percent") / 100.0), ResetsAt = NormalizeIsoOrEpoch(wk, "resets_at") });
            }
            return limits;
        }

        private static string NormalizeIsoOrEpoch(Dictionary<string, object> d, string key)
        {
            string raw = JsonHelper.Str(d, key);
            if (string.IsNullOrEmpty(raw)) return "";
            double ts;
            if (double.TryParse(raw, NumberStyles.Any, CultureInfo.InvariantCulture, out ts) && ts > 0)
            {
                if (ts >= 1e12) ts /= 1000.0;
                return DateTimeOffset.FromUnixTimeSeconds((long)ts).ToUniversalTime().ToString("o");
            }
            DateTimeOffset dt;
            if (DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out dt))
                return dt.ToUniversalTime().ToString("o");
            return "";
        }

        private static async Task<List<AgentRecord>> CollectMuseAsync(List<StoredCredential> creds, bool force)
        {
            var list = new List<AgentRecord>();
            string authPath = Environment.GetEnvironmentVariable("MUSE_AUTH_PATH");
            if (string.IsNullOrWhiteSpace(authPath)) authPath = Path.Combine(AppPaths.UserHome, ".config", "muse", "auth.json");
            if (!File.Exists(authPath)) authPath = Path.Combine(AppPaths.AppData, "muse", "auth.json");
            string token = creds.Count > 0 ? creds[0].ApiKey : "";
            if (string.IsNullOrEmpty(token) && File.Exists(authPath))
            {
                var d = JsonHelper.ParseDict(File.ReadAllText(authPath));
                var providers = JsonHelper.Dict(d, "providers");
                var meta = providers != null ? JsonHelper.Dict(providers, "meta") : null;
                if (meta != null) token = JsonHelper.Str(meta, "access_token");
            }
            if (string.IsNullOrEmpty(token) && !File.Exists(authPath)) return list;

            var rec = new AgentRecord { Id = "muse", Name = "Muse", IconId = "muse", LineId = "muse", Ready = true };
            if (!string.IsNullOrEmpty(token))
            {
                string cacheKey = "muse_primary";
                var cached = AppStorage.LoadCache(cacheKey);
                if (!force && cached != null && (NowMs() - JsonHelper.Long(cached, "fetchedAtMs")) < ProbeMinIntervalMs)
                {
                    ApplyCachedLimits(rec, cached, false);
                }
                else
                {
                    var resp = await SendAsync(HttpMethod.Post, "https://api.meta.ai/muse-code/key",
                        new Dictionary<string, string> { { "Authorization", "Bearer " + token } }, "{}").ConfigureAwait(false);
                    if (resp.Status == 200)
                    {
                        string tier;
                        var limits = ParseMuseLimits(JsonHelper.ParseDict(resp.Body), out tier);
                        if (!string.IsNullOrEmpty(tier)) rec.TierLabel = tier;
                        if (limits.Count > 0)
                        {
                            rec.Limits = limits;
                            rec.LimitsFetchedAtMs = NowMs();
                            SaveLimitsCache(cacheKey, limits, rec.TierLabel);
                        }
                    }
                    else if (resp.Status == 401 || resp.Status == 403)
                    {
                        if (cached != null) ApplyCachedLimits(rec, cached, true);
                        rec.UsageStatusText = "Sign-in expired";
                        rec.AuthHelpText = "Muse's saved sign-in was rejected. Run `muse login` to refresh it.";
                    }
                    else
                    {
                        if (cached != null) ApplyCachedLimits(rec, cached, true);
                        rec.RetryAdvised = resp.TransportError;
                    }
                }
            }
            var museStats = new StatsAccumulator();
            string museData = Environment.GetEnvironmentVariable("MUSE_DATA_DIR");
            if (string.IsNullOrEmpty(museData))
            {
                museData = Path.Combine(AppPaths.LocalAppData, "muse");
                if (!Directory.Exists(museData))
                    museData = Path.Combine(AppPaths.UserHome, ".local", "share", "muse");
            }
            LocalScanners.ScanMuseSessions(museData, museStats);
            LocalScanners.ScanPiSessions(p => p == "meta" || p == "muse-code", museStats);
            LocalScanners.ScanOpenCodeDb(p => p == "meta", museStats);
            museStats.ApplyTo(rec, false);

            list.Add(rec);
            return list;
        }

        // ------------------------------------------------------------ Grok Bot (Cursor GetSandUsageStatus RPC)

        public static List<LimitWindow> ParseGrokBotLimits(Dictionary<string, object> status, out string planLabel)
        {
            planLabel = status != null ? JsonHelper.Str(status, "grokPlanLabel") : "";
            var limits = new List<LimitWindow>();
            if (status == null || !JsonHelper.Bool(status, "hasNonZeroIncludedLimit")) return limits;
            double pct = JsonHelper.Num(status, "usagePercent", 0);
            if (double.IsNaN(pct)) pct = 0;
            limits.Add(new LimitWindow
            {
                Label = "Weekly",
                Title = "Weekly",
                Percent = Clamp01(pct / 100.0),
                ResetsAt = JsonHelper.Str(status, "nextResetTimestampUtc")
            });
            return limits;
        }

        private static async Task<List<AgentRecord>> CollectGrokBotAsync(List<StoredCredential> cursorCreds, bool force)
        {
            var list = new List<AgentRecord>();
            string cursorAuth = Path.Combine(AppPaths.UserHome, ".config", "cursor", "auth.json");
            if (!File.Exists(cursorAuth)) cursorAuth = Path.Combine(AppPaths.AppData, "cursor", "auth.json");
            string token = cursorCreds.Count > 0 ? cursorCreds[0].ApiKey : (Environment.GetEnvironmentVariable("CURSOR_AUTH_TOKEN") ?? "");
            if (string.IsNullOrEmpty(token) && File.Exists(cursorAuth))
            {
                var d = JsonHelper.ParseDict(File.ReadAllText(cursorAuth));
                token = JsonHelper.Str(d, "accessToken");
            }
            if (string.IsNullOrEmpty(token)) token = LocalScanners.TryReadCursorIdeToken();
            if (string.IsNullOrEmpty(token)) return list;

            string cacheKey = "grokbot_primary";
            var cached = AppStorage.LoadCache(cacheKey);
            var rec = new AgentRecord { Id = "grokbot", Name = "Grok Bot", IconId = "grokbot", LineId = "grokbot", HasPromptStats = false };
            if (!force && cached != null && (NowMs() - JsonHelper.Long(cached, "fetchedAtMs")) < ProbeMinIntervalMs)
            {
                ApplyCachedLimits(rec, cached, false);
                rec.Ready = rec.Limits.Count > 0;
            }
            else
            {
                var headers = new Dictionary<string, string>
                {
                    { "Authorization", "Bearer " + token },
                    { "Connect-Protocol-Version", "1" },
                    { "x-cursor-client-type", "cli" }
                };
                var resp = await SendAsync(HttpMethod.Post, "https://api2.cursor.sh/aiserver.v1.DashboardService/GetSandUsageStatus", headers, "{}").ConfigureAwait(false);
                if (resp.Status == 200)
                {
                    string plan;
                    var limits = ParseGrokBotLimits(JsonHelper.ParseDict(resp.Body), out plan);
                    rec.TierLabel = plan;
                    rec.Limits = limits;
                    rec.LimitsFetchedAtMs = NowMs();
                    rec.Ready = limits.Count > 0;
                    SaveLimitsCache(cacheKey, limits, plan);
                }
                else if (cached != null)
                {
                    ApplyCachedLimits(rec, cached, true);
                    rec.Ready = rec.Limits.Count > 0;
                }
            }
            if (rec.Ready) list.Add(rec);
            return list;
        }

        // ------------------------------------------------------------ Kimchi (/v1/credits + /v1/budget + sessions)

        public static void ParseKimchiCredits(Dictionary<string, object> data, AgentRecord rec)
        {
            if (data == null || rec == null) return;
            if (data.ContainsKey("serverless") && !JsonHelper.Bool(data, "serverless", true)) return;
            string tier = JsonHelper.Str(data, "tier");
            if (string.IsNullOrEmpty(tier)) tier = JsonHelper.Str(data, "tier_name");
            if (string.IsNullOrEmpty(tier)) tier = JsonHelper.Str(data, "tierName");
            if (!string.IsNullOrEmpty(tier)) rec.TierLabel = char.ToUpperInvariant(tier[0]) + tier.Substring(1);

            string remStr = JsonHelper.Str(data, "remaining").ToLowerInvariant().Replace("$", "").Replace("usd", "").Trim();
            double rem;
            if (double.TryParse(remStr, NumberStyles.Any, CultureInfo.InvariantCulture, out rem) && rem >= 0)
            {
                rec.Balance = new BalanceInfo { Remaining = rem, Funded = 0, Currency = "USD", Estimated = false };
                if (rem <= 0)
                {
                    rec.UsageStatusText = "Out of credits";
                    rec.AuthHelpText = "Kimchi's gateway is rate limiting requests until the account has credits again.";
                }
            }
            if ((data.ContainsKey("has_credits") && !JsonHelper.Bool(data, "has_credits", true))
                || (data.ContainsKey("hasCredits") && !JsonHelper.Bool(data, "hasCredits", true)))
            {
                rec.UsageStatusText = "Out of credits";
                rec.AuthHelpText = "Kimchi's gateway is rate limiting requests until the account has credits again.";
            }
        }

        private static async Task<List<AgentRecord>> CollectKimchiAsync(List<StoredCredential> creds, bool force)
        {
            var list = new List<AgentRecord>();
            string cfgPath = Path.Combine(AppPaths.UserHome, ".config", "kimchi", "config.json");
            if (!File.Exists(cfgPath)) cfgPath = Path.Combine(AppPaths.AppData, "kimchi", "config.json");
            var cfg = File.Exists(cfgPath) ? JsonHelper.ParseDict(File.ReadAllText(cfgPath, Encoding.UTF8)) : new Dictionary<string, object>();
            string key = creds.Count > 0 ? creds[0].ApiKey : (Environment.GetEnvironmentVariable("KIMCHI_API_KEY") ?? JsonHelper.Str(cfg, "apiKey"));
            if (string.IsNullOrEmpty(key)) key = JsonHelper.Str(cfg, "api_key");

            string sessRoot = Environment.GetEnvironmentVariable("KIMCHI_CODING_AGENT_DIR");
            if (string.IsNullOrEmpty(sessRoot)) sessRoot = Path.Combine(AppPaths.UserHome, ".config", "kimchi", "harness", "sessions");
            bool hasSessions = Directory.Exists(sessRoot);
            if (string.IsNullOrEmpty(key) && !hasSessions) return list;

            var rec = new AgentRecord { Id = "kimchi", Name = "Kimchi", IconId = "kimchi", LineId = "kimchi", Ready = true };
            var kStats = new StatsAccumulator();
            Func<string, bool> isKimchi = p => { var l = (p ?? "").ToLowerInvariant(); return l == "kimchi" || l == "kimchi-dev" || l == "kimchi-experimental" || l.StartsWith("kimchi-dev/"); };
            LocalScanners.ScanPiSessions(isKimchi, kStats, hasSessions ? new[] { sessRoot } : null);
            LocalScanners.ScanOpenCodeDb(isKimchi, kStats);
            kStats.ApplyTo(rec, false);

            if (!string.IsNullOrEmpty(key))
            {
                string region = (Environment.GetEnvironmentVariable("KIMCHI_REGION") ?? JsonHelper.Str(cfg, "region")).ToLowerInvariant();
                string baseUrl = Environment.GetEnvironmentVariable("KIMCHI_BASE_URL") ?? JsonHelper.Str(cfg, "llmEndpoint");
                if (string.IsNullOrEmpty(baseUrl))
                    baseUrl = region == "eu" ? "https://llm.eu.kimchi.dev" : "https://llm.kimchi.dev";
                baseUrl = baseUrl.TrimEnd('/');
                if (baseUrl.EndsWith("/openai/v1", StringComparison.OrdinalIgnoreCase))
                    baseUrl = baseUrl.Substring(0, baseUrl.Length - "/openai/v1".Length);

                var headers = new Dictionary<string, string> { { "Authorization", "Bearer " + key } };
                var cResp = await SendAsync(HttpMethod.Get, baseUrl + "/v1/credits", headers).ConfigureAwait(false);
                if (cResp.Status == 200)
                    ParseKimchiCredits(JsonHelper.ParseDict(cResp.Body), rec);
                else if (cResp.Status == 401 || cResp.Status == 403)
                {
                    rec.UsageStatusText = "Sign-in expired";
                    rec.AuthHelpText = "Kimchi rejected its API key. Log in again in Kimchi, or update KIMCHI_API_KEY.";
                }
            }
            list.Add(rec);
            return list;
        }

        // ------------------------------------------------------------ Hermes (read-only state.db)

        private static Task<List<AgentRecord>> CollectHermesAsync()
        {
            var list = new List<AgentRecord>();
            string home = Environment.GetEnvironmentVariable("HERMES_HOME");
            if (string.IsNullOrEmpty(home)) home = Path.Combine(AppPaths.UserHome, ".hermes");
            if (!Directory.Exists(home)) return Task.FromResult(list);

            var stats = new StatsAccumulator();
            int count = LocalScanners.ScanHermesHome(home, stats);
            if (count > 0)
            {
                var rec = new AgentRecord { Id = "hermes", Name = "Hermes", IconId = "hermes", LineId = "hermes", Ready = true };
                stats.ApplyTo(rec, false);
                list.Add(rec);
            }
            return Task.FromResult(list);
        }

        // ------------------------------------------------------------ Devin (local cache + sessions.db, zero network)

        private static Task<List<AgentRecord>> CollectDevinAsync()
        {
            var list = new List<AgentRecord>();
            string cacheDir = Environment.GetEnvironmentVariable("DEVIN_CACHE_DIR");
            if (string.IsNullOrEmpty(cacheDir))
            {
                cacheDir = Path.Combine(AppPaths.LocalAppData, "devin", "cli");
                if (!Directory.Exists(cacheDir)) cacheDir = Path.Combine(AppPaths.UserHome, ".cache", "devin", "cli");
            }
            string dataDir = Environment.GetEnvironmentVariable("DEVIN_DATA_DIR");
            if (string.IsNullOrEmpty(dataDir))
            {
                dataDir = Path.Combine(AppPaths.LocalAppData, "devin", "cli");
                if (!Directory.Exists(dataDir)) dataDir = Path.Combine(AppPaths.UserHome, ".local", "share", "devin", "cli");
            }
            string sessDb = Path.Combine(dataDir, "sessions.db");
            bool hasCache = Directory.Exists(cacheDir) && Directory.GetFiles(cacheDir, "user_status.*.bin").Length > 0;
            if (!hasCache && !File.Exists(sessDb)) return Task.FromResult(list);

            var rec = new AgentRecord { Id = "devin", Name = "Devin", IconId = "devin", LineId = "devin", Ready = true };
            var stats = new StatsAccumulator();
            LocalScanners.ScanPiSessions(p => string.Equals(p, "devin", StringComparison.OrdinalIgnoreCase), stats);
            LocalScanners.ScanOpenCodeDb(p => string.Equals(p, "devin", StringComparison.OrdinalIgnoreCase), stats);
            stats.ApplyTo(rec, false);
            list.Add(rec);
            return Task.FromResult(list);
        }

        // ------------------------------------------------------------ Mistral Vibe (local session meta.json)

        private static Task<List<AgentRecord>> CollectVibeAsync()
        {
            var list = new List<AgentRecord>();
            string vibeHome = Environment.GetEnvironmentVariable("VIBE_HOME");
            if (string.IsNullOrEmpty(vibeHome)) vibeHome = Path.Combine(AppPaths.UserHome, ".vibe");
            if (!Directory.Exists(vibeHome)) return Task.FromResult(list);

            var stats = new StatsAccumulator();
            bool found = LocalScanners.ScanVibeSessions(vibeHome, stats);
            LocalScanners.ScanPiSessions(p => string.Equals(p, "mistral", StringComparison.OrdinalIgnoreCase), stats);
            LocalScanners.ScanOpenCodeDb(p => string.Equals(p, "mistral", StringComparison.OrdinalIgnoreCase), stats);
            if (!found && !stats.HasAnyData) return Task.FromResult(list);

            var rec = new AgentRecord { Id = "vibe", Name = "Mistral Vibe", IconId = "vibe", LineId = "vibe", Ready = true };
            string whoami = Path.Combine(vibeHome, "whoami_cache.json");
            if (File.Exists(whoami))
            {
                var w = JsonHelper.ParseDict(File.ReadAllText(whoami, Encoding.UTF8));
                string plan = JsonHelper.Str(w, "plan");
                if (!string.IsNullOrEmpty(plan)) rec.TierLabel = char.ToUpperInvariant(plan[0]) + plan.Substring(1);
            }
            stats.ApplyTo(rec, false);
            list.Add(rec);
            return Task.FromResult(list);
        }

        // ------------------------------------------------------------ Qwen Code (local chats/*.jsonl)

        private static Task<List<AgentRecord>> CollectQwenAsync()
        {
            var list = new List<AgentRecord>();
            string qwenHome = Environment.GetEnvironmentVariable("QWEN_HOME");
            if (string.IsNullOrEmpty(qwenHome)) qwenHome = Path.Combine(AppPaths.UserHome, ".qwen");
            if (!Directory.Exists(qwenHome)) return Task.FromResult(list);

            var stats = new StatsAccumulator();
            bool found = LocalScanners.ScanQwenSessions(qwenHome, stats);
            LocalScanners.ScanPiSessions(p => p == "alibaba-coding-plan" || p == "alibaba-token-plan" || p == "qwen-token-plan" || p == "qwen-portal", stats);
            if (!found && !stats.HasAnyData) return Task.FromResult(list);

            var rec = new AgentRecord { Id = "qwen", Name = "Qwen Code", IconId = "qwen", LineId = "qwen", Ready = true };
            stats.ApplyTo(rec, false);
            list.Add(rec);
            return Task.FromResult(list);
        }

        public static bool HasExistingLocalAuth(string providerId)
        {
            string id = (providerId ?? "").ToLowerInvariant();
            try
            {
                switch (id)
                {
                    case "claude":
                    {
                        string cd = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
                        string root = !string.IsNullOrWhiteSpace(cd) ? cd : Path.Combine(AppPaths.UserHome, ".claude");
                        return !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CLAUDE_CODE_OAUTH_TOKEN"))
                            || File.Exists(Path.Combine(root, ".credentials.json"))
                            || File.Exists(Path.Combine(root, "credentials.json"));
                    }
                    case "codex":
                    {
                        string ch = Environment.GetEnvironmentVariable("CODEX_HOME");
                        string root = !string.IsNullOrWhiteSpace(ch) ? ch : Path.Combine(AppPaths.UserHome, ".codex");
                        return File.Exists(Path.Combine(root, "auth.json"));
                    }
                    case "grok":
                    {
                        string gh = Environment.GetEnvironmentVariable("GROK_HOME");
                        string root = !string.IsNullOrWhiteSpace(gh) ? gh : Path.Combine(AppPaths.UserHome, ".grok");
                        return File.Exists(Path.Combine(root, "auth.json"));
                    }
                    case "agy":
                    {
                        string ad = Environment.GetEnvironmentVariable("AGY_DIR");
                        string root = !string.IsNullOrWhiteSpace(ad) ? ad : Path.Combine(AppPaths.UserHome, ".gemini", "antigravity-cli");
                        var c = AppStorage.LoadCache("agy_primary");
                        return File.Exists(Path.Combine(root, "antigravity-oauth-token"))
                            || (c != null && JsonHelper.Arr(c, "limits") != null && JsonHelper.Arr(c, "limits").Length > 0);
                    }
                    case "copilot":
                        return !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("COPILOT_QUOTA_TOKEN"))
                            || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GH_TOKEN"))
                            || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GITHUB_TOKEN"))
                            || File.Exists(Path.Combine(AppPaths.LocalAppData, "copilot", "copilot-user-cache.json"));
                    case "cursor":
                        return !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CURSOR_AUTH_TOKEN"))
                            || File.Exists(Path.Combine(AppPaths.AppData, "Cursor", "User", "globalStorage", "state.vscdb"))
                            || File.Exists(Path.Combine(AppPaths.UserHome, ".config", "cursor", "auth.json"))
                            || File.Exists(Path.Combine(AppPaths.AppData, "cursor", "auth.json"));
                    case "muse":
                        return File.Exists(Path.Combine(AppPaths.UserHome, ".config", "muse", "auth.json"))
                            || File.Exists(Path.Combine(AppPaths.AppData, "muse", "auth.json"));
                    case "kimi":
                        return !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("KIMI_API_KEY"))
                            || File.Exists(Path.Combine(AppPaths.UserHome, ".kimi-code", "auth.json"));
                }
            }
            catch { }
            return false;
        }

        public static async Task<Tuple<bool, string>> ValidateOAuthTokenAsync(string providerId, string token)
        {
            if (string.IsNullOrWhiteSpace(token))
                return Tuple.Create(false, "Please paste a token.");
            if (string.Equals(providerId, "agy", StringComparison.OrdinalIgnoreCase))
            {
                var headers = new Dictionary<string, string>
                {
                    { "Authorization", "Bearer " + token.Trim() },
                    { "User-Agent", "antigravity" }
                };
                var resp = await SendAsync(HttpMethod.Post, "https://daily-cloudcode-pa.googleapis.com/v1internal:loadCodeAssist", headers, "{}").ConfigureAwait(false);
                if (resp.Status == 200) return Tuple.Create(true, "Token verified.");
                if (resp.Status == 401 || resp.Status == 403)
                    return Tuple.Create(false, "Google rejected this token (HTTP " + resp.Status + "). Sign in via `agy login` instead.");
                if (resp.TransportError) return Tuple.Create(false, "Could not reach Google to verify token.");
                return Tuple.Create(false, "Token check failed (HTTP " + resp.Status + ").");
            }
            return Tuple.Create(true, "Saved.");
        }

        public static async Task<Tuple<bool, string>> ValidateApiKeyAsync(string providerId, string apiKey)
        {
            if (string.IsNullOrWhiteSpace(apiKey))
                return Tuple.Create(false, "Please enter an API key.");

            string url = null;
            var method = HttpMethod.Get;
            string body = null;
            var headers = new Dictionary<string, string>();
            switch (providerId.ToLowerInvariant())
            {
                case "openrouter":
                    url = "https://openrouter.ai/api/v1/key";
                    headers["Authorization"] = "Bearer " + apiKey;
                    break;
                case "deepseek":
                    url = "https://api.deepseek.com/user/balance";
                    headers["Authorization"] = "Bearer " + apiKey;
                    break;
                case "fireworks":
                    url = "https://api.fireworks.ai/v1/accounts";
                    headers["Authorization"] = "Bearer " + apiKey;
                    break;
                case "synthetic":
                    url = "https://api.synthetic.new/v2/quotas";
                    headers["Authorization"] = "Bearer " + apiKey;
                    break;
                case "zai":
                    url = "https://api.z.ai/api/monitor/usage/quota/limit";
                    headers["Authorization"] = apiKey;
                    headers["Accept-Language"] = "en-US,en";
                    break;
                case "ollama":
                    url = "https://ollama.com/api/balance";
                    headers["Authorization"] = "Bearer " + apiKey;
                    break;
                case "minimax":
                {
                    string region = (Environment.GetEnvironmentVariable("MINIMAX_REGION") ?? "").Trim().ToLowerInvariant();
                    string host = (region == "cn" || region == "china") ? "https://api.minimaxi.com" : "https://api.minimax.io";
                    url = host + "/v1/token_plan/remains";
                    headers["Authorization"] = "Bearer " + apiKey;
                    break;
                }
                case "opencode-go":
                    url = "https://opencode.ai/inference/go/v1/usage";
                    headers["Authorization"] = "Bearer " + apiKey;
                    headers["User-Agent"] = AppInfo.UserAgent;
                    break;
                case "kimi":
                    url = "https://api.kimi.com/coding/v1/usages";
                    headers["Authorization"] = "Bearer " + apiKey;
                    break;
                case "muse":
                    url = "https://api.meta.ai/muse-code/key";
                    method = HttpMethod.Post;
                    body = "{}";
                    headers["Authorization"] = "Bearer " + apiKey;
                    break;
                case "kimchi":
                {
                    string kr = (Environment.GetEnvironmentVariable("KIMCHI_REGION") ?? "").Trim().ToLowerInvariant();
                    string kh = kr == "eu" ? "https://llm.eu.kimchi.dev" : "https://llm.kimchi.dev";
                    url = kh + "/v1/credits";
                    headers["Authorization"] = "Bearer " + apiKey;
                    break;
                }
                default:
                    return Tuple.Create(true, "Saved.");
            }

            var resp = await SendAsync(method, url, headers, body).ConfigureAwait(false);
            if (resp.Status == 200)
            {
                // Z.ai and MiniMax return HTTP 200 with error fields on invalid keys
                string pid = providerId.ToLowerInvariant();
                if (pid == "zai")
                {
                    var d = JsonHelper.ParseDict(resp.Body);
                    long code = JsonHelper.Long(d, "code", 200);
                    if (code == 401 || code == 403 || (d.ContainsKey("success") && !JsonHelper.Bool(d, "success", true)))
                        return Tuple.Create(false, "Z.ai rejected this API key (" + JsonHelper.Str(d, "msg", "invalid key") + ").");
                }
                else if (pid == "minimax")
                {
                    var d = JsonHelper.ParseDict(resp.Body);
                    var br = JsonHelper.Dict(d, "base_resp");
                    long code = br != null ? JsonHelper.Long(br, "status_code", 0) : 0;
                    if (code != 0)
                        return Tuple.Create(false, "MiniMax rejected this API key (" + JsonHelper.Str(br, "status_msg", "code " + code) + ").");
                }
                return Tuple.Create(true, "Verified and connected.");
            }
            if (resp.Status == 401 || resp.Status == 403) return Tuple.Create(false, "Provider rejected this API key (HTTP " + resp.Status + ").");
            if (resp.TransportError) return Tuple.Create(true, "Saved (offline — will verify on next refresh).");
            return Tuple.Create(true, "Saved (HTTP " + resp.Status + ").");
        }

        // ------------------------------------------------------------ Helpers

        private static bool IsPrimaryId(string providerId, string credId)
        {
            return string.IsNullOrEmpty(credId)
                || string.Equals(credId, "primary", StringComparison.OrdinalIgnoreCase)
                || string.Equals(credId, providerId + "_primary", StringComparison.OrdinalIgnoreCase);
        }

        private static double Clamp01(double v)
        {
            if (double.IsNaN(v) || v < 0) return 0;
            if (v > 1) return 1;
            return v;
        }

        private static void SaveLimitsCache(string key, List<LimitWindow> limits, string plan)
        {
            var rawLimits = new List<Dictionary<string, object>>();
            foreach (var l in limits)
            {
                rawLimits.Add(new Dictionary<string, object>
                {
                    { "label", l.Label },
                    { "title", l.Title },
                    { "percent", l.Percent },
                    { "resetsAt", l.ResetsAt ?? "" }
                });
            }
            AppStorage.SaveCache(key, new Dictionary<string, object>
            {
                { "fetchedAtMs", NowMs() },
                { "plan", plan ?? "" },
                { "limits", rawLimits }
            });
        }

        private static void ApplyCachedLimits(AgentRecord rec, Dictionary<string, object> cached, bool stale)
        {
            rec.LimitsStale = stale;
            rec.LimitsFetchedAtMs = JsonHelper.Long(cached, "fetchedAtMs");
            if (string.IsNullOrEmpty(rec.TierLabel))
                rec.TierLabel = JsonHelper.Str(cached, "plan");
            var arr = JsonHelper.Arr(cached, "limits");
            if (arr != null)
            {
                foreach (var item in arr)
                {
                    var d = item as Dictionary<string, object>;
                    if (d == null) continue;
                    rec.Limits.Add(new LimitWindow
                    {
                        Label = JsonHelper.Str(d, "label"),
                        Title = JsonHelper.Str(d, "title"),
                        Percent = Clamp01(JsonHelper.Num(d, "percent", 0)),
                        ResetsAt = JsonHelper.Str(d, "resetsAt")
                    });
                }
            }
        }

        // ------------------------------------------------------------ Demo Data (--demo)

        public static List<AgentRecord> BuildDemoRecords()
        {
            var now = DateTimeOffset.UtcNow;
            return new List<AgentRecord>
            {
                new AgentRecord
                {
                    Id = "agy",
                    Name = "Gemini",
                    IconId = "agy",
                    LineId = "agy",
                    TierLabel = "Ultra",
                    Ready = true,
                    TodayPrompts = 1,
                    TodaySessions = 1,
                    TodayTotalTokens = 142000,
                    RecentDays = new List<DayTokens>
                    {
                        new DayTokens { Date = DateTime.Today.AddDays(-1).ToString("yyyy-MM-dd"), MessageCount = 820000 },
                        new DayTokens { Date = DateTime.Today.ToString("yyyy-MM-dd"), MessageCount = 580000 }
                    },
                    ModelUsage = new Dictionary<string, ModelTokenBucket>
                    {
                        { "gemini-3-pro", new ModelTokenBucket { InputTokens = 900000, OutputTokens = 500000 } }
                    },
                    Limits = new List<LimitWindow>
                    {
                        new LimitWindow { Label = "Session", Title = "Session", Percent = 0.22, ResetsAt = now.AddHours(4).AddMinutes(59).ToString("o") },
                        new LimitWindow { Label = "Weekly", Title = "Weekly", Percent = 0.14, ResetsAt = now.AddDays(6).AddHours(21).ToString("o") }
                    }
                },
                new AgentRecord
                {
                    Id = "claude",
                    Name = "Claude",
                    IconId = "claude",
                    LineId = "claude:work",
                    TierLabel = "Max 20x",
                    Ready = true,
                    TodayPrompts = 18,
                    TodaySessions = 3,
                    TodayTotalTokens = 410000,
                    Account = new AccountEntry { Id = "work", Label = "Work", Email = "work@acme.dev", Active = true, Primary = true },
                    Limits = new List<LimitWindow>
                    {
                        new LimitWindow { Label = "Session", Title = "Session", Percent = 0.64, ResetsAt = now.AddHours(2).AddMinutes(18).ToString("o") },
                        new LimitWindow
                        {
                            Label = "Weekly", Title = "Weekly", Percent = 0.38, ResetsAt = now.AddDays(4).AddHours(9).ToString("o"),
                            Scoped = new List<LimitWindow> { new LimitWindow { Title = "Opus", Percent = 0.51 } }
                        }
                    }
                },
                new AgentRecord
                {
                    Id = "claude",
                    Name = "Claude",
                    IconId = "claude",
                    LineId = "claude:personal",
                    TierLabel = "Pro",
                    Ready = true,
                    Account = new AccountEntry { Id = "personal", Label = "Personal", Email = "me@gmail.com", Active = false, Primary = false },
                    Limits = new List<LimitWindow>
                    {
                        new LimitWindow { Label = "Session", Title = "Session", Percent = 0.08, ResetsAt = now.AddHours(4).AddMinutes(40).ToString("o") },
                        new LimitWindow { Label = "Weekly", Title = "Weekly", Percent = 0.12, ResetsAt = now.AddDays(5).AddHours(14).ToString("o") }
                    }
                },
                new AgentRecord
                {
                    Id = "codex",
                    Name = "Codex",
                    IconId = "codex",
                    LineId = "codex",
                    TierLabel = "Pro 200",
                    Ready = true,
                    Limits = new List<LimitWindow>
                    {
                        new LimitWindow { Label = "Session", Title = "Session", Percent = 0.31, ResetsAt = now.AddHours(3).AddMinutes(12).ToString("o") },
                        new LimitWindow { Label = "Weekly", Title = "Weekly", Percent = 0.45, ResetsAt = now.AddDays(3).AddHours(6).ToString("o") }
                    }
                },
                new AgentRecord
                {
                    Id = "openrouter",
                    Name = "OpenRouter",
                    IconId = "openrouter",
                    LineId = "openrouter",
                    TierLabel = "Prepaid",
                    Ready = true,
                    HasPromptStats = false,
                    Balance = new BalanceInfo { Remaining = 24.60, Funded = 50.00, Spent = 25.40, Currency = "USD", Estimated = false }
                },
                new AgentRecord
                {
                    Id = "fireworks",
                    Name = "Fireworks",
                    IconId = "fireworks",
                    LineId = "fireworks",
                    TierLabel = "Tier 2",
                    Ready = true,
                    HasPromptStats = false,
                    Spend = new SpendInfo
                    {
                        Amount = 14.82,
                        Currency = "USD",
                        Days = new List<double> { 0, 0.2, 0.4, 0, 1.1, 0.8, 0.3, 0, 0, 0.9, 1.5, 0.6, 0.2, 0.4, 0, 0.7, 1.8, 0.9, 0.5, 0.1, 0, 0.4, 0.6, 1.2, 0.3, 0.4, 0.2, 0.5, 0.82, 0.6 }
                    }
                }
            };
        }
    }
}
