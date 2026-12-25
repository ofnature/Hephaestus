using System;
using System.Collections.Generic;
using System.Linq;

namespace Hephaestus.Features.Fleet;

public enum FleetRequestPhase
{
    Idle,

    /// <summary>Asking the LAN and collecting offers.</summary>
    Asking,

    /// <summary>One helper took the list and is fetching it: from its retainers, then by gathering.</summary>
    Waiting,

    /// <summary>The helper holds the goods. Handing them over is the next stage, not built yet.</summary>
    Held,

    Failed,
}

/// <summary>
/// The asking side of a fleet gather request (see <see cref="FleetGatherMessage"/>). Pure: frames come in
/// through <see cref="Receive"/>, frames to publish come out of <see cref="TakeOutbox"/>.
///
/// The relay is a UDP broadcast, so a frame can be lost: an ask is repeated while offers are collected,
/// and a take until the helper has been heard. ONE helper takes the whole list (user, 2026-12-06): the one
/// that already HOLDS the most of it (bags and retainers - "so that way don't have to gather it"), then the
/// one that can cover the most items; what it neither holds nor can gather stays on the list
/// (<see cref="Unclaimed"/>). Every offer is kept in <see cref="Offers"/>: who has what is worth seeing by
/// itself. Nothing here has the character - a request can run beside a queue.
/// </summary>
public sealed class FleetRequester
{
    public static readonly TimeSpan Repeat = TimeSpan.FromSeconds(3);

    /// <summary>How long offers are collected before one is picked: every idle helper answers the first ask or the second.</summary>
    public static readonly TimeSpan OfferWindow = TimeSpan.FromSeconds(5);

    public static readonly TimeSpan AskTimeout = TimeSpan.FromSeconds(20);

    /// <summary>A helper reports every <see cref="FleetHelper.Heartbeat"/>; this many seconds of silence and it is taken for gone.</summary>
    public static readonly TimeSpan QuietTimeout = TimeSpan.FromSeconds(60);

    private readonly List<FleetGatherMessage> _outbox = new();
    private readonly Dictionary<string, IReadOnlyList<FleetGatherItem>> _offers = new(StringComparer.OrdinalIgnoreCase);
    private List<FleetGatherItem> _asked = new();
    private string _me = string.Empty;
    private string _id = string.Empty;
    private DateTime _started;
    private DateTime _lastSent;
    private DateTime _lastHeard;
    private bool _helperHeard;

    public FleetRequestPhase Phase { get; private set; }

    /// <summary>A request is out: asking, or a helper is gathering.</summary>
    public bool Active => Phase is FleetRequestPhase.Asking or FleetRequestPhase.Waiting;

    public string Status { get; private set; } = "Idle — nothing asked of the fleet yet.";

    /// <summary>The helper that took the list: "Name@World".</summary>
    public string Helper { get; private set; } = string.Empty;

    /// <summary>What the helper took.</summary>
    public IReadOnlyList<FleetGatherItem> Taken { get; private set; } = Array.Empty<FleetGatherItem>();

    /// <summary>
    /// The answer to the ping: per character that answered, where it has each item asked for (bags, retainers,
    /// saddlebag) and whether it can gather it. Kept after a helper is picked.
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlyList<FleetGatherItem>> Offers => _offers;

    /// <summary>What the helper neither holds nor can gather: it stays on the list.</summary>
    public IReadOnlyList<FleetGatherItem> Unclaimed { get; private set; } = Array.Empty<FleetGatherItem>();

    /// <summary>What the helper says it holds for us, fetched or gathered.</summary>
    public IReadOnlyList<FleetGatherItem> Gathered { get; private set; } = Array.Empty<FleetGatherItem>();

    /// <param name="id">A fresh id for this request (the caller's: a pure class rolls no dice).</param>
    public void Start(string me, string id, IReadOnlyList<FleetGatherItem> items, DateTime now)
    {
        _me = me;
        _id = id;
        _asked = items
            .Where(i => i.ItemId != 0 && i.Count > 0)
            .GroupBy(i => i.ItemId)
            .Select(g => new FleetGatherItem { ItemId = g.Key, Count = g.Sum(i => i.Count) })
            .ToList();
        _offers.Clear();
        _outbox.Clear();
        Helper = string.Empty;
        Taken = Array.Empty<FleetGatherItem>();
        Unclaimed = Array.Empty<FleetGatherItem>();
        Gathered = Array.Empty<FleetGatherItem>();
        _helperHeard = false;

        if (_me.Length == 0 || _asked.Count == 0)
        {
            Phase = FleetRequestPhase.Failed;
            Status = "Nothing to ask for.";
            return;
        }

        Phase = FleetRequestPhase.Asking;
        _started = now;
        SendAsk(now);
        Status = $"Asking the fleet for {_asked.Count} item(s)";
    }

    /// <summary>The player's Stop: the helper is told, and whatever it gathered so far stays with it.</summary>
    public void Stop()
    {
        if (!Active)
            return;

        _outbox.Add(new FleetGatherMessage { Act = FleetGather.Cancel, Id = _id, From = _me, To = Helper, CanTrade = true });
        Phase = FleetRequestPhase.Idle;
        Status = Helper.Length == 0 ? "Stopped asking." : $"Stopped: {Helper} was told to stop gathering.";
    }

    public void Receive(FleetGatherMessage message, DateTime now)
    {
        if (message.Id != _id || FleetGather.Same(message.From, _me))
            return;

        if (message.Act == FleetGather.Offer && Phase == FleetRequestPhase.Asking)
        {
            // A character that cannot hand anything over is no help, whatever it can gather.
            if (!message.CanTrade)
                return;

            var wanted = _asked.Select(i => i.ItemId).ToHashSet();
            var has = message.Items
                .Where(i => wanted.Contains(i.ItemId) && (Useful(i) || i.Saddlebag > 0))
                .GroupBy(i => i.ItemId)
                .Select(g => g.First())
                .ToList();
            if (has.Count > 0)
                _offers[message.From] = has;
            return;
        }

        if (message.Act != FleetGather.StatusAct || Phase != FleetRequestPhase.Waiting || !FleetGather.Same(message.From, Helper))
            return;

        _lastHeard = now;
        _helperHeard = true;
        switch (message.State)
        {
            case FleetGather.Gathering:
                Status = message.Text.Length == 0 ? $"{Helper} is fetching it" : $"{Helper}: {message.Text}";
                break;

            case FleetGather.Holding:
                Gathered = message.Items.ToList();
                Phase = FleetRequestPhase.Held;
                Status = $"{Helper} has {Gathered.Sum(i => i.Count):N0} of {Taken.Sum(i => i.Count):N0} in its bags for you. "
                         + "Handing them over is not built yet: trade for them by hand.";
                break;

            case FleetGather.Failed:
                Phase = FleetRequestPhase.Failed;
                Status = message.Text.Length == 0 ? $"{Helper} gave up." : $"{Helper} gave up: {message.Text}";
                break;
        }
    }

    public void Tick(DateTime now)
    {
        switch (Phase)
        {
            case FleetRequestPhase.Asking:
                TickAsking(now);
                break;

            case FleetRequestPhase.Waiting:
                if (!_helperHeard && now - _lastSent >= Repeat)
                    SendTake(now); // the take may have been lost; a helper takes the same one only once

                if (now - _lastHeard > QuietTimeout)
                {
                    // Not cancelled: a helper that cannot be heard may well still be gathering.
                    Phase = FleetRequestPhase.Failed;
                    Status = _helperHeard
                        ? $"{Helper} went quiet. It may still be gathering — look at that client."
                        : $"{Helper} offered and then never answered.";
                }

                break;
        }
    }

    /// <summary>Frames to publish, oldest first; the caller sends them and they are gone.</summary>
    public IReadOnlyList<FleetGatherMessage> TakeOutbox()
    {
        if (_outbox.Count == 0)
            return Array.Empty<FleetGatherMessage>();

        var frames = _outbox.ToList();
        _outbox.Clear();
        return frames;
    }

    private void TickAsking(DateTime now)
    {
        if (now - _started >= OfferWindow && _offers.Values.Any(o => o.Any(Useful)))
        {
            Pick(now);
            return;
        }

        if (now - _started > AskTimeout)
        {
            Phase = FleetRequestPhase.Failed;
            Status = _offers.Count > 0
                ? "The fleet has some of it only in saddlebags, which nothing takes out yet: see the list below and fetch it by hand."
                : "No paid character answered that holds or can gather any of it. A helper needs \"Help the fleet\" on "
                  + "(Settings > Queue), Daedalus's LAN link on in both clients, and nothing else to do.";
            return;
        }

        if (now - _lastSent >= Repeat)
            SendAsk(now);
    }

    /// <summary>An offered item the helper can actually bring: it holds some in bags or retainers, or can gather it.</summary>
    private static bool Useful(FleetGatherItem offered) => offered.Stock > 0 || offered.CanGather;

    /// <summary>
    /// The helper that already holds the most of what was asked - nothing to gather is the point - then the one
    /// that can cover the most items in full; a tie goes by name, so every run picks the same one.
    /// </summary>
    private void Pick(DateTime now)
    {
        var asked = _asked.ToDictionary(i => i.ItemId, i => i.Count);
        var best = _offers
            .Where(o => o.Value.Any(Useful))
            .OrderByDescending(o => o.Value.Sum(i => Math.Min(asked[i.ItemId], i.Stock)))
            .ThenByDescending(o => o.Value.Count(i => i.CanGather || i.Stock >= asked[i.ItemId]))
            .ThenBy(o => o.Key, StringComparer.OrdinalIgnoreCase)
            .First();

        var brings = best.Value.Where(Useful).Select(i => i.ItemId).ToHashSet();
        var fromStock = best.Value.Sum(i => Math.Min(asked[i.ItemId], i.Stock));
        var gathers = best.Value.Any(i => i.CanGather && i.Stock < asked[i.ItemId]);

        Helper = best.Key;
        Taken = _asked.Where(i => brings.Contains(i.ItemId)).ToList();
        Unclaimed = _asked.Where(i => !brings.Contains(i.ItemId)).ToList();
        Phase = FleetRequestPhase.Waiting;
        _lastHeard = now;
        _helperHeard = false;
        SendTake(now);
        Status = $"{Helper} took {Taken.Count} item(s): {fromStock:N0} it already holds"
                 + (gathers ? ", the rest it gathers" : string.Empty)
                 + (Unclaimed.Count == 0 ? string.Empty : $"; {Unclaimed.Count} it cannot bring stay on the list");
    }

    private void SendAsk(DateTime now)
    {
        _lastSent = now;
        _outbox.Add(new FleetGatherMessage { Act = FleetGather.Ask, Id = _id, From = _me, CanTrade = true, Items = _asked.ToList() });
    }

    private void SendTake(DateTime now)
    {
        _lastSent = now;
        _outbox.Add(new FleetGatherMessage { Act = FleetGather.Take, Id = _id, From = _me, To = Helper, CanTrade = true, Items = Taken.ToList() });
    }
}
