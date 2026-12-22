using System.Net;

namespace Doorway.Api.Tests;

[Collection("api")]
public class WebMapTests(DatabaseFixture db)
{
    readonly HttpClient m_Client = db.Factory.CreateClient();

    [Theory]
    [InlineData("/", "text/html")]
    [InlineData("/app.js", "text/javascript")]
    [InlineData("/style.css", "text/css")]
    public async Task Web_map_is_served_at_the_root(string path, string type)
    {
        var response = await m_Client.GetAsync(path);
        response.EnsureSuccessStatusCode();
        Assert.Equal(type, response.Content.Headers.ContentType?.MediaType);
    }

    [Theory]
    [InlineData("ba1-floor1")]
    [InlineData("hec-floor1")]
    public async Task Every_floor_has_its_map_picture(string floor)
    {
        var response = await m_Client.GetAsync($"/maps/{floor}.png");
        response.EnsureSuccessStatusCode();
        Assert.Equal("image/png", response.Content.Headers.ContentType?.MediaType);
        byte[] bytes = await response.Content.ReadAsByteArrayAsync();
        Assert.Equal(new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G' }, bytes[..4]);
    }

    [Theory]
    [InlineData("/api/buildings")]
    [InlineData("/api/search?q=107")]
    [InlineData("/healthz")]
    public async Task Api_is_not_for_browser_tabs(string path)
    {
        // Typed into the address bar: not found.
        var tab = new HttpRequestMessage(HttpMethod.Get, path);
        tab.Headers.Add("Sec-Fetch-Dest", "document");
        tab.Headers.Add("Sec-Fetch-Mode", "navigate");
        Assert.Equal(HttpStatusCode.NotFound, (await m_Client.SendAsync(tab)).StatusCode);

        // The web map's fetch(), and callers without the header (the app, curl, Azure): served.
        var script = new HttpRequestMessage(HttpMethod.Get, path);
        script.Headers.Add("Sec-Fetch-Dest", "empty");
        script.Headers.Add("Sec-Fetch-Mode", "cors");
        Assert.Equal(HttpStatusCode.OK, (await m_Client.SendAsync(script)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await m_Client.GetAsync(path)).StatusCode);
    }

    [Fact]
    public async Task Map_page_still_opens_in_a_browser_tab()
    {
        var tab = new HttpRequestMessage(HttpMethod.Get, "/");
        tab.Headers.Add("Sec-Fetch-Dest", "document");
        Assert.Equal(HttpStatusCode.OK, (await m_Client.SendAsync(tab)).StatusCode);
    }

    [Theory]
    [InlineData("/maps/nope-floor9.png")]
    [InlineData("/maps/..%2Fdata%2Fba1-floor1.png")]
    public async Task Unknown_map_pictures_are_not_found(string path) =>
        Assert.Equal(HttpStatusCode.NotFound, (await m_Client.GetAsync(path)).StatusCode);
}
