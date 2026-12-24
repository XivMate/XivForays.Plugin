using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using Xunit;

namespace XivForays.Plugin.Tests;

/// <summary>
/// The plugin leaves nothing on the player's PC but the settings Dalamud saves for it. Checked on the built plugin
/// itself: which of its types can reach a file, a folder, the registry, another program or the plugin's folder at all.
/// Build the solution first.
/// </summary>
public class NoFilesTests
{
#if XIVFORAYS_ROUTE
    // The maintainer's walk on the map: reads the walks, keeps the name of their folder. DropRollsFolder only reads.
    // Not in the friends build.
    private static string[] Route => ["DropRollsFolder", "RouteOnMap"];
#else
    private static string[] Route => [];
#endif

#if XIVFORAYS_DEV
    // The maintainer's own capture tools, which the friends build does not contain. CoverageFeed only reads.
    private static readonly string[] MayTouchFiles = ["CoverageFeed", "LineAppender", "ObserverFiles", "Plugin", .. Route];
    private static readonly string[] FilesHere = ["LineAppender", "ObserverFiles"];
#else
    private static readonly string[] MayTouchFiles = Route;
    private static readonly string[] FilesHere = [];
#endif

    // System.IO types that never touch a disk by themselves.
    private static readonly HashSet<string> InMemory =
        ["Stream", "MemoryStream", "UnmanagedMemoryStream", "TextReader", "TextWriter", "StringReader", "StringWriter", "Path", "SeekOrigin",
         "BinaryPrimitives", "IOException", "EndOfStreamException", "InvalidDataException"];

    [Fact]
    public void NothingInThePluginCanWriteAFileBesidesTheSettings()
    {
        var (touching, savesSettings) = Scan(PluginPath());
        Assert.Equal(MayTouchFiles.Order(StringComparer.Ordinal), touching.Keys.Order(StringComparer.Ordinal));
        foreach (var type in FilesHere) // proof that the scan finds a writer when there is one
            Assert.Contains(touching[type], m => m is "File.AppendAllText" or "FileStream..ctor");
        // The only libraries in the package.
        foreach (var library in Directory.GetFiles(Path.GetDirectoryName(PluginPath())!, "Microsoft.*.dll"))
            Assert.Empty(Scan(library).Touching);
        // Writing the settings stays the only exception: Configuration.Save and the overlay migration in Plugin.
        Assert.Equal(["Configuration", "Plugin"], savesSettings);
    }

    private static string PluginPath()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(folder.FullName, "XivForays.Plugin.sln")))
            folder = folder.Parent ?? throw new InvalidOperationException("Missing solution root");
        return Path.Combine(folder.FullName, "XivForays.Plugin", "bin", "x64", "Release", "XivForays.Plugin.dll");
    }

    internal static (Dictionary<string, SortedSet<string>> Touching, string[] SavesSettings) Scan(string path)
    {
        using var file = File.OpenRead(path);
        using var pe = new PEReader(file);
        var md = pe.GetMetadataReader();

        string? Risk(MemberReference member, out bool settings)
        {
            settings = false;
            if (member.Parent.Kind != HandleKind.TypeReference)
                return null;
            var type = md.GetTypeReference((TypeReferenceHandle)member.Parent);
            var (space, name, called) = (md.GetString(type.Namespace), md.GetString(type.Name), md.GetString(member.Name));
            settings = called == "SavePluginConfig";
            // The folder is made by Dalamud when a plugin asks for it.
            var risky = space == "System.IO" && (!InMemory.Contains(name) || called == "GetTempFileName") || space.StartsWith("System.IO.", StringComparison.Ordinal) ||
                        space.StartsWith("Microsoft.Win32", StringComparison.Ordinal) || name == "ProcessStartInfo" || name == "Process" && called == "Start" ||
                        space.StartsWith("Dalamud", StringComparison.Ordinal) && (called.Contains("ConfigDirectory", StringComparison.Ordinal) ||
                            called.Contains("ConfigFile", StringComparison.Ordinal) || called.Contains("AssemblyLocation", StringComparison.Ordinal));
            return risky ? name + "." + called : null;
        }

        var risks = new Dictionary<int, string>();
        var saving = new HashSet<int>();
        foreach (var handle in md.MemberReferences)
        {
            var risk = Risk(md.GetMemberReference(handle), out var settings);
            if (risk != null)
                risks[MetadataTokens.GetToken(handle)] = risk;
            if (settings)
                saving.Add(MetadataTokens.GetToken(handle));
        }

        var touching = new Dictionary<string, SortedSet<string>>();
        var savers = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var handle in md.MethodDefinitions)
        {
            var method = md.GetMethodDefinition(handle);
            var owner = method.GetDeclaringType();
            while (md.GetTypeDefinition(owner).GetDeclaringType() is { IsNil: false } outer) // lambdas and async code
                owner = outer;
            var name = md.GetString(md.GetTypeDefinition(owner).Name);
            void Add(string what) => (touching.TryGetValue(name, out var set) ? set : touching[name] = []).Add(what);

            if ((method.Attributes & System.Reflection.MethodAttributes.PinvokeImpl) != 0 &&
                md.GetString(method.GetImport().Name) is var import &&
                (import.Contains("File", StringComparison.OrdinalIgnoreCase) || import.Contains("Directory", StringComparison.OrdinalIgnoreCase)))
                Add("import " + import);
            if (method.RelativeVirtualAddress == 0)
                continue;
            // Every position is tried, so nothing is missed; a token of these members in other bytes is as good as impossible.
            var il = pe.GetMethodBody(method.RelativeVirtualAddress).GetILBytes()!;
            for (var i = 0; i + 4 <= il.Length; i++)
            {
                var token = BitConverter.ToInt32(il, i);
                if (risks.TryGetValue(token, out var what))
                    Add(what);
                if (saving.Contains(token))
                    savers.Add(name);
            }
        }
        return (touching, savers.ToArray());
    }
}
