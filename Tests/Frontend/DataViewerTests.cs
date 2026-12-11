using System.Windows;
using System.Windows.Controls;
using Frontend.Api.Measurements;
using Frontend.Pages.DataViewer;

namespace Ct007.Tests.FrontendTests;

/// <summary>
/// FE-DV: the Data Viewer page. The dropdown lists only drillholes with uploaded data (UploadedDrillholeList, newest
/// upload first, every 5 s while the page is open); picking a drillhole loads that one drillhole's uploaded data;
/// problems are only toasts.
/// </summary>
public static class DataViewerTests
{
    private static readonly TimeSpan Every = UploadedDrillholeList.Interval;

    // The full drillhole list (Core Information): NONE_0001 has no uploads.
    private const string Drillholes = """
        [{"holeId":"GTZO_0042_1","projectCode":"Gurvan","campaign":"2026"},
         {"holeId":"KHAN_0007_2","projectCode":"Khan","campaign":"2025"},
         {"holeId":"NONE_0001","projectCode":"Empty","campaign":"2025"}]
        """;

    // Drillholes with uploads, in the backend's Hole ID order; GTZO_0042_1 has the newest upload.
    private const string Uploaded = """
        [{"holeId":"GTZO_0042_1","projectCode":"Gurvan","campaign":"2026","uploadCount":2,"recordCount":3,"lastUploadedAt":"2026-11-10T09:30:00+08:00"},
         {"holeId":"KHAN_0007_2","projectCode":"Khan","campaign":"2025","uploadCount":1,"recordCount":3,"lastUploadedAt":"2026-11-08T10:00:00+08:00"}]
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
        new(stub.Client, stub.List, toasts, Delays.Instant);

    private static ToastService QuietToasts() => new((_, token) => Task.Delay(Timeout.Infinite, token));

    private static UploadedDrillholeOption Option(DataViewerViewModel vm, string id) => vm.DrillholeOptions.Single(o => o.HoleId == id);

    private static string Entry(string id, string project, int rows, string uploadedAt) =>
        $$"""{"holeId":"{{id}}","projectCode":"{{project}}","campaign":"2026","uploadCount":1,"recordCount":{{rows}},"lastUploadedAt":"{{uploadedAt}}"}""";

    [Test("FE-DV-01", "The list holds only drillholes with uploads, newest upload first, with row counts; no rows until a pick, which loads only that drillhole")]
    public static async Task RowsInDepthOrder()
    {
        using var stub = new ViewerStub { UploadedJson = Uploaded.Replace("2026-11-10T09:30", "2026-11-07T09:30") };
        var vm = Viewer(stub);

        await vm.LoadAsync();
        Assert.Sequence(new[] { "KHAN_0007_2", "GTZO_0042_1" }, vm.DrillholeOptions.Select(d => d.HoleId), "newest upload first");
        Assert.Equal("3 rows", vm.DrillholeOptions[0].RowsText, "row count");
        Assert.Equal("Khan · 2025", vm.DrillholeOptions[0].Details, "project and campaign");
        Assert.Equal(0, stub.Calls(DrillholesClient.Path), "the full drillhole list is not asked for");
        Assert.Equal(0, stub.Calls(UploadedMeasurementsClient.DrillholePath), "no rows before a pick");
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

    [Test("FE-DV-03", "A listed drillhole without rows: neutral text; a failed load: one error toast naming the drillhole; an older backend: rows only")]
    public static async Task States()
    {
        using var stub = new ViewerStub { UploadedJson = Uploaded.Replace("]", "," + Entry("NONE_0001", "Empty", 1, "2026-11-01T08:00:00+08:00") + "]") };
        var toasts = QuietToasts();
        var vm = Viewer(stub, toasts);
        await vm.LoadAsync();

        vm.PickedDrillhole = Option(vm, "NONE_0001");
        await Assert.Eventually(() => !vm.IsLoading, "loaded");
        Assert.Equal(0, vm.Results.Count, "no rows");
        Assert.Equal(DataViewerViewModel.NoDataText, vm.EmptyText, "neutral placeholder");
        Assert.Equal("Empty", vm.Project, "project from the list");
        Assert.Equal(0, toasts.Items.Count, "no rows is not an error");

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
        Assert.Equal(Visibility.Collapsed, Find<DataGrid>(grid)!.Columns[^1].Visibility, "Delete column hidden");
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

    [Test("FE-DV-06", "The 5 s tick updates the dropdown only: an unchanged list changes nothing, a new drillhole is one insert, the pick and the table stay")]
    public static async Task SyncLeavesTable()
    {
        using var stub = new ViewerStub();
        var toasts = QuietToasts();
        var vm = Viewer(stub, toasts);
        vm.OnShown();
        await Assert.Eventually(() => vm.DrillholeOptions.Count == 2 && stub.Delays.Waiting(Every) == 1, "first fetch at once, then a wait");
        vm.PickedDrillhole = Option(vm, "GTZO_0042_1");
        await Assert.Eventually(() => vm.Results.Count == 3, "records load");
        var detailCalls = stub.Calls(UploadedMeasurementsClient.DrillholePath);

        var changes = 0;
        vm.DrillholeOptions.CollectionChanged += (_, _) => changes++;
        stub.Delays.Fire(Every);
        await Assert.Eventually(() => stub.Calls(UploadedMeasurementsClient.DrillholesPath) == 2 && stub.Delays.Waiting(Every) == 1, "second tick");
        Assert.Equal(0, changes, "same list: no change at all");

        stub.UploadedJson = Uploaded.Replace("]", "," + Entry("NEW_0001", "P", 4, "2026-11-01T08:00:00+08:00") + "]");
        stub.Delays.Fire(Every);
        await Assert.Eventually(() => vm.DrillholeOptions.Any(o => o.HoleId == "NEW_0001"), "new drillhole listed");
        Assert.Equal(1, changes, "one insert, no reset");
        Assert.True(ReferenceEquals(vm.PickedDrillhole, Option(vm, "GTZO_0042_1")), "pick kept");
        Assert.Equal(detailCalls, stub.Calls(UploadedMeasurementsClient.DrillholePath), "table not reloaded");
        Assert.Equal(3, vm.Results.Count, "rows kept");
        Assert.Equal(0, toasts.Items.Count, "silent");
        vm.OnHidden();
    }

    [Test("FE-DV-07", "Refresh: only on click, list + measurements again, one success toast with the count of drillholes with data; backend down: error, list and rows kept")]
    public static async Task RefreshToast()
    {
        using var stub = new ViewerStub();
        var toasts = QuietToasts();
        var vm = Viewer(stub, toasts);
        vm.OnShown();
        await Assert.Eventually(() => vm.DrillholeOptions.Count == 2 && stub.Delays.Waiting(Every) == 1, "page opened");
        vm.PickedDrillhole = Option(vm, "GTZO_0042_1");
        await Assert.Eventually(() => vm.Results.Count == 3 && !vm.IsLoading, "records load");
        Assert.Equal(0, toasts.Items.Count, "no toast when the page loads by itself");
        var (lists, details, waits) = (stub.Calls(UploadedMeasurementsClient.DrillholesPath), stub.Calls(UploadedMeasurementsClient.DrillholePath), stub.Delays.Started);

        stub.UploadedJson = Uploaded.Replace("]", "," + Entry("B_0001", "B", 2, "2026-12-01T08:00:00+08:00") + "]");
        vm.RefreshCommand.Execute(null);
        vm.RefreshCommand.Execute(null); // double-click
        await vm.RefreshCommand.Completion;
        Assert.Equal(lists + 1, stub.Calls(UploadedMeasurementsClient.DrillholesPath), "one list request");
        Assert.Equal(details + 1, stub.Calls(UploadedMeasurementsClient.DrillholePath), "one measurement request");
        Assert.Equal("B_0001", vm.DrillholeOptions[0].HoleId, "new drillhole at once, on top");
        Assert.Equal(1, toasts.Items.Count, "one toast");
        Assert.True(Make.Toasted(toasts, ToastKind.Success, "Data refreshed — 3 drillholes with data"), "success with the count");
        await Assert.Eventually(() => stub.Delays.Started > waits && stub.Delays.Waiting(Every) == 1, "the 5 s wait restarted");
        Assert.Equal(0, stub.Calls(DrillholesClient.Path), "the full drillhole list is not asked for");

        stub.Offline = true;
        vm.RefreshCommand.Execute(null);
        await vm.RefreshCommand.Completion;
        Assert.True(Make.Toasted(toasts, ToastKind.Error, ManualRefresh.FailedMessage), "backend down: error");
        Assert.Equal(3, vm.DrillholeOptions.Count, "list kept");
        Assert.Equal(3, vm.Results.Count, "rows kept");
        vm.OnHidden();
    }

    [Test("FE-DV-08", "Polling: at once on opening, stops when the page is left or the window minimised, fetches at once when back")]
    public static async Task PollingFollowsPage()
    {
        using var stub = new ViewerStub();
        var vm = Viewer(stub);
        int Lists() => stub.Calls(UploadedMeasurementsClient.DrillholesPath);

        vm.OnShown();
        Assert.True(stub.List.IsPolling, "polling while shown");
        await Assert.Eventually(() => Lists() == 1 && stub.Delays.Waiting(Every) == 1, "first fetch at once");

        vm.SetWindowVisible(false);
        Assert.False(stub.List.IsPolling, "stopped while minimised");
        stub.Delays.Fire(Every);
        await Assert.Remains(() => Lists() == 1, "no fetch while minimised", 100);

        vm.SetWindowVisible(true);
        await Assert.Eventually(() => Lists() == 2, "fetch at once when the window is back");

        vm.OnHidden();
        Assert.False(stub.List.IsPolling, "stopped when the page is left");
        stub.Delays.Fire(Every);
        await Assert.Remains(() => Lists() == 2, "no fetch while the page is left", 100);

        vm.OnShown();
        await Assert.Eventually(() => Lists() == 3, "fetch at once when the page is back");
        vm.OnHidden();
    }

    [Test("FE-DV-09", "Backend A, B, C with uploads for A and C: Data Viewer lists A and C; Core Information still lists A, B, C and Local")]
    public static async Task OnlyDrillholesWithData()
    {
        using var stub = new ViewerStub
        {
            DrillholesJson = """[{"holeId":"A","projectCode":"P","campaign":"1"},{"holeId":"B","projectCode":"P","campaign":"1"},{"holeId":"C","projectCode":"P","campaign":"1"}]""",
            UploadedJson = "[" + Entry("A", "P", 5, "2026-11-01T08:00:00+08:00") + "," + Entry("C", "P", 7, "2026-11-02T08:00:00+08:00") + "]"
        };
        var vm = Viewer(stub);
        await stub.Core.AddLocalAsync(new DrillholeResponse("MINE-1", "Mine", "2026"));

        await vm.LoadAsync();
        await stub.Core.LoadAsync();
        Assert.Sequence(new[] { "C", "A" }, vm.DrillholeOptions.Select(o => o.HoleId), "only drillholes with data, newest first");
        Assert.Sequence(new[] { "A", "B", "C", "MINE-1" }, stub.Core.Catalog.All.Select(d => d.HoleId).OrderBy(id => id, StringComparer.Ordinal),
            "Core Information: every drillhole and the Local one");
    }

    [Test("FE-DV-10", "A first upload appears after one tick without a toast; a tick or a Refresh never sends a second list request while one runs")]
    public static async Task NewUploadAppears()
    {
        using var stub = new ViewerStub();
        var toasts = QuietToasts();
        var vm = Viewer(stub, toasts);
        vm.OnShown();
        await Assert.Eventually(() => vm.DrillholeOptions.Count == 2 && stub.Delays.Waiting(Every) == 1, "page opened");

        stub.UploadedJson = Uploaded.Replace("]", "," + Entry("B_0001", "B", 2, "2026-12-01T08:00:00+08:00") + "]");
        stub.Delays.Fire(Every);
        await Assert.Eventually(() => vm.DrillholeOptions.Count == 3, "B listed after one tick");
        Assert.Equal("B_0001", vm.DrillholeOptions[0].HoleId, "newest upload on top");
        Assert.Equal(0, toasts.Items.Count, "no toast");

        stub.HoldLists = true;
        await Assert.Eventually(() => stub.Delays.Waiting(Every) == 1, "waiting");
        stub.Delays.Fire(Every);
        await Assert.Eventually(() => stub.HeldLists.Count == 1, "tick request held");
        stub.Delays.Fire(Every);
        vm.RefreshCommand.Execute(null);
        await Assert.Remains(() => stub.HeldLists.Count == 1, "no second request (tick or Refresh) while one runs", 150);
        Assert.Equal(1, stub.MaxListsInFlight, "never two list requests at once");

        stub.ReleaseLists();
        await vm.RefreshCommand.Completion;
        Assert.True(Make.Toasted(toasts, ToastKind.Success, DataViewerViewModel.SuccessMessage(3)), "the Refresh reports the joined answer");
        vm.OnHidden();
    }

    [Test("FE-DV-11", "Rendered page: a tick that moves the open dropdown's pick to the top keeps it open, keeps the pick and the typed text, and does not reload the table")]
    public static async Task TickKeepsOpenDropdown()
    {
        Wpf.EnsureResources();
        using var stub = new ViewerStub
        {
            UploadedJson = "[" + Entry("GTZO_0042_1", "Gurvan", 3, "2026-11-01T08:00:00+08:00") + "," + Entry("KHAN_0007_2", "Khan", 3, "2026-11-05T08:00:00+08:00") + "]"
        };
        var vm = Viewer(stub);
        var page = new DataViewerPage { DataContext = vm };
        var window = new Window
        {
            Content = page, Style = (Style)Application.Current.FindResource("AppWindow"), Width = 1100, Height = 820,
            ShowActivated = false, WindowStyle = WindowStyle.None, WindowStartupLocation = WindowStartupLocation.Manual, Left = -20_000
        };

        try
        {
            window.Show();
            vm.OnShown();
            await Assert.Eventually(() => vm.DrillholeOptions.Count == 2 && stub.Delays.Waiting(Every) == 1, "page opened");
            var box = (ComboBox)page.FindName("DrillholeBox");
            var gtzo = Option(vm, "GTZO_0042_1");
            box.SelectedItem = gtzo;
            await Assert.Eventually(() => vm.Results.Count == 3 && !vm.IsLoading, "records load");
            Assert.Sequence(new[] { "KHAN_0007_2", "GTZO_0042_1" }, vm.DrillholeOptions.Select(o => o.HoleId), "picked one is second");
            var details = stub.Calls(UploadedMeasurementsClient.DrillholePath);

            box.IsDropDownOpen = true;
            await Task.Delay(100);
            Assert.True(box.IsDropDownOpen, "dropdown open");

            // A new upload to the picked drillhole moves it to the top, and another drillhole gets its first upload.
            stub.UploadedJson = "[" + Entry("GTZO_0042_1", "Gurvan", 6, "2026-11-09T08:00:00+08:00") + "," + Entry("KHAN_0007_2", "Khan", 3, "2026-11-05T08:00:00+08:00")
                                + "," + Entry("NEW_0001", "P", 1, "2026-11-02T08:00:00+08:00") + "]";
            stub.Delays.Fire(Every);
            await Assert.Eventually(() => vm.DrillholeOptions.Count == 3, "new list shown");
            await Task.Delay(100);

            Assert.Sequence(new[] { "GTZO_0042_1", "KHAN_0007_2", "NEW_0001" }, vm.DrillholeOptions.Select(o => o.HoleId), "re-ordered");
            Assert.True(box.IsDropDownOpen, "dropdown still open");
            Assert.True(ReferenceEquals(gtzo, box.SelectedItem), "same item selected in the dropdown");
            Assert.True(ReferenceEquals(gtzo, vm.PickedDrillhole), "pick kept");
            Assert.Equal("GTZO_0042_1", box.Text, "text kept");
            Assert.Equal("6 rows", gtzo.RowsText, "row count updated in place");
            Assert.Equal(details, stub.Calls(UploadedMeasurementsClient.DrillholePath), "table not reloaded");
            Assert.Equal(3, vm.Results.Count, "rows kept");

            // Typed search text survives a tick too.
            box.Text = "KH";
            await Assert.Eventually(() => vm.DrillholeSearch == "KH", "typed");
            stub.UploadedJson = stub.UploadedJson.Replace("\"recordCount\":3", "\"recordCount\":4");
            stub.Delays.Fire(Every);
            await Assert.Eventually(() => Option(vm, "KHAN_0007_2").RecordCount == 4, "next tick applied");
            await Task.Delay(100);
            Assert.Equal("KH", box.Text, "typed text kept");
            Assert.Equal("KH", vm.DrillholeSearch, "search kept");
        }
        finally
        {
            vm.OnHidden();
            window.Close();
        }
    }

    [Test("FE-DV-12", "The picked drillhole loses its data: one Information toast, the pick is cleared, the table stays, no repeat on the next tick")]
    public static async Task PickedDrillholeGone()
    {
        using var stub = new ViewerStub();
        var toasts = QuietToasts();
        var vm = Viewer(stub, toasts);
        vm.OnShown();
        await Assert.Eventually(() => vm.DrillholeOptions.Count == 2 && stub.Delays.Waiting(Every) == 1, "page opened");
        vm.PickedDrillhole = Option(vm, "GTZO_0042_1");
        await Assert.Eventually(() => vm.Results.Count == 3 && !vm.IsLoading, "records load");

        stub.UploadedJson = "[" + Entry("KHAN_0007_2", "Khan", 3, "2026-11-08T10:00:00+08:00") + "]";
        stub.Delays.Fire(Every);
        await Assert.Eventually(() => toasts.Items.Count == 1, "one toast");
        Assert.True(Make.Toasted(toasts, ToastKind.Information, "GTZO_0042_1 no longer has uploaded data"), "information toast");
        Assert.Equal(null, vm.PickedDrillhole, "pick cleared");
        Assert.Equal("GTZO_0042_1", vm.ShownHoleId, "table still shows it");
        Assert.Equal(3, vm.Results.Count, "rows kept");
        Assert.Sequence(new[] { "KHAN_0007_2" }, vm.DrillholeOptions.Select(o => o.HoleId), "removed from the list");

        await Assert.Eventually(() => stub.Delays.Waiting(Every) == 1, "waiting");
        stub.Delays.Fire(Every);
        await Assert.Eventually(() => stub.Calls(UploadedMeasurementsClient.DrillholesPath) == 3 && stub.Delays.Waiting(Every) == 1, "next tick");
        Assert.Equal(1, toasts.Items.Count, "not repeated");
        vm.OnHidden();
    }

    [Test("FE-DV-13", "Backend offline: the last list stays, no inline text; no uploads at all: empty dropdown and the neutral placeholder")]
    public static async Task OfflineAndEmpty()
    {
        using (var stub = new ViewerStub())
        {
            var vm = Viewer(stub);
            vm.OnShown();
            await Assert.Eventually(() => vm.DrillholeOptions.Count == 2 && stub.Delays.Waiting(Every) == 1, "page opened");

            stub.Offline = true;
            stub.Delays.Fire(Every);
            await Assert.Eventually(() => stub.Calls(UploadedMeasurementsClient.DrillholesPath) == 2 && stub.Delays.Waiting(Every) == 1, "offline tick");
            Assert.Equal(2, vm.DrillholeOptions.Count, "list kept");
            Assert.Equal(DataViewerViewModel.PickText, vm.EmptyText, "no offline text");
            vm.OnHidden();
        }

        using (var stub = new ViewerStub { Offline = true })
        {
            var vm = Viewer(stub);
            await vm.LoadAsync();
            Assert.Equal(DataViewerViewModel.PickText, vm.EmptyText, "never answered: not \"no data\"");

            stub.Offline = false;
            stub.UploadedJson = "[]";
            await vm.LoadAsync();
            Assert.Equal(0, vm.DrillholeOptions.Count, "empty dropdown");
            Assert.Equal(DataViewerViewModel.NoUploadsText, vm.EmptyText, "neutral placeholder");
        }
    }

    private static T? Find<T>(DependencyObject root) where T : DependencyObject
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

    /// <summary>
    /// The backend for the Data Viewer: the list of drillholes with uploads, one drillhole's data, its rows (older
    /// endpoint), and the full drillhole list (Core Information).
    /// </summary>
    private sealed class ViewerStub : HttpMessageHandler
    {
        private readonly ApiClient api;
        private readonly TestFolder folder = new();
        private readonly List<string> requests = [];
        private readonly List<TaskCompletionSource<HttpResponseMessage>> heldLists = [];
        private int listsInFlight;

        public ViewerStub()
        {
            api = new ApiClient(new ApiSettings("http://stub.test", TimeSpan.FromSeconds(5), TimeSpan.FromMinutes(5)), this);
            Client = new UploadedMeasurementsClient(api);
            List = new UploadedDrillholeList(Client, delay: Delays.Delay, logError: (source, error) => Errors.Add($"{source}: {error.Message}"));
            Core = new DrillholeSync(new DrillholesClient(api), new DrillholeCache(folder.Path("m.db")), TimeSpan.FromMinutes(5));
        }

        public UploadedMeasurementsClient Client { get; }

        public UploadedDrillholeList List { get; }

        /// <summary>Core Information's full list, on the same backend.</summary>
        public DrillholeSync Core { get; }

        public ManualDelays Delays { get; } = new();

        /// <summary>Errors the list logged (none expected).</summary>
        public List<string> Errors { get; } = [];

        public string DrillholesJson { get; set; } = Drillholes;

        public string UploadedJson { get; set; } = Uploaded;

        public volatile bool Offline;

        /// <summary>The one-drillhole endpoint answers 503.</summary>
        public bool FailDetail { get; set; }

        /// <summary>A backend without the one-drillhole endpoint (404): the rows come from the records endpoint.</summary>
        public bool LegacyBackend { get; set; }

        public string? LastQuery { get; private set; }

        /// <summary>One-drillhole requests wait in <see cref="Held"/> until released (or cancelled).</summary>
        public bool HoldDetails { get; set; }

        public List<(string Query, CancellationToken Token, TaskCompletionSource<HttpResponseMessage> Answer)> Held { get; } = [];

        /// <summary>List requests (drillholes with uploads) wait until <see cref="ReleaseLists"/>.</summary>
        public bool HoldLists { get; set; }

        public IReadOnlyList<TaskCompletionSource<HttpResponseMessage>> HeldLists { get { lock (heldLists) return [.. heldLists]; } }

        /// <summary>Most list requests (drillholes with uploads) running at the same time.</summary>
        public int MaxListsInFlight { get; private set; }

        public int Calls(string path) { lock (requests) return requests.Count(r => r == path); }

        public void Release(int index) => Held[index].Answer.TrySetResult(Json(Detail(Held[index].Query)));

        public void ReleaseLists()
        {
            HoldLists = false;

            foreach (var held in HeldLists)
            {
                held.TrySetResult(Json(UploadedJson));
            }
        }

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

            if (path == UploadedMeasurementsClient.DrillholesPath)
            {
                var running = Interlocked.Increment(ref listsInFlight);
                MaxListsInFlight = Math.Max(MaxListsInFlight, running);

                try
                {
                    if (!HoldLists)
                    {
                        return Json(UploadedJson);
                    }

                    var answer = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
                    cancellationToken.Register(() => answer.TrySetCanceled(cancellationToken));
                    lock (heldLists) heldLists.Add(answer);
                    return await answer.Task;
                }
                finally
                {
                    Interlocked.Decrement(ref listsInFlight);
                }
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
                List.Dispose();
                Core.Dispose();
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
