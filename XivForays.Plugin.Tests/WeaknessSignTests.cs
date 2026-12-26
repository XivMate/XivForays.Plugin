#if XIVFORAYS_DEV || XIVFORAYS_ROUTE
using System.Linq;
using XivMate.DataGathering.Forays.Dalamud.Configuration;
using XivMate.DataGathering.Forays.Dalamud.Core;
using Xunit;

namespace XivForays.Plugin.Tests;

public class WeaknessSignTests
{
    [Fact]
    public void Missing_until_a_weakness_is_seen_and_kept_in_the_settings()
    {
        var settings = new Configuration();
        var saves = 0;
        var book = new WeaknessBook([], settings.WeaknessSeen, () => saves++);
        Assert.Equal((true, (byte)0), book.SignOf(100, true, true, true));

        book.Note(100, 1);
        Assert.Equal((false, (byte)0), book.SignOf(100, true, true, false));
        Assert.Equal((false, (byte)1), book.SignOf(100, true, true, true));
        book.Note(100, 1);
        book.Note(100, 8);
        Assert.Equal(2, saves);
        Assert.Equal((byte)9, new WeaknessBook([], settings.WeaknessSeen).Known(100));
    }

    [Fact]
    public void The_shipped_list_counts_and_is_not_copied_into_the_settings()
    {
        var seen = new System.Collections.Generic.Dictionary<uint, byte>();
        var book = new WeaknessBook(["14505,lightning", "14717,fire+wind", "0,fire", "bad line", "7,water"], seen);
        Assert.Equal((byte)4, book.Known(14505));
        Assert.Equal((byte)9, book.Known(14717));
        Assert.Equal((byte)0, book.Known(0));
        Assert.Equal((byte)0, book.Known(7));
        book.Note(14505, 4);
        Assert.Empty(seen);
    }

    [Theory]
    [InlineData(100u, false, true)]  // friendly, helper, part that can't be targeted
    [InlineData(0u, true, true)]     // no name id
    [InlineData(100u, true, false)]  // the switch is off
    public void Nothing_over_others(uint nameId, bool foe, bool missingOn) =>
        Assert.Equal((false, (byte)0), new WeaknessBook([], new()).SignOf(nameId, foe, missingOn, false));

    [Fact]
    public void The_package_carries_the_list()
    {
        var book = new WeaknessBook(WeaknessBook.ShippedLines(), new());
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
        Assert.True(settings.OverlayWeaknessKnown); // Under "Show me what's known", which starts off.
        Assert.False(settings.Hud.KnownWeakness);
    }
}
#endif
