using System;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>What the live tracker says to the player.</summary>
internal static class LiveTrackerWords
{
    public const string Sends = "Starts by itself in each visit while \"Share what I see\" is ticked, and sends your data center, the zone, its events and their times. No names, no places. Stop holds it until you press Start.";
    public const string SwitchHelp = "Off. Ticked, it starts by itself in each visit while \"Share what I see\" is ticked, and sends your data center, the zone, its events and their times. No names, no places.";
    public const string AlsoRuns = "Also runs a live tracker for your instance: events and times, never names.";
    public const string NoService = "No tracker address is set. Nothing is sent.";
    public const string NoPage = "The page isn't open to friends yet. The tracker runs without it.";
    public const string EditHint = "Whoever has the link with edit can change times. The other one only shows them.";
    public const string WrongZone = "Go into Eureka, the Southern Front, Zadnor or a Horn first.";
    public const string EurekaHow = "Have a ffxiv-eureka tracker, for example from the Eureka Linker? Copy its link there and paste it here.";
    public const string EurekaSends = "While the live tracker is on, its ID goes to others with this plugin in your instance. Never the password. While it is off, nothing is sent.";
    public const string EurekaGiven = "Somebody in this instance uses this ffxiv-eureka tracker:";
    public const string EurekaOther = "Somebody in this instance uses another one:";
    public const string PublicHow = "Or look at the public ones for your data center. Each press asks ffxiv-eureka once, through our service.";
    public const string PublicFits = "Looks like yours";
    public const string PublicOthers = "Public trackers, newest first. Compare the NMs before you trust one:";
    public const string NoEurekaTracker = "That is no ffxiv-eureka link.";

    public const string RelayHow = "Makes a tracker on ffxiv-eureka.com with every NM seen so far that still counts. New ones are added by themselves.";
    public const string RelayMade = "Each NM your plugin sees is written there once. What somebody sets by hand stays.";
    public const string RelayShare = "Whoever has the password too can change it.";
    public const string RelayLast = "Your last tracker, to share. Your plugin adds nothing to it any more.";

    /// <summary>Under the button, or beside the tracker once it is there.</summary>
    public static string Relay(LiveRelay relay, long nowMs) => relay.State switch
    {
        LiveRelayState.Made => relay.Waiting switch { 0 => RelayMade, 1 => "1 NM is still to be written there.", var n => n + " NMs are still to be written there." },
        LiveRelayState.Making => "Making it.",
        LiveRelayState.Wait => $"Too many new trackers just now. Press again in {Math.Max(1, ((relay.RetryAtMs ?? nowMs) - nowMs + 59_999) / 60_000)} min.",
        LiveRelayState.Refused => "ffxiv-eureka said no. Press again later.",
        LiveRelayState.Off => "Switched off at the moment.",
        LiveRelayState.Gone => "The one you had is gone. Press to make another.",
        LiveRelayState.NoAnswer => "That didn't work. Press again later.",
        LiveRelayState.Unsure => "No clear answer. Press again to make one.",
        _ => RelayHow
    };

    public const string UnknownKey = "Your key isn't on our tracker list yet. Ask us.";

    public static string Status(LiveView view) => view switch
    {
        { Closed: true } => UnknownKey,
        { Trouble: true } => "The tracker doesn't answer. Trying again.",
        { Paused: true } => "Paused while you are in the raid.",
        { State: LiveState.Waiting, Fates: 0 } when !LiveTrackerProtocol.IsEureka(view.Zone) => "Waiting for the first FATE. Nothing is sent yet.",
        { State: LiveState.Waiting } when view.Fates < LiveTrackerProtocol.FatesNeeded(view.Zone) =>
            $"Finding out which instance this is: {view.Fates} of {LiveTrackerProtocol.MinFates} FATEs seen.{(view.Asked ? "" : " Nothing is sent yet.")}",
        { State: LiveState.Waiting } => "Looking for the tracker of this instance.",
        { State: LiveState.Checking, WasOther: true } => "That was another instance. Still looking for yours.",
        { State: LiveState.Checking, MaybeCode.Length: > 0 } => "This may be your instance. The next FATE will tell.",
        { State: LiveState.Checking } => "Not sure yet which instance this is. One more FATE will tell.",
        { State: LiveState.Live, WasOther: true } => "The first one was another instance. This one is yours.",
        { State: LiveState.Live } => "On. It stops when you leave.",
        { State: LiveState.LeftInstance } => "Off. You left the instance.",
        { State: LiveState.OtherInstance } => "Off. That tracker is for another instance. Press the button to find yours.",
        { State: LiveState.Refused } => "Off. The tracker said no.",
        _ => "Off."
    };

    public static string Public(PublicState state) => state switch
    {
        PublicState.Asking => "Asking.",
        PublicState.Shown => "No public tracker for this zone right now.",
        PublicState.NoAnswer => "No answer. Press again later.",
        PublicState.SwitchedOff => "Our service doesn't ask ffxiv-eureka at the moment.",
        _ => ""
    };

    /// <summary>"changed 25 min ago, 3 NMs popped in the last 2 hours"</summary>
    public static string Tracker(PublicTracker tracker, long nowUnix)
    {
        var minutes = Math.Max(0, nowUnix - tracker.Updated) / 60;
        var pops = 0;
        foreach (var pop in tracker.Pops)
            if (nowUnix - pop.At is >= -60 and < 7200)
                pops++;
        return $"changed {(minutes < 120 ? minutes + " min" : minutes / 60 + " h")} ago, {pops} {(pops == 1 ? "NM" : "NMs")} popped in the last 2 hours";
    }
}
