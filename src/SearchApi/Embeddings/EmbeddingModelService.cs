using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;
using SearchApi.OpenSearch;

namespace SearchApi.Embeddings;

// Registers/deploys the embedding model in OpenSearch (ML Commons) and caches its model_id.
public sealed class EmbeddingModelService(
    OpenSearchGateway openSearch,
    IOptions<EmbeddingModelOptions> options,
    TimeProvider time,
    ILogger<EmbeddingModelService> logger)
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);

    // so a burst of searches after a restart deploys the model once
    private readonly SemaphoreSlim _setupGate = new(1, 1);
    private volatile string? _modelId;

    // Cheap lookup used on every search. Never registers or deploys; null if the model was never registered.
    public async Task<string?> GetModelIdAsync(CancellationToken ct)
    {
        if (_modelId is not null)
            return _modelId;

        var o = options.Value;
        var modelId = string.IsNullOrWhiteSpace(o.ModelId) ? await FindModelAsync(o.Name, ct) : o.ModelId;
        return _modelId = modelId;
    }

    public async Task<string> EnsureReadyAsync(CancellationToken ct)
    {
        var o = options.Value;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(o.SetupTimeoutSeconds));

        try
        {
            await _setupGate.WaitAsync(timeout.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException($"Waited {o.SetupTimeoutSeconds} s for another embedding model setup to finish.");
        }

        try
        {
            if (o.AllowModelOnDataNodes)
                await openSearch.PutAsync("_cluster/settings", """
                    { "persistent": {
                        "plugins.ml_commons.only_run_on_ml_node": false,
                        "plugins.ml_commons.native_memory_threshold": 99 } }
                    """, timeout.Token);

            var modelId = string.IsNullOrWhiteSpace(o.ModelId)
                ? await FindModelAsync(o.Name, timeout.Token) ?? await RegisterAsync(o, timeout.Token)
                : o.ModelId;

            if (!await CanEmbedAsync(modelId, timeout.Token))
            {
                logger.LogInformation("Deploying embedding model {ModelId}", modelId);
                await openSearch.PostAsync($"_plugins/_ml/models/{modelId}/_deploy", body: null, timeout.Token);
                while (!await CanEmbedAsync(modelId, timeout.Token))
                    await Task.Delay(PollInterval, time, timeout.Token);
            }

            return _modelId = modelId;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException(
                $"The embedding model was not ready after {o.SetupTimeoutSeconds} s (EmbeddingModel:SetupTimeoutSeconds).");
        }
        finally
        {
            _setupGate.Release();
        }
    }

    // what OpenSearch says when the model isn't loaded (e.g. after a restart) or the cached id is gone
    public static bool IsModelUnavailable(OpenSearchRequestException e) =>
        e.Message.Contains("Model not ready", StringComparison.OrdinalIgnoreCase)
        || e.Message.Contains("Failed to find model", StringComparison.OrdinalIgnoreCase);

    private async Task<string?> FindModelAsync(string name, CancellationToken ct)
    {
        // the model weights are stored as extra docs with chunk_number, skip those
        var query = new JsonObject
        {
            ["size"] = 1,
            ["query"] = new JsonObject
            {
                ["bool"] = new JsonObject
                {
                    ["filter"] = new JsonArray(new JsonObject { ["term"] = new JsonObject { ["name.keyword"] = name } }),
                    ["must_not"] = new JsonArray(new JsonObject { ["exists"] = new JsonObject { ["field"] = "chunk_number" } }),
                },
            },
        };

        // 404 = the ML index doesn't exist yet, i.e. no model registered
        var response = await openSearch.PostAsync("_plugins/_ml/models/_search", query.ToJsonString(), ct, allowNotFound: true);
        if (response.HttpStatusCode == 404)
            return null;

        var hits = JsonNode.Parse(response.Body)!["hits"]!["hits"]!.AsArray();
        return hits.Count == 0 ? null : hits[0]!["_id"]!.GetValue<string>();
    }

    private async Task<string> RegisterAsync(EmbeddingModelOptions o, CancellationToken ct)
    {
        logger.LogInformation("Registering embedding model {Name} {Version}; the first download takes a minute or two",
            o.Name, o.Version);

        var body = new JsonObject { ["name"] = o.Name, ["version"] = o.Version, ["model_format"] = o.Format };
        var registered = await openSearch.PostAsync("_plugins/_ml/models/_register", body.ToJsonString(), ct);
        var taskId = JsonNode.Parse(registered.Body)!["task_id"]!.GetValue<string>();

        while (true)
        {
            var task = JsonNode.Parse((await openSearch.GetAsync($"_plugins/_ml/tasks/{taskId}", ct)).Body)!;
            switch (task["state"]?.GetValue<string>())
            {
                case "COMPLETED":
                    return task["model_id"]!.GetValue<string>();
                case "FAILED":
                    throw new InvalidOperationException($"Registering {o.Name} failed: {task["error"]}");
            }

            await Task.Delay(PollInterval, time, ct);
        }
    }

    // simplest reliable check that the model is deployed: ask for one embedding
    private async Task<bool> CanEmbedAsync(string modelId, CancellationToken ct)
    {
        try
        {
            await openSearch.PostAsync($"_plugins/_ml/_predict/text_embedding/{modelId}",
                """{ "text_docs": ["ping"], "target_response": ["sentence_embedding"] }""", ct);
            return true;
        }
        catch (OpenSearchRequestException e) when (e.StatusCode is >= 400 and < 600)
        {
            return false; // connection errors (no status code) are rethrown
        }
    }
}
