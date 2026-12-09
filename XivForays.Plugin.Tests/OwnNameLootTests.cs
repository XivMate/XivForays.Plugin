using System.Collections.Generic;
using XivMate.DataGathering.Forays.Dalamud.Core;
using Xunit;

namespace XivForays.Plugin.Tests;

/// <summary>
/// Job 1432L: a client whose chat shows the player's own name wrote "[own name] obtains ..." for its own pickups, so the
/// English fallback (which took only "You obtain ") recorded no item. Placeholder name only.
/// </summary>
public class OwnNameLootTests
{
    private const string Own = "Abc Defg";

    [Theory]
    [InlineData("You obtain a bolt of snow linen.", 1u)]
    [InlineData("You obtain 7 lightning crystals.", 7u)]
    [InlineData("Abc Defg obtains a bolt of snow linen.", 1u)]
    [InlineData("Abc D. obtains 7 lightning crystals.", 7u)]
    [InlineData("A. Defg obtains an emerald.", 1u)]
    [InlineData("A. D. obtains 1,200 Pagos crystals.", 1200u)]
    public void OwnPickupIsTakenInEveryNameForm(string text, uint quantity)
    {
        var loot = OwnNameLoot.Normalize(text, Own);
        Assert.NotNull(loot);
        Assert.True(EnglishNotices.IsLoot(loot));
        Assert.Equal(quantity, EnglishNotices.LootQuantity(loot));
    }

    [Theory]
    [InlineData("Xyz Defg obtains a bolt of snow linen.")]
    [InlineData("Abc Q. obtains 7 lightning crystals.")]
    [InlineData("Q. Defg obtains 7 lightning crystals.")]
    [InlineData("Q. D. obtains 7 lightning crystals.")]
    [InlineData("Abc Defgh obtains a bolt of snow linen.")]
    [InlineData("Abc obtains a bolt of snow linen.")]
    [InlineData("Abc Defg desynthesizes a Palaka turban of scouting.")]
    [InlineData("You throw away a bolt of snow linen.")]
    [InlineData("Abc D.'s weaver desynthesis skill increases by 0.64!")]
    public void OtherPlayersAndOtherLinesAreRefused(string text) =>
        Assert.Null(OwnNameLoot.Normalize(text, Own));

    [Theory]
    [InlineData("Abc\u00A0D. obtains 7 lightning crystals.")]
    [InlineData("Abc D.\u00A0obtains 7 lightning crystals.")]
    [InlineData("A. D. obtains\u00A07 lightning crystals.")]
    public void NonBreakingSpacesCountAsSpaces(string text)
    {
        var loot = OwnNameLoot.Normalize(text, Own);
        Assert.NotNull(loot);
        Assert.Equal(7u, EnglishNotices.LootQuantity(loot));
    }

    [Theory]
    [InlineData("\uE090Abc D. obtains 7 lightning crystals.")]
    [InlineData("\uE05D Abc D. obtains 7 lightning crystals.")]
    [InlineData("Abc D. obtain 7 lightning crystals.")]
    public void LeadingIconGlyphsAndTheBareVerbAreTaken(string text) =>
        Assert.Equal(7u, EnglishNotices.LootQuantity(OwnNameLoot.Normalize(text, Own)!));

    [Theory]
    [InlineData("\uE090Xyz D. obtains 7 lightning crystals.")]
    [InlineData("Abc D.\uE05D obtains 7 lightning crystals.")]
    [InlineData("Abc D.Ultros obtains 7 lightning crystals.")]
    public void GlyphsDoNotHideAnotherName(string text) => Assert.Null(OwnNameLoot.Normalize(text, Own));

#if XIVFORAYS_DEV
    [Theory]
    [InlineData("Abc Defg obtains 7 lightning crystals.")]
    [InlineData("Abc D. obtains 7 lightning crystals.")]
    [InlineData("A. Defg obtains 7 lightning crystals.")]
    [InlineData("A. D. obtains 7 lightning crystals.")]
    public void EveryDisplayFormIsTakenForTheLocalPlayerOnly(string text)
    {
        // Name Display Type: Full Name, Surname Abbreviated, Forename Abbreviated, Initials.
        Assert.Equal("You obtain 7 lightning crystals.", OwnNameLoot.OwnLine(true, text, Own));
        Assert.Null(OwnNameLoot.OwnLine(false, text, Own));
    }

    [Theory]
    [InlineData("Abc Dzzz", "Abc D. obtains 7 lightning crystals.")]
    [InlineData("Azz Defg", "A. Defg obtains 7 lightning crystals.")]
    [InlineData("Azz Dzzz", "A. D. obtains 7 lightning crystals.")]
    public void APartyMemberWithTheSameAbbreviationIsNotTaken(string memberName, string memberLine)
    {
        // The party member's name shows exactly like ours; the line is theirs, so the game tags it as not our own.
        Assert.Contains(memberLine[..memberLine.IndexOf(" obtains", System.StringComparison.Ordinal)], OwnNameLoot.NameForms(memberName));
        Assert.NotNull(OwnNameLoot.Normalize(memberLine, Own)); // the text alone cannot tell them apart
        Assert.Null(OwnNameLoot.OwnLine(sourceIsLocalPlayer: false, memberLine, Own));
        Assert.Null(LootChatNotice.Read([8u], OwnNameLoot.OwnLine(false, memberLine, Own) ?? memberLine, "lightning crystal",
            englishClient: true));
    }

    [Fact]
    public void NoOwnNameTakesOnlyYouObtain()
    {
        Assert.NotNull(OwnNameLoot.Normalize("You obtain 3 Pagos crystals.", null));
        Assert.Null(OwnNameLoot.Normalize("Abc D. obtains 3 Pagos crystals.", null));
        Assert.Null(OwnNameLoot.Normalize("Abc D. obtains 3 Pagos crystals.", ""));
    }

    [Fact]
    public void TheOldRuleRefusedTheOwnNameForm()
    {
        // The 0.0.0.13 to 0.0.0.21 rule: only "You obtain " was a pickup.
        Assert.False(EnglishNotices.IsLoot("Abc D. obtains 7 lightning crystals."));
    }

    [Fact]
    public void NameFormsAreTheGamesFourDisplayForms() =>
        Assert.Equal(["Abc Defg", "Abc D.", "A. Defg", "A. D."], OwnNameLoot.NameForms(Own));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LootChatNoticeTakesTheOwnNameFormAfterNormalizing(bool english)
    {
        const string line = "Abc D. obtains 7 lightning crystals.";
        Assert.Null(LootChatNotice.Read([8u], line, "lightning crystal", englishClient: true));
        var text = OwnNameLoot.Normalize(line, Own) ?? line;
        Assert.Equal((8u, (uint?)7), LootChatNotice.Read([8u], text, "lightning crystal", english));
    }

    [Fact]
    public void AnotherPlayersLineStaysRefusedOnAnEnglishClient()
    {
        const string line = "Xyz Q. obtains 7 lightning crystals.";
        var text = OwnNameLoot.Normalize(line, Own) ?? line;
        Assert.Null(LootChatNotice.Read([8u], text, "lightning crystal", englishClient: true));
    }

    [Theory]
    [InlineData("Abc Defg obtains 7 lightning crystals.")]
    [InlineData("Abc D. obtains 7 lightning crystals.")]
    [InlineData("A. Defg obtains 7 lightning crystals.")]
    [InlineData("A. D. obtains 7 lightning crystals.")]
    public void TheDevObserverLogRedactsEveryDisplayForm(string text)
    {
        var aliases = new List<ObserverAlias>();
        foreach (var form in OwnNameLoot.NameForms(Own))
            aliases.Add(new ObserverAlias(form, "<player>"));
        Assert.Equal("<player> obtains 7 lightning crystals.", ObserverChat.RedactKnown(text, aliases));
    }
#endif
}
