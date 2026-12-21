namespace MediaDirectory.Tests;

/// <summary>What the sort does with the classifier's findings, without the WinRT classifier itself.</summary>
public class ClassifierRulesTests
{
    private static readonly MediaMetadata Camera = new(null, "Canon", "EOS", 4000, 3000);
    private static readonly MediaMetadata Download = new(null, null, null, 1600, 1200);
    private static readonly MediaMetadata LandscapeScreen = new(null, null, null, 2400, 1080);
    private static readonly MediaMetadata PortraitScreen = new(null, null, null, 1080, 2400);

    private static MediaMetadata Of(string name) => name switch
    {
        "camera" => Camera,
        "download" => Download,
        "landscape screen" => LandscapeScreen,
        _ => PortraitScreen,
    };

    [Theory]
    [InlineData(0, 80, "download", "classifier: 0 face(s), 80 text characters")]
    [InlineData(0, 80, "camera", null)] // signs in a camera photo never send it out
    [InlineData(2, 300, "download", "classifier: 2 face(s), 300 text characters")]
    [InlineData(2, 100, "download", null)] // with faces it takes much more text
    [InlineData(0, 0, "landscape screen", "screenshot shape (2400x1080); 0 face(s), 0 text characters")]
    [InlineData(0, 0, "portrait screen", null)] // portrait screen shapes go to review instead
    [InlineData(1, 0, "landscape screen", null)]
    [InlineData(0, 30, "download", null)] // the grey zone goes to review, not out
    public void ClassifiedReason_sends_only_memes_flyers_and_landscape_screens_out(int faces, int text, string metadata, string? expected) =>
        Assert.Equal(expected, MediaOrganizer.ClassifiedReason(new ClassifierResult(faces, text), Of(metadata)));

    [Fact]
    public void A_picture_the_classifier_could_not_read_stays_in_the_sort()
    {
        Assert.Null(MediaOrganizer.ClassifiedReason(null, LandscapeScreen));
    }

    private static List<SuspicionReason> Reasons() => [new("no EXIF", WeakSignal: true), new("sticker", WeakSignal: false)];

    [Fact]
    public void Faces_remove_the_weak_review_reasons()
    {
        List<SuspicionReason> reasons = Reasons();

        MediaOrganizer.AdjustForClassifier(reasons, new ClassifierResult(1, 0), Download);

        Assert.Equal(["sticker"], reasons.Select(r => r.Text));
    }

    [Fact]
    public void Without_the_classifier_the_reasons_stay_as_they_are()
    {
        List<SuspicionReason> reasons = Reasons();

        MediaOrganizer.AdjustForClassifier(reasons, null, PortraitScreen);

        Assert.Equal(["no EXIF", "sticker"], reasons.Select(r => r.Text));
    }

    [Fact]
    public void A_faceless_portrait_screen_shape_is_a_review_reason()
    {
        List<SuspicionReason> reasons = [];

        MediaOrganizer.AdjustForClassifier(reasons, new ClassifierResult(0, 0), PortraitScreen);

        SuspicionReason reason = Assert.Single(reasons);
        Assert.Equal(("portrait screenshot shape (1080x2400)", false), (reason.Text, reason.WeakSignal));
    }

    [Theory]
    [InlineData(0, 30, "download", "some text and no faces (30 characters)")]
    [InlineData(0, 30, "camera", null)]
    [InlineData(0, 19, "download", null)]
    [InlineData(1, 30, "download", null)]
    public void Some_text_without_faces_or_camera_exif_is_a_review_reason(int faces, int text, string metadata, string? expected)
    {
        List<SuspicionReason> reasons = [];

        MediaOrganizer.AdjustForClassifier(reasons, new ClassifierResult(faces, text), Of(metadata));

        Assert.Equal(expected, reasons.SingleOrDefault()?.Text);
    }
}
