using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using NUnit.Framework;

// Which walk logs WalkUploader sends, and what it makes of the API's answers (WalkUploads).
public class WalkUploadsTests
{
    static readonly string[] s_Logs =
        { "walks/20261223-120000.csv", "walks/20261222-090000.csv", "walks/20261223-100000.csv", "walks/20261223-100000-2.csv" };

    static List<string> Pending(string since, string open = null, params string[] sent) =>
        WalkUploads.Pending(s_Logs, path => path == open, since, sent);

    [Test]
    public void Only_walks_begun_since_sharing_was_turned_on_go_oldest_first()
    {
        CollectionAssert.AreEqual(
            new[] { "walks/20261223-100000-2.csv", "walks/20261223-100000.csv", "walks/20261223-120000.csv" },
            Pending("20261223-100000"));
        CollectionAssert.IsEmpty(Pending("20261224-000000"));
    }

    [Test]
    public void Nothing_goes_while_sharing_is_off() => CollectionAssert.IsEmpty(Pending(""));

    [Test]
    public void A_log_being_written_or_already_sent_stays()
    {
        CollectionAssert.AreEqual(new[] { "walks/20261223-100000-2.csv" },
            Pending("20261223-100000", "walks/20261223-120000.csv", "20261223-100000"));
    }

    [Test]
    public void Answers_mean_done_retry_or_stop()
    {
        foreach (long status in new long[] { 200, 201, 400, 413 })
            Assert.AreEqual(WalkUploads.Outcome.Done, WalkUploads.Read(status), $"{status}");
        foreach (long status in new long[] { 0, 404, 429, 500, 503 })
            Assert.AreEqual(WalkUploads.Outcome.Retry, WalkUploads.Read(status), $"{status}");
        Assert.AreEqual(WalkUploads.Outcome.Stop, WalkUploads.Read(401));
    }

    [Test]
    public void Gzip_round_trips()
    {
        byte[] log = Encoding.UTF8.GetBytes("# Doorway walk from p119w to 107, 1.0.40\ne,4.0,arrived\n");
        using var gzip = new GZipStream(new MemoryStream(WalkUploads.Gzip(log)), CompressionMode.Decompress);
        var output = new MemoryStream();
        gzip.CopyTo(output);
        CollectionAssert.AreEqual(log, output.ToArray());
    }

    [Test]
    public void A_device_name_is_safe_in_a_header_and_new_each_time()
    {
        string name = WalkUploads.NewDevice("Google Pixel 8 (é)");
        StringAssert.IsMatch("^Google-Pixel-8-----[0-9a-f]{12}$", name);
        Assert.AreNotEqual(name, WalkUploads.NewDevice("Google Pixel 8 (é)"));
        Assert.LessOrEqual(WalkUploads.NewDevice(new string('x', 200)).Length, 64);
    }
}
