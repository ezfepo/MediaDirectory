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
    public void The_pc_stays_awake_while_an_operation_runs()
    {
        // Setting a request returns the one before it, so each read sets what it expects to find.
        const uint awake = StayAwake.Continuous | StayAwake.SystemRequired;
        var gate = new OperationGate(LockPath);

        using (gate.TryStart("A video scan", "Compress videos"))
        {
            Assert.Null(gate.TryStart("A sort", "Sort new files")); // refused: must not end the first one's request
            Assert.Equal(awake, StayAwake.SetThreadExecutionState(awake));
        }

        Assert.Equal(StayAwake.Continuous, StayAwake.SetThreadExecutionState(StayAwake.Continuous));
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

    [Fact]
    public void A_lock_folder_must_be_a_full_path_and_the_file_is_always_operation_lock()
    {
        string usual = OperationGate.LockPathFor(null);

        Assert.EndsWith(Path.Combine("MediaDirectory", "operation.lock"), usual);
        Assert.Equal(@"D:\Locks\operation.lock", OperationGate.LockPathFor(@"D:\Locks"));
        Assert.Equal(@"D:\Pictures\IMG_0001.jpg\operation.lock", OperationGate.LockPathFor(@"D:\Pictures\IMG_0001.jpg")); // never the photo itself
        Assert.Equal(usual, OperationGate.LockPathFor("op.lock")); // relative: a window and a scheduled run would differ
        Assert.Equal(usual, OperationGate.LockPathFor(@"Locks\here"));
        Assert.Equal(usual, OperationGate.LockPathFor(@"\Locks")); // rooted but no drive
        Assert.Equal(usual, OperationGate.LockPathFor(""));
    }

    [Fact]
    public void A_lock_file_that_cannot_be_used_is_said_once()
    {
        File.WriteAllText(LockPath, "");
        File.SetAttributes(LockPath, FileAttributes.ReadOnly);
        try
        {
            var gate = new OperationGate(LockPath);
            List<string> said = [];
            gate.LockUnavailable += (_, problem) => said.Add(problem);

            gate.TryStart("A sort", "Sort new files")!.Dispose();
            gate.TryStart("A video scan", "Compress videos")!.Dispose();

            string problem = Assert.Single(said);
            Assert.Equal(problem, gate.LockProblem);
            Assert.StartsWith($"The lock file {LockPath} cannot be used", problem);
        }
        finally
        {
            File.SetAttributes(LockPath, FileAttributes.Normal);
        }
    }

    [Fact]
    public void A_usable_lock_file_reports_no_problem()
    {
        var gate = new OperationGate(LockPath);

        gate.TryStart("A sort", "Sort new files")!.Dispose();

        Assert.Null(gate.LockProblem);
    }

    [Fact]
    public void A_long_file_with_the_locks_name_is_held_but_never_written_over()
    {
        string someoneElses = new('x', 600);
        File.WriteAllText(LockPath, someoneElses);

        using (IDisposable? turn = new OperationGate(LockPath).TryStart("A sort", "Sort new files"))
        {
            Assert.NotNull(turn);
            Assert.Null(new OperationGate(LockPath).TryStart("A headless sort", "a scheduled run")); // still a lock
        }

        Assert.Equal(someoneElses, File.ReadAllText(LockPath));
    }

    [Fact]
    public void The_lock_warning_comes_once_the_turn_is_taken_so_nothing_else_can_start_meanwhile()
    {
        File.WriteAllText(LockPath, "");
        File.SetAttributes(LockPath, FileAttributes.ReadOnly);
        try
        {
            var gate = new OperationGate(LockPath);
            (string? running, IDisposable? other) seen = (null, null);
            gate.LockUnavailable += (_, _) => seen = (gate.Running, gate.TryStart("A video scan", "Compress videos"));

            using IDisposable? turn = gate.TryStart("A sort", "Sort new files");

            Assert.NotNull(turn);
            Assert.Equal(("A sort", (IDisposable?)null), seen);
        }
        finally
        {
            File.SetAttributes(LockPath, FileAttributes.Normal);
        }
    }

    [Fact]
    public void Without_a_local_app_data_folder_the_lock_goes_to_the_temporary_folder_never_a_relative_path()
    {
        Assert.Equal(Path.GetTempPath(), OperationGate.UsualFolder(""));
        Assert.Equal(Path.GetTempPath(), OperationGate.UsualFolder("relative"));
        Assert.Equal(@"C:\Users\x\AppData\Local", OperationGate.UsualFolder(@"C:\Users\x\AppData\Local"));
        Assert.True(Path.IsPathFullyQualified(OperationGate.LockPathFor(null)));
    }

    [Fact]
    public void A_warning_that_fails_to_show_does_not_leave_the_turn_taken()
    {
        var gate = new OperationGate(LockPath, knownProblem: "the lock may not keep others out");
        int shown = 0;
        gate.LockUnavailable += (_, _) =>
        {
            if (++shown == 1)
            {
                throw new ObjectDisposedException("frmMain"); // the window is closing
            }
        };

        Assert.Throws<ObjectDisposedException>(() => gate.TryStart("A sort", "Sort new files"));

        Assert.Null(gate.Running);
        using IDisposable? next = gate.TryStart("A video scan", "Compress videos");
        Assert.NotNull(next);
        Assert.Equal(2, shown); // not seen the first time, so said again
        next!.Dispose();
        using IDisposable? other = new OperationGate(LockPath).TryStart("A headless sort", "a scheduled run"); // file let go
        Assert.NotNull(other);
    }

    [Fact]
    public void A_lock_in_the_temporary_folder_is_said_once_before_anything_runs()
    {
        Assert.Null(OperationGate.FallbackProblem(@"C:\Users\x\AppData\Local"));
        string? problem = OperationGate.FallbackProblem("");
        Assert.StartsWith("This account has no local app data folder", problem);

        var gate = new OperationGate(LockPath, problem);
        List<string> said = [];
        gate.LockUnavailable += (_, p) => said.Add(p);
        gate.TryStart("A sort", "Sort new files")!.Dispose();
        gate.TryStart("A video scan", "Compress videos")!.Dispose();

        Assert.Equal([problem!], said);
        Assert.Equal(problem, gate.LockProblem);
    }

    [Fact]
    public void A_huge_file_with_the_locks_name_is_not_read_whole_into_the_message()
    {
        File.WriteAllText(LockPath, new string('x', 200_000));
        using IDisposable? holder = new OperationGate(LockPath).TryStart("A sort", "Sort new files");
        var other = new OperationGate(LockPath);

        Assert.Null(other.TryStart("A headless sort", "a scheduled run"));
        Assert.True(other.BusyMessage.Length < 1000);
    }

    private sealed class FailingClose : IDisposable
    {
        public void Dispose() => throw new IOException("the network share is gone");
    }

    [Fact]
    public void A_turn_ends_even_when_its_lock_file_cannot_be_closed()
    {
        bool ended = false;

        OperationGate.Release(new FailingClose(), () => ended = true);

        Assert.True(ended);
    }

    [Fact]
    public void A_lock_that_cannot_be_used_replaces_the_milder_known_problem_and_is_said()
    {
        File.WriteAllText(LockPath, "");
        File.SetAttributes(LockPath, FileAttributes.ReadOnly); // and the temporary folder rejects it too
        try
        {
            var gate = new OperationGate(LockPath, knownProblem: "the lock is in the temporary folder");
            List<string> said = [];
            gate.LockUnavailable += (_, problem) => said.Add(problem);

            gate.TryStart("A sort", "Sort new files")!.Dispose();
            gate.TryStart("A video scan", "Compress videos")!.Dispose();

            string problem = Assert.Single(said);
            Assert.StartsWith($"The lock file {LockPath} cannot be used", problem);
            Assert.Equal(problem, gate.LockProblem);
        }
        finally
        {
            File.SetAttributes(LockPath, FileAttributes.Normal);
        }
    }
    [Fact]
    public void An_operation_tells_when_it_starts_how_far_it_is_and_how_it_ended()
    {
        var gate = new OperationGate(LockPath);
        List<string> told = [];
        gate.Started += (_, page) => told.Add($"started {page}");
        gate.ProgressChanged += (_, fraction) => told.Add($"at {fraction}");
        gate.Ended += (_, ended) => told.Add($"ended {ended.Page} failed={ended.Failed}");

        gate.Report(0.5); // nothing runs: nothing told
        using (gate.TryStart("A sort", "Sort new files"))
        {
            gate.Report(0.25);
            gate.Report(7); // pulled into 0..1
            gate.Report(double.NaN); // ignored
        }

        using (gate.TryStart("A video compression", "Compress videos"))
        {
            gate.ReportFailure();
        }

        Assert.Equal(
            ["started Sort new files", "at 0.25", "at 1", "ended Sort new files failed=False",
             "started Compress videos", "ended Compress videos failed=True"],
            told);
    }

    [Fact]
    public void A_refused_or_unannounced_turn_tells_no_start_and_no_end()
    {
        var gate = new OperationGate(LockPath, knownProblem: "the lock is in the temporary folder");
        int started = 0;
        int ended = 0;
        gate.Started += (_, _) => started++;
        gate.Ended += (_, _) => ended++;
        gate.LockUnavailable += (_, _) => throw new ObjectDisposedException("frmMain");

        Assert.Throws<ObjectDisposedException>(() => gate.TryStart("A sort", "Sort new files"));
        Assert.Throws<ObjectDisposedException>(() => gate.TryStart("A sort", "Sort new files")); // said again, fails again

        Assert.Equal((0, 0), (started, ended));
        Assert.Null(gate.Running); // and the turn was given back each time
    }
}
