using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

public class GameFactsTests
{
    private const uint Own = 0x10012345, Other = 0x10067890, Coffer = 0x40001234;
    private static readonly Guid Visit = Guid.Parse("4463f91b-5bd4-4d59-8830-261375699a11");
    private readonly GameFacts facts = new(row => row is 1233 or 2164 or 5409);
    private int asked;

    private Guid visit = Visit;

    private Observation Basis()
    {
        asked++;
        return new() { ObservedAtMs = 5000, VisitId = visit, TerritoryId = 920, MapId = 606, CaptureSession = 1, CaptureSeq = 2, CaptureTickUs = 3, ServerOffsetMs = -4 };
    }

    private Observation? Control(uint entity, uint category, uint[] values, uint target = 0, uint territory = 920, long now = 0) =>
        facts.Control(Basis, visit, territory, entity, Own, category, [.. values, .. new uint[6 - values.Length]], target, now);

    private List<Observation> Tick(long now, Guid? at = null, PacketPath? path = PacketPath.On) => facts.Tick(Basis, at ?? visit, path, PacketPathWhy.Gap, now);

    private static void Is(GameFact fact, long[]? values, Observation? record)
    {
        Assert.Equal((ObservationKind.GameFact, (byte)fact), (record!.Kind, record.Fact!.Value));
        Assert.Equal(values, record.FactValues);
        PayloadPrivacyTests.AssertReviewed(record);
    }

    [Fact]
    public void AnOwnAwardIsKeptAsItCameAndNobodyElsesIs()
    {
        Is(GameFact.OwnAward, [1233, 30884, 2], Control(Own, 517, [1233, 30884, 2]));
        Assert.Null(Control(Other, 517, [1233, 30884, 2]));
        Assert.Null(Control(Own, 517, [9999, 1]));
        Assert.Null(Control(Own, 517, [5409, 1])); // a row that can name a quest
    }

    [Fact]
    public void WithoutAnOwnNumberNothingIsOurs()
    {
        Assert.Null(facts.Control(Basis, Visit, 920, 0, 0, 517, [1233, 1, 1, 0, 0, 0], 0, 0));
        Assert.Null(facts.Control(Basis, Visit, 920, 0, 0, 3, [0, 21, 0, 0, 0, 0], Coffer, 0));
    }

    [Fact]
    public void AValueThatCouldBeSomebodysNumberIsNotKept()
    {
        Is(GameFact.FateMessage, [2353, 1600, 4, GameFacts.Large], Control(0, 2353, [1600, 4, Other]));
        Is(GameFact.DirectorStep, [0x20, 0x80000016, GameFacts.Large, 1], Control(0, 109, [0x80040020, 0x80000016, Own, 1]));
        Is(GameFact.DirectorStep, [0x20, 0x40000001], Control(0, 109, [0x80040020, 0x40000001]));
        Is(GameFact.DirectorStep, [0x20, GameFacts.Large], Control(0, 109, [0x80040020, Other]));
        Is(GameFact.DirectorStep, [0x20, GameFacts.Large], Control(0, 109, [0x80040020, Coffer]));
    }

    [Fact]
    public void ACofferIsKeptWithoutItsOpenerAndAUseOnlyWhenItIsOurs()
    {
        var opened = Control(Coffer, 413, [16, 32]);
        Is(GameFact.CofferOpened, null, opened);
        Assert.Equal(Coffer, opened!.ObjectId);
        var used = Control(Own, 3, [0, 21], Coffer);
        Is(GameFact.ObjectUsed, null, used);
        Assert.Equal(Coffer, used!.ObjectId);
        Assert.Null(Control(Own, 3, [0, 21], Other)!.ObjectId);
        Assert.Null(Control(Other, 3, [0, 21], Coffer));
    }

    [Fact]
    public void TheEurekaDirectorsSteadyStepIsOnlyCounted()
    {
        Assert.Null(Control(0, 109, [0x80040010, 4, 7], territory: ForayZones.EurekaPagos));
        Is(GameFact.DirectorStep, [0x10, 4, 7], Control(0, 109, [0x80040010, 4, 7]));
    }

    [Fact]
    public void UnknownMessagesAreCountedWithoutTheirValues()
    {
        Tick(0);
        for (var i = 0; i < 5; i++) Assert.Null(Control(Other, 777, [Other, 42], now: 100));
        Assert.Null(Control(Coffer, 6, [Own])); // a death has its own record
        facts.Line(Basis, Visit, 7300, 200);
        facts.Line(Basis, Visit, 5409, 200); // can name a quest
        Assert.Equal(1, asked);
        Assert.Empty(Tick(100 + GameFacts.CountMs - 1));
        var counts = Assert.Single(Tick(100 + GameFacts.CountMs));
        Is(GameFact.Unread, null, counts);
        Assert.Equal([777, 5], Assert.Single(counts.UnreadControls!));
        Assert.Equal([7300, 1], Assert.Single(counts.UnreadLines!));
        Assert.Equal((5000, GameFacts.CountMs), (counts.ObservedAtMs, counts.UnreadForMs));
        Assert.Empty(Tick(500_000));
    }

    [Fact]
    public void CountsBelongToTheirVisitAndStayBounded()
    {
        Tick(0);
        for (uint c = 1000; c < 1200; c++) Control(0, c, []);
        var next = Guid.NewGuid();
        var counts = Assert.Single(Tick(10, next));
        Assert.Equal(Visit, counts.VisitId);
        Assert.Equal(GameFacts.MaxCounted + 1, counts.UnreadControls!.Length);
        Assert.Equal([0, 200 - GameFacts.MaxCounted], counts.UnreadControls[0]);
    }

    [Fact]
    public void ALossOfThePacketPathIsMarkedAndItsReturnToo()
    {
        Assert.Empty(Tick(0));
        Is(GameFact.PathChanged, [0, 2], Assert.Single(Tick(1, path: PacketPath.Off)));
        Assert.Empty(Tick(2, path: PacketPath.Off));
        Is(GameFact.PathChanged, [1, 2], Assert.Single(Tick(3)));
        Is(GameFact.PathChanged, [0, 2], Assert.Single(Tick(4, Guid.NewGuid(), PacketPath.Off)));
    }

    [Fact]
    public void ALoadingScreenSaysNothingAboutThePath()
    {
        Tick(0);
        Is(GameFact.PathChanged, [0, 2], Assert.Single(Tick(1, path: PacketPath.Off)));
        Assert.Empty(Tick(2, path: null));
        Assert.Empty(Tick(3, path: PacketPath.Off));
        Control(0, 777, [], now: 4);
        Assert.Single(Tick(5, Guid.NewGuid(), null)); // the counts still leave
    }

    [Fact]
    public void AVisitThatChangesBetweenTwoTicksTakesNoCountsOfTheOther()
    {
        Tick(0);
        Control(0, 777, [], now: 10);
        visit = Guid.NewGuid();
        Control(0, 778, [], now: 20);
        facts.Line(Basis, visit, 7300, 30);
        var old = Assert.Single(Tick(40));
        Assert.Equal((Visit, 10), (old.VisitId, old.UnreadForMs));
        Assert.Equal([777, 1], Assert.Single(old.UnreadControls!));
        Assert.Null(old.UnreadLines);
        var next = Assert.Single(Tick(20 + GameFacts.CountMs));
        Assert.Equal(visit, next.VisitId);
        Assert.Equal([778, 1], Assert.Single(next.UnreadControls!));
        Assert.Equal([7300, 1], Assert.Single(next.UnreadLines!));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ANumberInASystemLineThatCouldBeSomebodysIsNotSent(bool on)
    {
        var path = on ? PacketPath.On : PacketPath.Off;
        var line = Basis() with { Kind = ObservationKind.Notice, NoticeRow = 589, NoticeParams = [0, 0x0FFFFFFF, 0x10000000, unchecked((int)0x80000001), 12] };
        Assert.Equal([0, 0x0FFFFFFF, -1, -1, 12], PacketStamp.AtEnqueue(line, path, PacketPathWhy.Gap).NoticeParams!);
        Assert.Equal([1, 2], PacketStamp.AtEnqueue(line with { NoticeParams = [1, 2] }, path, PacketPathWhy.Gap).NoticeParams!);
        Assert.Null(PacketStamp.AtEnqueue(line with { NoticeParams = null }, path, PacketPathWhy.Gap).NoticeParams);
    }

    [Fact]
    public void ALostPathTakesNothingOfAFactAway()
    {
        var fact = Control(Own, 517, [1233, 30884, 2])!;
        Assert.Same(fact, PacketStamp.AtEnqueue(fact, PacketPath.Off, PacketPathWhy.Gap));
    }

    [Theory]
    [InlineData(64, "Your courage wavers. Your mettle decreases by 0...", true)]
    [InlineData(64, "You attain Resistance rank UNKNOWN!", true)]
    [InlineData(64, "You earn the achievement!", false)]
    [InlineData(43, "You gain the effect of Reraise.", false)]
    public void TheCounterChannelIsKept(uint channel, string text, bool kept) => Assert.Equal(kept, LogNotices.IsRewardNotice(channel, text));
}
