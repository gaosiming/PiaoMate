using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace PiaoMate
{
    /// <summary>单条图片 OCR 解析缓存记录（按文件 SHA-256 索引）。</summary>
    public class OcrCacheEntry
    {
        public string Sha256 = "";
        public DateTime LastSeen;
        public string Number = "";
        public decimal Amount;
        public DateTime? Date;
        public string BuyerTaxId = "";
        public string BuyerName = "";
        public string SellerName = "";
        public string Item = "";

        public Invoice ToInvoice(string path, string fileName)
        {
            return new Invoice
            {
                Path = path ?? "",
                FileName = fileName ?? "",
                Number = Number ?? "",
                Amount = Amount,
                Date = Date,
                BuyerTaxId = BuyerTaxId ?? "",
                BuyerName = BuyerName ?? "",
                SellerName = SellerName ?? "",
                Item = Item ?? "",
                Ok = Amount != 0
            };
        }
    }

    /// <summary>
    /// 图片发票 OCR 本地解析缓存（PiaoMate.ocr.tsv）：
    /// - 按文件 SHA-256 索引，避免每次启动重复对图片跑 OCR；
    /// - 记录最近命中日期（LastSeen），自动清理超过 14 个月未命中的过期条目；
    /// - 主窗口全量递归扫描后调用 PruneOrphans：移除已不在发票库且超过宽限期（默认 30 天）的孤儿缓存。
    /// </summary>
    public class OcrCache
    {
        public const string FileName = "PiaoMate.ocr.tsv";
        public const int RetentionMonths = 14;
        public const int DefaultOrphanGraceDays = 30;

        static readonly object defaultLock = new object();
        static OcrCache defaultInstance;

        readonly string path;
        readonly object sync = new object();
        readonly Dictionary<string, OcrCacheEntry> byHash = new Dictionary<string, OcrCacheEntry>(StringComparer.OrdinalIgnoreCase);
        bool dirty;

        public string FilePath { get { return path; } }
        public int Count { get { lock (sync) return byHash.Count; } }

        public static OcrCache Default
        {
            get
            {
                if (defaultInstance != null) return defaultInstance;
                lock (defaultLock)
                {
                    if (defaultInstance == null) defaultInstance = new OcrCache(ResolvePath());
                    return defaultInstance;
                }
            }
        }

        /// <summary>按与 PiaoMate.config / PiaoMate.history.tsv 一致的便携策略确定缓存路径。</summary>
        public static string ResolvePath()
        {
            string exeDir = AppDomain.CurrentDomain.BaseDirectory;
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string portable = Path.Combine(exeDir, FileName);
            string roaming = Path.Combine(appData, "PiaoMate", FileName);
            if (File.Exists(portable)) return portable;
            if (File.Exists(roaming)) return roaming;
            try
            {
                string probe = Path.Combine(exeDir, ".pm_ocr_write_" + Guid.NewGuid().ToString("N"));
                File.WriteAllText(probe, "");
                File.Delete(probe);
                return portable;
            }
            catch { return roaming; }
        }

        public OcrCache(string path, DateTime? now = null)
        {
            this.path = path;
            Load(now ?? DateTime.Now);
        }

        void Load(DateTime now)
        {
            lock (sync)
            {
                byHash.Clear();
                dirty = false;
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
                DateTime cutoff = now.Date.AddMonths(-RetentionMonths);
                bool dropped = false;
                try
                {
                    foreach (var raw in File.ReadAllLines(path, Encoding.UTF8))
                    {
                        if (string.IsNullOrWhiteSpace(raw) || raw[0] == '#') continue;
                        var e = ParseLine(raw);
                        if (e == null || e.Sha256.Length == 0) continue;
                        if (e.LastSeen.Date < cutoff) { dropped = true; continue; }
                        byHash[e.Sha256] = e;
                    }
                    if (dropped) SaveLocked();
                }
                catch { }
            }
        }

        /// <summary>按 SHA-256 查询缓存，命中时刷新 LastSeen（跨天时标记待落盘）。</summary>
        public OcrCacheEntry TryGet(string sha256, DateTime? now = null)
        {
            string key = NormHash(sha256);
            if (key.Length == 0) return null;
            DateTime today = (now ?? DateTime.Now).Date;
            lock (sync)
            {
                OcrCacheEntry e;
                if (!byHash.TryGetValue(key, out e)) return null;
                if (e.LastSeen.Date < today)
                {
                    e.LastSeen = today;
                    dirty = true;
                }
                return e;
            }
        }

        /// <summary>写入或覆盖一条图片 OCR 缓存并原子落盘。</summary>
        public void Put(string sha256, Invoice inv, DateTime? now = null)
        {
            string key = NormHash(sha256);
            if (key.Length == 0 || inv == null || !inv.Ok) return;
            DateTime today = (now ?? DateTime.Now).Date;
            lock (sync)
            {
                byHash[key] = new OcrCacheEntry
                {
                    Sha256 = key,
                    LastSeen = today,
                    Number = Clean(inv.Number),
                    Amount = inv.Amount,
                    Date = inv.Date,
                    BuyerTaxId = Clean(inv.BuyerTaxId),
                    BuyerName = Clean(inv.BuyerName),
                    SellerName = Clean(inv.SellerName),
                    Item = Clean(inv.Item)
                };
                SaveLocked();
            }
        }

        /// <summary>移除指定 SHA-256 的缓存（用于强制重新 OCR）。</summary>
        public bool Remove(string sha256)
        {
            string key = NormHash(sha256);
            if (key.Length == 0) return false;
            lock (sync)
            {
                if (!byHash.Remove(key)) return false;
                SaveLocked();
                return true;
            }
        }

        /// <summary>
        /// 全量扫描后清理脏缓存：
        /// - 刷新存活图片集合的 LastSeen；
        /// - 剔除已超过 14 个月未命中的条目；
        /// - 剔除不在 aliveHashes 中且 LastSeen 超过 graceDays（默认 30 天）的孤儿条目。
        /// </summary>
        public int PruneOrphans(IEnumerable<string> aliveHashes, DateTime? now = null, int graceDays = DefaultOrphanGraceDays)
        {
            DateTime today = (now ?? DateTime.Now).Date;
            DateTime ttlCutoff = today.AddMonths(-RetentionMonths);
            DateTime orphanCutoff = today.AddDays(-Math.Max(0, graceDays));
            var alive = new HashSet<string>(
                (aliveHashes ?? Enumerable.Empty<string>()).Select(NormHash).Where(h => h.Length > 0),
                StringComparer.OrdinalIgnoreCase);

            lock (sync)
            {
                var toRemove = new List<string>();
                foreach (var kv in byHash)
                {
                    if (alive.Contains(kv.Key))
                    {
                        if (kv.Value.LastSeen.Date < today) { kv.Value.LastSeen = today; dirty = true; }
                    }
                    else if (kv.Value.LastSeen.Date < ttlCutoff || kv.Value.LastSeen.Date <= orphanCutoff)
                    {
                        toRemove.Add(kv.Key);
                    }
                }
                foreach (var k in toRemove) byHash.Remove(k);
                if (toRemove.Count > 0 || dirty) SaveLocked();
                return toRemove.Count;
            }
        }

        public void Flush()
        {
            lock (sync)
            {
                if (dirty) SaveLocked();
            }
        }

        void SaveLocked()
        {
            try
            {
                if (string.IsNullOrEmpty(path)) return;
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                string tmp = path + ".tmp";
                using (var sw = new StreamWriter(tmp, false, new UTF8Encoding(false)))
                {
                    foreach (var e in byHash.Values.OrderBy(x => x.Sha256, StringComparer.OrdinalIgnoreCase))
                        sw.WriteLine(FormatLine(e));
                }
                if (File.Exists(path)) File.Replace(tmp, path, null);
                else File.Move(tmp, path);
                dirty = false;
            }
            catch { }
        }

        static string FormatLine(OcrCacheEntry e)
        {
            return string.Join("\t", new[]
            {
                NormHash(e.Sha256),
                e.LastSeen.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                Clean(e.Number),
                e.Amount.ToString("F2", CultureInfo.InvariantCulture),
                e.Date.HasValue ? e.Date.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : "",
                Clean(e.BuyerTaxId),
                Clean(e.BuyerName),
                Clean(e.SellerName),
                Clean(e.Item)
            });
        }

        static OcrCacheEntry ParseLine(string line)
        {
            var p = line.Split('\t');
            if (p.Length < 4) return null;
            DateTime seen;
            if (!DateTime.TryParseExact(p[1], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out seen))
                seen = DateTime.Today;
            decimal amt;
            if (!decimal.TryParse(p[3], NumberStyles.Number, CultureInfo.InvariantCulture, out amt)) amt = 0m;
            DateTime? invDate = null;
            DateTime dt;
            if (p.Length > 4 && DateTime.TryParseExact(p[4], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out dt))
                invDate = dt;
            return new OcrCacheEntry
            {
                Sha256 = NormHash(p[0]),
                LastSeen = seen.Date,
                Number = p[2],
                Amount = amt,
                Date = invDate,
                BuyerTaxId = p.Length > 5 ? p[5] : "",
                BuyerName = p.Length > 6 ? p[6] : "",
                SellerName = p.Length > 7 ? p[7] : "",
                Item = p.Length > 8 ? p[8] : ""
            };
        }

        public static string NormHash(string s) { return string.IsNullOrWhiteSpace(s) ? "" : s.Replace("-", "").Trim().ToUpperInvariant(); }
        static string Clean(string s) { return string.IsNullOrEmpty(s) ? "" : s.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ').Trim(); }
    }
}
