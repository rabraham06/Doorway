using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.Networking;

// Keeps the app's floors up to date from the Doorway API (api/), so a renamed room or a corrected detail reaches
// phones without a new APK. The app still works fully offline: the floors built into the APK are always there.
//
// - At start-up, FloorPlan.Load is pointed at the floors downloaded earlier (FloorUpdates decides whether one fits).
// - A few seconds after the app opens, it asks the API for every floor's data version, downloads any floor that
//   changed and keeps it under persistentDataPath/floors. Downloads are used from the next start, never mid-walk.
// - No network, a slow API (it sleeps when idle) or a bad answer just means the floors stay as they are.
public class FloorUpdater : MonoBehaviour
{
    // The live API. Override for testing with PlayerPrefs "doorway.api" (empty turns updates off).
    public const string DefaultApi = "https://doorway-dgv3xj2hdgvr6.azurewebsites.net";
    const string ApiPref = "doorway.api";
    const float StartDelay = 5f;   // after the scene opens, so the download doesn't compete with it
    const int TimeoutSeconds = 30; // the free App Service plan can take ~20 s to wake

    static string Folder => Path.Combine(Application.persistentDataPath, "floors");
    static string PathOf(string floorId) => Path.Combine(Folder, floorId + ".json");

    // Floor id -> the data version of the JSON this run loaded (built-in or downloaded).
    static readonly Dictionary<string, string> s_InUse = new Dictionary<string, string>();

    public static string Api => PlayerPrefs.GetString(ApiPref, DefaultApi).TrimEnd('/');

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    static void UseDownloads()
    {
        FloorPlan.TextSource = TextFor;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void StartChecking()
    {
        if (string.IsNullOrEmpty(Api))
            return;
        var host = new GameObject(nameof(FloorUpdater)) { hideFlags = HideFlags.HideInHierarchy };
        DontDestroyOnLoad(host);
        host.AddComponent<FloorUpdater>();
    }

    // FloorPlan.TextSource: the floor's downloaded JSON when it fits the built-in one, else the built-in JSON.
    static string TextFor(TextAsset asset)
    {
        string builtIn = asset.text;
        if (!Application.isPlaying)   // the editor's builders and edit-mode tests use the assets as they are
            return builtIn;
        string downloaded = null;
        try
        {
            if (File.Exists(PathOf(asset.name)))
                downloaded = File.ReadAllText(PathOf(asset.name));
        }
        catch (Exception e)
        {
            Debug.LogWarning($"[Floors] {asset.name}: couldn't read the download: {e.Message}");
        }
        string json = FloorUpdates.Choose(builtIn, downloaded, out string why);
        if (downloaded != null)
            Debug.Log($"[Floors] {asset.name}: {why}");
        s_InUse[asset.name] = FloorUpdates.Version(json);
        return json;
    }

    IEnumerator Start()
    {
        yield return new WaitForSecondsRealtime(StartDelay);
        if (Application.internetReachability == NetworkReachability.NotReachable)
            yield break;

        string buildingsJson = null;
        yield return Get($"{Api}/api/buildings", null, (code, text) => buildingsJson = code == 200 ? text : null);
        if (buildingsJson == null)
            yield break;
        Buildings buildings;
        try
        {
            // JsonUtility reads objects, not a bare array.
            buildings = JsonUtility.FromJson<Buildings>("{\"items\":" + buildingsJson + "}");
        }
        catch (Exception e)
        {
            Debug.LogWarning($"[Floors] The API's building list didn't parse: {e.Message}");
            yield break;
        }

        foreach (Building building in buildings.items ?? new List<Building>())
            foreach (Floor floor in building.floors ?? new List<Floor>())
                yield return CheckFloor(floor);
        Destroy(gameObject);
    }

    // Downloads one floor if neither this run's copy nor the one on disk is the API's version.
    IEnumerator CheckFloor(Floor floor)
    {
        if (string.IsNullOrEmpty(floor.id) || floor.id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            yield break;
        if (s_InUse.TryGetValue(floor.id, out string inUse) && inUse == floor.dataVersion)
            yield break;
        string onDisk = null;
        try
        {
            if (File.Exists(PathOf(floor.id)))
                onDisk = FloorUpdates.Version(File.ReadAllText(PathOf(floor.id)));
        }
        catch (Exception) { /* unreadable: download it again */ }
        if (onDisk == floor.dataVersion)
            yield break;

        string json = null;
        yield return Get($"{Api}/api/floors/{UnityWebRequest.EscapeURL(floor.id)}", onDisk,
            (code, text) => json = code == 200 ? text : null);
        if (json == null)
            yield break;
        if (!FloorPlan.Validate(json, out string error))
        {
            Debug.LogWarning($"[Floors] {floor.id}: the API's floor isn't sound ({error}); keeping ours.");
            yield break;
        }
        try
        {
            Directory.CreateDirectory(Folder);
            string temp = PathOf(floor.id) + ".tmp";
            File.WriteAllText(temp, json);
            if (File.Exists(PathOf(floor.id)))
                File.Delete(PathOf(floor.id));
            File.Move(temp, PathOf(floor.id));
            Debug.Log($"[Floors] {floor.id}: downloaded data {FloorUpdates.Version(json)}; used from the next start.");
        }
        catch (Exception e)
        {
            Debug.LogWarning($"[Floors] {floor.id}: couldn't save the download: {e.Message}");
        }
    }

    static IEnumerator Get(string url, string etag, Action<long, string> done)
    {
        using var request = UnityWebRequest.Get(url);
        request.timeout = TimeoutSeconds;
        if (!string.IsNullOrEmpty(etag))
            request.SetRequestHeader("If-None-Match", $"\"{etag}\"");
        yield return request.SendWebRequest();
        if (request.result == UnityWebRequest.Result.ConnectionError)
        {
            Debug.Log($"[Floors] No answer from {url}: {request.error}");
            done(0, null);
            yield break;
        }
        done(request.responseCode, request.downloadHandler?.text);
    }

    // /api/buildings, as JsonUtility reads it.
    [Serializable] public class Buildings { public List<Building> items; }
    [Serializable] public class Building { public string id; public List<Floor> floors; }
    [Serializable] public class Floor { public string id; public string dataVersion; }
}
