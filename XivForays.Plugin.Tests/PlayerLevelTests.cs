using System.Numerics;
using System.Text;
using XivMate.DataGathering.Forays.Dalamud.Core;
using Xunit;

namespace XivForays.Plugin.Tests;

public class PlayerLevelTests
{
    private const uint Pagos = ForayZones.EurekaPagos;

    private static CoverageSnapshot File(uint territory, string enemies, string more = "", string events = "") =>
        CoverageParser.Parse(Encoding.UTF8.GetBytes($$"""
            {"schemaVersion":"1.0.0","territoryId":{{territory}},"enemies":[{{enemies}}],{{more}}
             "rows":[{"key":"a","bnpcId":1,"spawn":"exact","rank":"Seen nearby","x":1,"y":2,"z":3},
                     {"key":"b","bnpcId":2,"spawn":"exact","rank":"Seen nearby","x":9,"y":2,"z":3}],"events":[{{events}}]}
            """), territory, out var error) ?? throw new InvalidOperationException(error);

    private static CollectorSession Session(uint territory, CoverageSnapshot? file)
    {
        var session = new CollectorSession { Territory = territory };
        session.SetSnapshot(file);
        session.BeginScan(1000, Vector3.Zero);
        return session;
    }

    private static string Caption(CollectorSession session, uint bnpcId, byte? forayLevel)
    {
        var id = Guid.NewGuid();
        session.Seen(id, bnpcId, 0, null, Vector3.Zero, Vector3.Zero, false, 0, "Enemy", forayLevel);
        return session.Live[id].Caption;
    }

    [Theory]
    [InlineData(ForayZones.NorthHorn, "\"knowledgeLevel\":45,\"level\":45", "Knowledge level 45")]
    [InlineData(ForayZones.SouthHorn, "\"knowledgeLevel\":1,\"level\":1", "Knowledge level 1")]
    [InlineData(ForayZones.SouthHorn, "\"knowledgeLevel\":0", "")]
    [InlineData(ForayZones.Zadnor, "\"rank\":3", "Rank III")]
    [InlineData(ForayZones.BozjanSouthernFront, "\"rank\":\"star\"", "Star rank")]
    [InlineData(Pagos, "\"elementalLevel\":29,\"level\":29", "Elemental level 29")]
    [InlineData(ForayZones.EurekaHydatos, "\"elementalLevel\":0", "")]
    public void TheFileSaysTheLevelAPlayerKnows(uint territory, string level, string text)
    {
        var file = File(territory, $$"""{"bnpcId":1,"name":"One",{{level}}}""");
        Assert.Equal(text, Session(territory, file).LevelText(file.ByKey["a"]));
    }

    [Theory]
    [InlineData(ForayZones.NorthHorn, "\"knowledgeLevel\":45", "Knowledge level: missing, walk past it")]
    [InlineData(Pagos, "\"elementalLevel\":29", "Elemental level: missing, walk past it")]
    [InlineData(ForayZones.Zadnor, "\"rank\":3", "Rank: missing")]
    public void MissingOnlyWhenTheFileCarriesLevelsAndNotThisOne(uint territory, string other, string missing)
    {
        var file = File(territory, $$"""{"bnpcId":1,"name":"One",{{other}}},{"bnpcId":2,"name":"Two","level":100}""",
            events: """{"key":"e","bnpcId":3,"spawn":"exact","rank":"Seen nearby","x":1,"y":2,"z":3}""");
        var session = Session(territory, file);
        Assert.Equal(missing, session.LevelText(file.ByKey["b"]));
        Assert.Equal("", session.LevelText(file.ByKey["e"]));

        // An older file has the engine's level only: neither shown nor taken for a gap.
        var old = File(territory, """{"bnpcId":1,"name":"One","level":100},{"bnpcId":2,"name":"Two","level":100}""");
        Assert.Equal("", Session(territory, old).LevelText(old.ByKey["b"]));
    }

    [Fact]
    public void AnEnemySeenThisSessionIsNoLongerMissing()
    {
        var file = File(ForayZones.NorthHorn, """{"bnpcId":1,"name":"One","knowledgeLevel":45},{"bnpcId":2,"name":"Two"}""");
        var session = Session(ForayZones.NorthHorn, file);
        Assert.Equal("Enemy", Caption(session, 2, null));
        Assert.Equal("Enemy", Caption(session, 2, 1));
        Assert.Equal("Knowledge level: missing, walk past it", session.LevelText(file.ByKey["b"]));
        Assert.Equal("Enemy  Knowledge level 41", Caption(session, 2, 41));
        Assert.Equal("Knowledge level 41", session.LevelText(file.ByKey["b"]));
    }

    [Fact]
    public void ALiveEnemyTakesTheFilesLevelUntilTheGameSaysIts()
    {
        var file = File(ForayZones.SouthHorn, """{"bnpcId":1,"name":"One","knowledgeLevel":1},{"bnpcId":2,"name":"Two","knowledgeLevel":7}""");
        var session = Session(ForayZones.SouthHorn, file);
        Assert.Equal("Enemy  Knowledge level 1", Caption(session, 1, 1));
        Assert.Equal("Enemy  Knowledge level 7", Caption(session, 2, null));
        Assert.Equal("Enemy  Star rank", Caption(Session(ForayZones.Zadnor, null), 1, 6));
        Assert.Equal("Enemy", Caption(Session(ForayZones.Zadnor, null), 1, 80));
        Assert.Equal("Enemy  Elemental level 29", Caption(Session(Pagos, null), 1, 29));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WhatWalksWithAPlayerGetsNoMark(bool showEvents)
    {
        var file = File(ForayZones.NorthHorn, """{"bnpcId":1,"name":"One"},{"bnpcId":2,"name":"Persistent Pot"}""", "\"notShown\":[2],",
            """{"key":"not-shown:2","bnpcId":2,"spawn":"unseen","rank":"Unwatched","x":null,"y":null,"z":null}""");
        Assert.Equal(["a"], file.Points.Select(p => p.Key));
        Assert.Empty(file.Unplaced);
        var session = Session(ForayZones.NorthHorn, file);
        session.ShowEventEnemies = showEvents;
        Caption(session, 1, null);
        Caption(session, 2, null);
        Assert.Equal([1u], session.Live.Values.Where(e => !session.Hides(e)).Select(e => e.BnpcId));
    }
}
