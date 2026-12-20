using System.Numerics;

namespace PictureDirectory;

/// <summary>Perceptual hashes of a few frames of a video, built from tiny gray frames that ffmpeg extracts.</summary>
internal static class VideoFingerprint
{
    /// <summary>Side of the square gray frame ffmpeg is asked for: the same grid photos are hashed on.</summary>
    public const int FrameSide = ImageHash.GridSize;

    /// <summary>Where in the video (share of its length) the frames are taken.</summary>
    public static readonly double[] FramePositions = [0.15, 0.5, 0.85];

    public const int Orientations = ImageHash.Orientations;

    /// <summary>Eight dHashes of a gray frame, as for photos (see <see cref="ImageHash.Hashes"/>).</summary>
    public static ulong[] Hashes(byte[] gray) => ImageHash.Hashes(gray);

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
}
