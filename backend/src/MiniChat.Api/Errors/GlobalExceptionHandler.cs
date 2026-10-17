using Microsoft.AspNetCore.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace MiniChat.Api.Errors;

internal sealed class GlobalExceptionHandler(ILogger<GlobalExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext context, Exception exception, CancellationToken cancellationToken)
    {
        var code = exception switch
        {
            MiniChat.Application.Rooms.RoomFailure failure => failure.Code,
            MiniChat.Application.Messages.MessageFailure failure => failure.Code,
            _ => null
        };
        if (code is not null && ApiProblems.BusinessErrors.TryGetValue(code, out var error))
        {
            var problem = new Microsoft.AspNetCore.Mvc.ProblemDetails { Status = error.Status };
            problem.Extensions["code"] = code;
            ApiProblems.Prepare(context, problem);
            context.Response.StatusCode = error.Status;
            await context.Response.WriteAsJsonAsync(problem, options: null,
                contentType: "application/problem+json", cancellationToken: cancellationToken);
            return true;
        }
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
