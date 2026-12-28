using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using XivMate.DataGathering.Forays.Dalamud.Core;
using XivMate.DataGathering.Forays.Dalamud.Services;

namespace XivMate.DataGathering.Forays.Dalamud.Windows.Tabs;

internal sealed class SystemTab(Plugin plugin, ObservationService observations) : ITab
{
    private string apiUrl = plugin.Configuration.SystemConfiguration.ApiUrl;
    private string apiKey = plugin.Configuration.SystemConfiguration.ApiKey;
    private string seenKey = plugin.Configuration.SystemConfiguration.ApiKey;
    private string message = "";

    public int Index => 999;
    public string TabTitle => "System";

    public void Draw(Configuration.Configuration configuration)
    {
        // A key saved in the home window shows here too.
        var saved = configuration.SystemConfiguration.ApiKey;
        if (saved != seenKey)
            apiKey = seenKey = saved;

        ImGui.InputText("API URL", ref apiUrl, 512);
        ImGui.SetNextItemWidth(300 * ImGuiHelpers.GlobalScale);
        ImGui.InputText("API key", ref apiKey, 64);
        ImGui.SameLine();
        var save = ImGui.Button("Save");
        ImGui.SameLine();
        var web = Home.MineAddress(saved);
        ImGui.BeginDisabled(web == null);
        if (ImGui.Button("Browse on web"))
            MainWindow.OpenMine(web!);
        ImGui.EndDisabled();
        if (web != null && apiKey.Trim() != saved)
            ImGui.TextUnformatted(Home.UnsavedKey);

        if (save)
        {
            var system = configuration.SystemConfiguration;
            var url = apiUrl.Trim();
            var key = apiKey.Trim();
            if (key.Length != 0 && !Guid.TryParse(key, out _))
            {
                message = "Enter a valid Forays API key.";
                return;
            }

            if (url == system.ApiUrl && key != system.ApiKey)
            {
                // Only the key: sharing stays as it is, so the records that wait are not lost.
                system.ApiKey = key;
                configuration.Save();
                message = configuration.CanCrowdsourceData ? "Saved. The new key is being tried now."
                    : "Saved. Tick \"Share what I see\" in General to use it.";
            }
            else if (url != system.ApiUrl)
            {
                configuration.CanCrowdsourceData = false;
                system.ApiUrl = url;
                system.ApiKey = key;
                configuration.Save();
                plugin.ReloadModules();
                message = "Saved. Tick \"Share what I see\" in General again to use these settings.";
            }
        }

        if (message.Length > 0)
            ImGui.TextUnformatted(message);

        ImGui.Spacing();
        ImGui.TextWrapped("A new API URL turns sharing off and deletes unsent records. A new key alone does not.");
        ImGui.Spacing();
        var problem = observations.Problem;
        if (problem.Length > 0)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(1f, 0.35f, 0.35f, 1f));
            ImGui.TextWrapped(problem);
            ImGui.PopStyleColor();
        }
        var waiting = observations.Waiting;
        ImGui.TextWrapped(ObservationUploader.WaitingLine(waiting, observations.PendingCount));
        if (waiting.ClaimableRecords > 0)
        {
            if (ImGui.Button("These records are mine: send them with the current key"))
                observations.ClaimEarlierRecords();
            ImGui.TextWrapped("Only if you recorded them yourself. Records that may already have reached the server are not sent, so nothing is counted twice.");
        }
    }
}
