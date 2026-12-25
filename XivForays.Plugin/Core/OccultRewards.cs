using System;
using System.Collections.Generic;
using System.Linq;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>
/// The source of an Occult item receipt. Only one uncontested source can win. The award packet is recorded beside it and
/// decides one thing: a silver, gold or tomestone payout belongs to a kill only when the packets say so.
/// </summary>
internal sealed class OccultRewards
{
    /// <summary>
    /// The game names one engagement as the player's own (Bozja and the Occult Crescent keep it in the same place). It counts while
    /// that one is being fought: registering for it is not taking part.
    /// </summary>
    public static bool TookPart(byte state, uint own, uint id) => state == 3 && id != 0 && own == id;

    public const long SpanMs = PacketLootRecords.FateSpanUs / 1000;
    /// <summary>
    /// An engagement's end is read from memory about once a second, so it can be seen well before or after its payout.
    /// Recorded: 32 to 986 ms after. This wider span is used only for an award whose packets show no death and no paying FATE.
    /// </summary>
    public const long EncounterSpanMs = 1_500;

    /// <summary>The award packets of one engagement payout lie this close together (recorded: within 7.8 ms).</summary>
    public const long AwardBlockUs = 20_000;
    private const long KeepMs = 30_000;
    private const int Capacity = 64;
    private const uint Poetics = 28;
    // Kills give gold in both Horns, as two different items: the South's piece and the North's obol (item sheet).
    internal static bool IsGold(uint? item) => item is 45044 or 51976;

    private readonly record struct End(uint Id, long AtMs, bool WasBattle);
    private readonly List<End> fates = [];
    private readonly List<End> encounters = [];
    private readonly List<(long TickUs, long AtMs)> eventAwards = [];
    private Guid? visit;
    private long? lostThroughMs;

    public void NoteFateEnd(Guid visitId, uint id, long atMs) =>
        Add(visitId, fates, new End(id, atMs, false));

    public void NoteEncounterEnd(Guid visitId, uint id, long atMs, bool wasBattle) =>
        Add(visitId, encounters, new End(id, atMs, wasBattle));

    private void Add(Guid visitId, List<End> ends, End end)
    {
        Follow(visitId);
        Prune(end.AtMs);
        if (ends.Count == Capacity)
        {
            lostThroughMs = Math.Max(lostThroughMs ?? long.MinValue, ends[0].AtMs);
            ends.RemoveAt(0);
        }
        ends.Add(end);
    }

    public void Follow(Guid current)
    {
        if (visit == current)
            return;
        Clear();
        visit = current;
    }

    public void Clear()
    {
        visit = null;
        lostThroughMs = null;
        fates.Clear();
        encounters.Clear();
        eventAwards.Clear();
    }

    public void Prune(long nowMs)
    {
        bool Expired(End end) => nowMs - end.AtMs > KeepMs;
        eventAwards.RemoveAll(a => nowMs - a.AtMs > KeepMs);
        if (fates.RemoveAll(Expired) + encounters.RemoveAll(Expired) > 0)
            lostThroughMs = Math.Max(lostThroughMs ?? long.MinValue, nowMs - KeepMs - 1);
    }

    /// <summary>An award with no death packet before it: no kill gave it.</summary>
    public static bool IsDeathless(Observation open) => open.PktSeq != null && open.PktCandidates is not { Length: > 0 };

    /// <summary>An award whose packets show neither a death nor a paying FATE before it: a kill or a FATE did not give it.</summary>
    public static bool IsLoneAward(Observation open) => IsDeathless(open) &&
        !(open.PktFateCategories is { } categories && open.PktFateStates is { } states &&
          categories.Zip(states).Any(f => PacketLedger.PaysOut(f.First, f.Second)));

    /// <summary>
    /// The packets were read and none awarded this row. A kill's drop always has an award packet and an ordinary coffer's never,
    /// so the time since a kill is no proof here.
    /// </summary>
    public static bool IsUnawarded(Observation open) => open.PktSeq == null &&
        open.PacketPath == (byte)PacketPath.Degraded && open.PacketPathWhy == (byte)PacketPathWhy.Unpaired;

    /// <summary>A receipt that several or missing kills cannot decide: an award without a death, or a FATE's reward line.</summary>
    public static bool WaitsForEvent(Observation open) => IsDeathless(open) || open.FieldCoffer != null ||
        open.NoticeRow is { } row && LogNotices.IsFateRewardRow(row);

    /// <summary>How long a receipt waits for an end that is seen after it.</summary>
    public static long HoldMs(Observation open) => IsDeathless(open) || open.FieldCoffer != null ? EncounterSpanMs : SpanMs;

    // Kills give gold but never silver or tomestones, so a lone award of those is an event payout.
    private static bool IsEventPay(Observation open) => IsLoneAward(open) && open.EventMarked != false && open.FieldCoffer == null &&
        open.NoticeRow is { } row && LogNotices.IsOccultPayRow(row) && !IsGold(open.GameId);

    /// <summary>Remembers an event payout, so that the items awarded with it are not taken for a kill's.</summary>
    public void NoteAward(Observation open)
    {
        Follow(open.VisitId);
        if (open.CofferUnclear || !IsEventPay(open) || open.PktTickUs is not { } tick)
            return;
        if (eventAwards.Count == Capacity)
            eventAwards.RemoveAt(0);
        eventAwards.Add((tick, open.ObservedAtMs));
    }

    // The one FATE that pays out in the payout's packet span. Several leave it open.
    private static uint? PaidFate(Observation open, out bool several)
    {
        several = false;
        if (open.PktFateIds is not { } ids || open.PktFateCategories is not { } categories ||
            open.PktFateStates is not { } states || ids.Length != categories.Length || ids.Length != states.Length)
            return null;
        uint? only = null;
        for (var i = 0; i < ids.Length; i++)
        {
            if (!PacketLedger.PaysOut(categories[i], states[i]))
                continue;
            if (only is { } other && other != ids[i])
            {
                several = true;
                return null;
            }
            only = ids[i];
        }
        return only;
    }

    // Phantom job EXP awarded with an event payout, no death and no paying FATE near (PacketLedger.EventJobExp). EXP for the job's
    // level has no known message: it goes by its line, and PacketLootRecords.LevelExp checks the packets when the wait is over.
    private Observation DecideNotice(Observation open)
    {
        var at = open.ObservedAtMs;
        if (visit != open.VisitId || at - EncounterSpanMs <= lostThroughMs || open.PktSeq == null && open.LootRowTickUs == null ||
            fates.Exists(end => Math.Abs(at - end.AtMs) <= EncounterSpanMs))
            return open;
        return encounters.FindAll(end => Math.Abs(at - end.AtMs) <= EncounterSpanMs) is [{ Id: > 0, WasBattle: true } battle]
            ? open with { LootSource = (byte)LootSource.CriticalEngagement, EncounterId = battle.Id }
            : open;
    }

    // An end within the hold can mean that the event paid: then nobody gets it.
    private Observation DecideFieldCoffer(Observation open, ulong coffer)
    {
        var at = open.ObservedAtMs;
        bool Near(End end) => Math.Abs(at - end.AtMs) <= EncounterSpanMs;
        return visit != open.VisitId || at - EncounterSpanMs <= lostThroughMs || open.FateRewardCandidateId != null ||
               fates.Exists(Near) || encounters.Exists(Near)
            ? open with { CofferProof = (byte)CofferProof.OtherPayer, CofferCandidates = [coffer] } : open with
            {
                CofferProof = (byte)CofferProof.OnlyOne,
                LootSource = (byte)LootSource.Coffer, ObjectId = coffer, ExpLinkMethod = null, ExpLinkCandidates = null,
                ExpLinkCandidateOrdinals = null
            };
    }

    // The caller pins defeats at receipt and waits for the forward half of the end window.
    // killsKnown: false when several or missing defeats rule out any answer that rests on the kill notices.
    // ownKill: the sole defeat notice names the player or the party. Without an award packet only that can prove a kill.
    public Observation Decide(Observation open, long? defeatPacketSeq = null, bool killsKnown = true, bool ownKill = true)
    {
        if (open.LootSource == (byte)LootSource.Coffer || open.CofferUnclear)
            return open;
        if (open.Kind == ObservationKind.Notice)
            return DecideNotice(open);
        if (open.FieldCoffer is { } coffer)
            return DecideFieldCoffer(open, coffer);
        var at = open.ObservedAtMs;
        if (visit != open.VisitId || at - HoldMs(open) <= lostThroughMs ||
            open.GameId is null or 0 or FieldworkRows.GilItemId or Poetics)
            return open;
        // Every recorded kill, FATE and engagement payout had an award packet, so none of them may claim this one by time.
        if (IsUnawarded(open))
            return open;

        var pay = open.NoticeRow is { } payRow && LogNotices.IsOccultPayRow(payRow);
        if (pay && open.PktCandidates is { Length: > 0 })
            return IsGold(open.GameId) && killsKnown && open.ExpLinkCandidates == 1 && open.PktVerdict == (byte)LinkVerdict.Linked && open.PktOwnerSeq is { } owner &&
                   owner == defeatPacketSeq
                ? open with
                {
                    LootSource = (byte)LootSource.Enemy, ExpLinkMethod = (byte)ExpLinkMethod.SoleCandidate,
                    FateRewardCandidateId = null
                }
                : open;
        // The payout comes up to 1.1 s after the FATE table shows the end, too late for the time window below.
        // An item awarded with no death before it follows the same packets.
        var awarded = open.NoticeRow is { } itemRow && LogNotices.IsKillDropRow(itemRow) && open.PktSeq != null &&
                      open.PktCandidates is not { Length: > 0 };
        bool Near(End end) => Math.Abs(at - end.AtMs) <= SpanMs;
        var fate = fates.FindAll(Near);
        var ceSpan = HoldMs(open);
        var ce = encounters.FindAll(end => Math.Abs(at - end.AtMs) <= ceSpan);
        if (pay || awarded)
        {
            var paid = PaidFate(open, out var several);
            // Two FATEs, or a FATE and an engagement, ending together: nothing says which of them paid.
            if (several || paid != null && (ce.Exists(end => end.WasBattle) || fate.Exists(end => end.Id != paid)))
                return open;
            // A coffer opened right behind the FATE's payout is not the FATE's.
            if (paid != null && open.EventMarked == false)
                return open;
            if (paid != null)
                return open with
                {
                    LootSource = (byte)LootSource.Skirmish, FateRewardId = paid, FateRewardCandidateId = null
                };
        }
        // A FATE pays up to 1.1 s after the table shows its end, so it competes for the whole span.
        var fateInSpan = fates.Exists(end => Math.Abs(at - end.AtMs) <= ceSpan);
        // A death packet without its notice (a party kill) is still a kill that can have paid.
        var noKill = killsKnown && open.ExpLinkCandidates == 0 && open.PktCandidates is not { Length: > 0 };
        // An award without the marks of an event payout is no event's, however close the end: a coffer can have paid it.
        var marked = open.PktSeq == null || open.EventMarked != false;
        if (noKill && marked && fate is [{ Id: > 0 } only] && ce.Count == 0 &&
            !(open.NoticeRow is { } drop && LogNotices.IsKillDropRow(drop)))
            return open with
            {
                LootSource = (byte)LootSource.Skirmish, FateRewardId = only.Id, FateRewardCandidateId = null
            };

        // A finishing FATE still blocks both alternatives even without a matching kind 7 end.
        if (open.FateRewardCandidateId != null || fate.Count != 0 ||
            open.NoticeRow is { } reward && LogNotices.IsFateRewardRow(reward))
            return open;
        var eventAward = IsLoneAward(open) && open.PktTickUs is { } tick &&
                         (IsEventPay(open) || eventAwards.Exists(a => Math.Abs(a.TickUs - tick) <= AwardBlockUs));
        if (marked && (noKill || eventAward) && !fateInSpan && !(pay && IsGold(open.GameId)) && ce is [{ Id: > 0, WasBattle: true } battle])
            return open with { LootSource = (byte)LootSource.CriticalEngagement, EncounterId = battle.Id };
        // A kill's award always has that kill's death directly in front. Without one, or with several, no kill is proven.
        var ownerless = open.PktSeq != null && open.PktOwnerSeq == null;
        if (killsKnown && open.ExpLinkCandidates == 1 && ce.Count == 0 && !pay && !eventAward && !ownerless &&
            !(open.PktOwnerSeq is { } death && defeatPacketSeq is { } known && death != known))
            return open.PktOwnerSeq == null && !ownKill ? open with { HitProof = (byte)HitProof.NoCapture } : open with
            {
                HitProof = open.HitProof ?? (open.PktOwnerSeq == null ? (byte)HitProof.Killer : null),
                LootSource = (byte)LootSource.Enemy, ExpLinkMethod = (byte)ExpLinkMethod.SoleCandidate };
        return open;
    }
}
