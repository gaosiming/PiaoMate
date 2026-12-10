using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace PiaoMate
{
    /// <summary>GitHub 最新版本信息。</summary>
    public class UpdateInfo
    {
        public Version Version;
        public string TagName = "";
        public string ReleaseUrl = "";
        public string DownloadUrl = "";
        public string AssetName = "";
        public long AssetSize;
        public string Notes = "";
        public string VersionText { get { return Version != null ? Version.ToString(3) : TagName.TrimStart('v', 'V'); } }
    }

    /// <summary>
    /// 自动更新核心逻辑（纯逻辑，不依赖 WinForms，网络访问可注入以便离线测试）：
    /// - 异步查询 GitHub Latest Release；
    /// - 校验 HTTPS 与受信任 GitHub 域名；
    /// - 下载公开版 zip 并用 ZipArchive 安全提取 PiaoMate.exe 与随包文档（绝不覆盖 PiaoMate.config / PiaoMate.history.tsv）；
    /// - 生成临时批处理脚本等待当前进程退出、替换 exe 并自动重启。
    /// </summary>
    public static class Updater
    {
        public const string RepoOwner = "gaosiming";
        public const string RepoName = "PiaoMate";
        public const string LatestReleaseApi = "https://api.github.com/repos/" + RepoOwner + "/" + RepoName + "/releases/latest";
        public const string ReleasesPageUrl = "https://github.com/" + RepoOwner + "/" + RepoName + "/releases";

        /// <summary>最大允许下载包体积（100 MB）。</summary>
        public const long MaxPackageBytes = 100L * 1024 * 1024;
        /// <summary>允许从发布包中同步更新的文件名白名单（绝不包含用户配置与历史记录）。</summary>
        static readonly HashSet<string> AllowedPackageFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "PiaoMate.exe",
            "LICENSE.txt",
            "THIRD-PARTY-NOTICES.txt",
            "使用说明.md",
            "快速使用手册.md",
            "免责声明.md",
            "更新日志.md"
        };

        static readonly string[] TrustedHosts =
        {
            "github.com",
            "api.github.com",
            "objects.githubusercontent.com",
            "release-assets.githubusercontent.com",
            "github-releases.githubusercontent.com",
            "codeload.github.com"
        };

        static readonly Regex VerRe = new Regex(@"^[vV]?(\d+)\.(\d+)(?:\.(\d+))?(?:[-+].*)?$");

        static Updater()
        {
            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch { }
        }

        public static Version CurrentVersion
        {
            get
            {
                var v = Assembly.GetExecutingAssembly().GetName().Version;
                return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
            }
        }

        /// <summary>解析形如 "v1.2.1" / "1.2.1" / "v1.2" 的版本号为 3 段 Version。</summary>
        public static bool TryParseVersion(string text, out Version version)
        {
            version = null;
            if (string.IsNullOrWhiteSpace(text)) return false;
            var m = VerRe.Match(text.Trim());
            if (!m.Success) return false;
            int maj, min, pat = 0;
            if (!int.TryParse(m.Groups[1].Value, out maj) || !int.TryParse(m.Groups[2].Value, out min)) return false;
            if (m.Groups[3].Success && !int.TryParse(m.Groups[3].Value, out pat)) return false;
            version = new Version(maj, min, pat);
            return true;
        }

        /// <summary>比较两个 3 段版本号，latest 严格大于 current 时返回 true。</summary>
        public static bool IsNewer(Version latest, Version current)
        {
            if (latest == null || current == null) return false;
            var a = new Version(latest.Major, latest.Minor, Math.Max(0, latest.Build));
            var b = new Version(current.Major, current.Minor, Math.Max(0, current.Build));
            return a > b;
        }

        /// <summary>校验 URL 为 HTTPS 且属于受信任的 GitHub 域名（含精确匹配或子域）。</summary>
        public static bool IsTrustedUrl(string url)
        {
            Uri uri;
            if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out uri)) return false;
            if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) return false;
            string host = uri.Host ?? "";
            foreach (var h in TrustedHosts)
            {
                if (string.Equals(host, h, StringComparison.OrdinalIgnoreCase)
                    || host.EndsWith("." + h, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        /// <summary>解析 GitHub /releases/latest 返回的 JSON。draft / prerelease 或无有效 zip 附件返回 null。</summary>
        public static UpdateInfo ParseReleaseJson(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            var ser = new JavaScriptSerializer { MaxJsonLength = 4 * 1024 * 1024 };
            var root = ser.DeserializeObject(json) as Dictionary<string, object>;
            if (root == null) return null;

            if (GetBool(root, "draft") || GetBool(root, "prerelease")) return null;
            string tag = GetString(root, "tag_name");
            Version ver;
            if (!TryParseVersion(tag, out ver)) return null;

            string htmlUrl = GetString(root, "html_url");
            if (!IsTrustedUrl(htmlUrl)) htmlUrl = ReleasesPageUrl;

            string body = GetString(root, "body");
            string dlUrl = "", assetName = "";
            long assetSize = 0;

            var assets = root.ContainsKey("assets") ? root["assets"] as object[] : null;
            if (assets != null)
            {
                string preferred = "PiaoMate-v" + ver.ToString(3) + ".zip";
                Dictionary<string, object> picked = null;
                foreach (var obj in assets)
                {
                    var a = obj as Dictionary<string, object>;
                    if (a == null) continue;
                    string name = GetString(a, "name");
                    string url = GetString(a, "browser_download_url");
                    if (!name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) || !IsTrustedUrl(url)) continue;
                    if (string.Equals(name, preferred, StringComparison.OrdinalIgnoreCase)) { picked = a; break; }
                    if (picked == null && name.StartsWith("PiaoMate-", StringComparison.OrdinalIgnoreCase)) picked = a;
                    else if (picked == null) picked = a;
                }
                if (picked != null)
                {
                    assetName = GetString(picked, "name");
                    dlUrl = GetString(picked, "browser_download_url");
                    assetSize = GetLong(picked, "size");
                }
            }

            if (dlUrl.Length == 0) return null;
            return new UpdateInfo
            {
                Version = ver,
                TagName = tag,
                ReleaseUrl = htmlUrl,
                DownloadUrl = dlUrl,
                AssetName = assetName,
                AssetSize = assetSize,
                Notes = body
            };
        }

        /// <summary>异步检查 GitHub 是否有新版本；无新版本返回 null。</summary>
        public static async Task<UpdateInfo> CheckLatestAsync(
            Version currentVersion = null,
            CancellationToken ct = default(CancellationToken),
            Func<string, CancellationToken, Task<string>> fetchJson = null)
        {
            var cur = currentVersion ?? CurrentVersion;
            string json = fetchJson != null
                ? await fetchJson(LatestReleaseApi, ct).ConfigureAwait(false)
                : await DefaultFetchJsonAsync(LatestReleaseApi, cur, ct).ConfigureAwait(false);
            var info = ParseReleaseJson(json);
            if (info == null || !IsNewer(info.Version, cur)) return null;
            return info;
        }

        static async Task<string> DefaultFetchJsonAsync(string url, Version cur, CancellationToken ct)
        {
            using (var client = CreateHttpClient(cur, TimeSpan.FromSeconds(10)))
            using (var resp = await client.GetAsync(url, ct).ConfigureAwait(false))
            {
                resp.EnsureSuccessStatusCode();
                return await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
            }
        }

        static HttpClient CreateHttpClient(Version cur, TimeSpan timeout)
        {
            var handler = new HttpClientHandler { AllowAutoRedirect = true, AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate };
            var client = new HttpClient(handler) { Timeout = timeout };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("PiaoMate/" + (cur ?? CurrentVersion).ToString(3));
            client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            client.DefaultRequestHeaders.CacheControl = new CacheControlHeaderValue { NoCache = true, NoStore = true };
            client.DefaultRequestHeaders.Pragma.ParseAdd("no-cache");
            return client;
        }

        /// <summary>下载发布包 zip 并解压出 PiaoMate.exe 及随包文档到 stagedDir，返回 stagedDir 路径。</summary>
        public static async Task<string> DownloadAndStageAsync(
            UpdateInfo info,
            string workDir,
            IProgress<int> progress = null,
            CancellationToken ct = default(CancellationToken),
            Func<string, string, IProgress<int>, CancellationToken, Task> downloadFile = null)
        {
            if (info == null || !IsTrustedUrl(info.DownloadUrl))
                throw new InvalidOperationException("更新包下载地址无效或不受信任。");
            Directory.CreateDirectory(workDir);
            string zipPath = Path.Combine(workDir, "update.zip");
            if (downloadFile != null)
                await downloadFile(info.DownloadUrl, zipPath, progress, ct).ConfigureAwait(false);
            else
                await DefaultDownloadFileAsync(info.DownloadUrl, zipPath, info.AssetSize, progress, ct).ConfigureAwait(false);

            string stagedDir = Path.Combine(workDir, "staged");
            ExtractPackage(zipPath, stagedDir);
            return stagedDir;
        }

        static async Task DefaultDownloadFileAsync(string url, string destPath, long expectedSize, IProgress<int> progress, CancellationToken ct)
        {
            using (var client = CreateHttpClient(CurrentVersion, TimeSpan.FromMinutes(5)))
            using (var resp = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
            {
                resp.EnsureSuccessStatusCode();
                if (resp.RequestMessage != null && resp.RequestMessage.RequestUri != null && !IsTrustedUrl(resp.RequestMessage.RequestUri.AbsoluteUri))
                    throw new InvalidOperationException("更新包跳转到了不受信任的域名。");
                long total = resp.Content.Headers.ContentLength ?? expectedSize;
                if (total > MaxPackageBytes) throw new InvalidOperationException("更新包体积超出限制。");

                using (var src = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false))
                using (var dst = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
                {
                    var buf = new byte[81920];
                    long readTotal = 0;
                    int lastPct = -1;
                    int n;
                    while ((n = await src.ReadAsync(buf, 0, buf.Length, ct).ConfigureAwait(false)) > 0)
                    {
                        readTotal += n;
                        if (readTotal > MaxPackageBytes) throw new InvalidOperationException("更新包体积超出限制。");
                        await dst.WriteAsync(buf, 0, n, ct).ConfigureAwait(false);
                        if (progress != null && total > 0)
                        {
                            int pct = (int)Math.Min(100, readTotal * 100 / total);
                            if (pct != lastPct) { lastPct = pct; progress.Report(pct); }
                        }
                    }
                }
            }
            if (progress != null) progress.Report(100);
        }

        /// <summary>
        /// 从 zip 中安全提取白名单文件到 stagedDir（防 Zip Slip，且校验 PiaoMate.exe 为有效 PE 可执行文件）。
        /// </summary>
        public static void ExtractPackage(string zipPath, string stagedDir)
        {
            if (Directory.Exists(stagedDir)) Directory.Delete(stagedDir, true);
            Directory.CreateDirectory(stagedDir);
            bool foundExe = false;
            using (var zip = ZipFileOpenRead(zipPath))
            {
                foreach (var entry in zip.Entries)
                {
                    if (string.IsNullOrEmpty(entry.Name)) continue; // 目录项
                    string fileName = Path.GetFileName(entry.Name);
                    if (!AllowedPackageFiles.Contains(fileName)) continue;
                    // 只接受顶层或单层子目录下的文件，防止嵌套奇怪路径
                    string[] segs = entry.FullName.Replace('\\', '/').Trim('/').Split('/');
                    if (segs.Length > 2 || segs.Any(s => s == "..")) continue;
                    string dest = Path.Combine(stagedDir, fileName);
                    using (var es = entry.Open())
                    using (var fs = new FileStream(dest, FileMode.Create, FileAccess.Write, FileShare.None))
                        es.CopyTo(fs);
                    if (string.Equals(fileName, "PiaoMate.exe", StringComparison.OrdinalIgnoreCase))
                        foundExe = true;
                }
            }
            if (!foundExe) throw new InvalidOperationException("更新包中未找到 PiaoMate.exe。");
            string exePath = Path.Combine(stagedDir, "PiaoMate.exe");
            if (!IsValidPeExecutable(exePath))
                throw new InvalidOperationException("下载的 PiaoMate.exe 校验失败（文件损坏或非可执行程序）。");
        }

        static ZipArchive ZipFileOpenRead(string zipPath)
        {
            return new ZipArchive(new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read), ZipArchiveMode.Read, false);
        }

        /// <summary>校验文件头部为 PE 可执行文件（MZ 魔数）且体积合理。</summary>
        public static bool IsValidPeExecutable(string path)
        {
            try
            {
                var fi = new FileInfo(path);
                if (!fi.Exists || fi.Length < 64) return false;
                var hdr = new byte[2];
                using (var fs = File.OpenRead(path))
                    return fs.Read(hdr, 0, 2) == 2 && hdr[0] == (byte)'M' && hdr[1] == (byte)'Z';
            }
            catch { return false; }
        }

        /// <summary>探测目标目录是否可写，用于更新前预检。</summary>
        public static bool CanWriteDirectory(string dir)
        {
            try
            {
                string probe = Path.Combine(dir, ".pm_upd_" + Guid.NewGuid().ToString("N") + ".tmp");
                using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose)) { }
                return true;
            }
            catch { return false; }
        }

        /// <summary>
        /// 生成自替换并重启的批处理脚本内容（CRLF，UTF-8 无 BOM + chcp 65001 支持中文路径）：
        /// 等待旧进程退出 -> 复制 stagedDir 中的白名单文件到 targetDir -> 启动新 exe -> 清理临时目录。
        /// </summary>
        public static string BuildUpdateScript(int pid, string stagedDir, string targetDir, string exeName, string workDir)
        {
            string targetExe = Path.Combine(targetDir, exeName);
            string stagedExe = Path.Combine(stagedDir, "PiaoMate.exe");
            var sb = new StringBuilder();
            sb.AppendLine("@echo off");
            sb.AppendLine("chcp 65001 >nul");
            sb.AppendLine("setlocal");
            sb.AppendLine("set \"PID=" + pid + "\"");
            sb.AppendLine("set \"STAGED=" + stagedDir.TrimEnd('\\') + "\"");
            sb.AppendLine("set \"TARGET=" + targetDir.TrimEnd('\\') + "\"");
            sb.AppendLine("set \"TARGET_EXE=" + targetExe + "\"");
            sb.AppendLine("set \"STAGED_EXE=" + stagedExe + "\"");
            sb.AppendLine("set \"WORKDIR=" + workDir.TrimEnd('\\') + "\"");
            sb.AppendLine("set /a COUNT=0");
            sb.AppendLine(":wait_exit");
            sb.AppendLine("tasklist /FI \"PID eq %PID%\" 2>nul | find \"%PID%\" >nul");
            sb.AppendLine("if %ERRORLEVEL%==0 (");
            sb.AppendLine("  set /a COUNT+=1");
            sb.AppendLine("  if %COUNT% GEQ 20 goto do_copy");
            sb.AppendLine("  ping -n 2 127.0.0.1 >nul");
            sb.AppendLine("  goto wait_exit");
            sb.AppendLine(")");
            sb.AppendLine(":do_copy");
            sb.AppendLine("set /a TRY=0");
            sb.AppendLine(":copy_exe");
            sb.AppendLine("copy /Y \"%STAGED_EXE%\" \"%TARGET_EXE%\" >nul 2>&1");
            sb.AppendLine("if %ERRORLEVEL% NEQ 0 (");
            sb.AppendLine("  set /a TRY+=1");
            sb.AppendLine("  if %TRY% LSS 10 (");
            sb.AppendLine("    ping -n 2 127.0.0.1 >nul");
            sb.AppendLine("    goto copy_exe");
            sb.AppendLine("  )");
            sb.AppendLine("  goto cleanup");
            sb.AppendLine(")");
            // 同步更新随包说明文档（不包含配置和历史文件）
            foreach (var doc in AllowedPackageFiles.Where(f => !string.Equals(f, "PiaoMate.exe", StringComparison.OrdinalIgnoreCase)).OrderBy(f => f, StringComparer.Ordinal))
            {
                sb.AppendLine("if exist \"%STAGED%\\" + doc + "\" copy /Y \"%STAGED%\\" + doc + "\" \"%TARGET%\\" + doc + "\" >nul 2>&1");
            }
            sb.AppendLine("start \"\" \"%TARGET_EXE%\"");
            sb.AppendLine(":cleanup");
            sb.AppendLine("rmdir /S /Q \"%WORKDIR%\" >nul 2>&1");
            sb.AppendLine("endlocal");
            sb.AppendLine("del /F /Q \"%~f0\" >nul 2>&1");
            return sb.ToString();
        }

        /// <summary>写出并启动自替换脚本（静默窗口），调用方随后应退出当前进程。</summary>
        public static void LaunchApplyScript(string stagedDir, string workDir)
        {
            string currentExe = Process.GetCurrentProcess().MainModule.FileName;
            string targetDir = Path.GetDirectoryName(currentExe);
            string exeName = Path.GetFileName(currentExe);
            int pid = Process.GetCurrentProcess().Id;
            string scriptPath = Path.Combine(Path.GetTempPath(), "PiaoMate_apply_" + Guid.NewGuid().ToString("N") + ".cmd");
            string content = BuildUpdateScript(pid, stagedDir, targetDir, exeName, workDir);
            File.WriteAllText(scriptPath, content, new UTF8Encoding(false));

            var psi = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = "/c \"\"" + scriptPath + "\"\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            Process.Start(psi);
        }

        static string GetString(Dictionary<string, object> d, string key)
        {
            object v;
            return d != null && d.TryGetValue(key, out v) && v != null ? v.ToString() : "";
        }

        static bool GetBool(Dictionary<string, object> d, string key)
        {
            object v;
            return d != null && d.TryGetValue(key, out v) && v is bool && (bool)v;
        }

        static long GetLong(Dictionary<string, object> d, string key)
        {
            object v;
            if (d == null || !d.TryGetValue(key, out v) || v == null) return 0;
            try { return Convert.ToInt64(v); } catch { return 0; }
        }
    }
}
