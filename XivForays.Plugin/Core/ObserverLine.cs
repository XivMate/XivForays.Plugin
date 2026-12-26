#if XIVFORAYS_DEV
using System;
using System.Globalization;
using System.Text;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

internal readonly record struct ObserverEvent(long Sequence, long TickUs, long WallMs, int Thread)
{
    public static ObserverEvent Now(long sequence) =>
        new(sequence, ObserverSeq.TickUs(), DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            Environment.CurrentManagedThreadId);
}

internal readonly record struct ObserverEffect(byte Type, uint Value)
{
    /// <summary>Added to the type of damage and heals that come back to the one who acted, so that no reader takes them for the target's.</summary>
    public const byte Back = 128;

    /// <summary>One effect as the game sent it. Damage (3, 5, 6) and heals (4) with their whole amount, the rest with its raw value.</summary>
    public static ObserverEffect Read(byte type, ushort value, byte param3, byte param4) => type is < 3 or > 6
        ? new(type, value)
        : new(FightBook.ComesBack(param4) ? (byte)(type + Back) : type,
            FightBook.Amount(type, value, param3, param4) + FightBook.Healing(type, value, param3, param4));
}

internal readonly record struct ObserverInventory(uint Context, ushort Container, ushort Slot, uint Item, uint Quantity,
    byte Flags, ushort Condition, ushort SpiritbondOrCollectability, uint Glamour);

internal static class ObserverLine
{
    public const int TargetCap = 32;
    public const int EffectCap = 8;
    public const int TreasureItemCap = 16;
    public const int SceneDataCap = 32;
    private static readonly CultureInfo Format = CultureInfo.InvariantCulture;

    public static string Header(string version, DateTimeOffset utc, long? session = null) =>
        session is { } id ? string.Create(Format, $"# observer v2 build={version} utc={utc.UtcDateTime:O} session={id}") :
        string.Create(Format, $"# observer v1 build={version} utc={utc.UtcDateTime:O}");

    private static StringBuilder Start(ObserverEvent e, string hook) =>
        new StringBuilder(160).Append(Format, $"seq={e.Sequence} tick={e.TickUs} wall={e.WallMs} hook={hook} th={e.Thread}");

    public static string ActorControl(ObserverEvent e, uint entity, uint category, uint a1, uint a2, uint a3, uint a4,
        uint a5, uint a6, uint a7, uint a8, ulong target, bool recorded) =>
        string.Create(Format, $"seq={e.Sequence} tick={e.TickUs} wall={e.WallMs} hook=ac th={e.Thread} ent={entity} cat={category} a1={a1} a2={a2} a3={a3} a4={a4} a5={a5} a6={a6} a7={a7} a8={a8} tgt={target} rec={(recorded ? 1 : 0)}");

    public static string Action(ObserverEvent e, uint source, uint? action, int? count, uint? globalSequence,
        ushort? sourceSequence, ReadOnlySpan<ulong> targets, ReadOnlySpan<ObserverEffect> effects, int effectsPerTarget)
    {
        var line = Start(e, "fx").Append(Format, $" src={source}");
        Number(line, "action", action);
        Number(line, "n", count);
        Number(line, "global", globalSequence);
        Number(line, "sourceSeq", sourceSequence);
        var loggedTargets = Math.Min(Math.Min(count ?? 0, TargetCap), targets.Length);
        var loggedEffects = Math.Min(effectsPerTarget, EffectCap);
        for (var i = 0; i < loggedTargets; i++)
        {
            line.Append(Format, $" t{i}={targets[i]} e{i}=");
            var start = i * effectsPerTarget;
            var length = Math.Min(loggedEffects, effects.Length - start);
            if (length <= 0)
                line.Append('-');
            for (var j = 0; j < length; j++)
            {
                if (j > 0)
                    line.Append(',');
                var effect = effects[start + j];
                line.Append(Format, $"{effect.Type}:{effect.Value}");
            }
        }
        if (count > TargetCap || effectsPerTarget > EffectCap)
            line.Append(" trunc=1");
        return line.ToString();
    }

    public static string Inventory(ObserverEvent e, bool update, ObserverInventory? item,
        ReadOnlySpan<ushort> materia, ReadOnlySpan<byte> grades, ReadOnlySpan<byte> stains)
    {
        var line = Start(e, update ? "invu" : "inv");
        Number(line, "context", item?.Context);
        Number(line, "container", item?.Container);
        Number(line, "slot", item?.Slot);
        Number(line, "item", item?.Item);
        Number(line, "qty", item?.Quantity);
        Number(line, "flags", item?.Flags);
        Number(line, "condition", item?.Condition);
        Number(line, "bondOrCollectability", item?.SpiritbondOrCollectability);
        Number(line, "glamour", item?.Glamour);
        Numbers(line, "materia", materia, 5);
        Numbers(line, "grades", grades, 5);
        Numbers(line, "stains", stains, 2);
        return line.ToString();
    }

    public static string Npc(ObserverEvent e, uint entity, uint? baseId, uint? nameId, uint? owner, byte? level,
        uint? hp, uint? maxHp, ushort? fate, uint? layout)
    {
        var line = Start(e, "npc").Append(Format, $" ent={entity}");
        Number(line, "base", baseId);
        Number(line, "nameId", nameId);
        Number(line, "owner", owner);
        Number(line, "level", level);
        Number(line, "hp", hp);
        Number(line, "maxHp", maxHp);
        Number(line, "fate", fate);
        Number(line, "layout", layout);
        return line.ToString();
    }

    public static string Treasure(ObserverEvent e, uint entity, uint? baseId, uint? eventId, uint? layout,
        byte? kind, byte? state, byte? visibility, byte? targetable, byte? count, ReadOnlySpan<uint> items)
    {
        var line = Start(e, "trs").Append(Format, $" ent={entity}");
        Number(line, "base", baseId);
        Number(line, "event", eventId);
        Number(line, "layout", layout);
        Number(line, "coffer", kind);
        Number(line, "state", state);
        Number(line, "visibility", visibility);
        Number(line, "targetable", targetable);
        Number(line, "n", count);
        Numbers(line, "items", items, TreasureItemCap);
        if (count > TreasureItemCap)
            line.Append(" trunc=1");
        return line.ToString();
    }

    public static string EventPlay(ObserverEvent e, ulong actor, uint eventId, short scene, ulong flags, byte count,
        ReadOnlySpan<uint> data)
    {
        var line = Start(e, "evp").Append(Format, $" actor={actor} event={eventId} scene={scene} flags={flags} n={count}");
        Numbers(line, "params", data, SceneDataCap);
        if (count > SceneDataCap)
            line.Append(" trunc=1");
        return line.ToString();
    }

    public static string Packet(ObserverEvent e, ushort opcode, uint size, uint sequence) =>
        string.Create(Format, $"seq={e.Sequence} tick={e.TickUs} wall={e.WallMs} hook=pkt th={e.Thread} opcode={opcode} size={size} sequence={sequence}");

    public static string LogMessage(ObserverEvent e, uint row, ReadOnlySpan<int?> values, uint? enemyName)
    {
        var line = Start(e, "lm").Append(Format, $" row={row}");
        if (enemyName != null)
            Number(line, "nameId", enemyName);
        line.Append(" p=");
        if (values.IsEmpty)
            line.Append('-');
        for (var i = 0; i < values.Length; i++)
        {
            if (i != 0)
                line.Append(',');
            if (values[i] is { } value)
                line.Append(Format, $"{value}");
            else
                line.Append('-');
        }
        return line.ToString();
    }

    public static string Chat(ObserverEvent e, int type, string safeText, uint? item = null, byte? signal = null)
    {
        var line = Start(e, "chat").Append(Format, $" type={type}");
        if (item.HasValue)
            Number(line, "item", item);
        if (signal.HasValue)
            Number(line, "signal", signal);
        line.Append(" text=");
        foreach (var ch in safeText)
        {
            if (ch == '\\')
                line.Append(@"\\");
            else if (char.IsControl(ch) || ch is '\u2028' or '\u2029')
                line.Append(Format, $"\\u{(int)ch:x4}");
            else
                line.Append(ch);
        }
        return line.ToString();
    }

    public static string Party(ObserverEvent e, ObserverTrigger trigger, int index, uint job, int level,
        float? x, float? y, float? z, float? distance, float? hp, ulong? target, long snapshot)
    {
        var line = Start(e, "party").Append(Format,
            $" trigger={(int)trigger} snapshot={snapshot} index={index} job={job} level={level} loaded={(x.HasValue ? 1 : 0)}");
        Number(line, "x", x);
        Number(line, "y", y);
        Number(line, "z", z);
        Number(line, "dist", distance);
        Number(line, "hpPct", hp);
        Number(line, "target", target);
        return line.ToString();
    }

    public static string Object(ObserverEvent e, ObserverObject obj, bool appeared)
    {
        var line = Start(e, "obj").Append(Format,
            $" present={(appeared ? 1 : 0)} id={obj.Id} base={obj.Base} type={obj.Kind} x={obj.X} y={obj.Y} z={obj.Z}");
        Number(line, "nameId", obj.NameId);
        Number(line, "level", obj.Level);
        Number(line, "hp", obj.Hp);
        return line.ToString();
    }

    public static string Target(ObserverEvent e, ulong previous, ulong current) =>
        Start(e, "tgt").Append(Format, $" old={previous} new={current}").ToString();

    public static string Gap(ObserverEvent e, string probe, string reason) =>
        Start(e, "gap").Append(Format, $" probe={probe} reason={reason}").ToString();

    public static string Record(ObserverEvent e, int kind, string? source = null, uint? row = null,
        uint? gameId = null, long? quantity = null, Guid? enemyTrack = null, ReadOnlySpan<int> parameters = default,
        uint? chain = null, byte? expLinkMethod = null, int? expLinkCandidates = null, long? observed = null,
        ulong? objectId = null, uint? fate = null, byte? treasureKind = null, byte? chainEvent = null,
        int[][]? items = null, byte? defeatBy = null, uint? nameId = null, long? ordinal = null,
        uint? actualLevel = null, uint? effectiveLevel = null, bool? synced = null, Models.Observation? details = null,
        bool unverified = false, KettleReadTrace? kettle = null)
    {
        var line = Start(e, "rec").Append(Format, $" kind={kind}");
        if (source != null)
            line.Append(Format, $" src={source}");
        if (row.HasValue || source is "logmessage" or "chat")
            Number(line, "row", row);
        if (gameId.HasValue)
            Number(line, "game", gameId);
        if (quantity.HasValue)
            Number(line, "qty", quantity);
        if (enemyTrack is { } track)
            line.Append(Format, $" track={track:N}");
        if (chain.HasValue)
            Number(line, "chain", chain);
        if (!parameters.IsEmpty)
            Numbers(line, "params", parameters, 32);
        if (expLinkMethod.HasValue)
            Number(line, "expLinkMethod", expLinkMethod);
        if (expLinkCandidates.HasValue)
            Number(line, "expLinkCandidates", expLinkCandidates);
        if (observed.HasValue)
            Number(line, "observed", observed);
        if (objectId.HasValue)
            Number(line, "object", objectId);
        if (fate.HasValue)
            Number(line, "fate", fate);
        if (treasureKind.HasValue)
            Number(line, "treasureKind", treasureKind);
        if (chainEvent.HasValue)
            Number(line, "chainEvent", chainEvent);
        if (items != null)
        {
            var first = true;
            foreach (var item in items)
            {
                if (item.Length < 2)
                    continue;
                line.Append(first ? " items=" : ",").Append(Format, $"{item[0]}:{item[1]}");
                first = false;
            }
        }
        if (defeatBy.HasValue)
            Number(line, "by", defeatBy);
        if (nameId.HasValue)
            Number(line, "nameId", nameId);
        if (ordinal.HasValue)
            Number(line, "ordinal", ordinal);
        actualLevel ??= details?.PlayerElementalLevel;
        effectiveLevel ??= details?.PlayerEffectiveElementalLevel;
        synced ??= details?.PlayerElementalSynced;
        if (actualLevel.HasValue)
            Number(line, "actualLevel", actualLevel);
        if (effectiveLevel.HasValue)
            Number(line, "effectiveLevel", effectiveLevel);
        if (synced.HasValue)
            Number(line, "synced", (int?)(synced.Value ? 1 : 0));
        if (details?.BurstUnsynced == true)
            Number(line, "unsync", (int?)1);
        if (details?.ObserverResolveAttempts is { } attempts)
            line.Append(Format, $" resolveAttempts={attempts} resolveMs={details.ObserverResolveMs}");
        if (details?.EnemyMatch is { } match)
            line.Append(Format, $" enemyMatch={match} enemyCandidates={details.EnemyCandidates ?? 0}");
        if (details?.ObserverBaseId is { } baseId)
            line.Append(Format, $" baseId={baseId}");
        if (details?.ObserverClaim is { } claim)
            line.Append(Format, $" claim={claim}");
        if (details?.DefeatTrackId is { } defeat)
            line.Append(Format, $" defeatTrackId={defeat:N}");
        if (details?.DefeatBy is { } by)
            line.Append(Format, $" defeatBy={by}");
        if (details?.PartySize is { } partySize)
            line.Append(Format, $" partySize={partySize}");
        if (details?.KillerInParty is { } killerInParty)
            line.Append(Format, $" killerInParty={killerInParty}");
        if (details?.LinkKind is { } linkKind)
            line.Append(Format, $" linkKind={linkKind}");
        if (details?.DropAnswer is { } dropAnswer)
            line.Append(Format, $" dropAnswer={dropAnswer}");
        if (details?.DefeatAgeMs is { } age)
            line.Append(Format, $" defeatAgeMs={age}");
        if (unverified)
        {
            Number(line, "director", kettle?.Director);
            Number(line, "block", kettle?.Block);
            Number(line, "yield", kettle?.Yield);
            Number(line, "bar", kettle?.Bar);
            line.Append(" unverified=1");
        }
        if (details?.CaptureSeq is { } captureSeq)
            line.Append(Format, $" capSeq={captureSeq}");
        return line.ToString();
    }

    public static string HpTransition(ObserverEvent e, ObserverObject before, ObserverObject after) =>
        Start(e, "rec").Append(Format, $" kind=13 src=hp object={after.Id} nameId={after.NameId} baseId={after.Base} hpBefore={before.Hp} hpAfter={after.Hp} claim={after.Claim}").ToString();

    private static void Number<T>(StringBuilder line, string key, T? value) where T : struct, ISpanFormattable
    {
        line.Append(' ').Append(key).Append('=');
        if (value is { } number)
            line.Append(Format, $"{number}");
        else
            line.Append('-');
    }

    private static void Numbers<T>(StringBuilder line, string key, ReadOnlySpan<T> values, int cap)
        where T : struct, ISpanFormattable
    {
        line.Append(' ').Append(key).Append('=');
        if (values.IsEmpty)
            line.Append('-');
        for (var i = 0; i < Math.Min(values.Length, cap); i++)
        {
            if (i > 0)
                line.Append(',');
            line.Append(Format, $"{values[i]}");
        }
    }
}
#endif
