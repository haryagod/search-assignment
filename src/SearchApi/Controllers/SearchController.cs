using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using SearchApi.Search;

namespace SearchApi.Controllers;

[ApiController]
[Route("search")]
[Tags("Search")]
public class SearchController : ControllerBase
{
    private readonly SearchService _search;
    private readonly SearchOptions _options;

    public SearchController(SearchService search, IOptions<SearchOptions> options)
    {
        _search = search;
        _options = options.Value;
    }

    [HttpPost]
    [EndpointSummary("Hybrid search (keyword + semantic) with filters, permissions, facets and snippets")]
    [ProducesResponseType<SearchResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<SearchResponse>> Post([FromBody] SearchRequest request, CancellationToken ct)
    {
        var errors = SearchRequestValidator.Validate(request, _options);
        if (errors.Count > 0)
            return this.ValidationProblemFor(errors);

        return Ok(await _search.SearchAsync(request with { Query = request.Query.Trim() }, ct));
    }
}
