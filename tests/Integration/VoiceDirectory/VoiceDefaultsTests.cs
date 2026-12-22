using System;
using Netor.Saynextor.Core;

internal static class VoiceDefaultsTests
{
    public static void Run()
    {
        var def = VoiceDefaults.Instructions;
        if (string.IsNullOrWhiteSpace(def) || !def.Contains("小薇") || !def.Contains("host.hangup") || !def.Contains("同音错别字"))
            throw new Exception("system default prompt content");
        if (!VoiceDefaults.Unset(null) || !VoiceDefaults.Unset("") || !VoiceDefaults.Unset("  ") || VoiceDefaults.Unset("改"))
            throw new Exception("unset detection");

        var p = new Preferences();
        // 全新配置（未来新供应商场景）：无任何保存值 -> 系统默认
        if (p.Resolve(null).Instructions != def) throw new Exception("fresh prefs default");
        // 历史遗留空串（旧版本保存产物）-> 系统默认
        p.Common = new SharedVoice(null, "");
        if (p.Resolve(null).Instructions != def) throw new Exception("legacy blank default");
        // 旧 per-provider 值仍优先于系统默认（Common 未设置时）
        p.Common = null;
        var legacy = new VoiceOptions(1, "m", null, "旧提示词");
        if (p.Resolve(legacy).Instructions != "旧提示词") throw new Exception("legacy precedence");
        // 用户手动修改：非空值原样保留，不被默认覆盖
        p.Common = new SharedVoice(null, "用户自定义");
        if (p.Resolve(legacy).Instructions != "用户自定义") throw new Exception("manual override");
        Console.WriteLine("PASS voice defaults: system prompt for fresh/legacy-blank, manual override kept");
    }
}
