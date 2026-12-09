using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using SearchApi.OpenSearch;

namespace SearchApi.Controllers;

[ApiController]
[Route("health")]
[Tags("Health")]
public class HealthController : ControllerBase
{
    private readonly OpenSearchGateway _openSearch;
    private readonly OpenSearchOptions _options;

    public HealthController(OpenSearchGateway openSearch, IOptions<OpenSearchOptions> options)
    {
        _openSearch = openSearch;
        _options = options.Value;
    }

    [HttpGet]
    [EndpointSummary("API status, OpenSearch status and number of indexed chunks")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Get(CancellationToken ct)
    {
        try
        {
            var health = JsonNode.Parse((await _openSearch.GetAsync("_cluster/health", ct)).Body)!;
            var count = await _openSearch.GetAsync($"{_options.IndexAlias}/_count", ct, allowNotFound: true);
            int? chunks = count.HttpStatusCode == 404 ? null : JsonNode.Parse(count.Body)!["count"]!.GetValue<int>();

            var clusterStatus = health["status"]!.GetValue<string>();
            var body = new
            {
                Status = clusterStatus == "red" ? "unhealthy" : "healthy",
                OpenSearch = clusterStatus,
                Alias = _options.IndexAlias,
                IndexedChunks = chunks,
            };
            return clusterStatus == "red" ? StatusCode(StatusCodes.Status503ServiceUnavailable, body) : Ok(body);
        }
        catch (OpenSearchRequestException e)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new { Status = "unhealthy", Error = e.Message });
        }
    }
}
