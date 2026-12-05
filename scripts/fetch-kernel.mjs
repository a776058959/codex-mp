// 从 GitHub Actions 下载编译好的 codex.exe 并校验。
// 用法: node fetch-kernel.mjs <run_id> [输出目录]
// 需要环境变量 GH_TOKEN，或读取 %TEMP%\gh_tok.txt。

import fs from 'node:fs';
import path from 'node:path';
import os from 'node:os';
import crypto from 'node:crypto';
import { pipeline } from 'node:stream/promises';
import { Readable } from 'node:stream';

const REPO = 'a776058959/codex-mp';
const runId = process.argv[2];
const outDir = process.argv[3] || path.join(os.tmpdir(), 'codex-kernel');

if (!runId) {
  console.error('用法: node fetch-kernel.mjs <run_id> [输出目录]');
  process.exit(1);
}

function readToken() {
  if (process.env.GH_TOKEN) return process.env.GH_TOKEN.trim();
  const p = path.join(os.tmpdir(), 'gh_tok.txt');
  if (fs.existsSync(p)) return fs.readFileSync(p, 'utf8').trim();
  throw new Error('找不到 token：设 GH_TOKEN 或写 %TEMP%\\gh_tok.txt');
}

const token = readToken();
const H = {
  'user-agent': 'codex-mp-fetch',
  authorization: `Bearer ${token}`,
  accept: 'application/vnd.github+json',
};

async function api(url) {
  const r = await fetch(url, { headers: H });
  if (!r.ok) throw new Error(`${url} -> ${r.status} ${r.statusText}`);
  return r.json();
}

async function main() {
  console.log(`仓库 ${REPO}  run ${runId}`);

  const run = await api(`https://api.github.com/repos/${REPO}/actions/runs/${runId}`);
  console.log(`  运行状态: ${run.status}/${run.conclusion || '-'}`);
  console.log(`  提交: ${run.head_sha.slice(0, 7)}`);
  if (run.status !== 'completed' || run.conclusion !== 'success') {
    console.error('  编译未成功，不下载');
    process.exit(2);
  }

  const arts = await api(`https://api.github.com/repos/${REPO}/actions/runs/${runId}/artifacts`);
  if (!arts.total_count) {
    console.error('  这次运行没有产物');
    process.exit(3);
  }

  fs.mkdirSync(outDir, { recursive: true });
  for (const a of arts.artifacts) {
    if (a.expired) {
      console.warn(`  跳过已过期产物 ${a.name}`);
      continue;
    }
    const zipPath = path.join(outDir, `${a.name}.zip`);
    console.log(`  下载 ${a.name} (${(a.size_in_bytes / 1048576).toFixed(1)} MB)`);

    const r = await fetch(a.archive_download_url, {
      headers: H,
      redirect: 'follow',
    });
    if (!r.ok) throw new Error(`下载失败 ${r.status}`);
    await pipeline(Readable.fromWeb(r.body), fs.createWriteStream(zipPath));

    const buf = fs.readFileSync(zipPath);
    const sha = crypto.createHash('sha256').update(buf).digest('hex');
    console.log(`    保存 ${zipPath}`);
    console.log(`    大小 ${buf.length} 字节  sha256 ${sha.slice(0, 24)}`);
  }
  console.log('\n下一步：解压 zip，取出 codex.exe，与现装内核比对大小。');
}

main().catch((e) => {
  console.error('失败:', e.message);
  process.exit(1);
});
