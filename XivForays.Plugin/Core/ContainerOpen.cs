using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>One "You obtain" notice (row id path or English fallback), as the container matcher keeps it.</summary>
internal readonly record struct ContainerNotice(Guid VisitId, uint ItemId, uint Quantity, long AtMs);

/// <summary>
/// One opening: a lockbox count drop by one, or a targeted coffer leaving the object table. <paramref name="Context"/>
/// is the shared context at the opening (its ObservedAtMs is the opening time). The position is the coffer's (coffers
/// only); a lockbox never has one.
/// </summary>
internal sealed record ContainerOpening(Observation Context, byte Kind, uint Id, byte Place, Vector3? Position = null)
{
    public long AtMs => Context.ObservedAtMs;
    public Guid VisitId => Context.VisitId;
}

/// <summary>A finished opening: the kind 26 record (null when no loot notice matched: then nothing is recorded).</summary>
internal sealed record ContainerResult(ContainerOpening Opening, Observation? Record, IReadOnlyList<(ContainerNotice Notice, int Ms)> Matched, byte Flags);

/// <summary>
/// Kind 26 container opened (field work P4, job 0056C), the pure matching. An opening is matched with the loot notices
/// of the same visit from <see cref="FieldworkRows.ContainerBeforeMs"/> before it to
/// <see cref="FieldworkRows.ContainerAfterMs"/> after it (the order of the inventory change and the notices is not
/// known, so both are allowed). A notice inside the windows of two openings goes to the nearer one in time (the
/// earlier on a tie) and both records get flag 1. An opening is finished only when no later opening can still claim one
/// of its notices (ContainerAfterMs + ContainerBeforeMs after it), so the choice never depends on timing. An opening
/// with no notice (a box discarded, sold, moved to another container) records nothing. Lockbox notices never count as
/// loot from an opening (a box obtained from a kill next to an opening). Kind 9 is not touched or delayed here.
/// </summary>
internal sealed class ContainerMatcher
{
    private sealed class HeldNotice(ContainerNotice notice)
    {
        public ContainerNotice Notice { get; } = notice;
        public bool Claimed { get; set; }
    }

    private readonly List<HeldNotice> notices = new();
    private readonly List<ContainerOpening> openings = new();
    private readonly List<(Guid VisitId, long AtMs)> defeats = new();

    /// <summary>How long an opening waits before it is finished.</summary>
    public const long SettleMs = FieldworkRows.ContainerAfterMs + FieldworkRows.ContainerBeforeMs;

    /// <summary>Notices and defeats are kept this long (an opening can look back this far when it is finished).</summary>
    private const long KeepMs = SettleMs + FieldworkRows.ContainerBeforeMs + FieldworkRows.ContainerAfterMs;

    public int PendingCount => openings.Count;

    /// <summary>A loot notice. Lockbox items are ignored (an opening never gives a lockbox).</summary>
    public void Loot(Guid visit, uint itemId, uint quantity, long atMs)
    {
        if (itemId == 0 || FieldworkRows.IsLockbox(itemId))
            return;
        notices.Add(new HeldNotice(new ContainerNotice(visit, itemId, Math.Max(1u, quantity), atMs)));
    }

    /// <summary>A defeat notice (any category): only used for flag 2.</summary>
    public void Defeat(Guid visit, long atMs) => defeats.Add((visit, atMs));

    public void Opened(ContainerOpening opening)
    {
        var at = openings.FindLastIndex(o => o.AtMs <= opening.AtMs);
        openings.Insert(at + 1, opening);
    }

    /// <summary>Finishes the openings that have settled, oldest first.</summary>
    public List<ContainerResult> Tick(long nowMs)
    {
        var results = new List<ContainerResult>();
        while (openings.Count > 0 && nowMs - openings[0].AtMs >= SettleMs)
        {
            var opening = openings[0];
            openings.RemoveAt(0);
            results.Add(Finish(opening));
        }

        notices.RemoveAll(n => nowMs - n.Notice.AtMs > KeepMs);
        defeats.RemoveAll(d => nowMs - d.AtMs > KeepMs);
        return results;
    }

    /// <summary>Drops everything (a Record in toggle changed, sharing turned off).</summary>
    public void Clear()
    {
        notices.Clear();
        openings.Clear();
        defeats.Clear();
    }

    private static bool InWindow(ContainerOpening opening, ContainerNotice notice) =>
        notice.VisitId == opening.VisitId &&
        notice.AtMs - opening.AtMs is >= -FieldworkRows.ContainerBeforeMs and <= FieldworkRows.ContainerAfterMs;

    private ContainerResult Finish(ContainerOpening opening)
    {
        byte flags = 0;
        var matched = new List<(ContainerNotice, int)>();
        foreach (var held in notices.OrderBy(n => n.Notice.AtMs))
        {
            var notice = held.Notice;
            if (!InWindow(opening, notice))
                continue;
            if (held.Claimed)
            {
                flags |= FieldworkRows.ContainerFlagShared;
                continue;
            }

            var gap = Math.Abs(notice.AtMs - opening.AtMs);
            var nearerElsewhere = false;
            foreach (var other in openings)
            {
                if (!InWindow(other, notice))
                    continue;
                flags |= FieldworkRows.ContainerFlagShared;
                if (Math.Abs(notice.AtMs - other.AtMs) < gap)
                    nearerElsewhere = true;
            }

            if (nearerElsewhere)
                continue;
            held.Claimed = true;
            matched.Add((notice, (int)(notice.AtMs - opening.AtMs)));
        }

        foreach (var (visit, at) in defeats)
            if (visit == opening.VisitId && at - opening.AtMs is >= -FieldworkRows.ContainerBeforeMs and <= FieldworkRows.ContainerAfterMs)
                flags |= FieldworkRows.ContainerFlagDefeatNear;

        return new ContainerResult(opening, matched.Count == 0 ? null : Record(opening, matched, flags), matched, flags);
    }

    private static Observation Record(ContainerOpening opening, List<(ContainerNotice Notice, int Ms)> matched, byte flags)
    {
        var coffer = opening.Kind == FieldworkRows.ContainerCoffer;
        return opening.Context with
        {
            Kind = ObservationKind.ContainerOpened,
            ContainerKind = opening.Kind,
            ContainerItemId = coffer ? null : opening.Id,
            GameId = coffer ? opening.Id : null,
            Place = opening.Place,
            X = coffer ? opening.Position?.X : null,
            Y = coffer ? opening.Position?.Y : null,
            Z = coffer ? opening.Position?.Z : null,
            ReceivedItems = matched.Select(m => new[] { (int)m.Notice.ItemId, (int)m.Notice.Quantity }).ToArray(),
            ContainerNoticeMs = matched.Select(m => m.Ms).ToArray(),
            ContainerFlags = flags
        };
    }

#if XIVFORAYS_DEV
    /// <summary>
    /// Dev-only debug line for a raw lockbox count change (numbers only): the lockbox item id, the quantities before
    /// and after summed over the slots the batch changed, the net change and the place.
    /// </summary>
    public static string DevCountLine(uint itemId, IEnumerable<SlotChange> changes, byte place)
    {
        var list = changes.ToList();
        var before = list.Where(c => c.ItemBefore == itemId).Sum(c => c.QuantityBefore);
        var after = list.Where(c => c.ItemAfter == itemId).Sum(c => c.QuantityAfter);
        return string.Format(CultureInfo.InvariantCulture,
            "[dev fieldwork] container count item {0} before {1} after {2} net {3} place {4}", itemId, before, after,
            after - before, place);
    }

    /// <summary>Dev-only debug line for a finished opening: what was matched (item, quantity, ms from the opening).</summary>
    public static string DevResultLine(ContainerResult result)
    {
        var loot = result.Matched.Count == 0
            ? "none (not recorded)"
            : string.Join(" ", result.Matched.Select(m => string.Format(CultureInfo.InvariantCulture, "{0}x{1}@{2}ms",
                m.Notice.ItemId, m.Notice.Quantity, m.Ms)));
        return string.Format(CultureInfo.InvariantCulture,
            "[dev fieldwork] container opened kind {0} id {1} place {2} loot {3} flags {4}",
            result.Opening.Kind, result.Opening.Id, result.Opening.Place, loot, result.Flags);
    }
#endif
}

/// <summary>One raw inventory slot change (Dalamud IGameInventory.InventoryChangedRaw): the slot's item and quantity before and after (0 for empty).</summary>
internal readonly record struct SlotChange(uint ItemBefore, int QuantityBefore, uint ItemAfter, int QuantityAfter);

/// <summary>
/// Lockbox count changes from one batch of raw inventory slot changes (one frame). The net change of each lockbox is
/// summed over EVERY container the batch names (inventory, saddlebag, retainer, armoury), so a box moved between
/// containers nets to 0 and is never an opening. No baseline read of the inventory is needed.
/// </summary>
internal static class LockboxChanges
{
    /// <summary>The net change per lockbox item id in this batch (lockboxes with no net change are left out).</summary>
    public static Dictionary<uint, int> Net(IEnumerable<SlotChange> changes)
    {
        var net = new Dictionary<uint, int>();
        foreach (var c in changes)
        {
            if (FieldworkRows.IsLockbox(c.ItemBefore))
                net[c.ItemBefore] = net.GetValueOrDefault(c.ItemBefore) - c.QuantityBefore;
            if (FieldworkRows.IsLockbox(c.ItemAfter))
                net[c.ItemAfter] = net.GetValueOrDefault(c.ItemAfter) + c.QuantityAfter;
        }

        foreach (var id in net.Where(kv => kv.Value == 0).Select(kv => kv.Key).ToList())
            net.Remove(id);
        return net;
    }

    /// <summary>True when the batch touches a lockbox at all (cheap pre-check).</summary>
    public static bool Touches(SlotChange c) => FieldworkRows.IsLockbox(c.ItemBefore) || FieldworkRows.IsLockbox(c.ItemAfter);

    /// <summary>An opening is a net drop of exactly one (a drop of more is a stack discarded or sold).</summary>
    public static bool IsOpening(int net) => net == -1;
}

/// <summary>
/// Coffer opened (containerKind 2): the player's target was a tracked coffer, and that coffer then left the object
/// table no more than <see cref="FieldworkRows.CofferTargetMs"/> after it was last targeted, with the player within
/// <see cref="FieldworkRows.CofferInteractRange"/> of its last seen position. Read only: the target and the object
/// table are only read. The loot notices are then matched by <see cref="ContainerMatcher"/>.
/// </summary>
internal sealed class CofferWatch
{
    private (ulong ObjectId, uint BaseId, Vector3 Position, long TargetMs)? last;

    /// <summary>The player's target is this tracked coffer now.</summary>
    public void Targeted(ulong objectId, uint baseId, Vector3 position, long nowMs) =>
        last = (objectId, baseId, position, nowMs);

    /// <summary>
    /// After each object table sample: the opened coffer (base id and its last position) when the last targeted coffer
    /// is gone from the table in time and in range, else null.
    /// </summary>
    public (uint BaseId, Vector3 Position)? Sample(Func<ulong, bool> stillInTable, Vector3 player, long nowMs)
    {
        if (last is not { } watched)
            return null;
        var age = nowMs - watched.TargetMs;
        if (stillInTable(watched.ObjectId))
        {
            if (age > FieldworkRows.CofferTargetMs)
                last = null;
            return null;
        }

        last = null;
        return age <= FieldworkRows.CofferTargetMs && Vector3.Distance(player, watched.Position) <= FieldworkRows.CofferInteractRange
            ? (watched.BaseId, watched.Position)
            : null;
    }

    public void Clear() => last = null;
}
