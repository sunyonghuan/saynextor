using System;
using System.IO;
using System.Linq;
using Netor.Seenextor.Core;

public static class VoiceDirectoryTests
{
    public static void Run()
    {
        var directory = new VoiceDirectory();
        directory.Append(null, [new("V1", "清禾", false)], "cursor1");
        try
        {
            directory.Append("cursor1", [new("V2", "星野", true)], "cursor1");
            throw new Exception("Repeated cursor accepted");
        }
        catch (InvalidDataException) { }
        if (directory.Cursor != "cursor1" || directory.Count != 1) throw new Exception("Lost retry state");
        directory.Append("cursor1", [new("V1", "清禾", true), new("V2", "星野", false)], null);
        if (directory.Count != 2 || directory.Cursor != null || !directory.HasSample("V1") ||
            directory.Search("星").Single().Id != "V2" || directory.Search(" v1 ").Single().Name != "清禾")
            throw new Exception("Invalid merge or search");
    }
}
