using Netor.Seenextor.App;
using static PluginEventBridgeTests;

internal static class AnimationRestartBudgetTests
{
    public static void Run()
    {
        var budget = new AnimationRestartBudget();
        // Superseded waits do not charge the next selection.
        for (int i = 0; i < 10; i++) Check(budget.NextDelay(i) == TimeSpan.FromSeconds(1));
        Check(budget.TryStart(1_010));
        Check(budget.NextDelay(1_200) == TimeSpan.FromSeconds(2));
        Check(budget.TryStart(3_200));
        Check(budget.NextDelay(3_500) == TimeSpan.FromSeconds(4));
        Check(budget.TryStart(7_500));
        Check(budget.NextDelay(60_999) == null && !budget.TryStart(61_009));
        // Rolling window: at the boundary only the oldest launch expires.
        Check(budget.NextDelay(61_010) == TimeSpan.FromSeconds(4));
        Check(budget.TryStart(61_010) && !budget.TryStart(61_011));
        Check(budget.NextDelay(121_010) == TimeSpan.FromSeconds(1));
    }
}
