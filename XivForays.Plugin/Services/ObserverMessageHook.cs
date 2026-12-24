#if XIVFORAYS_DEV
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.Gui.Toast;
using Dalamud.Game.NativeWrapper;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;
using FFXIVClientStructs.FFXIV.Client.Game.Network;
using FFXIVClientStructs.FFXIV.Client.Network;
using XivMate.DataGathering.Forays.Dalamud.Core;

namespace XivMate.DataGathering.Forays.Dalamud.Services;

/// <summary>
/// Job 2044C, development builds only, local observer file only. Everything the game is told around a reward or an
/// enemy death: every inbound message, currency and key item counts, mettle, and the windows and toasts that follow.
/// The message hook sits on the game's own dispatcher, at the address Dalamud's network monitor uses, not on the raw
/// receive function. Each hook does its own work inside a catch and always calls the game's function.
/// </summary>
internal sealed unsafe partial class ObserverMessageHook : IDisposable
{
    private const int HeaderBytes = 16;
    private const int UiLinesPerWindow = 400;
    private const long UiWindowUs = 8_000_000;

    private readonly ObserverLog output;
    private readonly IPluginLog log;
    private readonly IAddonLifecycle addons;
    private readonly IToastGui toasts;
    private readonly string? gameVersion;
    private readonly ObserverMessages ring;
    private readonly byte[] before = new byte[ObserverSize.LookBack];
    private readonly byte[] buffer = new byte[ObserverMessages.ContentCap];
    private Hook<PacketDispatcher.Delegates.OnReceivePacket>? receive;
    private Hook<PacketDispatcher.Delegates.HandleInventoryItemCurrencyPacket>? currency;
    private Hook<PacketDispatcher.Delegates.HandleInventoryItemSymbolicPacket>? symbolic;
    private Hook<CurrencyManager.Delegates.SetItemData>? special;
    private volatile bool active;
    private bool bozja;
    private long seen, sized, unsized, failures, uiUntil = long.MinValue;
    private int uiLines;
    private int warned;

    public ObserverMessageHook(IGameInteropProvider interop, IPluginLog log, ObserverLog output, IAddonLifecycle addons,
        IToastGui toasts, ZoneSwitch zones, string? gameVersion)
    {
        this.interop = interop;
        this.log = log;
        this.output = output;
        this.addons = addons;
        this.toasts = toasts;
        this.gameVersion = gameVersion;
        ring = new ObserverMessages(output.EnqueueRaw);
        output.Statistics = () => string.Create(CultureInfo.InvariantCulture,
            $" messages={seen} sized={sized} unsized={unsized} rawWritten={ring.Written} rawLost={ring.Lost} rawChars={ring.Characters} rawFull={(ring.Full ? 1 : 0)} failures={failures}");
        zones.Count(() => ((receive is { IsDisposed: false, IsEnabled: true } ? 1 : 0) +
            (currency is { IsDisposed: false, IsEnabled: true } ? 1 : 0) +
            (symbolic is { IsDisposed: false, IsEnabled: true } ? 1 : 0) +
            (special is { IsDisposed: false, IsEnabled: true } ? 1 : 0), 0));
        takeOut = zones.Add(ZonePart.Diagnostics, TurnOn, TurnOff, listeners: 1);
    }

    // The first thing these hooks look at. False outside the ticked zones: straight on to the game.
    private volatile bool intercept;
    private readonly IGameInteropProvider interop;
    private readonly Action takeOut;
    private bool tried;

    private void TurnOn()
    {
        if (!tried)
            Make();
        tried = true;
        intercept = true;
        receive?.Enable();
        currency?.Enable();
        symbolic?.Enable();
        special?.Enable();
        addons.RegisterListener(AddonEvent.PostSetup, Addon);
        addons.RegisterListener(AddonEvent.PostRefresh, Addon);
        addons.RegisterListener(AddonEvent.PostShow, Addon);
        toasts.Toast += Toast;
        toasts.QuestToast += QuestToast;
        toasts.ErrorToast += ErrorToast;
    }

    private void TurnOff()
    {
        intercept = active = false;
        toasts.Toast -= Toast;
        toasts.QuestToast -= QuestToast;
        toasts.ErrorToast -= ErrorToast;
        addons.UnregisterListener(Addon);
        special?.Disable();
        symbolic?.Disable();
        currency?.Disable();
        receive?.Disable();
    }

    private void Make()
    {
        receive = Install("msg", () =>
        {
            var table = PacketDispatcher.StaticVirtualTablePointer;
            return table == null ? 0 : (nint)table->OnReceivePacket;
        }, address => interop.HookFromAddress<PacketDispatcher.Delegates.OnReceivePacket>(address, Receive));
        currency = Install("cur", () => PacketDispatcher.Addresses.HandleInventoryItemCurrencyPacket.Value,
            address => interop.HookFromAddress<PacketDispatcher.Delegates.HandleInventoryItemCurrencyPacket>(address, Currency));
        symbolic = Install("sym", () => PacketDispatcher.Addresses.HandleInventoryItemSymbolicPacket.Value,
            address => interop.HookFromAddress<PacketDispatcher.Delegates.HandleInventoryItemSymbolicPacket>(address, Symbolic));
        special = Install("special", () => CurrencyManager.Addresses.SetItemData.Value,
            address => interop.HookFromAddress<CurrencyManager.Delegates.SetItemData>(address, SetSpecial));
    }

    public string Status => string.Create(CultureInfo.InvariantCulture,
        $"{ObserverLog.Build}: {(receive == null && tried ? "MESSAGES NOT AVAILABLE" : output.Full ? "STOPPED, file limit reached" : ring.Full ? "raw messages STOPPED, limit reached" : active ? "recording" : "waiting for a foray")}, messages {seen}, written {ring.Written}, size known {sized}, size unknown {unsized}, content {(gameVersion == ObserverPrivacy.GameVersion ? "on" : "off (other game version)")}, currency {On(currency)}, key items {On(symbolic)}, clusters {On(special)}, failures {failures}");

    public bool RawFull => ring.Full;

    private static string On(object? hook) => hook == null ? "not available" : "on";

    /// <summary>Scope follows the observer. Raw windows are for the Southern Front and Zadnor.</summary>
    public void Scope(bool inScope, uint territory)
    {
        var next = inScope && output.Enabled;
        if (active && !next)
        {
            ring.Clear();
            uiUntil = long.MinValue;
        }
        bozja = ForayZones.IsBozjaField(territory);
        active = next;
    }

    /// <summary>A reward row or an enemy death was just handled. Called from the control message observer.</summary>
    public void Control(uint entity, uint category, uint a1)
    {
        if (!active || !bozja)
            return;
        try
        {
            var reward = category is 378 or 2101 || (category == 517 && a1 is 1232 or 1233 or 4576);
            if (!reward && !(category == 6 && DeathPackets.IsBattleNpc(entity)))
                return;
            var tick = CaptureKey.TickUs();
            ring.Trigger(tick);
            if (reward)
            {
                uiUntil = tick + UiWindowUs;
                uiLines = 0;
            }
            var state = PublicContentBozja.GetState();
            if (state != null)
                Line("mettle", $" cause={(reward ? "reward" : "death")} current={state->CurrentExperience} needed={state->NeededExperience}");
        }
        catch (Exception) { Fail(); }
    }

    private void Receive(PacketDispatcher* self, uint target, nint packet)
    {
        if (!intercept) { receive!.OriginalDisposeSafe(self, target, packet); return; }
        var outer = ObserverGroup.Begin(out var number);
        try
        {
            if (active)
                Note(number, target, packet);
        }
        catch (Exception) { Fail(); }
        try
        {
            receive!.OriginalDisposeSafe(self, target, packet);
        }
        finally
        {
            ObserverGroup.End(outer);
        }
    }

    private void Note(long number, uint target, nint packet)
    {
        seen++;
        if (!bozja || packet == 0 || !Read(packet, buffer.AsSpan(0, HeaderBytes)))
            return;
        var opcode = BitConverter.ToUInt16(buffer, 2);
        var size = Read(packet - ObserverSize.LookBack, before)
            ? ObserverSize.FromOwner(before, packet, target, opcode) : -1;
        if (size < 0) unsized++;
        else sized++;

        var content = ObserverMessages.Content.NotAllowed;
        var length = 0;
        if (ObserverPrivacy.MayKeep(opcode, gameVersion))
        {
            // With no known size only what the game itself reads of this type is taken, so nothing beyond the message is.
            length = Math.Min(size < 0 ? ObserverSize.Safe(opcode) : size, buffer.Length);
            if (!Read(packet, buffer.AsSpan(0, length)))
                (content, length) = (ObserverMessages.Content.Unreadable, 0);
            else if (ObserverPrivacy.HasText(buffer.AsSpan(HeaderBytes, length - HeaderBytes)))
                (content, length) = (ObserverMessages.Content.Text, 0);
            else
                content = ObserverMessages.Content.Kept;
        }
        ring.Add(number, ObserverGroup.Current, CaptureKey.Last, CaptureKey.TickUs(),
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), Environment.CurrentManagedThreadId, target, opcode, size, content,
            buffer.AsSpan(0, length));
    }

    private void Currency(uint target, InventoryItemCurrencyPacket* packet)
    {
        if (!intercept) { currency!.OriginalDisposeSafe(target, packet); return; }
        var line = "";
        try
        {
            if (active && packet != null)
                line = $" context={packet->ContextId} container={packet->InventoryType} slot={packet->Slot} item={packet->ItemId} qty={packet->Quantity}{Old(packet->InventoryType, packet->Slot)}";
        }
        catch (Exception) { Fail(); }
        currency!.OriginalDisposeSafe(target, packet);
        After("cur", line);
    }

    private void Symbolic(uint target, InventoryItemSymbolicPacket* packet)
    {
        if (!intercept) { symbolic!.OriginalDisposeSafe(target, packet); return; }
        var line = "";
        try
        {
            if (active && packet != null)
                line = $" context={packet->ContextId} container={packet->InventoryType} slot={packet->Slot} qty={packet->Quantity} toContainer={packet->TargetInventoryType} toSlot={packet->TargetSlot}{Old(packet->InventoryType, packet->Slot)}";
        }
        catch (Exception) { Fail(); }
        symbolic!.OriginalDisposeSafe(target, packet);
        After("sym", line);
    }

    // Bozjan Clusters are not in any bag: the game keeps them in its currency manager and sets the new total from a
    // control message of type 378 (a1 255, a2 item, a3 most, a4 new total).
    private void SetSpecial(CurrencyManager* self, sbyte specialId, uint item, uint most, uint count, bool unlimited)
    {
        if (!intercept) { special!.OriginalDisposeSafe(self, specialId, item, most, count, unlimited); return; }
        var line = "";
        try
        {
            if (active && self != null)
                line = $" special={specialId} item={item} qty={count} oldQty={self->GetItemCount(item)} max={most} unlimited={(unlimited ? 1 : 0)}";
        }
        catch (Exception) { Fail(); }
        special!.OriginalDisposeSafe(self, specialId, item, most, count, unlimited);
        After("special", line);
    }

    private void After(string hook, string line)
    {
        if (line.Length == 0)
            return;
        try { Line(hook, line); }
        catch (Exception) { Fail(); }
    }

    /// <summary>What the slot held before the change, as fields for the line.</summary>
    internal static string Old(uint container, int slot)
    {
        var manager = InventoryManager.Instance();
        var item = manager == null ? null : manager->GetInventorySlot((InventoryType)container, slot);
        return item == null ? " oldItem=- oldQty=-"
            : string.Create(CultureInfo.InvariantCulture, $" oldItem={item->ItemId} oldQty={item->Quantity}");
    }

    private void Addon(AddonEvent type, AddonArgs args)
    {
        if (!UiOpen())
            return;
        try
        {
            IEnumerable<AtkValuePtr>? values = args switch
            {
                AddonSetupArgs setup => setup.AtkValueEnumerable,
                AddonRefreshArgs refresh => refresh.AtkValueEnumerable,
                _ => null
            };
            var line = new StringBuilder(" ev=").Append(type).Append(" addon=").Append(args.AddonName).Append(" values=");
            var count = 0;
            if (values != null)
                foreach (var value in values)
                {
                    if (count == 24) break;
                    if (count++ > 0) line.Append(',');
                    // Numbers only. Text can hold a player's name, so it is only marked as text.
                    line.Append(value.IsNull ? "-" : value.GetValue() switch
                    {
                        int number => number.ToString(CultureInfo.InvariantCulture),
                        uint number => number.ToString(CultureInfo.InvariantCulture),
                        bool flag => flag ? "1" : "0",
                        null => "-",
                        _ => "x"
                    });
                }
            if (count == 0) line.Append('-');
            uiLines++;
            Line("ui", line.ToString());
        }
        catch (Exception) { Fail(); }
    }

    private bool UiOpen() => active && uiLines < UiLinesPerWindow && CaptureKey.TickUs() <= uiUntil;

    private void Toast(ref SeString message, ref ToastOptions options, ref bool handled) =>
        NoteToast("normal", $" position={(int)options.Position} speed={(int)options.Speed}");

    private void QuestToast(ref SeString message, ref QuestToastOptions options, ref bool handled) =>
        NoteToast("quest", $" position={(int)options.Position} icon={options.IconId} check={(options.DisplayCheckmark ? 1 : 0)} sound={(options.PlaySound ? 1 : 0)}");

    private void ErrorToast(ref SeString message, ref bool handled) => NoteToast("error", "");

    private void NoteToast(string kind, string rest)
    {
        if (!UiOpen())
            return;
        try
        {
            uiLines++;
            Line("toast", $" kind={kind}{rest}");
        }
        catch (Exception) { Fail(); }
    }

    // These lines use no order number of their own: "after" is the last one handed out.
    private void Line(string hook, string rest) => output.Enqueue(string.Create(CultureInfo.InvariantCulture,
        $"after={CaptureKey.Last} tick={CaptureKey.TickUs()} wall={DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()} hook={hook} th={Environment.CurrentManagedThreadId}{rest}"));

    /// <summary>Reads through the operating system, which refuses a bad address instead of stopping the game.</summary>
    private static bool Read(nint address, Span<byte> destination)
    {
        fixed (byte* target = destination)
            return ReadProcessMemory(-1, address, target, (nuint)destination.Length, out var read) != 0 &&
                   read == (nuint)destination.Length;
    }

    [LibraryImport("kernel32.dll")]
    private static partial int ReadProcessMemory(nint process, nint address, byte* buffer, nuint size, out nuint read);

    private Hook<T>? Install<T>(string name, Func<nint> resolve, Func<nint, Hook<T>> create) where T : Delegate
    {
        Hook<T>? made = null;
        try
        {
            var address = resolve();
            if (address != 0)
            {
                made = create(address);
                // The detour reads its field, so hand the hook over before it can run.
                Assign(made);
                return made;
            }
        }
        catch (Exception)
        {
            try { made?.Dispose(); }
            catch (Exception) { }
        }
        Warn($"[dev observer] {name} not available");
        return null;
    }

    private void Assign(object hook)
    {
        switch (hook)
        {
            case Hook<PacketDispatcher.Delegates.OnReceivePacket> h: receive = h; break;
            case Hook<PacketDispatcher.Delegates.HandleInventoryItemCurrencyPacket> h: currency = h; break;
            case Hook<PacketDispatcher.Delegates.HandleInventoryItemSymbolicPacket> h: symbolic = h; break;
            case Hook<CurrencyManager.Delegates.SetItemData> h: special = h; break;
        }
    }

    private void Fail()
    {
        failures++;
        if (System.Threading.Interlocked.Exchange(ref warned, 1) == 0)
            Warn("[dev observer] a message read failed; the game was not affected");
    }

    private void Warn(string message)
    {
        try { log.Warning(message); }
        catch (Exception) { }
    }

    public void Dispose()
    {
        takeOut();
        foreach (var hook in new IDisposable?[] { receive, currency, symbolic, special })
        {
            try { hook?.Dispose(); }
            catch (Exception) { Warn("[dev observer] a hook could not be removed"); }
        }
    }
}
#endif
