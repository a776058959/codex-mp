param(
    [Parameter(Mandatory = $true)][string]$NewKernel
)

$ErrorActionPreference = 'Stop'
$ResourcesDir = 'D:\CodexOffline\_internal\app\resources'
$Target = Join-Path $ResourcesDir 'codex.exe'

Write-Host '=== 1. 检查 Codex 是否在运行 ==='
$procs = Get-Process -Name 'ChatGPT', 'codex' -ErrorAction SilentlyContinue
if ($procs) {
    Write-Host '  Codex 正在运行，已中止：' -ForegroundColor Yellow
    foreach ($p in $procs) { Write-Host ("    PID {0}  {1}" -f $p.Id, $p.ProcessName) }
    Write-Host '  请先手动退出 Codex，再重跑本脚本。本脚本不会杀进程。'
    exit 1
}
Write-Host '  未运行，可以继续'

Write-Host ''
Write-Host '=== 2. 校验新内核 ==='
if (-not (Test-Path $NewKernel)) { Write-Host "  找不到 $NewKernel" -ForegroundColor Red; exit 2 }
$new = Get-Item $NewKernel
$sizeMB = $new.Length / 1MB
Write-Host ("  路径 {0}" -f $new.FullName)
Write-Host ("  大小 {0:N1} MB" -f $sizeMB)
if ($sizeMB -lt 300 -or $sizeMB -gt 450) {
    Write-Host '  大小不在 300-450 MB 区间，疑似不是内核产物，已中止' -ForegroundColor Red
    exit 3
}
$newSha = (Get-FileHash $new.FullName -Algorithm SHA256).Hash.ToLower()
Write-Host ("  SHA256 {0}" -f $newSha.Substring(0, 24))

Write-Host ''
Write-Host '=== 3. 备份现装内核 ==='
if (-not (Test-Path $Target)) { Write-Host "  现装内核不存在：$Target" -ForegroundColor Red; exit 4 }
$stamp = Get-Date -Format 'HHmmss'
$backup = "$Target.bak-$stamp"
Copy-Item $Target $backup
$oldSha = (Get-FileHash $backup -Algorithm SHA256).Hash.ToLower()
Write-Host ("  备份 {0}" -f $backup)
Write-Host ("  原 SHA256 {0}" -f $oldSha.Substring(0, 24))

Write-Host ''
Write-Host '=== 4. 替换 ==='
Copy-Item $new.FullName $Target -Force
$afterSha = (Get-FileHash $Target -Algorithm SHA256).Hash.ToLower()
Write-Host ("  新 SHA256 {0}" -f $afterSha.Substring(0, 24))
if ($afterSha -ne $newSha) {
    Write-Host '  替换后哈希不符，正在回滚' -ForegroundColor Red
    Copy-Item $backup $Target -Force
    exit 5
}

Write-Host ''
Write-Host '=== 完成 ===' -ForegroundColor Green
Write-Host '  回滚命令：'
Write-Host ("  Copy-Item '{0}' '{1}' -Force" -f $backup, $Target)
