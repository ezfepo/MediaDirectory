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
    public void Moves_are_written_with_semicolons_between_fields_and_none_inside_them()
    {
        string csv = MediaOrganizer.MovesCsv(
        [
            new SortMove("IMG-20250321-WA0011.jpg", "2025-03-21", SortDestination.DayFolder, "earliest date, 0 face(s), 0 text characters"),
            new SortMove("b;c.jpg", "_review", SortDestination.Review, "no EXIF; \"low\" resolution"),
            new SortMove("d.jpg", "2020-05-05", SortDestination.DayFolder, "earliest date"),
        ]);

        Assert.Equal(
            [
                "file;destination;reason",
                "IMG-20250321-WA0011.jpg;2025-03-21;\"earliest date, 0 face(s), 0 text characters\"",
                "\"b;c.jpg\";_review;\"no EXIF, \"\"low\"\" resolution\"",
                "d.jpg;2020-05-05;earliest date",
            ],
            csv.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));
    }

    [Theory]
    [InlineData(@"D:\x\_similar-videos-report.csv", true, "Video copies list (CSV)")]
    [InlineData(@"D:\x\_SIMILAR-VIDEOS-REPORT.CSV", true, "Video copies list (CSV)")]
    [InlineData(@"D:\x\_similar-report.csv", false, "Picture copies list (CSV)")]
    public void Each_near_duplicate_report_has_its_own_link(string path, bool video, string text)
    {
        Assert.Equal(video, NearDuplicateSearch.IsVideoReport(path));
        Assert.Equal(text, NearDuplicateSearch.ReportLinkText(path));
    }

    [Fact]
    public async Task The_compressors_temporary_output_is_never_sorted()
    {
        using var dir = new TempFolder();
        dir.WriteJpeg("a.jpg", 4032, 3024, "Canon", "EOS", "2020:05:05 10:00:00", "a");
        dir.Write("clip.compressing.mp4", "being written by ffmpeg");

        OrganizeSummary summary = await MediaOrganizer.SortAsync(Options(dir.Path), null);

        Assert.Equal("a.jpg", Assert.Single(summary.Moves).FileName);
        Assert.True(File.Exists(dir.Combine("clip.compressing.mp4")));
    }

    [Fact]
    public async Task Each_move_is_in_the_log_on_disk_before_the_next_file()
    {
        using var dir = new TempFolder();
        dir.WriteJpeg("a.jpg", 4032, 3024, "Canon", "EOS", "2020:05:05 10:00:00", "a");
        dir.WriteJpeg("b.jpg", 4032, 3024, "Canon", "EOS", "2021:06:06 10:00:00", "b");
        List<string[]> seen = [];
        var steps = new Steps(p =>
        {
            if (p.Stage == SortStage.Sorting && p.CurrentFile is not null && p.Done > 0) // the log opens with the first file
            {
                using var stream = new FileStream(dir.Combine(MediaOrganizer.LogFileName), FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var reader = new StreamReader(stream);
                seen.Add(reader.ReadToEnd().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));
            }
        });

        await MediaOrganizer.SortAsync(Options(dir.Path), steps);

        Assert.Equal([2], seen.Select(lines => lines.Length)); // header and a.jpg: a killed process would lose no row already moved
        Assert.Contains(";2020-05-05;", seen[0][1]);
    }

    [Fact]
    public async Task A_preview_does_not_save_the_library_hash_cache()
    {
        using var temp = new TempFolder();
        string library = temp.Combine("library");
        temp.Write("library/2018-01-01/old.jpg", "the same picture");
        temp.Write("library/inbox/a-copy.jpg", "the same picture");

        OrganizeSummary preview = await MediaOrganizer.SortAsync(
            Options(temp.Combine("library", "inbox"), library, duplicates: true) with { DryRun = true }, null);

        Assert.Equal(1, preview.Duplicates);
        Assert.False(File.Exists(Path.Combine(library, HashCache.FileName)));
    }

    [Fact]
    public async Task A_sort_whose_hash_cache_cannot_be_saved_still_reports_its_moves()
    {
        using var temp = new TempFolder();
        string library = temp.Combine("library");
        temp.Write("library/2018-01-01/old.jpg", "the same picture");
        temp.Write("library/inbox/a-copy.jpg", "the same picture");

        OrganizeSummary summary;
        // Another run holding the cache's temporary file, as a read-only library would refuse it.
        using (new FileStream(Path.Combine(library, HashCache.FileName + ".tmp"), FileMode.Create, FileAccess.ReadWrite, FileShare.None))
        {
            summary = await MediaOrganizer.SortAsync(Options(temp.Combine("library", "inbox"), library, duplicates: true), null);
        }

        Assert.Equal(1, summary.Duplicates);
        Assert.NotNull(summary.CacheNotSaved);
        Assert.True(File.Exists(temp.Combine("library", "inbox", MediaOrganizer.DuplicatesFolder, "a-copy.jpg")));
    }

    [Fact]
    public void Sorting_after_a_preview_repeats_what_was_previewed()
    {
        var previewed = new OrganizeOptions(@"D:\Inbox", @"D:\Pictures", true, true, false, GroupByMonth: true, DryRun: true);
        var page = new OrganizeOptions(@"D:\Other", @"E:\NewLibrary", false, false, true);

        Assert.Equal(previewed with { DryRun = false }, SortView.NextOptions(previewed, page, preview: false));
        Assert.Equal(page with { DryRun = true }, SortView.NextOptions(null, page, preview: true));
        Assert.Equal(page, SortView.NextOptions(null, page, preview: false));
    }

    [Fact]
    public async Task Cancelling_before_the_start_without_the_duplicate_check_moves_nothing_and_writes_no_log()
    {
        using var dir = new TempFolder();
        string photo = dir.WriteJpeg("a.jpg", 4032, 3024, "Canon", "EOS", "2020:05:05 10:00:00", "a");
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        OrganizeSummary summary = await MediaOrganizer.SortAsync(Options(dir.Path), null, cancellation.Token);

        Assert.True(summary.Cancelled);
        Assert.Empty(summary.Moves);
        Assert.True(File.Exists(photo));
        Assert.False(File.Exists(dir.Combine(MediaOrganizer.LogFileName)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_file_without_any_valid_date_goes_to_todays_folder_and_says_so(bool duplicateCheck)
    {
        using var temp = new TempFolder();
        string library = temp.Combine("library");
        temp.Write("library/2020-01-01/other.jpg", "same size, other bytes"); // same size: the duplicate check hashes the file
        string scan = temp.Write("library/inbox/scan.jpg", "no metadata in here!!!");
        TempFolder.SetAllTimes(scan, new DateTime(1995, 1, 1)); // before 2000: ignored like any wrong date

        OrganizeSummary summary = await MediaOrganizer.SortAsync(
            Options(temp.Combine("library", "inbox"), library, duplicates: duplicateCheck), null);

        // Hashing and reading the file make its last-access time today; that is never a date of the file.
        SortMove move = Assert.Single(summary.Moves);
        string today = DateTime.Today.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal((today, "no valid date (used today)"), (move.Destination, move.Reason));
        Assert.True(File.Exists(temp.Combine("library", "inbox", today, "scan.jpg")));
    }

    [Fact]
    public async Task The_last_access_time_never_dates_a_file_even_when_it_is_the_earliest()
    {
        using var dir = new TempFolder();
        string scan = dir.Write("scan.jpg", "no metadata at all");
        TempFolder.SetAllTimes(scan, new DateTime(2021, 3, 3));
        File.SetLastAccessTime(scan, new DateTime(2010, 1, 1)); // as a preview or a viewer can leave it, or a copy tool

        OrganizeSummary summary = await MediaOrganizer.SortAsync(new OrganizeOptions(dir.Path, null, false, false, false), null);

        Assert.Equal("2021-03-03", Assert.Single(summary.Moves).Destination);
    }

    [Fact]
    public void The_earliest_valid_timestamp_wins_and_wrong_ones_are_ignored()
    {
        var times = new FileTimes(new DateTime(2021, 3, 3), DateTime.Now.AddYears(5));

        Assert.Equal((new DateTime(2021, 3, 3), (string?)null),
            MediaOrganizer.GetEarliestDate(@"C:\inbox", times, "scan.jpg", new DateTime(1980, 1, 1)));
    }

    [Fact]
    public async Task A_log_row_that_cannot_be_written_puts_its_file_back_and_stops_with_a_note()
    {
        using var dir = new TempFolder();
        string a = dir.WriteJpeg("a.jpg", 4032, 3024, "Canon", "EOS", "2020:05:05 10:00:00", "a");
        string b = dir.WriteJpeg("b.jpg", 4032, 3024, "Canon", "EOS", "2021:06:06 10:00:00", "b");

        OrganizeSummary summary = await MediaOrganizer.SortAsync(Options(dir.Path), null,
            openLog: _ => new StreamWriter(new FailingStream()) { AutoFlush = true });

        Assert.True(File.Exists(a)); // moved, then put back: no move without its row
        Assert.True(File.Exists(b)); // never reached
        Assert.False(Directory.Exists(dir.Combine("2020-05-05"))); // the folder made for it is gone again
        Assert.Empty(summary.Moves);
        Assert.Equal((0, 0), (summary.Dated, summary.DayFolders));
        Assert.Contains("a.jpg was left where it was", summary.LogFailed);
        Assert.Contains(summary.LogFailed!, SortReport.Notes(summary, preview: false)[0]);
    }

    [Fact]
    public async Task The_files_logged_before_a_log_failure_stay_sorted_and_counted()
    {
        using var dir = new TempFolder();
        dir.WriteJpeg("a.jpg", 4032, 3024, "Canon", "EOS", "2020:05:05 10:00:00", "a");
        string b = dir.WriteJpeg("b.jpg", 4032, 3024, "Canon", "EOS", "2021:06:06 10:00:00", "b");
        var log = new FailingStream(goodWrites: 1);

        OrganizeSummary summary = await MediaOrganizer.SortAsync(Options(dir.Path), null,
            openLog: _ => new StreamWriter(log) { AutoFlush = true });

        Assert.True(File.Exists(dir.Combine("2020-05-05", "a.jpg")));
        Assert.True(File.Exists(b));
        Assert.Equal(("a.jpg", 1, 1), (Assert.Single(summary.Moves).FileName, summary.Dated, summary.DayFolders));
        Assert.Contains("a.jpg", log.Text);
        Assert.NotNull(summary.LogFailed);
    }

    [Fact]
    public async Task A_file_that_cannot_be_put_back_after_a_log_failure_is_named_with_where_it_is()
    {
        using var dir = new TempFolder();
        string a = dir.WriteJpeg("a.jpg", 4032, 3024, "Canon", "EOS", "2020:05:05 10:00:00", "a");
        // Something takes the old name before the file can go back.
        var log = new FailingStream(onFail: () => File.WriteAllText(a, "a new file"));

        OrganizeSummary summary = await MediaOrganizer.SortAsync(Options(dir.Path), null,
            openLog: _ => new StreamWriter(log) { AutoFlush = true });

        string sorted = dir.Combine("2020-05-05", "a.jpg");
        Assert.True(File.Exists(sorted));
        Assert.Equal("a new file", File.ReadAllText(a)); // not overwritten
        Assert.Contains($"could not be put back and is at {sorted}", summary.LogFailed);
        Assert.Equal(1, summary.Dated); // it did move
    }

    [Fact]
    public async Task A_preview_never_opens_the_log()
    {
        using var dir = new TempFolder();
        dir.WriteJpeg("a.jpg", 4032, 3024, "Canon", "EOS", "2020:05:05 10:00:00", "a");
        bool opened = false;

        await MediaOrganizer.SortAsync(Options(dir.Path) with { DryRun = true }, null, openLog: _ =>
        {
            opened = true;
            return new StreamWriter(new MemoryStream());
        });

        Assert.False(opened);
    }

    [Fact]
    public async Task A_decision_whose_row_cannot_be_written_is_not_shown_either()
    {
        using var dir = new TempFolder();
        dir.WriteJpeg("a.jpg", 4032, 3024, "Canon", "EOS", "2020:05:05 10:00:00", "a");
        dir.WriteJpeg("2020-05-05/a.jpg", 4032, 3024, "Canon", "EOS", "2020:05:05 10:00:00", "other"); // a.jpg is left in place

        OrganizeSummary summary = await MediaOrganizer.SortAsync(Options(dir.Path), null,
            openLog: _ => new StreamWriter(new FailingStream()) { AutoFlush = true });

        Assert.Empty(summary.Moves);
        Assert.Equal(0, summary.LeftInPlace);
        Assert.True(File.Exists(dir.Combine("2020-05-05", "a.jpg"))); // the folder was there before: kept
        Assert.NotNull(summary.LogFailed);
    }

    [Fact]
    public async Task An_empty_log_left_behind_gets_its_header()
    {
        using var dir = new TempFolder();
        dir.WriteJpeg("a.jpg", 4032, 3024, "Canon", "EOS", "2020:05:05 10:00:00", "a");
        dir.Write(MediaOrganizer.LogFileName, "");

        await MediaOrganizer.SortAsync(Options(dir.Path), null);

        string[] lines = File.ReadAllLines(dir.Combine(MediaOrganizer.LogFileName));
        Assert.Equal("date;file;destination;reason", lines[0].TrimStart('\uFEFF'));
        Assert.Contains("a.jpg", lines[1]);
    }

    [Fact]
    public async Task A_folder_that_was_there_before_is_kept_when_a_file_is_put_back()
    {
        using var dir = new TempFolder();
        string a = dir.WriteJpeg("a.jpg", 4032, 3024, "Canon", "EOS", "2020:05:05 10:00:00", "a");
        Directory.CreateDirectory(dir.Combine("2020-05-05")); // made by the person, empty

        await MediaOrganizer.SortAsync(Options(dir.Path), null,
            openLog: _ => new StreamWriter(new FailingStream()) { AutoFlush = true });

        Assert.True(File.Exists(a));
        Assert.True(Directory.Exists(dir.Combine("2020-05-05")));
    }

    [Fact]
    public async Task A_file_that_cannot_be_moved_leaves_no_empty_folder_behind()
    {
        using var dir = new TempFolder();
        string a = dir.WriteJpeg("a.jpg", 4032, 3024, "Canon", "EOS", "2020:05:05 10:00:00", "a");
        OrganizeSummary summary;
        using (new FileStream(a, FileMode.Open, FileAccess.Read, FileShare.Read)) // open in a viewer: readable, not movable
        {
            summary = await MediaOrganizer.SortAsync(new OrganizeOptions(dir.Path, null, false, false, false, GroupByMonth: true), null);
        }

        Assert.Equal(1, summary.Failed);
        Assert.True(File.Exists(a));
        Assert.False(Directory.Exists(dir.Combine("2020-05"))); // neither the day folder nor the month folder made for it
    }

    [Theory]
    [InlineData("duplicate")]
    [InlineData("review")]
    [InlineData("error")]
    public async Task Every_kind_of_decision_is_undone_when_its_row_cannot_be_written(string kind)
    {
        using var temp = new TempFolder();
        string library = temp.Combine("library");
        string inbox = temp.Combine("library", "inbox");
        temp.Write("library/2018-01-01/old.jpg", "the same picture");
        string file = kind switch
        {
            "duplicate" => temp.Write("library/inbox/a-copy.jpg", "the same picture"),
            "review" => temp.Write("library/inbox/Screenshot_20231130-221004.png", "not really a png"),
            _ => temp.WriteJpeg("library/inbox/locked.jpg", 4032, 3024, "Canon", "EOS", "2020:05:05 10:00:00", "x"),
        };
        using var viewer = kind == "error" ? new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read) : null;

        OrganizeSummary summary = await MediaOrganizer.SortAsync(Options(inbox, library, duplicates: true), null,
            openLog: _ => new StreamWriter(new FailingStream()) { AutoFlush = true });

        Assert.True(File.Exists(file));
        Assert.Empty(summary.Moves);
        Assert.Equal((0, 0, 0, 0), (summary.Duplicates, summary.Review, summary.Failed, summary.Processed));
        Assert.False(Directory.Exists(Path.Combine(inbox, MediaOrganizer.DuplicatesFolder)));
        Assert.False(Directory.Exists(Path.Combine(inbox, MediaOrganizer.ReviewFolder)));
        Assert.NotNull(summary.LogFailed);
    }

    [Fact]
    public async Task A_new_folder_that_another_file_of_the_run_went_to_is_kept()
    {
        using var dir = new TempFolder();
        dir.WriteJpeg("a.jpg", 4032, 3024, "Canon", "EOS", "2020:05:05 10:00:00", "a");
        string b = dir.WriteJpeg("b.jpg", 4032, 3024, "Canon", "EOS", "2020:05:05 11:00:00", "b");

        OrganizeSummary summary = await MediaOrganizer.SortAsync(Options(dir.Path), null,
            openLog: _ => new StreamWriter(new FailingStream(goodWrites: 1)) { AutoFlush = true });

        Assert.True(File.Exists(dir.Combine("2020-05-05", "a.jpg")));
        Assert.True(File.Exists(b));
        Assert.Equal((1, 1), (summary.Dated, summary.DayFolders));
    }
}
