using System;
using System.Collections.Generic;
using System.Linq;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>What gave a loot record of the Bozjan Southern Front or Zadnor (kind 9 <c>lootSource</c>).</summary>
internal enum LootSource : byte
{
    NotKnown = 0,
    Enemy = 1,
    Skirmish = 2,
    CriticalEngagement = 3
}

/// <summary>The end of a critical engagement the player was in.</summary>
internal readonly record struct EncounterEnd(Guid Visit, long TickUs, uint? Key, uint? Id);

/// <summary>
/// The player's own critical engagements in the Bozjan Southern Front and Zadnor, from the content director packet
/// (ActorControl 109) sub 0x80000014: a3 is a number when the player's engagement starts and 0 when it ends. Only engagements
/// the player takes part in send it. In the recordings the number is the same for every run of one engagement, and the reward
/// award packets follow the end within 0.1 s. Dependency-free; <see cref="PacketLedger"/> holds the one instance under its lock.
/// </summary>
internal sealed class OwnEncounters
{
    private const uint Category = 109, Sub = 0x80000014;

    // The director id: content type 0x8004 and the content row of the Bozjan Southern Front or Zadnor.
    private const uint SouthernFrontDirector = 0x8004001B, ZadnorDirector = 0x80040021;

    /// <summary>An award packet at most this long after the end belongs to the engagement (the same span as a FATE end).</summary>
    public const long SpanUs = PacketLootRecords.FateSpanUs;

    private const long KeepUs = 30_000_000;
    private const int Capacity = 16;

    private readonly List<EncounterEnd> ends = [];
    private readonly HashSet<uint> ids = [];
    private (Guid Visit, uint Key)? open;

    public static bool IsPacket(uint category, uint a1, uint a2) =>
        category == Category && a2 == Sub && a1 is SouthernFrontDirector or ZadnorDirector;

    public void Packet(Guid visit, long tickUs, uint key)
    {
        if (key == 0)
        {
            var own = open is { } o && o.Visit == visit;
            ends.RemoveAll(e => tickUs - e.TickUs > KeepUs);
            if (ends.Count == Capacity)
                ends.RemoveAt(0);
            ends.Add(new EncounterEnd(visit, tickUs, own ? open!.Value.Key : null, own && ids.Count == 1 ? ids.First() : null));
            open = null;
        }
        else
            open = (visit, key);
        ids.Clear();
    }

    /// <summary>The engagement id the game gives while the player is in one. Two different ids in one run name none.</summary>
    public void Sample(Guid visit, uint id)
    {
        if (open is { } o && o.Visit == visit)
            ids.Add(id);
    }

    /// <summary>Packets may have been missed: a start seen before this says nothing about a later end.</summary>
    public void Interrupt()
    {
        open = null;
        ids.Clear();
    }

    public EncounterEnd[] EndsBefore(Guid visit, long tickUs) =>
        ends.Where(e => e.Visit == visit && tickUs >= e.TickUs && tickUs - e.TickUs <= SpanUs).ToArray();
}
