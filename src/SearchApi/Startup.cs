using System.Text.Json;
using Microsoft.Extensions.Options;
using OpenSearch.Net;
using SearchApi.Chunking;
using SearchApi.Embeddings;
using SearchApi.Evaluation;
using SearchApi.Indexing;
using SearchApi.OpenSearch;
using SearchApi.Search;

namespace SearchApi;

public class Startup
{
    public Startup(IConfiguration configuration)
    {
        Configuration = configuration;
    }

    public IConfiguration Configuration { get; }

    // This method gets called by the runtime. Use this method to add services to the container.
    public void ConfigureServices(IServiceCollection services)
    {
        services.AddOptions<OpenSearchOptions>()
            .Bind(Configuration.GetSection(OpenSearchOptions.Section))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddOptions<ChunkerOptions>()
            .Bind(Configuration.GetSection("Chunking"))
            .ValidateDataAnnotations()
            .Validate(o => o.OverlapWords < o.MaxWords, "Chunking:OverlapWords must be smaller than Chunking:MaxWords.")
            .ValidateOnStart();
        services.AddOptions<EmbeddingModelOptions>()
            .Bind(Configuration.GetSection(EmbeddingModelOptions.Section))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddOptions<SearchOptions>()
            .Bind(Configuration.GetSection(SearchOptions.Section))
            .ValidateDataAnnotations()
            .Validate(o => o.MaxPageSize <= o.PaginationDepth, "Search:MaxPageSize must not exceed Search:PaginationDepth.")
            .ValidateOnStart();
        services.AddOptions<EvaluationOptions>()
            .Bind(Configuration.GetSection(EvaluationOptions.Section))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddSingleton<IOpenSearchLowLevelClient>(sp =>
        {
            var options = sp.GetRequiredService<IOptions<OpenSearchOptions>>().Value;
            var settings = new ConnectionConfiguration(options.Url)
                .RequestTimeout(TimeSpan.FromSeconds(options.RequestTimeoutSeconds))
                .ThrowExceptions(false); // OpenSearchGateway checks the responses
            return new OpenSearchLowLevelClient(settings);
        });
        services.AddSingleton<OpenSearchGateway>();
        services.AddSingleton<EmbeddingModelService>();
        services.AddSingleton<IndexingService>();
        services.AddSingleton<SearchService>();
        services.AddSingleton<SuggestService>();
        services.AddSingleton<EvaluationService>();
        services.AddSingleton(TimeProvider.System);

        services.AddControllers(options =>
            {
                // validation is done by our own validators (snake_case error keys)
                options.SuppressImplicitRequiredAttributeForNonNullableReferenceTypes = true;
            })
            .AddJsonOptions(options =>
            {
                options.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower;
                options.JsonSerializerOptions.RespectRequiredConstructorParameters = true;
                options.JsonSerializerOptions.RespectNullableAnnotations = true;
            });

        services.AddProblemDetails();
        services.AddExceptionHandler<ApiExceptionHandler>();
        services.AddOpenApi();
    }

    // This method gets called by the runtime. Use this method to configure the HTTP request pipeline.
    public void Configure(IApplicationBuilder app, IWebHostEnvironment env)
    {
        app.UseExceptionHandler();
        app.UseStatusCodePages();

        // left on in all environments so the API can be tried out
        app.UseSwaggerUI(options =>
        {
            options.SwaggerEndpoint("/openapi/v1.json", "Search API v1");
            options.RoutePrefix = "swagger";
        });

        app.UseRouting();

        app.UseEndpoints(endpoints =>
        {
            endpoints.MapOpenApi();
            endpoints.MapControllers();
            endpoints.MapGet("/", () => Results.Redirect("/swagger")).ExcludeFromDescription();
        });
    }
}
