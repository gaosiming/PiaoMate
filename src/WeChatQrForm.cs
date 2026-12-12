using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace PiaoMate
{
    /// <summary>
    /// 只能用微信扫码开票的二维码（网页返回 404，常见于微信小程序入口码）：重新生成二维码直接显示，
    /// 用户用手机微信扫屏幕即可；也可复制到剪贴板粘贴到电脑版微信识别。
    /// </summary>
    public static class WeChatQrForm
    {
        /// <summary>一次最多显示的二维码个数。</summary>
        public const int MaxCodes = 4;
        const int QrSize = 260;

        public const string Hint = "这些开票二维码的网页打不开，只能用微信扫码开票（会打开小程序）。\r\n" +
                                   "请用手机微信直接扫下面的二维码；开好后把收到的发票文件拖入票小秘即可自动整理。";

        /// <summary>创建窗口（不显示），供界面调用和测试。</summary>
        public static Form Create(IList<string> urls)
        {
            var list = (urls ?? new List<string>()).Where(u => !string.IsNullOrEmpty(u)).Distinct().Take(MaxCodes).ToList();
            var f = new Form
            {
                Text = "请用微信扫码开票",
                FormBorderStyle = FormBorderStyle.FixedDialog,
                MaximizeBox = false, MinimizeBox = false, ShowIcon = false, ShowInTaskbar = false,
                StartPosition = FormStartPosition.CenterParent,
                AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Font = new Font("Microsoft YaHei UI", 9f),
                Padding = new Padding(12),
                BackColor = Color.White,
            };
            var root = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false };
            root.Controls.Add(new Label { Text = Hint, AutoSize = true, MaximumSize = new Size(Math.Max(1, list.Count) * (QrSize + 16), 0), Margin = new Padding(0, 0, 0, 10) });

            var codes = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, AutoSize = true, WrapContents = false };
            var images = new List<Image>();
            for (int i = 0; i < list.Count; i++)
            {
                string url = list[i];
                var cell = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 16, 0) };
                var img = QrEncoder.Encode(url, QrSize);
                images.Add(img);
                cell.Controls.Add(new PictureBox { Image = img, Size = new Size(QrSize, QrSize), SizeMode = PictureBoxSizeMode.Zoom, Name = "qr" + i });
                if (list.Count > 1) cell.Controls.Add(new Label { Text = "第 " + (i + 1) + " 个", AutoSize = true });
                var copy = new Button { Text = "复制二维码", AutoSize = true, Tag = url };
                copy.Click += (s, e) =>
                {
                    bool ok = MainForm.CopyQrToClipboard((string)((Button)s).Tag);
                    ((Button)s).Text = ok ? "已复制，可粘贴到电脑版微信" : "复制失败，请重试";
                };
                cell.Controls.Add(copy);
                codes.Controls.Add(cell);
            }
            root.Controls.Add(codes);
            if (urls != null && urls.Distinct().Count() > MaxCodes)
                root.Controls.Add(new Label { Text = "（还有 " + (urls.Distinct().Count() - MaxCodes) + " 个未显示，请扫完后再次导入）", AutoSize = true, ForeColor = Color.DimGray });

            var close = new Button { Text = "关闭", AutoSize = true, DialogResult = DialogResult.OK, Anchor = AnchorStyles.Right, Margin = new Padding(0, 10, 0, 0) };
            root.Controls.Add(close);
            f.AcceptButton = f.CancelButton = close;
            f.Controls.Add(root);
            f.FormClosed += (s, e) => { foreach (var img in images) img.Dispose(); };
            return f;
        }

        public static void ShowFor(IWin32Window owner, IList<string> urls)
        {
            if (urls == null || urls.Count == 0) return;
            using (var f = Create(urls)) f.ShowDialog(owner);
        }
    }
}
