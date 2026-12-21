namespace Netor.Saynextor.Providers.Aliyun;

// Provider模型目录契约：static 目录。上游无模型列表 API，目录为官方计费页镜像
// （docs/0.0.1/AliyunVoice/model-pricing，2026-12-22 抓取并逐一实测连通与工具接受）。
// 维护义务：至少每 30 天对照官方文档核对一次并修订 Protocol.Models 与本日期。
internal sealed partial class Program
{
    private const string MirrorDate = "2026-12-22T00:00:00.0000000+00:00";

    private static void ListModels(Request request, JsonObject config)
    {
        try
        {
            if (request.Deadline.IsCancellationRequested) throw request.Expired;
            if (request.Payload.ContainsKey("cursor")) throw new Fault("invalid_argument", "cursor");
            string? filter = request.Payload.ContainsKey("filter") ? request.Payload.Need("filter") : null;
            if (filter is { Length: > 256 }) throw new Fault("invalid_argument", "filter");
            var items = new JsonArray();
            foreach (var m in Models)
            {
                if (filter != null && !m.Id.Contains(filter, StringComparison.OrdinalIgnoreCase)) continue;
                var item = new JsonObject
                {
                    ["id"] = m.Id, ["name"] = m.Id,
                    ["toolCalling"] = true,
                    ["pricing"] = new JsonArray(
                        Price("input_text", m.Tin), Price("input_audio", m.Ain),
                        Price("output_text", m.Tout), Price("output_audio", m.Aout))
                };
                if (m.Note.Contains("推荐")) item["recommended"] = true;
                if (m.Note.Contains("需业务空间"))
                {
                    item["notes"] = "需业务空间";
                    item["requiresConfig"] = new JsonArray(JsonValue.Create("workspaceId"));
                }
                items.Add((JsonNode)item);
            }
            request.Reply(new()
            {
                ["items"] = items, ["nextCursor"] = null, ["source"] = "static",
                ["updatedAt"] = MirrorDate
            });
        }
        catch (Fault error) { request.Reply(error: error); }
    }

    private static JsonNode Price(string channel, double amount) => new JsonObject
    {
        ["channel"] = channel,
        ["amount"] = amount.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture),
        ["currency"] = "CNY", ["unit"] = "1m_tokens"
    };
}