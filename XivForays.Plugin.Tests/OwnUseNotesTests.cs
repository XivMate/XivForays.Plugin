using System.Text;
using System.Text.Json;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;
using Xunit;

namespace XivForays.Plugin.Tests;

public class OwnUseNotesTests
{
    private const uint Assassination = 23914, LostDeath = 20719, Foe = 0x40001234;

    private static Observation Here => new()
    {
        ObservedAtMs = 1_800_000_000_000, VisitId = Guid.Parse("4463f91b-5bd4-4d59-8830-261375699a11"),
        TerritoryId = ForayZones.BozjanSouthernFront, MapId = 606
    };

    private static UseEnemy Enemy => new(9999, 80, 3, 213120, 426240, 1, 2, 3, 1.5f);
    private static UsePlayer Player => new(4, 5, 6, -1.5f, 2324, 2);

    // As the raw recordings hold them: damage is type 3, the user's own heal and essence buff carry the bit 0x80.
    private static readonly UseEffect Hit = new(3, 5000, 0, 0), Kill = new(57, 0, 0, 0), None = new(2, 0, 0, 0),
        Miss = new(1, 0, 0, 0), OwnHeal = new(4, 900, 0, 0x80), OwnBuff = new(15, 0, 0, 0x80);

    private static Observation Use(uint action, params UseEffect[] effects) =>
        new OwnUseNotes(true).Use(Here, action, 77, effects, Enemy, Player)!;

    [Fact]
    public void KilledNoEffectMissAndDamageOnlyAreToldApart()
    {
        Assert.Equal((OwnUseNotes.Killed, 5000u), Said(Use(Assassination, Hit, OwnHeal, Kill, OwnBuff)));
        Assert.Equal((OwnUseNotes.NoEffect, 5000u), Said(Use(Assassination, Hit, None)));
        Assert.Equal((OwnUseNotes.Missed, 0u), Said(Use(LostDeath, Miss)));
        Assert.Equal((OwnUseNotes.DamageOnly, 5000u), Said(Use(Assassination, Hit, OwnHeal)));
        Assert.Equal((OwnUseNotes.Killed, 0u), Said(Use(LostDeath, Kill)));
        Assert.Null(Use(LostDeath).UseResult);
        // Damage over 65535 carries its high byte beside it.
        Assert.Equal(70000u, Use(Assassination, new UseEffect(3, 4464, 1, 0x40)).UseDamage);
        Assert.Equal(new uint[] { 3, 57 }, Use(Assassination, Hit, OwnHeal, Kill).UseEffects);

        static (byte, uint) Said(Observation o) => (o.UseResult!.Value, o.UseDamage!.Value);
    }

    [Fact]
    public void TheUseCarriesEnemyAndOwnStateAsNumbers()
    {
        var note = Use(Assassination, Hit);
        Assert.Equal((ObservationKind.OwnUse, Assassination, 77u, 9999u), (note.Kind, note.ActionId!.Value, note.UseSequence!.Value, note.GameId!.Value));
        Assert.Equal((213120u, 426240u, (byte)80), (note.EnemyHp!.Value, note.EnemyMaxHp!.Value, note.EnemyCombatLevel!.Value));
        Assert.Equal((1f, 2f, 3f, 1.5f), (note.X!.Value, note.Y!.Value, note.Z!.Value, note.EnemyRotation!.Value));
        Assert.Equal((4f, 5f, 6f, -1.5f), (note.PlayerX!.Value, note.PlayerY!.Value, note.PlayerZ!.Value, note.PlayerRotation!.Value));
        Assert.Equal((2324u, (ushort)2), (note.EssenceStatusId!.Value, note.EssenceParam!.Value));
        Assert.Null(note.EnemyElementalLevel);
        var eureka = new OwnUseNotes(true).Use(Here with { TerritoryId = ForayZones.EurekaHydatos }, 13007, 1, [Hit], Enemy,
            Player with { EssenceStatusId = 0 })!;
        Assert.Equal((byte)3, eureka.EnemyElementalLevel);
        Assert.Null(eureka.EssenceStatusId);
        Assert.Null(eureka.EssenceParam);
    }

    [Fact]
    public void AnEnemyGoneFromViewKeepsItsUseAndOtherActionsGiveNothing()
    {
        var note = new OwnUseNotes(true).Use(Here, LostDeath, 5, [Kill], null, Player)!;
        Assert.Equal((OwnUseNotes.Killed, (uint?)null, (uint?)null), (note.UseResult!.Value, note.GameId, note.EnemyHp));
        Assert.Null(new OwnUseNotes(true).Use(Here, 7, 5, [Kill], Enemy, Player));
        Assert.Null(new OwnUseNotes(false).Use(Here, LostDeath, 5, [Kill], Enemy, Player));
        Assert.All(new uint[] { 23914, 20719, 12971, 13007 }, id => Assert.True(OwnUseNotes.IsWatched(id)));
        Assert.All(new uint[] { 2311, 2317, 2324, 2325, 2434, 2439 }, id => Assert.True(OwnUseNotes.IsEssence(id)));
        Assert.All(new uint[] { 1641, 2310, 2326, 2346, 2355, 2440 }, id => Assert.False(OwnUseNotes.IsEssence(id)));
    }

    private static Observation? See(OwnUseNotes notes, long now, uint hp, bool inView = true) =>
        notes.See(0, inView ? 100UL : 0UL, inView ? 9999u : 0u, hp, now, () => Here);

    private static OwnUseNotes Watching()
    {
        var notes = new OwnUseNotes(true);
        notes.Watch(Foe, 100, 9999, Assassination, 77, 213120, 1000);
        return notes;
    }

    [Fact]
    public void ADeathWithinFiveSecondsIsTold()
    {
        var notes = Watching();
        Assert.Null(See(notes, 1100, 213120));
        Assert.Null(See(notes, 1400, 208120) );
        var note = See(notes, 3700, 0)!;
        Assert.Equal((ObservationKind.OwnUseEnd, OwnUseNotes.EndDied, 2700u), (note.Kind, note.UseEnd!.Value, note.UseEndMs!.Value));
        // The first other health after the use checks the health before it.
        Assert.Equal((208120u, 400u, 77u, 9999u), (note.UseHpNext!.Value, note.UseHpNextMs!.Value, note.UseSequence!.Value, note.GameId!.Value));
        Assert.Equal(0u, notes.EntityAt(0));
        Assert.Null(See(notes, 3800, 0));
    }

    [Fact]
    public void TheDeathMessageAloneCountsAndALaterOneDoesNot()
    {
        var notes = Watching();
        notes.Death(Foe, 1900);
        var note = See(notes, 1910, 0, inView: false)!;
        Assert.Equal((OwnUseNotes.EndDied, 900u, (uint?)null), (note.UseEnd!.Value, note.UseEndMs!.Value, note.UseHpNext));

        var late = Watching();
        late.Death(Foe, 6001);
        Assert.Equal(OwnUseNotes.EndAlive, See(late, 6002, 208120)!.UseEnd);
    }

    [Fact]
    public void AliveAfterFiveSecondsOrOutOfView()
    {
        var notes = Watching();
        Assert.Null(See(notes, 5999, 213120));
        Assert.Equal((OwnUseNotes.EndAlive, 5000u), (See(notes, 6000, 213120)!.UseEnd!.Value, 5000u));
        var gone = Watching();
        var note = See(gone, 1200, 0, inView: false)!;
        Assert.Equal((OwnUseNotes.EndLeftView, 200u), (note.UseEnd!.Value, note.UseEndMs!.Value));
    }

    [Fact]
    public void SeveralEnemiesAreFollowedApartAndLeavingTheZoneDropsOnlyTheFollowUp()
    {
        var notes = Watching();
        notes.Watch(Foe + 1, 200, 8888, LostDeath, 78, 100, 1000);
        notes.Death(Foe + 1, 1500);
        Assert.Equal(78u, notes.See(1, 200, 8888, 0, 2600, () => Here)!.UseSequence);
        Assert.Equal(Foe, notes.EntityAt(0));
        notes.Clear();
        Assert.Equal(0u, notes.EntityAt(0));
    }

    [Fact]
    public void AnUnTickedZoneUploadsNeitherRecord()
    {
        var use = Use(Assassination, Hit);
        var unticked = UploadScope.Everything with { Bozja = false };
        Assert.False(unticked.Allows(use));
        Assert.False(unticked.Allows(use with { Kind = ObservationKind.OwnUseEnd }));
        Assert.True(UploadScope.Everything.Allows(use));
    }

    [Fact]
    public void BothRecordsAreSmall()
    {
        var notes = Watching();
        notes.Death(Foe, 1900);
        foreach (var record in new[] { Use(Assassination, Hit, OwnHeal, Kill, OwnBuff), See(notes, 1910, 0, false)! })
            Assert.InRange(Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(record, ObservationJson.Options)), 1, 700);
    }
}
