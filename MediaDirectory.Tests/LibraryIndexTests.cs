namespace MediaDirectory.Tests;

[Collection(nameof(LibraryIndexCollection))]
public class LibraryIndexTests
{
    [Fact]
    public void One_walk_finds_the_side_folders_and_the_logs()
    {
        using var temp = new TempFolder();
        temp.Write("2025/_review/a.jpg", "a");
        temp.Write("2025/_duplicates/b.jpg", "b");
        temp.Write("2025/" + MediaOrganizer.LogFileName, "h");
        temp.Write("_similar/c.jpg", "c");
        temp.Write(SimilarFinder.LogFileName, "h");
        temp.Write("2024/_mediadirectory-compression (2).csv", "h");
        temp.Write("2024/_originals/_review/old.jpg", "x"); // inside another side folder: not entered
        temp.Write("2024/_originals/" + MediaOrganizer.LogFileName, "x");

        FolderIndex index = LibraryIndex.Walk(temp.Path);

        Assert.Equal([temp.Combine("2025", "_duplicates"), temp.Combine("2025", "_review"), temp.Combine("_similar")], index.SideFolders);
        Assert.Equal(
            [temp.Combine("2024", "_mediadirectory-compression (2).csv"), temp.Combine("2025", MediaOrganizer.LogFileName), temp.Combine(SimilarFinder.LogFileName)],
            index.Logs);
        Assert.All(index.Logs, log => Assert.NotNull(ActivityLog.KindOf(log)));
    }

    [Fact]
    public void A_walk_is_remembered_across_runs_and_a_broken_cache_is_ignored()
    {
        using var temp = new TempFolder();
        temp.Write("_review/a.jpg", "a");
        LibraryIndex.Forget();
        if (File.Exists(LibraryIndex.CachePath))
        {
            File.Delete(LibraryIndex.CachePath);
        }

        Assert.Null(LibraryIndex.Known(temp.Path));
        LibraryIndex.Refresh(temp.Path);
        LibraryIndex.Forget(); // a new run of the app: only the file is left

        FolderIndex? known = LibraryIndex.Known(temp.Path + Path.DirectorySeparatorChar);
        Assert.Equal([temp.Combine("_review")], known?.SideFolders);

        File.WriteAllText(LibraryIndex.CachePath, "{ not json");
        LibraryIndex.Forget();
        Assert.Null(LibraryIndex.Known(temp.Path));
    }

    [Fact]
    public void Pages_read_only_the_folders_they_are_given()
    {
        using var temp = new TempFolder();
        temp.Write("_review/a.jpg", "a");
        temp.Write("2025/_review/b.jpg", "b");

        List<ReviewItem> items = ReviewFolders.FindIn([temp.Combine("_review"), temp.Combine("gone", "_review")]);

        Assert.Equal(["a.jpg"], items.Select(i => i.Name));
    }
}

/// <summary>The index cache is one file for the whole test run: its tests do not run side by side.</summary>
[CollectionDefinition(nameof(LibraryIndexCollection), DisableParallelization = true)]
public class LibraryIndexCollection;
