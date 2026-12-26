using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace AgentsPlugin
{
    /// <summary>
    /// Minimal zero-dependency read-only SQLite wrapper over Windows 11's built-in winsqlite3.dll.
    /// Never writes, locks, or modifies any database.
    /// </summary>
    public static class WinSqlite
    {
        private const int SQLITE_OPEN_READONLY = 0x00000001;
        private const int SQLITE_ROW = 100;
        private const int SQLITE_OK = 0;

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_open_v2([MarshalAs(UnmanagedType.LPUTF8Str)] string filename, out IntPtr db, int flags, IntPtr vfs);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_close_v2(IntPtr db);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_prepare_v2(IntPtr db, [MarshalAs(UnmanagedType.LPUTF8Str)] string sql, int nByte, out IntPtr stmt, IntPtr tail);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_step(IntPtr stmt);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_finalize(IntPtr stmt);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_column_count(IntPtr stmt);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr sqlite3_column_name(IntPtr stmt, int col);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr sqlite3_column_text(IntPtr stmt, int col);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern long sqlite3_column_int64(IntPtr stmt, int col);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern double sqlite3_column_double(IntPtr stmt, int col);

        private static string PtrToUtf8(IntPtr ptr)
        {
            if (ptr == IntPtr.Zero) return "";
            int len = 0;
            while (Marshal.ReadByte(ptr, len) != 0) len++;
            if (len == 0) return "";
            var buf = new byte[len];
            Marshal.Copy(ptr, buf, 0, len);
            return Encoding.UTF8.GetString(buf);
        }

        public static List<Dictionary<string, object>> QueryReadOnly(string dbPath, string sql, int maxRows = 50000)
        {
            var rows = new List<Dictionary<string, object>>();
            if (string.IsNullOrEmpty(dbPath) || !File.Exists(dbPath)) return rows;
            IntPtr db = IntPtr.Zero;
            try
            {
                if (sqlite3_open_v2(dbPath, out db, SQLITE_OPEN_READONLY, IntPtr.Zero) != SQLITE_OK || db == IntPtr.Zero)
                    return rows;
                IntPtr stmt = IntPtr.Zero;
                if (sqlite3_prepare_v2(db, sql, -1, out stmt, IntPtr.Zero) != SQLITE_OK || stmt == IntPtr.Zero)
                    return rows;
                try
                {
                    int colCount = sqlite3_column_count(stmt);
                    var names = new string[colCount];
                    for (int i = 0; i < colCount; i++)
                        names[i] = PtrToUtf8(sqlite3_column_name(stmt, i));

                    int count = 0;
                    while (count < maxRows && sqlite3_step(stmt) == SQLITE_ROW)
                    {
                        var row = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                        for (int i = 0; i < colCount; i++)
                            row[names[i]] = PtrToUtf8(sqlite3_column_text(stmt, i));
                        rows.Add(row);
                        count++;
                    }
                }
                finally
                {
                    sqlite3_finalize(stmt);
                }
            }
            catch (DllNotFoundException) { }
            catch (BadImageFormatException) { }
            catch (EntryPointNotFoundException) { }
            catch { }
            finally
            {
                if (db != IntPtr.Zero)
                {
                    try { sqlite3_close_v2(db); } catch { }
                }
            }
            return rows;
        }
    }

    /// <summary>
    /// Accumulates per-day tokens (7d window), per-day estimated costs (30d window),
    /// per-model buckets, prompts, and unique sessions.
    /// </summary>
    public sealed class StatsAccumulator
    {
        public const int SpendDaysCount = 30;
        public readonly string TodayKey;
        public readonly DateTime TodayDate;
        public readonly string[] RecentDates;
        public readonly string[] SpendDates;

        private readonly Dictionary<string, long> _recent = new Dictionary<string, long>(StringComparer.Ordinal);
        private readonly Dictionary<string, double> _spendCosts = new Dictionary<string, double>(StringComparer.Ordinal);
        private readonly Dictionary<string, long> _todayByModel = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, ModelTokenBucket> _models = new Dictionary<string, ModelTokenBucket>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _sessions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _todaySessions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _activeDates = new HashSet<string>(StringComparer.Ordinal);

        public long TodayPrompts;
        public long TotalPrompts;
        public long TodayTokens;

        public StatsAccumulator(DateTime? today = null)
        {
            TodayDate = (today ?? DateTime.Today).Date;
            TodayKey = TodayDate.ToString("yyyy-MM-dd");
            RecentDates = new string[7];
            for (int i = 0; i < 7; i++)
            {
                string dk = TodayDate.AddDays(-(6 - i)).ToString("yyyy-MM-dd");
                RecentDates[i] = dk;
                _recent[dk] = 0;
            }
            SpendDates = new string[SpendDaysCount];
            for (int i = 0; i < SpendDaysCount; i++)
            {
                string dk = TodayDate.AddDays(-(SpendDaysCount - 1 - i)).ToString("yyyy-MM-dd");
                SpendDates[i] = dk;
                _spendCosts[dk] = 0;
            }
        }

        public bool HasAnyData
        {
            get { return TotalPrompts > 0 || _sessions.Count > 0 || _models.Count > 0; }
        }

        public void Add(string day, string session, string model, long inputTok, long outputTok, long cacheRead, long cacheWrite, long prompts = 1, double cost = 0)
        {
            inputTok = Math.Max(0, inputTok);
            outputTok = Math.Max(0, outputTok);
            cacheRead = Math.Max(0, cacheRead);
            cacheWrite = Math.Max(0, cacheWrite);
            long total = inputTok + outputTok + cacheRead + cacheWrite;
            if (total <= 0 && prompts <= 0) return;

            if (!string.IsNullOrEmpty(day) && _spendCosts.ContainsKey(day) && cost > 0 && !double.IsNaN(cost) && !double.IsInfinity(cost))
                _spendCosts[day] += cost;
            if (prompts > 0) TotalPrompts += prompts;
            if (!string.IsNullOrEmpty(session)) _sessions.Add(session);
            if (!string.IsNullOrEmpty(day)) _activeDates.Add(day);

            if (total > 0)
            {
                string m = string.IsNullOrWhiteSpace(model) ? "unknown" : model;
                ModelTokenBucket b;
                if (!_models.TryGetValue(m, out b)) { b = new ModelTokenBucket(); _models[m] = b; }
                b.InputTokens += inputTok;
                b.OutputTokens += outputTok;
                b.CacheReadInputTokens += cacheRead;
                b.CacheCreationInputTokens += cacheWrite;
            }
            if (!string.IsNullOrEmpty(day) && _recent.ContainsKey(day))
                _recent[day] += total;
            if (day == TodayKey)
            {
                if (prompts > 0) TodayPrompts += prompts;
                if (!string.IsNullOrEmpty(session)) _todaySessions.Add(session);
                TodayTokens += total;
                if (total > 0)
                {
                    string m = string.IsNullOrWhiteSpace(model) ? "unknown" : model;
                    _todayByModel[m] = (_todayByModel.ContainsKey(m) ? _todayByModel[m] : 0) + total;
                }
            }
        }

        public void AddPrompts(string day, string session, long count = 1)
        {
            if (count > 0) TotalPrompts += count;
            if (!string.IsNullOrEmpty(session)) _sessions.Add(session);
            if (!string.IsNullOrEmpty(day))
            {
                _activeDates.Add(day);
                if (day == TodayKey)
                {
                    if (count > 0) TodayPrompts += count;
                    if (!string.IsNullOrEmpty(session)) _todaySessions.Add(session);
                }
            }
        }

        public SpendInfo BuildEstimatedSpend()
        {
            var days = new List<double>(SpendDaysCount);
            double sum = 0;
            bool any = false;
            foreach (var dk in SpendDates)
            {
                double v = Math.Round(_spendCosts[dk], 4);
                if (v > 0) any = true;
                sum += v;
                days.Add(v);
            }
            if (!any) return null;
            return new SpendInfo
            {
                Amount = Math.Round(sum, 4),
                Cap = 0,
                Currency = "USD",
                Days = days,
                Estimated = true,
                Through = TodayKey
            };
        }

        public void ApplyTo(AgentRecord rec, bool includeEstimatedSpend = false)
        {
            if (rec == null) return;
            rec.TodayPrompts += TodayPrompts;
            rec.TodaySessions += _todaySessions.Count;
            rec.TodayTotalTokens += TodayTokens;
            rec.TotalPrompts += TotalPrompts;
            rec.TotalSessions += _sessions.Count;
            rec.HasLocalStats = rec.HasLocalStats || HasAnyData;

            foreach (var kv in _todayByModel)
                rec.TodayTokensByModel[kv.Key] = (rec.TodayTokensByModel.ContainsKey(kv.Key) ? rec.TodayTokensByModel[kv.Key] : 0) + kv.Value;

            foreach (var kv in _models)
            {
                ModelTokenBucket existing;
                if (!rec.ModelUsage.TryGetValue(kv.Key, out existing))
                {
                    existing = new ModelTokenBucket();
                    rec.ModelUsage[kv.Key] = existing;
                }
                existing.InputTokens += kv.Value.InputTokens;
                existing.OutputTokens += kv.Value.OutputTokens;
                existing.CacheReadInputTokens += kv.Value.CacheReadInputTokens;
                existing.CacheCreationInputTokens += kv.Value.CacheCreationInputTokens;
            }

            foreach (var dk in RecentDates)
            {
                long tok = _recent[dk];
                if (tok <= 0) continue;
                var ex = rec.RecentDays.Find(x => x.Date == dk);
                if (ex != null) ex.MessageCount += tok;
                else rec.RecentDays.Add(new DayTokens { Date = dk, MessageCount = tok });
            }

            var allDates = new HashSet<string>(rec.ActiveDates, StringComparer.Ordinal);
            foreach (var d in _activeDates) allDates.Add(d);
            rec.ActiveDates = new List<string>(allDates);
            rec.ActiveDates.Sort(StringComparer.Ordinal);
            rec.ActiveDays = rec.ActiveDates.Count;

            if (includeEstimatedSpend && rec.Spend == null)
            {
                var sp = BuildEstimatedSpend();
                if (sp != null) rec.Spend = sp;
            }
        }
    }

    public static class LocalScanners
    {
        private const long MaxSessionFileBytes = 128L * 1024 * 1024;

        public static string LocalDay(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            raw = raw.Trim();
            double epoch;
            if (double.TryParse(raw, NumberStyles.Any, CultureInfo.InvariantCulture, out epoch) && epoch > 0 && !double.IsNaN(epoch) && !double.IsInfinity(epoch))
            {
                try
                {
                    if (epoch > 1e14) epoch /= 1e6; // microseconds
                    else if (epoch > 1e11) epoch /= 1e3; // milliseconds
                    DateTime ld = DateTimeOffset.FromUnixTimeSeconds((long)epoch).ToLocalTime().Date;
                    return (ld.Year >= 2000 && ld.Year <= 2100) ? ld.ToString("yyyy-MM-dd") : "";
                }
                catch { return ""; }
            }
            DateTimeOffset dto;
            if (DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out dto))
            {
                DateTime ld = dto.ToLocalTime().Date;
                return (ld.Year >= 2000 && ld.Year <= 2100) ? ld.ToString("yyyy-MM-dd") : "";
            }
            return "";
        }

        private static string ShortModel(string raw, string fallback = "unknown")
        {
            if (string.IsNullOrWhiteSpace(raw)) return fallback;
            string s = raw.Trim().TrimEnd('/');
            int slash = s.LastIndexOf('/');
            if (slash >= 0 && slash < s.Length - 1) s = s.Substring(slash + 1);
            int colon = s.IndexOf(':');
            if (colon > 0 && !s.EndsWith(":cloud", StringComparison.OrdinalIgnoreCase)) s = s.Substring(0, colon);
            return s.Length > 120 ? s.Substring(0, 120) : (string.IsNullOrEmpty(s) ? fallback : s);
        }

        // ------------------------------------------------------------ Codex native sessions

        public static void ScanCodexSessions(string codexHome, StatsAccumulator stats)
        {
            string sessDir = Path.Combine(codexHome, "sessions");
            if (!Directory.Exists(sessDir)) return;
            try
            {
                foreach (var file in Directory.EnumerateFiles(sessDir, "*.jsonl", SearchOption.AllDirectories))
                {
                    try
                    {
                        var fi = new FileInfo(file);
                        if (fi.Length > MaxSessionFileBytes) continue;
                        string sessionId = Path.GetFileNameWithoutExtension(file);
                        string currentModel = "codex";
                        bool skipNonOpenAi = false;
                        foreach (var line in File.ReadLines(file))
                        {
                            if (string.IsNullOrWhiteSpace(line)) continue;
                            if (!line.Contains("token") && !line.Contains("session_meta") && !line.Contains("user_message") && !line.Contains("UserMessage") && !line.Contains("model"))
                                continue;
                            var d = JsonHelper.ParseDict(line);
                            if (d == null || d.Count == 0) continue;
                            string type = JsonHelper.Str(d, "type");
                            var payload = JsonHelper.Dict(d, "payload") ?? d;
                            string dk = LocalDay(JsonHelper.Str(d, "timestamp"));
                            if (string.IsNullOrEmpty(dk)) dk = LocalDay(JsonHelper.Str(payload, "timestamp"));

                            if (type == "session_meta")
                            {
                                string mp = JsonHelper.Str(payload, "model_provider");
                                if (!string.IsNullOrEmpty(mp) && !string.Equals(mp, "openai", StringComparison.OrdinalIgnoreCase))
                                {
                                    skipNonOpenAi = true;
                                    break;
                                }
                                string sid = JsonHelper.Str(payload, "session_id");
                                if (string.IsNullOrEmpty(sid)) sid = JsonHelper.Str(payload, "parent_thread_id");
                                if (string.IsNullOrEmpty(sid)) sid = JsonHelper.Str(payload, "id");
                                if (!string.IsNullOrEmpty(sid)) sessionId = sid;
                                string m = JsonHelper.Str(payload, "model");
                                if (!string.IsNullOrEmpty(m)) currentModel = ShortModel(m, "codex");
                                continue;
                            }
                            if (skipNonOpenAi) break;

                            string pType = JsonHelper.Str(payload, "type");
                            if (type == "event_msg" && pType == "user_message" || pType == "UserMessage")
                            {
                                stats.AddPrompts(dk, sessionId, 1);
                                continue;
                            }
                            if (type == "token_usage_record" || (type == "event_msg" && pType == "token_count"))
                            {
                                string m = JsonHelper.Str(payload, "model");
                                if (!string.IsNullOrEmpty(m)) currentModel = ShortModel(m, "codex");
                                var info = JsonHelper.Dict(payload, "info") ?? payload;
                                var usage = JsonHelper.Dict(info, "last_token_usage") ?? JsonHelper.Dict(payload, "usage") ?? info;
                                long inp = JsonHelper.Long(usage, "input_tokens");
                                long cached = JsonHelper.Long(usage, "cached_input_tokens");
                                long outp = JsonHelper.Long(usage, "output_tokens") + JsonHelper.Long(usage, "reasoning_output_tokens");
                                long uncached = Math.Max(0, inp - cached);
                                if (uncached + cached + outp > 0)
                                    stats.Add(dk, sessionId, currentModel, uncached, outp, cached, 0, 0);
                            }
                        }
                    }
                    catch { }
                }
            }
            catch { }
        }

        // ------------------------------------------------------------ Grok native sessions (usage.json + summary.json)

        public static void ScanGrokSessions(string grokHome, StatsAccumulator stats)
        {
            string sessRoot = Path.Combine(grokHome, "sessions");
            if (!Directory.Exists(sessRoot)) return;
            var seenTurns = new HashSet<string>(StringComparer.Ordinal);
            try
            {
                foreach (var folder in Directory.GetDirectories(sessRoot))
                {
                    foreach (var session in Directory.GetDirectories(folder))
                    {
                        string sid = Path.GetFileName(session);
                        bool subagent = false;
                        string sumPath = Path.Combine(session, "summary.json");
                        if (File.Exists(sumPath))
                        {
                            var summary = JsonHelper.ParseDict(File.ReadAllText(sumPath, Encoding.UTF8));
                            subagent = JsonHelper.Str(summary, "session_kind").StartsWith("subagent", StringComparison.OrdinalIgnoreCase);
                            string sd = LocalDay(JsonHelper.Str(summary, "last_active_at"));
                            if (!string.IsNullOrEmpty(sd)) stats.AddPrompts(sd, sid, 0);
                        }
                        string usagePath = Path.Combine(session, "usage.json");
                        if (!File.Exists(usagePath)) continue;
                        var usage = JsonHelper.ParseDict(File.ReadAllText(usagePath, Encoding.UTF8));
                        var turns = JsonHelper.Arr(usage, "turns");
                        if (turns == null) continue;
                        foreach (var to in turns)
                        {
                            var turn = to as Dictionary<string, object>;
                            if (turn == null) continue;
                            string ended = JsonHelper.Str(turn, "endedAt");
                            string dk = LocalDay(ended);
                            if (string.IsNullOrEmpty(dk)) continue;
                            var mu = JsonHelper.Dict(turn, "modelUsage");
                            string dedupKey = ended + "|" + (mu != null ? JsonHelper.Serialize(mu) : "");
                            if (!seenTurns.Add(dedupKey)) continue;
                            if (!subagent) stats.AddPrompts(dk, sid, 1);
                            if (mu == null) continue;
                            foreach (var kv in mu)
                            {
                                var b = kv.Value as Dictionary<string, object>;
                                if (b == null) continue;
                                long cached = JsonHelper.Long(b, "cachedReadTokens");
                                long uncached = Math.Max(0, JsonHelper.Long(b, "inputTokens") - cached);
                                long outp = JsonHelper.Long(b, "outputTokens");
                                long created = JsonHelper.Long(b, "cacheCreationTokens");
                                stats.Add(dk, sid, kv.Key, uncached, outp, cached, created, 0);
                            }
                        }
                    }
                }
            }
            catch { }
        }

        // ------------------------------------------------------------ Muse native sessions + session-index.db

        public static void ScanMuseSessions(string museDataDir, StatsAccumulator stats)
        {
            string idxDb = Path.Combine(museDataDir, "session-index.db");
            if (File.Exists(idxDb))
            {
                var rows = WinSqlite.QueryReadOnly(idxDb, "SELECT session_id, created_at_us, prompt_count FROM sessions");
                foreach (var r in rows)
                {
                    string sid = JsonHelper.Str(r, "session_id");
                    long prompts = JsonHelper.Long(r, "prompt_count");
                    string dk = LocalDay(JsonHelper.Str(r, "created_at_us"));
                    if (!string.IsNullOrEmpty(sid) && prompts > 0)
                        stats.AddPrompts(dk, "muse:" + sid, prompts);
                }
            }

            string sessRoot = Path.Combine(museDataDir, "sessions");
            if (!Directory.Exists(sessRoot)) return;
            var seenIds = new HashSet<string>(StringComparer.Ordinal);
            try
            {
                foreach (var file in Directory.EnumerateFiles(sessRoot, "session.jsonl", SearchOption.AllDirectories))
                {
                    if (file.Contains(".msp-view")) continue;
                    var fi = new FileInfo(file);
                    if (fi.Length > MaxSessionFileBytes) continue;
                    string sid = "muse:" + Path.GetFileName(Path.GetDirectoryName(file));
                    string currentModel = "muse-spark";
                    foreach (var line in File.ReadLines(file))
                    {
                        if (!line.Contains("usage") && !line.Contains("model_id")) continue;
                        var entry = JsonHelper.ParseDict(line);
                        var payload = JsonHelper.Dict(entry, "payload") ?? entry;
                        string id = JsonHelper.Str(entry, "id");
                        if (!string.IsNullOrEmpty(id) && !seenIds.Add(id)) continue;
                        string m = JsonHelper.Str(payload, "model_id");
                        if (!string.IsNullOrEmpty(m)) currentModel = ShortModel(m, "muse-spark");
                        var usage = JsonHelper.Dict(payload, "usage");
                        if (usage == null) continue;
                        string dk = LocalDay(JsonHelper.Str(entry, "recorded_at"));
                        long inp = JsonHelper.Long(usage, "input_tokens");
                        long cached = Math.Min(inp, JsonHelper.Long(usage, "cached_input_tokens") + JsonHelper.Long(usage, "cache_read_tokens"));
                        long outp = JsonHelper.Long(usage, "output_tokens");
                        if (inp + outp > 0)
                            stats.Add(dk, sid, currentModel, Math.Max(0, inp - cached), outp, cached, 0, 0);
                    }
                }
            }
            catch { }
        }

        // ------------------------------------------------------------ Kimi Code wire.jsonl sessions

        public static void ScanKimiSessions(string kimiHome, StatsAccumulator stats)
        {
            string sessRoot = Path.Combine(kimiHome, "sessions");
            if (!Directory.Exists(sessRoot)) return;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            try
            {
                foreach (var file in Directory.EnumerateFiles(sessRoot, "wire.jsonl", SearchOption.AllDirectories))
                {
                    var fi = new FileInfo(file);
                    if (fi.Length > MaxSessionFileBytes) continue;
                    string sid = Path.GetFileName(Path.GetDirectoryName(file));
                    foreach (var line in File.ReadLines(file))
                    {
                        if (!line.Contains("usage.record") && !line.Contains("turn.prompt") && !line.Contains("turn.steer")) continue;
                        var d = JsonHelper.ParseDict(line);
                        string type = JsonHelper.Str(d, "type");
                        string dk = LocalDay(JsonHelper.Str(d, "timestamp"));
                        if (type == "turn.prompt" || type == "turn.steer")
                        {
                            stats.AddPrompts(dk, sid, 1);
                            continue;
                        }
                        if (type == "usage.record")
                        {
                            string rid = JsonHelper.Str(d, "id");
                            if (!string.IsNullOrEmpty(rid) && !seen.Add(rid)) continue;
                            var u = JsonHelper.Dict(d, "usage") ?? d;
                            long inp = JsonHelper.Long(u, "input_tokens");
                            long cached = JsonHelper.Long(u, "cache_read_tokens");
                            long outp = JsonHelper.Long(u, "output_tokens");
                            long cw = JsonHelper.Long(u, "cache_write_tokens");
                            string model = ShortModel(JsonHelper.Str(d, "model"), "kimi");
                            stats.Add(dk, sid, model, inp, outp, cached, cw, 0);
                        }
                    }
                }
            }
            catch { }
        }

        // ------------------------------------------------------------ Copilot CLI session-store.db

        public static double ScanCopilotStore(string copilotDir, StatsAccumulator stats)
        {
            string db = Path.Combine(copilotDir, "session-store.db");
            if (!File.Exists(db)) return 0;
            double nanoTotal = 0;
            var rows = WinSqlite.QueryReadOnly(db,
                "SELECT session_id, model, created_at, input_tokens, output_tokens, cache_read_tokens, cache_write_tokens, reasoning_tokens, total_nano_aiu, initiator FROM assistant_usage_events");
            foreach (var r in rows)
            {
                string sid = JsonHelper.Str(r, "session_id");
                string dk = LocalDay(JsonHelper.Str(r, "created_at"));
                string model = ShortModel(JsonHelper.Str(r, "model"), "copilot");
                long inp = JsonHelper.Long(r, "input_tokens");
                long outp = JsonHelper.Long(r, "output_tokens") + JsonHelper.Long(r, "reasoning_tokens");
                long cr = JsonHelper.Long(r, "cache_read_tokens");
                long cw = JsonHelper.Long(r, "cache_write_tokens");
                long nano = JsonHelper.Long(r, "total_nano_aiu");
                if (nano > 0) nanoTotal += nano;
                double estCost = nano > 0 ? (nano / 1e9) * 0.01 : 0; // 1e9 nano units = 1 credit ~= $0.01
                long prompts = string.Equals(JsonHelper.Str(r, "initiator"), "user", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
                stats.Add(dk, sid, model, inp, outp, cr, cw, prompts, estCost);
            }
            return nanoTotal / 1e9; // total AI credits spent locally
        }

        // ------------------------------------------------------------ Cursor IDE read-only state.vscdb token

        public static string TryReadCursorIdeToken()
        {
            string db = Path.Combine(AppPaths.AppData, "Cursor", "User", "globalStorage", "state.vscdb");
            if (!File.Exists(db)) return "";
            var rows = WinSqlite.QueryReadOnly(db, "SELECT value FROM ItemTable WHERE key = 'cursorAuth/accessToken' LIMIT 1", 1);
            return rows.Count > 0 ? JsonHelper.Str(rows[0], "value").Trim() : "";
        }

        // ------------------------------------------------------------ Shared Pi / omp / Kimchi session scanner

        public static void ScanPiSessions(Func<string, bool> acceptProvider, StatsAccumulator stats, IEnumerable<string> extraRoots = null)
        {
            var roots = new List<string>();
            string piEnv = Environment.GetEnvironmentVariable("PI_CODING_AGENT_DIR");
            if (!string.IsNullOrEmpty(piEnv)) roots.Add(Path.Combine(piEnv, "sessions"));
            string piSess = Environment.GetEnvironmentVariable("PI_CODING_AGENT_SESSION_DIR");
            if (!string.IsNullOrEmpty(piSess)) roots.Add(piSess);
            roots.Add(Path.Combine(AppPaths.UserHome, ".pi", "agent", "sessions"));
            roots.Add(Path.Combine(AppPaths.UserHome, ".omp", "agent", "sessions"));
            if (extraRoots != null) roots.AddRange(extraRoots);

            var seenRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var seenMsgs = new HashSet<string>(StringComparer.Ordinal);
            foreach (var root in roots)
            {
                if (string.IsNullOrEmpty(root) || !Directory.Exists(root) || !seenRoots.Add(root)) continue;
                try
                {
                    foreach (var file in Directory.EnumerateFiles(root, "*.jsonl", SearchOption.AllDirectories))
                    {
                        var fi = new FileInfo(file);
                        if (fi.Length > MaxSessionFileBytes) continue;
                        string sid = Path.GetFileNameWithoutExtension(file);
                        foreach (var line in File.ReadLines(file))
                        {
                            if (!line.Contains("\"usage\"")) continue;
                            var d = JsonHelper.ParseDict(line);
                            var msg = JsonHelper.Dict(d, "message") ?? d;
                            string provider = JsonHelper.Str(msg, "provider");
                            if (!acceptProvider(provider)) continue;
                            string mid = JsonHelper.Str(d, "id");
                            if (!string.IsNullOrEmpty(mid) && !seenMsgs.Add(mid)) continue;
                            var u = JsonHelper.Dict(msg, "usage");
                            if (u == null) continue;
                            long inp = JsonHelper.Long(u, "input");
                            long outp = JsonHelper.Long(u, "output");
                            long cr = JsonHelper.Long(u, "cacheRead");
                            long cw = JsonHelper.Long(u, "cacheWrite");
                            var costObj = JsonHelper.Dict(u, "cost");
                            double cost = costObj != null ? JsonHelper.Num(costObj, "total", 0) : JsonHelper.Num(u, "cost", 0);
                            if (double.IsNaN(cost) || cost < 0) cost = 0;
                            string dk = LocalDay(JsonHelper.Str(msg, "timestamp"));
                            if (string.IsNullOrEmpty(dk)) dk = LocalDay(JsonHelper.Str(d, "timestamp"));
                            string model = ShortModel(JsonHelper.Str(msg, "model"), provider);
                            stats.Add(dk, sid, model, inp, outp, cr, cw, 1, cost);
                        }
                    }
                }
                catch { }
            }
        }

        // ------------------------------------------------------------ Shared OpenCode SQLite DB scanner

        public static string OpenCodeDbPath()
        {
            string env = Environment.GetEnvironmentVariable("OPENCODE_DB");
            if (!string.IsNullOrEmpty(env) && File.Exists(env)) return env;
            string p1 = Path.Combine(AppPaths.LocalAppData, "opencode", "opencode.db");
            if (File.Exists(p1)) return p1;
            string p2 = Path.Combine(AppPaths.UserHome, ".local", "share", "opencode", "opencode.db");
            return File.Exists(p2) ? p2 : "";
        }

        public static void ScanOpenCodeDb(Func<string, bool> acceptProvider, StatsAccumulator stats)
        {
            string db = OpenCodeDbPath();
            if (string.IsNullOrEmpty(db)) return;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var table in new[] { "message", "session_message" })
            {
                var rows = WinSqlite.QueryReadOnly(db, "SELECT id, session_id, data FROM " + table);
                foreach (var r in rows)
                {
                    string id = JsonHelper.Str(r, "id");
                    if (!string.IsNullOrEmpty(id) && !seen.Add(id)) continue;
                    string dataRaw = JsonHelper.Str(r, "data");
                    if (string.IsNullOrEmpty(dataRaw) || !dataRaw.Contains("tokens")) continue;
                    var d = JsonHelper.ParseDict(dataRaw);
                    if (!string.Equals(JsonHelper.Str(d, "role"), "assistant", StringComparison.OrdinalIgnoreCase)) continue;
                    string prov = JsonHelper.Str(d, "providerID");
                    if (!acceptProvider(prov)) continue;
                    var tok = JsonHelper.Dict(d, "tokens");
                    if (tok == null) continue;
                    long inp = JsonHelper.Long(tok, "input");
                    long outp = JsonHelper.Long(tok, "output") + JsonHelper.Long(tok, "reasoning");
                    var cache = JsonHelper.Dict(tok, "cache");
                    long cr = cache != null ? JsonHelper.Long(cache, "read") : 0;
                    long cw = cache != null ? JsonHelper.Long(cache, "write") : 0;
                    double cost = JsonHelper.Num(d, "cost", 0);
                    if (double.IsNaN(cost) || cost < 0) cost = 0;
                    var timeObj = JsonHelper.Dict(d, "time");
                    string dk = timeObj != null ? LocalDay(JsonHelper.Str(timeObj, "created")) : "";
                    string model = ShortModel(JsonHelper.Str(d, "modelID"), prov);
                    stats.Add(dk, JsonHelper.Str(r, "session_id"), model, inp, outp, cr, cw, 1, cost);
                }
            }
        }

        // ------------------------------------------------------------ Hermes state.db scanner

        public static int ScanHermesHome(string hermesRoot, StatsAccumulator stats)
        {
            var dbs = new List<string>();
            string mainDb = Path.Combine(hermesRoot, "state.db");
            if (File.Exists(mainDb)) dbs.Add(mainDb);
            string profiles = Path.Combine(hermesRoot, "profiles");
            if (Directory.Exists(profiles))
            {
                try
                {
                    foreach (var p in Directory.GetDirectories(profiles))
                    {
                        string pdb = Path.Combine(p, "state.db");
                        if (File.Exists(pdb)) dbs.Add(pdb);
                    }
                }
                catch { }
            }
            foreach (var db in dbs)
            {
                var rows = WinSqlite.QueryReadOnly(db, "SELECT id, model, started_at, input_tokens, output_tokens FROM sessions");
                foreach (var r in rows)
                {
                    string dk = LocalDay(JsonHelper.Str(r, "started_at"));
                    long inp = JsonHelper.Long(r, "input_tokens");
                    long outp = JsonHelper.Long(r, "output_tokens");
                    string model = ShortModel(JsonHelper.Str(r, "model"), "hermes");
                    stats.Add(dk, JsonHelper.Str(r, "id"), model, inp, outp, 0, 0, 1);
                }
            }
            return dbs.Count;
        }

        // ------------------------------------------------------------ Mistral Vibe session scanner

        public static bool ScanVibeSessions(string vibeHome, StatsAccumulator stats)
        {
            string sessRoot = Path.Combine(vibeHome, "logs", "session");
            if (!Directory.Exists(sessRoot)) return false;
            bool foundAny = false;
            try
            {
                foreach (var dir in Directory.GetDirectories(sessRoot))
                {
                    string name = Path.GetFileName(dir);
                    if (name == "unified")
                    {
                        foreach (var sub in Directory.GetDirectories(dir))
                        {
                            string meta = Path.Combine(sub, "meta.json");
                            if (!File.Exists(meta)) continue;
                            foundAny = true;
                            var d = JsonHelper.ParseDict(File.ReadAllText(meta, Encoding.UTF8));
                            string dk = LocalDay(JsonHelper.Str(d, "start_time"));
                            var st = JsonHelper.Dict(d, "stats") ?? d;
                            long inp = JsonHelper.Long(st, "session_prompt_tokens");
                            long outp = JsonHelper.Long(st, "session_completion_tokens");
                            long prompts = Math.Max(0, JsonHelper.Long(st, "steps"));
                            string m = ShortModel(JsonHelper.Str(d, "model"), "mistral");
                            stats.Add(dk, Path.GetFileName(sub), m, inp, outp, 0, 0, prompts > 0 ? 1 : 0);
                        }
                    }
                    else if (name.StartsWith("session_", StringComparison.OrdinalIgnoreCase))
                    {
                        string meta = Path.Combine(dir, "meta.json");
                        if (!File.Exists(meta)) continue;
                        foundAny = true;
                        var d = JsonHelper.ParseDict(File.ReadAllText(meta, Encoding.UTF8));
                        string dk = LocalDay(JsonHelper.Str(d, "start_time"));
                        var st = JsonHelper.Dict(d, "stats") ?? d;
                        long inp = JsonHelper.Long(st, "session_prompt_tokens");
                        long outp = JsonHelper.Long(st, "session_completion_tokens");
                        string m = ShortModel(JsonHelper.Str(d, "model"), "mistral");
                        stats.Add(dk, name, m, inp, outp, 0, 0, 1);
                    }
                }
            }
            catch { }
            return foundAny;
        }

        // ------------------------------------------------------------ Qwen Code chats/*.jsonl scanner

        public static bool ScanQwenSessions(string qwenHome, StatsAccumulator stats)
        {
            string projRoot = Path.Combine(qwenHome, "projects");
            if (!Directory.Exists(projRoot)) return false;
            bool foundAny = false;
            try
            {
                foreach (var file in Directory.EnumerateFiles(projRoot, "*.jsonl", SearchOption.AllDirectories))
                {
                    if (!file.Contains(Path.DirectorySeparatorChar + "chats" + Path.DirectorySeparatorChar)) continue;
                    foundAny = true;
                    string sid = Path.GetFileNameWithoutExtension(file);
                    foreach (var line in File.ReadLines(file))
                    {
                        if (!line.Contains("token") && !line.Contains("\"type\":\"user\"")) continue;
                        var d = JsonHelper.ParseDict(line);
                        string dk = LocalDay(JsonHelper.Str(d, "timestamp"));
                        if (string.Equals(JsonHelper.Str(d, "type"), "user", StringComparison.OrdinalIgnoreCase))
                        {
                            stats.AddPrompts(dk, sid, 1);
                            continue;
                        }
                        var u = JsonHelper.Dict(d, "tokens") ?? JsonHelper.Dict(d, "usage");
                        if (u == null) continue;
                        long inp = JsonHelper.Long(u, "input");
                        if (inp == 0) inp = JsonHelper.Long(u, "prompt_tokens");
                        long outp = JsonHelper.Long(u, "output");
                        if (outp == 0) outp = JsonHelper.Long(u, "completion_tokens");
                        long cr = JsonHelper.Long(u, "cached");
                        string m = ShortModel(JsonHelper.Str(d, "model"), "qwen");
                        stats.Add(dk, sid, m, Math.Max(0, inp - cr), outp, cr, 0, 0);
                    }
                }
            }
            catch { }
            return foundAny;
        }
    }
}
