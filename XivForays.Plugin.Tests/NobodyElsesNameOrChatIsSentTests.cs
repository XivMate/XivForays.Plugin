using System.Net.Http;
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
/// The promise over every record kind: no other player's name and nothing from chat is in anything the plugin sends.
/// The game reads are not compiled into tests, so three things are shown: what the gates let through of a made-up world,
/// which members of an upload can hold text at all, and (from the source) who fills them, who listens to chat and who sends.
/// </summary>
public class NobodyElsesNameOrChatIsSentTests
{
    private const string Own = "Abc Defg", Other = "Zzyzx Qwertyson", Chat = "meet me by the purple vase at nine";
    private static readonly string[] Secrets = [Other, "Zzyzx", "Qwertyson", Chat, "purple vase"];

    private static void Clean(string sent)
    {
        foreach (var secret in Secrets)
        {
            Assert.DoesNotContain(secret, sent, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(Convert.ToBase64String(Encoding.UTF8.GetBytes(secret)).TrimEnd('='), sent);
        }
    }

    // The bytes as sent, and every text and list of numbers in them read back (escapes, or letters sent as numbers).
    private static void CleanJson(byte[] body)
    {
        Clean(Encoding.UTF8.GetString(body));
        Walk(JsonSerializer.Deserialize<JsonElement>(body));

        static void Walk(JsonElement value)
        {
            if (value.ValueKind == JsonValueKind.String)
                Clean(value.GetString()!);
            else if (value.ValueKind == JsonValueKind.Object)
                foreach (var member in value.EnumerateObject())
                {
                    Clean(member.Name);
                    Walk(member.Value);
                }
            else if (value.ValueKind == JsonValueKind.Array)
            {
                Clean(new string(value.EnumerateArray()
                    .Select(e => e.ValueKind == JsonValueKind.Number && e.TryGetInt32(out var n) && n is > 0 and < 0x10000 ? (char)n : '|')
                    .ToArray()));
                foreach (var item in value.EnumerateArray())
                    Walk(item);
            }
        }
    }

    private sealed record Line(string Sender, string Text);

    [Fact]
    public void OfAMadeUpWorldNothingOfAnotherPlayerOrChatIsInAnyRecordKind()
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

        // The other routes a text can take: an NPC window, a loot line of somebody else, a note.
        var game = GameLines.Of(["Welcome, adventurer."], "Clerk");
        var speaker = QuestCapture.KnownSpeaker(Other, game.Speakers) ? Other : null;
        var npc = game.Storable($"Welcome, {Other}.", Own) ?? game.Storable(Chat, Own) ?? game.Storable($"{Other}: {Chat}", Own);
        var loot = OwnNameLoot.OwnLine(false, $"{Other} obtains a Pagos crystal.", Own);
        Assert.Null(speaker);
        Assert.Null(npc);
        Assert.Null(loot);
        string? note = null;
#if XIVFORAYS_DEV
        note = QuestNote.Prepare($"helped {Other}", Own, [Other]).Text;
#endif

        var queue = new ObservationBatcher();
        var kinds = Enum.GetValues<ObservationKind>();
        foreach (var kind in kinds)
            queue.Enqueue(new Observation
            {
                Kind = kind, ObservedAtMs = 1793940205000, VisitId = Guid.NewGuid(), TerritoryId = ForayZones.Zadnor, MapId = 1,
                DialogueSpeaker = speaker, DialogueText = npc, NoteText = note,
                PartyKey = PartyKey.Of(123456789, 8, 1793940205)
            });
        var sent = new HashSet<ObservationKind>();
        while (queue.Next() is { } batch)
        {
            CleanJson(JsonSerializer.SerializeToUtf8Bytes(batch, ObservationJson.Options));
            sent.UnionWith(batch.Observations.Select(o => o.Kind));
            queue.Complete(batch, UploadOutcome.Accepted, false);
        }
        Assert.Equal(kinds.Order(), sent.Order());

        // The headers: beside the sender's own key, the plugin's version and the content type.
        var key = Guid.NewGuid();
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://web.xivforays.com/api/forays/observations");
        request.Headers.Add("User-Agent", "XivForays/0.0.0.0");
        new RequestAuthentication().Apply(request, key, _ => { });
        Assert.Equal(["User-Agent", "X-Api-Key"], request.Headers.Select(h => h.Key));
        Assert.Equal(key.ToString(), Assert.Single(request.Headers.GetValues("X-Api-Key")));
        Clean(request.RequestUri + " " + request.Headers);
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
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(folder.FullName, "XivForays.Plugin.sln")))
            folder = folder.Parent ?? throw new InvalidOperationException("Missing solution root");
        var root = Path.Combine(folder.FullName, "XivForays.Plugin");
        var files = Directory.GetFiles(root, "*.cs", SearchOption.AllDirectories)
            .Select(path => (Name: Path.GetRelativePath(root, path).Replace('\\', '/'), Text: File.ReadAllText(path)))
            .Where(f => !f.Name.StartsWith("obj/") && !f.Name.StartsWith("bin/") && !f.Name.StartsWith("Dev/")).ToArray();
        string[] Having(string pattern) => files.Where(f => Regex.IsMatch(f.Text, pattern)).Select(f => f.Name)
            .Order(StringComparer.Ordinal).ToArray();

        Assert.Equal(["Gathering/ForaySignalModule.Quest.cs"], Having(@"\b(DialogueSpeaker|DialogueText|NoteText)\s*=(?!=)"));
        // The names on the two older routes come from the game's own files and objects.
        Assert.Equal(["Services/EnemyTrackingService.cs"], Having(@"\bMobName\s*=(?!=)"));
        Assert.Equal(["Gathering/Fate/FateModule.cs"], Having(@"new Fate\b\s*[({]|\bName = fate\.Name"));
        var listeners = files.SelectMany(f => Regex.Matches(f.Text, @"ChatMessage\s*\+=\s*(\w+)").Select(m => m.Groups[1].Value))
            .Distinct().Order(StringComparer.Ordinal);
        Assert.Equal(["OnGameNotice", "OnQuestChat"], listeners);
        var all = string.Concat(files.Select(f => f.Text));
        Assert.Matches(@"OnGameNotice\(IHandleableChatMessage chat\)[\s\S]{0,200}?NoticeGate\.Game\(", all);
        Assert.Matches(@"OnQuestChat\(IHandleableChatMessage chat\)[\s\S]{0,200}?NoticeGate\.Quest\(", all);
        // A new way out of the PC has to be added here and looked at.
        Assert.Equal(["Services/ApiService.cs", "Services/CoverageHttp.cs"],
            Having(@"new HttpClient\b|HttpClient \w+\s*=\s*new|\bClientWebSocket\b|\bTcpClient\b|\bUdpClient\b"));
    }
}
