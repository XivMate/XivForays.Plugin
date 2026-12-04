using XivMate.DataGathering.Forays.Dalamud.Core;

namespace XivForays.Plugin.Tests;

/// <summary>Lifts the global capture sequence above the small literal sequence numbers fixtures use, so a generated
/// sequence cannot equal a fixture's own. Only used inside the serial "Capture key" collection.</summary>
internal static class CaptureKeyFloor
{
    public static void Raise()
    {
        while (CaptureKey.Next() < 1_000_000) CaptureKey.Next();
    }
}
