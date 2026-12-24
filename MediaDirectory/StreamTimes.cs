using System.Globalization;

namespace MediaDirectory;

/// <summary>
/// When each picture and each piece of the first sound track of a video is shown, in seconds from the first one and in
/// order: what tells a copy with a hole from a whole one, whatever the video's length and whether or not it counts its frames.
/// </summary>
internal sealed record StreamTimes(double[] Picture, double[] Sound)
{
    /// <summary>How far apart the same moment can be in the original and in the copy (encoder delay, frames before the first key frame).</summary>
    internal const double Margin = 0.5;

    /// <summary>What ffprobe is asked for: one line per packet, "video,0,1.033333,1.000000,K__".</summary>
    public static IReadOnlyList<string> Arguments(string path) =>
        ["-v", "error", "-show_entries", "packet=codec_type,stream_index,pts_time,dts_time,flags", "-of", "csv=p=0", path];

    public static StreamTimes Parse(string csv)
    {
        List<(int Stream, double Time)> picture = [];
        List<(int Stream, double Time)> sound = [];
        foreach (ReadOnlySpan<char> line in csv.AsSpan().EnumerateLines())
        {
            string[] f = line.ToString().Split(',');
            // D: outside what the file shows (a clip trimmed on the phone), so it is not in the copy either.
            if (f.Length < 5 || f[4].Contains('D') || !int.TryParse(f[1], CultureInfo.InvariantCulture, out int stream) ||
                (!TryTime(f[2], out double time) && !TryTime(f[3], out time))) // AVI only says when a frame is decoded
            {
                continue;
            }

            (f[0] == "video" ? picture : f[0] == "audio" ? sound : null)?.Add((stream, time));
        }

        return new(FirstStream(picture), FirstStream(sound));
    }

    private static bool TryTime(string text, out double time) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out time);

    private static double[] FirstStream(List<(int Stream, double Time)> packets)
    {
        if (packets.Count == 0)
        {
            return [];
        }

        int first = packets.Min(p => p.Stream);
        double[] times = [.. packets.Where(p => p.Stream == first).Select(p => p.Time).Order()];
        double start = times[0];
        return [.. times.Select(t => t - start)];
    }

    /// <summary>What the copy lacks ("picture" or "sound"), or null when it has everything the original shows.</summary>
    /// <param name="countFrames">
    /// Also compare how many frames there are, for frames lost here and there. Only where the original's container counts
    /// them: in the others (MTS) a packet can be half a frame. Counted here, without the hidden frames of a trimmed clip.
    /// </param>
    public static string? Missing(StreamTimes original, StreamTimes copy, bool countFrames)
    {
        int frames = original.Picture.Length;
        if (frames == 0 || FirstHole(original.Picture, copy.Picture) is not null ||
            (countFrames && copy.Picture.Length < frames - Math.Max(5, frames / 100)))
        {
            return "picture"; // an original whose frames cannot be listed cannot be checked: it is not replaced
        }

        return FirstHole(original.Sound, copy.Sound) is not null ? "sound" : null;
    }

    /// <summary>
    /// The first moment of the original with nothing in the copy within <see cref="Margin"/> of it, or null when there is
    /// none. A pause the original has too is not a hole, and neither is a time only the copy has.
    /// </summary>
    public static double? FirstHole(double[] original, double[] copy)
    {
        int next = 0; // the first time of the copy that is not too early for the moment looked at
        foreach (double moment in original)
        {
            while (next < copy.Length && copy[next] < moment - Margin)
            {
                next++;
            }

            if (next == copy.Length || copy[next] > moment + Margin)
            {
                return moment;
            }
        }

        return null;
    }
}
