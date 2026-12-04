using System;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>Numeric enemy state only. Runtime entity keys belong to the in-memory death evidence, never this record.</summary>
internal sealed record EnemyStateSnapshot(byte? EnemyElementalLevel, byte? EnemyKnowledgeLevel,
    byte? EnemyCombatLevel, byte Form, float X, float Y, float Z, long CaptureSeq, long TickUs);

/// <summary>A provider fault disables only death snapshots until reload, with one value-free warning.</summary>
internal sealed class EnemyStateCapture
{
    private bool disabled;

    public EnemyStateSnapshot? Capture(uint entity, long seq, long tickUs,
        Func<uint, EnemyStateSnapshot?>? provider, Action warning)
    {
        if (disabled || provider == null) return null;
        try { return provider(entity) is { } state ? state with { CaptureSeq = seq, TickUs = tickUs } : null; }
        catch (Exception)
        {
            disabled = true;
            try { warning(); } catch (Exception) { }
            return null;
        }
    }
}

internal static class EnemyStateSelection
{
    /// <summary>Identity confidence is deliberately left untouched. Age uses monotonic microseconds.</summary>
    public static Observation Apply(Observation record, EnemyStateSnapshot? snapshot, EnemyStateSnapshot fallback,
        bool cached, long nowTickUs, long? deathTickUs)
    {
        var state = snapshot ?? fallback;
        var from = cached ? fallback.TickUs : deathTickUs;
        uint? age = snapshot != null ? 0u : from is { } tick
            ? (uint)Math.Clamp(((decimal)nowTickUs - tick) / 1000, 0, uint.MaxValue) : null;
        return record with
        {
            EnemyElementalLevel = state.EnemyElementalLevel, EnemyKnowledgeLevel = state.EnemyKnowledgeLevel,
            EnemyCombatLevel = state.EnemyCombatLevel, Form = state.Form,
            IsMutated = (state.Form & 1) != 0, IsAdapted = (state.Form & 2) != 0,
            X = state.X, Y = state.Y, Z = state.Z,
            StateConfidence = snapshot != null ? (byte)1 : cached ? (byte)2 : (byte)3,
            StateAgeMs = age
        };
    }
}
