# 票小秘（PiaoMate）

![票小秘 PiaoMate：电子发票 PDF 管理小工具（示例数据均为虚构）](docs/images/social-preview.png)

![平台](https://img.shields.io/badge/平台-Windows%2010%2F11-0078D6) ![.NET Framework](https://img.shields.io/badge/.NET%20Framework-4.8-512BD4) ![许可协议](https://img.shields.io/badge/许可协议-MIT-green) [![最新版本](https://img.shields.io/github/v/release/gaosiming/PiaoMate?label=%E6%9C%80%E6%96%B0%E7%89%88%E6%9C%AC)](../../releases/latest) [![总下载量](https://img.shields.io/github/downloads/gaosiming/PiaoMate/total?label=%E6%80%BB%E4%B8%8B%E8%BD%BD%E9%87%8F)](../../releases)

Windows 桌面小工具，帮你管理电子发票 PDF：凑金额报销、按抬头分类整理、通过链接/二维码下载发票、扫码开票自动填写。单个 exe，免安装。

## 下载

到 [Releases](../../releases) 下载最新的 `PiaoMate-v<版本>.zip`，解压后双击 `PiaoMate.exe` 即可运行，无需安装。

## 功能

- **主窗口统一导入**：直接把发票 PDF、文件夹或二维码图片拖入主窗口，或在主窗口按 `Ctrl+V` 粘贴发票链接与二维码截图，自动归档到发票库并写入导入导出记录；开票申请页自动在内置浏览器中打开（不自动提交）。归档校验无误后，仅对发票根目录以外的原文件询问是否移入回收站。
- **凑金额导出**：扫描发票目录，按开票日期、公司抬头筛选；输入目标金额，自动勾选合计「不少于目标且最接近」的发票组合，导出到带时间戳的文件夹并生成清单。
- **整理发票 / 下载发票（工具栏高级入口）**：批量按 `抬头_税号\` 分类整理目录，或集中管理多条链接/二维码下载任务（已适配诺诺网、百望云，其他平台按通用方式尝试，欢迎提交适配）。
- **扫码开票**：二维码打开的是开票申请页时，用内置浏览器（WebView2）自动填写抬头、税号、手机、邮箱，并红框标出提交按钮——**由你核对后自己提交**，生成的 PDF 自动整理。
- 列表右键「打开所在目录并选中」「复制文件地址」，鼠标悬停显示发票概要；工具栏「导入导出记录」查重防重复报销，「更新日志」查看版本改动。

![票小秘主界面：输入目标金额后自动勾选最接近的发票组合（示例数据均为虚构）](docs/images/main.png)

使用说明见 [docs/快速使用手册.md](docs/快速使用手册.md) 与 [docs/使用说明.md](docs/使用说明.md)，版本改动见 [CHANGELOG.md](CHANGELOG.md)。

## 运行环境

Windows 10/11（自带 .NET Framework 4.8）。扫码开票需要 Microsoft Edge WebView2 运行时（Windows 11 自带）。

## 从源码构建

需要 [.NET SDK](https://dotnet.microsoft.com/download)（6.0 或更高）。

```powershell
dotnet build src -c Release -o build\out          # 生成 build\out\PiaoMate.exe（依赖已嵌入，单文件）
dotnet run --project tests\PiaoMate.Tests    # 运行测试
```

测试使用运行时生成的**虚构发票**（需要系统字体「等线」Deng.ttf 或「黑体」simhei.ttf；没有时可用环境变量 `PIAOMATE_TEST_FONT` 指定任意中文 `.ttf`，如开源的[霞鹜文楷](https://github.com/lxgw/LxgwWenKai)），不依赖任何真实发票。

## 公开版与内部版

源码中不包含任何公司的抬头和税号。备选公司可在软件配置文件 `PiaoMate.config` 中用 `CompanyN=公司名称|税号` 添加。

如需给自己公司构建**内置备选公司的内部版**：

1. 复制 `internal\companies.example.txt` 为 `internal\companies.txt`，每行填写 `公司名称|税号`（该文件已被 `.gitignore` 排除，不会提交）。
2. 构建：`dotnet build src -c Release -p:Edition=Internal`，或用发布脚本 `.\tools\release.ps1`（同时生成公开版和内部版）。

内部版标题栏显示「（内部版）」。

## 发布

```powershell
.\tools\release.ps1 -AddNote "改动说明" [-Type 新增|改进|修复]   # 记录改动到 CHANGELOG「未发布」
.\tools\release.ps1 [-Bump minor|major] [-Edition All|Public|Internal]
```

脚本会升版本号、写入更新日志、运行测试、编译并打包到 `build\dist\`。

CI（GitHub Actions）每次推送都会构建并运行测试，公开版发布包（exe + 文档）作为构建物料保存 30 天，可在 Actions 运行页面下载。推送 `v*` 标签（如 `git push origin v1.0.1`）时，CI 会把公开版 zip 发布到对应的 Release；标签须与 csproj 版本号一致。

## 参与贡献

欢迎反馈问题和适配新的开票平台，见 [CONTRIBUTING.md](CONTRIBUTING.md)。发现隐私或安全问题请按 [SECURITY.md](SECURITY.md) 私下报告。

## 免责声明

测试代码在运行时生成的虚构发票（全部为虚构数据，并标有「非真实发票」字样）**仅用于测试发票数据格式的解析**，不是真实发票，**不得当作正式发票提交**报销、入账或抵扣。伪造、变造或使用虚假发票是违法行为。本软件只用于管理合法取得的真实发票；**任何人滥用本软件或其测试数据从事假发票等违法行为，均与本软件作者及贡献者无关**，由行为人自行承担全部法律责任。详见[免责声明](docs/免责声明.md)。

## 许可协议

[MIT](LICENSE)。第三方依赖：PdfPig（Apache-2.0）、ZXing.Net（Apache-2.0）、Microsoft Edge WebView2 SDK（BSD-3-Clause）。

## 隐私

发票包含敏感信息。请不要把真实发票、个人配置（`PiaoMate.config`）或 `internal\companies.txt` 提交到仓库；`.gitignore` 已默认排除 PDF/OFD、`mock/` 中的样例和这些文件。
