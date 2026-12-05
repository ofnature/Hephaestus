using Hephaestus.Features.Crafting;
using Hephaestus.Features.Crafting.Planner;
using Hephaestus.Features.Crafting.Simulation;
using Hephaestus.Features.Crafting.Solver;

namespace Hephaestus.Tests.Features.Crafting;

/// <summary>An item quality does nothing for is made for its progress alone (the user's 193 Magitek Repair Materials).</summary>
public class QualityWorthTests
{
    [Theory]
    [InlineData(false, 0, false, false, true)]   // no high quality, nothing asked, no experience left to gain
    [InlineData(true, 0, false, false, false)]   // it can be high quality
    [InlineData(false, 500, false, false, false)] // the recipe demands a quality
    [InlineData(false, 0, true, false, false)]   // a collectable: its quality is what it is worth
    [InlineData(false, 0, false, true, false)]   // a levelling character: quality is experience
    public void QualityIsWorthNothing_OnlyWhenNothingAtAllComesOfIt(bool canHq, int required, bool collectable, bool gainsExperience, bool nothing)
        => Assert.Equal(nothing, QualityWorth.Nothing(canHq, required, collectable, gainsExperience));

    /// <summary>The craft as the reader hands it on for such an item: the quality bar is 0.</summary>
    private static readonly BaselineRequest NoQuality = new(
        RecipeLevel: 150, MaxProgress: 250, MaxQuality: 0, MaxDurability: 80, Expert: false, JobLevel: 100,
        BaseProgress: 300, BaseQuality: 300, Craftsmanship: 5911, Control: 5503, MaxCp: 641, InitialQuality: 0,
        Manipulation: true, HeartAndSoul: false, QuickInnovation: false, BackloadProgress: false);

    /// <summary>Planned once, the plugin's own way, for every test here.</summary>
    private static readonly Lazy<RotationPlan> Plan = new(() => OwnPlan.Solve(NoQuality, threads: 2));

    [Fact]
    public void ThePlanner_MakesSuchAnItemInOneStep()
    {
        var plan = Plan.Value;

        Assert.True(plan.Completed);
        Assert.True(plan.Reached);
        Assert.Equal(1, plan.Steps);

        // ...where the same item with its bar asked for takes a step to fill it first (what was seen in game).
        var withBar = OwnPlan.Parameters(NoQuality with { MaxQuality = 2500 });
        var filled = RotationPlanner.Plan(withBar, 0, 2500, beam: 300, iterations: 20_000);
        Assert.True(filled.Reached);
        Assert.True(filled.Steps > plan.Steps, $"expected the quality bar to cost steps, got {filled.Steps}");
    }

    [Theory]
    [InlineData(Condition.Normal)]
    [InlineData(Condition.Good)]      // the screenshot's first step: Good is no reason to touch
    [InlineData(Condition.Excellent)]
    public void TheLiveEvaluator_FinishesIt_WhateverTheCondition(Condition condition)
    {
        var parameters = OwnPlan.Parameters(NoQuality);
        var plan = Plan.Value;
        var evaluator = new LiveEvaluator(parameters, plan.Actions, ConditionOdds.NormalRecipeFlags, new EvaluatorSettings { MaxDepth = 2, Budget = TimeSpan.MaxValue });
        var start = CraftSimulator.Initial(parameters);

        var action = evaluator.Recommend(start, condition).Action;

        Assert.NotNull(action);
        Assert.Equal(ActionError.None, CraftSimulator.Use(parameters, start, action!.Value, condition, true, out var next));
        Assert.True(next.Progress >= parameters.MaxProgress, $"{action} under {condition} did not finish the item");
    }

    /// <summary>The rotation made for the full bar must not be served to the craft that no longer asks for it.</summary>
    [Fact]
    public void TheCachedRotation_ForTheFullBar_IsNotThisCrafts()
        => Assert.NotEqual(OwnPlan.CacheKey(NoQuality), OwnPlan.CacheKey(NoQuality with { MaxQuality = 2500 }));
}
