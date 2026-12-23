using System;
using System.Numerics;
using Dalamud.Game.Chat;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Lumina.Text.ReadOnly;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Models;

namespace XivMate.DataGathering.Forays.Dalamud.Gathering;

internal sealed partial class ForaySignalModule
{
    private readonly BunnyCofferMatcher coffers = new();
    private readonly BunnyNoticePairing bunnyNotices = new();
    private readonly PotHunt potHunt = new();
    private bool bunnyScope;
    private Guid bunnyVisit;
    private uint bunnyTerritory;
    private int bunnyRecordingVersion;

    private void NoteBunnyRow(ILogMessage message, Vector3 position, long mono)
    {
        var row = message.LogMessageId;
        var parameters = new int[FieldworkRows.CarrotNoticeMaxParams];
        var count = 0;
        for (var i = 0; i < message.ParameterCount && count < parameters.Length; i++)
            if (message.TryGetIntParameter(i, out var value))
                parameters[count++] = value;
        var context = observations.GetContext();
        if (BunnyNotice.Structured(context, mono, position, row, parameters[..count]) is { } notice)
            NoteBunnyNotice(notice);
    }

    private void NoteBunnyFallback(ReadOnlySeString message, Vector3 position)
    {
        var mono = Environment.TickCount64;
        var text = message.ExtractText();
        var cofferFound = EnglishNotices.IsCofferFound(text);
        var hint = cofferFound ? null : EnglishNotices.CarrotHint(text);
        if (!cofferFound && hint == null)
            return;

        if (BunnyNotice.Fallback(observations.GetContext(), mono, position, cofferFound, hint) is { } notice)
            NoteBunnyNotice(notice);
    }

    private void NoteBunnyNotice(BunnyNotice notice)
    {
        FollowBunnyScope(notice.Context, notice.MonoMs);
        bunnyNotices.Note(notice, RecordBunnyNotice);
    }

    private void SamplePotBuff(Observation context, IPlayerCharacter player, long mono)
    {
        var present = false;
        foreach (var status in player.StatusList)
            if (status.StatusId == PotHunt.BuffStatusId)
                present = true;
        potHunt.Buff(context.VisitId, present, mono);
    }

    private void RecordBunnyNotice(BunnyNotice notice)
    {
        notice = potHunt.Stamp(notice);
        if (notice.HintLevel == null)
            coffers.Found(notice.Context, notice.MonoMs, Emit);
        else
            Emit(notice.CarrotRecord());
    }

    private void FollowBunnyScope(Observation context, long mono)
    {
        PrepareBunnyScope(mono);
        if (bunnyScope)
            return;

        bunnyScope = true;
        bunnyVisit = context.VisitId;
        bunnyTerritory = context.TerritoryId;
        bunnyRecordingVersion = forayService.RecordingVersion;
    }

    private void PrepareBunnyScope(long mono)
    {
        if (!bunnyScope)
            return;
        var allowed = Enabled && bunnyRecordingVersion == forayService.RecordingVersion &&
                      forayService.IsContentEnabled(bunnyTerritory);
        if (!allowed || bunnyVisit != forayService.VisitId || !forayService.IsLoggedIn)
            EndBunnyScope(mono, allowed);
    }

    private void EndBunnyScope(long mono, bool emit)
    {
        if (!bunnyScope)
            return;
        bunnyScope = false;
        if (emit)
        {
            bunnyNotices.Flush(RecordBunnyNotice);
            coffers.EndVisit(mono, Emit);
        }
        else
        {
            // Opt-out closes the matcher without adding anything to the upload queue.
            bunnyNotices.Clear();
            coffers.EndVisit(mono, _ => { });
        }
    }
}
