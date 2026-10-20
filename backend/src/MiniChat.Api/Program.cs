using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using MiniChat.Api.Configuration;
using MiniChat.Api.Errors;
using MiniChat.Api.Observability;
using MiniChat.Infrastructure;
using MiniChat.Infrastructure.Persistence;
using MiniChat.Api.Realtime;
using Microsoft.AspNetCore.SignalR;

var builder = WebApplication.CreateBuilder(args);

builder.Logging.ClearProviders();
builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.None);
builder.Logging.AddFilter("Microsoft.EntityFrameworkCore", LogLevel.None);
builder.Logging.AddFilter("Npgsql", LogLevel.None);
builder.WebHost.ConfigureKestrel(options => { options.Limits.MaxRequestBodySize = RequestBoundaries.MaxBodyBytes; options.Limits.MaxRequestLineSize = 4096; });
builder.Services.AddTrafficLimits();
builder.Logging.AddJsonConsole(options => options.IncludeScopes = true);
builder.Services.AddHealthChecks().AddCheck<DatabaseReadinessCheck>(
    "database", tags: ["ready"], timeout: TimeSpan.FromSeconds(5));
builder.Services.AddInfrastructure(builder.Configuration);
builder.Services.AddJwtAuthentication();
builder.Services.AddSingleton<HubTrafficFilter>();
builder.Services.AddSignalR(options => { options.EnableDetailedErrors = false; options.MaximumReceiveMessageSize = 4096; options.MaximumParallelInvocationsPerClient = 1; options.AddFilter<HubTrafficFilter>(); });
builder.Services.AddSingleton<IUserIdProvider, SubjectUserIdProvider>();
builder.Services.AddSingleton<ConnectionRegistry>();
builder.Services.AddSingleton<MiniChat.Application.Rooms.IRoomSubscriptions>(services => services.GetRequiredService<ConnectionRegistry>());
builder.Services.AddScoped<ChatSubscriptions>();
builder.Services.AddScoped<MiniChat.Application.Messages.IMessageEvents, SignalRMessageEvents>();
builder.Services.AddScoped<MiniChat.Application.Notifications.INotificationEvents, SignalRNotificationEvents>();
builder.Services.AddExceptionHandler<GlobalExceptionHandler>();
builder.Services.AddSingleton<IProblemDetailsWriter, ApiProblemWriter>();
builder.Services.AddProblemDetails();
builder.Services.AddControllers(options => { options.Filters.Add<ProblemDetailsResultFilter>(); options.Filters.Add(new RequestSizeLimitAttribute(RequestBoundaries.MaxBodyBytes)); })
    .ConfigureApiBehaviorOptions(options =>
    {
        options.InvalidModelStateResponseFactory = context =>
        {
            // Binding errors can contain attempted values or raw parser exceptions.
            var errors = context.ModelState.Where(entry => entry.Value?.Errors.Count > 0)
                .Select(entry => entry.Key.Length <= 128
                    && entry.Key.All(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '_')
                    ? entry.Key : "request")
                .Distinct()
                .ToDictionary(key => key, _ => new[] { "The value is missing or invalid." });
            var problem = new ValidationProblemDetails(errors) { Status = 400 };
            ApiProblems.Prepare(context.HttpContext, problem);
            return new BadRequestObjectResult(problem);
        };
    });
builder.Services.AddAuthOpenApi();
builder.Services.AddOptions<CorsSettings>().BindConfiguration("Cors")
    .Validate(settings => settings.IsValid(), "CORS origins must be exact HTTP(S) origins without paths or wildcards.")
    .ValidateOnStart();
builder.Services.AddCors();
builder.Services.AddOptions<Microsoft.AspNetCore.Cors.Infrastructure.CorsOptions>()
    .Configure<IOptions<CorsSettings>>((options, settings) =>
    {
        options.AddDefaultPolicy(policy =>
        {
            if (settings.Value.AllowedOrigins.Length > 0) policy.WithOrigins(settings.Value.AllowedOrigins);
            policy.WithMethods("GET", "POST", "PUT", "PATCH", "DELETE", "OPTIONS")
                .WithHeaders("Content-Type", "Authorization", RequestContextMiddleware.HeaderName)
                .WithExposedHeaders(RequestContextMiddleware.HeaderName);
        });
    });

var app = builder.Build();

app.UseMiddleware<RequestContextMiddleware>();
app.UseExceptionHandler(new ExceptionHandlerOptions
{
    // The handler logs only safe metadata; never let framework diagnostics log the raw exception.
    SuppressDiagnosticsCallback = _ => true
});
app.UseRouting();
app.UseCors();
app.UseMiddleware<RequestBoundaries>();
app.UseStatusCodePages(context =>
    ApiProblems.WriteAsync(context.HttpContext, context.HttpContext.Response.StatusCode, context.HttpContext.RequestAborted));
app.UseAuthentication();
app.UseRateLimiter();
app.UseAuthorization();
app.MapControllers();
app.MapHub<ChatHub>("/hubs/chat", options => options.CloseOnAuthenticationExpiration = true);
if (app.Environment.IsDevelopment() && app.Configuration.GetValue<bool>("OpenApi:Enabled"))
{
    app.MapOpenApi();
}

app.Run();

public partial class Program;
