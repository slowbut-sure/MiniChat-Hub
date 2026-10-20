using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MiniChat.Application.Messages;
using MiniChat.Domain.Messages;

namespace MiniChat.Api.Controllers;

[ApiController, Authorize, Route("api/rooms/{roomId:guid}/messages")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[ProducesResponseType<ProblemDetails>(400)]
[ProducesResponseType<ProblemDetails>(401)]
[ProducesResponseType<ProblemDetails>(403)]
[ProducesResponseType<ProblemDetails>(404)]
[ProducesResponseType<ProblemDetails>(429)]
[ProducesResponseType<ProblemDetails>(413)]
public sealed class MessagesController(MessageService messages) : ControllerBase
{
    private Guid Caller => Guid.TryParse(User.FindFirstValue("sub"), out var id) && id != Guid.Empty
        ? id : throw new MessageFailure("unauthorized");

    [HttpPost]
    [Microsoft.AspNetCore.RateLimiting.EnableRateLimiting("messages")]
    [ProducesResponseType<MessageDto>(201)]
    [ProducesResponseType<MessageDto>(200)]
    [ProducesResponseType<ProblemDetails>(409)]
    public async Task<IActionResult> Send(Guid roomId, SendMessageRequest request, CancellationToken ct)
    {
        var result = await messages.SendAsync(roomId, Caller, request.Content, request.ClientMessageId, ct);
        return StatusCode(result.Created ? 201 : 200, result.Message);
    }

    [HttpGet]
    [ProducesResponseType<MessagePage>(200)]
    public Task<MessagePage> Read(Guid roomId, [FromQuery] MessagePageRequest request, CancellationToken ct) =>
        messages.ReadAsync(roomId, Caller, new(request.BeforeSequence, request.AfterSequence, request.ThroughSequence, request.Limit), ct);
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class SendMessageRequest
{
    [Required, StringLength(MessageContent.MaxLength)] public string Content { get; init; } = "";
    [Required] public Guid ClientMessageId { get; init; }
}

public sealed class MessagePageRequest
{
    public long? BeforeSequence { get; init; }
    public long? AfterSequence { get; init; }
    public long? ThroughSequence { get; init; }
    [Range(1, 100)] public int Limit { get; init; } = 50;
}
