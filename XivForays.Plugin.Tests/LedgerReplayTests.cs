using System.Text.RegularExpressions;
using XivMate.DataGathering.Forays.Dalamud.Core;
using Xunit;

namespace XivForays.Plugin.Tests;

public class LedgerReplayTests
{
    [Fact]
    public void ObserverSessions()
    {
        var directory = Environment.GetEnvironmentVariable("XIVFORAYS_REPLAY_DIR");
        if (string.IsNullOrEmpty(directory)) return;
        var sessions = Directory.EnumerateFiles(directory, "session-*.log").OrderBy(p => p)
            .Where(p => Regex.IsMatch(Path.GetFileName(p), @"^session-\d+\.log$"))
            .Select(p => (Session: Path.GetFileNameWithoutExtension(p), Result: LedgerReplay.ReplaySession(Path.GetFileNameWithoutExtension(p), File.ReadLines(p)))).ToList();
        var rows = sessions.SelectMany(s => s.Result.Light).ToList();
        Assert.NotEmpty(sessions);
        var output = Environment.GetEnvironmentVariable("XIVFORAYS_REPLAY_OUT");
        if (!string.IsNullOrEmpty(output)) File.WriteAllLines(output, new[] { LedgerReplay.Header }.Concat(rows.Select(r => r.Tsv())));
        var outputDirectory = Environment.GetEnvironmentVariable("XIVFORAYS_REPLAY_OUTDIR");
        if (!string.IsNullOrEmpty(outputDirectory))
        {
            Directory.CreateDirectory(outputDirectory);
            File.WriteAllLines(Path.Combine(outputDirectory, "damage.tsv"), new[] { LedgerReplay.DamageHeader }
                .Concat(sessions.SelectMany(s => s.Result.Damage).Select(r => r.Tsv())));
            File.WriteAllLines(Path.Combine(outputDirectory, "links.tsv"), new[] { LedgerReplay.LinksHeader }
                .Concat(sessions.SelectMany(s => s.Result.Links).Select(r => r.Tsv())));
            File.WriteAllLines(Path.Combine(outputDirectory, "stats.tsv"), new[] { LedgerReplay.StatsHeader }
                .Concat(sessions.Select(s => s.Result.StatsTsv(s.Session))));
        }
    }

    [Fact]
    public void SortsByOriginalSequenceAndKeepsPacketAndNoticeRows()
    {
        var rows = LedgerReplay.Replay("session-01", new[]
        {
            "seq=8 tick=400 hook=lm row=9020 p=0,3,-",
            "seq=3 tick=100 hook=rec kind=20 src=memory yield=0 bar=31",
            "seq=5 tick=200 hook=ac ent=0 cat=109 a1=0x80040001 a2=6 a3=0 a4=41 a5=3 a6=0"
        });
        Assert.Equal(2, rows.Count);
        Assert.Equal("pkt_kettle", rows[0].Kind);
        Assert.Equal(5, rows[1].PacketSeq);
        Assert.Equal(8, rows[1].Seq);
        Assert.Equal(400, rows[1].TickUs);
        Assert.Equal(10, rows[1].Amount!.Amount);
        Assert.Equal(3u, rows[1].Amount!.A5);
        Assert.Equal(13, rows[1].Tsv().Split('\t').Length);
    }

    [Fact]
    public void LinksNoticesUseValueParametersAndSettledBalances()
    {
        var result = LedgerReplay.ReplaySession("session-02", new[]
        {
            "seq=1 tick=100 hook=ac ent=1 cat=6 a1=2",
            "seq=2 tick=101 hook=ac cat=12 a1=9 a2=3000",
            "seq=3 tick=102 hook=ac cat=109 a1=0x80040001 a2=0x80000010 a3=50 a4=100 a5=17 a6=20",
            "seq=4 tick=110 hook=lm row=557 p=0",
            "seq=5 tick=111 hook=lm row=549 p=9",
            "seq=6 tick=112 hook=lm row=9051 p=99,17",
            "seq=7 tick=1000100 hook=lm row=9053 p=2"
        });
        var exp = Assert.Single(result.Links, r => r.Kind == "n_exp");
        Assert.Equal(3, exp.PacketSeq);
        Assert.Equal(1, exp.Link!.OwnerDeathSeq);
        Assert.Equal(Balance.Balanced, exp.Balance);
        Assert.Equal(1, result.Stats.ForcedSettles);
        Assert.Equal(0, result.Stats.UnmatchedPackets);
        Assert.Equal(0, result.Stats.UnmatchedNotices);
        Assert.Equal(11, exp.Tsv().Split('\t').Length);
        Assert.Equal(LedgerReplay.StatsHeader.Split('\t').Length, result.StatsTsv("session-02").Split('\t').Length);
        Assert.Equal(0, result.Stats.DeathsWithoutNotice);
    }
}
