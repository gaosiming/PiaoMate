using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace PiaoMate
{
    /// <summary>
    /// 数电发票 XML 与 OFD 解析器（纯逻辑，不依赖 WinForms）。
    /// - XML：提取发票号、开票日期、价税合计、购买方抬头/税号、项目名称（及销售方名称），填入现有 <see cref="Invoice"/> 模型；
    /// - OFD：使用 <see cref="ZipArchive"/> 解压并提取包内嵌的发票 XML 后复用同一解析器（不做 OFD 页面渲染）。
    /// </summary>
    public static class XmlInvoiceParser
    {
        const long MaxXmlEntryBytes = 16L * 1024 * 1024;
        const int MaxOfdEntries = 2048;

        static readonly Regex DateDashRe = new Regex(@"(\d{4})[-/.](\d{1,2})[-/.](\d{1,2})");
        static readonly Regex DateCnRe = new Regex(@"(\d{4})\s*年\s*(\d{1,2})\s*月\s*(\d{1,2})\s*日");
        static readonly Regex DateCompactRe = new Regex(@"^(\d{4})(\d{2})(\d{2})");

        static readonly string[] NumberTags = { "InvoiceNumber", "EIid", "InvoiceNo", "Fphm" };
        static readonly string[] DateTags = { "IssueTime", "RequestTime", "IssueDate", "Kprq", "BillingDate" };
        static readonly string[] AmountTags = { "TotalTax-includedAmount", "TaxInclusiveTotalAmount", "TotalTaxIncludedAmount", "Jshj" };
        static readonly string[] BuyerNameTags = { "BuyerName", "GmfMc" };
        static readonly string[] BuyerTaxTags = { "BuyerIdNum", "BuyerTaxID", "BuyerTaxId", "BuyerTaxNo", "GmfNsrsbh" };
        static readonly string[] SellerNameTags = { "SellerName", "XsfMc" };
        static readonly string[] ItemTags = { "ItemName", "GoodsName", "Item", "Xmmc" };

        static readonly HashSet<string> OfdMetaFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "OFD.xml", "Document.xml", "DocumentRes.xml", "PublicRes.xml", "Annotations.xml",
            "Attachments.xml", "Signatures.xml", "Signature.xml", "CustomTags.xml"
        };

        public static bool IsXmlPath(string path)
        {
            return !string.IsNullOrEmpty(path) && path.EndsWith(".xml", StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsOfdPath(string path)
        {
            return !string.IsNullOrEmpty(path) && path.EndsWith(".ofd", StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsInvoicePath(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            return path.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)
                || path.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)
                || path.EndsWith(".ofd", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>快速判断字节数组是否像 XML 文本（排除 HTML 页面）。</summary>
        public static bool IsXmlBytes(byte[] data)
        {
            if (data == null || data.Length < 5) return false;
            int i = 0;
            // 跳过 UTF-8 BOM
            if (data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF) i = 3;
            while (i < data.Length && i < 256 && (data[i] == ' ' || data[i] == '\t' || data[i] == '\r' || data[i] == '\n')) i++;
            if (i >= data.Length || data[i] != '<') return false;
            string head = Encoding.ASCII.GetString(data, i, Math.Min(data.Length - i, 128)).TrimStart();
            if (head.StartsWith("<!DOCTYPE html", StringComparison.OrdinalIgnoreCase) ||
                head.StartsWith("<html", StringComparison.OrdinalIgnoreCase))
                return false;
            return true;
        }

        /// <summary>判断字节数组是否为 ZIP/OFD 包（含 PK 头且存在 OFD.xml 或内嵌 XML）。</summary>
        public static bool IsOfdBytes(byte[] data)
        {
            if (data == null || data.Length < 4) return false;
            if (data[0] != 'P' || data[1] != 'K' || data[2] != 0x03 || data[3] != 0x04) return false;
            try
            {
                using (var ms = new MemoryStream(data, writable: false))
                using (var zip = new ZipArchive(ms, ZipArchiveMode.Read, leaveOpen: false))
                {
                    int checkedCount = 0;
                    foreach (var entry in zip.Entries)
                    {
                        if (++checkedCount > MaxOfdEntries) break;
                        string name = entry.FullName.Replace('\\', '/');
                        if (name.Equals("OFD.xml", StringComparison.OrdinalIgnoreCase)) return true;
                        if (name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) &&
                            (name.IndexOf("invoice", StringComparison.OrdinalIgnoreCase) >= 0 ||
                             name.IndexOf("attach", StringComparison.OrdinalIgnoreCase) >= 0))
                            return true;
                    }
                }
            }
            catch { }
            return false;
        }

        public static Invoice ParseXml(string path)
        {
            var inv = new Invoice { Path = path ?? "", FileName = string.IsNullOrEmpty(path) ? "" : Path.GetFileName(path) };
            try
            {
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                    throw new FileNotFoundException("文件不存在", path ?? "");
                using (var fs = File.OpenRead(path))
                    ParseXmlStream(fs, inv);
            }
            catch (Exception ex)
            {
                inv.Ok = false;
                inv.Error = ex.Message;
            }
            return inv;
        }

        public static Invoice ParseXml(byte[] xmlBytes, string fileName)
        {
            var inv = new Invoice { Path = "", FileName = fileName ?? "" };
            try
            {
                if (xmlBytes == null || xmlBytes.Length == 0)
                    throw new Exception("XML 内容为空");
                using (var ms = new MemoryStream(xmlBytes, writable: false))
                    ParseXmlStream(ms, inv);
            }
            catch (Exception ex)
            {
                inv.Ok = false;
                inv.Error = ex.Message;
            }
            return inv;
        }

        public static Invoice ParseOfd(string path)
        {
            var inv = new Invoice { Path = path ?? "", FileName = string.IsNullOrEmpty(path) ? "" : Path.GetFileName(path) };
            try
            {
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                    throw new FileNotFoundException("文件不存在", path ?? "");
                using (var fs = File.OpenRead(path))
                    ParseOfdStream(fs, inv);
            }
            catch (Exception ex)
            {
                inv.Ok = false;
                inv.Error = ex.Message;
            }
            return inv;
        }

        public static Invoice ParseOfd(byte[] ofdBytes, string fileName)
        {
            var inv = new Invoice { Path = "", FileName = fileName ?? "" };
            try
            {
                if (ofdBytes == null || ofdBytes.Length == 0)
                    throw new Exception("OFD 内容为空");
                using (var ms = new MemoryStream(ofdBytes, writable: false))
                    ParseOfdStream(ms, inv);
            }
            catch (Exception ex)
            {
                inv.Ok = false;
                inv.Error = ex.Message;
            }
            return inv;
        }

        static void ParseOfdStream(Stream stream, Invoice inv)
        {
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true))
            {
                var xmlEntries = zip.Entries
                    .Take(MaxOfdEntries)
                    .Where(e => e.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) && e.Length > 0 && e.Length <= MaxXmlEntryBytes)
                    .OrderByDescending(ScoreOfdEntry)
                    .ToList();

                if (xmlEntries.Count == 0)
                {
                    inv.Ok = false;
                    inv.Error = "OFD 中未找到内嵌的发票 XML";
                    return;
                }

                string lastError = "";
                foreach (var entry in xmlEntries)
                {
                    var candidate = new Invoice { Path = inv.Path, FileName = inv.FileName };
                    try
                    {
                        using (var es = entry.Open())
                        using (var ms = CopyBounded(es, MaxXmlEntryBytes))
                            ParseXmlStream(ms, candidate);
                    }
                    catch (Exception ex)
                    {
                        candidate.Ok = false;
                        candidate.Error = ex.Message;
                    }
                    if (candidate.Ok)
                    {
                        CopyFields(candidate, inv);
                        return;
                    }
                    if (!string.IsNullOrEmpty(candidate.Error) && ScoreOfdEntry(entry) > 0)
                        lastError = candidate.Error;
                }

                inv.Ok = false;
                inv.Error = lastError.Length > 0 ? "OFD 内嵌发票 XML 解析失败：" + lastError : "OFD 中未找到可识别的数电发票 XML";
            }
        }

        static int ScoreOfdEntry(ZipArchiveEntry entry)
        {
            string full = entry.FullName.Replace('\\', '/');
            string file = Path.GetFileName(full);
            if (OfdMetaFiles.Contains(file)) return -100;
            if (full.IndexOf("/Pages/", StringComparison.OrdinalIgnoreCase) >= 0 ||
                full.IndexOf("/Signs/", StringComparison.OrdinalIgnoreCase) >= 0)
                return -50;
            int score = 0;
            if (full.IndexOf("original_invoice", StringComparison.OrdinalIgnoreCase) >= 0) score += 100;
            else if (full.IndexOf("invoice", StringComparison.OrdinalIgnoreCase) >= 0) score += 80;
            if (full.IndexOf("attach", StringComparison.OrdinalIgnoreCase) >= 0) score += 40;
            return score;
        }

        static MemoryStream CopyBounded(Stream src, long maxBytes)
        {
            var ms = new MemoryStream();
            var buf = new byte[16384];
            long total = 0;
            int n;
            while ((n = src.Read(buf, 0, buf.Length)) > 0)
            {
                total += n;
                if (total > maxBytes) { ms.Dispose(); throw new Exception("OFD 内嵌 XML 体积过大"); }
                ms.Write(buf, 0, n);
            }
            ms.Position = 0;
            return ms;
        }

        static void ParseXmlStream(Stream stream, Invoice inv)
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                IgnoreComments = true,
                IgnoreProcessingInstructions = true,
                MaxCharactersFromEntities = 0,
                MaxCharactersInDocument = MaxXmlEntryBytes
            };

            XDocument doc;
            using (var reader = XmlReader.Create(stream, settings))
                doc = XDocument.Load(reader, LoadOptions.None);

            if (doc.Root == null)
            {
                inv.Ok = false;
                inv.Error = "XML 缺少根节点";
                return;
            }

            var allElements = doc.Root.DescendantsAndSelf().ToList();
            var byLocal = new Dictionary<string, List<XElement>>(StringComparer.OrdinalIgnoreCase);
            foreach (var el in allElements)
            {
                string local = el.Name.LocalName;
                List<XElement> list;
                if (!byLocal.TryGetValue(local, out list))
                {
                    list = new List<XElement>();
                    byLocal[local] = list;
                }
                list.Add(el);
            }

            inv.Number = FirstText(byLocal, NumberTags);
            inv.Date = ParseDate(FirstText(byLocal, DateTags));
            inv.BuyerName = FirstTextInContainer(byLocal, new[] { "BuyerInformation", "Buyer" }, BuyerNameTags)
                         ?? FirstText(byLocal, BuyerNameTags);
            inv.BuyerTaxId = FirstTextInContainer(byLocal, new[] { "BuyerInformation", "Buyer" }, BuyerTaxTags)
                          ?? FirstText(byLocal, BuyerTaxTags);
            inv.SellerName = FirstTextInContainer(byLocal, new[] { "SellerInformation", "Seller" }, SellerNameTags)
                          ?? FirstText(byLocal, SellerNameTags);
            inv.Item = ExtractItems(byLocal);
            inv.Amount = ParseAmount(FirstText(byLocal, AmountTags));

            bool hasInvoiceSignal = inv.Number.Length > 0 || inv.BuyerName.Length > 0 || inv.BuyerTaxId.Length > 0 || inv.Date.HasValue;
            if (inv.Amount == 0)
            {
                inv.Ok = false;
                inv.Error = hasInvoiceSignal ? "未识别到价税合计金额（可能不是发票）" : "不是可识别的数电发票 XML";
                return;
            }
            if (!hasInvoiceSignal)
            {
                inv.Ok = false;
                inv.Error = "不是可识别的数电发票 XML";
                return;
            }

            inv.Ok = true;
            inv.Error = "";
        }

        static string FirstText(Dictionary<string, List<XElement>> byLocal, string[] tagNames)
        {
            foreach (var tag in tagNames)
            {
                List<XElement> list;
                if (!byLocal.TryGetValue(tag, out list)) continue;
                foreach (var el in list)
                {
                    if (el.HasElements) continue;
                    string v = CleanText(el.Value);
                    if (v.Length > 0) return v;
                }
            }
            return "";
        }

        static string FirstTextInContainer(Dictionary<string, List<XElement>> byLocal, string[] containerTags, string[] childTags)
        {
            foreach (var ctag in containerTags)
            {
                List<XElement> containers;
                if (!byLocal.TryGetValue(ctag, out containers)) continue;
                foreach (var c in containers)
                {
                    foreach (var childTag in childTags)
                    {
                        var found = c.Descendants().FirstOrDefault(e => !e.HasElements && e.Name.LocalName.Equals(childTag, StringComparison.OrdinalIgnoreCase));
                        if (found != null)
                        {
                            string v = CleanText(found.Value);
                            if (v.Length > 0) return v;
                        }
                    }
                }
            }
            return null;
        }

        static string ExtractItems(Dictionary<string, List<XElement>> byLocal)
        {
            var items = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var tag in ItemTags)
            {
                List<XElement> list;
                if (!byLocal.TryGetValue(tag, out list)) continue;
                foreach (var el in list)
                {
                    if (el.HasElements) continue;
                    string v = CleanText(el.Value);
                    if (v.Length > 0 && seen.Add(v)) items.Add(v);
                }
                if (items.Count > 0) break;
            }
            return string.Join("；", items);
        }

        static DateTime? ParseDate(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            var m = DateDashRe.Match(text);
            if (!m.Success) m = DateCnRe.Match(text);
            if (!m.Success) m = DateCompactRe.Match(text.Trim());
            if (!m.Success) return null;
            try
            {
                return new DateTime(
                    int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture),
                    int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture),
                    int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture));
            }
            catch { return null; }
        }

        static decimal ParseAmount(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return 0m;
            string s = text.Trim().Replace("¥", "").Replace("￥", "").Replace(",", "").Trim();
            decimal v;
            return decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out v) ? v : 0m;
        }

        static string CleanText(string s)
        {
            return InvoiceParser.Clean((s ?? "").Trim());
        }

        static void CopyFields(Invoice src, Invoice dst)
        {
            dst.Number = src.Number;
            dst.Date = src.Date;
            dst.Amount = src.Amount;
            dst.BuyerName = src.BuyerName;
            dst.BuyerTaxId = src.BuyerTaxId;
            dst.SellerName = src.SellerName;
            dst.Item = src.Item;
            dst.Ok = src.Ok;
            dst.Error = src.Error;
        }
    }
}
