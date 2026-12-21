namespace MediaDirectory.Tests;

public sealed class OperationGateTests : IDisposable
{
    private readonly TempFolder _dir = new();

    private string LockPath => _dir.Combine("operation.lock");

    public void Dispose() => _dir.Dispose();

    [Fact]
    public void Only_one_operation_runs_at_a_time()
    {
        var gate = new OperationGate(LockPath);

        using IDisposable? sort = gate.TryStart("A sort", "Sort new files");

        Assert.NotNull(sort);
        Assert.Null(gate.TryStart("A video compression", "Compress videos"));
        Assert.Equal("A sort", gate.Running);
        Assert.Equal("A sort is running in Sort new files. Wait for it to finish, or cancel it, before starting something else.", gate.BusyMessage);
    }

    [Fact]
    public void Another_can_start_once_the_first_ends()
    {
        var gate = new OperationGate(LockPath);
        IDisposable first = gate.TryStart("A sort", "Sort new files")!;

        first.Dispose();
        IDisposable? second = gate.TryStart("A video scan", "Compress videos");

        Assert.NotNull(second);
        Assert.Equal("A video scan", gate.Running);
        first.Dispose(); // ending the first again must not end the second
        Assert.Equal("A video scan", gate.Running);
        second!.Dispose();
        Assert.Null(gate.Running);
    }

    [Fact]
    public void Another_window_or_headless_run_waits_its_turn_and_is_told_what_runs()
    {
        // Two gates on one lock file stand for two processes: the file is held open, as by another process.
        var window = new OperationGate(LockPath);
        var other = new OperationGate(LockPath);

        IDisposable? sort = window.TryStart("A sort", "Sort new files");
        IDisposable? refused = other.TryStart("A headless sort", "a scheduled run");

        Assert.NotNull(sort);
        Assert.Null(refused);
        Assert.Equal("A sort (Sort new files) is running in another Media Directory window or a scheduled run. Wait for it to finish before starting something else.",
            other.BusyMessage);

        sort!.Dispose();
        using IDisposable? later = other.TryStart("A headless sort", "a scheduled run");
        Assert.NotNull(later);
    }

    [Fact]
    public void A_lock_file_left_by_a_crashed_run_does_not_block()
    {
        File.WriteAllText(LockPath, "A sort (Sort new files)"); // nobody holds it open any more

        using IDisposable? turn = new OperationGate(LockPath).TryStart("A video scan", "Compress videos");

        Assert.NotNull(turn);
        Assert.Equal("A video scan (Compress videos)", ReadShared(LockPath)); // the old text is replaced
    }

    private static string ReadShared(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return new StreamReader(stream).ReadToEnd();
    }
    [Fact]
    public void A_lock_file_that_cannot_be_opened_does_not_block_every_operation()
    {
        File.WriteAllText(LockPath, "");
        File.SetAttributes(LockPath, FileAttributes.ReadOnly); // no access: not "another process"
        try
        {
            var gate = new OperationGate(LockPath);
            IDisposable? turn = gate.TryStart("A sort", "Sort new files");

            Assert.NotNull(turn);
            Assert.Null(gate.TryStart("A video scan", "Compress videos")); // still one at a time in this window
            turn!.Dispose();
            using IDisposable? next = gate.TryStart("A video scan", "Compress videos");
            Assert.NotNull(next);
        }
        finally
        {
            File.SetAttributes(LockPath, FileAttributes.Normal);
        }
    }
}
