using SearchApi.Search;

namespace SearchApi.Tests;

public class ValidationTests
{
    private static readonly SearchOptions Options = new()
    {
        SearchPipeline = "content-hybrid",
        SearchPipelinePath = "opensearch/search-pipeline.json",
        PaginationDepth = 100,
        MaxPageSize = 50,
    };

    [Fact]
    public void A_normal_search_request_is_valid()
    {
        Assert.Empty(SearchRequestValidator.Validate(Request(), Options));
    }

    [Fact]
    public void A_search_without_groups_is_rejected_rather_than_returning_nothing()
    {
        var errors = SearchRequestValidator.Validate(Request() with { User = new SearchUser([]) }, Options);

        Assert.Contains("user.groups", errors.Keys);
    }

    [Fact]
    public void Paging_beyond_the_hybrid_pagination_depth_is_rejected()
    {
        var errors = SearchRequestValidator.Validate(Request() with { Page = 3, Size = 50 }, Options);

        Assert.Contains("page", errors.Keys);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void A_blank_query_is_rejected(string query)
    {
        Assert.Contains("query", SearchRequestValidator.Validate(Request() with { Query = query }, Options).Keys);
    }

    [Fact]
    public void Suggest_checks_prefix_groups_and_size()
    {
        Assert.Empty(SuggestService.Validate("pri", ["all-sales"], 5));

        var errors = SuggestService.Validate(" ", [], SuggestService.MaxSize + 1);
        Assert.Equal(["groups", "q", "size"], errors.Keys.Order());
    }

    private static SearchRequest Request() => new("price objection", new SearchUser(["all-sales"]));
}
