using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;

namespace PiaoMate
{
    /// <summary>单个 OCR 识别词及其在图片中的像素坐标（左上角原点）。</summary>
    public struct OcrWordBox
    {
        public string Text;
        public double Left, Top, Width, Height;
        public double Right { get { return Left + Width; } }
        public double Bottom { get { return Top + Height; } }
        public double CenterY { get { return Top + Height / 2.0; } }
    }

    /// <summary>单张图片的 OCR 识别结果。</summary>
    public class OcrPage
    {
        public double Width;
        public double Height;
        public readonly List<OcrWordBox> Words = new List<OcrWordBox>();
    }

    /// <summary>
    /// 图片格式发票解析器（.jpg / .jpeg / .png / .bmp）：
    /// - 零外部依赖反射调用 Windows 10/11 系统自带离线 OCR（Windows.Media.Ocr，zh-Hans-CN）；
    /// - 按词坐标提取购买方/销售方、税号、发票号、开票日期、价税合计与项目名称；
    /// - 若图片含国税查验二维码（01,xx,...），自动交叉校验发票号与开票日期；
    /// - 通过 OcrCache（PiaoMate.ocr.tsv）按文件 SHA-256 缓存结果，避免每次扫描重复跑 OCR。
    /// </summary>
    public static class ImageInvoiceParser
    {
        static readonly string[] ImageExts = { ".jpg", ".jpeg", ".png", ".bmp" };
        static readonly Regex TaxRe = new Regex(@"(?<![0-9A-Za-z])([0-9A-Z]{15,20})(?![0-9A-Za-z])");
        static readonly Regex DateCnRe = new Regex(@"(\d{4})\s*年\s*(\d{1,2})\s*月\s*(\d{1,2})\s*日");
        static readonly Regex DateIsoRe = new Regex(@"(?<!\d)(\d{4})[-/.](\d{1,2})[-/.](\d{1,2})(?!\d)");
        static readonly Regex MoneyRe = new Regex(@"[¥￥Y]\s*(-?[\d,]+\.\d{1,2})");
        static readonly Regex PlainMoneyRe = new Regex(@"(?<![\d.])(-?[\d,]+\.\d{2})(?!\d)");

        /// <summary>测试注入点：替换底层 Windows OCR 引擎以便离线或无中文语言包环境下测试。</summary>
        internal static Func<Bitmap, OcrPage> CustomOcrEngine = null;

        public static bool IsImagePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            string ext = Path.GetExtension(path);
            foreach (var e in ImageExts)
                if (string.Equals(ext, e, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        public static bool IsImageBytes(byte[] data)
        {
            if (data == null || data.Length < 4) return false;
            // JPEG: FF D8 FF
            if (data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF) return true;
            // PNG: 89 50 4E 47
            if (data[0] == 0x89 && data[1] == 0x50 && data[2] == 0x4E && data[3] == 0x47) return true;
            // BMP: 42 4D
            if (data[0] == 0x42 && data[1] == 0x4D) return true;
            return false;
        }

        /// <summary>解析磁盘上的图片发票；优先命中 OcrCache，未命中时执行 Windows 离线 OCR 并写入缓存。</summary>
        public static Invoice ParseImage(string path, OcrCache cache = null, bool forceRefresh = false)
        {
            var inv = new Invoice { Path = path ?? "", FileName = Path.GetFileName(path ?? "") };
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                inv.Error = "文件不存在";
                return inv;
            }
            var useCache = cache ?? OcrCache.Default;
            string sha = "";
            try { sha = Organizer.Hash(path); }
            catch (Exception ex) { inv.Error = "无法读取图片：" + ex.Message; return inv; }

            if (!forceRefresh && useCache != null)
            {
                var hit = useCache.TryGet(sha);
                if (hit != null) return hit.ToInvoice(inv.Path, inv.FileName);
            }

            try
            {
                using (var img = Image.FromFile(path))
                using (var bmp = new Bitmap(img))
                {
                    ParseBitmap(inv, bmp);
                }
                if (inv.Ok && useCache != null) useCache.Put(sha, inv);
            }
            catch (Exception ex)
            {
                inv.Ok = false;
                inv.Error = ex.Message;
            }
            return inv;
        }

        /// <summary>解析内存中的图片字节（下载直链或测试用）。</summary>
        public static Invoice ParseImage(byte[] data, string fileName, OcrCache cache = null, bool forceRefresh = false)
        {
            var inv = new Invoice { Path = "", FileName = fileName ?? "" };
            if (data == null || data.Length == 0)
            {
                inv.Error = "图片内容为空";
                return inv;
            }
            string sha;
            using (var h = SHA256.Create()) sha = BitConverter.ToString(h.ComputeHash(data));
            var useCache = cache;
            if (!forceRefresh && useCache != null)
            {
                var hit = useCache.TryGet(sha);
                if (hit != null) return hit.ToInvoice("", inv.FileName);
            }
            try
            {
                using (var ms = new MemoryStream(data))
                using (var img = Image.FromStream(ms))
                using (var bmp = new Bitmap(img))
                {
                    ParseBitmap(inv, bmp);
                }
                if (inv.Ok && useCache != null) useCache.Put(sha, inv);
            }
            catch (Exception ex)
            {
                inv.Ok = false;
                inv.Error = ex.Message;
            }
            return inv;
        }

        static void ParseBitmap(Invoice inv, Bitmap bmp)
        {
            List<string> qrCodes = null;
            try { qrCodes = QrDecoder.Decode(bmp); } catch { }
            var page = CustomOcrEngine != null ? CustomOcrEngine(bmp) : RecognizeWithWindowsOcr(bmp);
            FillFromOcr(inv, page, qrCodes);
        }

        /// <summary>从 OCR 坐标结果与可选国税查验二维码提取发票字段（纯逻辑，便于离线单元测试）。</summary>
        public static void FillFromOcr(Invoice inv, OcrPage page, IEnumerable<string> qrCodes = null)
        {
            if (page == null || page.Words.Count == 0)
            {
                inv.Ok = false;
                inv.Error = "图片中未识别到文字";
                return;
            }

            // 1. 按底部基线（Bottom）将词聚类为水平行（冒号、小数点高度小但基线与文字一致），并规范化全角小数点
            double pageW = page.Width > 0 ? page.Width : page.Words.Max(w => w.Right);
            double half = pageW / 2.0;
            double avgH = Math.Max(10.0, page.Words.Where(w => w.Height > 0).Select(w => w.Height).DefaultIfEmpty(16.0).Max() * 0.55);
            double lineTol = Math.Max(8.0, avgH * 0.75);

            var sorted = page.Words
                .Select(w => new OcrWordBox
                {
                    Text = NormalizeOcrText(InvoiceParser.Clean((w.Text ?? "").Trim())),
                    Left = w.Left,
                    Top = w.Top,
                    Width = w.Width,
                    Height = w.Height
                })
                .Where(w => w.Text.Length > 0)
                .OrderBy(w => w.Bottom)
                .ThenBy(w => w.Left)
                .ToList();

            var lines = new List<List<OcrWordBox>>();
            foreach (var w in sorted)
            {
                var line = lines.FirstOrDefault(l =>
                {
                    double top = l.Min(x => x.Top), bot = l.Max(x => x.Bottom);
                    return Math.Abs(bot - w.Bottom) <= lineTol || (w.Top <= bot && w.Bottom >= top);
                });
                if (line != null) line.Add(w);
                else lines.Add(new List<OcrWordBox> { w });
            }
            foreach (var l in lines) l.Sort((a, b) => a.Left.CompareTo(b.Left));

            string allCompact = string.Concat(lines.Select(l => JoinLineCompact(l)));

            // 2. 国税查验二维码交叉校验（01,类型,代码,发票号,不含税金额,开票日期yyyyMMdd,...）
            string qrNumber = "";
            DateTime? qrDate = null;
            if (qrCodes != null)
            {
                foreach (var code in qrCodes)
                {
                    if (string.IsNullOrWhiteSpace(code)) continue;
                    var p = code.Trim().Split(',');
                    if (p.Length >= 6 && p[0] == "01")
                    {
                        string qn = Regex.Replace(p[3] ?? "", @"\D", "");
                        if (qn.Length >= 8 && qn.Length <= 20 && qrNumber.Length == 0) qrNumber = qn;
                        DateTime qd;
                        if (!qrDate.HasValue && DateTime.TryParseExact(p[5].Trim(), "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out qd))
                            qrDate = qd;
                    }
                }
            }

            // 3. 发票号码
            if (qrNumber.Length > 0) inv.Number = qrNumber;
            else
            {
                var nm = Regex.Match(allCompact, @"发票号码[：:\s]*(\d{8,20})");
                if (nm.Success) inv.Number = nm.Groups[1].Value;
                else
                {
                    var n20 = Regex.Match(allCompact, @"(?<!\d)(\d{20})(?!\d)");
                    inv.Number = n20.Success ? n20.Groups[1].Value : "";
                }
            }

            // 4. 开票日期
            if (qrDate.HasValue) inv.Date = qrDate;
            else
            {
                var dm = DateCnRe.Match(allCompact);
                if (!dm.Success) dm = DateIsoRe.Match(allCompact);
                if (dm.Success)
                {
                    try { inv.Date = new DateTime(int.Parse(dm.Groups[1].Value), int.Parse(dm.Groups[2].Value), int.Parse(dm.Groups[3].Value)); }
                    catch { }
                }
            }

            // 5. 购买方(左半页) / 销售方(右半页) 抬头与税号
            inv.BuyerName = ExtractPartyName(lines, 0, half * 1.04);
            inv.SellerName = ExtractPartyName(lines, half * 0.96, double.MaxValue);
            inv.BuyerTaxId = ExtractBuyerTaxId(lines, half * 1.04);

            // 6. 项目名称
            inv.Item = ExtractItems(lines, pageW);

            // 7. 价税合计（小写）
            inv.Amount = ExtractTotalAmount(lines, allCompact);

            if (inv.Amount == 0)
            {
                inv.Ok = false;
                inv.Error = "未识别到价税合计金额（图片可能模糊或不是发票）";
            }
            else inv.Ok = true;
        }

        static string NormalizeOcrText(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Replace('\uFF0E', '.').Replace('·', '.').Replace('。', '.');
        }

        static string JoinLineCompact(List<OcrWordBox> line)
        {
            if (line == null || line.Count == 0) return "";
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < line.Count; i++)
            {
                string t = line[i].Text;
                if (i > 0 && sb.Length > 0 && t.Length > 0 && IsAsciiAlnum(sb[sb.Length - 1]) && IsAsciiAlnum(t[0]))
                {
                    double gap = line[i].Left - line[i - 1].Right;
                    double charW = line[i - 1].Width / Math.Max(1, line[i - 1].Text.Length);
                    if (gap > charW * 1.2) sb.Append(' ');
                }
                sb.Append(t);
            }
            return sb.ToString();
        }

        static bool IsAsciiAlnum(char c)
        {
            return (c >= '0' && c <= '9') || (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z');
        }

        static string ExtractPartyName(List<List<OcrWordBox>> lines, double lo, double hi)
        {
            foreach (var line in lines)
            {
                var side = line.Where(w => w.Left >= lo && w.Left < hi).ToList();
                if (side.Count == 0) continue;
                string txt = JoinLineCompact(side);
                var m = Regex.Match(txt, @"名\s*称\s*[：:.\s]*(.+)$");
                if (m.Success)
                {
                    string name = m.Groups[1].Value.Trim();
                    // 截断可能误拼接的右侧销售方标签
                    int cut = name.IndexOf("名称", StringComparison.Ordinal);
                    if (cut > 0) name = name.Substring(0, cut).Trim();
                    if (name.Length > 0) return name;
                }
            }
            return "";
        }

        static string ExtractBuyerTaxId(List<List<OcrWordBox>> lines, double leftLimit)
        {
            foreach (var line in lines)
            {
                var left = line.Where(w => w.Left < leftLimit).ToList();
                if (left.Count == 0) continue;
                // 先在紧凑文本中找 15~20 位税号（跳过 20 位纯数字发票号）
                string compact = string.Concat(left.Select(w => w.Text)).Replace(" ", "");
                foreach (Match m in TaxRe.Matches(compact))
                {
                    string v = m.Groups[1].Value;
                    if (Regex.IsMatch(v, @"^\d{20}$")) continue;
                    return v;
                }
            }
            return "";
        }

        static string ExtractItems(List<List<OcrWordBox>> lines, double pageW)
        {
            int headIdx = -1;
            double colEnd = pageW * 0.38;
            for (int i = 0; i < lines.Count; i++)
            {
                string txt = JoinLineCompact(lines[i]);
                if (txt.Contains("项目名称") || txt.Contains("货物或应税劳务"))
                {
                    headIdx = i;
                    var unit = lines[i].FirstOrDefault(w => w.Text == "单" || w.Text == "单位" || w.Text == "数量");
                    if (!string.IsNullOrEmpty(unit.Text) && unit.Left > pageW * 0.2) colEnd = unit.Left;
                    break;
                }
            }
            if (headIdx < 0) return "";
            var items = new List<string>();
            for (int i = headIdx + 1; i < lines.Count; i++)
            {
                string full = JoinLineCompact(lines[i]);
                if (full.Contains("合计") || full.Contains("价税合计")) break;
                var left = lines[i].Where(w => w.Left < colEnd).ToList();
                if (left.Count == 0) continue;
                string seg = JoinLineCompact(left).Trim();
                if (seg.Length == 0) continue;
                if (seg.StartsWith("*") || seg.StartsWith("＊") || items.Count == 0) items.Add(seg);
                else items[items.Count - 1] += seg;
            }
            return string.Join("；", items.Distinct());
        }

        static decimal ExtractTotalAmount(List<List<OcrWordBox>> lines, string allCompact)
        {
            // 1. 优先找「（小写）」所在行右侧的金额
            foreach (var line in lines)
            {
                string txt = JoinLineCompact(line);
                if (!txt.Contains("小写")) continue;
                int idx = txt.IndexOf("小写", StringComparison.Ordinal);
                string tail = txt.Substring(idx + 2);
                var m = MoneyRe.Match(tail);
                if (!m.Success) m = PlainMoneyRe.Match(tail);
                decimal v;
                if (m.Success && decimal.TryParse(m.Groups[1].Value.Replace(",", ""), NumberStyles.Number, CultureInfo.InvariantCulture, out v) && v != 0)
                    return v;
            }
            // 2. 兜底：全文中「小写」紧跟的金额
            var tm = Regex.Match(allCompact, @"小写[）)]?[¥￥Y]?\s*(-?[\d,]+\.\d{1,2})");
            decimal tv;
            if (tm.Success && decimal.TryParse(tm.Groups[1].Value.Replace(",", ""), NumberStyles.Number, CultureInfo.InvariantCulture, out tv) && tv != 0)
                return tv;
            // 3. 再兜底：从下往上找带 ¥/￥ 的金额（价税合计通常位于最底部）
            for (int i = lines.Count - 1; i >= 0; i--)
            {
                string txt = JoinLineCompact(lines[i]);
                var ms = Regex.Matches(txt, @"[¥￥]\s*(-?[\d,]+\.\d{1,2})");
                if (ms.Count > 0)
                {
                    decimal v;
                    if (decimal.TryParse(ms[ms.Count - 1].Groups[1].Value.Replace(",", ""), NumberStyles.Number, CultureInfo.InvariantCulture, out v) && v != 0)
                        return v;
                }
            }
            return 0m;
        }

        // ---------- Windows 10/11 原生离线 OCR（零外部 DLL 反射调用） ----------
        static readonly object winOcrLock = new object();
        static object cachedOcrEngine;
        static bool winOcrInitTried;
        static string winOcrInitError;

        /// <summary>检测当前 Windows 系统是否可用离线中文 OCR。</summary>
        public static bool IsWindowsOcrAvailable()
        {
            string err;
            return GetOrCreateWindowsOcrEngine(out err) != null;
        }

        static object GetOrCreateWindowsOcrEngine(out string error)
        {
            lock (winOcrLock)
            {
                if (winOcrInitTried) { error = winOcrInitError; return cachedOcrEngine; }
                winOcrInitTried = true;
                try
                {
                    var engineType = Type.GetType("Windows.Media.Ocr.OcrEngine, Windows.Media.Ocr, ContentType=WindowsRuntime", false);
                    var langType = Type.GetType("Windows.Globalization.Language, Windows.Globalization, ContentType=WindowsRuntime", false);
                    if (engineType == null || langType == null)
                    {
                        winOcrInitError = "当前系统不支持 Windows 内置 OCR（需 Windows 10/11）";
                        error = winOcrInitError;
                        return null;
                    }
                    var tryFromLang = engineType.GetMethod("TryCreateFromLanguage", BindingFlags.Public | BindingFlags.Static);
                    foreach (var tag in new[] { "zh-Hans-CN", "zh-Hans", "zh-CN" })
                    {
                        try
                        {
                            var lang = Activator.CreateInstance(langType, new object[] { tag });
                            var eng = tryFromLang.Invoke(null, new[] { lang });
                            if (eng != null) { cachedOcrEngine = eng; error = null; return eng; }
                        }
                        catch { }
                    }
                    var tryUser = engineType.GetMethod("TryCreateFromUserProfileLanguages", BindingFlags.Public | BindingFlags.Static);
                    if (tryUser != null)
                    {
                        var userEng = tryUser.Invoke(null, null);
                        if (userEng != null)
                        {
                            string tag = "";
                            try
                            {
                                var recLang = GetProp(userEng, "RecognizerLanguage");
                                tag = (GetProp(recLang, "LanguageTag") as string) ?? "";
                            }
                            catch { }
                            if (tag.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
                            {
                                cachedOcrEngine = userEng;
                                error = null;
                                return cachedOcrEngine;
                            }
                        }
                    }
                    winOcrInitError = "系统未安装中文 OCR 语言包（请在 Windows 设置 -> 时间和语言 -> 语言 中安装简体中文）";
                }
                catch (Exception ex)
                {
                    winOcrInitError = "初始化 Windows OCR 失败：" + (ex.InnerException != null ? ex.InnerException.Message : ex.Message);
                }
                error = winOcrInitError;
                return cachedOcrEngine;
            }
        }

        static OcrPage RecognizeWithWindowsOcr(Bitmap source)
        {
            string err;
            var engine = GetOrCreateWindowsOcrEngine(out err);
            if (engine == null) throw new InvalidOperationException(err ?? "Windows OCR 不可用");

            // 超过 2200px 宽的大图等比缩放，大幅降低 OCR 耗时与内存
            Bitmap scaled = null;
            Bitmap work = source;
            const int maxSide = 2200;
            if (source.Width > maxSide || source.Height > maxSide)
            {
                double ratio = Math.Min((double)maxSide / source.Width, (double)maxSide / source.Height);
                int nw = Math.Max(1, (int)Math.Round(source.Width * ratio));
                int nh = Math.Max(1, (int)Math.Round(source.Height * ratio));
                scaled = new Bitmap(nw, nh, PixelFormat.Format32bppArgb);
                using (var g = Graphics.FromImage(scaled))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.DrawImage(source, 0, 0, nw, nh);
                }
                work = scaled;
            }

            try
            {
                byte[] bgra;
                int w = work.Width, h = work.Height;
                if (work.PixelFormat == PixelFormat.Format32bppArgb)
                    bgra = CopyBgraBytes(work);
                else
                {
                    using (var conv = new Bitmap(w, h, PixelFormat.Format32bppArgb))
                    {
                        using (var g = Graphics.FromImage(conv)) g.DrawImage(work, 0, 0, w, h);
                        bgra = CopyBgraBytes(conv);
                    }
                }

                var writerType = Type.GetType("Windows.Storage.Streams.DataWriter, Windows.Storage.Streams, ContentType=WindowsRuntime", true);
                var sbType = Type.GetType("Windows.Graphics.Imaging.SoftwareBitmap, Windows.Graphics.Imaging, ContentType=WindowsRuntime", true);
                var fmtType = Type.GetType("Windows.Graphics.Imaging.BitmapPixelFormat, Windows.Graphics.Imaging, ContentType=WindowsRuntime", true);
                var alphaType = Type.GetType("Windows.Graphics.Imaging.BitmapAlphaMode, Windows.Graphics.Imaging, ContentType=WindowsRuntime", true);

                object ibuffer;
                var writer = Activator.CreateInstance(writerType);
                try
                {
                    writerType.GetMethod("WriteBytes").Invoke(writer, new object[] { bgra });
                    ibuffer = writerType.GetMethod("DetachBuffer").Invoke(writer, null);
                }
                finally { (writer as IDisposable)?.Dispose(); }

                object bgra8 = Enum.Parse(fmtType, "Bgra8");
                object premul = Enum.Parse(alphaType, "Premultiplied");
                var createCopy = sbType.GetMethods(BindingFlags.Public | BindingFlags.Static)
                    .First(m => m.Name == "CreateCopyFromBuffer" && m.GetParameters().Length == 5);
                var softBmp = createCopy.Invoke(null, new[] { ibuffer, bgra8, (object)w, (object)h, premul });
                try
                {
                    var op = InvokeMethod(engine, "RecognizeAsync", softBmp);
                    var ocrResult = WaitWinRtAsync(op);
                    var page = new OcrPage { Width = w, Height = h };
                    var linesObj = GetProp(ocrResult, "Lines") as System.Collections.IEnumerable;
                    if (linesObj != null)
                    {
                        foreach (var lineObj in linesObj)
                        {
                            var wordsObj = GetProp(lineObj, "Words") as System.Collections.IEnumerable;
                            if (wordsObj == null) continue;
                            foreach (var wordObj in wordsObj)
                            {
                                string text = GetProp(wordObj, "Text") as string;
                                var rect = GetProp(wordObj, "BoundingRect");
                                double left = Convert.ToDouble(GetProp(rect, "X"));
                                double top = Convert.ToDouble(GetProp(rect, "Y"));
                                double rw = Convert.ToDouble(GetProp(rect, "Width"));
                                double rh = Convert.ToDouble(GetProp(rect, "Height"));
                                page.Words.Add(new OcrWordBox { Text = text ?? "", Left = left, Top = top, Width = rw, Height = rh });
                            }
                        }
                    }
                    return page;
                }
                finally { (softBmp as IDisposable)?.Dispose(); }
            }
            finally
            {
                if (scaled != null) scaled.Dispose();
            }
        }

        static byte[] CopyBgraBytes(Bitmap bmp)
        {
            var rect = new Rectangle(0, 0, bmp.Width, bmp.Height);
            var data = bmp.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                int rowBytes = bmp.Width * 4;
                var buf = new byte[rowBytes * bmp.Height];
                if (data.Stride == rowBytes)
                    Marshal.Copy(data.Scan0, buf, 0, buf.Length);
                else
                {
                    for (int y = 0; y < bmp.Height; y++)
                        Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), buf, y * rowBytes, rowBytes);
                }
                return buf;
            }
            finally { bmp.UnlockBits(data); }
        }

        static PropertyInfo FindProp(Type t, string name)
        {
            var p = t.GetProperty(name);
            if (p != null) return p;
            foreach (var itf in t.GetInterfaces())
            {
                p = itf.GetProperty(name);
                if (p != null) return p;
            }
            return null;
        }

        static MethodInfo FindMethod(Type t, string name, int argCount)
        {
            var m = t.GetMethods(BindingFlags.Public | BindingFlags.Instance).FirstOrDefault(x => x.Name == name && x.GetParameters().Length == argCount);
            if (m != null) return m;
            foreach (var itf in t.GetInterfaces())
            {
                m = itf.GetMethods(BindingFlags.Public | BindingFlags.Instance).FirstOrDefault(x => x.Name == name && x.GetParameters().Length == argCount);
                if (m != null) return m;
            }
            return null;
        }

        static object GetProp(object obj, string name)
        {
            var p = FindProp(obj.GetType(), name);
            if (p == null) throw new MissingMemberException(obj.GetType().FullName, name);
            return p.GetValue(obj);
        }

        static object InvokeMethod(object obj, string name, params object[] args)
        {
            var m = FindMethod(obj.GetType(), name, args.Length);
            if (m == null) throw new MissingMethodException(obj.GetType().FullName, name);
            return m.Invoke(obj, args);
        }

        static object WaitWinRtAsync(object op)
        {
            var asyncInfoType = Type.GetType("Windows.Foundation.IAsyncInfo, Windows.Foundation, ContentType=WindowsRuntime", true);
            var ocrResType = Type.GetType("Windows.Media.Ocr.OcrResult, Windows.Media.Ocr, ContentType=WindowsRuntime", true);
            var asyncOpType = Type.GetType("Windows.Foundation.IAsyncOperation`1, Windows.Foundation, ContentType=WindowsRuntime", true).MakeGenericType(ocrResType);
            var statusProp = asyncInfoType.GetProperty("Status");
            var errProp = asyncInfoType.GetProperty("ErrorCode");
            var getResults = asyncOpType.GetMethod("GetResults");
            var deadline = DateTime.UtcNow.AddSeconds(30);
            while (true)
            {
                int status = Convert.ToInt32(statusProp.GetValue(op));
                if (status == 1) // Completed
                    return getResults.Invoke(op, null);
                if (status == 2) throw new OperationCanceledException("OCR 识别已取消");
                if (status == 3)
                {
                    var ex = errProp != null ? errProp.GetValue(op) as Exception : null;
                    throw new InvalidOperationException("OCR 识别失败：" + (ex != null ? ex.Message : "未知错误"), ex);
                }
                if (DateTime.UtcNow > deadline) throw new TimeoutException("OCR 识别超时");
                Thread.Sleep(5);
            }
        }
    }
}
