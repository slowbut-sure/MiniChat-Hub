using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MiniChat.Application.Notifications;
using MiniChat.Application.Rooms;

namespace MiniChat.Api.Controllers;

[ApiController, Authorize, Route("api/notifications")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[ProducesResponseType<ProblemDetails>(400)]
[ProducesResponseType<ProblemDetails>(401)]
public sealed class NotificationsController(NotificationService notifications) : ControllerBase
{
    private Guid Caller => Guid.TryParse(User.FindFirstValue("sub"), out var id) && id != Guid.Empty ? id : throw new RoomFailure("unauthorized");
    [HttpGet]
    [ProducesResponseType<CursorPage<NotificationDto>>(200)]
    public Task<CursorPage<NotificationDto>> List([FromQuery] RoomPageRequest page, CancellationToken ct) => notifications.ListAsync(Caller, page.Cursor, page.Limit, ct);
    [HttpGet("unread-count")]
    [ProducesResponseType<UnreadCountDto>(200)]
    public Task<UnreadCountDto> Count(CancellationToken ct) => notifications.CountAsync(Caller, ct);
    [HttpPut("{id:guid}/read")]
    [ProducesResponseType(204)]
    [ProducesResponseType<ProblemDetails>(404)]
    public async Task<IActionResult> Read(Guid id, CancellationToken ct) { await notifications.ReadAsync(Caller, id, ct); return NoContent(); }
    [HttpPut("read-all")]
    [ProducesResponseType(204)]
    public async Task<IActionResult> ReadAll(CancellationToken ct) { await notifications.ReadAllAsync(Caller, ct); return NoContent(); }
}
