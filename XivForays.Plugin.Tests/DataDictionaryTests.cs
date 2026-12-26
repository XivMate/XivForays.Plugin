using System.Text.RegularExpressions;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

/// <summary>docs/DATA_DICTIONARY.md is kept with every revision: no kind and no field without an entry.</summary>
public partial class PayloadPrivacyTests
{
    [Fact]
    public void TheDataDictionaryHoldsEveryKindEveryFieldAndTheCurrentRevision()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(folder.FullName, "XivForays.Plugin.sln")))
            folder = folder.Parent ?? throw new InvalidOperationException("Missing solution root");
        var text = File.ReadAllText(Path.Combine(folder.FullName, "docs", "DATA_DICTIONARY.md")).ReplaceLineEndings("\n");
        Assert.Contains($"**Up to date with capture revision {ContextRules.CaptureRevision}.**", text);

        static HashSet<string> Fields(string part) => Regex.Matches(part, "`(\\w+)`").Select(m => m.Groups[1].Value).ToHashSet();
        var shared = Regex.Matches(text, @"^\*\*(\w+)\.\*\* (.*)$", RegexOptions.Multiline).ToDictionary(m => m.Groups[1].Value, m => Fields(m.Groups[2].Value));
        foreach (var kind in Enum.GetValues<ObservationKind>())
        {
            var entry = Regex.Match(text, $@"^### {(int)kind} {kind}: (?<body>.*?)(?=^### |\z)", RegexOptions.Multiline | RegexOptions.Singleline).Groups["body"].Value;
            string Line(string name)
            {
                var line = Regex.Match(entry, $@"^- \*\*{name}:\*\* (.+)$", RegexOptions.Multiline);
                Assert.True(line.Success, $"{kind}: {name} is missing in docs/DATA_DICTIONARY.md");
                return line.Groups[1].Value;
            }

            foreach (var name in new[] { "Since", "Known faults", "Use" })
                Line(name);
            var listed = Fields(Line("Own fields"));
            foreach (var name in Line("Shared fields").Split(", "))
                listed.UnionWith(shared[name]);
#if !(XIVFORAYS_DEV || XIVFORAYS_ROUTE)
            listed.Remove("weakness"); // the maintainer's own builds only
#endif
            var sent = Names(Reviewed(kind)).Select(path => Regex.Match(path, @"^\w+").Value).ToHashSet();
            Assert.True(sent.SetEquals(listed), $"{kind}: {string.Join(", ", sent.Except(listed).Select(n => "+" + n).Concat(listed.Except(sent).Select(n => "-" + n)))}");
        }
    }
}
