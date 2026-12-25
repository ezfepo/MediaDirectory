namespace MediaDirectory;

/// <summary>
/// Files under a folder that are byte for byte the same. One of each group is kept: one in a reviewed day folder first (those
/// are never moved, so two of them both stay), then one without a copy number, then the one in the earliest folder.
/// Only files of the same size are read, and their hashes are remembered (<see cref="HashCache"/>).
/// </summary>
internal static class ExactCopies
{
    public static List<FoundFile> Find(string root, NearDuplicateMedia media, IProgress<ScanProgress>? progress, CancellationToken token = default)
    {
        root = Path.GetFullPath(root);
        progress?.Report(new ScanProgress(ScanStage.CheckingExactCopies, 0, 0));
        List<FileInfo> files = [.. LibrarySearch.Files(root, media).GroupBy(f => f.Length).Where(g => g.Count() > 1).SelectMany(g => g)];
        HashCache cache = HashCache.Load(root);
        List<(FileInfo File, string Hash)> hashed = [];
        try
        {
            for (int i = 0; i < files.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    hashed.Add((files[i], cache.GetHash(files[i].FullName)));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // gone or in use: it cannot be compared, so it is left alone
                }

                if (i % 20 == 19 || i == files.Count - 1)
                {
                    progress?.Report(new ScanProgress(ScanStage.CheckingExactCopies, i + 1, files.Count));
                }
            }
        }
        finally
        {
            try
            {
                cache.Save(); // also when cancelled
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The cache is only a speed-up.
            }
        }

        List<FoundFile> found = [];
        foreach (var group in hashed.GroupBy(h => (h.File.Length, h.Hash)))
        {
            List<FileInfo> same = [.. group.Select(g => g.File)
                .OrderBy(f => SimilarityRules.IsInReviewedFolder(f.FullName) ? 0 : 1)
                .ThenBy(f => ReviewFolders.WithoutCopyNumber(f.Name) == f.Name ? 0 : 1)
                .ThenBy(f => f.FullName, StringComparer.OrdinalIgnoreCase)];
            var kept = new KeptFile(same[0].FullName, same[0].Length, same[0].LastWriteTimeUtc.Ticks);
            found.AddRange(same.Skip(1).Where(f => !SimilarityRules.IsInReviewedFolder(f.FullName)).Select(f =>
                new FoundFile(FindKind.ExactCopies, f.FullName, f.Length, f.LastWriteTimeUtc.Ticks, $"exact duplicate of {kept.Path}", kept)));
        }

        return [.. found.OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase)];
    }
}
