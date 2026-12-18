using Doorway.Api.Data;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Doorway.Api.Tests;

// The API against a real Postgres: a fresh database per test run, migrated and seeded at start-up with the floors
// the app ships (as in Azure), dropped at the end. The server comes from DOORWAY_TEST_POSTGRES (a connection string without a database),
// or a local Postgres with user and password "doorway" (docker compose up db). CI runs a Postgres service.
public sealed class DatabaseFixture : IAsyncLifetime
{
    public const string AppKey = "test-key";
    static readonly string Server = Environment.GetEnvironmentVariable("DOORWAY_TEST_POSTGRES")
        ?? "Host=localhost;Port=5432;Username=doorway;Password=doorway";

    readonly string m_Database = $"doorway_test_{Guid.NewGuid():N}";
    public string ConnectionString => new NpgsqlConnectionStringBuilder(Server) { Database = m_Database }.ConnectionString;
    public WebApplicationFactory<Program> Factory { get; private set; } = null!;

    public static string RepoRoot
    {
        get
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "Assets", "Navigation", "Data")))
                dir = dir.Parent;
            return dir?.FullName ?? throw new DirectoryNotFoundException("Can't find the repository root from the test's folder.");
        }
    }

    public static string DataFolder => Path.Combine(RepoRoot, "Assets", "Navigation", "Data");

    public async Task InitializeAsync()
    {
        Factory = new WebApplicationFactory<Program>().WithWebHostBuilder(web =>
        {
            web.UseEnvironment("Testing");
            web.UseSetting("ConnectionStrings:Doorway", ConnectionString);
            web.UseSetting("Database:MigrateOnStartup", "true");
            web.UseSetting("Database:SeedFrom", "data");   // as in Azure: the floors deployed with the API
            web.UseSetting("Doorway:AppKey", AppKey);
        });
        _ = Factory.Server;   // starts the app, which creates the database, migrates it and loads the floors
        await Task.CompletedTask;
    }

    public DoorwayDb NewDb()
    {
        var options = new DbContextOptionsBuilder<DoorwayDb>().UseNpgsql(ConnectionString).Options;
        return new DoorwayDb(options);
    }

    public async Task DisposeAsync()
    {
        await Factory.DisposeAsync();
        NpgsqlConnection.ClearAllPools();
        await using var connection = new NpgsqlConnection(Server);
        await connection.OpenAsync();
        await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{m_Database}\" WITH (FORCE)", connection);
        await drop.ExecuteNonQueryAsync();
    }
}

[CollectionDefinition("api")]
public sealed class ApiCollection : ICollectionFixture<DatabaseFixture>;
