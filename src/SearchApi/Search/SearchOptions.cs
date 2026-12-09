using System.ComponentModel.DataAnnotations;

namespace SearchApi.Search;

public sealed class SearchOptions
{
    public const string Section = "Search";

    [Required, RegularExpression("^[a-z0-9_-]+$")]
    public required string SearchPipeline { get; init; }

    [Required]
    public required string SearchPipelinePath { get; init; }

    // neural sub-query always returns k chunks, so a high k also pulls weak matches into totals/facets
    [Range(1, 1000)]
    public int NeuralK { get; init; } = 50;

    [Range(10, 1000)]
    public int PaginationDepth { get; init; } = 100;

    [Range(1, 100)]
    public int MaxPageSize { get; init; } = 50;
}
