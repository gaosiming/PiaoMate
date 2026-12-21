using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace PiaoMate
{
    /// <summary>单条导入结果明细。</summary>
    public class ImportEntry
    {
        public string Source = "";
        public string Detail = "";
        public string Target = "";
        /// <summary>网址类输入的原始链接（二维码中的网址）。</summary>
        public string Url = "";
        public Invoice Invoice;
    }

    /// <summary>需要在内置浏览器中打开的开票/获取发票页项。</summary>
    public class BrowserEntry
    {
        public string Source = "";
        public string Url = "";
        public string Reason = "";
        /// <summary>仅用于获取/下载已开具发票（如电子税务局交付页），打开内置浏览器时无需选择开票抬头、不自动填表。</summary>
        public bool DownloadOnly;
    }

    /// <summary>主窗口统一导入的汇总结果。</summary>
    public class ImportSummary
    {
        public readonly List<ImportEntry> Imported = new List<ImportEntry>();
        public readonly List<ImportEntry> Blocked = new List<ImportEntry>();
        public readonly List<ImportEntry> Skipped = new List<ImportEntry>();
        public readonly List<ImportEntry> Failed = new List<ImportEntry>();
        public readonly List<ImportEntry> Unsupported = new List<ImportEntry>();
        public readonly List<BrowserEntry> BrowserItems = new List<BrowserEntry>();
        /// <summary>本次从本地路径成功整理（且已通过 SHA-256 校验）的项，供确认后安全移入回收站。</summary>
        public readonly List<OrganizeItem> LocalOrganized = new List<OrganizeItem>();

        public bool HasAnyChange { get { return Imported.Count > 0; } }

        /// <summary>网页打不开、通常只能用微信扫码（小程序）开票的链接。</summary>
        public List<string> WeChatOnlyUrls
        {
            get
            {
                return Unsupported.Where(e => e.Url.Length > 0 && e.Detail.Contains(Downloader.NotFoundHint))
                                  .Select(e => e.Url).Distinct().ToList();
            }
        }
        /// <summary>无法自动下载/处理的 HTTP(S) 链接（不含只能微信扫码的 404 链接及已在 <see cref="BrowserItems"/> 中的项），供用户选择用内置浏览器人工操作并自动捕获导入。</summary>
        public List<BrowserEntry> ManualBrowserItems
        {
            get
            {
                var existing = new HashSet<string>(BrowserItems.Select(b => b.Url), StringComparer.OrdinalIgnoreCase);
                var wechat = new HashSet<string>(WeChatOnlyUrls, StringComparer.OrdinalIgnoreCase);
                var res = new List<BrowserEntry>();
                foreach (var e in Failed.Concat(Unsupported))
                {
                    if (string.IsNullOrWhiteSpace(e.Url)) continue;
                    if (!e.Url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                        !e.Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) continue;
                    if (wechat.Contains(e.Url) || !existing.Add(e.Url)) continue;
                    res.Add(new BrowserEntry { Source = e.Source, Url = e.Url, Reason = e.Detail, DownloadOnly = true });
                }
                return res;
            }
        }
        public bool HasIssues { get { return Blocked.Count > 0 || Failed.Count > 0 || Unsupported.Count > 0; } }

        public string FormatStatusLine(int recycledCount = 0)
        {
            var parts = new List<string>();
            if (Imported.Count > 0) parts.Add("已导入 " + Imported.Count + " 张");
            if (recycledCount > 0) parts.Add("原文件移入回收站 " + recycledCount + " 个");
            if (Blocked.Count > 0) parts.Add("门禁拦截 " + Blocked.Count + " 项");
            if (BrowserItems.Count > 0)
            {
                bool allDl = BrowserItems.All(b => b.DownloadOnly);
                parts.Add((allDl ? "需内置浏览器获取 " : "需内置浏览器开票 ") + BrowserItems.Count + " 项");
            }
            if (Skipped.Count > 0) parts.Add("跳过 " + Skipped.Count + " 项");
            int bad = Failed.Count + Unsupported.Count;
            if (bad > 0) parts.Add("失败/不支持 " + bad + " 项");
            return parts.Count > 0 ? "导入完成：" + string.Join("，", parts) : "未导入任何发票";
        }

        public string FormatReport(int recycledCount = 0)
        {
            var sb = new StringBuilder();
            sb.AppendLine(FormatStatusLine(recycledCount));
            AppendSection(sb, "已导入到发票库", Imported, e => ShortSource(e.Source) + (e.Invoice != null && e.Invoice.Ok ? "（" + e.Invoice.Amount.ToString("F2", System.Globalization.CultureInfo.InvariantCulture) + " 元）" : "") + (e.Detail.Length > 0 ? " — " + e.Detail : ""));
            AppendSection(sb, "门禁拦截", Blocked, e => ShortSource(e.Source) + " — " + e.Detail);
            string browserTitle = BrowserItems.Count > 0 && BrowserItems.All(b => b.DownloadOnly) ? "需在内置浏览器获取发票" : "需在内置浏览器开票";
            AppendSection(sb, browserTitle, BrowserItems, e => ShortSource(e.Source) + (e.Reason.Length > 0 ? " — " + e.Reason : ""));
            AppendSection(sb, "已跳过", Skipped, e => ShortSource(e.Source) + " — " + e.Detail);
            AppendSection(sb, "失败", Failed, e => ShortSource(e.Source) + " — " + e.Detail);
            AppendSection(sb, "不支持", Unsupported, e => ShortSource(e.Source) + " — " + e.Detail);
            return sb.ToString().TrimEnd();
        }

        static void AppendSection<T>(StringBuilder sb, string title, IList<T> items, Func<T, string> format)
        {
            if (items.Count == 0) return;
            sb.AppendLine();
            sb.AppendLine(title + "（" + items.Count + "）：");
            const int maxShow = 10;
            for (int i = 0; i < Math.Min(maxShow, items.Count); i++)
                sb.AppendLine("  · " + format(items[i]));
            if (items.Count > maxShow)
                sb.AppendLine("  ……等共 " + items.Count + " 项");
        }

        static string ShortSource(string src)
        {
            if (string.IsNullOrEmpty(src)) return "（未知来源）";
            if (!src.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                !src.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    string name = Path.GetFileName(src);
                    if (!string.IsNullOrEmpty(name)) return name;
                }
                catch { }
            }
            return src.Length > 80 ? src.Substring(0, 77) + "…" : src;
        }
    }

    /// <summary>
    /// 主窗口统一导入协调器与安全回收逻辑（纯逻辑，不依赖 WinForms UI）：
    /// - 通过 <see cref="InputRouter"/> 路由输入；
    /// - OrganizePdf / ScanFolder 静默整理到发票库并写入 <see cref="InvoiceHistory"/>；
    /// - DownloadUrl 通过 <see cref="Downloader"/> 下载到暂存目录后整理并清理暂存；
    /// - IssueInBrowser 收集开票页链接交由界面打开 <see cref="IssueForm"/>（不自动提交）；
    /// - 仅对发票根目录以外且与归档目标 SHA-256 校验一致的原文件询问确认后再移入回收站。
    /// </summary>
    public class MainImporter : IDisposable
    {
        readonly Settings cfg;
        readonly InvoiceHistory history;
        readonly InputRouter router;
        readonly Downloader downloader;
        readonly Downloader.HttpFetcher ownedHttp;
        /// <summary>
        /// 所有图片 OCR 发票导入前的人工核对确认回调（由 UI 弹出 OcrConfirmForm）：
        /// 返回 true 表示用户已核对/纠偏并确认（以用户确认的 Invoice 字段为准写入 OcrCache）；
        /// 返回 false 表示用户取消/跳过该图片发票。
        /// </summary>
        public Func<Invoice, bool> ConfirmOcrInvoice;
        /// <summary>写入 OCR 确认结果时使用的缓存（默认 OcrCache.Default，测试可替换）。</summary>
        internal OcrCache OcrCacheStore = null;

        public MainImporter(Settings cfg,
                            InvoiceHistory history = null,
                            Func<Uri, CancellationToken, Task<FetchResult>> fetch = null,
                            Func<Uri, IDictionary<string, string>, Uri, CancellationToken, Task<FetchResult>> post = null)
        {
            if (cfg == null) throw new ArgumentNullException("cfg");
            this.cfg = cfg;
            this.history = history ?? InvoiceHistory.Default;
            if (fetch == null || post == null) ownedHttp = new Downloader.HttpFetcher();
            var f = fetch ?? ownedHttp.Fetch;
            var p = post ?? ownedHttp.Post;
            router = new InputRouter(this.history, f, p);
            downloader = new Downloader(f, p);
            router.BuyerNames = downloader.BuyerNames = () => this.cfg.Companies.Select(c => c.Key);
        }

        public void Dispose()
        {
            router.Dispose();
            downloader.Dispose();
            if (ownedHttp != null) ownedHttp.Dispose();
        }

        public async Task<ImportSummary> ImportFiles(IEnumerable<string> paths, CancellationToken ct = default(CancellationToken))
        {
            var items = await router.RouteFiles(paths, ct).ConfigureAwait(false);
            return await Dispatch(items, ct).ConfigureAwait(false);
        }

        public async Task<ImportSummary> ImportText(string text, CancellationToken ct = default(CancellationToken))
        {
            var items = await router.RouteText(text, ct).ConfigureAwait(false);
            return await Dispatch(items, ct).ConfigureAwait(false);
        }

        public async Task<ImportSummary> ImportImage(Bitmap image, string source = "图片", CancellationToken ct = default(CancellationToken))
        {
            var items = await router.RouteImage(image, source, ct).ConfigureAwait(false);
            return await Dispatch(items, ct).ConfigureAwait(false);
        }

        public async Task<ImportSummary> ImportClipboard(ClipboardInput input, CancellationToken ct = default(CancellationToken))
        {
            var items = await router.RouteClipboard(input, ct).ConfigureAwait(false);
            return await Dispatch(items, ct).ConfigureAwait(false);
        }

        public async Task<ImportSummary> Dispatch(IList<RouteItem> items, CancellationToken ct = default(CancellationToken))
        {
            var summary = new ImportSummary();
            if (items == null || items.Count == 0) return summary;

            string archiveDir = cfg.EffectiveArchiveDir;
            if (string.IsNullOrWhiteSpace(archiveDir))
            {
                summary.Failed.Add(new ImportEntry { Source = "发票库", Detail = "请先选择发票根目录。" });
                return summary;
            }

            var localInvoices = new List<Invoice>();
            var seenLocalPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var seenBrowserUrls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var item in items)
            {
                ct.ThrowIfCancellationRequested();
                switch (item.Kind)
                {
                    case RouteKind.OrganizePdf:
                        HandleOrganizePdf(item, summary, localInvoices, seenLocalPaths);
                        break;

                    case RouteKind.ScanFolder:
                        await HandleScanFolder(item, summary, localInvoices, seenLocalPaths, ct).ConfigureAwait(false);
                        break;

                    case RouteKind.DownloadUrl:
                        await HandleDownloadUrl(item, archiveDir, summary, seenBrowserUrls, ct).ConfigureAwait(false);
                        break;

                    case RouteKind.IssueInBrowser:
                        AddBrowserItem(summary, seenBrowserUrls, item.Source, item.Url, item.Reason, item.BrowserDownloadOnly);
                        break;

                    default:
                        summary.Unsupported.Add(new ImportEntry { Source = item.Source, Detail = item.Reason, Url = item.Url });
                        break;
                }
            }

            if (localInvoices.Count > 0)
            {
                var orgRes = Organizer.Organize(localInvoices, archiveDir, includeUnknown: false, history: history, historyNote: "导入");
                Organizer.WriteIndex(orgRes, DateTime.Now);
                foreach (var r in orgRes)
                {
                    if (r.Verified)
                    {
                        summary.Imported.Add(new ImportEntry { Source = r.Source, Target = r.Target, Invoice = r.Invoice, Detail = r.Status });
                        summary.LocalOrganized.Add(r);
                    }
                    else if (r.Blocked)
                    {
                        summary.Blocked.Add(new ImportEntry { Source = r.Source, Invoice = r.Invoice, Detail = r.Status });
                    }
                    else if (r.Status == "已在归档位置")
                    {
                        summary.Skipped.Add(new ImportEntry { Source = r.Source, Target = r.Target, Invoice = r.Invoice, Detail = r.Status });
                    }
                    else
                    {
                        summary.Failed.Add(new ImportEntry { Source = r.Source, Invoice = r.Invoice, Detail = r.Status });
                    }
                }
            }

            return summary;
        }

        void HandleOrganizePdf(RouteItem item, ImportSummary summary, List<Invoice> localInvoices, HashSet<string> seenLocalPaths)
        {
            if (item.Gate == GateState.Exported)
            {
                summary.Blocked.Add(new ImportEntry { Source = item.Source, Invoice = item.Invoice, Detail = FormatGateReason(item) });
                return;
            }
            string full = SafeFullPath(item.Path);
            if (full.Length == 0 || !seenLocalPaths.Add(full)) return;
            var inv = item.Invoice ?? InvoiceParser.Parse(item.Path);
            if (inv == null || !inv.Ok)
            {
                summary.Failed.Add(new ImportEntry { Source = item.Source, Invoice = inv, Detail = "不是可识别的发票：" + (inv != null ? inv.Error : "") });
                return;
            }
            if (!ConfirmImageOcr(inv, item.Source, summary)) return;
            string reject = InvoiceParser.ValidateForImport(inv, cfg.Companies);
            if (reject.Length > 0)
            {
                summary.Blocked.Add(new ImportEntry { Source = item.Source, Invoice = inv, Detail = reject });
                return;
            }
            localInvoices.Add(inv);
        }

        async Task HandleScanFolder(RouteItem item, ImportSummary summary, List<Invoice> localInvoices, HashSet<string> seenLocalPaths, CancellationToken ct)
        {
            var pdfs = MainForm.EnumeratePdfs(item.Path, true)
                .Where(f => !cfg.IsManagedOutput(f, item.Path))
                .ToList();
            if (pdfs.Count == 0)
            {
                summary.Skipped.Add(new ImportEntry { Source = item.Source, Detail = "文件夹中没有可导入的发票文件（PDF/XML/OFD）" });
                return;
            }
            // 与单个文件走同一套解析和历史门禁
            foreach (var r in await router.RouteFiles(pdfs, ct).ConfigureAwait(false))
            {
                if (r.Kind == RouteKind.OrganizePdf) HandleOrganizePdf(r, summary, localInvoices, seenLocalPaths);
                else summary.Failed.Add(new ImportEntry { Source = r.Source, Invoice = r.Invoice, Detail = r.Reason });
            }
        }

        async Task HandleDownloadUrl(RouteItem item, string archiveDir, ImportSummary summary, HashSet<string> seenBrowserUrls, CancellationToken ct)
        {
            if (item.Gate == GateState.Exported)
            {
                summary.Blocked.Add(new ImportEntry { Source = item.Source, Invoice = item.Invoice, Detail = FormatGateReason(item) });
                return;
            }
            string url = !string.IsNullOrWhiteSpace(item.Url) ? item.Url : item.Source;
            string tempDir = Path.Combine(cfg.StagingOrTemp("PiaoMate_drop"), Guid.NewGuid().ToString("N"));
            try
            {
                var outcome = (item.ResolvedFiles != null && item.ResolvedFiles.Count > 0)
                    ? await downloader.FromUrls(item.ResolvedFiles, url, tempDir, ct).ConfigureAwait(false)
                    : await downloader.FromText(url, tempDir, ct).ConfigureAwait(false);
                if (outcome.Pdfs.Count > 0)
                {
                    // 下载页/开票平台链接在路由阶段拿不到 PDF，下载后在这里补做历史门禁与合规校验
                    var invs = new List<Invoice>();
                    foreach (var dlInv in outcome.Pdfs.Select(InvoiceParser.Parse))
                    {
                        if (BlockedByHistory(item.Source, dlInv, summary)) continue;
                        if (!ConfirmImageOcr(dlInv, item.Source, summary)) continue;
                        string reject = InvoiceParser.ValidateForImport(dlInv, cfg.Companies);
                        if (reject.Length > 0)
                        {
                            summary.Blocked.Add(new ImportEntry { Source = item.Source, Invoice = dlInv, Detail = reject });
                            continue;
                        }
                        invs.Add(dlInv);
                    }
                    var orgRes = Organizer.Organize(invs, archiveDir, includeUnknown: true, history: history, historyNote: "下载");
                    Organizer.WriteIndex(orgRes, DateTime.Now);
                    foreach (var r in orgRes)
                    {
                        if (r.Verified)
                            summary.Imported.Add(new ImportEntry { Source = item.Source, Target = r.Target, Invoice = r.Invoice, Detail = r.Status });
                        else if (r.Blocked)
                            summary.Blocked.Add(new ImportEntry { Source = item.Source, Invoice = r.Invoice, Detail = r.Status });
                        else
                            summary.Failed.Add(new ImportEntry { Source = item.Source, Invoice = r.Invoice, Detail = r.Status });
                    }
                }
                else if ((outcome.NeedsBrowser || item.ResolvedNeedsBrowser) && !string.IsNullOrWhiteSpace(outcome.OpenUrl))
                {
                    AddBrowserItem(summary, seenBrowserUrls, item.Source, outcome.OpenUrl, outcome.Message, outcome.BrowserDownloadOnly || item.BrowserDownloadOnly);
                }
                else
                {
                    summary.Failed.Add(new ImportEntry
                    {
                        Source = item.Source,
                        Url = url,
                        Detail = !string.IsNullOrWhiteSpace(outcome.Message) ? outcome.Message : "未能下载发票 PDF"
                    });
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                summary.Failed.Add(new ImportEntry { Source = item.Source, Url = url, Detail = "下载失败：" + ex.Message });
            }
            finally
            {
                try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
            }
        }

        /// <summary>所有图片 OCR 发票均弹窗让用户核对纠偏；确认后以用户结果为准写入 OcrCache。</summary>
        bool ConfirmImageOcr(Invoice inv, string source, ImportSummary summary)
        {
            if (inv == null || ConfirmOcrInvoice == null) return true;
            if (!ImageInvoiceParser.IsImagePath(inv.Path) && !ImageInvoiceParser.IsImagePath(inv.FileName)) return true;
            if (!ConfirmOcrInvoice(inv))
            {
                summary.Skipped.Add(new ImportEntry { Source = source, Invoice = inv, Detail = "已取消导入该图片发票" });
                return false;
            }
            var cache = OcrCacheStore ?? OcrCache.Default;
            if (cache != null && !string.IsNullOrEmpty(inv.Path) && File.Exists(inv.Path))
            {
                try { cache.Put(Organizer.Hash(inv.Path), inv); }
                catch { }
            }
            return true;
        }

        bool BlockedByHistory(string source, Invoice inv, ImportSummary summary)
        {
            string hash = Organizer.Hash(inv.Path);
            var exp = history.FindExport(inv, hash);
            if (exp == null) return false;
            var item = new RouteItem { Invoice = inv, ExportRecord = exp, Gate = GateState.Exported };
            summary.Blocked.Add(new ImportEntry { Source = source, Invoice = inv, Detail = FormatGateReason(item) });
            return true;
        }

        static void AddBrowserItem(ImportSummary summary, HashSet<string> seenBrowserUrls, string source, string url, string reason, bool downloadOnly = false)
        {
            string u = !string.IsNullOrWhiteSpace(url) ? url : source;
            if (string.IsNullOrWhiteSpace(u) || !seenBrowserUrls.Add(u)) return;
            summary.BrowserItems.Add(new BrowserEntry { Source = source, Url = u, Reason = reason ?? "", DownloadOnly = downloadOnly });
        }

        public static string FormatGateReason(RouteItem item)
        {
            if (item == null) return "";
            if (item.Gate == GateState.Exported)
            {
                if (item.ExportRecord != null)
                {
                    string note = string.IsNullOrWhiteSpace(item.ExportRecord.Note) ? "" : "（" + item.ExportRecord.Note + "）";
                    return "拦截：已于 " + item.ExportRecord.Time.ToString("yyyy-MM-dd") + " 导出过" + note;
                }
                return "拦截：该发票已有导出记录";
            }
            if (item.Gate == GateState.Imported)
            {
                if (item.ImportRecord != null)
                {
                    string note = string.IsNullOrWhiteSpace(item.ImportRecord.Note) ? "" : "（" + item.ImportRecord.Note + "）";
                    return "拦截：已于 " + item.ImportRecord.Time.ToString("yyyy-MM-dd") + " 导入过" + note;
                }
                return "拦截：该发票已有导入记录";
            }
            return "";
        }

        /// <summary>
        /// 筛选允许移入回收站的已导入源文件：
        /// 1. 位于发票根目录以外（!Settings.IsSameOrUnder），或位于导出目录（exportDir）之内；
        /// 2. 已归档且 Verified=true、尚未删除、源文件与目标文件均存在且不是同一路径；
        /// 3. 源文件与归档目标的 SHA-256 校验完全一致。
        /// </summary>
        public static List<OrganizeItem> SelectRecyclableSources(IEnumerable<OrganizeItem> items, string rootDir, string exportDir = null)
        {
            var result = new List<OrganizeItem>();
            if (items == null || string.IsNullOrWhiteSpace(rootDir)) return result;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var it in items)
            {
                if (it == null || !it.Verified || it.SourceDeleted) continue;
                if (string.IsNullOrWhiteSpace(it.Source) || string.IsNullOrWhiteSpace(it.Target)) continue;
                bool inExport = !string.IsNullOrWhiteSpace(exportDir) && Settings.IsSameOrUnder(it.Source, exportDir);
                if (Settings.IsSameOrUnder(it.Source, rootDir) && !inExport) continue;
                string srcFull = SafeFullPath(it.Source);
                string dstFull = SafeFullPath(it.Target);
                if (srcFull.Length == 0 || dstFull.Length == 0) continue;
                if (string.Equals(srcFull, dstFull, StringComparison.OrdinalIgnoreCase)) continue;
                if (!seen.Add(srcFull)) continue;
                try
                {
                    if (!File.Exists(it.Source) || !File.Exists(it.Target)) continue;
                    if (Organizer.Hash(it.Source) != Organizer.Hash(it.Target)) continue;
                }
                catch { continue; }
                result.Add(it);
            }
            return result;
        }

        /// <summary>
        /// 对满足条件的已导入源文件询问用户确认，用户同意后调用删除委托（默认 <see cref="Organizer.RecycleBin"/>）移入回收站。
        /// 绝不调用清空回收站。返回实际移入回收站的文件数量。
        /// </summary>
        public static int RecycleVerifiedSources(
            IEnumerable<OrganizeItem> items,
            string rootDir,
            Func<IReadOnlyList<OrganizeItem>, bool> confirm,
            Action<string> delete = null,
            string exportDir = null)
        {
            var candidates = SelectRecyclableSources(items, rootDir, exportDir);
            if (candidates.Count == 0) return 0;
            if (confirm == null || !confirm(candidates)) return 0;
            return Organizer.DeleteSources(candidates, delete ?? Organizer.RecycleBin);
        }

        static string SafeFullPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return "";
            try { return Path.GetFullPath(path); }
            catch { return ""; }
        }
    }
}
