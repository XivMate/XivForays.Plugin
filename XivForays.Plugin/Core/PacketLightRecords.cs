using System;
using System.Collections.Generic;
using System.Linq;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>Packet amount snapshots are taken at the notice; later memory samples remain a local cross-check.</summary>
internal static class PacketLightRecords
{
    public static Observation Stamp(Observation record, LightPairing? pair, PacketPath path, PacketPathWhy why)
    {
        record = PacketStamp.ForNotice(record, pair, path, why);
        if (path != PacketPath.On || pair == null)
            return record with { PacketPath = path == PacketPath.Off ? (byte)0 : (byte)2,
                PacketPathWhy = (byte)(path == PacketPath.Off ? why : Core.PacketPathWhy.Unpaired) };
        var a = pair.Amount;
        return record with
        {
            PacketPath = 1, PacketPathWhy = 0, PktSeq = pair.PacketSeq, PktAmbiguous = pair.PairingAmbiguous,
            PktKettleYield = a.Yield, PktKettleBar = a.Bar, PktKettleA5 = a.A5,
            PktKettleBaseYield = a.BaseYield, PktKettleBaseBar = a.BaseBar,
            PktAmountKind = (byte)a.Kind, PktAmountWhy = (byte)a.Why,
            GainAmount = a.Kind == AmountKind.Exact ? a.Amount : null,
            GainAtLeast = a.Kind == AmountKind.AtLeast ? a.Amount : null
        };
    }

    public static bool Dedupe(IEnumerable<PendingGain> pending, uint row, int[] parameters, long atMs, bool paired, long dedupeMs = 400) =>
        !paired && pending.Any(p => p.Row == row && p.Params.AsSpan().SequenceEqual(parameters) &&
            Math.Abs(atMs - p.NoticeMs) <= dedupeMs);

    public static Observation Gain(Observation sampled, Observation notice) => notice.PktAmountKind == null ? sampled : sampled with
    {
        GainAmount = notice.GainAmount, GainAtLeast = notice.GainAtLeast
    };

    public static Observation Kettle(Observation sampled, PacketPath path, PacketPathWhy why)
    {
        if (path == PacketPath.Off)
            return WithoutPacket(sampled, why) with { GainAmount = null, GainAtLeast = null };
        if (sampled.PktAmountKind == null)
            return sampled with { PacketPath = 2, PacketPathWhy = (byte)Core.PacketPathWhy.Unpaired };
        var delta = sampled.PktKettleYield is { } y && sampled.PktKettleBaseYield is { } by &&
            sampled.PktKettleBar is { } b && sampled.PktKettleBaseBar is { } bb ? (y - by) * 100 + b - bb : (int?)null;
        return sampled with
        {
            LightYieldBefore = sampled.PktKettleBaseYield, LightBarBefore = sampled.PktKettleBaseBar,
            LightYieldAfter = sampled.PktKettleYield, LightBarAfter = sampled.PktKettleBar,
            LightDelta = sampled.PktAmountKind is (byte)AmountKind.Exact or (byte)AmountKind.AtLeast ? delta : null,
            ForgeEmptied = sampled.PktAmountKind == (byte)AmountKind.Forge ? true : sampled.ForgeEmptied,
            LightSource = 3, GainAmount = null, GainAtLeast = null
        };
    }

    public static Observation WithoutPacket(Observation record, PacketPathWhy why) => PacketStamp.Clear(record) with
    {
        PacketPath = 0, PacketPathWhy = (byte)why, PktSeq = null, PktAmbiguous = null,
        PktKettleYield = null, PktKettleBar = null, PktKettleA5 = null,
        PktKettleBaseYield = null, PktKettleBaseBar = null, PktAmountKind = null, PktAmountWhy = null
    };
}
