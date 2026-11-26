using System;
using System.Collections.Generic;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

internal readonly record struct ActorDeath(uint Entity, uint Killer)
{
    public static ActorDeath? Parse(uint category, uint entity, uint firstArgument) =>
        category == 6 && entity is not (0 or 0xE0000000) ? new(entity, firstArgument) : null;
}

// Installation is attempted once per instance. An unresolved address or install failure leaves the fallback active.
internal sealed class ActorDeathHookGuard
{
    private bool attempted;
    public bool Installed { get; private set; }

    public void Install(Func<nint> resolve, Action<nint> enable, Action unavailable)
    {
        if (attempted)
            return;
        attempted = true;
        try
        {
            var address = resolve();
            if (address != 0)
            {
                enable(address);
                Installed = true;
                return;
            }
        }
        catch (Exception)
        {
            // The client binding can stop resolving after an update.
        }
        unavailable();
    }
}

internal sealed class ActorDeathEvidence
{
    private const int Capacity = 64;
    private const long BeforeNoticeMs = 60, AfterNoticeMs = 12;
    private readonly List<(ActorDeath Death, long At)> entries = [];
    private (Guid Visit, int RecordingVersion)? scope;

    public void Add(Guid visit, int version, long now, ActorDeath death)
    {
        Follow(visit, version, now);
        entries.RemoveAll(e => e.Death.Entity == death.Entity);
        if (entries.Count == Capacity)
            entries.RemoveAt(0);
        entries.Add((death, now));
    }

    public ActorDeath? Take(Guid visit, int version, long noticed, long now, Func<ActorDeath, bool> matches)
    {
        Follow(visit, version, now);
        var index = -1;
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            if (entry.At - noticed is < -BeforeNoticeMs or > AfterNoticeMs || !matches(entry.Death))
                continue;
            if (index != -1)
                return null;
            index = i;
        }
        if (index < 0)
            return null;
        var death = entries[index].Death;
        entries.RemoveAt(index);
        return death;
    }

    private void Follow(Guid visit, int version, long now)
    {
        if (scope != (visit, version))
            Clear();
        scope = (visit, version);
        entries.RemoveAll(e => now - e.At > 2 * DropLinker.ResolveMs);
    }

    public void Clear()
    {
        entries.Clear();
        scope = null;
    }
}
