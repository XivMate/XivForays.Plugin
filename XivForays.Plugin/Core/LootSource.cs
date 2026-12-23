namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>Source of a Bozja field or Occult Crescent pickup (kind 9 <c>lootSource</c>).</summary>
internal enum LootSource : byte
{
    NotKnown = 0,
    Enemy = 1,
    Skirmish = 2,
    CriticalEngagement = 3,

    /// <summary>Occult Crescent only: taken from the coffer in <c>objectId</c>.</summary>
    Coffer = 4,

    /// <summary>Eureka, Bozja and Zadnor gil: paid by the Challenge Log entry in <c>challengeLogEntry</c>.</summary>
    ChallengeLog = 5,

    /// <summary>Delubrum Reginae, Castrum Lacus Litore and the Dalriada: from a coffer of the fight in <c>fightPlaceId</c>.</summary>
    Fight = 6
}
