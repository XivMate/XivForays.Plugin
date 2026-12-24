using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using XivMate.DataGathering.Forays.Dalamud.Core;
using Xunit;

namespace XivForays.Plugin.Tests;

public class PartyKeyTests
{
    private const long Noon = 1_797_984_000 / 86_400 * 86_400 + 43_200;
    private const long Party = 1001; // Made up.

    [Fact]
    public void TheSamePartyOnTheSameDayGivesTheSameNumber()
    {
        var key = PartyKey.Of(Party, 3, Noon);
        Assert.NotNull(key);
        Assert.Equal(key, PartyKey.Of(Party, 3, Noon + 43_199));
        Assert.InRange(key.Value, 0, (1L << 53) - 1);
        Assert.NotEqual(Party, key);
    }

    [Fact]
    public void AnotherPartySizeOrDayGivesAnotherNumber()
    {
        var key = PartyKey.Of(Party, 3, Noon);
        Assert.NotEqual(key, PartyKey.Of(Party + 1, 3, Noon));
        Assert.NotEqual(key, PartyKey.Of(Party, 4, Noon));
        Assert.NotEqual(key, PartyKey.Of(Party, 3, Noon + 43_200));
    }

    // The bench: two copies of the built plugin, loaded apart as two PCs would have them, share nothing but the party.
    [Fact]
    public void TwoSeparateCopiesOfThePluginGiveTheSameNumber()
    {
        var first = OwnCopy();
        var second = OwnCopy();
        Assert.NotSame(first, second);
        foreach (var at in new[] { Noon, Noon + 43_199 })
        {
            var one = first.Invoke(null, [Party, 4, at]);
            Assert.NotNull(one);
            Assert.Equal(one, second.Invoke(null, [Party, 4, at]));
        }
        // Nothing but the party's number, its size and the time can go in: no character, home world, language, join moment or place.
        Assert.Equal("partyId,members,unixSeconds", string.Join(",", first.GetParameters().Select(p => p.Name)));
    }

    private static MethodInfo OwnCopy()
    {
        var copy = new AssemblyLoadContext(null).LoadFromAssemblyPath(PluginFile());
        return copy.GetType(typeof(PartyKey).FullName!, true)!.GetMethod(nameof(PartyKey.Of), BindingFlags.Public | BindingFlags.Static)!;
    }

    // What the plugin hands to that function, read from the built file: of the party only its number and size, and of the rest
    // only the clock. Reading a member (its place, id, name or world) or anything about the own character shows up here.
    [Fact]
    public void NothingAboutThePlayerEntersTheNumber()
    {
        using var file = File.OpenRead(PluginFile());
        using var pe = new PEReader(file);
        var md = pe.GetMetadataReader();
        var method = md.MethodDefinitions.Select(md.GetMethodDefinition).Single(m =>
            md.GetString(m.Name) == "PartyKey" && md.GetString(md.GetTypeDefinition(m.GetDeclaringType()).Name) == "GameClock");
        var code = pe.GetMethodBody(method.RelativeVirtualAddress).GetILBytes()!;
        var called = new List<string>();
        for (var i = 0; i + 5 <= code.Length; i++)
        {
            if (code[i] is not (0x28 or 0x6F)) // call, callvirt
                continue;
            var token = BitConverter.ToInt32(code, i + 1);
            var row = token & 0xFFFFFF;
            if (token >> 24 == 0x0A && row >= 1 && row <= md.GetTableRowCount(TableIndex.MemberRef))
                called.Add(md.GetString(md.GetMemberReference(MetadataTokens.MemberReferenceHandle(row)).Name));
            else if (token >> 24 == 0x06 && row >= 1 && row <= md.MethodDefinitions.Count)
                called.Add(md.GetString(md.GetMethodDefinition(MetadataTokens.MethodDefinitionHandle(row)).Name));
        }
        Assert.Equal(new[] { "Of", "ToUnixTimeMilliseconds", "get_HasValue", "get_Length", "get_PartyId", "get_UtcNow", "GetValueOrDefault" }
            .Order(StringComparer.Ordinal), called.Where(n => n != ".ctor").Distinct().Order(StringComparer.Ordinal));
    }

    private static string PluginFile([CallerFilePath] string here = "") => Path.GetFullPath(
        Path.Combine(Path.GetDirectoryName(here)!, "..", "XivForays.Plugin", "bin", "x64", "Release", "XivForays.Plugin.dll"));

    // A server day ends at midnight UTC: the last second before it and the first after it give two numbers for one party.
    [Fact]
    public void AroundMidnightUtcOnePartyHasTwoNumbers()
    {
        const long midnight = 1_797_984_000 / 86_400 * 86_400 + 86_400;
        var before = PartyKey.Of(Party, 3, midnight - 1);
        var after = PartyKey.Of(Party, 3, midnight);
        Assert.NotEqual(before, after);
        Assert.Equal(before, PartyKey.Of(Party, 3, midnight - 86_400));
        Assert.Equal(after, PartyKey.Of(Party, 3, midnight + 86_399));
    }

    [Fact]
    public void SoloOrNoPartyNumberGivesNone()
    {
        Assert.Null(PartyKey.Of(0, 3, Noon));
        Assert.Null(PartyKey.Of(Party, 0, Noon));
        Assert.Null(PartyKey.Of(Party, 1, Noon));
        Assert.Null(PartyKey.Of(Party, 9, Noon));
    }
}
