using System.Drawing;
using System.Drawing.Imaging;

namespace PictureDirectory.Tests;

public class SimilarityRulesTests
{
    private static ImageEntry Entry(string name, long size, int w, int h, ulong hash = 0xF0F0F0F0F0F0F0F0) =>
        new(name, size, w, h, [.. Enumerable.Repeat(hash, 8)]);

    [Fact]
    public void A_resized_smaller_copy_is_a_copy()
    {
        ImageEntry camera = Entry("IMG_0412.jpg", 4_000_000, 4000, 3000);
        ImageEntry whatsapp = Entry("IMG-20230115-WA0001.jpg", 200_000, 1600, 1200);

        Assert.True(SimilarityRules.IsCopy(camera, whatsapp));
    }

    [Fact]
    public void Burst_shots_with_consecutive_numbers_and_same_size_are_not_copies()
    {
        // Even if the file size differs by more than 20%, same dimensions and consecutive numbers mean a burst.
        ImageEntry a = Entry("IMG_0412.jpg", 4_000_000, 4000, 3000);
        ImageEntry b = Entry("IMG_0413.jpg", 2_500_000, 4000, 3000);

        Assert.True(SimilarityRules.IsBurst(a, b));
        Assert.False(SimilarityRules.IsCopy(a, b));
    }

    [Fact]
    public void Same_dimensions_and_similar_size_are_not_copies()
    {
        Assert.False(SimilarityRules.IsCopy(Entry("a.jpg", 1_000_000, 4000, 3000), Entry("b.jpg", 950_000, 4000, 3000)));
    }

    [Fact]
    public void Same_dimensions_with_a_much_smaller_file_and_unrelated_names_is_a_recompression_copy()
    {
        Assert.True(SimilarityRules.IsCopy(Entry("holiday.jpg", 4_000_000, 4000, 3000), Entry("holiday-small.jpg", 1_000_000, 4000, 3000)));
    }

    [Fact]
    public void Different_looking_pictures_are_not_copies()
    {
        ImageEntry a = Entry("a.jpg", 4_000_000, 4000, 3000, 0x0000000000000000);
        ImageEntry b = Entry("b.jpg", 200_000, 1600, 1200, 0xFFFFFFFFFFFFFFFF);

        Assert.False(SimilarityRules.IsCopy(a, b));
    }

    [Fact]
    public void A_turned_copy_is_matched_through_its_rotated_hashes()
    {
        ImageEntry camera = Entry("IMG_1.jpg", 4_000_000, 4000, 3000, 0xAAAAAAAAAAAAAAAA);
        var turned = new ImageEntry("wa.jpg", 150_000, 1200, 1600, [0x1111111111111111, 0, 0, 0xAAAAAAAAAAAAAAAA, 0, 0, 0, 0]);

        Assert.Equal(0, SimilarityRules.Distance(camera, turned));
        Assert.True(SimilarityRules.IsCopy(camera, turned));
    }

    [Fact]
    public void FindCopies_keeps_the_biggest_and_returns_the_rest()
    {
        ImageEntry big = Entry("big.jpg", 4_000_000, 4000, 3000);
        ImageEntry small = Entry("small.jpg", 200_000, 1600, 1200);
        ImageEntry other = Entry("other.jpg", 3_000_000, 4000, 3000, 0x0F0F0F0F0F0F0F0F);

        List<SimilarMatch> matches = SimilarityRules.FindCopies([small, other, big]);

        SimilarMatch match = Assert.Single(matches);
        Assert.Equal("small.jpg", match.Copy.Path);
        Assert.Equal("big.jpg", match.Keeper.Path);
    }
}

public class ImageHashTests
{
    private static string Save(TempFolder dir, string name, Bitmap bitmap)
    {
        string path = dir.Combine(name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        bitmap.Save(path, ImageFormat.Jpeg);
        return path;
    }

    // Blocks of different brightness, so that rotating or mirroring the picture changes it visibly.
    private static Bitmap Scene(int width, int height)
    {
        var bitmap = new Bitmap(width, height);
        using Graphics g = Graphics.FromImage(bitmap);
        g.Clear(Color.Black);
        g.FillRectangle(Brushes.White, 0, 0, width / 2, height / 3);
        g.FillRectangle(Brushes.Gray, width / 2, height / 3, width / 2, height / 3);
        g.FillRectangle(Brushes.LightGray, 0, 2 * height / 3, width / 4, height / 3);
        return bitmap;
    }

    private static ImageEntry Read(string path)
    {
        (ulong[] hashes, int w, int h) = ImageHash.Compute(path)!.Value;
        return new ImageEntry(path, new FileInfo(path).Length, w, h, hashes);
    }

    [Fact]
    public void A_scaled_copy_has_almost_the_same_hash_and_a_different_scene_does_not()
    {
        using var dir = new TempFolder();
        using Bitmap big = Scene(800, 600);
        using Bitmap small = Scene(320, 240);
        using var other = new Bitmap(800, 600);
        using (Graphics g = Graphics.FromImage(other))
        {
            g.Clear(Color.White);
            g.FillRectangle(Brushes.Black, 400, 0, 400, 300);
        }

        ImageEntry a = Read(Save(dir, "big.jpg", big));
        ImageEntry b = Read(Save(dir, "small.jpg", small));
        ImageEntry c = Read(Save(dir, "other.jpg", other));

        Assert.True(SimilarityRules.Distance(a, b) <= SimilarityRules.DefaultMaxDistance);
        Assert.True(SimilarityRules.Distance(a, c) > SimilarityRules.DefaultMaxDistance);
    }

    [Fact]
    public void A_rotated_or_mirrored_copy_is_still_matched()
    {
        using var dir = new TempFolder();
        using Bitmap original = Scene(800, 600);
        using Bitmap rotated = Scene(320, 240);
        rotated.RotateFlip(RotateFlipType.Rotate90FlipNone);
        using Bitmap mirrored = Scene(320, 240);
        mirrored.RotateFlip(RotateFlipType.RotateNoneFlipX);

        ImageEntry a = Read(Save(dir, "a.jpg", original));

        Assert.True(SimilarityRules.Distance(a, Read(Save(dir, "rot.jpg", rotated))) <= SimilarityRules.DefaultMaxDistance);
        Assert.True(SimilarityRules.Distance(a, Read(Save(dir, "mir.jpg", mirrored))) <= SimilarityRules.DefaultMaxDistance);
    }

    [Fact]
    public void A_file_that_is_not_an_image_returns_null()
    {
        using var dir = new TempFolder();
        Assert.Null(ImageHash.Compute(dir.Write("x.jpg", "not an image")));
    }
}

public class SimilarFinderTests
{
    private static void Scene(string path, int width, int height)
    {
        using var bitmap = new Bitmap(width, height);
        using (Graphics g = Graphics.FromImage(bitmap))
        {
            g.Clear(Color.Black);
            g.FillRectangle(Brushes.White, 0, 0, width / 2, height / 3);
            g.FillRectangle(Brushes.Gray, width / 2, height / 3, width / 2, height / 3);
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        bitmap.Save(path, ImageFormat.Jpeg);
    }

    [Fact]
    public void Dry_run_moves_nothing_and_move_mode_sets_the_lesser_copy_aside()
    {
        using var dir = new TempFolder();
        string big = dir.Combine("2020/IMG_0412.jpg");
        string small = dir.Combine("2020/IMG-20200101-WA0001.jpg");
        Scene(big, 1600, 1200);
        Scene(small, 400, 300);

        SimilarSummary dry = SimilarFinder.Run(new SimilarOptions(dir.Path, MoveCopies: false), null);
        Assert.Equal(2, dry.ImagesScanned);
        Assert.Single(dry.Matches);
        Assert.True(File.Exists(small));

        SimilarSummary real = SimilarFinder.Run(new SimilarOptions(dir.Path, MoveCopies: true), null);
        Assert.Equal(1, real.Moved);
        Assert.False(File.Exists(small));
        Assert.True(File.Exists(big));
        Assert.True(File.Exists(dir.Combine(SimilarFinder.SimilarFolder, "IMG-20200101-WA0001.jpg")));
        Assert.True(File.Exists(dir.Combine(SimilarFinder.LogFileName)));
    }

    [Fact]
    public void Folders_starting_with_an_underscore_are_ignored()
    {
        using var dir = new TempFolder();
        Scene(dir.Combine("a/one.jpg"), 1600, 1200);
        Scene(dir.Combine("_review/two.jpg"), 400, 300);

        SimilarSummary summary = SimilarFinder.Run(new SimilarOptions(dir.Path, MoveCopies: false), null);

        Assert.Equal(1, summary.ImagesScanned);
        Assert.Empty(summary.Matches);
    }
}
