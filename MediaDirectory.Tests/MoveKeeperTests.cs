namespace MediaDirectory.Tests;

/// <summary>"Move both" on the Near duplicates page: the kept file goes to _similar with its copies.</summary>
public class MoveKeeperTests : IDisposable
{
    private readonly TempFolder _temp = new();

    public void Dispose()
    {
        _temp.Dispose();
        GC.SuppressFinalize(this);
    }

    private SimilarCandidate Pair(string keeper, string copy, bool keptToo)
    {
        string k = _temp.Combine(keeper);
        if (!File.Exists(k))
        {
            _temp.Write(keeper, "the better version");
        }

        return new(k, _temp.Write(copy, "lesser"), 2, 18, 6, 4000, 3000, 1600, 1200, IsVideo: false) { MoveKeeper = keptToo };
    }

    private string Similar(string name) => _temp.Combine(SimilarFinder.SimilarFolder, name);

    [Fact]
    public void The_kept_file_goes_once_after_all_its_copies()
    {
        SimilarCandidate first = Pair("day/a.jpg", "day/a-1.jpg", keptToo: true);
        SimilarCandidate second = Pair("day/a.jpg", "day/a-2.jpg", keptToo: true);
        SimilarCandidate third = Pair("day/a.jpg", "day/a-3.jpg", keptToo: false);
        List<SimilarCandidate> moved = [];

        (int count, int failed) = SimilarFinder.MoveCopies(_temp.Path, [first, second, third], null, movedFiles: moved);

        Assert.Equal((4, 0), (count, failed));
        Assert.Equal([first.CopyPath, second.CopyPath, third.CopyPath, first.KeeperPath], moved.Select(m => m.CopyPath));
        Assert.Equal("the better version", File.ReadAllText(Similar("a.jpg")));
        Assert.Equal("3 copies and 1 kept file moved to _similar", Assert.Single(ActivityLog.Find(_temp.Path)).Summary);
    }

    [Fact]
    public void Without_the_option_the_kept_file_stays()
    {
        SimilarCandidate pair = Pair("a.jpg", "a-1.jpg", keptToo: false);

        Assert.Equal((1, 0), SimilarFinder.MoveCopies(_temp.Path, [pair], null));
        Assert.True(File.Exists(pair.KeeperPath));
    }

    [Fact]
    public void The_kept_file_stays_when_one_of_its_copies_could_not_be_moved()
    {
        SimilarCandidate first = Pair("a.jpg", "a-1.jpg", keptToo: true);
        SimilarCandidate second = Pair("a.jpg", "a-2.jpg", keptToo: true);
        using var locked = new FileStream(second.CopyPath, FileMode.Open, FileAccess.Read, FileShare.None);

        Assert.Equal((1, 2), SimilarFinder.MoveCopies(_temp.Path, [first, second], null));
        Assert.True(File.Exists(first.KeeperPath));
    }

    [Fact]
    public void A_kept_file_in_a_reviewed_day_folder_stays()
    {
        SimilarCandidate pair = Pair("2024-05-01 Birthday/a.jpg", "a-1.jpg", keptToo: true);

        Assert.Equal((1, 1), SimilarFinder.MoveCopies(_temp.Path, [pair], null));
        Assert.True(File.Exists(pair.KeeperPath));
    }

    [Fact]
    public void Review_folders_can_put_both_back()
    {
        SimilarCandidate pair = Pair("day/a.jpg", "day/a-1.jpg", keptToo: true);
        SimilarFinder.MoveCopies(_temp.Path, [pair], null);
        List<ReviewItem> items = ReviewFolders.Find(_temp.Path);

        Assert.Equal(["smaller copy of a.jpg", SimilarFinder.KeeperMovedReason], items.Select(i => i.Reason));
        Assert.Equal(2, ReviewFolders.MoveBack(_temp.Path, items, groupByMonth: false).Done);
        Assert.True(File.Exists(pair.KeeperPath));
        Assert.True(File.Exists(pair.CopyPath));
    }

    [Fact]
    public void Both_may_be_recycled_but_a_copy_whose_kept_file_just_vanished_may_not()
    {
        SimilarCandidate pair = Pair("a.jpg", "a-1.jpg", keptToo: true);
        SimilarCandidate alone = Pair("b.jpg", "b-1.jpg", keptToo: false);
        SimilarFinder.MoveCopies(_temp.Path, [pair, alone], null);
        File.Delete(alone.KeeperPath);
        Dictionary<string, ReviewItem> items = ReviewFolders.Find(_temp.Path).ToDictionary(i => i.Name);

        Assert.True(items["a.jpg"].KeeperSetAside);
        Assert.True(items["a-1.jpg"].KeeperSetAside);
        Assert.False(items["b-1.jpg"].KeeperSetAside);
        Assert.Contains("not there anymore", ReviewFolders.WhyNotRecycle(items["b-1.jpg"]));
        Assert.DoesNotContain("copy", ReviewFolders.WhyNotRecycle(items["a.jpg"]) ?? "");
        Assert.DoesNotContain("copy", ReviewFolders.WhyNotRecycle(items["a-1.jpg"]) ?? "");
    }

    [Fact]
    public void A_kept_file_put_back_protects_its_later_copies_again()
    {
        SimilarCandidate pair = Pair("a.jpg", "a-1.jpg", keptToo: true);
        SimilarFinder.MoveCopies(_temp.Path, [pair], null);
        File.Move(Similar("a.jpg"), pair.KeeperPath);
        SimilarFinder.MoveCopies(_temp.Path, [Pair("a.jpg", "a-2.jpg", keptToo: false)], null);

        Assert.False(ReviewFolders.Find(_temp.Path).Single(i => i.Name == "a-2.jpg").KeeperSetAside);
    }

    [Fact]
    public void The_button_and_the_question_say_how_many_kept_files_go()
    {
        SimilarCandidate first = Pair("a.jpg", "a-1.jpg", keptToo: true);
        SimilarCandidate second = Pair("a.jpg", "a-2.jpg", keptToo: false);
        SimilarCandidate other = Pair("b.jpg", "b-1.jpg", keptToo: false);

        Assert.Equal("Move 1 copy to _similar", NearDuplicateSearch.MoveButtonText([other]));
        Assert.Equal("Move 0 copies to _similar", NearDuplicateSearch.MoveButtonText([]));
        Assert.Equal("Move 3 files to _similar", NearDuplicateSearch.MoveButtonText([first, other]));
        Assert.DoesNotContain("kept", NearDuplicateSearch.MoveQuestion(@"D:\p", [other], [first, second, other]));
        string question = NearDuplicateSearch.MoveQuestion(@"D:\p", [first, other], [first, second, other]);
        Assert.StartsWith(@"Move 3 files to D:\p\_similar? Nothing is deleted.", question);
        Assert.EndsWith("1 of them is a kept file. 1 other copy of it, not ticked, stays where it is.", question);
        Assert.EndsWith("1 of them is a kept file.", NearDuplicateSearch.MoveQuestion(@"D:\p", [first, second], [first, second, other]));
    }
}
