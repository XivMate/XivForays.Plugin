using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Objects.Types;
using XivMate.DataGathering.Forays.Dalamud.Core;

namespace XivMate.DataGathering.Forays.Dalamud.Services;

/// <summary>The reset warning (Core/Tether.cs): only reads what the client already has and draws over the game.</summary>
internal sealed partial class CollectorOverlayService
{
    private const int TetherSteps = 24;
    private const int CharacterSlots = 200;
    private readonly Tether tether = new();
    private readonly Vector4[] tetherBoxes = new Vector4[Tether.MaxLines];
    private bool tetherOn;

    // Every 500 ms: who is in the party and which live enemies have a known spawn place.
    private void BuildTether()
    {
        tether.Reset(territory, clientState.MapId);
        if (!tetherOn || objectTable.LocalPlayer is not { } local)
            return;
        tether.InParty(local.GameObjectId);
        var members = Plugin.PartyList;
        for (var i = 0; i < members.Length; i++)
            if (members[i] is { } member)
                tether.InParty(member.EntityId);
        foreach (var enemy in session.LiveValues)
            tether.Know(enemy.ObjectId, enemy,
                session.Snapshot is { } file && !file.OnlyInEvents(enemy.BnpcId), session.Snapshot, session.LiveValues);
    }

    // Every frame: the live position and target of each enemy, so the number doesn't lag behind the pull.
    private void DrawTether()
    {
        if (!tetherOn)
            return;
        tether.BeginFrame();
        var slots = Math.Min(objectTable.Length, CharacterSlots);
        for (var i = 0; i < slots; i++)
            if (objectTable[i] is IBattleNpc npc)
                tether.Offer(npc.GameObjectId, npc.BaseId, npc.Position, npc.TargetObjectId, npc.CurrentHp == 0);

        var list = ImGui.GetBackgroundDrawList(ImGui.GetMainViewport());
        var alpha = MathF.Max(features.Opacity, 0.8f);
        var lines = tether.Lines;
        // The most urgent is drawn last, on top.
        for (var i = lines.Length - 1; i >= 0; i--)
            DrawTetherLine(list, lines[i], alpha);
        // The most urgent takes its place first.
        for (var i = 0; i < lines.Length; i++)
            DrawTetherNumber(list, lines[i], i, alpha, features.SignScale *
                HudScale.Distance(CoverageMatcher.DistanceXz(lines[i].Enemy.X, lines[i].Enemy.Z, player.X, player.Z)));
    }

    // A place that is a walker's or worked out is always dashed.
    // Fine: white and thin. Close: amber and thicker. About to reset: red, thickest and dashed.
    private static (uint Colour, float Width) TetherLook(TetherState state) => state switch
    {
        TetherState.AboutToReset => (0xFF4A4AFFu, 6f),
        TetherState.Close => (0xFF30C0FFu, 3.5f),
        _ => (0xFFF0F0F0u, 2f)
    };

    private void DrawTetherLine(ImDrawListPtr list, in TetherLine line, float alpha)
    {
        var (rgb, width) = TetherLook(line.State);
        var colour = Colour(rgb, alpha);
        var shadow = Colour(0xFF000000u, alpha * 0.6f);
        var dashed = line.State == TetherState.AboutToReset || line.Mark != TetherMark.Seen;
        var previousOk = Front(line.Enemy, out var previous);
        for (var i = 1; i <= TetherSteps; i++)
        {
            var ok = Front(Vector3.Lerp(line.Enemy, line.Spawn, i / (float)TetherSteps), out var next);
            if (ok && previousOk && (!dashed || i % 2 == 1))
            {
                list.AddLine(previous, next, shadow, width + 2f);
                list.AddLine(previous, next, colour, width);
            }

            previous = next;
            previousOk = ok;
        }

        DrawWorldCircle(list, line.Spawn, 1.2f, colour, width);
    }

    private void DrawTetherNumber(ImDrawListPtr list, in TetherLine line, int index, float alpha, float scale)
    {
        tetherBoxes[index] = default;
        if (!gameGui.WorldToScreen(line.Enemy + new Vector3(0, 0.8f, 0), out var at))
            return;
        var (rgb, _) = TetherLook(line.State);
        var grow = line.State switch { TetherState.AboutToReset => 1.75f, TetherState.Close => 1.4f, _ => 1.15f };
        var text = tether.Text(line.Distance, line.Limit, line.Mark);
        var fontSize = MathF.Max(HudScale.LeastFont, ImGui.GetFontSize() * grow * scale);
        var size = ImGui.CalcTextSize(text) * (fontSize / ImGui.GetFontSize());
        var pad = new Vector2(5, 2);
        var wanted = new Vector4(at.X - size.X / 2 - pad.X, at.Y - pad.Y, at.X + size.X / 2 + pad.X, at.Y + size.Y + pad.Y);
        var box = Tether.Free(wanted, tetherBoxes.AsSpan(0, index));
        tetherBoxes[index] = box;
        var min = new Vector2(box.X, box.Y);
        var max = new Vector2(box.Z, box.W);
        var colour = Colour(rgb, alpha);
        // A moved number keeps a thin leader back to its enemy.
        if (box != wanted)
            list.AddLine(at, (min + max) / 2, Colour(rgb, alpha * 0.7f), 1f);
        list.AddRectFilled(min, max, Colour(0xFF000000u, 0.75f), 4f);
        if (line.State != TetherState.Fine)
            list.AddRect(min, max, colour, 4f, ImDrawFlags.None, line.State == TetherState.AboutToReset ? 2.5f : 1f);
        list.AddText(ImGui.GetFont(), fontSize, min + pad, colour, text);
    }
}
