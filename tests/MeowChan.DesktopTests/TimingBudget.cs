namespace MeowChan.DesktopTests;

/// <summary>
/// Repeats a test whose only failure was a missed time budget. One pause of a shared machine must not decide the result, while a real
/// slowdown misses the unchanged budget in every attempt. Every other failure ends the test at once.
/// </summary>
internal static class TimingBudget
{
    internal const int Attempts = 3;

    internal sealed class MissedException(string message) : Exception(message);

    internal static void Require(bool met, string message)
    {
        if (!met) throw new MissedException(message);
    }

    internal static void Run(Action attempt)
    {
        for (int number = 1; ; number++)
        {
            try { attempt(); return; }
            catch (MissedException) when (number < Attempts) { }
        }
    }

    internal static async Task RunAsync(Func<Task> attempt)
    {
        for (int number = 1; ; number++)
        {
            try { await attempt(); return; }
            catch (MissedException) when (number < Attempts) { }
        }
    }
}
