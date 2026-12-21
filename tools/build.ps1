<#
.SYNOPSIS
  本地一键编译 PiaoMate（票小秘）。

.DESCRIPTION
  默认编译公开版（Release），输出单文件便携版 PiaoMate.exe。
  支持指定内部版、Debug 模式、清理重建、顺便跑测试以及编译后直接运行。

.EXAMPLE
  .\tools\build.ps1                        # 编译公开版（Release）
  .\tools\build.ps1 -Edition Internal      # 编译内部版（需要 internal\companies.txt）
  .\tools\build.ps1 -Edition All           # 同时编译公开版与内部版到 build\local\
  .\tools\build.ps1 -Test                  # 先运行测试再编译
  .\tools\build.ps1 -Clean -Run            # 清理后编译并直接启动程序
#>
param(
    [ValidateSet('Public', 'Internal', 'All')][string]$Edition = 'Public',
    [ValidateSet('Release', 'Debug')][string]$Configuration = 'Release',
    [switch]$Test,
    [switch]$Clean,
    [switch]$Run
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    throw '未找到 dotnet 命令，请先安装 .NET SDK（推荐 .NET 8 SDK）：https://dotnet.microsoft.com/download'
}

$csproj = Join-Path $root 'src\PiaoMate.csproj'
$internalFile = Join-Path $root 'internal\companies.txt'
$hasInternal = Test-Path $internalFile

$editions = switch ($Edition) {
    'Public'   { @('Public') }
    'Internal' {
        if (-not $hasInternal) {
            throw '内部版需要 internal\companies.txt（每行格式：公司名称|税号），可参照 internal\companies.example.txt 创建。'
        }
        @('Internal')
    }
    'All' {
        if ($hasInternal) { @('Public', 'Internal') }
        else {
            Write-Host '未找到 internal\companies.txt，仅编译公开版。' -ForegroundColor Yellow
            @('Public')
        }
    }
}

if ($Clean) {
    Write-Host '清理编译缓存…' -ForegroundColor Cyan
    dotnet clean $csproj -c $Configuration -nologo
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}

if ($Test) {
    Write-Host '运行自动化测试…' -ForegroundColor Cyan
    dotnet run --project (Join-Path $root 'tests\PiaoMate.Tests')
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}

$outputs = @()
foreach ($ed in $editions) {
    Write-Host ("编译 PiaoMate（{0} / {1}）…" -f $ed, $Configuration) -ForegroundColor Cyan
    # 切换 Edition（Public/Internal）时仅变更 MSBuild 属性可能被增量编译跳过，导致漏嵌/误嵌内置公司资源
    dotnet build $csproj -c $Configuration "-p:Edition=$ed" --no-incremental -nologo
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    $exe = Join-Path $root ("src\bin\{0}\net48\PiaoMate.exe" -f $Configuration)
    if (-not (Test-Path $exe)) { throw "未找到生成的程序：$exe" }

    if ($editions.Count -gt 1) {
        $label = if ($ed -eq 'Internal') { 'Internal' } else { 'Public' }
        $outDir = Join-Path $root ("build\local\{0}" -f $label)
        New-Item -ItemType Directory -Force -Path $outDir | Out-Null
        $dest = Join-Path $outDir 'PiaoMate.exe'
        Copy-Item $exe $dest -Force
        $outputs += [PSCustomObject]@{ Edition = $ed; Path = $dest; SizeMB = [Math]::Round((Get-Item $dest).Length / 1MB, 2) }
    }
    else {
        $outputs += [PSCustomObject]@{ Edition = $ed; Path = $exe; SizeMB = [Math]::Round((Get-Item $exe).Length / 1MB, 2) }
    }
}

Write-Host ''
Write-Host '编译成功：' -ForegroundColor Green
$outputs | Format-Table -AutoSize

if ($Run) {
    $target = $outputs[0].Path
    Write-Host "启动：$target" -ForegroundColor Cyan
    Start-Process -FilePath $target -WorkingDirectory (Split-Path -Parent $target)
}
