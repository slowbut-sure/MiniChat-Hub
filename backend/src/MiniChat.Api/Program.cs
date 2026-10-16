using MiniChat.Infrastructure;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddHealthChecks();
builder.Services.AddInfrastructure(builder.Configuration);

var app = builder.Build();

// Liveness only: no database or external dependencies are checked.
app.MapHealthChecks("/health/live");

app.Run();
