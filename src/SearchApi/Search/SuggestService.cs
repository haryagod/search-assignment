using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;
using SearchApi.OpenSearch;

namespace SearchApi.Search;

public sealed record Suggestion(string DocId, string Title, string ContentType);

public sealed class SuggestService(OpenSearchGateway openSearch, IOptions<OpenSearchOptions> options)
{
    public const int MaxPrefixLength = 100;
    public const int MaxSize = 10;

    public async Task<IReadOnlyList<Suggestion>> SuggestAsync(string prefix, string[] groups, int size, CancellationToken ct)
    {
        var query = new JsonObject
        {
            ["size"] = size,
            ["_source"] = new JsonArray("doc_id", "title", "content_type"),
            ["query"] = new JsonObject
            {
                ["bool"] = new JsonObject
                {
                    ["must"] = new JsonObject
                    {
                        ["multi_match"] = new JsonObject
                        {
                            ["query"] = prefix,
                            ["type"] = "bool_prefix",
                            ["operator"] = "and", // with "or", "aquashield de" matches any title containing "de..."
                            ["fields"] = new JsonArray("title.suggest", "title.suggest._2gram", "title.suggest._3gram"),
                        },
                    },
                    ["filter"] = AccessFilter.For(groups),
                },
            },
            ["collapse"] = new JsonObject { ["field"] = "doc_id" },
            // 2025 and 2026 deck titles score the same, newest should win
            ["sort"] = new JsonArray("_score", new JsonObject { ["updated_at"] = "desc" }),
        };

        string body;
        try
        {
            body = (await openSearch.SearchAsync(options.Value.IndexAlias, query.ToJsonString(), searchPipeline: null, ct)).Body;
        }
        catch (OpenSearchRequestException e) when (e.StatusCode == 404)
        {
            throw new SearchNotReadyException("The search index does not exist yet. Run POST /admin/reindex first.");
        }

        return JsonNode.Parse(body)!["hits"]!["hits"]!.AsArray()
            .Select(hit => hit!["_source"]!)
            .Select(source => new Suggestion(
                source["doc_id"]!.GetValue<string>(),
                source["title"]!.GetValue<string>(),
                source["content_type"]!.GetValue<string>()))
            .ToList();
    }

    public static Dictionary<string, string[]> Validate(string? prefix, string[] groups, int size)
    {
        var errors = new Dictionary<string, string[]>();

        if (string.IsNullOrWhiteSpace(prefix))
            errors["q"] = ["Type at least one character."];
        else if (prefix.Length > MaxPrefixLength)
            errors["q"] = [$"At most {MaxPrefixLength} characters."];

        if (groups.Length == 0 || groups.Any(string.IsNullOrWhiteSpace))
            errors["groups"] = ["At least one group, and no empty names."];

        if (size is < 1 or > MaxSize)
            errors["size"] = [$"Between 1 and {MaxSize}."];

        return errors;
    }
}
