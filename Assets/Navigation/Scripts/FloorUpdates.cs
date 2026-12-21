using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;

// Which copy of a floor the app uses: the one built into the APK, or a newer one from the Doorway API
// (FloorUpdater downloads them). No networking or files here, so it's tested on its own.
//
// A floor's walls, walkable map, place map and map pictures are built into the APK from its geometry. So a
// download is used only when its geometry is the same as the built-in floor's: the same walkway nodes and links,
// the same places with the same doors, the same picture and the same spot on Earth. What may change is what
// people read: names, details, kinds, labels and signs. A floor with new geometry needs a new APK.
public static class FloorUpdates
{
    // A floor's data version: the first 16 hex digits of its JSON's SHA-256, as the API gives it.
    public static string Version(string json)
    {
        using var sha = SHA256.Create();
        byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(json ?? ""));
        var text = new StringBuilder(16);
        for (int i = 0; i < 8; i++)
            text.Append(hash[i].ToString("x2"));
        return text.ToString();
    }

    // The JSON to load: the downloaded copy if there is one, it's a sound plan and it fits the built-in floor;
    // otherwise the built-in one. why says what was decided, for the log.
    public static string Choose(string builtIn, string downloaded, out string why)
    {
        if (string.IsNullOrEmpty(downloaded))
        {
            why = "no download";
            return builtIn;
        }
        if (downloaded == builtIn)
        {
            why = "the download is the built-in floor";
            return builtIn;
        }
        if (!FloorPlan.Validate(downloaded, out string error))
        {
            why = $"the download isn't a sound floor plan: {error}";
            return builtIn;
        }
        FloorPlan ours, theirs;
        try
        {
            ours = JsonUtility.FromJson<FloorPlan>(builtIn);
            theirs = JsonUtility.FromJson<FloorPlan>(downloaded);
        }
        catch (Exception e)
        {
            why = $"couldn't read a plan: {e.Message}";
            return builtIn;
        }
        string different = GeometryDifference(ours, theirs);
        if (different != null)
        {
            why = $"the download's geometry differs from the built-in floor ({different}); it needs a new APK";
            return builtIn;
        }
        why = $"using the download (data {Version(downloaded)})";
        return downloaded;
    }

    // Null if the two plans have the same geometry, else the first difference found.
    public static string GeometryDifference(FloorPlan a, FloorPlan b)
    {
        if (a == null || b == null)
            return "a plan is missing";

        if (a.nodes.Count != b.nodes.Count)
            return $"{a.nodes.Count} nodes became {b.nodes.Count}";
        var nodes = new Dictionary<string, PlanNode>();
        foreach (PlanNode n in a.nodes)
            nodes[n.id] = n;
        foreach (PlanNode n in b.nodes)
        {
            if (!nodes.TryGetValue(n.id, out PlanNode old))
                return $"new node {n.id}";
            if (!Near(old.x, n.x) || !Near(old.z, n.z))
                return $"node {n.id} moved";
        }

        if (a.edges.Count != b.edges.Count)
            return $"{a.edges.Count} links became {b.edges.Count}";
        var edges = new HashSet<string>();
        foreach (PlanEdge e in a.edges)
            edges.Add(EdgeKey(e));
        foreach (PlanEdge e in b.edges)
            if (!edges.Contains(EdgeKey(e)))
                return $"new link {e.a}-{e.b}";

        if (a.places.Count != b.places.Count)
            return $"{a.places.Count} places became {b.places.Count}";
        var places = new Dictionary<string, PlanPlace>();
        foreach (PlanPlace p in a.places)
            places[p.id] = p;
        foreach (PlanPlace p in b.places)
        {
            if (!places.TryGetValue(p.id, out PlanPlace old))
                return $"new place {p.id}";
            int oldDoors = old.doors?.Count ?? 0, newDoors = p.doors?.Count ?? 0;
            if (oldDoors != newDoors)
                return $"place {p.id}'s doors changed";
            for (int i = 0; i < newDoors; i++)
            {
                PlanDoor x = old.doors[i], y = p.doors[i];
                if (x.node != y.node || !Near(x.dx, y.dx) || !Near(x.dz, y.dz))
                    return $"place {p.id}'s doors changed";
            }
        }

        PlanImage i1 = a.image, i2 = b.image;
        if (i1 == null || i2 == null || i1.width != i2.width || i1.height != i2.height || !Near(i1.left, i2.left)
            || !Near(i1.top, i2.top) || !Near(i1.metersPerPixel, i2.metersPerPixel, 1e-6f))
            return "the map picture's size or position changed";

        PlanGeo g1 = a.geo, g2 = b.geo;
        if ((g1 == null) != (g2 == null)
            || g1 != null && (!Near(g1.lat, g2.lat, 1e-5f) || !Near(g1.lon, g2.lon, 1e-5f) || !Near(g1.angle, g2.angle)
                              || !Near(g1.x, g2.x) || !Near(g1.z, g2.z)))
            return "where the floor sits on Earth changed";

        return null;
    }

    static string EdgeKey(PlanEdge e) => string.CompareOrdinal(e.a, e.b) < 0 ? $"{e.a}\n{e.b}" : $"{e.b}\n{e.a}";

    // Within a millimetre (plan metres) or the given tolerance: JSON round-trips floats.
    static bool Near(float x, float y, float tolerance = 1e-3f) => Math.Abs(x - y) <= tolerance;
}
