#if XIVFORAYS_ROUTE
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Services;
using Xunit;

namespace XivForays.Plugin.Tests;

public sealed class DropRollsFolderTests : IDisposable
{
    private const uint Wivre = 12913;
    private static readonly DateTime Written = new(2026, 12, 24, 22, 0, 0, DateTimeKind.Utc);
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("drop-rolls-");

    public void Dispose() => root.Delete(true);

    private string Write(string zone, uint territory, int rolls, DateTime written)
    {
        var path = Path.Combine(root.FullName, $"drops-{zone}.json");
        File.WriteAllText(path, $$"""
            {"schema":1,"territoryId":{{territory}},"through":1,"enemies":[{"bnpcId":{{Wivre}},"rolls":{{rolls}},"target":300}],"settled":[]}
            """);
        File.SetLastWriteTimeUtc(path, written);
        return path;
    }

    /// <summary>One tick, then what the next tick at the same time sees.</summary>
    private static int? Rolls(DropRollsFolder folder, long tickMs, uint territory)
    {
        folder.Newest(territory, tickMs);
        Assert.True(SpinWait.SpinUntil(() => !folder.Looking, 5000));
        return folder.Newest(territory, tickMs)?.Enemies[Wivre].Rolls;
    }

    [Fact]
    public void ANewZoneIsReadAtOnceAndANewFileWithin20Seconds()
    {
        Write("zadnor", ForayZones.Zadnor, 10, Written);
        Write("bozja", ForayZones.BozjanSouthernFront, 50, Written);
        var folder = new DropRollsFolder(root.FullName);
        Assert.Equal(10, Rolls(folder, 0, ForayZones.Zadnor));
        Assert.Equal(50, Rolls(folder, 500, ForayZones.BozjanSouthernFront)); // Doesn't wait for the 20 seconds.
        Assert.Equal(10, Rolls(folder, 1000, ForayZones.Zadnor));

        Write("zadnor", ForayZones.Zadnor, 11, Written.AddMinutes(3));
        Assert.Equal(10, Rolls(folder, 1000 + DropRollsFolder.LookMs - 1, ForayZones.Zadnor));
        Assert.Equal(11, Rolls(folder, 1000 + DropRollsFolder.LookMs, ForayZones.Zadnor));
    }

    [Fact]
    public void AnUnchangedFileIsNotReadAgain()
    {
        Write("zadnor", ForayZones.Zadnor, 10, Written);
        var folder = new DropRollsFolder(root.FullName);
        Assert.Equal(10, Rolls(folder, 0, ForayZones.Zadnor));
        Write("zadnor", ForayZones.Zadnor, 99, Written); // Other content under the same time: only a read would show it.
        Assert.Equal(10, Rolls(folder, DropRollsFolder.LookMs, ForayZones.Zadnor));
    }

    [Fact]
    public void AMissingOrBrokenFileKeepsTheLastGoodCount()
    {
        var path = Write("zadnor", ForayZones.Zadnor, 10, Written);
        var folder = new DropRollsFolder(root.FullName);
        Assert.Equal(10, Rolls(folder, 0, ForayZones.Zadnor));
        File.Delete(path);
        Assert.Equal(10, Rolls(folder, DropRollsFolder.LookMs, ForayZones.Zadnor));
        File.WriteAllText(path, "{broken");
        Assert.Equal(10, Rolls(folder, 2 * DropRollsFolder.LookMs, ForayZones.Zadnor));
        Write("zadnor", ForayZones.Zadnor, 12, Written.AddMinutes(6));
        Assert.Equal(12, Rolls(folder, 3 * DropRollsFolder.LookMs, ForayZones.Zadnor));
        Assert.Null(Rolls(folder, 4 * DropRollsFolder.LookMs, ForayZones.BozjanSouthernFront)); // Never another zone's.
    }
}
#endif
