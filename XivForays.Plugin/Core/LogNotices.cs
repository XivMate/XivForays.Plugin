using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>
/// Language-independent game notices from the LogMessage sheet: the row id and its integer parameters are the same in
/// every client language. Read from Dalamud's LogMessage event (read-only: the plugin never prevents or changes a
/// message). Parameter layouts from the sheet's format strings, e.g. row 549
/// "&lt;if([lnum2&gt;0],EXP chain #&lt;num(lnum1)&gt;! Chain expires in &lt;num(lnum2)&gt; ...,Maximum chain ...)&gt;".
/// lnumN is parameter index N-1.
/// </summary>
internal static class LogNotices
{
    /// <summary>EXP chain: lnum1 = chain number, lnum2 = seconds left (0 = maximum chain reached; a missing parameter is unknown, never maximum).</summary>
    public const uint ChainRow = 549;

    /// <summary>Bozja mettle gain: lnum2 = amount (parameters 0,amount,0).</summary>
    public const uint MettleRow = 9635;

    public static uint? Mettle(uint rowId, Func<int, int?> intParameter) =>
        rowId == MettleRow && intParameter(1) is > 0 and var amount ? (uint)amount : null;

    /// <summary>
    /// "You gain N experience points", the EXP of the job's own level: [job, amount, bonus percent] (LogMessage sheet, the layout of
    /// row 10953). 589 names the class. A kill and an event print the same line, and at the level cap none comes.
    /// </summary>
    public static bool IsLevelExpRow(uint rowId) => rowId is 588 or 589 or 7300;

    /// <summary>At the cap, unless an EXP line came in the last 5 s: that one may have brought the last level.</summary>
    public static bool AtLevelCap(int level, int highest, long sinceExpMs) => highest > 0 && level >= highest && sinceExpMs > 5_000;

    /// <summary>"[source] defeat(s) [target]": source and target are entities (compared in memory only).</summary>
    public const uint DefeatRow = 557;

    /// <summary>"You obtain ...": lnum1 = quantity, lnum2 = item id, lnum3 = bonus percent (loot notice, kind 62).</summary>
    public static readonly IReadOnlySet<uint> LootRows = new HashSet<uint> { 657, 3538, 3599, 1232, 1233, 2071, 2072 };

    /// <summary>
    /// Item pickup rows seen in Eureka (job 1508P), item first: 1232 [item, 0] and 1233 [item, quantity] (own pickups, with
    /// a kill drop packet 517 just before), 2071 [item] and 2072 [item, quantity] (FATE reward lines, no 517).
    /// </summary>
    public static bool IsPacketLootRow(uint rowId) => rowId is 1232 or 1233 or 2071 or 2072;

    /// <summary>The two packet loot rows that carry a kill drop packet (ActorControl 517) with the same row and item.</summary>
    public static bool IsKillDropRow(uint rowId) => rowId is 1232 or 1233;

    /// <summary>The two packet loot rows that are FATE reward lines.</summary>
    public static bool IsFateRewardRow(uint rowId) => rowId is 2071 or 2072;

    /// <summary>
    /// Occult Crescent payouts, amount first and item second (LogMessage sheet): 4592 enlightenment silver and gold (pieces in the South, obols in the North),
    /// 2164 tomestones. Both come with an award packet 517 [row, amount, item]. 4593 and 2165 have the same sheet layout.
    /// </summary>
    public static bool IsOccultPayRow(uint rowId) => rowId is 4592 or 4593 or 2164 or 2165;

    /// <summary>
    /// Occult Crescent rows kept as raw notices (kind 23), because nothing in them is an item received: 10953 phantom job
    /// EXP [job, amount, bonus percent], 10952 knowledge points [?, amount, bonus percent] and 2175 "You cannot carry any
    /// more [item]", a payout refused at the cap.
    /// </summary>
    public const uint JobExpRow = 10953;

    public static bool IsOccultNoticeRow(uint rowId) => rowId is 10952 or 10953 or 2175;

    /// <summary>The item and amount of an Occult Crescent payout row. The caller checks the zone.</summary>
    public static (uint ItemId, uint Quantity)? OccultPay(uint rowId, Func<int, int?> intParameter) =>
        IsOccultPayRow(rowId) && intParameter(0) is > 0 and var amount && intParameter(1) is > 0 and var item
            ? ((uint)item, (uint)amount) : null;

    /// <summary>
    /// The net under every reward (capture revision 47): a row that no other route took, but that the game prints in its loot
    /// channel (LogMessage sheet, LogKind 62), or whose English template says that the player got something. The template is read
    /// from the game's sheet on every client, never the printed line. Kept raw, so an unknown reward is never lost.
    /// </summary>
    // Kind 64 is the channel of the counters: mettle won and lost, ranks, levels, EXP.
    public static bool IsRewardNotice(uint logKind, string template) => logKind == 62 || logKind == 64 && !NoReward.IsMatch(template) ||
        logKind is not (>= 41 and <= 50 or 66) && GotSomething.IsMatch(template) && !NoReward.IsMatch(template);

    // Battle and status kinds 41 to 50 and 66 are left out above: "gain the effect of" is no reward.
    private static readonly Regex GotSomething = new(
        @"\bYou (obtain(ed)?|receive|acquire|earn|gain|are granted)\b|\b(is|are) obtained\b|\badded to (your inventory|the Occult Record)\b",
        RegexOptions.CultureInvariant);

    private static readonly Regex NoReward = new(@"\b(achievement|unable|cannot|already)\b",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    /// <summary>"[item] x[amount]", printed in the Occult Crescent beside row 4592 for the same silver or gold (recorded on a gold pot).</summary>
    public const uint RepeatedPayRow = 11395;

    /// <summary>Up to six raw parameters. One that is no number reads as 0, so the numbers after it keep their place.</summary>
    public static int[] RawParameters(int count, Func<int, int?> parameter)
    {
        var values = new int[Math.Clamp(count, 0, 6)];
        for (var i = 0; i < values.Length; i++)
            values[i] = parameter(i) ?? 0;
        return values;
    }

    /// <summary>"You obtain [amount] gil.": lnum1 = amount (loot notice, kind 62).</summary>
    public const uint GilRow = 1258;
    public static readonly IReadOnlySet<uint> GilRows = new HashSet<uint> { GilRow, 1605 };

    public static readonly IReadOnlySet<uint> CofferFoundRows = new HashSet<uint>
    {
        FieldworkRows.EurekaCofferFoundRow, FieldworkRows.OccultCofferFoundRow
    };

    public static bool IsCofferFound(uint rowId) => CofferFoundRows.Contains(rowId);

    public static byte? CarrotHintLevel(uint rowId) => rowId switch
    {
        >= FieldworkRows.EurekaHintFirstRow and <= FieldworkRows.EurekaHintLastRow =>
            (byte)(rowId - FieldworkRows.EurekaHintFirstRow + 1),
        >= FieldworkRows.OccultHintFirstRow and <= FieldworkRows.OccultHintLastRow =>
            (byte)(rowId - FieldworkRows.OccultHintFirstRow + 1),
        >= FieldworkRows.EurekaBunnyFirstRow and <= FieldworkRows.EurekaBunnyLastRow => 0,
        >= FieldworkRows.OccultBunnyFirstRow and <= FieldworkRows.OccultBunnyLastRow => 0,
        _ => null
    };

    // English LogMessage sheet: "[quantity] [item] exchanged for [quantity] [item]."
    public static bool IsExchange(uint rowId) => rowId is 1946 or 1948 or ExchangeDiscardedRow;

    // The exchange line and "[item] was discarded due to lack of inventory space." are in the same row.
    public const uint ExchangeDiscardedRow = 3980;

    public static (uint Number, uint? SecondsLeft)? Chain(uint rowId, Func<int, int?> intParameter)
    {
        if (rowId != ChainRow || intParameter(0) is not { } number || number <= 0)
            return null;
        uint? left = intParameter(1) is { } seconds and >= 0 ? (uint)seconds : null;
        return ((uint)number, left);
    }

    public static (uint ItemId, uint Quantity)? Loot(uint rowId, Func<int, int?> intParameter)
    {
        var gil = GilRows.Contains(rowId);
        if (!gil && !LootRows.Contains(rowId))
            return null;
        if (IsPacketLootRow(rowId))
        {
            // Item first; a missing or 0 quantity (1232, 2071 carry none) reads as 1.
            if (intParameter(0) is not { } packetItem || packetItem <= 0)
                return null;
            var packetQuantity = rowId is 1233 or 2072 && intParameter(1) is { } pq && pq > 0 ? pq : 1;
            return ((uint)packetItem, (uint)packetQuantity);
        }
        var itemId = gil ? (int)FieldworkRows.GilItemId : intParameter(1);
        if (itemId is not { } item || item <= 0)
            return null;
        var quantity = intParameter(0) is { } q && q > 0 ? q : 1;
        return ((uint)item, (uint)quantity);
    }

    /// <summary>Self defeat: row 557 with the local player as the source and a non-player target.</summary>
    public static bool SelfDefeat(uint rowId, bool sourceIsLocalPlayer, bool targetIsPlayer) =>
        rowId == DefeatRow && sourceIsLocalPlayer && !targetIsPlayer;

    /// <summary>
    /// Row 557 with a non-player target: 1 when the source is the local player, 2 when it is a member of the local
    /// player's party, 3 when it is another player (field work P3, job 2356P), else null (a non-player source). Who the
    /// party member or the other player is never leaves this check: the record carries the category only.
    /// </summary>
    public static byte? DefeatBy(uint rowId, bool sourceIsLocalPlayer, bool sourceIsPartyMember, bool sourceIsPlayer,
        bool targetIsPlayer)
    {
        if (rowId != DefeatRow || targetIsPlayer)
            return null;
        if (sourceIsLocalPlayer)
            return (byte)ObjectCategory.Self;
        if (sourceIsPartyMember)
            return (byte)ObjectCategory.Party;
        return sourceIsPlayer ? (byte)ObjectCategory.OtherPlayer : null;
    }

    /// <summary>
    /// An own or party kill (defeatBy 1 or 2). Only these feed kettle light and the light gain kill link: the player
    /// gets no light or EXP from another player's kill they took no part in, and the notice does not say whether they
    /// did. A defeatBy 3 kill is recorded and is a drop link candidate, nothing more.
    /// </summary>
    public static bool IsOwnOrParty(byte? defeatBy) => defeatBy is (byte)ObjectCategory.Self or (byte)ObjectCategory.Party;

    /// <summary>The BNpcName row of a notice's non-player entity: ObjStr ids below 1,000,000 are BNpcName rows.</summary>
    public static uint? EnemyNameId(uint objStrId) => objStrId is > 0 and < 1_000_000 ? objStrId : null;

    /// <summary>The game version string ("2025.10.01.0000.0000") as a number (2025100100000000); null if malformed.</summary>
    public static long? GameVersionNumber(string? version)
    {
        if (string.IsNullOrWhiteSpace(version))
            return null;
        var digits = version.Replace(".", "", StringComparison.Ordinal);
        if (digits.Length is < 8 or > 18)
            return null;
        foreach (var c in digits)
            if (c is < '0' or > '9')
                return null;
        return long.Parse(digits, NumberStyles.None, CultureInfo.InvariantCulture);
    }
}

/// <summary>
/// English fallbacks and optional details. Only the development observer classifies defeat text.
/// </summary>
internal static partial class EnglishNotices
{
    private const string CannotCarryPrefix = "You cannot carry any more ";

    private static readonly Dictionary<string, uint> NamedCurrencyIds = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Allagan tomestones of poetics"] = 28,
        ["Allagan tomestone of poetics"] = 28
    };

#if XIVFORAYS_DEV
    public static bool IsSelfDefeat(string text) => text.StartsWith("You defeat ", StringComparison.Ordinal);
#endif

    public static bool IsCofferFound(string text) =>
        text.TrimEnd().Equals("You discover a treasure coffer!", StringComparison.OrdinalIgnoreCase);

    public static (byte Level, byte Direction)? CarrotHint(string text)
    {
        var match = CarrotHintNotice().Match(text);
        if (!match.Success)
            return null;
        byte level = match.Groups[1].Value.ToLowerInvariant() switch
        {
            " immediately" => 1,
            " far" => 3,
            " far, far" => 4,
            _ => 2
        };
        byte direction = match.Groups[2].Value.ToLowerInvariant() switch
        {
            "north" => 1,
            "northeast" => 2,
            "east" => 3,
            "southeast" => 4,
            "south" => 5,
            "southwest" => 6,
            "west" => 7,
            _ => 8
        };
        return (level, direction);
    }

    /// <summary>
    /// "You cannot carry any more [item]." Real sample: "You cannot carry any more Allagan tomestones of poetics."
    /// (ACT chat code 083C, system error). The sheet rows with this text are 1958, 2173, 2175, 3539, 4512, 4575, 4577,
    /// 5236 and 5254; which one the FATE window uses is not sourced, so only the English text is matched.
    /// </summary>
    public static bool IsCannotCarry(string text) =>
        text.StartsWith(CannotCarryPrefix, StringComparison.Ordinal) &&
        !text.Contains("Attempt abandoned", StringComparison.Ordinal);

    /// <summary>The rows of that text that name something a reward could have been.</summary>
    public static bool IsCappedRow(uint row) => row is 1958 or 2173 or 2175 or 3539 or 4512 or 4575 or 4577;

    public static string? CannotCarryName(string text)
    {
        text = text.TrimEnd();
        if (!IsCannotCarry(text) || !text.EndsWith('.'))
            return null;
        var name = text[CannotCarryPrefix.Length..^1].Trim();
        return name.Length == 0 ? null : name;
    }

    public static uint NamedCurrencyId(string name) => NamedCurrencyIds.GetValueOrDefault(name);

    /// <summary>
    /// Unique item already owned. English text from the game sheet (rows 461, 1235, 1241, 1268, 1269); no live sample
    /// of it from a FATE reward was found.
    /// </summary>
    public static bool IsUniqueOwned(string text) =>
        text.StartsWith("Unable to obtain", StringComparison.Ordinal) &&
        (text.Contains("already possess one of that unique item", StringComparison.Ordinal) ||
         text.Contains("You already possess one.", StringComparison.Ordinal) ||
         text.Contains("You already have received one.", StringComparison.Ordinal));

    public static bool IsLoot(string text) => text.StartsWith("You obtain ", StringComparison.Ordinal);

    public static (uint SourceItem, uint Item, uint Quantity, bool Discarded)? LockboxExchange(
        string text, IReadOnlyList<uint> itemLinks, Func<string, uint> lockboxByName, Func<string, uint> itemByName)
    {
        var match = ExchangeNotice().Match(text);
        if (!match.Success || !uint.TryParse(match.Groups[2].ValueSpan, NumberStyles.AllowThousands,
                CultureInfo.InvariantCulture, out var quantity) || quantity == 0)
            return null;

        var source = itemLinks.Count >= 2 || itemLinks.Count == 1 && FieldworkRows.IsLockbox(itemLinks[0])
            ? itemLinks[0]
            : lockboxByName(match.Groups[1].Value);
        if (!FieldworkRows.IsLockbox(source))
            return null;

        var item = itemLinks.Count > 0 && itemLinks[^1] != source
            ? itemLinks[^1]
            : itemByName(match.Groups[3].Value);
        return item == 0 || FieldworkRows.IsLockbox(item)
            ? null
            : (source, item, quantity, InventoryDiscardedItem(text[match.Length..].TrimStart()) != null);
    }

    public static string? InventoryDiscardedItem(string text)
    {
        var match = InventoryDiscard().Match(text);
        return match.Success ? match.Groups[1].Value : null;
    }

    public static uint? LootQuantity(string text)
    {
        if (text.StartsWith("You obtain a ", StringComparison.Ordinal) || text.StartsWith("You obtain an ", StringComparison.Ordinal))
            return 1;
        var match = Quantity().Match(text);
        return match.Success && uint.TryParse(match.Groups[1].ValueSpan, NumberStyles.AllowThousands,
            CultureInfo.InvariantCulture, out var parsed) ? parsed : null;
    }

    public static uint? GilAmount(string text)
    {
        var match = GilNotice().Match(text);
        return match.Success && uint.TryParse(match.Groups[1].ValueSpan, NumberStyles.AllowThousands,
            CultureInfo.InvariantCulture, out var amount) ? amount : null;
    }

    [GeneratedRegex(@"^You sense something( immediately| far, far| far)? to the (north|northeast|east|southeast|south|southwest|west|northwest)\.\s*$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex CarrotHintNotice();

    [GeneratedRegex(@"^You obtain ([0-9,]+) ", RegexOptions.CultureInvariant)]
    private static partial Regex Quantity();

    [GeneratedRegex(@"^You obtain ([0-9,]+) gil\.\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex GilNotice();

    // A private-use item icon can precede either name in the English chat line.
    [GeneratedRegex(@"^1 \p{Co}? *(.+?) exchanged for ([0-9,]+) \p{Co}? *([^\r\n]+?)\.(?=\s*(?:[^\r\n]+ was discarded due to lack of inventory space\.)?$)",
        RegexOptions.CultureInvariant)]
    private static partial Regex ExchangeNotice();

    [GeneratedRegex(@"^(?:The )?([^\r\n]+) was discarded due to lack of inventory space\.$",
        RegexOptions.CultureInvariant)]
    private static partial Regex InventoryDiscard();
}

/// <summary>
/// Pairs the two loot paths (the structured LogMessage row and the chat fallback) by the notice itself: visit,
/// item id and quantity (also the source item id for exchanges), within <see cref="TokenMs"/> on the monotonic clock.
/// Whichever path sees a notice first records
/// it and leaves a token; the other path then finds that token and does not record. So the order of the two callbacks
/// does not matter, two identical drops in a row are two records, and a token of one item never hides another item.
/// Each path keeps at most <see cref="MaxTokens"/> tokens. Item ids are compared without the HQ (1,000,000) and
/// collectable (500,000) offsets, since the two paths may carry the id differently. A fallback line whose quantity could
/// not be read (null) pairs with any quantity.
/// </summary>
internal sealed class LootPairing
{
    public const long TokenMs = 3000;
    public const int MaxTokens = 64;

    public enum Route : byte
    {
        Structured = 1,
        Fallback = 2
    }

    private readonly record struct Token(Route Path, Guid Visit, uint Item, uint? Quantity, long AtMs, uint? SourceItem,
        long? Ordinal = null);

    private readonly List<Token> tokens = new();

    public int Count => tokens.Count;

    /// <summary>True when this path should record the notice (the other path has not taken it).</summary>
    public bool Records(Route path, Guid visit, uint itemId, uint? quantity, long monoMs, uint? sourceItem = null) =>
        Records(path, visit, itemId, quantity, monoMs, out _, sourceItem);

    /// <summary>
    /// As <see cref="Records(Route, Guid, uint, uint?, long, uint?)"/>; when the other path already recorded the pickup,
    /// <paramref name="otherOrdinal"/> is the notice ordinal of that record (null when it was not told, see
    /// <see cref="NoteOrdinal"/>), so a late row can find the record the chat line made.
    /// </summary>
    public bool Records(Route path, Guid visit, uint itemId, uint? quantity, long monoMs, out long? otherOrdinal,
        uint? sourceItem = null)
    {
        otherOrdinal = null;
        tokens.RemoveAll(t => monoMs - t.AtMs > TokenMs);
        var item = BaseItem(itemId);
        for (var i = 0; i < tokens.Count; i++)
        {
            var t = tokens[i];
            if (t.Path == path || t.Visit != visit || t.Item != item || t.SourceItem != sourceItem ||
                t.Quantity is { } q && quantity is { } mine && q != mine)
                continue;
            otherOrdinal = t.Ordinal;
            tokens.RemoveAt(i);
            return false;
        }

        if (tokens.Count(t => t.Path == path) >= MaxTokens)
            tokens.RemoveAt(tokens.FindIndex(t => t.Path == path));
        tokens.Add(new Token(path, visit, item, quantity, monoMs, sourceItem));
        return true;
    }

    /// <summary>Tells the pairing which record (notice ordinal) the newest token of this path made.</summary>
    public void NoteOrdinal(Route path, Guid visit, uint itemId, uint? quantity, long ordinal, uint? sourceItem = null)
    {
        var item = BaseItem(itemId);
        var at = tokens.FindLastIndex(t => t.Path == path && t.Visit == visit && t.Item == item && t.Quantity == quantity &&
                                           t.SourceItem == sourceItem && t.Ordinal == null);
        if (at >= 0)
            tokens[at] = tokens[at] with { Ordinal = ordinal };
    }

    public void Clear() => tokens.Clear();

    private static uint BaseItem(uint id) => id % 500_000;
}
