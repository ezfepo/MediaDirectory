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

[Collection(FfmpegSeamCollection.Name)]
public class VideoSimilarityTests
{
    // A 72x72 gray frame with a bright upper-left block, a grey middle band and a dark rest.
    private static byte[] Frame(Func<int, int, byte> pixel)
    {
        var frame = new byte[VideoFingerprint.FrameSide * VideoFingerprint.FrameSide];
        for (int y = 0; y < VideoFingerprint.FrameSide; y++)
        {
            for (int x = 0; x < VideoFingerprint.FrameSide; x++)
            {
                frame[y * VideoFingerprint.FrameSide + x] = pixel(x, y);
            }
        }

        return frame;
    }

    private static byte Scene(int x, int y) => x < 36 && y < 24 ? (byte)230 : x >= 36 && y is >= 24 and < 48 ? (byte)120 : (byte)10;

    private static VideoEntry Entry(string name, long size, int w, int h, double seconds, Func<int, int, byte> pixel)
    {
        ulong[] hashes = VideoFingerprint.Hashes(Frame(pixel));
        return new VideoEntry(name, size, w, h, seconds, [hashes, hashes, hashes]);
    }

    [Fact]
    public void A_smaller_shorter_by_a_hair_version_is_a_copy()
    {
        VideoEntry camera = Entry("VID_0001.mp4", 80_000_000, 1920, 1080, 30.0, Scene);
        VideoEntry whatsapp = Entry("VID-20230101-WA0001.mp4", 8_000_000, 848, 480, 29.6, Scene);

        Assert.True(VideoSimilarity.IsCopy(camera, whatsapp));
        VideoMatch match = Assert.Single(VideoSimilarity.FindCopies([whatsapp, camera]));
        Assert.Equal(whatsapp.Path, match.Copy.Path);
    }

    [Fact]
    public void A_rotated_copy_is_matched()
    {
        VideoEntry camera = Entry("a.mp4", 80_000_000, 1920, 1080, 30, Scene);
        VideoEntry turned = Entry("b.mp4", 8_000_000, 480, 848, 30, (x, y) => Scene(y, 71 - x)); // quarter turn of the same picture

        Assert.True(VideoFingerprint.Distance(camera.FrameHashes, turned.FrameHashes) <= VideoSimilarity.DefaultMaxDistance);
        Assert.True(VideoSimilarity.IsCopy(camera, turned));
    }

    [Fact]
    public void Different_length_or_different_picture_is_not_a_copy()
    {
        VideoEntry camera = Entry("a.mp4", 80_000_000, 1920, 1080, 30, Scene);
        VideoEntry longer = Entry("b.mp4", 8_000_000, 848, 480, 45, Scene);
        VideoEntry other = Entry("c.mp4", 8_000_000, 848, 480, 30, (x, y) => (byte)((x * 3 + y * 5) % 256));

        Assert.False(VideoSimilarity.IsCopy(camera, longer));
        Assert.False(VideoSimilarity.IsCopy(camera, other));
    }

    [Fact]
    public void Same_dimensions_and_size_are_not_copies()
    {
        Assert.False(VideoSimilarity.IsCopy(
            Entry("a.mp4", 80_000_000, 1920, 1080, 30, Scene), Entry("b.mp4", 78_000_000, 1920, 1080, 30, Scene)));
    }

    [Fact]
    public async Task Run_moves_the_lesser_video_using_the_frame_grabber()
    {
        using var dir = new TempFolder();
        string big = dir.Write("2020/VID_0001.mp4", new byte[4000]);
        string small = dir.Write("2020/VID-20200101-WA0001.mp4", new byte[500]);
        using var fake = new FakeFfmpeg();
        fake.Probes[big] = FakeFfmpeg.ProbeJson(30, width: 1920, height: 1080);
        fake.Probes[small] = FakeFfmpeg.ProbeJson(30, width: 848, height: 480);

        Func<string, double, CancellationToken, Task<byte[]?>> original = VideoSimilarity.FrameGrabber;
        VideoSimilarity.FrameGrabber = (_, _, _) => Task.FromResult<byte[]?>(Frame(Scene));
        try
        {
            VideoSimilarSummary dry = await VideoSimilarity.RunAsync(new VideoSimilarOptions(dir.Path, MoveCopies: false), null);
            Assert.Single(dry.Matches);
            Assert.True(File.Exists(small));

            VideoSimilarSummary real = await VideoSimilarity.RunAsync(new VideoSimilarOptions(dir.Path, MoveCopies: true), null);
            Assert.Equal(1, real.Moved);
            Assert.False(File.Exists(small));
            Assert.True(File.Exists(big));
            Assert.True(File.Exists(dir.Combine(SimilarFinder.SimilarFolder, "VID-20200101-WA0001.mp4")));
        }
        finally
        {
            VideoSimilarity.FrameGrabber = original;
        }
    }
}

public class ReviewedFolderTests
{
    [Theory]
    [InlineData(@"2023\2023-01\2023-01-15 Birthday\IMG_1.jpg", true)]
    [InlineData(@"2023\2023-01\2023-01-15 - Beach\IMG_1.jpg", true)]
    [InlineData(@"2023\2023-01\2023-01-15\IMG_1.jpg", false)]
    [InlineData(@"2023\2023-01\2023-01-15 \IMG_1.jpg", false)]
    [InlineData(@"2023\Holidays\IMG_1.jpg", false)]
    public void Only_day_folders_with_a_description_are_reviewed(string relative, bool expected)
    {
        string path = Path.Combine(Path.GetTempPath(), relative.Replace('\\', Path.DirectorySeparatorChar));
        Assert.Equal(expected, SimilarityRules.IsInReviewedFolder(path));
    }

    [Fact]
    public void A_copy_in_a_reviewed_folder_is_always_kept()
    {
        ulong[] hashes = [.. Enumerable.Repeat(0xF0F0F0F0F0F0F0F0UL, 8)];
        var big = new ImageEntry(Path.Combine("2023-01-15", "IMG_1.jpg"), 4_000_000, 4000, 3000, hashes);
        var small = new ImageEntry(Path.Combine("2023-01-15 Birthday", "IMG-20230115-WA0001.jpg"), 200_000, 1600, 1200, hashes);

        Assert.Empty(SimilarityRules.FindCopies([big, small]));
    }

    [Fact]
    public void MoveCopies_skips_files_in_reviewed_folders_and_moves_the_rest()
    {
        using var dir = new TempFolder();
        string keeper = dir.Write("2023-01-15/IMG_1.jpg", "big");
        string loose = dir.Write("2023-01-15/IMG-20230115-WA0001.jpg", "small");
        string reviewed = dir.Write("2023-01-16 Beach/IMG-20230116-WA0001.jpg", "small");

        (int moved, int failed) = SimilarFinder.MoveCopies(dir.Path,
        [
            new SimilarCandidate(keeper, loose, 2, 3, 5, 4000, 3000, 1600, 1200, IsVideo: false),
            new SimilarCandidate(keeper, reviewed, 2, 3, 5, 4000, 3000, 1600, 1200, IsVideo: false),
        ], null);

        Assert.Equal((1, 1), (moved, failed));
        Assert.False(File.Exists(loose));
        Assert.True(File.Exists(reviewed));
        Assert.True(File.Exists(dir.Combine(SimilarFinder.SimilarFolder, "IMG-20230115-WA0001.jpg")));
    }
}
