using System;
using Dalamud.Game.Text;
using XivMate.DataGathering.Forays.Dalamud.Core;

namespace XivMate.DataGathering.Forays.Dalamud.Gathering;

// Only metadata crosses this boundary until a handler is admitted.
internal static class NoticeGate
{
    // LogMessage rows are game system templates. Unlisted rows supply integer parameters only.
    public static void Log<T>(uint row, T message, Action<T, uint> read) => read(message, row);

    public static void Game<T>(XivChatType kind, T chat, Action<T, XivChatType> read)
    {
#if XIVFORAYS_DEV
        if (Observed(kind))
#else
        if (kind is XivChatType.SystemMessage or XivChatType.SystemError or XivChatType.LootNotice)
#endif
            read(chat, kind);
    }

    public static void Quest<T>(XivChatType kind, T chat, Action<T, QuestDialogueChannel> read)
    {
        if (kind == XivChatType.NPCDialogue)
            read(chat, QuestDialogueChannel.NpcDialogue);
        else if (kind == XivChatType.NPCDialogueAnnouncements)
            read(chat, QuestDialogueChannel.NpcAnnouncement);
    }

#if XIVFORAYS_DEV
    public static bool Observed(XivChatType kind) =>
        kind is XivChatType.SystemMessage or XivChatType.SystemError or XivChatType.GatheringSystemMessage or
            XivChatType.ErrorMessage or XivChatType.LootNotice or XivChatType.LootRoll or XivChatType.Progress or
            XivChatType.NPCDialogue or XivChatType.NPCDialogueAnnouncements;

    public static void Observe<T>(XivChatType kind, T chat, Action<T, XivChatType> read)
    {
        if (Observed(kind))
            read(chat, kind);
    }
#endif
}
