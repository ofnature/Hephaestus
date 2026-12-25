using System;
using System.Collections.Generic;
using System.Linq;
using Hephaestus.Features.Materials;

namespace Hephaestus.Features.Fleet;

/// <summary>What the helping side needs of the game, the stores and the gatherer.</summary>
public interface IFleetHelperWorld
{
    /// <summary>
    /// This character may help right now: it has opted in, is on a paid account, and nothing of ours or of
    /// the gatherer's has it.
    /// </summary>
    bool CanHelp { get; }

    /// <summary>How many of an item the bags hold.</summary>
    int Held(uint itemId);

    /// <summary>How many the retainers hold, as last seen (a store); 0 when unknown.</summary>
    int OnRetainers(uint itemId);

    /// <summary>How many the saddlebag holds, if it was opened this session; 0 when unknown. Told, never fetched.</summary>
    int InSaddlebag(uint itemId);

    /// <summary>The gatherer's promise that this character can gather the item unattended; false with no gatherer.</summary>
    bool CanGather(uint itemId);

    string ItemName(uint itemId);

    /// <summary>Start a retainer trip that brings each item up to its target bag count. False when it could not start.</summary>
    bool StartWithdraw(IReadOnlyList<FetchItem> items);

    bool Withdrawing { get; }

    string WithdrawStatus { get; }

    /// <summary>Ask the gatherer to bring each item up to its target bag count. False when it refused.</summary>
    bool StartGather(IReadOnlyList<FetchItem> items);

    /// <summary>The gathering we asked for is still going.</summary>
    bool Gathering { get; }

    string GatherStatus { get; }

    /// <summary>Stop the trip or the gathering in hand.</summary>
    void StopFetching();
}

public enum FleetHelpPhase
{
    Idle,

    /// <summary>At the retainers, taking out what they hold.</summary>
    Withdrawing,

    /// <summary>Gathering what neither the bags nor the retainers covered.</summary>
    Gathering,

    /// <summary>Done; saying so a few times, since a frame can be lost.</summary>
    Reporting,
}

/// <summary>
/// The helping side of a fleet request (see <see cref="FleetGatherMessage"/>). Pure.
///
/// STOCK FIRST (user, 2026-12-06: "the main thing is pinging for things the bots might have in a retainer or
/// saddlebag or on them, so that way don't have to gather it"): an ask is answered with where this character
/// has each item - bags, retainers, saddlebag - and whether it can gather it. Taken, it brings what was asked
/// into its bags in that order: what the bags hold already counts; then a retainer trip for what the store
/// says the retainers hold; then gathering, only for what is still short. The saddlebag is TOLD but not
/// fetched from: nothing here opens it yet.
///
/// It ends by saying how many of each it holds for the requester. Handing them over (the company chest when
/// both share a free company, else a trade) is the next stage and not built: they stay in these bags.
/// </summary>
public sealed class FleetHelper
{
    public static readonly TimeSpan Heartbeat = TimeSpan.FromSeconds(10);

    /// <summary>A trip or the gatherer needs a moment to say it is running.</summary>
    public static readonly TimeSpan StartGrace = TimeSpan.FromSeconds(3);

    /// <summary>How many times the final report is sent.</summary>
    public const int FinalReports = 3;

    private readonly IFleetHelperWorld _world;
    private readonly List<FleetGatherMessage> _outbox = new();
    private List<FleetGatherItem> _taken = new();
    private FleetGatherMessage? _final;
    private string _me = string.Empty;
    private string _id = string.Empty;
    private DateTime _stepStarted;
    private DateTime _lastReport;
    private int _reportsLeft;

    public FleetHelper(IFleetHelperWorld world)
    {
        _world = world;
    }

    public FleetHelpPhase Phase { get; private set; }

    /// <summary>Fetching for someone: the character is taken.</summary>
    public bool Active => Phase is FleetHelpPhase.Withdrawing or FleetHelpPhase.Gathering;

    public string Status { get; private set; } = "Idle — nobody has asked for help yet.";

    /// <summary>Who is being helped: "Name@World".</summary>
    public string Requester { get; private set; } = string.Empty;

    /// <param name="me">This character, "Name@World"; empty while not logged in.</param>
    public void Receive(FleetGatherMessage message, string me, DateTime now)
    {
        if (me.Length == 0 || FleetGather.Same(message.From, me))
            return;

        _me = me;
        switch (message.Act)
        {
            case FleetGather.Ask:
                Offer(message);
                break;

            case FleetGather.Take when FleetGather.Same(message.To, me):
                Take(message, now);
                break;

            case FleetGather.Cancel when Active && message.Id == _id && FleetGather.Same(message.From, Requester):
                _world.StopFetching();
                Phase = FleetHelpPhase.Idle;
                Status = $"{Requester} cancelled. What was fetched stays in the bags.";
                break;
        }
    }

    public void Tick(DateTime now)
    {
        switch (Phase)
        {
            case FleetHelpPhase.Withdrawing:
                if (Busy(_world.Withdrawing, now))
                    Beat(now, _world.WithdrawStatus);
                else
                    GatherTheRest(now); // whatever the trip brought: the bags say what is still short
                break;

            case FleetHelpPhase.Gathering:
                if (Busy(_world.Gathering, now))
                    Beat(now, _world.GatherStatus);
                else
                    Finish(now, _world.GatherStatus);
                break;

            case FleetHelpPhase.Reporting:
                if (now - _lastReport < Heartbeat)
                    break;

                _lastReport = now;
                _outbox.Add(_final!);
                if (--_reportsLeft <= 0)
                    Phase = FleetHelpPhase.Idle;
                break;
        }
    }

    /// <summary>This client's own Stop: the requester is told at once.</summary>
    public void Stop(DateTime now)
    {
        if (!Active)
            return;

        _world.StopFetching();
        Finish(now, "stopped by hand on the helper");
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

    /// <summary>An ask is answered every time it is heard: the requester repeats it because frames get lost.</summary>
    private void Offer(FleetGatherMessage ask)
    {
        // A requester that cannot receive a trade or reach a company chest cannot be helped at all.
        if (Phase != FleetHelpPhase.Idle || !ask.CanTrade || !_world.CanHelp)
            return;

        var has = new List<FleetGatherItem>();
        foreach (var item in ask.Items)
        {
            var offered = new FleetGatherItem
            {
                ItemId = item.ItemId,
                Count = item.Count,
                Bags = _world.Held(item.ItemId),
                Retainers = _world.OnRetainers(item.ItemId),
                Saddlebag = _world.InSaddlebag(item.ItemId),
                CanGather = _world.CanGather(item.ItemId),
            };
            if (offered.Stock > 0 || offered.Saddlebag > 0 || offered.CanGather)
                has.Add(offered);
        }

        if (has.Count == 0)
            return;

        _outbox.Add(new FleetGatherMessage { Act = FleetGather.Offer, Id = ask.Id, From = _me, To = ask.From, CanTrade = true, Items = has });
        Status = $"Told {ask.From} what it has of {has.Count} item(s)";
    }

    private void Take(FleetGatherMessage take, DateTime now)
    {
        if (Phase != FleetHelpPhase.Idle)
        {
            // The same take again (ours was not heard yet) is answered by the next heartbeat; another one is turned away.
            if (take.Id != _id)
                Refuse(take, "busy with another request");
            return;
        }

        if (!_world.CanHelp)
        {
            Refuse(take, "no longer free to help");
            return;
        }

        var items = take.Items
            .Where(i => _world.Held(i.ItemId) > 0 || _world.OnRetainers(i.ItemId) > 0 || _world.CanGather(i.ItemId))
            .ToList();
        if (items.Count == 0)
        {
            Refuse(take, "has none of it and cannot gather any of it");
            return;
        }

        _id = take.Id;
        _taken = items;
        Requester = take.From;

        // The retainers first: what they hold, up to what the bags are short of.
        var withdraw = new List<FetchItem>();
        foreach (var item in items)
        {
            var held = _world.Held(item.ItemId);
            var fromRetainers = Math.Min(item.Count - held, _world.OnRetainers(item.ItemId));
            if (fromRetainers > 0)
                withdraw.Add(new FetchItem(item.ItemId, _world.ItemName(item.ItemId), held + fromRetainers, fromRetainers));
        }

        if (withdraw.Count > 0 && _world.StartWithdraw(withdraw))
        {
            Enter(FleetHelpPhase.Withdrawing, now);
            Status = $"Taking {withdraw.Count} item(s) from the retainers for {Requester}";
            Report(now, _world.WithdrawStatus);
            return;
        }

        GatherTheRest(now);
    }

    /// <summary>After the bags and the retainers: gather what is still short and can be gathered - or be done.</summary>
    private void GatherTheRest(DateTime now)
    {
        var gather = _taken
            .Where(i => _world.Held(i.ItemId) < i.Count && _world.CanGather(i.ItemId))
            .Select(i => new FetchItem(i.ItemId, _world.ItemName(i.ItemId), i.Count, i.Count - _world.Held(i.ItemId)))
            .ToList();

        if (gather.Count > 0 && _world.StartGather(gather))
        {
            Enter(FleetHelpPhase.Gathering, now);
            Status = $"Gathering {gather.Count} item(s) for {Requester}";
            Report(now, _world.GatherStatus);
            return;
        }

        Finish(now, gather.Count > 0 ? "the gatherer refused the list" : _world.WithdrawStatus);
    }

    /// <summary>A trip or a run counts as going while it says so, and for a moment after it was started.</summary>
    private bool Busy(bool running, DateTime now) => running || now - _stepStarted < StartGrace;

    private void Beat(DateTime now, string text)
    {
        if (now - _lastReport >= Heartbeat)
            Report(now, text);
    }

    /// <summary>The fetching ended, however: what the bags hold, up to what was asked, is held for the requester.</summary>
    private void Finish(DateTime now, string why)
    {
        var held = new List<FleetGatherItem>();
        foreach (var item in _taken)
        {
            var have = Math.Clamp(_world.Held(item.ItemId), 0, item.Count);
            if (have > 0)
                held.Add(new FleetGatherItem { ItemId = item.ItemId, Count = have });
        }

        var total = held.Sum(i => i.Count);
        _final = new FleetGatherMessage
        {
            Act = FleetGather.StatusAct,
            Id = _id,
            From = _me,
            To = Requester,
            CanTrade = true,
            State = total > 0 ? FleetGather.Holding : FleetGather.Failed,
            Text = total > 0 ? string.Empty : why,
            Items = held,
        };

        Status = total > 0
            ? $"Holding {total:N0} item(s) for {Requester} (asked: {_taken.Sum(i => i.Count):N0}). Handing them over is not built yet: trade them by hand."
            : $"Has nothing for {Requester}: {why}";

        _outbox.Add(_final);
        _lastReport = now;
        _reportsLeft = FinalReports - 1;
        Phase = _reportsLeft > 0 ? FleetHelpPhase.Reporting : FleetHelpPhase.Idle;
    }

    private void Enter(FleetHelpPhase phase, DateTime now)
    {
        Phase = phase;
        _stepStarted = now;
    }

    private void Report(DateTime now, string text)
    {
        _lastReport = now;
        _outbox.Add(new FleetGatherMessage
        {
            Act = FleetGather.StatusAct,
            Id = _id,
            From = _me,
            To = Requester,
            CanTrade = true,
            State = FleetGather.Gathering,
            Text = text,
        });
    }

    private void Refuse(FleetGatherMessage take, string why)
        => _outbox.Add(new FleetGatherMessage
        {
            Act = FleetGather.StatusAct, Id = take.Id, From = _me, To = take.From, CanTrade = true, State = FleetGather.Failed, Text = why,
        });
}
