using System.Text.Json.Nodes;
using System;
using System.IO;
using System.Text.Json;
using Netor.Saynextor.Core;

internal static class LocalSettingsTests
{
    public static void Run()
    {
        var scratch = Directory.CreateTempSubdirectory("voice-common-");
        try
        {
            var store = new LocalSettings(scratch.FullName);
            var a = new VoiceOptions(1, "first", "old", "old prompt", "legacy-id");
            var b = new VoiceOptions(1, "second", null, null, "voice-b") { VoiceName = "清禾" };
            store.Value.Voice["one"] = a;
            store.Value.Voice["two"] = b;
            if (store.Value.Resolve(a).WelcomeText != "old") throw new Exception("legacy greeting");
            store.Value.Common = new("", "shared");
            store.Save();
            var restored = new LocalSettings(scratch.FullName).Value;
            if (restored.Resolve(restored.Voice["one"]).WelcomeText != "" || restored.Resolve(b).Instructions != "shared") throw new Exception("shared precedence");
            if (restored.Voice["one"].WelcomeText != "old" || restored.Voice["two"].Model != "second") throw new Exception("isolation");
            if (restored.Voice["two"].DisplayVoice != "清禾" || restored.Voice["two"].VoiceId != "voice-b") throw new Exception("name");
            if (restored.Voice["one"].DisplayVoice.Contains("legacy-id")) throw new Exception("legacy label");
            Console.WriteLine("5 shared/legacy/voice checks passed");
        }
        finally { scratch.Delete(true); }
        var schema = JsonNode.Parse("""
            {"type":"object","required":["apiKey"],"properties":{
              "apiKey":{"type":"string","format":"secret"},
              "voiceId":{"type":"string","x-source":"provider.voices.list"}}}
            """)!.AsObject();
        var (fields, required) = ProviderSchema.Read(schema);
        if (!required.SetEquals(new[] { "apiKey" }) || fields.Count != 2) throw new Exception("MOSS schema rejected");
        foreach (var invalid in new JsonArray[] { new("missing"), new("apiKey", "apiKey"), new(42) })
        {
            schema["required"] = invalid;
            try { ProviderSchema.Read(schema); }
            catch (InvalidDataException) { continue; }
            throw new Exception("Invalid required list accepted");
        }
        var root = Directory.CreateTempSubdirectory("saynextor-prefs-");
        try
        {
            var other = root.CreateSubdirectory("other");
            var blocked = Path.Combine(other.FullName, "settings");
            File.WriteAllText(blocked, "not a directory");
            var unavailable = new LocalSettings(other.FullName);
            unavailable.Save();
            if (unavailable.Warning == null || File.ReadAllText(blocked) != "not a directory")
                throw new Exception("Blocked settings directory must report failure");
            File.Delete(blocked);
            var settings = new LocalSettings(root.FullName);
            var path = Path.Combine(root.FullName, "settings", "settings.json");
            File.WriteAllText(path, """{"providerId":"moss","voice":{"moss":{"version":1,"voiceId":"voice1"}}}""");
            settings = new LocalSettings(root.FullName);
            var old = settings.Value.Voice["moss"];
            if (old.ApiKey != null || old.VoiceId != "voice1") throw new Exception("Legacy preferences lost");
            var marker = Guid.NewGuid().ToString("N");
            var configured = old with { ApiKey = marker, WelcomeText = "你好", Instructions = "使用中文。\n回答简短。" };
            settings.Value.Voice["moss"] = configured;
            settings.Save();
            using var json = JsonDocument.Parse(File.ReadAllText(path));
            if (settings.Warning != null || json.RootElement.GetProperty("voice").GetProperty("moss").GetProperty("apiKey").GetString() != marker)
                throw new Exception("JSON persistence failed");
            var separate = new LocalSettings(other.FullName);
            if (separate.Value.Voice.Count != 0 || separate.Value.ProviderId != null)
                throw new Exception("Preferences leaked across application directories");
            Directory.Delete(separate.DirectoryPath!);
            separate.Save();
            if (separate.Warning == null) throw new Exception("Missing save directory silently accepted");
            var restored = new LocalSettings(root.FullName);
            if (restored.Value.Voice["moss"] != configured || configured.ToString().Contains(marker))
                throw new Exception("Restore or display failure");
            if (old.WelcomeText != null) throw new Exception("Missing welcome should inherit the provider default");
            restored.Value.Voice["moss"] = configured with { WelcomeText = "", Instructions = null };
            restored.Save();
            var cleared = new LocalSettings(root.FullName).Value.Voice["moss"];
            if (cleared.WelcomeText != "" || cleared.Instructions != null || cleared.VoiceId != old.VoiceId)
                throw new Exception("Clearing speech settings must not restore old text or clear the voice");
            Console.WriteLine("PASS local preferences: old format, plaintext storage, reload and display");
        }
        finally { root.Delete(true); }
    }
}
