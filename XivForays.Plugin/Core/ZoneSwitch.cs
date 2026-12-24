using System;
using System.Collections.Generic;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>What is recorded where the player is. None is every other place in the game.</summary>
[Flags]
internal enum Place : byte
{
    None = 0,
    /// <summary>A ticked Eureka, Bozja or Occult Crescent zone, with sharing on.</summary>
    Zone = 1,
    /// <summary>The ticked Bozja zones, and Gangos with Bozja ticked.</summary>
    Appraisals = 2,
    /// <summary>The ticked Eureka and Bozja zones, and Kugane with its lockbox tick.</summary>
    Boxes = 4,
    /// <summary>Ticked Eureka zones, and Kugane and Rhalgr's Reach with the quest tick.</summary>
    Quests = 8,
    /// <summary>A ticked Eureka, Bozja or Occult Crescent zone, with or without sharing: the map displays.</summary>
    Map = 16,
    /// <summary>Any of the above with sharing on: this copy asks to be the one that records.</summary>
    Lease = 32
}

/// <summary>Everything of the plugin that reaches into the game or runs with its frames, apart from the few that stay on (docs/WHERE_IT_RUNS.md).</summary>
internal enum ZonePart
{
    Lease, ActorMessages, ActionHits, AppraisalMessages, GameLines, GameChat, RewardWindow, QuestWindows, BagComparison,
    SignalTimer, DefeatTimer, EnemyTimer, FateTimer, ChecklistSave, MapTimer, Diagnostics
}

internal static class Places
{
    public static Place Of(uint territory, Configuration.Configuration ticks, bool sharing)
    {
        var place = ticks.RecordsTerritory(territory) ? Place.Map : Place.None;
        if (!sharing)
            return place;
        if (place != Place.None)
            place |= Place.Zone;
        if (ticks.RecordBozja && (ForayZones.IsBozja(territory) || territory == ForayZones.Gangos))
            place |= Place.Appraisals;
        if (place.HasFlag(Place.Zone) && !ForayZones.IsOccultCrescent(territory) || territory == FieldworkRows.Kugane && ticks.RecordLockboxesInKugane)
            place |= Place.Boxes;
        if (ForayZones.IsQuestRecordingEnabled(territory, ticks.RecordEureka, ticks.RecordQuestNpcsOutsideEureka))
            place |= Place.Quests;
        return (place & ~Place.Map) == Place.None ? place : place | Place.Lease;
    }

    public static Place Of(ZonePart part) => part switch
    {
        ZonePart.Lease => Place.Lease,
        ZonePart.ActorMessages => Place.Zone | Place.Appraisals, // In Gangos only for "thrown away".
        ZonePart.AppraisalMessages => Place.Appraisals,
        ZonePart.GameLines or ZonePart.SignalTimer => Place.Zone | Place.Appraisals | Place.Boxes,
        ZonePart.GameChat => Place.Zone | Place.Boxes,
        ZonePart.QuestWindows => Place.Quests,
        ZonePart.BagComparison => Place.Boxes,
        ZonePart.ChecklistSave => Place.Lease,
        ZonePart.MapTimer => Place.Map,
        _ => Place.Zone
    };

    /// <summary>
    /// The plugin's own timers go on for a moment after leaving, to finish what the visit left behind. They hook and listen to
    /// nothing, and outside they only empty what is held. Only a timer of the scheduler may be here: those end this time themselves.
    /// </summary>
    public static bool Closes(ZonePart part) => part is ZonePart.SignalTimer or ZonePart.DefeatTimer or ZonePart.EnemyTimer or
        ZonePart.FateTimer or ZonePart.MapTimer;
}

/// <summary>
/// The one switch: a part is on only where it is needed. Entering a ticked zone turns it on. Another zone, unticking, sharing off,
/// logging out and closing the plugin turn it off. The loading screen of a teleport inside the zone does not: the zone stays the
/// same, and rewards still come in then.
/// </summary>
internal sealed class ZoneSwitch(Func<long> clock, Action<string> warn, Action<string>? info = null)
{
    /// <summary>Longer than anything is held (a FATE waits 10.5 s for its rewards).</summary>
    public const long ClosingMs = 15_000;

    private sealed class Entry(ZonePart part, Action on, Action off, int jobs, int listeners)
    {
        public readonly ZonePart Part = part;
        public readonly int Jobs = jobs, Listeners = listeners;
        public readonly Action On = on, Off = off;
        public bool IsOn;
        public long? OffAtMs;
    }

    private readonly object gate = new();
    private readonly List<Entry> entries = [];
    private bool stopped;
    private readonly List<Func<(int Hooks, int Jobs)>> counts = [];
    private (int Hooks, int Jobs, int Listeners) logged;
    private volatile bool changed; // Parts or their state may differ from the last log line.
    private long? leftAtMs;

    public Place Here { get; private set; }

    /// <summary>What is on now.</summary>
    public IReadOnlyList<ZonePart> On
    {
        get { lock (gate) return entries.FindAll(e => e.IsOn).ConvertAll(e => e.Part); }
    }

    /// <summary>A hook's owner says how many of its own are enabled, and of frame jobs it switches itself. Once per owner.</summary>
    public void Count(Func<(int Hooks, int Jobs)> read)
    {
        lock (gate) counts.Add(read);
    }

    /// <summary>An owner switched one of its own hooks off by itself: the next call says the numbers again.</summary>
    public void Recount()
    {
        lock (gate) changed = true;
    }

    /// <summary>
    /// Adds a part, on at once where it belongs. The answer takes it out again. Jobs and listeners are what this part has on
    /// while it is on, for the log line.
    /// </summary>
    public Action Add(ZonePart part, Action on, Action off, int jobs = 0, int listeners = 0)
    {
        var entry = new Entry(part, on, off, jobs, listeners);
        lock (gate)
        {
            entries.Add(entry);
            Set(entry, Here);
            changed = true;
        }
        return () =>
        {
            lock (gate)
                if (entries.Remove(entry))
                {
                    TurnOff(entry);
                    changed = true;
                }
        };
    }

    /// <summary>
    /// Called every frame the plugin draws or records, and when the zone, a tick, sharing or the login changes. Costs two
    /// comparisons when nothing did.
    /// </summary>
    public void Follow(Place place)
    {
        if (place == Here && !changed)
            return;
        lock (gate)
        {
            if (stopped)
                return;
            if (place == Here)
            {
                Report(); // Parts were added or taken out since the last line.
                return;
            }
            Here = place;
            leftAtMs = place == Place.None ? clock() : null;
            foreach (var entry in entries.ToArray())
                Set(entry, place);
            Report();
        }
    }

    /// <summary>The timers call this: the ones whose moment is over go off.</summary>
    public void CloseDue()
    {
        lock (gate)
        {
            var closed = false;
            foreach (var entry in entries.ToArray())
                if (entry.OffAtMs <= clock())
                {
                    TurnOff(entry);
                    closed = true;
                }
            if (closed)
                Report();
        }
    }

    /// <summary>The plugin closes: everything off at once, and nothing goes on again.</summary>
    public void Stop()
    {
        lock (gate)
        {
            stopped = true;
            Here = Place.None;
            foreach (var entry in entries.ToArray())
                TurnOff(entry);
            Report();
        }
    }

    // One line in dalamud.log when the numbers change, once nothing is still closing.
    private void Report()
    {
        if (entries.Exists(e => e.OffAtMs != null))
            return; // Still to be said, once the last one is off.
        changed = false;
        if (info == null)
            return;
        try
        {
            (int Hooks, int Jobs, int Listeners) now = default;
            foreach (var read in counts)
            {
                var one = read();
                now = (now.Hooks + one.Hooks, now.Jobs + one.Jobs, now.Listeners);
            }
            foreach (var entry in entries)
                if (entry.IsOn)
                    now = (now.Hooks, now.Jobs + entry.Jobs, now.Listeners + entry.Listeners);
            if (now == logged)
                return;
            logged = now;
            var after = leftAtMs is { } left ? $", {(clock() - left) / 1000} s after leaving" : "";
            info($"[hooks] on {now.Hooks}, frame jobs {now.Jobs}, listeners {now.Listeners}{after}");
        }
        catch (Exception ex) { Warn($"XivForays: hooks could not be counted ({ex.GetType().Name})."); }
    }

    private void Set(Entry entry, Place place)
    {
        if ((Places.Of(entry.Part) & place) != 0)
            TurnOn(entry);
        else if (entry.IsOn && Places.Closes(entry.Part) && !stopped)
            entry.OffAtMs ??= clock() + ClosingMs;
        else
            TurnOff(entry);
    }

    private void TurnOn(Entry entry)
    {
        entry.OffAtMs = null;
        if (entry.IsOn || stopped)
            return;
        entry.IsOn = true;
        try { entry.On(); }
        catch (Exception ex)
        {
            Warn($"XivForays: {entry.Part} could not start ({ex.GetType().Name}).");
            TurnOff(entry); // Whatever part of it did start.
        }
    }

    private void TurnOff(Entry entry)
    {
        entry.OffAtMs = null;
        if (!entry.IsOn)
            return;
        entry.IsOn = false;
        PluginLifetime.TryStop(entry.Off, Warn);
    }

    private void Warn(string message)
    {
        try { warn(message); }
        catch (Exception) { }
    }
}
