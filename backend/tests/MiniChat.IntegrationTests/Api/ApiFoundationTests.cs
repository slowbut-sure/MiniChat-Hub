using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using MiniChat.Infrastructure.Persistence;
using Npgsql;
using Xunit;

namespace MiniChat.IntegrationTests.Api;

// xUnit creates a separate PostgresFixture/container for this class.
// It applies migrations before any factory starts and disposes the container after the suite.
public sealed class ApiFoundationTests(PostgresFixture database) : IClassFixture<PostgresFixture>
{
    private static async Task<JsonElement> AssertProblem(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var problem = document.RootElement.Clone();
        Assert.Equal((int)status, problem.GetProperty("status").GetInt32());
        Assert.Equal("about:blank", problem.GetProperty("type").GetString());
        Assert.Equal(code, problem.GetProperty("code").GetString());
        Assert.False(string.IsNullOrWhiteSpace(problem.GetProperty("traceId").GetString()));
        Assert.Equal(response.Headers.GetValues("X-Correlation-ID").Single(),
            problem.GetProperty("correlationId").GetString());
        return problem;
    }

    [Fact]
    public async Task Readiness_UsesMigratedPostgresAndLivenessIsHealthy()
    {
        await using var factory = new ApiFactory(database.ConnectionString);
        using var client = factory.CreateClient();
        await using var context = database.CreateContext();
        Assert.NotEmpty(await context.Database.GetAppliedMigrationsAsync());
        Assert.Empty(await context.Database.GetPendingMigrationsAsync());
        foreach (var route in new[] { "/health/live", "/health/ready" })
        {
            using var response = await client.GetAsync(route);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("Healthy", await response.Content.ReadAsStringAsync());
        }
    }

    [Fact]
    public async Task Readiness_WhenDatabaseUnavailable_ReturnsSafe503_WhileLivenessStillWorks()
    {
        // A nonexistent database on the real container: connection fails without sleeps or mocks.
        var unavailable = new NpgsqlConnectionStringBuilder(database.ConnectionString)
        {
            Database = "missing_" + Guid.NewGuid().ToString("N"), Timeout = 2
        }.ConnectionString;
        await using var factory = new ApiFactory(unavailable);
        using var client = factory.CreateClient();
        using var ready = await client.GetAsync("/health/ready");
        await AssertProblem(ready, HttpStatusCode.ServiceUnavailable, "service_unavailable");
        Assert.DoesNotContain("missing_", await ready.Content.ReadAsStringAsync());
        using var live = await client.GetAsync("/health/live");
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"name\":\"too-long\",\"count\":1}")]
    [InlineData("{\"name\":\"ok\",\"count\":99}")]
    [InlineData("{\"name\":\"ok\",\"count\":\"private-sql-password-token-chat-marker\"}")]
    [InlineData("{broken-json")]
    public async Task InvalidRequests_ReturnSanitizedValidationProblem(string json)
    {
        await using var factory = new ApiFactory(database.ConnectionString);
        using var client = factory.CreateClient();
        using var response = await client.PostAsync("/_test/validate", new StringContent(json, Encoding.UTF8, "application/json"));
        var problem = await AssertProblem(response, HttpStatusCode.BadRequest, "validation_failed");
        Assert.True(problem.GetProperty("errors").EnumerateObject().Any());
        Assert.DoesNotContain(FoundationProbeController.SensitiveMarker, await response.Content.ReadAsStringAsync());
        Assert.DoesNotContain(factory.Logs.Entries, value => value.Contains(FoundationProbeController.SensitiveMarker));
    }

    [Fact]
    public async Task ValidRequest_PassesValidation()
    {
        await using var factory = new ApiFactory(database.ConnectionString);
        using var client = factory.CreateClient();
        using var response = await client.PostAsJsonAsync("/_test/validate", new { name = "okay", count = 2 });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [InlineData(401, "unauthorized")]
    [InlineData(403, "forbidden")]
    [InlineData(404, "not_found")]
    public async Task StatusResponses_HaveConsistentProblemDetails(int status, string code)
    {
        await using var factory = new ApiFactory(database.ConnectionString);
        using var client = factory.CreateClient();
        using var response = await client.GetAsync($"/_test/status/{status}");
        await AssertProblem(response, (HttpStatusCode)status, code);
    }

    [Fact]
    public async Task UnmatchedRoute_HasSafeProblemDetails_EvenForHtmlAccept()
    {
        await using var factory = new ApiFactory(database.ConnectionString);
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Accept.ParseAdd("text/html");
        using var response = await client.GetAsync("/not-found?access_token=" + FoundationProbeController.SensitiveMarker);
        var problem = await AssertProblem(response, HttpStatusCode.NotFound, "not_found");
        Assert.Equal("/not-found", problem.GetProperty("instance").GetString());
        Assert.DoesNotContain(factory.Logs.Entries, value => value.Contains(FoundationProbeController.SensitiveMarker));
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Development")]
    public async Task Exceptions_NeverExposeRawMessageOrStack_AndLogsUseSafeMetadata(string environment)
    {
        await using var factory = new ApiFactory(database.ConnectionString, environment);
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("Authorization", "Bearer " + FoundationProbeController.SensitiveMarker);
        using var response = await client.GetAsync("/_test/unexpected?password=" + FoundationProbeController.SensitiveMarker);
        await AssertProblem(response, HttpStatusCode.InternalServerError, "internal_error");
        var body = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain(FoundationProbeController.SensitiveMarker, body);
        Assert.DoesNotContain("InvalidOperationException", body);
        Assert.DoesNotContain("SELECT", body);
        Assert.DoesNotContain(factory.Logs.Entries, value => value.Contains(FoundationProbeController.SensitiveMarker));
        Assert.Contains(factory.Logs.Entries, value => value.Contains("Request failed with 500"));
        Assert.Contains(factory.Logs.Entries, value => value.Contains("completed with 500"));
    }

    [Fact]
    public async Task DatabaseUniqueViolation_Returns409WithoutSql()
    {
        await using var factory = new ApiFactory(database.ConnectionString);
        using var client = factory.CreateClient();
        using var response = await client.PostAsync("/_test/conflict", null);
        await AssertProblem(response, HttpStatusCode.Conflict, "data_conflict");
        var body = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("INSERT", body);
        Assert.DoesNotContain("AspNetUsers", body);
        Assert.DoesNotContain("23505", body);
    }

    [Theory]
    [InlineData("request-123.test", true)]
    [InlineData("invalid id with spaces", false)]
    [InlineData("xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx", false)]
    public async Task CorrelationId_IsEchoedOnlyWhenValid(string incoming, bool valid)
    {
        await using var factory = new ApiFactory(database.ConnectionString);
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.TryAddWithoutValidation("X-Correlation-ID", incoming);
        using var response = await client.GetAsync("/missing");
        var problem = await AssertProblem(response, HttpStatusCode.NotFound, "not_found");
        var actual = problem.GetProperty("correlationId").GetString();
        if (valid) Assert.Equal(incoming, actual);
        else Assert.NotEqual(incoming, actual);
    }

    [Theory]
    [InlineData("https://client.example", true)]
    [InlineData("https://attacker.example", false)]
    public async Task Cors_OnlyAllowsConfiguredOrigins(string origin, bool allowed)
    {
        await using var factory = new ApiFactory(database.ConnectionString, settings:
            new Dictionary<string, string?> { ["Cors:AllowedOrigins:0"] = "https://client.example" });
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Options, "/health/ready");
        request.Headers.Add("Origin", origin);
        request.Headers.Add("Access-Control-Request-Method", "GET");
        request.Headers.Add("Access-Control-Request-Headers", "authorization,x-correlation-id");
        using var response = await client.SendAsync(request);
        Assert.Equal(allowed, response.Headers.Contains("Access-Control-Allow-Origin"));
        if (allowed) Assert.Equal(origin, response.Headers.GetValues("Access-Control-Allow-Origin").Single());
        Assert.False(response.Headers.Contains("Access-Control-Allow-Credentials"));
    }

    [Fact]
    public async Task ProductionCors_DefaultDeniesAllOrigins()
    {
        await using var factory = new ApiFactory(database.ConnectionString);
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("Origin", "http://localhost:5173");
        using var response = await client.GetAsync("/health/live");
        Assert.False(response.Headers.Contains("Access-Control-Allow-Origin"));
    }

    [Fact]
    public async Task OpenApi_DescribesHealthRoutesOnlyInDevelopment()
    {
        await using var development = new ApiFactory(database.ConnectionString, "Development");
        using var devClient = development.CreateClient();
        using var response = await devClient.GetAsync("/openapi/v1.json");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var paths = document.RootElement.GetProperty("paths");
        Assert.True(paths.TryGetProperty("/health/live", out _));
        Assert.True(paths.TryGetProperty("/health/ready", out _));
        Assert.DoesNotContain(paths.EnumerateObject(), path => path.Name.StartsWith("/_test"));
        await using var production = new ApiFactory(database.ConnectionString);
        using var prodClient = production.CreateClient();
        using var missing = await prodClient.GetAsync("/openapi/v1.json");
        await AssertProblem(missing, HttpStatusCode.NotFound, "not_found");
    }

    [Fact]
    public async Task Readiness_WhenConfigurationMissing_Returns503()
    {
        await using var factory = new ApiFactory("", settings:
            new Dictionary<string, string?> { ["POSTGRES_HOST"] = "" });
        using var client = factory.CreateClient();
        using var response = await client.GetAsync("/health/ready");
        await AssertProblem(response, HttpStatusCode.ServiceUnavailable, "service_unavailable");
    }

    [Fact]
    public async Task Readiness_PropagatesCancellation()
    {
        await using var factory = new ApiFactory(database.ConnectionString);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new DatabaseReadinessCheck(factory.Services.GetRequiredService<IServiceScopeFactory>())
                .CheckHealthAsync(new HealthCheckContext(), cancellation.Token));
    }
}
