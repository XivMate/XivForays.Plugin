using System.Diagnostics;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Services;
using Xunit;
using Xunit.Abstractions;

namespace XivForays.Plugin.Tests;

/// <summary>
/// Several made-up plugins at once, with the plugin's own tracker code, against the real service on this PC, in real time.
/// Runs only with XIVFORAYS_LIVE_DLL set to a built service; the test starts it on localhost:5188 with made-up public trackers,
/// stops it and starts it again. XIVFORAYS_LIVE_WORK is the folder for its files.
/// </summary>
public class LiveTrackerPairTests(ITestOutputHelper output)
{
    private const string Address = "http://localhost:5188";

    private static long Unix => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    /// <summary>One game instance: its FATEs, in the game server's seconds.</summary>
    private sealed record Instance(uint Zone, params (uint Id, long Start, int Lasts)[] Fates);

    private sealed class Player(string name, Instance instance, int skew = 0) : IDisposable
    {
        private readonly LiveTrackerHttp http = new(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false }, TimeSpan.FromSeconds(10));
        private LiveTracker? tracker;
        public readonly string Name = name;
        public Instance Instance = instance;
        public readonly List<string> Log = [];
        /// <summary>Every code this plugin ever wrote to, and every one it showed as "may be yours".</summary>
        public readonly HashSet<string> Wrote = [], Looked = [];
        public readonly List<string> Story = [];
        public LiveView View => tracker?.View ?? new(LiveState.Off, "", "", 0, false, false, []);
        public bool On;

        public void Press()
        {
            tracker ??= new LiveTracker(http, Log.Add);
            Assert.True(tracker.Press(Instance.Zone, Address, Environment.TickCount64, "Light"));
            On = true;
        }

        public void Leave() { tracker!.Leave(); On = false; }

        public async Task Tick(long t0)
        {
            if (!On) return;
            var now = Unix;
            List<FateSnapshot> table = [.. Instance.Fates.Where(f => f.Start <= now && now < f.Start + f.Lasts)
                .Select(f => new FateSnapshot(f.Id, FateLifecycle.Running, 40, (int)f.Start, 123.5f, 4, -678.25f, 30))];
            var ms = Environment.TickCount64;
            tracker!.Look(Instance.Zone, table, [], DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + skew * 1000L, ms);
            await tracker.Send(ms, () => Environment.TickCount64).WaitAsync(TimeSpan.FromSeconds(15));
            var v = View;
            if (v.Code.Length > 0) Wrote.Add(v.Code);
            if (v.MaybeCode.Length > 0) Looked.Add(v.MaybeCode);
            var line = $"{v.State} {v.Code}{(v.MaybeCode.Length > 0 ? "?" + v.MaybeCode : "")}{(v.Trouble ? " trouble" : "")}";
            if (Story.Count == 0 || !Story[^1].EndsWith(" " + line)) Story.Add($"+{now - t0}s {line}");
        }

        public void Dispose() { tracker?.Dispose(); http.Dispose(); }
    }

    private static Process StartService(string dll, string work)
    {
        var start = new ProcessStartInfo("dotnet") { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(dll)! };
        foreach (var arg in new[] { dll, "--Relay:Local=true", "--Relay:Fake=true", "--Relay:Listen=" + Address,
            "--Relay:RoomsFolder=" + work + "/rooms", "--Relay:DiagnosticsFolder=" + work + "/diagnostics",
            // All the made-up players share this PC's one address; friends each have their own.
            "--Relay:MaxLiveWritesPerMinute=2000", "--Relay:MaxLiveOpensPerTenMinutes=200" }) start.ArgumentList.Add(arg);
        var process = Process.Start(start)!;
        process.PriorityClass = ProcessPriorityClass.Idle;
        return process;
    }

    private static void StopService(Process process) { process.Kill(); process.WaitForExit(10_000); }

    [SkippableFact]
    public async Task SameInstanceMeetsAndDifferentInstancesNeverDo()
    {
        var dll = Environment.GetEnvironmentVariable("XIVFORAYS_LIVE_DLL");
        Skip.If(string.IsNullOrEmpty(dll));
        var work = Environment.GetEnvironmentVariable("XIVFORAYS_LIVE_WORK")!;
        // A port that answers already would be another program's service.
        using (var probe = new System.Net.Sockets.TcpClient())
            Assert.ThrowsAny<Exception>(() => probe.Connect("localhost", 5188));
        var service = StartService(dll!, work);
        var all = new List<Player>();
        try
        {
            await Task.Delay(2500);
            var t0 = Unix;
            // North Horn playback of 25 Dec (offsets 87, 241, 390, 484, 608, 728, 881 s), five times as fast.
            int[] offsets = [87, 241, 390, 484, 608, 728, 881];
            uint[] ids = [2074, 2083, 2080, 2075, 2082, 2076, 2084];
            (uint, long, int)[] Evening(long from, uint firstId = 0) =>
                [.. offsets.Select((o, i) => (ids[i] + firstId, from + (o - 87) / 5, 25))];
            var first = t0 + 3;

            Instance horn = new(ForayZones.NorthHorn, Evening(first));
            // Another instance, same zone and data centre. Its first FATE is the same one in the same second (the worst case).
            var otherFates = Evening(first + 11);
            otherFates[0] = horn.Fates[0];
            Instance hornOther = new(ForayZones.NorthHorn, otherFates);
            // A third: the same FATEs, each three seconds later.
            Instance hornNear = new(ForayZones.NorthHorn, [.. horn.Fates.Select(f => (f.Id, f.Start + 3, f.Lasts))]);
            Instance pagos = new(ForayZones.EurekaPagos, Evening(first, 700));
            var pagosOtherFates = Evening(first + 9, 700);
            pagosOtherFates[1] = pagos.Fates[1];
            Instance pagosOther = new(ForayZones.EurekaPagos, pagosOtherFates);
            Instance south = new(ForayZones.SouthHorn, Evening(first));
            Instance pyros = new(ForayZones.EurekaPyros, Evening(first));
            Instance anemos = new(ForayZones.EurekaAnemos, Evening(first));
            Instance hydatos = new(ForayZones.EurekaHydatos, Evening(first));

            Player Add(string name, Instance at, int skew = 0) { var p = new Player(name, at, skew); all.Add(p); return p; }
            var a = Add("horn A", horn);
            var b = Add("horn B (joins after the first FATE began)", horn);
            var c = Add("horn C (other instance, one FATE identical)", hornOther);
            var d = Add("horn D (other instance, all FATEs +3 s)", hornNear);
            var late = Add("horn L (joins late)", horn);
            var p1 = Add("pagos A", pagos);
            var p2 = Add("pagos B", pagos);
            var p3 = Add("pagos C (other instance, one NM identical)", pagosOther);
            var s1 = Add("south A (both press in the same second)", south);
            var s2 = Add("south B (both press in the same second)", south);
            var y1 = Add("pyros A (both press in the same second)", pyros);
            var y2 = Add("pyros B (both press in the same second)", pyros);
            var k1 = Add("anemos A (clock 3 s behind)", anemos, -3);
            var k2 = Add("anemos B (clock 3 s ahead)", anemos, 3);
            var h1 = Add("hydatos A (clock 30 s behind)", hydatos, -30);
            var h2 = Add("hydatos B (clock 30 s ahead)", hydatos, 30);
            // Horn with far apart clocks, both pressing as the first FATE starts.
            Instance horn30 = new(ForayZones.NorthHorn, Evening(first + 1, 100));
            var w1 = Add("horn30 A (clock 30 s behind)", horn30, -30);
            var w2 = Add("horn30 B (clock 30 s ahead)", horn30, 30);

            Player[] atStart = [a, c, d, p1, p3, s1, s2, y1, y2, k1, k2, h1, h2, w1, w2];
            foreach (var p in atStart) p.Press();

            var restarted = false;
            string restartNote = "";
            for (var second = 0; second < 215; second++)
            {
                if (second == 8) { b.Press(); p2.Press(); }
                if (second == 65) late.Press();
                if (second == 80) { b.Leave(); }
                if (second == 100) { b.Press(); }
                if (second == 118)
                {
                    restartNote = $"service stopped at +{Unix - t0}s";
                    StopService(service);
                }
                if (second == 130 && !restarted)
                {
                    service = StartService(dll!, work);
                    restarted = true;
                    restartNote += $", started at +{Unix - t0}s";
                }
                var tick = Task.Delay(1000);
                await Task.WhenAll(all.Select(p => p.Tick(t0)));
                await tick;
            }

            output.WriteLine(restartNote);
            foreach (var p in all)
            {
                output.WriteLine($"{p.Name}: {string.Join(" | ", p.Story)}");
                if (p.Log.Count > 0) output.WriteLine("    log: " + string.Join(" / ", p.Log));
            }

            var wrong = new List<string>();
            void Same(Player one, Player two)
            {
                if (one.View.Code.Length == 0 || one.View.Code != two.View.Code)
                    wrong.Add($"not together: {one.Name} '{one.View.Code}' / {two.Name} '{two.View.Code}'");
            }
            Same(a, b); Same(a, late); Same(p1, p2); Same(s1, s2); Same(y1, y2); Same(k1, k2); Same(h1, h2); Same(w1, w2);
            // Different instances never write to one tracker.
            foreach (var one in all)
                foreach (var two in all)
                    if (string.CompareOrdinal(one.Name, two.Name) < 0 && one.Instance != two.Instance && one.Wrote.Overlaps(two.Wrote))
                        wrong.Add($"mixed: {one.Name} and {two.Name}");
            foreach (var p in new[] { c, d, p3 })
                if (p.View.Code.Length == 0) wrong.Add($"no tracker of its own: {p.Name}");
            foreach (var p in all.Where(p => p.Wrote.Count > 1 && p != b))
                output.WriteLine($"note: {p.Name} wrote to more than one code: {string.Join(",", p.Wrote)}");
            Assert.True(wrong.Count == 0, string.Join("\n", wrong));
        }
        finally
        {
            foreach (var p in all) p.Dispose();
            if (!service.HasExited) StopService(service);
        }
    }
}
