using Netor.Saynextor.Core;

// Pure in-memory state machine checks. No files, no timing: Observe() is driven
// directly with a fake clock via the internal TestHook.
internal static class UsageRecorderTests
{
    public static void Run()
    {
        string root = Path.Combine(Path.GetTempPath(), "saynextor-usage-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            int n = 0;
            void Check(bool ok, string label) { Console.WriteLine((ok ? "PASS " : "FAIL ") + label); if (!ok) n++; }

            // 1. idle → starting → connected → idle writes one row with the connected span.
            var r = new UsageRecorder(root);
            r.Observe(new(0, "idle", "disconnected", 0, "", 0));
            r.Observe(new(1, "starting", "disconnected", 0, "", 0));
            r.Observe(new(2, "starting", "connected", 0, "", 0));
            r.Observe(new(3, "listening", "connected", 0, "", 0));
            r.Observe(new(4, "speaking", "connected", .5, "", 2));
            r.Observe(new(5, "stopping", "connected", 0, "", 2));
            r.Observe(new(6, "idle", "disconnected", 0, "", 2));
            r.Dispose();
            string file = Directory.GetFiles(Path.Combine(root, "data", "usage"), "*.jsonl").Single();
            var lines = File.ReadAllLines(file);
            Check(lines.Length == 1, "one session writes one line");
            var doc = System.Text.Json.JsonDocument.Parse(lines[0]).RootElement;
            Check(doc.GetProperty("ToolCalls").GetInt32() == 2, "tool calls carried through idle event");
            Check(doc.GetProperty("EndState").GetString() == "idle", "end state idle");
            Check(doc.GetProperty("ConnectedSeconds").GetDouble() >= 0, "connected seconds non-negative");

            // 2. Query aggregates across rows and respects the window.
            var q = new UsageRecorder(root);
            var all = q.Query(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
            Check(all.Sessions == 1 && all.ToolCalls == 2, "query returns the written row");
            Check(all.PerHour.Count == 0, "multi-day window does not populate per-hour");
            var today = q.Query(new DateTimeOffset(DateTime.Today), DateTimeOffset.Now.AddMinutes(1));
            Check(today.Sessions == 1 && today.PerHour.Count == 1, "single-day window populates per-hour");
            var none = q.Query(DateTimeOffset.UtcNow.AddDays(-30), DateTimeOffset.UtcNow.AddDays(-10));
            Check(none.Sessions == 0, "window excludes the row");

            // 3. recovering ends a session too and is distinguishable.
            var r2 = new UsageRecorder(root);
            r2.Observe(new(0, "idle", "disconnected", 0, "", 0));
            r2.Observe(new(1, "starting", "disconnected", 0, "", 0));
            r2.Observe(new(2, "starting", "connected", 0, "", 0));
            r2.Observe(new(3, "recovering", "failed", 0, "设备释放未确认", 0));
            r2.Dispose();
            var after = new UsageRecorder(root).Query(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
            Check(after.Sessions == 2, "recovering also closed a session");

            // 4. A session that never connects still writes zero minutes (not skipped).
            var r3 = new UsageRecorder(root);
            r3.Observe(new(0, "idle", "disconnected", 0, "", 0));
            r3.Observe(new(1, "starting", "disconnected", 0, "", 0));
            r3.Observe(new(2, "idle", "disconnected", 0, "", 0));
            r3.Dispose();
            var zero = new UsageRecorder(root).Query(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
            Check(zero.Sessions == 3 && zero.Minutes == 0, "never-connected session counted with 0 minutes");

            // 5. Corrupt last line is skipped, earlier rows survive.
            File.AppendAllText(file, "{not json\n");
            var torn = new UsageRecorder(root).Query(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
            Check(torn.Sessions == 3, "torn trailing line skipped");

            // 6. Provider filter, breakdown and picker.
            var root2 = Path.Combine(Path.GetTempPath(), "saynextor-usage-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root2);
            try
            {
                var rp = new UsageRecorder(root2);
                foreach (var pid in new[] { "moss", "moss", "other" })
                {
                    rp.Provider(pid);
                    rp.Observe(new(0, "idle", "disconnected", 0, "", 0));
                    rp.Observe(new(1, "starting", "disconnected", 0, "", 0));
                    rp.Observe(new(2, "starting", "connected", 0, "", 0));
                    rp.Observe(new(3, "speaking", "connected", 0, "", 1));
                    rp.Observe(new(4, "idle", "disconnected", 0, "", 1));
                }
                rp.Dispose();
                var day0 = new DateTimeOffset(DateTime.Today);
                var q2 = new UsageRecorder(root2);
                var all2 = q2.Query(day0, DateTimeOffset.Now.AddMinutes(1));
                Check(all2.Sessions == 3 && all2.ByProvider.Count == 2, "breakdown lists both providers");
                Check(all2.ByProvider[0].ProviderId == "moss" && all2.ByProvider[0].Sessions == 2, "breakdown ordered by minutes");
                Check(all2.Samples.Count > 0 && all2.Samples[^1].Sessions == 3, "samples are cumulative");
                var only = q2.Query(day0, DateTimeOffset.Now.AddMinutes(1), "other");
                Check(only.Sessions == 1 && only.ByProvider.Count == 0, "provider filter narrows rows");
                var ids = q2.Providers();
                Check(ids.Count == 2 && ids[0] == "moss", "picker lists distinct providers");
            }
            finally { try { Directory.Delete(root2, true); } catch { } }

            // 7. 计费分钟：每会话单独向上取整（方案 A），不是总秒数除 60。
            Check(UsageRow.Bill(0) == 0, "bill: 0 seconds is 0 (never connected)");
            Check(UsageRow.Bill(0.4) == 1, "bill: sub-second connected counts as 1");
            Check(UsageRow.Bill(50) == 1, "bill: 50s -> 1min");
            Check(UsageRow.Bill(60) == 1, "bill: exactly 60s -> 1min");
            Check(UsageRow.Bill(60.1) == 2, "bill: just over 60s -> 2min");
            Check(UsageRow.Bill(90) == 2, "bill: 90s -> 2min");
            Check(UsageRow.Bill(210) == 4, "bill: 210s -> 4min");

            // 旧行无 BilledMinutes 字段时按同公式回算，历史数据免迁移。
            var legacy = new UsageRow("s", "moss", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow,
                90, 0, "idle", null);
            Check(legacy.Billing == 2, "legacy row without field derives billed minutes");
            var stored = new UsageRow("s", "moss", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow,
                90, 0, "idle", null, 2);
            Check(stored.Billing == 2, "stored billed minutes used as-is");

            // 三次 90 秒会话：A 语义得 6 分钟；若按总量取整只会得 5 分钟。
            var root3 = Path.Combine(Path.GetTempPath(), "saynextor-bill-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root3);
            try
            {
                string dir3 = Path.Combine(root3, "data", "usage");
                Directory.CreateDirectory(dir3);
                var now = DateTimeOffset.UtcNow;
                var rows3 = new List<string>();
                for (int i = 0; i < 3; i++)
                    rows3.Add(System.Text.Json.JsonSerializer.Serialize(
                        new UsageRow($"s{i}", "moss", now.AddMinutes(-10 + i), now.AddMinutes(-9 + i),
                            90, 0, "idle", null, UsageRow.Bill(90)),
                        UsageJsonContext.Default.UsageRow));
                File.WriteAllLines(Path.Combine(dir3, now.ToLocalTime().ToString("yyyy-MM") + ".jsonl"), rows3);
                var q3 = new UsageRecorder(root3);
                var sum3 = q3.Query(now.AddDays(-1), now.AddDays(1));
                Check(sum3.Sessions == 3 && sum3.Minutes == 6,
                    "per-session ceiling: 3 x 90s = 6 billed minutes (not 5)");
                Check(sum3.ByProvider[0].Minutes == 6, "provider breakdown uses billed minutes");
                Check(sum3.Buckets.All(b => b.Minutes == 6) || sum3.Buckets.Sum(b => b.Minutes) == 6,
                    "chart buckets use billed minutes");
                Check(sum3.Samples[^1].Minutes == 6, "replay cumulative uses billed minutes");

                // 混合：50s + 90s + 0s → 1 + 2 + 0 = 3
                File.WriteAllLines(Path.Combine(dir3, now.ToLocalTime().ToString("yyyy-MM") + ".jsonl"),
                    new[] { 50.0, 90.0, 0.0 }.Select((sec, i) => System.Text.Json.JsonSerializer.Serialize(
                        new UsageRow($"m{i}", "moss", now.AddMinutes(-10 + i), now.AddMinutes(-9 + i),
                            sec, 0, "idle", null, UsageRow.Bill(sec)),
                        UsageJsonContext.Default.UsageRow)));
                var mixed = new UsageRecorder(root3).Query(now.AddDays(-1), now.AddDays(1));
                Check(mixed.Minutes == 3, "mixed 50s+90s+0s = 3 billed minutes");
            }
            finally { try { Directory.Delete(root3, true); } catch { } }

            if (n > 0) throw new Exception($"{n} usage recorder checks failed");
            Console.WriteLine("UsageRecorder tests passed");
        }
        finally { try { Directory.Delete(root, true); } catch { } }
    }
}
