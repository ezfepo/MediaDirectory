using System.Text.Json;
using System.Text.Json.Serialization;

namespace MediaDirectory;

/// <summary>
/// The person's preferences, kept as JSON in <c>%LocalAppData%\MediaDirectory\settings.json</c>. Loading never throws:
/// a missing or broken file gives the defaults (a broken one is kept next to it as <c>.bad</c>), and values out of
/// range are pulled back into range. A file that exists but cannot be read (in use, no access), or a broken one whose copy
/// cannot be kept, gives defaults marked <see cref="NotRead"/> that are never saved, so the only copy of the person's
/// settings is never written over; the window does not open on them (<see cref="LoadOrGiveUp"/>).
/// </summary>
internal sealed class AppSettings
{
    public const int MaxRecentFolders = 5;
    public const int MinDistance = 0;
    public const int MaxDistance = 20;
    public const int MinDifferencePercent = 5;
    public const int MaxDifferencePercent = 90;
    public const double MinMbps = 2;
    public const double MaxMbps = 20;

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    public static string Folder { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MediaDirectory");

    public static string DefaultPath { get; } = Path.Combine(Folder, "settings.json");

    /// <summary>Where the library was kept before there was a settings file.</summary>
    public static string LegacyLibraryPath { get; } = Path.Combine(Folder, "library.txt");

    public string LibraryPath { get; set; } = "";
    public List<string> RecentFolders { get; set; } = [];
    public bool RememberRecentFolders { get; set; } = true;

    public bool DetectDuplicates { get; set; } = true;
    public bool FlagSuspicious { get; set; } = true;
    public bool UseClassifier { get; set; } = true;
    public bool GroupByMonth { get; set; }
    public DateTime? LastSortTime { get; set; }
    public string? LastSortSummary { get; set; }

    public int NearDuplicateMaxDistance { get; set; } = SimilarityRules.DefaultMaxDistance;
    public int NearDuplicateMinDifferencePercent { get; set; } = (int)Math.Round(SimilarityRules.DefaultMinDifference * 100);
    public NearDuplicateMedia NearDuplicateMedia { get; set; } = NearDuplicateMedia.Pictures;

    /// <summary>What the Near duplicates page looks for; only lesser copies at first.</summary>
    public bool FindLesserCopies { get; set; } = true;
    public bool FindExactCopies { get; set; }
    public bool FindMemes { get; set; }
    public bool FindDoubtful { get; set; }

    /// <summary>The folder last searched for near duplicates; empty means the library.</summary>
    public string NearDuplicateFolder { get; set; } = "";

    /// <summary>Read from files written before <see cref="NearDuplicateMedia"/>: true meant pictures and videos.</summary>
    [JsonPropertyName("NearDuplicateVideos")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? LegacyNearDuplicateVideos { get; set; }

    /// <summary>The folder last looked at in Activity log; empty means the library.</summary>
    public string ActivityFolder { get; set; } = "";

    /// <summary>The folder last looked at in Review folders; empty means the library.</summary>
    public string ReviewFolder { get; set; } = "";

    public double VideoTargetMbps { get; set; } = VideoCompressor.DefaultMbps;

    /// <summary>The folder last scanned for videos to compress.</summary>
    public string CompressFolder { get; set; } = "";
    public bool CompressSubfolders { get; set; } = true;
    public bool VideoFastMode { get; set; }

    /// <summary>Light, dark, or as Windows' app mode (the default).</summary>
    public Appearance Appearance { get; set; } = Appearance.System;

    public string? LastSection { get; set; }
    public int WindowWidth { get; set; }
    public int WindowHeight { get; set; }
    public bool WindowMaximized { get; set; }

    /// <summary>
    /// Reads the settings file. Without one, the library comes from the old <c>library.txt</c> if there is one,
    /// otherwise from <paramref name="defaultLibrary"/> when that folder exists.
    /// </summary>
    public static AppSettings Load(string path, string? legacyLibraryFile = null, string? defaultLibrary = null)
    {
        AppSettings settings;
        if (File.Exists(path))
        {
            if (ReadText(path) is not { } text)
            {
                settings = new()
                {
                    NotRead = $"{path} could not be read: another program has it open, or this account cannot read it. " +
                        "Close that program and try again.",
                };
            }
            else
            {
                try
                {
                    settings = JsonSerializer.Deserialize<AppSettings>(text, JsonOptions) ?? new();
                }
                catch (JsonException)
                {
                    // The defaults may only replace a broken file once a copy of it is kept: it is the only one.
                    settings = KeepBrokenCopy(path)
                        ? new()
                        : new()
                        {
                            NotRead = $"{path} is damaged, and a copy of it could not be kept as {Path.GetFileName(path)}.bad. " +
                                "Move it somewhere else to start with the default settings, then try again.",
                        };
                }
            }
        }
        else
        {
            settings = new() { LibraryPath = ReadLegacyLibrary(legacyLibraryFile) ?? "" };
            if (settings.LibraryPath.Length == 0 && defaultLibrary is not null && Directory.Exists(defaultLibrary))
            {
                settings.LibraryPath = defaultLibrary;
            }
        }

        settings.Normalize();
        return settings;
    }

    /// <summary>Writes the settings through a temporary file, so a crash never leaves half a file. False if it could not.</summary>
    public bool Save(string path)
    {
        if (NotRead is not null)
        {
            return false; // the file on disk holds the real settings: never write the defaults over them
        }

        Normalize();
        string temporary = path + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(temporary, JsonSerializer.Serialize(this, JsonOptions));
            File.Move(temporary, path, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try
            {
                File.Delete(temporary);
            }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
            {
            }

            return false;
        }
    }

    /// <summary>Puts a folder first in the recent list (once, whatever its letter case), when the list is kept.</summary>
    public void AddRecentFolder(string folder)
    {
        folder = folder.Trim().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (!RememberRecentFolders || folder.Length == 0)
        {
            return;
        }

        RecentFolders.RemoveAll(f => string.Equals(f, folder, StringComparison.OrdinalIgnoreCase));
        RecentFolders.Insert(0, folder);
        Normalize();
    }

    /// <summary>Pulls every value back into the range the screens accept.</summary>
    public void Normalize()
    {
        LibraryPath = (LibraryPath ?? "").Trim();
        RecentFolders = [.. (RecentFolders ?? [])
            .Where(f => !string.IsNullOrWhiteSpace(f))
            .Select(f => f.Trim())
            .DistinctBy(f => f, StringComparer.OrdinalIgnoreCase)
            .Take(RememberRecentFolders ? MaxRecentFolders : 0)];
        NearDuplicateMaxDistance = Math.Clamp(NearDuplicateMaxDistance, MinDistance, MaxDistance);
        NearDuplicateMinDifferencePercent = Math.Clamp(NearDuplicateMinDifferencePercent, MinDifferencePercent, MaxDifferencePercent);
        if (LegacyNearDuplicateVideos == true && NearDuplicateMedia == NearDuplicateMedia.Pictures)
        {
            NearDuplicateMedia = NearDuplicateMedia.Both;
        }

        LegacyNearDuplicateVideos = null;
        NearDuplicateMedia = Enum.IsDefined(NearDuplicateMedia) ? NearDuplicateMedia : NearDuplicateMedia.Pictures;
        NearDuplicateFolder = (NearDuplicateFolder ?? "").Trim();
        Appearance = Enum.IsDefined(Appearance) ? Appearance : Appearance.System;
        CompressFolder = (CompressFolder ?? "").Trim();
        ReviewFolder = (ReviewFolder ?? "").Trim();
        ActivityFolder = (ActivityFolder ?? "").Trim();
        VideoTargetMbps = double.IsFinite(VideoTargetMbps)
            ? Math.Round(Math.Clamp(VideoTargetMbps, MinMbps, MaxMbps), 1)
            : VideoCompressor.DefaultMbps;
        WindowWidth = Math.Max(0, WindowWidth);
        WindowHeight = Math.Max(0, WindowHeight);
    }

    /// <summary>
    /// Why the settings file could not be read, and what to do about it, so these are only defaults that are not saved;
    /// null when it was read.
    /// </summary>
    [JsonIgnore]
    public string? NotRead { get; private set; }

    /// <summary>
    /// Loads the settings, again each time they could not be read and <paramref name="tryAgain"/> (shown the problem) says so.
    /// Null when the person gives up: the app must not run on defaults while their real settings are on disk, or it
    /// would sort without their library.
    /// </summary>
    public static AppSettings? LoadOrGiveUp(Func<AppSettings> load, Func<string, bool> tryAgain)
    {
        while (true)
        {
            AppSettings settings = load();
            if (settings.NotRead is not { } problem)
            {
                return settings;
            }

            if (!tryAgain(problem))
            {
                return null;
            }
        }
    }

    /// <summary>The file's text, trying for about a second while another program holds it; null when it cannot be read.</summary>
    private static string? ReadText(string path)
    {
        for (int attempt = 1; attempt <= 10; attempt++)
        {
            try
            {
                return File.ReadAllText(path);
            }
            catch (IOException) when (attempt < 10)
            {
                Thread.Sleep(100);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        return null;
    }

    private static string? ReadLegacyLibrary(string? file)
    {
        try
        {
            return file is not null && File.Exists(file) ? File.ReadAllText(file).Trim() : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static bool KeepBrokenCopy(string path)
    {
        try
        {
            File.Copy(path, path + ".bad", overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
