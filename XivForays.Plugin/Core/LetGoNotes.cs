using System;
using System.Collections.Generic;
using System.Numerics;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>
/// Kind 41: an enemy that was after someone, got at least <see cref="MinYalms"/> from where the fight began, and then had no
/// target for two scans while alive. It is told only whether there is a target, never which.
/// </summary>
internal sealed class LetGoNotes(bool on)
{
    public const int MaxPerVisit = 300;
    public const float MinYalms = 10f;
    public const long LostMs = 400;
    private readonly Dictionary<Guid, Chase> chases = new();
    private readonly List<Guid> gone = new();
    private int sent;

    public Observation? See(Observation context, Guid track, uint gameId, uint layoutId, Vector3 position, Vector3? home,
        bool alive, bool hasTarget)
    {
        if (!on)
            return null;
        var now = context.ObservedAtMs;
        if (!alive)
        {
            chases.Remove(track);
            return null;
        }

        if (!chases.TryGetValue(track, out var chase))
        {
            if (hasTarget)
                chases[track] = new Chase(position, now) { SeenMs = now };
            return null;
        }

        chase.SeenMs = now;
        if (hasTarget)
        {
            chase.Lost = null;
            chase.Farthest = MathF.Max(chase.Farthest, Flat(position, chase.From));
            return null;
        }

        if (chase.Lost is not { } lost)
        {
            chase.Lost = (position, now);
            chase.Farthest = MathF.Max(chase.Farthest, Flat(position, chase.From));
            return null;
        }

        if (now - lost.AtMs < LostMs)
            return null;
        chases.Remove(track);
        if (chase.Farthest < MinYalms || sent >= MaxPerVisit)
            return null;
        sent++;
        return context with
        {
            Kind = ObservationKind.EnemyLetGo,
            GameId = gameId,
            EnemyTrackId = track,
            LayoutId = layoutId == 0 ? null : layoutId,
            X = lost.At.X,
            Y = lost.At.Y,
            Z = lost.At.Z,
            HomePosition = home is { } spawn ? PoseMath.Vec(spawn) : null,
            HomeDistance = home is { } from ? PoseMath.R2(Flat(lost.At, from)) : null,
            PullDistance = PoseMath.R2(Flat(lost.At, chase.From)),
            ChaseMs = (uint)Math.Clamp(lost.AtMs - chase.StartMs, 0, uint.MaxValue)
        };
    }

    /// <summary>After a scan: an enemy that was not in it is forgotten.</summary>
    public void EndScan(long now)
    {
        if (chases.Count == 0)
            return;
        gone.Clear();
        foreach (var (track, chase) in chases)
            if (chase.SeenMs != now)
                gone.Add(track);
        foreach (var track in gone)
            chases.Remove(track);
    }

    public void Clear()
    {
        chases.Clear();
        sent = 0;
    }

    private static float Flat(Vector3 a, Vector3 b) => Vector2.Distance(new(a.X, a.Z), new(b.X, b.Z));

    private sealed class Chase(Vector3 from, long startMs)
    {
        public Vector3 From { get; } = from;
        public long StartMs { get; } = startMs;
        public long SeenMs { get; set; }
        public float Farthest { get; set; }
        public (Vector3 At, long AtMs)? Lost { get; set; }
    }
}
