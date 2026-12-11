namespace Frontend.Shared.Infrastructure;

/// <summary>The app's background checks: run a step, wait, repeat until cancelled.</summary>
public static class Polling
{
    /// <summary>
    /// Runs <paramref name="step"/> now and then every <paramref name="every"/> until <paramref name="token"/> is
    /// cancelled or <paramref name="keepGoing"/> (checked before each step) returns false. Cancellation ends the loop
    /// quietly. A step that fails is logged (the first failure of a streak only, so a check failing every second does
    /// not fill the log) and the loop goes on: callers start it fire-and-forget, so ending it would stop the check
    /// for the rest of the session without anyone noticing.
    /// </summary>
    /// <param name="logError">Where step failures go (default the crash log); replaceable in tests.</param>
    public static async Task RunAsync(Func<Task> step, TimeSpan every, CancellationToken token, Func<bool>? keepGoing = null,
        Action<string, Exception>? logError = null)
    {
        var failing = false;

        while (!token.IsCancellationRequested && (keepGoing?.Invoke() ?? true))
        {
            try
            {
                await step();
                failing = false;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return;
            }
            catch (Exception error)
            {
                if (!failing)
                {
                    (logError ?? ((source, e) => CrashLog.Write(source, e)))("Background check", error);
                }

                failing = true;
            }

            try
            {
                await Task.Delay(every, token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }
}
