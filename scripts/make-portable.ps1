<#
.SYNOPSIS
    把离线版目录 + 我们编译的 codex.exe + 启动器，组装成解压即用的分发包。

.DESCRIPTION
    输入：离线版目录（D:\CodexOffline）、我们编译的 codex.exe、启动器 exe
    输出：<OutDir>\CodexMP-<版本>.zip

    做的事：
      1. 复制离线版整个目录到暂存区（解压即用的基础）
      2. 用我们的 codex.exe 覆盖 _internal\app\resources\codex.exe
      3. 把启动器放到根目录，作为主入口
      4. 生成空白 config 模板（不含任何 API key）
      5. 保留离线版原有的 .cmd 作为兜底
      6. 打 zip

.PARAMETER OfflineRoot
    离线版目录。默认 D:\CodexOffline

.PARAMETER Kernel
    我们编译的 codex.exe。默认从 codex-mp 的 out\ 取

.PARAMETER Launcher
    启动器 exe。默认 D:\CodexLauncher\CodexLauncher.exe

.PARAMETER OutDir
    zip 输出目录。默认 D:\AAPP\dist

.EXAMPLE
    .\make-portable.ps1
    .\make-portable.ps1 -Kernel .\out\codex.exe -OutDir D:\dist
#>
[CmdletBinding()]
param(
    [string]$OfflineRoot = 'D:\CodexOffline',
    [string]$Kernel      = '',
    [string]$Launcher    = 'D:\CodexLauncher\CodexLauncher.exe',
    [string]$OutDir      = 'D:\AAPP\dist',
    [string]$Version     = '',
    [switch]$SkipZip
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

function Say([string]$m) { Write-Host "  $m" }
function Fail([string]$m) { Write-Host "错误：$m" -ForegroundColor Red; exit 1 }

Write-Host "===== 组装分发包 =====" -ForegroundColor Cyan

# ---------- 1. 校验输入 ----------
if (-not (Test-Path $OfflineRoot -PathType Container)) { Fail "离线版目录不存在：$OfflineRoot" }
if (-not $Kernel) { $Kernel = Join-Path $PSScriptRoot '..\out\codex.exe' }
if (-not (Test-Path $Kernel -PathType Leaf)) { Fail "内核不存在：$Kernel（先跑一次编译或指定 -Kernel）" }
if (-not (Test-Path $Launcher -PathType Leaf)) { Fail "启动器不存在：$Launcher" }

$kernelItem   = Get-Item $Kernel
$launcherItem = Get-Item $Launcher
Say "离线版   : $OfflineRoot"
Say "内核     : $($kernelItem.FullName)  ($([math]::Round($kernelItem.Length/1MB,1)) MB)"
Say "启动器   : $($launcherItem.FullName)  ($([math]::Round($launcherItem.Length/1MB,1)) MB)"

# 内核版本，用于命名与自检
$kernelVer = (& $kernelItem.FullName --version 2>&1) -join ' '
Say "内核版本 : $kernelVer"

# ---------- 2. 版本号 ----------
if (-not $Version) {
    # 从 build-info.json 取，取不到就用内核版本
    $bi = Join-Path $PSScriptRoot '..\out\build-info.json'
    if (Test-Path $bi) {
        $j = Get-Content $bi -Raw | ConvertFrom-Json
        $Version = "$($j.kernelVersion)" -replace '^codex-cli\s*', ''
    }
    if (-not $Version) {
        $Version = ($kernelVer -replace '^codex-cli\s*', '' -replace '[^\w\.\-]', '')
    }
    if (-not $Version) { $Version = 'dev' }
}
Say "发布版本 : $Version"

# ---------- 3. 暂存 ----------
$stage = Join-Path $OutDir "stage"
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item -ItemType Directory -Force -Path $stage | Out-Null

Write-Host "复制离线版..." -ForegroundColor Cyan
# 不复制卸载程序和它的数据——分发包不该带"卸载已装版本"的入口
$exclude = @('unins000.exe', 'unins000.dat')
$robocopyArgs = @($OfflineRoot, $stage, '/E', '/NFL', '/NDL', '/NJH', '/NJS', '/R:1', '/W:1')
$null = & robocopy @robocopyArgs
if ($LASTEXITCODE -ge 8) { Fail "robocopy 复制失败（exit $LASTEXITCODE）" }
foreach ($f in $exclude) {
    $p = Join-Path $stage $f
    if (Test-Path $p) { Remove-Item $p -Force; Say "排除 $f" }
}

# ---------- 4. 换内核 ----------
$targetKernel = Join-Path $stage '_internal\app\resources\codex.exe'
if (-not (Test-Path (Split-Path $targetKernel))) { Fail "目标路径不存在：$targetKernel" }
$oldHash = if (Test-Path $targetKernel) { (Get-FileHash $targetKernel -Algorithm SHA256).Hash.ToLower() } else { '' }
Copy-Item $kernelItem.FullName $targetKernel -Force
$newHash = (Get-FileHash $targetKernel -Algorithm SHA256).Hash.ToLower()
Say "内核已替换"
Say "  原 $($oldHash.Substring(0,[Math]::Min(16,$oldHash.Length)))"
Say "  新 $($newHash.Substring(0,16))"

# ---------- 5. 放启动器 ----------
$targetLauncher = Join-Path $stage 'CodexLauncher.exe'
Copy-Item $launcherItem.FullName $targetLauncher -Force
Say "启动器已放入根目录：CodexLauncher.exe"

# ---------- 6. 空白配置模板 ----------
# 离线版本身不提供 config.toml，只维护 model_catalog_json 那一行；
# 其余配置全靠用户。这里同样不带 config.toml，只放一份注释齐全的示例，
# 并明确指向启动器去管理 provider / 模型。
$templatePath = Join-Path $stage 'config.toml.example'
$template = @'
# Codex 配置示例
#
# 这个文件不会自动生效。要让 Codex 用上它，需要：
#   1. 复制到 %USERPROFILE%\.codex\config.toml
#   2. 或者直接用同目录下的 CodexLauncher.exe 管理提供商与模型
#      （启动器的「提供商与模型」页会就地改这个文件，不会破坏你已有的其他配置）
#
# 启动器能做的事比自己手写这个文件省事：
#   - 填 API Key / base_url，自动拉取该提供商可用的模型列表
#   - 一次导入几十个模型，带上下文长度
#   - 删提供商时连带清掉它名下的模型，不会留下指向不存在提供商的孤儿条目
#
# ---------------------------------------------------------------
# 顶层默认值
# ---------------------------------------------------------------
# 顶层的 model / model_provider 决定"新会话默认用哪个"。
# 同一会话里切换提供商不靠改这里，靠界面上的模型选择器。
#
# model = "你的提供商id/你的模型slug"
# model_provider = "你的提供商id"

# ---------------------------------------------------------------
# 提供商示例（取消注释并填上自己的值即可）
# ---------------------------------------------------------------
# 每个提供商是一个 [model_providers.<id>] 段，id 会作为模型 slug 的前缀。
# 例如 id 写 deepseek，那它名下模型的 slug 就是 deepseek/xxx。
#
# [model_providers.example]
# name = "显示名"
# base_url = "https://api.example.com/v1"
# # wire_api 只有两个合法值：
# #   responses  —— 走 /v1/responses（多数 OpenAI 兼容端点）
# #   chat       —— 走 /v1/chat/completions
# # 注意：不接受 Anthropic 的 /v1/messages。只提供 messages 端点的
# # 模型（例如某些中转站的 Claude / DeepSeek）在 Codex 侧用不了。
# wire_api = "responses"
# # 认证二选一，不能同时写：
# experimental_bearer_token = "sk-..."
# # auth = "命令（输出 token）"
'@
# 用无 BOM 的 UTF-8，和 Codex 自己的写法一致
[System.IO.File]::WriteAllText($templatePath, $template, (New-Object System.Text.UTF8Encoding($false)))
Say "已生成 config.toml.example（不含任何密钥）"

# ---------- 7. 自检 ----------
Write-Host "自检..." -ForegroundColor Cyan
$checks = @(
    @{ n = 'ChatGPT.exe';        p = '_internal\app\ChatGPT.exe' },
    @{ n = 'codex.exe';          p = '_internal\app\resources\codex.exe' },
    @{ n = 'Codex.cmd';          p = 'Codex.cmd' },
    @{ n = 'Setup Codex.cmd';    p = 'Setup Codex.cmd' },
    @{ n = 'CodexLauncher.exe';  p = 'CodexLauncher.exe' },
    @{ n = 'setup 脚本';         p = '_internal\setup-codex-offline.ps1' }
)
$bad = 0
foreach ($c in $checks) {
    if (Test-Path (Join-Path $stage $c.p)) {
        Say "有   $($c.n)"
    } else {
        Say "缺   $($c.n)  <-- $($c.p)"
        $bad++
    }
}
if ($bad -gt 0) { Fail "缺少 $bad 个必需文件" }

# 确认没有把用户的配置带进来
$leaked = Get-ChildItem $stage -Recurse -File -ErrorAction SilentlyContinue |
          Where-Object { $_.Name -in @('config.toml', 'auth.json') }
if ($leaked) {
    foreach ($f in $leaked) { Say "警告：暂存区里有用户配置 $($f.FullName)" }
    Fail "分发包里不能带 config.toml / auth.json（会泄露密钥）"
}
Say "确认无用户配置混入"

# ---------- 8. 打 zip ----------
if ($SkipZip) {
    Write-Host "`n已跳过打包。暂存目录：$stage" -ForegroundColor Yellow
    exit 0
}

Write-Host "打包..." -ForegroundColor Cyan
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$zipName = "CodexMP-$Version-win-x64.zip"
$zipPath = Join-Path $OutDir $zipName
if (Test-Path $zipPath) { Remove-Item $zipPath -Force }

# 用 Compress-Archive 打，这是本机唯一有的打 zip 手段（没有 zip 命令）
# -CompressionLevel Optimal 对几百 MB 的目录会慢一些，但产物小很多
Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $zipPath -CompressionLevel Optimal

$zipItem = Get-Item $zipPath
$zipHash = (Get-FileHash $zipPath -Algorithm SHA256).Hash.ToLower()

Write-Host ""
Write-Host "===== 完成 =====" -ForegroundColor Green
Say "产物   : $($zipItem.FullName)"
Say "大小   : $([math]::Round($zipItem.Length/1MB,1)) MB"
Say "SHA256 : $zipHash"
Say "内核   : $($newHash.Substring(0,16))"
Say ""
Say "使用方式：解压后双击 CodexLauncher.exe"
Say "  （首次建议先点「版本与更新」页的「运行初始化」，等价于 Setup Codex.cmd）"
