using System;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Security;
using System.Text;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Writer;

/// <summary>
/// 生成虚构的全电发票 PDF（版式与真实发票的关键文字位置一致），仅供测试发票数据格式解析，避免仓库中出现真实发票。
/// 生成的文件不是真实发票，页面上标有「非真实发票」字样，不得当作正式发票提交（见 docs/免责声明.md）。
/// 使用系统自带中文字体（等线 Deng.ttf，退回黑体 simhei.ttf），或环境变量 PIAOMATE_TEST_FONT 指定的 .ttf。
/// </summary>
class SampleInvoice
{
    public string Number = "", BuyerName = "", BuyerTaxId = "", SellerName = "", SellerTaxId = "", Item = "";
    public DateTime Date;
    public decimal Amount;

    static readonly string[] Fonts = { "Deng.ttf", "simhei.ttf" };

    /// <summary>指定测试字体的环境变量（TrueType .ttf 文件路径），CI 等没有系统中文字体的环境使用。</summary>
    public const string FontEnv = "PIAOMATE_TEST_FONT";

    /// <summary>可用的中文 TrueType 字体：优先环境变量 PIAOMATE_TEST_FONT，其次系统字体；都没有时返回 null。</summary>
    public static string FontPath()
    {
        string env = Environment.GetEnvironmentVariable(FontEnv);
        if (!string.IsNullOrWhiteSpace(env) && File.Exists(env)) return env;
        string dir = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        foreach (var f in Fonts) { string p = Path.Combine(dir, f); if (File.Exists(p)) return p; }
        return null;
    }

    static string cachedPath;
    static byte[] cachedFont;

    public byte[] Build(bool inlineNumber = false)
    {
        string fontPath = FontPath();
        if (fontPath == null) throw new InvalidOperationException("未找到中文字体");
        if (cachedPath != fontPath) { cachedFont = File.ReadAllBytes(fontPath); cachedPath = fontPath; }
        // 黑体等字体没有半角 ¥，用全角 ￥（解析器两者都支持）
        string yen = Path.GetFileName(fontPath).Equals("Deng.ttf", StringComparison.OrdinalIgnoreCase) ? "¥" : "￥";
        var b = new PdfDocumentBuilder();
        var font = b.AddTrueTypeFont(cachedFont);
        var page = b.AddPage(UglyToad.PdfPig.Content.PageSize.A4, true); // 纵向，宽 595
        Action<string, double, double, double> T = (s, x, y, size) => page.AddText(s, size, new PdfPoint(x, y), font);
        string amt = Amount.ToString("F2", CultureInfo.InvariantCulture);

        T("电子发票（普通发票）", 210, 800, 14);
        if (inlineNumber) T("发票号码：" + Number, 400, 780, 8);
        else { T("发票号码：", 400, 780, 8); T(Number, 450, 780, 8); }
        T("开票日期：", 400, 768, 8); T(Date.ToString("yyyy年MM月dd日"), 450, 768, 8);
        // 购买方（左半页）/ 销售方（右半页）
        T("购", 20, 730, 8); T("销", 300, 730, 8);
        T("名称：" + BuyerName, 40, 720, 8); T("名称：" + SellerName, 320, 720, 8);
        T("统一社会信用代码/纳税人识别号：", 40, 705, 8); T(BuyerTaxId, 175, 705, 8);
        T("统一社会信用代码/纳税人识别号：", 320, 705, 8); T(SellerTaxId, 455, 705, 8);
        // 项目表格
        T("项目名称", 40, 650, 8); T("单", 200, 650, 8); T("数量", 240, 650, 8); T("金额", 400, 650, 8);
        T(Item, 40, 635, 8); T("1", 240, 635, 8); T(amt, 400, 635, 8);
        T("合", 40, 600, 8); T("计", 80, 600, 8); T(yen + amt, 400, 600, 8);
        T("价税合计（大写）", 40, 585, 8); T("（小写）", 380, 585, 8); T(yen + amt, 420, 585, 8);
        T("开票人：测试", 40, 560, 8);
        // 明确标注为测试样例：仅用于测试数据格式解析，不是真实发票，不得当作发票使用
        T("测试样例 · 虚构数据 · 非真实发票，仅供软件测试，不得作为发票使用", 40, 520, 8);
        return b.Build();
    }

    public string Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllBytes(path, Build());
        return path;
    }

    /// <summary>生成虚构的数电发票标准 XML（UTF-8），并明确标注「非真实发票」。</summary>
    public byte[] BuildXml()
    {
        string amt = Amount.ToString("F2", CultureInfo.InvariantCulture);
        string xml = "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n"
            + "<!-- 测试样例 · 虚构数据 · 非真实发票，仅供软件测试，不得作为发票使用 -->\n"
            + "<EInvoice>\n"
            + "  <Header>\n"
            + "    <EIid>" + SecurityElement.Escape(Number) + "</EIid>\n"
            + "  </Header>\n"
            + "  <EInvoiceData>\n"
            + "    <SellerInformation>\n"
            + "      <SellerIdNum>" + SecurityElement.Escape(SellerTaxId) + "</SellerIdNum>\n"
            + "      <SellerName>" + SecurityElement.Escape(SellerName) + "</SellerName>\n"
            + "    </SellerInformation>\n"
            + "    <BuyerInformation>\n"
            + "      <BuyerIdNum>" + SecurityElement.Escape(BuyerTaxId) + "</BuyerIdNum>\n"
            + "      <BuyerName>" + SecurityElement.Escape(BuyerName) + "</BuyerName>\n"
            + "    </BuyerInformation>\n"
            + "    <BasicInformation>\n"
            + "      <TotalTax-includedAmount>" + amt + "</TotalTax-includedAmount>\n"
            + "      <RequestTime>" + Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + " 10:20:30</RequestTime>\n"
            + "      <Remark>测试样例 · 虚构数据 · 非真实发票，仅供软件测试，不得作为发票使用</Remark>\n"
            + "    </BasicInformation>\n"
            + "    <IssuItemInformation>\n"
            + "      <ItemName>" + SecurityElement.Escape(Item) + "</ItemName>\n"
            + "    </IssuItemInformation>\n"
            + "  </EInvoiceData>\n"
            + "  <TaxSupervisionInfo>\n"
            + "    <InvoiceNumber>" + SecurityElement.Escape(Number) + "</InvoiceNumber>\n"
            + "    <IssueTime>" + Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "</IssueTime>\n"
            + "  </TaxSupervisionInfo>\n"
            + "</EInvoice>\n";
        return Encoding.UTF8.GetBytes(xml);
    }

    public string SaveXml(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllBytes(path, BuildXml());
        return path;
    }

    /// <summary>生成虚构的数电发票 OFD 压缩包（含 OFD.xml 与内嵌发票 XML），仅供测试解析，不做版式渲染。</summary>
    public byte[] BuildOfd()
    {
        using (var ms = new MemoryStream())
        {
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            {
                var ofdEntry = zip.CreateEntry("OFD.xml");
                using (var s = ofdEntry.Open())
                {
                    var bytes = Encoding.UTF8.GetBytes("<?xml version=\"1.0\" encoding=\"UTF-8\"?><ofd:OFD xmlns:ofd=\"http://www.ofdspec.org/2016\" DocType=\"OFD\" Version=\"1.1\"><ofd:DocBody><ofd:DocInfo><ofd:DocID>TEST-NON-REAL-INVOICE</ofd:DocID></ofd:DocInfo></ofd:DocBody></ofd:OFD>");
                    s.Write(bytes, 0, bytes.Length);
                }
                var invEntry = zip.CreateEntry("Doc_0/Attachs/original_invoice.xml");
                using (var s = invEntry.Open())
                {
                    var bytes = BuildXml();
                    s.Write(bytes, 0, bytes.Length);
                }
            }
            return ms.ToArray();
        }
    }

    public string SaveOfd(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllBytes(path, BuildOfd());
        return path;
    }

    /// <summary>测试用的两张虚构发票。</summary>
    public static readonly SampleInvoice A = new SampleInvoice
    {
        Number = "26110000000000000001", Date = new DateTime(2026, 8, 27), BuyerName = "示例科技有限公司", BuyerTaxId = "91110000MA00000001",
        SellerName = "某某餐饮有限公司", SellerTaxId = "91110000MA0000000X", Item = "*餐饮服务*餐饮服务", Amount = 34.92m
    };
    public static readonly SampleInvoice B = new SampleInvoice
    {
        Number = "26110000000000000002", Date = new DateTime(2026, 11, 11), BuyerName = "示例（北京）贸易有限公司", BuyerTaxId = "91110000MA00000002",
        SellerName = "某某超市有限公司", SellerTaxId = "91110000MA0000000Y", Item = "*食品*矿泉水", Amount = 33.08m
    };
}
