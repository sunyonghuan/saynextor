using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Netor.Saynextor.PluginRuntime;

internal static class JsonLines
{
    private const int Limit = 1 << 20;
    private static readonly UTF8Encoding Utf8 = new(false, true);

    internal static async Task Read(Stream stream, Func<JsonObject, bool> route, CancellationToken token)
    {
        byte[] chunk = new byte[8192], frame = new byte[Limit + 1];
        int length = 0, count;
        while ((count = await stream.ReadAsync(chunk, token)) > 0)
        {
            for (int i = 0; i < count; i++)
            {
                if (chunk[i] != 10)
                {
                    if (length >= Limit && (length > Limit || chunk[i] != 13)) throw new InvalidDataException();
                    frame[length++] = chunk[i];
                    continue;
                }
                if (length > 0 && frame[length - 1] == 13) length--;
                var text = Utf8.GetString(frame, 0, length);
                using var doc = JsonDocument.Parse(text, new JsonDocumentOptions { AllowDuplicateProperties = false });
                if (!route(JsonNode.Parse(text)!.AsObject())) return;
                length = 0;
            }
        }
        if (length != 0) throw new InvalidDataException();
    }
}
