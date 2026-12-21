namespace Netor.Saynextor.Providers.Aliyun;

// The realtime service exposes no voices endpoint; the catalog is published as a
// documentation table. It is mirrored here (source=static) from omni-voice-list,
// fetched 2026-12-22, and filtered by the configured model series.
internal sealed partial class Program
{
    // Gender is not a structured upstream field; it is inferred from the official
    // voice descriptions (小姐姐/大叔/男声 etc.) and appended to the display name.
    private sealed record Voice(string Id, string Name, string Locale, string Style, int Series, string Gender);
    // Series flags: 1 = qwen3.8, 2 = qwen3.5, 4 = qwen3 realtime legacy.
    private static readonly Voice[] Catalog =
    [
        new("Tina", "甜甜", "zh-CN", "温暖甜美", 3, "女"),
        new("Cindy", "林欣宜", "zh-TW", "台湾口音", 3, "女"),
        new("Liora Mira", "清欢", "zh-CN", "温柔", 3, "女"),
        new("Raymond", "林川野", "zh-CN", "清亮男声", 3, "男"),
        new("Zane", "泽恩", "zh-CN", "磁性迷人", 1, "男"),
        new("Katerina", "卡捷琳娜", "zh-CN", "御姐", 7, "女"),
        new("Ryan", "甜茶", "zh-CN", "戏感张力", 7, "男"),
        new("Mia", "舒然", "zh-CN", "温柔治愈", 3, "女"),
        new("Cici", "绵绵", "zh-CN", "软糯活泼", 1, "女"),
        new("Theo Calm", "予安", "zh-CN", "疗愈", 3, "未知"),
        new("Serena", "苏瑶", "zh-CN", "温柔", 3, "女"),
        new("Maia", "四月", "zh-CN", "知性温柔", 3, "女"),
        new("Evan", "江晨", "zh-CN", "阳光男声", 3, "男"),
        new("Qiao", "小乔妹", "zh-TW", "甜妹", 3, "女"),
        new("Momo", "茉兔", "zh-CN", "撒娇搞怪", 3, "女"),
        new("Wil", "伟伦", "zh-CN", "港台腔", 3, "男"),
        new("Angel", "安琪", "zh-TW", "台式甜美", 3, "女"),
        new("Li Cassian", "李公公", "zh-CN", "察言观色", 3, "男"),
        new("Joyner", "阿逗", "zh-CN", "搞笑夸张", 3, "男"),
        new("Gold", "金爷", "en-US", "Rapper", 3, "男"),
        new("Jennifer", "詹妮弗", "en-US", "电影质感美语女声", 7, "女"),
        new("Aiden", "艾登", "en-US", "美语大男孩", 3, "男"),
        new("Mione", "敏儿", "en-GB", "知性英音", 3, "女"),
        new("Sunny", "晴儿", "zh-CN", "四川话", 7, "女"),
        new("Dylan", "晓东", "zh-CN", "北京话", 5, "男"),
        new("Eric", "程川", "zh-CN", "四川话", 5, "男"),
        new("Peter", "李彼得", "zh-CN", "天津话", 5, "男"),
        new("Joseph Chen", "阿樸伯", "zh-TW", "闽南话", 1, "男"),
        new("Marcus", "秦川", "zh-CN", "陕西话", 7, "男"),
        new("Li", "老李", "zh-CN", "南京话", 5, "男"),
        new("Rocky", "阿强", "zh-HK", "粤语幽默", 7, "男"),
        new("Kiki", "阿清", "zh-HK", "粤语甜美", 7, "女"),
        new("Sohee", "素熙", "ko-KR", "温柔开朗", 3, "女"),
        new("Eliška", "艾莉卡", "cs-CZ", "中欧匠心", 3, "女"),
        new("Alek", "阿列克", "ru-RU", "冷峻温暖", 3, "男"),
        new("Arda", "阿尔达", "tr-TR", "温润干净", 3, "未知"),
        new("Dolce", "多尔切", "it-IT", "慵懒大叔", 3, "男"),
        new("Lenn", "莱恩", "de-DE", "理性叛逆", 3, "男"),
        new("Ono Anna", "小野杏", "ja-JP", "鬼灵精怪", 3, "女"),
        new("Sonrisa", "索尼莎", "es-419", "热情开朗", 3, "女"),
        new("Bodega", "博德加", "es-ES", "热情大叔", 3, "男"),
        new("Andre", "安德雷", "en-US", "磁性沉稳", 3, "男"),
        new("Radio Gol", "拉迪奥·戈尔", "pt-BR", "足球解说", 3, "男"),
        new("Rizky", "阿力", "id-ID", "个性青年", 3, "男"),
        new("Roya", "萝雅", "fa-IR", "自由运动", 3, "女"),
        new("Hana", "阿幸", "vi-VN", "成熟姐姐", 3, "女"),
        new("Jakub", "雅克", "pl-PL", "文艺磁性", 3, "男"),
        new("Griet", "海娜", "nl-NL", "成熟文艺", 3, "女"),
        new("Marina", "玛丽娜", "es-419", "多元文化", 3, "女"),
        new("Siiri", "西芮", "fi-FI", "内敛舒缓", 3, "女"),
        new("Ingrid", "林恩", "no-NO", "乡村姑娘", 3, "女"),
        new("Sigga", "海娜", "is-IS", "知性女青年", 3, "女"),
        new("Bea", "雅娜", "tl-PH", "甜美", 3, "女"),
        new("Chloe", "思怡", "ms-MY", "白领女生", 3, "女"),
        new("Emilien", "埃米尔安", "fr-FR", "浪漫", 3, "男"),
        new("longanlingxin", "龙安灵心", "zh-CN", "知心温暖", 1, "女"),
        new("Sunnybobi", "知芝", "zh-CN", "大大咧咧", 2, "女"),
        new("Ethan", "晨煦", "zh-CN", "阳光温暖", 6, "男"),
        new("Harvey", "厚", "zh-CN", "低沉温和", 2, "男"),
        new("Cherry", "芊悦", "zh-CN", "阳光亲切", 4, "女"),
        new("Nofish", "不吃鱼", "zh-CN", "设计师", 4, "未知"),
        new("Elias", "墨讲师", "zh-CN", "讲师叙事", 4, "未知"),
        new("Jada", "阿珍", "zh-CN", "上海话", 4, "女"),
        new("Roy", "阿杰", "zh-TW", "闽南语", 4, "男"),
        // Qwen-Audio realtime family (official Qwen-Audio-TTS voice list; gender column).
        new("longanqian_v3.1", "龙安芊", "zh-CN", "默认音色", 8, "女"),
        new("longanlingxin_v3.1", "龙安灵心", "zh-CN", "知心温暖,多方言", 8, "女"),
        new("xunanchuan_v3.1", "许南川", "zh-CN", "磁性男声", 8, "男"),
        new("longanhuan_v3.1", "龙安欢", "zh-CN", "活泼开朗,多方言", 8, "女"),
        new("longanfengyue_v3.1", "龙安风悦", "zh-CN", "自然亲切,多方言", 8, "女"),
        new("longanqian", "龙安芊", "zh-CN", "默认音色", 16, "女"),
        new("longanlingxin", "龙安灵心", "zh-CN", "知心温暖", 16, "女"),
        new("longanlingxi", "龙安灵希", "zh-CN", "可爱甜美", 16, "女"),
        new("longanxiaoxin", "龙安小昕", "zh-CN", "亲切活泼", 16, "女"),
        new("longanlufeng", "龙安鲁风", "zh-CN", "明亮开朗", 16, "男"),
    ];

    private static int Series(string? model) => ModelId(model) switch
    {
        "qwen3.8-omni-flash-realtime" => 1,
        "qwen3.5-omni-flash-realtime" or "qwen3.5-omni-plus-realtime" => 2,
        "qwen-audio-3.1-realtime-flash" or "qwen-audio-3.1-realtime-plus" => 8,
        "qwen-audio-3.0-realtime-flash" or "qwen-audio-3.0-realtime-plus" => 16,
        _ => 4
    };

    private static Task ListVoices(Request request, JsonObject config)
    {
        try
        {
            if (request.Deadline.IsCancellationRequested) throw request.Expired;
            string? Option(string name) => request.Payload.ContainsKey(name) ? request.Payload.Need(name) : null;
            var filter = Option("filter");
            if (Option("cursor") is { Length: > 0 }) throw new Fault("invalid_argument", "cursor");
            int series = Series(config.Str("model"));
            var items = new JsonArray();
            foreach (var voice in Catalog)
            {
                if ((voice.Series & series) == 0) continue;
                if (filter != null && !voice.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) &&
                    !voice.Id.Contains(filter, StringComparison.OrdinalIgnoreCase) &&
                    !voice.Style.Contains(filter, StringComparison.OrdinalIgnoreCase) &&
                    !voice.Locale.Contains(filter, StringComparison.OrdinalIgnoreCase)) continue;
                items.Add((JsonNode)new JsonObject
                {
                    ["id"] = voice.Id, ["name"] = voice.Name + "（" + voice.Gender + "）",
                    ["locale"] = voice.Locale, ["style"] = voice.Style
                });
            }
            request.Reply(new()
            {
                ["items"] = items, ["nextCursor"] = null, ["source"] = "static",
                ["updatedAt"] = "2026-12-22T00:00:00.0000000+00:00"
            });
        }
        catch (Fault error) { request.Reply(error: error); }
        return Task.CompletedTask;
    }
}
