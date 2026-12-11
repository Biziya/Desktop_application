namespace Frontend.Api.Measurements;

/// <summary>A drillhole with uploaded measurements (GET api/measurements/uploaded/drillholes).</summary>
public sealed record UploadedDrillhole(
    string HoleId,
    string? ProjectCode,
    string? Campaign,
    int UploadCount,
    int RecordCount,
    DateTimeOffset LastUploadedAt,
    string? Operator = null,
    string? Notes = null)
{
    /// <summary>"Project · Campaign" under the Hole ID in the drillhole list.</summary>
    public string Details => string.Join(" · ", new[] { ProjectCode, Campaign }.Where(v => !string.IsNullOrWhiteSpace(v)));

    public override string ToString() => HoleId;
}

/// <summary>One uploaded measurement row (GET api/measurements/uploaded/records). Count0 is CPS.</summary>
public sealed record UploadedRecord(
    Guid SessionId,
    int CaptureNumber,
    DateTimeOffset StartTime,
    DateTimeOffset EndTime,
    int SampleCount,
    decimal DepthFrom,
    decimal DepthTo,
    long? TsMs,
    double? Count0,
    double? Count0Raw,
    double? Hdm,
    double? HdmRaw,
    double? DoseRate,
    long UploadId,
    string? Operator,
    DateTimeOffset UploadedAt);

/// <summary>One drillhole's upload details (null when nothing was uploaded) and its rows (GET api/measurements/uploaded/drillhole).</summary>
public sealed record UploadedDrillholeDetail(UploadedDrillhole? Summary, IReadOnlyList<UploadedRecord> Records);

/// <summary>Reads the measurements stored in the central database (Data Viewer page). Never writes.</summary>
public sealed class UploadedMeasurementsClient(ApiClient api)
{
    public const string DrillholesPath = "/api/measurements/uploaded/drillholes";
    public const string RecordsPath = "/api/measurements/uploaded/records";
    public const string DrillholePath = "/api/measurements/uploaded/drillhole";

    /// <summary>
    /// One drillhole's details and rows. A backend without that endpoint yet (404) is asked for the rows only; the
    /// summary is null then (Operator comes from the newest row, Notes stays empty).
    /// </summary>
    public async Task<ApiResult<UploadedDrillholeDetail>> GetDrillholeAsync(string drillhole, CancellationToken cancellationToken,
        TimeSpan? timeout = null)
    {
        var query = $"?drillhole={Uri.EscapeDataString(drillhole)}";
        var detail = await api.GetAsync<UploadedDrillholeDetail>(DrillholePath + query, cancellationToken, showProblemDetail: true, timeout: timeout);

        if (detail.HttpStatus != 404)
        {
            return detail;
        }

        var records = await api.GetAsync<IReadOnlyList<UploadedRecord>>(RecordsPath + query, cancellationToken, showProblemDetail: true, timeout: timeout);
        return records.IsOk
            ? ApiResult<UploadedDrillholeDetail>.Ok(new UploadedDrillholeDetail(null, records.Value!))
            : ApiResult<UploadedDrillholeDetail>.Failed(records.Status, records.Error, records.HttpStatus);
    }

    // The backend's problem text ("tables not created yet", "database unavailable") is written for users.
    // Only drillholes with at least one uploaded row (grouped on the backend); no rows are sent.
    public Task<ApiResult<IReadOnlyList<UploadedDrillhole>>> GetDrillholesAsync(CancellationToken cancellationToken,
        TimeSpan? timeout = null) =>
        api.GetAsync<IReadOnlyList<UploadedDrillhole>>(DrillholesPath, cancellationToken, showProblemDetail: true, timeout: timeout);

    public Task<ApiResult<IReadOnlyList<UploadedRecord>>> GetRecordsAsync(string drillhole, CancellationToken cancellationToken) =>
        api.GetAsync<IReadOnlyList<UploadedRecord>>($"{RecordsPath}?drillhole={Uri.EscapeDataString(drillhole)}", cancellationToken,
            showProblemDetail: true);
}
