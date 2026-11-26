#if HAS_LUMINA
using Lumina;
using Lumina.Excel.Sheets;
using XivMate.DataGathering.Forays.Dalamud.Core;
using Xunit;
using Xunit.Abstractions;

namespace XivForays.Plugin.Tests;

public class GameSheetQuestZonesTests(ITestOutputHelper output)
{
    private const string SteamSqpack = @"C:\Program Files (x86)\Steam\steamapps\common\FINAL FANTASY XIV Online\game\sqpack";

    [SkippableFact]
    public void GateMatchesEurekaQuestUnlocksAndActorPlacements()
    {
        var path = Environment.GetEnvironmentVariable("XIV_SQPACK");
        if (string.IsNullOrWhiteSpace(path))
            path = SteamSqpack;
        Skip.If(!Directory.Exists(path), "No local game install (set XIV_SQPACK).");

        using var game = new GameData(path, new LuminaOptions { PanicOnSheetChecksumMismatch = false });
        var questSheet = game.GetExcelSheet<Quest>()!;
        var npcs = game.GetExcelSheet<ENpcResident>()!;
        var eventObjects = game.GetExcelSheet<EObj>()!;
        var levels = game.GetExcelSheet<Level>()!;
        var territories = game.GetExcelSheet<TerritoryType>()!;

        // The four unlock quests use StmBdy401 to StmBdy404. The three expansion unlocks have no journal genre.
        var quests = questSheet.Where(quest =>
        {
            var script = quest.Id.ExtractText();
            return script.Length > 9 && script.StartsWith("StmBdy40", StringComparison.Ordinal) &&
                   script[8] is >= '1' and <= '4' && script[9] == '_';
        }).ToArray();
        Assert.Equal(4, quests.Length);

        var arguments = quests.SelectMany(quest => quest.QuestParams).ToArray();
        var objectIds = quests.Select(quest => quest.IssuerStart.RowId)
            .Concat(arguments.Select(arg => arg.ScriptArg))
            .Where(id => id != 0 && (npcs.TryGetRow(id, out _) || eventObjects.TryGetRow(id, out _))).ToHashSet();
        var placements = levels.Where(level => level.Territory.RowId != 0 && objectIds.Contains(level.Object.RowId))
            .GroupBy(level => level.Territory.RowId)
            .ToDictionary(group => group.Key, group => group.Select(level => level.Object.RowId).Distinct().ToArray());

        // Intended use 41 identifies playable Eureka instance territories. The unlock image arguments in the
        // Quest rows identify the unlock presentation and do not resolve to those TerritoryType rows.
        var eurekaInstances = territories.Where(territory => territory.TerritoryIntendedUse.RowId == 41)
            .Select(territory => territory.RowId).ToArray();
        Assert.Equal(4, eurekaInstances.Length);
        Assert.All(eurekaInstances, id => Assert.True(ForayZones.IsEureka(id)));
        foreach (var quest in quests)
            Assert.Contains(quest.IssuerStart.RowId, placements[quest.IssuerLocation.Value.Territory.RowId]);

        var zoneIds = eurekaInstances.Union(placements.Keys).Order().ToArray();
        foreach (var id in zoneIds)
        {
            var actors = placements.GetValueOrDefault(id) ?? [];
            var npcCount = actors.Count(actor => npcs.TryGetRow(actor, out _));
            var territory = territories.GetRow(id);
            var place = territory.PlaceName.Value.Name.ExtractText();
            Assert.Equal(ForayZones.MapOwner(id), territory.Map.Value.TerritoryType.RowId);
            output.WriteLine($"{id} {place}: {npcCount} NPCs, {actors.Length - npcCount} event objects");
        }

        Assert.Equal(zoneIds, ForayZones.QuestZones.Order());
    }
}
#endif
