using System.Net.Http;
using System.Numerics;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dalamud.Game.Text;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Gathering;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

/// <summary>
/// Follow a made-up world through the production record builders and both upload queues, and search what would be sent.
/// The game reads themselves are not run (they need the game); the source checks below hold who fills text, who hears
/// chat, who sends and where a record of each kind is built. Steps that add numbers to a built record (drop linking,
/// damage totals, coffer proof) are not run one by one: they can't add text, see OnlyTheseMembersOfAnUploadCanHoldText.
/// </summary>
public class NobodyElsesNameOrChatIsSentTests
{
    private const string Own = "Zyxqpk Rstvwu", Other = "Zzyzx Qwertyson", Chat = "meet me by the purple vase at nine";
    private const uint Self = 0x10001234, Peer = 0x10ABCDEF, Enemy = 0x40000011;
    private const long Content = 0x0046332211ABCDEF;
    private const long Now = 1793940205000;
    private static readonly string[] Secrets = [Other, "Zzyzx", "Qwertyson", Chat, "purple vase", Own,
        "Zyxqpk", "Rstvwu"];
    private sealed record Line(string Sender, string Text);

    /// <summary>
    /// What is sent exactly as it was handed in, so that the made-up value arrives. None of these is a place where the game
    /// hands over a player or a chat line. A new one fails the test.
    /// </summary>
    private static readonly string[] CopiedAsHandedIn =
    [
        // The FATE's own name, from the game's FATE list. No player names a FATE.
        "fateended.name",
        // Numbers of fixed game messages and packets (amounts, ids of items). The test puts another player's id there.
        "CarrotHint.noticeParams", "Chain.chainNumber", "ElementalExp.expAfter", "ElementalExp.noticeParams",
        "ElementalExp.pktExpBonus", "ElementalExp.pktExpTotalAfter", "ElementalExp.pktFateStates", "LightGain.noticeParams",
        "Loot.gameId", "QuestState.noticeParams",
#if XIVFORAYS_OWN
        // The maintainer's own typed note, never in the friends' build: a line typed or pasted into the command is sent.
        "QuestNote.noteText",
#endif
    ];

    private readonly struct Nobody : IFightWorld
    {
        public bool TryOwner(uint entity, out uint owner) { owner = 0xE0000000; return true; }
        public bool InAlliance(uint player) => false;
    }

    private sealed class World
    {
        private readonly Observation here = new()
        {
            VisitId = Guid.NewGuid(), TerritoryId = ForayZones.EurekaPagos, MapId = 1, ObservedAtMs = Now
        };
        private readonly FateSnapshot fate = new(11, FateLifecycle.Running, 10, 1793940000, 1, 2, 3, 40);
        private readonly SignalRecords.Actor me = new(Self, 1, Own), other = new(Peer, 2, Other);
        private readonly List<Observation> rows = [];
        private readonly int[] parameters = [(int)Peer, (int)Self, unchecked((int)Content), (int)(Content >> 32)];
        private readonly Guid track = Guid.NewGuid();
        private static readonly Vector3 Point = new(12, 0, 0);

        public Fate Ended()
        {
            var result = LegacyFate.Create(fate, $"{Other} {Chat}", 20, here);
            LegacyFate.End(result, here);
            return result;
        }

        public EnemyPosition Position() => EnemyRecords.Position(7, EnemyRecords.Name("Beast", $"{Other} {Chat}"),
            20, Point, false, false, Now, 1, true, false, here.TerritoryId, here.MapId, here.VisitId);

        public List<Observation> Produce()
        {
            Enemies();
            Rewards();
            Quests();
            Packets();
            return rows;
        }

        private void Enemies()
        {
            var categories = new CategoryResolver();
            categories.SetLocal(Self);
            categories.Add(Peer, ObjectClass.Player, 0, false);
            categories.AddPartyMember(Peer);
            var target = (byte)categories.OfObjectId(Peer);
            var status = EnemyRecords.Status(10, 1, 20, categories.OfEntityId(Peer));
            var enemy = new TrackedEnemy(track, Position(), false, 70, 20, 1, 2, 1, 3, 0, null, Point, Enemy, 9);
            Observation Record(ObservationKind kind) => EnemyRecords.ToObservation(enemy, here, kind);
            rows.Add(EnemyRecords.Appeared(enemy, here, null, new EnemyArrival { Appeared = 1 }, (true, false, 12)));
            rows.Add(Record(ObservationKind.EnemySample));
            rows.Add(EnemyRecords.Died(enemy with { IsDead = true }, here, target, 1, target, default));
            rows.Add(Record(ObservationKind.EnemyDisappeared));
            var pose = new EnemyPose { Claim = target, Statuses = [status] };
            rows.Add(EnemyRecords.Spawn(here, pose, false, 1));
            rows.Add(EnemyRecords.Change(here, new EnemyFormChange { After = pose }, track));
            rows.Add(EnemyRecords.Idle(here, 7, track, 3, Point, new IdleTrackBuilder(0, Point, 0, 1, 0).Finish(0)));
            rows.Add(EnemyRecords.Aggro(here, new EnemyAggro { TargetCategory = target, EnemyStatuses = [status] }, 0));

            rows.Add(new EnemyCastNotes(true).See(here, 7, true, 8, 1, 2)!);
            var effects = new EnemyEffectNotes(true);
            Assert.Null(effects.See(here, 7, Enemy, 10, Peer));
            rows.Add(effects.See(here, 7, Enemy, 10, Enemy)!);
            var chase = new LetGoNotes(true);
            chase.See(here, track, 7, 3, default, null, true, EnemyRecords.HasTarget(Peer));
            chase.See(here with { ObservedAtMs = Now + 500 }, track, 7, 3, Point, null, true, false);
            rows.Add(chase.See(here with { ObservedAtMs = Now + 1000 }, track, 7, 3, Point, null, true, false)!);
            var island = here with { TerritoryId = ForayZones.SouthHorn };
            var places = new ChestPlaceNotes(true, [new(island.TerritoryId, 1, 1, 12, 0)]);
            for (var ms = 0; ms <= 3000; ms += 1000)
                places.See(island with { ObservedAtMs = Now + ms }, Point, [], rows.Add);
            var libra = new LibraNotes(true);
            libra.Cast(Peer, 0);
            rows.Add(libra.See(island, Peer, 7, 20, false, LibraNotes.WaitMs)!);
            var uses = new OwnUseNotes(true);
            rows.Add(uses.Use(here, 23914, 1, [new UseEffect(3, 1, 0, 0)], new UseEnemy(7, 80, 0, 1, 2, 1, 2, 3, 0), new UsePlayer(1, 2, 3, 0, 2324, 1))!);
            uses.Watch(Enemy, 1, 7, 23914, 1, 1, 0);
            rows.Add(uses.See(0, 1, 7, 0, OwnUseNotes.WatchMs, () => here)!);
        }

        private void Rewards()
        {
            var lifecycle = new FateLifecycle();
            lifecycle.Sample(here, [fate], rows.Add);
            lifecycle.Sample(here, [fate with { Progress = 90 }], rows.Add);
            lifecycle.Sample(here, [fate with { State = FateLifecycle.Ended, Progress = 100 }], rows.Add);
            var rewards = new FateRewardTracker();
            rewards.NoteEnd(rows.Single(o => o.Kind == ObservationKind.FateEnded), 20, true, 24, 70, 2);
            rewards.FlushOtherVisits(Guid.Empty, rows.Add);
            lifecycle.Sample(here, [fate], rows.Add);
            lifecycle.LeaveVisit(Now, rows.Add);
            lifecycle.Sample(here, [fate], rows.Add);
            lifecycle.Interrupt();
            lifecycle.Sample(here, [], rows.Add);

            var intake = new LootIntake(new LootPairing());
            Assert.Equal(LootIntake.ChatOutcome.Refused,
                intake.Chat(here.VisitId, false, [21801], $"{Other} obtains a thing. {Chat}", Other, Own, 0).Outcome);
            var loot = intake.Chat(here.VisitId, true, [21801], $"You obtain {Other} {Chat}.", Other, Own, 1);
            Assert.Equal(LootIntake.ChatOutcome.Taken, loot.Outcome);
            rows.Add(NoticeSnapshot.Apply(SignalRecords.Loot(here, loot.ItemId, loot.Quantity, null), default, [Point], true));
            var pickup = intake.Row(here.VisitId, 1233, i => parameters[i], here.TerritoryId, 2)!.Value;
            Assert.True(pickup.Record);
            rows.Add(SignalRecords.Loot(here, pickup.ItemId, pickup.Quantity, 1233));
            var chain = LogNotices.Chain(LogNotices.ChainRow, i => parameters[i])!.Value;
            rows.Add(SignalRecords.Chain(here, chain.Number, chain.SecondsLeft));
            var timer = new ChainEndDetector();
            timer.Sample(here, 1, 10);
            rows.Add(timer.Sample(here with { ObservedAtMs = Now + 1000 }, 0, 10)!);
            Assert.Equal(0, TreasureSample.ClassifyName($"{Other} {Chat}").Kind);
            var treasure = TreasureSample.ClassifyName("bronze coffer");
            rows.Add(new TreasureSample(Enemy, 7, treasure.Kind, treasure.Grade, Point).Record(here, null)!);
            var encounter = SignalRecords.Encounter(here with { TerritoryId = ForayZones.Zadnor }, 7, 1, 2, 1, 60, Point, 30);
            rows.Add(encounter);
            rows.Add(SignalRecords.End(here with { TerritoryId = ForayZones.Zadnor }, 7, encounter, 0));
            new PortalTracker().Sample(here with { TerritoryId = ForayZones.EurekaHydatos, MapId = PortalTracker.FieldMapId },
                [new(Enemy, PortalTracker.BlueBaseId, 1, 2, 3)], rows.Add);

            var members = new[] { (Actor: me, Id: 1L, Job: 20, Level: 70), (Actor: other, Id: Content, Job: 24, Level: 60) };
            var group = SignalRecords.Group(members, Self, m => m.Actor.Entity, m =>
                ContextRules.MemberRow(here.TerritoryId, m.Job, m.Level, 4, [(4, 20), (2, 20), (m.Actor.Entity, 1)]));
            Assert.Equal(24, Assert.Single(group)[0]);
            var snapshot = new PlayerContext { GroupSize = 2, Group = group };
            rows.Add(Heartbeat.Create(here, Point, partyKey: PartyKey.Of(Content, 2, Now / 1000), partyTotal: 2));
            rows.Add(SignalRecords.Context(here, snapshot, 1, ContextRules.Diff(null, snapshot)));
            rows.Add(new LightEvent(Now, here.VisitId, here.TerritoryId, LightGainRows.Feeble, 1, false, false,
                null, null, new(1, 0, 2), LightLinker.Link(Now, [], [])).ToObservation(here));
            rows.Add(GainRecords.Build(new(Now, Now, here, snapshot, LightGainRows.Feeble, 1, parameters), null, null, null));
            Assert.False(SignalRecords.Own(me.World, Other, me.World, Own));
            rows.Add(SignalRecords.Notice(here, 9050, LogNotices.RawParameters(parameters.Length, i => parameters[i])));
            rows.Add(RaidLoot.Mettle(here with { TerritoryId = ForayZones.DelubrumReginae }, Peer, null, 1, new RaidFights()));
            var field = new BozjaPickups(rows.Add);
            field.Follow(here.VisitId, 1, 1);
            field.NoteMettle(Peer, 2, context: here with { TerritoryId = ForayZones.Zadnor });
            field.Flush(3);
            var exp = ElementalExp.Build(new(Now, Now, here, snapshot, 9051, parameters, 1, 0, 2));
            var ledger = new PacketLedger();
            ledger.Add(1, 100, Peer, 2353, 11, Peer, 0, 0, 0, 0);
            ledger.Add(2, 130, Self, 109, 0x80040001, 0x80000010, Peer, 1000, 10, Peer);
            ledger.AddNotice(3, 9051, 140, [0, 10, 20]);
            var pair = ledger.PairExp(10, 140);
            Assert.NotNull(pair);
            rows.Add(PacketExpRecords.Apply(PacketStamp.ForNotice(exp, pair, ledger.PathState, ledger.Why, ledger,
                ledger.Entries.Single(e => e.Seq == 2)), ledger));

            Assert.Null(EnglishNotices.LockboxExchange(Chat, [23142, 21801], _ => 0, _ => 0));
            var exchange = EnglishNotices.LockboxExchange($"1 {Other} exchanged for 2 {Chat}.",
                [23142, 21801], _ => 0, _ => 0)!.Value;
            var boxes = new ContainerMatcher();
            boxes.Opened(new(here, exchange.SourceItem, FieldworkRows.PlaceEureka, Now));
            boxes.Exchange(here.VisitId, exchange.SourceItem, exchange.Item, exchange.Quantity, Now, Now);
            rows.Add(Assert.Single(boxes.Tick(Now + ContainerMatcher.SettleMs)).Record!);
            var box = KuganeRecords.Build(KuganeRecords.Basis(Now, here.VisitId, 1), 23142, [[21801, 1]], [1], 0);
            Assert.True(KuganeRecords.IsAllowed(box));
            rows.Add(box);
            var death = new DeathTracker();
            var alive = new DeathSample(here, false, 100, 20, 100, 2, [], 0);
            death.Observe(alive, Now);
            death.Observe(alive with { Dead = true, HpPct = 0 }, Now + 100);
            rows.Add(death.VisitEnded()!);
            var bunny = new BunnyCofferMatcher();
            Assert.Null(BunnyNotice.Fallback(here, Now, Point, EnglishNotices.IsCofferFound(Chat), EnglishNotices.CarrotHint(Chat)));
            var found = BunnyNotice.Structured(here, Now, Point, FieldworkRows.EurekaCofferFoundRow, parameters)!.Value;
            bunny.Found(found.Context, found.MonoMs, rows.Add);
            bunny.EndVisit(Now + 5000, rows.Add);
            rows.Add(BunnyNotice.Structured(here, Now, Point, FieldworkRows.EurekaHintFirstRow, parameters)!.Value.CarrotRecord());
            var appraisal = AppraisalRecords.Build(here with { TerritoryId = ForayZones.Gangos }, 30884, 30902, 1, false, 0, 1);
            Assert.True(AppraisalRecords.IsAllowed(appraisal));
            rows.Add(appraisal);
        }

        private void Quests()
        {
            // Chat: what a player can write in is never handed to a reader.
            var said = new Line(Other, Chat);
            var read = new List<string>();
            var spoken = new[]
            {
                XivChatType.TellIncoming, XivChatType.TellOutgoing, XivChatType.Party, XivChatType.Alliance, XivChatType.FreeCompany,
                XivChatType.Linkshell1, XivChatType.CrossLinkShell1, XivChatType.Say, XivChatType.Shout, XivChatType.Yell,
                XivChatType.NoviceNetwork, XivChatType.CustomEmote, XivChatType.StandardEmote, XivChatType.Echo, (XivChatType)65535
            };
            foreach (var kind in spoken)
            {
                NoticeGate.Game(kind, said, (line, _) => read.Add(line.Text));
                NoticeGate.Quest(kind, said, (line, _) => read.Add(line.Sender + line.Text));
#if XIVFORAYS_DEV
                NoticeGate.Observe(kind, said, (line, _) => read.Add(line.Text));
#endif
            }
            Assert.Empty(read);

            var game = GameLines.Of(["Welcome, adventurer."], "Clerk");
            GameLines? Speaker(string name) => QuestRecords.Speaker(name, Own, [Other], () => game);
            Assert.Null(Speaker(Other));
            Assert.Null(Speaker(Own));
            Assert.Null(Speaker(Chat));
            Assert.Null(Speaker("Zzyzx"));
            Assert.Null(Speaker("Qwertyson"));
            foreach (var line in new[] { Chat, $"{Other}: {Chat}", $"Welcome, {Other}.", "Welcome, adventurer." })
                rows.Add(QuestRecords.Dialogue(here, QuestDialogueChannel.Talk, "Clerk", line, Own, Speaker("Clerk")!,
                    true, () => Peer));
            var target = QuestTarget.Create(1, true, Peer, 7, Point);
            rows.Add(QuestRecords.Interaction(here, target, QuestInteractionTrigger.Talk, null, null));
            rows.Add(QuestRecords.Interaction(here, QuestTarget.Create(1, true, (ulong)Content, 7, Point),
                QuestInteractionTrigger.Journal, null, null));
#if XIVFORAYS_OWN
            var note = QuestNote.Prepare($"{Own} helped {Other} Zzyzx Qwertyson <t>", Own, [Other]);
            rows.Add(target.Apply(QuestRecords.Note(here, note)));
            // The command accepts free text. Also try the exact line copied into the command.
            rows.Add(QuestRecords.Note(here, QuestNote.Prepare(Chat, Own, [Other])));
#endif
            rows.Add(QuestRecords.Notice(here, FieldworkRows.QuestProgressNoticeRows.First(), parameters));
            rows.Add(QuestRecords.State(here, new(68614, 1), QuestChange.Accepted));
            var cutscene = new QuestCutsceneTracker();
            cutscene.Observe(false, Now - 1, null);
            rows.Add(QuestRecords.Cutscene(here, cutscene.Observe(true, Now, 68614)!.Value));
            Assert.False(FieldMark.Parse($"mark {Other} {Chat}")!.Value.IsValid);
            var mark = FieldMark.Parse("mark 1 2")!.Value;
            rows.Add(FieldMark.Record(here, mark.Experiment!.Value, mark.Step!.Value));
        }

        private void Packets()
        {
            var roster = new[] { me, other };
            var ids = roster.Select(m => m.Entity).ToArray();
            var by = SignalRecords.By(LogNotices.DefeatRow, (other.World, other.Name), (me.World, me.Name),
                roster.Select(m => (m.World, m.Name)), false);
            Assert.Null(SignalRecords.By(LogNotices.DefeatRow, (me.World, me.Name), (me.World, me.Name), [], true));
            var kill = SignalRecords.Defeat(here, by!.Value, LogNotices.EnemyNameId(Peer), default);
            rows.Add(NoticeSnapshot.Apply(kill, default, [Point], true));
            var field = here with { TerritoryId = ForayZones.Zadnor };
            var side = SignalRecords.FieldBy(Other, other.World, me, () => 2, roster, () => false, roster);
            var notice = BozjaDefeats.Notice(field, side, 1, () => []);
            rows.Add(new BozjaParty(Self, 2, ids).Stamp(notice, [new LedgerDeath(1, 100) { Entity = Enemy, KillerEntity = Peer }]));

            ObjectCategory Killer(uint id) => EnemyRecords.Killer(id, () => Self, ids, entity => entity == Peer);
            Assert.False(DeathPackets.IsBattleNpc(Peer));
            var packet = DeathPackets.Create(here.VisitId, field.TerritoryId, 1, Now, 1, 100, 7, Killer(Peer), default, Point);
            var book = new FightBook();
            var hit = FightBook.Side(Peer, Self, [Peer], true, new Nobody(), out var root);
            book.Add(Enemy, 7, 5, 1000, 1000, hit, root, FightBlow.Hit, 100, 1, true, 0, 0, 5000000, false);
            rows.Add(DamageRecords.Fight(packet, book.Close(Enemy, 7, 5, 1, true, 6000000), 0));
            var second = DeathPackets.SecondKiller(0, Peer);
            rows.Add(DeathPackets.Create(here.VisitId, field.TerritoryId, 1, Now, 2, 200, 7,
                Killer(0), default, Point, Killer(second!.Value)));

            var facts = new GameFacts(row => row == 1233);
            Observation? Control(uint actor, uint category, uint[] args) =>
                facts.Control(() => here, here.VisitId, here.TerritoryId, actor, Self, category, args, Peer, Now);
            uint[] award = [1233, Peer, Self, unchecked((uint)Content), (uint)(Content >> 32), Peer];
            Assert.Null(Control(Peer, 517, award));
            rows.Add(Control(Self, 517, award)!);
            rows.Add(Control(Peer, 2353, award)!);
            rows.Add(Control(Peer, 109, [0x80040020, 3, Peer, Peer, Peer, Peer])!);
            rows.Add(Control(Self, 3, [0, 21, Peer, Peer, Peer, Peer])!);
            rows.Add(Control(Peer, 413, [16, 32, Peer, Peer, Peer, Peer])!);
            rows.AddRange(facts.Tick(() => here, here.VisitId, PacketPath.Off, PacketPathWhy.Hook, Now + GameFacts.CountMs));
            facts.Payouts.Note(here.VisitId, 1, 1, 517, Peer, Peer, () => here);
            rows.AddRange(facts.Payouts.Flush());
        }
    }

    private static readonly Encoding[] Encodings = [Encoding.UTF8, Encoding.Unicode, Encoding.BigEndianUnicode];

    private static bool Plain(string text) =>
        Secrets.Any(s => text.Contains(s, StringComparison.OrdinalIgnoreCase)) ||
        Regex.IsMatch(text, $@"(?<!\d)({Peer}|{Content})(?!\d)");

    private static bool ContainsSecret(string text)
    {
        if (Plain(text)) return true;
        foreach (Match match in Regex.Matches(text, @"[A-Za-z0-9+/]{6,}={0,2}"))
        {
            var token = match.Value;
            var bytes = new byte[token.Length];
            if (Convert.TryFromBase64String(token.PadRight((token.Length + 3) / 4 * 4, '='), bytes, out var count) &&
                Encodings.Any(e => Plain(e.GetString(bytes, 0, count))))
                return true;
        }
        return false;
    }

    private static bool ContainsSecret(JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Number:
                return value.TryGetDecimal(out var n) && (n == Peer || n == Content);
            case JsonValueKind.String:
                return ContainsSecret(value.GetString()!);
            case JsonValueKind.Object:
                return value.EnumerateObject().Any(m => ContainsSecret(m.Name) || ContainsSecret(m.Value));
            case JsonValueKind.Array:
                var letters = value.EnumerateArray().Select(item => item.ValueKind == JsonValueKind.Number &&
                    item.TryGetInt32(out var c) && c is >= 0 and <= 65535 ? (char)c : '|').ToArray();
                return ContainsSecret(new string(letters).Replace("\0", "")) || value.EnumerateArray().Any(ContainsSecret);
            default:
                return false;
        }
    }

    private static string Root()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(folder.FullName, "XivForays.Plugin.sln")))
            folder = folder.Parent ?? throw new InvalidOperationException("Missing solution root");
        return folder.FullName;
    }

    [Fact]
    public async Task OfAMadeUpWorldNothingOfAnotherPlayerOrChatIsInAnyRecordKind()
    {
        const string url = "https://web.xivforays.com/api/forays/";
        // Positive controls for encodings that a plain search of the JSON bytes would miss.
        foreach (var encoding in Encodings)
            Assert.True(ContainsSecret(Convert.ToBase64String(encoding.GetBytes(Other))));
        Assert.True(ContainsSecret(JsonSerializer.SerializeToElement(Other.Select(c => (int)c).ToArray())));
        Assert.True(ContainsSecret(JsonSerializer.Deserialize<JsonElement>("\"\\u005azyzx\"")));
        Assert.True(ContainsSecret(JsonSerializer.SerializeToElement(Content)));

        var key = Guid.NewGuid();
        var owner = UploadOwner.Of(url, key.ToString());
        var world = new World();
        var produced = world.Produce();
        var batcher = new ObservationBatcher();
        var queue = new UnsentQueue();
        var sends = new List<(string Route, UploadRequest Upload)>();
        var uploader = new ObservationUploader(batcher, queue, new UploadPolicy(), () => UploadScope.Everything, () => owner,
            (body, _, _) =>
            {
                sends.Add(("observations", UploadRequest.Observations(body)));
                return Task.FromResult(UploadResult.Of(200));
            }, () => Now, _ => { });
        uploader.Enable();
        foreach (var row in produced)
        {
            var kept = EurekaQuests.Keep(row);
            Assert.NotNull(kept);
            Assert.True(UploadScope.Everything.Allows(kept));
            uploader.CheckOwner();
            batcher.Enqueue(CaptureKey.Stamp(PacketStamp.AtEnqueue(kept, PacketPath.On, PacketPathWhy.None)));
        }
        for (var i = 0; i < produced.Count && (batcher.HasWork || queue.Status.Records > 0); i++)
            uploader.Tick(default);
        Assert.False(batcher.HasWork);
        Assert.Equal(0, queue.Status.Records);
        await Legacy("fateended", world.Ended(), fate => (uint)fate.TerritoryId, UploadRequest.Ended);
        await Legacy("enemyposition", new List<EnemyPosition> { world.Position() },
            enemies => (uint)enemies[0].TerritoryId, UploadRequest.Positions);

        var copied = new SortedSet<string>(StringComparer.Ordinal);
        var sent = new List<ObservationKind>();
        foreach (var (route, upload) in sends)
        {
            using var request = upload.Build(url, "1.2.3.4", new RequestAuthentication(), key, _ => Assert.Fail());
            Assert.NotNull(request);
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal(url + route, request.RequestUri!.AbsoluteUri);
            Assert.Equal(["User-Agent", "X-Api-Key"], request.Headers.Select(h => h.Key));
            Assert.Equal("XivForays/1.2.3.4", Assert.Single(request.Headers.GetValues("User-Agent")));
            Assert.True(key.ToString() == Assert.Single(request.Headers.GetValues("X-Api-Key")));
            Assert.Equal("Content-Type", Assert.Single(request.Content!.Headers).Key);
            Assert.Equal("application/json; charset=utf-8", request.Content.Headers.ContentType!.ToString());
            Assert.False(ContainsSecret(request.RequestUri + " " + request.Headers.UserAgent + " " + request.Content.Headers));
            var json = JsonSerializer.Deserialize<JsonElement>(await request.Content.ReadAsByteArrayAsync());
            if (route == "observations")
            {
                foreach (var member in json.EnumerateObject())
                    if (member.Name != "observations")
                        Assert.False(ContainsSecret(member.Value), member.Name);
                foreach (var row in json.GetProperty("observations").EnumerateArray())
                {
                    var kind = (ObservationKind)row.GetProperty("kind").GetInt32();
                    sent.Add(kind);
                    Search(kind.ToString(), row);
                }
            }
            else if (route == "fateended")
            {
                Assert.Equal(11u, json.GetProperty("fateId").GetUInt32());
                Search(route, json);
            }
            else
            {
                var enemy = Assert.Single(json.EnumerateArray());
                Assert.Equal(7u, enemy.GetProperty("mobIngameId").GetUInt32());
                Search(route, enemy);
            }
        }
        Assert.Equal(3, sends.Select(s => s.Route).Distinct().Count());
        Assert.Equal(produced.Select(o => o.Kind).Order(), sent.Order());
        AssertAllKinds(sent);
        Assert.Equal(CopiedAsHandedIn.Order(StringComparer.Ordinal), copied);

        void Search(string what, JsonElement record)
        {
            foreach (var field in record.EnumerateObject())
                if (ContainsSecret(field.Name) || ContainsSecret(field.Value))
                    copied.Add($"{what}.{field.Name}");
        }

        async Task Legacy<T>(string route, T item, Func<T, uint> territory, Func<T, UploadRequest> build) where T : class
        {
            var legacy = new LegacyUploadQueue<T>(1, territory);
            legacy.KeepOnly(owner);
            legacy.Enqueue(item);
            var attempt = legacy.Start(() => UploadScope.Everything, value =>
            {
                sends.Add((route, build(value)));
                return Task.FromResult(UploadOutcome.Accepted);
            });
            Assert.True(attempt.HasValue);
            Assert.Equal(UploadOutcome.Accepted, await attempt.Value.Request);
            legacy.Complete(attempt.Value.Item, false);
        }
    }

    private static IEnumerable<(string Name, string Text)> Sources()
    {
        var root = Path.Combine(Root(), "XivForays.Plugin");
        foreach (var path in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
        {
            var name = Path.GetRelativePath(root, path).Replace('\\', '/');
            if (!name.Split('/').Any(p => p is "obj" or "bin" or "Dev"))
                yield return (name, File.ReadAllText(path));
        }
    }

    private static void AssertAllKinds(IEnumerable<ObservationKind> actual)
    {
        var kinds = actual.ToHashSet();
#if !XIVFORAYS_OWN
        // Core/QuestRecords.cs Note and the command that calls it exist only in the maintainer's builds.
        Assert.DoesNotContain(ObservationKind.QuestNote, kinds);
        kinds.Add(ObservationKind.QuestNote);
#endif
        Assert.Equal(Enum.GetValues<ObservationKind>().Order(), kinds.Order());
    }

    [Fact]
    public void EveryKindRunsAndEveryConstructionSiteIsAccountedFor()
    {
        var rows = new World().Produce();
        Assert.DoesNotContain(rows, o => o is null);
        AssertAllKinds(rows.Select(o => o.Kind));

        // Include both sides of build switches. Count duplicate sites, including kinds passed to a factory.
        // Not run here: ForaySignalModule.Exp.cs RecordExpNotice builds a note for the on-screen checklist only, and the
        // four lines in EnemyTrackingService.Sample hand a tracked enemy to EnemyRecords.ToObservation, which is run.
        const string expected = """
            Core/Appraisals.cs Build Appraisal
            Core/BozjaDefeats.cs Notice SelfDefeat
            Core/BozjaPickups.cs SendMettle Notice
            Core/BunnyCoffer.cs Finish BunnyCoffer
            Core/BunnyNotices.cs CarrotRecord CarrotHint
            Core/ChainEnd.cs End Chain
            Core/ChestPlaceNotes.cs See ChestPlaceEmpty
            Core/ContainerOpen.cs Build ContainerOpened
            Core/ContainerOpen.cs Record ContainerOpened
            Core/DeathPackets.cs Create DeathPacket
            Core/DeathTracker.cs Finish Death
            Core/ElementalExp.cs Build ElementalExp
            Core/EnemyCastNotes.cs See EnemyCast
            Core/EnemyEffectNotes.cs See EnemyEffect
            Core/EnemyRecords.cs Aggro EnemyAggro
            Core/EnemyRecords.cs Appeared EnemyAppeared
            Core/EnemyRecords.cs Change EnemyFormChange
            Core/EnemyRecords.cs Died EnemyDied
            Core/EnemyRecords.cs Idle EnemyIdleTrack
            Core/EnemyRecords.cs Spawn EnemySpawnPose
            Core/FateLifecycle.cs EndOf FateEnded
            Core/FateLifecycle.cs LeaveVisit FateDisappeared
            Core/FateLifecycle.cs Sample FateDisappeared
            Core/FateLifecycle.cs Sample FateStarted
            Core/FateLifecycle.cs Sample FateUpdated
            Core/FateRewards.cs Build FateReward
            Core/FieldMark.cs Record FieldMark
            Core/GameFacts.cs Count GameFact
            Core/GameFacts.cs Fact GameFact
            Core/Heartbeat.cs Create RecordingActive
            Core/KettleLight.cs ToObservation KettleLight
            Core/LetGoNotes.cs See EnemyLetGo
            Core/LibraNotes.cs See LibraNothing
            Core/LightGain.cs Build LightGain
            Core/OwnUseNotes.cs See OwnUseEnd
            Core/OwnUseNotes.cs Use OwnUse
            Core/PayoutOrder.cs Finish GameFact
            Core/PortalTracker.cs Build Portal
            Core/QuestRecords.cs Cutscene Cutscene
            Core/QuestRecords.cs Dialogue Dialogue
            Core/QuestRecords.cs Interaction NpcInteraction
            Core/QuestRecords.cs Note QuestNote
            Core/QuestRecords.cs Notice QuestState
            Core/QuestRecords.cs State QuestState
            Core/RaidLoot.cs RawMettle Notice
            Core/SignalRecords.cs Chain Chain
            Core/SignalRecords.cs Context PlayerContext
            Core/SignalRecords.cs Defeat SelfDefeat
            Core/SignalRecords.cs Encounter CriticalEncounter
            Core/SignalRecords.cs End CriticalEncounter
            Core/SignalRecords.cs Loot Loot
            Core/SignalRecords.cs Notice Notice
            Core/TreasureSample.cs Record Treasure
            Gathering/ForaySignalModule.Exp.cs RecordExpNotice ElementalExp
            Services/EnemyTrackingService.cs Sample EnemyDisappeared
            Services/EnemyTrackingService.cs Sample EnemyDisappeared
            Services/EnemyTrackingService.cs Sample EnemyDisappeared
            Services/EnemyTrackingService.cs Sample EnemySample
            """;
        var found = new List<string>();
        foreach (var (file, source) in Sources())
        {
            if (!source.Contains("ObservationKind")) continue;
            var code = Regex.Replace(source, @"//[^\r\n]*|/\*[\s\S]*?\*/", "");
            var methods = Regex.Matches(code, @"(?m)^[ \t]*(?:(?:public|private|protected|internal)\s+[\w.<>?\[\], ()]+?|(?:static\s+)?Observation\??)\s+(\w+)(?:<\w+>)?\s*\(");
            foreach (Match site in Regex.Matches(code, @"\bObservationKind\s*\.\s*(\w+)"))
            {
                // Comparisons, patterns, display counters and diagnostic casts only read a kind.
                if (Regex.IsMatch(code[..site.Index], @"(?:[!=<>]=|\b(?:is(?:\s+not)?|or|case)\s*\(?|\bCountOf\(|\(int\)|\bKind:)\s*$") ||
                    Regex.IsMatch(code[(site.Index + site.Length)..], @"^\s*=>"))
                    continue;
                var method = methods.LastOrDefault(m => m.Index < site.Index)?.Groups[1].Value;
                found.Add($"{file} {method} {site.Groups[1].Value}");
            }
        }
        Assert.Equal(expected.Split('\n', StringSplitOptions.TrimEntries), found.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void OnlyTheseMembersOfAnUploadCanHoldText()
    {
        var found = new SortedSet<string>(StringComparer.Ordinal);
        var seen = new HashSet<Type>();
        foreach (var root in new[] { typeof(ObservationBatch), typeof(Fate), typeof(EnemyPosition) })
            Visit(root);
        // NPC lines and speakers, the maintainer's note, a rule's own name, and names the game gives FATEs, items and enemies.
        Assert.Equal(new SortedSet<string>(StringComparer.Ordinal)
        {
            "EnemyPosition.Element", "EnemyPosition.MobName", "Fate.Name", "FateReward.FateName", "FateRewardItem.ItemName",
            "Observation.DialogueSpeaker", "Observation.DialogueText", "Observation.LinkRule", "Observation.NoteText"
        }, found);

        void Visit(Type type)
        {
            type = Nullable.GetUnderlyingType(type) ?? type;
            while (type.IsArray)
                type = type.GetElementType()!;
            if (type.IsGenericType)
            {
                foreach (var argument in type.GetGenericArguments())
                    Visit(argument);
                return;
            }
            if (type.Assembly != typeof(Observation).Assembly || type.IsEnum || !seen.Add(type))
                return;
            foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                Assert.NotEqual(typeof(object), property.PropertyType);
                if (property.PropertyType == typeof(string) || property.PropertyType == typeof(string[]))
                    found.Add($"{type.Name}.{property.Name}");
                else
                    Visit(property.PropertyType);
            }
        }
    }

    [Fact]
    public void TheSourceFillsTheTextListensToChatAndSendsInTheseFilesOnly()
    {
        var files = Sources().ToArray();
        string[] Having(string pattern) => files.Where(f => Regex.IsMatch(f.Text, pattern)).Select(f => f.Name)
            .Order(StringComparer.Ordinal).ToArray();

        Assert.Equal(["Core/QuestRecords.cs"], Having(@"\b(DialogueSpeaker|DialogueText|NoteText)\s*=(?!=)"));
        // The names on the two older routes come from the game's own files and objects.
        Assert.Equal(["Core/EnemyRecords.cs"], Having(@"\bMobName\s*=(?!=)"));
        Assert.Equal(["Core/LegacyFate.cs"], Having(@"new Fate\b\s*[({]|\bName = fate\.Name"));
        var listeners = files.SelectMany(f => Regex.Matches(f.Text, @"ChatMessage\s*\+=\s*(\w+)").Select(m => m.Groups[1].Value))
            .Distinct().Order(StringComparer.Ordinal);
        Assert.Equal(["OnGameNotice", "OnQuestChat"], listeners);
        var all = string.Concat(files.Select(f => f.Text));
        Assert.Matches(@"OnGameNotice\(IHandleableChatMessage chat\)[\s\S]{0,200}?NoticeGate\.Game\(", all);
        Assert.Matches(@"OnQuestChat\(IHandleableChatMessage chat\)[\s\S]{0,200}?NoticeGate\.Quest\(", all);
        // Records waiting to be sent stay in memory: no upload file and no file name exists.
        Assert.Empty(Having(@"\bMultipartFormDataContent\b|\bStreamContent\b"));
        Assert.DoesNotContain(files, f => f.Name is "Core/UnsentQueue.cs" or "Core/ObservationBatcher.cs" or
            "Core/ObservationUploader.cs" or "Core/UploadRequest.cs" && Regex.IsMatch(f.Text, @"\b(File|Directory|FileStream)\b\s*[.(]"));
        // A new way out of the PC has to be added here and looked at.
        Assert.Equal(["Services/ApiService.cs", "Services/CoverageHttp.cs", "Services/LiveTrackerHttp.cs",
            "Services/TrackerPageHttp.cs"],
            Having(@"new HttpClient\b|HttpClient \w+\s*=\s*new|\bClientWebSocket\b|\bTcpClient\b|\bUdpClient\b"));
    }
}
