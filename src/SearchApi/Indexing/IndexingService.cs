using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using SearchApi.Chunking;
using SearchApi.Embeddings;
using SearchApi.OpenSearch;
using SearchApi.Search;

namespace SearchApi.Indexing;

public sealed record ReindexResult(
    string Index,
    string Alias,
    string ModelId,
    int Documents,
    int Chunks,
    IReadOnlyList<string> PreviousIndices,
    IReadOnlyList<string> DeletedIndices,
    long ElapsedMs);

// Full re-index into a new index, then swap the alias. Keeps the previous index for rollback.
public sealed class IndexingService(
    OpenSearchGateway openSearch,
    EmbeddingModelService embeddingModel,
    IOptions<OpenSearchOptions> openSearchOptions,
    IOptions<EmbeddingModelOptions> modelOptions,
    IOptions<ChunkerOptions> chunkerOptions,
    IOptions<SearchOptions> searchOptions,
    TimeProvider time,
    ILogger<IndexingService> logger)
{
    // two re-indexes at once would fight over the alias
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task<ReindexResult?> TryReindexAsync(CancellationToken ct)
    {
        if (!await _gate.WaitAsync(TimeSpan.Zero, ct))
            return null;

        try
        {
            return await ReindexAsync(ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<ReindexResult> ReindexAsync(CancellationToken ct)
    {
        var stopwatch = Stopwatch.StartNew();
        var options = openSearchOptions.Value;

        var docs = await LoadDocumentsAsync(ResolvePath(options.DocumentsPath), ct);
        var chunks = docs.SelectMany(doc => Chunker.Split(doc, chunkerOptions.Value)).ToList();

        // the index uses the ingest pipeline as default_pipeline, so model + pipeline have to exist first
        var model = modelOptions.Value;
        var modelId = await embeddingModel.EnsureReadyAsync(ct);
        var pipeline = (await File.ReadAllTextAsync(ResolvePath(model.IngestPipelinePath), ct))
            .Replace("{{model_id}}", modelId);
        await openSearch.PutAsync($"_ingest/pipeline/{model.IngestPipeline}", pipeline, ct);

        var search = searchOptions.Value;
        await openSearch.PutAsync($"_search/pipeline/{search.SearchPipeline}",
            await File.ReadAllTextAsync(ResolvePath(search.SearchPipelinePath), ct), ct);

        var index = $"{options.IndexAlias}-{time.GetUtcNow():yyyyMMdd-HHmmssfff}";
        var definition = (await File.ReadAllTextAsync(ResolvePath(options.IndexDefinitionPath), ct))
            .Replace("{{ingest_pipeline}}", model.IngestPipeline);

        logger.LogInformation("Creating index {Index} for {Chunks} chunks from {Documents} documents",
            index, chunks.Count, docs.Count);
        await openSearch.PutAsync(index, definition, ct);

        List<string> previous;
        try
        {
            foreach (var batch in chunks.Chunk(options.BulkBatchSize))
                await BulkIndexAsync(index, batch, ct);

            await openSearch.PostAsync($"{index}/_refresh", body: null, ct);

            previous = await SwapAliasAsync(options.IndexAlias, index, ct);
        }
        catch
        {
            // alias wasn't moved yet, so just drop the half-built index
            logger.LogWarning("Re-index failed; deleting {Index}", index);
            await openSearch.DeleteAsync(index, CancellationToken.None, allowNotFound: true);
            throw;
        }

        logger.LogInformation("Alias {Alias} now points at {Index}", options.IndexAlias, index);

        // new index is already live here, don't fail the re-index because cleanup failed
        List<string> deleted;
        try
        {
            deleted = await DeleteOldIndicesAsync(options.IndexAlias, keep: [index, .. previous], ct);
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "Re-index succeeded, but deleting old indices failed");
            deleted = [];
        }

        return new ReindexResult(index, options.IndexAlias, modelId, docs.Count, chunks.Count, previous, deleted,
            stopwatch.ElapsedMilliseconds);
    }

    private static async Task<List<ContentDoc>> LoadDocumentsAsync(string path, CancellationToken ct)
    {
        await using var stream = File.OpenRead(path);
        return await JsonSerializer.DeserializeAsync<List<ContentDoc>>(stream, OpenSearchJson.Options, ct)
               ?? throw new InvalidDataException($"{path} contains no documents.");
    }

    private async Task BulkIndexAsync(string index, IEnumerable<Chunk> batch, CancellationToken ct)
    {
        var ndjson = new StringBuilder();
        foreach (var chunk in batch)
        {
            ndjson.Append("{\"index\":{\"_id\":").Append(JsonSerializer.Serialize(chunk.ChunkId)).Append("}}\n");
            ndjson.Append(JsonSerializer.Serialize(chunk, OpenSearchJson.Options)).Append('\n');
        }

        var response = await openSearch.BulkAsync(index, ndjson.ToString(), ct);

        // _bulk returns 200 even if some items failed
        var result = JsonNode.Parse(response.Body)!;
        if (result["errors"]?.GetValue<bool>() != true)
            return;

        var failures = result["items"]!.AsArray()
            .Select(item => item!["index"]!)
            .Where(item => item["error"] is not null)
            .Select(item => $"{item["_id"]}: {item["error"]!["reason"]}")
            .ToList();
        throw new InvalidOperationException(
            $"{failures.Count} documents failed to index. First: {string.Join("; ", failures.Take(3))}");
    }

    private async Task<List<string>> SwapAliasAsync(string alias, string newIndex, CancellationToken ct)
    {
        var current = await openSearch.GetAsync($"_alias/{alias}", ct, allowNotFound: true);
        var previous = current.HttpStatusCode == 404
            ? []
            : JsonNode.Parse(current.Body)!.AsObject().Select(kv => kv.Key).ToList();

        var actions = new JsonArray();
        foreach (var old in previous)
            actions.Add(new JsonObject { ["remove"] = new JsonObject { ["index"] = old, ["alias"] = alias } });
        actions.Add(new JsonObject { ["add"] = new JsonObject { ["index"] = newIndex, ["alias"] = alias } });

        await openSearch.PostAsync("_aliases", new JsonObject { ["actions"] = actions }.ToJsonString(), ct);
        return previous;
    }

    // only deletes indices matching our own naming pattern, hand-made ones are left alone
    private async Task<List<string>> DeleteOldIndicesAsync(string alias, IReadOnlyCollection<string> keep, CancellationToken ct)
    {
        var response = await openSearch.GetAsync($"_resolve/index/{alias}-*", ct);

        var ownPattern = new Regex($@"^{Regex.Escape(alias)}-\d{{8}}-\d{{9}}$");
        var toDelete = JsonNode.Parse(response.Body)!["indices"]!.AsArray()
            .Select(row => row!["name"]!.GetValue<string>())
            .Where(name => ownPattern.IsMatch(name) && !keep.Contains(name))
            .ToList();

        foreach (var name in toDelete)
            await openSearch.DeleteAsync(name, ct, allowNotFound: true);

        return toDelete;
    }

    private static string ResolvePath(string path) =>
        Path.IsPathRooted(path) ? path : Path.Combine(AppContext.BaseDirectory, path);
}
