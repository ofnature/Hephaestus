using Hephaestus.Features.Crafting;

namespace Hephaestus.Tests.Features.Crafting;

/// <summary>
/// Food and medicine upkeep (the user, 2026-11-30: "the auto food and potion didn't work" - it had never been built):
/// the recipe's food and medicine are used before a craft that would start without them.
/// </summary>
public class CraftRunUpkeepTests
{
    private const uint Recipe = 1234;

    private static readonly CraftRunSettings Settings = new(MaxCraftRetries: 2, GearConditionThresholdPercent: 20);

    private DateTime _now = new(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);

    /// <summary>The log open on our recipe, materials assigned, gear healthy, the character on their feet.</summary>
    private static CraftRunObservation ReadyInLog() => new(
        LogOpen: true,
        SelectedRecipeId: Recipe,
        Craftable: 10,
        IngredientsAssigned: true,
        SynthesisOpen: false,
        Transitioning: false,
        Progress: 0,
        MaxProgress: 0,
        Durability: 0,
        ResultItemCount: 0,
        MinGearConditionPercent: 90);

    private static CraftRunObservation LogClosed() => ReadyInLog() with { LogOpen = false, SelectedRecipeId = 0, Craftable = -1, IngredientsAssigned = false };

    private static ConsumableState Missing(string name = "Rroneek Steak (HQ)", int inBags = 5) => new(true, name, Active: false, SecondsLeft: 0, inBags);

    private static ConsumableState Up(string name = "Rroneek Steak (HQ)", float secondsLeft = 1500, int inBags = 4) => new(true, name, Active: true, secondsLeft, inBags);

    private CraftRunCommand Tick(CraftRun run, CraftRunObservation obs, double advanceSeconds = 1)
    {
        _now = _now.AddSeconds(advanceSeconds);
        return run.Tick(obs, _now);
    }

    private static CraftRun Started(int count = 3)
    {
        var run = new CraftRun();
        run.Start(Recipe, count, Settings);
        return run;
    }

    [Fact]
    public void NothingAskedFor_NothingIsUsed()
    {
        var run = Started();

        Assert.Equal(CraftRunCommand.PressSynthesize, Tick(run, ReadyInLog()));
    }

    [Fact]
    public void TheRecipesFood_IsEatenBeforeSynthesize_AndThenTheCraftStarts()
    {
        var run = Started();

        Assert.Equal(CraftRunCommand.UseFood, Tick(run, ReadyInLog() with { Food = Missing() }));
        Assert.Contains("Eating Rroneek Steak (HQ)", run.Status);

        // Nothing else is pressed while the meal goes down, whatever the buff says in the meantime.
        Assert.Equal(CraftRunCommand.None, Tick(run, ReadyInLog() with { Food = Up() }, advanceSeconds: 1));
        Assert.Equal(CraftRunCommand.PressSynthesize, Tick(run, ReadyInLog() with { Food = Up() }, advanceSeconds: 3));
    }

    [Fact]
    public void ABuffWithTimeLeft_IsLeftAlone_AndOneAboutToRunOut_IsRenewed()
    {
        var fine = Started();
        Assert.Equal(CraftRunCommand.PressSynthesize, Tick(fine, ReadyInLog() with { Food = Up(secondsLeft: 60) }));

        var ending = Started();
        Assert.Equal(CraftRunCommand.UseFood, Tick(ending, ReadyInLog() with { Food = Up(secondsLeft: CraftRun.UpkeepMarginSeconds - 1) }));
    }

    [Fact]
    public void FoodFirst_ThenMedicine_ThenTheCraft()
    {
        var run = Started();
        var medicine = Missing("Cunning Craftsman's Tisane (HQ)", inBags: 3);

        Assert.Equal(CraftRunCommand.UseFood, Tick(run, ReadyInLog() with { Food = Missing(), Medicine = medicine }));
        Assert.Equal(CraftRunCommand.UseMedicine, Tick(run, ReadyInLog() with { Food = Up(), Medicine = medicine }, advanceSeconds: 4));
        Assert.Contains("Using Cunning Craftsman's Tisane (HQ)", run.Status);
        Assert.Equal(CraftRunCommand.PressSynthesize, Tick(run, ReadyInLog() with { Food = Up(), Medicine = Up("Cunning Craftsman's Tisane (HQ)", 890, 2) }, advanceSeconds: 4));
    }

    /// <summary>The game takes no item from a kneeling character: the log is closed, the character stands, eats, and the log comes back.</summary>
    [Fact]
    public void Kneeling_TheStanceIsLeftFirst_ThenTheMeal_ThenTheLogIsReopened()
    {
        var run = Started();
        var kneeling = ReadyInLog() with { InStance = true, Food = Missing() };

        Assert.Equal(CraftRunCommand.LeaveStance, Tick(run, kneeling));
        Assert.Contains("Leaving the crafting stance", run.Status);

        // The log is gone, the character still getting up: wait, press nothing.
        Assert.Equal(CraftRunCommand.None, Tick(run, LogClosed() with { InStance = true, Food = Missing() }));
        Assert.Contains("Standing up", run.Status);

        Assert.Equal(CraftRunCommand.UseFood, Tick(run, LogClosed() with { Food = Missing() }));
        Assert.Equal(CraftRunCommand.OpenRecipe, Tick(run, LogClosed() with { Food = Up() }, advanceSeconds: 4));
        Assert.Equal(CraftRunCommand.PressSynthesize, Tick(run, ReadyInLog() with { Food = Up() }));
    }

    [Fact]
    public void Kneeling_WithNothingLeftToCraft_TheRunEndsOnTheMaterials_AndNoMealIsSpent()
    {
        var run = Started();

        Assert.Equal(CraftRunCommand.None, Tick(run, ReadyInLog() with { InStance = true, Food = Missing(), Craftable = 0 }));
        Assert.Equal(CraftRunHalt.OutOfMaterials, run.HaltKind);
    }

    [Fact]
    public void ACharacterThatNeverStandsUp_HaltsTheRun_SayingSo()
    {
        var run = Started();
        Tick(run, ReadyInLog() with { InStance = true, Food = Missing() });

        var stuck = LogClosed() with { InStance = true, Food = Missing() };
        Tick(run, stuck);
        Tick(run, stuck, advanceSeconds: CraftRun.StandTimeout.TotalSeconds + 1);

        Assert.Equal(CraftRunHalt.Consumable, run.HaltKind);
        Assert.Contains("could not leave the crafting stance", run.Status);
    }

    [Fact]
    public void ALogThatWillNotClose_HaltsTheRun_AsAConsumableProblem()
    {
        var run = Started();
        var kneeling = ReadyInLog() with { InStance = true, Food = Missing() };

        for (var i = 0; i < CraftRun.MaxRepeats + 2 && run.Active; i++)
            Tick(run, kneeling);

        Assert.Equal(CraftRunHalt.Consumable, run.HaltKind);
        Assert.Contains("would not close", run.Status);
    }

    [Fact]
    public void OutOfTheFood_TheRunHalts_NamingIt_AndResumesOnceRestocked()
    {
        var run = Started();

        Assert.Equal(CraftRunCommand.None, Tick(run, ReadyInLog() with { Food = Missing(inBags: 0) }));
        Assert.False(run.Active);
        Assert.Equal(CraftRunHalt.Consumable, run.HaltKind);
        Assert.Contains("out of Rroneek Steak (HQ)", run.Status);
        Assert.True(run.CanResume);

        run.Resume(Settings);
        Assert.Equal(CraftRunCommand.UseFood, Tick(run, ReadyInLog() with { Food = Missing(inBags: 10) }));
    }

    /// <summary>One press and a wait, twice at most: a meal the game will not take is not pressed for ever.</summary>
    [Fact]
    public void AMealTheGameWillNotTake_IsTriedTwice_ThenTheRunHalts()
    {
        var run = Started();
        var hungry = ReadyInLog() with { Food = Missing() };

        Assert.Equal(CraftRunCommand.UseFood, Tick(run, hungry));
        Assert.Equal(CraftRunCommand.None, Tick(run, hungry, advanceSeconds: 1)); // the wait after a press
        Assert.Equal(CraftRunCommand.UseFood, Tick(run, hungry, advanceSeconds: 3));
        Assert.Equal(CraftRunCommand.None, Tick(run, hungry, advanceSeconds: 4));

        Assert.Equal(CraftRunHalt.Consumable, run.HaltKind);
        Assert.Contains("could not use Rroneek Steak (HQ)", run.Status);
    }

    /// <summary>
    /// The bags are the witness that a press landed. If one went and the buff still does not read as ours, the fault
    /// is in the reading: a second meal is never spent on it, and the craft goes on.
    /// </summary>
    [Fact]
    public void AMealThatLeftTheBags_ButShowsNoBuffWeKnow_IsNeverEatenTwice_AndTheCraftGoesOn()
    {
        var run = Started(count: 2);

        Assert.Equal(CraftRunCommand.UseFood, Tick(run, ReadyInLog() with { Food = Missing(inBags: 5) }));
        var eatenUnseen = ReadyInLog() with { Food = Missing(inBags: 4) };
        Assert.Equal(CraftRunCommand.PressSynthesize, Tick(run, eatenUnseen, advanceSeconds: 4));

        // ...and not before the next craft of the run either.
        Tick(run, eatenUnseen with { LogOpen = false, SynthesisOpen = true, Progress = 100, MaxProgress = 100, Durability = 10 });
        Tick(run, eatenUnseen with { ResultItemCount = 1 });
        Assert.Equal(1, run.Completed);
        Assert.Equal(CraftRunCommand.PressSynthesize, Tick(run, eatenUnseen with { ResultItemCount = 1 }));
    }

    // ---- a Cosmic mission is on the clock: upkeep never stops or stalls it ------------------------------------

    [Fact]
    public void InTheCosmicLog_OnTheirFeet_TheMealIsEaten()
    {
        var run = Started();

        Assert.Equal(CraftRunCommand.UseFood, Tick(run, ReadyInLog() with { CosmicLog = true, Food = Missing() }));
    }

    [Fact]
    public void InTheCosmicLog_Kneeling_TheCharacterIsNotStoodUp_TheMissionGoesOn()
    {
        var run = Started();

        Assert.Equal(CraftRunCommand.PressSynthesize, Tick(run, ReadyInLog() with { CosmicLog = true, InStance = true, Food = Missing() }));
    }

    [Fact]
    public void InTheCosmicLog_OutOfTheFood_TheMissionGoesOnWithout_ButTheMedicineIsStillUsed()
    {
        var run = Started();
        var cosmic = ReadyInLog() with { CosmicLog = true, Food = Missing(inBags: 0), Medicine = Missing("Cunning Craftsman's Tisane (HQ)", 2) };

        Assert.Equal(CraftRunCommand.UseMedicine, Tick(run, cosmic));
        Assert.True(run.Active);
    }

    [Fact]
    public void InTheCosmicLog_AMealTheGameWillNotTake_IsGivenUpOn_AndTheMissionGoesOn()
    {
        var run = Started();
        var hungry = ReadyInLog() with { CosmicLog = true, Food = Missing() };

        Assert.Equal(CraftRunCommand.UseFood, Tick(run, hungry));
        Assert.Equal(CraftRunCommand.UseFood, Tick(run, hungry, advanceSeconds: 4));
        Assert.Equal(CraftRunCommand.PressSynthesize, Tick(run, hungry, advanceSeconds: 4));
        Assert.True(run.Active);
    }

    [Fact]
    public void ANewStart_AsksAgain()
    {
        var run = Started();
        Tick(run, ReadyInLog() with { CosmicLog = true, Food = Missing(inBags: 0) }); // gone without, for this run
        run.Halt("stopped by you");

        run.Start(Recipe, 3, Settings);
        Assert.Equal(CraftRunCommand.UseFood, Tick(run, ReadyInLog() with { CosmicLog = true, Food = Missing(inBags: 3) }, advanceSeconds: 5));
    }
}
