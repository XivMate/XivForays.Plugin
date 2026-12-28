using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Services;

namespace XivMate.DataGathering.Forays.Dalamud.Windows.Tabs;

/// <summary>
/// What a player decides: sharing, the two switches over the signs (docs/SIGNS.md) and where the signs are. The rest is in
/// Recording and Advanced.
/// </summary>
internal class GeneralTab(Plugin plugin, CollectorOverlayService collectorOverlay) : ITab
{
    /// <inheritdoc />
    public int Index => 1;

    /// <inheritdoc />
    public string TabTitle => "General";

    /// <inheritdoc />
    public void Draw(Configuration.Configuration configuration)
    {
        if (DrawSharing(configuration))
        {
            configuration.Save();
            plugin.ReloadModules();
        }

        ImGui.Separator();
        var age = collectorOverlay.ListAge;
        if (DrawSignSettings(configuration, age))
        {
            configuration.Save();
            collectorOverlay.ApplyConfig(configuration);
        }

        DrawSignSize(configuration);

        ImGui.Separator();
        if (Box("Show the Eureka checklist##ShowChecklist", configuration.ShowChecklist, v => configuration.ShowChecklist = v,
                "Off, /xivforays checklist opens nothing. What is already ticked stays."))
            configuration.Save();
    }

    private readonly SaveGate sizeEdits = new();

    public void Flush(Configuration.Configuration configuration)
    {
        if (sizeEdits.Take())
            configuration.Save();
    }

    private void DrawSignSize(Configuration.Configuration configuration)
    {
        ImGui.TextUnformatted("Sign size in the game");
        ImGui.Indent();
        var pressed = false;
        foreach (var (label, value) in SignSizes)
        {
            if (ImGui.RadioButton(label + "##HudSignSize", MathF.Abs(configuration.HudSignScale - value) < 0.01f))
            {
                configuration.HudSignScale = value;
                pressed = true;
            }

            ImGui.SameLine();
        }

        ImGui.SetNextItemWidth(120);
        var scale = configuration.HudSignScale;
        var dragged = ImGui.SliderFloat("##HudSignScale", ref scale, HudScale.Min, HudScale.Max, "%.2f");
        if (dragged)
            configuration.HudSignScale = scale;
        var released = ImGui.IsItemDeactivatedAfterEdit();
        Small("Signs get smaller with distance. It starts between small and medium.");
        ImGui.Unindent();
        if (pressed || dragged)
            collectorOverlay.ApplyConfig(configuration);
        if (sizeEdits.FinishEdit(dragged, released, pressed))
            configuration.Save();
    }

    private static readonly (string Label, float Value)[] SignSizes =
        [("Small", HudScale.Small), ("Medium", HudScale.Medium), ("Large", HudScale.Large)];

    internal static bool DrawSharing(Configuration.Configuration configuration)
    {
        var changed = Box("Share what I see##CrowdsourceData", configuration.CanCrowdsourceData, v => configuration.CanCrowdsourceData = v,
            "Unticking this stops sending at once and deletes the records that were not sent yet.");
        Small(configuration.RecordsNothing ? "All areas are unticked in Recording. Nothing will be recorded there."
            : "Eureka, Bozja, Occult Crescent: see Recording.");
        return changed;
    }

    /// <summary>The two switches and where the signs are. Nothing here decides what is recorded.</summary>
    internal static bool DrawSignSettings(Configuration.Configuration configuration, string listAge)
    {
        var changed = Box("Help us collect##HudCollect", configuration.HudCollect, v => configuration.HudCollect = v,
            "A sign with a ring means: something is missing here, go and get it. This only shows or hides the signs. Recording goes on either way.");
        ImGui.Indent();
        Small("Shows what is still missing. What is done has no sign.");
        ImGui.BeginDisabled(!configuration.HudCollect);
        changed |= SignBox(HudSign.Place, "Spawns we don't know##HudPlaces", configuration.HudPlaces, v => configuration.HudPlaces = v,
            "Nobody has watched an enemy appear here yet. Kill it, stay within 80 yalms and watch it respawn.");
        changed |= SignBox(HudSign.Drops, "More kills for drop statistics##OverlayDropRolls", configuration.OverlayDropRolls,
            v => configuration.OverlayDropRolls = v,
            "Bozja and Zadnor. \"118/300\": kills counted and kills needed, one for each player recording.");
        if (configuration.OverlayDropRolls && listAge.Length > 0)
        {
            ImGui.Indent();
            Small(listAge);
            ImGui.Unindent();
        }
        changed |= SignBox(HudSign.Weakness, "Weakness not known (Occult Crescent)##OverlayWeaknessMissing", configuration.OverlayWeaknessMissing,
            v => configuration.OverlayWeaknessMissing = v, "Cast Occult Libra on it. The plugin sees the answer.");
        changed |= SignBox(HudSign.Respawn, "Respawn time not known##HudAskRespawn", configuration.HudAskRespawn, v => configuration.HudAskRespawn = v,
            "Over a dead enemy. It counts up from its death. Stay and see when it respawns.");
        changed |= SignBox(HudSign.Asked, "Anything new we ask for##HudAskedNew", configuration.HudAskedNew, v => configuration.HudAskedNew = v,
            "A white square always has its words beside it, for example \"kill at night\".");
        ImGui.EndDisabled();
        ImGui.Unindent();

        ImGui.Separator();
        changed |= Box("Show me what's known##HudKnown", configuration.HudKnown, v => configuration.HudKnown = v,
            "A sign without a ring is something we know. Off, it is nowhere: not in the game, not on the map and not in the list.");
        ImGui.Indent();
        Small("Off until you want it.");
        ImGui.BeginDisabled(!configuration.HudKnown);
        changed |= SignBox(HudSign.Back, "Respawn timer##OverlayRespawn", configuration.OverlayRespawn, v => configuration.OverlayRespawn = v,
            "Over a dead enemy. When its night or its weather is over by then, a moon, a sun or a cloud says how long until the next one.", 0.65f);
        changed |= SignBox(HudSign.Fire, "Weakness##OverlayWeaknessKnown", configuration.OverlayWeaknessKnown, v => configuration.OverlayWeaknessKnown = v,
            "South and North Horn. The game's own element icons.");
        DrawElementKey();
        if (OwnBuild.Yes)
            changed |= ResetLineBox(configuration);
        ImGui.EndDisabled();
        ImGui.Unindent();
        if (!OwnBuild.Yes)
            changed |= ResetLineBox(configuration);

        ImGui.Separator();
        ImGui.TextUnformatted("Where");
        ImGui.Indent();
        changed |= Box("In the game##OverlayGameEnabled", configuration.OverlayGameEnabled, v => configuration.OverlayGameEnabled = v,
            "Signs over enemies and places. They need \"Share what I see\" and recording for this area.");
        ImGui.SameLine();
        changed |= Box("On the map##OverlayMapEnabled", configuration.OverlayMapEnabled, v => configuration.OverlayMapEnabled = v,
            "The most important sign of each place on your current area map. Point at it for the rest.");
        ImGui.SameLine();
        changed |= Box("In a list##OverlayWindowEnabled", configuration.OverlayWindowEnabled, v => configuration.OverlayWindowEnabled = v,
            "A window with what is missing nearby.");
        changed |= DrawOnlyUpNow(configuration);
        ImGui.BeginDisabled(!configuration.HudCollect);
        changed |= Box("Where to stand to see a pack respawn##OverlayPackWatch", configuration.OverlayPackWatch, v => configuration.OverlayPackWatch = v,
            "After you kill a pack: the place from which you see as many of them respawn as possible. Part of \"Help us collect\".");
        ImGui.EndDisabled();
        ImGui.Unindent();
        return changed;
    }

    private static bool ResetLineBox(Configuration.Configuration configuration) =>
        Box("Reset line in fights##OverlayResetTether", configuration.OverlayResetTether, v => configuration.OverlayResetTether = v,
            "Yalms from the spawn place; at the limit the enemy gives up. Needs \"In the game\".");

    private static void DrawElementKey()
    {
        var height = ImGui.GetTextLineHeight();
        ImGui.Indent();
        for (var i = 0; i < HudElements.All.Length; i++)
        {
            var (name, icon) = HudElements.All[i];
            var at = ImGui.GetCursorScreenPos();
            ImGui.Dummy(new Vector2(height));
            CollectorOverlayService.DrawElement(ImGui.GetWindowDrawList(), at + new Vector2(height / 2), height / 2, icon, ImGui.GetStyle().Alpha);
            ImGui.SameLine();
            ImGui.TextUnformatted(name);
            if (i % 3 != 2)
                ImGui.SameLine(0, height);
        }

        ImGui.Unindent();
    }

    internal const string OnlyUpNowHelp =
        "On: only what can be there right now, by day or night, the weather and the FATEs that are up. " +
        "Off: everything, and what isn't up now is fainter. " +
        "Places where we don't know the time or weather yet always show, and so does one you picked.";

    /// <summary>One switch for the map, the game and the window. It shows the mixed mark while old settings differ.</summary>
    private static bool DrawOnlyUpNow(Configuration.Configuration configuration)
    {
        const int all = 0b111;
        var flags = (configuration.OverlayMapSpawnsNow ? 1 : 0) | (configuration.OverlayWorldSpawnsNow ? 2 : 0) |
            (configuration.OverlayListSpawnsNow ? 4 : 0);
        // The game's UI library draws the mixed mark by itself while some of the bits are set, and a press then sets them all.
        var pressed = ImGui.CheckboxFlags("Only what's up now##OverlayOnlyUpNow", ref flags, all);
        Help(OnlyUpNowHelp);
        if (pressed)
            configuration.SetOverlayOnlyUpNow((flags & all) == all);
        else if (configuration.OverlayOnlyUpNow == null)
            ImGui.TextWrapped(configuration.OverlayOnlyUpNowMixed());
        return pressed;
    }

    /// <summary>A box with its sign between the tick and the words, drawn by the code that draws it in the game.</summary>
    private static bool SignBox(HudSign sign, string label, bool value, Action<bool> set, string tooltip, float left = 0f)
    {
        var at = ImGui.GetCursorScreenPos();
        var height = ImGui.GetFrameHeight();
        var room = new string(' ', (int)MathF.Ceiling(height * 1.15f / MathF.Max(1f, ImGui.CalcTextSize(" ").X)));
        var changed = Box(room + label, value, set, tooltip);
        CollectorOverlayService.DrawHudSign(ImGui.GetWindowDrawList(),
            at + new Vector2(height * 1.5f + ImGui.GetStyle().ItemInnerSpacing.X, height * 0.5f), height * 0.4f, sign, ImGui.GetStyle().Alpha, left);
        return changed;
    }

    internal static bool Box(string label, bool value, Action<bool> set, string tooltip)
    {
        var current = value;
        var changed = ImGui.Checkbox(label, ref current);
        Help(tooltip);
        if (changed)
            set(current);
        return changed;
    }

    internal static void Small(string text)
    {
        ImGui.PushStyleColor(ImGuiCol.Text, ImGui.GetColorU32(ImGuiCol.TextDisabled));
        ImGui.TextWrapped(text);
        ImGui.PopStyleColor();
    }

    private static void Help(string tooltip)
    {
        // Also over a greyed box: that is where the question comes up.
        if (!ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            return;
        ImGui.BeginTooltip();
        try
        {
            ImGui.PushTextWrapPos(ImGui.GetFontSize() * 30);
            try
            {
                ImGui.TextUnformatted(tooltip);
            }
            finally
            {
                ImGui.PopTextWrapPos();
            }
        }
        finally
        {
            ImGui.EndTooltip();
        }
    }
}
