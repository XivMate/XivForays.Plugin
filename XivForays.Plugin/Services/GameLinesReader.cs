using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Lumina;
using Lumina.Data.Structs.Excel;
using Lumina.Excel;
using Lumina.Excel.Sheets;
using XivMate.DataGathering.Forays.Dalamud.Core;

namespace XivMate.DataGathering.Forays.Dalamud.Services;

/// <summary>Reads <see cref="GameLines"/> from the installed game.</summary>
internal static class GameLinesReader
{
    // Banners and announcements, duty and zone talk, and plain NPC talk. The zone stories speak from custom/ sheets.
    private static readonly string[] Sheets = ["NpcYell", "InstanceContentTextData", "PublicContentTextData", "DefaultTalk"];

    /// <summary>Reads through an own sheet module, so nothing of it stays in the game data cache. Takes about half a second: never on the game thread.</summary>
    public static GameLines Load(GameData game, CancellationToken stop)
    {
        var excel = new ExcelModule(game);
        var quests = excel.GetSheet<Quest>().Where(quest => EurekaQuests.Ids.Contains(quest.RowId))
            .Select(quest => "/" + quest.Id.ExtractText()).ToArray();
        var found = new HashSet<ulong>();
        foreach (var name in excel.SheetNames.Where(name => Sheets.Contains(name) || name.StartsWith("custom/", StringComparison.Ordinal) ||
                     name.StartsWith("quest/", StringComparison.Ordinal) && quests.Any(quest => name.EndsWith(quest, StringComparison.Ordinal))))
        {
            stop.ThrowIfCancellationRequested();
            try
            {
                var sheet = excel.GetSheet<RawRow>(null, name);
                var texts = Enumerable.Range(0, sheet.Columns.Count).Where(c => sheet.Columns[c].Type == ExcelColumnDataType.String).ToArray();
                foreach (var row in sheet)
                    foreach (var column in texts)
                        if (GameLines.Hash(row.ReadStringColumn(column).ExtractText()) is { } hash)
                            found.Add(hash);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Its lines stay unknown and are stored without their text.
            }
        }
        return new GameLines(found, QuestCapture.SpeakerNames(excel.GetSheet<ENpcResident>().Select(row => row.Singular.ExtractText())
            .Concat(excel.GetSheet<BNpcName>().Select(row => row.Singular.ExtractText()))));
    }
}
