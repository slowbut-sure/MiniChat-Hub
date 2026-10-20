using System.Diagnostics;
using Microsoft.AspNetCore.Mvc;

namespace MiniChat.Api.Errors;

internal static class ApiProblems
{
    internal static readonly IReadOnlyDictionary<string, (int Status, string Detail)> BusinessErrors =
        new Dictionary<string, (int, string)>
        {
            ["notification_not_found"] = (404, "The requested notification was not found."),
            ["subscription_cleanup_failed"] = (503, "Membership may already be removed, but connection cleanup is incomplete. Retry leaving the room."),
            ["revocation_event_failed"] = (503, "Membership was removed and subscriptions cleaned up, but the revocation event could not be sent. Retry leaving the room."),
            ["idempotency_conflict"] = (409, "This client message identifier was already used for a different payload."),
            ["room_not_found"] = (404, "The requested room was not found."),
            ["user_not_found"] = (404, "The requested user was not found."),
            ["membership_required"] = (403, "Room membership is required."),
            ["owner_required"] = (403, "Room ownership is required."),
            ["private_join_forbidden"] = (403, "Private rooms require an invitation from the owner."),
            ["private_room_required"] = (409, "Members can only be added to private rooms."),
            ["owner_cannot_leave"] = (409, "The owner cannot leave the room."),
            ["invalid_cursor"] = (400, "The pagination cursor is invalid."),
            ["validation_failed"] = (400, "One or more request values are invalid."),
            ["unauthorized"] = (401, "Authentication is required.")
        };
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
            413 => ("request_too_large", "Request too large", "The request exceeds the size limit."),
            429 => ("rate_limited", "Too many requests", "Too many requests. Try again later."),
            415 => ("unsupported_media_type", "Unsupported media type", "The request content type is not supported."),
            503 => ("service_unavailable", "Service unavailable", "The service is not ready."),
            _ => ("internal_error", "Unexpected error", "An unexpected error occurred.")
        };
        problem.Status = status;
        if (problem.Extensions.TryGetValue("code", out var supplied))
        {
            if (supplied is string roomCode && BusinessErrors.TryGetValue(roomCode, out var roomError) && status == roomError.Status)
                (code, detail) = (roomCode, roomError.Detail);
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
