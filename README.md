# codex-mp

让 Codex 桌面版支持**在同一会话内切换不同 AI 接入商**。

官方 Codex 一个会话绑定一个提供商：想换别家只能改配置文件的默认 provider，再开新会话，旧会话的上下文就废了。这个项目给 Codex 的后端内核打补丁，让每次请求按模型名里的供应商前缀决定去向。

```
同一会话内：
  选 opencode-go/deepseek-v4.1-flash  →  请求发往 opencode-go
  改选 apigoto/gpt-6.2-sol            →  请求发往 apigoto
  再改回 deepseek/deepseek-flash      →  请求发往 deepseek
```

会话历史、上下文、已打开的文件全部保留，只换后端出口。

---

## 目录

- [快速开始](#快速开始)
- [包里有什么](#包里有什么)
- [首次使用](#首次使用)
- [手工配置](#手工配置)
- [自行编译内核](#自行编译内核)
- [正式包怎么组装](#正式包怎么组装)
- [已知限制](#已知限制)
- [项目结构](#项目结构)
- [上游项目](#上游项目)
- [许可](#许可)

---

## 快速开始

从 [Releases](https://github.com/a776058959/codex-mp/releases) 下载最新正式版。

1. 解压到任意目录（路径不带中文和空格更稳）
2. 双击 `CodexLauncher.exe`
3. 在「提供商与模型」页填 API Key 和端点
4. 回「启动」页点启动

不需要预先安装 Codex，也不需要自己配配置文件。

首次运行会在 `%USERPROFILE%\.codex\` 下建配置目录。如果那里已经有会话，不会动。

### Release 有两种

| Tag 格式 | 是什么 | 怎么用 |
|---|---|---|
| `v26.1120.6357.0` | 正式版，完整分发包 | 解压即用 |
| `kernel-dev-0.171.0-alpha.13.2-r14` | 开发版，只有内核 | 覆盖到已有离线版，调试用 |

正式版的版本号跟官方桌面版对齐，因为它检测新版检测的就是桌面版版本。

---

## 包里有什么

```
codex-mp-26.1120.6357.0/
├── CodexLauncher.exe                 启动器，双击这个
├── config.toml.example               配置模板（纯注释，不带 key）
├── build-info.json                   版本与哈希信息
├── Codex.cmd                         命令行启动方式
├── Setup Codex.cmd                   首次初始化
└── _internal/
    ├── setup-codex-offline.ps1       离线初始化脚本
    └── app/
        ├── ChatGPT.exe               前端
        ├── resources/
        │   ├── app.asar              前端界面
        │   └── codex.exe             后端内核（本项目编译）
        └── ...                       技能集、运行时、依赖
```

三部分来源不同：

| 部分 | 来源 |
|---|---|
| 前端（ChatGPT.exe、app.asar、技能集） | [上游离线版](https://github.com/lusipad/unofficial-codex-app-offline)，原样保留 |
| 后端内核 `codex.exe` | 本仓库基于 `openai/codex` 对应 tag 编译，加了多 provider 补丁 |
| `CodexLauncher.exe` | 本仓库 `launcher/` 源码编译 |

包内**不含**任何 `config.toml`、`auth.json`、会话数据库。打包脚本会把它们找出来并中止。

---

## 首次使用

启动器有五个页面。

### 启动

显示 Codex 的安装状态与版本，点按钮启动。启动时会复现离线版 `Codex.cmd` 的全部环境设置：

```
CODEX_ELECTRON_ENABLE_WINDOWS_COMPUTER_USE=1
CODEX_OFFLINE_ROOT = <程序根目录>
CODEX_HOME         = 从 skill-installer.env 读（系统已有则不覆盖）
工作目录            = _internal\app
```

### 提供商与模型

左侧列出 `config.toml` 里的所有 `[model_providers.*]`，右侧编辑详情。

新增一个接入商需要填：

| 字段 | 说明 |
|---|---|
| ID | 段名，也是模型前缀（如 `apigoto`） |
| 显示名 | 界面上看到的名字 |
| base_url | API 端点 |
| wire_api | `responses` 或 `chat` |
| API Key | 存在 `experimental_bearer_token`，或改用 `auth` 执行命令取 |

填完点「获取可用模型」，会从接入商端点拉模型清单，勾选后导入。导入时自动加供应商前缀，并尽量带上思考强度配置。

### 思考挡位

Codex 界面上能选哪些思考强度，由两件事取交集决定：

1. 每个模型条目里的 `supported_reasoning_levels`
2. `config.toml` 的 `[desktop] enabled-reasoning-efforts` 全局白名单

这个页面把两件事分开管：

- **白名单**：勾选式编辑，可手工加自定义档位。配置里没有这一项时，「补齐白名单」按钮才可点
- **模型挡位**：每行左边可编辑、右边显示实际会显示的结果。拉取到的值会填进左边作为默认，可以直接保存，也可以改完再保存

不同接入商支持的档位不一样（有的只到 `max`，有的有 `ultra`），有些端点干脆不返回档位信息。这里的值是参考，以实际能用为准。

### 版本与更新

显示前端版本、内核版本、配置路径。有配置不一致时会列出来：

- 警告级：供应商段不存在、模型不在清单里 —— 可以看出问题
- 说明级：`model` 前缀与 `model_provider` 不同 —— 这不影响使用，实际路由按前缀走

### 关于

版本、项目地址、上游出处。

---

## 手工配置

不用启动器也可以。编辑 `%USERPROFILE%\.codex\config.toml`：

```toml
# 接入商
[model_providers.apigoto]
name = "apigoto"
base_url = "https://api.example.com/v1"
wire_api = "responses"
experimental_bearer_token = "sk-..."

[model_providers.opencode-go]
name = "OpenCode Go"
base_url = "https://api2.example.com/v1"
wire_api = "responses"
auth = { command = "opencode token", args = [] }
```

```toml
# 默认模型（带供应商前缀）
model = "apigoto/gpt-6.2-sol"
model_provider = "apigoto"
model_catalog_json = "C:/Users/你/.codex/model-catalogs/我的清单.json"

# 可选：思考强度白名单
[desktop]
enabled-reasoning-efforts = ["low", "medium", "high", "xhigh", "max"]
```

模型清单是独立的 JSON 文件，每个条目形如：

```json
{
  "slug": "apigoto/gpt-6.2-sol",
  "display_name": "GPT-6.2 Sol",
  "context_window": 200000,
  "default_reasoning_level": "medium",
  "supported_reasoning_levels": [
    { "effort": "low", "description": "快速响应" },
    { "effort": "medium", "description": "平衡" },
    { "effort": "high", "description": "深度推理" }
  ]
}
```

`slug` 的前缀必须对应某个 `[model_providers.<id>]`。

---

## 自行编译内核

内核源码不在本仓库。编译时从 `openai/codex` 克隆指定 tag，再用 `overlay/` 覆盖掉要改的文件。

### 两个工作流

| 文件 | 触发 | 做什么 |
|---|---|---|
| `release.yml` | 每天 UTC 04:00 定时，也可手动补跑 | 正式版完整包 |
| `kernel.yml` | 仅手动 | 只编内核，测后端改动 |

**release.yml 的流程**

1. 取官方 MSIX 的 ETag，与 `versions.json` 最后一条比对
2. 没变就结束，不下载不编译
3. 变了则下 MSIX，解出前端版本（`AppxManifest`）与后端版本（`codex.exe --version`）
4. 验证后端版本对应的 tag 在 `openai/codex` 存在
5. **检查上游离线版仓库有没有同版本的 `portable.zip`**
   没有就结束——这一步放在编译前，避免编完一个多小时后才发现组装不出包
6. **检查这个版本是不是已经连续编译失败 3 次**（见下方闸门）
7. 编译内核、编译启动器
8. 下载上游离线包，换内核之前先校验版本一致（见下方）
9. 放启动器、生成模板、两项自检
10. 发正式版：

```
tag     v<桌面版版本号>          例 v26.1120.6357.0
标题    ChatGPT <桌面版版本号> (codex-mp)
```

上游还没跟上时，`versions.json` 不会更新（只有发布成功才追加记录），
所以次日 ETag 仍是新的，上游一旦跟上会自动继续，不需要人工介入。

**编译失败闸门**

同一个版本连续编译失败 3 次后就不再重试，避免上游重构导致 overlay 不兼容时
每天白烧一个多小时。状态存在 `build-attempts.json`：

```json
{ "etag": "0x8DF...", "version": "26.1201.5006.0", "count": 2, "skipped": false }
```

| 情况 | 行为 |
|---|---|
| 官方出了新版（etag 变了） | 旧计数作废，重新开始 |
| 同一版本，计数小于 3 | 编译 |
| 同一版本，计数到 3 | 跳过这个版本，等官方出新版再说 |
| 编译成功 | 计数清零 |

只有 `build` 真的跑起来并失败才计数。上游离线包没跟上时 `build` 根本不启动，
不计入失败次数，次日上游跟上仍会自动继续。

**内核版本一致性校验**

上游对 `codex.exe` 只做一件事：跑 `--version` 拿版本号，再按该版本号从
`openai/codex` 下载对应的 `models.json` 生成 `models-api.json`。它不改这个文件的任何字节，
所以替换内核是安全的——但换进去的版本必须和上游那个一致，否则包里的
`models-api.json` 就对应不上了。

组装时会在替换前后各跑一次 `--version`：替换前比对上游版本与本次编译版本，
不一致直接报错并打出两个版本；替换后再确认自启版本正确。


**kernel.yml**

只编内核，产物只有一个 zip：

```bash
gh workflow run kernel.yml -f tag=rust-v0.171.0-alpha.13.2
```

解压后覆盖到已有离线版的 `_internal\app\resources\codex.exe`。
tag 格式 `kernel-dev-<内核版本>-r<run号>`，不占正式版号。

### 本地编译

```powershell
.\scripts\build.ps1 -Tag rust-v0.171.0-alpha.13.2
```

环境要求：

- Rust 工具链
- `git config --global core.longpaths true` 且注册表 `LongPathsEnabled=1`
  （rusty_v8 子模块路径超过 260 字符）
- `CARGO_HOME` 指向短路径

单次编译 70~140 分钟。

---

## 正式包怎么组装

正式版由 CI 自动组装，三步：

**1. 编译启动器**

```powershell
dotnet publish launcher/CodexLauncher.csproj `
  -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true `
  -p:EnableCompressionInSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true `
  -o launcher-out
```

**2. 下载上游离线包**

```powershell
gh release download offline-v26.1120.6357.0 `
  -R lusipad/unofficial-codex-app-offline `
  -p '*portable.zip' -D base
```

核对上游 `SHA256SUMS.txt`，解压，定位含 `_internal` 的那层目录。

**3. 组装与自检**

```
校验内核版本：上游那个 codex.exe --version 必须等于本次编译的版本
换 _internal/app/resources/codex.exe
再跑一次 --version 确认换成功了
放 CodexLauncher.exe 到根目录
生成 config.toml.example
写 build-info.json

安全检查：不得出现 config.toml / auth.json / 会话库
必需文件：启动器、ChatGPT.exe、codex.exe、setup 脚本、build-info、模板

Compress-Archive -CompressionLevel Fastest
```

版本校验的意义：上游会用包内内核的版本号生成 `models-api.json`，
换成别的版本会让包里的模型清单和新内核的行为对不上。

本地想自己组装也可以用 `scripts/make-portable.ps1`：

```powershell
.\scripts\make-portable.ps1 `
  -OfflineRoot D:\CodexOffline `
  -Kernel      .\out\codex.exe `
  -Launcher    .\launcher-out\CodexLauncher.exe `
  -OutDir      .\dist
```

它与 CI 的逻辑一致，区别是读本地已有的离线版目录而不是下载。

---

## 已知限制

### 切换后第一条消息可能发往旧提供商

界面切换模型时，客户端会并发发出两个 RPC（`thread/settings/update` 和实际对话请求），间隔仅几毫秒。极端情况下对话请求在 provider 覆盖生效前就构建完成，会落到会话创建时的提供商，报 `Model xxx isn't included in YYY`。

再发一条即恢复。

### 只提供 `/v1/messages` 的模型无法使用

Codex 的 `wire_api` 仅支持 `responses` 和 `chat`，不支持 Anthropic 的 `messages` 协议。只暴露 `/v1/messages` 端点的模型（部分中转站的 Claude、DeepSeek）在本项目下无法工作，与补丁无关。

### 思考强度以接入商实际支持为准

有的端点返回完整档位列表，有的只给模型名，有的给了但和实际能力不符。启动器拉取到的值只是参考，写进去的档位如果服务端不认，会在请求时报错。遇到就手工改那一条。

### 上下文窗口需要自己确认

`context_window` 由模型条目决定，部分接入商的清单端点不返回该字段。填大了界面显示虚高，填小了浪费。

### 正式版可能落后官方几个版本

正式版需要等上游离线版仓库跟上才有得发。官方更新频繁时，离线版往往滞后一两天，这段时间里自动构建会每天检查、每天跳过，不会出错但也不出新包。

这是有意的：官方那种更新节奏说明版本还不稳定，等它慢下来再出包更合适。

---

## 项目结构

```
overlay/                      补丁文件，覆盖到上游源码
  codex-rs/core/src/
    client.rs                 请求路由（retarget_from_slug 是唯一剥前缀的地方）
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

launcher/                     启动器源码（WPF / .NET 8）
  MainWindow.xaml(.cs)        五个页面
  ProviderStore.cs            config.toml 就地改行,保留注释与行尾符
  ModelCatalog.cs             模型清单读写
  ModelDiscovery.cs           从接入商端点拉模型
  ConfigHealth.cs             配置一致性检查
  ConfigSelfTest.cs           --selftest 的四项断言

scripts/
  build.ps1                   本地编译内核
  make-portable.ps1           本地组装完整包
  replace-kernel.ps1          替换本机内核
  fetch-kernel.mjs            从 Release 下载内核
  check-upstream.ps1          检查上游更新

.github/workflows/
  release.yml   每天检查、编译、组装、发正式版
  kernel.yml     手动编内核，测后端改动
versions.json                 编译记录（tag、SHA256、前端版本）
build-attempts.json           当前版本的编译失败计数（用于闸门）
```

---

## 上游项目

| 项目 | 用途 | 许可 |
|---|---|---|
| [openai/codex](https://github.com/openai/codex) | Codex CLI 与桌面版后端内核源码，本项目的补丁基于它 | Apache-2.0 |
| [lusipad/unofficial-codex-app-offline](https://github.com/lusipad/unofficial-codex-app-offline) | Codex 桌面版离线重打包，提供可替换内核的目录结构与前端 | 见该项目 |
| [openai/skills](https://github.com/openai/skills) | 离线包内置的技能集 | 见该项目 |

本仓库不重新分发上游源码，只包含补丁文件与启动器源码。正式版分发包里的前端部分原样取自上游离线版。

---

## 许可

本仓库的补丁代码与启动器源码基于 [Apache-2.0](https://www.apache.org/licenses/LICENSE-2.0) 授权，与上游 `openai/codex` 一致。

项目名称、商标及相关权利归各自所有者。
