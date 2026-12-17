using System.Globalization;

namespace Doorway.Api.Walks;

// A walk log as PoseLog.cs writes it, read the way Tools/databricks/doorway_logs.py reads it, and the handful of
// numbers the API keeps per log. Keep the two in step: WalkLogTests checks this against numbers from the Python.
//
// The first line names the kind:
//   # Doorway walk from <door node> to <place>, <app version>     Navigator's walk: the guided position each frame
//   # Doorway indoors, <building> <floor>, <app version>           the Localizer's session: its inputs and outputs
public sealed class WalkLog
{
    public const string Walk = "walk";
    public const string Indoors = "indoors";

    // LocalizerState, in its enum's order (Localizer.Engine.cs).
    static readonly string[] States = { "Outdoors", "Converging", "Localized", "Lost" };

    // Columns after the row letter, for the rows this reader uses ('$' marks text). Other rows are kept uncounted.
    static readonly Dictionary<string, Dictionary<string, string[]>> Columns = new()
    {
        [Walk] = new()
        {
            ["f"] = Split("t state tracking cx cy cz qx qy qz qw rawx rawz rawh x z h spread confidence progress offroute floor"),
            ["r"] = Split("t endx endz"),
            ["e"] = Split("t what$"),
            ["b"] = Split("t yaw camx camz x z endx endz"),
            ["s"] = Split("t text$ bearing range sigma used cx cy cz dx dy dz distance dsigma"),
        },
        [Indoors] = new()
        {
            ["r"] = Split("t state x z heading spread confidence particles walls ms"),
            ["c"] = Split("t door$ x z"),
            ["e"] = Split("t what$"),
            ["n"] = Split("t door$ x z yaw camx camz alternatives"),
            ["a"] = Split("t tracking cx cy cz yaw"),
            ["s"] = Split("t text$ camx camz bearing range sigma measured digitpixels focalpixels distance"),
            // Only their times are used here (the log's duration).
            ["l"] = Split("t"), ["o"] = Split("t"), ["d"] = Split("t"), ["p"] = Split("t"), ["m"] = Split("t"),
            ["k"] = Split("t"), ["q"] = Split("t"), ["D"] = Split("t"), ["g"] = Split("t"),
        },
    };

    // The walk's guided frames come five a second or so: a longer gap is a pause, not walking.
    const double MaxStepSeconds = 2.0;
    // The position the app showed at a checkpoint: its last estimate at most this long before the tap.
    const double CheckpointWindowSeconds = 2.0;

    public string Kind { get; private init; } = "";
    public string Version { get; private init; } = "";
    public string Origin { get; private init; } = "";
    public string Destination { get; private init; } = "";
    public string Place { get; private init; } = "";
    readonly Dictionary<string, List<Row>> m_Rows = new();

    sealed class Row
    {
        public readonly Dictionary<string, double> Numbers = new();
        public readonly Dictionary<string, string> Texts = new();
        public double this[string column] => Numbers.TryGetValue(column, out double v) ? v : double.NaN;
    }

    static string[] Split(string columns) => columns.Split(' ');

    List<Row> Rows(string letter) => m_Rows.TryGetValue(letter, out var rows) ? rows : new List<Row>();

    /// <summary>Reads a log's text; FormatException if it isn't a Doorway log.</summary>
    public static WalkLog Parse(string text)
    {
        using var reader = new StringReader(text ?? "");
        string first = reader.ReadLine() ?? throw new FormatException("The log is empty.");
        WalkLog log = Header(first);
        var specs = Columns[log.Kind];
        for (string? line = reader.ReadLine(); line != null; line = reader.ReadLine())
        {
            if (line.Length == 0 || line[0] == '#')
                continue;
            string[] parts = line.Split(',');
            if (!specs.TryGetValue(parts[0], out string[]? spec))
                continue;
            var row = new Row();
            for (int i = 0; i < spec.Length; i++)
            {
                string raw = i + 1 < parts.Length ? parts[i + 1] : "";
                if (spec[i].EndsWith('$'))
                    row.Texts[spec[i][..^1]] = raw.Trim();
                else
                    row.Numbers[spec[i]] = Number(raw);
            }
            if (!log.m_Rows.TryGetValue(parts[0], out var rows))
                log.m_Rows[parts[0]] = rows = new List<Row>();
            rows.Add(row);
        }
        return log;
    }

    static double Number(string text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : double.NaN;

    static WalkLog Header(string first)
    {
        string line = first.TrimStart('#').Trim();
        if (!line.StartsWith("Doorway "))
            throw new FormatException("Not a Doorway log: the first line must start with \"# Doorway\".");
        string rest = line["Doorway ".Length..];
        int comma = rest.LastIndexOf(", ", StringComparison.Ordinal);
        string body = comma < 0 ? rest : rest[..comma];
        string version = comma < 0 ? "" : rest[(comma + 2)..];
        if (body.StartsWith("walk from "))
        {
            string route = body["walk from ".Length..];
            int to = route.IndexOf(" to ", StringComparison.Ordinal);
            return new WalkLog
            {
                Kind = Walk, Version = version,
                Origin = to < 0 ? route : route[..to],
                Destination = to < 0 ? "" : route[(to + 4)..],
            };
        }
        if (body.StartsWith("indoors"))
            return new WalkLog { Kind = Indoors, Version = version, Place = body["indoors".Length..].TrimStart(',', ' ').Trim() };
        throw new FormatException($"Unknown kind of Doorway log: \"{body}\".");
    }

    public sealed record Checkpoint(double T, string Door, double ErrorM, string State);

    // An indoor session's checkpoints: per 'c' row, metres between the position the app showed (its last 'r'
    // estimate within the window before the tap) and the door the user said they were at. NaN with no estimate.
    public List<Checkpoint> Checkpoints()
    {
        var output = new List<Checkpoint>();
        if (Kind != Indoors)
            return output;
        List<Row> estimates = Rows("r");
        foreach (Row c in Rows("c"))
        {
            Row? r = estimates.LastOrDefault(e => e["t"] <= c["t"] && c["t"] - e["t"] <= CheckpointWindowSeconds);
            double error = r == null ? double.NaN : Hypot(r["x"] - c["x"], r["z"] - c["z"]);
            string state = "";
            if (r != null && double.IsFinite(r["state"]) && r["state"] >= 0 && r["state"] < States.Length)
                state = States[(int)r["state"]];
            output.Add(new Checkpoint(c["t"], c.Texts["door"], error, state));
        }
        return output;
    }

    public sealed record Summary(
        double DurationS, bool Arrived, int Realigns, int Reroutes,
        double WalkedM, int Checkpoints, double CheckpointErrorMedianM, double CheckpointErrorMaxM);

    public Summary Summarize()
    {
        var times = m_Rows.Values.SelectMany(rows => rows).Select(r => r["t"]).Where(double.IsFinite).ToList();
        double duration = times.Count > 0 ? times.Max() - times.Min() : 0.0;
        bool arrived = Events("arrived") > 0;
        int realigns = Events("realign");
        int reroutes = Kind == Walk ? Rows("r").Count : Events("rerouted");

        double walked = double.NaN;
        if (Kind == Walk)
        {
            walked = 0.0;
            List<Row> frames = Rows("f");
            for (int i = 1; i < frames.Count; i++)
            {
                Row a = frames[i - 1], b = frames[i];
                double step = Hypot(b["x"] - a["x"], b["z"] - a["z"]);
                double dt = b["t"] - a["t"];
                if (double.IsFinite(step) && dt > 0 && dt <= MaxStepSeconds)
                    walked += step;
            }
        }

        var errors = Checkpoints().Select(c => c.ErrorM).ToList();
        var finite = errors.Where(double.IsFinite).ToList();
        return new Summary(duration, arrived, realigns, reroutes, walked, errors.Count,
            Percentile(errors, 50), finite.Count > 0 ? finite.Max() : double.NaN);
    }

    int Events(string prefix) => Rows("e").Count(e => e.Texts["what"].StartsWith(prefix, StringComparison.Ordinal));

    static double Hypot(double x, double y) => Math.Sqrt(x * x + y * y);

    // numpy's default (linear) percentile, q in 0..100; NaN for no values.
    static double Percentile(IEnumerable<double> values, double q)
    {
        var v = values.Where(double.IsFinite).OrderBy(x => x).ToList();
        if (v.Count == 0)
            return double.NaN;
        double k = (v.Count - 1) * q / 100.0;
        int lo = (int)Math.Floor(k), hi = (int)Math.Ceiling(k);
        return v[lo] + (v[hi] - v[lo]) * (k - lo);
    }
}
