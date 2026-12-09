using System.Text.Json.Nodes;

namespace SearchApi.Search;

// used by both search and suggest
public static class AccessFilter
{
    public static JsonArray For(IEnumerable<string> groups) =>
    [
        Term("status", "approved"),
        Terms("allowed_groups", groups),
    ];

    public static JsonObject Term(string field, string value) =>
        new() { ["term"] = new JsonObject { [field] = value } };

    public static JsonObject Terms(string field, IEnumerable<string> values) =>
        new() { ["terms"] = new JsonObject { [field] = new JsonArray(values.Select(v => (JsonNode)v).ToArray()) } };
}
