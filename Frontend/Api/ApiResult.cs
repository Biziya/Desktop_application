namespace Frontend.Api;

public enum ApiStatus
{
    Ok,

    /// <summary>No answer: connection refused, network failure or timeout.</summary>
    Unreachable,

    /// <summary>The backend is online but returned an error status.</summary>
    HttpError,

    /// <summary>The backend answered, but not with the expected JSON.</summary>
    InvalidResponse
}

/// <summary>Typed outcome of one request. <see cref="Value"/> is set only when <see cref="Status"/> is Ok.</summary>
/// <param name="HttpStatus">The HTTP status code when the backend answered with an error status.</param>
public sealed record ApiResult<T>(ApiStatus Status, T? Value, string Error, int? HttpStatus = null)
{
    public bool IsOk => Status == ApiStatus.Ok;

    public static ApiResult<T> Ok(T value) => new(ApiStatus.Ok, value, "");

    public static ApiResult<T> Failed(ApiStatus status, string error, int? httpStatus = null) => new(status, default, error, httpStatus);
}
