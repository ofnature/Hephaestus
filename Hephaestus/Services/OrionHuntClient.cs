using System;
using System.Collections.Generic;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;

namespace Hephaestus.Services;

/// <summary>
/// Hunting, by asking Orion over the gates it publishes (read in its <c>OrionIpc</c>, 2026-12-22):
/// <c>Orion.Hunt.IsDrop(uint)</c> - a mob is known to drop the item; <c>.WhyNot(uint)</c> - why this
/// character cannot hunt it now, empty when it can (Lifestream or Ariadne missing, no gearset for a combat
/// class, the mobs too high for it, no recorded position); <c>.Start(uint item, int count)</c> - hunt
/// until the bags hold the count, on the highest combat class, empty when it started; <c>.IsRunning</c> -
/// true only for a hunt that came through the gate, its last fight included; <c>.Status</c>; <c>.Stop()</c>.
/// Orion picks the mobs and travels; Daedalus fights for it while <c>Orion.IsBusy</c> is true. Orion never
/// sends the character home after a requested hunt - that is ours (<c>Features/Materials/HuntTrip</c>).
///
/// Success is never read from here: the bags are the verdict. Fail-open: Orion not loaded = not a source.
/// </summary>
public sealed class OrionHuntClient
{
    private static readonly TimeSpan CanHuntFor = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan AvailableFor = TimeSpan.FromSeconds(5);

    private readonly IDalamudPluginInterface _pluginInterface;
    private readonly IPluginLog _log;
    private readonly Dictionary<uint, (bool Can, DateTime Until)> _canHunt = new();

    private ICallGateSubscriber<uint, bool>? _isDrop;
    private ICallGateSubscriber<uint, string>? _whyNot;
    private ICallGateSubscriber<uint, int, string>? _start;
    private ICallGateSubscriber<bool>? _isRunning;
    private ICallGateSubscriber<string>? _status;
    private ICallGateSubscriber<object?>? _stop;

    private (bool Available, DateTime Until) _available;

    public OrionHuntClient(IDalamudPluginInterface pluginInterface, IPluginLog log)
    {
        _pluginInterface = pluginInterface;
        _log = log;
    }

    /// <summary>Orion is loaded and publishes the hunt gates.</summary>
    public bool Available
    {
        get
        {
            var now = DateTime.UtcNow;
            if (now >= _available.Until)
            {
                bool available;
                try
                {
                    (_isRunning ??= _pluginInterface.GetIpcSubscriber<bool>("Orion.Hunt.IsRunning")).InvokeFunc();
                    available = true;
                }
                catch
                {
                    available = false;
                }

                _available = (available, now + AvailableFor);
            }

            return _available.Available;
        }
    }

    /// <summary>
    /// Orion's promise that this character can hunt the item unattended: a mob drops it AND nothing stands in
    /// the way. Cached a while: the planner asks per shortfall per plan, and the answer changes rarely.
    /// </summary>
    public bool CanHunt(uint itemId)
    {
        var now = DateTime.UtcNow;
        if (_canHunt.TryGetValue(itemId, out var cached) && now < cached.Until)
            return cached.Can;

        bool can;
        try
        {
            can = (_isDrop ??= _pluginInterface.GetIpcSubscriber<uint, bool>("Orion.Hunt.IsDrop")).InvokeFunc(itemId)
                  && string.IsNullOrEmpty((_whyNot ??= _pluginInterface.GetIpcSubscriber<uint, string>("Orion.Hunt.WhyNot")).InvokeFunc(itemId));
        }
        catch
        {
            can = false;
        }

        _canHunt[itemId] = (can, now + CanHuntFor);
        return can;
    }

    /// <returns>Null when Orion began the hunt, else why it did not.</returns>
    public string? Start(uint itemId, int target)
    {
        try
        {
            var whyNot = (_start ??= _pluginInterface.GetIpcSubscriber<uint, int, string>("Orion.Hunt.Start")).InvokeFunc(itemId, target);
            _log.Information(string.IsNullOrEmpty(whyNot)
                ? $"Hephaestus: Asked Orion to hunt item {itemId} up to {target} in the bags"
                : $"Hephaestus: Orion would not hunt item {itemId}: {whyNot}");
            return string.IsNullOrEmpty(whyNot) ? null : whyNot;
        }
        catch (Exception ex)
        {
            _log.Warning(ex, "Hephaestus: asking Orion to hunt failed");
            return $"Orion could not be reached ({ex.GetType().Name})";
        }
    }

    /// <summary>The hunt we asked for is still going. Orion gone = so is the hunt.</summary>
    public bool Running
    {
        get
        {
            try
            {
                return (_isRunning ??= _pluginInterface.GetIpcSubscriber<bool>("Orion.Hunt.IsRunning")).InvokeFunc();
            }
            catch
            {
                return false;
            }
        }
    }

    public string StatusText
    {
        get
        {
            try
            {
                return (_status ??= _pluginInterface.GetIpcSubscriber<string>("Orion.Hunt.Status")).InvokeFunc() ?? string.Empty;
            }
            catch
            {
                return string.Empty;
            }
        }
    }

    public void Stop()
    {
        try
        {
            (_stop ??= _pluginInterface.GetIpcSubscriber<object?>("Orion.Hunt.Stop")).InvokeAction();
        }
        catch
        {
            // Orion gone: nothing is hunting any more either way.
        }
    }
}
