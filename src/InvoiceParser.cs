using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;

namespace PiaoMate
{
    public class Invoice
    {
        public string Path, FileName, Number = "", BuyerName = "", BuyerTaxId = "", SellerName = "", Item = "";
        public DateTime? Date;
        public decimal Amount;
        public bool Ok;
        public string Error = "";
        public bool Checked;
        public long Cents { get { return (long)Math.Round(Amount * 100m); } }
        /// <summary>从项目名称中提取并去重后的类目标签列表（如 "*生产生活服务**餐饮服务*餐费" -> ["生产生活服务", "餐饮服务"]）。</summary>
        public List<string> CategoryTags { get { return InvoiceParser.ExtractCategoryTags(Item); } }
        /// <summary>用于界面展示的去重类目标签文本。</summary>
        public string CategoryDisplay { get { return string.Join("、", CategoryTags); } }

        /// <summary>鼠标悬停时显示的概要信息。</summary>
        public string Summary()
        {
            var sb = new System.Text.StringBuilder();
            if (Ok)
            {
                sb.AppendLine("发票金额：" + Amount.ToString("F2", CultureInfo.InvariantCulture) + " 元");
                sb.AppendLine("抬头：" + BuyerName);
                sb.AppendLine("税号：" + (BuyerTaxId.Length > 0 ? BuyerTaxId : "（无）"));
                if (Number.Length > 0) sb.AppendLine("发票号码：" + Number);
                if (Date.HasValue) sb.AppendLine("开票日期：" + Date.Value.ToString("yyyy-MM-dd"));
                if (SellerName.Length > 0) sb.AppendLine("销售方：" + SellerName);
                string cats = CategoryDisplay;
                if (cats.Length > 0) sb.AppendLine("类目标签：" + cats);
                if (Item.Length > 0) sb.AppendLine("项目：" + Item);
            }
            else sb.AppendLine("无法识别：" + Error);
            sb.Append("文件：" + Path);
            return sb.ToString();
        }
    }

    /// <summary>从电子发票 PDF 中提取开票信息（基于文字坐标，适配全电发票版式）。</summary>
    public static class InvoiceParser
    {
        static readonly Regex TaxRe = new Regex(@"^[0-9A-Z]{15,20}$");
        static readonly Regex MoneyRe = new Regex(@"^[¥￥]\s*(-?[\d,]+(\.\d+)?)$");
        static readonly Regex DateRe2 = new Regex(@"(\d{4})[-/.](\d{1,2})[-/.](\d{1,2})");
        static readonly Regex DateRe = new Regex(@"(\d{4})\s*年\s*(\d{1,2})\s*月\s*(\d{1,2})\s*日");
        static readonly Regex CategoryTagRe = new Regex(@"[*＊]([^*＊;；\r\n]+)[*＊]");

        /// <summary>
        /// 从项目名称中提取被两个 *（或全角 ＊）包围的类目标签并去重，保持首次出现顺序。
        /// 例："*生产生活服务**餐饮服务*餐费" -> ["生产生活服务", "餐饮服务"]（末尾未闭合的"餐费"属于明细，不是标签）。
        /// </summary>
        public static List<string> ExtractCategoryTags(string item)
        {
            var result = new List<string>();
            if (string.IsNullOrWhiteSpace(item)) return result;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Match m in CategoryTagRe.Matches(item))
            {
                string tag = m.Groups[1].Value.Trim();
                if (tag.Length > 0 && seen.Add(tag)) result.Add(tag);
            }
            return result;
        }

        /// <summary>
        /// 检测项目名称是否疑似被 OCR 漏识了行首 '*'（例如 "生产生活服务*餐饮服务"），
        /// 若是，返回补全行首 '*' 后的建议项目名并输出推断的类目标签；否则返回 null。
        /// </summary>
        public static string SuggestMissingLeadingStarItem(string item, out string suggestedTag)
        {
            suggestedTag = "";
            if (string.IsNullOrWhiteSpace(item)) return null;
            if (ExtractCategoryTags(item).Count > 0) return null;
            var segs = item.Split(new[] { '；', ';' }, StringSplitOptions.RemoveEmptyEntries);
            bool changed = false;
            var fixedSegs = new List<string>();
            foreach (var raw in segs)
            {
                string s = raw.Trim();
                int first = s.IndexOfAny(new[] { '*', '＊' });
                int last = s.LastIndexOfAny(new[] { '*', '＊' });
                if (first > 0 && first == last && first < s.Length - 1)
                {
                    string left = s.Substring(0, first).Trim();
                    string right = s.Substring(first + 1).Trim();
                    if (left.Length >= 2 && left.Length <= 20 && right.Length > 0 && !Regex.IsMatch(left, @"\d"))
                    {
                        if (suggestedTag.Length == 0) suggestedTag = left;
                        fixedSegs.Add("*" + left + "*" + right);
                        changed = true;
                        continue;
                    }
                }
                fixedSegs.Add(s);
            }
            return changed ? string.Join("；", fixedSegs) : null;
        }

        /// <summary>
        /// 针对图片 OCR 发票：若 18 位税号精确命中某已知公司，但 OCR 识别的抬头与标准名称差 1~2 个形近字，
        /// 返回建议修正的标准公司名供用户肉眼核对确认；否则返回 null。
        /// </summary>
        public static string SuggestOcrBuyerName(Invoice inv, IList<KeyValuePair<string, string>> knownCompanies)
        {
            if (inv == null || !inv.Ok || knownCompanies == null || knownCompanies.Count == 0) return null;
            if (!ImageInvoiceParser.IsImagePath(inv.Path) && !ImageInvoiceParser.IsImagePath(inv.FileName)) return null;
            string tax = (inv.BuyerTaxId ?? "").Trim();
            string name = (inv.BuyerName ?? "").Trim();
            if (tax.Length != 18 || name.Length == 0) return null;
            foreach (var c in knownCompanies)
            {
                if (c.Value.Length == 18 && string.Equals(c.Value, tax, StringComparison.OrdinalIgnoreCase))
                {
                    if (string.Equals(c.Key, name, StringComparison.OrdinalIgnoreCase)) return null;
                    int maxDist = c.Key.Length >= 8 ? 2 : 1;
                    if (EditDistance(name, c.Key) <= maxDist) return c.Key;
                    return null;
                }
            }
            return null;
        }

        /// <summary>
        /// 导入前合规校验（双向严格匹配）：
        /// 1. 购买方税号非空但不足 18 位 -> 拒收；
        /// 2. 税号匹配已知公司但抬头不一致 -> 拒收；
        /// 3. 抬头匹配已知公司但税号不一致（或缺失）-> 拒收；
        /// 4. 抬头与已知公司高度相似（编辑距离 1~2 字，疑似错别字）-> 拒收。
        /// 通过返回空字符串；不通过返回明确拒收原因。
        /// </summary>
        public static string ValidateForImport(Invoice inv, IList<KeyValuePair<string, string>> knownCompanies)
        {
            if (inv == null || !inv.Ok) return "";
            string tax = (inv.BuyerTaxId ?? "").Trim();
            string name = (inv.BuyerName ?? "").Trim();
            if (tax.Length > 0 && tax.Length < 18)
                return "拒收：购买方税号不足 18 位（当前 " + tax.Length + " 位：" + tax + "），请核对是否为错开发票";

            if (knownCompanies != null && knownCompanies.Count > 0)
            {
                // 1. 税号匹配某已知公司，但抬头不一致
                if (tax.Length > 0)
                {
                    foreach (var c in knownCompanies)
                    {
                        if (c.Value.Length > 0 && string.Equals(c.Value, tax, StringComparison.OrdinalIgnoreCase))
                        {
                            if (!string.Equals(c.Key, name, StringComparison.OrdinalIgnoreCase))
                                return "拒收：购买方抬头与税号不匹配（识别抬头为「" + name + "」，该税号标准抬头应为「" + c.Key + "」）";
                            return "";
                        }
                    }
                }
                // 2. 抬头匹配某已知公司，但税号不一致或缺失
                if (name.Length > 0)
                {
                    foreach (var c in knownCompanies)
                    {
                        if (string.Equals(c.Key, name, StringComparison.OrdinalIgnoreCase))
                        {
                            if (c.Value.Length > 0 && !string.Equals(c.Value, tax, StringComparison.OrdinalIgnoreCase))
                                return "拒收：购买方税号与抬头不匹配（识别税号为「" + (tax.Length > 0 ? tax : "空") + "」，「" + c.Key + "」的标准税号应为「" + c.Value + "」）";
                            return "";
                        }
                    }
                    // 3. 抬头未完全匹配任何已知公司，但与某已知公司高度相似（编辑距离 1~2 字，疑似错别字/漏字）
                    foreach (var c in knownCompanies)
                    {
                        if (c.Key.Length < 4 || name.Length < 4) continue;
                        int dist = EditDistance(name, c.Key);
                        int maxDist = c.Key.Length >= 8 ? 2 : 1;
                        if (dist > 0 && dist <= maxDist)
                            return "拒收：购买方抬头疑似写错（识别为「" + name + "」，接近「" + c.Key + "」）";
                    }
                }
            }
            return "";
        }

        static int EditDistance(string a, string b)
        {
            int n = a.Length, m = b.Length;
            var d = new int[n + 1, m + 1];
            for (int i = 0; i <= n; i++) d[i, 0] = i;
            for (int j = 0; j <= m; j++) d[0, j] = j;
            for (int i = 1; i <= n; i++)
                for (int j = 1; j <= m; j++)
                {
                    int cost = char.ToUpperInvariant(a[i - 1]) == char.ToUpperInvariant(b[j - 1]) ? 0 : 1;
                    d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + cost);
                }
            return d[n, m];
        }

        public static Invoice Parse(string path)
        {
            if (XmlInvoiceParser.IsXmlPath(path)) return XmlInvoiceParser.ParseXml(path);
            if (XmlInvoiceParser.IsOfdPath(path)) return XmlInvoiceParser.ParseOfd(path);
            if (ImageInvoiceParser.IsImagePath(path)) return ImageInvoiceParser.ParseImage(path);
            var inv = new Invoice { Path = path, FileName = System.IO.Path.GetFileName(path) };
            return Read(inv, options => PdfDocument.Open(path, options));
        }

        /// <summary>解析内存中的发票（PDF/XML/OFD/图片，尚未保存到磁盘），返回的 Invoice.Path 为空。</summary>
        public static Invoice Parse(byte[] data, string fileName)
        {
            if (XmlInvoiceParser.IsXmlPath(fileName)) return XmlInvoiceParser.ParseXml(data, fileName);
            if (XmlInvoiceParser.IsOfdPath(fileName)) return XmlInvoiceParser.ParseOfd(data, fileName);
            if (ImageInvoiceParser.IsImagePath(fileName)) return ImageInvoiceParser.ParseImage(data, fileName);
            if (!Downloader.IsPdf(data))
            {
                if (XmlInvoiceParser.IsOfdBytes(data)) return XmlInvoiceParser.ParseOfd(data, fileName);
                if (XmlInvoiceParser.IsXmlBytes(data)) return XmlInvoiceParser.ParseXml(data, fileName);
                if (ImageInvoiceParser.IsImageBytes(data)) return ImageInvoiceParser.ParseImage(data, fileName);
            }
            var inv = new Invoice { Path = "", FileName = fileName ?? "" };
            return Read(inv, options => PdfDocument.Open(data, options));
        }

        static Invoice Read(Invoice inv, Func<ParsingOptions, PdfDocument> open)
        {
            try
            {
                using (var doc = open(new ParsingOptions { UseLenientParsing = true, SkipMissingFonts = true }))
                {
                    if (doc.NumberOfPages < 1) throw new Exception("PDF 没有页面");
                    Page page = doc.GetPage(1);
                    Fill(inv, page.GetWords().ToList(), page.Width);
                }
            }
            catch (Exception ex)
            {
                inv.Ok = false;
                inv.Error = ex.Message;
            }
            return inv;
        }

        // 部首补充区(2E80-2EFF)字符没有兼容分解，手工映射到对应常用汉字（按 Unicode 码位）
        static readonly Dictionary<char, char> Radicals = BuildRadicals();
        static Dictionary<char, char> BuildRadicals()
        {
            var d = new Dictionary<char, char>();
            Action<string, char> add = (cps, to) => { foreach (var h in cps.Split(',')) d[(char)Convert.ToInt32(h, 16)] = to; };
            add("2E85", '人'); add("2E96,2E97", '心'); add("2E98", '手'); add("2E9C", '日'); add("2E9D", '月'); add("2E9F", '母');
            add("2EA1,2EA2", '水'); add("2EA3", '火'); add("2EA7", '牛'); add("2EA8", '犬'); add("2EA9", '玉'); add("2EAB", '目');
            add("2EAE", '竹'); add("2EAF,2EB0", '丝'); add("2EB6,2EB7,2EB8", '羊'); add("2EB9", '老'); add("2EBC", '肉');
            add("2EC1", '虎'); add("2EC2", '衣'); add("2EC3,2EC4", '西'); add("2EC5", '见'); add("2EC6,2EC7", '角');
            add("2EC8", '言'); add("2EC9", '贝'); add("2ECA", '足'); add("2ECB", '车'); add("2ED0", '金');
            add("2ED1,2ED2,2ED3", '长'); add("2ED4", '门'); add("2ED7", '雨'); add("2ED8", '青'); add("2ED9", '韦');
            add("2EDA", '页'); add("2EDB", '风'); add("2EDC", '飞'); add("2EDD,2EDE,2EDF,2EE0", '食'); add("2EE1", '首');
            add("2EE2", '马'); add("2EE3", '骨'); add("2EE4", '鬼'); add("2EE5", '鱼'); add("2EE6", '鸟'); add("2EE7", '盐');
            add("2EE8", '麦'); add("2EE9", '黄'); add("2EEB,2EEC", '齐'); add("2EED,2EEE", '齿'); add("2EEF,2EF0", '龙');
            add("2EF1,2EF2,2EF3", '龟');
            return d;
        }

        /// <summary>把 PDF 中常见的康熙部首(2F00-2FDF)/部首补充(2E80-2EFF)字符（如 ⽉ ⽇ ⽣ ⽅ ⻨ ⻝）还原为常用汉字。</summary>
        public static string Clean(string s)
        {
            if (s == null) return s;
            System.Text.StringBuilder sb = null;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i], o = c;
                if (c >= '\u2F00' && c <= '\u2FDF') o = c.ToString().Normalize(System.Text.NormalizationForm.FormKC)[0];
                else if (c >= '\u2E80' && c <= '\u2EFF') { char m; if (Radicals.TryGetValue(c, out m)) o = m; }
                if (o != c && sb == null) { sb = new System.Text.StringBuilder(s.Length); sb.Append(s, 0, i); }
                if (sb != null) sb.Append(o);
            }
            return sb == null ? s : sb.ToString();
        }

        struct W { public string T; public double L, R, B; }

        static void Fill(Invoice inv, List<Word> words, double pageW)
        {
            var ws = words.Select(w => new W { T = Clean(w.Text.Trim()), L = w.BoundingBox.Left, R = w.BoundingBox.Right, B = w.BoundingBox.Bottom })
                          .Where(w => w.T.Length > 0).ToList();
            string all = string.Join("", ws.Select(w => w.T));
            double half = pageW / 2;

            // 发票号码：优先从「发票号码：」后提取（兼容标签与号码合并为同一词或跨词拆分），兜底匹配独立 20 位数字
            var nm = Regex.Match(all, @"发票号码[：:\s]*(\d{8,20})");
            if (nm.Success) inv.Number = nm.Groups[1].Value;
            else
            {
                var num = ws.FirstOrDefault(w => Regex.IsMatch(w.T, @"^\d{20}$"));
                inv.Number = num.T ?? "";
            }

            var dm = DateRe.Match(all);
            if (!dm.Success) dm = DateRe2.Match(all);
            if (dm.Success)
            {
                try { inv.Date = new DateTime(int.Parse(dm.Groups[1].Value), int.Parse(dm.Groups[2].Value), int.Parse(dm.Groups[3].Value)); } catch { }
            }

            // 购买方(左半页) / 销售方(右半页)
            inv.BuyerName = NameIn(ws, 0, half);
            inv.SellerName = NameIn(ws, half, double.MaxValue);
            var ids = ws.Where(w => TaxRe.IsMatch(w.T) && !Regex.IsMatch(w.T, @"^\d{20}$")).ToList();
            var buyerId = ids.Where(w => w.L < half).OrderBy(w => w.L).FirstOrDefault();
            inv.BuyerTaxId = buyerId.T ?? "";
            // 兜底：若左半页未找到 18 位完整税号，尝试把同行相邻词拼接后再匹配 18 位统一社会信用代码（防 PDF 拆词）
            if (inv.BuyerTaxId.Length != 18)
            {
                string merged18 = FindMerged18TaxId(ws, half);
                if (merged18.Length == 18) inv.BuyerTaxId = merged18;
            }

            // 项目名称：位于表头"项目名称"之下、"合 计"行之上、"单位"列左侧，以 * 开头的行，续行拼接
            inv.Item = ItemNames(ws);

            // 价税合计（小写）
            inv.Amount = TotalAmount(ws);
            if (ws.Count == 0) { inv.Ok = false; inv.Error = "PDF 中没有可提取的文字（可能是扫描件/图片）"; }
            else if (inv.Amount == 0) { inv.Ok = false; inv.Error = "未识别到价税合计金额（可能不是发票）"; }
            else inv.Ok = true;
        }

        static string FindMerged18TaxId(List<W> ws, double half)
        {
            var left = ws.Where(w => w.L < half).OrderByDescending(w => Math.Round(w.B)).ThenBy(w => w.L).ToList();
            var lines = new List<List<W>>();
            foreach (var w in left)
            {
                var line = lines.FirstOrDefault(l => Math.Abs(l[0].B - w.B) < 3.5);
                if (line != null) line.Add(w);
                else lines.Add(new List<W> { w });
            }
            foreach (var l in lines)
            {
                string joined = string.Concat(l.OrderBy(x => x.L).Select(x => x.T));
                var m = Regex.Match(joined, @"(?<![0-9A-Za-z])([0-9A-Z]{18})(?![0-9A-Za-z])");
                if (m.Success) return m.Groups[1].Value;
            }
            return "";
        }

        static string NameIn(List<W> ws, double lo, double hi)
        {
            var label = ws.Where(w => w.T.StartsWith("名称") && w.L >= lo && w.L < hi).OrderByDescending(w => w.B).FirstOrDefault();
            if (label.T == null) return "";
            // 标签与名称可能连成一个词（"名称：某某公司"），也可能分开
            string inline = label.T.Substring(2).TrimStart('：', ':', ' ');
            var parts = ws.Where(w => Math.Abs(w.B - label.B) < 3 && w.L > label.L && w.L < hi && w.L >= lo && !w.T.StartsWith("名称"))
                          .OrderBy(w => w.L).Select(w => w.T);
            return inline + string.Concat(parts);
        }

        static string ItemNames(List<W> ws)
        {
            var head = ws.FirstOrDefault(w => w.T == "项目名称");
            if (head.T == null) return "";
            var colEnd = ws.Where(w => w.T == "单" && Math.Abs(w.B - head.B) < 3).OrderBy(w => w.L).Select(w => w.L).DefaultIfEmpty(190).First();
            var sum = ws.Where(w => (w.T == "合" || w.T == "合计") && w.B < head.B).OrderByDescending(w => w.B).FirstOrDefault();
            double floor = sum.T != null ? sum.B + 4 : 0;
            var rows = ws.Where(w => w.B < head.B - 3 && w.B > floor && w.R <= colEnd + 2 && w.L < colEnd)
                         .OrderByDescending(w => Math.Round(w.B)).ThenBy(w => w.L).ToList();
            var items = new List<string>();
            foreach (var w in rows)
            {
                if (w.T.StartsWith("*") || items.Count == 0) items.Add(w.T);
                else items[items.Count - 1] += w.T;
            }
            return string.Join("；", items.Distinct());
        }

        static decimal TotalAmount(List<W> ws)
        {
            var label = ws.FirstOrDefault(w => w.T.Contains("（小写）") || w.T.Contains("(小写)"));
            // 合并单独成词的 "¥" 与其右侧数字
            var merged = new List<W>();
            for (int i = 0; i < ws.Count; i++)
            {
                var w = ws[i];
                if ((w.T == "¥" || w.T == "￥") )
                {
                    var nx = ws.Where(x => x.T.Length > 0 && Regex.IsMatch(x.T, @"^-?[\d,]+(\.\d+)?$") && Math.Abs(x.B - w.B) < 2 && x.L >= w.R - 1 && x.L - w.R < 12).OrderBy(x => x.L).FirstOrDefault();
                    if (nx.T != null) { merged.Add(new W { T = "¥" + nx.T, L = w.L, R = nx.R, B = w.B }); continue; }
                }
                merged.Add(w);
            }
            ws = merged;
            var cands = new List<Tuple<double, decimal>>();
            foreach (var w in ws)
            {
                var m = MoneyRe.Match(w.T);
                if (!m.Success) continue;
                decimal v;
                if (!decimal.TryParse(m.Groups[1].Value.Replace(",", ""), NumberStyles.Number, CultureInfo.InvariantCulture, out v)) continue;
                cands.Add(Tuple.Create(w.B, v));
                if (label.T != null && Math.Abs(w.B - label.B) < 4 && w.L >= label.L - 2) return v;
            }
            // 兜底：最底部的 ¥ 金额（价税合计行位于合计行之下）
            if (cands.Count > 0) return cands.OrderBy(c => c.Item1).Select(c => c.Item2).First();
            var tm = Regex.Match(string.Concat(ws.Select(w => w.T)), @"小写[）)]?[¥￥]?\s*(\d[\d,]*\.\d{1,2})");
            decimal tv;
            if (tm.Success && decimal.TryParse(tm.Groups[1].Value.Replace(",", ""), NumberStyles.Number, CultureInfo.InvariantCulture, out tv)) return tv;
            return 0;
        }
    }
}





