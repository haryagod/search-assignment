using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using SearchApi.Search;

namespace SearchApi.OpenSearch;

public sealed class ApiExceptionHandler(IProblemDetailsService problemDetails, ILogger<ApiExceptionHandler> logger)
    : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext context, Exception exception, CancellationToken ct)
    {
        ProblemDetails problem;
        switch (exception)
        {
            case OpenSearchRequestException openSearchError:
                logger.LogError(openSearchError, "OpenSearch request failed");
                // OK for an internal API; a public one shouldn't return OpenSearch's error text
                problem = new ProblemDetails
                {
                    Status = StatusCodes.Status502BadGateway,
                    Title = "OpenSearch request failed",
                    Detail = openSearchError.Message,
                };
                break;

            case BadHttpRequestException badRequest:
                problem = new ProblemDetails
                {
                    Status = badRequest.StatusCode,
                    Title = "Invalid request",
                    Detail = badRequest.InnerException?.Message ?? badRequest.Message,
                };
                break;

            case TimeoutException timeoutError:
                logger.LogError(timeoutError, "Timed out");
                problem = new ProblemDetails
                {
                    Status = StatusCodes.Status504GatewayTimeout,
                    Title = "Timed out waiting for OpenSearch",
                    Detail = timeoutError.Message,
                };
                break;

            case SearchNotReadyException notReady:
                problem = new ProblemDetails
                {
                    Status = StatusCodes.Status503ServiceUnavailable,
                    Title = "Search is not set up yet",
                    Detail = notReady.Message,
                };
                break;

            default:
                return false;
        }

        context.Response.StatusCode = problem.Status!.Value;
        return await problemDetails.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = context,
            Exception = exception,
            ProblemDetails = problem,
        });
    }
}
