namespace MediaDirectory;

/// <summary>What the Sort page and the saved settings say about a run, in words.</summary>
internal static class SortReport
{
    /// <summary>The warnings under the counts: files left in place or failed, a skipped classifier, an unsaved cache.</summary>
    public static IReadOnlyList<string> Notes(OrganizeSummary counts, bool preview)
    {
        List<string> notes = [];
        if (counts.LogFailed is not null)
        {
            notes.Add(counts.LogFailed + " The files not reached yet are where they were.");
        }

        if (counts.LeftInPlace > 0)
        {
            notes.Add(preview
                ? $"{Wording.Plural(counts.LeftInPlace, "file")} would be left in place: a file with the same name is already in its day folder."
                : $"{Wording.Plural(counts.LeftInPlace, "file")} left in place: a file with the same name is already in its day folder.");
        }

        if (counts.Failed > 0)
        {
            notes.Add(preview
                ? $"{Wording.Plural(counts.Failed, "file")} could not be read; the list says why."
                : $"{Wording.Plural(counts.Failed, "file")} could not be handled; the run log says why.");
        }

        if (counts.ClassifierUnavailable)
        {
            notes.Add("The memes and flyers check is not available on this Windows install, so it was skipped.");
        }

        if (counts.VideosNotChecked)
        {
            notes.Add("WhatsApp videos were not checked for ads and text: ffmpeg was not found.");
        }

        if (counts.CacheNotSaved is not null)
        {
            notes.Add($"The library hash cache could not be saved, so the next duplicate check will take longer ({counts.CacheNotSaved}).");
        }

        return notes;
    }

    /// <summary>One line for the last run, kept in the settings: "120 sorted, 3 duplicates, cancelled".</summary>
    public static string ShortSummary(OrganizeSummary s)
    {
        List<string> parts = [$"{s.Dated} sorted"];
        if (s.Duplicates > 0)
        {
            parts.Add($"{s.Duplicates} duplicates");
        }

        if (s.Review + s.Classified > 0)
        {
            parts.Add($"{s.Review + s.Classified} set aside to review");
        }

        if (s.Failed > 0)
        {
            parts.Add($"{s.Failed} errors");
        }

        if (s.Cancelled)
        {
            parts.Add("cancelled");
        }

        return string.Join(", ", parts);
    }
}
