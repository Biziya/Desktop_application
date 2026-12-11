using System.Reflection;
using Frontend.Config;

namespace Ct007.Tests.FrontendTests;

/// <summary>FE-041…FE-047, FE-052, FE-053: toasts, status announcements, Device Status page, settings, table formatting.</summary>
public static class StatusAndPresentationTests
{
    private const ulong AddressA = 0x0011223344A1;
    private const ulong AddressB = 0x0011223344A2;
    private const ulong AddressX = 0x0011223344A3;
    private const ulong AddressT = 0x0011223344A4;

    private static void CreateSqlite(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using (var connection = new SqliteConnection($"Data Source={path};Pooling=False"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "CREATE TABLE t (x INTEGER)";
            command.ExecuteNonQuery();
        }
    }

    [Test("FE-041", "Toasts: 6 s errors, 5 s warnings, 3 s others, duplicates restarted, at most three, newest on top")]
    public static async Task ToastRules()
    {
        var delays = new List<(TimeSpan Duration, CancellationToken Token, TaskCompletionSource Expire)>();
        var toasts = new ToastService((duration, token) =>
        {
            var expire = new TaskCompletionSource();
            token.Register(() => expire.TrySetCanceled());
            delays.Add((duration, token, expire));
            return expire.Task;
        });

        toasts.Error("e");
        toasts.Warning("w");
        toasts.Success("s");
        toasts.Information("i");
        Assert.Sequence(new[] { 6.0, 5, 3, 3 }, delays.Select(d => d.Duration.TotalSeconds), "durations");
        Assert.Sequence(new[] { "i", "s", "w" }, toasts.Items.Select(t => t.Message), "newest on top, oldest dropped");

        delays[1].Expire.SetResult();
        await Assert.Eventually(() => toasts.Items.All(t => t.Message != "w"), "expired toast removed");

        toasts.Error("e");
        Assert.Equal(1, toasts.Items.Count(t => t.Message == "e"), "identical toast not duplicated");
        Assert.True(delays[0].Token.IsCancellationRequested, "first timer restarted");
        Assert.Equal(ToastService.ErrorDuration, delays[^1].Duration, "restarted with the full duration");

        toasts.Warning("a");
        toasts.Warning("b");
        Assert.Equal(3, toasts.Items.Count, "at most three visible");
        Assert.Sequence(new[] { "b", "a", "e" }, toasts.Items.Select(t => t.Message), "oldest dismissed first");
    }

    [Test("FE-042", "Status announcements: transitions only, Online only after Offline")]
    public static async Task Announcements()
    {
        using var folder = new TestFolder();
        var db = folder.Path("m.db");
        var stub = new StubBackend { Offline = true };
        using var api = new ApiClient(new ApiSettings("http://stub.test", TimeSpan.FromSeconds(5), TimeSpan.FromMinutes(5)), stub);
        using var connection = new BackendConnection(api, TimeSpan.FromMinutes(5));
        var reader = new FakeBluetoothReader();
        reader.Set(new KnownBluetoothDevice("CT007-M-0001", AddressA, Connected: true, Paired: true));
        var settings = Make.Devices(folder.Path("gg.sqlite"));
        using var devices = new DeviceStatusMonitor(new Ct007BluetoothCheck(settings, reader), new MeasurementDatabaseCheck(db),
            new GammaGuardDatabaseCheck(settings, []), TimeSpan.FromMinutes(5));
        var toasts = new ToastService();
        using var announcements = new StatusAnnouncements(connection, devices, toasts);

        await devices.CheckMeasurementDatabaseAsync();
        Assert.Equal(LocalState.Missing, devices.MeasurementDatabase.State, "first DB state");
        Assert.Equal(0, toasts.Items.Count, "first known DB state is not announced");

        await connection.CheckNowAsync();
        await connection.CheckNowAsync();
        Assert.Equal(1, toasts.Items.Count(t => t is { Kind: ToastKind.Warning, Message: StatusAnnouncements.BackendDisconnected }),
            "Offline announced once");
        stub.Offline = false;
        await connection.CheckNowAsync();
        Assert.True(Make.Toasted(toasts, ToastKind.Success, StatusAnnouncements.BackendConnected), "Online announced after Offline");

        CreateSqlite(db);
        await devices.CheckMeasurementDatabaseAsync();
        Assert.True(Make.Toasted(toasts, ToastKind.Information, "Measurement database available."), "DB available announced");
        File.Delete(db);
        await devices.CheckMeasurementDatabaseAsync();
        Assert.True(Make.Toasted(toasts, ToastKind.Warning, "Measurement database: file not found."), "DB missing announced");

        devices.SelectBluetoothDevice(new BluetoothDeviceOption(AddressA, "CT007-M-0001"));
        await Assert.Eventually(() => Make.Toasted(toasts, ToastKind.Success, "CT007-M-0001 (Bluetooth) connected."), "first device state");
        reader.Set(new KnownBluetoothDevice("CT007-M-0001", AddressA, Connected: false, Paired: true));
        await devices.CheckBluetoothAsync();
        Assert.True(Make.Toasted(toasts, ToastKind.Warning, "CT007-M-0001 (Bluetooth) disconnected."), "change announced");
        var count = toasts.Items.Count;
        await devices.CheckBluetoothAsync();
        Assert.Equal(count, toasts.Items.Count, "unchanged state not announced again");

        var quiet = new StubBackend();
        using var quietApi = new ApiClient(new ApiSettings("http://stub.test", TimeSpan.FromSeconds(5), TimeSpan.FromMinutes(5)), quiet);
        using var quietConnection = new BackendConnection(quietApi, TimeSpan.FromMinutes(5));
        var quietToasts = new ToastService();
        using var quietAnnouncements = new StatusAnnouncements(quietConnection, devices, quietToasts);
        await quietConnection.CheckNowAsync();
        Assert.Equal(BackendState.Online, quietConnection.State, "online at start-up");
        Assert.False(quietToasts.Items.Any(t => t.Message.StartsWith("Backend", StringComparison.Ordinal)), "Online at start-up is not announced");
    }

    [Test("FE-043", "CT007 identification (any variant), status mapping, no auto-select, stale results discarded")]
    public static async Task BluetoothSelection()
    {
        Assert.Equal("CT007", DeviceName.Normalize("CT007-M"), "CT007-M normalised");
        Assert.Equal("CT007", DeviceName.Normalize(" ct007-T-0003 "), "CT007-T normalised");
        Assert.Equal("CT008-M", DeviceName.Normalize(" CT008-M"), "other names only trimmed");
        Assert.True(DeviceName.Matches("CT007-T", "CT007-M-"), "an old CT007-M- prefix setting still accepts every variant");
        Assert.False(DeviceName.Matches("CT008-M", "CT007"), "another device family");

        var reader = new FakeBluetoothReader();
        reader.Set(
            new KnownBluetoothDevice("CT007-M-0001", AddressA, Connected: true, Paired: true),
            new KnownBluetoothDevice("ct007-m-0002", AddressB, Connected: false, Paired: true),
            new KnownBluetoothDevice("CT008-M", AddressX, Connected: true, Paired: true),
            new KnownBluetoothDevice("CT007-T", AddressT, Connected: false, Paired: true),
            new KnownBluetoothDevice("CT007-M-0001", AddressA, Connected: false, Paired: true, LowEnergy: true));
        var check = new Ct007BluetoothCheck(DeviceSettings.Default, reader);

        var list = check.ListDevices();
        Assert.Sequence(new[] { "CT007-M-0001", "ct007-m-0002", "CT007-T" }, list.Select(d => d.Name), "every CT007 variant, de-duplicated by address");
        Assert.Equal(LocalState.Connected, check.CheckSelected(list[0]).State, "connected device");
        var paired = check.CheckSelected(list[1]);
        Assert.Equal(LocalState.Disconnected, paired.State, "paired only");
        Assert.Contains("paired with this laptop, not connected", paired.Detail, "paired detail");

        reader.Read = _ => throw new TimeoutException("Bluetooth did not answer");
        var failed = check.CheckSelected(list[0]);
        Assert.Equal(LocalState.Unavailable, failed.State, "timeout");
        Assert.Equal("Status unavailable", failed.Text, "timeout text");

        reader.Read = _ => new KnownBluetoothDevice("CT007-M-0001", AddressX, Connected: true, Paired: true);
        Assert.Equal(LocalState.Disconnected, check.CheckSelected(list[0]).State, "a device under the same ID but another address is not the selected one");
        reader.Read = null;

        // With a configured address, the address alone identifies the detector (the name prefix is not used).
        var byAddress = new Ct007BluetoothCheck(DeviceSettings.Default with { Ct007Address = "00:11:22:33:44:A3" }, reader);
        Assert.Sequence(new[] { "CT008-M" }, byAddress.ListDevices().Select(d => d.Name), "configured address");

        using var folder = new TestFolder();
        using var devices = new DeviceStatusMonitor(check, new MeasurementDatabaseCheck(folder.Path("m.db")),
            new GammaGuardDatabaseCheck(Make.Devices(folder.Path("gg.sqlite")), []), TimeSpan.FromMinutes(5));
        await devices.RefreshBluetoothDevicesAsync();
        Assert.Equal(3, devices.BluetoothDevices.Count, "listed");
        Assert.True(devices.SelectedBluetoothDevice is null, "never auto-selected");
        Assert.Equal(LocalState.NotSelected, devices.Bluetooth.State, "not selected");

        var releaseA = new ManualResetEventSlim();
        reader.Read = option =>
        {
            if (option.Address == AddressA)
            {
                releaseA.Wait(TimeSpan.FromSeconds(5));
                return new KnownBluetoothDevice("CT007-M-0001", AddressA, Connected: true, Paired: true);
            }

            return new KnownBluetoothDevice("ct007-m-0002", AddressB, Connected: false, Paired: true);
        };
        devices.SelectBluetoothDevice(devices.BluetoothDevices[0]);
        devices.SelectBluetoothDevice(devices.BluetoothDevices[1]);
        releaseA.Set();
        await Assert.Eventually(() => devices.Bluetooth.State == LocalState.Disconnected, "status of the device selected last");
        await Assert.Remains(() => devices.Bluetooth.State == LocalState.Disconnected && devices.Bluetooth.Detail.StartsWith("ct007-m-0002", StringComparison.Ordinal),
            "the earlier device's result is discarded");

        reader.Set(new KnownBluetoothDevice("CT007-M-0001", AddressA, Connected: true, Paired: true));
        await devices.RefreshBluetoothDevicesAsync();
        Assert.True(devices.BluetoothDevices.Any(d => d.Address == AddressB), "the selected device stays listed after a refresh");
        Assert.Equal(AddressB, devices.SelectedBluetoothDevice!.Address, "selection kept");
    }

    [Test("FE-044", "Database status rows: Missing without creating the file; Retry rediscovers Gamma Guard")]
    public static async Task DatabaseRowsAndRetry()
    {
        using var folder = new TestFolder();
        var measurementDb = folder.Path("m.db");
        var root = folder.Path("roots");
        Directory.CreateDirectory(root);
        var settings = DeviceSettings.Default;
        using var devices = new DeviceStatusMonitor(new Ct007BluetoothCheck(settings, () => []), new MeasurementDatabaseCheck(measurementDb),
            new GammaGuardDatabaseCheck(settings, new[] { (root, 2) }), TimeSpan.FromMinutes(5));

        await devices.CheckMeasurementDatabaseAsync();
        await devices.CheckGammaGuardDatabaseAsync();
        Assert.Equal(LocalState.Missing, devices.MeasurementDatabase.State, "measurement DB missing");
        Assert.False(File.Exists(measurementDb), "the check does not create the file");
        Assert.Equal(LocalState.NotFound, devices.GammaGuardDatabase.State, "Gamma Guard not found");
        Assert.True(devices.GammaGuardDatabase.CanRetry, "Retry offered");

        var gammaGuard = Path.Combine(root, "Gamma Guard", "Database", "gg.sqlite");
        CreateSqlite(gammaGuard);
        var hash = TestFolder.Sha256(gammaGuard);
        await devices.CheckGammaGuardDatabaseAsync(rediscover: true);

        Assert.Equal(LocalState.Available, devices.GammaGuardDatabase.State, "found after Retry");
        Assert.Equal(gammaGuard, devices.GammaGuardDatabase.Path, "path shown");
        Assert.Equal(hash, TestFolder.Sha256(gammaGuard), "the check does not modify the file");
    }

    private static string CreateGammaGuard(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using (var gammaGuard = new FakeGammaGuard(path))
        {
            gammaGuard.Sample("SN-1001", 1_760_600_000_000);
        }

        return path;
    }

    [Test("FE-073", "Gamma Guard selection: validated read-only, saved, reused after restart, overrides discovery, falls back when moved")]
    public static void GammaGuardSelection()
    {
        using var folder = new TestFolder();
        var roots = new[] { (folder.Path("roots"), 2) };
        var found = CreateGammaGuard(Path.Combine(folder.Path("roots"), "GammaGuard", "Database", "found.sqlite"));
        var manual = CreateGammaGuard(folder.Path("manual.db"));
        var other = CreateGammaGuard(folder.Path("other.sqlite3"));
        var plain = folder.Path("plain.sqlite");
        CreateSqlite(plain);
        var notSqlite = folder.Path("notes.db");
        File.WriteAllText(notSqlite, "not a database");
        var missing = folder.Path("missing.db");
        var selectionFile = GammaGuardDatabaseCheck.SelectionFileBeside(folder.Path("measurements.db"));
        Assert.Equal(Path.Combine(folder.Root, "Config", "gamma-guard-database.json"), selectionFile, "saved in Config beside the measurement database");
        var files = new[] { found, manual, other, plain, notSqlite };
        var hashes = files.Select(TestFolder.Sha256).ToArray();

        var check = new GammaGuardDatabaseCheck(DeviceSettings.Default, roots, selectionFile);
        Assert.Equal(found, check.Check().Path, "automatic detection without a selection");
        Assert.Equal(null, check.SelectedPath, "nothing selected");

        foreach (var (file, text) in new[] { (plain, "Wrong database"), (notSqlite, "Cannot be read"), (missing, "File not found") })
        {
            var rejected = check.Select(file);
            Assert.Equal(text, rejected.Text, $"{Path.GetFileName(file)} rejected");
            Assert.False(File.Exists(selectionFile), $"{Path.GetFileName(file)}: nothing saved");
            Assert.Equal(found, check.Check().Path, $"{Path.GetFileName(file)}: the working database is kept");
        }

        Assert.False(File.Exists(missing), "selecting a missing file does not create it");

        var selected = check.Select(manual);
        Assert.Equal(LocalState.Available, selected.State, "valid selection accepted");
        Assert.Contains("Selected manually", selected.Detail, "detail names the source");
        Assert.Equal(manual, check.Check().Path, "the selection overrides the found database");
        Assert.Equal(manual, check.Check(rediscover: true).Path, "Retry keeps a valid selection");
        Assert.Equal(manual, new GammaGuardDatabaseCheck(Make.Devices(found), [], selectionFile).Check().Path,
            "the selection also overrides device-settings.json");

        var restarted = new GammaGuardDatabaseCheck(DeviceSettings.Default, roots, selectionFile);
        Assert.Equal(manual, restarted.SelectedPath, "selection reloaded after a restart");
        Assert.Equal(manual, restarted.Check().Path, "and used");

        Assert.Equal(other, restarted.Select(other).Path, "another valid database replaces the selection");
        Assert.Equal(other, new GammaGuardDatabaseCheck(DeviceSettings.Default, roots, selectionFile).Check().Path, "the new one is saved");

        File.Move(other, other + ".moved");
        var fallback = restarted.Check();
        Assert.Equal(found, fallback.Path, "a moved selection falls back to automatic detection");
        Assert.Contains("cannot be used", fallback.Detail, "the fallback is explained");
        Assert.Equal(other, restarted.SelectedPath, "the selection stays saved");
        Assert.True(new GammaGuardDatabaseCheck(DeviceSettings.Default, [], selectionFile).Check() is { State: LocalState.Missing } lost && lost.Path == other,
            "nothing found either: the missing selection is shown");

        File.Move(other + ".moved", other);
        Assert.Equal(other, restarted.Check().Path, "the selection is used again once it is back");

        File.WriteAllText(selectionFile, "{");
        Assert.Equal(found, new GammaGuardDatabaseCheck(DeviceSettings.Default, roots, selectionFile).Check().Path,
            "an unreadable selection file means automatic detection");

        SqliteConnection.ClearAllPools();
        Assert.Sequence(hashes, files.Select(TestFolder.Sha256), "no database file was modified");
        Assert.False(File.Exists(other + "-journal") || File.Exists(other + "-wal"), "no journal created");
    }

    [Test("FE-074", "Select / Change Database: cancel, invalid file, valid file, switch, Retry, blocked while measuring")]
    public static async Task GammaGuardSelectDatabaseCommand()
    {
        using var folder = new TestFolder();
        var measurementDb = folder.Path("m.db");
        var first = CreateGammaGuard(folder.Path("first.sqlite"));
        var second = CreateGammaGuard(folder.Path("second.db"));
        var plain = folder.Path("plain.sqlite");
        CreateSqlite(plain);
        var selectionFile = GammaGuardDatabaseCheck.SelectionFileBeside(measurementDb);
        var settings = DeviceSettings.Default;
        using var devices = new DeviceStatusMonitor(new Ct007BluetoothCheck(settings, () => []), new MeasurementDatabaseCheck(measurementDb),
            new GammaGuardDatabaseCheck(settings, [], selectionFile), TimeSpan.FromMinutes(5));
        var api = new ApiClient(new ApiSettings("http://stub.test", TimeSpan.FromSeconds(5), TimeSpan.FromMinutes(5)), new StubBackend());
        var toasts = new ToastService();
        var dialogs = new FakeDialogs();
        var form = new CoreInformationViewModel(_ => { }, new DrillholeSync(new DrillholesClient(api), new DrillholeCache(measurementDb)),
            new MemoryRepository(measurementDb), devices, TimeSpan.Zero, toasts, dialogs);
        var select = form.DeviceStatus.SelectGammaGuardDatabaseCommand;

        async Task Choose(string? file)
        {
            dialogs.GammaGuardFile = file;
            select.Execute(null);
            await Assert.Eventually(() => select.CanExecute(null), "selection finished");
        }

        await devices.CheckGammaGuardDatabaseAsync();
        Assert.Equal(LocalState.NotFound, devices.GammaGuardDatabase.State, "nothing found");
        Assert.True(select.CanExecute(null), "Select Database available when nothing is found");

        await Choose(null);
        Assert.Equal(1, dialogs.GammaGuardDialogs, "dialog opened");
        Assert.Equal(LocalState.NotFound, devices.GammaGuardDatabase.State, "cancel: unchanged");
        Assert.Equal(0, toasts.Items.Count, "cancel: no toast");

        await Choose(plain);
        Assert.Equal(LocalState.NotFound, devices.GammaGuardDatabase.State, "invalid file: unchanged");
        Assert.True(Make.ToastedStart(toasts, ToastKind.Error, "The CT008 database was not changed. Wrong database:"), "invalid file: error toast");

        await Choose(first);
        Assert.Equal(LocalState.Available, devices.GammaGuardDatabase.State, "valid file connects");
        Assert.Equal(first, devices.GammaGuardDatabase.Path, "its path is shown");
        Assert.True(Make.Toasted(toasts, ToastKind.Success, $"CT008 database selected: {first}"), "success toast");
        Assert.True(File.Exists(selectionFile), "selection saved");
        Assert.True(select.CanExecute(null), "Change Database stays available while connected");

        await Choose(plain);
        Assert.Equal(first, devices.GammaGuardDatabase.Path, "an invalid file keeps the working database");

        form.IsSelectionLocked = true;
        dialogs.GammaGuardFile = second;
        select.Execute(null);
        await Assert.Eventually(() => select.CanExecute(null), "refused");
        Assert.True(Make.Toasted(toasts, ToastKind.Error, "Stop the measurement before changing the CT008 database."), "blocked while measuring");
        Assert.Equal(4, dialogs.GammaGuardDialogs, "no dialog while measuring");
        Assert.Equal(first, devices.GammaGuardDatabase.Path, "not switched while measuring");
        form.IsSelectionLocked = false;

        await Choose(second);
        Assert.Equal(second, devices.GammaGuardDatabase.Path, "switched to another valid database");
        Assert.Equal(second, ((GammaGuardDeviceDatabase)new GammaGuardCaptureDevices(devices).Resolve().Samples).Path,
            "the next capture reads the new database");

        form.DeviceStatus.RefreshGammaGuardDatabaseCommand.Execute(null);
        await devices.CheckGammaGuardDatabaseAsync(rediscover: true);
        Assert.Equal(second, devices.GammaGuardDatabase.Path, "Retry keeps the selection");
    }

    [Test("FE-045", "DeviceSettings.Load: invalid values fall back; the Gamma Guard path expands variables at check time")]
    public static void DeviceSettingsLoad()
    {
        using var folder = new TestFolder();
        var defaults = DeviceSettings.Default;

        var cases = new (string Name, string? Json)[]
        {
            ("missing file", null),
            ("invalid JSON", "{"),
            ("negative interval", """{"checkIntervalSeconds":-1,"bluetoothCheckIntervalSeconds":0}"""),
            ("text interval", """{"checkIntervalSeconds":"abc"}"""),
            ("empty prefix and file mask", """{"ct007NamePrefix":" ","gammaGuardFileName":""}""")
        };

        foreach (var (name, json) in cases)
        {
            var path = folder.Path(Guid.NewGuid() + ".json");

            if (json is not null)
            {
                File.WriteAllText(path, json);
            }

            Assert.Equal(defaults, DeviceSettings.Load(path), name);
        }

        var configured = folder.Path("configured.json");
        File.WriteAllText(configured, """{"gammaGuardDatabasePath":"%CT007_TEST_GG_DIR%\\gg.sqlite","checkIntervalSeconds":2}""");
        var settings = DeviceSettings.Load(configured);
        Assert.Equal(TimeSpan.FromSeconds(2), settings.CheckInterval, "valid interval");

        Environment.SetEnvironmentVariable("CT007_TEST_GG_DIR", folder.Root);
        try
        {
            var status = new GammaGuardDatabaseCheck(settings, []).Check();
            Assert.Equal(Path.Combine(folder.Root, "gg.sqlite"), status.Path, "environment variable expanded");
            Assert.Equal(LocalState.Missing, status.State, "configured path used as-is even when missing");
        }
        finally
        {
            Environment.SetEnvironmentVariable("CT007_TEST_GG_DIR", null);
        }
    }

    [Test("FE-046", "Table formatting: at most two decimals, local timestamp, incomplete sample count")]
    public static void CellFormatting()
    {
        Assert.Equal("2", MeasurementCellFormat.Decimal(2.0), "whole number");
        Assert.Equal("123456.79", MeasurementCellFormat.Decimal(123456.789), "two decimals");
        Assert.Equal("0.13", MeasurementCellFormat.Decimal(0.125), "midpoint rounds away from zero (0.125 is exact in binary)");
        Assert.Equal("0", MeasurementCellFormat.Decimal(-0.001), "no negative zero");
        Assert.True(MeasurementCellFormat.Decimal(null) is null, "null stays empty");

        var culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("fr-FR");
        try
        {
            Assert.Equal("1.5", MeasurementCellFormat.Decimal(1.5), "invariant decimal point under fr-FR");
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }

        const long ms = 1_760_600_000_000;
        var text = MeasurementCellFormat.UnixMillisecondsLocal(ms)!;
        var local = DateTime.ParseExact(text, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal);
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(ms - ms % 1000).UtcDateTime, local.ToUniversalTime(), "local time of the same instant");

        var incomplete = Make.Row(Guid.NewGuid(), 1, 0, samples: 3, expected: 5);
        Assert.Equal("3 of 5", incomplete.SampleDisplay, "incomplete capture");
        Assert.Equal("5", Make.Row(Guid.NewGuid(), 2, 0).SampleDisplay, "complete capture");
    }

    [Test("FE-047", "Every measurement column has a layout; column order is stable")]
    public static void ColumnLayouts()
    {
        // The shipped MeasurementTable.yaml (copied to the output folder with the frontend).
        var columns = YamlSettings.Load<MeasurementTableSettings>(AppContext.BaseDirectory, MeasurementTableSettings.File).TableColumns();
        MeasurementTableColumn Of(MeasurementColumn column) => columns.Single(c => c.Column == column);

        Assert.Sequence(new[] { "No", "Capture No", "Start Time", "End Time", "From (m)", "To (m)", "Step (cm)", "Sample", "Date", "CPS",
                "count0_raw", "hdm", "hdm_raw", "dose_rate", "Session" },
            columns.Select(c => c.Header), "column order");

        foreach (var column in columns)
        {
            Assert.True(column.MinWidth > 0, $"{column.Header}: minimum width");
            Assert.True(column.Alignment == System.Windows.TextAlignment.Right, $"{column.Header}: body cells right-aligned");
        }

        Assert.Sequence(new[] { "Capture No", "Start Time", "End Time", "Sample", "count0_raw", "hdm", "hdm_raw", "dose_rate", "Session" },
            columns.Where(c => !c.Visible).Select(c => c.Header), "hidden columns");

        // The No. column is compact: a fixed 40–50 px (configured in the YAML), not a share of the table width.
        var number = Of(MeasurementTableColumns.Number);
        Assert.True(number.Width.IsAbsolute && number.Width.Value is >= 40 and <= 50, $"No. column width ({number.Width})");
        Assert.True(number.MinWidth <= number.Width.Value, "No. minimum width fits its width");

        // Table display formats; null stays an empty cell.
        Assert.Equal("10.50", Of(MeasurementTableColumns.From).Format!(10.5m), "From in metres, two to three decimals");
        Assert.Equal("11.255", Of(MeasurementTableColumns.To).Format!(11.255m), "To keeps millimetre precision");
        Assert.Equal("2.5", Of(MeasurementTableColumns.Step).Format!(2.5m), "Step in centimetres, at most one decimal");
        Assert.True(Of(MeasurementTableColumns.From).Format!(null) is null, "missing depth stays empty");
        Assert.Equal("2026-10-16 09:00:05",
            Of(MeasurementTableColumns.StartTime).Format!(new DateTimeOffset(2026, 10, 16, 9, 0, 5, TimeSpan.FromHours(8))), "start time");
        Assert.Equal("1.78", Of(MeasurementTableColumns.Count0).Format!(1.777777), "device values: two decimals");
    }

    [Test("FE-052", "Section YAML files: shipped values load, edits apply on the next load, invalid values name file and key")]
    public static void SectionYamlFiles()
    {
        var shipped = Load(AppContext.BaseDirectory);
        Assert.Equal("Save & Continue   ›", shipped["SaveAndContinueLabel"], "label with its spaces");
        Assert.Equal(175.0, shipped["CountdownRingSize"], "countdown ring: 140 × 1.25");
        Assert.Equal(40.0, shipped["CountdownFontSize"], "countdown number: 32 × 1.25");
        Assert.Equal("Depth (m)", shipped["ChartXAxisLabel"], "chart x-axis label");
        Assert.Equal("CPS", shipped["ChartYAxisLabel"], "chart y-axis label");
        Assert.Equal("Threshold (CPS)", shipped["ThresholdLabel"], "threshold label");
        Assert.Equal("Step (cm)", shipped["StepLabel"], "step label in centimetres");
        Assert.Equal(44.0, shipped["FloatingInputHeight"], "floating input: 36 px box + 8 px label offset");
        Assert.Equal(150.0, ((Frontend.Pages.Measurement.CapturePanel.CapturePanelSettings.AlarmSettings)shipped["CpsAlarmSettings"]).DefaultThreshold, "default CPS threshold");
        Assert.Equal(new System.Windows.Thickness(0, 0, 14, 16), shipped["DrillholeFieldMargin"], "field spacing");
        Assert.Equal(new System.Windows.Controls.DataGridLength(64), shipped["TableDeleteColumnWidth"], "Delete column");

        // Edits take effect when the files are read again (at the next start-up).
        var edited = Load(Copy(("CapturePanel.yaml", "  start: Start", "  start: Go"), ("CapturePanel.yaml", "  countdownRingSize: 1.25", "  countdownRingSize: 2")));
        Assert.Equal("Go", edited["StartLabel"], "edited label");
        Assert.Equal(280.0, edited["CountdownRingSize"], "edited multiplier");

        // A column hidden in the YAML is hidden in the table only: CSV export still writes it.
        var hidden = (IReadOnlyList<MeasurementTableColumn>)Load(Copy(("MeasurementTable.yaml",
            "{ id: count0,        header: \"CPS\",        visible: true,", "{ id: count0,        header: \"CPS\",        visible: false,")))["MeasurementTableColumns"];
        Assert.False(hidden.Single(c => c.Column == MeasurementTableColumns.Count0).Visible, "count0 hidden in the table");
        Assert.Contains("\"count0\"", CsvExportService.Serialize([], Make.Session()), "count0 still in the CSV header");

        Problem("DeviceStatus.yaml: configuration file not found", Copy(("DeviceStatus.yaml", null, null)), "missing file");
        Problem("DrillholeInformation.yaml, line ", Copy(("DrillholeInformation.yaml", "  notesHeight: 76\n", "")), "missing key: file and line");
        Problem("notesHeight", Copy(("DrillholeInformation.yaml", "  notesHeight: 76\n", "")), "missing key: key name");
        Problem("\"rowHight: 36\"", Copy(("MeasurementTable.yaml", "  rowHeight: 36", "  rowHight: 36")), "misspelled key: its line");
        Problem("\"field: 0,x,14,16", Copy(("DrillholeInformation.yaml", "field: 0,0,14,16", "field: 0,x,14,16")), "malformed margin");
        Problem("MeasurementTable.yaml: columns[0].alignment: 'middle' is not supported",
            Copy(("MeasurementTable.yaml", "minWidth: 36,  alignment: right", "minWidth: 36,  alignment: middle")), "alignment");
        Problem("MeasurementTable.yaml: columns[1].id: column 'number' is listed more than once",
            Copy(("MeasurementTable.yaml", "id: captureNumber,", "id: number,")), "duplicate column");
        Problem("MeasurementTable.yaml: columns[6].format: 'cm' is not supported",
            Copy(("MeasurementTable.yaml", "format: centimetres", "format: cm")), "format");
        Problem("CapturePanel.yaml: chart.minHeight: must be a number greater than 0",
            Copy(("CapturePanel.yaml", "minHeight: 240", "minHeight: 0")), "dimension");
    }

    private static System.Windows.ResourceDictionary Load(string baseDirectory)
    {
        var resources = new System.Windows.ResourceDictionary();
        Frontend.Pages.PageSettings.AddTo(resources, baseDirectory);
        return resources.MergedDictionaries[0];
    }

    // The shipped YAML files copied to a new folder, with text replacements (a null replacement deletes the file).
    private static string Copy(params (string File, string? Find, string? Replace)[] edits)
    {
        var folder = new TestFolder().Root;

        foreach (var file in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Pages"), "*.yaml", SearchOption.AllDirectories))
        {
            var fileEdits = edits.Where(e => e.File == Path.GetFileName(file)).ToList();

            if (fileEdits.Any(e => e.Find is null))
            {
                continue;
            }

            var text = File.ReadAllText(file).ReplaceLineEndings("\n");

            foreach (var (name, find, replace) in fileEdits)
            {
                Assert.True(text.Contains(find!), $"{name} contains <{find}>");
                text = text.Replace(find!, replace);
            }

            var target = Path.Combine(folder, Path.GetRelativePath(AppContext.BaseDirectory, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.WriteAllText(target, text);
        }

        return folder;
    }

    [Test("FE-053", "application.yaml: shipped metadata loads and matches the compiled version; invalid values name the key")]
    public static void ApplicationMetadata()
    {
        var shipped = ApplicationSettings.Load(AppContext.BaseDirectory).Application;
        Assert.Equal("CT007.MeasurementStudio", shipped.Id, "id");
        Assert.Equal("Gamma Core Log", shipped.Name, "name");

        // Frontend.csproj compiles the same file's version into the assembly ("1.0.0+<commit>").
        var compiled = typeof(ApplicationSettings).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;
        Assert.Equal(shipped.Version, compiled.Split('+')[0], "compiled version");

        using var folder = new TestFolder();
        var text = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, ApplicationSettings.File));
        var cases = new (string Name, string From, string To, string Expected)[]
        {
            ("missing version", $"  version: \"{shipped.Version}\"\n", "", "version"),
            ("too few numbers", $"version: \"{shipped.Version}\"", "version: \"1.0\"", "application.version: '1.0' is not a valid version"),
            ("too many numbers", $"version: \"{shipped.Version}\"", "version: \"1.2.1.0.1\"", "application.version: '1.2.1.0.1' is not a valid version"),
            ("invalid id", "id: \"CT007.MeasurementStudio\"", "id: \"CT007 Measurement\"", "application.id"),
            ("empty name", $"name: \"{shipped.Name}\"", "name: \" \"", "application.name")
        };

        foreach (var (name, from, to, expected) in cases)
        {
            var baseDirectory = folder.Path(Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(baseDirectory, "Config"));
            Assert.True(text.Replace("\r\n", "\n").Contains(from), $"{name}: shipped file contains '{from.Trim()}'");
            File.WriteAllText(Path.Combine(baseDirectory, ApplicationSettings.File), text.Replace("\r\n", "\n").Replace(from, to));
            Assert.Contains(expected, Assert.Throws<InvalidDataException>(() => ApplicationSettings.Load(baseDirectory), name).Message, name);
        }
    }

    private static void Problem(string expected, string baseDirectory, string what) =>
        Assert.Contains(expected, Assert.Throws<InvalidDataException>(() => Load(baseDirectory), what).Message, what);
}
