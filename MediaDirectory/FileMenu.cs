using System.Diagnostics;

namespace MediaDirectory;

/// <summary>What a menu item does with its file.</summary>
internal enum FileAction { Open, OpenBoth, ShowInFolder, CopyPath, Separator }

/// <summary>One item of a file's right-click menu; the first one is what a double-click does.</summary>
internal sealed record FileMenuEntry(string Text, FileAction Action, string Path, string? Other = null);

/// <summary>
/// The right-click menu on a file, the same on every page (preview list, near-duplicate pictures, compression list):
/// open the picture or play the video, show it in its folder, copy its path; for a compressed video also its original.
/// </summary>
internal static class FileMenu
{
    /// <summary>The items for a file: by its kind, and with its original when it was compressed.</summary>
    public static IReadOnlyList<FileMenuEntry> Entries(string path, string? original)
    {
        bool video = VideoCompressor.IsVideo(path);
        if (video && original is not null)
        {
            return
            [
                new("Play new video", FileAction.Open, path),
                new("Play original video", FileAction.Open, original),
                new("Play both to compare", FileAction.OpenBoth, original, path),
                new("", FileAction.Separator, path),
                new("Show new video in folder", FileAction.ShowInFolder, path),
                new("Show original video in folder", FileAction.ShowInFolder, original),
                new("Copy path", FileAction.CopyPath, path),
            ];
        }

        string open = video ? "Play video" : MediaOrganizer.IsSupported(path) ? "Open picture" : "Open";
        return
        [
            new(open, FileAction.Open, path),
            new("Show in folder", FileAction.ShowInFolder, path),
            new("Copy path", FileAction.CopyPath, path),
        ];
    }

    /// <summary>Fills the menu for a file; the first item, in bold, is what a double-click does.</summary>
    public static void Fill(ContextMenuStrip menu, string path)
    {
        menu.Items.Clear();
        foreach (FileMenuEntry entry in Entries(path, VideoCompressor.IsVideo(path) ? VideoCompressor.FindOriginal(path) : null))
        {
            if (entry.Action == FileAction.Separator)
            {
                menu.Items.Add(new ToolStripSeparator());
                continue;
            }

            ToolStripItem item = menu.Items.Add(entry.Text, null, (_, _) => Run(entry));
            if (menu.Items.Count == 1)
            {
                item.Font = new Font(menu.Font, FontStyle.Bold);
            }
        }
    }

    /// <summary>Opens the file with its usual program; says so when it is not there anymore.</summary>
    public static void Open(string path)
    {
        if (!File.Exists(path))
        {
            Missing(path);
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            MessageBox.Show(ex.Message, "Media Directory", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    /// <summary>Opens the file's folder in Explorer with the file selected.</summary>
    public static void ShowInFolder(string path)
    {
        if (File.Exists(path))
        {
            Process.Start("explorer.exe", $"/select,\"{path}\"")?.Dispose();
        }
        else if (Path.GetDirectoryName(path) is { } folder && Directory.Exists(folder))
        {
            Process.Start("explorer.exe", $"\"{folder}\"")?.Dispose();
        }
        else
        {
            Missing(path);
        }
    }

    /// <summary>The menu on a grid of files, plus a double-click that does the first item; <paramref name="addItems"/> adds the page's own.</summary>
    public static void Attach(DataGridView grid, Func<int, string?> pathOfRow, Action<ContextMenuStrip>? addItems = null) =>
        Attach(grid, (row, _) => pathOfRow(row), addItems);

    /// <summary>The same, where the file depends on the cell (a row showing a file and the one it is a copy of).</summary>
    public static void Attach(DataGridView grid, Func<int, int, string?> pathOfCell, Action<ContextMenuStrip>? addItems = null)
    {
        var menu = new ContextMenuStrip();
        grid.CellMouseDown += (_, e) =>
        {
            if (e.Button != MouseButtons.Right || e.RowIndex < 0 || pathOfCell(e.RowIndex, e.ColumnIndex) is not { } path)
            {
                return;
            }

            if (!grid.Rows[e.RowIndex].Selected)
            {
                grid.ClearSelection();
                grid.Rows[e.RowIndex].Selected = true;
            }

            Fill(menu, path);
            addItems?.Invoke(menu);
            menu.Show(Cursor.Position);
        };
        grid.CellDoubleClick += (_, e) =>
        {
            if (e.RowIndex >= 0 && pathOfCell(e.RowIndex, e.ColumnIndex) is { } path)
            {
                Open(path);
            }
        };
    }

    private static void Run(FileMenuEntry entry)
    {
        switch (entry.Action)
        {
            case FileAction.Open:
                Open(entry.Path);
                break;
            case FileAction.OpenBoth:
                Open(entry.Path);
                Open(entry.Other!);
                break;
            case FileAction.ShowInFolder:
                ShowInFolder(entry.Path);
                break;
            case FileAction.CopyPath:
                Clipboard.SetText(entry.Path);
                break;
        }
    }

    private static void Missing(string path) =>
        MessageBox.Show($"{path} is not there anymore.", "Media Directory", MessageBoxButtons.OK, MessageBoxIcon.Information);
}
