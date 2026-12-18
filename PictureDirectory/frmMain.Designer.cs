namespace PictureDirectory
{
    partial class frmMain
    {
        /// <summary>
        /// Required designer variable.
        /// </summary>
        private System.ComponentModel.IContainer components = null;

        /// <summary>
        /// Clean up any resources being used.
        /// </summary>
        /// <param name="disposing">true if managed resources should be disposed; otherwise, false.</param>
        protected override void Dispose(bool disposing)
        {
            if (disposing && (components != null))
            {
                components.Dispose();
            }
            base.Dispose(disposing);
        }

        #region Windows Form Designer generated code

        /// <summary>
        /// Required method for Designer support - do not modify
        /// the contents of this method with the code editor.
        /// </summary>
        private void InitializeComponent()
        {
            this.btnProcess = new System.Windows.Forms.Button();
            this.fbdMain = new System.Windows.Forms.FolderBrowserDialog();
            this.btnSelect = new System.Windows.Forms.Button();
            this.txtDirectory = new System.Windows.Forms.TextBox();
            this.btnLibrary = new System.Windows.Forms.Button();
            this.txtLibrary = new System.Windows.Forms.TextBox();
            this.chkDuplicates = new System.Windows.Forms.CheckBox();
            this.chkReview = new System.Windows.Forms.CheckBox();
            this.chkClassifier = new System.Windows.Forms.CheckBox();
            this.chkGroupByMonth = new System.Windows.Forms.CheckBox();
            this.lblStatus = new System.Windows.Forms.Label();
            this.btnCompress = new System.Windows.Forms.Button();
            this.btnSimilar = new System.Windows.Forms.Button();
            this.SuspendLayout();
            // 
            // btnProcess
            // 
            this.btnProcess.Location = new System.Drawing.Point(760, 12);
            this.btnProcess.Name = "btnProcess";
            this.btnProcess.Size = new System.Drawing.Size(75, 31);
            this.btnProcess.TabIndex = 1;
            this.btnProcess.Text = "Process";
            this.btnProcess.UseVisualStyleBackColor = true;
            this.btnProcess.Click += new System.EventHandler(this.btnProcess_Click);
            // 
            // btnSimilar
            // 
            this.btnSimilar.Location = new System.Drawing.Point(249, 12);
            this.btnSimilar.Name = "btnSimilar";
            this.btnSimilar.Size = new System.Drawing.Size(150, 31);
            this.btnSimilar.TabIndex = 3;
            this.btnSimilar.Text = "Find similar...";
            this.btnSimilar.UseVisualStyleBackColor = true;
            this.btnSimilar.Click += new System.EventHandler(this.btnSimilar_Click);
            // 
            // btnCompress
            // 
            this.btnCompress.Location = new System.Drawing.Point(93, 12);
            this.btnCompress.Name = "btnCompress";
            this.btnCompress.Size = new System.Drawing.Size(150, 31);
            this.btnCompress.TabIndex = 2;
            this.btnCompress.Text = "Compress videos...";
            this.btnCompress.UseVisualStyleBackColor = true;
            this.btnCompress.Click += new System.EventHandler(this.btnCompress_Click);
            // 
            // fbdMain
            // 
            this.fbdMain.ShowNewFolderButton = false;
            // 
            // btnSelect
            // 
            this.btnSelect.Location = new System.Drawing.Point(12, 12);
            this.btnSelect.Name = "btnSelect";
            this.btnSelect.Size = new System.Drawing.Size(75, 31);
            this.btnSelect.TabIndex = 0;
            this.btnSelect.Text = "Select";
            this.btnSelect.UseVisualStyleBackColor = true;
            this.btnSelect.Click += new System.EventHandler(this.btnSelect_Click);
            // 
            // txtDirectory
            // 
            this.txtDirectory.Anchor = ((System.Windows.Forms.AnchorStyles)(((System.Windows.Forms.AnchorStyles.Top | System.Windows.Forms.AnchorStyles.Left) 
            | System.Windows.Forms.AnchorStyles.Right)));
            this.txtDirectory.Location = new System.Drawing.Point(12, 49);
            this.txtDirectory.Name = "txtDirectory";
            this.txtDirectory.Size = new System.Drawing.Size(823, 22);
            this.txtDirectory.TabIndex = 3;
            // 
            // btnLibrary
            // 
            this.btnLibrary.Location = new System.Drawing.Point(12, 81);
            this.btnLibrary.Name = "btnLibrary";
            this.btnLibrary.Size = new System.Drawing.Size(75, 31);
            this.btnLibrary.TabIndex = 4;
            this.btnLibrary.Text = "Library";
            this.btnLibrary.UseVisualStyleBackColor = true;
            this.btnLibrary.Click += new System.EventHandler(this.btnLibrary_Click);
            // 
            // txtLibrary
            // 
            this.txtLibrary.Anchor = ((System.Windows.Forms.AnchorStyles)(((System.Windows.Forms.AnchorStyles.Top | System.Windows.Forms.AnchorStyles.Left) 
            | System.Windows.Forms.AnchorStyles.Right)));
            this.txtLibrary.Location = new System.Drawing.Point(93, 85);
            this.txtLibrary.Name = "txtLibrary";
            this.txtLibrary.PlaceholderText = "Library to check for duplicates (e.g. C:\\Photos)";
            this.txtLibrary.Size = new System.Drawing.Size(742, 22);
            this.txtLibrary.TabIndex = 5;
            // 
            // chkDuplicates
            // 
            this.chkDuplicates.AutoSize = true;
            this.chkDuplicates.Checked = true;
            this.chkDuplicates.CheckState = System.Windows.Forms.CheckState.Checked;
            this.chkDuplicates.Location = new System.Drawing.Point(12, 122);
            this.chkDuplicates.Name = "chkDuplicates";
            this.chkDuplicates.TabIndex = 6;
            this.chkDuplicates.Text = "Exact duplicates (against the library and each other) → _duplicates";
            this.chkDuplicates.UseVisualStyleBackColor = true;
            // 
            // chkReview
            // 
            this.chkReview.AutoSize = true;
            this.chkReview.Checked = true;
            this.chkReview.CheckState = System.Windows.Forms.CheckState.Checked;
            this.chkReview.Location = new System.Drawing.Point(12, 148);
            this.chkReview.Name = "chkReview";
            this.chkReview.TabIndex = 7;
            this.chkReview.Text = "Doubtful (screenshots, stickers, no EXIF and low resolution) → _review";
            this.chkReview.UseVisualStyleBackColor = true;
            // 
            // chkClassifier
            // 
            this.chkClassifier.AutoSize = true;
            this.chkClassifier.Checked = true;
            this.chkClassifier.CheckState = System.Windows.Forms.CheckState.Checked;
            this.chkClassifier.Location = new System.Drawing.Point(12, 174);
            this.chkClassifier.Name = "chkClassifier";
            this.chkClassifier.TabIndex = 8;
            this.chkClassifier.Text = "Content classifier (faces + text, local) → _memes_and_flyers";
            this.chkClassifier.UseVisualStyleBackColor = true;
            // 
            // chkGroupByMonth
            // 
            this.chkGroupByMonth.AutoSize = true;
            this.chkGroupByMonth.Location = new System.Drawing.Point(12, 204);
            this.chkGroupByMonth.Name = "chkGroupByMonth";
            this.chkGroupByMonth.TabIndex = 9;
            this.chkGroupByMonth.Text = "Group by month (yyyy-MM\\yyyy-MM-dd)";
            this.chkGroupByMonth.UseVisualStyleBackColor = true;
            // 
            // lblStatus
            // 
            this.lblStatus.Anchor = ((System.Windows.Forms.AnchorStyles)(((System.Windows.Forms.AnchorStyles.Top | System.Windows.Forms.AnchorStyles.Left) 
            | System.Windows.Forms.AnchorStyles.Right)));
            this.lblStatus.AutoEllipsis = true;
            this.lblStatus.Location = new System.Drawing.Point(12, 234);
            this.lblStatus.Name = "lblStatus";
            this.lblStatus.Size = new System.Drawing.Size(823, 20);
            this.lblStatus.TabIndex = 10;
            // 
            // frmMain
            // 
            this.AutoScaleDimensions = new System.Drawing.SizeF(8F, 16F);
            this.AutoScaleMode = System.Windows.Forms.AutoScaleMode.Font;
            this.ClientSize = new System.Drawing.Size(847, 264);
            this.Controls.Add(this.lblStatus);
            this.Controls.Add(this.btnCompress);
            this.Controls.Add(this.btnSimilar);
            this.Controls.Add(this.chkGroupByMonth);
            this.Controls.Add(this.chkClassifier);
            this.Controls.Add(this.chkReview);
            this.Controls.Add(this.chkDuplicates);
            this.Controls.Add(this.txtLibrary);
            this.Controls.Add(this.btnLibrary);
            this.Controls.Add(this.txtDirectory);
            this.Controls.Add(this.btnSelect);
            this.Controls.Add(this.btnProcess);
            this.MaximizeBox = false;
            this.MinimizeBox = false;
            this.Name = "frmMain";
            this.Text = "Picture Directory";
            this.ResumeLayout(false);
            this.PerformLayout();

        }

        #endregion

        private System.Windows.Forms.Button btnProcess;
        private System.Windows.Forms.FolderBrowserDialog fbdMain;
        private System.Windows.Forms.Button btnSelect;
        private System.Windows.Forms.TextBox txtDirectory;
        private System.Windows.Forms.Button btnLibrary;
        private System.Windows.Forms.TextBox txtLibrary;
        private System.Windows.Forms.CheckBox chkDuplicates;
        private System.Windows.Forms.CheckBox chkReview;
        private System.Windows.Forms.CheckBox chkClassifier;
        private System.Windows.Forms.CheckBox chkGroupByMonth;
        private System.Windows.Forms.Label lblStatus;
        private System.Windows.Forms.Button btnCompress;
        private System.Windows.Forms.Button btnSimilar;
    }
}

