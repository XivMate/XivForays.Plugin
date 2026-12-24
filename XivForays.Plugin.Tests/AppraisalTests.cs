using System.Text.Json;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

public class AppraisalTests
{
    private const uint Violence = 30891, Focus = 30913, Slash = 30917, Death = 30918, Rage = 33769, Ferocity = 33770, StoneskinTwo = 33781;
    private static readonly Guid Visit = Guid.NewGuid();

    // Five rounds recorded on 24 Dec 2026: ms from the start, stock afterwards, ms to the result, result, and 1 when the game said
    // first that it throws it away.
    private static readonly Dictionary<uint, string> Rounds = new()
    {
        [33776] =
            "0:19:1:33791 424:18:0:33791 742:17:1:33791 1089:16:0:33791 1467:15:0:33791 1762:14:1:33791 2118:13:0:33791 " +
            "2435:12:0:33791 2808:11:0:33791 3127:10:0:33791 3453:9:0:33791 3808:8:0:33791 4119:7:0:33791 4475:6:0:33791 " +
            "4841:5:0:33791 5190:4:1:33791 5495:3:0:33791 5862:2:0:33791 6237:1:0:33791 6537:0:0:33791",
        [33768] =
            "0:102:0:33780 444:101:0:33780 742:100:0:33780 1092:99:0:33780 1410:98:1:33780 1795:97:1:33780 2118:96:0:33780 " +
            "2471:95:0:33780 2782:94:0:33780 3137:93:0:33780 3505:92:0:33780 3825:91:0:33780 4173:90:0:33780 4531:89:0:33780 " +
            "4846:88:0:33780 5218:87:0:33780 5498:86:0:33780 5866:85:0:33780 6228:84:0:33780 6522:83:1:33780 6893:82:0:33780 " +
            "7241:81:0:33780 7558:80:0:33780 7916:79:1:33780 8226:78:1:33780 8574:77:0:33780 8927:76:0:33780 9282:75:1:33780 " +
            "9667:74:1:33780 9964:73:0:33780 10312:72:1:33780 10623:71:0:33780 10985:70:0:33780 11333:69:0:33780 " +
            "11649:68:0:33780 12016:67:0:33780 12364:66:0:33780 12717:65:0:33780 13034:64:0:33780 13380:63:1:33780 " +
            "13688:62:0:33780 14106:61:0:33780 14366:60:1:33780 14740:59:0:33780 15075:58:0:33780 15442:57:0:33780 " +
            "15735:56:1:33780 16162:55:0:33780 16479:54:0:33780 16771:53:0:33780 17133:52:0:33780 17449:51:1:33780 " +
            "17811:50:1:33780 18152:49:1:33780 18467:48:0:33780 18812:47:0:33780 19181:46:56:33780 19498:45:0:33780 " +
            "19851:44:0:33780 20208:43:0:33780 20524:42:0:33780 20875:41:0:33780 21314:40:0:33780",
        [33769] =
            "0:13:0:33781 167:12:0:33781 554:11:0:33781 851:10:0:33781 1226:9:0:33782 1550:8:0:33781 1868:7:0:33781 " +
            "2232:6:0:33781 2597:5:0:33781 2898:4:0:33781 3253:3:0:33782 3571:2:0:33781 3925:1:0:33782 4274:0:0:33781",
        [33770] =
            "0:9:0:33781 409:8:1:33781 765:7:0:33781 1061:6:0:33781 1429:5:0:33783 1793:4:0:33781 2093:3:0:33783 " +
            "2505:2:0:33781 2800:1:1:33781 3148:0:0:33781",
        [30891] =
            "0:196:0:30918 390:195:0:30913:1 744:194:1:30918 1112:193:1:30918 1473:192:0:30918 1769:191:0:30918 " +
            "2223:190:0:30913:1 2434:189:0:30918 2834:188:0:30918 3146:187:1:30918 3518:186:0:30918 3815:185:0:30918 " +
            "4133:184:0:30918 4482:183:0:30918 4848:182:0:30913:1 5200:181:1:30917 5575:180:1:30917 5866:179:1:30913:1 " +
            "6226:178:0:30913:1 6530:177:0:30918 6903:176:0:30917 7253:175:1:30913:1 7555:174:0:30918 7935:173:0:30918 " +
            "8218:172:0:30918 8588:171:0:30913:1 8933:170:0:30913:1 9250:169:0:30917 9673:168:0:30918 9969:167:0:30913:1 " +
            "10321:166:0:30918 10672:165:0:30918 11039:164:0:30918 11352:163:0:30918 11722:162:0:30918 12015:161:0:30918 " +
            "12504:160:0:30918 12767:159:0:30913:1 13134:158:0:30913:1 13441:157:1:30918 13795:156:0:30913:1 " +
            "14229:155:1:30918 14459:154:0:30918 14863:153:0:30918 15177:152:0:30918 15495:151:0:30918 15853:150:1:30918 " +
            "16216:149:0:30918 16510:148:1:30918 16911:147:0:30918 17231:146:1:30918 17606:145:0:30918 17957:144:0:30913:1 " +
            "18310:143:0:30918 18631:142:0:30913:1 18934:141:1:30918 19289:140:0:30918 19695:139:0:30918 19955:138:1:30913:1 " +
            "20365:137:0:30913:1 20671:136:0:30918 21026:135:0:30913:1 21329:134:0:30913:1",
    };

    private readonly Appraisals appraisals = new();
    private readonly List<Observation> records = [];
    private uint territory = ForayZones.BozjanSouthernFront;

    private Observation Basis() => new() { ObservedAtMs = 5000, VisitId = Visit, TerritoryId = territory, MapId = 606 };

    private void Used(uint item, uint left, long at) =>
        appraisals.Slot(Basis, item, left + 1, left == 0 ? 0 : item, left, _ => (int)left, at);

    private void Shown(uint result, long at, bool read = true) => appraisals.Shown(Basis, result, 1, read, at);

    private bool Packet(uint fragment, uint result, long at) => appraisals.Discarded(Basis, fragment, result, true, at);

    private bool Line(uint fragment, uint result, long at) => appraisals.Discarded(Basis, fragment, result, false, at);

    private void Settle(long at) => records.AddRange(appraisals.Due(Visit, at));

    [Fact]
    public void AChangedTickForgetsWhatIsOpenButTheNumbersGoOn()
    {
        Used(33776, 5, 0);
        Shown(33791, 1);
        Settle(5_000);
        Used(33776, 4, 6_000);
        appraisals.DropOpen();
        Used(33776, 3, 9_000);
        Shown(33791, 9_001);
        Settle(20_000);
        Assert.Equal([1, 2], records.Select(r => r.AppraisalNumber));
    }

    private Observation One()
    {
        Settle(10_000);
        return Assert.Single(records);
    }

    private void Play(uint fragment, long start, bool packet = true, int? line = 5)
    {
        foreach (var step in Rounds[fragment].Split(' '))
        {
            var n = step.Split(':').Select(uint.Parse).ToArray();
            var at = start + n[0];
            Settle(at);
            if (n.Length == 5 && packet) Assert.True(Packet(fragment, n[3], at));
            if (n.Length == 5 && line == 0) Assert.True(Line(fragment, n[3], at));
            Used(fragment, n[1], at);
            Shown(n[3], at + n[2]);
            if (n.Length == 5 && line > 0) Assert.True(Line(fragment, n[3], at + line.Value));
        }
        Settle(start + 60_000);
    }

    [Theory]
    [InlineData(true, 5)]
    [InlineData(true, 0)]
    [InlineData(true, null)]
    [InlineData(false, 5)]
    [InlineData(false, 0)]
    public void TheRoundOfSixtyThreeIsSixtyThreeRecords(bool packet, int? line)
    {
        Play(Violence, 1000, packet, line);
        Assert.Equal(63, records.Count);
        Assert.All(records, r => Assert.Equal((Violence, 1u), (r.FragmentId, r.Quantity)));
        Assert.Equal((41, 18, 4), (Count(Death, false), Count(Focus, true), Count(Slash, false)));
        Assert.Equal(Enumerable.Range(134, 63).Reverse(), records.Select(r => r.FragmentsLeft!.Value));
        Assert.Equal(Enumerable.Range(1, 63), records.Select(r => r.AppraisalNumber!.Value));
        Assert.Equal([0, 63, 0, 0], appraisals.Counts(Visit));
    }

    private int Count(uint result, bool discarded) => records.Count(r => r.AppraisalResultId == result && r.AppraisalDiscarded == discarded);

    [Fact]
    public void TheOtherRoundsOfThatNightAreCompleteToTheLastFragment()
    {
        var start = 1000L;
        foreach (var (fragment, count) in new[] { (33776u, 20), (33768u, 63), (Rage, 14), (Ferocity, 10) })
        {
            records.Clear();
            Play(fragment, start += 100_000);
            Assert.Equal(count, records.Count);
            Assert.All(records, r => Assert.Equal((fragment, false), (r.FragmentId!.Value, r.AppraisalDiscarded!.Value)));
            if (fragment != 33768) Assert.Equal(0, records[^1].FragmentsLeft);
        }
        Assert.Equal(107, records[^1].AppraisalNumber);
    }

    [Fact]
    public void SeveralInOneFrameKeepTheirOwnFragments()
    {
        Used(Rage, 5, 1000);
        Shown(StoneskinTwo, 1000);
        Used(Violence, 9, 1000); // kept
        Shown(Focus, 1000);
        Packet(Violence, Focus, 1000);
        Used(Violence, 8, 1000);
        Shown(Focus, 1000);
        Used(Ferocity, 7, 1000);
        Shown(StoneskinTwo, 1000);
        Line(Violence, Focus, 1016);
        Settle(5000);
        Assert.Equal([(Rage, false, 5), (Violence, false, 9), (Violence, true, 8), (Ferocity, false, 7)],
            records.Select(r => (r.FragmentId!.Value, r.AppraisalDiscarded!.Value, r.FragmentsLeft!.Value)));
    }

    [Fact]
    public void ADiscardSaidAfterTheResultIsNotASecondAppraisal()
    {
        Used(Violence, 9, 1000);
        Shown(Focus, 1001);
        Packet(Violence, Focus, 1005);
        Line(Violence, Focus, 1010);
        Assert.Equal((true, 9), (One().AppraisalDiscarded, records[0].FragmentsLeft));
    }

    [Fact]
    public void ADiscardAloneIsStillAnAppraisal()
    {
        Packet(Violence, Focus, 1000);
        Line(Violence, Focus, 1005);
        var record = One();
        Assert.Equal((Violence, Focus, true, null), (record.FragmentId, record.AppraisalResultId, record.AppraisalDiscarded, record.FragmentsLeft));
    }

    [Fact]
    public void NobodyListeningMeansNotSureInsteadOfKept()
    {
        Used(Violence, 3, 1000);
        Shown(Focus, 1001, read: false);
        Assert.Null(One().AppraisalDiscarded);
    }

    /// <summary>It counts what was read when the result came, not what is on when the record leaves. The line alone still says it.</summary>
    [Fact]
    public void EachResultHasItsOwnAnswerToWhetherADiscardWouldHaveBeenSeen()
    {
        Used(Violence, 3, 1000);
        Shown(Focus, 1001, read: false);
        Used(Violence, 2, 1300);
        Shown(Focus, 1301);
        Used(Violence, 1, 1600);
        Shown(Focus, 1601, read: false);
        Line(Violence, Focus, 1605);
        Settle(5000);
        Assert.Equal([null, false, true], records.Select(r => r.AppraisalDiscarded));
    }

    [Fact]
    public void AMissedResultLeavesARecordWithoutOne()
    {
        Used(Violence, 3, 1000);
        var record = One();
        Assert.Equal((Violence, null, null, 3), (record.FragmentId, record.AppraisalResultId, record.AppraisalDiscarded, record.FragmentsLeft));
        Assert.True(AppraisalRecords.IsAllowed(record));
    }

    [Fact]
    public void AMissedFragmentIsNamedOnlyByTheDiscard()
    {
        Shown(Focus, 1001);
        Line(Violence, Focus, 1005);
        Shown(Death, 1300);
        Settle(5000);
        Assert.Equal([Violence, null], records.Select(r => r.FragmentId));
    }

    [Fact]
    public void RewardsMovesAndOtherItemsAreNoAppraisals()
    {
        appraisals.Slot(Basis, Violence, 3, Violence, 4, _ => 4, 1000); // a reward
        appraisals.Slot(Basis, 0, 0, Violence, 1, _ => 1, 1000);
        appraisals.Slot(Basis, Violence, 9, Violence, 4, _ => 4, 1000); // a split stack
        appraisals.Slot(Basis, Violence, 4, Violence, 4, _ => 4, 1000);
        Used(Violence, 3, 2000); // moved to another slot
        appraisals.Slot(Basis, 0, 0, Violence, 1, _ => 4, 2001);
        Used(31357, 2, 3000); // a lockbox, whatever comes out of it
        Shown(30939, 3001);
        Shown(Violence, 3001);
        Assert.False(Line(31357, Violence, 3002));
        Assert.False(Line(Violence, Violence, 3002));
        Settle(9000);
        Assert.Empty(records);
        Assert.Null(appraisals.Counts(Visit));
    }

    [Fact]
    public void ARewardDuringAnAppraisalTakesNothingFromIt()
    {
        Used(Violence, 3, 1000);
        Shown(Death, 1001);
        appraisals.Slot(Basis, Violence, 3, Violence, 4, _ => 4, 1010);
        Assert.Equal(Death, One().AppraisalResultId);
    }

    [Fact]
    public void OnlyTheResultSceneOfAnAppraiserIsRead()
    {
        Assert.True(Appraisals.IsResultScene(0x340006, 2000, 11));
        Assert.False(Appraisals.IsResultScene(0x340006, 1000, 2));
        Assert.False(Appraisals.IsResultScene(0x0B0006, 2000, 11));
    }

    [Fact]
    public void TheBagsAreCountedApartFromTheMessages()
    {
        appraisals.Gone(Visit, [new(Violence, 5, Violence, 4), new(Rage, 1, 0, 0), new(0, 0, Ferocity, 2)]);
        appraisals.Gone(Visit, [new(Violence, 4, 0, 0), new(0, 0, Violence, 4)]); // moved
        Used(Violence, 4, 1000);
        Shown(Death, 1001);
        appraisals.Sent(One().VisitId, true);
        Assert.Equal([2, 1, 1, 0], appraisals.Counts(Visit)); // one was missed
        appraisals.Gone(Guid.NewGuid(), [new(Violence, 4, Violence, 3)]);
        Assert.Equal([2, 1, 1, 0], appraisals.Counts(Visit)); // still there for the last heartbeat
    }

    [Fact]
    public void AVisitThatIsOverDoesNotWait()
    {
        Used(Violence, 3, 1000);
        Shown(Death, 1001);
        Assert.Empty(appraisals.Due(Visit, 1200));
        Assert.Single(appraisals.Due(Guid.NewGuid(), 1200));
    }

    [Fact]
    public void GangosTakesOnlyThis()
    {
        territory = ForayZones.Gangos;
        Used(Violence, 3, 1000);
        Shown(Death, 1001);
        var record = One();
        Assert.True(AppraisalRecords.IsAllowed(record));
        Assert.Equal(["appraisalDiscarded", "appraisalNumber", "appraisalResultId", "fragmentId", "fragmentsLeft", "kind", "mapId",
                "observedAtMs", "quantity", "territoryId", "visitId"],
            JsonDocument.Parse(JsonSerializer.Serialize(record, ObservationJson.Options)).RootElement.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        Assert.False(AppraisalRecords.IsAllowed(record with { X = 1 }));
        Assert.False(AppraisalRecords.IsAllowed(record with { FragmentId = 31357 }));
        Assert.False(AppraisalRecords.IsAllowed(record with { Kind = ObservationKind.RecordingActive }));

        var bozja = new UploadScope(true, false, true, false, false, false);
        Assert.True(bozja.Allows(CaptureKey.Stamp(record)));
        Assert.False((bozja with { Bozja = false }).Allows(record));
        Assert.False((bozja with { Sharing = false }).Allows(record));
        Assert.False(bozja.Allows(record with { Kind = ObservationKind.Loot }));
        Assert.False(ForayZones.IsForayTerritory(ForayZones.Gangos));
    }

    [Fact]
    public void EveryFragmentHasItsResults()
    {
        Assert.Equal(36, Fragments.All.Count());
        Assert.All(Fragments.All, f => Assert.False(Fragments.IsResult(f)));
        Assert.True(Fragments.Gives(30888, 30936) && Fragments.Gives(33779, 33795));
    }
}
