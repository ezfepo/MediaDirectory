namespace MediaDirectory.Tests;

public class AppSettingsTests
{
    [Fact]
    public void Missing_file_gives_the_defaults()
    {
        using var temp = new TempFolder();

        AppSettings settings = AppSettings.Load(temp.Combine("settings.json"));

        Assert.Equal("", settings.LibraryPath);
        Assert.True(settings.DetectDuplicates);
        Assert.True(settings.FlagSuspicious);
        Assert.True(settings.UseClassifier);
        Assert.False(settings.GroupByMonth);
        Assert.Equal(SimilarityRules.DefaultMaxDistance, settings.NearDuplicateMaxDistance);
        Assert.Equal(20, settings.NearDuplicateMinDifferencePercent);
        Assert.Equal(VideoCompressor.DefaultMbps, settings.VideoTargetMbps);
        Assert.Empty(settings.RecentFolders);
    }

    [Fact]
    public void Saved_settings_are_read_back()
    {
        using var temp = new TempFolder();
        string path = temp.Combine("sub", "settings.json");
        var settings = new AppSettings
        {
            LibraryPath = @"D:\Pictures",
            GroupByMonth = true,
            UseClassifier = false,
            NearDuplicateMaxDistance = 8,
            NearDuplicateMinDifferencePercent = 30,
            NearDuplicateMedia = NearDuplicateMedia.Videos,
            NearDuplicateFolder = @"D:\Pictures\2024",
            VideoTargetMbps = 4.5,
            VideoFastMode = true,
            CompressFolder = @"D:\Videos",
            CompressSubfolders = false,
            LastSection = "settings",
            LastSortSummary = "3 files sorted",
            LastSortTime = new DateTime(2026, 12, 21, 10, 30, 0),
            WindowWidth = 1200,
            WindowHeight = 760,
            WindowMaximized = true,
        };
        settings.AddRecentFolder(@"C:\Camera");

        Assert.True(settings.Save(path));
        AppSettings read = AppSettings.Load(path);

        Assert.Equal(@"D:\Pictures", read.LibraryPath);
        Assert.True(read.GroupByMonth);
        Assert.False(read.UseClassifier);
        Assert.Equal(8, read.NearDuplicateMaxDistance);
        Assert.Equal(30, read.NearDuplicateMinDifferencePercent);
        Assert.Equal(NearDuplicateMedia.Videos, read.NearDuplicateMedia);
        Assert.Equal(@"D:\Pictures\2024", read.NearDuplicateFolder);
        Assert.Contains("\"Videos\"", File.ReadAllText(path)); // readable in the file, not a number
        Assert.DoesNotContain("NearDuplicateVideos", File.ReadAllText(path));
        Assert.Equal(4.5, read.VideoTargetMbps);
        Assert.True(read.VideoFastMode);
        Assert.Equal((@"D:\Videos", false), (read.CompressFolder, read.CompressSubfolders));
        Assert.Equal("settings", read.LastSection);
        Assert.Equal("3 files sorted", read.LastSortSummary);
        Assert.Equal(new DateTime(2026, 12, 21, 10, 30, 0), read.LastSortTime);
        Assert.Equal([@"C:\Camera"], read.RecentFolders);
        Assert.Equal((1200, 760, true), (read.WindowWidth, read.WindowHeight, read.WindowMaximized));
        Assert.False(File.Exists(path + ".tmp"));
    }

    [Fact]
    public void A_broken_file_gives_the_defaults_and_is_kept_aside()
    {
        using var temp = new TempFolder();
        string path = temp.Write("settings.json", "{ not json");

        AppSettings settings = AppSettings.Load(path);

        Assert.True(settings.DetectDuplicates);
        Assert.Equal("{ not json", File.ReadAllText(path + ".bad"));
    }

    [Fact]
    public void Values_out_of_range_are_pulled_back()
    {
        using var temp = new TempFolder();
        string path = temp.Write("settings.json",
            """{ "NearDuplicateMaxDistance": 99, "NearDuplicateMinDifferencePercent": 1, "VideoTargetMbps": 100.04, "WindowWidth": -5, "RecentFolders": null }""");

        AppSettings settings = AppSettings.Load(path);

        Assert.Equal(AppSettings.MaxDistance, settings.NearDuplicateMaxDistance);
        Assert.Equal(AppSettings.MinDifferencePercent, settings.NearDuplicateMinDifferencePercent);
        Assert.Equal(AppSettings.MaxMbps, settings.VideoTargetMbps);
        Assert.Equal(0, settings.WindowWidth);
        Assert.Empty(settings.RecentFolders);
    }

    [Fact]
    public void Without_a_settings_file_the_old_library_file_is_used()
    {
        using var temp = new TempFolder();
        string legacy = temp.Write("library.txt", "  D:\\Pictures \r\n");

        AppSettings settings = AppSettings.Load(temp.Combine("settings.json"), legacy, defaultLibrary: temp.Path);

        Assert.Equal(@"D:\Pictures", settings.LibraryPath);
    }

    [Fact]
    public void Without_any_file_the_default_library_is_used_only_when_it_exists()
    {
        using var temp = new TempFolder();
        string settingsPath = temp.Combine("settings.json");

        Assert.Equal(temp.Path, AppSettings.Load(settingsPath, temp.Combine("none.txt"), temp.Path).LibraryPath);
        Assert.Equal("", AppSettings.Load(settingsPath, null, temp.Combine("missing")).LibraryPath);
    }

    [Fact]
    public void Recent_folders_keep_the_last_five_once_each_newest_first()
    {
        var settings = new AppSettings();
        foreach (string folder in new[] { @"C:\A", @"C:\B", @"C:\C", @"C:\D", @"C:\E", @"C:\F", @"c:\b\" })
        {
            settings.AddRecentFolder(folder);
        }

        Assert.Equal([@"c:\b", @"C:\F", @"C:\E", @"C:\D", @"C:\C"], settings.RecentFolders);
    }

    [Fact]
    public void Recent_folders_are_not_kept_when_turned_off()
    {
        var settings = new AppSettings();
        settings.AddRecentFolder(@"C:\A");

        settings.RememberRecentFolders = false;
        settings.AddRecentFolder(@"C:\B");
        settings.Normalize();

        Assert.Empty(settings.RecentFolders);
    }

    [Fact]
    public void Save_reports_a_folder_it_cannot_write()
    {
        using var temp = new TempFolder();
        string blocker = temp.Write("file", "x"); // a file where the folder should be

        Assert.False(new AppSettings().Save(Path.Combine(blocker, "settings.json")));
    }

    [Theory]
    [InlineData("true", "Both")]
    [InlineData("false", "Pictures")]
    public void The_old_videos_option_becomes_the_media_choice(string videos, string expected)
    {
        using var temp = new TempFolder();
        string path = temp.Write("settings.json", $$"""{ "NearDuplicateVideos": {{videos}} }""");

        AppSettings read = AppSettings.Load(path);

        Assert.Equal(Enum.Parse<NearDuplicateMedia>(expected), read.NearDuplicateMedia);
        Assert.Null(read.LegacyNearDuplicateVideos);
    }

    [Fact]
    public void An_unknown_media_number_falls_back_to_pictures()
    {
        using var temp = new TempFolder();
        string path = temp.Write("settings.json", """{ "NearDuplicateMedia": 7 }""");

        Assert.Equal(NearDuplicateMedia.Pictures, AppSettings.Load(path).NearDuplicateMedia);
    }
}


public class SortSummaryTests
{
    [Fact]
    public void Short_summary_lists_only_what_happened()
    {
        Assert.Equal("12 sorted", SortReport.ShortSummary(new OrganizeSummary { Dated = 12 }));
        Assert.Equal("226 sorted, 12 duplicates, 16 set aside to review, 1 errors",
            SortReport.ShortSummary(new OrganizeSummary { Dated = 226, Duplicates = 12, Review = 11, Classified = 5, Failed = 1 }));
    }

    [Fact]
    public void Short_summary_says_when_the_run_was_cancelled() =>
        Assert.Equal("2 sorted, cancelled", SortReport.ShortSummary(new OrganizeSummary { Dated = 2, Cancelled = true }));

    [Fact]
    public void A_broken_settings_file_whose_copy_cannot_be_kept_still_loads_the_defaults()
    {
        using var temp = new TempFolder();
        string path = temp.Write("settings.json", "{ not json");
        string bad = temp.Write("settings.json.bad", "an older broken copy");

        AppSettings settings;
        using (new FileStream(bad, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            settings = AppSettings.Load(path);
        }

        Assert.Equal("", settings.LibraryPath);
        Assert.Equal("an older broken copy", File.ReadAllText(bad));
    }

    [Fact]
    public void An_old_library_file_that_cannot_be_read_is_skipped()
    {
        using var temp = new TempFolder();
        string legacy = temp.Write("library.txt", @"D:\Pictures");

        AppSettings settings;
        using (new FileStream(legacy, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            settings = AppSettings.Load(temp.Combine("settings.json"), legacy);
        }

        Assert.Equal("", settings.LibraryPath);
    }

    [Fact]
    public void Settings_that_cannot_be_saved_leave_the_old_file_and_no_temporary_one()
    {
        using var temp = new TempFolder();
        string path = temp.Write("settings.json", "{}");

        bool saved;
        using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            saved = new AppSettings { LibraryPath = @"D:\Pictures" }.Save(path);
        }

        Assert.False(saved);
        Assert.Equal("{}", File.ReadAllText(path));
        Assert.False(File.Exists(path + ".tmp"));
    }

    [Fact]
    public void A_settings_file_in_use_gives_defaults_that_are_never_saved_over_it()
    {
        using var temp = new TempFolder();
        string real = """{ "LibraryPath": "D:\\Pictures", "RecentFolders": [ "D:\\Inbox" ] }""";
        string path = temp.Write("settings.json", real);

        AppSettings settings;
        using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) // open in another program
        {
            settings = AppSettings.Load(path);
        }

        Assert.Equal("", settings.LibraryPath);
        Assert.Contains("could not be read", settings.NotRead);
        settings.LibraryPath = @"E:\Other";
        Assert.False(settings.Save(path)); // even once the file is free again
        Assert.Equal(real, File.ReadAllText(path));
        Assert.False(File.Exists(path + ".bad")); // not broken, only in use
    }

    [Fact]
    public void A_settings_file_in_use_for_a_moment_is_read_once_it_is_free()
    {
        using var temp = new TempFolder();
        string path = temp.Write("settings.json", """{ "LibraryPath": "D:\\Pictures" }""");
        var holder = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        _ = Task.Delay(250).ContinueWith(_ => holder.Dispose());

        AppSettings settings = AppSettings.Load(path);

        Assert.Equal(@"D:\Pictures", settings.LibraryPath);
        Assert.Null(settings.NotRead);
        Assert.True(settings.Save(path));
    }

    [Fact]
    public void A_broken_settings_file_can_be_saved_over_after_its_copy_is_kept()
    {
        using var temp = new TempFolder();
        string path = temp.Write("settings.json", "{ not json");

        AppSettings settings = AppSettings.Load(path);

        Assert.Null(settings.NotRead);
        Assert.Equal("{ not json", File.ReadAllText(path + ".bad"));
        Assert.True(settings.Save(path));
    }
}
