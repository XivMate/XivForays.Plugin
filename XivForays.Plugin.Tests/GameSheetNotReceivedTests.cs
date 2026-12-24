#if HAS_LUMINA
using Lumina;
using Lumina.Data;
using Lumina.Excel.Sheets;
using XivMate.DataGathering.Forays.Dalamud.Core;
using Xunit;

namespace XivForays.Plugin.Tests;

/// <summary>The not received rows against the local game's sheet, in every client language. Skipped without an install.</summary>
public class GameSheetNotReceivedTests
{
    private const string SteamSqpack = @"C:\Program Files (x86)\Steam\steamapps\common\FINAL FANTASY XIV Online\game\sqpack";

    [SkippableTheory]
    [InlineData(Language.English)]
    [InlineData(Language.Japanese)]
    [InlineData(Language.German)]
    [InlineData(Language.French)]
    public void EveryRowIsAMessageInThatLanguage(Language language)
    {
        var path = Environment.GetEnvironmentVariable("XIV_SQPACK");
        if (string.IsNullOrWhiteSpace(path))
            path = SteamSqpack;
        Skip.If(!Directory.Exists(path), "No local game install (set XIV_SQPACK).");
        using var game = new GameData(path, new LuminaOptions { PanicOnSheetChecksumMismatch = false });
        var sheet = game.GetExcelSheet<LogMessage>(language)!;
        var rows = sheet.Where(row => NotReceivedRows.Is(row.RowId)).ToArray();
        Assert.Equal(26, rows.Length);
        Assert.All(rows, row => Assert.NotEmpty(row.Text.ExtractText()));
        if (language != Language.English) return;
        Assert.All(rows, row => Assert.Matches("(?i)unable|cannot|already|full|not ", row.Text.ExtractText()));
    }
}
#endif
