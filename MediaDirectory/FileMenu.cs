using System.Diagnostics;

namespace MediaDirectory;

/// <summary>
/// The right-click actions on a file in a list: open it, show it in Explorer, copy its path; for a compressed video,
/// play it, its original or both.
/// </summary>
internal static class FileMenu
{
    /// <summary>The actions on a compressed video and its original, or on any other file.</summary>
    public static void FillVideo(ContextMenuStrip menu, string path)
    {
        menu.Items.Clear();
        if (VideoCompressor.FindOriginal(path) is { } original)
        {
            menu.Items.Add("Play new video", null, (_, _) => Open(path));
            menu.Items.Add("Play original video", null, (_, _) => Open(original));
            menu.Items.Add("Play both to compare", null, (_, _) =>
            {
                Open(original);
                Open(path);
            });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Show new video in folder", null, (_, _) => ShowInFolder(path));
            menu.Items.Add("Show original video in folder", null, (_, _) => ShowInFolder(original));
            menu.Items.Add("Copy path", null, (_, _) => Clipboard.SetText(path));
        }
        else
        {
            FillFile(menu, path, "Play video");
        }
    }

    /// <summary>Open, show in folder, copy path.</summary>
    public static void FillFile(ContextMenuStrip menu, string path, string open = "Open")
    {
        menu.Items.Clear();
        menu.Items.Add(open, null, (_, _) => Open(path)).Font = new Font(menu.Font, FontStyle.Bold); // what a double-click does
        menu.Items.Add("Show in folder", null, (_, _) => ShowInFolder(path));
        menu.Items.Add("Copy path", null, (_, _) => Clipboard.SetText(path));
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

    /// <summary>The video menu on a grid of videos (compression list).</summary>
    public static void Attach(DataGridView grid, Func<int, string> pathOfRow, Action<ContextMenuStrip>? addItems = null) =>
        AttachMenu(grid, row => pathOfRow(row), (menu, path) =>
        {
            FillVideo(menu, path);
            addItems?.Invoke(menu);
        });

    /// <summary>The file menu on a grid of files, plus a double-click that opens the file.</summary>
    public static void AttachFiles(DataGridView grid, Func<int, string?> pathOfRow)
    {
        AttachMenu(grid, pathOfRow, (menu, path) => FillFile(menu, path));
        grid.CellDoubleClick += (_, e) =>
        {
            if (e.RowIndex >= 0 && pathOfRow(e.RowIndex) is { } path)
            {
                Open(path);
            }
        };
    }

    /// <summary>The same menu on a picture (near-duplicate thumbnails), plus a double-click that opens it.</summary>
    public static void AttachFile(Control control, Func<string?> path)
    {
        var menu = new ContextMenuStrip();
        control.MouseUp += (_, e) =>
        {
            if (e.Button == MouseButtons.Right && path() is { } file)
            {
                FillFile(menu, file);
                menu.Show(control, e.Location);
            }
        };
        control.DoubleClick += (_, _) =>
        {
            if (path() is { } file)
            {
                Open(file);
            }
        };
    }

    /// <summary>Shows the menu for the right-clicked row, which becomes the selected one if it was not.</summary>
    private static void AttachMenu(DataGridView grid, Func<int, string?> pathOfRow, Action<ContextMenuStrip, string> fill)
    {
        var menu = new ContextMenuStrip();
        grid.CellMouseDown += (_, e) =>
        {
            if (e.Button != MouseButtons.Right || e.RowIndex < 0 || pathOfRow(e.RowIndex) is not { } path)
            {
                return;
            }

            if (!grid.Rows[e.RowIndex].Selected)
            {
                grid.ClearSelection();
                grid.Rows[e.RowIndex].Selected = true;
            }

            fill(menu, path);
            menu.Show(Cursor.Position);
        };
    }

    private static void Missing(string path) =>
        MessageBox.Show($"{path} is not there anymore.", "Media Directory", MessageBoxButtons.OK, MessageBoxIcon.Information);
}
