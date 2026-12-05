using System;

namespace Hephaestus.Features.Crafting.Solver;

/// <summary>
/// How wide the solver's background work may run. Width only decides WHEN an answer arrives, never
/// what it is: the planner and the tuner do a fixed amount of work on fixed seeds (pinned by
/// <c>RotationPlannerTests.Polishing_GivesTheSameRotation_WhateverTheThreads</c> and
/// <c>ExpertTuningBookTests.TheScores_AreTheSame_WhateverTheThreads</c>; measured 2026-12-01 on a
/// Ryzen 2700X, 8 cores / 16 threads: the first rotation in 12.9 s on 8 threads, 14.8 s on 4, 24.9 s
/// on 2, and the same 21 steps each time).
/// </summary>
public static class SolverThreads
{
    /// <summary>
    /// Threads for planning a rotation: the setting, else half the PHYSICAL cores. Half of what the
    /// system reports was every physical core of a processor with two threads a core - and two game
    /// clients then asked for all of it (the user's roommate, 2026-12-01: hard shutdowns with two
    /// clients learning a recipe at once).
    /// </summary>
    /// <param name="setting">0 = decide here.</param>
    /// <param name="physical">0 = not known: half of the logical ones, as it was before.</param>
    public static int Planning(int setting, int logical, int physical)
        => setting > 0 ? setting : Math.Max(1, (physical > 0 ? physical : logical) / 2);

    /// <summary>Threads for tuning the expert solver: what it had (a quarter of the logical cores), and never more than planning has.</summary>
    public static int Tuning(int planning, int logical) => Math.Max(1, Math.Min(planning, logical / 4));
}
