namespace MiniChat.Api.Errors;

internal sealed class ApiProblemWriter : IProblemDetailsWriter
{
    public bool CanWrite(ProblemDetailsContext context) => true;

    public ValueTask WriteAsync(ProblemDetailsContext context)
    {
        ApiProblems.Prepare(context.HttpContext, context.ProblemDetails);
        return new ValueTask(context.HttpContext.Response.WriteAsJsonAsync(
            context.ProblemDetails, options: null, contentType: "application/problem+json",
            cancellationToken: context.HttpContext.RequestAborted));
    }
}
