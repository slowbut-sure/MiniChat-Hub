using System.Diagnostics;
using Microsoft.AspNetCore.Mvc;

namespace MiniChat.Api.Errors;

internal static class ApiProblems
{
    public static void Prepare(HttpContext context, ProblemDetails problem)
    {
        var status = problem.Status ?? context.Response.StatusCode;
        var (code, title, detail) = status switch
        {
            400 => ("validation_failed", "Invalid request", "One or more request values are invalid."),
            401 => ("unauthorized", "Authentication required", "Authentication is required."),
            403 => ("forbidden", "Access denied", "Access to this resource is denied."),
            404 => ("not_found", "Resource not found", "The requested resource was not found."),
            405 => ("method_not_allowed", "Method not allowed", "This HTTP method is not supported."),
            409 => ("data_conflict", "Data conflict", "The request conflicts with existing data."),
            415 => ("unsupported_media_type", "Unsupported media type", "The request content type is not supported."),
            503 => ("service_unavailable", "Service unavailable", "The service is not ready."),
            _ => ("internal_error", "Unexpected error", "An unexpected error occurred.")
        };
        problem.Status = status;
        if (problem.Extensions.TryGetValue("code", out var supplied))
        {
            if (status == 409 && supplied is "username_taken")
                (code, title, detail) = ("username_taken", "Username unavailable", "This username is already registered.");
            if (status == 401 && supplied is "invalid_credentials")
                (code, title, detail) = ("invalid_credentials", "Invalid credentials", "The username or password is incorrect.");
        }
        problem.Type = "about:blank";
        problem.Title = title;
        problem.Detail = detail;
        problem.Instance = context.Request.Path;
        problem.Extensions["code"] = code;
        problem.Extensions["traceId"] = Activity.Current?.TraceId.ToString() ?? context.TraceIdentifier;
        problem.Extensions["correlationId"] = context.TraceIdentifier;
    }

    public static Task WriteAsync(HttpContext context, int status, CancellationToken cancellationToken)
    {
        var problem = new ProblemDetails { Status = status };
        Prepare(context, problem);
        context.Response.StatusCode = status;
        return context.Response.WriteAsJsonAsync(problem, options: null,
            contentType: "application/problem+json", cancellationToken: cancellationToken);
    }
}
