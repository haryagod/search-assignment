using System.ComponentModel.DataAnnotations;

namespace SearchApi.Evaluation;

public sealed class EvaluationOptions
{
    public const string Section = "Evaluation";

    [Required]
    public required string QueriesPath { get; init; }

    [MinLength(1)]
    public string[] DefaultGroups { get; init; } = ["all-sales"];
}

public sealed record EvaluationQuery(
    string Id,
    string Query,
    Dictionary<string, int> Relevant,
    string[]? Groups = null,
    string? Note = null);
