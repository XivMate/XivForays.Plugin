#if XIVFORAYS_ROUTE
using System.Globalization;
using System.Numerics;
using System.Text;
using XivMate.DataGathering.Forays.Dalamud.Core;
using Xunit;
using PluginConfiguration = XivMate.DataGathering.Forays.Dalamud.Configuration.Configuration;

namespace XivForays.Plugin.Tests;

public class DropRollsTests
{
    private const long Now = 1_798_150_000_000;
    private const uint Wivre = 12913;
    private static readonly Guid Kill = Guid.Parse("1d453370-f725-413a-b45f-4d4f54c6801f");

    private static DropRollsFile File(int rolls, long through = Now, params string[] settled) =>
        DropRollsFile.Read(Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $$"""
            {"schema":1,"zone":"zadnor","territoryId":975,"through":{{through}},
             "enemies":[{"bnpcId":{{Wivre}},"name":"Zadnor Wivre","rolls":{{rolls}},"target":300}],
             "settled":[{{string.Join(",", settled.Select(s => "\"" + s + "\""))}}]}
            """)), 975)!;

    private static DropRolls With(DropRollsFile? file, long now = Now, bool on = true)
    {
        var drops = new DropRolls();
        drops.Use(file);
        drops.Refresh(now, on);
        return drops;
    }

    [Fact]
    public void ItSaysHowManyAndIsGoneWhenItIsEnough()
    {
        Assert.Equal("212 of 300 rolls", With(File(212)).Text(Wivre));
        Assert.Equal("", With(File(300)).Text(Wivre));
        Assert.Equal("", With(File(212)).Text(1));
        Assert.Equal("", With(File(212), on: false).Text(Wivre));
    }

    [Fact]
    public void AnOwnKillCountsOnceAndNotAgainWhenTheFileHasIt()
    {
        var drops = With(File(298));
        drops.Own(Kill, Wivre, Now + 1000);
        drops.Own(Kill, Wivre, Now + 1000); // The notice and the scan both tell of it.
        drops.Refresh(Now + 1500, true);
        Assert.Equal("299 of 300 rolls", drops.Text(Wivre));

        drops.Use(File(298, Now + 60_000)); // A newer file without it: the record is still on its way.
        drops.Refresh(Now + 61_000, true);
        Assert.Equal("299 of 300 rolls", drops.Text(Wivre));

        drops.Use(File(299, Now + 120_000, "1d453370f725413a"));
        drops.Refresh(Now + 121_000, true);
        Assert.Equal("299 of 300 rolls", drops.Text(Wivre));

        drops.Own(Guid.NewGuid(), Wivre, Now + 130_000);
        drops.Refresh(Now + 131_000, true);
        Assert.Equal("", drops.Text(Wivre));
    }

    [Fact]
    public void AKillTheFileLeftOutOrNeverGotStopsCounting()
    {
        var drops = With(File(10));
        drops.Own(Kill, Wivre, Now);
        drops.Use(File(10, Now + 60_000, "1d453370f725413a")); // Settled, but a stranger touched it.
        drops.Refresh(Now + 60_000, true);
        Assert.Equal("10 of 300 rolls", drops.Text(Wivre));

        drops.Own(Guid.NewGuid(), Wivre, Now + 70_000);
        drops.Use(File(10, Now + 70_000 + DropRolls.LateMs + 1));
        drops.Refresh(Now + 70_000 + DropRolls.LateMs + 2, true);
        Assert.Equal("10 of 300 rolls", drops.Text(Wivre));
    }

    [Fact]
    public void NoFileOrAnOldOneShowsNothingAndTheSettingsSaySo()
    {
        Assert.Equal("", With(null).Text(Wivre));
        Assert.Equal("No count for this zone.", With(null).Age(Now, 975));
        Assert.Equal("In a zone, this says how old the count is.", With(null).Age(Now, 0));
        var drops = With(File(10));
        Assert.EndsWith("(just now). Your kills since then are added.", drops.Age(Now + 1000, 975));
        Assert.Contains("(3 min ago)", drops.Age(Now + 180_000, 975));
        Assert.Equal("No count for this zone.", drops.Age(Now, 920)); // The file of the zone he just left.
        drops.Refresh(Now + DropRolls.MaxAgeMs + 1, true);
        Assert.Equal("", drops.Text(Wivre));
        Assert.StartsWith("The count is too old, so none is shown: ", drops.Age(Now + DropRolls.MaxAgeMs + 1, 975));
        Assert.Equal("", With(File(10, Now + DropRolls.LateMs + 1)).Text(Wivre)); // From the future: not to be trusted.
    }

    [Theory]
    [InlineData("")]
    [InlineData("{\"schema\":2}")]
    [InlineData("{\"schema\":1,\"territoryId\":920,\"through\":1,\"enemies\":[],\"settled\":[]}")]
    [InlineData("{\"schema\":1,\"territoryId\":975,\"through\":1,\"enemies\":[{\"bnpcId\":1,\"rolls\":-1,\"target\":3}],\"settled\":[]}")]
    [InlineData("{\"schema\":1,\"territoryId\":975,\"through\":1,\"enemies\":[{\"bnpcId\":1,\"rolls\":1")]
    public void ABrokenFileIsNoFile(string text) => Assert.Null(DropRollsFile.Read(Encoding.UTF8.GetBytes(text), 975));

    [Fact]
    public void AKnownPlaceSaysOnlyTheRollsAnotherSaysBoth()
    {
        var drops = With(File(10));
        Assert.Equal("10 of 300 rolls", drops.Line(PlaceWords.Known, CoverageStatus.Confirmed, Wivre));
        Assert.Equal(PlaceWords.Confirm + "\n10 of 300 rolls", drops.Line(PlaceWords.Confirm, CoverageStatus.ToConfirm, Wivre));
        Assert.Equal(PlaceWords.Known, drops.Line(PlaceWords.Known, CoverageStatus.Confirmed, 1));

        Assert.Equal("Zadnor Wivre\nRank III\n10 of 300 rolls", drops.Box("Zadnor Wivre\nRank III\n" + PlaceWords.Known, Wivre));
        Assert.Equal("Zadnor Wivre\nOnly at night.\n10 of 300 rolls",
            drops.Box("Zadnor Wivre\n" + PlaceWords.Known + " Only at night.", Wivre));
        Assert.Equal("10 of 300 rolls", drops.Box(PlaceWords.Known, Wivre));
        Assert.Equal("Zadnor Wivre\n" + PlaceWords.Known, drops.Box("Zadnor Wivre\n" + PlaceWords.Known, 1));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheSessionTellsOfOwnAndPartyKillsInEitherOrder(bool noticeFirst)
    {
        var kills = new List<(Guid, uint)>();
        var session = new CollectorSession { Territory = 975, OwnKill = (track, enemy) => kills.Add((track, enemy)) };
        void One(Guid track, byte by)
        {
            session.BeginScan(1000, Vector3.Zero);
            session.Seen(track, Wivre, 5, Vector3.One, Vector3.One, Vector3.One, true, 0);
            session.EndScan();
            if (noticeFirst)
                session.DefeatLinked(track, by);
            session.BeginScan(1500, Vector3.Zero);
            session.Died(track, Wivre, 5, Vector3.One, Vector3.One, 0);
            session.EndScan();
            if (!noticeFirst)
                session.DefeatLinked(track, by);
        }

        One(Kill, 1);
        Assert.Equal([(Kill, Wivre)], kills.Distinct());
        One(Guid.NewGuid(), 2);
        Assert.Equal(2, kills.Distinct().Count());
        One(Guid.NewGuid(), 3); // A stranger's.
        One(Guid.NewGuid(), 0);
        Assert.Equal(2, kills.Distinct().Count());
    }

    [Fact]
    public void WithoutACatalogueTheLabelTheListAndTheMapSayItToo()
    {
        var config = new PluginConfiguration { OverlayWindowEnabled = true };
        Assert.True(config.OverlayDropRolls); // On from the start, in this build only.
        var session = new CollectorSession { Territory = 975 };
        session.BeginScan(1000, Vector3.Zero);
        session.Seen(Kill, Wivre, 5, Vector3.One, Vector3.One, Vector3.One, false, 0, "Zadnor Wivre", 3);
        session.EndScan();
        var markers = new LiveFieldMarkers { Drops = With(File(10)) };
        var map = new MapPoint[8];
        Assert.Equal(1, markers.Prepare(session, 975, 1000, Vector3.Zero, config.OverlayFeatures, true, map));
        Assert.Equal("Zadnor Wivre  Rank III\n" + PlaceWords.Confirm + "\n10 of 300 rolls", Assert.Single(markers.World).Text);
        Assert.EndsWith(PlaceWords.Confirm + "\n10 of 300 rolls", Assert.Single(markers.Nearby).Text);
        Assert.EndsWith("\n10 of 300 rolls", map[0].LiveText);
    }
}
#endif
