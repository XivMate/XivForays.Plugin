using System;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>What the live tracker says to the player.</summary>
internal static class LiveTrackerWords
{
    public const string About = "See what is up in this instance on a second screen or your phone. Friends with the code see the same.";
    public const string Sends = "Sends after you press: your data center, the zone, its events, when they start and end. No names, no places.";
    public const string NoService = "No tracker address is set. Nothing is sent.";
    public const string NoSite = "No page address is set, so there is no link yet.";
    public const string WrongZone = "Go into Eureka, the Southern Front, Zadnor or a Horn first.";
    public const string EurekaHow = "Have a ffxiv-eureka tracker, for example from the Eureka Linker? Copy its link there and paste it here.";
    public const string EurekaSends = "While the live tracker is on, its ID goes to others with this plugin in your instance. Never the password. While it is off, nothing is sent.";
    public const string EurekaGiven = "Somebody in this instance uses this ffxiv-eureka tracker:";
    public const string EurekaOther = "Somebody in this instance uses another one:";
    public const string PublicHow = "Or look at the public ones for your data center. Each press asks ffxiv-eureka once, through our service.";
    public const string PublicFits = "Looks like yours";
    public const string PublicOthers = "Public trackers, newest first. Compare the NMs before you trust one:";
    public const string NoEurekaTracker = "That is no ffxiv-eureka link.";

    public static string Status(LiveView view) => view switch
    {
        { Trouble: true } => "The tracker doesn't answer. Trying again.",
        { Paused: true } => "Paused while you are in the raid.",
        { State: LiveState.Waiting, Fates: 0 } when !LiveTrackerProtocol.IsEureka(view.Zone) => "Waiting for the first FATE. Nothing is sent yet.",
        { State: LiveState.Waiting } when view.Fates < LiveTrackerProtocol.FatesNeeded(view.Zone) =>
            $"Finding out which instance this is: {view.Fates} of {LiveTrackerProtocol.MinFates} FATEs seen. Nothing is sent yet.",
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
