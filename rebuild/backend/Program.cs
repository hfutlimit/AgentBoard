using System.Text.Json;
using AgentBoard.Api.Api.Common;
using AgentBoard.Api.Auth;
using AgentBoard.Api.Clients;
using AgentBoard.Api.Durable;
using AgentBoard.Api.Features.Health;
using AgentBoard.Api.Middleware;
using AgentBoard.Api.Realtime;
using AgentBoard.Application;
using AgentBoard.Application.Abstractions;
using AgentBoard.Application.Identity;
using AgentBoard.Application.Identity.Dtos;
using AgentBoard.Infrastructure;
using AgentBoard.Infrastructure.Persistence;
using AgentBoard.Rebuild;
using AgentBoard.Rebuild.Monitoring;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Configuration.Json;

if (args is ["--print-storage-schema"])
{
    Console.Write(NativeStorage.SchemaScript());
    return;
}
var builder = WebApplication.CreateBuilder(args);
var settings = builder.Configuration;
// The shared API project ships its own BFF settings. This host has a separate
// database and session key, including when run from a published directory.
foreach (var source in settings.Sources.OfType<JsonConfigurationSource>()
    .Where(s => Path.GetFileName(s.Path)?.StartsWith("appsettings.", StringComparison.OrdinalIgnoreCase) == true).ToArray())
    settings.Sources.Remove(source);
if (string.IsNullOrEmpty(settings["urls"]))
    builder.WebHost.UseUrls("http://127.0.0.1:5128");

var workspace = new DirectoryInfo(builder.Environment.ContentRootPath);
while (workspace.Parent is not null && !Directory.Exists(Path.Combine(workspace.FullName, "src", "backend-dotnet")))
    workspace = workspace.Parent;
var localCheckout = Directory.Exists(Path.Combine(workspace.FullName, "src", "backend-dotnet"));
var dataPath = Path.GetFullPath(settings["Rebuild:DataDirectory"] ?? (localCheckout
    ? Path.Combine(workspace.FullName, "tmp", "agentboard-rebuild")
    : Path.Combine(builder.Environment.ContentRootPath, "data")));
Directory.CreateDirectory(dataPath);
if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ASPNETCORE_TEMP")))
    Environment.SetEnvironmentVariable("ASPNETCORE_TEMP", dataPath);
settings["Rebuild:DataDirectory"] = dataPath;
settings["AgentBoard:Database:Provider"] ??= "sqlite";
if (!string.Equals(settings["AgentBoard:Database:Provider"], "sqlite", StringComparison.OrdinalIgnoreCase))
    throw new InvalidOperationException("The native rebuild requires a SQLite database connection.");
var sqlite = new SqliteConnectionStringBuilder(settings["AgentBoard:Database:ConnectionString"] ?? "");
if (string.IsNullOrWhiteSpace(sqlite.DataSource)) sqlite.DataSource = Path.Combine(dataPath, "agentboard.db");
sqlite.ForeignKeys = true;
settings["AgentBoard:Database:ConnectionString"] = sqlite.ToString();
settings["DurableWorkflow:DatabasePath"] ??= Path.Combine(dataPath, "durable-workflow.db");

builder.Logging.ClearProviders();
builder.Logging.AddJsonConsole();
builder.Logging.AddFilter("Microsoft", LogLevel.Warning);
builder.Logging.AddFilter("Microsoft.Hosting.Lifetime", LogLevel.Information);
builder.Logging.AddFilter("System.Net.Http.HttpClient.ProjectIntegrations", LogLevel.None);
builder.Services.AddHttpContextAccessor();
builder.Services.AddHttpClient();
builder.Services.AddHttpClient("ProjectIntegrations", client => client.Timeout = TimeSpan.FromSeconds(30))
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
builder.Services.AddApplication();
builder.Services.AddInfrastructure(settings);
builder.Services.ConfigureDbContext<AppDbContext>(options => options.ReplaceService<IModelCustomizer, RebuildModelCustomizer>());
builder.Services.AddScoped<ICurrentUser, CurrentUserService>();
builder.Services.AddSingleton<IPasswordHasher, Pbkdf2PasswordHasher>();
var secret = settings["AgentBoard:Jwt:Secret"] ?? Environment.GetEnvironmentVariable("AGENTBOARD_SECRET");
if (string.IsNullOrWhiteSpace(secret) || secret.StartsWith("REPLACE_WITH_", StringComparison.OrdinalIgnoreCase))
{
    // Keep local sessions valid across restarts without shipping a shared development credential.
    secret = LocalSessionKey.Load(dataPath);
}
if (secret.Length < 32) throw new InvalidOperationException("Set AgentBoard:Jwt:Secret to at least 32 characters.");
builder.Services.AddSingleton<ITokenService>(new HmacTokenService(secret, settings.GetValue("AgentBoard:Jwt:TtlSeconds", 172800)));
builder.Services.AddAuthentication("AgentBoard")
    .AddScheme<AuthenticationSchemeOptions, LocalAuthentication>("AgentBoard", null);
builder.Services.AddAuthorization();
builder.Services.AddScoped<FastApiTaskClient>();
builder.Services.AddSignalR().AddJsonProtocol(o => o.PayloadSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower);
builder.Services.AddOpenApi();
builder.Services.AddControllers(o =>
{
    o.Conventions.Add(new RebuildActionConvention());
    o.Filters.Add<DomainExceptionFilter>();
    o.Filters.Add<WorkspaceAuthorization>();
    o.Filters.Add<WebhookEventFilter>();
}).AddApplicationPart(typeof(HealthController).Assembly)
    .AddJsonOptions(o => o.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower);
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower);
builder.Services.AddSingleton<RequestTelemetry>();
builder.Services.AddSingleton<ProjectStatisticsCache>();
builder.Services.AddHostedService<WebhookSender>();
builder.Services.AddSingleton<AgentBoard.Rebuild.Collaboration.AgentPresenceFeed>();
builder.Services.AddHostedService<AgentBoard.Rebuild.Collaboration.ProposalOutboxPublisher>();
builder.Services.AddSingleton<RequestAudit>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<RequestAudit>());
builder.Services.Configure<DurableWorkflowOptions>(settings.GetSection("DurableWorkflow"));
builder.Services.AddScoped<DurableWorkflowGateFilter>();
builder.Services.AddSingleton<DurableServerRuntime>();
builder.Services.AddSingleton<FastApiTaskProjectionClient>();
builder.Services.AddHostedService<DurableServerOutboxService>();
builder.Services.AddHostedService<AgentBoard.Rebuild.Assignments.AssignmentEventPublisher>();
builder.Services.AddHostedService<DurableServerResultConsumerService>();
builder.Services.AddHostedService<DurableTaskProjectionService>();
builder.Services.AddSingleton<DurableTaskIntakeService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<DurableTaskIntakeService>());

var app = builder.Build();
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    await NativeStorage.InitializeAsync(db);
    var adminName = settings["Rebuild:BootstrapAdmin:Username"];
    if (!string.IsNullOrWhiteSpace(adminName) && !await db.Users.AnyAsync())
    {
        var password = settings["Rebuild:BootstrapAdmin:Password"]
            ?? throw new InvalidOperationException("BootstrapAdmin:Password is required for a bootstrap account.");
        await scope.ServiceProvider.GetRequiredService<IUserService>().CreateAsync(new CreateUserRequest(adminName, password, true));
    }
}
app.UseWebSockets();
app.UseRouting();
app.UseMiddleware<RequestIdMiddleware>();
app.UseMiddleware<TelemetryMiddleware>();
app.UseExceptionHandler(error => error.Run(async context =>
{
    context.Response.StatusCode = 500;
    context.Response.Headers[RequestIdMiddleware.HeaderName] = context.Items[RequestIdMiddleware.ContextKey]?.ToString();
    await context.Response.WriteAsJsonAsync(new { detail = "Internal server error", request_id = context.Items[RequestIdMiddleware.ContextKey] });
}));
app.UseAuthentication();
app.UseAuthorization();
app.Use(async (context, next) =>
{
    await next();
    if (context.Request.Path.StartsWithSegments("/api") && (context.Request.Method is "POST" or "PUT" or "PATCH" or "DELETE")
        && context.Response.StatusCode is >= 200 and < 300)
        context.RequestServices.GetRequiredService<ProjectStatisticsCache>().Invalidate();
});
app.Use(async (context, next) =>
{
    if (context.User.FindFirst("auth_scheme")?.Value == "api_key" &&
        context.Request.Path.StartsWithSegments("/api") && context.Request.Path != "/api/auth/introspect")
    {
        var required = context.Request.Method is "GET" or "HEAD" or "OPTIONS" ? "api:read" : "api:write";
        if (!LocalAuthentication.Grants(context.User, required))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await context.Response.WriteAsJsonAsync(new { detail = $"API key requires {required} permission" });
            return;
        }
    }
    await next();
});
app.MapControllers();
app.MapOpenApi();
app.MapHub<ProposalHub>("/hubs/proposals");
app.MapFallback("/api/{**path}", () => Results.NotFound(new { detail = "API route not found" }));

var publishedWeb = Path.Combine(AppContext.BaseDirectory, "wwwroot");
var spaPath = Path.GetFullPath(settings["Rebuild:WebRoot"] ?? (localCheckout && !File.Exists(Path.Combine(publishedWeb, "index.html"))
    ? Path.Combine(workspace.FullName, "rebuild", "frontend", "dist") : publishedWeb));
if (Directory.Exists(spaPath))
{
    var files = new PhysicalFileProvider(spaPath);
    var options = new StaticFileOptions { FileProvider = files };
    app.UseStaticFiles(options);
    app.MapFallbackToFile("index.html", options);
}
await app.RunAsync();
