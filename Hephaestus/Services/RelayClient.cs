using System;
using System.Text.Json;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;

namespace Hephaestus.Services;

/// <summary>
/// Messages between game clients, over Daedalus's LAN relay (<c>Daedalus.Relay.Publish</c> /
/// <c>Daedalus.Relay.Message</c>) - Charon's <c>RelayClient</c>, the fleet's pattern. The relay ferries
/// opaque {channel, json} frames over a UDP broadcast: to the other PCs on the LAN and to the other game
/// clients on this one.
///
/// What a caller must live with:
/// - The publisher NEVER hears its own frame.
/// - Publish does nothing, silently, while Daedalus is not loaded or its LAN link is off (it is off by
///   default) - and a UDP frame can simply be lost. A conversation repeats itself and times out.
/// - Messages arrive on the framework thread.
/// </summary>
public sealed class RelayClient : IDisposable
{
    private static readonly TimeSpan RosterFor = TimeSpan.FromSeconds(5);

    private readonly ICallGateSubscriber<string, string, object?> _publish;
    private readonly ICallGateSubscriber<string, string, object?> _message;
    private readonly ICallGateSubscriber<string> _roster;
    private readonly IPluginLog _log;
    private (int Count, DateTime Until) _rosterCount;

    /// <summary>Raised on the framework thread for every relay frame from another client: channel, json.</summary>
    public event Action<string, string>? OnMessage;

    public RelayClient(IDalamudPluginInterface pluginInterface, IPluginLog log)
    {
        _log = log;
        _publish = pluginInterface.GetIpcSubscriber<string, string, object?>("Daedalus.Relay.Publish");
        _message = pluginInterface.GetIpcSubscriber<string, string, object?>("Daedalus.Relay.Message");
        _roster = pluginInterface.GetIpcSubscriber<string>("Daedalus.Party.GetRosterJson");
        _message.Subscribe(OnRelayMessage);
    }

    /// <summary>Daedalus is loaded. Whether its LAN link is ON cannot be asked: see <see cref="Status"/>.</summary>
    public bool Available
    {
        get
        {
            try
            {
                return _publish.HasAction;
            }
            catch
            {
                return false;
            }
        }
    }

    /// <summary>For a tooltip and the Debug tab: is there anybody to talk to?</summary>
    public string Status
    {
        get
        {
            if (!Available)
                return "Daedalus is not loaded: there is no LAN link.";

            var count = RosterCount();
            return count == 0
                ? "Daedalus is loaded, but its LAN roster is empty: the LAN link is off, or no other client is on."
                : $"Daedalus's LAN roster lists {count} character(s).";
        }
    }

    /// <summary>Broadcast to every other client. Nothing happens, and nothing is thrown, when Daedalus is absent.</summary>
    public void Publish(string channel, string json)
    {
        try
        {
            _publish.InvokeAction(channel, json);
        }
        catch
        {
            // Daedalus not loaded: the conversation times out and says so.
        }
    }

    public void Dispose() => _message.Unsubscribe(OnRelayMessage);

    /// <summary>Daedalus answers "[]" while its LAN coordinator is off, so an empty roster is the nearest thing to "off".</summary>
    private int RosterCount()
    {
        var now = DateTime.UtcNow;
        if (now < _rosterCount.Until)
            return _rosterCount.Count;

        var count = 0;
        try
        {
            using var roster = JsonDocument.Parse(_roster.InvokeFunc());
            if (roster.RootElement.ValueKind == JsonValueKind.Array)
                count = roster.RootElement.GetArrayLength();
        }
        catch
        {
            // No roster gate, or not JSON: nobody to count.
        }

        _rosterCount = (count, now + RosterFor);
        return count;
    }

    private void OnRelayMessage(string channel, string json)
    {
        try
        {
            OnMessage?.Invoke(channel, json);
        }
        catch (Exception ex)
        {
            _log.Warning(ex, "Hephaestus: a relay message handler failed (channel '{0}')", channel);
        }
    }
}
