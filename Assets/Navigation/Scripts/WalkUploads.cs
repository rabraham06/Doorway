using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;

// Which walk logs go to the Doorway API, and what its answers mean. No networking or settings here (WalkUploader
// has those), so it's tested on its own.
public static class WalkUploads
{
    // Log names are when they began (PoseLog): the same format, so names and times compare as text.
    public const string NameFormat = "yyyyMMdd-HHmmss";

    public enum Outcome
    {
        Done,    // stored, or refused for good: don't send this log again
        Retry,   // no network, the API asleep, over a limit: later
        Stop,    // the key isn't the API's: nothing will be accepted from this build
    }

    // The logs to send, oldest first: begun since sharing was turned on, not being written, and not sent yet.
    public static List<string> Pending(IEnumerable<string> paths, Func<string, bool> isOpen, string since,
        ICollection<string> sent)
    {
        var pending = new List<string>();
        if (string.IsNullOrEmpty(since))
            return pending;
        foreach (string path in paths)
        {
            string name = Path.GetFileNameWithoutExtension(path);
            if (string.CompareOrdinal(name, since) >= 0 && !sent.Contains(name) && !isOpen(path))
                pending.Add(path);
        }
        pending.Sort(StringComparer.Ordinal);
        return pending;
    }

    // An HTTP status (0: no answer) as what to do next.
    public static Outcome Read(long status)
    {
        switch (status)
        {
            case 200:   // it had this log already
            case 201:
            case 400:   // not a log it can read
            case 413:
                return Outcome.Done;
            case 401:
            case 403:
                return Outcome.Stop;
            default:
                return Outcome.Retry;
        }
    }

    public static byte[] Gzip(byte[] bytes)
    {
        using (var output = new MemoryStream())
        {
            using (var gzip = new GZipStream(output, CompressionLevel.Optimal))
                gzip.Write(bytes, 0, bytes.Length);
            return output.ToArray();   // allowed on a closed MemoryStream; the gzip must be closed first to be whole
        }
    }

    // A name for this install: the phone's model, made safe for a header, and random digits. Nothing in it comes
    // from the phone's serial or its owner, and reinstalling the app makes a new one.
    public static string NewDevice(string model)
    {
        var safe = new StringBuilder();
        foreach (char c in model ?? "")
        {
            if (safe.Length == 40)
                break;
            safe.Append(c < 128 && char.IsLetterOrDigit(c) ? c : '-');
        }
        return $"{safe}-{Guid.NewGuid().ToString("N").Substring(0, 12)}";
    }
}
