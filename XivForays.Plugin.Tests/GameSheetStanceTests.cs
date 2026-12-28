#if HAS_LUMINA
using Lumina;
using Lumina.Data;
using Lumina.Excel.Sheets;
using XivMate.DataGathering.Forays.Dalamud.Core;
using Xunit;

namespace XivForays.Plugin.Tests;

/// <summary>Checks the tank stance ids against the real Status sheet. Skipped without a game install.</summary>
public class GameSheetStanceTests
{
    private const string SteamSqpack = @"C:\Program Files (x86)\Steam\steamapps\common\FINAL FANTASY XIV Online\game\sqpack";

    [SkippableFact]
    public void TankStanceIdsAreTheFourStancesAndTheirNamesAreAllowed()
    {
        var path = Environment.GetEnvironmentVariable("XIV_SQPACK");
        if (string.IsNullOrWhiteSpace(path))
            path = SteamSqpack;
        Skip.IfNot(Directory.Exists(path), "No local game install (set XIV_SQPACK).");
        var sheet = new GameData(path, new LuminaOptions { PanicOnSheetChecksumMismatch = false })
            .GetExcelSheet<Status>(Language.English)!;
        foreach (var (id, name) in new (uint, string)[] { (79, "Iron Will"), (91, "Defiance"), (743, "Grit"), (1833, "Royal Guard") })
        {
            Assert.Equal(name, sheet.GetRow(id).Name.ExtractText());
            Assert.True(ContextRules.IsAllowedStatusName(name));
        }
    }
}
#endif
