using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MiniChat.Application.Rooms;
using MiniChat.Domain.Rooms;

namespace MiniChat.Api.Controllers;

[ApiController, Authorize, Route("api/rooms")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[ProducesResponseType<ProblemDetails>(400)]
[ProducesResponseType<ProblemDetails>(401)]
[ProducesResponseType<ProblemDetails>(403)]
[ProducesResponseType<ProblemDetails>(404)]
[ProducesResponseType<ProblemDetails>(409)]
public sealed class RoomsController(RoomService rooms) : ControllerBase
{
    private Guid Caller => Guid.TryParse(User.FindFirstValue("sub"), out var id) && id != Guid.Empty
        ? id : throw new RoomFailure("unauthorized");

    [HttpPost]
    [ProducesResponseType<RoomDto>(201)]
    public async Task<IActionResult> Create(CreateRoomRequest request, CancellationToken ct)
    {
        var room = await rooms.CreateAsync(Caller, request.Name, request.Description,
            request.Visibility == "public" ? RoomVisibility.Public : RoomVisibility.Private, ct);
        return CreatedAtAction(nameof(Get), new { roomId = room.Id }, room);
    }

    [HttpGet("public")]
    public Task<CursorPage<RoomDto>> Public([FromQuery] RoomPageRequest page, CancellationToken ct) =>
        rooms.ListAsync(Caller, false, page.Cursor, page.Limit, ct);

    [HttpGet("mine")]
    public Task<CursorPage<RoomDto>> Mine([FromQuery] RoomPageRequest page, CancellationToken ct) =>
        rooms.ListAsync(Caller, true, page.Cursor, page.Limit, ct);

    [HttpGet("{roomId:guid}")]
    public Task<RoomDto> Get(Guid roomId, CancellationToken ct) => rooms.GetAsync(roomId, Caller, ct);

    [HttpGet("{roomId:guid}/members")]
    public Task<CursorPage<MemberDto>> Members(Guid roomId, [FromQuery] RoomPageRequest page, CancellationToken ct) =>
        rooms.MembersAsync(roomId, Caller, page.Cursor, page.Limit, ct);

    [HttpPost("{roomId:guid}/join")]
    [ProducesResponseType(204)]
    public async Task<IActionResult> Join(Guid roomId, CancellationToken ct)
    {
        await rooms.JoinAsync(roomId, Caller, ct);
        return NoContent();
    }

    [HttpPost("{roomId:guid}/members")]
    [ProducesResponseType(204)]
    public async Task<IActionResult> AddMember(Guid roomId, AddRoomMemberRequest request, CancellationToken ct)
    {
        await rooms.AddMemberAsync(roomId, Caller, request.Username, ct);
        return NoContent();
    }

    [HttpDelete("{roomId:guid}/membership")]
    [ProducesResponseType<ProblemDetails>(503)]
    [ProducesResponseType(204)]
    public async Task<IActionResult> Leave(Guid roomId, CancellationToken ct)
    {
        await rooms.LeaveAsync(roomId, Caller, ct);
        return NoContent();
    }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class CreateRoomRequest
{
    [Required, StringLength(100)] public string Name { get; init; } = "";
    [StringLength(500)] public string? Description { get; init; }
    [Required, RegularExpression("^(public|private)$")] public string Visibility { get; init; } = "";
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class AddRoomMemberRequest
{
    [Required, RegularExpression("^[A-Za-z0-9_]{3,32}$")] public string Username { get; init; } = "";
}

public sealed class RoomPageRequest
{
    [StringLength(512)] public string? Cursor { get; init; }
    [Range(1, 100)] public int Limit { get; init; } = 20;
}
