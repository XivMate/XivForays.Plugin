using XivMate.DataGathering.Forays.Dalamud.Core;
using Xunit;

namespace XivForays.Plugin.Tests;

/// <summary>
/// What each build form knows after /xivforays: run once per form (-p:XivForaysDev, -p:RouteOnMap). FriendsAssemblyTests reads the
/// same list out of the built plugin, and the plugin does not compile when a command on it has no answer.
/// </summary>
public class PluginCommandsTests
{
#if XIVFORAYS_DEV
    private const string Words = "config checklist mark tracker quest observer";
#elif XIVFORAYS_ROUTE
    private const string Words = "config checklist mark tracker quest";
#else
    private const string Words = "config checklist mark tracker";
#endif

    [Fact]
    public void ThisBuildKnowsExactlyTheseAndNamesThemAll()
    {
        Assert.Equal(Words, string.Join(' ', PluginCommands.Known.Select(k => k.Word)));
        Assert.Equal(Enum.GetValues<PluginCommand>().Except([PluginCommand.Main, PluginCommand.Unknown]), PluginCommands.Known.Select(k => k.Command));
        foreach (var known in PluginCommands.Known)
        {
            Assert.Equal(known.Command, PluginCommands.Read($"  {known.Word.ToUpperInvariant()} "));
            Assert.Equal(known.After.Length > 0 ? known.Command : PluginCommand.Unknown, PluginCommands.Read(known.Word + " and more"));
            Assert.Contains("/xivforays " + known.Word, PluginCommands.Help);
            Assert.Contains("/xivforays " + known.Word, PluginCommands.UnknownReply);
        }
        Assert.DoesNotContain('\n', PluginCommands.UnknownReply);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void NothingTypedIsTheMainWindow(string? args) => Assert.Equal(PluginCommand.Main, PluginCommands.Read(args));

    [Theory]
    [InlineData("qest go to the scholar")]
    [InlineData("questing hard")]
    [InlineData("help")]
#if !XIVFORAYS_OWN
    [InlineData("quest go to the scholar")]
#endif
#if !XIVFORAYS_DEV
    [InlineData("observer on")]
#endif
    public void AWordNobodyKnowsIsToldAndNotTakenForTheWindow(string args) => Assert.Equal(PluginCommand.Unknown, PluginCommands.Read(args));
}
