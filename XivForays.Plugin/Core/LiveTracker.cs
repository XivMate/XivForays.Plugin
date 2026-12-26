using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

internal enum LiveState
{
    Off,
    /// <summary>Too few FATE starts known, or asked for the first time. With too few nothing is sent yet.</summary>
    Waiting,
    /// <summary>One FATE agrees, or none could be told yet. The page may be open already, but nothing is written.</summary>
    Checking,
    Live,
    LeftInstance,
    OtherInstance,
    Refused
}

/// <summary>What the window shows. A copy, so drawing never waits for the network.</summary>
internal readonly record struct LiveView(LiveState State, string Zone, string Code, int Fates, bool Trouble, bool Paused, IReadOnlyList<string> Eureka)
{
    /// <summary>A tracker that is still being checked: to look at, not to pass on. Empty when there is none.</summary>
    public string MaybeCode { get; init; } = "";
    public string Check { get; init; } = "";
    /// <summary>What was looked at while checking was another instance.</summary>
    public bool WasOther { get; init; }
}

/// <summary>
/// Fills our live tracker for the instance the player is in. Off until <see cref="Press"/>, off again when the instance is left.
/// It asks which tracker belongs to this instance, writes nothing until two FATE starts agree or the tracker is new, and then only changes. One request at a time, never on
/// the game's own thread. It has nothing to do with the recording: no key, no visit, no place.
/// </summary>
internal sealed class LiveTracker(ILiveTrackerHttp http, Action<string> log) : IDisposable
{
    /// <summary>"A plugin is still here", with no events in it.</summary>
    public const long StillHereMs = 60_000;
    public const long AskAgainMs = 15_000, FindAfterLossMs = 60_000;
    /// <summary>After a loading screen the game's lists fill up again. Until then a FATE that is missing is not over.</summary>
    public const long SettleMs = 5_000;
    /// <summary>The page may open by itself this long after the press. Later it would cover the game in the middle of something.</summary>
    public const long OpenWithinMs = 15_000;
    public const int MaxKept = 64;
    /// <summary>A FATE alone is asked about only when it is this old, so another plugin in the instance had the time to report it.</summary>
    public const long LoneFateSeconds = 5;

    private readonly Lock gate = new();
    private Session? session;
    private LiveState ended = LiveState.Off;
    private bool disposed;

    private sealed class Session(uint territory, string zone, string? dataCenter, Uri address, long nowMs)
    {
        public readonly uint Territory = territory;
        public readonly string Zone = zone;
        public readonly string? DataCenter = dataCenter;
        public readonly Uri Address = address;
        public readonly CancellationTokenSource Stop = new();
        public readonly FateLifecycle Lifecycle = new();
        public readonly List<LiveFate> Fates = [];
        public readonly Dictionary<uint, LiveEncounter> Encounters = [];
        /// <summary>The latest of each event, oldest change first.</summary>
        public readonly List<LiveEvent> Events = [];
        public readonly HashSet<LiveEvent> Unsent = new(ReferenceEqualityComparer.Instance);
        public string Code = "", Ticket = "", MaybeCode = "", Check = "";
        public bool WasOther;
        public long SeenUnix;
        /// <summary>The player's own ffxiv-eureka tracker, to pass on once. And all that were given in this instance, newest first.</summary>
        public string? OwnEureka, EurekaToSend;
        public IReadOnlyList<string> Eureka = [];
        public bool Busy, Checking, Paused, OpenWhenReady = true;
        public readonly long PressedMs = nowMs;
        public long NextMs = nowMs, LastSentMs, SettledMs = nowMs;
        public int Failures, AskedWith;
    }

    public LiveView View
    {
        get
        {
            lock (gate)
                return session is not { } s ? new(ended, "", "", 0, false, false, []) : new(
                    s.Code.Length > 0 ? LiveState.Live : s.Checking ? LiveState.Checking : LiveState.Waiting,
                    s.Zone, s.Code, s.Fates.Count, s.Failures > 0, s.Paused, s.Eureka)
                    { MaybeCode = s.MaybeCode, Check = s.Check, WasOther = s.WasOther };
        }
    }

    public bool Running { get { lock (gate) return session != null; } }

    /// <summary>The button. False without a usable address or outside the zones with FATEs: then nothing starts.</summary>
    public bool Press(uint territory, string? address, long nowMs, string? dataCenter = null)
    {
        lock (gate)
        {
            if (disposed || LiveTrackerProtocol.ZoneOf(territory) is not { } zone || LiveTrackerProtocol.Address(address) is not { } uri)
                return false;
            if (session != null)
                return true;
            session = new Session(territory, zone, LiveTrackerProtocol.DataCenter(dataCenter), uri, nowMs);
            return true;
        }
    }

    /// <summary>Passes the ID of a ffxiv-eureka tracker on to others in this instance, while the tracker is on. Null: not any more.</summary>
    public void GiveEureka(string? id)
    {
        lock (gate)
            if (session is { } s && ForayZones.IsEureka(s.Territory) && s.OwnEureka != id)
                s.OwnEureka = s.EurekaToSend = id;
    }

    public void Stop() => End(LiveState.Off);
    public void Leave() { lock (gate) if (session != null) End(LiveState.LeftInstance); }

    private void End(LiveState why)
    {
        lock (gate)
        {
            ended = why;
            if (session is not { } old)
                return;
            session = null;
            old.Stop.Cancel(); // A request under way is cut off, and its answer finds no session any more.
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            disposed = true;
            End(LiveState.Off);
        }
    }

    /// <summary>True once, when the tracker is ready so soon after the press that the page may open by itself.</summary>
    public bool TakeOpen(long nowMs)
    {
        lock (gate)
        {
            if (session is not { OpenWhenReady: true } s || s.Code.Length + s.MaybeCode.Length == 0)
                return false;
            s.OpenWhenReady = false;
            return nowMs - s.PressedMs <= OpenWithinMs;
        }
    }

    /// <summary>A loading screen, or a raid inside the zone: what is missing in the game's lists now is not over.</summary>
    public void Gap(bool paused, long nowMs)
    {
        lock (gate)
        {
            if (session is not { } s)
                return;
            s.Paused = paused;
            s.SettledMs = nowMs + SettleMs;
        }
    }

    /// <summary>One look at the game's lists, about once a second. <paramref name="encounters"/> is null when they could not be read.</summary>
    public void Look(uint territory, IReadOnlyCollection<FateSnapshot> fates, IReadOnlyCollection<LiveEncounter>? encounters, long unixMs, long nowMs)
    {
        lock (gate)
        {
            if (session is not { } s)
                return;
            if (territory != s.Territory)
            {
                End(LiveState.LeftInstance);
                return;
            }
            s.Paused = false;
            if (nowMs < s.SettledMs)
                return;
            s.SeenUnix = unixMs / 1000;
            s.Lifecycle.Sample(new Observation { ObservedAtMs = unixMs }, fates, change => Note(s, change, unixMs / 1000));
            if (encounters != null)
                NoteEncounters(s, encounters, unixMs / 1000);
        }
    }

    private static void Note(Session s, Observation change, long now)
    {
        if (change is not { GameId: { } id, StartedAt: { } start })
            return;
        switch (change.Kind)
        {
            case ObservationKind.FateStarted:
                var fate = new LiveFate(id, start);
                if (!s.Fates.Contains(fate))
                    s.Fates.Add(fate);
                if (s.Fates.Count > MaxKept)
                    s.Fates.RemoveAt(0);
                Put(s, new(LiveEvent.Fate, id, LiveEvent.Up, start));
                break;
            case ObservationKind.FateEnded or ObservationKind.FateDisappeared:
                Put(s, new(LiveEvent.Fate, id, LiveEvent.Over, start, End: Math.Max(now, start)));
                break;
        }
    }

    private static void NoteEncounters(Session s, IReadOnlyCollection<LiveEncounter> seen, long now)
    {
        foreach (var e in seen)
        {
            if (e.State is < 1 or > 3)
                continue;
            // The seconds left change all the time and are no news. A new step is.
            if (s.Encounters.TryGetValue(e.Id, out var old) && old.State == e.State && old.Start == e.Start)
                continue;
            s.Encounters[e.Id] = e;
            Put(s, new(LiveEvent.Encounter, e.Id, e.State switch { 1 => "join", 2 => "warmup", _ => "battle" }, e.Start,
                Until: e.SecondsLeft > 0 ? now + e.SecondsLeft : null));
        }

        foreach (var gone in s.Encounters.Values.Where(e => !seen.Any(x => x.Id == e.Id && x.State is >= 1 and <= 3)).ToList())
        {
            s.Encounters.Remove(gone.Id);
            Put(s, new(LiveEvent.Encounter, gone.Id, LiveEvent.Over, gone.Start, End: now));
        }
    }

    /// <summary>Only the latest of an event is kept, so a long break never piles anything up.</summary>
    private static void Put(Session s, LiveEvent news)
    {
        s.Events.RemoveAll(e => e.Kind == news.Kind && e.Id == news.Id && (e.Kind == LiveEvent.Encounter || e.Start == news.Start) && Forget(s, e));
        s.Events.Add(news);
        s.Unsent.Add(news);
        while (s.Events.Count > MaxKept)
        {
            Forget(s, s.Events[0]);
            s.Events.RemoveAt(0);
        }
    }

    private static bool Forget(Session s, LiveEvent e)
    {
        s.Unsent.Remove(e);
        return true;
    }

    /// <summary>
    /// The one place where anything is sent. Starts at most one request and comes back at once. The task is for the tests: it
    /// ends when the answer was taken in, and never fails.
    /// </summary>
    public Task Send(long nowMs, Func<long> clock)
    {
        lock (gate)
        {
            if (session is not { Busy: false } s || nowMs < s.NextMs)
                return Task.CompletedTask;
            if (s.Code.Length == 0)
            {
                if (s.Fates.Count < LiveTrackerProtocol.FatesNeeded(s.Zone) || s.Fates.Count == 1 && s.SeenUnix - s.Fates[0].Start < LoneFateSeconds)
                    return Task.CompletedTask;
                LiveFate[] fates = [.. s.Fates.OrderBy(f => f.Start).TakeLast(LiveTrackerProtocol.MaxFates)];
                s.AskedWith = s.Fates.Count;
                return Start(s, "api/live/find", LiveTrackerProtocol.Find(s.Zone, s.DataCenter, fates, s.Check.Length > 0 ? s.Check : null),
                    (answer, now) => TakeFind(s, fates, answer, now), clock);
            }

            LiveEvent[] events = [.. s.Events.Where(s.Unsent.Contains).Take(LiveTrackerProtocol.MaxEvents)];
            var eureka = s.EurekaToSend;
            if (events.Length == 0 && eureka == null && (s.Paused || nowMs - s.LastSentMs < StillHereMs))
                return Task.CompletedTask;
            return Start(s, $"api/live/{s.Code}/events", LiveTrackerProtocol.Events(s.Ticket, s.Zone, events, eureka),
                (answer, now) => TakeEvents(s, events, eureka, answer, now), clock);
        }
    }

    private Task Start(Session s, string path, byte[] body, Action<LiveAnswer, long> take, Func<long> clock)
    {
        s.Busy = true;
        var address = new Uri(s.Address, path);
        var stop = s.Stop.Token;
        return Task.Run(async () =>
        {
            LiveAnswer answer;
            try
            {
                stop.ThrowIfCancellationRequested();
                answer = await http.Post(address, body, stop).ConfigureAwait(false);
            }
            catch (Exception) // Whatever went wrong on the way is "no answer".
            {
                answer = default;
            }

            lock (gate)
            {
                s.Busy = false;
                if (session == s) // Stopped, left or pressed again meanwhile: the answer is nobody's any more.
                    take(answer, clock());
            }
        }, CancellationToken.None);
    }

    private void TakeFind(Session s, LiveFate[] sent, LiveAnswer answer, long now)
    {
        if (answer.Status is 200 or 201)
        {
            var result = LiveTrackerProtocol.ReadFind(answer.Body, sent);
            if (result.Found == LiveTrackerProtocol.Found.Tracker)
            {
                s.WasOther |= s.MaybeCode.Length > 0 && s.MaybeCode != result.Code;
                (s.Code, s.Ticket, s.MaybeCode, s.Check) = (result.Code, result.Ticket, "", "");
                (s.Checking, s.Failures, s.NextMs, s.LastSentMs) = (false, 0, now, now);
                // A new tracker knows nothing yet, so all we know goes there.
                s.Unsent.UnionWith(s.Events);
                s.EurekaToSend = s.OwnEureka;
                TakeEureka(s, answer);
                return;
            }
            if (result.Found == LiveTrackerProtocol.Found.Checking)
            {
                if (result.Code.Length > 0 && !LiveTrackerProtocol.IsEureka(s.Zone))
                {
                    s.WasOther |= s.MaybeCode.Length > 0 && s.MaybeCode != result.Code;
                    (s.MaybeCode, s.Check) = (result.Code, result.Check);
                }
                (s.Checking, s.Failures) = (true, 0);
                s.NextMs = s.Fates.Count > s.AskedWith ? now : now + AskAgainMs;
                return;
            }
        }
        if (IsNo(answer.Status))
            Refuse(answer.Status);
        else
            Wait(s, answer, now);
    }

    private static void TakeEureka(Session s, LiveAnswer answer)
    {
        if (ForayZones.IsEureka(s.Territory) && LiveTrackerProtocol.Eureka(answer.Body) is { } given)
            s.Eureka = given;
    }

    private void TakeEvents(Session s, LiveEvent[] sent, string? eureka, LiveAnswer answer, long now)
    {
        switch (answer.Status)
        {
            case 200 when LiveTrackerProtocol.SaysOk(answer.Body):
                Done();
                TakeEureka(s, answer);
                break;
            case 409 when LiveTrackerProtocol.SaysOtherInstance(answer.Body):
                log("Live tracker: another instance, stopped.");
                End(LiveState.OtherInstance);
                break;
            case 403 or 404:
                (s.Code, s.Ticket, s.WasOther, s.Failures, s.NextMs) = ("", "", false, 0, now + FindAfterLossMs);
                break;
            case var status when IsNo(status):
                log($"Live tracker: a message was refused ({status}).");
                Done(); // The same message would be refused again.
                break;
            default:
                Wait(s, answer, now);
                break;
        }

        void Done()
        {
            s.Unsent.ExceptWith(sent); // What changed meanwhile is another one and stays.
            if (s.EurekaToSend == eureka)
                s.EurekaToSend = null;
            (s.Failures, s.NextMs, s.LastSentMs) = (0, now, now);
        }
    }

    private static bool IsNo(int status) => status is >= 400 and < 500 and not (408 or 429);

    private void Refuse(int status)
    {
        log($"Live tracker: refused ({status}), stopped.");
        End(LiveState.Refused);
    }

    private void Wait(Session s, LiveAnswer answer, long now)
    {
        if (s.Failures++ == 0)
            log($"Live tracker: no good answer ({answer.Status}), trying again.");
        s.NextMs = now + Math.Max(UploadPolicy.BackoffMs(s.Failures), Math.Clamp(answer.RetryAfterSeconds ?? 0, 0, 3600) * 1000L);
    }
}
