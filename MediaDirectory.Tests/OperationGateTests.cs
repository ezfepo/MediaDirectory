namespace MediaDirectory.Tests;

public class OperationGateTests
{
    [Fact]
    public void Only_one_operation_runs_at_a_time()
    {
        var gate = new OperationGate();

        using IDisposable? sort = gate.TryStart("A sort", "Sort new files");

        Assert.NotNull(sort);
        Assert.Null(gate.TryStart("A video compression", "Compress videos"));
        Assert.Equal("A sort", gate.Running);
        Assert.Equal("A sort is running in Sort new files. Wait for it to finish, or cancel it, before starting something else.", gate.BusyMessage);
    }

    [Fact]
    public void Another_can_start_once_the_first_ends()
    {
        var gate = new OperationGate();
        IDisposable first = gate.TryStart("A sort", "Sort new files")!;

        first.Dispose();
        IDisposable? second = gate.TryStart("A video scan", "Compress videos");

        Assert.NotNull(second);
        Assert.Equal("A video scan", gate.Running);
        first.Dispose(); // ending the first again must not end the second
        Assert.Equal("A video scan", gate.Running);
        second!.Dispose();
        Assert.Null(gate.Running);
        Assert.Equal("", gate.BusyMessage);
    }
}
