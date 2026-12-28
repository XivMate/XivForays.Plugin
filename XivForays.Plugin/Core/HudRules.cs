using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

/// <summary>
/// One set of signs, the same in the game and on the map (docs/SIGNS.md). A ring means "go and get this". Without a ring it is
/// something we know. What is finished has no sign.
/// </summary>
internal enum HudSign : byte
{
    None,

    // With a ring.
    Place,
    Weakness,
    Drops,
    Respawn,
    Asked,

    // Without one.
    Fire,
    Ice,
    Lightning,
    Wind,
    Back,
    Night,
    Day,
    Weather,

    /// <summary>For three seconds when something got finished.</summary>
    Done
}

/// <summary>The six elements of the game and the ids of its own icons for them.</summary>
internal static class HudElements
{
    public static readonly (string Name, uint Icon)[] All =
        [("Fire", 60651), ("Ice", 60652), ("Wind", 60653), ("Earth", 60654), ("Lightning", 60655), ("Water", 60656)];

    public static uint IconOf(HudSign sign) => All[sign switch { HudSign.Fire => 0, HudSign.Ice => 1, HudSign.Wind => 2, _ => 4 }].Icon;
}

/// <param name="Text">Beside the sign in the game, or "".</param>
/// <param name="Words">What it means, for the map and the list.</param>
/// <param name="Order">The lowest one wins.</param>
/// <param name="Left">For <see cref="HudSign.Back"/>: the share of the time that is left.</param>
internal readonly record struct HudItem(HudSign Sign, string Text, string Words, int Order, float Left = 0)
{
    public bool Asks => Sign is >= HudSign.Place and <= HudSign.Asked;
    public bool IsElement => Sign is >= HudSign.Fire and <= HudSign.Wind;
}

/// <summary>What is shown, with the two big switches already applied.</summary>
internal readonly record struct HudSettings(bool Places, bool Drops, bool Weakness, bool RespawnAsked, bool Asked, bool Times, bool KnownWeakness)
{
    public bool Collects => Places || Drops || Weakness || RespawnAsked || Asked;
    public bool Clocks => RespawnAsked || Times;
    public bool Any => Collects || Times || KnownWeakness;
}

/// <summary>An enemy, or the enemy of a place, as the rules see it.</summary>
/// <param name="NameId">0: not known.</param>
/// <param name="Foe">A player can fight it.</param>
/// <param name="CanDrop">False only when it can't drop anything for the player now.</param>
internal readonly record struct HudSubject(uint Enemy, uint NameId, bool Foe, bool PlaceMissing, bool CanDrop, string Task = PlaceWords.Confirm);

/// <summary>Own and party kills, so a number moves at once and not with the next file.</summary>
internal sealed class HudKills
{
    private readonly Dictionary<Guid, (uint Enemy, long AtMs)> kills = new();
    // Asked for every place on the map twice a second: a day of kills isn't walked through each time.
    private readonly Dictionary<uint, List<long>> byEnemy = new();

    /// <summary>The same kill can be told twice, by the notice and by the scan.</summary>
    public void Add(Guid track, uint enemy, long atMs)
    {
        if (enemy == 0 || !kills.TryAdd(track, (enemy, atMs)))
            return;
        Of(enemy).Add(atMs);
        var gone = kills.Where(k => atMs - k.Value.AtMs > HudRules.NumberKeepsMs).Select(k => k.Key).ToArray();
        if (gone.Length == 0)
            return;
        foreach (var old in gone)
            kills.Remove(old);
        byEnemy.Clear();
        foreach (var kill in kills.Values)
            Of(kill.Enemy).Add(kill.AtMs);
    }

    private List<long> Of(uint enemy)
    {
        if (!byEnemy.TryGetValue(enemy, out var times))
            byEnemy[enemy] = times = new List<long>();
        return times;
    }

    /// <summary>Kills after the file was counted. The ones before it are in the file's number.</summary>
    public int After(uint enemy, long asOfMs)
    {
        var count = 0;
        if (byEnemy.TryGetValue(enemy, out var times))
            foreach (var at in times)
                if (at > asOfMs)
                    count++;
        return count;
    }
}

/// <summary>What is missing at an enemy and what is known about it: the one rule behind every sign, word and list line.</summary>
internal sealed class HudRules
{
    /// <summary>Never more over one enemy.</summary>
    public const int MaxThings = 2;

    /// <summary>Further away than this a sign has no text, and a sign that needs its word isn't there at all.</summary>
    public const float TextYalms = 40f;

    /// <summary>An older number is left out. The sign stays.</summary>
    public const long NumberKeepsMs = 24 * 3_600_000L;

    /// <summary>A file from the future has a wrong clock, so its number means nothing.</summary>
    private const long AheadMs = 15 * 60_000;

    private const int WeaknessOrder = 10, DropsOrder = 20, PlaceOrder = 30, AskedOrder = 40, KnownOrder = 90;

    private readonly List<HudItem> all = new();

    public HudPack? Pack { get; set; }
    public HudSettings Settings { get; set; }
    public uint Territory { get; set; }
    public long NowMs { get; set; }
    public HudKills Kills { get; } = new();

    /// <summary>The weakness bits this plugin knows for an enemy name id (1 fire, 2 ice, 4 lightning, 8 wind). Null: this build has no such list.</summary>
    public Func<uint, byte>? WeaknessOf { get; set; }

    /// <summary>What other levels of a name showed (name id, enemy id), as <c>WeaknessBook.Elsewhere</c>.</summary>
    public Func<uint, uint, int>? WeaknessElsewhere { get; set; }

    private HudPack? levelsOf;
    private readonly Dictionary<uint, List<HudEnemy>> levels = new();

    public HudEnemy? Entry(uint enemy) => Pack != null && Pack.Enemies.TryGetValue(enemy, out var entry) ? entry : null;

    private int OrderOf(string kind, int fallback) => Pack != null && Pack.Kinds.TryGetValue(kind, out var known) ? known.Order : fallback;

    /// <summary>Everything about it, the most important first. The list is used again by the next call.</summary>
    public IReadOnlyList<HudItem> All(in HudSubject subject, bool knownWeaknessOnly = false)
    {
        all.Clear();
        var entry = Entry(subject.Enemy);
        if (knownWeaknessOnly)
        {
            AddWeakness(subject, entry, knownOnly: true);
            return all;
        }

        if (Settings.Places && subject.PlaceMissing)
            all.Add(new HudItem(HudSign.Place, "", "Spawn not known. " + subject.Task, OrderOf(HudPack.Place, PlaceOrder)));

        AddWeakness(subject, entry);

        foreach (var want in entry?.Wants ?? Pack?.Unlisted ?? [])
            if (want.Kind.Sign == HudSign.Drops)
                AddDrops(subject, want);
            else
            if (want.Kind is { Sign: HudSign.Asked, WhenDead: false })
                AddAsked(subject.Enemy, want);

        // Stable, so equals keep the order from above.
        for (var i = 1; i < all.Count; i++)
            for (var j = i; j > 0 && all[j - 1].Order > all[j].Order; j--)
                (all[j - 1], all[j]) = (all[j], all[j - 1]);
        return all;
    }

    private void AddWeakness(in HudSubject subject, HudEnemy? entry, bool knownOnly = false)
    {
        if (WeaknessOf == null || !ForayZones.IsOccultCrescent(Territory) || !subject.Foe)
            return;
        if (subject.Enemy == 0)
            return;
        var bits = (byte)(WeaknessOf(subject.Enemy) | (entry?.Weak ?? 0));
        if (bits == 0)
        {
            if (knownOnly)
                return;
            // Another level of the name is weak to something: said as "probably", and this level still asks for its cast.
            var probably = entry?.Weak == null ? Probably(subject.NameId != 0 ? subject.NameId : entry?.NameId ?? 0, subject.Enemy) : 0;
            // What was just seen here counts before the file does. "weak: []" in the file: cast, and it has none.
            if (Settings.Weakness && entry?.Asks(HudSign.Weakness, out _) == true && entry.Weak == null)
                all.Add(new HudItem(HudSign.Weakness, "",
                    probably == 0 ? "Weakness not known. Cast Occult Libra." : "Probably weak to " + Names(probably) + ". Cast Occult Libra to be sure.",
                    OrderOf(HudPack.Weakness, WeaknessOrder)));
            if (Settings.KnownWeakness)
                for (var i = 0; i < 4; i++)
                    if ((probably & (1 << i)) != 0)
                        all.Add(new HudItem((HudSign)((int)HudSign.Fire + i), "probably", Capital(ElementNames[i]) + ", probably.", KnownOrder));
            return;
        }

        if (!Settings.KnownWeakness)
            return;
        for (var i = 0; i < 4; i++)
            if ((bits & (1 << i)) != 0)
                all.Add(new HudItem((HudSign)((int)HudSign.Fire + i), "", "Weak to " + ElementNames[i] + ".", KnownOrder));
    }

    /// <summary>Two weaknesses seen on other levels of a name can't agree.</summary>
    internal const int Disagree = -1;

    /// <summary>One more of them: 0 is none yet; once different, <see cref="Disagree"/> for good.</summary>
    internal static int Agree(int so, int next) => next == 0 ? so : so == 0 || so == next ? next : Disagree;

    private static string Capital(string word) => char.ToUpperInvariant(word[0]) + word[1..];

    private static string Names(int bits) => string.Join(" and ", ElementNames.Where((_, i) => (bits & (1 << i)) != 0));

    /// <summary>The weakness other levels of the name agree on, from the plugin's own notes and the list; else 0.</summary>
    private int Probably(uint nameId, uint enemy)
    {
        if (nameId == 0)
            return 0;
        if (!ReferenceEquals(levelsOf, Pack))
        {
            levelsOf = Pack;
            levels.Clear();
            foreach (var other in Pack?.Enemies.Values ?? Enumerable.Empty<HudEnemy>())
                if (other.NameId != 0 && other.Weak > 0)
                {
                    if (!levels.TryGetValue(other.NameId, out var same))
                        levels[other.NameId] = same = new();
                    same.Add(other);
                }
        }

        var found = WeaknessElsewhere?.Invoke(nameId, enemy) ?? 0;
        if (levels.TryGetValue(nameId, out var listed))
            foreach (var other in listed)
                if (other.Id != enemy)
                    found = Agree(found, other.Weak ?? 0);
        return Math.Max(found, 0);
    }

    internal static readonly string[] ElementNames = ["fire", "ice", "lightning", "wind"];

    /// <summary>Drops are counted in Bozja and Zadnor only, whatever a file says.</summary>
    private void AddDrops(in HudSubject subject, HudWant want)
    {
        if (!Settings.Drops || !subject.CanDrop || !Signs.Counted(Territory) || !Number(subject.Enemy, want, out var number))
            return;
        all.Add(new HudItem(HudSign.Drops, number, number.Length > 0 ? "More kills for drop statistics: " + number + "." : "More kills for drop statistics.", want.Kind.Order));
    }

    private void AddAsked(uint enemy, HudWant want)
    {
        if (!Settings.Asked || want.Kind.Word.Length == 0 || !Number(enemy, want, out var number))
            return;
        var text = number.Length > 0 ? want.Kind.Word + " " + number : want.Kind.Word;
        all.Add(new HudItem(HudSign.Asked, text, "We ask for: " + text + ".", want.Kind.Order));
    }

    /// <summary>False: enough. The number is "" when there is none or it is too old to trust.</summary>
    private bool Number(uint enemy, HudWant want, out string number)
    {
        number = "";
        if (want.Have < 0 || want.Need <= 0)
            return true;
        var own = want.Kind.AddsKills ? Kills.After(enemy, Pack!.AsOfMs) : 0;
        if (want.Have + own >= want.Need)
            return false;
        // Nobody is told how many in the Occult Crescent.
        if (!ForayZones.IsOccultCrescent(Territory) && NowMs - Pack!.AsOfMs is >= -AheadMs and <= NumberKeepsMs)
            number = string.Create(CultureInfo.InvariantCulture, $"{want.Have + own}/{want.Need}");
        return true;
    }

    /// <summary>
    /// The row over one enemy: two things at most, and two elements of one enemy are one thing. Far away there is no text, and
    /// what needs its word isn't there.
    /// </summary>
    public static void Row(IReadOnlyList<HudItem> items, float yalms, List<HudItem> row)
    {
        row.Clear();
        var things = 0;
        foreach (var item in items)
        {
            if (yalms > TextYalms && (item.Sign == HudSign.Asked || item.IsElement && item.Text.Length > 0)) // "probably" is its word
                continue;
            if (!(item.IsElement && row.Count > 0 && row[^1].IsElement) && ++things > MaxThings)
                return;
            row.Add(yalms > TextYalms ? item with { Text = "" } : item);
        }
    }

    /// <summary>
    /// When it can be up and how long it takes to come back: the list first, then what is built in. 0 seconds: not known.
    /// <paramref name="asked"/>: we want to know the time, so the hourglass belongs to it.
    /// </summary>
    public (int Seconds, HudWhen? When, bool Asked) Return(uint enemy, string condition, CoverageSnapshot? file)
    {
        var entry = Entry(enemy);
        var asked = Pack == null || entry?.Asks(HudSign.Respawn, out _) == true;
        var when = entry?.When ?? WhenOf(condition);
        if (entry?.Asks(HudSign.Respawn, out _) == true)
            return (0, when, true);
        if (entry is { Respawn: > 0 })
            return (entry.Respawn, when, false);
        var built = RespawnTable.For(enemy, condition, Territory, file);
        return built.HasTimer ? (built.Seconds, when, false) : (0, when, asked);
    }

    // The same text gives the same object, so the forecast can keep its answer by it.
    private readonly Dictionary<(string, uint), HudWhen?> whens = new();

    private HudWhen? WhenOf(string condition)
    {
        if (!whens.TryGetValue((condition, Territory), out var when))
        {
            if (whens.Count > 512)
                whens.Clear();
            whens[(condition, Territory)] = when = HudWhen.Parse(condition, Territory);
        }

        return when;
    }
}
