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
        var book = new WeaknessBook([], settings.WeaknessSeenByEnemy, () => saves++);
        Assert.Equal((true, (byte)0), book.SignOf(100, true, true, true));

        book.Note(100, 1);
        Assert.Equal((false, (byte)0), book.SignOf(100, true, true, false));
        Assert.Equal((false, (byte)1), book.SignOf(100, true, true, true));
        book.Note(100, 1);
        book.Note(100, 8);
        Assert.Equal(2, saves);
        Assert.Equal((byte)9, new WeaknessBook([], settings.WeaknessSeenByEnemy).Known(100));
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
    [InlineData(0u, true, true)]     // no enemy id
    [InlineData(100u, true, false)]  // the switch is off
    public void Nothing_over_others(uint nameId, bool foe, bool missingOn) =>
        Assert.Equal((false, (byte)0), new WeaknessBook([], new()).SignOf(nameId, foe, missingOn, false));

    [Fact]
    public void The_package_carries_the_list()
    {
        var book = new WeaknessBook(WeaknessBook.ShippedLines(), new());
        Assert.True(WeaknessBook.ShippedLines().Count() >= 50);
        Assert.Equal((byte)4, book.Known(19425)); // Abductor, lightning
        Assert.Equal((byte)0, book.Known(14505)); // its name id: the list goes by base id
    }

    [Fact]
    public void Two_levels_of_a_name_one_Libra_only_that_level_has_it()
    {
        var settings = new Configuration();
        var book = new WeaknessBook([], settings.WeaknessSeenByEnemy);
        book.Note(18418, 2); // Bomb, level 5
        Assert.Equal((byte)2, book.Known(18418));
        Assert.Equal((byte)0, book.Known(18419)); // Bomb, level 10
    }

    [Fact]
    public void Another_level_is_only_probable_until_two_disagree_or_this_one_is_cast()
    {
        var names = new System.Collections.Generic.Dictionary<uint, uint>();
        var seen = new System.Collections.Generic.Dictionary<uint, byte>();
        var book = new WeaknessBook(["18418,fire,900"], seen, seenNames: names);
        Assert.Equal(1, book.Elsewhere(900, 18419));
        Assert.Equal(0, book.Elsewhere(900, 18418));
        Assert.Equal((byte)0, book.Known(18419));
        book.Note(18420, 2, 900);
        Assert.Equal(WeaknessBook.Disagree, book.Elsewhere(900, 18419));
        Assert.Equal(WeaknessBook.Disagree, new WeaknessBook(["18418,fire,900"], seen, seenNames: names).Elsewhere(900, 18419));

        var rules = new HudRules
        {
            Pack = HudPackTests.Good("""{"id":30},{"id":31,"want":[{"kind":"weakness"}]},{"id":32,"want":[{"kind":"weakness"}]}""", ForayZones.SouthHorn),
            Territory = ForayZones.SouthHorn, WeaknessOf = book.Known, WeaknessElsewhere = book.Elsewhere,
            Settings = new HudSettings(false, false, true, false, false, false, true)
        };
        string[] Words(uint enemy) => rules.All(new HudSubject(enemy, 901, true, false, false)).Select(i => i.Sign + " " + i.Text).ToArray();
        book.Note(30, 1, 901);
        Assert.Equal(["Weakness ", "Fire probably"], Words(31));
        Assert.Equal(["Fire "], Words(30));
        var row = new System.Collections.Generic.List<HudItem>();
        HudRules.Row(rules.All(new HudSubject(31, 901, true, false, false)), HudRules.TextYalms + 1, row);
        Assert.Equal(HudSign.Weakness, Assert.Single(row).Sign); // without its word it would look known
        book.Note(31, 2, 901);
        Assert.Equal(["Ice "], Words(31));
        Assert.Equal(["Weakness "], Words(32)); // 30 and 31 disagree
    }

    [Fact]
    public void Notes_saved_by_name_are_kept_and_shown_on_the_ids_they_were_seen_on()
    {
        var settings = Newtonsoft.Json.JsonConvert.DeserializeObject<Configuration>("""{"WeaknessSeen":{"13877":1,"14871":1}}""")!;
        var book = new WeaknessBook(WeaknessBook.ShippedLines(), settings.WeaknessSeenByEnemy);
        Assert.Equal((byte)1, book.Known(17857)); // Crescent Bandersnatch, the id it was seen on
        Assert.Equal((byte)1, book.Known(19990)); // Crescent Melia, the same
        Assert.Equal((byte)0, book.Known(13877));
        Assert.Equal(2, settings.WeaknessSeen.Count);
        Assert.Empty(settings.WeaknessSeenByEnemy); // nothing is put on a level by guess
        var old = new WeaknessBook([], new(), byName: settings.WeaknessSeen);
        Assert.Equal((byte)0, old.Known(17857));
        Assert.Equal(1, old.Elsewhere(13877, 17857)); // which level it was is not known
    }

    [Fact]
    public void A_new_install_shows_only_what_the_build_is_for()
    {
        var settings = new Configuration();
        Assert.True(settings.OverlayWeaknessMissing);
        Assert.True(settings.OverlayWeaknessKnown); // Under "Show me what's known", which starts off.
        Assert.False(settings.Hud.KnownWeakness);
    }
}
