using Doorway.Api.Data;
using Doorway.Api.Floors;
using Microsoft.EntityFrameworkCore;
using UnityEngine;

namespace Doorway.Api.Endpoints;

public static class FloorEndpoints
{
    public sealed record FloorSummary(string Id, string Name, int Level, string DataVersion);
    public sealed record BuildingSummary(string Id, string Name, string ShortName,
        List<FloorSummary> Floors);
    public sealed record SearchHit(string FloorId, string BuildingId, string Building, string Floor, string PlaceId,
        string Name, string Detail, string Kind, double Score);
    public sealed record Point(float X, float Z);
    public sealed record Step(float DistanceM, float Angle, string Maneuver);
    public sealed record RouteResult(string FloorId, string From, string To, string ToName, string Door, float LengthM,
        List<Point> Points, List<Step> Steps);

    public static void MapFloorEndpoints(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api");

        // Every building with its floors and their data versions: the app compares these with what it has.
        api.MapGet("/buildings", async (DoorwayDb db, CancellationToken ct) =>
            await db.Buildings.OrderBy(b => b.ShortName)
                .Select(b => new BuildingSummary(b.Id, b.Name, b.ShortName,
                    b.Floors.OrderBy(f => f.Level).Select(f => new FloorSummary(f.Id, f.Name, f.Level, f.DataVersion)).ToList()))
                .ToListAsync(ct));

        // One floor's plan, in the JSON shape the app bundles. The data version is the ETag, so a phone that has
        // the current floor gets a 304 and no body.
        api.MapGet("/floors/{id}", async (string id, HttpContext http, DoorwayDb db, CancellationToken ct) =>
        {
            var floor = await db.Floors.Where(f => f.Id == id).Select(f => new { f.DataVersion, f.Plan }).FirstOrDefaultAsync(ct);
            if (floor == null)
                return Results.NotFound(new { error = $"No floor \"{id}\"." });
            string etag = $"\"{floor.DataVersion}\"";
            http.Response.Headers.ETag = etag;
            http.Response.Headers.CacheControl = "no-cache";
            if (http.Request.Headers.IfNoneMatch.Contains(etag))
                return Results.StatusCode(StatusCodes.Status304NotModified);
            return Results.Text(floor.Plan, "application/json");
        });

        // Rooms across every building, best first: an exact name ("107") before fuzzy matches ("lecture hal").
        api.MapGet("/search", async (string? q, int? limit, DoorwayDb db, CancellationToken ct) =>
        {
            string query = (q ?? "").Trim().ToLowerInvariant();
            if (query.Length == 0)
                return Results.BadRequest(new { error = "Give a search: /api/search?q=107" });
            int take = Math.Clamp(limit ?? 20, 1, 50);
            string contains = "%" + query.Replace(@"\", @"\\").Replace("%", @"\%").Replace("_", @"\_") + "%";
            var hits = await db.Database.SqlQuery<SearchHit>($@"
                SELECT p.""FloorId"", f.""BuildingId"", b.""Name"" AS ""Building"", f.""Name"" AS ""Floor"",
                       p.""PlaceId"", p.""Name"", p.""Detail"", p.""Kind"",
                       (CASE WHEN lower(p.""Name"") = {query} THEN 2.0
                             WHEN p.""SearchText"" LIKE {contains} THEN 1.0 + word_similarity({query}, p.""SearchText"")
                             ELSE word_similarity({query}, p.""SearchText"") END)::float8 AS ""Score""
                FROM ""Places"" p
                JOIN ""Floors"" f ON f.""Id"" = p.""FloorId""
                JOIN ""Buildings"" b ON b.""Id"" = f.""BuildingId""
                WHERE lower(p.""Name"") = {query} OR p.""SearchText"" LIKE {contains}
                   OR word_similarity({query}, p.""SearchText"") >= 0.4
                ORDER BY ""Score"" DESC, p.""Name""
                LIMIT {take}").ToListAsync(ct);
            return Results.Ok(hits);
        });

        // A walking route on one floor, from a place (its first door) or a walkway node, to a place's nearest door:
        // Router.cs, the app's own code.
        api.MapGet("/route", async (string? floor, string? from, string? to, FloorPlans plans, CancellationToken ct) =>
        {
            if (string.IsNullOrEmpty(floor) || string.IsNullOrEmpty(from) || string.IsNullOrEmpty(to))
                return Results.BadRequest(new { error = "Give floor, from and to: /api/route?floor=ba1-floor1&from=119&to=107" });
            var loaded = await plans.GetAsync(floor, ct);
            if (loaded == null)
                return Results.NotFound(new { error = $"No floor \"{floor}\"." });
            var (plan, router) = loaded.Value;

            PlanPlace? destination = plan.places.Find(p => p.id == to);
            if (destination == null)
                return Results.NotFound(new { error = $"No place \"{to}\" on {floor}." });
            string? startNode = plan.places.Find(p => p.id == from)?.doors[0].node
                ?? (plan.NodeIndex(from) >= 0 ? from : null);
            if (startNode == null)
                return Results.NotFound(new { error = $"No place or node \"{from}\" on {floor}." });

            Route? route = router.FindRoute(startNode, destination);
            if (route == null)
                return Results.NotFound(new { error = $"No way from \"{from}\" to \"{to}\"." });
            var steps = route.turns
                .Select(t => new Step(t.distance, t.angle, Route.Classify(t.angle).ToString()))
                .Append(new Step(route.length, 0f, Maneuver.Arrive.ToString()))
                .ToList();
            return Results.Ok(new RouteResult(floor, from, destination.id, destination.name, route.door.node, route.length,
                route.points.Select(p => new Point(p.x, p.y)).ToList(), steps));
        });
    }
}
