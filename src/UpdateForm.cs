using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace PiaoMate
{
    /// <summary>发现新版本提示与下载进度对话框。</summary>
    public class UpdateForm : Form
    {
        readonly UpdateInfo info;
        readonly Version currentVersion;
        Label lblProgress;
        ProgressBar bar;
        Button btnUpdate, btnOpen, btnCancel;
        CancellationTokenSource dlCts;
        bool downloading;

        public string WorkDir { get; private set; }
        public string StagedDir { get; private set; }

        public UpdateForm(UpdateInfo info, Version currentVersion = null)
        {
            this.info = info ?? throw new ArgumentNullException("info");
            this.currentVersion = currentVersion ?? Updater.CurrentVersion;
            Text = "发现新版本 — 票小秘";
            AutoScaleMode = AutoScaleMode.Dpi;
            Font = new Font("Microsoft YaHei UI", 9f);
            ClientSize = new Size(520, 380);
            MinimumSize = new Size(440, 300);
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            MinimizeBox = false;
            BuildUi();
            FormClosing += (s, e) =>
            {
                if (dlCts != null) { dlCts.Cancel(); }
            };
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && dlCts != null)
            {
                dlCts.Cancel();
                dlCts.Dispose();
                dlCts = null;
            }
            base.Dispose(disposing);
        }

        void BuildUi()
        {
            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, Padding = new Padding(12) };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Controls.Add(root);

            string sizeText = info.AssetSize > 0 ? "（约 " + (info.AssetSize / 1024d / 1024d).ToString("F1") + " MB）" : "";
            var lblTitle = new Label
            {
                AutoSize = true,
                Font = new Font(Font.FontFamily, 10.5f, FontStyle.Bold),
                Text = "发现新版本 v" + info.VersionText + "（当前 v" + currentVersion.ToString(3) + "）" + sizeText,
                Margin = new Padding(0, 0, 0, 6)
            };
            root.Controls.Add(lblTitle, 0, 0);

            if (Settings.IsInternalEdition)
            {
                var lblWarn = new Label
                {
                    AutoSize = true,
                    ForeColor = Color.FromArgb(0x9A, 0x5B, 0x00),
                    Text = "提示：当前为内部版，GitHub 发布包为公开版，更新前会自动保留您现有的公司与本地配置。",
                    Margin = new Padding(0, 0, 0, 6)
                };
                root.Controls.Add(lblWarn, 0, 1);
            }

            string notes = string.IsNullOrWhiteSpace(info.Notes)
                ? "（本次发布未填写详细说明，可点击「打开发布页」查看。）"
                : info.Notes.Replace("\r\n", "\n").Replace("\n", Environment.NewLine);
            var txtNotes = new TextBox
            {
                Dock = DockStyle.Fill,
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                BackColor = SystemColors.Window,
                Text = notes
            };
            root.Controls.Add(txtNotes, 0, 2);

            var progPanel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, AutoSize = true, Margin = new Padding(0, 8, 0, 4) };
            lblProgress = new Label { AutoSize = true, Visible = false, Text = "准备下载…" };
            bar = new ProgressBar { Dock = DockStyle.Fill, Height = 18, Visible = false, Minimum = 0, Maximum = 100 };
            progPanel.Controls.Add(lblProgress, 0, 0);
            progPanel.Controls.Add(bar, 0, 1);
            root.Controls.Add(progPanel, 0, 3);

            var btns = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Margin = new Padding(0, 6, 0, 0) };
            btnCancel = new Button { Text = "暂不更新", AutoSize = true, Padding = new Padding(8, 2, 8, 2) };
            btnOpen = new Button { Text = "打开发布页", AutoSize = true, Padding = new Padding(8, 2, 8, 2) };
            btnUpdate = new Button { Text = "立即更新", AutoSize = true, Padding = new Padding(10, 2, 10, 2) };
            btnCancel.Click += (s, e) =>
            {
                if (downloading) { if (dlCts != null) dlCts.Cancel(); }
                else { DialogResult = DialogResult.Cancel; Close(); }
            };
            btnOpen.Click += (s, e) =>
            {
                try { Process.Start(info.ReleaseUrl.Length > 0 ? info.ReleaseUrl : Updater.ReleasesPageUrl); } catch { }
            };
            btnUpdate.Click += (s, e) => StartDownload();
            btns.Controls.Add(btnCancel);
            btns.Controls.Add(btnOpen);
            btns.Controls.Add(btnUpdate);
            root.Controls.Add(btns, 0, 4);
            AcceptButton = btnUpdate;
            CancelButton = btnCancel;
        }

        async void StartDownload()
        {
            if (downloading) return;
            string currentDir = AppDomain.CurrentDomain.BaseDirectory;
            if (!Updater.CanWriteDirectory(currentDir))
            {
                MessageBox.Show(this,
                    "当前程序所在目录没有写入权限，无法自动替换：\n" + currentDir + "\n\n请点击「打开发布页」手动下载更新，或以管理员身份运行。",
                    Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            downloading = true;
            btnUpdate.Enabled = false;
            btnOpen.Enabled = false;
            btnCancel.Text = "取消下载";
            lblProgress.Visible = bar.Visible = true;
            lblProgress.Text = "正在下载 v" + info.VersionText + " …";
            bar.Value = 0;

            dlCts = new CancellationTokenSource();
            string work = Path.Combine(Path.GetTempPath(), "PiaoMate_update_" + Guid.NewGuid().ToString("N"));
            var progress = new Progress<int>(pct =>
            {
                if (IsDisposed) return;
                bar.Value = Math.Max(0, Math.Min(100, pct));
                lblProgress.Text = pct >= 100
                    ? "下载完成，正在校验并解压更新包…"
                    : "正在下载 v" + info.VersionText + " … " + pct + "%";
            });

            try
            {
                string staged = await Updater.DownloadAndStageAsync(info, work, progress, dlCts.Token);
                if (IsDisposed) { CleanupDir(work); return; }
                WorkDir = work;
                StagedDir = staged;
                DialogResult = DialogResult.OK;
                Close();
            }
            catch (OperationCanceledException)
            {
                CleanupDir(work);
                if (!IsDisposed) ResetIdle("已取消下载。");
            }
            catch (Exception ex)
            {
                CleanupDir(work);
                if (!IsDisposed)
                {
                    ResetIdle("下载失败。");
                    MessageBox.Show(this, "下载或校验更新包失败：\n" + ex.Message + "\n\n您也可以点击「打开发布页」手动下载。",
                        Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
            finally
            {
                if (dlCts != null) { dlCts.Dispose(); dlCts = null; }
            }
        }

        void ResetIdle(string msg)
        {
            downloading = false;
            btnUpdate.Enabled = true;
            btnOpen.Enabled = true;
            btnCancel.Text = "暂不更新";
            lblProgress.Text = msg;
        }

        static void CleanupDir(string dir)
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
        }
    }
}
