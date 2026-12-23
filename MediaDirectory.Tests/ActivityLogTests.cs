namespace MediaDirectory.Tests;

public class ActivityLogTests
{
    private static string Lines(params string[] lines) => string.Join(Environment.NewLine, lines);

    [Fact]
    public void A_sort_log_in_any_language_becomes_runs_with_a_summary()
    {
        using var temp = new TempFolder();
        temp.Write("2025/" + MediaOrganizer.LogFileName, Lines(
            "fecha;archivo;destino;motivo", // an older log, header in Spanish
            "2026-12-10 23:51:34;a.jpg;2025-01\\2025-01-21;\"fecha más antigua, 0 cara(s)\"",
            "2026-12-10 23:51:38;b.mp4;2025-04\\2025-04-04;earliest date",
            "2026-12-10 23:52:00;c.jpg;_revisar;no EXIF",
            "2026-12-10 23:52:01;d.jpg;_duplicates;exact duplicate of D:\\x\\d.jpg",
            "2026-12-10 23:52:02;e.jpg;(not moved);a file with that name already exists in 2025-01-21",
            "2026-12-10 23:52:03;f.jpg;(error);access denied",
            "202", // a row cut short by a line break in an old reason
            "2026-12-11 09:00:00;g.jpg;2025-05-05;earliest date"));

        List<ActivityRun> runs = ActivityLog.Find(temp.Path);

        Assert.Equal(2, runs.Count); // more than 10 minutes apart
        Assert.Equal(new DateTime(2026, 12, 11, 9, 0, 0), runs[0].Start); // the newest first
        ActivityRun first = runs[1];
        Assert.Equal(ActivityKind.Sort, first.Kind);
        Assert.Equal(temp.Combine("2025"), first.Folder);
        Assert.Equal(6, first.Entries.Count);
        Assert.Equal("6 files, 2 to day folders, 1 to _revisar, 1 to _duplicates, 1 not moved, 1 error", first.Summary);
        Assert.Equal(temp.Combine("2025", "2025-01\\2025-01-21", "a.jpg"), first.Entries[0].Path);
        Assert.Equal(temp.Combine("2025", "e.jpg"), first.Entries.Single(e => e.File == "e.jpg").Path); // left where it was
    }

    [Fact]
    public void A_compression_log_says_how_much_was_saved_and_what_was_not_done()
    {
        using var temp = new TempFolder();
        temp.Write(CompressionRun.LogFileName, Lines(
            "date;file;result;bytes before;bytes after;detail",
            "2026-12-17 06:39:47;\"D:\\P\\a.mp4\";\"compressed\";2147483648;1073741824;\"\"",
            "2026-12-17 06:43:51;\"D:\\P\\b.avi\";\"converted to mp4\";1000;1200;\"\"",
            "2026-12-17 06:45:00;\"D:\\P\\c.mp4\";\"Not enough free disk space\";5000;5000;\"disk full\""));
        temp.Write("2024/_mediadirectory-compression (2).csv", Lines(
            "date;file;result;bytes before;bytes after;detail",
            "2026-12-16 10:00:00;\"D:\\P\\d.mp4\";\"compressed\";3000;1000;\"\""));

        List<ActivityRun> runs = ActivityLog.Find(temp.Path);

        Assert.Equal(2, runs.Count);
        Assert.Equal("2 videos, 1.0 GB saved, 1 not done", runs[0].Summary);
        ActivityRun onlyFailed = new(ActivityKind.Compress, "log", DateTime.Now, DateTime.Now, [runs[0].Entries[2]]);
        Assert.Equal("1 video not done", onlyFailed.Summary);
        ActivityEntry failed = runs[0].Entries[2];
        Assert.Equal("not done", ActivityLog.WentTo(failed));
        Assert.Equal("Not enough free disk space", ActivityLog.Why(failed));
        Assert.StartsWith("compressed (2.0 GB → 1.0 GB)", ActivityLog.WentTo(runs[0].Entries[0]));
        Assert.Equal("", ActivityLog.Why(runs[0].Entries[0]));
    }

    [Fact]
    public void Near_duplicate_moves_count_from_when_their_log_was_written()
    {
        using var temp = new TempFolder();
        string log = temp.Write("2023/" + SimilarFinder.LogFileName, Lines(
            "kept;copy;distance;kept_size;copy_size;kept_dimensions;copy_dimensions;moved_to",
            "D:\\P\\2023\\k.jpg;D:\\P\\2023\\c.jpg;0;100;10;4000x3000;1600x1200;D:\\P\\2023\\_similar\\c.jpg",
            "D:\\P\\2023\\k2.jpg;D:\\P\\2023\\c2.jpg;1;100;10;4000x3000;1600x1200;D:\\P\\2023\\_similar\\c2.jpg"));
        File.SetLastWriteTime(log, new DateTime(2026, 12, 21, 18, 5, 0));

        ActivityRun run = Assert.Single(ActivityLog.Find(temp.Path));

        Assert.Equal(ActivityKind.NearDuplicates, run.Kind);
        Assert.Equal(new DateTime(2026, 12, 21, 18, 5, 0), run.End);
        Assert.Equal("2 copies moved to _similar", run.Summary);
        Assert.Equal("smaller copy of k.jpg", run.Entries[0].Detail);
        Assert.Equal("D:\\P\\2023\\_similar\\c.jpg", run.Entries[0].Path);
    }

    [Fact]
    public void A_review_session_lists_what_went_back_and_what_went_to_the_bin()
    {
        using var temp = new TempFolder();
        temp.Write(ReviewFolders.LogFileName, Lines(
            "date;action;file;to",
            "2026-12-23 12:40:41;back;D:\\P\\_similar\\a.jpg;D:\\P\\2025\\a.jpg",
            "2026-12-23 12:41:00;recycled;D:\\P\\_duplicates\\b.jpg;",
            "2026-12-23 12:41:01;recycled;D:\\P\\_duplicates\\c.jpg;"));

        ActivityRun run = Assert.Single(ActivityLog.Find(temp.Path));

        Assert.Equal("3 files: 1 back, 2 recycled", run.Summary);
        Assert.Equal("Recycle Bin", ActivityLog.WentTo(run.Entries[1]));
        Assert.Null(run.Entries[1].Path);
        Assert.Equal("D:\\P\\2025\\a.jpg", run.Entries[0].Path);
    }

    [Fact]
    public void Logs_inside_side_folders_and_junk_lines_are_ignored()
    {
        using var temp = new TempFolder();
        temp.Write("_originals/" + MediaOrganizer.LogFileName, Lines("h", "2026-12-10 23:51:34;a.jpg;2025-01-21;x"));
        temp.Write(MediaOrganizer.LogFileName, Lines("h", "not a date;a.jpg;2025-01-21;x", "", "2026-12-10;a.jpg"));

        Assert.Empty(ActivityLog.Find(temp.Path));
    }

    [Fact]
    public void Finding_a_file_lists_the_runs_that_moved_it()
    {
        using var temp = new TempFolder();
        temp.Write("2025/" + MediaOrganizer.LogFileName, Lines(
            "date;file;destination;reason",
            "2026-12-10 10:00:00;IMG_20250321_101500.jpg;2025-03-21;earliest date",
            "2026-12-10 10:00:01;other.jpg;2025-03-21;earliest date"));
        temp.Write(ReviewFolders.LogFileName, Lines(
            "date;action;file;to",
            "2026-12-23 12:40:41;back;D:\\P\\2025\\_review\\IMG_20250321_101500.jpg;D:\\P\\2025\\2025-03-21\\IMG_20250321_101500.jpg"));

        var found = ActivityLog.Search(ActivityLog.Find(temp.Path), "img_20250321");

        Assert.Equal(2, found.Count);
        Assert.All(found, f => Assert.Equal("IMG_20250321_101500.jpg", Assert.Single(f.Matches).Name));
        Assert.Empty(ActivityLog.Search(ActivityLog.Find(temp.Path), "nothing like it"));
    }

    [Fact]
    public void Rows_close_together_are_one_run()
    {
        DateTime start = new(2026, 12, 1, 10, 0, 0);
        ActivityEntry Row(int minutes) => new(start.AddMinutes(minutes), ActivityKind.Sort, "log", "a.jpg", "2026-12-01", "");

        List<ActivityRun> runs = [.. ActivityLog.Group([Row(0), Row(9), Row(18), Row(40)])];

        Assert.Equal([3, 1], runs.Select(r => r.Entries.Count));
        Assert.Equal(start.AddMinutes(18), runs[0].End);
    }
}
