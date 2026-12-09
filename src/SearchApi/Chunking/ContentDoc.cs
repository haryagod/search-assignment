namespace SearchApi.Chunking;

public sealed record ContentDoc(
    string Id,
    string Title,
    string Summary,
    string Body,
    string ContentType,
    string[] Products,
    string[] Industries,
    string[] Personas,
    string[] SalesStage,
    string Region,
    string Language,
    string Status,
    DateOnly UpdatedAt,
    int ViewCount,
    int ShareCount,
    string[] AllowedGroups,
    string[] Tags);
