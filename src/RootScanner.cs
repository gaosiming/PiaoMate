using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace PiaoMate
{
    /// <summary>根目录初始化扫描结果（只读统计，不改动任何文件）。</summary>
    public class RootScanResult
    {
        /// <summary>扫描时的发票根目录。</summary>
        public string RootDir = "";
        /// <summary>发票库以外识别出的发票。</summary>
        public readonly List<Invoice> Invoices = new List<Invoice>();
        /// <summary>无法识别为发票的 PDF 数量。</summary>
        public int Unrecognized;

        public int Count { get { return Invoices.Count; } }
        public decimal TotalAmount { get { return Invoices.Sum(i => i.Amount); } }

        /// <summary>弹窗用的概要：数量、合计金额、按 抬头_税号 分组。</summary>
        public string FormatPromptSummary()
        {
            var sb = new StringBuilder();
            sb.AppendLine("在发票根目录中发现 " + Count + " 张发票库以外的发票，合计 " + Money(TotalAmount) + " 元。");
            const int maxShow = 8;
            var groups = Invoices.GroupBy(Organizer.FolderName, StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).ToList();
            if (groups.Count > 0) sb.AppendLine();
            foreach (var g in groups.Take(maxShow))
                sb.AppendLine("  · " + g.Key + "：" + g.Count() + " 张，" + Money(g.Sum(i => i.Amount)) + " 元");
            if (groups.Count > maxShow) sb.AppendLine("  ……等共 " + groups.Count + " 个抬头");
            if (Unrecognized > 0)
            {
                sb.AppendLine();
                sb.AppendLine("另有 " + Unrecognized + " 个 PDF 无法识别，不会处理。");
            }
            return sb.ToString().TrimEnd();
        }

        static string Money(decimal d) { return d.ToString("F2", CultureInfo.InvariantCulture); }
    }

    /// <summary>
    /// 首次设置 / 更换根目录后的扫描与导入协调（纯逻辑，不依赖 WinForms）：
    /// 找出根目录下发票库以外的发票；确认后复用 <see cref="MainImporter"/> 导入。
    /// </summary>
    public static class RootScanner
    {
        /// <summary>
        /// 列出根目录下发票库、导出、下载暂存以外的 PDF（整棵子树剪枝）。
        /// 同时跳过目录链接（避免循环，或绕回发票库后把归档文件当作原文件）和回收站等隐藏系统目录。
        /// </summary>
        public static List<string> EnumerateOutsideLibraryPdfs(Settings cfg, CancellationToken ct = default(CancellationToken))
        {
            return Enumerate(cfg.RootDir, ExcludedDirs(cfg), ct);
        }

        static string[] ExcludedDirs(Settings cfg)
        {
            return new[] { cfg.EffectiveArchiveDir, cfg.EffectiveExportDir, cfg.StagingDir };
        }

        static List<string> Enumerate(string root, string[] excluded, CancellationToken ct)
        {
            var list = new List<string>();
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) return list;
            var stack = new Stack<string>();
            stack.Push(root);
            while (stack.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                string dir = stack.Pop();
                if (excluded.Any(x => Settings.IsSameOrUnder(dir, x))) continue;
                try
                {
                    list.AddRange(Directory.GetFiles(dir, "*.pdf")
                        .Where(f => f.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)));
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                try
                {
                    foreach (var sub in new DirectoryInfo(dir).GetDirectories())
                    {
                        var a = sub.Attributes;
                        if ((a & FileAttributes.ReparsePoint) != 0) continue;
                        if ((a & FileAttributes.Hidden) != 0 && (a & FileAttributes.System) != 0) continue;
                        stack.Push(sub.FullName);
                    }
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            return list;
        }

        /// <summary>
        /// 后台扫描并解析发票库以外的 PDF。progress(已解析, 总数) 在后台线程回调；取消时抛出 <see cref="OperationCanceledException"/>。
        /// 目录设置在调用时取快照。
        /// </summary>
        public static Task<RootScanResult> ScanOutsideLibraryAsync(Settings cfg, Action<int, int> progress = null, CancellationToken ct = default(CancellationToken))
        {
            string root = cfg.RootDir;
            var excluded = ExcludedDirs(cfg);
            return Task.Run(() =>
            {
                var files = Enumerate(root, excluded, ct);
                if (progress != null) progress(0, files.Count);
                var bag = new ConcurrentBag<Invoice>();
                int done = 0;
                var options = new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) };
                Parallel.ForEach(files, options, f =>
                {
                    bag.Add(InvoiceParser.Parse(f));
                    int d = Interlocked.Increment(ref done);
                    if (progress != null) progress(d, files.Count);
                });
                ct.ThrowIfCancellationRequested();
                var result = new RootScanResult { RootDir = root, Unrecognized = bag.Count(i => !i.Ok) };
                result.Invoices.AddRange(bag.Where(i => i.Ok).OrderBy(i => i.Path, StringComparer.OrdinalIgnoreCase));
                return result;
            }, ct);
        }

        /// <summary>用户确认后导入：与拖入文件走同一套历史门禁、归档和导入记录。</summary>
        public static Task<ImportSummary> ImportAsync(MainImporter importer, RootScanResult scan, CancellationToken ct = default(CancellationToken))
        {
            return importer.ImportFiles(scan.Invoices.Select(i => i.Path).ToList(), ct);
        }

        /// <summary>
        /// 导入后询问是否回收原文件。扫描到的原文件本就在根目录内，因此以发票库为界：
        /// 只回收发票库以外且与归档副本 SHA-256 一致的文件。
        /// </summary>
        public static int RecycleImportedSources(ImportSummary summary, Settings cfg,
            Func<IReadOnlyList<OrganizeItem>, bool> confirm, Action<string> delete = null)
        {
            return MainImporter.RecycleVerifiedSources(summary.LocalOrganized, cfg.EffectiveArchiveDir, confirm, delete);
        }
    }
}
