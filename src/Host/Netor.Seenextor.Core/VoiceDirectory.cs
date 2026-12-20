namespace Netor.Seenextor.Core;

public sealed record VoiceEntry(string Id, string Name, bool HasSample);

// A page is committed only after all items and the next cursor pass validation.
public sealed class VoiceDirectory
{
    private bool initialized;
    private Dictionary<string, VoiceEntry> entries = new(StringComparer.Ordinal);
    private readonly HashSet<string> seen = new(StringComparer.Ordinal);
    public string? Cursor { get; private set; }
    public int Count => entries.Count;
    public bool HasSample(string id) => entries.TryGetValue(id, out var item) && item.HasSample;

    public void Append(string? requested, IEnumerable<VoiceEntry> page, string? next)
    {
        if (requested != Cursor || (requested == null && initialized))
            throw new InvalidOperationException("Expired voice page");
        if (next != null && (string.IsNullOrWhiteSpace(next) || next.Length > 4096 || seen.Contains(next) || seen.Count >= 100))
            throw new InvalidDataException("Invalid voice cursor");
        var merged = new Dictionary<string, VoiceEntry>(entries, StringComparer.Ordinal);
        foreach (var entry in page)
        {
            if (string.IsNullOrWhiteSpace(entry.Id) || string.IsNullOrWhiteSpace(entry.Name))
                throw new InvalidDataException("Invalid voice");
            merged[entry.Id] = entry;
            if (merged.Count > 10000) throw new InvalidDataException("Voice limit exceeded");
        }
        entries = merged;
        initialized = true;
        if (next != null) seen.Add(next);
        Cursor = next;
    }

    public IEnumerable<VoiceEntry> Search(string? text)
    {
        var term = text?.Trim() ?? string.Empty;
        return entries.Values.Where(item => item.Name.Contains(term, StringComparison.OrdinalIgnoreCase)
            || item.Id.Contains(term, StringComparison.OrdinalIgnoreCase));
    }
}
