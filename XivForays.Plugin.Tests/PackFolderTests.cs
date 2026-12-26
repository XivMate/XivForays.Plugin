#if XIVFORAYS_ROUTE
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Services;
using Xunit;

namespace XivForays.Plugin.Tests;

public sealed class PackFolderTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("xivforays-pack");
    private DateTime stamp = new(2026, 12, 26, 5, 0, 0, DateTimeKind.Utc);
    private long tick;

    public void Dispose() => root.Delete(true);

    private void Put(string name, string text)
    {
        var path = Path.Combine(root.FullName, name);
        File.WriteAllText(path, text);
        File.SetLastWriteTimeUtc(path, stamp = stamp.AddMinutes(3));
    }

    private static string Pack(int respawn, uint zone = ForayZones.Zadnor) =>
        HudPackTests.Json("{\"id\":1,\"known\":{\"respawn\":" + respawn + "}}", zone);

    // Asks, waits for the worker, asks again without another look.
    private int? Respawn(PackFolder folder, uint zone = ForayZones.Zadnor, bool test = false)
    {
        tick += PackFolder.LookMs;
        folder.Newest(zone, test, tick);
        SpinWait.SpinUntil(() => !folder.Looking, 5000);
        return folder.Newest(zone, test, tick + 1)?.Enemies[1].Respawn;
    }

    [Fact]
    public void ABrokenOrMissingFileKeepsTheLastGoodListAndSaysSo()
    {
        var folder = new PackFolder(root.FullName);
        Assert.Null(Respawn(folder));
        Assert.Equal("", folder.Error);
        Put("pack-zadnor.json", Pack(10));
        Assert.Equal(10, Respawn(folder));
        Put("pack-zadnor.json", "{\"format\":1");
        Assert.Equal(10, Respawn(folder));
        Assert.Equal("broken", folder.Error);
        Put("pack-zadnor.json", new string(' ', HudPack.MaxBytes + 1));
        Assert.Equal(10, Respawn(folder));
        Assert.Equal("too large", folder.Error);
        File.Delete(Path.Combine(root.FullName, "pack-zadnor.json"));
        Assert.Equal(10, Respawn(folder));
        Put("pack-zadnor.json", Pack(12));
        Assert.Equal(12, Respawn(folder));
        Assert.Equal("", folder.Error);
        Assert.Null(Respawn(folder, ForayZones.BozjanSouthernFront)); // Never another zone's.
    }

    [Fact]
    public void ItLooksAtMostEveryTwentySeconds()
    {
        var folder = new PackFolder(root.FullName);
        Put("pack-zadnor.json", Pack(10));
        Assert.Equal(10, Respawn(folder));
        Put("pack-zadnor.json", Pack(11));
        folder.Newest(ForayZones.Zadnor, false, tick + PackFolder.LookMs - 1);
        Assert.False(folder.Looking);
        Assert.Equal(10, folder.Newest(ForayZones.Zadnor, false, tick + 2)!.Enemies[1].Respawn);
        Assert.Equal(11, Respawn(folder));
    }

    [Fact]
    public void TheTestListIsOnlyForWhoeverAsksForIt()
    {
        var folder = new PackFolder(root.FullName);
        Put("pack-zadnor.json", Pack(10));
        Put("pack-test-zadnor.json", Pack(20));
        Assert.Equal(10, Respawn(folder));
        Assert.Equal(20, Respawn(folder, test: true));
        Assert.Equal(10, Respawn(folder));
        File.Delete(Path.Combine(root.FullName, "pack-test-zadnor.json"));
        Assert.Equal(10, Respawn(folder, test: true));
    }
}
#endif
