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
        Assert.Equal("212/300", With(File(212)).Text(Wivre));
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
        Assert.Equal("299/300", drops.Text(Wivre));

        drops.Use(File(298, Now + 60_000)); // A newer file without it: the record is still on its way.
        drops.Refresh(Now + 61_000, true);
        Assert.Equal("299/300", drops.Text(Wivre));

        drops.Use(File(299, Now + 120_000, "1d453370f725413a"));
        drops.Refresh(Now + 121_000, true);
        Assert.Equal("299/300", drops.Text(Wivre));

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
        Assert.Equal("10/300", drops.Text(Wivre));

        drops.Own(Guid.NewGuid(), Wivre, Now + 70_000);
        drops.Use(File(10, Now + 70_000 + DropRolls.LateMs + 1));
        drops.Refresh(Now + 70_000 + DropRolls.LateMs + 2, true);
        Assert.Equal("10/300", drops.Text(Wivre));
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
    public void OnlyAFreshCountIsFull()
    {
        Assert.True(With(File(300)).Full(Wivre));
        Assert.False(With(File(299)).Full(Wivre));
        Assert.False(With(File(300)).Full(1)); // not in the count
        Assert.False(With(null).Full(Wivre));
        Assert.False(With(File(300), on: false).Full(Wivre));
        var drops = With(File(300));
        drops.Refresh(Now + DropRolls.MaxAgeMs + 1, true);
        Assert.False(drops.Full(Wivre)); // it got old while he stands there
        drops.Use(null);
        drops.Refresh(Now, true);
        Assert.False(drops.Full(Wivre));
    }

    [Theory]
    [InlineData(732u)] // Anemos
    [InlineData(763u)] // Pagos
    [InlineData(795u)] // Pyros
    [InlineData(827u)] // Hydatos
    [InlineData(ForayZones.SouthHorn)]
    [InlineData(ForayZones.NorthHorn)]
    public void OutsideBozjaAFileGivesNoNumberNoTickAndNoLiveAdding(uint zone)
    {
        var file = File(212) with { Territory = zone };
        var drops = With(file);
        drops.Own(Kill, Wivre, Now + 1000);
        drops.Refresh(Now + 1500, true);
        Assert.Equal("", drops.Text(Wivre));
        Assert.False(With(File(300) with { Territory = zone }).Full(Wivre));
        Assert.Equal("No count for this zone.", drops.Age(Now, zone));
        var markers = new LiveFieldMarkers { Drops = drops };
        Assert.Equal(PlaceWords.Confirm, markers.WindowText(PlaceWords.Confirm, Sign.PlaceUnknown, Wivre, zone));
    }

    [Fact]
    public void TheWindowSaysBothAtAPlaceNotKnownAndOnlyWhatIsLeftAtAKnownOne()
    {
        var markers = new LiveFieldMarkers { Drops = With(File(10)) };
        Assert.Equal(PlaceWords.Confirm + "\n10/300", markers.WindowText(PlaceWords.Confirm, Sign.PlaceUnknown, Wivre, 975));
        Assert.Equal("10/300", markers.WindowText(PlaceWords.Known, Sign.DropsMissing, Wivre, 975));
        Assert.Equal("Place known, drops missing", markers.WindowText(PlaceWords.Known, Sign.DropsMissing, 1, 975));
        Assert.Equal("Done", markers.WindowText(PlaceWords.Known, Sign.Done, 1, 975));
        Assert.Equal("No drops for you", markers.WindowText(PlaceWords.Known, Sign.None, Wivre, 975));
        Assert.Equal("", markers.NumberOf(Sign.PlaceUnknown, Wivre)); // never beside an X
        Assert.Equal("10/300", markers.NumberOf(Sign.DropsMissing, Wivre));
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

    [Theory]
    [InlineData(827u, 60u, 0u, 60, true)]
    [InlineData(827u, 60u, 0u, 59, false)]
    [InlineData(827u, 60u, 40u, 40, true)] // synced down: from the synced level on
    [InlineData(827u, 60u, 40u, 39, false)]
    [InlineData(827u, 50u, 50u, 57, true)]
    [InlineData(827u, 50u, 50u, 58, false)] // the count leaves it out too, so the number would jump back
    [InlineData(827u, 60u, 0u, 0, false)] // no level: the count leaves it out too
    [InlineData(827u, 0u, 0u, 60, false)]
    [InlineData(975u, 0u, 0u, 3, true)]
    [InlineData(ForayZones.SouthHorn, 0u, 0u, 1, true)] // the rule there isn't known
    [InlineData(ForayZones.NorthHorn, 0u, 0u, 0, true)]
    public void InEurekaTheLiveCountLeavesOutKillsThatCantDrop(uint zone, uint own, uint synced, int level, bool counts)
    {
        var kills = 0;
        var session = new CollectorSession { Territory = zone, OwnLevel = own, SyncedLevel = synced, OwnKill = (_, _) => kills++ };
        foreach (var noticeFirst in new[] { true, false })
        {
            var track = Guid.NewGuid();
            kills = 0;
            session.BeginScan(1000, Vector3.Zero);
            session.Seen(track, Wivre, 5, Vector3.One, Vector3.One, Vector3.One, true, 0, "", (byte)level);
            session.EndScan();
            if (noticeFirst)
                session.DefeatLinked(track, 1);
            session.BeginScan(1500, Vector3.Zero);
            session.Died(track, Wivre, 5, Vector3.One, Vector3.One, 0);
            session.EndScan();
            if (!noticeFirst)
                session.DefeatLinked(track, 1);
            Assert.Equal(counts, kills > 0);
        }
    }

    [Fact]
    public void WithoutACatalogueTheGameAndTheMapHaveTheSignAndTheListTheCount()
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
        Assert.Equal((Sign.PlaceUnknown, ""), (Assert.Single(markers.World).Sign, markers.World[0].Text));
        Assert.EndsWith(PlaceWords.Confirm + "\n10/300", Assert.Single(markers.Nearby).Text);
        Assert.Equal((Sign.PlaceUnknown, "Zadnor Wivre\nRank III"), (map[0].LiveSign, map[0].LiveText));
    }
}
#endif
