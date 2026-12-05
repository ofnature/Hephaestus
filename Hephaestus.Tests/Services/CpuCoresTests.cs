using Hephaestus.Services;

namespace Hephaestus.Tests.Services;

public class CpuCoresTests
{
    [Fact]
    public void ThePhysicalCores_AreCounted_AndAreNoMoreThanTheLogicalOnes()
        => Assert.InRange(CpuCores.Physical(), 1, Environment.ProcessorCount);
}
