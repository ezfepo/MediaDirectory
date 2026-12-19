using System.Numerics;

namespace PictureDirectory;

/// <summary>Perceptual hashes of a few frames of a video, built from tiny gray frames that ffmpeg extracts.</summary>
internal static class VideoFingerprint
{
    /// <summary>Side of the square gray frame ffmpeg is asked for (a multiple of both 9 and 8).</summary>
    public const int FrameSide = 72;

    /// <summary>Where in the video (share of its length) the frames are taken.</summary>
    public static readonly double[] FramePositions = [0.15, 0.5, 0.85];

    public const int Orientations = 8;

    /// <summary>
    /// Eight dHashes of a <see cref="FrameSide"/> x <see cref="FrameSide"/> gray frame: as it is, rotated by 90, 180 and 270
    /// degrees, and the same four mirrored. Same idea as <see cref="ImageHash"/>.
    /// </summary>
    public static ulong[] Hashes(byte[] gray)
    {
        if (gray.Length != FrameSide * FrameSide)
        {
            throw new ArgumentException("Unexpected frame size.", nameof(gray));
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

    /// <summary>Smallest distance between two videos' frames over the eight orientations (the same one for every frame).</summary>
    public static int Distance(ulong[][] a, ulong[][] b)
    {
        int best = int.MaxValue;
        for (int k = 0; k < Orientations; k++)
        {
            int worst = 0;
            for (int f = 0; f < Math.Min(a.Length, b.Length); f++)
            {
                worst = Math.Max(worst, BitOperations.PopCount(a[f][0] ^ b[f][k]));
            }

            best = Math.Min(best, worst);
        }

        return best;
    }

    private static byte[] Rotate(byte[] source)
    {
        var rotated = new byte[source.Length];
        for (int y = 0; y < FrameSide; y++)
        {
            for (int x = 0; x < FrameSide; x++)
            {
                rotated[y * FrameSide + x] = source[(FrameSide - 1 - x) * FrameSide + y];
            }
        }

        return rotated;
    }

    private static byte[] Mirror(byte[] source)
    {
        var mirrored = new byte[source.Length];
        for (int y = 0; y < FrameSide; y++)
        {
            for (int x = 0; x < FrameSide; x++)
            {
                mirrored[y * FrameSide + x] = source[y * FrameSide + (FrameSide - 1 - x)];
            }
        }

        return mirrored;
    }

    // Averages the frame down to a 9 x 8 grid (8 x 9 pixel blocks) and compares each cell with its right neighbour.
    private static ulong DifferenceHash(byte[] frame)
    {
        const int cellWidth = FrameSide / 9;
        const int cellHeight = FrameSide / 8;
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
                        sum += frame[(cy * cellHeight + y) * FrameSide + cx * cellWidth + x];
                    }
                }

                cells[cy, cx] = (double)sum / (cellWidth * cellHeight);
            }
        }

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
}
