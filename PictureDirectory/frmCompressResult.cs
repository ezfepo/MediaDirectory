using System.Diagnostics;

namespace PictureDirectory;

/// <summary>A video that was left as it was, with a reason a person can act on and the technical detail.</summary>
internal sealed record CompressFailure(VideoInfo Video, string Reason, string Detail);

/// <summary>What a compression run did, and which videos it left alone. Returns Retry to run those again.</summary>
internal sealed class frmCompressResult : Form
{
    private readonly DataGridView _grid = new()
    {
        Dock = DockStyle.Fill,
        ReadOnly = true,
        AllowUserToAddRows = false,
        AllowUserToDeleteRows = false,
        AllowUserToResizeRows = false,
        RowHeadersVisible = false,
        SelectionMode = DataGridViewSelectionMode.FullRowSelect,
        BackgroundColor = SystemColors.Window,
        AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells,
    };

    public frmCompressResult(
        int selected, int compressed, long savedBytes, bool cancelled,
        IReadOnlyList<CompressFailure> failures, string root, string logPath, bool anyConverted)
    {
        Text = "Compression result";
        ClientSize = new Size(1000, failures.Count > 0 ? 520 : 200);
        MinimumSize = new Size(600, 220);
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        ShowInTaskbar = false;

        int notTried = selected - compressed - failures.Count;
        var headline = new Label
        {
            Text = $"{(cancelled ? "Cancelled. " : "")}{compressed:N0} of {selected:N0} videos {(anyConverted ? "done" : "compressed")}",
            Font = new Font(Font.FontFamily, 16, FontStyle.Bold),
            AutoSize = true,
        };

        List<string> lines =
        [
            anyConverted && savedBytes < 100_000_000
                ? $"The originals are in {VideoCompressor.OriginalsFolder}. Converted videos take about the same space as before."
                : $"Space you will free by deleting {VideoCompressor.OriginalsFolder}: {savedBytes / 1073741824.0:N1} GB (from this run).",
            $"Play a few videos first: deleting that folder cannot be undone.",
        ];
        if (failures.Count > 0)
        {
            lines.Add($"{failures.Count:N0} could not be processed. Their originals are where they were, unchanged:");
        }

        if (notTried > 0)
        {
            lines.Add($"{notTried:N0} were not tried.");
        }

        var summary = new Label { Text = string.Join(Environment.NewLine, lines), AutoSize = true, Padding = new Padding(3, 6, 0, 0) };
        var top = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(9) };
        top.Controls.AddRange([headline, summary]);

        var btnClose = new Button { Text = "Close", AutoSize = true, DialogResult = DialogResult.Cancel };
        var btnRetry = new Button
        {
            Text = $"Retry these {failures.Count:N0}",
            AutoSize = true,
            DialogResult = DialogResult.Retry,
            Visible = failures.Count > 0,
        };
        var btnLog = new Button { Text = "Open full log", AutoSize = true };
        btnLog.Click += (_, _) => Open(logPath);
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(6) };
        buttons.Controls.AddRange([btnClose, btnRetry, btnLog]);

        if (failures.Count > 0)
        {
            Controls.Add(_grid);
            _grid.Columns.Add("file", "Video (double-click to play)");
            _grid.Columns.Add("folder", "Folder");
            _grid.Columns.Add("size", "Size MB");
            _grid.Columns.Add("reason", "What happened");
            _grid.Columns.Add("detail", "Technical detail");
            foreach (CompressFailure f in failures)
            {
                int row = _grid.Rows.Add(
                    Path.GetFileName(f.Video.Path),
                    Path.GetRelativePath(root, Path.GetDirectoryName(f.Video.Path)!),
                    Math.Round(f.Video.Size / 1048576.0, 1),
                    f.Reason,
                    f.Detail);
                _grid.Rows[row].Tag = f.Video.Path;
            }

            foreach (DataGridViewColumn column in _grid.Columns)
            {
                column.AutoSizeMode = DataGridViewAutoSizeColumnMode.DisplayedCells;
            }

            _grid.Columns["detail"]!.AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
            _grid.Columns["detail"]!.DefaultCellStyle.WrapMode = DataGridViewTriState.True;
            VideoMenu.Attach(_grid, row => (string)_grid.Rows[row].Tag!);
            _grid.CellDoubleClick += (_, e) =>
            {
                if (e.RowIndex >= 0)
                {
                    VideoMenu.Play((string)_grid.Rows[e.RowIndex].Tag!);
                }
            };
        }

        Controls.AddRange([top, buttons]);
        CancelButton = btnClose;
    }

    private static void Open(string path)
    {
        if (File.Exists(path))
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
    }
}
