using System;
using System.Collections.Generic;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>Only the expanded Debug view asks for rows. Cache text, never live game objects.</summary>
internal sealed class DebugEnemyTable(Func<Dictionary<ulong, EnemyPosition>> scan)
{
    private string[][] rows = [];
    private Guid visit;
    private uint map;
    private long refreshAt;

    public string[][] Rows(long nowMs, Guid currentVisit, uint currentMap, bool visible)
    {
        if (!visible)
        {
            refreshAt = 0;
            return rows = [];
        }
        if (visit == currentVisit && map == currentMap && nowMs < refreshAt)
            return rows;

        var enemies = scan();
        var next = new string[enemies.Count][];
        var index = 0;
        foreach (var (id, enemy) in enemies)
        {
            next[index++] =
            [
                id.ToString(), enemy.MobIngameId.ToString(), enemy.MobName ?? string.Empty, enemy.Level.ToString(),
                enemy.X.ToString("F1"), enemy.Y.ToString("F1"), enemy.Z.ToString("F1"),
                enemy.IsAdapted ? "Yes" : "No", enemy.IsMutated ? "Yes" : "No", enemy.Element ?? string.Empty,
                enemy.IsInCombat ? "Yes" : "No", enemy.HasBeenInCombat ? "Yes" : "No",
                enemy.TerritoryId.ToString(), enemy.MapId.ToString(),
                DateTimeOffset.FromUnixTimeSeconds(enemy.TimeStamp).DateTime.ToString("HH:mm:ss")
            ];
        }
        visit = currentVisit;
        map = currentMap;
        refreshAt = nowMs + 1000;
        return rows = next;
    }
}
