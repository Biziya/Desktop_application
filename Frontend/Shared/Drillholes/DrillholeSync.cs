using Frontend.Api;
using Frontend.Api.CoreInformation.Drillholes;
using Frontend.Pages.CoreInformation.DrillholeInformation;
using Frontend.Shared.Infrastructure;

namespace Frontend.Shared.Drillholes;

/// <summary>
/// The drillhole list shared by Core Information and Data Viewer: the backend (or saved) list plus the drillholes
/// created on this computer ("Local"). While a page that shows it is open and the window is not minimised, the list is
/// fetched silently every <see cref="Interval"/> (the first time at once; less often while the backend is unreachable).
/// Ticks never overlap a running request, a failed fetch keeps the last list and the saved copy, the saved copy is
/// written only when the list changed, and <see cref="ListChanged"/> is raised only when the list really changed. Every request also feeds the sidebar Online/Offline indicator (<see cref="ApiClient.Reached"/>).
/// Must be used from the UI thread.
/// </summary>
public sealed class DrillholeSync : IDisposable
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(3);

    /// <summary>Limit for one silent list request.</summary>
    public static readonly TimeSpan SyncTimeout = TimeSpan.FromSeconds(5);

    /// <summary>Limit for the list request of a Refresh click.</summary>
    public static readonly TimeSpan RefreshTimeout = TimeSpan.FromSeconds(10);

    private readonly DrillholesClient api;
    private readonly DrillholeCache cache;
    private readonly TimeSpan interval;
    private readonly Func<TimeSpan, CancellationToken, Task> delay;
    private readonly Action<string, Exception> logError;
    private readonly HashSet<object> activePages = new(ReferenceEqualityComparer.Instance);
    private IReadOnlyList<DrillholeResponse> remote = [];
    private IReadOnlyList<DrillholeResponse> local = [];
    private bool windowVisible = true;
    private bool disposed;
    private CancellationTokenSource? polling;
    private CancellationTokenSource? waiting;
    private CancellationTokenSource? tick;
    private Task? savedLoad;
    private Task? silent;
    private Task<RefreshOutcome>? refreshing;
    private IReadOnlyList<DrillholeResponse>? savedRemote;
    private int unreachableFetches;
    private bool fetchNow;
    private int rebuilds;
    private Task latestRebuild = Task.CompletedTask;

    /// <param name="interval">Time between silent fetches (default 3 s).</param>
    /// <param name="delay">Replaceable in tests.</param>
    /// <param name="logError">Where unexpected errors go (default the crash log); replaceable in tests.</param>
    public DrillholeSync(DrillholesClient api, DrillholeCache cache, TimeSpan? interval = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null, Action<string, Exception>? logError = null)
    {
        this.api = api;
        this.cache = cache;
        this.interval = interval ?? Interval;
        this.delay = delay ?? Task.Delay;
        this.logError = logError ?? ((source, error) => CrashLog.Write(source, error));
    }

    /// <summary>Raised (on the UI thread) when the list changed: a drillhole added, removed or edited, or its Local tag.</summary>
    public event Action? ListChanged;

    public DrillholeCatalog Catalog { get; private set; } = DrillholeCatalog.Empty;

    /// <summary>Status of the latest list request; null before the first one finished.</summary>
    public ApiStatus? LastStatus { get; private set; }

    /// <summary>True while the silent fetch runs (a page is open and the window is visible).</summary>
    public bool IsPolling => polling is not null;

    /// <summary>A page showing the list is on screen.</summary>
    public void Activate(object page)
    {
        activePages.Add(page);
        UpdatePolling();
    }

    /// <summary>The page left the screen; with no page left, polling and its request stop.</summary>
    public void Deactivate(object page)
    {
        activePages.Remove(page);
        UpdatePolling();
    }

    /// <summary>The window was minimised or hidden (false) or came back (true).</summary>
    public void SetWindowVisible(bool visible)
    {
        windowVisible = visible;
        UpdatePolling();
    }

    /// <summary>The saved list and Local drillholes (once), then one silent fetch; joins a fetch that is already running.</summary>
    public async Task LoadAsync()
    {
        await LoadSavedAsync();

        if (refreshing is { IsCompleted: false } running)
        {
            await running;
            return;
        }

        try
        {
            await (silent is { IsCompleted: false } ? silent : silent = SyncAsync(polling?.Token ?? CancellationToken.None));
        }
        catch (OperationCanceledException)
        {
            // Polling stopped meanwhile; the list stays as it was.
        }
    }

    /// <summary>
    /// Refresh click: the list from the backend and, from the local database, the Local drillholes and the saved list,
    /// all read again. Replaces a silent fetch in progress and restarts the <see cref="Interval"/> wait.
    /// </summary>
    public Task<RefreshOutcome> RefreshAsync(CancellationToken cancellationToken)
    {
        if (refreshing is { IsCompleted: false } running)
        {
            return running;
        }

        tick?.Cancel();
        RestartWait();
        return refreshing = RefreshCoreAsync(cancellationToken);
    }

    /// <summary>The backend answered again (sidebar Online) after failed fetches: fetch at once, then the normal interval.</summary>
    public void BackendCameOnline()
    {
        if (unreachableFetches == 0)
        {
            return;
        }

        unreachableFetches = 0;
        fetchNow = true;
        RestartWait();
    }

    /// <summary>Stores a drillhole created on this computer and lists it.</summary>
    /// <exception cref="InvalidOperationException">It already exists; the Local list is read again so it is listed.</exception>
    public async Task AddLocalAsync(DrillholeResponse drillhole)
    {
        try
        {
            await cache.AddLocalAsync(drillhole);
        }
        catch (InvalidOperationException)
        {
            local = await cache.LoadLocalAsync();
            await RebuildAsync();
            throw;
        }

        local = [.. local, drillhole with { HoleId = drillhole.HoleId!.Trim() }];
        await RebuildAsync();
    }

    public void Dispose()
    {
        disposed = true;
        StopPolling();
    }

    private void UpdatePolling()
    {
        if (!disposed && activePages.Count > 0 && windowVisible)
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

    // First fetch at once, then one every interval after the previous one ended (so ticks never overlap); a Refresh
    // click restarts the wait. A tick is skipped while a Refresh is running.
    private async Task PollAsync(CancellationToken token)
    {
        try
        {
            await LoadSavedAsync();

            while (!token.IsCancellationRequested)
            {
                if (refreshing is not { IsCompleted: false } && silent is not { IsCompleted: false })
                {
                    try
                    {
                        await (silent = SyncAsync(token));
                    }
                    catch (Exception error) when (!token.IsCancellationRequested)
                    {
                        // One bad tick must not end the polling for the rest of the session.
                        logError("Drillhole list sync", error);
                    }
                }

                await WaitAsync(token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
    }

    // Normal interval while the backend answers; while it is unreachable the wait doubles after each failed fetch, up
    // to 10 intervals (30 s), so an offline laptop stops asking every 3 s. A Refresh click still fetches at once.
    private TimeSpan CurrentInterval =>
        unreachableFetches == 0 ? interval : interval * Math.Min(10, 1 << Math.Min(unreachableFetches, 4));

    private async Task WaitAsync(CancellationToken token)
    {
        while (true)
        {
            using var wait = CancellationTokenSource.CreateLinkedTokenSource(token);
            waiting = wait;

            try
            {
                await delay(CurrentInterval, wait.Token);
                return;
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                // Backend back online: fetch now. Restarted by a Refresh click: wait a whole interval again.
                if (fetchNow)
                {
                    fetchNow = false;
                    return;
                }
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

    private Task LoadSavedAsync() => savedLoad ??= LoadSavedCoreAsync();

    private async Task LoadSavedCoreAsync()
    {
        try
        {
            local = await cache.LoadLocalAsync();
        }
        catch (Exception)
        {
            // Unreadable: no Local drillholes are listed; creating one reports the error.
        }

        try
        {
            var saved = await cache.LoadAsync();

            if (remote.Count == 0)
            {
                remote = saved;
            }
        }
        catch (Exception)
        {
            // An unreadable saved list counts as empty; the backend list replaces it.
        }

        await RebuildAsync();
    }

    // A silent fetch: no message of its own. Stopping the polling (or a Refresh) cancels it and drops its answer.
    private async Task SyncAsync(CancellationToken token)
    {
        using var request = CancellationTokenSource.CreateLinkedTokenSource(token);
        tick = request;

        try
        {
            var result = await api.GetAsync(request.Token, SyncTimeout);
            await ApplyAsync(result);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            if (token.IsCancellationRequested)
            {
                throw;
            }
        }
        finally
        {
            if (tick == request)
            {
                tick = null;
            }
        }
    }

    private async Task<RefreshOutcome> RefreshCoreAsync(CancellationToken cancellationToken)
    {
        try
        {
            var list = api.GetAsync(cancellationToken, RefreshTimeout);
            var localRead = cache.LoadLocalAsync();
            var savedRead = cache.LoadAsync();
            var localOk = true;
            IReadOnlyList<DrillholeResponse>? saved = null;

            try
            {
                local = await localRead;
                saved = await savedRead;
            }
            catch (Exception) when (!cancellationToken.IsCancellationRequested)
            {
                localOk = false;
            }

            var result = await list;

            // Backend down: the saved copy just read again stands in for it.
            if (!result.IsOk && saved is { Count: > 0 })
            {
                remote = saved;
            }

            await ApplyAsync(result);
            return new RefreshOutcome(result.IsOk, localOk, Catalog.Count);
        }
        finally
        {
            RestartWait();
        }
    }

    // Only a successful, non-empty answer replaces the list and the saved copy; Local drillholes are always added.
    // The saved copy is written only when the backend list differs from what this session last wrote, so an unchanged
    // answer every 3 s costs no database write.
    private async Task ApplyAsync(ApiResult<IReadOnlyList<DrillholeResponse>> result)
    {
        LastStatus = result.Status;
        unreachableFetches = result.Status == ApiStatus.Unreachable ? unreachableFetches + 1 : 0;

        if (result.IsOk && result.Value!.Count > 0)
        {
            remote = result.Value;
            await RebuildAsync();

            if (savedRemote is not null && savedRemote.SequenceEqual(Catalog.Remote))
            {
                return;
            }

            try
            {
                await cache.ReplaceAsync(Catalog.Remote);
                savedRemote = Catalog.Remote;
            }
            catch (Exception)
            {
                // The list is still shown; the saved copy keeps its previous content (the replace is all or nothing).
            }

            return;
        }

        await RebuildAsync();
    }

    // Rebuilds run off the UI thread and can finish out of order (a silent fetch and a new Local drillhole at once).
    // Only the newest is applied; an older one waits for it, so its caller still sees the latest list.
    private Task RebuildAsync() => latestRebuild = RebuildCoreAsync(++rebuilds);

    private async Task RebuildCoreAsync(int version)
    {
        var previous = Catalog;
        var (list, mine) = (remote, local);
        var fresh = await Task.Run(() => DrillholeCatalog.Build(list, previous, mine));

        if (version != rebuilds)
        {
            await latestRebuild;
            return;
        }

        if (Same(previous, fresh))
        {
            return;
        }

        Catalog = fresh;

        try
        {
            ListChanged?.Invoke();
        }
        catch (Exception error)
        {
            // A page failing to show the list must not stop the sync or the other page.
            logError("Drillhole list changed", error);
        }
    }

    // Unchanged drillholes keep their option object (DrillholeCatalog.Build reuses it), so comparing them in order is
    // enough: a changed Project, Campaign or Local tag gives a new object.
    private static bool Same(DrillholeCatalog a, DrillholeCatalog b) =>
        a.Count == b.Count && a.All.Zip(b.All).All(p => ReferenceEquals(a.Option(p.First.HoleId!), b.Option(p.Second.HoleId!)));
}
