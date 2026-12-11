using System.Globalization;
using Frontend.Api.Measurements;
using Frontend.Pages.CoreInformation.DrillholeInformation;
using Frontend.Pages.Measurement;
using Frontend.Shared.Drillholes;
using Frontend.Shared.Infrastructure;

namespace Frontend.Pages.DataViewer;

/// <summary>
/// Data Viewer page: read-only view of uploaded measurements, by drillhole. The dropdown is the shared drillhole list
/// (<see cref="DrillholeSync"/>, updated silently while the page is open); picking a drillhole loads that one
/// drillhole's uploaded data. Problems are reported only as toasts.
/// </summary>
public sealed class DataViewerViewModel : ObservableObject, INavigationAware
{
    public const string PickText = "Pick a drillhole to see its uploaded measurements.";
    public const string LoadingText = "Loading measurements…";
    public const string NoDataText = "No uploaded measurements for this drillhole yet.";

    /// <summary>Limit for one drillhole's measurements.</summary>
    public static readonly TimeSpan MeasurementsTimeout = TimeSpan.FromSeconds(10);

    private readonly UploadedMeasurementsClient client;
    private readonly DrillholeSync sync;
    private string drillholeSearch = "";
    private DrillholeOption? pickedDrillhole;
    private string shownHoleId = "";
    private UploadedDrillhole? summary;
    private string? recordOperator;
    private bool isLoading;
    private int loadVersion;
    private CancellationTokenSource? loads;
    private bool widening;

    public DataViewerViewModel(UploadedMeasurementsClient client, DrillholeSync sync, ToastService? toasts = null,
        Func<TimeSpan, CancellationToken, Task>? refreshDelay = null)
    {
        this.client = client;
        this.sync = sync;
        Toasts = toasts ?? new ToastService();
        RefreshCommand = new ManualRefresh(RefreshAsync, Toasts, refreshDelay);
        sync.ListChanged += OnListChanged;
        Filter();
    }

    public ToastService Toasts { get; }

    /// <summary>Drillholes matching the search text (all of them when it is empty or is the shown Hole ID).</summary>
    public BulkObservableCollection<DrillholeOption> DrillholeOptions { get; } = [];

    /// <summary>The shown drillhole's rows (MeasurementGrid binds Results).</summary>
    public BulkObservableCollection<MeasurementResult> Results { get; } = [];

    /// <summary>The Refresh button: runs only when clicked.</summary>
    public ManualRefresh RefreshCommand { get; }

    public string DrillholeSearch
    {
        get => drillholeSearch;
        set
        {
            if (Set(ref drillholeSearch, value ?? ""))
            {
                Filter();
            }
        }
    }

    /// <summary>The dropdown selection. Picking a drillhole loads it; typing (which clears the selection) keeps the table.</summary>
    public DrillholeOption? PickedDrillhole
    {
        get => pickedDrillhole;
        set
        {
            if (Set(ref pickedDrillhole, value) && value is { IsHeader: false } && value.HoleId != shownHoleId)
            {
                _ = ShowAsync(value.HoleId, announce: true);
            }
        }
    }

    /// <summary>Hole ID of the drillhole whose data is shown (or loading); "" before a pick.</summary>
    public string ShownHoleId => shownHoleId;

    public string Project => Listed?.ProjectCode is { Length: > 0 } project ? project : summary?.ProjectCode ?? "";

    public string Campaign => Listed?.Campaign is { Length: > 0 } campaign ? campaign : summary?.Campaign ?? "";

    /// <summary>Operator saved with the drillhole's latest upload; the newest row's Operator from an older backend.</summary>
    public string Operator => summary?.Operator is { Length: > 0 } name ? name : recordOperator ?? "";

    /// <summary>Notes saved with the drillhole's latest upload (empty from an older backend).</summary>
    public string Notes => summary?.Notes is { Length: > 0 } notes ? notes : "";

    /// <summary>"2 uploads · 30 rows · last upload 2026-11-10 09:30".</summary>
    public string Summary => shownHoleId.Length == 0 || isLoading ? "" : summary is { } d
        ? $"{Count(d.UploadCount, "upload")} · {Count(Results.Count, "row")} · last upload {d.LastUploadedAt.ToLocalTime():yyyy-MM-dd HH:mm}"
        : Results.Count > 0 ? Count(Results.Count, "row") : "";

    /// <summary>The measurements of the picked drillhole are loading (the table shows <see cref="LoadingText"/>).</summary>
    public bool IsLoading
    {
        get => isLoading;
        private set
        {
            if (Set(ref isLoading, value))
            {
                Changed(nameof(EmptyText));
                Changed(nameof(Summary));
            }
        }
    }

    public string EmptyText => shownHoleId.Length == 0 ? PickText : isLoading ? LoadingText : NoDataText;

    private Api.CoreInformation.Drillholes.DrillholeResponse? Listed => sync.Catalog.Find(shownHoleId);

    public void OnShown()
    {
        Filter();
        sync.Activate(this);
    }

    public void OnHidden() => sync.Deactivate(this);

    /// <summary>The saved list, then one fetch (tests, and the first opening).</summary>
    public async Task LoadAsync()
    {
        await sync.LoadAsync();
        Filter();
    }

    /// <summary>The table rows for uploaded records: Measurement page order (by depth), numbered from 1.</summary>
    public static IReadOnlyList<MeasurementResult> ToRows(IEnumerable<UploadedRecord> records)
    {
        var rows = records
            .OrderBy(r => r.DepthFrom).ThenBy(r => r.DepthTo).ThenBy(r => r.UploadedAt).ThenBy(r => r.CaptureNumber)
            .Select(r => new MeasurementResult
            {
                SessionId = r.SessionId,
                CaptureNumber = r.CaptureNumber,
                StartTime = r.StartTime,
                EndTime = r.EndTime,
                SampleCount = r.SampleCount,
                DurationMs = (long)(r.EndTime - r.StartTime).TotalMilliseconds,
                Reading = new DeviceReading(r.TsMs, r.Count0, r.Count0Raw, r.Hdm, r.HdmRaw, r.DoseRate),
                FromMm = ToMillimetres(r.DepthFrom),
                ToMm = ToMillimetres(r.DepthTo),
                StepMm = ToMillimetres(r.DepthTo) - ToMillimetres(r.DepthFrom)
            })
            .ToList();

        for (var i = 0; i < rows.Count; i++)
        {
            rows[i].Number = i + 1;
        }

        return rows;
    }

    // Refresh click: the list and the local drillholes again, and the shown drillhole's measurements, side by side.
    private async Task<RefreshOutcome> RefreshAsync(CancellationToken token)
    {
        var list = sync.RefreshAsync(token);
        var measurements = shownHoleId.Length > 0 ? ShowAsync(shownHoleId, announce: false) : Task.FromResult(true);
        var outcome = await list;
        var loaded = await measurements;
        Filter();
        return outcome with { BackendOk = outcome.BackendOk && loaded };
    }

    /// <summary>
    /// Loads one drillhole's measurements. A newer pick cancels this one, and an answer for a drillhole that is no
    /// longer picked is dropped. False when the request failed (an error toast unless <paramref name="announce"/> is false).
    /// </summary>
    private async Task<bool> ShowAsync(string holeId, bool announce)
    {
        var version = ++loadVersion;
        var token = NextLoad();

        if (shownHoleId != holeId)
        {
            shownHoleId = holeId;
            summary = null;
            recordOperator = null;
            Results.ReplaceAll([]);
            NotifyShown();
        }

        IsLoading = true;

        try
        {
            var result = await client.GetDrillholeAsync(holeId, token, MeasurementsTimeout);

            if (version != loadVersion)
            {
                return true;
            }

            if (!result.IsOk)
            {
                if (announce)
                {
                    Toasts.Error($"Couldn't load measurements for {holeId}.");
                }

                return false;
            }

            // Up to 10,000 rows: sorted and built off the UI thread, then shown in one go.
            var detail = result.Value!;
            var rows = await Task.Run(() => ToRows(detail.Records), token);

            if (version != loadVersion)
            {
                return true;
            }

            summary = detail.Summary;
            recordOperator = detail.Records.OrderByDescending(r => r.UploadedAt).Select(r => r.Operator)
                .FirstOrDefault(o => !string.IsNullOrWhiteSpace(o));
            Results.ReplaceAll(rows);
            NotifyShown();
            return true;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return true; // a newer pick took over
        }
        catch (Exception)
        {
            if (version != loadVersion)
            {
                return true;
            }

            if (announce)
            {
                Toasts.Error($"Couldn't load measurements for {holeId}.");
            }

            return false;
        }
        finally
        {
            if (version == loadVersion)
            {
                IsLoading = false;
            }
        }
    }

    private void NotifyShown()
    {
        Changed(nameof(ShownHoleId));
        Changed(nameof(Project));
        Changed(nameof(Campaign));
        Changed(nameof(Operator));
        Changed(nameof(Notes));
        Changed(nameof(Summary));
        Changed(nameof(EmptyText));
    }

    // A new load cancels the one in progress: its request and its result.
    private CancellationToken NextLoad()
    {
        loads?.Cancel();
        loads = new CancellationTokenSource();
        return loads.Token;
    }

    // The silent list sync: the dropdown only (the table is never reloaded by it).
    private void OnListChanged()
    {
        Filter();
        Changed(nameof(Project));
        Changed(nameof(Campaign));
    }

    private void Filter()
    {
        var text = DrillholeSearch.Trim();
        var picked = PickedDrillhole?.HoleId ?? shownHoleId;
        var wanted = sync.Catalog.Options([], text, picked).Entries.Where(o => !o.IsHeader).ToList();

        // A pick sets the text to its Hole ID while the dropdown is still selecting; widening its list in the middle of
        // that can make the selection jump. The list widens back to every drillhole just after.
        if (text.Length > 0 && text == PickedDrillhole?.HoleId && wanted.Count > DrillholeOptions.Count &&
            SynchronizationContext.Current is { } ui)
        {
            if (!widening)
            {
                widening = true;
                ui.Post(_ =>
                {
                    widening = false;

                    if (DrillholeSearch.Trim() == text)
                    {
                        DrillholeOptions.SyncTo(sync.Catalog.Options([], text, text).Entries.Where(o => !o.IsHeader).ToList());
                    }
                }, null);
            }

            return;
        }

        // Unchanged: nothing happens, so an open dropdown, its selection and the typed text are left alone.
        DrillholeOptions.SyncTo(wanted);
    }

    private static long ToMillimetres(decimal metres) => (long)Math.Round(metres * 1000m, MidpointRounding.AwayFromZero);

    private static string Count(int count, string noun) =>
        $"{count.ToString(CultureInfo.CurrentCulture)} {noun}{(count == 1 ? "" : "s")}";
}
