using System;
using System.IO;
using System.Linq;
using Netor.Saynextor.Core;

internal static class WakeTests
{
    public static void Run()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var first = new LocalSettings(root.FullName);
            // 当前契约：首次启动默认开启待机监听（Standby + WakeConsent），无设置文件也生效。
            if (!first.Value.Standby || !first.Value.WakeConsent) throw new Exception("First-launch standby default missing");
            string file = Path.Combine(first.DirectoryPath!, "settings.json");
            File.WriteAllText(file, """{"standby":true,"wakeWord":"小未来","providerId":"moss"}""");
            var old = new LocalSettings(root.FullName);
            if (old.Value.Standby || old.Value.WakeConsent || old.Warning == null ||
                old.Value.WakeWords is not ["小未来"] || old.Value.ProviderId != "moss")
                throw new Exception("Legacy preference incorrectly authorized or lost");
            old.Save();
            if (new LocalSettings(root.FullName).Value.Standby) throw new Exception("Implicit consent");
            var words = WakeList.Parse(" 小未来；小薇;HELLO;hello； ");
            if (words.Length != 3) throw new Exception("Separators or duplicates");
            old.Value.WakeWords = words;
            old.Value.Standby = old.Value.WakeConsent = true;
            old.Save();
            var restored = new LocalSettings(root.FullName).Value;
            if (!restored.Standby || !restored.WakeConsent || !words.SequenceEqual(restored.WakeWords))
                throw new Exception("Lost opt-in or words");
            var path = Path.Combine(AppContext.BaseDirectory, "kws-model");
            var lines = WakeList.Compile(path, words);
            if (lines.Length != 3 || !lines[1].EndsWith(" @小薇", StringComparison.Ordinal))
                throw new Exception("Phoneme mapping");
            Reject(() => WakeList.Parse("； ;"));
            Reject(() => WakeList.Parse("一;二;三;四;五;六;七;八;九"));
            Reject(() => WakeList.Compile(path, ["小未来", "@@"]));
        }
        finally { root.Delete(true); }
    }

    private static void Reject(Action action)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new Exception("Invalid words accepted");
    }
}
