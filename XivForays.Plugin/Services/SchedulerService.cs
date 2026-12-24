using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Plugin.Services;

namespace XivMate.DataGathering.Forays.Dalamud.Services;

internal sealed class SchedulerService(IFramework framework, IPluginLog log, Core.ZoneSwitch zones) : IDisposable
{
    // Job 1350F: warns (rate limited, once per handler) when a framework handler takes over 2 ms.
    private readonly Core.HandlerTimer timer = new(message => log.Warning(message));
    private readonly Dictionary<Delegate, Action> stopActions = new();

    /// <summary>Runs only where the part belongs, and a moment longer to finish what is held.</summary>
    private readonly HashSet<Delegate> running = [];
    private bool counted;

    public void ScheduleOnFrameworkThread(Core.ZonePart part, Action action, int intervalMs)
    {
        long nextTick = 0;
        var name = Core.HandlerTimer.NameOf(action);
        void Tick(IFramework _)
        {
            var now = Environment.TickCount64;
            if (now < nextTick)
                return;

            nextTick = now + intervalMs;
            zones.CloseDue();
            timer.Measure(name, action);
        }

        void TurnOnTimer()
        {
            nextTick = 0;
            framework.Update += Tick;
            running.Add(Tick);
        }

        void TurnOffTimer()
        {
            framework.Update -= Tick;
            running.Remove(Tick);
        }

        if (!counted)
        {
            counted = true;
            zones.Count(() => (0, running.Count));
        }

        if (stopActions.ContainsKey(action))
            throw new InvalidOperationException("This timer is already scheduled.");
        stopActions.Add(action, zones.Add(part, TurnOnTimer, TurnOffTimer));
    }

    public void ScheduleOnNewThread(Action<CancellationToken> action, int intervalMs)
    {
        if (stopActions.ContainsKey(action))
            throw new InvalidOperationException("This worker is already scheduled.");

        var source = new CancellationTokenSource();
        var worker = Task.Run(() => RunWorker(action, intervalMs, source.Token));
        stopActions.Add(action, () =>
        {
            try { source.Cancel(); }
            finally { _ = worker.ContinueWith(_ => source.Dispose(), TaskScheduler.Default); }
        });
    }

    private async Task RunWorker(Action<CancellationToken> action, int intervalMs, CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                action(token);
                await Task.Delay(intervalMs, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // The module was stopped.
        }
        catch (Exception ex)
        {
            log.Warning($"A Foray upload worker stopped ({ex.GetType().Name}).");
        }
    }

    public void CancelScheduledTask(Action action) => Cancel(action);

    public void CancelScheduledTask(Action<CancellationToken> action) => Cancel(action);

    private void Cancel(Delegate action)
    {
        if (stopActions.Remove(action, out var stop))
            Core.PluginLifetime.TryStop(stop, m => log.Warning(m));
    }

    public void Dispose()
    {
        foreach (var stop in stopActions.Values)
            Core.PluginLifetime.TryStop(stop, m => log.Warning(m));
        stopActions.Clear();
    }
}
