using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;
using SearchApi.Embeddings;
using SearchApi.OpenSearch;

namespace SearchApi.Search;

public sealed class SearchService(
    OpenSearchGateway openSearch,
    EmbeddingModelService embeddingModel,
    IOptions<SearchOptions> searchOptions,
    IOptions<OpenSearchOptions> openSearchOptions,
    ILogger<SearchService> logger)
{
    private static readonly string[] FacetFields = ["content_type", "products", "sales_stage", "industries"];

    private static readonly string[] KeywordFields = ["title^3", "summary^2", "chunk_text"];

    public Task<SearchResponse> SearchAsync(SearchRequest request, CancellationToken ct) =>
        SearchAsync(request, SearchVariant.Default, ct);

    public async Task<SearchResponse> SearchAsync(SearchRequest request, SearchVariant variant, CancellationToken ct)
    {
        var modelId = variant.Mode == SearchMode.Keyword
            ? null
            : await embeddingModel.GetModelIdAsync(ct)
              ?? throw new SearchNotReadyException("No embedding model yet. Run POST /admin/reindex first.");

        string body;
        try
        {
            body = await SendAsync(BuildQuery(request, variant, modelId), variant, ct);
        }
        catch (OpenSearchRequestException e) when (modelId is not null && EmbeddingModelService.IsModelUnavailable(e))
        {
            // usually OpenSearch was restarted and the model got unloaded
            logger.LogWarning("Embedding model unavailable; deploying it again and retrying the search");
            modelId = await embeddingModel.EnsureReadyAsync(ct);
            body = await SendAsync(BuildQuery(request, variant, modelId), variant, ct);
        }

        return ParseResponse(request, JsonNode.Parse(body)!);
    }

    private async Task<string> SendAsync(JsonObject query, SearchVariant variant, CancellationToken ct)
    {
        var pipeline = variant.Mode == SearchMode.Hybrid && variant.TemporaryPipeline is null
            ? searchOptions.Value.SearchPipeline
            : null;

        try
        {
            var response = await openSearch.SearchAsync(
                openSearchOptions.Value.IndexAlias, query.ToJsonString(), pipeline, ct);
            return response.Body;
        }
        catch (OpenSearchRequestException e) when (e.StatusCode == 404)
        {
            throw new SearchNotReadyException("The search index or search pipeline does not exist yet. Run POST /admin/reindex first.");
        }
    }

    internal JsonObject BuildQuery(SearchRequest request, SearchVariant variant, string? modelId)
    {
        var query = new JsonObject
        {
            ["from"] = (request.Page - 1) * request.Size,
            ["size"] = request.Size,
            ["_source"] = new JsonArray("doc_id", "chunk_no", "title", "summary", "content_type", "products", "updated_at"),
            ["query"] = variant.Mode switch
            {
                SearchMode.Hybrid => BuildHybridQuery(request, modelId!),
                SearchMode.Keyword => new JsonObject
                {
                    ["bool"] = new JsonObject
                    {
                        ["must"] = BuildKeywordQuery(request.Query),
                        ["filter"] = BuildFilters(request),
                    },
                },
                SearchMode.Semantic => BuildVectorQuery(request.Query, modelId!, BuildFilter(request)),
                _ => throw new ArgumentOutOfRangeException(nameof(variant)),
            },
            // one hit per document (its best chunk)
            ["collapse"] = new JsonObject { ["field"] = "doc_id" },
            ["highlight"] = new JsonObject
            {
                ["encoder"] = "html",
                ["pre_tags"] = new JsonArray("<em>"),
                ["post_tags"] = new JsonArray("</em>"),
                ["fields"] = new JsonObject
                {
                    ["chunk_text"] = new JsonObject
                    {
                        ["fragment_size"] = 200,
                        ["number_of_fragments"] = 1,
                        ["no_match_size"] = 200, // semantic-only hits have no matched words
                    },
                },
            },
            ["aggs"] = BuildAggregations(),
        };

        if (variant.TemporaryPipeline is not null)
            query["search_pipeline"] = variant.TemporaryPipeline.DeepClone();

        return query;
    }

    private JsonObject BuildHybridQuery(SearchRequest request, string modelId) => new()
    {
        ["hybrid"] = new JsonObject
        {
            ["pagination_depth"] = searchOptions.Value.PaginationDepth,
            ["filter"] = BuildFilter(request),
            // keep this order, the pipeline weights are [keyword, vector]
            ["queries"] = new JsonArray(BuildKeywordQuery(request.Query), BuildVectorQuery(request.Query, modelId)),
        },
    };

    private static JsonObject BuildFilter(SearchRequest request) =>
        new() { ["bool"] = new JsonObject { ["filter"] = BuildFilters(request) } };

    private static JsonArray BuildFilters(SearchRequest request)
    {
        var filters = AccessFilter.For(request.User.Groups);

        var f = request.Filters;
        if (f is not null)
        {
            foreach (var (field, values) in new[]
                     {
                         ("content_type", f.ContentType), ("products", f.Products), ("industries", f.Industries),
                         ("personas", f.Personas), ("sales_stage", f.SalesStage), ("region", f.Region),
                         ("language", f.Language),
                     })
            {
                if (values is { Length: > 0 })
                    filters.Add(AccessFilter.Terms(field, values));
            }
        }

        return filters;
    }

    // BM25 with freshness and popularity boosts. The vector side gets no boosts.
    private static JsonObject BuildKeywordQuery(string text) => new()
    {
        ["function_score"] = new JsonObject
        {
            ["query"] = new JsonObject
            {
                ["multi_match"] = new JsonObject { ["query"] = text, ["fields"] = new JsonArray(KeywordFields.Select(f => (JsonNode)f).ToArray()) },
            },
            ["functions"] = new JsonArray
            {
                new JsonObject
                {
                    ["gauss"] = new JsonObject
                    {
                        ["updated_at"] = new JsonObject
                        {
                            ["origin"] = "now", ["offset"] = "30d", ["scale"] = "365d", ["decay"] = 0.5,
                        },
                    },
                },
                new JsonObject
                {
                    ["field_value_factor"] = new JsonObject
                    {
                        ["field"] = "view_count", ["modifier"] = "log2p", ["missing"] = 0,
                    },
                },
            },
            ["score_mode"] = "multiply",
            ["boost_mode"] = "multiply",
        },
    };

    // filter is only passed for semantic-only search; in hybrid the hybrid filter applies.
    // Putting it inside the neural query makes it a k-NN pre-filter.
    private JsonObject BuildVectorQuery(string text, string modelId, JsonObject? filter = null)
    {
        var neural = new JsonObject
        {
            ["query_text"] = text,
            ["model_id"] = modelId,
            ["k"] = searchOptions.Value.NeuralK,
        };
        if (filter is not null)
            neural["filter"] = filter;

        return new JsonObject { ["neural"] = new JsonObject { ["chunk_embedding"] = neural } };
    }

    // collapse doesn't affect aggregations, so count distinct doc_ids instead of chunks
    private static JsonObject BuildAggregations()
    {
        var aggs = new JsonObject { ["total_documents"] = Cardinality("doc_id") };
        foreach (var field in FacetFields)
        {
            aggs[field] = new JsonObject
            {
                ["terms"] = new JsonObject { ["field"] = field, ["size"] = 20 },
                ["aggs"] = new JsonObject { ["documents"] = Cardinality("doc_id") },
            };
        }

        return aggs;
    }

    private static SearchResponse ParseResponse(SearchRequest request, JsonNode response)
    {
        var results = response["hits"]!["hits"]!.AsArray()
            .Select(hit =>
            {
                var source = hit!["_source"]!;
                return new SearchResult(
                    DocId: source["doc_id"]!.GetValue<string>(),
                    Title: source["title"]!.GetValue<string>(),
                    ContentType: source["content_type"]!.GetValue<string>(),
                    Summary: source["summary"]!.GetValue<string>(),
                    Snippet: hit["highlight"]?["chunk_text"]?[0]?.GetValue<string>() ?? "",
                    Score: Math.Round(hit["_score"]!.GetValue<double>(), 4),
                    UpdatedAt: DateOnly.Parse(source["updated_at"]!.GetValue<string>()),
                    Products: source["products"]!.Deserialize<string[]>()!,
                    ChunkNo: source["chunk_no"]!.GetValue<int>());
            })
            .ToList();

        var aggs = response["aggregations"]!;
        var facets = FacetFields.ToDictionary(
            field => field,
            IReadOnlyList<FacetValue> (field) => aggs[field]!["buckets"]!.AsArray()
                .Select(b => new FacetValue(b!["key"]!.GetValue<string>(), b["documents"]!["value"]!.GetValue<long>()))
                .OrderByDescending(v => v.Count)
                .ToList());

        return new SearchResponse(
            Query: request.Query,
            Page: request.Page,
            Size: request.Size,
            TotalDocuments: aggs["total_documents"]!["value"]!.GetValue<long>(),
            TookMs: response["took"]!.GetValue<long>(),
            Results: results,
            Facets: facets);
    }

    private static JsonObject Cardinality(string field) =>
        new() { ["cardinality"] = new JsonObject { ["field"] = field } };
}

public sealed class SearchNotReadyException(string message) : Exception(message);
