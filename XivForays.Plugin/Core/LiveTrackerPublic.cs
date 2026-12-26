using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>A pop time in a public ffxiv-eureka tracker, with our FATE number of the NM. Unix seconds.</summary>
internal readonly record struct PublicPop(uint Id, long At);

/// <summary>A tracker somebody made public on ffxiv-eureka. The site does not know which instance it is for.</summary>
internal sealed record PublicTracker(string Id, long Updated, IReadOnlyList<PublicPop> Pops);

internal enum PublicState { NotAsked, Asking, Shown, NoAnswer, SwitchedOff }

/// <param name="Looks">The one whose NM times fit what this plugin saw, or null.</param>
internal sealed record PublicView(PublicState State, IReadOnlyList<PublicTracker> Trackers, string? Looks);

/// <summary>
/// The public ffxiv-eureka trackers of the player's data center and zone, asked from OUR service. One press is one question: nothing
/// is ever asked again by itself. Which one fits is worked out here, so what the plugin saw stays on this PC.
/// </summary>
internal sealed class LiveTrackerPublic(ILiveTrackerHttp http) : IDisposable
{
    public const int MaxTrackers = 30, MaxPops = 32;
    /// <summary>People press the time by hand, or their plugin a moment after the pop.</summary>
    public const long SlackSeconds = 120;
    public const int NmsToFit = 2;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly Lock gate = new();
    private readonly HashSet<LiveFate> seen = [];
    private IReadOnlyList<PublicTracker> trackers = [];
    private PublicState state;
    private CancellationTokenSource? asking;
    private bool disposed;

    private sealed record AskBody(int V, string Zone, string Dc);
    private sealed record PopBody(uint Id, long At);
    private sealed record TrackerBody(string? Id, long Updated, PopBody?[]? Pops);
    private sealed record AnswerBody(string? Status, TrackerBody?[]? Trackers);

    public PublicView View
    {
        get { lock (gate) return new(state, trackers, Fits(trackers, seen)); }
    }

    /// <summary>A list is shown or on its way, so the NMs are worth looking at.</summary>
    public bool Wanted { get { lock (gate) return state is not PublicState.NotAsked; } }

    /// <summary>For the tests: ends when the answer was taken in.</summary>
    internal Task Answered { get; private set; } = Task.CompletedTask;

    /// <summary>The button. False when there is nothing to ask with, or the last question is still open.</summary>
    public bool Ask(string? address, string? zone, string? dataCenter)
    {
        lock (gate)
        {
            if (disposed || state == PublicState.Asking || zone == null || !LiveTrackerProtocol.IsEureka(zone) ||
                LiveTrackerProtocol.Address(address) is not { } service || LiveTrackerProtocol.DataCenter(dataCenter) is not { } dc)
                return false;
            state = PublicState.Asking;
            var mine = asking = new CancellationTokenSource();
            var body = JsonSerializer.SerializeToUtf8Bytes(new AskBody(LiveTrackerProtocol.Version, zone, dc), Json);
            Answered = Task.Run(async () =>
            {
                LiveAnswer answer;
                try { answer = await http.Post(new Uri(service, "api/live/public"), body, mine.Token).ConfigureAwait(false); }
                catch (Exception) { answer = default; }
                lock (gate)
                    if (asking == mine) // Not left the zone meanwhile.
                        Take(answer);
            });
            return true;
        }
    }

    private void Take(LiveAnswer answer)
    {
        asking = null;
        if (answer.Status == 200 && Read(answer.Body) is { } list)
            (state, trackers) = (PublicState.Shown, list);
        else // An older list stays on the screen no longer than its question.
            (state, trackers) = (answer.Status == 503 ? PublicState.SwitchedOff : PublicState.NoAnswer, []);
    }

    /// <summary>The newest first. An entry with an odd ID is left out, whatever else it says.</summary>
    internal static IReadOnlyList<PublicTracker>? Read(byte[]? body)
    {
        try
        {
            if (body == null || JsonSerializer.Deserialize<AnswerBody>(body, Json) is not { Status: "ok", Trackers: { } all })
                return null;
            return [.. all.OfType<TrackerBody>().Where(t => t.Id is { Length: 6 } id && LiveTrackerProtocol.EurekaId(id) == id)
                .DistinctBy(t => t.Id).OrderByDescending(t => t.Updated).Take(MaxTrackers)
                .Select(t => new PublicTracker(t.Id!, t.Updated, [.. (t.Pops ?? []).OfType<PopBody>().Take(MaxPops).Select(p => new PublicPop(p.Id, p.At))]))];
        }
        catch (JsonException) { return null; }
    }

    /// <summary>The running FATEs the plugin sees. Kept on this PC.</summary>
    public void Look(IReadOnlyCollection<FateSnapshot> fates)
    {
        lock (gate)
            if (state != PublicState.NotAsked)
                foreach (var fate in fates)
                    if (fate.State == FateLifecycle.Running && fate.StartedAt > 0)
                        seen.Add(new(fate.FateId, fate.StartedAt));
    }

    /// <summary>At least two different NMs at the times we saw them start. Of several the one with the most, then the newest.</summary>
    internal static string? Fits(IReadOnlyList<PublicTracker> trackers, IReadOnlyCollection<LiveFate> seen) => trackers
        .Select(t => (t.Id, t.Updated, Same: t.Pops.Where(p => seen.Any(f => f.Id == p.Id && Math.Abs(f.Start - p.At) <= SlackSeconds))
            .Select(p => p.Id).Distinct().Count()))
        .Where(t => t.Same >= NmsToFit).OrderByDescending(t => t.Same).ThenByDescending(t => t.Updated).Select(t => t.Id).FirstOrDefault();

    /// <summary>The zone was left: another instance has other times.</summary>
    public void Clear()
    {
        lock (gate)
        {
            asking?.Cancel();
            (asking, state, trackers) = (null, PublicState.NotAsked, []);
            seen.Clear();
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            disposed = true;
            Clear();
        }
    }
}
