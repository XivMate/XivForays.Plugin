#if XIVFORAYS_DEV || XIVFORAYS_ROUTE
using System;
using System.IO;
using System.Linq;
using XivMate.DataGathering.Forays.Dalamud.Configuration;
using XivMate.DataGathering.Forays.Dalamud.Core;
using Xunit;

namespace XivForays.Plugin.Tests;

public class WeaknessSignTests : IDisposable
{
    private readonly string file = Path.Combine(Path.GetTempPath(), "weakness-" + Guid.NewGuid() + ".csv");

    public void Dispose() => File.Delete(file);

    [Fact]
    public void Missing_until_a_weakness_is_seen_and_kept_for_the_next_session()
    {
        var book = new WeaknessBook([], file);
        Assert.Equal((true, (byte)0), book.SignOf(100, true, true, true));

        book.Note(100, 1);
        Assert.Equal((false, (byte)0), book.SignOf(100, true, true, false));
        Assert.Equal((false, (byte)1), book.SignOf(100, true, true, true));
        book.Note(100, 8);
        Assert.Equal((byte)9, new WeaknessBook([], file).Known(100));
        Assert.Equal(["100,fire+wind"], File.ReadAllLines(file));
    }

    [Fact]
    public void The_shipped_list_counts_and_is_not_copied_into_the_file()
    {
        var book = new WeaknessBook(["14505,lightning", "14717,fire+wind", "0,fire", "bad line", "7,water"], file);
        Assert.Equal((byte)4, book.Known(14505));
        Assert.Equal((byte)9, book.Known(14717));
        Assert.Equal((byte)0, book.Known(0));
        Assert.Equal((byte)0, book.Known(7));
        book.Note(14505, 4);
        Assert.False(File.Exists(file));
    }

    [Theory]
    [InlineData(100u, false, true)]  // friendly, helper, part that can't be targeted
    [InlineData(0u, true, true)]     // no name id
    [InlineData(100u, true, false)]  // the switch is off
    public void Nothing_over_others(uint nameId, bool foe, bool missingOn) =>
        Assert.Equal((false, (byte)0), new WeaknessBook([], null).SignOf(nameId, foe, missingOn, false));

    [Fact]
    public void The_package_carries_the_list()
    {
        var book = new WeaknessBook(WeaknessBook.ShippedLines(), null);
        Assert.True(WeaknessBook.ShippedLines().Count() >= 50);
        Assert.Equal((byte)4, book.Known(14505)); // Abductor, lightning
        Assert.Equal((byte)9, book.Known(14717)); // Index, fire and wind
    }

    [Fact]
    public void A_new_install_shows_only_what_the_build_is_for()
    {
        var settings = new Configuration();
#if XIVFORAYS_ROUTE
        Assert.True(settings.OverlayWeaknessMissing);
#else
        Assert.False(settings.OverlayWeaknessMissing);
#endif
        Assert.False(settings.OverlayWeaknessKnown);
    }
}
#endif
