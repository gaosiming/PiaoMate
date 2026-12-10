using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Drawing;
using System.Drawing.Drawing2D;

namespace PiaoMate
{
    public class MainForm : Form
    {

        readonly Settings cfg;
        readonly InvoiceHistory history;
        readonly List<Invoice> all = new List<Invoice>();
        readonly List<Invoice> shown = new List<Invoice>();
        int hiddenDupCount;
        bool suppress;
        int sortCol = 3; bool sortAsc = true;

        Label lblCName, lblCTax;
        Action fitFilter;
        bool prevCustom;
        TextBox txtRoot, txtTarget, txtCName, txtCTax;
        Label lblDirs;
        readonly ToolTip dirTip = new ToolTip();
        CheckBox chkRecurse, chkDate;
        DateTimePicker dtFrom, dtTo;
        ComboBox cmbCompany;
        Button btnCategory, btnClearCategory;
        ToolStripDropDown categoryDropDown;
        CheckedListBox clbCategory;
        readonly HashSet<string> selectedCategories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly List<string> availableCategories = new List<string>();
        bool suppressCategory;
        ListView lv;
        Label lblStatus;
        Panel dropPanel;
        Label lblDrop;
        bool dropHover, importing;
        Button btnScan, btnMatch, btnExport;
        ProgressBar bar;
        CancellationTokenSource scanCts;
        CancellationTokenSource importCts;
        CancellationTokenSource updateCts;
        readonly bool autoCheckUpdate;
        bool checkingUpdate;
        // 根目录初始化扫描（与列表扫描、导入互不影响，使用独立的进度行）
        Label lblRootScan;
        ProgressBar rootScanBar;
        Button btnCancelRootScan;
        CancellationTokenSource rootScanCts;
        string rootScanDir = "";
        /// <summary>扫描到历史发票后是否导入整理（默认弹窗询问；测试时替换）。</summary>
        internal Func<RootScanResult, bool> ConfirmRootImport;
        /// <summary>发现同发票号重复文件时是否清理多余副本（默认弹窗询问；测试时替换）。</summary>
        internal Func<List<DuplicateGroup>, bool> ConfirmCleanDuplicates;
        readonly HashSet<string> promptedDupFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public MainForm() : this(Settings.Load(), InvoiceHistory.Default, true) { }

        public MainForm(InvoiceHistory history) : this(Settings.Load(), history, true) { }

        internal MainForm(Settings cfg, InvoiceHistory history, bool autoCheckUpdate = false)
        {
            this.cfg = cfg ?? Settings.Load();
            this.history = history ?? InvoiceHistory.Default;
            this.autoCheckUpdate = autoCheckUpdate;
            Text = "票小秘 v" + System.Reflection.Assembly.GetExecutingAssembly().GetName().Version.ToString(3) + (Settings.IsInternalEdition ? "（内部版）" : "");
            AutoScaleMode = AutoScaleMode.Dpi;
            Font = new Font("Microsoft YaHei UI", 9f);
            var wa = Screen.PrimaryScreen.WorkingArea;
            ClientSize = new Size(Math.Min(this.cfg.WinW, wa.Width - 40), Math.Min(this.cfg.WinH, wa.Height - 80));
            MinimumSize = new Size(480, 420);
            StartPosition = FormStartPosition.CenterScreen;
            AllowDrop = true;
            BuildUi();
            AttachDropHandlers(this);
            LoadToUi();
            ConfirmRootImport = AskRootImport;
            ConfirmCleanDuplicates = AskCleanDuplicates;
            Shown += (s, e) =>
            {
                if (this.cfg.RootDir.Length > 0 || Directory.Exists(this.cfg.EffectiveInvoiceDir)) Scan();
                else lblStatus.Text = "请先选择发票根目录。";
                StartRootScan();
                if (this.autoCheckUpdate) CheckForUpdatesAsync(false);
            };
            FormClosing += (s, e) => { CancelRootScan(); if (scanCts != null) scanCts.Cancel(); if (importCts != null) importCts.Cancel(); if (updateCts != null) updateCts.Cancel(); SaveFromUi(); if (WindowState == FormWindowState.Normal) { this.cfg.WinW = ClientSize.Width; this.cfg.WinH = ClientSize.Height; } this.cfg.Save(); };
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && scanCts != null)
            {
                scanCts.Cancel();
                scanCts.Dispose();
                scanCts = null;
            }
            if (disposing) CancelRootScan();
            if (disposing && importCts != null)
            {
                importCts.Cancel();
                importCts.Dispose();
                importCts = null;
            }
            if (disposing && updateCts != null)
            {
                updateCts.Cancel();
                updateCts.Dispose();
                updateCts = null;
            }
            if (disposing) dirTip.Dispose();
            if (disposing && categoryDropDown != null) { categoryDropDown.Dispose(); categoryDropDown = null; }
            base.Dispose(disposing);
        }

        // ---------- UI ----------
        Label L(string t) { return new Label { Text = t, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 6, 3, 3) }; }

        void BuildUi()
        {
            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6, Padding = new Padding(8), AutoScroll = true };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Controls.Add(root);

            // 功能入口：整理发票 / 下载发票 / 导入导出记录（独立窗口）
            var tools = new ToolStrip { GripStyle = ToolStripGripStyle.Hidden, Padding = new Padding(6, 2, 6, 2) };
            var tbOrganize = new ToolStripButton("整理发票") { ToolTipText = "把 PDF 发票按 抬头_税号 归档到发票库" };
            var tbDownload = new ToolStripButton("下载发票") { ToolTipText = "通过链接 / 二维码截图下载发票，并自动整理" };
            var tbHistory = new ToolStripButton("导入导出记录") { ToolTipText = "查看最近 14 个月的发票导入与导出记录" };
            tbOrganize.Click += (s, e) => OpenTool(() => new OrganizeForm(cfg, cfg.OrganizeSourceDir, history));
            tbDownload.Click += (s, e) => OpenTool(() => new DownloadForm(cfg, history));
            tbHistory.Click += (s, e) => { using (var hf = new HistoryForm(history)) hf.ShowDialog(this); Refilter(); };
            tools.Items.Add(new ToolStripLabel("凑金额导出（本页）"));
            tools.Items.Add(new ToolStripSeparator());
            tools.Items.Add(tbOrganize);
            tools.Items.Add(new ToolStripSeparator());
            tools.Items.Add(tbDownload);
            tools.Items.Add(new ToolStripSeparator());
            tools.Items.Add(tbHistory);
            var tbLog = new ToolStripButton("更新日志") { Alignment = ToolStripItemAlignment.Right, ToolTipText = "查看各版本的改动记录" };
            tbLog.Click += (s, e) => ChangelogForm.ShowLog(this);
            tools.Items.Add(tbLog);
            var tbUpdate = new ToolStripButton("检查更新") { Alignment = ToolStripItemAlignment.Right, ToolTipText = "检查 GitHub 上是否发布了新版本" };
            tbUpdate.Click += (s, e) => CheckForUpdatesAsync(true);
            tools.Items.Add(tbUpdate);
            var tbDisclaimer = new ToolStripButton("免责声明") { Alignment = ToolStripItemAlignment.Right, ToolTipText = "查看免责声明" };
            tbDisclaimer.Click += (s, e) => DisclaimerForm.Show(this, false);
            tools.Items.Add(tbDisclaimer);
            Controls.Add(tools);

            // 目录
            var g1 = new GroupBox { Text = "目录", Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
            var t1 = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 5, RowCount = 2, AutoSize = true };
            t1.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            t1.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            t1.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            t1.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            t1.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            txtRoot = new TextBox { Dock = DockStyle.Fill };
            var b1 = new Button { Text = "浏览…", AutoSize = true };
            btnScan = new Button { Text = "扫描/刷新", AutoSize = true };
            chkRecurse = new CheckBox { Text = "含子文件夹", AutoSize = true, Anchor = AnchorStyles.Left };
            b1.Click += (s, e) => BrowseRoot();
            btnScan.Click += (s, e) => ScanFromInput();
            txtRoot.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; ScanFromInput(); } };
            lblDirs = new Label { Dock = DockStyle.Fill, AutoEllipsis = true, ForeColor = SystemColors.GrayText };
            t1.Controls.Add(L("发票根目录："), 0, 0); t1.Controls.Add(txtRoot, 1, 0); t1.Controls.Add(b1, 2, 0); t1.Controls.Add(btnScan, 3, 0); t1.Controls.Add(chkRecurse, 4, 0);
            t1.Controls.Add(lblDirs, 1, 1); t1.SetColumnSpan(lblDirs, 4);
            g1.Controls.Add(t1);
            root.Controls.Add(g1, 0, 0);

            // 筛选
            var g2 = new GroupBox { Text = "筛选", Dock = DockStyle.Fill, Height = 80 };
            var row1 = new FlowLayoutPanel { Dock = DockStyle.Top, WrapContents = true, Height = 32 };
            var row2 = new FlowLayoutPanel { Dock = DockStyle.Top, WrapContents = true, Height = 32 };
            chkDate = new CheckBox { Text = "开票日期", AutoSize = true, Margin = new Padding(3, 6, 3, 3) };
            dtFrom = new DateTimePicker { Format = DateTimePickerFormat.Short, Width = 105 };
            dtTo = new DateTimePicker { Format = DateTimePickerFormat.Short, Width = 105 };
            cmbCompany = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 270 };
            PopulateCompanyCombo();
            txtCName = new TextBox { Width = 220 };
            txtCTax = new TextBox { Width = 170 };
            row1.Controls.Add(chkDate); row1.Controls.Add(dtFrom); row1.Controls.Add(L("至")); row1.Controls.Add(dtTo);
            var lblCat = L("类目标签："); lblCat.Margin = new Padding(12, 6, 3, 3);
            btnCategory = new Button { Text = "全部（不筛选） ▾", AutoSize = true, MaximumSize = new Size(260, 0), AutoEllipsis = true };
            btnCategory.Click += (s, e) => ShowCategoryDropDown();
            btnClearCategory = new Button { Text = "清空", AutoSize = true, Enabled = false };
            btnClearCategory.Click += (s, e) => ClearCategoryFilter();
            row1.Controls.Add(lblCat); row1.Controls.Add(btnCategory); row1.Controls.Add(btnClearCategory);
            InitCategoryDropDown();
            row2.Controls.Add(L("公司抬头："));  row2.Controls.Add(cmbCompany);
            lblCName = L("公司名称："); lblCTax = L("税号：");
            row2.Controls.Add(lblCName); row2.Controls.Add(txtCName);
            row2.Controls.Add(lblCTax); row2.Controls.Add(txtCTax);
            g2.Controls.Add(row2); g2.Controls.Add(row1);
            fitFilter = () =>
            {
                int w = Math.Max(100, g2.ClientSize.Width - 8);
                row1.Height = row1.GetPreferredSize(new Size(w, 0)).Height;
                row2.Height = row2.GetPreferredSize(new Size(w, 0)).Height;
                g2.Height = row1.Height + row2.Height + 28;
            };
            g2.Resize += (s, e) => fitFilter();
            root.Controls.Add(g2, 0, 1);
            EventHandler refilter = (s, e) => { if (!suppress) { UpdateCustomEnabled(); Refilter(); } };
            chkDate.CheckedChanged += refilter; dtFrom.ValueChanged += refilter; dtTo.ValueChanged += refilter;
            cmbCompany.SelectedIndexChanged += refilter; txtCName.TextChanged += refilter; txtCTax.TextChanged += refilter;

            // 凑金额
            var g3 = new GroupBox { Text = "凑金额", Dock = DockStyle.Fill, Height = 60 };
            var f3 = new FlowLayoutPanel { Dock = DockStyle.Fill };
            g3.Resize += (s, e) => g3.Height = f3.GetPreferredSize(new Size(Math.Max(100, g3.ClientSize.Width), 0)).Height + g3.Padding.Vertical + 24;
            txtTarget = new TextBox { Width = 110 };
                        btnMatch = new Button { Text = "匹配最接近的发票", AutoSize = true };
            var bAll = new Button { Text = "全选", AutoSize = true };
            var bNone = new Button { Text = "清空选择", AutoSize = true };
            f3.Controls.Add(L("目标总金额(元)：")); f3.Controls.Add(txtTarget); f3.Controls.Add(L("（所选发票合计不少于目标，且尽量接近）")); f3.Controls.Add(btnMatch); f3.Controls.Add(bAll); f3.Controls.Add(bNone);
            g3.Controls.Add(f3);
            root.Controls.Add(g3, 0, 2);
            btnMatch.Click += (s, e) => MatchNow();
            bAll.Click += (s, e) => SetAll(true);
            bNone.Click += (s, e) => SetAll(false);
            txtTarget.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { MatchNow(); e.SuppressKeyPress = true; } };

            // 拖拽/粘贴统一导入提示区
            dropPanel = new Panel
            {
                Dock = DockStyle.Fill,
                Height = 32,
                Margin = new Padding(3, 4, 3, 4),
                Padding = new Padding(10, 4, 10, 4),
                BackColor = Color.FromArgb(0xF0, 0xF6, 0xFC),
                AllowDrop = true
            };
            dropPanel.Paint += (s, e) =>
            {
                var borderColor = dropHover ? Color.FromArgb(0x1E, 0x6F, 0xC5) : Color.FromArgb(0x90, 0xB8, 0xE8);
                using (var pen = new Pen(borderColor, dropHover ? 2f : 1f) { DashStyle = DashStyle.Dash })
                {
                    var rc = dropPanel.ClientRectangle;
                    rc.Width -= 1; rc.Height -= 1;
                    e.Graphics.DrawRectangle(pen, rc);
                }
            };
            lblDrop = new Label
            {
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleCenter,
                AutoEllipsis = true,
                ForeColor = Color.FromArgb(0x1F, 0x4E, 0x79),
                Text = "拖入发票 PDF、文件夹或二维码图片，或按 Ctrl+V 粘贴链接与二维码截图，自动导入到发票库",
                AllowDrop = true
            };
            dropPanel.Controls.Add(lblDrop);
            AttachDropHandlers(dropPanel);
            AttachDropHandlers(lblDrop);
            root.Controls.Add(dropPanel, 0, 3);

            // 列表
            lv = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, GridLines = true, CheckBoxes = true, HideSelection = false, Scrollable = true, ShowItemToolTips = true, AllowColumnReorder = true, AllowDrop = true };
            AttachDropHandlers(lv);
            lv.Columns.Add(new ColumnHeader { Name = "chk", Text = "", Width = 24 });
            lv.Columns.Add(new ColumnHeader { Name = "number", Text = "发票号", Width = 165 });
            lv.Columns.Add(new ColumnHeader { Name = "amount", Text = "发票金额", Width = 90, TextAlign = HorizontalAlignment.Right });
            lv.Columns.Add(new ColumnHeader { Name = "date", Text = "开票日期", Width = 85 });
            lv.Columns.Add(new ColumnHeader { Name = "buyer", Text = "公司抬头(购买方)", Width = 210 });
            lv.Columns.Add(new ColumnHeader { Name = "tax", Text = "税号", Width = 150 });
            lv.Columns.Add(new ColumnHeader { Name = "dir", Text = "所在目录", Width = 180 });
            lv.Columns.Add(new ColumnHeader { Name = "category", Text = "类目标签", Width = 150 });
            lv.Columns.Add(new ColumnHeader { Name = "item", Text = "项目名称", Width = 180 });
            lv.Columns.Add(new ColumnHeader { Name = "file", Text = "文件名 / 状态", Width = 280 });
            ApplyColumnOrder(lv, cfg.MainColOrder);
            lv.ColumnReordered += (s, e) =>
            {
                if (e.OldDisplayIndex == 0 || e.NewDisplayIndex == 0) { e.Cancel = true; return; }
                BeginInvoke((Action)(() => { cfg.MainColOrder = GetColumnOrder(lv); }));
            };
            lv.ItemChecked += (s, e) => { if (suppress) return; var inv = e.Item.Tag as Invoice; if (inv != null) inv.Checked = e.Item.Checked; UpdateStatus(); };
            lv.ColumnClick += (s, e) => { if (e.Column == 0) return; if (sortCol == e.Column) sortAsc = !sortAsc; else { sortCol = e.Column; sortAsc = true; } Refilter(); };
            lv.DoubleClick += (s, e) => { if (lv.SelectedItems.Count > 0) { var inv = (Invoice)lv.SelectedItems[0].Tag; try { Process.Start(inv.Path); } catch { } } };
            var menu = new ContextMenuStrip();
            var miCopy = new ToolStripMenuItem("复制文件地址");
            miCopy.Click += (s, e) => CopyPaths();
            menu.Items.Add(miCopy);
            menu.Items.Add(new ToolStripMenuItem("打开所在目录并选中", null, (s, e) =>
            {
                var paths = lv.SelectedItems.Cast<ListViewItem>().Select(i => ((Invoice)i.Tag).Path);
                if (ShellHelper.ShowInFolder(paths) == 0) MessageBox.Show(this, "文件已不存在，请点「扫描/刷新」。", Text);
            }));
            menu.Items.Add(new ToolStripSeparator());
            var miAddCompany = new ToolStripMenuItem("添加到公司抬头筛选");
            miAddCompany.Click += (s, e) => AddCompaniesToFilter(lv.SelectedItems.Cast<ListViewItem>().Select(i => (Invoice)i.Tag));
            menu.Items.Add(miAddCompany);
            var miReOcr = new ToolStripMenuItem("重新识别图片（刷新 OCR）");
            miReOcr.Click += (s, e) => RefreshSelectedImagesOcr();
            menu.Items.Add(miReOcr);
            menu.Items.Add(new ToolStripSeparator());
            var miDeleteInv = new ToolStripMenuItem("删除所选发票…");
            miDeleteInv.Click += (s, e) => DeleteSelectedInvoices();
            menu.Items.Add(miDeleteInv);
            menu.Opening += (s, e) =>
            {
                if (lv.SelectedItems.Count == 0) { e.Cancel = true; return; }
                var selInvs = lv.SelectedItems.Cast<ListViewItem>().Select(i => i.Tag as Invoice).Where(x => x != null).ToList();
                miAddCompany.Enabled = selInvs.Any(inv => inv.Ok && !string.IsNullOrWhiteSpace(inv.BuyerName));
                miReOcr.Enabled = selInvs.Any(inv => ImageInvoiceParser.IsImagePath(inv.Path));
                miDeleteInv.Enabled = selInvs.Count > 0;
            };
            lv.ContextMenuStrip = menu;
            root.Controls.Add(lv, 0, 4);

            // 底部
            var bottom = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, AutoSize = true };
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 140));
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            lblStatus = new Label { AutoSize = true, Anchor = AnchorStyles.Left, Font = new Font(Font, FontStyle.Bold) };
            bar = new ProgressBar { Dock = DockStyle.Fill, Visible = false };
            btnExport = new Button { Text = "导出所选并打开目录", AutoSize = true, Padding = new Padding(8, 3, 8, 3) };
            btnExport.Click += (s, e) => DoExport();
            lblRootScan = new Label { AutoSize = true, Anchor = AnchorStyles.Left, Visible = false };
            rootScanBar = new ProgressBar { Dock = DockStyle.Fill, Visible = false };
            btnCancelRootScan = new Button { Text = "取消扫描", AutoSize = true, Anchor = AnchorStyles.Right, Visible = false };
            btnCancelRootScan.Click += (s, e) =>
            {
                CancelRootScan();
                lblStatus.Text = "已取消查找历史发票，下次启动或点「扫描/刷新」时会再次查找。";
            };
            bottom.Controls.Add(lblRootScan, 0, 0); bottom.Controls.Add(rootScanBar, 1, 0); bottom.Controls.Add(btnCancelRootScan, 2, 0);
            bottom.Controls.Add(lblStatus, 0, 1); bottom.Controls.Add(bar, 1, 1); bottom.Controls.Add(btnExport, 2, 1);
            root.Controls.Add(bottom, 0, 5);
        }

        // ---------- 拖拽 / 粘贴统一导入 ----------
        void AttachDropHandlers(Control c)
        {
            c.AllowDrop = true;
            c.DragEnter += (s, e) =>
            {
                bool ok = HasDropData(e.Data);
                e.Effect = ok ? DragDropEffects.Copy : DragDropEffects.None;
                SetDropHover(ok);
            };
            c.DragLeave += (s, e) => SetDropHover(false);
            c.DragDrop += (s, e) => { SetDropHover(false); HandleDropData(e.Data); };
        }

        void SetDropHover(bool hover)
        {
            if (dropHover == hover || dropPanel == null || dropPanel.IsDisposed) return;
            dropHover = hover;
            dropPanel.BackColor = hover ? Color.FromArgb(0xDC, 0xEC, 0xFC) : Color.FromArgb(0xF0, 0xF6, 0xFC);
            dropPanel.Invalidate();
        }

        static bool HasDropData(IDataObject data)
        {
            if (data == null) return false;
            return data.GetDataPresent(DataFormats.FileDrop)
                || data.GetDataPresent(DataFormats.Bitmap)
                || data.GetDataPresent(DataFormats.Html)
                || data.GetDataPresent(DataFormats.UnicodeText)
                || data.GetDataPresent(DataFormats.Text);
        }

        /// <summary>判断是否由主窗口拦截 Ctrl+V 进行导入：可编辑文本框获焦且剪贴板仅含文字时交给文本框自行粘贴。</summary>
        public static bool ShouldInterceptPaste(Control activeControl, bool hasNonTextClipboard)
        {
            var tb = activeControl as TextBoxBase;
            bool editableText = tb != null && !tb.ReadOnly && tb.Enabled;
            return !editableText || hasNonTextClipboard;
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == (Keys.Control | Keys.V))
            {
                bool hasNonText = false;
                // Excel/Word 复制的内容同时带图片和文字，在输入框里应按文字粘贴
                try { hasNonText = Clipboard.ContainsFileDropList() || (Clipboard.ContainsImage() && !Clipboard.ContainsText()); } catch { }
                if (ShouldInterceptPaste(ActiveControl, hasNonText))
                {
                    HandleClipboardPaste();
                    return true;
                }
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        void HandleClipboardPaste()
        {
            try
            {
                var data = Clipboard.GetDataObject();
                if (data == null) { lblStatus.Text = "剪贴板中没有图片、链接或文件。"; return; }
                HandleDropData(data);
            }
            catch (Exception ex) { MessageBox.Show(this, "读取剪贴板失败：" + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }

        static ClipboardInput BuildClipboardInput(IDataObject data)
        {
            var input = new ClipboardInput();
            if (data == null) return input;
            if (data.GetDataPresent(DataFormats.FileDrop))
            {
                var files = data.GetData(DataFormats.FileDrop) as string[];
                if (files != null && files.Length > 0) input.Files = files;
            }
            if (data.GetDataPresent(DataFormats.Bitmap))
            {
                var img = data.GetData(DataFormats.Bitmap) as Image;
                if (img != null) input.Image = new Bitmap(img);
            }
            if (data.GetDataPresent(DataFormats.UnicodeText) || data.GetDataPresent(DataFormats.Text))
                input.Text = (data.GetData(DataFormats.UnicodeText) ?? data.GetData(DataFormats.Text)) as string;
            if (string.IsNullOrWhiteSpace(input.Text) && data.GetDataPresent(DataFormats.Html))
            {
                var html = data.GetData(DataFormats.Html) as string ?? "";
                var m = Regex.Match(html, @"<img[^>]+src\s*=\s*[""'](https?://[^""']+)[""']", RegexOptions.IgnoreCase);
                if (m.Success) input.Text = m.Groups[1].Value;
            }
            return input;
        }

        async void HandleDropData(IDataObject data)
        {
            if (importing) { lblStatus.Text = "正在导入上一批内容，请稍候…"; return; }
            var input = BuildClipboardInput(data);
            if ((input.Files == null || input.Files.Count == 0) && input.Image == null && string.IsNullOrWhiteSpace(input.Text))
            {
                if (input.Image != null) input.Image.Dispose();
                lblStatus.Text = "没有可导入的文件、图片或链接。";
                return;
            }
            string oldRoot = cfg.RootDir;
            if (!CommitRoot() || !EnsureDirs())
            {
                if (input.Image != null) input.Image.Dispose();
                return;
            }
            bool rootChanged = !Settings.SameDir(oldRoot, cfg.RootDir);

            try
            {
                await RunImport(
                    (importer, ct) => importer.ImportClipboard(input, ct),
                    summary => MainImporter.RecycleVerifiedSources(summary.LocalOrganized, cfg.RootDir,
                        c => ConfirmRecycle(c, "发票根目录之外或导出目录"), Organizer.RecycleBin, cfg.EffectiveExportDir));
            }
            finally { if (input.Image != null) input.Image.Dispose(); }
            if (rootChanged && !IsDisposed) StartRootScan();
        }

        /// <summary>统一导入流程：后台导入 → 询问回收原文件 → 刷新列表 → 汇总 → 打开开票页。</summary>
        async Task RunImport(Func<MainImporter, CancellationToken, Task<ImportSummary>> import, Func<ImportSummary, int> recycle)
        {
            importing = true;
            if (importCts != null) { importCts.Cancel(); importCts.Dispose(); }
            var cts = importCts = new CancellationTokenSource();
            bar.Style = ProgressBarStyle.Marquee;
            bar.Visible = true;
            lblStatus.Text = "正在识别并导入…";
            ImportSummary summary = null;
            try
            {
                summary = await Task.Run(async () =>
                {
                    using (var importer = new MainImporter(cfg, history))
                    {
                        importer.ConfirmOcrFix = (inv, sugName, sugItem) => AskConfirmSingleOcrFix(inv, sugName, sugItem);
                        return await import(importer, cts.Token).ConfigureAwait(false);
                    }
                }, cts.Token);
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex)
            {
                MessageBox.Show(this, "导入失败：" + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            finally
            {
                importing = false;
                if (!IsDisposed) { bar.Style = ProgressBarStyle.Blocks; bar.Visible = false; }
            }

            if (IsDisposed || cts.IsCancellationRequested || summary == null) return;

            int recycled = recycle(summary);
            lblStatus.Text = summary.FormatStatusLine(recycled);
            if (summary.HasAnyChange) Scan();

            if (summary.HasIssues || summary.Imported.Count > 0 || summary.Skipped.Count > 0)
            {
                var icon = summary.HasIssues ? MessageBoxIcon.Warning : MessageBoxIcon.Information;
                MessageBox.Show(this, summary.FormatReport(recycled), Text, MessageBoxButtons.OK, icon);
            }

            if (summary.BrowserItems.Count > 0)
                OpenIssueBrowserItems(summary.BrowserItems);
        }

        bool ConfirmRecycle(IReadOnlyList<OrganizeItem> candidates, string where)
        {
            var preview = string.Join("\n", candidates.Take(10).Select(c => "  · " + c.Source))
                + (candidates.Count > 10 ? "\n  ……等共 " + candidates.Count + " 个文件" : "");
            string msg = "已将 " + candidates.Count + " 个发票文件校验无误并归档到发票库。\n\n以下原文件位于" + where + "，是否移入回收站？\n\n" + preview;
            return MessageBox.Show(this, msg, Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
        }

        void OpenIssueBrowserItems(IList<BrowserEntry> browserItems)
        {
            if (IsDisposed || browserItems == null || browserItems.Count == 0) return;
            if (IssueForm.Companies(cfg).Count == 0)
            {
                MessageBox.Show(this, "检测到开票申请页，但还没有可用的开票抬头。请在主窗口筛选区选「自定义…」填写公司名称和税号，或在配置文件 PiaoMate.config 中用 CompanyN=名称|税号 添加备选公司。", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (!IssuePicker.Pick(this, cfg)) return;
            foreach (var b in browserItems)
            {
                var f = new IssueForm(cfg, b.Url, cfg.EffectiveArchiveDir, history, res =>
                {
                    if (!IsDisposed) Scan();
                });
                f.Show(this);
            }
        }

        void OpenTool(Func<Form> create)
        {
            string oldRoot = cfg.RootDir;
            if (!CommitRoot() || !EnsureDirs()) return;
            bool rootChanged = !Settings.SameDir(oldRoot, cfg.RootDir);
            SaveFromUi();
            using (var f = create())
            {
                f.ShowDialog(this);
                cfg.Save();
                bool changed = (f is OrganizeForm && ((OrganizeForm)f).Changed) || (f is DownloadForm && ((DownloadForm)f).Changed);
                if (changed || rootChanged) Scan();
            }
            if (rootChanged) StartRootScan();
        }

        /// <summary>
        /// 将指定发票文件移入回收站，并同步清除这些发票在导入导出历史及图片 OCR 缓存中的全部记录。
        /// 仅对成功移入回收站（或文件已不存在）的发票清理系统记录，避免文件删除失败时记录失步。
        /// </summary>
        internal static List<Invoice> DeleteInvoices(
            IEnumerable<Invoice> targets,
            InvoiceHistory hist,
            OcrCache ocrCache,
            Action<string> recycleFile,
            out int removedHistoryCount,
            out List<string> failed)
        {
            removedHistoryCount = 0;
            failed = new List<string>();
            var deleted = new List<Invoice>();
            var deletedHashes = new List<string>();
            Action<string> del = recycleFile ?? Organizer.RecycleBin;

            foreach (var inv in targets ?? Enumerable.Empty<Invoice>())
            {
                if (inv == null) continue;
                string hash = "";
                try { if (!string.IsNullOrEmpty(inv.Path) && File.Exists(inv.Path)) hash = Organizer.Hash(inv.Path); }
                catch { }
                try
                {
                    if (!string.IsNullOrEmpty(inv.Path) && File.Exists(inv.Path))
                        del(inv.Path);
                    deleted.Add(inv);
                    if (hash.Length > 0) deletedHashes.Add(hash);
                }
                catch (Exception ex)
                {
                    failed.Add((inv.FileName ?? inv.Path) + "：" + ex.Message);
                }
            }

            if (deleted.Count > 0)
            {
                if (hist != null)
                {
                    hist.ReloadIfChanged();
                    removedHistoryCount = hist.RemoveByInvoices(deleted, deletedHashes);
                }
                if (ocrCache != null)
                {
                    foreach (var h in deletedHashes) ocrCache.Remove(h);
                }
            }
            return deleted;
        }

        void DeleteSelectedInvoices()
        {
            var targets = lv.SelectedItems.Cast<ListViewItem>()
                .Select(i => i.Tag as Invoice)
                .Where(inv => inv != null)
                .ToList();
            if (targets.Count == 0) return;

            var sb = new System.Text.StringBuilder();
            sb.AppendLine("确定要删除选中的 " + targets.Count + " 张发票吗？");
            sb.AppendLine();
            foreach (var inv in targets.Take(8))
            {
                string label = inv.Ok && inv.Number.Length > 0
                    ? inv.Number + "（" + inv.Amount.ToString("F2", CultureInfo.InvariantCulture) + " 元，" + inv.FileName + "）"
                    : inv.FileName;
                sb.AppendLine("  · " + label);
            }
            if (targets.Count > 8) sb.AppendLine("  ……等共 " + targets.Count + " 张");
            sb.AppendLine();
            sb.Append("此操作将：\n1. 把所选发票文件移入系统回收站；\n2. 清除这些发票号在「导入导出记录」及图片 OCR 缓存中的全部系统记录。");

            if (MessageBox.Show(this, sb.ToString(), Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                return;

            int removedHist;
            List<string> failed;
            var deleted = DeleteInvoices(targets, history, OcrCache.Default, Organizer.RecycleBin, out removedHist, out failed);
            if (deleted.Count > 0)
            {
                var delSet = new HashSet<Invoice>(deleted);
                all.RemoveAll(i => delSet.Contains(i));
                RefreshAvailableCategories();
                Refilter();
                lblStatus.Text += "    （已移入回收站 " + deleted.Count + " 张，清除系统记录 " + removedHist + " 条）";
            }
            if (failed.Count > 0 && !IsDisposed)
            {
                MessageBox.Show(this, "以下发票删除失败（其系统记录已保留）：\n\n" + string.Join("\n", failed.Take(10)),
                    Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        void CopyPaths()
        {
            var paths = lv.SelectedItems.Cast<ListViewItem>().Select(i => ((Invoice)i.Tag).Path).ToArray();
            if (paths.Length == 0) return;
            for (int k = 0; k < 5; k++)
            {
                try { Clipboard.SetText(string.Join(Environment.NewLine, paths)); lblStatus.Text = "已复制 " + paths.Length + " 个文件地址"; return; }
                catch (System.Runtime.InteropServices.ExternalException) { System.Threading.Thread.Sleep(80); }
            }
            MessageBox.Show(this, "复制失败，剪贴板被其他程序占用。", Text);
        }

        // ---------- 发票根目录 ----------
        void BrowseRoot()
        {
            string p = FolderPicker.Pick(this, txtRoot.Text.Trim(), "选择发票根目录");
            if (p == null) return;
            txtRoot.Text = p;
            ScanFromInput();
        }

        void ScanFromInput()
        {
            if (!CommitRoot()) return;
            Scan();
            StartRootScan();
        }

        /// <summary>应用输入框中的根目录；无效或不可写时提示并还原，返回 false。</summary>
        bool CommitRoot()
        {
            string t = txtRoot.Text.Trim();
            if (t.Length == 0 || Settings.SameDir(t, cfg.RootDir)) { txtRoot.Text = cfg.RootDir; return true; }
            if (importing)
            {
                txtRoot.Text = cfg.RootDir;
                MessageBox.Show(this, "正在导入发票，请完成后再更换发票根目录。", Text);
                return false;
            }
            try { cfg.ChangeRootDir(t); }
            catch (Exception ex)
            {
                txtRoot.Text = cfg.RootDir;
                MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
            CancelRootScan();
            // 旧列表属于原来的目录，清掉以免被导出到新位置
            if (scanCts != null) scanCts.Cancel();
            bar.Visible = false; btnScan.Enabled = true;
            all.Clear(); RefreshAvailableCategories(); Refilter();
            ShowDirs();
            SaveFromUi(); cfg.Save();
            return true;
        }

        bool EnsureDirs()
        {
            try { cfg.EnsureSubDirs(); return true; }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); return false; }
        }

        void ShowDirs()
        {
            txtRoot.Text = cfg.RootDir;
            string text = cfg.RootDir.Length == 0
                ? "选择后自动创建子目录：" + Settings.LibraryFolder + " / " + Settings.ExportFolder + " / " + Settings.StagingFolder
                : "扫描：" + cfg.EffectiveInvoiceDir + "    导出到：" + cfg.EffectiveExportDir;
            lblDirs.Text = text;
            dirTip.SetToolTip(lblDirs, cfg.RootDir.Length == 0 ? text
                : "扫描：" + cfg.EffectiveInvoiceDir + "\n导出到：" + cfg.EffectiveExportDir + "\n发票库：" + cfg.EffectiveArchiveDir);
        }

        void LoadToUi()
        {
            suppress = true;
            ShowDirs(); chkRecurse.Checked = cfg.Recurse;
            chkDate.Checked = cfg.DateEnabled; dtFrom.Value = cfg.DateFrom; dtTo.Value = cfg.DateTo;
            int ci = 0;
            if (cfg.CompanyChoice == "custom") ci = cfg.Companies.Count + 1;
            else if (cfg.CompanyChoice.Length > 0)
            {
                for (int k = 0; k < cfg.Companies.Count; k++)
                {
                    if ((cfg.Companies[k].Value.Length > 0 && string.Equals(cfg.Companies[k].Value, cfg.CompanyChoice, StringComparison.OrdinalIgnoreCase))
                        || string.Equals(cfg.Companies[k].Key, cfg.CompanyChoice, StringComparison.OrdinalIgnoreCase))
                    { ci = k + 1; break; }
                }
            }
            cmbCompany.SelectedIndex = ci;
            txtTarget.Text = cfg.Target;
            suppress = false;
            UpdateCustomEnabled();
        }

        void SaveFromUi()
        {
            cfg.Recurse = chkRecurse.Checked;
            cfg.DateEnabled = chkDate.Checked; cfg.DateFrom = dtFrom.Value.Date; cfg.DateTo = dtTo.Value.Date;
            int sc = cmbCompany.SelectedIndex;
            cfg.CompanyChoice = sc <= 0 ? "" : (sc > cfg.Companies.Count ? "custom" : (cfg.Companies[sc - 1].Value.Length > 0 ? cfg.Companies[sc - 1].Value : cfg.Companies[sc - 1].Key));
            if (prevCustom) { cfg.CustomName = txtCName.Text.Trim(); cfg.CustomTaxId = txtCTax.Text.Trim(); }
            cfg.Target = txtTarget.Text.Trim();
            if (lv != null && lv.Columns.Count > 1) cfg.MainColOrder = GetColumnOrder(lv);
        }

        /// <summary>获取列表当前列显示顺序（不含第 0 勾选列），用逗号分隔列名。</summary>
        public static string GetColumnOrder(ListView listView)
        {
            return string.Join(",", listView.Columns.Cast<ColumnHeader>()
                .Where(c => c.Index > 0)
                .OrderBy(c => c.DisplayIndex)
                .Select(c => c.Name));
        }

        /// <summary>按保存的列名顺序恢复 ListView 列显示顺序（第 0 勾选列始终固定在首位）。</summary>
        public static void ApplyColumnOrder(ListView listView, string order)
        {
            if (listView == null || listView.Columns.Count <= 1 || string.IsNullOrWhiteSpace(order)) return;
            var byName = new Dictionary<string, ColumnHeader>(StringComparer.OrdinalIgnoreCase);
            for (int i = 1; i < listView.Columns.Count; i++)
                if (!string.IsNullOrEmpty(listView.Columns[i].Name)) byName[listView.Columns[i].Name] = listView.Columns[i];
            var ordered = new List<ColumnHeader>();
            var used = new HashSet<ColumnHeader>();
            foreach (var raw in order.Split(','))
            {
                string k = raw.Trim();
                ColumnHeader col;
                if (k.Length > 0 && byName.TryGetValue(k, out col) && used.Add(col)) ordered.Add(col);
            }
            for (int i = 1; i < listView.Columns.Count; i++)
                if (used.Add(listView.Columns[i])) ordered.Add(listView.Columns[i]);
            listView.Columns[0].DisplayIndex = 0;
            for (int i = 0; i < ordered.Count; i++) ordered[i].DisplayIndex = i + 1;
        }

        void PopulateCompanyCombo()
        {
            cmbCompany.Items.Clear();
            cmbCompany.Items.Add("不筛选（全部）");
            foreach (var c in cfg.Companies) cmbCompany.Items.Add(c.Key);
            cmbCompany.Items.Add("自定义…");
        }

        void RebuildCompanyCombo(int prevIndex, int prevCount)
        {
            bool was = suppress; suppress = true;
            bool wasCustom = prevIndex == prevCount + 1;
            PopulateCompanyCombo();
            int nextIndex = wasCustom ? cfg.Companies.Count + 1 : Math.Max(0, Math.Min(prevIndex, cfg.Companies.Count));
            cmbCompany.SelectedIndex = nextIndex;
            suppress = was;
            UpdateCustomEnabled();
        }

        /// <summary>将发票中的购买方抬头与税号添加到本地筛选下拉框，并立即保存到配置文件。</summary>
        internal int AddCompaniesToFilter(IEnumerable<Invoice> invoices, bool persist = true)
        {
            int prevIndex = cmbCompany.SelectedIndex;
            int prevCount = cfg.Companies.Count;
            var added = new List<string>();
            var updated = new List<string>();
            int exists = 0;
            foreach (var inv in invoices ?? Enumerable.Empty<Invoice>())
            {
                if (inv == null || !inv.Ok) continue;
                var res = cfg.AddCompany(inv.BuyerName, inv.BuyerTaxId);
                if (res == Settings.AddCompanyResult.Added) added.Add(inv.BuyerName.Trim());
                else if (res == Settings.AddCompanyResult.Updated) updated.Add(inv.BuyerName.Trim());
                else if (res == Settings.AddCompanyResult.Exists) exists++;
            }
            if (added.Count == 0 && updated.Count == 0)
            {
                if (exists > 0) lblStatus.Text = "所选发票的公司抬头已在筛选下拉框中。";
                return 0;
            }
            RebuildCompanyCombo(prevIndex, prevCount);
            SaveFromUi();
            if (persist) cfg.Save();
            var parts = new List<string>();
            if (added.Count > 0) parts.Add("已添加 " + added.Count + " 个公司抬头到筛选下拉框（" + string.Join("、", added.Take(3)) + (added.Count > 3 ? " 等" : "") + "）");
            if (updated.Count > 0) parts.Add("已补全 " + updated.Count + " 个公司税号");
            lblStatus.Text = string.Join("，", parts) + "，已保存到本地配置。";
            return added.Count + updated.Count;
        }

        /// <summary>公司名/税号框：自定义时可编辑；备选公司显示其名称税号(只读)；不筛选时为空(只读)。</summary>
        void UpdateCustomEnabled()
        {
            int idx = cmbCompany.SelectedIndex;
            bool custom = idx == cfg.Companies.Count + 1;
            bool was = suppress; suppress = true;
            if (prevCustom && !custom) { cfg.CustomName = txtCName.Text.Trim(); cfg.CustomTaxId = txtCTax.Text.Trim(); }
            if (custom) { if (!prevCustom) { txtCName.Text = cfg.CustomName; txtCTax.Text = cfg.CustomTaxId; } }
            else if (idx >= 1) { txtCName.Text = cfg.Companies[idx - 1].Key; txtCTax.Text = cfg.Companies[idx - 1].Value; }
            else { txtCName.Text = ""; txtCTax.Text = ""; }
            txtCName.ReadOnly = txtCTax.ReadOnly = !custom;
            prevCustom = custom;
            suppress = was;
        }

        // ---------- 根目录初始化扫描 ----------
        /// <summary>当前根目录还没做过初始化扫描时，后台查找发票库以外的发票，找到后询问是否导入整理。</summary>
        async void StartRootScan()
        {
            if (IsDisposed || cfg.RootDir.Length == 0 || cfg.HasInitialScannedCurrentRoot || !Directory.Exists(cfg.RootDir)) return;
            if (rootScanCts != null && Settings.SameDir(rootScanDir, cfg.RootDir)) return;
            CancelRootScan();
            var cts = rootScanCts = new CancellationTokenSource();
            var token = cts.Token;
            rootScanDir = cfg.RootDir;
            try
            {
                lblRootScan.Text = "正在查找根目录中的历史发票…";
                rootScanBar.Style = ProgressBarStyle.Marquee;
                SetRootScanVisible(true);
                var result = await RootScanner.ScanOutsideLibraryAsync(cfg, (done, total) =>
                {
                    if ((done % 5 != 0 && done != total) || token.IsCancellationRequested || !IsHandleCreated || IsDisposed) return;
                    try { BeginInvoke((Action)(() => ShowRootScanProgress(token, done, total))); }
                    catch (ObjectDisposedException) { }
                    catch (InvalidOperationException) { }
                }, token);
                token.ThrowIfCancellationRequested();
                SetRootScanVisible(false);
                // 有其他对话框打开或正在导入时先等着，避免弹窗叠加、同时改动文件
                while (importing || !CanFocus) await Task.Delay(200, token);
                token.ThrowIfCancellationRequested();

                cfg.MarkInitialScanDone();
                SaveFromUi(); cfg.Save();
                if (result.Count == 0 || !ConfirmRootImport(result) || IsDisposed || !EnsureDirs()) return;
                await RunImport(
                    (importer, ct) => RootScanner.ImportAsync(importer, result, ct),
                    summary => RootScanner.RecycleImportedSources(summary, cfg, c => ConfirmRecycle(c, "发票库之外")));
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (!IsDisposed) MessageBox.Show(this, "查找历史发票失败：" + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally
            {
                // 已被取消或被新的扫描取代时，进度行由对方负责
                if (rootScanCts == cts) { rootScanCts = null; SetRootScanVisible(false); }
                cts.Dispose();
            }
        }

        void ShowRootScanProgress(CancellationToken token, int done, int total)
        {
            if (token.IsCancellationRequested || IsDisposed || !rootScanBar.Visible) return;
            rootScanBar.Style = ProgressBarStyle.Blocks;
            rootScanBar.Maximum = Math.Max(1, total);
            rootScanBar.Value = Math.Min(rootScanBar.Maximum, done);
            lblRootScan.Text = "正在查找历史发票 " + done + " / " + total;
        }

        void CancelRootScan()
        {
            var cts = rootScanCts;
            if (cts == null) return;
            rootScanCts = null;
            cts.Cancel(); // 由 StartRootScan 释放
            SetRootScanVisible(false);
        }

        void SetRootScanVisible(bool visible)
        {
            if (IsDisposed || lblRootScan == null || lblRootScan.IsDisposed) return;
            lblRootScan.Visible = rootScanBar.Visible = btnCancelRootScan.Visible = visible;
        }

        bool AskRootImport(RootScanResult result)
        {
            string msg = result.FormatPromptSummary() + "\n\n是否导入整理？\n"
                + "导入会按 抬头_税号 复制到发票库，之后再询问是否回收原文件；选「否」不做任何文件操作。";
            return MessageBox.Show(this, msg, Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
        }

        // ---------- 自动检查更新 ----------
        async void CheckForUpdatesAsync(bool manual)
        {
            if (checkingUpdate || IsDisposed) return;
            checkingUpdate = true;
            if (manual) lblStatus.Text = "正在检查 GitHub 新版本…";
            var cts = updateCts = new CancellationTokenSource();
            try
            {
                var info = await Updater.CheckLatestAsync(Updater.CurrentVersion, cts.Token);
                if (IsDisposed || cts.IsCancellationRequested) return;
                if (info == null)
                {
                    if (manual)
                    {
                        UpdateStatus();
                        MessageBox.Show(this, "当前已是最新版本（v" + Updater.CurrentVersion.ToString(3) + "）。", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                    }
                    return;
                }
                if (manual) UpdateStatus();
                using (var dlg = new UpdateForm(info, Updater.CurrentVersion))
                {
                    if (dlg.ShowDialog(this) == DialogResult.OK && !string.IsNullOrEmpty(dlg.StagedDir))
                    {
                        SaveFromUi();
                        cfg.Save();
                        Updater.LaunchApplyScript(dlg.StagedDir, dlg.WorkDir);
                        Application.Exit();
                    }
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (manual && !IsDisposed)
                {
                    UpdateStatus();
                    if (MessageBox.Show(this, "检查更新失败：" + ex.Message + "\n\n是否打开 GitHub 发布页手动查看？",
                        Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes)
                    {
                        try { Process.Start(Updater.ReleasesPageUrl); } catch { }
                    }
                }
            }
            finally
            {
                if (updateCts == cts) updateCts = null;
                cts.Dispose();
                checkingUpdate = false;
            }
        }

        // ---------- 扫描 ----------
        async void Scan()
        {
            // 子目录建不出来时仍允许只读扫描已有的发票目录
            bool ready = EnsureDirs();
            string dir = cfg.EffectiveInvoiceDir;
            if (!Directory.Exists(dir))
            {
                if (ready) MessageBox.Show(this, "发票目录不存在：" + dir, Text);
                return;
            }
            if (scanCts != null) { scanCts.Cancel(); scanCts.Dispose(); }
            var cts = scanCts = new CancellationTokenSource();
            bool recurse = chkRecurse.Checked;
            btnScan.Enabled = false; bar.Visible = true; bar.Value = 0; lblStatus.Text = "正在扫描…";
            var keep = new HashSet<string>(all.Where(i => i.Checked).Select(i => i.Path), StringComparer.OrdinalIgnoreCase);
            var results = new List<Invoice>();
            try
            {
                var files = await Task.Run(() => EnumeratePdfs(dir, recurse).Where(f => !cfg.IsManagedOutput(f, dir)).ToList());
                bar.Maximum = Math.Max(1, files.Count);
                int done = 0;
                var bag = new System.Collections.Concurrent.ConcurrentBag<Invoice>();
                await Task.Run(() =>
                {
                    Parallel.ForEach(files, new ParallelOptions { CancellationToken = cts.Token, MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 1) }, f =>
                    {
                        bag.Add(InvoiceParser.Parse(f));
                        int d = Interlocked.Increment(ref done);
                        if ((d % 5 == 0 || d == files.Count) && !cts.IsCancellationRequested && IsHandleCreated && !IsDisposed)
                        {
                            try { BeginInvoke((Action)(() => { if (!cts.IsCancellationRequested && !IsDisposed) bar.Value = Math.Min(bar.Maximum, d); })); }
                            catch (ObjectDisposedException) { }
                            catch (InvalidOperationException) { }
                        }
                    });
                });
                results = bag.ToList();
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) { MessageBox.Show(this, "扫描失败：" + ex.Message, Text); }
            if (cts.IsCancellationRequested) return;
            foreach (var r in results) r.Checked = keep.Contains(r.Path);
            all.Clear(); all.AddRange(results);
            RefreshAvailableCategories();
            bar.Visible = false; btnScan.Enabled = true;
            Refilter();
            PromptCleanDuplicatesIfAny();
            // 全量递归扫描完成后，后台清理超过宽限期且已不存在的孤儿 OCR 缓存
            if (recurse && OcrCache.Default.Count > 0)
            {
                var imgPaths = results.Where(r => ImageInvoiceParser.IsImagePath(r.Path)).Select(r => r.Path).ToList();
                _ = Task.Run(() =>
                {
                    var alive = new List<string>();
                    foreach (var p in imgPaths) { try { if (File.Exists(p)) alive.Add(Organizer.Hash(p)); } catch { } }
                    OcrCache.Default.PruneOrphans(alive);
                });
            }
            int bad = all.Count(i => !i.Ok);
            if (bad > 0) lblStatus.Text += "    （" + bad + " 个文件无法识别，已灰色显示）";
            if (all.Count == 0) lblStatus.Text = "发票目录中还没有发票文件，可直接拖入/粘贴发票或链接，也可用顶部的「整理发票」「下载发票」添加。";
        }

        internal static List<string> EnumeratePdfs(string dir, bool recurse)
        {
            Func<string, bool> isSupported = f => XmlInvoiceParser.IsInvoicePath(f) || ImageInvoiceParser.IsImagePath(f);
            var list = new List<string>();
            try
            {
                if (!recurse) list.AddRange(Directory.GetFiles(dir).Where(isSupported));
                else
                {
                    var stack = new Stack<string>(); stack.Push(dir);
                    while (stack.Count > 0)
                    {
                        string d = stack.Pop();
                        try { list.AddRange(Directory.GetFiles(d).Where(isSupported)); } catch { }
                        try { foreach (var s in Directory.GetDirectories(d)) stack.Push(s); } catch { }
                    }
                }
            }
            catch { }
            return list;
        }

        async void RefreshSelectedImagesOcr()
        {
            var targets = lv.SelectedItems.Cast<ListViewItem>()
                .Select(i => i.Tag as Invoice)
                .Where(inv => inv != null && ImageInvoiceParser.IsImagePath(inv.Path) && File.Exists(inv.Path))
                .ToList();
            if (targets.Count == 0) return;
            lblStatus.Text = "正在重新识别 " + targets.Count + " 张图片发票…";
            var refreshed = await Task.Run(() =>
            {
                var map = new Dictionary<Invoice, Invoice>();
                foreach (var old in targets)
                {
                    var neu = ImageInvoiceParser.ParseImage(old.Path, OcrCache.Default, forceRefresh: true);
                    neu.Checked = old.Checked;
                    map[old] = neu;
                }
                return map;
            });
            if (IsDisposed) return;
            foreach (var kv in refreshed)
            {
                int idx = all.IndexOf(kv.Key);
                if (idx >= 0) all[idx] = kv.Value;
            }
            PromptConfirmOcrCategoryFixes(refreshed.Values);
            RefreshAvailableCategories();
            Refilter();
        }

        /// <summary>将一批图片发票中疑似漏识行首 '*' 的项目名补全并更新到 OCR 缓存，返回修正张数。</summary>
        internal static int ApplyOcrCategoryFixes(IEnumerable<Invoice> invoices, OcrCache cache)
        {
            int count = 0;
            foreach (var inv in invoices ?? Enumerable.Empty<Invoice>())
            {
                if (inv == null || !inv.Ok || !ImageInvoiceParser.IsImagePath(inv.Path)) continue;
                string tag;
                string fixedItem = InvoiceParser.SuggestMissingLeadingStarItem(inv.Item, out tag);
                if (fixedItem == null) continue;
                inv.Item = fixedItem;
                count++;
                if (cache != null && !string.IsNullOrEmpty(inv.Path) && File.Exists(inv.Path))
                {
                    try { cache.Put(Organizer.Hash(inv.Path), inv); }
                    catch { }
                }
            }
            return count;
        }

        bool AskConfirmSingleOcrFix(Invoice inv, string sugName, string sugItem)
        {
            if (IsDisposed) return false;
            Func<bool> ask = () =>
            {
                if (IsDisposed) return false;
                var sb = new System.Text.StringBuilder();
                sb.AppendLine("图片发票「" + inv.FileName + "」的 OCR 识别结果疑似存在轻微误差：");
                sb.AppendLine();
                if (sugName != null)
                {
                    sb.AppendLine("• 购买方抬头（18 位税号 " + inv.BuyerTaxId + " 已精确匹配）：");
                    sb.AppendLine("    OCR 识别：" + inv.BuyerName);
                    sb.AppendLine("    建议修正：" + sugName);
                }
                if (sugItem != null)
                {
                    string sugTag;
                    InvoiceParser.SuggestMissingLeadingStarItem(inv.Item, out sugTag);
                    sb.AppendLine("• 项目名称（疑似漏识行首「*」号）：");
                    sb.AppendLine("    OCR 识别：" + inv.Item);
                    sb.AppendLine("    建议补全：" + sugItem + "（类目标签：" + sugTag + "）");
                }
                sb.AppendLine();
                sb.Append("是否确认按以上建议修正并继续导入？（选「否」将保持原识别结果，若抬头不符会被拒收）");
                return MessageBox.Show(this, sb.ToString(), Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button1) == DialogResult.Yes;
            };
            if (InvokeRequired) return (bool)Invoke(ask);
            return ask();
        }

        void PromptConfirmOcrCategoryFixes(IEnumerable<Invoice> candidates)
        {
            if (IsDisposed) return;
            var fixList = new List<Tuple<Invoice, string, string>>();
            foreach (var inv in candidates ?? Enumerable.Empty<Invoice>())
            {
                if (inv == null || !inv.Ok || !ImageInvoiceParser.IsImagePath(inv.Path)) continue;
                string tag;
                string fixedItem = InvoiceParser.SuggestMissingLeadingStarItem(inv.Item, out tag);
                if (fixedItem != null) fixList.Add(Tuple.Create(inv, fixedItem, tag));
            }
            if (fixList.Count == 0) return;

            var sb = new System.Text.StringBuilder();
            sb.AppendLine("检测到 " + fixList.Count + " 张图片发票的 OCR 识别结果疑似漏掉了项目行首的「*」号：");
            sb.AppendLine();
            foreach (var x in fixList.Take(8))
            {
                sb.AppendLine("  · " + x.Item1.FileName);
                sb.AppendLine("    原识别：" + x.Item1.Item);
                sb.AppendLine("    建议补全：" + x.Item2 + "（类目标签：" + x.Item3 + "）");
            }
            if (fixList.Count > 8) sb.AppendLine("  ……等共 " + fixList.Count + " 张");
            sb.AppendLine();
            sb.Append("是否确认按以上建议补全类目标签并保存到本地识别缓存？");

            if (MessageBox.Show(this, sb.ToString(), Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button1) == DialogResult.Yes)
                ApplyOcrCategoryFixes(fixList.Select(x => x.Item1), OcrCache.Default);
        }

        // ---------- 类目标签多选筛选 ----------
        void InitCategoryDropDown()
        {
            var panel = new TableLayoutPanel { ColumnCount = 1, RowCount = 2, Size = new Size(260, 240), Padding = new Padding(4) };
            panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            var barTop = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, Margin = new Padding(0, 0, 0, 4) };
            var bAllCat = new Button { Text = "全选", AutoSize = true };
            var bClrCat = new Button { Text = "清空", AutoSize = true };
            bAllCat.Click += (s, e) =>
            {
                suppressCategory = true;
                selectedCategories.Clear();
                for (int i = 0; i < clbCategory.Items.Count; i++)
                {
                    clbCategory.SetItemChecked(i, true);
                    if (i < availableCategories.Count) selectedCategories.Add(availableCategories[i]);
                }
                suppressCategory = false;
                UpdateCategoryButtonText();
                Refilter();
            };
            bClrCat.Click += (s, e) => ClearCategoryFilter();
            barTop.Controls.Add(bAllCat); barTop.Controls.Add(bClrCat);

            clbCategory = new CheckedListBox { Dock = DockStyle.Fill, CheckOnClick = true, IntegralHeight = false, BorderStyle = BorderStyle.FixedSingle };
            clbCategory.ItemCheck += (s, e) =>
            {
                if (suppressCategory || e.Index < 0 || e.Index >= availableCategories.Count) return;
                string tag = availableCategories[e.Index];
                if (e.NewValue == CheckState.Checked) selectedCategories.Add(tag);
                else selectedCategories.Remove(tag);
                BeginInvoke((Action)(() => { if (!IsDisposed) { UpdateCategoryButtonText(); Refilter(); } }));
            };
            panel.Controls.Add(barTop, 0, 0);
            panel.Controls.Add(clbCategory, 0, 1);

            var host = new ToolStripControlHost(panel) { Margin = Padding.Empty, Padding = Padding.Empty, AutoSize = false, Size = panel.Size };
            categoryDropDown = new ToolStripDropDown { Padding = Padding.Empty };
            categoryDropDown.Items.Add(host);
        }

        void RefreshAvailableCategories()
        {
            var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            int dummy;
            foreach (var inv in DeduplicateInvoices(all, out dummy))
            {
                foreach (var tag in inv.CategoryTags)
                {
                    int c; counts.TryGetValue(tag, out c); counts[tag] = c + 1;
                }
            }
            availableCategories.Clear();
            availableCategories.AddRange(counts.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.CurrentCulture).Select(kv => kv.Key));
            selectedCategories.RemoveWhere(t => !counts.ContainsKey(t));

            if (clbCategory != null)
            {
                suppressCategory = true;
                clbCategory.Items.Clear();
                foreach (var tag in availableCategories)
                {
                    int idx = clbCategory.Items.Add(tag + "（" + counts[tag] + "）");
                    if (selectedCategories.Contains(tag)) clbCategory.SetItemChecked(idx, true);
                }
                suppressCategory = false;
            }
            UpdateCategoryButtonText();
        }

        void ShowCategoryDropDown()
        {
            if (availableCategories.Count == 0)
            {
                MessageBox.Show(this, "当前发票列表中尚未识别到任何类目标签（格式如 *生产生活服务*）。", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            categoryDropDown.Show(btnCategory, new Point(0, btnCategory.Height));
        }

        void ClearCategoryFilter()
        {
            if (selectedCategories.Count == 0) return;
            selectedCategories.Clear();
            if (clbCategory != null)
            {
                suppressCategory = true;
                for (int i = 0; i < clbCategory.Items.Count; i++) clbCategory.SetItemChecked(i, false);
                suppressCategory = false;
            }
            UpdateCategoryButtonText();
            Refilter();
        }

        void UpdateCategoryButtonText()
        {
            if (btnCategory == null) return;
            if (selectedCategories.Count == 0)
            {
                btnCategory.Text = "全部（不筛选） ▾";
                dirTip.SetToolTip(btnCategory, "按类目标签筛选（可多选，标签间为「或」关系，与公司筛选为「且」关系）");
            }
            else
            {
                var ordered = availableCategories.Where(t => selectedCategories.Contains(t)).ToList();
                if (ordered.Count == 0) ordered = selectedCategories.ToList();
                string preview = string.Join("、", ordered.Take(2));
                btnCategory.Text = ordered.Count <= 2 ? preview + " ▾" : "已选 " + ordered.Count + " 项（" + preview + "…） ▾";
                dirTip.SetToolTip(btnCategory, "已选类目标签（满足任一即可）：\n" + string.Join("、", ordered));
            }
            if (btnClearCategory != null) btnClearCategory.Enabled = selectedCategories.Count > 0;
            if (fitFilter != null) fitFilter();
        }

        /// <summary>类目标签筛选：未选任何标签时全部通过；选中多个标签时，发票命中任一标签即通过（OR 关系）。</summary>
        internal static bool MatchesCategoryFilter(Invoice inv, ICollection<string> selectedTags)
        {
            if (selectedTags == null || selectedTags.Count == 0) return true;
            if (inv == null || !inv.Ok) return false;
            var tags = inv.CategoryTags;
            if (tags.Count == 0) return false;
            foreach (var t in tags)
                if (selectedTags.Contains(t)) return true;
            return false;
        }

        // ---------- 筛选 / 显示 ----------
        bool Pass(Invoice i)
        {
            if (!i.Ok) return false;
            if (chkDate.Checked)
            {
                if (!i.Date.HasValue) return false;
                if (i.Date.Value.Date < dtFrom.Value.Date || i.Date.Value.Date > dtTo.Value.Date) return false;
            }
            int m = cmbCompany.SelectedIndex;
            if (m >= 1 && m <= cfg.Companies.Count)
            {
                var c = cfg.Companies[m - 1];
                bool okComp = (c.Value.Length > 0 && string.Equals(i.BuyerTaxId, c.Value, StringComparison.OrdinalIgnoreCase))
                    || string.Equals(i.BuyerName, c.Key, StringComparison.OrdinalIgnoreCase);
                if (!okComp) return false;
            }
            else if (m == cfg.Companies.Count + 1)
            {
                string n = txtCName.Text.Trim(), t = txtCTax.Text.Trim();
                if (n.Length > 0 && !i.BuyerName.Contains(n)) return false;
                if (t.Length > 0 && !string.Equals(i.BuyerTaxId, t, StringComparison.OrdinalIgnoreCase)) return false;
            }
            return MatchesCategoryFilter(i, selectedCategories);
        }

        internal class DuplicateGroup
        {
            public string Number = "";
            public Invoice Keep;
            public readonly List<Invoice> Duplicates = new List<Invoice>();
        }

        /// <summary>
        /// 找出同发票号（无发票号时按文件 SHA-256）存在多个不同文件的分组，每组选出推荐保留的 1 份与其余多余副本。
        /// </summary>
        internal static List<DuplicateGroup> FindDuplicateGroups(IEnumerable<Invoice> source)
        {
            var groups = new Dictionary<string, DuplicateGroup>(StringComparer.OrdinalIgnoreCase);
            var order = new List<DuplicateGroup>();
            foreach (var inv in source ?? Enumerable.Empty<Invoice>())
            {
                if (inv == null || !inv.Ok) continue;
                string num = string.IsNullOrWhiteSpace(inv.Number) ? "" : inv.Number.Trim();
                string key = num.Length > 0 ? "N:" + num : "";
                if (key.Length == 0)
                {
                    string hash = InvoiceHistory.FallbackHash(inv);
                    if (hash.Length > 0) key = "H:" + hash;
                }
                if (key.Length == 0) continue;
                DuplicateGroup g;
                if (!groups.TryGetValue(key, out g))
                {
                    g = new DuplicateGroup { Number = num, Keep = inv };
                    groups[key] = g;
                    order.Add(g);
                }
                else
                {
                    if (PreferInvoice(inv, g.Keep))
                    {
                        g.Duplicates.Add(g.Keep);
                        g.Keep = inv;
                    }
                    else g.Duplicates.Add(inv);
                }
            }
            return order.Where(g => g.Duplicates.Count > 0).ToList();
        }

        /// <summary>将各重复组中的多余副本移入回收站（绝不删除保留项），返回成功移除的文件集合。</summary>
        internal static HashSet<string> RecycleDuplicates(
            IEnumerable<DuplicateGroup> groups,
            Action<string> recycleFile,
            out List<string> failed)
        {
            failed = new List<string>();
            var removed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var keepPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var list = (groups ?? Enumerable.Empty<DuplicateGroup>()).ToList();
            foreach (var g in list)
                if (g.Keep != null && !string.IsNullOrEmpty(g.Keep.Path)) keepPaths.Add(g.Keep.Path);

            Action<string> del = recycleFile ?? (p => Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(
                p, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin));

            foreach (var g in list)
            {
                foreach (var dup in g.Duplicates)
                {
                    if (dup == null || string.IsNullOrEmpty(dup.Path)) continue;
                    if (keepPaths.Contains(dup.Path) || removed.Contains(dup.Path)) continue;
                    try
                    {
                        if (File.Exists(dup.Path)) del(dup.Path);
                        removed.Add(dup.Path);
                    }
                    catch (Exception ex)
                    {
                        failed.Add(dup.FileName + "：" + ex.Message);
                    }
                }
            }
            return removed;
        }

        void PromptCleanDuplicatesIfAny()
        {
            if (IsDisposed || ConfirmCleanDuplicates == null) return;
            var groups = FindDuplicateGroups(all)
                .Where(g => g.Duplicates.Any(d => !string.IsNullOrEmpty(d.Path) && !promptedDupFiles.Contains(d.Path)))
                .ToList();
            if (groups.Count == 0) return;
            foreach (var g in groups)
                foreach (var d in g.Duplicates)
                    if (!string.IsNullOrEmpty(d.Path)) promptedDupFiles.Add(d.Path);

            if (!ConfirmCleanDuplicates(groups)) return;
            List<string> failed;
            var removed = RecycleDuplicates(groups, null, out failed);
            if (removed.Count > 0)
            {
                all.RemoveAll(i => !string.IsNullOrEmpty(i.Path) && removed.Contains(i.Path));
                Refilter();
                lblStatus.Text += "    （已将 " + removed.Count + " 份重复发票移入回收站，仅保留 1 份）";
            }
            if (failed.Count > 0 && !IsDisposed)
            {
                MessageBox.Show(this, "以下重复文件未能移入回收站：\n\n" + string.Join("\n", failed.Take(10)),
                    Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        bool AskCleanDuplicates(List<DuplicateGroup> groups)
        {
            int dupCount = groups.Sum(g => g.Duplicates.Count);
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("发现 " + groups.Count + " 组同发票号的重复文件（共 " + dupCount + " 份多余副本）：");
            sb.AppendLine();
            foreach (var g in groups.Take(8))
            {
                string title = g.Number.Length > 0 ? "发票号 " + g.Number : "相同内容发票（" + g.Keep.Amount.ToString("F2", CultureInfo.InvariantCulture) + " 元）";
                sb.AppendLine("• " + title);
                sb.AppendLine("  保留：" + g.Keep.FileName);
                sb.AppendLine("  移入回收站：" + string.Join("、", g.Duplicates.Select(d => d.FileName)));
            }
            if (groups.Count > 8) sb.AppendLine("……等共 " + groups.Count + " 组");
            sb.AppendLine();
            sb.Append("是否仅保留每组推荐的 1 份文件，并将其余 " + dupCount + " 份重复文件移入回收站？");
            return MessageBox.Show(this, sb.ToString(), Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
        }

        /// <summary>
        /// 对列表中的有效发票按发票号（无发票号时按文件 SHA-256）去重，每组择优保留 1 条显示：
        /// 优先保留已勾选、PDF 格式（其次 OFD、XML）、文件名含发票号或路径更短的副本。
        /// </summary>
        internal static List<Invoice> DeduplicateInvoices(IEnumerable<Invoice> source, out int hiddenDupCount)
        {
            hiddenDupCount = 0;
            var result = new List<Invoice>();
            var keyToIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var inv in source ?? Enumerable.Empty<Invoice>())
            {
                if (inv == null || !inv.Ok) continue;
                string num = string.IsNullOrWhiteSpace(inv.Number) ? "" : inv.Number.Trim();
                string key = num.Length > 0 ? "N:" + num : "";
                if (key.Length == 0)
                {
                    string hash = InvoiceHistory.FallbackHash(inv);
                    if (hash.Length > 0) key = "H:" + hash;
                }
                if (key.Length == 0) { result.Add(inv); continue; }
                int idx;
                if (!keyToIndex.TryGetValue(key, out idx))
                {
                    keyToIndex[key] = result.Count;
                    result.Add(inv);
                }
                else
                {
                    hiddenDupCount++;
                    var existing = result[idx];
                    if (PreferInvoice(inv, existing))
                    {
                        existing.Checked = false;
                        result[idx] = inv;
                    }
                    else inv.Checked = false;
                }
            }
            return result;
        }

        static bool PreferInvoice(Invoice candidate, Invoice existing)
        {
            if (candidate.Checked != existing.Checked) return candidate.Checked;
            int cr = FormatRank(candidate.Path), er = FormatRank(existing.Path);
            if (cr != er) return cr < er;
            string num = string.IsNullOrWhiteSpace(candidate.Number) ? "" : candidate.Number.Trim();
            if (num.Length > 0)
            {
                bool cHas = !string.IsNullOrEmpty(candidate.FileName) && candidate.FileName.IndexOf(num, StringComparison.OrdinalIgnoreCase) >= 0;
                bool eHas = !string.IsNullOrEmpty(existing.FileName) && existing.FileName.IndexOf(num, StringComparison.OrdinalIgnoreCase) >= 0;
                if (cHas != eHas) return cHas;
            }
            string cp = candidate.Path ?? "", ep = existing.Path ?? "";
            if (cp.Length != ep.Length) return cp.Length < ep.Length;
            return string.Compare(cp, ep, StringComparison.OrdinalIgnoreCase) < 0;
        }

        static int FormatRank(string path)
        {
            if (string.IsNullOrEmpty(path)) return 9;
            string ext = Path.GetExtension(path);
            if (string.Equals(ext, ".pdf", StringComparison.OrdinalIgnoreCase)) return 0;
            if (string.Equals(ext, ".ofd", StringComparison.OrdinalIgnoreCase)) return 1;
            if (string.Equals(ext, ".xml", StringComparison.OrdinalIgnoreCase)) return 2;
            if (ImageInvoiceParser.IsImagePath(path)) return 3;
            return 4;
        }

        void Refilter()
        {
            history.ReloadIfChanged();
            suppress = true;
            lv.BeginUpdate();
            lv.Items.Clear();
            shown.Clear();
            var rows = DeduplicateInvoices(all.Where(i => Pass(i)), out hiddenDupCount);
            rows.Sort(Compare);
            // 无法识别的放最后（灰色）
            var bad = all.Where(i => !i.Ok).OrderBy(i => i.FileName).ToList();
            foreach (var i in rows)
            {
                var expRec = history.FindExport(i);
                shown.Add(i);
                lv.Items.Add(MakeItem(i, expRec, false));
            }
            foreach (var i in bad) lv.Items.Add(MakeItem(i, null, false));
            lv.EndUpdate();
            suppress = false;
            UpdateStatus();
        }

        ListViewItem MakeItem(Invoice i, HistoryRecord expRec, bool dupInList)
        {
            var it = new ListViewItem("");
            it.Tag = i;
            string dir = "";
            try { dir = Path.GetDirectoryName(i.Path) ?? ""; } catch { }
            if (i.Ok)
            {
                it.SubItems.Add(i.Number);
                it.SubItems.Add(i.Amount.ToString("F2", CultureInfo.InvariantCulture));
                it.SubItems.Add(i.Date.HasValue ? i.Date.Value.ToString("yyyy-MM-dd") : "");
                it.SubItems.Add(i.BuyerName);
                it.SubItems.Add(i.BuyerTaxId);
                it.SubItems.Add(dir);
                it.SubItems.Add(i.CategoryDisplay);
                it.SubItems.Add(i.Item);
                string fileStatus = i.FileName;
                if (expRec != null) { fileStatus += " 【已导出 " + expRec.Time.ToString("yyyy-MM-dd") + "】"; it.ForeColor = Color.Firebrick; }
                else if (dupInList) { fileStatus += " 【发票号重复】"; it.ForeColor = Color.DarkOrange; }
                it.SubItems.Add(fileStatus);
                string tip = i.Summary();
                if (expRec != null) tip += "\n[拦截提示] 该发票已于 " + expRec.Time.ToString("yyyy-MM-dd HH:mm") + " 导出过" + (expRec.Note.Length > 0 ? "（" + expRec.Note + "）" : "") + "，不可重复导出。";
                else if (dupInList) tip += "\n[提示] 列表中存在相同发票号的重复文件。";
                it.ToolTipText = tip;
                it.Checked = i.Checked;
            }
            else
            {
                it.SubItems.Add(""); it.SubItems.Add(""); it.SubItems.Add(""); it.SubItems.Add("（无法识别）");
                it.SubItems.Add(""); it.SubItems.Add(dir); it.SubItems.Add(""); it.SubItems.Add("");
                it.SubItems.Add(i.FileName + " — " + i.Error);
                it.ForeColor = SystemColors.GrayText;
                it.ToolTipText = i.Summary();
            }
            return it;
        }

        int Compare(Invoice a, Invoice b)
        {
            int c;
            switch (sortCol)
            {
                case 1: c = string.CompareOrdinal(a.Number, b.Number); break;
                case 2: c = a.Amount.CompareTo(b.Amount); break;
                case 3: c = Nullable.Compare(a.Date, b.Date); break;
                case 4: c = string.Compare(a.BuyerName, b.BuyerName, StringComparison.CurrentCulture); break;
                case 5: c = string.CompareOrdinal(a.BuyerTaxId, b.BuyerTaxId); break;
                case 6: c = string.Compare(Path.GetDirectoryName(a.Path) ?? "", Path.GetDirectoryName(b.Path) ?? "", StringComparison.CurrentCultureIgnoreCase); break;
                case 7: c = string.Compare(a.CategoryDisplay, b.CategoryDisplay, StringComparison.CurrentCulture); break;
                case 8: c = string.Compare(a.Item, b.Item, StringComparison.CurrentCulture); break;
                default: c = string.Compare(a.FileName, b.FileName, StringComparison.CurrentCulture); break;
            }
            if (c == 0) c = string.Compare(a.FileName, b.FileName, StringComparison.CurrentCulture);
            return sortAsc ? c : -c;
        }

        List<Invoice> Selected() { return shown.Where(i => i.Checked).ToList(); }

        bool TryTarget(out long cents)
        {
            cents = 0;
            decimal d;
            string t = txtTarget.Text.Trim().Replace(",", "").Replace("，", "").Replace("¥", "").Replace("￥", "");
            if (!decimal.TryParse(t, NumberStyles.Number, CultureInfo.InvariantCulture, out d) || d <= 0) return false;
            cents = (long)Math.Round(d * 100m);
            return true;
        }

        internal static decimal SumUniqueAmount(IEnumerable<Invoice> invoices)
        {
            decimal sum = 0m;
            var seenNums = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var i in invoices)
            {
                if (i == null || !i.Ok) continue;
                string num = string.IsNullOrWhiteSpace(i.Number) ? "" : i.Number.Trim();
                if (num.Length > 0 && !seenNums.Add(num)) continue;
                sum += i.Amount;
            }
            return sum;
        }

        void UpdateStatus()
        {
            var sel = Selected();
            decimal sum = SumUniqueAmount(sel);
            string s = "显示 " + shown.Count + " / 共 " + all.Count(i => i.Ok) + " 张";
            if (hiddenDupCount > 0) s += "（已去重 " + hiddenDupCount + " 份重复副本）";
            s += "；已选 " + sel.Count + " 张，合计 " + sum.ToString("F2", CultureInfo.InvariantCulture) + " 元";
            long t;
            if (TryTarget(out t))
            {
                decimal diff = sum - t / 100m;
                s += "；与目标相差 " + (diff >= 0 ? "+" : "") + diff.ToString("F2", CultureInfo.InvariantCulture);
            }
            lblStatus.Text = s;
        }

        void SetAll(bool v)
        {
            history.ReloadIfChanged();
            var seenNums = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            suppress = true;
            foreach (ListViewItem it in lv.Items)
            {
                var inv = (Invoice)it.Tag;
                if (!inv.Ok) continue;
                bool check = v;
                if (v)
                {
                    if (history.FindExport(inv) != null) check = false;
                    else if (!string.IsNullOrWhiteSpace(inv.Number) && !seenNums.Add(inv.Number.Trim())) check = false;
                }
                inv.Checked = check; it.Checked = check;
            }
            suppress = false;
            UpdateStatus();
        }

        /// <summary>过滤出可用于凑金额匹配的候选发票：剔除已导出记录，并对同发票号去重。</summary>
        public static List<Invoice> FilterMatchCandidates(IList<Invoice> source, InvoiceHistory hist, out int skippedExported, out int skippedDup)
        {
            skippedExported = 0; skippedDup = 0;
            var result = new List<Invoice>();
            var seenNums = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var seenHashes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var inv in source)
            {
                if (!inv.Ok) continue;
                string hash = InvoiceHistory.FallbackHash(inv);
                if (hist != null && hist.FindExport(inv, hash) != null) { skippedExported++; continue; }
                string num = string.IsNullOrWhiteSpace(inv.Number) ? "" : inv.Number.Trim();
                if ((num.Length > 0 && !seenNums.Add(num)) || (hash.Length > 0 && !seenHashes.Add(hash)))
                { skippedDup++; continue; }
                result.Add(inv);
            }
            return result;
        }

        // ---------- 匹配 ----------
        void MatchNow()
        {
            long target;
            if (!TryTarget(out target)) { MessageBox.Show(this, "请输入大于 0 的目标金额，例如 1234.56", Text); txtTarget.Focus(); return; }
            if (shown.Count == 0) { MessageBox.Show(this, "当前列表没有可选发票。", Text); return; }
            history.ReloadIfChanged();
            int skippedExp, skippedDup;
            var candidates = FilterMatchCandidates(shown, history, out skippedExp, out skippedDup);
            if (candidates.Count == 0)
            {
                MessageBox.Show(this, "当前列表中没有未导出的可用发票（" + skippedExp + " 张已有导出记录）。", Text);
                return;
            }
            Cursor = Cursors.WaitCursor;
            List<int> pick;
            try { pick = Matcher.Find(candidates.Select(i => i.Cents).ToList(), target); }
            finally { Cursor = Cursors.Default; }
            var set = new HashSet<Invoice>(pick.Select(i => candidates[i]));
            suppress = true;
            foreach (ListViewItem it in lv.Items)
            {
                var inv = (Invoice)it.Tag;
                if (!inv.Ok) continue;
                inv.Checked = set.Contains(inv); it.Checked = inv.Checked;
            }
            suppress = false;
            UpdateStatus();
            if (skippedExp > 0 || skippedDup > 0)
            {
                var notes = new List<string>();
                if (skippedExp > 0) notes.Add("已排除 " + skippedExp + " 张已导出发票");
                if (skippedDup > 0) notes.Add("去重 " + skippedDup + " 张重复发票号");
                lblStatus.Text += "    （" + string.Join("，", notes) + "）";
            }
            if (pick.Count == 0)
                MessageBox.Show(this, "当前列表中可用发票合计 " + (candidates.Where(i => i.Cents > 0).Sum(i => i.Cents) / 100m).ToString("F2", CultureInfo.InvariantCulture) + " 元，不足目标金额 " + (target / 100m).ToString("F2", CultureInfo.InvariantCulture) + " 元，无法凑够。", Text);
        }

        // ---------- 导出 ----------
        void DoExport()
        {
            string oldRoot = cfg.RootDir;
            if (!CommitRoot()) return;
            if (!Settings.SameDir(oldRoot, cfg.RootDir)) { Scan(); StartRootScan(); return; }
            var sel = Selected();
            if (sel.Count == 0) { MessageBox.Show(this, "请先勾选要导出的发票。", Text); return; }
            if (!EnsureDirs()) return;
            string outDir = cfg.EffectiveExportDir;

            history.ReloadIfChanged();
            // 1. 拦截已有导出记录的发票
            var exportedConflicts = new List<string>();
            var exportedInvs = new HashSet<Invoice>();
            foreach (var inv in sel)
            {
                var rec = history.FindExport(inv);
                if (rec != null)
                {
                    exportedInvs.Add(inv);
                    exportedConflicts.Add("  · " + (inv.Number.Length > 0 ? inv.Number : inv.FileName) + "（金额 " + inv.Amount.ToString("F2", CultureInfo.InvariantCulture) + "，已于 " + rec.Time.ToString("yyyy-MM-dd") + " 导出）");
                }
            }
            if (exportedConflicts.Count > 0)
            {
                // 自动取消勾选冲突发票，避免误导出
                suppress = true;
                foreach (ListViewItem it in lv.Items)
                {
                    var inv = it.Tag as Invoice;
                    if (inv != null && exportedInvs.Contains(inv)) { inv.Checked = false; it.Checked = false; }
                }
                suppress = false;
                UpdateStatus();
                string preview = string.Join("\n", exportedConflicts.Take(10)) + (exportedConflicts.Count > 10 ? "\n  ……等共 " + exportedConflicts.Count + " 张" : "");
                MessageBox.Show(this, "以下发票在导出记录中已存在，已拦截并取消勾选，避免重复导出：\n\n" + preview, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            // 2. 拦截本次勾选中的重复发票号
            var dupGroups = sel.Select(i => new { Invoice = i, Key = string.IsNullOrWhiteSpace(i.Number)
                                                   ? InvoiceHistory.FallbackHash(i) : i.Number.Trim() })
                               .Where(i => i.Key.Length > 0)
                               .GroupBy(i => i.Key, StringComparer.OrdinalIgnoreCase)
                               .Where(g => g.Count() > 1).ToList();
            if (dupGroups.Count > 0)
            {
                string preview = string.Join("\n", dupGroups.Take(10).Select(g => "  · " +
                    (string.IsNullOrWhiteSpace(g.First().Invoice.Number) ? g.First().Invoice.FileName : "发票号 " + g.Key) +
                    "（勾选了 " + g.Count() + " 份）"));
                MessageBox.Show(this, "所选发票中存在重复项，请取消重复项后再导出：\n\n" + preview, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            decimal sum = sel.Sum(i => i.Amount);
            if (MessageBox.Show(this, "将把 " + sel.Count + " 张发票（合计 " + sum.ToString("F2", CultureInfo.InvariantCulture) + " 元）移动到导出目录：\n" + outDir + "\n\n是否继续？",
                Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
            try
            {
                DateTime now = DateTime.Now;
                var originalPaths = sel.ToDictionary(i => i, i => i.Path);
                string dest;
                lock (history.SyncRoot)
                {
                    history.ReloadIfChanged();
                    if (sel.Any(i => history.FindExport(i) != null))
                        throw new InvalidOperationException("所选发票已有导出记录，请重新选择。");
                    try { dest = Exporter.Export(sel, outDir, now); }
                    finally
                    {
                        var moved = sel.Where(i => i.Path != originalPaths[i]).ToList();
                        if (moved.Count > 0)
                            history.RecordExport(moved, Path.GetFileName(Path.GetDirectoryName(moved[0].Path)), now);
                    }
                }
                foreach (var i in sel) all.Remove(i);
                RefreshAvailableCategories();
                SaveFromUi(); cfg.Save();
                Refilter();
                Process.Start("explorer.exe", "\"" + dest + "\"");
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "导出失败：" + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
                Scan();
            }
        }
    }
}










