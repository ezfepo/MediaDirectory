using System.Text;

namespace MediaDirectory.Tests;

/// <summary>A throwaway folder that is deleted when the test is done.</summary>
public sealed class TempFolder : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "pd-tests-" + Guid.NewGuid().ToString("N"));

    public TempFolder() => Directory.CreateDirectory(Path);

    public string Combine(params string[] parts) =>
        System.IO.Path.GetFullPath(System.IO.Path.Combine([Path, .. parts.Select(p => p.Replace('/', System.IO.Path.DirectorySeparatorChar))]));

    /// <summary>Writes a file (creating folders as needed) and returns its full path.</summary>
    public string Write(string relativePath, byte[] content)
    {
        string full = Combine(relativePath);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
        File.WriteAllBytes(full, content);
        return full;
    }

    public string Write(string relativePath, string content) => Write(relativePath, Encoding.UTF8.GetBytes(content));

    /// <summary>Writes a JPEG with the given size and optional camera / date EXIF.</summary>
    public string WriteJpeg(string relativePath, int width, int height, string? make = null,
        string? model = null, string? dateTimeOriginal = null, string? salt = null) =>
        Write(relativePath, TestImages.Jpeg(width, height, make, model, dateTimeOriginal, salt));

    /// <summary>Sets creation, access and write times to one value.</summary>
    public static void SetAllTimes(string path, DateTime value)
    {
        File.SetCreationTime(path, value);
        File.SetLastWriteTime(path, value);
        File.SetLastAccessTime(path, value);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}

/// <summary>Builds tiny but valid-enough JPEGs (no pixel data) so MetadataExtractor can read them.</summary>
public static class TestImages
{
    public static byte[] Jpeg(int width, int height, string? make = null, string? model = null,
        string? dateTimeOriginal = null, string? salt = null)
    {
        using var ms = new MemoryStream();
        ms.Write([0xFF, 0xD8]);

        if (make is not null || model is not null || dateTimeOriginal is not null)
        {
            byte[] tiff = Tiff(make, model, dateTimeOriginal);
            byte[] exif = [.. "Exif\0\0"u8, .. tiff];
            ms.Write([0xFF, 0xE1]);
            ms.Write(BigEndian((ushort)(exif.Length + 2)));
            ms.Write(exif);
        }

        // SOF0: 8-bit, one component.
        ms.Write([0xFF, 0xC0, 0x00, 0x0B, 0x08]);
        ms.Write(BigEndian((ushort)height));
        ms.Write(BigEndian((ushort)width));
        ms.Write([0x01, 0x01, 0x11, 0x00]);

        // A comment keeps otherwise identical images from being byte-identical when a test needs it.
        if (salt is not null)
        {
            byte[] text = Encoding.ASCII.GetBytes(salt);
            ms.Write([0xFF, 0xFE]);
            ms.Write(BigEndian((ushort)(text.Length + 2)));
            ms.Write(text);
        }

        ms.Write([0xFF, 0xD9]);
        return ms.ToArray();
    }

    private static byte[] BigEndian(ushort value) => [(byte)(value >> 8), (byte)value];

    // Little-endian TIFF: IFD0 {Make, Model, ExifIFD pointer} and an Exif IFD {DateTimeOriginal}.
    private static byte[] Tiff(string? make, string? model, string? dateTimeOriginal)
    {
        byte[]? makeBytes = make is null ? null : Ascii(make);
        byte[]? modelBytes = model is null ? null : Ascii(model);
        byte[]? dateBytes = dateTimeOriginal is null ? null : Ascii(dateTimeOriginal);

        int entries = (makeBytes is null ? 0 : 1) + (modelBytes is null ? 0 : 1) + (dateBytes is null ? 0 : 1);
        int cursor = 8 + 2 + entries * 12 + 4;
        int makeOffset = Take(ref cursor, makeBytes);
        int modelOffset = Take(ref cursor, modelBytes);
        int exifIfdOffset = cursor;
        if (dateBytes is not null)
        {
            cursor += 2 + 12 + 4;
        }

        int dateOffset = Take(ref cursor, dateBytes);

        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write("II"u8);
        w.Write((ushort)42);
        w.Write(8);

        w.Write((ushort)entries);
        if (makeBytes is not null)
        {
            Entry(w, 0x010F, 2, makeBytes.Length, makeOffset);
        }

        if (modelBytes is not null)
        {
            Entry(w, 0x0110, 2, modelBytes.Length, modelOffset);
        }

        if (dateBytes is not null)
        {
            Entry(w, 0x8769, 4, 1, exifIfdOffset);
        }

        w.Write(0);
        if (makeBytes is not null)
        {
            w.Write(makeBytes);
        }

        if (modelBytes is not null)
        {
            w.Write(modelBytes);
        }

        if (dateBytes is not null)
        {
            w.Write((ushort)1);
            Entry(w, 0x9003, 2, dateBytes.Length, dateOffset);
            w.Write(0);
            w.Write(dateBytes);
        }

        return ms.ToArray();
    }

    private static byte[] Ascii(string text)
    {
        byte[] bytes = Encoding.ASCII.GetBytes(text + "\0");
        return bytes.Length % 2 == 0 ? bytes : [.. bytes, 0];
    }

    private static int Take(ref int cursor, byte[]? bytes)
    {
        int offset = cursor;
        cursor += bytes?.Length ?? 0;
        return offset;
    }

    private static void Entry(BinaryWriter w, ushort tag, ushort type, int count, int value)
    {
        w.Write(tag);
        w.Write(type);
        w.Write(count);
        w.Write(value);
    }
}

/// <summary>
/// A log whose writes fail, as on a full disk or a pulled USB drive: the writes after the first <paramref name="goodWrites"/>
/// fail, <paramref name="failures"/> times (then they work again, as after a passing lock); <paramref name="onFail"/> runs first.
/// </summary>
public sealed class FailingStream(int goodWrites = 0, int failures = int.MaxValue, Action? onFail = null) : MemoryStream
{
    private int _writes;
    private int _failed;

    /// <summary>What was written, readable after the stream was closed.</summary>
    public string Text => System.Text.Encoding.UTF8.GetString(ToArray());

    public override void Write(byte[] buffer, int offset, int count)
    {
        Check();
        base.Write(buffer, offset, count);
    }

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        Check();
        base.Write(buffer);
    }

    private void Check()
    {
        if (_writes++ < goodWrites || _failed >= failures)
        {
            return;
        }

        _failed++;
        onFail?.Invoke();
        throw new IOException("the disk is full");
    }
}
