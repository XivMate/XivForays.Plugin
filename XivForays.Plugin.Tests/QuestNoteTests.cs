#if XIVFORAYS_DEV
using XivMate.DataGathering.Forays.Dalamud.Core;
using Xunit;

namespace XivForays.Plugin.Tests;

/// <summary>Kind 31 quest note: parsing, redaction, the literal target token and the length cap.</summary>
public class QuestNoteTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("config")]
    [InlineData("questing hard")]
    [InlineData("mark 1 2")]
    public void OtherArgumentsAreNotANote(string? args) => Assert.Null(QuestNote.Parse(args));

    [Theory]
    [InlineData("quest", "")]
    [InlineData("  QUEST   Going to speak to <t> ", "Going to speak to <t>")]
    public void TextAfterTheVerbIsTaken(string args, string expected) => Assert.Equal(expected, QuestNote.Parse(args));

    [Fact]
    public void LocalNameInEveryFormIsReplaced()
    {
        var note = QuestNote.Prepare("Aria Test said hi, aria waved, then TEST left", "Aria Test", []);
        Assert.Equal("<player> said hi, <player> waved, then <player> left", note.Text);
        Assert.DoesNotContain("Aria", note.Text);
    }

    [Fact]
    public void OtherPlayerNamesAreOnlyACategory()
    {
        var note = QuestNote.Prepare("Talk to Bob Other near Bob", "Aria Test", ["Bob Other"]);
        Assert.Equal("Talk to <other player> near <other player>", note.Text);
    }

    [Fact]
    public void TargetTokenIsKeptAndFlagged()
    {
        var note = QuestNote.Prepare("Going to speak to <t>", "Aria Test", ["T Person"]);
        Assert.Equal("Going to speak to <t>", note.Text);
        Assert.True(note.HadTargetToken);
    }

    [Fact]
    public void ExpandedTargetNameIsNotFlaggedAndAPlayerNameIsRedacted()
    {
        var npc = QuestNote.Prepare("Going to speak to Wilhelmina", "Aria Test", []);
        Assert.False(npc.HadTargetToken);
        Assert.Equal("Going to speak to Wilhelmina", npc.Text);
        var player = QuestNote.Prepare("Going to speak to Bob Other", "Aria Test", ["Bob Other"]);
        Assert.Equal("Going to speak to <other player>", player.Text);
    }

    [Fact]
    public void LongNotesAreCappedWithoutCuttingAPlaceholder()
    {
        var note = QuestNote.Prepare(new string('a', QuestNote.TextLimit - 3) + " Aria", "Aria", []);
        Assert.True(note.Text.Length <= QuestNote.TextLimit);
        Assert.DoesNotContain("<pla", note.Text);
        Assert.Equal(QuestNote.TextLimit, QuestNote.Prepare(new string('b', 500), "Aria", []).Text.Length);
    }

    [Theory]
    [InlineData(1, "Never type player names")]
    [InlineData(2, "Never type player names")]
    [InlineData(1, "recorded")]
    [InlineData(2, "use /xivforays quest")]
    [InlineData(3, "not recording")]
    public void ReplyIsLocalAndPlain(int outcome, string part) => Assert.Contains(part, QuestNote.Reply((QuestNoteOutcome)outcome));
}
#endif
