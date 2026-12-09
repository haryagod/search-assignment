using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using SearchApi.Chunking;
using SearchApi.Evaluation;
using SearchApi.Indexing;

namespace SearchApi.Controllers;

[ApiController]
[Route("admin")]
[Tags("Admin")]
public class AdminController : ControllerBase
{
    private readonly IndexingService _indexing;
    private readonly EvaluationService _evaluation;
    private readonly ChunkerOptions _chunkerDefaults;

    public AdminController(IndexingService indexing, EvaluationService evaluation, IOptions<ChunkerOptions> chunkerDefaults)
    {
        _indexing = indexing;
        _evaluation = evaluation;
        _chunkerDefaults = chunkerDefaults.Value;
    }

    [HttpPost("reindex")]
    [EndpointSummary("Re-index data/docs.json into a new index and swap the alias (first run also sets up the model)")]
    [ProducesResponseType<ReindexResult>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ReindexResult>> Reindex(CancellationToken ct)
    {
        var result = await _indexing.TryReindexAsync(ct);
        if (result is null)
            return Problem("A re-index is already running.", statusCode: StatusCodes.Status409Conflict);

        return Ok(result);
    }

    [HttpPost("evaluate")]
    [EndpointSummary("Run eval/queries.json and report MRR@10 and nDCG@5 for keyword, semantic and hybrid")]
    [ProducesResponseType<EvaluationReport>(StatusCodes.Status200OK)]
    public async Task<ActionResult<EvaluationReport>> Evaluate(
        CancellationToken ct,
        [FromQuery(Name = "sweep_weights")] bool sweepWeights = true)
    {
        return Ok(await _evaluation.RunAsync(sweepWeights, ct));
    }

    [HttpPost("chunks/preview")]
    [EndpointSummary("Show how a document would be chunked (nothing is indexed)")]
    [ProducesResponseType<IReadOnlyList<Chunk>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    public ActionResult<IReadOnlyList<Chunk>> PreviewChunks(
        [FromBody] ContentDoc doc,
        [FromQuery(Name = "max_words")] int? maxWords,
        [FromQuery(Name = "overlap_words")] int? overlapWords)
    {
        var options = new ChunkerOptions
        {
            MaxWords = maxWords ?? _chunkerDefaults.MaxWords,
            OverlapWords = overlapWords ?? _chunkerDefaults.OverlapWords,
        };
        var errors = new List<ValidationResult>();
        if (!Validator.TryValidateObject(options, new ValidationContext(options), errors, validateAllProperties: true)
            || options.OverlapWords >= options.MaxWords)
            return Problem("max_words must be 20-190 and overlap_words 0-100 and smaller than max_words.",
                statusCode: StatusCodes.Status400BadRequest);

        return Ok(Chunker.Split(doc, options));
    }
}
