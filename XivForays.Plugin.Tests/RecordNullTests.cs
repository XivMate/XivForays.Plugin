using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

public class RecordNullTests
{
    /// <summary>
    /// "record != null" calls the record's own comparison. For <see cref="Observation"/> its first use after a load compiles a
    /// comparison of every field and stalled the game for 50 to 100 ms. "is null" and "is not null" only look at the reference.
    /// </summary>
    [Fact]
    public void NoCodeComparesAnObservationWithTheRecordOperator()
    {
        using var file = File.OpenRead(typeof(Observation).Assembly.Location);
        using var pe = new PEReader(file);
        var metadata = pe.GetMetadataReader();
        string TypeName(TypeDefinitionHandle type) => metadata.GetString(metadata.GetTypeDefinition(type).Name);
        var banned = metadata.MethodDefinitions.Where(handle => metadata.GetMethodDefinition(handle) is var method &&
                TypeName(method.GetDeclaringType()) == nameof(Observation) &&
                metadata.GetString(method.Name) is "op_Equality" or "op_Inequality")
            .Select(handle => MetadataTokens.GetToken(handle)).ToHashSet();
        Assert.Equal(2, banned.Count);
        var callers = new List<string>();
        foreach (var handle in metadata.MethodDefinitions)
        {
            var method = metadata.GetMethodDefinition(handle);
            if (method.RelativeVirtualAddress == 0 || banned.Contains(MetadataTokens.GetToken(handle)))
                continue;
            var body = pe.GetMethodBody(method.RelativeVirtualAddress).GetILBytes()!;
            for (var i = 0; i + 5 <= body.Length; i++)
                if (body[i] == OpCodes.Call.Value && banned.Contains(BitConverter.ToInt32(body, i + 1)))
                    callers.Add(TypeName(method.GetDeclaringType()) + "." + metadata.GetString(method.Name));
        }
        // The Kugane allow list compares the whole record on purpose, only when a lockbox was opened there.
        // The one for appraisals does the same, only for a record of Gangos.
        callers.RemoveAll(name => name is "KuganeRecords.IsAllowed" or "AppraisalRecords.IsAllowed");
        Assert.True(callers.Count == 0, string.Join(Environment.NewLine, callers));
    }
}
