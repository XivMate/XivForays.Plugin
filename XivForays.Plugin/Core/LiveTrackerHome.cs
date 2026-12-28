namespace XivMate.DataGathering.Forays.Dalamud.Core;

internal static class LiveTrackerHome
{
    /// <summary>The ffxiv-eureka tracker the home window copies from: this instance's, or else the last one, after leaving.</summary>
    public static LiveRelay? Made(LiveView view) => view.Relay is { Made: true } here ? here : view.Last?.Relay is { Made: true } last ? last : null;

    /// <summary>The line above the copies. An older tracker is called that, or it is shared for the instance the player is in now.</summary>
    public static string Line(LiveView view) => (view.Relay is { Made: true } ? "ffxiv-eureka tracker " : "Your last ffxiv-eureka tracker, gets no new NMs: ") + Made(view)?.Id;

    public const string LookHint = "Whoever has it can look, not change.";
    public const string EditHint = "Whoever has it can change times too.";

    /// <summary>The tracker's line. <paramref name="Stop"/>: true shows Stop, false Start, null neither.</summary>
    public readonly record struct Head(string Line, bool? Stop, string? Under);

    public static Head Top(LiveView view, bool sharing, bool wanted, bool inZone, bool hasService)
    {
        if (!sharing)
            return new("Live tracker: off, sharing is off.", null, null);
        if (!hasService)
            return new("Live tracker: off.", null, LiveTrackerWords.NoService);
        if (view is { State: LiveState.Live, Closed: false, Trouble: false, Paused: false })
            return new("Live tracker: on, code " + view.Code, true, null);
        if (On(view))
            return new("Live tracker: on, no page yet", true, LiveTrackerWords.Status(view));
        if (!wanted)
            return new("Live tracker: stopped", false, "It stays off until you press Start.");
        if (!inZone)
            return new("Live tracker: starts by itself", true, LiveTrackerWords.WrongZone);
        return new("Live tracker: off", false, view.State == LiveState.Off ? null : LiveTrackerWords.Status(view));
    }

    /// <summary>One press opens the page, or starts the tracker and opens it. While it is on without a page yet, there is nothing to press.</summary>
    public static bool CanOpen(LiveView view, bool sharing, bool inZone, bool hasService, bool hasLink) =>
        sharing && (On(view) ? view.State == LiveState.Live && hasLink : inZone && hasService);

    public static bool CanMake(LiveRelay? relay, long nowMs) =>
        relay != null && relay.State is not (LiveRelayState.Making or LiveRelayState.Off) && !(relay.RetryAtMs > nowMs);

    /// <summary>Under "Make a public tracker": why it is greyed, or how the last press went. Null: nothing to add.</summary>
    public static string? MakeLine(LiveRelay? relay, long nowMs) => relay == null ? "Open the live tracker first."
        : relay.State == LiveRelayState.None ? null : LiveTrackerWords.Relay(relay, nowMs);

    /// <summary>A ffxiv-eureka tracker that was put in or passed on is not lost sight of: it is used in Tracker options.</summary>
    public static string? Follows(string? own, LiveView view) => own != null ? $"You follow ffxiv-eureka tracker {own} (Tracker options)."
        : view.Eureka is { Count: > 0 } given ? $"Somebody here uses ffxiv-eureka tracker {given[0]} (Tracker options)." : null;

    private static bool On(LiveView view) => view.State is LiveState.Waiting or LiveState.Checking or LiveState.Live;
}
