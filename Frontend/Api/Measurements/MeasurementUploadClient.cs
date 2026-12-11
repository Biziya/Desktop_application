namespace Frontend.Api.Measurements;

/// <summary>Body of POST /api/measurements/upload (Backend/Models/Measurement/MeasurementUploadRequest.cs).</summary>
public sealed record MeasurementUploadRequest(MeasurementUploadInformation MeasurementInformation, IReadOnlyList<MeasurementUploadRecord> Records);

// User names are self-declared; the backend records a verified identity separately when available.
public sealed record MeasurementUploadInformation(
    Guid SessionId,
    string? Drillhole,
    string? Project,
    string? Campaign,
    string? Operator,
    string? Notes,
    string? CreatedUsername,
    string UploadingUsername);

/// <summary>One measurement row as stored on the Measurement page. Count0 is the CPS (counts per second) value.</summary>
public sealed record MeasurementUploadRecord(
    int CaptureNumber,
    DateTimeOffset StartTime,
    DateTimeOffset EndTime,
    int SampleCount,
    decimal? DepthFrom,
    decimal? DepthTo,
    long? TsMs,
    double? Count0,
    double? Count0Raw,
    double? Hdm,
    double? HdmRaw,
    double? DoseRate);

/// <summary><see cref="AlreadyUploaded"/>: the same dataset was stored before (e.g. a retry after a timeout), nothing was inserted.</summary>
public sealed record MeasurementUploadResponse(long UploadId, int RecordCount, bool AlreadyUploaded, DateTimeOffset UploadedAt);

/// <param name="timeout">Limit for one upload (default <see cref="DefaultTimeout"/>); shorter in tests.</param>
public sealed class MeasurementUploadClient(ApiClient api, TimeSpan? timeout = null)
{
    public const string Path = "/api/measurements/upload";

    // Up to 10,000 rows in one stored-procedure call, often over a slow field connection: the 5 s default is too short.
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(60);

    public Task<ApiResult<MeasurementUploadResponse>> UploadAsync(MeasurementUploadRequest request, CancellationToken cancellationToken) =>
        api.PostAsync<MeasurementUploadResponse>(Path, request, cancellationToken, timeout ?? DefaultTimeout);
}
