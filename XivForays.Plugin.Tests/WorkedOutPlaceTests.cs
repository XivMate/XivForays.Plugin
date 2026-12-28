using System.Numerics;
using System.Text;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

/// <summary>Places worked out from where an enemy idles (the file's "workedOut" list) and places known from an event's start.</summary>
public class WorkedOutPlaceTests
{
    private const uint Horn = ForayZones.SouthHorn;

    private static string Row(string key, string rank = "Seen nearby", string? exactBy = null, int layout = 1) =>
        "{\"key\":\"" + key + "\",\"bnpcId\":8000,\"layoutId\":" + layout + ",\"x\":100,\"y\":10,\"z\":200,\"spawn\":\"exact\",\"rank\":\"" +
        rank + "\",\"exactBy\":" + (exactBy == null ? "null" : "\"" + exactBy + "\"") + "}";

    private static string Worked(string key, int bnpc = 8000) =>
        "{\"key\":\"" + key + "\",\"bnpcId\":" + bnpc + ",\"x\":101.5,\"z\":199}";

    private static CoverageSnapshot Parse(string rows, string? workedOut = null)
    {
        var json = "{\"schemaVersion\":\"1.0.0\",\"territoryId\":" + Horn + ",\"rows\":[" + rows + "]" +
                   (workedOut == null ? "" : ",\"workedOut\":" + workedOut) + "}";
        var snapshot = CoverageParser.Parse(Encoding.UTF8.GetBytes(json), Horn, out var error);
        Assert.Equal("", error);
        return snapshot!;
    }

    private static Observation Appeared() => new()
    {
        Kind = ObservationKind.EnemyAppeared,
        TerritoryId = Horn,
        EnemyTrackId = Guid.NewGuid(),
        GameId = 8000,
        LayoutId = 1,
        HomePosition = [101f, 10f, 200f],
        SeenSpawning = true
    };

    [Theory]
    [InlineData(null)]
    [InlineData("[]")]
    [InlineData("\"not a list\"")]
    [InlineData("[7,{\"key\":\"a\"},{\"key\":\"other\",\"bnpcId\":8000,\"x\":1,\"z\":1},{\"key\":\"a\",\"bnpcId\":9,\"x\":1,\"z\":1}]")]
    public void WithoutAWholeEntryForItNothingChanges(string? workedOut)
    {
        var point = Parse(Row("a"), workedOut).ByKey["a"];
        Assert.Equal((CoverageStatus.ToConfirm, false, 100f, 200f), (point.Status, point.WorkedOut, point.X, point.Z));
    }

    [Fact]
    public void AWorkedOutPlaceIsKnownAtItsWorkedOutPosition()
    {
        var snapshot = Parse(Row("a"), "[" + Worked("a") + "]");
        var point = snapshot.ByKey["a"];
        Assert.Equal((CoverageStatus.Confirmed, true, 101.5f, 10f, 199f), (point.Status, point.WorkedOut, point.X, point.Y, point.Z));
        Assert.False(point.Needed);
        var session = new CollectorSession();
        session.SetSnapshot(snapshot);
        Assert.True(session.IsWorkedOut(point));
        var lines = new HudBoard { Rules = { Settings = HudRulesTests.Everything } };
        lines.PrepareClocks(session, 0, 0);
        var words = string.Join(" ", lines.Lines(point, lines.AtPlace(point, point.Status, false)));
        Assert.Contains(PlaceWords.WorkedOut, words);
        Assert.DoesNotContain("Spawn not known", words);
        Assert.DoesNotContain("seen", words, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("confirm", words, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ADoubtfulOldPlaceSaysSoAndAGivenUpOneIsNoPoint()
    {
        var doubtful = Row("a").TrimEnd('}') + ",\"mayBeWrong\":true}";
        var json = "{\"schemaVersion\":\"1.0.0\",\"territoryId\":" + Horn + ",\"rows\":[" + doubtful + "," + Row("b", layout: 2) +
                   "],\"hidden\":[{\"key\":\"c\",\"bnpcId\":8000,\"x\":1,\"z\":1}]}";
        var snapshot = CoverageParser.Parse(Encoding.UTF8.GetBytes(json), Horn, out _)!;
        Assert.Equal(["a", "b"], snapshot.Points.Select(p => p.Key));
        Assert.Equal((true, false), (snapshot.ByKey["a"].MayBeWrong, snapshot.ByKey["b"].MayBeWrong));
        Assert.Equal("may be wrong", PlaceWords.Extra(snapshot.ByKey["a"]).Split(", ")[0]);
        var session = new CollectorSession();
        session.SetSnapshot(snapshot);
        var board = new HudBoard { Rules = { Settings = HudRulesTests.Everything } };
        board.PrepareClocks(session, 0, 0);
        string Words(string key) => string.Join(" ",
            board.Lines(snapshot.ByKey[key], board.AtPlace(snapshot.ByKey[key], snapshot.ByKey[key].Status, false)));
        Assert.Contains(PlaceWords.MayBeWrong, Words("a"));
        Assert.DoesNotContain(PlaceWords.MayBeWrong, Words("b"));

        // A worked-out position replaces the old mark, and the doubt goes with the mark.
        var worked = Parse(doubtful, "[" + Worked("a") + "]").ByKey["a"];
        Assert.False(worked.MayBeWrong);
    }

    [Fact]
    public void ARealSpawnWatchedThereGoesFirst()
    {
        var session = new CollectorSession();
        session.SetSnapshot(Parse(Row("a"), "[" + Worked("a") + "]"));
        session.BeginScan(0, Vector3.Zero);
        var confirmation = session.Evidence(Appeared());
        Assert.Equal("a", confirmation?.Key);
        var point = session.Snapshot!.ByKey["a"];
        Assert.False(session.IsWorkedOut(point));
        // The same file again: it has only worked the place out, so the own sighting stays.
        session.SetSnapshot(Parse(Row("a"), "[" + Worked("a") + "]"));
        Assert.Single(session.Confirmations);
        // The file that saw it too: its own position, not the worked-out one.
        session.SetSnapshot(Parse(Row("a", "Confirmed", "plugin-spawn"), "[" + Worked("a") + "]"));
        Assert.Empty(session.Confirmations);
        var seen = session.Snapshot!.ByKey["a"];
        Assert.Equal((CoverageStatus.Confirmed, false, 100f, 200f), (seen.Status, seen.WorkedOut, seen.X, seen.Z));
    }

    [Theory]
    [InlineData("event-start")]
    [InlineData("a-way-a-newer-file-adds")]
    [InlineData(null)]
    public void AConfirmedPlaceStaysConfirmedHoweverItGotKnown(string? exactBy)
    {
        var point = Parse(Row("a", "Confirmed", exactBy)).ByKey["a"];
        Assert.Equal((CoverageStatus.Confirmed, false), (point.Status, point.WorkedOut));
    }
}
