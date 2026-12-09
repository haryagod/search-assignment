using System.ComponentModel.DataAnnotations;

namespace SearchApi.Embeddings;

public sealed class EmbeddingModelOptions
{
    public const string Section = "EmbeddingModel";

    // one of the OpenSearch pretrained models
    [Required]
    public required string Name { get; init; }

    [Required]
    public required string Version { get; init; }

    [Required]
    public required string Format { get; init; }

    // optional: if empty the model is looked up by name (and registered the first time)
    public string? ModelId { get; init; }

    [Required, RegularExpression("^[a-z0-9_-]+$")]
    public required string IngestPipeline { get; init; }

    [Required]
    public required string IngestPipelinePath { get; init; }

    // local dev only, a real cluster has ML nodes or a remote model
    public bool AllowModelOnDataNodes { get; init; }

    // first registration downloads ~90 MB
    [Range(10, 1800)]
    public int SetupTimeoutSeconds { get; init; } = 300;
}
