using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using Netor.Saynextor.Core;

VoiceDirectoryTests.Run();
Console.WriteLine("PASS repeated cursor, merge and search");
var directory = new VoiceDirectory();
for (int i = 0; i < 5; i++)
    directory.Append(directory.Cursor, Enumerable.Range(i*150,150).Select(n => new VoiceEntry($"id{n}", $"音色{n}", false)), $"cursor{i+1}");
static IEnumerable<VoiceEntry> InterruptedPage()
{
    yield return new VoiceEntry("id749", "意外覆盖", true);
    yield return new VoiceEntry("id750", "不应留下", false);
    throw new IOException("simulated interrupted page");
}
try { directory.Append("cursor5", InterruptedPage(), "cursor6"); throw new Exception("Expected failure"); }
catch (IOException) { }
if (directory.Count != 750 || directory.Cursor != "cursor5" || directory.HasSample("id749") || directory.Search(" ID749 ").Single().Name != "音色749")
    throw new Exception("Incomplete batch changed data");
Console.WriteLine("PASS page 6 interrupted: 750 entries and cursor5 retained");
directory.Append("cursor5", [new("id749", "音色749", true), new("id750", "新增", false)], null);
if (directory.Count != 751 || directory.Cursor != null || !directory.HasSample("id749") || directory.Search("新增").Single().Id != "id750")
    throw new Exception("Retry failed");
Console.WriteLine("PASS retry: 751 unique entries and terminal cursor");
foreach(var cursor in new string?[]{null, "cursor5"})
{
    try { directory.Append(cursor, [], "stale"); throw new Exception("Unexpected stale page accepted"); }
    catch (InvalidOperationException) { }
}
Console.WriteLine("PASS stale response and terminal replay rejected");

LocalSettingsTests.Run();

VoiceDefaultsTests.Run();

BackgroundPolicyTests.Run();

WakeTests.Run();
