<#
.SYNOPSIS
  票小秘（PiaoMate）GitHub 运营统计与可视化看板生成脚本。

.DESCRIPTION
  自动从 GitHub API 拉取仓库概览（Star / Fork / Issues）、各版本 Release 下载量与占比、
  以及（当提供 -Token / 环境变量 GITHUB_TOKEN / 已登录 gh CLI 时）近 14 天 Traffic 访问与来源数据；
  将每日快照保存到 build\stats\history.csv 以追踪增量趋势，并生成：
    - build\stats\report.html（离线可打开的可视化运营看板）
    - build\stats\report.md（可直接复制到周报/群里的 Markdown 简报）

.EXAMPLE
  .\tools\stats.ps1                  # 终端输出汇总并生成 HTML/Markdown 报告
  .\tools\stats.ps1 -Open            # 生成后直接用默认浏览器打开可视化看板
  .\tools\stats.ps1 -Token ghp_xxx   # 传入 GitHub Token 以额外拉取近 14 天流量（Traffic）数据
#>
param(
    [string]$Owner = 'gaosiming',
    [string]$Repo = 'PiaoMate',
    [string]$Token = $env:GITHUB_TOKEN,
    [switch]$Open,
    [switch]$NoSaveHistory
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$outDir = Join-Path $root 'build\stats'
New-Item -ItemType Directory -Force -Path $outDir | Out-Null

# 若未显式传入 Token，尝试复用已登录的 gh CLI Token（静默忽略未安装/未登录）
if (-not $Token -and (Get-Command gh -ErrorAction SilentlyContinue)) {
    try {
        $ghTok = (& gh auth token 2>$null)
        if ($LASTEXITCODE -eq 0 -and $ghTok) { $Token = $ghTok.Trim() }
    } catch { }
}

$headers = @{
    'User-Agent' = "PiaoMate-Stats/1.0"
    'Accept'     = 'application/vnd.github+json'
    'Cache-Control' = 'no-cache'
}
if ($Token) { $headers['Authorization'] = "Bearer $Token" }

function Get-GitHubJson([string]$path, [switch]$Optional) {
    $url = "https://api.github.com/repos/$Owner/$Repo$path"
    try {
        return Invoke-RestMethod -Uri $url -Headers $headers -TimeoutSec 20
    }
    catch {
        if ($Optional) { return $null }
        throw "请求 GitHub API 失败（$url）：$($_.Exception.Message)"
    }
}

Write-Host "正在拉取 $Owner/$Repo 运营数据…" -ForegroundColor Cyan
$repoInfo = Get-GitHubJson ''
$releases = @(Get-GitHubJson '/releases?per_page=100' | ForEach-Object { $_ })

# 可选：近 14 天 Traffic（需要仓库写权限 Token）
$views = $null; $clones = $null; $referrers = @()
if ($Token) {
    $views = Get-GitHubJson '/traffic/views' -Optional
    $clones = Get-GitHubJson '/traffic/clones' -Optional
    $refRes = Get-GitHubJson '/traffic/popular/referrers' -Optional
    if ($refRes) { $referrers = @($refRes | ForEach-Object { $_ }) }
}

$now = Get-Date
$today = $now.ToString('yyyy-MM-dd')

# 汇总各版本下载量
$verRows = @()
$totalDownloads = 0L
foreach ($rel in $releases) {
    if ($rel.draft -eq $true) { continue }
    $pub = if ($rel.published_at) { [DateTime]::Parse($rel.published_at).ToLocalTime() } else { $now }
    $days = [Math]::Max(1, [int][Math]::Ceiling(($now - $pub).TotalDays))
    $dl = 0L
    $assetNames = @()
    foreach ($a in @($rel.assets)) {
        $dl += [long]$a.download_count
        $assetNames += $a.name
    }
    $totalDownloads += $dl
    $verRows += [PSCustomObject]@{
        Tag        = [string]$rel.tag_name
        Published  = $pub.ToString('yyyy-MM-dd')
        Days       = $days
        Downloads  = $dl
        DailyAvg   = [Math]::Round($dl / [double]$days, 2)
        SharePct   = 0.0
        Assets     = ($assetNames -join ', ')
        Prerelease = [bool]$rel.prerelease
    }
}
foreach ($r in $verRows) {
    $r.SharePct = if ($totalDownloads -gt 0) { [Math]::Round($r.Downloads * 100.0 / $totalDownloads, 1) } else { 0.0 }
}

$latest = $verRows | Where-Object { -not $_.Prerelease } | Select-Object -First 1
$latestTag = if ($latest) { $latest.Tag } else { '-' }
$latestDl = if ($latest) { $latest.Downloads } else { 0L }

# 读取/更新每日历史快照
$histFile = Join-Path $outDir 'history.csv'
$history = @()
if (Test-Path $histFile) {
    try { $history = @(Import-Csv -Path $histFile -Encoding UTF8) } catch { $history = @() }
}

$prevSnap = $history | Where-Object { $_.Date -ne $today } | Select-Object -Last 1
$deltaDl = if ($prevSnap) { $totalDownloads - [long]$prevSnap.TotalDownloads } else { 0L }
$deltaStars = if ($prevSnap) { [int]$repoInfo.stargazers_count - [int]$prevSnap.Stars } else { 0 }

$breakdown = ($verRows | ForEach-Object { "$($_.Tag):$($_.Downloads)" }) -join ';'
$todaySnap = [PSCustomObject]@{
    Date             = $today
    Stars            = [int]$repoInfo.stargazers_count
    Forks            = [int]$repoInfo.forks_count
    OpenIssues       = [int]$repoInfo.open_issues_count
    TotalDownloads   = $totalDownloads
    LatestTag        = $latestTag
    LatestDownloads  = $latestDl
    Views14d         = if ($views) { [int]$views.count } else { '' }
    UniqueViews14d   = if ($views) { [int]$views.uniques } else { '' }
    Clones14d        = if ($clones) { [int]$clones.count } else { '' }
    VersionBreakdown = $breakdown
}

if (-not $NoSaveHistory) {
    $updatedHist = @($history | Where-Object { $_.Date -ne $today }) + $todaySnap
    $updatedHist = @($updatedHist | Sort-Object Date)
    $updatedHist | Export-Csv -Path $histFile -NoTypeInformation -Encoding UTF8
    $history = $updatedHist
}
else {
    $history = @($history | Where-Object { $_.Date -ne $today }) + $todaySnap
}

# 计算相比上一快照的各版本增量
$prevVerMap = @{}
if ($prevSnap -and $prevSnap.VersionBreakdown) {
    foreach ($pair in ($prevSnap.VersionBreakdown -split ';')) {
        $kv = $pair -split ':', 2
        if ($kv.Count -eq 2) { $prevVerMap[$kv[0]] = [long]$kv[1] }
    }
}
$verRowsWithDelta = foreach ($r in $verRows) {
    $d = if ($prevSnap) {
        $old = if ($prevVerMap.ContainsKey($r.Tag)) { $prevVerMap[$r.Tag] } else { 0L }
        $r.Downloads - $old
    } else { 0L }
    [PSCustomObject]@{
        Tag       = $r.Tag
        Published = $r.Published
        Days      = $r.Days
        Downloads = $r.Downloads
        Delta     = $d
        DailyAvg  = $r.DailyAvg
        SharePct  = $r.SharePct
        Assets    = $r.Assets
    }
}

# 1. 终端摘要输出
Write-Host ''
Write-Host ("================ 票小秘 ($Owner/$Repo) 运营统计 ================") -ForegroundColor Green
Write-Host ("统计时间：{0}    最新版本：{1}" -f $now.ToString('yyyy-MM-dd HH:mm:ss'), $latestTag)
$dlDeltaText = if ($prevSnap) { "（较 $($prevSnap.Date) $(if ($deltaDl -ge 0) { '+' } else { '' })$deltaDl）" } else { '（首次记录快照）' }
$starDeltaText = if ($prevSnap) { "（较 $($prevSnap.Date) $(if ($deltaStars -ge 0) { '+' } else { '' })$deltaStars）" } else { '' }
Write-Host ("总下载/升级：{0} 次 {1}" -f $totalDownloads, $dlDeltaText) -ForegroundColor Yellow
Write-Host ("Star：{0} {1}    Fork：{2}    Open Issues：{3}" -f $repoInfo.stargazers_count, $starDeltaText, $repoInfo.forks_count, $repoInfo.open_issues_count)
if ($views) {
    Write-Host ("近 14 天访问：{0} PV / {1} UV    近 14 天克隆：{2} 次 / {3} 独立" -f $views.count, $views.uniques, $clones.count, $clones.uniques)
}
else {
    Write-Host '近 14 天 Traffic：未获取（设置环境变量 GITHUB_TOKEN 或登录 gh CLI 后自动包含）' -ForegroundColor DarkGray
}
Write-Host ''
$verRowsWithDelta | ForEach-Object {
    $barLen = [int][Math]::Round($_.SharePct / 5.0)
    $bar = ('#' * $barLen).PadRight(20, '.')
    [PSCustomObject]@{
        版本     = $_.Tag
        发布日期 = $_.Published
        累计下载 = $_.Downloads
        新增     = if ($prevSnap) { (if ($_.Delta -ge 0) { '+' } else { '' }) + $_.Delta } else { '-' }
        日均     = $_.DailyAvg
        占比     = ("{0,5:F1}% [{1}]" -f $_.SharePct, $bar)
    }
} | Format-Table -AutoSize

# 2. 生成 Markdown 简报
$mdPath = Join-Path $outDir 'report.md'
$md = New-Object System.Text.StringBuilder
[void]$md.AppendLine("# 票小秘（$Owner/$Repo）运营统计简报")
[void]$md.AppendLine("")
[void]$md.AppendLine("- 统计时间：$($now.ToString('yyyy-MM-dd HH:mm:ss'))")
[void]$md.AppendLine("- 最新版本：**$latestTag**（当前下载 $latestDl 次）")
[void]$md.AppendLine("- 总下载/升级：**$totalDownloads** 次 $dlDeltaText")
[void]$md.AppendLine("- 仓库热度：Star **$($repoInfo.stargazers_count)** $starDeltaText | Fork **$($repoInfo.forks_count)** | Open Issues **$($repoInfo.open_issues_count)**")
if ($views) {
    [void]$md.AppendLine("- 近 14 天流量：**$($views.count)** 次浏览（**$($views.uniques)** 独立访客）| 克隆 **$($clones.count)** 次（**$($clones.uniques)** 独立）")
}
[void]$md.AppendLine("")
[void]$md.AppendLine("## 各版本下载分布")
[void]$md.AppendLine("")
[void]$md.AppendLine("| 版本 | 发布日期 | 累计下载/升级 | 较上次新增 | 日均 | 占比 |")
[void]$md.AppendLine("|---|---|---:|---:|---:|---:|")
foreach ($r in $verRowsWithDelta) {
    $dStr = if ($prevSnap) { (if ($r.Delta -ge 0) { '+' } else { '' }) + $r.Delta } else { '-' }
    [void]$md.AppendLine("| $($r.Tag) | $($r.Published) | $($r.Downloads) | $dStr | $($r.DailyAvg) | $($r.SharePct)% |")
}
if ($referrers.Count -gt 0) {
    [void]$md.AppendLine("")
    [void]$md.AppendLine("## 近 14 天热门来源（Referrers）")
    [void]$md.AppendLine("")
    [void]$md.AppendLine("| 来源 | 浏览次数 | 独立访客 |")
    [void]$md.AppendLine("|---|---:|---:|")
    foreach ($rf in $referrers) {
        [void]$md.AppendLine("| $($rf.referrer) | $($rf.count) | $($rf.uniques) |")
    }
}
[IO.File]::WriteAllText($mdPath, $md.ToString(), (New-Object Text.UTF8Encoding($false)))

# 3. 生成离线单文件 HTML 可视化看板
function HtmlEsc([string]$s) {
    if (-not $s) { return '' }
    return $s.Replace('&', '&amp;').Replace('<', '&lt;').Replace('>', '&gt;').Replace('"', '&quot;')
}

$maxDl = 1L
foreach ($r in $verRowsWithDelta) { if ($r.Downloads -gt $maxDl) { $maxDl = $r.Downloads } }

$barsHtml = New-Object System.Text.StringBuilder
foreach ($r in $verRowsWithDelta) {
    $w = [Math]::Round($r.Downloads * 100.0 / $maxDl, 1)
    $dBadge = if ($prevSnap -and $r.Delta -gt 0) { "<span class='delta'>+$($r.Delta)</span>" } else { '' }
    [void]$barsHtml.AppendLine("<tr><td><strong>$(HtmlEsc $r.Tag)</strong></td><td>$($r.Published)</td><td class='num'>$($r.Downloads)$dBadge</td><td class='num'>$($r.DailyAvg)/天</td><td class='bar-cell'><div class='bar-bg'><div class='bar-fill' style='width:${w}%'></div></div><span class='pct'>$($r.SharePct)%</span></td></tr>")
}

# 生成历史趋势 SVG 折线图
$trendSvg = ''
if ($history.Count -ge 2) {
    $pts = @($history | Select-Object -Last 30)
    $minV = ($pts | Measure-Object -Property TotalDownloads -Minimum).Minimum
    $maxV = ($pts | Measure-Object -Property TotalDownloads -Maximum).Maximum
    if ($maxV -eq $minV) { $maxV = $minV + 1 }
    $svgW = 680; $svgH = 160; $pad = 24
    $coords = @()
    $dots = New-Object System.Text.StringBuilder
    for ($i = 0; $i -lt $pts.Count; $i++) {
        $x = $pad + ($svgW - 2 * $pad) * $i / [double]($pts.Count - 1)
        $y = ($svgH - $pad) - ($svgH - 2 * $pad) * ([double]$pts[$i].TotalDownloads - $minV) / [double]($maxV - $minV)
        $coords += ("{0:F1},{1:F1}" -f $x, $y)
        [void]$dots.AppendLine("<circle cx='$("{0:F1}" -f $x)' cy='$("{0:F1}" -f $y)' r='3.5' fill='#1e6fc5'><title>$($pts[$i].Date): $($pts[$i].TotalDownloads) 次</title></circle>")
    }
    $poly = $coords -join ' '
    $trendSvg = "<svg viewBox='0 0 $svgW $svgH' class='chart'><polyline fill='none' stroke='#1e6fc5' stroke-width='2.5' points='$poly' />$($dots.ToString())</svg><div class='axis'><span>$($pts[0].Date)（$($pts[0].TotalDownloads)）</span><span>$($pts[$pts.Count-1].Date)（$($pts[$pts.Count-1].TotalDownloads)）</span></div>"
}
else {
    $trendSvg = "<p class='muted'>已记录首条每日快照（$today）。后续每天运行本脚本后，这里会自动绘制累计下载与增长趋势折线图。</p>"
}

$trafficHtml = if ($views) {
    $refRows = ($referrers | ForEach-Object { "<tr><td>$(HtmlEsc $_.referrer)</td><td class='num'>$($_.count)</td><td class='num'>$($_.uniques)</td></tr>" }) -join "`n"
    $refTable = if ($referrers.Count -gt 0) { "<table><thead><tr><th>来源渠道</th><th class='num'>浏览量</th><th class='num'>独立访客</th></tr></thead><tbody>$refRows</tbody></table>" } else { "<p class='muted'>近 14 天暂无来源数据。</p>" }
    "<div class='card'><h2>近 14 天仓库流量（Traffic）</h2><div class='kpis small'><div class='kpi'><div class='k-label'>页面浏览（PV）</div><div class='k-val'>$($views.count)</div></div><div class='kpi'><div class='k-label'>独立访客（UV）</div><div class='k-val'>$($views.uniques)</div></div><div class='kpi'><div class='k-label'>Git 克隆次数</div><div class='k-val'>$($clones.count)</div></div><div class='kpi'><div class='k-label'>独立克隆者</div><div class='k-val'>$($clones.uniques)</div></div></div>$refTable</div>"
}
else {
    "<div class='card'><h2>近 14 天仓库流量（Traffic）</h2><p class='muted'>未检测到 GitHub Token。设置环境变量 <code>GITHUB_TOKEN</code> 或执行 <code>gh auth login</code> 后再次运行，即可自动展示 14 天 PV/UV、克隆量与热门来源渠道。</p></div>"
}

$htmlPath = Join-Path $outDir 'report.html'
$html = @"
<!DOCTYPE html>
<html lang="zh-CN">
<head>
<meta charset="utf-8">
<title>票小秘（$Owner/$Repo）运营看板</title>
<style>
  body { font-family: "Microsoft YaHei UI", "Segoe UI", sans-serif; background: #f5f7fb; color: #1f2937; margin: 0; padding: 24px; }
  .wrap { max-width: 960px; margin: 0 auto; }
  h1 { margin: 0 0 6px; font-size: 22px; }
  h2 { margin: 0 0 14px; font-size: 16px; color: #111827; }
  .sub { color: #6b7280; font-size: 13px; margin-bottom: 18px; }
  .kpis { display: grid; grid-template-columns: repeat(auto-fit, minmax(170px, 1fr)); gap: 12px; margin-bottom: 18px; }
  .kpis.small { grid-template-columns: repeat(auto-fit, minmax(140px, 1fr)); }
  .kpi { background: #fff; border-radius: 10px; padding: 14px 16px; box-shadow: 0 1px 3px rgba(0,0,0,.06); }
  .k-label { font-size: 12px; color: #6b7280; }
  .k-val { font-size: 26px; font-weight: 700; margin-top: 4px; color: #111827; }
  .k-sub { font-size: 12px; color: #16a34a; margin-top: 2px; }
  .card { background: #fff; border-radius: 10px; padding: 18px 20px; margin-bottom: 16px; box-shadow: 0 1px 3px rgba(0,0,0,.06); }
  table { width: 100%; border-collapse: collapse; font-size: 13px; }
  th, td { padding: 8px 10px; border-bottom: 1px solid #edf0f5; text-align: left; }
  th { color: #6b7280; font-weight: 600; }
  .num { text-align: right; white-space: nowrap; }
  .bar-cell { width: 38%; }
  .bar-bg { display: inline-block; width: 72%; height: 10px; background: #e8eef7; border-radius: 5px; overflow: hidden; vertical-align: middle; }
  .bar-fill { height: 100%; background: linear-gradient(90deg, #3b82f6, #1e6fc5); border-radius: 5px; }
  .pct { display: inline-block; width: 48px; text-align: right; font-size: 12px; color: #4b5563; }
  .delta { margin-left: 6px; font-size: 11px; color: #16a34a; background: #ecfdf5; padding: 1px 5px; border-radius: 4px; }
  .chart { width: 100%; height: auto; background: #fafcff; border-radius: 8px; border: 1px solid #edf2fa; }
  .axis { display: flex; justify-content: space-between; font-size: 12px; color: #6b7280; margin-top: 4px; }
  .muted { color: #6b7280; font-size: 13px; margin: 0; }
  code { background: #f3f4f6; padding: 2px 5px; border-radius: 4px; }
</style>
</head>
<body>
<div class="wrap">
  <h1>票小秘（PiaoMate）运营统计看板</h1>
  <div class="sub">仓库：$Owner/$Repo &nbsp;|&nbsp; 更新时间：$($now.ToString('yyyy-MM-dd HH:mm:ss')) &nbsp;|&nbsp; 快照天数：$($history.Count) 天</div>
  <div class="kpis">
    <div class="kpi"><div class="k-label">总下载 / 升级次数</div><div class="k-val">$totalDownloads</div><div class="k-sub">$(HtmlEsc $dlDeltaText)</div></div>
    <div class="kpi"><div class="k-label">最新版本</div><div class="k-val">$(HtmlEsc $latestTag)</div><div class="k-sub">本版下载 $latestDl 次</div></div>
    <div class="kpi"><div class="k-label">GitHub Stars</div><div class="k-val">$($repoInfo.stargazers_count)</div><div class="k-sub">$(HtmlEsc $starDeltaText)</div></div>
    <div class="kpi"><div class="k-label">Fork / Open Issues</div><div class="k-val">$($repoInfo.forks_count) / $($repoInfo.open_issues_count)</div><div class="k-sub">已发布 $($verRowsWithDelta.Count) 个版本</div></div>
  </div>
  <div class="card">
    <h2>各版本下载与升级分布</h2>
    <table>
      <thead><tr><th>版本</th><th>发布日期</th><th class="num">累计下载</th><th class="num">日均</th><th>占比</th></tr></thead>
      <tbody>
        $($barsHtml.ToString())
      </tbody>
    </table>
  </div>
  <div class="card">
    <h2>累计下载趋势（每日快照）</h2>
    $trendSvg
  </div>
  $trafficHtml
</div>
</body>
</html>
"@
[IO.File]::WriteAllText($htmlPath, $html, (New-Object Text.UTF8Encoding($false)))

Write-Host "已生成报告：" -ForegroundColor Green
Write-Host "  HTML 看板：$htmlPath"
Write-Host "  Markdown ：$mdPath"
if (-not $NoSaveHistory) { Write-Host "  历史快照 ：$histFile" }

if ($Open) {
    Start-Process $htmlPath
}
