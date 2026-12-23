using System.Collections.Generic;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>
/// Bozja field awards only. Occult Crescent kill rewards arrive roughly 1.2 seconds after
/// the death and use the separate proof in <see cref="OccultRewards"/>.
/// </summary>
internal static class LinkRule
{
    [System.Obsolete("For older records only. New Bozja links use V3.")]
    public const string V1 = "link-v1";
    public const string V2 = "link-v2";
    public const string V3 = "link-v3";
    /// <summary>Fragments, memories and clusters of the Bozja fields: <see cref="DropRule"/> chose the kill.</summary>
    public const string V4 = "link-v4";
    public const long CeilingUs = 2_000_000;

    /// <summary>Whose kill. Other and NotNamed exist under V4 only: the kill is linked, its owner is outside the party or unknown.</summary>
    public enum Kind : byte { Own = 1, Party = 2, Other = 3, NotNamed = 4 }

    public enum TableVerdict : byte
    {
        NotChecked = 0,
        Agrees = 1,
        TableUnknown = 2,
        Disagrees = 3
    }

    public readonly record struct Death(long TickUs, uint Killer, uint? BaseId, long Seq, bool Party = false);
    public readonly record struct Result(Kind? Kind, TableVerdict Table, long? DeathSeq)
    {
        public bool Linked => Kind.HasValue;
    }

    public static Result Evaluate(
        long awardTickUs, long awardSeq, uint recipient, uint item,
        IEnumerable<Death> deaths, DropTable table, uint[]? activeRelicQuests = null)
    {
        if (recipient is 0 or 0xE0000000)
            return default;

        // Select in packet order before checking the killer, tick or drop table.
        // A rejected death still separates every earlier death from this award.
        Death? last = null;
        foreach (var death in deaths)
            if (death.Seq < awardSeq && (last == null || death.Seq > last.Value.Seq))
                last = death;

        if (last is not { } owner || owner.Killer is 0 or 0xE0000000 || !InWindow(awardTickUs, owner.TickUs))
            return default;
        var own = owner.Killer == recipient;
        if (!own && !owner.Party)
            return default;

        var verdict = table.Check(owner.BaseId, item, activeRelicQuests);
        return verdict == TableVerdict.Disagrees
            ? new(null, verdict, null)
            : new(own ? Kind.Own : Kind.Party, verdict, owner.Seq);
    }

    internal static bool InWindow(long awardTickUs, long deathTickUs) =>
        (decimal)awardTickUs - deathTickUs is >= 0 and <= CeilingUs;
}
