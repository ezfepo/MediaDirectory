namespace MediaDirectory.Tests;

public class StreamTimesTests
{
    private static double[] Every(double step, double from, double to) =>
        [.. Enumerable.Range(0, (int)Math.Round((to - from) / step)).Select(i => from + i * step)];

    private static StreamTimes Picture(double[] times) => new(times, []);

    [Fact]
    public void Packets_are_read_in_order_from_the_first_shown_one()
    {
        StreamTimes times = StreamTimes.Parse(
            "video,0,-0.100000,-0.100000,KD_\r\nvideo,0,1.100000,1.000000,K__\r\naudio,1,1.000000,1.000000,K__\r\n" +
            "video,0,1.000000,1.050000,___\r\nvideo,0,N/A,1.200000,___,\r\nvideo,3,9.000000,9.000000,K__\r\n" +
            "audio,1,1.500000,1.500000,K__\r\naudio,2,7.000000,7.000000,K__\r\ndata,4,8.000000,8.000000,K__\r\nvideo,0,N/A,N/A,___\r\n\r\n");

        Assert.Equal([0, 0.1, 0.2], times.Picture.Select(t => Math.Round(t, 3))); // the hidden, undated and second-stream ones left out
        Assert.Equal([0, 0.5], times.Sound);
    }

    [Fact]
    public void A_short_hole_is_found_in_a_long_video()
    {
        double[] hour = Every(1 / 30.0, 0, 3600);
        double[] copy = [.. hour.Where(t => t is < 1800 or > 1801.5)];

        Assert.Equal(1800.5, StreamTimes.FirstHole(hour, copy)!.Value, 0.1);
        Assert.Equal("picture", StreamTimes.Missing(Picture(hour), Picture(copy), countFrames: false));
    }

    [Fact]
    public void A_pause_the_original_has_too_is_not_a_hole()
    {
        double[] paused = [.. Every(0.04, 0, 10), .. Every(0.04, 25, 30)];

        Assert.Null(StreamTimes.FirstHole(paused, paused));
        Assert.Null(StreamTimes.FirstHole(paused, [.. paused.Select(t => t + 0.2)]));
    }

    [Fact]
    public void A_cut_end_or_start_is_a_hole()
    {
        double[] original = Every(0.04, 0, 30);

        Assert.NotNull(StreamTimes.FirstHole(original, Every(0.04, 0, 28)));
        Assert.NotNull(StreamTimes.FirstHole(original, Every(0.04, 0, 27))); // the first 3 s lost: its times start at 0 again
        Assert.NotNull(StreamTimes.FirstHole(original, []));
        Assert.Null(StreamTimes.FirstHole([], original)); // no sound to lose
    }

    [Fact]
    public void Frames_lost_here_and_there_show_in_their_number()
    {
        double[] original = Every(0.04, 0, 100);
        double[] half = [.. original.Where((_, i) => i % 2 == 0)];

        Assert.Equal("picture", StreamTimes.Missing(Picture(original), Picture(half), countFrames: true));
        Assert.Null(StreamTimes.Missing(Picture(original), Picture(half), countFrames: false)); // MTS: maybe half frames
        Assert.Null(StreamTimes.Missing(Picture(original), Picture(original[..^3]), countFrames: true));
    }

    [Fact]
    public void An_original_whose_frames_cannot_be_listed_is_not_replaced() =>
        Assert.Equal("picture", StreamTimes.Missing(Picture([]), Picture([0, 1]), countFrames: false));
}
