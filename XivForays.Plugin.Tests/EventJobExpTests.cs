using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

// Phantom job EXP (row 10953) of an engagement. Ticks and numbers are those of the 22 Dec 2026 South Horn recordings.
public sealed partial class OccultPayTests
{
    private const long ExpRow = 131415578;

    private static void Exp(Rig rig, long us, uint amount, uint bonus = 0)
    {
        Assert.True(PacketLedger.IsJobExp(109, 2147745837, 3));
        rig.Ledger.NoteJobExp(rig.NextSeq(), us, 16, amount, bonus);
    }

    private static Observation ExpNotice(Rig rig, long us, int amount, int bonus = 0)
    {
        var notice = PacketLootRecords.StampJobExp(new Observation
        {
            VisitId = Visit, TerritoryId = ForayZones.SouthHorn, ObservedAtMs = us / 1000, Kind = ObservationKind.Notice,
            NoticeRow = 10953, NoticeParams = [16, amount, bonus]
        }, us, rig.Ledger);
        if (notice.PktSeq != null)
            rig.Linker.EventNotice(notice, rig.Send);
        else
            rig.Send(notice);
        return notice;
    }

    // The recorded payout: EXP, tomestones, silver and paste. The rows follow within 27 ms.
    private static void EngagementPayout(Rig rig)
    {
        Exp(rig, ExpRow - 27405, 480);
        rig.Packet(ExpRow - 23782, 517, 2164, 20, 48);
        rig.Packet(ExpRow - 23660, 517, 4592, 200, 45043);
        rig.Packet(ExpRow - 16008, 517, 1233, Paste, 5);
    }

    private static Observation Settled(Rig rig)
    {
        rig.Finish(ExpRow + 2_000_000);
        return Assert.Single(rig.Sent, o => o.Kind == ObservationKind.Notice);
    }

    [Theory]
    [InlineData(-900)]
    [InlineData(32)]
    [InlineData(986)]
    public void AnEngagementsPhantomExpNamesItLikeItsSilver(long endMs)
    {
        var rig = new Rig();
        EngagementPayout(rig);
        if (endMs < 0)
            rig.Linker.NoteEncounterEnd(Visit, 38, ExpRow / 1000 + endMs, true);
        ExpNotice(rig, ExpRow, 480);
        rig.Row(ExpRow + 26, 4592, 200, 45043, 0, 0, 0);
        if (endMs >= 0)
            rig.Linker.NoteEncounterEnd(Visit, 38, ExpRow / 1000 + endMs, true);
        var exp = Settled(rig);
        Assert.Equal(((byte?)LootSource.CriticalEngagement, (uint?)38), (exp.LootSource, exp.EncounterId));
        Assert.Equal(ExpRow - 27405, exp.PktTickUs);
        Assert.Equal([16, 480, 0], exp.NoticeParams);
        var silver = Assert.Single(rig.Sent, o => o.Kind == ObservationKind.Loot);
        Assert.Equal(((byte?)LootSource.CriticalEngagement, (uint?)38), (silver.LootSource, silver.EncounterId));
    }

    [Theory]
    [InlineData("no end")]
    [InlineData("two ends")]
    [InlineData("no battle")]
    [InlineData("fate end")]
    public void PhantomExpWithoutOneProvenEngagementStaysOpen(string end)
    {
        var rig = new Rig();
        EngagementPayout(rig);
        ExpNotice(rig, ExpRow, 480);
        var at = ExpRow / 1000 + 200;
        if (end != "no end")
            rig.Linker.NoteEncounterEnd(Visit, 38, at, end != "no battle");
        if (end == "two ends")
            rig.Linker.NoteEncounterEnd(Visit, 39, at, true);
        if (end == "fate end")
            rig.Linker.NoteFateEnd(Visit, 1964, at);
        var exp = Settled(rig);
        Assert.Null(exp.EncounterId);
        Assert.Null(exp.LootSource);
    }

    [Fact]
    public void AKillsPhantomExpBesideAnEngagementsStaysAKills()
    {
        // Recorded 19 Dec: death, EXP 0.2 ms later, gold. Planted 40 ms behind the engagement's payout.
        var rig = new Rig();
        EngagementPayout(rig);
        ExpNotice(rig, ExpRow, 480);
        rig.Packet(ExpRow + 40_000, 6, Me, Me, entity: Enemy);
        Exp(rig, ExpRow + 40_187, 10);
        rig.Packet(ExpRow + 40_371, 517, 4592, 9, Gold);
        Assert.Null(ExpNotice(rig, ExpRow + 44_588, 10).PktSeq);
        rig.Linker.NoteEncounterEnd(Visit, 38, ExpRow / 1000 + 300, true);
        rig.Finish(ExpRow + 2_000_000);
        var notices = rig.Sent.Where(o => o.Kind == ObservationKind.Notice).ToArray();
        Assert.Null(notices.Single(o => o.NoticeParams![1] == 10).EncounterId);
        Assert.Equal(38u, notices.Single(o => o.NoticeParams![1] == 480).EncounterId);
    }

    [Fact]
    public void AFatesPhantomExpIsNeverAnEngagements()
    {
        // Recorded 8 Dec, FATE 1971: 2353 with state 7, EXP 160, silver 70.
        var rig = new Rig();
        rig.Packet(ExpRow - 4004, 2353, 1971, 7);
        Exp(rig, ExpRow - 3792, 160);
        rig.Packet(ExpRow - 3664, 517, 4592, 70, 45043);
        ExpNotice(rig, ExpRow, 160);
        rig.Linker.NoteEncounterEnd(Visit, 38, ExpRow / 1000 + 300, true);
        Assert.Null(Settled(rig).EncounterId);
    }

    [Fact]
    public void PhantomExpWithoutItsOwnMessageStaysOpen()
    {
        var rig = new Rig();
        EngagementPayout(rig);
        ExpNotice(rig, ExpRow, 481);
        rig.Linker.NoteEncounterEnd(Visit, 38, ExpRow / 1000 + 300, true);
        Assert.Null(Settled(rig).EncounterId);
    }

    [Fact]
    public void AGapAfterTheDecisionTakesTheEngagementBack()
    {
        var named = new Observation
        {
            Kind = ObservationKind.Notice, NoticeRow = 10953, TerritoryId = ForayZones.SouthHorn, PktSeq = 5, PktTickUs = 6,
            LootSource = (byte)LootSource.CriticalEngagement, EncounterId = 38
        };
        var sent = PacketStamp.AtEnqueue(named, PacketPath.Off, PacketPathWhy.Gap);
        Assert.Null(sent.EncounterId);
        Assert.Null(sent.LootSource);
        Assert.Null(sent.PktSeq);
    }

    [Fact]
    public void PhantomExpHeldAtTheEndOfAVisitIsSentOpen()
    {
        var rig = new Rig();
        EngagementPayout(rig);
        ExpNotice(rig, ExpRow, 480);
        rig.Linker.FlushLoot(rig.Send);
        Assert.Null(Assert.Single(rig.Sent, o => o.Kind == ObservationKind.Notice).EncounterId);
    }
}
