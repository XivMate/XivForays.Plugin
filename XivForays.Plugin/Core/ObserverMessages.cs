#if XIVFORAYS_DEV
using System;
using System.Collections.Generic;
using System.Globalization;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>
/// Job 2044C, development builds only. Groups the messages the game handles, for the local observer file.
/// A group is one game update: the game handles every message that is waiting in one go, once per update. It is not
/// the server's own bundle, which the game does not keep anywhere this plugin can read safely.
/// </summary>
internal static class ObserverGroup
{
    private static int thread;
    private static long group, message, last;

    public static long Current => group;
    public static long Message => message;

    /// <summary>Called once per game update on the game thread. Only counts.</summary>
    public static void NextUpdate()
    {
        thread = Environment.CurrentManagedThreadId;
        group++;
    }

    /// <summary>Marks a message as being handled. Returns the one that was being handled before, for <see cref="End"/>.</summary>
    public static long Begin(out long number)
    {
        var outer = message;
        message = number = ++last;
        return outer;
    }

    public static void End(long outer) => message = outer;

    /// <summary>msg=0 means the line was not written while a server message was being handled.</summary>
    public static string Suffix() => group == 0 || Environment.CurrentManagedThreadId != thread
        ? "" : string.Create(CultureInfo.InvariantCulture, $" msg={message} grp={group}");

    internal static void Reset() => (thread, group, message, last) = (0, 0, 0, 0);
}

/// <summary>Which messages may have their content written. Everything else is written as type and size only.</summary>
internal static class ObserverPrivacy
{
    /// <summary>The game version the list below was read from. On any other version no content is written at all.</summary>
    public const string GameVersion = "2026.11.25.0000.0000";

    // Read from the game's message dispatcher (version above): player, NPC, object and treasure spawns; social, party,
    // invite, spectator, market, inspect, search and chat messages; every handler that builds or prints text; and every
    // message the server scrambles, because a name inside one could not be recognised.
    private static readonly HashSet<ushort> Withheld =
    [
        101, 105, 107, 108, 111, 120, 126, 128, 138, 141, 146, 160, 178, 193, 209, 217, 219, 224, 225, 231, 252, 286, 292,
        293, 295, 300, 301, 318, 321, 328, 339, 345, 349, 351, 354, 355, 360, 362, 363, 368, 373, 400, 402, 415, 431, 434,
        437, 445, 457, 458, 461, 470, 481, 495, 500, 504, 538, 547, 568, 580, 593, 598, 603, 607, 612, 616, 617, 625, 627,
        638, 641, 673, 675, 680, 682, 693, 695, 696, 700, 705, 727, 739, 756, 757, 758, 766, 778, 788, 804, 806, 810, 811,
        812, 817, 836, 842, 843, 847, 856, 858, 862, 863, 872, 875, 892, 897, 899, 906, 907, 915, 916, 925, 929, 933, 940,
        947, 965, 966, 976, 981, 983, 986, 994, 995, 997
    ];

    public static bool MayKeep(ushort opcode, string? gameVersion) =>
        gameVersion == GameVersion && !Withheld.Contains(opcode);

    /// <summary>
    /// True when the bytes hold something that could be read as a name or chat: five or more bytes in a row of letters,
    /// spaces, hyphens and apostrophes with four letters among them. Accented and Asian letters count.
    /// The shortest player name (two and two letters) is five bytes long.
    /// </summary>
    public static bool HasText(ReadOnlySpan<byte> bytes)
    {
        var run = 0;
        var letters = 0;
        for (var i = 0; i < bytes.Length;)
        {
            var b = bytes[i];
            var width = 0;
            if (char.IsAsciiLetter((char)b))
            {
                letters++;
                width = 1;
            }
            else if (b is (byte)' ' or (byte)'-' or (byte)'\'' or (byte)'.')
                width = 1;
            else if (b is >= 0xC3 and <= 0xF4)
            {
                var length = b < 0xE0 ? 2 : b < 0xF0 ? 3 : 4;
                if (i + length <= bytes.Length && Follows(bytes.Slice(i + 1, length - 1)))
                {
                    letters += 2;
                    width = length;
                }
            }

            if (width == 0)
            {
                run = letters = 0;
                i++;
                continue;
            }
            run += width;
            i += width;
            if (run >= 5 && letters >= 4)
                return true;
        }
        return false;
    }

    private static bool Follows(ReadOnlySpan<byte> bytes)
    {
        foreach (var b in bytes)
            if ((b & 0xC0) != 0x80)
                return false;
        return true;
    }
}

/// <summary>How long a message is. The game's dispatcher is given only an address, so the length needs a proof.</summary>
internal static class ObserverSize
{
    /// <summary>The 16 byte header and the smallest body the server sends.</summary>
    public const int Smallest = 24;
    /// <summary>How far in front of the message its owner is looked for.</summary>
    public const int LookBack = 512;
    private const int Largest = 0x10000;

    // How many bytes, header included, the game itself reads of each type. Worked out by running the game's dispatcher
    // (version ObserverPrivacy.GameVersion) on an empty message. A lower bound, so never past the end of the message.
    private static readonly Dictionary<ushort, int> ReadByGame = new()
    {
        [113] = 25, [123] = 40, [130] = 32, [137] = 132, [139] = 48, [147] = 32, [153] = 50, [156] = 656, [157] = 756,
        [175] = 146, [182] = 400, [183] = 31, [185] = 48, [190] = 25, [192] = 28, [195] = 25, [197] = 96, [201] = 41,
        [202] = 152, [208] = 32, [222] = 176, [230] = 26, [236] = 400, [245] = 32, [256] = 36, [257] = 46, [259] = 68,
        [274] = 40, [277] = 56, [278] = 28, [284] = 1116, [285] = 1462, [296] = 242, [299] = 32, [302] = 41,
        [338] = 36, [341] = 33, [342] = 32, [344] = 28, [348] = 41, [350] = 88, [361] = 25, [364] = 74, [377] = 50,
        [380] = 40, [381] = 152, [384] = 48, [391] = 817, [395] = 25, [398] = 25, [410] = 31, [417] = 44, [436] = 41,
        [438] = 26, [439] = 160, [441] = 32, [452] = 112, [455] = 80, [475] = 94, [477] = 36, [487] = 144, [488] = 32,
        [489] = 28, [494] = 28, [507] = 40, [512] = 100, [519] = 217, [520] = 62, [532] = 28, [534] = 36, [536] = 33,
        [548] = 112, [557] = 36, [558] = 41, [563] = 29, [567] = 276, [570] = 41, [573] = 64, [577] = 168, [579] = 41,
        [585] = 831, [597] = 72, [608] = 28, [614] = 28, [634] = 176, [639] = 48, [650] = 27, [661] = 40, [670] = 68,
        [685] = 248, [687] = 28, [697] = 852, [703] = 30, [704] = 32, [706] = 25, [708] = 25, [709] = 56, [711] = 82,
        [716] = 28, [719] = 380, [729] = 56, [731] = 96, [732] = 400, [735] = 852, [738] = 25, [740] = 28,
        [745] = 1171, [747] = 51, [748] = 852, [752] = 80, [753] = 76, [761] = 34, [763] = 36, [768] = 530, [771] = 36,
        [774] = 41, [781] = 50, [784] = 28, [786] = 28, [789] = 45, [793] = 50, [797] = 40, [816] = 4038, [824] = 433,
        [827] = 116, [832] = 713, [846] = 52, [850] = 25, [854] = 100, [855] = 32, [880] = 67, [881] = 28, [885] = 628,
        [888] = 25, [896] = 36, [898] = 76, [903] = 536, [913] = 48, [919] = 77, [921] = 562, [926] = 660, [939] = 36,
        [946] = 47, [948] = 41, [957] = 120, [958] = 36, [960] = 526, [963] = 42, [968] = 482, [988] = 32, [996] = 41
    };

    public static int Safe(ushort opcode) => ReadByGame.GetValueOrDefault(opcode, Smallest);

    /// <summary>
    /// The length from the game's own record of this message, when that record stands just in front of it. The record is
    /// believed only when it points at this very message, names this target and gives a sane length. Otherwise -1.
    /// Layout: +0x20 source, +0x24 target, +0x30 length, +0x38 address of the message.
    /// </summary>
    public static int FromOwner(ReadOnlySpan<byte> before, nint message, uint target, ushort opcode)
    {
        for (var at = 0x38; at + 8 <= before.Length; at += 8)
        {
            if (BitConverter.ToInt64(before[at..]) != message)
                continue;
            var owner = before[(at - 0x38)..];
            var length = BitConverter.ToUInt64(owner[0x30..]);
            if (BitConverter.ToUInt32(owner[0x24..]) == target && length >= (ulong)Safe(opcode) && length <= Largest)
                return (int)length;
        }
        return -1;
    }
}

/// <summary>
/// The last second of messages in fixed memory. A trigger writes that second out and keeps writing for one more.
/// Used on the game thread only. Takes no memory after it is made.
/// </summary>
internal sealed class ObserverMessages(Action<string> write, long byteCap = ObserverMessages.SessionCap)
{
    public const int Slots = 8192;
    public const int PoolBytes = 8 * 1024 * 1024;
    public const int ContentCap = 4096;
    public const long WindowUs = 1_000_000;
    /// <summary>Characters of raw messages per plugin load. The 40-kill test needs well under a tenth of this.</summary>
    public const long SessionCap = 1_500_000_000;

    internal enum Content : byte { Kept, NotAllowed, Text, Unreadable }

    private struct Slot
    {
        public long Message, Group, After, Tick, Wall;
        public int Thread, Size, Offset, Length;
        public uint Target;
        public ushort Opcode;
        public Content Content;
        public bool Written;
    }

    private readonly Slot[] slots = new Slot[Slots];
    private readonly byte[] pool = new byte[PoolBytes];
    private long added, written, lost;
    private int poolNext;
    private long writeUntil = long.MinValue;

    public long Written => written;
    /// <summary>Messages of a wanted second that had already left the ring. Zero unless a second is extremely busy.</summary>
    public long Lost => lost;
    public long Characters { get; private set; }
    public bool Full { get; private set; }

    public void Add(long message, long group, long after, long tick, long wall, int thread, uint target, ushort opcode,
        int size, Content content, ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length > ContentCap)
            bytes = bytes[..ContentCap];
        ref var slot = ref slots[added % Slots];
        if (added >= Slots && !slot.Written && slot.Tick >= tick - WindowUs)
            lost++;
        if (poolNext + bytes.Length > PoolBytes)
            poolNext = 0;
        bytes.CopyTo(pool.AsSpan(poolNext));
        slot = new Slot
        {
            Message = message, Group = group, After = after, Tick = tick, Wall = wall, Thread = thread, Target = target,
            Opcode = opcode, Size = size, Content = content, Offset = poolNext, Length = bytes.Length
        };
        poolNext += bytes.Length;
        added++;
        if (tick <= writeUntil)
            Write(ref slot);
    }

    public void Trigger(long tick)
    {
        for (var i = Math.Max(0, added - Slots); i < added; i++)
        {
            ref var slot = ref slots[i % Slots];
            if (!slot.Written && slot.Tick >= tick - WindowUs)
                Write(ref slot);
        }
        writeUntil = Math.Max(writeUntil, tick + WindowUs);
    }

    public void Clear()
    {
        added = 0;
        poolNext = 0;
        writeUntil = long.MinValue;
    }

    private void Write(ref Slot slot)
    {
        slot.Written = true;
        if (Full)
            return;
        var line = Format(slot, pool.AsSpan(slot.Offset, slot.Length));
        if (Characters + line.Length > byteCap)
        {
            Full = true;
            return;
        }
        Characters += line.Length;
        written++;
        write(line);
    }

    private static string Format(in Slot s, ReadOnlySpan<byte> bytes)
    {
        var size = s.Size < 0 ? "-" : s.Size.ToString(CultureInfo.InvariantCulture);
        var content = s.Content switch
        {
            Content.Kept => bytes.IsEmpty ? "-" : Convert.ToHexString(bytes),
            Content.NotAllowed => "withheld:type",
            Content.Text => "withheld:text",
            _ => "unreadable"
        };
        // This line has no seq of its own, so the numbers of the other lines and of uploads stay as they were.
        return string.Create(CultureInfo.InvariantCulture,
            $"after={s.After} tick={s.Tick} wall={s.Wall} hook=msg th={s.Thread} tgt={s.Target} op={s.Opcode} size={size} msg={s.Message} grp={s.Group} raw={content}");
    }
}
#endif
