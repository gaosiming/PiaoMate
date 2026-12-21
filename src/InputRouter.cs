using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace PiaoMate
{
    public enum RouteKind
    {
        /// <summary>本地发票 PDF，直接整理。</summary>
        OrganizePdf,
        /// <summary>发票链接（或二维码内的下载地址），交给 <see cref="Downloader"/>。</summary>
        DownloadUrl,
        /// <summary>开票申请页等需要在内置浏览器中交互的网页。</summary>
        IssueInBrowser,
        /// <summary>文件夹。</summary>
        ScanFolder,
        /// <summary>无法处理，原因见 <see cref="RouteItem.Reason"/>。</summary>
        Unsupported
    }

    /// <summary>历史门禁状态；既导入过又导出过时为 Exported。</summary>
    public enum GateState { None, Imported, Exported }

    public class RouteItem
    {
        public RouteKind Kind;
        /// <summary>来源说明：路径、网址、原始文字或图片名称。</summary>
        public string Source = "";
        /// <summary>本地文件或文件夹路径（二维码图片文件也记在这里）。</summary>
        public string Path = "";
        public string Url = "";
        public string Reason = "";
        /// <summary>在内置浏览器中打开时仅用于输入验证码或获取已开具发票（无需选择开票抬头、不自动填表）。</summary>
        public bool BrowserDownloadOnly;
        /// <summary>路由阶段已向开票平台解析出的发票下载地址（供 <see cref="MainImporter"/> 复用，避免重复请求平台接口）。</summary>
        public List<Uri> ResolvedFiles;
        /// <summary>当复用 <see cref="ResolvedFiles"/> 下载失败时，是否仍可退回内置浏览器继续。</summary>
        public bool ResolvedNeedsBrowser;
        /// <summary>解析出的发票：本地 PDF，或路由时已取到内容的 PDF 直链（此时 Invoice.Path 为空）。其余为 null。</summary>
        public Invoice Invoice;
        public GateState Gate;
        public HistoryRecord ImportRecord, ExportRecord;
    }

    /// <summary>剪贴板内容（纯数据，由界面层读取后传入）。图片由调用方负责释放。</summary>
    public class ClipboardInput
    {
        public string Text;
        public Bitmap Image;
        public IList<string> Files;
    }

    /// <summary>
    /// 输入路由：判断文件、文字、图片、剪贴板内容分别应如何处理。只做分类和历史门禁查询，不整理、不保存文件。
    /// 网页分类规则与 <see cref="Downloader"/> 一致，网络访问可注入以便离线测试。
    /// 解析 PDF 与识别二维码是同步操作，界面层应在后台线程调用。
    /// </summary>
    public class InputRouter : IDisposable
    {
        const int MaxHtmlBytes = 4 * 1024 * 1024;
        static readonly Regex LocalPathRe = new Regex(@"^([A-Za-z]:[\\/]|\\\\|file:)", RegexOptions.IgnoreCase);

        readonly InvoiceHistory history;
        readonly Func<Uri, CancellationToken, Task<FetchResult>> fetch;
        readonly Func<Uri, IDictionary<string, string>, Uri, CancellationToken, Task<FetchResult>> post;
        readonly Downloader.HttpFetcher ownedHttp;

        /// <summary>候选购买方抬头（配置的公司），开票平台要求验证抬头时使用；应与下载器的设置一致。</summary>
        public Func<IEnumerable<string>> BuyerNames;

        public InputRouter(InvoiceHistory history = null,
                           Func<Uri, CancellationToken, Task<FetchResult>> fetch = null,
                           Func<Uri, IDictionary<string, string>, Uri, CancellationToken, Task<FetchResult>> post = null)
        {
            this.history = history ?? InvoiceHistory.Default;
            if (fetch == null || post == null) ownedHttp = new Downloader.HttpFetcher();
            this.fetch = fetch ?? ownedHttp.Fetch;
            this.post = post ?? ownedHttp.Post;
        }

        public void Dispose()
        {
            if (ownedHttp != null) ownedHttp.Dispose();
        }

        public async Task<List<RouteItem>> RouteFiles(IEnumerable<string> paths, CancellationToken ct = default(CancellationToken))
        {
            history.ReloadIfChanged();
            var res = new List<RouteItem>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in paths ?? Enumerable.Empty<string>())
                if (!string.IsNullOrWhiteSpace(p) && seen.Add(p)) await RoutePath(p, res, ct).ConfigureAwait(false);
            return res;
        }

        /// <summary>逐行处理：本地绝对路径、一个或多个网址、其他内容。</summary>
        public async Task<List<RouteItem>> RouteText(string text, CancellationToken ct = default(CancellationToken))
        {
            history.ReloadIfChanged();
            var res = new List<RouteItem>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var raw in (text ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                ct.ThrowIfCancellationRequested();
                string line = raw.Trim();
                if (line.Length == 0) continue;
                // 资源管理器「复制文件地址」带引号
                string path = line.Trim('"').Trim();
                if (LocalPathRe.IsMatch(path))
                {
                    Uri file;
                    if (path.StartsWith("file:", StringComparison.OrdinalIgnoreCase) && Uri.TryCreate(path, UriKind.Absolute, out file)) path = file.LocalPath;
                    if (seenPaths.Add(path)) await RoutePath(path, res, ct).ConfigureAwait(false);
                    continue;
                }
                var urls = Downloader.ExtractUrls(line);
                if (urls.Count == 0)
                {
                    if (seen.Add(line)) res.Add(Unsupported(line, Downloader.DescribeVerifyQr(line) ?? "内容不是网址或本地路径"));
                    continue;
                }
                foreach (var u in urls)
                    if (seen.Add(u)) res.Add(await RouteUrl(u, ct).ConfigureAwait(false));
            }
            return res;
        }

        public async Task<List<RouteItem>> RouteImage(Bitmap image, string source = "图片", CancellationToken ct = default(CancellationToken))
        {
            history.ReloadIfChanged();
            var codes = QrDecoder.Decode(image);
            if (codes.Count == 0) return new List<RouteItem> { Unsupported(source, "图片中未识别到二维码") };
            return await RouteCodes(codes, source, ct).ConfigureAwait(false);
        }

        /// <summary>优先级与下载窗口一致：文件 &gt; 图片 &gt; 文字；图片无二维码而文字含网址时改用文字。</summary>
        public async Task<List<RouteItem>> RouteClipboard(ClipboardInput input, CancellationToken ct = default(CancellationToken))
        {
            if (input != null)
            {
                if (input.Files != null && input.Files.Count > 0) return await RouteFiles(input.Files, ct).ConfigureAwait(false);
                bool hasText = !string.IsNullOrWhiteSpace(input.Text);
                if (input.Image != null && !(hasText && Downloader.ExtractUrls(input.Text).Count > 0 && QrDecoder.Decode(input.Image).Count == 0))
                    return await RouteImage(input.Image, "剪贴板图片", ct).ConfigureAwait(false);
                if (hasText) return await RouteText(input.Text, ct).ConfigureAwait(false);
            }
            return new List<RouteItem> { Unsupported("剪贴板", "剪贴板中没有图片、链接或文件") };
        }

        static RouteItem Unsupported(string source, string reason)
        {
            return new RouteItem { Kind = RouteKind.Unsupported, Source = source, Reason = reason };
        }

        async Task RoutePath(string path, List<RouteItem> res, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (Directory.Exists(path)) { res.Add(new RouteItem { Kind = RouteKind.ScanFolder, Source = path, Path = path }); return; }
            RouteItem item;
            if (!File.Exists(path)) item = Unsupported(path, "文件或文件夹不存在");
            else if (XmlInvoiceParser.IsInvoicePath(path)) item = RoutePdf(path);
            else
            {
                List<string> codes = null;
                try { using (var img = Image.FromFile(path)) using (var bmp = new Bitmap(img)) codes = QrDecoder.Decode(bmp); }
                // 非图片文件时 GDI+ 抛 OutOfMemoryException
                catch (Exception ex) when (ex is OutOfMemoryException || ex is ArgumentException || ex is IOException || ex is UnauthorizedAccessException || ex is System.Runtime.InteropServices.ExternalException) { }
                if (codes == null) item = Unsupported(path, "不是可识别的图片或 PDF/XML/OFD 文件");
                else
                {
                    bool hasUrlQr = codes.Any(c => Downloader.ExtractUrls(c).Count > 0);
                    if (hasUrlQr)
                    {
                        foreach (var r in await RouteCodes(codes, path, ct).ConfigureAwait(false)) { r.Path = path; res.Add(r); }
                        return;
                    }
                    // 无网址二维码时，若为常见图片格式，尝试通过 Windows 离线 OCR 识别为图片发票直接归档
                    if (ImageInvoiceParser.IsImagePath(path))
                    {
                        var imgItem = RoutePdf(path);
                        if (imgItem.Kind == RouteKind.OrganizePdf) item = imgItem;
                        else if (codes.Count > 0)
                        {
                            foreach (var r in await RouteCodes(codes, path, ct).ConfigureAwait(false)) { r.Path = path; res.Add(r); }
                            return;
                        }
                        else item = Unsupported(path, "图片中未识别到二维码，也未识别为有效发票（" + imgItem.Reason + "）");
                    }
                    else if (codes.Count == 0) item = Unsupported(path, "图片中未识别到二维码");
                    else
                    {
                        foreach (var r in await RouteCodes(codes, path, ct).ConfigureAwait(false)) { r.Path = path; res.Add(r); }
                        return;
                    }
                }
            }
            item.Path = path;
            res.Add(item);
        }

        RouteItem RoutePdf(string path)
        {
            var inv = InvoiceParser.Parse(path);
            if (!inv.Ok) { var bad = Unsupported(path, "不是可识别的发票：" + inv.Error); bad.Invoice = inv; return bad; }
            string hash;
            try { hash = Organizer.Hash(path); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return Unsupported(path, "无法读取文件：" + ex.Message); }
            var item = new RouteItem { Kind = RouteKind.OrganizePdf, Source = path };
            Gate(item, inv, hash);
            return item;
        }

        void Gate(RouteItem item, Invoice inv, string hash)
        {
            item.Invoice = inv;
            item.ExportRecord = history.FindExport(inv, hash);
            item.ImportRecord = history.FindImport(inv, hash);
            item.Gate = item.ExportRecord != null ? GateState.Exported : item.ImportRecord != null ? GateState.Imported : GateState.None;
        }

        /// <summary>二维码内容只按网址处理，绝不当作本地路径访问。</summary>
        async Task<List<RouteItem>> RouteCodes(List<string> codes, string source, CancellationToken ct)
        {
            var res = new List<RouteItem>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var code in codes)
            {
                var urls = Downloader.ExtractUrls(code);
                if (urls.Count == 0) res.Add(Unsupported(source, Downloader.DescribeVerifyQr(code) ?? "二维码内容不是网址"));
                foreach (var u in urls)
                {
                    if (!seen.Add(u)) continue;
                    var item = await RouteUrl(u, ct).ConfigureAwait(false);
                    item.Source = source;
                    res.Add(item);
                }
            }
            return res;
        }

        async Task<RouteItem> RouteUrl(string url, CancellationToken ct)
        {
            Uri uri;
            RouteItem item = Uri.TryCreate(url, UriKind.Absolute, out uri)
                ? await Classify(uri, 0, new HashSet<string>(), ct).ConfigureAwait(false)
                : Unsupported(url, "网址格式无效");
            item.Source = url;
            // 图片链接中的开票页保留二维码内的地址，供浏览器直接打开
            if (item.Url.Length == 0) item.Url = url;
            return item;
        }

        async Task<RouteItem> Classify(Uri uri, int depth, HashSet<string> visited, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return Unsupported("", "只支持 http/https 网址");
            if (depth > Downloader.MaxDepth || visited.Count >= Downloader.MaxFetches || !visited.Add(uri.AbsoluteUri))
                return Unsupported("", "链接跳转层数过多或循环跳转");
            FetchResult r;
            try { r = await fetch(uri, ct).ConfigureAwait(false); }
            // 请求超时也表现为 OperationCanceledException，只有调用方取消时才向外抛
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                string err = Message(ex);
                if (Downloader.IsBrowserChallengeError(err))
                {
                    bool taxDelivery = Downloader.IsTaxBureauDeliveryUrl(uri);
                    return new RouteItem
                    {
                        Kind = RouteKind.IssueInBrowser,
                        BrowserDownloadOnly = taxDelivery,
                        Reason = taxDelivery
                            ? "电子税务局数电发票交付页需在内置浏览器中打开以通过安全校验，下载后自动整理归档"
                            : "网站启用了浏览器安全校验（412），需在内置浏览器中打开获取发票"
                    };
                }
                return Unsupported("", "访问失败：" + err + (Downloader.IsNotFound(err) ? "。" + Downloader.NotFoundHint : ""));
            }
            if (r == null || r.Body == null) return Unsupported("", "访问失败：没有返回内容");
            Uri baseUri = r.FinalUri ?? uri;

            string invoiceExt = Downloader.DetectInvoiceExt(r, baseUri);
            if (invoiceExt != null)
            {
                var invItem = new RouteItem { Kind = RouteKind.DownloadUrl };
                string hash;
                using (var sha = SHA256.Create()) hash = BitConverter.ToString(sha.ComputeHash(r.Body));
                string fn = !string.IsNullOrEmpty(r.FileName) ? r.FileName : ("download" + invoiceExt);
                Gate(invItem, InvoiceParser.Parse(r.Body, fn), hash);
                return invItem;
            }
            if (Downloader.IsImage(r)) return await ClassifyImage(r.Body, depth, visited, ct).ConfigureAwait(false);

            string type = (r.ContentType ?? "").ToLowerInvariant();
            if (!type.Contains("html") && (Downloader.IsOfd(baseUri.AbsoluteUri) || Regex.IsMatch(type, "ofd|xml")))
                return Unsupported("", "链接内容不是可识别的数电发票（OFD/XML）");
            if (r.Body.Length > MaxHtmlBytes) return Unsupported("", "链接内容过大且不是支持的发票格式");

            var site = SiteAdapter.Find(baseUri);
            if (site != null)
            {
                SiteResult sr;
                try { sr = await site.Resolve(baseUri, new SiteContext { Post = post, Ct = ct, BuyerNames = SiteContext.Names(BuyerNames) }).ConfigureAwait(false); }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    return new RouteItem { Kind = RouteKind.IssueInBrowser, Reason = "【" + site.Name + "】解析开票平台数据失败：" + Message(ex) };
                }
                // 部分平台给出下载地址的同时也标记 NeedsBrowser（下载失败时的退路），有地址就先下载
                if (sr.Files.Count > 0)
                    return new RouteItem
                    {
                        Kind = RouteKind.DownloadUrl,
                        ResolvedFiles = sr.Files.ToList(),
                        ResolvedNeedsBrowser = sr.NeedsBrowser,
                        BrowserDownloadOnly = sr.DownloadOnly
                    };
                string reason = "【" + site.Name + "】" + (sr.Message.Length > 0 ? sr.Message : "未取得 PDF 地址");
                return sr.NeedsBrowser
                    ? new RouteItem { Kind = RouteKind.IssueInBrowser, BrowserDownloadOnly = sr.DownloadOnly, Reason = reason }
                    : Unsupported("", reason);
            }

            var candidates = Downloader.ExtractCandidates(Downloader.DecodeText(r.Body, r.ContentType), baseUri)
                .Where(c => c.AbsoluteUri != uri.AbsoluteUri && c.AbsoluteUri != baseUri.AbsoluteUri).ToList();
            if (candidates.Any(Downloader.LooksLikeDownload)) return new RouteItem { Kind = RouteKind.DownloadUrl };
            // 其余是页面跳转（meta refresh、location.href 等），跟过去才知道是下载页还是开票页
            RouteItem browser = null;
            foreach (var next in candidates)
            {
                var target = await Classify(next, depth + 1, visited, ct).ConfigureAwait(false);
                if (target.Kind == RouteKind.DownloadUrl) return target;
                if (target.Kind == RouteKind.IssueInBrowser && browser == null) browser = target;
            }
            // 浏览器从原网址打开即可，跳转由它自己完成
            if (browser != null) { browser.Url = ""; return browser; }
            if (Downloader.IsTaxBureauDeliveryUrl(baseUri) || Downloader.IsTaxBureauDeliveryUrl(uri))
                return new RouteItem
                {
                    Kind = RouteKind.IssueInBrowser,
                    BrowserDownloadOnly = true,
                    Reason = "电子税务局数电发票交付页需在内置浏览器中打开，下载后自动整理归档"
                };
            return new RouteItem { Kind = RouteKind.IssueInBrowser, Reason = "网页中没有发票下载地址，可能是开票申请页" };
        }

        /// <summary>链接指向二维码图片：按其中的网址继续判断，优先取可下载的，其次取需要浏览器的。</summary>
        async Task<RouteItem> ClassifyImage(byte[] body, int depth, HashSet<string> visited, CancellationToken ct)
        {
            List<string> codes;
            try { using (var ms = new MemoryStream(body)) using (var bmp = new Bitmap(ms)) codes = QrDecoder.Decode(bmp); }
            catch (Exception ex) when (ex is ArgumentException || ex is System.Runtime.InteropServices.ExternalException) { codes = new List<string>(); }
            if (codes.Count == 0) return Unsupported("", "链接是图片，但其中未识别到二维码");
            var results = new List<RouteItem>();
            foreach (var code in codes)
            {
                var urls = Downloader.ExtractUrls(code);
                if (urls.Count == 0) results.Add(Unsupported("", Downloader.DescribeVerifyQr(code) ?? "二维码内容不是网址"));
                foreach (var u in urls)
                {
                    Uri next;
                    if (!Uri.TryCreate(u, UriKind.Absolute, out next)) continue;
                    var item = await Classify(next, depth + 1, visited, ct).ConfigureAwait(false);
                    if (item.Kind == RouteKind.IssueInBrowser && item.Url.Length == 0) item.Url = u;
                    results.Add(item);
                }
            }
            var best = results.FirstOrDefault(x => x.Kind == RouteKind.DownloadUrl)
                       ?? results.FirstOrDefault(x => x.Kind == RouteKind.IssueInBrowser)
                       ?? results.FirstOrDefault()
                       ?? Unsupported("", "二维码内容不是网址");
            // 下载时仍交给下载器处理原始链接
            if (best.Kind != RouteKind.IssueInBrowser) best.Url = "";
            return best;
        }

        static string Message(Exception ex)
        {
            while (ex.InnerException != null) ex = ex.InnerException;
            return ex.Message;
        }
    }
}
