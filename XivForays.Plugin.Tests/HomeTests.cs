using XivMate.DataGathering.Forays.Dalamud.Core;
using Xunit;

namespace XivForays.Plugin.Tests;

public class HomeTests
{
    private const string Key = "01234567-89ab-cdef-0123-456789abcdef";
    private static readonly DateTimeOffset Now = new(2026, 1, 2, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void TheAddressCarriesTheSavedKeyBehindTheHashOnly()
    {
        Assert.Equal("https://web.xivforays.com/mine#key=" + Key, Home.MineAddress($"  {Key} "));
        Assert.Equal("https://web.xivforays.com/mine#key=%7B" + Key + "%7D", Home.MineAddress("{" + Key + "}"));
        foreach (var none in new[] { null, "", "   ", "not a key", Key + "&x=1" })
            Assert.Null(Home.MineAddress(none));
    }

    [Fact]
    public void ThePartsFollowTheKey()
    {
        Assert.Equal([HomeButton.Tracker, HomeButton.Web, HomeButton.Settings], Home.Buttons(true));
        Assert.Equal([HomeButton.Settings], Home.Buttons(false));
    }

    [Theory]
    [InlineData(true, true, true, false, "Recording in Eureka Pagos", 0, false)]
    [InlineData(false, true, true, false, "Not recording: sharing is off.", 2, true)]
    [InlineData(true, false, true, false, "Not recording: tick \"Eureka\" in Settings, tab Recording.", 2, false)]
    [InlineData(true, true, true, true, "Not recording: another copy of the plugin is recording.", 2, false)]
    [InlineData(true, true, false, false, "Not recording for a moment: the game is loading.", 1, false)]
    public void TheTopLine(bool sharing, bool ticked, bool ready, bool otherCopy, string line, int tone, bool fix) =>
        Assert.Equal(new HomeTop(line, (HomeTone)tone, fix), Home.Top(ForayZones.EurekaPagos, sharing, ticked, ready, otherCopy, ""));

    [Fact]
    public void TheTopLineSaysZonesAndServerTrouble()
    {
        Assert.Equal("Recording in South Horn", Home.Top(ForayZones.SouthHorn, true, true, true, false, "").Text);
        Assert.Equal("Not recording: you are not in a zone we collect from.", Home.Top(1, true, false, false, false, "").Text);
        Assert.Equal("Not sending: the server refused your key.",
            Home.Top(1, true, false, false, false, ObservationUploader.RefusedText).Text);
        Assert.Equal(HomeTone.Bad, Home.Top(ForayZones.Zadnor, true, true, true, false, ObservationUploader.AddressText).Tone);
    }

    [Fact]
    public void TheKeyFieldIsThereWithoutAKeyAndForARefusedOne()
    {
        Assert.True(Home.AsksForKey("", ""));
        Assert.False(Home.AsksForKey(Key, ""));
        Assert.True(Home.AsksForKey(Key, ObservationUploader.RefusedText));
        Assert.Null(Home.Also(ObservationUploader.RefusedText));
        Assert.Null(Home.Also(""));
        Assert.Equal(ObservationUploader.EarlierKeyText, Home.Also(ObservationUploader.EarlierKeyText));
    }

    [Theory]
    [InlineData(5, "just now")]
    [InlineData(60, "1 minute ago")]
    [InlineData(3599, "59 minutes ago")]
    [InlineData(3600, "1 hour ago")]
    [InlineData(90000, "25 hours ago")]
    public void TheLastUploadIsATimeAgo(int seconds, string ago) =>
        Assert.Equal("Last upload: " + ago, Home.LastUpload(Status(UploadOutcome.Accepted, Now.AddSeconds(-seconds)), Now));

    [Fact]
    public void NothingSentAndAFailureAreSaid()
    {
        Assert.StartsWith("Last upload: nothing sent yet", Home.LastUpload(Status(null, null), Now));
        var failed = Status(UploadOutcome.Unreachable, Now.AddHours(-1)) with
        {
            LastFailure = new(Now.AddMinutes(-2), DebugSummary.Problem.Upload, UploadOutcome.Unreachable)
        };
        Assert.Equal("Last upload: did not go through 2 minutes ago. It is tried again by itself.", Home.LastUpload(failed, Now));
        Assert.Equal("Last upload: did not go through 2 minutes ago.",
            Home.LastUpload(failed with { LastOutcome = UploadOutcome.Drop }, Now));
    }

    private static UploadStatus Status(UploadOutcome? outcome, DateTimeOffset? accepted) =>
        new(0, 0, 0, 0, 0, 0, 0, 0, 0, outcome, accepted, 0);

    [Fact]
    public void TheCopiesUseTheTrackerHereOrTheLastOne()
    {
        var here = new LiveRelay(LiveRelayState.Made, "abc123", "made up");
        var last = new LiveRelay(LiveRelayState.Made, "def456", "made up too");
        var view = default(LiveView);
        Assert.Null(LiveTrackerHome.Made(view));
        Assert.Equal(last, LiveTrackerHome.Made(view with { Last = ("zone", last) }));
        Assert.Equal(here, LiveTrackerHome.Made(view with { Relay = here, Last = ("zone", last) }));
        Assert.Equal("ffxiv-eureka tracker abc123", LiveTrackerHome.Line(view with { Relay = here, Last = ("zone", last) }));
        // In the next instance, before its own is made.
        Assert.Equal("Your last ffxiv-eureka tracker, gets no new NMs: def456",
            LiveTrackerHome.Line(view with { Relay = new LiveRelay(LiveRelayState.None), Last = ("zone", last) }));
    }

    [Fact]
    public void TheTrackerLineAndItsOnePress()
    {
        var off = default(LiveView);
        Assert.True(LiveTrackerHome.CanOpen(off, true, true, true, false));
        Assert.False(LiveTrackerHome.CanOpen(off, false, true, true, false)); // Sharing off: tracker off.
        Assert.False(LiveTrackerHome.CanOpen(off, true, false, true, false));
        Assert.Equal(new LiveTrackerHome.Head("Live tracker: off, sharing is off.", null, null), LiveTrackerHome.Top(off, false, false, true, true));
        Assert.Equal(true, LiveTrackerHome.Top(off, true, true, false, true).Stop);
        Assert.Equal(false, LiveTrackerHome.Top(off, true, false, false, true).Stop);
        var waiting = off with { State = LiveState.Waiting, Zone = "zadnor" };
        Assert.False(LiveTrackerHome.CanOpen(waiting, true, true, true, false));
        var checking = off with { State = LiveState.Checking, MaybeCode = "K7Q2" };
        Assert.False(LiveTrackerHome.CanOpen(checking, true, true, true, true)); // That page only looks.
        var live = off with { State = LiveState.Live, Code = "K7Q2" };
        Assert.True(LiveTrackerHome.CanOpen(live, true, true, true, true));
        Assert.Equal(new LiveTrackerHome.Head("Live tracker: on, code K7Q2", true, null), LiveTrackerHome.Top(live, true, true, true, true));
    }

    [Fact]
    public void TheLastPublicTrackerStaysAfterLeaving()
    {
        var made = new LiveRelay(LiveRelayState.Made, "abc123", "made up");
        var after = default(LiveView) with { State = LiveState.LeftInstance, Last = ("zone", made) };
        Assert.Equal(made, LiveTrackerHome.Made(after));
        Assert.Equal("Your last ffxiv-eureka tracker, gets no new NMs: abc123", LiveTrackerHome.Line(after));
    }

    [Fact]
    public void MakingAPublicTrackerWaitsForTheLiveOne()
    {
        Assert.False(LiveTrackerHome.CanMake(null, 0));
        Assert.Equal("Open the live tracker first.", LiveTrackerHome.MakeLine(null, 0));
        Assert.True(LiveTrackerHome.CanMake(new LiveRelay(LiveRelayState.None), 0));
        Assert.Null(LiveTrackerHome.MakeLine(new LiveRelay(LiveRelayState.None), 0));
        Assert.False(LiveTrackerHome.CanMake(new LiveRelay(LiveRelayState.Making), 0));
        Assert.Null(LiveTrackerHome.Follows(null, default));
        Assert.Contains("abc123", LiveTrackerHome.Follows("abc123", default));
    }
}
