var builder = WebApplication.CreateBuilder(args);

builder.Services.AddHealthChecks();

var app = builder.Build();

// Liveness only: no database or external dependencies are checked.
app.MapHealthChecks("/health/live");

app.Run();
