using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;

namespace Frontend.Api;

/// <summary>
/// The single HTTP client for the backend. Every request raises <see cref="Reached"/>, which feeds the sidebar
/// Online/Offline indicator. Continuations run on the caller's context, so results arrive on the UI thread.
/// </summary>
public sealed class ApiClient : IDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly HttpClient http;
    private readonly TimeSpan defaultTimeout;

    // A backend host that silently drops connections (another network, no VPN) fails after this long instead of after
    // the whole request timeout, so the sidebar and the drillhole lists never wait a minute on a dead address.
    public static readonly TimeSpan MaxConnectTimeout = TimeSpan.FromSeconds(3);

    public ApiClient(ApiSettings settings, HttpMessageHandler? handler = null)
    {
        http = handler is null
            ? new HttpClient(new SocketsHttpHandler
            {
                ConnectTimeout = settings.RequestTimeout < MaxConnectTimeout ? settings.RequestTimeout : MaxConnectTimeout
            })
            : new HttpClient(handler);
        http.BaseAddress = new Uri(settings.BaseUrl);
        // Each request carries its own limit (WithTimeoutAsync). HttpClient.Timeout would cap every request at the
        // default, so a longer limit asked for by a caller (Refresh, Data Viewer, upload) could never take effect.
        http.Timeout = Timeout.InfiniteTimeSpan;
        defaultTimeout = settings.RequestTimeout;
        BaseUrl = settings.BaseUrl;
    }

    public string BaseUrl { get; }

    /// <summary>Raised after every request: true when any HTTP response arrived (even an error status).</summary>
    public event Action<bool>? Reached;

    /// <param name="showProblemDetail">Show the endpoint's user-facing ProblemDetails text instead of "Backend error &lt;status&gt;".</param>
    /// <param name="timeout">The limit for this request (default API_TIMEOUT_SECONDS); elapsing counts as "did not respond in time".</param>
    public Task<ApiResult<T>> GetAsync<T>(string path, CancellationToken cancellationToken, bool showProblemDetail = false, TimeSpan? timeout = null) =>
        WithTimeoutAsync(token => SendAsync<T>(t => http.GetAsync(path, t), showProblemDetail, token), timeout ?? defaultTimeout, cancellationToken);

    // POST errors carry user-facing ProblemDetails (validation/duplicate messages), so they are shown as-is.
    /// <param name="timeout">The limit for this request (default API_TIMEOUT_SECONDS).</param>
    public Task<ApiResult<T>> PostAsync<T>(string path, object body, CancellationToken cancellationToken, TimeSpan? timeout = null) =>
        WithTimeoutAsync(token => SendAsync<T>(t => http.PostAsJsonAsync(path, body, Json, t), showProblemDetail: true, token),
            timeout ?? defaultTimeout, cancellationToken);

    // Cancelled by the caller: throws as usual. Cancelled by the limit: an Unreachable result.
    private async Task<ApiResult<T>> WithTimeoutAsync<T>(
        Func<CancellationToken, Task<ApiResult<T>>> request, TimeSpan timeout, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeout);

        try
        {
            return await request(limit.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            Reached?.Invoke(false);
            return ApiResult<T>.Failed(ApiStatus.Unreachable, "Backend did not respond in time.");
        }
    }

    private async Task<ApiResult<T>> SendAsync<T>(
        Func<CancellationToken, Task<HttpResponseMessage>> send, bool showProblemDetail, CancellationToken cancellationToken)
    {
        HttpResponseMessage response;

        try
        {
            response = await send(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException)
        {
            // Refused connection, network failure, or the connect timeout elapsing (TaskCanceledException).
            Reached?.Invoke(false);
            return ApiResult<T>.Failed(ApiStatus.Unreachable, error is TaskCanceledException ? "Backend did not respond in time." : "Backend is offline.");
        }

        Reached?.Invoke(true);

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                var detail = showProblemDetail ? await ProblemDetailAsync(response, cancellationToken) : null;
                return ApiResult<T>.Failed(ApiStatus.HttpError, detail ?? $"Backend error {(int)response.StatusCode} ({response.ReasonPhrase}).",
                    (int)response.StatusCode);
            }

            try
            {
                return await response.Content.ReadFromJsonAsync<T>(Json, cancellationToken) is { } value
                    ? ApiResult<T>.Ok(value)
                    : ApiResult<T>.Failed(ApiStatus.InvalidResponse, "Backend returned no data.");
            }
            catch (Exception error) when (error is JsonException or HttpRequestException or System.IO.IOException)
            {
                return ApiResult<T>.Failed(ApiStatus.InvalidResponse, "Backend returned unexpected data.");
            }
        }
    }

    // "detail" of an application/problem+json answer, else the first model-validation error; null when there is none.
    private static async Task<string?> ProblemDetailAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.Content.Headers.ContentType?.MediaType != "application/problem+json")
        {
            return null;
        }

        try
        {
            using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            var root = problem.RootElement;

            if (root.TryGetProperty("detail", out var detail) && detail.ValueKind == JsonValueKind.String)
            {
                return detail.GetString();
            }

            if (root.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Object)
            {
                return errors.EnumerateObject().SelectMany(e => e.Value.EnumerateArray()).Select(m => m.GetString()).FirstOrDefault();
            }

            return null;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or HttpRequestException or System.IO.IOException)
        {
            return null;
        }
    }

    // HEAD to the base URL: any HTTP answer, even 404/405, counts as reachable.
    public async Task<bool> ProbeAsync(CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(defaultTimeout);

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Head, "");
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException)
        {
            Reached?.Invoke(false);
            return false;
        }

        Reached?.Invoke(true);
        return true;
    }

    public void Dispose() => http.Dispose();
}
