using Hephaestus.Features.Materials;

namespace Hephaestus.Tests.Features.Materials;

/// <summary>Materials from kills (user, 2026-12-22): Orion hunts one item at a time, then the character goes back to town.</summary>
public class HuntTripTests
{
    private const uint Field = 140;
    private const uint Town = 130;
    private const uint Hide = 5275;
    private const uint Fleece = 5340;

    private readonly FakeWorld _world = new();
    private DateTime _now = new(2026, 12, 22, 12, 0, 0, DateTimeKind.Utc);

    private static FetchItem Want(uint itemId, int target) => new(itemId, $"item {itemId}", target, target);

    private HuntTrip StartTrip(params FetchItem[] items)
    {
        var trip = new HuntTrip(_world);
        trip.Start(items, _now);
        return trip;
    }

    private void Step(HuntTrip trip)
    {
        _now = _now.AddSeconds(0.5);
        _world.Advance();
        trip.Tick(_now);
    }

    private void RunToEnd(HuntTrip trip, int maxTicks = 2000)
    {
        for (var i = 0; i < maxTicks && trip.Active; i++)
            Step(trip);

        Assert.False(trip.Active, "the trip never ended");
    }

    [Fact]
    public void EachItem_IsHuntedInTurn_UpToItsBagCount_ThenTheCharacterGoesBackToTown()
    {
        var trip = StartTrip(Want(Hide, 6), Want(Fleece, 4));
        RunToEnd(trip);

        Assert.Equal(new[] { (Hide, 6), (Fleece, 4) }, _world.Asked);
        Assert.Equal(6, _world.Bags[Hide]);
        Assert.Equal(4, _world.Bags[Fleece]);
        Assert.Equal(new uint[] { 9 }, _world.Teleports);
        Assert.Equal(Town, _world.Territory);
        Assert.Empty(trip.Notes);
        Assert.False(trip.NeedsPerson);
        Assert.Equal("Hunted everything.", trip.Status);
    }

    [Fact]
    public void WhatTheBagsAlreadyHold_IsNotAskedFor()
    {
        _world.Bags[Hide] = 6;

        RunToEnd(StartTrip(Want(Hide, 6), Want(Fleece, 4)));

        Assert.Equal(new[] { (Fleece, 4) }, _world.Asked);
    }

    /// <summary>An item Orion will not take (too high, no gearset) is noted and the next one is still hunted.</summary>
    [Fact]
    public void AnItemOrionRefuses_GetsItsReason_AndTheNextIsTried()
    {
        _world.Refuses[Hide] = "Wild Boar is level 20, too high for Gladiator 9";

        var trip = StartTrip(Want(Hide, 6), Want(Fleece, 4));
        RunToEnd(trip);

        Assert.Equal("Wild Boar is level 20, too high for Gladiator 9", trip.Notes[Hide]);
        Assert.Equal(4, _world.Bags[Fleece]);
        Assert.Contains("1 item(s) short", trip.Status);
    }

    /// <summary>Nothing was hunted, so the character never left: no teleport.</summary>
    [Fact]
    public void WhenOrionTakesNothing_TheCharacterStaysWhereItIs()
    {
        _world.Territory = Town;
        _world.Refuses[Hide] = "another run is going";

        var trip = StartTrip(Want(Hide, 6));

        Assert.False(trip.Active);
        Assert.Empty(_world.Teleports);
        Assert.Equal("another run is going", trip.Notes[Hide]);
    }

    /// <summary>The bags are the verdict: a hunt that ended short is noted with what Orion said.</summary>
    [Fact]
    public void AHuntThatEndsShort_IsNotedWithOrionsWords()
    {
        _world.Drops[Hide] = 2;
        _world.EndsWith = "the hunt stopped before the count was reached";

        var trip = StartTrip(Want(Hide, 6));
        RunToEnd(trip);

        Assert.Equal(2, _world.Bags[Hide]);
        Assert.Equal("the hunt stopped before the count was reached", trip.Notes[Hide]);
        Assert.Equal(new uint[] { 9 }, _world.Teleports); // still out of the field
    }

    [Fact]
    public void ADeadCharacter_NeedsAPerson_AndNothingElseIsAsked()
    {
        _world.DiesHunting = true;

        var trip = StartTrip(Want(Hide, 6), Want(Fleece, 4));
        RunToEnd(trip);

        Assert.True(trip.NeedsPerson);
        Assert.Equal(new[] { (Hide, 6) }, _world.Asked);
        Assert.Empty(_world.Teleports);
        Assert.Contains("died", trip.Status);
    }

    [Fact]
    public void WithNoCityAttuned_TheTripEndsWhereTheHuntDid()
    {
        _world.TownAetheryte = null;

        var trip = StartTrip(Want(Hide, 6));
        RunToEnd(trip);

        Assert.Empty(_world.Teleports);
        Assert.Equal("Hunted everything.", trip.Status);
    }

    [Fact]
    public void ATeleportThatNeverLands_IsRetried_ThenTheTripEndsSayingSo()
    {
        _world.TeleportsLand = false;

        var trip = StartTrip(Want(Hide, 6));
        RunToEnd(trip);

        Assert.Equal(HuntTrip.MaxAttempts, _world.Teleports.Count);
        Assert.Contains("never landed", trip.Status);
        Assert.False(trip.NeedsPerson);
    }

    /// <summary>
    /// 2026-12-27: the teleport after a hunt came to nothing (most likely hit while casting) and the character
    /// stood 45 seconds in the field before the next try.
    /// </summary>
    [Fact]
    public void ATeleportThatWasInterrupted_IsAskedForAgainWithinSeconds()
    {
        _world.Interrupted = 1;
        var trip = StartTrip(Want(Hide, 6));
        while (_world.Teleports.Count == 0) Step(trip);

        var asked = _now;
        RunToEnd(trip);

        Assert.Equal(2, _world.Teleports.Count);
        Assert.Equal(Town, _world.Territory);
        Assert.InRange((_now - asked).TotalSeconds, 5, 15);
    }

    /// <summary>The cast, the loading screen and a fight are not "nothing happening": no second teleport on top.</summary>
    [Fact]
    public void ATeleportUnderWay_OrAFight_IsNotAskedAgain()
    {
        _world.TeleportsLand = false;
        var trip = StartTrip(Want(Hide, 6));
        while (_world.Teleports.Count == 0) Step(trip);

        _world.Travelling = true;
        for (var i = 0; i < 60; i++) Step(trip);
        _world.Travelling = false;
        _world.Fighting = true;
        for (var i = 0; i < 60; i++) Step(trip);
        Assert.Single(_world.Teleports);

        _world.Fighting = false;
        for (var i = 0; i < 10; i++) Step(trip); // five seconds of quiet: could still be the loading screen coming
        Assert.Single(_world.Teleports);
    }

    [Fact]
    public void Stop_StopsOrionsHunt()
    {
        var trip = StartTrip(Want(Hide, 6));

        trip.Stop();

        Assert.False(trip.Active);
        Assert.Equal(1, _world.Stops);
        Assert.Equal("Stopped.", trip.Status);
    }

    /// <summary>Orion as the trip sees it: a hunt lasts a few ticks, then the bags hold what it dropped.</summary>
    private sealed class FakeWorld : IHuntWorld
    {
        private uint _hunting;
        private int _target;
        private int _ticksLeft;

        public Dictionary<uint, int> Bags { get; } = new();
        public Dictionary<uint, string> Refuses { get; } = new();
        public Dictionary<uint, int> Drops { get; } = new();
        public List<(uint Item, int Target)> Asked { get; } = new();
        public List<uint> Teleports { get; } = new();
        public int Stops { get; private set; }
        public string EndsWith { get; set; } = string.Empty;
        public bool DiesHunting { get; set; }
        public bool TeleportsLand { get; set; } = true;
        public uint? TownAetheryte { get; set; } = 9;

        public uint Territory { get; set; } = Field;
        public bool Dead { get; private set; }
        public bool Fighting { get; set; }
        public bool Ready => !Dead && !Fighting;
        public bool Travelling { get; set; }

        /// <summary>How many teleports come to nothing before one lands.</summary>
        public int Interrupted { get; set; }
        public bool Hunting => _hunting != 0;
        public string HuntStatus { get; private set; } = string.Empty;
        public (uint AetheryteId, uint Territory)? Town => TownAetheryte is { } id ? (id, HuntTripTests.Town) : null;

        public string? StartHunt(uint itemId, int target)
        {
            if (Refuses.TryGetValue(itemId, out var why))
                return why;

            Asked.Add((itemId, target));
            (_hunting, _target, _ticksLeft) = (itemId, target, 6);
            Territory = Field;
            HuntStatus = "killing";
            return null;
        }

        /// <summary>One tick of game time.</summary>
        public void Advance()
        {
            if (_hunting == 0 || --_ticksLeft > 0)
                return;

            if (DiesHunting)
                Dead = true;
            else
                Bags[_hunting] = Drops.TryGetValue(_hunting, out var dropped) ? dropped : _target;
            HuntStatus = EndsWith;
            _hunting = 0;
        }

        public void StopHunt()
        {
            Stops++;
            _hunting = 0;
        }

        public int Held(uint itemId) => Bags.GetValueOrDefault(itemId);

        public bool Teleport(uint aetheryteId)
        {
            Teleports.Add(aetheryteId);
            if (TeleportsLand && Teleports.Count > Interrupted)
                Territory = HuntTripTests.Town;
            return true;
        }

        public void AbortTravel()
        {
        }
    }
}
