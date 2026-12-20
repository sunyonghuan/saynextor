using System.Text.Json.Nodes;

namespace Netor.Seenextor.Core;

public static class ProviderSchema
{
    public static (JsonObject Fields, HashSet<string> Required) Read(JsonObject schema)
    {
        if (schema["type"]?.GetValue<string>() != "object" || schema["properties"] is not JsonObject fields ||
            fields.Count > 64) throw new InvalidDataException();
        foreach (var (_, node) in fields)
            if (node is not JsonObject spec || spec["type"]?.GetValue<string>() != "string")
                throw new InvalidDataException();

        var required = new HashSet<string>(StringComparer.Ordinal);
        if (schema.TryGetPropertyValue("required", out var declaration))
        {
            if (declaration is not JsonArray names) throw new InvalidDataException();
            foreach (var item in names)
                if (item is not JsonValue value || !value.TryGetValue<string>(out var name) || name is null ||
                    !fields.ContainsKey(name) || !required.Add(name)) throw new InvalidDataException();
        }
        return (fields, required);
    }
}
