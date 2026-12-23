using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Networking;

// Sends finished walk logs (PoseLog) to the Doorway API's /api/walks, so they reach the team without adb. Only when
// the user has turned on "Share walk logs" in Settings, and only walks begun after that.
//
// - Never during a walk: it waits until no log is being written. A walk the app was closed on goes at the next start.
// - No network, a sleeping API or a limit: it tries again, waiting longer each time. The API stores a log once
//   however often it's sent, so a retry is always safe. The phone's copy stays either way (PoseLog keeps the last 10).
// - The key comes from DOORWAY_APP_KEY when the scene is built (BuildNavigateScene) and is never in git. Anyone with
//   the APK can dig it out, so it only keeps strangers' bots off: the API's limits are what bound the damage.
public class WalkUploader : MonoBehaviour
{
    [Tooltip("Set by the scene builder from DOORWAY_APP_KEY. Empty: this build doesn't upload.")]
    public string appKey;

    const string SinceKey = "walks.share.since";   // when sharing was turned on, as a log's name; empty: off
    const string SentKey = "walks.sent";
    const string DeviceKey = "walks.device";
    const float CheckSeconds = 15f;
    const float MaxWaitSeconds = 600f;
    const int TimeoutSeconds = 60;   // the free App Service plan can take ~20 s to wake

    public bool Available => !string.IsNullOrEmpty(appKey) && !string.IsNullOrEmpty(FloorUpdater.Api);

    /// <summary>The user's choice in Settings: off until they turn it on.</summary>
    public static bool Sharing
    {
        get => !string.IsNullOrEmpty(PlayerPrefs.GetString(SinceKey, ""));
        set
        {
            if (value == Sharing)
                return;
            PlayerPrefs.SetString(SinceKey,
                value ? DateTime.Now.ToString(WalkUploads.NameFormat, CultureInfo.InvariantCulture) : "");
            PlayerPrefs.Save();
        }
    }

    IEnumerator Start()
    {
        float wait = CheckSeconds;
        while (Available)
        {
            yield return new WaitForSecondsRealtime(wait);
            wait = CheckSeconds;
            foreach (string path in Pending())
            {
                if (!Sharing || PoseLog.AnyOpen)
                    break;
                long status = 0;
                yield return Send(path, code => status = code);
                WalkUploads.Outcome outcome = WalkUploads.Read(status);
                if (outcome == WalkUploads.Outcome.Stop)
                {
                    Debug.LogWarning("[Walks] The API refused this build's key: no more uploads until the next start.");
                    yield break;
                }
                if (outcome == WalkUploads.Outcome.Retry)
                {
                    m_Failures++;
                    wait = Mathf.Min(CheckSeconds * Mathf.Pow(2f, m_Failures), MaxWaitSeconds);
                    break;
                }
                m_Failures = 0;
                MarkSent(path);
            }
        }
    }

    int m_Failures;

    static List<string> Pending()
    {
        if (!Sharing || PoseLog.AnyOpen || Application.internetReachability == NetworkReachability.NotReachable)
            return new List<string>();
        return WalkUploads.Pending(Logs(), PoseLog.IsOpen, PlayerPrefs.GetString(SinceKey, ""), Sent());
    }

    static string[] Logs()
    {
        try
        {
            string folder = Path.Combine(Application.persistentDataPath, PoseLog.Folder);
            return Directory.Exists(folder) ? Directory.GetFiles(folder, "*.csv") : Array.Empty<string>();
        }
        catch (Exception e)
        {
            Debug.LogWarning($"[Walks] Couldn't list the logs: {e.Message}");
            return Array.Empty<string>();
        }
    }

    static HashSet<string> Sent() =>
        new HashSet<string>(PlayerPrefs.GetString(SentKey, "").Split('\n'));

    // Remembers the log as sent, and forgets those no longer on the phone.
    static void MarkSent(string path)
    {
        HashSet<string> sent = Sent();
        sent.Add(Path.GetFileNameWithoutExtension(path));
        var kept = new List<string>();
        foreach (string log in Logs())
            if (sent.Contains(Path.GetFileNameWithoutExtension(log)))
                kept.Add(Path.GetFileNameWithoutExtension(log));
        PlayerPrefs.SetString(SentKey, string.Join("\n", kept));
        PlayerPrefs.Save();
    }

    static string Device()
    {
        string device = PlayerPrefs.GetString(DeviceKey, "");
        if (device.Length == 0)
        {
            device = WalkUploads.NewDevice(SystemInfo.deviceModel);
            PlayerPrefs.SetString(DeviceKey, device);
            PlayerPrefs.Save();
        }
        return device;
    }

    IEnumerator Send(string path, Action<long> done)
    {
        // Off the main thread: a long walk is half a megabyte to read and squeeze.
        Task<byte[]> body = Task.Run(() => WalkUploads.Gzip(File.ReadAllBytes(path)));
        while (!body.IsCompleted)
            yield return null;
        if (body.IsFaulted)
        {
            Debug.LogWarning($"[Walks] Couldn't read {Path.GetFileName(path)}: {body.Exception?.GetBaseException().Message}");
            done(0);
            yield break;
        }

        string name = Path.GetFileNameWithoutExtension(path);
        using var request = new UnityWebRequest($"{FloorUpdater.Api}/api/walks", UnityWebRequest.kHttpVerbPOST);
        request.uploadHandler = new UploadHandlerRaw(body.Result) { contentType = "text/csv" };
        request.downloadHandler = new DownloadHandlerBuffer();
        request.timeout = TimeoutSeconds;
        request.SetRequestHeader("Content-Encoding", "gzip");
        request.SetRequestHeader("X-Doorway-Key", appKey);
        request.SetRequestHeader("X-Doorway-Device", Device());
        request.SetRequestHeader("X-Doorway-Log", name);
        yield return request.SendWebRequest();
        long status = request.result == UnityWebRequest.Result.ConnectionError ? 0 : request.responseCode;
        Debug.Log($"[Walks] {name}: {body.Result.Length / 1024} KB, " +
                  (status == 0 ? $"no answer ({request.error})" : $"HTTP {status}"));
        done(status);
    }
}
