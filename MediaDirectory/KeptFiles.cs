using System.Globalization;

namespace MediaDirectory;

/// <summary>
/// Files the person looked at in the Near duplicates page and decided to keep ("Keep, don't show again"): memes and doubtful
/// files stop coming back in every search. The list is <see cref="FileName"/> in the folder searched; a file is known by its path
/// under that folder, its size and its time of change, so one that is edited or replaced is looked at again. Nothing is moved.
/// </summary>
internal sealed class KeptFiles
{
    public const string FileName = "_kept-files.tsv";

    /// <summary>First line of the list; a file that starts otherwise is not ours and is never written over.</summary>
    internal const string Header = "#mediadirectory-kept v1";

    private readonly string _root;
    private readonly HashSet<string> _keys;

    private KeptFiles(string root, HashSet<string> keys)
    {
        _root = root;
        _keys = keys;
    }

    public int Count => _keys.Count;

    /// <summary>The list of a folder; empty when there is none, or it cannot be read.</summary>
    public static KeptFiles Load(string root)
    {
        root = Path.GetFullPath(root);
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            string path = Path.Combine(root, FileName);
            if (File.Exists(path))
            {
                using IEnumerator<string> lines = File.ReadLines(path).GetEnumerator();
                if (lines.MoveNext() && lines.Current == Header)
                {
                    while (lines.MoveNext())
                    {
                        keys.Add(lines.Current);
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A list that cannot be read hides nothing.
        }

        return new KeptFiles(root, keys);
    }

    public bool Contains(FoundFile file) => _keys.Contains(Key(_root, file));

    /// <summary>Adds files to the list and saves it. False when it cannot be saved (nothing is hidden then).</summary>
    public static bool Add(string root, IEnumerable<FoundFile> files)
    {
        KeptFiles list = Load(root);
        if (list.IsForeign())
        {
            return false;
        }

        list._keys.UnionWith(files.Select(f => Key(list._root, f)));
        return list.Save();
    }

    /// <summary>Empties the list: the files come back in the next search. False when that could not be done.</summary>
    public static bool Clear(string root)
    {
        string path = Path.Combine(Path.GetFullPath(root), FileName);
        try
        {
            if (File.Exists(path) && !Load(root).IsForeign())
            {
                File.Delete(path);
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static string Key(string root, FoundFile file) =>
        string.Join('\t', Path.GetRelativePath(root, file.Path), file.Size.ToString(CultureInfo.InvariantCulture),
            file.Ticks.ToString(CultureInfo.InvariantCulture));

    /// <summary>A file with this name that is not a list of ours (someone else's): it is left alone.</summary>
    private bool IsForeign()
    {
        try
        {
            string path = Path.Combine(_root, FileName);
            return File.Exists(path) && File.ReadLines(path).FirstOrDefault() != Header;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    private bool Save()
    {
        string path = Path.Combine(_root, FileName);
        string temporary = path + ".tmp"; // swapped in whole: a stop halfway leaves the list as it was
        try
        {
            File.WriteAllLines(temporary, _keys.Order(StringComparer.OrdinalIgnoreCase).Prepend(Header));
            File.Move(temporary, path, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
