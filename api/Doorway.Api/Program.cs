using System.Threading.RateLimiting;
using Azure.Core;
using Azure.Identity;
using Azure.Monitor.OpenTelemetry.AspNetCore;
using Doorway.Api.Data;
using Doorway.Api.Endpoints;
using Doorway.Api.Floors;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

string connection = builder.Configuration.GetConnectionString("Doorway")
    ?? throw new InvalidOperationException("Set the connection string ConnectionStrings:Doorway (env ConnectionStrings__Doorway).");
// In Azure the database has no password: the web app signs in as its managed identity, with an Entra token
// that Npgsql refreshes well before it expires (they last about an hour).
bool entraAuth = builder.Configuration.GetValue<bool>("Database:UseEntraAuth");
var credential = entraAuth ? new DefaultAzureCredential() : null;
builder.Services.AddDbContext<DoorwayDb>(options => options.UseNpgsql(connection, npgsql =>
{
    if (credential != null)
        npgsql.ConfigureDataSource(source => source.UsePeriodicPasswordProvider(async (_, ct) =>
                (await credential.GetTokenAsync(new TokenRequestContext(["https://ossrdbms-aad.database.windows.net/.default"]), ct)).Token,
            TimeSpan.FromMinutes(30), TimeSpan.FromSeconds(10)));
}));

// Requests, dependencies (Postgres), exceptions and logs to Application Insights, when Azure gives a connection string.
if (!string.IsNullOrEmpty(builder.Configuration["APPLICATIONINSIGHTS_CONNECTION_STRING"]))
    builder.Services.AddOpenTelemetry().UseAzureMonitor();
builder.Services.AddSingleton<FloorPlans>();
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.NumberHandling =
    System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals);

// Uploads are the only writes: a phone sends a few logs a walk, so 30 a minute per address is generous.
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.AddPolicy("uploads", http => RateLimitPartition.GetFixedWindowLimiter(
        http.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 30, Window = TimeSpan.FromMinutes(1) }));
});

var app = builder.Build();

// Brings the schema up to date at start-up: local runs, tests, and Azure (one instance, so no race).
if (app.Configuration.GetValue<bool>("Database:MigrateOnStartup"))
{
    using IServiceScope scope = app.Services.CreateScope();
    await scope.ServiceProvider.GetRequiredService<DoorwayDb>().Database.MigrateAsync();
}

// In Azure the deployed package carries the floor files (data/, from Assets/Navigation/Data): load any that changed.
string? seedFrom = app.Configuration["Database:SeedFrom"];
if (!string.IsNullOrEmpty(seedFrom) && !(args.Length > 0 && args[0] == "seed"))
{
    using IServiceScope scope = app.Services.CreateScope();
    string folder = Path.Combine(AppContext.BaseDirectory, seedFrom);
    foreach (var result in await Seeder.SeedAsync(scope.ServiceProvider.GetRequiredService<DoorwayDb>(), folder))
        app.Logger.LogInformation("Floor {Floor}: {State} (data {Version})", result.FloorId,
            result.Changed ? "updated" : "unchanged", result.DataVersion);
}

// `dotnet Doorway.Api.dll seed <folder>`: load the app's floor files into the database, then exit.
if (args.Length > 0 && args[0] == "seed")
{
    string folder = args.Length > 1 ? args[1] : Path.Combine("..", "..", "Assets", "Navigation", "Data");
    using IServiceScope scope = app.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<DoorwayDb>();
    foreach (var result in await Seeder.SeedAsync(db, folder))
        Console.WriteLine($"{result.FloorId}: {(result.Changed ? "updated" : "unchanged")} ({result.Places} places, data {result.DataVersion})");
    return;
}

app.UseRateLimiter();

// The API and the health check are for the web map's scripts, the Android app, the deploy's smoke test and Azure's
// monitoring, not for reading in a browser tab: a page typed into the address bar or opened from a link (the
// browser marks it Sec-Fetch-Dest: document) gets a 404. The map's own fetch() calls are marked "empty", and the
// app, curl and Azure send no such header, so they're unaffected.
app.Use(async (http, next) =>
{
    PathString path = http.Request.Path;
    if ((path.StartsWithSegments("/api") || path.StartsWithSegments("/healthz"))
        && http.Request.Headers["Sec-Fetch-Dest"] == "document")
    {
        http.Response.StatusCode = StatusCodes.Status404NotFound;
        return;
    }
    await next(http);
});

// The web map (wwwroot/index.html) at /.
app.UseDefaultFiles();
app.UseStaticFiles();

// App Service's health check and the deploy's smoke test: the database answers and its schema is current.
app.MapGet("/healthz", async (DoorwayDb db, CancellationToken ct) =>
{
    if (!await db.Database.CanConnectAsync(ct))
        return Results.Json(new { status = "database unreachable" }, statusCode: StatusCodes.Status503ServiceUnavailable);
    var pending = (await db.Database.GetPendingMigrationsAsync(ct)).ToList();
    return pending.Count == 0
        ? Results.Ok(new { status = "ok" })
        : Results.Json(new { status = "migrations pending", pending }, statusCode: StatusCodes.Status503ServiceUnavailable);
});

app.MapFloorEndpoints();
app.MapMapImages();
app.MapWalkEndpoints();

app.Run();

// For WebApplicationFactory in the tests.
public partial class Program;
