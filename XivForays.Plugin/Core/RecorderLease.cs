using System;
using System.Threading;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

internal enum LeaseState { Holder, Standby, FailOpen }

/// <summary>
/// One copy of the plugin records per game process (job 1508G). The lease is two plain numbers in a process-wide
/// slot (an AppDomain data entry holding a long[2]: owner token, last renew in clock ms), changed with Interlocked
/// compare-and-swap. No kernel objects, no names, nothing about the character or account. A copy that cannot use the
/// slot fails open (records as before).
/// </summary>
internal sealed class RecorderLease : IDisposable
{
    internal const long RenewMs = 1000;
    internal const long RetryMs = 2000;
    internal const long StaleMs = 10000;
    internal const int StaleChecksNeeded = 2;
    /// <summary>A gap between this copy's own ticks at or above this is a process hitch, not a dead holder. Slower than the retry interval, so slow frames still recover.</summary>
    internal const long HitchMs = 5000;
    private const string SlotKey = "XivForays.RecorderLease.v1";

    private readonly Func<long> clock;
    private readonly Action<string>? warn;
    private readonly long token;
    private long[]? slot;
    private long lastAction;
    private long previousTick;
    private int staleChecks;
    private long staleOwner;
    private volatile bool disposed;
    private volatile LeaseState state = LeaseState.Standby;
    private int takeovers;
    private bool gaveUp;

    public RecorderLease(Func<long[]> openSlot, Func<long> clock, Action<string>? warn = null, long? token = null)
    {
        this.clock = clock;
        this.warn = warn;
        this.token = token ?? NewToken();
        try
        {
            slot = openSlot();
            if (slot.Length != 2)
                throw new InvalidOperationException("lease slot has an unexpected shape");
            previousTick = clock();
            TryAcquire(previousTick, initial: true);
        }
        catch (Exception ex)
        {
            FailOpen(ex);
        }
    }

    /// <summary>Raised when this copy takes the lease over from another copy (not on the first acquire).</summary>
    public event Action? TookOver;

    /// <summary>Raised when this copy was holder and finds another copy owns the lease now.</summary>
    public event Action? Lost;

    /// <summary>Raised (before Lost) when this copy gives the lease up itself because it left the zones it records, not because another copy displaced it.</summary>
    public event Action? GaveUp;

    public LeaseState State => state;
    public int Takeovers => Volatile.Read(ref takeovers);

    /// <summary>The gate: false only while another copy holds the lease.</summary>
    public bool Recording => !disposed && state switch
    {
        LeaseState.FailOpen => true,
        LeaseState.Holder => slot is not { } current || Interlocked.Read(ref current[0]) == token, // current ownership, not the cached state
        // Standby only means another LIVE copy owns the slot. A free slot admits (a copy that gave the lease up on leaving a
        // recorded zone must still flush what the visit left behind); at worst two copies both admit for a moment.
        _ => slot is not { } free || Interlocked.Read(ref free[0]) == 0,
    };

    /// <summary>The slot every real copy in this game process shares (created once, under a lock).</summary>
    internal static long[] OpenSlot(string? key = null)
    {
        var domain = AppDomain.CurrentDomain;
        var name = key ?? SlotKey;
        lock (domain)
        {
            var existing = domain.GetData(name);
            if (existing is long[] slot)
                return slot;
            if (existing != null)
                throw new InvalidOperationException("lease slot has an unexpected type");
            var created = new long[2];
            domain.SetData(name, created);
            return created;
        }
    }

    /// <summary>Called every frame; does work once per second (holder) or two seconds (standby).</summary>
    /// <param name="eligible">False while this copy would not record anyway (data sharing off): it neither takes nor keeps the lease, so it cannot block an opted-in copy.</param>
    public void Tick(bool eligible = true)
    {
        if (disposed || state == LeaseState.FailOpen)
            return;
        try
        {
            if (!eligible)
            {
                ReleaseIfHolder();
                previousTick = clock();
                return;
            }
            var now = clock();
            var ownGap = now - previousTick;
            previousTick = now;
            if (state == LeaseState.Holder)
            {
                if (now - lastAction >= RenewMs)
                    Renew(now);
            }
            else if (now - lastAction >= RetryMs)
                TryAcquire(now, initial: false, ownGap);
        }
        catch (Exception ex)
        {
            FailOpen(ex);
        }
    }

    /// <summary>Marks this copy disposed first (a leaked frame handler can never take the lease again), then hands the lease over at once.</summary>
    public void Dispose()
    {
        disposed = true;
        var s = slot;
        if (s == null)
            return;
        Interlocked.CompareExchange(ref s[0], 0, token);
        if (state == LeaseState.Holder)
            state = LeaseState.Standby;
    }

    private void TryAcquire(long now, bool initial, long ownGap = 0)
    {
        var s = slot!;
        var seen = Interlocked.Read(ref s[0]);
        var won = false;
        if (seen == token)
            won = true;
        else if (seen == 0)
        {
            won = Interlocked.CompareExchange(ref s[0], token, 0) == 0;
            staleChecks = 0;
        }
        else if (!initial && now - Interlocked.Read(ref s[1]) >= StaleMs && ownGap < HitchMs)
        {
            // Stale only when our own previous tick was recent (a hitch that paused every copy is not a death),
            // and only after consecutive stale checks.
            // The checks must be about the same owner: a copy that has just won still shows the old timestamp for a moment.
            staleChecks = staleOwner == seen ? staleChecks + 1 : 1;
            staleOwner = seen;
            if (staleChecks >= StaleChecksNeeded)
            {
                // Ownership first, timestamp only after winning: a loser must never refresh the winner's clock.
                won = Interlocked.CompareExchange(ref s[0], token, seen) == seen;
                staleChecks = 0;
            }
        }
        else
            staleChecks = 0;
        lastAction = now;
        if (won && disposed)
        {
            Interlocked.CompareExchange(ref s[0], 0, token);
            return;
        }
        if (!won)
        {
            state = LeaseState.Standby;
            if (seen != 0 && seen != token)
                gaveUp = false; // another owner was seen: a later takeover is a real takeover, not taking our own free lease back
            return;
        }
        Interlocked.Exchange(ref s[1], now);
        var wasStandby = state == LeaseState.Standby;
        var voluntary = gaveUp;
        gaveUp = false;
        if (wasStandby && !initial && !voluntary)
        {
            // Callback first, gate open after: a record made once the gate is open already carries the new visit id.
            Interlocked.Increment(ref takeovers);
            TookOver?.Invoke();
        }
        state = LeaseState.Holder;
    }

    private void ReleaseIfHolder()
    {
        if (state != LeaseState.Holder)
            return;
        var s = slot!;
        var released = Interlocked.CompareExchange(ref s[0], 0, token) == token;
        state = LeaseState.Standby;
        lastAction = 0;
        if (released)
        {
            gaveUp = true;
            GaveUp?.Invoke();
        }
        // else: another copy displaced us before this tick; that is a loss, not a release, and authorizes no flush
        Lost?.Invoke();
    }

    private void Renew(long now)
    {
        var s = slot!;
        lastAction = now;
        if (Interlocked.Read(ref s[0]) == token)
        {
            Interlocked.Exchange(ref s[1], now);
            if (Interlocked.Read(ref s[0]) == token)
                return; // still ours after the write (a takeover between the check and the write is caught here)
        }
        state = LeaseState.Standby;
        Lost?.Invoke();
    }

    private void FailOpen(Exception ex)
    {
        state = LeaseState.FailOpen;
        var s = slot;
        slot = null;
        try { if (s != null) Interlocked.CompareExchange(ref s[0], 0, token); } catch (Exception) { } // never leave a token behind
        try { warn?.Invoke($"Recorder lease unavailable, recording as normal ({ex.GetType().Name})"); } catch (Exception) { }
    }

    private static long NewToken()
    {
        long value;
        do
            value = Random.Shared.NextInt64();
        while (value == 0);
        return value;
    }
}

/// <summary>
/// Visits this copy recorded in (job 1508G). When the copy gives the lease up on leaving its zones, the visit-end flush of
/// those visits (open death, pending EXP, bursts) must still queue even if another copy has taken the lease within the
/// second before the flush runs. Bounded; fresh capture is never authorized by this.
/// </summary>
internal sealed class FlushAuthorization
{
    private const int Keep = 8;
    private readonly object gate = new();
    private readonly System.Collections.Generic.Queue<Guid> visits = new();

    public void Add(Guid visit)
    {
        lock (gate)
        {
            if (visits.Contains(visit))
                return;
            visits.Enqueue(visit);
            while (visits.Count > Keep)
                visits.Dequeue();
        }
    }

    public bool Allows(Guid visit)
    {
        lock (gate)
            return visits.Contains(visit);
    }
}

/// <summary>The standby backstop used where a record is about to be queued (pure, so it is testable).</summary>
internal static class RecorderGate
{
    /// <summary>Admission of one record: the normal gate, or a visit-end flush of a visit this copy recorded in and then gave up.</summary>
    public static bool AdmitRecord(RecorderLease? lease, bool pluginDisposed, FlushAuthorization? flush, Guid recordVisit) =>
        !pluginDisposed && (Admit(lease) || (flush?.Allows(recordVisit) ?? false));

    public static bool Admit(RecorderLease? lease, bool pluginDisposed = false) => !pluginDisposed && (lease == null || lease.Recording);
}
