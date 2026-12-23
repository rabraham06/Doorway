using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using Doorway.Api.Walks;
using Microsoft.AspNetCore.Hosting;
using static Doorway.Api.Endpoints.WalkEndpoints;

namespace Doorway.Api.Tests;

// Expected numbers come from Tools/databricks/doorway_logs.py's summary() of the same log.
public class WalkLogTests
{
    public static string FieldWalk => File.ReadAllText(Path.Combine(DatabaseFixture.RepoRoot,
        "Assets", "Tests", "EditMode", "Walks", "ba1-field-2026-10-10.csv"));

    public const string ShortWalk =
        "# Doorway walk from p119w to 107, 1.0.40\n" +
        "b,0.0,10,0,0,0,0,5,5\n" +
        "f,0.0,2,1,0,0,0,0,0,0,1,0,0,0,0,0,0,0.5,0.9,0,0.2,0\n" +
        "f,0.5,2,1,0,0,0,0,0,0,1,0,0,0,3,4,0,0.5,0.9,5,0.2,0\n" +
        "f,3.5,2,1,0,0,0,0,0,0,1,0,0,0,6,8,0,0.5,0.9,10,0.2,0\n" +
        "e,4.0,arrived\n";

    [Fact]
    public void Reads_an_indoor_session_as_the_python_does()
    {
        WalkLog log = WalkLog.Parse(FieldWalk);
        Assert.Equal(WalkLog.Indoors, log.Kind);
        Assert.Equal("1.0.35", log.Version);
        Assert.Equal("Business Administration I Floor 1", log.Place);
        WalkLog.Summary s = log.Summarize();
        Assert.Equal(373.614, s.DurationS, 3);
        Assert.True(s.Arrived);
        Assert.Equal(0, s.Realigns);
        Assert.Equal(7, s.Reroutes);
        Assert.Equal(12, s.Checkpoints);
        Assert.Equal(2.131302802660746, s.CheckpointErrorMedianM, 9);
        Assert.Equal(6.736861361197809, s.CheckpointErrorMaxM, 9);
    }

    [Fact]
    public void Reads_a_walk_and_leaves_out_pauses()
    {
        WalkLog log = WalkLog.Parse(ShortWalk);
        Assert.Equal(WalkLog.Walk, log.Kind);
        Assert.Equal(("p119w", "107", "1.0.40"), (log.Origin, log.Destination, log.Version));
        WalkLog.Summary s = log.Summarize();
        Assert.Equal(5.0, s.WalkedM, 6);   // the 3-second gap is a pause: its 5 metres don't count
        Assert.True(s.Arrived);
        Assert.Equal(0, s.Checkpoints);
        Assert.True(double.IsNaN(s.CheckpointErrorMedianM));
    }

    [Theory]
    [InlineData("")]
    [InlineData("t,x,z\n1,2,3")]
    [InlineData("# Doorway teleport, 1.0")]
    public void Refuses_what_is_not_a_doorway_log(string text) =>
        Assert.Throws<FormatException>(() => WalkLog.Parse(text));
}

[Collection("api")]
public class WalkEndpointTests(DatabaseFixture db)
{
    readonly HttpClient m_Client = db.Factory.CreateClient();

    static HttpRequestMessage Upload(string text, string log, string? key = DatabaseFixture.AppKey, bool gzip = false)
    {
        HttpContent content;
        if (gzip)
        {
            var buffer = new MemoryStream();
            using (var stream = new GZipStream(buffer, CompressionLevel.Fastest, leaveOpen: true))
                stream.Write(Encoding.UTF8.GetBytes(text));
            content = new ByteArrayContent(buffer.ToArray());
            content.Headers.ContentEncoding.Add("gzip");
        }
        else
            content = new StringContent(text, Encoding.UTF8, "text/csv");
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/walks") { Content = content };
        if (key != null)
            request.Headers.Add("X-Doorway-Key", key);
        request.Headers.Add("X-Doorway-Device", "Pixel8-ab12cd");
        request.Headers.Add("X-Doorway-Log", log);
        return request;
    }

    [Fact]
    public async Task Uploads_need_the_app_key()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await m_Client.SendAsync(Upload(WalkLogTests.ShortWalk, "k1", key: null))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await m_Client.SendAsync(Upload(WalkLogTests.ShortWalk, "k2", key: "wrong"))).StatusCode);
    }

    [Fact]
    public async Task A_field_walk_uploads_once_and_shows_in_the_stats()
    {
        var first = await m_Client.SendAsync(Upload(WalkLogTests.FieldWalk, "20261010-141500", gzip: true));
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var receipt = await first.Content.ReadFromJsonAsync<WalkReceipt>();
        Assert.Equal(("indoors", "1.0.35", 12), (receipt!.Kind, receipt.AppVersion, receipt.Checkpoints));
        Assert.Equal(2.1313, receipt.CheckpointErrorMedianM!.Value, 4);
        Assert.False(receipt.Duplicate);

        var retry = await m_Client.SendAsync(Upload(WalkLogTests.FieldWalk, "20261010-141500"));
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        var again = await retry.Content.ReadFromJsonAsync<WalkReceipt>();
        Assert.Equal(receipt.Id, again!.Id);
        Assert.True(again.Duplicate);

        var stats = await m_Client.GetFromJsonAsync<Stats>("/api/stats");
        var version = Assert.Single(stats!.ByVersion, v => v.AppVersion == "1.0.35");
        Assert.Equal(1, version.Logs);
        Assert.Equal(12, version.Checkpoints);
        Assert.Equal(2.1313, version.CheckpointErrorMedianM!.Value, 4);
    }

    [Fact]
    public async Task A_guided_walk_counts_as_a_walk()
    {
        var response = await m_Client.SendAsync(Upload(WalkLogTests.ShortWalk, "20261201-090000"));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var stats = await m_Client.GetFromJsonAsync<Stats>("/api/stats");
        var version = Assert.Single(stats!.ByVersion, v => v.AppVersion == "1.0.40");
        Assert.Equal(1, version.Walks);
        Assert.Equal(1.0, version.ArrivedShare);
    }

    [Fact]
    public async Task Over_the_daily_cap_new_logs_wait_but_a_retry_is_still_answered()
    {
        Assert.Equal(HttpStatusCode.Created, (await m_Client.SendAsync(Upload(WalkLogTests.ShortWalk, "cap-1"))).StatusCode);
        using var capped = db.Factory.WithWebHostBuilder(web => web.UseSetting("Doorway:MaxWalksPerDay", "1"));
        HttpClient client = capped.CreateClient();
        Assert.Equal(HttpStatusCode.TooManyRequests, (await client.SendAsync(Upload(WalkLogTests.ShortWalk, "cap-2"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(Upload(WalkLogTests.ShortWalk, "cap-1"))).StatusCode);
    }

    [Theory]
    [InlineData("not a log at all")]
    [InlineData("")]
    public async Task Refuses_what_is_not_a_log(string text) =>
        Assert.Equal(HttpStatusCode.BadRequest, (await m_Client.SendAsync(Upload(text, $"bad-{Guid.NewGuid():N}"[..20]))).StatusCode);

    [Fact]
    public async Task Refuses_a_body_that_claims_gzip_but_is_not()
    {
        var request = Upload(WalkLogTests.ShortWalk, "fake-gzip");
        request.Content!.Headers.ContentEncoding.Add("gzip");
        Assert.Equal(HttpStatusCode.BadRequest, (await m_Client.SendAsync(request)).StatusCode);
    }
}
