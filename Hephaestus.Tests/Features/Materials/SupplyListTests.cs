using Hephaestus.Features.Materials;
using Hephaestus.Features.Queue;

namespace Hephaestus.Tests.Features.Materials;

public class SupplyListTests
{
    private const uint Blacksmith = 9;
    private const uint Carpenter = 8;

    private const uint Ore = 1;
    private const uint Shard = 2;
    private const uint Log = 3;
    private const uint RareDrop = 4;
    private const uint Ingot = 100;
    private const uint Lumber = 101;
    private const uint Gemsap = 107;

    private static readonly RecipeInfo[] AllRecipes =
    {
        new(20, Blacksmith, "Bronze Ingot", Ingot, new RecipeInput[] { new(Ore, 3), new(Shard, 1) }),
        new(21, Carpenter, "Maple Lumber", Lumber, new RecipeInput[] { new(Log, 3) }),
        new(24, Carpenter, "Maple Shield", 104, new RecipeInput[] { new(Ingot, 2), new(Lumber, 1) }),
        new(25, Carpenter, "Trophy", 105, new RecipeInput[] { new(Lumber, 1), new(RareDrop, 1) }),
        new(26, Blacksmith, "Medal", 106, new RecipeInput[] { new(Ore, 3), new(RareDrop, 1) }),
        new(27, Carpenter, "Gemsap", Gemsap, new RecipeInput[] { new(Log, 1), new(RareDrop, 1) }),
        new(28, Carpenter, "Hood", 108, new RecipeInput[] { new(Gemsap, 2), new(RareDrop, 1) }),
    };

    private readonly Dictionary<uint, int> _held = new() { [Shard] = 99 };
    private readonly DateTime _now = new(2026, 9, 21, 12, 0, 0, DateTimeKind.Utc);

    private MaterialPlanner Planner() => new(
        id => AllRecipes.Where(r => r.RecipeId == id).Select(r => (RecipeInfo?)r).FirstOrDefault(),
        item => AllRecipes.Where(r => r.ResultItemId == item).Select(r => new RecipeOption(r.RecipeId, r.JobId)).ToList(),
        _ => true,
        item => _held.GetValueOrDefault(item),
        item => item switch { Ore => "Copper Ore", Log => "Maple Log", RareDrop => "Rare Drop", _ => $"item {item}" });

    /// <summary>Ore is sold (2 gil); logs are not, but can be gathered.</summary>
    private (SupplyList Buy, SupplyList Gather) Make(params CraftListItem[] entries)
        => SupplyList.Make(
            Planner(), entries, Carpenter,
            new VendorSupply(item => item == Ore ? 2u : 0u, 100_000),
            new GatherSupply(item => item == Log),
            id => AllRecipes.First(r => r.RecipeId == id).Name,
            _now);

    private static CraftListItem Entry(uint recipeId, int quantity, int crafted = 0) => new() { RecipeId = recipeId, Quantity = quantity, Crafted = crafted };

    /// <summary>
    /// "boar leather is from boar hide" (user, 2026-12-23): a material that is itself a craft this character cannot
    /// make is not a raw material nobody sells - the line says why it is not crafted and what it is made from.
    /// </summary>
    [Fact]
    public void AMaterialThisCharacterCannotCraft_SaysWhy_AndWhatItIsMadeFrom()
    {
        var planner = new MaterialPlanner(
            id => AllRecipes.Where(r => r.RecipeId == id).Select(r => (RecipeInfo?)r).FirstOrDefault(),
            item => AllRecipes.Where(r => r.ResultItemId == item).Select(r => new RecipeOption(r.RecipeId, r.JobId)).ToList(),
            recipe => recipe.JobId == Carpenter,
            item => _held.GetValueOrDefault(item),
            item => item switch { Ore => "Copper Ore", Shard => "Fire Shard", _ => $"item {item}" },
            recipe => $"job {recipe.JobId} is level 5, the recipe needs 20");

        var (_, gather) = SupplyList.Make(
            planner, new[] { Entry(24, 1), Entry(25, 1) }, Carpenter, // a shield (2 ingots, a Blacksmith's) and a trophy (a rare drop)
            new VendorSupply(_ => 0u, 100_000), new GatherSupply(item => item == Log),
            id => AllRecipes.First(r => r.RecipeId == id).Name, _now);

        var ingot = gather.Unobtainable.Single(l => l.ItemId == Ingot);
        Assert.Equal("job 9 is level 5, the recipe needs 20; it is made from 3 × Copper Ore, 1 × Fire Shard", ingot.Why);
        Assert.Null(gather.Unobtainable.Single(l => l.ItemId == RareDrop).Why); // a raw material: nothing to say
        Assert.Null(planner.WhyNotCrafted(Lumber));                             // one it can make
    }

    /// <summary>
    /// What a mob drops (user, 2026-12-22: boar hide, fleece) is on the gather list, marked: Orion hunts it, and it
    /// is never in what goes to Demeter - one item Demeter cannot gather makes it refuse the whole request.
    /// </summary>
    [Fact]
    public void WhatAMobDrops_IsOnTheGatherList_MarkedAsAHunt_AndKeptOutOfWhatDemeterIsSent()
    {
        var (_, gather) = SupplyList.Make(
            Planner(), new[] { Entry(25, 2) }, Carpenter, // 2 trophies = 2 lumber (6 logs) + 2 rare drops
            new VendorSupply(_ => 0u, 100_000),
            new GatherSupply(item => item == Log),
            id => AllRecipes.First(r => r.RecipeId == id).Name,
            _now,
            new HuntSupply(item => item == RareDrop));

        Assert.Equal(new[] { (Log, false), (RareDrop, true) }, gather.Lines.Select(l => (l.ItemId, l.Hunt)));
        Assert.Empty(gather.Unobtainable);
        Assert.Equal(new[] { Log }, gather.Outstanding().Select(i => i.ItemId));
        var hunt = Assert.Single(gather.OutstandingHunt());
        Assert.Equal((RareDrop, 2), (hunt.ItemId, hunt.Target));
        Assert.Equal(2, gather.OutstandingForFleet().Count); // another character may simply hold it
    }

    [Fact]
    public void OnePlan_SplitsIntoABuyListAndAGatherList_NeverClaimingTheSameShortfallTwice()
    {
        _held[Ore] = 6;

        var (buy, gather) = Make(Entry(24, 3)); // 6 ingots = 18 ore; 3 lumber = 9 logs

        var ore = Assert.Single(buy.Lines);
        Assert.Equal((Ore, "Copper Ore", 18, 6, 12), (ore.ItemId, ore.Name, ore.Needed, ore.InBags, ore.Missing));
        Assert.Equal(2u, ore.UnitPrice);
        Assert.Equal(new[] { "Maple Shield" }, ore.For);

        var logs = Assert.Single(gather.Lines);
        Assert.Equal((Log, 9, 0, 9), (logs.ItemId, logs.Needed, logs.InBags, logs.Missing));

        Assert.Equal(24, buy.CostOfMissing);
        Assert.Equal(_now, buy.MadeAt);
    }

    /// <summary>A flag is a request for review; buying its materials IS the review, so flagged entries are listed.</summary>
    [Fact]
    public void FlaggedEntries_AreIncluded_FinishedOnesAreNot()
    {
        var flagged = Entry(24, 1);
        flagged.SkipReason = "short of 6 × Copper Ore";

        var (buy, _) = Make(flagged, Entry(24, 2, crafted: 2));

        Assert.Equal(6, Assert.Single(buy.Lines).Needed);
    }

    [Fact]
    public void InBags_FollowsTheInventory_AndWhatIsOutstandingShrinks()
    {
        var (buy, _) = Make(Entry(24, 1));
        Assert.Equal(new[] { (Ore, 6, 6) }, buy.Outstanding().Select(f => (f.ItemId, f.Target, f.Quantity)));

        _held[Ore] = 4;
        buy.RefreshBags(item => _held.GetValueOrDefault(item));

        Assert.Equal(new[] { (Ore, 6, 2) }, buy.Outstanding().Select(f => (f.ItemId, f.Target, f.Quantity)));
        Assert.Equal(4, buy.CostOfMissing);
        Assert.False(buy.AllDone);

        _held[Ore] = 6;
        buy.RefreshBags(item => _held.GetValueOrDefault(item));
        Assert.True(buy.AllDone);
        Assert.Empty(buy.Outstanding());
    }

    /// <summary>
    /// "Follow the bags" (user, 2026-09-21): a paid account buys the ingots on the market board instead of
    /// smelting them. The list shows them as intermediates; once they are held, a Refresh drops their ore.
    /// </summary>
    [Fact]
    public void BoughtSubCombines_DropTheirMaterials_OnTheNextRefresh()
    {
        var (before, _) = Make(Entry(24, 1));
        Assert.Equal(6, Assert.Single(before.Lines).Needed);
        var ingots = Assert.Single(before.Intermediates, i => i.ItemId == Ingot);
        Assert.Equal(2, ingots.Quantity);

        _held[Ingot] = 2;
        var (after, _) = Make(Entry(24, 1));

        Assert.Empty(after.Lines);
        Assert.DoesNotContain(after.Intermediates, i => i.ItemId == Ingot);
    }

    [Fact]
    public void WhatCannotBeBoughtOrGathered_IsListedAsUnobtainable_OnBothLists()
    {
        var (buy, gather) = Make(Entry(25, 2));

        var rare = Assert.Single(buy.Unobtainable);
        Assert.Equal((RareDrop, "Rare Drop", 2), (rare.ItemId, rare.Name, rare.Missing));
        Assert.Same(buy.Unobtainable, gather.Unobtainable);
    }

    /// <summary>
    /// The roommate took his materials off a retainer (2026-12-05) and the tab went on naming them: an unobtainable
    /// line follows the bags like any other, and is done once they hold it.
    /// </summary>
    [Fact]
    public void WhatIsUnobtainable_FollowsTheBags_AndIsDoneOnceHeld()
    {
        var (_, gather) = Make(Entry(25, 2));
        var rare = Assert.Single(gather.Unobtainable);
        Assert.Equal((2, 0, 2, false), (rare.Needed, rare.InBags, rare.Missing, rare.Done));

        _held[RareDrop] = 1;
        gather.RefreshBags(item => _held.GetValueOrDefault(item));
        Assert.Equal((1, false), (rare.Missing, rare.Done));

        _held[RareDrop] = 2;
        gather.RefreshBags(item => _held.GetValueOrDefault(item));
        Assert.True(rare.Done);
    }

    /// <summary>
    /// "Ask the fleet" (2026-12-06) sends what is unobtainable HERE too: this character's gatherer decided what
    /// counts as gatherable, and another character's may reach what this one cannot. Demeter is sent the lines only.
    /// </summary>
    [Fact]
    public void AFleetRequest_AsksForWhatIsUnobtainableHereToo_ButNotForWhatIsHeld()
    {
        var (_, gather) = Make(Entry(25, 2));
        Assert.Equal(new[] { Log }, gather.Outstanding().Select(i => i.ItemId));
        Assert.Equal(new[] { (Log, 6), (RareDrop, 2) }, gather.OutstandingForFleet().Select(i => (i.ItemId, i.Quantity)));

        _held[RareDrop] = 2;
        gather.RefreshBags(item => _held.GetValueOrDefault(item));
        Assert.Equal(new[] { Log }, gather.OutstandingForFleet().Select(i => i.ItemId));
    }

    /// <summary>
    /// The user's Magitek Repair Materials (2026-12-05: "the send to gathering list isnt working"): the crafts wanted
    /// Earth Crystals Demeter could gather AND Dark Matter Clusters nothing here supplies. The queue's own plan
    /// fetches nothing towards a craft it cannot finish - so the gather list came out empty and there was nothing to
    /// send. A list is for a person, who gets the clusters by hand: it names everything the WHOLE queue is short of.
    /// </summary>
    [Fact]
    public void WhatCanBeGathered_IsListed_EvenWhenAnotherMaterialOfTheCraftIsUnobtainable()
    {
        var (_, gather) = Make(Entry(25, 2)); // 2 lumber = 6 logs; the 2 rare drops come from nowhere

        var logs = Assert.Single(gather.Lines);
        Assert.Equal((Log, 6, 6), (logs.ItemId, logs.Needed, logs.Missing));
        Assert.Equal(2, Assert.Single(gather.Unobtainable).Missing);
        Assert.Equal(new[] { (Log, 6) }, gather.Outstanding().Select(f => (f.ItemId, f.Target)));
    }

    [Fact]
    public void WhatIsSold_IsListed_EvenWhenAnotherMaterialOfTheCraftIsUnobtainable()
    {
        _held[Ore] = 2;

        var (buy, _) = Make(Entry(26, 2)); // 6 ore, 2 held; the 2 rare drops come from nowhere

        var ore = Assert.Single(buy.Lines);
        Assert.Equal((Ore, 6, 4), (ore.ItemId, ore.Needed, ore.Missing));
        Assert.Equal(2, Assert.Single(buy.Unobtainable).Missing);
    }

    /// <summary>
    /// The roommate's Courtly Lover's Hood of Casting (same day): Eucalyptus sits inside a sub-craft (the Gemsap)
    /// beside an aethersand nothing here supplies, and the hood wants that sand again itself. The Eucalyptus is listed.
    /// </summary>
    [Fact]
    public void WhatCanBeGathered_IsListed_FromInsideASubCraftThatIsHeldUpToo()
    {
        var (_, gather) = Make(Entry(28, 1)); // 2 gemsap = 2 logs + 2 rare drops; the hood itself 1 more

        Assert.Equal((Log, 2), (Assert.Single(gather.Lines).ItemId, gather.Lines[0].Needed));
        Assert.Equal(3, Assert.Single(gather.Unobtainable).Missing);
        Assert.Equal(2, Assert.Single(gather.Intermediates, i => i.ItemId == Gemsap).Quantity);
    }

    /// <summary>Part of an entry can be finished from the bags: the list still covers all of it, once.</summary>
    [Fact]
    public void AnEntryHalfCovered_IsListedWhole()
    {
        _held[RareDrop] = 1;

        var (_, gather) = Make(Entry(25, 3)); // 3 lumber = 9 logs; 1 rare drop held, 2 short

        Assert.Equal(9, Assert.Single(gather.Lines).Needed);
        Assert.Equal(2, Assert.Single(gather.Unobtainable).Missing);
    }
}
