using System.Net;
using System.Net.Http.Json;
using static Doorway.Api.Endpoints.FloorEndpoints;

namespace Doorway.Api.Tests;

[Collection("api")]
public class FloorEndpointTests(DatabaseFixture db)
{
    readonly HttpClient m_Client = db.Factory.CreateClient();

    [Fact]
    public async Task Buildings_list_every_shipped_floor()
    {
        var buildings = await m_Client.GetFromJsonAsync<List<BuildingSummary>>("/api/buildings");
        Assert.NotNull(buildings);
        var ba1 = Assert.Single(buildings, b => b.Id == "ba1");
        Assert.Equal("Business Administration I", ba1.Name);
        Assert.Equal("BA1", ba1.ShortName);
        Assert.Equal("ba1-floor1", Assert.Single(ba1.Floors).Id);
        var hec = Assert.Single(buildings, b => b.Id == "hec");
        Assert.Equal("HEC", hec.ShortName);
        Assert.All(buildings.SelectMany(b => b.Floors), f => Assert.Equal(16, f.DataVersion.Length));
    }

    [Fact]
    public async Task Floor_comes_back_as_the_app_reads_it_and_honours_its_etag()
    {
        var response = await m_Client.GetAsync("/api/floors/ba1-floor1");
        response.EnsureSuccessStatusCode();
        string json = await response.Content.ReadAsStringAsync();
        Assert.True(FloorPlan.Validate(json, out string error), error);

        var again = new HttpRequestMessage(HttpMethod.Get, "/api/floors/ba1-floor1");
        again.Headers.IfNoneMatch.Add(response.Headers.ETag!);
        Assert.Equal(HttpStatusCode.NotModified, (await m_Client.SendAsync(again)).StatusCode);

        Assert.Equal(HttpStatusCode.NotFound, (await m_Client.GetAsync("/api/floors/nope-floor9")).StatusCode);
    }

    [Theory]
    [InlineData("107", "ba1-floor1", "107")]
    [InlineData("U01", "hec-floor1", "U01")]
    [InlineData("lecture hall", "ba1-floor1", null)]
    [InlineData("lectur hal", "ba1-floor1", null)]
    public async Task Search_finds_rooms_across_buildings(string query, string floor, string? place)
    {
        var hits = await m_Client.GetFromJsonAsync<List<SearchHit>>($"/api/search?q={Uri.EscapeDataString(query)}");
        Assert.NotNull(hits);
        Assert.NotEmpty(hits);
        Assert.Equal(floor, hits[0].FloorId);
        if (place != null)
            Assert.Equal(place, hits[0].PlaceId);
        Assert.True(hits.Zip(hits.Skip(1)).All(pair => pair.First.Score >= pair.Second.Score), "hits are best first");
    }

    [Fact]
    public async Task Search_needs_a_query_and_takes_wildcards_literally()
    {
        Assert.Equal(HttpStatusCode.BadRequest, (await m_Client.GetAsync("/api/search?q=")).StatusCode);
        var hits = await m_Client.GetFromJsonAsync<List<SearchHit>>("/api/search?q=%25%25%25");
        Assert.Empty(hits!);
    }

    // Expected values from Tools/tests/routing.py, the Python port of Router.cs: the server must route exactly as
    // the phone does.
    [Theory]
    [InlineData("ba1-floor1", "119", "107", 32.0212, "p107w", new[] { "Left", "SlightRight", "Arrive" })]
    [InlineData("ba1-floor1", "148", "107", 59.2732, "p107w", new[] { "SlightRight", "SlightRight", "Right", "Arrive" })]
    [InlineData("hec-floor1", "U01", "exit-ne", 116.5093, "x-exit-ne",
        new[] { "Right", "SlightLeft", "Left", "SlightRight", "SlightRight", "SlightLeft", "Right", "Arrive" })]
    public async Task Route_matches_the_apps_router(string floor, string from, string to, double length, string door,
        string[] maneuvers)
    {
        var route = await m_Client.GetFromJsonAsync<RouteResult>($"/api/route?floor={floor}&from={from}&to={to}");
        Assert.NotNull(route);
        Assert.Equal(length, route.LengthM, 2);
        Assert.Equal(door, route.Door);
        Assert.Equal(maneuvers, route.Steps.Select(s => s.Maneuver));
        Assert.Equal(route.LengthM, route.Steps[^1].DistanceM);
    }

    [Theory]
    [InlineData("/api/route?floor=ba1-floor1&from=119", HttpStatusCode.BadRequest)]
    [InlineData("/api/route?floor=nope-floor9&from=119&to=107", HttpStatusCode.NotFound)]
    [InlineData("/api/route?floor=ba1-floor1&from=119&to=nowhere", HttpStatusCode.NotFound)]
    [InlineData("/api/route?floor=ba1-floor1&from=nowhere&to=107", HttpStatusCode.NotFound)]
    public async Task Route_says_what_is_wrong(string url, HttpStatusCode status) =>
        Assert.Equal(status, (await m_Client.GetAsync(url)).StatusCode);

    [Fact]
    public async Task Health_is_ok_once_migrated()
    {
        var response = await m_Client.GetAsync("/healthz");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Seeding_again_changes_nothing()
    {
        await using var context = db.NewDb();
        var results = await Data.Seeder.SeedAsync(context, DatabaseFixture.DataFolder);
        Assert.NotEmpty(results);
        Assert.All(results, r => Assert.False(r.Changed));
    }
}
