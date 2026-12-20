namespace PictureDirectory;

/// <summary>
/// Perceptual "difference hash" (dHash) of a picture: 64 bits that survive resizing and recompression.
/// Photos and video frames are hashed the same way, from a <see cref="GridSize"/>-square gray version.
/// </summary>
internal static class ImageHash
{
    /// <summary>Side of the square gray picture that is hashed (a multiple of both 9 and 8).</summary>
    public const int GridSize = 72;

    /// <summary>The eight ways a picture can be turned: 4 rotations, each with and without a mirror.</summary>
    public const int Orientations = 8;

    /// <summary>
    /// Version of the hash. Stored in the caches, so hashes made by an older version are computed again
    /// instead of being compared with new ones.
    /// </summary>
    public const int Version = 3;

    /// <summary>
    /// Below this contrast (gray levels between the lightest and darkest of the 9 x 8 cells) a picture is "flat":
    /// a pocket shot, a blank page, a black screen. Its hash is (almost) all zeros, so every flat picture would look
    /// like every other one; flat pictures are therefore never treated as copies.
    /// </summary>
    public const double FlatContrast = 10;

    /// <summary>
    /// Returns the displayed dimensions (EXIF rotation applied) and eight hashes: the picture as shown, then
    /// the hash it would have rotated and/or mirrored. Comparing against all eight finds copies that were
    /// turned (WhatsApp often bakes the rotation into the pixels). Null when the file cannot be decoded.
    /// </summary>
    public static (ulong[] Hashes, int Width, int Height, double Contrast)? Compute(string path) => ComputeAsync(path).GetAwaiter().GetResult();

    /// <inheritdoc cref="Compute"/>
    public static async Task<(ulong[] Hashes, int Width, int Height, double Contrast)?> ComputeAsync(string path, CancellationToken token = default)
    {
        // The hash stretches the picture to a fixed grid whatever its shape, so turning the stretched
        // square is the same as stretching the turned picture.
        (byte[] Gray, int Width, int Height)? image = await WicImage.ReadGrayAsync(path, GridSize, token).ConfigureAwait(false);
        return image is { } i ? (Hashes(i.Gray), i.Width, i.Height, Contrast(i.Gray)) : null;
    }

    /// <summary>
    /// Eight dHashes of a <see cref="GridSize"/> x <see cref="GridSize"/> gray picture: as it is, rotated by 90, 180
    /// and 270 degrees, and the same four mirrored.
    /// </summary>
    public static ulong[] Hashes(byte[] gray)
    {
        if (gray.Length != GridSize * GridSize)
        {
            throw new ArgumentException("Unexpected picture size.", nameof(gray));
        }

        var result = new ulong[Orientations];
        byte[] current = gray;
        for (int turn = 0; turn < 4; turn++)
        {
            result[turn] = DifferenceHash(current);
            result[turn + 4] = DifferenceHash(Mirror(current));
            current = Rotate(current);
        }

        return result;
    }

    private static byte[] Rotate(byte[] source)
    {
        var rotated = new byte[source.Length];
        for (int y = 0; y < GridSize; y++)
        {
            for (int x = 0; x < GridSize; x++)
            {
                rotated[y * GridSize + x] = source[(GridSize - 1 - x) * GridSize + y];
            }
        }

        return rotated;
    }

    private static byte[] Mirror(byte[] source)
    {
        var mirrored = new byte[source.Length];
        for (int y = 0; y < GridSize; y++)
        {
            for (int x = 0; x < GridSize; x++)
            {
                mirrored[y * GridSize + x] = source[y * GridSize + (GridSize - 1 - x)];
            }
        }

        return mirrored;
    }

    /// <summary>Gray levels between the lightest and the darkest cell of the grid the hash is made from (see <see cref="FlatContrast"/>).</summary>
    public static double Contrast(byte[] gray)
    {
        double[,] cells = Cells(gray);
        double min = double.MaxValue;
        double max = double.MinValue;
        foreach (double cell in cells)
        {
            min = Math.Min(min, cell);
            max = Math.Max(max, cell);
        }

        return max - min;
    }

    // Compares each cell of the 9 x 8 grid with its right neighbour.
    private static ulong DifferenceHash(byte[] picture)
    {
        double[,] cells = Cells(picture);
        ulong hash = 0;
        for (int y = 0; y < 8; y++)
        {
            for (int x = 0; x < 8; x++)
            {
                hash <<= 1;
                if (cells[y, x] < cells[y, x + 1])
                {
                    hash |= 1;
                }
            }
        }

        return hash;
    }

    // Averages the picture down to a 9 x 8 grid (8 x 9 pixel blocks).
    private static double[,] Cells(byte[] picture)
    {
        const int cellWidth = GridSize / 9;
        const int cellHeight = GridSize / 8;
        var cells = new double[8, 9];
        for (int cy = 0; cy < 8; cy++)
        {
            for (int cx = 0; cx < 9; cx++)
            {
                int sum = 0;
                for (int y = 0; y < cellHeight; y++)
                {
                    for (int x = 0; x < cellWidth; x++)
                    {
                        sum += picture[(cy * cellHeight + y) * GridSize + cx * cellWidth + x];
                    }
                }

                cells[cy, cx] = (double)sum / (cellWidth * cellHeight);
            }
        }

        return cells;
    }
}
