using System;
using System.Collections.Generic;
using System.Linq;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>
/// Ties the Occult Crescent pot coffer notices to the pot FATE that granted the treasure buff. A link needs the buff to
/// be seen starting and exactly one pot FATE the player stood in to have ended around that moment. Anything else stays
/// unlinked.
/// </summary>
internal sealed class PotHunt
{
    /// <summary>"Cache Me if You Can": being guided to buried treasure.</summary>
    public const uint BuffStatusId = 1531;

    public const uint PersistentPots = 1976, PleadingPots = 1977;

    /// <summary>The two North Horn pot FATEs: the buff started in one of them in all 37 hunts in the logs of November 2026.</summary>
    public const uint NorthPotsA = 2072, NorthPotsB = 2073;
    public const uint OfferRow = 10994;

    // Assumed bounds, to verify in game.
    public const long FateBeforeBuffMs = 30_000, FateAfterBuffMs = 10_000, BuffGapMs = 10_000;

    private readonly List<(uint Id, long At)> ends = [];
    private Guid visit;
    private bool seenWithout;
    private long? buffStart;
    private long lastPresent;
    private long? offeredAt;

    public static bool IsPotFate(uint id) => id is PersistentPots or PleadingPots or NorthPotsA or NorthPotsB;

    public static bool IsHuntRow(uint row) => row is >= FieldworkRows.OccultCofferFoundRow and <= 10995;

    public void Follow(Guid current)
    {
        if (visit == current)
            return;
        Clear();
        visit = current;
    }

    public void Clear()
    {
        visit = default;
        seenWithout = false;
        buffStart = null;
        offeredAt = null;
        ends.Clear();
    }

    public void NoteFateEnd(Guid current, uint fateId, long mono)
    {
        if (!IsPotFate(fateId))
            return;
        Follow(current);
        ends.RemoveAll(end => mono - end.At > 3_600_000);
        ends.Add((fateId, mono));
    }

    public void Buff(Guid current, bool present, long mono)
    {
        Follow(current);
        if (buffStart != null && mono - lastPresent > BuffGapMs)
        {
            buffStart = null;
            offeredAt = null;
        }

        if (!present)
        {
            seenWithout = true;
            return;
        }

        // A buff already up at the first look has an unknown start and is never linked.
        if (buffStart == null && seenWithout)
            buffStart = mono;
        seenWithout = false;
        lastPresent = mono;
    }

    /// <summary>The notice with its pot FATE set, when this is an Occult Crescent pot hunt notice with a certain link.</summary>
    public BunnyNotice Stamp(BunnyNotice notice)
    {
        var context = notice.Context;
        if (!ForayZones.IsOccultCrescent(context.TerritoryId) ||
            notice.Row is { } row && !IsHuntRow(row))
            return notice;

        var (fate, continuation) = Note(context.VisitId, notice.Row, notice.MonoMs);
        return fate == null
            ? notice
            : notice with { Context = context with { PotFateId = fate, PotContinuation = continuation } };
    }

    /// <summary>The pot FATE of a notice at <paramref name="mono"/>, and whether it follows a second coffer offer.</summary>
    public (uint? FateId, bool? Continuation) Note(Guid current, uint? row, long mono)
    {
        if (visit != current || buffStart is not { } start || mono < start - BuffGapMs || mono - lastPresent > BuffGapMs)
            return (null, null);

        var near = ends.Where(end => end.At >= start - FateBeforeBuffMs && end.At <= start + FateAfterBuffMs)
            .Select(end => end.Id).Distinct().ToArray();
        if (near.Length != 1)
            return (null, null);

        // By notice time, not call order: a hint waits for its other route and can be handled after a later offer.
        bool? continuation = mono >= offeredAt && row != OfferRow ? true : null;
        if (row == OfferRow)
            offeredAt ??= mono;
        return (near[0], continuation);
    }
}
