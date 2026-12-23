using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

public class TouchTests
{
    private static Observation Kill(DamageTotals? totals, byte? defeatBy = null) => DamageRecords.Apply(
        new Observation { Kind = ObservationKind.SelfDefeat, DefeatBy = defeatBy }, totals, 0);

    private static JsonElement KillRow(uint territory, DamageTotals totals, byte defeatBy = 2) =>
        JsonSerializer.SerializeToElement(DamageRecords.Apply(new Observation
        {
            Kind = ObservationKind.SelfDefeat, TerritoryId = territory, DefeatBy = defeatBy,
            EnemyMatch = (byte)EnemyMatch.ActorDeath, EnemyTrackId = new Guid(1, 0, 0, new byte[8])
        }, totals, 0), ObservationJson.Options);

    [Theory]
    [InlineData(ForayZones.BozjanSouthernFront)]
    [InlineData(ForayZones.Zadnor)]
    public void UnresolvedZeroDamageAfterPartyDamageLeavesBozjaKillUnknown(uint zone)
    {
        var damage = new DamageAccumulator();
        damage.Hit(100, DamageSide.Party, 80, 100, true, 1);
        damage.Hit(100, DamageSide.Unknown, 0, 100, false, 2);
        damage.Hit(100, DamageSide.Own, 20, 100, false, 3);
        var totals = damage.Find(100)!.Value.AtDeath(DamageSide.Own, null);
        var row = KillRow(zone, totals);
        Assert.Equal(13, row.GetProperty("kind").GetInt32());
        Assert.Equal(2, row.GetProperty("firstTouch").GetInt32());
        Assert.Equal(0, row.GetProperty("dmgUnknown").GetInt32());
        Assert.False(row.TryGetProperty("outsiderTouched", out _));
        Assert.False(row.TryGetProperty("unresolvedTouch", out _));
        Assert.False(row.TryGetProperty("captureRevision", out _));
        Assert.False(KillRow(ForayZones.EurekaPagos, totals).GetProperty("outsiderTouched").GetBoolean());
        Assert.False(KillRow(ForayZones.DelubrumReginae, totals).GetProperty("outsiderTouched").GetBoolean());
    }

    [Fact]
    public void BozjaIgnoresKnownNpcActionsButCountsOutsiderProvoke()
    {
        var damage = new DamageAccumulator();
        damage.Hit(100, DamageSide.Party, 100, 100, true, 1);
        damage.Hit(100, DamageSide.Own, 0, 100, false, 2);
        JsonElement Row() => KillRow(ForayZones.Zadnor, damage.Find(100)!.Value);
        Assert.False(Row().GetProperty("outsiderTouched").GetBoolean());
        damage.Hit(100, DamageSide.Other, 0, 100, false, 3, touch: DamageSide.Npc);
        Assert.False(Row().GetProperty("outsiderTouched").GetBoolean());
        damage.Hit(100, DamageSide.Other, 5, 100, false, 4, touch: DamageSide.Npc);
        Assert.False(Row().GetProperty("outsiderTouched").GetBoolean());
        Assert.Equal(5, Row().GetProperty("dmgOther").GetInt32());
        Assert.True(KillRow(ForayZones.EurekaPagos, damage.Find(100)!.Value).GetProperty("outsiderTouched").GetBoolean());
        damage.Hit(100, DamageSide.Other, 0, 100, false, 5);
        Assert.True(Row().GetProperty("outsiderTouched").GetBoolean());
        Assert.Equal(1, Row().GetProperty("outsiderActions").GetInt32());
    }

    [Fact]
    public void OnlyAnIdentifiedDeathCanSupplyFieldTouchEvidence()
    {
        var damage = new DamageAccumulator();
        damage.Hit(100, DamageSide.Party, 100, 100, true, 1);
        var kill = new Observation { Kind = ObservationKind.SelfDefeat, TerritoryId = ForayZones.Zadnor,
            EnemyMatch = (byte)EnemyMatch.ActorDeath, EnemyTrackId = new Guid(1, 0, 0, new byte[8]) };
        var loot = kill with { Kind = ObservationKind.Loot };
        var totals = damage.Find(100)!.Value.AtDeath(DamageSide.Npc, null);
        Assert.False(DamageRecords.Apply(kill, totals, 0).OutsiderTouched);
        Assert.Null(DamageRecords.Apply(loot, totals, 0).OutsiderTouched);

        damage.Hit(100, DamageSide.Unknown, 0, 100, false, 2);
        Assert.Null(DamageRecords.Apply(kill, damage.Find(100), 0).OutsiderTouched);
        Assert.Null(DamageRecords.Apply(loot, damage.Find(100), 0).OutsiderTouched);
        damage.Drop(100);
        damage.Hit(100, DamageSide.Party, 100, 100, true, 3);
        Assert.False(DamageRecords.Apply(kill, damage.Find(100), 0).OutsiderTouched);
    }

    [Fact]
    public void AnyUnresolvedBozjaAttributionOverridesEvenPositiveEvidence()
    {
        var damage = new DamageAccumulator();
        damage.Hit(100, DamageSide.Party, 80, 100, true, 1);
        var party = damage.Find(100)!.Value;
        const uint zone = ForayZones.BozjanSouthernFront;
        Assert.False(KillRow(zone, party.AtDeath(DamageSide.Unknown, null)).TryGetProperty("outsiderTouched", out _));
        Assert.False(KillRow(zone, party.AtDeath(DamageSide.Party, DamageSide.Unknown)).TryGetProperty("outsiderTouched", out _));
        Assert.True(KillRow(zone, party.AtDeath(DamageSide.Party, DamageSide.Other)).GetProperty("outsiderTouched").GetBoolean());
        damage.Hit(100, DamageSide.Other, 0, 100, false, 2);
        damage.Hit(100, DamageSide.Unknown, 5, 100, false, 3);
        var totals = damage.Find(100)!.Value;
        Assert.False(KillRow(zone, totals, 3).TryGetProperty("outsiderTouched", out _));
        Assert.True(KillRow(ForayZones.EurekaPagos, totals, 3).GetProperty("outsiderTouched").GetBoolean());
    }

    [Fact]
    public void MissingFirstActionCannotEstablishNoOutsider()
    {
        var totals = new DamageTotals(50, 0, 0, 0, 100, false);
        Assert.False(KillRow(ForayZones.Zadnor, totals).TryGetProperty("outsiderTouched", out _));
        Assert.False(KillRow(ForayZones.Zadnor, totals with { FirstHit = true })
            .TryGetProperty("outsiderTouched", out _));
        Assert.True(KillRow(ForayZones.Zadnor, totals with { OutsiderActions = 1 })
            .GetProperty("outsiderTouched").GetBoolean());
    }

    [Fact]
    public void FieldSyncKeepsPositiveEvidenceAndLeavesMissedPromptsUnknown()
    {
        var window = new SyncWindow();
        Assert.Null(window.FieldAt(10, false));
        Assert.Equal((byte)1, window.FieldAt(10, true));
        window.Note(SyncWindow.SyncedRow, 11, true);
        Assert.Null(window.FieldAt(12, false));
        window.Note(SyncWindow.PromptRow, 13, true);
        Assert.Equal((byte)1, window.FieldAt(14, false));
        Assert.Null(window.FieldAt(60014, false));
    }

    [Fact]
    public void ZeroDamageOutsiderFirstTouchFlagsTheKill()
    {
        // The 6 Dec kill 3 shape: an outsider Provoke (0 damage) first, then own damage only.
        var damage = new DamageAccumulator();
        damage.Hit(100, DamageSide.Other, 0, 133008, true, 10);
        damage.Hit(100, DamageSide.Own, 159756, 133008, false, 11);
        var record = Kill(damage.Find(100));
        Assert.True(record.OutsiderTouched);
        Assert.Equal((byte)3, record.FirstTouch);
        Assert.Equal(1, record.OutsiderActions);
        Assert.Equal(0, record.DmgOther);
        Assert.Equal(159756, record.DmgOwn);
    }

    [Fact]
    public void OwnAndPartyActionsNeverFlagEvenWithZeroDamage()
    {
        var damage = new DamageAccumulator();
        damage.Hit(100, DamageSide.Own, 0, 1000, true, 1);
        damage.Hit(100, DamageSide.Party, 0, 1000, false, 2);
        damage.Hit(100, DamageSide.Party, 500, 1000, false, 3);
        damage.Hit(100, DamageSide.Own, 700, 1000, false, 4);
        var record = Kill(damage.Find(100));
        Assert.False(record.OutsiderTouched);
        Assert.Equal((byte)1, record.FirstTouch);
        Assert.Equal(0, record.OutsiderActions);
    }

    [Theory]
    [InlineData(1, 1)] [InlineData(2, 2)] [InlineData(3, 3)] [InlineData(4, 0)]
    public void FirstTouchIsTheSideOfTheFirstActionSeen(byte first, byte expected)
    {
        var damage = new DamageAccumulator();
        damage.Hit(100, (DamageSide)first, 0, 1000, true, 1);
        damage.Hit(100, DamageSide.Own, 10, 1000, false, 2);
        damage.Hit(100, DamageSide.Other, 10, 1000, false, 3);
        Assert.Equal(expected, damage.Find(100)!.Value.FirstTouch);
    }

    [Fact]
    public void AnActionCountsOnceAcrossItsZeroAndDamageGroups()
    {
        var damage = new DamageAccumulator();
        damage.Hit(100, DamageSide.Other, 0, 1000, true, 5);
        damage.Hit(100, DamageSide.Other, 40, 1000, false, 5);
        damage.Hit(100, DamageSide.Other, 40, 1000, false, 5);
        var t = damage.Find(100)!.Value;
        Assert.Equal(1, t.OutsiderActions);
        Assert.Equal(40, t.Other);
        Assert.Equal(1, t.Touches);
    }

    [Fact]
    public void AnEnemySourceIsDamageOtherButNeverAnOutsiderAction()
    {
        var damage = new DamageAccumulator();
        damage.Hit(100, DamageSide.Own, 10, 1000, true, 1);
        damage.Hit(100, DamageSide.Other, 0, 1000, false, 2, touch: DamageSide.Npc);
        var t = damage.Find(100)!.Value;
        Assert.Equal(0, t.OutsiderActions);
        Assert.False(t.OutsiderTouched);
    }

    [Fact]
    public void AnOutsiderPetOrChocoboActionCountsThroughItsOwner()
    {
        // Side resolution walks the owner chain, so a pet of an outsider arrives here as Other.
        var side = DamageAccumulator.Classify(source: 0x40001111, owner: 0x10002222, resolved: true, player: 1, party: [2u]);
        Assert.Equal(DamageSide.Other, side);
        var damage = new DamageAccumulator();
        damage.Hit(100, side, 0, 1000, true, 1);
        Assert.Equal(1, damage.Find(100)!.Value.OutsiderActions);
    }

    [Fact]
    public void ClaimByAnOutsiderFlagsTheKill()
    {
        var damage = new DamageAccumulator();
        damage.Hit(100, DamageSide.Own, 100, 100, true, 1);
        var t = damage.Find(100)!.Value with { ClaimOutsider = true };
        var record = Kill(t);
        Assert.True(record.OutsiderTouched);
        Assert.Equal(0, record.OutsiderActions);
        Assert.False(Kill(damage.Find(100)).OutsiderTouched);
    }

    [Fact]
    public void DefeatCategoryThreeStillFlagsWithoutAnyTotals()
    {
        var record = DamageRecords.Apply(new Observation { Kind = ObservationKind.SelfDefeat, DefeatBy = 3 }, null, 0);
        Assert.True(record.OutsiderTouched);
        Assert.Null(record.FirstTouch);
        Assert.Null(record.OutsiderActions);
    }

    [Fact]
    public void TheCombatTagIsNotTheOnlyEvidence()
    {
        // Kill 3: the claim read at death can be the player's; the Provoke still flags the kill.
        var damage = new DamageAccumulator();
        damage.Hit(100, DamageSide.Other, 0, 100, true, 1);
        damage.Hit(100, DamageSide.Own, 100, 100, false, 2);
        var t = damage.Find(100)!.Value with { ClaimOutsider = false };
        Assert.True(Kill(t).OutsiderTouched);
    }

    [Fact]
    public void SyncWindowCoversTheSyncedStatePromptAndLiveState()
    {
        var w = new SyncWindow();
        Assert.Equal((byte)0, w.At(1_000_000, null));
        Assert.Equal((byte)1, w.At(1_000_000, true));
        w.Note(SyncWindow.PromptRow, 2_000_000, inParty: false);
        Assert.Equal((byte)0, w.At(2_010_000, false));
        w.Note(SyncWindow.PromptRow, 2_000_000, inParty: true);
        Assert.Equal((byte)1, w.At(2_059_999, false));
        Assert.Equal((byte)0, w.At(2_060_001, false));
        Assert.Equal((byte)0, w.At(1_999_999, false));
        w.Note(SyncWindow.SyncedRow, 3_000_000, true);
        Assert.Equal((byte)1, w.At(3_500_000, null));
        w.Note(SyncWindow.UnsyncedRow, 4_000_000, true);
        Assert.Equal((byte)1, w.At(3_999_999, null));
        Assert.Equal((byte)0, w.At(4_000_000, null));
        for (var i = 0; i < 200; i++) w.Note(SyncWindow.PromptRow, 5_000_000 + i, true);
        Assert.Equal((byte)1, w.At(5_000_300, false));
        w.Reset();
        Assert.Equal((byte)0, w.At(5_000_300, false));
        Assert.False(SyncWindow.IsSyncRow(9067));
        Assert.True(SyncWindow.IsSyncRow(2070));
    }

    [Fact]
    public void LiveNotSyncedEndsARowWindowThatMissedItsRow619()
    {
        // Outside Eureka only (job 0022L-2). In Eureka the live state always reads synced (the zone's own level sync), so it is
        // ignored there and this rule never applies; the zone id here is only the window key.
        var w = new SyncWindow();
        w.Zone(732);
        w.Note(SyncWindow.SyncedRow, 1_000_000, true);
        Assert.Equal((byte)1, w.At(1_500_000, null));
        Assert.Equal((byte)0, w.At(1_500_000, false));
        Assert.Equal((byte)1, w.At(1_500_000, true));
    }

    [Fact]
    public void Row619AndAZoneChangeEndTheWindow()
    {
        var w = new SyncWindow();
        w.Zone(732);
        w.Note(SyncWindow.SyncedRow, 1_000_000, true);
        w.Note(SyncWindow.UnsyncedRow, 2_000_000, true);
        Assert.Equal((byte)0, w.At(2_500_000, null));
        w.Note(SyncWindow.SyncedRow, 3_000_000, true);
        Assert.Equal((byte)1, w.At(3_500_000, null));
        w.Zone(732);
        Assert.Equal((byte)1, w.At(3_500_000, null));
        w.Zone(763);
        Assert.Equal((byte)0, w.At(3_500_000, null));
        w.Note(SyncWindow.PromptRow, 4_000_000, true);
        w.Zone(732);
        Assert.Equal((byte)0, w.At(4_010_000, false));
    }

    [Fact]
    public void ThePromptWindowStillWorksWhenLiveReadsNotSynced()
    {
        var w = new SyncWindow();
        w.Zone(732);
        w.Note(SyncWindow.PromptRow, 1_000_000, true);
        Assert.Equal((byte)1, w.At(1_030_000, false));
        Assert.Equal((byte)0, w.At(1_070_000, false));
    }

    [Fact]
    public void EurekaPatternGivesOneOnlyInsideRowWindows()
    {
        // 6 Dec Anemos shape: rows 2070/618 at fate starts and 619 at the end. In Eureka the live state reads true all the
        // time (the zone's own job level sync), so it is ignored; only the rows decide.
        var w = new SyncWindow();
        w.Zone(732);
        long t0 = 1_796_589_556_000;
        w.Note(SyncWindow.PromptRow, t0, true);
        w.Note(SyncWindow.SyncedRow, t0 + 700, true);
        w.Note(SyncWindow.UnsyncedRow, t0 + 3_700_000, true);
        w.Note(SyncWindow.PromptRow, t0 + 4_400_000, true);
        w.Note(SyncWindow.SyncedRow, t0 + 4_400_200, true);
        w.Note(SyncWindow.UnsyncedRow, t0 + 4_403_000, true);
        int ones = 0, total = 0;
        for (long t = t0 + 3_800_000; t < t0 + 4_300_000; t += 20_000)
        {
            total++;
            if (w.At(t, true, inEureka: true) == 1) ones++;
        }
        Assert.Equal(0, ones);
        Assert.True(total > 0);
        Assert.Equal((byte)1, w.At(t0 + 1_000_000, true, inEureka: true));
        Assert.Equal((byte)1, w.At(t0 + 4_402_000, false, inEureka: true));
    }

    // ---- Observer log replay (env gated; reads decompressed observer-*.log files, never config) ----
    // XIVFORAYS_TOUCH_DIR: folder with observer-*.log; XIVFORAYS_TOUCH_CSV: the 1842X classified csv; XIVFORAYS_TOUCH_OUT: tsv out.
    private static readonly Regex Kv = new(@"(\w+)=(\S*)", RegexOptions.Compiled);
    private static string[] SplitCsv(string line)
    {
        var fields = new List<string>(); var sb = new System.Text.StringBuilder(); var quoted = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (quoted) { if (c == '"') { if (i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; } else quoted = false; } else sb.Append(c); }
            else if (c == '"') quoted = true;
            else if (c == ',') { fields.Add(sb.ToString()); sb.Clear(); }
            else sb.Append(c);
        }
        fields.Add(sb.ToString());
        return fields.ToArray();
    }
    private sealed record Hit(long Wall, long Src, string Action, string Effects);

    [Fact]
    public void ObserverTouchReplay()
    {
        var dir = Environment.GetEnvironmentVariable("XIVFORAYS_TOUCH_DIR");
        var csv = Environment.GetEnvironmentVariable("XIVFORAYS_TOUCH_CSV");
        var outPath = Environment.GetEnvironmentVariable("XIVFORAYS_TOUCH_OUT");
        if (string.IsNullOrEmpty(dir) || string.IsNullOrEmpty(csv) || string.IsNullOrEmpty(outPath)) return;
        File.WriteAllLines(outPath, Replay(dir, csv));
    }

    [Fact]
    public void SyntheticFixtureKillThreeIsTouchedAndKillsOneAndTwoAreNot()
    {
        // Synthetic and trimmed: invented ids only, no names. Self is 16, solo. Kill 3 opens with an outsider (id 500) zero-damage action.
        var dir = Path.Combine(Path.GetTempPath(), "touch-fixture-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllLines(Path.Combine(dir, "observer-fixture.log"),
            [
                "hook=fx wall=1000 src=16 n=1 t0=1001 action=a e0=3:1000",
                "hook=ac wall=1100 cat=6 ent=1001",
                "cat=109 a2=2147483664 ent=16 wall=1200",
                "hook=fx wall=2000 src=16 n=1 t0=1002 action=a e0=3:1000",
                "hook=ac wall=2100 cat=6 ent=1002",
                "cat=109 a2=2147483664 ent=16 wall=2200",
                "hook=fx wall=3000 src=500 n=1 t0=1003 action=p e0=0:0",
                "hook=fx wall=3010 src=16 n=1 t0=1003 action=a e0=3:1000",
                "hook=ac wall=3100 cat=6 ent=1003",
                "cat=109 a2=2147483664 ent=16 wall=3200",
            ]);
            var csv = Path.Combine(dir, "kills.csv");
            File.WriteAllLines(csv,
            [
                "file,obj,wall,party_size,cls",
                "observer-fixture.log,1001,1200,1,x",
                "observer-fixture.log,1002,2200,1,x",
                "observer-fixture.log,1003,3200,1,x",
            ]);
            var rows = Replay(dir, csv).Skip(1).Select(l => l.Split('	')).ToDictionary(c => c[2]);
            Assert.Equal("False", rows["1001"][5]);
            Assert.Equal("False", rows["1002"][5]);
            Assert.Equal("True", rows["1003"][5]);
            Assert.Equal("3", rows["1003"][6]);
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    private static List<string> Replay(string dir, string csv)
    {
        var lines = File.ReadAllLines(csv);
        var head = SplitCsv(lines[0]);
        int Col(string n) => Array.IndexOf(head, n);
        var rows = lines.Skip(1).Select(SplitCsv).Where(c => c.Length == head.Length).ToList();
        var output = new List<string> { "file\twall\tobj\tcls\tpartySize\toutsiderTouched\tfirstTouch\toutsiderActions\tdmgOwn\tdmgParty\tdmgOther\tzeroDamageOutsider" };
        foreach (var group in rows.GroupBy(r => r[Col("file")]))
        {
            var path = Path.Combine(dir, group.Key);
            if (!File.Exists(path)) continue;
            var hits = new Dictionary<long, List<Hit>>();
            var deaths = new Dictionary<long, List<long>>();
            foreach (var line in File.ReadLines(path))
            {
                if (!line.Contains("hook=fx", StringComparison.Ordinal) && !line.Contains("cat=6 ", StringComparison.Ordinal)) continue;
                var d = Kv.Matches(line).GroupBy(m => m.Groups[1].Value).ToDictionary(g => g.Key, g => g.First().Groups[2].Value);
                if (!d.TryGetValue("hook", out var hook) || !long.TryParse(d.GetValueOrDefault("wall"), out var wall)) continue;
                if (hook == "fx")
                {
                    var src = long.Parse(d["src"]); var n = int.Parse(d["n"]);
                    for (var i = 0; i < n; i++)
                        if (d.TryGetValue("t" + i, out var t))
                        {
                            var id = long.Parse(t);
                            if (!hits.TryGetValue(id, out var list)) hits[id] = list = [];
                            list.Add(new Hit(wall, src, d.GetValueOrDefault("action", ""), d.GetValueOrDefault("e" + i, "")));
                        }
                }
                else if (hook == "ac" && d.GetValueOrDefault("cat") == "6")
                {
                    var ent = long.Parse(d["ent"]);
                    if (!deaths.TryGetValue(ent, out var list)) deaths[ent] = list = [];
                    list.Add(wall);
                }
            }
            // Self id: the 109 EXP packet entity, kept per kill row from the log lines is not in the csv; read it once.
            var selfByWall = new Dictionary<long, long>();
            foreach (var line in File.ReadLines(path))
            {
                if (!line.Contains("cat=109 ", StringComparison.Ordinal) || !line.Contains("a2=2147483664", StringComparison.Ordinal)) continue;
                var d = Kv.Matches(line).GroupBy(m => m.Groups[1].Value).ToDictionary(g => g.Key, g => g.First().Groups[2].Value);
                selfByWall[long.Parse(d["wall"])] = long.Parse(d["ent"]);
            }
            foreach (var r in group)
            {
                if (!long.TryParse(r[Col("obj")], out var obj) || !long.TryParse(r[Col("wall")], out var expWall)) continue;
                if (!selfByWall.TryGetValue(expWall, out var self)) continue;
                var partySize = int.Parse(r[Col("party_size")], CultureInfo.InvariantCulture);
                var deathWall = deaths.GetValueOrDefault(obj)?.Cast<long?>().LastOrDefault(w => w <= expWall + 50 && expWall - w <= 15000)
                    ?? (hits.TryGetValue(obj, out var all) ? all.Where(h => h.Wall <= expWall).Max(h => h.Wall) : expWall);
                // Party members: the (partySize - 1) other players with the most hits in the 120 s before the kill.
                var counts = new Dictionary<long, int>();
                foreach (var list in hits.Values)
                    foreach (var h in list)
                        if (h.Src != self && h.Src < 0x40000000 && h.Src != 0 && deathWall - h.Wall is >= 0 and <= 120000)
                            counts[h.Src] = counts.GetValueOrDefault(h.Src) + 1;
                var party = counts.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key).Take(Math.Max(0, partySize - 1)).Select(kv => (uint)kv.Key).ToArray();
                var accumulator = new DamageAccumulator();
                uint sequence = 1;
                var zeroOutsider = false;
                foreach (var h in hits.GetValueOrDefault(obj) ?? [])
                {
                    if (h.Wall > deathWall + 50) continue;
                    // Pets and NPC sources cannot be resolved from the log (no owner column): unknown, neither damage side nor touch.
                    var side = h.Src >= 0x40000000 || h.Src == 0 ? DamageSide.Unknown :
                        DamageAccumulator.Classify((uint)h.Src, 0, true, (uint)self, party);
                    uint amount = 0;
                    foreach (var part in h.Effects.Split(','))
                    {
                        var p = part.Split(':');
                        if (p.Length == 2 && byte.TryParse(p[0], out var type) && uint.TryParse(p[1], out var value))
                            amount += DamageAccumulator.Decode(type, (ushort)Math.Min(value, 0xFFFF));
                    }
                    if (side == DamageSide.Other && amount == 0) zeroOutsider = true;
                    accumulator.Hit((uint)obj, side, amount, 0, false, sequence++);
                }
                var record = DamageRecords.Apply(new Observation { Kind = ObservationKind.SelfDefeat }, accumulator.Find((uint)obj), 0);
                output.Add(string.Join("\t", group.Key, expWall, obj, r[Col("cls")], partySize, record.OutsiderTouched, record.FirstTouch,
                    record.OutsiderActions, record.DmgOwn, record.DmgParty, record.DmgOther, zeroOutsider));
            }
        }
        return output;
    }
}
