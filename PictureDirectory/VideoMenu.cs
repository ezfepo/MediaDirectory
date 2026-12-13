using System.Diagnostics;

namespace PictureDirectory;

/// <summary>The right-click actions on a video: play it or its original, show them in Explorer.</summary>
internal static class VideoMenu
{
    public static void Fill(ContextMenuStrip menu, string path)
    {
        menu.Items.Clear();
        if (VideoCompressor.FindOriginal(path) is { } original)
        {
            menu.Items.Add("Play compressed video", null, (_, _) => Play(path));
            menu.Items.Add("Play original video", null, (_, _) => Play(original));
            menu.Items.Add("Play both to compare", null, (_, _) =>
            {
                Play(original);
                Play(path);
            });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Show compressed video in folder", null, (_, _) => ShowInFolder(path));
            menu.Items.Add("Show original video in folder", null, (_, _) => ShowInFolder(original));
        }
        else
        {
            menu.Items.Add("Play video", null, (_, _) => Play(path));
            menu.Items.Add("Show in folder", null, (_, _) => ShowInFolder(path));
        }

        menu.Items.Add("Copy path", null, (_, _) => Clipboard.SetText(path));
    }

    public static void Play(string path)
    {
        if (File.Exists(path))
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
    }

    private static void ShowInFolder(string path) => Process.Start("explorer.exe", $"/select,\"{path}\"");

    /// <summary>Shows the menu for the right-clicked row, which becomes the selected one if it was not.</summary>
    public static void Attach(DataGridView grid, Func<int, string> pathOfRow, Action<ContextMenuStrip>? addItems = null)
    {
        var menu = new ContextMenuStrip();
        grid.CellMouseDown += (_, e) =>
        {
            if (e.Button != MouseButtons.Right || e.RowIndex < 0)
            {
                return;
            }

            if (!grid.Rows[e.RowIndex].Selected)
            {
                grid.ClearSelection();
                grid.Rows[e.RowIndex].Selected = true;
            }

            Fill(menu, pathOfRow(e.RowIndex));
            addItems?.Invoke(menu);
            menu.Show(Cursor.Position);
        };
    }
}
