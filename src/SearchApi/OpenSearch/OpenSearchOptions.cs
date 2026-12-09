using System.ComponentModel.DataAnnotations;

namespace SearchApi.OpenSearch;

public sealed class OpenSearchOptions
{
    public const string Section = "OpenSearch";

    [Required]
    public required Uri Url { get; init; }

    // real indices are named {alias}-yyyyMMdd-HHmmssfff
    [Required, RegularExpression("^[a-z0-9_-]+$")]
    public required string IndexAlias { get; init; }

    [Required]
    public required string IndexDefinitionPath { get; init; }

    [Required]
    public required string DocumentsPath { get; init; }

    [Range(1, 5000)]
    public int BulkBatchSize { get; init; } = 200;

    [Range(1, 300)]
    public int RequestTimeoutSeconds { get; init; } = 60;
}
