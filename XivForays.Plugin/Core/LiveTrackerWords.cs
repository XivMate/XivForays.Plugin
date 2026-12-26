namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>What the live tracker says to the player.</summary>
internal static class LiveTrackerWords
{
    public const string About = "See what is up in this instance on a second screen or your phone. Friends with the code see the same.";
    public const string Sends = "Sends: the zone, its events, when they start and end. Nothing about you or anybody else.";
    public const string NoService = "No tracker address is set. Nothing is sent.";
    public const string NoSite = "No page address is set, so there is no link yet.";
    public const string WrongZone = "Go into Eureka, the Southern Front, Zadnor or a Horn first.";
    public const string EurekaHow = "Have a ffxiv-eureka tracker, for example from the Eureka Linker? Copy its link there and paste it here.";
    public const string EurekaSends = "While the live tracker is on, its ID goes to others with this plugin in your instance. Never the password. While it is off, nothing is sent.";
    public const string EurekaGiven = "Somebody in this instance uses this ffxiv-eureka tracker:";
    public const string EurekaOther = "Somebody in this instance uses another one:";
    public const string NoEurekaTracker = "That is no ffxiv-eureka link.";

    public static string Status(LiveView view) => view switch
    {
        { Trouble: true } => "The tracker doesn't answer. Trying again.",
        { Paused: true } => "Waiting until you are back in the field.",
        { State: LiveState.Waiting, Fates: < LiveTrackerProtocol.MinFates } =>
            $"Finding out which instance this is: {view.Fates} of {LiveTrackerProtocol.MinFates} FATEs seen. Nothing is sent yet.",
        { State: LiveState.Waiting } => "Looking for the tracker of this instance.",
        { State: LiveState.Checking } => "Not sure yet which instance this is. One more FATE will tell.",
        { State: LiveState.Live } => "On. It stops when you leave.",
        { State: LiveState.LeftInstance } => "Off. You left the instance.",
        { State: LiveState.OtherInstance } => "Off. That tracker is for another instance. Press the button to find yours.",
        { State: LiveState.Refused } => "Off. The tracker said no.",
        _ => "Off."
    };
}
