# 替换 Codex 内核（需用户确认后手动执行）

编译产物下载并解压后，用本脚本替换 `D:\CodexOffline\_internal\app\resources\codex.exe`。

## 前置检查（脚本会做）

1. 确认 ChatGPT.exe 未在运行 —— 在运行则**直接退出**，不杀进程
2. 确认新内核存在、大小合理（约 380-410 MB）
3. 备份现装内核为 `codex.exe.bak-<时间戳>`
4. 替换并核对 SHA256

## 用法

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File D:\AAPP\codex-mp\scripts\replace-kernel.ps1 -NewKernel "C:\path\to\codex.exe"
```

## 回滚

```powershell
Copy-Item "D:\CodexOffline\_internal\app\resources\codex.exe.bak-<时间戳>" `
          "D:\CodexOffline\_internal\app\resources\codex.exe" -Force
```

## 数据安全

只动 `D:\CodexOffline\_internal\app\resources\codex.exe`。
**不碰** `C:\Users\a7760\.codex`（会话、配置、catalog 都在那里）。
