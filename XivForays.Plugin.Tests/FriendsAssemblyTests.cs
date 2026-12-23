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
        var zoneHook = false;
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
            zoneHook |= name == "ZoneServerHook";
        }
        Assert.True(zoneHook);
        // Nothing in a release build sets the note text of a record, so no typed text can leave.
        foreach (var handle in metadata.MethodDefinitions)
            Assert.DoesNotContain("QuestNote", metadata.GetString(metadata.GetMethodDefinition(handle).Name));
        Assert.DoesNotContain("/xivforays quest", UserStrings(metadata));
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
        for (var handle = MetadataTokens.UserStringHandle(0); !handle.IsNil; handle = metadata.GetNextHandle(handle))
            all.AppendLine(metadata.GetUserString(handle));
        return all.ToString();
    }
}
#endif
