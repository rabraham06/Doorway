using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Doorway.Api.Data;
using Doorway.Api.Walks;
using Microsoft.EntityFrameworkCore;

namespace Doorway.Api.Endpoints;

public static class WalkEndpoints
{
    // A log a phone keeps is well under this (the largest recorded field walk is about 600 KB).
    const int MaxLogBytes = 8 * 1024 * 1024;
    // The key ships inside the APK, where anyone can find it, so a day's new logs are capped whoever sends them.
    // Unless Doorway:MaxWalksPerDay says otherwise. A phone over the cap keeps its log and tries again.
    const int DefaultMaxWalksPerDay = 200;

    public sealed record WalkReceipt(Guid Id, string Kind, string AppVersion, double DurationS, bool Arrived,
        int Checkpoints, double? CheckpointErrorMedianM, bool Duplicate);
    public sealed record VersionStats(string AppVersion, int Logs, int Walks, double? ArrivedShare,
        int Checkpoints, double? CheckpointErrorMedianM);
    public sealed record Stats(int Logs, int Walks, int IndoorSessions, List<VersionStats> ByVersion);

    public static void MapWalkEndpoints(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api");

        // The app posts a finished log (the CSV PoseLog.cs writes, gzip Content-Encoding welcome) with its key and a
        // hash of the phone. The same log sent twice comes back as the first upload, so the app can just retry.
        api.MapPost("/walks", async (HttpRequest request, DoorwayDb db, IConfiguration config, CancellationToken ct) =>
        {
            string? key = config["Doorway:AppKey"];
            if (string.IsNullOrEmpty(key) || !KeyMatches(request.Headers["X-Doorway-Key"].ToString(), key))
                return Results.Unauthorized();
            string device = request.Headers["X-Doorway-Device"].ToString().Trim();
            string name = request.Headers["X-Doorway-Log"].ToString().Trim();
            if (device.Length is 0 or > 64 || name.Length is 0 or > 64)
                return Results.BadRequest(new { error = "Send X-Doorway-Device and X-Doorway-Log headers (1 to 64 characters)." });

            string text;
            try
            {
                text = await ReadBodyAsync(request, ct);
            }
            catch (InvalidDataException e)
            {
                return Results.BadRequest(new { error = e.Message });
            }

            Walk? existing = await db.Walks.AsNoTracking().FirstOrDefaultAsync(w => w.Device == device && w.Name == name, ct);
            if (existing != null)
                return Results.Ok(Receipt(existing, duplicate: true));

            WalkLog log;
            try
            {
                log = WalkLog.Parse(text);
            }
            catch (FormatException e)
            {
                return Results.BadRequest(new { error = e.Message });
            }
            DateTime dayAgo = DateTime.UtcNow.AddDays(-1);
            int max = config.GetValue("Doorway:MaxWalksPerDay", DefaultMaxWalksPerDay);
            if (await db.Walks.CountAsync(w => w.ReceivedAt > dayAgo, ct) >= max)
                return Results.Json(new { error = "Enough logs for one day. Try again later." },
                    statusCode: StatusCodes.Status429TooManyRequests);
            WalkLog.Summary s = log.Summarize();
            var walk = new Walk
            {
                Id = Guid.NewGuid(),
                Device = device,
                Name = name,
                Kind = log.Kind,
                AppVersion = log.Version,
                Origin = log.Origin,
                Destination = log.Destination,
                Place = log.Place,
                DurationS = s.DurationS,
                Arrived = s.Arrived,
                Realigns = s.Realigns,
                Reroutes = s.Reroutes,
                WalkedM = Finite(s.WalkedM),
                Checkpoints = s.Checkpoints,
                CheckpointErrorMedianM = Finite(s.CheckpointErrorMedianM),
                CheckpointErrorMaxM = Finite(s.CheckpointErrorMaxM),
                ReceivedAt = DateTime.UtcNow,
                LogGzip = Gzip(text),
                CheckpointErrors = log.Checkpoints()
                    .Select(c => new CheckpointError { T = c.T, Door = c.Door, ErrorM = Finite(c.ErrorM), State = c.State })
                    .ToList(),
            };
            db.Walks.Add(walk);
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException e) when (e.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation })
            {
                // The same log arrived twice at once: the other request saved it first.
                db.ChangeTracker.Clear();
                existing = await db.Walks.AsNoTracking().FirstAsync(w => w.Device == device && w.Name == name, ct);
                return Results.Ok(Receipt(existing, duplicate: true));
            }
            return Results.Created($"/api/walks/{walk.Id}", Receipt(walk, duplicate: false));
        }).RequireRateLimiting("uploads");

        // How the positioning is doing, per app version: the numbers the Databricks notebook gives, live.
        api.MapGet("/stats", async (DoorwayDb db, CancellationToken ct) =>
        {
            var byVersion = await db.Database.SqlQuery<VersionStats>($@"
                SELECT w.""AppVersion"",
                       count(*)::int AS ""Logs"",
                       count(*) FILTER (WHERE w.""Kind"" = 'walk')::int AS ""Walks"",
                       avg(CASE WHEN w.""Arrived"" THEN 1.0 ELSE 0.0 END) FILTER (WHERE w.""Kind"" = 'walk')::float8 AS ""ArrivedShare"",
                       (SELECT count(*)::int FROM ""CheckpointErrors"" c JOIN ""Walks"" v ON v.""Id"" = c.""WalkId""
                         WHERE v.""AppVersion"" = w.""AppVersion"" AND c.""ErrorM"" IS NOT NULL) AS ""Checkpoints"",
                       (SELECT percentile_cont(0.5) WITHIN GROUP (ORDER BY c.""ErrorM"")
                          FROM ""CheckpointErrors"" c JOIN ""Walks"" v ON v.""Id"" = c.""WalkId""
                         WHERE v.""AppVersion"" = w.""AppVersion"")::float8 AS ""CheckpointErrorMedianM""
                FROM ""Walks"" w
                GROUP BY w.""AppVersion""
                ORDER BY w.""AppVersion"" DESC").ToListAsync(ct);
            int walks = byVersion.Sum(v => v.Walks), logs = byVersion.Sum(v => v.Logs);
            return Results.Ok(new Stats(logs, walks, logs - walks, byVersion));
        });
    }

    static WalkReceipt Receipt(Walk w, bool duplicate) =>
        new(w.Id, w.Kind, w.AppVersion, w.DurationS, w.Arrived, w.Checkpoints, w.CheckpointErrorMedianM, duplicate);

    static double? Finite(double v) => double.IsFinite(v) ? v : null;

    static bool KeyMatches(string given, string expected) =>
        CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(given)),
            SHA256.HashData(Encoding.UTF8.GetBytes(expected)));

    static async Task<string> ReadBodyAsync(HttpRequest request, CancellationToken ct)
    {
        Stream body = request.Body;
        if (request.Headers.ContentEncoding.ToString().Equals("gzip", StringComparison.OrdinalIgnoreCase))
            body = new GZipStream(body, CompressionMode.Decompress);
        var buffer = new MemoryStream();
        var chunk = new byte[81920];
        try
        {
            int read;
            while ((read = await body.ReadAsync(chunk, ct)) > 0)
            {
                buffer.Write(chunk, 0, read);
                if (buffer.Length > MaxLogBytes)
                    throw new InvalidDataException($"The log is larger than {MaxLogBytes / (1024 * 1024)} MB.");
            }
        }
        catch (InvalidDataException) when (body is GZipStream)
        {
            throw new InvalidDataException("The body says gzip but isn't valid gzip, or is too large.");
        }
        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    static byte[] Gzip(string text)
    {
        var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.SmallestSize))
            gzip.Write(Encoding.UTF8.GetBytes(text));
        return output.ToArray();
    }
}
