using System;
using System.Collections.Generic;
using System.Linq;

namespace Hephaestus.Features.Materials;

/// <summary>
/// Everything a hunt reads from and does to the game - the one seam, so the trip itself is pure and
/// tested. The adapter is Services/Game/HuntWorld: Orion's <c>Orion.Hunt.*</c> gates for the hunting,
/// Lifestream for the way back.
/// </summary>
public interface IHuntWorld
{
    /// <summary>Ask Orion to hunt an item until the bags hold <paramref name="target"/>. Null when it started, else why not.</summary>
    string? StartHunt(uint itemId, int target);

    /// <summary>The hunt we asked for is going, its last fight included.</summary>
    bool Hunting { get; }

    /// <summary>What Orion says it is doing; once over, why it stopped short.</summary>
    string HuntStatus { get; }

    void StopHunt();

    int Held(uint itemId);

    bool Dead { get; }

    uint Territory { get; }

    /// <summary>Free to act: logged in, not zoning, not casting, not occupied, not in combat.</summary>
    bool Ready { get; }

    /// <summary>A teleport is under way (Lifestream busy, casting, zoning).</summary>
    bool Travelling { get; }

    /// <summary>A city to go back to: an attuned city aetheryte and the zone it lands in. Null when there is none.</summary>
    (uint AetheryteId, uint Territory)? Town { get; }

    bool Teleport(uint aetheryteId);

    void AbortTravel();
}

/// <summary>
/// Materials that come from kills (user, 2026-12-22: "can you see if you can IPC orion for stuff that is
/// gotten from kills, like boar hide and fleece?"): Orion hunts them, Daedalus fights for Orion, and this
/// trip only asks and watches.
///
/// One item at a time - Orion's gate takes one item and a bag count - in the order given. An item Orion
/// will not start on, or that ends short, gets a note and the next one is tried; like every fetch, the
/// caller judges it by the bags.
///
/// Then BACK TO TOWN. A hunt ends among the mobs it was killing, and what comes next is a crafter
/// kneeling at a crafting log: nobody fights for it. Orion leaves that to the asker on purpose ("where
/// the character goes after it is the asker's business"), so the trip teleports to a city before it
/// says it is done. A teleport that will not happen ends the trip anyway, saying so.
///
/// A dead character is a person-problem (<see cref="NeedsPerson"/>): nothing here raises it.
/// </summary>
public sealed class HuntTrip
{
    public static readonly TimeSpan PollEvery = TimeSpan.FromSeconds(1);

    /// <summary>The way back to town is given up on after this long, however it went.</summary>
    public static readonly TimeSpan GiveUpAfter = TimeSpan.FromSeconds(135);

    /// <summary>
    /// A teleport asked for with nothing happening for this long came to nothing (hit while casting, say) and
    /// is asked for again. UNBROKEN quiet, counted from when things went quiet: the moment between the cast and
    /// the loading screen is not a failure. It used to be 45 seconds from the asking, spent standing in the
    /// field (Grakur, 2026-12-27).
    /// </summary>
    public static readonly TimeSpan RetryAfter = TimeSpan.FromSeconds(8);

    public const int MaxAttempts = 6;

    private enum Step
    {
        Idle,
        Hunting,
        Leaving,
    }

    private readonly IHuntWorld _world;
    private readonly Queue<FetchItem> _queue = new();
    private readonly Dictionary<uint, string> _notes = new();

    private Step _step;
    private FetchItem? _current;
    private bool _went;
    private DateTime _nextPoll;
    private DateTime _stepStarted;
    private DateTime _quietSince;
    private int _attempts;
    private (uint AetheryteId, uint Territory) _town;

    public HuntTrip(IHuntWorld world)
    {
        _world = world;
    }

    public bool Active => _step != Step.Idle;

    /// <summary>Stopped on something only a person can fix (the character died).</summary>
    public bool NeedsPerson { get; private set; }

    /// <summary>What it is doing, or how the last hunt ended.</summary>
    public string Status { get; private set; } = "Idle — nothing asked of Orion yet.";

    /// <summary>Why an item was not brought up to its count, by item id. Empty for items that were.</summary>
    public IReadOnlyDictionary<uint, string> Notes => _notes;

    /// <param name="items">What to hunt: each item up to its <see cref="FetchItem.Target"/> bag count.</param>
    public void Start(IReadOnlyList<FetchItem> items, DateTime now)
    {
        _queue.Clear();
        _notes.Clear();
        NeedsPerson = false;
        _went = false;
        _current = null;

        foreach (var item in items)
            _queue.Enqueue(item);

        Next(now);
    }

    public void Stop()
    {
        if (!Active)
            return;

        if (_step == Step.Hunting)
            _world.StopHunt();
        else
            _world.AbortTravel();

        _queue.Clear();
        _step = Step.Idle;
        Status = "Stopped.";
    }

    public void Tick(DateTime now)
    {
        switch (_step)
        {
            case Step.Hunting:
                TickHunting(now);
                break;
            case Step.Leaving:
                TickLeaving(now);
                break;
        }
    }

    /// <summary>The next item Orion takes; when there is none left, the way back.</summary>
    private void Next(DateTime now)
    {
        while (_queue.Count > 0)
        {
            var item = _queue.Dequeue();
            if (_world.Held(item.ItemId) >= item.Target)
                continue;

            if (_world.StartHunt(item.ItemId, item.Target) is { } whyNot)
            {
                _notes[item.ItemId] = whyNot;
                continue;
            }

            _current = item;
            _went = true;
            _step = Step.Hunting;
            _nextPoll = now + PollEvery;
            Status = $"Orion is hunting {item.Name}";
            return;
        }

        _current = null;
        if (_went)
            Leave(now);
        else
            Finish();
    }

    private void TickHunting(DateTime now)
    {
        if (now < _nextPoll)
            return;

        _nextPoll = now + PollEvery;
        var item = _current!;
        if (_world.Hunting)
        {
            if (_world.HuntStatus is { Length: > 0 } status)
                Status = $"{item.Name}: {status}";
            return;
        }

        if (_world.Dead)
        {
            _notes[item.ItemId] = "the character died";
            NeedsPerson = true;
            _queue.Clear();
            _step = Step.Idle;
            Status = $"The character died hunting {item.Name}.";
            return;
        }

        if (_world.Held(item.ItemId) < item.Target)
            _notes[item.ItemId] = _world.HuntStatus is { Length: > 0 } why ? why : "the hunt ended short";

        Next(now);
    }

    private void Leave(DateTime now)
    {
        if (_world.Town is not { } town || _world.Territory == town.Territory)
        {
            Finish();
            return;
        }

        _town = town;
        _step = Step.Leaving;
        _stepStarted = now;
        _quietSince = default;
        _attempts = 0;
        Status = "Hunt over — going back to town";
    }

    private void TickLeaving(DateTime now)
    {
        if (_world.Dead)
        {
            NeedsPerson = true;
            _step = Step.Idle;
            Status = "The character died on the way back from the hunt.";
            return;
        }

        if (_world.Territory == _town.Territory && _world.Ready && !_world.Travelling)
        {
            Finish();
            return;
        }

        if (now - _stepStarted > GiveUpAfter)
        {
            _world.AbortTravel();
            Finish("the teleport back to town never landed — still where the hunt ended");
            return;
        }

        // Under way, or still in a fight.
        if (_world.Travelling || !_world.Ready)
        {
            _quietSince = now;
            return;
        }

        if (_attempts > 0 && now - _quietSince < RetryAfter)
            return;

        if (_attempts >= MaxAttempts)
        {
            Finish("the teleport back to town never landed — still where the hunt ended");
            return;
        }

        _attempts++;
        _quietSince = now;
        _world.Teleport(_town.AetheryteId);
    }

    private void Finish(string? trouble = null)
    {
        _step = Step.Idle;
        var result = _notes.Count == 0 ? "Hunted everything." : $"Hunting ended; {_notes.Count} item(s) short: {_notes.Values.First()}";
        Status = trouble == null ? result : $"{result} ({trouble})";
    }
}
