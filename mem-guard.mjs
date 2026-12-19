// GUARD_SCRIPT_VERSION = 2026-12-19-flowfix
// mem-guard.mjs - Electron desktop renderer memory reclaimer
// Usage:
//   node mem-guard.mjs --cdp 9439 [--interval 90] [--once] [--log <file>]
//   node mem-guard.mjs --supervise [--interval 90]      # find the app CDP port automatically
//
// Why this exists (measured 2026-11-28 on this machine):
//   renderer PID 9180 held 1665.6 MB private while its live JS heap was ~180 MB.
//   One Memory.simulatePressureNotification{critical} + HeapProfiler.collectGarbage
//   took it to 1122.7 MB (-542.9) and it did NOT climb back over the next 30 s.
//   So the ballast is NOT a strong-reference JS leak: it is Blink/PartitionAlloc/
//   Skia pages that Chromium only returns to the OS when someone asks. Nothing in
//   the host app ever requests, so the process ratchets upward while it stays open.
import fs from 'node:fs';
import path from 'node:path';
import net from 'node:net';
import { fileURLToPath } from 'node:url';

function argOf(name, dflt) {
  const i = process.argv.indexOf('--' + name);
  if (i >= 0 && i + 1 < process.argv.length) return process.argv[i + 1];
  const pref = '--' + name + '=';
  const hit = process.argv.find((a) => a.startsWith(pref));
  return hit ? hit.slice(pref.length) : dflt;
}
const CDP = Number(argOf('cdp', '0'));
// Explicit port. Preferred over --cdp for supervise mode: the launcher already knows
// which port it passed to the app, so there is no reason to probe anything.
const PORT = Math.max(0, Number(argOf('port', '0')) || 0);
// Probing a port range is opt-in. Default behaviour is "use the port you were given".
const ALLOW_SCAN = process.argv.includes('--scan');
const INTERVAL = Math.max(20, Number(argOf('interval', '90'))) * 1000;
const ONCE = process.argv.includes('--once');
const SUPERVISE = process.argv.includes('--supervise');
// 2026-12-13: the launcher may correct the debugging port AFTER this guard is started
// (it reads DevToolsActivePort from its profile dir when the launch argument looks wrong).
// Without the profile this guard could only ever watch the port it was born with,
// log "no app renderer" every 90s and self-exit after 30min having reclaimed nothing.
const PROFILE = argOf('profile', '');
const MAX_MISSES = Math.max(1, Number(argOf('max-misses', '10')));
// 2026-11-29: browser-level Page.reload is DISABLED by default. It was added as a
// "self-heal" for a wedged renderer, but the observed effect was the opposite:
// every reload immediately produced `Desktop renderer exited: crashed`
// (22:53:37 and 23:17:22, both within one second of the reload request).
// Enable only with --auto-revive=true if you explicitly want that behaviour.
const AUTO_REVIVE = argOf('auto-revive', 'false') === 'true';
// 2026-11-29: a genuinely wedged renderer main thread shows up as a CDP TIMEOUT
// (Runtime.enable / Runtime.evaluate) - the browser answers, the renderer does not.
// This is different from a transient "Cannot find default execution context" and
// must not be handled by Page.reload: reload was measured to crash the renderer
// within one second (22:53:37, 23:17:22). Instead ask the BROWSER process to close
// the app target; the host then rebuilds the page. Default ON because a
// wedged renderer cannot be recovered any other way without a manual restart.
const HANG_RECOVER = argOf('hang-recover', 'true') === 'true';
const HANG_RECOVER_COOLDOWN = Math.max(30, Number(argOf('hang-recover-cooldown', '300'))) * 1000;
// Growth gate: a full GC + critical pressure on an already-flat heap buys nothing
// and throws away re-rastered fonts/images, so a no-op round must stay a no-op.
// Measured 2026-11-28: two back-to-back passes went 210.2->179.1 then 171.4->171.1.
// NOTE: the JS heap is NOT where the ballast lives (priv 1323.7 MB at a flat 186 MB
// heap). MIN_GROWTH alone would therefore let the process grow for GBs while every
// round looks flat; FORCE_EVERY is the real driver and is deliberately short.
const MIN_GROWTH = Math.max(0, Number(argOf('min-growth', '30'))) * 1024 * 1024;
const FORCE_EVERY = Math.max(0, Number(argOf('force-every', '3'))) * 60000;
// 2026-12-18: flow flattening forces [data-conversation-scroll] to overflow-y:hidden,
// which kills native wheel/touchpad/touch/scrollbar scrolling. Keep it opt-in only.
const FLOW_FLATTEN = process.argv.includes('--flow-flatten');
// 2026-12-08: URL.pathname 不解码，中文路径会被原样写成 %E8%87%AA... 的真实目录。
// fileURLToPath resolves this to the launcher install directory.
const SELF_DIR = path.dirname(fileURLToPath(import.meta.url));
const LOG = argOf('log', path.join(SELF_DIR, 'logs', 'mem-guard.log'));
const LOCK = argOf('lock', path.join(path.dirname(LOG), 'mem-guard-' + (SUPERVISE ? 'auto' : CDP) + '.lock'));

// 2026-12-13: the renderer target URL was dsh-app://app/ on the build measured here
// (v5.6.1 host), while this guard only matched app-shell://. Every round therefore
// bailed out at "no app-shell page target" and the reclaimer never ran once.
// Match both schemes; the older one stays because earlier host builds used it.
const APP_URL = /^(dsh-app|app-shell):/;
// A second guard on the same renderer would double-GC it every tick. Whoever holds
// the lock wins; a stale lock (dead or recycled pid) is taken over.
function pidAlive(pid) {
  if (!pid) return false;
  try { process.kill(pid, 0); return true; } catch (e) { return e.code === 'EPERM'; }
}
function readLock() {
  try {
    const parts = String(fs.readFileSync(LOCK, 'utf8')).trim().split(/\s+/);
    return { pid: Number(parts[0]) || 0, tag: parts[1] || '' };
  } catch { return { pid: 0, tag: '' }; }
}
const MY_TAG = SUPERVISE ? 'auto' : String(CDP);
function takeLock() {
  const prev = readLock();
  if (prev.pid && prev.pid !== process.pid && prev.tag === MY_TAG && pidAlive(prev.pid)) {
    log('another guard alive pid=' + prev.pid + ' tag=' + prev.tag + ', exiting');
    return false;
  }
  try { fs.mkdirSync(path.dirname(LOCK), { recursive: true }); fs.writeFileSync(LOCK, process.pid + ' ' + MY_TAG); } catch {}
  return true;
}
// Port the host actually bound, as recorded by the host itself.
function readActivePort() {
  if (!PROFILE) return 0;
  try {
    const first = String(fs.readFileSync(path.join(PROFILE, 'DevToolsActivePort'), 'utf8')).split(/\r?\n/)[0].trim();
    const n = Number(first);
    return Number.isInteger(n) && n > 0 ? n : 0;
  } catch { return 0; }
}

function releaseLock() {
  if (readLock().pid === process.pid) { try { fs.unlinkSync(LOCK); } catch {} }
}

function stamp() { return new Date().toISOString().replace('T', ' ').slice(0, 19); }
function log(line) {
  const s = '[' + stamp() + '] ' + line;
  try { process.stderr.write(s + '\n'); } catch {}
  try { fs.mkdirSync(path.dirname(LOG), { recursive: true }); fs.appendFileSync(LOG, s + '\n'); } catch {}
}

function cdpCall(ws, id, method, params) {
  return new Promise((resolve, reject) => {
    const timer = setTimeout(() => reject(new Error('timeout ' + method)), 20000);
    function onMsg(ev) {
      let msg;
      try { msg = JSON.parse(ev.data); } catch { return; }
      if (msg.id !== id) return;
      clearTimeout(timer);
      ws.removeEventListener('message', onMsg);
      if (msg.error) reject(new Error(method + ': ' + JSON.stringify(msg.error)));
      else resolve(msg.result);
    }
    ws.addEventListener('message', onMsg);
    ws.send(JSON.stringify({ id, method, params: params || {} }));
  });
}

async function listPagesOn(port) {
  const res = await fetch('http://127.0.0.1:' + port + '/json/list', { signal: AbortSignal.timeout(4000) });
  const all = await res.json();
  return all.filter((t) => t.type === 'page' && t.webSocketDebuggerUrl);
}

async function usedHeap(ws, id) {
  const r = await cdpCall(ws, id, 'Runtime.evaluate', {
    expression: 'performance.memory ? performance.memory.usedJSHeapSize : -1',
    returnByValue: true,
  });
  return r && r.result ? r.result.value : -1;
}

// Per-target state: with more than one page target a single global lastHeap would
// compare page B's heap against page A's last reading and mis-gate every round.
const stateByTarget = new Map();
function stateOf(target) {
  const key = target.id || target.webSocketDebuggerUrl;
  let s = stateByTarget.get(key);
  if (!s) { s = { lastHeap: -1, lastReclaimAt: 0, rounds: 0, flowBoot: false }; stateByTarget.set(key, s); }
  return s;
}

// ---------------------------------------------------------------------------
// Flow flattening: the conversation transcript lives inside ONE overflow scroller,
// and Chromium keeps a single composited layer for that scroller tall enough to hold
// the whole transcript. Measured on this machine 2026-11-29:
//   scrollHeight 37561 px, clientHeight 979 => layer-pixel total 91,631,342 px
//   (~350 MB RGBA). Setting overflow-y:hidden on [data-conversation-scroll] drops it
//   to 21,461,437 px (~82 MB) with zero layout shift, and the transcript is still
//   scrollable programmatically (overflow:hidden keeps scrollTop writable).
// The DOM keeps growing (37561 and rising) so a one-shot injection is useless: it is
// re-applied on EVERY round, before the GC gate, so a skipped GC round still heals it.
// PageUp / arrows are dead under overflow:hidden because native key scrolling needs a
// user-scrollable box, so a capture-phase key shim re-implements them.
const FLOW_STYLE_ID = 'app-flow-flatten-style';
const FLOW_EXPR = [
  '(function () {',
  '  var ID = \'' + FLOW_STYLE_ID + '\';',
  '  var CSS = \'[data-conversation-scroll]{overflow-y:hidden !important}\';',
  '  var el = document.getElementById(ID);',
  '  if (!el) { el = document.createElement(\'style\'); el.id = ID; document.head.appendChild(el); }',
  '  if (el.textContent !== CSS) el.textContent = CSS;',
  '  var sc = document.querySelector(\'[data-conversation-scroll]\');',
  '  if (!window.__ygFlowKeys) {',
  '    window.__ygFlowKeys = 1;',
  '    document.addEventListener(\'keydown\', function (e) {',
  '      var t = e.target;',
  '      var tn = t && t.tagName;',
  '      if (tn === \'INPUT\' || tn === \'TEXTAREA\' || (t && t.isContentEditable)) return;',
  '      var box = document.querySelector(\'[data-conversation-scroll]\');',
  '      if (!box) return;',
  '      var h = box.clientHeight, d = 0;',
  '      if (e.key === \'PageDown\') d = h * 0.9;',
  '      else if (e.key === \'PageUp\') d = -h * 0.9;',
  '      else if (e.key === \'ArrowDown\') d = 60;',
  '      else if (e.key === \'ArrowUp\') d = -60;',
  '      else if (e.key === \'End\') d = box.scrollHeight;',
  '      else if (e.key === \'Home\') d = -box.scrollHeight;',
  '      else return;',
  '      var max = box.scrollHeight - h;',
  '      box.scrollTop = Math.max(0, Math.min(max, box.scrollTop + d));',
  '      e.preventDefault();',
  '    }, true);',
  '  }',
  '  return { style: !!el, ov: sc ? getComputedStyle(sc).overflowY : null, sh: sc ? sc.scrollHeight : 0, ch: sc ? sc.clientHeight : 0 };',
  '}())',
].join('');

// Cleanup counterpart used when flattening is disabled. Removes BOTH the old guard's
// style and the dsh-flow-flatten plugin's style, then pins inline overflow-y:auto
// !important so a later plugin re-injection cannot win the cascade. The same source
// is registered as a new-document script, so a DSH reload cannot bring the bug back.
const FLOW_RESTORE_FN = [
  '(function () {',
  '  var ids = [\'' + FLOW_STYLE_ID + '\', \'dsh-flow-flatten-style\'];',
  '  var removed = 0;',
  '  for (var i = 0; i < ids.length; i++) {',
  '    var el = document.getElementById(ids[i]);',
  '    if (el) { if (el.parentNode) el.parentNode.removeChild(el); removed++; }',
  '  }',
  '  var root = document.documentElement;',
  '  var attrs = [\'data-dsh-flow-flatten\', \'data-dsh-flow-flatten-ov\', \'data-dsh-flow-flatten-h\'];',
  '  if (root) for (var j = 0; j < attrs.length; j++) if (root.hasAttribute(attrs[j])) root.removeAttribute(attrs[j]);',
  '  var sc = document.querySelectorAll(\'[data-conversation-scroll]\');',
  '  for (var k = 0; k < sc.length; k++) {',
  '    var box = sc[k];',
  '    if (box.style.getPropertyValue(\'overflow-y\') !== \'auto\' || box.style.getPropertyPriority(\'overflow-y\') !== \'important\')',
  '      box.style.setProperty(\'overflow-y\', \'auto\', \'important\');',
  '  }',
  '  return { removed: removed, count: sc.length };',
  '})',
].join('');
const FLOW_CLEANUP_EXPR = FLOW_RESTORE_FN + '()';
const FLOW_BOOT_EXPR = '(function () { var restore = ' + FLOW_RESTORE_FN +
  '; restore(); setInterval(function () { try { restore(); } catch (e) {} }, 1000); })();';

async function installFlowCss(ws, id) {
  const r = await cdpCall(ws, id, 'Runtime.evaluate', { expression: FLOW_EXPR, returnByValue: true });
  return r && r.result ? r.result.value : null;
}

async function cleanupFlowCss(ws, id) {
  const r = await cdpCall(ws, id, 'Runtime.evaluate', { expression: FLOW_CLEANUP_EXPR, returnByValue: true });
  return r && r.result ? r.result.value : null;
}

// --- renderer self-heal -----------------------------------------------------
// A slot collision killed the renderer once (2026-11-28T17:49:04Z) and left the
// process alive with a wedged main thread: every Runtime.evaluate timed out for
// hours while the guard only logged 'reclaim failed' and did nothing. The page
// target survives that state, so a browser-level Page.reload (which replaces the
// wedged renderer process) is the one recovery that needs no user action.
const RECLAIM_FAIL_LIMIT = Math.max(1, Number(argOf('reclaim-fail-limit', '2')));
// [yg-fix 20261129] Memory.forciblyPurgeJavaScriptMemory destroys the renderer's
// V8 execution context and Chromium does not reliably recreate the default one.
// Evidence: every "flow css ok" was followed ~2s later by
// "Cannot find default execution context", then the page wedged with 840x
// "ResizeObserver loop completed with undelivered notifications" and finally
// crashed at 01:19:39Z. Disabled by default; opt in with --hard-purge=true.
const ENABLE_HARD_PURGE = argOf('hard-purge', 'false') === 'true';
const failCounts = new Map();
async function revive(target, port) {
  const ws = new WebSocket(target.webSocketDebuggerUrl);
  await new Promise((res, rej) => {
    const t = setTimeout(() => rej(new Error('ws open timeout')), 8000);
    ws.addEventListener('open', () => { clearTimeout(t); res(); });
    ws.addEventListener('error', () => { clearTimeout(t); rej(new Error('ws error')); });
  });
  try {
    try { await cdpCall(ws, 1, 'Page.enable'); } catch {}
    await cdpCall(ws, 2, 'Page.reload', { ignoreCache: false });
  } finally {
    try { ws.close(); } catch {}
  }
  const st = stateOf(target);
  st.lastHeap = -1; st.lastReclaimAt = 0; st.rounds = 0;
  log('renderer reload requested port=' + port + ' id=' + target.id + ' (main thread was unresponsive)');
}
// Distinguish three cases that used to be lumped together:
//   1. transient context  - navigation/loading state, never recover
//   2. real hang           - CDP timeout: browser answers, renderer does not
//   3. other failure       - old conservative path (explicit --auto-revive only)
function isTransientContext(msg) {
  return /Cannot find default execution context|Execution context was destroyed|Cannot find context with specified id/.test(msg);
}
function isHang(msg) {
  return /timeout (Runtime\.|Page\.|HeapProfiler\.)|ws (open )?timeout/i.test(msg);
}

let lastHangRecoveryAt = 0;
// Target.closeTarget is handled by the BROWSER process, so it still works while
// the renderer main thread is wedged (Page.reload does not - it both hangs and
// was measured to crash the renderer). The host rebuilds the page on close.
async function recoverFromHang(target, port) {
  const now = Date.now();
  if (now - lastHangRecoveryAt < HANG_RECOVER_COOLDOWN) {
    log('hang recovery suppressed by cooldown ' + Math.round((HANG_RECOVER_COOLDOWN - (now - lastHangRecoveryAt)) / 1000) + 's port=' + port + ' id=' + target.id);
    return false;
  }
  lastHangRecoveryAt = now;
  const v = await (await fetch('http://127.0.0.1:' + port + '/json/version', { signal: AbortSignal.timeout(5000) })).json();
  const ws = new WebSocket(v.webSocketDebuggerUrl);
  await new Promise((res, rej) => {
    const t = setTimeout(() => rej(new Error('browser ws open timeout')), 8000);
    ws.addEventListener('open', () => { clearTimeout(t); res(); });
    ws.addEventListener('error', () => { clearTimeout(t); rej(new Error('browser ws error')); });
  });
  try {
    await cdpCall(ws, 1, 'Target.closeTarget', { targetId: target.id });
  } finally {
    try { ws.close(); } catch {}
  }
  log('hang recovery: browser closed wedged app target port=' + port + ' id=' + target.id + ' (host should rebuild)');
  return true;
}

async function noteReclaimFailure(target, port, err) {
  const key = port + ':' + target.id;
  const n = (failCounts.get(key) || 0) + 1;
  failCounts.set(key, n);
  const msg = String(err && err.message || err);
  if (isTransientContext(msg)) {
    log('reclaim skipped (transient context) port=' + port + ' id=' + target.id);
    failCounts.delete(key);
    return;
  }
  log('reclaim failed port=' + port + ': ' + msg + ' (' + n + '/' + RECLAIM_FAIL_LIMIT + ')');
  if (n < RECLAIM_FAIL_LIMIT) return;
  if (isHang(msg)) {
    if (!HANG_RECOVER) {
      log('renderer hang detected: recovery disabled (--hang-recover=false), restart the app manually port=' + port + ' id=' + target.id);
      failCounts.delete(key);
      return;
    }
    try { await recoverFromHang(target, port); failCounts.delete(key); }
    catch (e) { log('hang recovery failed: ' + e.message); }
    return;
  }
  if (!AUTO_REVIVE) {
    log('renderer unresponsive: reload suppressed (auto-revive disabled) port=' + port + ' id=' + target.id);
    failCounts.delete(key);
    return;
  }
  try { await revive(target, port); failCounts.delete(key); }
  catch (e) { log('renderer unresponsive and reload failed: ' + e.message); }
}

async function reclaim(target, port) {
  const ws = new WebSocket(target.webSocketDebuggerUrl);
  await new Promise((res, rej) => {
    const t = setTimeout(() => rej(new Error('ws open timeout')), 15000);
    ws.addEventListener('open', () => { clearTimeout(t); res(); });
    ws.addEventListener('error', () => { clearTimeout(t); rej(new Error('ws error')); });
  });
  try {
    let id = 0;
    // A Runtime.evaluate on a fresh CDP session can fail with
    // "Cannot find default execution context" until Runtime.enable has been sent.
    // The old guard never sent it, misread that error as a wedged main thread,
    // and Page.reload'd the renderer (which crashed it). Enable first, always.
    try { await cdpCall(ws, ++id, 'Runtime.enable'); }
    catch (e) {
      log('runtime enable failed: ' + e.message);
      // If even Runtime.enable times out the main thread is wedged; fail fast
      // instead of burning two more 20s timeouts before recovery can kick in.
      if (/timeout/i.test(e.message)) throw e;
    }
    const st = stateOf(target);
    st.rounds++;
    var flow = null;
    try { flow = FLOW_FLATTEN ? await installFlowCss(ws, ++id) : await cleanupFlowCss(ws, ++id); }
    catch (e) { log('flow css failed: ' + e.message); }
    if (flow) log(FLOW_FLATTEN ? 'flow css ok ov=' + flow.ov + ' sh=' + flow.sh + ' ch=' + flow.ch : 'flow css cleanup removed=' + flow.removed + ' n=' + flow.count);
    if (!FLOW_FLATTEN && !st.flowBoot) {
      try {
        await cdpCall(ws, ++id, 'Page.enable');
        const boot = await cdpCall(ws, ++id, 'Page.addScriptToEvaluateOnNewDocument', { source: FLOW_BOOT_EXPR });
        if (boot && boot.identifier) { st.flowBoot = true; log('flow boot installed id=' + boot.identifier); }
      } catch (e) { log('flow boot install failed: ' + e.message); }
    }
    const before = await usedHeap(ws, ++id);
    const sinceLast = st.lastReclaimAt ? Date.now() - st.lastReclaimAt : Infinity;
    const overdue = FORCE_EVERY > 0 && sinceLast >= FORCE_EVERY;
    const grew = !(MIN_GROWTH > 0 && st.lastHeap >= 0 && before >= 0 && before - st.lastHeap < MIN_GROWTH);
    if (!grew && !overdue) {
      log('skip why=flat heapMB=' + (before / 1048576).toFixed(1) + ' last=' + (st.lastHeap / 1048576).toFixed(1) +
          ' sinceReclaim=' + Math.round(sinceLast / 1000) + 's');
      return;
    }
    const why = grew && overdue ? 'growth+overdue' : grew ? 'growth' : 'overdue';
    // Memory.forciblyPurgeJavaScriptMemory is the strongest reclaim CDP exposes.
    // Measured 2026-11-29 on renderer 24076: ws 1740 -> 1148 MB in ~2 s, against
    // ~200 MB for simulatePressureNotification + collectGarbage. It purges the Blink
    // heaps and the embedder heap together, which is exactly where the ballast sits:
    // usedJSHeapSize ~199 MB while embedderHeapUsedSize ~554 MB.
    let purged = false;
    if (ENABLE_HARD_PURGE) {
      try { await cdpCall(ws, ++id, 'Memory.forciblyPurgeJavaScriptMemory'); purged = true; }
      catch (e) { log('purge failed: ' + e.message); }
    } else {
      // Soft path: pressure + collectGarbage only. No execution-context teardown.
      purged = true;
    }
    // Pressure + GC stay as the finisher: the purge leaves re-rastered fonts/images.
    try { await cdpCall(ws, ++id, 'Memory.simulatePressureNotification', { level: 'critical' }); }
    catch (e) { log('pressure failed: ' + e.message); }
    try {
      await cdpCall(ws, ++id, 'HeapProfiler.enable');
      await cdpCall(ws, ++id, 'HeapProfiler.collectGarbage');
    } catch (e) { log('gc failed: ' + e.message); }
    if (!purged) throw new Error('reclaim had no effect: purge unavailable');
    await new Promise((r) => setTimeout(r, 1200));
    const after = await usedHeap(ws, ++id);
    st.lastHeap = after;
    st.lastReclaimAt = Date.now();
    log('reclaim ok why=' + why + ' port=' + port + ' heapMB=' + (before / 1048576).toFixed(1) + '->' + (after / 1048576).toFixed(1));
  } finally {
    try { ws.close(); } catch {}
  }
}

let consecutiveMisses = 0;
async function round() {
  // CDP /json/list can briefly report a target before its execution context is
  // committed. Retry a few times instead of burning a whole interval on a
  // transient "Cannot find default execution context".
  let pages = [];
  for (let attempt = 0; attempt < 3; attempt++) {
    try { pages = await listPagesOn(CDP); }
    catch (e) {
      if (++consecutiveMisses >= MAX_MISSES) { log('cdp unreachable ' + consecutiveMisses + ' times in a row, exiting'); process.exit(0); }
      log('cdp unreachable on ' + CDP + ': ' + e.message);
      if (attempt < 2) await new Promise((r) => setTimeout(r, 1500));
      continue;
    }
    if (pages.some((p) => APP_URL.test(p.url || ''))) break;
    if (attempt < 2) await new Promise((r) => setTimeout(r, 1500));
  }
  if (!pages.length) {
    if (++consecutiveMisses >= MAX_MISSES) { log('no page targets ' + consecutiveMisses + ' times in a row, exiting'); process.exit(0); }
    log('no page targets'); return;
  }
  consecutiveMisses = 0;
  const appPages = pages.filter((p) => APP_URL.test(p.url || ''));
  if (!appPages.length) { log('no app page target (skipped ' + pages.length + ' non-app pages)'); return; }
  for (const p of appPages) {
    try { await reclaim(p, CDP); failCounts.delete(CDP + ':' + p.id); }
    catch (e) { await noteReclaimFailure(p, CDP, e); }
  }
}

// ---------------------------------------------------------------------------
// supervise mode: no --cdp needed. The launcher wrapper can spawn this guard, but a
// wrapper process that was already running before the patch never will - and any
// an app upgrade rewrites the wrapper again. Scanning for the port ourselves makes
// the fix independent of that launch path.
function tcpOpen(port, ms) {
  return new Promise((resolve) => {
    const s = new net.Socket();
    let done = false;
    const fin = (v) => { if (done) return; done = true; try { s.destroy(); } catch {} resolve(v); };
    const t = setTimeout(() => fin(false), ms || 250);
    s.once('connect', () => { clearTimeout(t); fin(true); });
    s.once('error', () => { clearTimeout(t); fin(false); });
    s.connect(port, '127.0.0.1');
  });
}
// The app renderer page is served on a loopback CDP port and its target URL is
// dsh-app://app/ (current builds) or app-shell://app/ (older builds); nothing
// else on this machine answers that shape.
async function isAppPort(port) {
  try {
    const pages = await listPagesOn(port);
    return pages.some((t) => APP_URL.test(t.url || ''));
  } catch { return false; }
}
async function discoverPorts() {
  const cand = [];
  for (let p = 9300; p <= 9500; p++) cand.push(p);
  const open = [];
  for (let i = 0; i < cand.length; i += 40) {
    const batch = cand.slice(i, i + 40);
    const res = await Promise.all(batch.map((p) => tcpOpen(p, 250)));
    batch.forEach((p, k) => { if (res[k]) open.push(p); });
  }
  const hits = [];
  for (const p of open) if (await isAppPort(p)) hits.push(p);
  return hits;
}
const IDLE_EXIT_ROUNDS = 20; // 90s × 20 = 30min without any renderer → self-exit
let idleRounds = 0;
async function superviseLoop() {
  log('supervise start port=' + (PORT || CDP || 'scan') + ' interval=' + INTERVAL / 1000 + 's minGrowth=' + (MIN_GROWTH / 1048576) +
      'MB forceEvery=' + (FORCE_EVERY ? FORCE_EVERY / 60000 : 0) + 'min log=' + LOG);
  let fixedPort = PORT || CDP;
  for (;;) {
    // Fallback only: the launcher restarts this guard when it corrects the port, so this
    // path exists for the case where a guard survives from an older launch. It must NOT
    // preempt a port the launcher just handed over - a stale DevToolsActivePort from the
    // previous run would otherwise win over the correct one - so the switch happens only
    // after a round that saw no app page at all.
    const livePort = readActivePort();
    if (livePort && !fixedPort) fixedPort = livePort;
    let ports = [];
    if (fixedPort) {
      ports = [fixedPort];
    } else if (ALLOW_SCAN) {
      try { ports = await discoverPorts(); }
      catch (e) { log('discover failed: ' + e.message); }
    } else {
      log('no port given: pass --port <n> (or --scan to probe a range), exiting');
      releaseLock();
      process.exit(2);
    }
    // Misses are counted by "did any app page answer", not by "was a port in the list".
    // An explicit --port made the list non-empty every round, so the old counter never
    // advanced and a guard watching a dead port spun forever instead of self-exiting:
    // the failure looked like a silent no-op every 90s, not like the 30min exit below.
    let sawApp = false;
    for (const p of ports) {
      let pages;
      try { pages = await listPagesOn(p); }
      catch (e) { log('supervise port ' + p + ' list failed: ' + e.message); continue; }
      const appPages = pages.filter((pg) => APP_URL.test(pg.url || ''));
      if (!appPages.length) { log('port ' + p + ': no app page target (skipped ' + pages.length + ' non-app pages)'); continue; }
      sawApp = true;
      for (const pg of appPages) {
        try { await reclaim(pg, p); failCounts.delete(p + ':' + pg.id); }
        catch (e) { await noteReclaimFailure(pg, p, e); }
      }
    }
    if (!sawApp) {
      idleRounds++;
      log('supervise: no app page on ' + (fixedPort || 'scan') + ', waiting (' + idleRounds + '/' + IDLE_EXIT_ROUNDS + ')');
      // Second line of defence behind the launcher restarting this guard: if a stale
      // DevToolsActivePort exists, follow the port the host actually recorded.
      if (livePort && livePort !== fixedPort) {
        log('switching to ' + livePort + ' (DevToolsActivePort)');
        fixedPort = livePort;
      }
      if (idleRounds >= IDLE_EXIT_ROUNDS) {
        log('supervise: no app page for ' + idleRounds + ' rounds, exiting so the next launch can start a fresh guard');
        releaseLock();
        process.exit(0);
      }
    } else {
      idleRounds = 0;
    }
    if (ONCE) { log('supervise once done, exiting'); return; }
    await new Promise((r) => setTimeout(r, INTERVAL));
  }
}

if (!ONCE && !takeLock()) process.exit(0);
for (const sig of ['SIGINT', 'SIGTERM', 'SIGBREAK']) process.on(sig, () => { releaseLock(); process.exit(0); });
process.on('exit', releaseLock);
if (SUPERVISE) {
  await superviseLoop();
} else {
  if (!CDP) { log('missing --cdp <port> (or use --supervise)'); process.exit(2); }
  log('start cdp=' + CDP + ' interval=' + INTERVAL / 1000 + 's once=' + ONCE +
      ' minGrowth=' + (MIN_GROWTH / 1048576) + 'MB forceEvery=' + (FORCE_EVERY ? FORCE_EVERY / 60000 : 0) + 'min log=' + LOG);
  await round();
  if (!ONCE) setInterval(() => { round().catch((e) => log('round error: ' + e.message)); }, INTERVAL);
}
