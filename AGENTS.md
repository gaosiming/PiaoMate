# Repository Guidelines

## Project Structure & Module Organization

`PiaoMate` is intended to be published as open source. Real invoices, personal configuration and company names/tax IDs must never be committed; see `.gitignore` and the section below.

Keep local real sample documents in `mock/` (git-ignored; only `mock/README.md` is tracked). When implementation begins, group application code in `src/` and automated tests in `tests/`, unless the selected framework requires another layout. Document new directories and entry points here when they are introduced.

## Build, Test, and Development Commands

No build, run, lint, or test commands are configured yet. Do not assume that `npm test`, `pytest`, or another framework command is available.

From the repository root, use these PowerShell commands to inspect the workspace:

- `Get-ChildItem -Force` — list top-level entries, including hidden files.
- `Get-ChildItem mock -File` — list available sample documents.

When adding a toolchain, document its installation steps and exact build, run, and test commands alongside its dependency manifest.

## Coding Style & Naming Conventions

No language-specific style or formatter is established. Follow the chosen language’s standard conventions, use consistent indentation, and add formatter configuration with the first implementation. Prefer descriptive module and function names. Avoid unrelated formatting changes and preserve existing sample filenames unless a change is necessary and documented.

## Testing Guidelines

No testing framework or coverage threshold exists yet. Add tests alongside new behavior and document how to execute them. If PDF processing is implemented, cover valid documents, malformed input, and missing files. Use synthetic or anonymized fixtures, with names that describe the scenario.

## Commit & Pull Request Guidelines

No Git metadata or commit history is available in this workspace. Until conventions are established, use short, imperative commit subjects, such as `Add PDF input validation`.

Pull requests should describe the change, explain validation performed, link relevant issues when available, and include screenshots for visible interface changes. Explicitly note checks that could not be run.

## Sample Data & Security

Treat invoice PDFs as potentially sensitive. Do not commit credentials, personal information, or real invoice data without appropriate authorization. Prefer anonymized samples and exclude generated exports and local configuration from version control when Git is initialized.

## 当前实现（v1.4.4）

- 技术栈：C# WinForms，目标 .NET Framework 4.8（Windows 10/11 自带，无需安装运行时）；PDF 解析使用 PdfPig，依赖 DLL 已嵌入 exe，单文件便携。
- 二维码识别使用 ZXing.Net（同样嵌入 exe）；下载用 `System.Net.Http`，删除原文件用 `Microsoft.VisualBasic` 移入回收站。
- `src/`：`Program.cs`（入口、嵌入 DLL 加载）、`InvoiceParser.cs`（按文字坐标解析 PDF 发票，并按扩展名/内容特征将 `.xml`/`.ofd` 分发给 `XmlInvoiceParser`）、`XmlInvoiceParser.cs`（纯逻辑、不得依赖 WinForms：解析数电发票 XML 的发票号/开票日期/价税合计/购买方抬头税号/项目名称并禁用 DTD/XXE；OFD 使用 `System.IO.Compression` 解压提取内嵌发票 XML 后复用同一解析器，不做 OFD 页面渲染）、`Matcher.cs`（子集和，最接近目标金额）、`Exporter.cs`（移动文件并保留原扩展名 + 清单.txt）、`Settings.cs`（备选公司可在配置文件中用 `CompanyN=名称|税号` 修改/新增；源码中没有内置公司，内置公司来自嵌入资源 `builtin.companies.txt`，仅内部版构建 `-p:Edition=Internal` 时由 `internal\companies.txt` 嵌入，`Settings.IsInternalEdition` 判断，标题栏显示「（内部版）」；配置保存于 exe 同目录 `PiaoMate.config`，不可写时退回 `%APPDATA%`）、`MainForm.cs`（主界面：凑金额导出；顶部工具栏为「整理发票」「下载发票」入口）、`Organizer.cs`（按 抬头_税号 分类复制、SHA256 校验、确认后删除原文件）、`OrganizeForm.cs`（整理界面）、`Downloader.cs`（链接/二维码下载：跟随跳转、从页面提取 PDF 链接、查验二维码识别；`QrDecoder` 基于 ZXing，不论图片大小都会试缩小（双三次插值平滑翻拍屏幕的像素纹理/摩尔纹）；网址返回 404 时提示改用微信扫码（`Downloader.NotFoundHint`，常见于微信小程序入口码；`ImportSummary.WeChatOnlyUrls` 列出这类链接，主窗口导入后用 `WeChatQrForm`（`src/WeChatQrForm.cs`，`QrEncoder` 重新生成二维码，最多显示 4 个，可复制到剪贴板）直接显示供手机微信扫；下载窗口标为「需微信扫码」，双击/右键可再显示）；网络访问可注入以便离线测试）、`DownloadForm.cs`（下载界面，下载后自动整理）、`IssueForm.cs`（扫码开票：内置 WebView2 浏览器，自动填写抬头/税号/手机/邮箱并红框标出提交按钮，**不自动提交**；捕获页面中的 PDF 后自动整理；`IssuePicker` 选择抬头）、`ShellHelper.cs`（资源管理器中打开目录并选中文件）、`InputRouter.cs`（输入路由，纯逻辑、不得依赖 WinForms，经 `MainImporter` 接入主窗口：文件路径/文字/图片/`ClipboardInput` → `RouteItem` 列表，分类为 整理 PDF/下载链接/内置浏览器开票/扫描文件夹/不支持，并带 `InvoiceHistory` 门禁状态；网页分类规则须与 `Downloader` 保持一致，GET/POST 可注入；二维码内容只按网址处理，不访问本地路径）、`MainImporter.cs`（主窗口拖拽/粘贴导入：分发路由结果、写导入记录、汇总；单个文件、文件夹、下载链接都须走历史门禁；只对根目录以外且 SHA-256 一致的源文件在确认后移入回收站，绝不清空回收站）、`RootScanner.cs`（首次设置/更换根目录后的初始化扫描，纯逻辑、不得依赖 WinForms：列出根目录下发票库/导出/下载暂存以外的 PDF（跳过目录链接和隐藏系统目录），确认后经 `MainImporter` 导入，回收原文件以发票库为界（拖拽导入仍以根目录为界）；配置项 `InitialScanRoot` 记录已扫描过的根目录，扫描被取消时不记录）、`ChangelogForm.cs`（工具栏「更新日志」窗口，显示嵌入 exe 的 `CHANGELOG.md`）、`DisclaimerForm.cs`（免责声明：嵌入 exe 的 `docs/免责声明.md`；`Program.Main` 在主窗口前调用 `EnsureAccepted`，配置项 `DisclaimerAccepted` 与 `DisclaimerForm.Version` 不同就弹窗，须勾选同意，不同意退出；声明有实质修改时把 `Version` 加 1；工具栏「免责声明」只读查看）、`SiteAdapters.cs`（开票平台适配器：`SiteAdapter` 基类 + `SiteAdapter.All` 注册表；`Downloader` 跟随跳转后若最终网址被某适配器 `CanHandle`，就调用其 `Resolve` 通过平台接口取得 PDF 地址；已适配：`NuonuoAdapter` 诺诺网——`printQrcode?paramList=` 页 → POST `/scan2/getIvcDetailShow.do` → `data.invoiceSimpleVo.url`；订单扫码开票页（`/invoice/scan/k.do?s=` → `/scan-invoice/?paramList=QY_ORDER!…`，首段为开票模式，`OrderApis` 映射到 `/scan2/…/index.do`）按 `routeView` 处理：`MAKE_INVOICE_VIEW` 转内置浏览器（只查询不提交）、`VALID_BUYER_NAME_VIEW` 用配置的公司抬头（`SiteContext.BuyerNames`，由 `Downloader`/`InputRouter` 的 `BuyerNames` 委托提供，最多 10 个）调 `/scan2/validateForGetIvcDetail.do`、`INVOICE_STATUS_VIEW`/`INVOICE_LIST_VIEW` 中已开具的按 `invoiceId` 取发票，开票失败/开具中给出平台原因并设 `SiteResult.Final`（不再引导去浏览器）。`BaiwangAdapter` 百望云——`pis.baiwang.com/smkp-vue/…?param=加密参数`（或 `state` 中的 `f`/`param`）→ 以 param 为 JSON 请求体 POST `/bwmg/mix/bw/previewInvoiceQd` → `data[].eInvoiceUrl`，无地址时用 `/bwmg/mix/bw/downloadFormat?param=…&formatType=PDF`（`natural=00` 走 `/bwmg/nature-dlg/web/dlg/invoice/`）。适配器需要原始 JSON 请求体时，在表单中放 `SiteContext.RawBodyKey`。新增平台时继承 `SiteAdapter` 并加入 `All`，在测试中用注入的 GET/POST 模拟接口，数据用虚构样例）。JSON 解析用 `System.Web.Extensions` 的 `JavaScriptSerializer`。WebView2 托管 DLL 嵌入 exe，原生 `WebView2Loader.dll` 按架构嵌入为 `native.<arch>.WebView2Loader.dll`，运行时释放到 `%LOCALAPPDATA%\PiaoMate\WebView2Loader\`；配置新增 `Phone`、`Email`、`IssueCompany`。
- 目录约定：配置项 `RootDir`（发票根目录）是界面上唯一的目录设置，其下为 `发票库`（按 抬头_税号 归档）、`导出`、`下载暂存`；生效路径一律取 `Settings.EffectiveInvoiceDir`（默认即发票库）、`EffectiveExportDir`、`EffectiveArchiveDir`、`StagingOrTemp()`（无根目录时回退系统临时目录），不要直接读 `InvoiceDir/ExportDir/ArchiveDir`——它们只是旧版配置的覆盖值。旧配置（无 `RootDir`）加载时依次取 导出/整理/发票目录作根目录，原路径继续生效（原默认的 `导出目录\发票整理` 固定写入 `ArchiveDir`），不移动文件；`ChangeRootDir()` 换根时清空覆盖值，失败则还原。`EnsureSubDirs()` 按需创建并校验写权限，扫描、导出、打开子窗体前调用；扫描用 `IsManagedOutput()` 跳过导出和下载暂存。
- `tests/PiaoMate.Tests/`：控制台测试，运行 `dotnet run --project tests\PiaoMate.Tests`。测试发票由 `SampleInvoice.cs` 在运行时用 PdfPig 生成（虚构数据，需系统字体 Deng.ttf 或 simhei.ttf，或用环境变量 `PIAOMATE_TEST_FONT` 指定 .ttf）；`mock/` 中若有本地真实样例，只做「能识别」检查，不在源码中写入任何真实数据。下载测试用模拟网络，不联网。手动联网检查：`dotnet run --project tests\PiaoMate.Tests -- --live <网址>`。
- `tools/probe/`：PDF 文字坐标探查小工具，仅开发调试用。
- 版本与更新日志：版本号在 `src/PiaoMate.csproj` 的 `<Version>`；每次改动记到根目录 `CHANGELOG.md` 的 `## [未发布]`（分组 `### 新增/改进/修复`），可用 `.\tools\release.ps1 -AddNote "说明" [-Type 修复]` 记录，`-Changes` 查看未发布改动，`-History` 列出已发布版本。
- 构建发布：`powershell -NoProfile -ExecutionPolicy Bypass -File tools\release.ps1 [-Bump minor|major | -Version x.y.z] [-Notes "…"] [-Edition All|Public|Internal]`——升版本号、把「未发布」改为 `## [版本] - 日期`、跑测试、编译、生成 `build/dist/` 下的目录与 zip（exe、使用说明、快速使用手册、更新日志.md；zip 不含个人配置），失败时还原版本号和日志；默认（All）同时生成公开版 `PiaoMate-v<版本>`（开源发布用）和内部版 `PiaoMate-v<版本>-内部版`（存在 `internal\companies.txt` 时；个人配置只带到内部版旁）。「未发布」为空时拒绝发版（`-AllowEmpty` 可强制）。默认只保留最近 2 个版本号的目录（`-Keep`）。`-Rebuild` 重新生成当前版本。测试会校验 `CHANGELOG.md` 含当前版本。

## 仓库文件

- `.github/`：Issue 模板（问题反馈、开票平台适配请求——提醒不要公开发票链接）、PR 模板、CI（`workflows/ci.yml`：windows-latest 下载霞鹜文楷字体（SHA256 校验）作为 `PIAOMATE_TEST_FONT` 运行测试，用 `release.ps1 -Rebuild -Edition Public -SkipTests` 生成公开版并上传为构建物料；推送 `v*` 标签时校验与 csproj 版本一致，并把公开版 zip 发布到 GitHub Release，已存在则覆盖附件）。
- `CONTRIBUTING.md`（开发与适配指南）、`SECURITY.md`（隐私问题私下报告）。
- `docs/images/main.png`：README 截图，只用虚构发票生成。

## 名称

- 软件名「票小秘」，英文/程序集/仓库名 `PiaoMate`。配置文件 `PiaoMate.config`（exe 旁，不可写时 `%APPDATA%\PiaoMate\`，见 `Settings.FindConfig`）；数据目录 `%LOCALAPPDATA%\PiaoMate\`。

## 开源与内部版

- 公开版（默认构建）不含任何公司信息；内部版的公司列表在 `internal\companies.txt`（git-ignored，示例 `internal\companies.example.txt`）。
- 文档、测试、示例只用虚构数据（如 `示例科技有限公司`、`91110000MA00000001`）。
- 免责声明在 `docs/免责声明.md`（随发布包分发，CI 发布时附在 Release 说明末尾；README、使用说明、快速使用手册中有摘要）。测试生成的虚构发票页面上必须标注「非真实发票」（有测试校验）。
- README 顶部宣传图 `docs/images/social-preview.png`（1280×640，也用作 GitHub 社交预览图，数据均为虚构）；主界面截图 `docs/images/main.png`。
