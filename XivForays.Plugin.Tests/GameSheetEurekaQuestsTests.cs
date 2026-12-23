#if HAS_LUMINA
using System.Text.RegularExpressions;
using Lumina;
using Lumina.Data;
using Lumina.Excel.Sheets;
using XivMate.DataGathering.Forays.Dalamud.Core;
using Xunit;

namespace XivForays.Plugin.Tests;

/// <summary>Repeats the derivation of <see cref="EurekaQuests"/> from the local game's sheets. Skipped without an install.</summary>
public class GameSheetEurekaQuestsTests
{
    private const string SteamSqpack = @"C:\Program Files (x86)\Steam\steamapps\common\FINAL FANTASY XIV Online\game\sqpack";

    private static GameData Game()
    {
        var path = Environment.GetEnvironmentVariable("XIV_SQPACK");
        if (string.IsNullOrWhiteSpace(path))
            path = SteamSqpack;
        Skip.If(!Directory.Exists(path), "No local game install (set XIV_SQPACK).");
        return new GameData(path, new LuminaOptions { PanicOnSheetChecksumMismatch = false });
    }

    [SkippableFact]
    public void TheListIsTheEurekaGenreTheUnlockScriptsAndEveryQuestPlacedInEureka()
    {
        using var game = Game();
        var ids = game.GetExcelSheet<Quest>()!.Where(quest =>
                quest.JournalGenre.RowId == 90 ||
                Regex.IsMatch(quest.Id.ExtractText(), "^StmBdy40[1-4]_") ||
                quest.IssuerLocation.ValueNullable is { } issuer && ForayZones.IsEureka(issuer.Territory.RowId) ||
                quest.TodoParams.Any(todo => todo.ToDoLocation.Any(place =>
                    place.ValueNullable is { } level && ForayZones.IsEureka(level.Territory.RowId))))
            .Select(quest => quest.RowId);
        Assert.Equal(EurekaQuests.Ids.Order(), ids.Order());
    }

    [SkippableTheory]
    [InlineData(Language.English)]
    [InlineData(Language.Japanese)]
    [InlineData(Language.German)]
    [InlineData(Language.French)]
    public void TheNoticeRowsAreEveryGameMessageThatPrintsAQuest(Language language)
    {
        using var game = Game();
        var rows = game.GetExcelSheet<LogMessage>(language)!
            .Where(row => Regex.IsMatch(row.Text.ToMacroString(), @"\(Quest\w*,")).Select(row => row.RowId);
        Assert.Equal(EurekaQuests.NoticeRows.Order(), rows.Order());
    }
}
#endif
