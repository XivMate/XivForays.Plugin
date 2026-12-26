#if XIVFORAYS_DEV || XIVFORAYS_ROUTE
using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using XivMate.DataGathering.Forays.Dalamud.Core;

namespace XivMate.DataGathering.Forays.Dalamud.Services;

/// <summary>The sign for a missing Occult Libra weakness (Core/WeaknessBook.cs), in the two Horns only.</summary>
internal sealed partial class CollectorOverlayService
{
    private WeaknessBook weaknessBook = null!;
    private bool weaknessMissing;
    private bool weaknessKnown;

    private void UseWeaknessSettings(Configuration.Configuration configuration)
    {
        weaknessMissing = configuration.OverlayWeaknessMissing;
        weaknessKnown = configuration.OverlayWeaknessKnown;
        weaknessBook = new WeaknessBook(WeaknessBook.ShippedLines(), configuration.WeaknessSeen, configuration.Save);
        enemies.Weaknesses = weaknessBook;
    }

    // Every frame, under the same conditions as the other signs in the game.
    private void DrawWeakness()
    {
        if (!(weaknessMissing || weaknessKnown) || !ForayZones.IsOccultCrescent(territory))
            return;
        var list = ImGui.GetBackgroundDrawList(ImGui.GetMainViewport());
        var scale = features.MarkerScale;
        var size = 7f * scale;
        var display2 = features.DisplayYalms * features.DisplayYalms;
        var budget = features.MaxMarkers;
        foreach (var enemy in session.LiveValues)
        {
            if (budget <= 0)
                break;
            var (missing, show) = weaknessBook.SignOf(enemy.NameId, enemy.Foe, weaknessMissing, weaknessKnown);
            if (!missing && show == 0 || session.Hides(enemy) || Vector3.DistanceSquared(enemy.Position, player) > display2)
                continue;
            if (!gameGui.WorldToScreen(enemy.Position + new Vector3(0, 2.5f, 0), out var screen, out var inView) || !inView)
                continue;
            // One row above the place of the diamond, the tick and the X, so their count stays free below them.
            var at = screen with { Y = screen.Y - (2 * size + 6f * scale) };
            if (missing)
                DrawWeaknessMissing(list, at, size, features.Opacity);
            else
                DrawElements(list, at, size, show, features.Opacity);
            budget--;
        }
    }

    /// <summary>A white question mark on a dark disc with a violet rim: no other sign is round with a letter.</summary>
    internal static void DrawWeaknessMissing(ImDrawListPtr list, Vector2 at, float size, float alpha)
    {
        list.AddCircleFilled(at, size + 1, Colour(0xFF000000u, alpha * 0.75f));
        list.AddCircle(at, size + 1, Colour(0xFFFF7AC8u, alpha), 20, 2f);
        var font = size * 2.1f;
        var box = ImGui.CalcTextSize("?") * (font / ImGui.GetFontSize());
        list.AddText(ImGui.GetFont(), font, at - box / 2, Colour(0xFFFFFFFFu, alpha), "?");
    }

    private static void DrawElements(ImDrawListPtr list, Vector2 at, float size, byte bits, float alpha)
    {
        var x = at.X - (BitOperations.PopCount(bits) - 1) * (size + 2);
        for (var bit = 1; bit <= 8; bit <<= 1)
        {
            if ((bits & bit) == 0)
                continue;
            DrawElement(list, at with { X = x }, size, (byte)bit, alpha);
            x += 2 * (size + 2);
        }
    }

    /// <summary>Own shapes, so the colour isn't needed: fire a flame, ice a six-armed star, lightning a bolt, wind three gusts.</summary>
    internal static void DrawElement(ImDrawListPtr list, Vector2 at, float size, byte bit, float alpha)
    {
        list.AddCircleFilled(at, size + 1, Colour(0xFF000000u, alpha * 0.7f));
        var colour = Colour(bit switch { 1 => 0xFF3C7CFFu, 2 => 0xFFFFE6A0u, 4 => 0xFFFF80D0u, _ => 0xFF7CE88Cu }, alpha);
        Vector2 P(float x, float y) => at + new Vector2(x, y) * size;
        switch (bit)
        {
            case 1:
                list.AddTriangleFilled(P(0.05f, -0.9f), P(0.55f, 0.15f), P(-0.55f, 0.15f), colour);
                list.AddCircleFilled(P(0, 0.2f), size * 0.55f, colour, 16);
                break;
            case 2:
                for (var i = 0; i < 3; i++)
                {
                    var angle = MathF.PI / 2 + i * MathF.PI / 3;
                    var arm = new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * size * 0.85f;
                    list.AddLine(at - arm, at + arm, colour, 2f);
                }

                break;
            case 4:
                list.AddTriangleFilled(P(0.25f, -0.9f), P(-0.5f, 0.15f), P(0.1f, 0.15f), colour);
                list.AddTriangleFilled(P(-0.25f, 0.9f), P(0.5f, -0.15f), P(-0.1f, -0.15f), colour);
                break;
            default:
                for (var i = -1; i <= 1; i++)
                {
                    var y = i * 0.42f;
                    var end = i == 0 ? 0.75f : 0.4f;
                    list.AddLine(P(-0.7f, y), P(end, y), colour, 2f);
                    list.AddLine(P(end, y), P(end + 0.12f, y - 0.22f), colour, 2f);
                }

                break;
        }
    }

    /// <summary>The two lines of the key in the settings.</summary>
    internal static void DrawWeaknessKey(bool missing, bool known)
    {
        var list = ImGui.GetWindowDrawList();
        var line = ImGui.GetTextLineHeight();
        if (missing)
        {
            DrawWeaknessMissing(list, ImGui.GetCursorScreenPos() + new Vector2(line * 0.6f, line * 0.5f), line * 0.4f, 1f);
            ImGui.Dummy(new Vector2(line * 1.2f, line));
            ImGui.SameLine();
            ImGui.TextUnformatted("Weakness not known yet");
        }

        if (!known)
            return;
        var names = new[] { "Fire", "Ice", "Lightning", "Wind" };
        for (var i = 0; i < names.Length; i++)
        {
            if (i > 0)
                ImGui.SameLine();
            DrawElement(list, ImGui.GetCursorScreenPos() + new Vector2(line * 0.6f, line * 0.5f), line * 0.4f, (byte)(1 << i), 1f);
            ImGui.Dummy(new Vector2(line * 1.2f, line));
            ImGui.SameLine();
            ImGui.TextUnformatted(names[i]);
        }
    }
}
#endif
