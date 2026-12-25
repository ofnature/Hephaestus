using Hephaestus.Features.Fleet;
using Hephaestus.Features.Materials;

namespace Hephaestus.Tests.Features.Fleet;

/// <summary>
/// Materials from the fleet (user, 2026-12-06): one character asks the LAN; an idle paid character that has
/// opted in says what it holds and brings it - off its retainers first, gathering only what is still short.
/// Stage 1: the helper ends by holding the goods.
/// </summary>
public class FleetGatherTests
{
    private const string Crafter = "Korha Crafter@Gilgamesh";
    private const string Miner = "Saar Miner@Gilgamesh";
    private const string Botanist = "Alt Botanist@Gilgamesh";

    private const uint Ore = 1;
    private const uint Log = 2;
    private const uint Cluster = 3;

    private readonly DateTime _start = new(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc);

    private sealed class World : IFleetHelperWorld
    {
        public bool CanHelp { get; set; } = true;

        public HashSet<uint> Gatherable { get; } = new() { Ore, Log };

        public Dictionary<uint, int> Bags { get; } = new();

        public Dictionary<uint, int> Retainers { get; } = new();

        public Dictionary<uint, int> Saddle { get; } = new();

        public IReadOnlyList<FetchItem>? Started { get; private set; }

        public IReadOnlyList<FetchItem>? Withdrawn { get; private set; }

        public bool Refuses { get; set; }

        public bool BellOutOfReach { get; set; }

        public bool Gathering { get; set; }

        public bool Withdrawing { get; set; }

        public string GatherStatus { get; set; } = "Demeter is gathering";

        public string WithdrawStatus { get; set; } = "Walking to the bell";

        public int Stops { get; private set; }

        public bool CanGather(uint itemId) => Gatherable.Contains(itemId);

        public int Held(uint itemId) => Bags.GetValueOrDefault(itemId);

        public int OnRetainers(uint itemId) => Retainers.GetValueOrDefault(itemId);

        public int InSaddlebag(uint itemId) => Saddle.GetValueOrDefault(itemId);

        public bool StartWithdraw(IReadOnlyList<FetchItem> items)
        {
            if (BellOutOfReach)
                return false;

            Withdrawn = items;
            Withdrawing = true;
            return true;
        }

        public string ItemName(uint itemId) => $"item {itemId}";

        public bool StartGather(IReadOnlyList<FetchItem> items)
        {
            if (Refuses)
                return false;

            Started = items;
            Gathering = true;
            return true;
        }

        public void StopFetching()
        {
            Stops++;
            Gathering = false;
            Withdrawing = false;
        }
    }

    private static List<FleetGatherItem> Items(params (uint Id, int Count)[] items)
        => items.Select(i => new FleetGatherItem { ItemId = i.Id, Count = i.Count }).ToList();

    private FleetRequester Asked(params (uint Id, int Count)[] items)
    {
        var requester = new FleetRequester();
        requester.Start(Crafter, "r1", Items(items), _start);
        return requester;
    }

    /// <summary>An offer from a character that holds none of it but can gather each item.</summary>
    private static FleetGatherMessage Offer(string from, params uint[] items)
        => Offer(from, items.Select(i => new FleetGatherItem { ItemId = i, Count = 1, CanGather = true }).ToArray());

    private static FleetGatherMessage Offer(string from, params FleetGatherItem[] items)
        => new() { Act = FleetGather.Offer, Id = "r1", From = from, To = Crafter, CanTrade = true, Items = items.ToList() };

    private static FleetGatherMessage Status(string from, string state, string text = "", List<FleetGatherItem>? items = null)
        => new() { Act = FleetGather.StatusAct, Id = "r1", From = from, To = Crafter, CanTrade = true, State = state, Text = text, Items = items ?? new() };

    private static FleetGatherMessage Ask(params (uint Id, int Count)[] items)
        => new() { Act = FleetGather.Ask, Id = "r1", From = Crafter, CanTrade = true, Items = Items(items) };

    private static FleetGatherMessage Take(string to, params (uint Id, int Count)[] items)
        => new() { Act = FleetGather.Take, Id = "r1", From = Crafter, To = to, CanTrade = true, Items = Items(items) };

    // ---- the codec --------------------------------------------------------------------------------------------

    [Fact]
    public void AFrame_SurvivesTheWire()
    {
        var sent = Take(Miner, (Ore, 40), (Log, 5));
        var read = FleetGather.Parse(FleetGather.Serialize(sent));

        Assert.NotNull(read);
        Assert.Equal((FleetGather.Take, "r1", Crafter, Miner, true), (read!.Act, read.Id, read.From, read.To, read.CanTrade));
        Assert.Equal(new[] { (Ore, 40), (Log, 5) }, read.Items.Select(i => (i.ItemId, i.Count)));
    }

    /// <summary>Extend-only: a newer build's extra fields are ignored, and what is not ours is not read at all.</summary>
    [Theory]
    [InlineData("{\"act\":\"ask\",\"id\":\"r1\",\"from\":\"A@B\",\"somethingNew\":{\"x\":1},\"items\":[{\"itemId\":1,\"count\":2,\"hq\":true}]}", true)]
    [InlineData("{\"act\":\"ask\",\"id\":\"r1\"}", false)]
    [InlineData("{\"leader\":\"A\",\"target\":\"B\"}", false)]
    [InlineData("not json", false)]
    [InlineData("null", false)]
    public void OnlyAFrameOfOurs_IsRead(string json, bool ours)
        => Assert.Equal(ours, FleetGather.Parse(json) != null);

    [Fact]
    public void AnItemWithNoCount_IsDropped()
    {
        var read = FleetGather.Parse("{\"act\":\"ask\",\"id\":\"r1\",\"from\":\"A@B\",\"items\":[{\"itemId\":1,\"count\":0},{\"itemId\":0,\"count\":5},{\"itemId\":2,\"count\":3}]}");
        Assert.Equal(new[] { (2u, 3) }, read!.Items.Select(i => (i.ItemId, i.Count)));
    }

    // ---- the asking side ---------------------------------------------------------------------------------------

    [Fact]
    public void AnAsk_GoesOutAtOnce_AndIsRepeated_BecauseAFrameCanBeLost()
    {
        var requester = Asked((Ore, 40));
        Assert.Equal(FleetGather.Ask, Assert.Single(requester.TakeOutbox()).Act);

        requester.Tick(_start + TimeSpan.FromSeconds(1));
        Assert.Empty(requester.TakeOutbox());

        requester.Tick(_start + FleetRequester.Repeat);
        var again = Assert.Single(requester.TakeOutbox());
        Assert.Equal((FleetGather.Ask, Crafter, true), (again.Act, again.From, again.CanTrade));
    }

    [Fact]
    public void NobodyAnswers_TheRequestEnds_AndSaysWhatAHelperNeeds()
    {
        var requester = Asked((Ore, 40));
        requester.Tick(_start + FleetRequester.AskTimeout + TimeSpan.FromSeconds(1));

        Assert.Equal(FleetRequestPhase.Failed, requester.Phase);
        Assert.False(requester.Active);
        Assert.Contains("Help the fleet", requester.Status);
    }

    /// <summary>
    /// The user's point (2026-12-06): "the main thing is pinging for things the bots might have in a retainer or
    /// saddlebag or on them, so that way don't have to gather it". Whoever HOLDS the most goes first, whatever
    /// another could gather.
    /// </summary>
    [Fact]
    public void TheHelperThatAlreadyHoldsTheMost_IsPicked_OverOneThatWouldHaveToGather()
    {
        var requester = Asked((Ore, 40), (Log, 5));
        requester.Receive(Offer(Botanist, Ore, Log), _start); // could gather both, holds neither
        requester.Receive(Offer(Miner, new FleetGatherItem { ItemId = Ore, Count = 40, Bags = 10, Retainers = 200 }), _start);
        requester.Tick(_start + FleetRequester.OfferWindow);

        Assert.Equal(Miner, requester.Helper);
        Assert.Equal(Ore, Assert.Single(requester.Taken).ItemId);
        Assert.Equal(Log, Assert.Single(requester.Unclaimed).ItemId);
        Assert.Contains("40 it already holds", requester.Status);
        Assert.DoesNotContain("gathers", requester.Status);
    }

    /// <summary>Holding more than was asked is worth no more than holding what was asked.</summary>
    [Fact]
    public void StockCounts_OnlyUpToWhatWasAsked()
    {
        var requester = Asked((Ore, 40), (Log, 5));
        requester.Receive(Offer(Miner, new FleetGatherItem { ItemId = Ore, Count = 40, Retainers = 9000 }), _start);
        requester.Receive(Offer(Botanist,
            new FleetGatherItem { ItemId = Ore, Count = 40, Bags = 40 },
            new FleetGatherItem { ItemId = Log, Count = 5, Retainers = 5 }), _start);
        requester.Tick(_start + FleetRequester.OfferWindow);

        Assert.Equal(Botanist, requester.Helper);
        Assert.Empty(requester.Unclaimed);
    }

    /// <summary>Every answer is kept for the tab to show: who has what, where - the ping itself.</summary>
    [Fact]
    public void EveryOffer_IsKept_SaddlebagsIncluded_ThoughASaddlebagAloneBringsNothing()
    {
        var requester = Asked((Ore, 40));
        requester.Receive(Offer(Botanist, new FleetGatherItem { ItemId = Ore, Count = 40, Saddlebag = 300 }), _start);
        requester.Tick(_start + FleetRequester.OfferWindow);
        Assert.Equal(FleetRequestPhase.Asking, requester.Phase); // nothing it can bring

        Assert.Equal(300, Assert.Single(requester.Offers[Botanist]).Saddlebag);

        requester.Tick(_start + FleetRequester.AskTimeout + TimeSpan.FromSeconds(1));
        Assert.Equal(FleetRequestPhase.Failed, requester.Phase);
        Assert.Contains("saddlebag", requester.Status);
        Assert.Single(requester.Offers); // still there to read
    }

    /// <summary>The user's choice: one idle helper takes it all - the one that can gather the most of it.</summary>
    [Fact]
    public void TheHelperOfferingTheMost_TakesTheLot_AndWhatItCannotGatherStaysOnTheList()
    {
        var requester = Asked((Ore, 40), (Log, 5), (Cluster, 2));
        requester.TakeOutbox();
        requester.Receive(Offer(Botanist, Log), _start + TimeSpan.FromSeconds(1));
        requester.Receive(Offer(Miner, Ore, Log), _start + TimeSpan.FromSeconds(2));

        requester.Tick(_start + TimeSpan.FromSeconds(3)); // still collecting
        Assert.Equal(FleetRequestPhase.Asking, requester.Phase);

        requester.Tick(_start + FleetRequester.OfferWindow);
        Assert.Equal((FleetRequestPhase.Waiting, Miner), (requester.Phase, requester.Helper));
        Assert.Equal(new[] { (Ore, 40), (Log, 5) }, requester.Taken.Select(i => (i.ItemId, i.Count)));
        Assert.Equal(Cluster, Assert.Single(requester.Unclaimed).ItemId);

        var take = requester.TakeOutbox().Last();
        Assert.Equal((FleetGather.Take, Miner), (take.Act, take.To));
        Assert.Equal(new[] { (Ore, 40), (Log, 5) }, take.Items.Select(i => (i.ItemId, i.Count)));
    }

    [Fact]
    public void ATie_GoesByName_SoEveryRunPicksTheSameHelper()
    {
        var requester = Asked((Log, 5));
        requester.Receive(Offer(Miner, Log), _start);
        requester.Receive(Offer(Botanist, Log), _start);
        requester.Tick(_start + FleetRequester.OfferWindow);

        Assert.Equal(Botanist, requester.Helper);
    }

    /// <summary>A free trial character cannot hand anything over: its offer is no help.</summary>
    [Fact]
    public void AnOfferFromACharacterThatCannotTrade_IsNotTaken()
    {
        var requester = Asked((Ore, 40));
        var offer = Offer(Miner, Ore);
        offer.CanTrade = false;
        requester.Receive(offer, _start);
        requester.Tick(_start + FleetRequester.OfferWindow);

        Assert.Equal(FleetRequestPhase.Asking, requester.Phase);
    }

    [Fact]
    public void AnAnswerToAnOlderRequest_IsNotHeard()
    {
        var requester = Asked((Ore, 40));
        var late = Offer(Miner, Ore);
        late.Id = "r0";
        requester.Receive(late, _start);
        requester.Tick(_start + FleetRequester.OfferWindow);

        Assert.Equal(FleetRequestPhase.Asking, requester.Phase);
    }

    [Fact]
    public void TheTake_IsRepeated_UntilTheHelperIsHeard()
    {
        var requester = Asked((Ore, 40));
        requester.Receive(Offer(Miner, Ore), _start);
        var picked = _start + FleetRequester.OfferWindow;
        requester.Tick(picked);
        requester.TakeOutbox();

        requester.Tick(picked + FleetRequester.Repeat);
        Assert.Equal(FleetGather.Take, Assert.Single(requester.TakeOutbox()).Act);

        requester.Receive(Status(Miner, FleetGather.Gathering, "walking to the node"), picked + TimeSpan.FromSeconds(4));
        requester.Tick(picked + FleetRequester.Repeat * 3);
        Assert.Empty(requester.TakeOutbox());
        Assert.Contains("walking to the node", requester.Status);
    }

    [Fact]
    public void TheHelperHoldsTheGoods_TheRequestIsOver_AndSaysTheyMustBeTradedByHand()
    {
        var requester = Waiting((Ore, 40));
        requester.Receive(Status(Miner, FleetGather.Holding, items: Items((Ore, 32))), _start + TimeSpan.FromMinutes(5));

        Assert.Equal(FleetRequestPhase.Held, requester.Phase);
        Assert.False(requester.Active);
        Assert.Equal(32, Assert.Single(requester.Gathered).Count);
        Assert.Contains("32 of 40", requester.Status);
        Assert.Contains("by hand", requester.Status);
    }

    [Fact]
    public void TheHelperGivesUp_TheRequestSaysWhy()
    {
        var requester = Waiting((Ore, 40));
        requester.Receive(Status(Miner, FleetGather.Failed, "bag is full"), _start + TimeSpan.FromMinutes(1));

        Assert.Equal(FleetRequestPhase.Failed, requester.Phase);
        Assert.Contains("bag is full", requester.Status);
    }

    /// <summary>Not cancelled: a helper nobody can hear may still be gathering.</summary>
    [Fact]
    public void AHelperGoneQuiet_EndsTheRequest_WithoutTellingItToStop()
    {
        var requester = Waiting((Ore, 40));
        var heard = _start + TimeSpan.FromSeconds(10);
        requester.Receive(Status(Miner, FleetGather.Gathering), heard);
        requester.TakeOutbox();

        requester.Tick(heard + FleetRequester.QuietTimeout + TimeSpan.FromSeconds(1));
        Assert.Equal(FleetRequestPhase.Failed, requester.Phase);
        Assert.Contains("went quiet", requester.Status);
        Assert.Empty(requester.TakeOutbox());
    }

    [Fact]
    public void AnotherCharactersStatus_IsNotTheHelpers()
    {
        var requester = Waiting((Ore, 40));
        requester.Receive(Status(Botanist, FleetGather.Failed, "busy with another request"), _start + TimeSpan.FromSeconds(8));

        Assert.Equal(FleetRequestPhase.Waiting, requester.Phase);
    }

    [Fact]
    public void Stop_TellsTheHelperToStop()
    {
        var requester = Waiting((Ore, 40));
        requester.TakeOutbox();
        requester.Stop();

        var cancel = Assert.Single(requester.TakeOutbox());
        Assert.Equal((FleetGather.Cancel, Miner), (cancel.Act, cancel.To));
        Assert.False(requester.Active);
    }

    private FleetRequester Waiting(params (uint Id, int Count)[] items)
    {
        var requester = Asked(items);
        requester.Receive(Offer(Miner, items.Select(i => i.Id).ToArray()), _start);
        requester.Tick(_start + FleetRequester.OfferWindow);
        Assert.Equal(FleetRequestPhase.Waiting, requester.Phase);
        return requester;
    }

    // ---- the helping side --------------------------------------------------------------------------------------

    [Fact]
    public void AnAsk_IsAnsweredWithWhatCanBeGathered()
    {
        var world = new World();
        var helper = new FleetHelper(world);
        helper.Receive(Ask((Ore, 40), (Cluster, 2)), Miner, _start);

        var offer = Assert.Single(helper.TakeOutbox());
        Assert.Equal((FleetGather.Offer, "r1", Miner, Crafter, true), (offer.Act, offer.Id, offer.From, offer.To, offer.CanTrade));
        var ore = Assert.Single(offer.Items);
        Assert.Equal((Ore, 40, true, 0), (ore.ItemId, ore.Count, ore.CanGather, ore.Stock));
        Assert.Null(world.Started); // an offer moves nothing
    }

    /// <summary>The ping: where this character has each item - also one nothing can gather, also a saddlebag.</summary>
    [Fact]
    public void AnAsk_IsAnsweredWithWhereItHoldsEachItem()
    {
        var world = new World();
        world.Bags[Ore] = 10;
        world.Retainers[Ore] = 200;
        world.Saddle[Ore] = 300;
        world.Retainers[Cluster] = 5;
        var helper = new FleetHelper(world);
        helper.Receive(Ask((Ore, 40), (Cluster, 2), (Log, 5)), Miner, _start);

        var offer = Assert.Single(helper.TakeOutbox());
        Assert.Equal(
            new[] { (Ore, 10, 200, 300, true), (Cluster, 0, 5, 0, false), (Log, 0, 0, 0, true) },
            offer.Items.Select(i => (i.ItemId, i.Bags, i.Retainers, i.Saddlebag, i.CanGather)));
        Assert.Null(world.Withdrawn); // telling moves nothing
    }

    [Theory]
    [InlineData(false, true, true)] // has not opted in, is busy, or is a free trial: all one answer from the world
    [InlineData(true, false, true)] // nothing on the list its gatherer can reach
    [InlineData(true, true, false)] // the requester cannot be handed anything
    public void NoOffer_WhenItCannotHelp_OrCannotGatherAnyOfIt_OrTheRequesterCannotReceive(bool canHelp, bool gatherable, bool requesterCanTrade)
    {
        var world = new World { CanHelp = canHelp };
        if (!gatherable)
            world.Gatherable.Clear();
        var ask = Ask((Ore, 40));
        ask.CanTrade = requesterCanTrade;

        var helper = new FleetHelper(world);
        helper.Receive(ask, Miner, _start);

        Assert.Empty(helper.TakeOutbox());
    }

    [Fact]
    public void ItsOwnFrames_AndFramesWhileLoggedOut_AreNotHeard()
    {
        var world = new World();
        var helper = new FleetHelper(world);
        helper.Receive(Ask((Ore, 40)), Crafter, _start); // the asker's own client
        helper.Receive(Ask((Ore, 40)), string.Empty, _start);

        Assert.Empty(helper.TakeOutbox());
    }

    /// <summary>What the bags hold already counts: only the rest is gathered.</summary>
    [Fact]
    public void ATake_GathersOnlyWhatTheBagsAreShortOf()
    {
        var world = new World();
        world.Bags[Ore] = 30;
        var helper = new FleetHelper(world);
        helper.Receive(Take(Miner, (Ore, 40), (Log, 5)), Miner, _start);

        Assert.True(helper.Active);
        Assert.Equal(Crafter, helper.Requester);
        Assert.Null(world.Withdrawn);
        Assert.Equal(new[] { (Ore, 40, 10), (Log, 5, 5) }, world.Started!.Select(i => (i.ItemId, i.Target, i.Quantity)));
        var status = Assert.Single(helper.TakeOutbox());
        Assert.Equal((FleetGather.StatusAct, FleetGather.Gathering, Crafter), (status.Act, status.State, status.To));
    }

    /// <summary>"So that way don't have to gather it": everything already in the bags moves nothing at all.</summary>
    [Fact]
    public void EverythingAlreadyInTheBags_IsHeldAtOnce_AndNothingMoves()
    {
        var world = new World();
        world.Bags[Ore] = 100;
        var helper = new FleetHelper(world);
        helper.Receive(Take(Miner, (Ore, 40)), Miner, _start);

        Assert.False(helper.Active);
        Assert.Null(world.Withdrawn);
        Assert.Null(world.Started);
        var report = Assert.Single(helper.TakeOutbox());
        Assert.Equal(FleetGather.Holding, report.State);
        Assert.Equal(40, Assert.Single(report.Items).Count); // what was asked, not all it owns
    }

    /// <summary>The order: bags, then the retainers for what they hold, then gathering for what is still short.</summary>
    [Fact]
    public void ATake_GoesToTheRetainersFirst_ThenGathersWhatIsStillShort()
    {
        var world = new World();
        world.Bags[Ore] = 10;
        world.Retainers[Ore] = 20;
        var helper = new FleetHelper(world);
        helper.Receive(Take(Miner, (Ore, 40)), Miner, _start);

        Assert.Equal(FleetHelpPhase.Withdrawing, helper.Phase);
        Assert.True(helper.Active);
        Assert.Equal((Ore, 30, 20), Assert.Single(world.Withdrawn!.Select(i => (i.ItemId, i.Target, i.Quantity))));
        Assert.Null(world.Started);

        world.Bags[Ore] = 30;
        world.Withdrawing = false;
        var back = _start + TimeSpan.FromMinutes(2);
        helper.Tick(back);
        Assert.Equal(FleetHelpPhase.Gathering, helper.Phase);
        Assert.Equal((Ore, 40, 10), Assert.Single(world.Started!.Select(i => (i.ItemId, i.Target, i.Quantity))));

        world.Bags[Ore] = 40;
        world.Gathering = false;
        helper.Tick(back + TimeSpan.FromMinutes(3));
        Assert.False(helper.Active);
        var report = helper.TakeOutbox().Last();
        Assert.Equal((FleetGather.Holding, 40), (report.State, Assert.Single(report.Items).Count));
    }

    /// <summary>Retainers hold all of it: no gathering, even though it could be gathered.</summary>
    [Fact]
    public void WhatTheRetainersCover_IsNeverGathered()
    {
        var world = new World();
        world.Retainers[Ore] = 500;
        var helper = new FleetHelper(world);
        helper.Receive(Take(Miner, (Ore, 40)), Miner, _start);
        Assert.Equal((Ore, 40, 40), Assert.Single(world.Withdrawn!.Select(i => (i.ItemId, i.Target, i.Quantity))));

        world.Bags[Ore] = 40;
        world.Withdrawing = false;
        helper.Tick(_start + TimeSpan.FromMinutes(2));

        Assert.Null(world.Started);
        Assert.Equal(FleetGather.Holding, helper.TakeOutbox().Last().State);
    }

    /// <summary>Something nothing gathers - a drop, a tomestone material - is still brought when a retainer has it.</summary>
    [Fact]
    public void AnItemItHoldsButCannotGather_IsStillBrought()
    {
        var world = new World();
        world.Retainers[Cluster] = 5;
        var helper = new FleetHelper(world);
        helper.Receive(Take(Miner, (Cluster, 2)), Miner, _start);
        Assert.Equal((Cluster, 2, 2), Assert.Single(world.Withdrawn!.Select(i => (i.ItemId, i.Target, i.Quantity))));

        world.Bags[Cluster] = 2;
        world.Withdrawing = false;
        helper.Tick(_start + TimeSpan.FromMinutes(2));

        var report = helper.TakeOutbox().Last();
        Assert.Equal((FleetGather.Holding, Cluster, 2), (report.State, report.Items.Single().ItemId, report.Items.Single().Count));
    }

    /// <summary>The store was wrong, or no bell could be reached: the bags decide, and gathering covers what it can.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ARetainerTripThatBroughtNothing_FallsBackToGathering(bool tripCouldNotStart)
    {
        var world = new World { BellOutOfReach = tripCouldNotStart };
        world.Retainers[Ore] = 40;
        var helper = new FleetHelper(world);
        helper.Receive(Take(Miner, (Ore, 40)), Miner, _start);

        if (!tripCouldNotStart)
        {
            world.Withdrawing = false; // came back empty-handed
            helper.Tick(_start + TimeSpan.FromMinutes(2));
        }

        Assert.Equal(FleetHelpPhase.Gathering, helper.Phase);
        Assert.Equal((Ore, 40, 40), Assert.Single(world.Started!.Select(i => (i.ItemId, i.Target, i.Quantity))));
    }

    [Fact]
    public void ATakeForSomeoneElse_IsNotOurs()
    {
        var world = new World();
        var helper = new FleetHelper(world);
        helper.Receive(Take(Botanist, (Ore, 40)), Miner, _start);

        Assert.False(helper.Active);
        Assert.Null(world.Started);
        Assert.Empty(helper.TakeOutbox());
    }

    [Theory]
    [InlineData(false, false, "no longer free")]
    [InlineData(true, true, "refused")]
    public void ATakeItCannotHonour_IsTurnedAway_WithTheReason(bool canHelp, bool gathererRefuses, string reason)
    {
        var world = new World { CanHelp = canHelp, Refuses = gathererRefuses };
        var helper = new FleetHelper(world);
        helper.Receive(Take(Miner, (Ore, 40)), Miner, _start);

        Assert.False(helper.Active);
        var status = Assert.Single(helper.TakeOutbox());
        Assert.Equal(FleetGather.Failed, status.State);
        Assert.Contains(reason, status.Text);
    }

    [Fact]
    public void TheSameTakeAgain_StartsNothingNew_AndAnotherRequestIsTurnedAway()
    {
        var world = new World();
        var helper = new FleetHelper(world);
        helper.Receive(Take(Miner, (Ore, 40)), Miner, _start);
        helper.TakeOutbox();
        var first = world.Started;

        helper.Receive(Take(Miner, (Ore, 40)), Miner, _start + TimeSpan.FromSeconds(3));
        Assert.Same(first, world.Started);
        Assert.Empty(helper.TakeOutbox());

        var other = Take(Miner, (Log, 5));
        other.Id = "r2";
        other.From = Botanist;
        helper.Receive(other, Miner, _start + TimeSpan.FromSeconds(4));
        var refusal = Assert.Single(helper.TakeOutbox());
        Assert.Equal((FleetGather.Failed, "r2", Botanist), (refusal.State, refusal.Id, refusal.To));
        Assert.Equal(Crafter, helper.Requester);
    }

    [Fact]
    public void WhileItGathers_ItReports_AndAnswersNoOtherAsk()
    {
        var world = new World { GatherStatus = "at the node" };
        var helper = Gathering(world, (Ore, 40));

        helper.Tick(_start + TimeSpan.FromSeconds(5));
        Assert.Empty(helper.TakeOutbox());

        helper.Tick(_start + FleetHelper.Heartbeat);
        var beat = Assert.Single(helper.TakeOutbox());
        Assert.Equal((FleetGather.Gathering, "at the node"), (beat.State, beat.Text));

        var ask = Ask((Log, 5));
        ask.Id = "r2";
        helper.Receive(ask, Miner, _start + TimeSpan.FromSeconds(12));
        Assert.Empty(helper.TakeOutbox());
    }

    /// <summary>The bags are the witness: what they hold, never more than was asked, is what is held.</summary>
    [Fact]
    public void WhenTheGatheringEnds_ItSaysWhatItHolds_AFewTimes_AndIsFreeAgain()
    {
        var world = new World();
        world.Bags[Ore] = 30;
        var helper = Gathering(world, (Ore, 40), (Log, 5));

        world.Bags[Ore] = 75; // more than was asked
        world.Bags[Log] = 3;
        world.Gathering = false;
        var ended = _start + TimeSpan.FromMinutes(10);
        helper.Tick(ended);

        Assert.False(helper.Active);
        var report = helper.TakeOutbox().Last();
        Assert.Equal((FleetGather.Holding, Crafter), (report.State, report.To));
        Assert.Equal(new[] { (Ore, 40), (Log, 3) }, report.Items.Select(i => (i.ItemId, i.Count)));
        Assert.Contains("43", helper.Status);

        // Said again, since a frame can be lost - then idle, and answering asks once more.
        for (var i = 1; i < FleetHelper.FinalReports; i++)
        {
            helper.Tick(ended + FleetHelper.Heartbeat * i);
            Assert.Equal(FleetGather.Holding, Assert.Single(helper.TakeOutbox()).State);
        }

        Assert.Equal(FleetHelpPhase.Idle, helper.Phase);
        helper.Tick(ended + FleetHelper.Heartbeat * 10);
        Assert.Empty(helper.TakeOutbox());
    }

    [Fact]
    public void GatheringThatBroughtNothing_IsAFailure_WithTheGatherersWords()
    {
        var world = new World();
        var helper = Gathering(world, (Ore, 40));

        world.Gathering = false;
        world.GatherStatus = "bag is full";
        helper.Tick(_start + TimeSpan.FromMinutes(1));

        var report = helper.TakeOutbox().Last();
        Assert.Equal((FleetGather.Failed, "bag is full"), (report.State, report.Text));
    }

    /// <summary>The gatherer needs a moment to say it is running: its first "not running" is not the end.</summary>
    [Fact]
    public void AGathererSlowToStart_IsNotTakenForFinished()
    {
        var world = new World();
        var helper = Gathering(world, (Ore, 40));
        world.Gathering = false;

        helper.Tick(_start + TimeSpan.FromSeconds(1));
        Assert.True(helper.Active);

        helper.Tick(_start + FleetHelper.StartGrace);
        Assert.False(helper.Active);
    }

    [Fact]
    public void ACancelFromTheRequester_StopsTheGathering_AndOnlyTheRequesterMayCancel()
    {
        var world = new World();
        var helper = Gathering(world, (Ore, 40));

        helper.Receive(new FleetGatherMessage { Act = FleetGather.Cancel, Id = "r1", From = Botanist, To = Miner }, Miner, _start + TimeSpan.FromSeconds(5));
        Assert.True(helper.Active);
        Assert.Equal(0, world.Stops);

        helper.Receive(new FleetGatherMessage { Act = FleetGather.Cancel, Id = "r1", From = Crafter, To = Miner }, Miner, _start + TimeSpan.FromSeconds(6));
        Assert.False(helper.Active);
        Assert.Equal(1, world.Stops);
    }

    [Fact]
    public void StoppedByHandOnTheHelper_TheRequesterIsToldAtOnce()
    {
        var world = new World();
        var helper = Gathering(world, (Ore, 40));
        world.Bags[Ore] = 12;

        helper.Stop(_start + TimeSpan.FromMinutes(2));

        Assert.False(helper.Active);
        Assert.Equal(1, world.Stops);
        var report = helper.TakeOutbox().Last();
        Assert.Equal(FleetGather.Holding, report.State);
        Assert.Equal(12, Assert.Single(report.Items).Count);
    }

    private FleetHelper Gathering(World world, params (uint Id, int Count)[] items)
    {
        var helper = new FleetHelper(world);
        helper.Receive(Take(Miner, items), Miner, _start);
        Assert.True(helper.Active);
        helper.TakeOutbox();
        return helper;
    }

    // ---- both sides, frames carried between them -----------------------------------------------------------------

    /// <summary>The whole conversation over a wire that serialises every frame, as the relay does.</summary>
    [Fact]
    public void AskOfferTakeGatherHold_EndToEnd()
    {
        var world = new World();
        var helper = new FleetHelper(world);
        var requester = new FleetRequester();
        var now = _start;

        void Carry()
        {
            foreach (var frame in requester.TakeOutbox())
                helper.Receive(FleetGather.Parse(FleetGather.Serialize(frame))!, Miner, now);
            foreach (var frame in helper.TakeOutbox())
                requester.Receive(FleetGather.Parse(FleetGather.Serialize(frame))!, now);
        }

        requester.Start(Crafter, "r1", Items((Ore, 40), (Cluster, 2)), now);
        Carry();

        now += FleetRequester.OfferWindow;
        requester.Tick(now);
        Carry();
        Assert.Equal((FleetRequestPhase.Waiting, Miner), (requester.Phase, requester.Helper));
        Assert.True(helper.Active);
        var started = Assert.Single(world.Started!);
        Assert.Equal((Ore, 40), (started.ItemId, started.Target));

        world.Bags[Ore] = 40;
        world.Gathering = false;
        now += TimeSpan.FromMinutes(8);
        helper.Tick(now);
        Carry();

        Assert.Equal(FleetRequestPhase.Held, requester.Phase);
        Assert.Equal(40, requester.Gathered.Single().Count);
        Assert.Equal(Cluster, requester.Unclaimed.Single().ItemId);
    }
}
