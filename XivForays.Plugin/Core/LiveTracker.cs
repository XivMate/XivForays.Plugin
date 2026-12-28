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
    /// <summary>The service answered "closed": it doesn't know the upload key. It is asked again now and then.</summary>
    public bool Closed { get; init; }
    /// <summary>The service was asked already, so "nothing is sent yet" is not true any more.</summary>
    public bool Asked { get; init; }
    /// <summary>What was looked at while checking was another instance.</summary>
    public bool WasOther { get; init; }
    /// <summary>The ffxiv-eureka tracker of this instance. Null: the service can't make one, or it isn't known yet.</summary>
    public LiveRelay? Relay { get; init; }
    /// <summary>The one of the last instance, to share after leaving. Null as soon as this instance has its own.</summary>
    public (string Zone, LiveRelay Relay)? Last { get; init; }
}

/// <summary>
/// Fills our live tracker for the instance the player is in. Off until <see cref="Press"/>, off again when the instance is left.
/// What the game's lists showed since the player came in is kept in memory all the time, so that a press late in a visit can
/// tell all of it. Nothing of that is sent before the press, and leaving forgets it.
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
    /// <summary>A whole visit of three hours fits.</summary>
    public const int MaxKept = 240;
    /// <summary>Looks further apart than this were blind in between: what is gone then ended at a time nobody saw.</summary>
    public const long BlindMs = 3_000;
    /// <summary>The service refuses a message with a FATE that began more than three hours ago. A little less, for clocks that differ.</summary>
    public const long OldestFateSeconds = 3 * 3600 - 300;
    /// <summary>How long to wait after each "closed" in a row. The last one stays.</summary>
    private static readonly long[] ClosedWaitsMs = [30_000, 60_000, 120_000, 300_000];
    /// <summary>A FATE alone is asked about only when it is this old, so another plugin in the instance had the time to report it.</summary>
    public const long LoneFateSeconds = 5;
    /// <summary>While the ffxiv-eureka tracker is being made.</summary>
    public const long AskRelayMs = 3_000;
    /// <summary>A new NM is written a moment after the service answered us. Asked once more, or the window would call it missing for a minute.</summary>
    public const long AskWaitingMs = 10_000;

    private readonly Lock gate = new();
    private Session? session;
    private Visit? visit;
    /// <summary>The plugin may have been loaded in the middle of this visit: it is the first one since then.</summary>
    private bool firstVisit = true;
    private long settledMs;
    private LiveState ended = LiveState.Off;
    private bool disposed;
    /// <summary>In memory only. Players share their tracker when they leave, so leaving does not forget this one.</summary>
    private (string Zone, LiveRelay Relay)? last;

    /// <summary>What was seen since the player came in. Only ids, states and times.</summary>
    private sealed class Visit(uint territory)
    {
        public readonly uint Territory = territory;
        public readonly FateLifecycle Lifecycle = new();
        public readonly List<LiveFate> Fates = [];
        public readonly Dictionary<uint, (LiveEncounter Seen, LiveEvent Said)> Encounters = [];
        /// <summary>The latest of each run, oldest change first.</summary>
        public readonly List<LiveEvent> Events = [];
        public long SeenUnix;
        public long? LookedMs;
        /// <summary>The ended encounters and star enemy deaths that a tracker already has. The service can't tell a repeated one from another run.</summary>
        public readonly HashSet<LiveEvent> Told = new(ReferenceEqualityComparer.Instance);
        public string ToldCode = "";
        /// <summary>When each star enemy was last seen lying dead.</summary>
        public readonly Dictionary<uint, long> Fallen = [];
        /// <summary>Started once in this visit, by the button or by entering: entering starts nothing more.</summary>
        public bool Pressed;

        public LiveFate[] FatesToAskWith() => [.. Fates.Where(f => !TooOld(f.Start)).OrderBy(f => f.Start).TakeLast(LiveTrackerProtocol.MaxFates)];
        public bool TooOld(LiveEvent e) => e.Kind == LiveEvent.Fate && e.Start is { } start && TooOld(start)
            || e.Kind == LiveEvent.Star && e.End is { } died && TooOld(died);
        private bool TooOld(long start) => SeenUnix - start > OldestFateSeconds;
    }

    private sealed class Session(Visit visit, string zone, string? dataCenter, Uri address, long nowMs)
    {
        public readonly Visit Visit = visit;
        public uint Territory => Visit.Territory;
        public readonly string Zone = zone;
        public readonly string? DataCenter = dataCenter;
        public readonly Uri Address = address;
        public readonly CancellationTokenSource Stop = new();
        public readonly HashSet<LiveEvent> Unsent = new(ReferenceEqualityComparer.Instance);
        public string Code = "", Ticket = "", MaybeCode = "", Check = "";
        /// <summary>Lets a page press. Never in a log, a record, the settings or the <see cref="View"/>.</summary>
        public string Pass = "";
        public LiveRelay? Relay;
        /// <summary>The player pressed for one. Sent once: a lost answer is asked about, never pressed again by itself.</summary>
        public bool MakePressed;
        /// <summary>The last report left NMs to be written there: how it stands is asked once.</summary>
        public bool AskWaiting;
        public bool WasOther;
        /// <summary>The player's own ffxiv-eureka tracker, to pass on once. And all that were given in this instance, newest first.</summary>
        public string? OwnEureka, EurekaToSend;
        public IReadOnlyList<string> Eureka = [];
        /// <summary>The service doesn't take a single FATE in Eureka: asked again with two.</summary>
        public bool NoToOne;
        /// <summary>The service said it takes star enemies. Until then their deaths wait.</summary>
        public bool Stars;
        public bool Busy, Checking, Paused, OpenWhenReady;
        public readonly long PressedMs = nowMs;
        public long NextMs = nowMs, LastSentMs;
        public int Failures, AskedWith, Closed;
    }

    public LiveView View
    {
        get
        {
            lock (gate)
                return session is not { } s ? new(ended, "", "", 0, false, false, []) { Last = last } : new(
                    s.Code.Length > 0 ? LiveState.Live : s.Checking ? LiveState.Checking : LiveState.Waiting,
                    s.Zone, s.Code, s.Visit.Fates.Count, s.Failures > 0, s.Paused, s.Eureka)
                    { MaybeCode = s.MaybeCode, Check = s.Check, WasOther = s.WasOther, Closed = s.Closed > 0, Asked = s.AskedWith > 0,
                        Relay = s.Code.Length == 0 ? null : s.MakePressed ? new(LiveRelayState.Making) : s.Relay, Last = s.Relay is { Made: true } ? null : last };
        }
    }

    /// <summary>The link with the right to change times, for the tracker this plugin fills. Null when the service gave none.</summary>
    public string? EditLink(string? site)
    {
        lock (gate)
            return session is { Code.Length: > 0, Pass.Length: > 0 } s ? LiveTrackerProtocol.EditLink(site, s.Zone, s.Code, s.Pass) : null;
    }

    /// <summary>The button for a ffxiv-eureka tracker. Nothing when there is one, or one is being made.</summary>
    public void MakeRelay(long nowMs)
    {
        lock (gate)
            if (session is { Code.Length: > 0, MakePressed: false, Relay: { State: not (LiveRelayState.Made or LiveRelayState.Making) } } s)
                (s.MakePressed, s.NextMs) = (true, s.Failures > 0 || s.Closed > 0 ? s.NextMs : nowMs);
    }

    public bool Running { get { lock (gate) return session != null; } }

    /// <summary>The button. False without a usable address or outside the zones with FATEs: then nothing starts.</summary>
    public bool Press(uint territory, string? address, long nowMs, string? dataCenter = null, bool openPage = true)
    {
        lock (gate)
        {
            if (disposed || LiveTrackerProtocol.ZoneOf(territory) is not { } zone || LiveTrackerProtocol.Address(address) is not { } uri)
                return false;
            if (session != null)
                return true;
            if (visit?.Territory != territory)
                visit = new Visit(territory);
            visit.Pressed = true;
            session = new Session(visit, zone, LiveTrackerProtocol.DataCenter(dataCenter), uri, nowMs) { OpenWhenReady = openPage };
            return true;
        }
    }

    /// <summary>
    /// The tick box "when I enter": the button, once per visit and without opening the page. After a stop or a no it stays off
    /// until the zone is left. After a plugin reload it is a new visit to the plugin. True when it started something now.
    /// </summary>
    public bool PressOnEnter(uint territory, string? address, long nowMs, string? dataCenter = null)
    {
        lock (gate)
            return !(visit?.Territory == territory && visit.Pressed)
                && Press(territory, address, nowMs, dataCenter, openPage: false);
    }

    /// <summary>Passes the ID of a ffxiv-eureka tracker on to others in this instance, while the tracker is on. Null: not any more.</summary>
    public void GiveEureka(string? id)
    {
        lock (gate)
            if (session is { } s && ForayZones.IsEureka(s.Territory) && s.OwnEureka != id)
                s.OwnEureka = s.EurekaToSend = id;
    }

    public void Stop() => End(LiveState.Off);

    /// <summary>The tick box was unticked: ends it and forgets what was seen.</summary>
    public void SwitchedOff()
    {
        lock (gate)
        {
            visit = null;
            last = null;
            if (session != null)
                End(LiveState.Off);
            ended = LiveState.Off;
        }
    }

    /// <summary>Sharing was unticked. Unlike a stop, this visit starts again by itself once it is ticked.</summary>
    public void SharingOff()
    {
        lock (gate)
        {
            if (visit != null)
                visit.Pressed = false;
            if (session != null)
                End(LiveState.Off);
        }
    }
    /// <summary>The instance is left: everything seen in it is forgotten.</summary>
    public void Leave()
    {
        lock (gate)
        {
            firstVisit &= visit == null;
            visit = null;
            if (session != null)
                End(LiveState.LeftInstance);
        }
    }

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
            visit = null;
            End(LiveState.Off);
            last = null;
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
            settledMs = nowMs + SettleMs;
            if (session is { } s)
                s.Paused = paused;
        }
    }

    /// <summary>A body lies for some seconds and its enemy is back after half an hour: within this it is the same death.</summary>
    public const long SameDeathSeconds = 600;

    /// <summary>One look at the game's lists, about once a second. <paramref name="encounters"/> is null when they could not be read.
    /// <paramref name="fallen"/> are the base numbers of the star enemies that lie dead in view.</summary>
    public void Look(uint territory, IReadOnlyCollection<FateSnapshot> fates, IReadOnlyCollection<LiveEncounter>? encounters, long unixMs, long nowMs,
        IReadOnlyCollection<uint>? fallen = null)
    {
        lock (gate)
        {
            if (visit is { } old && old.Territory != territory)
                Leave();
            if (disposed || LiveTrackerProtocol.ZoneOf(territory) == null)
                return;
            var v = visit ??= new Visit(territory);
            if (session is { } on)
                on.Paused = false;
            if (nowMs < settledMs)
                return;
            var blind = nowMs - v.LookedMs > BlindMs;
            v.LookedMs = nowMs;
            v.SeenUnix = unixMs / 1000;
            var newest = v.Fates.LastOrDefault();
            v.Lifecycle.Sample(new Observation { ObservedAtMs = unixMs }, fates, change => Note(v, change, v.SeenUnix, blind));
            if (encounters != null)
                NoteEncounters(v, encounters, v.SeenUnix, blind);
            foreach (var id in fallen ?? [])
                NoteDeath(v, territory, id, v.SeenUnix);
            if (session is not { } s)
                return;
            // While checking, a new FATE is what can settle it: ask now. A service that failed keeps its pause.
            if (s.Checking && s.Failures == 0 && s.Closed == 0 && v.Fates.LastOrDefault() != newest)
                s.NextMs = nowMs;
        }
    }

    private void Note(Visit v, Observation change, long now, bool blind)
    {
        if (change is not { GameId: { } id, StartedAt: { } start })
            return;
        switch (change.Kind)
        {
            case ObservationKind.FateStarted:
                var fate = new LiveFate(id, start);
                if (!v.Fates.Contains(fate))
                    v.Fates.Add(fate);
                if (v.Fates.Count > MaxKept)
                    v.Fates.RemoveAt(0);
                Put(v, new(LiveEvent.Fate, id, LiveEvent.Up, start));
                break;
            case ObservationKind.FateEnded or ObservationKind.FateDisappeared:
                Put(v, new(LiveEvent.Fate, id, LiveEvent.Over, start, End: blind ? null : Math.Max(now, start)));
                break;
        }
    }

    private void NoteDeath(Visit v, uint territory, uint id, long now)
    {
        if (!LiveTrackerProtocol.IsStar(territory, id))
            return;
        var again = v.Fallen.TryGetValue(id, out var before) && now - before < SameDeathSeconds;
        v.Fallen[id] = now; // Also while the same body still lies there.
        if (!again)
            Put(v, new(LiveEvent.Star, id, LiveEvent.Over, null, End: now));
    }

    private void NoteEncounters(Visit v, IReadOnlyCollection<LiveEncounter> seen, long now, bool blind)
    {
        foreach (var gone in v.Encounters.Values.Where(e => !seen.Any(x => x.Id == e.Seen.Id && x.State is >= 1 and <= 3)).ToList())
            Over(gone, blind ? null : now);

        foreach (var e in seen)
        {
            if (e.State is < 1 or > 3)
                continue;
            long? start = null;
            var sawItBegin = false;
            if (v.Encounters.TryGetValue(e.Id, out var old))
            {
                // The seconds left change all the time and are no news. A new step is.
                if (old.Seen.State == e.State && old.Seen.Ends == e.Ends)
                    continue;
                if (e.State < old.Seen.State)
                    Over(old, null); // Another run already. Nobody saw the last one end.
                else if (old.Seen.State == 3)
                    start = old.Said.Start; // A battle that is made longer began when it began.
                else
                    sawItBegin = !blind;
            }
            LiveEvent said = new(LiveEvent.Encounter, e.Id, e.State switch { 1 => "join", 2 => "warmup", _ => "battle" }, start ?? (sawItBegin || !GetsMoreTime(e.Id) ? FightStart(e, now) : null),
                Until: e.Ends ?? (e.SecondsLeft > 0 ? now + e.SecondsLeft : null));
            v.Encounters[e.Id] = (e, said);
            Put(v, said);
        }

        void Over((LiveEncounter Seen, LiveEvent Said) run, long? end)
        {
            v.Encounters.Remove(run.Seen.Id);
            Put(v, new(LiveEvent.Encounter, run.Seen.Id, LiveEvent.Over, run.Said.Start, End: end));
        }
    }

    /// <summary>Castrum, the Dalriada and the two towers: their end moves with every step, so it tells the beginning only at the beginning.</summary>
    private static bool GetsMoreTime(uint encounter) => encounter is 16 or 32 or 48 or 64;

    /// <summary>
    /// When the fight began: the end of the battle minus its length. The game gives no such time of its own, and before the
    /// battle there is none. Null also when the two don't fit each other, so a time still to come is never a start.
    /// </summary>
    private static long? FightStart(LiveEncounter e, long now) =>
        e is { State: 3, Ends: { } end, Duration: > 0 } && e.SecondsLeft <= e.Duration && end - e.Duration <= now + 5
            ? Math.Min(end - e.Duration, now) : null;

    /// <summary>Only the latest of a run is kept, so a long break never piles anything up. A run that is over stays beside the next one.</summary>
    private void Put(Visit v, LiveEvent news)
    {
        foreach (var older in v.Events.Where(e => e.Kind == news.Kind && e.Id == news.Id &&
                     (e.Kind == LiveEvent.Encounter ? e.State != LiveEvent.Over : e.Start == news.Start)).ToList())
            Forget(older);
        v.Events.Add(news);
        session?.Unsent.Add(news);
        while (v.Events.Count > MaxKept)
            Forget(v.Events[0]);

        void Forget(LiveEvent e)
        {
            v.Events.RemoveAll(x => ReferenceEquals(x, e));
            v.Told.Remove(e);
            session?.Unsent.Remove(e);
        }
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
                var fates = s.Visit.FatesToAskWith();
                // After a reload one FATE can be enough to find our own tracker again, in Eureka too.
                if (fates.Length < (firstVisit && !s.NoToOne ? 1 : LiveTrackerProtocol.FatesNeeded(s.Zone)) || fates.Length == 1 && s.Visit.SeenUnix - fates[0].Start < LoneFateSeconds)
                    return Task.CompletedTask;
                s.AskedWith = s.Visit.Fates.Count;
                return Start(s, "api/live/find", LiveTrackerProtocol.Find(s.Zone, s.DataCenter, fates, s.Check.Length > 0 ? s.Check : null),
                    (answer, now) => TakeFind(s, fates, answer, now), clock);
            }

            if (s.MakePressed || s.Relay is { State: LiveRelayState.Making } && nowMs - s.LastSentMs >= AskRelayMs)
            {
                var make = s.MakePressed;
                (s.MakePressed, s.AskWaiting, s.Relay) = (false, true, new(LiveRelayState.Making));
                return Start(s, $"api/live/{s.Code}/eureka", LiveTrackerProtocol.Relay(s.Ticket, s.Zone, make),
                    (answer, now) => TakeRelayAnswer(s, make, answer, now), clock);
            }

            if (s is { AskWaiting: true, Relay: { Made: true, Waiting: > 0 } } && nowMs - s.LastSentMs >= AskWaitingMs)
            {
                s.AskWaiting = false;
                return Start(s, $"api/live/{s.Code}/eureka", LiveTrackerProtocol.Relay(s.Ticket, s.Zone, false), (answer, now) => TakeWaiting(s, answer, now), clock);
            }

            s.Unsent.RemoveWhere(s.Visit.TooOld);
            LiveEvent[] events = [.. s.Visit.Events.Where(e => s.Unsent.Contains(e) && (s.Stars || e.Kind != LiveEvent.Star)).Take(LiveTrackerProtocol.MaxEvents)];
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
        if (IsClosed(answer))
        {
            WaitClosed(s, now);
            return;
        }
        s.Closed = 0;
        if (answer.Status is 200 or 201)
        {
            var result = LiveTrackerProtocol.ReadFind(answer.Body, sent);
            if (result.Found == LiveTrackerProtocol.Found.Tracker)
            {
                s.WasOther |= s.MaybeCode.Length > 0 && s.MaybeCode != result.Code;
                (s.Code, s.Ticket, s.MaybeCode, s.Check) = (result.Code, result.Ticket, "", "");
                s.Pass = LiveTrackerProtocol.Pass(answer.Body) ?? "";
                s.Stars = LiveTrackerProtocol.TakesStars(answer.Body);
                TakeRelay(s, answer);
                (s.Checking, s.Failures, s.NextMs, s.LastSentMs) = (false, 0, now, now);
                // A new tracker knows nothing yet, so all we know goes there. One we filled before has the ended encounters already.
                if (s.Visit.ToldCode != s.Code)
                    s.Visit.Told.Clear();
                s.Visit.ToldCode = s.Code;
                s.Unsent.UnionWith(s.Visit.Events.Where(e => !s.Visit.Told.Contains(e)));
                s.EurekaToSend = s.OwnEureka;
                TakeEureka(s, answer);
                return;
            }
            if (result.Found == LiveTrackerProtocol.Found.Checking)
            {
                // In Eureka there is a code only with our own last tracker.
                if (result.Code.Length > 0)
                {
                    s.WasOther |= s.MaybeCode.Length > 0 && s.MaybeCode != result.Code;
                    (s.MaybeCode, s.Check) = (result.Code, result.Check);
                }
                (s.Checking, s.Failures) = (true, 0);
                s.NextMs = s.Visit.Fates.Count > s.AskedWith ? now : now + AskAgainMs;
                return;
            }
        }
        if (answer.Status == 400 && sent.Length < LiveTrackerProtocol.FatesNeeded(s.Zone))
            (s.NoToOne, s.Failures, s.NextMs) = (true, 0, now);
        else if (IsNo(answer.Status))
            Refuse(answer.Status);
        else
            Wait(s, answer, now);
    }

    private static void TakeEureka(Session s, LiveAnswer answer)
    {
        if (ForayZones.IsEureka(s.Territory) && LiveTrackerProtocol.Eureka(answer.Body) is { } given)
            s.Eureka = given;
    }

    private void TakeRelay(Session s, LiveAnswer answer)
    {
        if (!ForayZones.IsEureka(s.Territory))
            return;
        s.Relay = LiveTrackerProtocol.Relay(answer.Body);
        if (s.Relay is { Made: true } made)
            last = (s.Zone, made);
    }

    private void TakeRelayAnswer(Session s, bool make, LiveAnswer answer, long now)
    {
        (s.LastSentMs, s.NextMs) = (now, now);
        if (answer.Status == 200 && LiveTrackerProtocol.Relay(answer.Body) is { } it)
        {
            TakeRelay(s, answer);
            // A press that never arrived, or that a restart of the service forgot.
            if (!make && it.State == LiveRelayState.None)
                s.Relay = new(LiveRelayState.Unsure);
            s.Code = LiveTrackerProtocol.Code(answer.Body) ?? s.Code;
        }
        // No answer: it may be there all the same, so the next question is only how it stands.
        else if (answer.Status is >= 400 and < 500 and not (408 or 429))
            s.Relay = new(LiveRelayState.NoAnswer);
        else
            s.NextMs = now + AskRelayMs;
    }

    /// <summary>Only a good answer counts. Whatever else came, the next report says what is the matter.</summary>
    private void TakeWaiting(Session s, LiveAnswer answer, long now)
    {
        (s.LastSentMs, s.NextMs) = (now, now);
        if (answer.Status == 200 && LiveTrackerProtocol.Relay(answer.Body) is { Made: true })
            TakeRelay(s, answer);
    }

    private void TakeEvents(Session s, LiveEvent[] sent, string? eureka, LiveAnswer answer, long now)
    {
        if (IsClosed(answer))
        {
            WaitClosed(s, now); // The code, the ticket and what is unsent stay: the same message goes again.
            return;
        }
        s.Closed = 0;

        switch (answer.Status)
        {
            case 200 when LiveTrackerProtocol.SaysOk(answer.Body):
                Done();
                s.Visit.ToldCode = s.Code = LiveTrackerProtocol.Code(answer.Body) ?? s.Code;
                // Said again each time: it can change when somebody was shut out.
                s.Pass = LiveTrackerProtocol.Pass(answer.Body) ?? "";
                s.Stars = LiveTrackerProtocol.TakesStars(answer.Body);
                TakeRelay(s, answer);
                s.AskWaiting = true;
                s.Visit.Told.UnionWith(sent.Where(e => e is { Kind: LiveEvent.Encounter or LiveEvent.Star, State: LiveEvent.Over } && s.Visit.Events.Any(x => ReferenceEquals(x, e))));
                TakeEureka(s, answer);
                break;
            case 409 when LiveTrackerProtocol.SaysOtherInstance(answer.Body):
                log("Live tracker: another instance, stopped.");
                End(LiveState.OtherInstance);
                break;
            case 403 or 404:
                (s.Code, s.Ticket, s.Pass, s.WasOther, s.Failures, s.NextMs) = ("", "", "", false, 0, now + FindAfterLossMs);
                (s.Relay, s.MakePressed) = (null, false);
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

    private static bool IsClosed(LiveAnswer answer) => answer.Status == 403 && LiveTrackerProtocol.SaysClosed(answer.Body);

    private void WaitClosed(Session s, long now)
    {
        if (s.Closed == 0)
            log("Live tracker: our server doesn't know this key, asking again now and then.");
        (s.Failures, s.Pass) = (0, ""); // It does answer.
        s.NextMs = now + ClosedWaitsMs[Math.Min(s.Closed, ClosedWaitsMs.Length - 1)];
        s.Closed++;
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
