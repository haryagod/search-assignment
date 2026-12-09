using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;
using SearchApi.OpenSearch;
using SearchApi.Search;

namespace SearchApi.Evaluation;

public sealed record EvaluationReport(
    int Queries,
    int Depth,
    IReadOnlyList<RunSummary> Runs,
    IReadOnlyList<QueryOutcome> PerQuery,
    string MarkdownTable);

public sealed record RunSummary(string Run, double? KeywordWeight, double Mrr, double NdcgAt5);

public sealed record QueryOutcome(string Id, string Query, IReadOnlyDictionary<string, QueryScore> Runs);

public sealed record QueryScore(double ReciprocalRank, double NdcgAt5, IReadOnlyList<RankedDoc> Top5, IReadOnlyList<string> Missed);

public sealed record RankedDoc(string DocId, int Grade);

public sealed class EvaluationService(
    SearchService search,
    IOptions<EvaluationOptions> evaluationOptions,
    IOptions<SearchOptions> searchOptions,
    IOptions<OpenSearchOptions> openSearchOptions)
{
    private const int Depth = 10;
    private const int NdcgCutoff = 5;
    private static readonly double[] SweepWeights = [0.1, 0.2, 0.3, 0.4, 0.5, 0.6, 0.7, 0.8, 0.9];

    private static readonly JsonSerializerOptions QueryJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
    };

    public async Task<EvaluationReport> RunAsync(bool sweepWeights, CancellationToken ct)
    {
        var queries = await LoadQueriesAsync(ct);
        var pipeline = JsonNode.Parse(await File.ReadAllTextAsync(ResolvePath(searchOptions.Value.SearchPipelinePath), ct))!.AsObject();
        var configuredWeight = KeywordWeightOf(pipeline);

        var runs = new List<(string Name, double? Weight, SearchVariant Variant)>
        {
            ("keyword", null, new SearchVariant(SearchMode.Keyword)),
            ("semantic", null, new SearchVariant(SearchMode.Semantic)),
            ($"hybrid {Label(configuredWeight)} (configured)", configuredWeight, SearchVariant.Default),
        };
        if (sweepWeights)
        {
            // temporary pipeline per request, the stored one is not touched
            runs.AddRange(SweepWeights.Select(w =>
                ($"hybrid {Label(w)}", (double?)w, new SearchVariant(SearchMode.Hybrid, WithKeywordWeight(pipeline, w)))));
        }

        var summaries = new List<RunSummary>();
        var perQuery = queries.ToDictionary(q => q.Id, _ => new Dictionary<string, QueryScore>());

        for (var run = 0; run < runs.Count; run++)
        {
            var (name, weight, variant) = runs[run];
            var scores = new List<QueryScore>();
            foreach (var query in queries)
            {
                var score = await ScoreAsync(query, variant, ct);
                scores.Add(score);
                if (run < 3) // per-query details only for keyword, semantic and configured hybrid
                    perQuery[query.Id][name] = score;
            }

            summaries.Add(new RunSummary(name, weight,
                Math.Round(scores.Average(s => s.ReciprocalRank), 3),
                Math.Round(scores.Average(s => s.NdcgAt5), 3)));
        }

        return new EvaluationReport(
            queries.Count,
            Depth,
            summaries,
            queries.Select(q => new QueryOutcome(q.Id, q.Query, perQuery[q.Id])).ToList(),
            ToMarkdown(summaries));
    }

    private async Task<QueryScore> ScoreAsync(EvaluationQuery query, SearchVariant variant, CancellationToken ct)
    {
        var request = new SearchRequest(query.Query, new SearchUser(query.Groups ?? evaluationOptions.Value.DefaultGroups),
            Size: Depth);
        var response = await search.SearchAsync(request, variant, ct);
        var ranked = response.Results.Select(r => r.DocId).ToList();

        return new QueryScore(
            Math.Round(RelevanceMetrics.ReciprocalRank(ranked, query.Relevant), 3),
            Math.Round(RelevanceMetrics.Ndcg(ranked, query.Relevant, NdcgCutoff), 3),
            ranked.Take(NdcgCutoff).Select(id => new RankedDoc(id, query.Relevant.GetValueOrDefault(id))).ToList(),
            query.Relevant.Keys.Where(id => !ranked.Contains(id)).ToList());
    }

    private async Task<List<EvaluationQuery>> LoadQueriesAsync(CancellationToken ct)
    {
        List<EvaluationQuery> queries;
        await using (var stream = File.OpenRead(ResolvePath(evaluationOptions.Value.QueriesPath)))
        {
            queries = await JsonSerializer.DeserializeAsync<List<EvaluationQuery>>(stream, QueryJson, ct)
                      ?? throw new InvalidDataException("The evaluation file contains no queries.");
        }

        var docIds = JsonNode.Parse(await File.ReadAllTextAsync(ResolvePath(openSearchOptions.Value.DocumentsPath), ct))!
            .AsArray().Select(doc => doc!["id"]!.GetValue<string>()).ToHashSet();

        // a typo in a doc id would otherwise just score 0
        var problems = new List<string>();
        foreach (var duplicate in queries.GroupBy(q => q.Id).Where(g => g.Count() > 1))
            problems.Add($"query id '{duplicate.Key}' is used {duplicate.Count()} times");
        foreach (var query in queries)
        {
            if (query.Relevant.Count == 0)
                problems.Add($"'{query.Id}' has no relevant documents");
            problems.AddRange(query.Relevant.Keys.Where(id => !docIds.Contains(id))
                .Select(id => $"'{query.Id}' names unknown document '{id}'"));
            problems.AddRange(query.Relevant.Where(kv => kv.Value is < 1 or > 2)
                .Select(kv => $"'{query.Id}' grades '{kv.Key}' {kv.Value}; grades are 1 or 2"));
        }

        return problems.Count == 0
            ? queries
            : throw new InvalidDataException($"The evaluation queries are invalid: {string.Join("; ", problems)}.");
    }

    // weights are [keyword, vector]
    private static JsonArray WeightsOf(JsonObject pipeline) =>
        pipeline["phase_results_processors"]![0]!["normalization-processor"]!["combination"]!["parameters"]!["weights"]!.AsArray();

    private static double KeywordWeightOf(JsonObject pipeline) => WeightsOf(pipeline)[0]!.GetValue<double>();

    private static JsonObject WithKeywordWeight(JsonObject pipeline, double keywordWeight)
    {
        var copy = pipeline.DeepClone().AsObject();
        copy.Remove("description");
        var weights = WeightsOf(copy);
        weights[0] = keywordWeight;
        weights[1] = Math.Round(1 - keywordWeight, 2);
        return copy;
    }

    private static string Label(double keywordWeight) =>
        string.Create(CultureInfo.InvariantCulture, $"{keywordWeight:0.0}/{1 - keywordWeight:0.0}");

    private static string ToMarkdown(IReadOnlyList<RunSummary> runs)
    {
        var table = new StringBuilder()
            .AppendLine("| Search (hybrid weights: keyword/vector) | MRR@10 | nDCG@5 |")
            .AppendLine("|---|---:|---:|");
        foreach (var run in runs)
            table.AppendLine(CultureInfo.InvariantCulture, $"| {run.Run} | {run.Mrr:0.000} | {run.NdcgAt5:0.000} |");
        return table.ToString();
    }

    private static string ResolvePath(string path) =>
        Path.IsPathRooted(path) ? path : Path.Combine(AppContext.BaseDirectory, path);
}
