using System.Text.RegularExpressions;

namespace Doorway.Api.Endpoints;

public static partial class MapImageEndpoints
{
    [GeneratedRegex("^[a-z0-9]+-floor[0-9]+$")]
    private static partial Regex FloorId();

    // A floor's map picture for the web map: maps/<floor>-map-campus.png, shipped with the API from
    // Assets/Navigation/Data. It covers the same plan area as the floor's "image" field.
    public static void MapMapImages(this IEndpointRouteBuilder app)
    {
        string folder = Path.Combine(AppContext.BaseDirectory, "maps");
        app.MapGet("/maps/{floorId}.png", (string floorId, HttpContext http) =>
        {
            if (!FloorId().IsMatch(floorId))
                return Results.NotFound();
            string path = Path.Combine(folder, $"{floorId}-map-campus.png");
            if (!File.Exists(path))
                return Results.NotFound();
            http.Response.Headers.CacheControl = "public, max-age=86400";
            return Results.File(path, "image/png", enableRangeProcessing: false,
                lastModified: File.GetLastWriteTimeUtc(path));
        });
    }
}
