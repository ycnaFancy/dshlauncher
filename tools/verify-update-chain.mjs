#!/usr/bin/env node
// 更新链路自检 —— 每次发版跑一次，确认「用户点检查更新」这条路真的通。
//
// 为什么单独一个脚本、而不是在 C# 里加个隐藏开关：
//   1) 要验的东西全在更新链路上（清单可达性 / 规范化 / RSA 验签 / 版本比对 / 包可达性），
//      和界面、启动流程一点关系都没有，塞进 exe 只会让 win32 产物多背一段只用一次的逻辑；
//   2) CI 的 runner 上本来就有 node（mem-guard.mjs 的语法检查已经在用它），零新增依赖；
//   3) 本地和 CI 跑的是同一份代码，结论可以互相对照。
//
// 判定口径刻意与客户端一致（src\Updater.cs）：
//   Canonical  = JSON 键按 Ordinal 排序、无空格、非 ASCII 原样、重复键末次定值
//   Verify     = PKCS#1 v1.5 + SHA-256，sig 是 base64，公钥就是 Updater.N_HEX 那一把
//   CompareVer = 逐段数字比较，缺段补 0
// 任何一条不一致就 exit 1，让 CI 红，别让断掉的更新链路跟着 tag 一起发出去。
//
// 用法：
//   node tools/verify-update-chain.mjs
//   node tools/verify-update-chain.mjs --url http://example/updates/dshlauncher.json
//   node tools/verify-update-chain.mjs --expect v5.6.2      # 断言清单版本不低于它（发版自检用）
//   node tools/verify-update-chain.mjs --proxy system      # 默认直连，与客户端 net_proxy=direct 一致
//   node tools/verify-update-chain.mjs --no-fetch          # 只验本地清单文件，不联网
//   node tools/verify-update-chain.mjs --lenient-net       # 网络类失败降为警告（CI 用）
//
// 退出码：0 通过 / 1 校验失败 / 2 网络或参数问题
//
// 为什么要有 --lenient-net：
//   GitHub 的 runner 在境外，更新源是境内自建服务器。跑 CI 的那台机器连不上，
//   不代表用户机器连不上 —— 拿它卡发版是错的判据（实测：本机同一条命令 exit 0，
//   CI 上 exit 1，两边差异只在网络位置）。所以 CI 用宽松档：网络类失败只记警告，
//   仍然判红的只剩「静态可判」的东西 —— 公钥与源码不一致、清单取到了但验签不过、
//   app 字段不匹配、清单不是合法 JSON。发版机（有真实网络）保持严格档。

import crypto from 'node:crypto';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const HERE = path.dirname(fileURLToPath(import.meta.url));
const ROOT = path.resolve(HERE, '..');

// 与 src\Updater.cs 的 N_HEX / E 同一把公钥。换密钥 = 所有老客户端都不认新清单，
// 所以这里不是「抄一份」，而是「对着源码断言一份」：下面 checkPubkeyMatchesSource() 会去读
// src\Updater.cs 逐字符比对，源码换了密钥而这个文件没跟着换，自检当场红。
const N_HEX =
  '91924c8b3bfbd775c4fa5724dc318ffb2083e08aa08888296e3673d7c9244d75' +
  '55b8644f7e4d826e495895f3e83ee56ce1a861a45d2c2139fc154a16a7c77f44' +
  'ecb80b9e5da7f9f6dfd7a6235662b8bf4bac0664a29a35419b1ac83152ae9941' +
  '91e942c36b4e97f7a0e0e5e6fa8d6521a4b762d7e186047e17f320f3cc5ef218' +
  '77f6c5e40d8f4eb67e330e246d04a0edc8b0195aef07d1c6b204bd335e9e046f' +
  'bbc5989bb2d4dbdbd2261f6e2dd6cb6e4cf7292618a93bdc765aed36242ca8b6' +
  '52b9a921afb67c7bc2954ca9b760263e209cca20959588021b49c6d3081e264e' +
  'dfc34529068a9459c442710a873dc95c8b856aebd6f04d4cb82653b93166b471';
const E = 65537;
const UA = 'update-check-selftest/1';
const TIMEOUT_MS = 15000;
const MAX_BYTES = 262144; // 与 Updater.GetText 的 256 KiB 上限一致

const argv = process.argv.slice(2);
function arg(name, def) {
  const i = argv.indexOf('--' + name);
  if (i < 0) return def;
  const v = argv[i + 1];
  return v && !v.startsWith('--') ? v : true;
}
const URL_OVERRIDE = typeof arg('url', '') === 'string' ? arg('url', '') : '';
const APP_ARG = typeof arg('app', '') === 'string' ? arg('app', '') : '';
const EFFECTIVE_APP = APP_ARG || 'dshlauncher';
const EXPECT = typeof arg('expect', '') === 'string' ? arg('expect', '') : '';
const EXPECT_SOFT = typeof arg('expect-soft', '') === 'string' ? arg('expect-soft', '') : '';
const PROXY = arg('proxy', 'direct');
const NO_FETCH = arg('no-fetch', false) === true;
const LENIENT_NET = arg('lenient-net', false) === true;
const FILE_ARG = typeof arg('file', '') === 'string' ? arg('file', '') : '';

let failed = 0;
let warned = 0;
function ok(msg) { console.log('  [ok]   ' + msg); }
function bad(msg) { console.log('  [FAIL] ' + msg); failed++; }
function warn(msg) { console.log('  [warn] ' + msg); warned++; }
function info(msg) { console.log('         ' + msg); }
// 网络类失败：严格档判红，宽松档（CI）只警告 —— 理由见文件头的 --lenient-net 说明。
function netBad(msg) {
  if (LENIENT_NET) warn('[网络] ' + msg + '（--lenient-net：跑 CI 的机器到更新源的连通性问题，不阻断发版）');
  else bad(msg);
}

// ---------- 1. 公钥与源码一致 ----------
function checkPubkeyMatchesSource() {
  const src = path.join(ROOT, 'src', 'Updater.cs');
  if (!fs.existsSync(src)) { warn('src/Updater.cs 不在，跳过公钥同源检查'); return; }
  const text = fs.readFileSync(src, 'utf8');
  const m = text.match(/const string N_HEX =([\s\S]*?);/);
  if (!m) { bad('src/Updater.cs 里找不到 N_HEX'); return; }
  const inSrc = (m[1].match(/"([0-9a-fA-F]+)"/g) || []).map((s) => s.replace(/"/g, '')).join('');
  if (inSrc.toLowerCase() !== N_HEX.toLowerCase()) {
    bad('本脚本的 N_HEX 与 src/Updater.cs 不一致（源码换密钥了？两边要同步）');
    info('源码: ' + inSrc.slice(0, 32) + '… (' + inSrc.length + ' 位)');
    info('脚本: ' + N_HEX.slice(0, 32) + '… (' + N_HEX.length + ' 位)');
    return;
  }
  const em = text.match(/const int E = (\d+);/);
  if (!em || Number(em[1]) !== E) { bad('本脚本的 E 与 src/Updater.cs 不一致'); return; }
  ok('公钥与 src/Updater.cs 一致（RSA-' + (N_HEX.length * 4) + ' / e=' + E + '）');
}

// ---------- 2. 规范化（必须与 Updater.WriteCanonical 逐字节一致）----------
function canonical(v) {
  if (v === null) return 'null';
  if (typeof v === 'boolean') return v ? 'true' : 'false';
  if (typeof v === 'number') return numText(v);
  if (typeof v === 'string') return JSON.stringify(v);
  if (Array.isArray(v)) return '[' + v.map(canonical).join(',') + ']';
  const keys = Object.keys(v).sort(); // JS 默认按 UTF-16 码元排序 = Ordinal
  return '{' + keys.map((k) => JSON.stringify(k) + ':' + canonical(v[k])).join(',') + '}';
}
function numText(n) {
  if (Number.isInteger(n) && Math.abs(n) <= Number.MAX_SAFE_INTEGER) return String(n);
  return String(n);
}

// ---------- 3. 验签 ----------
function verify(manifest) {
  if (!manifest || typeof manifest !== 'object' || Array.isArray(manifest)) return 'manifest 顶层不是对象';
  if (typeof manifest.sig !== 'string' || !manifest.sig) return 'manifest 没有 sig';
  let sig;
  try { sig = Buffer.from(manifest.sig, 'base64'); } catch { return 'sig 不是合法 base64'; }
  const k = N_HEX.length / 2;
  if (sig.length !== k) return 'sig 长度 ' + sig.length + ' ≠ ' + k;
  const payload = {};
  for (const key of Object.keys(manifest)) if (key !== 'sig') payload[key] = manifest[key];
  const digest = crypto.createHash('sha256').update(Buffer.from(canonical(payload), 'utf8')).digest();
  const prefix = Buffer.from('3031300d060960864801650304020105000420', 'hex');
  const pad = k - 3 - prefix.length - digest.length;
  if (pad < 8) return 'padding 空间不足（' + pad + '）';
  const want = Buffer.concat([Buffer.from([0x00, 0x01]), Buffer.alloc(pad, 0xff), Buffer.from([0x00]), prefix, digest]);
  const n = BigInt('0x' + N_HEX);
  const m = modPow(BigInt('0x' + sig.toString('hex')), BigInt(E), n);
  const got = Buffer.from(m.toString(16).padStart(k * 2, '0'), 'hex');
  if (got.length !== want.length) return '模幂结果长度不对';
  if (!got.equals(want)) return 'PKCS#1 v1.5 结构不匹配（清单被改过，或签名用的不是这把钥匙）';
  return null;
}
function modPow(base, exp, mod) {
  let r = 1n, b = base % mod, e = exp;
  while (e > 0n) { if (e & 1n) r = (r * b) % mod; b = (b * b) % mod; e >>= 1n; }
  return r;
}

// ---------- 4. 版本比对（与 Updater.CompareVersion 一致）----------
function vtuple(v) {
  let s = String(v || '').trim().toLowerCase().replace(/^v/, '');
  const dash = s.indexOf('-');
  if (dash >= 0) s = s.slice(0, dash);
  const parts = s.split(/[. \t]+/).filter(Boolean).map((p) => {
    const m = p.match(/^\d+/);
    return m ? m[0] : '0';
  });
  while (parts.length < 3) parts.push('0');
  return parts.slice(0, 4);
}
function compareVersion(a, b) {
  const x = vtuple(a), y = vtuple(b);
  const len = Math.max(x.length, y.length);
  for (let i = 0; i < len; i++) {
    const hx = x[i] || '0', hy = y[i] || '0';
    if (hx.length !== hy.length) return hx.length < hy.length ? -1 : 1;
    if (hx !== hy) return hx < hy ? -1 : 1;
  }
  return 0;
}

// ---------- 5. 取清单 ----------
async function fetchText(url) {
  const ctl = new AbortController();
  const timer = setTimeout(() => ctl.abort(), TIMEOUT_MS);
  try {
    const res = await fetch(url, {
      signal: ctl.signal,
      redirect: 'follow',
      headers: { 'user-agent': UA, accept: 'application/json', 'cache-control': 'no-cache' },
    });
    if (!res.ok) throw new Error('HTTP ' + res.status);
    const buf = Buffer.from(await res.arrayBuffer());
    if (buf.length > MAX_BYTES) throw new Error('响应超过 ' + MAX_BYTES + ' 字节');
    return buf.toString('utf8');
  } finally { clearTimeout(timer); }
}

// 与 Updater.AltUrls 同一套：sslip.io / nip.io 可以按命名规则还原成 IP 直连
function altUrls(url) {
  const list = [url];
  try {
    const u = new URL(url);
    const dot = u.hostname.indexOf('.');
    if (dot <= 0) return list;
    const head = u.hostname.slice(0, dot);
    const tail = u.hostname.slice(dot + 1).toLowerCase();
    if (tail !== 'sslip.io' && tail !== 'nip.io') return list;
    const octets = head.split('-');
    if (octets.length !== 4 || !octets.every((o) => /^\d{1,3}$/.test(o) && Number(o) <= 255)) return list;
    const ip = octets.join('.');
    if (ip === u.hostname) return list;
    const alt = new URL(url);
    alt.hostname = ip;
    const t = alt.toString();
    if (!list.includes(t)) list.push(t);
  } catch { }
  return list;
}

function defaultManifestUrl() {
  if (URL_OVERRIDE) return URL_OVERRIDE;
  // 编译期 UpdateBase 不在仓库里（BuildConfig.local.cs 被 ignore），所以默认读本机那份，
  // 读不到就退环境变量，都没有就报错让调用方显式给 --url。
  const local = path.join(ROOT, 'src', 'BuildConfig.local.cs');
  let base = '';
  if (fs.existsSync(local)) {
    const m = fs.readFileSync(local, 'utf8').match(/UpdateBase\s*=\s*"([^"]*)"/);
    if (m) base = m[1].trim();
  }
  if (!base) base = (process.env.DSH_UPDATE_BASE || '').trim();
  if (!base || /NOT_SET/i.test(base)) return '';
  return base.replace(/\/+$/, '') + '/updates/' + EFFECTIVE_APP + '.json';
}

// ---------- main ----------
console.log('=== 更新链路自检（app=' + EFFECTIVE_APP + '）===');
checkPubkeyMatchesSource();

let raw = null;
let usedUrl = '';
if (FILE_ARG) {
  const p = path.resolve(process.cwd(), FILE_ARG);
  raw = fs.readFileSync(p, 'utf8');
  usedUrl = p;
  ok('读取本地清单 ' + p);
} else if (NO_FETCH) {
  console.log('  [skip] --no-fetch，不联网');
} else {
  const base = defaultManifestUrl();
  if (!base) { console.log('  [FAIL] 没有可用清单地址：给 --url，或配 src/BuildConfig.local.cs / DSH_UPDATE_BASE'); process.exit(2); }
  const cands = altUrls(base);
  console.log('  清单地址候选 ' + cands.length + ' 个，代理策略 ' + PROXY);
  if (PROXY === 'system') console.log('  [warn] 自检按系统代理跑；客户端默认 net_proxy=direct，两边结论可能不同');
  let last = null;
  for (const cand of cands) {
    try {
      const t0 = Date.now();
      raw = await fetchText(cand);
      usedUrl = cand;
      ok('取到清单 ' + cand + '（' + raw.length + ' 字节，' + (Date.now() - t0) + 'ms）');
      last = null;
      break;
    } catch (e) {
      last = e;
      warn('地址不可用 ' + cand + '：' + (e && e.message ? e.message : e));
    }
  }
  if (raw === null) {
    // 严格档：exit 2（网络问题）；宽松档：记警告，后面不再谈验签，退出码仍为 0。
    const why = (last && last.message) ? last.message : '未知';
    if (LENIENT_NET) {
      warn('[网络] 所有候选地址都取不到清单：' + why + '（--lenient-net：不阻断发版，请在本机跑一遍严格档确认链路）');
    } else {
      bad('所有候选地址都取不到清单：' + why);
      process.exit(2);
    }
  }
  if (cands.length > 1 && usedUrl !== cands[0]) info('首个候选失败，备用地址生效 —— 说明 DNS 那条路现在不通');
}

if (raw !== null) {
  let manifest;
  try { manifest = JSON.parse(raw); } catch (e) { bad('清单不是合法 JSON：' + e.message); process.exit(1); }

  const err = verify(manifest);
  if (err) bad('验签失败：' + err); else ok('验签通过（PKCS#1 v1.5 + SHA-256）');

  if (manifest.app !== EFFECTIVE_APP) bad('清单 app=' + manifest.app + '，期望 ' + EFFECTIVE_APP); else ok('清单 app 字段匹配');

  const ver = String(manifest.version || '0');
  ok('清单版本 ' + ver + '（size=' + manifest.size + '，published=' + (manifest.published || '?') + '）');
  info('url: ' + (manifest.url || '(空)'));

  if (EXPECT) {
    const c = compareVersion(ver, EXPECT);
    if (c < 0) bad('清单版本 ' + ver + ' 低于期望 ' + EXPECT + ' —— 发版后没更新清单？');
    else ok('清单版本不低于期望 ' + EXPECT);
  }
  // CI 用软断言：清单由人工 publish.py 更新，滞后是常态，不该因此卡住 release；
  // 但必须让它出现在日志和 step summary 里，否则「发版了却没人能更新到」会静默很久。
  if (EXPECT_SOFT) {
    const c = compareVersion(ver, EXPECT_SOFT);
    if (c < 0) warn('清单版本 ' + ver + ' 低于本次构建 ' + EXPECT_SOFT + ' —— 记得跑 _tools/publish.py 把新包推上去');
    else ok('清单版本不低于本次构建 ' + EXPECT_SOFT);
  }

  // 包本身也要能下到，否则用户看到「发现新版本」然后下载失败
  if (!NO_FETCH && manifest.url) {
    try {
      const head = await fetch(manifest.url, { method: 'HEAD', redirect: 'follow', headers: { 'user-agent': UA } });
      if (head.ok) {
        const len = Number(head.headers.get('content-length') || 0);
        ok('安装包可达 HTTP ' + head.status + (len ? '，' + len + ' 字节' : ''));
        if (len && manifest.size && len !== manifest.size) warn('包大小 ' + len + ' 与清单 size ' + manifest.size + ' 不一致');
      } else if (head.status === 404 || head.status === 410) {
        // 清单指向一个不存在的包：服务器明确回答了，这是真的断，宽松档也判红。
        bad('安装包不可达 HTTP ' + head.status + '：' + manifest.url);
      } else {
        netBad('安装包请求返回 HTTP ' + head.status + '：' + manifest.url);
      }
    } catch (e) {
      netBad('安装包请求失败：' + (e && e.message ? e.message : e));
    }
  }
}

console.log('=== 结论：' + (failed === 0 ? '通过' : failed + ' 项失败') + (warned ? '，' + warned + ' 项警告' : '') + ' ===');
process.exit(failed === 0 ? 0 : 1);
