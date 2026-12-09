using Microsoft.AspNetCore.Mvc;
using SearchApi.Search;

namespace SearchApi.Controllers;

[ApiController]
[Route("suggest")]
[Tags("Search")]
public class SuggestController : ControllerBase
{
    private readonly SuggestService _suggest;

    public SuggestController(SuggestService suggest)
    {
        _suggest = suggest;
    }

    [HttpGet]
    [EndpointSummary("Title autocomplete, e.g. ?q=aquashield de&groups=all-sales (repeat groups for more than one)")]
    [ProducesResponseType<IReadOnlyList<Suggestion>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<IReadOnlyList<Suggestion>>> Get(
        [FromQuery(Name = "q")] string? prefix,
        [FromQuery(Name = "groups")] string[]? groups,
        CancellationToken ct,
        [FromQuery(Name = "size")] int size = 5)
    {
        groups ??= [];
        var errors = SuggestService.Validate(prefix, groups, size);
        if (errors.Count > 0)
            return this.ValidationProblemFor(errors);

        return Ok(await _suggest.SuggestAsync(prefix!.Trim(), groups, size, ct));
    }
}
