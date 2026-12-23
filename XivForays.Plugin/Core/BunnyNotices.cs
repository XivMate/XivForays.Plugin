using System;
using System.Collections.Generic;
using System.Numerics;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>One game notice with only the numeric parts needed by coffer and carrot capture.</summary>
internal readonly record struct BunnyNotice(Observation Context, long MonoMs, Vector3 Position, uint? Row,
    int[]? Parameters, byte? HintLevel, byte? Direction)
{
    public static BunnyNotice? Structured(Observation context, long monoMs, Vector3 position, uint row, int[] parameters)
    {
        if (LogNotices.IsCofferFound(row))
            return new BunnyNotice(context, monoMs, position, row, null, null, null);
        if (LogNotices.CarrotHintLevel(row) is not { } level)
            return null;
        var max = FieldworkRows.CarrotNoticeMaxParams;
        return new BunnyNotice(context, monoMs, position, row, parameters.Length <= max ? parameters : parameters[..max],
            level, null);
    }

    public static BunnyNotice? Fallback(Observation context, long monoMs, Vector3 position, bool cofferFound,
        (byte Level, byte Direction)? hint)
    {
        if (cofferFound)
            return new BunnyNotice(context, monoMs, position, null, null, null, null);
        return hint is { } parsed
            ? new BunnyNotice(context, monoMs, position, null, null, parsed.Level, parsed.Direction)
            : null;
    }

    public Observation CarrotRecord() => Context with
    {
        Kind = ObservationKind.CarrotHint,
        NoticeRow = Row,
        NoticeParams = Parameters,
        HintLevel = HintLevel,
        Direction = Direction,
        X = Position.X,
        Y = Position.Y,
        Z = Position.Z
    };
}

/// <summary>
/// Pairs opposite routes by visit and hint level, in arrival order. It keeps the first
/// callback's time and position, the structured row and parameters, and the English direction when available.
/// Repeated notices on one route stay separate. Unmatched hints are emitted after the pairing window. Coffer
/// triggers start immediately and leave a short-lived token for their other route.
/// </summary>
internal sealed class BunnyNoticePairing
{
    private sealed class Entry(BunnyNotice notice)
    {
        public BunnyNotice Notice { get; set; } = notice;
        public bool Paired { get; set; }
    }

    private readonly Queue<Entry> pending = new();
    private readonly List<BunnyNotice> cofferTokens = [];

    public int PendingCount => pending.Count;

    public void Note(BunnyNotice notice, Action<BunnyNotice> emit)
    {
        Tick(notice.MonoMs, emit);
        if (notice.HintLevel == null)
        {
            var paired = cofferTokens.FindIndex(first => first.Context.VisitId == notice.Context.VisitId &&
                first.Row.HasValue != notice.Row.HasValue);
            if (paired >= 0)
            {
                cofferTokens.RemoveAt(paired);
                return;
            }
            if (cofferTokens.Count >= FieldworkRows.BunnyNoticeCapacity)
                cofferTokens.RemoveAt(0);
            cofferTokens.Add(notice);
            emit(notice);
            return;
        }

        if (notice.HintLevel == 0)
        {
            emit(notice);
            return;
        }

        foreach (var entry in pending)
        {
            var first = entry.Notice;
            if (entry.Paired || first.Context.VisitId != notice.Context.VisitId ||
                first.HintLevel != notice.HintLevel || first.Row.HasValue == notice.Row.HasValue)
                continue;
            entry.Notice = first with
            {
                Row = first.Row ?? notice.Row,
                Parameters = first.Parameters ?? notice.Parameters,
                Direction = first.Direction ?? notice.Direction
            };
            entry.Paired = true;
            Tick(notice.MonoMs, emit);
            return;
        }

        // Under pressure, send the oldest through the normal upload queue instead of dropping a hint here.
        if (pending.Count >= UploadPolicy.MaxPending)
            emit(pending.Dequeue().Notice);
        pending.Enqueue(new Entry(notice));
    }

    public void Tick(long now, Action<BunnyNotice> emit)
    {
        cofferTokens.RemoveAll(n => now - n.MonoMs > FieldworkRows.BunnyNoticePairMs);
        while (pending.TryPeek(out var entry) &&
               (entry.Paired || now - entry.Notice.MonoMs > FieldworkRows.BunnyNoticePairMs))
            emit(pending.Dequeue().Notice);
    }

    public void Flush(Action<BunnyNotice> emit)
    {
        while (pending.TryDequeue(out var entry))
            emit(entry.Notice);
        cofferTokens.Clear();
    }

    public void Clear()
    {
        pending.Clear();
        cofferTokens.Clear();
    }
}
