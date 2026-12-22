using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Netor.Saynextor.Core;

// One row per finished session. Appended as JSON Lines under <app>/data/usage/,
// one file per month. Never throws into the voice path; all I/O is isolated.
public sealed record UsageRow(
    string SessionId, string? ProviderId, DateTimeOffset StartedAt, DateTimeOffset EndedAt,
    double ConnectedSeconds, int ToolCalls, string EndState, string? Note,
    int BilledMinutes = 0)
{
    /// <summary>计费分钟：每次会话单独向上取整，不足一分钟按一分钟。
    /// 未连接（0 秒）计 0。旧行无此字段时按同公式回算，无需迁移。</summary>
    public int Billing => BilledMinutes > 0 ? BilledMinutes : Bill(ConnectedSeconds);

    /// <summary>连接成功即计时；0 秒不计费，其余不足一分钟进位。</summary>
    public static int Bill(double seconds) =>
        seconds <= 0 ? 0 : (int)Math.Ceiling(seconds / 60.0);
}

public sealed record ProviderUsage(string ProviderId, int Sessions, double Minutes, int ToolCalls);

/// <summary>One replay step. Bucket is "HH" (today) or "MM-dd" (history); cumulative so far.</summary>
public sealed record UsageSample(string Bucket, int Index, int Sessions, double Minutes, int ToolCalls);

/// <summary>Raw per-bucket totals for the chart (not cumulative).</summary>
public sealed record UsageBucket(string Bucket, int Sessions, double Minutes, int ToolCalls, int Pending);

public sealed class UsageSummary(int sessions, double minutes, int toolCalls,
    IReadOnlyDictionary<string, int> perDay, IReadOnlyDictionary<int, double> perHour,
    IReadOnlyList<ProviderUsage> byProvider, IReadOnlyList<UsageSample> samples,
    IReadOnlyList<UsageBucket> buckets)
{
    public int Sessions { get; } = sessions;
    public double Minutes { get; } = minutes;
    public int ToolCalls { get; } = toolCalls;
    public IReadOnlyDictionary<string, int> PerDay { get; } = perDay;
    /// <summary>Local hour (0..23) → minutes. Only populated for same-day windows.</summary>
    public IReadOnlyDictionary<int, double> PerHour { get; } = perHour;
    /// <summary>Per-provider breakdown, most minutes first. ProviderId may be null for legacy rows.</summary>
    public IReadOnlyList<ProviderUsage> ByProvider { get; } = byProvider;
    /// <summary>Cumulative readouts per bucket, for replay. Empty when nothing is in the window.</summary>
    public IReadOnlyList<UsageSample> Samples { get; } = samples;
    /// <summary>Per-bucket totals in window order, for the chart.</summary>
    public IReadOnlyList<UsageBucket> Buckets { get; } = buckets;

    public static UsageSummary Empty { get; } = new(0, 0, 0,
        new Dictionary<string, int>(), new Dictionary<int, double>(), [], [], []);
}

public sealed class UsageRecorder(string root) : IDisposable
{
    private readonly object gate = new();
    private readonly string dir = Path.Combine(root, "data", "usage");
    private string? session;
    private string? provider;
    private DateTimeOffset startedAt;
    private long connectedAt;           // TickCount64 when connection first became "connected"
    private long connectedMs;           // accumulated ms while connected
    private string lastState = "idle", lastConnection = "disconnected";
    private int toolCalls;
    private string? note;
    private bool disposed;

    // Called by MainWindow for every VoiceView. Must not block or throw.
    public void Observe(VoiceView view)
    {
        lock (gate)
        {
            if (disposed) return;
            long now = Environment.TickCount64;
            if (view.State != lastState)
            {
                if (lastState != "idle" && view.State == "idle")
                {
                    CloseConnected(now);
                    if (connectedMs > 0 || toolCalls > 0 || startedAt != default)
                        Write(now, "idle", view.Note);
                    Reset();
                }
                else if (lastState == "idle" && view.State == "starting")
                {
                    Reset();
                    session = Guid.NewGuid().ToString("N");
                    startedAt = DateTimeOffset.UtcNow;
                }
                else if (view.State == "recovering")
                {
                    CloseConnected(now);
                    Write(now, "recovering", view.Note);
                    Reset();
                }
                lastState = view.State;
            }
            if (view.Connection != lastConnection)
            {
                if (view.Connection == "connected" && connectedAt == 0) connectedAt = now;
                else if (view.Connection != "connected") CloseConnected(now);
                lastConnection = view.Connection;
            }
            if (!string.IsNullOrEmpty(view.Note)) note = view.Note;
            toolCalls = view.ToolCalls;
        }
    }

    public void Provider(string? id)
    {
        lock (gate) provider = id;
    }

    private void CloseConnected(long now)
    {
        if (connectedAt != 0) { connectedMs += Math.Max(0, now - connectedAt); connectedAt = 0; }
    }

    private void Reset()
    {
        session = null; startedAt = default; connectedAt = 0; connectedMs = 0; toolCalls = 0; note = null;
    }

    private void Write(long now, string endState, string? viewNote)
    {
        try
        {
            Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, startedAt.ToLocalTime().ToString("yyyy-MM") + ".jsonl");
            double seconds = connectedMs / 1000.0;
            var row = new UsageRow(session ?? "", provider, startedAt, DateTimeOffset.UtcNow,
                seconds, toolCalls, endState, note ?? viewNote, UsageRow.Bill(seconds));
            var line = JsonSerializer.Serialize(row, UsageJsonContext.Default.UsageRow) + "\n";
            File.AppendAllText(file, line, new UTF8Encoding(false));
        }
        catch { /* usage must never break the session */ }
    }

    public UsageSummary Query(DateTimeOffset from, DateTimeOffset to, string? provider = null)
    {
        // 计费口径：每会话向上取整后再累加，不是总秒数除 60。
        int sessions = 0, tools = 0, minutes = 0;
        var perDay = new Dictionary<string, int>();
        var perHour = new Dictionary<int, double>();
        var byProvider = new Dictionary<string, (int Sessions, int Minutes, int Tools)>();
        var buckets = new SortedDictionary<string, (int Sessions, int Minutes, int Tools)>(StringComparer.Ordinal);
        bool singleDay = from.ToLocalTime().Date == to.ToLocalTime().AddTicks(-1).Date;
        try
        {
            if (!Directory.Exists(dir)) return new(sessions, minutes, tools, perDay, perHour, [], [], []);
            // Files are named YYYY-MM; skip whole months outside the window before opening them.
            foreach (var file in Directory.EnumerateFiles(dir, "*.jsonl").Order())
            {
                if (!MonthCouldIntersect(Path.GetFileNameWithoutExtension(file), from, to)) continue;
                foreach (var raw in File.ReadLines(file))
                {
                    if (raw.Length == 0) continue;
                    UsageRow? row;
                    try { row = JsonNode.Parse(raw).Deserialize(UsageJsonContext.Default.UsageRow); }
                    catch { continue; }   // a torn last line is skipped, not fatal
                    if (row == null) continue;
                    if (row.StartedAt < from || row.StartedAt >= to) continue;
                    string pid = row.ProviderId ?? "";
                    if (provider != null && pid != provider) continue;
                    int billed = row.Billing;
                    sessions++; minutes += billed; tools += row.ToolCalls;
                    DateTimeOffset local = row.StartedAt.ToLocalTime();
                    string day = local.ToString("MM-dd");
                    perDay[day] = perDay.GetValueOrDefault(day) + 1;
                    if (singleDay) perHour[local.Hour] = perHour.GetValueOrDefault(local.Hour) + billed;
                    string key = singleDay ? local.Hour.ToString("00") : local.ToString("yyyy-MM-dd");
                    var b = buckets.GetValueOrDefault(key);
                    buckets[key] = (b.Sessions + 1, b.Minutes + billed, b.Tools + row.ToolCalls);
                    var agg = byProvider.GetValueOrDefault(pid);
                    byProvider[pid] = (agg.Sessions + 1, agg.Minutes + billed, agg.Tools + row.ToolCalls);
                }
            }
        }
        catch { }
        // Unfiltered queries expose the per-provider breakdown so the UI can list them.
        var list = provider == null
            ? byProvider.OrderByDescending(p => p.Value.Minutes)
                .Select(p => new ProviderUsage(p.Key, p.Value.Sessions, p.Value.Minutes, p.Value.Tools)).ToList()
            : [];
        // Replay walks these in order; each entry carries the running total up to and including it.
        var samples = new List<UsageSample>(buckets.Count);
        var chart = new List<UsageBucket>(buckets.Count);
        int cs = 0, cmin = 0, ct = 0;
        foreach (var (key, v) in buckets)
        {
            cs += v.Sessions; cmin += v.Minutes; ct += v.Tools;
            string label = singleDay ? key : key[5..];
            samples.Add(new(label, samples.Count, cs, cmin, ct));
            chart.Add(new(label, v.Sessions, v.Minutes, v.Tools, 0));
        }
        return new(sessions, minutes, tools, perDay, perHour, list, samples, chart);
    }

    private static bool MonthCouldIntersect(string ym, DateTimeOffset from, DateTimeOffset to)
    {
        if (ym.Length != 7 || ym[4] != '-' || !int.TryParse(ym.AsSpan(0, 4), out int y) || !int.TryParse(ym.AsSpan(5), out int m))
            return true;   // unknown naming: be safe and read it
        if (m is < 1 or > 12) return true;
        var start = new DateTimeOffset(y, m, 1, 0, 0, 0, TimeSpan.Zero);
        var end = m == 12 ? new DateTimeOffset(y + 1, 1, 1, 0, 0, 0, TimeSpan.Zero) : new DateTimeOffset(y, m + 1, 1, 0, 0, 0, TimeSpan.Zero);
        return start - TimeSpan.FromDays(1) < to && end + TimeSpan.FromDays(1) > from;
    }

    /// <summary>Distinct provider ids seen in the window, for the picker.</summary>
    public IReadOnlyList<string> Providers()
    {
        var seen = new HashSet<string>();
        try
        {
            if (Directory.Exists(dir))
                foreach (var file in Directory.EnumerateFiles(dir, "*.jsonl").Order())
                    foreach (var raw in File.ReadLines(file))
                    {
                        if (raw.Length == 0) continue;
                        try
                        {
                            var row = JsonNode.Parse(raw).Deserialize(UsageJsonContext.Default.UsageRow);
                            if (!string.IsNullOrEmpty(row?.ProviderId)) seen.Add(row.ProviderId);
                        }
                        catch { }
                    }
        }
        catch { }
        return seen.Order(StringComparer.Ordinal).ToList();
    }

    public void Dispose()
    {
        lock (gate) disposed = true;
    }
}

[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Serialization | JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(UsageRow))]
internal partial class UsageJsonContext : JsonSerializerContext { }
