using System.Text.Json.Nodes;

namespace SearchApi.Search;

public enum SearchMode
{
    Hybrid,
    Keyword,
    Semantic,
}

// /search always uses Default. The other modes and the temporary pipeline are only used by the evaluation.
public sealed record SearchVariant(SearchMode Mode, JsonObject? TemporaryPipeline = null)
{
    public static readonly SearchVariant Default = new(SearchMode.Hybrid);
}
