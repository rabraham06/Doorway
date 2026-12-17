using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using UnityEngine;

namespace Doorway.Api.Data;

// Loads the floors the app ships (Assets/Navigation/Data/<building>-floor<n>.json) into the database. Each plan is
// checked by the app's own FloorPlan.Validate first, so the server never holds a floor the phone would refuse.
// Idempotent: a floor whose file hasn't changed (same SHA-256) is left alone.
public static partial class Seeder
{
    [GeneratedRegex(@"^(?<building>[a-z0-9]+)-floor(?<level>\d+)\.json$")]
    private static partial Regex FloorFile();

    public sealed record Result(string FloorId, string DataVersion, bool Changed, int Places);

    public static async Task<List<Result>> SeedAsync(DoorwayDb db, string dataDirectory, CancellationToken ct = default)
    {
        if (!Directory.Exists(dataDirectory))
            throw new DirectoryNotFoundException($"No floor data at {dataDirectory}.");
        var results = new List<Result>();
        foreach (string path in Directory.GetFiles(dataDirectory, "*.json").OrderBy(p => p, StringComparer.Ordinal))
        {
            Match match = FloorFile().Match(Path.GetFileName(path));
            if (!match.Success)
                continue;
            string json = await File.ReadAllTextAsync(path, ct);
            results.Add(await SeedFloorAsync(db, match.Groups["building"].Value, int.Parse(match.Groups["level"].Value),
                Path.GetFileName(path), json, ct));
        }
        return results;
    }

    public static async Task<Result> SeedFloorAsync(DoorwayDb db, string buildingId, int level, string fileName,
        string json, CancellationToken ct = default)
    {
        if (!FloorPlan.Validate(json, out string error))
            throw new FormatException($"{fileName}: {error}");
        FloorPlan plan = JsonUtility.FromJson<FloorPlan>(json);
        string floorId = $"{buildingId}-floor{level}";
        string version = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json)))[..16].ToLowerInvariant();

        Building? building = await db.Buildings.FindAsync(new object[] { buildingId }, ct);
        if (building == null)
        {
            building = new Building { Id = buildingId };
            db.Buildings.Add(building);
        }
        building.Name = plan.building;
        building.ShortName = string.IsNullOrEmpty(plan.shortName) ? buildingId.ToUpperInvariant() : plan.shortName;

        Floor? floor = await db.Floors.Include(f => f.Places).FirstOrDefaultAsync(f => f.Id == floorId, ct);
        bool changed = floor == null || floor.DataVersion != version;
        if (floor == null)
        {
            floor = new Floor { Id = floorId, BuildingId = buildingId };
            db.Floors.Add(floor);
        }
        if (changed)
        {
            floor.Name = plan.floor;
            floor.Level = level;
            floor.DataVersion = version;
            floor.Plan = json;
            floor.UpdatedAt = DateTime.UtcNow;
            db.Places.RemoveRange(floor.Places);
            floor.Places = plan.places.Select(p => new Place
            {
                FloorId = floorId,
                PlaceId = p.id,
                Name = p.name ?? p.id,
                Detail = p.detail ?? "",
                Kind = p.kind ?? "",
                SearchText = string.Join(' ', new[] { p.name, p.detail, p.kind, building.ShortName, building.Name, plan.floor }
                    .Where(s => !string.IsNullOrWhiteSpace(s))).ToLowerInvariant(),
            }).ToList();
        }
        await db.SaveChangesAsync(ct);
        return new Result(floorId, version, changed, floor.Places.Count);
    }
}
