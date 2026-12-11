using Frontend.Api.Measurements;
using Frontend.Pages.DataViewer;

namespace Ct007.Tests.FrontendTests;

/// <summary>
/// FE-DV: the Data Viewer page. The dropdown is the shared drillhole list (DrillholeSync); picking a drillhole loads that
/// one drillhole's uploaded data; problems are only toasts.
/// </summary>
public static class DataViewerTests
{
    private const string Drillholes = """
        [{"holeId":"GTZO_0042_1","projectCode":"Gurvan","campaign":"2026"},
         {"holeId":"KHAN_0007_2","projectCode":"Khan","campaign":"2025"},
         {"holeId":"NONE_0001","projectCode":"Empty","campaign":"2025"}]
        """;

    private const string Summary = """
        {"holeId":"GTZO_0042_1","projectCode":"Gurvan","campaign":"2026","uploadCount":2,"recordCount":3,"lastUploadedAt":"2026-11-10T09:30:00+08:00",
         "operator":"DOMAIN\\op","notes":"Core box 3 wet"}
        """;

    // Deliberately out of depth order, and one row without device values.
    private const string Records = """
        [{"sessionId":"8c4e0000-0000-0000-0000-000000000002","captureNumber":1,"startTime":"2026-11-10T09:00:10+08:00","endTime":"2026-11-10T09:00:15+08:00",
          "sampleCount":5,"depthFrom":0.250,"depthTo":0.500,"tsMs":1792115769651,"count0":140.25,"count0Raw":141,"hdm":null,"hdmRaw":null,"doseRate":0.12,
          "uploadId":8,"operator":"DOMAIN\\op","uploadedAt":"2026-11-10T09:30:00+08:00"},
         {"sessionId":"8c4e0000-0000-0000-0000-000000000001","captureNumber":1,"startTime":"2026-11-09T10:00:00+08:00","endTime":"2026-11-09T10:00:05+08:00",
          "sampleCount":5,"depthFrom":0.000,"depthTo":0.250,"tsMs":null,"count0":null,"count0Raw":null,"hdm":null,"hdmRaw":null,"doseRate":null,
          "uploadId":7,"operator":"DOMAIN\\op","uploadedAt":"2026-11-09T11:00:00+08:00"},
         {"sessionId":"8c4e0000-0000-0000-0000-000000000002","captureNumber":2,"startTime":"2026-11-10T09:00:20+08:00","endTime":"2026-11-10T09:00:25+08:00",
          "sampleCount":4,"depthFrom":0.500,"depthTo":0.750,"tsMs":1792115779651,"count0":162.5,"count0Raw":163,"hdm":1.2,"hdmRaw":1.3,"doseRate":0.14,
          "uploadId":8,"operator":"DOMAIN\\op","uploadedAt":"2026-11-10T09:30:00+08:00"}]
        """;

    private static DataViewerViewModel Viewer(ViewerStub stub, ToastService? toasts = null) =>
        new(stub.Client, stub.Sync, toasts, Delays.Instant);

    private static DrillholeOption Option(DataViewerViewModel vm, string id) => vm.DrillholeOptions.Single(o => o.HoleId == id);

    [Test("FE-DV-01", "Picking a drillhole loads only its data: depth-ordered rows, Project/Campaign/Operator/Notes")]
    public static async Task RowsInDepthOrder()
    {
        using var stub = new ViewerStub();
        var vm = Viewer(stub);

        await vm.LoadAsync();
        Assert.Sequence(new[] { "GTZO_0042_1", "KHAN_0007_2", "NONE_0001" }, vm.DrillholeOptions.Select(d => d.HoleId), "every drillhole listed");
        Assert.Equal(0, stub.Calls(UploadedMeasurementsClient.DrillholesPath), "no uploaded data in the list call");
        Assert.Equal(DataViewerViewModel.PickText, vm.EmptyText, "nothing picked yet");

        vm.PickedDrillhole = Option(vm, "GTZO_0042_1");
        await Assert.Eventually(() => vm.Results.Count == 3, "records load");

        Assert.Equal("drillhole=GTZO_0042_1", stub.LastQuery, "drillhole sent");
        Assert.Sequence(new[] { 1, 2, 3 }, vm.Results.Select(r => r.Number), "numbered from 1");
        Assert.Sequence(new long?[] { 0, 250, 500 }, vm.Results.Select(r => r.FromMm), "depth order");
        Assert.Sequence(new long?[] { 250, 250, 250 }, vm.Results.Select(r => r.StepMm), "step");
        Assert.Equal(null, vm.Results[0].Reading.Count0, "missing CPS stays empty");
        Assert.Near(140.25, vm.Results[1].Reading.Count0!.Value, 1e-9, "CPS");
        Assert.Equal("Gurvan", vm.Project, "project");
        Assert.Equal("2026", vm.Campaign, "campaign");
        Assert.Equal("DOMAIN\\op", vm.Operator, "operator of the latest upload");
        Assert.Equal("Core box 3 wet", vm.Notes, "notes of the latest upload");
        Assert.Contains("2 uploads · 3 rows", vm.Summary, "summary");
    }

    [Test("FE-DV-02", "Search filters the drillholes; typing keeps the shown table")]
    public static async Task SearchKeepsTable()
    {
        using var stub = new ViewerStub();
        var vm = Viewer(stub);
        await vm.LoadAsync();
        vm.PickedDrillhole = Option(vm, "GTZO_0042_1");
        await Assert.Eventually(() => vm.Results.Count == 3, "records load");

        vm.DrillholeSearch = "khan";
        Assert.Sequence(new[] { "KHAN_0007_2" }, vm.DrillholeOptions.Select(d => d.HoleId), "case-insensitive filter");
        vm.PickedDrillhole = null;
        Assert.Equal(3, vm.Results.Count, "table kept while typing");
        Assert.Equal("GTZO_0042_1", vm.ShownHoleId, "shown drillhole kept");
    }

    [Test("FE-DV-03", "No uploads: empty table with the neutral text; a failed load: one error toast naming the drillhole; an older backend: rows only")]
    public static async Task States()
    {
        using var stub = new ViewerStub();
        var toasts = new ToastService((_, token) => Task.Delay(Timeout.Infinite, token));
        var vm = Viewer(stub, toasts);
        await vm.LoadAsync();

        vm.PickedDrillhole = Option(vm, "NONE_0001");
        await Assert.Eventually(() => !vm.IsLoading, "loaded");
        Assert.Equal(0, vm.Results.Count, "no rows");
        Assert.Equal(DataViewerViewModel.NoDataText, vm.EmptyText, "neutral placeholder");
        Assert.Equal("Empty", vm.Project, "project from the list");
        Assert.Equal(0, toasts.Items.Count, "no uploads is not an error");

        stub.FailDetail = true;
        vm.PickedDrillhole = Option(vm, "KHAN_0007_2");
        await Assert.Eventually(() => toasts.Items.Count == 1, "error toast");
        Assert.Equal(ToastKind.Error, toasts.Items[0].Kind, "error");
        Assert.Equal("Couldn't load measurements for KHAN_0007_2.", toasts.Items[0].Message, "names the drillhole");

        stub.FailDetail = false;
        stub.LegacyBackend = true;
        vm.PickedDrillhole = Option(vm, "GTZO_0042_1");
        await Assert.Eventually(() => vm.Results.Count == 3, "rows from the records endpoint");
        Assert.Equal("DOMAIN\\op", vm.Operator, "operator from the newest row");
        Assert.Equal("", vm.Notes, "no notes from an older backend");
        Assert.Equal("Gurvan", vm.Project, "project from the list");
    }

    [Test("FE-DV-04", "Data Viewer page renders the Measurement table without the Delete column, the Refresh button, no status text and no binding errors")]
    public static async Task PageRenders()
    {
        Wpf.EnsureResources();
        using var stub = new ViewerStub();
        var vm = Viewer(stub);
        await vm.LoadAsync();
        vm.PickedDrillhole = Option(vm, "GTZO_0042_1");
        await Assert.Eventually(() => vm.Results.Count == 3, "records load");

        var page = new DataViewerPage { DataContext = vm };
        var errors = await Wpf.Render(page, "data-viewer");
        Assert.Sequence(Array.Empty<string>(), errors, "binding errors");

        var grid = Find<MeasurementGrid>(page)!;
        Assert.False(grid.ShowDelete, "read-only");
        Assert.Equal(System.Windows.Visibility.Collapsed, Find<System.Windows.Controls.DataGrid>(grid)!.Columns[^1].Visibility, "Delete column hidden");
        Assert.True(new MeasurementGrid().ShowDelete, "shown by default");
        Assert.True(Find<Frontend.Shared.Controls.RefreshButton>(page) is not null, "shared Refresh button");
    }

    [Test("FE-DV-05", "Switching drillholes quickly: each pick cancels the one loading and an older answer never shows")]
    public static async Task FastSwitching()
    {
        using var stub = new ViewerStub();
        var vm = Viewer(stub);
        await vm.LoadAsync();
        var (a, b) = (Option(vm, "GTZO_0042_1"), Option(vm, "KHAN_0007_2"));
        stub.HoldDetails = true;

        vm.PickedDrillhole = a;
        vm.PickedDrillhole = b;
        await Assert.Eventually(() => stub.Held.Count == 2, "two requests");
        Assert.True(stub.Held[0].Token.IsCancellationRequested, "the first pick's request is cancelled");
        Assert.Equal(DataViewerViewModel.LoadingText, vm.EmptyText, "table shows loading");

        stub.Release(0); // late answer for A: ignored
        await Task.Delay(50);
        Assert.Equal(0, vm.Results.Count, "A's rows never shown");

        stub.Release(1);
        await Assert.Eventually(() => vm.ShownHoleId == b.HoleId && !vm.IsLoading, "last pick shown");
        Assert.Equal("Khan", vm.Project, "B's project");
    }

    [Test("FE-DV-06", "The silent list sync updates the dropdown but never reloads the table or resets an unchanged list")]
    public static async Task SyncLeavesTable()
    {
        using var stub = new ViewerStub();
        var vm = Viewer(stub);
        await vm.LoadAsync();
        vm.PickedDrillhole = Option(vm, "GTZO_0042_1");
        await Assert.Eventually(() => vm.Results.Count == 3, "records load");
        var detailCalls = stub.Calls(UploadedMeasurementsClient.DrillholePath);

        var changes = 0;
        vm.DrillholeOptions.CollectionChanged += (_, _) => changes++;
        await stub.Sync.LoadAsync();
        Assert.Equal(0, changes, "same list: no change at all");

        stub.DrillholesJson = Drillholes.Replace("]", """,{"holeId":"NEW_0001","projectCode":"P","campaign":"2026"}]""");
        await stub.Sync.LoadAsync();
        Assert.True(vm.DrillholeOptions.Any(o => o.HoleId == "NEW_0001"), "new drillhole listed");
        Assert.Equal(1, changes, "one insert, no reset");
        Assert.True(ReferenceEquals(vm.PickedDrillhole, Option(vm, "GTZO_0042_1")), "pick kept");
        Assert.Equal(detailCalls, stub.Calls(UploadedMeasurementsClient.DrillholePath), "table not reloaded");
        Assert.Equal(3, vm.Results.Count, "rows kept");
    }

    [Test("FE-DV-07", "Refresh: only on click, list + local + measurements again, one success toast with the count; backend down: warning")]
    public static async Task RefreshToast()
    {
        using var stub = new ViewerStub();
        var toasts = new ToastService((_, token) => Task.Delay(Timeout.Infinite, token));
        var vm = Viewer(stub, toasts);
        vm.OnShown();
        await Assert.Eventually(() => vm.DrillholeOptions.Count == 3, "page opened");
        vm.PickedDrillhole = Option(vm, "GTZO_0042_1");
        await Assert.Eventually(() => vm.Results.Count == 3 && !vm.IsLoading, "records load");
        Assert.Equal(0, toasts.Items.Count, "no toast when the page loads by itself");
        var (lists, details) = (stub.Calls(DrillholesClient.Path), stub.Calls(UploadedMeasurementsClient.DrillholePath));

        vm.RefreshCommand.Execute(null);
        vm.RefreshCommand.Execute(null); // double-click
        await vm.RefreshCommand.Completion;
        Assert.Equal(lists + 1, stub.Calls(DrillholesClient.Path), "one list request");
        Assert.Equal(details + 1, stub.Calls(UploadedMeasurementsClient.DrillholePath), "one measurement request");
        Assert.Equal(1, toasts.Items.Count, "one toast");
        Assert.True(Make.Toasted(toasts, ToastKind.Success, "Data refreshed — 3 drillholes"), "success with the count");

        stub.Offline = true;
        vm.RefreshCommand.Execute(null);
        await vm.RefreshCommand.Completion;
        Assert.True(Make.Toasted(toasts, ToastKind.Warning, ManualRefresh.BackendFailedMessage), "backend down: warning");
        Assert.Equal(3, vm.DrillholeOptions.Count, "list kept");
        Assert.Equal(3, vm.Results.Count, "rows kept");
        vm.OnHidden();
    }

    [Test("FE-DV-08", "Opening the page starts the silent sync at once; leaving it stops it")]
    public static async Task PollingFollowsPage()
    {
        using var stub = new ViewerStub();
        var vm = Viewer(stub);

        vm.OnShown();
        Assert.True(stub.Sync.IsPolling, "polling while shown");
        await Assert.Eventually(() => stub.Calls(DrillholesClient.Path) == 1, "first fetch at once");

        vm.OnHidden();
        Assert.False(stub.Sync.IsPolling, "stopped when hidden");
    }

    private static T? Find<T>(System.Windows.DependencyObject root) where T : System.Windows.DependencyObject
    {
        if (root is T found)
        {
            return found;
        }

        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            if (Find<T>(System.Windows.Media.VisualTreeHelper.GetChild(root, i)) is { } result)
            {
                return result;
            }
        }

        return null;
    }

    private static HttpResponseMessage Json(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    /// <summary>The backend for the Data Viewer: the drillhole list, one drillhole's data, and its rows (older endpoint).</summary>
    private sealed class ViewerStub : HttpMessageHandler
    {
        private readonly ApiClient api;
        private readonly TestFolder folder = new();
        private readonly List<string> requests = [];

        public ViewerStub()
        {
            api = new ApiClient(new ApiSettings("http://stub.test", TimeSpan.FromSeconds(5), TimeSpan.FromMinutes(5)), this);
            Client = new UploadedMeasurementsClient(api);
            Sync = new DrillholeSync(new DrillholesClient(api), new DrillholeCache(folder.Path("m.db")), TimeSpan.FromMinutes(5));
        }

        public UploadedMeasurementsClient Client { get; }

        public DrillholeSync Sync { get; }

        public string DrillholesJson { get; set; } = Drillholes;

        public volatile bool Offline;

        /// <summary>The one-drillhole endpoint answers 503.</summary>
        public bool FailDetail { get; set; }

        /// <summary>A backend without the one-drillhole endpoint (404): the rows come from the records endpoint.</summary>
        public bool LegacyBackend { get; set; }

        public string? LastQuery { get; private set; }

        /// <summary>One-drillhole requests wait in <see cref="Held"/> until released (or cancelled).</summary>
        public bool HoldDetails { get; set; }

        public List<(string Query, CancellationToken Token, TaskCompletionSource<HttpResponseMessage> Answer)> Held { get; } = [];

        public int Calls(string path) { lock (requests) return requests.Count(r => r == path); }

        public void Release(int index) => Held[index].Answer.TrySetResult(Json(Detail(Held[index].Query)));

        private static string Detail(string query) => query switch
        {
            "drillhole=GTZO_0042_1" => $$"""{"summary":{{Summary}},"records":{{Records}}}""",
            "drillhole=KHAN_0007_2" => $$"""{"summary":null,"records":{{Records}}}""",
            _ => """{"summary":null,"records":[]}"""
        };

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            lock (requests) requests.Add(path);
            await Task.Yield();

            if (Offline)
            {
                throw new HttpRequestException("refused");
            }

            var query = Uri.UnescapeDataString(request.RequestUri.Query.TrimStart('?'));

            if (path == DrillholesClient.Path)
            {
                return Json(DrillholesJson);
            }

            if (path == UploadedMeasurementsClient.DrillholePath)
            {
                LastQuery = query;

                if (LegacyBackend)
                {
                    return new HttpResponseMessage(HttpStatusCode.NotFound);
                }

                if (FailDetail)
                {
                    return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
                }

                if (HoldDetails)
                {
                    var answer = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
                    cancellationToken.Register(() => answer.TrySetCanceled(cancellationToken));
                    lock (Held)
                    {
                        Held.Add((query, cancellationToken, answer));
                    }

                    return await answer.Task;
                }

                return Json(Detail(query));
            }

            if (path == UploadedMeasurementsClient.RecordsPath)
            {
                LastQuery = query;
                return Json(Records);
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Sync.Dispose();
                api.Dispose();
                folder.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}

/// <summary>FE-LOG: the crash log.</summary>
public static class CrashLogTests
{
    [Test("FE-LOG-01", "Unhandled exceptions are appended to Logs/crash-yyyyMMdd.log; a folder that cannot be written returns null")]
    public static void WritesCrashLog()
    {
        using var folder = new TestFolder();
        var logs = folder.Path("Logs");
        var day = new DateTime(2026, 11, 18, 9, 30, 0);

        var path = CrashLog.Write("UI thread", new InvalidOperationException("first"), logs, day);
        CrashLog.Write("Unobserved task", new InvalidOperationException("second"), logs, day);

        Assert.Equal(Path.Combine(logs, "crash-20261118.log"), path, "one file per day");
        var text = File.ReadAllText(path!);
        Assert.Contains("2026-11-18 09:30:00.000  UI thread", text, "time and source");
        Assert.Contains("InvalidOperationException: first", text, "first exception");
        Assert.Contains("second", text, "appended, not overwritten");

        File.WriteAllText(folder.Path("file"), "");
        Assert.Equal(null, CrashLog.Write("UI thread", new Exception("x"), folder.Path("file")), "a file where the folder should be: nothing written, no throw");
    }
}
