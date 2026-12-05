# codex-mp

让 Codex 桌面版支持**在同一会话内切换不同 AI 接入商**。

官方 Codex 一个会话绑定一个提供商：想换别家只能改配置文件的默认 provider，再开新会话，旧会话的上下文就废了。这个项目给 Codex 的后端内核打补丁，让每次请求按模型名里的供应商前缀决定去向，于是同一会话可以自由切换。

```
同一会话内：
  选 opencode-go/deepseek-v4.1-flash  →  请求发往 opencode-go
  改选 apigoto/gpt-6.2-sol            →  请求发往 apigoto
  再改回 deepseek/deepseek-flash      →  请求发往 deepseek
```

会话历史、上下文、已打开的文件全部保留，只换后端出口。

---

## 目录

- [安装](#安装)
- [使用](#使用)
- [工作原理](#工作原理)
- [自行编译](#自行编译)
- [已知限制](#已知限制)
- [项目结构](#项目结构)
- [上游项目](#上游项目)
- [许可](#许可)

---

## 安装

### 前置条件

需要已有的 **Codex 桌面版离线包**（含 `_internal/app/ChatGPT.exe` 的目录结构）。官方 MSIX 安装版受系统锁定，无法替换后端文件，因此本项目基于离线重打包版本工作。

获取离线包：见 [上游项目](#上游项目) 中的离线版仓库。

### 获取内核

从 [Releases](https://github.com/a776058959/codex-mp/releases) 下载对应版本的压缩包。

Release 分两类：

| Tag 格式 | 说明 | 内容 |
|---|---|---|
| `v<桌面版版本>` | 正式版，跟随官方桌面版更新 | 内核 + 构建信息 |
| `kernel-dev-<内核版本>-r<运行号>` | 手动触发的开发版 | 仅内核 |

正式版 tag 使用官方桌面版版本号（如 `v26.1120.6357.0`），因为版本检测针对的就是桌面版。

### 替换内核

1. 完全退出 Codex（确认任务栏和托盘都没有残留）
2. 解压下载的 zip，得到 `codex.exe`
3. 覆盖到：

```
<离线版目录>\_internal\app\resources\codex.exe
```

建议先备份原文件。

### 校验安装

```powershell
.\_internal\app\resources\codex.exe --version
```

输出应为 `codex-cli 0.171.0-alpha.13.2` 这类版本号。具体版本取决于你下载的 Release。

---

## 使用

### 配置提供商

编辑 `%USERPROFILE%\.codex\config.toml`，为每个接入商添加一段：

```toml
[model_providers.opencode-go]
name = "OpenCode Go"
base_url = "https://api.example.com/v1"
wire_api = "responses"
experimental_bearer_token = "sk-..."
```

字段说明：

| 字段 | 说明 |
|---|---|
| `name` | 显示名 |
| `base_url` | API 端点 |
| `wire_api` | `responses` 或 `chat`，取决于端点支持哪种协议 |
| `experimental_bearer_token` | API 密钥（与 `auth` 二选一） |
| `auth` | 执行命令获取密钥，适合有 CLI 工具的场景 |
| `model_catalog_url` | 模型清单端点，可选 |

### 配置模型

模型清单文件由顶层 `model_catalog_json` 指向，每个模型条目需要 `slug` 带提供商前缀：

```json
{
  "models": [
    {
      "slug": "opencode-go/deepseek-v4.1-flash",
      "display_name": "DeepSeek V4.1 Flash",
      "context_window": 922000,
      "default_reasoning_level": "high",
      "supported_reasoning_levels": [
        { "effort": "low", "description": "快速响应" },
        { "effort": "high", "description": "深度推理" }
      ]
    }
  ]
}
```

`slug` 的前缀必须与 `config.toml` 里的某个 `[model_providers.<id>]` 对应。

### 切换模型

在 Codex 界面的模型选择器里选择即可。切换后**第一条消息可能仍发往旧提供商**（见[已知限制](#已知限制)），再发一条即恢复正常。

### 思考强度

界面上可选的思考强度由两件事共同决定：

1. 模型条目里的 `supported_reasoning_levels`
2. `config.toml` 的全局白名单：

```toml
[desktop]
enabled-reasoning-efforts = ["low", "medium", "high", "xhigh", "max", "ultra"]
```

最终显示的是两者的交集。模型没声明的档位即使写进白名单也不会出现。

---

## 工作原理

### 请求路由

Codex 界面发出的模型标识形如 `<provider>/<model>`。补丁在构建请求时拆开这个标识：

```
"apigoto/gpt-6.2-sol"
   ↓  split_once('/')
provider = "apigoto"    model = "gpt-6.2-sol"
   ↓
查 provider registry，设置本次请求的 provider override
   ↓
请求发往 apigoto 的 base_url，payload 里是裸模型名 gpt-6.2-sol
```

关键实现在 `core/src/client.rs` 的 `retarget_from_slug`，它在 `build_responses_request` 内部调用，所以「决定走哪家」和「决定线上模型名」在同一处完成。

### 模型清单聚合

`catalog_processor.rs` 把配置里所有提供商名下的模型合并成一份清单返回给界面，并按 slug 前缀记录归属关系。

### 为什么不能只改 `model_provider`

`model_provider` 是会话级配置，创建会话时固定。改它需要重开会话，这正是本项目要解决的问题。

补丁的做法是让 `ModelClient` 持有可变引用（`RwLock`）指向当前 provider，每次请求按 slug 前缀重设，这样会话不必重建。

---

## 自行编译

### GitHub Actions（推荐）

工作流 `.github/workflows/build.yml` 每天 UTC 04:00 检查一次官方 MSIX：

1. 比对 MSIX 的 ETag 与 `versions.json` 的记录
2. 未变化则结束，不下载不编译
3. 变化则解出前端版本（`AppxManifest`）与后端版本（`codex.exe --version`）
4. 验证后端版本对应的 tag 在 `openai/codex` 存在
5. 全部通过后编译并发布 Release

手动触发：

```bash
gh workflow run build.yml -f tag=rust-v0.171.0-alpha.13.2
```

### 本地编译

```powershell
.\scripts\build.ps1 -Tag rust-v0.171.0-alpha.13.2
```

环境要求：

- Rust 工具链
- `git config --global core.longpaths true` 且注册表 `LongPathsEnabled=1`（rusty_v8 子模块路径超过 260 字符）
- `CARGO_HOME` 指向短路径

单次编译耗时 70~140 分钟。

### 组装分发包

编译产物只是一个 `codex.exe`。要组装成可分发形式：

```powershell
.\scripts\make-portable.ps1 `
    -OfflineRoot D:\CodexOffline `
    -Kernel      .\out\codex.exe `
    -Launcher    .\CodexLauncher.exe `
    -OutDir      .\dist
```

脚本会复制离线包、替换内核、生成配置模板、自检必需文件，最后打包 zip。

---

## 已知限制

### 切换后第一条消息可能发往旧提供商

界面切换模型时，客户端会并发发出两个 RPC（`thread/settings/update` 和实际对话请求），间隔仅几毫秒。极端情况下对话请求在 provider 覆盖生效前就构建完成，会落到会话创建时的提供商，报 `Model xxx isn't included in YYY`。

再发一条即恢复。

### 只提供 `/v1/messages` 的模型无法使用

Codex 的 `wire_api` 仅支持 `responses` 和 `chat`，不支持 Anthropic 的 `messages` 协议。只暴露 `/v1/messages` 端点的模型（部分中转站的 Claude、DeepSeek）在本项目下无法工作，与补丁无关。

### `model_provider` 与模型前缀不一致是正常的

`model_provider` 只在还没有任何请求时作为兜底，实际路由由模型前缀决定。因此：

```toml
model = "deepseek/deepseek-flash"
model_provider = "apigoto"
```

这个组合可以正常工作。

### 上下文窗口需要手动配置

每个模型条目的 `context_window` 由你自己填。部分提供商的清单端点不返回该字段，需要按实际情况补齐。

---

## 项目结构

```
overlay/                      补丁文件，覆盖到上游源码
  codex-rs/core/src/
    client.rs                 请求路由（retarget_from_slug）
    session/
      step_activation.rs      模型切换时设置 provider
      session.rs              provider registry 注册
      turn_context.rs         turn 上下文
    thread_manager.rs         线程管理
  codex-rs/app-server/src/
    request_processors/
      catalog_processor.rs    模型清单聚合
      turn_processor.rs       provider 转发
      thread_processor.rs     线程设置
    message_processor.rs      消息分发
  codex-rs/async-utils/src/
    lib.rs                    线程栈 16MB → 64MB

scripts/
  build.ps1                   本地编译
  make-portable.ps1           组装分发包
  replace-kernel.ps1          替换本机内核
  fetch-kernel.mjs            从 Release 下载内核
  check-upstream.ps1          检查上游更新

.github/workflows/build.yml   自动编译与发布
versions.json                 编译记录（tag、SHA256、验证状态）
```

上游源码不在本仓库，编译时从 `openai/codex` 克隆指定 tag，再覆盖 `overlay/` 中的文件。

---

## 上游项目

本项目建立在这些工作之上：

| 项目 | 用途 | 许可 |
|---|---|---|
| [openai/codex](https://github.com/openai/codex) | Codex CLI 与桌面版后端内核源码 | Apache-2.0 |
| [lusipad/unofficial-codex-app-offline](https://github.com/lusipad/unofficial-codex-app-offline) | Codex 桌面版离线重打包（提供可替换内核的目录结构） | 见该项目 |
| [openai/skills](https://github.com/openai/skills) | 离线包内置的技能集 | 见该项目 |

本仓库仅包含补丁文件，不重新分发上游源码。

---

## 许可

本仓库的补丁代码基于 [Apache-2.0](https://www.apache.org/licenses/LICENSE-2.0) 授权，与上游 `openai/codex` 一致。

项目名称、商标及相关权利归各自所有者。
