using System;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Gathering;

internal sealed partial class ForaySignalModule
{
    private readonly BurstContext burst = new();
    private (Guid Visit, int GroupSize)? burstRoster;

    private Observation BeginNotice(Observation context, long? monoMs = null)
    {
        var record = context with { NoticeOrdinal = ++noticeOrdinal, NoticeMonoMs = monoMs ?? Environment.TickCount64 };
        if (ForayZones.IsEureka(record.TerritoryId))
            ObserveBurst(record);
        return record;
    }

    private void ObserveBurst(Observation context, PlayerContext? roster = null, bool levelNotice = false)
    {
        var groupSize = Math.Max(1, partyList.Length);
        if (roster == null && burstRoster != (context.VisitId, groupSize))
            roster = playerContext.Snapshot(context) ?? new PlayerContext { GroupSize = groupSize };
        if (roster != null)
            burstRoster = (context.VisitId, groupSize);
        var local = objects.LocalPlayer;
        var dead = local == null ? roster?.Dead : local.IsDead || local.MaxHp > 0 && local.CurrentHp == 0;
        burst.Observe(context, context.NoticeOrdinal != null ? context.NoticeMonoMs : Environment.TickCount64,
            dead, roster, levelNotice);
    }

    private void HoldBurstRecord(Observation record)
    {
        if (burst.Hold(record, Environment.TickCount64, CaptureKey.TickUs()) is { } oldest)
            SendBurstRecord(oldest);
    }

    private void SendBurstRecords(long now, Guid? departedFrom = null)
    {
        burst.Drain(now, departedFrom, SendBurstRecord, CaptureKey.TickUs());
    }

    private void SendBurstRecord(Observation record)
    {
        if (forayService.IsContentEnabled(record.TerritoryId))
            SendSignal(record);
    }

    private void ClearBurst()
    {
        burst.Clear();
        burstRoster = null;
    }
}
