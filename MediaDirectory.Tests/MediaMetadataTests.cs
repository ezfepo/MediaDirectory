namespace MediaDirectory.Tests;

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

    private static byte[] Png(int width, int height)
    {
        static byte[] Chunk(string type, byte[] data)
        {
            byte[] body = [.. System.Text.Encoding.ASCII.GetBytes(type), .. data];
            uint crc = 0xFFFFFFFF;
            foreach (byte b in body)
            {
                crc ^= b;
                for (int i = 0; i < 8; i++)
                {
                    crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320 : crc >> 1;
                }
            }

            return [.. Be((uint)data.Length), .. body, .. Be(~crc)];
        }

        static byte[] Be(uint v) => [(byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v];

        byte[] header = [.. Be((uint)width), .. Be((uint)height), 8, 2, 0, 0, 0];
        return [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, .. Chunk("IHDR", header), .. Chunk("IEND", [])];
    }

    [Fact]
    public void A_png_has_a_size_but_no_camera_or_date()
    {
        using var dir = new TempFolder();

        MediaMetadata metadata = MediaMetadata.Read(dir.Write("s.png", Png(1080, 2400)));

        Assert.Equal((1080, 2400), (metadata.Width, metadata.Height));
        Assert.False(metadata.HasCameraInfo);
    }

    [Fact]
    public void A_file_that_is_not_an_image_reads_as_empty()
    {
        using var dir = new TempFolder();

        MediaMetadata metadata = MediaMetadata.Read(dir.Write("a.jpg", "this is not a jpeg"));

        Assert.Equal((0, 0), (metadata.Width, metadata.Height));
        Assert.Null(metadata.DateTaken);
    }

    [Fact]
    public void Dimensions_come_from_the_exif_sub_ifd_when_the_file_has_no_other_size()
    {
        using var dir = new TempFolder();
        using var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms, System.Text.Encoding.ASCII, leaveOpen: true))
        {
            // Little-endian TIFF: IFD0 points to an Exif IFD holding only ExifImageWidth/Height (as in some raw files).
            w.Write("II"u8);
            w.Write((ushort)42);
            w.Write(8);
            w.Write((ushort)1);
            Entry(w, 0x8769, 4, 1, 26);
            w.Write(0);
            w.Write((ushort)2);
            Entry(w, 0xA002, 4, 1, 640);
            Entry(w, 0xA003, 4, 1, 480);
            w.Write(0);
        }

        string path = dir.Write("scan.tif", ms.ToArray());

        MediaMetadata metadata = MediaMetadata.Read(path);

        Assert.Equal((640, 480), (metadata.Width, metadata.Height));
    }

    private static void Entry(BinaryWriter w, ushort tag, ushort type, int count, int value)
    {
        w.Write(tag);
        w.Write(type);
        w.Write(count);
        w.Write(value);
    }
}
