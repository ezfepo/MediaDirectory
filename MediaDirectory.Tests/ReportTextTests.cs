namespace MediaDirectory.Tests;

/// <summary>The words the pages show after a run, built outside the pages.</summary>
public class ReportTextTests
{
    [Theory]
    [InlineData(0, "video", "0 videos")]
    [InlineData(1, "video", "1 video")]
    [InlineData(2, "file", "2 files")]
    public void Plural_adds_an_s_except_for_one(int count, string noun, string expected) =>
        Assert.Equal(expected, Wording.Plural(count, noun));

    [Fact]
    public void A_clean_sort_has_no_notes()
    {
        Assert.Empty(SortReport.Notes(new OrganizeSummary { Dated = 5 }, preview: false));
    }

    [Fact]
    public void Sort_notes_explain_what_was_not_moved_and_why()
    {
        var counts = new OrganizeSummary { LeftInPlace = 1, Failed = 2, ClassifierUnavailable = true, CacheNotSaved = "locked" };

        Assert.Equal(
        [
            "1 file left in place: a file with the same name is already in its day folder.",
            "2 files could not be handled; the run log says why.",
            "The memes and flyers check is not available on this Windows install, so it was skipped.",
            "The library hash cache could not be saved, so the next duplicate check will take longer (locked).",
        ], SortReport.Notes(counts, preview: false));
    }

    [Fact]
    public void Preview_notes_speak_of_what_would_happen()
    {
        var counts = new OrganizeSummary { LeftInPlace = 3, Failed = 1 };

        Assert.Equal(
        [
            "3 files would be left in place: a file with the same name is already in its day folder.",
            "1 file could not be read; the list says why.",
        ], SortReport.Notes(counts, preview: true));
    }

    [Theory]
    [InlineData(0, 0, "Moved 0 files to _similar", "Every move is in the move log, with the file it was a copy of.")]
    [InlineData(1, 0, "Moved 1 file to _similar", "Every move is in the move log, with the file it was a copy of.")]
    [InlineData(3, 2, "Moved 3 files to _similar", "2 files not moved (missing, kept file gone, locked or in a reviewed folder); what was not moved stays where it was.")]
    public void DescribeMove_says_how_many_moved_and_why_others_did_not(int moved, int failed, string title, string note) =>
        Assert.Equal((title, note), NearDuplicateSearch.DescribeMove(moved, failed));

    [Fact]
    public void Describe_with_nothing_read_names_no_count()
    {
        var result = new NearDuplicateResult([], 0, 0, 0, VideosSkipped: true, []);

        Assert.Equal("No lesser copies", NearDuplicateSearch.Describe(result, NearDuplicateMedia.Videos));
    }

    [Fact]
    public void Every_page_names_the_right_click_items_the_same_way()
    {
        Assert.Equal(["Open picture", "Show in folder", "Copy path"], Texts(FileMenu.Entries(@"D:\p\IMG_0001.JPG", null)));
        Assert.Equal(["Play video", "Show in folder", "Copy path"], Texts(FileMenu.Entries(@"D:\p\VID_0001.mp4", null)));
        Assert.Equal(["Open", "Show in folder", "Copy path"], Texts(FileMenu.Entries(@"D:\p\notes.txt", null)));
        Assert.Equal(
            ["Play new video", "Play original video", "Play both to compare", "", "Show new video in folder", "Show original video in folder", "Copy path"],
            Texts(FileMenu.Entries(@"D:\p\VID_0001.mp4", @"D:\p\_originals\VID_0001.mp4")));
        Assert.Equal(["Open picture", "Show in folder", "Copy path"], Texts(FileMenu.Entries(@"D:\p\a.jpg", @"D:\p\_originals\a.jpg"))); // only videos have originals

        static string[] Texts(IReadOnlyList<FileMenuEntry> entries) => [.. entries.Select(e => e.Text)];
    }

    [Fact]
    public void Play_both_opens_the_original_and_the_new_video()
    {
        FileMenuEntry both = FileMenu.Entries(@"D:\p\v.mp4", @"D:\p\_originals\v.mp4").Single(e => e.Action == FileAction.OpenBoth);

        Assert.Equal((@"D:\p\_originals\v.mp4", @"D:\p\v.mp4"), (both.Path, both.Other));
    }
    [Theory]
    [InlineData(0.615, "61%")]
    [InlineData(0.999, "99%")]
    [InlineData(1, "100%")]
    [InlineData(-1, "0%")]
    [InlineData(double.NaN, "0%")]
    public void The_menu_shows_how_far_an_operation_is(double fraction, string expected) =>
        Assert.Equal(expected, Wording.Percent(fraction));
}
