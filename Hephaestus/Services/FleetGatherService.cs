using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Plugin.Services;
using Hephaestus.Features.Fleet;
using Hephaestus.Features.Materials;

namespace Hephaestus.Services;

/// <summary>
/// Materials from the fleet (user, 2026-12-06): the Gather List's "Ask the fleet" sends what is still
/// missing to the other PAID characters on the LAN. Each idle one that has opted in answers with what it
/// HOLDS - bags, retainers, saddlebag ("the main thing is pinging for things the bots might have ... so that
/// way don't have to gather it") - and what it can gather; one helper brings the lot into its bags: its
/// retainers first, then gathering what is still short. Both sides live here, because every client is both:
/// <see cref="FleetRequester"/> asks, <see cref="FleetHelper"/> answers, the relay carries the frames.
///
/// STAGE 1 ONLY: the helper fetches and says what it holds. Handing the goods over - the company chest
/// when both share a free company, else a trade, the helper coming to the requester (decided the same
/// day) - is not built: they stay in the helper's bags.
///
/// Free trial characters neither ask nor answer: they cannot trade or reach a company chest.
/// </summary>
public sealed class FleetGatherService : IFleetHelperWorld, IDisposable
{
    private readonly RelayClient _relay;
    private readonly DemeterGatherClient _demeter;
    private readonly Func<string> _me;
    private readonly Func<bool> _freeTrial;
    private readonly Func<bool> _helpsFleet;
    private readonly Func<bool> _working;
    private readonly Func<IReadOnlyList<FetchItem>, bool> _startGather;
    private readonly SupplyDesk _desk;
    private readonly Func<uint, int> _saddlebag;
    private readonly Func<uint, int> _held;
    private readonly Func<uint, string> _itemName;
    private readonly IPluginLog _log;
    private readonly FleetRequester _requester = new();
    private readonly FleetHelper _helper;
    private FleetRequestPhase _loggedRequest;
    private FleetHelpPhase _loggedHelp;

    /// <param name="me">This character as "Name@World"; empty while not logged in.</param>
    /// <param name="helpsFleet">This character has "Help the fleet" on.</param>
    /// <param name="working">Something of ours has the character.</param>
    /// <param name="desk">The trips and the Demeter request the helping side borrows, and the retainer store.</param>
    /// <param name="saddlebag">How many of an item the saddlebag holds, when it was opened this session.</param>
    public FleetGatherService(
        RelayClient relay, DemeterGatherClient demeter, Func<string> me, Func<bool> freeTrial, Func<bool> helpsFleet, Func<bool> working,
        SupplyDesk desk, Func<uint, int> saddlebag, Func<uint, int> held, Func<uint, string> itemName, IPluginLog log)
    {
        _relay = relay;
        _demeter = demeter;
        _me = me;
        _freeTrial = freeTrial;
        _helpsFleet = helpsFleet;
        _working = working;
        _startGather = desk.GatherForFleet;
        _desk = desk;
        _saddlebag = saddlebag;
        _held = held;
        _itemName = itemName;
        _log = log;
        _helper = new FleetHelper(this);
        _relay.OnMessage += OnMessage;
    }

    /// <summary>A request of ours is out.</summary>
    public bool Asking => _requester.Active;

    /// <summary>This character is gathering for another.</summary>
    public bool Helping => _helper.Active;

    public string RequestStatus => _requester.Status;

    /// <summary>What the helping side is doing, or why it would not answer an ask right now.</summary>
    public string HelpStatus
    {
        get
        {
            if (!_helpsFleet())
                return "Off for this character (Settings > Queue > Help the fleet).";
            if (_freeTrial())
                return "A free trial character cannot help: it cannot hand anything over.";
            if (_helper.Phase != FleetHelpPhase.Idle)
                return _helper.Status;
            if (_working())
                return "Would not answer right now: Hephaestus has the character.";
            if (_demeter.Available && _demeter.Busy)
                return "Would not answer right now: Demeter is busy (or too old to say whether it is).";
            return (_demeter.Available ? "Ready to help. " : "Ready to help with what it holds (Demeter is not loaded: it gathers nothing). ") + _helper.Status;
        }
    }

    public string LinkStatus => _relay.Status;

    /// <summary>
    /// The answer to the ping, in words: per character that answered, where it has each item. The helper that
    /// took the request is marked; a saddlebag is named because a person can fetch from it, though nothing here does.
    /// </summary>
    public IReadOnlyList<string> OfferLines()
    {
        var lines = new List<string>();
        foreach (var (who, items) in _requester.Offers.OrderBy(o => o.Key, StringComparer.OrdinalIgnoreCase))
        {
            lines.Add(FleetGather.Same(who, _requester.Helper) ? $"{who} (took it):" : $"{who}:");
            foreach (var item in items)
            {
                var where = new List<string>();
                if (item.Bags > 0)
                    where.Add($"{item.Bags:N0} in bags");
                if (item.Retainers > 0)
                    where.Add($"{item.Retainers:N0} on retainers");
                if (item.Saddlebag > 0)
                    where.Add($"{item.Saddlebag:N0} in the saddlebag (by hand)");
                if (item.CanGather)
                    where.Add("can gather it");
                lines.Add($"   {_itemName(item.ItemId)} (asked {item.Count:N0}): {string.Join(", ", where)}");
            }
        }

        return lines;
    }

    /// <summary>Why the button is off; null when a request can go out.</summary>
    public string? WhyNotAsk
        => _freeTrial() ? "A free trial character cannot be handed anything: it cannot trade or use a company chest."
            : _me().Length == 0 ? "Not logged in."
            : !_relay.Available ? "Daedalus is not loaded: there is no LAN link to the other clients."
            : Asking ? "A request is already out."
            : null;

    /// <summary>Ask the fleet for what a list is still short of.</summary>
    public void Ask(IReadOnlyList<FetchItem> items)
    {
        if (WhyNotAsk != null)
            return;

        var wanted = items
            .Where(i => i.Quantity > 0)
            .Select(i => new FleetGatherItem { ItemId = i.ItemId, Count = i.Quantity })
            .ToList();
        _requester.Start(_me(), Guid.NewGuid().ToString("N"), wanted, DateTime.UtcNow);
        Flush();
    }

    public void StopAsking()
    {
        _requester.Stop();
        Flush();
    }

    /// <summary>This client's Stop while helping: the gathering ends and the requester is told.</summary>
    public void StopHelping()
    {
        _helper.Stop(DateTime.UtcNow);
        Flush();
    }

    /// <summary>The character changed: a request and a promise both belonged to the other one.</summary>
    public void Forget()
    {
        StopAsking();
        StopHelping();
    }

    public void Tick(DateTime now)
    {
        _requester.Tick(now);
        _helper.Tick(now);
        Flush();
    }

    public void Dispose() => _relay.OnMessage -= OnMessage;

    // ---- IFleetHelperWorld -----------------------------------------------------------------------------------

    // Demeter is not needed to help: a character with no gatherer still has bags and retainers.
    bool IFleetHelperWorld.CanHelp
        => _helpsFleet() && !_freeTrial() && !_working() && !(_demeter.Available && _demeter.Busy);

    bool IFleetHelperWorld.CanGather(uint itemId) => _demeter.Available && _demeter.CanGather(itemId);

    int IFleetHelperWorld.Held(uint itemId) => _held(itemId);

    int IFleetHelperWorld.OnRetainers(uint itemId) => _desk.RetainerSupply()?.Held(itemId) ?? 0;

    int IFleetHelperWorld.InSaddlebag(uint itemId) => _saddlebag(itemId);

    bool IFleetHelperWorld.StartWithdraw(IReadOnlyList<FetchItem> items) => _desk.WithdrawForFleet(items);

    bool IFleetHelperWorld.Withdrawing => _desk.Withdrawing;

    string IFleetHelperWorld.WithdrawStatus => _desk.WithdrawStatus;

    string IFleetHelperWorld.ItemName(uint itemId) => _itemName(itemId);

    bool IFleetHelperWorld.StartGather(IReadOnlyList<FetchItem> items) => _startGather(items);

    bool IFleetHelperWorld.Gathering => _demeter.Active;

    string IFleetHelperWorld.GatherStatus => _demeter.Status;

    void IFleetHelperWorld.StopFetching() => _desk.StopAll();

    // ---- the relay --------------------------------------------------------------------------------------------

    private void OnMessage(string channel, string json)
    {
        if (channel != FleetGather.Channel || FleetGather.Parse(json) is not { } message)
            return;

        var now = DateTime.UtcNow;
        _requester.Receive(message, now);
        _helper.Receive(message, _me(), now);
        Flush();
    }

    /// <summary>Publish what the two sides queued, and write down every change of phase: READ THOSE LINES when a request goes nowhere.</summary>
    private void Flush()
    {
        foreach (var frame in _requester.TakeOutbox().Concat(_helper.TakeOutbox()))
            _relay.Publish(FleetGather.Channel, FleetGather.Serialize(frame));

        if (_requester.Phase != _loggedRequest)
        {
            _loggedRequest = _requester.Phase;
            _log.Information($"Hephaestus fleet (asking): {_requester.Phase} — {_requester.Status}");
        }

        if (_helper.Phase != _loggedHelp)
        {
            _loggedHelp = _helper.Phase;
            _log.Information($"Hephaestus fleet (helping): {_helper.Phase} — {_helper.Status}");
        }
    }
}
