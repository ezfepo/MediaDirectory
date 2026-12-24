namespace MediaDirectory;

/// <summary>What "Delete both" did: the pairs that are gone, those left alone and why, and why it stopped early, if it did.</summary>
internal sealed record PairOutcome(IReadOnlyList<SimilarCandidate> Done, IReadOnlyList<(SimilarCandidate Pair, string Reason)> NotDone, string? Stopped);

/// <summary>
/// "Delete both" on the Near duplicates page: sends a copy and the file it would be kept for to the Recycle Bin, for pictures
/// nobody wants in any version. Never for good: both files are checked before either is touched, so a pair goes whole or stays,
/// unless Windows refuses the second one. Each file is a row of <see cref="ReviewFolders.LogFileName"/>, opened before the first.
/// </summary>
internal static class PairRecycler
{
    /// <summary>Why this pair cannot go to the Recycle Bin; null when it can. A keeper already <paramref name="gone"/> in this run is fine.</summary>
    internal static string? WhyNot(SimilarCandidate pair, IReadOnlySet<string> gone)
    {
        (string Path, long Size)[] files = gone.Contains(pair.KeeperPath)
            ? [(pair.CopyPath, pair.CopySize)]
            : [(pair.CopyPath, pair.CopySize), (pair.KeeperPath, pair.KeeperSize)];
        foreach ((string path, long size) in files)
        {
            string name = Path.GetFileName(path);
            var file = new FileInfo(path);
            if (!file.Exists)
            {
                return $"{name} is not there anymore";
            }

            if (file.Length != size)
            {
                return $"{name} changed since the search";
            }

            if (SimilarityRules.IsInReviewedFolder(path))
            {
                return $"{name} is in a reviewed day folder, which is always kept";
            }

            if (!ReviewFolders.RecycleBinAvailable(path))
            {
                return $"Windows would delete {name} for good (no Recycle Bin there, or it is off or too small)";
            }
        }

        return null;
    }

    /// <param name="openLog">Opens the log for a root; tests pass a log that fails. Defaults to the real file.</param>
    public static PairOutcome Recycle(string root, IEnumerable<SimilarCandidate> pairs, Func<string, StreamWriter>? openLog = null)
    {
        List<SimilarCandidate> done = [];
        List<(SimilarCandidate, string)> notDone = [];
        HashSet<string> gone = new(StringComparer.OrdinalIgnoreCase);
        StreamWriter? log = null;
        string? stopped = null;
        try
        {
            foreach (SimilarCandidate pair in pairs)
            {
                string? whyNot;
                try
                {
                    whyNot = WhyNot(pair, gone);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    whyNot = ex.Message;
                }

                if (whyNot is not null)
                {
                    notDone.Add((pair, whyNot));
                    continue;
                }

                try
                {
                    log ??= (openLog ?? ReviewFolders.OpenLog)(root);
                }
                catch (IOException ex)
                {
                    stopped = ex.Message;
                    break;
                }

                // The copy first: should Windows refuse the second file, the better version is the one that stays.
                foreach (string path in new[] { pair.CopyPath, pair.KeeperPath }.Where(p => !gone.Contains(p)))
                {
                    string name = Path.GetFileName(path);
                    if (!ReviewFolders.SendToRecycleBin(path) || File.Exists(path))
                    {
                        whyNot = $"Windows did not move {name} to the Recycle Bin" +
                            (gone.Contains(pair.CopyPath) ? $"; its copy {Path.GetFileName(pair.CopyPath)} is there" : "");
                        break;
                    }

                    gone.Add(path);
                    try
                    {
                        log.WriteLine(ReviewFolders.Row("recycled", path, ""));
                        log.Flush();
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        ReviewFolders.DiscardLog(log);
                        log = null;
                        stopped = $"{ReviewFolders.LogFileName} could not be written ({ex.Message}), so the rest was not done; {name} is in the Recycle Bin.";
                        break;
                    }
                }

                if (gone.Contains(pair.CopyPath) && gone.Contains(pair.KeeperPath))
                {
                    done.Add(pair);
                }
                else if (whyNot is not null)
                {
                    notDone.Add((pair, whyNot));
                }

                if (stopped is not null)
                {
                    break;
                }
            }
        }
        finally
        {
            try
            {
                log?.Dispose();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // every row that counts was flushed already
            }
        }

        return new(done, notDone, stopped);
    }

    /// <summary>
    /// The question before deleting. Pairs can share the kept file, so it counts files, and says how many copies in other rows
    /// (<paramref name="all"/> is the whole list) are left without the file they were compared with.
    /// </summary>
    public static string Question(IReadOnlyCollection<SimilarCandidate> pairs, IEnumerable<SimilarCandidate> all)
    {
        HashSet<string> keepers = new(pairs.Select(p => p.KeeperPath), StringComparer.OrdinalIgnoreCase);
        int others = all.Except(pairs).Count(c => keepers.Contains(c.KeeperPath));
        string text = $"Move {Wording.Plural(keepers.Count + pairs.Count, "file")} to the Recycle Bin, the kept ones included? " +
            "No version of these stays in the folder, but you can restore them from the Recycle Bin.";
        if (others > 0)
        {
            text += Environment.NewLine + Environment.NewLine +
                (others == 1 ? "1 other copy of them, in a row not selected, stays where it is." : $"{others} other copies of them, in rows not selected, stay where they are.");
        }

        return text + Environment.NewLine + Environment.NewLine + "If Windows ever asks to delete a file for good, choose No.";
    }

    /// <summary>The page's title and notes after deleting: what went, what did not and why (the first few).</summary>
    public static (string Title, string Notes) Describe(PairOutcome outcome)
    {
        List<string> notes = [];
        if (outcome.NotDone.Count > 0)
        {
            notes.Add($"{Wording.Plural(outcome.NotDone.Count, "pair")} not done: " +
                string.Join("; ", outcome.NotDone.Take(3).Select(n => n.Reason)) +
                (outcome.NotDone.Count > 3 ? $"; and {outcome.NotDone.Count - 3} more." : "."));
        }

        if (outcome.Stopped is not null)
        {
            notes.Add(outcome.Stopped);
        }

        return ($"Moved both files of {Wording.Plural(outcome.Done.Count, "pair")} to the Recycle Bin", string.Join(Environment.NewLine, notes));
    }
}
