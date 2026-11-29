# codex-mp — Codex 桌面版多 provider 热切换

让 Codex 桌面版在同一会话内切换模型时，**自动切换到该模型所属的接入商（provider）**，不用重启。

原生 Codex 做不到这件事：`ModelClient` 在会话创建时就把 provider 固定了，切模型只改请求里的模型名字，base_url 和凭据不变。UI 里那个「切换供应商」本质是改配置 + 重启。

## 它做了什么

```
model/list        聚合所有 provider 的模型，合并成一张列表
路由表            每个 "<provider>/<model>" 记下归属
请求构造          按 slug 前缀查表 → set_provider_override → 剥前缀 → 发送
```

关键在最后一步。它发生在 `core/src/client.rs` 的 `build_responses_request` 里——**所有 HTTP 请求的必经之路**，不管前端走哪条 RPC 都绕不过去。

## 仓库结构

```
overlay/                     改好的源文件（12 个），升级时覆盖到新源码上
  codex-rs/core/src/...
  codex-rs/app-server/...
patches/multi-provider.patch 等价补丁（仅供参考，overlay 优先）
scripts/build.ps1            构建脚本
scripts/check-upstream.ps1   检测官方有没有发新版
versions.json                版本对应表
```

**为什么用 overlay 而不是 patch**：三个文件在多个会话里反复改过（`client.rs` 比官方多 80 行），生成的 patch 里混着历史改动，语义不纯。overlay 直接把「最终状态」存下来，覆盖即可，不依赖上下文匹配。

代价是**版本跨度大时不能盲覆盖**——如果官方重构了 `client.rs`，overlay 会把官方的新改动一起抹掉。升级前必须 diff 一遍。

## 涉及的 12 个文件

| 文件 | 作用 |
|---|---|
| `core/src/client.rs` | **核心**：provider 注册表、`retarget_from_slug`、请求前剥前缀 |
| `core/src/session/session.rs` | 会话创建时把 `config.model_providers` 注入注册表 |
| `core/src/session/thread_settings.rs` | 结构体加字段后的解构兼容 |
| `core/src/thread_manager.rs` | 同上 |
| `protocol/src/protocol.rs` | `ThreadSettingsOverrides` 加 `model_provider` 字段 |
| `app-server/.../catalog_processor.rs` | 填路由表时按 slug 前缀定归属 |
| `app-server/.../thread_processor.rs` | thread 入口按前缀推 provider |
| `app-server/.../turn_processor.rs` | turn 层查路由表 + 传 provider 给 core |
| `core/src/session/step_activation.rs` | `TurnSettingsUpdate` 解构适配 |
| `app-server/src/message_processor.rs` | 消息分发适配 |
| `app-server/src/request_processors.rs` | 处理器注册 |
| `async-utils/src/lib.rs` | 线程栈 16MB→64MB |

## 编译

```powershell
.\scripts\build.ps1 -Tag rust-v0.171.0-alpha.13.2
```

必须设置 `CARGO_PROFILE_RELEASE_LTO=false`——LTO 会让产物在这台机器上以 `STATUS_STACK_BUFFER_OVERRUN 0xc0000409` 崩溃。

全量约 60 分钟。增量只在「改同一份代码重编」时有效，跨 tag 升级等于全量。

## 已知坑

**Windows 编译 codex 需要三重设置同时生效**，缺一个就会失败：

```
git config --system core.longpaths true
注册表 HKLM\SYSTEM\CurrentControlSet\Control\FileSystem\LongPathsEnabled = 1
CARGO_HOME 指向短路径
```

原因：`rusty_v8` 子模块路径超过 260 字符。

**代理端口每次启动会变**，脚本必须从注册表读，不能硬编码：

```powershell
$p = Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings'
if ($p.ProxyEnable -eq 1) { $env:HTTPS_PROXY = "http://$($p.ProxyServer)" }
```

**GitHub clone 需要 `http.sslBackend=openssl`**，否则本机 schannel 会报 `SEC_E_NO_CREDENTIALS`。

## 用法

```powershell
# 1. 查有没有新版
.\scripts\check-upstream.ps1

# 2. 按 versions.json 里的 tag 编译
.\scripts\build.ps1 -Tag rust-v0.171.0-alpha.13.2

# 3. 装到离线版
Copy-Item .\out\codex.exe "D:\CodexOffline\_internal\app\resources\codex.exe" -Force
```

**替换前先关 Codex**。数据目录 `C:\Users\<用户>\.codex` 永远不动。
