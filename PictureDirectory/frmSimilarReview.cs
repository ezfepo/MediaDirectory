using System.Runtime.InteropServices;
using System.Diagnostics;
using System.Drawing.Drawing2D;

namespace PictureDirectory;

/// <summary>
/// Shows each lesser copy next to the file it would be kept for, so the user can untick the wrong ones
/// before anything is moved. Double-click a picture to open the file.
/// </summary>
internal sealed class frmSimilarReview : Form
{
    private const int ThumbSize = 180;
    private const string MoveColumn = "Move";
    private const string KeptColumn = "Kept";
    private const string CopyColumn = "Copy";
    private const string DetailsColumn = "Details";

    private readonly string _root;
    private readonly List<SimilarCandidate> _candidates;
    private readonly Dictionary<string, Image> _thumbnails = new(StringComparer.OrdinalIgnoreCase);
    private readonly DataGridView _grid = new()
    {
        Dock = DockStyle.Fill,
        AllowUserToAddRows = false,
        AllowUserToDeleteRows = false,
        AllowUserToResizeRows = false,
        RowHeadersVisible = false,
        SelectionMode = DataGridViewSelectionMode.FullRowSelect,
        BackgroundColor = SystemColors.Window,
        AutoGenerateColumns = false,
    };
    private readonly Button _btnCheckAll = new() { Text = "Check all", AutoSize = true };
    private readonly Button _btnUncheckAll = new() { Text = "Uncheck all", AutoSize = true };
    private readonly Button _btnMove = new() { Text = $"Move checked copies to {SimilarFinder.SimilarFolder}", AutoSize = true };
    private readonly Button _btnClose = new() { Text = "Close", AutoSize = true, DialogResult = DialogResult.Cancel };
    private readonly Label _lblStatus = new() { AutoSize = true, Padding = new Padding(6, 8, 0, 0) };

    public frmSimilarReview(string root, IEnumerable<SimilarCandidate> candidates)
    {
        _root = root;
        _candidates = [.. candidates];

        Text = $"Review similar files ({_candidates.Count})";
        ClientSize = new Size(1000, 700);
        StartPosition = FormStartPosition.CenterParent;
        CancelButton = _btnClose;

        _grid.Columns.Add(new DataGridViewCheckBoxColumn { Name = MoveColumn, HeaderText = "Move", Width = 50 });
        _grid.Columns.Add(new DataGridViewImageColumn
        {
            Name = KeptColumn, HeaderText = "Kept", Width = ThumbSize + 10, ImageLayout = DataGridViewImageCellLayout.Zoom, ReadOnly = true,
        });
        _grid.Columns.Add(new DataGridViewImageColumn
        {
            Name = CopyColumn, HeaderText = "Copy (would be moved)", Width = ThumbSize + 10, ImageLayout = DataGridViewImageCellLayout.Zoom, ReadOnly = true,
        });
        _grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            Name = DetailsColumn, HeaderText = "Details", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, ReadOnly = true,
            DefaultCellStyle = new DataGridViewCellStyle { WrapMode = DataGridViewTriState.True, Alignment = DataGridViewContentAlignment.TopLeft },
        });
        _grid.RowTemplate.Height = ThumbSize + 10;

        foreach (SimilarCandidate c in _candidates)
        {
            int index = _grid.Rows.Add(true, null, null, Describe(c));
            _grid.Rows[index].Tag = c;
        }

        _grid.CellFormatting += OnCellFormatting;
        _grid.CellDoubleClick += OnCellDoubleClick;
        _grid.CurrentCellDirtyStateChanged += (_, _) =>
        {
            if (_grid.IsCurrentCellDirty)
            {
                _grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
            }
        };
        _grid.CellValueChanged += (_, _) => UpdateStatus();

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(6) };
        buttons.Controls.AddRange([_btnCheckAll, _btnUncheckAll, _btnMove, _btnClose, _lblStatus]);
        Controls.Add(_grid);
        Controls.Add(buttons);

        _btnCheckAll.Click += (_, _) => SetAll(true);
        _btnUncheckAll.Click += (_, _) => SetAll(false);
        _btnMove.Click += (_, _) => MoveChecked();
        FormClosed += (_, _) =>
        {
            foreach (Image image in _thumbnails.Values)
            {
                image.Dispose();
            }
        };

        UpdateStatus();
    }

    private static string Describe(SimilarCandidate c) => string.Join(Environment.NewLine,
        $"Kept: {c.KeeperPath}",
        $"      {c.KeeperWidth}x{c.KeeperHeight}, {Megabytes(c.KeeperSize)}",
        $"Copy: {c.CopyPath}",
        $"      {c.CopyWidth}x{c.CopyHeight}, {Megabytes(c.CopySize)}",
        $"Difference: {c.Distance} of 64 bits" + (c.IsVideo ? " (worst of 3 frames)" : ""),
        "Double-click a picture to open it.");

    private static string Megabytes(long bytes) => $"{bytes / 1_048_576.0:0.0} MB";

    private void OnCellFormatting(object? sender, DataGridViewCellFormattingEventArgs e)
    {
        if (e.RowIndex < 0 || _grid.Rows[e.RowIndex].Tag is not SimilarCandidate c)
        {
            return;
        }

        string? column = _grid.Columns[e.ColumnIndex].Name;
        if (column is KeptColumn or CopyColumn)
        {
            // Loaded only when the row is shown, so a long list opens at once.
            e.Value = Thumbnail(column == KeptColumn ? c.KeeperPath : c.CopyPath, c.IsVideo);
            e.FormattingApplied = true;
        }
    }

    private Image Thumbnail(string path, bool isVideo)
    {
        if (!_thumbnails.TryGetValue(path, out Image? image))
        {
            image = isVideo ? Placeholder("Video" + Environment.NewLine + "double-click to play") : LoadThumbnail(path);
            _thumbnails[path] = image;
        }

        return image;
    }

    private static Image LoadThumbnail(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            using Image source = Image.FromStream(stream, useEmbeddedColorManagement: false, validateImageData: false);
            RotateFlipType rotation = ImageHash.ReadRotation(source);

            double scale = Math.Min((double)ThumbSize / source.Width, (double)ThumbSize / source.Height);
            int width = Math.Max(1, (int)(source.Width * scale));
            int height = Math.Max(1, (int)(source.Height * scale));
            var thumbnail = new Bitmap(width, height);
            using (Graphics g = Graphics.FromImage(thumbnail))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                g.DrawImage(source, new Rectangle(0, 0, width, height));
            }

            thumbnail.RotateFlip(rotation);
            return thumbnail;
        }
        catch (Exception ex) when (ex is ArgumentException or OutOfMemoryException or IOException or UnauthorizedAccessException or ExternalException)
        {
            return Placeholder("Cannot show");
        }
    }

    private static Bitmap Placeholder(string text)
    {
        var bitmap = new Bitmap(ThumbSize, ThumbSize);
        using Graphics g = Graphics.FromImage(bitmap);
        g.Clear(Color.Gainsboro);
        using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString(text, SystemFonts.DefaultFont, Brushes.DimGray, new RectangleF(0, 0, ThumbSize, ThumbSize), format);
        return bitmap;
    }

    private void OnCellDoubleClick(object? sender, DataGridViewCellEventArgs e)
    {
        if (e.RowIndex < 0 || _grid.Rows[e.RowIndex].Tag is not SimilarCandidate c)
        {
            return;
        }

        string? column = _grid.Columns[e.ColumnIndex].Name;
        string? path = column == KeptColumn ? c.KeeperPath : column == CopyColumn ? c.CopyPath : null;
        if (path is not null && File.Exists(path))
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();
        }
    }

    private void SetAll(bool value)
    {
        foreach (DataGridViewRow row in _grid.Rows)
        {
            row.Cells[MoveColumn].Value = value;
        }

        UpdateStatus();
    }

    private List<DataGridViewRow> CheckedRows() =>
        [.. _grid.Rows.Cast<DataGridViewRow>().Where(r => r.Cells[MoveColumn].Value is true)];

    private void UpdateStatus() => _lblStatus.Text = $"{CheckedRows().Count} of {_grid.Rows.Count} checked";

    private void MoveChecked()
    {
        List<DataGridViewRow> rows = CheckedRows();
        if (rows.Count == 0)
        {
            return;
        }

        if (MessageBox.Show(this, $"Move {rows.Count} files to {SimilarFinder.SimilarFolder}? Nothing is deleted.", Text,
                MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
        {
            return;
        }

        Cursor = Cursors.WaitCursor;
        int moved = 0;
        int failed = 0;
        try
        {
            foreach (DataGridViewRow row in rows)
            {
                (int m, int f) = SimilarFinder.MoveCopies(_root, [(SimilarCandidate)row.Tag!], null);
                moved += m;
                failed += f;
                if (m > 0)
                {
                    _grid.Rows.Remove(row);
                }
            }
        }
        finally
        {
            Cursor = Cursors.Default;
        }

        UpdateStatus();
        MessageBox.Show(this, $"Moved: {moved}." + (failed > 0 ? $" Not moved (missing, locked or in a reviewed folder): {failed}." : "") +
            $" Details in {SimilarFinder.LogFileName}.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
    }
}
