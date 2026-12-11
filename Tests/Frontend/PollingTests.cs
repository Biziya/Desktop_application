namespace Ct007.Tests.FrontendTests;

/// <summary>FE-POLL: the shared background-check loop (backend status, device checks, Monitoring).</summary>
public static class PollingTests
{
    [Test("FE-POLL-01", "A failing step is logged once per failure streak and the loop keeps running")]
    public static async Task KeepsRunningAfterErrors()
    {
        var calls = 0;
        var logged = new List<string>();

        await Polling.RunAsync(() =>
        {
            calls++;
            return calls is 1 or 2 or 4 ? Task.FromException(new InvalidOperationException($"step {calls}")) : Task.CompletedTask;
        }, TimeSpan.FromMilliseconds(1), CancellationToken.None, keepGoing: () => calls < 5,
            logError: (_, error) => logged.Add(error.Message));

        Assert.Equal(5, calls, "every step ran despite the errors");
        Assert.Sequence(new[] { "step 1", "step 4" }, logged, "first error of each streak logged");
    }

    [Test("FE-POLL-02", "Cancelling during a step or a wait ends the loop quietly, without logging")]
    public static async Task CancelEndsQuietly()
    {
        using var stop = new CancellationTokenSource();
        var logged = new List<string>();

        await Polling.RunAsync(() =>
        {
            stop.Cancel();
            stop.Token.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }, TimeSpan.FromMilliseconds(1), stop.Token, logError: (_, error) => logged.Add(error.Message));

        Assert.Equal(0, logged.Count, "nothing logged");
    }
}
