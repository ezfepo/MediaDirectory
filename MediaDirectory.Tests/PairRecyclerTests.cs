namespace MediaDirectory.Tests;

[Collection("RecycleBin")] // swaps the Recycle Bin seams
public class PairRecyclerTests : IDisposable
{
    private readonly Func<string, bool> _realBin = ReviewFolders.RecycleBinAvailable;
    private readonly Func<string, bool> _realRecycle = ReviewFolders.SendToRecycleBin;
    private readonly TempFolder _temp = new();
    private readonly List<string> _recycled = [];

    public PairRecyclerTests()
    {
        ReviewFolders.RecycleBinAvailable = _ => true;
        ReviewFolders.SendToRecycleBin = path =>
        {
            _recycled.Add(path);
            File.Delete(path);
            return true;
        };
    }

    public void Dispose()
    {
        ReviewFolders.RecycleBinAvailable = _realBin;
        ReviewFolders.SendToRecycleBin = _realRecycle;
        _temp.Dispose();
        GC.SuppressFinalize(this);
    }

    private string Log => _temp.Combine(ReviewFolders.LogFileName);

    private SimilarCandidate Pair(string keeper, string copy)
    {
        string k = _temp.Combine(keeper);
        string c = _temp.Combine(copy);
        if (!File.Exists(k))
        {
            _temp.Write(keeper, "the better version");
        }

        _temp.Write(copy, "lesser");
        return new(k, c, 1, new FileInfo(k).Length, new FileInfo(c).Length, 4000, 3000, 1600, 1200, IsVideo: false);
    }

    [Fact]
    public void Both_files_go_copy_first_and_each_has_a_row()
    {
        SimilarCandidate pair = Pair("a.jpg", "a-small.jpg");

        PairOutcome outcome = PairRecycler.Recycle(_temp.Path, [pair]);

        Assert.Equal([pair], outcome.Done);
        Assert.Empty(outcome.NotDone);
        Assert.Equal([pair.CopyPath, pair.KeeperPath], _recycled);
        ActivityRun run = Assert.Single(ActivityLog.FindIn([Log]));
        Assert.Equal("2 files: 2 recycled", run.Summary);
        Assert.All(run.Entries, e => Assert.Equal("Recycle Bin", ActivityLog.WentTo(e)));
    }

    [Fact]
    public void Two_copies_of_one_file_go_with_it()
    {
        SimilarCandidate first = Pair("a.jpg", "a-1.jpg");
        SimilarCandidate second = Pair("a.jpg", "a-2.jpg");

        PairOutcome outcome = PairRecycler.Recycle(_temp.Path, [first, second]);

        Assert.Equal(2, outcome.Done.Count);
        Assert.Equal([first.CopyPath, first.KeeperPath, second.CopyPath], _recycled);
    }

    [Theory]
    [InlineData("no bin", "for good")]
    [InlineData("changed", "changed since the search")]
    [InlineData("missing", "not there anymore")]
    [InlineData("reviewed", "always kept")]
    public void Neither_file_is_touched_when_the_kept_one_cannot_go(string problem, string reason)
    {
        SimilarCandidate pair = Pair(problem == "reviewed" ? "2024-05-01 Birthday/a.jpg" : "a.jpg", "a-small.jpg");
        switch (problem)
        {
            case "no bin":
                ReviewFolders.RecycleBinAvailable = path => path != pair.KeeperPath;
                break;
            case "changed":
                File.WriteAllText(pair.KeeperPath, "another picture with this name");
                break;
            case "missing":
                File.Delete(pair.KeeperPath);
                break;
        }

        PairOutcome outcome = PairRecycler.Recycle(_temp.Path, [pair]);

        Assert.Empty(outcome.Done);
        Assert.Contains(reason, Assert.Single(outcome.NotDone).Reason);
        Assert.Empty(_recycled);
        Assert.True(File.Exists(pair.CopyPath));
        Assert.False(File.Exists(Log));
    }

    [Fact]
    public void When_windows_refuses_the_kept_file_the_page_says_its_copy_went()
    {
        SimilarCandidate pair = Pair("a.jpg", "a-small.jpg");
        ReviewFolders.SendToRecycleBin = path =>
        {
            if (path == pair.KeeperPath)
            {
                return false;
            }

            File.Delete(path);
            return true;
        };

        PairOutcome outcome = PairRecycler.Recycle(_temp.Path, [pair]);

        Assert.Empty(outcome.Done);
        Assert.True(File.Exists(pair.KeeperPath));
        Assert.Contains("its copy a-small.jpg is there", PairRecycler.Describe(outcome).Notes);
        Assert.Equal(2, File.ReadAllLines(Log).Length); // the header and the copy
    }

    [Fact]
    public void Nothing_is_deleted_when_the_log_is_locked()
    {
        SimilarCandidate pair = Pair("a.jpg", "a-small.jpg");
        using var locked = new FileStream(Log, FileMode.Create, FileAccess.ReadWrite, FileShare.None);

        PairOutcome outcome = PairRecycler.Recycle(_temp.Path, [pair]);

        Assert.Empty(_recycled);
        Assert.Contains("Nothing was done", outcome.Stopped);
    }

    [Fact]
    public void A_row_that_cannot_be_written_stops_the_run()
    {
        SimilarCandidate first = Pair("a.jpg", "a-small.jpg");
        SimilarCandidate second = Pair("b.jpg", "b-small.jpg");

        PairOutcome outcome = PairRecycler.Recycle(_temp.Path, [first, second],
            _ => new StreamWriter(new FailingStream()));

        Assert.Equal([first.CopyPath], _recycled);
        Assert.Empty(outcome.Done);
        Assert.Contains("a-small.jpg is in the Recycle Bin", outcome.Stopped);
        Assert.True(File.Exists(first.KeeperPath));
    }

    [Fact]
    public void The_question_counts_files_and_mentions_the_copies_that_stay()
    {
        SimilarCandidate first = Pair("a.jpg", "a-1.jpg");
        SimilarCandidate second = Pair("a.jpg", "a-2.jpg");
        SimilarCandidate third = Pair("a.jpg", "a-3.jpg");

        Assert.Contains("Move 3 files", PairRecycler.Question([first, second], [first, second, third]));
        Assert.Contains("1 other copy", PairRecycler.Question([first, second], [first, second, third]));
        Assert.DoesNotContain("other cop", PairRecycler.Question([first, second, third], [first, second, third]));
    }

    [Fact]
    public void The_page_says_what_went_and_what_did_not()
    {
        SimilarCandidate pair = Pair("a.jpg", "a-small.jpg");

        Assert.Equal(("Moved both files of 1 pair to the Recycle Bin", ""), PairRecycler.Describe(new([pair], [], null)));
        Assert.StartsWith("4 pairs not done: x; x; x; and 1 more.",
            PairRecycler.Describe(new([], [(pair, "x"), (pair, "x"), (pair, "x"), (pair, "x")], null)).Notes);
    }
}
