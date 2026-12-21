using System.Text.Json.Serialization;

namespace Netor.Saynextor.Tools.Mcp;

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.Unspecified,
    AllowDuplicateProperties = false, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    RespectRequiredConstructorParameters = false, RespectNullableAnnotations = false)]
[JsonSerializable(typeof(McpConfig))]
internal partial class McpConfigJson : JsonSerializerContext { }