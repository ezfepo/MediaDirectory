namespace PictureDirectory.Tests;

public class SuspicionRulesTests
{
    private static MediaMetadata Camera(int w, int h) => new(null, "Canon", "EOS", w, h);

    private static MediaMetadata NoExif(int w, int h) => new(null, null, null, w, h);

    private static string[] Texts(IEnumerable<SuspicionReason> reasons) => reasons.Select(r => r.Text).ToArray();

    [Theory]
    [InlineData("cat.webp")]
    [InlineData("loop.GIF")]
    public void Sticker_formats_are_flagged_as_strong_signals(string name)
    {
        var reasons = SuspicionRules.GetReasons(name, isVideo: false, Camera(4000, 3000));

        SuspicionReason reason = Assert.Single(reasons);
        Assert.StartsWith("sticker/animation format", reason.Text);
        Assert.False(reason.WeakSignal);
    }

    [Theory]
    [InlineData("Screenshot_2024.png")]
    [InlineData("my screen shot.png")]
    [InlineData("Captura de pantalla 2024.png")]
    [InlineData("ScreenRecord_1.mp4")]
    [InlineData("pantalla.jpg")]
    public void Screenshot_names_are_flagged(string name) =>
        Assert.Contains("screenshot", Texts(SuspicionRules.GetReasons(name, false, Camera(4000, 3000))));

    [Fact]
    public void A_camera_photo_with_a_normal_name_has_no_reasons() =>
        Assert.Empty(SuspicionRules.GetReasons("IMG_1234.jpg", false, Camera(4032, 3024)));

    [Fact]
    public void No_exif_and_low_resolution_are_reported_together_as_weak_signals()
    {
        var reasons = SuspicionRules.GetReasons("download.jpg", false, NoExif(640, 480));

        Assert.Equal(["no camera data (EXIF)", "low resolution (640x480)"], Texts(reasons));
        Assert.All(reasons, r => Assert.True(r.WeakSignal));
    }

    [Theory]
    [InlineData("IMG-20230115-WA0001.jpg")]
    [InlineData("VID-20230115-WA0002.jpg")]
    [InlineData("photo-WA12.jpg")]
    [InlineData("img-lowercase.jpg")]
    public void A_whatsapp_name_is_neutral(string name) =>
        Assert.Empty(SuspicionRules.GetReasons(name, false, NoExif(640, 480)));

    [Fact]
    public void Videos_never_get_the_weak_signals() =>
        Assert.Empty(SuspicionRules.GetReasons("clip.mp4", isVideo: true, NoExif(640, 480)));

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1000, 800)]
    [InlineData(3000, 2000)]
    public void Weak_signals_need_a_known_size_below_the_threshold(int w, int h) =>
        Assert.Empty(SuspicionRules.GetReasons("a.jpg", false, NoExif(w, h)));

    [Fact]
    public void The_low_resolution_limit_is_exclusive()
    {
        Assert.Empty(SuspicionRules.GetReasons("a.jpg", false, NoExif(SuspicionRules.LowResolutionLongestSide, 10)));
        Assert.NotEmpty(SuspicionRules.GetReasons("a.jpg", false, NoExif(SuspicionRules.LowResolutionLongestSide - 1, 10)));
    }

    [Theory]
    [InlineData(1080, 2400, true)] // common Android screen
    [InlineData(2400, 1080, true)] // same, landscape
    [InlineData(1170, 2532, true)] // iPhone
    [InlineData(500, 1200, true)] // very elongated
    [InlineData(4032, 3024, false)] // camera shape
    [InlineData(3000, 4000, false)]
    [InlineData(1080, 2100, false)] // almost, but neither the ratio nor a known size
    public void Screenshot_shapes(int w, int h, bool expected) =>
        Assert.Equal(expected, SuspicionRules.LooksLikeScreenshot(NoExif(w, h)));

    [Fact]
    public void Camera_info_or_unknown_size_is_never_a_screenshot_shape()
    {
        Assert.False(SuspicionRules.LooksLikeScreenshot(Camera(1080, 2400)));
        Assert.False(SuspicionRules.LooksLikeScreenshot(NoExif(0, 0)));
        Assert.False(SuspicionRules.LooksLikeScreenshot(NoExif(-1, 2400)));
    }

    [Fact]
    public void IsPortrait_means_taller_than_wide()
    {
        Assert.True(SuspicionRules.IsPortrait(NoExif(100, 200)));
        Assert.False(SuspicionRules.IsPortrait(NoExif(200, 100)));
        Assert.False(SuspicionRules.IsPortrait(NoExif(100, 100)));
    }
}
