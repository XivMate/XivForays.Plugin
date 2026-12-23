#if HAS_LUMINA
using Lumina;
using Lumina.Data;
using XivMate.DataGathering.Forays.Dalamud.Services;
#endif
using XivMate.DataGathering.Forays.Dalamud.Core;
using Xunit;

namespace XivForays.Plugin.Tests;

public class GameLinesTests
{
    private const string Own = "Aria Test";
    private static readonly GameLines Lines = GameLines.Of(["Well met, . The rain falls\non Anemos.", "Rain falls on Test\u00ADing ground.", "The test begins.", "...", "Welcome!"], "Ejika");

    [Fact]
    public void ALineOfTheGameIsStoredAsItIsEvenWhenAWordOfItIsPartOfAName()
    {
        // Replacing the word would say what a player is called.
        Assert.Equal("Rain falls on Testing ground.", Lines.Storable("Rain falls on Testing ground.", "Rain Falls"));
        Assert.Equal("The test begins.", Lines.Storable("The test begins.", Own));
    }

    [Theory]
    [InlineData("Well met, Aria. The rain falls on Anemos.")]
    [InlineData("Well met, Aria Test. The rain\nfalls on Anemos.")]
    public void TheOwnNameIsReplaced(string text)
    {
        var stored = Lines.Storable(text, Own)!;
        Assert.StartsWith("Well met, <player>. The rain", stored);
        Assert.DoesNotContain("Aria", stored);
    }

    [Theory]
    [InlineData("Well met, Unseen Person. The rain falls on Anemos.")] // another player, out of view
    [InlineData("Well met, Aria Person. The rain falls on Anemos.")] // shares the own first name
    [InlineData("Well met, <player>. The rain falls on Anemos.")]
    [InlineData("Unseen Person")]
    [InlineData("Aria Test")]
    [InlineData("...")]
    [InlineData("")]
    public void AnyOtherLineKeepsNoText(string text) => Assert.Null(Lines.Storable(text, Own));

    [Fact]
    public void ALineWithoutAReadableOwnNameIsStoredOnlyWhenTheGameHasIt()
    {
        Assert.Equal("Welcome!", Lines.Storable("Welcome!", ""));
        Assert.Null(Lines.Storable("Welcome, you!", ""));
    }

#if HAS_LUMINA
    [SkippableTheory]
    [InlineData(Language.English)]
    [InlineData(Language.Japanese)]
    [InlineData(Language.German)]
    [InlineData(Language.French)]
    public void TheInstalledGameGivesItsLinesAndNpcNames(Language language)
    {
        var path = Environment.GetEnvironmentVariable("XIV_SQPACK");
        if (string.IsNullOrWhiteSpace(path))
            path = @"C:\Program Files (x86)\Steam\steamapps\common\FINAL FANTASY XIV Online\game\sqpack";
        Skip.If(!Directory.Exists(path), "No local game install (set XIV_SQPACK).");
        using var game = new GameData(path, new LuminaOptions { PanicOnSheetChecksumMismatch = false, DefaultExcelLanguage = language });
        var lines = GameLinesReader.Load(game, CancellationToken.None);
        Assert.InRange(lines.Count, 60_000, 200_000);
        Assert.InRange(lines.Speakers.Count, 10_000, 200_000);
        Assert.Null(lines.Storable("Aria Testa", Own));
        Assert.Throws<OperationCanceledException>(() => GameLinesReader.Load(game, new CancellationToken(true)));
    }
#endif
}
