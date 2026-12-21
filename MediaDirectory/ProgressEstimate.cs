namespace MediaDirectory;

/// <summary>Time left and durations in the words the progress screens use.</summary>
internal static class ProgressEstimate
{
    /// <summary>
    /// The time the rest will take at the pace so far, or null while there is too little to go on
    /// (fewer than 3 files or 2 seconds) or nothing left.
    /// </summary>
    public static TimeSpan? Remaining(int done, int total, TimeSpan elapsed)
    {
        if (done < 3 || done >= total || elapsed < TimeSpan.FromSeconds(2))
        {
            return null;
        }

        return TimeSpan.FromTicks(elapsed.Ticks / done * (total - done));
    }

    public static string DescribeRemaining(TimeSpan remaining) => remaining.TotalMinutes switch
    {
        < 1 => "Less than a minute left",
        < 1.5 => "About 1 minute left",
        < 60 => $"About {Math.Round(remaining.TotalMinutes)} minutes left",
        _ => $"About {(int)remaining.TotalHours} h {remaining.Minutes} min left",
    };

    public static string Duration(TimeSpan duration) => duration.TotalSeconds switch
    {
        < 60 => $"{Math.Max(1, (int)Math.Round(duration.TotalSeconds))} s",
        < 3600 => $"{(int)duration.TotalMinutes} min {duration.Seconds} s",
        _ => $"{(int)duration.TotalHours} h {duration.Minutes} min",
    };
}
