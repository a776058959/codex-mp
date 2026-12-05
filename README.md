# codex-mp — Codex 桌面版多 provider 热切换

给 Codex 桌面版（离线版）的后端打补丁，让**同一个会话里可以在不同接入商之间切换模型**，不用新开会话、不用改配置文件、不用重启。

原版行为：一个会话绑死创建时那个提供商，想换别家只能改 `config.toml` 的默认 provider 再开新会话，旧会话就废了。

## 它做了什么

界面上的模型选择器发出的 slug 形如 `<provider>/<model>`。补丁让每次请求都按这个前缀重新解析提供商，所以：

- 会话里选 `opencode-go/deepseek-v4.1-flash` → 请求去 opencode-go
- 同会话改选 `apigoto/gpt-6.2-sol` → 请求去 apigoto
- 再改回 `deepseek/deepseek-flash` → 请求去 deepseek

会话历史、上下文、已开的文件都保留，只换后端出口。

## 分发形态

**解压即用**。产物是一个 zip，里面是完整的离线版 + 我们编的内核 + 启动器：

```
CodexMP-<版本>-win-x64.zip
└── （解压到你喜欢的目录）
    ├── CodexLauncher.exe          ← 主入口，双击这个
    ├── Codex.cmd                  ← 保留，命令行方式启动
    ├── Setup Codex.cmd            ← 保留，等价于启动器里的「运行初始化」
    ├── config.toml.example        ← 配置示例，不带任何密钥
    └── _internal\
        ├── app\
        │   ├── ChatGPT.exe
        │   └── resources\codex.exe   ← 我们的内核（已含多 provider 补丁）
        └── setup-codex-offline.ps1
```

首次使用建议先点启动器的「版本与更新 → 运行初始化」，它做的事和 `Setup Codex.cmd` 完全一样（调同一个 ps1），包含注册 `codex://` 协议、装 Appx shim、写模型清单等。

**分发包里不含任何配置和密钥。** `config.toml` 需要你自己生成——用启动器的「提供商与模型」页添加即可，它会就地写这个文件，不破坏你已有的其他配置。

## 仓库结构

```
overlay/                    本仓库唯一的内容：改过的 .rs 文件
scripts/
  make-portable.ps1         组装分发包（离线版 + 内核 + 启动器 → zip）
  replace-kernel.ps1        只换本机内核（开发时用）
  fetch-kernel.mjs          从 Releases 取内核
.github/workflows/build.yml 编译 + 发布 Releases
versions.json               编译记录（tag、SHA256、验证状态）
```

源码本身不在此仓库，编译时从 `openai/codex` 浅克隆指定 tag 再覆盖 `overlay/`。

## 编译

两种方式，产物一样。

### 自动（推荐）

`.github/workflows/build.yml` 每天 UTC 04:00 检查一次官方 MSIX：

1. 取 MSIX 的 ETag，和 `versions.json` 最后一条比较
2. 没变 → 直接结束，不下载不编译
3. 变了 → 下 MSIX，解出前端版本（`AppxManifest`）和后端版本（`codex.exe --version`）
4. 用后端版本拼 tag（`rust-v<版本>`），验证该 tag 在 `openai/codex` 真实存在
5. 全部对上 → 编译 → **发布到 Releases**

产物发布为 `kernel-<版本>` 的 Release，里面是 `codex-mp-<版本>.zip`（含 `codex.exe` 和 `build-info.json`）。Artifacts 里也留一份，只保留 7 天，用于出问题时排查。

### 手动

```powershell
# 指定 tag 编（跳过 ETag 检测）
gh workflow run build.yml -f tag=rust-v0.171.0-alpha.13.2
```

或者本地：

```powershell
.\scripts\build.ps1 -Tag rust-v0.171.0-alpha.13.2
```

本地编译要求（Windows）：

- `git config --global core.longpaths true` 且注册表 `LongPathsEnabled=1`
  （rusty_v8 子模块路径超 260 字符）
- `CARGO_HOME` 用短路径
- 单次编译 70~140 分钟

## 组装分发包

编译产物只是一个 `codex.exe`。要变成别人能直接用的 zip，需要把它和离线版合起来：

```powershell
.\scripts\make-portable.ps1 `
    -OfflineRoot D:\CodexOffline `
    -Kernel      .\out\codex.exe `
    -Launcher    D:\CodexLauncher\CodexLauncher.exe `
    -OutDir      D:\AAPP\dist
```

脚本会：

1. 复制离线版整个目录（排除 `unins000.exe` / `unins000.dat`）
2. 用我们的 `codex.exe` 覆盖 `_internal\app\resources\codex.exe`
3. 把启动器放到根目录
4. 生成 `config.toml.example`（纯注释，无密钥）
5. 自检六个必需文件都在
6. 自检**没有**任何用户配置混入（发现 `config.toml` / `auth.json` 直接报错退出）
7. 打 zip 并打印 SHA256

## 启动器

`CodexLauncher.exe` 是 WPF 单文件（68 MB，自包含 .NET 8），负责：

- **启动** —— 等价于 `Codex.cmd`，包括 `CODEX_HOME` 的三级回退（系统已有 → 根目录 `skill-installer.env` → `_internal\skill-installer.env`）
- **初始化** —— 调 `_internal\setup-codex-offline.ps1`，等价于 `Setup Codex.cmd`
- **提供商与模型** —— 管理 `config.toml` 的 `[model_providers.*]` 段和对应的模型清单；能从 `base_url` 在线拉取模型列表一次导入；删提供商时连带清掉它名下的模型
- **版本与更新** —— 从 Releases 取新内核并替换

配置写入是**就地改行**的：只替换目标键那一行，段里的 `http_headers`、注释、行尾符都原样保留。

## 已知坑

**1. 切提供商后第一条消息可能发到旧出口**

壳切模型时并发发两个 RPC（`thread/settings/update` 和 `turn`），中间只隔几毫秒。极端情况下第一条请求在 override 生效前就发出去了，会落到会话创建时的提供商上，报 `Model xxx isn't included in YYY`。再发一条就正常。

根因已在 `overlay/codex-rs/core/src/session/step_activation.rs` 修掉（不再提前剥 provider 前缀，把"定提供商 + 剥前缀"合并到 `build_responses_request` 一处），但如果你用的是旧内核，这个现象还在。

**2. 只提供 `/v1/messages` 的模型用不了**

Codex 的 `wire_api` 只有 `responses` 和 `chat`，没有 Anthropic 的 `messages`。某些中转站把 Claude / DeepSeek 只挂在 `/v1/messages` 上，这类模型在 Codex 侧怎么配都不通，和本补丁无关。

**3. `model_provider_id` 不跟着模型变**

`ThreadSettingsSnapshot.model_provider_id` 取的是 `config.model_provider_id`，和当前对话用的模型无关。日志里它一直是会话创建时的值，这是正常的——实际路由由 `provider_override` 决定。

**4. `versions.json` 的 tag 必须和内核版本严格对应**

版本号是四段式（`0.171.0-alpha.13.2`），正则不能用 `\d+` 只吃一段，否则会被截成 `alpha.13`，而 `rust-v0.171.0-alpha.13` 这个 tag 真实存在，会静默编出错误版本。

## 涉及的 12 个文件

```
core/src/session/step_activation.rs     提供商标注与 override 设置
core/src/session/session.rs             provider registry 注册
core/src/session/turn_context.rs        turn 上下文
core/src/client.rs                      retarget_from_slug：按前缀定提供商
core/src/thread_manager.rs              线程管理
app-server/src/request_processors.rs    处理器注册
app-server/src/request_processors/
  catalog_processor.rs                  模型列表聚合多提供商
  turn_processor.rs                     turn 设置转发 provider
  thread_processor.rs                   线程设置
app-server/src/message_processor.rs     消息分发
async-utils/src/lib.rs                  线程栈 16MB→64MB
```

## 验证状态

`versions.json` 里每条记录的 `status` 字段：

- `untested` —— 由 CI 编出，没在真实桌面版上验证过
- `verified` —— 在真实离线版上验证过，`kernelSha256` 有值

发布前请确认要用的那条是 `verified`，或者是刚编出来自己试过的。

## 许可

本仓库只包含补丁文件，不改动上游源码的分发。上游 `openai/codex` 是 Apache-2.0。
