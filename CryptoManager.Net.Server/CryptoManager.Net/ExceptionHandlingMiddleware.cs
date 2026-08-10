using CryptoExchange.Net.Objects.Errors;
using CryptoManager.Net.Models.Response;

namespace CryptoManager.Net
{
    /// <summary>
    /// Catches any exception that escapes a controller action (a bug/unexpected failure - normal business
    /// errors are expected to return ApiResult.Error(...) themselves, not throw) and turns it into the same
    /// ApiResult JSON shape the UI already parses everywhere else, instead of letting it fall through to an
    /// opaque, bodyless 500. Without this, RestService.ParseError's InternalServerError branch had nothing
    /// useful to read anyway and substituted a hardcoded "Internal server error" - this is the other half of
    /// that fix, since a client-side fix alone had nothing real to surface.
    /// </summary>
    public class ExceptionHandlingMiddleware : IMiddleware
    {
        private readonly ILogger<ExceptionHandlingMiddleware> _logger;

        public ExceptionHandlingMiddleware(ILogger<ExceptionHandlingMiddleware> logger)
        {
            _logger = logger;
        }

        public async Task InvokeAsync(HttpContext context, RequestDelegate next)
        {
            try
            {
                await next(context);
            }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
            {
                // The client gave up on this specific request (navigated away, or - confirmed live on the
                // positions-refresh endpoint under sustained load - fired another request before this one
                // finished, which browsers/the UI's own HttpClient can cancel the still-pending one for) -
                // routine, expected behavior under load, not a bug. Previously fell through to the generic
                // catch below and got logged as a full-stack-trace ERROR ("Unhandled exception processing
                // GET /copy/groups/{id}/positions") for what's really just a discarded, never-deliverable
                // response - there's no client left to write one to either way (context.Response.HasStarted
                // is irrelevant here; the connection itself is gone), so nothing to do but let it drop.
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unhandled exception processing {Method} {Path}", context.Request.Method, context.Request.Path);

                // Response body/headers already partially written - too late to change the status code or
                // write a JSON body, only option left is to let it propagate (Kestrel will just terminate
                // the connection, same as today).
                if (context.Response.HasStarted)
                    throw;

                context.Response.Clear();
                context.Response.StatusCode = StatusCodes.Status500InternalServerError;
                await context.Response.WriteAsJsonAsync(ApiResult.Error(ErrorType.Unknown, null, ex.Message));
            }
        }
    }
}
