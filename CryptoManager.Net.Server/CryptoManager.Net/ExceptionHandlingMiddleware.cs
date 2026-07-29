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
