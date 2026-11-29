# codex-mp build.ps1
# 从官方 tag 编译带多 provider 补丁的 codex.exe
# 用法: .\build.ps1 -Tag rust-v0.171.0-alpha.13.2 [-SkipClone] [-Job]

param(
    [Parameter(Mandatory = $true)]
    [string]$Tag,

    # 已有源码就跳过 clone
    [switch]$SkipClone,

    # 只跑后台任务不等待
    [switch]$Job
)

$ErrorActionPreference = 'Stop'
$Root = Split-Path -Parent $PSScriptRoot
$Src  = Join-Path $Root 'src'
$Out  = Join-Path $Root 'out'

Write-Host "=== codex-mp build ===" -ForegroundColor Cyan
Write-Host "tag  : $Tag"
Write-Host "src  : $Src"

# --- 1. 代理：从注册表读，不硬编码（端口每次启动会变）---
$ie = Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings' -ErrorAction SilentlyContinue
if ($ie -and $ie.ProxyEnable -eq 1 -and $ie.ProxyServer) {
    $proxy = $ie.ProxyServer
    if ($proxy -notmatch '^http') { $proxy = "http://$proxy" }
    $env:HTTPS_PROXY = $proxy
    $env:HTTP_PROXY  = $proxy
    Write-Host "proxy: $proxy"
}

# --- 2. 取源码 ---
if (-not $SkipClone) {
    if (Test-Path $Src) {
        Write-Host "拉取 tag $Tag ..."
        Push-Location $Src
        git fetch --depth 1 origin "tag" $Tag 2>&1 | Out-Null
        git checkout -f FETCH_HEAD 2>&1 | Out-Null
        Pop-Location
    } else {
        Write-Host "浅克隆 tag $Tag ..."
        git clone --depth 1 --branch $Tag https://github.com/openai/codex.git $Src
    }
}

if (-not (Test-Path $Src)) { throw "源码目录不存在: $Src" }

# --- 3. 覆盖 overlay ---
$Ov = Join-Path $Root 'overlay'
if (-not (Test-Path $Ov)) { throw "overlay 目录不存在: $Ov" }

Write-Host "`n覆盖 overlay 文件 ..." -ForegroundColor Yellow
$count = 0
Get-ChildItem $Ov -Recurse -Filter *.rs | ForEach-Object {
    $rel    = $_.FullName.Substring($Ov.Length).TrimStart('\', '/')
    $target = Join-Path $Src $rel
    if (-not (Test-Path (Split-Path -Parent $target))) {
        Write-Warning "目标路径不存在，可能上游重构了: $rel"
    }
    Copy-Item $_.FullName $target -Force
    $count++
    Write-Host "  $rel"
}
Write-Host "共覆盖 $count 个文件"

# --- 4. 编译 ---
$rs = Join-Path $Src 'codex-rs'
if (-not (Test-Path $rs)) { throw "codex-rs 目录不存在: $rs" }

# LTO 必须关闭，否则本机产物会 STATUS_STACK_BUFFER_OVERRUN 崩溃
$env:CARGO_PROFILE_RELEASE_LTO = 'false'

Write-Host "`n开始编译（约 60 分钟）..." -ForegroundColor Cyan
$log = Join-Path $Out 'build.log'
New-Item -ItemType Directory -Force -Path $Out | Out-Null

$argList = @('build', '--release', '-p', 'codex-cli')
if ($Job) {
    Start-Process -FilePath 'cargo' -ArgumentList $argList -WorkingDirectory $rs `
        -RedirectStandardOutput $log -RedirectStandardError "$log.err" -NoNewWindow
    Write-Host "已后台启动，日志: $log"
    return
}

Push-Location $rs
try {
    & cargo @argList 2>&1 | Tee-Object -FilePath $log | Select-Object -Last 20
} finally {
    Pop-Location
}

# --- 5. 产出 ---
$exe = Join-Path $rs 'target\release\codex.exe'
if (-not (Test-Path $exe)) { throw "编译失败，产物不存在: $exe" }

$dest = Join-Path $Out 'codex.exe'
Copy-Item $exe $dest -Force
$hash = (Get-FileHash $dest -Algorithm SHA256).Hash.ToLower().Substring(0, 24)
$size = (Get-Item $dest).Length

Write-Host "`n=== 完成 ===" -ForegroundColor Green
Write-Host "产物: $dest"
Write-Host "大小: $size 字节"
Write-Host "SHA256(前24): $hash"
Write-Host "`n提醒：替换前先关闭 Codex。数据目录始终不动，无需备份。"
