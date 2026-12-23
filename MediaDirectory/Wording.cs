namespace MediaDirectory;

/// <summary>Counts and sizes in the words the pages and reports use.</summary>
internal static class Wording
{
    /// <summary>"1 file", "3 files".</summary>
    public static string Plural(int count, string noun) => count == 1 ? $"1 {noun}" : $"{count} {noun}s";

    /// <summary>"61%" for 0.615: how far an operation is, never rounded up to 100% before it ends.</summary>
    public static string Percent(double fraction) =>
        $"{Math.Floor(Math.Clamp(double.IsNaN(fraction) ? 0 : fraction, 0, 1) * 100).ToString(System.Globalization.CultureInfo.InvariantCulture)}%";

    /// <summary>"850 MB" below a gigabyte, "12.4 GB" above.</summary>
    public static string SizeText(long bytes) =>
        bytes >= 1_073_741_824 ? $"{bytes / 1073741824.0:N1} GB" : $"{Math.Round(bytes / 1048576.0):N0} MB";

    /// <summary>"2.4 MB" from a megabyte up, "180 KB" below (never "0 KB").</summary>
    public static string FileSize(long bytes) =>
        bytes >= 1_048_576 ? $"{bytes / 1_048_576.0:0.0} MB" : $"{Math.Max(1, (bytes + 512) / 1024)} KB";
}
