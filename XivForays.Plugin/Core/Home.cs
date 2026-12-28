using System;
using System.Collections.Generic;

namespace XivMate.DataGathering.Forays.Dalamud.Core;

internal enum HomeButton : byte { Tracker, Web, Settings }

internal enum HomeTone : byte { Good, Plain, Bad }

/// <summary>The top line of the home window. <paramref name="OffersSharing"/>: one press of the plugin's own fixes it.</summary>
internal readonly record struct HomeTop(string Text, HomeTone Tone, bool OffersSharing = false);

/// <summary>What the home window and "Browse on web" show and open, decided here. The windows only draw it.</summary>
internal static class Home
{
    private const string MinePage = "https://web.xivforays.com/mine";

    public const string PasteKey = "Paste the key you got on Discord";
    public const string BadKey = "That is not a key. It looks like 8-4-4-4-12 letters and numbers.";
    public const string UnsavedKey = "Browse on web opens the saved key. Press Save first to use the one in the box.";

    /// <summary>The player's own page. The key stands behind the #, which a browser does not send to a server. Null without a key.</summary>
    public static string? MineAddress(string? savedKey) =>
        Guid.TryParse(savedKey?.Trim(), out _) ? MinePage + "#key=" + Uri.EscapeDataString(savedKey.Trim()) : null;

    /// <summary>The key field stands on the home window while there is no key, and when the server refuses the one there is.</summary>
    public static bool AsksForKey(string? savedKey, string problem) =>
        MineAddress(savedKey) == null || problem == ObservationUploader.RefusedText;

    /// <summary>The parts from the top down. Without a key there is only Settings.</summary>
    public static IReadOnlyList<HomeButton> Buttons(bool hasKey) =>
        !hasKey ? [HomeButton.Settings] : [HomeButton.Tracker, HomeButton.Web, HomeButton.Settings];

    public static HomeTop Top(uint territory, bool sharing, bool ticked, bool ready, bool otherCopy, string problem)
    {
        if (problem == ObservationUploader.RefusedText)
            return new("Not sending: the server refused your key.", HomeTone.Bad);
        if (!sharing)
            return new("Not recording: sharing is off.", HomeTone.Bad, OffersSharing: true);
        var zone = DebugSummary.ZoneName(territory, ticked);
        if (zone == null)
            return new("Not recording: you are not in a zone we collect from.", HomeTone.Plain);
        if (!ticked)
            return new($"Not recording: tick \"{Tick(territory)}\" in Settings, tab Recording.", HomeTone.Bad);
        if (otherCopy)
            return new("Not recording: another copy of the plugin is recording.", HomeTone.Bad);
        if (!ready)
            return new("Not recording for a moment: the game is loading.", HomeTone.Plain);
        if (problem == ObservationUploader.AddressText)
            return new("Not sending: check the API URL in Settings, tab System.", HomeTone.Bad);
        return new("Recording in " + zone.Replace("Occult Crescent ", ""), HomeTone.Good);
    }

    private static string Tick(uint territory) => ForayZones.IsEureka(territory) ? "Eureka"
        : ForayZones.IsOccultCrescent(territory) ? "Occult Crescent" : "Bozja";

    /// <summary>A problem the top line or the key field does not already say.</summary>
    public static string? Also(string problem) => problem.Length == 0 || problem == ObservationUploader.RefusedText ||
        problem == ObservationUploader.NoKeyText || problem == ObservationUploader.AddressText ? null : problem;

    public static string LastUpload(UploadStatus uploads, DateTimeOffset now)
    {
        if (uploads.LastFailure is { } failure && uploads.LastOutcome != UploadOutcome.Accepted)
            return $"Last upload: did not go through {Ago(now - failure.At)}." +
                   (uploads.LastOutcome is UploadOutcome.Retry or UploadOutcome.Unreachable ? " It is tried again by itself." : "");
        return uploads.LastAcceptedAt is { } at
            ? $"Last upload: {Ago(now - at)}"
            : "Last upload: nothing sent yet since the plugin started. That is fine until there is something to send.";
    }

    private static string Ago(TimeSpan time) => time.TotalMinutes < 1 ? "just now"
        : time.TotalHours < 1 ? Count((int)time.TotalMinutes, "minute")
        : Count((int)time.TotalHours, "hour");

    private static string Count(int count, string unit) => $"{count} {unit}{(count == 1 ? "" : "s")} ago";
}
