# codex-mp check-upstream.ps1
# 检测 Codex 桌面版有没有发新版
#
# 原理：离线版的 build-info.json 里有 sourceEtag 和 version，
#       官方 MSIX 的 ETag 变了就说明发了新版。
#       只发 HEAD 请求，不下载 300MB 的包。

param(
    # 离线版安装目录（用来读当前版本）
    [string]$InstallDir = 'D:\CodexOffline'
)

$ErrorActionPreference = 'Stop'
$Root = Split-Path -Parent $PSScriptRoot

$MsixUrl = 'https://persistent.oaistatic.com/codex-app-prod/ChatGPT-x64.msix'

# --- 代理（从注册表读，端口每次启动会变）---
$ie = Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings' -ErrorAction SilentlyContinue
if ($ie -and $ie.ProxyEnable -eq 1 -and $ie.ProxyServer) {
    $proxy = $ie.ProxyServer
    if ($proxy -notmatch '^http') { $proxy = "http://$proxy" }
    $env:HTTPS_PROXY = $proxy
}

# --- 本地版本 ---
$infoPath = Join-Path $InstallDir '_internal\build-info.json'
if (Test-Path $infoPath) {
    $info = Get-Content $infoPath -Raw | ConvertFrom-Json
    Write-Host "本地版本 : $($info.version)"
    Write-Host "本地 ETag: $($info.sourceMetadata.sourceEtag)"
    $localEtag = $info.sourceMetadata.sourceEtag
} else {
    Write-Warning "找不到 $infoPath，无法读本地版本"
    $localEtag = $null
}

# --- 远端 ETag（只发 HEAD）---
Write-Host "`n查询官方 CDN ..."
try {
    $resp = Invoke-WebRequest -Uri $MsixUrl -Method Head -UseBasicParsing -TimeoutSec 30
    $remoteEtag = $resp.Headers['ETag']
    $len = $resp.Headers['Content-Length']
    Write-Host "远端 ETag: $remoteEtag"
    if ($len) { Write-Host "包大小   : $([math]::Round([long]$len / 1MB, 1)) MB" }
} catch {
    Write-Warning "查询失败: $($_.Exception.Message)"
    return
}

# --- 比对 ---
Write-Host ""
if ($localEtag -and $remoteEtag -and ($localEtag -ne $remoteEtag)) {
    Write-Host "有新版本。" -ForegroundColor Yellow
    Write-Host "下一步："
    Write-Host "  1. 去离线版仓库看有没有跟进（优先用它的前端，省得自己解 MSIX）"
    Write-Host "  2. 拿到新包后解出 codex.exe 的版本号：<解包目录>\_internal\app\resources\codex.exe --version"
    Write-Host "  3. 按那个版本号找对应 tag，然后 .\build.ps1 -Tag <tag>"
    Write-Host "  4. 验证通过后更新 versions.json"
} elseif ($localEtag -eq $remoteEtag) {
    Write-Host "已是最新版本。" -ForegroundColor Green
} else {
    Write-Host "无法比对（本地缺 ETag 记录）。"
}
