using Netor.Saynextor.PluginRuntime;

internal static class PluginCatalogTests
{
    public static void Run()
    {
        var root = Directory.CreateTempSubdirectory("saynextor-catalog-").FullName;
        try
        {
            void Write(string folder, string role, string id, string version)
            {
                var dir = Directory.CreateDirectory(Path.Combine(root, folder)).FullName;
                var entry = Path.Combine(dir, "entry.exe");
                File.WriteAllText(entry, "");
                if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(entry, UnixFileMode.UserExecute);
                var rid = System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier;
                File.WriteAllText(Path.Combine(dir, "plugin.json"), $$$"""
                    {"role":"{{{role}}}","id":"{{{id}}}","version":"{{{version}}}",
                     "protocolMajor":1,"entrypoints":{"{{{rid}}}":"entry.exe"}}
                    """);
            }

            Write("voice", "provider", "voice", "1");
            Write("a", "tools", "a", "1");
            Write("b", "tools", "b", "1");
            var original = new PluginCatalog(root);
            Write("voice", "provider", "voice", "2");
            Write("a", "tools", "a", "2");
            Directory.Delete(Path.Combine(root, "b"), true);
            Write("c", "tools", "c", "1");
            var next = original.RescanTools();
            if (next.Issues.Count != 0 || next.For("provider").Single().Version != "1" ||
                !next.For("tools").Select(p => p.Id + p.Version).SequenceEqual(new[] { "a2", "c1" }) ||
                !original.For("tools").Select(p => p.Id + p.Version).SequenceEqual(new[] { "a1", "b1" }))
                throw new Exception("Tool rescan changed the wrong snapshot or role");

            Write("duplicate", "tools", "a", "3");
            var isolated = next.RescanTools();
            if (isolated.Issues.Count != 1 || isolated.For("tools").Single().Id != "c")
                throw new Exception("Tool rescan bypassed duplicate quarantine");
        }
        finally { Directory.Delete(root, true); }
    }
}
