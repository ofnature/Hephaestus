using Hephaestus.Features.Crafting.Solver;

namespace Hephaestus.Tests.Features.Crafting.Solver;

public class SolverThreadsTests
{
    [Theory]
    [InlineData(0, 16, 8, 4)]  // the roommate's Ryzen: half the logical cores was all eight physical ones
    [InlineData(0, 8, 8, 4)]   // one thread a core: as it was
    [InlineData(0, 24, 16, 8)] // performance and efficiency cores
    [InlineData(0, 16, 0, 8)]  // physical count not known: as it was
    [InlineData(0, 2, 1, 1)]
    [InlineData(0, 1, 1, 1)]
    [InlineData(2, 16, 8, 2)]  // the setting is the player's word
    [InlineData(12, 16, 8, 12)]
    public void Planning_IsTheSetting_ElseHalfThePhysicalCores(int setting, int logical, int physical, int expected)
        => Assert.Equal(expected, SolverThreads.Planning(setting, logical, physical));

    [Theory]
    [InlineData(4, 16, 4)]  // unchanged where planning has room
    [InlineData(2, 16, 2)]  // it follows the setting down
    [InlineData(12, 16, 4)] // and is never wider than it was
    [InlineData(4, 8, 2)]
    [InlineData(1, 2, 1)]
    public void Tuning_IsWhatItHad_AndNeverMoreThanPlanning(int planning, int logical, int expected)
        => Assert.Equal(expected, SolverThreads.Tuning(planning, logical));
}
