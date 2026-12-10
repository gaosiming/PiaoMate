using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace PiaoMate
{
    /// <summary>
    /// 图片发票 OCR 识别结果人工核对与纠偏对话框：
    /// 左侧展示原图缩略图（点击可用系统看图软件放大），右侧可编辑所有核心字段并实时校验税号位数与类目标签；
    /// 用户确认后以用户核对结果为准，并写入本地 OcrCache 缓存。
    /// </summary>
    public class OcrConfirmForm : Form
    {
        readonly Invoice invoice;
        readonly IList<KeyValuePair<string, string>> companies;
        PictureBox pic;
        Image loadedImg;
        TextBox txtAmount, txtNumber, txtDate, txtBuyer, txtTax, txtItem, txtSeller;
        ComboBox cmbPickCompany;
        Label lblTaxHint, lblTagPreview, lblSuggest;
        Button btnApplySuggest;
        string suggestedBuyer, suggestedItem;

        public OcrConfirmForm(Invoice invoice, IList<KeyValuePair<string, string>> companies = null)
        {
            this.invoice = invoice ?? throw new ArgumentNullException("invoice");
            this.companies = companies ?? new List<KeyValuePair<string, string>>();
            Text = "核对图片发票识别结果 — " + (invoice.FileName ?? "");
            AutoScaleMode = AutoScaleMode.Dpi;
            Font = new Font("Microsoft YaHei UI", 9f);
            ClientSize = new Size(920, 540);
            MinimumSize = new Size(760, 440);
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            MinimizeBox = false;

            suggestedBuyer = InvoiceParser.SuggestOcrBuyerName(invoice, this.companies);
            string dummyTag;
            suggestedItem = InvoiceParser.SuggestMissingLeadingStarItem(invoice.Item, out dummyTag);

            BuildUi();
            LoadValues();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && loadedImg != null)
            {
                loadedImg.Dispose();
                loadedImg = null;
            }
            base.Dispose(disposing);
        }

        static Label L(string t) { return new Label { Text = t, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 6, 4, 3) }; }

        void BuildUi()
        {
            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(10) };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Controls.Add(root);

            var lblHeader = new Label
            {
                AutoSize = true,
                ForeColor = Color.FromArgb(0x1F, 0x4E, 0x79),
                Text = "图片由系统离线 OCR 识别，请对照左侧原图核对并纠正可能的错字或漏字；确认后将以您核对的结果为准。",
                Margin = new Padding(0, 0, 0, 8)
            };
            root.Controls.Add(lblHeader, 0, 0);

            var split = new SplitContainer { Dock = DockStyle.Fill, SplitterDistance = 420, FixedPanel = FixedPanel.None };
            // 左侧：原图预览
            var leftPanel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
            leftPanel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            leftPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            pic = new PictureBox
            {
                Dock = DockStyle.Fill,
                SizeMode = PictureBoxSizeMode.Zoom,
                BackColor = Color.FromArgb(0xF5, 0xF7, 0xFA),
                BorderStyle = BorderStyle.FixedSingle,
                Cursor = Cursors.Hand
            };
            pic.Click += (s, e) => OpenOriginalImage();
            var lblPicHint = new Label { AutoSize = true, ForeColor = SystemColors.GrayText, Text = "点击图片可用系统看图软件放大核对原图", Margin = new Padding(0, 4, 0, 0) };
            leftPanel.Controls.Add(pic, 0, 0);
            leftPanel.Controls.Add(lblPicHint, 0, 1);
            split.Panel1.Controls.Add(leftPanel);

            // 右侧：可编辑表单
            var form = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 11, Padding = new Padding(8, 0, 0, 0), AutoScroll = true };
            form.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            form.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

            int r = 0;
            if (suggestedBuyer != null || suggestedItem != null)
            {
                var sugBox = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true, BackColor = Color.FromArgb(0xFF, 0xF8, 0xE6), Padding = new Padding(6, 4, 6, 4), Margin = new Padding(0, 0, 0, 8) };
                var tips = new List<string>();
                if (suggestedBuyer != null) tips.Add("抬头疑似形近误识，建议改为「" + suggestedBuyer + "」");
                if (suggestedItem != null) tips.Add("项目疑似漏识行首 *，建议补全为「" + suggestedItem + "」");
                lblSuggest = new Label { AutoSize = true, ForeColor = Color.FromArgb(0x8A, 0x4B, 0x00), Text = "纠偏建议：" + string.Join("；", tips), Margin = new Padding(0, 4, 6, 2) };
                btnApplySuggest = new Button { Text = "一键采用建议", AutoSize = true };
                btnApplySuggest.Click += (s, e) => ApplySuggestions();
                sugBox.Controls.Add(lblSuggest);
                sugBox.Controls.Add(btnApplySuggest);
                form.Controls.Add(sugBox, 0, r);
                form.SetColumnSpan(sugBox, 2);
                r++;
            }

            txtAmount = new TextBox { Dock = DockStyle.Fill };
            form.Controls.Add(L("发票金额(元)："), 0, r); form.Controls.Add(txtAmount, 1, r++);

            txtNumber = new TextBox { Dock = DockStyle.Fill };
            form.Controls.Add(L("发票号码："), 0, r); form.Controls.Add(txtNumber, 1, r++);

            txtDate = new TextBox { Dock = DockStyle.Fill };
            form.Controls.Add(L("开票日期："), 0, r); form.Controls.Add(txtDate, 1, r++);

            if (companies.Count > 0)
            {
                cmbPickCompany = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList };
                cmbPickCompany.Items.Add("— 从已配置公司快捷填充抬头与税号 —");
                foreach (var c in companies) cmbPickCompany.Items.Add(c.Key + (c.Value.Length > 0 ? "（" + c.Value + "）" : ""));
                cmbPickCompany.SelectedIndex = 0;
                cmbPickCompany.SelectedIndexChanged += (s, e) =>
                {
                    int idx = cmbPickCompany.SelectedIndex - 1;
                    if (idx >= 0 && idx < companies.Count)
                    {
                        txtBuyer.Text = companies[idx].Key;
                        if (companies[idx].Value.Length > 0) txtTax.Text = companies[idx].Value;
                    }
                };
                form.Controls.Add(L("快捷选公司："), 0, r); form.Controls.Add(cmbPickCompany, 1, r++);
            }

            txtBuyer = new TextBox { Dock = DockStyle.Fill };
            form.Controls.Add(L("购买方抬头："), 0, r); form.Controls.Add(txtBuyer, 1, r++);

            txtTax = new TextBox { Dock = DockStyle.Fill };
            txtTax.TextChanged += (s, e) => UpdateTaxHint();
            form.Controls.Add(L("购买方税号："), 0, r); form.Controls.Add(txtTax, 1, r++);

            lblTaxHint = new Label { AutoSize = true, Margin = new Padding(0, 0, 0, 4) };
            form.Controls.Add(new Label { AutoSize = true }, 0, r); form.Controls.Add(lblTaxHint, 1, r++);

            txtItem = new TextBox { Dock = DockStyle.Fill };
            txtItem.TextChanged += (s, e) => UpdateTagPreview();
            form.Controls.Add(L("项目名称："), 0, r); form.Controls.Add(txtItem, 1, r++);

            lblTagPreview = new Label { AutoSize = true, ForeColor = Color.FromArgb(0x1F, 0x4E, 0x79), Margin = new Padding(0, 0, 0, 4) };
            form.Controls.Add(new Label { AutoSize = true }, 0, r); form.Controls.Add(lblTagPreview, 1, r++);

            txtSeller = new TextBox { Dock = DockStyle.Fill };
            form.Controls.Add(L("销售方："), 0, r); form.Controls.Add(txtSeller, 1, r++);

            split.Panel2.Controls.Add(form);
            root.Controls.Add(split, 0, 1);

            var btns = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Margin = new Padding(0, 8, 0, 0) };
            var btnCancel = new Button { Text = "取消（跳过此图）", AutoSize = true, Padding = new Padding(8, 2, 8, 2) };
            var btnOk = new Button { Text = "确认无误并保存", AutoSize = true, Padding = new Padding(10, 2, 10, 2) };
            btnCancel.Click += (s, e) => { DialogResult = DialogResult.Cancel; Close(); };
            btnOk.Click += (s, e) => CommitAndClose();
            btns.Controls.Add(btnCancel);
            btns.Controls.Add(btnOk);
            root.Controls.Add(btns, 0, 2);
            AcceptButton = btnOk;
            CancelButton = btnCancel;
        }

        void LoadValues()
        {
            if (!string.IsNullOrEmpty(invoice.Path) && File.Exists(invoice.Path))
            {
                try
                {
                    // 通过内存流读取避免占用磁盘文件句柄（影响后续移动/归档/回收）
                    byte[] bytes = File.ReadAllBytes(invoice.Path);
                    using (var ms = new MemoryStream(bytes))
                    using (var tmp = Image.FromStream(ms))
                        loadedImg = new Bitmap(tmp);
                    pic.Image = loadedImg;
                }
                catch { }
            }
            txtAmount.Text = invoice.Amount > 0 ? invoice.Amount.ToString("F2", CultureInfo.InvariantCulture) : "";
            txtNumber.Text = invoice.Number ?? "";
            txtDate.Text = invoice.Date.HasValue ? invoice.Date.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : "";
            txtBuyer.Text = invoice.BuyerName ?? "";
            txtTax.Text = invoice.BuyerTaxId ?? "";
            txtItem.Text = invoice.Item ?? "";
            txtSeller.Text = invoice.SellerName ?? "";
            UpdateTaxHint();
            UpdateTagPreview();
        }

        void ApplySuggestions()
        {
            if (suggestedBuyer != null) txtBuyer.Text = suggestedBuyer;
            if (suggestedItem != null) txtItem.Text = suggestedItem;
        }

        void UpdateTaxHint()
        {
            string t = txtTax.Text.Trim();
            if (t.Length == 0)
            {
                lblTaxHint.Text = "税号为空（个人发票可留空）";
                lblTaxHint.ForeColor = SystemColors.GrayText;
            }
            else if (t.Length < 18)
            {
                lblTaxHint.Text = "当前 " + t.Length + " 位（不足 18 位，保存后将被拒收，请核对补全）";
                lblTaxHint.ForeColor = Color.Firebrick;
            }
            else
            {
                lblTaxHint.Text = "当前 " + t.Length + " 位";
                lblTaxHint.ForeColor = Color.ForestGreen;
            }
        }

        void UpdateTagPreview()
        {
            var tags = InvoiceParser.ExtractCategoryTags(txtItem.Text.Trim());
            lblTagPreview.Text = tags.Count > 0
                ? "类目标签预览：" + string.Join("、", tags)
                : "类目标签预览：（无，需用 *标签* 包围，例如 *生产生活服务*餐饮服务）";
        }

        void OpenOriginalImage()
        {
            if (!string.IsNullOrEmpty(invoice.Path) && File.Exists(invoice.Path))
                try { Process.Start(invoice.Path); } catch { }
        }

        /// <summary>校验并将用户确认的字段写回 Invoice；返回 false 表示金额或日期格式有误。</summary>
        internal bool ApplyToInvoice(out string error)
        {
            error = "";
            decimal amt;
            string amtStr = txtAmount.Text.Trim().Replace(",", "").Replace("¥", "").Replace("￥", "");
            if (!decimal.TryParse(amtStr, NumberStyles.Number, CultureInfo.InvariantCulture, out amt) || amt == 0)
            {
                error = "请输入有效的发票金额（例如 22.10）。";
                return false;
            }
            DateTime? dt = null;
            string dateStr = txtDate.Text.Trim();
            if (dateStr.Length > 0)
            {
                DateTime parsed;
                if (!DateTime.TryParseExact(dateStr, new[] { "yyyy-MM-dd", "yyyy/M/d", "yyyy.M.d", "yyyyMMdd" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out parsed)
                    && !DateTime.TryParse(dateStr, out parsed))
                {
                    error = "开票日期格式无效，请使用 yyyy-MM-dd（如 2026-11-17）或留空。";
                    return false;
                }
                dt = parsed.Date;
            }
            invoice.Amount = amt;
            invoice.Number = txtNumber.Text.Trim();
            invoice.Date = dt;
            invoice.BuyerName = txtBuyer.Text.Trim();
            invoice.BuyerTaxId = txtTax.Text.Trim().ToUpperInvariant();
            invoice.Item = txtItem.Text.Trim();
            invoice.SellerName = txtSeller.Text.Trim();
            invoice.Ok = true;
            invoice.Error = "";
            return true;
        }

        void CommitAndClose()
        {
            string err;
            if (!ApplyToInvoice(out err))
            {
                MessageBox.Show(this, err, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            // 若用户确认后的抬头/税号仍不符合规则（例如漏改了错字或少位税号），弹窗明确提示让用户继续修正或取消拒收
            string reject = InvoiceParser.ValidateForImport(invoice, companies);
            if (reject.Length > 0)
            {
                var r = MessageBox.Show(this, reject + "\n\n点击「是」返回继续修改，点击「否」放弃导入（拒收此发票）。",
                    Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button1);
                if (r == DialogResult.Yes) return;
                DialogResult = DialogResult.Cancel;
                Close();
                return;
            }
            DialogResult = DialogResult.OK;
            Close();
        }
    }
}
