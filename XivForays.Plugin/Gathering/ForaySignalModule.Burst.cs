using System;
using System.Collections.Generic;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Gathering;

internal sealed partial class ForaySignalModule
{
    private const int MaxBurstRecords = 256;
    private readonly BurstContext burst = new();
    private readonly List<Observation> burstRecords = [];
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
        if (burstRecords.Count == MaxBurstRecords)
        {
            SendSignal(burst.Annotate(burstRecords[0]));
            burstRecords.RemoveAt(0);
        }
        burstRecords.Add(record);
    }

    private void SendBurstRecords(long now, Guid? departedFrom = null)
    {
        for (var i = 0; i < burstRecords.Count; i++)
        {
            var record = burstRecords[i];
            if (departedFrom is { } current ? record.VisitId == current : now - record.NoticeMonoMs <= BurstContext.WindowMs)
                continue;
            if (forayService.IsContentEnabled(record.TerritoryId))
                SendSignal(burst.Annotate(record));
            burstRecords.RemoveAt(i--);
        }
    }

    private void ClearBurst()
    {
        burstRecords.Clear();
        burst.Clear();
        burstRoster = null;
    }
}
