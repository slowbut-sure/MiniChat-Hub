using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace MiniChat.Api.Controllers;

[ApiController]
[Route("health")]
public sealed class HealthController(HealthCheckService healthChecks) : ControllerBase
{
    [HttpGet("live")]
    [ProducesResponseType(typeof(string), StatusCodes.Status200OK, "text/plain")]
    public IActionResult Live() => Content("Healthy", "text/plain");

    [HttpGet("ready")]
    [ProducesResponseType(typeof(string), StatusCodes.Status200OK, "text/plain")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable, "application/problem+json")]
    public async Task<IActionResult> Ready(CancellationToken cancellationToken)
    {
        var report = await healthChecks.CheckHealthAsync(
            registration => registration.Tags.Contains("ready"), cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return report.Status == HealthStatus.Healthy
            ? Content("Healthy", "text/plain")
            : Problem(statusCode: StatusCodes.Status503ServiceUnavailable);
    }
}
