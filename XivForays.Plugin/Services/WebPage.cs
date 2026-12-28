using System;
using System.Threading.Tasks;
using Dalamud.Utility;

namespace XivMate.DataGathering.Forays.Dalamud.Services;

/// <summary>Opens a page in the browser. Not on the calling thread: starting a browser can take a second, and the call
/// comes from the draw or the framework thread.</summary>
internal static class WebPage
{
    public static void Open(string address) => _ = Task.Run(() =>
    {
        try
        {
            Util.OpenLink(address);
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning($"The web page could not be opened ({ex.GetType().Name}).");
        }
    });
}
