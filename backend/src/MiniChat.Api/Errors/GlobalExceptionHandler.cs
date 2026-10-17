using Microsoft.AspNetCore.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace MiniChat.Api.Errors;

internal sealed class GlobalExceptionHandler(ILogger<GlobalExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext context, Exception exception, CancellationToken cancellationToken)
    {
        var status = exception switch
        {
            BadHttpRequestException badRequest => badRequest.StatusCode,
            DbUpdateConcurrencyException => StatusCodes.Status409Conflict,
            DbUpdateException { InnerException: PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } }
                => StatusCodes.Status409Conflict,
            _ => StatusCodes.Status500InternalServerError
        };

        // Exception messages/objects can contain SQL, credentials or user content.
        logger.Log(status >= 500 ? LogLevel.Error : LogLevel.Warning,
            "Request failed with {StatusCode}; exception type {ExceptionType}",
            status, exception.GetType().Name);
        await ApiProblems.WriteAsync(context, status, cancellationToken);
        return true;
    }
}
