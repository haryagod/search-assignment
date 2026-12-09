namespace SearchApi.Search;

public static class SearchRequestValidator
{
    public const int MaxQueryLength = 500;

    public static Dictionary<string, string[]> Validate(SearchRequest request, SearchOptions options)
    {
        var errors = new Dictionary<string, string[]>();

        if (string.IsNullOrWhiteSpace(request.Query))
            errors["query"] = ["Enter something to search for."];
        else if (request.Query.Length > MaxQueryLength)
            errors["query"] = [$"At most {MaxQueryLength} characters."];

        if (request.User.Groups.Length == 0 || request.User.Groups.Any(string.IsNullOrWhiteSpace))
            errors["user.groups"] = ["At least one group, and no empty names."];

        if (request.Page < 1)
            errors["page"] = ["Starts at 1."];

        if (request.Size < 1 || request.Size > options.MaxPageSize)
            errors["size"] = [$"Between 1 and {options.MaxPageSize}."];
        else if (request.Page >= 1 && request.Page * request.Size > options.PaginationDepth)
            errors["page"] = [$"Only the first {options.PaginationDepth} results can be paged through."];

        return errors;
    }
}
