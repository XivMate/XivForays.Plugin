using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using Dalamud.Utility;
using Lumina.Excel.Sheets;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Services;

namespace XivMate.DataGathering.Forays.Dalamud.Windows;

/// <summary>The home window: /xivforays with nothing after it, and the plugin list's Open button.</summary>
internal sealed class MainWindow : Window
{
    private static readonly Vector4 Good = new(0.45f, 0.86f, 0.45f, 1f);
    private static readonly Vector4 Bad = new(1f, 0.35f, 0.35f, 1f);
    private static readonly Vector4 Quiet = new(0.72f, 0.72f, 0.72f, 1f);

    private readonly Plugin plugin;
    private readonly ForayService forayService;
    private readonly ObservationService observations;
    private string keyInput = "";
    private string keyError = "";
    private bool share;
    private bool debug;

    // Do not use .Text() or any other formatted function like TextWrapped(), or SetTooltip().
    // These expect formatting parameter if any part of the text contains a "%", which we can't
    // provide through our bindings, leading to a Crash to Desktop.
    public MainWindow(Plugin plugin, ForayService forayService, ObservationService observations)
        // The part after ## is a new name on purpose: the small window's remembered place and size do not carry over.
        : base("XivForays##Home3")
    {
        (this.plugin, this.forayService, this.observations) = (plugin, forayService, observations);
        // Dalamud multiplies both by its UI scale. ImGui remembers what the player changes.
        Size = new Vector2(480, 500);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(400, 260), MaximumSize = new Vector2(900, 900) };
    }

    public override void OnOpen() => (keyInput, keyError, share) =
        (plugin.Configuration.SystemConfiguration.ApiKey, "", plugin.Configuration.CanCrowdsourceData);

    public override void OnClose() => plugin.TrackerPanel?.Close();

    public override void PreDraw() =>
        ImGui.SetNextWindowPos(ImGui.GetMainViewport().GetCenter(), ImGuiCond.FirstUseEver, new Vector2(0.5f, 0.5f));

    public override void Draw()
    {
        using var _ = SlowPart.Draw("main window");
        var configuration = plugin.Configuration;
        var territory = forayService.TerritoryId;
        var ready = Plugin.ObjectTable.LocalPlayer != null && (forayService.IsInRecordableTerritory() ||
            forayService.IsInQuestRecordingTerritory() || forayService.IsInKuganeOptIn());
        var problem = observations.Problem;
        var key = configuration.SystemConfiguration.ApiKey;
        var top = Home.Top(territory, configuration.CanCrowdsourceData, configuration.RecordsIn(territory), ready,
            plugin.RecorderLease is { Recording: false }, problem);

        ImGui.SetWindowFontScale(1.2f);
        Line(top.Text, top.Tone == HomeTone.Good ? Good : top.Tone == HomeTone.Bad ? Bad : Quiet);
        ImGui.SetWindowFontScale(1f);
        Line(Home.LastUpload(observations.Status(), DateTimeOffset.UtcNow));
        foreach (var warning in (string?[])[Home.Also(problem), forayService.ChatFilterWarning])
            if (warning != null)
                Line(warning, Bad);

        var asks = Home.AsksForKey(key, problem);
        var hasKey = Home.MineAddress(key) != null;
        if (asks)
            DrawKey(configuration);
        // With the key field there, its own tick box is the one place for sharing.
        else if (top.OffersSharing && Big(FontAwesomeIcon.Play, "Turn sharing on", "share", Full))
        {
            configuration.CanCrowdsourceData = true;
            configuration.Save();
            plugin.ReloadModules();
        }

        DrawButtons(key, hasKey);
        if (debug)
        {
            ImGui.Separator();
            ImGui.PushTextWrapPos(0);
            DrawDetails();
            plugin.TrackerPanel?.DrawAddresses(configuration);
            ImGui.PopTextWrapPos();
        }
    }

    private static Vector2 Full => new(ImGui.GetContentRegionAvail().X, 40 * ImGuiHelpers.GlobalScale);

    internal static void Line(string text, Vector4? colour = null)
    {
        ImGui.PushTextWrapPos(0);
        using (ImRaii.PushColor(ImGuiCol.Text, colour ?? default, colour != null))
            ImGui.TextUnformatted(text);
        ImGui.PopTextWrapPos();
    }

    /// <summary>A full-width button with a sign. Its own colour: some themes draw a button as nothing but a thin black line.</summary>
    internal static bool Big(FontAwesomeIcon icon, string label, string id, Vector2 size)
    {
        var start = ImGui.GetCursorScreenPos();
        bool pressed;
        using (ImRaii.PushColor(ImGuiCol.Button, new Vector4(0.28f, 0.28f, 0.36f, 1f)))
        using (ImRaii.PushColor(ImGuiCol.ButtonHovered, new Vector4(0.36f, 0.36f, 0.48f, 1f)))
        using (ImRaii.PushColor(ImGuiCol.ButtonActive, new Vector4(0.42f, 0.42f, 0.56f, 1f)))
            pressed = ImGui.Button("##" + id, size);

        var draw = ImGui.GetWindowDrawList();
        var colour = ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 1f)); // Fades with a disabled button.
        var sign = icon.ToIconString();
        var text = ImGui.CalcTextSize(label);
        var gap = 8 * ImGuiHelpers.GlobalScale;
        Vector2 signSize;
        using (ImRaii.PushFont(UiBuilder.IconFont))
            signSize = ImGui.CalcTextSize(sign);
        var left = start.X + (size.X - signSize.X - gap - text.X) / 2;
        using (ImRaii.PushFont(UiBuilder.IconFont))
            draw.AddText(new Vector2(left, start.Y + (size.Y - signSize.Y) / 2), colour, sign);
        draw.AddText(new Vector2(left + signSize.X + gap, start.Y + (size.Y - text.Y) / 2), colour, label);
        return pressed;
    }

    /// <summary>The one place to begin: nobody needs Settings for it.</summary>
    private void DrawKey(Configuration.Configuration configuration)
    {
        Line(Home.PasteKey);
        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##HomeKey", "API key", ref keyInput, 64);
        ImGui.Checkbox("Share what I see", ref share);
        if (configuration.TrackerOn())
            Line(LiveTrackerWords.AlsoRuns, Quiet);
        if (Big(FontAwesomeIcon.Check, "Save", "save", Full))
        {
            var key = keyInput.Trim();
            if (!Guid.TryParse(key, out _))
                keyError = Home.BadKey;
            else
            {
                keyError = "";
                configuration.SystemConfiguration.ApiKey = key;
                configuration.CanCrowdsourceData = share;
                configuration.Save();
                plugin.ReloadModules();
            }
        }

        if (keyError.Length > 0)
            Line(keyError, Bad);
    }

    private void DrawButtons(string key, bool hasKey)
    {
        foreach (var button in Home.Buttons(hasKey))
        {
            switch (button)
            {
                case HomeButton.Tracker:
                    ImGui.Separator();
                    plugin.TrackerPanel?.Draw();
                    ImGui.Separator();
                    break;
                case HomeButton.Web:
                    if (Big(FontAwesomeIcon.User, "Your data on the web", "web", Full))
                        OpenMine(Home.MineAddress(key)!);
                    break;
                case HomeButton.Settings:
                    ImGui.Spacing();
                    if (ImGui.Button("Settings"))
                        plugin.ToggleConfigUI();
                    ImGui.SameLine();
                    break;
            }
        }

        if (ImGui.Button(debug ? "Hide debug" : "Debug"))
            debug = !debug;
    }

    /// <summary>At a press only, in the player's browser. The address holds the key, so it goes into no log, not even with an error.</summary>
    internal static void OpenMine(string address)
    {
        try
        {
            WebPage.Open(address);
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning($"Could not open the browser ({ex.GetType().Name}).");
        }
    }

    private void DrawDetails()
    {
        var localPlayer = Plugin.ObjectTable.LocalPlayer;
        if (localPlayer == null)
        {
            ImGui.TextUnformatted("Our local player is currently not loaded.");
            return;
        }

        if (!localPlayer.ClassJob.IsValid)
        {
            ImGui.TextUnformatted("Our current job is currently not valid.");
            return;
        }

        // ExtractText() should be the preferred method to read Lumina SeStrings,
        // as ToString does not provide the actual text values, instead gives an encoded macro string.
        ImGui.TextUnformatted(
            $"Our current job is ({localPlayer.ClassJob.RowId}) \"{localPlayer.ClassJob.Value.Abbreviation.ExtractText()}\"");

        // Example for quarrying Lumina directly, getting the name of our current area.
        var territoryId = Plugin.ClientState.TerritoryType;
        if (Plugin.DataManager.GetExcelSheet<TerritoryType>().TryGetRow(territoryId, out var territoryRow))
        {
            ImGui.TextUnformatted(
                $"We are currently in ({territoryId}) \"{territoryRow.PlaceName.Value.Name.ExtractText()}\" - default territory map: {territoryRow.Map.RowId}");
        }
        else
        {
            ImGui.TextUnformatted("Invalid territory.");
        }

        ImGui.TextUnformatted(Plugin.DataManager.GetExcelSheet<Map>().TryGetRow(Plugin.ClientState.MapId, out var mapRow)
            ? $"(Map {mapRow.RowId})"
            : $"Invalid map. ({Plugin.ClientState.MapId})");
        var isInForay = forayService.IsInRecordableTerritory();
        ImGui.TextUnformatted($"Is in recordable territory: {isInForay}{(forayService.IsRecorder ? "" : " (standby: another copy is recording)")}");
    }
}
