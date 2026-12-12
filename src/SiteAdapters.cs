using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace PiaoMate
{
    /// <summary>适配器可用的网络能力（与下载器共用 Cookie）。</summary>
    public class SiteContext
    {
        public Func<Uri, IDictionary<string, string>, Uri, CancellationToken, Task<FetchResult>> Post;
        public CancellationToken Ct;
        /// <summary>候选购买方抬头（来自配置的公司），供平台要求“验证发票抬头”后才给出发票时使用。</summary>
        public IList<string> BuyerNames = new List<string>();

        /// <summary>取当前的候选抬头（调用方提供的委托可能为空或抛错）。</summary>
        public static IList<string> Names(Func<IEnumerable<string>> source)
        {
            try { return source == null ? new List<string>() : (source() ?? Enumerable.Empty<string>()).ToList(); }
            catch { return new List<string>(); }
        }
        /// <summary>表单中含此键时，以其值作为原始 JSON 请求体发送（而不是表单编码）。</summary>
        public const string RawBodyKey = "\0raw";
    }

    public class SiteResult
    {
        /// <summary>要下载的发票 PDF 地址。</summary>
        public readonly List<Uri> Files = new List<Uri>();
        /// <summary>未拿到 PDF 时的说明。</summary>
        public string Message = "";
        /// <summary>需要在浏览器中继续操作（输入验证码、填写开票信息等）。</summary>
        public bool NeedsBrowser;
        /// <summary>平台已给出明确结论（如开票失败、正在开具），在浏览器中打开也无济于事，不再引导用户去浏览器。</summary>
        public bool Final;
    }

    /// <summary>
    /// 开票平台适配器：识别某家平台的发票页面网址，调用其接口直接取得 PDF 地址。
    /// 新增平台：继承本类并加入 <see cref="All"/>。
    /// </summary>
    public abstract class SiteAdapter
    {
        public abstract string Name { get; }
        /// <summary>是否为本平台的发票页面（参数为跟随跳转后的最终网址）。</summary>
        public abstract bool CanHandle(Uri page);
        public abstract Task<SiteResult> Resolve(Uri page, SiteContext ctx);

        public static readonly List<SiteAdapter> All = new List<SiteAdapter> { new NuonuoAdapter(), new BaiwangAdapter() };

        public static SiteAdapter Find(Uri page) { return All.FirstOrDefault(a => a.CanHandle(page)); }

        // ---------- 工具 ----------
        /// <summary>校验主机名是否等于指定域名或其子域名（避免后缀绕过，如 evilnuonuo.com）。</summary>
        public static bool HostMatches(string host, string domain)
        {
            if (string.IsNullOrEmpty(host) || string.IsNullOrEmpty(domain)) return false;
            return host.Equals(domain, StringComparison.OrdinalIgnoreCase) ||
                   host.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase);
        }

        public static Dictionary<string, string> Query(Uri u)
        {
            return u == null ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) : ParseQuery(u.Query);
        }

        public static Dictionary<string, string> ParseQuery(string query)
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrEmpty(query)) return d;
            foreach (var part in query.TrimStart('?').Split('&'))
            {
                if (part.Length == 0) continue;
                int i = part.IndexOf('=');
                string k = i < 0 ? part : part.Substring(0, i), v = i < 0 ? "" : part.Substring(i + 1);
                try { d[Uri.UnescapeDataString(k.Replace('+', ' '))] = Uri.UnescapeDataString(v.Replace('+', ' ')); } catch { }
            }
            return d;
        }

        public static object ParseJson(byte[] body)
        {
            string s = Encoding.UTF8.GetString(body).TrimStart('﻿');
            return new System.Web.Script.Serialization.JavaScriptSerializer { MaxJsonLength = int.MaxValue }.DeserializeObject(s);
        }

        /// <summary>按 a.b.c 路径取 JSON 中的值。</summary>
        public static object Get(object json, string path)
        {
            object cur = json;
            foreach (var k in path.Split('.'))
            {
                var d = cur as IDictionary<string, object>;
                if (d == null || !d.TryGetValue(k, out cur)) return null;
            }
            return cur;
        }

        public static string Str(object json, string path)
        {
            var v = Get(json, path);
            return v == null ? "" : Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture);
        }

        static readonly Regex PdfUrl = new Regex(@"^https?://[^\s?#]+\.pdf([?#].*)?$", RegexOptions.IgnoreCase);

        /// <summary>递归收集 JSON 中所有指向 .pdf 的地址（兜底，兼容一单多票等结构）。</summary>
        public static List<string> FindPdfUrls(object json)
        {
            var res = new List<string>();
            Action<object> walk = null;
            walk = o =>
            {
                var d = o as IDictionary<string, object>;
                if (d != null) { foreach (var v in d.Values) walk(v); return; }
                var s = o as string;
                if (s != null) { if (PdfUrl.IsMatch(s) && !res.Contains(s)) res.Add(s); return; }
                var e = o as IEnumerable;
                if (e != null) foreach (var v in e) walk(v);
            };
            walk(json);
            return res;
        }
    }

    /// <summary>
    /// 诺诺网（nnfp.jss.com.cn）。两类页面：
    /// 1. 发票查看页：短链 → /scan-invoice/printQrcode?paramList=销方税号!!!单号!false，
    ///    POST /scan2/getIvcDetailShow.do 取得发票信息，其中 data.invoiceSimpleVo.url 为 PDF 地址。
    /// 2. 订单扫码开票页：/invoice/scan/k.do?s=… → /scan-invoice/?paramList=QY_ORDER!!!!!!!…（首段为开票模式），
    ///    按模式 POST 对应的 /scan2/…/index.do 查询订单状态：未开票（MAKE_INVOICE_VIEW）需在浏览器中填写抬头提交；
    ///    已开具的按 data.list[] 中的 invoiceId/saleTaxNum/buyerName 调 /scan2/validateForGetIvcDetail.do 取发票；
    ///    要求验证抬头（VALID_BUYER_NAME_VIEW）时依次用配置的公司抬头尝试；开票失败/开具中直接给出平台说明。
    ///    本适配器只查询，不代替用户提交开票申请。
    /// </summary>
    public class NuonuoAdapter : SiteAdapter
    {
        public override string Name { get { return "诺诺网"; } }

        /// <summary>订单开票模式 → 查询订单状态的接口（取自诺诺扫码页前端）。</summary>
        static readonly Dictionary<string, string> OrderApis = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "QY_ORDER", "/scan2/QY/offline/index.do" },
            { "QY_API", "/scan2/QY/api/index.do" },
            { "ISV_MULTI_API", "/scan2/ISV/multi/index.do" },
            { "ISV_SIMPLE_API", "/scan2/ISV/one/index.do" },
            { "IG_PAY_API", "/scan2/integrationPay/index.do" },
            { "PKS_API", "/scan2/payKp/index.do" },
            { "QRC_ORDER", "/scan2/QRC/index.do" },
            { "STATIC_ORDER", "/scan2/static/code/index.do" },
            { "TAXI_ORDER", "/scan2/taxi/index.do" },
            { "KOU_BEI_API", "/scan2/kouBei/index.do" },
        };

        /// <summary>最多尝试的配置抬头个数（避免对平台发起过多验证请求）。</summary>
        const int MaxBuyerNameTries = 10;

        static bool IsNuonuoHost(Uri page)
        {
            return HostMatches(page.Host, "jss.com.cn") || HostMatches(page.Host, "nuonuo.com");
        }

        static bool IsPrintPage(Uri page)
        {
            return page.AbsolutePath.IndexOf("printQrcode", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>订单开票页的开票模式（paramList 首段），不是则返回 null。</summary>
        public static string OrderModel(Uri page)
        {
            if (page == null || !page.AbsolutePath.StartsWith("/scan-invoice", StringComparison.OrdinalIgnoreCase)) return null;
            string paramList;
            if (!Query(page).TryGetValue("paramList", out paramList) || string.IsNullOrEmpty(paramList)) return null;
            string model = paramList.Split('!')[0];
            return OrderApis.ContainsKey(model) ? model : null;
        }

        public override bool CanHandle(Uri page)
        {
            if (page == null || !IsNuonuoHost(page)) return false;
            if (IsPrintPage(page)) return Query(page).ContainsKey("paramList");
            return OrderModel(page) != null;
        }

        public override Task<SiteResult> Resolve(Uri page, SiteContext ctx)
        {
            return IsPrintPage(page) ? ResolvePrint(page, ctx) : ResolveOrder(page, ctx);
        }

        async Task<SiteResult> ResolvePrint(Uri page, SiteContext ctx)
        {
            var q = Query(page);
            var res = new SiteResult();
            string paramList;
            if (!q.TryGetValue("paramList", out paramList) || string.IsNullOrEmpty(paramList))
            {
                res.Message = "链接缺少必要参数";
                res.NeedsBrowser = true;
                return res;
            }
            string api = q.ContainsKey("isOuterPageReq") && q["isOuterPageReq"] == "true" ? "/invoice/scan/IvcDetail.do" : "/scan2/getIvcDetailShow.do";
            var form = new Dictionary<string, string> { { "paramList", paramList } };
            foreach (var k in new[] { "code", "aliView", "shortLinkSource" })
                if (q.ContainsKey(k)) form[k] = q[k];
            object json = await PostJson(new Uri(page, api), form, page, ctx, res);
            if (json == null) return res;

            switch (Str(json, "routeView"))
            {
                case "INVOICE_TEMPLATE_VIEW":
                case "DELIVERY_CHANNEL_MIDDLE_VIEW":
                case "":
                    TakeFiles(json, res);
                    break;
                case "VALID_CODE_VIEW":
                    res.Message = "需要输入提取码/验证码才能查看发票"; res.NeedsBrowser = true; break;
                case "VALID_BUYER_NAME_VIEW":
                    res.Message = "需要验证购买方名称才能查看发票"; res.NeedsBrowser = true; break;
                case "INVOICE_STATUS_VIEW":
                    res.Message = "发票尚未开具完成（开具中、待开票或开票失败）"; res.NeedsBrowser = true; break;
                default:
                    res.Message = "未识别的页面类型（" + Str(json, "routeView") + "）"; res.NeedsBrowser = true; break;
            }
            return res;
        }

        async Task<SiteResult> ResolveOrder(Uri page, SiteContext ctx)
        {
            var res = new SiteResult();
            string paramList = Query(page)["paramList"];
            var form = new Dictionary<string, string>
            {
                { "paramList", paramList }, { "code", "" }, { "auth_code", "" }, { "openId", "" },
                { "alipayUsersid", "" }, { "dynamicCode", "" }, { "middlePageUri", "" },
            };
            object json = await PostJson(new Uri(page, OrderApis[OrderModel(page)]), form, page, ctx, res);
            if (json == null) return res;

            switch (Str(json, "routeView"))
            {
                case "MAKE_INVOICE_VIEW":
                    res.Message = "这是扫码开票页，需要填写抬头等信息后提交";
                    res.NeedsBrowser = true;
                    break;
                case "INVOICE_TEMPLATE_VIEW":
                    TakeFiles(json, res);
                    break;
                case "VALID_CODE_VIEW":
                    res.Message = "平台要求输入图片验证码（操作太频繁）"; res.NeedsBrowser = true; break;
                case "VALID_BUYER_NAME_VIEW":
                    await ValidateWithBuyerNames(Str(json, "data.invoiceId"), Str(json, "data.saleTaxNum"), page, ctx, res);
                    break;
                case "INVOICE_STATUS_VIEW":
                case "INVOICE_LIST_VIEW":
                    await FromOrderList(Get(json, "data.list") as IEnumerable, page, ctx, res);
                    break;
                default:
                    res.Message = "未识别的页面类型（" + Str(json, "routeView") + "）"; res.NeedsBrowser = true; break;
            }
            return res;
        }

        /// <summary>订单下的各张发票：已开具的取 PDF，其余汇总平台给出的状态说明。</summary>
        async Task FromOrderList(IEnumerable list, Uri page, SiteContext ctx, SiteResult res)
        {
            var notes = new List<string>();
            bool any = false;
            if (list != null)
                foreach (var item in list)
                {
                    if (!(item is IDictionary<string, object>)) continue;
                    any = true;
                    string status = Str(item, "invoiceStatus"), statusMsg = Str(item, "invoiceStatusMsg");
                    if (status == "1")
                    {
                        var one = new SiteResult();
                        var v = await Validate(Str(item, "invoiceId"), Str(item, "saleTaxNum"), Str(item, "buyerName"), false, page, ctx, one);
                        if (v != null && Str(v, "routeView") == "VALID_BUYER_NAME_VIEW")
                            await ValidateWithBuyerNames(Str(item, "invoiceId"), Str(item, "saleTaxNum"), page, ctx, one);
                        else if (v != null) TakeFiles(v, one);
                        foreach (var f in one.Files) if (!res.Files.Contains(f)) res.Files.Add(f);
                        if (one.Files.Count == 0) { notes.Add(one.Message); if (one.NeedsBrowser) res.NeedsBrowser = true; }
                    }
                    else if (status == "2")
                    {
                        string fail = Str(item, "failMsg"), seller = Str(item, "saleName"), phone = Str(item, "salePhone");
                        notes.Add("开票失败" + (fail.Length > 0 ? "：" + fail.TrimEnd('。') : "") +
                                  "。请联系销售方" + (seller.Length > 0 ? "「" + seller + "」" : "") + (phone.Length > 0 ? "（电话 " + phone + "）" : "") +
                                  "处理，处理好后重新导入此二维码即可");
                    }
                    else
                        notes.Add("发票" + (statusMsg.Length > 0 ? "状态：" + statusMsg : "尚未开具完成") + "，请稍后重新导入此二维码");
                }
            if (res.Files.Count > 0) return;
            if (!any)
            {
                res.Message = "发票尚未开具完成（开具中、待开票或开票失败）";
                res.NeedsBrowser = true;
                return;
            }
            res.Message = string.Join("；", notes.Where(n => n.Length > 0).Distinct());
            // 开票失败/开具中由平台给出了明确结论，浏览器中看到的也是同样的提示
            if (!res.NeedsBrowser) res.Final = true;
        }

        /// <summary>平台要求验证发票抬头：依次用配置的公司抬头尝试。</summary>
        async Task ValidateWithBuyerNames(string sid, string saleTaxNum, Uri page, SiteContext ctx, SiteResult res)
        {
            var names = (ctx.BuyerNames ?? new List<string>()).Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim())
                        .Distinct().Take(MaxBuyerNameTries).ToList();
            if (sid.Length > 0)
                foreach (var name in names)
                {
                    var tryRes = new SiteResult();
                    var v = await Validate(sid, saleTaxNum, name, true, page, ctx, tryRes);
                    if (v == null || Str(v, "routeView") == "VALID_BUYER_NAME_VIEW") continue;
                    TakeFiles(v, res);
                    return;
                }
            res.Message = names.Count > 0
                ? "需要验证购买方名称才能查看发票，已用配置的 " + names.Count + " 个公司抬头尝试，均不匹配（可能是用其他抬头开的票）"
                : "需要验证购买方名称才能查看发票（未配置公司抬头，无法自动验证）";
            res.NeedsBrowser = true;
        }

        /// <summary>按发票 ID 查看发票详情；checkPage=true 表示在“验证抬头”页提交用户输入的抬头。</summary>
        Task<object> Validate(string sid, string saleTaxNum, string buyerName, bool checkPage, Uri page, SiteContext ctx, SiteResult res)
        {
            var form = new Dictionary<string, string>
            {
                { "openId", "" }, { "alipayUserId", "" }, { "sid", sid }, { "buyerName", buyerName ?? "" },
                { "saleTaxNum", saleTaxNum ?? "" }, { "ifBuyerNameCheckPage", checkPage ? "true" : "false" },
            };
            return PostJson(new Uri(page, "/scan2/validateForGetIvcDetail.do"), form, page, ctx, res);
        }

        /// <summary>POST 并解析平台 JSON；接口失败时把说明写入 res 并返回 null。</summary>
        static async Task<object> PostJson(Uri api, IDictionary<string, string> form, Uri page, SiteContext ctx, SiteResult res)
        {
            var r = await ctx.Post(api, form, page, ctx.Ct);
            object json;
            try { json = ParseJson(r.Body); }
            catch { res.Message = "平台接口返回的不是有效数据"; res.NeedsBrowser = true; return null; }
            if (Str(json, "status") != "0000")
            {
                string msg = Str(json, "msg");
                res.Message = "平台提示：" + (msg.Length > 0 ? msg : "查询失败（" + Str(json, "status") + "）");
                res.NeedsBrowser = true;
                return null;
            }
            return json;
        }

        /// <summary>从发票详情（INVOICE_TEMPLATE_VIEW）中取 PDF 地址。</summary>
        static void TakeFiles(object json, SiteResult res)
        {
            var urls = new List<string>();
            foreach (var p in new[] { "data.invoiceSimpleVo.url", "data.medicalInvociePdfUrl" })
            {
                string u = Str(json, p);
                if (u.Length > 0 && !urls.Contains(u)) urls.Add(u);
            }
            foreach (var u in FindPdfUrls(Get(json, "data"))) if (!urls.Contains(u)) urls.Add(u);
            foreach (var u in urls) { Uri x; if (Uri.TryCreate(u, UriKind.Absolute, out x) && (x.Scheme == Uri.UriSchemeHttp || x.Scheme == Uri.UriSchemeHttps)) res.Files.Add(x); }
            if (res.Files.Count == 0)
            {
                res.Message = Str(json, "data.invoiceSimpleVo.ofdDownloadUrl").Length > 0
                    ? "该发票只提供 OFD 格式，未提供 PDF" : "发票信息中没有 PDF 地址";
                res.NeedsBrowser = true;
            }
        }
    }

    /// <summary>
    /// 百望云（pis.baiwang.com）：扫码开票 H5 页 /smkp-vue/previewInvoice…?param=加密参数，
    /// 页面以 param 为 JSON 请求体 POST /bwmg/mix/bw/previewInvoiceQd，返回 data[].eInvoiceUrl 为 PDF 地址；
    /// 下载按钮为 GET /bwmg/mix/bw/downloadFormat?param=…&amp;formatType=PDF。natural=00（自然人代开）走 /bwmg/nature-dlg/web/dlg/invoice/。
    /// </summary>
    public class BaiwangAdapter : SiteAdapter
    {
        public override string Name { get { return "百望云"; } }

        public override bool CanHandle(Uri page)
        {
            if (page == null) return false;
            if (!HostMatches(page.Host, "baiwang.com")) return false;
            return page.AbsolutePath.IndexOf("/smkp-vue/", StringComparison.OrdinalIgnoreCase) >= 0 && Param(page).Length > 0;
        }

        /// <summary>发票参数：查询串 param，或微信授权回跳时 state 中的 f / param。</summary>
        public static string Param(Uri page)
        {
            var q = Query(page);
            string state;
            if (q.TryGetValue("state", out state) && state.Length > 0)
            {
                var s = ParseQuery(state);
                foreach (var k in new[] { "f", "param" })
                    if (s.ContainsKey(k) && s[k].Length > 0) return s[k];
            }
            return q.ContainsKey("param") ? q["param"] : "";
        }

        public override async Task<SiteResult> Resolve(Uri page, SiteContext ctx)
        {
            var q = Query(page);
            string param = Param(page);
            bool natural = q.ContainsKey("natural") && q["natural"] == "00";
            string basePath = natural ? "/bwmg/nature-dlg/web/dlg/invoice/" : "/bwmg/mix/bw/";
            var res = new SiteResult();
            var download = new Uri(page, basePath + "downloadFormat?param=" + Uri.EscapeDataString(param) + "&formatType=PDF");

            object json = null;
            try
            {
                var r = await ctx.Post(new Uri(page, basePath + "previewInvoiceQd"),
                    new Dictionary<string, string> { { SiteContext.RawBodyKey, param } }, page, ctx.Ct);
                json = ParseJson(r.Body);
            }
            catch (OperationCanceledException) { throw; }
            catch { }
            // 预览接口不可用时，仍尝试页面上的「下载PDF文件」
            if (json == null) { res.Files.Add(download); res.Message = "平台接口不可用"; res.NeedsBrowser = true; return res; }

            if (!(Get(json, "success") is bool && (bool)Get(json, "success")))
            {
                string msg = Str(json, "message");
                if (msg.Contains("解密") || msg.Contains("AESUtils")) msg = "发票链接参数无效（链接不完整或已失效）";
                res.Message = "平台提示：" + (msg.Length > 0 ? msg : "查询发票失败");
                res.NeedsBrowser = true;
                return res;
            }
            var urls = new List<string>();
            var list = Get(json, "data") as IEnumerable;
            if (list != null && !(list is IDictionary<string, object>))
                foreach (var item in list)
                    foreach (var k in new[] { "eInvoiceUrl", "einvoiceUrl" })
                    {
                        string u = Str(item, k);
                        if (u.Length > 0 && !urls.Contains(u)) urls.Add(u);
                    }
            foreach (var u in urls) { Uri x; if (Uri.TryCreate(page, u, out x) && (x.Scheme == "http" || x.Scheme == "https")) res.Files.Add(x); }
            if (res.Files.Count == 0) res.Files.Add(download);
            res.Message = "未能下载发票 PDF（可能需要先同意授权或发票仍在开具中）";
            res.NeedsBrowser = true;
            return res;
        }
    }
}
