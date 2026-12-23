using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

public class HardeningTests
{
#if XIVFORAYS_DEV
    [Fact]
    public void Stalled_writer_keeps_the_newest_lines_in_fifo_order()
    {
        var queue = new Queue<LineAppender.Line>();
        for (var i = 0; i < LineAppender.Capacity + 2; i++)
            Assert.Equal(i >= LineAppender.Capacity, LineAppender.Enqueue(queue, new("1", i.ToString(), "2")));

        Assert.Equal(Enumerable.Range(2, LineAppender.Capacity).Select(i => i.ToString()), queue.Select(l => l.Text));
    }
#endif

    private static Observation Defeat(long at) => new()
    {
        Kind = ObservationKind.SelfDefeat, TerritoryId = 827, ObservedAtMs = at, DefeatBy = 1
    };

    [Fact]
    public void Missed_callbacks_drop_in_arrival_order_even_with_equal_times_and_completed_keys()
    {
        var warnings = new List<string>();
        var queue = new ExpQueue(new BufferWarnings(warnings.Add, () => 0));
        var defeat = Defeat(100);
        var first = queue.DefeatNotice(defeat);
        var second = queue.DefeatNotice(defeat);
        queue.DefeatFinished(second, defeat);
        var third = queue.DefeatNotice(defeat);
        for (var i = 0; i < ExpQueue.MaxUnresolved - 1; i++)
            queue.DefeatNotice(defeat);

        Assert.Single(warnings);
        queue.DefeatFinished(first, defeat);
        Assert.Equal(ExpQueue.MaxUnresolved, queue.UnresolvedCount);
        queue.DefeatFinished(third, defeat);
        Assert.Equal(ExpQueue.MaxUnresolved - 1, queue.UnresolvedCount);
        queue.Clear();
        Assert.Equal(0, queue.UnresolvedCount);
    }

    [Fact]
    public void Stranded_keys_expire_without_another_notice_and_ignore_late_completions()
    {
        var queue = new ExpQueue();
        var old = queue.DefeatNotice(Defeat(10));
        var fresh = queue.DefeatNotice(Defeat(11));
        queue.ExpireDefeats(10 + ExpQueue.UnresolvedLifetimeMs);
        queue.DefeatFinished(old, Defeat(10));
        Assert.Equal(1, queue.UnresolvedCount);
        queue.DefeatFinished(fresh, Defeat(11));
        Assert.Equal(0, queue.UnresolvedCount);
    }

    [Fact]
    public void Full_linker_can_hand_off_one_more_defeat_without_losing_a_callback()
    {
        var warnings = new List<string>();
        var queue = new ExpQueue(new BufferWarnings(warnings.Add));
        var linker = new DropLinker { DefeatDone = queue.DefeatFinished };
        for (var i = 0; i <= DropLinker.MaxPending; i++)
        {
            var defeat = Defeat(100 + i);
            linker.Defeat(defeat, null, (_, _, _, _) => null, _ => { }, queue.DefeatNotice(defeat));
        }
        Assert.Equal(DropLinker.MaxPending, queue.UnresolvedCount);
        linker.Tick(10_000, (_, _, _, _) => null, _ => { });
        Assert.Equal(0, queue.UnresolvedCount);
        Assert.Empty(warnings);
    }

    [Fact]
    public void Stalled_light_gains_drop_oldest_and_share_the_warning_interval()
    {
        long clock = 0;
        var lines = new List<string>();
        var warnings = new BufferWarnings(lines.Add, () => clock);
        var pending = new List<PendingGain>();
        for (var i = 0; i < GainRecords.MaxPending + 3; i++)
            GainRecords.Enqueue(pending, new(i, i + 1800, new Observation(), null, 9020, 1, []), warnings);
        Assert.Equal(Enumerable.Range(3, GainRecords.MaxPending).Select(i => (long)i), pending.Select(g => g.NoticeMs));
        Assert.Single(lines);

        clock = 59_999;
        var queue = new ExpQueue(warnings);
        queue.DefeatNotice(Defeat(1));
        queue.ExpireDefeats(1 + ExpQueue.UnresolvedLifetimeMs);
        Assert.Single(lines);
        clock++;
        GainRecords.Enqueue(pending, pending[^1], warnings);
        Assert.Equal(2, lines.Count);
    }

    [Fact]
    public void Failed_reward_emission_still_expires_all_four_notice_lists()
    {
        var tracker = new FateRewardTracker();
        var end = new Observation { Kind = ObservationKind.FateEnded, GameId = 1, Outcome = FateOutcome.Success,
            ObservedAtMs = 100, TerritoryId = 827 };
        tracker.NoteEnd(end, null, true, null, null, 1);
        foreach (var at in new long[] { 100, 101 })
        {
            tracker.NoteLoot(end with { Kind = ObservationKind.Loot, GameId = 2, ObservedAtMs = at });
            tracker.NoteInventoryFull(end.VisitId, at);
            tracker.NoteCapped(end.VisitId, 3, at);
            tracker.NoteUnique(end.VisitId, at);
        }
        Assert.Equal(8, tracker.NoticeCount);
        Assert.Throws<InvalidOperationException>(() => tracker.Tick(101 + FateRewardTracker.KeepLootMs,
            _ => throw new InvalidOperationException()));
        Assert.Equal(4, tracker.NoticeCount);
        tracker.Tick(102 + FateRewardTracker.KeepLootMs, _ => { });
        Assert.Equal(0, tracker.NoticeCount);
    }

    [Fact]
    public void Failed_start_releases_lease_then_unwinds_once_despite_stop_and_log_errors()
    {
        var order = new List<int>();
        var lifetime = new PluginLifetime(() => order.Add(1), _ => throw new InvalidOperationException());
        var failure = new InvalidOperationException();
        lifetime.OnStop(() => order.Add(4));
        Assert.Same(failure, Assert.Throws<InvalidOperationException>(() => lifetime.Start(() =>
        {
            lifetime.OnStop(() => order.Add(3));
            lifetime.OnStop(() => { order.Add(2); throw new InvalidOperationException(); });
            throw failure;
        })));
        Assert.True(lifetime.IsDisposed);
        lifetime.Dispose();
        Assert.Equal(new[] { 1, 2, 3, 4 }, order);
    }

    [Fact]
    public void Debug_reuses_formatted_rows_until_refresh_or_scope_change()
    {
        var scans = 0;
        var enemy = new EnemyPosition { Level = 1, TimeStamp = 0 };
        var table = new DebugEnemyTable(() =>
        {
            scans++;
            return new() { [1] = enemy };
        });
        var first = table.Rows(0, Guid.Empty, 1, true);
        enemy.Level++;
        Assert.Same(first, table.Rows(999, Guid.Empty, 1, true));
        Assert.Equal("1", Assert.Single(first)[3]);
        Assert.Equal(1, scans);
        var next = table.Rows(1000, Guid.Empty, 1, true);
        Assert.Equal("2", Assert.Single(next)[3]);
        Assert.Equal(15, next[0].Length);
        Assert.NotSame(next, table.Rows(1001, Guid.Empty, 2, true));
        var visit = new Guid(1, 0, 0, new byte[8]);
        table.Rows(1002, visit, 2, true);
        Assert.Equal(4, scans);
        Assert.Empty(table.Rows(1003, visit, 2, false));
        Assert.Single(table.Rows(1004, visit, 2, true));
        Assert.Equal(5, scans);
    }
}
