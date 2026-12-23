using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using XivMate.DataGathering.Forays.Dalamud.Models;
using static XivMate.DataGathering.Forays.Dalamud.Core.FieldworkRows;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

internal enum BunnyCofferOutcome : byte
{
    Opened = 1,
    Vanished = 2,
    Unknown = 3,
    NotSeen = 4
}

/// <summary>A first sighting, including the player's position from the same object table scan.</summary>
internal readonly record struct CofferSighting(ulong ObjectId, uint BaseId, byte? Grade, Vector3 Position,
    Vector3 PlayerPosition, long AtMs, long MonoMs);

/// <summary>
/// Matches one visit's notices to nearby first sightings. The caller closes this scope before supplying another
/// visit's evidence. All windows and offsets use the monotonic clock, as with lockbox exchanges.
/// </summary>
internal sealed class BunnyCofferMatcher
{
    private sealed class Sighting(CofferSighting sample, float distance)
    {
        public CofferSighting Sample { get; } = sample;
        public float Distance { get; } = distance;
        public long? Gone { get; set; }

        public long LootEnd => Math.Min(Sample.MonoMs + CofferLootAfterMs,
            Gone is { } gone ? gone + CofferGoneGraceMs : long.MaxValue);

        public bool AcceptsLoot(long at) => at >= Sample.MonoMs && at <= LootEnd;
    }

    private readonly record struct LootNotice(uint ItemId, uint Quantity, long At, ulong? CofferId, bool NoKill);

    private sealed class Pending(Observation context, long at)
    {
        public Observation Context { get; } = context;
        public long At { get; } = at;
        public Sighting? Sighting { get; set; }
        public List<LootNotice> Loot { get; } = [];
        public byte Flags { get; set; }
    }

    private readonly List<Sighting> sightings = [];
    private readonly HashSet<ulong> claimedIds = [];
    private readonly List<Pending> pending = [];
    private readonly List<LootNotice> loot = [];
    private readonly List<long> defeats = [];
    private long? lastEvidenceLoss;
    private long? lastNoKill;

    public int PendingCount => pending.Count;

    public void Found(Observation context, long at, Action<Observation> emit)
    {
        var entry = new Pending(context, at);
        if (pending.Count > 0)
        {
            entry.Flags |= CofferFlagAmbiguous;
            foreach (var other in pending)
                other.Flags |= CofferFlagAmbiguous;
        }
        if (lastEvidenceLoss is { } loss && at - loss <= CofferClaimHoldMs)
            entry.Flags |= CofferFlagEvidenceLimit;

        if (pending.Count >= CofferPendingCap)
        {
            var oldest = pending[0];
            oldest.Flags |= CofferFlagPendingLimit;
            Finish(0, BunnyCofferOutcome.Unknown, emit);
        }

        pending.Add(entry);
    }

    public bool Seen(CofferSighting sample)
    {
        var distance = Vector3.Distance(sample.Position, sample.PlayerPosition);
        if (!float.IsFinite(distance) || distance > CofferPairMaxDistance || claimedIds.Contains(sample.ObjectId))
            return false;

        if (sightings.Count >= CofferSightCap)
        {
            sightings.RemoveAt(0);
            NoteEvidenceLoss(sample.MonoMs);
        }
        sightings.Add(new Sighting(sample, distance));
        return true;
    }

    public void Gone(ulong objectId, uint baseId, long at)
    {
        void Mark(Sighting sighting)
        {
            if (sighting.Sample.ObjectId == objectId && sighting.Sample.BaseId == baseId)
                sighting.Gone ??= at;
        }

        foreach (var sighting in sightings)
            Mark(sighting);
        foreach (var entry in pending)
            if (entry.Sighting is { } sighting)
                Mark(sighting);
    }

    /// <param name="cofferId">The coffer the pickup itself names (kind 9, source 4). It then goes to that coffer or to none.</param>
    /// <param name="provenWithoutKill">The pickup's own packet shows that no kill gave it. A defeat nearby is then somebody
    /// else's fight. The coffer's gil has no packet: it comes right behind such an item.</param>
    public void Loot(uint itemId, uint quantity, long at, bool hasDefeatLink, bool hasFateRewardLink, ulong? cofferId = null,
        bool provenWithoutKill = false)
    {
        if (provenWithoutKill)
            lastNoKill = at;
        var noKill = provenWithoutKill || itemId == GilItemId && quantity is 10_000 or 25_000 or 100_000 &&
            lastNoKill is { } item && at - item is >= 0 and <= CofferGilAfterMs;
        if (itemId == 0 || quantity == 0 || cofferId == null && (hasFateRewardLink ||
            !noKill && (hasDefeatLink || defeats.Count > 0 && at - defeats[^1] is >= 0 and <= CofferDefeatNearMs)))
            return;

        // Keep even a pre-notice loot line when a recent sighting could still be claimed.
        if (!pending.Any(p => p.Sighting?.AcceptsLoot(at) == true) &&
            !sightings.Any(s => !claimedIds.Contains(s.Sample.ObjectId) && s.AcceptsLoot(at)))
            return;

        if (loot.Count >= CofferEvidenceCap)
        {
            NoteEvidenceLoss(at);
            return;
        }
        loot.Add(new LootNotice(itemId, quantity, at, cofferId, noKill));
    }

    public void Defeat(long at)
    {
        loot.RemoveAll(n => n.CofferId == null && !n.NoKill && at - n.At is >= 0 and <= CofferDefeatNearMs);
        foreach (var entry in pending)
            if (entry.Sighting is { } sighting && sighting.AcceptsLoot(at))
                entry.Flags |= CofferFlagDefeat;

        if (defeats.Count >= CofferEvidenceCap)
        {
            defeats.RemoveAt(0);
            NoteEvidenceLoss(at);
        }
        defeats.Add(at);
    }

    public void Tick(long now, Action<Observation> emit)
    {
        PairDue(now, false, emit);
        MatchLootThrough(now - CofferClaimHoldMs - 1);
        for (var i = 0; i < pending.Count; i++)
        {
            var entry = pending[i];
            if (entry.Sighting is not { } sighting || now <= sighting.LootEnd ||
                entry.Loot.Count == 0 && sighting.Gone == null || loot.Any(n => sighting.AcceptsLoot(n.At)))
                continue;

            Finish(i--, Outcome(entry), emit);
        }

        sightings.RemoveAll(s => now - s.Sample.MonoMs > CofferClaimHoldMs &&
            !pending.Any(p => p.Sighting == null && InPairingWindow(p, s)));
        defeats.RemoveAll(at => now - at > CofferClaimHoldMs);
    }

    public void EndVisit(long now, Action<Observation> emit)
    {
        PairDue(now, true, emit);
        MatchLootThrough(now);
        while (pending.Count > 0)
            Finish(0, Outcome(pending[0]), emit);

        sightings.Clear();
        claimedIds.Clear();
        loot.Clear();
        defeats.Clear();
        lastEvidenceLoss = null;
        lastNoKill = null;
    }

    private static bool InPairingWindow(Pending entry, Sighting sighting) =>
        sighting.Sample.MonoMs - entry.At is >= -CofferPairBeforeMs and <= CofferPairAfterMs;

    private void PairDue(long now, bool ending, Action<Observation> emit)
    {
        for (var i = 0; i < pending.Count; i++)
        {
            var entry = pending[i];
            var expired = now - entry.At > CofferPairAfterMs;
            if (entry.Sighting != null || !ending && !expired)
                continue;

            Sighting? nearest = null;
            foreach (var sighting in sightings)
            {
                if (claimedIds.Contains(sighting.Sample.ObjectId) || !InPairingWindow(entry, sighting))
                    continue;
                if (nearest != null && nearest.Sample.ObjectId != sighting.Sample.ObjectId)
                    entry.Flags |= CofferFlagAmbiguous;
                if (nearest == null || sighting.Distance < nearest.Distance)
                    nearest = sighting;
            }

            if (nearest != null && claimedIds.Count < CofferClaimedIdCap)
            {
                entry.Sighting = nearest;
                claimedIds.Add(nearest.Sample.ObjectId);
                if (nearest.Sample.MonoMs < entry.At)
                    entry.Flags |= CofferFlagBeforeNotice;
                if (defeats.Any(nearest.AcceptsLoot))
                    entry.Flags |= CofferFlagDefeat;
            }
            else
            {
                if (nearest != null)
                    entry.Flags |= CofferFlagEvidenceLimit;
                Finish(i--, expired ? BunnyCofferOutcome.NotSeen : BunnyCofferOutcome.Unknown, emit);
            }
        }
    }

    private void MatchLootThrough(long through)
    {
        var consumed = 0;
        foreach (var notice in loot)
        {
            if (notice.At > through)
                break;
            consumed++;

            // All eligible sightings precede the loot notice, so the latest sighting is nearest in time.
            Pending? best = null;
            foreach (var entry in pending)
            {
                if (entry.Sighting is not { } sighting || !sighting.AcceptsLoot(notice.At) ||
                    notice.CofferId is { } named && named != sighting.Sample.ObjectId)
                    continue;
                if (best != null)
                {
                    entry.Flags |= CofferFlagSharedLoot;
                    best.Flags |= CofferFlagSharedLoot;
                }
                if (best?.Sighting is not { } previous || sighting.Sample.MonoMs > previous.Sample.MonoMs)
                    best = entry;
            }

            if (best != null)
            {
                if (best.Loot.Count < CofferEvidenceCap)
                    best.Loot.Add(notice);
                else
                    best.Flags |= CofferFlagEvidenceLimit;
            }
        }
        loot.RemoveRange(0, consumed);
    }

    private void NoteEvidenceLoss(long at)
    {
        lastEvidenceLoss = at;
        foreach (var entry in pending)
            entry.Flags |= CofferFlagEvidenceLimit;
    }

    private static BunnyCofferOutcome Outcome(Pending entry) =>
        entry.Loot.Count > 0 ? BunnyCofferOutcome.Opened :
        entry.Sighting?.Gone != null ? BunnyCofferOutcome.Vanished : BunnyCofferOutcome.Unknown;

    private void Finish(int index, BunnyCofferOutcome outcome, Action<Observation> emit)
    {
        var entry = pending[index];
        pending.RemoveAt(index);
        var sighting = entry.Sighting;
        var sample = sighting?.Sample;
        long? opened = entry.Loot.Count > 0 ? entry.Loot[0].At : null;
        var gone = sighting?.Gone;
        if (gone is { } lost && (opened is not { } firstLoot || lost < firstLoot))
            entry.Flags |= CofferFlagGoneBeforeLoot;

        emit(entry.Context with
        {
            Kind = ObservationKind.BunnyCoffer,
            CofferOutcome = outcome,
            ObjectId = sample?.ObjectId,
            GameId = sample?.BaseId,
            TreasureGrade = sample?.Grade,
            X = sample?.Position.X,
            Y = sample?.Position.Y,
            Z = sample?.Position.Z,
            PlayerX = sample?.PlayerPosition.X,
            PlayerY = sample?.PlayerPosition.Y,
            PlayerZ = sample?.PlayerPosition.Z,
            PairDistance = sighting?.Distance,
            NoticeAtMs = entry.Context.ObservedAtMs,
            PairedAtMs = sample?.AtMs,
            PairedFromNoticeMs = sample?.MonoMs - entry.At,
            OpenedAtMs = opened - sample?.MonoMs,
            GoneAtMs = gone - sample?.MonoMs,
            ReceivedItems = sample == null ? null : entry.Loot.Select(n => new[] { (int)n.ItemId, (int)n.Quantity }).ToArray(),
            LootFromPairedMs = sample is { } paired ? entry.Loot.Select(n => (int)(n.At - paired.MonoMs)).ToArray() : null,
            Flags = entry.Flags
        });
    }
}
