using System.Globalization;
using System.Text.Json;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

/// <summary>
/// "You gain N experience points" of an engagement or duel below the level cap (capture revision 87). The amounts are those of the
/// maintainer's logs of January 2023. The packet times are those of the engagement recorded on 22 December 2026.
/// </summary>
public sealed class LevelExpTests
{
    private static readonly Guid Visit = new(3, 0, 0, new byte[8]);
    private const long At = 100_000_000;
    private const uint Enemy = 0x40001234;

    private sealed class Field
    {
        public readonly List<Observation> Sent = [];
        public readonly BozjaPickups Route;
        private readonly uint zone;
        private long clock = At - 3_000_000, seq;

        public Field(uint zone = 920)
        {
            this.zone = zone;
            Route = new BozjaPickups(o => Sent.Add(PacketStamp.AtEnqueue(o, PacketPath.On, PacketPathWhy.None)));
            Route.Follow(Visit, 1, clock);
        }

        public Field To(long us)
        {
            for (; clock < us; clock = Math.Min(us, clock + 100_000)) Route.Drain(clock);
            return this;
        }

        public Field Exp(long us, int amount, int bonus = 50, uint row = 589)
        {
            To(us).Route.NoteLevelExp(new Observation
            {
                VisitId = Visit, TerritoryId = zone, Kind = ObservationKind.Notice, NoticeRow = row, NoticeParams = [19, amount, bonus]
            }, us);
            return this;
        }

        public Field Mettle(long us, uint amount)
        {
            To(us).Route.NoteMettle(amount, us, [], new Observation { VisitId = Visit, TerritoryId = zone, ExpAtCap = true });
            return this;
        }

        public Field Item(long us, uint item, uint quantity, uint row = 1233)
        {
            To(us).Route.TakeRow(new Observation { VisitId = Visit, TerritoryId = zone, Kind = ObservationKind.Loot, ExpAtCap = true },
                row, item, quantity, us);
            return this;
        }

        public Field Death(long us)
        {
            To(us).Route.Packet(Visit, zone, 1, ++seq, us, Enemy, 6, 0x10000001, 0, 0);
            return this;
        }

        public Field SkirmishEnd(long us, uint fate)
        {
            To(us).Route.Packet(Visit, zone, 1, ++seq, us, 0, 2357, fate, 0, 0);
            return this;
        }

        public Field End(long us, uint id, byte before = 3)
        {
            Observation Edge(byte state) => new()
                { VisitId = Visit, TerritoryId = zone, Kind = ObservationKind.CriticalEncounter, State = state, GameId = id };
            To(us).Route.NoteEncounterEnd(Edge(0), Edge(before), 1, us);
            return this;
        }

        public Observation[] Lines()
        {
            To(clock + 3_000_000);
            return Sent.Where(o => o.NoticeRow is { } row && LogNotices.IsLevelExpRow(row)).ToArray();
        }
    }

    private static void Paid(Observation line, uint engagement, int amount)
    {
        Assert.Equal(((byte?)LootSource.CriticalEngagement, (uint?)engagement), (line.LootSource, line.EncounterId));
        Assert.Equal(amount, line.NoticeParams![1]);
    }

    private static void Open(Observation line, int amount)
    {
        Assert.Null(line.LootSource);
        Assert.Null(line.EncounterId);
        Assert.Equal(amount, line.NoticeParams![1]);
    }

    [Theory]
    [InlineData(920u, 841_500, 27_000u, 31357u, 3u)]
    [InlineData(975u, 883_575, 675_000u, 33797u, 12u)]
    public void AnEngagementsExpKeepsItsAmountAndNamesIt(uint zone, int exp, uint mettle, uint box, uint engagement)
    {
        foreach (var end in new[] { -700_000L, 22_000L, 900_000L })
        {
            var field = new Field(zone);
            if (end < 0) field.End(At + end, engagement);
            field.Exp(At, exp).Mettle(At, mettle).Item(At, box, 2);
            if (end > 0) field.End(At + end, engagement);
            Paid(Assert.Single(field.Lines()), engagement, exp);
        }
    }

    [Fact]
    public void AtTheMettleCapTheLockboxOrCoinShowsThePayout() =>
        Paid(Assert.Single(new Field().Exp(At, 841_500).Item(At, 31357, 2).End(At + 22_000, 3).Lines()), 3, 841_500);

    [Fact]
    public void AKillInTheSameSecondNeverCountsAsTheEngagements()
    {
        var lines = new Field().Death(At - 400_000).Exp(At - 360_000, 12_345).Exp(At, 841_500).Mettle(At, 27_000)
            .Death(At + 200_000).Exp(At + 230_000, 23_456).End(At + 300_000, 3).Lines();
        Assert.Equal([12_345, 841_500, 23_456], lines.Select(l => l.NoticeParams![1]));
        Open(lines[0], 12_345);
        Paid(lines[1], 3, 841_500);
        Open(lines[2], 23_456);
    }

    [Fact]
    public void AKillPrintedTogetherWithTheEngagementLeavesBothOpen()
    {
        foreach (var kill in new[] { At - 5_000, At, At + 5_000 })
        {
            var field = new Field();
            if (kill <= At) field.Exp(kill, 12_345);
            field.Exp(At, 841_500).Mettle(At, 27_000);
            if (kill > At) field.Exp(kill, 12_345);
            Assert.All(field.End(At + 22_000, 3).Lines(), l => Open(l, l.NoticeParams![1]));
        }
    }

    [Fact]
    public void AChainLineOrADeathJustBeforeMeansAKill()
    {
        var chain = new Field().To(At);
        chain.Route.NoteChain(At);
        Open(Assert.Single(chain.Exp(At, 9_000).Mettle(At, 27_000).End(At + 22_000, 3).Lines()), 9_000);
        Open(Assert.Single(new Field().Death(At - 30_000).Exp(At, 9_000).Mettle(At, 27_000).End(At + 22_000, 3).Lines()), 9_000);
    }

    [Theory]
    [InlineData("no payout")]
    [InlineData("no end")]
    [InlineData("two ends")]
    [InlineData("cancelled")]
    [InlineData("skirmish too")]
    [InlineData("missed packet")]
    public void WithoutOneProvenEngagementOnlyTheAmountIsKept(string what)
    {
        var field = new Field().Exp(At, 841_500);
        if (what != "no payout") field.Mettle(At, 27_000);
        if (what == "missed packet") field.Route.Gap();
        if (what == "skirmish too") field.SkirmishEnd(At + 10_000, 1603);
        if (what != "no end") field.End(At + 22_000, 3, (byte)(what == "cancelled" ? 1 : 3));
        if (what == "two ends") field.End(At + 30_000, 4);
        Open(Assert.Single(field.Lines()), 841_500);
    }

    [Fact]
    public void ALineHeldWhenTheVisitEndsIsSentOpen()
    {
        var field = new Field().Exp(At, 841_500);
        field.Route.Flush(At + 100_000);
        Open(Assert.Single(field.Sent), 841_500);
    }

    [Fact]
    public void WhatAnEngagementPaidSaysAtTheCapAndNothingElseDoes()
    {
        // No EXP line comes at the cap. The block is the engagement of 22 December 2026, 16:18:09.
        var paid = new Field();
        foreach (var (item, quantity) in new[] { (31357u, 2u), (31351u, 3u) })
            paid.To(At - 17_000).Route.Packet(Visit, 920, 1, item, At - 17_000, 0, 517, 1233, item, quantity);
        paid.Mettle(At, 15_000).Item(At, 31357, 2).Item(At, 31351, 3).End(At + 22_000, 1);
        Assert.Empty(paid.Lines());
        var held = new Observation { Kind = ObservationKind.Loot, TerritoryId = 1252, NoticeRow = 4592, ExpAtCap = true };
        Observation Sent(byte? source) => PacketStamp.AtEnqueue(held with { LootSource = source }, PacketPath.On, PacketPathWhy.None);
        Assert.True(Sent((byte)LootSource.CriticalEngagement).ExpAtCap);
        Assert.Null(Sent((byte)LootSource.Enemy).ExpAtCap);
        Assert.Null(Sent(null).ExpAtCap);

        // Mettle without an item: the record is the mettle's own.
        var bare = new Field().Mettle(At, 15_000).End(At + 22_000, 1);
        bare.Lines();
        var mettle = Assert.Single(bare.Sent);
        Assert.Equal((15_000u, true), (mettle.MettleGain!.Value, mettle.ExpAtCap));

        var loose = new Field().Mettle(At, 15_000);
        loose.Lines();
        Assert.Null(Assert.Single(loose.Sent).ExpAtCap);
    }

    [Theory]
    [InlineData(100, 100, 60_000, true)]
    [InlineData(70, 70, 60_000, true)] // an account that ends there
    [InlineData(99, 100, 60_000, false)]
    [InlineData(100, 100, 1_000, false)] // that payout brought the last level
    [InlineData(100, 0, 60_000, false)] // not read yet
    public void TheCapIsTheHighestLevelOfTheAccount(int level, int highest, long sinceExp, bool cap) =>
        Assert.Equal(cap, LogNotices.AtLevelCap(level, highest, sinceExp));

    [Theory]
    [InlineData(3, 12u, 12u, true)]
    [InlineData(1, 12u, 12u, false)] // registered, not begun
    [InlineData(3, 11u, 12u, false)]
    [InlineData(3, 0u, 12u, false)]
    [InlineData(3, 0u, 0u, false)]
    public void TakingPartIsTheOwnEngagementWhileItIsFought(byte state, uint own, uint id, bool took) =>
        Assert.Equal(took, OccultRewards.TookPart(state, own, id));

    [Fact]
    public void TheNewFieldIsAbsentFromEveryRecordThatDoesNotSayIt()
    {
        string Wire(Observation o) => JsonSerializer.Serialize(o, ObservationJson.Options);
        var notice = new Observation { Kind = ObservationKind.Notice, NoticeRow = 589, NoticeParams = [19, 841_500, 50] };
        Assert.DoesNotContain("expAtCap", Wire(notice));
        Assert.Contains("\"expAtCap\":true", Wire(notice with { ExpAtCap = true }));
    }

#if HAS_LUMINA
    [SkippableTheory]
    [InlineData(588u)]
    [InlineData(589u)]
    [InlineData(7300u)]
    public void TheGamesOwnTemplateSaysWhichNumberIsTheAmount(uint row)
    {
        var path = Environment.GetEnvironmentVariable("XIV_SQPACK");
        if (string.IsNullOrWhiteSpace(path))
            path = @"C:\Program Files (x86)\Steam\steamapps\common\FINAL FANTASY XIV Online\game\sqpack";
        Skip.If(!Directory.Exists(path), "No local game install (set XIV_SQPACK).");
        using var game = new Lumina.GameData(path, new Lumina.LuminaOptions { PanicOnSheetChecksumMismatch = false });
        var text = game.GetExcelSheet<Lumina.Excel.Sheets.LogMessage>(Lumina.Data.Language.English)!.GetRow(row).Text.ToMacroString();
        Assert.Matches(@"<kilo\(lnum2,.*\(\+<kilo\(lnum3,.*%.*experience", text);
    }
#endif

    // Local check on a whole log: numbers only, one event a line. Skipped unless EXP_REPLAY names the file.
    [SkippableFact]
    public void Replay()
    {
        var file = Environment.GetEnvironmentVariable("EXP_REPLAY");
        Skip.If(string.IsNullOrEmpty(file), "No replay file (set EXP_REPLAY).");
        var report = new List<string>();
        Field? field = null;
        long shift = 0;
        void Close()
        {
            if (field == null) return;
            foreach (var l in field.Lines())
                report.Add(string.Create(CultureInfo.InvariantCulture, $"{l.TerritoryId} {l.ObservedAtMs} {l.NoticeParams![1]} {l.NoticeParams[2]} {l.EncounterId?.ToString() ?? "-"}"));
        }
        foreach (var line in File.ReadLines(file!))
        {
            var p = line.Split(' ');
            var (us, a, b) = p[0] == "V" ? (0, 0, 0) : (long.Parse(p[1]), long.Parse(p[2]), long.Parse(p[3]));
            if (p[0] == "V")
            {
                Close();
                field = new Field(uint.Parse(p[1]));
                shift = 0;
                continue;
            }
            if (shift == 0) shift = At - us;
            us += shift;
            _ = p[0] switch
            {
                "E" => field!.Exp(us, (int)a, (int)b), "M" => field!.Mettle(us, (uint)a), "I" => field!.Item(us, 31357, 1),
                "D" => field!.Death(us), "F" => field!.SkirmishEnd(us, (uint)a), "C" => field!.End(us, (uint)a, (byte)(b == 1 ? 3 : 1)), _ => field
            };
        }
        Close();
        File.WriteAllLines(file + ".out", report);
    }
}

// The same line in the Occult Crescent. Nobody below the cap was recorded there: the payout around it is the one of 22 December 2026.
public sealed partial class OccultPayTests
{
    private static void LevelExpLine(Rig rig, long us, int amount)
    {
        rig.Ledger.NoteLevelExp(us);
        rig.Linker.EventNotice(new Observation
        {
            VisitId = Visit, TerritoryId = ForayZones.SouthHorn, ObservedAtMs = us / 1000, Kind = ObservationKind.Notice,
            NoticeRow = 588, NoticeParams = [19, amount, 0], LootRowTickUs = us
        }, rig.Send);
    }

    [Theory]
    [InlineData("paid", true)]
    [InlineData("no end", false)]
    [InlineData("a FATE", false)]
    [InlineData("a kill", false)]
    [InlineData("two lines", false)]
    [InlineData("no silver", false)]
    [InlineData("missed packet", false)]
    public void AnEncountersLevelExpNamesItOnTheTermsOfItsPhantomExp(string what, bool named)
    {
        var rig = new Rig();
        if (what == "a kill") rig.Packet(ExpRow - 30_000, 6, Me, Me, entity: Enemy);
        if (what == "a FATE") rig.Packet(ExpRow - 28_000, 2353, 1971, 7);
        if (what != "no silver") EngagementPayout(rig);
        LevelExpLine(rig, ExpRow, 900_000);
        if (what == "two lines") LevelExpLine(rig, ExpRow + 5_000, 1_234);
        if (what != "no end") rig.Linker.NoteEncounterEnd(Visit, 38, ExpRow / 1000 + 300, true);
        if (what == "missed packet") rig.Ledger.MarkGap("test");
        rig.Finish(ExpRow + 2_000_000);
        var lines = rig.Sent.Where(o => o.NoticeRow == 588).ToArray();
        Assert.Equal(what == "two lines" ? 2 : 1, lines.Length);
        Assert.Equal(900_000, lines[0].NoticeParams![1]);
        Assert.All(lines, l => Assert.Equal(named ? ((byte?)LootSource.CriticalEngagement, (uint?)38) : (null, null), (l.LootSource, l.EncounterId)));
    }

    [Fact]
    public void AKillsLevelExpBesideAnEncountersStaysOpen()
    {
        var rig = new Rig();
        EngagementPayout(rig);
        LevelExpLine(rig, ExpRow, 900_000);
        rig.Packet(ExpRow + 200_000, 6, Me, Me, entity: Enemy);
        rig.Packet(ExpRow + 200_400, 517, 4592, 9, Gold);
        LevelExpLine(rig, ExpRow + 205_000, 1_234);
        rig.Linker.NoteEncounterEnd(Visit, 38, ExpRow / 1000 + 300, true);
        rig.Finish(ExpRow + 3_000_000);
        var lines = rig.Sent.Where(o => o.NoticeRow == 588).ToDictionary(o => o.NoticeParams![1]);
        Assert.Equal(38u, lines[900_000].EncounterId);
        Assert.Null(lines[1_234].EncounterId);
    }
}
