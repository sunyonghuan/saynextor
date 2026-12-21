namespace Netor.Saynextor.Core;

public sealed record ModelPrice(string Channel, string Amount, string Currency, string Unit);

public sealed record ModelEntry(string Id, string Name, bool? ToolCalling, bool Recommended,
    string? Notes, IReadOnlyList<string> RequiresConfig, IReadOnlyList<ModelPrice> Pricing);

// Provider model catalog snapshot (Provider模型目录契约). A page is committed only
// after every item, the source grade and the cursor pass validation.
public sealed class ModelDirectory
{
    private static readonly HashSet<string> Channels = new(StringComparer.Ordinal)
        { "input_text", "output_text", "input_audio", "output_audio" };
    private static readonly HashSet<string> Units = new(StringComparer.Ordinal)
        { "1m_tokens", "minute", "second" };

    private bool initialized;
    private Dictionary<string, ModelEntry> entries = new(StringComparer.Ordinal);
    private readonly HashSet<string> seen = new(StringComparer.Ordinal);
    public string? Cursor { get; private set; }
    public string Source { get; private set; } = "static";
    public DateTimeOffset UpdatedAt { get; private set; }
    public int Count => entries.Count;
    public bool Stale => Source == "static" && DateTimeOffset.UtcNow - UpdatedAt > TimeSpan.FromDays(30);

    public void Append(string? requested, IEnumerable<ModelEntry> page, string? next, string source, DateTimeOffset updated)
    {
        if (requested != Cursor || (requested == null && initialized))
            throw new InvalidOperationException("Expired model page");
        if (source is not ("remote" or "static")) throw new InvalidDataException("Invalid model source");
        if (next != null && (string.IsNullOrWhiteSpace(next) || next.Length > 4096 || seen.Contains(next) || seen.Count >= 100))
            throw new InvalidDataException("Invalid model cursor");
        var merged = new Dictionary<string, ModelEntry>(entries, StringComparer.Ordinal);
        int count = 0;
        foreach (var entry in page)
        {
            if (++count > 150) throw new InvalidDataException("Model page limit exceeded");
            if (string.IsNullOrWhiteSpace(entry.Id) || entry.Id.Length > 256 ||
                entry.Id.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)) ||
                string.IsNullOrWhiteSpace(entry.Name) || entry.Name.Length > 256 ||
                entry.Name.Any(char.IsControl))
                throw new InvalidDataException("Invalid model");
            var combos = new HashSet<string>(StringComparer.Ordinal);
            foreach (var price in entry.Pricing)
            {
                if (!Channels.Contains(price.Channel) || !Units.Contains(price.Unit) ||
                    price.Currency.Length != 3 || price.Currency.Any(c => c is < 'A' or > 'Z') ||
                    !System.Text.RegularExpressions.Regex.IsMatch(price.Amount, "^[0-9]+(?:\\.[0-9]+)?$") ||
                    !combos.Add(price.Channel + "|" + price.Unit))
                    throw new InvalidDataException("Invalid model pricing");
            }
            merged[entry.Id] = entry;
            if (merged.Count > 10000) throw new InvalidDataException("Model limit exceeded");
        }
        entries = merged;
        initialized = true;
        if (next != null) seen.Add(next);
        Cursor = next;
        Source = source;
        UpdatedAt = updated;
    }

    public IEnumerable<ModelEntry> Search(string? text)
    {
        var term = text?.Trim() ?? string.Empty;
        return entries.Values.Where(item => item.Name.Contains(term, StringComparison.OrdinalIgnoreCase)
            || item.Id.Contains(term, StringComparison.OrdinalIgnoreCase));
    }

    // Display line: pure name plus structured annotations rendered by the host.
    public static string Label(ModelEntry item)
    {
        var parts = new List<string>();
        if (item.ToolCalling == true) parts.Add("工具");
        if (item.Recommended) parts.Add("推荐");
        if (item.Notes is { Length: > 0 }) parts.Add(item.Notes);
        string price = string.Join(" ", item.Pricing
            .Where(p => p.Channel is "input_audio" or "output_audio")
            .Select(p => (p.Channel == "input_audio" ? "音入" : "音出") + "￥" + p.Amount +
                (p.Unit == "1m_tokens" ? "/M" : p.Unit == "minute" ? "/min" : "/s")));
        if (price.Length > 0) parts.Add(price);
        return item.Name + (parts.Count > 0 ? "（" + string.Join("，", parts) + "）" : "");
    }
}