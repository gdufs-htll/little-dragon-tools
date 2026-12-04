using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;

internal sealed class UsageDay
{
    internal DateTime Date;
    internal long Tokens;
    internal int Responses;
    internal double? AllowanceIncrease;
    internal readonly long[] HourlyTokens = new long[24];
    internal readonly Dictionary<string, UsageChat> Chats = new Dictionary<string, UsageChat>(StringComparer.OrdinalIgnoreCase);
}

internal sealed class UsageChat
{
    internal string Title;
    internal long Tokens;
}

internal sealed class AllowanceWindow
{
    internal int Minutes;
    internal long ResetAt;
    internal double Used;

    internal DateTimeOffset? ResetTime
    {
        get
        {
            if (ResetAt <= 0 || ResetAt > 253402300799)
                return null;
            return new DateTimeOffset(1970, 1, 1, 0, 0, 0, TimeSpan.Zero).AddSeconds(ResetAt).ToLocalTime();
        }
    }

    internal static string Label(int minutes)
    {
        if (minutes >= 1440 && minutes % 1440 == 0)
            return string.Format("{0} 天额度", minutes / 1440);
        if (minutes >= 60 && minutes % 60 == 0)
            return string.Format("{0} 小时额度", minutes / 60);
        return string.Format("{0} 分钟额度", minutes);
    }
}

internal sealed class UsageLedger
{
    internal readonly List<UsageDay> Days = new List<UsageDay>();
    internal readonly List<AllowanceWindow> Windows = new List<AllowanceWindow>();
    internal DateTimeOffset SnapshotTime;
    internal bool Partial;
}

internal sealed class CodexUsage
{
    private readonly string home;
    private readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = 2 * 1024 * 1024 };

    private sealed class TokenReading
    {
        internal string Key;
        internal string Thread;
        internal DateTimeOffset At;
        internal long Tokens;
    }

    private sealed class AllowanceReading
    {
        internal string Account;
        internal string Plan;
        internal DateTimeOffset At;
        internal readonly List<AllowanceWindow> Windows = new List<AllowanceWindow>();
    }

    internal CodexUsage()
    {
        home = Environment.GetEnvironmentVariable("CODEX_HOME");
        if (string.IsNullOrWhiteSpace(home))
            home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
    }

    internal UsageLedger Read()
    {
        return Read(DateTimeOffset.Now);
    }

    internal UsageLedger Read(DateTimeOffset now)
    {
        var ledger = new UsageLedger();
        DateTime today = now.ToLocalTime().Date;
        DateTime start = today.AddDays(-6);
        var days = new Dictionary<DateTime, UsageDay>();
        for (DateTime date = today; date >= start; date = date.AddDays(-1))
        {
            var day = new UsageDay { Date = date };
            days.Add(date, day);
            ledger.Days.Add(day);
        }

        var usage = new List<TokenReading>();
        var limits = new List<AllowanceReading>();
        var parents = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var titles = ReadThreadTitles(home);
        DateTime cutoff = start.AddDays(-1);
        foreach (string directory in new[] { "sessions", "archived_sessions" })
        {
            var folder = new DirectoryInfo(Path.Combine(home, directory));
            if (!folder.Exists)
                continue;
            try
            {
                foreach (FileInfo file in folder.EnumerateFiles("rollout-*.jsonl", SearchOption.AllDirectories))
                {
                    if (file.LastWriteTime.Date < cutoff)
                        continue;
                    try { ReadLog(file.FullName, cutoff, usage, limits, parents); }
                    catch (IOException) { ledger.Partial = true; }
                    catch (UnauthorizedAccessException) { ledger.Partial = true; }
                }
            }
            catch (IOException) { ledger.Partial = true; }
            catch (UnauthorizedAccessException) { ledger.Partial = true; }
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var roots = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (TokenReading reading in usage.OrderBy(item => item.At))
        {
            DateTime local = reading.At.LocalDateTime;
            UsageDay day;
            if (!days.TryGetValue(local.Date, out day) || !seen.Add(reading.Key))
                continue;

            day.Tokens += reading.Tokens;
            day.Responses++;
            day.HourlyTokens[local.Hour] += reading.Tokens;
            string root;
            if (!roots.TryGetValue(reading.Thread, out root))
            {
                root = RootChat(reading.Thread, parents);
                roots.Add(reading.Thread, root);
            }
            UsageChat chat;
            if (!day.Chats.TryGetValue(root, out chat))
            {
                string title;
                if (!titles.TryGetValue(root, out title))
                {
                    Guid id;
                    title = Guid.TryParse(root, out id) ? "未命名聊天 · " + id.ToString("N").Substring(0, 8) : "未命名聊天";
                }
                chat = new UsageChat { Title = title };
                day.Chats.Add(root, chat);
            }
            chat.Tokens += reading.Tokens;
        }

        AllowanceReading latest = limits.OrderByDescending(item => item.At).FirstOrDefault();
        if (latest != null)
        {
            ledger.Windows.AddRange(latest.Windows.OrderByDescending(item => item.Minutes));
            ledger.SnapshotTime = latest.At;
            AddDailyAllowance(days, limits, latest, ledger.Windows[0].Minutes);
        }
        return ledger;
    }

    internal static Dictionary<string, string> ReadThreadTitles(string home)
    {
        var titles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var json = new JavaScriptSerializer { MaxJsonLength = 2 * 1024 * 1024 };
        try
        {
            using (var reader = new StreamReader(new FileStream(Path.Combine(home, "session_index.jsonl"),
                FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    var row = Parse(line, json);
                    string id = Text(row, "id");
                    string title = Text(row, "thread_name").Trim();
                    if (id.Length > 0 && title.Length > 0)
                        titles[id] = title;
                }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return titles;
    }

    private static string RootChat(string thread, Dictionary<string, string> parents)
    {
        if (!parents.ContainsKey(thread))
            return thread;

        string current = thread;
        string parent;
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (visited.Add(current))
        {
            if (!parents.TryGetValue(current, out parent))
                return current;
            current = parent;
        }
        return thread;
    }

    private static void AddDailyAllowance(Dictionary<DateTime, UsageDay> days,
        List<AllowanceReading> readings, AllowanceReading latest, int minutes)
    {
        AllowanceWindow previous = null;
        DateTime previousDay = DateTime.MinValue;
        DateTimeOffset previousAt = default(DateTimeOffset);
        double highWater = 0;
        foreach (AllowanceReading reading in readings.Where(item => item.Account == latest.Account && item.Plan == latest.Plan)
            .OrderBy(item => item.At))
        {
            var window = reading.Windows.FirstOrDefault(item => item.Minutes == minutes);
            if (window == null || window.ResetAt == 0)
            {
                previous = null;
                continue;
            }

            DateTime date = reading.At.ToLocalTime().Date;
            UsageDay day;
            if (previous != null && date == previousDay && previous.ResetAt == window.ResetAt)
            {
                if (reading.At > previousAt && days.TryGetValue(date, out day))
                    day.AllowanceIncrease = (day.AllowanceIncrease ?? 0) + Math.Max(0, window.Used - highWater);
                highWater = Math.Max(highWater, window.Used);
            }
            else
                highWater = window.Used;
            previous = window;
            previousDay = date;
            previousAt = reading.At;
        }
    }

    private void ReadLog(string path, DateTime cutoff, List<TokenReading> usage, List<AllowanceReading> limits,
        Dictionary<string, string> parents)
    {
        using (var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)))
        {
            var meta = Object(Value(Parse(reader.ReadLine()), "payload"));
            string account = Text(meta, "creator_account_id");
            string session = Text(meta, "id");
            if (session.Length == 0)
                session = Path.GetFileName(path);
            string parent = Text(meta, "parent_thread_id");
            if (parent.Length == 0)
            {
                var source = Object(Value(meta, "source"));
                var child = Object(Value(Object(Value(source, "subagent")), "thread_spawn"));
                parent = Text(child, "parent_thread_id");
            }
            if (parent.Length > 0)
                parents[session] = parent;
            var legacy = new List<TokenReading>();
            DateTimeOffset firstModern = DateTimeOffset.MaxValue;
            long? previousTotal = null;
            string line;
            while ((line = reader.ReadLine()) != null)
            {
                if (line.IndexOf("\"token_usage_record\"", StringComparison.Ordinal) < 0 &&
                    line.IndexOf("\"token_count\"", StringComparison.Ordinal) < 0)
                    continue;
                var record = Parse(line);
                var p = Object(Value(record, "payload"));
                DateTimeOffset at;
                if (p == null || !DateTimeOffset.TryParse(Text(record, "timestamp"), CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal, out at))
                    continue;

                if (Text(record, "type") == "token_usage_record")
                {
                    long tokens;
                    if (!Integer(Value(Object(Value(p, "usage")), "total_tokens"), out tokens))
                        continue;
                    if (at < firstModern)
                        firstModern = at;
                    if (at.ToLocalTime().Date < cutoff || tokens <= 0)
                        continue;
                    string id = Text(p, "response_id");
                    string thread = Text(p, "thread_id");
                    usage.Add(new TokenReading
                    {
                        Key = id.Length != 0 ? "response|" + account + "|" + id : LocalKey(session, at),
                        Thread = thread.Length != 0 ? thread : session,
                        At = at, Tokens = tokens
                    });
                }
                else if (Text(record, "type") == "event_msg" && Text(p, "type") == "token_count")
                {
                    var info = Object(Value(p, "info"));
                    long total;
                    long last;
                    bool hasTotal = Integer(Value(Object(Value(info, "total_token_usage")), "total_tokens"), out total);
                    bool increased = !hasTotal || !previousTotal.HasValue || total != previousTotal.Value;
                    if (!Integer(Value(Object(Value(info, "last_token_usage")), "total_tokens"), out last))
                        last = hasTotal && previousTotal.HasValue ? total - previousTotal.Value : 0;
                    if (at.ToLocalTime().Date >= cutoff && increased && last > 0 && at < firstModern)
                        legacy.Add(new TokenReading { Key = LocalKey(session, at), Thread = session, At = at, Tokens = last });
                    if (hasTotal)
                        previousTotal = total;
                    if (at.ToLocalTime().Date >= cutoff)
                        ReadAllowance(Object(Value(p, "rate_limits")), account, at, limits);
                }
            }
            usage.AddRange(legacy.Where(item => item.At < firstModern));
        }
    }

    private static void ReadAllowance(Dictionary<string, object> data, string account, DateTimeOffset at,
        List<AllowanceReading> limits)
    {
        if (data == null)
            return;
        string id = Text(data, "limit_id");
        if (id.Length > 0 && !string.Equals(id, "codex", StringComparison.OrdinalIgnoreCase))
            return;

        var reading = new AllowanceReading { At = at, Account = account, Plan = Text(data, "plan_type") };
        foreach (string slot in new[] { "primary", "secondary" })
        {
            var window = Object(Value(data, slot));
            long minutes;
            long reset;
            double used;
            if (Integer(Value(window, "window_minutes"), out minutes) && minutes > 0 && minutes <= 600000 &&
                double.TryParse(Convert.ToString(Value(window, "used_percent"), CultureInfo.InvariantCulture),
                    NumberStyles.Float, CultureInfo.InvariantCulture, out used) && used >= 0 && used < 10000)
            {
                Integer(Value(window, "resets_at"), out reset);
                reading.Windows.Add(new AllowanceWindow { Minutes = (int)minutes, ResetAt = reset, Used = used });
            }
        }
        if (reading.Windows.Count > 0)
            limits.Add(reading);
    }

    private Dictionary<string, object> Parse(string line)
    {
        return Parse(line, json);
    }

    private static Dictionary<string, object> Parse(string line, JavaScriptSerializer json)
    {
        if (string.IsNullOrEmpty(line) || line.Length > json.MaxJsonLength)
            return null;
        try { return Object(json.DeserializeObject(line)); }
        catch (ArgumentException) { return null; }
        catch (InvalidOperationException) { return null; }
    }

    private static string LocalKey(string session, DateTimeOffset at)
    {
        return "local|" + session + "|" + at.UtcDateTime.Ticks;
    }

    private static Dictionary<string, object> Object(object value) { return value as Dictionary<string, object>; }

    private static object Value(Dictionary<string, object> data, string key)
    {
        object value;
        return data != null && data.TryGetValue(key, out value) ? value : null;
    }

    private static string Text(Dictionary<string, object> data, string key) { return Value(data, key) as string ?? string.Empty; }

    private static bool Integer(object value, out long number)
    {
        return long.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture),
            NumberStyles.Integer, CultureInfo.InvariantCulture, out number);
    }
}
