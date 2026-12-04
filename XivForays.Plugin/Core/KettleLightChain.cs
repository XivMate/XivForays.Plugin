using System;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>Safe reads of this process's own memory. A failed read returns false; it never faults. Reads only, never writes.</summary>
internal interface IProcessMemory
{
    bool TryReadPointer(ulong address, out ulong value);
    bool TryReadInt32(ulong address, out int value);
}

/// <summary>The kettle as the game shows it: the "yield" counter (whole kettles filled) and the light bar.</summary>
internal readonly record struct KettleReading(int Yield, int Bar);

/// <summary>Raw chain diagnostics, including any hops read before a failure. Never uploaded.</summary>
internal readonly record struct KettleReadTrace(ulong Director, ulong? Block, int? Yield, int? Bar);

internal enum KettleReadStatus : byte
{
    /// <summary>A plausible reading was made.</summary>
    Ok = 0,

    /// <summary>The chain did not resolve (no Eureka director, null or unreadable hop). Transient; try again next sample.</summary>
    Unreadable = 1,

    /// <summary>The chain resolved but the numbers are impossible. The source switches itself off for the session.</summary>
    OutOfRange = 2
}

/// <summary>
/// Where the kettle numbers live (read-only structs scan, 2026-11-18): the active content director, when it is the Eureka
/// director, holds a pointer at +0x440 to a per-instance block B. The yield is an int32 at B+0x78 and the light bar an
/// int32 at B+0x1D8. B is freed and rebuilt per instance, so the pointer is read again at every sample and B is never kept.
/// Every hop is null-checked and range-checked and every read can fail without side effects.
/// </summary>
internal static class KettleLightChain
{
    public const ulong BlockPointerOffset = 0x440;
    public const ulong YieldOffset = 0x78;
    public const ulong BarOffset = 0x1D8;

    /// <summary>Sanity limits: a bar outside 0 to 120 or a yield outside 0 to 999 means the layout is not what was checked.</summary>
    public const int MaxBar = 120;
    public const int MaxYield = 999;

    /// <summary>
    /// How many bar points make one yield (the rollover size): the bar runs 0 to 100 and the next light carries over into
    /// the next yield. Worked out from 40 rollovers in the maintainer's own light log (job 2336L): with 100 every feeble,
    /// gentle and bright wrap lands inside the range of the same grade measured without a wrap. The bar is held at 100
    /// once the yield reaches <see cref="FullYield"/> (whatever was left over is lost), so a gain that fills the kettle is only a lower bound.
    /// </summary>
    public static readonly int? BarCap = 100;

    /// <summary>A full kettle: yield 9 with the bar held at 100 (9027 "cannot accumulate any more").</summary>
    public const int FullYield = 9;

    /// <summary>User-mode pointer sanity: not null, not in the first 64 KiB, below the 47 bit limit.</summary>
    public static bool PlausiblePointer(ulong p) => p >= 0x10000 && p < 0x0000_8000_0000_0000UL;

    public static bool CanRead(ulong address, int size) => size > 0 && PlausiblePointer(address) &&
        (ulong)(size - 1) < 0x0000_8000_0000_0000UL - address;

    public static bool Plausible(KettleReading r) => r.Bar is >= 0 and <= MaxBar && r.Yield is >= 0 and <= MaxYield;

    /// <summary>Reads yield and bar from the Eureka director at <paramref name="director"/> (0 when there is none).</summary>
    public static KettleReadStatus Try(IProcessMemory memory, ulong director, out KettleReading reading) =>
        Try(memory, director, out reading, out _);

    public static KettleReadStatus Try(IProcessMemory memory, ulong director, out KettleReading reading, out KettleReadTrace trace)
    {
        reading = default;
        trace = new KettleReadTrace(director, null, null, null);
        try
        {
            if (!PlausiblePointer(director) || !CanRead(director + BlockPointerOffset, sizeof(ulong)) ||
                !memory.TryReadPointer(director + BlockPointerOffset, out var block))
                return KettleReadStatus.Unreadable;
            trace = trace with { Block = block };
            if (!PlausiblePointer(block) || !CanRead(block + YieldOffset, sizeof(int)) ||
                !memory.TryReadInt32(block + YieldOffset, out var yield))
                return KettleReadStatus.Unreadable;
            trace = trace with { Yield = yield };
            if (!CanRead(block + BarOffset, sizeof(int)) || !memory.TryReadInt32(block + BarOffset, out var bar))
                return KettleReadStatus.Unreadable;
            trace = trace with { Bar = bar };
            var candidate = new KettleReading(yield, bar);
            if (!Plausible(candidate))
                return KettleReadStatus.OutOfRange;
            reading = candidate;
            return KettleReadStatus.Ok;
        }
        catch (Exception)
        {
            return KettleReadStatus.Unreadable;
        }
    }

    /// <summary>
    /// Light gained between two readings: (yieldAfter - yieldBefore) * cap + barAfter - barBefore. With the yield unchanged
    /// no cap is needed. With a yield change and an unknown cap the answer is null (the raw values still say it).
    /// </summary>
    public static int? Delta(KettleReading? before, KettleReading? after, int? cap)
    {
        if (before is not { } b || after is not { } a)
            return null;
        if (a.Yield == b.Yield)
            return a.Bar - b.Bar;
        return cap is { } c ? (a.Yield - b.Yield) * c + a.Bar - b.Bar : null;
    }

    /// <summary>
    /// The light one gain added between two readings. Exact when the yield rose by whole rollovers and the kettle did not
    /// fill. When the reading after is a full kettle (yield 9, bar held at 100) the true gain may be larger than what
    /// fitted, so only a lower bound is given. A drop (the forge) or a missing reading gives neither.
    /// </summary>
    public static GainAmount Gain(KettleReading? before, KettleReading? after, int? cap)
    {
        var delta = Delta(before, after, cap);
        if (delta is not { } d || before is not { } b || after is not { } a || a.Yield < b.Yield || d < 0)
            return new GainAmount(null, null);
        var full = cap is { } c && a.Yield >= FullYield && a.Bar >= c;
        var wasFull = cap is { } c2 && b.Yield >= FullYield && b.Bar >= c2;
        if (!full || wasFull)
            return new GainAmount(d, null);
        // Reaching yield 9 sets the bar to 100 whatever was left over, so the bar after says nothing: the gain was at least
        // what it took to roll into the last yield (seen: 8/93 to 9/100 on a feeble, 8/41 to 9/100 on a bright).
        return new GainAmount(null, (a.Yield - b.Yield) * cap!.Value - b.Bar);
    }
}

/// <summary>The light a gain added: exact, or at least a number (the kettle filled and the rest was lost), or neither.</summary>
internal readonly record struct GainAmount(int? Amount, int? AtLeast);

/// <summary>
/// Decides whether the offsets may be used on this game build. Development builds can also read a separately marked,
/// unverified build. Release builds allow only verified versions.
/// </summary>
internal static class KettleLightGuard
{
    /// <summary>Game versions the offsets are allowed on. Add a version only after step 11 of docs/KETTLE_LIGHT.md passes on it.</summary>
    public static readonly string[] AllowedVersions = ["2026.11.03.0000.0000", "2026.11.25.0000.0000"];

    public static bool IsUnverified(string? gameVersion)
    {
#if XIVFORAYS_DEV
        return gameVersion == "2026.11.25.0000.0000" && Array.IndexOf(AllowedVersions, gameVersion) < 0;
#else
        return false;
#endif
    }

    /// <summary>Null when the offsets may be read, else the reason they are off.</summary>
    public static string? Reason(string? gameVersion) =>
        !IsUnverified(gameVersion) && (gameVersion is null || Array.IndexOf(AllowedVersions, gameVersion) < 0)
            ? $"game version {gameVersion ?? "unknown"} is not one the kettle offsets were checked on"
            : null;
}
