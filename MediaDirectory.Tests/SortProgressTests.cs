namespace MediaDirectory.Tests;

public class SortProgressTests
{
    private static OrganizeOptions Options(string directory, string? library = null, bool duplicates = false) =>
        new(directory, library, duplicates, FlagSuspicious: true, UseClassifier: false);

    /// <summary>Reports on the calling thread, in order, unlike <see cref="Progress{T}"/>.</summary>
    private sealed class Steps(Action<SortProgress>? onReport = null) : IProgress<SortProgress>
    {
        public List<SortProgress> All { get; } = [];

        public void Report(SortProgress value)
        {
            All.Add(value);
            onReport?.Invoke(value);
        }
    }

    [Fact]
    public async Task Each_file_is_reported_with_where_it_went_and_the_totals()
    {
        using var temp = new TempFolder();
        string library = temp.Combine("library");
        string inbox = temp.Combine("library", "inbox");
        temp.Write("library/2018-01-01/old.jpg", "the same picture");
        temp.Write("library/inbox/a-copy.jpg", "the same picture");
        temp.WriteJpeg("library/inbox/b.jpg", 4032, 3024, "Canon", "EOS", "2020:05:05 10:00:00", "b");
        temp.WriteJpeg("library/inbox/c.jpg", 4032, 3024, "Canon", "EOS", "2021:06:06 10:00:00", "c");
        var steps = new Steps();

        OrganizeSummary summary = await MediaOrganizer.SortAsync(Options(inbox, library, duplicates: true), steps);

        Assert.Equal(SortStage.Indexing, steps.All[0].Stage);
        List<SortProgress> sorting = [.. steps.All.Where(s => s.Stage == SortStage.Sorting)];
        Assert.Equal([0, 1, 2, 3], sorting.Select(s => s.Done));
        Assert.Equal(["a-copy.jpg", "b.jpg", "c.jpg", null], sorting.Select(s => s.CurrentFile));
        Assert.All(sorting, s => Assert.Equal(3, s.Total));
        Assert.Null(sorting[0].LastMove);
        Assert.Equal(new SortMove("a-copy.jpg", MediaOrganizer.DuplicatesFolder, SortDestination.Duplicates), sorting[1].LastMove! with { Reason = "" });
        Assert.StartsWith("exact duplicate of", sorting[1].LastMove!.Reason);
        Assert.Equal(new SortMove("c.jpg", "2021-06-06", SortDestination.DayFolder), sorting[3].LastMove! with { Reason = "" });
        Assert.Equal(["a-copy.jpg", "b.jpg", "c.jpg"], summary.Moves.Select(m => m.FileName));
        Assert.Empty(sorting[3].Counts.Moves);
        Assert.Equal((1, 2, 2), (sorting[3].Counts.Duplicates, sorting[3].Counts.Dated, sorting[3].Counts.DayFolders));
        Assert.Equal((3, 3, 2, false), (summary.Total, summary.Processed, summary.DayFolders, summary.Cancelled));
    }

    [Fact]
    public async Task Counts_in_a_report_do_not_change_afterwards()
    {
        using var dir = new TempFolder();
        dir.WriteJpeg("a.jpg", 4032, 3024, "Canon", "EOS", "2020:05:05 10:00:00", "a");
        dir.WriteJpeg("b.jpg", 4032, 3024, "Canon", "EOS", "2020:05:06 10:00:00", "b");
        var steps = new Steps();

        await MediaOrganizer.SortAsync(Options(dir.Path), steps);

        Assert.Equal([0, 1, 2], steps.All.Select(s => s.Counts.Dated));
    }

    [Fact]
    public async Task Cancelling_stops_before_the_next_file_and_keeps_what_was_moved()
    {
        using var dir = new TempFolder();
        foreach (string name in new[] { "a.jpg", "b.jpg", "c.jpg" })
        {
            dir.WriteJpeg(name, 4032, 3024, "Canon", "EOS", "2020:05:05 10:00:00", name);
        }

        using var cancellation = new CancellationTokenSource();
        var steps = new Steps(s =>
        {
            if (s.Done == 1 && s.CurrentFile is not null)
            {
                cancellation.Cancel(); // while the second file is being handled
            }
        });

        OrganizeSummary summary = await MediaOrganizer.SortAsync(Options(dir.Path), steps, cancellation.Token);

        Assert.True(summary.Cancelled);
        Assert.Equal((3, 2, 2), (summary.Total, summary.Dated, summary.Processed));
        Assert.Equal(["c.jpg"], Directory.GetFiles(dir.Path, "*.jpg").Select(Path.GetFileName));
        Assert.Equal(2, Directory.GetFiles(dir.Combine("2020-05-05")).Length);
        Assert.Equal(3, File.ReadAllLines(dir.Combine(MediaOrganizer.LogFileName)).Length); // header + 2 files
        Assert.Null(steps.All[^1].CurrentFile);
        Assert.Equal(2, steps.All[^1].Done);
    }

    [Fact]
    public async Task Cancelling_before_the_start_moves_nothing_and_writes_no_log()
    {
        using var temp = new TempFolder();
        string inbox = temp.Combine("library", "inbox");
        temp.WriteJpeg("library/inbox/a.jpg", 4032, 3024, "Canon", "EOS", "2020:05:05 10:00:00", "a");
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        OrganizeSummary summary = await MediaOrganizer.SortAsync(Options(inbox, temp.Combine("library"), duplicates: true), null, cancellation.Token);

        Assert.True(summary.Cancelled);
        Assert.Equal(0, summary.Processed);
        Assert.True(File.Exists(Path.Combine(inbox, "a.jpg")));
        Assert.False(File.Exists(Path.Combine(inbox, MediaOrganizer.LogFileName)));
    }

    [Fact]
    public async Task Left_in_place_and_failed_files_are_reported_as_such()
    {
        using var dir = new TempFolder();
        dir.WriteJpeg("a.jpg", 4032, 3024, "Canon", "EOS", "2020:05:05 10:00:00", "a");
        dir.WriteJpeg("2020-05-05/a.jpg", 4032, 3024, "Canon", "EOS", "2020:05:05 10:00:00", "other");
        var steps = new Steps();

        OrganizeSummary summary = await MediaOrganizer.SortAsync(Options(dir.Path), steps);

        Assert.Equal(1, summary.LeftInPlace);
        Assert.Equal(SortDestination.LeftInPlace, steps.All[^1].LastMove?.Kind);
        Assert.Equal(0, summary.DayFolders);
    }

    [Theory]
    [InlineData(2, 10, 60, null)]      // too few files
    [InlineData(5, 10, 1, null)]       // too little time
    [InlineData(10, 10, 60, null)]     // nothing left
    [InlineData(5, 10, 10, 10.0)]
    [InlineData(250, 1000, 60, 180.0)]
    public void Remaining_time_follows_the_pace_so_far(int done, int total, int elapsedSeconds, double? expectedSeconds)
    {
        TimeSpan? remaining = ProgressEstimate.Remaining(done, total, TimeSpan.FromSeconds(elapsedSeconds));

        Assert.Equal(expectedSeconds, remaining?.TotalSeconds);
    }

    [Theory]
    [InlineData(20, "Less than a minute left")]
    [InlineData(70, "About 1 minute left")]
    [InlineData(200, "About 3 minutes left")]
    [InlineData(4000, "About 1 h 6 min left")]
    public void Remaining_time_is_said_in_words(int seconds, string expected) =>
        Assert.Equal(expected, ProgressEstimate.DescribeRemaining(TimeSpan.FromSeconds(seconds)));

    [Theory]
    [InlineData(0.2, "1 s")]
    [InlineData(42, "42 s")]
    [InlineData(200, "3 min 20 s")]
    [InlineData(3900, "1 h 5 min")]
    public void Durations_are_short(double seconds, string expected) =>
        Assert.Equal(expected, ProgressEstimate.Duration(TimeSpan.FromSeconds(seconds)));

    [Fact]
    public async Task A_preview_decides_like_a_real_run_but_moves_and_writes_nothing()
    {
        using var temp = new TempFolder();
        string library = temp.Combine("library");
        string inbox = temp.Combine("library", "inbox");
        temp.Write("library/2018-01-01/old.jpg", "the same picture");
        temp.Write("library/inbox/a-copy.jpg", "the same picture");
        temp.WriteJpeg("library/inbox/b.jpg", 4032, 3024, "Canon", "EOS", "2020:05:05 10:00:00", "b");
        temp.WriteJpeg("library/inbox/b-again.jpg", 4032, 3024, "Canon", "EOS", "2020:05:05 10:00:00", "b");
        temp.Write("library/inbox/Screenshot_20231130-221004.png", "not really a png");
        temp.WriteJpeg("library/inbox/c.jpg", 4032, 3024, "Canon", "EOS", "2021:06:06 10:00:00", "c");
        string[] before = [.. Directory.GetFileSystemEntries(inbox, "*", SearchOption.AllDirectories).Order()];
        var options = new OrganizeOptions(inbox, library, DetectDuplicates: true, FlagSuspicious: true, UseClassifier: false, GroupByMonth: true);

        OrganizeSummary preview = await MediaOrganizer.SortAsync(options with { DryRun = true }, null);

        Assert.Equal(before, Directory.GetFileSystemEntries(inbox, "*", SearchOption.AllDirectories).Order());
        Assert.Equal((2, 2, 1, 2), (preview.Duplicates, preview.Dated, preview.Review, preview.DayFolders));

        OrganizeSummary real = await MediaOrganizer.SortAsync(options, null);

        Assert.Equal(real.Moves.Select(m => (m.FileName, m.Destination, m.Kind)), preview.Moves.Select(m => (m.FileName, m.Destination, m.Kind)));
        Assert.Contains(preview.Moves, m => m.Destination == Path.Combine("2020-05", "2020-05-05"));
        Assert.True(File.Exists(Path.Combine(inbox, "2021-06", "2021-06-06", "c.jpg")));
    }

    [Fact]
    public async Task A_preview_still_sees_names_already_taken_in_the_day_folder()
    {
        using var dir = new TempFolder();
        dir.WriteJpeg("a.jpg", 4032, 3024, "Canon", "EOS", "2020:05:05 10:00:00", "a");
        dir.WriteJpeg("2020-05-05/a.jpg", 4032, 3024, "Canon", "EOS", "2020:05:05 10:00:00", "other");

        OrganizeSummary preview = await MediaOrganizer.SortAsync(
            new OrganizeOptions(dir.Path, null, false, true, false, DryRun: true), null);

        Assert.Equal(SortDestination.LeftInPlace, Assert.Single(preview.Moves).Kind);
        Assert.True(File.Exists(dir.Combine("a.jpg")));
    }

    [Fact]
    public void Moves_are_written_as_csv_with_the_log_separators()
    {
        string csv = MediaOrganizer.MovesCsv(
        [
            new SortMove("a.jpg", "2020-05-05", SortDestination.DayFolder, "earliest date"),
            new SortMove("b;c.jpg", "_review", SortDestination.Review, "no EXIF; \"low\" resolution"),
        ]);

        Assert.Equal(
            ["file;destination;reason", "a.jpg;2020-05-05;earliest date", "\"b;c.jpg\";_review;\"no EXIF; \"\"low\"\" resolution\""],
            csv.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));
    }
}
