using System.Text.Json;

namespace MediaDirectory.Tests;

/// <summary>The tool seams of <see cref="VideoCompressor"/> are static, so these tests must not run in parallel.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class FfmpegSeamCollection
{
    public const string Name = "ffmpeg seams";
}

/// <summary>Replaces ffprobe and ffmpeg with fakes for the lifetime of a test.</summary>
public sealed class FakeFfmpeg : IDisposable
{
    private readonly Func<IReadOnlyList<string>, CancellationToken, Task<string>> _probe = VideoCompressor.ProbeOutput;
    private readonly Func<List<string>, double, IProgress<double>?, CancellationToken, Task> _encoder = VideoCompressor.EncoderRun;

    /// <summary>What ffprobe reports for every file whose name carries the temporary marker.</summary>
    public double ResultSeconds { get; set; } = 10;
    public string ResultAudio { get; set; } = "aac";

    /// <summary>Length and frames of the copy's picture; without them, the whole length at 30 frames per second.</summary>
    public double? ResultPicture { get; set; }
    public long? ResultFrames { get; set; }

    /// <summary>Length of the copy's sound; without it, the original's 10 seconds.</summary>
    public double ResultSound { get; set; } = 10;

    /// <summary>Size of the file the fake ffmpeg writes.</summary>
    public int OutputBytes { get; set; } = 100;

    /// <summary>Number of times ffmpeg ran, and the arguments of each run.</summary>
    public List<List<string>> Runs { get; } = [];

    /// <summary>Runs after each fake encode, with the path ffmpeg wrote.</summary>
    public Action<string>? AfterEncode { get; set; }

    /// <summary>When set, runs before this number (1-based) throw an <see cref="InvalidDataException"/>.</summary>
    public int FailRunsBefore { get; set; }

    /// <summary>Probe JSON per source path; the default describes a 10 second 1080p H.264 clip with AAC audio.</summary>
    public Dictionary<string, string> Probes { get; } = new(StringComparer.OrdinalIgnoreCase);

    public FakeFfmpeg()
    {
        VideoCompressor.ProbeOutput = (arguments, _) =>
        {
            string path = arguments[^1];
            if (arguments.Any(a => a.StartsWith("packet=", StringComparison.Ordinal)))
            {
                return Task.FromResult(path.Contains(".compressing")
                    ? PacketCsv(ResultPicture ?? ResultSeconds, ResultFrames, ResultSound)
                    : PacketCsv(10, null, 10));
            }

            if (Probes.TryGetValue(path, out string? json))
            {
                return Task.FromResult(json);
            }

            return Task.FromResult(path.Contains(".compressing")
                ? ProbeJson(ResultSeconds, audio: ResultAudio, picture: ResultPicture, frames: ResultFrames)
                : ProbeJson(10));
        };

        VideoCompressor.EncoderRun = (arguments, _, progress, _) =>
        {
            Runs.Add(arguments);
            if (Runs.Count < FailRunsBefore)
            {
                throw new InvalidDataException("ffmpeg failed: fake");
            }

            progress?.Report(0.5);
            File.WriteAllBytes(arguments[^1], new byte[OutputBytes]);
            AfterEncode?.Invoke(arguments[^1]);
            return Task.CompletedTask;
        };
    }

    /// <summary>Packets of a 30 fps picture and its sound; with fewer frames than fit in the length, the middle ones are missing.</summary>
    public static string PacketCsv(double picture, long? frames, double sound)
    {
        int full = (int)Math.Round(picture * 30);
        int count = (int)(frames ?? full);
        IEnumerable<string> video = Enumerable.Range(0, full).Where(i => i < count / 2 || i >= full - (count - count / 2)).Select(i => Line("video", 0, i / 30.0));
        IEnumerable<string> audio = Enumerable.Range(0, (int)(sound * 40)).Select(i => Line("audio", 1, i / 40.0));
        return string.Join('\n', video.Concat(audio));

        static string Line(string type, int stream, double time) =>
            string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{type},{stream},{time:0.000000},{time:0.000000},K__");
    }

    public static string ProbeJson(double seconds, string codec = "h264", string audio = "aac", int width = 1920, int height = 1080,
        string rate = "30/1", string pixFmt = "yuv420p", string transfer = "bt709",
        double? picture = null, long? frames = null)
    {
        var streams = new List<object>
        {
            new Dictionary<string, object>
            {
                ["codec_type"] = "video", ["codec_name"] = codec, ["width"] = width, ["height"] = height,
                ["pix_fmt"] = pixFmt, ["r_frame_rate"] = rate, ["avg_frame_rate"] = rate, ["color_transfer"] = transfer,
                ["duration"] = (picture ?? seconds).ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["nb_frames"] = (frames ?? (long)((picture ?? seconds) * 30)).ToString(System.Globalization.CultureInfo.InvariantCulture),
            },
        };
        if (audio.Length > 0)
        {
            streams.Add(new Dictionary<string, object> { ["codec_type"] = "audio", ["codec_name"] = audio });
        }

        return JsonSerializer.Serialize(new
        {
            streams,
            format = new { duration = seconds.ToString(System.Globalization.CultureInfo.InvariantCulture) },
        });
    }

    public void Dispose()
    {
        VideoCompressor.ProbeOutput = _probe;
        VideoCompressor.EncoderRun = _encoder;
        VideoCompressor.RecordRemover = VideoCompressor.ForgetCompressed;
    }
}

[Collection(FfmpegSeamCollection.Name)]
public class VideoCompressorProbeTests
{
    private const string Path = @"C:\videos\clip.mp4";

    private static VideoInfo Parse(string json, string path = Path, long size = 100_000_000) =>
        VideoCompressor.ParseProbe(json, path, size, mbps1080: 6);

    [Fact]
    public void A_big_clip_is_a_candidate_with_an_estimated_size()
    {
        VideoInfo info = Parse(FakeFfmpeg.ProbeJson(10, codec: "hevc", rate: "30000/1001"));

        Assert.Equal(VideoState.Candidate, info.State);
        Assert.Equal((1920, 1080, 10.0), (info.Width, info.Height, info.Seconds));
        Assert.Equal(29.97, info.AverageFps, precision: 2);
        Assert.Equal("hevc", info.VideoCodec);
        Assert.Equal("aac", info.AudioCodec);
        Assert.Equal(6000, info.TargetKbps);
        Assert.Equal((6000 + 128) * 1000L / 8 * 10, info.EstimatedSize);
    }

    [Fact]
    public void A_clip_that_is_already_small_is_left_alone_when_it_is_an_mp4()
    {
        VideoInfo info = Parse(FakeFfmpeg.ProbeJson(10), size: 5_000_000);

        Assert.Equal(VideoState.AlreadySmall, info.State);
        Assert.Equal(5_000_000, info.EstimatedSize);
        Assert.Equal(0, info.EstimatedSaving);
    }

    [Fact]
    public void A_small_clip_in_another_container_can_be_converted_unless_its_original_is_kept()
    {
        using var dir = new TempFolder();
        string avi = dir.Write("clip.avi", "x");

        Assert.Equal(VideoState.Convert, VideoCompressor.ParseProbe(FakeFfmpeg.ProbeJson(10), avi, 5_000_000, 6).State);

        dir.Write($"{VideoCompressor.OriginalsFolder}/clip.avi", "big");
        Assert.Equal(VideoState.AlreadySmall, VideoCompressor.ParseProbe(FakeFfmpeg.ProbeJson(10), avi, 5_000_000, 6).State);
    }

    [Theory]
    [InlineData("smpte2084", "yuv420p")]
    [InlineData("arib-std-b67", "yuv420p")]
    [InlineData("bt709", "yuv420p10le")]
    public void Hdr_and_ten_bit_clips_are_not_touched(string transfer, string pixFmt) =>
        Assert.Equal(VideoState.Hdr, Parse(FakeFfmpeg.ProbeJson(10, transfer: transfer, pixFmt: pixFmt)).State);

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("{\"streams\":[],\"format\":{\"duration\":\"5\"}}")]
    [InlineData("{\"streams\":[{\"codec_type\":\"audio\"}],\"format\":{\"duration\":\"5\"}}")]
    [InlineData("{\"streams\":[{\"codec_type\":\"video\",\"width\":10,\"height\":10}],\"format\":{\"duration\":\"0\"}}")]
    [InlineData("{\"streams\":[{\"codec_type\":\"video\",\"width\":10,\"height\":10}],\"format\":{\"duration\":\"abc\"}}")]
    [InlineData("{\"streams\":[{\"codec_type\":\"video\",\"height\":10}],\"format\":{\"duration\":\"5\"}}")]
    public void Output_that_cannot_be_understood_is_unreadable(string json)
    {
        VideoInfo info = Parse(json);

        Assert.Equal(VideoState.Unreadable, info.State);
        Assert.Equal(100_000_000, info.Size);
    }

    [Fact]
    public void A_clip_without_audio_or_with_a_broken_frame_rate_still_reads()
    {
        VideoInfo info = Parse(FakeFfmpeg.ProbeJson(10, audio: "", rate: "0/0"));

        Assert.Equal("", info.AudioCodec);
        Assert.Equal(0, info.AverageFps);
        Assert.Equal(VideoState.Candidate, info.State);
    }

    [Fact]
    public async Task ProbeAsync_asks_ffprobe_and_parses_its_answer()
    {
        using var dir = new TempFolder();
        using var fake = new FakeFfmpeg();
        string file = dir.Write("a.mp4", new string('x', 1000));

        VideoInfo info = await VideoCompressor.ProbeAsync(file, 6, CancellationToken.None);

        Assert.Equal(1000, info.Size);
        Assert.Equal(1920, info.Width);
    }

    [Fact]
    public async Task ScanAsync_probes_every_video_in_order_and_reports_progress()
    {
        using var dir = new TempFolder();
        using var fake = new FakeFfmpeg();
        string a = dir.Write("a.mp4", "x");
        string b = dir.Write("b.mkv", "x");
        dir.Write("notes.txt", "x");
        fake.Probes[b] = "garbage";
        var messages = new List<string>();

        List<VideoInfo> scan = await VideoCompressor.ScanAsync(
            dir.Path, includeSubfolders: false, 6, new Progress<string>(messages.Add), CancellationToken.None);

        Assert.Equal(2, scan.Count);
        string[] paths = scan.Select(v => v.Path).OrderBy(p => p).ToArray();
        Assert.Equal(new[] { a, b }.OrderBy(p => p).ToArray(), paths);
        Assert.Equal(VideoState.Unreadable, scan.Single(v => v.Path == b).State);
    }
}

public class VideoCompressorArgumentTests
{
    private static VideoInfo Video(string path, string codec = "h264", string audio = "aac") =>
        new(path, 1000, 1920, 1080, 10, 30, 30, audio, 6000, 500, VideoState.Candidate, codec);

    [Fact]
    public void The_hardware_encoder_uses_nv12_and_the_slow_preset()
    {
        List<string> args = VideoCompressor.EncodeArguments(Video("a.mp4"), "out.mp4", "hevc_qsv", fast: false, 6000);

        Assert.Equal("slow", args[args.IndexOf("-preset") + 1]);
        Assert.Equal("nv12", args[args.IndexOf("-pix_fmt") + 1]);
        Assert.Equal("6000k", args[args.IndexOf("-b:v") + 1]);
        Assert.Equal("10000k", args[args.IndexOf("-maxrate") + 1]);
        Assert.Equal("12000k", args[args.IndexOf("-bufsize") + 1]);
        Assert.Equal("out.mp4", args[^1]);
    }

    [Fact]
    public void The_software_encoder_uses_yuv420p_and_fast_mode_picks_a_faster_preset()
    {
        List<string> normal = VideoCompressor.EncodeArguments(Video("a.mp4"), "out.mp4", "libx265", fast: false, 3000);
        List<string> fast = VideoCompressor.EncodeArguments(Video("a.mp4"), "out.mp4", "libx265", fast: true, 3000);

        Assert.Equal("medium", normal[normal.IndexOf("-preset") + 1]);
        Assert.Equal("veryfast", fast[fast.IndexOf("-preset") + 1]);
        Assert.Equal("yuv420p", normal[normal.IndexOf("-pix_fmt") + 1]);
    }

    [Fact]
    public void Audio_is_copied_when_it_is_aac_or_mp3_and_re_encoded_otherwise()
    {
        List<string> copy = VideoCompressor.EncodeArguments(Video("a.mp4", audio: "mp3"), "o.mp4", "libx265", false, 1000);
        List<string> encode = VideoCompressor.EncodeArguments(Video("a.mp4", audio: "pcm_s16le"), "o.mp4", "libx265", false, 1000);

        Assert.Equal("copy", copy[copy.IndexOf("-c:a") + 1]);
        Assert.Equal("aac", encode[encode.IndexOf("-c:a") + 1]);
        Assert.Equal("128k", encode[encode.IndexOf("-b:a") + 1]);
    }

    [Fact]
    public void Only_mov_sources_get_the_quicktime_metadata_flag_and_mkv_gets_no_mp4_flags()
    {
        List<string> mov = VideoCompressor.EncodeArguments(Video("a.MOV"), "o.mov", "libx265", false, 1000);
        List<string> mp4 = VideoCompressor.EncodeArguments(Video("a.mp4"), "o.mp4", "libx265", false, 1000);
        List<string> mkv = VideoCompressor.EncodeArguments(Video("a.mkv"), "o.mkv", "libx265", false, 1000);

        Assert.Equal("+faststart+use_metadata_tags", mov[mov.IndexOf("-movflags") + 1]);
        Assert.Equal("+faststart", mp4[mp4.IndexOf("-movflags") + 1]);
        Assert.Equal("hvc1", mp4[mp4.IndexOf("-tag:v") + 1]);
        Assert.DoesNotContain("-movflags", mkv);
        Assert.DoesNotContain("-tag:v", mkv);
    }

    [Theory]
    [InlineData("h264", "a.mov", false)]
    [InlineData("hevc", "a.mkv", false)]
    [InlineData("h264", "a.avi", true)] // AVI has no frame timestamps to copy
    [InlineData("mpeg4", "a.mpg", true)]
    public void Conversion_copies_modern_codecs_and_re_encodes_the_rest(string codec, string path, bool reEncoded)
    {
        List<string> args = VideoCompressor.ConvertArguments(Video(path, codec), "o.mp4", fast: false);

        Assert.Equal(reEncoded ? "libx264" : "copy", args[args.IndexOf("-c:v") + 1]);
        Assert.Equal(reEncoded, args.Contains("-crf"));
        Assert.Equal(codec == "hevc" && !reEncoded, args.Contains("hvc1"));
        Assert.Equal("o.mp4", args[^1]);
    }

    [Fact]
    public void Conversion_copies_ac3_audio_and_honors_fast_mode()
    {
        List<string> ac3 = VideoCompressor.ConvertArguments(Video("a.avi", "mpeg4", audio: "ac3"), "o.mp4", fast: true);

        Assert.Equal("copy", ac3[ac3.IndexOf("-c:a") + 1]);
        Assert.Equal("veryfast", ac3[ac3.IndexOf("-preset") + 1]);

        List<string> slow = VideoCompressor.ConvertArguments(Video("a.avi", "mpeg4"), "o.mp4", fast: false);
        Assert.Equal("slow", slow[slow.IndexOf("-preset") + 1]);
    }
}

/// <summary>The part that touches the user's files: backup, verification and rollback.</summary>
[Collection(FfmpegSeamCollection.Name)]
public class VideoCompressorCompressTests
{
    private static readonly DateTime OldTime = new(2020, 5, 6, 7, 8, 9, DateTimeKind.Utc);

    private static VideoInfo Info(string path, long size, VideoState state = VideoState.Candidate, string codec = "h264") =>
        new(path, size, 1920, 1080, 10, 30, 30, "aac", 6000, 1000, state, codec);

    private static string WriteOriginal(TempFolder dir, string relative, int bytes = 5000)
    {
        string path = dir.Write(relative, new byte[bytes]);
        File.SetCreationTimeUtc(path, OldTime);
        File.SetLastWriteTimeUtc(path, OldTime);
        File.SetLastAccessTimeUtc(path, OldTime);
        return path;
    }

    private static Task<(string Path, long Size)> Compress(VideoInfo video, TempFolder dir, IProgress<double>? progress = null) =>
        VideoCompressor.CompressAsync(video, dir.Path, dir.Path, "libx265", fast: true, progress, CancellationToken.None);

    private static string BackupOf(TempFolder dir, string relative) =>
        dir.Combine(VideoCompressor.OriginalsFolder, relative);

    [Fact]
    public async Task A_good_copy_replaces_the_original_which_is_kept_with_its_times_and_recorded()
    {
        using var dir = new TempFolder();
        using var fake = new FakeFfmpeg { OutputBytes = 700 };
        string source = WriteOriginal(dir, "trip/clip.mp4");
        double reported = 0;

        (string path, long size) = await Compress(Info(source, 5000), dir, new Progress<double>(v => reported = v));

        Assert.Equal(source, path);
        Assert.Equal(700, size);
        Assert.Equal(700, new FileInfo(source).Length);
        Assert.Equal(OldTime, File.GetLastWriteTimeUtc(source));
        Assert.Equal(OldTime, File.GetCreationTimeUtc(source));
        Assert.Equal(5000, new FileInfo(BackupOf(dir, "trip/clip.mp4")).Length);
        Assert.False(File.Exists(dir.Combine("trip", "clip.compressing.mp4")));

        string line = File.ReadAllLines(dir.Combine(VideoCompressor.CompressedListFileName)).Single();
        string[] parts = line.Split('\t');
        Assert.Equal("5000", parts[0]);
        Assert.Equal(HashCache.ComputeHash(BackupOf(dir, "trip/clip.mp4")), parts[1]);
        Assert.Equal(source, parts[2]);
        await Task.Delay(50); // Progress<T> posts to the thread pool
        Assert.Equal(0.5, reported);
    }

    [Fact]
    public async Task A_copy_that_is_not_smaller_is_rejected_and_nothing_changes()
    {
        using var dir = new TempFolder();
        using var fake = new FakeFfmpeg { OutputBytes = 6000 };
        string source = WriteOriginal(dir, "clip.mp4");

        var ex = await Assert.ThrowsAsync<InvalidDataException>(() => Compress(Info(source, 5000), dir));

        Assert.Contains("not smaller", ex.Message);
        Assert.Equal(5000, new FileInfo(source).Length);
        Assert.False(Directory.Exists(dir.Combine(VideoCompressor.OriginalsFolder)));
        Assert.False(File.Exists(dir.Combine(VideoCompressor.CompressedListFileName)));
        Assert.False(File.Exists(dir.Combine("clip.compressing.mp4")));
    }

    [Theory]
    [InlineData(20.0, "aac")] // duration is off
    [InlineData(10.0, "")] // audio went missing
    public async Task A_copy_that_does_not_match_the_original_is_rejected(double seconds, string audio)
    {
        using var dir = new TempFolder();
        using var fake = new FakeFfmpeg { OutputBytes = 100, ResultSeconds = seconds, ResultAudio = audio };
        string source = WriteOriginal(dir, "clip.mp4");

        var ex = await Assert.ThrowsAsync<InvalidDataException>(() => Compress(Info(source, 5000), dir));

        Assert.Contains("does not match", ex.Message);
        Assert.Equal(5000, new FileInfo(source).Length);
        Assert.False(File.Exists(dir.Combine("clip.compressing.mp4")));
        Assert.False(File.Exists(dir.Combine(VideoCompressor.CompressedListFileName)));
    }

    [Theory]
    [InlineData(0.5, null)] // the sound is whole, the picture stops
    [InlineData(0.0, null)] // the copy does not say how long its picture is
    [InlineData(10.0, 200L)] // whole length with a hole in the middle
    public async Task A_copy_that_lost_part_of_the_picture_is_rejected_and_the_original_stays(double picture, long? frames)
    {
        using var dir = new TempFolder();
        using var fake = new FakeFfmpeg { OutputBytes = 100, ResultPicture = picture, ResultFrames = frames };
        string source = WriteOriginal(dir, "clip.mp4");

        var ex = await Assert.ThrowsAsync<InvalidDataException>(() => Compress(Info(source, 5000) with { PictureSeconds = 10, Frames = 300 }, dir));

        Assert.Contains("missing part of the picture", ex.Message);
        Assert.Equal(5000, new FileInfo(source).Length);
        Assert.False(Directory.Exists(dir.Combine(VideoCompressor.OriginalsFolder)));
        Assert.False(File.Exists(dir.Combine("clip.compressing.mp4")));
        Assert.False(File.Exists(dir.Combine(VideoCompressor.CompressedListFileName)));
    }

    [Theory]
    [InlineData(0L)] // MKV, MTS, MPG and WMV do not count their frames
    [InlineData(300L)]
    public async Task A_copy_with_a_hole_is_rejected_whether_or_not_the_original_counts_its_frames(long originalFrames)
    {
        using var dir = new TempFolder();
        using var fake = new FakeFfmpeg { OutputBytes = 100, ResultFrames = 240 };
        string source = WriteOriginal(dir, "clip.mkv");

        var ex = await Assert.ThrowsAsync<InvalidDataException>(() => Compress(Info(source, 5000) with { PictureSeconds = 10, Frames = originalFrames }, dir));

        Assert.Contains("missing part of the picture", ex.Message);
        Assert.Equal(5000, new FileInfo(source).Length);
    }

    [Fact]
    public async Task A_copy_that_lost_part_of_the_sound_is_rejected_and_the_original_stays()
    {
        using var dir = new TempFolder();
        using var fake = new FakeFfmpeg { OutputBytes = 100, ResultSound = 2 };
        string source = WriteOriginal(dir, "clip.mp4");

        var ex = await Assert.ThrowsAsync<InvalidDataException>(() => Compress(Info(source, 5000), dir));

        Assert.Equal("The new copy lost part of the sound, so it was discarded", CompressionRun.Explain(ex));
        Assert.Equal(5000, new FileInfo(source).Length);
        Assert.False(Directory.Exists(dir.Combine(VideoCompressor.OriginalsFolder)));
    }

    [Theory]
    [InlineData(100, 100, true)]
    [InlineData(100, 99.5, true)] // a frame or two at the ends
    [InlineData(100, 98, false)]
    [InlineData(4, 4, true)] // the original's own picture was already shorter than its sound
    [InlineData(0, 225, true)] // the original does not say: the whole length counts
    [InlineData(0, 100, false)]
    public void The_copys_picture_is_compared_with_the_originals(double picture, double copyPicture, bool kept)
    {
        VideoInfo original = VideoCompressor.ParseProbe(FakeFfmpeg.ProbeJson(225, picture: picture), "a.mp4", 100_000_000, 6);
        VideoInfo copy = VideoCompressor.ParseProbe(FakeFfmpeg.ProbeJson(225, picture: copyPicture), "b.mp4", 10_000_000, 6);

        Assert.Equal(kept, VideoCompressor.KeepsPicture(original, copy));
    }

    [Theory]
    [InlineData("00:01:02.500000000", 62.5)]
    [InlineData("nonsense", 0)]
    public void An_mkv_says_how_long_its_picture_is_in_a_tag(string tag, double expected)
    {
        string json = """{"streams":[{"codec_type":"video","codec_name":"hevc","width":640,"height":480,"tags":{"DURATION":"TAG"}}],"format":{"duration":"70"}}""".Replace("TAG", tag);

        Assert.Equal(expected, VideoCompressor.ParseProbe(json, @"C:\videos\a.mkv", 1000, 6).PictureSeconds);
    }

    [Fact]
    public async Task An_unreadable_copy_is_rejected()
    {
        using var dir = new TempFolder();
        using var fake = new FakeFfmpeg();
        string source = WriteOriginal(dir, "clip.mp4");
        fake.Probes[dir.Combine("clip.compressing.mp4")] = "garbage";

        await Assert.ThrowsAsync<InvalidDataException>(() => Compress(Info(source, 5000), dir));

        Assert.Equal(5000, new FileInfo(source).Length);
    }

    [Fact]
    public async Task An_existing_backup_is_never_overwritten()
    {
        using var dir = new TempFolder();
        using var fake = new FakeFfmpeg();
        string source = WriteOriginal(dir, "clip.mp4");
        string backup = dir.Write($"{VideoCompressor.OriginalsFolder}/clip.mp4", "older original");

        var ex = await Assert.ThrowsAsync<IOException>(() => Compress(Info(source, 5000), dir));

        Assert.Contains("already holds", ex.Message);
        Assert.Equal("older original", File.ReadAllText(backup));
        Assert.Equal(5000, new FileInfo(source).Length);
        Assert.False(File.Exists(dir.Combine(VideoCompressor.CompressedListFileName)));
        Assert.False(File.Exists(dir.Combine("clip.compressing.mp4")));
    }

    [Fact]
    public async Task A_container_that_cannot_hold_h265_becomes_an_mp4_next_to_the_original()
    {
        using var dir = new TempFolder();
        using var fake = new FakeFfmpeg();
        string source = WriteOriginal(dir, "old/clip.avi");

        (string path, _) = await Compress(Info(source, 5000), dir);

        Assert.Equal(dir.Combine("old", "clip.mp4"), path);
        Assert.True(File.Exists(path));
        Assert.False(File.Exists(source));
        Assert.True(File.Exists(BackupOf(dir, "old/clip.avi")));
    }

    [Fact]
    public async Task Converting_keeps_the_mp4_even_when_it_is_not_smaller()
    {
        using var dir = new TempFolder();
        using var fake = new FakeFfmpeg { OutputBytes = 9000 };
        string source = WriteOriginal(dir, "clip.mov");

        (string path, long size) = await Compress(Info(source, 5000, VideoState.Convert, "hevc"), dir);

        Assert.Equal(dir.Combine("clip.mp4"), path);
        Assert.Equal(9000, size);
        Assert.Equal("copy", fake.Runs.Single()[fake.Runs.Single().IndexOf("-c:v") + 1]);
        Assert.True(File.Exists(BackupOf(dir, "clip.mov")));
    }

    [Fact]
    public async Task When_the_new_copy_cannot_take_its_place_the_original_is_put_back()
    {
        using var dir = new TempFolder();
        using var fake = new FakeFfmpeg();
        string source = WriteOriginal(dir, "old/clip.avi");
        // Another program saves a clip.mp4 while ffmpeg works: the new copy cannot be moved there.
        fake.AfterEncode = _ => File.WriteAllText(dir.Combine("old", "clip.mp4"), "someone else's file");

        await Assert.ThrowsAsync<IOException>(() => Compress(Info(source, 5000), dir));

        Assert.Equal(5000, new FileInfo(source).Length);
        Assert.Equal(OldTime, File.GetLastWriteTimeUtc(source));
        Assert.False(File.Exists(BackupOf(dir, "old/clip.avi")));
        Assert.Equal("someone else's file", File.ReadAllText(dir.Combine("old", "clip.mp4")));
        Assert.False(File.Exists(dir.Combine("old", "clip.compressing.mp4")));
        Assert.Empty(File.ReadAllLines(dir.Combine(VideoCompressor.CompressedListFileName))); // not compressed, so not recorded
    }

    [Fact]
    public async Task A_record_that_cannot_be_taken_out_is_reported_with_the_line_to_delete()
    {
        using var dir = new TempFolder();
        using var fake = new FakeFfmpeg();
        string source = WriteOriginal(dir, "old/clip.avi");
        fake.AfterEncode = _ => File.WriteAllText(dir.Combine("old", "clip.mp4"), "someone else's file");
        VideoCompressor.RecordRemover = (_, _) => false; // the list stays open in Excel

        IOException error = await Assert.ThrowsAsync<IOException>(() => Compress(Info(source, 5000), dir));

        Assert.True(File.Exists(source)); // the original is back all the same
        Assert.Contains($"the line ending in {source} must be deleted from", error.Message);
        Assert.Equal(CompressionRun.RecordLeftReason, CompressionRun.Explain(error));
        Assert.Single(File.ReadAllLines(dir.Combine(VideoCompressor.CompressedListFileName)));
    }

    [Fact]
    public async Task When_the_original_cannot_be_moved_aside_it_stays_and_is_not_recorded()
    {
        using var dir = new TempFolder();
        using var fake = new FakeFfmpeg { OutputBytes = 700 };
        string source = WriteOriginal(dir, "clip.mp4");
        FileStream? player = null;
        // A player opens the video while ffmpeg works: it can still be read and hashed, but not moved.
        fake.AfterEncode = _ => player ??= new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            await Assert.ThrowsAnyAsync<IOException>(() => Compress(Info(source, 5000), dir));
        }
        finally
        {
            player?.Dispose();
        }

        Assert.Equal(5000, new FileInfo(source).Length);
        Assert.False(File.Exists(BackupOf(dir, "clip.mp4")));
        Assert.False(File.Exists(dir.Combine(VideoCompressor.CompressedListFileName))); // never recorded
    }

    [Fact]
    public async Task When_the_record_cannot_be_written_the_original_goes_back_and_nothing_changed()
    {
        using var dir = new TempFolder();
        using var fake = new FakeFfmpeg { OutputBytes = 700 };
        string source = WriteOriginal(dir, "clip.mp4");
        string list = dir.Write(VideoCompressor.CompressedListFileName, "");
        FileStream? excel = null;
        fake.AfterEncode = _ => excel ??= new FileStream(list, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        try
        {
            await Assert.ThrowsAnyAsync<IOException>(() => Compress(Info(source, 5000), dir));
        }
        finally
        {
            excel?.Dispose();
        }

        Assert.Equal(5000, new FileInfo(source).Length);
        Assert.Equal(OldTime, File.GetLastWriteTimeUtc(source));
        Assert.False(File.Exists(BackupOf(dir, "clip.mp4")));
        Assert.Equal(0, new FileInfo(list).Length);
    }

    [Fact]
    public void ForgetCompressed_takes_out_every_copy_of_the_record_and_nothing_else()
    {
        using var dir = new TempFolder();
        // The first line was left by an earlier attempt that could not take it out.
        string list = dir.Write(VideoCompressor.CompressedListFileName, "\uFEFF5000\tabc\tC:\\a.mp4\r\n7\tdef\tC:\\b.mp4\r\n5000\tabc\tC:\\a.mp4\r\n");

        Assert.True(VideoCompressor.ForgetCompressed(list, "5000\tabc\tC:\\a.mp4"));
        Assert.True(VideoCompressor.ForgetCompressed(dir.Combine("missing.tsv"), "x")); // nothing to do, no error

        Assert.Equal(["7\tdef\tC:\\b.mp4"], File.ReadAllLines(list).Select(l => l.TrimStart('\uFEFF')));
    }

    [Fact]
    public void ForgetCompressed_leaves_a_list_without_the_record_untouched()
    {
        using var dir = new TempFolder();
        string list = dir.Write(VideoCompressor.CompressedListFileName, "7\tdef\tC:\\b.mp4\r\n");
        DateTime written = File.GetLastWriteTimeUtc(list);

        Assert.True(VideoCompressor.ForgetCompressed(list, "5000\tabc\tC:\\a.mp4"));

        Assert.Equal("7\tdef\tC:\\b.mp4\r\n", File.ReadAllText(list));
        Assert.Equal(written, File.GetLastWriteTimeUtc(list));
        Assert.False(File.Exists(list + ".tmp"));
    }

    [Fact]
    public void ForgetCompressed_gives_up_and_says_so_while_the_list_stays_locked()
    {
        using var dir = new TempFolder();
        string list = dir.Write(VideoCompressor.CompressedListFileName, "5000\tabc\tC:\\a.mp4\r\n");

        using (new FileStream(list, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) // open in Excel
        {
            Assert.False(VideoCompressor.ForgetCompressed(list, "5000\tabc\tC:\\a.mp4"));
        }

        Assert.Single(File.ReadAllLines(list));
    }

    [Fact]
    public async Task An_existing_mp4_with_the_same_name_stops_the_job_before_encoding()
    {
        using var dir = new TempFolder();
        using var fake = new FakeFfmpeg();
        string source = WriteOriginal(dir, "clip.avi");
        dir.Write("clip.mp4", "someone else's file");

        var ex = await Assert.ThrowsAsync<IOException>(() => Compress(Info(source, 5000), dir));

        Assert.Contains("already exists", ex.Message);
        Assert.Empty(fake.Runs);
        Assert.Equal("someone else's file", File.ReadAllText(dir.Combine("clip.mp4")));
        Assert.True(File.Exists(source));
    }

    [Fact]
    public async Task A_declared_frame_rate_far_above_the_real_one_triggers_a_second_pass_asking_for_more()
    {
        using var dir = new TempFolder();
        using var fake = new FakeFfmpeg { OutputBytes = 100 };
        string source = WriteOriginal(dir, "clip.mp4");
        VideoInfo video = Info(source, 5000) with { NominalFps = 120, AverageFps = 30, EstimatedSize = 1000, TargetKbps = 1000 };

        await Compress(video, dir);

        Assert.Equal(2, fake.Runs.Count);
        string first = fake.Runs[0][fake.Runs[0].IndexOf("-b:v") + 1];
        string second = fake.Runs[1][fake.Runs[1].IndexOf("-b:v") + 1];
        Assert.Equal("1000k", first);
        Assert.Equal("4000k", second); // 120/30 = 4, estimate/size = 10: the smaller factor wins
    }

    [Fact]
    public async Task A_one_off_encoder_failure_is_retried_once()
    {
        using var dir = new TempFolder();
        using var fake = new FakeFfmpeg { FailRunsBefore = 2 };
        string source = WriteOriginal(dir, "clip.mp4");

        await Compress(Info(source, 5000), dir);

        Assert.Equal(2, fake.Runs.Count);
        Assert.True(File.Exists(BackupOf(dir, "clip.mp4")));
    }

    [Fact]
    public async Task A_persistent_encoder_failure_leaves_the_original_and_no_leftovers()
    {
        using var dir = new TempFolder();
        using var fake = new FakeFfmpeg { FailRunsBefore = 99 };
        string source = WriteOriginal(dir, "clip.mp4");

        await Assert.ThrowsAsync<InvalidDataException>(() => Compress(Info(source, 5000), dir));

        Assert.Equal(5000, new FileInfo(source).Length);
        Assert.False(File.Exists(dir.Combine("clip.compressing.mp4")));
        Assert.False(File.Exists(dir.Combine(VideoCompressor.CompressedListFileName)));
    }

    [Fact]
    public async Task Cancelling_leaves_the_original_in_place()
    {
        using var dir = new TempFolder();
        using var fake = new FakeFfmpeg();
        string source = WriteOriginal(dir, "clip.mp4");
        VideoCompressor.EncoderRun = (args, _, _, token) =>
        {
            File.WriteAllBytes(args[^1], new byte[10]); // a partial output
            throw new OperationCanceledException(token);
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Compress(Info(source, 5000), dir));

        Assert.Equal(5000, new FileInfo(source).Length);
        Assert.False(File.Exists(dir.Combine("clip.compressing.mp4")));
        Assert.False(File.Exists(dir.Combine(VideoCompressor.CompressedListFileName)));
    }
}
