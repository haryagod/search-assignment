using System.Text.Json.Serialization;

namespace SearchApi.Chunking;

// One OpenSearch document. Carries a copy of the parent's metadata so filters and facets work per chunk.
public sealed record Chunk
{
    [JsonIgnore] // used as _id, not stored in _source
    public string ChunkId => $"{DocId}#{ChunkNo}";

    public required string DocId { get; init; }
    public required int ChunkNo { get; init; }
    public required int ChunkCount { get; init; }

    public required string ChunkText { get; init; }

    // title + chunk text, this is what gets embedded
    public required string EmbeddingText { get; init; }

    public required string Title { get; init; }
    public required string Summary { get; init; }
    public required string ContentType { get; init; }
    public required string[] Products { get; init; }
    public required string[] Industries { get; init; }
    public required string[] Personas { get; init; }
    public required string[] SalesStage { get; init; }
    public required string Region { get; init; }
    public required string Language { get; init; }
    public required string Status { get; init; }
    public required DateOnly UpdatedAt { get; init; }
    public required int ViewCount { get; init; }
    public required int ShareCount { get; init; }
    public required string[] AllowedGroups { get; init; }
    public required string[] Tags { get; init; }
}
