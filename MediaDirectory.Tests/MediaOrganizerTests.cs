namespace MediaDirectory.Tests;

public class MediaOrganizerTests
{
    private static OrganizeOptions Options(string directory, string? library = null, bool duplicates = false,
        bool review = true, bool groupByMonth = false) =>
        new(directory, library, duplicates, review, UseClassifier: false, groupByMonth);

    private static Task<OrganizeSummary> Run(OrganizeOptions options) => MediaOrganizer.RunAsync(options, null);

    private static string Camera(TempFolder dir, string name, string? date = null, string? salt = null) =>
        dir.WriteJpeg(name, 4032, 3024, make: "Canon", model: "EOS", dateTimeOriginal: date, salt: salt ?? name);

    [Theory]
    [InlineData("a.jpg", true)]
    [InlineData("A.JPEG", true)]
    [InlineData("a.heic", true)]
    [InlineData("a.DNG", true)]
    [InlineData("a.mp4", true)]
    [InlineData("a.3gp", true)]
    [InlineData("a.txt", false)]
    [InlineData("a.mkv", false)]
    [InlineData("noextension", false)]
    public void IsSupported_matches_the_known_extensions(string name, bool expected) =>
        Assert.Equal(expected, MediaOrganizer.IsSupported(name));

    [Fact]
    public async Task The_earliest_of_exif_and_file_times_names_the_folder()
    {
        using var dir = new TempFolder();
        Camera(dir, "p.jpg", "2019:03:04 10:00:00");

        OrganizeSummary summary = await Run(Options(dir.Path));

        Assert.Equal(1, summary.Dated);
        Assert.True(File.Exists(dir.Combine("2019-03-04", "p.jpg")));
        Assert.False(File.Exists(dir.Combine("p.jpg")));
    }

    [Fact]
    public async Task File_times_win_when_they_are_older_than_the_exif_date()
    {
        using var dir = new TempFolder();
        string path = Camera(dir, "p.jpg", "2022:08:09 10:00:00");
        TempFolder.SetAllTimes(path, new DateTime(2015, 2, 3, 12, 0, 0));

        await Run(Options(dir.Path));

        Assert.True(File.Exists(dir.Combine("2015-02-03", "p.jpg")));
    }

    [Theory]
    [InlineData("IMG-20230115-WA0001.jpg", "2023-01-15")]
    [InlineData("VID-20210102-WA0003.mp4", "2021-01-02")]
    [InlineData("VID_20200304_101010.mp4", "2020-03-04")]
    [InlineData("null-20240512-WA0003.mp4", "2024-05-12")]
    public async Task Whatsapp_style_names_give_the_date(string name, string folder)
    {
        using var dir = new TempFolder();
        dir.Write(name, "content of " + name);

        await Run(Options(dir.Path));

        Assert.True(File.Exists(dir.Combine(folder, name)), $"{name} should be in {folder}");
    }

    [Fact]
    public async Task Dates_before_2000_and_in_the_future_are_ignored()
    {
        using var dir = new TempFolder();
        string path = Camera(dir, "p.jpg", "2099:01:01 00:00:00");
        TempFolder.SetAllTimes(path, new DateTime(1980, 1, 1));
        File.SetLastWriteTime(path, new DateTime(2018, 6, 7, 8, 9, 10));

        await Run(Options(dir.Path));

        Assert.True(File.Exists(dir.Combine("2018-06-07", "p.jpg")));
    }

    [Fact]
    public async Task A_file_with_no_valid_date_at_all_is_filed_under_today()
    {
        using var dir = new TempFolder();
        string path = Camera(dir, "p.jpg", "2099:01:01 00:00:00");
        TempFolder.SetAllTimes(path, new DateTime(1980, 1, 1));

        await Run(Options(dir.Path));

        Assert.True(File.Exists(dir.Combine(DateTime.Today.ToString("yyyy-MM-dd"), "p.jpg")));
    }

    [Fact]
    public async Task Group_by_month_adds_a_parent_folder()
    {
        using var dir = new TempFolder();
        Camera(dir, "p.jpg", "2019:03:04 10:00:00");

        await Run(Options(dir.Path, groupByMonth: true));

        Assert.True(File.Exists(dir.Combine("2019-03", "2019-03-04", "p.jpg")));
    }

    [Fact]
    public async Task In_a_year_folder_the_earliest_date_inside_that_year_wins()
    {
        using var temp = new TempFolder();
        string yearFolder = temp.Combine("2021");
        Directory.CreateDirectory(yearFolder);
        string path = Path.Combine(yearFolder, "p.jpg");
        File.WriteAllBytes(path, TestImages.Jpeg(4032, 3024, "Canon", "EOS", "2019:01:02 00:00:00"));
        TempFolder.SetAllTimes(path, new DateTime(2021, 6, 6, 9, 0, 0));

        await Run(Options(yearFolder));

        Assert.True(File.Exists(Path.Combine(yearFolder, "2021-06-06", "p.jpg")));
        string log = Path.Combine(yearFolder, MediaOrganizer.LogFileName);
        Assert.Contains("date outside the folder's year", File.ReadAllText(log));
        Assert.All(File.ReadAllLines(log), line => Assert.Equal(3, line.Count(c => c == ';'))); // only the separators
    }

    [Fact]
    public async Task In_a_year_folder_with_nothing_inside_the_year_the_earliest_date_is_used()
    {
        using var temp = new TempFolder();
        string yearFolder = temp.Combine("2021");
        Directory.CreateDirectory(yearFolder);
        string path = Path.Combine(yearFolder, "p.jpg");
        File.WriteAllBytes(path, TestImages.Jpeg(4032, 3024, "Canon", "EOS", "2019:01:02 00:00:00"));
        TempFolder.SetAllTimes(path, new DateTime(2024, 6, 6));

        await Run(Options(yearFolder));

        Assert.True(File.Exists(Path.Combine(yearFolder, "2019-01-02", "p.jpg")));
    }

    [Fact]
    public async Task A_file_with_the_same_name_in_the_date_folder_is_left_in_place()
    {
        using var dir = new TempFolder();
        string source = Camera(dir, "p.jpg", "2019:03:04 10:00:00");
        dir.Write("2019-03-04/p.jpg", "already here");

        OrganizeSummary summary = await Run(Options(dir.Path));

        Assert.Equal(1, summary.LeftInPlace);
        Assert.Equal(0, summary.Dated);
        Assert.True(File.Exists(source));
        Assert.Equal("already here", File.ReadAllText(dir.Combine("2019-03-04", "p.jpg")));
    }

    [Fact]
    public async Task Only_files_directly_in_the_folder_are_processed()
    {
        using var dir = new TempFolder();
        string nested = Camera(dir, "keep/nested.jpg", "2019:03:04 10:00:00");
        dir.Write("notes.txt", "x");

        OrganizeSummary summary = await Run(Options(dir.Path));

        Assert.Equal(0, summary.Dated);
        Assert.True(File.Exists(nested));
        Assert.True(File.Exists(dir.Combine("notes.txt")));
    }

    [Fact]
    public async Task Duplicates_of_the_library_and_of_the_batch_go_to_the_duplicates_folder()
    {
        using var temp = new TempFolder();
        string library = temp.Combine("library");
        Directory.CreateDirectory(library);
        string inbox = temp.Combine("library", "inbox");
        temp.Write("library/2018-01-01/old.jpg", "the same picture");
        temp.Write("library/inbox/copy-of-old.jpg", "the same picture");
        temp.WriteJpeg("library/inbox/new-a.jpg", 4032, 3024, "Canon", "EOS", "2020:05:05 00:00:00", "same-new");
        temp.WriteJpeg("library/inbox/new-b.jpg", 4032, 3024, "Canon", "EOS", "2020:05:05 00:00:00", "same-new");

        OrganizeSummary summary = await Run(Options(inbox, library, duplicates: true));

        Assert.Equal(2, summary.Duplicates);
        Assert.Equal(1, summary.Dated);
        Assert.True(summary.LibraryFiles >= 1);
        Assert.Equal(2, Directory.GetFiles(Path.Combine(inbox, MediaOrganizer.DuplicatesFolder)).Length);
        Assert.True(File.Exists(Path.Combine(library, HashCache.FileName)));
        string log = File.ReadAllText(Path.Combine(inbox, MediaOrganizer.LogFileName));
        Assert.Contains("exact duplicate of", log);
    }

    [Fact]
    public async Task Files_moved_to_a_folder_that_already_has_that_name_get_a_numeric_suffix()
    {
        using var temp = new TempFolder();
        string inbox = temp.Combine("library", "inbox");
        temp.Write("library/2018-01-01/old.jpg", "twin");
        temp.Write("library/inbox/a.jpg", "twin");
        temp.Write($"library/inbox/{MediaOrganizer.DuplicatesFolder}/a.jpg", "from an earlier run");

        await Run(Options(inbox, temp.Combine("library"), duplicates: true));

        Assert.True(File.Exists(Path.Combine(inbox, MediaOrganizer.DuplicatesFolder, "a (2).jpg")));
        Assert.Equal("from an earlier run", File.ReadAllText(Path.Combine(inbox, MediaOrganizer.DuplicatesFolder, "a.jpg")));
    }

    [Theory]
    [InlineData("Screenshot_2024.png")]
    [InlineData("sticker.webp")]
    public async Task Suspicious_names_go_to_review(string name)
    {
        using var dir = new TempFolder();
        dir.WriteJpeg(name, 4032, 3024, "Canon", "EOS");

        OrganizeSummary summary = await Run(Options(dir.Path));

        Assert.Equal(1, summary.Review);
        Assert.True(File.Exists(dir.Combine(MediaOrganizer.ReviewFolder, name)));
    }

    [Fact]
    public async Task A_small_image_without_exif_goes_to_review_but_a_whatsapp_one_does_not()
    {
        using var dir = new TempFolder();
        dir.WriteJpeg("download.jpg", 640, 480);
        dir.WriteJpeg("IMG-20230115-WA0001.jpg", 640, 480);

        OrganizeSummary summary = await Run(Options(dir.Path));

        Assert.Equal(1, summary.Review);
        Assert.Equal(1, summary.Dated);
        Assert.True(File.Exists(dir.Combine(MediaOrganizer.ReviewFolder, "download.jpg")));
        Assert.True(File.Exists(dir.Combine("2023-01-15", "IMG-20230115-WA0001.jpg")));
        string log = File.ReadAllText(dir.Combine(MediaOrganizer.LogFileName));
        Assert.Contains("no camera data (EXIF), low resolution (640x480)", log);
    }

    [Fact]
    public async Task Turning_review_off_dates_everything()
    {
        using var dir = new TempFolder();
        dir.WriteJpeg("Screenshot_2024.png", 640, 480);

        OrganizeSummary summary = await Run(Options(dir.Path, review: false));

        Assert.Equal(0, summary.Review);
        Assert.Equal(1, summary.Dated);
    }

    [Fact]
    public async Task Dng_files_are_dated_but_never_flagged()
    {
        using var dir = new TempFolder();
        dir.Write("raw.dng", "not a real raw but who cares");

        OrganizeSummary summary = await Run(Options(dir.Path));

        Assert.Equal(1, summary.Dated);
        Assert.Equal(0, summary.Review);
    }

    [Fact]
    public async Task Videos_are_dated_without_the_image_only_review_rules()
    {
        using var dir = new TempFolder();
        dir.Write("clip.mp4", "video");

        OrganizeSummary summary = await Run(Options(dir.Path));

        Assert.Equal(1, summary.Dated);
        Assert.Equal(0, summary.Review);
    }

    [Fact]
    public async Task The_log_has_a_header_and_is_appended_to_on_later_runs()
    {
        using var dir = new TempFolder();
        Camera(dir, "a.jpg", "2019:03:04 10:00:00");
        await Run(Options(dir.Path));
        Camera(dir, "b.jpg", "2020:03:04 10:00:00");
        await Run(Options(dir.Path));

        string[] lines = File.ReadAllLines(dir.Combine(MediaOrganizer.LogFileName));

        Assert.Equal("date;file;destination;reason", lines[0].TrimStart('﻿'));
        Assert.Equal(3, lines.Length);
        Assert.Contains(lines, l => l.Contains(";a.jpg;2019-03-04;"));
        Assert.Contains(lines, l => l.Contains(";b.jpg;2020-03-04;"));
    }

    [Fact]
    public async Task A_file_that_cannot_be_processed_is_counted_and_logged_without_stopping_the_run()
    {
        using var dir = new TempFolder();
        string locked = Camera(dir, "locked.jpg", "2019:03:04 10:00:00");
        Camera(dir, "fine.jpg", "2020:03:04 10:00:00");
        using var hold = new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None);

        OrganizeSummary summary = await Run(Options(dir.Path, duplicates: true, library: dir.Path));

        Assert.True(summary.Failed >= 1);
        Assert.Contains("(error)", File.ReadAllText(dir.Combine(MediaOrganizer.LogFileName)));
        Assert.True(File.Exists(dir.Combine("2020-03-04", "fine.jpg")) || File.Exists(dir.Combine(MediaOrganizer.DuplicatesFolder, "fine.jpg")));
    }

    [Fact]
    public async Task Progress_is_reported()
    {
        using var dir = new TempFolder();
        Camera(dir, "a.jpg", "2019:03:04 10:00:00");
        var messages = new List<string>();

        await MediaOrganizer.RunAsync(Options(dir.Path, library: dir.Path, duplicates: true), new Progress<string>(messages.Add));
        await Task.Delay(100);

        Assert.Contains(messages, m => m.StartsWith("Indexing the library", StringComparison.Ordinal));
        Assert.Contains(messages, m => m.StartsWith("Processing 1 of 1: a.jpg", StringComparison.Ordinal));
    }
}
