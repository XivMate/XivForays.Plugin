using XivMate.DataGathering.Forays.Dalamud.Core;
using Xunit;
using Settings = XivMate.DataGathering.Forays.Dalamud.Configuration.Configuration;

namespace XivForays.Plugin.Tests;

/// <summary>The leash line and the live tracker: in every build, off for friends until ticked.</summary>
public class FriendsSwitchTests
{
    [Fact]
    public void BothAreOffForFriendsAndOnInTheOwnBuild()
    {
        var fresh = new Settings();
#if XIVFORAYS_OWN
        Assert.True(fresh.TrackerOn() && fresh.OverlayResetTether && fresh.TrackerStartsOnEnter(true));
#else
        Assert.False(fresh.TrackerOn() || fresh.OverlayResetTether || fresh.TrackerStartsOnEnter(true) || fresh.HudResetLine);
#endif
    }

    [Fact]
    public void TickedByAFriendTheyWork()
    {
        var ticked = new Settings { LiveTrackerSwitch = true, OverlayResetTether = true, HudKnown = true };
        Assert.True(ticked.TrackerOn() && ticked.TrackerStartsOnEnter(true) && ticked.HudResetLine);
        Assert.False(ticked.TrackerStartsOnEnter(false)); // Never without "Share what I see".
        ticked.LiveTrackerSwitch = false;
        Assert.False(ticked.TrackerStartsOnEnter(true));
#if !XIVFORAYS_OWN
        ticked.HudKnown = false;
        Assert.True(ticked.HudResetLine); // For friends the line needs no other box.
#endif
    }
}
