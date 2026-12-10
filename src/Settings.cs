using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace PiaoMate
{
    /// <summary>简单的 key=value 配置，保存在 exe 同目录（便携）；目录不可写时退回 %APPDATA%。</summary>
    public class Settings
    {
        public const string LibraryFolder = "发票库", ExportFolder = "导出", StagingFolder = "下载暂存";
        /// <summary>发票根目录。界面上只设置它，发票库 / 导出 / 下载暂存都按约定放在它下面。</summary>
        public string RootDir = "";
        /// <summary>以下三项来自旧版配置，非空时优先于根目录下的约定子目录；更换根目录时清空。</summary>
        public string InvoiceDir = "";
        public string ExportDir = "";
        public string ArchiveDir = "";
        /// <summary>扫码开票时自动填写的手机号、邮箱，以及上次选择的开票公司（税号）</summary>
        public string Phone = "", Email = "", IssueCompany = "";
        /// <summary>已同意的免责声明版本（见 DisclaimerForm.Version），为空表示尚未同意。</summary>
        public string DisclaimerAccepted = "";
        /// <summary>已完成初始化扫描（找发票库以外的发票）的根目录。</summary>
        public string InitialScanRoot = "";
        /// <summary>当前根目录是否已做过初始化扫描；未设置根目录时为 false。</summary>
        public bool HasInitialScannedCurrentRoot { get { return RootDir.Length > 0 && SameDir(InitialScanRoot, RootDir); } }
        public void MarkInitialScanDone() { InitialScanRoot = RootDir; }
        /// <summary>发票库（按 抬头_税号 归档）。</summary>
        public string EffectiveArchiveDir
        {
            get
            {
                if (ArchiveDir.Length > 0) return ArchiveDir;
                if (RootDir.Length > 0) return Under(RootDir, LibraryFolder);
                return ExportDir.Length > 0 ? Under(ExportDir, "发票整理") : "";
            }
        }
        public string EffectiveExportDir { get { return ExportDir.Length > 0 ? ExportDir : Under(RootDir, ExportFolder); } }
        /// <summary>主窗口扫描的发票目录，默认为发票库。</summary>
        public string EffectiveInvoiceDir { get { return InvoiceDir.Length > 0 ? InvoiceDir : EffectiveArchiveDir; } }
        /// <summary>根目录下的下载暂存目录；未设置根目录时为空。</summary>
        public string StagingDir { get { return Under(RootDir, StagingFolder); } }
        /// <summary>
        /// 「整理发票」默认的待整理目录：发票目录在发票库之外时用它，否则用根目录；
        /// 根目录就是导出目录时（旧配置推导）留空，避免把已导出的发票当作待整理。
        /// </summary>
        public string OrganizeSourceDir
        {
            get
            {
                string inv = EffectiveInvoiceDir;
                if (inv.Length > 0 && !IsSameOrUnder(inv, EffectiveArchiveDir)) return inv;
                return IsSameOrUnder(RootDir, EffectiveExportDir) ? "" : RootDir;
            }
        }

        /// <summary>下载中间文件的存放位置：优先根目录下的下载暂存，否则系统临时目录下的 fallbackName。</summary>
        public string StagingOrTemp(string fallbackName)
        {
            return StagingDir.Length > 0 ? StagingDir : Path.Combine(Path.GetTempPath(), fallbackName);
        }

        static string Under(string dir, string name)
        {
            if (dir.Length == 0) return "";
            try { return Path.Combine(dir, name); }
            catch (ArgumentException) { return ""; }
        }

        static string Normalize(string dir)
        {
            if (string.IsNullOrWhiteSpace(dir)) return "";
            try { return Path.GetFullPath(dir.Trim()).TrimEnd('\\') + "\\"; }
            catch { return ""; }
        }

        public static bool SameDir(string a, string b)
        {
            return string.Equals(Normalize(a), Normalize(b), StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsSameOrUnder(string path, string dir)
        {
            string p = Normalize(path), d = Normalize(dir);
            return p.Length > 0 && d.Length > 0 && p.StartsWith(d, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>扫描 sourceDir 时是否应跳过该文件：位于导出或下载暂存目录中（除非扫描的就是这些目录）。</summary>
        public bool IsManagedOutput(string file, string sourceDir)
        {
            return new[] { EffectiveExportDir, StagingDir }.Any(d => IsSameOrUnder(file, d) && !IsSameOrUnder(sourceDir, d));
        }

        static bool IsFullPath(string p)
        {
            try
            {
                if (p.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || p.IndexOfAny(new[] { '*', '?' }) >= 0) return false;
                bool unc = p.StartsWith(@"\\");
                bool drive = p.Length >= 3 && char.IsLetter(p[0]) && p[1] == ':' && (p[2] == '\\' || p[2] == '/');
                if (!unc && !drive) return false;
                return p.IndexOf(':', 2) < 0 && Path.GetFullPath(p).Length > 0;
            }
            catch { return false; }
        }

        /// <summary>
        /// 更换根目录：改用根目录下的约定子目录（清空旧版的单独目录设置），并创建子目录。
        /// 与当前根目录相同时保持原设置。路径非法或不可写时抛出异常，原设置不变；不移动任何已有文件。
        /// </summary>
        public void ChangeRootDir(string dir)
        {
            dir = (dir ?? "").Trim();
            if (!IsFullPath(dir)) throw new InvalidOperationException("发票根目录路径无效，请填写完整路径（如 D:\\发票）：" + dir);
            if (SameDir(dir, RootDir)) return;
            string root = RootDir, inv = InvoiceDir, exp = ExportDir, arc = ArchiveDir;
            RootDir = dir; InvoiceDir = ExportDir = ArchiveDir = "";
            try { EnsureSubDirs(); }
            catch { RootDir = root; InvoiceDir = inv; ExportDir = exp; ArchiveDir = arc; throw; }
        }

        /// <summary>按需创建根目录及发票库 / 导出 / 下载暂存目录，并确认可写；失败时抛出带原因的异常。</summary>
        public void EnsureSubDirs()
        {
            if (RootDir.Length == 0) throw new InvalidOperationException("请先选择发票根目录。");
            EnsureWritable("发票根目录", RootDir);
            EnsureWritable(LibraryFolder + "目录", EffectiveArchiveDir);
            EnsureWritable(ExportFolder + "目录", EffectiveExportDir);
            EnsureWritable(StagingFolder + "目录", StagingDir);
        }

        static void EnsureWritable(string label, string dir)
        {
            if (!IsFullPath(dir)) throw new InvalidOperationException(label + "路径无效：" + dir);
            try
            {
                Directory.CreateDirectory(dir);
                string probe = Path.Combine(dir, ".piaomate_" + Guid.NewGuid().ToString("N") + ".tmp");
                using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose)) { }
            }
            catch (Exception ex) { throw new InvalidOperationException(label + "无法创建或不可写：" + dir + "\n原因：" + ex.Message, ex); }
        }

        /// <summary>旧版配置只有单独的目录时推导根目录；原有路径继续生效，不创建、不移动任何文件。</summary>
        void MigrateLegacyDirs()
        {
            if (RootDir.Length > 0) return;
            string root = new[] { ExportDir, ArchiveDir, InvoiceDir }.FirstOrDefault(IsFullPath);
            if (root == null) return;
            // 旧版未单独设置整理目录时用的是 导出目录\发票整理，固定下来避免改变
            if (ArchiveDir.Length == 0 && ExportDir.Length > 0) ArchiveDir = Under(ExportDir, "发票整理");
            RootDir = root;
        }
        public bool Recurse = true;
        public bool DateEnabled = false;
        public DateTime DateFrom = new DateTime(DateTime.Today.Year, 1, 1);
        public DateTime DateTo = DateTime.Today;
        /// <summary>备选公司（名称, 税号），可在配置文件中用 CompanyN=名称|税号 修改或新增</summary>
        public List<KeyValuePair<string, string>> Companies = DefaultCompanies();
        /// <summary>"" = 不筛选；"custom" = 自定义；否则为所选备选公司的税号</summary>
        public string CompanyChoice = "";
        public string CustomName = "";
        public string CustomTaxId = "";
        public string Target = "";
        public int WinW = 1000, WinH = 640;
        /// <summary>主窗口发票列表的列显示顺序（列名用逗号分隔，不含勾选列）。</summary>
        public string MainColOrder = "";
        /// <summary>整理完成后是否自动把原位置的发票文件移入回收站（默认 true）。</summary>
        public bool AutoDeleteAfterOrganize = true;
        /// <summary>勾选「本年度不再提示」时的年份（0 表示每次弹窗询问）。</summary>
        public int AutoDeletePromptYear = 0;

        /// <summary>
        /// 内置备选公司。开源（公开）版没有内置公司；内部版构建时（-p:Edition=Internal）把 internal\companies.txt
        /// 嵌入为资源 builtin.companies.txt，每行「名称|税号」，# 开头为注释。
        /// </summary>
        public static List<KeyValuePair<string, string>> DefaultCompanies()
        {
            return ParseCompanies(BuiltinText());
        }

        /// <summary>是否为内置了公司信息的内部版。</summary>
        public static bool IsInternalEdition { get { return BuiltinText() != null; } }

        static string builtin; static bool builtinLoaded;
        static string BuiltinText()
        {
            if (!builtinLoaded)
            {
                using (var s = typeof(Settings).Assembly.GetManifestResourceStream("builtin.companies.txt"))
                    if (s != null) using (var r = new StreamReader(s, Encoding.UTF8)) builtin = r.ReadToEnd();
                builtinLoaded = true;
            }
            return builtin;
        }

        /// <summary>新增备选公司结果。</summary>
        public enum AddCompanyResult { Invalid, Added, Updated, Exists }

        /// <summary>
        /// 添加一条备选公司（名称、税号），自动去重：
        /// 税号已存在或同名已存在时不重复添加；原记录无税号而新记录有税号时自动补全税号。
        /// </summary>
        public AddCompanyResult AddCompany(string name, string taxId)
        {
            name = CleanLine(name).Trim();
            taxId = CleanLine(taxId).Trim();
            if (name.Length == 0) return AddCompanyResult.Invalid;
            if (taxId.Length > 0 && Companies.Any(c => c.Value.Length > 0 && string.Equals(c.Value, taxId, StringComparison.OrdinalIgnoreCase)))
                return AddCompanyResult.Exists;
            for (int i = 0; i < Companies.Count; i++)
            {
                if (!string.Equals(Companies[i].Key, name, StringComparison.OrdinalIgnoreCase)) continue;
                if (Companies[i].Value.Length == 0 && taxId.Length > 0)
                {
                    Companies[i] = new KeyValuePair<string, string>(Companies[i].Key, taxId);
                    return AddCompanyResult.Updated;
                }
                if (taxId.Length == 0 || Companies[i].Value.Length == 0) return AddCompanyResult.Exists;
            }
            Companies.Add(new KeyValuePair<string, string>(name, taxId));
            return AddCompanyResult.Added;
        }

        public static List<KeyValuePair<string, string>> ParseCompanies(string text)
        {
            var l = new List<KeyValuePair<string, string>>();
            if (string.IsNullOrEmpty(text)) return l;
            foreach (var raw in text.Split('\n'))
            {
                string line = raw.Trim().TrimStart('﻿');
                if (line.Length == 0 || line.StartsWith("#")) continue;
                int p = line.LastIndexOf('|');
                string name = (p < 0 ? line : line.Substring(0, p)).Trim(), tax = p < 0 ? "" : line.Substring(p + 1).Trim();
                if (name.Length > 0) l.Add(new KeyValuePair<string, string>(name, tax));
            }
            return l;
        }

        public const string FileName = "PiaoMate.config";

        static string PortablePath { get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, FileName); } }
        static string RoamingPath
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PiaoMate", FileName); }
        }

        /// <summary>按优先级查找配置：exe 旁（便携）→ %APPDATA%\PiaoMate。</summary>
        public static string FindConfig(string exeDir, string appData)
        {
            foreach (var p in new[] { Path.Combine(exeDir, FileName), Path.Combine(appData, "PiaoMate", FileName) })
                if (File.Exists(p)) return p;
            return null;
        }

        public static Settings Load(string path = null)
        {
            var s = new Settings();
            try
            {
                if (path == null) path = FindConfig(AppDomain.CurrentDomain.BaseDirectory, Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));
                if (path == null || !File.Exists(path)) return s;
                var d = new Dictionary<string, string>();
                foreach (var line in File.ReadAllLines(path, Encoding.UTF8))
                {
                    string trimmed = line.TrimStart('\uFEFF', ' ', '\t');
                    if (trimmed.Length == 0 || trimmed[0] == '#') continue;
                    int i = trimmed.IndexOf('=');
                    if (i > 0) d[trimmed.Substring(0, i).Trim()] = trimmed.Substring(i + 1).Trim();
                }
                string v;
                if (d.TryGetValue("RootDir", out v)) s.RootDir = v;
                if (d.TryGetValue("InvoiceDir", out v)) s.InvoiceDir = v;
                if (d.TryGetValue("ExportDir", out v)) s.ExportDir = v;
                if (d.TryGetValue("ArchiveDir", out v)) s.ArchiveDir = v;
                if (d.TryGetValue("Phone", out v)) s.Phone = v;
                if (d.TryGetValue("Email", out v)) s.Email = v;
                if (d.TryGetValue("IssueCompany", out v)) s.IssueCompany = v;
                if (d.TryGetValue("DisclaimerAccepted", out v)) s.DisclaimerAccepted = v;
                if (d.TryGetValue("InitialScanRoot", out v)) s.InitialScanRoot = v;
                if (d.TryGetValue("Recurse", out v)) s.Recurse = v == "1";
                if (d.TryGetValue("DateEnabled", out v)) s.DateEnabled = v == "1";
                DateTime dt;
                if (d.TryGetValue("DateFrom", out v) && (DateTime.TryParseExact(v, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out dt) || DateTime.TryParse(v, out dt))) s.DateFrom = dt;
                if (d.TryGetValue("DateTo", out v) && (DateTime.TryParseExact(v, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out dt) || DateTime.TryParse(v, out dt))) s.DateTo = dt;
                int n;
                if (d.TryGetValue("CompanyChoice", out v)) s.CompanyChoice = v;
                var comps = new List<KeyValuePair<int, KeyValuePair<string, string>>>();
                foreach (var kv in d)
                {
                    var m = System.Text.RegularExpressions.Regex.Match(kv.Key, @"^Company(\d+)$");
                    int k = kv.Value.LastIndexOf('|');
                    int idx;
                    if (!m.Success || k < 0 || !int.TryParse(m.Groups[1].Value, out idx)) continue;
                    comps.Add(new KeyValuePair<int, KeyValuePair<string, string>>(idx,
                        new KeyValuePair<string, string>(kv.Value.Substring(0, k).Trim(), kv.Value.Substring(k + 1).Trim())));
                }
                if (comps.Count > 0) s.Companies = comps.OrderBy(c => c.Key).Select(c => c.Value).ToList();
                if (d.TryGetValue("CustomName", out v)) s.CustomName = v;
                if (d.TryGetValue("CustomTaxId", out v)) s.CustomTaxId = v;
                if (d.TryGetValue("Target", out v)) s.Target = v;
                if (d.TryGetValue("WinW", out v) && int.TryParse(v, out n) && n >= 600) s.WinW = n;
                if (d.TryGetValue("WinH", out v) && int.TryParse(v, out n) && n >= 400) s.WinH = n;
                if (d.TryGetValue("MainColOrder", out v)) s.MainColOrder = v;
                if (d.TryGetValue("AutoDeleteAfterOrganize", out v)) s.AutoDeleteAfterOrganize = v != "0";
                if (d.TryGetValue("AutoDeletePromptYear", out v) && int.TryParse(v, out n) && n >= 0) s.AutoDeletePromptYear = n;
                s.MigrateLegacyDirs();
            }
            catch { }
            return s;
        }

        static string CleanLine(string s) { return string.IsNullOrEmpty(s) ? "" : s.Replace("\r", "").Replace("\n", ""); }

        public void Save(string path = null)
        {
            var sb = new StringBuilder();
            sb.AppendLine("# 发票根目录，其下为 发票库 / 导出 / 下载暂存；后三项非空时优先（旧版配置保留）");
            sb.AppendLine("RootDir=" + CleanLine(RootDir));
            sb.AppendLine("InvoiceDir=" + CleanLine(InvoiceDir));
            sb.AppendLine("ExportDir=" + CleanLine(ExportDir));
            sb.AppendLine("ArchiveDir=" + CleanLine(ArchiveDir));
            sb.AppendLine("Phone=" + CleanLine(Phone));
            sb.AppendLine("Email=" + CleanLine(Email));
            sb.AppendLine("IssueCompany=" + CleanLine(IssueCompany));
            sb.AppendLine("DisclaimerAccepted=" + CleanLine(DisclaimerAccepted));
            sb.AppendLine("InitialScanRoot=" + CleanLine(InitialScanRoot));
            sb.AppendLine("Recurse=" + (Recurse ? "1" : "0"));
            sb.AppendLine("DateEnabled=" + (DateEnabled ? "1" : "0"));
            sb.AppendLine("DateFrom=" + DateFrom.ToString("yyyy-MM-dd"));
            sb.AppendLine("DateTo=" + DateTo.ToString("yyyy-MM-dd"));
            sb.AppendLine("CompanyChoice=" + CleanLine(CompanyChoice));
            sb.AppendLine("# 备选公司，格式：CompanyN=公司名称|纳税人识别号，可修改或新增（N 为序号）");
            for (int i = 0; i < Companies.Count; i++) sb.AppendLine("Company" + (i + 1) + "=" + CleanLine(Companies[i].Key) + "|" + CleanLine(Companies[i].Value));
            sb.AppendLine("CustomName=" + CleanLine(CustomName));
            sb.AppendLine("CustomTaxId=" + CleanLine(CustomTaxId));
            sb.AppendLine("Target=" + CleanLine(Target));
            sb.AppendLine("WinW=" + WinW);
            sb.AppendLine("WinH=" + WinH);
            sb.AppendLine("MainColOrder=" + CleanLine(MainColOrder));
            sb.AppendLine("AutoDeleteAfterOrganize=" + (AutoDeleteAfterOrganize ? "1" : "0"));
            sb.AppendLine("AutoDeletePromptYear=" + AutoDeletePromptYear);
            if (path != null) { File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false)); return; }
            try { File.WriteAllText(PortablePath, sb.ToString(), new UTF8Encoding(false)); return; }
            catch { }
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(RoamingPath));
                File.WriteAllText(RoamingPath, sb.ToString(), new UTF8Encoding(false));
            }
            catch { }
        }
    }
}



