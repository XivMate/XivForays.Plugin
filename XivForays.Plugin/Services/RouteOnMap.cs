#if XIVFORAYS_ROUTE
using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Numerics;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using Dalamud.Plugin;
using XivMate.DataGathering.Forays.Dalamud.Core;

namespace XivMate.DataGathering.Forays.Dalamud.Services;

/// <summary>
/// A walk on the game's own map (docs/ROUTE_ON_MAP.md): loads it on a button press, follows the player on the overlay's
/// 500 ms tick and draws inside the overlay's map pass. It has no hook, no listener and no timer of its own and sends nothing.
/// Everything here runs on the game's main thread; only reading and checking a file or a paste runs on a worker, which hands
/// over one finished object.
/// </summary>
internal sealed class RouteOnMap
{
    public const string FileName = "routes.json";
    private const uint White = 0xFFFFFFFFu;
    private const uint Dark = 0xFF202020u;
    private const uint NextColour = 0xFF2070FFu;
    private const float MinStep = 3f; // Screen pixels: shorter pieces of the line are drawn as one.
    private const float ArrowGap = 80f;
    private const int MaxArrows = 150;

    private sealed record Loaded(int Request, RoutePlan[] Plans, string Message, string? Folder = null);

    private readonly string? settingFile; // Holds the folder: it is never in the code.
    private readonly ConcurrentQueue<Loaded> handover = new();
    private int request;
    private RouteWalk[] walks = [];
    private string[] names = [];
    private int chosen;
    private string label = "";
    private string status = "";
    private uint seenTerritory;
    private long lastTick = -10_000;

    public RouteOnMap(IDalamudPluginInterface pluginInterface)
    {
        try { settingFile = Path.Combine(pluginInterface.GetPluginConfigDirectory(), "route-folder.txt"); }
        catch (Exception) { settingFile = null; }
        if (settingFile != null)
            Work(() => new Loaded(0, [], "", File.Exists(settingFile) ? ReadShort(settingFile) : ""));
    }

    public string Message { get; private set; } = "";
    public string Folder = "";
    public string[] Names => names;
    public int Chosen => chosen;
    public string Status => status;
    public bool HasRoute => Walk != null;

    /// <summary>The player stands on the walk's ground (as of the last tick).</summary>
    public bool Here { get; private set; }

    /// <summary>The overlay's timer runs only in ticked zones with a display on.</summary>
    public bool Followed => Environment.TickCount64 - lastTick < 2000;

    private RouteWalk? Walk => chosen < walks.Length ? walks[chosen] : null;

    // ---- Buttons ----

    public void Paste(string? text)
    {
        var id = Begin();
        Work(() => From(id, RouteReader.Read(text), "pasted"));
    }

    public void LoadNewest()
    {
        var id = Begin();
        var folder = Folder.Trim().Trim('"');
        if (folder.Length == 0)
        {
            Message = "Fill in the folder first.";
            return;
        }

        Work(() =>
        {
            var file = new FileInfo(Path.Combine(folder, FileName));
            if (!file.Exists)
                return new Loaded(id, [], $"There is no {FileName} in this folder.");
            if (file.Length > RouteReader.MaxCharacters)
                return new Loaded(id, [], $"{FileName} is too big ({file.Length:N0} bytes).");
            using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            return From(id, RouteReader.Read(reader.ReadToEnd()), "of " + file.LastWriteTime.ToString("HH:mm, d MMM", CultureInfo.InvariantCulture));
        });
    }

    public void SaveFolder()
    {
        if (settingFile == null)
            return;
        var id = Begin();
        var folder = Folder.Trim().Trim('"');
        Work(() =>
        {
            File.WriteAllText(settingFile, folder);
            return new Loaded(id, [], "Folder kept.");
        });
    }

    public void Choose(int index)
    {
        if (index < 0 || index >= walks.Length)
            return;
        chosen = index;
        Here = false; // Until the next tick has looked.
        Refresh();
    }

    public void Clear()
    {
        Begin();
        walks = [];
        names = [];
        chosen = 0;
        Here = false;
        Message = "";
        Refresh();
    }

    public void Step(int by)
    {
        Walk?.Step(by);
        Refresh();
    }

    // ---- Loading ----

    private int Begin()
    {
        Message = "";
        return ++request; // An answer to an older press is dropped.
    }

    private void Work(Func<Loaded> read)
    {
        var id = request;
        Task.Run(() =>
        {
            try { handover.Enqueue(read()); }
            catch (Exception ex) { handover.Enqueue(new Loaded(id, [], $"That did not work ({ex.GetType().Name}).")); }
        });
    }

    private static Loaded From(int id, RouteRead read, string source) => new(id, read.Plans,
        read.Error.Length > 0 ? read.Error : read.Plans.Length == 1 ? $"1 walk, {source}." : $"{read.Plans.Length} walks, {source}.");

    private static string ReadShort(string file)
    {
        using var reader = new StreamReader(file);
        var line = reader.ReadLine()?.Trim() ?? "";
        return line.Length <= 260 ? line : "";
    }

    /// <summary>Takes over what a worker finished. Called by the tick and by the Debug tab, both on the main thread.</summary>
    public void TakeLoaded()
    {
        while (handover.TryDequeue(out var done))
            Take(done);
    }

    private void Take(Loaded done)
    {
        if (done.Folder != null && Folder.Length == 0)
            Folder = done.Folder;
        if (done.Request != request || done.Message.Length == 0)
            return;
        Message = done.Message;
        if (done.Plans.Length == 0)
            return; // The walk on the map stays when the new one is no good.
        walks = Array.ConvertAll(done.Plans, p => new RouteWalk(p));
        names = Array.ConvertAll(done.Plans, p => p.Name);
        chosen = Math.Max(0, Array.FindIndex(done.Plans, p => p.Territory == seenTerritory));
        Here = false;
        Refresh();
    }

    // ---- Following ----

    /// <summary>The overlay's 500 ms tick. No position: the player is not there or the zone is loading.</summary>
    public void Tick(uint territory, uint clientMap, Vector3? position)
    {
        seenTerritory = territory;
        lastTick = Environment.TickCount64;
        TakeLoaded();
        Here = Walk is { } walk && position != null && RouteMaps.Here(walk.Plan, territory, clientMap);
        if (!Here || Walk is not { } mine)
            return;
        mine.Moved(position!.Value.X, position.Value.Z);
        Refresh();
    }

    private void Refresh()
    {
        if (Walk is not { } walk)
        {
            label = status = "";
            return;
        }

        var points = walk.Plan.Points;
        if (walk.Done)
        {
            label = "";
            status = $"All {points.Length} passed.";
            return;
        }

        var next = points[walk.Next];
        var distance = Here && walk.Distance >= 0f ? walk.Distance.ToString("0", CultureInfo.InvariantCulture) + " y" : "";
        label = next.Text.Length > 0 && distance.Length > 0 ? next.Text + "  " + distance : next.Text + distance;
        status = $"{walk.Next} of {points.Length} passed. Next: {next.Number}" + (label.Length > 0 ? "  " + label : "");
    }

    // ---- Drawing (every frame the map is open): no allocation, only prepared strings ----

    public bool Shows(uint territory, uint selected, uint current, uint client) =>
        Here && Walk is { } walk && RouteMaps.Shows(walk.Plan, territory, selected, current, client);

    /// <summary>Under the overlay's marks: the line with small arrows, what is behind the player faint.</summary>
    public void DrawLine(ImDrawListPtr list, in MapView view, float opacity)
    {
        if (Walk is not { } walk)
            return;
        var line = walk.Plan.Line;
        if (line.Length < 2)
            return;
        var passed = walk.LinePassed;
        var bright = Alpha(White, opacity);
        var faint = Alpha(White, opacity * 0.25f);
        var edge = Alpha(0xFF000000u, opacity * 0.6f);
        var from = view.ToScreen(line[0].X, line[0].Y);
        var sinceArrow = ArrowGap / 2f;
        var arrows = 0;
        for (var i = 1; i < line.Length; i++)
        {
            var to = view.ToScreen(line[i].X, line[i].Y);
            var way = to - from;
            var length = way.Length();
            if (length < MinStep && i != passed && i != line.Length - 1)
                continue;
            if (length > 0f && Touches(view, from, to))
            {
                if (i <= passed)
                    list.AddLine(from, to, faint, 1.5f);
                else
                {
                    list.AddLine(from, to, edge, 4f);
                    list.AddLine(from, to, bright, 2f);
                    // The gap is counted from the start of the walk, so the arrows stay put while the map is dragged.
                    if (sinceArrow + length >= ArrowGap && arrows < MaxArrows)
                    {
                        arrows++;
                        Arrow(list, from + way * 0.5f, way / length, bright, edge);
                    }
                }
            }

            sinceArrow += length;
            if (sinceArrow >= ArrowGap)
                sinceArrow = 0f;
            from = to;
        }
    }

    /// <summary>Over the marks: the numbers, the next one large with its text and the distance.</summary>
    public void DrawNumbers(ImDrawListPtr list, in MapView view, float opacity)
    {
        if (Walk is not { } walk)
            return;
        var points = walk.Plan.Points;
        // Backwards, so an earlier number lies on top of a later one at the same place; the next one last of all.
        for (var i = points.Length - 1; i >= 0; i--)
            if (i != walk.Next)
                Number(list, view, points[i], 8f, White, Dark, i < walk.Next ? opacity * 0.3f : opacity);
        if (walk.Done)
            return;
        var next = points[walk.Next];
        if (Number(list, view, next, 12f, White, NextColour, 1f) is not { } at || label.Length == 0)
            return;
        var size = ImGui.CalcTextSize(label);
        var corner = at + new Vector2(18f, -size.Y / 2f);
        if (corner.X + size.X + 4f > view.ClipMax.X)
            corner.X = MathF.Max(view.ClipMin.X + 4f, at.X - 18f - size.X);
        corner.Y = Math.Clamp(corner.Y, view.ClipMin.Y + 2f, MathF.Max(view.ClipMin.Y + 2f, view.ClipMax.Y - size.Y - 2f));
        list.AddRectFilled(corner - new Vector2(4f, 2f), corner + size + new Vector2(4f, 2f), 0xD0000000u, 3f);
        list.AddText(corner, White, label);
    }

    private static Vector2? Number(ImDrawListPtr list, in MapView view, in RoutePoint point, float radius, uint ink, uint paper, float opacity)
    {
        var at = view.ToScreen(point.X, point.Z);
        if (!view.Visible(at, radius + 2f))
            return null;
        list.AddCircleFilled(at, radius, Alpha(paper, opacity), 16);
        list.AddCircle(at, radius, Alpha(ink, opacity), 16, 1.5f);
        var height = radius * 1.6f;
        list.AddText(ImGui.GetFont(), height, at - new Vector2(height * 0.26f * point.Number.Length, height * 0.5f), Alpha(ink, opacity), point.Number, 0f);
        return at;
    }

    private static void Arrow(ImDrawListPtr list, Vector2 at, Vector2 ahead, uint colour, uint edge)
    {
        var side = new Vector2(-ahead.Y, ahead.X);
        list.AddTriangleFilled(at + ahead * 9f, at - ahead * 6f + side * 7f, at - ahead * 6f - side * 7f, edge);
        list.AddTriangleFilled(at + ahead * 7f, at - ahead * 4.5f + side * 5f, at - ahead * 4.5f - side * 5f, colour);
    }

    private static bool Touches(in MapView view, Vector2 a, Vector2 b) =>
        MathF.Max(a.X, b.X) >= view.ClipMin.X && MathF.Min(a.X, b.X) <= view.ClipMax.X &&
        MathF.Max(a.Y, b.Y) >= view.ClipMin.Y && MathF.Min(a.Y, b.Y) <= view.ClipMax.Y;

    private static uint Alpha(uint abgr, float alpha) =>
        (abgr & 0x00FFFFFFu) | ((uint)(Math.Clamp(alpha, 0f, 1f) * ((abgr >> 24) & 0xFF)) << 24);
}
#endif
