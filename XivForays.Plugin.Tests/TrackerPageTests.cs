using XivMate.DataGathering.Forays.Dalamud.Core;
using Xunit;
using Settings = XivMate.DataGathering.Forays.Dalamud.Configuration.Configuration;

namespace XivForays.Plugin.Tests;

/// <summary>The file on our site that names the tracker's page.</summary>
public class TrackerPageTests
{
    private const string Good = """{"v":1,"page":"https://beta.xivforays.com/live/made-up/"}""";

    [Theory]
    [InlineData(Good, "https://beta.xivforays.com/live/made-up/")]
    [InlineData("""{"v":1,"page":"https://xivforays.com/x/"}""", "https://xivforays.com/x/")]
    [InlineData("""{"v":2,"page":"https://xivforays.com/x/"}""", null)]
    [InlineData("""{"v":1,"page":"http://beta.xivforays.com/x/"}""", null)]
    [InlineData("""{"v":1,"page":"https://beta.xivforays.com.example.org/x/"}""", null)]
    [InlineData("""{"v":1,"page":"https://example.org/beta.xivforays.com/"}""", null)]
    [InlineData("""{"v":1,"page":"https://me@beta.xivforays.com/x/"}""", null)]
    [InlineData("""{"v":1,"page":"https://beta.xivforays.com:8443/x/"}""", null)]
    [InlineData("""{"v":1,"page":"https://beta.xivforays.com/x/?a=1"}""", null)]
    [InlineData("""{"v":1,"page":5}""", null)]
    [InlineData("""[1]""", null)]
    [InlineData("<html>not found</html>", null)]
    [InlineData("", null)]
    public void OnlyAPageOnOurOwnSiteIsTaken(string body, string? page) => Assert.Equal(page, TrackerPage.Read(body));

    [Fact]
    public void TooLongIsNothing()
    {
        Assert.Null(TrackerPage.Read($$"""{"v":1,"page":"https://xivforays.com/{{new string('a', 200)}}"}"""));
        Assert.Null(TrackerPage.Read(Good + new string(' ', TrackerPage.MaxBody)));
    }

    [Fact]
    public async Task ItIsAskedOnceAndNoAnswerIsNoPage()
    {
        var times = 0;
        var page = new TrackerPage(_ => { times++; throw new HttpRequestException(); });
        Assert.False(page.None);
        await page.Ask();
        await page.Ask();
        Assert.Equal((1, "", true), (times, page.Found, page.None));
        var found = new TrackerPage(_ => Task.FromResult<string?>(Good));
        await found.Ask();
        Assert.Equal(("https://beta.xivforays.com/live/made-up/", false), (found.Found, found.None));
    }

    [Fact]
    public void ATypedPageGoesBeforeTheFile()
    {
        var settings = new Settings();
        Assert.Equal("https://xivforays.com/x/", settings.PageAddress("https://xivforays.com/x/"));
        settings.LiveTrackerSite = "https://site.example";
        Assert.Equal("https://site.example", settings.PageAddress("https://xivforays.com/x/"));
    }
}
