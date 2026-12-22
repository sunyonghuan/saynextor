using Netor.Saynextor.App;
using static PluginEventBridgeTests;

internal static class TrayFramesTests
{
    public static void Run()
    {
        // State -> motion: only the three active states animate; everything else stays on idle.
        Check(TrayFrames.For(null) == TrayMotion.Still);
        Check(TrayFrames.For("idle") == TrayMotion.Still);
        Check(TrayFrames.For("starting") == TrayMotion.Still);
        Check(TrayFrames.For("stopping") == TrayMotion.Still);
        Check(TrayFrames.For("recovering") == TrayMotion.Still);
        Check(TrayFrames.For("listening") == TrayMotion.Listening);
        Check(TrayFrames.For("thinking") == TrayMotion.Thinking);
        Check(TrayFrames.For("speaking") == TrayMotion.Speaking);

        // Frame sets: idle is one still frame, active states alternate and wrap around.
        Check(TrayFrames.Count(TrayMotion.Still) == 1);
        Check(TrayFrames.Count(TrayMotion.Listening) == 2);
        Check(TrayFrames.Count(TrayMotion.Thinking) == 3);
        Check(TrayFrames.Count(TrayMotion.Speaking) == 2);
        Check(TrayFrames.Frame(TrayMotion.Still, 0) == "idle");
        Check(TrayFrames.Frame(TrayMotion.Still, 7) == "idle");
        Check(TrayFrames.Frame(TrayMotion.Listening, 0) == "listen-1");
        Check(TrayFrames.Frame(TrayMotion.Listening, 1) == "listen-2");
        Check(TrayFrames.Frame(TrayMotion.Listening, 2) == "listen-1");
        Check(TrayFrames.Frame(TrayMotion.Thinking, 2) == "think-3");
        Check(TrayFrames.Frame(TrayMotion.Thinking, 3) == "think-1");
        Check(TrayFrames.Frame(TrayMotion.Speaking, 1) == "speak-2");

        // Every advertised name is distinct and none repeats across states.
        var names = TrayFrames.All.ToArray();
        Check(names.Length == 8);
        Check(names.Distinct().Count() == names.Length);
        Check(names.SequenceEqual(["idle", "listen-1", "listen-2", "think-1", "think-2", "think-3",
            "speak-1", "speak-2"]));

        // A full cycle of every state returns to its first frame (no drift when switching mid-cycle).
        foreach (var motion in new[] { TrayMotion.Listening, TrayMotion.Thinking, TrayMotion.Speaking })
        {
            int n = TrayFrames.Count(motion);
            Check(TrayFrames.Frame(motion, n) == TrayFrames.Frame(motion, 0));
            Check(TrayFrames.Frame(motion, 0) != TrayFrames.Frame(motion, 1 % n));
        }
        Check(TrayFrames.IntervalMs is >= 250 and <= 600);
    }
}
