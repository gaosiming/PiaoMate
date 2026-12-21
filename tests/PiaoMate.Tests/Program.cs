using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using PiaoMate;

static class T
{
    static int fail, pass;
    static void Eq<X>(X exp, X act, string name)
    {
        if (Equals(exp, act)) pass++; else { fail++; Console.WriteLine("FAIL " + name + ": 期望 [" + exp + "] 实际 [" + act + "]"); }
    }

    static long Sum(long[] a, List<int> p) { return p.Sum(i => a[i]); }

    [STAThread]
    static int Main(string[] args)
    {
        if (args.Length == 2 && args[0] == "--live")
        {
            // 手动联网检查：dotnet run --project tests\PiaoMate.Tests -- --live <网址>
            var o = new Downloader().FromText(args[1], Path.Combine(Path.GetTempPath(), "fp_live"), System.Threading.CancellationToken.None).GetAwaiter().GetResult();
            Console.WriteLine((o.Ok ? "OK " + string.Join(";", o.Pdfs) : "FAIL") + " " + o.Message);
            return o.Ok ? 0 : 1;
        }
        if (args.Length == 2 && args[0] == "--screenshot")
        {
            return CaptureMainScreenshot(args[1]);
        }
        try { return Run(); } catch (Exception ex) { Console.WriteLine("EXC " + ex.GetType().FullName + ": " + ex.Message + ex.StackTrace); return 2; }
    }
    static int Run()
    {
        string repo = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, @"..\..\..\..\.."));
        string root = Path.Combine(repo, "mock");
        // 测试用发票：运行时生成的虚构发票（仓库中不放真实发票）
        if (SampleInvoice.FontPath() == null) { Console.WriteLine("FAIL 未找到中文字体（Deng.ttf / simhei.ttf，或用环境变量 " + SampleInvoice.FontEnv + " 指定 .ttf），无法生成测试发票"); return 1; }
        string samples = Path.Combine(Path.GetTempPath(), "fp_samples_" + Guid.NewGuid().ToString("N"));
        var A = SampleInvoice.A; var B = SampleInvoice.B;
        var f1 = A.Save(Path.Combine(samples, A.Number + "_" + A.BuyerName + "_34.92.pdf"));
        var f2 = B.Save(Path.Combine(samples, B.Number + "_33.08_" + B.BuyerName + ".pdf"));
        try { return RunAll(repo, root, f1, f2); }
        finally { try { Directory.Delete(samples, true); } catch { } }
    }

    static int RunAll(string repo, string root, string f1, string f2)
    {
        var A = SampleInvoice.A; var B = SampleInvoice.B;
        var a = InvoiceParser.Parse(f1);
        Eq(true, a.Ok, "a.Ok"); Eq(34.92m, a.Amount, "a.Amount"); Eq(A.BuyerTaxId, a.BuyerTaxId, "a.tax");
        Eq(A.BuyerName, a.BuyerName, "a.buyer"); Eq(A.SellerName, a.SellerName, "a.seller"); Eq(A.Number, a.Number, "a.number");
        Eq(new DateTime(2026, 8, 27), a.Date.Value, "a.date"); Eq(A.Item, a.Item, "a.item");
        // 测试发票必须标明「非真实发票」（见 docs/免责声明.md）
        using (var doc = UglyToad.PdfPig.PdfDocument.Open(f1))
            Eq(true, string.Concat(doc.GetPage(1).Letters.Select(l => l.Value)).Contains("非真实发票"), "测试发票标注非真实发票");
        var b = InvoiceParser.Parse(f2);
        Eq(33.08m, b.Amount, "b.Amount"); Eq(B.BuyerTaxId, b.BuyerTaxId, "b.tax"); Eq(B.BuyerName, b.BuyerName, "b.buyer");
        Eq(new DateTime(2026, 11, 11), b.Date.Value, "b.date"); Eq(B.Item, b.Item, "b.item");
        // 发票号码与「发票号码：」标签紧贴在同一词中时也应正确识别
        var inlineInv = InvoiceParser.Parse(A.Build(inlineNumber: true), "inline.pdf");
        Eq(true, inlineInv.Ok, "inlineNumber.Ok"); Eq(A.Number, inlineInv.Number, "inlineNumber.Number");
        LocalSampleCheck(root);

        // 异常输入
        var miss = InvoiceParser.Parse(Path.Combine(root, "不存在.pdf")); Eq(false, miss.Ok, "missing");
        string bad = Path.Combine(Path.GetTempPath(), "fp_bad.pdf"); File.WriteAllText(bad, "not a pdf");
        Eq(false, InvoiceParser.Parse(bad).Ok, "malformed"); File.Delete(bad);

        // 匹配：合计必须 >= 目标，且最接近
        var am = new long[] { 3492, 3308, 1000, 2500, 10000 };
        Eq(6800L, Sum(am, Matcher.Find(am, 6800)), "恰好凑齐");
        Eq(6801L < Sum(am, Matcher.Find(am, 6801)), true, "不能少");
        Eq(6808L, Sum(am, Matcher.Find(am, 6801)), "6801 的最小够数组合");
        Eq(1000L, Sum(am, Matcher.Find(am, 100)), "目标很小取最小够数");
        Eq(0, Matcher.Find(am, 0).Count, "目标0");
        Eq(0, Matcher.Find(new long[0], 100).Count, "空列表");
        Eq(0, Matcher.Find(am, 100000).Count, "总额不足返回空");
        var neg = new long[] { -500, 1000 };
        Eq(1000L, Sum(neg, Matcher.Find(neg, 900)), "忽略负数");
        var rnd = new Random(1);
        for (int t = 0; t < 200; t++)
        {
            var arr = Enumerable.Range(0, rnd.Next(1, 12)).Select(_ => (long)rnd.Next(100, 5000)).ToArray();
            long tg = rnd.Next(1, (int)arr.Sum() + 1);
            long bf = long.MaxValue;
            for (int mask = 1; mask < (1 << arr.Length); mask++) { long sm = 0; for (int j = 0; j < arr.Length; j++) if ((mask >> j & 1) == 1) sm += arr[j]; if (sm >= tg && sm < bf) bf = sm; }
            var r = Matcher.Find(arr, tg);
            if (Sum(arr, r) != bf || r.Distinct().Count() != r.Count) { fail++; Console.WriteLine("FAIL 随机对拍 " + string.Join(",", arr) + " 目标 " + tg + " 得 " + Sum(arr, r) + " 期望 " + bf); break; } else pass++;
        }

        // 导出
        string tmp = Path.Combine(Path.GetTempPath(), "fp_test_" + Guid.NewGuid().ToString("N"));
        string src = Path.Combine(tmp, "src"), outd = Path.Combine(tmp, "out"); Directory.CreateDirectory(src);
        File.Copy(f1, Path.Combine(src, Path.GetFileName(f1))); File.Copy(f2, Path.Combine(src, Path.GetFileName(f2)));
        var l = Directory.GetFiles(src).Select(InvoiceParser.Parse).ToList();
        string dest = Exporter.Export(l, outd, new DateTime(2026, 11, 17, 9, 8, 7));
        Eq("20261117_090807", Path.GetFileName(dest), "子文件夹");
        Eq(0, Directory.GetFiles(src).Length, "源已移动"); Eq(3, Directory.GetFiles(dest).Length, "目标含2PDF+清单");
        string txt = File.ReadAllText(Path.Combine(dest, "清单.txt"));
        Eq(true, txt.Contains("总计金额：68.00 元") && txt.Contains("金额：34.92 元") && txt.Contains("税号：" + A.BuyerTaxId) && txt.Contains(A.BuyerName), "清单内容");
        Eq(false, txt.Contains("餐饮有限公司"), "清单不含销售方");
        Eq(true, File.Exists(Path.Combine(dest, Path.GetFileName(f1))) && txt.Contains("文件名：" + Path.GetFileName(f1)), "已含金额的文件名不变");
        Eq(A.Number + "_" + A.BuyerName + "_34.92.pdf", Exporter.NewFileName(new Invoice { FileName = A.Number + "_" + A.BuyerName + ".pdf", Amount = 34.92m }), "追加金额的新文件名");
        Eq(true, File.Exists(Path.Combine(dest, Path.GetFileName(f2))), "已含金额不重复追加");
        Console.WriteLine(txt);
        Directory.Delete(tmp, true);

        Eq("某公司_发票金额39.00元.pdf", Exporter.NewFileName(new Invoice { FileName = "某公司_发票金额39.00元.pdf", Amount = 39m }), "名中已含金额不追加");
        Eq("某公司_139.00.pdf", Exporter.NewFileName(new Invoice { FileName = "某公司.pdf", Amount = 139m }).Replace("某公司_139.00.pdf","某公司_139.00.pdf"), "追加");
        Eq("某公司_1239.00_39.00.pdf", Exporter.NewFileName(new Invoice { FileName = "某公司_1239.00.pdf", Amount = 39m }), "数字子串不误判");

        Eq("2026年08月26日 某某麦香食品 生产生活服务", InvoiceParser.Clean("2026年08⽉26⽇ 某某⻨香⻝品 ⽣产⽣活服务"), "康熙部首还原");
        Eq("示例（北京）贸易", InvoiceParser.Clean("示例（北京）贸易"), "正常字符不变");

        // 设置往返
        string cp = Path.Combine(Path.GetTempPath(), "fp_cfg.txt");
        var s = new Settings { InvoiceDir = @"D:\a=b", Target = "12.5", CompanyChoice = "custom", Companies = new List<System.Collections.Generic.KeyValuePair<string,string>>{ new System.Collections.Generic.KeyValuePair<string,string>("甲公司","TAX1"), new System.Collections.Generic.KeyValuePair<string,string>("乙|公司","TAX2") }, CustomName = "某公司", DateEnabled = true, MainColOrder = "amount,number,date,buyer,tax,dir,item,file", AutoDeleteAfterOrganize = false, AutoDeletePromptYear = 2026 };
        s.Save(cp); var s2 = Settings.Load(cp);
        Eq(@"D:\a=b", s2.InvoiceDir, "cfg dir"); Eq("custom", s2.CompanyChoice, "cfg choice"); Eq(2, s2.Companies.Count, "cfg comps"); Eq("乙|公司", s2.Companies[1].Key, "cfg comp name"); Eq("TAX2", s2.Companies[1].Value, "cfg comp tax"); Eq(0, new Settings().Companies.Count, "公开版无内置公司"); Eq(false, Settings.IsInternalEdition, "测试为公开版"); Eq("某公司", s2.CustomName, "cfg name"); Eq(true, s2.DateEnabled, "cfg date");
        Eq("amount,number,date,buyer,tax,dir,item,file", s2.MainColOrder, "cfg colOrder");
        Eq(false, s2.AutoDeleteAfterOrganize, "cfg autoDelete");
        Eq(2026, s2.AutoDeletePromptYear, "cfg autoDeleteYear");
        Eq(true, new Settings().AutoDeleteAfterOrganize, "默认整理后删除原文件");
        Eq(false, OrganizeForm.ShouldPromptAutoDelete(s2, 2026), "本年度不再提示");
        Eq(true, OrganizeForm.ShouldPromptAutoDelete(s2, 2027), "跨年重新提示");
        File.Delete(cp);

        RootDirTests(f1);
        System.Threading.Tasks.Task.Run(() => InitialRootScanTests(f1, f2)).GetAwaiter().GetResult();
        InitialRootScanUiTests(f1);
        ColumnOrderTests();
        DialogLayoutTests();
        HistoryAndDedupTests(f1, f2);
        OrganizerTests(f1, f2);
        DownloadListUiTests(f1);
        DownloaderTests(f1).GetAwaiter().GetResult();
        NuonuoTests(f1).GetAwaiter().GetResult();
        NuonuoOrderTests(f1).GetAwaiter().GetResult();
        BaiwangTests(f1).GetAwaiter().GetResult();
        ChangelogTests(repo);
        CompanyListTests();
        AuditFixTests(f1);
        InputRouterTests(repo, f1, f2).GetAwaiter().GetResult();
        MainImportAndRecycleTests(f1, f2).GetAwaiter().GetResult();
        XmlAndOfdTests(f1, f2).GetAwaiter().GetResult();
        UpdaterTests().GetAwaiter().GetResult();
        DedupAndHistoryDeleteTests(f1, f2);
        CategoryTagTests();
        ImageOcrAndCacheTests(f1).GetAwaiter().GetResult();
        TaxBureauAndBwjfTests(f1).GetAwaiter().GetResult();

        Console.WriteLine("通过 " + pass + "，失败 " + fail);
        return fail == 0 ? 0 : 1;
    }

    /// <summary>本地真实样例（mock/*.pdf，不提交 Git）：存在时逐个确认能识别，不校验具体内容。</summary>
    static void LocalSampleCheck(string mockDir)
    {
        var files = Directory.Exists(mockDir) ? Directory.GetFiles(mockDir, "*.pdf") : new string[0];
        if (files.Length == 0) { Console.WriteLine("（mock/ 中没有本地真实样例，跳过真实样例检查）"); return; }
        foreach (var f in files)
        {
            var inv = InvoiceParser.Parse(f);
            Eq(true, inv.Ok && inv.Amount > 0 && inv.BuyerName.Length > 0 && inv.BuyerTaxId.Length > 0 && inv.Date.HasValue,
               "本地真实样例可识别：" + Path.GetFileName(f) + (inv.Ok ? "" : "（" + inv.Error + "）"));
        }
    }

    static string Error(Action act)
    {
        try { act(); return ""; }
        catch (InvalidOperationException ex) { return ex.Message; }
    }

    /// <summary>单一发票根目录：子目录派生、旧配置兼容、按需创建与错误提示。</summary>
    static void RootDirTests(string f1)
    {
        string tmp = Path.Combine(Path.GetTempPath(), "fp_root_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmp);
        try
        {
            string cp = Path.Combine(tmp, "cfg.txt");

            // 新配置：由 RootDir 派生
            string root = Path.Combine(tmp, "根");
            new Settings { RootDir = root }.Save(cp);
            var s = Settings.Load(cp);
            Eq(root, s.RootDir, "RootDir 读写");
            Eq(Path.Combine(root, "发票库"), s.EffectiveArchiveDir, "派生发票库");
            Eq(Path.Combine(root, "导出"), s.EffectiveExportDir, "派生导出");
            Eq(Path.Combine(root, "下载暂存"), s.StagingDir, "派生下载暂存");
            Eq(s.EffectiveArchiveDir, s.EffectiveInvoiceDir, "发票目录默认指向发票库");
            Eq(root, s.OrganizeSourceDir, "待整理目录默认为根目录");
            Eq(s.StagingDir, s.StagingOrTemp("x"), "暂存优先用根目录");
            Eq(Path.Combine(Path.GetTempPath(), "x"), new Settings().StagingOrTemp("x"), "无根目录时暂存用临时目录");
            Eq(true, s.IsManagedOutput(Path.Combine(root, "导出", "a.pdf"), root) && s.IsManagedOutput(Path.Combine(root, "下载暂存", "a.pdf"), root), "扫描跳过导出和暂存");
            Eq(false, s.IsManagedOutput(Path.Combine(root, "导出", "a.pdf"), Path.Combine(root, "导出")), "直接扫描导出目录时不跳过");
            Eq(false, s.IsManagedOutput(Path.Combine(root, "导出备份", "a.pdf"), root), "同名前缀目录不误跳过");

            // 按需创建
            Eq(false, Directory.Exists(root), "加载和读取不创建目录");
            s.EnsureSubDirs();
            Eq(true, new[] { "发票库", "导出", "下载暂存" }.All(n => Directory.Exists(Path.Combine(root, n))), "EnsureSubDirs 创建子目录");
            Eq(0, Directory.GetFiles(root, "*", SearchOption.AllDirectories).Length, "写权限探测不留文件");
            s.EnsureSubDirs();

            // 旧三目录配置
            string inv = Path.Combine(tmp, "旧发票"), exp = Path.Combine(tmp, "旧导出"), arc = Path.Combine(tmp, "旧归档");
            Directory.CreateDirectory(inv); string kept = Path.Combine(inv, "a.pdf"); File.Copy(f1, kept);
            File.WriteAllText(cp, "InvoiceDir=" + inv + "\r\nExportDir=" + exp + "\r\nArchiveDir=" + arc + "\r\nPhone=1\r\n");
            var old = Settings.Load(cp);
            Eq(exp, old.RootDir, "旧配置推导 RootDir");
            Eq(inv, old.EffectiveInvoiceDir, "旧发票目录生效");
            Eq(exp, old.EffectiveExportDir, "旧导出目录生效");
            Eq(arc, old.EffectiveArchiveDir, "旧整理目录生效");
            Eq(inv, old.OrganizeSourceDir, "旧发票目录作为待整理目录");
            old.Save(cp); var again = Settings.Load(cp);
            Eq(string.Join("|", exp, inv, exp, arc, "1"), string.Join("|", again.RootDir, again.InvoiceDir, again.ExportDir, again.ArchiveDir, again.Phone), "旧配置保存重载不丢");
            again.ChangeRootDir(exp + "\\");
            Eq(inv, again.InvoiceDir, "选择同一根目录保持旧路径");
            again.EnsureSubDirs();
            Eq(true, File.Exists(kept) && Directory.GetFiles(inv).Length == 1, "迁移不移动已有文件");

            // 旧版未设整理目录：沿用 导出目录\发票整理
            File.WriteAllText(cp, "ExportDir=" + exp + "\r\n");
            var onlyExp = Settings.Load(cp);
            Eq(Path.Combine(exp, "发票整理"), onlyExp.EffectiveArchiveDir, "旧默认整理目录不变");
            Eq("", onlyExp.OrganizeSourceDir, "根目录即导出目录时不默认整理它");
            File.WriteAllText(cp, "InvoiceDir=" + inv + "\r\n");
            var onlyInv = Settings.Load(cp);
            Eq(inv, onlyInv.RootDir, "只有发票目录时以它为根");
            Eq(inv, onlyInv.EffectiveInvoiceDir, "只有发票目录时仍扫描它");
            Eq(Path.Combine(inv, "导出"), onlyInv.EffectiveExportDir, "未设导出目录时派生");
            File.WriteAllText(cp, "ArchiveDir=" + arc + "\r\n");
            var onlyArc = Settings.Load(cp);
            Eq(arc, onlyArc.EffectiveArchiveDir, "只有整理目录时保持");
            Eq(arc, onlyArc.EffectiveInvoiceDir, "无发票目录时扫描发票库");

            // 主动更换根目录
            string root2 = Path.Combine(tmp, "新根");
            again.ChangeRootDir(root2);
            Eq(Path.Combine(root2, "发票库"), again.EffectiveInvoiceDir, "换根后发票目录");
            Eq(Path.Combine(root2, "导出"), again.EffectiveExportDir, "换根后导出目录");
            Eq(Path.Combine(root2, "发票库"), again.EffectiveArchiveDir, "换根后发票库");
            Eq(true, Directory.Exists(again.StagingDir) && File.Exists(kept), "换根创建子目录且不移动文件");

            // 错误：未设置、非法路径、无法创建、不可写
            Eq(true, Error(() => new Settings().EnsureSubDirs()).Contains("请先选择发票根目录"), "未设置根目录提示");
            Eq(true, Error(() => new Settings { RootDir = "相对路径" }.EnsureSubDirs()).Contains("路径无效"), "相对路径提示");
            Eq(true, Error(() => again.ChangeRootDir(@"D:\a|b")).Contains("路径无效"), "非法字符提示");
            string file = Path.Combine(tmp, "是个文件"); File.WriteAllText(file, "x");
            Eq(true, Error(() => again.ChangeRootDir(file)).Contains("无法创建或不可写：" + file), "根目录无法创建提示");
            Eq(root2, again.RootDir, "更换失败保持原根目录");

            string locked = Path.Combine(tmp, "只读");
            var di = Directory.CreateDirectory(locked);
            var deny = new System.Security.AccessControl.FileSystemAccessRule(System.Security.Principal.WindowsIdentity.GetCurrent().User,
                System.Security.AccessControl.FileSystemRights.CreateFiles | System.Security.AccessControl.FileSystemRights.CreateDirectories,
                System.Security.AccessControl.AccessControlType.Deny);
            var acl = di.GetAccessControl(); acl.AddAccessRule(deny); di.SetAccessControl(acl);
            try
            {
                Eq(true, Error(() => new Settings { RootDir = locked }.EnsureSubDirs()).Contains("发票根目录无法创建或不可写：" + locked), "根目录不可写提示");
                var keep = Settings.Load(cp);
                Error(() => keep.ChangeRootDir(locked));
                Eq(arc, keep.ArchiveDir, "更换到不可写目录不丢旧配置");
            }
            finally { acl = di.GetAccessControl(); acl.RemoveAccessRule(deny); di.SetAccessControl(acl); }

            // 子窗体只读展示发票库，关闭不改目录配置
            var hist = new InvoiceHistory(Path.Combine(tmp, "h.tsv"));
            var cfg = new Settings { RootDir = root };
            var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
            foreach (var form in new Form[] { new OrganizeForm(cfg, "", hist), new DownloadForm(cfg, hist) })
                using (form)
                {
                    form.Show();
                    var dst = (TextBox)form.GetType().GetField("txtDst", flags).GetValue(form);
                    Eq(true, dst.ReadOnly && dst.Text == cfg.EffectiveArchiveDir, form.Text + "只读展示发票库");
                    form.Close();
                }
            Eq("||", cfg.InvoiceDir + "|" + cfg.ExportDir + "|" + cfg.ArchiveDir, "子窗体不写入单独目录");
        }
        finally { try { Directory.Delete(tmp, true); } catch { } }
    }

    /// <summary>目录下全部文件的相对路径与内容哈希，用于确认「没有任何文件操作」。</summary>
    static string Snapshot(string dir)
    {
        return string.Join("|", Directory.GetFileSystemEntries(dir, "*", SearchOption.AllDirectories)
            .OrderBy(p => p, StringComparer.Ordinal)
            .Select(p => p.Substring(dir.Length) + (File.Exists(p) ? ":" + Organizer.Hash(p) : "")));
    }

    static string CopyTo(string src, params string[] parts)
    {
        string dst = Path.Combine(parts);
        Directory.CreateDirectory(Path.GetDirectoryName(dst));
        File.Copy(src, dst);
        return dst;
    }

    static async System.Threading.Tasks.Task InitialRootScanTests(string f1, string f2)
    {
        var A = SampleInvoice.A;
        string tmp = Path.Combine(Path.GetTempPath(), "fp_rootscan_" + Guid.NewGuid().ToString("N"));
        string root = Path.Combine(tmp, "root");
        try
        {
            var cfg = new Settings();
            Eq(false, cfg.HasInitialScannedCurrentRoot, "未设根目录视为未扫描");
            cfg.ChangeRootDir(root);
            Eq(false, cfg.HasInitialScannedCurrentRoot, "首次设置根目录需扫描");

            // 持久化与换根重置
            cfg.MarkInitialScanDone();
            string cfgFile = Path.Combine(tmp, "cfg.txt");
            cfg.Save(cfgFile);
            var loaded = Settings.Load(cfgFile);
            Eq(root, loaded.InitialScanRoot, "InitialScanRoot 持久化");
            Eq(true, loaded.HasInitialScannedCurrentRoot, "重启后同一根目录不再扫描");
            loaded.RootDir = root.ToUpperInvariant() + "\\";
            Eq(true, loaded.HasInitialScannedCurrentRoot, "大小写和末尾斜杠不影响判断");
            loaded.ChangeRootDir(Path.Combine(tmp, "root2"));
            Eq(false, loaded.HasInitialScannedCurrentRoot, "更换根目录后重新扫描");

            // 剪枝：发票库 / 导出 / 下载暂存整棵子树不扫描
            string top = CopyTo(f1, root, "a.PDF");
            string deep = CopyTo(f2, root, "旧发票", "8月", "b.pdf");
            CopyTo(f1, cfg.EffectiveArchiveDir, "x", "lib.pdf");
            CopyTo(f1, cfg.EffectiveExportDir, "20260101_000000", "exp.pdf");
            CopyTo(f1, cfg.StagingDir, "tmp.pdf");
            File.WriteAllText(Path.Combine(root, "坏.pdf"), "not a pdf");
            File.WriteAllText(Path.Combine(root, "说明.txt"), "x");
            var found = RootScanner.EnumerateOutsideLibraryPdfs(cfg);
            Eq("a.PDF,b.pdf,坏.pdf", string.Join(",", found.Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal)), "排除发票库/导出/下载暂存");
            Eq(0, RootScanner.EnumerateOutsideLibraryPdfs(new Settings()).Count, "未设根目录不扫描");

            // 扫描统计；只扫描（用户选「否」）不改动任何文件
            string before = Snapshot(root);
            var progress = new List<int>();
            var scan = await RootScanner.ScanOutsideLibraryAsync(cfg, (d, total) => { lock (progress) progress.Add(d * 100 + total); });
            Eq(2, scan.Count, "识别发票数");
            Eq(1, scan.Unrecognized, "无法识别数");
            Eq(68.00m, scan.TotalAmount, "合计金额");
            Eq(true, progress.Contains(3) && progress.Contains(303), "进度从 0 到总数");
            string prompt = scan.FormatPromptSummary();
            Eq(true, prompt.Contains("2 张") && prompt.Contains("68.00 元") && prompt.Contains(A.BuyerName + "_" + A.BuyerTaxId) && prompt.Contains("1 个发票文件无法识别"), "弹窗概要");
            Eq(before, Snapshot(root), "扫描和取消导入时文件系统无变化");

            // 取消扫描：开始前、进行中
            foreach (bool midway in new[] { false, true })
            {
                var cts = new System.Threading.CancellationTokenSource();
                if (!midway) cts.Cancel();
                bool cancelled = false;
                try { await RootScanner.ScanOutsideLibraryAsync(cfg, (d, total) => cts.Cancel(), cts.Token); }
                catch (OperationCanceledException) { cancelled = true; }
                Eq(true, cancelled, midway ? "扫描中途可取消" : "扫描开始前可取消");
            }
            Eq(before, Snapshot(root), "取消扫描时文件系统无变化");

            // 确认导入：归档、记录；拒绝回收则保留原文件
            var history = new InvoiceHistory(Path.Combine(tmp, "history.tsv"));
            ImportSummary sum;
            using (var importer = new MainImporter(cfg, history))
                sum = await RootScanner.ImportAsync(importer, scan);
            Eq(2, sum.Imported.Count, "确认后导入");
            Eq(true, sum.Imported.All(i => Settings.IsSameOrUnder(i.Target, cfg.EffectiveArchiveDir)), "归档到发票库");
            Eq(true, sum.Imported.Any(i => Path.GetFileName(Path.GetDirectoryName(i.Target)) == A.BuyerName + "_" + A.BuyerTaxId), "按 抬头_税号 归档");
            Eq(true, history.FindImportByNumber(A.Number) != null, "写入导入记录");
            Eq(0, MainImporter.SelectRecyclableSources(sum.LocalOrganized, cfg.RootDir).Count, "拖拽导入的回收范围仍不含根目录内文件");
            var deleted = new List<string>();
            Eq(0, RootScanner.RecycleImportedSources(sum, cfg, c => false, deleted.Add), "拒绝回收");
            Eq(0, deleted.Count, "拒绝后不删除");
            var asked = new List<string>();
            int n = RootScanner.RecycleImportedSources(sum, cfg, c => { asked.AddRange(c.Select(i => i.Source)); return true; }, deleted.Add);
            Eq(2, n, "确认后回收发票库外原文件");
            Eq(true, asked.Contains(top) && asked.Contains(deep) && deleted.Count == 2, "回收对象为扫描到的原文件");

            // 门禁：已导出过的发票不再导入，也不进入回收候选
            var history2 = new InvoiceHistory(Path.Combine(tmp, "history2.tsv"));
            history2.RecordExport(new[] { InvoiceParser.Parse(top) }, "测试");
            var cfg2 = new Settings();
            cfg2.ChangeRootDir(Path.Combine(tmp, "root3"));
            string exported = CopyTo(f1, cfg2.RootDir, "again.pdf");
            var scan2 = await RootScanner.ScanOutsideLibraryAsync(cfg2);
            ImportSummary sum2;
            using (var importer = new MainImporter(cfg2, history2))
                sum2 = await RootScanner.ImportAsync(importer, scan2);
            Eq(1, sum2.Blocked.Count, "门禁拦截已导出发票");
            Eq(0, sum2.Imported.Count, "拦截后不归档");
            bool confirmAsked = false;
            Eq(0, RootScanner.RecycleImportedSources(sum2, cfg2, c => confirmAsked = true, deleted.Add), "拦截项不回收");
            Eq(false, confirmAsked, "无可回收文件时不询问");
            Eq(true, File.Exists(exported), "拦截项原文件保留");
        }
        finally { try { Directory.Delete(tmp, true); } catch { } }
    }

    /// <summary>主窗口集成：启动时自动扫描，选「否」只保存记录，同一根目录不再询问。</summary>
    static void InitialRootScanUiTests(string f1)
    {
        string tmp = Path.Combine(Path.GetTempPath(), "fp_rootscan_ui_" + Guid.NewGuid().ToString("N"));
        string savedConfig = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, Settings.FileName);
        try
        {
            var cfg = new Settings();
            cfg.ChangeRootDir(Path.Combine(tmp, "root"));
            CopyTo(f1, cfg.RootDir, "old.pdf");
            string before = Snapshot(cfg.RootDir);
            var history = new InvoiceHistory(Path.Combine(tmp, "history.tsv"));
            for (int run = 1; run <= 2; run++)
            {
                int asked = 0, found = 0;
                using (var form = new MainForm(cfg, history))
                {
                    form.StartPosition = FormStartPosition.Manual;
                    form.Location = new System.Drawing.Point(-4000, -4000);
                    form.ShowInTaskbar = false;
                    form.ConfirmRootImport = r => { asked++; found = r.Count; return false; };
                    form.Show();
                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    // 第二次启动不应询问，固定等待一小段时间
                    while (watch.ElapsedMilliseconds < (run == 1 ? 20000 : 1000) && asked == 0)
                    {
                        Application.DoEvents();
                        System.Threading.Thread.Sleep(20);
                    }
                    form.Close();
                }
                Eq(run == 1 ? 1 : 0, asked, "第 " + run + " 次启动询问次数");
                if (run == 1) Eq(1, found, "启动扫描发现的发票数");
                Eq(true, Settings.Load(savedConfig).HasInitialScannedCurrentRoot, "已保存初始化扫描记录");
            }
            Eq(before, Snapshot(cfg.RootDir), "选「否」后文件系统无变化");
            Eq(0, history.GetAll().Count, "选「否」后无导入记录");
        }
        finally
        {
            try { File.Delete(savedConfig); } catch { }
            try { Directory.Delete(tmp, true); } catch { }
        }
    }

    /// <summary>内置公司列表（内部版 internal\companies.txt 的格式）。</summary>
    static void CompanyListTests()
    {
        var l = Settings.ParseCompanies("﻿# 注释\r\n甲公司|TAX1\r\n\r\n乙|公司|TAX2\n 丙公司 \n");
        Eq(3, l.Count, "内置公司条数");
        Eq("甲公司", l[0].Key, "内置公司名"); Eq("TAX1", l[0].Value, "内置公司税号");
        Eq("乙|公司", l[1].Key, "名称含竖线"); Eq("TAX2", l[1].Value, "名称含竖线的税号");
        Eq("丙公司", l[2].Key, "无税号"); Eq("", l[2].Value, "无税号为空");
        Eq(0, Settings.ParseCompanies(null).Count, "无内置公司");

        // 配置查找：exe 旁的 PiaoMate.config 优先于 %APPDATA%\PiaoMate\PiaoMate.config
        string tmp = Path.Combine(Path.GetTempPath(), "pm_cfgname_" + Guid.NewGuid().ToString("N"));
        string exeDir = Path.Combine(tmp, "exe"), appData = Path.Combine(tmp, "appdata");
        Directory.CreateDirectory(exeDir); Directory.CreateDirectory(Path.Combine(appData, "PiaoMate"));
        Eq(null, Settings.FindConfig(exeDir, appData), "没有配置");
        string roam = Path.Combine(appData, "PiaoMate", "PiaoMate.config"); File.WriteAllText(roam, "Phone=1");
        Eq(roam, Settings.FindConfig(exeDir, appData), "读取 %APPDATA% 配置");
        string portable = Path.Combine(exeDir, "PiaoMate.config"); File.WriteAllText(portable, "Phone=2");
        Eq(portable, Settings.FindConfig(exeDir, appData), "便携配置优先");
        Eq("2", Settings.Load(portable).Phone, "配置内容可读");

        // AddCompany：新增、去重、补全税号、持久化往返
        var cfg = new Settings();
        Eq(Settings.AddCompanyResult.Invalid, cfg.AddCompany("", "TAX1"), "AddCompany 空名称无效");
        Eq(Settings.AddCompanyResult.Added, cfg.AddCompany("示例科技有限公司", "91110000MA00000001"), "AddCompany 首次新增");
        Eq(Settings.AddCompanyResult.Exists, cfg.AddCompany("其他名称", "91110000ma00000001"), "AddCompany 同税号去重（忽略大小写）");
        Eq(Settings.AddCompanyResult.Added, cfg.AddCompany("无税号公司", ""), "AddCompany 新增无税号公司");
        Eq(Settings.AddCompanyResult.Exists, cfg.AddCompany("无税号公司", ""), "AddCompany 同名无税号去重");
        Eq(Settings.AddCompanyResult.Updated, cfg.AddCompany("无税号公司", "91110000MA00000002"), "AddCompany 同名补全税号");
        Eq("91110000MA00000002", cfg.Companies[1].Value, "AddCompany 税号已补全");
        string savedCfg = Path.Combine(tmp, "added_companies.config");
        cfg.Save(savedCfg);
        var loadedCfg = Settings.Load(savedCfg);
        Eq(2, loadedCfg.Companies.Count, "AddCompany 持久化往返条数");
        Eq("示例科技有限公司", loadedCfg.Companies[0].Key, "AddCompany 持久化公司1名称");
        Eq("91110000MA00000002", loadedCfg.Companies[1].Value, "AddCompany 持久化公司2税号");

        // MainForm 右键添加到公司抬头筛选下拉框：更新下拉项、保留自定义选中、忽略无效与重复项
        var prevSyncCtx = System.Threading.SynchronizationContext.Current;
        try
        {
            var uiCfg = new Settings { CompanyChoice = "custom" };
            var uiHist = new InvoiceHistory(Path.Combine(tmp, "ui_hist.tsv"));
            var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
            using (var form = new MainForm(uiCfg, uiHist))
            {
                var cmb = (ComboBox)typeof(MainForm).GetField("cmbCompany", flags).GetValue(form);
                var lv = (ListView)typeof(MainForm).GetField("lv", flags).GetValue(form);
                Eq(true, lv.ContextMenuStrip.Items.Cast<ToolStripItem>().Any(i => i.Text == "添加到公司抬头筛选"), "主窗口表格右键菜单包含添加到公司抬头筛选");
                Eq(2, cmb.Items.Count, "初始无备选公司：不筛选 + 自定义");
                Eq(1, cmb.SelectedIndex, "初始选中自定义");

                var inv1 = new Invoice { Ok = true, BuyerName = "示例科技有限公司", BuyerTaxId = "91110000MA00000001" };
                var inv2 = new Invoice { Ok = true, BuyerName = "测试企业有限公司", BuyerTaxId = "91110000MA00000002" };
                var invBad = new Invoice { Ok = false, BuyerName = "坏发票", BuyerTaxId = "BAD" };
                int changed = form.AddCompaniesToFilter(new[] { inv1, inv2, inv1, invBad }, persist: false);
                Eq(2, changed, "批量添加去重并忽略无效发票");
                Eq(4, cmb.Items.Count, "下拉框更新为 不筛选 + 2家公司 + 自定义");
                Eq("示例科技有限公司", cmb.Items[1].ToString(), "下拉框含公司1");
                Eq("测试企业有限公司", cmb.Items[2].ToString(), "下拉框含公司2");
                Eq(3, cmb.SelectedIndex, "添加后仍保持选中自定义");
                Eq(0, form.AddCompaniesToFilter(new[] { inv1 }, persist: false), "重复添加返回 0");
            }
        }
        finally
        {
            System.Threading.SynchronizationContext.SetSynchronizationContext(prevSyncCtx);
        }

        Directory.Delete(tmp, true);
    }

    /// <summary>下载窗口：导入本地 PDF 后，行的悬停信息含发票概要，且能取到整理后的文件（打开所在目录用）。</summary>
    static void DownloadListUiTests(string f1)
    {
        string tmp = Path.Combine(Path.GetTempPath(), "fp_dlui_" + Guid.NewGuid().ToString("N"));
        string src = Path.Combine(tmp, "原始.pdf"); Directory.CreateDirectory(tmp); File.Copy(f1, src);
        var cfg = new Settings { ArchiveDir = Path.Combine(tmp, "归档") };
        var hist = new InvoiceHistory(Path.Combine(tmp, "history.tsv"));
        var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static;
        using (var form = new DownloadForm(cfg, hist))
        {
            form.Show();
            typeof(DownloadForm).GetMethod("AddFiles", flags).Invoke(form, new object[] { new[] { src } });
            var lv = (System.Windows.Forms.ListView)typeof(DownloadForm).GetField("lv", flags).GetValue(form);
            var until = DateTime.Now.AddSeconds(20);
            while (DateTime.Now < until && !lv.Items[0].SubItems[1].Text.StartsWith("已整理")) { System.Windows.Forms.Application.DoEvents(); System.Threading.Thread.Sleep(20); }
            Eq("已整理", lv.Items[0].SubItems[1].Text, "下载列表整理状态");
            string tip = lv.Items[0].ToolTipText;
            Eq(true, lv.ShowItemToolTips, "下载列表启用悬停");
            Eq(true, tip.Contains("发票金额：34.92 元") && tip.Contains("税号：" + SampleInvoice.A.BuyerTaxId) && tip.Contains("发票号码：" + SampleInvoice.A.Number), "悬停含金额税号发票号");
            Eq(true, tip.Contains("文件：" + cfg.ArchiveDir) && tip.Contains("原文件：" + src), "悬停含整理后路径和原文件");
            var job = lv.Items[0].Tag;
            var arr = Array.CreateInstance(job.GetType(), 1); arr.SetValue(job, 0);
            var files = ((IEnumerable<string>)typeof(DownloadForm).GetMethod("DoneFiles", flags).Invoke(null, new object[] { arr })).ToList();
            Eq(1, files.Count, "可打开所在目录的文件数");
            Eq(true, files.Count == 1 && files[0].StartsWith(cfg.ArchiveDir) && File.Exists(files[0]), "所在目录指向整理后文件");
            Eq(true, File.Exists(src), "导入的原文件保留");
            var menu = lv.ContextMenuStrip.Items.Cast<System.Windows.Forms.ToolStripItem>().Select(i => i.Text).ToList();
            Eq(true, menu.Contains("打开所在目录并选中") && menu.Contains("复制文件地址") && menu.Contains("显示二维码（用微信扫）"), "下载列表右键菜单");
            form.Close();
        }
        Directory.Delete(tmp, true);
    }

    /// <summary>诺诺网适配：短链跳转到 printQrcode 页，POST 接口取 PDF 地址。数据为虚构样例。</summary>
    static async System.Threading.Tasks.Task NuonuoTests(string f1)
    {
        var none = System.Threading.CancellationToken.None;
        var page = new Uri("https://nnfp.jss.com.cn/scan-invoice/printQrcode?paramList=91110000TEST0000X!!!1234567890!false&aliView=true&shortLinkSource=1&wxApplet=0");
        Eq(true, SiteAdapter.Find(page) is NuonuoAdapter, "识别诺诺网页面");
        Eq(null, SiteAdapter.Find(new Uri("https://nnfp.jss.com.cn/about")), "诺诺网其他页面不匹配");
        Eq(null, SiteAdapter.Find(new Uri("https://example.com/printQrcode?paramList=1")), "其他域名不匹配");

        byte[] pdf = File.ReadAllBytes(f1);
        string route = "INVOICE_TEMPLATE_VIEW", status = "0000";
        var posts = new List<string>();
        Func<Uri, System.Threading.CancellationToken, System.Threading.Tasks.Task<FetchResult>> get = (u, ct) =>
        {
            FetchResult r;
            if (u.AbsoluteUri == "https://nnfp.jss.com.cn/a8nTEST")
                r = new FetchResult { FinalUri = page, ContentType = "text/html; charset=utf-8", Body = System.Text.Encoding.UTF8.GetBytes("<!doctype html><div id=app></div><script src=/scan-invoice/js/index.js></script>") };
            else if (u.AbsoluteUri == "https://inv.jss.com.cn/fp2/TESTTOKEN.pdf")
                r = new FetchResult { FinalUri = u, ContentType = "application/pdf", Body = pdf };
            else throw new Exception("404");
            return System.Threading.Tasks.Task.FromResult(r);
        };
        Func<Uri, IDictionary<string, string>, Uri, System.Threading.CancellationToken, System.Threading.Tasks.Task<FetchResult>> post = (u, form, referer, ct) =>
        {
            posts.Add(u.AbsoluteUri + "|" + form["paramList"] + "|" + (referer != null ? referer.AbsolutePath : ""));
            string json = "{\"status\":\"" + status + "\",\"msg\":" + (status == "0000" ? "null" : "\"订单不存在\"") + ",\"routeView\":\"" + route + "\",\"data\":{\"invoiceSimpleVo\":{\"buyername\":\"测试公司\",\"fphm\":\"00000000000000000001\"," +
                          "\"url\":\"https://inv.jss.com.cn/fp2/TESTTOKEN.pdf\",\"imgUrl\":\"https://inv.jss.com.cn/fp2/TESTTOKEN.jpg\",\"ofdDownloadUrl\":\"https://inv.jss.com.cn/fp2/TESTTOKEN.ofd\"}}}";
            return System.Threading.Tasks.Task.FromResult(new FetchResult { FinalUri = u, ContentType = "application/json;charset=utf-8", Body = System.Text.Encoding.UTF8.GetBytes(json) });
        };
        string dir = Path.Combine(Path.GetTempPath(), "fp_nn_" + Guid.NewGuid().ToString("N"));
        var o = await new Downloader(get, post).FromText("https://nnfp.jss.com.cn/a8nTEST", dir, none);
        Eq(1, o.Pdfs.Count, "诺诺网短链自动下载PDF");
        Eq(true, o.Pdfs.Count == 1 && Downloader.IsPdf(File.ReadAllBytes(o.Pdfs[0])) && o.Pdfs[0].EndsWith("TESTTOKEN.pdf"), "诺诺网PDF保存");
        Eq("https://nnfp.jss.com.cn/scan2/getIvcDetailShow.do|91110000TEST0000X!!!1234567890!false|/scan-invoice/printQrcode", posts.FirstOrDefault(), "诺诺网接口与参数");

        route = "VALID_CODE_VIEW"; posts.Clear();
        o = await new Downloader(get, post).FromText("https://nnfp.jss.com.cn/a8nTEST", dir, none);
        Eq(true, !o.Ok && o.NeedsBrowser && o.Message.StartsWith("【诺诺网】") && o.Message.Contains("验证码"), "诺诺网需验证码");

        route = "INVOICE_STATUS_VIEW";
        o = await new Downloader(get, post).FromText("https://nnfp.jss.com.cn/a8nTEST", dir, none);
        Eq(true, !o.Ok && o.NeedsBrowser && o.Message.Contains("尚未开具完成"), "诺诺网未开具");

        status = "9999"; route = "";
        o = await new Downloader(get, post).FromText("https://nnfp.jss.com.cn/a8nTEST", dir, none);
        Eq(true, !o.Ok && o.Message.Contains("订单不存在"), "诺诺网平台错误提示");

        // 未适配平台的提示带域名
        Func<Uri, System.Threading.CancellationToken, System.Threading.Tasks.Task<FetchResult>> other = (u, ct) =>
            System.Threading.Tasks.Task.FromResult(new FetchResult { FinalUri = u, ContentType = "text/html", Body = System.Text.Encoding.UTF8.GetBytes("<div id=app></div>") });
        o = await new Downloader(other, post).FromText("https://fp.unknown-platform.cn/s/abc", dir, none);
        Eq(true, !o.Ok && o.Message.Contains("fp.unknown-platform.cn") && o.Message.Contains("尚未专门适配"), "未适配平台提示");
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
    }

    static IEnumerable<System.Windows.Forms.Control> AllControls(System.Windows.Forms.Control c)
    {
        foreach (System.Windows.Forms.Control x in c.Controls)
        {
            yield return x;
            foreach (var y in AllControls(x)) yield return y;
        }
    }

    /// <summary>诺诺网订单扫码开票页（k.do → scan-invoice/?paramList=QY_ORDER…）：按订单状态处理。数据为虚构样例，不联网。</summary>
    static async System.Threading.Tasks.Task NuonuoOrderTests(string f1)
    {
        var none = System.Threading.CancellationToken.None;
        const string shortUrl = "https://nnfp.jss.com.cn/invoice/scan/k.do?s=TEST01!!0123456789ABCDEF";
        var page = new Uri("https://nnfp.jss.com.cn/scan-invoice/?paramList=QY_ORDER%21%21%21%21%21%21%21TEST01%21%210123456789ABCDEF");
        Eq("QY_ORDER", NuonuoAdapter.OrderModel(page), "诺诺订单页开票模式");
        Eq(true, SiteAdapter.Find(page) is NuonuoAdapter, "识别诺诺订单开票页");
        Eq(null, SiteAdapter.Find(new Uri("https://nnfp.jss.com.cn/scan-invoice/?paramList=UNKNOWN!!x")), "未知开票模式不匹配");
        Eq(null, SiteAdapter.Find(new Uri("https://evilnuonuo.com/scan-invoice/?paramList=QY_ORDER!!x")), "订单页拒绝伪造域名");

        byte[] pdf = File.ReadAllBytes(f1);
        string view = "", list = "";
        var posts = new List<string>();
        Func<Uri, System.Threading.CancellationToken, System.Threading.Tasks.Task<FetchResult>> get = (u, ct) =>
        {
            FetchResult r;
            if (u.AbsoluteUri == new Uri(shortUrl).AbsoluteUri)
                r = new FetchResult { FinalUri = page, ContentType = "text/html; charset=utf-8", Body = System.Text.Encoding.UTF8.GetBytes("<!doctype html><div id=app></div><script src=/scan-invoice/js/index.js></script>") };
            else if (u.AbsoluteUri == "https://inv.jss.com.cn/fp2/ORDERTOKEN.pdf")
                r = new FetchResult { FinalUri = u, ContentType = "application/pdf", Body = pdf };
            else throw new Exception("404");
            return System.Threading.Tasks.Task.FromResult(r);
        };
        const string template = "{\"status\":\"0000\",\"routeView\":\"INVOICE_TEMPLATE_VIEW\",\"data\":{\"invoiceSimpleVo\":{\"url\":\"https://inv.jss.com.cn/fp2/ORDERTOKEN.pdf\"}}}";
        Func<Uri, IDictionary<string, string>, Uri, System.Threading.CancellationToken, System.Threading.Tasks.Task<FetchResult>> post = (u, form, referer, ct) =>
        {
            string json;
            if (u.AbsolutePath == "/scan2/QY/offline/index.do")
            {
                posts.Add("index|" + form["paramList"]);
                json = "{\"status\":\"0000\",\"msg\":null,\"routeView\":\"" + view + "\",\"data\":{\"invoiceId\":\"INV0001\",\"saleTaxNum\":\"91110000MA00000001\"" + (list.Length > 0 ? ",\"list\":[" + list + "]" : "") + "}}";
            }
            else if (u.AbsolutePath == "/scan2/validateForGetIvcDetail.do")
            {
                posts.Add("valid|" + form["sid"] + "|" + form["buyerName"] + "|" + form["ifBuyerNameCheckPage"]);
                json = form["buyerName"] == "示例科技有限公司" ? template : "{\"status\":\"9999\",\"msg\":\"发票抬头验证失败\",\"routeView\":null,\"data\":null}";
            }
            else throw new Exception("404");
            return System.Threading.Tasks.Task.FromResult(new FetchResult { FinalUri = u, ContentType = "application/json;charset=utf-8", Body = System.Text.Encoding.UTF8.GetBytes(json) });
        };
        string dir = Path.Combine(Path.GetTempPath(), "fp_nno_" + Guid.NewGuid().ToString("N"));
        Func<string[], Downloader> dl = names => new Downloader(get, post) { BuyerNames = () => names };

        // 未开票：需要在浏览器中填写抬头提交（不代替用户提交）
        view = "MAKE_INVOICE_VIEW";
        var o = await dl(new[] { "示例科技有限公司" }).FromText(shortUrl, dir, none);
        Eq(true, !o.Ok && o.NeedsBrowser && o.Message.Contains("填写抬头"), "诺诺订单页未开票转浏览器");
        Eq("index|QY_ORDER!!!!!!!TEST01!!0123456789ABCDEF", posts.FirstOrDefault(), "诺诺订单查询接口与参数");
        Eq(false, posts.Any(x => x.StartsWith("valid|")), "未开票时不调用其他接口");

        // 要求验证抬头：依次用配置的公司抬头尝试
        view = "VALID_BUYER_NAME_VIEW"; posts.Clear();
        o = await dl(new[] { "另一家示例公司", "示例科技有限公司" }).FromText(shortUrl, dir, none);
        Eq(1, o.Pdfs.Count, "诺诺订单页验证抬头后下载");
        Eq("valid|INV0001|另一家示例公司|true;valid|INV0001|示例科技有限公司|true", string.Join(";", posts.Where(x => x.StartsWith("valid|"))), "依次尝试配置抬头");

        posts.Clear();
        o = await dl(new[] { "另一家示例公司" }).FromText(shortUrl, dir, none);
        Eq(true, !o.Ok && o.NeedsBrowser && o.Message.Contains("均不匹配"), "配置抬头均不匹配时转浏览器");
        o = await dl(new string[0]).FromText(shortUrl, dir, none);
        Eq(true, !o.Ok && o.Message.Contains("未配置公司抬头"), "未配置抬头时的提示");

        // 开票失败：显示平台原因与销售方电话，不引导去浏览器
        view = "INVOICE_STATUS_VIEW";
        list = "{\"saleName\":\"示例餐饮有限公司\",\"saleTaxNum\":\"91110000MA00000002\",\"invoiceStatus\":\"2\",\"invoiceStatusMsg\":\"开票失败\",\"failMsg\":\"销方开票服务暂不可用\",\"invoiceId\":\"INV0002\",\"buyerName\":\"示例科技有限公司\",\"salePhone\":\"010-00000000\"}";
        o = await dl(new[] { "示例科技有限公司" }).FromText(shortUrl, dir, none);
        Eq(true, !o.Ok && !o.NeedsBrowser && o.Message.Contains("销方开票服务暂不可用") && o.Message.Contains("010-00000000") && !o.Message.Contains("浏览器"), "诺诺订单开票失败提示");

        // 正在开具
        list = "{\"saleName\":\"示例餐饮有限公司\",\"invoiceStatus\":\"0\",\"invoiceStatusMsg\":\"开票中\",\"invoiceId\":\"INV0003\"}";
        o = await dl(new[] { "示例科技有限公司" }).FromText(shortUrl, dir, none);
        Eq(true, !o.Ok && !o.NeedsBrowser && o.Message.Contains("开票中") && o.Message.Contains("稍后"), "诺诺订单开具中提示");

        // 已开具：按订单中的抬头取发票
        list = "{\"saleName\":\"示例餐饮有限公司\",\"saleTaxNum\":\"91110000MA00000002\",\"invoiceStatus\":\"1\",\"invoiceStatusMsg\":\"开票成功\",\"invoiceId\":\"INV0004\",\"buyerName\":\"示例科技有限公司\"}";
        posts.Clear();
        o = await dl(new string[0]).FromText(shortUrl, dir, none);
        Eq(1, o.Pdfs.Count, "诺诺订单已开具自动下载");
        Eq("valid|INV0004|示例科技有限公司|false", posts.FirstOrDefault(x => x.StartsWith("valid|")), "已开具按订单抬头查看");

        // 主窗口路由：未开票 → 内置浏览器（保留原短链），开票失败 → 不支持并给出原因
        string tmp = Path.Combine(Path.GetTempPath(), "fp_nnor_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmp);
        using (var router = new InputRouter(new InvoiceHistory(Path.Combine(tmp, "history.tsv")), get, post))
        {
            view = "MAKE_INVOICE_VIEW"; list = "";
            var item = (await router.RouteText(shortUrl, none)).Single();
            Eq(true, item.Kind == RouteKind.IssueInBrowser && item.Url == shortUrl, "订单开票页路由到内置浏览器");
            view = "INVOICE_STATUS_VIEW";
            list = "{\"saleName\":\"示例餐饮有限公司\",\"invoiceStatus\":\"2\",\"failMsg\":\"销方开票服务暂不可用\",\"invoiceId\":\"INV0002\"}";
            item = (await router.RouteText(shortUrl, none)).Single();
            Eq(true, item.Kind == RouteKind.Unsupported && item.Reason.Contains("销方开票服务暂不可用"), "订单开票失败路由为不支持并说明原因");
        }

        // 网址返回 404：提示改用微信扫码，不再引导去浏览器
        Func<Uri, System.Threading.CancellationToken, System.Threading.Tasks.Task<FetchResult>> notFound = (u, ct) => { throw new Exception("服务器返回 404 Not Found"); };
        o = await new Downloader(notFound, post).FromText("https://fp.example.com/order?ddh=1", dir, none);
        Eq(true, !o.Ok && o.Message.Contains("微信扫码") && !o.Message.Contains("在浏览器打开"), "404 提示改用微信扫码");
        using (var router = new InputRouter(new InvoiceHistory(Path.Combine(tmp, "history.tsv")), notFound, post))
        {
            var item = (await router.RouteText("https://fp.example.com/order?ddh=1", none)).Single();
            Eq(true, item.Kind == RouteKind.Unsupported && item.Reason.Contains("微信扫码"), "主窗口 404 提示改用微信扫码");
        }
        using (var importer = new MainImporter(new Settings { RootDir = tmp }, new InvoiceHistory(Path.Combine(tmp, "history.tsv")), notFound, post))
        {
            var sum = await importer.ImportText("https://fp.example.com/order?ddh=1", none);
            Eq("https://fp.example.com/order?ddh=1", string.Join("|", sum.WeChatOnlyUrls), "汇总中列出只能微信扫码的链接");
            // 主要用法：拖入二维码图片文件
            string png = Path.Combine(tmp, "微信小程序码.png");
            using (var q = QrEncoder.Encode("https://fp.example.com/order?ddh=2")) q.Save(png, System.Drawing.Imaging.ImageFormat.Png);
            sum = await importer.ImportFiles(new[] { png }, none);
            Eq("https://fp.example.com/order?ddh=2", string.Join("|", sum.WeChatOnlyUrls), "拖入图片时列出只能微信扫码的链接");
        }
        using (var importer = new MainImporter(new Settings { RootDir = tmp }, new InvoiceHistory(Path.Combine(tmp, "history.tsv")), get, post))
        {
            view = "INVOICE_STATUS_VIEW";
            var sum = await importer.ImportText(shortUrl, none);
            Eq(0, sum.WeChatOnlyUrls.Count, "其他失败不算只能微信扫码");
        }
        // 复制到剪贴板的二维码能被重新识别出原网址
        using (var b = QrEncoder.Encode(shortUrl)) Eq(shortUrl, QrDecoder.Decode(b).FirstOrDefault(), "生成的二维码可还原网址");
        // 微信扫码窗口：直接显示二维码，最多显示 MaxCodes 个，扫出来就是原网址
        var many = Enumerable.Range(1, WeChatQrForm.MaxCodes + 2).Select(i => "https://fp.example.com/order?ddh=" + i).ToList();
        using (var f = WeChatQrForm.Create(many))
        {
            var pics = AllControls(f).OfType<System.Windows.Forms.PictureBox>().ToList();
            Eq(WeChatQrForm.MaxCodes, pics.Count, "微信扫码窗口最多显示的二维码个数");
            using (var b = new System.Drawing.Bitmap(pics[0].Image)) Eq(many[0], QrDecoder.Decode(b).FirstOrDefault(), "窗口中的二维码可扫出原网址");
            Eq(true, AllControls(f).Any(c => c.Text.Contains("还有 2 个未显示")), "超出部分有提示");
            Eq(WeChatQrForm.MaxCodes, AllControls(f).OfType<System.Windows.Forms.Button>().Count(b => b.Text == "复制二维码"), "每个二维码都有复制按钮");
        }
        Directory.Delete(tmp, true);
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
    }

    /// <summary>更新日志：仓库 CHANGELOG.md 格式正确，当前版本已记录；软件内显示的文本转换正确。</summary>
    static void ChangelogTests(string repo)
    {
        string md = File.ReadAllText(Path.Combine(repo, "CHANGELOG.md"));
        var vers = System.Text.RegularExpressions.Regex.Matches(md, @"(?m)^## \[(\d+\.\d+\.\d+)\] - \d{4}-\d{2}-\d{2}\s*$").Cast<System.Text.RegularExpressions.Match>().Select(m => m.Groups[1].Value).ToList();
        Eq(vers.Count, vers.Distinct().Count(), "更新日志版本号不重复");
        string csproj = File.ReadAllText(Path.Combine(repo, "src", "PiaoMate.csproj"));
        string cur = System.Text.RegularExpressions.Regex.Match(csproj, "<Version>([\\d.]+)</Version>").Groups[1].Value;
        Eq(true, vers.Contains(cur), "更新日志含当前版本 v" + cur);
        Eq(true, vers.Select(v => new Version(v)).SequenceEqual(vers.Select(v => new Version(v)).OrderByDescending(v => v)), "更新日志按版本从新到旧");
        Eq(1, System.Text.RegularExpressions.Regex.Matches(md, @"(?m)^## \[未发布\]").Count, "更新日志有一个「未发布」");

        string sample = "# 更新日志\n\n说明\n\n## [未发布]\n\n## [1.2.0] - 2026-01-02\n\n### 新增\n- 支持 `A`\n\n## [1.1.0] - 2026-01-01\n- 旧\n";
        Eq("v1.2.0 - 2026-01-02\r\n【新增】\r\n  · 支持 A\r\n\r\nv1.1.0 - 2026-01-01\r\n  · 旧", ChangelogForm.Text(sample), "更新日志显示文本");
        Eq(true, ChangelogForm.Text("## [未发布]\n### 修复\n- x\n").StartsWith("未发布"), "未发布有内容时显示");

        // 免责声明：嵌入 exe，首次启动须同意；同意的版本保存在配置中
        string dis = DisclaimerForm.Raw();
        Eq(File.ReadAllText(Path.Combine(repo, "docs", "免责声明.md"), System.Text.Encoding.UTF8).Replace("\r\n", "\n").TrimStart('﻿'), dis.Replace("\r\n", "\n").TrimStart('﻿'), "免责声明已嵌入 exe 且与 docs 一致");
        string disText = DisclaimerForm.Text(dis);
        Eq(true, disText.Contains("非真实发票") && disText.Contains("与本软件作者及贡献者无关"), "免责声明含关键内容");
        Eq(false, disText.Contains("**") || disText.Contains("`") || disText.Contains("# "), "免责声明去掉 Markdown 标记");
        Eq("1. 甲 乙\r\n\r\n2. 丙", DisclaimerForm.Text("# 标题\n\n1. **甲** `乙`\n2. 丙\n"), "免责声明显示文本");
        Eq(true, DisclaimerForm.NeedsConfirm(new Settings()), "未同意时需确认");
        string dcp = Path.Combine(Path.GetTempPath(), "fp_cfg_dis_" + Guid.NewGuid().ToString("N") + ".txt");
        new Settings { DisclaimerAccepted = DisclaimerForm.Version }.Save(dcp);
        Eq(false, DisclaimerForm.NeedsConfirm(Settings.Load(dcp)), "同意后不再确认");
        new Settings { DisclaimerAccepted = "0" }.Save(dcp);
        Eq(true, DisclaimerForm.NeedsConfirm(Settings.Load(dcp)), "免责声明版本更新后重新确认");
        File.Delete(dcp);
    }

    /// <summary>百望云：用虚构参数与模拟接口验证（不联网）。</summary>
    static async System.Threading.Tasks.Task BaiwangTests(string f1)
    {
        var none = System.Threading.CancellationToken.None;
        const string P = "0A1B2C3D4E5F60718293A4B5C6D7E8F9";
        var page = new Uri("https://pis.baiwang.com/smkp-vue/previewInvoiceAllEle?param=" + P);
        Eq(true, SiteAdapter.Find(page) is BaiwangAdapter, "识别百望云页面");
        Eq(null, SiteAdapter.Find(new Uri("https://pis.baiwang.com/smkp-vue/previewInvoiceAllEle")), "百望云无参数不匹配");
        Eq(P, BaiwangAdapter.Param(new Uri("https://pis.baiwang.com/smkp-vue/previewInvoiceAllEle?code=x&state=" + Uri.EscapeDataString("f=" + P + "&from=weChatCardPackage"))), "百望云从 state 取参数");

        byte[] pdf = File.ReadAllBytes(f1);
        string mode = "ok";
        var posts = new List<string>(); var gets = new List<string>();
        Func<Uri, System.Threading.CancellationToken, System.Threading.Tasks.Task<FetchResult>> get = (u, ct) =>
        {
            gets.Add(u.AbsoluteUri);
            FetchResult r;
            if (u.AbsoluteUri == "https://u.baiwang.com/sTEST")
                r = new FetchResult { FinalUri = page, ContentType = "text/html", Body = System.Text.Encoding.UTF8.GetBytes("<!DOCTYPE html><title>扫码开票</title><div id=app></div>") };
            else if (u.AbsoluteUri == "https://fp.baiwang.com/format/d?d=TESTPDF" || (mode == "nourl" && u.AbsolutePath == "/bwmg/mix/bw/downloadFormat"))
                r = new FetchResult { FinalUri = u, ContentType = "application/pdf", Body = pdf };
            else throw new Exception("404");
            return System.Threading.Tasks.Task.FromResult(r);
        };
        Func<Uri, IDictionary<string, string>, Uri, System.Threading.CancellationToken, System.Threading.Tasks.Task<FetchResult>> post = (u, form, referer, ct) =>
        {
            posts.Add(u.AbsoluteUri + "|" + form[SiteContext.RawBodyKey]);
            string json = mode == "fail" ? "{\"success\":false,\"errorCode\":\"0\",\"message\":\"发票不存在\",\"data\":[null]}"
                : "{\"success\":true,\"total\":\"0\",\"data\":[{\"invoiceID\":\"X1\",\"buyerName\":\"测试公司\",\"invoiceTypeCode\":\"02\",\"eInvoiceUrl\":" +
                  (mode == "nourl" ? "null" : "\"https://fp.baiwang.com/format/d?d=TESTPDF\"") + "}]}";
            return System.Threading.Tasks.Task.FromResult(new FetchResult { FinalUri = u, ContentType = "application/json", Body = System.Text.Encoding.UTF8.GetBytes(json) });
        };
        string dir = Path.Combine(Path.GetTempPath(), "fp_bw_" + Guid.NewGuid().ToString("N"));
        var o = await new Downloader(get, post).FromText("https://u.baiwang.com/sTEST", dir, none);
        Eq(1, o.Pdfs.Count, "百望云自动下载PDF");
        Eq("https://pis.baiwang.com/bwmg/mix/bw/previewInvoiceQd|" + P, posts.FirstOrDefault(), "百望云接口与参数");

        mode = "nourl"; gets.Clear();
        o = await new Downloader(get, post).FromText("https://u.baiwang.com/sTEST", dir, none);
        Eq(1, o.Pdfs.Count, "百望云无地址时走下载按钮接口");
        Eq(true, gets.Any(g => g.Contains("downloadFormat?param=" + P + "&formatType=PDF")), "百望云下载接口参数");

        mode = "fail";
        o = await new Downloader(get, post).FromText("https://u.baiwang.com/sTEST", dir, none);
        Eq(true, !o.Ok && o.NeedsBrowser && o.Message.StartsWith("【百望云】") && o.Message.Contains("发票不存在"), "百望云平台错误提示");
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
    }

    static void OrganizerTests(string f1, string f2)
    {
        var a = InvoiceParser.Parse(f1);
        Eq("示例科技有限公司_91110000MA00000001", Organizer.FolderName(a), "整理文件夹名");
        Eq("34.92_示例科技有限公司_91110000MA00000001_26110000000000000001_20260827.pdf", Organizer.FileName(a), "整理文件名");
        Eq("个人_张三", Organizer.FolderName(new Invoice { BuyerName = "个人/张三", Ok = true }), "无税号+非法字符");
        Eq("100.00_某公司_123.pdf", Organizer.FileName(new Invoice { Number = "123", BuyerName = "某公司", Amount = 100m, Ok = true }), "含发票号");
        Eq("100.00_某公司.pdf", Organizer.FileName(new Invoice { BuyerName = "某公司", Amount = 100m, Ok = true }), "无日期");

        string tmp = Path.Combine(Path.GetTempPath(), "fp_org_" + Guid.NewGuid().ToString("N"));
        string src = Path.Combine(tmp, "src"), arc = Path.Combine(tmp, "归档");
        Directory.CreateDirectory(Path.Combine(src, "sub"));
        string s1 = Path.Combine(src, "a.pdf"), s2 = Path.Combine(src, "sub", "b.pdf"), s3 = Path.Combine(src, "a_copy.pdf"), bad = Path.Combine(src, "坏.pdf");
        File.Copy(f1, s1); File.Copy(f2, s2); File.Copy(f1, s3); File.WriteAllText(bad, "not a pdf");
        var invs = new[] { s1, s2, s3, bad }.Select(InvoiceParser.Parse).ToList();
        var res = Organizer.Organize(invs, arc);
        string t1 = Path.Combine(arc, "示例科技有限公司_91110000MA00000001", "34.92_示例科技有限公司_91110000MA00000001_26110000000000000001_20260827.pdf");
        string t2 = Path.Combine(arc, "示例（北京）贸易有限公司_91110000MA00000002", "33.08_示例（北京）贸易有限公司_91110000MA00000002_26110000000000000002_20261111.pdf");
        Eq(true, File.Exists(t1) && File.Exists(t2), "整理后文件存在");
        Eq("已复制", res[0].Status, "状态已复制"); Eq("已存在相同文件", res[2].Status, "重复发票不再复制");
        Eq(true, res[2].Verified, "重复发票视为已归档");
        Eq(false, res[3].Verified, "无法识别不整理"); Eq(true, res[3].Status.StartsWith("跳过"), "无法识别跳过");
        Eq(1, Directory.GetFiles(Path.GetDirectoryName(t1), "*.pdf").Length, "重复只存一份");
        Eq(true, File.Exists(s1) && File.Exists(s2) && File.Exists(s3), "整理不改动原文件");

        // 同名但内容不同 → 加序号
        string other = Path.Combine(src, "other.pdf"); File.Copy(f1, other);
        File.AppendAllText(other, "\n% changed");
        var inv4 = InvoiceParser.Parse(other);
        var r4 = Organizer.Organize(new[] { inv4 }, arc);
        Eq(true, r4[0].Target.EndsWith("_20260827(2).pdf"), "同名不同内容加序号");

        // 源文件在整理后被修改 → 不删除
        File.AppendAllText(s3, "\n% modified after organize");
        int n = Organizer.DeleteSources(res, p => File.Delete(p));
        Eq(2, n, "只删除已校验的原文件");
        Eq(false, File.Exists(s1) || File.Exists(s2), "原文件已删除");
        Eq(true, File.Exists(s3) && File.Exists(bad), "被修改/未识别的不删");
        Eq(true, File.Exists(t1) && File.Exists(t2), "归档副本保留");
        Eq(0, Organizer.DeleteSources(res, p => File.Delete(p)), "重复删除为0");

        // 未识别放入 _未识别
        var r5 = Organizer.Organize(new[] { InvoiceParser.Parse(bad) }, arc, includeUnknown: true);
        Eq(true, r5[0].Verified && File.Exists(Path.Combine(arc, Organizer.UnknownFolder, "坏.pdf")), "未识别放入_未识别");
        Organizer.WriteIndex(res, DateTime.Now);
        Eq(true, File.ReadAllText(Path.Combine(Path.GetDirectoryName(t1), "清单.txt")).Contains("26110000000000000001"), "分类清单");
        Directory.Delete(tmp, true);
    }

    static System.Drawing.Bitmap Qr(string text, int size, int canvas = 0)
    {
        var w = new ZXing.BarcodeWriter { Format = ZXing.BarcodeFormat.QR_CODE, Options = new ZXing.Common.EncodingOptions { Width = size, Height = size, Margin = 2 } };
        var q = w.Write(text);
        if (canvas == 0) return q;
        var b = new System.Drawing.Bitmap(canvas, canvas * 2 / 3);
        using (var g = System.Drawing.Graphics.FromImage(b))
        {
            g.Clear(System.Drawing.Color.WhiteSmoke);
            g.DrawString("截图里的其他文字 发票信息", new System.Drawing.Font("Microsoft YaHei", 18), System.Drawing.Brushes.Black, 10, 10);
            g.DrawImage(q, canvas / 2, canvas / 4);
        }
        q.Dispose();
        return b;
    }

    static byte[] Png(System.Drawing.Bitmap b) { using (var ms = new MemoryStream()) { b.Save(ms, System.Drawing.Imaging.ImageFormat.Png); return ms.ToArray(); } }

    static async System.Threading.Tasks.Task DownloaderTests(string f1)
    {
        var none = System.Threading.CancellationToken.None;
        Eq(2, Downloader.ExtractUrls("链接：https://a.com/x?id=1，另一个 http://b.cn/p.pdf。").Count, "提取网址");
        Eq("https://a.com/x?id=1", Downloader.ExtractUrls("链接：https://a.com/x?id=1，另一个")[0], "网址去掉中文标点");
        string vq = Downloader.DescribeVerifyQr("01,32,,26110000000000000001,34.92,20260827,,1A2B,");
        Eq(true, vq != null && vq.Contains("26110000000000000001") && vq.Contains("34.92") && vq.Contains("2026-08-27"), "查验二维码说明");
        Eq(null, Downloader.DescribeVerifyQr("https://a.com"), "网址不是查验码");

        var baseUri = new Uri("https://fp.example.com/h5/view?id=9");
        var c = Downloader.ExtractCandidates("<link href='/s.css'><a href=\"/api/download?id=9&amp;type=pdf\">下载PDF</a><a href='/about'>关于</a>", baseUri);
        Eq(1, c.Count, "候选只含下载链接");
        Eq("https://fp.example.com/api/download?id=9&type=pdf", c.Count > 0 ? c[0].AbsoluteUri : "", "相对链接+&amp;");
        c = Downloader.ExtractCandidates("<meta http-equiv=\"refresh\" content=\"0;url=https://x.cn/inv/abc\">", baseUri);
        Eq("https://x.cn/inv/abc", c.Count > 0 ? c[0].AbsoluteUri : "", "meta refresh");
        c = Downloader.ExtractCandidates("<script>window.location.href='/m/inv?c=1';var u=\"https:\\/\\/cdn.x.cn\\/f\\/1.pdf\";</script>", baseUri);
        Eq("https://cdn.x.cn/f/1.pdf", c.Count > 0 ? c[0].AbsoluteUri : "", "JSON转义的pdf优先");
        Eq(true, c.Any(u => u.AbsoluteUri == "https://fp.example.com/m/inv?c=1"), "location.href");

        // 二维码识别
        using (var b = Qr("https://fp.example.com/s/AbC123", 300)) Eq("https://fp.example.com/s/AbC123", QrDecoder.Decode(b).FirstOrDefault(), "二维码识别");
        using (var b = Qr("https://fp.example.com/s/small", 120, 1500)) Eq("https://fp.example.com/s/small", QrDecoder.Decode(b).FirstOrDefault(), "截图中的小二维码");
        using (var b = new System.Drawing.Bitmap(200, 200)) Eq(0, QrDecoder.Decode(b).Count, "空白图无二维码");
        // 手机对着屏幕拍：叠加每 4 像素一道的半透明网格模拟屏幕像素纹理，原尺寸识别失败，须缩小后识别（图片小于 1200 像素也要试）
        using (var q = Qr("https://fp.example.com/scan-invoice/?paramList=QY_ORDER!!!!!!!TEST01!!0123456789ABCDEF", 600))
        using (var b = new System.Drawing.Bitmap(q.Width, q.Height))
        {
            using (var g = System.Drawing.Graphics.FromImage(b))
            using (var pen = new System.Drawing.Pen(System.Drawing.Color.FromArgb(120, 255, 255, 255), 1))
            {
                g.DrawImage(q, 0, 0, q.Width, q.Height);
                for (int x = 0; x < b.Width; x += 4) g.DrawLine(pen, x, 0, x, b.Height);
                for (int y = 0; y < b.Height; y += 4) g.DrawLine(pen, 0, y, b.Width, y);
            }
            Eq("https://fp.example.com/scan-invoice/?paramList=QY_ORDER!!!!!!!TEST01!!0123456789ABCDEF", QrDecoder.Decode(b).FirstOrDefault(), "带屏幕纹理的翻拍二维码");
        }

        // 模拟网络：短链 → 跳转后的 H5 页面 → pdf 链接
        byte[] pdf = File.ReadAllBytes(f1);
        byte[] qrPng; using (var b = Qr("https://s.example.com/q/1", 240)) qrPng = Png(b);
        var calls = new List<string>();
        Func<Uri, System.Threading.CancellationToken, System.Threading.Tasks.Task<FetchResult>> fake = (u, ct) =>
        {
            calls.Add(u.AbsoluteUri);
            FetchResult r;
            switch (u.AbsoluteUri)
            {
                case "https://s.example.com/q/1":
                    r = new FetchResult { FinalUri = new Uri("https://fp.example.com/h5/view?id=9"), ContentType = "text/html; charset=utf-8",
                        Body = System.Text.Encoding.UTF8.GetBytes("<html><a href='/css/a.css'></a><a class='btn' href=\"/api/file?id=9&fmt=pdf\">下载</a><a href='/api/file?id=9&fmt=ofd'>OFD</a></html>") }; break;
                case "https://fp.example.com/api/file?id=9&fmt=pdf":
                    r = new FetchResult { FinalUri = u, ContentType = "application/octet-stream", FileName = "发票9.pdf", Body = pdf }; break;
                case "https://img.example.com/qr.png":
                    r = new FetchResult { FinalUri = u, ContentType = "image/png", Body = qrPng }; break;
                case "https://wx.example.com/need-wechat":
                    r = new FetchResult { FinalUri = u, ContentType = "text/html", Body = System.Text.Encoding.UTF8.GetBytes("<html>请在微信客户端打开链接</html>") }; break;
                default: throw new Exception("404");
            }
            return System.Threading.Tasks.Task.FromResult(r);
        };
        var dl = new Downloader(fake);
        string dir = Path.Combine(Path.GetTempPath(), "fp_dl_" + Guid.NewGuid().ToString("N"));
        var o = await dl.FromText("https://s.example.com/q/1", dir, none);
        Eq(1, o.Pdfs.Count, "跟随页面下载pdf");
        Eq(true, o.Pdfs.Count == 1 && Path.GetFileName(o.Pdfs[0]) == "发票9.pdf" && File.ReadAllBytes(o.Pdfs[0]).Length == pdf.Length, "pdf保存");
        Eq(false, calls.Any(x => x.Contains(".css") || x.Contains("ofd")), "不访问css/ofd");

        o = await new Downloader(fake).FromText("看图 https://img.example.com/qr.png", dir, none);
        Eq(1, o.Pdfs.Count, "图片链接→二维码→pdf");

        using (var b = Qr("https://s.example.com/q/1", 200, 1200)) o = await new Downloader(fake).FromImage(b, dir, none);
        Eq(1, o.Pdfs.Count, "粘贴截图→下载");

        o = await dl.FromText("https://wx.example.com/need-wechat", dir, none);
        Eq(false, o.Ok, "需手动下载"); Eq("https://wx.example.com/need-wechat", o.OpenUrl, "提供浏览器链接"); Eq(true, o.Message.Contains("手动"), "手动提示");
        o = await dl.FromText("https://none.example.com/x", dir, none);
        Eq(true, !o.Ok && o.Message.Contains("404"), "访问失败提示");
        using (var b = Qr("01,32,,26110000000000000001,34.92,20260827,,1A2B,", 250)) o = await dl.FromImage(b, dir, none);
        Eq(true, !o.Ok && o.Message.Contains("查验二维码"), "查验二维码提示");

        // 下载后自动整理
        var res = Organizer.Organize(new[] { InvoiceParser.Parse(Directory.GetFiles(dir, "发票9.pdf")[0]) }, Path.Combine(dir, "归档"), true);
        Eq(true, res[0].Verified && res[0].Target.EndsWith("34.92_示例科技有限公司_91110000MA00000001_26110000000000000001_20260827.pdf"), "下载后整理");
        Directory.Delete(dir, true);
    }

    /// <summary>主窗口列顺序：默认顺序、名称、调整与持久化。</summary>
    static void ColumnOrderTests()
    {
        var lv = new System.Windows.Forms.ListView { View = System.Windows.Forms.View.Details, AllowColumnReorder = true };
        lv.Columns.Add(new System.Windows.Forms.ColumnHeader { Name = "chk", Text = "" });
        lv.Columns.Add(new System.Windows.Forms.ColumnHeader { Name = "number", Text = "发票号" });
        lv.Columns.Add(new System.Windows.Forms.ColumnHeader { Name = "amount", Text = "发票金额" });
        lv.Columns.Add(new System.Windows.Forms.ColumnHeader { Name = "date", Text = "开票日期" });
        lv.Columns.Add(new System.Windows.Forms.ColumnHeader { Name = "buyer", Text = "公司抬头(购买方)" });
        lv.Columns.Add(new System.Windows.Forms.ColumnHeader { Name = "tax", Text = "税号" });
        lv.Columns.Add(new System.Windows.Forms.ColumnHeader { Name = "dir", Text = "所在目录" });
        lv.Columns.Add(new System.Windows.Forms.ColumnHeader { Name = "item", Text = "项目名称" });
        lv.Columns.Add(new System.Windows.Forms.ColumnHeader { Name = "file", Text = "文件名 / 状态" });
        Eq("number,amount,date,buyer,tax,dir,item,file", MainForm.GetColumnOrder(lv), "默认列顺序");
        MainForm.ApplyColumnOrder(lv, "date,number,amount,unknown_col");
        Eq(0, lv.Columns[0].DisplayIndex, "勾选列固定首位");
        Eq("date,number,amount,buyer,tax,dir,item,file", MainForm.GetColumnOrder(lv), "恢复列顺序并补齐剩余列");
        lv.Dispose();
    }

    static void DialogLayoutTests()
    {
        string historyPath = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "history.tsv");
        var history = new InvoiceHistory(historyPath);
        var settings = new Settings { ArchiveDir = new string('a', 300) };
        using (var organize = new OrganizeForm(settings, "", history))
        using (var download = new DownloadForm(settings, history))
        using (var records = new HistoryForm(history))
        {
            foreach (var form in new Form[] { organize, download, records })
            {
                var handle = form.Handle;
                var root = (TableLayoutPanel)form.Controls[0];
                var table = (TableLayoutPanel)root.GetControlFromPosition(0, 0);
                var input = table.Controls.OfType<TextBox>().First();
                var list = root.Controls.OfType<ListView>().Single();
                input.Text = new string('a', 300);
                var status = form == organize
                    ? root.GetControlFromPosition(0, 3).Controls.OfType<Label>().Single()
                    : root.Controls.OfType<Label>().Last();
                status.Text = new string('字', 300);
                int inputWidth = input.Width, listWidth = list.Width;
                form.Width = form.MinimumSize.Width;
                Eq(true, input.Width > 0 && input.Width < inputWidth, form.Text + "输入框随窗口收缩");
                Eq(true, list.Width < listWidth, form.Text + "列表随窗口收缩");
                foreach (Control row in root.Controls)
                {
                    Eq(true, root.ClientRectangle.Contains(row.Bounds), form.Text + "行位于窗口内");
                    foreach (Control control in row.Controls)
                    {
                        if (control is Button || control is CheckBox)
                            Eq(true, row.ClientRectangle.Contains(control.Bounds), form.Text + "操作可见：" + control.Text);
                    }
                }
                if (form == download)
                {
                    var actions = root.Controls.OfType<FlowLayoutPanel>().Single();
                    Eq(true, actions.Controls.Cast<Control>().Select(button => button.Top).Distinct().Count() > 1,
                        "下载发票操作按钮在窄窗口换行");
                }
            }
        }
    }

    /// <summary>导入导出记录、14个月保留期、性能与去重拦截。</summary>
    static void HistoryAndDedupTests(string f1, string f2)
    {
        string tmp = Path.Combine(Path.GetTempPath(), "fp_hist_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmp);
        string hp = Path.Combine(tmp, "history.tsv");
        DateTime now = new DateTime(2026, 11, 26, 10, 0, 0);
        var hist = new InvoiceHistory(hp, now);
        var a = InvoiceParser.Parse(f1);
        var b = InvoiceParser.Parse(f2);

        // 1. 记录导入与过期清理（14 个月）
        hist.RecordImport(a, "整理", Organizer.Hash(f1), now.AddMonths(-15)); // 超过 14 个月
        hist.RecordImport(b, "整理", Organizer.Hash(f2), now.AddMonths(-13)); // 14 个月内
        var hist2 = new InvoiceHistory(hp, now);
        Eq(null, hist2.FindImport(a), "超过14个月的记录自动清理");
        Eq(true, hist2.FindImport(b) != null, "14个月内的记录保留");
        Eq(1, hist2.Count, "过期清理后条数");
        hist2.ReloadIfChanged(now.AddMonths(2));
        Eq(0, hist2.Count, "运行期间跨过保留期后清理记录");

        // 2. 整理去重与已导出拦截（即使本地已无归档文件）
        string src = Path.Combine(tmp, "src"), arc = Path.Combine(tmp, "arc");
        Directory.CreateDirectory(src);
        string s1 = Path.Combine(src, "a1.pdf"), s1dup = Path.Combine(src, "a1_dup.pdf");
        File.Copy(f1, s1); File.Copy(f1, s1dup);
        var h3 = new InvoiceHistory(Path.Combine(tmp, "h3.tsv"), now);
        var r1 = Organizer.Organize(new[] { InvoiceParser.Parse(s1) }, arc, false, h3, "整理");
        Eq("已复制", r1[0].Status, "首次整理成功");
        Eq(true, h3.FindImport(a) != null, "整理后写入导入记录");

        // 删除归档文件后，仅有导入记录而无导出记录时允许重新导入归档（且不重复堆积导入记录）
        File.Delete(r1[0].Target);
        int countBeforeReimport = h3.Count;
        var r2 = Organizer.Organize(new[] { InvoiceParser.Parse(s1dup) }, arc, false, h3, "整理");
        Eq(true, !r2[0].Blocked && r2[0].Verified && File.Exists(r2[0].Target), "仅导入未导出时允许重新导入");
        Eq(countBeforeReimport, h3.Count, "重新导入已有完整记录的发票不重复堆积导入记录");

        // 导出记录拦截再次导入
        h3.RecordExport(new[] { b }, "20261126_100000", now);
        string s2 = Path.Combine(src, "b1.pdf"); File.Copy(f2, s2);
        var r3 = Organizer.Organize(new[] { InvoiceParser.Parse(s2) }, arc, false, h3, "下载");
        Eq(true, r3[0].Blocked && !r3[0].Verified && r3[0].Status.Contains("导出过"), "已导出发票禁止再次导入");

        // 3. 匹配候选过滤：排除已导出 & 列表内同发票号去重
        var aDup = InvoiceParser.Parse(s1dup);
        int skExp, skDup;
        var cands = MainForm.FilterMatchCandidates(new[] { a, aDup, b }, h3, out skExp, out skDup);
        Eq(1, cands.Count, "匹配候选去重并排除已导出");
        Eq(1, skExp, "排除已导出计数");
        Eq(1, skDup, "列表重复去重计数");

        var noNumber = new Invoice { Path = s1, FileName = "a1.pdf", Ok = true };
        var noNumberCopy = new Invoice { Path = s1dup, FileName = "a1_dup.pdf", Ok = true };
        var hashHistory = new InvoiceHistory(Path.Combine(tmp, "hash.tsv"), now);
        cands = MainForm.FilterMatchCandidates(new[] { noNumber, noNumberCopy }, hashHistory, out skExp, out skDup);
        Eq(1, cands.Count, "无发票号的相同文件只匹配一次");
        hashHistory.RecordExport(new[] { noNumber }, "导出", now);
        cands = MainForm.FilterMatchCandidates(new[] { noNumberCopy }, hashHistory, out skExp, out skDup);
        Eq(0, cands.Count, "无发票号的已导出文件按哈希排除");

        // 4. 性能：5000 条记录写入、加载与查重应在 1 秒内
        string perfPath = Path.Combine(tmp, "perf.tsv");
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var perfHist = new InvoiceHistory(perfPath, now);
        var batch = new List<Tuple<Invoice, string>>();
        for (int i = 0; i < 5000; i++)
            batch.Add(Tuple.Create(new Invoice { Number = "261100000000000" + i.ToString("D5"), Amount = 10m + i * 0.01m, BuyerName = "示例公司", BuyerTaxId = "91110000MA00000001", Date = now.Date, Ok = true }, ""));
        perfHist.RecordImports(batch, "批量", now);
        var perfLoad = new InvoiceHistory(perfPath, now);
        Eq(5000, perfLoad.Count, "5000条记录加载完整");
        Eq(true, perfLoad.FindImportByNumber("26110000000000004999") != null, "5000条O(1)查重命中");
        sw.Stop();
        Eq(true, sw.ElapsedMilliseconds < 2000, "5000条读写查重耗时可控(" + sw.ElapsedMilliseconds + "ms)");

        Directory.Delete(tmp, true);
    }

    /// <summary>输入路由：文件、二维码图片、网址、多行文字、剪贴板与历史门禁。全部虚构数据，模拟网络。</summary>
    static async System.Threading.Tasks.Task InputRouterTests(string repo, string f1, string f2)
    {
        string tmp = Path.Combine(Path.GetTempPath(), "fp_route_" + Guid.NewGuid().ToString("N"));
        string folder = Path.Combine(tmp, "文件夹");
        Directory.CreateDirectory(folder);
        try
        {
            const string Down = "https://fp.example.test/h5/down";
            const string Issue = "https://fp.example.test/h5/apply";
            const string Direct = "https://fp.example.test/f/direct.pdf";
            const string QrImage = "https://img.example.test/qr.png";
            const string Verify = "01,32,,26110000000000000001,34.92,20260827,,1A2B,";
            const string Nuonuo = "https://nnfp.jss.com.cn/scan-invoice/printQrcode?paramList=";
            byte[] pdf1 = File.ReadAllBytes(f1);
            byte[] qrIssue; using (var q = Qr(Issue, 240)) qrIssue = Png(q);

            var calls = new List<string>();
            Func<Uri, System.Threading.CancellationToken, System.Threading.Tasks.Task<FetchResult>> get = (u, ct) =>
            {
                calls.Add(u.AbsoluteUri);
                Func<string, FetchResult> html = body => new FetchResult { FinalUri = u, ContentType = "text/html; charset=utf-8", Body = System.Text.Encoding.UTF8.GetBytes(body) };
                FetchResult r;
                if (u.AbsoluteUri == Down) r = html("<a href=\"/api/file?id=1&fmt=pdf\">下载</a>");
                else if (u.AbsoluteUri == Issue) r = html("<form><input name=title><button>提交开票</button></form>");
                else if (u.AbsoluteUri == Direct) r = new FetchResult { FinalUri = u, ContentType = "application/pdf", FileName = "direct.pdf", Body = pdf1 };
                else if (u.AbsoluteUri == QrImage) r = new FetchResult { FinalUri = u, ContentType = "image/png", Body = qrIssue };
                else if (u.AbsoluteUri == "https://fp.example.test/ofd-only") r = html("<a href='/api/download?type=ofd'>下载</a>");
                else if (u.AbsoluteUri == "https://fp.example.test/a.ofd") r = new FetchResult { FinalUri = u, ContentType = "application/octet-stream", FileName = "a.ofd", Body = SampleInvoice.A.BuildOfd() };
                else if (u.AbsoluteUri == "https://fp.example.test/jump-apply") r = html("<meta http-equiv=\"refresh\" content=\"0;url=/h5/apply\">");
                else if (u.AbsoluteUri == "https://fp.example.test/jump-down") r = html("<script>location.href='/h5/down'</script>");
                else if (u.AbsoluteUri == "https://fp.example.test/jump-dead") r = html("<script>location.replace('/gone')</script><form></form>");
                else if (u.AbsoluteUri == "https://fp.example.test/view?format=xml") r = html("<a href=\"/f/direct.pdf\">下载</a>");
                else if (u.AbsoluteUri == "https://fp.example.test/timeout") throw new System.Threading.Tasks.TaskCanceledException("请求超时");
                else if (u.AbsoluteUri.StartsWith(Nuonuo)) r = html("<div id=app></div>");
                else throw new Exception("404");
                return System.Threading.Tasks.Task.FromResult(r);
            };
            Func<Uri, IDictionary<string, string>, Uri, System.Threading.CancellationToken, System.Threading.Tasks.Task<FetchResult>> post = (u, form, referer, ct) =>
            {
                string json = form["paramList"] == "OK"
                    ? "{\"status\":\"0000\",\"routeView\":\"INVOICE_TEMPLATE_VIEW\",\"data\":{\"invoiceSimpleVo\":{\"url\":\"https://inv.jss.com.cn/fp2/TESTTOKEN.pdf\"}}}"
                    : "{\"status\":\"0000\",\"routeView\":\"VALID_CODE_VIEW\"}";
                return System.Threading.Tasks.Task.FromResult(new FetchResult { FinalUri = u, ContentType = "application/json", Body = System.Text.Encoding.UTF8.GetBytes(json) });
            };

            var history = new InvoiceHistory(Path.Combine(tmp, "history.tsv"));
            var router = new InputRouter(history, get, post);

            // 本地文件与文件夹
            string notInvoice = Path.Combine(tmp, "说明.pdf");
            var builder = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
            var font = builder.AddStandard14Font(UglyToad.PdfPig.Fonts.Standard14Fonts.Standard14Font.Helvetica);
            builder.AddPage(UglyToad.PdfPig.Content.PageSize.A4).AddText("not an invoice", 12, new UglyToad.PdfPig.Core.PdfPoint(40, 700), font);
            File.WriteAllBytes(notInvoice, builder.Build());
            string broken = Path.Combine(tmp, "损坏.pdf"); File.WriteAllText(broken, "not a pdf");
            string other = Path.Combine(tmp, "备注.txt"); File.WriteAllText(other, "hello");
            string missing = Path.Combine(tmp, "不存在.pdf");

            var res = await router.RouteFiles(new[] { f1, notInvoice, broken, other, missing, folder });
            Eq("OrganizePdf,Unsupported,Unsupported,Unsupported,Unsupported,ScanFolder", string.Join(",", res.Select(x => x.Kind)), "文件路由分类");
            Eq(true, res[0].Invoice != null && res[0].Invoice.Number == SampleInvoice.A.Number && res[0].Path == f1, "发票 PDF 带解析结果");
            Eq(GateState.None, res[0].Gate, "新发票无门禁");
            Eq(true, res[1].Reason.Contains("不是可识别的发票"), "非发票 PDF 原因");
            Eq(true, res[2].Reason.Contains("不是可识别的发票"), "损坏 PDF 原因");
            Eq(true, res[3].Reason.Contains("图片或 PDF"), "其他文件原因");
            Eq(true, res[4].Reason.Contains("不存在"), "不存在路径原因");
            Eq(folder, res[5].Path, "文件夹路径");
            Eq(0, calls.Count, "本地文件不访问网络");

            // 二维码图片
            Func<string, string, string> qrFile = (name, content) =>
            {
                string p = Path.Combine(tmp, name);
                using (var q = Qr(content, 240)) File.WriteAllBytes(p, Png(q));
                return p;
            };
            string pngDown = qrFile("down.png", Down), pngIssue = qrFile("issue.png", Issue);
            string pngVerify = qrFile("verify.png", Verify), pngPath = qrFile("path.png", f1);
            string blank = Path.Combine(tmp, "blank.png");
            using (var empty = new System.Drawing.Bitmap(200, 200)) File.WriteAllBytes(blank, Png(empty));

            res = await router.RouteFiles(new[] { pngDown, pngIssue, blank, pngVerify, pngPath });
            Eq("DownloadUrl,IssueInBrowser,Unsupported,Unsupported,Unsupported", string.Join(",", res.Select(x => x.Kind)), "二维码图片路由分类");
            Eq(true, res[0].Url == Down && res[0].Path == pngDown, "下载二维码的网址与图片路径");
            Eq(Issue, res[1].Url, "开票二维码网址");
            Eq(true, res[2].Reason.Contains("未识别到二维码"), "无二维码图片原因");
            Eq(true, res[3].Reason.Contains("查验二维码"), "查验二维码原因");
            Eq(true, res[4].Reason.Contains("不是网址"), "二维码中的本地路径不访问");
            using (var q = Qr(Issue, 240)) res = await router.RouteImage(q);
            Eq(true, res.Count == 1 && res[0].Kind == RouteKind.IssueInBrowser && res[0].Url == Issue && res[0].Source == "图片", "Bitmap 二维码路由");
            using (var empty = new System.Drawing.Bitmap(200, 200)) res = await router.RouteImage(empty);
            Eq(RouteKind.Unsupported, res.Single().Kind, "Bitmap 无二维码");

            // 网址
            Func<string, System.Threading.Tasks.Task<RouteItem>> one = async url => (await router.RouteText(url)).Single();
            Eq(RouteKind.DownloadUrl, (await one(Down)).Kind, "下载页");
            Eq(RouteKind.IssueInBrowser, (await one(Issue)).Kind, "开票页");
            var item = await one(Direct);
            Eq(true, item.Kind == RouteKind.DownloadUrl && item.Invoice != null && item.Invoice.Ok && item.Invoice.Path == "" && item.Gate == GateState.None, "PDF 直链带解析结果");
            item = await one(QrImage);
            Eq(true, item.Kind == RouteKind.IssueInBrowser && item.Url == Issue && item.Source == QrImage, "图片链接中的开票二维码");
            Eq(RouteKind.DownloadUrl, (await one(Nuonuo + "OK")).Kind, "适配器返回 PDF");
            item = await one(Nuonuo + "CODE");
            Eq(true, item.Kind == RouteKind.IssueInBrowser && item.Reason.Contains("【诺诺网】") && item.Reason.Contains("验证码"), "适配器需要浏览器");
            item = await one("https://fp.example.test/ofd-only");
            Eq(RouteKind.DownloadUrl, item.Kind, "页面只有 OFD 改为可下载分类");
            item = await one("https://fp.example.test/a.ofd");
            Eq(true, item.Kind == RouteKind.DownloadUrl && item.Invoice != null && item.Invoice.Ok && item.Invoice.Number == SampleInvoice.A.Number, "OFD 直链可下载并带解析结果");
            item = await one("https://none.example.test/x");
            Eq(true, item.Kind == RouteKind.Unsupported && item.Reason.Contains("404"), "访问失败原因");
            item = await one("https://fp.example.test/timeout");
            Eq(true, item.Kind == RouteKind.Unsupported && item.Reason.Contains("超时"), "请求超时不中断路由");
            item = await one("https://fp.example.test/jump-apply");
            Eq(true, item.Kind == RouteKind.IssueInBrowser && item.Url == "https://fp.example.test/jump-apply", "跳转到开票页");
            Eq(RouteKind.DownloadUrl, (await one("https://fp.example.test/jump-down")).Kind, "跳转到下载页");
            Eq(RouteKind.IssueInBrowser, (await one("https://fp.example.test/jump-dead")).Kind, "跳转目标打不开时仍用浏览器");
            Eq(RouteKind.DownloadUrl, (await one("https://fp.example.test/view?format=xml")).Kind, "网址参数含 xml 的网页按页面内容判断");
            Eq(1, (await router.RouteText(f1 + "\n" + f1.ToUpperInvariant())).Count, "本地路径去重不区分大小写");
            var cancel = new System.Threading.CancellationTokenSource(); cancel.Cancel();
            bool cancelled = false;
            try { await router.RouteText(Down, cancel.Token); } catch (OperationCanceledException) { cancelled = true; }
            Eq(true, cancelled, "调用方取消时抛出");

            // 多行混合文本
            res = await router.RouteText("您的发票：" + Down + " 开票请点 " + Issue + "\r\n\r\n\"" + f1 + "\"\r\n" + folder + "\n谢谢惠顾\n" + Verify + "\n" + missing + "\n" + Down);
            Eq("DownloadUrl,IssueInBrowser,OrganizePdf,ScanFolder,Unsupported,Unsupported,Unsupported", string.Join(",", res.Select(x => x.Kind)), "多行混合文本分类且去重");
            Eq(true, res[5].Reason.Contains("查验二维码"), "文本中的查验内容");
            Eq(0, (await router.RouteText("  \r\n ")).Count, "空白文本无结果");

            // 剪贴板
            res = await router.RouteClipboard(new ClipboardInput { Files = new[] { f1, folder }, Text = Issue });
            Eq("OrganizePdf,ScanFolder", string.Join(",", res.Select(x => x.Kind)), "剪贴板文件优先");
            using (var q = Qr(Down, 240)) res = await router.RouteClipboard(new ClipboardInput { Image = q, Text = Issue });
            Eq(true, res.Single().Url == Down && res[0].Source == "剪贴板图片", "剪贴板图片优先于文字");
            using (var empty = new System.Drawing.Bitmap(200, 200)) res = await router.RouteClipboard(new ClipboardInput { Image = empty, Text = Issue });
            Eq(true, res.Single().Url == Issue, "图片无二维码时用文字中的网址");
            res = await router.RouteClipboard(new ClipboardInput { Text = Issue });
            Eq(RouteKind.IssueInBrowser, res.Single().Kind, "剪贴板文字");
            res = await router.RouteClipboard(new ClipboardInput());
            Eq(true, res.Single().Kind == RouteKind.Unsupported && res[0].Reason.Contains("剪贴板"), "空剪贴板");

            // 历史门禁：路由器创建后写入的记录（含其他实例写入的）应能查到
            var writer = new InvoiceHistory(history.FilePath);
            writer.RecordImport(InvoiceParser.Parse(f1), "整理", Organizer.Hash(f1));
            res = await router.RouteFiles(new[] { f1, f2 });
            Eq(true, res[0].Gate == GateState.Imported && res[0].ImportRecord != null && res[0].ExportRecord == null, "已导入门禁");
            Eq(GateState.None, res[1].Gate, "未记录的发票无门禁");
            item = await one(Direct);
            Eq(GateState.Imported, item.Gate, "PDF 直链也查门禁");
            history.RecordExport(new[] { InvoiceParser.Parse(f2) }, "导出");
            history.RecordExport(new[] { InvoiceParser.Parse(f1) }, "导出");
            res = await router.RouteFiles(new[] { f1, f2 });
            Eq(true, res[0].Gate == GateState.Exported && res[0].ImportRecord != null && res[0].ExportRecord != null, "导入且导出时以已导出为准");
            Eq(true, res[1].Gate == GateState.Exported && res[1].ImportRecord == null, "已导出门禁");

            Eq(false, File.ReadAllText(Path.Combine(repo, "src", "InputRouter.cs")).Contains("Windows.Forms"), "InputRouter 不依赖 WinForms");
        }
        finally { try { Directory.Delete(tmp, true); } catch { } }
    }

    /// <summary>代码质量审计修复回归测试：历史索引一致性、平台域名校验、大额匹配防 OOM、归档原地重扫、配置健壮性。</summary>
    static void AuditFixTests(string f1)
    {
        string tmp = Path.Combine(Path.GetTempPath(), "fp_audit_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmp);
        try
        {
            // 1. InvoiceHistory: FindImport 无发票号哈希回退、外部删除清空内存、写入失败不污染内存
            string s1 = Path.Combine(tmp, "no_num.pdf");
            File.Copy(f1, s1);
            DateTime now = new DateTime(2026, 12, 7, 12, 0, 0);
            string hp = Path.Combine(tmp, "h.tsv");
            var hist = new InvoiceHistory(hp, now);
            var noNum = new Invoice { Path = s1, FileName = "no_num.pdf", Amount = 34.92m, Ok = true };
            hist.RecordImport(noNum, "整理", Organizer.Hash(s1), now);
            Eq(true, hist.FindImport(noNum) != null, "FindImport无发票号回退哈希命中");
            Eq(null, hist.FindImport(null, null), "FindImport空参数返回空");
            Eq(null, hist.FindImport(new Invoice { Path = Path.Combine(tmp, "missing.pdf"), Ok = true }), "FindImport缺失文件安全返回空");

            File.Delete(hp);
            hist.ReloadIfChanged(now);
            Eq(0, hist.Count, "历史文件被外部删除后内存清空");
            Eq(null, hist.FindImport(noNum), "历史文件删除后查重返回空");

            // 磁盘写入失败（目标路径是已存在的目录）不应污染内存索引
            string dirAsFile = Path.Combine(tmp, "readonly_dir");
            Directory.CreateDirectory(dirAsFile);
            var failHist = new InvoiceHistory(dirAsFile, now);
            bool threw = false;
            try { failHist.RecordImport(new Invoice { Number = "26110000000000099999", Amount = 10m, Ok = true }, "测试", "", now); }
            catch (IOException) { threw = true; }
            Eq(true, threw, "历史写入失败抛出IOException");
            Eq(0, failHist.Count, "历史写入失败不污染内存记录");
            Eq(null, failHist.FindImportByNumber("26110000000000099999"), "历史写入失败不污染内存索引");

            // 2. SiteAdapters: 严格域名边界校验，防后缀绕过；空参数、非 HTTP(S) 链接过滤；Baiwang state 含 # 不截断
            Eq(true, SiteAdapter.HostMatches("nnfp.jss.com.cn", "jss.com.cn"), "子域名匹配");
            Eq(true, SiteAdapter.HostMatches("NNFP.JSS.COM.CN", "jss.com.cn"), "子域名大小写不敏感匹配");
            Eq(true, SiteAdapter.HostMatches("nuonuo.com", "nuonuo.com"), "根域名匹配");
            Eq(false, SiteAdapter.HostMatches("evilnuonuo.com", "nuonuo.com"), "拒绝伪造后缀域名");
            Eq(false, SiteAdapter.HostMatches("fakejss.com.cn", "jss.com.cn"), "拒绝伪造jss域名");
            Eq(false, SiteAdapter.HostMatches("evilbaiwang.com", "baiwang.com"), "拒绝伪造百望域名");
            Eq(false, SiteAdapter.HostMatches(null, "nuonuo.com"), "空主机名不匹配");
            Eq(false, SiteAdapter.HostMatches("nuonuo.com", ""), "空域名不匹配");
            Eq(0, SiteAdapter.Query(null).Count, "Query空Uri返回空字典");
            Eq(null, SiteAdapter.Find(null), "Find空Uri返回空");
            Eq(null, SiteAdapter.Find(new Uri("https://evilnuonuo.com/scan-invoice/printQrcode?paramList=1")), "诺诺适配器拒绝伪造域名");
            Eq(null, SiteAdapter.Find(new Uri("https://evilbaiwang.com/smkp-vue/previewInvoiceAllEle?param=ABC")), "百望适配器拒绝伪造域名");
            Eq("XYZ#123", BaiwangAdapter.Param(new Uri("https://pis.baiwang.com/smkp-vue/previewInvoiceAllEle?state=" + Uri.EscapeDataString("f=XYZ#123&from=wx"))), "百望state含井号不截断");

            var nuonuo = new NuonuoAdapter();
            bool postCalled = false;
            var emptyParamRes = nuonuo.Resolve(
                new Uri("https://nnfp.jss.com.cn/scan-invoice/printQrcode?paramList="),
                new SiteContext { Post = (u, form, r, ct) => { postCalled = true; return System.Threading.Tasks.Task.FromResult(new FetchResult()); }, Ct = System.Threading.CancellationToken.None }
            ).GetAwaiter().GetResult();
            Eq(false, postCalled, "诺诺空paramList不发起POST");
            Eq(true, emptyParamRes.NeedsBrowser && emptyParamRes.Message.Contains("缺少必要参数"), "诺诺空paramList返回缺参提示");

            var schemeFilterRes = nuonuo.Resolve(
                new Uri("https://nnfp.jss.com.cn/scan-invoice/printQrcode?paramList=TEST"),
                new SiteContext
                {
                    Post = (u, form, r, ct) => System.Threading.Tasks.Task.FromResult(new FetchResult
                    {
                        FinalUri = u,
                        ContentType = "application/json",
                        Body = System.Text.Encoding.UTF8.GetBytes("{\"status\":\"0000\",\"routeView\":\"INVOICE_TEMPLATE_VIEW\",\"data\":{\"invoiceSimpleVo\":{\"url\":\"file:///C:/secret.pdf\"},\"medicalInvociePdfUrl\":\"https://nnfp.jss.com.cn/download/mock.pdf\"}}")
                    }),
                    Ct = System.Threading.CancellationToken.None
                }
            ).GetAwaiter().GetResult();
            Eq(1, schemeFilterRes.Files.Count, "诺诺过滤非HTTP(S)协议链接");
            Eq("https://nnfp.jss.com.cn/download/mock.pdf", schemeFilterRes.Files[0].AbsoluteUri, "诺诺保留合法HTTPS链接");

            // 3. Downloader: IDisposable 释放与 ContentType 为 null 时的空安全处理
            using (var dlDefault = new Downloader()) { }
            byte[] pdfBytes = File.ReadAllBytes(s1);
            string dlOut = Path.Combine(tmp, "dl_null_ct");
            using (var dl = new Downloader((u, ct) =>
            {
                if (u.AbsoluteUri.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
                    return System.Threading.Tasks.Task.FromResult(new FetchResult { FinalUri = u, ContentType = "application/pdf", Body = pdfBytes });
                return System.Threading.Tasks.Task.FromResult(new FetchResult
                {
                    FinalUri = u,
                    ContentType = null,
                    Body = System.Text.Encoding.UTF8.GetBytes("<html><body><a href=\"https://mock.example.test/inv.pdf\">PDF</a></body></html>")
                });
            }))
            {
                var dlRes = dl.FromText("https://mock.example.test/page", dlOut, System.Threading.CancellationToken.None).GetAwaiter().GetResult();
                Eq(1, dlRes.Pdfs.Count, "Downloader响应ContentType为null时不抛异常并提取PDF");
            }

            // 4. Matcher: null/非正目标与大额目标防 OOM 回退贪心
            Eq(0, Matcher.Find(null, 100).Count, "Matcher空引用返回空");
            Eq(0, Matcher.Find(new long[] { 100, 200 }, 0).Count, "Matcher零目标返回空");
            Eq(0, Matcher.Find(new long[] { 100, 200 }, -50).Count, "Matcher负目标返回空");
            var big = new long[] { 30000000L, 25000000L, 10000000L }; // 30万, 25万, 10万（分）
            var bigRes = Matcher.Find(big, 35000000L);
            Eq(true, bigRes.Count > 0 && Sum(big, bigRes) >= 35000000L, "大额目标回退贪心且满足不少于目标");

            // 5. Organizer: 原地文件在有历史记录及同批重复时仍标记「已在归档位置」且 Verified=false；无效文件名兜底
            string arc = Path.Combine(tmp, "arc");
            var hOrg = new InvoiceHistory(Path.Combine(tmp, "org.tsv"), now);
            var first = Organizer.Organize(new[] { InvoiceParser.Parse(s1) }, arc, false, hOrg, "整理");
            Eq("已复制", first[0].Status, "首次归档成功");
            var inplace = Organizer.Organize(new[] { InvoiceParser.Parse(first[0].Target) }, arc, false, hOrg, "整理");
            Eq("已在归档位置", inplace[0].Status, "有历史记录时原地文件识别为已在归档位置");
            Eq(false, inplace[0].Verified, "原地文件不标记为可删除");
            var invArchived = InvoiceParser.Parse(first[0].Target);
            var sameBatchInplace = Organizer.Organize(new[] { invArchived, invArchived }, arc, false, null, "整理");
            Eq("已在归档位置", sameBatchInplace[0].Status, "无历史时原地文件首次识别为已在归档位置");
            Eq("已在归档位置", sameBatchInplace[1].Status, "同批重复原地文件仍识别为已在归档位置");
            Eq(false, sameBatchInplace[1].Verified, "同批重复原地文件不标记为可删除");
            Eq(Path.Combine(Organizer.UnknownFolder, "未命名.pdf"), Organizer.RelativeTarget(new Invoice { FileName = "...", Ok = false }), "空文件名兜底");

            // 6. Settings: BOM+注释行、DateFrom/DateTo格式解析、超大 CompanyN 溢出不中断后续配置加载、换行符清理
            string badCfg = Path.Combine(tmp, "bad.config");
            File.WriteAllText(badCfg, "\uFEFF   # Comment=Ignored\r\nCompany99999999999999999999=溢出公司|TAX0\r\nCompany1=正常公司|TAX1\r\nDateFrom=2026-02-28\r\nDateTo=2026-03-31\r\nCustomName=自定义抬头\r\nWinW=1200\r\n", System.Text.Encoding.UTF8);
            var loaded = Settings.Load(badCfg);
            Eq(1, loaded.Companies.Count, "溢出CompanyN跳过且不影响有效公司");
            Eq("正常公司", loaded.Companies[0].Key, "有效公司加载成功");
            Eq(new DateTime(2026, 2, 28), loaded.DateFrom, "DateFrom按yyyy-MM-dd解析");
            Eq(new DateTime(2026, 3, 31), loaded.DateTo, "DateTo按yyyy-MM-dd解析");
            Eq("自定义抬头", loaded.CustomName, "溢出后后续配置项仍正常加载");
            Eq(1200, loaded.WinW, "溢出后窗口宽度仍正常加载");

            string nlCfg = Path.Combine(tmp, "nl.config");
            var nlSettings = new Settings { CustomName = "第一行\r\nTarget=999", Target = "100" };
            nlSettings.Companies = new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>("示例公司\r\nWinW=1", "91110000MA00000001\nTarget=888") };
            nlSettings.Save(nlCfg);
            var nlLoaded = Settings.Load(nlCfg);
            Eq("第一行Target=999", nlLoaded.CustomName, "配置保存清理换行防注入");
            Eq("100", nlLoaded.Target, "配置换行清理不污染后续键值");
            Eq("示例公司WinW=1", nlLoaded.Companies[0].Key, "公司名称换行清理防注入");
            Eq("91110000MA00000001Target=888", nlLoaded.Companies[0].Value, "公司税号换行清理防注入");
        }
        finally
        {
            try { Directory.Delete(tmp, true); } catch { }
        }
    }

    /// <summary>主窗口统一导入、门禁拦截、安全回收筛选与确认执行测试。</summary>
    static async System.Threading.Tasks.Task MainImportAndRecycleTests(string f1, string f2)
    {
        string tmp = Path.Combine(Path.GetTempPath(), "fp_mainimp_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmp);
        try
        {
            string rootDir = Path.Combine(tmp, "发票根");
            string outsideDir = Path.Combine(tmp, "桌面外部");
            Directory.CreateDirectory(outsideDir);
            var cfg = new Settings { RootDir = rootDir };
            cfg.EnsureSubDirs();
            var hist = new InvoiceHistory(Path.Combine(tmp, "history.tsv"), new DateTime(2026, 12, 9, 10, 0, 0));

            // 1. 安全回收：根目录内文件不回收
            string insideDir = Path.Combine(rootDir, "待整理");
            Directory.CreateDirectory(insideDir);
            string insidePdf = Path.Combine(insideDir, "in_root.pdf");
            File.Copy(f1, insidePdf);
            var insideOrg = Organizer.Organize(new[] { InvoiceParser.Parse(insidePdf) }, cfg.EffectiveArchiveDir, false, null, "测试");
            Eq(true, insideOrg[0].Verified, "根目录内文件归档校验成功");
            Eq(0, MainImporter.SelectRecyclableSources(insideOrg, rootDir).Count, "根目录内文件不进入回收候选");
            bool confirmCalled = false;
            var deleted = new List<string>();
            int nInside = MainImporter.RecycleVerifiedSources(insideOrg, rootDir, c => { confirmCalled = true; return true; }, p => deleted.Add(p));
            Eq(0, nInside, "根目录内文件不回收");
            Eq(false, confirmCalled, "无候选时不弹窗确认");
            Eq(0, deleted.Count, "根目录内文件不调用删除委托");
            Eq(true, File.Exists(insidePdf), "根目录内源文件保持存在");

            // 2. 安全回收：哈希不一致不回收
            string outMismatch = Path.Combine(outsideDir, "mismatch.pdf");
            File.Copy(f1, outMismatch);
            string fakeTarget = Path.Combine(cfg.EffectiveArchiveDir, "mismatch_target.pdf");
            File.Copy(f2, fakeTarget); // 内容与 outMismatch 不同
            var mismatchItem = new OrganizeItem { Source = outMismatch, Target = fakeTarget, Verified = true, Status = "已复制" };
            Eq(0, MainImporter.SelectRecyclableSources(new[] { mismatchItem }, rootDir).Count, "哈希不一致文件不进入回收候选");
            confirmCalled = false;
            int nMismatch = MainImporter.RecycleVerifiedSources(new[] { mismatchItem }, rootDir, c => { confirmCalled = true; return true; }, p => deleted.Add(p));
            Eq(0, nMismatch, "哈希不一致不回收");
            Eq(false, confirmCalled, "哈希不一致时不询问用户");
            Eq(true, File.Exists(outMismatch), "哈希不一致源文件保留");

            // 3. 安全回收：根目录外且哈希一致，用户拒绝时不回收
            string outRefuse = Path.Combine(outsideDir, "refuse.pdf");
            File.Copy(f1, outRefuse);
            var refuseItem = new OrganizeItem { Source = outRefuse, Target = insideOrg[0].Target, Verified = true, Status = "已复制" };
            Eq(1, MainImporter.SelectRecyclableSources(new[] { refuseItem }, rootDir).Count, "根目录外且哈希一致进入回收候选");
            confirmCalled = false;
            int nRefuse = MainImporter.RecycleVerifiedSources(new[] { refuseItem }, rootDir, c => { confirmCalled = true; Eq(1, c.Count, "拒绝场景候选数为1"); return false; }, p => deleted.Add(p));
            Eq(true, confirmCalled, "有候选时询问用户确认");
            Eq(0, nRefuse, "用户拒绝不回收");
            Eq(0, deleted.Count, "用户拒绝不调用删除委托");
            Eq(true, File.Exists(outRefuse), "用户拒绝后原文件保留");

            // 4. 安全回收：混合批次仅筛选根目录外且哈希一致项，用户同意后正确回收
            string outOk = Path.Combine(outsideDir, "ok_recycle.pdf");
            File.Copy(f1, outOk);
            var okItem = new OrganizeItem { Source = outOk, Target = insideOrg[0].Target, Verified = true, Status = "已复制" };
            IReadOnlyList<OrganizeItem> confirmedList = null;
            int nOk = MainImporter.RecycleVerifiedSources(
                new[] { insideOrg[0], mismatchItem, okItem },
                rootDir,
                c => { confirmedList = c; return true; },
                p => { deleted.Add(p); File.Delete(p); });
            Eq(1, confirmedList != null ? confirmedList.Count : 0, "混合批次仅筛选1个合规文件");
            Eq(outOk, confirmedList != null ? confirmedList[0].Source : "", "筛选结果精确为根目录外合规文件");
            Eq(1, nOk, "用户同意后正确回收1个文件");
            Eq(1, deleted.Count, "仅对合规文件调用删除委托");
            Eq(outOk, deleted[0], "删除委托收到正确源文件路径");
            Eq(true, okItem.SourceDeleted, "回收后标记 SourceDeleted");
            Eq(false, File.Exists(outOk), "合规源文件已移除");
            Eq(true, File.Exists(insidePdf) && File.Exists(outMismatch), "非候选源文件均完好保留");

            // 5. 导入分发与门禁拦截核心逻辑（使用独立干净根目录与历史）
            string root2 = Path.Combine(tmp, "发票根2");
            var cfg2 = new Settings { RootDir = root2 };
            cfg2.EnsureSubDirs();
            var hist2 = new InvoiceHistory(Path.Combine(tmp, "history2.tsv"), new DateTime(2026, 12, 9, 10, 0, 0));
            byte[] pdf1Bytes = File.ReadAllBytes(f1);
            byte[] pdf2Bytes = File.ReadAllBytes(f2);
            Func<Uri, System.Threading.CancellationToken, System.Threading.Tasks.Task<FetchResult>> mockFetch = (u, ct) =>
            {
                if (u.AbsoluteUri == "https://mock.example.test/direct-b.pdf")
                    return System.Threading.Tasks.Task.FromResult(new FetchResult { FinalUri = u, ContentType = "application/pdf", FileName = "direct-b.pdf", Body = pdf2Bytes });
                if (u.AbsoluteUri == "https://mock.example.test/issue-page")
                    return System.Threading.Tasks.Task.FromResult(new FetchResult { FinalUri = u, ContentType = "text/html; charset=utf-8", Body = System.Text.Encoding.UTF8.GetBytes("<html><body><form><input name='title'/><button>提交开票</button></form></body></html>") });
                return System.Threading.Tasks.Task.FromResult(new FetchResult { FinalUri = u, ContentType = "text/plain", Body = System.Text.Encoding.UTF8.GetBytes("not found") });
            };

            using (var importer = new MainImporter(cfg2, hist2, mockFetch))
            {
                // 5a. OrganizePdf 静默整理并写入 InvoiceHistory
                string dropA = Path.Combine(outsideDir, "drop_a.pdf");
                File.Copy(f1, dropA);
                var sumA = await importer.ImportFiles(new[] { dropA });
                Eq(1, sumA.Imported.Count, "OrganizePdf 导入成功");
                Eq(1, sumA.LocalOrganized.Count, "OrganizePdf 记录到 LocalOrganized");
                Eq(0, sumA.Blocked.Count, "首次导入不拦截");
                Eq(true, File.Exists(sumA.Imported[0].Target), "归档目标文件存在");
                Eq(true, hist2.FindImport(InvoiceParser.Parse(dropA)) != null, "导入写入 InvoiceHistory");

                // 5b. 仅有导入记录（未导出）时允许再次导入；导出目录拖回重新导入后支持回收导出目录的原文件
                string dropADup = Path.Combine(outsideDir, "drop_a_dup.pdf");
                File.Copy(f1, dropADup);
                var sumDup = await importer.ImportFiles(new[] { dropADup });
                Eq(1, sumDup.Imported.Count, "仅导入未导出发票允许再次导入");
                Eq(0, sumDup.Blocked.Count, "仅导入未导出发票不被门禁拦截");

                // 模拟：之前导出未提交，已删除导出记录，从导出目录拖回重新导入 -> 回到发票库并允许回收导出目录原文件
                File.Delete(sumDup.Imported[0].Target);
                string expBatchDir = Path.Combine(cfg2.EffectiveExportDir, "20261210_100000");
                Directory.CreateDirectory(expBatchDir);
                string inExportPdf = Path.Combine(expBatchDir, "returned_a.pdf");
                File.Copy(f1, inExportPdf);
                var sumBack = await importer.ImportFiles(new[] { inExportPdf });
                Eq(1, sumBack.Imported.Count, "从导出目录拖回重新导入成功");
                Eq(true, File.Exists(sumBack.Imported[0].Target), "发票已重新回到发票库");
                var expRecyclable = MainImporter.SelectRecyclableSources(sumBack.LocalOrganized, cfg2.RootDir, cfg2.EffectiveExportDir);
                Eq(1, expRecyclable.Count, "导出目录中的已重导原文件允许移入回收站");
                int expRecycled = MainImporter.RecycleVerifiedSources(sumBack.LocalOrganized, cfg2.RootDir, c => true, p => File.Delete(p), cfg2.EffectiveExportDir);
                Eq(1, expRecycled, "确认后导出目录原文件已移出");
                Eq(false, File.Exists(inExportPdf), "导出目录原文件已删除");
                Eq(true, File.Exists(sumBack.Imported[0].Target), "发票库中的新副本完好保留");

                // 5c. DownloadUrl 下载至暂存目录后整理并清理暂存
                var sumDl = await importer.ImportText("https://mock.example.test/direct-b.pdf");
                Eq(1, sumDl.Imported.Count, "DownloadUrl 下载并整理成功");
                Eq(0, sumDl.LocalOrganized.Count, "下载的暂存文件不询问回收");
                Eq(0, Directory.GetDirectories(cfg2.StagingDir).Length, "下载完成后暂存子目录已清理");
                Eq(true, hist2.FindImport(InvoiceParser.Parse(f2)) != null, "下载导入写入 InvoiceHistory");

                // 5d. DownloadUrl 门禁拦截（已导出优先级高于已导入）
                hist2.RecordExport(new[] { InvoiceParser.Parse(f2) }, "测试导出", new DateTime(2026, 12, 9, 11, 0, 0));
                var sumDlBlocked = await importer.ImportText("https://mock.example.test/direct-b.pdf");
                Eq(0, sumDlBlocked.Imported.Count, "已导出直链不重复导入");
                Eq(1, sumDlBlocked.Blocked.Count, "已导出直链被门禁拦截");
                Eq(true, sumDlBlocked.Blocked[0].Detail.Contains("导出过"), "门禁拦截列出已导出原因");

                // 5e. IssueInBrowser 与 Unsupported 分发
                var sumMix = await importer.ImportText("https://mock.example.test/issue-page\r\n不是链接的普通文字");
                Eq(1, sumMix.BrowserItems.Count, "开票页分发到 BrowserItems");
                Eq("https://mock.example.test/issue-page", sumMix.BrowserItems[0].Url, "BrowserItems 保留开票页地址");
                Eq(1, sumMix.Unsupported.Count, "普通文字分发到 Unsupported");
                Eq(true, sumMix.FormatReport().Contains("需在内置浏览器开票") && sumMix.FormatReport().Contains("不支持"), "汇总报告含浏览器开票与不支持明细");

                // 5f. ScanFolder 跳过受管输出目录（导出/下载暂存）
                string root3 = Path.Combine(tmp, "发票根3");
                var cfg3 = new Settings { RootDir = root3 };
                cfg3.EnsureSubDirs();
                var hist3 = new InvoiceHistory(Path.Combine(tmp, "history3.tsv"), new DateTime(2026, 12, 9, 10, 0, 0));
                File.Copy(f1, Path.Combine(root3, "new_in_root.pdf"));
                File.Copy(f2, Path.Combine(cfg3.EffectiveExportDir, "exported_skip.pdf"));
                File.Copy(f2, Path.Combine(cfg3.StagingDir, "staging_skip.pdf"));
                using (var imp3 = new MainImporter(cfg3, hist3, mockFetch))
                {
                    var sumFolder = await imp3.ImportFiles(new[] { root3 });
                    Eq(1, sumFolder.Imported.Count, "ScanFolder 仅导入非受管输出 PDF");
                    Eq(0, MainImporter.SelectRecyclableSources(sumFolder.LocalOrganized, root3).Count, "ScanFolder 根目录内导入文件不回收");
                }

                // 5g. 文件夹中的已导出发票同样走门禁（不能绕过拦截）
                hist2.RecordExport(new[] { InvoiceParser.Parse(f1) }, "20261210_120000", new DateTime(2026, 12, 10, 12, 0, 0));
                string dupDir = Path.Combine(outsideDir, "dup_folder");
                Directory.CreateDirectory(dupDir);
                File.Copy(f1, Path.Combine(dupDir, "again.pdf"));
                var sumDupFolder = await importer.ImportFiles(new[] { dupDir });
                Eq(0, sumDupFolder.Imported.Count, "文件夹中的已导出发票不重复导入");
                Eq(1, sumDupFolder.Blocked.Count, "文件夹中的已导出发票被门禁拦截");
                Eq(true, sumDupFolder.Blocked[0].Detail.Contains("导出过"), "文件夹门禁拦截列出已导出原因");
                Eq(0, sumDupFolder.LocalOrganized.Count, "文件夹中被拦截项不进入回收候选");
            }

            // 5h. 下载页链接路由时拿不到 PDF，下载后仍须走门禁
            var cfg4 = new Settings { RootDir = Path.Combine(tmp, "发票根4") };
            cfg4.EnsureSubDirs();
            var hist4 = new InvoiceHistory(Path.Combine(tmp, "history4.tsv"), new DateTime(2026, 12, 9, 10, 0, 0));
            byte[] pageBytes = File.ReadAllBytes(f1);
            Func<Uri, System.Threading.CancellationToken, System.Threading.Tasks.Task<FetchResult>> pageFetch = (u, ct) =>
                System.Threading.Tasks.Task.FromResult(u.AbsolutePath == "/a.pdf"
                    ? new FetchResult { FinalUri = u, ContentType = "application/pdf", FileName = "a.pdf", Body = pageBytes }
                    : new FetchResult { FinalUri = u, ContentType = "text/html; charset=utf-8", Body = System.Text.Encoding.UTF8.GetBytes("<html><body><a href='/a.pdf'>下载发票</a></body></html>") });
            using (var imp4 = new MainImporter(cfg4, hist4, pageFetch))
            {
                Eq(1, (await imp4.ImportText("https://mock.example.test/page")).Imported.Count, "下载页链接首次导入成功");
                var again = await imp4.ImportText("https://mock.example.test/page");
                Eq(1, again.Imported.Count, "下载页链接仅导入未导出时允许再次导入");
                Eq(0, again.Blocked.Count, "下载页链接仅导入未导出时不拦截");
                hist4.RecordExport(new[] { InvoiceParser.Parse(f1) }, "测试导出", new DateTime(2026, 12, 9, 11, 0, 0));
                var exported = await imp4.ImportText("https://mock.example.test/page");
                Eq(true, exported.Blocked.Count == 1 && exported.Blocked[0].Detail.Contains("导出过"), "下载页链接已导出时提示导出原因");
            }

            // 6. Ctrl+V 焦点拦截策略
            using (var editableTb = new TextBox { ReadOnly = false, Enabled = true })
            using (var readonlyTb = new TextBox { ReadOnly = true, Enabled = true })
            using (var lvTest = new ListView())
            {
                Eq(false, MainForm.ShouldInterceptPaste(editableTb, false), "可编辑文本框+纯文字不拦截Ctrl+V");
                Eq(true, MainForm.ShouldInterceptPaste(editableTb, true), "可编辑文本框+图片/文件拦截Ctrl+V");
                Eq(true, MainForm.ShouldInterceptPaste(readonlyTb, false), "只读文本框+纯文字拦截Ctrl+V");
                Eq(true, MainForm.ShouldInterceptPaste(lvTest, false), "列表获焦+纯文字拦截Ctrl+V");
                Eq(true, MainForm.ShouldInterceptPaste(null, false), "无焦点控件拦截Ctrl+V");
            }
        }
        finally
        {
            try { Directory.Delete(tmp, true); } catch { }
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool PrintWindow(IntPtr hwnd, IntPtr hdcBlt, uint nFlags);

    static int CaptureMainScreenshot(string outPath)
    {
        if (SampleInvoice.FontPath() == null) { Console.WriteLine("FAIL 缺少中文字体"); return 1; }
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        string tmp = Path.Combine(Path.GetTempPath(), "fp_shot_" + Guid.NewGuid().ToString("N"));
        string fakeRoot = Path.Combine(tmp, "示例发票");
        try
        {
            var cfg = new Settings
            {
                RootDir = fakeRoot,
                Target = "500",
                WinW = 1040,
                WinH = 660,
                DateFrom = new DateTime(2026, 1, 1),
                DateTo = new DateTime(2026, 12, 9),
                Companies = new List<KeyValuePair<string, string>>
                {
                    new KeyValuePair<string, string>("示例科技有限公司", "91110000MA00000001"),
                    new KeyValuePair<string, string>("示例（北京）贸易有限公司", "91110000MA00000002")
                }
            };
            cfg.EnsureSubDirs();
            var samples = new[]
            {
                new SampleInvoice { Number = "26110000000000000001", Date = new DateTime(2026, 9, 3), BuyerName = "示例科技有限公司", BuyerTaxId = "91110000MA00000001", SellerName = "某某餐饮有限公司", SellerTaxId = "91110000MA0000000X", Item = "*餐饮服务*餐饮服务", Amount = 128.00m },
                new SampleInvoice { Number = "26110000000000000002", Date = new DateTime(2026, 9, 12), BuyerName = "示例科技有限公司", BuyerTaxId = "91110000MA00000001", SellerName = "某某出行有限公司", SellerTaxId = "91110000MA0000000X", Item = "*运输服务*客运服务费", Amount = 46.50m },
                new SampleInvoice { Number = "26110000000000000003", Date = new DateTime(2026, 10, 8), BuyerName = "示例科技有限公司", BuyerTaxId = "91110000MA00000001", SellerName = "某某酒店有限公司", SellerTaxId = "91110000MA0000000X", Item = "*住宿服务*住宿费", Amount = 398.00m },
                new SampleInvoice { Number = "26110000000000000004", Date = new DateTime(2026, 10, 15), BuyerName = "示例科技有限公司", BuyerTaxId = "91110000MA00000001", SellerName = "某某超市有限公司", SellerTaxId = "91110000MA0000000X", Item = "*食品*饮用水", Amount = 23.80m },
                new SampleInvoice { Number = "26110000000000000005", Date = new DateTime(2026, 10, 21), BuyerName = "示例科技有限公司", BuyerTaxId = "91110000MA00000001", SellerName = "某某办公有限公司", SellerTaxId = "91110000MA0000000X", Item = "*纸制品*打印纸", Amount = 156.00m },
                new SampleInvoice { Number = "26110000000000000006", Date = new DateTime(2026, 10, 26), BuyerName = "示例（北京）贸易有限公司", BuyerTaxId = "91110000MA00000002", SellerName = "某某餐饮有限公司", SellerTaxId = "91110000MA0000000Y", Item = "*餐饮服务*餐费", Amount = 87.00m },
                new SampleInvoice { Number = "26110000000000000007", Date = new DateTime(2026, 11, 2), BuyerName = "示例（北京）贸易有限公司", BuyerTaxId = "91110000MA00000002", SellerName = "某某速运有限公司", SellerTaxId = "91110000MA0000000Y", Item = "*物流辅助服务*收派服务费", Amount = 18.00m },
                new SampleInvoice { Number = "26110000000000000008", Date = new DateTime(2026, 11, 9), BuyerName = "示例（北京）贸易有限公司", BuyerTaxId = "91110000MA00000002", SellerName = "某某出行有限公司", SellerTaxId = "91110000MA0000000Y", Item = "*运输服务*客运服务费", Amount = 62.30m }
            };
            var hist = new InvoiceHistory(Path.Combine(tmp, "hist.tsv"));
            string staging = Path.Combine(tmp, "in");
            Directory.CreateDirectory(staging);
            for (int i = 0; i < samples.Length; i++)
                samples[i].Save(Path.Combine(staging, "发票0" + (i + 1) + ".pdf"));
            Organizer.Organize(Directory.GetFiles(staging, "*.pdf").Select(InvoiceParser.Parse), cfg.EffectiveArchiveDir, false, hist, "导入");

            using (var f = new MainForm(cfg, hist))
            {
                // 读取 csproj 版本用于截图标题
                f.Text = "票小秘 v1.1.1";
                var timer = new Timer { Interval = 1200 };
                timer.Tick += (s, e) =>
                {
                    timer.Stop();
                    var matchBtn = FindControls<Button>(f).First(b => b.Text.Contains("匹配最接近"));
                    matchBtn.PerformClick();
                    // 将临时路径替换为虚构展示路径 D:\示例发票
                    foreach (var tb in FindControls<TextBox>(f))
                        if (tb.Text == fakeRoot) tb.Text = @"D:\示例发票";
                    foreach (var lbl in FindControls<Label>(f))
                        if (lbl.Text.Contains(fakeRoot)) lbl.Text = lbl.Text.Replace(fakeRoot, @"D:\示例发票");
                    foreach (var lv in FindControls<ListView>(f))
                        foreach (ListViewItem it in lv.Items)
                            for (int k = 0; k < it.SubItems.Count; k++)
                                if (it.SubItems[k].Text.Contains(fakeRoot))
                                    it.SubItems[k].Text = it.SubItems[k].Text.Replace(fakeRoot, @"D:\示例发票");
                    f.Refresh();
                    Application.DoEvents();
                    using (var bmp = new System.Drawing.Bitmap(f.Width, f.Height))
                    {
                        using (var g = System.Drawing.Graphics.FromImage(bmp))
                        {
                            IntPtr hdc = g.GetHdc();
                            PrintWindow(f.Handle, hdc, 2);
                            g.ReleaseHdc(hdc);
                        }
                        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPath)));
                        bmp.Save(outPath, System.Drawing.Imaging.ImageFormat.Png);
                    }
                    f.Close();
                };
                f.Shown += (s, e) => timer.Start();
                Application.Run(f);
            }
            Console.WriteLine("OK screenshot -> " + Path.GetFullPath(outPath));
            return 0;
        }
        finally
        {
            try { Directory.Delete(tmp, true); } catch { }
        }
    }

    /// <summary>数电发票 XML 与 OFD 解析、全链路路由/下载/整理/扫描以及同号 PDF+XML/OFD 去重测试（纯虚构数据）。</summary>
    static async System.Threading.Tasks.Task XmlAndOfdTests(string f1, string f2)
    {
        var A = SampleInvoice.A;
        var B = SampleInvoice.B;
        var C = new SampleInvoice
        {
            Number = "26110000000000000003",
            Date = new DateTime(2026, 9, 15),
            BuyerName = "示例科技发展有限公司",
            BuyerTaxId = "91110000MA00000003",
            SellerName = "某某办公用品有限公司",
            SellerTaxId = "91110000MA0000000Z",
            Item = "*文具*中性笔",
            Amount = 120.50m
        };

        string tmp = Path.Combine(Path.GetTempPath(), "fp_xmlofd_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmp);
        try
        {
            // 1. 虚构 XML 正常解析 & 标注「非真实发票」
            string xmlA = A.SaveXml(Path.Combine(tmp, "a.xml"));
            string xmlText = File.ReadAllText(xmlA, System.Text.Encoding.UTF8);
            Eq(true, xmlText.Contains("非真实发票"), "测试 XML 标注非真实发票");

            var invXml = InvoiceParser.Parse(xmlA);
            Eq(true, invXml.Ok, "xml.Ok");
            Eq(A.Number, invXml.Number, "xml.Number");
            Eq(A.Date, invXml.Date.Value, "xml.Date");
            Eq(A.Amount, invXml.Amount, "xml.Amount");
            Eq(A.BuyerName, invXml.BuyerName, "xml.BuyerName");
            Eq(A.BuyerTaxId, invXml.BuyerTaxId, "xml.BuyerTaxId");
            Eq(A.SellerName, invXml.SellerName, "xml.SellerName");
            Eq(A.Item, invXml.Item, "xml.Item");

            // 带命名空间与多明细的变体 XML（fp:eInvoice）
            string nsXmlPath = Path.Combine(tmp, "ns.xml");
            File.WriteAllText(nsXmlPath,
                "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n" +
                "<!-- 非真实发票，测试用 -->\n" +
                "<fp:eInvoice xmlns:fp=\"http://www.chinatax.gov.cn/spec/fp/example\">\n" +
                "  <fp:InvoiceNo>26110000000000000009</fp:InvoiceNo>\n" +
                "  <fp:IssueDate>2026年10月05日</fp:IssueDate>\n" +
                "  <fp:Buyer><fp:BuyerName>示例科技有限公司</fp:BuyerName><fp:BuyerTaxID>91110000MA00000001</fp:BuyerTaxID></fp:Buyer>\n" +
                "  <fp:Seller><fp:SellerName>某某服务有限公司</fp:SellerName></fp:Seller>\n" +
                "  <fp:TaxInclusiveTotalAmount>88.60</fp:TaxInclusiveTotalAmount>\n" +
                "  <fp:GoodsInfos><fp:GoodsInfo><fp:Item>*服务*咨询费</fp:Item></fp:GoodsInfo><fp:GoodsInfo><fp:Item>*服务*差旅费</fp:Item></fp:GoodsInfo></fp:GoodsInfos>\n" +
                "</fp:eInvoice>", System.Text.Encoding.UTF8);
            var invNs = XmlInvoiceParser.ParseXml(nsXmlPath);
            Eq(true, invNs.Ok, "命名空间 XML 解析成功");
            Eq("26110000000000000009", invNs.Number, "命名空间 XML 发票号");
            Eq(new DateTime(2026, 10, 5), invNs.Date.Value, "命名空间 XML 中文日期");
            Eq(88.60m, invNs.Amount, "命名空间 XML 金额");
            Eq("*服务*咨询费；*服务*差旅费", invNs.Item, "命名空间 XML 多行项目");

            // 2. 虚构 OFD 内嵌 XML 正常解析
            string ofdB = B.SaveOfd(Path.Combine(tmp, "b.ofd"));
            var invOfd = InvoiceParser.Parse(ofdB);
            Eq(true, invOfd.Ok, "ofd.Ok");
            Eq(B.Number, invOfd.Number, "ofd.Number");
            Eq(B.Date, invOfd.Date.Value, "ofd.Date");
            Eq(B.Amount, invOfd.Amount, "ofd.Amount");
            Eq(B.BuyerName, invOfd.BuyerName, "ofd.BuyerName");
            Eq(B.BuyerTaxId, invOfd.BuyerTaxId, "ofd.BuyerTaxId");
            Eq(B.Item, invOfd.Item, "ofd.Item");

            // 3. 损坏 / 非发票 XML、损坏 OFD、无内嵌 XML 的 OFD、XXE XML、缺失文件
            string badXml = Path.Combine(tmp, "broken.xml"); File.WriteAllText(badXml, "<EInvoice><unclosed>");
            string nonInvXml = Path.Combine(tmp, "note.xml"); File.WriteAllText(nonInvXml, "<?xml version=\"1.0\"?><note><text>hello</text></note>");
            string xxeXml = Path.Combine(tmp, "xxe.xml"); File.WriteAllText(xxeXml, "<?xml version=\"1.0\"?><!DOCTYPE foo [<!ENTITY x \"1\">]><EInvoice/>");
            string badOfd = Path.Combine(tmp, "broken.ofd"); File.WriteAllText(badOfd, "not a zip");
            string emptyOfd = Path.Combine(tmp, "noinv.ofd");
            using (var fs = File.Create(emptyOfd))
            using (var zip = new System.IO.Compression.ZipArchive(fs, System.IO.Compression.ZipArchiveMode.Create))
            {
                var e = zip.CreateEntry("OFD.xml");
                using (var s = e.Open()) { var bs = System.Text.Encoding.UTF8.GetBytes("<OFD/>"); s.Write(bs, 0, bs.Length); }
            }

            Eq(false, InvoiceParser.Parse(badXml).Ok, "损坏 XML 返回失败");
            Eq(false, InvoiceParser.Parse(nonInvXml).Ok, "非发票 XML 返回失败");
            Eq(false, InvoiceParser.Parse(xxeXml).Ok, "含 DTD/XXE 的 XML 拒绝解析");
            Eq(false, InvoiceParser.Parse(badOfd).Ok, "损坏 OFD 返回失败");
            Eq(false, InvoiceParser.Parse(emptyOfd).Ok, "无内嵌发票 XML 的 OFD 返回失败");
            Eq(false, InvoiceParser.Parse(Path.Combine(tmp, "missing.xml")).Ok, "缺失 XML 返回失败");
            Eq(false, InvoiceParser.Parse(Path.Combine(tmp, "missing.ofd")).Ok, "缺失 OFD 返回失败");

            // 4. InputRouter 对 .xml/.ofd 本地文件与 OFD/XML 下载链接路由
            string xmlC = C.SaveXml(Path.Combine(tmp, "c.xml"));
            string ofdC = C.SaveOfd(Path.Combine(tmp, "c.ofd"));
            byte[] xmlCBytes = C.BuildXml();
            byte[] ofdBBytes = B.BuildOfd();

            Func<Uri, System.Threading.CancellationToken, System.Threading.Tasks.Task<FetchResult>> get = (u, ct) =>
            {
                FetchResult r;
                if (u.AbsoluteUri == "https://fp.example.test/direct.xml")
                    r = new FetchResult { FinalUri = u, ContentType = "application/xml", FileName = "direct.xml", Body = xmlCBytes };
                else if (u.AbsoluteUri == "https://fp.example.test/direct.ofd")
                    r = new FetchResult { FinalUri = u, ContentType = "application/octet-stream", FileName = "direct.ofd", Body = ofdBBytes };
                else if (u.AbsoluteUri == "https://fp.example.test/page-ofd")
                    r = new FetchResult { FinalUri = u, ContentType = "text/html; charset=utf-8", Body = System.Text.Encoding.UTF8.GetBytes("<html><a href='/direct.ofd'>下载 OFD</a></html>") };
                else if (u.AbsoluteUri == "https://fp.example.test/page-xml")
                    r = new FetchResult { FinalUri = u, ContentType = "text/html; charset=utf-8", Body = System.Text.Encoding.UTF8.GetBytes("<html><a href='/direct.xml'>下载 XML</a></html>") };
                else throw new Exception("404");
                return System.Threading.Tasks.Task.FromResult(r);
            };
            var hist = new InvoiceHistory(Path.Combine(tmp, "hist.tsv"));
            using (var router = new InputRouter(hist, get))
            {
                var rFiles = await router.RouteFiles(new[] { xmlA, ofdB, badXml, nonInvXml });
                Eq("OrganizePdf,OrganizePdf,Unsupported,Unsupported", string.Join(",", rFiles.Select(x => x.Kind)), "InputRouter 本地 XML/OFD 分类");
                Eq(A.Number, rFiles[0].Invoice.Number, "InputRouter XML 带解析结果");
                Eq(B.Number, rFiles[1].Invoice.Number, "InputRouter OFD 带解析结果");
                Eq(false, rFiles[2].Reason.Contains("只支持 PDF"), "损坏 XML 不提示只支持 PDF");

                var rXmlUrl = (await router.RouteText("https://fp.example.test/direct.xml")).Single();
                Eq(true, rXmlUrl.Kind == RouteKind.DownloadUrl && rXmlUrl.Invoice != null && rXmlUrl.Invoice.Ok && rXmlUrl.Invoice.Number == C.Number, "XML 直链可下载并解析");
                var rOfdUrl = (await router.RouteText("https://fp.example.test/direct.ofd")).Single();
                Eq(true, rOfdUrl.Kind == RouteKind.DownloadUrl && rOfdUrl.Invoice != null && rOfdUrl.Invoice.Ok && rOfdUrl.Invoice.Number == B.Number, "OFD 直链可下载并解析");
                var rPageOfd = (await router.RouteText("https://fp.example.test/page-ofd")).Single();
                Eq(RouteKind.DownloadUrl, rPageOfd.Kind, "仅含 OFD 链接的页面可下载");
                var rPageXml = (await router.RouteText("https://fp.example.test/page-xml")).Single();
                Eq(RouteKind.DownloadUrl, rPageXml.Kind, "仅含 XML 链接的页面可下载");
            }

            // 5. Downloader 下载 OFD/XML 并保留扩展名
            using (var dl = new Downloader(get))
            {
                string dlDir = Path.Combine(tmp, "dl");
                var oOfd = await dl.FromText("https://fp.example.test/page-ofd", dlDir, System.Threading.CancellationToken.None);
                Eq(true, oOfd.Ok && oOfd.Pdfs.Count == 1 && oOfd.Pdfs[0].EndsWith(".ofd", StringComparison.OrdinalIgnoreCase), "Downloader 下载页面 OFD 保留 .ofd");
                Eq(B.Number, InvoiceParser.Parse(oOfd.Pdfs[0]).Number, "下载后的 OFD 可解析");

                var oXml = await dl.FromText("https://fp.example.test/page-xml", dlDir, System.Threading.CancellationToken.None);
                Eq(true, oXml.Ok && oXml.Pdfs.Count == 1 && oXml.Pdfs[0].EndsWith(".xml", StringComparison.OrdinalIgnoreCase), "Downloader 下载页面 XML 保留 .xml");
                Eq(C.Number, InvoiceParser.Parse(oXml.Pdfs[0]).Number, "下载后的 XML 可解析");
            }

            // 6. RootScanner & MainForm.EnumeratePdfs & Organizer 支持 XML/OFD 并保留扩展名
            string root = Path.Combine(tmp, "root");
            var cfg = new Settings();
            cfg.ChangeRootDir(root);
            string dropDir = Path.Combine(root, "待整理");
            Directory.CreateDirectory(dropDir);
            string rootXmlC = C.SaveXml(Path.Combine(dropDir, "c.xml"));
            string rootOfdB = B.SaveOfd(Path.Combine(dropDir, "b.ofd"));
            var enumList = MainForm.EnumeratePdfs(dropDir, true);
            Eq(2, enumList.Count, "MainForm.EnumeratePdfs 扫描出 XML 与 OFD");
            var scanRes = await RootScanner.ScanOutsideLibraryAsync(cfg);
            Eq(2, scanRes.Count, "RootScanner 扫描出根目录下的 XML 与 OFD");

            var orgRes = Organizer.Organize(new[] { InvoiceParser.Parse(rootXmlC), InvoiceParser.Parse(rootOfdB) }, cfg.EffectiveArchiveDir, false, hist, "整理");
            Eq(true, orgRes[0].Verified && orgRes[0].Target.EndsWith(".xml", StringComparison.OrdinalIgnoreCase), "Organizer 归档 XML 保留 .xml");
            Eq(true, orgRes[1].Verified && orgRes[1].Target.EndsWith(".ofd", StringComparison.OrdinalIgnoreCase), "Organizer 归档 OFD 保留 .ofd");

            // 7. 同号 PDF + XML/OFD 去重：凑金额只计一次 & 导出历史门禁互通
            var invPdfA = InvoiceParser.Parse(f1);      // Number = A.Number, Amount = 34.92
            var invXmlA = InvoiceParser.Parse(xmlA);    // Number = A.Number, Amount = 34.92
            var invOfdA = InvoiceParser.Parse(A.SaveOfd(Path.Combine(tmp, "a.ofd"))); // Number = A.Number, Amount = 34.92
            var invPdfB = InvoiceParser.Parse(f2);      // Number = B.Number, Amount = 33.08

            var matchHist = new InvoiceHistory(Path.Combine(tmp, "match_hist.tsv"));
            int skipExp, skipDup;
            var cands = MainForm.FilterMatchCandidates(new[] { invPdfA, invXmlA, invOfdA, invPdfB }, matchHist, out skipExp, out skipDup);
            Eq(2, cands.Count, "同号 PDF+XML+OFD 凑金额候选只保留 1 张（加上 B 共 2 张）");
            Eq(2, skipDup, "同号去重计数为 2");
            Eq(0, skipExp, "未导出前跳过已导出计数为 0");
            Eq(68.00m, MainForm.SumUniqueAmount(new[] { invPdfA, invXmlA, invOfdA, invPdfB }), "状态栏同号不重复计入金额");
            // 若未去重，34.92 + 34.92 = 69.84 会满足目标 69.00；去重后总计只有 34.92 + 33.08 = 68.00，无法凑出 69.00
            Eq(0, Matcher.Find(cands.Select(i => i.Cents).ToList(), 6900L).Count, "同号 PDF+XML 不重复计入凑金额");
            Eq(6800L, Matcher.Find(cands.Select(i => i.Cents).ToList(), 6800L).Sum(idx => cands[idx].Cents), "去重后正常凑出 68.00");

            // 导出 XML 原文件保留 .xml 扩展名，并触发导出历史门禁拦截同号 PDF/OFD
            string expCopyXml = Path.Combine(tmp, "to_export_a.xml");
            File.Copy(xmlA, expCopyXml);
            var expInv = InvoiceParser.Parse(expCopyXml);
            string expDir = Path.Combine(tmp, "exp_out");
            string dest = Exporter.Export(new[] { expInv }, expDir, new DateTime(2026, 12, 9, 10, 0, 0));
            Eq(true, expInv.Path.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) && File.Exists(expInv.Path), "Exporter 导出 XML 保留 .xml 扩展名");
            Eq(true, File.ReadAllText(Path.Combine(dest, "清单.txt")).Contains(A.Number), "导出清单包含 XML 发票号");

            matchHist.RecordExport(new[] { expInv }, Path.GetFileName(dest), new DateTime(2026, 12, 9, 10, 0, 0));
            Eq(true, matchHist.FindExport(invPdfA) != null, "导出 XML 后同号 PDF 被导出历史门禁识别");
            Eq(true, matchHist.FindExport(invOfdA) != null, "导出 XML 后同号 OFD 被导出历史门禁识别");

            // 导出后再次凑金额，同号 PDF 与 OFD 均被剔除
            var candsAfter = MainForm.FilterMatchCandidates(new[] { invPdfA, invOfdA, invPdfB }, matchHist, out skipExp, out skipDup);
            Eq(1, candsAfter.Count, "导出 XML 后凑金额剔除同号 PDF 与 OFD");
            Eq(2, skipExp, "同号 PDF 与 OFD 均计为已导出");

            // 导出后经 InputRouter 和 Organizer 均拦截同号 PDF/OFD
            using (var router2 = new InputRouter(matchHist, get))
            {
                var rPdf = (await router2.RouteFiles(new[] { f1 })).Single();
                Eq(GateState.Exported, rPdf.Gate, "InputRouter 门禁拦截已导出 XML 的同号 PDF");
            }
            var orgBlocked = Organizer.Organize(new[] { invPdfA }, Path.Combine(tmp, "arc_gate"), false, matchHist, "整理");
            Eq(true, orgBlocked[0].Blocked && orgBlocked[0].Status.Contains("导出过"), "Organizer 拦截已导出 XML 的同号 PDF");
        }
        finally
        {
            try { Directory.Delete(tmp, true); } catch { }
        }
    }

    static async System.Threading.Tasks.Task UpdaterTests()
    {
        // 1. 版本解析与比较
        Version v;
        Eq(true, Updater.TryParseVersion("v1.2.2", out v) && v.ToString(3) == "1.2.2", "解析 v1.2.2");
        Eq(true, Updater.TryParseVersion("2.0", out v) && v.ToString(3) == "2.0.0", "解析 2.0 补齐为 3 段");
        Eq(false, Updater.TryParseVersion("not-a-version", out v), "非法版本号拒绝");
        Eq(true, Updater.IsNewer(new Version(1, 2, 2), new Version(1, 2, 1)), "1.2.2 > 1.2.1");
        Eq(false, Updater.IsNewer(new Version(1, 2, 1), new Version(1, 2, 1)), "同版本不更新");
        Eq(false, Updater.IsNewer(new Version(1, 2, 0), new Version(1, 2, 1)), "旧版本不更新");

        // 2. HTTPS 与受信任域名校验
        Eq(true, Updater.IsTrustedUrl("https://github.com/gaosiming/PiaoMate/releases/download/v1.3.0/PiaoMate-v1.3.0.zip"), "允许 github.com");
        Eq(true, Updater.IsTrustedUrl("https://objects.githubusercontent.com/some/asset.zip"), "允许 objects.githubusercontent.com");
        Eq(false, Updater.IsTrustedUrl("http://github.com/gaosiming/PiaoMate/releases/download/v1.3.0/a.zip"), "拒绝 HTTP");
        Eq(false, Updater.IsTrustedUrl("https://evilgithub.com/a.zip"), "拒绝后缀伪造域名");
        Eq(false, Updater.IsTrustedUrl("https://github.com.evil.com/a.zip"), "拒绝前缀伪造域名");

        // 3. GitHub Release JSON 解析与 CheckLatestAsync（离线模拟）
        string releaseJson = @"{
            ""tag_name"": ""v1.3.0"",
            ""draft"": false,
            ""prerelease"": false,
            ""html_url"": ""https://github.com/gaosiming/PiaoMate/releases/tag/v1.3.0"",
            ""body"": ""### 新增\n- 自动更新"",
            ""assets"": [
                { ""name"": ""other.zip"", ""size"": 123, ""browser_download_url"": ""https://github.com/gaosiming/PiaoMate/releases/download/v1.3.0/other.zip"" },
                { ""name"": ""PiaoMate-v1.3.0.zip"", ""size"": 2500000, ""browser_download_url"": ""https://github.com/gaosiming/PiaoMate/releases/download/v1.3.0/PiaoMate-v1.3.0.zip"" }
            ]
        }";
        var info = await Updater.CheckLatestAsync(new Version(1, 2, 1), System.Threading.CancellationToken.None,
            (url, ct) => System.Threading.Tasks.Task.FromResult(releaseJson));
        Eq(true, info != null, "检测到新版本 v1.3.0");
        Eq("1.3.0", info.VersionText, "新版本号文本");
        Eq("PiaoMate-v1.3.0.zip", info.AssetName, "优先匹配 PiaoMate-v<ver>.zip");
        Eq(2500000L, info.AssetSize, "附件大小");

        var same = await Updater.CheckLatestAsync(new Version(1, 3, 0), System.Threading.CancellationToken.None,
            (url, ct) => System.Threading.Tasks.Task.FromResult(releaseJson));
        Eq(true, same == null, "已是最新版时返回 null");

        string draftJson = releaseJson.Replace("\"draft\": false", "\"draft\": true");
        Eq(true, Updater.ParseReleaseJson(draftJson) == null, "草稿版本跳过");
        string preJson = releaseJson.Replace("\"prerelease\": false", "\"prerelease\": true");
        Eq(true, Updater.ParseReleaseJson(preJson) == null, "预发布版本跳过");
        string evilJson = releaseJson.Replace("https://github.com/gaosiming/PiaoMate/releases/download/v1.3.0/", "https://evil.example.com/");
        Eq(true, Updater.ParseReleaseJson(evilJson) == null, "非受信任下载域名跳过");

        // 4. 下载解压白名单、Zip Slip 与 PE 魔数校验
        string tmp = Path.Combine(Path.GetTempPath(), "pm_upd_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmp);
        try
        {
            string fakeZip = Path.Combine(tmp, "fake.zip");
            using (var zip = new System.IO.Compression.ZipArchive(File.Create(fakeZip), System.IO.Compression.ZipArchiveMode.Create))
            {
                var pe = new byte[128]; pe[0] = (byte)'M'; pe[1] = (byte)'Z';
                var eExe = zip.CreateEntry("PiaoMate-v1.3.0/PiaoMate.exe");
                using (var s = eExe.Open()) s.Write(pe, 0, pe.Length);
                var eDoc = zip.CreateEntry("PiaoMate-v1.3.0/更新日志.md");
                using (var s = eDoc.Open()) { var b = System.Text.Encoding.UTF8.GetBytes("# log"); s.Write(b, 0, b.Length); }
                var eCfg = zip.CreateEntry("PiaoMate-v1.3.0/PiaoMate.config");
                using (var s = eCfg.Open()) { var b = System.Text.Encoding.UTF8.GetBytes("RootDir=hack"); s.Write(b, 0, b.Length); }
                var eSlip = zip.CreateEntry("../../evil.dll");
                using (var s = eSlip.Open()) { var b = System.Text.Encoding.UTF8.GetBytes("bad"); s.Write(b, 0, b.Length); }
            }

            string work = Path.Combine(tmp, "work");
            int lastPct = -1;
            var staged = await Updater.DownloadAndStageAsync(info, work,
                new Progress<int>(p => lastPct = p), System.Threading.CancellationToken.None,
                (url, dest, prog, ct) => { File.Copy(fakeZip, dest, true); if (prog != null) prog.Report(100); return System.Threading.Tasks.Task.CompletedTask; });
            Eq(true, File.Exists(Path.Combine(staged, "PiaoMate.exe")), "提取 PiaoMate.exe");
            Eq(true, File.Exists(Path.Combine(staged, "更新日志.md")), "提取随包文档更新日志.md");
            Eq(false, File.Exists(Path.Combine(staged, "PiaoMate.config")), "绝不提取 PiaoMate.config");
            Eq(false, File.Exists(Path.Combine(staged, "evil.dll")), "拦截路径穿越与非白名单文件");

            // 损坏的 exe（非 MZ 魔数）必须报错
            string badZip = Path.Combine(tmp, "bad.zip");
            using (var zip = new System.IO.Compression.ZipArchive(File.Create(badZip), System.IO.Compression.ZipArchiveMode.Create))
            {
                var eExe = zip.CreateEntry("PiaoMate.exe");
                using (var s = eExe.Open()) { var b = System.Text.Encoding.UTF8.GetBytes("<html>not an exe</html>"); s.Write(b, 0, b.Length); }
            }
            bool threw = false;
            try { Updater.ExtractPackage(badZip, Path.Combine(tmp, "bad_staged")); }
            catch (InvalidOperationException) { threw = true; }
            Eq(true, threw, "非 PE 文件校验失败并拒绝");

            // 5. 自替换批处理脚本内容验证
            string script = Updater.BuildUpdateScript(12345, staged, @"D:\发票2026\程序", "PiaoMate.exe", work);
            Eq(true, script.Contains("chcp 65001") && script.Contains("PID=12345") && script.Contains("copy /Y \"%STAGED_EXE%\" \"%TARGET_EXE%\""), "更新脚本包含等待进程与替换逻辑");
            Eq(true, script.Contains("start \"\" \"%TARGET_EXE%\""), "更新脚本包含重启新版本逻辑");
            Eq(false, script.Contains("PiaoMate.config") || script.Contains("PiaoMate.history.tsv"), "更新脚本绝不覆盖用户配置与历史记录");
        }
        finally
        {
            try { Directory.Delete(tmp, true); } catch { }
        }
    }

    static void DedupAndHistoryDeleteTests(string f1, string f2)
    {
        string tmp = Path.Combine(Path.GetTempPath(), "pm_dedup_del_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmp);
        try
        {
            // 1. 列表去重：同发票号 PDF + XML 优先保留 PDF；同发票号两份 PDF 优先保留含发票号文件名
            var xmlA = new Invoice { Ok = true, Number = "26110000000000000001", Path = Path.Combine(tmp, "a.xml"), FileName = "a.xml", Amount = 34.92m };
            var pdfShort = new Invoice { Ok = true, Number = "26110000000000000001", Path = Path.Combine(tmp, "copy.pdf"), FileName = "copy.pdf", Amount = 34.92m };
            var pdfNamed = new Invoice { Ok = true, Number = "26110000000000000001", Path = Path.Combine(tmp, "34.92_示例_26110000000000000001.pdf"), FileName = "34.92_示例_26110000000000000001.pdf", Amount = 34.92m };
            var pdfB = new Invoice { Ok = true, Number = "26110000000000000002", Path = Path.Combine(tmp, "b.pdf"), FileName = "b.pdf", Amount = 33.08m };

            int hidden;
            var deduped = MainForm.DeduplicateInvoices(new[] { xmlA, pdfShort, pdfNamed, pdfB }, out hidden);
            Eq(2, deduped.Count, "列表去重后仅保留 2 条不重复发票");
            Eq(2, hidden, "隐藏 2 份重复副本");
            Eq(pdfNamed.FileName, deduped[0].FileName, "同号优先保留含发票号的 PDF");

            // 无发票号但文件内容完全相同（SHA-256 相同）时也去重
            string dup1 = Path.Combine(tmp, "dup1.pdf"), dup2 = Path.Combine(tmp, "dup2.pdf");
            File.Copy(f1, dup1); File.Copy(f1, dup2);
            var noNum1 = new Invoice { Ok = true, Number = "", Path = dup1, FileName = "dup1.pdf", Amount = 34.92m };
            var noNum2 = new Invoice { Ok = true, Number = "", Path = dup2, FileName = "dup2.pdf", Amount = 34.92m };
            var dedupHash = MainForm.DeduplicateInvoices(new[] { noNum1, noNum2 }, out hidden);
            Eq(1, dedupHash.Count, "无发票号但内容相同的文件去重为 1 条");
            Eq(1, hidden, "无发票号重复副本计数为 1");

            // 1.5 同发票号 2 个不同文件名：FindDuplicateGroups 选出保留项，RecycleDuplicates 仅清理多余副本
            string pOld = Path.Combine(tmp, "59.60_示例_20260826.pdf");
            string pNew = Path.Combine(tmp, "59.60_示例_26110000000000000001_20260826.pdf");
            File.Copy(f1, pOld); File.Copy(f1, pNew);
            var invOld = new Invoice { Ok = true, Number = "26110000000000000001", Path = pOld, FileName = Path.GetFileName(pOld), Amount = 59.60m };
            var invNew = new Invoice { Ok = true, Number = "26110000000000000001", Path = pNew, FileName = Path.GetFileName(pNew), Amount = 59.60m };
            var dupGroups = MainForm.FindDuplicateGroups(new[] { invOld, invNew, pdfB });
            Eq(1, dupGroups.Count, "FindDuplicateGroups 检出 1 组同发票号重复文件");
            Eq(pNew, dupGroups[0].Keep.Path, "优先保留文件名含发票号的副本");
            Eq(1, dupGroups[0].Duplicates.Count, "多余副本数为 1");
            Eq(pOld, dupGroups[0].Duplicates[0].Path, "多余副本为旧命名文件");
            List<string> recFailed;
            var recycled = new List<string>();
            var removedSet = MainForm.RecycleDuplicates(dupGroups, p => { recycled.Add(p); File.Delete(p); }, out recFailed);
            Eq(0, recFailed.Count, "清理重复文件无失败");
            Eq(1, removedSet.Count, "成功清理 1 份重复文件");
            Eq(true, File.Exists(pNew) && !File.Exists(pOld), "保留推荐的 1 份文件，移除多余副本");

            // 2. InvoiceHistory.RemoveRecords：删除无发票号导入记录后解除门禁并持久化
            string hp = Path.Combine(tmp, "hist.tsv");
            var hist = new InvoiceHistory(hp);
            var invNoNum = new Invoice { Ok = true, Number = "", Path = dup1, FileName = "dup1.pdf", Amount = 59.60m, BuyerName = "示例科技有限公司" };
            var invOther = InvoiceParser.Parse(f2);
            string h1 = Organizer.Hash(dup1);
            hist.RecordImport(invNoNum, "整理", h1);
            hist.RecordImport(invOther, "整理", Organizer.Hash(f2));
            Eq(2, hist.Count, "删除前共 2 条历史记录");
            Eq(true, hist.FindImport(invNoNum, h1) != null, "删除前无发票号记录命中导入门禁");

            var targetRec = hist.GetAll().First(r => string.IsNullOrEmpty(r.Number));
            Eq(1, hist.RemoveRecords(new[] { targetRec }), "成功删除 1 条记录");
            Eq(1, hist.Count, "内存剩余 1 条记录");
            Eq(true, hist.FindImport(invNoNum, h1) == null, "删除后解除该发票的导入门禁");
            Eq(true, hist.FindImport(invOther) != null, "未删除的记录仍在门禁中");

            var reloaded = new InvoiceHistory(hp);
            Eq(1, reloaded.Count, "重新从磁盘加载后仍为 1 条");
            Eq(true, reloaded.FindImport(invNoNum, h1) == null, "重新加载后已删除记录不会恢复");

            // 2.5 MainForm.DeleteInvoices：移入回收站并同步清除该发票号的全部导入/导出记录与 OCR 缓存
            string delTarget = Path.Combine(tmp, "del_a.pdf");
            string keepTarget = Path.Combine(tmp, "keep_b.pdf");
            File.Copy(f1, delTarget); File.Copy(f2, keepTarget);
            var delInv = InvoiceParser.Parse(delTarget);
            var keepInv = InvoiceParser.Parse(keepTarget);
            string hDel = Organizer.Hash(delTarget), hKeep = Organizer.Hash(keepTarget);
            var histDel = new InvoiceHistory(Path.Combine(tmp, "hist_del.tsv"));
            histDel.RecordImport(delInv, "导入", hDel);
            histDel.RecordExport(new[] { delInv }, "导出批次1");
            histDel.RecordImport(keepInv, "导入", hKeep);
            var ocrDel = new OcrCache(Path.Combine(tmp, "ocr_del.tsv"));
            ocrDel.Put(hDel, delInv);
            ocrDel.Put(hKeep, keepInv);

            // 删除失败时不清理系统记录
            int removedFail; List<string> failList;
            var resFail = MainForm.DeleteInvoices(new[] { delInv }, histDel, ocrDel, p => { throw new IOException("文件被占用"); }, out removedFail, out failList);
            Eq(0, resFail.Count, "删除文件失败时返回 0");
            Eq(1, failList.Count, "记录失败原因");
            Eq(3, histDel.Count, "文件删除失败时不清除历史记录");
            Eq(2, ocrDel.Count, "文件删除失败时不清除 OCR 缓存");

            // 正常删除：文件移出 + 该发票号的导入与导出记录全部清除 + OCR 缓存清除 + 另一张发票不受影响
            int removedOk; List<string> okFails;
            var resOk = MainForm.DeleteInvoices(new[] { delInv }, histDel, ocrDel, p => File.Delete(p), out removedOk, out okFails);
            Eq(1, resOk.Count, "成功删除 1 张发票");
            Eq(0, okFails.Count, "无失败项");
            Eq(false, File.Exists(delTarget), "被删发票文件已移除");
            Eq(true, File.Exists(keepTarget), "其他发票文件不受影响");
            Eq(2, removedOk, "同步清除该发票号的 2 条系统记录（导入+导出）");
            Eq(1, histDel.Count, "历史仅保留未删发票的 1 条记录");
            Eq(true, histDel.FindImport(delInv, hDel) == null && histDel.FindExport(delInv, hDel) == null, "被删发票的导入与导出记录均已清空");
            Eq(true, histDel.FindImport(keepInv, hKeep) != null, "未删发票的记录完好保留");
            Eq(true, ocrDel.TryGet(hDel) == null && ocrDel.TryGet(hKeep) != null, "仅清除被删发票的 OCR 缓存");

            // 3. HistoryForm 包含删除按钮与右键删除菜单；MainForm 包含「删除所选发票…」右键菜单
            var prevCtx = System.Threading.SynchronizationContext.Current;
            try
            {
                using (var mf = new MainForm(new Settings(), histDel))
                {
                    var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
                    var lvM = (ListView)typeof(MainForm).GetField("lv", flags).GetValue(mf);
                    Eq(true, lvM.ContextMenuStrip.Items.Cast<ToolStripItem>().Any(i => i.Text == "删除所选发票…"), "MainForm 列表右键菜单包含「删除所选发票…」");
                }
                using (var hf = new HistoryForm(reloaded))
                {
                    var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
                    var btnDel = (Button)typeof(HistoryForm).GetField("btnDelete", flags).GetValue(hf);
                    var lv = (ListView)typeof(HistoryForm).GetField("lv", flags).GetValue(hf);
                    Eq(true, btnDel != null && btnDel.Text == "删除所选", "HistoryForm 包含「删除所选」按钮");
                    Eq(true, lv.ContextMenuStrip.Items.Cast<ToolStripItem>().Any(i => i.Text == "删除所选记录"), "HistoryForm 右键菜单包含「删除所选记录」");
                }
            }
            finally { System.Threading.SynchronizationContext.SetSynchronizationContext(prevCtx); }
        }
        finally
        {
            try { Directory.Delete(tmp, true); } catch { }
        }
    }

    static void CategoryTagTests()
    {
        // 1. 类目标签提取与去重规则
        var t1 = InvoiceParser.ExtractCategoryTags("*生产生活服务**餐饮服务*餐费");
        Eq("生产生活服务|餐饮服务", string.Join("|", t1), "双星号相邻类目提取且排除末尾明细");

        var t2 = InvoiceParser.ExtractCategoryTags("*生产生活服务*餐饮服务；*生产生活服务*配送相关费用");
        Eq("生产生活服务", string.Join("|", t2), "多行重复类目标签去重");

        var t3 = InvoiceParser.ExtractCategoryTags("*运输服务*客运；*餐饮服务*餐费；*运输服务*快车");
        Eq("运输服务|餐饮服务", string.Join("|", t3), "多行不同类目按顺序去重");

        var t4 = InvoiceParser.ExtractCategoryTags("＊现代服务＊技术服务");
        Eq("现代服务", string.Join("|", t4), "兼容全角星号");

        Eq(0, InvoiceParser.ExtractCategoryTags("餐费无星号").Count, "无星号包围的明细不提取为标签");
        Eq(0, InvoiceParser.ExtractCategoryTags("").Count, "空项目返回空标签");

        var sample = new Invoice { Ok = true, Item = "*生产生活服务**餐饮服务*餐费" };
        Eq("生产生活服务、餐饮服务", sample.CategoryDisplay, "Invoice.CategoryDisplay 格式化展示");
        Eq(true, sample.Summary().Contains("类目标签：生产生活服务、餐饮服务"), "Invoice.Summary 包含类目标签");

        // 1.5 行首 * 漏识补全建议 & 导入前税号/抬头拒收校验
        string sugTag;
        Eq("*生产生活服务*餐饮服务", InvoiceParser.SuggestMissingLeadingStarItem("生产生活服务*餐饮服务", out sugTag), "漏识行首 * 给出补全建议");
        Eq("生产生活服务", sugTag, "漏识行首 * 推断类目标签");
        Eq(null, InvoiceParser.SuggestMissingLeadingStarItem("*生产生活服务*餐饮服务", out sugTag), "已有合法标签不重复建议");
        Eq(null, InvoiceParser.SuggestMissingLeadingStarItem("普通餐费无星号", out sugTag), "无星号明细不误建议");

        var known = new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>("示例科技有限公司", "91110000MA00000001") };
        var invShortTax = new Invoice { Ok = true, BuyerName = "示例科技有限公司", BuyerTaxId = "91110000MA0000001", Amount = 50m };
        Eq(true, InvoiceParser.ValidateForImport(invShortTax, known).Contains("不足 18 位"), "税号不足 18 位拒收");

        var invWrongName = new Invoice { Ok = true, BuyerName = "示例科技有限公可", BuyerTaxId = "91110000MA00000001", Amount = 50m };
        Eq(true, InvoiceParser.ValidateForImport(invWrongName, known).Contains("抬头与税号不匹配"), "同税号抬头写错拒收");

        var invWrongTax = new Invoice { Ok = true, BuyerName = "示例科技有限公司", BuyerTaxId = "91110000MA00000099", Amount = 50m };
        Eq(true, InvoiceParser.ValidateForImport(invWrongTax, known).Contains("税号与抬头不匹配"), "同抬头但税号不匹配拒收");

        var invMissingTax = new Invoice { Ok = true, BuyerName = "示例科技有限公司", BuyerTaxId = "", Amount = 50m };
        Eq(true, InvoiceParser.ValidateForImport(invMissingTax, known).Contains("税号与抬头不匹配"), "同抬头但缺失税号拒收");

        var invNearName = new Invoice { Ok = true, BuyerName = "示例科技有限公可", BuyerTaxId = "", Amount = 50m };
        Eq(true, InvoiceParser.ValidateForImport(invNearName, known).Contains("疑似写错"), "无税号但抬头与已知公司形近错字拒收");

        var invGood = new Invoice { Ok = true, BuyerName = "示例科技有限公司", BuyerTaxId = "91110000MA00000001", Amount = 50m };
        Eq("", InvoiceParser.ValidateForImport(invGood, known), "正确 18 位税号与抬头校验通过");

        // MainImporter 端到端拒收：17 位税号 PDF 不入库、进入 Blocked
        string tmpVal = Path.Combine(Path.GetTempPath(), "pm_val_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmpVal);
        try
        {
            var badSample = new SampleInvoice
            {
                Number = "26110000000000000066",
                BuyerName = "示例科技有限公可",
                BuyerTaxId = "91110000MA0000001", // 故意 17 位
                SellerName = "示例餐饮有限公司",
                SellerTaxId = "91110000MA00000099",
                Item = "*生产生活服务*餐费",
                Date = new DateTime(2026, 12, 10),
                Amount = 66.00m
            };
            string badPdf = badSample.Save(Path.Combine(tmpVal, "bad_tax.pdf"));
            var cfgVal = new Settings { RootDir = Path.Combine(tmpVal, "root") };
            cfgVal.EnsureSubDirs();
            cfgVal.AddCompany("示例科技有限公司", "91110000MA00000001");
            var histVal = new InvoiceHistory(Path.Combine(tmpVal, "h.tsv"));
            using (var impVal = new MainImporter(cfgVal, histVal))
            {
                var sumBad = impVal.ImportFiles(new[] { badPdf }).GetAwaiter().GetResult();
                Eq(0, sumBad.Imported.Count, "税号不足 18 位发票不入库");
                Eq(1, sumBad.Blocked.Count, "税号不足 18 位发票被拒收拦截");
                Eq(true, sumBad.Blocked[0].Detail.Contains("不足 18 位"), "拒收原因明确提示税号不足 18 位");
            }
            // ApplyOcrCategoryFixes 确认补全后写回 OcrCache
            string imgFix = Path.Combine(tmpVal, "fix.png");
            File.WriteAllBytes(imgFix, new byte[] { 1, 2, 3, 4 });
            var invFix = new Invoice { Ok = true, Path = imgFix, FileName = "fix.png", Item = "生产生活服务*餐饮服务", Amount = 22.10m };
            var ocrFix = new OcrCache(Path.Combine(tmpVal, "ocr_fix.tsv"));
            Eq(1, MainForm.ApplyOcrCategoryFixes(new[] { invFix }, ocrFix), "确认补全返回修正 1 张");
            Eq("*生产生活服务*餐饮服务", invFix.Item, "项目名已补全行首 *");
            Eq("生产生活服务", invFix.CategoryDisplay, "补全后类目标签可正常提取");
            Eq("*生产生活服务*餐饮服务", new OcrCache(Path.Combine(tmpVal, "ocr_fix.tsv")).TryGet(Organizer.Hash(imgFix)).Item, "补全结果已持久化到 OcrCache");

            // 所有图片 OCR 发票导入前必触发 ConfirmOcrInvoice：用户取消则跳过；用户纠偏并确认后以用户结果为准写入缓存并按正确抬头归档
            string ocrImgPath = Path.Combine(tmpVal, "ocr_typo.png");
            using (var bmp = new System.Drawing.Bitmap(200, 120))
            using (var g = System.Drawing.Graphics.FromImage(bmp)) { g.Clear(System.Drawing.Color.White); bmp.Save(ocrImgPath, System.Drawing.Imaging.ImageFormat.Png); }
            var typoPage = new OcrPage { Width = 1000, Height = 600 };
            typoPage.Words.Add(new OcrWordBox { Text = "发票号码：26110000000000000055", Left = 650, Top = 40, Width = 300, Height = 18 });
            typoPage.Words.Add(new OcrWordBox { Text = "名称：示例科技有限公可", Left = 60, Top = 140, Width = 240, Height = 18 });
            typoPage.Words.Add(new OcrWordBox { Text = "统一社会信用代码：91110000MA00000001", Left = 60, Top = 172, Width = 360, Height = 18 });
            typoPage.Words.Add(new OcrWordBox { Text = "项目名称", Left = 60, Top = 230, Width = 90, Height = 18 });
            typoPage.Words.Add(new OcrWordBox { Text = "单位", Left = 420, Top = 230, Width = 50, Height = 18 });
            typoPage.Words.Add(new OcrWordBox { Text = "生产生活服务*餐饮服务", Left = 60, Top = 265, Width = 240, Height = 18 });
            typoPage.Words.Add(new OcrWordBox { Text = "合计", Left = 60, Top = 400, Width = 50, Height = 18 });
            typoPage.Words.Add(new OcrWordBox { Text = "（小写）¥22.10", Left = 680, Top = 450, Width = 180, Height = 18 });
            var prevOcr = ImageInvoiceParser.CustomOcrEngine;
            ImageInvoiceParser.CustomOcrEngine = _ => typoPage;
            try
            {
                var ocrStore = new OcrCache(Path.Combine(tmpVal, "ocr_typo.tsv"));
                using (var impCancel = new MainImporter(cfgVal, histVal) { ConfirmOcrInvoice = _ => false, OcrCacheStore = ocrStore })
                {
                    var sCan = impCancel.ImportFiles(new[] { ocrImgPath }).GetAwaiter().GetResult();
                    Eq(0, sCan.Imported.Count, "用户取消 OCR 核对时不入库");
                    Eq(1, sCan.Skipped.Count, "用户取消 OCR 核对时记为跳过");
                }
                using (var impAccept = new MainImporter(cfgVal, histVal)
                {
                    ConfirmOcrInvoice = i => { i.BuyerName = "示例科技有限公司"; i.Item = "*生产生活服务*餐饮服务"; return true; },
                    OcrCacheStore = ocrStore
                })
                {
                    var sAcc = impAccept.ImportFiles(new[] { ocrImgPath }).GetAwaiter().GetResult();
                    Eq(1, sAcc.Imported.Count, "用户核对纠偏并确认后导入成功");
                    Eq(0, sAcc.Blocked.Count, "纠偏后校验通过不被拒收");
                    Eq("示例科技有限公司", sAcc.Imported[0].Invoice.BuyerName, "以用户确认的抬头为准");
                    Eq("生产生活服务", sAcc.Imported[0].Invoice.CategoryDisplay, "以用户确认的类目标签为准");
                    Eq(true, sAcc.Imported[0].Target.Contains("示例科技有限公司_91110000MA00000001"), "按用户确认的标准抬头目录归档");
                    Eq("示例科技有限公司", ocrStore.TryGet(Organizer.Hash(ocrImgPath)).BuyerName, "用户确认的抬头已写入 OCR 缓存");
                }
                // 测试 OcrConfirmForm UI 表单初始化与 ApplyToInvoice
                var prevSync = System.Threading.SynchronizationContext.Current;
                try
                {
                    var formInv = new Invoice { Ok = true, Path = ocrImgPath, FileName = "ocr_typo.png", Amount = 22.10m, Number = "26110000000000000055", BuyerName = "示例科技有限公可", BuyerTaxId = "91110000MA00000001", Item = "生产生活服务*餐饮服务" };
                    using (var dlg = new OcrConfirmForm(formInv, known))
                    {
                        var fFlags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
                        var tbBuyer = (TextBox)typeof(OcrConfirmForm).GetField("txtBuyer", fFlags).GetValue(dlg);
                        var tbItem = (TextBox)typeof(OcrConfirmForm).GetField("txtItem", fFlags).GetValue(dlg);
                        tbBuyer.Text = "示例科技有限公司";
                        tbItem.Text = "*生产生活服务*餐饮服务";
                        string applyErr;
                        Eq(true, dlg.ApplyToInvoice(out applyErr), "OcrConfirmForm.ApplyToInvoice 校验通过");
                        Eq("示例科技有限公司", formInv.BuyerName, "OcrConfirmForm 写回用户纠偏抬头");
                        Eq("生产生活服务", formInv.CategoryDisplay, "OcrConfirmForm 写回用户纠偏类目标签");
                    }
                }
                finally { System.Threading.SynchronizationContext.SetSynchronizationContext(prevSync); }
            }
            finally { ImageInvoiceParser.CustomOcrEngine = prevOcr; }
        }
        finally { try { Directory.Delete(tmpVal, true); } catch { } }

        // 2. 多标签 OR 筛选 + 与公司筛选 AND 组合
        var invA1 = new Invoice { Ok = true, Number = "1001", BuyerName = "甲公司", BuyerTaxId = "TAX_A", Item = "*生产生活服务**餐饮服务*餐费", Amount = 50m, Path = "a1.pdf", FileName = "a1.pdf" };
        var invA2 = new Invoice { Ok = true, Number = "1002", BuyerName = "甲公司", BuyerTaxId = "TAX_A", Item = "*运输服务*客运服务", Amount = 30m, Path = "a2.pdf", FileName = "a2.pdf" };
        var invB1 = new Invoice { Ok = true, Number = "1003", BuyerName = "乙公司", BuyerTaxId = "TAX_B", Item = "*餐饮服务*团餐", Amount = 80m, Path = "b1.pdf", FileName = "b1.pdf" };

        var orSet = new HashSet<string>(new[] { "餐饮服务", "运输服务" }, StringComparer.OrdinalIgnoreCase);
        Eq(true, MainForm.MatchesCategoryFilter(invA1, orSet), "多标签 OR 命中餐饮服务");
        Eq(true, MainForm.MatchesCategoryFilter(invA2, orSet), "多标签 OR 命中运输服务");
        Eq(false, MainForm.MatchesCategoryFilter(invA2, new HashSet<string>(new[] { "餐饮服务" }, StringComparer.OrdinalIgnoreCase)), "未命中已选标签返回 false");
        Eq(true, MainForm.MatchesCategoryFilter(invA2, new HashSet<string>(StringComparer.OrdinalIgnoreCase)), "未选标签时全部通过");

        // 3. 主窗口列与 公司(AND) + 多标签(OR) 联动筛选
        var prevCtx = System.Threading.SynchronizationContext.Current;
        string tmp = Path.Combine(Path.GetTempPath(), "pm_cat_ui_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmp);
        try
        {
            var cfg = new Settings();
            cfg.AddCompany("甲公司", "TAX_A");
            cfg.AddCompany("乙公司", "TAX_B");
            var hist = new InvoiceHistory(Path.Combine(tmp, "h.tsv"));
            var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
            using (var form = new MainForm(cfg, hist))
            {
                var lv = (ListView)typeof(MainForm).GetField("lv", flags).GetValue(form);
                Eq(true, lv.Columns.Cast<ColumnHeader>().Any(c => c.Name == "category" && c.Text == "类目标签"), "主窗口表格包含「类目标签」列");

                var allList = (List<Invoice>)typeof(MainForm).GetField("all", flags).GetValue(form);
                var shownList = (List<Invoice>)typeof(MainForm).GetField("shown", flags).GetValue(form);
                var cmb = (ComboBox)typeof(MainForm).GetField("cmbCompany", flags).GetValue(form);
                var selCats = (HashSet<string>)typeof(MainForm).GetField("selectedCategories", flags).GetValue(form);
                var refreshCats = typeof(MainForm).GetMethod("RefreshAvailableCategories", flags);
                var refilter = typeof(MainForm).GetMethod("Refilter", flags);

                allList.AddRange(new[] { invA1, invA2, invB1 });
                refreshCats.Invoke(form, null);
                refilter.Invoke(form, null);
                Eq(3, shownList.Count, "未筛选时显示全部 3 张发票");

                // 仅选标签：餐饮服务 -> invA1, invB1
                selCats.Add("餐饮服务");
                refilter.Invoke(form, null);
                Eq(2, shownList.Count, "仅按「餐饮服务」筛选显示 2 张");

                // 标签多选（OR）：餐饮服务 OR 运输服务 -> 3 张
                selCats.Add("运输服务");
                refilter.Invoke(form, null);
                Eq(3, shownList.Count, "多选「餐饮服务 OR 运输服务」显示 3 张");

                // 公司(甲公司) AND 标签(餐饮服务 OR 运输服务) -> invA1, invA2（排除乙公司）
                cmb.SelectedIndex = 1;
                refilter.Invoke(form, null);
                Eq(2, shownList.Count, "甲公司 AND (餐饮服务 OR 运输服务) 显示 2 张");
                Eq(true, shownList.All(i => i.BuyerName == "甲公司"), "筛选结果全部属于甲公司");

                // 公司(甲公司) AND 标签(餐饮服务) -> 仅 invA1
                selCats.Remove("运输服务");
                refilter.Invoke(form, null);
                Eq(1, shownList.Count, "甲公司 AND 餐饮服务 仅显示 1 张");
                Eq("1001", shownList[0].Number, "精确命中甲公司餐饮发票");

                // 级联二级筛选：切换到「乙公司」后，类目标签可选集合只保留乙公司的标签（不含甲公司独有的「运输服务」与「生产生活服务」）
                var availCats = (List<string>)typeof(MainForm).GetField("availableCategories", flags).GetValue(form);
                selCats.Add("运输服务"); // 故意勾选甲公司独有标签
                cmb.SelectedIndex = 2;  // 切换为乙公司（触发 SelectedIndexChanged -> RefreshAvailableCategories + Refilter）
                Eq(1, availCats.Count, "切换乙公司后二级类目标签集合仅剩乙公司的 1 个标签");
                Eq("餐饮服务", availCats[0], "乙公司可选标签为「餐饮服务」");
                Eq(false, selCats.Contains("运输服务"), "切换公司后自动清除新公司不存在的已选标签");
                Eq(1, shownList.Count, "切换乙公司后列表正确显示乙公司的 1 张发票");
                Eq("1003", shownList[0].Number, "命中乙公司发票");
            }
        }
        finally
        {
            System.Threading.SynchronizationContext.SetSynchronizationContext(prevCtx);
            try { Directory.Delete(tmp, true); } catch { }
        }
    }

    static async System.Threading.Tasks.Task ImageOcrAndCacheTests(string f1)
    {
        string tmp = Path.Combine(Path.GetTempPath(), "pm_img_ocr_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmp);
        try
        {
            // 1. 纯逻辑坐标解析 + OCR 常见噪声容错（Y 代替 ¥）+ 国税查验二维码交叉校验
            var mockPage = new OcrPage { Width = 1000, Height = 650 };
            mockPage.Words.Add(new OcrWordBox { Text = "电子发票（普通发票）", Left = 350, Top = 30, Width = 300, Height = 28 });
            mockPage.Words.Add(new OcrWordBox { Text = "发票号码：", Left = 680, Top = 40, Width = 90, Height = 18 });
            mockPage.Words.Add(new OcrWordBox { Text = "26110000000000000077", Left = 775, Top = 40, Width = 190, Height = 18 });
            mockPage.Words.Add(new OcrWordBox { Text = "开票日期：2026年12月01日", Left = 680, Top = 68, Width = 220, Height = 18 });
            mockPage.Words.Add(new OcrWordBox { Text = "名称：示例科技有限公司", Left = 60, Top = 140, Width = 240, Height = 18 });
            mockPage.Words.Add(new OcrWordBox { Text = "名称：示例餐饮有限公司", Left = 560, Top = 140, Width = 240, Height = 18 });
            mockPage.Words.Add(new OcrWordBox { Text = "统一社会信用代码：91110000MA00000001", Left = 60, Top = 172, Width = 360, Height = 18 });
            mockPage.Words.Add(new OcrWordBox { Text = "项目名称", Left = 60, Top = 230, Width = 90, Height = 18 });
            mockPage.Words.Add(new OcrWordBox { Text = "单位", Left = 420, Top = 230, Width = 50, Height = 18 });
            mockPage.Words.Add(new OcrWordBox { Text = "*生产生活服务**餐饮服务*餐费", Left = 60, Top = 265, Width = 280, Height = 18 });
            mockPage.Words.Add(new OcrWordBox { Text = "合计", Left = 60, Top = 410, Width = 50, Height = 18 });
            mockPage.Words.Add(new OcrWordBox { Text = "价税合计（大写）", Left = 60, Top = 450, Width = 160, Height = 18 });
            mockPage.Words.Add(new OcrWordBox { Text = "（小写）Y 128.50", Left = 680, Top = 450, Width = 180, Height = 18 });

            var inv = new Invoice();
            ImageInvoiceParser.FillFromOcr(inv, mockPage);
            Eq(true, inv.Ok, "OCR 坐标解析成功");
            Eq(128.50m, inv.Amount, "OCR 容错识别 Y 128.50 为 128.50");
            Eq("示例科技有限公司", inv.BuyerName, "OCR 左半页识别购买方抬头");
            Eq("示例餐饮有限公司", inv.SellerName, "OCR 右半页识别销售方抬头");
            Eq("91110000MA00000001", inv.BuyerTaxId, "OCR 识别购买方税号");
            Eq("26110000000000000077", inv.Number, "OCR 识别发票号码");
            Eq(new DateTime(2026, 12, 1), inv.Date.Value, "OCR 识别开票日期");
            Eq("生产生活服务、餐饮服务", inv.CategoryDisplay, "OCR 识别并去重类目标签");

            // 国税查验二维码覆盖发票号与开票日期
            var invQr = new Invoice();
            ImageInvoiceParser.FillFromOcr(invQr, mockPage, new[] { "01,10,011002600111,26110000000000000088,121.23,20261205,123456,ABCD" });
            Eq("26110000000000000088", invQr.Number, "国税查验二维码优先提供发票号");
            Eq(new DateTime(2026, 12, 5), invQr.Date.Value, "国税查验二维码优先提供开票日期");

            // 2. OcrCache 缓存读写、宽限期保留与孤儿自动清理
            string cachePath = Path.Combine(tmp, "PiaoMate.ocr.tsv");
            var t0 = new DateTime(2026, 11, 1);
            var tMid = new DateTime(2026, 11, 25);
            var tNow = new DateTime(2026, 12, 10);
            var cache = new OcrCache(cachePath, t0);
            cache.Put("HASH_ALIVE", inv, t0);
            cache.Put("HASH_OLD_ORPHAN", inv, t0);        // 39 天前，超过 30 天宽限期
            cache.Put("HASH_RECENT_ORPHAN", inv, tMid);   // 15 天前，在 30 天宽限期内
            Eq(3, cache.Count, "OcrCache 写入 3 条");
            int pruned = cache.PruneOrphans(new[] { "HASH_ALIVE" }, tNow, graceDays: 30);
            Eq(1, pruned, "PruneOrphans 清理 1 条超期孤儿缓存");
            Eq(2, cache.Count, "PruneOrphans 保留存活项与宽限期内孤儿项");

            var cacheReloaded = new OcrCache(cachePath, tNow);
            Eq(2, cacheReloaded.Count, "OcrCache 清理结果已持久化");
            Eq(true, cacheReloaded.TryGet("HASH_ALIVE", tNow) != null, "存活项保留");
            Eq(true, cacheReloaded.TryGet("HASH_RECENT_ORPHAN", tNow) != null, "宽限期内孤儿保留");
            Eq(true, cacheReloaded.TryGet("HASH_OLD_ORPHAN", tNow) == null, "超期孤儿已删除");

            // 3. 图片发票全链路：InputRouter -> Organizer（保留 .png）-> Exporter（保留 .png）-> 同号优先保留 PDF
            string pngPath = Path.Combine(tmp, "sample_invoice.png");
            using (var bmp = new System.Drawing.Bitmap(400, 260))
            using (var g = System.Drawing.Graphics.FromImage(bmp))
            {
                g.Clear(System.Drawing.Color.White);
                bmp.Save(pngPath, System.Drawing.Imaging.ImageFormat.Png);
            }
            var prevEngine = ImageInvoiceParser.CustomOcrEngine;
            ImageInvoiceParser.CustomOcrEngine = _ => mockPage;
            try
            {
                var hist = new InvoiceHistory(Path.Combine(tmp, "img_hist.tsv"));
                using (var router = new InputRouter(hist))
                {
                    var routed = await router.RouteFiles(new[] { pngPath });
                    Eq(1, routed.Count, "InputRouter 识别无网址二维码的图片发票");
                    Eq(RouteKind.OrganizePdf, routed[0].Kind, "图片发票路由为 OrganizePdf");
                    Eq(128.50m, routed[0].Invoice.Amount, "路由阶段解析出图片发票金额");
                }
                string arcDir = Path.Combine(tmp, "arc");
                var parsedImg = ImageInvoiceParser.ParseImage(pngPath, cacheReloaded);
                var orgRes = Organizer.Organize(new[] { parsedImg }, arcDir, false, hist, "整理");
                Eq(true, orgRes[0].Verified && orgRes[0].Target.EndsWith(".png", StringComparison.OrdinalIgnoreCase), "Organizer 归档图片发票保留 .png 扩展名");

                // 导出保留 .png 扩展名
                string expDir = Path.Combine(tmp, "exp");
                var archivedInv = ImageInvoiceParser.ParseImage(orgRes[0].Target, cacheReloaded);
                string dest = Exporter.Export(new[] { archivedInv }, expDir, tNow);
                Eq(true, archivedInv.Path.EndsWith(".png", StringComparison.OrdinalIgnoreCase) && File.Exists(archivedInv.Path), "Exporter 导出图片发票保留 .png 扩展名");
                Eq(true, File.ReadAllText(Path.Combine(dest, "清单.txt")).Contains("128.50"), "导出清单包含图片发票金额");

                // 同发票号 PDF + PNG 列表去重时优先保留 PDF
                var pdfSame = new Invoice { Ok = true, Number = "26110000000000000077", Path = f1, FileName = Path.GetFileName(f1), Amount = 128.50m };
                int hidden;
                var dedup = MainForm.DeduplicateInvoices(new[] { archivedInv, pdfSame }, out hidden);
                Eq(1, dedup.Count, "同号 PDF + PNG 去重为 1 条");
                Eq(true, dedup[0].Path.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase), "同号 PDF + PNG 优先保留 PDF");
            }
            finally { ImageInvoiceParser.CustomOcrEngine = prevEngine; }

            // 4. 若本机安装有 Windows 中文 OCR，实测真实识别一张虚构发票 PNG
            if (ImageInvoiceParser.IsWindowsOcrAvailable())
            {
                string realPng = Path.Combine(tmp, "real_ocr_test.png");
                using (var bmp = new System.Drawing.Bitmap(1200, 760))
                using (var g = System.Drawing.Graphics.FromImage(bmp))
                using (var fTitle = new System.Drawing.Font("Microsoft YaHei", 22f, System.Drawing.FontStyle.Bold))
                using (var fBody = new System.Drawing.Font("Microsoft YaHei", 15f))
                {
                    g.Clear(System.Drawing.Color.White);
                    g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                    g.DrawString("电子发票（普通发票）", fTitle, System.Drawing.Brushes.Black, 420, 30);
                    g.DrawString("发票号码：26110000000000000099", fBody, System.Drawing.Brushes.Black, 760, 40);
                    g.DrawString("开票日期：2026年12月08日", fBody, System.Drawing.Brushes.Black, 760, 75);
                    g.DrawString("名称：示例科技有限公司", fBody, System.Drawing.Brushes.Black, 60, 160);
                    g.DrawString("名称：示例餐饮有限公司", fBody, System.Drawing.Brushes.Black, 640, 160);
                    g.DrawString("统一社会信用代码：91110000MA00000001", fBody, System.Drawing.Brushes.Black, 60, 200);
                    g.DrawString("项目名称", fBody, System.Drawing.Brushes.Black, 60, 270);
                    g.DrawString("单位", fBody, System.Drawing.Brushes.Black, 500, 270);
                    g.DrawString("*生产生活服务*餐饮服务", fBody, System.Drawing.Brushes.Black, 60, 315);
                    g.DrawString("合计", fBody, System.Drawing.Brushes.Black, 60, 470);
                    g.DrawString("价税合计（大写）壹佰元整", fBody, System.Drawing.Brushes.Black, 60, 520);
                    g.DrawString("（小写）¥100.00", fBody, System.Drawing.Brushes.Black, 760, 520);
                    g.DrawString("测试样例 · 虚构数据 · 非真实发票", fBody, System.Drawing.Brushes.Gray, 60, 620);
                    bmp.Save(realPng, System.Drawing.Imaging.ImageFormat.Png);
                }
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var realInv = ImageInvoiceParser.ParseImage(realPng, new OcrCache(Path.Combine(tmp, "real_ocr.tsv")));
                sw.Stop();
                Console.WriteLine("Windows 离线 OCR 实测耗时：" + sw.ElapsedMilliseconds + " ms（识别结果：Ok=" + realInv.Ok + ", Amount=" + realInv.Amount + ", Number=" + realInv.Number + ", Buyer=" + realInv.BuyerName + "）");
                Eq(true, realInv.Ok, "真实 Windows OCR 识别成功");
                Eq(100.00m, realInv.Amount, "真实 Windows OCR 识别金额 100.00");
                Eq("26110000000000000099", realInv.Number, "真实 Windows OCR 识别发票号码");
                Eq("示例科技有限公司", realInv.BuyerName, "真实 Windows OCR 识别购买方抬头");
            }
        }
        finally
        {
            try { Directory.Delete(tmp, true); } catch { }
        }
    }

    static async System.Threading.Tasks.Task TaxBureauAndBwjfTests(string f1)
    {
        string tmp = Path.Combine(Path.GetTempPath(), "fp_tax_bwjf_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmp);
        try
        {
            var none = System.Threading.CancellationToken.None;
            byte[] pdfBytes = File.ReadAllBytes(f1);

            // 1. 电子税务局数电发票交付页识别 + HTTP 412 走内置浏览器获取模式
            const string taxUrl = "https://dppt.example.chinatax.gov.cn:8443/v/2_26000000000000000001_TESTCODE";
            Eq(true, Downloader.IsTaxBureauDeliveryUrl(taxUrl), "识别电子税务局 dppt 交付链接");
            Eq(false, Downloader.IsTaxBureauDeliveryUrl("https://evilchinatax.gov.cn:8443/v/2_1_TEST"), "拒绝伪造 chinatax 后缀域名");
            Eq(false, Downloader.IsTaxBureauDeliveryUrl("https://www.chinatax.gov.cn/news/1"), "非交付页不误判为电子税务局交付链接");

            Func<Uri, System.Threading.CancellationToken, System.Threading.Tasks.Task<FetchResult>> err412 =
                (u, ct) => { throw new Exception("服务器返回 412 Precondition Failed"); };

            using (var dl = new Downloader(err412, null))
            {
                var oTax = await dl.FromText(taxUrl, Path.Combine(tmp, "dl_tax"), none);
                Eq(true, !oTax.Ok && oTax.NeedsBrowser && oTax.BrowserDownloadOnly && oTax.Message.Contains("电子税务局"), "412 电子税务局链接转内置浏览器下载模式");

                var oOther = await dl.FromText("https://fp.example.test/invoice?id=1", Path.Combine(tmp, "dl_other"), none);
                Eq(true, !oOther.Ok && oOther.NeedsBrowser && !oOther.BrowserDownloadOnly && oOther.Message.Contains("412"), "普通站点 412 转内置浏览器");
            }

            string taxQrPng = Path.Combine(tmp, "tax_qr.png");
            using (var q = QrEncoder.Encode(taxUrl)) q.Save(taxQrPng, System.Drawing.Imaging.ImageFormat.Png);

            using (var router = new InputRouter(new InvoiceHistory(Path.Combine(tmp, "hist_tax.tsv")), err412, null))
            {
                var item = (await router.RouteFiles(new[] { taxQrPng }, none)).Single();
                Eq(RouteKind.IssueInBrowser, item.Kind, "电子税务局 412 二维码路由为内置浏览器");
                Eq(true, item.BrowserDownloadOnly, "电子税务局 412 标记为仅下载模式（免选抬头）");
                Eq(taxUrl, item.Url, "电子税务局 412 保留原链接");
            }

            var taxCfg = new Settings { RootDir = Path.Combine(tmp, "root_tax") };
            taxCfg.EnsureSubDirs();
            using (var importer = new MainImporter(taxCfg, new InvoiceHistory(Path.Combine(tmp, "hist_tax2.tsv")), err412, null))
            {
                var sum = await importer.ImportFiles(new[] { taxQrPng }, none);
                Eq(0, sum.Unsupported.Count, "电子税务局 412 不再归入不支持");
                Eq(1, sum.BrowserItems.Count, "电子税务局 412 进入 BrowserItems");
                Eq(true, sum.BrowserItems[0].DownloadOnly && sum.BrowserItems[0].Url == taxUrl, "BrowserEntry 保留 DownloadOnly 与原链接");
                Eq(true, sum.FormatReport().Contains("需在内置浏览器获取发票"), "纯下载型浏览器项文案区分于开票申请");
            }

            // 2. 百望金赋（bwjf.cn）适配：支持未编码嵌套 pdfUrl/ofdUrl/xmlUrl 与 allEleDeliveryError 的 jflj 短链中转
            Eq(null, SiteAdapter.Find(new Uri("https://evilbwjf.cn/allEleDeliverySuccess?pdfUrl=https://fp.bwjf.cn/a.pdf")), "百望金赋拒绝伪造域名");
            Eq(null, BwjfAdapter.ExtractDeliveryLink(new Uri("https://www.bwjf.cn/allEleDeliveryError?jflj=https%3A%2F%2Fevil.example.test%2Fu%2F1")), "jflj 拒绝非 bwjf.cn 域");

            string rawPdf = "https://fp.bwjf.cn/downSignInvoice?enterpriseCode=1001&sellerName=%25E7%25A4%25BA%25E4%25BE%258B&jflx=pdf&fplxdm=82&sign=abc123&accountType=2";
            string rawOfd = "https://fp.bwjf.cn/downSignInvoice?enterpriseCode=1001&sellerName=%25E7%25A4%25BA%25E4%25BE%258B&jflx=ofd&fplxdm=82&sign=abc123&accountType=2";
            string rawXml = "https://fp.bwjf.cn/downSignInvoice?enterpriseCode=1001&sellerName=%25E7%25A4%25BA%25E4%25BE%258B&jflx=xml&fplxdm=82&sign=abc123&accountType=2";
            string successUrl = "https://www.bwjf.cn/allEleDeliverySuccess?serialNumber=1001&pdfUrl=" + rawPdf + "&ofdUrl=" + rawOfd + "&xmlUrl=" + rawXml + "&fplxdm=82&gmfnsrsbh=91110000MA00000001&jshj=100.00";
            string shortUrl = "https://fp.bwjf.cn/u/MOCKSHORT01";
            string errorUrl = "https://www.bwjf.cn/allEleDeliveryError?enterpriseCode=1001&fphm=26110000000000000001&jflj=" + Uri.EscapeDataString(shortUrl);

            Eq(rawPdf, BwjfAdapter.ExtractEmbeddedUrl(new Uri(successUrl).Query, "pdfUrl"), "百望金赋未转义 pdfUrl 精确截取并保留 %25 编码");
            Eq(rawOfd, BwjfAdapter.ExtractEmbeddedUrl(new Uri(successUrl).Query, "ofdUrl"), "百望金赋未转义 ofdUrl 精确截取");
            Eq(rawXml, BwjfAdapter.ExtractEmbeddedUrl(new Uri(successUrl).Query, "xmlUrl"), "百望金赋未转义 xmlUrl 在重复键处精确截断");
            Eq("https://fp.bwjf.cn/downSignInvoice?jflx=pdf&sign=xyz",
               BwjfAdapter.ExtractEmbeddedUrl("?pdfUrl=" + Uri.EscapeDataString("https://fp.bwjf.cn/downSignInvoice?jflx=pdf&sign=xyz") + "&ofdUrl=x", "pdfUrl"),
               "百望金赋 URL 编码格式 pdfUrl 正常解码");

            Func<Uri, System.Threading.CancellationToken, System.Threading.Tasks.Task<FetchResult>> bwjfGet = (u, ct) =>
            {
                string s = u.AbsoluteUri;
                if (s == errorUrl)
                    return System.Threading.Tasks.Task.FromResult(new FetchResult { FinalUri = u, ContentType = "text/html", Body = System.Text.Encoding.UTF8.GetBytes("<html><body><div id=app>页面加载中...</div></body></html>") });
                if (s == shortUrl)
                    return System.Threading.Tasks.Task.FromResult(new FetchResult { FinalUri = new Uri(successUrl), ContentType = "text/html", Body = System.Text.Encoding.UTF8.GetBytes("<html><body><div id=app></div></body></html>") });
                if (s == rawPdf)
                    return System.Threading.Tasks.Task.FromResult(new FetchResult { FinalUri = u, ContentType = "application/pdf", FileName = "dzfp_mock.pdf", Body = pdfBytes });
                throw new Exception("服务器返回 404 Not Found");
            };

            string bwjfQrPng = Path.Combine(tmp, "bwjf_qr.png");
            using (var q = QrEncoder.Encode(errorUrl)) q.Save(bwjfQrPng, System.Drawing.Imaging.ImageFormat.Png);

            using (var router = new InputRouter(new InvoiceHistory(Path.Combine(tmp, "hist_bwjf.tsv")), bwjfGet, null))
            {
                var item = (await router.RouteFiles(new[] { bwjfQrPng }, none)).Single();
                Eq(RouteKind.DownloadUrl, item.Kind, "百望金赋 allEleDeliveryError 二维码路由为自动下载");
            }

            var bwjfCfg = new Settings { RootDir = Path.Combine(tmp, "root_bwjf") };
            bwjfCfg.EnsureSubDirs();
            using (var importer = new MainImporter(bwjfCfg, new InvoiceHistory(Path.Combine(tmp, "hist_bwjf2.tsv")), bwjfGet, null))
            {
                var sum = await importer.ImportFiles(new[] { bwjfQrPng }, none);
                Eq(1, sum.Imported.Count, "百望金赋二维码一键自动下载并整理入库");
                Eq(0, sum.BrowserItems.Count, "百望金赋成功下载不弹内置浏览器");
                Eq(true, File.Exists(sum.Imported[0].Target), "百望金赋归档 PDF 存在");
            }

            // 3. IssueForm 捕获能力：支持 PDF / XML / OFD / ZIP 压缩包并忽略非发票 XML
            string sampleXmlText = "<?xml version=\"1.0\" encoding=\"UTF-8\"?><EInvoice><Header><EIid>26110000000000000088</EIid></Header><EInvoiceData><SellerInformation><SellerName>示例销售有限公司</SellerName></SellerInformation><BuyerInformation><BuyerName>示例科技有限公司</BuyerName><BuyerIdNum>91110000MA00000001</BuyerIdNum></BuyerInformation><BasicInformation><TotalTax-includedAmount>88.50</TotalTax-includedAmount><IssueTime>2026-12-15 10:00:00</IssueTime></BasicInformation><IssuItemInformation><ItemName>*信息技术服务*测试费</ItemName></IssuItemInformation></EInvoiceData></EInvoice>";
            byte[] xmlBytes = System.Text.Encoding.UTF8.GetBytes(sampleXmlText);
            byte[] ofdBytes;
            using (var ms = new MemoryStream())
            {
                using (var z = new System.IO.Compression.ZipArchive(ms, System.IO.Compression.ZipArchiveMode.Create, true))
                {
                    var e1 = z.CreateEntry("OFD.xml");
                    using (var w = new StreamWriter(e1.Open())) w.Write("<?xml version=\"1.0\"?><ofd:OFD xmlns:ofd=\"http://www.ofdspec.org/2016\"/>");
                    var e2 = z.CreateEntry("Doc_0/Attachs/original_invoice.xml");
                    using (var s = e2.Open()) s.Write(xmlBytes, 0, xmlBytes.Length);
                }
                ofdBytes = ms.ToArray();
            }
            byte[] zipBytes;
            using (var ms = new MemoryStream())
            {
                using (var z = new System.IO.Compression.ZipArchive(ms, System.IO.Compression.ZipArchiveMode.Create, true))
                {
                    var eTxt = z.CreateEntry("readme.txt");
                    using (var w = new StreamWriter(eTxt.Open())) w.Write("hello");
                    var eXml = z.CreateEntry("inv.xml");
                    using (var s = eXml.Open()) s.Write(xmlBytes, 0, xmlBytes.Length);
                    var ePdf = z.CreateEntry("inv.pdf");
                    using (var s = ePdf.Open()) s.Write(pdfBytes, 0, pdfBytes.Length);
                }
                zipBytes = ms.ToArray();
            }

            Eq(".pdf", IssueForm.ExtractInvoicePayloads(pdfBytes, "a.bin").Single().Ext, "IssueForm 识别 PDF 字节流");
            Eq(".xml", IssueForm.ExtractInvoicePayloads(xmlBytes, "a.xml", "application/xml").Single().Ext, "IssueForm 识别数电 XML");
            Eq(".ofd", IssueForm.ExtractInvoicePayloads(ofdBytes, "a.ofd").Single().Ext, "IssueForm 识别数电 OFD");
            Eq(0, IssueForm.ExtractInvoicePayloads(System.Text.Encoding.UTF8.GetBytes("<svg></svg>"), "icon.xml", "application/xml").Count, "IssueForm 忽略非发票 XML");
            var fromZip = IssueForm.ExtractInvoicePayloads(zipBytes, "all.zip", "", allowZip: true);
            Eq("inv.pdf,inv.xml", string.Join(",", fromZip.Select(p => p.FileName)), "IssueForm 从下载的 ZIP 压缩包提取发票且优先 PDF");

            // 4. 优化回归：MainImporter 复用路由阶段解析出的平台地址（不重复请求短链/POST 接口）；
            //    诺诺 VALID_CODE_VIEW / VALID_BUYER_NAME_VIEW 标记 DownloadOnly（免弹选抬头窗口）
            int nuonuoShortGets = 0, nuonuoOrderPosts = 0;
            const string nnShort = "https://nnfp.jss.com.cn/invoice/scan/k.do?s=MOCK01!!TEST";
            const string nnPage = "https://nnfp.jss.com.cn/scan-invoice/?paramList=QY_ORDER!!!!!!!MOCK01!!TEST";
            const string nnPdf = "https://oss.jss.com.cn/mock_once.pdf";
            string nnView = "INVOICE_TEMPLATE_VIEW";
            Func<Uri, System.Threading.CancellationToken, System.Threading.Tasks.Task<FetchResult>> nnGet = (u, ct) =>
            {
                if (u.AbsoluteUri == nnShort)
                {
                    nuonuoShortGets++;
                    return System.Threading.Tasks.Task.FromResult(new FetchResult { FinalUri = new Uri(nnPage), ContentType = "text/html", Body = System.Text.Encoding.UTF8.GetBytes("<html></html>") });
                }
                if (u.AbsoluteUri == nnPdf)
                    return System.Threading.Tasks.Task.FromResult(new FetchResult { FinalUri = u, ContentType = "application/pdf", FileName = "mock_once.pdf", Body = pdfBytes });
                throw new Exception("服务器返回 404 Not Found");
            };
            Func<Uri, IDictionary<string, string>, Uri, System.Threading.CancellationToken, System.Threading.Tasks.Task<FetchResult>> nnPost = (u, form, referer, ct) =>
            {
                nuonuoOrderPosts++;
                string body = nnView == "INVOICE_TEMPLATE_VIEW"
                    ? "{\"status\":\"0000\",\"routeView\":\"INVOICE_TEMPLATE_VIEW\",\"data\":{\"invoiceSimpleVo\":{\"url\":\"" + nnPdf + "\"}}}"
                    : "{\"status\":\"0000\",\"routeView\":\"" + nnView + "\",\"data\":{\"invoiceId\":\"INV1\",\"saleTaxNum\":\"91110000MA00000002\"}}";
                return System.Threading.Tasks.Task.FromResult(new FetchResult { FinalUri = u, ContentType = "application/json", Body = System.Text.Encoding.UTF8.GetBytes(body) });
            };
            var optCfg = new Settings { RootDir = Path.Combine(tmp, "root_opt") };
            optCfg.EnsureSubDirs();
            using (var importer = new MainImporter(optCfg, new InvoiceHistory(Path.Combine(tmp, "hist_opt.tsv")), nnGet, nnPost))
            {
                var sum = await importer.ImportText(nnShort, none);
                Eq(1, sum.Imported.Count, "诺诺订单链接经 MainImporter 成功导入");
                Eq(1, nuonuoShortGets, "复用路由结果后仅 GET 一次短链");
                Eq(1, nuonuoOrderPosts, "复用路由结果后仅 POST 一次订单查询接口");

                nnView = "VALID_CODE_VIEW";
                var sumCode = await importer.ImportText(nnShort, none);
                Eq(1, sumCode.BrowserItems.Count, "VALID_CODE_VIEW 转内置浏览器");
                Eq(true, sumCode.BrowserItems[0].DownloadOnly, "VALID_CODE_VIEW 标记 DownloadOnly 免弹选抬头");

                nnView = "MAKE_INVOICE_VIEW";
                var sumMake = await importer.ImportText(nnShort, none);
                Eq(1, sumMake.BrowserItems.Count, "MAKE_INVOICE_VIEW 转内置浏览器");
                Eq(false, sumMake.BrowserItems[0].DownloadOnly, "MAKE_INVOICE_VIEW 仍保持扫码开票模式（需选抬头并自动填表）");
            }

            // 5. 无法自动下载的 HTTP(S) 链接（非 404 微信码）暴露在 ManualBrowserItems，供用户选择用内置浏览器人工操作并自动捕获
            var manualSum = new ImportSummary();
            manualSum.Unsupported.Add(new ImportEntry { Source = "qr.png", Url = "https://nnfp.jss.com.cn/invoice/scan/k.do?s=FAIL1", Detail = "开票失败" });
            manualSum.Unsupported.Add(new ImportEntry { Source = "wx.png", Url = "https://fp.example.com/order?ddh=404", Detail = "访问失败：服务器返回 404。" + Downloader.NotFoundHint });
            manualSum.Failed.Add(new ImportEntry { Source = "err.png", Url = "https://fp.example.com/timeout", Detail = "下载失败：超时" });
            manualSum.BrowserItems.Add(new BrowserEntry { Source = "b.png", Url = "https://fp.example.com/already", Reason = "已在 BrowserItems" });
            manualSum.Failed.Add(new ImportEntry { Source = "dup.png", Url = "https://fp.example.com/already", Detail = "重复链接" });
            manualSum.Unsupported.Add(new ImportEntry { Source = "noturl", Url = "纯文本", Detail = "不是网址" });
            var manual = manualSum.ManualBrowserItems;
            Eq(2, manual.Count, "ManualBrowserItems 过滤掉微信404码、重复项及非网址");
            Eq(true, manual.All(m => m.DownloadOnly), "ManualBrowserItems 默认使用人工获取/自动捕获模式（免选抬头）");
            Eq("https://fp.example.com/timeout,https://nnfp.jss.com.cn/invoice/scan/k.do?s=FAIL1",
               string.Join(",", manual.Select(m => m.Url)), "ManualBrowserItems 包含失败链接和 Unsupported 链接");
        }
        finally { try { Directory.Delete(tmp, true); } catch { } }
    }

    static IEnumerable<TControl> FindControls<TControl>(Control root) where TControl : Control
    {
        foreach (Control c in root.Controls)
        {
            if (c is TControl tc) yield return tc;
            foreach (var sub in FindControls<TControl>(c)) yield return sub;
        }
    }
}








