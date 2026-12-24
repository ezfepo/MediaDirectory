namespace MediaDirectory.Tests;

public sealed class StayAwakeTests
{
    [Fact]
    public void The_pc_is_kept_awake_only_until_it_is_disposed()
    {
        // Setting a request returns the one before it: asking for the same one again only reads it.
        using (new StayAwake())
        {
            Assert.Equal(StayAwake.Continuous | StayAwake.SystemRequired,
                StayAwake.SetThreadExecutionState(StayAwake.Continuous | StayAwake.SystemRequired));
        }

        Assert.Equal(StayAwake.Continuous, StayAwake.SetThreadExecutionState(StayAwake.Continuous));
    }
}
