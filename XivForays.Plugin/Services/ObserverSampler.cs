#if XIVFORAYS_DEV
using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Game.Chat;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Game.Text;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Gathering;

namespace XivMate.DataGathering.Forays.Dalamud.Services;

// Read game state only from the existing framework update and framework-thread notice handlers.
internal sealed class ObserverSampler(IObjectTable objects, IPartyList party)
{
    private const int PollMs = 100;
    private readonly ObserverPartyIndex indices = new();
    private readonly ObserverThrottle throttle = new();
    private readonly ObserverObjectDiff diff = new();
    private readonly List<ObserverAlias> aliases = new();
    private readonly HashSet<int> knockedOut = new();
    private readonly HashSet<int> currentKnockouts = new();
    private Action<ObserverObject, bool>? objectEdge;
    private Action<ObserverObject, ObserverObject>? hpEdge;
    private long nextPoll;
    private Guid? visit;
    private ulong targetId;
    private ulong safeTargetId;

    public unsafe void Update(Guid? scope)
    {
        if (visit != scope)
        {
            visit = scope;
            diff.Clear();
            indices.Clear();
            knockedOut.Clear();
            currentKnockouts.Clear();
            throttle.Clear();
            nextPoll = 0;
            targetId = safeTargetId = 0;
        }
        if (scope == null || objects.LocalPlayer is not { } player)
            return;

        var target = player.TargetObjectId;
        if (target != targetId)
        {
            var safe = NonPlayerId(player.TargetObject);
            ObserverLog.Write(ObserverLine.Target(ObserverSeq.Event(), safeTargetId, safe));
            targetId = target;
            safeTargetId = safe;
        }

        var now = Environment.TickCount64;
        if (now < nextPoll)
            return;
        nextPoll = now + PollMs;

        // IObjectTable.Length is the fixed slot count. Reuse both tables and emit only visibility edges.
        for (var i = 0; i < objects.Length; i++)
        {
            if (objects[i] is not { } obj || obj.GameObjectId == 0 ||
                obj.ObjectKind is not (ObjectKind.BattleNpc or ObjectKind.Treasure or ObjectKind.EventObj))
                continue;
            var position = obj.Position;
            var npc = obj as IBattleNpc;
            diff.Add(new ObserverObject(obj.GameObjectId, obj.BaseId, (byte)obj.ObjectKind, npc?.NameId,
                position.X, position.Y, position.Z, npc?.Level, npc?.CurrentHp,
                npc == null || npc.Address == 0 ? null : ((BattleChara*)npc.Address)->CombatTagType));
        }
        diff.Finish(objectEdge ??= RecordObjectEdge, hpEdge ??= RecordHpEdge);

        CheckKOs(player);
        if (party.Length > 0)
            Snapshot(ObserverTrigger.Periodic);
    }

    private static void RecordObjectEdge(ObserverObject obj, bool appeared) =>
        ObserverLog.Write(ObserverLine.Object(ObserverSeq.Event(), obj, appeared));

    private static void RecordHpEdge(ObserverObject before, ObserverObject after) =>
        ObserverLog.Write(ObserverLine.HpTransition(ObserverSeq.Event(), before, after));

    private void CheckKOs(IPlayerCharacter player)
    {
        if (player.MaxHp != 0 && player.CurrentHp == 0)
            currentKnockouts.Add(0);
        foreach (var member in party)
            if (member.GameObject is IPlayerCharacter pc && pc.GameObjectId != player.GameObjectId &&
                member.MaxHP != 0 && member.CurrentHP == 0 && indices.Get((ulong)member.ContentId) is { } index)
                currentKnockouts.Add(index);
        foreach (var index in currentKnockouts)
            if (!knockedOut.Contains(index))
                Snapshot(index == 0 ? ObserverTrigger.OwnKo : ObserverTrigger.PartyKo);
        knockedOut.Clear();
        knockedOut.UnionWith(currentKnockouts);
        currentKnockouts.Clear();
    }

    public void Snapshot(ObserverTrigger trigger)
    {
        if (!ObserverLog.Recording || !throttle.Take(trigger, Environment.TickCount64) ||
            objects.LocalPlayer is not { } player)
            return;

        var snapshot = ObserverSeq.Event();
        var origin = player.Position;
        WriteParty(snapshot, trigger, 0, player.ClassJob.RowId, player.Level, player, origin, player.CurrentHp, player.MaxHp);
        foreach (var member in party)
        {
            var loaded = member.GameObject;
            if (loaded?.GameObjectId == player.GameObjectId ||
                string.Equals(member.Name.TextValue, player.Name.TextValue, StringComparison.Ordinal)
                    && member.World.RowId == player.HomeWorld.RowId ||
                indices.Get((ulong)member.ContentId) is not { } index)
                continue;
            WriteParty(ObserverSeq.Event(), trigger, index, member.ClassJob.RowId, member.Level, loaded,
                origin, member.CurrentHP, member.MaxHP, snapshot.Sequence);
        }
    }

    private static void WriteParty(ObserverEvent entry, ObserverTrigger trigger, int index, uint job, int level,
        IGameObject? member, Vector3 origin, uint hp, uint maxHp, long? snapshot = null)
    {
        var position = member?.Position;
        ObserverLog.Write(ObserverLine.Party(entry, trigger, index, job, level, position?.X, position?.Y, position?.Z,
            position is { } point ? Vector3.Distance(origin, point) : null,
            maxHp > 0 ? Math.Clamp(100f * hp / maxHp, 0f, 100f) : null,
            member == null ? null : NonPlayerId(member.TargetObject), snapshot ?? entry.Sequence));
    }

    private static ulong NonPlayerId(IGameObject? obj) =>
        obj is { ObjectKind: not ObjectKind.Pc } ? obj.GameObjectId : 0;

    public static void LogMessage(ILogMessage message)
    {
        if (message != null)
            NoticeGate.Log(message.LogMessageId, message, ReadLogMessage);
    }

    private static void ReadLogMessage(ILogMessage message, uint row)
    {
        var parameters = new int?[message.ParameterCount];
        for (var i = 0; i < parameters.Length; i++)
            if (message.TryGetIntParameter(i, out var value))
                parameters[i] = value;
        var nameId = row == LogNotices.DefeatRow && message.TargetEntity is { IsPlayer: false } target
            ? LogNotices.EnemyNameId(target.ObjStrId) : null;
        ObserverLog.Write(ObserverLine.LogMessage(ObserverSeq.Event(), row, parameters, nameId));
    }

    public void Chat(IHandleableChatMessage chat, IPlayerCharacter player)
    {
        if (chat != null)
            NoticeGate.Observe((XivChatType)chat.LogKind, chat, (message, kind) => ReadChat(message, kind, player));
    }

    private void ReadChat(IHandleableChatMessage chat, XivChatType kind, IPlayerCharacter player)
    {
        var original = chat.OriginalMessage;
        uint? item = null;
        string text;
        byte signal = 0;
        try
        {
            // Every display form of a name (Log Window "Name Display Type", job 1432L), full name first.
            foreach (var form in OwnNameLoot.NameForms(player.Name.TextValue))
                aliases.Add(new ObserverAlias(form, "<player>"));
            foreach (var member in party)
                if (indices.Get((ulong)member.ContentId) is { } index)
                    foreach (var form in OwnNameLoot.NameForms(member.Name.TextValue))
                        aliases.Add(new ObserverAlias(form, $"<party:{index}>"));
            foreach (var obj in objects)
                if (obj is IPlayerCharacter other)
                    aliases.Add(new ObserverAlias(other.Name.TextValue, "<other>"));
            foreach (var payload in SeString.Parse(original.Data.Span).Payloads)
            {
                if (payload is PlayerPayload linked)
                    aliases.Add(new ObserverAlias(linked.PlayerName, "<other>"));
                else if (payload is ItemPayload link && link.ItemId != 0)
                    item = item == null || item == link.ItemId ? link.ItemId : 0;
            }
            var originalText = original.ExtractText();
            text = ObserverChat.Sanitize(originalText, aliases);
            signal = kind switch
            {
                XivChatType.LootNotice when EnglishNotices.IsLoot(originalText) => 1,
                XivChatType.SystemError when EnglishNotices.IsSelfDefeat(originalText) => 3,
                XivChatType.Progress when text.StartsWith("You gain ", StringComparison.Ordinal) => 4,
                _ => 0
            };
        }
        finally
        {
            aliases.Clear();
        }
        ObserverLog.Write(ObserverLine.Chat(ObserverSeq.Event(), (int)kind, text, item is > 0 ? item : null, signal));
        if (kind == XivChatType.LootNotice)
            Snapshot(ObserverTrigger.Loot);
        else if (signal == 4)
            Snapshot(ObserverTrigger.Exp);
    }
}
#endif
