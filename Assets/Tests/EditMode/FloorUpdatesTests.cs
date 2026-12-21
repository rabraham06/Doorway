using NUnit.Framework;
using UnityEditor;
using UnityEngine;

// Which copy of a floor the app loads (FloorUpdates): a download from the Doorway API only when it reads
// differently but has the same geometry as the floor built into the APK.
public class FloorUpdatesTests
{
    static string Json(string floor)
    {
        var asset = AssetDatabase.LoadAssetAtPath<TextAsset>($"Assets/Navigation/Data/{floor}.json");
        Assert.IsNotNull(asset, $"Missing {floor}.json");
        return asset.text;
    }

    [TearDown]
    public void NoSource() => FloorPlan.TextSource = null;

    [Test]
    public void Data_version_is_the_apis()
    {
        // The API's /api/buildings gives the same 16 hex digits: SHA-256 of the file's text.
        Assert.AreEqual(16, FloorUpdates.Version(Json("ba1-floor1")).Length);
        Assert.AreEqual(FloorUpdates.Version("{}"), FloorUpdates.Version("{}"));
        Assert.AreNotEqual(FloorUpdates.Version("{}"), FloorUpdates.Version("{ }"));
    }

    [Test]
    public void Without_a_download_the_built_in_floor_is_used()
    {
        string ba1 = Json("ba1-floor1");
        Assert.AreSame(ba1, FloorUpdates.Choose(ba1, null, out _));
        Assert.AreSame(ba1, FloorUpdates.Choose(ba1, "", out _));
    }

    [Test]
    public void A_download_with_new_wording_is_used()
    {
        string ba1 = Json("ba1-floor1");
        FloorPlan plan = JsonUtility.FromJson<FloorPlan>(ba1);
        plan.places[0].detail = "Renamed in the cloud";
        string download = JsonUtility.ToJson(plan);
        Assert.AreEqual(download, FloorUpdates.Choose(ba1, download, out string why), why);
    }

    [Test]
    public void A_download_with_new_geometry_is_not_used()
    {
        string ba1 = Json("ba1-floor1");
        FloorPlan moved = JsonUtility.FromJson<FloorPlan>(ba1);
        moved.nodes[0].x += 0.5f;
        Assert.AreSame(ba1, FloorUpdates.Choose(ba1, JsonUtility.ToJson(moved), out string why));
        StringAssert.Contains("moved", why);

        Assert.AreSame(ba1, FloorUpdates.Choose(ba1, Json("hec-floor1"), out _), "another building's floor");
        Assert.AreSame(ba1, FloorUpdates.Choose(ba1, "{not json", out _), "not JSON");
    }

    [Test]
    public void Load_reads_the_text_source_when_set()
    {
        var asset = AssetDatabase.LoadAssetAtPath<TextAsset>("Assets/Navigation/Data/ba1-floor1.json");
        FloorPlan plan = JsonUtility.FromJson<FloorPlan>(asset.text);
        plan.building = "From the cloud";
        string download = JsonUtility.ToJson(plan);
        FloorPlan.TextSource = a => download;
        Assert.AreEqual("From the cloud", FloorPlan.Load(asset).building);
        FloorPlan.TextSource = null;
        Assert.AreEqual("Business Administration I", FloorPlan.Load(asset).building);
    }
}
