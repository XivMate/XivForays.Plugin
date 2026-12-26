using System.Numerics;
using System.Text;
using Newtonsoft.Json;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;
using PluginConfiguration = XivMate.DataGathering.Forays.Dalamud.Configuration.Configuration;

namespace XivForays.Plugin.Tests;

/// <summary>The collector overlay (0.0.0.16): status mapping, matching, local confirmation, timers and toggles.</summary>
public class CollectorOverlayTests
{
    private const uint Anemos = ForayZones.EurekaAnemos;

    private static CoveragePoint Point(string key, uint bnpc, uint layout, float x, float z, float y = 10f,
        CoverageStatus status = CoverageStatus.ToConfirm, bool heightKnown = true) => new()
    {
        Key = key, BnpcId = bnpc, LayoutId = layout, X = x, Y = y, Z = z, Status = status, HeightKnown = heightKnown
    };

    private static CoverageSnapshot Snapshot(params CoveragePoint[] points) => new(Anemos, "2026-11-13T15:00:00Z", points);

    private static Observation Appeared(Guid track, uint layout = 7000001, bool? seenSpawning = null, float? respawnMax = null,
        float[]? home = null) => new()
    {
        Kind = ObservationKind.EnemyAppeared,
        TerritoryId = Anemos,
        MapId = 414,
        EnemyTrackId = track,
        GameId = 8000,
        LayoutId = layout == 0 ? null : layout,
        HomePosition = home ?? [100f, 10f, 200f],
        SeenSpawning = seenSpawning,
        Respawn = respawnMax is { } max ? new EnemyRespawn { PreviousTrackId = Guid.NewGuid(), MaxPlayerDistance = max } : null
    };

    // ---- status mapping ----

    [Theory]
    [InlineData("exact", "Confirmed", "plugin-spawn", (byte)CoverageStatus.Confirmed, (byte)CoverageQualifier.None)]
    [InlineData("exact", "Seen nearby", "act-nearby", (byte)CoverageStatus.ToConfirm, (byte)CoverageQualifier.None)]
    [InlineData("approximate", "Seen nearby", null, (byte)CoverageStatus.WalkPast, (byte)CoverageQualifier.None)]
    [InlineData("unseen", "Unwatched", null, (byte)CoverageStatus.NeverSeen, (byte)CoverageQualifier.None)]
    [InlineData("unseen", "FATE", null, (byte)CoverageStatus.NeverSeen, (byte)CoverageQualifier.Fate)]
    [InlineData("unseen", "Doubtful", null, (byte)CoverageStatus.NeverSeen, (byte)CoverageQualifier.Doubtful)]
    [InlineData("unseen", "Not real", null, (byte)CoverageStatus.NeverSeen, (byte)CoverageQualifier.NotReal)]
    [InlineData("approximate", "Confirmed", null, (byte)CoverageStatus.Unknown, (byte)CoverageQualifier.None)]
    [InlineData("exact", "Unwatched", null, (byte)CoverageStatus.Unknown, (byte)CoverageQualifier.None)]
    [InlineData(null, null, null, (byte)CoverageStatus.Unknown, (byte)CoverageQualifier.None)]
    public void MapsCoverageRows(string? spawn, string? rank, string? exactBy, byte status, byte qualifier)
    {
        Assert.True(CoverageStatusMap.TryMap(spawn, rank, exactBy, out var mapped, out var q));
        Assert.Equal((CoverageStatus)status, mapped);
        Assert.Equal((CoverageQualifier)qualifier, q);
    }

    [Fact]
    public void DuplicateRowsAreHidden() =>
        Assert.False(CoverageStatusMap.TryMap("exact", "Duplicate", null, out _, out _));

    [Fact]
    public void QualifiersAreNeverAConfirmation()
    {
        foreach (var rank in new[] { "FATE", "Doubtful", "Not real" })
        {
            CoverageStatusMap.TryMap("unseen", rank, null, out var status, out _);
            Assert.NotEqual(CoverageStatus.Confirmed, status);
        }
    }

    // ---- parsing and validation ----

    private static string File(uint territory = Anemos, string schema = "1.0.0", string? rows = null) =>
        "{\"schemaVersion\":\"" + schema + "\",\"territoryId\":" + territory + ",\"dataThrough\":\"2026-11-13T15:00:00Z\"," +
        "\"enemies\":[{\"bnpcId\":8000,\"name\":\"Test Enemy\"}],\"rows\":[" + (rows ??
            "{\"key\":\"a\",\"bnpcId\":8000,\"layoutId\":7000001,\"x\":1,\"y\":2,\"z\":3,\"spawn\":\"exact\",\"rank\":\"Confirmed\",\"exactBy\":\"plugin-spawn\",\"status\":\"partial\",\"ySource\":\"act\",\"condition\":\"night\"}," +
            "{\"key\":\"b\",\"bnpcId\":8000,\"layoutId\":null,\"x\":5,\"y\":-698.1,\"z\":6,\"spawn\":\"approximate\",\"rank\":\"Seen nearby\",\"ySource\":\"home\"}," +
            "{\"key\":\"c\",\"bnpcId\":8000,\"layoutId\":7000002,\"x\":9,\"y\":2,\"z\":9,\"spawn\":\"exact\",\"rank\":\"Duplicate\"}") + "]}";

    [Fact]
    public void ParsesAValidFile()
    {
        var snapshot = CoverageParser.Parse(Encoding.UTF8.GetBytes(File()), Anemos, out var error);
        Assert.NotNull(snapshot);
        Assert.Equal("", error);
        Assert.Equal(2, snapshot!.Points.Count); // Duplicate dropped
        var a = snapshot.ByKey["a"];
        Assert.Equal(CoverageStatus.Confirmed, a.Status);
        Assert.True(a.PhotoNeeded);
        Assert.True(a.HeightKnown);
        Assert.Equal("Test Enemy", a.Name);
        Assert.Equal("night", a.Condition);
        var b = snapshot.ByKey["b"];
        Assert.Equal(0u, b.LayoutId);
        Assert.False(b.HeightKnown); // home height: list only
        Assert.Single(snapshot.WithLayout(7000001));
        Assert.Empty(snapshot.WithLayout(0));
    }

    [Theory]
    [InlineData("wrong zone")]
    [InlineData("schema")]
    [InlineData("not JSON")]
    [InlineData("repeated key")]
    [InlineData("bad coordinates")]
    [InlineData("empty")]
    public void RejectsInvalidFiles(string reason)
    {
        var json = reason switch
        {
            "wrong zone" => File(territory: ForayZones.EurekaPagos),
            "schema" => File(schema: "2.0.0"),
            "not JSON" => "{\"schemaVersion\":\"1.0.0\",\"rows\":[",
            "repeated key" => File(rows: "{\"key\":\"a\",\"x\":1,\"y\":1,\"z\":1},{\"key\":\"a\",\"x\":1,\"y\":1,\"z\":1}"),
            "bad coordinates" => File(rows: "{\"key\":\"a\",\"x\":\"1\",\"y\":1,\"z\":1}"),
            _ => ""
        };
        Assert.Null(CoverageParser.Parse(Encoding.UTF8.GetBytes(json), Anemos, out var error));
        Assert.Equal(reason, error);
    }

    [Fact]
    public void PagosCoverageLimitsIncludeBothUpperBounds()
    {
        const uint pagos = ForayZones.EurekaPagos;
        var rows = string.Join(",", Enumerable.Range(1, CoverageParser.MaxRows)
            .Select(i => $"{{\"key\":\"{i}\",\"x\":1,\"y\":2,\"z\":3}}"));
        var body = Encoding.UTF8.GetBytes(File(pagos, rows: rows).PadRight(CoverageParser.MaxBytes + 1));
        var snapshot = CoverageParser.Parse(body.AsSpan(0, CoverageParser.MaxBytes), pagos, out _);
        Assert.Equal(CoverageParser.MaxRows, snapshot?.Points.Count);
        Assert.Null(CoverageParser.Parse(body, pagos, out var error));
        Assert.Equal("too large", error);
        var extra = Encoding.UTF8.GetBytes(File(pagos, rows: rows + ",{}"));
        Assert.Null(CoverageParser.Parse(extra, pagos, out error));
        Assert.Equal("too many rows", error);
    }

    // ---- matching ----

    [Fact]
    public void OneLayoutAtSeveralSpotsIsDecidedByTheAnchor()
    {
        var snapshot = Snapshot(Point("s1", 8000, 7321541, 0, 0), Point("s2", 8000, 7321541, 30, 0), Point("s3", 8000, 7321541, 60, 0));
        var match = CoverageMatcher.Match(snapshot, 8000, 7321541, 30.4f, 0.3f);
        Assert.Equal("s2", match.Point?.Key);
        Assert.Equal(MatchKind.LayoutPosition, match.Kind);
        // A new spot of the same layout must not recolour any of its other spots.
        Assert.Null(CoverageMatcher.Match(snapshot, 8000, 7321541, 45f, 0f).Point);
    }

    [Fact]
    public void LayoutZeroFallsBackToTheNearestRowWithinOneAndAHalfYalms()
    {
        var snapshot = Snapshot(Point("p", 8000, 0, 100, 200), Point("q", 8000, 0, 140, 200));
        var match = CoverageMatcher.Match(snapshot, 8000, 0, 101f, 200.5f);
        Assert.Equal("p", match.Point?.Key);
        Assert.Equal(MatchKind.Position, match.Kind);
        Assert.Null(CoverageMatcher.Match(snapshot, 8000, 0, 103f, 200f).Point); // 3 y: not 12 y walk-past window
        Assert.Null(CoverageMatcher.Match(snapshot, 8001, 0, 100f, 200f).Point); // another bnpcId
    }

    [Fact]
    public void TwoNearbySameEnemyRowsPickTheNearestOrRefuseATie()
    {
        var snapshot = Snapshot(Point("near", 8000, 0, 0, 0), Point("far", 8000, 0, 1.2f, 0));
        Assert.Equal("near", CoverageMatcher.Match(snapshot, 8000, 0, 0.1f, 0).Point?.Key);
        var tie = CoverageMatcher.Match(snapshot, 8000, 0, 0.6f, 0);
        Assert.Null(tie.Point);
        Assert.Equal(MatchKind.Ambiguous, tie.Kind);
    }

    [Fact]
    public void AnAlreadyClaimedRowIsNotMatchedTwice()
    {
        var snapshot = Snapshot(Point("p", 8000, 0, 0, 0));
        Assert.Null(CoverageMatcher.Match(snapshot, 8000, 0, 0, 0, new HashSet<string> { "p" }).Point);
    }

    [Fact]
    public void HeightNeverDecidesTheMatch()
    {
        // Home heights are unreliable (one live row had y = -698.1): x/z only.
        var snapshot = Snapshot(Point("deep", 8000, 0, 50, 50, y: -698.1f, heightKnown: false));
        Assert.Equal("deep", CoverageMatcher.Match(snapshot, 8000, 0, 50.5f, 50.5f).Point?.Key);
    }

    [Fact]
    public void ALayoutOfAnotherEnemyIsUnknownNotAConfirmation()
    {
        var snapshot = Snapshot(Point("p", 9000, 7000001, 0, 0));
        var match = CoverageMatcher.Match(snapshot, 8000, 7000001, 0, 0);
        Assert.Null(match.Point);
        Assert.Equal(MatchKind.BnpcMismatch, match.Kind);
    }

    [Fact]
    public void APulledEnemyKeepsItsSpawnPoint()
    {
        var session = new CollectorSession();
        session.SetSnapshot(Snapshot(Point("spot", 8000, 0, 100, 200)));
        var track = Guid.NewGuid();
        var home = new Vector3(100.2f, 10f, 200.2f);
        session.BeginScan(0, Vector3.Zero);
        session.Seen(track, 8000, 0, home, home, home, false, 0);
        session.EndScan();
        Assert.Equal("spot", session.Live[track].Match.Point?.Key);
        // Pulled 40 y away and in combat: still the same spawn point, not rematched by its position.
        session.BeginScan(500, Vector3.Zero);
        session.Seen(track, 8000, 0, home, home, new Vector3(140f, 12f, 200f), true, 0);
        session.EndScan();
        Assert.Equal("spot", session.Live[track].Match.Point?.Key);
        Assert.True(session.IsOccupied(session.Snapshot!.ByKey["spot"]));
        // Its death timer anchors at the matched row's spawn point, not at the corpse.
        session.BeginScan(1000, Vector3.Zero);
        session.Died(track, 8000, 0, home, new Vector3(140f, 12f, 200f), 0);
        var death = Assert.Single(session.Deaths);
        Assert.Equal(new Vector3(100, 10, 200), death.Anchor);
        Assert.Equal(AnchorSource.Row, death.AnchorSource);
        Assert.False(death.AnchorApproximate);
        Assert.Equal("spot", death.PointKey);
        Assert.False(session.IsOccupied(session.Snapshot!.ByKey["spot"]));
    }

    [Fact]
    public void AMatchedEnemyWithoutHomeAnchorsAtItsRow()
    {
        var session = new CollectorSession();
        session.SetSnapshot(Snapshot(Point("spot", 8000, 0, 0, 0)));
        var track = Guid.NewGuid();
        session.BeginScan(0, Vector3.Zero);
        session.Seen(track, 8000, 0, null, new Vector3(0.5f, 0, 0), new Vector3(0.5f, 0, 0), false, 0);
        session.BeginScan(500, Vector3.Zero);
        session.Seen(track, 8000, 0, null, new Vector3(0.5f, 0, 0), new Vector3(30f, 0, 0), true, 0);
        session.Died(track, 8000, 0, null, new Vector3(30f, 0, 0), 0);
        var death = Assert.Single(session.Deaths);
        Assert.False(death.AnchorApproximate);
        Assert.Equal(new Vector3(0, 10, 0), death.Anchor);
    }

    [Fact]
    public void AnUnmatchedEnemyAnchorsAtItsHomeNotTheCorpse()
    {
        var session = new CollectorSession();
        session.SetSnapshot(Snapshot());
        var track = Guid.NewGuid();
        var home = new Vector3(50, 5, 60);
        session.BeginScan(0, Vector3.Zero);
        session.Seen(track, 8000, 0, home, home, home, false, 0);
        // The home read later (a different DefaultPosition) does not replace the first one.
        session.BeginScan(500, Vector3.Zero);
        session.Seen(track, 8000, 0, new Vector3(90, 5, 60), home, new Vector3(90, 5, 60), true, 0);
        session.Died(track, 8000, 0, new Vector3(90, 5, 60), new Vector3(90, 5, 60), 0);
        var death = Assert.Single(session.Deaths);
        Assert.Equal(home, death.Anchor);
        Assert.Equal(AnchorSource.Home, death.AnchorSource);
        Assert.False(death.AnchorApproximate);
    }

    [Fact]
    public void WithNoRowAndNoHomeTheTimerSitsAtTheDeathSpotFlaggedApproximate()
    {
        var session = new CollectorSession();
        session.SetSnapshot(Snapshot());
        var track = Guid.NewGuid();
        session.BeginScan(0, Vector3.Zero);
        session.Seen(track, 8000, 0, null, new Vector3(0.5f, 0, 0), new Vector3(0.5f, 0, 0), false, 0);
        session.Died(track, 8000, 0, null, new Vector3(30f, 2f, 0), 0);
        var death = Assert.Single(session.Deaths);
        Assert.Equal(AnchorSource.DeathSpot, death.AnchorSource);
        Assert.True(death.AnchorApproximate);
        Assert.Equal(new Vector3(30f, 2f, 0), death.Anchor);
        Assert.Equal("approximate (death spot)", SpawnAnchor.Note(death.AnchorSource));
    }

    [Fact]
    public void SpawnAnchorPrefersTheRowThenTheHomeThenTheDeathSpot()
    {
        var home = new Vector3(10, 3, 10);
        var corpse = new Vector3(50, 4, 10);
        var exact = Point("a", 1, 0, 1, 2, y: 7);
        var walkPast = Point("b", 1, 0, 5, 6, status: CoverageStatus.WalkPast);
        var noHeight = Point("c", 1, 0, 8, 9, y: 99, heightKnown: false);

        Assert.Equal(new ResolvedAnchor(new Vector3(1, 7, 2), true, AnchorSource.Row), SpawnAnchor.Resolve(exact, home, corpse));
        var approx = SpawnAnchor.Resolve(walkPast, home, corpse);
        Assert.Equal(new Vector3(5, 10, 6), approx.Position);
        Assert.True(approx.Approximate);
        Assert.Equal("approximate (walk-past spot)", approx.Note);
        // A row without a trusted height keeps its x/z, the height comes from the home.
        Assert.Equal(new ResolvedAnchor(new Vector3(8, 3, 9), false, AnchorSource.Row), SpawnAnchor.Resolve(noHeight, home, corpse));
        Assert.Equal(new ResolvedAnchor(home, true, AnchorSource.Home), SpawnAnchor.Resolve(null, home, corpse));
        Assert.Equal(new ResolvedAnchor(corpse, true, AnchorSource.DeathSpot), SpawnAnchor.Resolve(null, null, corpse));
        Assert.Equal(AnchorSource.DeathSpot, SpawnAnchor.Resolve(null, Vector3.Zero, corpse).Source);
    }

    // ---- local confirmation ----

    [Fact]
    public void SeenSpawningWithAHomeConfirmsLocally() =>
        Assert.Equal(LocalEvidence.Confirmed, LocalConfirmation.Evaluate(Appeared(Guid.NewGuid(), seenSpawning: true)));

    [Fact]
    public void ARespawnWatchedWithinOneHundredYalmsConfirms() =>
        Assert.Equal(LocalEvidence.Confirmed, LocalConfirmation.Evaluate(Appeared(Guid.NewGuid(), respawnMax: 99.5f)));

    [Theory]
    [InlineData(100.5f)]
    [InlineData(140f)]
    [InlineData(float.NaN)]
    public void AFarRespawnMustNotConfirm(float maxPlayerDistance) =>
        Assert.Equal(LocalEvidence.None, LocalConfirmation.Evaluate(Appeared(Guid.NewGuid(), respawnMax: maxPlayerDistance)));

    [Fact]
    public void WithoutAHomeNothingConfirms()
    {
        Assert.Equal(LocalEvidence.None, LocalConfirmation.Evaluate(Appeared(Guid.NewGuid(), seenSpawning: true, home: [0f, 0f, 0f])));
        Assert.Equal(LocalEvidence.None, LocalConfirmation.Evaluate(Appeared(Guid.NewGuid(), seenSpawning: false)));
    }

    [Fact]
    public void WithoutALayoutTheServerMatchIsUncertain() =>
        Assert.Equal(LocalEvidence.NoLayout, LocalConfirmation.Evaluate(Appeared(Guid.NewGuid(), layout: 0, seenSpawning: true)));

    [Fact]
    public void ASpawnPoseSeenSpawningConfirms()
    {
        var pose = new Observation
        {
            Kind = ObservationKind.EnemySpawnPose,
            EnemyTrackId = Guid.NewGuid(),
            Pose = new EnemyPose { SeenSpawning = true, HomePosition = [1f, 2f, 3f], LayoutId = 7000001 }
        };
        Assert.Equal(LocalEvidence.Confirmed, LocalConfirmation.Evaluate(pose));
        Assert.Equal(LocalEvidence.None, LocalConfirmation.Evaluate(pose with { Pose = pose.Pose with { SeenSpawning = false } }));
    }

    [Theory]
    [InlineData(732u, false, "uploaded. Shows as Confirmed after the next coverage update")]
    [InlineData(732u, true, "uploaded. Shows as Confirmed after the next coverage update")]
    [InlineData(ForayZones.SouthHorn, false, "uploaded; no spawn map for this field yet, so they stay Confirmed locally")]
    [InlineData(ForayZones.NorthHorn, false, "uploaded; no spawn map for this field yet, so they stay Confirmed locally")]
    [InlineData(ForayZones.SouthHorn, true, "uploaded. Shows as Confirmed after the next coverage update")]
    [InlineData(ForayZones.NorthHorn, true, "uploaded. Shows as Confirmed after the next coverage update")]
    [InlineData(920u, true, "uploaded. Shows as Confirmed after the next coverage update")]
    [InlineData(975u, false, "uploaded; no spawn map for this field yet, so they stay Confirmed locally")]
    public void SyncCueWaitsForEveryConfirmationInAcceptedBatches(uint zone, bool hasCoverage, string suffix)
    {
        var uploads = new ConfirmationUploads();
        var session = new CollectorSession(uploads);
        string Line() => ConfirmationUploads.Line(zone, session.Confirmations.Count, uploads.Pending, hasCoverage);
        void Accept(params Observation[] records) => uploads.Accepted(new(1, Guid.NewGuid(), records));
        Assert.Empty(Line());
        var first = Appeared(Guid.NewGuid(), seenSpawning: true) with { ObservedAtMs = 100 };
        var second = first with { EnemyTrackId = Guid.NewGuid() };
        session.Evidence(first);
        session.Evidence(second);
        Assert.Equal("2 confirmed locally, uploading", Line());
        Accept(first, second with { Kind = ObservationKind.EnemySample }, second with { ObservedAtMs = 99 });
        Assert.Equal("2 confirmed locally, uploading", Line());
        Accept(second);
        Assert.Equal("2 confirmed locally, " + suffix, Line());
        session.Evidence(first with { EnemyTrackId = Guid.NewGuid() });
        Assert.Equal("3 confirmed locally, uploading", Line());
        session.Clear();
        Assert.False(uploads.Pending);
        Assert.Empty(Line());
    }

    [Fact]
    public void TheSessionConfirmsOnlyServerEquivalentEvidence()
    {
        var session = new CollectorSession();
        session.SetSnapshot(Snapshot(Point("spot", 8000, 7000001, 100, 200, status: CoverageStatus.ToConfirm)));
        var far = Guid.NewGuid();
        session.BeginScan(0, Vector3.Zero);
        Assert.Null(session.Evidence(Appeared(far, respawnMax: 160f)));
        Assert.Empty(session.Confirmations);
        Assert.Equal(CoverageStatus.ToConfirm, session.StatusOf(session.Snapshot!.ByKey["spot"], out _));

        var near = Guid.NewGuid();
        var confirmation = session.Evidence(Appeared(near, respawnMax: 60f));
        Assert.NotNull(confirmation);
        Assert.Equal("spot", confirmation!.Key);
        Assert.Equal(CoverageStatus.Confirmed, session.StatusOf(session.Snapshot.ByKey["spot"], out var local));
        Assert.NotNull(local); // upload pending until the server agrees
    }

    [Fact]
    public void ASpawnTheServerCannotUseLeavesThePlaceOpen()
    {
        var session = new CollectorSession();
        session.SetSnapshot(Snapshot(Point("spot", 8000, 0, 100, 200)));
        session.BeginScan(0, Vector3.Zero);
        var confirmation = session.Evidence(Appeared(Guid.NewGuid(), layout: 0, seenSpawning: true));
        Assert.Equal("spot", confirmation!.Key);
        Assert.True(confirmation.NoLayout);
        Assert.Equal(CoverageStatus.ToConfirm, session.StatusOf(session.Snapshot!.ByKey["spot"], out var local));
        Assert.Same(confirmation, local); // the flash still says it was watched
    }

    [Fact]
    public void ACleanSpawnFarFromAnyRowIsAProvisionalPoint()
    {
        var session = new CollectorSession();
        session.SetSnapshot(Snapshot(Point("spot", 8000, 0, 0, 0)));
        session.BeginScan(0, Vector3.Zero);
        var confirmation = session.Evidence(Appeared(Guid.NewGuid(), layout: 0, seenSpawning: true, home: [500f, 1f, 500f]));
        Assert.NotNull(confirmation);
        Assert.True(confirmation!.Provisional);
        Assert.True(confirmation.NoLayout);
        Assert.Equal(CoverageStatus.ToConfirm, session.StatusOf(session.Snapshot!.ByKey["spot"], out _));
    }

    [Fact]
    public void TheLocalOverrideGoesOnceTheServerAgreesEvenUnderANewKey()
    {
        var uploads = new ConfirmationUploads();
        var session = new CollectorSession(uploads);
        session.SetSnapshot(Snapshot(Point("layout:7000001", 8000, 7000001, 100, 200, status: CoverageStatus.WalkPast)));
        session.BeginScan(0, Vector3.Zero);
        Assert.NotNull(session.Evidence(Appeared(Guid.NewGuid(), seenSpawning: true, home: [100.3f, 10f, 200.3f])));
        Assert.Single(session.Confirmations);
        Assert.True(uploads.Pending);
        // A stale download (same rows) must not undo the local feedback.
        session.SetSnapshot(Snapshot(Point("layout:7000001", 8000, 7000001, 100, 200, status: CoverageStatus.WalkPast)));
        Assert.Single(session.Confirmations);
        Assert.True(uploads.Pending);
        // Aggregation replaced the approximate row with an exact Confirmed one under another key.
        session.SetSnapshot(Snapshot(Point("Anemos:8000:exact:1", 8000, 7000001, 100.3f, 200.3f, status: CoverageStatus.Confirmed)));
        Assert.Empty(session.Confirmations);
        Assert.False(uploads.Pending);
    }

    // ---- respawn countdown ----

    [Fact]
    public void TheCountdownIsApproximateAndEndsAtAwaitingSpawn()
    {
        Assert.Equal("~50 s", RespawnText.Text(RespawnText.Remaining(0, 0)));
        Assert.Equal("~18 s", RespawnText.Text(RespawnText.Remaining(0, 32_000)));
        Assert.Equal("~1 s", RespawnText.Text(RespawnText.Remaining(0, 49_500)));
        Assert.Equal(RespawnText.Awaiting, RespawnText.Text(RespawnText.Remaining(0, 50_000)));
        Assert.Equal(RespawnText.Awaiting, RespawnText.Text(RespawnText.Remaining(0, 600_000)));
        Assert.DoesNotContain("Confirmed", RespawnText.Text(0));
    }

    [Fact]
    public void YourOwnKillsComeFirstThroughDefeatLinks()
    {
        var session = new CollectorSession();
        session.BeginScan(0, Vector3.Zero);
        var observed = Guid.NewGuid();
        var mine = Guid.NewGuid();
        var party = Guid.NewGuid();
        session.Died(observed, 1, 0, new Vector3(1, 0, 0), Vector3.Zero, 0);
        session.DefeatLinked(mine, 1); // the notice can arrive before the scan sees HP 0
        session.Died(mine, 2, 0, new Vector3(2, 0, 0), Vector3.Zero, 0);
        session.Died(party, 3, 0, new Vector3(3, 0, 0), Vector3.Zero, 0);
        session.DefeatLinked(party, 2);
        var buffer = new OverlayDeath[5];
        Assert.Equal(3, session.SortedDeaths(buffer));
        Assert.Equal(mine, buffer[0].TrackId);
        Assert.Equal(party, buffer[1].TrackId);
        Assert.Equal(observed, buffer[2].TrackId);
    }

    [Fact]
    public void LeavingOneHundredYalmsLosesTheRespawnWatch()
    {
        var session = new CollectorSession();
        var anchor = new Vector3(0, 0, 0);
        session.BeginScan(0, new Vector3(10, 0, 0));
        session.Died(Guid.NewGuid(), 1, 0, anchor, anchor, 0);
        session.BeginScan(500, new Vector3(95, 0, 0));
        Assert.False(WatchRules.ContinuityLost(session.Deaths[0].MaxPlayerDistance));
        session.BeginScan(1000, new Vector3(101, 0, 0));
        session.BeginScan(1500, new Vector3(10, 0, 0)); // coming back does not erase the excursion
        Assert.True(WatchRules.ContinuityLost(session.Deaths[0].MaxPlayerDistance));
    }

    [Fact]
    public void ARespawnEndsTheCountdown()
    {
        var session = new CollectorSession();
        session.BeginScan(0, Vector3.Zero);
        var dead = Guid.NewGuid();
        session.Died(dead, 8000, 0, Vector3.Zero, Vector3.Zero, 0);
        var appeared = Appeared(Guid.NewGuid(), respawnMax: 150f) with
        {
            Respawn = new EnemyRespawn { PreviousTrackId = dead, MaxPlayerDistance = 150f }
        };
        Assert.Null(session.Evidence(appeared));
        Assert.Empty(session.Deaths);
    }

    // ---- range and readiness ----

    [Fact]
    public void TheWatchMeterAgreesWithTheCaptureHistory()
    {
        var random = new Random(7);
        for (var run = 0; run < 50; run++)
        {
            var meter = new WatchMeter();
            var history = new PlayerHistory();
            var point = new Vector3(0, 0, 0);
            long now = 0;
            for (var step = 0; step < 30; step++)
            {
                now += 400 + random.Next(300);
                var position = new Vector3(random.Next(-100, 100), random.Next(-5, 5), random.Next(-100, 100));
                meter.Add(now, position);
                history.Add(now, position);
                Assert.Equal(history.StoodWithin(point, 80f, now), meter.StoodWithin(point, 80f, now));
            }
        }
    }

    [Fact]
    public void MovingAroundInsideEightyYalmsIsFine()
    {
        var meter = new WatchMeter();
        var point = Vector3.Zero;
        for (long t = 0; t <= 5000; t += 500)
            meter.Add(t, new Vector3(t % 1000 == 0 ? 70 : -70, 0, 0));
        Assert.True(meter.StoodWithin(point, 80f, 5000));
        Assert.Equal(5000, meter.WithinMs(point, 80f, 5000));
        Assert.Equal(WatchAdvice.Ready, WatchRules.Advice(70, true));
        Assert.Equal(WatchAdvice.Filling, WatchRules.Advice(62, false));
        Assert.Equal(WatchAdvice.MoveCloser, WatchRules.Advice(81, true));
        meter.Add(5500, new Vector3(90, 0, 0));
        Assert.False(meter.StoodWithin(point, 80f, 5500));
        Assert.Equal(0, meter.WithinMs(point, 80f, 5500));
    }

    [Theory]
    [InlineData(0f, -10f, "N")]
    [InlineData(10f, 0f, "E")]
    [InlineData(0f, 10f, "S")]
    [InlineData(-10f, 0f, "W")]
    [InlineData(10f, -10f, "NE")]
    [InlineData(-10f, 10f, "SW")]
    public void CompassUsesWorldNorth(float dx, float dz, string expected) =>
        Assert.Equal(expected, Compass.Direction(dx, dz));

    // ---- conditions ----

    [Theory]
    [InlineData("any time", null, null, (byte)ConditionState.Available)]
    [InlineData("night", null, true, (byte)ConditionState.Available)]
    [InlineData("night", null, false, (byte)ConditionState.Unavailable)]
    [InlineData("weather Blizzard/Snow", "Blizzards", null, (byte)ConditionState.Available)]
    [InlineData("weather Gales", "Fair Skies", null, (byte)ConditionState.Unavailable)]
    [InlineData("weather Gales", null, null, (byte)ConditionState.Unknown)]
    [InlineData("during its FATE (1346)", null, null, (byte)ConditionState.Available)]
    [InlineData("during its FATE (1341)", null, null, (byte)ConditionState.Unavailable)]
    [InlineData("during its FATE (id unknown)", null, null, (byte)ConditionState.Unknown)]
    [InlineData("during its FATE (1346) + weather Gales", "Snow", null, (byte)ConditionState.Unavailable)]
    [InlineData("something new", null, null, (byte)ConditionState.Unknown)]
    public void ReadsConditionText(string condition, string? weather, bool? night, byte expected) =>
        Assert.Equal((ConditionState)expected, ConditionCheck.Evaluate(condition, weather, night, new HashSet<uint> { 1346 }));

    // The Horns' files name the hours; every hour of the day, so both borders are checked.
    [Fact]
    public void TheHornsNightIsTenToFour()
    {
        for (var hour = 0; hour < 24; hour++)
        {
            var expected = hour is >= 22 or < 4 ? ConditionState.Available : ConditionState.Unavailable;
            Assert.Equal(expected, ConditionCheck.Evaluate("night 22:00 to 4:00", null, null, null, hour));
            Assert.Equal(expected, ConditionCheck.Evaluate("night 22:00 to 4:00 + weather Rain", "Rain", null, null, hour));
            Assert.Equal(ConditionState.Unavailable, ConditionCheck.Evaluate("night 22:00 to 4:00 + weather Rain", "Clouds", null, null, hour));
            // The plain word follows the zone, to the last millisecond of the hour.
            foreach (var ms in new[] { hour * EorzeaClock.EtHourMs, (hour + 1) * EorzeaClock.EtHourMs - 1 })
            {
                Assert.Equal(hour is >= 22 or < 4, EorzeaClock.IsNight(ForayZones.SouthHorn, ms));
                Assert.Equal(hour is >= 22 or < 4, EorzeaClock.IsNight(ForayZones.NorthHorn, ms));
                foreach (var zone in new uint[] { ForayZones.EurekaPagos, ForayZones.BozjanSouthernFront, ForayZones.Zadnor })
                    Assert.Equal(hour is >= 18 or < 6, EorzeaClock.IsNight(zone, ms));
            }
        }
    }

    [Theory]
    [InlineData("night 22:00 to 4:00")] // the hour is not known
    [InlineData("night 22:30 to 4:00")]
    [InlineData("night 24:00 to 4:00")]
    [InlineData("night 4:00 to 4:00")]
    [InlineData("night -2:00 to 4:00")]
    [InlineData("night 22:00")]
    public void ANightThatIsNotUnderstoodStaysUnknown(string condition) =>
        Assert.Equal(ConditionState.Unknown,
            ConditionCheck.Evaluate(condition, "Rain", false, null, condition == "night 22:00 to 4:00" ? null : 12));

    [Theory]
    [InlineData(21, false)]
    [InlineData(22, true)]
    [InlineData(3, true)]
    [InlineData(4, false)]
    public void ANightPlaceInTheHornsIsHiddenOrFaintByItsOwnHours(int hour, bool up)
    {
        var session = new CollectorSession { Territory = ForayZones.NorthHorn };
        session.SetSnapshot(new CoverageSnapshot(ForayZones.NorthHorn, "",
        [
            new CoveragePoint { Key = "night", Status = CoverageStatus.ToConfirm, Condition = "night 22:00 to 4:00", X = 1 },
            new CoveragePoint { Key = "unknown", Status = CoverageStatus.ToConfirm, Condition = "unknown", X = 2 }
        ]));
        var conditions = new SpawnConditions();
        conditions.Refresh("Clouds", EorzeaClock.IsNight(ForayZones.NorthHorn, hour * EorzeaClock.EtHourMs), [], hour);
        var points = new MapPoint[4];
        MapPoint[] Draw(bool onlyNow) => points[..MapPoint.Prepare(true, session, new MapFilter(false, true, true, true, onlyNow, false),
            null, Vector3.Zero, new(), conditions, points)];
        Assert.Equal(up ? ["night", "unknown"] : ["unknown"], Draw(true).Select(p => p.Point!.Key));
        Assert.Equal([!up, false], Draw(false).Select(p => p.Greyed)); // all shown, the unknown one never faint
    }

    [Fact]
    public void MissingFateDataNeverMeansInactive() =>
        Assert.Equal(ConditionState.Unknown, ConditionCheck.Evaluate("during its FATE (1346)", null, null, null));

    [Fact]
    public void NightFollowsTheExporterBoundary()
    {
        Assert.True(ConditionCheck.IsNight(0)); // ET 00:00
        Assert.False(ConditionCheck.IsNight(6 * 175_000L));
        Assert.True(ConditionCheck.IsNight(18 * 175_000L));
    }

    // ---- supported zones ----

    [Theory]
    [InlineData(ForayZones.EurekaAnemos, 414u, true)]
    [InlineData(ForayZones.EurekaHydatos, 515u, true)]
    [InlineData(ForayZones.EurekaHydatos, 520u, false)] // Baldesion Arsenal
    [InlineData(ForayZones.EurekaHydatos, 527u, false)]
    [InlineData(ForayZones.EurekaPyros, 0u, false)] // loading
    [InlineData(ForayZones.BozjanSouthernFront, 606u, true)]
    [InlineData(ForayZones.BozjanSouthernFront, 616u, false)]
    [InlineData(ForayZones.BozjanSouthernFront, 665u, false)]
    [InlineData(ForayZones.BozjanSouthernFront, 0u, false)]
    [InlineData(ForayZones.Zadnor, 665u, true)]
    [InlineData(ForayZones.Zadnor, 606u, false)]
    [InlineData(ForayZones.Zadnor, 673u, false)]
    [InlineData(ForayZones.Zadnor, 674u, false)]
    [InlineData(ForayZones.Zadnor, 675u, false)]
    [InlineData(ForayZones.DelubrumReginae, 606u, false)]
    [InlineData(ForayZones.DelubrumReginaeSavage, 665u, false)]
    [InlineData(ForayZones.SouthHorn, 1u, false)]
    [InlineData(ForayZones.SouthHorn, 967u, true)]
    [InlineData(ForayZones.SouthHorn, 1135u, false)]
    [InlineData(ForayZones.NorthHorn, 1135u, true)]
    [InlineData(ForayZones.NorthHorn, 967u, false)]
    [InlineData(ForayZones.NorthHorn, 1136u, false)]
    [InlineData(ForayZones.NorthHorn, 0u, false)]
    public void OnlySupportedFieldMapsRunTheOverlay(uint territory, uint map, bool expected) =>
        Assert.Equal(expected, OverlayZones.IsSupportedFieldMap(territory, map));

    // ---- toggles ----

    [Fact]
    public void FreshProfilesStartWithGameAndMapOnly()
    {
        var config = new PluginConfiguration();
        config.MigrateOverlay();
        var features = config.OverlayFeatures;
        Assert.True(features.DrawsWorld && features.Map && features.LocalConfirm);
        Assert.False(features.DrawWindow);
        Assert.True(features.Respawn && features.EnemyMarkers && features.EmptyPoints);
        Assert.True(features.PackWatch);
        Assert.False(features.PackRings || features.Rings || features.HideInCombat);
        Assert.Equal(100f, features.DisplayYalms);
        Assert.Equal(1f, features.MarkerScale);
        Assert.Equal(0.9f, features.Opacity);
        Assert.Equal(64, features.MaxMarkers);
        Assert.Equal(10, features.ListRows);
        Assert.Equal(400, features.MapMaxMarkers);
        Assert.False(config.MigrateOverlay());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void HiddenProfilesRecoverAllDisplaysOnce(int version)
    {
        var config = JsonConvert.DeserializeObject<PluginConfiguration>($$"""
            {
                "OverlaySettingsVersion": {{version}}, "OverlayEnabled": true, "OverlayHidden": true,
                "OverlayNearbyList": true, "OverlayRespawn": true, "OverlayLocalConfirm": true,
                "OverlayRange": true, "OverlayEnemyMarkers": true, "OverlayEmptyPoints": true,
                "OverlayPackWatch": true, "OverlayRings": true, "OverlayMap": true, "OverlayConditions": true,
                "OverlayHideInCombat": true, "OverlayMapSpawnsNow": false, "OverlayMapConfirmed": true,
                "OverlayMapPendingOnly": true, "OverlayShowConfirmed": true, "OverlayPackRings": true,
                "OverlayMarkerScale": 1.5, "OverlayMapMaxMarkers": 1500, "OverlayDisplayYalms": 150
            }
            """)!;
        Assert.True(config.MigrateOverlay());
        Assert.Equal(3, config.OverlaySettingsVersion);
        Assert.False(config.OverlayRings);
        Assert.False(config.OverlayHidden);
        var f = config.OverlayFeatures;
        Assert.True(f.DrawsWorld && f.Map && f.DrawWindow);
        Assert.True(config.OverlayShowConfirmed && f.PackRings && f.Pointer && f.Respawn && f.EmptyPoints);
        Assert.True(f.MapFilter.PendingOnly);
        Assert.False(f.MapFilter.Shows(CoverageStatus.Confirmed, ConditionState.Available, false, false));
        Assert.True(f.HideInCombat && f.MapFilter.ShowsStatus(CoverageStatus.Confirmed));
        Assert.Equal(version == 0, f.MapFilter.SpawnsNowOnly);
        Assert.Equal(1.5f, f.MarkerScale);
        Assert.Equal(1500, f.MapMaxMarkers);
        Assert.Equal(150f, f.DisplayYalms);
        Assert.False(config.MigrateOverlay());

        config.OverlayWindowEnabled = false;
        var saved = JsonConvert.DeserializeObject<PluginConfiguration>(JsonConvert.SerializeObject(config))!;
        Assert.False(saved.MigrateOverlay());
        Assert.False(saved.OverlayWindowEnabled);
        Assert.True(saved.OverlayGameEnabled && saved.OverlayMapEnabled);
    }

    [Fact]
    public void ExistingPackSettingsDefaultToPartyAndSaveEveryoneNearby()
    {
        var config = JsonConvert.DeserializeObject<PluginConfiguration>(
            """{"OverlaySettingsVersion":3,"OverlayPackWatch":true,"OverlayPackRadius":70}""")!;
        Assert.False(config.MigrateOverlay());
        Assert.True(config.OverlayFeatures.PackWatch);
        Assert.False(config.OverlayFeatures.PackEveryoneNearby);
        config.OverlayPackEveryoneNearby = true;
        var saved = JsonConvert.DeserializeObject<PluginConfiguration>(JsonConvert.SerializeObject(config))!;
        Assert.True(saved.OverlayFeatures.PackEveryoneNearby);
        Assert.Equal(70f, saved.OverlayFeatures.PackRadius);
    }

    [Fact]
    public void VersionThreeOnlyTurnsOffSinglePointRingsOnce()
    {
        var config = new PluginConfiguration
        {
            OverlaySettingsVersion = 2, OverlayRings = true, OverlayPackWatch = true, OverlayPackRings = true,
            OverlayGameEnabled = true, OverlayMapEnabled = false, OverlayWindowEnabled = true
        };
        Assert.True(config.MigrateOverlay());
        Assert.Equal(3, config.OverlaySettingsVersion);
        var f = config.OverlayFeatures;
        Assert.False(f.Rings);
        Assert.True(f.PackRings && f.PackWatch && f.DrawWindow && f.DrawsWorld);
        Assert.False(f.Map);
        config.OverlayRings = true;
        Assert.False(config.MigrateOverlay());
        Assert.True(config.OverlayRings);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"OverlayEnabled":false,"OverlayNearbyList":true,"OverlayMap":true,"OverlayRespawn":true,"OverlayHidden":true}""")]
    public void LegacyProfilesWithoutAnActiveMasterStayOff(string json)
    {
        var config = JsonConvert.DeserializeObject<PluginConfiguration>(json)!;
        Assert.True(config.MigrateOverlay());
        Assert.False(config.OverlayFeatures.Enabled);
        Assert.False(config.OverlayHidden);
    }

    [Theory]
    [InlineData("OverlayMap", false, true, true)]
    [InlineData("OverlayRange", false, false, true)]
    [InlineData("OverlayLocalConfirm", true, false, true)]
    [InlineData("OverlayNearbyList", true, false, true)]
    [InlineData("OverlayRespawn", true, false, true)]
    [InlineData("OverlayEmptyPoints", true, false, false)]
    [InlineData("OverlayEnemyMarkers", true, false, false)]
    [InlineData("OverlayConditions", false, false, false)]
    public void MigrationPreservesEffectiveDisplays(string option, bool game, bool map, bool window)
    {
        var config = JsonConvert.DeserializeObject<PluginConfiguration>($$"""{"OverlayEnabled":true,"{{option}}":true}""")!;
        Assert.True(config.MigrateOverlay());
        var f = config.OverlayFeatures;
        Assert.Equal(game, f.DrawsWorld);
        Assert.Equal(map, f.Map);
        Assert.Equal(window, f.DrawWindow);
        Assert.Equal(option is "OverlayEmptyPoints" or "OverlayEnemyMarkers", f.EnemyMarkers);
        Assert.Equal(f.EnemyMarkers, f.EmptyPoints);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    public void EachDisplayRunsIndependently(bool game, bool map, bool window)
    {
        var config = new PluginConfiguration
        {
            OverlayGameEnabled = game, OverlayMapEnabled = map, OverlayWindowEnabled = window,
            OverlayPackWatch = true, OverlayRings = true, OverlayHidden = true
        };
        var f = config.OverlayFeatures;
        var any = game || map || window;
        Assert.Equal(any, f.Enabled);
        Assert.Equal(any, f.NeedsDownload);
        Assert.Equal(any, f.NeedsScan);
        Assert.Equal(any, f.LocalConfirm);
        Assert.Equal(game, f.DrawsWorld);
        Assert.Equal(game, f.EnemyMarkers);
        Assert.Equal(game, f.EmptyPoints);
        Assert.Equal(game, f.Respawn);
        Assert.Equal(game, f.PackWatch);
        Assert.Equal(game, f.Rings);
        Assert.Equal(map, f.Map);
        Assert.Equal(window, f.DrawWindow);
        Assert.Equal(window, f.NearbyList);
        Assert.Equal(window, f.Range);
        Assert.Equal(window, f.Conditions);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void CombinedMarkersStayTogetherAfterAnUpgradeAndReload(bool enemy, bool empty)
    {
        var config = new PluginConfiguration
        {
            OverlaySettingsVersion = 1, OverlayEnabled = true, OverlayEnemyMarkers = enemy, OverlayEmptyPoints = empty
        };
        Assert.True(config.MigrateOverlay());
        Assert.True(config.OverlayEnemyMarkers && config.OverlayEmptyPoints);
        config.OverlayEnemyMarkers = false;
        var saved = JsonConvert.DeserializeObject<PluginConfiguration>(JsonConvert.SerializeObject(config))!;
        Assert.False(saved.MigrateOverlay());
        Assert.False(saved.OverlayEnemyMarkers || saved.OverlayEmptyPoints);
        Assert.False(saved.OverlayFeatures.EnemyMarkers || saved.OverlayFeatures.EmptyPoints);
        Assert.True(saved.OverlayFeatures.DrawsWorld && saved.OverlayFeatures.LocalConfirm);
    }

    [Fact]
    public void LiveOnlyNeedsDataUntilConfirmedDuringThisVisit()
    {
        var session = new CollectorSession();
        var track = Guid.NewGuid();
        var home = new Vector3(100, 10, 200);
        session.BeginScan(1000, Vector3.Zero);
        session.Seen(track, 8000, 7000001, home, home, home, false, 0);
        Assert.Null(session.Snapshot);
        Assert.True(session.LiveOnlyNeedsData(session.Live[track], out _));
        Assert.Null(session.Evidence(Appeared(track, respawnMax: 101)));
        Assert.True(session.LiveOnlyNeedsData(session.Live[track], out _));
        Assert.NotNull(session.Evidence(Appeared(track, respawnMax: 80)));
        Assert.False(session.LiveOnlyNeedsData(session.Live[track], out var local));
        Assert.Same(session.LastConfirmation, local);
        var next = Guid.NewGuid();
        session.Seen(next, 8000, 7000001, home, home, home, false, 0);
        Assert.False(session.LiveOnlyNeedsData(session.Live[next], out _));
        var other = Guid.NewGuid();
        session.Seen(other, 8000, 7000001, home + Vector3.UnitX * 5, home, home, false, 0);
        Assert.True(session.LiveOnlyNeedsData(session.Live[other], out _));
        session.Clear();
        session.BeginScan(2000, Vector3.Zero);
        session.Seen(next, 8000, 7000001, home, home, home, false, 0);
        Assert.True(session.LiveOnlyNeedsData(session.Live[next], out _));
    }

    [Theory]
    [InlineData(ForayZones.BozjanSouthernFront)]
    [InlineData(ForayZones.Zadnor)]
    public void LiveDeathsUseElapsedTimeWithoutEurekaFallback(uint zone)
    {
        var estimate = RespawnTable.For(8000, "", zone);
        Assert.False(estimate.HasTimer);
        Assert.Equal("died 2:15 ago", RespawnTimer.Text(zone, "", estimate, 1000, 136000, out var left));
        Assert.Equal(-1, left);
        Assert.Equal("died 0:05 ago", RespawnTimer.Text(zone, "", estimate, 1000, 6000, out _));
    }

    [Fact]
    public void PackTextIsSafeBeforeTheFirstTick()
    {
        Assert.Equal("", default(PackStatus).Line);
        Assert.Equal("", default(PackStatus).Detail);
        Assert.Equal(default, PackStatus.Empty);
    }

    [Fact]
    public void ContinuousFrameFailuresWriteOnlySixTimesInOneMinute()
    {
        var limiter = new OverlayErrorLimiter();
        var writes = new List<int>();
        for (var frame = 0; frame < 3600; frame++)
            if (limiter.ShouldWrite(frame * 1000L / 60, out var skipped))
                writes.Add(skipped);
        Assert.Equal(new[] { 0, 599, 599, 599, 599, 599 }, writes);
    }

    [Fact]
    public void MapLookupRetriesBackOffUntilTheMapChanges()
    {
        var retry = new MapSheetRetry();
        Assert.True(retry.TryStart(0));
        Assert.False(retry.TryStart(999));
        Assert.True(retry.TryStart(1000));
        Assert.False(retry.TryStart(2999));
        Assert.True(retry.TryStart(3000));
        retry.Reset();
        Assert.True(retry.TryStart(3001));
    }

    [Fact]
    public void OptionsAreClamped()
    {
        var features = new PluginConfiguration
        {
            OverlayDisplayYalms = 900, OverlayMaxMarkers = 1000, OverlayListRows = 2, OverlayOpacity = float.NaN
        }.OverlayFeatures;
        Assert.Equal(150f, features.DisplayYalms);
        Assert.Equal(64, features.MaxMarkers);
        Assert.Equal(5, features.ListRows);
        Assert.Equal(0.9f, features.Opacity);
    }
}

/// <summary>The coverage download: 200 / 304 / corrupt / wrong zone / offline / late answers.</summary>
public class CoverageFeedTests
{
    private const uint Anemos = ForayZones.EurekaAnemos;
    private const uint Pagos = ForayZones.EurekaPagos;

    private static byte[] Body(uint territory, string key = "a") => Encoding.UTF8.GetBytes(
        "{\"schemaVersion\":\"1.0.0\",\"territoryId\":" + territory + ",\"dataThrough\":\"2026-11-13T15:00:00Z\",\"rows\":[" +
        "{\"key\":\"" + key + "\",\"bnpcId\":8000,\"layoutId\":7000001,\"x\":1,\"y\":2,\"z\":3,\"spawn\":\"exact\",\"rank\":\"Seen nearby\",\"exactBy\":\"act-nearby\"}]}");

    private sealed class FakeFetcher : ICoverageFetcher
    {
        public readonly Queue<Func<Task<CoverageResponse>>> Answers = new();
        public readonly List<(string Url, string? ETag)> Requests = new();

        public Task<CoverageResponse> Get(string url, string? etag, string? lastModified, CancellationToken cancellationToken)
        {
            lock (Requests)
                Requests.Add((url, etag));
            return Answers.Count > 0 ? Answers.Dequeue()() : Task.FromResult(new CoverageResponse(0, null, null, null));
        }
    }

    private sealed class MemoryStore : ICoverageStore
    {
        public readonly Dictionary<string, (byte[] Body, string? ETag, string? LastModified)> Files = new();
        public (byte[] Body, string? ETag, string? LastModified)? Load(string zone) => Files.TryGetValue(zone, out var f) ? f : null;
        public void Save(string zone, byte[] body, string? etag, string? lastModified) => Files[zone] = (body, etag, lastModified);
    }

    private static void Run(CoverageFeed feed, long now, uint territory)
    {
        feed.Tick(now, territory);
        Assert.True(feed.WaitForCompletion(5000));
        feed.Tick(now + 1, territory);
        if (feed.Busy) // The first completion can be the local cache read.
        {
            Assert.True(feed.WaitForCompletion(5000));
            feed.Tick(now + 2, territory);
        }
    }

    [Theory]
    [InlineData(ForayZones.SouthHorn, "southhorn")]
    [InlineData(ForayZones.NorthHorn, "northhorn")]
    public void OccultCrescentUsesActAreasOnTheMapWithoutGuidingToTheirCentres(uint zone, string slug)
    {
        var body = System.Text.Encoding.UTF8.GetBytes("""
            {"schemaVersion":"1.0","territoryId":ZONE,"rows":[
              {"key":"1","bnpcId":1,"x":1,"y":2,"z":3,"spawn":"approximate","rank":"Seen in ACT","area":true,"areaSize":64},
              {"key":"2","bnpcId":2,"x":4,"y":5,"z":6,"rank":"Seen in ACT","areaSize":64}],
             "areas":[{"key":"3","bnpcId":3,"x":7,"y":8,"z":9,"rank":"Seen in ACT","areaSize":64}]}
            """.Replace("ZONE", zone.ToString()));
        var fetcher = new FakeFetcher();
        fetcher.Answers.Enqueue(() => Task.FromResult(new CoverageResponse(200, body, "1", null)));
        var store = new MemoryStore();
        var feed = new CoverageFeed(fetcher, store);
        Run(feed, 0, zone);
        Assert.Equal("https://beta.xivforays.com/live/coverage-" + slug + ".json", Assert.Single(fetcher.Requests).Url);
        Assert.Equal(body, store.Files[slug].Body);
        var session = new CollectorSession();
        session.SetSnapshot(feed.SnapshotForOverlay(2));
        Assert.False(LiveFieldMarkers.Applies(zone, session.Snapshot));
        Assert.Equal(zone, session.Snapshot!.Territory);
        var map = new MapPoint[session.Snapshot.Points.Count];
        Assert.Equal(3, MapPoint.Prepare(true, session, new PluginConfiguration().OverlayFeatures.MapFilter, null,
            Vector3.Zero, new(), new(), map));
        Assert.All(map, marker =>
        {
            Assert.Equal(CoverageStatus.WalkPast, marker.Status);
            Assert.True(marker.Point!.Area);
            Assert.Equal(64f, marker.Point.AreaSize);
            Assert.False(marker.Point.CanGuide);
        });
    }

    [Theory]
    [InlineData(ForayZones.SouthHorn, "southhorn")]
    [InlineData(ForayZones.NorthHorn, "northhorn")]
    public void OccultCrescentUsesLiveTracksUntilTheCacheIsRevalidated(uint zone, string slug)
    {
        var fetcher = new FakeFetcher();
        var store = new MemoryStore();
        store.Files[slug] = (Body(zone, "1"), "1", null);
        fetcher.Answers.Enqueue(() => Task.FromResult(new CoverageResponse(503, null, null, null)));
        fetcher.Answers.Enqueue(() => Task.FromResult(new CoverageResponse(304, null, null, null)));
        var feed = new CoverageFeed(fetcher, store);
        Run(feed, 0, zone);
        Assert.Equal(CoverageFeedState.OfflineCached, feed.State);
        var cached = feed.Snapshot;
        Assert.NotNull(cached);
        var session = new CollectorSession();
        session.BeginScan(1000, Vector3.Zero);
        session.Seen(Guid.NewGuid(), 1, 2, null, Vector3.Zero, Vector3.One, false, 0);
        session.EndScan();
        session.SetSnapshot(feed.SnapshotForOverlay(1000));
        var markers = new LiveFieldMarkers();
        Assert.Equal(1, markers.Prepare(session, zone, 1000, Vector3.Zero,
            new PluginConfiguration().OverlayFeatures, true, new MapPoint[1]));

        Run(feed, 16_000, zone);
        Assert.All(fetcher.Requests, request => Assert.Equal("1", request.ETag));
        Assert.Same(cached, feed.SnapshotForOverlay(16_001));
        Assert.False(LiveFieldMarkers.Applies(zone, feed.SnapshotForOverlay(16_001)));
        const long due = 16_001 + CoverageFeed.HornKeepMs;
        Assert.Same(cached, feed.SnapshotForOverlay(due));
        Assert.Null(feed.SnapshotForOverlay(due + 1));
    }
#if XIVFORAYS_DEV

    [Fact]
    public void LocalFileTakesPrecedenceUntilRemovedWithoutChangingTheCache()
    {
        var fetcher = new FakeFetcher();
        var store = new MemoryStore();
        store.Files["bozja"] = (Body(920, "1"), "1", null);
        var present = true;
        var feed = new CoverageFeed(fetcher, store)
        {
            OpenLocal = zone => present && zone == "bozja" ? new MemoryStream(Body(920, "2")) : null
        };
        Run(feed, 0, 920);
        Run(feed, 200_000, 920);
        Assert.Equal(CoverageFeedState.LocalDev, feed.State);
        Assert.True(feed.Snapshot!.ByKey.ContainsKey("2"));
        Assert.Equal(0, feed.RequestsStarted);
        Assert.Empty(fetcher.Requests);
        Assert.Equal(Body(920, "1"), store.Files["bozja"].Body);

        present = false;
        fetcher.Answers.Enqueue(() => Task.FromResult(new CoverageResponse(200, Body(920, "3"), null, null)));
        Run(feed, 400_000, 920);
        Assert.Null(Assert.Single(fetcher.Requests).ETag);
        Assert.Equal(CoverageFeedState.Fresh, feed.State);
        Assert.True(feed.Snapshot!.ByKey.ContainsKey("3"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void BadLocalFilesFallBackToTheNetwork(int mode)
    {
        var fetcher = new FakeFetcher();
        var feed = new CoverageFeed(fetcher, null)
        {
            OpenLocal = _ => mode switch
            {
                0 => new MemoryStream(Body(920)),
                1 => new MemoryStream([1]),
                2 => new MemoryStream(new byte[CoverageParser.MaxBytes + 1]),
                _ => throw new IOException()
            }
        };
        fetcher.Answers.Enqueue(() => Task.FromResult(new CoverageResponse(200, Body(975), null, null)));
        Run(feed, 0, 975);
        Assert.Single(fetcher.Requests);
        Assert.Equal(CoverageFeedState.Fresh, feed.State);
    }
#else
    [Fact]
    public void FriendsFeedHasNoLocalReaderAndUsesTheNetwork()
    {
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.NonPublic |
            System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Instance;
        Assert.Null(typeof(CoverageFeed).GetProperty("OpenLocal", flags));
        Assert.Null(typeof(CoverageFeed).GetMethod("OpenDevFile", flags));
        Assert.Null(typeof(CoverageFeed).GetMethod("ReadLocal", flags));
        var fetcher = new FakeFetcher();
        var feed = new CoverageFeed(fetcher, new MemoryStore());
        fetcher.Answers.Enqueue(() => Task.FromResult(new CoverageResponse(200, Body(920), null, null)));
        Run(feed, 0, 920);
        Assert.Single(fetcher.Requests);
        Assert.Equal(CoverageFeedState.Fresh, feed.State);
    }
#endif

    [Fact]
    public void PagosUsesLiveMarkersAfterARejectedDownloadUntilRecovery()
    {
        var fetcher = new FakeFetcher();
        fetcher.Answers.Enqueue(() => Task.FromResult(new CoverageResponse(403, null, null, null)));
        fetcher.Answers.Enqueue(() => Task.FromResult(new CoverageResponse(200, Body(Pagos, "1"), null, null)));
        var feed = new CoverageFeed(fetcher, null);
        Run(feed, 0, Pagos);
        Assert.Equal("https://beta.xivforays.com/live/coverage-pagos.json", Assert.Single(fetcher.Requests).Url);
        Assert.Equal("HTTP 403", feed.LastError);
        Assert.True(LiveFieldMarkers.Applies(Pagos, feed.Snapshot));
        Run(feed, 16000, Pagos);
        Assert.Equal(CoverageFeedState.Fresh, feed.State);
        Assert.False(LiveFieldMarkers.Applies(Pagos, feed.Snapshot));
    }

    private sealed class SlowStore : ICoverageStore
    {
        public readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Released = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Finished = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public (byte[] Body, string? ETag, string? LastModified)? Load(string zone)
        {
            if (zone == "pagos")
                return (Body(Pagos), "2", null);
            Started.SetResult();
            if (!Released.Task.Wait(TimeSpan.FromSeconds(5)))
                return null;
            Finished.SetResult();
            return (Body(Anemos), "1", null);
        }

        public void Save(string zone, byte[] body, string? etag, string? lastModified) { }
    }

    [Fact]
    public async Task Coverage_SlowOldZoneAndClosedMap()
    {
        var store = new SlowStore();
        var fetcher = new FakeFetcher();
        var feed = new CoverageFeed(fetcher, store);
        var timeout = TimeSpan.FromSeconds(5);
        try
        {
            feed.Tick(0, Anemos);
            await store.Started.Task.WaitAsync(timeout);
            Assert.False(store.Finished.Task.IsCompleted);
            Assert.Null(feed.Snapshot);
            feed.Tick(100, Pagos);
            Assert.True(feed.WaitForCompletion(5000));
            Assert.Null(feed.Snapshot);
            Assert.Empty(fetcher.Requests);
        }
        finally
        {
            store.Released.TrySetResult();
        }
        await store.Finished.Task.WaitAsync(timeout);
        feed.Tick(200, Pagos);
        Assert.Equal(Pagos, feed.Snapshot!.Territory);
        Assert.True(feed.WaitForCompletion(5000));
        feed.Tick(300, Pagos);
        Assert.Equal(Pagos, feed.Snapshot.Territory);
        Assert.Equal("2", Assert.Single(fetcher.Requests).ETag);

        using var oversized = new MemoryStream(new byte[CoverageParser.MaxBytes + 1]);
        Assert.Null(ICoverageStore.ReadBounded(oversized, CoverageParser.MaxBytes));
        Assert.Equal(0, oversized.Position);

        var session = new CollectorSession();
        var rows = Enumerable.Range(1, 20000).Select(i => new CoveragePoint
        {
            Key = i.ToString(), X = 20001 - i, Status = CoverageStatus.ToConfirm, Condition = "any time"
        }).ToArray();
        session.SetSnapshot(new CoverageSnapshot(Pagos, "", rows));
        var buffer = new MapPoint[MapRates.MaxMaxMarkers];
        var filter = new MapFilter(false, true, false, false, false, false);
        var conditions = new SpawnConditions();
        var timers = new Dictionary<string, string>();
        var comparisons = 0;
        var order = Comparer<MapPoint>.Create((a, b) =>
        {
            comparisons++;
            return a.Distance2.CompareTo(b.Distance2);
        });
        int Prepare(bool open) => MapPoint.Prepare(open, session, filter, "20000", Vector3.Zero,
            timers, conditions, buffer, order);
        for (var i = 0; i < 200; i++)
            Assert.Equal(0, Prepare(false));
        Assert.Equal(0, comparisons);
        Assert.Equal(buffer.Length, Prepare(true));
        Assert.True(comparisons > 0);
        Assert.True(buffer[0].Picked);
        Assert.Equal("20000", buffer[0].Point?.Key);
    }

    [Fact]
    public void ListFilterRefreshesWeatherWithoutMapOrWorldMarkers()
    {
        var conditions = new SpawnConditions();
        var point = new CoveragePoint { Key = "1", Condition = "weather Snow" };
        conditions.Refresh("Snow", false, []);
        Assert.True(conditions.Shows(true, point, false));
        conditions.Refresh("Rain", false, []);
        Assert.False(conditions.Shows(true, point, false));
        Assert.True(conditions.Shows(false, point, false));
        Assert.True(conditions.Shows(true, point, true));
    }

    [Fact]
    public void A200ThenA304KeepsTheBodyAndSendsTheETag()
    {
        var fetcher = new FakeFetcher();
        var store = new MemoryStore();
        var feed = new CoverageFeed(fetcher, store);
        fetcher.Answers.Enqueue(() => Task.FromResult(new CoverageResponse(200, Body(Anemos), "\"v1\"", null)));
        Run(feed, 0, Anemos);
        Assert.Equal(CoverageFeedState.Fresh, feed.State);
        var first = feed.Snapshot;
        Assert.NotNull(first);
        Assert.EndsWith("coverage-anemos.json", fetcher.Requests[0].Url);
        Assert.Null(fetcher.Requests[0].ETag);
        Assert.True(store.Files.ContainsKey("anemos"));

        // Not again before the first early check.
        feed.Tick(44_999, Anemos);
        Assert.Single(fetcher.Requests);

        fetcher.Answers.Enqueue(() => Task.FromResult(new CoverageResponse(304, null, "\"v1\"", null)));
        Run(feed, CoverageFeed.PollMs + CoverageFeed.PollJitterMs + 1, Anemos);
        Assert.Equal(2, fetcher.Requests.Count);
        Assert.Equal("\"v1\"", fetcher.Requests[1].ETag);
        Assert.Same(first, feed.Snapshot);
        Assert.Equal(CoverageFeedState.Fresh, feed.State);
    }

    [Fact]
    public void ACorruptOrWrongZoneAnswerKeepsTheLastGoodSnapshot()
    {
        var fetcher = new FakeFetcher();
        var feed = new CoverageFeed(fetcher, null);
        fetcher.Answers.Enqueue(() => Task.FromResult(new CoverageResponse(200, Body(Anemos), "\"v1\"", null)));
        Run(feed, 0, Anemos);
        var good = feed.Snapshot;

        fetcher.Answers.Enqueue(() => Task.FromResult(new CoverageResponse(200, Encoding.UTF8.GetBytes("{broken"), "\"v2\"", null)));
        Run(feed, 200_000, Anemos);
        Assert.Same(good, feed.Snapshot);
        Assert.Equal(CoverageFeedState.OfflineCached, feed.State);
        Assert.Equal("not JSON", feed.LastError);

        fetcher.Answers.Enqueue(() => Task.FromResult(new CoverageResponse(200, Body(Pagos), "\"v3\"", null)));
        Run(feed, 400_000, Anemos);
        Assert.Same(good, feed.Snapshot);
        Assert.Equal("wrong zone", feed.LastError);
    }

    [Fact]
    public void OfflineWithoutACacheIsUnavailableAndWithACacheShowsIt()
    {
        var fetcher = new FakeFetcher();
        var feed = new CoverageFeed(fetcher, new MemoryStore());
        fetcher.Answers.Enqueue(() => throw new HttpRequestException("offline"));
        Run(feed, 0, Anemos);
        Assert.Null(feed.Snapshot);
        Assert.Equal(CoverageFeedState.Unavailable, feed.State);

        var store = new MemoryStore();
        store.Save("anemos", Body(Anemos, "cached"), "\"old\"", null);
        var cached = new CoverageFeed(fetcher, store);
        fetcher.Answers.Enqueue(() => Task.FromResult(new CoverageResponse(0, null, null, null)));
        cached.Tick(0, Anemos);
        Assert.Null(cached.Snapshot);
        Assert.True(cached.WaitForCompletion(5000));
        cached.Tick(1, Anemos);
        Assert.NotNull(cached.Snapshot); // published before the conditional response
        Assert.True(cached.WaitForCompletion(5000));
        cached.Tick(2, Anemos);
        Assert.Equal(CoverageFeedState.OfflineCached, cached.State);
        Assert.True(cached.Snapshot!.ByKey.ContainsKey("cached"));
        Assert.Equal("\"old\"", fetcher.Requests[^1].ETag);
    }

    [Fact]
    public async Task ALateAnswerForThePreviousZoneIsDropped()
    {
        var fetcher = new FakeFetcher();
        var feed = new CoverageFeed(fetcher, null);
        var late = new TaskCompletionSource<CoverageResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        // Busy means scheduled. Wait for the first worker to take its fake answer before switching zones.
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fetcher.Answers.Enqueue(() =>
        {
            started.SetResult();
            return late.Task;
        });
        feed.Tick(0, Anemos);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(feed.Busy);

        // Zone change to Pagos: the Anemos request is cancelled and its answer, arriving late, is ignored.
        fetcher.Answers.Enqueue(() => Task.FromResult(new CoverageResponse(200, Body(Pagos, "pagos"), "\"p\"", null)));
        feed.Tick(100, Pagos);
        Assert.True(feed.WaitForCompletion(5000));
        late.SetResult(new CoverageResponse(200, Body(Anemos, "anemos"), "\"a\"", null));
        await Task.Delay(50);
        feed.Tick(200, Pagos);
        Assert.NotNull(feed.Snapshot);
        Assert.Equal(Pagos, feed.Snapshot!.Territory);
        Assert.True(feed.Snapshot.ByKey.ContainsKey("pagos"));
    }

    [Fact]
    public void DisablingCancelsAndForgets()
    {
        var fetcher = new FakeFetcher();
        var feed = new CoverageFeed(fetcher, null);
        var pending = new TaskCompletionSource<CoverageResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        fetcher.Answers.Enqueue(() => pending.Task);
        feed.Tick(0, Anemos);
        feed.Stop();
        pending.SetResult(new CoverageResponse(200, Body(Anemos), "\"a\"", null));
        Thread.Sleep(50);
        Assert.Null(feed.Snapshot);
        Assert.Equal(CoverageFeedState.Idle, feed.State);
        Assert.False(feed.Busy);
    }

    [Theory]
    [InlineData(ForayZones.BozjanSouthernFront, "bozja")]
    [InlineData(ForayZones.Zadnor, "zadnor")]
    [InlineData(ForayZones.SouthHorn, "southhorn")]
    [InlineData(ForayZones.NorthHorn, "northhorn")]
    public void MissingCataloguePollsSlowlyAndRecovers(uint zone, string slug)
    {
        var fetcher = new FakeFetcher();
        var store = new MemoryStore();
        var feed = new CoverageFeed(fetcher, store);
        Assert.Equal(slug, CoverageFeed.ZoneName(zone));
        fetcher.Answers.Enqueue(() => Task.FromResult(new CoverageResponse(404, null, null, null)));
        Run(feed, 0, zone);
        Assert.EndsWith("coverage-" + slug + ".json", Assert.Single(fetcher.Requests).Url);
        Assert.Equal(CoverageFeedState.NoCatalogue, feed.State);
        Assert.Null(feed.Snapshot);
        Assert.True(LiveFieldMarkers.Applies(zone, feed.SnapshotForOverlay(2)));
        Assert.Empty(feed.LastError);
        feed.Tick(CoverageFeed.EarlyMs[0] - 1, zone);
        Assert.Equal(1, feed.RequestsStarted);
        fetcher.Answers.Enqueue(() => Task.FromResult(new CoverageResponse(200, Body(zone), null, null)));
        const long nextPoll = CoverageFeed.PollMs + CoverageFeed.PollJitterMs + 1;
        Run(feed, nextPoll, zone);
        Assert.Equal(CoverageFeedState.Fresh, feed.State);
        Assert.Single(feed.Snapshot!.Points);
        Assert.False(LiveFieldMarkers.Applies(zone, feed.SnapshotForOverlay(nextPoll + 1)));
        Assert.True(store.Files.ContainsKey(slug));
        fetcher.Answers.Enqueue(() => Task.FromResult(new CoverageResponse(404, null, null, null)));
        const long late = nextPoll + CoverageFeed.HornKeepMs + 10;
        Run(feed, late, zone);
        Assert.Equal(CoverageFeedState.OfflineCached, feed.State);
        Assert.Single(feed.Snapshot.Points);
        Assert.Equal(ForayZones.IsOccultCrescent(zone), LiveFieldMarkers.Applies(zone, feed.SnapshotForOverlay(late + 1)));
        Assert.Empty(feed.LastError);
    }

    [Theory]
    [InlineData(0u)]
    [InlineData(ForayZones.DelubrumReginae)]
    [InlineData(ForayZones.DelubrumReginaeSavage)]
    public void UnsupportedZonesStartNoRequest(uint territory)
    {
        var fetcher = new FakeFetcher();
        var feed = new CoverageFeed(fetcher, null);
        for (long t = 0; t < 10 * CoverageFeed.PollMs; t += 500)
            feed.Tick(t, territory);
        Assert.Equal(0, feed.RequestsStarted);
        Assert.Empty(fetcher.Requests);
    }

    [Fact]
    public void AnUntickedFeedNeverRequests()
    {
        // The overlay off: the service creates no feed and runs no tick, so nothing is requested.
        var fetcher = new FakeFetcher();
        _ = new CoverageFeed(fetcher, null);
        Assert.Empty(fetcher.Requests);
    }

    /// <summary>The clock at which each request goes out, on the overlay's 500 ms tick. Zones: territory from that time on.</summary>
    private static List<long> RequestTimes(CoverageFeed feed, long untilMs, params (long From, uint Territory)[] zones)
    {
        var times = new List<long>();
        for (long t = 0; t <= untilMs; t += 500)
        {
            var before = feed.RequestsStarted;
            feed.Tick(t, zones.Last(z => z.From <= t).Territory);
            Assert.True(!feed.Busy || feed.WaitForCompletion(5000));
            if (feed.RequestsStarted > before)
                times.Add(t);
        }

        return times;
    }

    private static void Answer(FakeFetcher fetcher, int count, Func<CoverageResponse> answer)
    {
        for (var i = 0; i < count; i++)
            fetcher.Answers.Enqueue(() => Task.FromResult(answer()));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AZoneIsCheckedAtOnceThenAt45And90SecondsThenEveryThreeMinutes(bool withStore)
    {
        var fetcher = new FakeFetcher();
        var feed = new CoverageFeed(fetcher, withStore ? new MemoryStore() : null);
        Answer(fetcher, 1, () => new CoverageResponse(200, Body(Anemos), "\"v1\"", null));
        Answer(fetcher, 20, () => new CoverageResponse(304, null, "\"v1\"", null));
        var times = RequestTimes(feed, 700_000, (0, Anemos));

        // With the kept file one tick goes to looking into it.
        Assert.Equal(withStore ? 500 : 0, times[0]);
        Assert.Equal([45_000, 90_000], times.Skip(1).Take(2));
        Assert.True(times.Count >= 5);
        for (var i = 3; i < times.Count; i++)
            Assert.InRange(times[i] - times[i - 1], CoverageFeed.PollMs, CoverageFeed.PollMs + CoverageFeed.PollJitterMs + 1000);
        // Every check after the first can be answered with "not modified".
        Assert.Null(fetcher.Requests[0].ETag);
        Assert.All(fetcher.Requests.Skip(1), request => Assert.Equal("\"v1\"", request.ETag));
        Assert.Equal(CoverageFeedState.Fresh, feed.State);
    }

    [Fact]
    public void EveryZoneChangeStartsTheEarlyChecksAgain()
    {
        var fetcher = new FakeFetcher();
        var feed = new CoverageFeed(fetcher, new MemoryStore());
        Answer(fetcher, 1, () => new CoverageResponse(200, Body(Anemos), "\"a\"", null));
        Answer(fetcher, 2, () => new CoverageResponse(200, Body(Pagos), "\"p\"", null));
        Answer(fetcher, 1, () => new CoverageResponse(200, Body(Pagos), "\"p\"", null));
        Answer(fetcher, 3, () => new CoverageResponse(304, null, "\"a\"", null));
        // Leaves after 20 seconds, stays 100 seconds in Pagos, comes back.
        var times = RequestTimes(feed, 215_000, (0, Anemos), (20_000, Pagos), (120_000, Anemos));
        Assert.Equal([500, 20_500, 65_000, 110_000, 120_500, 165_000, 210_000], times);
        Assert.Equal("\"a\"", fetcher.Requests[4].ETag); // Back in Anemos: the kept file is asked for by its tag.
        Assert.Equal(Anemos, feed.Snapshot!.Territory);
    }

    [Fact]
    public void ANewFileOfAQuietZoneIsThereAfter45Seconds()
    {
        var fetcher = new FakeFetcher();
        var feed = new CoverageFeed(fetcher, new MemoryStore());
        Answer(fetcher, 1, () => new CoverageResponse(200, Body(Anemos, "old"), "\"v1\"", null));
        Answer(fetcher, 1, () => new CoverageResponse(200, Body(Anemos, "new"), "\"v2\"", null));
        RequestTimes(feed, 45_500, (0, Anemos));
        Assert.True(feed.Snapshot!.ByKey.ContainsKey("new"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheDotsOfAHornNeverBlinkWhileTheChecksWork(bool everySecondFails)
    {
        var fetcher = new FakeFetcher();
        var feed = new CoverageFeed(fetcher, new MemoryStore());
        Answer(fetcher, 1, () => new CoverageResponse(200, Body(ForayZones.NorthHorn, "1"), "\"v1\"", null));
        for (var i = 0; i < 400; i++)
            Answer(fetcher, 1, everySecondFails && i % 2 == 0 ? () => new CoverageResponse(503, null, null, null)
                : () => new CoverageResponse(304, null, "\"v1\"", null));
        for (long t = 0; t <= 8 * 3_600_000; t += 500) // A long evening: the wait differs each time.
        {
            feed.Tick(t, ForayZones.NorthHorn);
            Assert.True(!feed.Busy || feed.WaitForCompletion(5000));
            if (t >= 1000)
                Assert.True(feed.SnapshotForOverlay(t) != null, $"gone at {t}");
        }
    }

    [Theory]
    [InlineData(Anemos)]
    [InlineData(ForayZones.NorthHorn)]
    public void FailedEarlyChecksKeepTheDots(uint zone)
    {
        var fetcher = new FakeFetcher();
        var feed = new CoverageFeed(fetcher, new MemoryStore());
        Answer(fetcher, 1, () => new CoverageResponse(200, Body(zone, "1"), "\"v1\"", null));
        for (long t = 0; t <= 180_000; t += 500) // From 45 seconds on every check fails.
        {
            feed.Tick(t, zone);
            Assert.True(!feed.Busy || feed.WaitForCompletion(5000));
            if (t >= 1000)
                Assert.True(feed.SnapshotForOverlay(t)?.ByKey.ContainsKey("1"), $"gone at {t}");
        }

        Assert.Equal(CoverageFeedState.OfflineCached, feed.State);
        Assert.InRange(feed.RequestsStarted, 4, 7); // The first, then the early checks and retries that back off.
        Answer(fetcher, 1, () => new CoverageResponse(304, null, "\"v1\"", null));
        Run(feed, 500_000, zone);
        Assert.Equal(CoverageFeedState.Fresh, feed.State);
        Assert.Equal("\"v1\"", fetcher.Requests[^1].ETag);
    }

    [Fact]
    public void FailuresBackOff()
    {
        var fetcher = new FakeFetcher();
        var feed = new CoverageFeed(fetcher, null);
        Run(feed, 0, Anemos); // offline (no answer queued)
        feed.Tick(5_000, Anemos);
        Assert.Single(fetcher.Requests);
        Run(feed, 15_002, Anemos);
        Assert.Equal(2, fetcher.Requests.Count);
        feed.Tick(15_002 + 20_000, Anemos); // second retry waits 30 s
        Assert.Equal(2, fetcher.Requests.Count);
    }
}
