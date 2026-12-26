using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using XivMate.DataGathering.Forays.Dalamud.Core;

namespace XivMate.DataGathering.Forays.Dalamud.Services;

/// <summary>
/// The signs (docs/SIGNS.md), drawn the same way in the game, on the map and in the settings. A ring means there is something to
/// get here. Without a ring it is something we know. Every sign has its own shape, so no colour is needed to tell them apart.
/// </summary>
internal sealed partial class CollectorOverlayService
{
    /// <summary>Half the height of a sign in the game at sign size 1, close by, in pixels.</summary>
    internal const float HudSize = 13f;

    /// <summary>The same on the map.</summary>
    internal const float HudMapSize = 8f;

    private const float HudGap = 5f;

    internal static uint HudColour(HudSign sign) => sign switch
    {
        HudSign.Place => 0xFFFFB768u,
        HudSign.Weakness => 0xFFFF9AD8u,
        HudSign.Drops => 0xFF4FD8FFu,
        HudSign.Respawn => 0xFF5CA0FFu,
        HudSign.Fire => 0xFF3C7CFFu,
        HudSign.Ice => 0xFFFFE6A0u,
        HudSign.Lightning => 0xFFFF80D0u,
        HudSign.Wind => 0xFF7CE88Cu,
        HudSign.Done => 0xFFB0D64Du,
        _ => 0xFFFFFFFFu
    };

    /// <summary>The width of a whole row on screen.</summary>
    internal static float HudRowWidth(float size, IReadOnlyList<HudItem> row)
    {
        var width = -HudGap;
        foreach (var item in row)
            width += 2 * size + 2 + HudGap + TextWidth(item.Text, size * HudScale.FontPerHalf);
        return width;
    }

    /// <summary>A row of signs, its middle at <paramref name="at"/>. Each may have a text to its right.</summary>
    internal static void DrawHudRow(ImDrawListPtr list, Vector2 at, float size, IReadOnlyList<HudItem> row, float alpha)
    {
        var font = size * HudScale.FontPerHalf;
        var x = at.X - HudRowWidth(size, row) / 2;
        foreach (var item in row)
        {
            var centre = new Vector2(MathF.Round(x + size + 1), MathF.Round(at.Y));
            var wide = TextWidth(item.Text, font);
            if (wide > 0)
                list.AddRectFilled(centre with { Y = centre.Y - size * 0.95f }, centre + new Vector2(size + 1 + wide, size * 0.95f),
                    Colour(0xFF000000u, alpha * 0.72f), 4f);
            DrawHudSign(list, centre, size, item.Sign, alpha, item.Left);
            if (wide > 0)
                list.AddText(ImGui.GetFont(), font, new Vector2(centre.X + size + 4, centre.Y - font / 2), Colour(HudColour(item.Sign), alpha), item.Text);
            x += 2 * size + 2 + HudGap + wide;
        }
    }

    private static float TextWidth(string text, float font) =>
        text.Length == 0 ? 0 : ImGui.CalcTextSize(text).X * (font / ImGui.GetFontSize()) + 8;

    internal static void DrawHudSign(ImDrawListPtr list, Vector2 at, float size, HudSign sign, float alpha, float left = 0f,
        bool faint = false)
    {
        if (sign == HudSign.None)
            return;
        if (faint) // Smaller too: on the light map a pale sign alone is a grey spot.
            (size, alpha) = (size * 0.7f, alpha * 0.75f);
        if (sign is >= HudSign.Fire and <= HudSign.Wind)
        {
            DrawElement(list, at, size - 1, sign, alpha);
            return;
        }

        var colour = Colour(HudColour(sign), alpha);
        list.AddCircleFilled(at, size + 1, Colour(0xFF000000u, alpha * 0.78f), 24);
        if (sign <= HudSign.Asked)
            list.AddCircle(at, size, colour, 24, MathF.Max(1.5f, size * 0.17f));
        Vector2 P(float x, float y) => at + new Vector2(x, y) * size;
        var line = MathF.Max(2f, size * 0.26f);
        switch (sign)
        {
            case HudSign.Place:
                list.AddLine(P(-0.42f, -0.42f), P(0.42f, 0.42f), colour, line);
                list.AddLine(P(-0.42f, 0.42f), P(0.42f, -0.42f), colour, line);
                break;
            case HudSign.Weakness:
                var font = size * 1.75f;
                var box = ImGui.CalcTextSize("?") * (font / ImGui.GetFontSize());
                list.AddText(ImGui.GetFont(), font, at - box / 2, Colour(0xFFFFFFFFu, alpha), "?");
                list.AddText(ImGui.GetFont(), font, at - box / 2 + new Vector2(0.6f, 0), Colour(0xFFFFFFFFu, alpha), "?");
                break;
            case HudSign.Drops:
                list.AddQuadFilled(P(0, -0.62f), P(0.55f, 0), P(0, 0.62f), P(-0.55f, 0), colour);
                break;
            case HudSign.Respawn:
                // An hourglass: nobody knows the time yet, so it only counts up.
                list.AddTriangleFilled(P(-0.45f, -0.58f), P(0.45f, -0.58f), P(0, 0.02f), colour);
                list.AddTriangleFilled(P(0, -0.02f), P(0.45f, 0.58f), P(-0.45f, 0.58f), colour);
                break;
            case HudSign.Asked:
                list.AddRectFilled(P(-0.4f, -0.4f), P(0.4f, 0.4f), colour);
                break;
            case HudSign.Back:
                // A clock face that fills up: full when the enemy is back. No ring: the time is known.
                list.PathLineTo(at);
                list.PathArcTo(at, size * 0.82f, -MathF.PI / 2, -MathF.PI / 2 + Math.Clamp(1f - left, 0.04f, 0.5f) * MathF.Tau, 24);
                list.PathFillConvex(colour);
                if (left < 0.5f)
                {
                    // A shape of more than half a circle isn't convex, so the second half is a piece of its own.
                    list.PathLineTo(at);
                    list.PathArcTo(at, size * 0.82f, MathF.PI / 2, -MathF.PI / 2 + Math.Clamp(1f - left, 0.5f, 1f) * MathF.Tau, 24);
                    list.PathFillConvex(colour);
                }

                break;
            case HudSign.Night:
                Moon(list, at, size * 0.78f, colour);
                break;
            case HudSign.Day:
                list.AddCircleFilled(at, size * 0.36f, colour, 16);
                for (var i = 0; i < 8; i++)
                {
                    var (y, x) = MathF.SinCos(i * MathF.PI / 4);
                    list.AddLine(P(x * 0.52f, y * 0.52f), P(x * 0.8f, y * 0.8f), colour, MathF.Max(1.5f, size * 0.15f));
                }

                break;
            case HudSign.Weather:
                // A cloud with rain under it, for every weather: its name stands beside it.
                list.AddCircleFilled(P(-0.32f, -0.12f), size * 0.27f, colour, 12);
                list.AddCircleFilled(P(0.06f, -0.3f), size * 0.36f, colour, 14);
                list.AddCircleFilled(P(0.42f, -0.08f), size * 0.24f, colour, 12);
                list.AddRectFilled(P(-0.32f, -0.12f), P(0.42f, 0.15f), colour);
                for (var i = -1; i <= 1; i++)
                    list.AddLine(P(i * 0.32f + 0.08f, 0.32f), P(i * 0.32f - 0.04f, 0.62f), colour, MathF.Max(1.5f, size * 0.15f));
                break;
            case HudSign.Done:
                list.AddLine(P(-0.5f, 0.02f), P(-0.12f, 0.42f), colour, line);
                list.AddLine(P(-0.12f, 0.42f), P(0.55f, -0.42f), colour, line);
                break;
        }
    }

    // A crescent of small pieces: a second disc over a full one would show through where the signs are see-through.
    private static void Moon(ImDrawListPtr list, Vector2 at, float r, uint colour)
    {
        const int steps = 12;
        Vector2 outerWas = default, innerWas = default;
        Span<Vector2> outline = stackalloc Vector2[2 * steps];
        // Thin pieces with soft edges would get spikes: the pieces are hard, one soft line goes round them.
        var flags = list.Flags;
        list.Flags = flags & ~ImDrawListFlags.AntiAliasedFill;
        for (var i = 0; i <= steps; i++)
        {
            // Both arcs run from the upper tip to the lower one, the outer one the long way round.
            var angle = -MathF.PI * 0.3f - MathF.PI * 1.4f * i / steps;
            var outer = at + new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * r;
            var tip = new Vector2(MathF.Cos(MathF.PI * 0.3f), MathF.Sin(MathF.PI * 0.3f)) * r;
            var y = -tip.Y + 2 * tip.Y * i / steps;
            var inner = at + new Vector2(tip.X - 0.75f * r * MathF.Sqrt(MathF.Max(0, 1 - y * y / (tip.Y * tip.Y))), y);
            if (i > 0)
            {
                list.AddTriangleFilled(outerWas, outer, inner, colour);
                list.AddTriangleFilled(outerWas, inner, innerWas, colour);
            }

            (outerWas, innerWas) = (outer, inner);
            outline[i] = outer;
            if (i > 0 && i < steps)
                outline[2 * steps - i] = inner;
        }

        list.Flags = flags;
        for (var i = 0; i < outline.Length; i++)
            list.PathLineTo(outline[i]);
        list.PathStroke(colour, ImDrawFlags.Closed, 1f);
    }

    /// <summary>Own shapes, so the colour isn't needed: fire a flame, ice a six-armed star, lightning a bolt, wind three gusts.</summary>
    private static void DrawElement(ImDrawListPtr list, Vector2 at, float size, HudSign element, float alpha)
    {
        list.AddCircleFilled(at, size + 1, Colour(0xFF000000u, alpha * 0.7f));
        var colour = Colour(HudColour(element), alpha);
        Vector2 P(float x, float y) => at + new Vector2(x, y) * size;
        switch (element)
        {
            case HudSign.Fire:
                list.AddTriangleFilled(P(0.05f, -0.9f), P(0.55f, 0.15f), P(-0.55f, 0.15f), colour);
                list.AddCircleFilled(P(0, 0.2f), size * 0.55f, colour, 16);
                break;
            case HudSign.Ice:
                for (var i = 0; i < 3; i++)
                {
                    var angle = MathF.PI / 2 + i * MathF.PI / 3;
                    var arm = new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * size * 0.85f;
                    list.AddLine(at - arm, at + arm, colour, MathF.Max(2f, size * 0.2f));
                }

                break;
            case HudSign.Lightning:
                list.AddTriangleFilled(P(0.25f, -0.9f), P(-0.5f, 0.15f), P(0.1f, 0.15f), colour);
                list.AddTriangleFilled(P(-0.25f, 0.9f), P(0.5f, -0.15f), P(-0.1f, -0.15f), colour);
                break;
            default:
                for (var i = -1; i <= 1; i++)
                {
                    var y = i * 0.42f;
                    var end = i == 0 ? 0.75f : 0.4f;
                    list.AddLine(P(-0.7f, y), P(end, y), colour, MathF.Max(2f, size * 0.2f));
                    list.AddLine(P(end, y), P(end + 0.12f, y - 0.22f), colour, MathF.Max(2f, size * 0.2f));
                }

                break;
        }
    }
}
