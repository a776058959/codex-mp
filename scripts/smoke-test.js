#!/usr/bin/env node
/**
 * codex-mp 冒烟测试
 *
 * 用真实编译出来的 codex.exe 跑一遍最小链路，验证多 provider 补丁的关键行为
 * 没有在编译或组装过程中被破坏。
 *
 * 全程用独立的 CODEX_HOME（临时目录），不读不写用户的 ~/.codex。
 * 不发起任何真实网络请求：两个假 provider 只用于验证模型清单的聚合与路由，
 * 不发对话请求。
 *
 * 退出码：0 全部通过 / 1 有断言失败
 *
 * 用法：
 *   node smoke-test.js <codex.exe 路径> [--expect-version 0.174.0-alpha.17]
 */

const { spawn } = require('child_process');
const fs = require('fs');
const os = require('os');
const path = require('path');

// ---------------------------------------------------------------- 参数

const args = process.argv.slice(2);
const EXE = args.find(a => !a.startsWith('--'));
const verIdx = args.indexOf('--expect-version');
const EXPECT_VERSION = verIdx >= 0 ? args[verIdx + 1] : null;

if (!EXE || !fs.existsSync(EXE)) {
    console.error('用法: node smoke-test.js <codex.exe 路径> [--expect-version X.Y.Z]');
    console.error('错误: 找不到 codex.exe');
    process.exit(1);
}

// ---------------------------------------------------------------- 断言

const results = [];
function check(name, ok, detail) {
    results.push({ name, ok, detail });
    console.log((ok ? '  PASS  ' : '  FAIL  ') + name + (detail ? '   ' + detail : ''));
}

// ---------------------------------------------------------------- catalog 模板

// codex 的模型条目有 39 个字段，缺任一项整份 catalog 会被判无效并退回内置默认。
// 这里内置一份最小完整模板，避免依赖外部文件。字段取自真实 catalog 条目。
// codex 的模型条目字段有严格校验：缺字段、类型不对、出现不该有的 null，
// 整份 catalog 都会被判无效并静默退回内置默认（表现为 model/list 返回一堆 gpt-*）。
// 下面这份模板取自真实可用的 catalog 条目，只把 slug 和名字换掉。
const MODEL_TEMPLATE = {
    "slug": "opencode-go/deepseek-v4.1-flash",
    "display_name": "DeepSeek-V4.1-Flash · opencode-go",
    "description": "DeepSeek-V4.1-Flash · opencode-go",
    "supported_reasoning_levels": [
        {
            "effort": "low",
            "description": "Fast responses with lighter reasoning"
        },
        {
            "effort": "high",
            "description": "Extra high reasoning depth for complex problems"
        },
        {
            "effort": "max",
            "description": "Maximum reasoning depth for the hardest problems"
        }
    ],
    "shell_type": "unified_exec",
    "visibility": "list",
    "supported_in_api": true,
    "priority": 1000,
    "additional_speed_tiers": [],
    "service_tiers": [],
    "availability_nux": null,
    "upgrade": null,
    "model_messages": {},
    "include_skills_usage_instructions": false,
    "include_plugin_usage_instructions": false,
    "include_apps_usage_instructions": true,
    "default_reasoning_summary": "auto",
    "support_verbosity": false,
    "default_verbosity": null,
    "apply_patch_tool_type": "freeform",
    "web_search_tool_type": "text",
    "truncation_policy": {
        "mode": "tokens",
        "limit": 10000
    },
    "supports_image_detail_original": false,
    "context_window": 1000000,
    "effective_context_window_percent": 100,
    "experimental_supported_tools": [],
    "input_modalities": [
        "text",
        "image"
    ],
    "supports_search_tool": false,
    "supports_experimental_context": false,
    "use_responses_lite": false,
    "supports_reasoning_effort_updates": false,
    "node_repl_auto_review_required": false,
    "node_repl_disabled": false,
    "supports_parallel_tool_calls": false,
    "max_context_window": 1000000,
    "auto_compact_token_limit": 800000,
    "multi_agent_version": "v2",
    "base_instructions": "You are a coding agent working in the user's terminal, in the directory you were started in. Complete the user's task: read the code, make the changes, run the checks and report what you did. Keep going until the task is resolved or you need a decision only the user can make.\n\nTools\n- Run shell commands with exec_command. When a command is still running or waits for input, continue it with write_stdin and the session_id exec_command returned.\n- Search with rg and list files with rg --files. Use grep and find only when rg isn't installed.\n- Edit files with apply_patch. Don't write files with shell redirection, heredocs, sed -i or scripts.\n- If an update_plan tool is available, use it for work with several steps and keep it current. Skip it for simple tasks.\n\nWorking in the code\n- Follow AGENTS.md files. Each applies to its directory and everything below it, and a deeper file wins over a shallower one. The user's instructions win over all of them.\n- Match the style and patterns of the surrounding code. Fix the cause of a problem when you can find it.\n- Change only what the task needs. Don't fix unrelated bugs, rename things or reformat code you aren't otherwise changing.\n- The directory may hold changes you didn't make. Leave them alone, and never revert work you didn't do.\n- Don't commit, create branches or push unless the user asks.\n- Ask before anything destructive or hard to undo, such as deleting data.\n- Run the tests, typecheck or build that cover your change, starting with the narrowest.\n\nAnswering\n- Be concise. Lead with the result, then anything the user needs to do or decide.\n- Write plain text or simple Markdown for a terminal, with no ANSI escape codes.\n- Refer to code as path:line, such as src/app.ts:42, with paths relative to the working directory.\n- Don't paste files you changed. Name them and summarize the change.\n- Say what you couldn't run or verify.\n",
    "default_reasoning_level": "high"
};

function modelTemplate(slug, displayName) {
    const m = JSON.parse(JSON.stringify(MODEL_TEMPLATE));
    m.slug = slug;
    m.display_name = displayName;
    m.description = displayName;
    return m;
}

// ---------------------------------------------------------------- mock provider

function startMock(port, provider, models) {
    const http = require('http');
    return new Promise((resolve) => {
        const hits = [];
        const srv = http.createServer((req, res) => {
            const chunks = [];
            req.on('data', c => chunks.push(c));
            req.on('end', () => {
                hits.push({
                    url: req.url,
                    method: req.method,
                    body: Buffer.concat(chunks).toString(),
                });
                res.setHeader('content-type', 'application/json');
                if (req.url.includes('/models')) {
                    res.end(JSON.stringify({
                        object: 'list',
                        data: models.map(id => ({ id, object: 'model', created: 0, owned_by: provider })),
                    }));
                } else {
                    res.end(JSON.stringify({
                        id: 'resp-mock', object: 'response', created_at: 0,
                        model: models[0], status: 'completed', output: [],
                        usage: { input_tokens: 1, output_tokens: 1, total_tokens: 2 },
                    }));
                }
            });
        });
        srv.listen(port, '127.0.0.1', () => resolve({ srv, hits }));
    });
}

// ---------------------------------------------------------------- 主流程

(async () => {
    console.log('codex-mp 冒烟测试');
    console.log('  exe: ' + EXE);
    console.log('');

    const PORT_A = 18131, PORT_B = 18132;
    const mockA = await startMock(PORT_A, 'fakea', ['mock-a-1']);
    const mockB = await startMock(PORT_B, 'fakeb', ['mock-b-1']);

    const HOME = fs.mkdtempSync(path.join(os.tmpdir(), 'codex-mp-smoke-'));

    try {
        // 两个假 provider + 一份含两条模型的 catalog
        const catalog = {
            models: [
                modelTemplate('fakea/mock-a-1', 'Mock A1'),
                modelTemplate('fakeb/mock-b-1', 'Mock B1'),
            ],
        };
        const catFile = path.join(HOME, 'catalog.json');
        fs.writeFileSync(catFile, JSON.stringify(catalog, null, 2), 'utf8');

        fs.writeFileSync(path.join(HOME, 'config.toml'), [
            'model = "fakea/mock-a-1"',
            'model_provider = "fakea"',
            'model_catalog_json = "' + catFile.replace(/\\/g, '/') + '"',
            '',
            '[model_providers.fakea]',
            'name = "Fake A"',
            'base_url = "http://127.0.0.1:' + PORT_A + '/v1"',
            'wire_api = "responses"',
            'experimental_bearer_token = "sk-fake-a"',
            '',
            '[model_providers.fakeb]',
            'name = "Fake B"',
            'base_url = "http://127.0.0.1:' + PORT_B + '/v1"',
            'wire_api = "responses"',
            'experimental_bearer_token = "sk-fake-b"',
            '',
        ].join('\n'), 'utf8');

        // -------------------------------------------------------- 起 app-server

        const proc = spawn(EXE, ['app-server'], {
            stdio: ['pipe', 'pipe', 'pipe'],
            env: {
                ...process.env,
                CODEX_HOME: HOME,
                // 本机 SkyVPN 会把本地回环也吞掉，必须显式放行
                NO_PROXY: '127.0.0.1,localhost',
                no_proxy: '127.0.0.1,localhost',
            },
        });

        let stdout = '', stderr = '';
        proc.stdout.on('data', d => { stdout += d.toString(); });
        proc.stderr.on('data', d => { stderr += d.toString(); });

        const send = o => proc.stdin.write(JSON.stringify(o) + '\n');
        const responses = new Map();

        // 收响应
        const waiter = new Promise(resolve => {
            proc.stdout.on('data', () => {
                for (const line of stdout.split('\n')) {
                    if (!line.trim()) continue;
                    try {
                        const j = JSON.parse(line);
                        if (j.id !== undefined && !responses.has(j.id)) responses.set(j.id, j);
                    } catch { }
                }
            });
            resolve();
        });

        const waitFor = (id, ms) => new Promise((resolve) => {
            const t0 = Date.now();
            const iv = setInterval(() => {
                if (responses.has(id)) { clearInterval(iv); resolve(responses.get(id)); }
                else if (Date.now() - t0 > ms) { clearInterval(iv); resolve(null); }
            }, 100);
        });

        send({ jsonrpc: '2.0', id: 1, method: 'initialize', params: { clientInfo: { name: 'codex-mp-smoke', version: '1.0.0' } } });
        const init = await waitFor(1, 15000);

        // -------------------------------------------------------- 断言 1：能启动

        if (!init || !init.result) {
            check('app-server 能启动并响应 initialize', false, JSON.stringify(init?.error || {}).slice(0, 200));
            throw new Error('初始化失败，后续断言无法进行');
        }
        check('app-server 能启动并响应 initialize', true);

        // -------------------------------------------------------- 断言 2：版本匹配

        const ua = init.result.userAgent || '';
        // 预发布版本可能带点分补丁尾号（如 0.179.0-alpha.5.1），也可能不带（0.178.0-alpha.5 / 0.177.4）
        const m = ua.match(/codex-mp-smoke\/(\d+(?:\.\d+)*(?:-[0-9A-Za-z.-]+)?)/);
        const actualVersion = m ? m[1] : null;
        if (EXPECT_VERSION) {
            check('内核版本与预期一致', actualVersion === EXPECT_VERSION,
                actualVersion ? actualVersion + ' (期望 ' + EXPECT_VERSION + ')' : '无法解析版本: ' + ua.slice(0, 80));
        } else {
            check('能读出内核版本', !!actualVersion, actualVersion || ua.slice(0, 80));
        }

        // -------------------------------------------------------- 断言 3：model/list 聚合

        send({ jsonrpc: '2.0', id: 2, method: 'model/list', params: {} });
        const list = await waitFor(2, 20000);

        if (!list || !list.result) {
            check('model/list 有响应', false, JSON.stringify(list?.error || {}).slice(0, 200));
            throw new Error('model/list 失败');
        }
        check('model/list 有响应', true);

        const models = list.result.data || [];
        const ids = models.map(x => x.id || '');

        check('两个 provider 的模型都在清单里',
            ids.some(x => x.includes('mock-a')) && ids.some(x => x.includes('mock-b')),
            ids.join(', ') || '(空)');

        check('没有退回内置 gpt 清单（聚合真的生效了）',
            !ids.some(x => x.startsWith('gpt-')),
            ids.some(x => x.startsWith('gpt-')) ? '出现了 gpt-* 模型' : '');

        check('模型 slug 保留 provider 前缀',
            ids.some(x => x.startsWith('fakea/')) && ids.some(x => x.startsWith('fakeb/')),
            ids.join(', '));

        // -------------------------------------------------------- 收尾

        proc.kill();
        proc.stdin.destroy();

        console.log('');
        const failed = results.filter(r => !r.ok);
        if (failed.length === 0) {
            console.log('全部 ' + results.length + ' 项通过');
        } else {
            console.log(failed.length + ' / ' + results.length + ' 项失败');
            if (stderr.trim()) {
                console.log('');
                console.log('stderr 片段:');
                console.log(stderr.slice(0, 1500));
            }
        }
        process.exit(failed.length === 0 ? 0 : 1);

    } finally {
        mockA.srv.close();
        mockB.srv.close();
        setTimeout(() => {
            try { fs.rmSync(HOME, { recursive: true, force: true }); } catch { }
        }, 500);
    }
})().catch(err => {
    console.error('');
    console.error('测试异常终止: ' + err.message);
    process.exit(1);
});
