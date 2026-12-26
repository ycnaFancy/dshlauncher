#!/usr/bin/env node
// 启动加速正式补丁生成器（沙箱验收批次：main buildSpeed + 前端 C1/C2 = C12）
//
// 落点：dshlauncher 的 Takeover 会把 resources\app\ 里改过的文件合并进单个 app.asar，
// 并在合并时重算 4MB 分块 SHA256 integrity（见 src/AsarArchive.cs）。因此正式补丁就是
// 把「用官方原版作为输入、精确锚点生成」的两份文件原子写进 resources\app\ 对应位置，
// 由启动器合入归档；本工具不直接改运行中的 app.asar，也不碰任何其它文件。
//
// 用法（在 dshlauncher-git 目录下）：
//   node tools/speed-patch.mjs --app-dir "D:\Agent\DeepSeek Harness\resources\app" --check
//   加 --apply 才写盘；--revert 回滚到首次应用前的原文件；--json 机器可读输出。
//   源：默认取 appDir 当前文件（必须命中官方原版 sha256 白名单）；也可 --asar 指向含官方原版的归档。
//   注意：不要想当然把 resources\app.asar.launcher-base 当源——真机上它的 lib/main.js 是另一版
//   （size=1050174），与当前 resources\app 的官方原版（size=1053646）不同，工具会按校验拒绝。
//
// 安全约束：
//   * 只接受校验过的官方原版（sha256 白名单，对应 DSH 0.3.0-rc.4 的 main.js 与 index-DhwETCdw.js）；
//   * 每个锚点必须恰好命中 1 次，否则抛错、一个字节都不写；
//   * 生成结果必须与沙箱验收通过的 golden sha256 完全一致（不是“差不多”）；
//   * 写盘走 同目录临时文件 -> fsync -> rename 原子替换；中途失败自动按备份回滚；
//   * 重复执行幂等（已是目标内容则跳过）；目标内容既非原版也非目标版时拒绝覆盖。
import fs from 'node:fs';
import path from 'node:path';
import crypto from 'node:crypto';
import { fileURLToPath } from 'node:url';

const REL_MAIN = 'lib/main.js';
const REL_FE = 'dsh/node_modules/@deepseek-ai/dsh-web-frontend/dist/assets/index-DhwETCdw.js';

// 官方原版（从官方未改 asar 读出后计算）
const ORIG = {
  [REL_MAIN]: { size: 1053646, sha256: '9746394a8df6937d14f2339774d271399bf7089b6927cbb93b801ba3d250375e' },
  [REL_FE]: { size: 459556, sha256: 'fa5e7c3de1ce21db37cc95ab88214e12127ddd3f1a25dec898c1fa81a58df504' },
};
// 沙箱验收通过（v-C12 / out-acc-C12-1）的 golden 输出
const PATCHED = {
  [REL_MAIN]: { size: 1054039, sha256: '59bfb6b3d5246e4c7f1d350073c2ad08b1ff64f4dba9177b6fe8ef70894b72b0' },
  [REL_FE]: { size: 459783, sha256: 'e104763dc39c50a7ea3ffe49a631ee6453bfe96abe2663c373150291be4c8164' },
};
const MANIFEST_NAME = '.speed-patch.json';

const sha256 = (buf) => crypto.createHash('sha256').update(buf).digest('hex');

function replaceOnce(s, from, to, label) {
  const n = s.split(from).length - 1;
  if (n !== 1) throw new Error(`锚点 [${label}] 匹配 ${n} 次（要求恰为 1），当前 DSH 版本未适配；未写任何文件`);
  return s.replace(from, to);
}

// ---- main.js：与 .tmp/aspeed/gen-speed.mjs 的 buildSpeed({}) 等价 ----
export function buildSpeedMain(orig) {
  let main = `try { process.getBuiltinModule('node:module').enableCompileCache(process.getBuiltinModule('node:path').join(process.env.APPDATA || process.cwd(), 'dsh-launcher-v8cache', 'main')); } catch {}\n` + orig;
  main = replaceOnce(main,
    `environment: {\n\t\t\t\t...hostEnvironment,\n\t\t\t\tDSH_CLIENT_VERSION: desktopClientVersion()`,
    `environment: {\n\t\t\t\t...hostEnvironment,\n\t\t\t\tNODE_COMPILE_CACHE: join(app.getPath("userData"), "v8-compile-cache-host"),\n\t\t\t\tDSH_CLIENT_VERSION: desktopClientVersion()`,
    'host NODE_COMPILE_CACHE');
  main = replaceOnce(main,
    'const createMainWindow = () => {\n\t\tconst window = createWindow(appPreload, false, true);',
    'const createMainWindow = () => {\n\t\tconst window = createWindow(appPreload, true, true);',
    'createMainWindow show=true');
  main = replaceOnce(main,
    `\tconst enterWorkspace = async ({ activate = true } = {}) => {\n\t\tif (quitting) return;\n\t\tconst window = mainWindow ?? createMainWindow();\n\t\tawait navigateMain(applicationUrl);`,
    `\tconst enterWorkspace = async ({ activate = true } = {}) => {\n\t\tif (quitting) return;\n\t\tconst window = mainWindow ?? createMainWindow();\n\t\tif (window.webContents.getURL() !== applicationUrl) await navigateMain(applicationUrl);`,
    'enterWorkspace skipDoubleNav');
  main = replaceOnce(main,
    `\tconst reconcileBackend = () => {\n\t\tstartup ??= (async () => {\n\t\t\tawait navigateMain(applicationUrl);\n\t\t\tawait backend.start(async () => {`,
    `\tconst reconcileBackend = () => {\n\t\tstartup ??= (async () => {\n\t\t\tnavigateMain(applicationUrl).catch(() => {});\n\t\t\tawait backend.start(async () => {`,
    'reconcileBackend parallel navigate');
  main = replaceOnce(main,
    `\tif (PLUGIN_BUNDLE_PATH.test(source.pathname)) outgoing.set("cache-control", "no-store");`,
    `\tif (PLUGIN_BUNDLE_PATH.test(source.pathname) && !outgoing.get("cache-control")) outgoing.set("cache-control", "public, max-age=31536000, immutable");`,
    'PLUGIN_BUNDLE_PATH cache-control');
  return main;
}

// ---- 前端 bundle：C1（immediate 预取） + C2（等待 plugin fiber active 再枚举模块） ----
export const ANCHOR_C1 = 'await Promise.all(this.manifest.plugins.filter(t=>t.immediately).map(t=>e.prefetch(t.id).catch(r=>{})))';
export const ANCHOR_C2 = 'await n.await(),await Hk(t,e.modules)}async function Hk(e,t,r=o=>{console.warn(o)})';
const REPL_C2 = 'await (async()=>{const q0=qk,w0=Date.now();while(Date.now()-w0<3000){let ok=true;for(const c of n.entries()){if(!q0.has(c.options.name))continue;if(c.fiber===void 0||Bg[c.fiber.state]!=="active"){ok=false;break}}if(ok)break;await new Promise(z=>setTimeout(z,40))}})(),await Hk(t,e.modules)}async function Hk(e,t,r=o=>{console.warn(o)})';

export function buildFrontend(orig) {
  let fe = replaceOnce(orig, ANCHOR_C1,
    'await Promise.all(this.manifest.plugins.map(t=>e.prefetch(t.id).catch(r=>{})))', 'C1 prefetchImmediateTier');
  fe = replaceOnce(fe, ANCHOR_C2, REPL_C2, 'C2 Xk tail wait');
  return fe;
}

// ---- 最小 asar 读取（只读，无第三方依赖） ----
export function readAsarEntry(asarPath, rel) {
  const fd = fs.openSync(asarPath, 'r');
  try {
    const pre = Buffer.alloc(8);
    if (fs.readSync(fd, pre, 0, 8, 0) !== 8) throw new Error('不是有效的 asar：文件头不足 8 字节');
    const hs = pre.readUInt32LE(4);
    const hb = Buffer.alloc(hs);
    fs.readSync(fd, hb, 0, hs, 8);
    const strLen = hb.readUInt32LE(4);
    const header = JSON.parse(hb.subarray(8, 8 + strLen).toString('utf8'));
    const dataOffset = 8 + hs;
    let cur = header;
    for (const part of rel.split('/')) {
      if (!cur || !cur.files || !cur.files[part]) throw new Error('asar 中缺少条目：' + rel);
      cur = cur.files[part];
    }
    if (cur.unpacked || typeof cur.size !== 'number' || cur.size < 0) throw new Error('条目不可按内联方式读取：' + rel);
    const out = Buffer.alloc(cur.size);
    let got = 0;
    while (got < cur.size) {
      const n = fs.readSync(fd, out, got, cur.size - got, dataOffset + Number(cur.offset) + got);
      if (!n) throw new Error('asar 条目读取提前结束：' + rel);
      got += n;
    }
    return out;
  } finally { fs.closeSync(fd); }
}

function assertGolden(rel, text, stage) {
  const buf = Buffer.from(text, 'utf8');
  const want = PATCHED[rel];
  if (buf.length !== want.size || sha256(buf) !== want.sha256)
    throw new Error(`${stage} 输出与验收 golden 不一致 (${rel}, size=${buf.length}, sha=${sha256(buf).slice(0, 16)})；中止`);
  return buf;
}

/** 生成两份目标内容（Buffer），任何不匹配直接抛错。
 *  src = { asarPath }：从官方未改归档取原版；src = { appDir }：从 appDir 当前文件取（同样必须命中官方原版 sha256）。 */
export function buildTargets(src) {
  const out = {};
  for (const rel of [REL_MAIN, REL_FE]) {
    const orig = src.asarPath ? readAsarEntry(src.asarPath, rel) : (() => {
      const p = path.join(src.appDir, ...rel.split('/'));
      if (!fs.existsSync(p)) throw new Error('缺少源文件：' + p);
      let cur = fs.readFileSync(p);
      // 幂等重跑：当前已是验收 golden 时，用首次应用留下的原版备份来重新校验/生成
      if (sha256(cur) === PATCHED[rel].sha256) {
        const bak = p + '.speed-patch.orig';
        if (!fs.existsSync(bak)) throw new Error('已是补丁版但缺少原版备份，无法校验：' + bak);
        cur = fs.readFileSync(bak);
      }
      return cur;
    })();
    if (orig.length !== ORIG[rel].size || sha256(orig) !== ORIG[rel].sha256)
      throw new Error(`源里的 ${rel} 不是受支持的官方原版（size=${orig.length}, sha=${sha256(orig).slice(0, 16)}）；拒绝在其上套补丁`);
    const text = rel === REL_MAIN ? buildSpeedMain(orig.toString('utf8')) : buildFrontend(orig.toString('utf8'));
    out[rel] = { orig, buf: assertGolden(rel, text, rel), origSha: ORIG[rel].sha256 };
  }
  return out;
}

function atomicWrite(target, buf) {
  const tmp = target + '.speed-tmp-' + process.pid;
  const fd = fs.openSync(tmp, 'w');
  try {
    let pos = 0;
    while (pos < buf.length) pos += fs.writeSync(fd, buf, pos, buf.length - pos);
    fs.fsyncSync(fd);
  } finally { fs.closeSync(fd); }
  fs.renameSync(tmp, target);
}

export function apply({ appDir, asarPath, apply = false }) {
  const targets = buildTargets(asarPath ? { asarPath } : { appDir });
  const manifestPath = path.join(path.dirname(appDir), MANIFEST_NAME);
  const plan = [];
  for (const rel of Object.keys(targets)) {
    const dst = path.join(appDir, ...rel.split('/'));
    const t = targets[rel];
    if (!fs.existsSync(dst)) plan.push({ rel, dst, state: 'absent' });
    else {
      const cur = fs.readFileSync(dst);
      const h = sha256(cur);
      plan.push({ rel, dst, state: h === PATCHED[rel].sha256 ? 'already-patched' : (h === t.origSha ? 'original' : 'unexpected'), sha256: h });
    }
  }
  const bad = plan.find((p) => p.state === 'unexpected' || p.state === 'absent');
  if (bad) throw new Error(`目标文件状态异常（${bad.state}）：${bad.dst}；不做任何写入`);

  const res = { ok: true, dryRun: !apply, appDir, asarPath: asarPath || '(当前 appDir 原文件)', manifestPath, files: plan.map((p) => ({ rel: p.rel, state: p.state, sha256: PATCHED[p.rel].sha256, size: PATCHED[p.rel].size })) };
  if (!apply) return res;

  // 备份（仅首次，原版状态才备份），所有写入前的准备做完再动盘
  const backups = [];
  for (const p of plan) {
    if (p.state !== 'original') continue;
    const bak = p.dst + '.speed-patch.orig';
    if (!fs.existsSync(bak)) fs.copyFileSync(p.dst, bak);
    if (sha256(fs.readFileSync(bak)) !== ORIG[p.rel].sha256) throw new Error('备份文件校验失败：' + bak);
    backups.push({ rel: p.rel, bak });
  }
  const written = [];
  try {
    for (const rel of Object.keys(targets)) {
      const p = plan.find((x) => x.rel === rel);
      if (p.state !== 'original') continue;
      atomicWrite(p.dst, targets[rel].buf);
      written.push(rel);
      const back = fs.readFileSync(p.dst);
      if (sha256(back) !== PATCHED[rel].sha256 || back.length !== PATCHED[rel].size) throw new Error('写后回读校验失败：' + p.dst);
    }
  } catch (e) {
    for (const rel of written) {
      const b = backups.find((x) => x.rel === rel);
      try { if (b) atomicWrite(path.join(appDir, ...rel.split('/')), fs.readFileSync(b.bak)); } catch {}
    }
    throw e;
  }
  const manifest = {
    name: 'dsh-startup-speed', schema: 1, variant: 'C12-main-buildSpeed+fe-C1C2',
    appliedAt: new Date().toISOString(), sourceAsar: asarPath ? path.basename(asarPath) : '(appDir originals)',
    files: Object.fromEntries(Object.keys(targets).map((rel) => [rel, { origSha256: ORIG[rel].sha256, patchedSha256: PATCHED[rel].sha256, size: PATCHED[rel].size }])),
    note: '由 dshlauncher Takeover 合并 resources\\app 进 app.asar 时重算分块 integrity；回滚用 node tools/speed-patch.mjs --revert',
  };
  atomicWrite(manifestPath, Buffer.from(JSON.stringify(manifest, null, 2) + '\n', 'utf8'));
  return { ...res, written };
}

export function revert({ appDir }) {
  const manifestPath = path.join(path.dirname(appDir), MANIFEST_NAME);
  const out = [];
  for (const rel of [REL_MAIN, REL_FE]) {
    const dst = path.join(appDir, ...rel.split('/'));
    const bak = dst + '.speed-patch.orig';
    if (!fs.existsSync(bak)) { out.push({ rel, action: 'no-backup' }); continue; }
    const orig = fs.readFileSync(bak);
    if (sha256(orig) !== ORIG[rel].sha256) throw new Error('备份不是受支持的官方原版，拒绝回滚：' + bak);
    atomicWrite(dst, orig);
    fs.rmSync(bak);
    out.push({ rel, action: 'restored', sha256: ORIG[rel].sha256 });
  }
  fs.rmSync(manifestPath, { force: true });
  return { ok: true, reverted: out };
}

function parseArgs(argv) {
  const a = { apply: false, revert: false, check: false, json: false };
  for (let i = 0; i < argv.length; i++) {
    const k = argv[i];
    if (k === '--apply') a.apply = true;
    else if (k === '--revert') a.revert = true;
    else if (k === '--check') a.check = true;
    else if (k === '--json') a.json = true;
    else if (k === '--app-dir') a.appDir = argv[++i];
    else if (k === '--asar') a.asarPath = argv[++i];
    else throw new Error('未知参数：' + k);
  }
  if (!a.appDir) throw new Error('缺少 --app-dir（resources\\app 目录）');
  // --asar 省略时：以 appDir 里当前文件为源（仍强制命中官方原版 sha256 白名单）
  return a;
}

function main() {
  const a = parseArgs(process.argv.slice(2));
  if (a.check && !a.revert) {
    // 只做状态核对：原版或已打补丁的目标文件本身即可作为判定依据；其它状态才需要再验证源
    const targets = buildTargets(a.asarPath ? { asarPath: a.asarPath } : { appDir: a.appDir });
    const files = Object.keys(targets).map((rel) => {
      const dst = path.join(a.appDir, ...rel.split('/'));
      const exists = fs.existsSync(dst);
      const h = exists ? sha256(fs.readFileSync(dst)) : null;
      return { rel, state: !exists ? 'absent' : h === PATCHED[rel].sha256 ? 'patched' : h === ORIG[rel].sha256 ? 'original' : 'unexpected', sha256: h };
    });
    const ok = files.every((f) => f.state === 'patched');
    const r = { ok, check: true, files };
    console.log(a.json ? JSON.stringify(r) : '[speed-patch] check ' + (ok ? 'PATCHED' : 'NOT-APPLIED') + '\n' + files.map((f) => `  ${f.state.padEnd(10)} ${f.rel} ${f.sha256 ? f.sha256.slice(0, 16) : '-'}`).join('\n'));
    process.exitCode = ok ? 0 : 2;
    return;
  }
  const r = a.revert ? revert(a) : apply(a);
  const lines = a.revert ? r.reverted.map((f) => `  ${f.action.padEnd(15)} ${f.rel}`) : r.files.map((f) => `  ${f.state.padEnd(15)} ${f.rel}`);
  console.log(a.json ? JSON.stringify(r) : '[speed-patch] ' + (a.revert ? 'reverted' : r.dryRun ? 'DRY-RUN (加 --apply 才写盘)' : 'APPLIED') + '\n' + lines.join('\n'));
}

if (process.argv[1] && path.resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  try { main(); } catch (e) { console.error('[speed-patch] FAILED: ' + e.message); process.exitCode = 1; }
}
