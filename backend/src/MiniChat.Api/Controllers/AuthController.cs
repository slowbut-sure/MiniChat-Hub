using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MiniChat.Application.Authentication;

namespace MiniChat.Api.Controllers;

[ApiController]
[Route("api/auth")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[ProducesResponseType<ProblemDetails>(429)]
[ProducesResponseType<ProblemDetails>(413)]
public sealed class AuthController(AuthenticationService authentication) : ControllerBase
{
    [HttpPost("register"), AllowAnonymous]
    [Microsoft.AspNetCore.RateLimiting.EnableRateLimiting("register")]
    [ProducesResponseType<AccountDto>(201)]
    [ProducesResponseType<ProblemDetails>(400)]
    [ProducesResponseType<ProblemDetails>(409)]
    public async Task<IActionResult> Register(RegisterRequest request, CancellationToken cancellationToken)
    {
        var result = await authentication.RegisterAsync(request.Username, request.Password, cancellationToken);
        return result.Account is { } account ? StatusCode(201, account)
            : AuthProblem(result.Error == "username_taken" ? 409 : 400, result.Error!);
    }

    [HttpPost("login"), AllowAnonymous]
    [Microsoft.AspNetCore.RateLimiting.EnableRateLimiting("login")]
    [ProducesResponseType<TokenDto>(200)]
    [ProducesResponseType<ProblemDetails>(400)]
    [ProducesResponseType<ProblemDetails>(401)]
    public async Task<IActionResult> Login(LoginRequest request, CancellationToken cancellationToken)
    {
        var token = await authentication.LoginAsync(request.Username, request.Password, cancellationToken);
        return token is null ? AuthProblem(401, "invalid_credentials") : Ok(token);
    }

    [HttpGet("me"), Authorize]
    [ProducesResponseType<AccountDto>(200)]
    [ProducesResponseType<ProblemDetails>(401)]
    public async Task<IActionResult> Me(CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(User.FindFirstValue("sub"), out var id)) return Unauthorized();
        var account = await authentication.MeAsync(id, cancellationToken);
        return account is null ? Unauthorized() : Ok(account);
    }

    private ObjectResult AuthProblem(int status, string code)
    {
        var problem = new ProblemDetails { Status = status };
        problem.Extensions["code"] = code;
        return StatusCode(status, problem);
    }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class RegisterRequest
{
    [Required, RegularExpression("^[A-Za-z0-9_]{3,32}$")]
    public string Username { get; init; } = "";
    [Required, StringLength(128, MinimumLength = 12)]
    public string Password { get; init; } = "";
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class LoginRequest
{
    [Required, StringLength(32)]
    public string Username { get; init; } = "";
    [Required, StringLength(128)]
    public string Password { get; init; } = "";
}
