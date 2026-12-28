using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace XivForays.Plugin.Tests;

/// <summary>
/// Holds docs/OWN_BUILD.md: everything a published build leaves out is on that list. Every #if of the plugin, and every
/// conditional part of its project file, has a line in docs/OWN_BUILD_PLACES.txt under an entry of the list. A place is named
/// by file, condition and the first line it wraps ("whole file" where it wraps the file), never by a line number.
/// </summary>
public class OwnBuildListTests
{
    private const string Project = "XivForays.Plugin.csproj";

    [Fact]
    public void EveryIfBelongsToAnEntryOfTheList()
    {
        var root = Root();
        var entries = Entries(File.ReadAllLines(Path.Combine(root, "docs", "OWN_BUILD.md")));
        var listed = Places(File.ReadAllLines(Path.Combine(root, "docs", "OWN_BUILD_PLACES.txt")));
        var problems = Compare(InCode(Path.Combine(root, "XivForays.Plugin")), entries, listed);
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [Fact]
    public void AMadeUpIfOrAnEmptyEntryIsTold()
    {
        string[] file = ["class A {", "#if XIVFORAYS_ROUTE", "    // why", "    int made;", "#else", "    int other;", "#endif", "}"];
        var found = Ifs("Core/A.cs", file).ToList();
        Assert.Equal(["Core/A.cs | XIVFORAYS_ROUTE | int made;"], found);
        Assert.Equal(["B.cs | DEV | whole file"], Ifs("B.cs", ["#if DEV", "int b;", "#endif"]));

        Assert.Contains("not on the list", Assert.Single(Compare(found, [], [])));
        Assert.Contains("no longer in the code", Assert.Single(Compare([], ["a"], [("a", found[0])])));
        Assert.Contains("no place", Assert.Single(Compare([], ["a"], [])));
        Assert.Contains("no entry", Assert.Single(Compare(found, [], [("a", found[0])])));
        Assert.Empty(Compare(found, ["a"], [("a", found[0])]));
    }

    private static List<string> Compare(IEnumerable<string> code, List<string> entries, List<(string Entry, string Place)> listed)
    {
        var problems = new List<string>();
        var left = listed.Select(l => l.Place).ToList();
        foreach (var place in code)
            if (!left.Remove(place)) // Two of the same need two lines.
                problems.Add($"This #if place is not on the list: \"{place}\". If friends should have it too, take the #if away. " +
                             "If only the maintainer's build should have it, add this line under its entry in docs/OWN_BUILD_PLACES.txt, " +
                             "and a new entry with its reason in docs/OWN_BUILD.md if none fits.");
        foreach (var place in left)
            problems.Add($"On the list but no longer in the code: \"{place}\". Delete the line in docs/OWN_BUILD_PLACES.txt.");
        foreach (var entry in entries.Where(e => listed.All(l => l.Entry != e)))
            problems.Add($"The entry \"{entry}\" has no place in the code. Delete it from docs/OWN_BUILD.md.");
        foreach (var entry in listed.Select(l => l.Entry).Distinct().Where(e => !entries.Contains(e)))
            problems.Add($"Places stand under \"{entry}\", which has no entry in docs/OWN_BUILD.md. Add the entry with its reason.");
        return problems;
    }

    // An entry is a line "- **id**: ..." of the list.
    private static List<string> Entries(string[] lines) =>
        lines.Select(l => Regex.Match(l, @"^- \*\*([a-z-]+)\*\*")).Where(m => m.Success).Select(m => m.Groups[1].Value).ToList();

    private static List<(string Entry, string Place)> Places(string[] lines)
    {
        var listed = new List<(string, string)>();
        var entry = "";
        foreach (var line in lines.Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith('#')))
            if (line.StartsWith('['))
                entry = line.Trim('[', ']');
            else
                listed.Add((entry, line));
        return listed;
    }

    private static IEnumerable<string> InCode(string plugin)
    {
        foreach (var path in Directory.GetFiles(plugin, "*.cs", SearchOption.AllDirectories)
                     .Select(p => Path.GetRelativePath(plugin, p).Replace('\\', '/')).Order(StringComparer.Ordinal))
        {
            if (path.StartsWith("bin/", StringComparison.Ordinal) || path.StartsWith("obj/", StringComparison.Ordinal))
                continue;
            foreach (var place in Ifs(path, File.ReadAllLines(Path.Combine(plugin, path))))
                yield return place;
        }

        foreach (var element in XDocument.Load(Path.Combine(plugin, Project)).Descendants().Where(e => e.Attribute("Condition") != null))
        {
            var parts = element.DescendantsAndSelf().Select(e => Squeeze(e.Name.LocalName + " " +
                ((string?)e.Attribute("Include") ?? (string?)e.Attribute("Remove") ?? (string?)e.Attribute("Name") ?? (e.HasElements ? "" : e.Value))));
            yield return $"{Project} | {Squeeze(element.Attribute("Condition")!.Value)} | {string.Join(", ", parts)}";
        }
    }

    private static IEnumerable<string> Ifs(string path, string[] lines)
    {
        for (var i = 0; i < lines.Length; i++)
        {
            var open = Regex.Match(lines[i], @"^\s*#\s*(if|elif)\b(.*)");
            if (!open.Success)
                continue;
            string? first = null;
            var (depth, end, otherwise) = (0, -1, false);
            for (var j = i + 1; j < lines.Length && end < 0; j++)
            {
                var word = Regex.Match(lines[j], @"^\s*#\s*(if|elif|else|endif)\b").Groups[1].Value;
                if (word == "if")
                    depth++;
                else if (word == "endif" && depth == 0)
                    end = j;
                else if (word == "endif")
                    depth--;
                else if (word.Length > 0 && depth == 0)
                    otherwise = true;
                var text = lines[j].Trim();
                if (first == null && !otherwise && end < 0 && text.Length > 0 && !text.StartsWith("//", StringComparison.Ordinal) &&
                    !text.StartsWith('#') && text is not ("{" or "}" or "(" or ")" or "};"))
                    first = Squeeze(text);
            }

            var whole = end >= 0 && lines.Take(i).Concat(lines.Skip(end + 1)).All(string.IsNullOrWhiteSpace);
            yield return $"{path} | {Squeeze(Regex.Replace(open.Groups[2].Value, "//.*", ""))} | {(whole ? "whole file" : first ?? "(nothing)")}";
        }
    }

    private static string Squeeze(string text)
    {
        var one = Regex.Replace(text, @"\s+", " ").Trim();
        return one.Length <= 100 ? one : one[..100].TrimEnd();
    }

    private static string Root()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(folder.FullName, "XivForays.Plugin.sln")))
            folder = folder.Parent ?? throw new InvalidOperationException("Missing solution root");
        return folder.FullName;
    }
}
