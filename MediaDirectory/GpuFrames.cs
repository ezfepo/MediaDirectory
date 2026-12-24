namespace MediaDirectory;

/// <summary>
/// Reads the frames of H.265 videos with the graphics card, for one search. Those videos have so few key frames that one
/// frame can need hundreds decoded before it, which the processor does several times slower. H.264 stays on the processor:
/// it is quick there, and some cards return a wrong picture for it without any error.
/// The hashes must not depend on who decodes, so the first frames are read both ways: the card is only trusted once they
/// were identical, and is not used again in this search after one that was not. A frame it cannot read is read by the processor.
/// </summary>
internal sealed class GpuFrames
{
    /// <summary>Frames that must be identical before the card is trusted (three videos).</summary>
    internal const int FramesToCheck = 9;

    /// <summary>Frames only the card could not read, before it is trusted, that show it does not work here.</summary>
    internal const int FailuresToGiveUp = 3;

    private const int FrameLength = VideoFingerprint.FrameSide * VideoFingerprint.FrameSide;

    private readonly Lock _lock = new();
    private int _identical;
    private int _failures;
    private bool _off;

    public bool IsOff
    {
        get { lock (_lock) { return _off; } }
    }

    /// <summary>8-bit H.265 only; 10-bit and HDR videos stay on the processor.</summary>
    public static bool Suits(VideoInfo video) => video.VideoCodec == "hevc" && video.State != VideoState.Hdr;

    public async Task<byte[]?> GrabAsync(VideoInfo video, double seconds, CancellationToken token)
    {
        if (!Suits(video) || IsOff)
        {
            return await VideoSimilarity.FrameGrabber(video.Path, seconds, token);
        }

        byte[]? fromCard = await VideoSimilarity.GpuFrameGrabber(video.Path, seconds, token);
        bool read = fromCard?.Length == FrameLength;
        lock (_lock)
        {
            if (read && !_off && _identical >= FramesToCheck)
            {
                return fromCard;
            }
        }

        byte[]? frame = await VideoSimilarity.FrameGrabber(video.Path, seconds, token);
        if (frame?.Length == FrameLength) // otherwise the video has no such frame (ffmpeg then writes nothing): not the card's fault
        {
            lock (_lock)
            {
                if (!read)
                {
                    _off |= ++_failures >= FailuresToGiveUp && _identical < FramesToCheck;
                }
                else if (frame.AsSpan().SequenceEqual(fromCard))
                {
                    _identical++;
                }
                else
                {
                    _off = true;
                }
            }
        }

        return frame;
    }
}
