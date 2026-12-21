namespace PictureDirectory;

public partial class frmMain : Form
{
    private static readonly string DefaultLibrary = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);

    private static readonly string LibrarySettingPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "PictureDirectory", "library.txt");

    public frmMain()
    {
        InitializeComponent();
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        txtLibrary.Text = LoadLibraryPath();
    }

    private void btnSelect_Click(object sender, EventArgs e)
    {
        if (fbdMain.ShowDialog() == DialogResult.OK)
        {
            txtDirectory.Text = fbdMain.SelectedPath;
        }
    }

    private void btnLibrary_Click(object sender, EventArgs e)
    {
        if (fbdMain.ShowDialog() == DialogResult.OK)
        {
            txtLibrary.Text = fbdMain.SelectedPath;
        }
    }

    private void btnCompress_Click(object sender, EventArgs e)
    {
        using var form = new frmCompress(txtDirectory.Text, txtLibrary.Text.Trim());
        form.Icon = Icon;
        form.ShowDialog(this);
    }

    private void btnSimilar_Click(object sender, EventArgs e)
    {
        string folder = Directory.Exists(txtLibrary.Text.Trim()) ? txtLibrary.Text.Trim() : txtDirectory.Text;
        using var form = new frmSimilar(folder);
        form.Icon = Icon;
        form.ShowDialog(this);
    }

    private async void btnProcess_Click(object sender, EventArgs e)
    {
        string directory = txtDirectory.Text;

        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            MessageBox.Show(this, "Please select a valid directory first.", "PictureDirectory",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        string library = txtLibrary.Text.Trim();
        if (chkDuplicates.Checked && library.Length > 0 && !Directory.Exists(library))
        {
            MessageBox.Show(this, "The library folder does not exist.", "PictureDirectory",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        SaveLibraryPath(library);

        var options = new OrganizeOptions(directory, library, chkDuplicates.Checked, chkReview.Checked, chkClassifier.Checked, chkGroupByMonth.Checked);
        var progress = new Progress<string>(message => lblStatus.Text = message);

        SetBusy(true);
        try
        {
            OrganizeSummary summary = await Task.Run(() => MediaOrganizer.RunAsync(options, progress));
            lblStatus.Text = "Done.";
            MessageBox.Show(this, BuildSummaryText(summary), "PictureDirectory",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            lblStatus.Text = "Error.";
            MessageBox.Show(this, ex.Message, "PictureDirectory", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void SetBusy(bool busy)
    {
        Cursor = busy ? Cursors.WaitCursor : Cursors.Default;
        btnProcess.Enabled = btnSelect.Enabled = btnLibrary.Enabled = btnCompress.Enabled = btnSimilar.Enabled = !busy;
        chkDuplicates.Enabled = chkReview.Enabled = chkClassifier.Enabled = chkGroupByMonth.Enabled = !busy;
    }

    private static string BuildSummaryText(OrganizeSummary s)
    {
        List<string> lines =
        [
            $"Moved to day folders: {s.Dated}",
            $"Exact duplicates → {MediaOrganizer.DuplicatesFolder}: {s.Duplicates}",
            $"Memes, flyers and screenshots → {MediaOrganizer.ClassifiedFolder}: {s.Classified}",
            $"Doubtful → {MediaOrganizer.ReviewFolder}: {s.Review}",
        ];

        if (s.LeftInPlace > 0)
        {
            lines.Add($"Left in place (a file with that name already existed): {s.LeftInPlace}");
        }

        if (s.Failed > 0)
        {
            lines.Add($"Errors: {s.Failed}");
        }

        if (s.LibraryFiles > 0)
        {
            lines.Add($"Library files compared: {s.LibraryFiles}");
        }

        if (s.ClassifierUnavailable)
        {
            lines.Add("");
            lines.Add("The content classifier is not available on this Windows install (face detection or OCR), so it was skipped.");
        }

        lines.Add("");
        lines.Add($"Per-file details in {MediaOrganizer.LogFileName}.");
        return string.Join(Environment.NewLine, lines);
    }

    private static string LoadLibraryPath()
    {
        try
        {
            if (File.Exists(LibrarySettingPath))
            {
                return File.ReadAllText(LibrarySettingPath).Trim();
            }
        }
        catch (IOException)
        {
        }

        return Directory.Exists(DefaultLibrary) ? DefaultLibrary : string.Empty;
    }

    private static void SaveLibraryPath(string path)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LibrarySettingPath)!);
            File.WriteAllText(LibrarySettingPath, path);
        }
        catch (IOException)
        {
        }
    }
}
