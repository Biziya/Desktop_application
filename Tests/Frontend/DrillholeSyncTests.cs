namespace Ct007.Tests.FrontendTests;

/// <summary>Waits for tests: short ones pass at once, the Refresh time limit never fires.</summary>
public static class Delays
{
    public static Task Instant(TimeSpan duration, CancellationToken token) =>
        token.IsCancellationRequested ? Task.FromCanceled(token)
        : duration >= ManualRefresh.Timeout ? Task.Delay(Timeout.Infinite, token)
        : Task.CompletedTask;
}

/// <summary>Waits that end only when the test says so.</summary>
public sealed class ManualDelays
{
    private readonly List<(TimeSpan Duration, TaskCompletionSource Done)> pending = [];

    public int Started { get; private set; }

    public Task Delay(TimeSpan duration, CancellationToken token)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        token.Register(() => done.TrySetCanceled(token));
        pending.Add((duration, done));
        Started++;
        return done.Task;
    }

    public int Waiting(TimeSpan duration) => pending.Count(p => p.Duration == duration && !p.Done.Task.IsCompleted);

    public void Fire(TimeSpan duration)
    {
        foreach (var (_, done) in pending.Where(p => p.Duration == duration).ToList())
        {
            done.TrySetResult();
        }
    }
}

/// <summary>FE-SYNC: the shared drillhole list sync, the Refresh command and the toast rules.</summary>
public static class DrillholeSyncTests
{
    private static readonly TimeSpan Every = DrillholeSync.Interval;

    // Errors are collected in `logged` (never the real crash log).
    private static (DrillholeSync Sync, ApiClient Api) NewSync(StubBackend backend, string databasePath, ManualDelays? delays = null,
        List<string>? logged = null)
    {
        var api = new ApiClient(new ApiSettings("http://stub.test", TimeSpan.FromSeconds(5), TimeSpan.FromMinutes(5)), backend);
        return (new DrillholeSync(new DrillholesClient(api), new DrillholeCache(databasePath), Every, delays is null ? null : delays.Delay,
            (source, error) => logged?.Add($"{source}: {error.Message}")), api);
    }

    [Test("FE-SYNC-01", "Silent sync: first fetch at once, then one per interval; never two requests at once")]
    public static async Task Ticks()
    {
        using var folder = new TestFolder();
        var delays = new ManualDelays();
        var backend = new StubBackend();
        var (sync, api) = NewSync(backend, folder.Path("m.db"), delays);
        using var _ = api;
        using var __ = sync;

        sync.Activate("page");
        await Assert.Eventually(() => backend.Calls(DrillholesClient.Path) == 1 && delays.Waiting(Every) == 1, "first fetch at once, then a wait");
        Assert.Equal(3, sync.Catalog.Count, "list loaded");

        backend.HoldDrillholes = new TaskCompletionSource();
        delays.Fire(Every);
        await Assert.Eventually(() => backend.Calls(DrillholesClient.Path) == 2, "second fetch");
        await Assert.Remains(() => delays.Waiting(Every) == 0 && backend.Calls(DrillholesClient.Path) == 2, "no tick while the request runs", 100);

        backend.HoldDrillholes.SetResult();
        await Assert.Eventually(() => delays.Waiting(Every) == 1, "next wait after the request ended");
    }

    [Test("FE-SYNC-02", "Polling stops when no page shows the list or the window is minimised, and restarts with a fetch at once")]
    public static async Task StopsAndResumes()
    {
        using var folder = new TestFolder();
        var delays = new ManualDelays();
        var backend = new StubBackend();
        var (sync, api) = NewSync(backend, folder.Path("m.db"), delays);
        using var _ = api;
        using var __ = sync;

        sync.Activate("core");
        sync.Activate("viewer");
        await Assert.Eventually(() => backend.Calls(DrillholesClient.Path) == 1, "first fetch");
        sync.Deactivate("core");
        Assert.True(sync.IsPolling, "another page still shows the list");

        sync.SetWindowVisible(false);
        Assert.False(sync.IsPolling, "minimised: stopped");
        delays.Fire(Every);
        await Assert.Remains(() => backend.Calls(DrillholesClient.Path) == 1, "no request while minimised", 100);

        sync.SetWindowVisible(true);
        await Assert.Eventually(() => backend.Calls(DrillholesClient.Path) == 2, "restored: a fetch at once");

        sync.Deactivate("viewer");
        Assert.False(sync.IsPolling, "no page: stopped");
        delays.Fire(Every);
        await Assert.Remains(() => backend.Calls(DrillholesClient.Path) == 2, "no request in the background", 100);
    }

    [Test("FE-SYNC-03", "A failed fetch keeps the list and the saved copy; Local drillholes always stay; ListChanged only on a real change")]
    public static async Task KeepsList()
    {
        using var folder = new TestFolder();
        var db = folder.Path("m.db");
        await new DrillholeCache(db).AddLocalAsync(new DrillholeResponse("MY-1", "Mine", "2026"));
        var backend = new StubBackend();
        var (sync, api) = NewSync(backend, db);
        using var _ = api;
        using var __ = sync;
        var changes = 0;
        sync.ListChanged += () => changes++;

        await sync.LoadAsync();
        Assert.Sequence(new[] { "DH-001", "DH-002", "DH-003", "MY-1" }, sync.Catalog.All.Select(d => d.HoleId!), "server list and Local");
        Assert.True(sync.Catalog.Option("MY-1")!.IsLocal, "tagged Local");
        var afterLoad = changes;

        await sync.LoadAsync();
        Assert.Equal(afterLoad, changes, "same answer: no change raised");

        backend.Offline = true;
        await sync.LoadAsync();
        Assert.Equal(ApiStatus.Unreachable, sync.LastStatus, "failed");
        Assert.Equal(4, sync.Catalog.Count, "list kept");
        Assert.Equal(afterLoad, changes, "no change raised");
        Assert.Equal(3, (await new DrillholeCache(db).LoadAsync()).Count, "saved copy kept");

        backend.Offline = false;
        backend.DrillholesJson = """[{"holeId":"DH-001","projectCode":"North Ridge","campaign":"2024"}]""";
        await sync.LoadAsync();
        Assert.Sequence(new[] { "DH-001", "MY-1" }, sync.Catalog.All.Select(d => d.HoleId!), "server removed two; Local stays");
        Assert.Equal(afterLoad + 1, changes, "one change raised");
    }

    [Test("FE-SYNC-04", "Refresh re-reads the backend and the local database, and restarts the interval")]
    public static async Task RefreshRereads()
    {
        using var folder = new TestFolder();
        var db = folder.Path("m.db");
        var delays = new ManualDelays();
        var backend = new StubBackend();
        var (sync, api) = NewSync(backend, db, delays);
        using var _ = api;
        using var __ = sync;

        sync.Activate("page");
        await Assert.Eventually(() => delays.Waiting(Every) == 1, "first fetch done, waiting");
        var started = delays.Started;

        // Changed outside the app (another window of it, or by hand).
        await new DrillholeCache(db).AddLocalAsync(new DrillholeResponse("OUT-1", "Outside", "2026"));
        var outcome = await sync.RefreshAsync(CancellationToken.None);

        Assert.Equal(new RefreshOutcome(true, true, 4), outcome, "outcome");
        Assert.True(sync.Catalog.Find("OUT-1") is not null, "local database read again");
        Assert.Equal(2, backend.Calls(DrillholesClient.Path), "backend asked again");
        await Assert.Eventually(() => delays.Started > started && delays.Waiting(Every) == 1, "the wait restarted");

        backend.Offline = true;
        outcome = await sync.RefreshAsync(CancellationToken.None);
        Assert.Equal(new RefreshOutcome(false, true, 4), outcome, "backend down, local fine");
    }

    [Test("FE-SYNC-05", "Refresh command: spins at least 1 s, at most the time limit, one run per click burst, one toast each")]
    public static async Task RefreshCommand()
    {
        var delays = new ManualDelays();
        var toasts = new ToastService((_, token) => Task.Delay(Timeout.Infinite, token));
        var runs = 0;
        var answer = new RefreshOutcome(true, true, 24);
        TaskCompletionSource<RefreshOutcome>? hold = null;
        var refresh = new ManualRefresh(_ =>
        {
            runs++;
            return hold?.Task ?? Task.FromResult(answer);
        }, toasts, delays.Delay);

        refresh.Execute(null);
        refresh.Execute(null);
        Assert.Equal(1, runs, "a double-click runs once");
        Assert.True(refresh.IsRunning, "spinning");
        Assert.False(refresh.CanExecute(null), "disabled while spinning");
        await Assert.Remains(() => refresh.IsRunning && toasts.Items.Count == 0, "keeps spinning until 1 s passed", 50);

        delays.Fire(ManualRefresh.MinimumSpin);
        await refresh.Completion;
        Assert.False(refresh.IsRunning, "stopped");
        Assert.True(Make.Toasted(toasts, ToastKind.Success, "Data refreshed — 24 drillholes"), "success toast with the count");

        answer = new RefreshOutcome(false, true, 24);
        refresh.Execute(null);
        delays.Fire(ManualRefresh.MinimumSpin);
        await refresh.Completion;
        Assert.True(Make.Toasted(toasts, ToastKind.Warning, ManualRefresh.BackendFailedMessage), "backend failed: warning");

        answer = new RefreshOutcome(false, false, 0);
        refresh.Execute(null);
        delays.Fire(ManualRefresh.MinimumSpin);
        await refresh.Completion;
        Assert.True(Make.Toasted(toasts, ToastKind.Error, ManualRefresh.FailedMessage), "nothing loaded: error");

        // Slow: keeps spinning past 1 s until done, and gives up at the time limit.
        hold = new TaskCompletionSource<RefreshOutcome>();
        refresh.Execute(null);
        delays.Fire(ManualRefresh.MinimumSpin);
        await Assert.Remains(() => refresh.IsRunning, "spins while the work runs", 50);
        delays.Fire(ManualRefresh.Timeout);
        await refresh.Completion;
        Assert.False(refresh.IsRunning, "stopped at the time limit");
    }

    [Test("FE-SYNC-06", "Offline for many silent fetches: one disconnected toast; back online: one connected toast")]
    public static async Task OneToastPerChange()
    {
        using var folder = new TestFolder();
        var backend = new StubBackend { Offline = true };
        var (sync, api) = NewSync(backend, folder.Path("m.db"));
        using var _ = api;
        using var __ = sync;
        using var connection = new BackendConnection(api, TimeSpan.FromMinutes(5));
        using var devices = new DeviceStatusMonitor(new Ct007BluetoothCheck(DeviceSettings.Default, () => []),
            new MeasurementDatabaseCheck(folder.Path("m.db")), new GammaGuardDatabaseCheck(DeviceSettings.Default, []), TimeSpan.FromMinutes(5));
        var toasts = new ToastService((_, token) => Task.Delay(Timeout.Infinite, token));
        using var announcements = new StatusAnnouncements(connection, devices, toasts);

        for (var i = 0; i < 20; i++)
        {
            await sync.LoadAsync();
        }

        Assert.Equal(BackendState.Offline, connection.State, "sidebar Offline");
        Assert.Equal(1, toasts.Items.Count(t => t.Message == StatusAnnouncements.BackendDisconnected), "one disconnected toast");

        backend.Offline = false;

        for (var i = 0; i < 5; i++)
        {
            await sync.LoadAsync();
        }

        Assert.Equal(BackendState.Online, connection.State, "sidebar Online");
        Assert.Equal(1, toasts.Items.Count(t => t.Message == StatusAnnouncements.BackendConnected), "one connected toast");
    }

    [Test("FE-SYNC-07", "Core Information: Refresh in New mode keeps what was typed; no Retry or status text is left")]
    public static async Task CoreRefreshKeepsNewInput()
    {
        using var folder = new TestFolder();
        var db = folder.Path("m.db");
        var backend = new StubBackend();
        var form = Make.CoreForm(backend, db, new MemoryRepository(db), out _);
        await form.LoadDrillholesAsync();
        form.SwitchMode(toNew: true);
        form.NewDrillholeId = "NEW-9";

        form.RefreshCommand.Execute(null);
        await form.RefreshCommand.Completion;

        Assert.Equal("NEW-9", form.NewDrillholeId, "typed ID kept");
        Assert.True(form.IsNewMode, "still New");
        Assert.True(Make.Toasted(form.Toasts, ToastKind.Success, "Data refreshed — 3 drillholes"), "success toast");
        Assert.Equal(2, backend.Calls(DrillholesClient.Path), "the list was fetched again");
        Assert.True(typeof(CoreInformationViewModel).GetProperty("DrillholesMessage") is null, "no inline list message");
    }

    [Test("FE-SYNC-08", "A failing ListChanged subscriber does not stop the silent sync")]
    public static async Task SurvivesSubscriberError()
    {
        using var folder = new TestFolder();
        var delays = new ManualDelays();
        var backend = new StubBackend();
        var logged = new List<string>();
        var (sync, api) = NewSync(backend, folder.Path("m.db"), delays, logged);
        using var _ = api;
        using var __ = sync;
        var calls = 0;
        sync.ListChanged += () =>
        {
            if (++calls == 1)
            {
                throw new InvalidOperationException("subscriber bug");
            }
        };

        sync.Activate("page");
        await Assert.Eventually(() => delays.Waiting(Every) == 1, "still polling after the subscriber threw");
        Assert.Equal(3, sync.Catalog.Count, "list loaded");

        backend.DrillholesJson = """[{"holeId":"DH-001","projectCode":"North Ridge","campaign":"2024"}]""";
        delays.Fire(Every);
        await Assert.Eventually(() => sync.Catalog.Count == 1, "next tick still updates the list");
        Assert.Sequence(new[] { "Drillhole list changed: subscriber bug" }, logged, "the error was logged once");
    }

    [Test("FE-SYNC-09", "An unchanged backend answer does not rewrite the saved copy")]
    public static async Task UnchangedListNotSaved()
    {
        using var folder = new TestFolder();
        var db = folder.Path("m.db");
        var backend = new StubBackend();
        var (sync, api) = NewSync(backend, db);
        using var _ = api;
        using var __ = sync;

        await sync.LoadAsync();
        Assert.Equal(3, (await new DrillholeCache(db).LoadAsync()).Count, "first answer saved");

        // Marks the saved copy: a rewrite would restore the three drillholes.
        await new DrillholeCache(db).ReplaceAsync([new DrillholeResponse("MARK", null, null)]);
        await sync.LoadAsync();
        Assert.Equal("MARK", (await new DrillholeCache(db).LoadAsync()).Single().HoleId, "same answer: not written again");

        backend.DrillholesJson = """[{"holeId":"DH-009","projectCode":"North Ridge","campaign":"2024"}]""";
        await sync.LoadAsync();
        Assert.Equal("DH-009", (await new DrillholeCache(db).LoadAsync()).Single().HoleId, "changed answer: saved");
    }

    [Test("FE-SYNC-10", "A drillhole created during a silent fetch is listed when AddLocalAsync returns, and stays listed")]
    public static async Task AddDuringFetch()
    {
        using var folder = new TestFolder();
        var backend = new StubBackend();
        var (sync, api) = NewSync(backend, folder.Path("m.db"));
        using var _ = api;
        using var __ = sync;
        await sync.LoadAsync();

        for (var i = 0; i < 10; i++)
        {
            backend.DrillholesJson = $$"""[{"holeId":"DH-{{i}}","projectCode":"North Ridge","campaign":"2024"}]""";
            var fetch = sync.LoadAsync();
            await sync.AddLocalAsync(new DrillholeResponse($"MY-{i}", "Mine", "2026"));
            Assert.True(sync.Catalog.Option($"MY-{i}") is not null, $"MY-{i} listed when AddLocalAsync returns");
            await fetch;
            Assert.True(sync.Catalog.Option($"MY-{i}") is not null, $"MY-{i} still listed after the fetch");
            Assert.True(sync.Catalog.Option($"DH-{i}") is not null, $"DH-{i} from the fetch listed");
        }
    }

    [Test("FE-SYNC-11", "Offline: the wait doubles after each failed fetch up to 10 intervals; a successful fetch resets it")]
    public static async Task BacksOffWhileOffline()
    {
        using var folder = new TestFolder();
        var delays = new ManualDelays();
        var backend = new StubBackend { Offline = true };
        var (sync, api) = NewSync(backend, folder.Path("m.db"), delays);
        using var _ = api;
        using var __ = sync;

        sync.Activate("page");

        foreach (var factor in new[] { 2, 4, 8, 10 })
        {
            var wait = Every * factor;
            await Assert.Eventually(() => delays.Waiting(wait) == 1, $"waits {wait.TotalSeconds} s");
            delays.Fire(wait);
        }

        await Assert.Eventually(() => delays.Waiting(Every * 10) == 1, "capped at 10 intervals");
        backend.Offline = false;
        delays.Fire(Every * 10);
        await Assert.Eventually(() => sync.LastStatus == ApiStatus.Ok, "back online");
        await Assert.Eventually(() => delays.Waiting(Every) == 1, "normal interval again");

        // Offline again, then the sidebar sees the backend first: the long wait ends with a fetch at once.
        backend.Offline = true;
        delays.Fire(Every);
        await Assert.Eventually(() => delays.Waiting(Every * 2) == 1, "backed off again");
        var calls = backend.Calls(DrillholesClient.Path);
        backend.Offline = false;
        sync.BackendCameOnline();
        await Assert.Eventually(() => backend.Calls(DrillholesClient.Path) == calls + 1, "Online: fetched at once");
        await Assert.Eventually(() => delays.Waiting(Every) == 1 && delays.Waiting(Every * 2) == 0, "then the normal interval");
    }

    [Test("FE-TOAST-01", "Toasts: at most 3, newest on top, no duplicates; 3 s success/info, 5 s warning, 6 s error")]
    public static void ToastRules()
    {
        var toasts = new ToastService((_, token) => Task.Delay(Timeout.Infinite, token));
        toasts.Success("a");
        toasts.Warning("b");
        toasts.Error("c");
        toasts.Information("d");
        Assert.Sequence(new[] { "d", "c", "b" }, toasts.Items.Select(t => t.Message), "newest first, oldest dropped");

        toasts.Warning("b");
        Assert.Sequence(new[] { "b", "d", "c" }, toasts.Items.Select(t => t.Message), "a repeat moves up instead of stacking");

        Assert.Equal(TimeSpan.FromSeconds(3), ToastService.DurationOf(ToastKind.Success), "success");
        Assert.Equal(TimeSpan.FromSeconds(3), ToastService.DurationOf(ToastKind.Information), "info");
        Assert.Equal(TimeSpan.FromSeconds(5), ToastService.DurationOf(ToastKind.Warning), "warning");
        Assert.Equal(TimeSpan.FromSeconds(6), ToastService.DurationOf(ToastKind.Error), "error");
    }
}
