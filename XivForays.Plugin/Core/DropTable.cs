using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

internal sealed class DropTable(Dictionary<uint, uint[]> enemies)
{
    private static readonly Lazy<DropTable> embedded = new(Load);
    public static DropTable Embedded => embedded.Value;

    public const uint MemoryQuest = 69506; // For Want of a Memory

    /// <summary>The quest's own items: Quest sheet row 69506 (script LucKsa151_03970), arguments RITEM0 to RITEM2, game
    /// version 2026.11.25.0000.0000. Tortured, Sorrowful and Harrowing Memory of the Dying.</summary>
    public static IReadOnlySet<uint> MemoryItems { get; } = new HashSet<uint> { 31573, 31574, 31575 };

    public LinkRule.TableVerdict Check(uint? baseId, uint item, uint[]? activeRelicQuests = null)
    {
        if (baseId is not > 0 || !enemies.TryGetValue(baseId.Value, out var items))
            return LinkRule.TableVerdict.TableUnknown;
        if (items.Contains(item))
            return LinkRule.TableVerdict.Agrees;
        // The table can omit clusters, For Want of a Memory drops and key items.
        return item == BozjaPickups.ClusterItem || BozjaPickups.IsKeyItem(item) ||
               MemoryItems.Contains(item) && activeRelicQuests?.Contains(MemoryQuest) == true
            ? LinkRule.TableVerdict.TableUnknown
            : LinkRule.TableVerdict.Disagrees;
    }

    /// <summary>What a listed enemy pays by sort: a Forgotten Fragment, or clusters only. None when unknown.</summary>
    public DropRule.Sort PaysSort(uint? baseId) =>
        baseId is not > 0 || !enemies.TryGetValue(baseId.Value, out var items) ? DropRule.Sort.None :
        items.Any(i => DropRule.SortOf(i) == DropRule.Sort.Fragment) ? DropRule.Sort.Fragment :
        items is [BozjaPickups.ClusterItem] ? DropRule.Sort.Cluster : DropRule.Sort.None;

    private static DropTable Load()
    {
        try
        {
            using var stream = typeof(DropTable).Assembly.GetManifestResourceStream("bozja-drops-v1.json");
            if (stream == null)
                return new([]);
            using var document = JsonDocument.Parse(stream);
            var entries = document.RootElement.GetProperty("enemies").Deserialize<Dictionary<uint, uint[]>>();
            if (entries != null && entries.Values.All(items => items != null))
                return new(entries);
        }
        catch (Exception)
        {
            // A missing or unreadable resource must leave every enemy table-unknown.
        }
        return new([]);
    }
}
