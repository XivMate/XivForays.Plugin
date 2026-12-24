using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text.Json;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

/// <summary>Revision 77: the numbers, kinds and arrival of the messages of a payout run and of the two around it.</summary>
public class PayoutOrderTests
{
    private const long T = 50_000_000;
    private readonly PayoutOrder order = new();
    private readonly RewardBundles bundles = new();
    private Guid visit = Guid.NewGuid();
    private int asked;

    private Observation Basis()
    {
        asked++;
        return new() { VisitId = visit, TerritoryId = 827, ObservedAtMs = 5000, CaptureSession = 1, CaptureSeq = 900 + asked, CaptureTickUs = 3 };
    }

    // As the hook does it: every message goes to both.
    private void Message(long seq, long us, uint category, bool own, uint a2 = 0, uint a5 = 0)
    {
        bundles.Note(seq, us, category, own, 1, a2, 0, 0);
        order.Note(visit, seq, us, category, a2, a5, own ? Basis : null);
    }

    private void Death(long seq, long us) => Message(seq, us, 6, false);
    private void Pay(long seq, long us, uint category = 517, uint a2 = 0, uint a5 = 0) => Message(seq, us, category, true, a2, a5);
    private List<Observation> Due(long us) => order.Due(visit, us);

    private static void Is(Observation record, long[]? front, long[][] paid, long[]? behind)
    {
        Assert.Equal((ObservationKind.GameFact, (byte)GameFact.PayoutRun), (record.Kind, record.Fact!.Value));
        Assert.Equal(front, record.PayFront);
        Assert.Equal(paid, record.Payouts!);
        Assert.Equal(behind, record.PayBehind);
        PayloadPrivacyTests.AssertReviewed(record);
    }

    [Fact]
    public void AFarKillRightBehindAnOwnOneShowsBothPayoutsAndThePauseBetweenThem()
    {
        Death(1, T);
        Pay(2, T + 10, 12);
        Pay(3, T + 20);
        Pay(4, T + 9_000, 12); // A second EXP message without a death in front.
        Pay(5, T + 9_010);
        Message(6, T + 9_500, 34, false);
        var record = Assert.Single(Due(T + 9_600));
        Is(record, [1, 6, T], [[2, 12, T + 10], [3, 517, T + 20], [4, 12, T + 9_000], [5, 517, T + 9_010]], [6, 34, T + 9_500]);
        // The pickup of the far kill points into the same run.
        var pickup = bundles.Stamp(new Observation { Kind = ObservationKind.Loot, PktSeq = 5, PktTickUs = T + 9_010 });
        Assert.Equal((record.Payouts![0][0], record.PayFront![0]), (pickup.BundleStartSeq, pickup.FrontSeq));
        Assert.Empty(Due(T + 9_700));
    }

    [Fact]
    public void AKillThatPaysOnlyExpHasItsNumbers()
    {
        Death(1, T);
        Pay(2, T + 10, 12);
        Pay(3, T + 20, 109, 1);
        Death(4, T + 700_000);
        Is(Assert.Single(Due(T + 700_001)), [1, 6, T], [[2, 12, T + 10], [3, 109, T + 20]], [4, 6, T + 700_000]);
    }

    [Fact]
    public void AKillAtTheCapThatPaysNothingMakesNoRunAndTakesNobodyElses()
    {
        Death(1, T);
        Message(2, T + 10, 34, false);
        Death(3, T + 500_000);
        Pay(4, T + 500_010);
        Is(Assert.Single(Due(T + 5_000_000)), [3, 6, T + 500_000], [[4, 517, T + 500_010]], null);
        Assert.Equal(1, asked);
    }

    [Fact]
    public void TwoDeathsInOneStepKeepTheirOrder()
    {
        Death(1, T);
        Pay(2, T + 5, 12);
        Death(3, T + 10);
        Pay(4, T + 15, 12);
        Pay(5, T + 20);
        Message(6, T + 25, 34, false);
        var due = Due(T + 30);
        Assert.Equal(2, due.Count);
        Is(due[0], [1, 6, T], [[2, 12, T + 5]], [3, 6, T + 10]);
        Is(due[1], [3, 6, T + 10], [[4, 12, T + 15], [5, 517, T + 20]], [6, 34, T + 25]);
        Death(7, T + 1_000_000);
        Death(8, T + 1_000_005);
        Pay(9, T + 1_000_010);
        Message(10, T + 1_000_015, 34, false);
        Is(Assert.Single(Due(T + 1_000_020)), [8, 6, T + 1_000_005], [[9, 517, T + 1_000_010]], [10, 34, T + 1_000_015]);
    }

    [Fact]
    public void WithoutAMessageBehindTheRecordGoesWhenTheWaitIsOver()
    {
        Pay(1, T);
        Pay(2, T + 50_000);
        Assert.Empty(Due(T + 50_000 + PayoutOrder.WaitUs - 1));
        Is(Assert.Single(Due(T + 50_000 + PayoutOrder.WaitUs)), null, [[1, 517, T], [2, 517, T + 50_000]], null);
        Message(3, T + 60_000 + PayoutOrder.WaitUs, 34, false);
        Assert.Empty(Due(T + 10_000_000));
    }

    [Fact]
    public void AMessageAfterTheWaitIsNotBehindAndNotInFront()
    {
        Death(1, T);
        Pay(2, T + PayoutOrder.WaitUs);
        Message(3, T + 2 * PayoutOrder.WaitUs, 34, false); // Before any tick could end the wait.
        Is(Assert.Single(Due(T + 2 * PayoutOrder.WaitUs)), null, [[2, 517, T + PayoutOrder.WaitUs]], null);
    }

    [Fact]
    public void LeavingTheZoneWithinTheWaitLosesNothingAndMixesNothing()
    {
        var left = visit;
        Death(1, T);
        Pay(2, T + 10);
        visit = Guid.NewGuid();
        var record = Assert.Single(Due(T + 1_000));
        Is(record, [1, 6, T], [[2, 517, T + 10]], null);
        Assert.Equal((left, 827u), (record.VisitId, record.TerritoryId));

        Pay(3, T + 2_000);
        var second = visit;
        visit = Guid.NewGuid();
        Pay(4, T + 3_000); // The next visit's first message comes before a tick.
        Message(5, T + 3_010, 34, false);
        var due = Due(T + 4_000);
        Assert.Equal([second, visit], due.Select(r => r.VisitId));
        Is(due[0], null, [[3, 517, T + 2_000]], null);
        Is(due[1], null, [[4, 517, T + 3_000]], [5, 34, T + 3_010]);
    }

    [Fact]
    public void ClosingSendsWhatWaitsAndOptingOutDropsIt()
    {
        Pay(1, T);
        Is(Assert.Single(order.Flush()), null, [[1, 517, T]], null);
        Assert.Empty(order.Flush());
        Pay(2, T + 5_000_000);
        var facts = new GameFacts(_ => true);
        facts.Payouts.Note(visit, 3, T, 517, 0, 0, Basis);
        facts.Clear();
        Assert.Empty(facts.Payouts.Flush());
    }

    [Fact]
    public void APauseEndsTheRunAsItDoesForAPickup()
    {
        Pay(1, T);
        Pay(2, T + RewardBundles.GapUs);
        Message(3, T + RewardBundles.GapUs + 5, 34, false);
        var due = Due(T + 200_000);
        Is(due[0], null, [[1, 517, T]], [2, 517, T + RewardBundles.GapUs]);
        Is(due[1], [1, 517, T], [[2, 517, T + RewardBundles.GapUs]], [3, 34, T + RewardBundles.GapUs + 5]);
        Assert.Equal(2, bundles.Stamp(new Observation { Kind = ObservationKind.Loot, PktSeq = 2, PktTickUs = 1 }).BundleStartSeq);
    }

    [Theory]
    [InlineData(4u, 0u, false)] // About seven a minute in Eureka.
    [InlineData(0x80000004u, 0u, false)]
    [InlineData(0x80000010u, 0u, false)]
    [InlineData(0x80000010u, 12u, true)] // Mettle.
    [InlineData(1u, 0u, true)]
    [InlineData(3u, 0u, true)]
    [InlineData(6u, 0u, true)]
    public void ADirectorStepMakesARunOnlyWhenItPays(uint step, uint amount, bool pays)
    {
        Pay(1, T, 109, step, amount);
        Assert.Equal(pays ? 1 : 0, Due(T + 9_000_000).Count);
        Pay(2, T + 20_000_000, 109, step, amount);
        Pay(3, T + 20_000_010);
        Assert.Equal(2, Assert.Single(Due(T + 29_000_000)).Payouts!.Length);
    }

    [Fact]
    public void AnEndlessRunIsCutAndNoPayoutIsMissing()
    {
        for (var i = 1; i <= PayoutOrder.MaxPaid + 1; i++) Pay(i, T + i);
        var due = Due(T + 9_000_000);
        Assert.Equal([PayoutOrder.MaxPaid, 1], due.Select(r => r.Payouts!.Length));
        Assert.Equal(PayoutOrder.MaxPaid + 1, due[0].PayBehind![0]);
    }

    [Fact]
    public void ARunIsSmallAndItsAbsentNumbersStayAbsent()
    {
        for (var i = 1; i <= 5; i++) Pay(1_000_000 + i, 9_000_000_000 + i);
        var json = JsonSerializer.Serialize(Assert.Single(order.Flush()), ObservationJson.Options);
        Assert.DoesNotContain("payFront", json);
        Assert.DoesNotContain("payBehind", json);
        Assert.Contains("\"payouts\":[[1000001,517,9000000001],", json);
        Assert.InRange(json.Length, 1, 600);
    }

    /// <summary>The hook feeds it, the timer sends it, and closing sends what waits. Read from the built plugin.</summary>
    [Fact]
    public void TheBuiltPluginUsesIt()
    {
        using var pe = new PEReader(File.OpenRead(PluginFile()));
        var md = pe.GetMetadataReader();
        var tokens = new Dictionary<string, byte[]>();
        var bodies = new List<(string Name, byte[] Code)>();
        foreach (var handle in md.MethodDefinitions)
        {
            var method = md.GetMethodDefinition(handle);
            var type = md.GetString(md.GetTypeDefinition(method.GetDeclaringType()).Name);
            var name = md.GetString(method.Name);
            if (type == nameof(PayoutOrder)) tokens[name] = BitConverter.GetBytes(MetadataTokens.GetToken(handle));
            else if (method.RelativeVirtualAddress != 0) bodies.Add((name, pe.GetMethodBody(method.RelativeVirtualAddress).GetILBytes()!));
        }
        bool Uses(string caller, string called) =>
            bodies.Any(b => b.Name.Contains(caller) && b.Code.AsSpan().IndexOf(tokens[called]) > 0);
        Assert.True(Uses("Detour", nameof(PayoutOrder.Note)));
        Assert.True(Uses("TickFacts", nameof(PayoutOrder.Due)));
        Assert.True(Uses("LoadConfig", nameof(PayoutOrder.Flush)));
    }

    private static string PluginFile([System.Runtime.CompilerServices.CallerFilePath] string here = "") =>
        Path.Combine(Path.GetDirectoryName(here)!, "..", "XivForays.Plugin", "bin", "x64", "Release", "XivForays.Plugin.dll");
}
