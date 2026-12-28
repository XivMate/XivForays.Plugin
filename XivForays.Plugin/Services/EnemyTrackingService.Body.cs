using System;
using System.Numerics;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Common.Math;
using XivMate.DataGathering.Forays.Dalamud.Core;
using Vector3 = System.Numerics.Vector3;

namespace XivMate.DataGathering.Forays.Dalamud.Services;

/// <summary>
/// Where the middle of an enemy's body is, for our signs (Core/BodyMiddle.cs). It asks the game for the box around what it draws,
/// a few times per model, only for a model that is loaded and shown. Nothing of it is recorded or sent.
/// </summary>
public sealed partial class EnemyTrackingService
{
    private readonly BodyMiddles bodies = new();

    private unsafe float MiddleOf(IBattleNpc enemy, int model, float size)
    {
        var now = Environment.TickCount64;
        var body = &((Character*)enemy.Address)->GameObject;
        var draw = body->DrawObject;
        if (bodies.Wants(model, size, now) && draw != null && draw->IsVisible && (int)body->RenderFlags == 0)
        {
            AxisAlignedBounds box = default;
            draw->ComputeAxisAlignedBounds(&box);
            if (BodyMiddles.Of(box.Min, box.Max, enemy.Position) is { } middle)
                bodies.Look(model, size, middle, now);
        }

        return bodies.Middle(model, size, body->Height);
    }
}
