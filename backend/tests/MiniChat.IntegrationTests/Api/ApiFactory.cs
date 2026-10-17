using System.Collections.Concurrent;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace MiniChat.IntegrationTests.Api;

public sealed class ApiFactory(string connectionString, string environment = "Production",
    IDictionary<string, string?>? settings = null) : WebApplicationFactory<Program>
{
    public TestLogProvider Logs { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(environment);
        builder.ConfigureAppConfiguration((_, configuration) =>
        {
            var values = new Dictionary<string, string?>
            {
                ["ConnectionStrings:MiniChat"] = connectionString
            };
            if (settings is not null)
                foreach (var pair in settings) values[pair.Key] = pair.Value;
            configuration.AddInMemoryCollection(values);
        });
        builder.ConfigureServices(services =>
        {
            // These probe endpoints exist only in the test assembly, never in the deployed API.
            services.AddControllers().AddApplicationPart(typeof(FoundationProbeController).Assembly);
            services.AddSingleton<ILoggerProvider>(Logs);
        });
    }
}

public sealed class TestLogProvider : ILoggerProvider
{
    public ConcurrentQueue<string> Entries { get; } = new();
    public ILogger CreateLogger(string categoryName) => new TestLogger(Entries);
    public void Dispose() { }

    private sealed class TestLogger(ConcurrentQueue<string> entries) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            entries.Enqueue(formatter(state, exception));
            if (exception is not null) entries.Enqueue(exception.ToString());
        }
    }
}
