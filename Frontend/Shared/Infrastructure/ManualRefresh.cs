using System.Globalization;
using System.Windows.Input;

namespace Frontend.Shared.Infrastructure;

/// <summary>What a Refresh click could load: the backend part, the local database part, and the drillholes listed.</summary>
public sealed record RefreshOutcome(bool BackendOk, bool LocalOk, int Count);

/// <summary>
/// The Refresh button's command (Core Information and Data Viewer). It runs only when clicked: the icon spins
/// (<see cref="IsRunning"/>) for at least <see cref="MinimumSpin"/> and at most about <see cref="Timeout"/>, the button
/// is disabled meanwhile (a double-click sends one request), and one result toast follows. Must be used from the UI thread.
/// </summary>
public sealed class ManualRefresh : ObservableObject, ICommand
{
    public static readonly TimeSpan MinimumSpin = TimeSpan.FromSeconds(1);
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    public const string BackendFailedMessage = "Backend unreachable. Showing local and saved data.";
    public const string FailedMessage = "Refresh failed. Please check the connection and try again.";

    private readonly Func<CancellationToken, Task<RefreshOutcome>> work;
    private readonly ToastService toasts;
    private readonly Func<TimeSpan, CancellationToken, Task> delay;
    private readonly Func<int, string> successMessage;
    private bool isRunning;

    /// <param name="delay">Replaceable in tests.</param>
    /// <param name="successMessage">The success toast for a count (default <see cref="SuccessMessage"/>).</param>
    public ManualRefresh(Func<CancellationToken, Task<RefreshOutcome>> work, ToastService toasts,
        Func<TimeSpan, CancellationToken, Task>? delay = null, Func<int, string>? successMessage = null)
    {
        this.work = work;
        this.toasts = toasts;
        this.delay = delay ?? Task.Delay;
        this.successMessage = successMessage ?? SuccessMessage;
    }

    public event EventHandler? CanExecuteChanged;

    /// <summary>The icon spins while true.</summary>
    public bool IsRunning
    {
        get => isRunning;
        private set
        {
            if (Set(ref isRunning, value))
            {
                CanExecuteChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    /// <summary>The running (or last) refresh; for tests.</summary>
    public Task Completion { get; private set; } = Task.CompletedTask;

    public bool CanExecute(object? parameter) => !IsRunning;

    public void Execute(object? parameter)
    {
        if (!IsRunning)
        {
            Completion = RunAsync();
        }
    }

    public static string SuccessMessage(int count) =>
        $"Data refreshed — {count.ToString(CultureInfo.CurrentCulture)} drillhole{(count == 1 ? "" : "s")}";

    private async Task RunAsync()
    {
        IsRunning = true;
        // Not disposed: abandoned work may still be watching its token.
        var stop = new CancellationTokenSource();
        var spin = delay(MinimumSpin, CancellationToken.None);
        RefreshOutcome? outcome = null;

        try
        {
            var running = work(stop.Token);
            var limit = delay(Timeout, stop.Token);

            if (await Task.WhenAny(running, limit) == running)
            {
                outcome = await running;
            }
            else
            {
                // Too slow: give up; the abandoned work's result or error is ignored.
                stop.Cancel();
                _ = running.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            outcome = null;
        }
        finally
        {
            stop.Cancel();
        }

        await spin;
        IsRunning = false;

        switch (outcome)
        {
            case { BackendOk: true }:
                toasts.Success(successMessage(outcome.Count));
                break;
            case { LocalOk: true }:
                toasts.Warning(BackendFailedMessage);
                break;
            default:
                toasts.Error(FailedMessage);
                break;
        }
    }
}
