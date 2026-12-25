namespace MediaDirectory.Tests;

public class ReviewFoldersTests : IDisposable
{
    private readonly Func<string, bool> _realBin = ReviewFolders.RecycleBinAvailable;
    private readonly Func<string, bool> _realRecycle = ReviewFolders.SendToRecycleBin;

    public void Dispose()
    {
        ReviewFolders.RecycleBinAvailable = _realBin;
        ReviewFolders.SendToRecycleBin = _realRecycle;
        GC.SuppressFinalize(this);
    }

    private static ReviewItem Item(List<ReviewItem> items, string name) => items.Single(i => i.Name == name);

    [Fact]
    public void Files_set_aside_are_found_at_any_depth_with_why_they_were()
    {
        using var temp = new TempFolder();
        string year = temp.Combine("2025");
        temp.WriteJpeg("2025/_review/shot.jpg", 1080, 2400);
        temp.WriteJpeg("2025/_review/flyer (2).jpg", 800, 600);
        temp.WriteJpeg("2025/_memes_and_flyers/meme.jpg", 800, 600);
        temp.WriteJpeg("2025/_duplicates/copy.jpg", 800, 600);
        temp.Write("2025/_review/_reviewed.txt", "");
        temp.Write("2025/_review/notes.txt", "not a picture");
        temp.WriteJpeg("2025/_originals/_review/hidden.jpg", 800, 600); // inside another side folder: not entered
        temp.WriteJpeg("2025/2025-03-01/kept.jpg", 800, 600); // a day folder: not set aside
        temp.Write("2025/_mediadirectory-log.csv", string.Join(Environment.NewLine,
            "date;file;destination;reason",
            "2025-03-01 10:00:00;shot.jpg;_review;\"screenshot, no EXIF\"",
            "2025-03-01 10:00:01;flyer.jpg;_review;low resolution",
            "2025-03-01 10:00:02;meme.jpg;_memes_and_flyers;\"text without faces, 0 face(s)\"",
            "2025-03-01 10:00:03;copy.jpg;_duplicates;exact duplicate of D:\\x\\copy.jpg"));

        List<ReviewItem> items = ReviewFolders.Find(temp.Path);

        Assert.Equal(["copy.jpg", "flyer (2).jpg", "meme.jpg", "shot.jpg"], items.Select(i => i.Name).Order());
        Assert.Equal("screenshot, no EXIF", Item(items, "shot.jpg").Reason);
        Assert.Equal("low resolution", Item(items, "flyer (2).jpg").Reason); // the name before " (2)" was added
        Assert.Equal("text without faces, 0 face(s)", Item(items, "meme.jpg").Reason);
        Assert.All(items, i => Assert.Equal(year, i.SortedFolder));
        Assert.Equal(MediaOrganizer.DuplicatesFolder, Item(items, "copy.jpg").Folder);
    }

    [Fact]
    public void A_near_duplicate_copy_knows_where_it_came_from()
    {
        using var temp = new TempFolder();
        string moved = temp.WriteJpeg("_similar/IMG-WA0062.jpg", 600, 800);
        string from = temp.Combine("2025", "2025-03-06", "IMG-WA0062.jpg");
        string kept = temp.Combine("2025", "2025-03-06", "IMG_0062.jpg");
        temp.WriteJpeg("_similar/unknown.jpg", 600, 800);
        temp.Write(SimilarFinder.LogFileName, "kept;copy;distance;kept_size;copy_size;kept_dimensions;copy_dimensions;moved_to" +
            Environment.NewLine + string.Join(';', kept, from, "0", "100", "10", "1200x1600", "600x800", moved) +
            Environment.NewLine + string.Join(';', @"Z:\OLD~1\2025\IMG_9.jpg", @"Z:\OLD~1\2025\IMG-WA9.jpg", "0", "100", "10", "1200x1600", "600x800", @"Z:\OLD~1\_similar\short.jpg") +
            Environment.NewLine + string.Join(';', kept, @"E:\elsewhere\IMG-WA7.jpg", "0", "100", "10", "1200x1600", "600x800", @"Z:\OLD~1\_similar\away.jpg"));
        temp.WriteJpeg("_similar/short.jpg", 600, 800); // the folder had another name or drive letter when it was searched
        temp.WriteJpeg("_similar/away.jpg", 600, 800); // its origin was outside the searched folder: never followed

        List<ReviewItem> items = ReviewFolders.Find(temp.Path);

        ReviewItem copy = Item(items, "IMG-WA0062.jpg");
        Assert.Equal(from, copy.CameFrom);
        Assert.Equal("smaller copy of IMG_0062.jpg", copy.Reason);
        Assert.Equal(from, ReviewFolders.BackTarget(copy, groupByMonth: false));
        Assert.Null(ReviewFolders.BackTarget(Item(items, "unknown.jpg"), groupByMonth: false));
        Assert.Equal(temp.Combine("2025", "IMG-WA9.jpg"), Item(items, "short.jpg").CameFrom);
        Assert.Equal(temp.Combine("2025", "IMG_9.jpg"), Item(items, "short.jpg").Kept);
        Assert.Null(Item(items, "away.jpg").CameFrom);
        Assert.Null(ReviewFolders.BackTarget(Item(items, "away.jpg"), groupByMonth: false));
    }

    [Fact]
    public void Back_goes_to_the_day_folder_the_sort_would_have_chosen()
    {
        using var temp = new TempFolder();
        string file = temp.WriteJpeg("_review/photo.jpg", 4032, 3024, "Canon", "EOS", "2020:05:05 10:00:00");
        TempFolder.SetAllTimes(file, new DateTime(2021, 1, 1));
        ReviewItem item = Item(ReviewFolders.Find(temp.Path), "photo.jpg");

        Assert.Equal(temp.Combine("2020-05-05", "photo.jpg"), ReviewFolders.BackTarget(item, groupByMonth: false));
        Assert.Equal(temp.Combine("2020-05", "2020-05-05", "photo.jpg"), ReviewFolders.BackTarget(item, groupByMonth: true));
    }

    [Fact]
    public void Moving_back_never_overwrites_and_logs_every_move()
    {
        using var temp = new TempFolder();
        string a = temp.WriteJpeg("_review/a.jpg", 800, 600, "Canon", "EOS", "2020:05:05 10:00:00", "a");
        string b = temp.WriteJpeg("_review/b.jpg", 800, 600, "Canon", "EOS", "2020:05:05 10:00:00", "b");
        string existing = temp.Write("2020-05-05/b.jpg", "another b");
        List<ReviewItem> items = ReviewFolders.Find(temp.Path);

        ReviewOutcome outcome = ReviewFolders.MoveBack(temp.Path, items, groupByMonth: false);

        Assert.Equal(1, outcome.Done);
        Assert.True(File.Exists(temp.Combine("2020-05-05", "a.jpg")));
        Assert.False(File.Exists(a));
        Assert.True(File.Exists(b)); // left where it was
        Assert.Equal("another b", File.ReadAllText(existing));
        Assert.Contains("already in", Assert.Single(outcome.NotDone).Reason);
        string[] log = File.ReadAllLines(temp.Combine(ReviewFolders.LogFileName));
        Assert.Equal("date;action;file;to", log[0]);
        Assert.EndsWith($";back;{a};{temp.Combine("2020-05-05", "a.jpg")}", Assert.Single(log[1..]));
    }

    [Fact]
    public void Nothing_moves_when_the_log_cannot_be_written()
    {
        using var temp = new TempFolder();
        string a = temp.WriteJpeg("_review/a.jpg", 800, 600, "Canon", "EOS", "2020:05:05 10:00:00");

        ReviewOutcome outcome = ReviewFolders.MoveBack(temp.Path, ReviewFolders.Find(temp.Path), groupByMonth: false,
            openLog: _ => throw new IOException("Nothing was done: the log is open in Excel."));

        Assert.Equal(0, outcome.Done);
        Assert.Contains("Nothing was done", outcome.Stopped);
        Assert.True(File.Exists(a));
        Assert.False(Directory.Exists(temp.Combine("2020-05-05")));
    }

    [Fact]
    public void A_move_whose_row_cannot_be_written_is_undone_and_the_rest_waits()
    {
        using var temp = new TempFolder();
        string a = temp.WriteJpeg("_review/a.jpg", 800, 600, "Canon", "EOS", "2020:05:05 10:00:00", "a");
        string b = temp.WriteJpeg("_review/b.jpg", 800, 600, "Canon", "EOS", "2020:06:06 10:00:00", "b");

        ReviewOutcome outcome = ReviewFolders.MoveBack(temp.Path, ReviewFolders.Find(temp.Path), groupByMonth: false,
            openLog: _ => new StreamWriter(new FailingStream()));

        Assert.Equal(0, outcome.Done);
        Assert.NotNull(outcome.Stopped);
        Assert.True(File.Exists(a)); // moved, then put back
        Assert.True(File.Exists(b)); // never reached
        Assert.False(Directory.Exists(temp.Combine("2020-05-05"))); // the folder made for it is gone again
    }

    [Fact]
    public void Keep_here_marks_files_reviewed_without_moving_them()
    {
        using var temp = new TempFolder();
        string a = temp.WriteJpeg("_review/a.jpg", 800, 600);
        temp.WriteJpeg("_review/b.jpg", 800, 600);
        temp.Write("_review/" + ReviewFolders.ReviewedListName, "gone.jpg" + Environment.NewLine);

        ReviewOutcome outcome = ReviewFolders.KeepHere([Item(ReviewFolders.Find(temp.Path), "a.jpg")]);

        Assert.Equal(1, outcome.Done);
        Assert.True(File.Exists(a));
        Assert.Equal(["a.jpg"], File.ReadAllLines(temp.Combine("_review", ReviewFolders.ReviewedListName))); // gone.jpg dropped
        List<ReviewItem> again = ReviewFolders.Find(temp.Path);
        Assert.True(Item(again, "a.jpg").Reviewed);
        Assert.False(Item(again, "b.jpg").Reviewed);
    }

    [Fact]
    public void The_menu_counts_the_files_still_waiting_for_review()
    {
        using var temp = new TempFolder();
        temp.Write("_review/a.jpg", "a");
        temp.Write("_review/b.mp4", "b");
        temp.Write("_review/notes.txt", "not media");
        temp.Write("_review/" + ReviewFolders.ReviewedListName, "b.mp4");
        temp.Write("2025/_duplicates/c.jpg", "c");

        Assert.Equal(2, ReviewFolders.CountWaiting([temp.Combine("_review"), temp.Combine("2025", "_duplicates"), temp.Combine("gone")]));
    }

    [Fact]
    public void Nothing_is_deleted_where_there_is_no_recycle_bin()
    {
        using var temp = new TempFolder();
        string a = temp.WriteJpeg("_duplicates/a.jpg", 800, 600);
        bool asked = false;
        ReviewFolders.RecycleBinAvailable = _ => false;
        ReviewFolders.SendToRecycleBin = _ => asked = true;
        List<ReviewItem> items = ReviewFolders.Find(temp.Path);

        ReviewOutcome outcome = ReviewFolders.MoveToRecycleBin(temp.Path, items);

        Assert.Equal(0, outcome.Done);
        Assert.False(asked);
        Assert.True(File.Exists(a));
        Assert.Contains("for good", ReviewFolders.WhyNotRecycle(items));
        Assert.False(File.Exists(temp.Combine(ReviewFolders.LogFileName))); // nothing to log
    }

    [Fact]
    public void Files_go_to_the_recycle_bin_one_by_one_and_are_logged()
    {
        using var temp = new TempFolder();
        string a = temp.WriteJpeg("_duplicates/a.jpg", 800, 600, salt: "a");
        string b = temp.WriteJpeg("_duplicates/b.jpg", 800, 600, salt: "b");
        string original = temp.WriteJpeg("2020-05-05/a.jpg", 800, 600, salt: "a");
        temp.Write(MediaOrganizer.LogFileName, "date;file;destination;reason" + Environment.NewLine +
            $"2020-05-05 10:00:00;a.jpg;_duplicates;exact duplicate of {original}" + Environment.NewLine +
            $"2020-05-05 10:00:01;b.jpg;_duplicates;exact duplicate of {original}");
        ReviewFolders.RecycleBinAvailable = _ => true;
        ReviewFolders.SendToRecycleBin = path =>
        {
            if (path == b)
            {
                return false; // Windows refused this one
            }

            File.Delete(path);
            return true;
        };
        List<ReviewItem> items = ReviewFolders.Find(temp.Path);

        List<(int Done, int Total)> reports = [];
        ReviewOutcome outcome = ReviewFolders.MoveToRecycleBin(temp.Path, items, progress: (d, t) => reports.Add((d, t)));

        Assert.Equal([(0, 2), (1, 2)], reports); // before each file: the files handled so far, and all of them
        Assert.Null(ReviewFolders.WhyNotRecycle(items));
        Assert.Equal(1, outcome.Done);
        Assert.True(File.Exists(b));
        Assert.Contains("did not move it", Assert.Single(outcome.NotDone).Reason);
        Assert.Contains($";recycled;{a};", File.ReadAllLines(temp.Combine(ReviewFolders.LogFileName))[1]);
    }

    [Fact]
    public void The_page_says_what_was_done_and_what_was_not()
    {
        var item = new ReviewItem(@"D:\p\_review\a.jpg", "_review", @"D:\p", "", null, false);
        var outcome = new ReviewOutcome(2, [(item, "it is not there anymore")], null);

        Assert.Equal("Moved 2 files back. 1 file not done: a.jpg (it is not there anymore).", ReviewFolders.Describe(outcome, ReviewVerb.Back));
        Assert.StartsWith("Moved 1 file to the Recycle Bin.", ReviewFolders.Describe(new(1, [], null), ReviewVerb.Recycled));
        Assert.StartsWith("Marked 1 file as reviewed", ReviewFolders.Describe(new(1, [], null), ReviewVerb.Kept));
        Assert.EndsWith("log is locked", ReviewFolders.Describe(new(0, [], "log is locked"), ReviewVerb.Back));
    }

    [Fact]
    public void The_local_disk_has_a_recycle_bin_and_a_network_share_never_counts_as_one()
    {
        using var temp = new TempFolder();

        Assert.True(_realBin(temp.WriteJpeg("a.jpg", 64, 64))); // the temporary folder is on a fixed disk
        Assert.False(_realBin(temp.Combine("missing.jpg")));
        Assert.False(_realBin(@"\\server\share\a.jpg"));
    }

    /// <summary>Sends one throwaway file to the real Recycle Bin; runs only with MEDIADIRECTORY_REAL_RECYCLE=1.</summary>
    [Fact]
    public void A_real_file_goes_to_the_recycle_bin()
    {
        if (Environment.GetEnvironmentVariable("MEDIADIRECTORY_REAL_RECYCLE") != "1")
        {
            return;
        }

        using var temp = new TempFolder();
        string file = temp.WriteJpeg("_review/md-recycle-check.jpg", 64, 64);

        ReviewOutcome outcome = ReviewFolders.MoveToRecycleBin(temp.Path, ReviewFolders.Find(temp.Path));

        Assert.Equal(1, outcome.Done);
        Assert.False(File.Exists(file));
    }

    [Fact]
    public void A_copy_is_kept_while_the_file_it_copies_is_not_there()
    {
        using var temp = new TempFolder();
        string a = temp.WriteJpeg("_duplicates/a.jpg", 800, 600);
        temp.WriteJpeg("_duplicates/b.jpg", 800, 600, salt: "b");
        temp.Write(MediaOrganizer.LogFileName, "date;file;destination;reason" + Environment.NewLine +
            $"2020-05-05 10:00:00;a.jpg;_duplicates;exact duplicate of {temp.Combine("2020-05-05", "gone.jpg")}");
        ReviewFolders.RecycleBinAvailable = _ => true;
        ReviewFolders.SendToRecycleBin = _ => throw new InvalidOperationException("must not be asked");
        List<ReviewItem> items = ReviewFolders.Find(temp.Path);

        ReviewOutcome outcome = ReviewFolders.MoveToRecycleBin(temp.Path, items);

        Assert.Equal(0, outcome.Done);
        Assert.True(File.Exists(a));
        Assert.Contains("gone.jpg) is not there anymore", Item(items, "a.jpg").RecycleProblem);
        Assert.Contains("not known", Item(items, "b.jpg").RecycleProblem); // no line in the run log
    }

    [Fact]
    public void Acting_lists_the_files_again_and_leaves_alone_those_gone_since()
    {
        using var temp = new TempFolder();
        string a = temp.WriteJpeg("_review/a.jpg", 800, 600, "Canon", "EOS", "2020:05:05 10:00:00");
        List<ReviewItem> items = ReviewFolders.Find(temp.Path);
        File.Move(a, temp.Combine("elsewhere.jpg")); // moved by hand after the page listed it

        ReviewOutcome outcome = ReviewFolders.MoveBack(temp.Path, items, groupByMonth: false);

        Assert.Equal(0, outcome.Done);
        Assert.Equal("it is not there anymore", Assert.Single(outcome.NotDone).Reason);
    }

    [Fact]
    public void A_file_moved_back_is_taken_off_the_reviewed_list()
    {
        using var temp = new TempFolder();
        temp.WriteJpeg("_review/a.jpg", 800, 600, "Canon", "EOS", "2020:05:05 10:00:00");
        ReviewFolders.KeepHere(ReviewFolders.Find(temp.Path));

        ReviewFolders.MoveBack(temp.Path, ReviewFolders.Find(temp.Path), groupByMonth: false);

        Assert.Empty(File.ReadAllLines(temp.Combine("_review", ReviewFolders.ReviewedListName)));
    }

    [Fact]
    public void Junctions_are_not_followed_when_listing()
    {
        using var temp = new TempFolder();
        temp.WriteJpeg("other/_review/far.jpg", 800, 600);
        Directory.CreateDirectory(temp.Combine("library"));
        // A junction (as "mklink /J" makes; unlike a symbolic link it needs no special right).
        using (var mklink = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe",
            $"/c mklink /J \"{temp.Combine("library", "link")}\" \"{temp.Combine("other")}\"") { CreateNoWindow = true, UseShellExecute = false })!)
        {
            mklink.WaitForExit();
        }

        Assert.True(new DirectoryInfo(temp.Combine("library", "link")).Attributes.HasFlag(FileAttributes.ReparsePoint));
        Assert.True(File.Exists(temp.Combine("library", "link", "_review", "far.jpg"))); // reachable through it

        try
        {
            Assert.Empty(ReviewFolders.Find(temp.Combine("library")));
        }
        finally
        {
            Directory.Delete(temp.Combine("library", "link")); // the junction only, not what it points to
        }
    }

    [Theory]
    [InlineData(@"E:\Pictures\2023\a.jpg", @"E:\Pictures", @"F:\Pictures\2023\a.jpg")]
    [InlineData(@"E:\PICTURES\a.jpg", @"E:\Pictures\", @"F:\Pictures\a.jpg")]
    [InlineData(@"E:\Other\a.jpg", @"E:\Pictures", null)]
    [InlineData(@"E:\Pictures\..\a.jpg", @"E:\Pictures", null)]
    [InlineData(@"a.jpg", @"E:\Pictures", null)]
    [InlineData(@"E:\Pictures\a.jpg", null, null)]
    public void A_logged_path_is_followed_only_inside_the_searched_folder(string logged, string? loggedRoot, string? expected) =>
        Assert.Equal(expected, ReviewFolders.Rebase(logged, loggedRoot, @"F:\Pictures"));

    [Theory]
    [InlineData("IMG_1 (2).jpg", "IMG_1.jpg")]
    [InlineData("IMG_1 (12).mp4", "IMG_1.mp4")]
    [InlineData("IMG_1 (x).jpg", "IMG_1 (x).jpg")]
    [InlineData("IMG_1.jpg", "IMG_1.jpg")]
    public void A_copy_number_added_in_a_side_folder_is_taken_off(string name, string expected) =>
        Assert.Equal(expected, ReviewFolders.WithoutCopyNumber(name));

    [Fact]
    public void A_csv_line_splits_on_semicolons_outside_quotes() =>
        Assert.Equal(["a", "b;c", "say \"hi\"", ""], CsvField.Split("a;\"b;c\";\"say \"\"hi\"\"\";"));
}
