using System.Text.Json;
using System.Text.Json.Nodes;

namespace Netor.Seenextor.Core;

// Deliberately reject unsupported constraints rather than silently ignoring them.
internal static class ToolSchema
{
    public static bool Valid(JsonObject schema, bool root = true)
    {
        if (schema["type"] is not JsonValue t || !t.TryGetValue<string>(out var type) ||
            type is not ("object" or "array" or "string" or "integer" or "number" or "boolean" or "null") ||
            (root && type != "object")) return false;
        foreach (var (key, value) in schema)
        {
            bool valid = key switch
            {
                "type" or "default" => true,
                "title" or "description" => value?.GetValueKind() == JsonValueKind.String,
                "enum" => value is JsonArray { Count: > 0 },
                "items" => type == "array" && value is JsonObject elem && Valid(elem, false),
                "properties" => type == "object" && value is JsonObject props && props.All(p => p.Value is JsonObject sub && Valid(sub, false)),
                "required" => type == "object" && value is JsonArray keys && keys.All(k => k?.GetValueKind() == JsonValueKind.String)
                    && keys.Select(k => k!.GetValue<string>()).Distinct().Count() == keys.Count,
                "additionalProperties" => type == "object" && value?.GetValueKind() is JsonValueKind.True or JsonValueKind.False,
                _ => false
            };
            if (!valid) return false;
        }
        return true;
    }

    public static bool Accepts(JsonObject schema, JsonNode? arg)
    {
        if (schema["enum"] is JsonArray options && !options.Any(o => JsonNode.DeepEquals(o, arg))) return false;
        switch (schema["type"]!.GetValue<string>())
        {
            case "object":
                if (arg is not JsonObject obj || (schema["required"] is JsonArray keys && keys.Any(k => !obj.ContainsKey(k!.GetValue<string>())))) return false;
                foreach (var (name, value) in obj)
                {
                    if (schema["properties"]?[name] is JsonObject sub)
                    {
                        if (!Accepts(sub, value)) return false;
                    }
                    else if (schema["additionalProperties"]?.GetValue<bool>() == false) return false;
                }
                return true;
            case "array": return arg is JsonArray list && (schema["items"] is not JsonObject item || list.All(x => Accepts(item, x)));
            case "string": return arg?.GetValueKind() == JsonValueKind.String;
            case "number": return arg?.GetValueKind() == JsonValueKind.Number;
            case "integer": return arg is JsonValue number && number.TryGetValue<long>(out _);
            case "boolean": return arg?.GetValueKind() is JsonValueKind.True or JsonValueKind.False;
            case "null": return arg == null;
            default: return false;
        }
    }
}
