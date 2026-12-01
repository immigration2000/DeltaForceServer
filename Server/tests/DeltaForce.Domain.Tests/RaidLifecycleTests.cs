using DeltaForce.Domain;
using Xunit;

namespace DeltaForce.Domain.Tests;

public sealed class RaidLifecycleTests
{
    [Theory]
    [InlineData(RaidPhase.PreparingHost, true)]
    [InlineData(RaidPhase.Connecting, false)]
    [InlineData(RaidPhase.Running, false)]
    [InlineData(RaidPhase.Finalizing, false)]
    [InlineData(RaidPhase.Finished, false)]
    public void OnlyHostCreationPhaseAllowsLosslessCancellation(RaidPhase phase, bool allowed)
        => Assert.Equal(allowed, RaidLifecycle.CanCancelCreation(phase));

    [Theory]
    [InlineData(RaidPhase.PreparingHost, false, true)]
    [InlineData(RaidPhase.Connecting, false, true)]
    [InlineData(RaidPhase.Running, false, false)]
    [InlineData(RaidPhase.Running, true, true)]
    public void DepartureKillsRemainingSquadOnlyWhenPlayCannotContinue(RaidPhase phase, bool host, bool squadDies)
        => Assert.Equal(squadDies, RaidLifecycle.RequiresSquadDeath(phase, host));
}
