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
            Assert.DoesNotContain("QuestNote", name); // a typed note can hold any player's name
#if !XIVFORAYS_ROUTE
            Assert.DoesNotContain("LiveTracker", name); // the live tracker, until its release is decided
#endif
#if !XIVFORAYS_ROUTE
            Assert.False(name.StartsWith("Route", StringComparison.Ordinal) && name != "Route", name); // the walk on the map
            Assert.DoesNotContain("PackFolder", name); // the lists on this PC; every build reads them from the server
            Assert.DoesNotContain("Tether", name); // the reset warning
#endif
        }
        // Nothing in a release build sets the note text of a record, so no typed text can leave.
        foreach (var handle in metadata.MethodDefinitions)
            Assert.DoesNotContain("QuestNote", metadata.GetString(metadata.GetMethodDefinition(handle).Name));
        var drops = metadata.MethodDefinitions.Any(h => metadata.GetString(metadata.GetMethodDefinition(h).Name) is var m &&
            (m.Contains("DropRolls", StringComparison.Ordinal) || m.Contains("ListAge", StringComparison.Ordinal) || m.Contains("OwnKill", StringComparison.Ordinal)));
        Assert.DoesNotContain("/xivforays quest", UserStrings(metadata));
        var tether = metadata.MethodDefinitions.Any(h => metadata.GetString(metadata.GetMethodDefinition(h).Name)
            .Contains("Tether", StringComparison.Ordinal));
#if XIVFORAYS_ROUTE
        Assert.True(tether);
        Assert.Contains("Reset line in fights", UserStrings(metadata));
#else
        Assert.False(tether);
        Assert.DoesNotContain("Reset line", UserStrings(metadata));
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
        Assert.DoesNotContain("api/live", UserStrings(metadata));
        foreach (var text in new[] { "Paste a route", "routes.json", "route-folder", "drop-rolls", "pack-test", "Use the lists on this PC" })
            Assert.DoesNotContain(text, UserStrings(metadata));
        Assert.DoesNotContain(metadata.MemberReferences, h => metadata.GetString(metadata.GetMemberReference(h).Name) == "GetClipboardText");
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
