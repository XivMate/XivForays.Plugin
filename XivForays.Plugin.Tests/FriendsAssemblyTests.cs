#if !XIVFORAYS_DEV
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using Xunit;

namespace XivForays.Plugin.Tests;

public class FriendsAssemblyTests
{
    [Fact]
    public void FriendsBuildContainsNoDevelopmentCaptureTypes()
    {
        // Inspect metadata without loading Dalamud or executing plugin code.
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(folder.FullName, "XivForays.Plugin.sln")))
            folder = folder.Parent ?? throw new InvalidOperationException("Missing solution root");
        using var file = File.OpenRead(Path.Combine(folder.FullName, "XivForays.Plugin", "bin", "x64",
            "Release", "XivForays.Plugin.dll"));
        using var pe = new PEReader(file);
        var metadata = pe.GetMetadataReader();
        foreach (var handle in metadata.TypeDefinitions)
        {
            var type = metadata.GetTypeDefinition(handle);
            var name = metadata.GetString(type.Name);
            Assert.False(metadata.GetString(type.Namespace).EndsWith(".Dev", StringComparison.Ordinal));
            Assert.DoesNotContain("Scanner", name);
            Assert.DoesNotContain("Observer", name);
            Assert.DoesNotContain("RawDump", name);
            Assert.NotEqual("LineAppender", name);
#if !XIVFORAYS_ROUTE
            Assert.DoesNotContain("QuestNote", name); // a typed note can hold any player's name
#endif
#if !XIVFORAYS_ROUTE
            Assert.False(name.StartsWith("Route", StringComparison.Ordinal) && name != "Route", name); // the walk on the map
            Assert.DoesNotContain("PackFolder", name); // the lists on this PC; every build reads them from the server
#endif
        }
        // The commands of the built plugin itself, as its enum names them.
        var commands = metadata.TypeDefinitions.Select(metadata.GetTypeDefinition).Single(t => metadata.GetString(t.Name) == "PluginCommand")
            .GetFields().Select(f => metadata.GetString(metadata.GetFieldDefinition(f).Name)).Where(n => n != "value__");
        var notes = metadata.MethodDefinitions.Where(h => metadata.GetString(metadata.GetMethodDefinition(h).Name) == "RecordQuestNote").Count();
#if XIVFORAYS_ROUTE
        Assert.Equal(["Main", "Unknown", "Config", "Checklist", "Mark", "Tracker", "Quest"], commands);
        Assert.Equal(2, notes); // The command and the module that writes the record.
        Assert.Contains("records a short quest note", UserStrings(metadata));
#else
        Assert.Equal(["Main", "Unknown", "Config", "Checklist", "Mark", "Tracker"], commands);
        // Nothing in a release build sets the note text of a record, so no typed text can leave.
        Assert.Equal(0, notes);
        foreach (var handle in metadata.MethodDefinitions)
            Assert.DoesNotContain("QuestNote", metadata.GetString(metadata.GetMethodDefinition(handle).Name));
        Assert.DoesNotContain("quest note", UserStrings(metadata), StringComparison.OrdinalIgnoreCase);
#endif
        var drops = metadata.MethodDefinitions.Any(h => metadata.GetString(metadata.GetMethodDefinition(h).Name) is var m &&
            (m.Contains("DropRolls", StringComparison.Ordinal) || m.Contains("ListAge", StringComparison.Ordinal) || m.Contains("OwnKill", StringComparison.Ordinal)));
        // The leash line and the live tracker are in every build; FriendsSwitchTests holds that both start off for friends.
        Assert.Contains(metadata.MethodDefinitions, h => metadata.GetString(metadata.GetMethodDefinition(h).Name)
            .Contains("Tether", StringComparison.Ordinal));
        foreach (var text in new[] { "Reset line in fights", "api/live/find", "Live tracker##LiveTrackerSwitch", "https://beta.xivforays.com/live/tracker-page.json" })
            Assert.Contains(text, UserStrings(metadata));
#if !XIVFORAYS_ROUTE
        // The friends' build is given no page, and names none but the file that names it.
        var raw = System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(Path.Combine(folder.FullName, "XivForays.Plugin", "bin", "x64",
            "Release", "XivForays.Plugin.dll")));
        Assert.DoesNotContain("\u000bTrackerPage", raw); // the attribute the build of the owner gets its page in
        Assert.DoesNotContain("live/spike", raw);
        Assert.DoesNotContain("live/spike", UserStrings(metadata));
#endif
        // From 0.0.0.31 in every build: weakness signs, kill counts, what we ask for, and the list from the server.
        Assert.True(drops);
        Assert.Contains(metadata.TypeDefinitions, h => metadata.GetString(metadata.GetTypeDefinition(h).Name) == "PackFeed");
        foreach (var text in new[] { "More kills for drop statistics", "118/300", "Weakness not known. Cast Occult Libra.", "Anything new we ask for", "pack-", "https://beta.xivforays.com/live/" })
            Assert.Contains(text, UserStrings(metadata));
#if XIVFORAYS_ROUTE
        Assert.Contains("Paste a route", UserStrings(metadata)); // So the check below looks for something that is really there.
        Assert.Contains("api/live/find", UserStrings(metadata));
        foreach (var text in new[] { "drop-rolls", "Use the lists on this PC" })
            Assert.Contains(text, UserStrings(metadata));
#else
        foreach (var text in new[] { "Paste a route", "routes.json", "route-folder", "drop-rolls", "pack-test", "Use the lists on this PC" })
            Assert.DoesNotContain(text, UserStrings(metadata));
#endif
        // Job 2044C: the raw message recorder reaches the game through these. None may be named in a release build.
        foreach (var handle in metadata.MemberReferences)
        {
            var name = metadata.GetString(metadata.GetMemberReference(handle).Name);
            Assert.NotEqual("OnReceivePacket", name);
            Assert.NotEqual("get_StaticVirtualTablePointer", name);
        }
        foreach (var handle in metadata.TypeReferences)
            Assert.NotEqual("IToastGui", metadata.GetString(metadata.GetTypeReference(handle).Name));
    }

    private static string UserStrings(MetadataReader metadata)
    {
        var all = new System.Text.StringBuilder();
        // From 1: 0 is the empty handle, and starting there read nothing at all.
        for (var handle = MetadataTokens.UserStringHandle(1); !handle.IsNil; handle = metadata.GetNextHandle(handle))
            all.AppendLine(metadata.GetUserString(handle));
        return all.ToString();
    }
}
#endif
