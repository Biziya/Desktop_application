namespace Backend.Models.Measurement;

public sealed record UploadedDrillholeResponse(
    string HoleId,
    string ProjectCode,
    string Campaign,
    int UploadCount,
    int RecordCount,
    DateTimeOffset LastUploadedAt,
    string Operator = "",
    string Notes = "");

/// <summary>Count0 is CPS; device values may be null.</summary>
public sealed record UploadedRecordResponse(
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
    string Operator,
    DateTimeOffset UploadedAt);

/// <summary>One drillhole for the Data Viewer: its latest upload's details (null when nothing was uploaded) and its rows.</summary>
public sealed record UploadedDrillholeDetailResponse(
    UploadedDrillholeResponse? Summary,
    IReadOnlyList<UploadedRecordResponse> Records);
