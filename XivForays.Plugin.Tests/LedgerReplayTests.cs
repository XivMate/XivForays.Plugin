using System.Text.RegularExpressions;
using Xunit;

namespace XivForays.Plugin.Tests;

public class LedgerReplayTests
{
    [Fact]
    public void ObserverSessions()
    {
        var directory = Environment.GetEnvironmentVariable("XIVFORAYS_REPLAY_DIR");
        if (string.IsNullOrEmpty(directory)) return;
        var rows = Directory.EnumerateFiles(directory, "session-*.log").OrderBy(p => p)
            .Where(p => Regex.IsMatch(Path.GetFileName(p), @"^session-\d+\.log$"))
            .SelectMany(p => LedgerReplay.Replay(Path.GetFileNameWithoutExtension(p), File.ReadLines(p))).ToList();
        Assert.NotEmpty(rows);
        var output = Environment.GetEnvironmentVariable("XIVFORAYS_REPLAY_OUT");
        if (!string.IsNullOrEmpty(output)) File.WriteAllLines(output, new[] { LedgerReplay.Header }.Concat(rows.Select(r => r.Tsv())));
    }

    [Fact]
    public void SortsByOriginalSequenceAndKeepsPacketAndNoticeRows()
    {
        var rows = LedgerReplay.Replay("session-01", new[]
        {
            "seq=8 tick=400 hook=lm row=9020 p=0,3,-",
            "seq=3 tick=100 hook=rec kind=20 src=memory yield=0 bar=31",
            "seq=5 tick=200 hook=ac ent=0 cat=109 a1=0x80040001 a2=6 a3=0 a4=41 a5=7 a6=0"
        });
        Assert.Equal(2, rows.Count);
        Assert.Equal("pkt_kettle", rows[0].Kind);
        Assert.Equal(5, rows[1].PacketSeq);
        Assert.Equal(8, rows[1].Seq);
        Assert.Equal(400, rows[1].TickUs);
        Assert.Equal(10, rows[1].Amount!.Amount);
        Assert.Equal(7u, rows[1].Amount!.A5);
        Assert.Equal(13, rows[1].Tsv().Split('\t').Length);
    }
}
