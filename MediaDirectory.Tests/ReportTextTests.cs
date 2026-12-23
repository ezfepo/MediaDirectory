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
    [InlineData(3, 2, "Moved 3 files to _similar", "2 files not moved (missing, kept file gone, locked or in a reviewed folder); they are still in the list.")]
    public void DescribeMove_says_how_many_moved_and_why_others_did_not(int moved, int failed, string title, string note) =>
        Assert.Equal((title, note), NearDuplicateSearch.DescribeMove(moved, failed));

    [Fact]
    public void Describe_with_nothing_read_names_no_count()
    {
        var result = new NearDuplicateResult([], 0, 0, 0, VideosSkipped: true, []);

        Assert.Equal("No lesser copies", NearDuplicateSearch.Describe(result, NearDuplicateMedia.Videos));
    }
}
