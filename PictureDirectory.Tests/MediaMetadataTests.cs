namespace PictureDirectory.Tests;

public class MediaMetadataTests
{
    [Fact]
    public void Reads_size_camera_and_date_from_a_jpeg()
    {
        using var dir = new TempFolder();
        string path = dir.WriteJpeg("a.jpg", 4032, 3024, make: "Canon", model: "EOS R5", dateTimeOriginal: "2021:07:15 10:20:30");

        MediaMetadata metadata = MediaMetadata.Read(path);

        Assert.Equal(4032, metadata.Width);
        Assert.Equal(3024, metadata.Height);
        Assert.Equal(4032, metadata.LongestSide);
        Assert.Equal("Canon", metadata.CameraMake);
        Assert.Equal("EOS R5", metadata.CameraModel);
        Assert.Equal(new DateTime(2021, 7, 15), metadata.DateTaken);
        Assert.True(metadata.HasCameraInfo);
    }

    [Fact]
    public void A_jpeg_without_exif_has_a_size_but_no_camera_or_date()
    {
        using var dir = new TempFolder();
        MediaMetadata metadata = MediaMetadata.Read(dir.WriteJpeg("plain.jpg", 800, 600));

        Assert.Equal((800, 600), (metadata.Width, metadata.Height));
        Assert.Null(metadata.DateTaken);
        Assert.False(metadata.HasCameraInfo);
    }

    [Fact]
    public void Only_a_model_still_counts_as_camera_info()
    {
        using var dir = new TempFolder();
        MediaMetadata metadata = MediaMetadata.Read(dir.WriteJpeg("m.jpg", 100, 100, model: "Pixel 8"));

        Assert.Null(metadata.CameraMake);
        Assert.True(metadata.HasCameraInfo);
    }

    [Fact]
    public void An_unparseable_exif_date_is_ignored()
    {
        using var dir = new TempFolder();
        MediaMetadata metadata = MediaMetadata.Read(dir.WriteJpeg("bad.jpg", 100, 100, make: "Canon", dateTimeOriginal: "0000:00:00 00:00:00"));

        Assert.Null(metadata.DateTaken);
    }

    [Fact]
    public void Unreadable_files_give_empty_metadata()
    {
        using var dir = new TempFolder();

        Assert.Same(MediaMetadata.Empty, MediaMetadata.Read(dir.Combine("missing.jpg")));
        Assert.Same(MediaMetadata.Empty, MediaMetadata.Read(dir.Write("garbage.jpg", "not an image at all")));
    }

    [Theory]
    [InlineData(null, null, false)]
    [InlineData("", "  ", false)]
    [InlineData("Apple", null, true)]
    [InlineData(null, "iPhone 15", true)]
    public void HasCameraInfo_needs_a_non_blank_make_or_model(string? make, string? model, bool expected) =>
        Assert.Equal(expected, new MediaMetadata(null, make, model, 1, 1).HasCameraInfo);
}
