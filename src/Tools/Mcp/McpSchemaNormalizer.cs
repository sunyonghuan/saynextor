using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Netor.Saynextor.Tools.Mcp;

/// <summary>
/// Rewrites an MCP input schema into the subset the Host accepts. Real MCP servers emit
/// JSON Schema keywords the Host deliberately rejects ($schema, $defs, union types,
/// format, minimum and friends). Dropping only those keywords keeps every argument the
/// tool actually accepts, so the model can still call the tool correctly.
/// </summary>
public static class McpSchemaNormalizer
{
    private static readonly HashSet<string> Allowed = new(StringComparer.Ordinal)
    {
        "type", "default", "title", "description", "enum", "items", "properties", "required", "additionalProperties"
    };

    /// <summary>
    /// Returns a normalized deep clone, or null when no object schema can be derived and the
    /// tool should therefore be omitted rather than advertised with a wrong contract.
    /// </summary>
    public static JsonObject? Normalize(JsonNode? schema)
    {
        if (schema is not JsonObject source) return null;
        var normalized = NormalizeObject(source);
        return normalized?["type"]?.GetValue<string>() == "object" ? normalized : null;
    }

    private static JsonObject? NormalizeObject(JsonObject source)
    {
        var result = new JsonObject();
        string? type = ResolveType(source);
        if (type is null) return null;

        result["type"] = type;
        foreach (var (key, value) in source)
        {
            if (!Allowed.Contains(key) || result.ContainsKey(key)) continue;
            switch (key)
            {
                case "title" or "description":
                    if (value is JsonValue scalar && scalar.TryGetValue<string>(out var text)) result[key] = text;
                    break;
                case "default":
                    if (value is not null) result[key] = value.DeepClone();
                    break;
                case "enum" when value is JsonArray options && options.Count > 0:
                    result[key] = options.DeepClone();
                    break;
                case "additionalProperties" when value is JsonValue flag &&
                    (flag.TryGetValue<bool>(out var allowed) && (!allowed || type == "object")):
                    result[key] = allowed;
                    break;
                case "required" when type == "object" && value is JsonArray keys:
                    var names = keys.Where(k => k?.GetValueKind() == JsonValueKind.String)
                        .Select(k => k!.GetValue<string>()).Distinct(StringComparer.Ordinal).ToArray();
                    if (names.Length > 0)
                        result[key] = new JsonArray(names.Select(n => (JsonNode)JsonValue.Create(n)).ToArray());
                    break;
                case "properties" when type == "object" && value is JsonObject properties:
                    var cleaned = new JsonObject();
                    foreach (var (name, property) in properties)
                    {
                        if (property is JsonObject propertyObject && NormalizeObject(propertyObject) is { } child) cleaned[name] = child;
                    }
                    if (cleaned.Count > 0) result[key] = cleaned;
                    break;
                case "items" when type == "array":
                    if (value is JsonObject itemObject && NormalizeObject(itemObject) is { } element) result[key] = element;
                    break;
            }
        }
        return result;
    }

    /// <summary>Collapses a union such as ["string","null"] to its first non-null member.</summary>
    private static string? ResolveType(JsonObject source)
    {
        switch (source["type"])
        {
            case JsonValue scalar when scalar.TryGetValue<string>(out var single):
                return single == "null" ? null : single;
            case JsonArray union:
                foreach (var option in union)
                {
                    if (option is JsonValue member && member.TryGetValue<string>(out var name) && name != "null")
                        return name;
                }
                return null;
            default:
                return null;
        }
    }
}
