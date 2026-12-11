using System.Globalization;
using Frontend.Api.Measurements;
using Frontend.Shared.Infrastructure;

namespace Frontend.Pages.DataViewer;

/// <summary>
/// One entry of the Data Viewer dropdown: a drillhole with uploaded rows. The same object stays in the list while the
/// drillhole is listed (its values are updated in place), so the dropdown keeps its selection across refreshes.
/// </summary>
public sealed class UploadedDrillholeOption(string holeId) : ObservableObject
{
    private string projectCode = "";
    private string campaign = "";
    private int recordCount;
    private DateTimeOffset lastUploadedAt;

    /// <summary>Text shown in the editable box when the entry is picked (TextSearch.TextPath).</summary>
    public string HoleId { get; } = holeId;

    public string ProjectCode => projectCode;

    public string Campaign => campaign;

    public int RecordCount => recordCount;

    public DateTimeOffset LastUploadedAt => lastUploadedAt;

    /// <summary>"Project · Campaign" next to the Hole ID.</summary>
    public string Details => string.Join(" · ", new[] { projectCode, campaign }.Where(v => v.Length > 0));

    /// <summary>"48 rows".</summary>
    public string RowsText => $"{recordCount.ToString(CultureInfo.CurrentCulture)} row{(recordCount == 1 ? "" : "s")}";

    public override string ToString() => HoleId;

    /// <summary>Takes the latest values; true when anything shown changed.</summary>
    internal bool Update(UploadedDrillhole drillhole)
    {
        var changed = false;

        if (Set(ref projectCode, drillhole.ProjectCode?.Trim() ?? "", nameof(ProjectCode)) |
            Set(ref campaign, drillhole.Campaign?.Trim() ?? "", nameof(Campaign)))
        {
            Changed(nameof(Details));
            changed = true;
        }

        if (Set(ref recordCount, drillhole.RecordCount, nameof(RecordCount)))
        {
            Changed(nameof(RowsText));
            changed = true;
        }

        return Set(ref lastUploadedAt, drillhole.LastUploadedAt, nameof(LastUploadedAt)) | changed;
    }
}

/// <summary>
/// The Data Viewer drillhole list: only drillholes with uploaded rows (GET api/measurements/uploaded/drillholes,
/// grouped on the backend; no rows are sent), newest upload first, then Hole ID A–Z. While the page is open and the
/// window is not minimised, it is fetched silently every <see cref="Interval"/> (the first time at once). Never two
/// list requests at once; a failed fetch keeps the last list; <see cref="ListChanged"/> is raised only when something
/// shown changed. Every request also feeds the sidebar Online/Offline indicator and its toasts (ApiClient.Reached).
/// Must be used from the UI thread.
/// </summary>
public sealed class UploadedDrillholeList : IDisposable
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(5);

    /// <summary>Limit for the list request of a Refresh click.</summary>
    public static readonly TimeSpan RefreshTimeout = TimeSpan.FromSeconds(10);

    private readonly UploadedMeasurementsClient client;
    private readonly TimeSpan interval;
    private readonly Func<TimeSpan, CancellationToken, Task> delay;
    private readonly Action<string, Exception> logError;
    private Dictionary<string, UploadedDrillholeOption> byId = new(StringComparer.OrdinalIgnoreCase);
    private bool pageShown;
    private bool windowVisible = true;
    private bool disposed;
    private CancellationTokenSource? polling;
    private CancellationTokenSource? waiting;
    private Task<bool>? fetching;

    /// <param name="interval">Time between silent fetches (default 5 s).</param>
    /// <param name="delay">Replaceable in tests.</param>
    /// <param name="logError">Where unexpected errors go (default the crash log); replaceable in tests.</param>
    public UploadedDrillholeList(UploadedMeasurementsClient client, TimeSpan? interval = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null, Action<string, Exception>? logError = null)
    {
        this.client = client;
        this.interval = interval ?? Interval;
        this.delay = delay ?? Task.Delay;
        this.logError = logError ?? ((source, error) => CrashLog.Write(source, error));
    }

    /// <summary>Raised (on the UI thread) when a drillhole was added, removed, moved or one of its values changed.</summary>
    public event Action? ListChanged;

    public IReadOnlyList<UploadedDrillholeOption> Items { get; private set; } = [];

    /// <summary>At least one fetch succeeded.</summary>
    public bool HasAnswer { get; private set; }

    /// <summary>The backend answered that no drillhole has uploaded data.</summary>
    public bool IsKnownEmpty => HasAnswer && Items.Count == 0;

    /// <summary>True while the silent fetch runs (the page is open and the window is visible).</summary>
    public bool IsPolling => polling is not null;

    public UploadedDrillholeOption? Find(string holeId) =>
        holeId.Length > 0 && byId.TryGetValue(holeId.Trim(), out var found) ? found : null;

    /// <summary>The Data Viewer page is on screen (true) or left it (false).</summary>
    public void SetPageShown(bool shown)
    {
        pageShown = shown;
        UpdatePolling();
    }

    /// <summary>The window was minimised or hidden (false) or came back (true).</summary>
    public void SetWindowVisible(bool visible)
    {
        windowVisible = visible;
        UpdatePolling();
    }

    /// <summary>One fetch now, joining one that is already running; false when the backend could not be read.</summary>
    public Task<bool> FetchAsync() =>
        fetching is { IsCompleted: false } running ? running : fetching = FetchCoreAsync(CancellationToken.None, null);

    /// <summary>Refresh click: the list again (or the fetch already running), then a whole <see cref="Interval"/> before the next tick.</summary>
    public async Task<RefreshOutcome> RefreshAsync(CancellationToken cancellationToken)
    {
        try
        {
            var ok = await (fetching is { IsCompleted: false } running
                ? running
                : fetching = FetchCoreAsync(cancellationToken, RefreshTimeout));
            return new RefreshOutcome(ok, LocalOk: false, Items.Count);
        }
        finally
        {
            RestartWait();
        }
    }

    public void Dispose()
    {
        disposed = true;
        StopPolling();
    }

    private void UpdatePolling()
    {
        if (!disposed && pageShown && windowVisible)
        {
            if (polling is null)
            {
                polling = new CancellationTokenSource();
                _ = PollAsync(polling.Token);
            }
        }
        else
        {
            StopPolling();
        }
    }

    private void StopPolling()
    {
        polling?.Cancel();
        polling?.Dispose();
        polling = null;
    }

    // First fetch at once, then one every interval after the previous one ended, so ticks never overlap. A tick is
    // skipped while a Refresh is running; a Refresh click restarts the wait.
    private async Task PollAsync(CancellationToken token)
    {
        try
        {
            // Back on the page while the previous (cancelled) fetch is still finishing: let it end, then fetch.
            if (fetching is { IsCompleted: false } previous)
            {
                await previous.ContinueWith(_ => { }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Current);
            }

            while (!token.IsCancellationRequested)
            {
                if (fetching is not { IsCompleted: false })
                {
                    try
                    {
                        await (fetching = FetchCoreAsync(token, null));
                    }
                    catch (Exception error) when (!token.IsCancellationRequested)
                    {
                        // One bad tick must not end the polling for the rest of the session.
                        logError("Uploaded drillhole list sync", error);
                    }
                }

                await WaitAsync(token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
    }

    private async Task WaitAsync(CancellationToken token)
    {
        while (true)
        {
            using var wait = CancellationTokenSource.CreateLinkedTokenSource(token);
            waiting = wait;

            try
            {
                await delay(interval, wait.Token);
                return;
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                // Restarted by a Refresh click: wait a whole interval again.
            }
            finally
            {
                if (waiting == wait)
                {
                    waiting = null;
                }
            }
        }
    }

    private void RestartWait() => waiting?.Cancel();

    private async Task<bool> FetchCoreAsync(CancellationToken token, TimeSpan? timeout)
    {
        var result = await client.GetDrillholesAsync(token, timeout);

        if (!result.IsOk || result.Value is null)
        {
            return false;
        }

        Apply(result.Value);
        return true;
    }

    private void Apply(IReadOnlyList<UploadedDrillhole> answer)
    {
        var changed = !HasAnswer;
        HasAnswer = true;
        var next = new Dictionary<string, UploadedDrillholeOption>(StringComparer.OrdinalIgnoreCase);
        var items = new List<UploadedDrillholeOption>();

        foreach (var drillhole in answer
                     .Where(d => !string.IsNullOrWhiteSpace(d.HoleId))
                     .OrderByDescending(d => d.LastUploadedAt)
                     .ThenBy(d => d.HoleId.Trim(), StringComparer.OrdinalIgnoreCase))
        {
            var id = drillhole.HoleId.Trim();

            if (next.ContainsKey(id))
            {
                continue;
            }

            var option = byId.GetValueOrDefault(id) ?? new UploadedDrillholeOption(id);
            changed |= option.Update(drillhole);
            next[id] = option;
            items.Add(option);
        }

        if (!changed && items.SequenceEqual(Items))
        {
            return;
        }

        byId = next;
        Items = items;

        try
        {
            ListChanged?.Invoke();
        }
        catch (Exception error)
        {
            // The page failing to show the list must not stop the sync.
            logError("Uploaded drillhole list changed", error);
        }
    }
}
