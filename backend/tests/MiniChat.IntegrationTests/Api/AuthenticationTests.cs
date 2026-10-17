using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace MiniChat.IntegrationTests.Api;

public sealed class AuthenticationTests(PostgresFixture database) : IClassFixture<PostgresFixture>
{
    private static string Username() => "User_" + Guid.NewGuid().ToString("N")[..16];
    private static string Password() => "Az9_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
    private static async Task<JsonElement> Json(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.Clone();
    }

    private static async Task AssertError(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(code, (await Json(response)).GetProperty("code").GetString());
    }

    private static async Task<(Guid Id, string Username, string Password)> Register(HttpClient client)
    {
        var name = Username();
        var password = Password();
        using var response = await client.PostAsJsonAsync("/api/auth/register", new { username = name, password });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await Json(response);
        Assert.Equal(2, body.EnumerateObject().Count());
        return (body.GetProperty("id").GetGuid(), name, password);
    }

    [Fact]
    public async Task Register_UsesIdentityHashAndReturnsOnlyPublicAccount()
    {
        await using var factory = new ApiFactory(database.ConnectionString);
        using var client = factory.CreateClient();
        var account = await Register(client);
        await using var context = database.CreateContext();
        var stored = await context.Users.SingleAsync(user => user.Id == account.Id);
        Assert.Equal(account.Username.ToUpperInvariant(), stored.NormalizedUserName);
        Assert.NotNull(stored.PasswordHash);
        Assert.NotEqual(account.Password, stored.PasswordHash);
        Assert.DoesNotContain(factory.Logs.Entries, line => line.Contains(account.Password));
    }

    [Fact]
    public async Task Register_RejectsCaseInsensitiveDuplicate()
    {
        await using var factory = new ApiFactory(database.ConnectionString);
        using var client = factory.CreateClient();
        var account = await Register(client);
        using var response = await client.PostAsJsonAsync("/api/auth/register",
            new { username = account.Username.ToLowerInvariant(), password = Password() });
        await AssertError(response, HttpStatusCode.Conflict, "username_taken");
    }

    [Fact]
    public async Task ConcurrentRegistrations_CreateExactlyOneAccount()
    {
        await using var factory = new ApiFactory(database.ConnectionString);
        using var client = factory.CreateClient();
        var name = Username();
        var responses = await Task.WhenAll(Enumerable.Range(0, 4).Select(index =>
            client.PostAsJsonAsync("/api/auth/register",
                new { username = index % 2 == 0 ? name.ToUpperInvariant() : name.ToLowerInvariant(), password = Password() })));
        try
        {
            Assert.Single(responses, response => response.StatusCode == HttpStatusCode.Created);
            foreach (var response in responses.Where(response => response.StatusCode != HttpStatusCode.Created))
                await AssertError(response, HttpStatusCode.Conflict, "username_taken");
        }
        finally { foreach (var response in responses) response.Dispose(); }
    }

    [Theory]
    [InlineData("short")]
    [InlineData("letters_without_digits")]
    [InlineData("1234567890123456")]
    [InlineData("")]
    public async Task Register_RejectsInvalidPassword(string password)
    {
        await using var factory = new ApiFactory(database.ConnectionString);
        using var client = factory.CreateClient();
        using var response = await client.PostAsJsonAsync("/api/auth/register", new { username = Username(), password });
        await AssertError(response, HttpStatusCode.BadRequest, "validation_failed");
    }

    [Theory]
    [InlineData("ab")]
    [InlineData("name@example.com")]
    [InlineData("with space")]
    [InlineData("user-name")]
    public async Task Register_RejectsNonMentionUsername(string username)
    {
        await using var factory = new ApiFactory(database.ConnectionString);
        using var client = factory.CreateClient();
        using var response = await client.PostAsJsonAsync("/api/auth/register", new { username, password = Password() });
        await AssertError(response, HttpStatusCode.BadRequest, "validation_failed");
    }

    [Fact]
    public async Task Register_DoesNotAcceptClientRole()
    {
        await using var factory = new ApiFactory(database.ConnectionString);
        using var client = factory.CreateClient();
        using var response = await client.PostAsJsonAsync("/api/auth/register",
            new { username = Username(), password = Password(), role = "admin" });
        await AssertError(response, HttpStatusCode.BadRequest, "validation_failed");
    }

    [Fact]
    public async Task Login_IssuesTokenWithStableSubjectAndMatchingExpiry_MeReturnsAccount()
    {
        await using var factory = new ApiFactory(database.ConnectionString);
        using var client = factory.CreateClient();
        var account = await Register(client);
        using var login = await client.PostAsJsonAsync("/api/auth/login",
            new { username = account.Username.ToLowerInvariant(), password = account.Password });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        Assert.True(login.Headers.CacheControl?.NoStore);
        var result = await Json(login);
        var tokenText = result.GetProperty("accessToken").GetString()!;
        var token = new JwtSecurityTokenHandler().ReadJwtToken(tokenText);
        Assert.Equal(account.Id.ToString(), token.Subject);
        Assert.DoesNotContain(token.Claims, claim => claim.Type.Contains("role", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(token.ValidTo, result.GetProperty("expiresAtUtc").GetDateTime());
        Assert.Equal(TimeSpan.FromMinutes(15), token.ValidTo - token.ValidFrom);
        Assert.EndsWith("Z", result.GetProperty("expiresAtUtc").GetString());
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokenText);
        using var me = await client.GetAsync("/api/auth/me");
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
        var body = await Json(me);
        Assert.Equal(account.Id, body.GetProperty("id").GetGuid());
        Assert.Equal(account.Username, body.GetProperty("username").GetString());
        Assert.Equal(2, body.EnumerateObject().Count());
        Assert.DoesNotContain(factory.Logs.Entries, line => line.Contains(account.Password) || line.Contains(tokenText));
    }

    [Fact]
    public async Task Login_WrongPasswordAndUnknownUser_ReturnSameSafeError()
    {
        await using var factory = new ApiFactory(database.ConnectionString);
        using var client = factory.CreateClient();
        var account = await Register(client);
        using var wrong = await client.PostAsJsonAsync("/api/auth/login",
            new { username = account.Username, password = Password() });
        using var missing = await client.PostAsJsonAsync("/api/auth/login",
            new { username = Username(), password = Password() });
        await AssertError(wrong, HttpStatusCode.Unauthorized, "invalid_credentials");
        await AssertError(missing, HttpStatusCode.Unauthorized, "invalid_credentials");
        Assert.Equal((await Json(wrong)).GetProperty("detail").GetString(),
            (await Json(missing)).GetProperty("detail").GetString());
    }

    [Fact]
    public async Task Me_WithoutToken_Returns401()
    {
        await using var factory = new ApiFactory(database.ConnectionString);
        using var client = factory.CreateClient();
        using var response = await client.GetAsync("/api/auth/me");
        await AssertError(response, HttpStatusCode.Unauthorized, "unauthorized");
        Assert.Contains(response.Headers.WwwAuthenticate, item => item.Scheme == "Bearer");
    }

    [Theory]
    [InlineData("expired")]
    [InlineData("signature")]
    [InlineData("issuer")]
    [InlineData("audience")]
    [InlineData("future")]
    public async Task Me_RejectsInvalidTokens(string reason)
    {
        await using var factory = new ApiFactory(database.ConnectionString);
        using var client = factory.CreateClient();
        var account = await Register(client);
        var now = DateTime.UtcNow;
        var key = reason == "signature" ? RandomNumberGenerator.GetBytes(32) : Convert.FromBase64String(factory.SigningKeyBase64);
        var token = new JwtSecurityToken(
            reason == "issuer" ? "incorrect-issuer" : "minichat-tests",
            reason == "audience" ? "incorrect-audience" : "minichat-tests-client",
            [new Claim("sub", account.Id.ToString())],
            reason == "expired" ? now.AddMinutes(-10) : reason == "future" ? now.AddMinutes(5) : now.AddMinutes(-1),
            reason == "expired" ? now.AddSeconds(-1) : now.AddMinutes(10),
            new SigningCredentials(new SymmetricSecurityKey(key), SecurityAlgorithms.HmacSha256));
        var text = new JwtSecurityTokenHandler().WriteToken(token);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", text);
        using var response = await client.GetAsync("/api/auth/me");
        await AssertError(response, HttpStatusCode.Unauthorized, "unauthorized");
        Assert.DoesNotContain(text, await response.Content.ReadAsStringAsync());
        Assert.DoesNotContain(factory.Logs.Entries, line => line.Contains(text));
    }

    [Fact]
    public async Task OpenApi_DeclaresBearerOnlyForProtectedOperation()
    {
        await using var factory = new ApiFactory(database.ConnectionString, "Development");
        using var client = factory.CreateClient();
        using var response = await client.GetAsync("/openapi/v1.json");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var document = await Json(response);
        Assert.Equal("bearer", document.GetProperty("components").GetProperty("securitySchemes").GetProperty("Bearer").GetProperty("scheme").GetString());
        var paths = document.GetProperty("paths");
        Assert.True(paths.GetProperty("/api/auth/me").GetProperty("get").GetProperty("security")[0].TryGetProperty("Bearer", out _));
        Assert.False(paths.GetProperty("/api/auth/login").GetProperty("post").TryGetProperty("security", out var security)
            && security.GetArrayLength() > 0);
    }

    [Fact]
    public async Task MissingSigningKey_FailsStartup()
    {
        await using var factory = new ApiFactory(database.ConnectionString, settings:
            new Dictionary<string, string?> { ["Jwt:SigningKeyBase64"] = "" });
        Assert.Throws<OptionsValidationException>(() => factory.CreateClient());
    }
}
