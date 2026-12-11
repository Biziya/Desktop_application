namespace Frontend.Api.CoreInformation.Drillholes;

public sealed class DrillholesClient(ApiClient api)
{
    public const string Path = "/api/core-information/drillholes";

    /// <param name="timeout">A shorter limit for this request (the silent list sync, a Refresh click).</param>
    public Task<ApiResult<IReadOnlyList<DrillholeResponse>>> GetAsync(CancellationToken cancellationToken, TimeSpan? timeout = null) =>
        api.GetAsync<IReadOnlyList<DrillholeResponse>>(Path, cancellationToken, timeout: timeout);
}
