using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>
/// One exchange notice (row id path or English fallback). <paramref name="AtMs"/> is the Unix time of the notice;
/// <paramref name="MonoMs"/> is the plugin's monotonic clock (Environment.TickCount64), used for every window and expiry.
/// </summary>
internal readonly record struct ContainerNotice(Guid VisitId, uint SourceItem, uint ItemId, uint Quantity, long AtMs,
    long MonoMs, bool Discarded);

/// <summary>
/// One lockbox opening (a net count drop of exactly one). <paramref name="Context"/> is the context captured at the
/// opening in its own visit: in Eureka and Bozja the shared context, in Kugane only <see cref="KuganeRecords.Basis"/> (no native
/// read). Its ObservedAtMs is the opening time.
/// </summary>
internal sealed record ContainerOpening(Observation Context, uint LockboxId, byte Place, long MonoMs)
{
    public long AtMs => Context.ObservedAtMs;
    public Guid VisitId => Context.VisitId;
}

/// <summary>A finished opening: the kind 26 record (null when no loot notice matched: then nothing is recorded).</summary>
internal sealed record ContainerResult(ContainerOpening Opening, Observation? Record, IReadOnlyList<(ContainerNotice Notice, int Ms)> Matched, byte Flags);

/// <summary>
/// Kind 26 container opened (field work P4, job 0056C), the pure matching. An opening is matched with exchange notices
/// for that lockbox and visit from <see cref="FieldworkRows.ContainerBeforeMs"/> before it to
/// <see cref="FieldworkRows.ContainerAfterMs"/> after it (the order of the inventory change and the notices is not
/// known, so both are allowed). A notice inside the windows of two openings goes to the nearer one in time (the
/// earlier on a tie) and both records get flag 1. An opening is finished only when no later opening can still claim one
/// of its notices (ContainerAfterMs + ContainerBeforeMs after it), so the choice never depends on timing. An opening
/// with no notice (a box discarded, sold, moved to another container) records nothing.
/// <para>Every window and expiry uses the monotonic clock; each list keeps at most <see cref="MaxHeld"/> entries (the
/// oldest goes first). Not thread safe: the plugin calls it on the framework thread only.</para>
/// </summary>
internal sealed class ContainerMatcher
{
    private sealed class HeldNotice(ContainerNotice notice)
    {
        public ContainerNotice Notice { get; set; } = notice;
        public bool Claimed { get; set; }
    }

    /// <summary>The most notices, defeats and pending openings kept at once (each list on its own).</summary>
    public const int MaxHeld = 64;

    private readonly List<HeldNotice> notices = new();
    private readonly List<ContainerOpening> openings = new();
    private readonly List<(Guid VisitId, long MonoMs)> defeats = new();

    /// <summary>How long an opening waits before it is finished.</summary>
    public const long SettleMs = FieldworkRows.ContainerAfterMs + FieldworkRows.ContainerBeforeMs;

    /// <summary>Notices and defeats are kept this long (an opening can look back this far when it is finished).</summary>
    public const long KeepMs = SettleMs + FieldworkRows.ContainerBeforeMs + FieldworkRows.ContainerAfterMs;

    public int PendingCount => openings.Count;

    public int NoticeCount => notices.Count;

    public int DefeatCount => defeats.Count;

    public void Exchange(Guid visit, uint sourceItem, uint itemId, uint quantity, long atMs, long monoMs,
        bool discarded = false)
    {
        if (!FieldworkRows.IsLockbox(sourceItem) || itemId == 0 || FieldworkRows.IsLockbox(itemId) || quantity == 0)
            return;
        Prune(monoMs);
        if (notices.Count >= MaxHeld)
            notices.RemoveAt(0);
        notices.Add(new HeldNotice(new ContainerNotice(visit, sourceItem, itemId, quantity, atMs, monoMs, discarded)));
    }

    /// <summary>A separate inventory-full line can mark the latest exchange of the same result in this visit.</summary>
    public void Discard(Guid visit, uint itemId, long monoMs, uint? sourceItem = null)
    {
        var held = notices.FindLast(n => !n.Claimed && n.Notice.VisitId == visit && n.Notice.ItemId == itemId &&
            (sourceItem == null || n.Notice.SourceItem == sourceItem) &&
            monoMs - n.Notice.MonoMs is >= 0 and <= FieldworkRows.ContainerAfterMs);
        if (held != null)
            held.Notice = held.Notice with { Discarded = true };
    }

    /// <summary>A defeat notice (any category): only used for flags 2 and 4.</summary>
    public void Defeat(Guid visit, long monoMs)
    {
        Prune(monoMs);
        if (defeats.Count >= MaxHeld)
            defeats.RemoveAt(0);
        defeats.Add((visit, monoMs));
    }

    public void Opened(ContainerOpening opening)
    {
        if (openings.Count >= MaxHeld)
            openings.RemoveAt(0);
        var at = openings.FindLastIndex(o => o.MonoMs <= opening.MonoMs);
        openings.Insert(at + 1, opening);
    }

    /// <summary>Finishes the openings that have settled, oldest first.</summary>
    public List<ContainerResult> Tick(long monoNow)
    {
        var results = new List<ContainerResult>();
        while (openings.Count > 0 && monoNow - openings[0].MonoMs >= SettleMs)
        {
            var opening = openings[0];
            openings.RemoveAt(0);
            results.Add(Finish(opening));
        }

        Prune(monoNow);
        return results;
    }

    /// <summary>Drops everything (a Record in toggle or the Kugane opt-in changed, sharing turned off).</summary>
    public void Clear()
    {
        notices.Clear();
        openings.Clear();
        defeats.Clear();
    }

    private void Prune(long monoNow)
    {
        notices.RemoveAll(n => monoNow - n.Notice.MonoMs > KeepMs);
        defeats.RemoveAll(d => monoNow - d.MonoMs > KeepMs);
    }

    private static bool InWindow(ContainerOpening opening, ContainerNotice notice) =>
        notice.VisitId == opening.VisitId && notice.SourceItem == opening.LockboxId &&
        notice.MonoMs - opening.MonoMs is >= -FieldworkRows.ContainerBeforeMs and <= FieldworkRows.ContainerAfterMs;

    private ContainerResult Finish(ContainerOpening opening)
    {
        byte flags = 0;
        var matched = new List<(ContainerNotice, int)>();
        foreach (var held in notices.OrderBy(n => n.Notice.MonoMs))
        {
            var notice = held.Notice;
            if (!InWindow(opening, notice))
                continue;
            if (held.Claimed)
            {
                flags |= FieldworkRows.ContainerFlagShared;
                continue;
            }

            var gap = Math.Abs(notice.MonoMs - opening.MonoMs);
            var nearerElsewhere = false;
            foreach (var other in openings)
            {
                if (!InWindow(other, notice))
                    continue;
                flags |= FieldworkRows.ContainerFlagShared;
                if (Math.Abs(notice.MonoMs - other.MonoMs) < gap)
                    nearerElsewhere = true;
            }

            if (nearerElsewhere)
                continue;
            held.Claimed = true;
            if (notice.Discarded)
                flags |= FieldworkRows.ContainerFlagInventoryFull;
            matched.Add((notice, (int)(notice.AtMs - opening.AtMs)));
        }

        foreach (var (visit, mono) in defeats)
        {
            if (visit != opening.VisitId)
                continue;
            if (mono - opening.MonoMs is >= -FieldworkRows.ContainerBeforeMs and <= FieldworkRows.ContainerAfterMs)
                flags |= FieldworkRows.ContainerFlagDefeatNear;
            foreach (var (notice, _) in matched)
                if (Math.Abs(notice.MonoMs - mono) <= FieldworkRows.ContainerDefeatNoticeMs)
                    flags |= FieldworkRows.ContainerFlagNoticeNearDefeat;
        }

        return new ContainerResult(opening, matched.Count == 0 ? null : Record(opening, matched, flags), matched, flags);
    }

    private static Observation Record(ContainerOpening opening, List<(ContainerNotice Notice, int Ms)> matched, byte flags)
    {
        var received = matched.Where(m => !m.Notice.Discarded).ToArray();
        var items = received.Select(m => new[] { (int)m.Notice.ItemId, (int)m.Notice.Quantity }).ToArray();
        var offsets = received.Select(m => m.Ms).ToArray();
        if (opening.Place == FieldworkRows.PlaceKugane)
            return KuganeRecords.Build(opening.Context, opening.LockboxId, items, offsets, flags);
        return opening.Context with
        {
            Kind = ObservationKind.ContainerOpened,
            ContainerKind = FieldworkRows.ContainerLockbox,
            ContainerItemId = opening.LockboxId,
            Place = opening.Place,
            ReceivedItems = items,
            ContainerNoticeMs = offsets,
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
            after - before, place) + ObserverSeq.Stamp();
    }

    /// <summary>Dev-only debug line for a finished opening: what was matched (item, quantity, ms from the opening).</summary>
    public static string DevResultLine(ContainerResult result)
    {
        var loot = result.Matched.Count == 0
            ? "none (not recorded)"
            : string.Join(" ", result.Matched.Select(m => string.Format(CultureInfo.InvariantCulture, "{0}x{1}@{2}ms{3}",
                m.Notice.ItemId, m.Notice.Quantity, m.Ms, m.Notice.Discarded ? " discarded" : "")));
        return string.Format(CultureInfo.InvariantCulture,
            "[dev fieldwork] container opened kind {0} id {1} place {2} loot {3} flags {4}",
            FieldworkRows.ContainerLockbox, result.Opening.LockboxId, result.Opening.Place, loot, result.Flags) + ObserverSeq.Stamp();
    }
#endif
}

/// <summary>
/// The Kugane kind 26 payload (opt-in "Record lockbox openings in Kugane"). Built from explicit fields only: kind,
/// observedAtMs, visitId, territoryId (628), mapId (a plain client read: the server's typed path needs it), place,
/// containerKind, containerItemId, receivedItems, containerNoticeMs, containerFlags. Never weather, levels or a
/// position, and nothing that needs a native game call. <see cref="IsAllowed"/> is also enforced at the upload queue.
/// </summary>
internal static class KuganeRecords
{
    /// <summary>The opening's context in Kugane: time, visit, territory and map only.</summary>
    public static Observation Basis(long atMs, Guid visitId, uint mapId) => new()
    {
        ObservedAtMs = atMs,
        VisitId = visitId,
        TerritoryId = FieldworkRows.Kugane,
        MapId = mapId
    };

    public static Observation Build(Observation basis, uint lockboxId, int[][] receivedItems, int[] noticeMs, byte flags) => new()
    {
        Kind = ObservationKind.ContainerOpened,
        ObservedAtMs = basis.ObservedAtMs,
        VisitId = basis.VisitId,
        TerritoryId = FieldworkRows.Kugane,
        MapId = basis.MapId,
        Place = FieldworkRows.PlaceKugane,
        ContainerKind = FieldworkRows.ContainerLockbox,
        ContainerItemId = lockboxId,
        ReceivedItems = receivedItems,
        ContainerNoticeMs = noticeMs,
        ContainerFlags = flags
    };

    /// <summary>
    /// The lockbox upload queue gate for Kugane: a record with territoryId 628 is accepted here only when it is a Kugane kind 26
    /// record that has exactly the allowed fields (anything else set means it is dropped).
    /// </summary>
    public static bool IsAllowed(Observation o) =>
        o.Kind == ObservationKind.ContainerOpened && o.TerritoryId == FieldworkRows.Kugane &&
        o.Place == FieldworkRows.PlaceKugane && o.ContainerKind == FieldworkRows.ContainerLockbox &&
        o.ContainerItemId is { } id && FieldworkRows.IsLockbox(id) && o.ReceivedItems != null && o.ContainerNoticeMs != null &&
        o.ContainerFlags is { } flags && WellFormedLoot(o.ReceivedItems, o.ContainerNoticeMs, flags) &&
        o == Build(Basis(o.ObservedAtMs, o.VisitId, o.MapId), id, o.ReceivedItems, o.ContainerNoticeMs, o.ContainerFlags.Value);

    /// <summary>One notice time per item. An empty list requires the inventory-full flag.</summary>
    private static bool WellFormedLoot(int[][] items, int[] noticeMs, byte flags)
    {
        if (noticeMs.Length != items.Length ||
            items.Length == 0 && (flags & FieldworkRows.ContainerFlagInventoryFull) == 0)
            return false;
        foreach (var entry in items)
            if (entry is not { Length: 2 } || entry[0] <= 0 || entry[1] <= 0)
                return false;
        return true;
    }
}

/// <summary>One raw inventory slot change (Dalamud IGameInventory.InventoryChangedRaw): the slot's item and quantity before and after (0 for empty).</summary>
internal readonly record struct SlotChange(uint ItemBefore, int QuantityBefore, uint ItemAfter, int QuantityAfter);

/// <summary>
/// Net changes across the four main bags. A mixed batch can be a transfer to storage.
/// </summary>
internal static class LockboxChanges
{
    public static bool IsBag(uint container) => container <= 3;

    public static void ReadBatch<T>(byte place, IReadOnlyCollection<T> events, Func<T, bool> inBag,
        Action<IReadOnlyCollection<T>> noteGains, Action<IReadOnlyCollection<T>, byte> readBoxes)
    {
        if (place is not (FieldworkRows.PlaceEureka or FieldworkRows.PlaceKugane or FieldworkRows.PlaceBozja))
            return;
        noteGains(events);
        if (events.All(inBag))
            readBoxes(events, place);
    }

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

// Bunny coffer notices and local loot are matched separately by the kind 29 tracker.
