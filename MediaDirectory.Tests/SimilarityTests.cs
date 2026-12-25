using System.Drawing;
using System.Drawing.Imaging;

namespace MediaDirectory.Tests;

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

    [Theory]
    [InlineData(100, 80, true)]
    [InlineData(80, 100, true)]
    [InlineData(100, 81, false)]
    [InlineData(0, 0, false)]
    public void DiffersBy_compares_the_smaller_value_with_the_larger_one(double a, double b, bool expected) =>
        Assert.Equal(expected, SimilarityRules.DiffersBy(a, b, 0.20));

    [Theory]
    [InlineData("IMG_0412.jpg", "IMG_0415.jpg", true)]
    [InlineData("IMG_0412.jpg", "IMG_0416.jpg", false)]
    [InlineData("IMG_0412.jpg", "IMG_0412.jpg", false)]
    [InlineData("IMG_0412.jpg", "DSC_0413.jpg", false)]
    [InlineData("holiday.jpg", "holiday2.jpg", false)]
    [InlineData("IMG-20230115-WA0001.jpg", "IMG-20230115-WA0002.jpg", true)] // no time in the name: numbers as before
    [InlineData("IMG_0412(1).jpg", "IMG_0413.jpg", true)]
    public void Burst_needs_the_same_prefix_and_numbers_one_to_three_apart(string a, string b, bool expected) =>
        Assert.Equal(expected, SimilarityRules.IsBurst(Entry(a, 1, 4000, 3000), Entry(b, 1, 4000, 3000)));

    [Theory]
    [InlineData("IMG_20230115_103559.jpg", "IMG_20230115_103601.jpg", true)] // 2 s apart, across a minute
    [InlineData("IMG_20230115_103559.jpg", "IMG_20230115_103609.jpg", true)] // 10 s
    [InlineData("IMG_20230115_103559.jpg", "IMG_20230115_103610.jpg", false)] // 11 s
    [InlineData("IMG_20230115_235958.jpg", "IMG_20230116_000003.jpg", true)] // across midnight
    [InlineData("PXL_20230115_103559123.jpg", "PXL_20230115_103600050.jpg", true)] // Pixel adds milliseconds
    [InlineData("Screenshot_20230115-103559.png", "Screenshot_20230115-103603.png", true)]
    [InlineData("20230115_103512.jpg", "20230115_103512(1).jpg", true)] // Samsung, same second
    [InlineData("20230115_103512(1).jpg", "20230115_103512(2).jpg", true)]
    [InlineData("IMG_20230115_103512.jpg", "IMG_20230115_103512 (2).jpg", false)] // " (2)": a copy made by Windows or this app
    [InlineData("IMG_20230115_103512.jpg", @"other\IMG_20230115_103512.jpg", false)] // the same photo in two folders
    public void Burst_by_the_shooting_time_in_the_name(string a, string b, bool expected) =>
        Assert.Equal(expected, SimilarityRules.IsBurst(Entry(a, 1, 4000, 3000), Entry(b, 1, 4000, 3000)));

    [Fact]
    public void A_burst_needs_the_same_dimensions()
    {
        Assert.False(SimilarityRules.IsBurst(Entry("IMG_20230115_103559.jpg", 1, 4000, 3000), Entry("IMG_20230115_103601.jpg", 1, 1600, 1200)));
    }

    [Theory]
    [InlineData("IMG_20230115_103559", "2023-01-15 10:35:59.000")]
    [InlineData("PXL_20230115_103559123", "2023-01-15 10:35:59.123")]
    [InlineData("20230115-103559", "2023-01-15 10:35:59.000")]
    [InlineData("IMG_20231315_103559", null)] // month 13
    [InlineData("IMG-20230115-WA0001", null)]
    [InlineData("IMG_0412", null)]
    public void ShotTime_reads_the_time_in_a_name(string name, string? expected) =>
        Assert.Equal(expected, SimilarityRules.ShotTime(name)?.ToString("yyyy-MM-dd HH:mm:ss.fff", System.Globalization.CultureInfo.InvariantCulture));

    [Theory]
    [InlineData(4000, 3000, 1600, 1200, true)]
    [InlineData(3840, 2160, 2160, 3840, true)] // turned
    [InlineData(3472, 3472, 1080, 1077, true)] // within 3%
    [InlineData(4080, 3072, 2160, 3840, false)] // 4:3 against 9:16
    [InlineData(3472, 3472, 1600, 1200, false)]
    [InlineData(0, 0, 1600, 1200, true)] // unknown dimensions
    public void SameShape_compares_long_side_over_short_side(int wa, int ha, int wb, int hb, bool expected) =>
        Assert.Equal(expected, SimilarityRules.SameShape(wa, ha, wb, hb));

    [Fact]
    public void A_look_alike_hash_with_another_shape_is_not_a_copy()
    {
        // From a real library: a blurry 4:3 photo matched a 9:16 WhatsApp picture at distance 6.
        Assert.False(SimilarityRules.IsCopy(Entry("IMG_20230918_191050.jpg", 3_700_000, 4080, 3072), Entry("IMG-20230917-WA0025.jpeg", 900_000, 2160, 3840)));
    }

    [Fact]
    public void The_detail_pictures_must_agree_in_the_matched_orientation()
    {
        var random = new Random(4);
        var keeperDetail = new byte[ImageHash.DetailSide * ImageHash.DetailSide];
        random.NextBytes(keeperDetail);
        var otherShot = new byte[keeperDetail.Length];
        random.NextBytes(otherShot);

        // The copy's hash matches the keeper turned a quarter (orientation 1), so its detail must agree once turned that way.
        ulong[] copyHashes = [5, 0xF0F0F0F0F0F0F0F0, 5, 5, 5, 5, 5, 5];
        byte[] copyDetail = keeperDetail;
        for (int turn = 0; turn < 3; turn++)
        {
            copyDetail = ImageHash.Orient(copyDetail, ImageHash.DetailSide, 1); // three quarters: turning one more gives the keeper
        }

        var keeper = new ImageEntry("IMG_1.jpg", 4_000_000, 4000, 3000, [.. Enumerable.Repeat(0xF0F0F0F0F0F0F0F0, 8)], Detail: keeperDetail);
        var copy = new ImageEntry("wa.jpg", 200_000, 1200, 1600, copyHashes, Detail: copyDetail);
        var lookAlike = copy with { Detail = otherShot };

        Assert.Equal((1, 0), SimilarityRules.BestOrientation(keeper, copy));
        Assert.True(SimilarityRules.IsCopy(keeper, copy));
        Assert.False(SimilarityRules.IsCopy(keeper, lookAlike));
    }

    [Fact]
    public void Videos_of_another_shape_are_not_copies()
    {
        ulong[] hashes = [.. Enumerable.Repeat(0xF0F0F0F0F0F0F0F0, 8)];
        var camera = new VideoEntry("VID_1.mp4", 80_000_000, 1920, 1080, 30, [hashes, hashes, hashes]);
        var square = new VideoEntry("VID_2.mp4", 8_000_000, 480, 480, 30, [hashes, hashes, hashes]);

        Assert.False(VideoSimilarity.IsCopy(camera, square));
    }

    [Fact]
    public void Flat_pictures_are_never_copies_nor_kept_for_one()
    {
        // All-zero hashes (a black pocket shot and another dark one) would otherwise match at distance 0.
        var dark = new ImageEntry("IMG_1001.jpg", 300_000, 4032, 3024, [.. Enumerable.Repeat(0UL, 8)], Contrast: 2);
        var darker = new ImageEntry("IMG_2087.jpg", 200_000, 4032, 3024, [.. Enumerable.Repeat(0UL, 8)], Contrast: 3);
        var photo = new ImageEntry("IMG_3000.jpg", 4_000_000, 4032, 3024, [.. Enumerable.Repeat(0UL, 8)], Contrast: 80);

        Assert.False(SimilarityRules.IsCopy(dark, darker));
        Assert.False(SimilarityRules.IsCopy(photo, darker));
        Assert.Empty(SimilarityRules.FindCopies([dark, darker, photo]));
    }

    [Fact]
    public void A_copy_of_a_copy_is_matched_to_the_keeper_not_to_the_other_copy()
    {
        ImageEntry a = Entry("a.jpg", 4_000_000, 4000, 3000, 0b0000);
        ImageEntry b = Entry("b.jpg", 3_000_000, 3200, 2400, 0xFFFFFFFFFFFFFF00);
        ImageEntry copy = Entry("copy.jpg", 100_000, 800, 600, 0xFFFFFFFFFFFFFF01); // 1 bit from b, far from a
        ImageEntry copyOfCopy = Entry("tiny.jpg", 10_000, 200, 150, 0xFFFFFFFFFFFFFF03);

        List<SimilarMatch> matches = SimilarityRules.FindCopies([copyOfCopy, copy, a, b]);

        Assert.Equal(2, matches.Count);
        Assert.All(matches, m => Assert.Equal("b.jpg", m.Keeper.Path));
    }

    /// <summary>The walk as it was first written (every image against every keeper), to check the faster one against.</summary>
    private static List<SimilarMatch> ReferenceFindCopies(IEnumerable<ImageEntry> images, int maxDistance)
    {
        List<ImageEntry> keepers = [];
        List<SimilarMatch> matches = [];
        foreach (ImageEntry image in images.OrderByDescending(i => i.Pixels).ThenByDescending(i => i.Size)
                     .ThenBy(i => i.Path, StringComparer.OrdinalIgnoreCase))
        {
            SimilarMatch? best = null;
            foreach (ImageEntry keeper in keepers)
            {
                int distance = SimilarityRules.Distance(keeper, image);
                if (distance <= maxDistance && (best is null || distance < best.Distance) &&
                    SimilarityRules.IsCopy(keeper, image, maxDistance))
                {
                    best = new SimilarMatch(keeper, image, distance);
                }
            }

            if (best is not null)
            {
                matches.Add(best);
            }

            if (best is null || SimilarityRules.IsInReviewedFolder(image.Path))
            {
                keepers.Add(image);
            }
        }

        return matches;
    }

    [Theory]
    [InlineData(1, 6)]
    [InlineData(2, 6)]
    [InlineData(3, 12)]
    public void FindCopies_gives_the_same_result_as_comparing_with_every_keeper(int seed, int maxDistance)
    {
        // Groups of look-alikes (a few bits flipped, some turned) of different sizes, plus bursts and reviewed folders.
        var random = new Random(seed);
        List<ImageEntry> images = [];
        for (int group = 0; group < 60; group++)
        {
            ulong[] baseHashes = [.. Enumerable.Range(0, 8).Select(_ => (ulong)random.NextInt64())];
            for (int member = 0; member < random.Next(1, 6); member++)
            {
                ulong[] hashes = [.. baseHashes];
                for (int flip = random.Next(0, 9); flip > 0; flip--)
                {
                    hashes[0] ^= 1UL << random.Next(64);
                }

                if (random.Next(4) == 0)
                {
                    (hashes[0], hashes[3]) = (hashes[3], hashes[0]); // a turned copy
                }

                int width = random.Next(3) switch { 0 => 4000, 1 => 1600, _ => 800 };
                string folder = random.Next(10) == 0 ? "2023-01-15 Party" : "2023-01-15";
                images.Add(new ImageEntry(Path.Combine(folder, $"IMG_{group * 10 + member:0000}.jpg"),
                    random.Next(100_000, 5_000_000), width, width * 3 / 4, hashes));
            }
        }

        static string[] Describe(IEnumerable<SimilarMatch> m) => [.. m.Select(x => $"{x.Keeper.Path}>{x.Copy.Path}:{x.Distance}")];

        string[] expected = Describe(ReferenceFindCopies(images, maxDistance));
        Assert.NotEmpty(expected);
        Assert.Equal(expected, Describe(SimilarityRules.FindCopies(images, maxDistance)));
    }

    [Fact]
    public void FindCopies_can_be_cancelled()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(() =>
            SimilarityRules.FindCopies([Entry("a.jpg", 1, 10, 10), Entry("b.jpg", 1, 5, 5)], cancellationToken: cancellation.Token));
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
        ImageSignature s = ImageHash.Compute(path)!;
        return new ImageEntry(path, new FileInfo(path).Length, s.Width, s.Height, s.Hashes, s.Contrast, s.Detail);
    }

    [Fact]
    public void A_scaled_copy_has_almost_the_same_hash_and_a_different_scene_does_not()
    {
        using var dir = new TempFolder();
        using Bitmap big = Scene(800, 600);
        using Bitmap small = Scene(320, 240);
        // A different picture with texture, as real photos have (two flat pictures with a few straight edges
        // give hashes that are almost all zeros, so they look alike to any dHash).
        using var other = new Bitmap(800, 600);
        using (Graphics g = Graphics.FromImage(other))
        {
            var random = new Random(3);
            for (int y = 0; y < 600; y += 50)
            {
                for (int x = 0; x < 800; x += 50)
                {
                    using var brush = new SolidBrush(Color.FromArgb(random.Next(256), random.Next(256), random.Next(256)));
                    g.FillRectangle(brush, x, y, 50, 50);
                }
            }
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

        ImageEntry rot = Read(Save(dir, "rot.jpg", rotated));
        ImageEntry mir = Read(Save(dir, "mir.jpg", mirrored));

        Assert.True(SimilarityRules.Distance(a, rot) <= SimilarityRules.DefaultMaxDistance);
        Assert.True(SimilarityRules.Distance(a, mir) <= SimilarityRules.DefaultMaxDistance);
        // The whole rule, including the shape and the detail check in the matched orientation.
        Assert.True(SimilarityRules.IsCopy(a, rot));
        Assert.True(SimilarityRules.IsCopy(a, mir));
    }

    [Fact]
    public void A_scaled_copy_passes_the_whole_rule()
    {
        using var dir = new TempFolder();
        using Bitmap big = Scene(800, 600);
        using Bitmap small = Scene(320, 240);

        Assert.True(SimilarityRules.IsCopy(Read(Save(dir, "big.jpg", big)), Read(Save(dir, "small.jpg", small))));
    }

    [Fact]
    public void Orient_turns_a_picture_the_way_the_hashes_are_numbered()
    {
        var random = new Random(5);
        var gray = new byte[ImageHash.GridSize * ImageHash.GridSize];
        random.NextBytes(gray);
        ulong[] hashes = ImageHash.Hashes(gray);

        for (int k = 0; k < ImageHash.Orientations; k++)
        {
            Assert.Equal(hashes[k], ImageHash.Hashes(ImageHash.Orient(gray, ImageHash.GridSize, k))[0]);
        }
    }

    [Fact]
    public void Detail_averages_six_by_six_blocks()
    {
        var gray = new byte[ImageHash.GridSize * ImageHash.GridSize];
        for (int y = 0; y < 6; y++)
        {
            for (int x = 0; x < 6; x++)
            {
                gray[y * ImageHash.GridSize + x] = (byte)(y * 6 + x); // 0..35, average 17.5
            }
        }

        byte[] detail = ImageHash.Detail(gray);

        Assert.Equal(ImageHash.DetailSide * ImageHash.DetailSide, detail.Length);
        Assert.Equal(17, detail[0]);
        Assert.All(detail.Skip(1), v => Assert.Equal(0, v));
    }

    [Fact]
    public void Correlation_ignores_brightness_and_contrast_but_not_content()
    {
        byte[] a = [10, 20, 30, 40];
        byte[] brighter = [60, 80, 100, 120]; // a x 2 + 40
        byte[] reversed = [40, 30, 20, 10];

        Assert.Equal(1, ImageHash.Correlation(a, brighter), 6);
        Assert.Equal(-1, ImageHash.Correlation(a, reversed), 6);
        Assert.Equal(0, ImageHash.Correlation(a, [7, 7, 7, 7]));
    }

    [Fact]
    public void A_plain_black_photo_is_flat_and_a_scene_is_not()
    {
        using var dir = new TempFolder();
        using var black = new Bitmap(800, 600);
        using (Graphics g = Graphics.FromImage(black))
        {
            g.Clear(Color.Black);
        }

        using Bitmap scene = Scene(800, 600);

        Assert.True(Read(Save(dir, "black.jpg", black)).IsFlat);
        Assert.False(Read(Save(dir, "scene.jpg", scene)).IsFlat);
    }

    [Fact]
    public void Contrast_is_the_gap_between_the_lightest_and_darkest_cell()
    {
        var gray = new byte[ImageHash.GridSize * ImageHash.GridSize];
        Assert.Equal(0, ImageHash.Contrast(gray));

        gray[0] = 72; // one pixel of a 8 x 9 cell: the cell average goes up by 1
        Assert.Equal(1, ImageHash.Contrast(gray), 3);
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
    public void A_locked_cache_is_neither_read_nor_saved_and_the_search_still_works()
    {
        using var dir = new TempFolder();
        Scene(dir.Combine("2020/IMG_0412.jpg"), 1600, 1200);
        Scene(dir.Combine("2020/IMG-20200101-WA0001.jpg"), 400, 300);
        string cache = dir.Write(SimilarFinder.CacheFileName, "locked by a backup tool");

        SimilarSummary summary;
        using (new FileStream(cache, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            summary = SimilarFinder.Run(new SimilarOptions(dir.Path, MoveCopies: false), null);
        }

        Assert.Equal((2, 1), (summary.ImagesScanned, summary.Matches.Count));
        Assert.Equal("locked by a backup tool", File.ReadAllText(cache));
    }

    [Fact]
    public void Cache_lines_with_broken_hashes_or_details_are_read_again()
    {
        using var dir = new TempFolder();
        Scene(dir.Combine("2020/IMG_0412.jpg"), 1600, 1200);
        Scene(dir.Combine("2020/IMG-20200101-WA0001.jpg"), 400, 300);
        SimilarFinder.Run(new SimilarOptions(dir.Path, MoveCopies: false), null);
        string cache = dir.Combine(SimilarFinder.CacheFileName);
        string[] lines = File.ReadAllLines(cache);
        Assert.Equal(3, lines.Length);
        string[] first = lines[1].Split('\t');
        string[] second = lines[2].Split('\t');
        first[6] = "not-a-number," + first[6];
        second[7] = "@@not base64@@";
        File.WriteAllLines(cache, [lines[0], string.Join('\t', first), string.Join('\t', second)]);

        SimilarSummary again = SimilarFinder.Run(new SimilarOptions(dir.Path, MoveCopies: false), null);

        Assert.Equal((2, 1), (again.ImagesScanned, again.Matches.Count));
        string rewritten = File.ReadAllText(cache);
        Assert.DoesNotContain("not-a-number", rewritten);
        Assert.DoesNotContain("@@", rewritten);
    }

    /// <summary>A valid detail picture for a cache line.</summary>
    private static readonly string Detail = Convert.ToBase64String(new byte[ImageHash.DetailSide * ImageHash.DetailSide]);

    private static string CacheLine(string path, int width, int height, ulong hash)
    {
        var file = new FileInfo(path);
        return string.Join('\t', path, file.Length, file.LastWriteTimeUtc.Ticks, width, height, 100,
            string.Join(',', Enumerable.Repeat(hash, 8)), Detail);
    }

    private static void WriteCache(TempFolder dir, params string[] lines) =>
        File.WriteAllLines(dir.Combine(SimilarFinder.CacheFileName), [SimilarFinder.CacheHeader, .. lines]);

    [Fact]
    public void Cached_hashes_are_used_while_the_file_is_unchanged()
    {
        using var dir = new TempFolder();
        // Not decodable, so it can only be read through the cache.
        string fake = dir.Write("a/fake.jpg", "not an image");
        WriteCache(dir, CacheLine(fake, 4000, 3000, 42));

        SimilarSummary summary = SimilarFinder.Run(new SimilarOptions(dir.Path, MoveCopies: false), null);

        Assert.Equal(1, summary.ImagesScanned);
        Assert.Equal(0, summary.Unreadable);
    }

    [Fact]
    public void A_cache_made_by_an_older_hash_is_ignored()
    {
        using var dir = new TempFolder();
        string fake = dir.Write("a/fake.jpg", "not an image");
        File.WriteAllLines(dir.Combine(SimilarFinder.CacheFileName), [CacheLine(fake, 4000, 3000, 42)]); // no version line

        SimilarSummary summary = SimilarFinder.Run(new SimilarOptions(dir.Path, MoveCopies: false), null);

        Assert.Equal((0, 1), (summary.ImagesScanned, summary.Unreadable));
        Assert.Equal(SimilarFinder.CacheHeader, File.ReadLines(dir.Combine(SimilarFinder.CacheFileName)).First());
    }

    [Fact]
    public void A_cache_entry_for_a_changed_file_or_a_broken_line_is_ignored()
    {
        using var dir = new TempFolder();
        string changed = dir.Write("a/changed.jpg", "not an image");
        string broken = dir.Write("a/broken.jpg", "not an image");
        string stale = CacheLine(changed, 4000, 3000, 42);
        File.AppendAllText(changed, " - edited");
        WriteCache(dir,
            stale,
            CacheLine(broken, 4000, 3000, 42).Split('\t')[..6].Aggregate((a, b) => $"{a}\t{b}") + "\t1,2,3"); // only 3 hashes

        SimilarSummary summary = SimilarFinder.Run(new SimilarOptions(dir.Path, MoveCopies: false), null);

        Assert.Equal(0, summary.ImagesScanned);
        Assert.Equal(2, summary.Unreadable);
    }

    [Fact]
    public void The_cache_keeps_files_that_are_still_there_and_drops_the_ones_that_are_gone()
    {
        using var dir = new TempFolder();
        Scene(dir.Combine("a/one.jpg"), 800, 600);
        string unreadable = dir.Write("a/broken.jpg", "not an image"); // still there, but not read this time
        string gone = Path.Combine(dir.Path, "gone", "old.jpg");
        string Line(string path) => string.Join('\t', path, 1, 1, 10, 10, 100, string.Join(',', Enumerable.Repeat(7UL, 8)), Detail);
        WriteCache(dir, Line(unreadable), Line(gone));

        SimilarFinder.Run(new SimilarOptions(dir.Path, MoveCopies: false), null);

        string[] lines = File.ReadAllLines(dir.Combine(SimilarFinder.CacheFileName));
        Assert.Equal(SimilarFinder.CacheHeader, lines[0]);
        Assert.Equal(3, lines.Length);
        Assert.Contains(lines, l => l.StartsWith(dir.Combine("a/one.jpg") + "\t", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(lines, l => l.StartsWith(unreadable + "\t", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(lines, l => l.StartsWith(gone + "\t", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void A_read_only_cache_does_not_stop_the_search()
    {
        using var dir = new TempFolder();
        Scene(dir.Combine("a/one.jpg"), 800, 600);
        string cache = dir.Combine(SimilarFinder.CacheFileName);
        File.WriteAllText(cache, SimilarFinder.CacheHeader + Environment.NewLine);
        File.SetAttributes(cache, FileAttributes.ReadOnly);
        try
        {
            SimilarSummary summary = SimilarFinder.Run(new SimilarOptions(dir.Path, MoveCopies: false), null);

            Assert.Equal(1, summary.ImagesScanned);
        }
        finally
        {
            File.SetAttributes(cache, FileAttributes.Normal);
        }
    }

    [Fact]
    public void A_cancelled_run_still_saves_what_it_read()
    {
        using var dir = new TempFolder();
        for (int i = 0; i < 30; i++)
        {
            Scene(dir.Combine($"a/p{i}.jpg"), 64, 48);
        }

        using var cancellation = new CancellationTokenSource();
        var progress = new CancelOnReport(cancellation); // the first report comes after 25 pictures
        Assert.ThrowsAny<OperationCanceledException>(() =>
            SimilarFinder.Run(new SimilarOptions(dir.Path, MoveCopies: false), progress, cancellation.Token));

        Assert.True(File.ReadAllLines(dir.Combine(SimilarFinder.CacheFileName)).Length > 1);
    }

    /// <summary>Cancels as soon as anything is reported, on the reporting thread (no synchronization context needed).</summary>
    internal sealed class CancelOnReport(CancellationTokenSource source) : IProgress<string>
    {
        public void Report(string value) => source.Cancel();
    }

    [Fact]
    public void Heic_and_webp_files_are_looked_at()
    {
        using var dir = new TempFolder();
        dir.Write("a/one.heic", "not an image");
        dir.Write("a/two.webp", "not an image");
        dir.Write("a/three.gif", "not an image");

        SimilarSummary summary = SimilarFinder.Run(new SimilarOptions(dir.Path, MoveCopies: false), null);

        Assert.Equal(2, summary.Unreadable); // tried (and not decodable); the gif is not looked at
    }

    [Fact]
    public void WriteReport_lists_each_match_with_quoted_paths()
    {
        using var dir = new TempFolder();
        ulong[] hashes = [.. Enumerable.Repeat(0UL, 8)];
        var keeper = new ImageEntry(@"C:\p\a;b.jpg", 4_000_000, 4000, 3000, hashes);
        var copy = new ImageEntry(@"C:\p\c.jpg", 200_000, 1600, 1200, hashes);

        string report = SimilarFinder.WriteReport(dir.Path, [new SimilarMatch(keeper, copy, 3)]);

        string[] lines = File.ReadAllLines(report);
        Assert.Equal("kept;copy;distance;kept_size;copy_size;kept_dimensions;copy_dimensions", lines[0].TrimStart('\uFEFF'));
        Assert.Equal(@"""C:\p\a;b.jpg"";C:\p\c.jpg;3;4000000;200000;4000x3000;1600x1200", lines[1]);
    }

    [Theory]
    [InlineData("plain", "plain")]
    [InlineData("a;b", "\"a;b\"")]
    [InlineData("a,b", "\"a,b\"")]
    [InlineData("say \"hi\"", "\"say \"\"hi\"\"\"")]
    public void Csv_quotes_only_when_needed(string value, string expected) => Assert.Equal(expected, CsvField.Of(value));

    [Theory]
    [InlineData("earliest date; 0 face(s), 0 text characters", "\"earliest date, 0 face(s), 0 text characters\"")]
    [InlineData("could not read;locked", "\"could not read,locked\"")]
    [InlineData("earliest date", "earliest date")]
    public void A_free_text_never_has_a_semicolon_of_its_own(string value, string expected) => Assert.Equal(expected, CsvField.Text(value));

    [Theory]
    [InlineData("a/b/c.jpg", false)]
    [InlineData("_review/c.jpg", true)]
    [InlineData("a/_similar/c.jpg", true)]
    [InlineData("_c.jpg", false)] // only folders count, not the file name
    public void Side_folders_are_the_ones_starting_with_an_underscore(string relative, bool expected)
    {
        string root = Path.Combine(Path.GetTempPath(), "lib");
        Assert.Equal(expected, SimilarFinder.IsInSideFolder(root, Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar))));
    }

    [Fact]
    public void A_name_already_in_the_similar_folder_gets_a_number()
    {
        using var dir = new TempFolder();
        string folder = dir.Combine(SimilarFinder.SimilarFolder);
        dir.Write($"{SimilarFinder.SimilarFolder}/x.jpg", "first");
        string second = dir.Write("a/x.jpg", "second");

        string destination = SimilarFinder.MoveToSimilarFolder(second, folder);

        Assert.Equal(Path.Combine(folder, "x (2).jpg"), destination);
        Assert.Equal("first", File.ReadAllText(Path.Combine(folder, "x.jpg")));
        Assert.Equal("second", File.ReadAllText(destination));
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

    [Fact]
    public async Task A_video_without_frames_is_unreadable_and_a_cached_one_is_not_read_again()
    {
        using var dir = new TempFolder();
        string good = dir.Write("2020/VID_0001.mp4", new byte[4000]);
        string bad = dir.Write("2020/VID_0002.mp4", new byte[3000]);
        using var fake = new FakeFfmpeg();
        fake.Probes[good] = FakeFfmpeg.ProbeJson(30, width: 1920, height: 1080);
        fake.Probes[bad] = FakeFfmpeg.ProbeJson(30, width: 1920, height: 1080);

        Func<string, double, CancellationToken, Task<byte[]?>> original = VideoSimilarity.FrameGrabber;
        try
        {
            VideoSimilarity.FrameGrabber = (path, _, _) => Task.FromResult(path == bad ? null : (byte[]?)Frame(Scene));
            VideoSimilarSummary first = await VideoSimilarity.RunAsync(new VideoSimilarOptions(dir.Path, MoveCopies: false), null);
            Assert.Equal((1, 1), (first.VideosScanned, first.Unreadable));
            Assert.True(File.Exists(dir.Combine(VideoSimilarity.CacheFileName)));

            // The good video comes from the cache; only the unreadable one is tried again.
            var grabbed = new System.Collections.Concurrent.ConcurrentBag<string>();
            VideoSimilarity.FrameGrabber = (path, _, _) =>
            {
                grabbed.Add(path);
                return Task.FromResult<byte[]?>(null);
            };
            VideoSimilarSummary second = await VideoSimilarity.RunAsync(new VideoSimilarOptions(dir.Path, MoveCopies: false), null);
            Assert.Equal((1, 1), (second.VideosScanned, second.Unreadable));
            Assert.All(grabbed, path => Assert.Equal(bad, path));
        }
        finally
        {
            VideoSimilarity.FrameGrabber = original;
        }
    }

    [Fact]
    public async Task A_video_ffprobe_cannot_read_or_with_a_wrong_sized_frame_is_unreadable()
    {
        using var dir = new TempFolder();
        string noProbe = dir.Write("2020/VID_0001.mp4", new byte[4000]);
        string badFrame = dir.Write("2020/VID_0002.mp4", new byte[3000]);
        using var fake = new FakeFfmpeg();
        fake.Probes[noProbe] = "not json";
        fake.Probes[badFrame] = FakeFfmpeg.ProbeJson(30);
        var grabbed = new System.Collections.Concurrent.ConcurrentBag<string>();

        Func<string, double, CancellationToken, Task<byte[]?>> original = VideoSimilarity.FrameGrabber;
        VideoSimilarity.FrameGrabber = (path, _, _) =>
        {
            grabbed.Add(path);
            return Task.FromResult<byte[]?>(new byte[10]);
        };
        try
        {
            VideoSimilarSummary summary = await VideoSimilarity.RunAsync(new VideoSimilarOptions(dir.Path, MoveCopies: false), null);

            Assert.Equal((0, 2), (summary.VideosScanned, summary.Unreadable));
            Assert.All(grabbed, path => Assert.Equal(badFrame, path)); // the one ffprobe could not read was never opened
        }
        finally
        {
            VideoSimilarity.FrameGrabber = original;
        }
    }

    [Fact]
    public async Task A_locked_video_cache_and_a_video_locked_while_read_do_not_stop_the_search()
    {
        using var dir = new TempFolder();
        string big = dir.Write("2020/VID_0001.mp4", new byte[4000]);
        string small = dir.Write("2020/VID-20200101-WA0001.mp4", new byte[500]);
        string locked = dir.Write("2020/VID_0002.mp4", new byte[3000]);
        using var fake = new FakeFfmpeg();
        fake.Probes[big] = FakeFfmpeg.ProbeJson(30, width: 1920, height: 1080);
        fake.Probes[small] = FakeFfmpeg.ProbeJson(30, width: 848, height: 480);
        fake.Probes[locked] = FakeFfmpeg.ProbeJson(60);
        string cache = dir.Write(VideoSimilarity.CacheFileName, "locked by a backup tool");

        Func<string, double, CancellationToken, Task<byte[]?>> original = VideoSimilarity.FrameGrabber;
        VideoSimilarity.FrameGrabber = (path, _, _) => path == locked
            ? throw new IOException("being copied by another program")
            : Task.FromResult<byte[]?>(Frame(Scene));
        try
        {
            VideoSimilarSummary summary;
            using (new FileStream(cache, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                summary = await VideoSimilarity.RunAsync(new VideoSimilarOptions(dir.Path, MoveCopies: false), null);
            }

            Assert.Equal((2, 1), (summary.VideosScanned, summary.Unreadable));
            Assert.Single(summary.Matches);
            Assert.Equal("locked by a backup tool", File.ReadAllText(cache));
        }
        finally
        {
            VideoSimilarity.FrameGrabber = original;
        }
    }

    [Fact]
    public async Task Video_cache_lines_with_broken_frames_are_read_again()
    {
        using var dir = new TempFolder();
        string big = dir.Write("2020/VID_0001.mp4", new byte[4000]);
        string small = dir.Write("2020/VID-20200101-WA0001.mp4", new byte[500]);
        using var fake = new FakeFfmpeg();
        fake.Probes[big] = FakeFfmpeg.ProbeJson(30, width: 1920, height: 1080);
        fake.Probes[small] = FakeFfmpeg.ProbeJson(30, width: 848, height: 480);
        var grabbed = new System.Collections.Concurrent.ConcurrentBag<string>();

        Func<string, double, CancellationToken, Task<byte[]?>> original = VideoSimilarity.FrameGrabber;
        VideoSimilarity.FrameGrabber = (path, _, _) =>
        {
            grabbed.Add(path);
            return Task.FromResult<byte[]?>(Frame(Scene));
        };
        try
        {
            await VideoSimilarity.RunAsync(new VideoSimilarOptions(dir.Path, MoveCopies: false), null);
            string cache = dir.Combine(VideoSimilarity.CacheFileName);
            string[] lines = File.ReadAllLines(cache);
            Assert.Equal(3, lines.Length);
            string[] first = lines[1].Split('\t');
            string[] second = lines[2].Split('\t');
            first[7] = "x," + first[7]; // a hash that is not a number
            second[7] = "1,2|3,4|5,6"; // three frames, but not 8 orientations each
            File.WriteAllLines(cache, [lines[0], string.Join('\t', first), string.Join('\t', second)]);
            grabbed.Clear();

            VideoSimilarSummary again = await VideoSimilarity.RunAsync(new VideoSimilarOptions(dir.Path, MoveCopies: false), null);

            Assert.Single(again.Matches);
            Assert.Equal(new[] { big, small }.Order(StringComparer.OrdinalIgnoreCase), grabbed.Distinct().Order(StringComparer.OrdinalIgnoreCase));
        }
        finally
        {
            VideoSimilarity.FrameGrabber = original;
        }
    }

    [Fact]
    public void A_video_in_a_reviewed_folder_is_listed_as_a_copy_but_never_moves()
    {
        VideoEntry camera = Entry(Path.Combine("2023-01-15", "VID_0001.mp4"), 80_000_000, 1920, 1080, 30, Scene);
        VideoEntry whatsapp = Entry(Path.Combine("2023-01-15 Party", "VID-20230115-WA0001.mp4"), 8_000_000, 848, 480, 30, Scene);

        SimilarCandidate listed = SimilarCandidate.From(Assert.Single(VideoSimilarity.FindCopies([camera, whatsapp])));

        Assert.Equal(whatsapp.Path, listed.CopyPath);
        Assert.True(listed.IsReviewedCopy);
    }

    [Fact]
    public void Two_videos_in_the_same_reviewed_folder_are_listed_too()
    {
        VideoEntry camera = Entry(Path.Combine("2023-11-18 Trip", "VID_0001.mp4"), 5_000_000, 1080, 1920, 7, Scene);
        VideoEntry whatsapp = Entry(Path.Combine("2023-11-18 Trip", "VID-20231118-WA0001.mp4"), 1_000_000, 368, 656, 7, Scene);

        VideoMatch match = Assert.Single(VideoSimilarity.FindCopies([whatsapp, camera]));

        Assert.Equal(camera.Path, match.Keeper.Path);
        Assert.Equal(whatsapp.Path, match.Copy.Path);
    }

    [Fact]
    public void Dark_videos_are_never_copies()
    {
        VideoEntry dark = Entry("VID_0001.mp4", 80_000_000, 1920, 1080, 30, (_, _) => 5) with { Contrast = 0 };
        VideoEntry darker = Entry("VID_0002.mp4", 8_000_000, 848, 480, 30, (_, _) => 5) with { Contrast = 0 };

        Assert.False(VideoSimilarity.IsCopy(dark, darker));
    }

    [Fact]
    public async Task Run_measures_the_contrast_of_the_frames_and_skips_dark_videos()
    {
        using var dir = new TempFolder();
        string big = dir.Write("2020/VID_0001.mp4", new byte[4000]);
        string small = dir.Write("2020/VID-20200101-WA0001.mp4", new byte[500]);
        using var fake = new FakeFfmpeg();
        fake.Probes[big] = FakeFfmpeg.ProbeJson(30, width: 1920, height: 1080);
        fake.Probes[small] = FakeFfmpeg.ProbeJson(30, width: 848, height: 480);

        Func<string, double, CancellationToken, Task<byte[]?>> original = VideoSimilarity.FrameGrabber;
        VideoSimilarity.FrameGrabber = (_, _, _) => Task.FromResult<byte[]?>(Frame((_, _) => 3)); // black frames
        try
        {
            VideoSimilarSummary summary = await VideoSimilarity.RunAsync(new VideoSimilarOptions(dir.Path, MoveCopies: false), null);

            Assert.Equal(2, summary.VideosScanned);
            Assert.Empty(summary.Matches);
        }
        finally
        {
            VideoSimilarity.FrameGrabber = original;
        }
    }

    [Fact]
    public async Task A_video_cache_without_the_version_line_is_read_again()
    {
        using var dir = new TempFolder();
        string video = dir.Write("2020/VID_0001.mp4", new byte[4000]);
        using var fake = new FakeFfmpeg();
        fake.Probes[video] = FakeFfmpeg.ProbeJson(30, width: 1920, height: 1080);
        var file = new FileInfo(video);
        string hashes = string.Join('|', Enumerable.Repeat(string.Join(',', Enumerable.Repeat(0UL, 8)), 3));
        File.WriteAllLines(dir.Combine(VideoSimilarity.CacheFileName),
            [string.Join('\t', video, file.Length, file.LastWriteTimeUtc.Ticks, 1920, 1080, 30, hashes)]); // old format, no version

        Func<string, double, CancellationToken, Task<byte[]?>> original = VideoSimilarity.FrameGrabber;
        int grabbed = 0;
        VideoSimilarity.FrameGrabber = (_, _, _) =>
        {
            Interlocked.Increment(ref grabbed);
            return Task.FromResult<byte[]?>(Frame(Scene));
        };
        try
        {
            await VideoSimilarity.RunAsync(new VideoSimilarOptions(dir.Path, MoveCopies: false), null);

            Assert.Equal(VideoFingerprint.FramePositions.Length, grabbed);
            Assert.Equal(VideoSimilarity.CacheHeader, File.ReadLines(dir.Combine(VideoSimilarity.CacheFileName)).First());
        }
        finally
        {
            VideoSimilarity.FrameGrabber = original;
        }
    }

    [Fact]
    public void WriteReport_writes_the_video_matches()
    {
        using var dir = new TempFolder();
        VideoEntry camera = Entry("VID_0001.mp4", 80_000_000, 1920, 1080, 30, Scene);
        VideoEntry whatsapp = Entry("VID-20230101-WA0001.mp4", 8_000_000, 848, 480, 30, Scene);

        string report = VideoSimilarity.WriteReport(dir.Path, VideoSimilarity.FindCopies([camera, whatsapp]));

        string[] lines = File.ReadAllLines(report);
        Assert.Equal(2, lines.Length);
        Assert.StartsWith("VID_0001.mp4;VID-20230101-WA0001.mp4;0;80000000;8000000;1920x1080;848x480", lines[1]);
    }

    [Fact]
    public void Hashes_rejects_a_frame_of_the_wrong_size() =>
        Assert.Throws<ArgumentException>(() => VideoFingerprint.Hashes(new byte[10]));

    [Fact]
    public async Task A_cancelled_video_run_still_saves_what_it_read()
    {
        using var dir = new TempFolder();
        using var fake = new FakeFfmpeg();
        for (int i = 0; i < 6; i++)
        {
            fake.Probes[dir.Write($"v/VID_{i}.mp4", new byte[100 + i])] = FakeFfmpeg.ProbeJson(30, width: 1920, height: 1080);
        }

        Func<string, double, CancellationToken, Task<byte[]?>> original = VideoSimilarity.FrameGrabber;
        VideoSimilarity.FrameGrabber = (_, _, _) => Task.FromResult<byte[]?>(Frame(Scene));
        try
        {
            using var cancellation = new CancellationTokenSource();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => VideoSimilarity.RunAsync(
                new VideoSimilarOptions(dir.Path, MoveCopies: false), new SimilarFinderTests.CancelOnReport(cancellation), cancellation.Token));

            Assert.NotEmpty(File.ReadAllLines(dir.Combine(VideoSimilarity.CacheFileName)));
        }
        finally
        {
            VideoSimilarity.FrameGrabber = original;
        }
    }

    private static byte[] Bmp(int width, int height)
    {
        using var bitmap = new Bitmap(width, height);
        using var stream = new MemoryStream();
        bitmap.Save(stream, ImageFormat.Bmp);
        return stream.ToArray();
    }

    [Fact]
    public async Task A_video_thumbnail_falls_back_to_the_first_frame_of_a_short_video()
    {
        Func<IReadOnlyList<string>, CancellationToken, Task<byte[]?>> original = VideoSimilarity.FfmpegOutput;
        List<string> starts = [];
        VideoSimilarity.FfmpegOutput = (arguments, _) =>
        {
            string start = arguments[arguments.ToList().IndexOf("-ss") + 1];
            starts.Add(start);
            return Task.FromResult<byte[]?>(start == "1" ? [] : Bmp(40, 20)); // shorter than a second: nothing at 1 s
        };
        try
        {
            using Bitmap? thumbnail = await VideoSimilarity.ThumbnailAsync("short.mp4", 180);

            Assert.NotNull(thumbnail);
            Assert.Equal(new Size(40, 20), thumbnail.Size);
            Assert.Equal(["1", "0"], starts);
        }
        finally
        {
            VideoSimilarity.FfmpegOutput = original;
        }
    }

    [Fact]
    public async Task A_video_thumbnail_is_null_without_ffmpeg_or_without_a_picture()
    {
        Func<IReadOnlyList<string>, CancellationToken, Task<byte[]?>> original = VideoSimilarity.FfmpegOutput;
        try
        {
            VideoSimilarity.FfmpegOutput = (_, _) => throw new System.ComponentModel.Win32Exception();
            Assert.Null(await VideoSimilarity.ThumbnailAsync("a.mp4", 180));

            VideoSimilarity.FfmpegOutput = (_, _) => Task.FromResult<byte[]?>([1, 2, 3]);
            Assert.Null(await VideoSimilarity.ThumbnailAsync("a.mp4", 180));

            VideoSimilarity.FfmpegOutput = (_, _) => Task.FromResult<byte[]?>(null);
            Assert.Null(await VideoSimilarity.ThumbnailAsync("a.mp4", 180));
        }
        finally
        {
            VideoSimilarity.FfmpegOutput = original;
        }
    }
}

public class WicImageTests
{
    // 800 x 400 as stored, white on the left half; with EXIF orientation 6 it is shown turned a quarter clockwise,
    // so the white half ends up on top of a 400 x 800 picture.
    private static string TurnedJpeg(TempFolder dir)
    {
        using var bitmap = new Bitmap(800, 400);
        using (Graphics g = Graphics.FromImage(bitmap))
        {
            g.Clear(Color.Black);
            g.FillRectangle(Brushes.White, 0, 0, 400, 400);
        }

        var orientation = (PropertyItem)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(PropertyItem));
        orientation.Id = 0x0112;
        orientation.Type = 3; // SHORT
        orientation.Len = 2;
        orientation.Value = [6, 0];
        bitmap.SetPropertyItem(orientation);

        string path = dir.Combine("turned.jpg");
        bitmap.Save(path, ImageFormat.Jpeg);
        return path;
    }

    [Fact]
    public async Task Gray_pictures_follow_the_exif_rotation()
    {
        using var dir = new TempFolder();

        (byte[] gray, int width, int height) = (await WicImage.ReadGrayAsync(TurnedJpeg(dir), ImageHash.GridSize))!.Value;

        Assert.Equal((400, 800), (width, height));
        Assert.Equal(ImageHash.GridSize * ImageHash.GridSize, gray.Length);
        Assert.True(gray[5 * ImageHash.GridSize + 36] > 200, "top should be white");
        Assert.True(gray[66 * ImageHash.GridSize + 36] < 50, "bottom should be black");
    }

    [Fact]
    public async Task Thumbnails_keep_the_shape_and_follow_the_exif_rotation()
    {
        using var dir = new TempFolder();

        using Bitmap? thumbnail = await WicImage.ThumbnailAsync(TurnedJpeg(dir), 180);

        Assert.NotNull(thumbnail);
        Assert.Equal(new Size(90, 180), thumbnail.Size);
        Assert.True(thumbnail.GetPixel(45, 10).R > 200, "top should be white");
        Assert.True(thumbnail.GetPixel(45, 170).R < 50, "bottom should be black");
    }

    [Fact]
    public async Task Small_pictures_are_not_enlarged_and_png_is_read()
    {
        using var dir = new TempFolder();
        string path = dir.Combine("small.png");
        using (var bitmap = new Bitmap(30, 20))
        {
            bitmap.Save(path, ImageFormat.Png);
        }

        using Bitmap? thumbnail = await WicImage.ThumbnailAsync(path, 180);

        Assert.Equal(new Size(30, 20), thumbnail!.Size);
    }

    [Fact]
    public async Task Files_that_are_not_pictures_or_are_missing_give_null()
    {
        using var dir = new TempFolder();
        string text = dir.Write("x.jpg", "not an image");

        Assert.Null(await WicImage.ReadGrayAsync(text, ImageHash.GridSize));
        Assert.Null(await WicImage.ThumbnailAsync(text, 180));
        Assert.Null(await WicImage.ReadGrayAsync(dir.Combine("missing.jpg"), ImageHash.GridSize));
    }

    [Fact]
    public async Task A_cancelled_read_throws_instead_of_returning_null()
    {
        using var dir = new TempFolder();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => WicImage.ReadGrayAsync(TurnedJpeg(dir), ImageHash.GridSize, cancellation.Token));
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
    public void A_copy_in_a_reviewed_folder_is_listed_but_never_moved()
    {
        ulong[] hashes = [.. Enumerable.Repeat(0xF0F0F0F0F0F0F0F0UL, 8)];
        var big = new ImageEntry(Path.Combine("2023-01-15", "IMG_1.jpg"), 4_000_000, 4000, 3000, hashes);
        var small = new ImageEntry(Path.Combine("2023-01-15 Birthday", "IMG-20230115-WA0001.jpg"), 200_000, 1600, 1200, hashes);

        SimilarMatch match = Assert.Single(SimilarityRules.FindCopies([big, small]));
        Assert.True(SimilarCandidate.From(match).IsReviewedCopy);
    }

    [Fact]
    public void A_reviewed_copy_still_serves_as_keeper_for_the_others()
    {
        ulong[] hashes = [.. Enumerable.Repeat(0xF0F0F0F0F0F0F0F0UL, 8)];
        var big = new ImageEntry(Path.Combine("2023-01-15", "IMG_1.jpg"), 4_000_000, 4000, 3000, hashes);
        var reviewed = new ImageEntry(Path.Combine("2023-01-15 Birthday", "IMG-20230115-WA0001.jpg"), 800_000, 2000, 1500, hashes);
        var tiny = new ImageEntry(Path.Combine("2023-01-15", "IMG-20230115-WA0002.jpg"), 100_000, 1000, 750, hashes);

        List<SimilarMatch> matches = SimilarityRules.FindCopies([big, reviewed, tiny]);

        Assert.Equal(2, matches.Count);
        Assert.Contains(matches, m => m.Copy.Path == tiny.Path);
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

    [Fact]
    public void MoveCopies_moves_a_reviewed_folder_copy_the_person_ticked()
    {
        using var dir = new TempFolder();
        string keeper = dir.Write("2023-01-16 Beach/VID_1.mp4", "big");
        string copy = dir.Write("2023-01-16 Beach/VID-20230116-WA0001.mp4", "small");

        (int moved, int failed) = SimilarFinder.MoveCopies(dir.Path,
            [new SimilarCandidate(keeper, copy, 2, 3, 5, 1920, 1080, 640, 360, IsVideo: true) { MoveReviewed = true }], null);

        Assert.Equal((1, 0), (moved, failed));
        Assert.True(File.Exists(keeper));
        Assert.True(File.Exists(dir.Combine(SimilarFinder.SimilarFolder, "VID-20230116-WA0001.mp4")));
    }

    [Fact]
    public void MoveCopies_moves_nothing_when_the_log_cannot_be_written()
    {
        using var dir = new TempFolder();
        string keeper = dir.Write("2023-01-15/IMG_1.jpg", "big");
        string copy = dir.Write("2023-01-15/IMG-20230115-WA0001.jpg", "small");
        dir.Write(SimilarFinder.LogFileName, "kept;copy\r\n");

        // As Excel does with a file it has open.
        using (new FileStream(dir.Combine(SimilarFinder.LogFileName), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            IOException error = Assert.Throws<IOException>(() => SimilarFinder.MoveCopies(dir.Path,
                [new SimilarCandidate(keeper, copy, 2, 3, 5, 4000, 3000, 1600, 1200, IsVideo: false)], null));
            Assert.Contains("Nothing was moved", error.Message);
        }

        Assert.True(File.Exists(copy));
        Assert.False(Directory.Exists(dir.Combine(SimilarFinder.SimilarFolder)));
    }

    [Fact]
    public void MoveCopies_reports_which_files_it_moved_and_logs_each_one()
    {
        using var dir = new TempFolder();
        string keeper = dir.Write("2023-01-15/IMG_1.jpg", "big");
        string copy = dir.Write("2023-01-15/IMG-20230115-WA0001.jpg", "small");
        string missing = dir.Combine("2023-01-15/gone.jpg");
        var moving = new SimilarCandidate(keeper, copy, 2, 3, 5, 4000, 3000, 1600, 1200, IsVideo: false);
        List<SimilarCandidate> moved = [];

        (int count, int failed) = SimilarFinder.MoveCopies(dir.Path,
            [moving, moving with { CopyPath = missing }], null, movedFiles: moved);

        Assert.Equal((1, 1), (count, failed));
        Assert.Equal([moving], moved);
        string[] log = File.ReadAllLines(dir.Combine(SimilarFinder.LogFileName));
        Assert.Equal(2, log.Length); // header and one row
        Assert.EndsWith(dir.Combine(SimilarFinder.SimilarFolder, "IMG-20230115-WA0001.jpg"), log[1]);
    }

    [Fact]
    public void MoveCopies_leaves_a_locked_copy_where_it_is()
    {
        using var dir = new TempFolder();
        string keeper = dir.Write("2023-01-15/IMG_1.jpg", "big");
        string copy = dir.Write("2023-01-15/IMG-20230115-WA0001.jpg", "small");

        (int, int) result;
        using (new FileStream(copy, FileMode.Open, FileAccess.Read, FileShare.None)) // open in a viewer
        {
            result = SimilarFinder.MoveCopies(dir.Path, [new SimilarCandidate(keeper, copy, 2, 3, 5, 4000, 3000, 1600, 1200, IsVideo: false)], null);
        }

        Assert.Equal((0, 1), result);
        Assert.True(File.Exists(copy));
        Assert.False(File.Exists(dir.Combine(SimilarFinder.SimilarFolder, "IMG-20230115-WA0001.jpg")));
    }

    [Fact]
    public void MoveCopies_moves_a_copy_back_when_its_log_row_cannot_be_written()
    {
        using var dir = new TempFolder();
        string keeper = dir.Write("2023-01-15/IMG_1.jpg", "big");
        string copy = dir.Write("2023-01-15/IMG-20230115-WA0001.jpg", "small");

        IOException error = Assert.Throws<IOException>(() => SimilarFinder.MoveCopies(dir.Path,
            [new SimilarCandidate(keeper, copy, 2, 3, 5, 4000, 3000, 1600, 1200, IsVideo: false)], null,
            openLog: _ => new StreamWriter(new FailingStream())));

        Assert.Contains("was left where it was", error.Message);
        Assert.Equal("small", File.ReadAllText(copy));
        Assert.False(File.Exists(dir.Combine(SimilarFinder.SimilarFolder, "IMG-20230115-WA0001.jpg")));
    }

    [Fact]
    public void A_row_that_failed_once_is_not_written_later_for_a_copy_that_was_moved_back()
    {
        using var dir = new TempFolder();
        string keeper = dir.Write("2023-01-15/IMG_1.jpg", "big");
        string copy = dir.Write("2023-01-15/IMG-20230115-WA0001.jpg", "small");
        var log = new FailingStream(failures: 1); // a lock that passes right away

        Assert.Throws<IOException>(() => SimilarFinder.MoveCopies(dir.Path,
            [new SimilarCandidate(keeper, copy, 2, 3, 5, 4000, 3000, 1600, 1200, IsVideo: false)], null,
            openLog: _ => new StreamWriter(log)));

        Assert.True(File.Exists(copy));
        Assert.DoesNotContain("IMG-20230115-WA0001", log.Text);
    }

    [Fact]
    public void MoveCopies_says_where_a_copy_is_when_it_cannot_be_moved_back_either()
    {
        using var dir = new TempFolder();
        string keeper = dir.Write("2023-01-15/IMG_1.jpg", "big");
        string copy = dir.Write("2023-01-15/IMG-20230115-WA0001.jpg", "small");
        string moved = dir.Combine(SimilarFinder.SimilarFolder, "IMG-20230115-WA0001.jpg");
        // Something takes the copy's old name before it can go back.
        var log = new FailingStream(onFail: () => File.WriteAllText(copy, "a new file"));

        IOException error = Assert.Throws<IOException>(() => SimilarFinder.MoveCopies(dir.Path,
            [new SimilarCandidate(keeper, copy, 2, 3, 5, 4000, 3000, 1600, 1200, IsVideo: false)], null,
            openLog: _ => new StreamWriter(log)));

        Assert.Contains($"it is at {moved}", error.Message);
        Assert.Equal("small", File.ReadAllText(moved)); // nothing lost
        Assert.Equal("a new file", File.ReadAllText(copy)); // nothing overwritten
    }

    [Fact]
    public void MoveCopies_closes_its_log_when_cancelled()
    {
        using var dir = new TempFolder();
        string keeper = dir.Write("2023-01-15/IMG_1.jpg", "big");
        var first = new SimilarCandidate(keeper, dir.Write("2023-01-15/IMG-20230115-WA0001.jpg", "small"), 2, 3, 5, 4000, 3000, 1600, 1200, IsVideo: false);
        var second = first with { CopyPath = dir.Write("2023-01-15/IMG-20230115-WA0002.jpg", "small") };
        using var cancellation = new CancellationTokenSource();

        Assert.Throws<OperationCanceledException>(() => SimilarFinder.MoveCopies(dir.Path, [first, second],
            new SyncProgress(_ => cancellation.Cancel()), cancellation.Token));

        Assert.True(File.Exists(second.CopyPath));
        using var log = new FileStream(dir.Combine(SimilarFinder.LogFileName), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.Equal(2, new StreamReader(log).ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);
    }

    private sealed class SyncProgress(Action<string> report) : IProgress<string>
    {
        public void Report(string value) => report(value);
    }

    [Fact]
    public void MoveCopies_with_nothing_to_move_does_not_create_the_log()
    {
        using var dir = new TempFolder();

        Assert.Equal((0, 0), SimilarFinder.MoveCopies(dir.Path, [], null));
        Assert.False(File.Exists(dir.Combine(SimilarFinder.LogFileName)));
    }

    [Fact]
    public void MoveCopies_leaves_a_copy_alone_when_its_keeper_is_gone()
    {
        using var dir = new TempFolder();
        string copy = dir.Write("2023-01-15/IMG-20230115-WA0001.jpg", "small");

        (int moved, int failed) = SimilarFinder.MoveCopies(dir.Path,
            [new SimilarCandidate(dir.Combine("2023-01-15/IMG_1.jpg"), copy, 2, 3, 5, 4000, 3000, 1600, 1200, IsVideo: false)], null);

        Assert.Equal((0, 1), (moved, failed));
        Assert.True(File.Exists(copy));
        Assert.False(File.Exists(dir.Combine(SimilarFinder.LogFileName)));
    }
}
