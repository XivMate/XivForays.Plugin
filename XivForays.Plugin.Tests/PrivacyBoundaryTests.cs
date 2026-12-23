using System.Net.Http;
using Dalamud.Game.Text;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Gathering;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

// The offline project links the production dispatcher. Only the names matter to its switch.
namespace Dalamud.Game.Text
{
    internal enum XivChatType
    {
        Unknown, TellIncoming, TellOutgoing, Party, Alliance, FreeCompany, Linkshell1, CrossLinkShell1,
        Say, Shout, Yell, NoviceNetwork, CustomEmote, StandardEmote, Echo,
        SystemMessage, SystemError, LootNotice, GatheringSystemMessage, ErrorMessage, LootRoll, Progress,
        NPCDialogue, NPCDialogueAnnouncements
    }
}

namespace XivForays.Plugin.Tests
{
    public class PrivacyBoundaryTests
    {
        private sealed class Denied
        {
            public string Sender => throw new InvalidOperationException();
            public string Text => throw new InvalidOperationException();
        }

        [Fact]
        public void PrivateChannelsNeverInvokeAnyReader()
        {
            var denied = new Denied();
            foreach (var kind in Enum.GetValues<XivChatType>().Where(k => (int)k <= (int)XivChatType.Echo)
                         .Append((XivChatType)65535))
            {
                NoticeGate.Game(kind, denied, (m, k) => { _ = m.Text; });
                NoticeGate.Quest(kind, denied, (m, k) => { _ = m.Sender; _ = m.Text; });
#if XIVFORAYS_DEV
                NoticeGate.Observe(kind, denied, (m, k) => { _ = m.Text; });
#endif
            }
            var calls = 0;
            NoticeGate.Game(XivChatType.LootNotice, denied, (m, k) => calls++);
            NoticeGate.Quest(XivChatType.NPCDialogue, denied, (m, k) => calls++);
            Assert.Equal(2, calls);
        }

        [Fact]
        public void SystemTemplatesReachTheReaderEvenForUnlistedRows()
        {
            var message = new Denied();
            uint[] rows = [0, 500, 9050, uint.MaxValue, LogNotices.ChainRow, .. FieldworkRows.QuestProgressNoticeRows];
            var seen = new List<uint>();
            foreach (var row in rows)
                NoticeGate.Log(row, message, (m, r) =>
                {
                    Assert.Same(message, m);
                    seen.Add(r);
                });
            Assert.Equal(rows, seen);
        }

        [Fact]
        public void SpeakersAllowSheetNamesIgnoringCaseAndQuestionMarksOnly()
        {
            var names = QuestCapture.SpeakerNames(["123A"]);
            Assert.True(QuestCapture.KnownSpeaker("123A", names));
            Assert.True(QuestCapture.KnownSpeaker("123a", names));
            Assert.True(QuestCapture.KnownSpeaker("???", names));
            Assert.True(QuestCapture.KnownSpeaker("？？？", names));
            Assert.True(QuestCapture.KnownSpeaker("?？", names));
            Assert.False(QuestCapture.KnownSpeaker("456", names));
            Assert.False(QuestCapture.KnownSpeaker("?456", names));
            Assert.False(QuestCapture.KnownSpeaker("123A 456", names));
        }

        [Theory]
        [InlineData("https://web.xivforays.com/api/forays/", true)]
        [InlineData("http://127.0.0.1:8888/", true)]
        [InlineData("https://[::1]/", true)]
        [InlineData("https://web.xivforays.com.invalid/", false)]
        [InlineData("https://example.invalid/web.xivforays.com", false)]
        public void OnlyApprovedHostsGetCredentials(string destination, bool allowed)
        {
            var auth = new RequestAuthentication();
            var warnings = new List<string>();
            for (var i = 0; i < 2; i++)
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, destination);
                auth.Apply(request, Guid.Empty, warnings.Add);
                Assert.Equal(allowed, request.Headers.Contains("X-Api-Key"));
            }
            Assert.Equal(allowed ? 0 : 1, warnings.Count);
            Assert.All(warnings, line => Assert.DoesNotContain(new Uri(destination).Host, line));
        }

        private static readonly UploadScope All = new(true, true, true, true, true, true);
        private static readonly UploadScope WithoutEureka = All with { Eureka = false };
        private static readonly Observation A = new() { Kind = ObservationKind.Loot, TerritoryId = ForayZones.EurekaPagos };
        private static readonly Observation B = A with { TerritoryId = ForayZones.Zadnor };

        [Fact]
        public void OptOutPrunesMainBulkSplitAndRetryWithoutLosingOtherAreas()
        {
            foreach (var outcome in new[] { UploadOutcome.TooLarge, UploadOutcome.Retry })
            {
                var queue = new ObservationBatcher();
                queue.Enqueue(A);
                queue.Enqueue(B);
                var batch = queue.Next()!;
                queue.Complete(batch, outcome, true);
                queue.Enqueue(A);
                queue.Enqueue(A with { Kind = ObservationKind.EnemySample });
                queue.Enqueue(B);
                queue.Retain(WithoutEureka);
                queue.Retain(All);
                var sent = 0;
                while (queue.Next() is { } remaining)
                {
                    Assert.All(remaining.Observations, o => Assert.Same(B, o));
                    sent += remaining.Observations.Length;
                    queue.Complete(remaining, UploadOutcome.Accepted, false);
                }
                Assert.Equal(2, sent);
                Assert.Equal(0, queue.HeldCount);
            }
        }

        [Fact]
        public void LateFailuresCannotRestoreRevokedRecords()
        {
            var queue = new ObservationBatcher();
            queue.Enqueue(A);
            queue.Enqueue(B);
            var batch = queue.Next()!;
            queue.Retain(WithoutEureka);
            queue.Retain(All);
            queue.Complete(batch, UploadOutcome.Unreachable, true);
            Assert.Same(B, Assert.Single(queue.Next()!.Observations));
            queue.Retain(default);
            Assert.False(queue.HasWork);

            var legacy = new LegacyUploadQueue<Observation>(4, o => o.TerritoryId);
            legacy.Enqueue(A);
            legacy.Enqueue(A);
            legacy.Enqueue(B);
            static Task<UploadOutcome> Send(Observation _) => Task.FromResult(UploadOutcome.Unreachable);
            var inFlight = legacy.Start(() => All, Send)!.Value.Item;
            legacy.Retain(WithoutEureka);
            legacy.Complete(inFlight, true);
            Assert.Same(B, legacy.Start(() => All, Send)!.Value.Item);
            legacy.Retain(default);
            legacy.Complete(B, true);
            Assert.Null(legacy.Start(() => All, Send));
            legacy.Enqueue(A);
            Assert.Null(legacy.Start(() => WithoutEureka, _ => throw new InvalidOperationException()));
        }

        [Fact]
        public void TownOptInsStayIndependentAfterStamping()
        {
            var town = A with { TerritoryId = FieldworkRows.Kugane, Kind = ObservationKind.QuestNote };
            var box = CaptureKey.Stamp(KuganeRecords.Build(town, 22508, [[1, 1]], [1], 0));
            Assert.True((All with { Quests = false }).Allows(box));
            Assert.False((All with { Boxes = false }).Allows(box));
            Assert.True((All with { Boxes = false }).Allows(town));
            Assert.False((All with { Quests = false }).Allows(town));
        }

        [Fact]
        public void PlacePrecedesAllBagReadsAndMixedTransfersCannotOpenBoxes()
        {
            uint[] bags = [0, 3];
            LockboxChanges.ReadBatch(0, bags, _ => throw new InvalidOperationException(),
                _ => throw new InvalidOperationException(), (_, _) => throw new InvalidOperationException());
            foreach (uint other in new uint[] { 1000, 3200, 4000, 12000 })
                LockboxChanges.ReadBatch(FieldworkRows.PlaceEureka, new uint[] { 0, other },
                    LockboxChanges.IsBag, _ => { }, (_, _) => throw new InvalidOperationException());

            var calls = 0;
            LockboxChanges.ReadBatch(FieldworkRows.PlaceKugane, bags, LockboxChanges.IsBag,
                _ => calls++, (_, _) => calls++);
            Assert.Equal(2, calls);
        }
    }
}
