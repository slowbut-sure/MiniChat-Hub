using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using MiniChat.Infrastructure.Identity;
using MiniChat.Infrastructure.Persistence;

namespace MiniChat.IntegrationTests.Api;

[ApiController]
[Route("_test")]
[ApiExplorerSettings(IgnoreApi = true)]
public sealed class FoundationProbeController : ControllerBase
{
    public const string SensitiveMarker = "private-sql-password-token-chat-marker";

    [HttpPost("validate")]
    public IActionResult Validate(ProbeRequest request) => Ok();

    [HttpGet("status/{status:int}")]
    public IActionResult Status(int status) => StatusCode(status);

    [HttpGet("unexpected")]
    public IActionResult Unexpected() =>
        throw new InvalidOperationException($"SELECT * FROM Messages; Password={SensitiveMarker}");

    [HttpPost("conflict")]
    public async Task<IActionResult> Conflict([FromServices] MiniChatDbContext context, CancellationToken cancellationToken)
    {
        var name = "conflict_" + Guid.NewGuid().ToString("N")[..12];
        context.Users.AddRange(
            new ApplicationUser { Id = Guid.NewGuid(), UserName = name, NormalizedUserName = name.ToUpperInvariant() },
            new ApplicationUser { Id = Guid.NewGuid(), UserName = name, NormalizedUserName = name.ToUpperInvariant() });
        await context.SaveChangesAsync(cancellationToken);
        return Ok();
    }
}

public sealed class ProbeRequest
{
    [Required, StringLength(5)]
    public string? Name { get; init; }

    [Range(1, 5)]
    public int Count { get; init; }
}
