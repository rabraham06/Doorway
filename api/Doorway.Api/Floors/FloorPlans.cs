using System.Collections.Concurrent;
using Doorway.Api.Data;
using Microsoft.EntityFrameworkCore;
using UnityEngine;

namespace Doorway.Api.Floors;

// Parsed floor plans and their routers, kept in memory per data version: a plan is read from the database again
// only when its floor has changed (a new seed), so a route costs one small query and the app's Dijkstra.
public sealed class FloorPlans(IServiceScopeFactory scopes)
{
    sealed record Entry(string Version, FloorPlan Plan, Router Router);

    readonly ConcurrentDictionary<string, Entry> m_Cache = new();

    public async Task<(FloorPlan Plan, Router Router)?> GetAsync(string floorId, CancellationToken ct)
    {
        using IServiceScope scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DoorwayDb>();
        string? version = await db.Floors.Where(f => f.Id == floorId).Select(f => f.DataVersion).FirstOrDefaultAsync(ct);
        if (version == null)
            return null;
        if (m_Cache.TryGetValue(floorId, out Entry? entry) && entry.Version == version)
            return (entry.Plan, entry.Router);

        string json = await db.Floors.Where(f => f.Id == floorId).Select(f => f.Plan).FirstAsync(ct);
        FloorPlan plan = JsonUtility.FromJson<FloorPlan>(json);
        entry = new Entry(version, plan, new Router(plan));
        m_Cache[floorId] = entry;
        return (entry.Plan, entry.Router);
    }
}
