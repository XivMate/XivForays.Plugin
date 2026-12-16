namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>What gave a pickup of the Bozjan Southern Front or Zadnor (kind 9 <c>lootSource</c>).</summary>
internal enum LootSource : byte
{
    NotKnown = 0,
    Enemy = 1,
    Skirmish = 2,
    CriticalEngagement = 3
}
