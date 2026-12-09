namespace SearchApi.Search;

// TODO: in production take the groups from the user's token, not from the request body
public sealed record SearchRequest(
    string Query,
    SearchUser User,
    SearchFilters? Filters = null,
    int Page = 1,
    int Size = 10);

// values are OR-ed within a field, AND-ed across fields
public sealed record SearchFilters(
    string[]? ContentType = null,
    string[]? Products = null,
    string[]? Industries = null,
    string[]? Personas = null,
    string[]? SalesStage = null,
    string[]? Region = null,
    string[]? Language = null);

public sealed record SearchUser(string[] Groups);

public sealed record SearchResponse(
    string Query,
    int Page,
    int Size,
    long TotalDocuments,
    long TookMs,
    IReadOnlyList<SearchResult> Results,
    IReadOnlyDictionary<string, IReadOnlyList<FacetValue>> Facets);

public sealed record SearchResult(
    string DocId,
    string Title,
    string ContentType,
    string Summary,
    string Snippet,
    double Score,
    DateOnly UpdatedAt,
    string[] Products,
    int ChunkNo);

public sealed record FacetValue(string Value, long Count);
