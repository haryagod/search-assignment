using OpenSearch.Net;
using OsMethod = OpenSearch.Net.HttpMethod;

namespace SearchApi.OpenSearch;

// Thin wrapper over the low-level client: plain method + path + JSON body, like in Dev Tools.
// Every failure becomes an OpenSearchRequestException.
public sealed class OpenSearchGateway(IOpenSearchLowLevelClient client)
{
    public Task<StringResponse> GetAsync(string path, CancellationToken ct, bool allowNotFound = false) =>
        SendAsync(OsMethod.GET, path, body: null, ct, allowNotFound);

    public Task<StringResponse> PutAsync(string path, string body, CancellationToken ct) =>
        SendAsync(OsMethod.PUT, path, PostData.String(body), ct);

    public Task<StringResponse> PostAsync(string path, string? body, CancellationToken ct, bool allowNotFound = false) =>
        SendAsync(OsMethod.POST, path, body is null ? null : PostData.String(body), ct, allowNotFound);

    public Task<StringResponse> DeleteAsync(string path, CancellationToken ct, bool allowNotFound = false) =>
        SendAsync(OsMethod.DELETE, path, body: null, ct, allowNotFound);

    public async Task<StringResponse> SearchAsync(string index, string body, string? searchPipeline, CancellationToken ct)
    {
        var parameters = new SearchRequestParameters();
        if (searchPipeline is not null)
            parameters.SetQueryString("search_pipeline", searchPipeline);

        var response = await client.SearchAsync<StringResponse>(index, PostData.String(body), parameters, ct);
        return EnsureSuccess(response, OsMethod.POST, $"{index}/_search", allowNotFound: false);
    }

    // separate call because bulk has to go as application/x-ndjson
    public async Task<StringResponse> BulkAsync(string index, string ndjson, CancellationToken ct)
    {
        var response = await client.BulkAsync<StringResponse>(index, PostData.String(ndjson), ctx: ct);
        return EnsureSuccess(response, OsMethod.POST, $"{index}/_bulk", allowNotFound: false);
    }

    private async Task<StringResponse> SendAsync(
        OsMethod method, string path, PostData? body, CancellationToken ct, bool allowNotFound = false)
    {
        var response = await client.DoRequestAsync<StringResponse>(method, path, ct, body);
        return EnsureSuccess(response, method, path, allowNotFound);
    }

    private static StringResponse EnsureSuccess(StringResponse response, OsMethod method, string path, bool allowNotFound)
    {
        if (response.Success || (allowNotFound && response.HttpStatusCode == 404))
            return response;

        var detail = response.HttpStatusCode is null
            ? $"OpenSearch unreachable: {response.OriginalException?.Message}"
            : $"OpenSearch returned {response.HttpStatusCode}: {response.Body}";
        throw new OpenSearchRequestException($"{method} /{path} failed. {detail}", response.HttpStatusCode);
    }
}

public sealed class OpenSearchRequestException(string message, int? statusCode) : Exception(message)
{
    public int? StatusCode { get; } = statusCode;
}
